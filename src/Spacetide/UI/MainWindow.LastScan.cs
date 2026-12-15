using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    internal sealed class PreloadedScan
    {
        public ScanCache.Info Info;
        public FileTree Tree;
        public Exception Error;
        public int RecentDays;
    }

    internal static class StartupPreload
    {
        static Task<PreloadedScan> _task;

        public static bool IsPending => Volatile.Read(ref _task) != null;

        /// <summary>Starts discovering and loading the last saved scan in the background before MainWindow initializes.</summary>
        public static void Begin(int recentDays)
        {
            Volatile.Write(ref _task, Task.Run(() =>
            {
                var p = new PreloadedScan { RecentDays = recentDays };
                try
                {
                    p.Info = BackgroundTasks.LastSaved();
                    if (p.Info != null) p.Tree = ScanCache.Load(p.Info.File, recentDays);
                }
                catch (Exception ex)
                {
                    p.Error = ex;
                }
                return p;
            }));
        }

        public static Task<PreloadedScan> Take() => Interlocked.Exchange(ref _task, null);
    }

    // The main window: opening with the last scan, and bringing it up to date behind the page.
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ saved last scan

        WeakReference<FileTree> _savedTree;
        int _savedVersion;

        async Task OpenLastScanAtStartup()
        {
            _opening = OpenLastScan();
            await _opening;
            if (!IsClosed && _current == "home")
            {
                if (ViewHost.Content == null) ShowView("home");
                GetView<HomeView>("home").LoadInitialDrives();
            }
        }

        async Task OpenLastScan()
        {
            var preloadTask = StartupPreload.Take();
            if (preloadTask != null)
            {
                if (!preloadTask.IsCompleted) GetView("explore");   // build the page while the preloaded cache finishes unpacking
                var pre = await preloadTask;
                if (pre.Info != null)
                {
                    await OpenSavedScan(pre.Info, atStart: true, preloaded: pre.RecentDays == Settings.Current.RecentDays ? pre : null);
                    return;
                }
                if (pre.Error == null) return;
            }
            var info = BackgroundTasks.LastSaved();   // what was on screen last time
            if (info != null) await OpenSavedScan(info, atStart: true);
        }

        /// <summary>
        /// Opens a saved scan (the last one at start, or one picked on Overview).  At start it is then brought up to date
        /// behind the page, when the settings say so.
        /// </summary>
        public Task OpenSavedScan(ScanCache.Info info, bool atStart = false) => OpenSavedScan(info, atStart, preloaded: null);

        async Task OpenSavedScan(ScanCache.Info info, bool atStart, PreloadedScan preloaded)
        {
            if (info == null || BusyOverlay.Visibility == Visibility.Visible || (atStart && IsBusy)) return;
            int request = ++_locationRequest;
            string page = _current;
            using var indicator = atStart ? null : Loading.Begin(ViewHost.Content as DependencyObject ?? this, Words.Get("Opening saved scan results"), delayBar: true);
            using var busy = !atStart ? null : ShowBusy(page, "Opening your last scan of " + info.RootPath + "...");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            FileTree t = null;
            if (preloaded != null)
            {
                // The cache was already loaded during window startup; still ensure ExploreView exists before showing it.
                GetView("explore");
                if (preloaded.Error != null)
                {
                    App.WriteCrash("open saved scan", preloaded.Error);
                    if (preloaded.Error is InvalidDataException || preloaded.Error is EndOfStreamException)
                        try { File.Delete(info.File); } catch { }
                }
                else t = preloaded.Tree;
            }
            else
            {
                var loading = Task.Run(() => ScanCache.Load(info.File, Settings.Current.RecentDays));
                // the main thread is free while the file loads: make the page now (most of what the first showing costs)
                GetView("explore");
                try { t = await loading; }
                catch (Exception ex)
                {
                    App.WriteCrash("open saved scan", ex);
                    // only a file that is damaged goes: one held by another SpaceTide saving it, a PC short of memory for
                    // a big scan or a fault in this version leave it for the next start
                    if (ex is InvalidDataException || ex is EndOfStreamException)
                        try { File.Delete(info.File); } catch { }
                }
            }
            if (t == null || IsClosed || request != _locationRequest) return;
            if (page != _current)
            {
                AppState.I.Remember(t);
                RefreshOverview();
                return;
            }
            var metric = Settings.Current.LogicalSize ? SizeMetric.Logical : SizeMetric.OnDisk;
            if (t.Metric != metric) t.SortChildren(metric);
            string age = Format.Age(t.ScannedAt.ToUniversalTime().ToFileTimeUtc());

            // Show the saved results at once.  The overlay stays until the page has been drawn: the first drawing of a
            // large scan takes a moment, and a still window with no word of what it is doing looks hung.
            Mark("loaded");
            _savedTree = new WeakReference<FileTree>(t);
            _savedVersion = t.Version;
            AppState.I.SetTree(t);
            Mark("set");
            ShowSavedExplore(AppState.I.ExploreRoot);
            Mark("shown");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
            Mark("drawn");
            busy?.Dispose();
            _shownAfterMs = sw.ElapsedMilliseconds;
            if (atStart) StartWarmUp();

            bool viaChanges = t.FileId != null && t.JournalId != 0;
            bool viaFastScan = !viaChanges && FastScanOn && Format.ScanName(t.ScanMethod) == "Fast scan";
            // a scan that reaches into a Linux distro starts it: only when asked (F5), never by opening the app
            if (Wsl.Touches(t.Target)) viaChanges = viaFastScan = false;
#if TESTS
            if (FullUpdateForTest) { viaChanges = false; viaFastScan = true; }   // as with Fast scan on: the whole scan again
#endif
            // the saved scan tells the next Fast scan of this drive how much room it needs
            if ((t.ScanMethod ?? "").StartsWith("NTFS MFT", StringComparison.Ordinal) && !t.IsSet) Spacetide.Core.Scanning.NtfsMftScanner.Hint(t.VolumeRoot, t.Count, t.Names.Length);
            var mode = Settings.Current.UpdateAtStart;
#if TESTS
            if (FullUpdateForTest) mode = StartUpdate.Background;
#endif
            if (!atStart || mode == StartUpdate.Off || (!viaChanges && !viaFastScan))
            {
                // A scan an earlier version saved (two bytes a letter) is saved again in this format behind the page, so
                // the next start need not narrow its names: on a whole C: drive that took 90 ms and some 100 MB more. An
                // update at start saves the updated scan instead.
                if (t.SavedInOlderFormat)
                {
                    RememberScan(t);
                    TidyUpLater();
                }
                Toast($"Showing the scan of {t.RootPath} from {age}. Press F5 to refresh.");
                return;
            }
            if (mode == StartUpdate.Visible)
            {
                Rescan(full: !viaChanges && !(Settings.Current.JournalRefresh && (t.Mft != null || t.IsSet)));
                return;
            }
            await UpdateBehindThePage(t, age, sw, viaFastScan);
        }

#if TESTS
        /// <summary>--reopen-test --full: bring the saved scan up to date by scanning it all again, as Fast scan does.</summary>
        internal static bool FullUpdateForTest;
        /// <summary>When the steps of opening a scan happened (ms since the first), for --reopen-test.</summary>
        internal static readonly List<string> StartMarks = new List<string>();
        static readonly System.Diagnostics.Stopwatch StartClock = System.Diagnostics.Stopwatch.StartNew();
#endif
        [System.Diagnostics.Conditional("TESTS")]
        static void Mark(string what)
        {
#if TESTS
            StartMarks.Add($"{what} {StartClock.ElapsedMilliseconds:N0}");
#endif
        }

        /// <summary>Once the first page is drawn, the code of what has not been opened yet is compiled while the window
        /// is idle (<see cref="WarmUp"/>). Picture and timing runs leave it out, as they time first openings.</summary>
        void StartWarmUp()
        {
            if (!Settings.Disabled) WarmUp.Start(Dispatcher);
        }

        long _shownAfterMs;
        bool _quietUpdate;      // the shown scan is being brought up to date in the background
        FileTree _quietTree;
        CancellationTokenSource _quietCts;
        ScanProgress _quietProgress;
        bool _quietStopped;
        System.Windows.Threading.DispatcherTimer _updatingTimer;

        /// <summary>The "Updating" sign was clicked: what it is doing, how far it is, and a way to stop it.</summary>
        void Updating_Click(object sender, RoutedEventArgs e)
        {
            var t = AppState.I.Tree;
            UpdatingWhat.Text = t == null ? "" : $"Checking what changed on {t.RootPath}. You can explore your previous results while this runs.";
            ShowUpdatingProgress();
            UpdatingPopup.IsOpen = true;
            if (_updatingTimer == null)
            {
                _updatingTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _updatingTimer.Tick += (s, a) =>
                {
                    if (!UpdatingPopup.IsOpen || !_quietUpdate) { _updatingTimer.Stop(); UpdatingPopup.IsOpen = _quietUpdate && UpdatingPopup.IsOpen; return; }
                    ShowUpdatingProgress();
                };
            }
            _updatingTimer.Start();
        }

        readonly ProgressEstimate _refreshEstimate = new ProgressEstimate();

        void ShowUpdatingProgress()
        {
            var p = _quietProgress;
            if (p == null) return;
            double f = p.Fraction;
            UpdatingBar.IsIndeterminate = f < 0;
            UpdatingBar.Value = Math.Max(0, Math.Min(1, f));
            UpdatingPercent.Text = f < 0 ? "" : UpdatingBar.Value.ToString("P0");
            Loading.SetHeld(UpdatingBar, p.Pause?.Paused == true || _quietStopped);
            string time = _refreshEstimate.Update(f, Loading.GetHeld(UpdatingBar), p.Phase);
            if (time.Length > 0) UpdatingPercent.Text += " · " + time + " in this step";
            UpdatingDetail.Text = p.Drives.Length > 0 ? p.Drives : $"{p.Phase} ({Interlocked.Read(ref p.Files):N0} files so far)";
        }

        void StopUpdate_Click(object sender, RoutedEventArgs e)
        {
            UpdatingPopup.IsOpen = false;
            _quietStopped = true;
            _quietCts?.Cancel();
        }

        void NoUpdateAtStart_Click(object sender, RoutedEventArgs e)
        {
            UpdatingPopup.IsOpen = false;
            Settings.Current.UpdateAtStart = StartUpdate.Off;
            Settings.Current.Save();
            Toast(Words.Get("Startup refresh is off. Press F5 in scan results to refresh."));
        }

        Task _quietFinished = Task.CompletedTask;

        Task UpdateBehindThePage(FileTree t, string age, System.Diagnostics.Stopwatch sw, bool fastScan, ScanOptions manualOptions = null, bool scheduled = false) =>
            _quietFinished = RunSavedScanUpdate(t, age, sw, fastScan, manualOptions, scheduled);

        async Task RunSavedScanUpdate(FileTree t, string age, System.Diagnostics.Stopwatch sw, bool fastScan, ScanOptions manualOptions, bool scheduled)
        {
            using var turn = manualOptions == null ? ScheduleWork("home", "Check " + ScanSet.Label(t.Target), resource: WorkResource.LiveBrowser) : null;
            if (turn != null && (!await turn.Ready || !ReferenceEquals(t, AppState.I.Tree) || IsClosed)) return;
            _quietTree = t;
            NoStartupUpdate.Visibility = manualOptions == null ? Visibility.Visible : Visibility.Collapsed;
            _refreshing = true;                 // F5 waits until this is done
            _quietUpdate = true;
            UpdateStatus();
            int versionBefore = t.Version;
            var opts = manualOptions ?? Settings.Current.ScanOptionsFor(scheduled && !t.IsSet ? t.RootPath :
                fastScan && !string.IsNullOrEmpty(t.RequestedPath) ? t.RequestedPath : t.RootPath);
            if (manualOptions == null) opts.UseSavedDriveIndex = t.IsSet && Settings.Current.ReopenLastScan;
#if TESTS
            if (FullUpdateForTest) opts.UseSavedDriveIndex = false;
#endif
            if (string.Equals(t.RootPath, opts.Path, StringComparison.OrdinalIgnoreCase)) opts.LimitToFolder = true;
            opts.HistoryName = scheduled ? null : manualOptions == null ? "Background drive check" : "Check saved scan";
            using var run = scheduled ? new ScanHistory.BackgroundRun(ScanHistory.Scheduled, t.Target) : null;
            if (t.IsSet) opts.PreviousSet = t;
            opts.Background = true;   // the window stays first in line for the processor
            FileTree fresh = null;
            string unavailable = null;
            using var cts = _quietCts = new CancellationTokenSource();   // a scan the user starts stops this one
            _refreshEstimate.Reset();
            var progress = _quietProgress = new ScanProgress { Pause = new WorkPause() };
            if (manualOptions != null)
            {
                if (t.IsSet) progress.Live = CreateLiveScan(t.Target, trackFolders: false);
                BeginCheckFooter(t, progress, () => { _quietStopped = true; cts.Cancel(); });
            }
            else ShowToolActivity(GetView("home"), "home", "Checking " + ScanSet.Label(t.Target), () =>
            {
                _quietStopped = true;
                cts.Cancel();
            }, operation: "saved-check", pause: progress.Pause);
            _quietStopped = false;
            try
            {
                // Paint the saved results and their progress card before starting the per-drive checks.
                if (manualOptions != null && t.IsSet)
                    await Dispatcher.Yield(DispatcherPriority.Loaded);
                fresh = await Task.Run(() =>
                {
                    if (!fastScan) return ScanEngine.Refresh(t, opts, progress, cts.Token, out _);
                    bool tryFastRefresh = t.Mft != null;
#if TESTS
                    if (FullUpdateForTest) tryFastRefresh = false;
#endif
                    if (opts.KeepRefreshState && !t.IsSet && (tryFastRefresh ||
                        ((manualOptions != null || scheduled) && t.FileId != null && t.JournalId != 0 && (opts.Method == ScanMethod.Enumerate || !FastScanOn))))
                    {
                        var updated = ScanEngine.Refresh(t, opts, progress, cts.Token, out _);
                        if (updated != null) return updated;
                    }
                    cts.Token.ThrowIfCancellationRequested();
                    return ScanEngine.Scan(opts, progress, cts.Token);
                }, cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (ScanUnavailableException ex) { unavailable = ex.Message; }
            catch (Exception ex) { App.WriteCrash("refresh saved scan", ex); }
            if (run != null)
            {
                string result = cts.IsCancellationRequested ? "Stopped" : unavailable != null ? "Unavailable" :
                    fresh == null ? "Failed" : fresh.MissingParts.Length > 0 ? "Partial" : "Completed";
                await run.FinishAsync(result, fresh != null ? ScanHistory.Summary(fresh) : unavailable ?? progress.Phase);
            }
            EndCheckFooter(progress);
            if (manualOptions == null) ShowToolActivity(GetView("home"), "home", null, operation: "saved-check");
            Mark("rescanned");
            // never replace the scan under a running operation (a delete in progress keeps its overlay up)
            while (HoldingResults && ReferenceEquals(AppState.I.Tree, t)) await Task.Delay(200);
            if (!ReferenceEquals(_quietCts, cts)) return;
            _quietCts = null;
            _quietTree = null;
            if (cts.IsCancellationRequested) fresh = null;
            sw.Stop();
            _refreshing = false;
            _quietUpdate = false;
            if (scheduled && ReferenceEquals(fresh, t) && t.Version == versionBefore) t.ScannedAt = DateTime.Now;
            if (fresh != null && t.Version == versionBefore && (scheduled || manualOptions != null || !ReferenceEquals(fresh, t)))
                QueueScanHistory(fresh, progress.Live);
            if (manualOptions == null && fresh?.MissingParts.Length > 0 && t.MissingParts.Length == 0)
            {
                unavailable = "Could not check " + string.Join(", ", fresh.MissingParts) + ".";
                fresh = null;   // completed locations have their own history; keep the complete group on screen
            }
            if (AppState.I.IsScanning || !ReferenceEquals(AppState.I.Tree, t))
            {
                if (!AppState.I.IsScanning && fresh?.IsSet == true && t.Version == versionBefore)
                {
                    AppState.I.Remember(fresh);
                    RememberScan(fresh);
                    if (_current == "home") (GetView("home") as HomeView)?.RefreshDriveCards();
                }
                UpdateStatus();                 // the user already started something else
                return;
            }
            if (fresh == null)
            {
                UpdateStatus();
                Toast(unavailable != null ? $"{unavailable} Showing your results from {age}."
                    : _quietStopped ? $"Refresh stopped. Showing the scan of {t.RootPath} from {age}. Press F5 to try again."
                    : manualOptions != null ? $"Could not verify this scan. Showing your results from {age}."
                    : $"Showing the scan of {t.RootPath} from {age}. Press F5 to refresh.");
                return;
            }
            if (t.Version != versionBefore)
            {
                // An action edited the shown tree while the drive was being checked.
                UpdateStatus();
                return;
            }
            if (ReferenceEquals(fresh, t))
            {
                t.FromCache = false;            // checked against Windows' record of changes just now
                UpdateStatus();
                RememberScan(t);                // keeps the position that was just checked
                Toast($"Windows change journal checked in {Format.Duration(sw.Elapsed)}. No changes in {t.RootPath}");
                return;
            }
            fresh.FromCache = false;
            string folder = AppState.I.Folder >= 0 && AppState.I.Folder < t.Count ? t.GetPath(AppState.I.Folder) : null;
            string selected = AppState.I.Selected >= 0 && AppState.I.Selected < t.Count ? t.GetPath(AppState.I.Selected) : null;
            var metric = Settings.Current.LogicalSize ? SizeMetric.Logical : SizeMetric.OnDisk;
            if (fresh.Metric != metric) fresh.SortChildren(metric);
            AppState.I.SetTree(fresh, folder, selected);
            Mark("fresh set");

            (GetView(_current) as IActivatable)?.Activated();
            RememberScan(fresh);
            (GetView("home") as HomeView)?.Refresh();
            TidyUpLater();
            Toast(manualOptions != null
                ? $"{ScanSet.Label(fresh.Target)} checked in {Format.Duration(sw.Elapsed)} (" +
                  (fresh.IsSet ? "each drive checked with its available scan method" : fresh.LastRefreshElapsed.HasValue ? "Windows change journal" : "full scan") + ")" + MissingNote(fresh)
                : fresh.IsSet
                ? $"Scanned again in {Format.Duration(fresh.Elapsed)}" + MissingNote(fresh)
                : fresh.LastRefreshElapsed.HasValue
                ? $"{fresh.RootPath} checked against the Windows change journal in {Format.Duration(sw.Elapsed)}"
                : fastScan
                ? (fresh.FastScanFailed
                    ? $"Updated in {Format.Duration(fresh.Elapsed)} using a standard scan. Fast scan could not read this drive."
                    : $"Updated with Fast scan in {Format.Duration(fresh.Elapsed)}")
                : $"{fresh.RootPath} updated in {Format.Duration(sw.Elapsed)}" + FolderCheckNote(fresh.RefreshFolders));
        }

        internal void RememberToolScan(FileTree tree, bool save)
        {
            var trees = AppState.I.Trees;
            // A folder scan must not evict a scan of its entire drive.
            if (trees.TryGetValue(tree.Target, out var previous) &&
                (previous.ScannedAt > tree.ScannedAt || tree.MissingParts.Length > 0 && previous.MissingParts.Length == 0)) return;
            trees[tree.Target] = tree;
            if (save) RememberScan(tree, trackOpen: false);
        }

        void RememberScan(FileTree tree, bool trackOpen = true)
        {
            if (Settings.Disabled || !Settings.Current.ReopenLastScan) return;
            if (trackOpen)
            {
                _savedTree = new WeakReference<FileTree>(tree);
                _savedVersion = tree.Version;
            }
            // one save at a time, in the order they were asked for
            var before = _saving;
            // On large drives, finish the history walk before the cache builds its name table.
            // This also leaves the history writer's buffers free for the saved scan.
            if (tree.Count >= 2_000_000)
            {
                lock (_historyLock) before = before == null ? _historyWrites : Task.WhenAll(before, _historyWrites);
            }
            _saving = Task.Run(() =>
            {
                try
                {
                    try { before?.Wait(); } catch { }
                    before = null;   // not a chain of every scan saved so far, held by the tasks that saved them
                    ScanCache.TrySave(tree);
                }
                finally
                {
                    tree = null;     // release the saved tree once written so the completed Task closure cannot pin it
                }
            });
        }

        Task _saving;   // the save of the scan that is still being written, if any

        bool OpenScanNeedsSave(FileTree tree)
        {
            if (tree == null || !Settings.Current.ReopenLastScan) return false;
            if (_savedTree != null && _savedTree.TryGetTarget(out var saved) && ReferenceEquals(tree, saved) && tree.Version == _savedVersion) return false;
            return !AppState.I.Trees.TryGetValue(tree.Target, out var newer) || newer.MissingParts.Length != 0 || newer.ScannedAt <= tree.ScannedAt;
        }

        /// <summary>On exit, save in-session changes (deletions) so the reopened scan matches the disk.</summary>
        void SaveScanOnExit()
        {
            // A save that is still being written is finished first: the program must not end in the middle of it.
            if (_saving != null && !_saving.IsCompleted) Hide();   // the window goes at once; only the process lingers
            try { _saving?.Wait(15000); } catch { }
            var t = AppState.I.Tree;
            if (Settings.Disabled || AppState.I.IsScanning || !OpenScanNeedsSave(t)) return;
            Hide();
            ScanCache.TrySave(t);
        }
    }
}
