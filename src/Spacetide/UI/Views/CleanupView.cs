using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Cleanup;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Clean-ups of caches and temporary data, plus guided hand-offs to Windows' own tools.  Each item can be cleaned
    /// on its own, or selected and cleaned together with other rows ("Clean selected").
    /// </summary>
    public sealed class CleanupView : UserControl, IActivatable, IDetachable, IThemeAware
    {
        /// <summary>Stops the build-folders panel listening to the scan (the page is being replaced).</summary>
        public void Detach() => _dev?.Detach();

        /// <summary>The bar of what can be cleaned takes the palette of the new theme.</summary>
        public void ThemeChanged() => UpdateTotal();

        sealed class RowUi
        {
            public CleanupItem Item;
            public TextBlock Size;
            public TextBlock Note;
            public Button Action;
            public string Group => Item.Group;
            public FrameworkElement Content { get; set; }
            public bool Pick;
            /// <summary>An app that uses these files was running when the item was measured.  Kept, because asking
            /// Windows lists every process, and the selection is worked out for every row each time a size comes in.</summary>
            public bool Blocked;
        }

        readonly MainWindow _main;
        readonly StackPanel _groups = new StackPanel();
        readonly ListBox _cleanupRows = new ListBox { SelectionMode = SelectionMode.Extended };
        readonly DockPanel _cleanupActions = new DockPanel { Margin = V.Space(top: 12) };
        readonly TextBlock _total;
        readonly Button _cleanAll;
        readonly Button _measureAgain;
        readonly TextBlock _selection = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        /// <summary>Only an explicit choice selects a category for bulk cleanup.</summary>
        readonly HashSet<CleanupItem> _picks = new HashSet<CleanupItem>();
        bool _settingPicks;
        List<CleanupItem> _items;
        readonly List<RowUi> _rows = new List<RowUi>();
        bool _measuring, _measurementStopped;
        DateTime _measuredAt = DateTime.MinValue;
        readonly DevFoldersPanel _dev;
        readonly StackPanel _mix = new StackPanel { Margin = V.Space(top: 14) };
        readonly Grid _mixBar = new Grid { Height = 12, Margin = V.Space(bottom: 10) };
        readonly WrapPanel _mixLegend = new WrapPanel();
        readonly Dictionary<string, FrameworkElement> _headings = new Dictionary<string, FrameworkElement>();
        static readonly string[] Groups = { "Windows", "Browsers", "Apps", "Developers", "Bigger wins" };

        public bool DevReady => _dev.IsReady;
#if TESTS
        internal Task SetProjectSource(string path) => _dev.SetSource(path);
#endif
#if TESTS   // the developer copy only: tests and screenshots use it
        public void ScrollToDev() => _dev.BringIntoView();

        /// <summary>Screenshots of the made-up drive: no app counts as running (their names would be this PC's).</summary>
        internal static bool NothingRunningForScreenshots;
#endif

        public CleanupView(MainWindow main)
        {
            _main = main;
            _dev = new DevFoldersPanel(main, this);
            var page = new StackPanel();
            page.Children.Add(V.Text(Words.Get("Free up space"), "H1"));
            var sub = V.Text(Words.Get("Review temporary files and caches for this Windows installation."), "Sub");
            sub.Margin = V.Space(top: 4, bottom: 16);
            page.Children.Add(sub);

            var hero = new Border { Style = V.StyleOf("Card"), Background = Theme.Live("HeroGradient"), Padding = V.Space(22, 18, 22, 16) };
            var hg = new Grid();
            hg.ColumnDefinitions.Add(new ColumnDefinition());
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            hg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var hs = new StackPanel();
            hs.Children.Add(V.Text(Words.Get("SUGGESTED CLEANUP ESTIMATE"), "Label"));
            _total = V.Text(Words.Get("Measuring..."), size: 30, weight: FontWeights.SemiBold);
            _total.Margin = V.Space(top: 4);
            hs.Children.Add(_total);
            hg.Children.Add(hs);
            var hb = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _measureAgain = V.Button(Words.Get("Measure again"), (s, e) => Measure(force: true), "Quiet", "IcRefresh");
            hb.Children.Add(_measureAgain);
            _cleanAll = V.Button(Words.Get("Clean selected"), (s, e) => CleanSelected(), "Primary", "IcBroom");
            _cleanAll.ToolTip = Words.Get("Clean the selected items together");
            _cleanAll.Margin = V.Space(left: 10);
            _cleanAll.Visibility = Visibility.Hidden;
            Grid.SetColumn(hb, 1);
            hg.Children.Add(hb);

            // what the cleanable space is made of - the same strip as on Overview
            _mix.Children.Add(_mixBar);
            _mix.Children.Add(_mixLegend);
            // Selection controls stay with the cleanup rows they affect.
            _selection.Style = V.StyleOf("Caption");
            _selection.TextTrimming = TextTrimming.CharacterEllipsis;
            _selection.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _selection });
            var allSafe = V.Button(Words.Get("Select suggested"), (s, e) => SetPicks(r => IsSafe(r.Item)), "LinkButton");
            allSafe.Margin = V.Space(left: 14);
            allSafe.VerticalAlignment = VerticalAlignment.Center;
            var none = V.Button(Words.Get("Select none"), (s, e) => SetPicks(r => false), "LinkButton");
            none.Margin = V.Space(left: 12);
            none.VerticalAlignment = VerticalAlignment.Center;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(allSafe);
            actions.Children.Add(none);
            actions.Children.Add(_cleanAll);
            DockPanel.SetDock(actions, Dock.Right);
            _cleanupActions.Children.Add(actions);
            _cleanupActions.Children.Add(_selection);
            if (!Elevation.IsAdministrator)
            {
                var hint = V.Text(Words.Get("Run SpaceTide as administrator to include items marked ADMIN in the cleanup estimate."), "Caption");
                hint.Margin = V.Space(top: 2);
                _mix.Children.Add(hint);
            }
            Grid.SetRow(_mix, 1);
            Grid.SetColumnSpan(_mix, 2);
            hg.Children.Add(_mix);
            hero.Child = hg;
            ConfigureCleanupList();
            page.Children.Add(Controls.SectionGrid.Create("clean", "Cleanup options|Cleanup results", 0, hero, _groups));
            Content = V.Page(page, V.WidePage);
        }

        internal void ExclusionsChanged()
        {
            _measuredAt = DateTime.MinValue;
            if (IsVisible)
            {
                Measure(force: true);
                _dev.Refresh(force: true);
            }
        }

        public void Activated()
        {
            if (_items == null) Build();
            if ((DateTime.Now - _measuredAt).TotalSeconds > 30) Measure(force: false);
            _dev.Refresh();
        }

        void Build()
        {
#if TESTS
            if (NothingRunningForScreenshots) _items = Cli.DemoTree.Cleanup(AppState.I.Tree);
            else
#endif
                _items = CleanupCatalog.Build();
            _groups.Children.Clear();
            _rows.Clear();
            _headings.Clear();
            foreach (var group in Groups.Where(group => group != "Bigger wins"))
            {
                bool first = true;
                foreach (var item in _items.Where(i => i.Group == group))
                {
                    var row = Row(item);
                    if (!first) _rows[_rows.Count - 1].Content = new Border { BorderBrush = V.Res("Line"), BorderThickness = V.Space(top: 1), Child = row };
                    first = false;
                }
            }
            var view = new ListCollectionView(_rows.ToList());
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RowUi.Group)));
            _cleanupRows.ItemsSource = view;
            _groups.Children.Add(_cleanupRows);
            _groups.Children.Add(_cleanupActions);
            _groups.Children.Add(_dev);
            var windowsTools = _items.Where(i => i.Group == "Bigger wins").ToList();
            if (windowsTools.Count > 0)
            {
                var h = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(2, 24, 0, 10) };
                h.Children.Add(V.Text(Words.Get("Bigger wins"), "H2"));
                var by = V.Text(Words.Get("done by Windows' own tools"), "Caption");
                by.Margin = V.Space(left: 10, top: 8);
                h.Children.Add(by);
                _groups.Children.Add(h);
                var card = new Border { Style = V.StyleOf("Card"), Padding = new Thickness(0) };
                var list = new StackPanel();
                for (int i = 0; i < windowsTools.Count; i++)
                {
                    if (i > 0) list.Children.Add(new Border { Height = 1, Background = V.Res("Line"), Margin = V.Space(left: 16, right: 16) });
                    list.Children.Add(Row(windowsTools[i]));
                }
                card.Child = list;
                _groups.Children.Add(card);
            }
        }

        void ConfigureCleanupList()
        {
            ScrollViewer.SetVerticalScrollBarVisibility(_cleanupRows, ScrollBarVisibility.Disabled);
            var groups = new FrameworkElementFactory(typeof(StackPanel));
            var heading = new FrameworkElementFactory(typeof(TextBlock));
            heading.SetValue(FrameworkElement.StyleProperty, V.StyleOf("H2"));
            heading.SetValue(FrameworkElement.MarginProperty, V.Space(2, 24, 0, 10));
            heading.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            heading.AddHandler(LoadedEvent, new RoutedEventHandler((s, e) =>
            {
                var label = (TextBlock)s;
                _headings[label.Text] = label;
            }));
            groups.AppendChild(heading);
            var card = new FrameworkElementFactory(typeof(Border));
            card.SetValue(FrameworkElement.StyleProperty, V.StyleOf("Card"));
            card.SetValue(Border.PaddingProperty, new Thickness(0));
            card.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            groups.AppendChild(card);
            var container = new Style(typeof(GroupItem));
            container.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(GroupItem)) { VisualTree = groups }));
            _cleanupRows.GroupStyle.Add(new GroupStyle { ContainerStyle = container });
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetBinding(ContentPresenter.ContentProperty, new Binding(nameof(RowUi.Content)));
            _cleanupRows.ItemTemplate = new DataTemplate { VisualTree = content };
            _cleanupRows.SelectionChanged += (s, e) =>
            {
                if (_settingPicks || !ReferenceEquals(e.OriginalSource, _cleanupRows)) return;
                foreach (RowUi row in e.RemovedItems) _picks.Remove(row.Item);
                _settingPicks = true;
                try
                {
                    foreach (RowUi row in e.AddedItems)
                        if (CanPick(row)) _picks.Add(row.Item);
                        else _cleanupRows.SelectedItems.Remove(row);
                }
                finally { _settingPicks = false; }
                UpdateTotal();
            };
        }

        FrameworkElement Row(CleanupItem item)
        {
            var g = new Grid { Margin = V.Space(10, 12, 16, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            bool pick = item.Action == CleanupAction.CleanFolders || item.Action == CleanupAction.EmptyRecycleBin;
            if (item.PreviewTempFiles)
                g.ToolTip = Words.Get("Selecting this row includes the entire Temp location. Use Choose folders to select specific folders.");
            var ic = new LayoutBorder(9) { Width = 32, Height = 32, Background = V.Res("Elevated"), VerticalAlignment = VerticalAlignment.Center };
            ic.Child = V.Icon(item.Icon, 15, V.Res("AccentHover"));
            g.Children.Add(ic);
            var mid = new StackPanel { Margin = V.Space(left: 4, right: 12) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(V.Text(item.Title, weight: FontWeights.SemiBold));
            // Safe is the normal case and needs no badge; only the exceptions are marked.
            if (item.Risk == Risk.Review)
            {
                var review = V.Chip("REVIEW", V.Res("WarningSoft"), V.Res("Warning"));
                review.ToolTip = Words.Get("Review what will be removed.");
                titleRow.Children.Add(WithLeft(review, 8));
            }
            if (item.NeedsAdmin && !Elevation.IsAdministrator)
            {
                var admin = V.Chip("ADMIN", V.Res("AccentSoft"), V.Res("AccentHover"));
                admin.ToolTip = Words.Get("Needs administrator rights.");
                titleRow.Children.Add(WithLeft(admin, 8));
            }
            var heading = new WrapPanel();
            titleRow.Margin = V.Space(right: 12);
            heading.Children.Add(titleRow);
            var note = new TextBlock { Style = V.StyleOf("Sub"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                Foreground = V.Res("Warning"), Visibility = Visibility.Collapsed };
            heading.Children.Add(note);
            mid.Children.Add(heading);
            string description = item.MinAge > TimeSpan.Zero ? AgeRule(item) + " " + item.Description : item.Description;
            var desc = new TextBlock { Text = description, Style = V.StyleOf("Sub"), TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = V.Space(top: 3) };
            mid.Children.Add(desc);
            if (item.Action == CleanupAction.CleanFolders)
            {
                if (item.Folders.Count == 1)
                {
                    string path = item.Folders[0];
                    var text = new TextBlock { Text = path, Style = V.StyleOf("Caption"), TextWrapping = TextWrapping.Wrap,
                        Margin = V.Space(top: 3), ContextMenu = new ContextMenu() };
                    PathCopy.Add(text.ContextMenu, text, () => new[] { path }, shortcuts: false);
                    mid.Children.Add(text);
                    if (item.Risk == Risk.Review)
                        AddPathLink(mid, "Open folder in File Explorer", () => ShellOps.OpenFolder(path.TrimEnd('\\')));
                }
                else
                    AddPathLink(mid, $"View {item.Folders.Count:N0} paths", () =>
                        Dialogs.Info(Window.GetWindow(this), item.Title, CleanupScope(item), review: true));
            }
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var size = V.Text("...", size: 16, weight: FontWeights.SemiBold);
            size.HorizontalAlignment = HorizontalAlignment.Right;
            size.VerticalAlignment = VerticalAlignment.Center;
            size.Margin = V.Space(right: 16, bottom: 2);
            Grid.SetColumn(size, 2);
            g.Children.Add(size);
            // on every row, so quiet: the one loud button on this page is "Clean selected"
            var btn = new Button
            {
                Content = item.ActionLabel,
                Style = V.StyleOf("Quiet"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = item.PreviewTempFiles || !pick,
            };
            var row = new RowUi { Item = item, Size = size, Note = note, Action = btn, Pick = pick, Content = g };
            btn.Click += (s, e) => Act(row);
            Grid.SetColumn(btn, 3);
            g.Children.Add(btn);
            _rows.Add(row);
            return g;
        }

        static FrameworkElement WithLeft(FrameworkElement e, double left)
        {
            e.Margin = new Thickness(left, 0, 0, 0);
            return e;
        }

        static void AddPathLink(Panel row, string label, Action click)
        {
            var link = V.Button(label, (s, e) => click(), "LinkButton");
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.Margin = V.Space(top: 3, right: 14);
            row.Children.Add(link);
        }

        static string AgeRule(CleanupItem item) => $"Only files created and last changed at least {item.MinAge.TotalHours:0.##} hours ago qualify.";

        static string CleanupScope(CleanupItem item)
        {
            var lines = item.Folders.ToList();
            lines.Add(string.IsNullOrEmpty(item.FilePattern)
                ? "Includes files in subfolders. Old, empty subfolders may also be removed."
                : $"Only files matching {item.FilePattern} in the listed folders are included.");
            if (item.MinAge > TimeSpan.Zero)
                lines.Add(AgeRule(item));
            if (item.ExcludeDirs != null)
                lines.Add("Excluded subfolders are named " + string.Join(", ", item.ExcludeDirs) + ".");
            return string.Join("\n", lines);
        }

        static string ConfirmationDetails(CleanupItem item, bool showDescription = false)
        {
            if (item.Action == CleanupAction.EmptyRecycleBin)
                return $"{item.Title} ({Format.Bytes(item.Bytes)} in {item.Files:N0} items)\nAll drives";
            string description = showDescription || item.Risk == Risk.Review ? item.Description + "\n" : "";
            return $"{item.Title} (about {Format.Bytes(item.Bytes)} in {item.Files:N0} files)\n{description}{CleanupScope(item)}";
        }

        async void Measure(bool force)
        {
            if (_measuring || _items == null || (_measurementStopped && !force)) return;
            _measurementStopped = false;
#if TESTS
            if (NothingRunningForScreenshots)
            {
                foreach (var row in _rows) ShowRow(row);
                return;
            }
#endif
            using var loading = Loading.Begin(this, Words.Get("Measuring cleanup items"), report: false);
            using var stop = new CancellationTokenSource();
            var pause = new WorkPause();
            int measured = 0;
            using var turn = _main.ScheduleWork("clean", Words.Get("Measure cleanup items"), stop.Token, "clean");
            void Report() => _main.ShowToolActivity(this, "clean", $"Measuring cleanup items ({measured:N0} of {_rows.Count:N0})", stop.Cancel,
                stop.IsCancellationRequested, pause: pause);
            using var stopping = stop.Token.Register(Report);
            using var button = new Controls.RunningButton(_measureAgain, stop, Words.Get("Stop"));
            _measuring = true;
            _total.Text = turn.Waiting ? Words.Get("Measurement queued") : Words.Get("Measuring...");
            var tree = AppState.I.Tree;
            foreach (var r in _rows) r.Size.Text = "...";
            using var history = new ScanHistory.BackgroundRun(Words.Get("Measure cleanup items"), "This PC");
            async Task MeasureItem(RowUi row)
            {
                await Task.Run(() => WorkPause.Run(pause, () => CleanupCatalog.Measure(row.Item, tree, stop.Token)), stop.Token);
                measured++;
                ShowRow(row);
                Report();
            }
            try
            {
                if (!await turn.Ready) throw new OperationCanceledException();
                Report();
                _total.Text = Words.Get("Measuring...");
                await Task.WhenAll(_rows.Select(MeasureItem));
                _measuredAt = DateTime.Now;
                await history.FinishAsync("Completed", $"{measured:N0} cleanup items measured.");
            }
            catch (OperationCanceledException)
            {
                _measurementStopped = true;
                await history.FinishAsync("Stopped", $"{measured:N0} of {_rows.Count:N0} items measured.");
            }
            catch (Exception ex) { await history.FinishAsync("Failed", ex.Message); }
            finally
            {
                _main.ShowToolActivity(this, "clean", null);
                _measuring = false;
                _measureAgain.IsEnabled = true;
                foreach (var row in _rows.Where(r => r.Size.Text == "...")) ShowRow(row);
                UpdateTotal();
            }
        }

        void ShowRow(RowUi r)
        {
            var it = r.Item;
            r.Size.Text = it.Bytes < 0 ? "-" : it.Bytes == 0 ? "0 B" : (it.FixedEstimate > 0 && it.Bytes == it.FixedEstimate ? "~" : "") + Format.Bytes(it.Bytes);
            r.Size.Foreground = it.Bytes > (1L << 30) ? V.Res("Warning") : V.Res("Text");
            string note = it.Note;
            r.Blocked = it.Blocked;
#if TESTS
            if (NothingRunningForScreenshots) r.Blocked = false;
#endif
            if (string.IsNullOrEmpty(note) && r.Blocked) note = it.BlockingName + " is running - close it to clean its cache.";
            r.Note.Text = note ?? "";
            r.Note.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
            bool nothing = (it.Action == CleanupAction.CleanFolders || it.Action == CleanupAction.EmptyRecycleBin) && it.Bytes <= 0;
            r.Action.IsEnabled = it.PreviewTempFiles || !nothing;
            // nothing to clean and no reason to give: the button steps aside (its room kept, so the sizes stay in line);
            // with a reason - administrator rights, a program running - it stays, greyed, under the note that says why
            r.Action.Visibility = !it.PreviewTempFiles && nothing && string.IsNullOrEmpty(note) ? Visibility.Hidden : Visibility.Visible;
            ShowPick(r);
            UpdateTotal();
        }

        /// <summary>Included by the explicit Select suggested action.</summary>
        static bool IsSafe(CleanupItem i) => i.Action == CleanupAction.CleanFolders && i.Risk == Risk.Safe;

        static bool CanPick(RowUi r) => r.Pick && r.Item.Bytes > 0 && !r.Blocked && (!r.Item.NeedsAdmin || Elevation.IsAdministrator);

        void ShowPick(RowUi r)
        {
            if (!r.Pick) return;
            _settingPicks = true;
            try
            {
                if (!CanPick(r) || !_picks.Contains(r.Item)) _cleanupRows.SelectedItems.Remove(r);
                else if (!_cleanupRows.SelectedItems.Contains(r)) _cleanupRows.SelectedItems.Add(r);
            }
            finally { _settingPicks = false; }
        }

        void SetPicks(Func<RowUi, bool> pick)
        {
            _picks.Clear();
            foreach (var r in _rows)
                if (r.Pick && pick(r)) _picks.Add(r.Item);
            foreach (var r in _rows) ShowPick(r);
            UpdateTotal();
        }

        List<CleanupItem> Picked() => _rows.Where(r => CanPick(r) && _picks.Contains(r.Item)).Select(r => r.Item).ToList();

        IEnumerable<CleanupItem> SafeNow() => _items.Where(i =>
            i.Action == CleanupAction.CleanFolders && i.Risk == Risk.Safe && i.Bytes > 0 && (!i.NeedsAdmin || Elevation.IsAdministrator));

        void UpdateTotal()
        {
            if (_items == null) return;
            long total = SafeNow().Sum(i => i.Bytes);
            _total.Text = _measuring ? "Measuring... " + Format.Bytes(total) : Format.Bytes(total);
            var picked = Picked();
            long pickedBytes = picked.Sum(i => i.Bytes);
            _cleanAll.IsEnabled = !_measuring && pickedBytes > 0;
            ListSelection.ShowActions(_cleanAll, _cleanAll.IsEnabled);
            _selection.Text = picked.Count == 0 ? "Ctrl+click to select items or Shift+click for a range."
                : $"Selected: {picked.Count} {(picked.Count == 1 ? "item" : "items")}, {Format.Bytes(pickedBytes)}";
            // ticked, but in use by a running app: say so, or the selection looks smaller than the total for no reason
            var waiting = _rows.Where(r => r.Pick && r.Blocked && r.Item.Bytes > 0 && _picks.Contains(r.Item)).Select(r => r.Item).ToList();
            if (waiting.Count > 0)
                _selection.Text += $". Another {Format.Bytes(waiting.Sum(i => i.Bytes))} can be cleaned once {string.Join(" and ", waiting.Select(i => i.BlockingName).Distinct())} " +
                                   (waiting.Select(i => i.BlockingName).Distinct().Count() == 1 ? "is" : "are") + " closed";

            var parts = new List<(string Name, long Bytes, Brush Fill, Action Click)>();
            for (int k = 0; k < Groups.Length; k++)
            {
                string grp = Groups[k];
                long bytes = SafeNow().Where(i => i.Group == grp).Sum(i => i.Bytes);
                if (bytes <= 0) continue;
                var fill = new SolidColorBrush(Visuals.FromArgb(Visuals.PaletteColor(k)));
                fill.Freeze();
                parts.Add((grp, bytes, fill, () => { if (_headings.TryGetValue(grp, out var heading)) heading.BringIntoView(); }));
            }
            _mixBar.Visibility = _mixLegend.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            V.Composition(_mixBar, _mixLegend, parts);
        }

        async void Act(RowUi row)
        {
            var it = row.Item;
            var owner = Window.GetWindow(this);
            using var turn = it.Action == CleanupAction.CleanFolders || it.Action == CleanupAction.EmptyRecycleBin
                ? _main.ScheduleWork("clean", "Clean " + it.Title, operation: "clean-files", resource: MainWindow.WorkResource.FileChanges) : null;
            if (turn != null && !await turn.Ready) return;
            switch (it.Action)
            {
                case CleanupAction.CleanFolders:
                    if (it.PreviewTempFiles)
                    {
                        // Switching to individual folders disarms a previous whole-category pick.
                        _picks.Remove(it);
                        ShowPick(row);
                        UpdateTotal();
                        var selection = CleanupPreviewDialog.Show(owner, it);
                        if (selection == null) return;
                        await RunClean(new[] { it }, selection);
                        return;
                    }
                    if (it.Blocked)
                    {
                        Dialogs.Info(owner, "Close " + it.BlockingName + " first", it.BlockingName + " is running and is using these files. Close it completely, then clean again.");
                        return;
                    }
                    if (it.NeedsAdmin && !Elevation.IsAdministrator)
                    {
                        if (Dialogs.Confirm(owner, Words.Get("Administrator rights needed"), "Cleaning \"" + it.Title + "\" needs administrator rights. Restart SpaceTide as administrator?", Words.Get("Restart as administrator")))
                            _main.RequestElevation();
                        return;
                    }
                    if (!Dialogs.Confirm(owner, "Clean " + it.Title + "?",
                            $"Eligible files will be deleted permanently and bypass the Recycle Bin.\n\n{ConfirmationDetails(it, showDescription: true)}", Words.Get("Delete permanently"), danger: true, review: true))
                        return;
                    await RunClean(new[] { it });
                    break;
                case CleanupAction.EmptyRecycleBin:
                {
                    // counted now, not when the page was measured: the question names what is in the bin as it is asked,
                    // and asks again if more went into the bin while it was open
                    using (Loading.Begin(this, Words.Get("Checking the Recycle Bin"), delayBar: true))
                        await Task.Run(() => CleanupCatalog.Measure(it, null, CancellationToken.None));
                    while (true)
                    {
                        ShowRow(row);
                        long files = it.Files, bytes = it.Bytes;
                        if (!Dialogs.Confirm(owner, Words.Get("Empty the Recycle Bin?"), $"{files:N0} items ({Format.Bytes(bytes)}) on all drives will be deleted permanently.", Words.Get("Empty Recycle Bin"), danger: true, review: true))
                            return;
                        using (Loading.Begin(this, Words.Get("Checking the Recycle Bin"), delayBar: true))
                            await Task.Run(() => CleanupCatalog.Measure(it, null, CancellationToken.None));
                        if (!BinGrew(it, files, bytes)) break;
                    }
                    using var busy = _main.ShowBusy("clean", Words.Get("Emptying the Recycle Bin..."));
                    IntPtr hwnd = new WindowInteropHelper(owner).Handle;
                    bool emptied = await Task.Run(() => ShellOps.EmptyRecycleBin(hwnd));
                    busy.Dispose();
                    if (emptied)
                    {
                        using var binHistory = Actions.History("Cleanup");
                        binHistory.Record(FileHistory.Emptied, "Recycle Bin");
                        _main.Toast(Words.Get("Recycle Bin emptied"));
                    }
                    else _main.Toast(Words.Get("Could not empty the Recycle Bin"));
                    Remeasure(row);
                    break;
                }
                case CleanupAction.RunCommand:
                    if (it.CommandElevated && !Dialogs.Confirm(owner, it.Title, it.Description + "\n\nWindows will ask for administrator permission, and a console window shows the progress.", it.ActionLabel))
                        return;
                    string err = CleanupCatalog.RunCommand(it);
                    if (err != null && err != "Canceled.") Dialogs.Error(owner, it.Title, err);
                    else if (err == null) _main.Toast("Started: " + it.Title + " - rescan afterwards to see the result");
                    break;
                case CleanupAction.Open:
                    CleanupCatalog.Open(it);
                    break;
            }
        }

        async Task RunClean(IList<CleanupItem> items, CleanupRunner.FilePreview.FolderSelection selection = null)
        {
            // While it runs: which item is being cleaned, how far along it is, and a file that was just removed.
            using var history = Actions.History("Cleanup");
            var progress = new CleanupRunner.Progress { Removed = (path, size) => history.Record(FileHistory.Deleted, path, size) };
            var cts = new CancellationTokenSource();
            var pause = new WorkPause();
            long expected = Math.Max(1, selection?.Bytes ?? items.Sum(i => Math.Max(0L, i.Bytes)));
            string current = items[0].Title;
            int index = 0;
            using var busy = _main.ShowBusy("clean", "Cleaning " + current + "...", () => cts.Cancel(), pause: pause);
            busy.Update(null, 0, "Listing what can go...");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            timer.Tick += (s, e) =>
            {
                long handled = Interlocked.Read(ref progress.Handled);
                string file = progress.Current;
                string step = items.Count > 1 ? $"Cleaning {current} ({index + 1} of {items.Count})..." : "Cleaning " + current + "...";
                busy.Update(cts.IsCancellationRequested ? null : step, Math.Min(1, handled / (double)expected),
                    $"{Interlocked.Read(ref progress.Files):N0} files removed, {Format.Bytes(Interlocked.Read(ref progress.Bytes))} freed" +
                    (file.Length > 0 ? "\n" + ShortPath(file, 68) : ""));
            };
            timer.Start();
            long freed = 0;
            int failed = 0;
            bool binLeft = false;
            var done = new List<(CleanupItem Item, long Freed)>();
            IntPtr hwnd = new WindowInteropHelper(_main).Handle;
            await Task.Run(() => WorkPause.Run(pause, () =>
            {
                try
                {
                    for (int i = 0; i < items.Count && !cts.IsCancellationRequested; i++)
                    {
                        WorkPause.Point(cts.Token);
                        if (cts.IsCancellationRequested) break;
                        index = i;
                        current = items[i].Title;
                        var r = selection != null ? selection.Clean(cts.Token, progress)
                            : items[i].Action == CleanupAction.EmptyRecycleBin ? EmptyBin(items[i], hwnd, progress, history)
                            : CleanupCatalog.Clean(items[i], cts.Token, progress);
                        freed += r.Bytes;
                        failed += r.Failed;
                        binLeft |= r.Errors.Contains(BinChanged);
                        done.Add((items[i], r.Bytes));
                    }
                }
                catch (OperationCanceledException) { }
            }));
            timer.Stop();
            busy.Dispose();
            // files removed before a stop stay removed: say what was really freed
            freed = Math.Max(freed, Interlocked.Read(ref progress.Bytes));
            string skipped = failed > 0 ? $" ({failed:N0} files could not be removed)" : "";
            if (cts.IsCancellationRequested) _main.Toast($"Stopped - {Format.Bytes(freed)} freed so far");
            else if (items.Count > 1)
            {
                string list = string.Join("\n", done.Where(d => d.Freed > 0).Select(d => d.Item.Title + " (" + Format.Bytes(d.Freed) + ")"));
                Dialogs.Info(Window.GetWindow(this), "Freed " + Format.Bytes(freed),
                    (list.Length > 0 ? list : "Nothing could be removed.") + (failed > 0 ? $"\n\n{failed:N0} files were in use and stay where they are." : "") +
                    (binLeft ? "\n\n" + BinChanged : "") +
                    "\n\nPress F5 to bring the charts up to date.");
            }
            else if (binLeft) Dialogs.Info(Window.GetWindow(this), Words.Get("Recycle Bin left as it is"), BinChanged);
            else _main.Toast($"Freed {Format.Bytes(freed)}{skipped} - press F5 to update the charts");
            foreach (var it in items)
            {
                var row = _rows.FirstOrDefault(r => r.Item == it);
                if (row != null) Remeasure(row);
            }
        }

        /// <summary>True when the bin holds more now than the counts it was measured at (the counts the person agreed to).</summary>
        static bool BinGrew(CleanupItem bin, long files, long bytes) => bin.Files > files || bin.Bytes > bytes;

        const string BinChanged = "More was put in the Recycle Bin while the other items were cleaned, so it was left as it is. Empty it again to see what it holds now.";

        /// <summary>
        /// The Recycle Bin, as one step of a run of ticked items (Windows empties it in one call).  Counted again first:
        /// what went into the bin while the other items were cleaned was not in the list that was agreed to, so the bin is
        /// then left as it is, and the summary says so.
        /// </summary>
        static CleanupRunner.Result EmptyBin(CleanupItem bin, IntPtr hwnd, CleanupRunner.Progress progress, FileHistory history)
        {
            var r = new CleanupRunner.Result();
            long files = bin.Files, bytes = bin.Bytes;
            CleanupCatalog.Measure(bin, null, CancellationToken.None);
            if (BinGrew(bin, files, bytes))
            {
                r.Errors.Add(BinChanged);
                return r;
            }
            if (ShellOps.EmptyRecycleBin(hwnd))
            {
                history.Record(FileHistory.Emptied, "Recycle Bin");
                r.Bytes = Math.Max(0, bin.Bytes);
                r.Files = (int)Math.Min(int.MaxValue, Math.Max(0, bin.Files));
                Interlocked.Add(ref progress.Bytes, r.Bytes);
                Interlocked.Add(ref progress.Handled, r.Bytes);
            }
            return r;
        }

        /// <summary>A path cut in the middle, so both the drive and the file name stay readable in a narrow box.</summary>
        static string ShortPath(string path, int max)
        {
            if (path.Length <= max) return path;
            int tail = max * 2 / 3;
            return path.Substring(0, max - tail - 3) + "..." + path.Substring(path.Length - tail);
        }

        async void Remeasure(RowUi row)
        {
            using var loading = Loading.Begin(this, Words.Get("Measuring remaining files"));
            row.Size.Text = "...";
            var tree = AppState.I.Tree;
            await Task.Run(() => CleanupCatalog.Measure(row.Item, tree, CancellationToken.None));
            ShowRow(row);
        }

        /// <summary>The selected items, after one confirmation that lists them (Recycle Bin last: it is emptied in one go).</summary>
        async void CleanSelected()
        {
            // asked again now: an app may have been started or closed since the sizes were measured
            var picked = Picked();
            using var turn = _main.ScheduleWork("clean", Words.Get("Clean selected items"), operation: "clean-files", resource: MainWindow.WorkResource.FileChanges);
            if (!await turn.Ready) return;
            var opened = picked.Where(i => i.Blocked).ToList();
            var items = picked.Except(opened).OrderBy(i => i.Action == CleanupAction.EmptyRecycleBin ? 1 : 0).ToList();
            var blocked = opened.Concat(_rows.Where(r => r.Pick && r.Blocked && r.Item.Bytes > 0 && _picks.Contains(r.Item)).Select(r => r.Item)).Distinct().ToList();
            if (items.Count == 0)
            {
                Dialogs.Info(Window.GetWindow(this), Words.Get("Nothing to clean"),
                    blocked.Count > 0 ? "Close " + string.Join(", ", blocked.Select(b => b.BlockingName).Distinct()) + " first."
                                      : Words.Get("Select items to clean together, or use the button beside an item."));
                return;
            }
            // the bin is counted now, not when the page was measured; it is emptied only if it holds no more than this then
            foreach (var bin in items.Where(i => i.Action == CleanupAction.EmptyRecycleBin))
                using (Loading.Begin(this, Words.Get("Checking the Recycle Bin"), delayBar: true))
                    await Task.Run(() => CleanupCatalog.Measure(bin, null, CancellationToken.None));
            long total = items.Sum(i => i.Bytes);
            string list = string.Join("\n\n", items.Select(i => ConfirmationDetails(i)));
            string skip = blocked.Count > 0 ? "\n\nSkipped because the app is running: " + string.Join(", ", blocked.Select(b => b.BlockingName).Distinct()) : "";
            if (!Dialogs.Confirm(_main, "Clean about " + Format.Bytes(total) + "?", "Eligible files will be deleted permanently and bypass the Recycle Bin.\n\n" + list + skip, Words.Get("Delete permanently"), danger: true, review: true))
                return;
            await RunClean(items);
        }
    }
}
