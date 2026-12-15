#if TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        /// <summary>
        /// --render-all: Explore's options on the scan on screen.  The bars take a colour for each level; a filter hides
        /// the largest folder of the location, and Explore's list, totals and footer leave it out while every other page
        /// keeps the scan whole; an item inside it, when picked elsewhere, shows as the folder above it; pausing and
        /// clearing give the scan back; the treemap takes another light.  Pictures of each, the time the filtered view
        /// takes to make, and explore-options.txt, which must end with EXPLORE OPTIONS PASSED.
        /// </summary>
        async Task CheckExploreOptions(string dir)
        {
            async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var lines = new List<string>();
            bool passed = true;
            void Note(bool ok, string what)
            {
                lines.Add((ok ? "ok     " : "WRONG  ") + what);
                passed &= ok;
            }
            var settings = Settings.Current;
            var scope = ExploreScope.I;
            var scan = AppState.I.Tree;
            ShowView("explore");
            var explore = GetView<ExploreView>("explore");
            int root = scan?.Root ?? -1;
            int largest = -1;
            if (scan != null)
                for (int k = 0; k < scan.ChildCount[root]; k++)
                {
                    int c = scan.ChildList[scan.ChildStart[root] + k];
                    if (scan.IsDir(c) && (largest < 0 || scan.MetricOf(c) > scan.MetricOf(largest))) largest = c;
                }
            if (scan == null || scan.LiveSession != null || largest < 0)
            {
                File.WriteAllText(Path.Combine(dir, "explore-options.txt"), "no finished scan with a folder in it" + Environment.NewLine + "EXPLORE OPTIONS FAILED");
                return;
            }
            AppState.I.Navigate(root);
            await Idle();
            await Task.Delay(300);   // the page has faded in

            // Hit-test through the list, including the blank indentation, not just the arrow's drawing.
            var arrows = Descendants<Button>(explore.TreeList)
                .Where(b => b.IsVisible && b.DataContext is TreeRow r && r.HasChildren).ToList();
            bool Hits(Button button, double x, double y)
            {
                var point = button.TranslatePoint(new Point(x, y), explore.TreeList);
                return explore.TreeList.InputHitTest(point) is Visual hit && (hit == button || button.IsAncestorOf(hit));
            }
            bool EasyToHit(Button button) =>
                button.ActualWidth >= 24 + ((TreeRow)button.DataContext).Indent.Left &&
                Hits(button, 2, 2) && Hits(button, button.ActualWidth - 2, button.ActualHeight - 2) &&
                !Hits(button, button.ActualWidth + 6, button.ActualHeight / 2);
            Note(arrows.Count > 0 && arrows.GroupBy(b => ((TreeRow)b.DataContext).Depth).All(g => EasyToHit(g.First())),
                $"folder arrows include indentation and padding but leave the icon selectable ({arrows.Count} visible)");

            // ---- the bars, a colour for each level
            settings.Bars = BarColoring.Levels;
            ShareBars.Repaint(explore);
            await Idle();
            var bars = Descendants<Controls.FolderShareBar>(explore.TreeList).Where(b => b.IsVisible).ToList();
            Note(ShareBars.Fill(0) != ShareBars.Fill(1) && ShareBars.Key.Length > 0 && bars.Any(b => b.Depth == 0) && bars.Any(b => b.Depth > 0),
                $"the bars take a colour for each level ({bars.Count} on screen, levels {string.Join(", ", bars.Select(b => b.Depth).Distinct().OrderBy(d => d))})");
            await Capture(Path.Combine(dir, "explore-level-bars.png"));

            // ---- a filter: the largest folder of the location
            var f = settings.ExploreFilter;
            string hidden = scan.GetPath(largest);
            int inside = -1;
            for (int i = 0; i < scan.Count && inside < 0; i++)
                if ((scan.Flags[i] & NodeFlags.Exists) != 0 && !scan.IsDir(i) && scan.Parent[i] == largest) inside = i;
            f.HideFolders = hidden;
            var sw = Stopwatch.StartNew();
            scope.FiltersChanged();
            await Idle();
            long shown = sw.ElapsedMilliseconds;
            var view = scope.Tree;
            var rows = explore.TreeList.Items.OfType<TreeRow>().ToList();
            Note(view != scan && view.Source == scan && AppState.I.Tree == scan && scan.MetricOf(root) > 0 &&
                 (scan.Flags[largest] & NodeFlags.Exists) != 0, "Explore shows a view; every other page keeps the whole scan");
            Note(view.MetricOf(root) == scan.MetricOf(root) - scan.MetricOf(largest) && view.Files[root] == scan.Files[root] - scan.Files[largest] &&
                 view.FilteredFiles == scan.Files[largest],
                $"the location adds up without {hidden} ({Format.Bytes(view.MetricOf(root))} of {Format.Bytes(scan.MetricOf(root))}, {view.FilteredFiles:N0} files hidden)");
            Note(rows.Count > 0 && rows.All(r => r.Node != largest), $"the folder list leaves it out ({rows.Count:N0} rows)");
            string chip = explore.FilterChipText;
            Note(chip != null && chip.StartsWith("Filters hide", StringComparison.Ordinal), "the footer says what the filters hide: " + chip);
            if (inside >= 0)
            {
                int before = AppState.I.Selected;
                AppState.I.Select(inside);
                await Idle();
                Note(scope.Selected == root && AppState.I.Selected == inside, "an item picked inside it shows as the folder above it");
                AppState.I.Select(before);
            }
            await Capture(Path.Combine(dir, "explore-filtered.png"));

            // how long the view takes to make: the rules, then the totals, five times on this scan
            var ruleTimes = new List<double>();
            var viewTimes = new List<double>();
            for (int run = 0; run < 5; run++)
            {
                var t = Stopwatch.StartNew();
                var result = f.Evaluate(scan);
                double rules = t.Elapsed.TotalMilliseconds;
                scan.WithHidden(result.Hide);
                ruleTimes.Add(rules);
                viewTimes.Add(t.Elapsed.TotalMilliseconds - rules);
            }
            double Median(List<double> v) => v.OrderBy(x => x).ElementAt(v.Count / 2);
            lines.Add($"view of {scan.Count:N0} entries, one folder by its path: rules {Median(ruleTimes):0.0} ms, totals {Median(viewTimes):0.0} ms (median of 5); shown with Explore drawn again in {shown:N0} ms");
            // names, sizes and attributes: every entry is looked at
            var named = new ItemFilter { HideFolders = "Temp; *cache*", HideFiles = "*.log; *.tmp; *.mui", SizeValue = 4, SizeUnit = 1, HideHidden = true };
            ruleTimes.Clear();
            viewTimes.Clear();
            int namedFiles = 0;
            for (int run = 0; run < 5; run++)
            {
                var t = Stopwatch.StartNew();
                var result = named.Evaluate(scan);
                double rules = t.Elapsed.TotalMilliseconds;
                namedFiles = scan.WithHidden(result.Hide).FilteredFiles;
                ruleTimes.Add(rules);
                viewTimes.Add(t.Elapsed.TotalMilliseconds - rules);
            }
            lines.Add($"view of {scan.Count:N0} entries, five name patterns, a size and hidden items ({namedFiles:N0} files hidden): rules {Median(ruleTimes):0.0} ms, totals {Median(viewTimes):0.0} ms (median of 5)");

            f.Paused = true;
            scope.FiltersChanged();
            await Idle();
            Note(scope.Tree == scan && explore.FilterChipText == "Filters paused" &&
                 explore.TreeList.Items.OfType<TreeRow>().Any(r => r.Node == largest), "paused, Explore shows the whole scan again");
            f.Paused = false;
            scope.FiltersChanged();
            await Idle();
            Note(scope.Tree != scan && scope.Tree.FilteredFiles == scan.Files[largest], "resumed, the filter is back");

            // ---- the treemap's light
            var kindBefore = settings.Chart;
            explore.ShowChart(ChartKind.Treemap);
            settings.TreemapLight.SetPad(settings.Treemap.Gradient, 0.7, -0.7);
            settings.TreemapLight.Brightness = 115;
            settings.TreemapLight.Grid = true;
            settings.TreemapLight.GridColour = 0xFF000000;
            explore.TreemapAppearanceChanged();
            await Idle();
            await Capture(Path.Combine(dir, "explore-light.png"));
            settings.TreemapLight.Reset();
            explore.TreemapAppearanceChanged();
            explore.ShowChart(kindBefore);

            // ---- all back as it was
            f.Clear();
            scope.FiltersChanged();
            settings.Bars = BarColoring.Accent;
            ShareBars.Repaint(explore);
            await Idle();
            Note(scope.Tree == scan && explore.FilterChipText == null &&
                 explore.TreeList.Items.OfType<TreeRow>().Any(r => r.Node == largest), "cleared, Explore shows the whole scan");
            var exclusions = settings.Exclusions;
            var menu = explore.TreemapMenu(largest, new Point());
            var ignore = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Add to ignore list"));
            ignore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Idle();
            Note(settings.Exclusions.Hides(hidden) && AppState.I.Tree.FindByPath(hidden) < 0 &&
                scope.Tree == AppState.I.Tree && scope.Tree.Files[root] == scan.Files[root] - scan.Files[largest],
                "the chart menu removes the folder and its contents from shared results");
            ShowView("settings");
            var preferences = GetView<SettingsView>("settings");
            preferences.ShowCategory("ignore");
            await Idle();
            var paths = Descendants<ListBox>(preferences.Scroller).Single(l => l.IsVisible);
            paths.SelectedItem = hidden;
            await Task.Delay(150); // let the page finish fading in for the picture
            await Capture(Path.Combine(dir, "settings-ignore-selected.png"));
            Descendants<Button>(preferences.Scroller).Single(b => Equals(b.Content, "Remove selected"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Note(!settings.Exclusions.Hides(hidden) && AppState.I.Tree == scan && scan.FindByPath(hidden) == largest,
                "removing the path in Settings restores the same scan without reading the disk");
            var input = Descendants<TextBox>(preferences.Scroller).Single(box => box.IsVisible);
            var add = Descendants<Button>(preferences.Scroller).Single(b => Equals(b.Content, "Add path"));
            input.Text = "\"" + hidden + "\"";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            input.Text = hidden.ToUpperInvariant();
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Note(paths.Items.Count == 1 && settings.Exclusions.Hides(hidden) && AppState.I.Tree.FindByPath(hidden) < 0,
                "pasting a quoted path in Settings hides it once, including when typed again in another case");
            SetExclusions(exclusions);
            ShowView("explore");
            await Idle();
            File.WriteAllText(Path.Combine(dir, "explore-options.txt"),
                string.Join(Environment.NewLine, lines) + Environment.NewLine + (passed ? "EXPLORE OPTIONS PASSED" : "EXPLORE OPTIONS FAILED"));
        }
    }
}
#endif
