using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        /// <summary>
        /// Into one drive of a combined scan and back to both, first with the drives open, then with a folder of 150,000
        /// files open on each: Explore's list then lists that drive alone, and both again (with what was open) on the
        /// way back.
        /// </summary>
        async Task<string> TimeDriveSwitch()
        {
            const int count = 150000;
            string target = @"T:\|U:\";
            var b = new TreeBuilder(2 * count + 8, 2 * count * 12, false);
            int root = b.AddNode(-1, ScanSet.Label(target), NodeFlags.Directory);
            int[] drives = new int[2];
            for (int d = 0; d < 2; d++)
            {
                drives[d] = b.AddNode(root, d == 0 ? @"T:\" : @"U:\", NodeFlags.Directory);
                int folder = b.AddNode(drives[d], "Files", NodeFlags.Directory);
                for (int i = 0; i < count; i++)
                {
                    int file = b.AddNode(folder, i + ".txt", NodeFlags.None);
                    b.Size[file] = b.Alloc[file] = 4096;
                }
            }
            var tree = FileTree.Build(b, root, ScanSet.Label(target));
            tree.Parts = ScanSet.Parts(target);
            tree.RequestedPath = target;
            AppState.I.SetTree(tree);
            ShowView("explore");
            var page = GetView<ExploreView>("explore");
            double Median(List<double> times) { times.Sort(); return (times[3] + times[4]) / 2; }
            async Task<string> Switch(int depth)
            {
                await page.ChangeDepth(depth);
                page.UpdateLayout();
                int both = page.TreeList.Items.Count, one = 0;
                var into = new List<double>();
                var back = new List<double>();
                var intoLayout = new List<double>();
                var backLayout = new List<double>();
                for (int i = 0; i < 9; i++)
                {
                    foreach (bool going in new[] { true, false })
                    {
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        var clock = Stopwatch.StartNew();
                        if (going) AppState.I.Navigate(drives[0]);
                        else AppState.I.GoUp();
                        double moved = clock.Elapsed.TotalMilliseconds;
                        page.UpdateLayout();
                        clock.Stop();
                        if (going) one = page.TreeList.Items.Count;
                        else if (page.TreeList.Items.Count != both) throw new InvalidOperationException("Back to both drives lost open folders.");
                        if (i == 0) continue;
                        (going ? into : back).Add(clock.Elapsed.TotalMilliseconds);
                        (going ? intoLayout : backLayout).Add(clock.Elapsed.TotalMilliseconds - moved);
                    }
                }
                return $"into one drive of two {Median(into):F2} ms ({one:N0} rows listed; window layout {Median(intoLayout):F2} ms of it), " +
                       $"back to both {Median(back):F2} ms ({both:N0} rows; layout {Median(backLayout):F2} ms)";
            }
            string closed = await Switch(2);
            string open = await Switch(3);
            return $"Drives open, big folders closed: {closed}. With the {count:N0} files open on each: {open}. Median of 8, with the charts.";
        }

        async Task<string> TimeExploreRows()
        {
            string drives = await TimeDriveSwitch();
            const int count = 300000;
            var b = new TreeBuilder(count + 2, count * 12, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = b.AddNode(root, "Files", NodeFlags.Directory);
            for (int i = 0; i < count; i++)
            {
                int file = b.AddNode(folder, i + ".txt", NodeFlags.None);
                b.Size[file] = b.Alloc[file] = 4096;
            }
            var tree = FileTree.Build(b, root, @"T:\");
            AppState.I.SetTree(tree);
            ShowView("explore");
            var page = GetView<ExploreView>("explore");
            var row = page.TreeList.Items.Cast<TreeRow>().Single(r => r.Node == folder);
            var opens = new List<double>();
            var closes = new List<double>();
            for (int i = 0; i < 9; i++)
            {
                foreach (bool open in new[] { true, false })
                {
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    var item = (ListViewItem)page.TreeList.ItemContainerGenerator.ContainerFromItem(row);
                    var button = Find<Button>(item, child => child.DataContext == row);
                    var clock = Stopwatch.StartNew();
                    button.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    page.UpdateLayout();
                    clock.Stop();
                    if (row.IsExpanded != open || page.TreeList.Items.Count != (open ? count + 2 : 2))
                        throw new InvalidOperationException("The chevron did not change the expected rows.");
                    if (i > 0) (open ? opens : closes).Add(clock.Elapsed.TotalMilliseconds);
                }
            }
            double Median(List<double> times) { times.Sort(); return (times[3] + times[4]) / 2; }
            string report = $"Expand {Median(opens):F2} ms, collapse {Median(closes):F2} ms ({count:N0} files, median of 8, including window layout).";
            var itemAtTop = (ListViewItem)page.TreeList.ItemContainerGenerator.ContainerFromItem(row);
            var toggle = Find<Button>(itemAtTop, child => child.DataContext == row);
            toggle.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            page.UpdateLayout();
            foreach (int index in new[] { 0, 249, 250, count / 2, count - 1 })
            {
                var child = (TreeRow)page.TreeList.Items[index + 2];
                if (child.Node != tree.ChildList[tree.ChildStart[folder] + index])
                    throw new InvalidOperationException($"Incorrect file at {index}.");
                page.TreeList.ScrollIntoView(child);
                await Dispatcher.InvokeAsync(page.UpdateLayout, DispatcherPriority.ApplicationIdle);
                if (page.TreeList.ItemContainerGenerator.ContainerFromItem(child) == null)
                    throw new InvalidOperationException($"Scrolling did not reach file {index}.");
            }
            int last = tree.ChildList[tree.ChildStart[folder] + count - 1];
            AppState.I.Select(last);
            await Dispatcher.InvokeAsync(page.UpdateLayout, DispatcherPriority.ApplicationIdle);   // the list follows once the chart is drawn
            if ((page.TreeList.SelectedItem as TreeRow)?.Node != last || page.CreatedRows > 1000)
                throw new InvalidOperationException("Revealing the final file lost selection or materialized the folder.");
            report += $" Scrolled to the final file with {page.CreatedRows:N0} row objects.";
            AppState.I.Select(folder);
            await Dispatcher.InvokeAsync(page.UpdateLayout, DispatcherPriority.ApplicationIdle);   // let the list follow the selection back up too
            itemAtTop = (ListViewItem)page.TreeList.ItemContainerGenerator.ContainerFromItem(row);
            if (itemAtTop == null || !itemAtTop.IsSelected) throw new InvalidOperationException("The selected folder did not come back into view.");
            toggle = Find<Button>(itemAtTop, child => child.DataContext == row);
            var clockDeep = Stopwatch.StartNew();
            toggle.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            page.UpdateLayout();
            if (page.TreeList.Items.Count != 2) throw new InvalidOperationException("Collapse left descendants visible.");
            report += $" Collapse after scrolling: {clockDeep.Elapsed.TotalMilliseconds:F2} ms.";
            bool hide = Settings.Current.HideEmptyFolders;
            try
            {
                Settings.Current.HideEmptyFolders = true;
                var header = Find<GridViewColumnHeader>(page.TreeList, h => h.Column == page.NameColumn);
                var sorts = new List<double>();
                for (int i = 0; i < 9; i++)
                {
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    var clock = Stopwatch.StartNew();
                    header.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
                    page.UpdateLayout();
                    clock.Stop();
                    if (page.TreeList.Items.Count != 2 || !((TreeRow)page.TreeList.Items[1]).HasChildren)
                        throw new InvalidOperationException("Sorting lost or expanded the collapsed folder.");
                    if (i > 0) sorts.Add(clock.Elapsed.TotalMilliseconds);
                }
                report += $" Sort by name with the wide folder collapsed and empty folders hidden: {Median(sorts):F2} ms.";
            }
            finally { Settings.Current.HideEmptyFolders = hide; }
            return report + " " + drives;
        }

        async Task<string> CheckLocationSwitch(string scratch)
        {
            if (Directory.Exists(scratch)) throw new IOException("The location check needs a new scratch folder.");
            var report = new List<string>();
            void Check(bool ok, string what) => report.Add((ok ? "PASS  " : "FAIL  ") + what);
            void CheckLocationButton(FrameworkElement page, Button locations, string view)
            {
                Check(locations.IsVisible && locations.ActualWidth > 0 && locations.ActualHeight > 0 &&
                    (PageLocation.Content == locations) && ScopeBand.IsVisible &&
                    Find<Button>(page, button => Equals(button.Content, "This PC") && button.IsVisible) == null,
                    $"{view} has one location picker with no duplicate This PC shortcut.");
            }

            // The drive letters exist only in this tree. The real scans below read new scratch folders.
            var b = new TreeBuilder(5, 4096, false);
            string target = @"D:\|G:\";
            int root = b.AddNode(-1, ScanSet.Label(target), NodeFlags.Directory);
            int d = b.AddNode(root, @"D:\", NodeFlags.Directory), g = b.AddNode(root, @"G:\", NodeFlags.Directory);
            int file = b.AddNode(d, "D-file.txt", NodeFlags.None);
            int nested = b.AddNode(d, "Nested", NodeFlags.Directory);
            b.AddNode(g, "G-file.txt", NodeFlags.None);
            var tree = FileTree.Build(b, root, ScanSet.Label(target));
            tree.Parts = ScanSet.Parts(target);
            tree.RequestedPath = target;
            AppState.I.SetTree(tree);
            await OpenLocations("explore", @"G:\");
            await OpenLocations("explore", @"D:\");
            var page = GetView<ExploreView>("explore");
            page.UpdateLayout();
            CheckLocationButton(page, page.Locations, "Explore");
            var rows = page.TreeList.Items.Cast<TreeRow>().ToList();
            async Task<ListViewItem> Item(int node)
            {
                var row = rows.First(r => r.Node == node);
                page.TreeList.ScrollIntoView(row);
                await page.Dispatcher.InvokeAsync(page.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                return (ListViewItem)page.TreeList.ItemContainerGenerator.ContainerFromItem(row);
            }
            Check(AppState.I.Folder == d && AppState.I.Selected == d && rows.Single(r => r.Node == d).IsExpanded &&
                rows[0].Node == d && rows.All(r => tree.IsAncestorOrSelf(d, r.Node)) &&
                !UpBtn.IsEnabled && !AppState.I.CanGoBack && AutomationProperties.GetName(page.Locations).EndsWith(@"D:\"),
                "Selecting D after G shows only D and its files, with navigation rooted at D.");
            var folderItem = await Item(d);
            bool folderHand = folderItem?.Cursor == Cursors.Hand;
            var fileItem = await Item(file);
            Check(folderHand && fileItem != null && fileItem.Cursor != Cursors.Hand,
                $"The folder and file rows use their expected cursors (folder {folderItem?.Cursor?.ToString() ?? "default"}, file {(fileItem == null ? "unavailable" : fileItem.Cursor?.ToString() ?? "default")}).");
            ShowView("changes");
            var changes = GetView<GrowthView>("changes");
            Check(AutomationProperties.GetName(changes.Locations).EndsWith(@"D:\") && ReferenceEquals(AppState.I.Tree, tree),
                "Changes uses the selected drive within the combined scan.");
            ShowView("rename");
            var rename = GetView<RenameView>("rename");
            Check(!PaneHeader.IsVisible && PageLocation.Content == null && rename.EmptyPreview.Visibility == Visibility.Visible,
                "Rename starts with an empty preview and no shared location toolbar.");
            string sample = Path.GetTempFileName();
            try
            {
                rename.AddPaths(new[] { sample });
                for (int i = 0; i < 100 && rename.List.Items.Count == 0; i++) await Task.Delay(20);
                await OpenLocations("explore", @"G:\");
                ShowView("rename");
                Check(!PaneHeader.IsVisible && rename.List.Items.Count == 1 && Equals(rename.List.Items[0].GetType().GetProperty("Folder").GetValue(rename.List.Items[0]), Path.GetDirectoryName(sample)),
                    "An explicit Rename preview keeps its source when Explore moves to another drive.");
                rename.ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 100 && rename.List.Items.Count != 0; i++) await Task.Delay(20);
                Check(!PaneHeader.IsVisible && AppState.I.Folder == g && rename.EmptyPreview.Visibility == Visibility.Visible,
                    "Clearing Rename empties only its worklist and preserves the browsed drive.");
            }
            finally { File.Delete(sample); }
            await OpenLocations("explore", @"D:\Nested");
            AppState.I.GoUp();
            Check(AppState.I.Folder == nested && page.TreeList.Items.Count == 1 && StatusLeft.Text.StartsWith(@"D:\Nested"),
                "An individual folder stays rooted there, including Up and the status bar.");
            ShowView("changes");
            UpdateLayout();
            CheckLocationButton(changes, changes.Locations, "Changes");
            Check(AutomationProperties.GetName(changes.Locations).EndsWith(@"D:\Nested") &&
                AppState.I.Folder == nested && Find<TextBlock>(changes, text => text.Text == @"Only scans of D:\Nested are compared here.") != null &&
                Find<TextBlock>(changes, text => text.Text == @"G:\") == null,
                "Changes uses the nested folder in both the header and history.");
            var checkDialog = Dispatcher.InvokeAsync(async () =>
            {
                for (int i = 0; i < 200 && OwnedWindows.Count == 0; i++) await Task.Delay(20);
                var dialog = OwnedWindows.Cast<Window>().SingleOrDefault();
                try
                {
                    var remove = dialog == null ? null : Find<Button>(dialog, b => AutomationProperties.GetName(b) == @"Remove D:\Nested");
                    Check(remove != null && Find<TextBlock>(dialog, t => t.Text == "Nested" && t.Parent is FrameworkElement p && Equals(p.ToolTip, @"D:\Nested")) != null,
                        "Change location opens with the nested folder selected.");
                    if (remove != null)
                    {
                        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var list = Find<ItemsControl>(dialog, c => AutomationProperties.GetName(c) == "Selected folders");
                        Check(list != null && !list.IsVisible && !Find<Button>(dialog, b => b.IsDefault).IsEnabled,
                            "Removing the only folder hides the list and disables the primary action.");
                    }
                }
                finally { dialog?.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            ChangeLocation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await checkDialog;
            await OpenLocations("changes", target, sharedFolder: true);
            Check(AutomationProperties.GetName(changes.Locations).EndsWith(Controls.LocationButton.Label(target)) &&
                AppState.I.Folder == root && ReferenceEquals(AppState.I.Tree, tree),
                "Changes can switch back to the combined history using the same scan.");
            await OpenLocations("explore", target);
            Check(AppState.I.Folder == root && page.TreeList.Items.Count == 3 && page.TreeList.Items.Cast<TreeRow>().Any(r => r.Node == g),
                "Choosing the combined location restores both drives.");

            // Into one drive of the combined scan, as a click on its row, on the chart or on Overview's bar does: the
            // path reads "This PC > G:\", so the list shows G:\ alone - never the other drive's files under that path -
            // and Up lists both drives again with the folders that were open.
            page.UpdateLayout();
            var dChevron = Find<Button>(page.TreeList, b => AutomationProperties.GetName(b) == @"Expand or collapse D:\");
            dChevron?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool dOpen = page.TreeList.Items.Cast<TreeRow>().Any(r => r.Node == nested);
            Actions.ShowInExplore(g);
            UpdateLayout();
            var inG = page.TreeList.Items.Cast<TreeRow>().ToList();
            Check(dOpen && AppState.I.Folder == g && AppState.I.ExploreRoot == root && inG.Count > 0 && inG[0].Node == g &&
                inG.All(r => tree.IsAncestorOrSelf(g, r.Node)) && UpBtn.IsEnabled &&
                Find<Button>(ScopeTrail, button => button.IsVisible && Find<TextBlock>(button, t => t.Text == @"G:\") != null) != null,
                @"Going into G:\ from the combined location lists G:\ alone under the path This PC > G:\, with Up available.");
            UpBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var back = page.TreeList.Items.Cast<TreeRow>().ToList();
            Check(AppState.I.Folder == root && back.Count > 0 && back[0].Node == root && back.Any(r => r.Node == g) && back.Any(r => r.Node == nested),
                "Up from that drive lists both drives again, with the folder opened before still open.");
            page.TreeList.SelectedItem = back.First(r => r.Node == file);
            if (Settings.Current.Chart == ChartKind.Treemap)
            {
                Check(AppState.I.Folder == root && AppState.I.Selected == file && page.TreeList.Items.Cast<TreeRow>().Any(r => r.Node == g),
                    "Selecting a file in Treemap keeps both drives visible until zoom.");
                page.WheelAt(120, new Point(), control: true);
            }
            // Rerooting queues the selection after the chart has drawn.
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var inD = page.TreeList.Items.Cast<TreeRow>().ToList();
            Check(AppState.I.Folder == d && AppState.I.Selected == file &&
                inD.Count > 0 && inD[0].Node == d && inD.All(r => tree.IsAncestorOrSelf(d, r.Node)) &&
                (page.TreeList.SelectedItem as TreeRow)?.Node == file,
                @"Navigating to a file of D:\ in the combined list lists D:\ alone and keeps the file selected.");
            BackBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(AppState.I.Folder == root && page.TreeList.Items.Cast<TreeRow>().Any(r => r.Node == g),
                "Back returns to both drives.");

            var live = new LiveScan(@"D:\One|D:\Two|G:\");
            var part = live.Parts[1];
            part.Progress = new ScanProgress { Bytes = 12288, Method = "Directory enumeration" };
            part.EnumerationStartBytes = 4096;
            live.Parts[2].Ready = tree;
            var preview = new LiveScanView(live, CancellationToken.None);
            ViewHost.Content = preview;
            preview.Open(live.Target);
            for (int i = 0; i < 100 && !preview.HasListingForTest; i++) { preview.Tick(); await Task.Delay(20); }
            preview.UpdateLayout();
            CheckLocationButton(preview, preview.ScanLocations, "Live scan");
            bool RowHas(int i, string name, string size, string status)
            {
                var row = preview.Entries.ItemContainerGenerator.ContainerFromIndex(i) as ListViewItem;
                return row?.Cursor == Cursors.Hand && new[] { name, size, status }.All(text => Find<TextBlock>(row, t => t.Text == text) != null);
            }
            Check(RowHas(0, part.Path, Format.Bytes(8192), "Scanning") && RowHas(1, @"G:\", Format.Bytes(0), "Ready") &&
                RowHas(2, live.Parts[0].Path, "—", "Queued"), "Partial bytes, measured zero and unknown sizes have distinct rows in that order.");
            preview.Open(part.Path);
            Check(UpBtn.IsEnabled, "Up is available while viewing a location in the live preview.");
            UpBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(preview.Folder == live.Target && BackBtn.IsEnabled, "The shared Up button returns to all live locations.");
            BackBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(preview.Folder == part.Path, "The shared Back button restores the previous live location.");

            string first = Directory.CreateDirectory(Path.Combine(scratch, "First")).FullName;
            string next = Directory.CreateDirectory(Path.Combine(scratch, "Next")).FullName;
            string last = Directory.CreateDirectory(Path.Combine(scratch, "Last")).FullName;
            var scanning = StartScanAsync(first, ScanMethod.Enumerate);
            await OpenLocations("explore", @"G:\");
            bool switched = ViewHost.Content == page && AppState.I.Folder == g;
            await scanning;
            Check(switched && ViewHost.Content == page && AppState.I.Tree == tree && AppState.I.Folder == g,
                "Opening existing results leaves the live preview and its completion keeps the chosen drive open.");
            var again = StartScanAsync(first, ScanMethod.Enumerate, forceFull: true);
            var superseded = OpenLocations("explore", next);
            var latest = OpenLocations("explore", last);
            await Task.WhenAll(again, superseded, latest);
            Check(ViewHost.Content == page && AppState.I.Tree?.Target == last && !AppState.I.IsScanning,
                "Two rapid switches away from a running scan finish on the last requested location.");
            await CheckLocationPicker(first, next, Check);
            string absent = Path.Combine(scratch, "Unavailable");
            await StartScanAsync(absent, ScanMethod.Enumerate);
            Check(!AppState.I.IsScanning && AppState.I.Tree.Target == last && ScanError.IsVisible &&
                ScanErrorText.Text.Contains(absent) && OwnedWindows.Count == 0,
                "A failed scan keeps the previous results and names the unavailable folder in the window.");
            DismissScanError_Click(this, null);
            await StartScanAsync(ScanSet.Canonical(new[] { first, next }), ScanMethod.Enumerate);
            await OpenLocations("explore", next);
            await RescanAsync(full: true);
            Check(AppState.I.Tree.Target == next && AppState.I.ExploreRoot == AppState.I.Tree.Root,
                "Refreshing a selected part of a combined scan reads only the selected folder.");
            ShowView("search");
            string added = Path.Combine(next, "refresh-toolbar.txt");
            File.WriteAllText(added, "New since the previous scan");
            Check(RefreshBtn.IsEnabled, "Refresh is available in Search with scan results.");
            RefreshBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 400 && (AppState.I.IsScanning || _refreshing || AppState.I.Tree.FindByPath(added) < 0); i++)
                await Task.Delay(20);
            Check(_current == "search" && AppState.I.Tree.FindByPath(added) >= 0,
                "The shared Refresh button updates the scan from Search and keeps Search open.");
            File.Delete(added);
            await StartScanAsync(ScanSet.Canonical(new[] { next, absent }), ScanMethod.Enumerate);
            Check(AppState.I.Tree.MissingParts.Length == 1 && AppState.I.Tree.GetPath(AppState.I.ExploreRoot) == next &&
                page.TreeList.Items.Count == 1 && !UpBtn.IsEnabled,
                "A combined scan with only one available location opens directly on that location.");
            report.Add(report.Any(line => line.StartsWith("FAIL")) ? "LOCATION SWITCH FAILED" : "LOCATION SWITCH PASSED");
            return string.Join(Environment.NewLine, report);
        }

        async Task CheckLocationPicker(string first, string next, Action<bool, string> check)
        {
            var drives = new List<VolumeInfo> { new VolumeInfo { Root = @"T:\", Letter = 'T', Label = "Test" } };
            string missing = Path.Combine(first, "Missing");
            var exercise = Dispatcher.InvokeAsync(async () =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    var apply = Find<Button>(dialog, b => b.IsDefault);
                    var paths = Find<TextBox>(dialog, box => AutomationProperties.GetName(box) == "Folder paths");
                    check(!apply.IsEnabled && Find<RadioButton>(dialog, b => b.IsVisible) == null &&
                        Find<CheckBox>(dialog, b => b.IsVisible) != null, "One available drive has a direct choice and an empty selection cannot be applied.");
                    paths.Text = first + "; " + missing;
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 100 && !apply.IsEnabled; i++) await Task.Delay(10);
                    check(dialog.IsVisible && paths.Text.Contains(first) && Find<TextBlock>(dialog, b => b.IsVisible && b.Text.Contains("Couldn't open")) != null,
                        "A missing pasted folder is identified inline and the entire draft is preserved.");
                    paths.Text = first + "; " + next;
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 100 && dialog.IsVisible; i++) await Task.Delay(10);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            string selected = ScanSetDialog.Ask(this, null, LocationUse.Browse, drives);
            await exercise;
            check(selected == ScanSet.Canonical(new[] { first, next }), "The primary button accepts both pasted paths directly.");

            drives.Add(new VolumeInfo { Root = @"U:\", Letter = 'U', Label = "Second" });
            var compare = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    var drive = Find<CheckBox>(dialog, b => AutomationProperties.GetName(b).StartsWith("U:"));
                    var apply = Find<Button>(dialog, b => b.IsDefault);
                    double height = dialog.ActualHeight, y = apply.TranslatePoint(new Point(), dialog).Y;
                    foreach (bool add in new[] { true, false })
                    {
                        drive.IsChecked = add;
                        drive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        dialog.UpdateLayout();
                        bool note = Find<TextBlock>(dialog, b => b.IsVisible && b.Text.Contains("Hard links")) != null;
                        check(note == add && dialog.ActualHeight == height && apply.TranslatePoint(new Point(), dialog).Y == y,
                            "The hard-link note " + (add ? "appears" : "disappears") + " without moving the button or resizing the window.");
                    }
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            ScanSetDialog.Ask(this, @"T:", LocationUse.Compare, drives);
            await compare;

            var switchMode = Dispatcher.InvokeAsync(async () =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    var pc = Find<RadioButton>(dialog, b => Equals(b.Content, "This PC"));
                    var apply = Find<Button>(dialog, b => b.IsDefault);
                    check(pc.IsChecked == true && Find<CheckBox>(dialog, b => b.IsVisible) == null,
                        "This PC is a separate scope when all available drives were selected.");
                    var custom = Find<RadioButton>(dialog, b => Equals(b.Content, "Drives and folders"));
                    custom.IsChecked = true;
                    custom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var drive = Find<CheckBox>(dialog, b => AutomationProperties.GetName(b).StartsWith("T:"));
                    drive.IsChecked = true;
                    drive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 100 && dialog.IsVisible; i++) await Task.Delay(10);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            selected = ScanSetDialog.Ask(this, @"T:\|U:\", LocationUse.Browse, drives, _ => true);
            await switchMode;
            check(selected == @"T:\", "Switching from This PC to one drive returns only that drive.");

            string[] folders = new[] { @"T:\A", @"T:\A\Projects", @"T:\B\Projects" }
                .Concat(Enumerable.Range(1, 60).Select(i => $@"U:\Folder {i:D2}")).ToArray();
            var editFolders = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    var list = Find<ItemsControl>(dialog, c => AutomationProperties.GetName(c) == "Selected folders");
                    var scroll = Find<ScrollViewer>(list, _ => true);
                    Button remove(string path) => Find<Button>(list, b => AutomationProperties.GetName(b) == "Remove " + path);
                    bool text(string value) => Find<TextBlock>(list, t => t.IsVisible && t.Text == value) != null;
                    check(text("Projects") && text(@"T:\A") && text(@"T:\B") && text(@"Included in T:\A"),
                        "Folders with the same name show their parent paths, including when a parent is also selected.");
                    var paths = Find<TextBox>(dialog, b => AutomationProperties.GetName(b) == "Folder paths");
                    paths.Text = @"T:\";
                    list.UpdateLayout();
                    check(text(@"Included in T:\"), "Typing a parent drive updates the included folders immediately.");
                    check(Find<TextBlock>(dialog, b => b.IsVisible && b.Text == "1 drive and 63 folders selected") != null,
                        "The summary counts visible choices even when a drive already includes some folders.");
                    paths.Clear();
                    remove(folders[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(remove(folders[1]) != null && !text(@"Included in T:\A"), "Removing a parent keeps its selected child and clears the overlap note.");
                    check(scroll.ScrollableHeight > 0 && list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1) == null,
                        "Long folder lists scroll and only create rows near the viewport.");
                    scroll.ScrollToBottom();
                    list.UpdateLayout();
                    remove(folders.Last()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(remove(folders.Last()) == null && remove(folders[folders.Length - 2]) != null && scroll.VerticalOffset > 0,
                        "Removing the last folder keeps the neighboring folder in view.");
                    Find<Button>(dialog, b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch { dialog.Close(); throw; }
            }, DispatcherPriority.ApplicationIdle).Task;
            selected = ScanSetDialog.Ask(this, string.Join("|", folders), LocationUse.Browse, drives, _ => true);
            await editFolders;
            check(selected == ScanSet.Canonical(folders.Skip(1).Take(folders.Length - 2)), "Applying returns exactly the remaining folders.");

            var pending = new TaskCompletionSource<List<VolumeInfo>>();
            var slow = Dispatcher.InvokeAsync(async () =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    var paths = Find<TextBox>(dialog, b => AutomationProperties.GetName(b) == "Folder paths");
                    var apply = Find<Button>(dialog, b => b.IsDefault);
                    var clear = Find<Button>(dialog, b => AutomationProperties.GetName(b) == "Clear selection");
                    string draft = @"T:\Photos" + Environment.NewLine + @"U:\Docs";
                    paths.Text = draft;
                    check(paths.IsEnabled && clear.IsVisible && !apply.IsEnabled, "Recover accepts pasted folders while waiting for local drives.");
                    pending.SetResult(drives);
                    await Dispatcher.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    check(paths.Text == draft && apply.IsEnabled && Find<CheckBox>(dialog, b => b.IsVisible) != null,
                        "When the drives arrive the picker keeps the draft and enables Recover.");
                    Find<RadioButton>(dialog, b => Equals(b.Content, "This PC")).IsChecked = true;
                    clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(paths.IsVisible && paths.Text == "" && !apply.IsEnabled && !clear.IsVisible &&
                        Find<CheckBox>(dialog, b => b.IsChecked == true) == null, "Clear resets This PC, drive selections and typed paths together.");
                    paths.Text = draft + "\r\n\"T:\\A;B\";T:\\Photos\\Trip";
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            selected = ScanSetDialog.Ask(this, null, LocationUse.Recover, new List<VolumeInfo>(), _ => true, pending.Task);
            await slow;
            check(selected == @"T:\A;B|T:\Photos|U:\Docs", "Recover receives only the selected roots after pasting mixed paths.");

            var disconnected = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    check(!Find<Button>(dialog, b => b.IsDefault).IsEnabled, "A disconnected drive cannot remain selected in the drive-only filter.");
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task;
            ScanSetDialog.Ask(this, @"V:\", LocationUse.Drives, drives);
            await disconnected;

            var drafts = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single();
                try
                {
                    var paths = Find<TextBox>(dialog, b => AutomationProperties.GetName(b) == "File and folder paths");
                    var add = Find<Button>(dialog, b => ReferenceEquals(b.Style, V.StyleOf("Primary")));
                    var search = Find<Controls.SearchBox>(dialog, b => b.IsVisible);
                    const string draft = @"T:\Photos\Image.jpg; U:\Folder";
                    paths.Text = draft;
                    search.Text = "Image";
                    dialog.UpdateLayout();
                    check(paths.IsVisible && paths.Text == draft && search.Text == "Image", "A mixed path draft stays while the list is searched.");
                    check(!add.IsEnabled, "A path draft is not added until it is taken into the items to add.");
                    check(Find<CheckBox>(dialog, b => b.IsVisible && Equals(b.Content, "Files inside")) == null,
                        "Folder choices wait until a folder is among the items to add.");
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task;
            selected = ScanSetDialog.Ask(this, null, LocationUse.Add, new List<VolumeInfo>());
            await drafts;
            check(selected == null, "Closing the picker discards the mixed draft without adding items.");
        }
    }
}
