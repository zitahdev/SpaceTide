using System;
using System.Collections.Generic;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    public sealed unsafe partial class NtfsMftScanner
    {
        /// <summary>
        /// Applies what extension records hold to their base records, and returns every further name (hard link) found,
        /// its characters stored in the name pool.  After this step each record's entry depends on that record and
        /// its own extension records only - which is what lets a refresh read single records again.
        /// </summary>
        Link[] ApplyPatches(Worker[] workers)
        {
            var dosOnly = new HashSet<int>();
            int found = 0;
            foreach (var w in workers)
            {
                foreach (int r in w.DosOnly) dosOnly.Add(r);
                found += w.Links.Count;
            }
            var flags = _b.Flags;
            var named = new List<Patch>();
            foreach (var w in workers)
            {
                foreach (var p in w.Patches)
                {
                    int b = p.Base;
                    if (b < 0 || b >= _records || (flags[b] & NodeFlags.Exists) == 0) continue;
                    // an extension record left from an earlier file whose base record a new file has taken (deleted and
                    // reused while the index was being read) is not the new file's
                    if (p.BaseSeq != 0 && _seq[b] != p.BaseSeq) continue;
                    _b.Size[b] += p.Size;
                    _b.Alloc[b] += p.Alloc;
                    if ((flags[b] & NodeFlags.Directory) == 0) Interlocked.Add(ref _p.Bytes, p.Alloc);
                    if (p.Named) named.Add(p);
                }
            }
            // Names held in extension records.  When the base record has no name of its own, the first of these
            // becomes the file's name - so "first" must not depend on which reader happened to get there first:
            // they are taken in the order of the records they are in.  (Each record is read by one reader, so the
            // position in the list keeps names of one record in their order.)
            var items = named.ToArray();
            var keys = new long[items.Length];
            for (int i = 0; i < items.Length; i++) keys[i] = ((long)items[i].From << 32) | (uint)i;
            Array.Sort(keys, items);
            var more = new List<Link>();
            foreach (var p in items)
            {
                int b = p.Base;
                bool baseHasName = _b.NameLen[b] != 0;
                bool baseIsDos = dosOnly.Contains(b);
                if (!baseHasName || (baseIsDos && p.Namespace != 2))
                {
                    // the characters are in the pool already
                    _b.NameStart[b] = p.Start;
                    _b.NameLen[b] = p.Len;
                    _b.Parent[b] = (int)(p.ParentRef & RefMask);
                    _parentSeq[b] = (ushort)(p.ParentRef >> 48);
                    if (p.Namespace == 2) dosOnly.Add(b);
                    else dosOnly.Remove(b);
                }
                else if (p.Namespace != 2)
                {
                    flags[b] |= NodeFlags.HardLink;
                    more.Add(new Link { Record = b, ParentRef = p.ParentRef, Start = p.Start, Len = p.Len });
                }
            }

            // every further name: those in base records (reader by reader), then those from extension records
            var links = new Link[found + more.Count];
            int at = 0;
            foreach (var w in workers)
            {
                w.Links.CopyTo(links, at);
                at += w.Links.Count;
            }
            more.CopyTo(links, at);
            return links;
        }

        int _winsxs;
        sbyte* _under;      // per folder record: 1 = inside Windows\WinSxS, -1 = not, 0 = not looked at yet

        bool InStore(int folder)
        {
            if (folder < 0 || folder >= _records) return false;
            sbyte known = _under[folder];
            if (known != 0) return known > 0;
            bool inside = IsUnder(folder, _winsxs);
            _under[folder] = (sbyte)(inside ? 1 : -1);
            return inside;
        }

        /// <summary>
        /// Hard links: the file's space is counted once, at a name outside Windows\WinSxS when there is one (so
        /// WinSxS only shows what component clean-up can reclaim). Every other name becomes a zero-size
        /// "link duplicate" entry, so folders list the same files as File Explorer (and as the folder scanner).
        /// Returns the number of such entries added.
        /// </summary>
        int ResolveLinks(Link[] links, MftState state)
        {
            if (state != null) state.Exchanged = NativeArray<Link>.Empty;
            if (links.Length == 0) return 0;
            NodeFlags* flags = _b.Flags.Ptr;
            ushort* nameLen = _b.NameLen.Ptr;
            // Count and place the further names in record order, preserving their order within each record.
            // When aliases are sparse, reserve counters only for the 16-record pages mentioned by a link.
            const int PageShift = 4, PageSize = 1 << PageShift, PageMask = PageSize - 1;
            bool usePages = links.Length < (_records >> 2);
            int pageCount = usePages ? (((_records - 1) >> PageShift) + 1) : 0;
            using (var pageOffsetBuf = new NativeScratch<int>(pageCount))
            {
                int* pageOffset = pageOffsetBuf.Ptr;
                int slots = _records;
                if (usePages)
                {
                    foreach (var link in links)
                        if ((uint)link.Record < (uint)_records) pageOffset[link.Record >> PageShift] = 1;
                    slots = 0;
                    for (int i = 0; i < pageCount; i++)
                    {
                        if (pageOffset[i] == 0) continue;
                        pageOffset[i] = slots;
                        slots += PageSize;
                    }
                }
                int Position(int record) => !usePages ? record : pageOffset[record >> PageShift] + (record & PageMask);
                using (var posBuf = new NativeScratch<int>(slots))
                {
                    int* pos = posBuf.Ptr;
                    int usable = 0;
                    foreach (var link in links)
                    {
                        int r = link.Record;
                        if ((uint)r >= (uint)_records || (flags[r] & NodeFlags.Exists) == 0 || nameLen[r] == 0) continue;
                        pos[Position(r)]++;
                        usable++;
                    }
                    if (usable == 0) return 0;
                    int next = 0;
                    for (int i = 0; i < slots; i++)
                    {
                        int count = pos[i];
                        pos[i] = next;
                        next += count;
                    }
                    using (var groupedBuf = new NativeScratch<Link>(usable))
                    {
                        Link* grouped = groupedBuf.Ptr;
                        bool allValid = usable == links.Length;
                        foreach (var link in links)
                        {
                            int r = link.Record;
                            if (!allValid && ((uint)r >= (uint)_records || (flags[r] & NodeFlags.Exists) == 0 || nameLen[r] == 0)) continue;
                            grouped[pos[Position(r)]++] = link;
                        }
                        _winsxs = FindWinSxS();
                        using (var underBuf = new NativeScratch<sbyte>(_winsxs >= 0 ? _records : 0))
                        {
                            _under = underBuf.Ptr;
                            try
                            {
                                List<Link> exchanged = state != null ? new List<Link>() : null;
                                for (int begin = 0; begin < usable;)
                                {
                                    int r = grouped[begin].Record;
                                    int end = pos[Position(r)];
                                    if (_winsxs >= 0 && InStore(_b.Parent[r]))
                                    {
                                        int pick = -1;
                                        for (int i = begin; i < end; i++)
                                        {
                                            ulong parent = grouped[i].ParentRef;
                                            if (parent != 0 && !InStore(RefToRecord(parent)))
                                            {
                                                pick = i;
                                                break;
                                            }
                                        }
                                        if (pick >= 0)
                                        {
                                            var chosen = grouped[pick];
                                            // the previous primary name becomes one of the secondary names
                                            var first = new Link
                                            {
                                                Record = r,
                                                ParentRef = ((ulong)_parentSeq[r] << 48) | ((ulong)(uint)Math.Max(0, _b.Parent[r]) & RefMask),
                                                Start = _b.NameStart[r],
                                                Len = _b.NameLen[r],
                                            };
                                            grouped[pick] = first;
                                            exchanged?.Add(first);
                                            _b.NameStart[r] = chosen.Start;
                                            _b.NameLen[r] = chosen.Len;
                                            _b.Parent[r] = RefToRecord(chosen.ParentRef);
                                            _parentSeq[r] = (ushort)(chosen.ParentRef >> 48);
                                        }
                                    }
                                    flags[r] |= NodeFlags.HardLink;
                                    begin = end;
                                }
                                if (state != null && exchanged.Count > 0)
                                {
                                    var exBuf = NativeArray<Link>.Allocate(exchanged.Count, preferFileBacked: false);
                                    for (int i = 0; i < exchanged.Count; i++) exBuf[i] = exchanged[i];
                                    state.Exchanged = exBuf;
                                }
                            }
                            finally { _under = null; }
                        }
                        return AddLinkNames(grouped, usable);
                    }
                }
            }
        }

        int RefToRecord(ulong reference)
        {
            ulong rec = reference & RefMask;
            return rec < (ulong)_records ? (int)rec : -1;
        }

        const NodeFlags LinkCopyMask = NodeFlags.Hidden | NodeFlags.System | NodeFlags.ReadOnly | NodeFlags.Compressed |
                                       NodeFlags.Sparse | NodeFlags.Reparse | NodeFlags.Offline | NodeFlags.Encrypted;

        /// <summary>Appends a zero-size node for every secondary hard-link name whose folder is valid.</summary>
        int AddLinkNames(Link* extra, int extraLen)
        {
            const NodeFlags Folder = NodeFlags.Exists | NodeFlags.Directory;
            NodeFlags* folderFlags = _b.Flags.Ptr;
            ushort* seq = _seq.Ptr;
            using (var validBuf = new NativeScratch<byte>(extraLen))
            {
                byte* valid = validBuf.Ptr;
                int count = 0;
                for (int i = 0; i < extraLen; i++)
                {
                    ulong parent = extra[i].ParentRef;
                    int p = RefToRecord(parent);
                    if (p < 0 || (folderFlags[p] & Folder) != Folder) continue;
                    ushort ps = (ushort)(parent >> 48);
                    if (ps != 0 && seq[p] != ps) continue;
                    valid[i] = 1;
                    count++;
                }
                if (count == 0) return 0;
                int id = _b.ReserveNodesExact(count);
                _b.BeginWrite();
                try
                {
                    for (int i = 0; i < extraLen; i++)
                    {
                        if (valid[i] == 0) continue;
                        var a = extra[i];
                        int r = a.Record;
                        // the characters are in the pool already
                        _b.NameStart[id] = a.Start;
                        _b.NameLen[id] = a.Len;
                        _b.Parent[id] = RefToRecord(a.ParentRef);
                        _b.Flags[id] = NodeFlags.Exists | NodeFlags.LinkDuplicate | (_b.Flags[r] & LinkCopyMask);
                        _b.Modified[id] = _b.Modified[r];
                        _b.Size[id] = 0;
                        _b.Alloc[id] = 0;
                        id++;
                    }
                }
                finally { _b.EndWrite(); }
                return count;
            }
        }

        int FindWinSxS()
        {
            for (int r = 0; r < _records; r++)
            {
                if (_b.NameLen[r] != 6 || (_b.Flags[r] & (NodeFlags.Exists | NodeFlags.Directory)) != (NodeFlags.Exists | NodeFlags.Directory)) continue;
                if (!_b.NameIsUnlocked(r, "WinSxS")) continue;
                int p = _b.Parent[r];
                if (p >= 0 && p < _records && _b.Parent[p] == RootRecord && _b.NameIsUnlocked(p, "Windows")) return r;
            }
            return -1;
        }

        bool IsUnder(int v, int ancestor)
        {
            for (int guard = 0; v >= 0 && v < _records && guard < 512; guard++)
            {
                if (v == ancestor) return true;
                if (v == RootRecord) return false;
                v = _b.Parent[v];
            }
            return false;
        }
    }
}
