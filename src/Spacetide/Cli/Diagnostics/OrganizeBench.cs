using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Programs;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-organize: the "Move and sort files" dialog's plan worked out for files made for the purpose, with the
    /// checks the dialog makes (the places Windows and installed programs keep, which drive a file is on and goes to,
    /// names already taken) - what every change in the dialog costs.  Each plan is summed up as a number, so two builds
    /// can be seen to plan the same.
    /// </summary>
    static class OrganizeBench
    {
        public static bool Run(StringBuilder sb, string root, int files, int folders)
        {
            root = Path.GetFullPath(root);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) throw new InvalidOperationException("The folder must be empty or not exist: " + root);
            folders = Math.Max(1, Math.Min(folders, files));
            int each = files / folders;
            files = each * folders;
            var exts = new[] { ".JPG", ".mp4", ".pdf", ".mp3", ".zip", ".docx", ".txt", ".png" };
            var data = new byte[100];
            var made = DateTime.UtcNow;
            Parallel.For(0, folders, new ParallelOptions { MaxDegreeOfParallelism = 8 }, f =>
            {
                string dir = Path.Combine(root, "f" + f.ToString("D4"));
                Directory.CreateDirectory(dir);
                for (int i = 0; i < each; i++)
                {
                    string p = Path.Combine(dir, "file_" + i.ToString("D6") + exts[i % exts.Length]);
                    File.WriteAllBytes(p, data);
                    File.SetLastWriteTimeUtc(p, made.AddDays(-(i % 1500)));
                }
            });
            var sources = new List<Source>(files);
            foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                foreach (var fi in new DirectoryInfo(dir).EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                    sources.Add(new Source { Path = fi.FullName, Size = fi.Length, Modified = fi.LastWriteTimeUtc.ToFileTimeUtc(), Kind = FileTypes.OfName(fi.Name) });
            var sw = Stopwatch.StartNew();
            var apps = InstalledApps.Load().All.Where(a => !string.IsNullOrEmpty(a.DiskFolder)).Select(a => (a.DiskFolder, a.Name)).ToList();
            sb.AppendLine($"Planning moves of {files:N0} files in {folders:N0} {(folders == 1 ? "folder" : "folders")} under {root}, with the folders of {apps.Count:N0} installed apps kept out (read in {sw.ElapsedMilliseconds:N0} ms); the best of 5:");
            bool ok = true;
            var rules = new (string What, MoveRule Rule)[]
            {
                ("sorted by kind where they are", new MoveRule { Subfolders = "{kind}" }),
                ("to another folder, by year and month", new MoveRule { Destination = Path.Combine(root, "Sorted"), Subfolders = "{date:yyyy}\\{date:MM}" }),
                ("to another folder, keeping their folders", new MoveRule { Destination = Path.Combine(root, "Copy"), KeepStructure = true }),
                ("all into one folder (a number added to each name taken)", new MoveRule { Destination = Path.Combine(root, "f0000") }),
            };
            foreach (var (what, rule) in rules)
            {
                double best = double.MaxValue;
                Plan plan = null;
                for (int round = 0; round < 5; round++)
                {
                    // a world as the dialog makes one for each plan
                    var world = Organizer.World.Real(p => Safety.CannotOrganize(p, apps));
                    sw.Restart();
                    plan = Organizer.Move(sources, rule, ClashMode.AddNumber, world);
                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                }
                sb.AppendLine($"  {what,-58} {best,8:N1} ms  {best * 1000 / files,6:N2} us a file   {plan.Ready:N0} ready   plan {Sum(plan):X16}");
                ok &= plan.Ready > 0 && plan.Problem == null;
            }
            // once, as the dialog opens with files of a scan: their sizes and dates as they are now
            double inTurn = double.MaxValue, atOnce = double.MaxValue;
            long sizes = 0, sizesAtOnce = 0;
            for (int round = 0; round < 5; round++)
            {
                foreach (var s in sources) s.Size = 0;
                sw.Restart();
                foreach (var s in sources)
                {
                    var fi = new FileInfo(Organizer.Long(s.Path));
                    if (!fi.Exists) continue;
                    s.Size = fi.Length;
                    s.Modified = fi.LastWriteTimeUtc.ToFileTimeUtc();
                }
                inTurn = Math.Min(inTurn, sw.Elapsed.TotalMilliseconds);
                sizes = sources.Sum(s => s.Size);
                foreach (var s in sources) s.Size = 0;
                sw.Restart();
                Organizer.Refresh(sources);
                atOnce = Math.Min(atOnce, sw.Elapsed.TotalMilliseconds);
                sizesAtOnce = sources.Sum(s => s.Size);
            }
            sb.AppendLine($"  {"their sizes and dates read again, one file after the other",-58} {inTurn,8:N1} ms");
            sb.AppendLine($"  {"the same on all cores (as the dialog reads them)",-58} {atOnce,8:N1} ms   {(sizes == sizesAtOnce && sizes == 100L * files ? "the same sizes" : "NOT the same sizes")}");
            ok &= sizes == sizesAtOnce && sizes == 100L * files;
            try { Directory.Delete(root, true); } catch { }
            return ok;
        }

        /// <summary>The plan as one number: each file's status, where it goes and why not, in order.</summary>
        static ulong Sum(Plan plan)
        {
            ulong h = 14695981039346656037;
            void Add(string s)
            {
                foreach (char c in s ?? "") { h ^= c; h *= 1099511628211; }
                h ^= 0xFF; h *= 1099511628211;
            }
            foreach (var s in plan.Steps)
            {
                Add(s.From.Path);
                Add(s.To);
                Add(s.Status.ToString());
                Add(s.Note);
                Add(s.CrossDrive ? "x" : "");
                Add(s.Numbered ? "n" : "");
            }
            return h;
        }
    }
}
