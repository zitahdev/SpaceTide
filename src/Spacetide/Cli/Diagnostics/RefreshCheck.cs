using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// Verification of the change-journal refresh: a refreshed scan must equal a fresh full scan entry for entry.
    /// On a live drive things keep changing between the two, so:
    ///  - folders that the journal shows changed *after* the refresh's end point are excused (and counted);
    ///  - a file that a program keeps open and keeps writing changes without any journal record, so a difference there
    ///    can be honest (it grew after the refresh) or a miss (the refresh showed an old size).  The two are told apart
    ///    with the previous round's full scan: a refreshed value OLDER than what an earlier scan already saw is stale.
    /// The check fails on entries present on one side only and on provably stale files; other differences are reported
    /// with the bytes involved.
    /// </summary>
    static class RefreshCheck
    {
        static FileTree Full(string path) =>
            ScanEngine.Scan(new ScanOptions { Path = path, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);

        /// <summary>--verify-refresh: full scan, optional wait, refresh, full scan again, compare.</summary>
        public static bool Run(StringBuilder sb, string path, int waitSeconds, int rounds)
        {
            var baseline = Full(path);
            sb.AppendLine($"Baseline full scan: {baseline.Files[baseline.Root]:N0} files, {baseline.Dirs[baseline.Root]:N0} folders in {baseline.Elapsed.TotalMilliseconds:N0} ms; " +
                          $"{baseline.OpenFiles.Count:N0} files were being written" +
                          (baseline.GapAtFullScan != long.MinValue ? $"; drive used space minus scan total: {Format.Bytes(baseline.GapAtFullScan)}" : ""));
            bool ok = true;
            var current = baseline;
            FileTree previousFull = baseline;
            for (int round = 1; round <= rounds; round++)
            {
                if (waitSeconds > 0) Thread.Sleep(waitSeconds * 1000);
                var sw = Stopwatch.StartNew();
                var refreshed = ScanEngine.Refresh(current, new ScanOptions { Path = path }, new ScanProgress(), CancellationToken.None, out string why);
                sw.Stop();
                if (refreshed == null)
                {
                    sb.AppendLine($"Round {round}: refresh declined - {why}");
                    return false;
                }
                sb.AppendLine($"Round {round}: refreshed in {sw.ElapsedMilliseconds:N0} ms - {refreshed.RefreshNote}");
                foreach (var note in refreshed.Notes) if (note.StartsWith("Phases") && !ReferenceEquals(refreshed, current)) sb.AppendLine("  " + note);
                var full = Full(path);
                sb.AppendLine($"  full scan for comparison: {full.Files[full.Root]:N0} files, {full.Dirs[full.Root]:N0} folders in {full.Elapsed.TotalMilliseconds:N0} ms " +
                              $"=> refresh was {full.Elapsed.TotalMilliseconds / Math.Max(1, sw.ElapsedMilliseconds):0.0}x faster");
                if (!Compare(sb, refreshed, full, excuseLaterChanges: true, previousFull: previousFull, exact: false)) ok = false;
                current = refreshed;
                previousFull = full;
            }
            sb.AppendLine(ok ? "RESULT: PASS - nothing missing, nothing extra, no stale file" : "RESULT: FAIL");
            return ok;
        }

        /// <summary>Compares a refreshed scan with a full scan made right after it.</summary>
        /// <param name="exact">Every entry must be identical (quiet test folders); otherwise the live-drive rules above apply.</param>
        public static bool Compare(StringBuilder sb, FileTree refreshed, FileTree full, bool excuseLaterChanges, FileTree previousFull = null, bool exact = true)
        {
            bool[] skipChildren = null, ignoreTime = null;
            long excused = 0;
            if (excuseLaterChanges && refreshed.FileId != null)
            {
                var later = UsnJournal.ReadSince(refreshed.VolumeRoot, refreshed.JournalId, refreshed.JournalUsn, null, out _);
                if (later != null && later.Parents.Count > 0)
                {
                    skipChildren = new bool[refreshed.Count];
                    ignoreTime = new bool[refreshed.Count];
                    var alive = refreshed.Reachable();
                    for (int i = 0; i < refreshed.Count; i++)
                    {
                        if (!alive[i] || !refreshed.IsDir(i) || !later.Parents.Contains(refreshed.FileId[i])) continue;
                        skipChildren[i] = true;
                        excused++;
                        for (int v = i; v >= 0 && !ignoreTime[v]; v = refreshed.Parent[v]) ignoreTime[v] = true;
                    }
                }
            }
            var d = TreeDiff.Compare(refreshed, full, exact ? 30 : 0, skipChildren, ignoreTime);
            sb.AppendLine($"  compared {d.Compared:N0} entries: only in refreshed {d.OnlyA:N0}, only in full {d.OnlyB:N0}, different {d.Different:N0}" +
                          (excused > 0 ? $"  ({excused:N0} folders that changed after the refresh were not compared)" : ""));
            foreach (var s in d.Samples) sb.AppendLine("    " + s);
            if (excused == 0)
            {
                int a = refreshed.Root, b = full.Root;
                bool totals = refreshed.Files[a] == full.Files[b] && refreshed.Dirs[a] == full.Dirs[b] && refreshed.Size[a] == full.Size[b] &&
                              refreshed.Alloc[a] == full.Alloc[b] && refreshed.HardLinkCount == full.HardLinkCount;
                sb.AppendLine($"  totals {(totals ? "identical" : "differ")}: {refreshed.Files[a]:N0} / {full.Files[b]:N0} files, {refreshed.Dirs[a]:N0} / {full.Dirs[b]:N0} folders, " +
                              $"{refreshed.Alloc[a]:N0} / {full.Alloc[b]:N0} bytes on disk, {refreshed.HardLinkCount:N0} / {full.HardLinkCount:N0} hard-linked files");
                if (exact && !totals) return false;
            }
            if (exact) return d.Same;

            // live drive: what kind of differences, how many bytes, and is any of them a miss?
            int stale = 0;
            long staleBytes = 0;
            int shown = 0;
            foreach (int node in d.DifferentFilesA)
            {
                string path = refreshed.GetPath(node);
                int inFull = full.FindByPath(path);
                int before = previousFull != null ? previousFull.FindByPath(path) : -1;
                bool isStale = before >= 0 && !previousFull.IsDir(before) &&
                               (refreshed.Modified[node] < previousFull.Modified[before] ||
                                (refreshed.Modified[node] == previousFull.Modified[before] && refreshed.Size[node] < previousFull.Size[before]));
                if (isStale)
                {
                    stale++;
                    if (inFull >= 0) staleBytes += Math.Abs(full.Alloc[inFull] - refreshed.Alloc[node]);
                }
                if (shown < 12 && inFull >= 0)
                {
                    shown++;
                    sb.AppendLine($"    {(isStale ? "STALE  " : "moved on")}: {path}  size {refreshed.Size[node]:N0} -> {full.Size[inFull]:N0}, on disk {refreshed.Alloc[node]:N0} -> {full.Alloc[inFull]:N0}, " +
                                  $"written {Format.Date(refreshed.Modified[node])} -> {Format.Date(full.Modified[inFull])}");
                }
            }
            if (d.Different > 0)
                sb.AppendLine($"  differences: {d.OnDiskDiffers:N0} files differ on disk by {Format.Bytes(d.OnDiskBytes)} in total; {d.LogicalOnly:N0} only in logical size " +
                              $"({Format.Bytes(d.LogicalBytes)}); {d.DateOrFlagsOnly:N0} only in date; {d.FoldersDiffer:N0} folder times follow from those.");
            sb.AppendLine(stale == 0
                ? "  no file was provably stale (none showed an older state than the previous full scan had already seen)"
                : $"  PROVABLY STALE: {stale:N0} files showed an older state than the previous full scan had already seen ({Format.Bytes(staleBytes)} on disk)");
            return d.OnlyA == 0 && d.OnlyB == 0 && stale == 0;
        }
    }
}
