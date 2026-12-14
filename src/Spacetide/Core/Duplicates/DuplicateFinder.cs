using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Duplicates
{
    public sealed class DupFile
    {
        public int Node;
        public string Path = "";
        public long Modified;
        internal long Size;
        internal ulong Sample;
        internal int Bucket;
        internal bool ProgramFile;
        public bool Selected;     // marked for removal
        public string Error;
        /// <summary>Neither compressed, sparse, encrypted, a link nor in the cloud, by the scan: may be read straight from the drive.</summary>
        internal bool Plain;
        /// <summary>The file's number in the drive's index, where the scan has it (-1: not): the order files are read in.</summary>
        internal long Record = -1;
    }

    public sealed class DuplicateGroup
    {
        public long Size;
        public ulong Hash;
        public readonly List<DupFile> Files = new List<DupFile>();
        public long Wasted => Size * Math.Max(0, Files.Count - 1);
    }

    public sealed class DupOptions
    {
        internal bool LocalSsd;
        public long MinSize = 1L << 20;
        public bool SkipSystemFolders = true;
        public bool IncludeHidden = true;
        public int Threads = 4;
        /// <summary>Readers for the first pass, which mostly waits for files to open rather than for the disk.</summary>
        public int ProbeThreads = 4;
        /// <summary>As an administrator, read plain files straight from the drive (RawFiles): no antivirus check per file.
        /// The app turns it on (Settings, Scanning; on unless switched off); off here, so that a search only does it when
        /// asked to.  A file a running program changes in memory can still read differently (how-it-works.md, Finding
        /// duplicates); removal compares again, the normal way.</summary>
        public bool ReadFromDrive = false;
        // Delivered serially, once per extra copy, including copies found in a batch that is later cancelled.
        internal Action<DupFile, DupFile, bool> MatchFound;
        /// <summary>Tests: the direct reader to use (one that reads in place of the volume).</summary>
        internal RawFiles RawForTests = null;
        /// <summary>Tests: told of each file as it is about to be read (and whether whole).</summary>
        internal Action<DupFile, bool> ReadForTests = null;

        /// <summary>As many readers as the drives take.  On a spinning disk: one for whole files (more would make it go
        /// back and forth between them), four for the first look at a file - short reads here and there, which a disk
        /// asked for several at once takes in the order that suits its platter (measured on files nothing had read:
        /// 11.6 ms a file one at a time, 8.7 four at once; docs/how-it-works.md).  A few on a network share, more on
        /// an SSD.</summary>
        public static DupOptions For(IEnumerable<VolumeInfo> volumes, long minSize, bool skipSystemFolders)
        {
            var vols = volumes.ToList();
            bool hdd = vols.Any(v => v.SeekPenalty == true), network = vols.Any(v => v.Kind == DriveKind.Network);
            return new DupOptions
            {
                LocalSsd = vols.Count != 0 && vols.All(v => v.Kind == DriveKind.Fixed && v.IsNtfs && v.SeekPenalty == false),
                MinSize = minSize,
                SkipSystemFolders = skipSystemFolders,
                Threads = hdd ? 1 : network ? 4 : Math.Min(8, Math.Max(2, Environment.ProcessorCount / 2)),
                ProbeThreads = hdd ? 4 : network ? 4 : Math.Min(16, Math.Max(4, Environment.ProcessorCount)),
            };
        }
    }

    public sealed class DupProgress
    {
        public volatile string Stage = "";
        public long Candidates, Done, BytesToHash, BytesHashed;
        internal long BytesSkipped, Sampled;
        internal volatile DupFile[] Reading;
        internal volatile string GroupingPath;
        internal DupFile CurrentFile
        {
            get
            {
                var active = Reading;
                if (active != null)
                    for (int i = 0; i < active.Length; i++)
                        if (Volatile.Read(ref active[i]) is DupFile file) return file;
                return null;
            }
        }
        public double Fraction
        {
            get
            {
                long total = Interlocked.Read(ref BytesToHash);
                return total > 0 ? (Interlocked.Read(ref BytesHashed) + Interlocked.Read(ref BytesSkipped)) / (double)total
                                 : Stage == "Done" ? 1 : 0;
            }
        }
        /// <summary>Where the time went, once the search is done (--bench-dupes prints it).</summary>
        public string Summary = "";
    }

    /// <summary>
    /// Finds identical files inside a folder of a scanned tree.  Sizes come from the scan for free; only files that
    /// share a size are read: first their first and last 16 KB in one open, then the middle of large files whose ends
    /// match. Remaining candidates are hashed in full (xxHash64). The first
    /// open of a file is what costs - Windows' antivirus checks it, and the disk reads it for the first time - so the
    /// first pass opens each file once, and with more readers than the second, which waits for the disk.  (Reading plain
    /// files straight from the drive instead, as an administrator, is in RawFiles - off, see DupOptions.ReadFromDrive.)
    /// Cloud-only files are never read (that would download them) and hard links
    /// are never reported as duplicates.  Before anything is removed, each copy is compared byte-for-byte with the copy
    /// that is kept, both opened the normal way.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static partial class DuplicateFinder
    {
        internal const int Probe = 16 * 1024;

        public static string[] SystemFolders()
        {
            var list = new List<string>();
            foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string p = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(p)) list.Add(p);
            }
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrEmpty(pd)) list.Add(pd);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
            {
                list.Add(System.IO.Path.Combine(local, "Microsoft"));
                list.Add(System.IO.Path.Combine(local, "Packages"));
            }
            return list.ToArray();
        }

        // Start with a short batch; later ones amortize sorting and keep the readers busy.
        const long FirstBatchBytes = 16L << 20, BatchBytes = 4L << 30;
        internal const long MiddleProbeSize = 64L << 20;
        // A normal SSD open is expensive for a small file. For a larger file, an extra short read is
        // worthwhile when many candidates share both ends. Keep existing reads on other media and raw scans.
        readonly struct ProbeLimits
        {
            public readonly int Whole;
            public readonly long Middle;
            public ProbeLimits(bool localSsd)
            {
                Whole = localSsd ? 128 << 10 : 2 * Probe;
                Middle = localSsd ? 4L << 20 : MiddleProbeSize;
            }
        }

        const int BatchFiles = 2000;

        /// <param name="found">Called with each batch's sets as soon as they are confirmed (on a worker thread).</param>
        public static List<DuplicateGroup> Find(FileTree t, int scope, DupOptions opt, DupProgress progress, CancellationToken ct,
            Action<List<DuplicateGroup>> found = null) => Find(t, new[] { scope }, opt, progress, ct, found);

        // Callers resolve canonical, disjoint locations in the same scan before grouping any files.
        internal static List<DuplicateGroup> Find(FileTree t, int[] scopes, DupOptions opt, DupProgress progress, CancellationToken ct,
            Action<List<DuplicateGroup>> found = null)
        {
            progress.Stage = "Grouping files by size";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var summary = new List<string>();
            var excluded = new HashSet<int>();
            if (opt.SkipSystemFolders)
                foreach (var p in SystemFolders())
                {
                    int n = t.FindByPath(p);
                    if (n >= 0 && Array.IndexOf(scopes, n) < 0) excluded.Add(n);
                }

            // 1. candidates by size, straight from the scan
            // Most distinct sizes can have just one file. Keep its node inline until a second
            // file makes this size a candidate, especially on a large drive with few copies.
            var bySize = new Dictionary<long, (int First, List<int> Files)>();
            var stack = new Stack<int>();
            foreach (int scope in scopes) stack.Push(scope);
            long nextPathUpdate = 0;
            while (stack.Count > 0)
            {
                WorkPause.Point(ct);
                ct.ThrowIfCancellationRequested();
                int v = stack.Pop();
                if (clock.ElapsedMilliseconds >= nextPathUpdate)
                {
                    progress.GroupingPath = t.GetPath(v);
                    nextPathUpdate = clock.ElapsedMilliseconds + 150;
                }
                int s = t.ChildStart[v], c = t.ChildCount[v];
                for (int k = 0; k < c; k++)
                {
                    if ((k & 1023) == 0) ct.ThrowIfCancellationRequested();
                    int ch = t.ChildList[s + k];
                    var f = t.Flags[ch];
                    if ((f & NodeFlags.Directory) != 0)
                    {
                        if ((f & (NodeFlags.Junction | NodeFlags.Metadata | NodeFlags.Virtual)) != 0 || excluded.Contains(ch)) continue;
                        stack.Push(ch);
                        continue;
                    }
                    if ((f & (NodeFlags.Offline | NodeFlags.LinkDuplicate | NodeFlags.Metadata | NodeFlags.Deleted)) != 0) continue;
                    if (!opt.IncludeHidden && (f & (NodeFlags.Hidden | NodeFlags.System)) != 0) continue;
                    long size = t.Size[ch];
                    if (size < opt.MinSize || size <= 0) continue;
                    if (!bySize.TryGetValue(size, out var group)) bySize.Add(size, (ch, null));
                    else if (group.Files != null) group.Files.Add(ch);
                    else bySize[size] = (group.First, new List<int>(2) { group.First, ch });
                }
            }
            // Estimate work for the whole size group. Two quick copies can finish before a common size with
            // thousands of candidates, or a pair of disk images that takes minutes to read.
            var groups = bySize.Where(g => g.Value.Files != null).Select(g => (Size: g.Key, Files: g.Value.Files))
                .OrderBy(g => g.Size * g.Files.Count).ToList();
            int candidates = groups.Sum(g => g.Files.Count);
            bool small = candidates < RawFiles.MinFiles;
            var raw = opt.RawForTests ?? (opt.ReadFromDrive && !small ? RawFiles.ForSearch() : null);
            var limits = new ProbeLimits(opt.LocalSsd && raw == null);
            long bytesToHash = groups.Sum(g => (g.Size + (g.Size > limits.Whole ? 2L * Probe : 0)
                + (g.Size >= limits.Middle ? Probe : 0)) * g.Files.Count);
            ct.ThrowIfCancellationRequested();
            summary.Add($"sizes {clock.ElapsedMilliseconds:N0} ms ({candidates:N0} files share a size with another)");
            Interlocked.Exchange(ref progress.Candidates, candidates);
            Interlocked.Exchange(ref progress.Done, 0);
            Interlocked.Exchange(ref progress.Sampled, 0);
            Interlocked.Exchange(ref progress.BytesHashed, 0);
            Interlocked.Exchange(ref progress.BytesSkipped, 0);
            Interlocked.Exchange(ref progress.BytesToHash, bytesToHash);
            var ends = new Stage("comparing the start and end of files");
            var middle = new Stage("comparing the middle of large files");
            var whole = new Stage("comparing full contents");
            var result = new List<DuplicateGroup>();
            var readers = new Reader[Math.Min(candidates, Math.Max(1, Math.Max(opt.ProbeThreads, opt.Threads)))];
            long cap = FirstBatchBytes;
            try
            {
                for (int i = 0; i < groups.Count; cap = Math.Min(cap * 2, BatchBytes))
                {
                    var work = new List<DupFile>();
                    long bytes = 0;
                    do
                    {
                        var g = groups[i++];
                        ct.ThrowIfCancellationRequested();
                        foreach (int n in g.Files)
                        {
                            if ((work.Count & 1023) == 0) ct.ThrowIfCancellationRequested();
                            work.Add(new DupFile
                            {
                                Node = n, Size = g.Size, Bucket = g.Files[0], Path = t.GetPath(n), Modified = t.Modified[n],
                                Plain = (t.Flags[n] & (NodeFlags.Compressed | NodeFlags.Sparse | NodeFlags.Encrypted | NodeFlags.Reparse | NodeFlags.Offline)) == 0,
                                Record = t.FileId != null ? t.FileId[n] & 0xFFFFFFFFFFFFL : -1,
                            });
                        }
                        bytes += g.Size * g.Files.Count;
                    } while (i < groups.Count && bytes + groups[i].Size * groups[i].Files.Count <= cap && work.Count + groups[i].Files.Count <= BatchFiles);

                    var matches = new Matches(scopes.Length > 1 || t.IsSet, opt.MatchFound);
                    InReadingOrder(work);
                    ReadPass(work, HashMode.Ends, ends, readers, opt, limits, raw, progress, ct, matches);
                    var full = new List<DupFile>();
                    var sampleMiddle = new List<DupFile>();
                    KeepMatches(work, HashMode.Ends, limits, progress, full, sampleMiddle);
                    if (sampleMiddle.Count > 0)
                    {
                        int prior = full.Count;
                        ReadPass(sampleMiddle, HashMode.Middle, middle, readers, opt, limits, raw, progress, ct, matches);
                        KeepMatches(sampleMiddle, HashMode.Middle, limits, progress, full, null);
                        if (prior > 0 && full.Count > prior) InReadingOrder(full);
                    }
                    ReadPass(full, HashMode.Full, whole, readers, opt, limits, raw, progress, ct, matches);
                    var sets = matches.Finish();
                    if (sets.Count == 0) continue;
                    result.AddRange(sets);
                    found?.Invoke(sets);
                }
            }
            finally { progress.Reading = null; raw?.Close(); }
            result.Sort((a, b) => b.Wasted.CompareTo(a.Wasted));
            summary.Add(ends.ToString());
            if (middle.Files > 0) summary.Add(middle.ToString());
            summary.Add(whole.ToString());
            summary.Add(raw != null ? raw.Summary() : "straight from the drive: no" +
                (!opt.ReadFromDrive ? " (turned off)" : !Elevation.IsAdministrator ? " (needs administrator rights)" : $" (a small search: fewer than {RawFiles.MinFiles:N0} files to read)"));
            summary.Add($"total {clock.Elapsed.TotalSeconds:0.00} s, {result.Count:N0} sets");
            progress.Summary = string.Join("\n", summary);
            progress.Stage = "Done";
            return result;
        }

        internal enum HashMode { Ends, Full, Middle }

        /// <summary>
        /// The order a batch's files are read in.  Sizes put them in an order that is all over the drive, and on a
        /// spinning disk every file is then a long way from the one before.  By their numbers in the drive's index
        /// instead: files with numbers close together were mostly made one after another, and lie close together - as
        /// do their records, which opening a file reads.  Without those numbers, by path, which at least keeps a
        /// folder's files together.  Measured on a hard disk, the first look at files nothing had read: 16.4 ms a file
        /// in the order sizes give, 12.6 by path, 11.6 by number.  An SSD does not mind either way.
        /// </summary>
        internal static void InReadingOrder(List<DupFile> work) =>
            work.Sort((a, b) => a.Record != b.Record ? a.Record.CompareTo(b.Record) : string.CompareOrdinal(a.Path, b.Path));

        /// <summary>A reader's buffer, reusable hasher, and, for direct reads, its volume handles (kept by RawFiles for the whole search).</summary>
        sealed class Reader
        {
            public byte[] Buf;
            public XxHash64 Hasher;
            public RawFiles.Worker Raw;
        }

        /// <summary>What one pass has read over all batches, for the summary.</summary>
        sealed class Stage
        {
            readonly string _name;
            public long Files, Bytes;
            public readonly System.Diagnostics.Stopwatch Clock = new System.Diagnostics.Stopwatch();
            public Stage(string name) { _name = name; }
            public override string ToString()
            {
                double s = Math.Max(0.001, Clock.Elapsed.TotalSeconds);
                return $"{_name}: {Files:N0} files, {Format.Bytes(Bytes)} in {s:0.00} s ({Files / s:N0} files/s, {Bytes / s / (1 << 20):N0} MB/s)";
            }
        }

        /// <summary>Straight from the drive when it can be (and, while the drive is on trial, the normal way as well -
        /// that result is the one that counts), else the normal way.</summary>
        static bool TryHash(DupFile df, long size, HashMode mode, Reader r, RawFiles raw, DupProgress progress, CancellationToken ct, out ulong hash)
        {
            long alreadyCounted = 0;
            if (mode != HashMode.Middle && raw != null && df.Plain &&
                raw.TryHash(r.Raw, df.Path, size, mode == HashMode.Full, Probe, r.Buf, progress, ct, out hash, out bool check, out alreadyCounted))
            {
                if (!check) return true;
                bool ok = TryHash(df.Path, size, mode, r.Buf, new DupProgress(), ct, out ulong normal, 0, r.Hasher ?? (r.Hasher = new XxHash64()));
                if (ok) raw.Checked(df.Path, normal == hash);
                hash = normal;
                return ok;
            }
            return TryHash(df.Path, size, mode, r.Buf, progress, ct, out hash, alreadyCounted, r.Hasher ?? (r.Hasher = new XxHash64()));
        }

        const int STATUS_END_OF_FILE = unchecked((int)0xC0000011);
        const uint FILE_SEQUENTIAL_ONLY = 0x00000004, FILE_NON_DIRECTORY_FILE = 0x00000040;

        [DllImport("ntdll.dll")]
        static extern unsafe int NtReadFile(IntPtr fileHandle, IntPtr ev, IntPtr apcRoutine, IntPtr apcContext,
            out Native.IO_STATUS_BLOCK io, byte* buffer, uint length, long* byteOffset, IntPtr key);

        static unsafe bool TryOpenFastRead(string path, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            int len = path.Length;
            if (len >= 3 && path[1] == ':' && path[2] == '\\' && len < 1020 &&
                path.IndexOf('/') < 0 && path.IndexOf("..", StringComparison.Ordinal) < 0)
            {
                int total = len + 4;
                char* buf = stackalloc char[total];
                buf[0] = '\\'; buf[1] = '?'; buf[2] = '?'; buf[3] = '\\';
                fixed (char* src = path)
                    Buffer.MemoryCopy(src, buf + 4, (long)len * 2, (long)len * 2);
                var us = new Native.UNICODE_STRING
                {
                    Length = (ushort)(total * 2),
                    MaximumLength = (ushort)(total * 2),
                    Buffer = (IntPtr)buf
                };
                var oa = new Native.OBJECT_ATTRIBUTES
                {
                    Length = sizeof(Native.OBJECT_ATTRIBUTES),
                    ObjectName = (IntPtr)(&us),
                    Attributes = Native.OBJ_CASE_INSENSITIVE
                };
                return Native.NtOpenFile(out handle, Native.FILE_READ_DATA | Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE,
                    ref oa, out _, Native.FILE_SHARE_ALL,
                    Native.FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE | FILE_SEQUENTIAL_ONLY) == 0;
            }
            return false;
        }

        static unsafe bool QueryFileSize(IntPtr h, out long length)
        {
            long* info = stackalloc long[3];
            if (Native.NtQueryInformationFile(h, out _, info, 24, 5 /* FileStandardInformation */) == 0)
            {
                length = info[1];
                return true;
            }
            length = 0;
            return false;
        }

        static unsafe int ReadExactAt(IntPtr h, byte* dst, int count, long offset)
        {
            int total = 0;
            while (total < count)
            {
                long pos = offset + total;
                int status = NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, dst + total, (uint)(count - total), &pos, IntPtr.Zero);
                if (status == STATUS_END_OF_FILE) break;
                if (status != 0) return -1;
                int got = (int)io.Information.ToInt64();
                if (got <= 0) break;
                total += got;
            }
            return total;
        }

        /// <summary>The normal way: the file opened and read.</summary>
        internal static unsafe bool TryHash(string path, long size, HashMode mode, byte[] buf, DupProgress progress, CancellationToken ct, out ulong hash, long alreadyCounted = 0, XxHash64 hasher = null)
        {
            hash = 0;
            try
            {
                if (TryOpenFastRead(path, out IntPtr h))
                {
                    try { return TryHashHandle(h, size, mode, buf, hasher, progress, ct, out hash, alreadyCounted); }
                    finally { Native.NtClose(h); }
                }
                using (var safe = Native.CreateFileW(RawFiles.LongPath(path), Native.FILE_READ_DATA | Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE,
                    Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero))
                {
                    if (safe.IsInvalid) return false;
                    return TryHashHandle(safe.DangerousGetHandle(), size, mode, buf, hasher, progress, ct, out hash, alreadyCounted);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { return false; }
        }

        static unsafe bool TryHashHandle(IntPtr h, long size, HashMode mode, byte[] buf, XxHash64 hasher, DupProgress progress, CancellationToken ct, out ulong hash, long alreadyCounted)
        {
            hash = 0;
            fixed (byte* bp = buf)
            {
                if (mode == HashMode.Full && size >= 0 && size < buf.Length)
                {
                    // Single-read fast path: ask for size + 1 bytes at offset 0 so hitting EOF right at size
                    // proves the length without separate FileStandardInformation or second EOF ReadFile calls.
                    int want = (int)size + 1;
                    long pos = 0;
                    int status = NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, bp, (uint)want, &pos, IntPtr.Zero);
                    int total;
                    if (status == STATUS_END_OF_FILE) total = 0;
                    else if (status != 0) return false;
                    else total = (int)io.Information.ToInt64();

                    if (total > size) return false; // file grew since the scan
                    if (total < size)
                    {
                        int extra = ReadExactAt(h, bp + total, want - total, total);
                        if (extra < 0) return false;
                        total += extra;
                    }
                    else if (size >= 65536 && (size & 4095) == 0)
                    {
                        // Guard against a network share capping one read at an exact page multiple.
                        if (!QueryFileSize(h, out long actual) || actual != size) return false;
                    }
                    if (total > alreadyCounted)
                    {
                        long end = Math.Min(total, size);
                        if (end > alreadyCounted) Interlocked.Add(ref progress.BytesHashed, end - alreadyCounted);
                    }
                    if (total != size) return false;
                    hash = XxHash64.Hash(bp, total);
                    return true;
                }

                if (!QueryFileSize(h, out long fileLen) || fileLen != size) return false; // changed since the scan

                if (mode == HashMode.Middle)
                {
                    int read = ReadExactAt(h, bp, Probe, size / 2);
                    if (read < 0) return false;
                    Interlocked.Add(ref progress.BytesHashed, read);
                    if (read != Probe) return false;
                    hash = XxHash64.Hash(bp, read);
                    return true;
                }
                if (mode == HashMode.Ends)
                {
                    // the first and the last 16 KB, or the whole file in one read when <= 32 KB
                    int read;
                    if (size <= 2L * Probe)
                    {
                        read = ReadExactAt(h, bp, (int)size, 0);
                        if (read < 0) return false;
                    }
                    else
                    {
                        read = ReadExactAt(h, bp, Probe, 0);
                        if (read < 0) return false;
                        if (read == Probe)
                        {
                            int tail = ReadExactAt(h, bp + Probe, Probe, size - Probe);
                            if (tail < 0) return false;
                            read += tail;
                        }
                    }
                    Interlocked.Add(ref progress.BytesHashed, read);
                    if (read != Math.Min(size, 2L * Probe)) return false;
                    hash = XxHash64.Hash(bp, read);
                    return true;
                }

                var x = hasher ?? new XxHash64();
                x.Reset();
                long position = 0;
                uint chunk = (uint)buf.Length;
                while (true)
                {
                    int status = NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, bp, chunk, &position, IntPtr.Zero);
                    if (status == STATUS_END_OF_FILE) break;
                    if (status != 0) return false;
                    int r = (int)io.Information.ToInt64();
                    if (r <= 0) break;
                    WorkPause.Point(ct);   // between blocks of a large file
                    ct.ThrowIfCancellationRequested();
                    x.Update(bp, r);
                    // A retry reads the same prefix again. A growing file can run past its scanned size.
                    position += r;
                    long end = Math.Min(position, size);
                    if (end > alreadyCounted)
                    {
                        Interlocked.Add(ref progress.BytesHashed, end - alreadyCounted);
                        alreadyCounted = end;
                    }
                }
                if (position != size) return false;
                hash = x.Digest();
                return true;
            }
        }

        /// <summary>Reads <paramref name="count"/> bytes into the buffer from <paramref name="at"/> on (fewer at the end of the file).</summary>
        static int ReadFully(Stream s, byte[] buf, int count, int at = 0)
        {
            int total = 0;
            while (total < count)
            {
                int r = s.Read(buf, at + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        /// <summary>Byte-for-byte comparison (the final safety check before a copy is removed).</summary>
        public static bool FilesEqual(string a, string b, CancellationToken ct = default(CancellationToken))
        {
            using (var fa = new FileStream(RawFiles.LongPath(a), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            using (var fb = new FileStream(RawFiles.LongPath(b), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                return new CopyVerifier().EqualContents(fa, fb, ct);
            }
        }

        internal static bool VerifiedCopy(string keep, string copy, long expectedSize, out string reason) =>
            new CopyVerifier().Verify(keep, copy, expectedSize, out reason);

        // The confirmation can cover many pairs. Keep the buffers for that operation, sizing them
        // to the files seen so far. Each pair is still opened and compared afresh.
        internal enum CopyAction { Verify, Delete, HardLink }

        internal sealed class CopyVerifier
        {
            byte[] _left, _right;

            internal bool Verify(string keep, string copy, long expectedSize, out string reason)
            {
                return Act(keep, copy, expectedSize, CopyAction.Verify, null, out reason);
            }

            // Both names stay held from the comparison through the mutation. Read the ordinary data stream once.
            internal bool Act(string keep, string copy, long expectedSize, CopyAction action, FileTree tree, out string reason,
                int keeperNode = -1, int copyNode = -1)
            {
                reason = null;
                using var a = Open(keep, false);
                using var b = Open(copy, action != CopyAction.Verify);
                if (tree != null && (!Matches(tree, keeperNode, keep, a) || !Matches(tree, copyNode, copy, b)))
                { reason = "the files changed since the search"; return false; }
                var id = RawFiles.Identity(a.SafeFileHandle, out long aSize);
                var other = RawFiles.Identity(b.SafeFileHandle, out long bSize);
                if (id.HasValue && id == other) reason = "already the same file";
                // a drive that gives no file IDs (some network and add-on drives) cannot show that two names are two files:
                // the "copy" could be the kept file itself, reached by another path
                else if (!id.HasValue || !other.HasValue) reason = "the drive cannot tell whether these are two files or one file under two names";
                else if ((aSize >= 0 ? aSize : a.Length) != expectedSize || (bSize >= 0 ? bSize : b.Length) != expectedSize ||
                         !EqualContents(a, b, CancellationToken.None, expectedSize)) reason = "content changed since the search";
                else if (!Organize.OrganizeRun.SameContents(RawFiles.LongPath(copy), RawFiles.LongPath(keep), CancellationToken.None, streamsOnly: true))
                    reason = "the copy has a different named data stream";
                else if (action == CopyAction.Verify) return true;
                else if (action == CopyAction.Delete) return ScannedDelete.Unlink(b.SafeFileHandle, File.GetAttributes(RawFiles.LongPath(copy)), out reason);
                else return LinkVerified(keep, copy, b.SafeFileHandle, out reason);
                return false;
            }

            static FileStream Open(string path, bool remove)
            {
                var handle = Native.CreateFileW(RawFiles.LongPath(path), Native.GENERIC_READ | (remove ? 0x10000u : 0),
                    Native.FILE_SHARE_READ, IntPtr.Zero, Native.OPEN_EXISTING,
                    Native.FILE_FLAG_OPEN_REPARSE_POINT | Native.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
                if (handle.IsInvalid || !RawFiles.GetFileInformationByHandle(handle, out var info))
                {
                    int error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new Win32Exception(error);
                }
                if ((info.Attributes & (Native.FILE_ATTRIBUTE_DIRECTORY | Native.FILE_ATTRIBUTE_REPARSE_POINT)) != 0)
                {
                    handle.Dispose();
                    throw new IOException("The selected copy is a folder or a reparse point.");
                }
                return new FileStream(handle, FileAccess.Read, 1);
            }

            static bool Matches(FileTree tree, int node, string path, FileStream stream)
            {
                if (!Safety.CanDelete(tree, node, out _) || !RawFiles.GetFileInformationByHandle(stream.SafeFileHandle, out var info)) return false;
                ScannedDelete.CheckLocation(tree, node, path, stream.SafeFileHandle);
                long expected = tree.IdentityOf(node);
                return (expected == 0 || expected == (((long)info.IndexHigh << 32) | info.IndexLow)) &&
                    (tree.Modified[node] == 0 || tree.Modified[node] == info.LastWriteTime);
            }

            internal bool EqualContents(FileStream fa, FileStream fb, CancellationToken ct, long fixedLength = -1)
            {
                long length = fixedLength >= 0 ? fixedLength : fa.Length;
                if (fixedLength < 0 && length != fb.Length) return false;
                int block = (int)Math.Min(1 << 20, Math.Max(4096L, length));
                if (_left == null || _left.Length < block)
                {
                    int capacity = 4096;
                    while (capacity < block) capacity *= 2;
                    var left = new byte[capacity];
                    _right = new byte[capacity];
                    _left = left;
                }
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    // Both verification handles deny writes and deletion, and their lengths were checked.
                    // Other callers allow writers and continue checking through end-of-file.
                    int wanted = fixedLength >= 0 ? (int)Math.Min(block, fixedLength) : block;
                    if (wanted == 0) return fa.Read(_left, 0, 1) == 0 && fb.Read(_right, 0, 1) == 0;
                    int ra = ReadFully(fa, _left, wanted);
                    int rb = ReadFully(fb, _right, wanted);
                    if (fixedLength >= 0)
                    {
                        if (ra != wanted) return false;
                        fixedLength -= ra;
                    }
                    if (ra != rb) return false;
                    if (ra == 0) return true;
                    if (!BytesEqual(_left, _right, ra)) return false;
                }
            }
        }

        static unsafe bool BytesEqual(byte[] a, byte[] b, int n)
        {
            fixed (byte* pa = a, pb = b)
            {
                int i = 0;
                for (; i + 8 <= n; i += 8)
                    if (*(ulong*)(pa + i) != *(ulong*)(pb + i)) return false;
                for (; i < n; i++)
                    if (pa[i] != pb[i]) return false;
            }
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        public static bool ReplaceWithHardLink(string keep, string duplicate, out string error)
        {
            try { return new CopyVerifier().Act(keep, duplicate, new FileInfo(RawFiles.LongPath(keep)).Length, CopyAction.HardLink, null, out error); }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        static bool LinkVerified(string keep, string duplicate, SafeFileHandle copy, out string error)
        {
            error = null;
            string backup = Path.Combine(Path.GetDirectoryName(duplicate), ".sc-link-" + Guid.NewGuid().ToString("N"));
            var attributes = File.GetAttributes(RawFiles.LongPath(duplicate));
            if (!Rename.RenameRun.RenameHandle(copy, backup))
            { error = new Win32Exception().Message; return false; }
            if (!CreateHardLinkW(RawFiles.LongPath(duplicate), RawFiles.LongPath(keep), IntPtr.Zero))
            {
                error = new Win32Exception().Message;
                if (!Rename.RenameRun.RenameHandle(copy, duplicate)) error += ". The original copy is at " + backup;
                return false;
            }
            if (ScannedDelete.Unlink(copy, attributes, out error)) return true;
            error += ". The link was created and the original copy is at " + backup;
            return false;
        }
    }
}
