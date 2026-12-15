using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Spacetide.UI;
using Spacetide.UI.Views;

namespace Spacetide.Cli
{
    internal static class DeleteFilesPageCheck
    {
        static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found) yield return found;
                foreach (var nested in Children<T>(child)) yield return nested;
            }
        }

        static bool Adding(Window window) => window.IsVisible && window.Title is "Add items to Delete" or "Add items to Rename";

        // The Add window: a row is marked with its check box, and what is marked is listed as the items to add.
        static string RowName(object row) => (string)row.GetType().GetProperty("Name").GetValue(row);

        static CheckBox MarkOf(ListView list, object row)
        {
            list.UpdateLayout();
            return list.ItemContainerGenerator.ContainerFromItem(row) is ListViewItem item ? Children<CheckBox>(item).FirstOrDefault() : null;
        }

        static bool Tick(ListView list, object row, bool on = true)
        {
            var box = MarkOf(list, row);
            if (box == null || !box.IsEnabled) return false;
            box.SetCurrentValue(ToggleButton.IsCheckedProperty, on);
            return true;
        }

        static CheckBox Option(Window window, string label) => Children<CheckBox>(window).SingleOrDefault(b => Equals(b.Content, label));

        // As a click would: the box changes, then its handler acts.
        static void Set(CheckBox box, bool on)
        {
            if (box.IsChecked == on) return;
            box.IsChecked = on;
            box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        static int Chosen(Window window)
        {
            window.UpdateLayout();
            return Children<Button>(window).Count(b => Equals(b.ToolTip, "Remove from the items to add"));
        }

        static Button AddButton(Window window) => Children<Button>(window).Single(b => ReferenceEquals(b.Style, V.StyleOf("Primary")));

        static async Task Counted(Button add)
        {
            for (int i = 0; i < 250 && (Equals(add.Content, "Counting…") || Equals(add.Content, "Checking…")); i++) await Task.Delay(20);
        }

        // Add reads a typed path once more before the window closes, so the close is waited for.
        static async Task Accept(Window window)
        {
            var add = AddButton(window);
            await Counted(add);
            if (!add.IsEnabled) return;
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 250 && window.IsVisible; i++) await Task.Delay(20);
        }

        static async Task StartUncached(Window window, Action<bool, string> check)
        {
            var scan = Children<Button>(window).Single(b => Equals(b.Content, "Stop scan") || Equals(b.Content, "Scan now"));
            for (int i = 0; i < 250 && !Equals(scan.Content, "Scan now"); i++) await Task.Delay(20);
            // Until a scan is asked for the open folder is listed from the disk, and nothing below it is read.
            check(scan.IsVisible && scan.IsEnabled && Equals(scan.Content, "Scan now") &&
                Children<TextBlock>(window).Any(t => t.IsVisible && t.Text.StartsWith("Choose Scan now to search ")),
                "opening Add with an uncached location waits for a scan request");
            scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 500 && !Equals(scan.Content, "Refresh scan"); i++) await Task.Delay(20);
        }

        internal static async Task Run(MainWindow main, string output)
        {
            var report = new List<string>();
            void Check(bool ok, string what) => report.Add((ok ? "PASS " : "FAIL ") + what);
            bool AboveList(FrameworkElement control, FrameworkElement list, FrameworkElement pane) =>
                control.IsVisible && list.IsVisible &&
                control.TranslatePoint(new Point(0, control.ActualHeight), pane).Y <= list.TranslatePoint(new Point(), pane).Y;
            void CheckAlignment(FrameworkElement surface, string name)
            {
                surface.UpdateLayout();
                var issues = TextAlignCheck.Find(surface, name);
                Check(issues.Count == 0, name + " text alignment");
                report.AddRange(issues);
            }
            bool PressEnter(FrameworkElement focus)
            {
                focus.Focus();
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main), 0, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                main.RaiseEvent(key);
                return key.Handled;
            }

            void CheckCloseButton(Window dialog)
            {
                var buttons = Children<Button>(dialog).Where(b => b.IsVisible).ToArray();
                Check(buttons.Count(b => Equals(b.ToolTip, "Close (Esc)")) == 1 && !buttons.Any(b => Equals(b.Content, "Cancel")),
                    dialog.Title + " has a single close button without a duplicate footer action");
            }

            void DismissFromBackdrop(Window dialog, string title)
            {
                dialog.UpdateLayout();
                var backdrop = Children<Button>(dialog).SingleOrDefault(b => b.Name == "DialogBackdrop");
                if (backdrop == null)
                {
                    Check(false, title + " has a backdrop");
                    dialog.Close();
                    return;
                }
                var origin = new Point(0, 0);
                var point = backdrop.TranslatePoint(new Point(8, 8), dialog);
                var target = dialog.InputHitTest(point) as DependencyObject;
                Check(backdrop.Background is SolidColorBrush shade && shade.Color.A > 0 && shade.Color.A < 255 &&
                    Math.Abs(backdrop.ActualWidth - dialog.Owner.ActualWidth) <= 1 &&
                    Math.Abs(backdrop.ActualHeight - dialog.Owner.ActualHeight) <= 1 &&
                    (backdrop.PointToScreen(origin) - dialog.Owner.PointToScreen(origin)).Length <= 1.5 &&
                    target != null && (target == backdrop || backdrop.IsAncestorOf(target)), title + " dims the owner and receives outside clicks");
                backdrop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!dialog.IsVisible, title + " closes from the backdrop");
            }

            async Task EditSize(Window owner, UI.Controls.SizePicker size, bool accept, bool minimumOnly = false, bool escape = false)
            {
                string title = minimumOnly ? "Custom minimum size" : "Custom size";
                var answer = owner.Dispatcher.InvokeAsync(async () =>
                {
                    Window editor = null;
                    for (int i = 0; i < 100 && editor == null; i++)
                    {
                        editor = owner.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title == title);
                        if (editor == null) await Task.Delay(20);
                    }
                    Check(editor != null, "Custom opens the shared size editor");
                    if (editor == null) return;
                    try
                    {
                        editor.UpdateLayout();
                        var card = Children<Border>(editor).Single(b => ReferenceEquals(b.Style, V.StyleOf("Card")));
                        double height = card.ActualHeight;
                        var match = Children<UI.Controls.Picker>(editor).SingleOrDefault(p => p.Caption == "Match");
                        if (minimumOnly) Check(match == null, "Duplicates edits a minimum with no comparison selector");
                        else match.PickForTest("Between");
                        editor.UpdateLayout();
                        var amounts = Children<TextBox>(editor).Where(box => box.IsVisible).ToArray();
                        Check(Math.Abs(card.ActualHeight - height) <= 1 && amounts.Length == (minimumOnly ? 1 : 2),
                            "the custom editor keeps its height when showing the size range");
                        foreach (var unit in Children<UI.Controls.Picker>(editor).Where(p => p.IsVisible && p.Caption == ""))
                            unit.PickForTest(minimumOnly ? "MB" : "Bytes");
                        var apply = Children<Button>(editor).Single(b => Equals(b.Content, "Apply size"));
                        amounts[0].Text = minimumOnly ? "1" : "170";
                        if (!minimumOnly)
                        {
                            amounts[1].Text = "169";
                            Check(!apply.IsEnabled, "the size editor blocks a reversed range");
                            amounts[1].Text = "172";
                        }
                        Check(apply.IsEnabled, "a valid custom size can be applied");
                        CheckAlignment(editor, title);
                        CheckCloseButton(editor);
                        if (accept) apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else
                        {
                            amounts[0].Text = "166";
                            if (escape)
                            {
                                amounts[0].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, Key.Escape)
                                    { RoutedEvent = Keyboard.KeyDownEvent });
                                Check(!editor.IsVisible, "Esc closes the size editor from the amount field");
                            }
                            else DismissFromBackdrop(editor, "Custom size");
                            Check(owner.IsVisible, "dismissing the nested editor leaves its finder open");
                        }
                    }
                    finally { if (editor.IsVisible) editor.Close(); }
                }, DispatcherPriority.Background).Task.Unwrap();
                ((UI.Controls.Picker)size.Content).PickForTest("Custom…");
                await answer;
            }

            var folder = Path.Combine(Path.GetTempPath(), "SpaceTide-erasure-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string samples = Directory.CreateDirectory(Path.Combine(folder, "Samples")).FullName;
            var files = new[] { Path.Combine(samples, "sample-1.tmp"), Path.Combine(samples, "sample-2.tmp"), Path.Combine(folder, "keep.tmp") };
            foreach (var file in files) File.WriteAllBytes(file, new byte[171]);
            var pane = main.GetView<DeleteFilesView>("delete");
            main.UpdateLayout();
            Check(main.PageLocation.Content == null && !main.PaneHeader.IsVisible && !main.BackBtn.IsVisible &&
                !main.UpBtn.IsVisible && !main.RefreshBtn.IsVisible, "the deletion tool omits all shared browse controls");
            Check(Equals(main.NavDelete.Content, "Delete") && pane.EmptyPreview.Visibility == Visibility.Visible &&
                pane.ListTools.IsVisible && !pane.QueueTools.IsVisible && !Children<UI.Controls.LocationButton>(pane).Any() &&
                Children<Button>(pane.ListTools).Single(b => Equals(b.Content, "Add files or folders…")).IsEnabled &&
                AboveList(pane.ListTools, pane.EmptyPreview, pane),
                "Delete offers one Add action above the empty queue and no redundant location step");
            await pane.AddPaths(files);
            main.UpdateLayout();
            Check(pane.QueueTools.IsVisible && pane.Filter.IsEnabled && pane.SizeFilter.IsEnabled &&
                AboveList(pane.QueueTools, pane.Files, pane), "queue filters appear above the populated list");
            pane.SizeFilter.SetCustomForTest(UI.Controls.SizePicker.Comparison.AtLeast, "1");
            main.UpdateLayout();
            if (pane.QueueTools.ActualWidth >= 1000)
                Check(pane.QueueTools.ActualHeight <= pane.Filter.ActualHeight + pane.Filter.Margin.Top + pane.Filter.Margin.Bottom + 1,
                    "the default custom size filter fits on one toolbar row");
            await Task.Delay(250); // Capture the page after its navigation animation.
            await main.Capture(output + ".custom-size.png");
            pane.SizeFilter.SetCustomForTest(UI.Controls.SizePicker.Comparison.Between, "1", "10");
            main.UpdateLayout();
            if (pane.QueueTools.ActualWidth >= 1000)
                Check(pane.QueueTools.ActualHeight <= pane.Filter.ActualHeight + pane.Filter.Margin.Top + pane.Filter.Margin.Bottom + 1,
                    "both ends of the custom size range fit on one toolbar row");
            await main.Capture(output + ".size-range.png");
            pane.SizeFilter.SetPresetForTest(0);
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var state = AppState.I;
            var previous = state.Tree;
            string previousFolder = state.FolderTarget;
            string other = Directory.CreateDirectory(Path.Combine(folder, "Other")).FullName;
            string outsider = Path.Combine(other, "outside.tmp");
            File.WriteAllBytes(outsider, new byte[999]);
            string unlisted = Path.Combine(folder, "unlisted.tmp");
            File.WriteAllBytes(unlisted, new byte[171]);
            var tempPreview = new Core.Cleanup.CleanupItem { Title = "Temp selection check", Folders = { folder } };
            var checkTemp = main.Dispatcher.InvokeAsync(async () =>
            {
                var preview = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "Preview files by size");
                if (preview == null) { Check(false, "the Temp preview opens"); return; }
                try
                {
                    var list = Children<ListView>(preview).Single();
                    for (int i = 0; i < 100 && list.Items.Count != 4; i++) await Task.Delay(20);
                    preview.UpdateLayout();
                    var review = Children<Button>(preview).Single(b => Equals(b.Content, "Review selection…"));
                    var browse = Children<Button>(list).Where(b => Equals(b.Content, "Open") && b.IsVisible).ToArray();
                    Check(list.Items.Count == 4 && list.SelectionMode == SelectionMode.Extended && !review.IsVisible && browse.Length == 2,
                        "Temp starts unselected and offers folder browsing without selecting files");
                    if (browse.Length != 2) return;
                    browse[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 100 && list.Items.Count != 1; i++) await Task.Delay(20);
                    Check(list.Items.Count == 1 && !review.IsVisible, "opening a Temp folder leaves it out of the cleanup scope");
                    Children<Button>(preview).Single(b => Equals(b.Content, "Up one level")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 100 && list.Items.Count != 4; i++) await Task.Delay(20);
                    if (list.Items.Count != 4) return;
                    list.SelectAll();
                    Check(review.IsVisible && Children<TextBlock>(preview).Any(t => t.Text.StartsWith("3 files selected", StringComparison.Ordinal)),
                        "selecting a range of Temp results includes only files inside selected folders");
                    list.UnselectAll();
                    Check(!review.IsVisible, "clearing the Temp selection hides its review action");
                    CheckAlignment(preview, "Temp preview");
                }
                finally { preview.Close(); }
            }).Task.Unwrap();
            CleanupPreviewDialog.Show(main, tempPreview);
            await checkTemp;
            var tree = await Task.Run(() => Core.Scanning.ScanEngine.Scan(new Core.Scanning.ScanOptions
                { Path = folder, LimitToFolder = true, Method = Core.Scanning.ScanMethod.Enumerate },
                new Core.Scanning.ScanProgress(), System.Threading.CancellationToken.None));
            state.SetTree(tree);
            state.OpenExploreLocation(tree.FindByPath(other));

            int oldPageSize = Settings.Current.PageSize(PagedList.FilePicker);
            Settings.Current.SetPageSize(PagedList.FilePicker, 2);

            async Task ChooseSource(Window dialog, FrameworkElement tool, string path)
            {
                var locations = Children<UI.Controls.LocationButton>(dialog).Single();
                if (locations.Target == path) return;
                var scan = state.Tree;
                string browsed = state.FolderTarget;
                int listed = tool == pane ? pane.Files.Items.Count : ((RenameView)tool).List.Items.Count;
                var answer = main.Dispatcher.InvokeAsync(async () =>
                {
                    Window chooser = null;
                    for (int i = 0; i < 250 && chooser == null; i++)
                    {
                        await Task.Delay(20);
                        chooser = dialog.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "Choose search locations");
                    }
                    Check(chooser != null, (tool == pane ? "Delete" : "Rename") + " opens the shared location chooser");
                    if (chooser == null) return;
                    try
                    {
                        Children<Button>(chooser).Single(b => Equals(b.Content, "Clear")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Children<TextBox>(chooser).Single().Text = path;
                        Children<Button>(chooser).Single(b => Equals(b.Content, "Use locations")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        for (int i = 0; i < 150 && chooser.IsVisible; i++) await Task.Delay(20);
                    }
                    finally { if (chooser.IsVisible) chooser.Close(); }
                }).Task.Unwrap();
                locations.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await answer;
                for (int i = 0; i < 150 && locations.Target != path; i++) await Task.Delay(20);
                Check(locations.Target == path && state.FolderTarget == browsed && state.Tree == scan &&
                    listed == (tool == pane ? pane.Files.Items.Count : ((RenameView)tool).List.Items.Count),
                    "changing the search location leaves the list and Explore alone");
            }

            async Task Pick(FrameworkElement tool, bool subfolder)
            {
                bool deletion = tool == pane;
                main.UpdateLayout();
                await main.Dispatcher.InvokeAsync(tool.UpdateLayout, DispatcherPriority.ApplicationIdle);
                Check(!Children<UI.Controls.LocationButton>(tool).Any() &&
                    Children<Button>(tool).Count(b => Equals(b.Content, "Add files or folders…") && b.IsVisible && b.IsEnabled) == 1,
                    "the tool needs only one Add action");
                var answer = main.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(Adding);
                    if (dialog == null) { Check(false, "the tool opened its source picker"); return; }
                    try
                    {
                        var list = Children<ListView>(dialog).Single();
                        var location = Children<UI.Controls.LocationButton>(dialog).Single();
                        CheckCloseButton(dialog);
                        Check(location.Target == (subfolder ? other : folder) && state.Tree == tree &&
                            Children<TextBlock>(dialog).Any(t => t.Text.StartsWith("Using scan from ")),
                            "Add opens the current scan without a location prompt or another read");
                        var filters = Children<UI.Controls.ToggleSwitch>(dialog).Single();
                        Check(!Children<UI.Controls.SizePicker>(dialog).Single().IsVisible, "Search starts with optional filters closed");
                        filters.IsChecked = true;
                        dialog.UpdateLayout();
                        var show = Children<UI.Controls.Picker>(dialog).Single(picker => picker.Caption == "Show");
                        if (deletion) Check(show.Choices.Any(choice => Equals(choice.Content, "Folders")), "Delete finder can search folders");
                        show.Choices.Single(choice => Equals(choice.Content, "Files")).IsChecked = true;
                        for (int i = 0; i < 150 && list.Items.Count == 0; i++) await Task.Delay(20);
                        Check(list.Items.Count == (subfolder ? 1 : 2), "the source picker limits candidates to this folder and the configured page size");
                        if (subfolder)
                        {
                            var source = Children<UI.Controls.LocationButton>(dialog).Single();
                            async Task Choose(bool apply)
                            {
                                var edit = main.Dispatcher.InvokeAsync(async () =>
                                {
                                    Window chooser = null;
                                    for (int i = 0; i < 500 && chooser == null; i++)
                                    {
                                        await Task.Delay(20);
                                        chooser = dialog.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.Title == "Choose search locations");
                                    }
                                    if (chooser == null) { Check(false, "location button opens the shared chooser"); return; }
                                    try
                                    {
                                        CheckAlignment(chooser, "Location chooser");
                                        CheckCloseButton(chooser);
                                        var folders = Children<StackPanel>(chooser).Where(row => row.IsVisible && row.ToolTip is string path &&
                                            Children<TextBlock>(row).Any(t => t.Text == Path.GetFileName(path)) &&
                                            Children<TextBlock>(row).Any(t => t.Text == Path.GetDirectoryName(path)));
                                        Check(folders.Select(row => (string)row.ToolTip).OrderBy(p => p)
                                            .SequenceEqual((apply ? new[] { other } : new[] { other, samples }).OrderBy(p => p)),
                                            "shared chooser restores the current folder selection");
                                        if (!apply) { DismissFromBackdrop(chooser, "Location chooser"); return; }
                                        Children<TextBox>(chooser).Single().Text = samples;
                                        Children<Button>(chooser).Single(b => Equals(b.Content, "Use locations")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                        for (int i = 0; i < 150 && chooser.IsVisible; i++) await Task.Delay(20);
                                    }
                                    finally { if (chooser.IsVisible) chooser.Close(); }
                                }).Task.Unwrap();
                                source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                await edit;
                            }
                            await Choose(true);
                            for (int i = 0; i < 150 && list.Items.Count != 2; i++) await Task.Delay(20);
                            string summary = source.ToolTip as string;
                            Check(summary != null && summary.Contains(other) && summary.Contains(samples) &&
                                Children<TextBlock>(dialog).Any(t => t.Text == "3 matching files"), "two chosen folders exclude the unselected file");
                            var shown = list.ItemsSource;
                            await Choose(false);
                            Check(ReferenceEquals(shown, list.ItemsSource) && state.FolderTarget == other, "cancel keeps the finder rows and the independent Explore location");
                            CheckAlignment(dialog, "File finder");
                        }
                        else
                        {
                            string[] Names()
                            {
                                dialog.UpdateLayout();
                                return Children<TextBlock>(list).Select(text => text.Text).Where(name => name.EndsWith(".tmp")).ToArray();
                            }
                            var bySize = Children<UI.Controls.SizePicker>(dialog).Single();
                            bySize.SetCustomForTest(UI.Controls.SizePicker.Comparison.AtMost, "171");
                            for (int i = 0; i < 150 && !Children<TextBlock>(dialog).Any(t => t.Text == "4 matching files"); i++) await Task.Delay(20);
                            Check(Children<TextBlock>(dialog).Any(t => t.Text == "4 matching files") && Names().Length == 2,
                                "the size limit counts all matches before choosing a page");
                            bySize.ClearFilter();
                            for (int i = 0; i < 150 && list.Items.Count != 2; i++) await Task.Delay(20);
                            var first = Names();
                            var pager = Children<UI.Controls.ResultPager>(dialog).Single();
                            // The pages belong to the list and sit under it. Add acts on the items to add, at the window's lower right.
                            var primary = AddButton(dialog);
                            var footer = (Grid)primary.Parent;
                            Check(primary.IsVisible && !primary.IsEnabled && Equals(primary.Content, "Add items") &&
                                Math.Abs(primary.TranslatePoint(new Point(primary.ActualWidth, 0), footer).X - footer.ActualWidth) < 2 &&
                                pager.TranslatePoint(new Point(), list).Y >= list.ActualHeight &&
                                pager.TranslatePoint(new Point(pager.ActualWidth, 0), list).X <= list.ActualWidth + 1 &&
                                pager.TranslatePoint(new Point(0, pager.ActualHeight), primary).Y <= -7,
                                "paging stays under the list and clear of the Add action at the right edge");
                            var next = Children<Button>(pager).First(b => Equals(b.Content, "Next"));
                            var back = Children<Button>(pager).First(b => Equals(b.Content, "Previous"));
                            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            var second = Names();
                            Check(pager.IsEnabled && second.Length == 2 && !first.Intersect(second).Any(), "Next immediately shows the second page");
                            bool FirstMarked() => list.Items.Count > 0 && MarkOf(list, list.Items[0])?.IsChecked == true;
                            bool marked = Tick(list, list.Items[0]);
                            var shown = list.ItemsSource;
                            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(marked && ReferenceEquals(shown, list.ItemsSource) && FirstMarked() && pager.IsVisible && !pager.IsEnabled,
                                "the current rows, their marks and the page range remain visible while Next loads");
                            for (int i = 0; i < 150 && ReferenceEquals(shown, list.ItemsSource); i++) await Task.Delay(20);
                            Check(first.Concat(second).Concat(Names()).Distinct().Count() == 5 && list.Items.Count == 1 && !next.IsEnabled,
                                "all five source names appear across three pages, including ties and a partial last page");
                            Check(!FirstMarked() && Chosen(dialog) == 1 && Equals(primary.Content, "Add 1 item"),
                                "a mark stays among the items to add while another page is shown");
                            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(second.SequenceEqual(Names()) && FirstMarked(), "Previous restores the second source page and its mark");
                            Tick(list, list.Items[0], false);
                            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(first.SequenceEqual(Names()) && Chosen(dialog) == 0, "Previous restores the first source page");
                        }
                        var search = Children<UI.Controls.SearchBox>(dialog).Single();
                        search.Text = subfolder ? @"^outside\.tmp$" : @"^sample-\d\.tmp$";
                        Children<ToggleButton>(search).First(t => Equals(t.Content, ".*")).SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                        var size = Children<UI.Controls.SizePicker>(dialog).Single();
                        if (!deletion && !subfolder)
                        {
                            dialog.UpdateLayout();
                            Point position = search.TranslatePoint(new Point(), dialog);
                            double width = search.ActualWidth;
                            await EditSize(dialog, size, accept: true);
                            dialog.UpdateLayout();
                            Check(position == search.TranslatePoint(new Point(), dialog) && width == search.ActualWidth,
                                "a custom size range leaves the finder filter row in place");
                            await EditSize(dialog, size, accept: false);
                            Check(size.TryRange(out long min, out long max) && min == 170 && max == 172,
                                "cancelling a custom edit keeps the applied range");
                            await EditSize(dialog, size, accept: false, escape: true);
                            Check(size.TryRange(out min, out max) && min == 170 && max == 172,
                                "Esc discards the custom size draft");
                        }
                        else size.SetCustomForTest(subfolder ? UI.Controls.SizePicker.Comparison.Exactly : UI.Controls.SizePicker.Comparison.Between,
                            subfolder ? "999" : "170", "172");
                        for (int i = 0; i < 150 && list.Items.Count != (subfolder ? 1 : 2); i++) await Task.Delay(20);
                        Check(list.Items.Count == (subfolder ? 1 : 2), "candidate regex and logical size apply together");
                        Children<CheckBox>(list).Single(b => AutomationProperties.GetName(b) == "Mark every item on this page")
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(Chosen(dialog) == list.Items.Count, "the header check box marks the whole page");
                        await Accept(dialog);
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
                Children<Button>(tool).First(b => b.IsVisible && Equals(b.Content, "Add files or folders…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await answer;
            }

            await Pick(pane, true);
            for (int i = 0; i < 150 && pane.Files.Items.Count == 0; i++) await Task.Delay(20);
            state.OpenExploreLocation(tree.Root);
            Check(pane.Files.Items.Count == 1 && pane.SearchLocation == Core.ScanSet.Canonical(new[] { samples, other }),
                "changing the Browse scans location preserves the deletion list and both search folders");
            await pane.AddPaths(files);
            await pane.AddPaths(new[] { files[0] });
            Check(pane.Files.Items.Count == 4 && pane.MethodPicker.Choices[0].IsChecked == true,
                "files explicitly added from two folders stay in one deduplicated list with Recycle Bin selected");
            main.UpdateLayout();
            var rows = pane.Files.Items.Cast<Core.FileErasure.Target>().Where(row => files.Take(2).Contains(row.Path)).ToArray();
            foreach (var row in rows) pane.Files.SelectedItems.Add(row);
            var hit = (ListViewItem)pane.Files.ItemContainerGenerator.ContainerFromItem(rows[0]);
            var opening = (ContextMenuEventArgs)typeof(ContextMenuEventArgs).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(object), typeof(bool), typeof(double), typeof(double) }, null).Invoke(new object[] { hit, true, 4.0, 4.0 });
            opening.RoutedEvent = ContextMenuService.ContextMenuOpeningEvent;
            hit.RaiseEvent(opening);
            var remove = pane.Files.ContextMenu?.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, "Remove from list"));
            if (!opening.Handled) remove?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(!opening.Handled && remove != null && pane.Files.Items.Count == 2 && files.Take(2).All(File.Exists),
                "the row menu takes selected files off the list and leaves them on disk");
            await pane.AddPaths(files.Take(2).ToArray());
            pane.Files.SelectedIndex = 0;
            Check(Equals(pane.Review.Content, "Move 1 file to Recycle Bin…") && pane.Review.Style == pane.FindResource("Danger"),
                "the red action names the selected file count and the actual operation");
            pane.Files.UnselectAll();
            int oldRenamePageSize = Settings.Current.PageSize(PagedList.Rename);
            Settings.Current.SetPageSize(PagedList.Rename, 2);
            main.ShowView("rename");
            var rename = main.GetView<RenameView>("rename");
            await Pick(rename, false);
            for (int i = 0; i < 150 && rename.List.Items.Count < 2; i++) await Task.Delay(20);
            state.OpenExploreLocation(tree.FindByPath(other));
            Check(rename.List.Items.Count == 2 && !main.PaneHeader.IsVisible, "Rename keeps its own selected paths");
            string renameFolder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "SpaceTide-rename-" + Guid.NewGuid().ToString("N"))).FullName;
            string renameFile = Path.Combine(renameFolder, "sample-keyboard.tmp");
            var renameFiles = new[] { renameFile, Path.Combine(renameFolder, "sample-paging-1.tmp"), Path.Combine(renameFolder, "sample-paging-2.tmp") };
            foreach (string path in renameFiles) File.WriteAllText(path, "rename");
            Check(!rename.RuleDetails.IsVisible && rename.RuleList.Items.Count == 0 && !rename.RenameBtn.IsEnabled,
                "Rename starts with an empty rule list and waits for a rule or preset");
            rename.AddStep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var replace = rename.AddStep.ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Replace"));
            rename.AddStep.ContextMenu.IsOpen = false;
            replace.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            rename.Take(renameFiles);
            for (int i = 0; i < 150 && !Children<TextBox>(rename.RuleRows).Any(box => box.IsVisible); i++) await Task.Delay(20);
            var rule = Children<TextBox>(rename.RuleRows).First(box => box.IsVisible);
            CheckAlignment(rename.RuleRows, "Rename Replace rule");
            rule.Text = "sample";
            for (int i = 0; i < 150 && !rename.RenameBtn.IsEnabled; i++) await Task.Delay(20);
            var renameNext = rename.Pages.Children.OfType<Button>().Single(b => Equals(b.Content, "Next"));
            var renamePrevious = rename.Pages.Children.OfType<Button>().Single(b => Equals(b.Content, "Previous"));
            string RenameRange() => rename.Pages.Children.OfType<TextBlock>().Single().Text;
            string RowTip() => rename.List.Items.Count == 0 ? "" : (string)rename.List.Items[0].GetType().GetProperty("Tip").GetValue(rename.List.Items[0]);
            // The two files picked first are under %TEMP%. Where that is inside AppData, as it is unless someone moved
            // it, Rename leaves them alone and offers the three in Documents. With TEMP anywhere else it offers all five.
            string fullBatch = RenameView.Protect().Files(files[0]) == null ? "Rename 5 files" : "Rename 3 files";
            Check(rename.List.Items.Count == 2 && RenameRange() == "1–2 of 5", "the Rename preview uses its configured page size");
            renameNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(RenameRange() == "3–4 of 5" && RowTip().Contains("→ -keyboard.tmp"), "the next Rename page shows its actual rows and proposed names");
            Check(rename.ExampleName.Text == "sample-keyboard.tmp", "the first item on the new page supplies the rule example");
            rule.Text = "paging";
            Check(rename.ExampleName.Text == "sample-paging-1.tmp", "the example prefers an item that will change on this page");
            rule.Text = "sample";
            rename.List.SelectedIndex = 1;
            Check(rename.ExampleName.Text == "sample-paging-1.tmp" && Equals(rename.RenameBtn.Content, fullBatch),
                "selecting a file changes the example and keeps the full batch (" + rename.RenameBtn.Content + ")");
            rule.Text = "keyboard";
            Check(rename.ExampleName.Text == "sample-paging-1.tmp", "editing keeps the selected example even when its name stays the same");
            Check(RenameRange() == "3–4 of 5" && RowTip().Contains("→ sample-.tmp"), "editing a rule updates the open page in place");
            rule.Text = "sample";
            renameNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(RenameRange() == "5–5 of 5" && rename.List.Items.Count == 1 && !renameNext.IsEnabled &&
                Equals(rename.RenameBtn.Content, fullBatch), "the partial last page still offers to rename the full batch (" + rename.RenameBtn.Content + ")");
            renamePrevious.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(RenameRange() == "3–4 of 5", "Previous returns to the prior Rename page");
            rename.NameFilter.Text = "paging";
            for (int i = 0; i < 150 && rename.Pages.Visibility == Visibility.Visible; i++) await Task.Delay(20);
            Check(rename.Pages.Visibility == Visibility.Collapsed && rename.List.Items.Count == 2 &&
                Equals(rename.RenameBtn.Content, "Rename 2 files"), "filtering resets the page and limits the action to all matches");
            rename.NameFilter.Text = "not-a-listed-file";
            for (int i = 0; i < 150 && rename.List.Items.Count != 0; i++) await Task.Delay(20);
            Check(rename.List.Items.Count == 0 && rename.ExampleName.Text == "No matching items" && !rename.RenameBtn.IsEnabled,
                "a filter with no matches clears the step results");
            rename.NameFilter.Text = "";
            for (int i = 0; i < 150 && !rename.Pages.IsEnabled; i++) await Task.Delay(20);
            Check(RenameRange() == "1–2 of 5", "clearing the filter returns to the first page");
            CheckAlignment(rename, "Paged Rename preview");
            main.UpdateLayout();
            Check(AboveList(rename.List, rename.ClearBtn, rename) && AboveList(rename.List, rename.Pages, rename) &&
                rename.ClearBtn.TranslatePoint(new Point(rename.ClearBtn.ActualWidth, 0), rename).X + 12 <= rename.Pages.TranslatePoint(new Point(), rename).X &&
                Math.Abs(rename.List.ActualWidth - renameNext.TranslatePoint(new Point(renameNext.ActualWidth, 0), rename.List).X - 12) <= 2,
                "Clear list stays separate from paging and Next is at the right edge below the Rename preview");
            Check(AboveList(rename.List, rename.RenameBtn, rename), "Rename sits below the preview");
            Check(AboveList(rename.List, rename.Summary, rename), "the Rename summary sits below the preview rows");
            bool renameReview = false;
            var cancelRename = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            cancelRename.Tick += (s, e) =>
            {
                var dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title.StartsWith("Rename "));
                if (dialog == null) return;
                renameReview = true;
                Children<Button>(dialog).Single(b => b.IsCancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            cancelRename.Start();
            bool renameEnter = PressEnter(rule);
            for (int i = 0; i < 150 && !rename.FileTools.IsEnabled; i++) await Task.Delay(20);
            cancelRename.Stop();
            Check(renameEnter && renameReview && File.Exists(renameFile), "Enter opens Rename's review and Cancel leaves the name in place");
            foreach (string path in renameFiles) File.Delete(path);
            Directory.Delete(renameFolder);
            Settings.Current.SetPageSize(PagedList.Rename, oldRenamePageSize);
            main.ShowView("delete");
            Check(pane.Files.Items.Count == 4, "returning from Rename preserves the complete deletion list");
            pane.Filter.Text = @"^sample-\d\.tmp$";
            pane.UpdateLayout();
            var toggle = Children<ToggleButton>(pane.Filter).First(t => Equals(t.Content, ".*"));
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Check(pane.Filter.RegexEnabled && pane.Files.Items.Count == 2, "the actual regex switch filters the review list");
            pane.SizeFilter.SetCustomForTest(UI.Controls.SizePicker.Comparison.Exactly, "172");
            Check(!pane.Review.IsEnabled && pane.Files.Items.Count == 0, "size and regex filters both apply");
            pane.SizeFilter.SetCustomForTest(UI.Controls.SizePicker.Comparison.Between, "170", "172");
            Check(pane.Files.Items.Count == 2, "inclusive size range restores the name matches");
            pane.Filter.Text = "(";
            Check(!pane.Review.IsEnabled && pane.Files.Items.Count == 0, "invalid regex disables deletion");
            pane.Filter.Text = @"^sample-\d\.tmp$";
            await Task.Delay(250); // Capture the settled page after returning from Rename.
            pane.UpdateLayout();
            double listHeight = pane.Files.ActualHeight;
            Check(AboveList(pane.Files, pane.ClearList, pane) && AboveList(pane.Files, pane.Review, pane) &&
                AboveList(pane.Files, pane.MethodPicker, pane),
                "Clear list, the method and the Delete review action sit below the queue");
            Check(AboveList(pane.Files, pane.Status, pane), "the Delete result count sits below the queue rows");
            var actionOrigin = pane.Review.TranslatePoint(new Point(), pane);
            foreach (var choice in pane.MethodPicker.Choices)
            {
                choice.IsChecked = true;
                pane.UpdateLayout();
                Check(Math.Abs(pane.Files.ActualHeight - listHeight) <= 1, "file list stays in place for " + choice.Content);
                Check(pane.Review.TranslatePoint(new Point(), pane) == actionOrigin, "review action stays in place for " + choice.Content);
                var methodOrigin = pane.MethodPicker.TranslatePoint(new Point(), pane);
                Check(methodOrigin.X + pane.MethodPicker.ActualWidth <= actionOrigin.X && Math.Abs(methodOrigin.Y - actionOrigin.Y) <= 1,
                    "method and review action share one row for " + choice.Content);
                if (choice == pane.MethodPicker.Choices[(int)Core.FileErasure.Method.Recycle])
                    await main.Capture(output + ".recycle.png", pane);
                if (choice == pane.MethodPicker.Choices[(int)Core.FileErasure.Method.Zero])
                    await main.Capture(output + ".zeros.png", pane);
            }
            pane.MethodPicker.Choices[(int)Core.FileErasure.Method.Random].IsChecked = true;
            pane.Verify.IsChecked = false;
            var label = Children<Label>(pane.PassOptions).Single();
            Check(Equals(label.Foreground, pane.FindResource("Text")) && pane.Verify.IsVisible && pane.Verify.IsEnabled,
                "Passes uses the theme text color and random writes allow optional verification");
            await main.Capture(output + ".random.png", pane);
            pane.MethodPicker.Choices[(int)Core.FileErasure.Method.ThreePass].IsChecked = true;
            Check(pane.RequiredVerify.IsVisible && pane.RequiredVerify.IsChecked == true && !pane.RequiredVerify.IsEnabled &&
                pane.RequiredVerify.Opacity == 1 && !pane.Verify.IsVisible && !pane.PassOptions.IsVisible,
                "three-pass verification is shown on at full contrast and cannot be switched off");
            CheckAlignment(pane, "Populated delete page");
            Check(Equals(pane.Review.Content, "Overwrite and delete 2 files…"), "overwrite action names the filtered batch");
            await main.Capture(output + ".three-pass.png", pane);
            pane.MethodPicker.Choices[(int)Core.FileErasure.Method.Random].IsChecked = true;
            Check(pane.Verify.IsVisible && pane.Verify.IsEnabled && pane.Verify.IsChecked == false,
                "returning to optional verification restores the user's choice");
            pane.MethodPicker.Choices[(int)Core.FileErasure.Method.ThreePass].IsChecked = true;
            async Task Answer(bool confirm, string action, Func<string, bool> matches, bool enter = false, string locked = null)
            {
                bool reviewed = false, reported = false;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                timer.Tick += (s, e) =>
                {
                    var dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title == action + "?");
                    if (dialog == null && reviewed)
                    {
                        var failure = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible &&
                            (w.Title.StartsWith("Recycled ") || w.Title.StartsWith("Deleted ") || w.Title == "Deletion interrupted"));
                        if (failure != null)
                        {
                            string message = string.Join(" ", Children<TextBlock>(failure).Select(t => t.Text));
                            reported = locked != null && message.Contains(locked) && message.Contains("in use") && failure.Title.Contains("2 of 3");
                            Check(reported, action + (reported ? " names the item in use and counts only successes" : " reported an execution error: " + message));
                            timer.Stop();
                            failure.Close();
                        }
                    }
                    if (dialog == null) return;
                    string body = string.Join(" ", Children<TextBlock>(dialog).Select(t => t.Text).Concat(Children<ListBox>(dialog).SelectMany(l => l.Items.Cast<string>())));
                    reviewed = matches(body) && Children<Button>(dialog).Any(b => b.IsDefault && b.IsCancel);
                    Check(!pane.ClearList.IsEnabled && !pane.Files.IsEnabled, "queue actions are disabled during " + action + " review");
                    if (!confirm) DismissFromBackdrop(dialog, "Delete confirmation");
                    else Children<Button>(dialog).First(b => Equals(b.Content, reviewed ? action : "Cancel"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                timer.Start();
                if (enter) Check(PressEnter(pane.Filter), "Enter opens Delete's review");
                else pane.Review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 500 && !pane.ListTools.IsEnabled; i++) await Task.Delay(20);
                timer.Stop();
                Check(reviewed, action + " confirmation includes the reviewed paths and defaults to Cancel");
                if (locked != null) Check(reported, action + " reported the locked file");
            }
            bool FileReview(string body) => files.Take(2).All(body.Contains) && !body.Contains(files[2]) &&
                body.Contains("342") && body.Contains("3 full writes") && body.Contains("read back and verify");
            await Answer(false, "Overwrite and delete", FileReview, enter: true);
            Check(files.All(File.Exists) && pane.Files.Items.Count == 2, "cancel leaves all three files intact");
            await Answer(true, "Overwrite and delete", FileReview);
            Check(!File.Exists(files[0]) && !File.Exists(files[1]) && File.Exists(files[2]) && pane.Files.Items.Count == 0,
                "confirmed bulk operation deletes only the matches");
            pane.Filter.Clear();
            Check(pane.Files.Items.Count == 1 && File.Exists(files[2]), "the size filter still applies after clearing the name");
            pane.SizeFilter.SetPresetForTest(0);
            pane.UpdateLayout();
            Check(Children<TextBlock>(pane.Files).Any(t => t.Text == outsider), "each listed file renders its full path");
            Check(pane.Files.Items.Count == 2 && File.Exists(outsider), "both hidden files remain in the queue and on disk");
            pane.Filter.Text = "no match";
            Check(pane.Files.Items.Count == 0 && pane.ClearList.IsEnabled, "Clear list stays available when all queued files are filtered out");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pane.Filter.Clear();
            Check(!pane.ClearList.IsEnabled && !pane.Review.IsEnabled && pane.Files.Items.Count == 0 && File.Exists(files[2]) && File.Exists(outsider),
                "Clear list empties the whole queue and keeps the files on disk");

            string nested = Directory.CreateDirectory(Path.Combine(samples, "Nested")).FullName;
            string topFile = Path.Combine(samples, "top.tmp"), nestedFile = Path.Combine(nested, "nested.tmp");
            File.WriteAllText(topFile, "top");
            File.WriteAllText(nestedFile, "nested");
            var data = new DataObject(DataFormats.FileDrop, new[] { samples, topFile, files[2] });
            DragEventArgs DragEvent(RoutedEvent routed)
            {
                // WPF makes this event only during a shell drag. Raise the same routed event without taking the mouse.
                var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, pane, new Point() }, null);
                args.RoutedEvent = routed;
                return args;
            }
            var drag = DragEvent(DragDrop.DragOverEvent);
            pane.RaiseEvent(drag);
            Check(pane.AllowDrop && drag.Handled && drag.Effects == DragDropEffects.Copy, "Delete accepts a File Explorer drag");
            pane.RaiseEvent(DragEvent(DragDrop.DropEvent));
            for (int i = 0; i < 150 && !pane.IsEnabled; i++) await Task.Delay(20);
            var dropped = pane.Files.Items.Cast<Core.FileErasure.Target>().ToArray();
            Check(dropped.Length == 3 && dropped.Any(item => item.Path == samples && item.FileCount == 2 &&
                item.SubfolderCount == 1 && item.Bytes == 9) && dropped.All(item => item.Path != nestedFile) && File.Exists(nestedFile),
                "a mixed drop lists the whole folder with recursive counts and size as one item beside explicit files");
            if (dropped.Length == 3)
            {
                pane.Files.SelectedIndex = 0;
                var selected = pane.Files.SelectedItem;
                pane.UpdateLayout();
                Children<GridViewColumnHeader>(pane.Files).Single(header => header.Column == pane.SizeColumn)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var sizes = pane.Files.Items.Cast<Core.FileErasure.Target>().Select(item => item.Bytes);
                Check(ReferenceEquals(selected, pane.Files.SelectedItem) && sizes.SequenceEqual(sizes.OrderByDescending(size => size)),
                    "Size sorts the mixed queue from largest to smallest and preserves the selection");
            }
            await main.Capture(output + ".folder-queue.png", pane);
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // The next checks reuse an index of the scratch folder after the files above were replaced.
            var updated = await Task.Run(() => Core.Scanning.ScanEngine.Scan(new Core.Scanning.ScanOptions
                { Path = folder, LimitToFolder = true, Method = Core.Scanning.ScanMethod.Enumerate },
                new Core.Scanning.ScanProgress(), System.Threading.CancellationToken.None));
            state.SetTree(updated);

            async Task CheckFinderProtection(bool deletion)
            {
                var picker = ScanSetDialog.AddItems(main, folder, new[] { topFile }, deletion);
                var answer = main.Dispatcher.InvokeAsync(async () =>
                {
                    var finder = main.OwnedWindows.OfType<Window>().FirstOrDefault(Adding);
                    if (finder == null) { Check(false, "the protection finder opens"); return; }
                    try
                    {
                        var search = Children<UI.Controls.SearchBox>(finder).Single();
                        search.RegexEnabled = true;
                        search.Text = $"^({System.Text.RegularExpressions.Regex.Escape(Path.GetFileName(samples))}|(?:nested|top)\\.tmp)$";
                        var list = Children<ListView>(finder).Single();
                        var wanted = new HashSet<string> { Path.GetFileName(samples), "nested.tmp", "top.tmp" };
                        for (int i = 0; i < 150 && !(list.Items.Count == 3 && wanted.SetEquals(list.Items.Cast<object>().Select(RowName))); i++)
                            await Task.Delay(20);
                        finder.UpdateLayout();
                        string label = deletion ? "Delete finder" : "Rename finder";
                        var listed = Children<TextBlock>(list).FirstOrDefault(t => t.IsVisible && t.Text == "Already in list");
                        var status = Children<GridViewColumnHeader>(list).FirstOrDefault(h => Equals(h.Content, "Status"));
                        var rows = Children<ListViewItem>(list).Where(row => row.IsVisible).ToArray();
                        Check(status != null && listed?.ToolTip is string note && note == listed.Text &&
                            listed.TranslatePoint(new Point(), status).X >= 0 &&
                            listed.TranslatePoint(new Point(listed.ActualWidth, 0), status).X <= status.ActualWidth,
                            label + " shows Already in list in the Status column");
                        Check(rows.Length == 3 && rows.All(row => Math.Abs(row.ActualHeight - rows[0].ActualHeight) < 0.5),
                            label + " has equal row heights with and without a status");
                        var icons = Children<UI.Controls.ItemIcon>(list).Where(p => p.IsVisible).ToList();
                        var shields = icons.Where(p => AutomationProperties.GetName(p) == "Protected").ToList();
                        var shield = shields.FirstOrDefault();
                        Check(shield?.ToolTip is string hint && hint.Contains(deletion ? "can't delete" : "can't rename") &&
                            hint == AutomationProperties.GetHelpText(shield),
                            label + " shield exposes the reason before selection");
                        if (shield != null && listed != null && list.Items.Count == 3)
                        {
                            var add = AddButton(finder);
                            var all = Children<CheckBox>(list).Single(b => AutomationProperties.GetName(b) == "Mark every item on this page");
                            var child = list.Items.Cast<object>().Single(item => !ReferenceEquals(item, shield.DataContext) &&
                                !ReferenceEquals(item, listed.DataContext));
                            Check(!Tick(list, listed.DataContext) && !add.IsEnabled && Chosen(finder) == 0, label + " skips an item already in the queue");
                            if (deletion)
                                Check(!Tick(list, shield.DataContext) && !add.IsEnabled && Chosen(finder) == 0, label + " skips the protected item itself");
                            Check(Tick(list, child) && add.IsEnabled && Equals(add.Content, "Add 1 item") && Chosen(finder) == 1, "the eligible child can be added");
                            Tick(list, child, false);
                            // Delete leaves the protected folder out. Rename takes it for what is inside, which adds nothing until that is chosen.
                            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(list.SelectionMode == SelectionMode.Extended && MarkOf(list, child)?.IsChecked == true &&
                                MarkOf(list, listed.DataContext)?.IsChecked == false && Chosen(finder) == (deletion ? 1 : 2) &&
                                Equals(add.Content, "Add 1 item"), label + " marks only eligible rows from the header check box");
                            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(Chosen(finder) == 0 && !add.IsEnabled, label + " clears the page's marks from the header check box");
                            // Every match taken at once follows the rules of rows ticked one by one.
                            var every = Children<Button>(finder).Single(b => Equals(b.Content, "Add all matching"));
                            bool offered = every.IsVisible;
                            every.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            for (int i = 0; i < 150 && Chosen(finder) != 1; i++) await Task.Delay(20);
                            await Counted(add);
                            string taken = deletion ? "Adds 1 item, 1 already in list, 1 protected" : "Adds 1 item, 1 already in list, 1 can’t be renamed";
                            Check(offered && Chosen(finder) == 1 && Equals(add.Content, "Add 1 item") && MarkOf(list, child)?.IsChecked == true &&
                                MarkOf(list, listed.DataContext)?.IsChecked == false && Children<TextBlock>(finder).Any(t => t.IsVisible && t.Text == taken),
                                label + " takes every match as one item and leaves out what can't be added");
                            bool left = Tick(list, child, false);
                            await Counted(add);
                            Check(left && Chosen(finder) == 1 && !add.IsEnabled && MarkOf(list, child)?.IsChecked == false,
                                label + " leaves a single match out of the results it took");
                            Children<Button>(finder).Single(b => Equals(b.ToolTip, "Remove from the items to add")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(Chosen(finder) == 0 && MarkOf(list, child)?.IsChecked == false, label + " removes the results it took as one item");
                        }
                        var headers = Children<GridViewColumnHeader>(list).ToList();
                        var name = headers.FirstOrDefault(h => Equals(h.Content, "Name"));
                        var folderName = Children<TextBlock>(list).FirstOrDefault(t => t.IsVisible && t.Text == Path.GetFileName(samples));
                        Check(name != null && headers.All(h => !Equals(h.Content, "Protected")) && icons.Count == rows.Length && shields.Count == 1 &&
                            folderName != null && ReferenceEquals(folderName.DataContext, shield.DataContext) &&
                            shield.Symbol.Shape == Visuals.Icon("ItemFolder") && MainWindow.DrawsShield(shield) &&
                            icons.Count(MainWindow.DrawsShield) == 1 && Equals(shield.ProtectionReason, shield.ToolTip) &&
                            shield.TranslatePoint(new Point(), name).X >= 0 &&
                            shield.TranslatePoint(new Point(shield.ActualWidth, 0), folderName).X <= 0 &&
                            shield.TranslatePoint(new Point(shield.ActualWidth, 0), name).X <= name.ActualWidth,
                            label + " shows one icon per row and marks only the restricted folder's icon");
                        if (!deletion && shield != null)
                        {
                            var add = AddButton(finder);
                            var folderRow = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(shield.DataContext);
                            Check(Children<Button>(folderRow).Where(b => b.IsVisible).All(b => Equals(b.ToolTip, "Open folder")),
                                "a folder row carries no menu, only the arrow that opens it");
                            Check(Tick(list, shield.DataContext) && Chosen(finder) == 1 && !add.IsEnabled &&
                                Children<TextBlock>(finder).Any(t => t.IsVisible && t.Text.StartsWith("Renaming a folder changes only the folder’s own name.")) &&
                                Children<TextBlock>(finder).Any(t => t.IsVisible && t.Text.StartsWith("This folder can’t be renamed.")),
                                "marking a protected folder says what a folder rename covers and adds nothing by itself");
                            Set(Option(finder, "Files inside"), true);
                            Set(Option(finder, "Include subfolders"), true);
                            await Counted(add);
                            var taken = picker.Search.Selected;
                            Check(add.IsEnabled && taken.Contains(updated.FindByPath(nestedFile)) && !taken.Contains(updated.FindByPath(samples)) &&
                                !taken.Contains(updated.FindByPath(topFile)), "Rename offers only the protected folder's contents");
                        }
                        CheckAlignment(list, label + " rows");
                        if (deletion) CapturePicker(picker.Card, finder, output + ".protection.png");
                    }
                    finally { finder.Close(); }
                }).Task.Unwrap();
                picker.Show();
                await answer;
            }
            int finderPageSize = Settings.Current.PageSize(PagedList.FilePicker);
            Core.Safety.Protected.Add(samples);
            try
            {
                var protectedRow = new TreeRow { Node = updated.FindByPath(samples) };
                protectedRow.Refresh(updated);
                Check(protectedRow.ProtectionReason?.Contains("protects") == true,
                    "Explore shows a shield and reason for a protected folder");
                Settings.Current.SetPageSize(PagedList.FilePicker, 3);
                await CheckFinderProtection(deletion: true);
                await CheckFinderProtection(deletion: false);
                Settings.Current.SetPageSize(PagedList.FilePicker, 12);
                await CheckRenameDrive(main, Check, output);
                bool explained = false;
                var dismiss = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                dismiss.Tick += (s, e) =>
                {
                    var skip = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible &&
                        (w.Title.StartsWith("Skipped ") || w.Title == "Could not add this selection"));
                    if (skip == null) return;
                    explained = skip.Title == "Skipped 1 item" && Children<TextBlock>(skip).Any(t => t.Text.Contains(samples)) &&
                        main.BusyOverlay.Content == null;
                    skip.Close();
                };
                dismiss.Start();
                try { await pane.AddSelection(updated, new[] { protectedRow.Node, updated.FindByPath(nestedFile) }); }
                finally { dismiss.Stop(); }
                Check(explained && pane.Files.Items.Cast<Core.FileErasure.Target>().Select(item => item.Path).SequenceEqual(new[] { nestedFile }),
                    "a mixed add names the protected path after review finishes and queues the eligible file");
                pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                Settings.Current.SetPageSize(PagedList.FilePicker, finderPageSize);
                Core.Safety.Protected.Remove(samples);
            }

            await pane.AddPaths(new[] { outsider });
            byte[] ListBackground()
            {
                pane.UpdateLayout();
                var frame = new RenderTargetBitmap((int)pane.Files.ActualWidth, (int)pane.Files.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                frame.Render(pane.Files);
                var pixel = new byte[4];
                frame.CopyPixels(new Int32Rect(16, frame.PixelHeight - 24, 1, 1), pixel, 4, 0);
                return pixel;
            }

            async Task CheckReviewControls(bool cancel)
            {
                using var proceed = new ManualResetEventSlim();
                IEnumerable<int> StagedReview()
                {
                    yield return updated.FindByPath(samples);
                    proceed.Wait(TimeSpan.FromSeconds(8));
                    yield return updated.FindByPath(topFile);
                }
                var normalBackground = ListBackground();
                var review = pane.AddSelection(updated, StagedReview());
                UI.Controls.BusyCard card = null;
                try
                {
                    for (int i = 0; i < 100; i++)
                    {
                        card = main.BusyOverlay.Content as UI.Controls.BusyCard;
                        if (card?.BusyDetail.Text.Contains("2 files") == true) break;
                        await Task.Delay(25);
                    }
                    Check(card != null && card.BusyProgress.IsIndeterminate && card.BusyDetail.Text.Contains("2 files") &&
                        card.BusyDetail.Text.Contains("1 folder") && card.BusyDetail.Text.Contains(samples) &&
                        Equals(card.BusyCancel.Content, "Stop review"), "Delete review shows live counts, its folder and Stop without guessing a percent");
                    if (card == null) return;
                    if (cancel)
                    {
                        Check(!pane.Files.IsEnabled && ListBackground().SequenceEqual(normalBackground),
                            "the disabled Delete list keeps its background during review");
                        await main.Capture(output + ".review-progress.png");
                    }
                    card.BusyPause.IsChecked = true;
                    if (!cancel)
                    {
                        card.BusyPause.IsChecked = false;
                        await Task.Delay(250);
                        Check(card.BusyProgress.IsIndeterminate, "resuming restores the progress animation before the counts change");
                        card.BusyPause.IsChecked = true;
                    }
                    proceed.Set();
                    await Task.Delay(225);
                    Check(!review.IsCompleted && card.Pause.Paused && Equals(card.BusyPause.Content, "Resume"),
                        "Pause holds the review before the next item");
                    if (cancel)
                    {
                        main.ShowView("home");
                        var row = main.ToolActivities.Children.OfType<UI.Controls.ToolActivity>().SingleOrDefault(a => a.Page == "delete");
                        var stop = row == null ? null : Children<Button>(row).SingleOrDefault(b => Equals(b.Content, "Stop"));
                        Check(stop != null && stop.IsEnabled, "the footer can stop a paused Delete review from another page");
                        if (stop != null) stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else card.Stop();
                    }
                    else card.BusyPause.IsChecked = false;
                }
                finally
                {
                    proceed.Set();
                    card?.Pause?.Set(false);
                    await review;
                    main.ShowView("delete");
                }
                var paths = pane.Files.Items.Cast<Core.FileErasure.Target>().Select(item => item.Path).ToArray();
                Check(pane.IsEnabled && main.BusyOverlay.Content == null && File.Exists(topFile) &&
                    (cancel ? paths.SequenceEqual(new[] { outsider }) : new HashSet<string>(paths).SetEquals(new[] { outsider, samples, topFile })),
                    cancel ? "stopping a review discards the new batch and keeps the previous list" : "resuming a review finishes adding the batch");
            }
            await CheckReviewControls(cancel: true);
            await CheckReviewControls(cancel: false);
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            async Task PickItems(FrameworkElement tool, string mode, params string[] paths)
            {
                bool deletion = tool == pane;
                int beforeCount = rename.List.Items.Count;
                var answer = main.Dispatcher.InvokeAsync(async () =>
                {
                    Window finder = null;
                    for (int i = 0; i < 150 && finder == null; i++)
                    {
                        await Task.Delay(20);
                        finder = main.OwnedWindows.OfType<Window>().FirstOrDefault(Adding);
                    }
                    Check(finder != null, "the shared Add window opens directly");
                    if (finder == null) return;
                    try
                    {
                        string source = Core.ScanSet.Contains(folder, paths[0]) ? folder : Path.GetDirectoryName(paths[0]);
                        await ChooseSource(finder, tool, source);
                        if (source != folder) await StartUncached(finder, Check);
                        var search = Children<UI.Controls.SearchBox>(finder).Single();
                        var list = Children<ListView>(finder).Single();
                        var add = AddButton(finder);
                        double[] RowHeights()
                        {
                            finder.UpdateLayout();
                            return Children<ListViewItem>(list).Where(row => row.IsVisible).Select(row => row.ActualHeight).ToArray();
                        }
                        double[] heights = null;
                        if (mode != null)
                        {
                            string folderName = Path.GetFileName(paths.Single());
                            string fileName = Path.GetFileName(topFile);
                            search.RegexEnabled = true;
                            search.Text = $"^({System.Text.RegularExpressions.Regex.Escape(folderName)}|{System.Text.RegularExpressions.Regex.Escape(fileName)})$";
                            bool Mixed() => list.Items.Count == 2 &&
                                new HashSet<string>(list.Items.Cast<object>().Select(RowName)).SetEquals(new[] { folderName, fileName });
                            for (int i = 0; i < 150 && !Mixed(); i++)
                                await Task.Delay(20);
                            heights = RowHeights();
                            Check(Mixed() && heights.Length == 2 && Math.Abs(heights[0] - heights[1]) <= 0.5, "file and folder rows line up in the same finder page");
                        }
                        foreach (var path in paths)
                        {
                            string name = Path.GetFileName(path);
                            if (mode == null) search.Text = name;
                            object row = null;
                            for (int i = 0; i < 150 && row == null; i++)
                            {
                                await Task.Delay(20);
                                row = list.Items.Cast<object>().FirstOrDefault(item => RowName(item) == name);
                            }
                            Check(row != null, "the finder lists " + name);
                            if (row == null) return;
                            Check(Tick(list, row), "the finder marks " + name);
                        }
                        if (mode != null)
                        {
                            // The folder gives its files at every depth, and not its own name.
                            Set(Option(finder, "The folder itself"), false);
                            Set(Option(finder, "Files inside"), true);
                            Set(Option(finder, "Folders inside"), false);
                            Set(Option(finder, "Include subfolders"), true);
                        }
                        await Counted(add);
                        for (int i = 0; i < 150 && !add.IsEnabled; i++) await Task.Delay(20);
                        if (mode != null)
                        {
                            Check(Equals(add.Content, "Add 1 item"), "folder contents skip the file already in the Rename list");
                            Check(RowHeights().SequenceEqual(heights), "folder selection notes keep the mixed rows at the same height");
                            search.RegexEnabled = false;
                            search.Text = Path.GetFileName(nestedFile);
                            object inner = null;
                            for (int i = 0; i < 150 && inner == null; i++)
                            {
                                await Task.Delay(20);
                                inner = list.Items.Cast<object>().FirstOrDefault(row => RowName(row) == Path.GetFileName(nestedFile));
                            }
                            Check(inner != null && MarkOf(list, inner)?.IsChecked == true &&
                                Children<TextBlock>(list).Any(t => t.IsVisible && t.Text == "Included with " + Path.GetFileName(paths.Single())),
                                "the nested child is already marked in finder results");
                        }
                        CheckAlignment(finder, "File selection");
                        Check(add.IsEnabled, "Add is available for the selected new items");
                        await Accept(finder);
                    }
                    finally { if (finder.IsVisible) finder.Close(); }
                }).Task.Unwrap();
                Children<Button>(tool).Single(b => b.IsEnabled && Equals(b.Content, "Add files or folders…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await answer;
                for (int i = 0; i < 150 && (deletion ? !pane.IsEnabled : rename.List.Items.Count <= beforeCount); i++) await Task.Delay(20);
            }
            bool QueuedFiles(params string[] paths) => pane.Files.Items.Cast<Core.FileErasure.Target>()
                .Select(item => item.Path).OrderBy(path => path).SequenceEqual(paths.OrderBy(path => path));

            var mixed = ScanSetDialog.AddItems(main, samples, null, deleting: false);
            var navigation = main.Dispatcher.InvokeAsync(async () =>
            {
                var dialog = main.OwnedWindows.OfType<Window>().Single(Adding);
                try
                {
                    var list = Children<ListView>(dialog).Single();
                    var add = AddButton(dialog);
                    var click = new Func<RoutedEventArgs>(() => new RoutedEventArgs(Button.ClickEvent));
                    async Task WaitForRows(int count)
                    {
                        for (int i = 0; i < 150 && list.Items.Count != count; i++) await Task.Delay(20);
                        dialog.UpdateLayout();
                        Check(list.Items.Count == count, $"the open folder lists {count} entries at this level");
                    }
                    int Marked() => list.Items.Cast<object>().Count(row => MarkOf(list, row)?.IsChecked == true);
                    await WaitForRows(2);
                    Children<CheckBox>(list).Single(b => AutomationProperties.GetName(b) == "Mark every item on this page").RaiseEvent(click());
                    Check(Chosen(dialog) == 2 && Marked() == 2 && Option(dialog, "Include subfolders")?.IsVisible == true,
                        "the items to add hold a file and a folder together");
                    Children<Button>(list).Single(b => b.IsVisible && Equals(b.ToolTip, "Open folder")).RaiseEvent(click());
                    await WaitForRows(1);
                    Check(Chosen(dialog) == 2 && Marked() == 0, "the open arrow keeps the items to add while another folder is browsed");
                    Check(Tick(list, list.Items[0]) && Chosen(dialog) == 3, "a file inside the opened folder joins the items to add");
                    Children<Button>(dialog).Single(b => AutomationProperties.GetName(b) == "Up one folder").RaiseEvent(click());
                    await WaitForRows(2);
                    Check(Chosen(dialog) == 3 && Marked() == 2, "going up shows the file and folder still marked and keeps the nested file");
                    Children<Button>(dialog).First(b => Equals(b.ToolTip, "Remove from the items to add")).RaiseEvent(click());
                    Check(Chosen(dialog) == 2 && Marked() == 1, "removing an item clears its mark");
                    Children<Button>(dialog).Single(b => b.IsVisible && Equals(b.Content, "Clear")).RaiseEvent(click());
                    Check(Chosen(dialog) == 0 && Marked() == 0 && !add.IsEnabled, "Clear empties the items to add");
                    list.SelectedIndex = 0;
                    list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog), 0, Key.Enter)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    await WaitForRows(1);
                    Check(Chosen(dialog) == 0, "opening a folder by keyboard does not queue it");
                    var typed = Children<TextBox>(dialog).Single(b => AutomationProperties.GetName(b) == "File and folder paths");
                    typed.Text = Path.Combine(nested, "missing");
                    Children<Button>(dialog).Single(b => AutomationProperties.GetName(b) == "Add typed paths").RaiseEvent(click());
                    for (int i = 0; i < 150 && !typed.IsEnabled; i++) await Task.Delay(20);
                    dialog.UpdateLayout();
                    Check(Children<TextBlock>(dialog).Any(t => t.IsVisible && t.Text.StartsWith("Couldn’t open ")) && typed.Text.Length > 0 &&
                        Chosen(dialog) == 0 && !add.IsEnabled, "an invalid path stays available to correct without queuing anything");
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            Check(!mixed.Show(), "closing the Add window leaves the preview unchanged");
            await navigation;

            async Task AddDirectly(FrameworkElement tool, string mode, params string[] paths)
            {
                bool deleting = tool == pane;
                string Source() => deleting ? pane.SearchLocation : rename.SearchLocation;
                string source = Source();
                var answer = main.Dispatcher.InvokeAsync(async () =>
                {
                    string title = deleting ? "Add items to Delete" : "Add items to Rename";
                    var dialog = main.OwnedWindows.OfType<Window>().Single(w => w.IsVisible && w.Title == title);
                    try
                    {
                        dialog.UpdateLayout();
                        var list = Children<ListView>(dialog).Single();
                        var search = Children<UI.Controls.SearchBox>(dialog).Single();
                        var typed = Children<TextBox>(dialog).Single(b => AutomationProperties.GetName(b) == "File and folder paths");
                        var take = Children<Button>(dialog).Single(b => AutomationProperties.GetName(b) == "Add typed paths");
                        var add = AddButton(dialog);
                        bool Offers(string label) => Option(dialog, label)?.IsVisible == true;
                        async Task Taken()
                        {
                            for (int i = 0; i < 150 && !typed.IsEnabled; i++) await Task.Delay(20);
                            dialog.UpdateLayout();
                        }
                        Check(!Children<RadioButton>(dialog).Any(b => b.IsVisible && (Equals(b.Content, "Search") || Equals(b.Content, "Browse"))) &&
                            search.IsVisible && list.IsVisible && typed.IsVisible, "searching, browsing and typed paths share one view");
                        Check(!Offers("Files inside") && !add.IsEnabled && Chosen(dialog) == 0, "the empty list of items to add has no folder options");
                        if (mode == "Folder" || mode == "Files")
                        {
                            typed.Text = Path.GetPathRoot(samples);
                            take.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Taken();
                            Check(Chosen(dialog) == 1 && !add.IsEnabled, title + " cannot add a drive as an item");
                            if (!deleting)
                            {
                                // What is at the top of the drive is read from the disk and counted before it is added.
                                // (Only its top: with subfolders, the whole drive would be read.)
                                string root = Path.GetPathRoot(samples);
                                int rootFiles = Directory.GetFiles(root).Length, rootFolders = Directory.GetDirectories(root).Length;
                                string Adds(int count) => count == 1 ? "Add 1 item" : $"Add {count:N0} items";
                                bool wasDeep = Option(dialog, "Include subfolders").IsChecked == true;
                                Set(Option(dialog, "Files inside"), true);
                                Set(Option(dialog, "Include subfolders"), false);
                                await Counted(add);
                                Check(rootFiles == 0 ? !add.IsEnabled : add.IsEnabled && Equals(add.Content, Adds(rootFiles)),
                                    "a drive can supply files for Rename");
                                int listings = Core.Rename.FolderListing.Listed;
                                Set(Option(dialog, "Folders inside"), true);
                                await Counted(add);
                                Check(rootFolders > 0 && add.IsEnabled && Equals(add.Content, Adds(rootFiles + rootFolders)) &&
                                    Core.Rename.FolderListing.Listed == listings,
                                    "a drive's files and folders are counted from one read of the disk");
                                Set(Option(dialog, "Folders inside"), false);
                                Set(Option(dialog, "Files inside"), false);
                                Set(Option(dialog, "Include subfolders"), wasDeep);
                            }
                            Children<Button>(dialog).Single(b => b.IsVisible && Equals(b.Content, "Clear")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        if (mode == "Drop")
                        {
                            list.RaiseEvent(DragEvent(DragDrop.PreviewDropEvent));
                        }
                        else
                        {
                            typed.Text = string.Join("; ", paths);
                            if (deleting && mode == "File")
                            {
                                // A path being typed stays while the list is searched, and holds Add back until it is taken.
                                search.Text = "tmp";
                                Check(typed.Text == paths.Single() && !add.IsEnabled &&
                                    Children<UI.Controls.LocationButton>(dialog).Single().Target == source,
                                    "searching keeps the path draft and the location");
                                search.Text = "";
                            }
                            take.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        await Taken();
                        Check(Chosen(dialog) == paths.Length && typed.Text.Length == 0, "the items to add list every chosen item for " + mode);
                        Check(Offers("Files inside") == (!deleting && paths.Any(Directory.Exists)),
                            "only Rename offers content options for folders among the items to add");
                        if (deleting && paths.Any(Directory.Exists))
                            Check(Children<TextBlock>(dialog).Any(t => t.IsVisible && t.Text == "A folder is added with everything inside it."),
                                "Delete says that a folder brings everything inside it");
                        if (mode == "Files" || mode == "Both")
                        {
                            var deep = Option(dialog, "Include subfolders");
                            Check(Option(dialog, "The folder itself").IsChecked == true && Option(dialog, "Files inside").IsChecked == false &&
                                Option(dialog, "Folders inside").IsChecked == false && !deep.IsEnabled, "folders start as folder names only");
                            Set(Option(dialog, "Files inside"), true);
                            if (mode == "Files") Set(Option(dialog, "The folder itself"), false);
                            dialog.UpdateLayout();
                            Check(deep.IsEnabled, "including files offers a subfolder choice");
                            Set(deep, true);
                        }
                        await Counted(add);
                        CheckAlignment(dialog, "Add items " + mode);
                        CheckCloseButton(dialog);
                        Check(add.IsEnabled && Children<TextBlock>(dialog).Any(t => t.IsVisible &&
                            t.Text.EndsWith(deleting ? " will be added to the Delete list." : " will be added to the Rename preview.")),
                            title + " names the destination");
                        await Accept(dialog);
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
                Children<Button>(tool).Single(b => Equals(b.Content, "Add files or folders…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await answer;
                for (int i = 0; i < 150 && (deleting ? !pane.IsEnabled || pane.Files.Items.Count == 0 : rename.List.Items.Count == 0); i++)
                    await Task.Delay(20);
                Check(Source() == source, "Adding " + mode + " directly preserves the search locations");
            }
            await AddDirectly(pane, "File", topFile);
            Check(QueuedFiles(topFile), "Delete lists a file added by its path");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await AddDirectly(pane, "Drop", samples, topFile, files[2]);
            Check(QueuedFiles(samples, files[2]) && pane.Files.Items.Cast<Core.FileErasure.Target>().Single(t => t.Path == samples).NeedsFolderReview,
                "a mixed drop keeps one reviewed folder, covers its child and retains a separate file");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await AddDirectly(pane, "Folder", samples);
            Check(QueuedFiles(samples) && File.Exists(nestedFile) && ((Core.FileErasure.Target)pane.Files.Items[0]).NeedsFolderReview,
                "Delete previews a directly chosen folder from the open scan and keeps the final review");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PickItems(pane, null, topFile);
            Check(QueuedFiles(topFile), "Add queues the selected individual file");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PickItems(pane, null, topFile, nestedFile);
            Check(QueuedFiles(topFile, nestedFile), "Delete can add individual files from both levels without adding their folders");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            main.ShowView("rename");
            rename.ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 150 && rename.List.Items.Count != 0; i++) await Task.Delay(20);
            await AddDirectly(rename, "Files", samples);
            Check(rename.List.Items.Count == 2, "Rename can add files from a folder and its subfolder directly");
            rename.ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 150 && rename.List.Items.Count != 0; i++) await Task.Delay(20);
            await PickItems(rename, null, topFile);
            await PickItems(rename, "Files inside, with subfolders", samples);
            Check(rename.List.Items.Count == 2, "Rename adds the nested file and keeps the already listed file once");
            rename.ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 150 && rename.List.Items.Count != 0; i++) await Task.Delay(20);
            // The normal temporary folder is inside AppData, where Rename protects every folder.
            string eligible = Directory.CreateDirectory(Path.Combine(renameFolder, "Eligible")).FullName;
            try
            {
                await PickItems(rename, null, eligible);
                Check(rename.List.Items.Count == 1, "Rename can add the folder itself from the same chooser");

                // Dropped on the page itself: a file goes straight in, and a folder asks what it stands for.
                async Task Emptied()
                {
                    rename.ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 150 && rename.List.Items.Count != 0; i++) await Task.Delay(20);
                }
                Task Drop(string path, Func<Window, Button, Task> answer) => DropAll(new[] { path }, answer);
                async Task DropAll(string[] dropped, Func<Window, Button, Task> answer)
                {
                    var asked = main.Dispatcher.InvokeAsync(async () =>
                    {
                        Window prompt = null;
                        for (int i = 0; i < 150 && (prompt = main.OwnedWindows.OfType<Window>().FirstOrDefault(Adding)) == null; i++) await Task.Delay(20);
                        Check(prompt != null, "a folder dropped on Rename asks what to add from it");
                        if (prompt == null) return;
                        try
                        {
                            prompt.UpdateLayout();
                            var add = AddButton(prompt);
                            await Counted(add);
                            await answer(prompt, add);
                        }
                        finally { if (prompt.IsVisible) prompt.Close(); }
                    }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
                    rename.TakeDropped(dropped);
                    await asked;
                }
                string[] Renaming()
                {
                    var list = (Core.Rename.RenameList)typeof(RenameView).GetField("_list", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(rename);
                    return Enumerable.Range(0, list.Count).Select(list.PathOf).ToArray();
                }
                string dropFile = Path.Combine(eligible, "a.txt"), dropSub = Path.Combine(eligible, "Sub"), dropDeep = Path.Combine(dropSub, "Deeper");
                Directory.CreateDirectory(dropDeep);
                File.WriteAllText(dropFile, "a");
                File.WriteAllText(Path.Combine(dropSub, "b.txt"), "b");
                File.WriteAllText(Path.Combine(dropDeep, "c.txt"), "c");
                try
                {
                    await Emptied();
                    await AddDirectly(rename, "Folder", dropSub, outsider);
                    Check(rename.List.Items.Count == 2, "the default keeps the folder and the separate file without adding folder contents");
                    await Emptied();
                    await AddDirectly(rename, "Both", dropSub, Path.Combine(dropSub, "b.txt"), outsider);
                    Check(rename.List.Items.Count == 4, "Both includes the folder, its files and the outside file without repeating the selected child");
                    await Emptied();
                    rename.TakeDropped(new[] { dropFile });
                    for (int i = 0; i < 150 && rename.List.Items.Count != 1; i++) await Task.Delay(20);
                    Check(rename.List.Items.Count == 1 && !main.OwnedWindows.OfType<Window>().Any(Adding),
                        "a file dropped on Rename is added without a question");
                    await Emptied();
                    int listedBefore = Core.Rename.FolderListing.Listed, listedCounting = 0;
                    await Drop(eligible, async (prompt, add) =>
                    {
                        Check(!Children<ListView>(prompt).Any() && !Children<UI.Controls.SearchBox>(prompt).Any() && Chosen(prompt) == 1 &&
                            Option(prompt, "The folder itself").IsChecked == true && Option(prompt, "Files inside").IsChecked == false &&
                            Equals(add.Content, "Add 1 item") && add.IsDefault,
                            "the question shows the dropped folder and the choices, with the folder itself chosen");
                        Check(Core.Rename.FolderListing.Listed == listedBefore, "a folder added as itself is not read");
                        Set(Option(prompt, "Files inside"), true);
                        await Counted(add);
                        Check(Equals(add.Content, "Add 2 items") && Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text == "Folder name and 1 file inside"),
                            "Files inside counts the files directly in the dropped folder");
                        Set(Option(prompt, "Include subfolders"), true);
                        await Counted(add);
                        Check(Equals(add.Content, "Add 4 items"), "Include subfolders counts the files at every depth");
                        listedCounting = Core.Rename.FolderListing.Listed;
                        Set(Option(prompt, "Folders inside"), true);
                        await Counted(add);
                        Check(Equals(add.Content, "Add 6 items") && Core.Rename.FolderListing.Listed == listedCounting,
                            "Folders inside is counted from what was already read");
                        prompt.UpdateLayout();
                        CapturePicker(Children<Border>(prompt).First(border => border.Child is DockPanel && border.Padding.Left == 24), prompt, output + ".dropped.png");
                        await Accept(prompt);
                    });
                    for (int i = 0; i < 150 && rename.List.Items.Count != 6; i++) await Task.Delay(20);
                    // One listing for the folder alone, three for it with its subfolders, and on Add only the
                    // folder the dropped one is in: nothing inside it is read a second time.
                    Check(rename.List.Items.Count == 6 && listedCounting - listedBefore == 4 && Core.Rename.FolderListing.Listed - listedCounting == 1,
                        $"the dropped folder is added from the read that counted it ({listedCounting - listedBefore} folder reads to count, {Core.Rename.FolderListing.Listed - listedCounting} to add)");
                    await Drop(eligible, (prompt, add) =>
                    {
                        Check(Option(prompt, "Files inside").IsChecked == true && Option(prompt, "Folders inside").IsChecked == true &&
                            Option(prompt, "Include subfolders").IsChecked == true, "the next folder dropped is offered the last answer");
                        Check(!add.IsEnabled && Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text.Contains("Everything inside is already in the list.")),
                            "a dropped folder whose items are all listed adds nothing and says so");
                        return Task.CompletedTask;
                    });
                    Check(rename.List.Items.Count == 6, "closing the question adds nothing");
                    await Emptied();

                    // Each folder among the items to add can have a choice of its own. The boxes stay the choice of the rest.
                    string otherFolder = Path.Combine(eligible, "Other");
                    Directory.CreateDirectory(otherFolder);
                    File.WriteAllText(Path.Combine(otherFolder, "d.txt"), "d");
                    File.WriteAllText(Path.Combine(otherFolder, "e.txt"), "e");
                    try
                    {
                        await DropAll(new[] { dropSub, otherFolder }, async (prompt, add) =>
                        {
                            Set(Option(prompt, "Include subfolders"), false);
                            Set(Option(prompt, "Files inside"), false);
                            Set(Option(prompt, "Folders inside"), false);
                            Set(Option(prompt, "The folder itself"), true);
                            await Counted(add);
                            Button Chooser(string path) => Children<Button>(prompt).SingleOrDefault(b => b.IsVisible && Equals(b.Tag, "choose") &&
                                AutomationProperties.GetName(b) == "Choose what to add from " + path);
                            bool Says(string text) => Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text == text);
                            MenuItem[] Open(string path)
                            {
                                var button = Chooser(path);
                                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                return button.ContextMenu.Items.OfType<MenuItem>().ToArray();
                            }
                            void Pick(MenuItem item, bool on)
                            {
                                if (item.IsCheckable) item.IsChecked = on;
                                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                            }
                            Check(Chosen(prompt) == 2 && Equals(add.Content, "Add 2 items") && Chooser(dropSub) != null && Chooser(otherFolder) != null &&
                                Says("From each folder, add"), "each folder among the items to add has a button for a choice of its own");
                            var first = Open(dropSub);
                            Check(first.Select(item => (string)item.Header).SequenceEqual(new[] { "The folder itself", "Files inside", "Folders inside", "Include subfolders", "Same as the other folders" }) &&
                                first[0].IsChecked && !first[1].IsChecked && !first[2].IsChecked && !first[3].IsEnabled && !first[4].IsEnabled,
                                "a folder's own choice starts as the choice of all the folders");
                            Pick(first[1], true);
                            Pick(first[0], false);
                            await Counted(add);
                            Check(Equals(add.Content, "Add 2 items") && Says("1 file inside") && Says("Folder name") && Says("From the other folders, add") &&
                                Option(prompt, "The folder itself").IsChecked == true && Option(prompt, "Files inside").IsChecked == false &&
                                first[3].IsEnabled && first[4].IsEnabled,
                                "one folder gives its files while the other gives its own name, and the boxes below keep the choice of the rest");
                            Pick(first[3], true);
                            await Counted(add);
                            Check(Equals(add.Content, "Add 3 items") && Says("2 files inside"), "a folder's own choice can take in its subfolders");
                            Chooser(dropSub).ContextMenu.IsOpen = false;
                            var second = Open(otherFolder);
                            Pick(second[1], true);
                            await Counted(add);
                            Check(Equals(add.Content, "Add 5 items") && Says("Folder name and 2 files inside"), "a second folder has another choice of its own");
                            Set(Option(prompt, "Folders inside"), true);
                            await Counted(add);
                            Check(Equals(add.Content, "Add 5 items"), "the choice below leaves folders with their own choice as they are");
                            Set(Option(prompt, "Folders inside"), false);
                            Pick(second[4], false);
                            await Counted(add);
                            Check(Equals(add.Content, "Add 3 items") && Says("Folder name") && Says("2 files inside"),
                                "Same as the other folders gives a folder the choice below again");
                            Chooser(otherFolder).ContextMenu.IsOpen = false;
                            prompt.UpdateLayout();
                            CapturePicker(Children<Border>(prompt).First(border => border.Child is DockPanel && border.Padding.Left == 24), prompt, output + ".own-choice.png");
                            await Accept(prompt);
                        });
                        for (int i = 0; i < 150 && rename.List.Items.Count != 3; i++) await Task.Delay(20);
                        Check(new HashSet<string>(Renaming(), StringComparer.OrdinalIgnoreCase).SetEquals(new[] { Path.Combine(dropSub, "b.txt"), Path.Combine(dropDeep, "c.txt"), otherFolder }),
                            "Rename takes the files of one folder at every depth and the other folder's own name, as each was chosen");
                        await Emptied();
                        // A folder given as itself, and the folder it is in giving its folders: it comes once.
                        await DropAll(new[] { dropSub, dropDeep }, async (prompt, add) =>
                        {
                            Set(Option(prompt, "Folders inside"), true);
                            await Counted(add);
                            Check(Option(prompt, "The folder itself").IsChecked == true && Equals(add.Content, "Add 2 items"),
                                "a folder given as itself is not counted again among the folders inside the one it is in");
                            Set(Option(prompt, "Folders inside"), false);
                            await Counted(add);
                        });
                        await Drop(dropSub, (prompt, add) =>
                        {
                            Check(Option(prompt, "The folder itself").IsChecked == true && Option(prompt, "Files inside").IsChecked == false &&
                                Option(prompt, "Include subfolders").IsChecked == false,
                                "the next folder dropped is offered the choice of all the folders, not one folder's own");
                            return Task.CompletedTask;
                        });
                    }
                    finally
                    {
                        File.Delete(Path.Combine(otherFolder, "d.txt"));
                        File.Delete(Path.Combine(otherFolder, "e.txt"));
                        Directory.Delete(otherFolder);
                    }

                    // A dropped folder that a scan the app holds knows. A small one is still listed from the disk, so a
                    // file made after the scan counts. A large one is counted from the scan without the disk being read,
                    // and listed from the disk when Add is chosen: what joins Rename is what is there then.
                    string wide = Path.Combine(eligible, "Wide");
                    int many = UI.Views.FindFilesDialog.ScanCountFolders + 4;
                    for (int i = 0; i < many; i++)
                    {
                        string sub = Directory.CreateDirectory(Path.Combine(wide, "f" + i.ToString("000"))).FullName;
                        File.WriteAllText(Path.Combine(sub, "x.txt"), "x");
                    }
                    var heldScans = AppState.I.Trees;
                    Core.FileTree held = null;
                    try
                    {
                        held = await Task.Run(() => Core.Scanning.ScanEngine.Scan(
                            new Core.Scanning.ScanOptions { Path = eligible, LimitToFolder = true, KeepRefreshState = false }, new Core.Scanning.ScanProgress(), CancellationToken.None));
                        heldScans[eligible] = held;
                        File.WriteAllText(Path.Combine(dropSub, "later.txt"), "l");
                        File.WriteAllText(Path.Combine(wide, "f000", "later.txt"), "l");
                        File.WriteAllText(Path.Combine(wide, "f001", "later.txt"), "l");
                        File.Delete(Path.Combine(wide, "f002", "x.txt"));
                        await Drop(dropSub, async (prompt, add) =>
                        {
                            Set(Option(prompt, "The folder itself"), false);
                            Set(Option(prompt, "Files inside"), true);
                            Set(Option(prompt, "Include subfolders"), true);
                            await Counted(add);
                            Check(Equals(add.Content, "Add 3 items") && Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text == "3 files inside") &&
                                Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text == "3 items will be added to the Rename preview."),
                                "a small folder that a held scan knows is listed from the disk: a file made after the scan is counted");
                        });
                        int listedHeld = 0, listedOnAdd = 0;
                        await Drop(wide, async (prompt, add) =>
                        {
                            // Its own files are one listing of the folder. Every depth is 261 folders: that is what the scan saves.
                            Set(Option(prompt, "The folder itself"), false);
                            Set(Option(prompt, "Files inside"), true);
                            await Counted(add);
                            listedHeld = Core.Rename.FolderListing.Listed;
                            Set(Option(prompt, "Include subfolders"), true);
                            await Counted(add);
                            Check(Equals(add.Content, $"Add {many:N0} items") && Core.Rename.FolderListing.Listed == listedHeld &&
                                Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text == $"{many:N0} files inside, scanned just now") &&
                                Children<TextBlock>(prompt).Any(t => t.IsVisible && t.Text == $"About {many:N0} items will be added to the Rename preview."),
                                "a large folder that a held scan knows is counted from the scan, and the disk is not read to count it");
                            await Accept(prompt);
                            listedOnAdd = Core.Rename.FolderListing.Listed;
                        });
                        for (int i = 0; i < 250 && rename.List.Items.Count != many + 1; i++) await Task.Delay(20);
                        var taken = new HashSet<string>(Renaming(), StringComparer.OrdinalIgnoreCase);
                        Check(taken.Count == many + 1 && taken.Contains(Path.Combine(wide, "f000", "later.txt")) && taken.Contains(Path.Combine(wide, "f001", "later.txt")) &&
                            !taken.Contains(Path.Combine(wide, "f002", "x.txt")) && listedOnAdd - listedHeld == many + 1,
                            $"Add lists that folder from the disk once, and Rename takes what is there now ({taken.Count:N0} files, {listedOnAdd - listedHeld:N0} folders read)");
                        await Emptied();
                    }
                    finally
                    {
                        if (held != null && heldScans.TryGetValue(eligible, out var mine) && ReferenceEquals(mine, held)) heldScans.Remove(eligible);
                        File.Delete(Path.Combine(dropSub, "later.txt"));
                        Directory.Delete(wide, true);
                    }
                }
                finally
                {
                    File.Delete(Path.Combine(dropDeep, "c.txt"));
                    File.Delete(Path.Combine(dropSub, "b.txt"));
                    File.Delete(dropFile);
                    Directory.Delete(dropDeep);
                    Directory.Delete(dropSub);
                }
            }
            finally { Directory.Delete(eligible); Directory.Delete(renameFolder); }
            main.ShowView("delete");
            await PickItems(pane, null, samples);
            for (int i = 0; i < 150 && (!pane.IsEnabled || pane.Files.Items.Count == 0); i++) await Task.Delay(20);
            var added = pane.Files.Items.Cast<Core.FileErasure.Target>().ToArray();
            Check(added.Length == 1 && added[0].Path == samples && added[0].NeedsFolderReview &&
                added[0].Contents == "2 files, 1 subfolder" && File.Exists(nestedFile),
                "Add queues the indexed folder with recursive counts without scanning its contents again");
            if (added.Length == 1)
            {
                var reviewedFolder = Core.FileErasure.ReviewFolder(added[0].Path, added[0].Stamp);
                File.WriteAllText(Path.Combine(nested, "new.tmp"), "new");
                bool changed = false;
                try { Core.FileErasure.CheckFolder(reviewedFolder, default); }
                catch (IOException) { changed = true; }
                Check(changed, "a folder must be re-reviewed when a nested file arrives");
            }
            await pane.AddPaths(new[] { topFile });
            await Answer(true, "Overwrite and delete", body => body.Contains(samples) && body.Contains("1 selected folder") &&
                body.Contains("1 subfolder") && body.Contains("3 files") && !body.Contains(topFile));
            Check(!Directory.Exists(samples) && pane.Files.Items.Count == 0 && File.Exists(outsider),
                "confirmed overwrite deletes the entire reviewed folder tree and drops the covered queue row");

            string emptyFolder = Directory.CreateDirectory(Path.Combine(folder, "Empty")).FullName;
            await pane.AddPaths(new[] { emptyFolder });
            pane.MethodPicker.Choices[(int)Core.FileErasure.Method.Delete].IsChecked = true;
            await Answer(true, "Delete permanently", body => body.Contains(emptyFolder) && body.Contains("0 files"));
            Check(!Directory.Exists(emptyFolder), "permanent delete removes a queued empty folder");

            string recycle = Directory.CreateDirectory(Path.Combine(folder, "Recycle")).FullName;
            string recycleChild = Path.Combine(Directory.CreateDirectory(Path.Combine(recycle, "Nested")).FullName, "sample.tmp");
            File.WriteAllText(recycleChild, "recycle");
            var folderFinder = ScanSetDialog.AddItems(main, recycle, null, deleting: true);
            var findFolder = main.Dispatcher.InvokeAsync(async () =>
            {
                var dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(Adding);
                if (dialog == null) { Check(false, "Folder finder opened"); return; }
                try
                {
                    await StartUncached(dialog, Check);
                    Children<UI.Controls.ToggleSwitch>(dialog).Single().IsChecked = true;
                    var show = Children<UI.Controls.Picker>(dialog).Single(picker => picker.Caption == "Show");
                    show.Choices.Single(choice => Equals(choice.Content, "Folders")).IsChecked = true;
                    Children<UI.Controls.SizePicker>(dialog).Single().SetCustomForTest(UI.Controls.SizePicker.Comparison.Exactly, "7");
                    var list = Children<ListView>(dialog).Single();
                    for (int i = 0; i < 150 && !(list.Items.Count == 1 && RowName(list.Items[0]) == "Nested"); i++)
                        await Task.Delay(20);
                    dialog.UpdateLayout();
                    Check(list.Items.Count == 1 && Children<TextBlock>(list).Any(t => t.Text == "Nested"),
                        "the folder finder matches aggregate size and shows the folder");
                    if (list.Items.Count != 1) return;
                    Check(Tick(list, list.Items[0]) && Equals(AddButton(dialog).Content, "Add 1 item"), "the folder that was found can be marked");
                    await Accept(dialog);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            bool selectedFolder = folderFinder.Show();
            await findFolder;
            if (selectedFolder) await pane.AddSelection(folderFinder.Search.Tree, folderFinder.Search.Selected);
            Check(selectedFolder && pane.Files.Items.Cast<Core.FileErasure.Target>().Any(item =>
                item.Path == Path.GetDirectoryName(recycleChild) && item.Contents == "1 file, 0 subfolders"),
                "a folder found by a search becomes a folder row");
            pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pane.AddPaths(new[] { recycle });
            pane.MethodPicker.Choices[(int)Core.FileErasure.Method.Recycle].IsChecked = true;
            await Answer(true, "Move to Recycle Bin", body => body.Contains(recycle) && body.Contains("1 subfolder") && body.Contains("1 file"));
            var recycled = Core.Recover.RecycleBinList.ForDrive(Path.GetPathRoot(recycle)).Items
                .SingleOrDefault(item => item.Present && item.Original == recycle);
            Check(!Directory.Exists(recycle) && recycled.IsFolder && Core.Recover.RecycleBinList.PutBack(recycled, out _) &&
                File.ReadAllText(recycleChild) == "recycle", "Recycle Bin receives the folder as one restorable item");
            if (File.Exists(recycleChild)) File.Delete(recycleChild);
            string recycledNested = Path.GetDirectoryName(recycleChild);
            if (Directory.Exists(recycledNested)) Directory.Delete(recycledNested);
            if (Directory.Exists(recycle)) Directory.Delete(recycle);

            foreach (bool bin in new[] { true, false })
            {
                string[] group = { Path.Combine(folder, "a.tmp"), Path.Combine(folder, "b.tmp"), Path.Combine(folder, "c.tmp") };
                foreach (string path in group) File.WriteAllText(path, "scratch");
                await pane.AddPaths(group);
                pane.MethodPicker.Choices[(int)(bin ? Core.FileErasure.Method.Recycle : Core.FileErasure.Method.Delete)].IsChecked = true;
                using (File.Open(group[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                    await Answer(true, bin ? "Move to Recycle Bin" : "Delete permanently",
                        body => group.All(body.Contains), locked: group[1]);
                Check(pane.Files.Items.Count == 1 && ((Core.FileErasure.Target)pane.Files.Items[0]).Path == group[1] &&
                    File.Exists(group[1]) && !File.Exists(group[0]) && !File.Exists(group[2]),
                    "a lock leaves only the failed file in the queue and does not stop the rest of the batch");
                pane.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (bin)
                    foreach (var item in Core.Recover.RecycleBinList.ForDrive(Path.GetPathRoot(folder)).Items)
                        if (item.Present && group.Contains(item.Original)) Check(Core.Recover.RecycleBinList.PutBack(item, out _), "restore recycled test file");
                foreach (string path in group) File.Delete(path);
            }

            // A verification veto aborts the shell batch. Only the unattempted paths may be queued again.
            var reviewed = new[] { "checked.tmp", "changed.tmp", "remaining.tmp" }.Select(name => Path.Combine(folder, name)).ToArray();
            foreach (string path in reviewed) File.WriteAllText(path, "scratch");
            var ok = new List<string>();
            var refused = new List<string>();
            var problem = await Task.Run(() => Core.ShellRecycle.Run(reviewed, IntPtr.Zero,
                (path, recycled) => { if (recycled) ok.Add(path); },
                path => path == reviewed[1] ? throw new IOException("Changed after confirmation.") : true, failed: (path, reason) => refused.Add(path)));
            Check(problem == null && ok.Count == 2 && ok.Contains(reviewed[0]) && ok.Contains(reviewed[2]) &&
                refused.SequenceEqual(new[] { reviewed[1] }) && File.Exists(reviewed[1]),
                "a changed item is refused once and Windows still recycles each remaining verified item once");
            foreach (var item in Core.Recover.RecycleBinList.ForDrive(Path.GetPathRoot(folder)).Items)
                if (item.Present && reviewed.Contains(item.Original)) Check(Core.Recover.RecycleBinList.PutBack(item, out _), "restore verified test file");
            using (var cancelRecycle = new CancellationTokenSource())
            {
                await Task.Run(() => Core.ShellRecycle.Run(reviewed, IntPtr.Zero, null,
                    path => { cancelRecycle.Cancel(); return true; }, failed: (path, reason) => refused.Add(path), stop: cancelRecycle.Token));
                Check(cancelRecycle.IsCancellationRequested && reviewed.All(File.Exists) && refused.Count == 1,
                    "Stop during verification leaves the current and remaining files untouched");
            }
            foreach (string path in reviewed) File.Delete(path);

            string duplicatesFolder = Directory.CreateDirectory(Path.Combine(folder, "Copies")).FullName;
            string secondLocation = Directory.CreateDirectory(Path.Combine(folder, "More copies")).FullName;
            string bothLocations = Core.ScanSet.Canonical(new[] { duplicatesFolder, secondLocation });
            var oldDuplicateIndex = await Task.Run(() => Core.Scanning.ScanEngine.Scan(new Core.Scanning.ScanOptions
                { Path = bothLocations, Method = Core.Scanning.ScanMethod.Enumerate }, new Core.Scanning.ScanProgress(), System.Threading.CancellationToken.None));
            state.SetTree(oldDuplicateIndex);
            string[] copies = { Path.Combine(duplicatesFolder, "duplicate-one.txt"), Path.Combine(duplicatesFolder, "duplicate-two.txt") };
            string[] moreCopies = { Path.Combine(secondLocation, "duplicate-three.txt"), Path.Combine(secondLocation, "duplicate-four.txt") };
            foreach (string path in copies)
                using (var file = File.Create(path)) file.SetLength(2 * UI.Controls.SizePicker.Megabyte);
            foreach (string path in moreCopies)
                using (var file = File.Create(path)) file.SetLength(3 * UI.Controls.SizePicker.Megabyte);
            main.ShowView("dupes");
            await main.Dispatcher.InvokeAsync(main.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var dupes = main.GetView<DuplicatesView>("dupes");
            Check(!dupes.SizeControls.IsVisible && dupes.ShowOptions.IsVisible && dupes.UseExistingScan.IsVisible, "Duplicates starts with a compact location row");
            dupes.ShowOptions.IsChecked = true;
            main.UpdateLayout();
            Check(dupes.SizeControls.IsVisible && dupes.UseExistingScan.IsVisible && dupes.SkipSystem.IsVisible,
                "Filters reveals size and system folder choices alongside scan reuse");
            var minimumSize = Children<UI.Controls.SizePicker>(dupes).Single();
            await EditSize(main, minimumSize, accept: true, minimumOnly: true);
            Check(minimumSize.TryRange(out long threshold, out _) && threshold == UI.Controls.SizePicker.Megabyte,
                "Duplicates uses the applied custom minimum");
            dupes.SetLocations(duplicatesFolder);
            dupes.SkipSystem.IsChecked = false; // The generated copies are under AppData on a default Windows installation.
            dupes.Main.Focusable = true;
            Check(PressEnter(dupes.Main) && !dupes.ScopeButton.IsEnabled, "Enter starts the Duplicate files search");
            for (int i = 0; i < 250 && !dupes.ScopeButton.IsEnabled; i++) await Task.Delay(20);
            Check(dupes.ScopeButton.IsEnabled, "Duplicate files completes the keyboard-started search");
            Check(dupes.ResultSummary.Text.StartsWith("1 set containing 2 files") &&
                dupes.ResultSummary.Text.Contains(Core.Format.Bytes(2 * UI.Controls.SizePicker.Megabyte)),
                "Duplicate files finds new copies in the first selected location without an Explore refresh");
            main.UpdateLayout();
            Check(AboveList(dupes.Results, dupes.SelectTools, dupes), "Duplicate selection tools sit below the results");
            Check(AboveList(dupes.Results, dupes.ResultSummary, dupes) && AboveList(dupes.ResultSummary, dupes.SelectionText, dupes) &&
                AboveList(dupes.Results, dupes.ClearList, dupes), "the Duplicate files footer separates the summary and instruction and offers Clear list");
            dupes.SetLocations(bothLocations);
            await dupes.RunSearchForTest();
            Check(dupes.ResultSummary.Text.StartsWith("2 sets containing 4 files") &&
                state.Trees.TryGetValue(bothLocations, out var sharedDuplicateIndex) &&
                sharedDuplicateIndex.FindByPath(moreCopies[1]) >= 0 && ReferenceEquals(state.Tree, oldDuplicateIndex),
                "Duplicate files publishes a complete multi-location scan without replacing Explore");

            string laterCopy = Path.Combine(duplicatesFolder, "duplicate-later.txt");
            using (var file = File.Create(laterCopy)) file.SetLength(2 * UI.Controls.SizePicker.Megabyte);
            using (var file = File.OpenWrite(moreCopies[1])) file.WriteByte(1);
            dupes.UseExistingScan.IsChecked = true;
            await dupes.RunSearchForTest();
            Check(dupes.ResultSummary.Text.StartsWith("1 set containing 2 files") &&
                dupes.ResultSummary.Text.Contains("Using scan from") &&
                state.Trees.TryGetValue(bothLocations, out var reusedDuplicates) && reusedDuplicates.FindByPath(laterCopy) < 0,
                "Duplicate files reuses both cached locations, shows the scan date and checks current contents");
            dupes.UseExistingScan.IsChecked = false;
            await dupes.RunSearchForTest();
            Check(dupes.ResultSummary.Text.StartsWith("1 set containing 3 files") &&
                !dupes.ResultSummary.Text.Contains("Using scan from"),
                "the current-files search includes a copy added after the shared scan");
            File.Delete(laterCopy);
            using (var file = File.OpenWrite(moreCopies[1])) file.WriteByte(0);
            if (dupes.ResultHeader.IsVisible)
            {
                CheckBox[] Marks() => Children<CheckBox>(dupes.Results).Where(box => box.IsVisible).ToArray();
                dupes.UpdateLayout();
                var marks = Marks();
                Check(!dupes.CopyActions.IsVisible && marks.Length == 3 && marks.All(box => box.IsChecked == false &&
                    box.DataContext is DupRow row && row.File != null), "only individual copies have checkboxes and actions wait for a mark");
                if (marks.Length == 3)
                {
                    var copy = (DupRow)marks[0].DataContext;
                    marks[0].SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    dupes.Results.SelectedItem = marks[1].DataContext;
                    Check(copy.Marked && marks[1].IsChecked == false && dupes.CopyActions.IsVisible,
                        "browsing another row leaves the checked copy marked");
                    var header = Children<GridViewColumnHeader>(dupes.Results).Single(h => h.Column == dupes.PathColumn);
                    header.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
                    dupes.UpdateLayout();
                    marks = Marks();
                    Check(marks.Count(box => box.IsChecked == true && box.DataContext is DupRow row && row.File == copy.File) == 1,
                        "sorting keeps the same copy checked");
                    foreach (var box in marks) box.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    Check(dupes.CopyActions.IsVisible && dupes.SelectionText.Text.Contains("One copy will be kept") &&
                        dupes.Results.Items.OfType<DupRow>().Count(row => row.KeepVisibility == Visibility.Visible) == 1,
                        "checking every copy keeps one member of the set");
                    dupes.ClearMarks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(marks.All(box => box.IsChecked == false) && !dupes.CopyActions.IsVisible, "Clear marks unchecks the copies and hides their actions");
                }
                Children<Button>(dupes.SelectTools).Single(button => Equals(button.Content, "Mark"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dupes.RemoveBtn.IsEnabled && dupes.LinkBtn.IsEnabled && Marks().Count(box => box.IsChecked == true) == 2,
                    "the keep rule checks extra copies and enables both actions");
                dupes.UpdateLayout();
                Check(AboveList(dupes.Results, dupes.RemoveBtn, dupes) && AboveList(dupes.Results, dupes.LinkBtn, dupes),
                    "Duplicate removal and hard-link actions sit below the results");
                CheckAlignment(dupes, "Marked duplicates");
                await main.Capture(output + ".duplicates.png");
                double previousWidth = main.Width;
                main.Width = main.MinWidth;
                await main.Dispatcher.InvokeAsync(main.UpdateLayout, DispatcherPriority.ApplicationIdle);
                dupes.ClearMarks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var button = dupes.MarkTools.More;
                Check(button.IsVisible && !dupes.KeepRule.IsVisible && dupes.SelectTools.ActualHeight <= button.ActualHeight + 5,
                    "marking controls share one line at minimum width");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var oldest = button.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Keep oldest"));
                oldest.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                button.ContextMenu.IsOpen = false;
                main.Width = previousWidth;
                await main.Dispatcher.InvokeAsync(main.UpdateLayout, DispatcherPriority.ApplicationIdle);
                Check(dupes.KeepRule.Choices[1].IsChecked == true && Marks().Count(box => box.IsChecked == true) == 2 &&
                    dupes.RemoveBtn.IsEnabled && dupes.LinkBtn.IsEnabled, "the compact marking menu applies the chosen rule and keeps it across resizing");
                dupes.ClearList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dupes.Results.Items.Count == 0 && !dupes.RemoveBtn.IsEnabled && !dupes.LinkBtn.IsEnabled &&
                    copies.All(File.Exists) && moreCopies.All(File.Exists),
                    "Clear list discards duplicate results and selection while preserving the copies on disk");
            }
            dupes.SetLocations(secondLocation);
            await dupes.RunSearchForTest();
            Check(dupes.ResultSummary.Text.StartsWith("1 set containing 2 files") &&
                dupes.ResultSummary.Text.Contains(Core.Format.Bytes(3 * UI.Controls.SizePicker.Megabyte)),
                "switching locations searches the new selection and discards the first selection's results");
            dupes.SetLocations(bothLocations);
            await dupes.RunSearchForTest();
            Check(dupes.ResultSummary.Text.StartsWith("2 sets containing 4 files") && ReferenceEquals(state.Tree, oldDuplicateIndex),
                "adding a location searches both selections without changing Explore's index");

            Children<Button>(dupes.SelectTools).Single(b => Equals(b.Content, "Mark")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var marked = dupes.Results.Items.OfType<DupRow>().Where(row => row.File?.Selected == true).Select(row => row.File.Path).ToArray();
            var generated = copies.Concat(moreCopies).ToArray();
            if (marked.Length != 2 || !marked.All(generated.Contains)) throw new InvalidOperationException("Expected two generated test copies.");
            bool warned = false;
            var answerCopies = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            answerCopies.Tick += (sender, args) =>
            {
                var dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(window => window.IsVisible);
                if (dialog == null) return;
                if (dialog.Title == "Move copies to the Recycle Bin?" &&
                    Children<ListBox>(dialog).SelectMany(l => l.Items.OfType<string>()).OrderBy(p => p).SequenceEqual(marked.OrderBy(p => p)))
                    Children<Button>(dialog).Single(b => Equals(b.Content, "Move to Recycle Bin")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                {
                    string body = string.Join(" ", Children<TextBlock>(dialog).Select(t => t.Text));
                    warned = dialog.Title == "Some copies were skipped" && body.Contains(marked[0]) && body.Contains("in use");
                    dialog.Close();
                }
            };
            answerCopies.Start();
            try
            {
                using (File.Open(marked[0], FileMode.Open, FileAccess.Read, FileShare.None)) await dupes.RecycleForTest();
            }
            finally { answerCopies.Stop(); }
            Check(warned && generated.All(path => File.Exists(path) == (path != marked[1])),
                "Duplicates identifies the locked copy and recycles just the verified copy in the other group");
            foreach (var item in Core.Recover.RecycleBinList.ForDrive(Path.GetPathRoot(folder)).Items)
                if (item.Present && marked.Contains(item.Original)) Check(Core.Recover.RecycleBinList.PutBack(item, out _), "restore recycled duplicate");

            var log = main.Dispatcher.InvokeAsync(() =>
            {
                var dialog = main.OwnedWindows.OfType<Window>().SingleOrDefault(window => window.IsVisible && window.Title == "Action log");
                dialog?.Close();
                return dialog != null;
            }, DispatcherPriority.ApplicationIdle);
            main.ActionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(main.StatusBar.IsAncestorOf(main.ActionLog) && await log, "the window footer opens the Action log");
            main.ShowView("delete");

            await FinderScans(main, folder, Check);
            Settings.Current.SetPageSize(PagedList.FilePicker, oldPageSize);
            state.SetTree(previous, previousFolder);
            if (File.Exists(topFile)) File.Delete(topFile);
            if (File.Exists(nestedFile)) File.Delete(nestedFile);
            if (Directory.Exists(nested)) Directory.Delete(nested);
            File.Delete(outsider);
            File.Delete(unlisted);
            foreach (string path in copies) File.Delete(path);
            Directory.Delete(duplicatesFolder);
            foreach (string path in moreCopies) File.Delete(path);
            Directory.Delete(secondLocation);
            Directory.Delete(other);
            foreach (string path in files) if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(samples)) Directory.Delete(samples);
            if (Directory.Exists(emptyFolder)) Directory.Delete(emptyFolder);
            Directory.Delete(folder);
            report.Add(report.Any(s => s.StartsWith("FAIL")) ? "DELETE PANE FAILED" : "DELETE PANE PASSED");
            File.WriteAllLines(output + ".delete.txt", report);
        }

        static void CapturePicker(FrameworkElement card, Window finder, string path)
        {
            var dpi = VisualTreeHelper.GetDpi(card);
            var transform = card.TransformToAncestor(finder);
            var size = transform.TransformBounds(new Rect(card.RenderSize)).Size;
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
                drawing.DrawRectangle(new VisualBrush(card), null, new Rect(size));
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi.DpiScaleX),
                (int)Math.Ceiling(size.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
                PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) png.Save(file);
        }

        static async Task CheckRenameDrive(MainWindow main, Action<bool, string> check, string output)
        {
            const string drive = @"Q:\", other = @"R:\", target = drive + "|" + other;
            const Core.NodeFlags dir = Core.NodeFlags.Directory;
            var builder = new Core.TreeBuilder(12, 256, false);
            int root = builder.AddNode(-1, drive, dir);
            builder.AddNode(root, "$RECYCLE.BIN", dir);
            builder.AddNode(root, "System Volume Information", dir);
            builder.AddNode(root, "Linked", dir | Core.NodeFlags.Junction);
            int system = builder.AddNode(root, "System", dir | Core.NodeFlags.System);
            builder.AddNode(system, "Child", dir);
            builder.AddNode(root, "Photos", dir);
            builder.AddNode(root, "Music", dir);
            int file = builder.AddNode(root, "sample.txt", Core.NodeFlags.None);
            builder.Size[file] = builder.Alloc[file] = 100;
            var first = Core.FileTree.Build(builder, root, drive);
            builder = new Core.TreeBuilder(1, 32, false);
            int second = builder.AddNode(-1, other, dir);
            var tree = Core.FileTree.Combine(new[] { (first, root, drive), (Core.FileTree.Build(builder, second, other), second, other) },
                target, Core.SizeMetric.OnDisk, 30);
            var scans = AppState.I.Trees;
            scans.TryGetValue(target, out var previous);
            scans[target] = tree;
            try
            {
                foreach (bool listed in new[] { false, true })
                {
                    var picker = ScanSetDialog.AddItems(main, target, listed ? new[] { drive + "Music" } : null, deleting: false);
                    var answer = main.Dispatcher.InvokeAsync(async () =>
                    {
                        var window = main.OwnedWindows.OfType<Window>().Single(Adding);
                        try
                        {
                            var list = Children<ListView>(window).Single();
                            for (int i = 0; i < 150 && list.Items.Count == 0; i++) await Task.Delay(20);
                            window.UpdateLayout();
                            var add = AddButton(window);
                            var row = list.Items.Cast<object>().Single(item => RowName(item) == drive);
                            var container = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(row);
                            check(Children<UI.Controls.ItemIcon>(container).Single().Symbol.Shape == Visuals.Icon("ItemDrive") &&
                                Children<TextBlock>(container).Any(t => t.IsVisible && t.Text == "Contents only"),
                                "a drive keeps its kind and offers only its contents for renaming");
                            check(Tick(list, row) && Chosen(window) == 1 && !add.IsEnabled && Option(window, "The folder itself").IsChecked == true &&
                                Children<TextBlock>(window).Any(t => t.IsVisible && t.Text.StartsWith("A drive can’t be renamed.")),
                                "the drive itself adds nothing and says why");
                            string mode = listed ? "Folders inside with subfolders" : "Folders inside";
                            Set(Option(window, "The folder itself"), false);
                            Set(Option(window, "Folders inside"), true);
                            Set(Option(window, "Include subfolders"), listed);
                            await Counted(add);
                            for (int i = 0; i < 150 && !add.IsEnabled; i++) await Task.Delay(20);
                            check(add.IsEnabled && Equals(add.Content, "Add 2 items"), mode + " counts only eligible folders");
                            window.UpdateLayout();
                            if (!listed) CapturePicker(picker.Card, window, output + ".drive.png");
                            await Accept(window);
                        }
                        finally { if (window.IsVisible) window.Close(); }
                    }).Task.Unwrap();
                    picker.Show();
                    await answer;
                    var paths = picker.Search.Selected.Select(tree.GetPath);
                    check(new HashSet<string>(paths).SetEquals(new[] { drive + "Photos", listed ? drive + @"System\Child" : drive + "Music" }),
                        "drive contents skip protected and listed folders, retaining eligible children");
                }
            }
            finally
            {
                if (previous == null) scans.Remove(target);
                else scans[target] = previous;
            }
        }

        static async Task FinderScans(MainWindow main, string scratch, Action<bool, string> check)
        {
            var state = AppState.I;
            var original = state.Tree;
            string originalFolder = state.FolderTarget;
            string first = Directory.CreateDirectory(Path.Combine(scratch, "Finder first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(scratch, "Finder second")).FullName;
            string target = Core.ScanSet.Canonical(new[] { first, second });
            string absent = Path.Combine(scratch, "Finder missing");
            string withMissing = Core.ScanSet.Canonical(new[] { first, second, absent });
            string one = Path.Combine(first, "one.txt");
            string two = Path.Combine(second, "two.txt");
            string later = Path.Combine(second, "later.txt");
            var tied = Enumerable.Range(0, 41).Select(i => Path.Combine(first, $"tied-{i}.tmp")).ToArray();
            File.WriteAllText(one, "one");
            File.WriteAllText(two, "two");

            string data = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            bool disabled = Settings.Disabled;
            var method = Settings.Current.ScanWith;
            bool reopen = Settings.Current.ReopenLastScan;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(scratch, "finder-data"));
            Settings.Disabled = false;
            Settings.Current.ScanWith = Core.Scanning.ScanMethod.Enumerate;
            Settings.Current.ReopenLastScan = true;

            async Task<Core.FileTree> Find(Func<Window, FindFilesDialog, Task> interact)
            {
                var picker = ScanSetDialog.AddItems(main, target, null, deleting: false);
                var interaction = main.Dispatcher.InvokeAsync(async () =>
                {
                    var window = main.OwnedWindows.OfType<Window>().FirstOrDefault(Adding);
                    if (window == null) { check(false, "the multi-location finder opens"); return; }
                    try { await interact(window, picker.Search); }
                    finally { window.Close(); }
                }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
                picker.Show();
                await interaction;
                return picker.Search.Tree;
            }

            async Task WaitFor(Func<bool> done)
            {
                for (int i = 0; i < 250 && !done(); i++) await Task.Delay(20);
            }

            try
            {
                var options = Settings.Current.ScanOptionsFor(target);
                var parts = new[] { first, second };
                foreach (var path in parts)
                {
                    var part = Settings.Current.ScanOptionsFor(path);
                    part.LimitToFolder = true;
                    var indexed = await Task.Run(() => Core.Scanning.ScanEngine.Scan(part, new Core.Scanning.ScanProgress(), default));
                    state.Trees[path] = indexed;
                    if (path == first)
                    {
                        var partial = await ToolFileSource.OpenIndex(options, null, saved: false, default);
                        check(partial.Missing == second && partial.Parts.Count == 1 && partial.Parts[0].Tree == indexed,
                            "only the unscanned location needs a disk read");
                        var supplement = Settings.Current.ScanOptionsFor(partial.Missing);
                        supplement.LimitToFolder = true;
                        var fresh = await Task.Run(() => partial.Scan(target, supplement, new Core.Scanning.ScanProgress(), default));
                        check(fresh.Target == second && partial.Tree.FindByPath(one) >= 0 && partial.Tree.FindByPath(two) >= 0,
                            "one new scan completes the selection without relabeling the older results");
                    }
                }
                var incomplete = Core.FileTree.Combine(parts.Select(path => (state.Trees[path], state.Trees[path].Root, path)).ToArray(),
                    withMissing, options.Metric, options.RecentDays);
                incomplete.MissingParts = new[] { absent };
                state.SetTree(incomplete);
                var add = ScanSetDialog.AddItems(main, null, null, deleting: false);
                var dismiss = main.Dispatcher.InvokeAsync(async () =>
                {
                    var window = main.OwnedWindows.OfType<Window>().Single(Adding);
                    try
                    {
                        await WaitFor(() => Children<Button>(window).Any(b => b.IsVisible && Equals(b.Content, "Scan now")));
                        check(add.Search?.Source == withMissing && Children<TextBlock>(window).Any(t => t.IsVisible &&
                            t.Text.Contains("Scan now") && t.Text.Contains("Finder missing")),
                            "a partial Explore scan starts at the same location and offers to read only its missing folder");
                        Children<Button>(window).Single(b => Equals(b.ToolTip, "Close (Esc)")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        check(!window.IsVisible, "the header closes Add without starting a scan");
                    }
                    finally { if (window.IsVisible) window.Close(); }
                }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
                add.Show();
                await dismiss;
                state.SetTree(original, originalFolder);
                state.Trees.Remove(withMissing);
                File.WriteAllText(later, "after both scans");
                await Find(async (window, finder) =>
                {
                    await WaitFor(() => finder.Tree != null && Children<ListView>(window).Single().Items.Count > 0);
                    check(finder.Tree?.FindByPath(one) >= 0 && finder.Tree.FindByPath(two) >= 0 && finder.Tree.FindByPath(later) < 0 &&
                        Children<TextBlock>(window).Any(t => t.IsVisible && t.Text.StartsWith("Oldest scan from ")),
                        "the finder joins independent scans without another disk scan and displays their oldest date");
                });
                File.Delete(later);
                foreach (var path in parts) state.Trees.Remove(path);

                var scanned = await Find(async (window, finder) =>
                {
                    check(finder.Tree == null, "nothing is scanned until it is asked for");
                    await StartUncached(window, check);
                    var list = Children<ListView>(window).Single();
                    await WaitFor(() => finder.Tree != null && list.Items.Count > 0);
                    check(finder.Tree?.FindByPath(one) >= 0 && finder.Tree.FindByPath(two) >= 0,
                        "the finder scans both uncached locations");
                });
                check(scanned != null && state.Trees.TryGetValue(target, out var cached) && ReferenceEquals(cached, scanned) &&
                    ReferenceEquals(state.Tree, original) && state.FolderTarget == originalFolder,
                    "the scan enters the shared cache without moving Explore");

                File.WriteAllText(later, "new");
                var refreshed = await Find(async (window, finder) =>
                {
                    var list = Children<ListView>(window).Single();
                    await WaitFor(() => finder.Tree != null && list.Items.Count > 0);
                    check(scanned != null && ReferenceEquals(scanned, finder.Tree) && finder.Tree.FindByPath(later) < 0,
                        "reopening the finder reuses the cached set");
                    var refresh = Children<Button>(window).Single(b => Equals(b.Content, "Refresh scan"));
                    Children<UI.Controls.SearchBox>(window).Single().Text = Path.GetFileName(one);
                    await WaitFor(() => list.Items.Count == 1 && RowName(list.Items[0]) == Path.GetFileName(one));
                    bool marked = list.Items.Count == 1 && Tick(list, list.Items[0]);
                    refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(Equals(refresh.Content, "Stop scan") && Loading.GetShowBar(window),
                        "refresh starts a stoppable scan with an activity indicator");
                    await WaitFor(() => Equals(refresh.Content, "Refresh scan") && list.Items.Count > 0);
                    // What was marked is found again by its path, so no pick points into the scan that was replaced.
                    check(marked && finder.Tree?.FindByPath(later) >= 0 && !ReferenceEquals(finder.Tree, scanned) && Chosen(window) == 1 &&
                        finder.Selected.SequenceEqual(new[] { finder.Tree.FindByPath(one) }),
                        "a full refresh discovers new files and finds the items to add again in the new scan");
                });
                await main.OpenLocations("explore", target);
                check(refreshed != null && ReferenceEquals(state.Tree, refreshed), "Explore opens the scan from the finder without scanning again");

                Core.FileTree saved = null;
                await WaitFor(() =>
                {
                    saved = Core.ScanCache.LoadComplete(target, refreshed?.Metric ?? Core.SizeMetric.OnDisk, Settings.Current.RecentDays);
                    return saved?.FindByPath(later) >= 0;
                });
                check(saved?.FindByPath(later) >= 0, "the refreshed set is saved to disk");

                File.Delete(later);
                state.SetTree(original, originalFolder);
                state.Trees.Remove(target);
                var childOptions = Settings.Current.ScanOptionsFor(second);
                var disabledCache = await ToolFileSource.OpenIndex(childOptions, null, saved: false, default);
                var savedParent = await ToolFileSource.OpenIndex(childOptions, null, saved: true, default);
                check(disabledCache.Tree == null && savedParent.Tree?.FromCache == true &&
                    savedParent.Roots.SequenceEqual(new[] { savedParent.Tree.FindByPath(second) }) && savedParent.Tree.FindByPath(later) >= 0,
                    "saved scan reuse respects the setting and limits a wider scan to the chosen folder");
                await Find(async (window, finder) =>
                {
                    var list = Children<ListView>(window).Single();
                    await WaitFor(() => finder.Tree != null && list.Items.Count > 0);
                    var refresh = Children<Button>(window).Single(b => Equals(b.Content, "Refresh scan"));
                    var scanTime = Children<TextBlock>(window).FirstOrDefault(t => t.IsVisible &&
                        t.Text.StartsWith("Using scan from ", StringComparison.Ordinal));
                    check(finder.Tree?.FromCache == true && finder.Tree.FindByPath(later) >= 0 && scanTime != null &&
                        ReferenceEquals(scanTime.Parent, refresh.Parent) &&
                        scanTime.TranslatePoint(new Point(scanTime.ActualWidth, 0), refresh).X <= 0,
                        "the finder reopens the saved scan and shows its date beside Refresh scan");
                });
                state.Trees.Remove(target);
                await main.OpenLocations("explore", target);
                check(state.Tree?.FromCache == true && state.Tree.FindByPath(later) >= 0,
                    "Explore reopens the saved finder scan after the memory cache is cleared");
                await Find(async (window, finder) =>
                {
                    var refresh = Children<Button>(window).Single(b => Equals(b.Content, "Refresh scan"));
                    var beforeStop = finder.Tree;
                    refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitFor(() => Equals(refresh.Content, "Refresh scan"));
                    check(beforeStop != null && ReferenceEquals(finder.Tree, beforeStop) &&
                        state.Trees.TryGetValue(target, out var kept) && ReferenceEquals(kept, beforeStop),
                        "stopping a refresh restores the previous finder results and keeps the shared scan");
                });

                // The on-disk file has already gone. A search reads the scan as it is now, so one that has
                // changed since the last opening gives the new count.
                await Find(async (window, finder) =>
                {
                    await WaitFor(() => finder.Tree != null);
                    Children<UI.Controls.SearchBox>(window).Single().Text = ".txt";
                    await WaitFor(() => Children<TextBlock>(window).Any(t => t.Text == "3 matching items"));
                    check(Children<TextBlock>(window).Any(t => t.Text == "3 matching items"), "a search counts every match below the locations");
                    finder.Tree.Remove(finder.Tree.FindByPath(later));
                });
                await Find(async (window, finder) =>
                {
                    await WaitFor(() => finder.Tree != null);
                    Children<UI.Controls.SearchBox>(window).Single().Text = ".txt";
                    await WaitFor(() => Children<TextBlock>(window).Any(t => t.Text == "2 matching items"));
                    check(Children<TextBlock>(window).Any(t => t.Text == "2 matching items"),
                        "a changed tree is searched as it is now when Add opens again");
                });

                var info = Core.ScanCache.Find(target);
                if (info == null) check(false, "the saved scan is available for cache validation");
                else
                {
                    Core.ScanCache.SaveFile(original, info.File, rememberBlocks: false);
                    check(Core.ScanCache.LoadComplete(target, original.Metric, original.RecentDays) == null,
                        "the shared cache rejects a scan saved under the wrong location");
                    File.WriteAllText(info.File, "Damaged test cache");
                    check(Core.ScanCache.LoadComplete(target, original.Metric, original.RecentDays) == null,
                        "the shared cache skips a damaged scan");
                }

                foreach (string path in tied) File.WriteAllText(path, "a");
                state.Trees[target] = await Task.Run(() => Core.Scanning.ScanEngine.Scan(options, new Core.Scanning.ScanProgress(), default));
                state.SetTree(state.Trees[target]);
                await Find(async (window, finder) =>
                {
                    var list = Children<ListView>(window).Single();
                    var pager = Children<UI.Controls.ResultPager>(window).Single();
                    var next = Children<Button>(pager).Single(b => Equals(b.Content, "Next"));
                    var search = Children<UI.Controls.SearchBox>(window).Single();
                    search.Text = "tied-";
                    await WaitFor(() => Children<TextBlock>(window).Any(t => t.Text == "41 matching items"));
                    // Only the first pages are in order so far: taking every match reads the rest, without a row for each.
                    var add = AddButton(window);
                    Children<Button>(window).Single(b => Equals(b.Content, "Add all matching")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitFor(() => Chosen(window) == 1);
                    await Counted(add);
                    check(Chosen(window) == 1 && Equals(add.Content, "Add 41 items") && finder.Selected.Distinct().Count() == 41,
                        "Add all matching takes every page of results as one item to add");
                    bool one = Tick(list, list.Items[0], false);
                    await Counted(add);
                    check(one && Equals(add.Content, "Add 40 items") && finder.Selected.Length == 40, "a row can be left out of the results taken whole");
                    var seen = new List<string>();
                    for (int page = 0; page < 21; page++)
                    {
                        window.UpdateLayout();
                        seen.AddRange(Children<TextBlock>(list).Where(t => t.Text.StartsWith("tied-")).Select(t => t.Text));
                        if (!next.IsEnabled) break;
                        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitFor(() => pager.IsEnabled);
                    }
                    check(!next.IsEnabled && seen.Count == 41 && seen.Distinct().Count() == 41,
                        "expanding the ordered pages keeps every size tie exactly once through the last page");
                });
            }
            finally
            {
                Settings.Disabled = disabled;
                Settings.Current.ScanWith = method;
                Settings.Current.ReopenLastScan = reopen;
                state.Trees.Remove(target);
                state.Trees.Remove(withMissing);
                state.Trees.Remove(first);
                state.Trees.Remove(second);
                state.SetTree(original, originalFolder);
                main.ShowView("delete");
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", data);
                File.Delete(one);
                File.Delete(two);
                File.Delete(later);
                foreach (string path in tied) File.Delete(path);
                Directory.Delete(first);
                Directory.Delete(second);
                string testData = Path.Combine(scratch, "finder-data");
                if (Directory.Exists(testData)) Directory.Delete(testData, recursive: true);
            }
        }
    }
}
