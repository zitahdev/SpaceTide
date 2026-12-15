using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Scanning
{
    /// <summary>Chooses the fastest available scanner for a path.</summary>
    public static class ScanEngine
    {
        public static bool CanUseMft(VolumeInfo vol) => CanUseMftIfElevated(vol) && Elevation.IsAdministrator;

        /// <summary>True when the volume supports MFT scanning once the app runs as administrator.</summary>
        public static bool CanUseMftIfElevated(VolumeInfo vol) =>
            vol != null && vol.IsNtfs && vol.Letter != '\0' && vol.Kind != DriveKind.Network;

        /// <summary>A FAT or exFAT drive read directly (<see cref="FatScanner"/>) - also a Fast scan, also as administrator.</summary>
        public static bool CanReadFat(VolumeInfo vol) => FatScanner.Supports(vol) && Elevation.IsAdministrator;

        /// <summary>Fast scan of any kind is possible on this drive once the app runs as administrator.</summary>
        public static bool CanFastScanIfElevated(VolumeInfo vol) => CanUseMftIfElevated(vol) || FatScanner.Supports(vol);

        /// <summary>
        /// Why a scan of <paramref name="path"/> will be a standard scan - the slow one - as the end of a sentence for
        /// the window ("Fast scan is switched off"); null when it will be a Fast scan.  Of several drives and folders,
        /// the first that is not read by Fast scan answers.  The window shows this before and while it scans, so that
        /// a slow scan is never mistaken for a fast one.
        /// </summary>
        public static string WhyNotFast(string path, ScanMethod method)
        {
            // A Linux distro is neither kind: the distro lists itself, whatever Fast scan is set to (and asking about
            // its "drive" here would start it).  Of a scan of nothing else, there is nothing slow to explain.
            var all = ScanSet.Parts(path);
            var parts = all.Where(p => !Wsl.IsBridgePath(p)).ToList();
            if (parts.Count == 0 && all.Length > 0) return null;
            if (method == ScanMethod.Enumerate) return WhyNotFast((VolumeInfo)null, method);
            foreach (string part in parts)
            {
                VolumeInfo vol;
                try { vol = VolumeInfo.ForPath(NormalizePath(part)); }
                catch { continue; }   // not there: the scan itself says so
                string why = WhyNotFast(vol, method);
                if (why != null) return why;
            }
            return null;
        }

        /// <summary>The same for one drive (the cards of the Overview page say how each drive will be read).
        /// <paramref name="asAdministrator"/>: answer as for a copy of the app that has administrator rights.</summary>
        public static string WhyNotFast(VolumeInfo vol, ScanMethod method, bool asAdministrator = false)
        {
            if (method == ScanMethod.Enumerate) return "Fast scan is switched off";
            if (vol == null) return null;
            if (CanFastScanIfElevated(vol))
                return Elevation.IsAdministrator || asAdministrator ? null : "SpaceTide is not running as administrator, which Fast scan needs";
            string what = vol.Kind == DriveKind.Network ? "a network drive"
                        : vol.Letter == '\0' ? "a drive without a letter"
                        : string.IsNullOrEmpty(vol.FileSystem) ? "not NTFS, exFAT or FAT" : vol.FileSystemName;
            return "Fast scan cannot read " + vol.Root.TrimEnd('\\') + " (" + what + "): it reads NTFS, exFAT and FAT drives";
        }

        public static string NormalizePath(string path)
        {
            string p = path.Trim().Trim('"').Trim();
            // "C:" alone means "current directory on C:" to GetFullPath - users mean the drive root.
            if (p.Length == 2 && p[1] == ':') p += "\\";
            string full = Path.GetFullPath(p);
            if (full.Length == 2 && full[1] == ':') full += "\\";
            string root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length) full = full.TrimEnd('\\');
            return full;
        }

        /// <summary>Set by the window: it tidies memory up itself, after the results of a scan are on screen.</summary>
        public static bool DeferTidyUp;

        public static FileTree Scan(ScanOptions o, ScanProgress p, CancellationToken ct)
        {
            var held = p.Pause?.Held ?? TimeSpan.Zero;
            if (o.HistoryName == null) return LeaveOutPause(FullScan(o, p, ct), p, held, measured: true);
            using var run = new ScanHistory(o.HistoryName, o.Path);
            try
            {
                var tree = LeaveOutPause(FullScan(o, p, ct), p, held, measured: true);
                run.Finish(tree.MissingParts.Length == 0 ? "Completed" : "Partial", ScanHistory.Summary(tree));
                return tree;
            }
            catch (OperationCanceledException) { run.Finish("Stopped", ProgressSummary(p)); throw; }
            catch (ScanUnavailableException ex) { run.Finish("Unavailable", ex.Message); throw; }
            catch (Exception ex) { run.Finish("Failed", ex.Message); throw; }
        }

        /// <summary>Takes the time a scan was paused out of the times measured during it: <see cref="FileTree.Elapsed"/>
        /// when <paramref name="measured"/> (a refresh that found nothing new keeps the earlier scan's), and the time of
        /// the check of the change journal.</summary>
        static FileTree LeaveOutPause(FileTree tree, ScanProgress p, TimeSpan heldBefore, bool measured)
        {
            var held = (p.Pause?.Held ?? TimeSpan.Zero) - heldBefore;
            if (tree == null || held <= TimeSpan.Zero) return tree;
            TimeSpan Less(TimeSpan t) => t > held ? t - held : TimeSpan.Zero;
            if (measured) tree.Elapsed = Less(tree.Elapsed);
            if (tree.LastRefreshElapsed is TimeSpan refresh) tree.LastRefreshElapsed = Less(refresh);
            return tree;
        }

        static string ProgressSummary(ScanProgress p) =>
            $"{p.Phase}. {Interlocked.Read(ref p.Files):N0} files, {Interlocked.Read(ref p.Dirs):N0} folders reported.";

        static FileTree FullScan(ScanOptions o, ScanProgress p, CancellationToken ct)
        {
            if (o.Background) p.WorkerPriority = ThreadPriority.BelowNormal;
            FileTree tree;
            try
            {
                tree = ScanCore(o, p, ct);
                if (p.Live?.Parts.Length == 1) p.Live.Parts[0].Ready = tree;
            }
            catch (ScanUnavailableException)
            {
                if (p.Live?.Parts.Length == 1) p.Live.Parts[0].Unavailable = true;
                throw;
            }
            if (!DeferTidyUp)
            {
                var gc = System.Diagnostics.Stopwatch.StartNew();
                tree.TrimWorkingSet();
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
                tree.Notes.Add($"Memory tidy-up after the scan: {gc.ElapsedMilliseconds:N0} ms");
            }
            return IgnoredPaths.Current.Apply(tree);
        }

        /// <summary>
        /// Brings an earlier scan up to date from the drive's change journal: a standard scan by listing only the
        /// folders that changed, a Fast scan by reading only the index records that changed.
        /// Returns null with a reason when that is not possible (the caller then does a full <see cref="Scan"/>), and
        /// <paramref name="old"/> itself when nothing changed.
        /// </summary>
        public static FileTree Refresh(FileTree old, ScanOptions o, ScanProgress p, CancellationToken ct, out string whyNot)
        {
            var held = p.Pause?.Held ?? TimeSpan.Zero;
            FileTree Core(out string why)
            {
                var index = old?.FullIndex;
                var refreshed = RefreshCore(index, o, p, ct, out why);
                bool unchanged = refreshed != null && refreshed == index;
                LeaveOutPause(refreshed, p, held, measured: !unchanged);
                if (unchanged) old.LastRefreshElapsed = refreshed.LastRefreshElapsed;
                return IgnoredPaths.Current.Apply(unchanged ? old : refreshed);
            }
            if (o.HistoryName == null) return Core(out whyNot);
            using var run = new ScanHistory(o.HistoryName, old?.Target ?? o.Path);
            try
            {
                var tree = Core(out whyNot);
                string detail = tree == null ? whyNot : (ReferenceEquals(tree, old) ? "No changes found." : tree.RefreshNote) +
                    Environment.NewLine + ScanHistory.Summary(tree);
                run.Finish(tree == null ? "Refresh unavailable" : tree.MissingParts.Length > 0 ? "Partial" : "Completed", detail);
                return tree;
            }
            catch (OperationCanceledException) { run.Finish("Stopped", ProgressSummary(p)); throw; }
            catch (ScanUnavailableException ex) { run.Finish("Unavailable", ex.Message); throw; }
            catch (Exception ex) { run.Finish("Failed", ex.Message); throw; }
        }

        static FileTree RefreshCore(FileTree old, ScanOptions o, ScanProgress p, CancellationToken ct, out string whyNot)
        {
            if (o.Background) p.WorkerPriority = ThreadPriority.BelowNormal;
            whyNot = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var source = old == null || old.IsSet || Wsl.IsBridgePath(old.RootPath) ? null : new ScanSource(old.RootPath);
            try
            {
                if (old != null && old.IsSet)
                {
                    if (old.RefreshDrives == null || !o.KeepRefreshState)
                    {
                        whyNot = "the set has no live drive scans to refresh";
                        return null;
                    }
                    return ScanSetCore(old.Target, o, p, ct, old);
                }
                if (old != null && Wsl.IsBridgePath(old.RootPath)) { whyNot = "a Linux distro is always listed again in full"; return null; }
                if (old == null) { whyNot = "there is no scan to refresh"; return null; }
                if (!source.Present) throw ScanUnavailableException.ForPath(old.RootPath);
                var vol = VolumeInfo.ForPath(old.RootPath);
                FileTree tree;
                if (old.Mft != null)
                {
                    // a Fast scan: only the index records that changed are read again
                    if (o.Method == ScanMethod.Enumerate) { whyNot = "Fast scan is switched off"; return null; }
                    if (!CanUseMft(vol)) { whyNot = "Fast scan needs administrator rights"; return null; }
                    tree = NtfsMftScanner.Refresh(old, vol, p, ct, o.Metric, o.RecentDays, out whyNot, source.Verify);
                }
                else
                {
                    int threads = o.Threads > 0 ? o.Threads : vol.RecommendedThreads;
                    tree = DirectoryScanner.Refresh(old, vol, threads, p, ct, o.Metric, o.RecentDays, out whyNot, source.Verify);
                }
                ct.ThrowIfCancellationRequested();
                if (!ReferenceEquals(tree, old)) source.Verify();  // an unchanged scan was checked just before its journal position advanced
                if (tree != null) tree.LastRefreshElapsed = clock.Elapsed;
                if (tree != null && !ReferenceEquals(tree, old) && !DeferTidyUp)
                {
                    tree.TrimWorkingSet();
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect();
                }
                return tree;
            }
            catch (OperationCanceledException) { throw; }
            catch (ScanUnavailableException) { throw; }
            catch (Exception ex)
            {
                source?.Verify();
                whyNot = "the refresh failed (" + ex.Message + ")";
                return null;
            }
        }

        static FileTree ScanCore(ScanOptions o, ScanProgress p, CancellationToken ct)
        {
            if (ScanSet.IsSet(o.Path))
            {
                string target = ScanSet.Canonical(o.Path);
                if (ScanSet.IsSet(target)) return ScanSetCore(target, o, p, ct, o.PreviousSet);
                o = Clone(o, target);   // what was left is one folder (the others were inside it): a plain scan of it
            }
            string path = NormalizePath(o.Path);
            if (IgnoredPaths.Current.Hides(path)) throw new ScanException(IgnoredPaths.Reason);
            if (Wsl.IsBridgePath(path))
            {
                if (p.Live != null) p.Live.For(path).Progress = p;
                // inside a Linux distro: the distro lists itself (see WslScanner for why not folder by folder)
                var linux = WslScanner.Scan(path, p, ct, o.Metric, o.RecentDays);
                linux.RequestedPath = path;
                return linux;
            }
            using var source = new ScanSource(path);
            if (!source.Present) throw ScanUnavailableException.ForPath(path);
            try { return ScanMounted(path, source, o, p, ct); }
            finally
            {
                ct.ThrowIfCancellationRequested();
                source.Verify();
            }
        }

        static FileTree ScanMounted(string path, ScanSource source, ScanOptions o, ScanProgress p, CancellationToken ct)
        {
            var vol = VolumeInfo.ForPath(path);
            if (p.Live != null)
            {
                var part = p.Live.For(path);
                part.Volume = vol;
                part.Progress = p;
            }
            string note = null, tree0Note = null;

            if (o.Method == ScanMethod.Mft && !CanUseMft(vol) && !CanReadFat(vol))
                throw new ScanException(CanFastScanIfElevated(vol)
                    ? "Fast scan needs administrator rights."
                    : "Fast scan works on NTFS, exFAT and FAT drives (this one is " + vol.FileSystem + "). Set \"How drives are scanned\" to Automatic in Settings.");

            if (o.Method != ScanMethod.Enumerate && CanReadFat(vol))
            {
                // a FAT or exFAT drive, read directly; anything that does not add up there is read the standard way
                try
                {
                    var tree = FatScanner.Scan(path, vol, p, ct, o.Metric, o.RecentDays);
                    tree.RequestedPath = path;
                    return tree;
                }
                catch (OperationCanceledException) { throw; }
                catch (FatNotFaster ex)
                {
                    tree0Note = "Standard scan: " + ex.Message + ".";   // nothing failed: no warning
                }
                catch (Exception ex)
                {
                    source.Verify();
                    note = "Fast scan of the " + vol.FileSystem + " drive failed (" + ex.Message + "); used a standard scan instead.";
                    p.Phase = "Switching to a standard scan";
                }
            }

            if (o.Method != ScanMethod.Enumerate && CanUseMft(vol))
            {
                try
                {
                    var tree = RefreshSavedDrive(vol, o, p, ct) ?? NtfsMftScanner.Scan(vol, p, ct, o.Metric, o.RecentDays, o.KeepRefreshState);
                    tree.RequestedPath = path;
                    if (o.LimitToFolder && !string.Equals(tree.RootPath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        int node = tree.FindByPath(path);
                        if (node < 0 || !tree.IsDir(node)) throw new ScanException("The folder was not found in the drive index: " + path);
                        var copyTime = System.Diagnostics.Stopwatch.StartNew();
                        var folder = FileTree.FolderFromScan(tree, node, path);
                        folder.Elapsed = tree.Elapsed + copyTime.Elapsed;
                        return folder;
                    }
                    return tree;
                }
                catch (OperationCanceledException) { throw; }
                catch (ScanUnavailableException) { throw; }
                catch (Exception ex) when (o.Method == ScanMethod.Auto)
                {
                    source.Verify();
                    note = "Fast MFT scan failed (" + ex.Message + "); used directory enumeration instead.";
                    p.Phase = "Switching to a standard scan";
                }
                catch (Exception ex)
                {
                    // Fast scan was asked for by name: say what to do, and keep the technical reason for the log
                    throw new ScanException("Fast scan could not read this drive. Set \"How drives are scanned\" to Automatic in Settings and scan again.", ex);
                }
            }

            int threads = o.Threads > 0 ? o.Threads : vol.RecommendedThreads;
            var t = DirectoryScanner.Scan(path, vol, threads, p, ct, o.Metric, o.RecentDays, o.RequireCompleteListing);
            t.RequestedPath = path;
            if (tree0Note != null) t.Notes.Insert(0, tree0Note);
            if (note != null)
            {
                t.Notes.Insert(0, note);
                t.FastScanFailed = true;    // the window says so: otherwise a slow scan under "Fast scan on" would be a riddle
            }
            return t;
        }

        static ScanOptions Clone(ScanOptions o, string path) => new ScanOptions
        {
            Path = path,
            Method = o.Method,
            Threads = o.Threads,
            Metric = o.Metric,
            RecentDays = o.RecentDays,
            KeepRefreshState = o.KeepRefreshState,
            UseSavedDriveIndex = o.UseSavedDriveIndex,
        };

        static FileTree RefreshSavedDrive(VolumeInfo vol, ScanOptions o, ScanProgress p, CancellationToken ct)
        {
            if (!o.UseSavedDriveIndex || !o.KeepRefreshState || vol.SeekPenalty != true) return null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            p.Phase = "Opening the saved drive index";
            var saved = ScanCache.LoadDriveBaseline(vol.Root, o.Metric, o.RecentDays);
            if (saved == null) return null;
            ct.ThrowIfCancellationRequested();
            var tree = NtfsMftScanner.Refresh(saved, vol, p, ct, o.Metric, o.RecentDays, out _);
            if (tree == null)
            {
                Interlocked.Exchange(ref p.BytesRead, 0);
                return null;
            }
            tree.FromCache = false;
            tree.Elapsed = clock.Elapsed;
            tree.LastRefreshElapsed = tree.Elapsed;
            if (ReferenceEquals(tree, saved)) tree.Notes.Clear(); // those timings described the earlier full read
            tree.Notes.Add("Saved NTFS index checked against the change journal. " + tree.RefreshNote);
            return tree;
        }

        // ------------------------------------------------------------------ several drives and folders at once

        /// <summary>
        /// A scan of several drives and folders as one: every drive is read at the same time as the others (each by
        /// its fastest way), a drive with several of the folders only once, and the results are put together under one
        /// invisible top entry.  Folders that are not there are left out and named in <see cref="FileTree.MissingParts"/>.
        /// </summary>
        static FileTree ScanSetCore(string target, ScanOptions o, ScanProgress p, CancellationToken ct, FileTree previous)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var started = DateTime.Now;
            if (p.Live != null) p.Live.SetStarted = started;
            var folders = ScanSet.Parts(target);
            var missing = new List<string>();
            var present = new List<string>();
            foreach (string f in folders)
            {
                bool there;
                try { there = Wsl.IsBridgePath(f) || Directory.Exists(f); }   // a distro is asked once, by its scan
                catch { there = false; }
                (there ? present : missing).Add(f);
                if (!there && p.Live != null) p.Live.For(f).Unavailable = true;
            }
            if (present.Count == 0)
                throw new ScanUnavailableException(folders.Length == 2
                    ? "Neither " + folders[0] + " nor " + folders[1] + " is there (a drive that is not connected?)."
                    : "None of the " + folders.Length + " folders of this scan is there (drives that are not connected?).");

            // one job per drive: a Fast scan reads a drive once, however many of its folders are in the set
            var groups = present.GroupBy(VolumeKey, StringComparer.OrdinalIgnoreCase).Select(g => (Drive: g.Key, Paths: g.ToList())).ToList();
            var progress = groups.Select(_ => new ScanProgress { Live = p.Live, Pause = p.Pause }).ToArray();
            var results = new GroupResult[groups.Count];
            var baselines = previous != null && previous.Version == previous.RefreshDrivesVersion &&
                string.Equals(previous.Target, target, StringComparison.OrdinalIgnoreCase) ? previous.RefreshDrives ?? o.PreviousDrives : o.PreviousDrives;
            var jobs = new Task[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                int g = i;
                if (o.Background) progress[g].WorkerPriority = ThreadPriority.BelowNormal;
                jobs[g] = Task.Factory.StartNew(() =>
                {
                    progress[g].RestartClock();
                    results[g] = ScanGroup(groups[g].Paths, o, progress[g], ct, baselines);
                    progress[g].FinishDrive();
                }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            var names = groups.Select(g => g.Drive.TrimEnd('\\')).ToArray();
            try
            {
                while (!Task.WaitAll(jobs, 100)) AddUp(p, progress, names, jobs);
            }
            catch (AggregateException ex)
            {
                ct.ThrowIfCancellationRequested();
                var first = ex.Flatten().InnerExceptions.FirstOrDefault();
                if (first is OperationCanceledException) throw first;
                throw new ScanException("The scan failed: " + (first?.Message ?? ex.Message), first);
            }
            AddUp(p, progress, names, jobs);
            ct.ThrowIfCancellationRequested();

            p.Drives = "";
            p.Phase = "Putting the results together";
            var parts = new List<(FileTree Tree, int Node, string Path)>();
            var notes = new List<string>();
            foreach (var r in results)
            {
                parts.AddRange(r.Parts);
                missing.AddRange(r.Failed);
                notes.AddRange(r.Notes);
            }
            if (parts.Count == 0)
            {
                string message = "None of the folders of this scan could be read." + (notes.Count > 0 ? " " + notes[0] : "");
                if (results.All(r => r.Unavailable == r.Failed.Count)) throw new ScanUnavailableException(message);
                throw new ScanException(message);
            }
            parts.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            long readMs = sw.ElapsedMilliseconds;
            var tree = FileTree.Combine(parts, target, o.Metric, o.RecentDays);
            long combineMs = sw.ElapsedMilliseconds - readMs;

            var trees = parts.Select(x => x.Tree).Distinct().ToList();
            foreach (var drive in trees.Where(t => t.Mft != null))
            {
                drive.TrimWorkingSet();
                tree.RefreshDrives ??= new Dictionary<string, FileTree>(StringComparer.OrdinalIgnoreCase);
                tree.RefreshDrives[drive.VolumeRoot] = drive;
            }
            tree.RefreshDrivesVersion = tree.Version;
            // (a Linux distro among them does not make the scan of the drives a different kind)
            var methods = trees.Select(t => t.ScanMethod ?? "").Where(m => m != WslScanner.Method).Distinct().ToList();
            if (methods.Count == 0) methods.Add(WslScanner.Method);
            // Fast scans of NTFS and of FAT drives together are still all Fast scan (the name starts as the NTFS one does)
            bool Fast(string m) => m.StartsWith("NTFS MFT", StringComparison.Ordinal) || m == FatScanner.Method;
            tree.ScanMethod = methods.All(m => m.StartsWith("NTFS MFT", StringComparison.Ordinal)) ? methods[0]
                            : methods.Count == 1 ? methods[0]
                            : methods.All(Fast) ? "NTFS MFT and FAT direct"
                            : MixedMethod;
            tree.FileSystem = string.Join(", ", trees.Select(t => t.FileSystem).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase));
            tree.ScannedAt = tree.FullScanAt = started;
            tree.Elapsed = sw.Elapsed;
            tree.DriveTimes = groups.Select((g, i) => (g.Drive, progress[i].DriveElapsed)).ToArray();
            tree.DeniedCount = trees.Sum(t => t.DeniedCount);
            tree.OrphanCount = trees.Sum(t => t.OrphanCount);
            tree.HardLinkCount = trees.Sum(t => t.HardLinkCount);
            tree.HardLinkDuplicateBytes = trees.Sum(t => t.HardLinkDuplicateBytes);
            tree.ScanThreads = trees.Max(t => t.ScanThreads);
            tree.FastScanFailed = results.Any(r => r.FastScanFailed);
            tree.MissingParts = missing.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToArray();
            tree.PartUsedBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in parts)
            {
                tree.PartUsedBytes[x.Path] = Math.Max(0, x.Tree.VolumeTotalBytes - x.Tree.VolumeFreeBytes);
                var space = x.Tree.Capacity(x.Node);
                if (space.Total <= 0) continue;
                tree.DriveSpace ??= new Dictionary<int, (long, long)>();
                tree.DriveSpace[tree.FindByPath(x.Path)] = space;
            }
            tree.Notes.Add($"Scan of {parts.Count} folders on {groups.Count} drives, read at the same time: {readMs:N0} ms; put together as one in {combineMs:N0} ms");
            tree.Notes.AddRange(notes);
            foreach (var t in trees)
            {
                // An unchanged drive returns its earlier tree. Its full-read timings belong to the earlier scan.
                if (baselines != null && baselines.TryGetValue(t.VolumeRoot, out var before) && ReferenceEquals(before, t)) continue;
                foreach (var n in t.Notes) tree.Notes.Add(t.RootPath + ": " + n);
            }
            if (tree.MissingParts.Length > 0) tree.Notes.Add("Not scanned (not there): " + string.Join(", ", tree.MissingParts));
            foreach (var r in results) r?.Parts.Clear();
            return tree;
        }

        /// <summary>The drive a folder is on (folders on one drive are read together).</summary>
        static string VolumeKey(string folder)
        {
            if (Wsl.TryParse(folder, out string distro, out _)) return Wsl.BridgeRoot + distro + "\\";
            try { return VolumeInfo.GetVolumeRoot(folder); }
            catch { return Path.GetPathRoot(folder) ?? folder; }
        }

        // A drive can only enumerate one of its scan roots at a time. Recheck the user's choice
        // between roots, keeping their original order when no waiting root was requested.
        static IEnumerable<string> InRequestOrder(List<string> paths, LiveScan live)
        {
            if (live == null || paths.Count < 2) return paths;
            return Remaining();

            IEnumerable<string> Remaining()
            {
                var ordered = paths;
                string previous = null;
                for (int i = 0; i < ordered.Count; i++)
                {
                    string focus = live.PreferredPath;
                    if (focus != null && focus != previous)
                    {
                        int next = ordered.FindIndex(i, p => ScanSet.Contains(p, focus));
                        if (next > i)
                        {
                            if (ordered == paths) ordered = new List<string>(paths);
                            string requested = ordered[next];
                            ordered.RemoveAt(next);
                            ordered.Insert(i, requested);
                        }
                    }
                    previous = focus;
                    yield return ordered[i];
                }
            }
        }

        sealed class GroupResult
        {
            public readonly List<(FileTree Tree, int Node, string Path)> Parts = new List<(FileTree Tree, int Node, string Path)>();
            public readonly List<string> Failed = new List<string>();
            public readonly List<string> Notes = new List<string>();
            public bool FastScanFailed;
            public int Unavailable;
        }

        /// <summary>The folders of one drive: one Fast scan for all of them when it can be used, else one standard scan each.</summary>
        static GroupResult ScanGroup(List<string> folders, ScanOptions o, ScanProgress p, CancellationToken ct,
            Dictionary<string, FileTree> baselines)
        {
            var sources = new Dictionary<string, ScanSource>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Wsl.IsBridgePath(folders[0]))
                    foreach (string path in folders) sources.Add(path, new ScanSource(path));
                return ReadGroup(folders, o, p, ct, baselines, sources);
            }
            finally { foreach (var source in sources.Values) source.Dispose(); }
        }

        static GroupResult ReadGroup(List<string> folders, ScanOptions o, ScanProgress p, CancellationToken ct,
            Dictionary<string, FileTree> baselines, Dictionary<string, ScanSource> sources)
        {
            var r = new GroupResult();
            void Ready(FileTree tree, int node, string path)
            {
                ct.ThrowIfCancellationRequested();
                if (sources.TryGetValue(path, out var source) && !source.Available())
                {
                    Failed(path, unavailable: true);
                    return;
                }
                r.Parts.Add((tree, node, path));
                if (p.Live != null)
                {
                    var part = p.Live.For(path);
                    part.Ready = tree;
                    part.LastIndex = null;
                    part.Previous = null;
                    part.Overlay = default;
                    p.Live.PartFinished?.Invoke(tree, node, path, p.Live.SetStarted);
                }
                tree.TrimWorkingSet();
            }
            void Failed(string path, bool unavailable = false)
            {
                if (unavailable) r.Unavailable++;
                r.Failed.Add(path);
                if (p.Live != null) p.Live.For(path).Unavailable = true;
            }
            void Started(string path, bool enumerating = false)
            {
                if (p.Live == null) return;
                var part = p.Live.For(path);
                if (enumerating) Interlocked.Exchange(ref part.EnumerationStartBytes, Interlocked.Read(ref p.Bytes));
                part.Progress = p;
            }
            if (Wsl.IsBridgePath(folders[0]))
            {
                // folders of one Linux distro: each listed by the distro itself
                foreach (string f in InRequestOrder(folders, p.Live))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        Started(f);
                        var t = WslScanner.Scan(f, p, ct, o.Metric, o.RecentDays);
                        Ready(t, t.Root, f);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        Failed(f);
                        r.Notes.Add(f + " could not be scanned: " + ex.Message);
                    }
                }
                return r;
            }
            var vol = VolumeInfo.ForPath(folders[0]);
            if (p.Live != null)
                foreach (var path in folders) p.Live.For(path).Volume = vol;
            var rest = folders;
            if (o.Method != ScanMethod.Enumerate && CanUseMft(vol))
            {
                try
                {
                    foreach (string f in folders) Started(f);
                    // A full sequential read of an SSD overlaps the slow drive. Keep the extra tree only for a
                    // spinning disk, where re-reading a large index can hold up the other drives for tens of seconds.
                    bool keep = o.KeepRefreshState && vol.SeekPenalty == true;
                    FileTree t = null;
                    if (keep && baselines != null && baselines.TryGetValue(vol.Root, out var old) &&
                        old.Metric == o.Metric && old.RecentDays == o.RecentDays)
                    {
                        t = NtfsMftScanner.Refresh(old.FullIndex, vol, p, ct, o.Metric, o.RecentDays, out string why);
                        r.Notes.Add(vol.Root + (t != null ? " checked against the change journal. " + t.RefreshNote
                                                         : " read in full: " + why + "."));
                        if (t == null) Interlocked.Exchange(ref p.BytesRead, 0);
                    }
                    else if (keep) t = RefreshSavedDrive(vol, o, p, ct);
                    if (t == null) t = NtfsMftScanner.Scan(vol, p, ct, o.Metric, o.RecentDays, keep);
                    rest = new List<string>();
                    foreach (string f in folders)
                    {
                        int node = t.FindByPath(f);
                        if (node >= 0 && t.IsDir(node)) Ready(t, node, f);
                        else rest.Add(f);   // reached through a link, say: listed the standard way below
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (ScanUnavailableException ex)
                {
                    foreach (string path in folders) Failed(path, unavailable: true);
                    r.Notes.Add(ex.Message);
                    return r;
                }
                catch (Exception ex)
                {
                    r.Notes.Add("Fast scan of " + vol.Root + " failed (" + ex.Message + "); used a standard scan instead.");
                    r.FastScanFailed = true;
                    rest = folders;
                }
            }
            else if (o.Method != ScanMethod.Enumerate && CanReadFat(vol))
            {
                // a FAT or exFAT drive: each folder read directly on its own (finding one reads only the folders on the way)
                rest = new List<string>();
                foreach (string f in InRequestOrder(folders, p.Live))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        Started(f);
                        var t = FatScanner.Scan(f, vol, p, ct, o.Metric, o.RecentDays);
                        Ready(t, t.Root, f);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (FatNotFaster ex)
                    {
                        r.Notes.Add(f + ": standard scan - " + ex.Message + ".");
                        rest.Add(f);
                    }
                    catch (Exception ex)
                    {
                        r.Notes.Add("Fast scan of " + f + " failed (" + ex.Message + "); used a standard scan instead.");
                        r.FastScanFailed = true;
                        rest.Add(f);
                    }
                }
            }
            else if (o.Method == ScanMethod.Mft)
                r.Notes.Add("Fast scan cannot read " + vol.Root + " (" + (CanFastScanIfElevated(vol) ? "it needs administrator rights" : vol.FileSystem + ": not NTFS, exFAT or FAT") + "); used a standard scan.");
            int threads = o.Threads > 0 ? o.Threads : vol.RecommendedThreads;
            foreach (string f in InRequestOrder(rest, p.Live))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Started(f, enumerating: true);
                    var t = DirectoryScanner.Scan(f, vol, threads, p, ct, o.Metric, o.RecentDays);
                    Ready(t, t.Root, f);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Failed(f, ex is ScanUnavailableException || !sources[f].Available());
                    r.Notes.Add(f + " could not be scanned: " + ex.Message);
                }
            }
            return r;
        }

        /// <summary>The method of a scan whose drives were read some by Fast scan, some by a standard scan.</summary>
        public const string MixedMethod = "Standard scan and Fast scan";

        static bool IsFast(string method) => method.StartsWith("NTFS MFT", StringComparison.Ordinal) || method == FatScanner.Method;

        /// <summary>The progress of every drive, added up, for the window.</summary>
        static void AddUp(ScanProgress p, ScanProgress[] parts, string[] names, Task[] jobs)
        {
            int drives = parts.Length;
            long files = 0, dirs = 0, bytes = 0, read = 0, toRead = 0;
            int errors = 0;
            string current = null, phase = null;
            for (int i = 0; i < drives; i++)
            {
                var x = parts[i];
                files += Interlocked.Read(ref x.Files);
                dirs += Interlocked.Read(ref x.Dirs);
                bytes += Interlocked.Read(ref x.Bytes);
                read += Interlocked.Read(ref x.BytesRead);
                toRead += Interlocked.Read(ref x.BytesToRead);
                errors += Volatile.Read(ref x.Errors);
                string path = x.CurrentPath;
                if (current == null && !string.IsNullOrEmpty(path) && !jobs[i].IsCompleted) current = path;
                if (phase == null) phase = x.Phase;
            }
            Interlocked.Exchange(ref p.Files, files);
            Interlocked.Exchange(ref p.Dirs, dirs);
            Interlocked.Exchange(ref p.Bytes, bytes);
            Interlocked.Exchange(ref p.BytesRead, read);
            Interlocked.Exchange(ref p.BytesToRead, toRead);
            Interlocked.Exchange(ref p.Errors, errors);
            p.CurrentPath = current ?? "";
            p.Phase = drives > 1 ? "Scanning " + drives + " drives at once" : phase ?? "Scanning";
            if (drives == 1) { p.Method = parts[0].Method; return; }

            // the way the drives are read so far: all Fast scan, all standard, or some of each
            var methods = parts.Select(x => x.Method).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
            p.Method = methods.Count == 0 ? ""
                     : methods.All(IsFast) ? (methods.Count == 1 ? methods[0] : "NTFS MFT and FAT direct")
                     : methods.Any(IsFast) ? MixedMethod
                     : methods[0];

            // the drives still being read, each with how far it has got
            var going = new List<string>();
            for (int i = 0; i < drives; i++)
            {
                if (jobs[i].IsCompleted) continue;
                double f = parts[i].Fraction;
                going.Add(names[i] + " " + (f >= 1 ? "finishing" : f >= 0 ? (int)(f * 100) + "%"
                                          : Format.Count(Interlocked.Read(ref parts[i].Files)) + " files"));
            }
            int done = drives - going.Count;
            p.Drives = going.Count == 0 ? ""
                     : "Still reading " + string.Join(", ", going) + (done > 0 ? ", " + done + " of " + drives + " drives done" : "");
        }
    }
}
