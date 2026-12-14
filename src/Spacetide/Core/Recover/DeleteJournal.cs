using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// The deletions Windows' record of changes (the NTFS change journal) still holds: which file - by the number of
    /// its index record and that record's use count - in which folder, and when.  It is the only place that knows
    /// WHEN something was deleted, it needs no administrator rights (file names are withheld then, the rest is given),
    /// and it is short: days on a quiet PC, hours on a busy one.  A file moved to the Recycle Bin is renamed, not
    /// deleted, so it appears here only when the bin is emptied.  The journal is only read.
    /// <para>To an administrator it also gives names.  The names of deleted FOLDERS are kept: a busy drive gives a
    /// deleted folder's index record to a new file within seconds, and the files that were in it then point at a
    /// record that no longer names their folder - the journal still does (<see cref="Folder"/>).</para>
    /// </summary>
    [SuppressUnmanagedCodeSecurity]
    public sealed unsafe class DeleteJournal
    {
        const uint FSCTL_QUERY_USN_JOURNAL = 0x000900f4, FSCTL_READ_USN_JOURNAL = 0x000900bb, FSCTL_READ_UNPRIVILEGED_USN_JOURNAL = 0x000903ab;
        const uint USN_REASON_FILE_DELETE = 0x00000200;

        [StructLayout(LayoutKind.Sequential)]
        struct USN_JOURNAL_DATA
        {
            public ulong UsnJournalID;
            public long FirstUsn, NextUsn, LowestValidUsn, MaxUsn;
            public ulong MaximumSize, AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct READ_USN_JOURNAL_DATA_V0
        {
            public long StartUsn;
            public uint ReasonMask, ReturnOnlyOnClose;
            public ulong Timeout, BytesToWaitFor, UsnJournalID;
        }

        public int Count, Folders;
        /// <summary>How many of the deleted folders the journal named (it names them to an administrator only).</summary>
        public int Named;
        public long[] File = new long[1024], Parent = new long[1024], Time = new long[1024];
        public bool[] IsFolder = new bool[1024];
        /// <summary>After <see cref="Join"/>: the deleted file's record in the index is still its own.</summary>
        public bool[] RecordThere = new bool[1024];
        /// <summary>Deleted folders only, where the journal gave a name: where it is in <see cref="Names"/>.</summary>
        public int[] NameStart = new int[1024];
        public ushort[] NameLen = new ushort[1024];
        public char[] Names = new char[4096];
        int _namesLen;
        Dictionary<long, int> _folders;
        /// <summary>When the oldest record of any kind still in the journal was written: how far back it reaches.</summary>
        public long Oldest;
        public long Ms;
        public ulong MaximumSize;

        /// <summary>Every deletion the journal of <paramref name="volumeRoot"/> ("C:\") still holds, oldest first;
        /// null with the reason when it cannot be read.</summary>
        public static DeleteJournal Read(string volumeRoot, out string why) => Read(volumeRoot, out why, CancellationToken.None);

        internal static DeleteJournal Read(string volumeRoot, out string why, CancellationToken ct, DeletedSearchProgress progress = null)
        {
            why = null;
            var sw = Stopwatch.StartNew();
            if (!VolumeInfo.IsLetterRoot(volumeRoot)) { why = "not a drive with a letter"; return null; }
            // An administrator may open the drive for reading, and is then given names too; anyone may open it the
            // other way, and is given everything but the names.
            string drive = @"\\.\" + volumeRoot.Substring(0, 2);
            SafeFileHandle h = Native.CreateFileW(drive, Native.GENERIC_READ, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            bool named = !h.IsInvalid;
            if (!named) h = Native.CreateFileW(drive, Native.FILE_TRAVERSE | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            using (h)
            {
                if (h.IsInvalid) { why = "the drive could not be opened (error " + Marshal.GetLastWin32Error() + ")"; return null; }
                USN_JOURNAL_DATA d;
                if (!Native.DeviceIoControl(h, FSCTL_QUERY_USN_JOURNAL, null, 0, &d, (uint)sizeof(USN_JOURNAL_DATA), out _, IntPtr.Zero))
                {
                    why = "the drive keeps no record of changes";
                    return null;
                }
                var j = new DeleteJournal { MaximumSize = d.MaximumSize };
                const int OutLen = 1 << 20;
                IntPtr buffer = Marshal.AllocHGlobal(OutLen);
                try
                {
                    // the oldest record of any kind, then the deletions alone
                    foreach (uint mask in new[] { 0xFFFFFFFF, USN_REASON_FILE_DELETE })
                    {
                        var input = new READ_USN_JOURNAL_DATA_V0 { StartUsn = d.FirstUsn, ReasonMask = mask, UsnJournalID = d.UsnJournalID };
                        uint code = named ? FSCTL_READ_USN_JOURNAL : FSCTL_READ_UNPRIVILEGED_USN_JOURNAL;
                        bool first = true;
                        while (input.StartUsn < d.NextUsn)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (progress != null && mask == USN_REASON_FILE_DELETE)
                                progress.PhasePercent = (int)(100.0 * (input.StartUsn - d.FirstUsn) / (d.NextUsn - d.FirstUsn));
                            if (!Native.DeviceIoControl(h, code, &input, (uint)sizeof(READ_USN_JOURNAL_DATA_V0), (void*)buffer, mask == 0xFFFFFFFF ? 4096u : OutLen, out uint got, IntPtr.Zero))
                            {
                                int err = Marshal.GetLastWin32Error();
                                if (first)
                                {
                                    // the other of the two calls: Windows 7 has only the one that needs administrator
                                    // rights; and where that one is refused, the one for everybody still answers
                                    code = code == FSCTL_READ_USN_JOURNAL ? FSCTL_READ_UNPRIVILEGED_USN_JOURNAL : FSCTL_READ_USN_JOURNAL;
                                    first = false;
                                    continue;
                                }
                                why = "the record of changes could not be read (error " + err + ")";
                                return null;
                            }
                            first = false;
                            if (got < 8) break;
                            byte* p = (byte*)buffer;
                            long next = *(long*)p;
                            uint ofs = 8;
                            while (ofs + 60 <= got)
                            {
                                uint len = *(uint*)(p + ofs);
                                if (len < 60 || ofs + len > got) break;
                                if (*(ushort*)(p + ofs + 4) != 2) { why = "the record of changes is in a format this version does not read"; return null; }
                                long time = *(long*)(p + ofs + 32);
                                if (mask == 0xFFFFFFFF) { j.Oldest = time; break; }
                                if ((*(uint*)(p + ofs + 40) & USN_REASON_FILE_DELETE) != 0 && *(long*)(p + ofs + 24) < d.NextUsn)
                                {
                                    bool folder = (*(uint*)(p + ofs + 52) & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                                    uint nameLen = *(ushort*)(p + ofs + 56), nameAt = *(ushort*)(p + ofs + 58);
                                    bool hasName = nameLen >= 2 && nameAt >= 60 && nameAt + nameLen <= len;
                                    j.Add(*(long*)(p + ofs + 8), *(long*)(p + ofs + 16), time, folder, hasName ? new string((char*)(p + ofs + nameAt), 0, (int)nameLen / 2) : null);
                                }
                                ofs += len;
                            }
                            if (mask == 0xFFFFFFFF && j.Oldest != 0) break;
                            if (next <= input.StartUsn) break;
                            input.StartUsn = next;
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
                j.Ms = sw.ElapsedMilliseconds;
                return j;
            }
        }

        /// <summary>Deletions of files by how long ago they were: within the hour, the day, the week, and older.</summary>
        public sealed class Joined
        {
            public static readonly string[] Ages = { "the last hour", "the last day", "the last week", "longer ago" };
            public readonly int[] Deleted = new int[4], RecordThere = new int[4];
            /// <summary>Per age and <see cref="Verdict"/>: the files whose record is still there.</summary>
            public readonly int[,] ByVerdict = new int[4, 8];
            /// <summary>How the record's use count stood against the one the journal named: one higher (NTFS counts
            /// up when it frees a record), or the same.</summary>
            public int CountedUp, SameCount;
        }

        /// <summary>
        /// Puts the journal's deletions next to the deleted records found in the index (after they were classified):
        /// a file whose record is still its own gets the time it was deleted, and the tally says how many of the
        /// deletions of each age still have a record at all - how fast a deleted file's name and place are lost.
        /// </summary>
        public Joined Join(DeletedFiles d, long now)
        {
            var res = new Joined();
            long hour = 36_000_000_000L;
            for (int k = 0; k < Count; k++)
            {
                if (IsFolder[k]) continue;
                long age = now - Time[k];
                int bucket = age <= hour ? 0 : age <= 24 * hour ? 1 : age <= 7 * 24 * hour ? 2 : 3;
                res.Deleted[bucket]++;
                long record = File[k] & 0x0000FFFFFFFFFFFFL;
                ushort seq = (ushort)((ulong)File[k] >> 48);
                if (d.RecSeq == null || record >= d.RecSeq.Length) continue;
                int i = d.IndexOfRecord((int)record);
                if (i < 0) continue;                    // the record is another file's now
                ushort has = d.RecSeq[record];
                if (has == (ushort)(seq + 1)) res.CountedUp++;
                else if (has == seq) res.SameCount++;
                else continue;                          // used again and freed again since: another file's leftover
                d.DeletedAt[i] = Time[k];
                RecordThere[k] = true;
                res.RecordThere[bucket]++;
                res.ByVerdict[bucket, (int)d.Class[i]]++;
            }
            return res;
        }

        /// <summary>
        /// The deleted files of which only this record of changes still knows - their record in the index is another
        /// file's by now, and with it went where their contents lay - with the one deleted last first, and each
        /// file once.  Nothing on the drive can bring such a file back; a restore point may still hold it, and it is
        /// found there by the number this record gives.  (Call after <see cref="Join"/>.)
        /// </summary>
        public List<int> Gone()
        {
            // (a deletion is written down more than once: with a record found for any of them, the file is not "gone")
            var there = new HashSet<long>();
            for (int k = 0; k < Count; k++)
                if (RecordThere[k]) there.Add(File[k]);
            var list = new List<int>();
            var seen = new HashSet<long>();
            for (int k = Count - 1; k >= 0; k--)
            {
                if (IsFolder[k] || NameLen[k] == 0 || !seen.Add(File[k])) continue;
                if (!there.Contains(File[k])) list.Add(k);
            }
            return list;
        }

        public string NameOf(int k) => new string(Names, NameStart[k], NameLen[k]);

        /// <summary>One deletion: the file's and its folder's reference (record number and use count), the time,
        /// and the name it had, where the journal gave one.</summary>
        public void Add(long file, long parent, long time, bool folder, string name = null)
        {
            if (Count == File.Length)
            {
                int n = Count * 2;
                Array.Resize(ref File, n); Array.Resize(ref Parent, n); Array.Resize(ref Time, n); Array.Resize(ref IsFolder, n); Array.Resize(ref RecordThere, n);
                Array.Resize(ref NameStart, n); Array.Resize(ref NameLen, n);
            }
            File[Count] = file; Parent[Count] = parent; Time[Count] = time; IsFolder[Count] = folder;
            if (folder) Folders++;
            if (!string.IsNullOrEmpty(name) && name.Length <= ushort.MaxValue)
            {
                if (_namesLen + name.Length > Names.Length) Array.Resize(ref Names, Math.Max(Names.Length * 2, _namesLen + name.Length));
                name.CopyTo(0, Names, _namesLen, name.Length);
                NameStart[Count] = _namesLen;
                NameLen[Count] = (ushort)name.Length;
                _namesLen += name.Length;
                if (folder) Named++;
                _folders = null;
            }
            Count++;
        }

        /// <summary>The deleted folder with this reference (record number, and the use count the record had while
        /// it was that folder's): its name and the reference of the folder it was in.  False: the journal does not
        /// name it (any more).</summary>
        public bool Folder(long reference, out string name, out long parent)
        {
            if (_folders == null)
            {
                _folders = new Dictionary<long, int>();
                for (int k = 0; k < Count; k++)
                    if (NameLen[k] > 0 && IsFolder[k]) _folders[File[k]] = k;
            }
            name = null;
            parent = 0;
            if (!_folders.TryGetValue(reference, out int at)) return false;
            name = new string(Names, NameStart[at], NameLen[at]);
            parent = Parent[at];
            return true;
        }
    }
}
