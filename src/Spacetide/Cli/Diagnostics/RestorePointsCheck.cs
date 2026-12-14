using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.Cli
{
    /// <summary>
    /// --restore-points X: (administrator) - which restore points Windows keeps of a drive, and how many of the
    /// drive's deleted files they still hold: of the files the drive's own index still names, and of those only
    /// Windows' record of changes still names (their record is another file's).  Each is looked for by its number
    /// in the index and by the place it had.  Nothing is written, and no file's contents are read.
    /// </summary>
    static class RestorePointsCheck
    {
        public static bool Run(StringBuilder sb, string drive, int max)
        {
            string root = drive.TrimEnd('\\', ':') + ":\\";
            var vol = root.Length == 3 ? VolumeInfo.Query(root) : null;
            if (vol == null || !vol.IsReady) { sb.AppendLine($"There is no drive {drive} (give a drive letter such as C:)."); return false; }
            sb.AppendLine($"=== Restore points of {vol.Root} - {vol.FileSystem}, {vol.DeviceDescription} ===");
            if (!Elevation.IsAdministrator) { sb.AppendLine("NOT RUN: restore points can be looked into only with administrator rights."); return true; }
            using (var found = DeletedSearch.Open(vol, CancellationToken.None, out string why))
            {
                if (found == null) { sb.AppendLine("Not searched: " + why + "."); return false; }
                var points = found.Points;
                if (points.Points.Count == 0)
                {
                    sb.AppendLine("None: " + points.Why + ".");
                    sb.AppendLine("(Windows makes them where \"System Protection\" is on for the drive - before updates and installations, and when asked to. One made now holds what is on the drive now; it cannot help with what is already deleted.)");
                    return true;
                }
                sb.AppendLine($"{points.Points.Count:N0} kept by Windows, the newest first:");
                foreach (var p in points.Points) sb.AppendLine($"  {DeletedFiles.Day(p.Made, true)}   {p.Root}   {p.Id}{(p.Folder == null || p.Folder.IsInvalid ? "   (could not be opened)" : "")}");
                sb.AppendLine();

                var d = found.Files;
                var sw = Stopwatch.StartNew();
                var named = found.Candidates(inPart: true, all: true);
                int take = Math.Min(named.Count, Math.Max(1, max)), byNumber = 0, byPlace = 0, asDeleted = 0, whole = 0;
                for (int n = 0; n < take; n++)
                {
                    int i = named[n];
                    if (Recovery.WhyNot(d, i) == null) whole++;
                    var c = Recovery.Kept(d, i, points);
                    if (c == null) continue;
                    if (c.SameFile) byNumber++; else byPlace++;
                    if (c.AsDeleted) asDeleted++;
                }
                sb.AppendLine($"Deleted files the drive's index still names: {named.Count:N0}. Of the {take:N0} deleted or changed last ({whole:N0} of which could still be whole on the drive itself):");
                sb.AppendLine($"  {byNumber + byPlace,7:N0} are in a restore point - {byNumber:N0} found by their number in the index (the very file), {byPlace:N0} by the place they had");
                sb.AppendLine($"  {asDeleted,7:N0} of them with the size and date they had when they were deleted; the others as they were when the point was made");

                var gone = found.Gone();
                int takeGone = Math.Min(gone.Count, Math.Max(1, max)), goneNumber = 0, gonePlace = 0;
                for (int n = 0; n < takeGone; n++)
                {
                    var o = Recovery.ExamineGone(d, gone[n], points);
                    if (o.Proof != Proof.RestorePoint) continue;
                    if (o.Copy.SameFile) goneNumber++; else gonePlace++;
                }
                var journal = d.Journal;
                sb.AppendLine(journal == null ? "Windows' record of changes could not be read: files whose record is gone cannot be named."
                    : $"Deleted files only Windows' record of changes still names (their record is another file's): {gone.Count:N0}, back to {DeletedFiles.Day(journal.Oldest, true)}. Of the {takeGone:N0} deleted last:");
                if (journal != null) sb.AppendLine($"  {goneNumber + gonePlace,7:N0} are in a restore point - {goneNumber:N0} found by their number, {gonePlace:N0} by the place they had");
                sb.AppendLine($"Looked for in {sw.ElapsedMilliseconds:N0} ms. Nothing was written, and no file's contents were read.");
                // (a few of each, to look at: where they were, and which point has them)
                foreach (int k in gone.Take(takeGone).Where(k => Recovery.ExamineGone(d, k, points).Proof == Proof.RestorePoint).Take(8))
                {
                    var o = Recovery.ExamineGone(d, k, points);
                    sb.AppendLine($"  e.g. {Format.Bytes(o.Bytes),10}  deleted {DeletedFiles.Day(journal.Time[k], true)}  {Recovery.PathOfGone(d, k, out _)}  - in the point of {DeletedFiles.Day(o.Copy.From.Made, true)}");
                }
            }
            return true;
        }
    }
}
