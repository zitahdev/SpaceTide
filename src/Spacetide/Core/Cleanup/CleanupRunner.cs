using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Spacetide.Core.Duplicates;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Cleanup
{
    /// <summary>
    /// Measures and empties cache / temp folders.  Rules: a file is only deleted if both its creation and its last
    /// write time are older than the cut-off (so files an installer just extracted are left alone); junctions and
    /// symbolic links are never followed or deleted; files in use are skipped; the folder itself is never removed.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static unsafe partial class CleanupRunner
    {
        public sealed class Result
        {
            public long Bytes;
            public int Files, Failed, Skipped;
            public readonly List<string> Errors = new List<string>();
        }

        /// <summary>What a running clean-up has done so far; read by the progress display while the work goes on.</summary>
        public sealed class Progress
        {
            public long Bytes;        // freed
            internal Action<string, long> Removed;
            public long Handled;      // bytes of every file dealt with, removed or not (drives the progress bar)
            public long Files;        // removed
            public volatile string Current = "";   // a file that was just removed
        }

        const uint ATTR_DIRECTORY = 0x10, ATTR_REPARSE = 0x400, ATTR_RECALL = 0x400000 | 0x40000 | 0x1000;
        const int DirBufferBytes = 256 * 1024;
        const int MaxOpenDirRefs = 2048;

        // Cached per drive root so measuring 20+ cleanup items does not issue DeviceIoControl per folder,
        // and a shared helper-thread budget per drive so measuring all items at once does not contend on Windows' NTFS open lock.
        sealed class DriveBudget
        {
            public readonly int MaxThreads;
            public int ActiveHelpers;
            public DriveBudget(int maxThreads) { MaxThreads = maxThreads; }

            public bool TryAcquireHelper()
            {
                while (true)
                {
                    int cur = Volatile.Read(ref ActiveHelpers);
                    if (cur >= MaxThreads) return false;
                    if (Interlocked.CompareExchange(ref ActiveHelpers, cur + 1, cur) == cur) return true;
                }
            }

            public void ReleaseHelper() => Interlocked.Decrement(ref ActiveHelpers);
        }

        static readonly ConcurrentDictionary<string, DriveBudget> _budgetByRoot = new ConcurrentDictionary<string, DriveBudget>(StringComparer.OrdinalIgnoreCase);

        static DriveBudget BudgetFor(string folder)
        {
            string root = Path.GetPathRoot(folder) ?? "";
            return _budgetByRoot.GetOrAdd(root, _ => new DriveBudget(FastDelete.DefaultThreads(folder)));
        }

        static int ThreadsFor(string folder) => BudgetFor(folder).MaxThreads;

        static string Long(string p) => p.StartsWith(@"\\?\") ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static char Fold(char c) => (uint)(c - 'A') <= ('Z' - 'A') ? (char)(c | 32) : (c < 128 ? c : char.ToLowerInvariant(c));

        public static bool Matches(string name, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern == "*") return true;
            if (string.IsNullOrEmpty(name)) return GlobEmpty(pattern);
            fixed (char* s = name)
                return GlobPtr(s, name.Length, pattern, patternLowered: false);
        }

        static bool GlobEmpty(string p)
        {
            for (int i = 0; i < p.Length; i++) if (p[i] != '*') return false;
            return true;
        }

        static bool GlobPtr(char* s, int slen, string p, bool patternLowered)
        {
            int si = 0, pi = 0, plen = p.Length, starPi = -1, starSi = 0;
            while (si < slen)
            {
                if (pi < plen)
                {
                    char pc = p[pi];
                    if (pc == '*')
                    {
                        starPi = pi++;
                        starSi = si;
                        continue;
                    }
                    if (pc == '?' || (patternLowered ? pc : Fold(pc)) == Fold(s[si]))
                    {
                        si++;
                        pi++;
                        continue;
                    }
                }
                if (starPi >= 0)
                {
                    pi = starPi + 1;
                    si = ++starSi;
                    continue;
                }
                return false;
            }
            while (pi < plen && p[pi] == '*') pi++;
            return pi == plen;
        }

        static bool IsExcluded(char* name, int chars, string[] exclude)
        {
            for (int i = 0; i < exclude.Length; i++)
            {
                string ex = exclude[i];
                if (ex == null || ex.Length != chars) continue;
                int j = 0;
                for (; j < chars; j++)
                    if (Fold(name[j]) != Fold(ex[j])) break;
                if (j == chars) return true;
            }
            return false;
        }

        static IntPtr OpenDirPath(string folder)
        {
            string nt = folder.StartsWith(@"\\?\") ? @"\??\" + folder.Substring(4)
                      : folder.StartsWith(@"\\") ? @"\??\UNC\" + folder.Substring(2)
                      : @"\??\" + folder;
            if (nt.Length >= short.MaxValue) return IntPtr.Zero;
            fixed (char* p = nt)
                return Native.OpenDirectory(IntPtr.Zero, p, nt.Length, out IntPtr h) == 0 ? h : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static IntPtr OpenDirRelative(IntPtr parent, string name)
        {
            if (name.Length == 0 || name.Length >= short.MaxValue) return IntPtr.Zero;
            fixed (char* p = name)
                return Native.OpenDirectory(parent, p, name.Length, out IntPtr h) == 0 ? h : IntPtr.Zero;
        }

        public static Result Measure(string folder, string pattern, TimeSpan minAge, CancellationToken ct = default(CancellationToken), string[] excludeDirs = null) =>
            Walk(folder, pattern, DateTime.UtcNow - minAge, delete: false, ct, excludeDirs);

        public static Result Clean(string folder, string pattern, TimeSpan minAge, CancellationToken ct = default(CancellationToken), string[] excludeDirs = null, Progress progress = null) =>
            Walk(folder, pattern, DateTime.UtcNow - minAge, delete: true, ct, excludeDirs, progress);

        struct Candidate
        {
            public string Path;
            public long Size, Created, Modified, FileId;
        }

        struct OldDir
        {
            public string Path;
            public long Newest, Created, FileId;
            public int Depth;
        }

        /// <summary>
        /// Lists what qualifies (age, pattern, exclusions) in one pass, then deletes the files in parallel and finally
        /// removes old, now-empty sub folders deepest first.
        /// </summary>
        static Result Walk(string folder, string pattern, DateTime cutoffUtc, bool delete, CancellationToken ct, string[] excludeDirs, Progress progress = null)
        {
            var r = new Result();
            if (string.IsNullOrEmpty(folder)) return r;
            ct.ThrowIfCancellationRequested();
            folder = Path.GetFullPath(folder);
            if (IgnoredPaths.Current.Hides(folder)) return r;
            if (delete && string.Equals(folder.TrimEnd('\\'), Path.GetPathRoot(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            { r.Failed++; r.Errors.Add("A drive root cannot be cleaned."); return r; }
            if (folder.Length > Path.GetPathRoot(folder).Length) folder = folder.TrimEnd('\\');
            if (File.Exists(folder))
            {
                // a single file target (e.g. MEMORY.DMP)
                WalkFile(folder, r, cutoffUtc, delete);
                if (delete && progress != null)
                {
                    Interlocked.Add(ref progress.Bytes, r.Bytes);
                    Interlocked.Add(ref progress.Handled, r.Bytes);
                    Interlocked.Add(ref progress.Files, r.Files);
                    progress.Current = folder;
                    if (r.Files > 0) progress.Removed?.Invoke(folder, r.Bytes);
                }
                return r;
            }
            if (!Directory.Exists(folder)) return r;
            long cutoff = cutoffUtc.ToFileTimeUtc();
            // Only the collector tracks full paths. Keep the handle-only fast path everywhere else.
            if (!delete && !IgnoredPaths.Current.Below(folder))
            {
                MeasureTree(folder, pattern, cutoff, excludeDirs, r, ct);
                return r;
            }

            var files = new List<Candidate>();
            var dirs = new List<OldDir>();
            Collect(folder, pattern, cutoff, excludeDirs, r, ct, files, delete ? dirs : null);
            if (!delete)
            {
                r.Files = files.Count;
                foreach (var file in files) r.Bytes += file.Size;
                return r;
            }

            using var drive = Anchor(folder, out int rootLength);
            if (drive.IsInvalid) { r.Failed += files.Count; return r; }
            IntPtr anchor = drive.DangerousGetHandle();
            long bytes = 0;
            int deleted = 0, failed = 0;
            var opts = new ParallelOptions { MaxDegreeOfParallelism = ThreadsFor(folder), CancellationToken = ct };
            Parallel.ForEach(files, opts, f =>
            {
                WorkPause.Point(ct);
                if (ct.IsCancellationRequested) return;
                bool gone = RemovePreviewedFile(anchor, rootLength, f, cutoff);
                if (progress != null)
                {
                    Interlocked.Add(ref progress.Handled, f.Size);
                    if (gone)
                    {
                        Interlocked.Add(ref progress.Bytes, f.Size);
                        Interlocked.Increment(ref progress.Files);
                        progress.Current = f.Path;
                        progress.Removed?.Invoke(f.Path, f.Size);
                    }
                }
                if (gone)
                {
                    Interlocked.Add(ref bytes, f.Size);
                    Interlocked.Increment(ref deleted);
                }
                else
                {
                    Interlocked.Increment(ref failed); // usually "in use"
                    string msg = f.Path + ": changed, in use, or could not be removed";
                    lock (r.Errors) if (r.Errors.Count < 10) r.Errors.Add(msg);
                }
            });
            r.Bytes += bytes;
            r.Files += deleted;
            r.Failed += failed;
            // Remove sub folders that are now empty and old enough (RemoveDirectory fails if anything is left).
            dirs.Sort((a, b) => b.Depth.CompareTo(a.Depth));
            foreach (var d in dirs)
            {
                WorkPause.Point(ct);
                ct.ThrowIfCancellationRequested();
                if (d.Newest <= cutoff && RemovePreviewedFile(anchor, rootLength,
                    new Candidate { Path = d.Path, FileId = d.FileId, Created = d.Created }, cutoff, directory: true))
                    progress?.Removed?.Invoke(d.Path, -1);
            }
            return r;
        }

        static void WalkFile(string path, Result r, DateTime cutoffUtc, bool delete)
        {
            try
            {
                using var h = Native.CreateFileW(Long(path), Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero,
                    Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                if (h.IsInvalid || !RawFiles.GetFileInformationByHandle(h, out var info)) { r.Failed++; return; }
                long cutoff = cutoffUtc.ToFileTimeUtc();
                if ((info.Attributes & (ATTR_REPARSE | ATTR_DIRECTORY | ATTR_RECALL)) != 0 ||
                    Math.Max(info.CreationTime, info.LastWriteTime) > cutoff) { r.Skipped++; return; }
                var file = new Candidate { Path = path, Created = info.CreationTime, Modified = info.LastWriteTime,
                    Size = ((long)info.SizeHigh << 32) | info.SizeLow, FileId = ((long)info.IndexHigh << 32) | info.IndexLow };
                if (!delete) { r.Bytes += file.Size; r.Files++; return; }
                using var drive = Anchor(path, out int rootLength);
                if (!drive.IsInvalid && RemovePreviewedFile(drive.DangerousGetHandle(), rootLength, file, cutoff)) { r.Bytes += file.Size; r.Files++; }
                else r.Failed++;
            }
            catch (Exception ex)
            {
                r.Failed++;
                if (r.Errors.Count < 10) r.Errors.Add(path + ": " + ex.Message);
            }
        }

        /// <summary>Shared open-handle counter kept GC-safe without pinning a managed state object.</summary>
        sealed class OpenCounter { public int Count; }

        /// <summary>Ref-counted open parent directory handle shared by its queued children so every child opens relative to its parent.</summary>
        sealed class DirRef
        {
            public readonly IntPtr Handle;
            public int RefCount;
            readonly OpenCounter _open;

            public DirRef(IntPtr handle, int refs, OpenCounter open)
            {
                Handle = handle;
                RefCount = refs;
                _open = open;
                Interlocked.Increment(ref open.Count);
            }

            public void Release()
            {
                if (Interlocked.Decrement(ref RefCount) == 0)
                {
                    Native.NtClose(Handle);
                    Interlocked.Decrement(ref _open.Count);
                }
            }
        }

        struct MeasureBatch
        {
            public DirRef Parent;
            public string[] Names;
            public int Start;
            public int Count;
            public int Depth;
        }

        sealed class MeasureState
        {
            public readonly object Sync = new object();
            public readonly Stack<MeasureBatch> Stack = new Stack<MeasureBatch>(256);
            public readonly string LowerPattern;
            public readonly bool MatchAll;
            public readonly bool Recurse;
            public readonly long Cutoff;
            public readonly string[] Exclude;
            public readonly CancellationToken Ct;
            public readonly DriveBudget Budget;
            public readonly int MaxHelpers;
            public readonly OpenCounter OpenRefs = new OpenCounter();
            public int InFlight;
            public int Waiters;
            public int HelpersStarted;
            public volatile bool Stop;
            public long Bytes;
            public int Files;
            public int Skipped;
            public List<Task> Helpers;

            public MeasureState(string pattern, long cutoff, string[] exclude, DriveBudget budget, CancellationToken ct)
            {
                MatchAll = string.IsNullOrEmpty(pattern) || pattern == "*";
                LowerPattern = MatchAll ? null : pattern.ToLowerInvariant();
                Recurse = pattern == null;
                Cutoff = cutoff;
                Exclude = exclude;
                Budget = budget;
                MaxHelpers = Math.Max(0, budget.MaxThreads - 1);
                Ct = ct;
            }
        }

        /// <summary>
        /// Zero-allocation measurement walk: queries FileDirectoryInformation (64-byte header, no FileId needed) into
        /// one 256 KB buffer per worker thread, opens subdirectories relative to their parent handle (avoiding full-path
        /// kernel walks), batches wide sibling lists to cut lock/atomic traffic, and sums qualifying file sizes directly.
        /// </summary>
        static void MeasureTree(string root, string pattern, long cutoff, string[] exclude, Result r, CancellationToken ct)
        {
            if (IgnoredPaths.Current.Hides(root)) return;
            IntPtr rootHandle = OpenDirPath(root);
            if (rootHandle == IntPtr.Zero)
            {
                r.Failed++;
                if (r.Errors.Count < 10) r.Errors.Add(root + ": access denied");
                return;
            }

            // Single-folder pattern scan (e.g. thumbcache_*.db): never recurses, run directly on this thread.
            if (pattern != null)
            {
                IntPtr buf = Marshal.AllocHGlobal(64 * 1024);
                try
                {
                    bool matchAll = string.IsNullOrEmpty(pattern) || pattern == "*";
                    string lowerPattern = matchAll ? null : pattern.ToLowerInvariant();
                    long bytes = 0;
                    int files = 0, skipped = 0;
                    ScanMeasureDir(rootHandle, 0, (byte*)buf, 64 * 1024, matchAll, lowerPattern, false, cutoff, exclude,
                        null, ref bytes, ref files, ref skipped);
                    r.Bytes += bytes;
                    r.Files += files;
                    r.Skipped += skipped;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    Native.NtClose(rootHandle);
                }
                return;
            }

            var budget = BudgetFor(root);
            var state = new MeasureState(pattern, cutoff, exclude, budget, ct) { InFlight = 1 };
            Exception failure = null;

            try
            {
                MeasureWorker(state, rootHandle, 0, isHelper: false);
            }
            catch (Exception ex)
            {
                failure = ex;
                lock (state.Sync)
                {
                    state.Stop = true;
                    Monitor.PulseAll(state.Sync);
                }
            }
            finally
            {
                List<Task> helpers;
                lock (state.Sync) helpers = state.Helpers;
                if (helpers != null)
                {
                    try { Task.WaitAll(helpers.ToArray()); }
                    catch (AggregateException ae)
                    {
                        if (failure == null) failure = ae.InnerException ?? ae;
                    }
                }
                // Release any unconsumed handles if cancelled or faulted.
                lock (state.Sync)
                {
                    while (state.Stack.Count > 0)
                        state.Stack.Pop().Parent?.Release();
                }
            }

            if (failure != null)
            {
                if (failure is OperationCanceledException) ct.ThrowIfCancellationRequested();
                throw failure;
            }
            ct.ThrowIfCancellationRequested();

            r.Bytes += state.Bytes;
            r.Files += state.Files;
            r.Skipped += state.Skipped;
        }

        static void MeasureWorker(MeasureState state, IntPtr initialHandle, int initialDepth, bool isHelper)
        {
            IntPtr bufPtr = Marshal.AllocHGlobal(DirBufferBytes);
            byte* buf = (byte*)bufPtr;
            var subDirs = new List<string>(32);
            long localBytes = 0;
            int localFiles = 0, localSkipped = 0;

            bool holdingWork = initialHandle != IntPtr.Zero;
            bool failed = false;

            try
            {
                if (initialHandle != IntPtr.Zero)
                    ProcessMeasureHandle(state, initialHandle, initialDepth, buf, subDirs, ref localBytes, ref localFiles, ref localSkipped);

                while (true)
                {
                    MeasureBatch batch;
                    lock (state.Sync)
                    {
                        if (holdingWork)
                        {
                            holdingWork = false;
                            if (--state.InFlight == 0)
                            {
                                Monitor.PulseAll(state.Sync);
                                break;
                            }
                        }
                        while (state.Stack.Count == 0)
                        {
                            if (state.InFlight == 0 || state.Stop) goto Done;
                            state.Waiters++;
                            Monitor.Wait(state.Sync);
                            state.Waiters--;
                        }
                        batch = state.Stack.Pop();
                        holdingWork = true;
                    }

                    try
                    {
                        int end = batch.Start + batch.Count;
                        IntPtr parentH = batch.Parent.Handle;
                        for (int i = batch.Start; i < end; i++)
                        {
                            WorkPause.Point(state.Ct);
                            if (state.Ct.IsCancellationRequested) { state.Stop = true; break; }
                            IntPtr child = OpenDirRelative(parentH, batch.Names[i]);
                            if (child != IntPtr.Zero)
                                ProcessMeasureHandle(state, child, batch.Depth, buf, subDirs, ref localBytes, ref localFiles, ref localSkipped);
                        }
                    }
                    finally
                    {
                        batch.Parent.Release();
                    }
                    if (state.Stop) break;
                }
            Done:;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (holdingWork || failed)
                {
                    lock (state.Sync)
                    {
                        if (holdingWork) state.InFlight--;
                        if (failed || state.Ct.IsCancellationRequested) state.Stop = true;
                        if (state.InFlight == 0 || state.Stop) Monitor.PulseAll(state.Sync);
                    }
                }
                if (isHelper) state.Budget.ReleaseHelper();
                Marshal.FreeHGlobal(bufPtr);
                if (localBytes != 0) Interlocked.Add(ref state.Bytes, localBytes);
                if (localFiles != 0) Interlocked.Add(ref state.Files, localFiles);
                if (localSkipped != 0) Interlocked.Add(ref state.Skipped, localSkipped);
            }
        }

        static void ProcessMeasureHandle(MeasureState state, IntPtr h, int depth, byte* buf, List<string> subDirs,
            ref long localBytes, ref int localFiles, ref int localSkipped)
        {
            try
            {
                while (h != IntPtr.Zero)
                {
                    WorkPause.Point(state.Ct);
                    if (state.Ct.IsCancellationRequested) { state.Stop = true; return; }

                    subDirs.Clear();
                    ScanMeasureDir(h, depth, buf, DirBufferBytes, state.MatchAll, state.LowerPattern, state.Recurse,
                        state.Cutoff, state.Exclude, subDirs, ref localBytes, ref localFiles, ref localSkipped);

                    int count = subDirs.Count;
                    if (count == 0)
                    {
                        Native.NtClose(h);
                        h = IntPtr.Zero;
                        return;
                    }
                    if (count == 1)
                    {
                        IntPtr child = OpenDirRelative(h, subDirs[0]);
                        Native.NtClose(h);
                        h = child;
                        depth++;
                        continue;
                    }

                    if (Volatile.Read(ref state.OpenRefs.Count) < MaxOpenDirRefs)
                    {
                        // Group wide sibling lists into small batches so workers do not contend per folder.
                        int remain = count - 1;
                        int maxBatches = Math.Max(1, state.MaxHelpers * 2);
                        int batchSize = remain <= maxBatches ? 1 : Math.Min(16, (remain + maxBatches - 1) / maxBatches);
                        int numBatches = (remain + batchSize - 1) / batchSize;

                        IntPtr parentH = h;
                        h = IntPtr.Zero;
                        var dref = new DirRef(parentH, numBatches + 1, state.OpenRefs);
                        string[] names = subDirs.ToArray();
                        int nextDepth = depth + 1;

                        lock (state.Sync)
                        {
                            for (int start = 1 + (numBatches - 1) * batchSize; start >= 1; start -= batchSize)
                            {
                                int len = Math.Min(batchSize, count - start);
                                state.Stack.Push(new MeasureBatch { Parent = dref, Names = names, Start = start, Count = len, Depth = nextDepth });
                            }
                            state.InFlight += numBatches;
                            if (state.Waiters > 0) Monitor.PulseAll(state.Sync);
                            if (state.HelpersStarted < state.MaxHelpers)
                            {
                                int want = Math.Min(state.MaxHelpers - state.HelpersStarted, state.Stack.Count);
                                for (int t = 0; t < want; t++)
                                {
                                    if (!state.Budget.TryAcquireHelper()) break;
                                    if (state.Helpers == null) state.Helpers = new List<Task>(state.MaxHelpers);
                                    state.HelpersStarted++;
                                    state.Helpers.Add(Task.Run(() => MeasureWorker(state, IntPtr.Zero, 0, isHelper: true)));
                                }
                            }
                        }

                        IntPtr child = OpenDirRelative(parentH, names[0]);
                        dref.Release();
                        h = child;
                        depth = nextDepth;
                    }
                    else
                    {
                        string[] copy = subDirs.ToArray();
                        WalkMeasureInline(state, h, copy, depth + 1, buf, ref localBytes, ref localFiles, ref localSkipped);
                        Native.NtClose(h);
                        h = IntPtr.Zero;
                        return;
                    }
                }
            }
            finally
            {
                if (h != IntPtr.Zero) Native.NtClose(h);
            }
        }

        static void WalkMeasureInline(MeasureState state, IntPtr parentHandle, string[] names, int depth, byte* buf,
            ref long localBytes, ref int localFiles, ref int localSkipped)
        {
            var subDirs = new List<string>(16);
            for (int i = 0; i < names.Length; i++)
            {
                WorkPause.Point(state.Ct);
                if (state.Ct.IsCancellationRequested) { state.Stop = true; return; }
                IntPtr child = OpenDirRelative(parentHandle, names[i]);
                if (child == IntPtr.Zero) continue;
                try
                {
                    subDirs.Clear();
                    ScanMeasureDir(child, depth, buf, DirBufferBytes, state.MatchAll, state.LowerPattern, state.Recurse,
                        state.Cutoff, state.Exclude, subDirs, ref localBytes, ref localFiles, ref localSkipped);
                    if (subDirs.Count > 0)
                        WalkMeasureInline(state, child, subDirs.ToArray(), depth + 1, buf, ref localBytes, ref localFiles, ref localSkipped);
                }
                finally
                {
                    Native.NtClose(child);
                }
            }
        }

        static void ScanMeasureDir(IntPtr h, int depth, byte* buf, int bufBytes, bool matchAll, string lowerPattern, bool recurse,
            long cutoff, string[] exclude, List<string> subDirs, ref long localBytes, ref int localFiles, ref int localSkipped)
        {
            byte restart = 1;
            while (true)
            {
                int status = Native.NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, buf, (uint)bufBytes,
                    Native.FileDirectoryInformation, 0, IntPtr.Zero, restart);
                restart = 0;
                if (status != Native.STATUS_SUCCESS) break;

                byte* p = buf;
                while (true)
                {
                    uint next = *(uint*)p;
                    uint attr = *(uint*)(p + 56);
                    if ((attr & ATTR_DIRECTORY) == 0)
                    {
                        if (!matchAll)
                        {
                            int chars = (int)(*(uint*)(p + 60) >> 1);
                            char* name = (char*)(p + 64);
                            if (chars == 0 || !GlobPtr(name, chars, lowerPattern, patternLowered: true)) goto NextEntry;
                        }
                        if ((attr & (ATTR_RECALL | ATTR_REPARSE)) != 0) { localSkipped++; goto NextEntry; }
                        long created = *(long*)(p + 8);
                        long modified = *(long*)(p + 24);
                        if ((created > modified ? created : modified) > cutoff) { localSkipped++; goto NextEntry; }
                        localBytes += *(long*)(p + 40);
                        localFiles++;
                    }
                    else
                    {
                        int chars = (int)(*(uint*)(p + 60) >> 1);
                        char* name = (char*)(p + 64);
                        if (chars == 0 || (chars == 1 && name[0] == '.') || (chars == 2 && name[0] == '.' && name[1] == '.')) goto NextEntry;
                        if ((attr & ATTR_REPARSE) != 0) { localSkipped++; goto NextEntry; }
                        if (exclude != null && IsExcluded(name, chars, exclude)) { localSkipped++; goto NextEntry; }
                        if (recurse && depth < 200 && subDirs != null)
                            subDirs.Add(new string(name, 0, chars));
                    }
                NextEntry:
                    if (next == 0) break;
                    p += next;
                }
            }
        }

        struct CollectTask
        {
            public DirRef Parent;
            public string Name;
            public string FullPath;
            public int Depth;
        }

        sealed class CollectState
        {
            public readonly object Sync = new object();
            public readonly Stack<CollectTask> Stack = new Stack<CollectTask>(256);
            public readonly string LowerPattern;
            public readonly bool MatchAll;
            public readonly bool Recurse;
            public readonly long Cutoff;
            public readonly string[] Exclude;
            public readonly CancellationToken Ct;
            public readonly int MaxHelpers;
            public readonly List<Candidate> Files;
            public readonly List<OldDir> Dirs;
            public readonly Result Result;
            public readonly OpenCounter OpenRefs = new OpenCounter();
            public int InFlight;
            public int Waiters;
            public int HelpersStarted;
            public volatile bool Stop;
            public List<Task> Helpers;

            public CollectState(string pattern, long cutoff, string[] exclude, int maxThreads, CancellationToken ct,
                Result result, List<Candidate> files, List<OldDir> dirs)
            {
                MatchAll = string.IsNullOrEmpty(pattern) || pattern == "*";
                LowerPattern = MatchAll ? null : pattern.ToLowerInvariant();
                Recurse = pattern == null;
                Cutoff = cutoff;
                Exclude = exclude;
                MaxHelpers = Math.Max(0, maxThreads - 1);
                Ct = ct;
                Result = result;
                Files = files;
                Dirs = dirs;
            }
        }

        /// <summary>
        /// Lists what qualifies below a folder for cleaning or preview, reusing one 256 KB buffer per worker thread and
        /// opening subdirectories relative to their parent handle.
        /// </summary>
        static void Collect(string root, string pattern, long cutoff, string[] exclude, Result r, CancellationToken ct,
            List<Candidate> files, List<OldDir> dirs)
        {
            if (IgnoredPaths.Current.Hides(root)) return;
            IntPtr rootHandle = OpenDirPath(root);
            if (rootHandle == IntPtr.Zero)
            {
                r.Failed++;
                if (r.Errors.Count < 10) r.Errors.Add(root + ": access denied");
                return;
            }

            int maxThreads = pattern == null ? ThreadsFor(root) : 1;
            var state = new CollectState(pattern, cutoff, exclude, maxThreads, ct, r, files, dirs) { InFlight = 1 };
            Exception failure = null;

            try
            {
                CollectWorker(state, rootHandle, root, 0);
            }
            catch (Exception ex)
            {
                failure = ex;
                lock (state.Sync)
                {
                    state.Stop = true;
                    Monitor.PulseAll(state.Sync);
                }
            }
            finally
            {
                List<Task> helpers;
                lock (state.Sync) helpers = state.Helpers;
                if (helpers != null)
                {
                    try { Task.WaitAll(helpers.ToArray()); }
                    catch (AggregateException ae)
                    {
                        if (failure == null) failure = ae.InnerException ?? ae;
                    }
                }
                lock (state.Sync)
                {
                    while (state.Stack.Count > 0)
                        state.Stack.Pop().Parent?.Release();
                }
            }

            if (failure != null)
            {
                if (failure is OperationCanceledException) ct.ThrowIfCancellationRequested();
                throw failure;
            }
            ct.ThrowIfCancellationRequested();
        }

        static void CollectWorker(CollectState state, IntPtr initialHandle, string initialPath, int initialDepth)
        {
            IntPtr bufPtr = Marshal.AllocHGlobal(DirBufferBytes);
            byte* buf = (byte*)bufPtr;
            var localFiles = new List<Candidate>(256);
            var localDirs = state.Dirs != null ? new List<OldDir>(64) : null;
            var subNames = new List<string>(32);
            var subPaths = new List<string>(32);
            int localSkipped = 0;

            IntPtr h = initialHandle;
            string dir = initialPath;
            int depth = initialDepth;
            bool holdingWork = initialHandle != IntPtr.Zero;

            try
            {
                while (true)
                {
                    if (!holdingWork)
                    {
                        CollectTask next;
                        lock (state.Sync)
                        {
                            while (state.Stack.Count == 0)
                            {
                                if (state.InFlight == 0 || state.Stop) goto Done;
                                state.Waiters++;
                                Monitor.Wait(state.Sync);
                                state.Waiters--;
                            }
                            next = state.Stack.Pop();
                        }
                        holdingWork = true;
                        try
                        {
                            WorkPause.Point(state.Ct);
                            if (state.Ct.IsCancellationRequested)
                            {
                                state.Stop = true;
                                goto Done;
                            }
                            h = OpenDirRelative(next.Parent.Handle, next.Name);
                            dir = next.FullPath;
                            depth = next.Depth;
                        }
                        finally
                        {
                            next.Parent.Release();
                        }
                        if (h == IntPtr.Zero)
                        {
                            FinishCollectUnit(state);
                            holdingWork = false;
                            continue;
                        }
                    }

                    while (h != IntPtr.Zero)
                    {
                        WorkPause.Point(state.Ct);
                        if (state.Ct.IsCancellationRequested)
                        {
                            Native.NtClose(h);
                            h = IntPtr.Zero;
                            state.Stop = true;
                            goto Done;
                        }

                        subNames.Clear();
                        subPaths.Clear();
                        ScanCollectDir(h, dir, depth, buf, DirBufferBytes, state.MatchAll, state.LowerPattern, state.Recurse,
                            state.Cutoff, state.Exclude, localFiles, localDirs, subNames, subPaths, ref localSkipped);

                        int count = subNames.Count;
                        if (count == 0)
                        {
                            Native.NtClose(h);
                            h = IntPtr.Zero;
                            break;
                        }
                        if (count == 1)
                        {
                            IntPtr child = OpenDirRelative(h, subNames[0]);
                            Native.NtClose(h);
                            h = child;
                            dir = subPaths[0];
                            depth++;
                            continue;
                        }

                        if (Volatile.Read(ref state.OpenRefs.Count) < MaxOpenDirRefs)
                        {
                            IntPtr parentH = h;
                            h = IntPtr.Zero;
                            var dref = new DirRef(parentH, count, state.OpenRefs);
                            int nextDepth = depth + 1;
                            string firstName = subNames[0], firstPath = subPaths[0];
                            lock (state.Sync)
                            {
                                for (int i = count - 1; i >= 1; i--)
                                    state.Stack.Push(new CollectTask { Parent = dref, Name = subNames[i], FullPath = subPaths[i], Depth = nextDepth });
                                state.InFlight += count - 1;
                                if (state.Waiters > 0) Monitor.PulseAll(state.Sync);
                                if (state.HelpersStarted < state.MaxHelpers)
                                {
                                    int want = Math.Min(state.MaxHelpers - state.HelpersStarted, state.Stack.Count);
                                    if (want > 0)
                                    {
                                        if (state.Helpers == null) state.Helpers = new List<Task>(state.MaxHelpers);
                                        for (int t = 0; t < want; t++)
                                        {
                                            state.HelpersStarted++;
                                            state.Helpers.Add(Task.Run(() => CollectWorker(state, IntPtr.Zero, null, 0)));
                                        }
                                    }
                                }
                            }
                            IntPtr child = OpenDirRelative(parentH, firstName);
                            dref.Release();
                            h = child;
                            dir = firstPath;
                            depth = nextDepth;
                        }
                        else
                        {
                            string[] namesCopy = subNames.ToArray();
                            string[] pathsCopy = subPaths.ToArray();
                            WalkCollectInline(state, h, namesCopy, pathsCopy, depth + 1, buf, localFiles, localDirs, ref localSkipped);
                            Native.NtClose(h);
                            h = IntPtr.Zero;
                            break;
                        }
                    }

                    FinishCollectUnit(state);
                    holdingWork = false;
                }
            Done:;
            }
            finally
            {
                if (h != IntPtr.Zero) Native.NtClose(h);
                if (holdingWork)
                {
                    lock (state.Sync)
                    {
                        state.InFlight--;
                        state.Stop = true;
                        Monitor.PulseAll(state.Sync);
                    }
                }
                Marshal.FreeHGlobal(bufPtr);
                lock (state.Files)
                {
                    state.Files.AddRange(localFiles);
                    if (localDirs != null && localDirs.Count > 0) state.Dirs.AddRange(localDirs);
                    state.Result.Skipped += localSkipped;
                }
            }
        }

        static void FinishCollectUnit(CollectState state)
        {
            lock (state.Sync)
            {
                if (--state.InFlight == 0)
                    Monitor.PulseAll(state.Sync);
            }
        }

        static void WalkCollectInline(CollectState state, IntPtr parentHandle, string[] names, string[] paths, int depth, byte* buf,
            List<Candidate> localFiles, List<OldDir> localDirs, ref int localSkipped)
        {
            var subNames = new List<string>(16);
            var subPaths = new List<string>(16);
            for (int i = 0; i < names.Length; i++)
            {
                WorkPause.Point(state.Ct);
                if (state.Ct.IsCancellationRequested) { state.Stop = true; return; }
                IntPtr child = OpenDirRelative(parentHandle, names[i]);
                if (child == IntPtr.Zero) continue;
                try
                {
                    subNames.Clear();
                    subPaths.Clear();
                    ScanCollectDir(child, paths[i], depth, buf, DirBufferBytes, state.MatchAll, state.LowerPattern, state.Recurse,
                        state.Cutoff, state.Exclude, localFiles, localDirs, subNames, subPaths, ref localSkipped);
                    if (subNames.Count > 0)
                        WalkCollectInline(state, child, subNames.ToArray(), subPaths.ToArray(), depth + 1, buf, localFiles, localDirs, ref localSkipped);
                }
                finally
                {
                    Native.NtClose(child);
                }
            }
        }

        static void ScanCollectDir(IntPtr h, string dir, int depth, byte* buf, int bufBytes, bool matchAll, string lowerPattern, bool recurse,
            long cutoff, string[] exclude, List<Candidate> localFiles, List<OldDir> localDirs,
            List<string> subNames, List<string> subPaths, ref int localSkipped)
        {
            int cls = Native.FileIdFullDirectoryInformation;
            int filesStart = localFiles.Count;
            int dirsStart = localDirs != null ? localDirs.Count : 0;
            int subsStart = subNames.Count;
            int skippedStart = localSkipped;
            byte restart = 1;
            while (true)
            {
                int status = Native.NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, buf, (uint)bufBytes,
                    cls, 0, IntPtr.Zero, restart);
                restart = 0;
                if (status == Native.STATUS_NO_MORE_FILES || status == Native.STATUS_NO_SUCH_FILE) break;
                if (status != Native.STATUS_SUCCESS)
                {
                    if (cls != Native.FileDirectoryInformation && (status == Native.STATUS_INVALID_INFO_CLASS || status == Native.STATUS_NOT_SUPPORTED || status == Native.STATUS_INVALID_PARAMETER))
                    {
                        cls = cls == Native.FileIdFullDirectoryInformation ? Native.FileFullDirectoryInformation : Native.FileDirectoryInformation;
                        localFiles.RemoveRange(filesStart, localFiles.Count - filesStart);
                        if (localDirs != null) localDirs.RemoveRange(dirsStart, localDirs.Count - dirsStart);
                        subNames.RemoveRange(subsStart, subNames.Count - subsStart);
                        subPaths.RemoveRange(subsStart, subPaths.Count - subsStart);
                        localSkipped = skippedStart;
                        restart = 1;
                        continue;
                    }
                    break;
                }

                int nameOffset = cls == Native.FileIdFullDirectoryInformation ? 80 : cls == Native.FileFullDirectoryInformation ? 68 : 64;
                bool hasFileId = cls == Native.FileIdFullDirectoryInformation;
                byte* p = buf;
                while (true)
                {
                    uint next = *(uint*)p;
                    uint attr = *(uint*)(p + 56);
                    int chars = (int)(*(uint*)(p + 60) >> 1);
                    char* namePtr = (char*)(p + nameOffset);
                    if ((attr & ATTR_DIRECTORY) != 0)
                    {
                        if (chars == 0 || (chars == 1 && namePtr[0] == '.') || (chars == 2 && namePtr[0] == '.' && namePtr[1] == '.')) goto NextEntry;
                        if ((attr & ATTR_REPARSE) != 0) { localSkipped++; goto NextEntry; }
                        if (exclude != null && IsExcluded(namePtr, chars, exclude)) { localSkipped++; goto NextEntry; }
                        if (recurse)
                        {
                            string name = new string(namePtr, 0, chars);
                            string full = dir + "\\" + name;
                            if (IgnoredPaths.Current.Hides(full)) { localSkipped++; goto NextEntry; }
                            long created = *(long*)(p + 8);
                            long modified = *(long*)(p + 24);
                            long newest = created > modified ? created : modified;
                            if (localDirs != null)
                                localDirs.Add(new OldDir { Path = full, Newest = newest, Created = created, FileId = hasFileId ? *(long*)(p + 72) : 0, Depth = depth + 1 });
                            if (depth < 200)
                            {
                                subNames.Add(name);
                                subPaths.Add(full);
                            }
                        }
                    }
                    else
                    {
                        if (chars == 0 || (!matchAll && !GlobPtr(namePtr, chars, lowerPattern, patternLowered: true))) goto NextEntry;
                        if ((attr & (ATTR_RECALL | ATTR_REPARSE)) != 0) { localSkipped++; goto NextEntry; }
                        long created = *(long*)(p + 8);
                        long modified = *(long*)(p + 24);
                        if ((created > modified ? created : modified) > cutoff) { localSkipped++; goto NextEntry; }
                        string full = dir + "\\" + new string(namePtr, 0, chars);
                        if (IgnoredPaths.Current.Hides(full)) { localSkipped++; goto NextEntry; }
                        localFiles.Add(new Candidate
                        {
                            Path = full,
                            Size = *(long*)(p + 40),
                            Created = created,
                            Modified = modified,
                            FileId = hasFileId ? *(long*)(p + 72) : 0,
                        });
                    }
                NextEntry:
                    if (next == 0) break;
                    p += next;
                }
            }
        }
    }
}
