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
    /// --check-fat X: (or a folder on it) Fast scan of a real FAT or exFAT drive against the standard scan of the same
    /// place - the same names, sizes, allocated sizes, times and attributes, entry for entry - and how long each
    /// takes.  The standard scan runs first: right after the drive is plugged in, Windows has none of its folders in
    /// memory yet, which is when a scan of a stick or a card is slow (the direct read never uses that memory).
    /// With --fresh, a small file is made in the scanned folder just before the direct read (and removed at the end):
    /// is a file made a moment ago in it?  Windows writes a new folder entry to the drive a little later; if it is not
    /// there yet, the check reads again every 2 seconds to see how long that takes.
    /// </summary>
    static class FatCheck
    {
        public static bool Run(StringBuilder sb, string place, bool fresh)
        {
            string root = ScanEngine.NormalizePath(place);
            var vol = VolumeInfo.ForPath(root);
            sb.AppendLine($"=== Fast scan of a FAT / exFAT drive vs. the standard scan: {root} ({vol.FileSystem}, {vol.BusType} {vol.Kind}, " +
                          $"{Format.Bytes(vol.TotalBytes)}, cluster {vol.ClusterSize:N0} bytes) ===");
            if (!FatScanner.Supports(vol)) { sb.AppendLine("Not on a FAT or exFAT drive with a letter: nothing to check."); return false; }
            if (!Elevation.IsAdministrator) { sb.AppendLine("Reading a drive directly needs administrator rights: run this from an administrator window."); return false; }
            if (!Directory.Exists(root)) { sb.AppendLine("There is no such folder."); return false; }

            var ct = CancellationToken.None;
            string probe = null, renamedFrom = null, renamedTo = null, deleted = null;
            bool ok = true;
            try
            {
                if (fresh)
                {
                    // two files that are old by the time of the Fast scan: one is renamed and one deleted just before it
                    string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
                    renamedFrom = Path.Combine(root, "spacetide-check-" + tag + "-a.tmp");
                    renamedTo = Path.Combine(root, "spacetide-check-" + tag + "-renamed.tmp");
                    deleted = Path.Combine(root, "spacetide-check-" + tag + "-b.tmp");
                    File.WriteAllBytes(renamedFrom, new byte[3000]);
                    File.WriteAllBytes(deleted, new byte[4000]);
                }
                var sw = Stopwatch.StartNew();
                var standard = DirectoryScanner.Scan(root, vol, vol.RecommendedThreads, new ScanProgress(), ct, SizeMetric.OnDisk, 30);
                long stdMs = sw.ElapsedMilliseconds;

                if (fresh)
                {
                    probe = Path.Combine(root, "spacetide-check-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                    File.WriteAllBytes(probe, new byte[12345]);
                    File.Move(renamedFrom, renamedTo);
                    File.Delete(deleted);
                }
                sw.Restart();
                var direct = FatScanner.Scan(root, vol, new ScanProgress(), ct, SizeMetric.OnDisk, 30, evenThroughVolume: true);
                long fatMs = sw.ElapsedMilliseconds;
                sw.Restart();
                var again = DirectoryScanner.Scan(root, vol, vol.RecommendedThreads, new ScanProgress(), ct, SizeMetric.OnDisk, 30);
                long stdWarmMs = sw.ElapsedMilliseconds;

                sb.AppendLine($"Standard scan, first: {stdMs:N0} ms   ({standard.Files[standard.Root]:N0} files, {standard.Dirs[standard.Root]:N0} folders, {Format.Bytes(standard.Alloc[standard.Root])})");
                sb.AppendLine($"Fast scan (direct):   {fatMs:N0} ms   ({direct.Files[direct.Root]:N0} files, {direct.Dirs[direct.Root]:N0} folders, {Format.Bytes(direct.Alloc[direct.Root])})");
                sb.AppendLine($"Standard scan, again: {stdWarmMs:N0} ms   (Windows now has the folders in memory)");
                if (fatMs > 0) sb.AppendLine($"Fast scan took {(double)fatMs / Math.Max(1, stdMs):0.00}x the time of the first standard scan, {(double)fatMs / Math.Max(1, stdWarmMs):0.00}x the second" +
                                             " (below 1: faster). The first one only counts right after the drive was plugged in.");
                foreach (var n in direct.Notes) sb.AppendLine("  " + n);

                if (probe != null)
                {
                    bool inDirect = direct.FindByPath(probe) >= 0, inAgain = again.FindByPath(probe) >= 0;
                    sb.AppendLine($"A file made just before the Fast scan ({Path.GetFileName(probe)}): {(inDirect ? "in" : "NOT in")} the Fast scan, " +
                                  $"{(inAgain ? "in" : "NOT in")} the standard scan after it.");
                    // as after a rename or a recycle in the app, which scans again at once
                    bool oldName = direct.FindByPath(renamedFrom) >= 0, newName = direct.FindByPath(renamedTo) >= 0, gone = direct.FindByPath(deleted) < 0;
                    sb.AppendLine($"A file renamed just before: {(newName && !oldName ? "under its new name only" : $"new name {(newName ? "in" : "NOT in")}, old name {(oldName ? "STILL in" : "not in")}")} the Fast scan; " +
                                  $"a file deleted just before: {(gone ? "not in it" : "STILL in it")}.");
                    if (oldName || !newName || !gone) ok = false;
                    if (!inDirect)
                    {
                        ok = false;
                        // how long until Windows has written it to the drive
                        var wait = Stopwatch.StartNew();
                        for (int i = 0; i < 5 && !inDirect; i++)
                        {
                            Thread.Sleep(2000);
                            inDirect = FatScanner.Scan(root, vol, new ScanProgress(), ct, SizeMetric.OnDisk, 30, evenThroughVolume: true).FindByPath(probe) >= 0;
                        }
                        sb.AppendLine(inDirect ? $"  It was in a Fast scan {wait.Elapsed.TotalSeconds:0} s later (Windows writes new folder entries to the drive a little later)."
                                               : "  It was still not in a Fast scan 10 s later.");
                    }
                }

                sb.AppendLine("-- the Fast scan vs. the standard scan after it, entry for entry --");
                bool same = RefreshCheck.Compare(sb, direct, again, excuseLaterChanges: false);
                ok &= same;
                sb.AppendLine(ok ? "RESULT: PASS - the Fast scan of this drive is the standard scan, entry for entry" + (fresh ? ", a file made, one renamed and one deleted a moment before included" : "")
                                 : "RESULT: DIFFERENT - see the lines above");
                return ok;
            }
            finally
            {
                foreach (string f in new[] { probe, renamedFrom, renamedTo, deleted })
                    if (f != null && File.Exists(f)) try { File.Delete(f); sb.AppendLine("Removed " + f + "."); } catch (Exception ex) { sb.AppendLine("Could not remove " + f + ": " + ex.Message); }
            }
        }
    }
}
