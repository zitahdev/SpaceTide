using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        /// <summary>Shows the Explore filters on this page (Explore's filter button): the section, at its filters.</summary>
        internal void ShowExploreFilters() => ShowCard("explore", "Filters");

        DispatcherTimer _filterTimer;
        TextBlock _filterState;
        Button _clearFilters;

        /// <summary>
        /// Folder list, drive details and filters affect Explore only. The other pages keep the full scan.
        /// </summary>
        void AddExploreSettings(Panel page)
        {
            var f = S.ExploreFilter;

            Action updateSample = null;
            void BarsChanged(bool save = true)
            {
                updateSample?.Invoke();
                ShareBars.Repaint(_main.GetView<ExploreView>("explore").TreeList);
                if (save) S.Save();
            }

            // ---- Size proportion bars
            var levels = new WrapPanel { MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center };
            void PaintLevels()
            {
                for (int i = 0; i < levels.Children.Count; i++)
                {
                    var button = (Button)levels.Children[i];
                    ((Border)button.Content).Background = new SolidColorBrush(Visuals.FromArgb(S.BarLevels[i]));
                    string label = $"{ShareBars.LevelName(i)}  #{S.BarLevels[i] & 0xFFFFFF:X6}";
                    button.ToolTip = label;
                    AutomationProperties.SetName(button, label);
                }
            }
            for (int i = 0; i < ShareBars.LevelCount; i++)
            {
                int level = i;
                var chip = new LayoutBorder(3) { Width = 23, Height = 18 };
                var button = new Button { Width = 31, Height = 30, Padding = new Thickness(3), Margin = new Thickness(1), Content = chip };
                button.Click += (s, e) =>
                {
                    var dialog = new ColourDialog { Colour = S.BarLevels[level] };
                    if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                    ShareBars.SetLevel(level, dialog.Colour);
                    PaintLevels();
                    BarsChanged();
                };
                levels.Children.Add(button);
            }
            PaintLevels();
            var resetLevels = V.Button(Words.Get("Reset"), (s, e) =>
            {
                ShareBars.ResetLevels();
                PaintLevels();
                BarsChanged();
            });
            AutomationProperties.SetName(resetLevels, Words.Get("Reset level colors"));
            var levelRow = Pair(levels, resetLevels);
            levelRow.IsEnabled = S.Bars == BarColoring.Levels;
            var bars = Choice("bars", S.Bars, v =>
            {
                S.Bars = v;
                levelRow.IsEnabled = v == BarColoring.Levels;
                BarsChanged(false);   // the choice saves by itself
            }, (S.WindowsTheme ? Words.Get("Theme colors") : Words.Get("Accent color"), BarColoring.Accent), (Words.Get("By folder level"), BarColoring.Levels));

            // ---- filters
            var folders = FilterBox("explore-hide-folders", "Folder names or paths", f.HideFolders, v => f.HideFolders = v);
            var files = FilterBox("explore-hide-files", "File names to hide", f.HideFiles, v => f.HideFiles = v);
            var only = FilterBox("explore-only-files", "File names to show", f.OnlyFiles, v => f.OnlyFiles = v);
            var patternBoxes = new[] { folders, files, only };
            foreach (var box in patternBoxes)
                box.FilterChanged += (s, e) =>
                {
                    if (f.Regex == box.RegexEnabled) return;
                    f.Regex = box.RegexEnabled;
                    foreach (var other in patternBoxes)
                        other.RegexEnabled = f.Regex;
                    FiltersChanged(false);
                };

            var sizeValue = NumberBox("explore-hide-size", "Size", f.SizeValue > 0 ? f.SizeValue.ToString("0.###", CultureInfo.CurrentCulture) : "", text =>
            {
                f.SizeValue = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && v > 0 && v < 1e15 ? v : 0;
            });
            var size = new StackPanel { Orientation = Orientation.Horizontal };
            size.Children.Add(V.Segments("settings-explore-size-side", f.SizeLarger, v => { f.SizeLarger = v; FiltersChanged(false); },
                (Words.Get("Smaller than"), false), (Words.Get("Larger than"), true)));
            sizeValue.Margin = V.Space(left: 8, right: 8);
            size.Children.Add(sizeValue);
            size.Children.Add(V.Segments("settings-explore-size-unit", f.SizeUnit, v => { f.SizeUnit = v; FiltersChanged(false); },
                ("KB", 1), ("MB", 2), ("GB", 3)));

            var ageValue = NumberBox("explore-hide-age", "Days", f.AgeDays > 0 ? f.AgeDays.ToString(CultureInfo.CurrentCulture) : "", text =>
            {
                f.AgeDays = int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int v) && v > 0 ? Math.Min(v, 36500) : 0;
            });
            var age = new StackPanel { Orientation = Orientation.Horizontal };
            age.Children.Add(V.Segments("settings-explore-age-side", f.AgeNewer, v => { f.AgeNewer = v; FiltersChanged(false); },
                (Words.Get("Older than"), false), (Words.Get("Newer than"), true)));
            ageValue.Margin = V.Space(left: 8, right: 8);
            age.Children.Add(ageValue);
            var days = V.Text("days");
            days.VerticalAlignment = VerticalAlignment.Center;
            age.Children.Add(days);

            _filterState = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 260, VerticalAlignment = VerticalAlignment.Center,
                Style = V.StyleOf("Caption") };
            var clear = _clearFilters = V.Button(Words.Get("Clear filters"), (s, e) =>
            {
                f.Clear();
                FiltersChanged(false);
                Build();
            });
            ShowFilterState();

            page.Children.Add(Section("IcFolderOpen", "Folder list", () => FolderSample(out updateSample),
                Row("Compare bars with", "Choose Both to show the share of the location in front and the share of the parent folder behind it.",
                    Choice("bar-comparison", S.CompareBars, v =>
                    {
                        S.CompareBars = v;
                        BarsChanged(false);
                    }, (Words.Get("Both"), BarComparison.Both), (Words.Get("Location"), BarComparison.Location), (Words.Get("Parent folder"), BarComparison.Parent))),
                Row("Bold large folders", "Emphasize folders at or above this share of the location, using the current size or file count.",
                    Choice("bold-folders", S.BoldFolderPercent, v =>
                    {
                        S.BoldFolderPercent = v;
                        updateSample?.Invoke();
                        _main.GetView<ExploreView>("explore").RefreshFolderNames();
                    }, (Words.Get("Off"), 0), ("5%", 5), ("10%", 10), ("25%", 25), ("50%", 50))),
                Row("Bar color", "Use one color or a separate color for each folder level.", bars),
                Row("Level colors", "Choose By folder level to edit the swatches. The first color represents the top folder.", levelRow),
                Row("Hide empty folders", "Skip empty folders in the list.",
                    Toggle(S.HideEmptyFolders, v => _main.GetView<ExploreView>("explore").SetHideEmptyFolders(v)))));
            page.Children.Add(Section("IcDrive", "Drive details",
                Row("Show free space", "Include available space in the size and percentages of each whole drive when showing size on disk.",
                    Toggle(S.TreeFreeSpace, v => _main.GetView<ExploreView>("explore").SetTreeDetails(free: v))),
                Row("Show unaccounted space", "Show used space outside the scanned files, such as restore points. Applies to whole drives by size on disk.",
                    Toggle(S.TreeUnaccounted, v => _main.GetView<ExploreView>("explore").SetTreeDetails(unaccounted: v))),
                Row("Show hard links", "Mark files with several names and list their paths together. Space is counted once.",
                    Toggle(S.TreeHardLinks, v => _main.GetView<ExploreView>("explore").SetTreeDetails(links: v)))));
            page.Children.Add(Section("IcSearch", "Filters",
                Row("Hidden folders", "Leave folders with these names, and everything in them, out of Explore. A full path hides one folder. Separate patterns with semicolons.", folders),
                Row("Hidden files", "Leave out files with these names. In wildcard mode, use * for any text and ? for one character.", files),
                More("explore-filters", "More filters", f.Regex || f.OnlyFiles.Trim().Length > 0 || f.SizeValue > 0 || f.AgeDays > 0 || f.HideHidden || f.HideSystem || f.Paused,
                    Row("Only files named", "Show only files with these names. Leave empty to show all files.", only),
                    Row("Hide files by size", "Leave out files below or above a size. Leave the size empty to show all sizes.", size),
                    Row("Hide files by age", "Leave out files changed before or within a number of days. Leave it empty to show all.", age),
                    Row("Hide hidden items", "Leave out files and folders that Windows marks as hidden.",
                        Toggle(f.HideHidden, v => { f.HideHidden = v; FiltersChanged(false, false); })),
                    Row("Hide system items", "Leave out files and folders that Windows marks as system files.",
                        Toggle(f.HideSystem, v => { f.HideSystem = v; FiltersChanged(false, false); })),
                    Row("Pause filters", "Show everything in Explore for now and keep the filters for later.",
                        Toggle(f.Paused, v => { f.Paused = v; FiltersChanged(false, false); }))),
                Row("Filter results", "Filters change only what Explore shows. Other pages and the scan keep every file.",
                    Pair(_filterState, clear))));
        }

        /// <summary>A box of patterns, applied a moment after typing stops.</summary>
        SearchBox FilterBox(string id, string hint, string text, Action<string> set)
        {
            var box = new SearchBox
            {
                Input = SearchBox.PatternInput.List, Text = text, Tag = hint, Width = 270, ShowSearchTools = false, RegexEnabled = S.ExploreFilter.Regex,
                RegexToolTip = "Use regular expressions in all three Explore pattern fields. Separate patterns with semicolons."
            };
            AutomationProperties.SetAutomationId(box, "settings-" + id);
            AutomationProperties.SetName(box, hint);
            box.TextChanged += (s, e) =>
            {
                set(box.Text);
                FiltersChanged(true);
            };
            return box;
        }

        TextBox NumberBox(string id, string hint, string text, Action<string> set)
        {
            var box = new TextBox { Text = text, Tag = hint, Width = 70, MinHeight = 35 };
            AutomationProperties.SetAutomationId(box, "settings-" + id);
            box.TextChanged += (s, e) =>
            {
                set(box.Text.Trim());
                FiltersChanged(true);
            };
            return box;
        }

        /// <summary>
        /// The filters changed: Explore shows its view again (made anew on all cores) and the change is saved.  Typing
        /// waits until it stops for a moment, so a name is not filtered letter by letter.
        /// </summary>
        void FiltersChanged(bool typing, bool save = true)
        {
            if (typing)
            {
                if (_filterTimer == null)
                {
                    _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                    _filterTimer.Tick += (s, e) => { _filterTimer.Stop(); FiltersChanged(false); };
                }
                _filterTimer.Stop();
                _filterTimer.Start();
                return;
            }
            _filterTimer?.Stop();
            if (save) S.Save();   // a toggle or a choice saves by itself
            ExploreScope.I.FiltersChanged();
            ShowFilterState();
        }

        void ShowFilterState()
        {
            if (_filterState == null) return;
            var f = S.ExploreFilter;
            string problem = f.Problem();
            var tree = AppState.I.Tree;
            string text;
            if (problem != null) text = problem;
            else if (f.RuleCount == 0) text = Words.Get("No filters are on.");
            else if (f.Paused) text = Words.Get("Paused. Explore shows everything.");
            else if (tree == null) text = Words.Get("Applies to the next scan you open.");
            else if (tree.LiveSession != null) text = Words.Get("Applies when the scan finishes.");
            else
            {
                var view = ExploreScope.I.Tree;
                text = view.FilteredFiles == 0 ? Words.Get("Nothing in this scan matches.") :
                    $"{view.FilteredFiles:N0} {(view.FilteredFiles == 1 ? "file" : "files")} hidden ({Format.Bytes(view.FilteredBytes)}).";
            }
            _filterState.Text = text;
            if (_clearFilters != null) _clearFilters.IsEnabled = f.RuleCount > 0;
            if (problem != null) _filterState.Foreground = V.Res("DangerBrush");
            else _filterState.ClearValue(TextBlock.ForegroundProperty);
        }
    }
}
