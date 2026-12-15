using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    /// <summary>
    /// Modes in which the window runs by itself and exits, for screenshots and for timing:
    ///   --render <file.png> [--scan <folder>] [--view <page>] [--chart ...]   one picture of one page
    ///   --render-all <folder> [--scan <folder>]   every page and the main interactions, with timings
    ///   --scan <folder> --scan-test <report>      a scan through the window: where the time went until results showed
    ///   --reopen-test <report> [--memory]         the start-up path with the saved scan; --memory adds the memory after
    ///                                             a full collection and the arrays of 256 KB or more that hold it
    ///   --tray-test <report>                      closing to the notification area: the scan let go of, a check with
    ///                                             the window closed, the window and the scan back (memory at each step)
    ///   --offscreen                               the normal window, placed off-screen
    ///   --warm-up                                 (with --render-all or --scan-test) first compile ahead what the
    ///                                             window compiles in its idle time after a start (WarmUp)
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>--render ... --scroll "What changed": the page's scroll area moved so that the first text that reads
        /// exactly so is near the top.</summary>
        static void ScrollToText(FrameworkElement page, string text)
        {
            var sv = Find<ScrollViewer>(page, _ => true);
            var target = Find<TextBlock>(page, tb => tb.Text == text);
            if (sv == null || target == null || !(sv.Content is UIElement inner)) return;
            sv.ScrollToVerticalOffset(Math.Max(0, target.TranslatePoint(new Point(0, 0), inner).Y - 40));
        }

        static T Find<T>(DependencyObject parent, Func<T, bool> match) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T t && match(t)) return t;
                var found = Find(child, match);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>Places the window off-screen for these modes.  True for the timing modes, which must not
        /// remember the window's position either.</summary>
        partial void PrepareTestWindow(ref bool timingTest) => timingTest = PrepareTestWindow();

        partial void RunTestMode(string scan, ref Task<bool> handled) => handled = RunTestModeAsync(scan);

        bool PrepareTestWindow()
        {
            bool render = Arg("--render") != null || Arg("--render-all") != null;
            bool timing = Arg("--reopen-test") != null || Arg("--scan-test") != null || Arg("--tray-test") != null;
            if (render || timing || Arg("--offscreen") != null)
            {
                ShowActivated = false;
                ShowInTaskbar = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000;
                Top = 0;
            }
            // A picture or a check (--render, --render-all, docs\screenshots\make.ps1) never takes the keyboard of the
            // person at the PC.  A page that puts the caret in a box - Search does, each time it is shown - has WPF call
            // SetFocus, and Windows then activated the window: off the screen and not shown as activated, it still came
            // to the front whenever its process was allowed to (started from the program being typed in), for about
            // half of a picture's making - 90 of 179 and 88 of 137 looks - and got that person's keys: one ended in the
            // search box of a picture ("*.mp4d", nothing found).  Windows does not activate a window of this style.
            // WPF then gives a box the keyboard's focus only while the window holds Windows' focus already, so the
            // window is given it here, once, within its own program: the caret, the box's outline and the checks that
            // typing goes on in a box are as before, and the window stayed out of the front (0 of 636 looks, four
            // pictures).  (Not for --input-test and --cover-test, which are there to be worked on the real screen.)
            if (render && Arg("--input-test") == null && Arg("--cover-test") == null)
                SourceInitialized += (s, e) =>
                {
                    var window = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    const int extendedStyle = -20, noActivate = 0x08000000;   // GWL_EXSTYLE, WS_EX_NOACTIVATE
                    SetWindowLong(window, extendedStyle, GetWindowLong(window, extendedStyle) | noActivate);
                    SetFocus(window);
                };
            if (render)
            {
                var parts = (Arg("--size") ?? "1500x940").Split('x');
                if (parts.Length == 2 && double.TryParse(parts[0], out double w) && double.TryParse(parts[1], out double h))
                {
                    Width = w;
                    Height = h;
                }
            }
            return timing;
        }

        Action<FileTree, int, string, DateTime> _holdHistoryPartForTest;

        async Task<string> CheckLiveChanges(string scratch)
        {
            if (Directory.Exists(scratch)) throw new IOException("The history test needs a new scratch folder.");
            string first = Directory.CreateDirectory(Path.Combine(scratch, "First")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(scratch, "Second")).FullName;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(scratch, "data"));
            // Exercise normal history preferences and writes, all beneath this test's new data directory.
            Settings.Disabled = false;
            Settings.Current.ReopenLastScan = false;
            Settings.Current.KeepHistory = true;
            Settings.Current.Apply();
            string earlier = Directory.CreateDirectory(Path.Combine(scratch, "Earlier")).FullName;
            ScanCache.Save(ScanEngine.Scan(new ScanOptions { Path = earlier, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None));
            using var resume = new ManualResetEventSlim();
            _holdHistoryPartForTest = (tree, node, path, taken) =>
            {
                if (path == first) resume.Wait(TimeSpan.FromSeconds(15));
            };
            string set = ScanSet.Canonical(new[] { first, second });
            ShowView("changes");
            var running = StartScanAsync(set, ScanMethod.Enumerate, resultView: "changes");
            var page = GetView<GrowthView>("changes");
            Button open = null;
            bool recorded, opened, reopened;
            try
            {
                while (!running.IsCompleted && (open == null || Snapshots.List(first).Count == 0))
                {
                    await Task.Delay(30);
                    open = Find<Button>(page, b => b.IsEnabled && b.ToolTip as string == first);
                }
                recorded = !running.IsCompleted && Snapshots.List(first).Count == 1 &&
                    Snapshots.List(second).Count == 0 && Snapshots.List(set).Count == 0;
                await OpenSavedScan(ScanCache.Find(earlier));
                reopened = !running.IsCompleted && ViewHost.Content is ExploreView && AppState.I.Tree?.Target == earlier;
                ShowView("changes");
                open = Find<Button>(page, b => b.IsEnabled && b.ToolTip as string == first);
                open?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!running.IsCompleted && open != null && AppState.I.Tree?.Target != first) await Task.Delay(20);
                opened = !running.IsCompleted && _current == "changes" && AppState.I.Tree?.Target == first;
            }
            finally { resume.Set(); _holdHistoryPartForTest = null; }
            await running;
            SaveHistoryNow();
            bool combined = Snapshots.List(set).Count == 1 && Snapshots.List(first).Count == 1 && Snapshots.List(second).Count == 1;
            File.WriteAllBytes(Path.Combine(first, "growth.bin"), new byte[2 << 20]);
            await RescanAsync();
            SaveHistoryNow();
            await RescanAsync();
            SaveHistoryNow();
            var points = Snapshots.List(first);
            for (int wait = 0; wait < 100 && page.EarlierPointsForTest < 2; wait++) await Task.Delay(20);
            bool refreshed = _current == "changes" && page.EarlierPointsForTest == 2 && points.Count == 3 && points[0].Files == 1 && points[2].Files == 0;

            string nested = Directory.CreateDirectory(Path.Combine(first, "Nested")).FullName;
            string sibling = Directory.CreateDirectory(Path.Combine(second, "Sibling")).FullName;
            File.WriteAllBytes(Path.Combine(sibling, "sibling.bin"), new byte[12 << 20]);
            await StartScanAsync(set, ScanMethod.Enumerate, resultView: "explore");
            var combinedTree = AppState.I.Tree;
            await OpenLocations("explore", first);
            ShowView("changes");
            bool NoChanges() => Find<TextBlock>(page, text => text.IsVisible && text.Text == "No folder changed by 1 MB or more.") != null;
            for (int wait = 0; wait < 100 && !NoChanges(); wait++) await Task.Delay(20);
            var chart = Find<Controls.TideChart>(page, _ => true);
            bool scoped = AppState.I.Tree == combinedTree && page.EarlierPointsForTest == 3 && chart?.Points.Count == 4 &&
                chart.Points.Take(3).All(p => p.Tag is Snapshots.Info info && info.RootPath == first) &&
                chart.Points[3].Value == combinedTree.Alloc[combinedTree.FindByPath(first)] &&
                chart.Points[3].Value < combinedTree.Alloc[combinedTree.Root] && NoChanges();
            await OpenLocations("changes", nested, sharedFolder: true);
            await RescanAsync(interactive: true);
            SaveHistoryNow();
            bool rescanned = _current == "changes" && AppState.I.Tree?.Target == nested && Snapshots.List(nested).Count == 1;
            return $"History before the second location finished: {recorded}; reopened an earlier scan: {reopened}; opened the ready folder in Changes: {opened}; combined point saved once: {combined}; two rapid F5 points on Changes: {refreshed}; scoped history and current size: {scoped}; F5 records the scoped folder: {rescanned}. " +
                (recorded && reopened && opened && combined && refreshed && scoped && rescanned ? "LIVE CHANGES PASSED" : "LIVE CHANGES FAILED");
        }

        async Task<string> CheckLiveTools(string scratch)
        {
            if (Directory.Exists(scratch)) throw new IOException("The live tools test needs a new folder.");
            string first = Directory.CreateDirectory(Path.Combine(scratch, "First")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(scratch, "Second")).FullName;
            string[] others = new[] { "Third", "Fourth", "Fifth" }.Select(name => Directory.CreateDirectory(Path.Combine(scratch, name)).FullName).ToArray();
            string alternate = Directory.CreateDirectory(Path.Combine(second, "Earlier request")).FullName;
            File.WriteAllText(Path.Combine(first, "shared-one.txt"), "one");
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(second, "nested")).FullName, "shared-two.txt"), "two");
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(scratch, "data"));
            Settings.Disabled = false;
            Settings.Current.KeepHistory = true;
            Settings.Current.Apply();
            string previous = ScanSet.Canonical(new[] { first, others[0], others[1] });
            await StartScanAsync(previous, ScanMethod.Enumerate, resultView: "search");
            var search = GetView<SearchView>("search");
            search.Query.Text = "shared";
            string target = ScanSet.Canonical(new[] { first, second }.Concat(others));
            using var resume = new ManualResetEventSlim();
            _holdHistoryPartForTest = (t, node, path, time) => { if (path == first) resume.Wait(TimeSpan.FromSeconds(15)); };
            var running = OpenLocations("search", target);
            bool immediate = AppState.I.Tree.Target == target && ScanSet.Parts(target).All(p => search.Locations.ToolTip.ToString().Contains(p)) && LiveNotice.IsVisible;
            bool partial, otherTool, chart, priority;
            string detail;
            var explore = GetView<ExploreView>("explore");
            try
            {
                for (int i = 0; i < 150 && (search.List.Items.Count != 1 || ActiveScan?.For(first)?.Ready == null); i++) await Task.Delay(20);
                partial = !running.IsCompleted && search.List.Items.Count == 1 && AppState.I.Tree.FindByPath(Path.Combine(first, "shared-one.txt")) >= 0;
                detail = $"search rows {search.List.Items.Count}, scan active {ActiveScan != null}";
                await OpenLocations("files", target);
                var largest = GetView<LargestFilesView>("files");
                for (int i = 0; i < 100 && largest.List.Items.Count == 0; i++) await Task.Delay(20);
                otherTool = !running.IsCompleted && largest.List.Items.Count == 1 && LiveNotice.IsVisible;
                detail += $", largest rows {largest.List.Items.Count}";
                await OpenLocations("explore", target);
                explore.ShowChart(ChartKind.Bars);
                await Dispatcher.InvokeAsync(() => UpdateLayout(), DispatcherPriority.ApplicationIdle);
                chart = !running.IsCompleted && explore.Bars.IsVisible && explore.ChartTools.IsVisible;
                detail += $", bars {explore.Bars.IsVisible}, chart toolbar {explore.ChartTools.IsVisible}";
                await _publishing;
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var session = ActiveScan;
                var queued = session.For(second);
                queued.Progress = new ScanProgress { FatIndex = (metric, days, listings) =>
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(10));
                    return null;
                } };
                _publishedReady = -1;
                PublishAvailable(_progress);
                try
                {
                    for (int i = 0; i < 100 && !entered.IsSet; i++) await Task.Delay(10);
                    var stale = OpenLocations("search", alternate);
                    string folder = Path.Combine(second, "nested");
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await OpenLocations("files", folder);
                    await stale;
                    for (int i = 0; i < 100 && largest.List.Items.Count != 1; i++) await Task.Delay(10);
                    var liveTree = AppState.I.Tree;
                    priority = entered.IsSet && !_publishing.IsCompleted && !running.IsCompleted && _current == "files" &&
                        liveTree.GetPath(AppState.I.ExploreRoot) == folder && largest.List.Items.Count == 1 &&
                        liveTree.FindByPath(Path.Combine(folder, "shared-two.txt")) >= 0 &&
                        liveTree.FindByPath(Path.Combine(first, "shared-one.txt")) >= 0;
                    detail += $", requested nested folder shown in {watch.ElapsedMilliseconds} ms with unrelated publication blocked {priority}";
                }
                finally { release.Set(); await _publishing; queued.Progress = null; }
                await OpenLocations("explore", target);
            }
            finally { resume.Set(); _holdHistoryPartForTest = null; }
            await running;
            chart &= ViewHost.Content == explore && explore.Bars.IsVisible && !LiveNotice.IsVisible;
            ShowView("search");
            for (int i = 0; i < 100 && search.List.Items.Count != 2; i++) await Task.Delay(20);
            bool final = search.Query.Text == "shared" && search.List.Items.Count == 2 && AppState.I.Tree.Target == target;
            string outside = Directory.CreateDirectory(Path.Combine(scratch, "Outside")).FullName;
            string marker = Path.Combine(outside, "requested.txt");
            File.WriteAllText(marker, "ready");
            using var stopping = new ManualResetEventSlim();
            using var releaseOld = new ManualResetEventSlim();
            _holdHistoryPartForTest = (t, node, path, time) => { stopping.Set(); releaseOld.Wait(TimeSpan.FromSeconds(10)); };
            var oldScan = StartScanAsync(target, ScanMethod.Enumerate, forceFull: true);
            bool switched;
            Task opening = Task.CompletedTask;
            try
            {
                for (int i = 0; i < 150 && !stopping.IsSet; i++) await Task.Delay(10);
                opening = OpenLocations("explore", outside);
                for (int i = 0; i < 150 && AppState.I.Tree.FindByPath(marker) < 0; i++) await Task.Delay(10);
                switched = stopping.IsSet && !oldScan.IsCompleted && AppState.I.Tree.FindByPath(marker) >= 0;
            }
            finally { releaseOld.Set(); _holdHistoryPartForTest = null; }
            await Task.WhenAll(oldScan, opening);
            switched &= AppState.I.Tree.Target == outside && AppState.I.Tree.LiveSession == null;
            detail += $", new location visible while the old scan stopped {switched}";
            return $"All locations selected immediately: {immediate}; ready results searchable: {partial}; largest files live: {otherTool}; chart kept: {chart}; same query found both files: {final}. {detail}. " +
                (immediate && partial && otherTool && chart && final && priority && switched ? "LIVE TOOLS PASSED" : "LIVE TOOLS FAILED");
        }

        /// <summary>Runs the mode the command line asks for, if any; true when it did (the window then closes).</summary>
        async Task<bool> RunTestModeAsync(string scan)
        {
            if (Arg("--render") != null || Arg("--render-all") != null)
            {
                await RenderToPng();
                return true;
            }
            if (!string.IsNullOrEmpty(scan) && Arg("--scan-test") != null)
            {
                if (Arg("--activity-test") is string activityScratch)
                {
                    File.WriteAllText(Arg("--scan-test"), await CheckScanActivity(activityScratch));
                    BackgroundTasks.Exit();
                    return true;
                }
                if (Arg("--interrupt-test") is string interruptScratch)
                {
                    File.WriteAllText(Arg("--scan-test"), await CheckRefreshDuringScan(interruptScratch));
                    Close();
                    return true;
                }
                if (Arg("--explore-controls-test") != null)
                {
                    await CheckExploreControls(Arg("--scan-test"));
                    Close();
                    return true;
                }
                if (Arg("--tree-times") != null)
                {
                    File.WriteAllText(Arg("--scan-test"), await TimeExploreRows());
                    Close();
                    return true;
                }
                if (Arg("--location-test") is string locationScratch)
                {
                    File.WriteAllText(Arg("--scan-test"), await CheckLocationSwitch(locationScratch));
                    Close();
                    return true;
                }
                if (Arg("--history-test") is string scratch)
                {
                    File.WriteAllText(Arg("--scan-test"), await CheckLiveChanges(scratch));
                    Close();
                    return true;
                }
                if (Arg("--live-tools-test") is string toolScratch)
                {
                    File.WriteAllText(Arg("--scan-test"), await CheckLiveTools(toolScratch));
                    Close();
                    return true;
                }
                // a real scan through the window, then where the time went
                if (Arg("--no-journal-refresh") != null) Settings.Current.JournalRefresh = false;
                string warmed = await WarmUpForTest();
                var running = StartScanAsync(scan);
                string browseReport = warmed.Length > 0 ? "\n" + warmed : "";
                if (Arg("--browse-test") != null)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var browser = ViewHost.Content as ExploreView;
                    var state = AppState.I;
                    bool footer = ScanFooter.IsVisible && LiveNotice.IsVisible && BusyOverlay.Visibility != Visibility.Visible;
                    string openedFolder = null;
                    if (Arg("--browse-folder") is string chosen)
                    {
                        await OpenLocations("explore", chosen);
                        if (string.Equals(state.Tree?.GetPath(state.Folder), chosen, StringComparison.OrdinalIgnoreCase)) openedFolder = chosen;
                        else throw new InvalidOperationException("The requested folder did not open: " + chosen);
                    }
                    while (!running.IsCompleted && openedFolder == null)
                    {
                        var tree = state.Tree;
                        // A folder in a shallow listing may really be empty. Exercise a folder with contents.
                        int child = tree.Children(tree.Root).FirstOrDefault(n => tree.IsDir(n) &&
                                !tree.Has(n, NodeFlags.Junction | NodeFlags.Denied) && HasFilesToBrowse(tree.GetPath(n)));
                        if (child != tree.Root && child > 0)
                        {
                            openedFolder = tree.GetPath(child);
                            ShowScanLocation("explore", tree, openedFolder, chooseRoot: false);
                        }
                        else await Task.Delay(25);
                    }
                    long opened = watch.ElapsedMilliseconds;
                    while (!running.IsCompleted && state.Tree.ChildCount[state.Folder] == 0) await Task.Delay(25);
                    bool live = !running.IsCompleted && browser != null && state.Tree.ChildCount[state.Folder] > 0 && openedFolder != ActiveScan?.Target;
                    long listed = watch.ElapsedMilliseconds;
                    ShowView("home");
                    bool home = ViewHost.Content is HomeView && ScanFooter.IsVisible;
                    ShowView("settings");
                    bool settings = _current == "settings" && ScanFooter.IsVisible;
                    BrowseScan_Click(this, null);
                    bool returned = ViewHost.Content == browser && state.Tree.GetPath(state.Folder) == openedFolder;
                    bool cancel = Arg("--browse-test") == "cancel", stay = Arg("--browse-test") == "stay";
                    if (stay) ShowView("settings");
                    if (cancel) CancelScan_Click(this, null);
                    await running;
                    var result = AppState.I.Tree;
                    bool kept = cancel ? result == null && _current == "home" && !AppState.I.IsScanning && AppState.I.Trees.Count == 0
                        : result != null && result.FindByPath(openedFolder) == AppState.I.Folder && (stay ? _current == "settings" : ViewHost.Content is ExploreView);
                    browseReport = $"\nLive browse: footer {footer}, opened {opened} ms, contents {listed} ms, during scan {live}, Overview {home}, Settings {settings}, returned {returned}, final page and scan {kept}. " +
                        (footer && live && home && settings && returned && kept ? "LIVE BROWSE PASSED" : "LIVE BROWSE FAILED");
                }
                await running;
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(300);
                var t = AppState.I.Tree;
                string report = (t == null ? "no scan" : $"{t.RootPath}: {t.Files[t.Root]:N0} files, {t.Count:N0} entries; {_scanTimings}") +
                                browseReport + Environment.NewLine + string.Join(Environment.NewLine, t?.Notes ?? new List<string>());
                if (t != null && Arg("--time-f5") != null)
                {
                    report += $"\nAdministrator: {Elevation.IsAdministrator}; full scan method: {t.ScanMethod}";
                    File.WriteAllText(Arg("--scan-test"), report);
                    for (int pass = 1; pass <= 3; pass++)
                    {
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        await RescanAsync();
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        var current = AppState.I.Tree;
                        report += $"\nF5 #{pass}: {watch.ElapsedMilliseconds:N0} ms to paint; {ToastText.Text}\n" +
                                  $"{current.RefreshNote} ({current.Files[current.Root]:N0} files)";
                    }
                }
                if (t != null && Arg("--add-location-test") is string extra)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await StartScanAsync(ScanSet.Canonical(new[] { t.Target, extra }));
                    var combined = AppState.I.Tree;
                    bool reused = combined.IsSet && combined.Notes.Any(n => n.Contains("checked against the change journal"));
                    report += $"\nExpanded selection: {watch.ElapsedMilliseconds:N0} ms. " +
                        string.Join("\n", combined.Notes) + (reused ? "\nDRIVE REUSE PASSED" : "\nDRIVE REUSE FAILED");
                }
                if (t != null && Arg("--repeat-scan") != null)
                {
                    t = AppState.I.Tree; // --time-f5 may have replaced the scan shown since the first pass
                    ShowView("home");
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var repeat = StartScanAsync(t.Target);
                    bool usable = _current == "explore" && ReferenceEquals(AppState.I.Tree, t) &&
                                  ViewHost.Content is ExploreView && BusyOverlay.Visibility != Visibility.Visible &&
                                  ScanFooter.Visibility == Visibility.Visible && UpdatingChip.Visibility == Visibility.Visible;
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    long shown = watch.ElapsedMilliseconds;
                    await repeat;
                    var checkedTree = AppState.I.Tree;
                    report += $"\nRepeat: previous results painted at {shown} ms; check finished at {watch.ElapsedMilliseconds} ms. " +
                              (usable && !_quietUpdate && (checkedTree != t || t.RefreshNote.Length > 0) ? "REPEAT PASSED" : "REPEAT FAILED") +
                              "\n" + string.Join("\n", checkedTree.Notes);
                }
                File.WriteAllText(Arg("--scan-test"), report);
                Close();
                return true;
            }
            if (string.IsNullOrEmpty(scan) && Arg("--reopen-test") != null)
            {
                // the real start-up path (open the saved scan, bring it up to date), then how long it took, and the
                // longest the window could not respond meanwhile (a timer that should tick every 10 ms)
                FullUpdateForTest = Arg("--full") != null;
                // how long the start itself took: from the process being made (the runtime and WPF loading included)
                // to the window being there, and to the page being drawn with nothing left to do
                var me = System.Diagnostics.Process.GetCurrentProcess();
                double loadedMs = (DateTime.Now - me.StartTime).TotalMilliseconds, firstFrameMs = 0;
                ContentRendered += (s, e) => firstFrameMs = (DateTime.Now - me.StartTime).TotalMilliseconds;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string report;
                double worst = 0, worstAt = 0, worstWarming = 0;
                int stalls = 0;
                double lastTick = StartClock.Elapsed.TotalMilliseconds;   // the same clock as the marks
                int lastGen2 = GC.CollectionCount(2);
                var pauses = new List<string>();
                var watch = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(10) };
                watch.Tick += (s, e) =>
                {
                    double now = StartClock.Elapsed.TotalMilliseconds, gap = now - lastTick;
                    int gen2 = GC.CollectionCount(2);
                    if (gap > 100)
                    {
                        stalls++;
                        pauses.Add($"{gap:N0} ms at {lastTick:N0} ms{(gen2 > lastGen2 ? $" ({gen2 - lastGen2} full garbage collection)" : "")}");
                    }
                    lastGen2 = gen2;
                    if (gap > worst) { worst = gap; worstAt = lastTick; }
                    if (WarmUp.Started && !WarmUp.Done) worstWarming = Math.Max(worstWarming, gap);
                    lastTick = now;
                };
                watch.Start();
                try
                {
                    await OpenLastScanAtStartup();
                    while (_refreshing) await Task.Delay(50);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    double idleMs = (DateTime.Now - me.StartTime).TotalMilliseconds;
                    var t = AppState.I.Tree;
                    report = t == null ? "no saved scan was opened"
                        : $"opened {t.RootPath}: {t.Files[t.Root]:N0} files, {t.Dirs[t.Root]:N0} folders; on screen after {_shownAfterMs:N0} ms, {(t.FromCache ? "saved results ready" : "up to date")} after {sw.ElapsedMilliseconds:N0} ms; " +
                          $"refreshes since full scan: {t.RefreshCount}; from cache flag: {t.FromCache}; view: {_current}" + Environment.NewLine +
                          $"toast: {ToastText.Text}" + Environment.NewLine + $"status: {StatusLeft.Text}" + Environment.NewLine +
                          $"longest the window could not respond: {worst:N0} ms (from {worstAt:N0} ms); pauses over 100 ms: {stalls}: {string.Join("; ", pauses)}" + Environment.NewLine +
                          $"full garbage collections: {GC.CollectionCount(2)}; marks: {string.Join(", ", StartMarks)}";
                    me.Refresh();
                    report += Environment.NewLine + $"start: window there {loadedMs:N0} ms after the process was made, first frame after {firstFrameMs:N0} ms, page drawn and idle after {idleMs:N0} ms; " +
                              $"managed {GC.GetTotalMemory(false) / 1048576.0:N1} MB, private {me.PrivateMemorySize64 / 1048576.0:N1} MB, working set {me.WorkingSet64 / 1048576.0:N1} MB, " +
                              $"{AppDomain.CurrentDomain.GetAssemblies().Length} assemblies loaded" + Environment.NewLine +
                              $"Overview drive discovery started: {GetView<HomeView>("home").StartedDriveDiscovery}";
                    // the code compiled ahead once the page was drawn (WarmUp), and how the window answered meanwhile
                    var warming = System.Diagnostics.Stopwatch.StartNew();
                    while (WarmUp.Started && !WarmUp.Done && warming.ElapsedMilliseconds < 60000) await Task.Delay(50);
                    report += Environment.NewLine + (WarmUp.Started
                        ? $"warm-up: {WarmUp.Compiled:N0} methods compiled in {WarmUp.BusyMs:N0} ms of the window's time; the longest the window could not respond meanwhile: {worstWarming:N0} ms; " +
                          $"longest slice {WarmUp.LongestSliceMs:N0} ms; methods over 5 ms: {string.Join(", ", WarmUp.Slowest)}"
                        : "warm-up: not started");
                    if (Arg("--memory") != null)
                    {
                        long wsBefore = UI.Controls.MemoryReadout.Read(out _), heapBefore = GC.GetTotalMemory(false);
                        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                        long heapAfter = GC.GetTotalMemory(true), wsAfter = UI.Controls.MemoryReadout.Read(out _);
                        var large = new List<KeyValuePair<long, string>>();
                        FindPath(new object(), large, 1 << 18);
                        report += Environment.NewLine + $"memory: private working set {wsBefore / 1048576.0:N1} MB, managed {heapBefore / 1048576.0:N1} MB; after a full collection {wsAfter / 1048576.0:N1} MB and {heapAfter / 1048576.0:N1} MB live; " +
                                  $"native arenas {NativeArena.LiveCount} ({NativeArena.LiveBytes / 1048576.0:N1} MB mapped, {NativeArena.LiveFileBackedBytes / 1048576.0:N1} MB file-backed); " +
                                  $"collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}; arrays of 256 KB or more: {large.Sum(l => l.Key) / 1048576.0:N1} MB in {large.Count}";
                        foreach (var l in large.OrderByDescending(l => l.Key).Take(40)) report += Environment.NewLine + $"    {l.Key / 1048576.0,6:N1} MB  {l.Value}";
                    }
                }
                catch (Exception ex) { report = "FAILED: " + ex; }
                File.WriteAllText(Arg("--reopen-test"), report);
                Close();
                return true;
            }
            if (string.IsNullOrEmpty(scan) && Arg("--tray-test") != null)
            {
                string report;
                try { report = await TrayTest(); }
                catch (Exception ex) { report = "FAILED: " + ex; }
                File.WriteAllText(Arg("--tray-test"), report);
                BackgroundTasks.Exit();
                return true;
            }
            return false;
        }

        static bool HasFilesToBrowse(string path)
        {
            try { return Directory.EnumerateFileSystemEntries(path).Any(); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// The notification-area round trip through the real code: open the saved scan, close the window (it hides
        /// and lets go of the scan), check the drive with the window closed, open the window again.  Settings are the
        /// test's own (SPACETIDE_DATA); the icon shows by the clock for the few seconds this takes.
        /// </summary>
        /// <summary>Test aid: the chain of fields from a root (a static field, this window, the application) to an object;
        /// on the way, every array of <paramref name="largeFrom"/> bytes or more goes into <paramref name="large"/>.</summary>
        string FindPath(object target, List<KeyValuePair<long, string>> large = null, long largeFrom = 1 << 20)
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var seen = new HashSet<object>(new RefEq());
            var queue = new Queue<(object Obj, string Path)>();
            void Push(object o, string p) { if (o != null && !(o is string) && !o.GetType().IsPrimitive && !(o is System.Reflection.Pointer) && seen.Add(o)) queue.Enqueue((o, p)); }
            Push(this, "MainWindow");
            Push(Application.Current, "Application");
            foreach (var asm in new[] { typeof(MainWindow).Assembly, typeof(Window).Assembly, typeof(System.Windows.Threading.Dispatcher).Assembly })
                foreach (var type in asm.GetTypes())
                {
                    if (type.ContainsGenericParameters) continue;
                    foreach (var f in type.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    {
                        try { if (!f.FieldType.IsPrimitive) Push(f.GetValue(null), type.Name + "." + f.Name); } catch { }
                    }
                }
            int visited = 0;
            while (queue.Count > 0 && visited++ < 3000000)
            {
                var (o, p) = queue.Dequeue();
                if (ReferenceEquals(o, target)) return p;
                if (o is Array arr)
                {
                    // on the way, for "what is still held": every array of a megabyte or more, with how it is reached
                    var of = arr.GetType().GetElementType();
                    if (large != null)
                    {
                        long bytes = 0;
                        try { bytes = !of.IsValueType ? (long)arr.Length * IntPtr.Size : of.IsPrimitive ? Buffer.ByteLength(arr) : (long)arr.Length * System.Runtime.InteropServices.Marshal.SizeOf(of); } catch { }
                        if (bytes >= largeFrom) large.Add(new KeyValuePair<long, string>(bytes, p + "<" + of.Name + "[" + arr.Length + "]>"));
                    }
                    if (of.IsPrimitive) continue;
                    int i = 0;
                    foreach (var e in arr) { Push(e, p + "[" + i + "]"); if (++i > 20000) break; }
                    continue;
                }
                for (var ty = o.GetType(); ty != null; ty = ty.BaseType)
                    foreach (var f in ty.GetFields(flags | System.Reflection.BindingFlags.DeclaredOnly))
                    {
                        if (f.FieldType.IsPrimitive || f.FieldType.IsPointer) continue;
                        try { var v = f.GetValue(o); Push(v, p + "." + f.Name + (v == null ? "" : "<" + v.GetType().Name + ">")); } catch { }
                    }
            }
            return "not found from the roots searched (" + visited + " objects)";
        }

        sealed class RefEq : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        /// <summary>Test aid: a click on a list's column header, raised the way a mouse click raises it.</summary>
        static void ClickHeader(ListView list, GridViewColumn column)
        {
            foreach (var h in Descendants<GridViewColumnHeader>(list))
                if (ReferenceEquals(h.Column, column))
                {
                    h.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, h));
                    return;
                }
        }

        internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var d in Descendants<T>(c)) yield return d;
            }
        }

        async Task<string> TrayTest()
        {
            string Mem()
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var p = System.Diagnostics.Process.GetCurrentProcess();
                long privWs = UI.Controls.MemoryReadout.Read(out _);
                return $"managed {GC.GetTotalMemory(false) / 1048576.0:N1} MB, private WS {privWs / 1048576.0:N1} MB, private commit {p.PrivateMemorySize64 / 1048576.0:N1} MB, working set {p.WorkingSet64 / 1048576.0:N1} MB, native arenas {NativeArena.LiveCount} ({NativeArena.LiveBytes / 1048576.0:N1} MB)";
            }
            // for this test only: the settings are saved along the way (the scan on screen is remembered), and a later
            // test in the same data folder must not find the icon switched on
            bool trayBefore = Settings.Current.TrayMode;
            try { return await TrayRoundTrip(Mem); }
            finally
            {
                Settings.Current.TrayMode = trayBefore;
                Settings.Current.Save();
            }
        }

        async Task<string> TrayRoundTrip(Func<string> Mem)
        {
            var sb = new System.Text.StringBuilder();
            Settings.Current.TrayMode = true;
            Settings.Current.TrayHintShown = true;   // no "still running here" notification on the tester's screen
            BackgroundTasks.Apply();
            await OpenLastScan();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var t = AppState.I.Tree;
            if (t == null) return "no saved scan to open: make one with --bench-cache <folder> first";
            sb.AppendLine($"open, with the scan of {t.RootPath} ({t.Count:N0} entries): {Mem()}");
            var weak = new WeakReference(t);
            t = null;
            Close();   // the close button: with the icon on, the window hides
            for (int i = 0; i < 50 && AppState.I.Tree != null; i++) await Task.Delay(100);
            var released = System.Diagnostics.Stopwatch.StartNew();
            if (_hiddenSave != null) await _hiddenSave;   // the scan is only freed once its save is written
            await Task.Delay(300);
            sb.AppendLine($"  (the save made on closing finished {released.ElapsedMilliseconds:N0} ms after the scan was let go of)");
            bool hidden = !IsVisible && AppState.I.Tree == null && AppState.I.Trees.Count == 0;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            sb.AppendLine($"  (the scan that was shown is still alive: {weak.IsAlive})");
            if (weak.IsAlive) sb.AppendLine("  path: " + FindPath(weak.Target));
            hidden &= !weak.IsAlive;   // let go of for real: nothing may still reach the scan
            if (!hidden) sb.AppendLine($"  (visible {IsVisible}, scan held {AppState.I.Tree != null}, trees {AppState.I.Trees.Count}, busy {IsBusy}, refreshing {_refreshing}, quiet update {_quietUpdate}, overlay {BusyOverlay.Visibility}, scanning {AppState.I.IsScanning})");
            sb.AppendLine((hidden ? "PASS  " : "FAIL  ") + $"closed: the window is hidden and no scan is held: {Mem()}");
            var large = new List<KeyValuePair<long, string>>();
            FindPath(new object(), large);
            sb.AppendLine("  arrays of 1 MB or more still held: " + (large.Count == 0 ? "none" : $"{large.Sum(l => l.Key) / 1048576.0:N0} MB in {large.Count}"));
            foreach (var l in large.OrderByDescending(l => l.Key).Take(14)) sb.AppendLine($"    {l.Key / 1048576.0,6:N1} MB  {l.Value}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // "Check now" from the icon's menu, the way the timer runs it: the last scan and every set on Overview
            int watched = BackgroundTasks.Watched().Count;
            int checkedNow = await BackgroundTasks.CheckNowForTest();
            bool r = checkedNow == watched && watched > 0;
            sb.AppendLine((r ? "PASS  " : "FAIL  ") + $"a check with the window closed: {checkedNow} of {watched} watched scans checked ({BackgroundTasks.LastCheck}) in {sw.ElapsedMilliseconds:N0} ms; afterwards {Mem()}");
            BackgroundTasks.ShowMain();
            for (int i = 0; i < 150 && AppState.I.Tree == null; i++) await Task.Delay(100);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bool back = IsVisible && AppState.I.Tree != null;
            if (!(IsVisible && AppState.I.Tree != null)) sb.AppendLine($"  (visible {IsVisible}, scan held {AppState.I.Tree != null}, view {_current})");
            sb.AppendLine((back ? "PASS  " : "FAIL  ") + $"opened again from the icon: the window shows the scan again ({_current}): {Mem()}");
            // The window, opened again, brings its scan up to date and saves it.  The next step is about a check, not
            // about one that arrives in the middle of that (it steps aside for the update, and the saved scan cannot
            // be read in the moment it is replaced): wait until the window has finished.
            while (_refreshing) await Task.Delay(50);
            if (_saving != null) await _saving;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            // the same with the window open: the scan on screen behind the page, the others without the window
            var shownBefore = AppState.I.Tree;
            sw.Restart();
            int watchedOpen = BackgroundTasks.Watched().Count;
            int checkedOpen = await BackgroundTasks.CheckNowForTest();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bool open = checkedOpen == watchedOpen && watchedOpen > 0 && IsVisible && AppState.I.Tree != null && string.Equals(AppState.I.Tree.Target, shownBefore?.Target, StringComparison.OrdinalIgnoreCase);
            sb.AppendLine((open ? "PASS  " : "FAIL  ") + $"a check with the window open: {checkedOpen} of {watchedOpen} watched scans checked, the scan on screen stays ({_current}) in {sw.ElapsedMilliseconds:N0} ms: {Mem()}");
            sb.AppendLine(hidden && r && back && open ? "TRAY TEST PASSED" : "TRAY TEST FAILED");
            return sb.ToString();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        static string Say(RECT r) => $"{r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}";

        static bool Same(RECT a, RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        /// <summary>
        /// Full screen as F11 makes it, on the real screen (the one time a test window shows itself, for a moment):
        /// from a window and from a maximised one.  The window must cover its whole screen without a native caption,
        /// its top edge must belong to the page, and exiting must restore the original window and its frame.
        /// </summary>
        async Task<string> CoverTest(ExploreView page)
        {
            var sb = new System.Text.StringBuilder();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            var resizeBorder = chrome.ResizeBorderThickness;
            async Task Settle()
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(250);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            const int windowStyle = -16, nativeCaption = 0x00C00000; // GWL_STYLE, WS_CAPTION
            int HitAt(RECT r, int down, int? across = null) => (int)SendMessage(hwnd, 0x0084 /* which part of the window is here? */, IntPtr.Zero,
                (IntPtr)(((r.Top + down) << 16) | ((r.Left + (across ?? (r.Right - r.Left) / 2)) & 0xFFFF)));
            bool all = true;
            // on the screen, as a person has it (Windows puts a window that was nowhere on a screen back onto one, so
            // from off-screen it could not come back where it was)
            double offScreen = Left;
            Left = 60;
            Top = 40;
            foreach (bool maximized in new[] { false, true })
            {
                WindowState = maximized ? WindowState.Maximized : WindowState.Normal;
                await Settle();
                GetWindowRect(hwnd, out RECT before);
                int styleBefore = GetWindowLong(hwnd, windowStyle);
                int titleBefore = HitAt(before, 20);
                page.ToggleFullScreen();
                await Settle();
                GetWindowRect(hwnd, out RECT during);
                var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO)) };
                GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info);
                int top = HitAt(during, 20);
                int topEdge = HitAt(during, 1), topRight = HitAt(during, 1, during.Right - during.Left - 2);
                bool hasCaption = (GetWindowLong(hwnd, windowStyle) & nativeCaption) != 0;
                bool covers = Same(during, info.rcMonitor) && TitleBar.Visibility != Visibility.Visible && ResizeMode == ResizeMode.NoResize && WindowState == WindowState.Normal;
                page.LeaveEnlarged();
                await Settle();
                GetWindowRect(hwnd, out RECT after);
                bool back = Same(after, before) && WindowState == (maximized ? WindowState.Maximized : WindowState.Normal) && ResizeMode == ResizeMode.CanResize &&
                            !Topmost && TitleBar.Visibility == Visibility.Visible && chrome.CaptionHeight > 0 && HitAt(after, 20) == titleBefore &&
                            chrome.ResizeBorderThickness == resizeBorder && GetWindowLong(hwnd, windowStyle) == styleBefore;
                bool ok = covers && !hasCaption && top == 1 && topEdge == 1 && topRight == 1 && titleBefore == 2 && back;
                all &= ok;
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + $"from a {(maximized ? "maximised window" : "window")} ({Say(before)}): on the whole screen it is {Say(during)}, the screen is {Say(info.rcMonitor)}; " +
                              $"native caption: {hasCaption}; hit tests at the top, edge and corner: {top}, {topEdge}, {topRight} (1 = page); " +
                              $"afterwards {Say(after)}, {WindowState}, fully restored: {back}");
            }
            WindowState = WindowState.Normal;
            Left = offScreen;
            sb.AppendLine(all ? "COVER TEST PASSED" : "COVER TEST FAILED");
            return sb.ToString();
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetCursorPos(int x, int y);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(POINT point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint which);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string title);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize, dwTime; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LASTINPUTINFO last);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SetFocus(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr window, int index);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLong(IntPtr window, int index, int value);

        /// <summary>
        /// A place in the chart on show over a folder of the folder on show - not the largest one when more are
        /// drawn, so that "the largest" cannot pass for "the one under the mouse".  The chart itself says what is
        /// drawn where; of a folder's points the middle one is taken.  Folder is -1 when no folder is drawn.
        /// </summary>
        static (int Folder, Point At, int Drawn) FolderSpot(ExploreView page)
        {
            var t = AppState.I.Tree;
            var chart = page.ChartForTest;
            var el = (FrameworkElement)chart;
            int top = AppState.I.Folder;
            var points = new Dictionary<int, List<Point>>();
            for (double y = 3; y < el.ActualHeight; y += 5)
                for (double x = 3; x < el.ActualWidth; x += 5)
                {
                    int n = chart.NodeAt(new Point(x, y));
                    while (n >= 0 && n != t.Root && n != top && t.Parent[n] != top) n = t.Parent[n];
                    if (n < 0 || n == t.Root || n == top || !t.IsDir(n) || t.ChildCount[n] == 0) continue;
                    if (!points.TryGetValue(n, out var list)) points[n] = list = new List<Point>();
                    list.Add(new Point(x, y));
                }
            if (points.Count == 0) return (-1, new Point(), 0);
            var folders = points.Keys.OrderByDescending(n => t.MetricOf(n)).ToList();
            int folder = folders[Math.Min(1, folders.Count - 1)];
            return (folder, points[folder][points[folder].Count / 2], folders.Count);
        }

        static bool ChartMenuGroups(ContextMenu menu) => menu.Items.Count == Charts.All.Length + 3 &&
            menu.Items[Charts.ShortcutCount] is Separator && menu.Items[menu.Items.Count - 2] is Separator &&
            menu.Items[menu.Items.Count - 1] is MenuItem arrange && Equals(arrange.Header, "Arrange chart shortcuts…");

        static string NameOn(MenuItem item) => ((item.Header as StackPanel)?.Children[0] as TextBlock)?.Text;

        static bool Marked(MenuItem item) => ((item.Header as StackPanel)?.Children[0] as TextBlock)?.FontWeight == FontWeights.SemiBold;

        /// <summary>
        /// Tests each chart's click and wheel gestures with --render-all, including selection and Ctrl+wheel zoom
        /// in the treemap. The other charts must zoom towards the pointer. The menu must mark the current chart.
        /// The point is handed to the page and to the chart as the mouse's place - the window is off-screen, and
        /// where the real mouse is must not matter.  (Mouse messages sent to the off-screen window were tried
        /// instead: WPF also asks Windows where the real mouse is, and with someone using the PC three runs in five
        /// failed.  --input-test does it all with the real mouse.)
        /// </summary>
        async Task<string> ChartInputCheck(ExploreView page)
        {
            var sb = new System.Text.StringBuilder();
            var t = AppState.I.Tree;
            bool all = true;
            void Line(bool ok, string text)
            {
                all &= ok;
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + text);
            }
            async Task Idle(int ms)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(ms);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            string Named(int node) => node < 0 ? "nothing" : node == t.Root ? t.GetPath(t.Root) : t.GetName(node);
            // FolderSpot groups points by their parent folder. The tile at the point can be a real file.
            string DoubleClick(Point at)
            {
                string openedPath = null;
                var previous = page.OpenFileForTest;
                page.OpenFileForTest = path => openedPath = path;
                try { page.ChartForTest.DoubleClickAt(at); }
                finally { page.OpenFileForTest = previous; }
                return openedPath;
            }
            ShowView("explore");
            foreach (var kind in Charts.All)
            {
                page.ShowChart(kind.Kind);
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                await Idle(500);   // drawn, and still
                if (kind.Kind == ChartKind.Treemap)
                {
                    var map = page.Treemap;
                    var pixels = map.TilePixels();
                    bool showNames = map.ShowNames;
                    map.ShowNames = !showNames;
                    map.Refresh();
                    await Idle(60);
                    Line(pixels.SequenceEqual(map.TilePixels()), "Treemap: switching labels preserves every tile's position, size and lighting");
                    map.ShowNames = showNames;
                    map.Refresh();
                    await Idle(60);
                }
                var spot = FolderSpot(page);
                if (spot.Folder < 0)
                {
                    // a folder with nothing but files in it has no folder to open: that is no fault of the chart
                    bool none = !Enumerable.Range(t.ChildStart[t.Root], t.ChildCount[t.Root]).Select(i => t.ChildList[i]).Any(d => t.IsDir(d) && t.ChildCount[d] > 0 && t.MetricOf(d) > 0);
                    Line(none, $"{kind.Name}: no folder is drawn in it" + (none ? " (there is none with anything in it)" : ""));
                    continue;
                }
                if (kind.Kind == ChartKind.Treemap)
                {
                    var state = AppState.I;
                    int tile = page.Treemap.NodeAt(spot.At);
                    page.Treemap.ClickAt(spot.At);
                    bool selected = state.Selected == tile && state.Folder == t.Root;
                    page.WheelAt(120, spot.At);
                    bool parent = state.Selected == t.Parent[tile] && state.Folder == t.Root;
                    page.WheelAt(-120, spot.At);
                    page.WheelAt(120, spot.At, control: true);
                    int zoom = t.IsDir(tile) ? tile : t.Parent[tile];
                    bool inside = state.Folder == zoom && state.Selected == tile;
                    page.WheelAt(-120, spot.At, control: true);
                    Line(selected && parent && inside && state.Selected == tile && state.Folder == t.Parent[zoom],
                        "Treemap: click selects, wheel selects parent and child, Ctrl+wheel zooms the selection and backs out one folder");
                    continue;
                }
                page.WheelAt(120, spot.At);   // one step forwards
                await Idle(200);              // (turns that follow at once are one turn to the page)
                int zoomedTo = AppState.I.Folder;
                page.WheelAt(-120, spot.At);
                await Idle(200);
                int backTo = AppState.I.Folder;
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                await Idle(500);
                int under = page.ChartForTest.NodeAt(spot.At);
                page.ChartForTest.ClickAt(spot.At);
                await Idle(100);
                bool opened = under >= 0 && AppState.I.Selected == under && (!(t.IsDir(under) && t.ChildCount[under] > 0) || AppState.I.Folder == under);
                Line(zoomedTo == spot.Folder && backTo == t.Root && opened,
                    $"{kind.Name}: the wheel forwards over {Named(spot.Folder)} ({(spot.Drawn > 1 ? $"the second largest of {spot.Drawn} folders drawn" : "the one folder drawn")}) opened {Named(zoomedTo)}, backwards {Named(backTo)}; " +
                    $"a click there, on {Named(under)}, chose {Named(AppState.I.Selected)} and shows {Named(AppState.I.Folder)}");
                // A double-click opens what one click opens: its second press is not a click in the folder the first
                // one opened.
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                await Idle(300);
                string spotPath = DoubleClick(spot.At);
                await Idle(100);
                int doubled = AppState.I.Folder;
                bool once = under >= 0 && AppState.I.Selected == under &&
                    doubled == (t.IsDir(under) && t.ChildCount[under] > 0 ? under : t.Root) &&
                    spotPath == (t.IsDir(under) || t.Has(under, NodeFlags.Virtual) ? null : t.GetPath(under));
                // Two notches at once go two folders in (when there is one under the pointer in the first) and two out.
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                page.WheelAt(120, spot.At);
                int second = page.ChartForTest.NodeAt(spot.At);   // laid out on demand, before it is drawn
                while (second >= 0 && second != t.Root && t.Parent[second] != spot.Folder) second = t.Parent[second];
                bool deeper = second >= 0 && second != t.Root && t.Parent[second] == spot.Folder && t.IsDir(second) && t.ChildCount[second] > 0;
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                await Idle(400);   // a new turn, not the rest of the last one
                page.WheelAt(240, spot.At);
                int two = AppState.I.Folder;
                page.WheelAt(-240, spot.At);
                bool twice = two == (deeper ? second : spot.Folder) && AppState.I.Folder == t.Root;
                // A double-click on a file opens it.
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                await Idle(300);
                var plot = (FrameworkElement)page.ChartForTest;
                int file = -1;
                var fileAt = new Point();
                for (double y = 3; y < plot.ActualHeight && file < 0; y += 5)
                    for (double x = 3; x < plot.ActualWidth; x += 5)
                    {
                        int n = page.ChartForTest.NodeAt(new Point(x, y));
                        if (n >= 0 && !t.IsDir(n) && !t.Has(n, NodeFlags.Virtual)) { file = n; fileAt = new Point(x, y); break; }
                    }
                string openedPath = file < 0 ? null : DoubleClick(fileAt);
                bool fileOpened = file < 0 || openedPath == t.GetPath(file);
                Line(once && twice && fileOpened,
                    $"{kind.Name}: a double-click on {Named(under)} shows {Named(doubled)} (what one click opens); two notches at once went to {Named(two)}" +
                    $"{(deeper ? "" : " (no folder under the pointer below it)")} and two back to {Named(AppState.I.Folder)}; " +
                    (file < 0 ? "no file is drawn by itself at the top" : $"a double-click on the file {Named(file)} opened {(openedPath == null ? "nothing" : Path.GetFileName(openedPath))}"));
            }
            await PanelsCheck(page, Idle, Line);
            AppState.I.Navigate(t.Root);
            AppState.I.Select(t.Root);
            // the menu of charts, as its button makes it (not opened: an open menu would show on the real screen)
            page.ShowChart(ChartKind.Icicle);
            var menu = page.ChartMenu();
            var items = menu.Items.OfType<MenuItem>().Where(i => i.Tag is ChartKind).ToList();
            bool names = items.Select(NameOn).SequenceEqual(Settings.Current.ChartOrder.Select(k => Charts.Of(k).Name));
            bool split = ChartMenuGroups(menu);
            string marked = string.Join(", ", items.Where(Marked).Select(NameOn));
            var shown = new List<ChartKind>();
            foreach (var item in items)
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                shown.Add(Settings.Current.Chart);
            }
            bool picks = shown.SequenceEqual(Settings.Current.ChartOrder);
            string markedLast = string.Join(", ", page.ChartMenu().Items.OfType<MenuItem>().Where(Marked).Select(NameOn));
            Line(names && split && marked == "Icicle" && picks && markedLast == Charts.Of(Settings.Current.ChartOrder.Last()).Name && page.ViewMore.IsChecked == true,
                $"the menu of charts lists the {items.Count} charts in their order ({names}), a line after the fourth ({split}), the chart on show marked ({marked}); " +
                $"each line shows its chart ({picks}), and the menu then marks that one ({markedLast}) and its button is the marked one ({page.ViewMore.IsChecked == true})");
            page.ShowChart(ChartKind.Sunburst);
            sb.AppendLine(all ? "CHART INPUT PASSED" : "CHART INPUT FAILED");
            return sb.ToString();
        }

        /// <summary>
        /// Explore's charts worked with the real mouse and keyboard on the real screen (--input-test [minutes]: the
        /// mouse is the person's, so this starts only once mouse and keyboard have been still for half a minute -
        /// waiting up to the minutes given for that - takes them for about forty seconds, and stops at once and
        /// steps aside when either is touched meanwhile).  The menu of charts is opened with a click and a chart
        /// picked from it; the wheel and click gestures are checked on every chart, then the whole window by its menu and
        /// the whole screen with F11 - where the taskbar must be under the window and the menu of charts above it -
        /// and back with Esc.  Nothing is clicked where another program's window is in the way, and no key is
        /// pressed while another program has the keyboard.
        /// </summary>
        async Task<string> InputTest(ExploreView page, string output)
        {
            const int StillFor = 30000;
            var sb = new System.Text.StringBuilder();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var t = AppState.I.Tree;
            uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            bool all = true;
            void Line(bool ok, string text)
            {
                all &= ok;
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + text);
            }
            async Task Settle(int ms = 250)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(ms);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            uint InputAt()
            {
                var last = new LASTINPUTINFO { cbSize = 8 };
                GetLastInputInfo(ref last);
                return last.dwTime;
            }
            // not while the person is at the PC
            int minutes = int.TryParse(Arg("--input-test"), out int given) ? given : 0;
            var giveUp = DateTime.UtcNow.AddMinutes(minutes);
            while (unchecked((uint)Environment.TickCount - InputAt()) < StillFor)
            {
                if (DateTime.UtcNow >= giveUp)
                    return $"The mouse or keyboard is in use (they must have been still for {StillFor / 1000} seconds): nothing was tried." + Environment.NewLine + "INPUT TEST NOT RUN" + Environment.NewLine;
                await Task.Delay(1000);
            }
            // ...and no further than the moment they come back: input later than the test's own, or the mouse
            // somewhere else than where the test left it, is theirs
            uint ownAt = (uint)Environment.TickCount;
            GetCursorPos(out POINT mouseWas);
            POINT put = mouseWas;
            void Theirs()
            {
                GetCursorPos(out POINT now);
                if (unchecked((int)(InputAt() - ownAt)) > 40 || now.X != put.X || now.Y != put.Y) throw new OperationCanceledException();
            }
            void Own()
            {
                GetCursorPos(out put);
                ownAt = (uint)Environment.TickCount;
            }
            IntPtr WindowAt(Point screen) => WindowFromPoint(new POINT { X = (int)screen.X, Y = (int)screen.Y });
            bool Ours(Point screen)
            {
                GetWindowThreadProcessId(WindowAt(screen), out uint process);
                return process == me;
            }
            Point Middle(FrameworkElement of) => new Point(of.ActualWidth / 2, of.ActualHeight / 2);
            // the real mouse put on a point of something in the window and used there, in one go; false (and nothing
            // done) when another program's window is at that point
            bool MouseAt(FrameworkElement on, Point at, Action use)
            {
                Theirs();
                var p = on.PointToScreen(at);
                if (!Ours(p)) return false;
                SetCursorPos((int)p.X, (int)p.Y);
                use();
                Own();
                return true;
            }
            async Task<bool> Click(FrameworkElement on, Point? at = null)
            {
                bool done = MouseAt(on, at ?? Middle(on), () =>
                {
                    mouse_event(0x0002 /* left button down */, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004 /* and up */, 0, 0, 0, UIntPtr.Zero);
                });
                await Settle(350);
                return done;
            }
            async Task<bool> Wheel(FrameworkElement on, Point at, int steps)
            {
                bool done = MouseAt(on, at, () => mouse_event(0x0800 /* the wheel */, 0, 0, unchecked((uint)(steps * 120)), UIntPtr.Zero));
                await Settle(300);
                return done;
            }
            async Task<bool> Press(byte key, bool shift = false)
            {
                Theirs();
                if (GetForegroundWindow() != hwnd) return false;
                if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
                keybd_event(key, 0, 0, UIntPtr.Zero);
                keybd_event(key, 0, 2 /* released */, UIntPtr.Zero);
                if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
                Own();
                await Settle(350);
                return true;
            }
            void Grab(RECT r, string file)
            {
                using (var picture = new System.Drawing.Bitmap(r.Right - r.Left, r.Bottom - r.Top))
                {
                    using (var g = System.Drawing.Graphics.FromImage(picture)) g.CopyFromScreen(r.Left, r.Top, 0, 0, picture.Size);
                    picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            // the menu of charts, when it is open (it is a window of its own)
            ContextMenu OpenMenu() => PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).Where(v => v != null)
                .SelectMany(v => Descendants<ContextMenu>(v)).FirstOrDefault(m => m.IsOpen);
            bool Shown(FrameworkElement e) => e.Visibility == Visibility.Visible;
            string Named(int node) => node < 0 ? "nothing" : node == t.Root ? t.GetPath(t.Root) : t.GetName(node);

            double offScreen = Left;
            IntPtr inFront = GetForegroundWindow();   // the person's window: it gets the keyboard back afterwards
            bool stopped = false;
            try
            {
                Left = 60;
                Top = 40;
                WindowState = WindowState.Normal;
                Topmost = true;   // above whatever else is open, until the first click has made it the active window
                AppState.I.Navigate(t.Root);
                page.ShowChart(ChartKind.Sunburst);
                await Settle(600);
                GetWindowRect(hwnd, out RECT home);
                var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO)) };
                GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info);
                var screen = info.rcMonitor;

                // 1. the menu of charts: opened with a click, a chart picked from it, opened again and left with Esc
                bool reached = await Click(page.ViewMore);
                bool active = IsActive;
                if (active) Topmost = false;
                var menu = OpenMenu();
                if (menu == null) Line(false, "the menu of charts: a click on its button opened " + (reached ? "nothing" : "nothing - another program's window was over the button"));
                else
                {
                    var items = menu.Items.OfType<MenuItem>().Where(i => i.Tag is ChartKind).ToList();
                    bool names = items.Select(NameOn).SequenceEqual(Settings.Current.ChartOrder.Select(k => Charts.Of(k).Name));
                    bool split = ChartMenuGroups(menu);
                    string marked = string.Join(", ", items.Where(Marked).Select(NameOn));
                    // where it is: under its button, the whole of it on the screen, and nothing over any line of it
                    var first = items[0].PointToScreen(new Point(0, 0));
                    var lastItem = items[items.Count - 1];
                    var last = lastItem.PointToScreen(new Point(lastItem.ActualWidth, lastItem.ActualHeight));
                    var button = page.ViewMore.PointToScreen(new Point(0, page.ViewMore.ActualHeight));
                    bool placed = first.Y >= button.Y - 2 && first.X >= screen.Left && last.X <= screen.Right && last.Y <= screen.Bottom &&
                                  items.All(i => Ours(i.PointToScreen(Middle(i))) && WindowAt(i.PointToScreen(Middle(i))) != hwnd);
                    Grab(new RECT { Left = home.Left, Top = home.Top, Right = Math.Max(home.Right, (int)last.X + 8), Bottom = Math.Max(home.Bottom, (int)last.Y + 8) }, output + ".menu.png");
                    Line(active && names && split && marked == "Sunburst" && placed,
                        $"the menu of charts: a click on its button opened it and made the window the active one ({active}); it lists the {items.Count} charts in their order ({names}), " +
                        $"a line after the fourth ({split}), the chart on show marked ({marked}); it is under its button, wholly on the screen and nothing is over it ({placed}: {first.X:0},{first.Y:0} to {last.X:0},{last.Y:0})");
                    bool picked = await Click(items.Single(i => Equals(i.Tag, ChartKind.Squares)));
                    Line(picked && Settings.Current.Chart == ChartKind.Squares && !menu.IsOpen && Shown(page.Squares) && !Shown(page.Sunburst) && page.ViewMore.IsChecked == true && page.ChartShortcuts.Children.OfType<RadioButton>().All(b => b.IsChecked != true),
                        $"a click on Squares in it: the chart is {Charts.Of(Settings.Current.Chart).Name}, the menu is closed ({!menu.IsOpen}) and its button is the marked one ({page.ViewMore.IsChecked == true})");
                    await Click(page.ViewMore);
                    var again = OpenMenu();
                    string markedNow = again == null ? "not open" : string.Join(", ", again.Items.OfType<MenuItem>().Where(Marked).Select(NameOn));
                    bool left = again != null && await Press(0x1B /* Esc */) && !again.IsOpen;
                    Line(markedNow == "Squares" && left && Settings.Current.Chart == ChartKind.Squares && page.ViewMore.IsChecked == true,
                        $"opened again it marks {markedNow}; Esc closes it ({left}) and the chart stays {Charts.Of(Settings.Current.Chart).Name}, its button marked ({page.ViewMore.IsChecked == true})");
                }

                // 2. Use each chart's click and wheel gestures with the real pointer.
                foreach (var kind in Charts.All)
                {
                    page.ShowChart(kind.Kind);
                    AppState.I.Navigate(t.Root);
                    AppState.I.Select(t.Root);
                    await Settle(600);   // drawn, and still
                    var el = (FrameworkElement)page.ChartForTest;
                    var spot = FolderSpot(page);
                    if (spot.Folder < 0)
                    {
                        Line(false, $"{kind.Name}: no folder is drawn in it");
                        continue;
                    }
                    if (kind.Kind == ChartKind.Treemap)
                    {
                        int tile = page.Treemap.NodeAt(spot.At);
                        bool selected = await Click(el, spot.At) && AppState.I.Selected == tile && AppState.I.Folder == t.Root;
                        bool parent = await Wheel(el, spot.At, 1) && AppState.I.Selected == t.Parent[tile];
                        bool child = await Wheel(el, spot.At, -1) && AppState.I.Selected == tile;
                        Line(selected && parent && child && AppState.I.Folder == t.Root, "Treemap: a click selects the tile and the wheel selects its parent and reselects the tile");
                        continue;
                    }
                    bool turned = await Wheel(el, spot.At, 1);
                    int zoomedTo = AppState.I.Folder;
                    await Wheel(el, spot.At, -1);
                    int backTo = AppState.I.Folder;
                    AppState.I.Navigate(t.Root);
                    AppState.I.Select(t.Root);
                    await Settle(600);
                    int under = page.ChartForTest.NodeAt(spot.At);
                    bool clicked = await Click(el, spot.At);
                    bool opened = clicked && under >= 0 && AppState.I.Selected == under && (!(t.IsDir(under) && t.ChildCount[under] > 0) || AppState.I.Folder == under);
                    Line(turned && zoomedTo == spot.Folder && backTo == t.Root && opened,
                        $"{kind.Name}: the wheel forwards over {Named(spot.Folder)} ({(spot.Drawn > 1 ? $"the second largest of {spot.Drawn} folders drawn" : "the one folder drawn")}) opened {Named(zoomedTo)}, backwards {Named(backTo)}; " +
                        $"a click there, on {Named(under)}, chose {Named(AppState.I.Selected)} and shows {Named(AppState.I.Folder)}" + (turned && clicked ? "" : " - another program's window was in the way"));
                }

                // 3. the whole window by its menu, the whole screen with F11, the wheel and the menu there, and back
                page.ShowChart(ChartKind.Bubbles);
                AppState.I.Navigate(t.Root);
                AppState.I.Select(t.Root);
                await Settle(500);
                page.ChartsOnlyMenuForTest().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Settle(300);
                bool wide = page.ChartsOnlyForTest && !Shown(NavRail) && !Shown(StatusBar) && Shown(TitleBar) && !Shown(page.ListCard);
                GetWindowRect(hwnd, out RECT asWindow);
                bool f11 = await Press(0x7A /* F11 */);
                await Settle(300);
                GetWindowRect(hwnd, out RECT during);
                bool covers = f11 && Same(during, screen) && !Shown(TitleBar) && Topmost;
                Line(wide && Same(asWindow, home) && covers, $"the menu gave the charts the whole window ({wide}, the window where it was: {Same(asWindow, home)}); F11 the whole screen: the window is {Say(during)}, the screen {Say(screen)}, the title bar gone ({!Shown(TitleBar)})");
                // the taskbar: what is on top where it lies?
                IntPtr bar = FindWindow("Shell_TrayWnd", null);
                if (bar == IntPtr.Zero || !GetWindowRect(bar, out RECT barAt)) Line(true, "no taskbar was found to look under");
                else
                {
                    int l = Math.Max(barAt.Left, screen.Left), r = Math.Min(barAt.Right, screen.Right), up = Math.Max(barAt.Top, screen.Top), down = Math.Min(barAt.Bottom, screen.Bottom);
                    if (r - l < 40 || down - up < 8) Line(true, $"the taskbar ({Say(barAt)}) is not on this screen, or hides itself");
                    else
                    {
                        var places = new[] { new Point(l + 20, (up + down) / 2), new Point((l + r) / 2, (up + down) / 2), new Point(r - 20, (up + down) / 2) };
                        bool below = places.All(p => GetAncestor(WindowAt(p), 2 /* the window it belongs to */) == hwnd);
                        Line(below, $"the taskbar ({Say(barAt)}) is under the window at its left end, its middle and its right end: {below}");
                    }
                }
                Grab(screen, output + ".screen.png");
                var inScreen = FolderSpot(page);
                var bubbles = (FrameworkElement)page.ChartForTest;
                bool turnedThere = inScreen.Folder >= 0 && await Wheel(bubbles, inScreen.At, 1);
                int zoomedThere = AppState.I.Folder;
                if (inScreen.Folder >= 0) await Wheel(bubbles, inScreen.At, -1);
                Line(turnedThere && zoomedThere == inScreen.Folder && AppState.I.Folder == t.Root,
                    $"on the whole screen the wheel forwards over {Named(inScreen.Folder)} opened {Named(zoomedThere)}, and backwards {Named(AppState.I.Folder)}");
                // its buttons are at the very top of the screen now, where a title bar would take the click
                bool reachedThere = await Click(page.ViewMore);
                var menuThere = OpenMenu();
                if (menuThere == null) Line(false, "on the whole screen a click on the menu's button opened nothing" + (reachedThere ? "" : " - another program's window was over the button"));
                else
                {
                    var items = menuThere.Items.OfType<MenuItem>().ToList();
                    bool above = items.All(i => Ours(i.PointToScreen(Middle(i))) && WindowAt(i.PointToScreen(Middle(i))) != hwnd);
                    Grab(screen, output + ".screen-menu.png");
                    bool picked = await Click(items[(int)ChartKind.Flow]);
                    GetWindowRect(hwnd, out RECT still);
                    Line(above && picked && Settings.Current.Chart == ChartKind.Flow && Shown(page.Flow) && Same(still, screen),
                        $"on the whole screen the menu of charts opens above the window ({above}); a click on Flow shows {Charts.Of(Settings.Current.Chart).Name}, still on the whole screen ({Same(still, screen)})");
                }
                bool next = await Press(0x43 /* C */);
                var afterC = Settings.Current.Chart;
                bool before = await Press(0x43, shift: true);
                Line(next && afterC == ChartKind.Squares && before && Settings.Current.Chart == ChartKind.Flow, $"the C key went on to {Charts.Of(afterC).Name}, Shift+C back to {Charts.Of(Settings.Current.Chart).Name}");
                bool esc1 = await Press(0x1B);
                await Settle(300);
                GetWindowRect(hwnd, out RECT afterEsc);
                bool toWindow = esc1 && Same(afterEsc, home) && Shown(TitleBar) && !Shown(NavRail) && !Topmost;
                bool esc2 = await Press(0x1B);
                bool toPage = esc2 && Shown(NavRail) && Shown(StatusBar) && Shown(page.ListCard);
                Line(toWindow && toPage, $"Esc went back to the whole window ({toWindow}: the window is {Say(afterEsc)}, before {Say(home)}), Esc again to the page ({toPage})");
                // F11 from the page itself, and out with the button the chart shows meanwhile
                bool f11Again = await Press(0x7A);
                await Settle(300);
                GetWindowRect(hwnd, out RECT duringAgain);
                bool leftByButton = await Click(page.LeaveFullBtn);
                await Settle(300);
                GetWindowRect(hwnd, out RECT atEnd);
                Line(f11Again && Same(duringAgain, screen) && leftByButton && Same(atEnd, home) && Shown(NavRail) && Shown(TitleBar) && Shown(page.ListCard) && !Topmost,
                    $"F11 from the page covered the screen ({Same(duringAgain, screen)}); a click on the button that leaves gave the page back ({leftByButton && Shown(NavRail) && Shown(page.ListCard)}), the window {Say(atEnd)} as before ({Same(atEnd, home)})");
            }
            catch (OperationCanceledException)
            {
                stopped = true;
            }
            finally
            {
                // out of the way, whatever state it was in; the keyboard back to the window that had it; and the
                // mouse where it was, unless the person has it again
                page.LeaveFull();
                Topmost = false;
                WindowState = WindowState.Normal;
                Left = offScreen;
                if (GetForegroundWindow() == hwnd && inFront != IntPtr.Zero) SetForegroundWindow(inFront);
                if (!stopped) SetCursorPos(mouseWas.X, mouseWas.Y);
            }
            sb.AppendLine(stopped ? "The mouse or keyboard was used meanwhile: the test stopped there and stepped aside." + Environment.NewLine + "INPUT TEST NOT FINISHED"
                : all ? "INPUT TEST PASSED" : "INPUT TEST FAILED");
            return sb.ToString();
        }

        /// <summary>
        /// Charts beside the chart of the toolbar: four at once and no more, following the folder that a click in any of
        /// them opens, each answering the wheel itself, another chosen in one, and all closed again.
        /// </summary>
        async Task PanelsCheck(ExploreView page, Func<int, Task> idle, Action<bool, string> line)
        {
            var s = AppState.I;
            var t = s.Tree;
            page.ShowChart(ChartKind.Sunburst);
            s.Navigate(t.Root);
            s.Select(t.Root);
            for (int i = 0; i <= Charts.MostPanels; i++) page.AddChartPanel();
            await idle(500);
            int count = page.PanelCountForTest;
            var kinds = Enumerable.Range(0, count).Select(page.PanelKindForTest).ToList();
            var plots = Enumerable.Range(0, count).Select(i => (FrameworkElement)page.PanelChartForTest(i)).ToList();
            bool added = count == Charts.MostPanels && !page.AddChartBtn.IsEnabled && !kinds.Contains(ChartKind.Sunburst) &&
                kinds.Distinct().Count() == count && Settings.Current.ExtraCharts.SequenceEqual(kinds) && page.MainHeading.IsVisible;
            bool laidOut = plots.All(e => e.ActualWidth > 80 && e.ActualHeight > 60) && page.Sunburst.ActualWidth > 80 && page.Sunburst.ActualHeight > 60;
            line(added && laidOut, $"Four charts at once: the sunburst ({(int)page.Sunburst.ActualWidth}x{(int)page.Sunburst.ActualHeight}) and " +
                string.Join(", ", kinds.Select((k, i) => $"{Charts.Of(k).Name} ({(int)plots[i].ActualWidth}x{(int)plots[i].ActualHeight})")) +
                $"; a fifth is not added ({count} added)");
            line(!page.ChartCaption.IsVisible && !page.ChartShortcuts.IsVisible && !page.ViewMore.IsVisible &&
                !page.ChartToolDivider.IsVisible && !page.NamesToggle.IsVisible && !page.ChartOptions.IsVisible &&
                page.PanelSettingsButtonForTest(-1).IsVisible && Enumerable.Range(0, count).All(i => page.PanelSettingsButtonForTest(i).IsVisible),
                "With several charts, each panel has its own picker and settings menu.");
            // a click on a folder in an added chart (not the treemap, where a click only selects) opens it in all of them
            int which = kinds.FindIndex(k => k != ChartKind.Treemap);
            var chart = page.PanelChartForTest(which);
            int folder = -1;
            var at = new Point();
            for (double y = 3; y < plots[which].ActualHeight && folder < 0; y += 5)
                for (double x = 3; x < plots[which].ActualWidth; x += 5)
                {
                    int n = chart.NodeAt(new Point(x, y));
                    if (n >= 0 && n != t.Root && t.Parent[n] == t.Root && t.IsDir(n) && t.ChildCount[n] > 0) { folder = n; at = new Point(x, y); break; }
                }
            bool follows = false, wheeled = false;
            int inside = 0, outside = 0, opened = -1;
            if (folder >= 0)
            {
                chart.ClickAt(at);
                await idle(200);
                opened = s.Folder;
                foreach (var c in Enumerable.Range(0, count).Select(page.PanelChartForTest).Append(page.ChartForTest))
                {
                    var e = (FrameworkElement)c;
                    for (double y = 3; y < e.ActualHeight; y += 9)
                        for (double x = 3; x < e.ActualWidth; x += 9)
                        {
                            int n = c.NodeAt(new Point(x, y));
                            if (n < 0) continue;
                            if (t.IsAncestorOrSelf(folder, n)) inside++;
                            else outside++;
                        }
                }
                follows = s.Folder == folder && inside > 0 && outside == 0;
                // the wheel turned back over the added chart, through the page's own handler, goes up one folder
                ((UIElement)chart).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                await idle(100);
                wheeled = s.Folder == t.Root;
            }
            line(follows && wheeled, folder < 0 ? $"{Charts.Of(kinds[which]).Name} beside the sunburst draws no folder to click" :
                $"a click on {t.GetName(folder)} in the {Charts.Of(kinds[which]).Name} beside the sunburst opened {(opened < 0 ? "nothing" : t.GetPath(opened))} in all four " +
                $"({inside:N0} points of them inside it, {outside:N0} outside); the wheel turned back over it went up to {t.GetPath(s.Folder)}");
            // Narrow panels put the chart name on the menu. Give all four panels the window
            // before testing a shortcut, so the test clicks a control a person could see.
            bool compact = !page.PanelShortcutsForTest(0).Any(b => b.IsVisible);
            if (compact)
            {
                var menu = page.PanelTypeButtonForTest(0);
                line(menu.IsVisible && menu.IsChecked == true && page.PanelNameForTest(0).Text == Charts.Of(kinds[0]).Name,
                    "The compact chart menu identifies the selected chart.");
                page.ChartsOnlyMenuForTest().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await idle(100);
            }
            var shortcut = page.PanelShortcutsForTest(0).First(b =>
                b.IsVisible && b.IsChecked != true && (ChartKind)b.Tag != ChartKind.Sunburst);
            var chosenKind = (ChartKind)shortcut.Tag;
            shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await idle(100);
            line(shortcut.IsChecked == true && page.PanelKindForTest(0) == chosenKind && Settings.Current.ExtraCharts[0] == chosenKind &&
                ReferenceEquals(page.ChartForTest, page.Sunburst) && ((FrameworkElement)page.PanelChartForTest(0)).ActualWidth > 80,
                "A shortcut changes its own chart and leaves the first chart in place.");
            if (compact)
            {
                page.LeaveEnlarged();
                await idle(100);
            }
            while (page.PanelCountForTest > 1) page.RemovePanelForTest(page.PanelCountForTest - 1);
            page.MainCloseForTest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await idle(100);
            line(page.AddChartBtn.IsEnabled && Settings.Current.ExtraCharts.Length == 0 && !page.MainHeading.IsVisible &&
                Settings.Current.Chart == chosenKind && page.ViewMore.IsVisible,
                "Closing the first chart gives the card and toolbar picker to the remaining chart.");
            page.CloseChartBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await idle(100);
            line(!page.ChartCard.IsVisible && page.ShowChartBtn.IsVisible && !Settings.Current.ExploreChartVisible &&
                Math.Abs(page.ListCard.ActualWidth - page.Body.ActualWidth) < 1,
                "Closing the last chart gives the entire pane to the folder tree.");
            page.ShowChartBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await idle(100);
            line(page.ChartCard.IsVisible && !page.ShowChartBtn.IsVisible && Settings.Current.ExploreChartVisible &&
                Settings.Current.Chart == chosenKind, "Show chart restores the last chart and the split layout.");
        }

        /// <summary>
        /// --chart-times: every chart of the folder on show put on, and all of them a second time, with the time
        /// from the click until the chart is drawn.  (The first time, a chart of columns counts every file below the
        /// folder; the second time it knows them.)
        /// </summary>
        async Task<List<string>> ChartTimes(ExploreView page)
        {
            var t = AppState.I.Tree;
            int folder = AppState.I.Folder >= 0 ? AppState.I.Folder : t.Root;
            var times = new long[2, Charts.All.Length];
            var placed = new long[2];
            for (int round = 0; round < 2; round++)
                foreach (var kind in Charts.All)
                {
                    var drawn = System.Diagnostics.Stopwatch.StartNew();
                    page.ShowChart(kind.Kind);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    times[round, (int)kind.Kind] = drawn.ElapsedMilliseconds;
                    await NamesPlaced(page);
                    if (kind.Kind == ChartKind.Cloud) placed[round] = drawn.ElapsedMilliseconds;
                    await Task.Delay(300);
                }
            var lines = new List<string> { $"each chart of {t.GetPath(folder)} ({t.Files[folder]:N0} files below it; {t.Count:N0} entries in the scan), from the click until it is drawn - the first time, and again:" };
            foreach (var kind in Charts.All)
                lines.Add($"{kind.Name,-12} {times[0, (int)kind.Kind],6:N0} ms {times[1, (int)kind.Kind],6:N0} ms");
            lines.Add($"the name cloud tried every name after {placed[0]:N0} ms and {placed[1]:N0} ms");
            return lines;
        }

        /// <summary>
        /// --wheel-times: the wheel turned in the chart on show, into the largest folder below as far down as there
        /// are folders, and back out to where it started - three times - with the time from each turn until the page
        /// takes input again (the chart, the list and the path all up to date).
        /// </summary>
        async Task<List<string>> WheelTimes(ExploreView page)
        {
            var s = AppState.I;
            var t = s.Tree;
            async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            // the chart is drawn in the render pass, before anything waiting at Loaded
            async Task Drawn() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            await Idle();
            var into = new List<long>();
            var outOf = new List<long>();
            var intoDrawn = new List<long>();
            var outDrawn = new List<long>();
            var intoPlaced = new List<long>();
            var outPlaced = new List<long>();
            int start = s.Folder, depth = 0;
            for (int round = 0; round < 3; round++)
            {
                while (true)
                {
                    int next = -1;
                    for (int i = 0, c = t.ChildCount[s.Folder]; i < c; i++)
                    {
                        int child = t.ChildList[t.ChildStart[s.Folder] + i];
                        if (t.IsDir(child) && t.ChildCount[child] > 0) { next = child; break; }   // largest first
                    }
                    if (next < 0) break;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    page.WheelInto(next);
                    await Drawn();
                    intoDrawn.Add(sw.ElapsedTicks);
                    await Idle();
                    into.Add(sw.ElapsedTicks);
                    await NamesPlaced(page);
                    intoPlaced.Add(sw.ElapsedTicks);
                }
                depth = Math.Max(depth, into.Count / (round + 1));
                while (s.Folder != start && s.Folder != s.ExploreRoot)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    page.WheelOut();
                    await Drawn();
                    outDrawn.Add(sw.ElapsedTicks);
                    await Idle();
                    outOf.Add(sw.ElapsedTicks);
                    await NamesPlaced(page);
                    outPlaced.Add(sw.ElapsedTicks);
                }
            }
            string Ms(IEnumerable<long> ticks) => (ticks.Any() ? ticks.Average() * 1000.0 / System.Diagnostics.Stopwatch.Frequency : 0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            string Max(IEnumerable<long> ticks) => (ticks.Any() ? ticks.Max() * 1000.0 / System.Diagnostics.Stopwatch.Frequency : 0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            // A quick spin as a hand gives it: twelve notches 25 ms apart with the pointer still, over the largest
            // folder of the inner ring - how many levels it goes, and how many frames are drawn meanwhile.
            var chart = (FrameworkElement)page.ChartForTest;
            Point spot = new Point(-1, -1);
            for (double r = 4; r < Math.Min(chart.ActualWidth, chart.ActualHeight) / 2; r += 2)
            {
                var p = new Point(chart.ActualWidth / 2 + r * Math.Sin(0.09), chart.ActualHeight / 2 - r * Math.Cos(0.09));
                int n = page.ChartForTest.NodeAt(p);
                if (n >= 0 && n != start && t.Parent[n] == start && t.IsDir(n)) { spot = p; break; }
            }
            var spins = new List<string>();
            int frames = 0;
            EventHandler counted = (o, e) => frames++;
            for (int round = 0; round < 3 && spot.X >= 0; round++)
            {
                s.Navigate(start);
                s.Select(start);
                await Idle();
                await Task.Delay(500);
                frames = 0;
                System.Windows.Media.CompositionTarget.Rendering += counted;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int turn = 0; turn < 12; turn++)
                {
                    page.QueueTurnForTest(120, spot);   // as the mouse's turns come in
                    await Task.Delay(25);
                }
                await Idle();
                long spun = sw.ElapsedMilliseconds;
                await Task.Delay(400);   // what the last turn sets going
                System.Windows.Media.CompositionTarget.Rendering -= counted;
                int levels = 0;
                for (int v = s.Folder; v >= 0 && v != start; v = t.Parent[v]) levels++;
                spins.Add($"quick spin     12 turns in {spun} ms: {levels} levels down, {frames} frames drawn in the {sw.ElapsedMilliseconds} ms until it stood still");
            }
            s.Navigate(start);
            s.Select(start);
            var lines = new List<string>
            {
                $"the wheel in the {Settings.Current.Chart} chart of {t.GetPath(start)} ({t.Count:N0} entries in the scan), {depth} levels down and back, three times:",
                $"into a folder  {into.Count,3} turns, drawn in {Ms(intoDrawn)} ms on average ({Max(intoDrawn)} ms the slowest), all up to date in {Ms(into)} ms ({Max(into)} ms)",
                $"out of it      {outOf.Count,3} turns, drawn in {Ms(outDrawn)} ms on average ({Max(outDrawn)} ms the slowest), all up to date in {Ms(outOf)} ms ({Max(outOf)} ms)",
            };
            if (ChartsOnShow(page).Any(c => c is Controls.CloudChart))
                lines.Add($"name cloud     every name tried: into a folder in {Ms(intoPlaced)} ms on average ({Max(intoPlaced)} ms the slowest), out of it in {Ms(outPlaced)} ms ({Max(outPlaced)} ms)");
            lines.AddRange(spins);
            return lines;
        }

        /// <summary>The chart of the toolbar and those beside it.</summary>
        static IEnumerable<Controls.IFolderChart> ChartsOnShow(ExploreView page)
        {
            yield return page.ChartForTest;
            for (int i = 0; i < page.PanelCountForTest; i++) yield return page.PanelChartForTest(i);
        }

        /// <summary>Until a name cloud on show has tried every name of its folder (it places them a few at a time, while
        /// the window is idle).</summary>
        async Task NamesPlaced(ExploreView page)
        {
            while (ChartsOnShow(page).Any(c => c is Controls.CloudChart cloud && cloud.Placing))
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        internal async Task Capture(string file, FrameworkElement surface = null, bool includeAdorners = false)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            // the picture of the cloud once it has tried every name, as it then stays
            if (_views.TryGetValue("explore", out var explore) && explore is ExploreView cloudPage) await NamesPlaced(cloudPage);
            var root = includeAdorners ? (FrameworkElement)PresentationSource.FromVisual(this).RootVisual : RootBorder;
            var dpi = VisualTreeHelper.GetDpi(root);
            var rtb = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            rtb.Render(root);
            BitmapSource frame = rtb;
            if (surface != null && surface != root)
            {
                var bounds = surface.TransformToAncestor(root).TransformBounds(new Rect(surface.RenderSize));
                int x = Math.Max(0, (int)Math.Floor(bounds.Left * dpi.DpiScaleX));
                int y = Math.Max(0, (int)Math.Floor(bounds.Top * dpi.DpiScaleY));
                int right = Math.Min(rtb.PixelWidth, (int)Math.Ceiling(bounds.Right * dpi.DpiScaleX));
                int bottom = Math.Min(rtb.PixelHeight, (int)Math.Ceiling(bounds.Bottom * dpi.DpiScaleY));
                frame = new CroppedBitmap(rtb, new Int32Rect(x, y, right - x, bottom - y));
            }
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(frame));
            using (var fs = File.Create(file)) enc.Save(fs);
        }

        /// <summary>
        /// --render ... --view search --type "words" --typing-times: the words typed a key at a time, 120 ms apart as a
        /// quick typist types them, eight times over (the box emptied in between). Each key is handed to the window from
        /// another thread at its moment, so how long it waited for the window is measured: that is how late the letter
        /// showed in the box. Each round says how long after the last key the results for the whole words were laid out,
        /// how long the longest key waited, and how many lists the page showed on the way.
        /// </summary>
        async Task<List<string>> TypingTimes(string view, Controls.SearchBox box, string words)
        {
            const int Gap = 120, Rounds = 8;
            Func<bool> shown;
            Func<int> lists;
            if (GetView(view) is SearchView search) { shown = () => search.ShowsResultsFor(words); lists = () => search.ListsShown; }
            else if (GetView(view) is LargestFilesView files) { shown = () => files.ShowsResultsFor(words); lists = () => files.ListsShown; }
            else return new List<string> { "--typing-times types into Search or Largest files" };
            var lines = new List<string> { $"\"{words}\" typed into {view}, a key every {Gap} ms, {Rounds} times; {AppState.I.Tree?.Count:N0} entries in the scan" };
            var results = new List<double>();
            var waits = new List<double>();
            for (int round = 1; round <= Rounds; round++)
            {
                box.Text = "";
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(400);
                int before = lists(), gen2 = GC.CollectionCount(2), gen0 = GC.CollectionCount(0);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double longest = 0;
                var lastHandled = new TaskCompletionSource<double>();
                _ = Task.Run(() =>
                {
                    for (int i = 0; i < words.Length; i++)
                    {
                        while (clock.Elapsed.TotalMilliseconds < i * Gap) Thread.SpinWait(20);
                        double posted = clock.Elapsed.TotalMilliseconds;
                        string text = words.Substring(0, i + 1);
                        bool last = i == words.Length - 1;
                        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                        {
                            double now = clock.Elapsed.TotalMilliseconds;
                            longest = Math.Max(longest, now - posted);
                            box.Text = text;
                            if (last) lastHandled.SetResult(now);
                        }));
                    }
                });
                double lastKey = await lastHandled.Task;
                while (!shown()) await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);   // laid out
                double after = clock.Elapsed.TotalMilliseconds - lastKey;
                lines.Add($"round {round}: results {after:N1} ms after the last key; longest wait of a key {longest:N1} ms; {lists() - before} lists shown" +
                          $" ({GC.CollectionCount(0) - gen0} quick and {GC.CollectionCount(2) - gen2} full collections of memory)");
                if (round > 1) { results.Add(after); waits.Add(longest); }
            }
            results.Sort();
            waits.Sort();
            lines.Add($"rounds 2-{Rounds}, median: results {results[results.Count / 2]:N1} ms after the last key, longest wait of a key {waits[waits.Count / 2]:N1} ms");
            return lines;
        }

        async Task TimeSettings(string output)
        {
            await WarmUpForTest();
            async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var rows = new List<string> { "action\tround\tquery\tlayout_ms\tidle_ms\tmax_gap_after_layout_ms" };
            var watch = new System.Diagnostics.Stopwatch();
            for (int i = 1; i <= 7; i++)
            {
                ShowView("home");
                await Idle();
                watch.Restart();
                ShowView("settings");
                UpdateLayout();
                double layout = watch.Elapsed.TotalMilliseconds;
                await Idle();
                rows.Add(FormattableString.Invariant($"open\t{i}\t\t{layout:F2}\t{watch.Elapsed.TotalMilliseconds:F2}\t"));
            }

            var field = GetView<SettingsView>("settings").SearchField;
            var pulse = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(1) };
            double last = 0, longest = 0;
            void Sample()
            {
                double now = watch.Elapsed.TotalMilliseconds;
                longest = Math.Max(longest, now - last);
                last = now;
            }
            pulse.Tick += (s, e) => Sample();
            for (int i = 1; i <= 3; i++)
            {
                foreach (string query in new[] { "t", "th", "the", "them", "theme", "" })
                {
                    watch.Restart();
                    field.Text = query;
                    UpdateLayout();
                    double layout = last = watch.Elapsed.TotalMilliseconds;
                    longest = 0;
                    pulse.Start();
                    try { await Idle(); }
                    finally { pulse.Stop(); }
                    Sample();
                    string action = query.Length == 0 ? "clear" : "type";
                    rows.Add(FormattableString.Invariant($"{action}\t{i}\t{query}\t{layout:F2}\t{last:F2}\t{longest:F2}"));
                }
            }
            File.WriteAllLines(output, rows);
        }

        /// <summary>--warm-up: before the timing starts, what the window does by itself once the first page is drawn and
        /// it has a few idle seconds (<see cref="WarmUp"/>), so that a run times openings as a user who did not click at
        /// once gets them. Without it a run times first openings, compiling included.</summary>
        async Task<string> WarmUpForTest()
        {
            if (Arg("--warm-up") == null) return "";
            WarmUp.Start(Dispatcher);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!WarmUp.Done && clock.ElapsedMilliseconds < 60000) await Task.Delay(20);
            return $"warm-up: {WarmUp.Compiled:N0} methods compiled in {WarmUp.BusyMs:N0} ms of the window's time, {clock.ElapsedMilliseconds:N0} ms in all";
        }

        async Task CheckSidebar(string output)
        {
            async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var page = ViewHost.Content;
            int folder = AppState.I.Folder, selected = AppState.I.Selected, width = Settings.Current.SidebarWidth;
            SetSidebarWidth(SidebarMin);
            await Idle();
            double before = ViewHost.ActualWidth, sidebar = NavRail.ActualWidth;
            SidebarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            double expanded = ViewHost.ActualWidth;
            bool hidden = !NavRail.IsVisible && !SidebarSplitter.IsVisible && SidebarButton.IsVisible && StatusBar.IsVisible &&
                          RootGrid.ColumnDefinitions[0].ActualWidth == 0 && Math.Abs(expanded - before - sidebar) < 1;
            await Capture(output + ".hidden.png");
            bool chart = true;
            if (page is ExploreView explore && AppState.I.Tree != null && Settings.Current.ExploreChartVisible)
            {
                explore.ChartsOnlyMenuForTest().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Idle();
                chart = !SidebarButton.IsVisible && !StatusBar.IsVisible && explore.LeaveEnlarged();
                await Idle();
                chart &= !NavRail.IsVisible && SidebarButton.IsVisible && StatusBar.IsVisible;
            }
            SidebarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            bool restored = NavRail.IsVisible && SidebarSplitter.IsVisible && NavRail.ActualWidth == sidebar &&
                            ViewHost.ActualWidth == before && ReferenceEquals(page, ViewHost.Content) &&
                            AppState.I.Folder == folder && AppState.I.Selected == selected;
            SetSidebarWidth(width);
            File.WriteAllText(output + ".txt", $"Page width {before} to {expanded}, sidebar {sidebar}. Full width {hidden}, chart {chart}, restored {restored}." +
                Environment.NewLine + (hidden && chart && restored ? "SIDEBAR PASSED" : "SIDEBAR FAILED"));
        }

        /// <summary>Smoke test: drives navigation, selection, metric / chart switches and a duplicate search, capturing every page.</summary>
        async Task RenderAll(string dir, string scan)
        {
            Directory.CreateDirectory(dir);
            var tree = await Task.Run(() => ScanEngine.Scan(new ScanOptions { Path = scan }, new ScanProgress(), CancellationToken.None));
            AppState.I.SetTree(tree);
            if (AppState.I.AppsLoading != null) await AppState.I.AppsLoading;
            var s = AppState.I;
            // Every step is timed until the UI is idle again (and, for pages that compute in the background, until
            // their results are shown) - this is what the user perceives as "responsiveness".
            var times = new List<string> { $"Tree: {tree.Count:N0} entries" };
            string warmed = await WarmUpForTest();
            if (warmed.Length > 0) times.Add(warmed);
            async Task Step(string name, Action action, Func<bool> ready = null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                action();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (ready != null)
                    while (!ready() && sw.ElapsedMilliseconds < 30000)
                    {
                        await Task.Delay(5);
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                sw.Stop();
                times.Add($"{name,-46} {sw.ElapsedMilliseconds,7:N0} ms");
            }
            Func<bool> ReadyOf(string key) => key == "files" ? () => GetView<LargestFilesView>("files").IsReady
                : key == "drives" ? () => ((DrivesView)GetView("drives")).IsReady
                : key == "types" ? () => ((FileTypesView)GetView("types")).IsReady
                : key == "clean" ? () => ((CleanupView)GetView("clean")).DevReady : (Func<bool>)null;
            foreach (var key in new[] { "home", "explore", "rename", "copy", "files", "types", "apps", "dupes", "delete", "clean", "changes", "drives", "settings", "about" })
            {
                await Step("open " + key + " (first time)", () => ShowView(key), ReadyOf(key));
                await Task.Delay(key == "clean" ? 4000 : 300);
                await Capture(Path.Combine(dir, key + ".png"));
                if (key == "clean")
                {
                    ((CleanupView)GetView("clean")).ScrollToDev();
                    await Task.Delay(300);
                    await Capture(Path.Combine(dir, "clean-dev.png"));
                }
                if (key == "settings")   // the first section is above; then each of the others
                {
                    var sections = GetView<SettingsView>("settings");
                    foreach (string section in sections.CategoryKeys.Skip(1))
                    {
                        sections.ShowCategory(section);
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        await Capture(Path.Combine(dir, "settings-" + section + ".png"));
                    }
                    sections.ShowCategory(sections.CategoryKeys.First());
                }
            }
            // Text level with its row on every page and on the window's own bars: in the middle of its button, level with
            // the icon, swatch or control beside it, on the baseline of the text beside it.  The checker is first shown
            // rows made wrong, each of which it must catch, and the same rows made right, which it must pass.
            {
                var (madeWrong, madeRight) = Cli.TextAlignCheck.SelfCheck(RootGrid);
                bool catches = madeWrong.Any(p => p.Contains("\"Windows\"") && p.Contains("icon")) && madeWrong.Any(p => p.Contains("\"Month\"")) &&
                               madeWrong.Any(p => p.Contains("\"System\"") && p.Contains("baseline")) &&
                               madeWrong.Any(p => p.Contains("\"565 GB\"") && p.Contains("two-line text"));
                var found = new Dictionary<string, List<string>>();   // what is wrong -> the pages it shows on
                var pages = new[] { "home", "explore", "search", "rename", "copy", "files", "types", "apps", "dupes", "delete", "clean", "recover", "changes", "drives", "settings", "about" };
                void Record(string where, string what)
                {
                    if (!found.TryGetValue(what, out var on)) found[what] = on = new List<string>();
                    on.Add(where);
                }
                void Check(string where)
                {
                    foreach (var problem in Cli.TextAlignCheck.Find(this, where))
                        Record(where, problem.Substring(problem.IndexOf(" > ", StringComparison.Ordinal) + 3));
                }
                foreach (var key in pages)
                {
                    ShowView(key);
                    var ready = ReadyOf(key);
                    for (int i = 0; i < 600 && ready != null && !ready(); i++) await Task.Delay(5);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    // Settings shows one section at a time: each is looked at
                    var sections = key == "settings" ? GetView<SettingsView>(key).CategoryKeys.ToArray() : new string[] { null };
                    foreach (string section in sections)
                    {
                        if (section != null)
                        {
                            GetView<SettingsView>(key).ShowCategory(section);
                            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        }
                        Check(section == null ? key : key + " (" + section + ")");
                    }
                    if (key == "settings")
                    {
                        var settings = GetView<SettingsView>(key);
                        foreach (string query in new[] { "Icicle presets", "theme", "e" })
                        {
                            string where = $"settings (search {query})";
                            settings.SearchField.Text = query;
                            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                            Check(where);
                            var matched = Descendants<RadioButton>(settings).Where(r => r.GroupName == "settings-section" && r.IsEnabled).ToArray();
                            if (matched.Length == 0) Record(where, "No section counts to check");
                            foreach (var item in matched)
                            {
                                var labels = Descendants<TextBlock>(item).Where(t => t.IsVisible && !string.IsNullOrWhiteSpace(t.Text)).ToArray();
                                if (labels.Length != 2 || !Cli.TextAlignCheck.ShareBaseline(labels[0], labels[1], settings))
                                    Record(where, "Section name and count do not share a baseline for " + System.Windows.Automation.AutomationProperties.GetName(item));
                            }
                        }
                        settings.SearchField.Clear();
                        settings.ShowCategory(sections[0]);
                    }
                }
                File.WriteAllLines(Path.Combine(dir, "align.txt"),
                    new[] { $"pages looked at: {pages.Length}, each Settings section and Settings search results; the checker catches rows made wrong: {catches} ({madeWrong.Count} found); passes them made right: {madeRight.Count == 0}" }
                    .Concat(madeRight.Select(p => "  made right, yet: " + p))
                    .Concat(found.Select(f => $"{(f.Value.Select(w => w.Split(' ')[0]).Distinct().Count() == pages.Length ? "every page" : string.Join(", ", f.Value))} > {f.Key}"))
                    .Concat(new[] { catches && madeRight.Count == 0 && found.Count == 0 ? "ALIGN PASSED" : "ALIGN FAILED" }));
            }
            foreach (var key in new[] { "explore", "files", "types", "apps" })
                await Step("open " + key + " (again)", () => ShowView(key), ReadyOf(key));
            int biggest = tree.ChildCount[tree.Root] > 0 ? tree.ChildList[tree.ChildStart[tree.Root]] : tree.Root;
            // "Largest files" of one folder, as opened from a folder in Explore
            if (tree.IsDir(biggest))
            {
                await Step("largest files inside one folder", () => ShowLargestFilesIn(biggest), ReadyOf("files"));
                await Task.Delay(200);
                await Capture(Path.Combine(dir, "files-folder.png"));
                await Step("largest files: back to the whole scan", () => ShowLargestFilesIn(tree.Root), ReadyOf("files"));
            }
            // explore interactions
            ShowView("explore");
            var ev = GetView<ExploreView>("explore");
            if (tree.IsDir(biggest))
            {
                await Step("click biggest folder (zoom in)", () => { s.Select(biggest); s.Navigate(biggest); });
                int file = -1;
                foreach (int d in tree.Descendants(biggest)) if (!tree.IsDir(d)) { file = d; break; }
                if (file >= 0) await Step("select a file", () => s.Select(file));
            }
            await Task.Delay(400);
            await Capture(Path.Combine(dir, "explore-zoomed.png"));
            // the mouse over a small segment (its name appears at the cursor), then over the centre (the way up)
            if (tree.IsDir(biggest) && tree.ChildCount[biggest] > 3)
            {
                int small = tree.ChildList[tree.ChildStart[biggest] + 3];
                ev.HoverForRender(small);
                await Capture(Path.Combine(dir, "explore-hover.png"));
                ev.HoverForRender(-2);
                await Capture(Path.Combine(dir, "explore-up.png"));
                Toast("Fast scan is on");
                await Task.Delay(400);
                await Capture(Path.Combine(dir, "toast.png"));
            }
            foreach (var kind in new[] { ChartKind.Treemap, ChartKind.Icicle, ChartKind.Bars }) ev.ChangeChartColoring(kind, ChartColoring.FileTypes);
            await Step("switch to treemap", () => ev.ShowChart(ChartKind.Treemap));
            await Capture(Path.Combine(dir, "explore-treemap.png"));
            await Step("switch to icicle", () => ev.ShowChart(ChartKind.Icicle));
            await Capture(Path.Combine(dir, "explore-icicle-types.png"));
            await Step("switch to bars", () => ev.ShowChart(ChartKind.Bars));
            await Capture(Path.Combine(dir, "explore-bars-types.png"));
            await Step("switch back to treemap", () => ev.ShowChart(ChartKind.Treemap));
            await Step("switch size: on disk -> logical", () => { s.SetMetric(SizeMetric.Logical); s.NotifyDataChanged(); });
            await Capture(Path.Combine(dir, "explore-logical.png"));
            await Step("switch size back", () => { s.SetMetric(SizeMetric.OnDisk); s.NotifyDataChanged(); });
            await Step("go back", () => s.GoBack());
            await Step("go up to the root", () => { s.GoUp(); s.Navigate(tree.Root); });
            foreach (var kind in new[] { ChartKind.Treemap, ChartKind.Icicle, ChartKind.Bars }) ev.ChangeChartColoring(kind, ChartColoring.Items);
            await Step("switch to icicle (root)", () => ev.ShowChart(ChartKind.Icicle));
            await Task.Delay(300);
            await Capture(Path.Combine(dir, "explore-icicle.png"));
            await Step("switch to bars (root)", () => ev.ShowChart(ChartKind.Bars));
            await Task.Delay(300);
            await Capture(Path.Combine(dir, "explore-bars.png"));
            await Step("switch to sunburst", () => ev.ShowChart(ChartKind.Sunburst));
            await Step("switch to Activity coloring", () => ev.ChangeChartColoring(ChartKind.Sunburst, ChartColoring.Activity));
            // F5: refresh from the change journal.  In a scratch folder a file is added first, so there is a change to find.
            {
                string probe = null;
                bool scratch = Safety.Holds(Path.GetTempPath(), tree.RootPath);
                if (scratch)
                {
                    probe = Path.Combine(tree.RootPath, "refresh-" + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write)) file.SetLength(123456);
                }
                int folderBefore = s.Folder;
                string folderPath = s.Tree.GetPath(folderBefore);
                bool handled = false;
                await Step("refresh (F5) after a change", () => { var _t = RefreshAsync().ContinueWith(r => handled = r.Result); }, () => !_refreshing && BusyOverlay.Visibility != Visibility.Visible);
                await Task.Delay(100);
                var now = s.Tree;
                string result = $"refresh: handled={handled}, {_lastRefresh}";
                if (probe != null)
                {
                    int pn = now.FindByPath(probe);
                    result += $"; probe file {(pn >= 0 ? "found, " + now.Size[pn] + " bytes" : "MISSING")}; same folder shown: {now.GetPath(s.Folder) == folderPath}; new scan object: {!ReferenceEquals(now, tree)}";
                    File.Delete(probe);
                    await Step("refresh (F5) after removing it again", () => { var _t = RefreshAsync(); }, () => !_refreshing && BusyOverlay.Visibility != Visibility.Visible);
                    result += $"; after delete: {_lastRefresh}, probe {(s.Tree.FindByPath(probe) < 0 ? "gone" : "STILL THERE")}";
                }
                times.Add(result);
                tree = s.Tree;
                await Capture(Path.Combine(dir, "refreshed.png"));
            }
            File.WriteAllLines(Path.Combine(dir, "timings.txt"), times);
            // Deleting for good from a list, several at once - two files, a folder and a file inside that folder - the
            // way Explore, Search and Largest files all do it.  Only in a scratch folder, and only files made here.
            if (Safety.Holds(Path.GetTempPath(), tree.RootPath))
            {
                async Task Settled()
                {
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    for (int i = 0; i < 600 && (_refreshing || BusyOverlay.Visibility == Visibility.Visible); i++) await Task.Delay(50);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                int filesBefore = s.Tree.Files[s.Tree.Root];
                long bytesBefore = s.Tree.Size[s.Tree.Root];
                string box = Path.Combine(tree.RootPath, "delete-probe-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(box, "inner"));
                File.WriteAllBytes(Path.Combine(box, "one.delete-probe"), new byte[1000]);
                File.WriteAllBytes(Path.Combine(box, "two.delete-probe"), new byte[2000]);
                File.WriteAllBytes(Path.Combine(box, @"inner\three.delete-probe"), new byte[3000]);
                File.WriteAllBytes(Path.Combine(box, "stays.txt"), new byte[40]);
                var added = RefreshAsync();
                await Settled();
                await added;
                var dt = s.Tree;
                var nodes = new[] { "one.delete-probe", @"inner\three.delete-probe", "inner", "two.delete-probe" }.Select(n => dt.FindByPath(Path.Combine(box, n))).ToList();
                bool known = nodes.All(n => n >= 0) && dt.Files[dt.Root] == filesBefore + 4;
                // the Search page with them found and picked: its bar offers "Delete 3..."
                ShowView("search");
                var sv = GetView<SearchView>("search");
                sv.PrepareForRender(".delete-probe");
                sv.List.SelectAll();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                string offered = sv.DeleteBtn.IsVisible ? sv.DeleteBtn.Content as string : "(no button)";
                await Task.Delay(400);   // the page has faded in
                await Capture(Path.Combine(dir, "search-delete.png"));
                bool deleted = false, totals = false, sameAfterScan = false, staleSelectionKept = false;
                if (known)
                {
                    // A menu from another scan can carry the very same numeric row as a live file.
                    var earlier = await Task.Run(() => ScanEngine.Scan(new ScanOptions { Path = box, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None));
                    Actions.DeletePermanently(this, earlier, nodes, ask: false);
                    await Settled();
                    staleSelectionKept = File.Exists(Path.Combine(box, "one.delete-probe")) && File.Exists(Path.Combine(box, @"inner\three.delete-probe"));
                    Actions.DeletePermanently(this, dt, nodes, ask: false);   // the question is the only part left out
                    await Settled();
                    deleted = !File.Exists(Path.Combine(box, "one.delete-probe")) && !File.Exists(Path.Combine(box, "two.delete-probe")) &&
                              !Directory.Exists(Path.Combine(box, "inner")) && File.Exists(Path.Combine(box, "stays.txt"));
                    totals = ReferenceEquals(dt, s.Tree) && dt.Files[dt.Root] == filesBefore + 1 && dt.Size[dt.Root] == bytesBefore + 40 && nodes.All(n => !dt.IsAlive(n));
                    // and a scan of what is on the disk now agrees with the scan they were taken off
                    var again = await Task.Run(() => ScanEngine.Scan(new ScanOptions { Path = scan }, new ScanProgress(), CancellationToken.None));
                    sameAfterScan = again.Files[again.Root] == dt.Files[dt.Root] && again.Size[again.Root] == dt.Size[dt.Root];
                }
                await Capture(Path.Combine(dir, "search-deleted.png"));
                try { File.Delete(Path.Combine(box, "stays.txt")); Directory.Delete(box); } catch { }
                var gone = RefreshAsync();
                await Settled();
                await gone;
                File.WriteAllText(Path.Combine(dir, "delete.txt"),
                    $"the files made for this were in the scan: {known}; Search offered: {offered}; deleted from the disk, what was not picked left: {deleted}; " +
                    $"a selection from another scan left the files intact: {staleSelectionKept}; taken off the scan with its totals right: {totals}; a new scan agrees: {sameAfterScan}; toast: {ToastText.Text}" + Environment.NewLine +
                    (known && offered == "Delete 3..." && deleted && totals && sameAfterScan && staleSelectionKept ? "DELETE PASSED" : "DELETE FAILED"));
            }
            // duplicates on the scanned root (only for small test trees - it reads file contents)
            if (tree.Files[tree.Root] < 50000)
            {
                ShowView("dupes");
                var dv = GetView<DuplicatesView>("dupes");
                dv.SetFolder(tree.Root);
                await dv.RunSearchForTest();
                await Capture(Path.Combine(dir, "dupes-results.png"));
            }
            // progress overlay used by long operations
            ShowView("explore");
            var busy = ShowBusy(_current, "Deleting eXoDOS...", () => { });
            busy.Update(null, 0.42, "37,456 of 89,182 files (10.7 GB) at 21,850 files/s, about 2.4 s left");
            await Task.Delay(400);
            await Capture(Path.Combine(dir, "busy-progress.png"));
            busy.Dispose();
            // the mouse over the largest thing in each chart: it is brightened, and its name stays readable
            {
                ShowView("explore");
                var hv = GetView<ExploreView>("explore");
                var ht = AppState.I.Tree;
                int hf = AppState.I.Folder >= 0 ? AppState.I.Folder : ht.Root;
                int largest = ht.ChildCount[hf] > 0 ? ht.ChildList[ht.ChildStart[hf]] : -1;
                var chartTimes = new List<string> { $"each chart of {ht.GetPath(hf)} ({ht.Files[hf]:N0} files below it), from the click until it is drawn:" };
                foreach (ChartKind kind in Enum.GetValues(typeof(ChartKind)))
                {
                    var drawn = System.Diagnostics.Stopwatch.StartNew();
                    hv.ShowChart(kind);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    chartTimes.Add($"{Charts.Of(kind).Name,-12} {drawn.ElapsedMilliseconds,6:N0} ms");
                    await Task.Delay(600);
                    bool shown = largest >= 0 && hv.HoverForRender(largest);
                    await Task.Delay(150);
                    await Capture(Path.Combine(dir, "hover-" + kind.ToString().ToLowerInvariant() + (shown ? "" : "-none") + ".png"));
                }
                File.WriteAllLines(Path.Combine(dir, "chart-timings.txt"), chartTimes);
                hv.ShowChart(ChartKind.Sunburst);
            }

            // The chart on the whole window, then on the whole screen, and back the way Esc goes; the wheel in it;
            // every chart reached with the C key; and another page opened meanwhile, which gives the window back.
            // (The window is drawn off-screen here and is not moved: what is checked is what shows and what hides.)
            {
                bool Shown(FrameworkElement e) => e.Visibility == Visibility.Visible;
                async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                ShowView("explore");
                var cv = GetView<ExploreView>("explore");
                var ct = AppState.I.Tree;
                AppState.I.Navigate(ct.Root);
                cv.ShowChart(ChartKind.Bubbles);
                cv.ChartsOnlyMenuForTest().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Idle();
                bool window = !Shown(NavRail) && !Shown(StatusBar) && Shown(TitleBar) && !Shown(cv.ListCard) && Shown(cv.FullInfo) && Shown(cv.LeaveFullBtn) && cv.FullInfo.Text.Length > 0;
                await Task.Delay(400);
                await Capture(Path.Combine(dir, "chart-window.png"));
                cv.ToggleFullScreen();   // F11
                await Idle();
                bool screen = !Shown(TitleBar) && !Shown(NavRail) && cv.FullToggle.IsChecked == true && cv.ChartsOnlyForTest;
                // the note on how to leave is up, and once it has slid in it lies on nothing that is read meanwhile:
                // not on the legend, not on the line under the chart, not on the page's buttons
                await Task.Delay(320);
                Rect Place(FrameworkElement e) => e.TransformToAncestor(this).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
                var note = Shown(ToastHost) ? Place(ToastHost) : Rect.Empty;
                bool noteClear = !note.IsEmpty && note.Height > 20 && ToastText.Text.Contains("F11") && Shown(cv.Legend) && cv.Legend.ActualHeight > 0 &&
                                 !note.IntersectsWith(Place(cv.Legend)) && !note.IntersectsWith(Place(cv.FullInfo)) && !note.IntersectsWith(Place(cv.Toolbar));
                // browsing in it: into the largest folder, and the wheel turned back goes up again
                int into = ct.ChildCount[ct.Root] > 0 ? ct.ChildList[ct.ChildStart[ct.Root]] : -1;
                bool browsed = false;
                if (into >= 0 && ct.IsDir(into))
                {
                    AppState.I.Select(into);
                    AppState.I.Navigate(into);
                    await Idle();
                    bool inside = AppState.I.Folder == into && cv.FullInfo.Text.StartsWith(ct.GetName(into), StringComparison.Ordinal);
                    await Task.Delay(300);
                    await Capture(Path.Combine(dir, "chart-screen.png"));
                    cv.ChartCard.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                    await Idle();
                    browsed = inside && AppState.I.Folder == ct.Root;
                }
                // the three charts of columns count every file below the folder once, whatever they sort it by
                long allBytes = 0, allFiles = 0;
                foreach (int d in ct.Descendants(ct.Root))
                    if (!ct.IsDir(d) && ct.MetricOf(d) > 0) { allBytes += ct.MetricOf(d); allFiles++; }
                bool counted = AppState.I.Folder == ct.Root;
                string countedHow = $"{allFiles:N0} files, {Format.Bytes(allBytes)}";
                foreach (var (kind, chart) in new[] { (ChartKind.Timeline, cv.Timeline), (ChartKind.Sizes, cv.Sizes), (ChartKind.Kinds, cv.Kinds) })
                {
                    cv.ShowChart(kind);
                    await Idle();
                    var got = chart.CountedForTest();
                    if (got.Bytes == allBytes && got.Files == allFiles) continue;
                    counted = false;
                    countedHow += $"; {kind}: {got.Files:N0} files, {Format.Bytes(got.Bytes)}";
                }
                cv.ShowChart(ChartKind.Bubbles);
                // C: every chart in turn, and round to the first
                var seen = new List<ChartKind>();
                for (int i = 0; i < Charts.All.Length; i++)
                {
                    cv.NextChart(1);
                    await Idle();
                    seen.Add(Settings.Current.Chart);
                }
                bool cycled = seen.Distinct().Count() == Charts.All.Length && seen.Last() == ChartKind.Bubbles;
                bool toWindow = cv.LeaveEnlarged() && Shown(TitleBar) && !Shown(NavRail) && cv.FullToggle.IsChecked != true;   // Esc: the screen, then...
                bool toPage = cv.LeaveEnlarged() && Shown(NavRail) && Shown(StatusBar) && Shown(cv.ListCard) && !Shown(cv.FullInfo) && !cv.LeaveEnlarged();   // ...the window; then nothing is left to leave
                cv.ToggleFullScreen();   // F11 from the page, and another page opens
                await Idle();
                ShowView("search");
                await Idle();
                bool gaveBack = Shown(NavRail) && Shown(TitleBar) && Shown(StatusBar) && _current == "search";
                ShowView("explore");
                await Idle();
                bool asBefore = Shown(cv.ListCard) && !cv.ChartsOnlyForTest && cv.FullToggle.IsChecked != true && ToastHost.VerticalAlignment == VerticalAlignment.Bottom;
                cv.ShowChart(ChartKind.Sunburst);
                File.WriteAllText(Path.Combine(dir, "chart-room.txt"),
                    $"on the whole window, the list of tools, the status line and the folder list step aside: {window}; on the whole screen the title bar too: {screen}, " +
                    $"and the note on how to leave lies clear of the legend, the line under the chart and the page's buttons: {noteClear} ({(note.IsEmpty ? "not shown" : $"{note.X:0},{note.Y:0} {note.Width:0}x{note.Height:0}")}); " +
                    $"a folder opened in it and the wheel back up: {browsed}; the timeline, the file sizes and the kinds each add up to the folder ({countedHow}): {counted}; " +
                    $"C shows every chart in turn ({seen.Distinct().Count()} of {Charts.All.Length}): {cycled}; " +
                    $"Esc goes to the window: {toWindow}, then to the page: {toPage}; another page gives the window back: {gaveBack}, and Explore is as before: {asBefore}" + Environment.NewLine +
                    (window && screen && noteClear && browsed && counted && cycled && toWindow && toPage && gaveBack && asBefore ? "CHART ROOM PASSED" : "CHART ROOM FAILED"));
            }

            await CheckSidebar(Path.Combine(dir, "sidebar"));

            // the wheel and a click on every chart, as the window's own mouse messages, and the menu of charts
            File.WriteAllText(Path.Combine(dir, "chart-input.txt"), await ChartInputCheck(GetView<ExploreView>("explore")));

            // column headers sort: a click as a mouse would make it, on Explore, Largest files and Apps & games
            {
                ShowView("explore");
                var exv = GetView<ExploreView>("explore");
                await Task.Delay(300);
                ClickHeader(exv.TreeList, exv.NameColumn);
                await Task.Delay(400);
                await Capture(Path.Combine(dir, "sorted-explore-name.png"));
                ClickHeader(exv.TreeList, exv.SizeColumn);   // back to largest first
                ShowView("files");
                var lf = GetView<LargestFilesView>("files");
                await Task.Delay(800);
                ClickHeader(lf.List, lf.AgeColumn);
                await Task.Delay(400);
                await Capture(Path.Combine(dir, "sorted-files-age.png"));
                ShowView("apps");
                var av = GetView<AppsView>("apps");
                await Task.Delay(800);
                ClickHeader(av.List, av.AppColumn);
                ClickHeader(av.List, av.AppColumn);   // twice: Z to A
                await Task.Delay(400);
                await Capture(Path.Combine(dir, "sorted-apps-name-desc.png"));
            }

            // switching the theme while the app runs, from half way down Settings - as the user does it: every page
            // takes the other colours where it is (none is built again), Settings stays where it was scrolled to, and
            // Explore still shows the same folder.  Pictures of the pages afterwards show anything left in the old colours.
            int folder = AppState.I.Folder;
            ShowView("explore");
            var oldExplore = GetView<ExploreView>("explore");
            ShowView("settings");
            var themePage = GetView<SettingsView>("settings");
            themePage.ShowCategory("appearance");   // where "Light or dark" is
            await Task.Delay(300);
            // The shorter Classic settings can fit in full. Exercise a real scroll in that layout too.
            double heightBeforeSwitch = Height;
            var scroll = themePage.Scroller;
            if (scroll.ScrollableHeight == 0)
            {
                Height = MinHeight;
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            scroll?.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            double before = scroll?.VerticalOffset ?? -1;
            var bg = ((SolidColorBrush)Application.Current.Resources["Bg"]).Color;
            // every colour of the theme as pages built in code hold it (Theme.Live)
            var themeKeys = Application.Current.Resources.Keys.OfType<string>().Where(k => Application.Current.Resources[k] is SolidColorBrush).OrderBy(k => k).ToList();
            foreach (var k in themeKeys) Theme.Live(k);
            // picked in Settings' own "Light or dark", which also shows the other side's themes to choose from
            var otherSide = Descendants<RadioButton>(GetView("settings")).FirstOrDefault(b => b.Content as string == (Theme.IsLight ? "Dark" : "Light"));
            if (otherSide != null) otherSide.IsChecked = true;
            await Task.Delay(400);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            double after = scroll?.VerticalOffset ?? -2;
            await Capture(Path.Combine(dir, "theme-switched-settings.png"));
            Height = heightBeforeSwitch;
            foreach (var key in new[] { "home", "explore", "changes", "clean" })
            {
                ShowView(key);
                await Task.Delay(500);
                await Capture(Path.Combine(dir, "theme-switched-" + key + ".png"));
            }
            bool samePage = ReferenceEquals(oldExplore, GetView<ExploreView>("explore"));
            var stale = themeKeys.Where(k => !(Theme.Live(k) is SolidColorBrush live) || live.IsFrozen ||
                                             live.Color != ((SolidColorBrush)Application.Current.Resources[k]).Color).ToList();
            bool recoloured = ((SolidColorBrush)Application.Current.Resources["Bg"]).Color != bg;
            File.WriteAllText(Path.Combine(dir, "theme-switch.txt"),
                $"now light: {Theme.IsLight}; colors changed: {recoloured}; same Explore page (not built again): {samePage}; " +
                $"Settings scroll kept: {Math.Abs(after - before) < 1} ({before:N0} -> {after:N0}); same folder: {AppState.I.Folder == folder}; view: {_current}" +
                Environment.NewLine + "colors a page built in code would keep from the old theme: " + (stale.Count == 0 ? "none" : string.Join(", ", stale)) +
                Environment.NewLine + (stale.Count == 0 && recoloured && samePage && Math.Abs(after - before) < 1 && before > 0 && AppState.I.Folder == folder ? "THEME SWITCH PASSED" : "THEME SWITCH FAILED"));

            // Every look, one after the other, the way picking it in Settings puts it on: the colours are that look's,
            // no page is built again, and none built in code keeps a colour of the look before.  A picture of Explore
            // and of Overview in each shows what it is like.
            {
                var wrong = new List<string>();
                string darkWas = Theme.DarkName, lightWas = Theme.LightName;
                bool wasLight = Theme.IsLight;
                int shown = 0;
                foreach (bool light in new[] { false, true })
                    foreach (var look in Theme.Looks(light))
                    {
                        if (light) Theme.LightName = look.Name; else Theme.DarkName = look.Name;
                        Theme.Apply(light ? ThemeMode.Light : ThemeMode.Dark);
                        Recolor();
                        string name = "look-" + look.Name.Replace(' ', '-').ToLowerInvariant();
                        foreach (string page in new[] { "explore", "home" })
                        {
                            ShowView(page);
                            await Task.Delay(350);
                            await Capture(Path.Combine(dir, name + "-" + page + ".png"));
                        }
                        var left = themeKeys.Where(k => !(Theme.Live(k) is SolidColorBrush live) || live.Color != ((SolidColorBrush)Application.Current.Resources[k]).Color).ToList();
                        if (((SolidColorBrush)Application.Current.Resources["Bg"]).Color != Visuals.FromArgb(look.Bg) || Theme.IsLight != light || left.Count > 0 ||
                            !ReferenceEquals(oldExplore, GetView<ExploreView>("explore")))
                            wrong.Add(look.Name + (left.Count > 0 ? " (" + string.Join(", ", left) + ")" : ""));
                        shown++;
                    }
                Theme.DarkName = darkWas;
                Theme.LightName = lightWas;
                Theme.Apply(wasLight ? ThemeMode.Light : ThemeMode.Dark);
                Recolor();
                File.WriteAllText(Path.Combine(dir, "looks.txt"),
                    $"looks put on one after the other: {shown}; not as they should be: " + (wrong.Count == 0 ? "none" : string.Join("; ", wrong)) + Environment.NewLine +
                    (shown == Theme.Looks(false).Count + Theme.Looks(true).Count && shown >= 6 && wrong.Count == 0 ? "LOOKS PASSED" : "LOOKS FAILED"));
            }

            // The simple view, through its own switch ("More tools" / "Fewer tools" under the list of tools): the
            // list shortens and comes back, Explore and Overview leave out and get back what the simple view does
            // without, a tool opened another way joins the list - and the page and its folder stay as they were.
            {
                ShowView("explore");
                var explore = GetView<ExploreView>("explore");
                var home = GetView<HomeView>("home");
                int shownFolder = AppState.I.Folder;
                int Listed() => _navMap.Values.Count(b => b.Visibility == Visibility.Visible);
                // A real cleanup measurement can still be running when this check reaches the short list.
                var basic = new HashSet<string> { "home", "explore", "search", "rename", "settings", "about" };
                bool ShortListMatches(string opened = null) => _navMap.All(entry =>
                    (entry.Value.Visibility == Visibility.Visible) == (basic.Contains(entry.Key) ||
                    entry.Key == opened || Loading.GetPending(entry.Value) > 0));
                async Task ClickMore()   // marked, as a click, a key or a screen reader marks it
                {
                    NavMore.IsChecked = true;
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                int all = Listed();
                await ClickMore();
                int few = Listed();
                bool shortList = ShortListMatches();
                bool bare = Settings.Current.Simple && explore.Switches.Visibility != Visibility.Visible && explore.ExportBtn.Visibility != Visibility.Visible &&
                            home.TilesSection.Visibility != Visibility.Visible && (string)NavMore.Content == "More tools";
                await Capture(Path.Combine(dir, "simple-explore.png"));
                ShowView("home");
                await Task.Delay(300);
                await Capture(Path.Combine(dir, "simple-home.png"));
                ShowView("dupes");   // as "Find duplicates in this folder" opens it
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                bool joined = ShortListMatches("dupes") && NavDupes.Visibility == Visibility.Visible && NavDupes.IsChecked == true;
                ShowView("explore");
                await ClickMore();
                bool back = !Settings.Current.Simple && Listed() == all && explore.Switches.Visibility == Visibility.Visible && home.TilesSection.Visibility == Visibility.Visible &&
                            (string)NavMore.Content == "Fewer tools" && ReferenceEquals(explore, GetView<ExploreView>("explore")) && AppState.I.Folder == shownFolder && _current == "explore";
                File.WriteAllText(Path.Combine(dir, "simple-view.txt"),
                    $"tools in the list: {all}; in the simple view: {few}; what the simple view leaves out is left out: {bare}; Duplicates, opened another way, joined the list: {joined}; " +
                    $"everything back, same Explore page and folder: {back}" + Environment.NewLine +
                    (all == 16 && NavDelete.Visibility == Visibility.Visible && shortList && bare && joined && back ? "SIMPLE VIEW PASSED" : "SIMPLE VIEW FAILED"));
            }

            await CheckExploreOptions(dir);   // Explore's filters, its bars by level and the treemap's light
            await CheckMemoryCard(dir);       // the memory figure in the title bar and the card that opens on pointing at it

            // Settings: its sections in the list beside the page, one on show at a time, and the search over all of them.
            // A search finds a setting by its name, its sentence, a choice of its, the heading of its card, the name of
            // its section or another word people use for it - every word, capitals or not, and under a fold without the
            // fold being opened - and leaves out every other row and every card and section without one, with one line
            // between two rows that stay; the list says how many each section has.  When nothing has the words as
            // typed, what a letter or two off would find is shown, and the page says so.  The words are marked where
            // they were found.  The search holds when the page is built again, and an empty box shows the section that
            // was on show.  Then every setting added with the sections, each doing what it says, and Restore defaults.
            {
                ShowView("settings");
                var settings = (SettingsView)GetView("settings");
                var box = settings.SearchField;
                var page = settings.Scroller;   // the cards, without the list of sections beside them
                // every text that shows; the rows (their names are the texts set to this size); the lines between rows
                HashSet<string> Says() => new HashSet<string>(Descendants<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
                int Rows() => Descendants<TextBlock>(page).Count(t => t.IsVisible && t.ReadLocalValue(TextBlock.FontSizeProperty) is double size && size == 13.5);
                int Lines() => Descendants<Border>(page).Count(b => b.IsVisible && b.Height == 1);
                int Cards() => Descendants<Border>(page).Count(b => b.IsVisible && ReferenceEquals(b.Style, V.StyleOf("Card")));
                async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                async Task<HashSet<string>> Typed(string text)
                {
                    box.Text = text;
                    await Idle();
                    return Says();
                }
                async Task<HashSet<string>> Open(string key)
                {
                    settings.ShowCategory(key);
                    await Idle();
                    return Says();
                }
                RadioButton Nav(string key) => Descendants<RadioButton>(settings).Single(r =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(r) == "settings-section-" + key);
                // how many settings the list beside the page says a section has while the page is searched
                int Found(string key)
                {
                    string status = System.Windows.Automation.AutomationProperties.GetItemStatus(Nav(key));
                    return string.IsNullOrEmpty(status) ? -1 : int.Parse(status.Split(' ')[0]);
                }
                RadioButton Mode(string name) => Descendants<RadioButton>(page).Single(b => b.IsVisible && b.Content as string == name);
                Controls.ToggleSwitch Toggle(string name) => Descendants<Controls.ToggleSwitch>(page).Single(c =>
                    (System.Windows.Automation.AutomationProperties.GetLabeledBy(c) as TextBlock)?.Text == name);
                Button Named(string name) => Descendants<Button>(page).Single(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == name);
                const string reset = "Restore defaults";
                string[] keys = settings.CategoryKeys.ToArray();

                // every section in turn, picked in the list: its own cards and no other's, and the list says which is on show
                await Typed("");
                var seen = new Dictionary<string, HashSet<string>>();
                var tour = new List<string>();
                int allCards = 0;
                bool sectionsOk = keys.Length == 9;
                foreach (var key in keys)
                {
                    Nav(key).IsChecked = true;
                    await Idle();
                    seen[key] = Says();
                    int rows = Rows(), cards = Cards();
                    allCards += cards;
                    tour.Add($"{key} {rows} rows on {cards} cards");
                    sectionsOk &= rows > 0 && cards > 0 && keys.All(k => Nav(k).IsChecked == (k == key) && Nav(k).IsEnabled && Found(k) == -1);
                }
                bool Has(string key, params string[] texts) => texts.All(seen[key].Contains);
                bool Lacks(string key, params string[] texts) => !texts.Any(seen[key].Contains);
                sectionsOk &= allCards == 23 &&
                    Has("ignore", "Ignore list", "Files and folders", "Ignored paths", "Add path", "Remove selected") &&
                    Has("general", "General", "Language", "Display language", "Startup and File Explorer", "Background work", "Reset", "Save and reopen scans", "Task scheduling", reset) &&
                    Lacks("general", "Light or dark", "Chart", "Units", "Chart to customize") &&
                    Has("appearance", "Appearance", "Theme", "Size and layout", "Motion and status", "Light or dark", "Classic layout", "Interface size", "Zoom", "Sidebar width",
                        "Divider size", "Animations", "Task animation", "Memory use", "Icon theme", "Sidebar icon colors") && Lacks("appearance", "Save and reopen scans", "Units") &&
                    Has("explore", "Folder list", "Filters", "Hide empty folders", "Hidden folders", "Compare bars with", "Bold large folders", "Example folders",
                        "Drive details", "Show free space", "Show unaccounted space", "Show hard links") && Lacks("explore", "Chart") &&
                    Has("charts", "Explore charts", "Customize a chart", "Chart shortcuts", "Chart to customize") &&
                    Lacks("charts", "Chart", "Chart position", "Chart labels", "Chart colors", "Hidden folders") &&
                    Has("scanning", "Scan method and performance", "How drives are scanned", "Scan priority", "Refreshing results", "Advanced scan options") && Lacks("scanning", "Frequency") &&
                    Has("schedule", "Frequency", "System tray and alerts", "Tray settings") && Lacks("schedule", "How drives are scanned") &&
                    Has("sizes", "File sizes", "Sizes", "Units", "Size unit", "Decimal places", "File dates", "Last change", "Example file", "Entries per page") &&
                    Has("data", "Scan history", "Stored on this PC", "Record every scan", "Remember recent searches", "Recent searches", "Undo history", "Rename and move history");

                var whole = await Open("general");
                int wholeRows = Rows(), wholeCards = Cards();
                var language = Descendants<Controls.Picker>(page).Single(p => p.IsVisible &&
                    p.Choices.Any(c => Equals(c.Content, "Use Windows display language")));
                sectionsOk &= language.Choices.Count == Words.Languages.Length + 1 &&
                    Words.Languages.All(l => language.Choices.Any(c => Equals(c.Content, l.Label)));
                language.Choices.Single(c => Equals(c.Content, "Español")).IsChecked = true;
                sectionsOk &= Settings.Current.DisplayLanguage == "es";
                language.Choices.Single(c => Equals(c.Content, "Use Windows display language")).IsChecked = true;
                sectionsOk &= Settings.Current.DisplayLanguage == "";
                box.Focus();
                var choice = await Typed("treemap");
                int treemapRows = Rows();
                bool byChoice = choice.Contains("Charts") && choice.Contains("Customize a chart") &&
                                choice.Contains("Chart to customize") && !choice.Contains("Interface size") && !choice.Contains("Scanning") &&
                                choice.Contains("Treemap color mode") && choice.Contains("Treemap theme") && choice.Contains("Treemap colors") && choice.Contains("Shared color presets") && choice.Contains("Treemap gradient") &&
                                choice.Contains("Treemap gradient strength") && choice.Contains("Treemap free space") && choice.Contains("Treemap unaccounted space") &&
                                choice.Contains("Treemap legend") && choice.Contains("Treemap preview") &&
                                choice.Contains("Treemap light direction") && choice.Contains("Treemap brightness") && choice.Contains("Treemap tile height") &&
                                choice.Contains("Treemap inner tile height") && choice.Contains("Treemap grid") && choice.Contains("Treemap selection outline") &&
                                choice.Contains("Treemap lighting defaults") && choice.Contains("Classic treemap") && choice.Contains("Explore charts") &&
                                !choice.Contains(reset) && treemapRows == 19 && Cards() == 2 && Lines() == treemapRows - 2 &&
                                Found("charts") == treemapRows && keys.All(k => Nav(k).IsEnabled == (k == "charts") && Nav(k).IsChecked != true);
                // the cards were built again for the search: the box is the one typed in, and typing goes on in it
                bool sameBox = ReferenceEquals(Descendants<Controls.SearchBox>(settings).First(), box) && ReferenceEquals(System.Windows.Input.FocusManager.GetFocusedElement(this), box);
                var presetResult = await Typed("Icicle presets");
                bool sharedPresetSearch = presetResult.Contains("Shared color presets") &&
                    presetResult.Any(t => t.Contains("any chart in any color mode") && t.Contains("Icicle")) &&
                    presetResult.Contains("1 setting matches your search.") && presetResult.Contains("1 setting") && Found("charts") == 1;
                var folded = await Typed("scan priority");
                bool underFold = folded.Contains("Scan priority") && !folded.Contains("How drives are scanned") && !folded.Contains("Advanced scan options") &&
                                 Rows() == 1 && Cards() == 1 && Lines() == 0 && Found("scanning") == 1;
                folded = await Typed("hide files by age");
                underFold &= folded.Contains("Hide files by age") && !folded.Contains("More filters") && Rows() == 1 && Found("explore") == 1;
                var heading = await Typed("background work");   // the heading of a card: all of its rows
                bool byHeading = heading.Contains("Task scheduling") && heading.Contains("Keep running in the system tray") && !heading.Contains("Save and reopen scans") &&
                                 Cards() == 1 && Rows() >= 2 && Lines() == Rows() - 1;
                var section = await Typed("appearance");   // the name of a section: all of its rows, on its three cards
                bool bySection = section.Contains("Light or dark") && section.Contains("Simple view") && section.Contains("Zoom") && section.Contains("Sidebar width") &&
                                 section.Contains("Animations") && section.Contains("Memory use") && !section.Contains("Chart") && !section.Contains("Save and reopen scans") &&
                                 Cards() == 3 && Lines() == Rows() - 3 && Found("appearance") == Rows();
                var two = await Typed("FOLDERS  Read");   // two words, both needed, capitals or not
                bool twoWords = two.Contains("Folders read at once") && !two.Contains("Hidden folders") && !two.Contains("Start as administrator");
                var iconsFound = await Typed("icon pack");
                bySection &= iconsFound.Contains("Icon theme") && iconsFound.Contains("Outline") && iconsFound.Contains("Pixel") && Rows() == 1;
                var other = await Typed("night mode");   // a word people use that the page does not
                bool synonyms = other.Contains("Light or dark") && Rows() == 1;
                other = await Typed("colour");   // the British spelling
                synonyms &= Charts.All.Any(c => other.Contains(c.Name + " colors"));
                var typo = await Typed("Animatoins");   // two letters the wrong way round
                bool nearly = typo.Contains("Animations") && typo.Any(t => t.StartsWith("Nothing matches “Animatoins” exactly.", StringComparison.Ordinal)) &&
                              Found("appearance") == Rows();
                typo = await Typed("shedule");   // a letter left out
                nearly &= typo.Contains("Frequency") && typo.Contains("Scheduled scans");
                var button = await Typed("restore default");   // the row with the button
                bool byButton = button.Contains("Restore default settings") && button.Contains(reset) && !button.Contains("No settings match “restore default”");
                const string emoji = "\U0001F680";
                var emojiResults = await Typed(emoji);
                bool emojiSearch = emojiResults.Contains($"No settings match “{emoji}”") && Rows() == 0;
                var nothing = await Typed("zzzz");
                bool noneFound = nothing.Contains("No settings match “zzzz”") && nothing.Contains("Check the spelling, or try one of these:") &&
                                 !nothing.Contains(reset) && Rows() == 0 && Cards() == 0 && keys.All(k => !Nav(k).IsEnabled);
                Descendants<Button>(page).Single(b => b.IsVisible && b.Content as string == "Zoom").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));   // a word to try
                await Idle();
                noneFound &= box.Text == "Zoom" && Says().Contains("Zoom") && !Says().Contains("No settings match “Zoom”") && Nav("appearance").IsEnabled;
                var theme = await Typed("theme");
                await Task.Delay(300);   // the page has faded in
                await Capture(Path.Combine(dir, "settings-search.png"));
                int themes = Rows();
                // the words found are marked, and the text is still what it was
                TextBlock AboutOf(string title)
                {
                    var name = Descendants<TextBlock>(page).Single(t => t.IsVisible && t.Text == title && t.ReadLocalValue(TextBlock.FontSizeProperty) is double size && size == 13.5);
                    return (TextBlock)((Panel)name.Parent).Children[1];
                }
                string[] MarkedIn(TextBlock t) => t.Inlines.OfType<System.Windows.Documents.Run>().Where(r => r.Background != null).Select(r => r.Text).ToArray();
                const string followWindows = "Follow Windows to use the same theme as your other apps.";
                var lightAbout = AboutOf("Light or dark");
                bool marked = MarkedIn(lightAbout).SequenceEqual(new[] { "theme" }) && lightAbout.Text == followWindows && MarkedIn(Descendants<TextBlock>(page).First(t => t.Text == "Light or dark")).Length == 0;
                settings.Refresh();   // as a setting changed on another page builds this one again
                await Idle();
                bool held = box.Text == "theme" && theme.Contains("Light or dark") && theme.Contains(Charts.Of(Settings.Current.Chart).Name + " theme") &&
                    theme.Contains("Appearance") && theme.Contains("Charts") && Rows() == themes && Cards() == 2 && Lines() == themes - 2;
                ShowView("home");   // another page and back: the search is still in the box, as on the other pages
                ShowView("settings");
                await Idle();
                held &= box.Text == "theme" && ReferenceEquals(Descendants<Controls.SearchBox>(GetView("settings")).First(), box) &&
                    theme.SetEquals(Says()) && Rows() == themes && Cards() == 2 && Lines() == themes - 2;
                bool listed = Found("appearance") >= 1 && Found("charts") >= 1 && Found("general") == 0 && !Nav("general").IsEnabled &&
                    Found("appearance") + Found("charts") == themes;
                Nav("charts").IsChecked = true;   // that section's part of the results comes up; the search stays
                await Idle();
                listed &= box.Text == "theme" && Rows() == themes;
                lightAbout = AboutOf("Light or dark");
                await Typed("follow WINDOWS");   // other words: the same text marked again, the earlier mark gone
                bool unmarked = ReferenceEquals(AboutOf("Light or dark"), lightAbout) && MarkedIn(lightAbout).SequenceEqual(new[] { "Follow", "Windows" }) &&
                    lightAbout.Text == followWindows;
                await Typed("night mode");   // found by other words for it: nothing to mark there, and the marks before are gone
                unmarked &= ReferenceEquals(AboutOf("Light or dark"), lightAbout) && MarkedIn(lightAbout).Length == 0 && lightAbout.Text == followWindows;
                // a first letter that finds most settings: the sections that fill the window come with it, the others once
                // that is on screen; the box emptied before then, none of them comes onto the section on show
                await Typed("");
                box.Text = "e";
                UpdateLayout();
                int firstScreen = Rows();
                await Idle();
                int allFound = Rows();
                bool inTurn = firstScreen >= 12 && firstScreen < allFound && keys.Sum(k => Found(k)) == allFound;
                box.Text = "";
                box.Text = "e";
                box.Text = "";
                await Idle();
                inTurn &= Rows() == wholeRows && Cards() == wholeCards;
                box.Text = "e";
                box.Text = "record every scan";
                UpdateLayout();
                bool interrupted = Says().Contains("Record every scan") && Found("data") > 0;
                await Typed("th");
                page.ScrollToBottom();
                await Idle();
                bool scrolled = page.VerticalOffset > 0;
                var visibleMarks = new List<string>();
                foreach (var title in Descendants<TextBlock>(page).Where(t => t.IsVisible &&
                             t.ReadLocalValue(TextBlock.FontSizeProperty) is double size && size == 13.5))
                {
                    double y = title.TranslatePoint(new Point(), page).Y;
                    if (y < 0 || y + title.ActualHeight > page.ViewportHeight) continue;
                    foreach (var label in ((Panel)title.Parent).Children.OfType<TextBlock>())
                    {
                        var expected = SettingsSearch.Marks(label.Text, new[] { "th" }, false)
                            .Select(m => label.Text.Substring(m.Start, m.Length)).ToArray();
                        scrolled &= MarkedIn(label).SequenceEqual(expected);
                        visibleMarks.AddRange(expected);
                    }
                }
                scrolled &= visibleMarks.Count > 0;
                page.ScrollToTop();
                var again = await Typed("");
                bool back = again.SetEquals(whole) && Rows() == wholeRows && Cards() == wholeCards && Nav("general").IsChecked == true && keys.All(k => Nav(k).IsEnabled && Found(k) == -1);
                unmarked &= Descendants<TextBlock>(page).All(t => MarkedIn(t).Length == 0);
                // Enter in the box takes the keyboard to the first setting found; Ctrl+F brings it back
                await Typed("animations");
                box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, System.Windows.Input.Key.Enter)
                {
                    RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
                });
                bool enter = Rows() == 1 && Toggle("Animations").IsFocused;
                bool ctrlF = settings.FocusSearch() && (box.IsFocused || box.IsKeyboardFocusWithin) && (!box.IsKeyboardFocusWithin || !settings.FocusSearch());
                bool plainWords = box.Template?.FindName("PART_Regex", box) is UIElement regex && regex.Visibility == Visibility.Collapsed;

                var queue = await Typed("queue");
                bool queueFound = Rows() == 1 && queue.Contains("Task scheduling");
                Mode("Queued tasks").IsChecked = true;
                bool fromSettings = Settings.Current.OneJobAtATime && _oneAtATime && Equals(WorkMode.Header, "Queued tasks") &&
                    QueuedTasks.IsChecked && !ParallelTasks.IsChecked;
                ParallelTasks.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                bool fromFooter = Mode("Parallel tasks").IsChecked == true && !_oneAtATime && !Settings.Current.OneJobAtATime && box.Text == "queue" &&
                    Equals(WorkMode.Header, "Parallel tasks") && ParallelTasks.IsChecked && !QueuedTasks.IsChecked;
                await Typed("");
                await Open("general");
                Toggle("Save and reopen scans").IsChecked = false;
                await Idle();
                bool conditional = !Says().Contains("Refresh on startup");
                Toggle("Save and reopen scans").IsChecked = true;
                await Idle();
                conditional &= Says().Contains("Refresh on startup") && Toggle("Refresh on startup").IsChecked == false &&
                    !Says().Contains("Show startup scan progress");
                Toggle("Refresh on startup").IsChecked = true;
                await Idle();
                conditional &= Settings.Current.UpdateAtStart == StartUpdate.Background && Toggle("Show startup scan progress").IsChecked == false;
                Toggle("Show startup scan progress").IsChecked = true;
                conditional &= Settings.Current.UpdateAtStart == StartUpdate.Visible;

                await Typed("disk space alerts");
                bool tray = Says().Contains("Keep running in the system tray") && !Says().Contains("Disk space alerts");
                Toggle("Keep running in the system tray").IsChecked = true;
                await Idle();
                tray &= Says().Contains("Disk space alerts") && Says().Contains("Low space only");
                Mode("15%").IsChecked = true;
                tray &= Settings.Current.LowSpacePercent == 15;
                Toggle("Keep running in the system tray").IsChecked = false;
                await Idle();
                tray &= !Says().Contains("Low space warning");
                await Typed("scheduled scans");
                Mode("Weekly").IsChecked = true;
                await Idle();
                var weekdays = Descendants<CheckBox>(page).Where(c => c.IsVisible).Select(c => c.Content as string);
                bool schedule = Says().Contains("Days and time") && Says().Contains("Locations to check") && !Says().Contains("Day and time") &&
                    weekdays.SequenceEqual(ScanSchedule.DayNames);
                Mode("Monthly").IsChecked = true;
                await Idle();
                schedule &= Says().Contains("Day and time") && !Says().Contains("Days and time");
                await Open("schedule");
                schedule &= Says().Contains("Upcoming scans in local time") && Descendants<TextBlock>(page)
                    .Count(t => t.IsVisible && t.Text == Settings.Current.Schedule.Time) == 3;
                await Capture(Path.Combine(dir, "settings-monthly.png"));
                Toggle("Start in the tray at sign-in").IsChecked = true;
                await Idle();
                schedule &= Settings.Current.StartInTray && Settings.Current.TrayMode;
                Toggle("Keep running in the system tray").IsChecked = false;
                await Idle();
                schedule &= !Settings.Current.StartInTray && !Settings.Current.TrayMode;
                Mode("Interval").IsChecked = true;
                await Idle();
                Mode("6 hours").IsChecked = true;
                await Idle();
                schedule &= Settings.Current.Schedule.Hours == 6 && Says().Contains("Upcoming scans in local time");
                Mode("Selected drives").IsChecked = true;
                await Idle();
                schedule &= Settings.Current.ScheduleSelected && !Settings.Current.ScheduleAllDrives;
                Mode("Saved locations").IsChecked = true;
                await Idle();
                Descendants<Button>(page).Single(b => b.IsVisible && Equals(b.Content, "Tray settings")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                schedule &= Nav("general").IsChecked == true && Says().Contains("Keep running in the system tray");
                var folderMapOptions = await Typed("folder map");
                bool folderMap = folderMapOptions.Contains("Customize a chart") && folderMapOptions.Contains("Folder map levels") &&
                    folderMapOptions.Contains("Folder map drive capacity") && folderMapOptions.Contains("Folder map preview") && !folderMapOptions.Contains("Treemap theme") &&
                    folderMapOptions.Contains("Folder map colors") && !folderMapOptions.Contains("Folder map color mode") && Rows() == 7 && Cards() == 1;
                var charts = GetView<ExploreView>("explore");
                charts.ShowChart(ChartKind.FolderMap);
                Mode("2").IsChecked = true;
                Toggle("Folder map drive capacity").IsChecked = false;
                folderMap &= Settings.Current.FolderMapLevels == 2 && !Settings.Current.FolderMapFreeSpace && charts.Legend.Children.Count == 2;

                charts.NamesToggle.IsChecked = false;
                charts.ShowChart(ChartKind.Icicle);
                bool sharedCharts = Settings.Current.ChartNames && charts.NamesToggle.IsChecked == true && charts.ChartForTest.ShowNames;
                charts.ShowChart(ChartKind.FolderMap);
                sharedCharts &= charts.NamesToggle.IsChecked == false && !charts.ChartForTest.ShowNames;
                void MoveChart(string label) => charts.LayoutMenu().Items.OfType<MenuItem>().Single(i => Equals(i.Header, label))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                charts.UseClassicTreemap();
                sharedCharts &= charts.ChartForTest == charts.Treemap && charts.Treemap.ByExtension &&
                    Settings.Current.Treemap.Theme == ChartTheme.Classic && Settings.Current.Treemap.Gradient == TileGradient.Cushion &&
                    !charts.Treemap.ShowNames && Grid.GetRow(charts.ChartCard) == 2;
                MoveChart("Right of tree");
                MoveChart("Below tree");
                sharedCharts &= Grid.GetRow(charts.ChartCard) == 2 && Settings.Current.ExploreChartPosition == ChartPosition.Bottom;
                charts.ShowChart(ChartKind.Treemap);
                sharedCharts &= Grid.GetRow(charts.ChartCard) == 2;
                MoveChart("Right of tree");
                sharedCharts &= Grid.GetColumn(charts.ChartCard) == 2 && Settings.Current.ExploreChartPosition == ChartPosition.Right;

                int addedPanel = charts.PanelCountForTest;
                charts.AddChartPanel(ChartKind.Sunburst);
                await Typed("sunburst");
                Mode("Activity").IsChecked = true;
                var extraSunburst = charts.PanelChartForTest(addedPanel);
                bool coloring = Settings.Current.Chart == ChartKind.Treemap && extraSunburst.Mode == ColorMode.Age && charts.ChartForTest.Mode != ColorMode.Age;
                await Typed("treemap");
                Mode("File types").IsChecked = true;
                coloring &= charts.ChartForTest.Mode == ColorMode.Type && charts.ColType.IsChecked == true && extraSunburst.Mode == ColorMode.Age;
                charts.ShowChart(ChartKind.Sunburst);
                coloring &= charts.ColAge.IsChecked == true && charts.ChartForTest.Mode == ColorMode.Age;
                charts.ColSunburstFolders.IsChecked = true;
                coloring &= extraSunburst.Mode == ColorMode.Age && charts.ChartForTest.Mode == ColorMode.Folder;
                await Typed("sunburst");
                coloring &= Mode("Activity").IsChecked == true;
                charts.ShowChart(ChartKind.Treemap);
                coloring &= charts.ColType.IsChecked == true;
                charts.RemovePanelForTest(addedPanel);

                await Typed("treemap");
                Mode("Lagoon").IsChecked = true;
                Mode("Flat").IsChecked = true;
                var map = Settings.Current.Treemap;
                bool palette = map.Theme == ChartTheme.Lagoon && map.Gradient == TileGradient.Flat && !Mode("Strong").IsEnabled;
                Mode("Cushion").IsChecked = true;
                Mode("Soft").IsChecked = true;
                palette &= Mode("Strong").IsEnabled && map.Gradient == TileGradient.Cushion && map.Strength == GradientStrength.Soft;
                var lagoon = map.Colours.ToArray();
                Mode("Custom").IsChecked = true;
                var treemapDeletePreset = Descendants<Button>(page).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "TreemapDeletePreset");
                bool namedPalette = map.Colours.SequenceEqual(lagoon) && !treemapDeletePreset.IsEnabled;
                const string presetName = "Night sky";
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "Save color preset");
                    Descendants<TextBox>(dialog).Single().Text = presetName;
                    Descendants<Button>(dialog).Single(b => b.Content as string == "Save preset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }), DispatcherPriority.ApplicationIdle);
                Descendants<Button>(page).Single(b => b.Content as string == "Save preset…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                namedPalette &= map.SelectedPreset == presetName && Mode("Custom").IsChecked != true && treemapDeletePreset.IsEnabled;
                Mode("Ember").IsChecked = true;
                Mode("Custom").IsChecked = true;
                namedPalette &= !map.Colours.SequenceEqual(lagoon);
                var presets = Descendants<Button>(page).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "TreemapPresets");
                presets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var presetMenu = presets.ContextMenu;
                namedPalette &= presetMenu.Items.Count == 1;
                presetMenu.Items.OfType<MenuItem>().Single(b => b.Header as string == presetName).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                presetMenu.IsOpen = false;
                namedPalette &= map.SelectedPreset == presetName && map.Colours.SequenceEqual(lagoon) && Mode("Custom").IsChecked != true;
                Mode("Custom").IsChecked = true;
                namedPalette &= map.SelectedPreset == null && map.Colours.SequenceEqual(lagoon);
                await Typed("");
                // the chart editor is the Charts section's own, with a preview of the chart it edits
                var chartsPage = await Open("charts");
                bool chartSection = chartsPage.Contains("Chart to customize") && chartsPage.Contains("Customize a chart") && chartsPage.Contains("Explore charts") &&
                    !chartsPage.Contains("Save and reopen scans") && Cards() == 2;
                var activeChart = charts.ChartForTest;
                bool previews = true;
                var previewChecks = new List<string>();
                byte[] Picture(Controls.ChartPreview preview)
                {
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(318, 166, 96, 96, PixelFormats.Pbgra32);
                    // Rendering an arranged child directly includes its offset in the settings page.
                    // Paint its own bounds at the origin so the pixels belong to the chart.
                    var drawing = new DrawingVisual();
                    using (var dc = drawing.RenderOpen()) dc.DrawRectangle(new VisualBrush(preview), null, new Rect(0, 0, 318, 166));
                    bitmap.Render(drawing);
                    var pixels = new byte[318 * 166 * 4];
                    bitmap.CopyPixels(pixels, 318 * 4, 0);
                    return pixels;
                }
                foreach (var info in Charts.All)
                {
                    var picker = Descendants<Controls.Picker>(page).Single(p => p.IsVisible && p.Choices.Count == Charts.All.Length);
                    picker.Choices.Single(r => Equals(r.Content, info.Name)).IsChecked = true;
                    await Idle();
                    var preview = Descendants<Controls.ChartPreview>(page).Single(p => p.IsVisible);
                    preview.BringIntoView();
                    Mode("Ember").IsChecked = true;
                    await Idle();
                    byte[] ember = Picture(preview);
                    Mode("Classic").IsChecked = true;
                    await Idle();
                    bool classic = Settings.Current.Appearance(info.Kind).Theme == ChartTheme.Classic && !ember.SequenceEqual(Picture(preview));
                    var choose = Descendants<Button>(page).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == info.Kind + "Presets");
                    choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var menu = choose.ContextMenu;
                    menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, presetName)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.IsOpen = false;
                    await Idle();
                    bool visible = Says().Contains(info.Name + " preview");
                    bool independent = ReferenceEquals(activeChart, charts.ChartForTest);
                    var appearance = Settings.Current.Appearance(info.Kind);
                    bool applied = appearance.SelectedPreset == presetName;
                    bool redrawn = !ember.SequenceEqual(Picture(preview));
                    var modes = Descendants<RadioButton>(page).Where(r => r.GroupName == "settings-chart-coloring").ToArray();
                    var expectedModes = info.Kind switch
                    {
                        ChartKind.Treemap => new[] { "Extensions", "Items", "File types", "Activity" },
                        ChartKind.Sunburst => new[] { "Items", "Folders", "Files", "File types", "Activity" },
                        ChartKind.FolderMap => Array.Empty<string>(),
                        _ => new[] { "Items", "File types", "Activity" },
                    };
                    bool allModes = modes.Select(m => m.Content as string).SequenceEqual(expectedModes);
                    var currentMode = modes.SingleOrDefault(m => m.IsChecked == true);
                    foreach (var mode in modes)
                    {
                        mode.IsChecked = true;
                        allModes &= appearance.SelectedPreset == presetName && appearance.Colours.SequenceEqual(lagoon);
                    }
                    if (currentMode != null) currentMode.IsChecked = true;
                    await Idle();
                    string group = info.Kind == ChartKind.Treemap ? "settings-treemap-gradient" :
                        info.Kind == ChartKind.FolderMap ? "settings-folder-map-levels" : "settings-chart-detail";
                    var detail = Descendants<RadioButton>(page).Where(r => r.GroupName == group).ToArray();
                    detail.First().IsChecked = true;
                    await Idle();
                    byte[] low = Picture(preview);
                    detail.Last().IsChecked = true;
                    await Idle();
                    bool layout = !low.SequenceEqual(Picture(preview));
                    previews &= visible && independent && classic && applied && redrawn && allModes && layout;
                    previewChecks.Add($"{info.Name}: preview {visible}, Explore selection held {independent}, Classic preview changed {classic}, preset selected {applied}, picture changed {redrawn}, preset works in all color modes {allModes}, layout changed {layout}");
                }
                File.WriteAllLines(Path.Combine(dir, "chart-previews.txt"), previewChecks.Concat(new[] { previews ? "CHART PREVIEWS PASSED" : "CHART PREVIEWS FAILED" }));
                const string keptPreset = "Keep these colors";
                const string unusedPreset = "Unused colors";
                var editedKind = Charts.All.Last().Kind;
                var otherChart = Settings.Current.Appearance(ChartKind.Sunburst);
                bool madeUnused = otherChart.SavePreset(unusedPreset) == null;
                bool madePreset = otherChart.SavePreset(keptPreset) == null;
                var editedPreview = Descendants<Controls.ChartPreview>(page).Single(p => p.IsVisible);
                await Idle();
                byte[] beforeDelete = Picture(editedPreview);
                var presetPicker = Descendants<Button>(page).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == editedKind + "Presets");
                var deletePreset = Descendants<Button>(page).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == editedKind + "DeletePreset");
                bool deleteAvailable = deletePreset.IsVisible && deletePreset.IsEnabled;
                bool warning = true, deletionSelection = true;
                void AnswerDeletion(string answer, string initial, string choose = null)
                {
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "Delete color preset?");
                        var choices = Descendants<ListBox>(dialog).Single();
                        var confirm = Descendants<Button>(dialog).Single(b => Equals(b.Content, "Delete preset"));
                        warning &= Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("all chart types") && t.Text.Contains("original colors"));
                        deletionSelection &= Equals(choices.SelectedItem, initial) && confirm.IsEnabled == (initial != null);
                        if (choose != null) choices.SelectedItem = choose;
                        deletionSelection &= confirm.IsEnabled;
                        Descendants<Button>(dialog).Single(b => Equals(b.Content, answer)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }), DispatcherPriority.ApplicationIdle);
                    deletePreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                AnswerDeletion("Cancel", presetName, unusedPreset);
                bool cancelKeptPreset = Charts.All.Where(c => c.Kind != ChartKind.Sunburst)
                    .All(c => Settings.Current.Appearance(c.Kind).SelectedPreset == presetName) && map.PresetNames.Contains(unusedPreset);
                AnswerDeletion("Delete preset", presetName);
                bool buttonStillAvailable = deletePreset.IsEnabled;
                AnswerDeletion("Delete preset", null, unusedPreset);
                await Idle();
                bool deleted = madePreset && otherChart.SelectedPreset == keptPreset && map.PresetNames.SequenceEqual(new[] { keptPreset }) &&
                    Charts.All.Where(c => c.Kind != ChartKind.Sunburst).All(c => Settings.Current.Appearance(c.Kind).Theme ==
                        (c.Kind == ChartKind.Treemap ? ChartTheme.Prism : ChartTheme.Original));
                bool editorReset = Mode("Original").IsChecked == true && !beforeDelete.SequenceEqual(Picture(editedPreview)) &&
                    System.Windows.Automation.AutomationProperties.GetName(presetPicker) == "Choose preset";
                bool presetDeletion = deleteAvailable && warning && deletionSelection && cancelKeptPreset && deleted && editorReset && madeUnused && buttonStillAvailable;
                chartSection &= !seen["general"].Contains("Chart to customize") && !seen["appearance"].Contains("Chart to customize");

                // the settings added with the sections, each doing what it says at once
                await Open("appearance");
                // WPF resolves changed resources on a cached page when it rejoins the visual tree.
                async Task VisitExplore()
                {
                    ShowView("explore");
                    await Idle();
                    ShowView("settings");
                    await Idle();
                }
                double scaleBefore = UiScale;
                var scanBefore = AppState.I.Tree;
                var priorTheme = Settings.Current.Theme;
                Toggle("Classic layout").IsChecked = false;
                await VisitExplore();
                double normalHeight = NavSettings.ActualHeight;
                var normalCorners = charts.ListCard.CornerRadius;
                bool Tight() => NavSettings.ActualHeight < normalHeight && charts.ListCard.CornerRadius == new CornerRadius(0) &&
                    charts.Body.Margin.Left < 24 && UiScale == scaleBefore && AppState.I.Tree == scanBefore && GetView("explore") == charts;
                Mode("Classic").IsChecked = true;
                await Idle();
                await VisitExplore();
                bool classicLayout = Settings.Current.Theme == ThemeMode.Classic && Theme.IsLight && !Settings.Current.ClassicLayout &&
                    Theme.SurfaceArgb == Theme.Classic.Card && normalCorners.TopLeft > 0 && Tight();
                Mode(priorTheme == ThemeMode.Dark ? "Dark" : "Light").IsChecked = true;
                await Idle();
                await VisitExplore();
                classicLayout &= !Settings.Current.UseClassicLayout && NavSettings.ActualHeight == normalHeight &&
                    charts.ListCard.CornerRadius == normalCorners && charts.Body.Margin.Left == 24 && UiScale == scaleBefore;
                Toggle("Classic layout").IsChecked = true;
                await VisitExplore();
                classicLayout &= Settings.Current.ClassicLayout && Tight();   // Restore defaults must switch back too.
                Descendants<RadioButton>(page).Single(b => b.GroupName == "settings-icons" &&
                    System.Windows.Automation.AutomationProperties.GetName(b) == "Pixel").IsChecked = true;
                Mode("Multicolor").IsChecked = true;
                bool iconsChanged = Settings.Current.Icons == IconTheme.Pixel && Settings.Current.SidebarIcons == SidebarColors.Multicolor;
                Toggle("Animations").IsChecked = false;   // a page that faded in before shows whole at once
                ShowView("about");
                var aboutPage = GetView("about");
                bool motion = !Settings.Current.Animations && !aboutPage.HasAnimatedProperties && aboutPage.Opacity == 1;
                ShowView("settings");
                await Idle();
                Toggle("Animations").IsChecked = true;
                ShowView("about");
                motion &= Settings.Current.Animations && aboutPage.HasAnimatedProperties;
                ShowView("settings");
                await Idle();
                TextBlock ZoomShown() => Descendants<TextBlock>(page).Single(t => System.Windows.Automation.AutomationProperties.GetName(t).StartsWith("Zoom ", StringComparison.Ordinal));
                double zoomWas = Settings.Current.Zoom;
                Named("Zoom in").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool zoom = Math.Abs(Settings.Current.Zoom - Settings.ClampZoom(zoomWas + 0.1)) < 0.001 && ZoomShown().Text == Math.Round(Settings.Current.Zoom * 100) + "%";
                ChangeZoom(+0.1);   // Ctrl and the wheel, anywhere: the row says it too
                zoom &= ZoomShown().Text == Math.Round(Settings.Current.Zoom * 100) + "%";
                Named("Reset zoom to 100%").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                zoom &= Math.Abs(Settings.Current.Zoom - 1) < 0.001 && ZoomShown().Text == "100%";
                Named("Zoom in").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));   // left changed, for Restore defaults
                Mode("Wide").IsChecked = true;
                bool sidebar = Settings.Current.SidebarWidth == 260 && RootGrid.ColumnDefinitions[0].Width.Value == 260;
                Mode("Still").IsChecked = true;
                await Open("sizes");
                var unit = Descendants<Controls.Picker>(page).Single(p => p.IsVisible && p.Choices.Count == 7);
                unit.Choices.Single(r => Equals(r.Content, "GB")).IsChecked = true;
                Mode("2").IsChecked = true;
                bool sizes = Settings.Current.DisplayUnit == 4 && Settings.Current.DecimalPlaces == 2 && Format.Bytes(5L << 20).EndsWith(" GB", StringComparison.Ordinal) &&
                    Format.Bytes(Format.DecimalUnits ? 3_000_000_000L : 3L << 30) == 3.0.ToString("N2", System.Globalization.CultureInfo.CurrentCulture) + " GB";
                Mode("With seconds").IsChecked = true;
                sizes &= Settings.Current.FileDates == FileDateStyle.Seconds && Says().Contains(Format.Bytes(1_325_379_584L)) &&
                    Says().Contains(Settings.Current.LastChange(DateTime.Today.AddDays(-4).Add(new TimeSpan(14, 35, 20)).ToFileTimeUtc()));
                await Capture(Path.Combine(dir, "settings-file-dates.png"));
                var dateResults = await Typed("timestamp");
                sizes &= dateResults.Contains("Last change") && !dateResults.Contains("Example file") && Found("sizes") == 1;
                await Open("explore");
                Mode("Parent folder").IsChecked = true;
                Mode("25%").IsChecked = true;
                Mode("By folder level").IsChecked = true;
                await Idle();
                var sampleBars = Descendants<Controls.FolderShareBar>(page).Where(b => b.IsVisible).ToArray();
                bool folderDisplay = sampleBars.Length == 4 && sampleBars.Any(b => b.Fraction != b.TotalFraction) &&
                    sampleBars.All(b => b.SolidFraction == b.Fraction) &&
                    Descendants<TextBlock>(page).Any(t => t.IsVisible && t.Text == "Photos" && t.FontWeight == FontWeights.Bold) &&
                    Descendants<TextBlock>(page).Any(t => t.IsVisible && t.Text == "Trips" && t.FontWeight == FontWeights.Normal);
                await Capture(Path.Combine(dir, "settings-folder-bars.png"));
                Mode("Location").IsChecked = true;
                folderDisplay &= Settings.Current.CompareBars == BarComparison.Location && sampleBars.All(b => b.SolidFraction == b.TotalFraction);
                Toggle("Hide empty folders").IsChecked = true;
                bool exploreRows = Settings.Current.HideEmptyFolders && charts.ShowEmptyFolders.IsChecked == false;
                Toggle("Show free space").IsChecked = true;
                Toggle("Show unaccounted space").IsChecked = true;
                Toggle("Show hard links").IsChecked = true;
                bool driveDetails = Settings.Current.TreeFreeSpace && Settings.Current.TreeUnaccounted && Settings.Current.TreeHardLinks;
                ShowView("explore");
                await Idle();
                var visibleFolders = Descendants<TextBlock>(charts.TreeList).Where(t => t.IsVisible && t.DataContext is TreeRow r && r.CanOpen && t.Text == r.Name).ToArray();
                folderDisplay &= visibleFolders.Length > 0 && visibleFolders.All(t => t.FontWeight ==
                    (((TreeRow)t.DataContext).TotalFraction >= 0.25 ? FontWeights.Bold : FontWeights.Normal));
                var dated = Descendants<TextBlock>(charts.TreeList).FirstOrDefault(t => t.IsVisible && t.DataContext is TreeRow r && r.ModifiedText.Length > 0 && t.Text == r.ModifiedText);
                sizes &= dated?.DataContext is TreeRow datedRow && dated.Text == Settings.Current.LastChange(AppState.I.Tree.Modified[datedRow.Node]);
                ShowView("settings");
                await Idle();
                await Open("data");
                Toggle("Remember recent searches").IsChecked = false;
                int kept = Settings.Current.RecentSearches.Count;
                RecentSearches.Add("not kept");
                bool remember = !Settings.Current.RememberSearches && Settings.Current.RecentSearches.Count == kept;

                await Open("general");
                Mode("Queued tasks").IsChecked = true;
                var prefs = Settings.Current;
                prefs.RecentSearches.Add("example search");
                string shown = prefs.LastScan;
                prefs.ScanSets.Add(ScanSet.Canonical(new[] { Path.Combine(dir, "one"), Path.Combine(dir, "two") }));
                var savedSets = prefs.ScanSets.ToArray();
                var searches = prefs.RecentSearches.ToArray();
                prefs.ExploreFilter.HideFiles = "*.tmp";   // Explore's own settings go back too, and Explore shows the whole scan
                prefs.Bars = BarColoring.Accent;
                prefs.TreemapLight.Brightness = 120;
                prefs.ScanPriority = ScanPriority.Low;
                // Answer the real confirmation in its modal dispatcher loop. The render copy uses isolated settings.
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "Restore default settings?");
                    Descendants<Button>(dialog).Single(b => b.Content as string == "Restore defaults").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }), DispatcherPriority.ApplicationIdle);
                Descendants<Button>(page).Single(b => b.Content as string == reset).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                bool defaults = Settings.Current.Schedule.IsOff && Toggle("Refresh on startup").IsChecked == false &&
                    !Says().Contains("Show startup scan progress") && !_oneAtATime && Mode("Parallel tasks").IsChecked == true &&
                    Settings.Current.LastScan == shown && Settings.Current.ScanSets.SequenceEqual(savedSets) &&
                    Settings.Current.RecentSearches.SequenceEqual(searches) && Settings.Current.Treemap.PresetNames.SequenceEqual(new[] { keptPreset }) && Settings.Current.Chart == ChartKind.Treemap && Settings.Current.ExploreChartPosition == ChartPosition.Bottom &&
                    Settings.Current.TreemapFreeSpace && !Settings.Current.Simple && !Theme.IsLight &&
                    Settings.Current.Animation == TaskAnimation.Spinner &&
                    Settings.Current.ExploreFilter.RuleCount == 0 && Settings.Current.Bars == BarColoring.Levels && Settings.Current.TreemapLight.IsDefault &&
                    Settings.Current.ScanPriority == ScanPriority.Normal && ExploreScope.I.Tree == AppState.I.Tree;
                // and the settings added with the sections, each as it was at first and put in place again
                bool addedDefaults = iconsChanged && Settings.Current.Icons == IconTheme.SpaceTide && Settings.Current.SidebarIcons == SidebarColors.Neutral &&
                    driveDetails && !Settings.Current.TreeFreeSpace && !Settings.Current.TreeUnaccounted && !Settings.Current.TreeHardLinks &&
                    ReferenceEquals(NavHome.Tag, IconThemes.Sample(IconTheme.SpaceTide, "IcHome")) &&
                    Settings.Current.CompareBars == BarComparison.Both && Settings.Current.BoldFolderPercent == 0 &&
                    Settings.Current.FileDates == FileDateStyle.Relative && Settings.Current.LowSpacePercent == 10 &&
                    Settings.Current.Animations && Settings.Current.RememberSearches && Settings.Current.DisplayUnit == 0 && Format.DisplayUnit == 0 &&
                    Settings.Current.DecimalPlaces == -1 && Format.DecimalPlaces == -1 && !Settings.Current.HideEmptyFolders && charts.ShowEmptyFolders.IsChecked == true &&
                    Settings.Current.SidebarWidth == SidebarStandard && RootGrid.ColumnDefinitions[0].Width.Value == SidebarStandard && Math.Abs(Settings.Current.Zoom - 1) < 0.001;
                await Open("appearance");
                await VisitExplore();
                addedDefaults &= !Settings.Current.UseClassicLayout && Toggle("Classic layout").IsChecked == false &&
                    charts.ListCard.CornerRadius == normalCorners && charts.Body.Margin.Left == 24;
                addedDefaults &= Mode("Spinner").IsChecked == true && Mode("Standard").IsChecked == true && Toggle("Animations").IsChecked == true && ZoomShown().Text == "100%";
                await Open("general");
                bool passed = sectionsOk && wholeRows >= 6 && byChoice && sameBox && underFold && byHeading && bySection && twoWords && synonyms && nearly && byButton && noneFound && emojiSearch &&
                              marked && unmarked && held && listed && inTurn && interrupted && scrolled && back && enter && ctrlF && plainWords &&
                              queueFound && fromSettings && fromFooter && conditional && tray && schedule && defaults && addedDefaults && palette && namedPalette && folderMap && sharedCharts &&
                              chartSection && coloring && previews && sharedPresetSearch && presetDeletion && classicLayout && motion && zoom && sidebar && sizes && exploreRows && folderDisplay && remember &&
                              Settings.Current.Treemap.Theme == ChartTheme.Prism && Settings.Current.Treemap.Gradient == TileGradient.Glow &&
                              Settings.Current.Treemap.Strength == GradientStrength.Strong && Settings.Current.ChartNames &&
                              Settings.Current.FolderMapLevels == Controls.FolderMapChart.LevelCount && Settings.Current.FolderMapFreeSpace;
                File.WriteAllText(Path.Combine(dir, "settings-search.txt"),
                    $"sections: {string.Join(", ", tour)}; each shows its own cards, marked in the list: {sectionsOk}" + Environment.NewLine +
                    $"found by a choice (\"treemap\", {treemapRows} rows): {byChoice}; the box typed in stays, with the focus: {sameBox}; scan priority and a folded filter (\"hide files by age\"): {underFold}; " +
                    $"by a card's heading (\"background work\"): {byHeading}; by a section's name (\"appearance\"): {bySection}; two words, capitals or not: {twoWords}; " +
                    $"by other words for it (\"night mode\", \"colour\"): {synonyms}; a letter off (\"Animatoins\", \"shedule\"): {nearly}; the row with the button: {byButton}; " +
                    $"nothing found says so and offers words to try: {noneFound}; pasted emoji: {emojiSearch}; the words marked: {marked}, marked again for other words: {unmarked}; " +
                    $"\"theme\" ({themes} rows) holds when the page is built again and when it is left and opened again: {held}; the list counts what each section has: {listed}; " +
                    $"\"e\" shows {firstScreen} settings with the letter and all {allFound} once they are on screen, none of them after the box is emptied: {inTurn}; a narrower query interrupts loading: {interrupted}; the scrolled results have their marks: {scrolled}; " +
                    $"the box emptied, the section as it was: {back}; Enter to the first setting found: {enter}; Ctrl+F to the box: {ctrlF}; no regular expression switch: {plainWords}" + Environment.NewLine +
                    $"queue found: {queueFound}; run mode from Settings: {fromSettings}; from footer: {fromFooter}; startup refresh follows saved scans: {conditional}; tray alerts: {tray}; " +
                    $"schedule controls: {schedule}; reset preserved saved data: {defaults}; the new settings reset: {addedDefaults}" + Environment.NewLine +
                    $"Treemap theme, gradient and strength controls: {palette}; named preset save, recall and Custom: {namedPalette}; " +
                    $"chart labels and shared layout: {sharedCharts}; Folder map settings: {folderMap}; chart editor in Charts: {chartSection}; per-chart coloring: {coloring}; chart previews: {previews}" + Environment.NewLine +
                    $"search shows the preset library as shared: {sharedPresetSearch}; Delete preset button available when presets exist: {deleteAvailable && buttonStillAvailable}; dialog selection: {deletionSelection}; " +
                    $"preset deletion warns about all charts: {warning}; cancel keeps the preset selected: {cancelKeptPreset}; deletion resets only its charts: {deleted}; the editor returns to Original: {editorReset}" + Environment.NewLine +
                    $"Classic layout switches and restores in place: {classicLayout}; animations: {motion}; zoom: {zoom}; sidebar width: {sidebar}; size units, decimals and date display: {sizes}; folder preview and emphasis: {folderDisplay}; hide empty folders: {exploreRows}; remember recent searches: {remember}" + Environment.NewLine +
                    (passed ? "SETTINGS SEARCH PASSED" : "SETTINGS SEARCH FAILED"));
            }
            // Two reads on one page, then a visit to a different page while the second read is still running.
            ShowView("about");
            var about = GetView("about");
            async Task<bool> LoadingMoves()
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var sweep = PageLoadingBar.Template?.FindName("SweepOffset", PageLoadingBar) as TranslateTransform;
                return PageLoadingBar.IsVisible && sweep?.HasAnimatedProperties == true;
            }
            using (Loading.Begin(about))
            {
                using (Loading.Begin(about)) { }
                if (!await LoadingMoves()) throw new InvalidOperationException("Completing one read stopped the other read's animation.");
                ShowView("settings");
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (PageLoadingBar.IsVisible) throw new InvalidOperationException("Loading appeared on an idle page.");
                ShowView("about");
                if (!await LoadingMoves()) throw new InvalidOperationException("Returning to a busy page lost its animation.");
            }
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (PageLoadingBar.IsVisible) throw new InvalidOperationException("Loading stayed visible after the last read.");
            File.WriteAllText(Path.Combine(dir, "render-all.ok"), "ok");
        }

        async Task RenderToPng()
        {
            string all = Arg("--render-all");
            if (all != null)
            {
                try { await RenderAll(all, Arg("--scan") ?? "C:\\Windows"); }
                catch (Exception ex)
                {
                    App.WriteCrash("render-all", ex);
                    File.WriteAllText(Path.Combine(all, "render-all.error.txt"), ex.ToString());
                }
                Application.Current.Shutdown();
                return;
            }
            string output = Arg("--render");
            try
            {
                if (Arg("--dialog") == "permissions")
                {
                    await PermissionReportDialog.PreviewForDocs(this, output, Arg("--narrow") != null, Arg("--folds-open") != null);
                    Application.Current.Shutdown();
                    return;
                }
                bool demo = Arg("--demo") != null;
                // The shared address bar also shows volume names, so every demo picture uses the same made-up PC.
                if (demo || Arg("--fake-drives") != null)
                    HomeView.FakeDrives = new List<VolumeInfo>
                    {
                        new VolumeInfo { Root = @"C:\", Letter = 'C', Label = "Windows", FileSystem = "NTFS", TotalBytes = 476L << 30, FreeBytes = 61L << 30, Kind = DriveKind.Fixed, SeekPenalty = false, Trim = true, BusType = "NVMe", IsReady = true, JournalActive = true },
                        new VolumeInfo { Root = @"D:\", Letter = 'D', Label = "Data", FileSystem = "NTFS", TotalBytes = 1863L << 30, FreeBytes = 642L << 30, Kind = DriveKind.Fixed, SeekPenalty = true, Trim = false, BusType = "SATA", IsReady = true, JournalActive = false },
                        new VolumeInfo { Root = @"E:\", Letter = 'E', Label = "Backup", FileSystem = "exFAT", TotalBytes = 931L << 30, FreeBytes = 212L << 30, Kind = DriveKind.Removable, BusType = "USB", IsReady = true, Eject = new Core.Drives.DriveReader.EjectTarget("demo-volume", "demo-device", 2) },
                    };
                // and a made-up Linux distro beside them (never this PC's own in a picture)
                if (demo || Arg("--fake-drives") != null)
                    HomeView.FakeDistros = new List<WslDistro>
                    {
                        new WslDistro { Name = "Ubuntu-24.04", Version = 2, IsDefault = true, DiskFile = @"C:\Users\Sam\AppData\Local\wsl\ubuntu\ext4.vhdx", DiskFileBytes = 23L * (1L << 30) + (612L << 20) },
                    };
                if (HomeView.FakeDrives != null) (GetView("home") as HomeView)?.ReloadDrives();   // it was made with this PC's
                // --schedule "weekly 68 01:00": the Settings page as it is with that schedule of all drives (nothing is saved)
                if (Arg("--schedule") is string picturedSchedule)
                {
                    Settings.Current.Schedule = ScanSchedule.Parse(picturedSchedule);
                    Settings.Current.ScheduleAllDrives = true;
                    if (demo && Arg("--schedule-drives") is string letters)
                    {
                        Settings.Current.ScheduleAllDrives = false;
                        Settings.Current.ScheduleSelected = true;
                        Settings.Current.TrayMode = Settings.Current.StartInTray = true;
                        foreach (var disk in HomeView.FakeDrives.Where(item => letters.Contains(item.Letter)))
                            Settings.Current.ScheduleVolumes[disk.Letter] = "sample-" + disk.Letter;
                    }
                }
                string scan = Arg("--scan");
                if (Arg("--folds-open") != null) Views.V.OpenAllFolds = true;   // every "more settings" open, to see what is under them
                if (Arg("--simple") != null)   // the optional simple view
                {
                    Settings.Current.Simple = true;
                    ApplySimple();
                }
                CleanupView.NothingRunningForScreenshots = demo;
                if (demo || Arg("--fake-drives") != null)   // the Drive health page with made-up drives, never this PC's
                {
                    DrivesView.Fake = Spacetide.Cli.DemoDrives.Make(DateTime.Now);
                    DrivesView.FakeTests = Spacetide.Cli.DemoDrives.Tests(DateTime.Now, DrivesView.Fake);
                }
                // the made-up drive's searches, for the Search page as it opens (settings are not saved in render runs)
                if (demo && Settings.Current.RecentSearches.Count == 0)
                    Settings.Current.RecentSearches.AddRange(new[] { "*.mp4", "budget 2025", "IMG_2024", "*.iso", "invoice", "node_modules" });
                if (!string.IsNullOrEmpty(scan) || demo)
                {
                    var tree = demo ? Spacetide.Cli.DemoTree.Make(DateTime.Now)
                                    : await Task.Run(() => ScanEngine.Scan(new ScanOptions { Path = scan, Method = ScanMethod.Auto }, new ScanProgress(), CancellationToken.None));
                    AppState.I.SetTree(tree);
                    if (tree.IsSet) Settings.Current.RememberSet(tree.Target);   // its card on Overview (kept in memory only here)
                    if (AppState.I.AppsLoading != null) await AppState.I.AppsLoading;
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                    AppState.I.Apps.Attach(demo ? null : tree);   // the made-up drive never shows the apps of this PC
                    string folder = Arg("--folder");
                    if (!string.IsNullOrEmpty(folder))
                    {
                        int n = tree.FindByPath(folder);
                        if (n >= 0)
                        {
                            AppState.I.Select(n);
                            AppState.I.Navigate(n);
                        }
                    }
                }
                string color = Arg("--color");
                if (Enum.TryParse(Arg("--chart-theme"), true, out ChartTheme chartTheme) && Enum.IsDefined(typeof(ChartTheme), chartTheme))
                    foreach (var info in Charts.All)
                        if (info.Kind != ChartKind.Treemap || chartTheme != ChartTheme.Original) Settings.Current.Appearance(info.Kind).SelectTheme(chartTheme);
                if (Arg("--chart-beside") != null) Settings.Current.ExploreChartPosition = ChartPosition.Right;
                if (Arg("--chart-below") != null) Settings.Current.ExploreChartPosition = ChartPosition.Bottom;
                if (Arg("--chart-capacity") != null) Settings.Current.TreemapFreeSpace = Settings.Current.TreemapOtherSpace = true;
                if (Arg("--settings-times") != null) await TimeSettings(output + ".settings-times.tsv");
                string view = Arg("--view") ?? (AppState.I.Tree != null ? "explore" : "home");
                string locations = Arg("--locations");
                if (view == "recover" && locations != null) GetView<RecoverView>(view).InitialLocations = ScanSet.Canonical(locations);
                ShowView(view);
                if (GetView("explore") is ExploreView ev)
                {
                    ev.ApplyPaneLayout();
                    if (color == "type" || color == "age")
                    {
                        var coloring = color == "type" ? ChartColoring.FileTypes : ChartColoring.Activity;
                        foreach (var info in Charts.All)
                            if (info.Kind != ChartKind.FolderMap) ev.ChangeChartColoring(info.Kind, coloring);
                    }
                    else if (color == "folder" || color == "extensions")
                        ev.ChangeChartColoring(ChartKind.Treemap, color == "extensions" ? ChartColoring.Extensions : ChartColoring.Items);
                    else if (color == "folders" || color == "files")
                        ev.ChangeChartColoring(ChartKind.Sunburst, color == "folders" ? ChartColoring.Folders : ChartColoring.Files);
                    if (Arg("--names") == "off" && ev.NamesToggle.IsEnabled) ev.NamesToggle.IsChecked = false;
                    if (Arg("--enlarge") != null) ev.ChartsOnlyMenuForTest().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));   // the chart on the whole window
                    if (Arg("--fullscreen") != null) ev.ToggleFullScreen();            // ...on the whole screen (as it is laid out: the window stays where it is)
                    if (Arg("--action") == "classic-treemap") ev.UseClassicTreemap();
                    else if (Arg("--treemap") != null) ev.ShowChart(ChartKind.Treemap);
                    else if (Enum.TryParse(Arg("--chart") ?? "", true, out ChartKind chart) && Enum.IsDefined(typeof(ChartKind), chart)) ev.ShowChart(chart);
                    if (Arg("--add-charts") is string added)   // charts beside it, as its button adds them: --add-charts treemap,bars
                        foreach (var kind in Charts.ReadPanels(added)) ev.AddChartPanel(kind);
                    string pick = Arg("--select");   // selected only, as with a click in the list: the chart marks it
                    if (!string.IsNullOrEmpty(pick) && AppState.I.Tree?.FindByPath(pick) is int p && p >= 0) AppState.I.Select(p);
                }
                // Exercise the same accepted locations as the picker, without opening a native dialog during renders.
                if (locations is string chosen)
                {
                    if (view == "dupes")
                    {
                        var dupes = GetView<DuplicatesView>(view);
                        dupes.SetLocations(ScanSet.Canonical(chosen));
                        await dupes.RunSearchForTest();
                    }
                    else if (view == "rename") GetView<RenameView>(view).AddPaths(ScanSet.Parts(chosen));
                    else if (view == "apps") GetView<AppsView>(view).Locations.SetTarget(ScanSet.Canonical(chosen));
                    else if (view == "drives") GetView<DrivesView>(view).Locations.SetTarget(ScanSet.Canonical(chosen));
                    else if (view != "recover") await OpenLocations(view, ScanSet.Canonical(chosen));
                }
                if (view != "recover" || locations == null || Arg("--action") != null)
                    (GetView(view) as IRenderPrep)?.PrepareForRender(Arg("--action"));
                if (view == "recover") await GetView<RecoverView>(view).LabForRender;
                if (view == "rename") await GetView<RenameView>(view).RenderSteps;
                if (view == "drives") await GetView<DrivesView>(view).RenderSteps;
                if (Arg("--dialog") is "set" or "history" or "add")
                {
                    // the "drives and folders together" dialog over the page, as it opens
                    var cur = AppState.I.Tree;
                    FrameworkElement card;
                    if (Arg("--dialog") == "history")
                    {
                        var history = FileHistoryDialog.Create(this);
                        card = (FrameworkElement)history.Content;
                        history.Content = null;
                    }
                    else if (Arg("--dialog") == "add")
                        card = ScanSetDialog.ForRender(Arg("--dialog-target"), new List<VolumeInfo>(), view == "delete" ? LocationUse.Delete : LocationUse.Add);
                    else card = ScanSetDialog.ForRender(Arg("--dialog-target") ?? (cur != null && cur.IsSet ? cur.Target : null), HomeView.FakeDrives ?? ScanSet.LocalDrives(),
                        view switch
                        {
                            "recover" => LocationUse.Recover,
                            "explore" or "search" or "files" or "types" => LocationUse.Browse,
                            "rename" or "delete" => LocationUse.FindFiles,
                            "dupes" => LocationUse.Compare,
                            _ => LocationUse.Scan
                        });
                    card.HorizontalAlignment = HorizontalAlignment.Center;
                    card.VerticalAlignment = VerticalAlignment.Center;
                    var overlay = new Grid { Background = (Brush)FindResource("Scrim") };
                    Grid.SetRowSpan(overlay, RootGrid.RowDefinitions.Count);
                    Grid.SetColumnSpan(overlay, 2);
                    overlay.Children.Add(card);
                    RootGrid.Children.Add(overlay);
                }
                if (Arg("--dialog") == "traymenu")
                {
                    // the notification-area icon's menu, drawn where it opens (bottom right), without opening it: a
                    // context menu cannot sit in a page, so its lines move into a box drawn as the menu's template is
                    var context = BackgroundTasks.Menu();
                    var lines = context.Items.Cast<object>().ToList();
                    context.Items.Clear();
                    var stack = new StackPanel { MinWidth = 200 };
                    foreach (var line in lines) stack.Children.Add((UIElement)line);
                    var menu = new Border
                    {
                        Background = (Brush)FindResource("Elevated"),
                        BorderBrush = (Brush)FindResource("BorderBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(5),
                        Child = stack,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 24, 40),
                    };
                    System.Windows.Documents.TextElement.SetFontSize(menu, 13);
                    var overlay = new Grid();
                    Grid.SetRowSpan(overlay, RootGrid.RowDefinitions.Count);
                    Grid.SetColumnSpan(overlay, 2);
                    overlay.Children.Add(menu);
                    RootGrid.Children.Add(overlay);
                }
                if (Arg("--dialog") == "arrange")
                {
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    SetArranging(true);
                    UpdateLayout();
                }
                if ((Arg("--dialog") == "layout" || Arg("--dialog") == "dock") && GetView("explore") is ExploreView arranged)
                {
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    if (Arg("--dialog") == "dock")
                    {
                        SetArranging(true);
                        UpdateLayout();
                        var grip = arranged.ChartGrip;
                        var start = new Point(grip.ActualWidth / 2, grip.ActualHeight / 2);
                        var target = Arg("--dialog-target") == "left" ? new Point(4, arranged.Body.ActualHeight / 2)
                            : new Point(arranged.Body.ActualWidth / 2, arranged.Body.ActualHeight - 4);
                        var delta = target - grip.TranslatePoint(start, arranged.Body);
                        grip.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(start.X, start.Y));
                        grip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(delta.X, delta.Y));
                    }
                    else
                    {
                        // Explore's Layout menu, drawn under its button without opening it (as the tray menu above)
                        var context = arranged.LayoutMenu();
                        var lines = context.Items.Cast<object>().ToList();
                        context.Items.Clear();
                        var stack = new StackPanel { MinWidth = 200 };
                        foreach (var line in lines) stack.Children.Add((UIElement)line);
                        var at = arranged.LayoutButton.TranslatePoint(new Point(0, arranged.LayoutButton.ActualHeight + ButtonMenu.Gap), RootGrid);
                        var menu = new Border
                        {
                            Background = (Brush)FindResource("Elevated"), BorderBrush = (Brush)FindResource("BorderBrush"),
                            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(5), Child = stack,
                            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(at.X, at.Y, 0, 0),
                        };
                        System.Windows.Documents.TextElement.SetFontSize(menu, 13);
                        var overlay = new Grid();
                        Grid.SetRowSpan(overlay, RootGrid.RowDefinitions.Count);
                        Grid.SetColumnSpan(overlay, 2);
                        overlay.Children.Add(menu);
                        RootGrid.Children.Add(overlay);
                    }
                }
                if (Arg("--dialog") == "confirm" || Arg("--dialog") == "info" || Arg("--dialog") == "error" || Arg("--dialog") == "tracking")
                {
                    // a message box over the page, as it opens
                    var card = Dialogs.ForRender(Arg("--dialog"));
                    card.HorizontalAlignment = HorizontalAlignment.Center;
                    card.VerticalAlignment = VerticalAlignment.Center;
                    var overlay = new Grid { Background = (Brush)FindResource("Scrim") };
                    Grid.SetRowSpan(overlay, RootGrid.RowDefinitions.Count);
                    Grid.SetColumnSpan(overlay, 2);
                    overlay.Children.Add(card);
                    RootGrid.Children.Add(overlay);
                }
                if (Arg("--dialog") == "move" || Arg("--dialog") == "folder")
                {
                    // the move and sort dialog over the page: for the files a search finds (--dialog-target, else
                    // IMG), or with "folder" for the files of the folder --dialog-target names
                    var cur = AppState.I.Tree;
                    string what = Arg("--dialog-target") ?? "IMG";
                    bool folder = Arg("--dialog") == "folder";
                    var files = new List<Core.Organize.Source>();
                    if (!folder && cur != null)
                        files = NameSearch.Find(cur, new NameSearch.Query(what), NameSearch.Kind.Files, 5000, out _, CancellationToken.None)
                                          .Select(n => Core.Organize.Source.FromNode(cur, n)).ToList();
                    var intent = folder ? OrganizeDialog.Intent.Folder : OrganizeDialog.Intent.Move;
                    var card = OrganizeDialog.ForRender(this, intent, files, $"All {files.Count:N0} files found", "found by \"" + what + "\"",
                        folder ? what : null, folder ? null : what);
                    card.HorizontalAlignment = HorizontalAlignment.Center;
                    card.VerticalAlignment = VerticalAlignment.Center;
                    var overlay = new Grid { Background = (Brush)FindResource("Scrim") };
                    Grid.SetRowSpan(overlay, RootGrid.RowDefinitions.Count);
                    Grid.SetColumnSpan(overlay, 2);
                    overlay.Children.Add(card);
                    RootGrid.Children.Add(overlay);
                }
                // Scan cards as a drive is read: "scan" and "scan-hdd" for Fast scan, and "scan-slow", "scan-off"
                // and "scan-other" for the reasons a standard scan is used.
                string scanCard = Arg("--dialog") ?? "";
                if (scanCard == "scan" || scanCard.StartsWith("scan-", StringComparison.Ordinal))
                {
                    _scanHasNtfsHardDisk = scanCard == "scan-hdd";
                    bool slowCard = scanCard != "scan" && !_scanHasNtfsHardDisk;
                    ScanTitle.Text = "Scanning " + (scanCard == "scan-other" ? @"N:\" : _scanHasNtfsHardDisk ? @"D:\" : @"C:\");
                    ScanFiles.Text = Format.Count(slowCard ? 412380 : 1284332);
                    ScanDirs.Text = Format.Count(slowCard ? 58214 : 181204);
                    ScanBytes.Text = Format.Bytes((slowCard ? 96L : 312L) << 30);
                    _scanWhySlow = scanCard == "scan-slow" ? "SpaceTide is not running as administrator, which Fast scan needs"
                                 : scanCard == "scan-off" ? "Fast scan is switched off"
                                 : scanCard == "scan-other" ? "Fast scan cannot read N: (ReFS): it reads NTFS, exFAT and FAT drives" : null;
                    SwitchToInstant.Visibility = scanCard == "scan-slow" ? Visibility.Visible : Visibility.Collapsed;
                    _scanFileSystem = scanCard == "scan-other" ? "ReFS" : "NTFS";
                    _scanModeShown = null;
                    ShowScanMode(slowCard ? "Directory enumeration" : "NTFS MFT");
                    ShowScanFraction(slowCard ? -1 : 0.62);
                    ScanPath.Text = slowCard ? @"C:\Users\Sam\AppData\Local\Packages\Microsoft.WindowsStore" : "Reading the drive's index...";
                    if (scanCard == "scan-other") ScanPath.Text = @"N:\Projects\website\node_modules";
                    else if (scanCard == "scan-linux")
                    {
                        // "scan-linux": a Linux distro of WSL listing itself
                        ScanTitle.Text = @"Scanning \\wsl.localhost\Ubuntu-24.04";
                        _scanFileSystem = "WSL";
                        _scanModeShown = null;
                        ShowScanMode(WslScanner.Method);
                        ScanPath.Text = @"\\wsl.localhost\Ubuntu-24.04\home\sam\projects\api\node_modules";
                    }
                    // (the scan behind the card was made the same way: this is the drive being scanned again)
                    else if (slowCard) StatusLeft.Text = StatusLeft.Text.Replace("Fast scan in 2.8 s", "Standard scan in 41 s");
                    ScanFooter.Visibility = Visibility.Visible;
                    TrackScan("explore");
                    if (Arg("--demo") != null && _current == "explore" && (scanCard == "scan" || scanCard == "scan-slow"))
                    {
                        var sample = AppState.I.Tree;
                        if (!slowCard)
                        {
                            var live = new LiveScan(ScanSet.Canonical(new[] { sample.RootPath, @"D:\" }));
                            live.Parts[0].Ready = sample;
                            live.Parts[0].Volume = new VolumeInfo { Root = sample.RootPath, TotalBytes = sample.VolumeTotalBytes, FreeBytes = sample.VolumeFreeBytes };
                            var drive = live.Parts[1];
                            drive.Previous = sample;
                            drive.PreviousRoot = sample.FindByPath(@"C:\Users\Alex");
                            drive.Progress = new ScanProgress();
                            drive.Volume = new VolumeInfo { Root = drive.Path, TotalBytes = 500L << 30, FreeBytes = 128L << 30 };
                            sample = live.Snapshot(sample.Metric, sample.RecentDays, null, CancellationToken.None);
                            ScanTitle.Text = "Scanning 2 drives";
                            ScanPath.Text = "C: Ready    D: Scanning";
                        }
                        else
                        {
                            sample.LiveSession = new LiveScan(sample.Target);
                            sample.LiveSession.Parts[0].Progress = new ScanProgress();
                        }
                        AppState.I.SetTree(sample);
                        ScanFiles.Text = Format.Count(sample.Files[sample.Root]);
                        ScanDirs.Text = Format.Count(sample.Dirs[sample.Root]);
                        ScanBytes.Text = Format.Bytes(sample.Alloc[sample.Root]);
                        UpdateStatus();
                    }
                }
                if (Arg("--caret-test") != null) await CheckTextCarets(output);
                if (view == "delete" && Arg("--action") == "delete-check") await Cli.DeleteFilesPageCheck.Run(this, output);
                if (view == "settings" && Arg("--action") == "undo-history-check") await CheckUndoHistoryPaging(output);
                if (view == "copy" && Arg("--action") == "copy-check") await Cli.CopyPageCheck.Run(this, output);
                if (view == "copy" && _args.Contains("--demo") && Arg("--action") is "preview" or "sort-preview")
                {
                    var copy = GetView<CopyView>("copy");
                    copy.PreviewFiles();
                    if (Arg("--action") == "sort-preview")
                    {
                        copy.MoveMode.IsChecked = true;
                        copy.SortInto.Choices[4].IsChecked = true;
                    }
                }
                if (view == "delete" && Arg("--action") == "preview" && _args.Contains("--demo"))
                    GetView<DeleteFilesView>("delete").PreviewFiles();
                if (Arg("--action") == "progress-layout") await CheckProgressLayout(output);
                if (demo && view == "recover" && Arg("--action") == "filter-layout") await CheckFilterLayout(output);
                if (Arg("--action") == "menu-gaps") await CheckMenuGaps(output);
                if (Arg("--action") == "storage-check") await CompressionDialog.Check(this, output);
                if (Arg("--action") == "memory-card") await CheckMemoryCard(Path.GetDirectoryName(Path.GetFullPath(output)));
                int delay = int.TryParse(Arg("--delay"), out int d) ? d : 1500;
                await Task.Delay(delay);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                // --dialog-apply (with --dialog folder): the dialog's own Apply on that folder, the result pictured, then its
                // own Undo after the picture - and output.apply.txt says whether every file is back as it was
                var applyReport = new List<string>();
                string applyFolder = Arg("--dialog") == "folder" ? Arg("--dialog-target") : null;
                Func<string, List<string>> listing = f => Directory.GetFiles(f, "*", SearchOption.AllDirectories)
                    .Select(p => p.Substring(f.Length) + " " + new FileInfo(p).Length + " " + File.GetLastWriteTimeUtc(p).Ticks).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
                List<string> before = null;
                if (Arg("--dialog-apply") != null && OrganizeDialog.RenderDialog != null && applyFolder != null)
                {
                    before = listing(applyFolder);
                    applyReport.Add($"before: {before.Count} files");
                    applyReport.Add(await OrganizeDialog.RenderDialog.ApplyForRender());
                    var during = listing(applyFolder);
                    applyReport.Add($"after apply: {during.Count} files, {during.Except(before).Count()} in new places or with new names");
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                // --pick N: the first N rows of the page's list picked, as with Ctrl+click (the bar under it then says so)
                if (int.TryParse(Arg("--pick"), out int pickRows) && pickRows > 0 && GetView(view) is FrameworkElement listPage && listPage.FindName("List") is ListView pickList)
                {
                    for (int i = 0; i < pickRows && i < pickList.Items.Count; i++) pickList.SelectedItems.Add(pickList.Items[i]);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                // --sort NameColumn [--sort-twice]: a click on that column's header of the page's list (twice: the other way round)
                if (Arg("--sort") is string sortColumn && GetView(view) is FrameworkElement sortPage && sortPage.FindName(sortColumn) is GridViewColumn clicked && sortPage.FindName("List") is ListView sortList)
                {
                    ClickHeader(sortList, clicked);
                    if (Arg("--sort-twice") != null) ClickHeader(sortList, clicked);
                    await Task.Delay(400);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                // --press RenameBtn: a button of the page pressed, as a click does it (and what it opens pictured: Search's
                // and Largest files' Rename send their files to the Rename page)
                if (Arg("--press") is string press && GetView(view) is FrameworkElement pressPage && pressPage.FindName(press) is Button pressed && pressed.IsEnabled)
                {
                    pressed.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(delay);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                // --section appearance: the section of Settings on show
                if (Arg("--section") is string section && GetView(view) is SettingsView sections)
                {
                    sections.ShowCategory(section);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                if (demo && view == "settings" && Arg("--action") == "icon-check") await CheckIconThemes(output);
                // --type "words": typed into the page's search box (Settings, Apps & games, Largest files, Changes)
                if (Arg("--type") is string typed && Descendants<Controls.SearchBox>(GetView(view)).FirstOrDefault() is Controls.SearchBox typeBox)
                {
                    // --typing-times (Search, Largest files): a key at a time, timed - output.typing.txt
                    if (Arg("--typing-times") != null) File.WriteAllLines(output + ".typing.txt", await TypingTimes(view, typeBox, typed));
                    typeBox.Text = typed;
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                // --choose "Audio|Older than 3 years": each picked from the picker of the page that has it, as a click on the picker
                // and then on the choice does it - output.picker.txt says how each went and ends with PICKER PASSED
                if (Arg("--choose") is string choose)
                {
                    var went = new List<string>();
                    bool picked = true;
                    foreach (string want in choose.Split('|'))
                    {
                        bool passed = false;
                        var result = Descendants<Controls.Picker>(GetView(view)).Select(p => p.PickForTest(want, out passed)).FirstOrDefault(r => r != null);
                        went.Add(result ?? $"no picker of this page has \"{want}\"");
                        picked &= passed;
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    went.Add(picked ? "PICKER PASSED" : "PICKER FAILED");
                    File.WriteAllLines(output + ".picker.txt", went);
                    await Task.Delay(delay);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                string scrollTo = Arg("--scroll");   // the page scrolled to the heading or text named (to see a page's lower part)
                if (!string.IsNullOrEmpty(scrollTo) && GetView(view) is FrameworkElement page)
                {
                    ScrollToText(page, scrollTo);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                if (demo && view != "clean")   // Cleanup shows which actions need elevation in the current process.
                {
                    // the made-up drive as most people see the app: started as administrator
                    ShowAccessStatus(scanCard != "scan-slow");
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                if (GetView(view) is ExploreView cloudPage) await NamesPlaced(cloudPage);   // the cloud as it then stays
                var dpi = VisualTreeHelper.GetDpi(this);
                var rtb = new RenderTargetBitmap((int)(RootBorder.ActualWidth * dpi.DpiScaleX), (int)(RootBorder.ActualHeight * dpi.DpiScaleY),
                    96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                rtb.Render(RootBorder);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(output)) enc.Save(fs);
                if (demo && Arg("--section-check") != null) await CheckSections(GetView(view), output);
                if (Arg("--sidebar-test") != null) await CheckSidebar(output + ".sidebar");
                if (RenameView.RenderReport.Count > 0) File.WriteAllLines(output + ".rename.txt", RenameView.RenderReport);
                if (DrivesView.RenderReport.Count > 0) File.WriteAllLines(output + ".drives.txt", DrivesView.RenderReport);
                // --cover-test: after the picture, the chart on the whole screen for real - output.cover.txt says
                // whether the window covered its screen and came back where it was
                if (Arg("--cover-test") != null && GetView("explore") is ExploreView coverPage) File.WriteAllText(output + ".cover.txt", await CoverTest(coverPage));
                // --input-test: the charts worked with the real mouse and keyboard - output.input.txt says how it went
                if (Arg("--input-test") != null && GetView("explore") is ExploreView inputPage) File.WriteAllText(output + ".input.txt", await InputTest(inputPage, output));
                // --chart-times: how long each chart of the folder takes to show - output.charts.txt
                if (Arg("--chart-times") != null && GetView("explore") is ExploreView timedPage) File.WriteAllLines(output + ".charts.txt", await ChartTimes(timedPage));
                // --wheel-times: the wheel turned into the chart level by level and out again - output.wheel.txt
                if (Arg("--wheel-times") != null && GetView("explore") is ExploreView wheelPage) File.WriteAllLines(output + ".wheel.txt", await WheelTimes(wheelPage));
                if (before != null)
                {
                    applyReport.Add(await OrganizeDialog.RenderDialog.UndoForRender());
                    var back = listing(applyFolder);
                    bool same = back.SequenceEqual(before);
                    applyReport.Add(same ? "every file back as it was (name, folder, size, time)" : "NOT back as it was: " + string.Join("; ", back.Except(before).Concat(before.Except(back)).Take(10)));
                    // the folders the run made are removed again when empty
                    var dirsLeft = Directory.GetDirectories(applyFolder, "*", SearchOption.AllDirectories).Select(p => p.Substring(applyFolder.Length)).ToList();
                    applyReport.Add("folders now: " + (dirsLeft.Count == 0 ? "none" : string.Join(", ", dirsLeft)));
                    applyReport.Add(same ? "APPLY TEST PASSED" : "APPLY TEST FAILED");
                    File.WriteAllLines(output + ".apply.txt", applyReport);
                }
            }
            catch (Exception ex)
            {
                App.WriteCrash("render", ex);
                try { File.WriteAllText(output + ".error.txt", ex.ToString()); } catch { }
            }
            Application.Current.Shutdown();
        }
    }
}
