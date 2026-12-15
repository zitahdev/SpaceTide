using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        async Task CheckResultPaging(Action<bool, string> check)
        {
            const int count = 1031, searchSize = 333, largestSize = 257;
            var settings = Settings.Current;
            var modified = DateTime.Today.AddDays(-2).AddHours(12).ToFileTimeUtc();
            int searchBefore = settings.PageSize(PagedList.Search), largestBefore = settings.PageSize(PagedList.LargestFiles);
            Rect Bounds(FrameworkElement element)
            {
                UpdateLayout();
                return new Rect(element.TranslatePoint(new Point(), this), element.RenderSize);
            }
            try
            {
                ShowView("settings");
                var view = GetView<SettingsView>("settings");
                view.ShowCategory("sizes");   // where Entries per page is
                UpdateLayout();
                bool SetSize(string label, int value)
                {
                    var field = Find<TextBox>(view, box => AutomationProperties.GetLabeledBy(box) is TextBlock name && name.Text == label &&
                        box.ToolTip is string tip && tip.StartsWith("Enter a whole number", StringComparison.Ordinal));
                    if (field == null) return false;
                    field.Text = value.ToString();
                    field.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, field, null)
                    {
                        RoutedEvent = Keyboard.LostKeyboardFocusEvent
                    });
                    return field.Text == value.ToString();
                }
                string oldData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
                string scratch = Path.Combine(Path.GetTempPath(), "spacetide-page-settings-" + Guid.NewGuid().ToString("N"));
                bool disabled = Settings.Disabled;
                Directory.CreateDirectory(scratch);
                try
                {
                    Environment.SetEnvironmentVariable("SPACETIDE_DATA", scratch);
                    Settings.Disabled = false;
                    var defaults = new Settings();
                    var sizes = PageSizes.Options;
                    check(sizes.Length == Enum.GetValues(typeof(PagedList)).Length &&
                        sizes.All(o => defaults.PageSize(o.List) == o.Default && o.Default >= 1 && o.Default <= o.Maximum) &&
                        !defaults.Entries().Any(pair => pair.Key.StartsWith("PageSize.", StringComparison.Ordinal)),
                        "All lists use valid defaults without pinning them in the settings file.");
                    string path = Path.Combine(scratch, "settings.ini");
                    File.WriteAllLines(path, sizes.Select(o => $"PageSize.{o.List}={o.Maximum}"));
                    var custom = Settings.Read(path);
                    check(sizes.All(o => custom.PageSize(o.List) == o.Maximum && !custom.SetPageSize(o.List, o.Maximum + 1) &&
                        custom.PageSize(o.List) == o.Maximum), "All lists retain their full custom page size range.");
                    File.Delete(path);
                    bool saved = SetSize("Search", searchSize) && SetSize("Largest files", largestSize);
                    bool rejected = !SetSize("Search", 0) && settings.PageSize(PagedList.Search) == searchSize;
                    var persisted = Settings.Read(path);
                    check(saved && rejected && persisted.PageSize(PagedList.Search) == searchSize &&
                        persisted.PageSize(PagedList.LargestFiles) == largestSize,
                        "Entries per page saves independent settings and rejects zero.");
                }
                finally
                {
                    Settings.Disabled = disabled;
                    settings.Apply();
                    Environment.SetEnvironmentVariable("SPACETIDE_DATA", oldData);
                    File.Delete(Path.Combine(scratch, "settings.ini"));
                    Directory.Delete(scratch);
                }

                void SetDivider(string section, string label)
                {
                    ShowView("settings");
                    view.ShowCategory("appearance");   // where Divider size is
                    UpdateLayout();
                    var adjust = Find<Button>(view, b => Equals(b.Content, "Adjust dividers ▾"));
                    adjust.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var menu = adjust.ContextMenu;
                    var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, section));
                    var option = item.Items.OfType<MenuItem>().Single(i => Equals(i.Header, label));
                    menu.IsOpen = false;
                    option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                SetDivider("All sections", "Wide");
                SetDivider("Explore", "Extra wide");
                ShowView("explore");
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                var explore = GetView<ExploreView>("explore");
                var grip = Find<Thumb>(explore.TreeList, t => t.Name == "PART_HeaderGripper" && t.IsHitTestVisible);
                var live = new LiveScanView(new Core.Scanning.LiveScan(@"T:\"), System.Threading.CancellationToken.None);
                live.Measure(new Size(1000, 400));
                live.Arrange(new Rect(0, 0, 1000, 400));
                var liveSplit = Find<GridSplitter>(live, _ => true);
                check(grip?.Width == 24 && explore.Splitter.Width == 24 && explore.HeightSplitter.Height == 24 &&
                    liveSplit?.Width == 16,
                    "Changing divider size updates existing headers and pane handles and lets Live scan inherit the default.");
                if (liveSplit != null)
                {
                    int initial = settings.LiveScanTreeWidth;
                    double start = live.ListPane.ActualWidth;
                    liveSplit.RaiseEvent(new DragStartedEventArgs(0, 0));
                    liveSplit.RaiseEvent(new DragDeltaEventArgs(48, 0));
                    live.UpdateLayout();
                    bool moved = Math.Abs(live.ListPane.ActualWidth - start - 48) <= 1;
                    liveSplit.RaiseEvent(new DragCompletedEventArgs(48, 0, false));
                    var reopened = new LiveScanView(new Core.Scanning.LiveScan(@"T:\"), System.Threading.CancellationToken.None);
                    check(moved && settings.LiveScanTreeWidth > initial && reopened.ListPane.Width.Value == settings.LiveScanTreeWidth,
                        "The Live scan list and map resize during a drag and reopen at the chosen split.");
                    settings.LiveScanTreeWidth = initial;
                }
                SetDivider("Explore", "Use default");
                ShowView("explore");
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                check(explore.Splitter.Width == 16 && grip?.Width == 16, "A section returns to the current default divider size.");
                SetDivider("All sections", "Standard");

                var b = new TreeBuilder(count + 1, 20 * count, false);
                int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
                for (int i = 0; i < count; i++)
                {
                    string suffix = i % 4 == 3 ? "-a-long-file-name-for-the-first-page" : "";
                    int file = b.AddNode(root, $"report-{i:D4}{suffix}.txt", NodeFlags.None);
                    b.Modified[file] = modified;
                    b.Size[file] = b.Alloc[file] = 4096 + i % 4; // ties cross every page boundary
                }
                AppState.I.SetTree(FileTree.Build(b, root, @"T:\"));
                ShowView("search");
                var search = GetView<SearchView>("search");
                search.PrepareForRender("report");
                var unselectedBounds = Bounds(search.List);
                bool hidden = !search.ResultActions.IsVisible && search.MatchActions.IsVisible;
                search.List.SelectedIndex = 0;
                check(hidden && search.ResultActions.IsVisible && search.ResultActions.HasAnimatedProperties ==
                    (settings.Animations && SystemParameters.ClientAreaAnimation) && Bounds(search.List) == unselectedBounds,
                    "Search shows the selection actions without moving the results and offers All matches separately.");
                search.List.SelectedItems.Add(search.List.Items[2]);
                check(Equals(search.RenameBtn.Content, "Rename 2 selected…") && Equals(search.MoveBtn.Content, "Move 2 selected…"),
                    "Search updates both action counts when the selection grows.");
                search.List.UnselectAll();
                check(!search.ResultActions.IsVisible && !search.ResultActions.HasAnimatedProperties,
                    "Clearing selection hides the Search actions and releases the fade.");
                bool animations = settings.Animations;
                try
                {
                    settings.Animations = false;
                    search.List.SelectedIndex = 0;
                    check(search.ResultActions.IsVisible && search.ResultActions.Opacity == 1 && !search.ResultActions.HasAnimatedProperties,
                        "Search shows selection actions immediately when animations are disabled.");
                }
                finally { settings.Animations = animations; }
                await CheckActions(search.MatchActions, count, "search");
                CheckFooter("Search", search.List, search.Summary, search.Pages, search.ResultActions, searchSize);
                await CheckPages("Search", search.List, search.Pages, searchSize, row => ((SearchView.Row)row).Node, search.Activated);
                var searchBounds = Bounds(search.List);
                search.PrepareForRender("report-1030.txt");
                check(search.List.Items.Count == 1 && search.Pages.Visibility == Visibility.Collapsed,
                    "A new Search query starts on page one and hides navigation for one page.");
                bool stable = Bounds(search.List) == searchBounds;
                var toggle = (ToggleButton)search.Query.Template.FindName("PART_Regex", search.Query);
                var alert = (FrameworkElement)search.Query.Template.FindName("PART_PatternAlert", search.Query);
                search.List.SelectedIndex = 0;
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                search.Query.Text = "[";
                check(search.Query.RegexEnabled && search.List.Items.Count == 0 && !search.MatchActions.IsVisible &&
                    !search.ResultActions.IsVisible && alert.IsVisible && Equals(alert.ToolTip, search.HintText.Text),
                    "An invalid expression immediately removes previous Search rows and actions and explains the error.");
                search.Query.Text = "absent|";
                check(await WaitForPage(() => search.List.Items.Count == searchSize && search.Summary.Text.Contains("empty text")) &&
                    alert.IsVisible, "Search explains matches from an empty alternative.");
                search.Query.Text = @"^report-1030\.txt$";
                check(await WaitForPage(() => search.List.Items.Count == 1) && !alert.IsVisible &&
                    ((SearchView.Row)search.List.Items[0]).Name == "report-1030.txt",
                    "A corrected expression clears the warning and shows only matching names.");
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                search.PrepareForRender("no-such-name");
                check(stable && Bounds(search.List) == searchBounds && search.List.Items.Count == 0 &&
                    !search.ResultActions.IsVisible && !search.MatchActions.IsVisible,
                    "Search keeps the same list bounds for many, one and zero results.");
                search.KindFiles.IsChecked = true;
                var kindChip = await WaitForPage(() => Find<Button>(search.ActiveFilters,
                    b => AutomationProperties.GetName(b) == "Remove Files only filter") != null)
                    ? Find<Button>(search.ActiveFilters, b => AutomationProperties.GetName(b) == "Remove Files only filter") : null;
                kindChip?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool removed = kindChip != null && await WaitForPage(() => search.KindAll.IsChecked == true &&
                    Find<Button>(search.ActiveFilters, b => AutomationProperties.GetName(b) == "Remove Files only filter") == null);
                var clearSearch = Find<Button>(search.ActiveFilters, b => Equals(b.Content, "Clear filters"));
                clearSearch?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(removed && await WaitForPage(() => search.Query.Text.Length == 0 &&
                    search.ActiveFilters.Visibility == Visibility.Collapsed), "Search removes one filter and clears the rest from its filter bar.");

                ShowView("files");
                var largest = GetView<LargestFilesView>("files");
                largest.Search.Text = "";
                bool ready = await WaitForPage(() => largest.IsReady && largest.List.Items.Count > 0);
                if (ready)
                {
                    check(search.Subtitle.Text.StartsWith("Explore scan") && largest.Subtitle.Text.StartsWith("Explore scan") &&
                        !largest.ResultActions.IsVisible && largest.PageActions.IsVisible, "Both lists identify the scan. Whole-page actions are separate from selected files.");
                    largest.List.SelectedIndex = 0;
                    largest.List.SelectedItems.Add(largest.List.Items[2]);
                    check(largest.ResultActions.IsVisible && Equals(largest.RenameBtn.Content, "Rename 2 selected…") &&
                        Equals(largest.MoveBtn.Content, "Move 2 selected…") && Equals(largest.CopyBtn.Content, "Copy 2 paths") &&
                        !largest.OpenFolderBtn.IsVisible && !largest.ExploreBtn.IsVisible, "Largest files labels the same selection actions as Search.");
                    largest.List.UnselectAll();
                    largest.PageActions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var menu = largest.PageActions.ContextMenu;
                    check(!largest.ResultActions.IsVisible && menu.IsOpen && menu.Items.OfType<MenuItem>().Select(item => item.Header)
                        .SequenceEqual(new[] { "Rename files on this page…", "Move files on this page…" }),
                        "Clearing a selection keeps both whole-page actions and no page export.");
                    menu.IsOpen = false;
                    await CheckActions(largest.MatchActions, count, "files");
                    await CheckActions(largest.PageActions, largestSize, "files", page: true);
                    largest.List.SelectedIndex = 0;
                    largest.MoveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var mover = GetView<CopyView>("copy");
                    check(_current == "copy" && mover.Files.Items.Count == 1 && mover.MoveMode.IsChecked == true,
                        "Move selected opens only the selected file on Copy / Move.");
                    mover.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ShowView("files");
                    largest.List.UnselectAll();
                    CheckFooter("Largest files", largest.List, largest.Summary, largest.Pages, largest.ResultActions, largestSize);
                    await CheckPages("Largest files", largest.List, largest.Pages, largestSize, row => ((FileRow)row).Node, largest.Activated);
                    var unfilteredBounds = Bounds(largest.List);
                    bool noFilterRow = largest.ActiveFilters.Visibility == Visibility.Collapsed;
                    largest.PrepareForRender("report-1030.txt");
                    bool one = await WaitForPage(() => largest.IsReady && largest.List.Items.Count == 1);
                    var filteredBounds = Bounds(largest.List);
                    largest.Search.RegexEnabled = true;
                    largest.Search.Text = "*.txt";
                    check(largest.List.Items.Count == 0 && !largest.ResultActions.IsVisible &&
                        largest.Summary.Text == largest.Search.PatternProblem && largest.Search.PatternProblem != null,
                        "Largest files clears stale results immediately when a wildcard is invalid in regex mode.");
                    largest.Search.RegexEnabled = false;
                    check(noFilterRow && one && filteredBounds.Top > unfilteredBounds.Top &&
                        Math.Abs(filteredBounds.Bottom - unfilteredBounds.Bottom) <= 1,
                        "Largest files reserves the filter row only when filters are active and keeps the list footer in place.");
                    largest.PrepareForRender("old+" + new string('x', 400));
                    bool empty = await WaitForPage(() => largest.IsReady && largest.List.Items.Count == 0);
                    var clear = Find<Button>(largest.ActiveFilters, b => Equals(b.Content, "Clear filters"));
                    check(one && empty && Bounds(largest.List) == filteredBounds && clear != null &&
                        Bounds(largest).Contains(Bounds(clear)) && largest.Summary.IsVisible && largest.Summary.ActualWidth > 0,
                        "Largest files keeps its filtered list bounds, count and Clear filters with long filters and zero results.");
                }
                else check(false, "Largest files loaded the generated results.");

                var filters = new TreeBuilder(9, 128, false);
                int filterRoot = filters.AddNode(-1, @"T:\", NodeFlags.Directory);
                var now = DateTime.UtcNow;
                foreach (var (name, days) in new[]
                {
                    ("recent.mp4", -1), ("recent.pdf", -3), ("recent.jpg", -5),
                    ("old.mp4", -800), ("old.pdf", -1460), ("unknown.mp4", 0), ("future.mp4", 1)
                })
                {
                    int file = filters.AddNode(filterRoot, name, NodeFlags.None);
                    filters.Size[file] = filters.Alloc[file] = 4096;
                    filters.Modified[file] = days == 0 ? 0 : now.AddDays(days).ToFileTimeUtc();
                }
                AppState.I.SetTree(FileTree.Build(filters, filterRoot, @"T:\"));
                Find<Button>(largest.ActiveFilters, b => Equals(b.Content, "Clear filters"))?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool HasFiles(params string[] names) => names.OrderBy(name => name)
                    .SequenceEqual(largest.List.Items.Cast<FileRow>().Select(row => row.Name).OrderBy(name => name));
                string video = largest.Categories.PickForTest("Video");
                string docs = largest.Categories.PickForTest("Documents");
                check(video?.Contains("the list closed again: False") == true && docs?.Contains("2 selected") == true &&
                    await WaitForPage(() => HasFiles("recent.mp4", "recent.pdf", "old.mp4", "old.pdf", "unknown.mp4", "future.mp4")),
                    "Largest files keeps the Kind picker open and includes files of either checked kind.");

                largest.Ages.PickForTest("Last 7 days");
                check(await WaitForPage(() => HasFiles("recent.mp4", "recent.pdf")),
                    "The recent age filter combines with Kind and excludes missing and future timestamps.");
                check((await ExportPaths(largest.MatchActions)).OrderBy(s => s).SequenceEqual(new[] { @"T:\recent.mp4", @"T:\recent.pdf" }),
                    "Largest files CSV respects combined kind and date filters.");
                largest.Categories.PickForTest("Video");
                check(await WaitForPage(() => HasFiles("recent.pdf")), "Unchecking a kind keeps the other kind and date filter.");
                largest.Categories.PickForTest("All");
                check(await WaitForPage(() => HasFiles("recent.mp4", "recent.pdf", "recent.jpg")),
                    "All clears the Kind selections and leaves the recent age filter in place.");
                largest.Ages.PickForTest("Older than 1 year");
                check(await WaitForPage(() => HasFiles("old.mp4", "old.pdf")),
                    "The older age filter uses the last-modified date and excludes missing timestamps.");
                largest.ShowExtension("jpg");
                check(await WaitForPage(() => HasFiles("recent.jpg")), "Opening an extension from File types clears the age and kind filters.");

                // Start both exports on page one, before paging can populate the full result cache.
                var mixed = new TreeBuilder(count + 3, 32 * count, false);
                int group = mixed.AddNode(-1, @"T:\", NodeFlags.Directory);
                int folder = mixed.AddNode(group, "matching", NodeFlags.Directory);
                mixed.AddNode(group, "unrelated.txt", NodeFlags.None);
                for (int i = 0; i < count; i++)
                {
                    int id = mixed.AddNode(folder, $"matching-{i:D4}.txt", NodeFlags.None);
                    mixed.Size[id] = mixed.Alloc[id] = i + 1;
                }
                var tree = FileTree.Build(mixed, group, @"T:\");
                AppState.I.SetTree(tree);
                largest.PrepareForRender("matching");
                var expectedPaths = Enumerable.Range(3, count).Select(tree.GetPath).ToArray();
                check(await WaitForPage(() => largest.ShowsResultsFor("matching") && largest.List.Items.Count == largestSize) &&
                    (await ExportPaths(largest.MatchActions)).SequenceEqual(expectedPaths.Reverse()),
                    "Largest files CSV includes every filtered page, largest first, and excludes unrelated files.");
                UpdateLayout();
                var header = Find<GridViewColumnHeader>(largest.List, h => h.Column == largest.NameColumn);
                header?.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
                var byName = expectedPaths.Reverse().Select((path, index) => (path, index))
                    .GroupBy(row => row.index / largestSize).SelectMany(grouping => grouping.Select(row => row.path).OrderBy(path => path));
                check(header != null && (await ExportPaths(largest.MatchActions)).SequenceEqual(byName),
                    "Largest files CSV follows the selected column within each page.");
                ShowView("search");
                search.PrepareForRender("matching");
                var matches = await ExportPaths(search.MatchActions);
                check(matches.Length == count + 1 && new HashSet<string>(matches).SetEquals(expectedPaths.Concat(new[] { tree.GetPath(folder) })),
                    "Search CSV includes matching files and folders across all pages and excludes unrelated entries.");
            }
            finally
            {
                settings.SetPageSize(PagedList.Search, searchBefore);
                settings.SetPageSize(PagedList.LargestFiles, largestBefore);
                settings.Save();
            }

            void CheckFooter(string name, ListView list, TextBlock summary, ResultPager pager, FrameworkElement actions, int size)
            {
                double savedWidth = Width;
                try
                {
                    Width = MinWidth;
                    list.SelectedIndex = 0;
                    const int many = 21_000_010;
                    pager.Update(many - size - 1, size, many);
                    var listBounds = Bounds(list);
                    var pages = Bounds(pager);
                    var actionBounds = Bounds(actions);
                    var summaryBounds = Bounds(summary);
                    check(list.Parent is Grid grid && grid.Parent is Border card && pager.IsDescendantOf(card) &&
                        summaryBounds.Top >= listBounds.Bottom && summaryBounds.Width > 0 && summaryBounds.Right <= pages.Left &&
                        pages.Top >= listBounds.Bottom && Math.Abs(listBounds.Right - pages.Right - 12) <= 2 &&
                        !actions.IsDescendantOf(card) && actionBounds.Top >= Bounds(card).Bottom &&
                        actionBounds.Right <= listBounds.Right + 2 && actionBounds.Left >= listBounds.Left,
                        name + " puts paging on the right of the list footer and keeps actions below it at the minimum width.");
                }
                finally
                {
                    Width = savedWidth;
                    pager.Update(0, size, count);
                    list.UnselectAll();
                    UpdateLayout();
                }
            }

            async Task CheckActions(Button button, int expected, string view, bool page = false)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = button.ContextMenu;
                var labels = page ? new[] { "Rename files on this page…", "Move files on this page…" }
                    : new[] { "Rename matching files…", "Move matching files…", "Export current view to CSV…" };
                check(button.IsVisible && menu?.IsOpen == true && menu.Items.OfType<MenuItem>().Select(i => i.Header).SequenceEqual(labels),
                    view + " offers Rename and Move, with CSV only for All matches (" + button.Content + ").");
                menu.IsOpen = false;
                menu.Items.OfType<MenuItem>().ElementAt(1).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var copy = GetView<CopyView>("copy");
                bool ready = await WaitForPage(() => _current == "copy" && copy.Files.Items.Count == expected && copy.SortInto.IsVisible);
                check(ready && copy.MoveMode.IsChecked == true && !copy.Go.IsEnabled &&
                    copy.Files.Items.Cast<CopyView.Item>().Select(i => i.Node).Distinct().Count() == expected,
                    view + " sends exactly " + expected + " distinct files to Move without starting a transfer." +
                    $" (page {_current}, {copy.Files.Items.Count} rows, sorting visible {copy.SortInto.IsVisible})");
                copy.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ShowView(view);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);

                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                menu = button.ContextMenu;
                menu.IsOpen = false;
                menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var rename = GetView<RenameView>("rename");
                check(await WaitForPage(() => _current == "rename" && rename.Summary.Text.Contains($"{expected:N0} files") &&
                    rename.List.Items.Count > 0 && !rename.RenameBtn.IsEnabled),
                    view + " sends " + expected + " files to the Rename preview without changing names.");
                rename.ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPage(() => rename.List.Items.Count == 0);
                ShowView(view);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            }

            async Task CheckPages(string name, ListView list, ResultPager pager, int size, Func<object, int> node, Action activate)
            {
                int[] Rows() => list.Items.Cast<object>().Select(node).ToArray();
                double[] Widths() => ((GridView)list.View).Columns.Select(c => c.Width).ToArray();
                UpdateLayout();
                var widths = Widths();
                var first = Rows();
                var scroll = Find<ScrollViewer>(list, _ => true);
                scroll?.ScrollToBottom();
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                check(scroll != null && scroll.ScrollableHeight > 0 && Rows().SequenceEqual(first),
                    name + " scrolls within the page without adding or replacing results.");

                var buttons = pager.Children.OfType<Button>().ToArray();
                var previous = buttons[0];
                var next = buttons[1];
                bool boundaries = first.Length == size && !previous.IsEnabled && next.IsEnabled &&
                    Equals(previous.Content, "Previous") && Equals(next.Content, "Next");
                var visited = new List<int>(first);
                bool stableWidths = true;
                for (int offset = size; offset < count && next.IsEnabled; offset += size)
                {
                    var from = list.ItemsSource;
                    next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!await WaitForPage(() => !ReferenceEquals(from, list.ItemsSource) && pager.IsEnabled)) break;
                    var rows = Rows();
                    stableWidths &= Widths().SequenceEqual(widths);
                    boundaries &= rows.Length == Math.Min(size, count - offset);
                    visited.AddRange(rows);
                }
                bool last = previous.IsEnabled && !next.IsEnabled;
                var tree = AppState.I.Tree;
                var exportButton = name == "Search" ? GetView<SearchView>("search").MatchActions : GetView<LargestFilesView>("files").MatchActions;
                list.SelectedIndex = 0;
                var paths = await ExportPaths(exportButton);
                check(paths.SequenceEqual(visited.Select(tree.GetPath)) && Rows().SequenceEqual(visited.Skip(visited.Count - list.Items.Count)),
                    name + " exports all pages in order from the last page, ignoring row selection and preserving the page.");
                list.UnselectAll();
                var lastPage = list.ItemsSource;
                var original = settings.FileDates;
                string Changed() => list.Items[0] is SearchView.Row result ? result.AgeText : ((FileRow)list.Items[0]).AgeText;
                string oldDate = Changed();
                try
                {
                    settings.FileDates = original == FileDateStyle.Seconds ? FileDateStyle.Date : FileDateStyle.Seconds;
                    activate();
                    check(ReferenceEquals(lastPage, list.ItemsSource) && previous.IsEnabled && !next.IsEnabled &&
                        Changed() != oldDate && Changed() == settings.LastChange(modified),
                        name + " updates Last change without replacing the last result page.");
                }
                finally
                {
                    settings.FileDates = original;
                    activate();
                }
                var firstColumn = ((GridView)list.View).Columns[0];
                firstColumn.Width -= 12;
                var resized = Widths();
                for (int i = (count - 1) / size; i > 0 && previous.IsEnabled; i--)
                {
                    previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    stableWidths &= Widths().SequenceEqual(resized);
                }
                check(stableWidths && resized[0] < widths[0], name + " keeps automatic and manually resized columns when paging through different file names.");
                check(boundaries && last && Rows().SequenceEqual(first) && !previous.IsEnabled && next.IsEnabled &&
                    visited.OrderBy(id => id).SequenceEqual(Enumerable.Range(1, count)),
                    name + " uses its saved size, visits every matching file once and returns to the same first page.");
            }
        }

        // Exercise the actual menu and asynchronous writer, substituting only the native Save As dialog.
        static async Task<string[]> ExportPaths(Button button, string command = "Export current view to CSV…")
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = button.ContextMenu;
            var action = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, command));
            menu.IsOpen = false;
            string path = Path.Combine(Path.GetTempPath(), "spacetide-view-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                ExploreView.CsvPathForTest = path;
                if (!action.IsEnabled) return Array.Empty<string>();
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!await WaitForPage(() => File.Exists(path))) return Array.Empty<string>();
                return File.ReadAllLines(path).Skip(1).Select(line => line.Split(',')[0]).ToArray();
            }
            finally
            {
                ExploreView.CsvPathForTest = null;
                File.Delete(path);
            }
        }

        static async Task<bool> WaitForPage(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
            return condition();
        }
    }
}
