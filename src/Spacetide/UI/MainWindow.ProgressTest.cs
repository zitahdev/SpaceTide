#if TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        async Task<string> CheckScanActivity(string scratch)
        {
            scratch = Path.GetFullPath(scratch);
            if (Directory.Exists(scratch)) throw new IOException("The activity test needs a new folder.");
            string data = Directory.CreateDirectory(Path.Combine(scratch, "files")).FullName;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(scratch, "settings"));
            Settings.Current.TrayHintShown = true;
            var bytes = new byte[256 * 1024];
            File.WriteAllBytes(Path.Combine(data, "a.bin"), bytes);
            File.WriteAllBytes(Path.Combine(data, "b.bin"), bytes);
            var old = ScanEngine.Scan(new ScanOptions { Path = data, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);
            ScanCache.Save(old);
            Settings.Disabled = false;
            Settings.Current.TrayMode = true;
            await StartScanAsync(data, ScanMethod.Enumerate);
            ShowView("dupes");
            var page = GetView<DuplicatesView>("dupes");
            page.SetLocations(data);
            var first = page.RunSearchForTest();
            ShowView("about");
            var row = ToolActivities.Children.OfType<Controls.ToolActivity>().Single(a => a.Key == "dupes");
            bool away = row.IsVisible && HasActiveWork;
            WindowState = WindowState.Minimized;
            bool kept = !IsVisible && AppState.I.Tree != null && ToolActivities.Children.Contains(row);
            await first;
            bool finishedHidden = !IsVisible && page.ResultSummary.Text.Contains("1 set") && !ToolActivities.Children.Contains(row);
            await ShowFromTray();
            ShowView("dupes");
            page.WaitForTest = token => Task.Delay(Timeout.Infinite, token);
            var second = page.RunSearchForTest();
            page.WaitForTest = null;
            ShowView("about");
            row = ToolActivities.Children.OfType<Controls.ToolActivity>().Single(a => a.Key == "dupes");
            var stop = Find<Button>(row, b => b.Content as string == "Stop");
            stop.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await second;
            bool stopped = _current == "about" && !ToolActivities.Children.Contains(row);
            string absent = Path.Combine(scratch, "absent");
            await StartScanAsync(absent, ScanMethod.Enumerate);
            // Missing media has its own status. Exercise a failed scan separately with an invalid path.
            string invalid = absent + "<", failure = null;
            try
            {
                ScanEngine.Scan(new ScanOptions { Path = invalid, Method = ScanMethod.Enumerate, HistoryName = "Drive or folder scan" },
                    new ScanProgress(), CancellationToken.None);
            }
            catch (ArgumentException ex) { failure = ex.Message; }
            var logs = ScanHistory.Read(0, 20);
            bool imported = logs.Count(r => r.Kind == "Earlier saved scan" && r.Target == data && r.Duration == old.Elapsed) == 1;
            bool history = imported && logs.Count(r => r.Kind == "Duplicate search" && r.Target == data && r.Duration.HasValue) == 2 &&
                logs.Any(r => r.Kind == "Duplicate search" && r.Status == "Completed" && r.Detail.Contains("1 duplicate sets")) &&
                logs.Any(r => r.Kind == "Duplicate search" && r.Status == "Stopped") &&
                logs.Any(r => r.Kind == "Drive or folder scan" && r.Target == absent && r.Status == "Unavailable" && r.Detail.Contains(absent)) &&
                failure != null && logs.Any(r => r.Kind == "Drive or folder scan" && r.Target == invalid && r.Status == "Failed" && r.Detail == failure);
            ScanHistory_Click(this, null);
            var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "Scan history");
            for (int i = 0; i < 100 && Find<ListBox>(dialog, b => b.Items.Count > 0) == null; i++) await Task.Delay(20);
            history &= Find<ListBox>(dialog, b => b.Items.Count == logs.Count) != null;
            var nextPage = Find<Button>(dialog, b => Equals(b.Content, "Next"));
            history &= nextPage != null && !nextPage.IsVisible;
            ScanHistory_Click(this, null);
            history &= !dialog.IsVisible;
            ScanHistory_Click(this, null);
            var reopened = OwnedWindows.OfType<Window>().Single(w => w.Title == "Scan history");
            history &= reopened.IsVisible;
            reopened.Close();
            Settings.Current.TrayMode = false;
            bool queue = await CheckPaneQueue(scratch, data, page);
            Settings.Disabled = true;
            return $"Progress visible away from Duplicates {away}, workers retained in tray {kept}, verified match completed in tray {finishedHidden}, " +
                $"Stop from another pane {stopped}, completed, stopped and failed runs on disk {history}, concurrent and queued work {queue}." + Environment.NewLine +
                (away && kept && finishedHidden && stopped && history && queue ? "SCAN ACTIVITY PASSED" : "SCAN ACTIVITY FAILED");
        }

        async Task<string> CheckRefreshDuringScan(string scratch)
        {
            if (Directory.Exists(scratch)) throw new IOException("The refresh test needs a new scratch folder.");
            string first = Directory.CreateDirectory(Path.Combine(scratch, "First")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(scratch, "Second")).FullName;
            string target = ScanSet.Canonical(new[] { first, second });
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(scratch, "data"));
            Settings.Disabled = false;
            Settings.Current.ReopenLastScan = false;
            Settings.Current.KeepHistory = true;
            Settings.Current.ScanWith = ScanMethod.Enumerate;
            Settings.Current.Apply();

            async Task<Task> HeldScan(bool full, WaitHandle release = null)
            {
                using var entered = new ManualResetEventSlim();
                _holdHistoryPartForTest = (t, n, path, taken) =>
                {
                    if (path != first) return;
                    var cancel = _scanCts ?? _quietCts;
                    entered.Set();
                    if (release == null) cancel.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
                    else WaitHandle.WaitAny(new[] { cancel.Token.WaitHandle, release }, TimeSpan.FromSeconds(15));
                };
                var running = StartScanAsync(target, forceFull: full, resultView: "explore");
                _holdHistoryPartForTest = null;
                for (int i = 0; i < 500 && !entered.IsSet && !running.IsCompleted; i++) await Task.Delay(10);
                if (!entered.IsSet) throw new InvalidOperationException("The first location did not start.");
                return running;
            }

            bool clicked = true;
            void NextDialog(string title, Action<Window> action)
            {
                var deadline = DateTime.UtcNow.AddSeconds(10);
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
                timer.Tick += (s, e) =>
                {
                    var w = OwnedWindows.OfType<Window>().FirstOrDefault(window => window.Title == title);
                    if (w == null && DateTime.UtcNow < deadline) return;
                    timer.Stop();
                    if (w == null) { clicked = false; return; }
                    w.UpdateLayout();
                    action(w);
                };
                timer.Start();
            }
            void Click(Window w, string label)
            {
                var b = Find<Button>(w, button => button.Content as string == label ||
                    System.Windows.Automation.AutomationProperties.GetName(button) == label);
                if (b == null) { clicked = false; w.Close(); return; }
                b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            void Choose(string label) => NextDialog("Scan in progress", w => Click(w, label));

            async Task<bool> FinishesWithPromptOpen(bool full)
            {
                using var release = new ManualResetEvent(false);
                var running = await HeldScan(full, release);
                Window prompt = null;
                var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                bool expired = false;
                timeout.Tick += (s, e) => { expired = true; timeout.Stop(); if (prompt?.IsVisible == true) prompt.Close(); };
                NextDialog("Scan in progress", w => { prompt = w; release.Set(); timeout.Start(); });
                await RescanAsync(interactive: true);
                timeout.Stop();
                await running;
                return prompt != null && !prompt.IsVisible && !expired && !IsBusy && AppState.I.Tree?.Target == target;
            }

            var original = await HeldScan(true);
            Choose("Keep scanning");
            await RescanAsync(interactive: true);
            bool kept = !original.IsCompleted && !_scanCts.IsCancellationRequested;
            NextDialog("Scan in progress", w =>
            {
                Click(w, "Choose locations…");
                NextDialog("Choose what to scan", picker =>
                {
                    Click(picker, "Remove " + second);
                    Click(picker, "Start scan");
                });
            });
            await RescanAsync(interactive: true);
            await original;
            var one = AppState.I.Tree;
            bool narrowed = one?.Target == first && one.LiveSession == null;

            var wide = await HeldScan(true);
            BrowseLocation(first);
            File.WriteAllText(Path.Combine(first, "scoped.txt"), "in scope");
            Choose("Stop and refresh");
            await RescanAsync(interactive: true);
            await wide;
            one = AppState.I.Tree;
            bool scoped = one?.Target == first && one.FindByPath(Path.Combine(first, "scoped.txt")) >= 0 &&
                one.LiveSession == null && _current == "explore";

            var stopped = await HeldScan(true);
            Choose("Stop scan");
            await RescanAsync(interactive: true);
            await stopped;
            bool restored = AppState.I.Tree == one && !IsBusy;

            await StartScanAsync(target, forceFull: true);
            var savedCheck = await HeldScan(false);
            bool quiet = _quietUpdate;
            UpdateScanProgress();
            ScanLocationsProgress.Toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool finishedMethod = ScanLocationsProgress.Rows.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem finishedRow &&
                Find<TextBlock>(finishedRow, t => t.IsVisible && t.Text == "Finished") != null &&
                Find<TextBlock>(finishedRow, t => t.IsVisible && t.Text == "Standard scan") != null;
            File.WriteAllText(Path.Combine(first, "new.txt"), "new");
            Choose("Stop and rescan");
            await RescanAsync(full: true, interactive: true);
            await savedCheck;
            var tree = AppState.I.Tree;
            bool fresh = quiet && !IsBusy && tree.Target == target && tree.LiveSession == null &&
                tree.FindByPath(Path.Combine(first, "new.txt")) >= 0 && tree.DriveTimes?.Length == 1;
            bool times = false;
            NextDialog("Scan times", w =>
            {
                times = Find<TextBlock>(w, block => block.Text.Contains("Total elapsed time") &&
                    block.Text.Contains(Format.Duration(tree.DriveTimes[0].Elapsed)) && block.Text.Contains(tree.DriveTimes[0].Drive)) != null;
                Click(w, "OK");
            });
            ScanTimes.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bool dismissed = await FinishesWithPromptOpen(true) && await FinishesWithPromptOpen(false);
            return $"Keep scanning {kept}, refresh fewer locations {narrowed}, refresh current scope {scoped}, stop and restore previous results {restored}, " +
                $"replace saved-scan check with full scan {fresh}, finished location shows its scan method {finishedMethod}, drive timing dialog {times}, prompt closes on scan and saved-check completion {dismissed}." + Environment.NewLine +
                (clicked && kept && narrowed && scoped && restored && fresh && finishedMethod && times && dismissed ? "SCAN INTERRUPTION PASSED" : "SCAN INTERRUPTION FAILED");
        }

        async Task<bool> CheckTreeScanBadges(string image)
        {
            var state = AppState.I;
            var finished = state.Tree;
            var paths = new[] { @"C:\", @"D:\", @"E:\", @"F:\", @"G:\Projects\A long folder name that exceeds the name column" };
            var statuses = new[] { "Ready", "Scanning", "Checking", "Unavailable", "Queued" };
            var scan = new LiveScan(ScanSet.Canonical(paths), trackFolders: false);
            scan.For(paths[0]).Ready = finished;
            var pause = new WorkPause();
            scan.For(paths[1]).Progress = new ScanProgress { Pause = pause };
            scan.For(paths[2]).Progress = new ScanProgress { Pause = pause };
            scan.For(paths[2]).Checking = true;
            scan.For(paths[3]).Unavailable = true;
            var progress = new ScanProgress { Live = scan, Pause = pause };
            ShowView("about");
            BeginCheckFooter(finished, progress, () => { });
            var page = GetView<ExploreView>("explore");
            state.SetTree(scan.Snapshot(finished.Metric, finished.RecentDays, null, System.Threading.CancellationToken.None, shell: true));
            ShowView("explore");
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool fit = true;
            double? badgeLeft = null;
            var columns = ((GridView)page.TreeList.View).Columns;
            var widths = columns.Select(c => c.Width).ToArray();
            for (int i = 0; i < paths.Length; i++)
            {
                var row = page.TreeList.Items.OfType<TreeRow>().SingleOrDefault(r => r.Name == paths[i]);
                if (row == null || row.ScanStatus != statuses[i] || !(page.TreeList.ItemContainerGenerator.ContainerFromItem(row) is ListViewItem item))
                { fit = false; continue; }
                var name = Find<TextBlock>(item, t => t.Text == row.Name);
                var badge = Find<TextBlock>(item, t => t.Text == row.ScanStatus);
                fit &= name != null && badge?.IsVisible == true &&
                    name.TranslatePoint(new Point(name.ActualWidth, 0), item).X <= badge.TranslatePoint(new Point(), item).X &&
                    badge.TranslatePoint(new Point(badge.ActualWidth, 0), item).X <= page.NameColumn.ActualWidth + 1;
                if (badge != null)
                {
                    double left = badge.TranslatePoint(new Point(), item).X;
                    badgeLeft ??= left;
                    fit &= Math.Abs(left - badgeLeft.Value) <= 1;
                }
            }
            await Task.Delay(180); // let the page transition finish before taking the picture
            await Capture(image + ".tree.png");
            PauseScan.IsChecked = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var label = (ContentPresenter)NavExplore.Template.FindName("NavLabel", NavExplore);
            var badgeFrame = (Border)NavExplore.Template.FindName("ActivityBadge", NavExplore);
            double gap = badgeFrame.TranslatePoint(new Point(), NavExplore).X -
                label.TranslatePoint(new Point(label.ActualWidth, 0), NavExplore).X;
            bool navPaused = System.Windows.Automation.AutomationProperties.GetItemStatus(NavExplore) == "1 paused" &&
                ActivityTotal.Text == "1 paused" && badgeFrame.IsVisible && Math.Abs(gap - 6) < 0.5 &&
                ((FrameworkElement)NavExplore.Template.FindName("PauseMark", NavExplore)).IsVisible &&
                !((Control)NavExplore.Template.FindName("WorkRing", NavExplore)).IsVisible;
            var pausedRows = page.TreeList.Items.OfType<TreeRow>().Where(r => r.ScanStatus == "Paused").ToArray();
            bool held = pausedRows.Length == 2 && pausedRows.All(row =>
                page.TreeList.ItemContainerGenerator.ContainerFromItem(row) is ListViewItem item &&
                Find<TextBlock>(item, t => t.IsVisible && t.Text == "Paused") != null &&
                Find<Control>(item, c => c.IsVisible && c.Style == V.StyleOf("TaskIndicator")) == null) &&
                page.TreeList.Items.OfType<TreeRow>().Any(r => r.Name == paths[4] && r.ScanStatus == "Queued");
            await Capture(image + ".tree-paused.png");
            PauseScan.IsChecked = false;
            bool navRunning = ((Control)NavExplore.Template.FindName("WorkRing", NavExplore)).IsVisible;
            scan.For(paths[1]).Ready = finished;
            page.UpdateScanStates();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool changed = page.TreeList.Items.OfType<TreeRow>().Count(r => r.ScanStatus == "Ready") == 2 &&
                page.TreeList.Items.OfType<TreeRow>().Any(r => r.Name == paths[2] && r.ScanStatus == "Checking") &&
                Find<TextBlock>(page.TreeList, t => t.IsVisible && t.Text == "Scanning") == null;
            var final = state.Tree;
            final.Files[final.Root] = 13_478_407;
            final.Alloc[final.Root] = 35L << 40;
            final.LiveSession = null;
            state.SetTree(final);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            fit &= widths.SequenceEqual(columns.Select(c => c.Width)) && ScanTimes.IsVisible;
            bool navCleared = !badgeFrame.IsVisible && ActivityTotal.Text == "1 running";
            EndCheckFooter(progress);
            state.SetTree(finished);
            return fit && held && changed && navPaused && navRunning && navCleared &&
                page.TreeList.Items.OfType<TreeRow>().All(r => r.ScanStatus == null);
        }

        // --render <image> --demo --view explore --action progress-layout --size 1040x640
        async Task CheckProgressLayout(string image)
        {
            bool badges = await CheckTreeScanBadges(image);
            string[] paths = Enumerable.Range('C', 20).Select(i => (char)i + @":\").ToArray();
            var scan = new LiveScan(ScanSet.Canonical(paths), trackFolders: false);
            for (int i = 0; i < paths.Length; i++)
            {
                var part = scan.Parts[i];
                if (i < 3) part.Ready = AppState.I.Tree;
                else if (i == 3) part.Unavailable = true;
                else if (i < 17) part.Progress = new ScanProgress { Method = i == 10 ? "Directory enumeration" : "NTFS MFT",
                    Phase = i == 10 ? "Scanning folders" : "Reading records", BytesRead = i, BytesToRead = i % 3 == 0 ? 0 : 20,
                    CurrentPath = part.Path + @"Projects\Archive" };
            }
            var progress = new ScanProgress { Live = scan };
            BeginCheckFooter(AppState.I.Tree, progress, () => { });
            foreach (var part in scan.Parts)
                if (part.Progress != null) part.Progress.Pause = progress.Pause;
            ScanTitle.Text = "Checking saved scans for 20 drives";
            ScanModeBadge.Visibility = BrowseScan.Visibility = SwitchToInstant.Visibility = Visibility.Visible;
            ShowScanMode("Directory enumeration");
            UpdateLayout();
            double badgeContentHeight = ScanModeBadge.Child.DesiredSize.Height + ScanModeBadge.Padding.Top + ScanModeBadge.Padding.Bottom;
            bool headerFits = ScanModeBadge.IsVisible && BrowseScan.IsVisible && SwitchToInstant.IsVisible &&
                Math.Abs(ScanModeBadge.ActualHeight - badgeContentHeight) <= 1 &&
                BrowseScan.ActualHeight < 26 && SwitchToInstant.ActualHeight < 26;
            ScanModeBadge.Visibility = BrowseScan.Visibility = SwitchToInstant.Visibility = Visibility.Collapsed;
            bool compact = ScanLocationsProgress.Rows.Visibility == Visibility.Collapsed &&
                ScanLocationsProgress.Summary.Text.StartsWith("Mixed scan methods", StringComparison.Ordinal);
            ScanLocationsProgress.Toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            UpdateLayout();
            var rows = ScanLocationsProgress.Rows;
            rows.ScrollIntoView(rows.Items[19]);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bool bounded = rows.ActualHeight <= rows.MaxHeight && rows.Items.Count == 20 && ViewHost.ActualHeight > 200 &&
                rows.ItemContainerGenerator.ContainerFromIndex(19) is FrameworkElement last &&
                last.TranslatePoint(new Point(0, last.ActualHeight), rows).Y <= rows.ActualHeight + 1;
            rows.ScrollIntoView(rows.Items[10]);
            await Task.Delay(180); // allow the page transition to finish before taking its picture
            await Capture(image + ".locations.png");
            PauseScan.IsChecked = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool held = rows.ItemContainerGenerator.ContainerFromIndex(10) is ListBoxItem pausedRow &&
                Find<TextBlock>(pausedRow, t => t.IsVisible && t.Text == "Paused") != null &&
                Find<TextBlock>(pausedRow, t => t.IsVisible && t.Text == "Standard scan") != null &&
                Find<Control>(pausedRow, c => c.IsVisible && c.Style == V.StyleOf("TaskIndicator")) == null &&
                Find<ProgressBar>(pausedRow, p => p.IsVisible && !p.IsIndeterminate) != null;
            await Capture(image + ".locations-paused.png");
            PauseScan.IsChecked = false;
            EndCheckFooter(progress);
            ShowView("about");
            var page = GetView("about");
            var earlier = Loading.Begin(page, "Reading folders");
            using (Loading.Begin(page, "Comparing files"))
            {
                earlier.Dispose();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                compact &= PageActivity.Text == "Comparing files" && PageActivity.IsVisible;
                ShowView("settings");
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                compact &= !PageActivity.IsVisible;
                ShowView("about");
            }
            bool delayed;
            using (Loading.Begin(page, "Reading available drives", report: false, delayBar: true))
            {
                UpdateLayout();
                delayed = !PageLoadingBar.IsVisible && !PageActivity.IsVisible && Loading.GetPending(page) == 1;
            }
            using (Loading.Begin(page, "Opening scan results", report: false, delayBar: true))
            {
                await Task.Delay(360);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                delayed &= PageLoadingBar.IsVisible && PageActivity.IsVisible;
                using (Loading.Begin(page, "Reading available drives", report: false, delayBar: true)) { }
                delayed &= PageLoadingBar.IsVisible;
            }
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            delayed &= !PageLoadingBar.IsVisible && !PageActivity.IsVisible;
            var busy = ShowBusy(_current, "Checking files", () => { });
            Rect StopBounds()
            {
                UpdateLayout();
                return new Rect(busy.BusyCancel.TranslatePoint(new Point(), this), busy.BusyCancel.RenderSize);
            }
            var stopBounds = StopBounds();
            busy.Update(null, 0.42, "42 of 100 files checked");
            bool measured = !busy.BusyProgress.IsIndeterminate && busy.BusyPercent.Text == busy.BusyProgress.Value.ToString("P0");
            bool steady = StopBounds() == stopBounds;
            busy.Update(null, -1, "Reading file records\n" + new string('x', 250));
            steady &= StopBounds() == stopBounds;
            measured &= busy.BusyProgress.IsIndeterminate && busy.BusyPercent.Text.Length == 0;
            busy.Dispose();
            ShowView("recover");
            bool recovery = await GetView<RecoverView>("recover").CheckManyDriveLayout(paths, image + ".recover.png");
            File.WriteAllText(image + ".progress.txt",
                $"Twenty locations: compact summary and activity follows the page {compact}, scroll to final location with room to browse {bounded}, measured and unknown progress {measured}, recovery layout and final drive filter {recovery}." +
                Environment.NewLine + $"Scan footer actions stay compact and the mode badge fits its content: {headerFits}." +
                Environment.NewLine + $"Location rows show Paused with static progress: {held}. The tree and Explore rail badges align, pause, resume and clear: {badges}." +
                Environment.NewLine + $"The progress action keeps its bounds with zero, one and two detail lines: {steady}." +
                Environment.NewLine + $"Location progress stays hidden for quick reads, appears for longer reads and clears when done: {delayed}." +
                Environment.NewLine + (headerFits && compact && bounded && held && measured && recovery && badges && steady && delayed ? "PROGRESS LAYOUT PASSED" : "PROGRESS LAYOUT FAILED"));
        }
    }
}
#endif
