using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Scanning;

namespace Spacetide.Core.Duplicates
{
    /// <summary>
    /// Reads files for the duplicate search straight from their drive, as an administrator.  Opening files is what a
    /// search spends its time on: Windows' antivirus checks a file the first time it is opened for its content, which
    /// takes milliseconds.  Opened for its attributes only, a file is not checked (some 30 microseconds).  Windows then
    /// says where on the drive its data lies (FSCTL_GET_RETRIEVAL_POINTERS), and those clusters are read from the
    /// drive's volume (\\.\C:), so a BitLocker drive reads decrypted, as any read does.
    ///
    /// Only plain files on local NTFS drives are read this way.  These are read the normal way:
    /// <list type="bullet">
    /// <item>compressed, sparse, encrypted (EFS), cloud and other reparse files;</item>
    /// <item>files made or changed in the last few minutes, whose data may not be on the drive yet;</item>
    /// <item>files with space set aside at the end that was never written (it reads as zeros, the drive holds whatever was
    /// there before - found on a real PC in Chromium's cache files), by the sizes in the file's record in the index;</item>
    /// <item>anything that does not add up, or fails.</item>
    /// </list>
    /// A drive is on trial until its first files have been read both ways and agreed: until then every file is read
    /// the normal way as well, and only that result counts.  One difference, and the drive is read the normal way for
    /// the rest of the search.  The whole content is read straight from a drive only once its trial has passed.
    ///
    /// Nothing is removed on the strength of these reads.  Before a copy is removed or linked, it is compared byte
    /// for byte with the copy that is kept, both opened the normal way (DuplicatesView, DuplicateFinder.FilesEqual).
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public sealed unsafe class RawFiles
    {
        /// <summary>A search with fewer files to read reads them the normal way.  On a real PC (Windows Defender, NVMe) the
        /// first direct reads of file data in a run took 1.1 s and 5.1 s in all, later ones 16-150 microseconds; the normal
        /// way took 4.6-6.4 ms a file, so 500 files take about 2-3 s.</summary>
        public const int MinFiles = 500;

        /// <summary>The largest single read from the volume.</summary>
        public const int MaxRead = 1 << 20;
        /// <summary>How many of a drive's files must read the same both ways before its reads are trusted.</summary>
        public const int TrialFiles = 4;
        /// <summary>Files made or changed this recently are read the normal way: their data may still be in memory only.</summary>
        public const int RecentMinutes = 10;

        public const uint FSCTL_GET_RETRIEVAL_POINTERS = 0x00090073;
        const int ERROR_MORE_DATA = 234;

        // attributes that mean the clusters are not the file's bytes as they are (or not all of them)
        const uint NotPlain = 0x10 /*directory*/ | 0x200 /*sparse*/ | 0x400 /*reparse point*/ | 0x800 /*compressed*/ |
                              0x1000 /*offline*/ | 0x4000 /*encrypted*/ | 0x8000 /*integrity stream*/ |
                              0x40000 /*recall on open*/ | 0x400000 /*recall on data access*/;

        /// <summary>Clusters [Vcn, NextVcn) of a file lie from cluster Lcn of the volume on (-1: nowhere: sparse or compressed).</summary>
        public struct Run
        {
            public long Vcn, NextVcn, Lcn;
            public override string ToString() => $"{Vcn}-{NextVcn}@{Lcn}";
        }

        /// <summary>One read from the volume: Length bytes (whole sectors) at VolumeOffset, of which [Skip, Skip+Take) are the file's.</summary>
        public struct Piece
        {
            public long VolumeOffset;
            public int Length, Skip, Take;
        }

        public delegate bool VolumeRead(long offset, byte* dst, int len);

        // ------------------------------------------------------------------ where the bytes are (no Windows calls: the fixtures test these)

        /// <summary>
        /// The reads that bring bytes [offset, offset+length) of a file, from its runs (sorted by Vcn).  Returns null when
        /// part of the range lies nowhere on the drive (sparse, compressed) or past what the runs cover.  Each read is
        /// whole sectors, at most <paramref name="maxRead"/> bytes, and never leaves the file's clusters.
        /// </summary>
        public static List<Piece> Plan(IList<Run> runs, long cluster, int sector, long offset, long length, int maxRead = MaxRead)
        {
            if (runs == null || cluster <= 0 || sector <= 0 || cluster % sector != 0 || maxRead < 2 * sector || maxRead % sector != 0 ||
                offset < 0 || length < 0) return null;
            var list = new List<Piece>();
            long pos = offset, end = offset + length;
            int ri = 0;
            while (pos < end)
            {
                long vcn = pos / cluster;
                while (ri < runs.Count && runs[ri].NextVcn <= vcn) ri++;
                if (ri == runs.Count) return null;
                var r = runs[ri];
                if (r.Vcn > vcn || r.Lcn < 0 || r.NextVcn <= r.Vcn) return null;
                long n = Math.Min(end, r.NextVcn * cluster) - pos;
                long vol = r.Lcn * cluster + (pos - r.Vcn * cluster);
                long start = vol / sector * sector;
                int skip = (int)(vol - start);
                if (skip + n > maxRead) n = maxRead - skip;
                int len = (int)((skip + n + sector - 1) / sector * sector);
                list.Add(new Piece { VolumeOffset = start, Length = len, Skip = skip, Take = (int)n });
                pos += n;
            }
            return list;
        }

        /// <summary>Carries out a plan: the file's bytes go, in order, into <paramref name="dest"/> (from
        /// <paramref name="destAt"/> on) or into the hash.  <paramref name="scratch"/> holds <see cref="MaxRead"/> bytes,
        /// aligned for reads that bypass the cache.</summary>
        public static bool Fill(List<Piece> plan, VolumeRead read, byte* scratch, byte[] dest, int destAt, XxHash64 hash,
            CancellationToken ct, Action<int> done = null)
        {
            foreach (var p in plan)
            {
                WorkPause.Point(ct);
                ct.ThrowIfCancellationRequested();
                if (p.Length > MaxRead || !read(p.VolumeOffset, scratch, p.Length)) return false;
                if (dest != null)
                {
                    Marshal.Copy((IntPtr)(scratch + p.Skip), dest, destAt, p.Take);
                    destAt += p.Take;
                }
                hash?.Update(scratch + p.Skip, p.Take);
                done?.Invoke(p.Take);
            }
            return true;
        }

        // ------------------------------------------------------------------ one file

        /// <summary>
        /// Where clusters [fromVcn, toVcn) of an open file lie.  Windows answers from the start of the run that holds
        /// fromVcn, not from fromVcn itself, and in as many calls as there are runs.
        /// </summary>
        public static bool GetRuns(SafeFileHandle h, long fromVcn, long toVcn, List<Run> runs, int capacity = 128)
        {
            runs.Clear();
            capacity = Math.Max(1, Math.Min(capacity, 1024));
            int size = 16 + 16 * capacity;
            byte* buf = stackalloc byte[size];
            long start = fromVcn;
            for (int call = 0; call < 100000; call++)
            {
                bool ok = Native.DeviceIoControl(h, FSCTL_GET_RETRIEVAL_POINTERS, &start, 8, buf, (uint)size, out uint got, IntPtr.Zero);
                if (!ok && Marshal.GetLastWin32Error() != ERROR_MORE_DATA) return false;
                int count = *(int*)buf;
                long vcn = *(long*)(buf + 8);
                if (count <= 0 || count > (size - 16) / 16 || (ok && got < 16 + 16 * count)) return false;
                if (runs.Count > 0 && vcn != runs[runs.Count - 1].NextVcn) return false;
                for (int i = 0; i < count; i++)
                {
                    long next = *(long*)(buf + 16 + 16 * i), lcn = *(long*)(buf + 24 + 16 * i);
                    if (next <= vcn) return false;
                    runs.Add(new Run { Vcn = vcn, NextVcn = next, Lcn = lcn });
                    vcn = next;
                }
                if (ok || vcn >= toVcn) return true;
                start = vcn;
            }
            return false;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        internal static (uint, ulong)? Identity(string path)
        {
            using var h = Native.CreateFileW(LongPath(path), 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            return Identity(h);
        }

        internal static (uint, ulong)? Identity(SafeFileHandle h) => Identity(h, out _);

        internal static (uint, ulong)? Identity(SafeFileHandle h, out long size)
        {
            size = -1;
            if (h.IsInvalid || !GetFileInformationByHandle(h, out var info)) return null;
            size = ((long)info.SizeHigh << 32) | info.SizeLow;
            ulong id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
            return id == 0 ? null : (info.VolumeSerialNumber, id);
        }

        internal static string LongPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
            ? (path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\UNC\" + path.Substring(2)) : @"\\?\" + path;

#if TESTS   // the developer copy only: its checks use it
        const int FileProcessIdsUsingFileInformation = 47;
        const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
        static readonly long OwnId = System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>
        /// The ids of the other programs that have the file open (true when there are any, or when Windows will not say),
        /// for the checks.  A program may be changing a file in memory: one that writes through a mapped view (databases
        /// do) changes no date until it closes the file, and the drive can hold older bytes until then.  On a real PC a
        /// Firefox database dated two years back read differently straight from the drive.  Not asked during a search:
        /// Windows takes about 3.4 ms a file to answer, as long as the normal open this is meant to avoid.
        /// </summary>
        public static bool OpenedBy(SafeFileHandle h, out List<long> others)
        {
            others = new List<long>();
            const int max = 64;
            byte* buf = stackalloc byte[8 + 8 * max];
            int status = Native.NtQueryInformationFile(h.DangerousGetHandle(), out _, buf, 8 + 8 * max, FileProcessIdsUsingFileInformation);
            if (status == STATUS_INFO_LENGTH_MISMATCH) return true;     // more than 64 programs: certainly open elsewhere
            if (status < 0) return true;                                // unknown: the normal way
            int count = Math.Min(*(int*)buf, max);
            for (int i = 0; i < count; i++)
            {
                long id = (long)*(ulong*)(buf + 8 + 8 * i);
                if (id != OwnId) others.Add(id);
            }
            return others.Count > 0;
        }
#endif

        public const uint FSCTL_GET_NTFS_FILE_RECORD = Native.FSCTL_GET_NTFS_FILE_RECORD;

        /// <summary>
        /// How far a file's data reaches and how far it was ever written, from its record in the drive's index.  Past the
        /// written part a file reads as zeros, but its clusters still hold what was there before.  Null when found; else
        /// why not.  <paramref name="wasProtected"/> says whether Windows handed the record out as stored on the drive.
        /// </summary>
        static string ReadRecordSizes(SafeFileHandle volume, long frn, out long end, out long written, out bool wasProtected)
        {
            end = written = 0;
            wasProtected = false;
            const int size = 12 + 4096;
            byte* buf = stackalloc byte[size];
            if (!Native.DeviceIoControl(volume, FSCTL_GET_NTFS_FILE_RECORD, &frn, 8, buf, size, out uint got, IntPtr.Zero))
                return "its record could not be read";
            long gotFrn = *(long*)buf;
            int len = *(int*)(buf + 8);
            if (((ulong)gotFrn & NtfsMftScanner.RefMask) != ((ulong)frn & NtfsMftScanner.RefMask)) return "its record could not be found";
            if (len < 512 || len > 4096 || 12 + len > got) return "its record could not be read";
            return RecordSizes(buf + 12, len, frn, out end, out written, out wasProtected);
        }

        /// <summary>The unnamed data stream's sizes in a file record (tests: made-up records).  Null when found.</summary>
        internal static string RecordSizes(byte* rec, int len, long frn, out long end, out long written, out bool wasProtected)
        {
            end = written = 0;
            wasProtected = false;
            if (*(uint*)rec != NtfsMftScanner.FILE_SIGNATURE) return "its record could not be read";
            if (*(ushort*)(rec + 0x10) != (ushort)((ulong)frn >> 48)) return "its record is another file's";
            if ((*(ushort*)(rec + 0x16) & 3) != 1 || *(ulong*)(rec + 0x20) != 0) return "its record is another file's";
            wasProtected = NtfsMftScanner.Protected(rec, len);
            if (wasProtected) NtfsMftScanner.ApplyFixups(rec, len);
            bool found = false, list = false;
            long e = 0, w = 0;
            NtfsMftScanner.ForEachAttribute(rec, len, (a, type) =>
            {
                if (type == NtfsMftScanner.AT_ATTRIBUTE_LIST) list = true;
                if (type != NtfsMftScanner.AT_DATA || a[9] != 0 || found) return;
                if (a[8] == 0)
                {
                    e = w = *(uint*)(a + 0x10);       // resident: all of it is written
                    found = true;
                }
                else if (*(long*)(a + 0x10) == 0 && *(uint*)(a + 4) >= 0x40)
                {
                    e = *(long*)(a + 0x30);
                    w = *(long*)(a + 0x38);
                    found = true;
                }
            });
            if (!found) return list ? "its sizes are not in its own record" : "its record has no data";
            end = e;
            written = w;
            return null;
        }

        /// <summary>A file opened for its attributes only, and where the bytes to read lie.</summary>
        public sealed class FileMap : IDisposable
        {
            /// <summary>Kept open while the file is read: until it closes, a deleted file's clusters are not given to another.</summary>
            public SafeFileHandle Handle;
            public long Cluster;
            /// <summary>Where the first bytes lie, or all of them when the whole file is read.</summary>
            public readonly List<Run> Head = new List<Run>();
            /// <summary>Where the last bytes lie (the ends only).</summary>
            public readonly List<Run> Tail = new List<Run>();
            public void Dispose() => Handle?.Dispose();
        }

        /// <summary>
        /// Why a file must be read the normal way, or null when its bytes can be read straight from the drive: then
        /// <paramref name="map"/> says where (the first and last <paramref name="probe"/> bytes, or all of them).  Needs
        /// no administrator rights, only reading the volume does.
        /// </summary>
        public static string Examine(string path, long size, bool whole, int probe, uint serial, long cluster, long nowUtc, out FileMap map,
            SafeFileHandle volume = null, RawFiles stats = null)
        {
            map = null;
            var h = Native.CreateFileW(@"\\?\" + path, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (h.IsInvalid)
            {
                h.Dispose();
                return "could not be opened";
            }
            var m = new FileMap { Handle = h, Cluster = cluster };
            string why = null;
            if (!GetFileInformationByHandle(h, out var info)) why = "could not be opened";
            else if ((info.Attributes & NotPlain) != 0) why = "compressed, sparse, encrypted or a link";
            else if ((((long)info.SizeHigh << 32) | info.SizeLow) != size) why = "changed since the scan";
            else if (info.VolumeSerialNumber != serial) why = "on another drive";
            else if (Math.Max(info.CreationTime, info.LastWriteTime) > nowUtc - RecentMinutes * 60L * 10000000L) why = "made or changed in the last " + RecentMinutes + " minutes";
            // as an administrator (the volume at hand): how far the file was ever written, from its record
            else if (volume != null) why = WrittenInFull(volume, ((long)info.IndexHigh << 32) | info.IndexLow, size, stats);
            if (why == null)
            {
                bool mapped = whole || size <= 2L * probe
                    ? GetRuns(h, 0, (size + cluster - 1) / cluster, m.Head)
                    : GetRuns(h, 0, (probe + cluster - 1) / cluster, m.Head) && GetRuns(h, (size - probe) / cluster, (size + cluster - 1) / cluster, m.Tail);
                if (!mapped) why = "not stored plainly";
            }
            if (why != null)
            {
                m.Dispose();
                return why;
            }
            map = m;
            return null;
        }

        /// <summary>Null when the file's record says all of it was written; else why it is to be read the normal way.</summary>
        static string WrittenInFull(SafeFileHandle volume, long frn, long size, RawFiles stats)
        {
            string why = ReadRecordSizes(volume, frn, out long end, out long written, out bool wasProtected);
            if (stats != null && why == null)
            {
                if (wasProtected) Interlocked.Increment(ref stats._recordsAsStored);
                else Interlocked.Increment(ref stats._recordsFixed);
            }
            if (why != null) return why;
            if (end != size) return "changed since the scan";
            if (written < end) return "space at its end never written";
            return null;
        }

        // ------------------------------------------------------------------ a search

        sealed class Volume
        {
            public string Root = "", Device;    // "C:\", "\\.\C:"
            public uint Serial;
            public long Cluster;
            public int Sector;
            /// <summary>Why this drive is read the normal way (null: straight from the drive).</summary>
            public volatile string Off;
            /// <summary>Its first files read the same both ways: from now on its reads count without a second one.</summary>
            public volatile bool Trusted;
            public int Agreed;
        }

        readonly Dictionary<string, Volume> _volumes = new Dictionary<string, Volume>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, int> _normal = new ConcurrentDictionary<string, int>();
        readonly ConcurrentQueue<string> _differed = new ConcurrentQueue<string>();
        readonly long _now = DateTime.UtcNow.ToFileTimeUtc();
        long _raw, _checked, _opens, _openTicks, _firstOpenTicks = -1, _recordsAsStored, _recordsFixed;
        readonly ConcurrentBag<Worker> _idle = new ConcurrentBag<Worker>();
        readonly ConcurrentQueue<Worker> _workers = new ConcurrentQueue<Worker>();

        /// <summary>Tests: reads in place of the volume, for a file and where it lies (the volume needs an administrator).</summary>
        internal Func<FileMap, string, VolumeRead> ReaderForTests = null;

        RawFiles() { }

        /// <summary>For a search: null unless SpaceTide runs as an administrator (only then can a volume be read).</summary>
        public static RawFiles ForSearch() => Elevation.IsAdministrator ? new RawFiles() : null;

#if TESTS   // the developer copy only: tests and checks use them
        internal static RawFiles ForTests(Func<FileMap, string, VolumeRead> reader) => new RawFiles { ReaderForTests = reader };

        /// <summary>--check-drive-reads: every file read straight from the drive, with no trial (the check compares them all).</summary>
        internal static RawFiles ForChecks() => new RawFiles { _trustAll = true };
#endif

        bool _trustAll = false;   // only a check sets it

        /// <summary>A reader's volume handles and buffer, kept for the whole search: a volume handle can take a while to
        /// open (Windows may first write out what it has pending for the drive).</summary>
        public Worker Rent()
        {
            if (_idle.TryTake(out var w)) return w;
            w = new Worker();
            _workers.Enqueue(w);
            return w;
        }

        public void Return(Worker w)
        {
            if (w != null) _idle.Add(w);
        }

        /// <summary>At the end of a search: closes the volume handles and frees the buffers.</summary>
        public void Close()
        {
            while (_idle.TryTake(out _)) { }
            while (_workers.TryDequeue(out var w)) w.Dispose();
        }

#if TESTS   // the developer copy only: --check-drive-reads uses them
        /// <summary>Opens a worker's handle for the volume of <paramref name="path"/> ahead of time (--check-drive-reads:
        /// so that the timing is of the reads alone).  False when it cannot be opened.</summary>
        public bool Open(Worker w, string path) => Open(w, path, out _);

        /// <summary>As <see cref="Open(Worker, string)"/>, and reads the volume's first sectors through the handle:
        /// <paramref name="firstReadMs"/> is how long that took (the first read on a volume handle can take long).</summary>
        public bool Open(Worker w, string path, out double firstReadMs)
        {
            firstReadMs = 0;
            var vol = VolumeOf(path);
            if (vol.Off != null) return false;
            if (ReaderForTests != null) return true;
            var h = Handle(w, vol);
            byte* scratch = w.Buffer;
            if (h == null || scratch == null) return false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool ok = ReadAt(h, 0, scratch, Math.Max(vol.Sector, 4096));
            firstReadMs = sw.Elapsed.TotalMilliseconds;
            return ok;
        }

        /// <summary>--check-drive-reads: a file's sizes as its record has them, for the files that read differently.</summary>
        internal string RecordInfo(Worker w, string path)
        {
            var vol = VolumeOf(path);
            var vh = vol.Off == null ? Handle(w, vol) : null;
            if (vh == null) return "record not read";
            using (var h = Native.CreateFileW(@"\\?\" + path, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero,
                       Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid || !GetFileInformationByHandle(h, out var info)) return "record not read";
                string why = ReadRecordSizes(vh, ((long)info.IndexHigh << 32) | info.IndexLow, out long end, out long written, out bool stored);
                return why ?? $"record: ends at {end:N0}, written to {written:N0}{(stored ? "" : ", handed out with its sectors fixed up")}";
            }
        }

        /// <summary>How many pieces the file lies in on the drive (-1: not to be read straight from the drive).</summary>
        public int Pieces(string path, long size)
        {
            var vol = VolumeOf(path);
            if (vol.Off != null || Examine(path, size, true, 16384, vol.Serial, vol.Cluster, _now, out var map) != null) return -1;
            using (map) return map.Head.Count;
        }
#endif

        /// <summary>One reader's volume handles and buffer: each reader has its own, since reads on one handle wait for each other.</summary>
        public sealed class Worker : IDisposable
        {
            internal readonly Dictionary<string, SafeFileHandle> Handles = new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
            IntPtr _buffer;

            internal byte* Buffer
            {
                get
                {
                    if (_buffer == IntPtr.Zero)
                        _buffer = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)MaxRead, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                    return (byte*)_buffer;
                }
            }

            public void Dispose()
            {
                foreach (var h in Handles.Values) h.Dispose();
                Handles.Clear();
                Free();
                GC.SuppressFinalize(this);
            }

            void Free()
            {
                if (_buffer != IntPtr.Zero) Native.VirtualFree(_buffer, UIntPtr.Zero, Native.MEM_RELEASE);
                _buffer = IntPtr.Zero;
            }

            ~Worker() { Free(); }
        }

        /// <summary>
        /// The hash of a file's first and last <paramref name="probe"/> bytes (laid out in <paramref name="ends"/> as the
        /// normal read lays them out), or of all of it, read straight from the drive.  False, with the reason counted,
        /// when it is to be read the normal way.  <paramref name="check"/> is set while the drive is on trial: the
        /// file must then be read the normal way too, and that result passed to <see cref="Checked"/>.
        /// </summary>
        public bool TryHash(Worker w, string path, long size, bool whole, int probe, byte[] ends, DupProgress progress,
            CancellationToken ct, out ulong hash, out bool check)
        {
            bool ok = TryHash(w, path, size, whole, probe, ends, progress, ct, out hash, out check, out long alreadyCounted);
            if (alreadyCounted > 0) Interlocked.Add(ref progress.BytesHashed, -alreadyCounted);
            return ok;
        }

        // A search retries a partial failure by path. Keep the progress already reported for its prefix.
        internal bool TryHash(Worker w, string path, long size, bool whole, int probe, byte[] ends, DupProgress progress,
            CancellationToken ct, out ulong hash, out bool check, out long alreadyCounted)
        {
            hash = 0;
            check = false;
            alreadyCounted = 0;
            if (size <= 2L * probe) return Normal("small");
            var vol = VolumeOf(path);
            if (vol.Off != null) return Normal(vol.Off);
            if (whole && !vol.Trusted && !_trustAll) return Normal("drive not checked yet");
            SafeFileHandle vh = null;
            if (ReaderForTests == null && (vh = Handle(w, vol)) == null) return Normal(vol.Off ?? "the drive could not be read directly");
            string why = Examine(path, size, whole, probe, vol.Serial, vol.Cluster, _now, out var map, vh, this);
            if (why != null) return Normal(why);
            long added = 0;
            using (map)
            {
                var read = ReaderFor(w, vol, map, path);
                if (read == null) return Normal(vol.Off ?? "the drive could not be read directly");
                byte* scratch = w.Buffer;
                if (scratch == null) return Normal("no memory");
                var x = new XxHash64();
                bool ok;
                if (whole)
                {
                    var plan = Plan(map.Head, vol.Cluster, vol.Sector, 0, size);
                    if (plan == null) return Normal("not stored plainly");
                    ok = Fill(plan, read, scratch, null, 0, x, ct, n =>
                    {
                        added += n;
                        Interlocked.Add(ref progress.BytesHashed, n);
                    });
                }
                else
                {
                    var head = Plan(map.Head, vol.Cluster, vol.Sector, 0, probe);
                    var tail = Plan(map.Tail, vol.Cluster, vol.Sector, size - probe, probe);
                    if (head == null || tail == null) return Normal("not stored plainly");
                    ok = Fill(head, read, scratch, ends, 0, null, ct) && Fill(tail, read, scratch, ends, probe, null, ct);
                    if (ok)
                    {
                        x.Update(ends, 0, 2 * probe);
                        Interlocked.Add(ref progress.BytesHashed, 2 * probe);
                    }
                }
                if (!ok)
                {
                    alreadyCounted = added;
                    return Normal("a read failed");
                }
                hash = x.Digest();
            }
            Interlocked.Increment(ref _raw);
            check = !vol.Trusted;
            return true;
        }

#if TESTS   // the developer copy only: --check-drive-reads uses them
        /// <summary>--check-drive-reads: where a file's first and last bytes lie, as reads from the drive (null: why says why not).</summary>
        internal List<Piece> PlanEnds(Worker w, string path, long size, int probe, out string why)
        {
            var vol = VolumeOf(path);
            if (vol.Off != null)
            {
                why = vol.Off;
                return null;
            }
            why = Examine(path, size, false, probe, vol.Serial, vol.Cluster, _now, out var map, w != null ? Handle(w, vol) : null, this);
            if (why != null) return null;
            using (map)
            {
                var head = Plan(map.Head, vol.Cluster, vol.Sector, 0, probe);
                var tail = Plan(map.Tail, vol.Cluster, vol.Sector, size - probe, probe);
                if (head == null || tail == null)
                {
                    why = "not stored plainly";
                    return null;
                }
                head.AddRange(tail);
                return head;
            }
        }

        /// <summary>--check-drive-reads: the reads from the drive alone, with nothing opened or mapped.</summary>
        internal bool ReadOnly(Worker w, string path, List<Piece> plan)
        {
            var vol = VolumeOf(path);
            var h = vol.Off == null ? Handle(w, vol) : null;
            byte* scratch = w.Buffer;
            if (h == null || scratch == null) return false;
            foreach (var p in plan)
                if (!ReadAt(h, p.VolumeOffset, scratch, p.Length)) return false;
            return true;
        }
#endif

        /// <summary>A file of a drive on trial, read both ways: agreed or not.  One difference turns the drive's direct
        /// reads off for the rest of the search.</summary>
        public void Checked(string path, bool same)
        {
            Interlocked.Increment(ref _checked);
            var vol = VolumeOf(path);
            if (!same)
            {
                vol.Off = "read differently straight from the drive";
                _differed.Enqueue(path);
            }
            else if (Interlocked.Increment(ref vol.Agreed) >= TrialFiles && vol.Off == null) vol.Trusted = true;
        }

        bool Normal(string why)
        {
            _normal.AddOrUpdate(why, 1, (k, n) => n + 1);
            return false;
        }

        VolumeRead ReaderFor(Worker w, Volume vol, FileMap map, string path)
        {
            if (ReaderForTests != null) return ReaderForTests(map, path);
            var h = Handle(w, vol);
            if (h == null) return null;
            return (o, dst, len) => ReadAt(h, o, dst, len);
        }

        SafeFileHandle Handle(Worker w, Volume vol)
        {
            if (w.Handles.TryGetValue(vol.Root, out var h)) return h;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            h = Native.CreateFileW(vol.Device, Native.GENERIC_READ, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero);
            long took = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            Interlocked.Increment(ref _opens);
            Interlocked.Add(ref _openTicks, took);
            Interlocked.CompareExchange(ref _firstOpenTicks, took, -1);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                vol.Off = "the drive could not be opened directly (error " + err + ")";
                return null;
            }
            w.Handles[vol.Root] = h;
            return h;
        }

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

        Volume VolumeOf(string path)
        {
            string root = path.Length >= 3 && path[1] == ':' && path[2] == '\\' ? char.ToUpperInvariant(path[0]) + @":\" : "";
            lock (_volumes)
            {
                if (_volumes.TryGetValue(root, out var v)) return v;
                v = new Volume { Root = root, Device = root.Length > 0 ? @"\\.\" + root.Substring(0, 2) : null };
                var fs = new StringBuilder(64);
                uint type = root.Length > 0 ? Native.GetDriveTypeW(root) : 0;
                if (type != 2 && type != 3 && type != 6) v.Off = "not on a local drive";
                else if (!Native.GetVolumeInformationW(root, null, 0, out v.Serial, out _, out _, fs, fs.Capacity) ||
                         !string.Equals(fs.ToString(), "NTFS", StringComparison.OrdinalIgnoreCase)) v.Off = "not on an NTFS drive";
                else if (!Native.GetDiskFreeSpaceW(root, out uint spc, out uint bps, out _, out _)) v.Off = "drive size unknown";
                else
                {
                    v.Cluster = (long)spc * bps;
                    v.Sector = (int)bps;
                    if (v.Sector < 512 || v.Cluster % v.Sector != 0 || MaxRead % v.Sector != 0) v.Off = "unusual drive layout";
                }
                _volumes[root] = v;
                return v;
            }
        }

        /// <summary>For --bench-dupes and the checks: how many files were read which way, and why.</summary>
        public string Summary()
        {
            long normal = _normal.Values.Sum();
            var sb = new StringBuilder($"straight from the drive: {_raw:N0} reads ({_checked:N0} of them also the normal way, to check the drive); the normal way: {normal:N0}");
            if (normal > 0)
                sb.Append(" (" + string.Join(", ", _normal.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + " " + kv.Value.ToString("N0"))) + ")");
            if (_recordsAsStored + _recordsFixed > 0)
                sb.Append($"; file records read {_recordsAsStored + _recordsFixed:N0} ({_recordsAsStored:N0} as stored on the drive, {_recordsFixed:N0} already fixed up)");
            if (_opens > 0)
            {
                double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                sb.Append($"; the drive opened {_opens:N0} times for that, {_openTicks * ms:N0} ms in all (the first {_firstOpenTicks * ms:N0} ms)");
            }
            foreach (var p in _differed.Take(5)) sb.Append("\n  read differently: " + p);
            return sb.ToString();
        }

#if TESTS   // the developer copy only: tests and checks read them
        /// <summary>Read differently straight from the drive than the normal way (the checks: none expected).</summary>
        public int Differed => _differed.Count;
        public long RawReads => Interlocked.Read(ref _raw);
#endif
    }
}
