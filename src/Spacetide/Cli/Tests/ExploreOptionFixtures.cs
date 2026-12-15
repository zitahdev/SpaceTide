using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.UI;

namespace Spacetide.Cli
{
    /// <summary>
    /// Explore's options, checked without a window: the filters hide what they say and nothing else, the view they
    /// make has the scan's entries under the same numbers and adds up like a scan, wildcards match as in File
    /// Explorer, and the treemap's light, the bar colours, the filters and the scan priority are kept in settings.ini
    /// (and nothing is written while they are as they come).
    /// </summary>
    static class ExploreOptionFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- Explore's filters, bar colours and treemap light --");

            // ---- wildcards
            bool Glob(string pattern, string text) => ItemFilter.Matcher.Glob(pattern.ToUpperInvariant().ToCharArray(), text.ToCharArray(), 0, text.Length);
            var globs = new[]
            {
                ("*.tmp", "a.TMP", true), ("*.tmp", "a.tmp.bak", false), ("?b*", "ab.txt", true), ("?b*", "b.txt", false),
                ("*", "", true), ("*", "anything", true), ("a*b*c", "aXXbYYc", true), ("a*b", "ab", true), ("a*b", "a", false),
                ("thumbs.db", "Thumbs.db", true), ("node_modules", "node_modules2", false), ("*a*a*a", "aaaa", true),
            };
            var wrong = globs.Where(g => Glob(g.Item1, g.Item2) != g.Item3).Select(g => $"{g.Item1} ~ {g.Item2}").ToList();
            check(wrong.Count == 0, $"wildcards match whole names, capitals or not ({globs.Length} cases{(wrong.Count > 0 ? "; wrong: " + string.Join(", ", wrong) : "")})");

            // a name, an extension, a start and a part are compared letter by letter: as Glob would
            var patterns = new[] { "*.tmp", "thumbs.db", "IMG*", "*cache*", "*", "a?c*", "**", "*x*y" };
            var names = new[] { "", "a.TMP", "x.tmp.bak", "Thumbs.db", "thumbs.dbx", "img_0001.jpg", "IM", "WebCache", "cach", "abc", "xay", "ÄÖÜ.tmp", "äöü.TMP" };
            int differ = 0, compared = 0;
            foreach (string pattern in patterns)
            {
                var matcher = ItemFilter.Matcher.For(pattern, false);
                foreach (string name in names)
                {
                    compared++;
                    if (matcher.Matches(name.ToCharArray(), 0, name.Length) != Glob(pattern, name)) differ++;
                    // and where the name lies inside a larger store of names
                    var store = ("zz" + name + "zz").ToCharArray();
                    if (matcher.Matches(store, 2, name.Length) != Glob(pattern, name)) differ++;
                }
            }
            var several = ItemFilter.Matcher.For("*.log; Temp; *cache*", false);
            check(differ == 0 && several.Matches("x.LOG") && several.Matches("temp") && several.Matches("INetCache") && !several.Matches("temps"),
                $"names, extensions, starts and parts match as the full wildcard rules say ({compared} comparisons, {differ} differ)");

            // ---- a small scan
            long now = DateTime.UtcNow.ToFileTimeUtc(), old = DateTime.UtcNow.AddDays(-400).ToFileTimeUtc();
            var b = new TreeBuilder(64, 1024, false);
            int root = b.AddNode(-1, @"X:\", NodeFlags.Directory);
            int File(int parent, string name, long bytes, NodeFlags flags = NodeFlags.None, bool aged = false)
            {
                int id = b.AddNode(parent, name, flags);
                b.Size[id] = b.Alloc[id] = bytes;
                b.Modified[id] = aged ? old : now;
                return id;
            }
            int Folder(int parent, string name) => b.AddNode(parent, name, NodeFlags.Directory);
            int modules = Folder(root, "node_modules");
            int aJs = File(modules, "a.js", 100), bJs = File(modules, "b.js", 200);
            int src = Folder(root, "src");
            int main = File(src, "main.cs", 1000), tmp = File(src, "scratch.tmp", 50), hidden = File(src, "hidden.txt", 70, NodeFlags.Hidden);
            int sub = Folder(src, "sub");
            int innerModules = Folder(sub, "node_modules");
            int cJs = File(innerModules, "c.js", 300);
            int dCs = File(sub, "d.cs", 400);
            int iso = File(root, "big.iso", 5000);
            int log = File(root, "old.log", 10, aged: true);
            int sys = File(root, "pagefile.sys", 20, NodeFlags.System);
            var t = FileTree.Build(b, root, @"X:\");
            long total = t.MetricOf(root);

            FileTree View(Action<ItemFilter> set)
            {
                var f = new ItemFilter();
                set(f);
                return t.WithHidden(f.Evaluate(t).Hide);
            }
            bool Shown(FileTree v, int id) => (v.Flags[id] & NodeFlags.Exists) != 0;

            var named = View(f => { f.HideFolders = "node_modules"; f.HideFiles = "*.tmp"; f.HideHidden = true; });
            long gone = 100 + 200 + 300 + 50 + 70;
            check(!Shown(named, modules) && !Shown(named, innerModules) && !Shown(named, aJs) && !Shown(named, cJs) && !Shown(named, tmp) && !Shown(named, hidden) &&
                  Shown(named, main) && Shown(named, dCs) && Shown(named, sub) && Shown(named, sys),
                "folders by name go with everything in them, files by name and hidden items go, the rest stays");
            check(named.MetricOf(root) == total - gone && named.MetricOf(src) == 1000 + 400 && named.MetricOf(sub) == 400 &&
                  named.FilteredFiles == 5 && named.FilteredBytes == gone && named.Files[root] == t.Files[root] - 5,
                $"the view adds up without what it hides ({Format.Bytes(named.MetricOf(root))} of {Format.Bytes(total)}, {named.FilteredFiles} files hidden)");
            check(named.Source == t && named.FilteredFrom == t && t.Source == t && named.GetPath(dCs) == t.GetPath(dCs) && named.FindByPath(@"X:\src\sub\d.cs") == dCs &&
                  named.ChildCount[src] == 2 && t.ChildCount[src] == 4,
                "the view has the scan's entries under the same numbers, its paths, and folders list only what it shows");
            check(t.MetricOf(root) == total && (t.Flags[aJs] & NodeFlags.Exists) != 0 && t.ChildCount[root] == t.ChildCount[root],
                "the scan itself keeps every entry");

            var byPath = View(f => f.HideFolders = @"X:\src\sub");
            var byPathGlob = View(f => f.HideFolders = @"X:\*\node_modules");
            check(!Shown(byPath, sub) && !Shown(byPath, dCs) && Shown(byPath, modules) && Shown(byPath, main) &&
                  !Shown(byPathGlob, innerModules) && Shown(byPathGlob, modules) && Shown(byPathGlob, sub),
                "a full path hides that one folder; a path with wildcards hides the folders it matches");

            var only = View(f => f.OnlyFiles = "*.cs");
            check(Shown(only, main) && Shown(only, dCs) && !Shown(only, iso) && !Shown(only, aJs) && Shown(only, modules) &&
                  only.MetricOf(modules) == 0 && only.MetricOf(root) == 1400 && only.Modified[modules] == t.Modified[modules],
                "only files with these names: the others go, their folders stay, empty and with their own time");

            var sized = View(f => { f.SizeValue = 500; f.SizeUnit = 0; });
            var large = View(f => { f.SizeValue = 500; f.SizeUnit = 0; f.SizeLarger = true; });
            var aged = View(f => f.AgeDays = 30);
            var newer = View(f => { f.AgeDays = 30; f.AgeNewer = true; });
            var system = View(f => f.HideSystem = true);
            check(sized.MetricOf(root) == 1000 + 5000 && large.MetricOf(root) == total - 1000 - 5000 &&
                  !Shown(aged, log) && Shown(aged, iso) && Shown(newer, log) && !Shown(newer, iso) && newer.MetricOf(root) == 10 &&
                  !Shown(system, sys) && Shown(system, iso),
                "files by size (smaller or larger), by age (older or newer) and system files");

            var broken = new ItemFilter { Regex = true, HideFiles = "([" };
            var brokenResult = broken.Evaluate(t);
            var regex = View(f => { f.Regex = true; f.HideFiles = @"^\w+\.js$"; });
            check(broken.Problem() != null && brokenResult.Problem != null && !brokenResult.Hide.Any(h => h) &&
                  !Shown(regex, aJs) && !Shown(regex, cJs) && Shown(regex, main),
                "a regular expression that does not parse hides nothing and says why; one that does, matches");

            var none = new ItemFilter();
            var paused = new ItemFilter { HideFiles = "*.iso", Paused = true };
            check(!none.Active && none.RuleCount == 0 && paused.RuleCount == 1 && !paused.Active && new ItemFilter { HideHidden = true }.Active,
                "no rule, or a paused one, leaves the scan as it is");

            // the same object takes another view: what Explore drew from it follows
            var kept = View(f => f.HideFiles = "*.iso");
            int version = kept.Version;
            kept.TakeView(named);
            check(kept.MetricOf(root) == named.MetricOf(root) && kept.Version > version && kept.FilteredFiles == named.FilteredFiles && kept.Source == t,
                "a view takes the contents of another of the same scan in place");

            // ---- a larger scan against a count made the slow way
            var random = new Random(20261207);
            var big = new TreeBuilder(20000, 200000, false);
            int bigRoot = big.AddNode(-1, @"Y:\", NodeFlags.Directory);
            var folders = new List<int> { bigRoot };
            for (int i = 0; i < 18000; i++)
            {
                int parent = folders[random.Next(folders.Count)];
                if (random.Next(5) == 0) folders.Add(big.AddNode(parent, "d" + i, NodeFlags.Directory));
                else
                {
                    int id = big.AddNode(parent, "f" + i + (random.Next(3) == 0 ? ".tmp" : ".dat"), random.Next(17) == 0 ? NodeFlags.Hidden : NodeFlags.None);
                    big.Size[id] = big.Alloc[id] = random.Next(1, 1 << 20);
                }
            }
            var bt = FileTree.Build(big, bigRoot, @"Y:\");
            var rules = new ItemFilter { HideFiles = "*.tmp", HideHidden = true, HideFolders = "d1*" };
            var bigView = bt.WithHidden(rules.Evaluate(bt).Hide);
            // the slow way: every file that no rule hides, nor any folder above it, counts in every folder above it
            var expect = new long[bt.Count];
            var expectFiles = new int[bt.Count];
            int mismatch = 0;
            for (int i = 0; i < bt.Count; i++)
            {
                if ((bt.Flags[i] & NodeFlags.Exists) == 0 || bt.IsDir(i)) continue;
                string name = bt.GetName(i);
                bool hiddenFile = name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || (bt.Flags[i] & NodeFlags.Hidden) != 0;
                for (int p = bt.Parent[i]; !hiddenFile && p >= 0 && p != bigRoot; p = bt.Parent[p])
                    if (bt.GetName(p).StartsWith("d1", StringComparison.OrdinalIgnoreCase)) hiddenFile = true;
                if (hiddenFile) { if ((bigView.Flags[i] & NodeFlags.Exists) != 0) mismatch++; continue; }
                for (int p = bt.Parent[i]; p >= 0; p = bt.Parent[p]) { expect[p] += bt.Alloc[i]; expectFiles[p]++; }
            }
            for (int i = 0; i < bt.Count; i++)
                if (bt.IsDir(i) && (bigView.Flags[i] & NodeFlags.Exists) != 0 && (bigView.Alloc[i] != expect[i] || bigView.Files[i] != expectFiles[i])) mismatch++;
            check(mismatch == 0 && bigView.MetricOf(bigRoot) == expect[bigRoot],
                $"every folder of an 18,000-entry view adds up as counted one file at a time ({bigView.FilteredFiles:N0} files hidden, {mismatch} differences)");

            // ---- settings.ini
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "settings.ini");
            System.IO.File.WriteAllText(file, "");
            var fresh = Settings.Read(file);
            var ours = new[] { "TreemapGlowLight", "TreemapCushionLight", "TreemapBrightness", "TreemapCushionHeight", "TreemapCushionFalloff", "TreemapGrid",
                "TreemapGridColour", "TreemapSelectionColour", "BarColoring", "BarLevelColours", "ScanPriority", "ExploreHideFolders", "ExploreHideFiles",
                "ExploreOnlyFiles", "ExploreFilterRegex", "ExploreHideSize", "ExploreHideAgeDays", "ExploreHideHidden", "ExploreHideSystem", "ExploreFilterPaused" };
            check(fresh.TreemapLight.IsDefault && fresh.Bars == BarColoring.Levels && fresh.BarLevels.SequenceEqual(ShareBars.DefaultLevels) &&
                  fresh.ScanPriority == ScanPriority.Normal && fresh.ExploreFilter.RuleCount == 0 &&
                  fresh.Entries().Where(kv => ours.Contains(kv.Key)).Select(kv => kv.Key + "=" + kv.Value).SequenceEqual(new[] { "BarColoring=Levels" }),
                "only the new bar color default needs an explicit value for older settings");

            var s = fresh;
            s.TreemapLight.SetPad(TileGradient.Glow, 0.5, -0.25);
            s.TreemapLight.SetPad(TileGradient.Cushion, -0.75, 1);
            s.TreemapLight.Brightness = 120;
            s.TreemapLight.Height = 30;
            s.TreemapLight.Falloff = 90;
            s.TreemapLight.Grid = true;
            s.TreemapLight.GridColour = 0xFF102030;
            s.TreemapLight.SelectionColour = 0xFFFF8000;
            s.Bars = BarColoring.Levels;
            s.BarLevels[2] = 0xFF123456;
            s.ScanPriority = ScanPriority.Low;
            var f0 = s.ExploreFilter;
            f0.HideFolders = "node_modules\r\nC:\\Windows\\WinSxS";
            f0.HideFiles = "*.tmp; Thumbs.db";
            f0.OnlyFiles = "*.mp4";
            f0.Regex = true;
            f0.SizeValue = 1.5;
            f0.SizeUnit = 3;
            f0.SizeLarger = true;
            f0.AgeDays = 90;
            f0.AgeNewer = true;
            f0.HideHidden = f0.HideSystem = f0.Paused = true;
            System.IO.File.WriteAllLines(file, s.Entries().Select(kv => kv.Key + "=" + kv.Value));
            var back = Settings.Read(file);
            var l = back.TreemapLight;
            var g = l.Pad(TileGradient.Glow);
            var c = l.Pad(TileGradient.Cushion);
            var f1 = back.ExploreFilter;
            check(Math.Abs(g.X - 0.5) < 1e-3 && Math.Abs(g.Y + 0.25) < 1e-3 && Math.Abs(c.X + 0.75) < 1e-3 && Math.Abs(c.Y - 1) < 1e-3 &&
                  l.Brightness == 120 && l.Height == 30 && l.Falloff == 90 && l.Grid && l.GridColour == 0xFF102030 && l.SelectionColour == 0xFFFF8000,
                "the treemap's light, brightness, heights, grid and outline are kept");
            check(back.Bars == BarColoring.Levels && back.BarLevels[2] == 0xFF123456 && back.BarLevels[0] == ShareBars.DefaultLevels[0] && back.ScanPriority == ScanPriority.Low,
                "the bar colours and the scan priority are kept");
            check(ItemFilter.Split(f1.HideFolders).SequenceEqual(new[] { "node_modules", @"C:\Windows\WinSxS" }) && f1.HideFiles == "*.tmp; Thumbs.db" &&
                  f1.OnlyFiles == "*.mp4" && f1.Regex && f1.SizeValue == 1.5 && f1.SizeUnit == 3 && f1.SizeLarger && f1.AgeDays == 90 && f1.AgeNewer &&
                  f1.HideHidden && f1.HideSystem && f1.Paused && f1.Key == f0.Key.Replace("node_modules\r\nC:", "node_modules; C:"),
                "every filter is kept, lines typed in a box as semicolons");

            System.IO.File.WriteAllText(file, "TreemapBrightness=999\r\nTreemapCushionFalloff=1\r\nTreemapGlowLight=abc\r\nTreemapCushionLight=9,-9\r\n" +
                "BarLevelColours=FF0000,00FF00\r\nTreemapGridColour=zz\r\nExploreHideAgeDays=-3\r\nExploreHideSizeUnit=9\r\nScanPriority=Fastest\r\n");
            var odd = Settings.Read(file);
            check(odd.TreemapLight.Brightness == TreemapLighting.MaxBrightness && odd.TreemapLight.Falloff == TreemapLighting.MinFalloff &&
                  odd.TreemapLight.GlowLightX == TreemapLighting.GlowX && odd.TreemapLight.CushionLightX == TreemapLighting.CushionRange &&
                  odd.TreemapLight.CushionLightY == -TreemapLighting.CushionRange && odd.TreemapLight.GridColour == 0 &&
                  odd.BarLevels.SequenceEqual(ShareBars.DefaultLevels) && odd.ExploreFilter.AgeDays == 0 && odd.ExploreFilter.SizeUnit == 2 &&
                  odd.ScanPriority == ScanPriority.Normal,
                "values edited by hand are kept in range, and what cannot be read is left as it comes");

            var lamp = new TreemapLighting();
            lamp.SetPad(TileGradient.Cushion, 3, -3);
            var corner = lamp.Pad(TileGradient.Cushion);
            lamp.Reset();
            check(corner.X == 1 && corner.Y == -1 && lamp.IsDefault && ShareBars.Save(ShareBars.DefaultLevels) == null &&
                  ShareBars.Read(ShareBars.Save(new uint[] { 0xFF000001, 0xFF000002, 0xFF000003, 0xFF000004, 0xFF000005, 0xFF000006, 0xFF000007, 0xFF000008 }))[7] == 0xFF000008,
                "the light stays on its pad, Restore defaults restores it, and the bar colours read back as written");
        }
    }
}
