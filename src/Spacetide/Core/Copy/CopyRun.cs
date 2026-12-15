using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using static Spacetide.Core.Copy.CopyNative;

namespace Spacetide.Core.Copy
{
    internal sealed class CopyOptions
    {
        /// <summary>The originals are removed once their copies are read back and on the drive.</summary>
        internal bool Move;
        /// <summary>Every copy is read back from the drive and compared.  A move to another drive always does.</summary>
        internal bool Verify = true;
        internal WorkPause Pause;
        // ---- what the tests and --bench-copy set, to compare ways; the page leaves them as they are
        /// <summary>How many files are copied at once (0: as the drives suggest), and how many large ones (-1: likewise).</summary>
        internal int Threads { get; set; }
        internal int LargeAtOnce { get; set; } = -1;
        /// <summary>Everything through Windows' file cache, as other copiers do it.</summary>
        internal bool Cached { get; set; }
        /// <summary>From what size a file that is not read back is written past the cache (0: as usual).</summary>
        internal long DirectFrom { get; set; }
#if TESTS
        internal bool NoDestinationStreams, FailFlush;
#endif
    }

    /// <summary>What a run is doing, for the window: read at any time from another thread.</summary>
    internal sealed class CopyProgress
    {
        /// <summary>0: listing, 1: copying, 2: finishing, 3: removing the originals.</summary>
        internal volatile int Phase;
        internal Func<long> Bytes = () => 0, Files = () => 0, Checked = () => 0, Removed = () => 0;
        internal Func<string> Folder = () => null;
    }

    internal sealed class CopyResult
    {
        /// <summary>Files copied; files moved within their drive; originals removed after their copy; originals left
        /// although they were copied.</summary>
        internal long Files, Moved, Removed, Kept;
        internal long Bytes, Checked, Skipped, Failed, FoldersMade, FoldersMoved, FoldersRemoved, DatesLeft, StreamsLost,
            LinksCopied, LinksLeft;
        internal bool Stopped, Move, Verified;
        internal TimeSpan Copying, Finishing;
        /// <summary>The first hundred of what went wrong, each a path, a line break and why; and how many there were.</summary>
        internal readonly List<string> Errors = new List<string>();
        internal long ErrorCount;
        internal int Workers, LargeAtOnce;
        internal string How;
#if TESTS
        internal string Spent;
#endif
    }

    /// <summary>
    /// Copies a plan.  Small files go many at once: each is opened by name inside its open folder, read in one
    /// piece, written in one piece past Windows' cache, read back from the drive through the same handle and compared
    /// (<c>CopyRun.Files.cs</c>).  Large files are read, written and read back at the same time, each on a thread of
    /// its own (<c>CopyRun.Large.cs</c>).  A file stored in a way of its own is handed to Windows' copy and compared
    /// after (<c>CopyRun.Special.cs</c>).  A move within one drive copies nothing, and a move to another drive removes
    /// an original only once its copy is read back and on the drive (<c>CopyRun.Move.cs</c>).
    /// </summary>
    internal sealed unsafe partial class CopyRun
    {
        /// <summary>From this size a file is read, written and checked at the same time, by threads of its own.</summary>
        internal const long LargeFrom = 32L << 20;
        const int Batch = 128, Sector = 4096;
        const uint OwnWay = Native.FILE_ATTRIBUTE_REPARSE_POINT | Native.FILE_ATTRIBUTE_ENCRYPTED | Native.FILE_ATTRIBUTE_COMPRESSED |
            Native.FILE_ATTRIBUTE_SPARSE_FILE | Native.FILE_ATTRIBUTE_OFFLINE | Native.FILE_ATTRIBUTE_RECALL_ON_OPEN |
            Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;
        /// <summary>How the name of a copy that is not finished ends.</summary>
        internal const string PartEnding = ".spacetide-part";

        readonly CopyPlan _plan;
        readonly CopyOptions _o;
        readonly CancellationToken _ct;
        readonly bool _verify;
        readonly int[] _made;            // per folder: 0 not yet, 1 being made, 2 there, 3 could not be made
        readonly bool[] _new, _ownWay;   // made by this run; its files are stored in a way of its own (compressed, encrypted)
        readonly List<string> _errors = new List<string>();
        long _errorCount;
        Worker[] _workers;
        BlockingCollection<LargeJob> _large;

        // what the drive written to can do
        bool _direct;          // files are written past Windows' cache
        long _directFrom;      // ... from this size on
        int _tiny;             // a file smaller than this lives in the drive's index, if it is written through the cache
        uint _cluster = 4096;
        bool _streamsTo;       // data beside a file's own (named streams) can be kept
        bool _flushEach;       // a move to a drive without a journal: each file is sent to the drive before it counts
        bool _fat32, _spinning;
        IntPtr _volume;        // a move: the drive written to, opened to send all it holds to the disk at the end
        int _block = 1 << 20;  // one read and one write for a file up to this size
        readonly Dictionary<int, bool> _streamsFrom = new Dictionary<int, bool>();   // by top folder: named streams there

        sealed class Worker
        {
            internal byte* Data, Check;
            internal long Files, Moved, Bytes, Written, Checked, Skipped, Failed, Removed, Kept, DatesLeft, StreamsLost, LinksCopied;
            internal volatile int Folder = -1;
            internal ulong[] Hashes = new ulong[64];
            internal IntPtr[] Pool;        // a large-file thread's buffers
#if TESTS
            /// <summary>Where a small file's time went, in the stopwatch's ticks: opening it, making its copy, the
            /// data, what comes after, closing the copy, closing the file.</summary>
            internal readonly long[] Spent = new long[6];
#endif
        }

        struct LargeJob
        {
            internal int Folder, Index;
            internal CopyPlan.Part Part;
        }

        CopyRun(CopyPlan plan, CopyOptions options, CancellationToken ct)
        {
            _plan = plan;
            _o = options;
            _ct = ct;
            _verify = options.Verify || options.Move;
            _made = new int[plan.Folders];
            _new = new bool[plan.Folders];
            _ownWay = new bool[plan.Folders];
        }

        /// <summary>Null, or why the drive a plan goes to cannot take it.</summary>
        internal static string NoRoom(CopyPlan plan)
        {
            if (plan.Room <= 0) return null;
            string there = plan.Target;
            while (there != null && !Directory.Exists(there)) there = Path.GetDirectoryName(there);
            if (there == null || !Native.GetDiskFreeSpaceExW(there, out ulong free, out _, out _)) return null;
            return (long)Math.Min(free, long.MaxValue) >= plan.Room ? null
                : "This needs " + Format.Bytes(plan.Room) + ", and " + Format.Bytes((long)free) + " is free where it goes.";
        }

        /// <summary>Copies (or moves) everything in the plan.  Returns when it is done or stopped; what could not be
        /// copied is in the result, and never stops the rest.</summary>
        internal static CopyResult Run(CopyPlan plan, CopyOptions options, CancellationToken ct, CopyProgress progress = null)
        {
            if (options.Move != plan.Move) throw new ArgumentException("The plan was made for the other of copy and move.");
            ct.ThrowIfCancellationRequested();
            if (plan.Rules != IgnoredPaths.Current)
                throw new IOException("The ignore list changed. Review the items and try again.");
            if (AppData.IsHeld(plan.Target))
                throw new IOException("Recover is searching that drive. Choose a different destination or finish recovery first.");
            if (options.Move)
                for (int d = 0; d < plan.Folders; d++)
                    if (plan.Parent[d] < 0 && (plan.FolderFlags[d] & CopyPlan.FolderSame) == 0 && AppData.IsHeld(plan.From[d]))
                        throw new IOException("Recover is searching a drive these items are on. Finish recovery before moving them.");
            var run = new CopyRun(plan, options, ct);
            var result = new CopyResult { Move = options.Move, Verified = run._verify, LinksLeft = plan.LinksLeft };
            var watch = Stopwatch.StartNew();
            Directory.CreateDirectory(Organize.Organizer.Long(plan.Target));
            run.Learn(result);
            if (progress != null)
            {
                progress.Bytes = () => run.Sum(w => w.Bytes);
                progress.Files = () => run.Sum(w => w.Files + w.Moved + w.Skipped + w.Failed);
                progress.Checked = () => run.Sum(w => w.Checked);
                progress.Removed = () => run.Sum(w => w.Removed + w.Kept);
                progress.Folder = () =>
                {
                    foreach (var w in run._workers) { int d = w.Folder; if (d >= 0) return plan.From[d]; }
                    return null;
                };
                progress.Phase = 1;
            }
            try
            {
                if (options.Move) run.MoveWhole(result);
                run.CopyAll(result);
                result.Copying = watch.Elapsed;
                watch.Restart();
                if (progress != null) progress.Phase = 2;
                run.Finish(result, progress);
            }
            finally
            {
                foreach (var w in run._workers) run.Free(w);
                Close(ref run._volume);
                result.Finishing = watch.Elapsed;
            }
            foreach (var w in run._workers)
            {
                result.Files += w.Files; result.Moved += w.Moved; result.Bytes += w.Written; result.Checked += w.Checked;
                result.Skipped += w.Skipped; result.Failed += w.Failed; result.Removed += w.Removed; result.Kept += w.Kept;
                result.DatesLeft += w.DatesLeft; result.StreamsLost += w.StreamsLost; result.LinksCopied += w.LinksCopied;
            }
#if TESTS
            var spent = new long[6];
            foreach (var w in run._workers)
                for (int k = 0; k < 6; k++) spent[k] += w.Spent[k];
            if (result.Files > 0)
            {
                var names = new[] { "open", "make", "data", "after", "close copy", "close" };
                var text = new System.Text.StringBuilder();
                for (int k = 0; k < 6; k++)
                    text.Append(k == 0 ? "" : ", ").Append(names[k]).Append(' ')
                        .Append((spent[k] * 1e6 / Stopwatch.Frequency / result.Files).ToString("N0"));
                result.Spent = text.Append(" (microseconds a file, on its thread)").ToString();
            }
#endif
            result.Failed += plan.UnreadCount;
            result.Errors.AddRange(plan.Unread);
            foreach (string error in run._errors)
                if (result.Errors.Count < 100) result.Errors.Add(error);
            result.ErrorCount = plan.UnreadCount + run._errorCount;
            result.Stopped = ct.IsCancellationRequested;
            return result;
        }

        long Sum(Func<Worker, long> of)
        {
            long sum = 0;
            foreach (var w in _workers) sum += of(w);
            return sum;
        }

        // ------------------------------------------------------------------ the drives

        /// <summary>Asks the drives what suits them: how many files at once, whether to write past the cache, how small
        /// a file lives in the index.</summary>
        void Learn(CopyResult result)
        {
            var target = VolumeInfo.ForPath(_plan.Target);
            bool local = target.Kind != DriveKind.Network;
            _spinning = target.SeekPenalty == true;
            _fat32 = string.Equals(target.FileSystem, "FAT32", StringComparison.OrdinalIgnoreCase);
            bool journal = local && (target.IsNtfs || string.Equals(target.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase));
            _flushEach = _o.Move && !journal;
            _streamsTo = HoldsStreams(target.Root);
#if TESTS
            if (_o.NoDestinationStreams) _streamsTo = false;
#endif
            _direct = !_o.Cached && local && target.Kind != DriveKind.Optical;
            if (target.ClusterSize >= 512) _cluster = target.ClusterSize;
            // what fits beside a record's own fields and a name of ordinary length
            _tiny = local && target.IsNtfs ? Math.Max(0, RecordSize(_plan.Target) - 512) : 0;
            if (_o.Move && journal && _tiny > 0 && _plan.Room > 0)
            {
                // A file that lives in the index is safely on the drive only once the drive is told to write out
                // all it holds - asking that for one such file takes a millisecond (measured: 900 files a second),
                // for the whole drive it is one call at the end, which Windows grants an administrator.  Where it
                // does not, a moved file is written past the cache however small, and takes a cluster.
                string device = target.Root.Length >= 2 && target.Root[1] == ':' ? @"\??\" + target.Root.Substring(0, 2) : null;
                // (asked once now: a drive that will not do it is found out before a file depends on it)
                if (device == null || Create(IntPtr.Zero, device, FILE_WRITE_DATA | SYNCHRONIZE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                        FILE_OPEN, FILE_SYNCHRONOUS_IO_NONALERT, 0, 0, out _volume) != 0 || NtFlushBuffersFile(_volume, out _) != 0)
                {
                    Close(ref _volume);
                    _tiny = 0;
                }
            }
            // with no read-back to wait for, a small file is handed to Windows' cache, which writes it out behind us
            _directFrom = _verify ? Math.Max(1, _tiny) : _o.DirectFrom > 0 ? _o.DirectFrom : 64 << 10;

            bool slowSource = false, sameDisk = false, network = !local,
                removable = target.Kind == DriveKind.Removable || target.BusType == "USB";
            var asked = new Dictionary<string, VolumeInfo>(StringComparer.OrdinalIgnoreCase);
            for (int d = 0; d < _plan.Folders; d++)
            {
                if (_plan.Parent[d] >= 0) continue;
                string root = VolumeInfo.GetVolumeRoot(_plan.From[d]);
                if (!root.EndsWith("\\")) root += "\\";
                if (!asked.TryGetValue(root, out var source)) asked[root] = source = VolumeInfo.Query(root);
                _streamsFrom[d] = HoldsStreams(source.Root);
                if ((_plan.FolderFlags[d] & CopyPlan.FolderSame) != 0) continue;      // (nothing is read from it)
                slowSource |= source.SeekPenalty == true;
                network |= source.Kind == DriveKind.Network;
                removable |= source.Kind == DriveKind.Removable || source.BusType == "USB";
                sameDisk |= source.SeekPenalty == true && string.Equals(source.Root, target.Root, StringComparison.OrdinalIgnoreCase);
            }

            // a spinning disk does one thing at a time well: few files at once, and long runs of reading before writing
            int cores = Environment.ProcessorCount, workers, large;
            if (sameDisk) { workers = 1; large = 0; _block = 64 << 20; }
            else if (_spinning) { workers = 2; large = 0; _block = 16 << 20; }
            else if (slowSource) { workers = 4; large = 1; }
            else if (removable) { workers = 2; large = 1; }
            else if (network) { workers = 8; large = 2; }
            else
            {
                // Verified copies wait on a second read. Keep the NVMe queue busy on
                // many-core PCs without increasing concurrency on slower destinations.
                int limit = _verify && target.BusType == "NVMe" && target.SeekPenalty == false ? 24 : 16;
                workers = Math.Max(4, Math.Min(cores, limit));
                large = 2;
            }
            if (_o.Threads > 0) workers = Math.Min(_o.Threads, 64);
            if (_o.LargeAtOnce >= 0) large = Math.Min(_o.LargeAtOnce, 8);
            if (_plan.Files < workers * 4) workers = (int)Math.Max(1, Math.Min(workers, _plan.Files));

            _workers = new Worker[workers + large];
            for (int i = 0; i < _workers.Length; i++) _workers[i] = new Worker();
            if (large > 0) _large = new BlockingCollection<LargeJob>();
            result.Workers = workers;
            result.LargeAtOnce = large;
            result.How = (_direct ? "past the cache from " + _directFrom + " bytes" : "through the cache") +
                         (_spinning || slowSource ? ", spinning disk" : "") + (_flushEach ? ", each file sent to the drive" : "") +
                         (_volume != IntPtr.Zero ? ", the whole drive sent to the disk at the end" : "");
        }

        static bool HoldsStreams(string root)
        {
            const uint FILE_NAMED_STREAMS = 0x00040000;
            // If the capability check failed, require the actual stream operations to succeed.
            return !Native.GetVolumeInformationW(root, null, 0, out _, out _, out uint flags, null, 0) || (flags & FILE_NAMED_STREAMS) != 0;
        }

        /// <summary>The size of a record in an NTFS drive's index: a file small enough is kept inside its record, with
        /// no cluster of its own - if it is written through Windows' cache.  1,024 where it cannot be asked.</summary>
        static int RecordSize(string folder)
        {
            if (OpenFolder(folder, out IntPtr h) != 0) return 1024;
            try
            {
                byte* data = stackalloc byte[96];
                using var safe = new Microsoft.Win32.SafeHandles.SafeFileHandle(h, false);
                if (Native.DeviceIoControl(safe, Native.FSCTL_GET_NTFS_VOLUME_DATA, null, 0, data, 96, out uint got, IntPtr.Zero) && got >= 52)
                {
                    int size = *(int*)(data + 48);      // BytesPerFileRecordSegment
                    if (size >= 512 && size <= 65536) return size;
                }
                return 1024;
            }
            finally { Native.NtClose(h); }
        }

        void Allocate(Worker w, bool large)
        {
            if (w.Data != null || w.Pool != null) return;
            if (large)
            {
                w.Pool = new IntPtr[LargeBuffers + CheckBuffers];
                for (int i = 0; i < w.Pool.Length; i++) w.Pool[i] = Alloc(LargeChunk);
                return;
            }
            w.Data = (byte*)Alloc(_block);
            w.Check = (byte*)Alloc(_block);
        }

        static IntPtr Alloc(int bytes)
        {
            IntPtr p = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)bytes, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (p == IntPtr.Zero) throw new OutOfMemoryException();
            return p;
        }

        void Free(Worker w)
        {
            if (w.Pool != null)
                foreach (var p in w.Pool) Native.VirtualFree(p, UIntPtr.Zero, Native.MEM_RELEASE);
            else
            {
                if (w.Data != null) Native.VirtualFree((IntPtr)w.Data, UIntPtr.Zero, Native.MEM_RELEASE);
                if (w.Check != null) Native.VirtualFree((IntPtr)w.Check, UIntPtr.Zero, Native.MEM_RELEASE);
            }
            w.Data = w.Check = null;
            w.Pool = null;
        }

        // ------------------------------------------------------------------ the work, handed out

        readonly object _next = new object();
        int _folder, _at;

        /// <summary>The next files to deal with: up to <see cref="Batch"/> of one folder.</summary>
        bool Next(out int folder, out int first, out int count)
        {
            lock (_next)
            {
                while (_folder < _plan.Folders)
                {
                    int left = _plan.Count[_folder] - _at;
                    if (left <= 0) { _folder++; _at = 0; continue; }
                    folder = _folder;
                    first = _plan.First[_folder] + _at;
                    count = Math.Min(left, Batch);
                    _at += count;
                    return true;
                }
            }
            folder = first = count = 0;
            return false;
        }

        void CopyAll(CopyResult result)
        {
            int small = result.Workers;
            var threads = new Thread[_workers.Length];
            Exception failure = null;
            for (int i = 0; i < threads.Length; i++)
            {
                var w = _workers[i];
                bool large = i >= small;
                threads[i] = new Thread(() =>
                {
                    try
                    {
                        if (large) LargeLoop(w);
                        else
                        {
                            Allocate(w, false);
                            while (!_ct.IsCancellationRequested && Next(out int folder, out int first, out int count))
                                CopyBatch(w, folder, first, count);
                            w.Folder = -1;
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
                }) { IsBackground = true, Name = large ? "Copy (large)" : "Copy" };
                threads[i].Start();
            }
            for (int i = 0; i < small; i++) threads[i].Join();
            _large?.CompleteAdding();
            for (int i = small; i < threads.Length; i++) threads[i].Join();
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        void CopyBatch(Worker w, int d, int first, int count)
        {
            var part = _plan.Parts[_plan.PartOf[d]];
            w.Folder = d;
            bool same = (_plan.FolderFlags[d] & CopyPlan.FolderSame) != 0;
            IntPtr source = IntPtr.Zero, target = IntPtr.Zero;
            string why = EnsureFolder(d) ? null : "Its folder could not be made: " + (_plan.Problem[d] ?? "a file of that name is in the way");
            if (why == null)
            {
                int status = OpenFolder(_plan.From[d], out source);
                if (status == 0) status = OpenFolder(_plan.To[d], out target);
                if (status != 0) why = "Its folder could not be opened: " + Message(status);
            }
            try
            {
                fixed (char* names = part.Names)
                    for (int i = first; i < first + count; i++)
                    {
                        _o.Pause?.Wait(_ct);
                        if (_ct.IsCancellationRequested) return;
                        if ((part.Flags[i] & CopyPlan.Leave) != 0) { part.Result[i] = CopyPlan.Skipped; w.Skipped++; }
                        else if (why != null) { w.Bytes += part.Size[i]; Fail(w, d, part, i, why); }
                        else if (same) MoveOne(w, d, part, i, names, source, target);
                        else CopyOne(w, d, part, i, names, source, target);
                    }
            }
            finally
            {
                Close(ref source);
                Close(ref target);
            }
        }

        // ------------------------------------------------------------------ folders

        /// <summary>Makes a folder at the destination, and the folders it is in, once - whichever thread needs it
        /// first.  False when it could not be made.</summary>
        bool EnsureFolder(int d)
        {
            for (;;)
            {
                int state = Volatile.Read(ref _made[d]);
                if (state == 2) return true;
                if (state == 3) return false;
                if (state == 0 && Interlocked.CompareExchange(ref _made[d], 1, 0) == 0) break;
                Thread.Yield();
            }
            bool ok = false;
            try
            {
                int parent = _plan.Parent[d];
                if (parent >= 0 && !EnsureFolder(parent)) { _plan.Problem[d] = _plan.Problem[parent]; return false; }
                uint attributes = _plan.FolderAttributes[d] & Settable;
                int status = CreateFolder(_plan.To[d], attributes, out IntPtr h, out bool made);
                if (status != 0) { _plan.Problem[d] = Message(status); return false; }
                _new[d] = made && (_plan.FolderFlags[d] & CopyPlan.FolderLoose) == 0;
                // a folder that compresses or encrypts what is put in it: Windows' own copy writes its files
                if (Query(h, out OpenInfo info))
                    _ownWay[d] = (info.Attributes & (Native.FILE_ATTRIBUTE_COMPRESSED | Native.FILE_ATTRIBUTE_ENCRYPTED)) != 0;
                Native.NtClose(h);
                return ok = true;
            }
            finally { Volatile.Write(ref _made[d], ok ? 2 : 3); }
        }

        void Fail(Worker w, int d, CopyPlan.Part part, int i, string why)
        {
            part.Result[i] = CopyPlan.Failed;
            w.Failed++;
            Problem(_plan.PathOf(d, part, i), why);
        }

        void Problem(string path, string why)
        {
            lock (_errors)
            {
                _errorCount++;
                if (_errors.Count < 100) _errors.Add(path + "\n" + why);
            }
        }

        /// <summary>The name a file gets where it goes when that is not its own: two picked items share one.</summary>
        string NameThere(CopyPlan.Part part, int i) =>
            (part.Flags[i] & CopyPlan.Renamed) != 0 ? _plan.NewNames[CopyPlan.Key(Array.IndexOf(_plan.Parts, part), i)] : null;

        // Only names counted in the replacement question may give way. Another program can create
        // a file while the question is on screen, or while a large copy is still being written.
        CopyClash ClashFor(CopyPlan.Part part, int i) =>
            (part.Flags[i] & CopyPlan.There) != 0 || _plan.Clash == CopyClash.KeepBoth ? _plan.Clash : CopyClash.Skip;

        IEnumerable<string> Numbered(int d, string name)
        {
            Organize.Organizer.Split(name, out string stem, out string ext);
            var rules = _plan.Rules;
            bool check = rules.Below(_plan.To[d]);
            for (int n = 2; ; n++)
            {
                string next = stem + " (" + n + ")" + ext;
                if (!check || !rules.Hides(CopyPlan.Join(_plan.To[d], next))) yield return next;
            }
        }

        // Used for both a same-drive move and a completed temporary copy. Recheck the date
        // at the last step, including when the destination was older at planning time.
        int Publish(int d, IntPtr file, IntPtr folder, string name, long modified, CopyClash clash, out bool skip)
        {
            skip = false;
            int status = MoveTo(file, folder, name, replace: clash == CopyClash.Replace);
            if (status != STATUS_OBJECT_NAME_COLLISION) return status;
            if (clash == CopyClash.ReplaceOlder && Older(folder, name, modified))
                return MoveTo(file, folder, name, replace: true);
            if (clash == CopyClash.KeepBoth)
            {
                foreach (string next in Numbered(d, name))
                {
                    status = MoveTo(file, folder, next, replace: false);
                    if (status != STATUS_OBJECT_NAME_COLLISION) break;
                }
            }
            else if (clash != CopyClash.Replace) skip = true;
            return status;
        }

        // ------------------------------------------------------------------ the end

        /// <summary>The folders with no file in them, the folders' own dates, and for a move the originals.</summary>
        void Finish(CopyResult result, CopyProgress progress)
        {
            if (!_ct.IsCancellationRequested)
                for (int d = 0; d < _plan.Folders; d++)
                    if (!EnsureFolder(d) && _plan.Count[d] == 0 && (_plan.FolderFlags[d] & CopyPlan.FolderWhole) == 0)
                    {
                        result.Failed++;
                        Problem(_plan.From[d], "This folder could not be made: " + _plan.Problem[d]);
                    }
            // a folder made by this run gets the dates of the one it was copied from, once nothing more is put in it
            int next = -1;
            long made = 0;
            Each(w =>
            {
                for (int d; (d = Interlocked.Increment(ref next)) < _plan.Folders;)
                {
                    if (!_new[d]) continue;
                    Interlocked.Increment(ref made);
                    if (_plan.FolderModified[d] == 0) continue;
                    if (Create(IntPtr.Zero, NtPath(_plan.To[d]), FILE_WRITE_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                            FILE_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_FOR_BACKUP_INTENT, 0, 0, out IntPtr h) != 0) continue;
                    SetBasic(h, _plan.FolderCreated[d], _plan.FolderModified[d], 0);
                    Native.NtClose(h);
                }
            });
            result.FoldersMade = made;
            if (!_o.Move) return;
            if (progress != null) progress.Phase = 3;
            RemoveOriginals(result);
        }

        /// <summary>Runs the same work on several threads, each with a worker's counters, and waits for all.</summary>
        void Each(Action<Worker> work)
        {
            int n = Math.Max(1, Math.Min(_workers.Length, 8));
            var threads = new Thread[n - 1];
            Exception failure = null;
            for (int i = 0; i < threads.Length; i++)
            {
                var w = _workers[i + 1];
                (threads[i] = new Thread(() =>
                {
                    try { work(w); }
                    catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
                }) { IsBackground = true, Name = "Copy" }).Start();
            }
            try { work(_workers[0]); }
            finally { foreach (var t in threads) t.Join(); }
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
