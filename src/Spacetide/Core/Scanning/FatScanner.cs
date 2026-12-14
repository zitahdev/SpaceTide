using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Fast scan of FAT12/16/32 and exFAT drives (USB sticks, SD cards, camera cards, external disks): the folders are
    /// read from the drive's sectors by <see cref="FatVolume"/> instead of being opened one by one through Windows.
    /// Needs administrator rights, as reading a drive directly does.  The tree it builds is the one a standard scan
    /// builds - the same names, sizes, allocated sizes, times and attributes (folders count only what is in them) -
    /// which <c>--check-fat</c> in the developer copy compares entry for entry on a real drive.
    /// </summary>
    public static class FatScanner
    {
        /// <summary>The method a tree records (<see cref="FileTree.ScanMethod"/>); shown as "Fast scan".</summary>
        public const string Method = "FAT direct";

        /// <summary>A FAT or exFAT drive with a letter, on this PC: what the reader can read (as an administrator).</summary>
        public static bool Supports(VolumeInfo vol) =>
            vol != null && vol.Letter != '\0' && vol.Kind != DriveKind.Network && IsFat(vol.FileSystem) &&
            vol.Root.Length == 3 && vol.Root[1] == ':';   // a drive letter, not a drive mounted in a folder

        public static bool IsFat(string fileSystem) =>
            string.Equals(fileSystem, "FAT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileSystem, "FAT32", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileSystem, "exFAT", StringComparison.OrdinalIgnoreCase);

        /// <param name="evenThroughVolume">Read through the volume when the disk under it cannot be used (only --check-fat
        /// does): measured 2.3-2.5x slower than a standard scan, so a scan takes the standard way then (<see cref="FatNotFaster"/>).</param>
        public static FileTree Scan(string rootPath, VolumeInfo vol, ScanProgress progress, CancellationToken ct, SizeMetric metric, int recentDays, bool evenThroughVolume = false)
        {
            var sw = Stopwatch.StartNew();
            progress.Method = Method;
            progress.Phase = "Reading the drive";
            FatVolume fat;
            System.Collections.Generic.List<FatVolume.Entry> entries;
            string route;
            using (var reader = new VolumeReader(@"\\.\" + vol.Letter + ":"))
            {
                route = reader.Route;
                if (route != "the disk" && !evenThroughVolume)
                    throw new FatNotFaster("the disk under the drive cannot be read directly (BitLocker To Go, or a volume that is not one plain stretch of one disk)");
                fat = FatVolume.Open(reader.Read, out string why);
                if (fat == null) throw new FatException("not a FAT or exFAT volume: " + why);
                bool usb = vol.BusType == "USB" || vol.BusType == "SD" || vol.BusType == "MMC" || vol.Kind == DriveKind.Removable;
                Tune(fat, vol.SeekPenalty == true, usb);
                string under = rootPath.Length > vol.Root.Length ? rootPath.Substring(vol.Root.Length) : "";
                var reading = fat;
                void Publish(System.Collections.Generic.List<FatVolume.Entry> found)
                {
                    progress.FatIndex = (size, days, listings) =>
                    {
                        System.Collections.Generic.List<FatVolume.Entry> copy;
                        lock (found) copy = found.GetRange(0, found.Count);
                        return Build(copy, rootPath, size, days, listings);
                    };
                }
                try
                {
                    entries = fat.ReadTree(under, ct, (n, folders) =>
                    {
                        progress.WaitWhilePaused(ct);   // told after each folder: nothing is being read then
                        if ((folders & 63) != 1) return;
                        Interlocked.Exchange(ref progress.Files, n - folders);
                        Interlocked.Exchange(ref progress.Dirs, folders);
                        Interlocked.Exchange(ref progress.Bytes, reading.AllocatedSoFar);
                    }, progress.Live?.TrackFolders == true ? Publish : null);
                }
                finally { progress.FatIndex = null; }
            }
            long readMs = sw.ElapsedMilliseconds;
            ct.ThrowIfCancellationRequested();

            progress.Phase = "Building tree";
            var tree = Build(entries, rootPath, metric, recentDays);
            sw.Stop();
            tree.Elapsed = sw.Elapsed;
            tree.ScanMethod = Method;
            tree.ScanThreads = 1;
            tree.FileSystem = vol.FileSystem;
            tree.VolumeRoot = vol.Root;
            tree.VolumeTotalBytes = vol.TotalBytes;
            tree.VolumeFreeBytes = vol.FreeBytes;
            tree.Notes.Add($"Read the {fat.Type} drive directly, through {route}: {Format.Bytes(fat.BytesRead)} in {fat.Reads:N0} reads, {readMs:N0} ms " +
                           $"({fat.Parallelism} at a time, folders within {Format.Bytes(fat.MergeGap)} of each other read together); " +
                           $"build {sw.ElapsedMilliseconds - readMs:N0} ms ({FileTree.LastBuildInfo}).");
            if (fat.Damaged > 0) tree.Notes.Add($"{fat.Damaged:N0} damaged folder entries were left out (Windows' own check of the drive, chkdsk, can repair them).");
            if (DirectoryScanner.IsVolumeRoot(rootPath, vol) && DirectoryScanner.UsedBytesNow(vol, out long usedNow))
                tree.GapAtFullScan = usedNow - tree.Alloc[tree.Root];
            progress.Phase = "Done";
            return tree;
        }

        /// <summary>
        /// How to read a drive of this kind: a spinning disk in order, one read at a time, folders close together in
        /// one read (a read costs a seek, some 8 ms - long enough to read half a MB); a USB stick or a card a few at a
        /// time (most do one thing at a time), neighbours within 32 KB together; an SSD or NVMe drive, which answers
        /// many reads at once, 32 at a time - as many as a standard scan has under way - merging only what touches:
        /// there a wider merge only reads the files' bytes between folders (measured on a 4,474-folder test drive:
        /// 66 MB read instead of 18).
        /// </summary>
        internal static void Tune(FatVolume fat, bool seekPenalty, bool usb)
        {
            if (seekPenalty) { fat.Parallelism = 1; fat.MergeGap = 512 << 10; }
            else if (usb) { fat.Parallelism = 4; fat.MergeGap = 32 << 10; }
            else { fat.Parallelism = 32; fat.MergeGap = 0; }
        }

        /// <summary>The tree of <paramref name="entries"/> (the reader's order: folders before their contents), named
        /// and timed as a standard scan names and times it.</summary>
        internal static unsafe FileTree Build(System.Collections.Generic.List<FatVolume.Entry> entries, string rootPath, SizeMetric metric, int recentDays,
            System.Collections.Generic.IDictionary<string, FileTree> listings = null)
        {
            int count = entries.Count;
            long chars = rootPath.Length;
            int parts = count < 32768 ? 1 : Math.Min(Environment.ProcessorCount, count / 16384);
            var charOffsets = new long[parts + 1];
            if (parts == 1)
            {
                for (int i = 1; i < count; i++) chars += entries[i].Name.Length;
                charOffsets[1] = chars;
            }
            else
            {
                System.Threading.Tasks.Parallel.For(0, parts, part =>
                {
                    int lo = (int)((long)count * part / parts), hi = (int)((long)count * (part + 1) / parts);
                    long sum = lo == 0 ? rootPath.Length : 0;
                    for (int i = Math.Max(1, lo); i < hi; i++) sum += entries[i].Name.Length;
                    charOffsets[part + 1] = sum;
                });
                for (int p = 0; p < parts; p++) charOffsets[p + 1] += charOffsets[p];
                chars = charOffsets[parts];
            }
            var b = new TreeBuilder(Math.Max(16, count), (int)Math.Min(int.MaxValue, Math.Max(64, chars)), trackFileIds: false);
            try
            {
                int first = b.ReserveNodes(count);
                // room for every name one byte a letter; each is narrowed as it is copied, and the few with a letter beyond
                // Latin-1 go apart afterwards (their room here stays unused)
                int nameBase = b.ReserveNames((int)chars);
                var widePerPart = new System.Collections.Generic.List<int>[parts];
                long wideChars = 0;
                b.BeginWrite();
                try
                {
                    void FillRange(int part)
                    {
                        int lo = (int)((long)count * part / parts), hi = (int)((long)count * (part + 1) / parts);
                        int name = nameBase + (int)charOffsets[part];
                        System.Collections.Generic.List<int> wide = null;
                        long wideSum = 0;
                        byte* names = b.Names.Ptr;
                        int* parent = b.Parent.Ptr, nameStart = b.NameStart.Ptr;
                        ushort* nameLen = b.NameLen.Ptr;
                        NodeFlags* flagsPtr = b.Flags.Ptr;
                        long* sizePtr = b.Size.Ptr, allocPtr = b.Alloc.Ptr, modPtr = b.Modified.Ptr;
                        for (int i = lo; i < hi; i++)
                        {
                            var e = entries[i];
                            int id = first + i;
                            string n = i == 0 ? rootPath : e.Name;
                            bool narrow;
                            fixed (char* letters = n) narrow = Letters.TryNarrow(letters, names + name, n.Length);
                            if (narrow)
                            {
                                nameStart[id] = name;
                                name += n.Length;
                            }
                            else
                            {
                                (wide ?? (wide = new System.Collections.Generic.List<int>())).Add(i);
                                wideSum += n.Length;
                            }
                            nameLen[id] = (ushort)Math.Min(n.Length, ushort.MaxValue);
                            parent[id] = i == 0 ? -1 : first + e.Parent;
                            var flags = NodeFlags.Exists | DirectoryScanner.MapAttributes((uint)e.Attributes, 0);
                            if (e.IsDirectory) flags |= NodeFlags.Directory;
                            flagsPtr[id] = i == 0 ? NodeFlags.Exists | NodeFlags.Directory : flags;
                            sizePtr[id] = e.Size;
                            allocPtr[id] = e.Allocated;
                            modPtr[id] = e.Modified;
                        }
                        widePerPart[part] = wide;
                        if (wideSum != 0) Interlocked.Add(ref wideChars, wideSum);
                    }
                    if (parts == 1) FillRange(0);
                    else System.Threading.Tasks.Parallel.For(0, parts, FillRange);
                }
                finally { b.EndWrite(); }
                if (wideChars > 0)
                {
                    int wide = b.ReserveWide((int)wideChars);
                    b.BeginWrite();
                    try
                    {
                        char* widePtr = b.WideNames.Ptr;
                        for (int part = 0; part < parts; part++)
                        {
                            var list = widePerPart[part];
                            if (list == null) continue;
                            foreach (int i in list)
                            {
                                string n = i == 0 ? rootPath : entries[i].Name;
                                if (n.Length > 0)
                                    fixed (char* sp = n) Buffer.MemoryCopy(sp, widePtr + wide, (long)n.Length * sizeof(char), (long)n.Length * sizeof(char));
                                b.NameStart[first + i] = ~wide;
                                wide += n.Length;
                            }
                        }
                    }
                    finally { b.EndWrite(); }
                }
                // the top folder's own time as a standard scan takes it (the root of a FAT drive has no entry of its own)
                try { b.Modified[first] = Directory.GetLastWriteTimeUtc(rootPath).ToFileTimeUtc(); } catch { }
                if (listings != null) LiveScan.AddListings(b, first, rootPath, listings);
                var tree = FileTree.Build(b, first, rootPath, metric, recentDays);
                b = null;
                return tree;
            }
            finally { b?.Dispose(); }
        }

        /// <summary>
        /// The drive's sectors, read-only, from several threads at once: each thread has its own handle and its own
        /// buffer (Windows does one read at a time per handle opened this way).  A drive opened without Windows' cache
        /// is read only in whole sectors, into memory aligned to them, so each read is widened to whole 4 KB pieces (a
        /// multiple of every sector size) and the part asked for is copied out.
        /// </summary>
        sealed unsafe class VolumeReader : IDisposable
        {
            readonly ThreadLocal<Worker> _workers;
            readonly long _base;   // where the volume starts on the disk (the disk route), else 0

            /// <summary>"the disk" or "the volume": the route the reads take (see <see cref="ChooseRoute"/>).</summary>
            public string Route { get; }

            public VolumeReader(string volumePath)
            {
                // the volume route first: it is always there, and it says "access denied" before any reading
                var first = new Worker(volumePath, 0);
                string disk = ChooseRoute(first, out long start);
                if (disk != null)
                {
                    first.Dispose();
                    _base = start;
                    Route = "the disk";
                    _workers = new ThreadLocal<Worker>(() => new Worker(disk, start), trackAllValues: true);
                }
                else
                {
                    Route = "the volume";
                    bool used = false;
                    _workers = new ThreadLocal<Worker>(() =>
                    {
                        if (!used) { used = true; return first; }
                        return new Worker(volumePath, 0);
                    }, trackAllValues: true);
                }
                _ = _workers.Value;
            }

            const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;

            /// <summary>
            /// The disk under the volume, when reads can go there: a mounted FAT or exFAT volume answers reads of the
            /// volume itself one at a time (measured on a test drive: 32 at once took as long as one by one), the disk
            /// many at once.  Only when the volume is one plain stretch of one disk and its first 64 KB - the boot sector
            /// and the start of the allocation table - read the same both ways: not on BitLocker To Go (the disk holds
            /// ciphertext), nor on anything else that translates.  Null keeps the volume route.
            /// </summary>
            static string ChooseRoute(Worker volume, out long start)
            {
                start = 0;
                try
                {
                    byte* ext = stackalloc byte[64];
                    if (!Native.DeviceIoControl(volume.Handle, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, ext, 64, out _, IntPtr.Zero)) return null;
                    if (*(uint*)ext != 1) return null;
                    uint disk = *(uint*)(ext + 8);
                    long at = *(long*)(ext + 16);
                    if (at < 0 || at % 512 != 0) return null;   // the worker aligns each read itself
                    string path = @"\\.\PhysicalDrive" + disk;
                    using (var w = new Worker(path, at))
                    {
                        var a = new byte[64 * 1024];
                        var b = new byte[64 * 1024];
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            volume.Read(0, a, a.Length);
                            w.Read(0, b, b.Length);
                            if (System.Linq.Enumerable.SequenceEqual(a, b)) { start = at; return path; }
                        }
                    }
                }
                catch { }
                return null;
            }

            public void Read(long offset, byte[] buffer, int count) => _workers.Value.Read(offset, buffer, count);

            public void Dispose()
            {
                foreach (var w in _workers.Values) w.Dispose();
                _workers.Dispose();
            }

            sealed unsafe class Worker : IDisposable
            {
                const int Align = 4096, Chunk = 1 << 20;   // per worker (32 of them on an SSD): larger reads go in 1 MB steps
                readonly SafeFileHandle _h;
                readonly IntPtr _buf;
                readonly long _base;   // the volume's first byte on what this handle reads (0 on the volume itself)

                public SafeFileHandle Handle => _h;

                public Worker(string path, long baseOffset)
                {
                    _base = baseOffset;
                    bool disk = path.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase);
                    _h = Native.CreateFileW(path, Native.GENERIC_READ, disk ? Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE : Native.FILE_SHARE_ALL, IntPtr.Zero,
                        Native.OPEN_EXISTING, Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero);
                    if (_h.IsInvalid)
                    {
                        int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                        _h.Dispose();
                        throw new FatException(err == 5 ? "access denied opening the drive (administrator rights are required)" : "could not open the drive (error " + err + ")");
                    }
                    _buf = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(Chunk + Align), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                    if (_buf == IntPtr.Zero) { _h.Dispose(); throw new OutOfMemoryException(); }
                }

                public void Read(long offset, byte[] buffer, int count)
                {
                    int done = 0;
                    while (done < count)
                    {
                        long at = _base + offset + done;
                        long start = at / Align * Align;
                        int skip = (int)(at - start);
                        int want = Math.Min(count - done, Chunk - skip);
                        int len = (skip + want + Align - 1) / Align * Align;
                        int got = ReadAligned(start, len);
                        if (got < skip + want) throw new FatException($"the drive could not be read at {at:N0} (got {Math.Max(0, got - skip):N0} of {want:N0} bytes)");
                        System.Runtime.InteropServices.Marshal.Copy(_buf + skip, buffer, done, want);
                        done += want;
                    }
                }

                int ReadAligned(long offset, int len)
                {
                    int done = 0;
                    while (done < len)
                    {
                        long o = offset + done;
                        var ov = new NativeOverlapped { OffsetLow = (int)(o & 0xFFFFFFFF), OffsetHigh = (int)(o >> 32) };
                        if (!Native.ReadFile(_h, (byte*)_buf + done, (uint)(len - done), out uint got, &ov) || got == 0) break;
                        done += (int)got;
                    }
                    return done;
                }

                public void Dispose()
                {
                    Native.VirtualFree(_buf, UIntPtr.Zero, Native.MEM_RELEASE);
                    _h.Dispose();
                }
            }
        }
    }
}
