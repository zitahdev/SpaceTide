using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --recover-deleted X: (administrator) - the deleted files of a drive that can be given back WHOLE, found out
    /// the only way there is: each candidate is read from the drive in full and judged by what it holds (zeros: the
    /// drive erased it; a kind of file that can vouch for itself is asked).  The list says of every file how sure
    /// that is.  Without --to nothing is written anywhere.  With --to &lt;folder&gt; the files that pass are written
    /// there - a folder on ANOTHER drive, never the one they were deleted from - and each copy is read back.
    /// --in-part: the files that are no longer whole are gone through too - the ones that lost part of their space to
    /// another file among them - and what is left of each is said, and with --to written into a folder of its own.
    /// --put-back "&lt;path&gt;" (no administrator rights) moves one item of the Recycle Bin back to where it was.
    /// </summary>
    static class RecoverDeleted
    {
        public static bool Run(StringBuilder sb, string drive, string pattern, int max, string to, bool inPart)
        {
            string root = drive.TrimEnd('\\', ':') + ":\\";
            var vol = root.Length == 3 ? VolumeInfo.Query(root) : null;
            if (vol == null || !vol.IsReady) { sb.AppendLine($"There is no drive {drive} (give a drive letter such as D:)."); return false; }
            sb.AppendLine($"=== Deleted files that can be restored: {vol.Root} - {vol.FileSystem}, {vol.DeviceDescription}{(vol.Model.Length > 0 ? " (" + vol.Model + ")" : "")} ===");
            string warning = TrimStatus.Warning(vol, TrimStatus.WindowsSendsTrim());
            if (warning != null) sb.AppendLine("WARNING: " + warning);

            var bin = RecycleBinList.ForDrive(vol.Root);
            int inBin = bin.Items.Count(i => i.Present);
            sb.AppendLine($"Recycle Bin: {inBin:N0} of your items from this drive can be put back as they were ({Format.Bytes(bin.Items.Where(i => i.Present).Sum(i => i.Size))})" +
                          (inBin > 0 ? " - with --put-back \"<where it was>\", or in Explorer." : "."));
            foreach (var i in bin.Items.Where(i => i.Present).OrderByDescending(i => i.RecycledAt).Take(20))
                sb.AppendLine($"  {Format.Bytes(i.Size),10}  {DeletedFiles.Day(i.RecycledAt, true)}  {i.Original}{(i.IsFolder ? "  [folder]" : "")}");
            sb.AppendLine();

            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("NOT RUN: finding files that were deleted for good means reading the drive itself, which needs administrator rights. Nothing was guessed.");
                return true;
            }
            if (to != null)
            {
                to = Path.GetFullPath(to);
                if (string.Equals(VolumeInfo.GetVolumeRoot(to + "\\"), vol.Root, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"NOT RUN: {to} is on {vol.Root} itself. Restoring writes only to another drive - on the same one, every byte written could land on a file that is being looked for.");
                    return false;
                }
            }
            using (var found = DeletedSearch.Open(vol, CancellationToken.None, out string why))
            {
                if (found == null) { sb.AppendLine("Not searched: " + why + "."); return false; }
                var d = found.Files;
                // what can be tried at all: a plain file whose record holds its contents or names clusters that are free
                // (the ones a person looks for first, deleted or changed most recently, come first)
                // (with restore points to look in, every deleted file the drive still names counts: one may hold what the drive does not)
                bool points = found.Points.Points.Count > 0;
                var all = found.Candidates(inPart, points);
                int whole = found.Candidates().Count;
                Regex match = string.IsNullOrEmpty(pattern) ? null
                    : new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                int plain = whole;
                var candidates = match == null ? all : all.Where(i => match.IsMatch(d.NameOf(i)) || match.IsMatch(Path.GetFileName(d.PathOf(i, out _)))).ToList();
                int files = d.Count - (int)d.CountBy[(int)Verdict.Folder];
                sb.AppendLine($"Searched in {found.Ms:N0} ms ({found.How}): {files:N0} deleted files are still named. {plain:N0} of them could be whole - their contents are inside their record, " +
                              $"or every cluster they had is free - and {files - plain:N0} could not (their space is another file's now, or their record no longer says where they were)." +
                              (inPart ? $" Of those, {found.Candidates(true).Count - whole:N0} lost only part of their space: they are read around it." : ""));
                sb.AppendLine(points ? $"Restore points: Windows keeps {found.Points.Points.Count:N0} of this drive, the newest from {DeletedFiles.Day(found.Points.Points[0].Made, true)}. A file the drive itself no longer holds whole is looked for in them."
                                     : "Restore points: none (" + found.Points.Why + ").");
                int take = Math.Min(candidates.Count, Math.Max(1, max));
                sb.AppendLine($"{candidates.Count:N0}{(match != null ? " match \"" + pattern + "\"" : " in all")}; the {take:N0} deleted or changed last are read in full{(to != null ? " and written to " + to : "")} (--max {max}).");
                sb.AppendLine();

                var sw = Stopwatch.StartNew();
                var outcomes = new List<(int File, Recovery.Outcome Outcome)>();
                long read = 0;
                for (int k = 0; k < take; k++)
                {
                    int i = candidates[k];
                    var o = to != null ? Recovery.Restore(d, i, found.ClusterSize, found.Read, to, inPart, found.InUse, found.Points) : Recovery.Examine(d, i, found.ClusterSize, found.Read, found.InUse, found.Points);
                    outcomes.Add((i, o));
                    read += o.Bytes;
                }
                sb.AppendLine($"Read {Format.Bytes(read)} in {sw.ElapsedMilliseconds:N0} ms ({read / 1048576.0 / Math.Max(1, sw.ElapsedMilliseconds) * 1000:N0} MB/s):");
                foreach (Proof p in Enum.GetValues(typeof(Proof)))
                {
                    var of = outcomes.Where(x => x.Outcome.Proof == p).ToList();
                    sb.AppendLine($"  {of.Count,7:N0} files {Format.Bytes(of.Sum(x => d.Size[x.File])),10}  {Recovery.Says(p)}");
                }
                sb.AppendLine();
                Section(sb, d, outcomes, "COMPLETE - these can be restored whole", o => o.Whole && o.Proof != Proof.RestorePoint, to != null);
                Section(sb, d, outcomes, "IN A RESTORE POINT - the drive itself no longer holds them whole, Windows kept them", o => o.Proof == Proof.RestorePoint, to != null);
                Section(sb, d, outcomes, "DATA THAT CANNOT BE CHECKED - there is data in every part of them, but their kind of file has no check of its own", o => o.Proof == Proof.NoCheck, to != null);
                Section(sb, d, outcomes, "IN PART - no longer whole, but part of each is left" + (inPart ? "" : " (--in-part saves it)"), o => o.Proof == Proof.Partly, to != null && inPart);
                Section(sb, d, outcomes, "GONE - erased by the drive, or something else is where they were", o => !o.Usable && o.Proof != Proof.Partly, false);
                if (to != null)
                {
                    var written = outcomes.Where(x => x.Outcome.Path != null && x.Outcome.Proof != Proof.Partly).ToList();
                    var partly = outcomes.Where(x => x.Outcome.Path != null && x.Outcome.Proof == Proof.Partly).ToList();
                    sb.AppendLine($"RESTORED: {written.Count:N0} files ({Format.Bytes(written.Sum(x => x.Outcome.Bytes))}) written below {to}, each read back and found the same as what was read from {vol.Root}. Nothing on {vol.Root} was changed.");
                    if (partly.Count > 0)
                        sb.AppendLine($"IN PART: what is left of {partly.Count:N0} more files is in {Path.Combine(to, Recovery.NotCompleteFolder)}, apart from the complete ones; \"{Recovery.NoteName}\" there says what is missing of each.");
                }
                else sb.AppendLine("Nothing was written. To restore the complete ones: the same command with --to <a folder on another drive>.");
            }
            return true;
        }

        static void Section(StringBuilder sb, DeletedFiles d, List<(int File, Recovery.Outcome Outcome)> all, string title, Func<Recovery.Outcome, bool> which, bool showTarget)
        {
            var of = all.Where(x => which(x.Outcome)).ToList();
            sb.AppendLine($"-- {title}: {of.Count:N0} files, {Format.Bytes(of.Sum(x => d.Size[x.File]))} --");
            foreach (var x in of.Take(200))
            {
                sb.AppendLine($"  {Recovery.Says(x.Outcome.Proof),-36} {d.Describe(x.File)}");
                sb.AppendLine($"  {"",36} {(x.Outcome.Proof == Proof.Partly ? Recovery.InPart(x.Outcome) : x.Outcome.What)}{(showTarget && x.Outcome.Path != null ? "  ->  " + x.Outcome.Path : "")}");
            }
            if (of.Count > 200) sb.AppendLine($"  ... and {of.Count - 200:N0} more");
            sb.AppendLine();
        }

        /// <summary>--put-back "C:\where\it\was.txt": the item of the Recycle Bin that came from there (the one
        /// recycled last, if several did) is moved back.  No administrator rights needed for one's own bin.</summary>
        public static bool PutBack(StringBuilder sb, string original)
        {
            string full = Path.GetFullPath(original);
            var bin = RecycleBinList.ForDrive(VolumeInfo.GetVolumeRoot(full));
            var items = bin.Items.Where(i => string.Equals(i.Original, full, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => i.RecycledAt).ToList();
            if (items.Count == 0) { sb.AppendLine($"Nothing in your Recycle Bin came from {full}."); return false; }
            bool ok = RecycleBinList.PutBack(items[0], out string why);
            sb.AppendLine(ok ? $"Put back: {full} ({Format.Bytes(items[0].Size)}, recycled {DeletedFiles.Day(items[0].RecycledAt, true)}){(why != null ? " - " + why : "")}"
                             : $"Not put back: {why}.");
            return ok;
        }
    }
}
