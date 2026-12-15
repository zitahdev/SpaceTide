using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.UI;
using Spacetide.UI.Controls;

namespace Spacetide.Cli
{
    /// <summary>
    /// The arithmetic under the charts added to Explore, checked without a window: circles that are packed never
    /// overlap and the circle around them holds them all; the curve the squares follow visits every square once
    /// without jumping; squares shared out add up; a time falls in the right month.  And the list of charts is the
    /// one the settings keep the choice from.  (What the charts look like is for --render-all and the eye.)
    /// </summary>
    static class ChartFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- the charts of the Explore page --");

            // ---- bubbles: packing
            var random = new Random(20261130);
            int sets = 0, circles = 0, loose = 0;
            double worstOverlap = 0, worstOutside = 0, worstSlack = 0;
            foreach (int n in new[] { 1, 2, 3, 5, 8, 13, 21, 30, 44 })
                foreach (double stretch in new[] { 1.0, 1.8, 2.6 })
                {
                    // sizes as on a disk: a few large things and many small ones, largest first
                    var r = Enumerable.Range(0, n).Select(i => Math.Sqrt(1 + 4000 * Math.Pow(random.NextDouble(), 4))).OrderByDescending(v => v).ToArray();
                    var x = new double[n];
                    var y = new double[n];
                    BubbleChart.PackCircles(r, x, y, stretch);
                    for (int i = 0; i < n; i++)
                    {
                        bool touches = n == 1;
                        for (int j = 0; j < n; j++)
                        {
                            if (i == j) continue;
                            double gap = Math.Sqrt((x[i] - x[j]) * (x[i] - x[j]) + (y[i] - y[j]) * (y[i] - y[j])) - r[i] - r[j];
                            worstOverlap = Math.Max(worstOverlap, -gap / Math.Min(r[i], r[j]));
                            if (gap < 1e-6 * (r[i] + r[j])) touches = true;
                        }
                        if (!touches) loose++;
                    }
                    BubbleChart.Enclose(r, x, y, out double cx, out double cy, out double radius);
                    double reach = 0, box = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double d = Math.Sqrt((x[i] - cx) * (x[i] - cx) + (y[i] - cy) * (y[i] - cy)) + r[i];
                        reach = Math.Max(reach, d);
                        box = Math.Max(box, Math.Max(Math.Abs(x[i]) + r[i], Math.Abs(y[i]) + r[i]));
                    }
                    worstOutside = Math.Max(worstOutside, (reach - radius) / radius);
                    // no larger than a circle around the bounds of them all would be
                    worstSlack = Math.Max(worstSlack, radius / (box * Math.Sqrt(2)));
                    sets++;
                    circles += n;
                }
            check(worstOverlap < 1e-6 && loose == 0,
                $"circles packed for the bubbles never overlap, and each touches another ({sets} sets, {circles:N0} circles; deepest overlap {worstOverlap:E1} of a radius; {loose} left apart)");
            check(worstOutside < 1e-9 && worstSlack <= 1.0, $"the circle drawn around a folder's circles holds them all, and is no larger than one around their bounds ({worstSlack:P0} of it at most)");

            // ---- squares: the curve
            var wrong = new List<string>();
            int sheets = 0, diagonal = 0, steps = 0;
            foreach (var (cols, rows) in new[] { (1, 1), (1, 9), (9, 1), (2, 2), (5, 3), (3, 5), (16, 16), (30, 17), (17, 30), (41, 40), (64, 23), (57, 29), (3, 100), (100, 3), (53, 28) })
            {
                var path = SquaresChart.Curve(cols, rows);
                var seen = new bool[cols * rows];
                bool once = path.Length == cols * rows;
                foreach (int cell in path)
                {
                    if (cell < 0 || cell >= seen.Length || seen[cell]) { once = false; break; }
                    seen[cell] = true;
                }
                bool near = true;
                for (int i = 1; i < path.Length && once; i++)
                {
                    int dx = Math.Abs(path[i] % cols - path[i - 1] % cols), dy = Math.Abs(path[i] / cols - path[i - 1] / cols);
                    if (dx > 1 || dy > 1) near = false;
                    if (dx == 1 && dy == 1) diagonal++;
                    steps++;
                }
                if (!once || !near) wrong.Add($"{cols}x{rows}" + (once ? " jumps" : " misses or repeats a square"));
                sheets++;
            }
            check(wrong.Count == 0 && diagonal <= sheets,
                $"the curve the squares follow visits every square of a sheet once, each next to the one before ({sheets} sheets, {steps:N0} steps, {diagonal} of them corner to corner)" +
                (wrong.Count == 0 ? "" : " - wrong: " + string.Join(", ", wrong)));

            // ---- squares: sharing out
            bool shared = true;
            string sharedHow = "";
            foreach (int squares in new[] { 1, 7, 100, 1500 })
            {
                var weights = Enumerable.Range(0, 12).Select(i => 1 + 900 * Math.Pow(random.NextDouble(), 3)).OrderByDescending(v => v).ToArray();
                double sum = weights.Sum();
                var parts = weights.Select((wgt, i) => new SquaresChart.Part { Node = i, Exact = squares * wgt / sum }).ToList();
                var exact = parts.Select(p => p.Exact).ToArray();
                SquaresChart.Round(parts, squares);
                bool close = true;
                for (int i = 0; i < parts.Count; i++)
                    if (parts[i].Squares < Math.Floor(exact[i]) || parts[i].Squares > Math.Ceiling(exact[i])) close = false;
                if (parts.Sum(p => p.Squares) != squares || !close)
                {
                    shared = false;
                    sharedHow += $" {squares}: {parts.Sum(p => p.Squares)}";
                }
            }
            check(shared, "squares shared out by size add up to the sheet, and nothing gets more than a square over or under its share" + sharedHow);

            // ---- timeline: months
            var today = new DateTime(2026, 11, 30, 14, 0, 0);
            var months = SpreadChart.MonthStarts(today);
            int Month(DateTime t) => SpreadChart.MonthOf(t.ToFileTime(), months);
            int nov = (2026 - 1990) * 12 + 10;
            check(months.Length == nov + 1 && Month(today) == nov && Month(new DateTime(2026, 11, 1)) == nov && Month(new DateTime(2026, 10, 31, 23, 59, 59)) == nov - 1 &&
                  Month(new DateTime(1990, 1, 1)) == 0 && Month(new DateTime(1990, 2, 1)) == 1 && Month(new DateTime(2000, 2, 29, 12, 0, 0)) == 121,
                "a file's last change falls in its month: the first moment of a month belongs to it, the moment before to the month before");
            check(Month(new DateTime(1985, 6, 1)) == 0 && SpreadChart.MonthOf(0, months) == 0 && Month(new DateTime(2031, 1, 1)) == nov,
                "a date before the timeline starts counts as its first month, no date at all too, and one in the future as this month");

            // ---- the list of charts, and the choice kept in the settings
            var kinds = (ChartKind[])Enum.GetValues(typeof(ChartKind));
            check(Charts.All.Length == kinds.Length && kinds.All(k => Charts.Of(k).Kind == k && Charts.Of(k).Icon.StartsWith("Ic", StringComparison.Ordinal) && Charts.Of(k).About.Length > 10) &&
                  Charts.All.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == kinds.Length && Charts.All.Select(c => c.Icon).Distinct().Count() == kinds.Length,
                $"each of the {kinds.Length} charts has a name, an icon and a line about it of its own ({string.Join(", ", Charts.All.Select(c => c.Name))})");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "settings.ini");
            // settings of the item details, which Explore no longer has, are read past
            File.WriteAllText(file, "ExploreDetails=True\r\nExploreDetailsHeightPercent=37\r\nExploreTreeWidth=40\r\nDivider.explore=-1\r\n");
            var older = Settings.Read(file);
            check(older.ExploreTreeWidth == 40 && older.DividerWidths.Count == 0 && !older.Entries().Any(e => e.Key.Contains("Details")),
                "settings of the item details from an earlier version are read past, invalid handles use the default");
            foreach (var kind in new[] { ChartKind.Sunburst, ChartKind.Treemap, ChartKind.FolderMap })
            {
                bool wasMap = kind != ChartKind.Sunburst;
                foreach (bool mapBelow in new[] { false, true })
                {
                    File.WriteAllText(file, $"Chart={kind}\r\nTreemapBelow={mapBelow}\r\nOtherChartsBelow={!mapBelow}\r\n");
                    check(Settings.Read(file).ExploreChartPosition == (wasMap == mapBelow ? ChartPosition.Bottom : ChartPosition.Right),
                        $"an earlier {kind} installation keeps its visible layout when TreemapBelow={mapBelow}");
                }
            }
            foreach (ChartPosition edge in Enum.GetValues(typeof(ChartPosition)))
            {
                File.WriteAllText(file, $"ExploreChartPosition={edge}\r\nChart=Treemap\r\nTreemapBelow=true\r\n");
                check(Settings.Read(file).ExploreChartPosition == edge, $"the shared {edge} layout takes precedence over old defaults");
            }
            File.WriteAllText(file, "Treemap=False\r\nTreemapFreeSpace=False\r\n");
            var legacyLayout = Settings.Read(file);
            check(legacyLayout.Chart == ChartKind.Sunburst && !legacyLayout.TreemapFreeSpace && legacyLayout.ExploreChartPosition == ChartPosition.Right,
                "the original two-chart setting still restores a side-by-side sunburst");
            File.WriteAllText(file, "Chart=Sunburst\r\nSimple=True\r\nExploreChartPosition=Left\r\nTreemapFreeSpace=False\r\n");
            var existing = Settings.Read(file);
            check(existing.Simple && existing.Chart == ChartKind.Sunburst && existing.ExploreChartPosition == ChartPosition.Left &&
                existing.Bars == BarColoring.Accent && !existing.TreemapFreeSpace, "an existing layout survives changed defaults");
            var defaults = Charts.ReadOrder(null);
            check(defaults.Take(4).SequenceEqual(new[] { ChartKind.Sunburst, ChartKind.Treemap, ChartKind.FolderMap, ChartKind.Bars }) &&
                defaults.Length == kinds.Length && kinds.All(defaults.Contains), "the four default shortcuts include Folder map and every chart stays available");
            File.WriteAllText(file, "ChartOrder= Cloud ,FolderMap,Cloud,unknown,3,bars\r\n");
            var order = Settings.Read(file).ChartOrder;
            check(order.Take(3).SequenceEqual(new[] { ChartKind.Cloud, ChartKind.FolderMap, ChartKind.Bars }) &&
                order.Skip(3).SequenceEqual(defaults.Except(order.Take(3))), "a partial chart order keeps recognized names once and appends missing charts");
            var originalOrder = (ChartKind[])order.Clone();
            check(Charts.Move(order, ChartKind.Cloud, order.Length) && order.Last() == ChartKind.Cloud &&
                !Charts.Move(order, ChartKind.Cloud, order.Length) && Charts.Move(order, ChartKind.Cloud, 0) && order.SequenceEqual(originalOrder),
                "chart moves honor both ends of the list, adjacent gaps, and the relative order of other charts");
            File.WriteAllText(file, "Chart=Timeline\r\n");
            var timeline = Settings.Read(file).Chart;
            File.WriteAllText(file, "Chart=Hologram\r\n");
            var unknown = Settings.Read(file).Chart;
            File.WriteAllText(file, "Chart=99\r\n");
            var number = Settings.Read(file).Chart;
            check(timeline == ChartKind.Timeline && unknown == ChartKind.Treemap && number == ChartKind.Treemap,
                "a chart chosen from the new ones is read back from the settings; a name that is no chart, or a number, gives the treemap");
            File.WriteAllText(file, "ColorMode=Age\r\nAppearance.Treemap.ColorMode=Type\r\nAppearance.Bars.ColorMode=Folder\r\nAppearance.Sunburst.ColorMode=99");
            var legacyModes = Settings.Read(file);
            check(legacyModes.ChartColoringFor(ChartKind.Treemap) == ChartColoring.FileTypes &&
                  legacyModes.ChartColoringFor(ChartKind.Bars) == ChartColoring.Items &&
                  legacyModes.ChartColoringFor(ChartKind.Icicle) == ChartColoring.Activity &&
                  legacyModes.ChartColoringFor(ChartKind.Sunburst) == ChartColoring.Activity &&
                  legacyModes.ChartColoringFor(ChartKind.FolderMap) == ChartColoring.Items,
                "old shared coloring seeds each chart with a color mode, and valid per-chart choices take precedence");

            File.WriteAllText(file, "TreemapTheme=99\r\nTreemapGradient=missing\r\nTreemapStrength=-1\r\nTreemapColours=00FF00,bad");
            var prefs = Settings.Read(file);
            check(prefs.Chart == ChartKind.Treemap && prefs.ExploreChartPosition == ChartPosition.Bottom && prefs.TreemapHeightPercent == 50 && prefs.TreemapLegend && prefs.TreemapFreeSpace && !prefs.TreemapOtherSpace,
                "the treemap opens below the tree at half height with the legend and free space");
            var map = prefs.Treemap;
            check(prefs.TreemapExtensions && map.Theme == ChartTheme.Prism && map.Gradient == TileGradient.Glow && map.Strength == GradientStrength.Strong &&
                  map.SavedColours == "", "unrecognized treemap preferences use the vivid defaults");
            map.SelectTheme(ChartTheme.Lagoon);
            var lagoon = map.Colours;
            map.SelectTheme(ChartTheme.Custom);
            check(map.Theme == ChartTheme.Custom && map.Colours.SequenceEqual(lagoon),
                "first opening Custom keeps the selected treemap colors");
            map.SelectTheme(ChartTheme.Ember);
            var original = (uint[])map.Colours.Clone();
            map.SelectTheme(ChartTheme.Custom);
            check(map.Theme == ChartTheme.Custom && map.Colours.SequenceEqual(original),
                "opening Custom after previewing it keeps the newly selected palette");
            map.SelectTheme(ChartTheme.Ember);
            map.SetColour(1, 0xFF0AF128);
            var custom = (uint[])map.Colours.Clone();
            const string named = "Evening | Zürich = 2";
            string legacy = Path.Combine(dir, "legacy-palettes.ini");
            File.WriteAllText(legacy, "TreemapTheme=Prism" + Environment.NewLine + "TreemapColours=" + map.SavedColours);
            var migrated = Settings.Read(legacy).Treemap;
            migrated.SelectPreset("Previous Custom");
            check(migrated.Colours.SequenceEqual(custom), "an edited palette from older settings can be recalled as Previous Custom");

            check(map.SavePreset(" " + named + " ") == null && map.SelectedPreset == named &&
                  map.SavePreset(named.ToLowerInvariant()) != null && map.SavePreset(" ") != null,
                "preset names are trimmed, nonempty and unique regardless of case");
            map.SelectTheme(ChartTheme.Custom);
            check(map.SelectedPreset == null && map.Colours.SequenceEqual(custom), "Custom starts with the selected named colors");
            map.SetColour(1, 0xFFAA8833);
            check(map.SavePreset("Second palette") == null, "a second custom palette can be saved separately");
            map.SelectPreset(named);
            check(map.Colours.SequenceEqual(custom), "editing the working palette preserves the saved snapshot");
            map.SelectTheme(ChartTheme.Ember);
            check(map.Colours.SequenceEqual(original) && custom[0] == original[0] && custom[1] == 0xFF0AF128,
                "editing a swatch starts from the selected palette and preserves the preset");
            map.Gradient = TileGradient.Cushion;
            map.Strength = GradientStrength.Soft;
            prefs.TreemapExtensions = false;
            prefs.ExploreChartPosition = ChartPosition.Top;
            prefs.TreemapLegend = false;
            prefs.TreemapFreeSpace = true;
            check(prefs.FolderMapLevels == 7 && prefs.FolderMapFreeSpace, "folder map starts with seven levels and whole-drive capacity");
            prefs.FolderMapLevels = 4;
            prefs.FolderMapFreeSpace = false;
            prefs.TreemapHeightPercent = 63;
            prefs.ChartOrder = order;
            prefs.Chart = ChartKind.Icicle;
            prefs.ExploreTreeWidth = 47;
            prefs.ExploreSort = "name";
            prefs.ExploreDescending = false;
            prefs.LiveScanTreeWidth = 64;
            prefs.ExploreColumns = "name,size,app,files,type";
            prefs.DividerWidths["default"] = 16;
            prefs.DividerWidths["explore"] = 24;
            string oldData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", dir);
            try
            {
                foreach (var chart in Charts.All.Where(c => c.Kind != ChartKind.Treemap))
                {
                    var appearance = prefs.Appearance(chart.Kind);
                    check(appearance.Theme == ChartTheme.Original && appearance.RenderPalette == null, chart.Name + " starts with its native colors");
                    var native = appearance.Colours;
                    appearance.SelectTheme(ChartTheme.Custom);
                    check(appearance.Colours.SequenceEqual(native), chart.Name + " starts Custom with the visible colors");
                    appearance.SelectPreset(named);
                    appearance.Detail = 2;
                }
                var nativeSunburst = new ChartAppearance(ChartKind.Sunburst, map);
                foreach (var mode in new[] { ColorMode.Type, ColorMode.Age })
                {
                    nativeSunburst.Mode = mode;
                    nativeSunburst.SelectTheme(ChartTheme.Original);
                    nativeSunburst.SelectTheme(ChartTheme.Custom);
                    bool same = mode == ColorMode.Type ? FileTypes.All.All(c => nativeSunburst.TypeColour(c) == FileTypes.Color(c)) :
                        Enumerable.Range(0, FileTypes.AgeBucketNames.Length).All(i => nativeSunburst.AgeColour(i) == FileTypes.AgeColor(i));
                    check(same, "Custom preserves the native colors in " + mode + " mode");
                }
                var rings = prefs.Appearance(ChartKind.Sunburst);
                rings.SetColour(0, 0xFF124789);
                check(rings.SavePreset("Ring colors") == null && map.PresetNames.Contains("Ring colors") &&
                    prefs.Appearance(ChartKind.Bars).Colours.SequenceEqual(custom), "a palette saved from Sunburst is shared while edits remain independent");
                prefs.SetChartColoring(ChartKind.Treemap, ChartColoring.FileTypes);
                prefs.SetChartColoring(ChartKind.Sunburst, ChartColoring.Folders);
                prefs.SetChartColoring(ChartKind.Icicle, ChartColoring.Activity);
                prefs.Save();
                var saved = Settings.Read(file);
                check(saved.ChartOrder.SequenceEqual(order) && saved.Chart == ChartKind.Icicle, "the shortcut order and active chart survive a restart independently");
                check(saved.ChartColoringFor(ChartKind.Treemap) == ChartColoring.FileTypes &&
                      saved.ChartColoringFor(ChartKind.Sunburst) == ChartColoring.Folders &&
                      saved.ChartColoringFor(ChartKind.Icicle) == ChartColoring.Activity &&
                      saved.ChartColoringFor(ChartKind.Bars) == ChartColoring.Items,
                    "each chart restores its own coloring after a restart");
                check(saved.ExploreChartPosition == ChartPosition.Top && !saved.TreemapLegend && saved.TreemapFreeSpace && !saved.TreemapOtherSpace && saved.TreemapHeightPercent == 63,
                    "treemap placement, split, legend and individual capacity choices survive a restart");
                check(saved.FolderMapLevels == 4 && !saved.FolderMapFreeSpace, "folder map settings survive a restart independently of the file treemap");
                check(saved.ExploreTreeWidth == 47, "the tree's share beside the chart survives a restart");
                check(saved.LiveScanTreeWidth == 64 && saved.DividerWidths["default"] == 16 && saved.DividerWidths["explore"] == 24,
                    "live scan proportions and section-specific grab widths survive a restart");
                check(saved.ExploreSort == "name" && !saved.ExploreDescending && saved.ExploreColumns == "name,size,app,files,type", "the folder tree's chosen columns and their order survive a restart");
                foreach (var chart in Charts.All.Where(c => c.Kind != ChartKind.Treemap))
                {
                    var restored = saved.Appearance(chart.Kind);
                    bool sunburst = chart.Kind == ChartKind.Sunburst;
                    check(restored.Detail == 2 && restored.SelectedPreset == (sunburst ? "Ring colors" : named) &&
                        restored.Colours[0] == (sunburst ? 0xFF124789 : custom[0]), chart.Name + " restores its own options and preset");
                }
                var loaded = saved.Treemap;
                bool preset = !saved.TreemapExtensions && loaded.Theme == ChartTheme.Ember;
                loaded.SelectTheme(ChartTheme.Custom);
                check(preset && loaded.Colours.SequenceEqual(original) && loaded.Gradient == TileGradient.Cushion &&
                      loaded.Strength == GradientStrength.Soft, "Custom keeps the visible preset after restart and lighting persists independently");
                loaded.SelectPreset("Second palette");
                check(loaded.SelectedPreset == "Second palette" && loaded.Colours[1] == 0xFFAA8833, "the second named palette survives a restart");
                loaded.SelectPreset(named);
                check(loaded.SelectedPreset == named && loaded.Colours.SequenceEqual(custom), "the first named palette survives a restart");
                saved.Save();
                var active = Settings.Read(file).Treemap;
                check(active.SelectedPreset == named && active.Colours.SequenceEqual(custom), "the active named palette is restored on startup");

                var affected = Charts.All.Where(c => c.Kind != ChartKind.Sunburst).Select(c => c.Kind).ToArray();
                check(saved.DeleteChartPreset(named.ToLowerInvariant()).SequenceEqual(affected), "deleting a shared preset resets only the charts using it, regardless of name casing");
                saved.Save();
                var afterDelete = Settings.Read(file);
                check(afterDelete.Treemap.PresetNames.SequenceEqual(new[] { "Ring colors", "Second palette" }) &&
                    afterDelete.DeleteChartPreset(named).Count == 0, "the deletion persists and keeps the other presets");
                foreach (var kind in affected)
                {
                    var reset = afterDelete.Appearance(kind);
                    bool treemap = kind == ChartKind.Treemap;
                    check(reset.SelectedPreset == null && reset.Theme == (treemap ? ChartTheme.Prism : ChartTheme.Original) &&
                        reset.SavedColours == "" && reset.Detail == (treemap ? 1 : 2),
                        Charts.Of(kind).Name + " restores its default colors and keeps its other choices after preset deletion");
                }
                check(afterDelete.Treemap.Gradient == TileGradient.Cushion && afterDelete.Treemap.Strength == GradientStrength.Soft &&
                    afterDelete.Appearance(ChartKind.Sunburst).SelectedPreset == "Ring colors",
                    "deleting a preset keeps Treemap lighting and a different chart's selected preset");

                afterDelete.Treemap.SelectTheme(ChartTheme.Classic);
                afterDelete.Appearance(ChartKind.FolderMap).SelectTheme(ChartTheme.Classic);
                afterDelete.Save();
                var classic = Settings.Read(file);
                var colors = classic.Treemap.Colours;
                check(classic.Treemap.Theme == ChartTheme.Classic && colors.Length == 12 && colors[0] == 0xFF6565FF &&
                    colors[11] == 0xFF999999 && classic.Appearance(ChartKind.FolderMap).Colours.SequenceEqual(colors) &&
                    classic.TreemapFreeSpace && !classic.TreemapOtherSpace && !classic.FolderMapFreeSpace &&
                    classic.Treemap.Gradient == TileGradient.Cushion, "Classic persists without changing lighting or capacity choices");
                classic.Treemap.SelectTheme(ChartTheme.Custom);
                check(classic.Treemap.Colours.SequenceEqual(colors) && !ReferenceEquals(classic.Treemap.Colours, colors),
                    "Custom starts with an independent copy of Classic");
            }
            finally { Environment.SetEnvironmentVariable("SPACETIDE_DATA", oldData); }
        }
    }
}
