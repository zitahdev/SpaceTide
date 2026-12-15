using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Scanning
{
    public sealed unsafe partial class NtfsMftScanner
    {
        // ------------------------------------------------------------------ the route to the sectors

        // The index's sectors can be read through the mounted volume or straight from the disk underneath it.  The
        // disk is faster (reads through the volume handle are capped lower), so it is taken whenever it provably
        // returns the same bytes.
        const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        string _diskPath;
        long _dataBase;   // added to every volume offset when reading from the disk (where the volume starts on it)
        bool _direct;

        /// <summary>
        /// Decides the route for the bulk read.  The disk is used only when the volume is one plain stretch of one disk
        /// AND the same bytes come back both ways - which they do not on a BitLocker-encrypted volume (the disk holds
        /// ciphertext), on striped or mirrored volumes, or anything else that translates.  Any doubt keeps the volume route.
        /// </summary>
        void ChooseRoute(SafeFileHandle volume, long mftOffset)
        {
            _direct = false;
            _dataBase = 0;
            if (RouteOverride == 1 || _throughVolume) return;
            const int Sample = 64 * 1024;
            IntPtr a = IntPtr.Zero, b = IntPtr.Zero;
            try
            {
                byte* ext = stackalloc byte[64];
                if (!Native.DeviceIoControl(volume, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, ext, 64, out _, IntPtr.Zero)) return; // fails when there is more than one extent
                if (*(uint*)ext != 1) return;
                uint disk = *(uint*)(ext + 8);
                long start = *(long*)(ext + 16);
                if (start < 0 || start % 512 != 0) return;
                string path = @"\\.\PhysicalDrive" + disk;
                a = AlignedAlloc(Sample);
                b = AlignedAlloc(Sample);
                if (a == IntPtr.Zero || b == IntPtr.Zero) return;
                using (var d = Native.CreateFileW(path, Native.GENERIC_READ, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero,
                           Native.OPEN_EXISTING, Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                {
                    if (d.IsInvalid) return;
                    // the boot sector (never changes) and the start of the MFT (its own system records)
                    foreach (long ofs in new[] { 0L, mftOffset })
                    {
                        bool same = false;
                        for (int attempt = 0; attempt < 3 && !same; attempt++)
                            same = ReadAt(volume, ofs, (byte*)a, Sample) && ReadAt(d, start + ofs, (byte*)b, Sample) && SameBytes((byte*)a, (byte*)b, Sample);
                        if (!same) return;
                    }
                }
                _diskPath = path;
                _dataBase = start;
                _direct = true;
            }
            catch
            {
                _direct = false;
                _dataBase = 0;
            }
            finally
            {
                AlignedFree(a);
                AlignedFree(b);
            }
        }

        static bool SameBytes(byte* x, byte* y, int n)
        {
            for (int i = 0; i + 8 <= n; i += 8)
                if (*(long*)(x + i) != *(long*)(y + i)) return false;
            return true;
        }

        /// <summary>A handle for the bulk read, on whichever route <see cref="ChooseRoute"/> picked.</summary>
        SafeFileHandle OpenData(bool overlapped = false)
        {
            uint flags = Native.FILE_FLAG_NO_BUFFERING | (overlapped ? Native.FILE_FLAG_OVERLAPPED : 0u);
#if TESTS
            if (_imageFile != null) return OpenImageFile(flags);
#endif
            if (_image != null) return null;
            if (!_direct) return OpenVolume();
            var h = Native.CreateFileW(_diskPath, Native.GENERIC_READ, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero,
                Native.OPEN_EXISTING, flags, IntPtr.Zero);
            if (h.IsInvalid)
            {
                h.Dispose();
                throw new ScanException("Could not open " + _diskPath + " (error " + Marshal.GetLastWin32Error() + ").");
            }
            return h;
        }

        SafeFileHandle OpenVolume()
        {
            var h = Native.CreateFileW(_volumePath, Native.GENERIC_READ, Native.FILE_SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, BufferedOverride ? 0 : Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new ScanException(err == 5
                    ? "Access denied opening the volume (administrator rights are required)."
                    : "Could not open volume " + _volumePath + " (error " + err + ").");
            }
            return h;
        }

        static IntPtr AlignedAlloc(int bytes) =>
            Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)bytes, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);

        static void AlignedFree(IntPtr p)
        {
            if (p != IntPtr.Zero) Native.VirtualFree(p, UIntPtr.Zero, Native.MEM_RELEASE);
        }

        /// <summary>How far back before a scan the next refresh looks again (seconds): a change Windows had recorded
        /// but not yet written into the index when it was read is then found one refresh later.</summary>
        internal const int OverlapSeconds = 60;

        // ------------------------------------------------------------------ where the index lies

        void ReadMftLayout(SafeFileHandle h, NTFS_VOLUME_DATA_BUFFER vd)
        {
            int ioSize = (int)Math.Max(_clusterSize, 65536);
            IntPtr mem = AlignedAlloc(ioSize * 2);
            try
            {
                byte* buf = (byte*)mem;
                long ofs = vd.MftStartLcn * _clusterSize;
                if (!ReadAt(h, ofs, buf, ioSize)) throw new ScanException("Could not read MFT record 0.");
                if (!ApplyFixups(buf)) throw new ScanException("MFT record 0 is damaged.");
                if (*(uint*)buf != FILE_SIGNATURE) throw new ScanException("MFT record 0 has no FILE signature.");

                _mftExtents = new List<Extent>();
                var bitmap = new BitmapParts();
                byte* attrList = null;
                ForEachAttribute(buf, (a, type) =>
                {
                    if (type == AT_DATA && a[9] == 0 && a[8] != 0 && *(long*)(a + 0x10) == 0) _mftExtents.AddRange(DecodeRuns(a, 0));
                    else if (type == AT_BITMAP && a[9] == 0) bitmap.Add(a);
                    else if (type == AT_ATTRIBUTE_LIST) attrList = a;
                });
                if (_mftExtents.Count == 0) throw new ScanException("Could not locate the $MFT data runs.");

                // A very fragmented $MFT keeps further run lists in extension records listed by $ATTRIBUTE_LIST.
                if (attrList != null) ReadMftAttributeList(h, attrList, bitmap, *(ushort*)(buf + 0x10));
                _mftExtents.Sort((x, y) => x.Vcn.CompareTo(y.Vcn));

                _bitmap = bitmap.Read(this, h, vd.TotalClusters);
            }
            finally { AlignedFree(mem); }
        }

        // NTFS can put separate stretches of $MFT::$BITMAP in several extension records.
        // Decode each while its record is pinned. Never skip a record based on a partial map.
        sealed class BitmapParts
        {
            readonly List<Extent> _runs = new List<Extent>();
            long _size;
            byte[] _resident;
            bool _invalid;

            internal void Add(byte* a)
            {
                uint length = *(uint*)(a + 4);
                if (a[8] == 0 && length >= 24 && _resident == null)
                {
                    uint size = *(uint*)(a + 16);
                    int offset = *(ushort*)(a + 20);
                    if (offset < 24 || (long)offset + size > length) { _invalid = true; return; }
                    _resident = new byte[size];
                    Marshal.Copy((IntPtr)(a + offset), _resident, 0, (int)size);
                    return;
                }
                if (length < 64 || a[8] != 1 || *(ushort*)(a + 32) < 64) { _invalid = true; return; }
                long low = *(long*)(a + 0x10);
                if (low == 0) _size = *(long*)(a + 0x30);
                int before = _runs.Count;
                DecodeRuns(a, low, _runs);
                if (before == _runs.Count) { _invalid = true; return; }
                var last = _runs[_runs.Count - 1];
                if (last.Vcn + last.Clusters - 1 != *(long*)(a + 0x18)) _invalid = true;
            }

            internal byte[] Read(NtfsMftScanner scanner, SafeFileHandle h, long clusters)
            {
                if (_invalid || clusters <= 0 || clusters > long.MaxValue / scanner._clusterSize) return null;
                long required = (scanner._records + 7L) / 8;
                if (_resident != null) return _runs.Count == 0 && _resident.Length >= required ? _resident : null;
                if (_size < required || _size > (512L << 20)) return null;
                _runs.Sort((x, y) => x.Vcn.CompareTo(y.Vcn));
                long next = 0;
                foreach (var run in _runs)
                {
                    if (run.Vcn != next || run.Lcn < 0 || run.Clusters > clusters - run.Lcn ||
                        run.Clusters > clusters - next) return null;
                    next += run.Clusters;
                }
                if (next < RoundUp(_size, scanner._clusterSize) / scanner._clusterSize) return null;
                return scanner.ReadRuns(h, _runs, _size);
            }
        }

        void ReadMftAttributeList(SafeFileHandle h, byte* attrList, BitmapParts bitmap, ushort sequence)
        {
            byte[] list = ReadAttributeValue(h, attrList);
            if (list == null) return;
            var extRecords = new HashSet<long>();
            fixed (byte* lp = list)
            {
                int pos = 0;
                while (pos + 0x1A <= list.Length)
                {
                    byte* e = lp + pos;
                    uint type = *(uint*)e;
                    ushort len = *(ushort*)(e + 4);
                    if (len < 0x1A || pos + len > list.Length) break;
                    long seg = (long)(*(ulong*)(e + 0x10) & RefMask);
                    if ((type == AT_DATA || type == AT_BITMAP) && e[6] == 0 && seg != 0) extRecords.Add(seg);
                    pos += len;
                }
            }
            if (extRecords.Count == 0) return;
            IntPtr mem = AlignedAlloc((int)Math.Max(_clusterSize, _recSize) * 2);
            try
            {
                foreach (long rec in extRecords)
                {
                    long streamOfs = rec * _recSize;
                    long clusterOfs = streamOfs / _clusterSize * _clusterSize;
                    int readLen = (int)RoundUp(streamOfs - clusterOfs + _recSize, _clusterSize);
                    byte* buf = (byte*)mem;
                    if (!ReadStream(h, _mftExtents, clusterOfs, readLen, buf)) continue;
                    byte* recp = buf + (streamOfs - clusterOfs);
                    if (!ApplyFixups(recp)) continue;
                    bool ownsBitmap = *(uint*)recp == FILE_SIGNATURE && (*(ushort*)(recp + 0x16) & 1) != 0 &&
                        *(ulong*)(recp + 0x20) == (ulong)sequence << 48;
                    ForEachAttribute(recp, (a, type) =>
                    {
                        if (type == AT_DATA && a[9] == 0 && a[8] != 0)
                        {
                            long low = *(long*)(a + 0x10);
                            if (low != 0) _mftExtents.AddRange(DecodeRuns(a, low));
                        }
                        else if (ownsBitmap && type == AT_BITMAP && a[9] == 0) bitmap.Add(a);
                    });
                }
            }
            finally { AlignedFree(mem); }
        }

        /// <summary>Reads a whole attribute value (resident or non-resident) into a managed array.</summary>
        byte[] ReadAttributeValue(SafeFileHandle h, byte* a)
        {
            if (a[8] == 0)
            {
                uint vl = *(uint*)(a + 0x10);
                ushort vo = *(ushort*)(a + 0x14);
                var res = new byte[vl];
                if (vl > 0) Marshal.Copy((IntPtr)(a + vo), res, 0, (int)vl);
                return res;
            }
            long size = *(long*)(a + 0x30);
            if (size <= 0 || size > 512L * 1024 * 1024) return null;
            var runs = DecodeRuns(a, *(long*)(a + 0x10));
            return ReadRuns(h, runs, size);
        }

        byte[] ReadRuns(SafeFileHandle h, List<Extent> runs, long size)
        {
            int readLen = (int)RoundUp(size, _clusterSize);
            IntPtr mem = AlignedAlloc(readLen);
            if (mem == IntPtr.Zero) return null;
            try
            {
                if (!ReadStream(h, runs, 0, readLen, (byte*)mem)) return null;
                var res = new byte[size];
                Marshal.Copy(mem, res, 0, (int)size);
                return res;
            }
            finally { AlignedFree(mem); }
        }

        void PlanChunks(bool? seekPenalty, bool queued = false)
        {
            long target = queued ? QueuedReadBytes : (ChunkMBOverride > 0 ? ChunkMBOverride : 8) * 1024L * 1024;
            long chunkBytes = RoundUp(Math.Max(target, _clusterSize), _clusterSize);
            if (ChunkBytesForTests > 0) chunkBytes = RoundUp(ChunkBytesForTests, _clusterSize);
            chunkBytes = RoundUp(chunkBytes, _recSize);
            long total = (long)_records * _recSize;
            var list = new List<Chunk>();
            long toRead = 0;
            // Coalesce occupied windows into long reads. On a rotating disk, only a larger gap pays for a seek.
            long alignment = Math.Max(_clusterSize, _recSize);
            long gap = queued ? 16L << 10 : seekPenalty == true ? 4L << 20 : 256L << 10;
            long window = Math.Min(chunkBytes, Math.Max(gap, alignment));
            void Add(long start, long end)
            {
                // An occupied window can be almost empty. Trim its outer clusters on SSDs, preserving
                // long sequential reads on rotating disks. Both boundaries still enclose whole records.
                if (_bitmap != null && seekPenalty != true)
                {
                    int first = (int)(start / _recSize), last = (int)(end / _recSize) - 1;
                    // Add is only called for a run of occupied windows. Skip whole empty bitmap bytes first.
                    while (_bitmap[first >> 3] == 0) first = (first & ~7) + 8;
                    while (!InUse(first)) first++;
                    while (_bitmap[last >> 3] == 0) last = (last & ~7) - 1;
                    while (!InUse(last)) last--;
                    start = (long)first * _recSize / alignment * alignment;
                    end = Math.Min(end, RoundUp((last + 1L) * _recSize, alignment));
                }
                int bytes = (int)RoundUp(end - start, _clusterSize);
                list.Add(new Chunk { StreamOffset = start, Bytes = bytes, FirstRecord = (int)(start / _recSize), Records = (int)((end - start) / _recSize) });
                toRead += bytes;
            }
            for (long ofs = 0; ofs < total; ofs += chunkBytes)
            {
                long end = Math.Min(total, ofs + chunkBytes), start = ofs;
                if (_bitmap != null)
                    for (long at = ofs; at < end; at += window)
                    {
                        long next = Math.Min(end, at + window);
                        if (AnyInUse((int)(at / _recSize), (int)(next / _recSize))) continue;
                        if (start < at) Add(start, at);
                        start = next;
                    }
                if (start < end) Add(start, end);
            }
            _chunks = list.ToArray();
            Interlocked.Exchange(ref _p.BytesToRead, toRead);
        }

        int MaxChunkBytes()
        {
            int max = 0;
            foreach (var c in _chunks) if (c.Bytes > max) max = c.Bytes;
            return Math.Max(max, (int)_clusterSize);
        }

        bool InUse(int r) => _bitmap == null || (_bitmap[r >> 3] & (1 << (r & 7))) != 0;

        bool AnyInUse(int r0, int r1)
        {
            if (_bitmap == null) return true;
            for (int r = r0; r < r1;)
            {
                if ((r & 7) == 0 && r + 8 <= r1)
                {
                    if (_bitmap[r >> 3] != 0) return true;
                    r += 8;
                }
                else
                {
                    if (InUse(r)) return true;
                    r++;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ reading

        static long RoundUp(long v, long m) => (v + m - 1) / m * m;

        static bool ReadAt(SafeFileHandle h, long offset, byte* dst, int len)
        {
            int done = 0;
            while (done < len)
            {
                long o = offset + done;
                var ov = new NativeOverlapped { OffsetLow = (int)(o & 0xFFFFFFFF), OffsetHigh = (int)(o >> 32) };
                if (!Native.ReadFile(h, dst + done, (uint)(len - done), out uint got, &ov) || got == 0) return false;
                done += (int)got;
            }
            return true;
        }

        /// <summary>Reads from the volume at a volume offset, on whichever route was chosen (tests: from the image).</summary>
        bool ReadPhys(SafeFileHandle h, long offset, byte* dst, int len)
        {
            if (_image == null || h != null) return ReadAt(h, _dataBase + offset, dst, len);
            if (offset < 0 || offset + len > _image.Length) return false;
            Marshal.Copy(_image, (int)offset, (IntPtr)dst, len);
            return true;
        }

        /// <summary>Reads [offset, offset+len) of a non-resident stream described by <paramref name="runs"/>.</summary>
        bool ReadStream(SafeFileHandle h, List<Extent> runs, long offset, int len, byte* dst)
        {
            long end = offset + len;
            long covered = 0;
            foreach (var e in runs)
            {
                long eStart = e.Vcn * _clusterSize, eEnd = (e.Vcn + e.Clusters) * _clusterSize;
                if (eEnd <= offset || eStart >= end) continue;
                long s = Math.Max(offset, eStart), t = Math.Min(end, eEnd);
                int n = (int)(t - s);
                byte* d = dst + (s - offset);
                if (e.Lcn < 0)
                {
                    for (int i = 0; i < n; i++) d[i] = 0;
                }
                else if (!ReadPhys(h, e.Lcn * _clusterSize + (s - eStart), d, n)) return false;
                covered += n;
            }
            return covered == len;
        }

        static List<Extent> DecodeRuns(byte* a, long startVcn)
        {
            var list = new List<Extent>();
            DecodeRuns(a, startVcn, list);
            return list;
        }

        static void DecodeRuns(byte* a, long startVcn, List<Extent> list)
        {
            uint alen = *(uint*)(a + 4);
            ushort mp = *(ushort*)(a + 0x20);
            if (mp >= alen) return;
            byte* p = a + mp;
            byte* end = a + alen;
            long vcn = startVcn, lcn = 0;
            while (p < end && *p != 0)
            {
                int lenSize = *p & 0xF, ofsSize = (*p >> 4) & 0xF;
                p++;
                if (lenSize == 0 || lenSize > 8 || ofsSize > 8 || p + lenSize + ofsSize > end) break;
                long len = 0;
                for (int i = 0; i < lenSize; i++) len |= (long)p[i] << (8 * i);
                p += lenSize;
                if (len <= 0) break;
                if (ofsSize == 0)
                {
                    list.Add(new Extent { Vcn = vcn, Lcn = -1, Clusters = len });
                }
                else
                {
                    long delta = 0;
                    for (int i = 0; i < ofsSize; i++) delta |= (long)p[i] << (8 * i);
                    if (ofsSize < 8 && (p[ofsSize - 1] & 0x80) != 0) delta |= -1L << (8 * ofsSize);
                    p += ofsSize;
                    lcn += delta;
                    list.Add(new Extent { Vcn = vcn, Lcn = lcn, Clusters = len });
                }
                vcn += len;
            }
        }

        /// <summary>Applies the update sequence array; false if the record is torn or malformed.</summary>
        bool ApplyFixups(byte* rec) => ApplyFixups(rec, _recSize);

        /// <summary>Applies the update sequence array of a record of <paramref name="recSize"/> bytes; false if it is torn or
        /// malformed.  (Also used on records Windows hands out one at a time: RawFiles.)</summary>
        internal static bool ApplyFixups(byte* rec, int recSize)
        {
            if (*(uint*)rec != FILE_SIGNATURE) return false;
            ushort usaOfs = *(ushort*)(rec + 4), usaCount = *(ushort*)(rec + 6);
            if (usaCount < 2 || (usaCount - 1) * 512 != recSize || usaOfs + usaCount * 2 > recSize) return false;
            ushort usn = *(ushort*)(rec + usaOfs);
            for (int k = 1; k < usaCount; k++)
                if (*(ushort*)(rec + k * 512 - 2) != usn) return false;
            for (int k = 1; k < usaCount; k++)
                *(ushort*)(rec + k * 512 - 2) = *(ushort*)(rec + usaOfs + 2 * k);
            return true;
        }

        /// <summary>Whether a record is as stored on the drive: each sector ends in the update sequence number, the
        /// bytes it stands for kept in the update sequence array.</summary>
        internal static bool Protected(byte* rec, int recSize)
        {
            if (*(uint*)rec != FILE_SIGNATURE) return false;
            ushort usaOfs = *(ushort*)(rec + 4), usaCount = *(ushort*)(rec + 6);
            if (usaCount < 2 || (usaCount - 1) * 512 != recSize || usaOfs + usaCount * 2 > recSize) return false;
            ushort usn = *(ushort*)(rec + usaOfs);
            for (int k = 1; k < usaCount; k++)
                if (*(ushort*)(rec + k * 512 - 2) != usn) return false;
            return true;
        }

        internal delegate void AttrVisitor(byte* attr, uint type);

        void ForEachAttribute(byte* rec, AttrVisitor visit) => ForEachAttribute(rec, _recSize, visit);

        internal static void ForEachAttribute(byte* rec, int recSize, AttrVisitor visit)
        {
            uint used = Math.Min(*(uint*)(rec + 0x18), (uint)recSize);
            uint ao = *(ushort*)(rec + 0x14);
            while (ao + 16 <= used)
            {
                byte* a = rec + ao;
                uint type = *(uint*)a;
                if (type == AT_END) break;
                uint len = *(uint*)(a + 4);
                if (len < 16 || len > used - ao) break;
                visit(a, type);
                ao += len;
            }
        }
    }
}
