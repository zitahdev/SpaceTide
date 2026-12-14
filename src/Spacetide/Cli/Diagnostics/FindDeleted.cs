using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --find-deleted X: (or "all") - what could be said, truthfully, about getting deleted files back on a drive.
    /// A trial for a possible Recover page, not that page: it looks, counts and times, and writes nothing to the
    /// drive it looks at (no file's contents are written anywhere either - a sample of clusters is read, looked at
    /// and dropped).  Each way a file can come back is looked at on its own, because they differ in what they can
    /// promise:
    /// <list type="bullet">
    /// <item>the Recycle Bin: the item itself is still there (no administrator rights needed);</item>
    /// <item>Windows' record of changes: what was deleted when (NTFS, no administrator rights needed);</item>
    /// <item>the drive's own records of deleted files - NTFS index records, FAT and exFAT folder entries - and
    /// whether the clusters they name are still free (administrator);</item>
    /// <item>a sample of those clusters: is anything in them, and is it the file (administrator);</item>
    /// <item>earlier versions Windows keeps (shadow copies; administrator).</item>
    /// </list>
    /// Whatever a step cannot do without administrator rights it says, and stops there rather than guess.
    /// </summary>
    static class FindDeleted
    {
        const int Examples = 20;

        public static bool Run(StringBuilder sb, string drive, int sample)
        {
            var volumes = new List<VolumeInfo>();
            if (string.Equals(drive, "all", StringComparison.OrdinalIgnoreCase))
                volumes.AddRange(VolumeInfo.GetAll().Where(v => v.IsLocal && v.Letter != '\0'));
            else
            {
                string root = drive.TrimEnd('\\', ':') + ":\\";
                var vol = root.Length == 3 ? VolumeInfo.Query(root) : null;
                if (vol == null || !vol.IsReady) { sb.AppendLine($"There is no drive {drive} (give a drive letter such as C:, or \"all\")."); return false; }
                volumes.Add(vol);
            }
            bool ok = true;
            foreach (var vol in volumes)
            {
                try { One(sb, vol, sample); }
                catch (Exception ex)
                {
                    // one drive's failure is reported and the next drive still looked at
                    sb.AppendLine("ERROR on " + vol.Root + ": " + ex.Message);
                    ok = false;
                }
                sb.AppendLine();
            }
            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("This window has no administrator rights: the Recycle Bin and Windows' record of changes were looked at, the");
                sb.AppendLine("drives' own records of deleted files were NOT. For those, start it from an administrator window:");
                sb.AppendLine($"  \"{System.Reflection.Assembly.GetExecutingAssembly().Location}\" --find-deleted {drive} --out <file>");
            }
            return ok;
        }

        static void One(StringBuilder sb, VolumeInfo vol, int sample)
        {
            sb.AppendLine($"=== Deleted files on {vol.Root} - {vol.FileSystem}, {vol.DeviceDescription}{(vol.Model.Length > 0 ? " (" + vol.Model + ")" : "")}, " +
                          $"{Format.Bytes(vol.TotalBytes)}, {Format.Bytes(vol.FreeBytes)} free, clusters of {Format.Bytes(vol.ClusterSize)} ===");
            bool? windows = TrimStatus.WindowsSendsTrim(string.Equals(vol.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase));
            sb.AppendLine($"Spinning disk: {YesNo(vol.SeekPenalty)}. The drive erases clusters reported as freed (TRIM): {YesNo(vol.Trim)}. " +
                          $"Windows reports them: {YesNo(windows)}.");
            string warning = TrimStatus.Warning(vol, windows);
            if (warning != null) sb.AppendLine("WARNING: " + warning);
            else if (TrimStatus.ErasesDeleted(vol, windows) == false) sb.AppendLine("Deleted files' contents stay on this drive until the space is used again.");
            else sb.AppendLine("Whether this drive erases deleted files' contents could not be found out.");
            sb.AppendLine();

            RecycleBin(sb, vol);
            DeleteJournal journal = vol.IsNtfs ? Journal(sb, vol) : null;

            if (vol.IsNtfs) Ntfs(sb, vol, journal, sample);
            else if (FatScanner.Supports(vol)) Fat(sb, vol, sample);
            else
            {
                sb.AppendLine($"-- The drive's own records of deleted files: none that can be read on {vol.FileSystem} --");
                sb.AppendLine("Only NTFS, FAT and exFAT keep a deleted file's record in a place that can be found again. Nothing was looked for.");
                sb.AppendLine();
            }
            ShadowCopies(sb, vol);
        }

        static string YesNo(bool? b) => b == true ? "yes" : b == false ? "no" : "not known";

        // ------------------------------------------------------------------ the Recycle Bin

        static void RecycleBin(StringBuilder sb, VolumeInfo vol)
        {
            sb.AppendLine("-- Recycle Bin: your items from this drive (each can be put back as it was) --");
            var bin = RecycleBinList.ForDrive(vol.Root);
            if (bin.Folder == null)
            {
                sb.AppendLine(vol.Kind == DriveKind.Removable
                    ? "No Recycle Bin here: Windows keeps none on removable drives - what is deleted on them is deleted at once."
                    : "No Recycle Bin folder of yours on this drive: nothing of yours was ever recycled here.");
                sb.AppendLine();
                return;
            }
            var items = bin.Items;
            int missing = items.Count(i => !i.Present);
            sb.AppendLine($"{items.Count:N0} items, {Format.Bytes(items.Sum(i => i.Size))} in all, read in {bin.Ms:N0} ms from {bin.Folder}");
            sb.AppendLine($"  {items.Count - missing:N0} with their contents there ({Format.Bytes(items.Where(i => i.Present).Sum(i => i.Size))}); " +
                          $"{missing:N0} whose contents are gone (only the note is left); {bin.Unreadable:N0} notes that could not be read.");
            if (items.Count > 0)
                sb.AppendLine($"  recycled between {DeletedFiles.Day(items.Min(i => i.RecycledAt), true)} and {DeletedFiles.Day(items.Max(i => i.RecycledAt), true)}");
            foreach (var i in items.OrderByDescending(i => i.RecycledAt).Take(Examples))
                sb.AppendLine($"  {Format.Bytes(i.Size),10}  {DeletedFiles.Day(i.RecycledAt, true)}  {i.Original}{(i.IsFolder ? "  [folder]" : "")}{(i.Present ? "" : "  [CONTENTS GONE]")}");
            sb.AppendLine();
        }

        // ------------------------------------------------------------------ when things were deleted

        static DeleteJournal Journal(StringBuilder sb, VolumeInfo vol)
        {
            sb.AppendLine("-- When things were deleted: Windows' record of changes (no administrator rights needed) --");
            var j = DeleteJournal.Read(vol.Root, out string why);
            if (j == null) { sb.AppendLine("Not read: " + why + "."); sb.AppendLine(); return null; }
            long now = DateTime.UtcNow.ToFileTimeUtc();
            double hours = j.Oldest > 0 ? (now - j.Oldest) / 36e9 : 0;
            string reach = hours < 2 ? $"{hours * 60:0} minutes" : hours < 48 ? $"{hours:0.0} hours" : $"{hours / 24:0.0} days";
            sb.AppendLine($"It reaches back to {DeletedFiles.Day(j.Oldest, true)} ({reach}; it is kept to {Format.Bytes((long)j.MaximumSize)}) and names " +
                          $"{j.Count - j.Folders:N0} files and {j.Folders:N0} folders deleted since then. Read in {j.Ms:N0} ms.");
            sb.AppendLine("  A file moved to the Recycle Bin is not among them until the bin is emptied. Without administrator rights the");
            sb.AppendLine("  record gives the file's number, its folder and the time, not its name.");
            sb.AppendLine();
            return j;
        }

        // ------------------------------------------------------------------ NTFS

        static void Ntfs(StringBuilder sb, VolumeInfo vol, DeleteJournal journal, int sample)
        {
            sb.AppendLine("-- Deleted files' records in the index (NTFS; administrator) --");
            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("NOT RUN: reading the index needs administrator rights. Nothing was guessed.");
                sb.AppendLine();
                return;
            }
            var total = Stopwatch.StartNew();
            using var scan = NtfsMftScanner.FindDeleted(vol, CancellationToken.None, sample);
            var d = scan.Files;
            long indexBytes = (long)scan.Records * scan.RecordSize;
            sb.AppendLine($"{scan.Records:N0} records ({Format.Bytes(indexBytes)}) in {total.ElapsedMilliseconds:N0} ms: opening the drive {scan.PrepareMs:N0} ms; reading every record {scan.ReadMs:N0} ms " +
                          $"({scan.BytesRead / 1048576.0 / Math.Max(1, scan.ReadMs) * 1000:N0} MB/s, {scan.Readers} readers, {(scan.Direct ? "straight from the disk" : "through the volume")}); " +
                          $"putting files in pieces together {scan.JoinMs:N0} ms; asking which clusters are in use {scan.ClassifyMs:N0} ms" +
                          (scan.Sample != null ? $"; reading the sample {scan.Sample.Ms:N0} ms" : "") + ".");
            foreach (string note in scan.Notes) sb.AppendLine("  " + note);
            int folders = (int)d.CountBy[(int)Verdict.Folder];
            sb.AppendLine($"  {scan.InUse:N0} records in use; {d.Count - folders:N0} deleted files and {folders:N0} deleted folders still named; {scan.NeverUsed:N0} never used; " +
                          $"{scan.Extensions:N0} further parts of deleted files; {scan.Nameless:N0} deleted without a name left; {scan.Damaged:N0} damaged; " +
                          $"{scan.NoSignature:N0} blank; {scan.Disagree:N0} left alone (record and map of records disagree); {scan.ReadErrors} read errors.");
            sb.AppendLine($"  Files in many pieces: {scan.FromExtensions:N0} put together from further records, {scan.ListIncomplete:N0} whose further records are gone. " +
                          $"{scan.NoRuns:N0} records say the file had contents but no longer where. {scan.BinNames:N0} items of an emptied Recycle Bin got their old name and place back.");
            Classes(sb, d);
            Paths(sb, d);
            if (journal != null) Joined(sb, journal, d);
            SampleLines(sb, scan.Sample, sample);
            ExampleRows(sb, d);
        }

        static readonly (Verdict Class, string Says)[] Order =
        {
            (Verdict.InRecord, "contents inside the record itself: there for certain"),
            (Verdict.AllFree, "all clusters free now: may be there"),
            (Verdict.Superseded, "free now, but a later deleted file had the space after it: not its contents"),
            (Verdict.PartlyReused, "some clusters are another file's now: partly gone"),
            (Verdict.AllReused, "all clusters are another file's now: gone"),
            (Verdict.NotRecorded, "the record no longer says where the contents were"),
            (Verdict.Empty, "had no contents"),
        };

        static void Classes(StringBuilder sb, DeletedFiles d)
        {
            sb.AppendLine("  What the records say became of the contents:");
            long files = 0, bytes = 0;
            foreach (var c in Order) { files += d.CountBy[(int)c.Class]; bytes += d.BytesBy[(int)c.Class]; }
            foreach (var c in Order)
            {
                long n = d.CountBy[(int)c.Class], b = d.BytesBy[(int)c.Class];
                sb.AppendLine($"    {n,10:N0} files {Format.Bytes(b),10}  {Share(n, files),4} of files, {Share(b, bytes),4} of bytes  {c.Says}");
            }
            int flagged = 0, compressed = 0, encrypted = 0;
            for (int i = 0; i < d.Count; i++)
            {
                if (d.Has(i, DeletedFiles.OnePieceAssumed)) flagged++;
                if (d.Has(i, DeletedFiles.Compressed)) compressed++;
                if (d.Has(i, DeletedFiles.Encrypted)) encrypted++;
            }
            if (compressed + encrypted > 0) sb.AppendLine($"    of all of them, {compressed:N0} were compressed by NTFS and {encrypted:N0} encrypted (EFS): harder, or impossible, to put together again.");
            if (flagged > 0) sb.AppendLine($"    {flagged:N0} of them are larger than one cluster with only the first cluster known: right only if the file was in one piece.");
        }

        static string Share(long part, long whole) => whole <= 0 ? "-" : (part * 100.0 / whole).ToString("0") + "%";

        static void Paths(StringBuilder sb, DeletedFiles d)
        {
            var kinds = new int[3];
            for (int i = 0; i < d.Count; i++)
            {
                if (d.Class[i] == Verdict.Folder) continue;
                d.PathOf(i, out int kind);
                kinds[kind]++;
            }
            sb.AppendLine($"  Where they were: {kinds[DeletedFiles.PathKnown]:N0} in a folder that is still there (full path known); " +
                          $"{kinds[DeletedFiles.PathThroughDeleted]:N0} in a folder that is deleted too but still named; {kinds[DeletedFiles.PathLost]:N0} with only the name left.");
        }

        static void Joined(StringBuilder sb, DeleteJournal journal, DeletedFiles d)
        {
            var j = journal.Join(d, DateTime.UtcNow.ToFileTimeUtc());
            sb.AppendLine("  Of the files Windows' record of changes says were deleted, how many still have their record (name, place, clusters):");
            for (int a = 0; a < 4; a++)
            {
                int there = j.RecordThere[a];
                int intact = j.ByVerdict[a, (int)Verdict.InRecord] + j.ByVerdict[a, (int)Verdict.AllFree];
                sb.AppendLine($"    deleted in {DeleteJournal.Joined.Ages[a],-13}: {j.Deleted[a],9:N0} files, {there,9:N0} records still there ({Share(there, j.Deleted[a])}); of those " +
                              $"{intact:N0} in the record or all free, {j.ByVerdict[a, (int)Verdict.PartlyReused] + j.ByVerdict[a, (int)Verdict.AllReused] + j.ByVerdict[a, (int)Verdict.Superseded]:N0} reused, " +
                              $"{j.ByVerdict[a, (int)Verdict.Empty]:N0} empty, {j.ByVerdict[a, (int)Verdict.NotRecorded]:N0} not recorded");
            }
            sb.AppendLine($"    (the record's use count was one above the deleted file's in {j.CountedUp:N0} cases, the same in {j.SameCount:N0})");
        }

        static void SampleLines(StringBuilder sb, DeletedFiles.SampleResult s, int asked)
        {
            if (s == null || s.Files == 0)
            {
                sb.AppendLine(asked > 0 ? "  Sample: there was no \"all clusters free\" file to read." : "  Sample: not asked for.");
                return;
            }
            sb.AppendLine($"  Sample: the first and last cluster of {s.Files:N0} \"all clusters free\" files ({Format.Bytes(s.Bytes)}), read in {s.Ms:N0} ms:");
            sb.AppendLine($"    {s.Zeros,5:N0} ({Share(s.Zeros, s.Files)}) only zeros - erased (or a file of zeros)");
            sb.AppendLine($"    {s.FirstZero,5:N0} ({Share(s.FirstZero, s.Files)}) zeros at the start, data at the end - partly erased");
            sb.AppendLine($"    {s.Matches,5:N0} ({Share(s.Matches, s.Files)}) start the way a file of their type does - very likely still the file");
            sb.AppendLine($"    {s.Differs,5:N0} ({Share(s.Differs, s.Files)}) start as something else - written over by a file that is gone too");
            sb.AppendLine($"    {s.OtherData,5:N0} ({Share(s.OtherData, s.Files)}) hold data of a type that has no known beginning - cannot be told");
            if (s.Unreadable > 0) sb.AppendLine($"    {s.Unreadable,5:N0} could not be read");
            foreach (string line in s.Lines.Take(Examples)) sb.AppendLine("      " + line);
        }

        static void ExampleRows(StringBuilder sb, DeletedFiles d)
        {
            var by = new List<int>[8];
            for (int v = 0; v < 8; v++) by[v] = new List<int>();
            for (int i = 0; i < d.Count; i++) by[(int)d.Class[i]].Add(i);
            foreach (var c in Order.Concat(new[] { (Class: Verdict.Folder, Says: "deleted folders still named") }))
            {
                var list = by[(int)c.Class];
                if (list.Count == 0) continue;
                // the ones a person would look for first: deleted or changed most recently
                list.Sort((x, y) => Math.Max(d.DeletedAt[y], d.Modified[y]).CompareTo(Math.Max(d.DeletedAt[x], d.Modified[x])));
                sb.AppendLine($"  -- {c.Says} ({list.Count:N0}; the {Math.Min(Examples, list.Count)} changed last) --");
                foreach (int i in list.Take(Examples)) sb.AppendLine("    " + d.Describe(i));
            }
            sb.AppendLine();
        }

        // ------------------------------------------------------------------ FAT and exFAT

        static void Fat(StringBuilder sb, VolumeInfo vol, int sample)
        {
            sb.AppendLine($"-- Deleted folder entries ({vol.FileSystem}; administrator) --");
            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("NOT RUN: reading the drive directly needs administrator rights. Nothing was guessed.");
                sb.AppendLine();
                return;
            }
            var total = Stopwatch.StartNew();
            FatDeleted f;
            string why;
            using (var reader = new RawVolume(vol.Letter))
            {
                f = FatDeleted.Read(reader.Read, vol.Root, CancellationToken.None, sample, out why);
                if (f != null) sb.AppendLine($"Read as {f.Type} in {total.ElapsedMilliseconds:N0} ms: the allocation table and {f.LiveFolders:N0} folders {f.ReadMs:N0} ms " +
                                             $"({Format.Bytes(reader.BytesRead)} in {reader.Reads:N0} reads), sorting by what became of the clusters {f.ClassifyMs:N0} ms" +
                                             (f.Sample != null ? $", reading the sample {f.Sample.Ms:N0} ms" : "") + ".");
            }
            if (f == null) { sb.AppendLine("Not read: " + why + "."); sb.AppendLine(); return; }
            var d = f.Files;
            int folders = (int)d.CountBy[(int)Verdict.Folder];
            sb.AppendLine($"  {d.Count - folders:N0} deleted files and {folders:N0} deleted folders still named; {f.DeletedFolders:N0} deleted folders whose own entries could still be read, " +
                          $"{f.DeletedFoldersGone:N0} whose clusters are another file's now; {f.Damaged:N0} deleted entry sets that no longer add up.");
            if (f.Type == FatVolume.Kind.ExFat)
                sb.AppendLine($"  Files in several pieces: the chain was still in the table for {f.ChainKept:N0}, gone for {f.ChainGone:N0}.");
            if (f.Type == FatVolume.Kind.Fat32)
                sb.AppendLine($"  First clusters whose upper half is zero: {f.DeletedUpperZero:N0} of {f.DeletedWithData:N0} deleted files, {f.LiveUpperZero:N0} of {f.LiveWithData:N0} files that are there " +
                              "(a much larger share among the deleted means Windows wipes that half on deleting, as published descriptions say it does: " +
                              "on a volume of more than 65,536 clusters the first cluster is then not known either, and the lines below are right only for files that lay in the first 65,536).");
            Classes(sb, d);
            Paths(sb, d);
            SampleLines(sb, f.Sample, sample);
            ExampleRows(sb, d);
        }

        // ------------------------------------------------------------------ earlier versions

        /// <summary>Shadow copies are whole earlier states of the drive (restore points, File History's and backup
        /// programs' snapshots): a file deleted since one was made is in it complete, also on an SSD.  Windows lists
        /// them only to administrators; its own tool is asked, and the lines that name a copy are counted.</summary>
        static void ShadowCopies(StringBuilder sb, VolumeInfo vol)
        {
            sb.AppendLine("-- Earlier versions of this drive kept by Windows (shadow copies; administrator) --");
            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("NOT RUN: Windows lists them only to administrators.");
                return;
            }
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "vssadmin.exe"), "list shadows /for=" + vol.Letter + ":")
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    string text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(30000)) { sb.AppendLine("Windows' tool did not answer within 30 s."); return; }
                    int copies = text.Split('\n').Count(l => l.IndexOf("HarddiskVolumeShadowCopy", StringComparison.OrdinalIgnoreCase) >= 0);
                    sb.AppendLine(copies == 0 ? "None: Windows keeps no earlier version of this drive."
                                              : $"{copies:N0} earlier versions of this drive are kept. A file deleted since the newest was made is in it complete.");
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is IOException || ex is InvalidOperationException)
            {
                sb.AppendLine("Could not ask Windows' tool: " + ex.Message);
            }
        }
    }
}
