using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Cleanup;
using Spacetide.Core.Copy;
using Spacetide.Core.Scanning;
using Spacetide.UI;

namespace Spacetide.Cli
{
    static partial class Fixtures
    {
        static void IgnoreFixture(StringBuilder sb, string dir)
        {
            var before = IgnoredPaths.Current;
            try
            {
                string root = Path.Combine(dir, "scan"), hidden = Path.Combine(root, "data");
                string sibling = hidden + "-old", keep = Path.Combine(sibling, "one.txt");
                string skip = Path.Combine(root, "one.txt"), deep = Path.Combine(hidden, "part", "two.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(deep));
                Directory.CreateDirectory(sibling);
                foreach (string path in new[] { skip, deep, keep }) File.WriteAllBytes(path, new byte[71]);
                var rules = new IgnoredPaths(new[] { hidden + "\\", hidden.ToUpperInvariant(), skip.Replace('\\', '/'),
                    @"\\server\share\A;B=x", @"..\relative", @"C:\*.txt", "", @"X:\", "C:relative", @"C:\bad|path" });
                Check(sb, rules.Paths.Length == 4 && rules.Hides(deep) && rules.Hides(skip) && !rules.Hides(keep) &&
                    rules.Hides(@"\\?\UNC\server\share\a;b=x\sub") && rules.Hides(@"X:\files") && rules.Below(root) &&
                    !rules.Hides(root) && !rules.Below(sibling), "ignore list normalizes exact paths and UNC names, with folder boundaries and no patterns");
                var preferences = new Settings { Exclusions = rules };
                var ini = Path.Combine(dir, "settings.ini");
                File.WriteAllLines(ini, preferences.Entries().Select(kv => kv.Key + "=" + kv.Value));
                IgnoredPaths.Current = Settings.Read(ini).Exclusions;
                Check(sb, IgnoredPaths.Current.Paths.SequenceEqual(rules.Paths), "ignore list round trips through settings, including semicolons and equals signs");

                var options = new ScanOptions { Path = root, Method = ScanMethod.Enumerate };
                var live = new LiveScan(root);
                var tree = ScanEngine.Scan(options, new ScanProgress { Live = live }, CancellationToken.None);
                bool Filtered(FileTree t) => t.Files[t.Root] == 1 && t.Size[t.Root] == 71 && t.FindByPath(keep) >= 0 &&
                    t.FindByPath(hidden) < 0 && t.FindByPath(skip) < 0;
                var partial = live.Snapshot(tree.Metric, tree.RecentDays, null, CancellationToken.None);
                Check(sb, Filtered(tree) && Filtered(partial) && partial.LiveSession == live && tree.FullIndex.Files[tree.Root] == 3,
                    "live and completed scans omit ignored files, folders, counts and bytes");
                var hits = NameSearch.Find(tree, new NameSearch.Query("*.txt"), NameSearch.Kind.Files, 10, out int count);
                var largest = LargestFiles.Top(tree, tree.Root, 10, false, false, out long seen);
                Check(sb, count == 1 && seen == 1 && hits.Single() == tree.FindByPath(keep) && hits.SequenceEqual(largest),
                    "search and largest files use the same exclusions and keep a same-named sibling");
                var cached = Path.Combine(dir, "scan.cache");
                ScanCache.SaveFile(tree.FullIndex, cached, false);
                var loaded = ScanCache.Load(cached, tree.RecentDays);
                Check(sb, Filtered(loaded) && IgnoredPaths.Empty.Apply(loaded).Files[loaded.Root] == 3,
                    "opening a saved scan applies today's rules and removing them restores all files");
                loaded.Remove(loaded.FindByPath(keep));
                Check(sb, IgnoredPaths.Empty.Apply(loaded).FindByPath(keep) < 0 && loaded.FullIndex.Files[loaded.Root] == 2,
                    "a file really removed while filtering stays removed after clearing the list");
                var set = FileTree.Combine(new[] { (tree.FullIndex, tree.FullIndex.FindByPath(hidden), hidden),
                    (tree.FullIndex, tree.FullIndex.FindByPath(sibling), sibling) }, hidden + "|" + sibling, tree.Metric, tree.RecentDays);
                Check(sb, Filtered(rules.Apply(set)) && new IgnoredPaths(new[] { dir }).Apply(set).Files[set.Root] == 0,
                    "a scan set respects both an ignored part and a parent above the scanned locations");
                var plan = CopyPlan.Make(new[] { root }, Path.Combine(dir, "to"), CopyClash.Skip, 2, CancellationToken.None);
                Check(sb, plan.Files == 1 && plan.Bytes == 71 && Safety.WhyKept(root, true) == IgnoredPaths.ContainsIgnored &&
                    Safety.CannotRenameFolder(root) != null && Safety.CannotOrganize(skip) != null,
                    "copy skips ignored descendants and whole-folder changes cannot take ignored paths with them");
                var copied = CopyRun.Run(plan, new CopyOptions(), CancellationToken.None);
                Check(sb, copied.Files == 1 && copied.Failed == 0 && File.Exists(Path.Combine(dir, "to", "scan", "data-old", "one.txt")) &&
                    !Directory.Exists(Path.Combine(dir, "to", "scan", "data")) && !File.Exists(Path.Combine(dir, "to", "scan", "one.txt")),
                    "an ignored source does not create a destination or count as a failed copy");
                string dest = Path.Combine(dir, "to"), reserved = Path.Combine(dest, "one (2).txt");
                File.WriteAllText(Path.Combine(dest, "one.txt"), "keep");
                IgnoredPaths.Current = new IgnoredPaths(rules.Paths.Concat(new[] { reserved }));
                plan = CopyPlan.Make(new[] { keep }, dest, CopyClash.KeepBoth, 2, CancellationToken.None);
                copied = CopyRun.Run(plan, new CopyOptions(), CancellationToken.None);
                Check(sb, copied.Files == 1 && !File.Exists(reserved) && File.Exists(Path.Combine(dest, "one (3).txt")),
                    "Keep both skips ignored names when numbering copies");
                var measure = CleanupRunner.Measure(root, null, TimeSpan.Zero);
                var clean = CleanupRunner.Clean(root, null, TimeSpan.Zero);
                Check(sb, measure.Files == 1 && clean.Files == 1 && clean.Bytes == measure.Bytes && !File.Exists(keep) &&
                    File.Exists(skip) && File.Exists(deep), "cleanup measures and deletes only eligible files outside the ignore list");
            }
            finally { IgnoredPaths.Current = before; }
        }
    }
}
