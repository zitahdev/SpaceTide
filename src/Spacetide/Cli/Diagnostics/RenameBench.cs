using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-rename: the Rename page's engine on files made for the purpose - reading the folders, working out the
    /// new names, renaming, undoing (through the open folder, and the plain way a file system that needs it gets) -
    /// and the planning alone on lists of up to 500,000 made-up names.  (How files were renamed before the page, and
    /// what that took, is in docs/how-it-works.md.)
    /// </summary>
    static class RenameBench
    {
        public static bool Run(StringBuilder sb, string root, int files, int folders)
        {
            root = Path.GetFullPath(root);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) throw new InvalidOperationException("The folder must be empty or not exist: " + root);
            folders = Math.Max(1, Math.Min(folders, files));
            int each = files / folders;
            files = each * folders;
            sb.AppendLine($"Renaming {files:N0} files in {folders:N0} {(folders == 1 ? "folder" : "folders")} under {root} ({VolumeInfo.GetVolumeRoot(Path.GetPathRoot(root))})");
            var data = new byte[1000];
            Parallel.For(0, folders, new ParallelOptions { MaxDegreeOfParallelism = 8 }, f =>
            {
                string dir = Path.Combine(root, "f" + f.ToString("D4"));
                Directory.CreateDirectory(dir);
                for (int i = 0; i < each; i++) File.WriteAllBytes(Path.Combine(dir, "IMG_" + i.ToString("D6") + ".JPG"), data);
            });
            var progress = new OrganizeRun.Progress();
            var sw = new Stopwatch();
            double Lap()
            {
                double ms = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                return ms;
            }
            string Per(double ms) => $"{ms,9:N1} ms  {ms * 1000 / files,7:N2} us a file";
            bool ok = true;

            var rules = new[] { new Rule(RuleKind.Replace) { Text = "IMG_", With = "Trip " }, new Rule(RuleKind.Number), new Rule(RuleKind.Extension) };
            sw.Restart();
            var list = RenameList.Empty.With(RenameList.ReadWhole(root, true, null, CancellationToken.None), true, null);
            double nList = Lap();
            var plan = RenamePlan.Make(list, rules, ClashMode.AddNumber);
            double nPlan = Lap();
            int ready = plan.Ready;
            sw.Restart();
            string log = RenameRun.Apply(plan, "bench now", progress, CancellationToken.None);
            double nRun = Lap();
            int renamed = plan.State.Count(s => s == FileState.Renamed);
            sw.Restart();
            int back = OrganizeRun.Undo(log, progress, CancellationToken.None, out _);
            double nUndo = Lap();
            // the same once more the plain way (MoveFileEx by whole paths): what a file system that cannot rename through a folder gets
            RenameRun.PlainOnlyForTests = true;
            double pRun, pUndo;
            int plainRenamed, plainBack;
            try
            {
                var again = RenamePlan.Make(RenameList.Empty.With(RenameList.ReadWhole(root, true, null, CancellationToken.None), true, null), rules, ClashMode.AddNumber);
                sw.Restart();
                string plainLog = RenameRun.Apply(again, "bench plain", progress, CancellationToken.None);
                pRun = Lap();
                plainRenamed = again.State.Count(s => s == FileState.Renamed);
                sw.Restart();
                plainBack = OrganizeRun.Undo(plainLog, progress, CancellationToken.None, out _);
                pUndo = Lap();
            }
            finally { RenameRun.PlainOnlyForTests = false; }
            sb.AppendLine();
            sb.AppendLine($"  reading the folders        {Per(nList)}");
            sb.AppendLine($"  working out the new names  {Per(nPlan)}   {ready:N0} ready");
            sb.AppendLine($"  renaming                   {Per(nRun)}   {renamed:N0} renamed");
            sb.AppendLine($"  undoing                    {Per(nUndo)}   {back:N0} back");
            sb.AppendLine($"  from a folder chosen to its files renamed: {nList + nPlan + nRun:N0} ms");
            sb.AppendLine($"  the plain way: renaming    {Per(pRun)}   {plainRenamed:N0} renamed");
            sb.AppendLine($"  the plain way: undoing     {Per(pUndo)}   {plainBack:N0} back");
            ok &= ready == files && renamed == files && back == files && plainRenamed == files && plainBack == files;
            // the files are as they were made
            var names = Directory.GetFiles(Path.Combine(root, "f0000")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            ok &= names.Length == each && names[0] == "IMG_000000.JPG";
            try { Directory.Delete(root, true); } catch { }

            // ---- what the files say of themselves (photos with EXIF): read once, the first time a rule asks for it.
            // The photos were just written, so the disk's cache holds them: this is the reading's own cost, not the disk's.
            int photos = Math.Min(files, 20000);
            Directory.CreateDirectory(root);
            var jpeg = RestoreFixtures.WithExif(SampleFiles.Picture(System.Drawing.Imaging.ImageFormat.Jpeg, 170), "Canon", "Canon EOS 5D", "2019:04:03 10:20:30");
            Parallel.For(0, photos, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => File.WriteAllBytes(Path.Combine(root, "IMG_" + i.ToString("D6") + ".jpg"), jpeg));
            var shots = RenameList.Empty.With(RenameList.ReadTree(root, false, null, int.MaxValue, out _, CancellationToken.None), true, null);
            sw.Restart();
            shots.ReadTags();
            double tRead = Lap();
            var byTaken = new[] { new Rule(RuleKind.Name) { Text = "{taken:yyyy-MM-dd HH.mm.ss} {camera}" } };
            double tTaken = double.MaxValue, tChanged = double.MaxValue;
            RenamePlan pTaken = null;
            for (int round = 0; round < 5; round++)
            {
                sw.Restart();
                pTaken = RenamePlan.Make(shots, byTaken, ClashMode.AddNumber);
                tTaken = Math.Min(tTaken, Lap());
                RenamePlan.Make(shots, new[] { new Rule(RuleKind.Name) { Text = "{date:yyyy-MM-dd HH.mm.ss} {folder}" } }, ClashMode.AddNumber);
                tChanged = Math.Min(tChanged, Lap());
            }
            sb.AppendLine();
            sb.AppendLine($"What {photos:N0} photos say of themselves ({jpeg.Length:N0} bytes each, with EXIF; just written, so in the disk's cache):");
            sb.AppendLine($"  reading it, once              {tRead,9:N1} ms  {tRead * 1000 / photos,7:N2} us a file");
            sb.AppendLine($"  the new names from it         {tTaken,9:N1} ms   ({pTaken.Ready:N0} ready; the best of 5)");
            sb.AppendLine($"  the same from the file's date {tChanged,9:N1} ms   (nothing read)");
            ok &= pTaken.Ready == photos && pTaken.NewName.All(n => n != null && n.StartsWith("2019-04-03 10.20.30 Canon EOS 5D"));
            try { Directory.Delete(root, true); } catch { }

            // ---- the planning alone, on made-up lists: what a key pressed in a rule costs
            sb.AppendLine();
            sb.AppendLine("Working out the new names alone (made-up files, nothing on disk; the best of 5):");
            foreach (var (count, dirs) in new[] { (10000, 1), (100000, 1), (100000, 1000), (500000, 50) })
            {
                var reads = new List<FolderRead>();
                for (int f = 0; f < dirs; f++)
                {
                    var entries = new List<FolderEntry>(count / dirs);
                    for (int i = 0; i < count / dirs; i++)
                        entries.Add(new FolderEntry { Name = "IMG_" + (20240000 + i) + "_holiday photo.JPG", Size = 1000, Modified = DateTime.UtcNow.AddDays(-i % 900).ToFileTimeUtc(), Attributes = 0x20 });
                    reads.Add(new FolderRead { Path = @"C:\Photos\" + f.ToString("D4"), Entries = entries });
                }
                sw.Restart();
                var made = RenameList.Empty.With(reads, true, null);
                double tMake = Lap();
                sb.AppendLine($"  {count:N0} files in {dirs:N0} {(dirs == 1 ? "folder" : "folders")} (the list itself, sorted as File Explorer does: {tMake:N0} ms)");
                var sets = new (string What, Rule[] Rules)[]
                {
                    ("replace text", new[] { new Rule(RuleKind.Replace) { Text = "holiday", With = "Lisbon" } }),
                    ("replace, number, case, extension", new[] { new Rule(RuleKind.Replace) { Text = "IMG_", With = "" }, new Rule(RuleKind.Number), new Rule(RuleKind.Case) { Case = CaseMode.Title }, new Rule(RuleKind.Extension) }),
                    ("pattern, date, new name", new[] { new Rule(RuleKind.Replace) { Text = @"IMG_(\d{4})(\d{4})_", With = "$1-$2 ", Pattern = true }, new Rule(RuleKind.Date), new Rule(RuleKind.Name) { Text = "{folder} {name} {n}" } }),
                    ("every file the same name (a number added to each)", new[] { new Rule(RuleKind.Name) { Text = "photo" } }),
                };
                foreach (var (what, set) in sets)
                {
                    double best = double.MaxValue;
                    string phases = "";
                    RenamePlan p = null;
                    for (int round = 0; round < 5; round++)
                    {
                        sw.Restart();
                        p = RenamePlan.Make(made, set, ClashMode.AddNumber);
                        if (sw.Elapsed.TotalMilliseconds >= best) continue;
                        best = sw.Elapsed.TotalMilliseconds;
                        phases = RenamePlan.LastPhases;
                    }
                    sb.AppendLine($"    {what,-52} {best,8:N1} ms   {p.Ready:N0} ready   ({phases})");
                    ok &= p.Ready == count;
                }
            }
            // ---- File Explorer's order, from the order a disk lists names in (IMG_1, IMG_10, IMG_100, IMG_2 ...): what a
            // folder of camera files costs to list, and a click on the Name column; one thread against all cores
            sb.AppendLine();
            sb.AppendLine("Putting names in File Explorer's order (IMG_2 before IMG_10), from the order NTFS lists them in (the best of 3):");
            var logical = Spacetide.Core.Organize.Organizer.LogicalComparer.Instance;
            foreach (int count in new[] { 10_000, 100_000, 500_000 })
            {
                var disk = Enumerable.Range(1, count).Select(i => "IMG_" + i + ".JPG").OrderBy(n => n.ToUpperInvariant(), StringComparer.Ordinal).ToArray();
                Comparison<int> by = (a, b) =>
                {
                    int c = logical.Compare(disk[a], disk[b]);
                    return c != 0 ? c : a.CompareTo(b);
                };
                double one = double.MaxValue, all = double.MaxValue;
                int[] o1 = null, o2 = null;
                for (int round = 0; round < 3; round++)
                {
                    o1 = Enumerable.Range(0, count).ToArray();
                    sw.Restart();
                    Array.Sort(o1, by);
                    one = Math.Min(one, sw.Elapsed.TotalMilliseconds);
                    o2 = Enumerable.Range(0, count).ToArray();
                    sw.Restart();
                    Spacetide.Core.ParallelSort.Sort(o2, by);
                    all = Math.Min(all, sw.Elapsed.TotalMilliseconds);
                }
                bool same = o1.SequenceEqual(o2);
                ok &= same;
                sb.AppendLine($"  {count,9:N0} names   one thread {one,8:N1} ms   all cores {all,7:N1} ms   {(same ? "the same order" : "NOT THE SAME ORDER")}");
            }
            sb.AppendLine();
            sb.AppendLine(ok ? "RESULT: PASS - every file renamed and put back, through the folder and the plain way" : "RESULT: FAIL - not every file was renamed and put back");
            return ok;
        }
    }
}
