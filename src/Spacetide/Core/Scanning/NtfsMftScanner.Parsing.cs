using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Scanning
{
    public sealed unsafe partial class NtfsMftScanner
    {
        void WorkerLoop(Worker w, int depth, int stride)
        {
            SafeFileHandle[] queries = null;
            try
            {
                if (depth > 1) { ReadQueued(w, depth, stride); return; }
                if (_tryRecordReads) queries = OpenRecordReaders();
                int misses = 0;
                while (!_ct.IsCancellationRequested && _error == null)
                {
                    _p.WaitWhilePaused(_ct);
                    int ci = Interlocked.Increment(ref _nextChunk);
                    if (ci >= _chunks.Length) break;
                    var c = _chunks[ci];
                    byte* buf = (byte*)w.Buffer;
#if TESTS
                    long readFrom = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                    bool queried = _tryRecordReads && TryQueryChunk(queries, c, buf);
                    if (queried) { _queriedBytes += c.Bytes; misses = 0; }
                    else if (_tryRecordReads && ++misses == 2) _tryRecordReads = false;
                    bool read = queried || ReadStream(w.Handle, _mftExtents, c.StreamOffset, c.Bytes, buf);
#if TESTS
                    w.TRead += System.Diagnostics.Stopwatch.GetTimestamp() - readFrom;
#endif
                    if (!read)
                    {
                        Interlocked.Increment(ref _readErrors);
                        continue;
                    }
                    ParseChunk(w, c, buf, queried);
                }
            }
            catch (Exception ex)
            {
                _error = "MFT parsing failed: " + ex.Message;
            }
            finally
            {
                if (queries != null) foreach (var h in queries) h?.Dispose();
            }
        }

        SafeFileHandle[] OpenRecordReaders()
        {
            var queries = new SafeFileHandle[Math.Min(4, Environment.ProcessorCount)];
            try
            {
                if (_image == null)
                    for (int i = 0; i < queries.Length; i++) queries[i] = OpenVolume();
                return queries;
            }
            catch (ScanException)
            {
                foreach (var handle in queries) handle?.Dispose();
                _tryRecordReads = false;
                return null;
            }
        }

        // Windows may already hold much of a rotating drive's index. Ask NTFS for every allocated
        // record, validating its ordinal and sector trailers just as during a refresh. Never publish
        // a partial chunk. A miss or a slow read leaves the original sequential path to fill it.
        bool TryQueryChunk(SafeFileHandle[] handles, Chunk c, byte* buf)
        {
            // Limit speculative reads to 20 ms per 8 MiB. A seek plus a transfer on a hard disk takes longer.
            long stop = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 50;
#if TESTS
            // Keep the simulated disk's response time independent of host scheduling.
            if (_image != null) stop = _stallFirstTwoForTest && _queriesForTest++ < 2 ? 0 : long.MaxValue;
#endif
            var result = Parallel.For(0, handles.Length, (i, loop) =>
            {
                byte* output = stackalloc byte[1024 + 16];
                int start = c.Records * i / handles.Length, end = c.Records * (i + 1) / handles.Length;
                try
                {
                    for (int k = start; k < end; k++)
                    {
                        if ((k & 63) == 0 && (loop.IsStopped || _ct.IsCancellationRequested || Stopwatch.GetTimestamp() >= stop))
                        {
                            loop.Stop();
                            return;
                        }
                        int r = c.FirstRecord + k;
                        if (!InUse(r)) continue;
                        byte* rec = QueryRecord(handles[i], output, r);
                        if (rec == null) { loop.Stop(); return; }
                        Buffer.MemoryCopy(rec, buf + k * 1024, 1024, 1024);
                    }
                }
                catch (ScanException) { loop.Stop(); }
            });
            _ct.ThrowIfCancellationRequested();
            return result.IsCompleted;
        }

        int _releasedRecords;

        void ParseChunk(Worker w, Chunk c, byte* buf, bool queried = false)
        {
#if TESTS
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            w.NameLen = 0;
            w.WideLen = 0;
            long f0 = w.Files, d0 = w.Dirs, b0 = w.Bytes;
            int recSize = _recSize;
            int first = c.FirstRecord, count = c.Records;
            int nameRoom = recSize / 2; // Even the combined UTF-16 names of one record fit within that record.
            byte[] bitmap = _bitmap;
            // Pin NameBuf once per chunk (re-pinning only if it ever grows) instead of once per record.
            int i = 0;
            while (i < count)
            {
                fixed (byte* nameDst = w.NameBuf)
                {
                    int nameCap = w.NameBuf.Length;
                    for (; i < count; i++)
                    {
                        if (nameCap - w.NameLen < nameRoom) break;
                        int r = first + i;
                        if (bitmap != null)
                        {
                            byte bm = bitmap[r >> 3];
                            if (bm == 0)
                            {
                                // Skip remaining unset bits of this bitmap byte.
                                int skip = 7 - (r & 7);
                                i += skip;
                                continue;
                            }
                            if ((bm & (1 << (r & 7))) == 0) continue;
                        }
                        byte* rec = buf + (long)i * recSize;
                        if (queried)
                        {
                            ParseIntactRecord(w, rec, r, nameDst, nameCap);
                            continue;
                        }
                        if (*(uint*)rec != FILE_SIGNATURE) continue;
                        if (recSize == 1024)
                        {
                            ushort usaOfs = *(ushort*)(rec + 4), usaCount = *(ushort*)(rec + 6);
                            if (usaCount == 3 && usaOfs <= 1024 - 6)
                            {
                                ushort usn = *(ushort*)(rec + usaOfs);
                                if (*(ushort*)(rec + 510) != usn || *(ushort*)(rec + 1022) != usn) { w.Damaged++; continue; }
                                *(ushort*)(rec + 510) = *(ushort*)(rec + usaOfs + 2);
                                *(ushort*)(rec + 1022) = *(ushort*)(rec + usaOfs + 4);
                            }
                            else if (!ApplyFixups(rec, recSize)) { w.Damaged++; continue; }
                        }
                        else if (!ApplyFixups(rec, recSize)) { w.Damaged++; continue; }
                        ParseIntactRecord(w, rec, r, nameDst, nameCap);
                    }
                }
                if (i < count)
                {
                    // Ensure room for the next record's name before re-pinning.
                    Array.Resize(ref w.NameBuf, Math.Max(w.NameBuf.Length * 2, w.NameLen + nameRoom));
                }
            }
            CommitNames(w, first, count);
            // Retire complete spans rather than four system calls per small queued read.
            if (_b.Modified.Mapped)
            {
                // Some ranges are entirely unused. Advance by record position even across gaps.
                int from = Volatile.Read(ref _releasedRecords);
                int to = (first - (1 << 15)) & ~((1 << 14) - 1);
                if (to > from && Interlocked.CompareExchange(ref _releasedRecords, to, from) == from)
                {
                    _b.Modified.ReleasePages(from, to - from);
                    _b.Size.ReleasePages(from, to - from);
                    _b.Alloc.ReleasePages(from, to - from);
                    _b.NameStart.ReleasePages(from, to - from);
                }
            }
            _p.Records?.Publish(first, count);
#if TESTS
            _p.Live?.ChunkPublishedForTest?.Invoke();
            w.TParse += System.Diagnostics.Stopwatch.GetTimestamp() - start;
#endif
            Interlocked.Add(ref _p.BytesRead, c.Bytes);
            Interlocked.Add(ref _p.Files, w.Files - f0);
            Interlocked.Add(ref _p.Dirs, w.Dirs - d0);
            Interlocked.Add(ref _p.Bytes, w.Bytes - b0);
        }

        void CommitNames(Worker w, int first, int count)
        {
            if (w.NameLen > 0 || w.WideLen > 0)
            {
                int start = _b.ReserveNames(w.NameLen);
                int wide = _b.ReserveWide(w.WideLen);
                _b.BeginWrite();
                try
                {
                    _b.CopyNamesFrom(w.NameBuf, 0, start, w.NameLen);
                    const int mask = (1 << 18) - 1;
                    int from = start & ~mask, end = (start + w.NameLen) & ~mask;
                    if (end > from) _b.Names.ReleasePages(from, end - from);
                    if (w.WideLen > 0) _b.CopyWideFrom(w.WideBuf, 0, wide, w.WideLen);
                }
                finally { _b.EndWrite(); }
                int* ns = _b.NameStart.Ptr;
                // a name of the two-byte pool is the complement of its start: ~(~s + wide) == s - wide
                if (w.NameRecs == null)
                {
                    ushort* lengths = _b.NameLen.Ptr;
                    for (int r = first; r < first + count; r++)
                        if (lengths[r] != 0) ns[r] = Placed(ns[r], start, wide);
                }
                else foreach (int r in w.NameRecs) ns[r] = Placed(ns[r], start, wide);
                // further names and names from extension records: from "in the buffer" to "in the pool"
                for (int i = w.LinksDone; i < w.Links.Count; i++)
                {
                    var l = w.Links[i];
                    l.Start = Placed(l.Start, start, wide);
                    w.Links[i] = l;
                }
                for (int i = w.PatchesDone; i < w.Patches.Count; i++)
                {
                    var p = w.Patches[i];
                    if (p.Named) p.Start = Placed(p.Start, start, wide);
                }
            }
            w.LinksDone = w.Links.Count;
            w.PatchesDone = w.Patches.Count;
        }

        static int Placed(int staged, int start, int wide) => staged >= 0 ? staged + start : staged - wide;

        /// <summary>Copies a name into the reader's buffer: one byte a letter when every letter fits one, else into
        /// the buffer of the two-byte pool (then the place returned is the complement of where it is there).</summary>
        int StageName(Worker w, char* src, int len, byte* pinnedDst = null, int pinnedCap = 0)
        {
            int ofs = w.NameLen;
            bool narrow;
            if (pinnedDst != null && ofs + len <= pinnedCap)
            {
                narrow = Letters.TryNarrow(src, pinnedDst + ofs, len);
            }
            else
            {
                if (ofs + len > w.NameBuf.Length) Array.Resize(ref w.NameBuf, Math.Max(w.NameBuf.Length * 2, ofs + len));
                fixed (byte* dst = w.NameBuf) narrow = Letters.TryNarrow(src, dst + ofs, len);
            }
            if (narrow)
            {
                w.NameLen = ofs + len;
                return ofs;
            }
            if (w.WideBuf == null) w.WideBuf = new char[Math.Max(256, len)];
            else if (w.WideLen + len > w.WideBuf.Length) Array.Resize(ref w.WideBuf, Math.Max(w.WideBuf.Length * 2, w.WideLen + len));
            ofs = w.WideLen;
            fixed (char* dst = w.WideBuf) Buffer.MemoryCopy(src, dst + ofs, len * 2, len * 2);
            w.WideLen += len;
            return ~ofs;
        }

        void ParseRecord(Worker w, byte* rec, int r)
        {
            if (*(uint*)rec != FILE_SIGNATURE) return;
            if (!ApplyFixups(rec))
            {
                w.Damaged++;
                return;
            }
            ParseIntactRecord(w, rec, r, null, 0);
        }

        void ParseIntactRecord(Worker w, byte* rec, int r, byte* pinnedDst = null, int pinnedCap = 0)
        {
            ushort hdrFlags = *(ushort*)(rec + 0x16);
            if ((hdrFlags & 1) == 0) return;
            uint used = Math.Min(*(uint*)(rec + 0x18), (uint)_recSize);
            ulong baseRef = *(ulong*)(rec + 0x20);
            bool isExt = baseRef != 0;
            int extBase = isExt ? (int)(baseRef & RefMask) : -1;
            ushort extSeq = (ushort)(baseRef >> 48);
            bool extNamed = false;
            bool isDir = (hdrFlags & 2) != 0;

            byte* nameV = null;     // chosen $FILE_NAME value (Win32 / POSIX / Win32&DOS)
            byte* dosV = null;      // DOS-only name, used if nothing better exists
            bool hasAlt = false;
            long size = 0, alloc = 0, mtime = 0;
            uint fattr = 0, reparseTag = 0;

            uint ao = *(ushort*)(rec + 0x14);
            while (ao + 16 <= used)
            {
                byte* a = rec + ao;
                uint type = *(uint*)a;
                if (type == AT_END) break;
                uint len = *(uint*)(a + 4);
                if (len < 16 || len > used - ao) break;   // (not ao + len: a length near 4 GB in a damaged record wraps round)
                byte nonRes = a[8];
                byte attrNameLen = a[9];
                switch (type)
                {
                    case AT_STANDARD_INFORMATION:
                        if (nonRes == 0)
                        {
                            uint vl = *(uint*)(a + 0x10);
                            ushort vo = *(ushort*)(a + 0x14);
                            if (vl >= 0x24 && (long)vo + vl <= len)
                            {
                                mtime = *(long*)(a + vo + 0x08);
                                fattr = *(uint*)(a + vo + 0x20);
                            }
                        }
                        break;

                    case AT_FILE_NAME:
                        if (nonRes == 0)
                        {
                            uint vl = *(uint*)(a + 0x10);
                            ushort vo = *(ushort*)(a + 0x14);
                            if (vl >= 0x42 && (long)vo + vl <= len)
                            {
                                byte* v = a + vo;
                                int fnLen = v[0x40];
                                byte ns = v[0x41];
                                if (fnLen > 0 && 0x42 + fnLen * 2 <= vl)
                                {
                                    if (ns == 2)
                                    {
                                        if (dosV == null) dosV = v;
                                    }
                                    else if (isExt)
                                    {
                                        // Files with many hard links keep further names in extension records: report every one.
                                        w.Patches.Add(new Patch { Base = extBase, BaseSeq = extSeq, From = r, Named = true, Start = StageName(w, (char*)(v + 0x42), fnLen, pinnedDst, pinnedCap), Len = (ushort)fnLen, Namespace = ns, ParentRef = *(ulong*)v });
                                        extNamed = true;
                                    }
                                    else if (nameV == null) nameV = v;
                                    else
                                    {
                                        hasAlt = true;
                                        w.Links.Add(new Link { Record = r, ParentRef = *(ulong*)v, Start = StageName(w, (char*)(v + 0x42), fnLen, pinnedDst, pinnedCap), Len = (ushort)fnLen });
                                    }
                                }
                            }
                        }
                        break;

                    case AT_DATA:
                        // $BadClus:$Bad spans the whole volume as a sparse placeholder; only bad clusters are real.
                        if (r == BadClusRecord && attrNameLen != 0) break;
                        if (nonRes == 0)
                        {
                            if (attrNameLen == 0) size += *(uint*)(a + 0x10);
                        }
                        else if (len >= 0x40 && *(long*)(a + 0x10) == 0)
                        {
                            long allocLen = *(long*)(a + 0x28);
                            long dataSize = *(long*)(a + 0x30);
                            long onDisk = allocLen;
                            // Compressed / sparse attributes carry the real cluster usage in TotalAllocated (0x40).
                            // Only those have the longer 0x48-byte header; for other named streams 0x40 is the name.
                            ushort aflags = *(ushort*)(a + 0x0C);
                            bool compressedOrSparse = (aflags & 0x00FF) != 0 || (aflags & 0x8000) != 0;
                            ushort headerEnd = attrNameLen > 0 ? *(ushort*)(a + 0x0A) : *(ushort*)(a + 0x20);
                            if (compressedOrSparse && headerEnd >= 0x48 && len >= 0x48) onDisk = *(long*)(a + 0x40);
                            if (onDisk < 0 || onDisk > allocLen) onDisk = allocLen;
                            alloc += onDisk;
                            if (attrNameLen == 0) size += dataSize;
                        }
                        break;

                    case AT_INDEX_ALLOCATION:
                        if (nonRes != 0 && len >= 0x40 && *(long*)(a + 0x10) == 0) alloc += *(long*)(a + 0x28);
                        break;

                    case AT_REPARSE_POINT:
                        if (nonRes == 0)
                        {
                            uint vl = *(uint*)(a + 0x10);
                            ushort vo = *(ushort*)(a + 0x14);
                            if (vl >= 4 && vo + 4 <= len) reparseTag = *(uint*)(a + vo);
                        }
                        break;

                    case AT_ATTRIBUTE_LIST:
                        // a full scan meets the listed extension records anyway; a refresh has to be told about them
                        if (w.Listed != null && !isExt) CollectListed(w, a, len, r);
                        break;
                }
                ao += len;
            }

            if (isExt)
            {
                w.Bases?.Add(extBase);
                if (!extNamed && dosV != null)
                    w.Patches.Add(new Patch { Base = extBase, BaseSeq = extSeq, From = r, Named = true, Start = StageName(w, (char*)(dosV + 0x42), dosV[0x40], pinnedDst, pinnedCap), Len = dosV[0x40], Namespace = 2, ParentRef = *(ulong*)dosV });
                if (size != 0 || alloc != 0)
                    w.Patches.Add(new Patch { Base = extBase, BaseSeq = extSeq, From = r, Size = size, Alloc = alloc });
                return;
            }

            byte* chosen = nameV;
            if (chosen == null && dosV != null)
            {
                chosen = dosV;
                w.DosOnly.Add(r);
            }
            var b = _b;
            if (chosen != null)
            {
                ulong pref = *(ulong*)chosen;
                b.Parent.Ptr[r] = (int)(pref & RefMask);
                _parentSeq.Ptr[r] = (ushort)(pref >> 48);
                int fnLen = chosen[0x40];
                w.NameRecs?.Add(r);
                b.NameStart.Ptr[r] = StageName(w, (char*)(chosen + 0x42), fnLen, pinnedDst, pinnedCap);
                b.NameLen.Ptr[r] = (ushort)fnLen;
            }
            else
            {
                b.Parent.Ptr[r] = -1;
            }
            _seq.Ptr[r] = *(ushort*)(rec + 0x10);
            b.Size.Ptr[r] = size;
            b.Alloc.Ptr[r] = alloc;
            b.Modified.Ptr[r] = mtime;
            NodeFlags f = NodeFlags.Exists | DirectoryScanner.MapAttributes(fattr & ~Native.FILE_ATTRIBUTE_DIRECTORY, reparseTag);
            if (isDir)
            {
                f |= NodeFlags.Directory;
                if (reparseTag != 0 && (reparseTag & Native.IO_REPARSE_TAG_NAME_SURROGATE_BIT) != 0) f |= NodeFlags.Junction;
                w.Dirs++;
            }
            else
            {
                w.Files++;
                w.Bytes += alloc;
            }
            if (hasAlt) f |= NodeFlags.HardLink;
            if (r < 16 && r != RootRecord) f |= NodeFlags.Metadata;
            b.Flags.Ptr[r] = f;
        }
    }
}
