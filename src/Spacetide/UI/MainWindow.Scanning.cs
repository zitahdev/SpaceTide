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
    // The main window: scanning, refreshing, and the overlays shown meanwhile.
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ scanning

        /// <summary>Rescans what is currently shown and returns to the same folder and selection.</summary>
        bool _refreshing;
        bool _choosingRefresh;
        TaskCompletionSource<bool> _foregroundFinished;
        string _lastRefresh = "";

        /// <summary>True while a scan, refresh or modal operation is using the current results.</summary>
        public bool IsBusy => _refreshing || AppState.I.IsScanning || HoldingResults;

        /// <summary>
        /// Brings the scan up to date.  When Windows' change journal still covers everything since the scan, only the
        /// folders that changed are listed again (typically well under a second); otherwise - or with
        /// <paramref name="full"/> - the whole root is scanned again.  Returns to the same folder and selection.
        /// </summary>
        public async void Rescan(bool full = false) => await RescanAsync(full, interactive: true);

        internal async void RefreshAfterFileChanges()
        {
            string target = AppState.I.Tree?.Target;
            if (_foregroundFinished != null) await _foregroundFinished.Task;
            if (_quietUpdate) await _quietFinished;
            var current = AppState.I.Tree;
            if (!IsClosed && current != null && (current.Target == target || current.RequestedPath == target))
                await RescanAsync();
        }

        async Task RescanAsync(bool full = false, bool interactive = false)
        {
            if (_choosingRefresh) return;
            var t = AppState.I.Tree;
            if (AppState.I.IsScanning || _refreshing)
            {
                if (interactive) await InterruptForRefresh(full);
                return;
            }
            if (t == null) return;
            string folder = AppState.I.Folder >= 0 && AppState.I.Folder < t.Count ? t.GetPath(AppState.I.Folder) : null;
            string selected = AppState.I.Selected >= 0 && AppState.I.Selected < t.Count ? t.GetPath(AppState.I.Selected) : null;
            int scope = _current == "explore" ? AppState.I.ExploreRoot
                : _current == "changes" && interactive ? AppState.I.Folder : t.Root;
            if (scope != t.Root)
            {
                await StartScanAsync(t.GetPath(scope), ScanMethod.Auto, folder, selected,
                    forceFull: full, resultView: _current);
                return;
            }
            if (!full && Settings.Current.JournalRefresh && await RefreshAsync()) return;
            if (AppState.I.IsScanning || !ReferenceEquals(AppState.I.Tree, t)) return;
            string why = full ? null : !Settings.Current.JournalRefresh ? Words.Get("change-journal refresh is switched off")
                : _lastRefresh.StartsWith("declined: ") ? _lastRefresh.Substring(10)
                : !t.IsSet ? Words.Get("no usable change journal for this scan") : null;
            // Always the scan root: rescanning only the current folder would silently shrink the view.
            await StartScanAsync(t.Target, ScanMethod.Auto, folder, selected, forceFull: full || why != null, fullScanReason: why);
        }

        async Task InterruptForRefresh(bool full)
        {
            var state = AppState.I;
            var tree = state.Tree;
            var page = _current;
            string target = (page == "explore" ? state.BrowseTarget : page == "changes" ? state.FolderTarget : tree?.Target)
                ?? ActiveScan?.Target ?? _quietTree?.Target;
            if (target == null) return;
            string folder = tree != null && state.Folder >= 0 ? tree.GetPath(state.Folder) : null;
            string selected = tree != null && state.Selected >= 0 ? tree.GetPath(state.Selected) : null;
            var foreground = _foregroundFinished;
            var quiet = _quietFinished;
            int request = _locationRequest;
            bool superseded() => IsClosed || request != _locationRequest ||
                (_foregroundFinished != null && _foregroundFinished != foreground) || _quietFinished != quiet;
            _choosingRefresh = true;
            try
            {
                string action = full ? Words.Get("Stop and rescan") : Words.Get("Stop and refresh");
                int choice = Dialogs.Choose(this, Words.Get("Scan in progress"),
                    $"Restart the scan of {ScanSet.Label(target)}, or choose fewer locations to skip a slow drive. " +
                    "Stopping ends this run and leaves any previous results available.",
                    new[] { action, Words.Get("Choose locations…"), Words.Get("Stop scan"), Words.Get("Keep scanning") }, dismissWhen: foreground?.Task ?? quiet);
                if (choice < 0 || superseded()) return;
                if (choice == 1)
                {
                    string picked = await ScanSetDialog.AskAsync(this, target);
                    if (picked == null || superseded()) return;
                    if (!string.Equals(picked, target, StringComparison.OrdinalIgnoreCase)) { folder = null; selected = null; }
                    target = picked;
                }
                if (foreground != null && foreground == _foregroundFinished)
                    CancelScan_Click(this, null);
                if (_quietUpdate)
                {
                    _quietStopped = true;
                    _quietCts?.Cancel();
                }
                if (ScanFooter.IsVisible) ScanTitle.Text = Words.Get("Stopping scan…");
                if (foreground != null) await foreground.Task;
                await quiet;
                if (choice == 2 || superseded()) return;
            }
            finally { _choosingRefresh = false; }

            await StartScanAsync(target, restoreFolder: folder ?? target, restoreSelection: selected,
                forceFull: full || !Settings.Current.JournalRefresh, resultView: page);
        }

        /// <summary>Refreshes the shown scan from the change journal (a standard scan: the changed folders are listed
        /// again; a Fast scan: the changed index records are read again).  False when that was not possible and a
        /// full scan is needed.</summary>
        internal async Task<bool> RefreshAsync()
        {
            var t = AppState.I.Tree;
            _lastRefresh = "not possible";
            // a standard scan with a place in Windows' record of changes, or a Fast scan that kept what a refresh needs
            bool refreshable = t != null && (t.Mft != null || (t.FileId != null && t.JournalId != 0));
            if (!refreshable || _refreshing || AppState.I.IsScanning) return false;
            using var turn = ScheduleWork(_current, "Refresh " + ScanSet.Label(t.Target), resource: WorkResource.LiveBrowser);
            if (!await turn.Ready || IsClosed || !ReferenceEquals(AppState.I.Tree, t)) return true;
            _refreshing = true;
            var finished = _foregroundFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            BackgroundTasks.YieldToUser();   // F5 goes first; a check of another scan running without the window waits
            using var cts = new CancellationTokenSource();
            int version = t.Version;
            var progress = new ScanProgress();
            BeginCheckFooter(t, progress, cts.Cancel, journal: true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var opts = Settings.Current.ScanOptionsFor(t.RootPath);
            opts.HistoryName = "Scan refresh";
            FileTree fresh = null;
            string why = null;
            string unavailable = null;
            bool cancelled = false;
            try
            {
                fresh = await Task.Run(() =>
                {
                    var r = ScanEngine.Refresh(t, opts, progress, cts.Token, out string w);
                    why = w;
                    return r;
                });
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (ScanUnavailableException ex) { unavailable = ex.Message; }
            catch (Exception ex) { App.WriteCrash("refresh", ex); }
            sw.Stop();
            while (HoldingResults && !cts.IsCancellationRequested) await Task.Delay(100);
            EndCheckFooter(progress);
            _refreshing = false;
            _foregroundFinished = null;
            finished.SetResult(true);
            if (unavailable != null)
            {
                _lastRefresh = "unavailable";
                Toast(unavailable);
                return true;
            }
            if (cancelled || cts.IsCancellationRequested || t.Version != version)
            {
                _lastRefresh = "stopped";
                if (cts.IsCancellationRequested) Toast(Words.Get("Change-journal check stopped"));
                return true;
            }
            if (fresh == null || !ReferenceEquals(AppState.I.Tree, t))
            {
                _lastRefresh = "declined: " + (why ?? "unknown");
                return false;
            }
            fresh.FromCache = false;
            string work = fresh.Mft != null ? $", {fresh.Mft.LastRead.Length:N0} index records reread"
                : ReferenceEquals(fresh, t) ? "" : FolderCheckNote(fresh.RefreshFolders);
            if (ReferenceEquals(fresh, t))
            {
                UpdateStatus();
                _lastRefresh = "no changes";
                Toast($"F5 refresh: Windows change journal checked in {Format.Duration(sw.Elapsed)}{work}. No changes in {fresh.RootPath}");
            }
            else
            {
                string folder = t.GetPath(AppState.I.Folder);
                string selected = AppState.I.Selected >= 0 ? t.GetPath(AppState.I.Selected) : null;
                AppState.I.SetTree(fresh, folder, selected);

                (GetView(_current) as IActivatable)?.Activated(); // pages that only look at the scan when opened
                _lastRefresh = "updated: " + fresh.RefreshNote;
                Toast($"F5 refresh: {fresh.RootPath} updated from the Windows change journal in {Format.Duration(sw.Elapsed)}{work}");
            }
            RememberScan(fresh);
            TidyUpLater(fresh);
            if (_views.TryGetValue("home", out var home)) ((HomeView)home).Refresh();
            return true;
        }

        static string FolderCheckNote(int count) => count == 0 ? "" :
            $", {count:N0} {(count == 1 ? "folder" : "folders")} flagged for recheck";

        public async void StartScan(string path, ScanMethod method = ScanMethod.Auto, string restoreFolder = null, string restoreSelection = null) =>
            await StartRequestedScan(path, method, restoreFolder, restoreSelection);

        /// <summary>Where the time between "scan asked for" and "results on screen" went, last time (for the timing hook).</summary>
        string _scanTimings = "";

        internal async void OpenThisPc()
        {
            int request = ++_locationRequest;
            string all;
            using (Loading.Begin(ViewHost.Content as DependencyObject ?? this, Words.Get("Reading available drives"), delayBar: true))
                all = await Task.Run(() => ScanSet.Canonical(ScanSet.LocalDrives().Select(d => d.Root)));
            if (IsClosed || request != _locationRequest) return;
            if (all.Length > 0) await OpenLocations("explore", all);
            else Toast(Words.Get("No local drives are ready"));
        }

        internal async void ChooseLocations(string view, string initial, bool sharedFolder = false)
        {
            string target = await ScanSetDialog.AskAsync(this, initial, LocationUse.Browse, canOpen: path =>
                AvailableTree(view, path, sharedFolder) != null || ActiveScan != null && (ActiveScan.Target == path || ActiveScan.For(path) != null));
            if (target != null) await OpenLocations(view, target, sharedFolder);
        }

        int _locationRequest;
        CancellationTokenSource _switchRead;
        FileTree _beforeSwitch;
        string _beforeSwitchScope;
        static bool CanBrowseFolder(string view) => view == "explore" || view == "search" || view == "files" || view == "types";

        internal static FileTree AvailableTree(string view, string target, bool sharedFolder = false)
        {
            bool Covers(FileTree tree)
            {
                if (tree == null) return false;
                if (string.Equals(tree.Target, target, StringComparison.OrdinalIgnoreCase)) return tree.MissingParts.Length == 0;
                int node = sharedFolder || CanBrowseFolder(view) ? tree.FindByPath(target) : -1;
                return node >= 0 && tree.IsDir(node) && tree.IsAlive(node);
            }
            var state = AppState.I;
            var current = state.Tree;
            if (state.Trees.TryGetValue(target, out var exact) && exact.MissingParts.Length == 0 &&
                string.Equals(exact.Target, target, StringComparison.OrdinalIgnoreCase) &&
                (current == null || exact.ScannedAt >= current.ScannedAt)) return exact;
            return Covers(current) ? current : state.Trees.Values.Where(Covers).OrderByDescending(tree => tree.ScannedAt).FirstOrDefault();
        }

        internal static Dictionary<string, FileTree> RefreshDriveBaselines()
        {
            var baselines = new Dictionary<string, FileTree>(StringComparer.OrdinalIgnoreCase);
            foreach (var prior in AppState.I.Trees.Values.OrderBy(t => t.ScannedAt))
            {
                if (prior.Mft != null) baselines[prior.VolumeRoot] = prior;
                if (prior.RefreshDrives != null && prior.Version == prior.RefreshDrivesVersion)
                    foreach (var drive in prior.RefreshDrives) baselines[drive.Key] = drive.Value;
            }
            return baselines;
        }

        internal async Task OpenLocations(string view, string target, bool sharedFolder = false)
        {
            int request = ++_locationRequest;
            _switchRead?.Cancel();
            var scan = ActiveScan;
            bool canBrowseFolder = sharedFolder || CanBrowseFolder(view);
            if (scan != null && _scanCts?.IsCancellationRequested != true)
            {
                var part = scan.For(target);
                if (_liveTree != null && (string.Equals(target, scan.Target, StringComparison.OrdinalIgnoreCase) ||
                    (canBrowseFolder && (view != "changes" || part?.Ready == null) && _liveTree.FindByPath(target) >= 0)))
                {
                    if (AppState.I.Tree != _liveTree) AppState.I.SetTree(_liveTree);
                    ShowScanLocation(view, _liveTree, target, sharedFolder: sharedFolder);
                    return;
                }
                if (part?.Ready != null)
                {
                    // The combined scan may still be copying this drive. Pages that can edit a scan get their own tree.
                    var source = part.Ready;
                    string page = _current;
                    using var loading = Loading.Begin(ViewHost.Content as DependencyObject ?? this, Words.Get("Opening scan results"), delayBar: true);
                    var scope = await Task.Run(() =>
                    {
                        int root = source.FindByPath(target);
                        return root >= 0 && source.IsDir(root) ? FileTree.FolderFromScan(source, root, target) : null;
                    });
                    if (request != _locationRequest || page != _current || IsClosed) return;
                    if (ActiveScan != scan && ActiveScan != null) return;
                    if (ActiveScan != scan && canBrowseFolder)
                    {
                        var finished = AppState.I.Tree;
                        if (finished != null && finished.FindByPath(target) >= 0)
                        {
                            ShowScanLocation(view, finished, target, sharedFolder: sharedFolder);
                            return;
                        }
                    }
                    if (scope != null)
                    {
                        scope.Elapsed = source.Elapsed;
                        if (scan.Parts.Length > 1) scope.ScannedAt = scan.SetStarted;
                        AppState.I.SetTree(scope);
                        ShowScanLocation(view, scope, target, sharedFolder: sharedFolder);
                        return;
                    }
                }
                if (view == "explore" && BrowseLocation(target)) return;
                if (canBrowseFolder && part != null && _liveTree != null && _liveTree.FindByPath(target) < 0)
                {
                    if (AppState.I.Tree != _liveTree) AppState.I.SetTree(_liveTree);
                    _browseLive = true;
                    ShowView(view);
                    using var loading = Loading.Begin(ViewHost.Content as DependencyObject ?? this, "Opening " + target, delayBar: true);
                    var read = RequestLiveFolder(target);
                    if (_foregroundFinished != null) await Task.WhenAny(read, _foregroundFinished.Task);
                    else await read;
                    if (request != _locationRequest || IsClosed || _current != view ||
                        !string.Equals(scan.PreferredPath, target, StringComparison.OrdinalIgnoreCase)) return;
                    var current = AppState.I.Tree;
                    if ((current?.FindByPath(target) ?? -1) >= 0) ShowScanLocation(view, current, target, sharedFolder: sharedFolder);
                    else Toast("Could not open " + target);
                    return;
                }
            }
            var t = AppState.I.Tree;
            var available = AvailableTree(view, target, sharedFolder);
            if (available != null)
            {
                if (available != t) AppState.I.SetTree(available);
                ShowScanLocation(view, available, target, sharedFolder: sharedFolder);
                return;
            }
            if (view == "explore" && !IsBusy && Settings.Current.ReopenLastScan)
            {
                string page = _current;
                using var loading = Loading.Begin(ViewHost.Content as DependencyObject ?? this, Words.Get("Opening saved scan results"), delayBar: true);
                var options = Settings.Current.ScanOptionsFor(target);
                var saved = await Task.Run(() => ScanCache.LoadComplete(target, options.Metric, options.RecentDays));
                if (IsClosed || request != _locationRequest || page != _current || IsBusy) return;
                available = AvailableTree(view, target, sharedFolder) ?? saved;
                if (available != null)
                {
                    if (available != AppState.I.Tree) AppState.I.SetTree(available);
                    ShowScanLocation(view, available, target, sharedFolder: sharedFolder);
                    return;
                }
            }
            // A picker request for a different drive supersedes the running scan only if no results cover it.
            LiveScan switching = null;
            if (_foregroundFinished != null && !_oneAtATime)
            {
                var finished = _foregroundFinished.Task;
                using var loading = Loading.Begin(ViewHost.Content as DependencyObject ?? this, Words.Get("Switching scan location"), delayBar: true);
                if (t?.LiveSession == null)
                {
                    _beforeSwitch = t;
                    _beforeSwitchScope = t?.GetPath(AppState.I.ExploreRoot);
                }
                switching = CreateLiveScan(target);
                var metric = t?.Metric ?? SizeMetric.OnDisk;
                int days = t?.RecentDays ?? 30;
                var pending = switching.Snapshot(metric, days, null, CancellationToken.None, shell: true);
                AppState.I.SetTree(pending);
                ShowScanLocation(view, pending, target, sharedFolder: sharedFolder);
                ScanTitle.Text = "Switching scan to " + ScanSet.Label(target);
                CancelScan_Click(this, null);
                if (!finished.IsCompleted && switching.Parts.Length == 1)
                {
                    using var cancel = _switchRead = new CancellationTokenSource();
                    var token = cancel.Token;
                    async Task ShowWhileStopping()
                    {
                        try
                        {
                            var tree = await Task.Run(() => switching.Snapshot(metric, days, target, token), token);
                            if (token.IsCancellationRequested || request != _locationRequest || IsClosed || AppState.I.Tree != pending) return;
                            AppState.I.SetTree(tree);
                            (GetView(_current) as IActivatable)?.Activated();
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) { App.WriteCrash("switching folder", ex); }
                    }
                    await Task.WhenAny(ShowWhileStopping(), finished);
                    if (_switchRead == cancel) _switchRead = null;
                    cancel.Cancel();
                }
                await finished;
                if (IsClosed || request != _locationRequest) return;
            }
            await StartScanAsync(target, forceFull: t?.MissingParts.Length > 0 && string.Equals(t.Target, target, StringComparison.OrdinalIgnoreCase),
                resultView: view, switching: switching, sharedFolder: sharedFolder);
        }

        void ShowScanLocation(string view, FileTree tree, string target, bool chooseRoot = true, bool sharedFolder = false)
        {
            _browseLive = tree.LiveSession != null || _scanCts != null && !_scanCts.IsCancellationRequested && tree == _liveTree;
            if (_browseLive && tree.LiveSession == null) ActiveScan.PreferredPath = ActiveScan.For(target) == null ? null : target;
            view ??= "explore";
            int node = tree.FindByPath(target);
            if (node < 0) node = tree.Root;
            if (chooseRoot && (sharedFolder || CanBrowseFolder(view))) AppState.I.OpenExploreLocation(node);
            if (view == "explore" && !chooseRoot) { AppState.I.Navigate(node); AppState.I.Select(node); }
            else (GetView(view) as IFolderTarget)?.SetFolder(node);
            ShowView(view);
            if (view == "explore" && ViewHost.Content is ExploreView explore) explore.ExpandCurrentFolder();
        }

        // A single explicit path is known after the settings, permissions and instance checks.
        // Start its normal foreground job while WPF loads the theme and constructs the window.
        // Sets wait for the window so their per-location history hooks are attached first.
        internal sealed class OpeningScan
        {
            internal readonly ScanOptions Options;
            internal readonly ScanProgress Progress;
            internal readonly CancellationTokenSource Stop = new CancellationTokenSource();
            internal readonly Task<FileTree> Scan;
            internal Task FirstLayout;
            internal readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

            internal OpeningScan(string path)
            {
                ScanEngine.DeferTidyUp = true;
                Options = Settings.Current.ScanOptionsFor(path);
                Options.UseSavedDriveIndex = Settings.Current.ReopenLastScan;
                Progress = new ScanProgress { Live = new LiveScan(path), Pause = new WorkPause() };
                Scan = Task.Run(() => ScanEngine.Scan(Options, Progress, Stop.Token));
            }
        }

        internal OpeningScan Opening;

        // A small folder may already be complete before Loaded. Show its tree once, with
        // no temporary scan shell, progress timer or redundant directory enumeration.
        internal async Task ShowFinishedScan(OpeningScan opening)
        {
            var tree = await opening.Scan;
            opening.Stop.Dispose();
            opening.Progress.Live.Clear();
            // Release cold enumeration and startup pages before laying out the chart.
            tree.TrimWorkingSet();
            TrimWorkingSet();
            QueueScanHistory(tree);
            AppState.I.SetTree(tree);
            ShowScanLocation("explore", tree, opening.Options.Path);
            string reason = opening.Options.Method == ScanMethod.Enumerate ? "Fast scan is switched off" : null;
            Toast($"Scanned {tree.Files[tree.Root]:N0} files in {Format.Duration(tree.Elapsed)}" +
                ScanKindNote(tree, reason) + MissingNote(tree));
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (IsClosed || !ReferenceEquals(AppState.I.Tree, tree)) return;
            RememberScan(tree);
            await TidyAfterSave(false);
        }

        async Task StartScanAsync(string path, ScanMethod method = ScanMethod.Auto, string restoreFolder = null, string restoreSelection = null, bool forceFull = false, string resultView = null, string fullScanReason = null, LiveScan switching = null, bool sharedFolder = false, OpeningScan opening = null)
        {
            if (AppState.I.IsScanning && !_oneAtATime)
            {
                await OpenLocations(resultView ?? "explore", path, sharedFolder);
                return;
            }
            if (_refreshing && !_quietUpdate && !_oneAtATime) return;
            if (_quietUpdate && !_oneAtATime) _quietCts?.Cancel();
            string requestedFrom = _current;
            int locationRequest = _locationRequest;
            string scanPage = resultView ?? (restoreFolder == null ? "explore" : requestedFrom);
            using var turn = ScheduleWork(scanPage, "Scan " + ScanSet.Label(path), operation: ScanSet.Canonical(path), resource: WorkResource.LiveBrowser);
            bool queued = turn.Waiting;
            if (!await turn.Ready || IsClosed) return;
            bool openResults = !HoldingResults && (!queued || (_current == requestedFrom && _locationRequest == locationRequest));
            ScanError.Visibility = Visibility.Collapsed;
            var clock = opening?.Clock ?? System.Diagnostics.Stopwatch.StartNew();
            BackgroundTasks.YieldToUser();   // and so does a check of another scan running without the window
            var opts = opening?.Options ?? Settings.Current.ScanOptionsFor(path, method == ScanMethod.Auto ? (ScanMethod?)null : method);
            if (opening == null)
            {
                opts.UseSavedDriveIndex = !forceFull && method == ScanMethod.Auto && Settings.Current.ReopenLastScan;
                opts.LimitToFolder = resultView == "changes" || resultView == "clean" || (resultView == "explore" && restoreFolder != null) ||
                    (restoreFolder != null && string.Equals(AppState.I.Tree?.RootPath, path, StringComparison.OrdinalIgnoreCase));
            }
            FileTree previous = null;
            if (!forceFull && method == ScanMethod.Auto)
            {
                string target = ScanSet.Canonical(path);
                if (!_quietUpdate && ScanSet.IsSet(target) && opts.KeepRefreshState)
                {
                    // Changing the selected drives need not force another full read of a slow disk.
                    // ScanGroup validates the journal and volume before reusing these records.
                    opts.PreviousDrives = RefreshDriveBaselines();
                }
                previous = AppState.I.Trees.Values.FirstOrDefault(t =>
                    string.Equals(opts.LimitToFolder || string.IsNullOrEmpty(t.RequestedPath) ? t.Target : t.RequestedPath, target, StringComparison.OrdinalIgnoreCase));
            }
            if (previous != null && openResults)
            {
                bool checking = _quietUpdate && ReferenceEquals(previous, _quietTree);
                if (!ReferenceEquals(previous, AppState.I.Tree)) AppState.I.SetTree(previous, restoreFolder, restoreSelection, path);
                if (restoreFolder == null) ShowScanLocation(resultView, previous, path, sharedFolder: sharedFolder);
                else if (resultView != null && _current != resultView) ShowView(resultView);
                if (checking) return;
                _quietCts?.Cancel();
                string age = Format.Age(previous.ScannedAt.ToUniversalTime().ToFileTimeUtc());
                await UpdateBehindThePage(previous, age, clock, fastScan: true, manualOptions: opts);
                return;
            }
            _quietCts?.Cancel();
            _checkCancel = null;
            AppState.I.IsScanning = true;
            var finished = _foregroundFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _scanCts = opening?.Stop ?? new CancellationTokenSource();
            var displayed = AppState.I.Tree;
            var original = displayed?.LiveSession == null ? displayed : _beforeSwitch;
            string originalScope = original == displayed ? original?.GetPath(AppState.I.ExploreRoot) : _beforeSwitchScope;
            _beforeSwitch = original;
            _beforeSwitchScope = originalScope;
            string originalFolder = original == displayed ? original?.GetPath(AppState.I.Folder) : originalScope;
            string originalSelection = original == displayed ? original?.GetPath(AppState.I.Selected) : originalFolder;
            int originalVersion = original?.Version ?? 0;
            string originalPage = _current;
            _progress = opening?.Progress ?? new ScanProgress { Live = switching ?? CreateLiveScan(path), Pause = new WorkPause() };
            // Reuse results for previously indexed drives while a wider scope is filling in.
            foreach (var part in _progress.Live.Parts)
                foreach (var indexed in AppState.I.Trees.Values.OrderByDescending(t => t.ScannedAt))
                {
                    int node = indexed.FindByPath(part.Path);
                    if (node < 0 || !indexed.IsDir(node) || !indexed.IsAlive(node)) continue;
                    part.Previous = indexed;
                    part.PreviousRoot = node;
                    break;
                }
            LiveNotice.Text = Words.Get("Scan in progress. Files, sizes, and charts are still updating.");
            UpdateStatus();
            ScanTitle.Text = (forceFull ? "Full scan of " : "Scanning ") + ScanSet.Label(path);
            ScanFiles.Text = ScanDirs.Text = "0";
            ScanBytes.Text = "0 B";
            ScanPath.Text = "";
            _scanPath = path;
            SwitchToInstant.Visibility = Visibility.Collapsed;
            BrowseScan.Visibility = Visibility.Visible;
            ResetScanControls("the scan");
            ScanModeBadge.Visibility = Visibility.Visible;
            _scanMethod = opts.Method;
            _knownVolumes = 0;
            _scanWhySlow = opts.Method == ScanMethod.Enumerate ? "Fast scan is switched off" : null;
            _scanHasNtfsHardDisk = false;
            _scanFileSystem = "";
            _scanModeShown = null;
            ShowScanMode("");
            ScanFooter.Visibility = Visibility.Visible;
            TrackScan(scanPage);
            _scanTimer.Start();
            var progress = _progress;
            var token = _scanCts.Token;
            FileTree done = null;
            try
            {
                _publishedReady = -1;
                _publishedEntries = -1;
                _nextPublication = DateTime.MinValue;
                _folderRead = Task.CompletedTask;
                bool same = original == displayed && string.Equals(original?.Target, progress.Live.Target, StringComparison.OrdinalIgnoreCase);
                _liveTree = same ? original : switching != null && displayed?.LiveSession == switching ? displayed :
                    progress.Live.Snapshot(opts.Metric, opts.RecentDays, null, token, shell: true);
                if (openResults && _liveTree != displayed) AppState.I.SetTree(_liveTree);
                string page = scanPage;
                _browseLive = openResults;
                progress.Live.FolderRequested = folder => _ = RequestLiveFolder(folder);
                string start = restoreFolder ?? progress.Live.Target;
                var firstListing = same || !openResults || opening?.Scan.IsCompleted == true ? Task.CompletedTask : RequestLiveFolder(start);
                var scanning = opening?.Scan ?? Task.Run(() => ScanEngine.Scan(opts, progress, token));
                bool restoreWhenListed = restoreFolder != null && _liveTree.FindByPath(restoreFolder) < 0;
                if (openResults)
                {
                    if (restoreWhenListed) ShowView(page);
                    else ShowScanLocation(page, _liveTree, start, chooseRoot: restoreFolder == null, sharedFolder: sharedFolder);
                    _browseLive = true;
                    // Let Explore and Stop appear before a fast scan can replace the live results.
                    if (originalPage != page && progress.Live.Parts.Length > 1)
                        await Dispatcher.Yield(DispatcherPriority.Loaded);
                }
                if (restoreWhenListed && await Task.WhenAny(firstListing, scanning) == firstListing &&
                    _browseLive && AppState.I.Tree == _liveTree && _current == page &&
                    string.Equals(progress.Live.PreferredPath, start, StringComparison.OrdinalIgnoreCase) && _liveTree.FindByPath(start) >= 0)
                    ShowScanLocation(page, _liveTree, start, chooseRoot: false);
                var tree = await scanning;
                if (opening != null) { tree.TrimWorkingSet(); TrimWorkingSet(); }
                if (_browseLive && ReferenceEquals(AppState.I.Tree, _liveTree) && _liveTree != null)
                {
                    var metric = _liveTree.Metric;
                    int days = _liveTree.RecentDays;
                    if (tree.Metric != metric || tree.RecentDays != days)
                        await Task.Run(() =>
                        {
                            if (tree.Metric != metric) tree.SortChildren(metric);
                            if (tree.RecentDays != days) tree.ComputeRecent(days);
                        }, token);
                }
                while (UsingResults && !token.IsCancellationRequested && !IsClosed) await Task.Delay(100);
                token.ThrowIfCancellationRequested();
                long tScan = clock.ElapsedMilliseconds;
                UpdateScanProgress();
                progress.Live.ApplyEdits(tree);
                QueueScanHistory(tree, progress.Live);
                if ((original?.Version ?? 0) != originalVersion && ReferenceEquals(original, AppState.I.Tree))
                {
                    Toast(Words.Get("The open results changed during the scan. Your current results are still open."));
                    return;
                }
                if (!ReferenceEquals(_liveTree, AppState.I.Tree) || !_browseLive)
                {
                    AppState.I.Trees[tree.Target] = tree;
                    RememberScan(tree);
                    TidyUpLater();
                    if (tree.IsSet) Settings.Current.RememberSet(tree.Target);
                    Toast("Scan ready for " + ScanSet.Label(progress.Live.Target));
                    return;
                }
                if (AppState.I.Folder != _liveTree.Root || restoreFolder == null)
                    restoreFolder = _liveTree.GetPath(AppState.I.Folder);
                if (AppState.I.Selected != _liveTree.Root || restoreSelection == null)
                    restoreSelection = _liveTree.GetPath(AppState.I.Selected);
                _browseLive = false;
                string scope = AppState.I.ExploreRoot == _liveTree.Root ? null : _liveTree.GetPath(AppState.I.ExploreRoot);
                AppState.I.SetTree(tree, restoreFolder, restoreSelection, scope);
                long tSet = clock.ElapsedMilliseconds;
                long tBefore = clock.ElapsedMilliseconds;
                (GetView(_current) as IActivatable)?.Activated();
                long tShown = clock.ElapsedMilliseconds;
                _scanTimings = $"scan engine {tree.Elapsed.TotalMilliseconds:N0} ms; scan returned after {tScan:N0} ms; set tree {tSet - tScan:N0} ms ({AppState.I.LastSetTreeInfo}); " +
                               $"restore place {tBefore - tSet:N0} ms; show Explore {tShown - tBefore:N0} ms";
                // the technical reason for a full scan stays in the refresh log; the toast only says what happened -
                // and always which kind of scan it was
                Toast($"Scanned {tree.Files[tree.Root]:N0} files in {Format.Duration(tree.Elapsed)}" + ScanKindNote(tree, _scanWhySlow) +
                      (fullScanReason != null ? ". Full scan because " + fullScanReason : "") + MissingNote(tree));
                done = tree;
            }
            catch (OperationCanceledException) { if (!IsClosed) Toast(Words.Get("Scan stopped")); }
            catch (Exception ex)
            {
                if (!IsClosed && !token.IsCancellationRequested)
                {
                    ScanErrorText.Text = "Couldn’t finish the scan of " + ScanSet.Label(path) + ". " + ex.Message;
                    ScanError.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                _scanTimer.Stop();
                ScanLocationsProgress.Show(null);
                ScanFooter.Visibility = Visibility.Collapsed;
                TrackScan(null);
                _scanCts.Cancel();
                progress.Live.FolderRequested = null;
                _scanCts.Dispose();
                _scanCts = null;
                _progress = null;
                _liveStatus = null;
                UpdateChangesLocations();
                _browseLive = false;
                if (!IsClosed && AppState.I.Tree?.LiveSession == progress.Live)
                {
                    AppState.I.SetTree(original, originalFolder, originalSelection, originalScope);
                    if (original == null && _current == "explore") ShowView(originalPage);
                    (GetView(_current) as IActivatable)?.Activated();
                }
                progress.Live.Clear();
                _liveTree = null;
                if (AppState.I.Tree?.LiveSession == null) _beforeSwitch = null;
                AppState.I.IsScanning = false;
                _foregroundFinished = null;
                finished.SetResult(true);
                UpdateStatus();
                if (done == null && _current == "home" && !IsClosed) (GetView("home") as HomeView)?.RefreshDriveCards();
            }

            // Saving the reopenable scan and updating Overview can wait for the first paint.
            if (done != null)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                _scanTimings += $"; results painted {clock.ElapsedMilliseconds:N0} ms after the click";
            }
            if (_views.TryGetValue("home", out var home)) ((HomeView)home).Refresh();
            if (done != null && ReferenceEquals(AppState.I.Tree, done))
            {
                RememberScan(done);
                if (done.IsSet) Settings.Current.RememberSet(done.Target);   // its card on Overview, to scan it again
                if (opening == null) TidyUpLater();
                else await TidyAfterSave(false);
            }
        }

        void DismissScanError_Click(object sender, RoutedEventArgs e) => ScanError.Visibility = Visibility.Collapsed;

        bool _compactPending;

        readonly object _historyLock = new object();
        Task _historyWrites = Task.CompletedTask;

        LiveScan CreateLiveScan(string target, bool trackFolders = true)
        {
            var scan = new LiveScan(target, trackFolders);
            if (scan.Parts.Length > 1 && Snapshots.Enabled)
            {
                scan.PartFinished = (tree, node, path, taken) =>
                    QueueHistory(path, () => Snapshots.SavePart(tree, node, path, taken));
#if TESTS
                scan.PartFinished += _holdHistoryPartForTest;
#endif
            }
            return scan;
        }

        void QueueScanHistory(FileTree tree, LiveScan scan = null)
        {
            var taken = tree.ScannedAt;
            bool includeParts = scan?.PartFinished == null;
            QueueHistory(tree.Target, () => Snapshots.Save(tree, taken, includeParts));
        }

        void QueueHistory(string target, Func<string> save)
        {
            if (!Snapshots.Enabled) return;
            lock (_historyLock)
                _historyWrites = _historyWrites.ContinueWith(_ =>
                {
                    try
                    {
                        var work = save;
                        save = null;   // drop the captured FileTree as soon as the snapshot starts/finishes
                        if (!Snapshots.Enabled || work == null || work() == null || Dispatcher.HasShutdownStarted) return;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_views.TryGetValue("changes", out var view))
                                ((GrowthView)view).HistorySaved(target, _current == "changes");
                        }));
                    }
                    catch (Exception ex) { App.WriteCrash("save scan history", ex); }
                    finally { save = null; }
                }, TaskScheduler.Default);
        }

        int _tidySeq;

        /// <summary>
        /// After results are painted and background cache and history saves complete, release snapshot caches,
        /// compact the managed heap, unlock file-backed arenas, and trim cold pages from the process working set so
        /// post-scan RAM returns below baseline.
        /// </summary>
        internal void TidyUpLater(FileTree history = null)
        {
            if (history != null) QueueScanHistory(history);
            _ = TidyAfterSave(true);
        }

        Task TidyAfterSave(bool debounce)
        {
            _compactPending = true;
            int seq = Interlocked.Increment(ref _tidySeq);
            var saving = _saving;
            Task historyWrites;
            lock (_historyLock) historyWrites = _historyWrites;
            var trees = SnapshotTrees();
            return Task.Run(async () =>
            {
                try { if (saving != null) await saving; } catch { }
                try { if (historyWrites != null) await historyWrites; } catch { }
                if (debounce) await Task.Delay(500);
                if (seq != Volatile.Read(ref _tidySeq) || AppState.I.IsScanning) return;
                _compactPending = false;
                TrimAndCollect(trees);
            });
        }

        static WeakReference<FileTree>[] SnapshotTrees()
        {
            var seen = new List<FileTree>(AppState.I.Trees.Count + 1);
            if (AppState.I.Tree != null) seen.Add(AppState.I.Tree);
            foreach (var t in AppState.I.Trees.Values)
                if (t != null && !seen.Contains(t)) seen.Add(t);
            var weak = new WeakReference<FileTree>[seen.Count];
            for (int i = 0; i < seen.Count; i++) weak[i] = new WeakReference<FileTree>(seen[i]);
            return weak;
        }

        static void TrimTrees(WeakReference<FileTree>[] trees)
        {
            if (trees == null) return;
            for (int i = 0; i < trees.Length; i++)
                if (trees[i].TryGetTarget(out var t)) t.TrimWorkingSet();
        }

        static void TrimAndCollect(WeakReference<FileTree>[] trees)
        {
            Snapshots.TrimStateCache();
            TrimTrees(trees);
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            if (!AppState.I.IsScanning)
            {
                TrimTrees(trees);
                TrimWorkingSet();
            }
        }

        /// <summary>A scan that finished moments before the window closed still goes into the history.</summary>
        void SaveHistoryNow()
        {
            Task writes;
            lock (_historyLock) writes = _historyWrites;
            writes.GetAwaiter().GetResult();
        }

        void TidyUpNow()
        {
            var trees = SnapshotTrees();
            bool compact = _compactPending;
            _compactPending = false;
            Task.Run(() =>
            {
                if (compact) TrimAndCollect(trees);
                else TrimTrees(trees);
            });
        }

        bool _updatingShown;

        /// <summary>The "Updating" chip in the title bar, turning while the shown scan is brought up to date.</summary>
        void ShowUpdating(bool on)
        {
            if (on == _updatingShown) return;
            _updatingShown = on;
            UpdatingChip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) UpdatingPopup.IsOpen = false;
        }

        /// <summary>What a toast says about the kind of scan that was just made: always which one, and for a standard
        /// scan why it was not a Fast scan.</summary>
        static string ScanKindNote(FileTree tree, string whySlow)
        {
            if (tree.FastScanFailed) return " - Fast scan could not read this drive, so this was a standard scan";
            if (Format.ScanName(tree.ScanMethod) == WslScanner.Name) return ", listed by the distro itself";
            if (Format.ScanName(tree.ScanMethod) == "Fast scan") return " with Fast scan";
            return (tree.ScanMethod == ScanEngine.MixedMethod ? ", partly with a standard scan" : " with a standard scan") + (whySlow != null ? " - " + whySlow : "");
        }

        // ------------------------------------------------------------------ overlays

        public void Toast(string text)
        {
            ToastText.Text = text;
            ToastHost.Visibility = Visibility.Visible;
            if (Settings.Current.Animations)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                ToastHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                // it slides in from the edge it lies at: from below as a rule, from above while a chart has the room
                double from = ToastHost.VerticalAlignment == VerticalAlignment.Top ? -18 : 18;
                ToastSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            }
            else
            {
                ToastHost.BeginAnimation(OpacityProperty, null);
                ToastHost.Opacity = 1;
                ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);
                ToastSlide.Y = 0;
            }
            // long enough to read: a short line 4 seconds, a long one up to 9
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(Math.Min(9, 4 + Math.Max(0, text.Length - 40) * 0.05));
            _toastTimer.Start();
        }

        /// <summary>
        /// One calm line: what was scanned, how big it is and how fresh the numbers are.  Everything else (folder count,
        /// scan method, Windows version) is in the tooltip for the people who want it.
        /// </summary>
        void UpdateStatus()
        {
            var t = AppState.I.Tree;
            if (_scanInExplore != ScanAlsoInExplore) RefreshActivityCounts();
            ScanTimes.Visibility = t?.IsSet == true && t.LiveSession == null ? Visibility.Visible : Visibility.Collapsed;
            UpdateBrowseLocation();
            UpdateNavigation();
            bool separateSource = _current is "apps" or "drives" or "dupes" or "recover" or "rename" or "delete" or "copy" or "clean";
            string prefix = separateSource ? Words.Get("Explore scan") + (Words.Translated ? " · " : " of ") : "";
            if (t == null)
            {
                StatusLeft.Text = ActiveScan != null ? "Live scan of " + ScanSet.Label(ActiveScan.Target)
                    : separateSource ? Words.Get("No Explore scan yet") : Words.Get("Nothing scanned yet");
                StatusLeft.ToolTip = null;
                return;
            }
            int scope = _current == "explore" ? AppState.I.ExploreRoot
                : _current == "changes" ? AppState.I.Folder : t.Root;
            if (t.LiveSession != null)
            {
                var parts = t.LiveSession.Parts;
                var part = scope == t.Root && parts.Length == 1 ? parts[0] : scope != t.Root ? t.LiveSession.For(t.GetPath(scope)) : null;
                if (part != null)
                {
                    StatusLeft.Text = $"{prefix}{t.GetPath(scope)} ({part.Status}), {t.Files[scope]:N0} files available";
                    StatusLeft.ToolTip = null;
                    return;
                }
                StatusLeft.Text = $"{prefix}{ScanSet.Label(t.Target)} ({parts.Count(part => part.Ready != null)} of {parts.Length} locations ready), {t.Files[t.Root]:N0} files available";
                StatusLeft.ToolTip = string.Join(Environment.NewLine, parts.Select(part => part.Path + "  " + part.Status));
                return;
            }
            string taken = t.ScannedAt.Date == DateTime.Today ? t.ScannedAt.ToString("HH:mm") : t.ScannedAt.ToString("MMM d, HH:mm");
            bool refreshed = t.RefreshCount > 0;   // the numbers come from a refresh: only changed folders were read
            ShowUpdating(_quietUpdate);
            // which kind of scan made the numbers is always in sight: a slow one is not taken for a fast one afterwards either
            string kind = t.ScanMethod == ScanEngine.MixedMethod ? "Fast and standard scan" : Words.Get(Format.ScanName(t.ScanMethod));
            string fresh = _quietUpdate ? $"results from {taken}, checking what changed..."
                : t.FromCache ? $"saved results from {taken} (F5 to update)"
                : t.LastRefreshElapsed.HasValue ? $"change journal checked in {Format.Duration(t.LastRefreshElapsed.Value)}"
                : refreshed ? $"brought up to date in {Format.Duration(t.Elapsed)}"
                : $"{kind} {Words.Get("in")} {Format.Duration(t.Elapsed)}";
            if (scope != t.Root)
            {
                StatusLeft.Text = $"{t.GetPath(scope)}, {Format.Bytes(t.Alloc[scope])} in {t.Files[scope]:N0} files";
                StatusLeft.ToolTip = $"From the scan of {ScanSet.Describe(t.Target)}, {fresh}" + MissingNote(t);
                return;
            }
            string unread = t.DeniedCount > 0 ? $", {t.DeniedCount:N0} folders could not be read" : "";
            string fileSystem = string.IsNullOrEmpty(t.FileSystem) ? "" : $" ({t.FileSystem})";
            string ready = t.IsSet ? $"{t.Parts.Length} of {t.Parts.Length + t.MissingParts.Length} locations ready, " : "";
            StatusLeft.Text = $"{prefix}{t.RootPath}{fileSystem}, {ready}{Format.Bytes(t.Alloc[t.Root])} {Words.Get("in")} {t.Files[t.Root]:N0} {Words.Get("files")}, {fresh}{unread}";
            string nl = Environment.NewLine;
            StatusLeft.ToolTip =
                (t.IsSet ? string.Join(nl, t.Parts) + (t.MissingParts.Length > 0 ? nl + "Not there: " + string.Join(", ", t.MissingParts) : "") : t.RootPath) + nl +
                $"{t.Files[t.Root]:N0} files in {t.Dirs[t.Root]:N0} folders, {Format.Bytes(t.Alloc[t.Root])} on disk{nl}" +
                (t.LastRefreshElapsed.HasValue ? $"Checked at {taken} in {Format.Duration(t.LastRefreshElapsed.Value)}{nl}{t.RefreshNote}"
                 : refreshed ? $"Brought up to date at {taken} in {Format.Duration(t.Elapsed)}"
                           : $"Scanned at {taken} in {Format.Duration(t.Elapsed)} ({Format.ScanName(t.ScanMethod)})") +
                (t.DeniedCount > 0 ? $"{nl}{t.DeniedCount:N0} folders could not be read" + (Elevation.IsAdministrator ? "" : " - run as administrator to include them") : "");
        }

        void ScanTimes_Click(object sender, RoutedEventArgs e)
        {
            var tree = AppState.I.Tree;
            if (tree?.IsSet != true || tree.LiveSession != null) return;
            var lines = new List<string> { $"Total elapsed time   {Format.Duration(tree.Elapsed)}", "" };
            if (tree.DriveTimes == null) lines.Add("Per-drive times were not recorded for this saved scan.");
            else
            {
                foreach (var drive in tree.DriveTimes.OrderByDescending(d => d.Elapsed))
                    lines.Add($"{drive.Drive}    {Format.Duration(drive.Elapsed)}");
                if (tree.DriveTimes.Length > 1) lines.Add("\nDrives scan at the same time. The total includes combining their results.");
            }
            if (tree.MissingParts.Length > 0) lines.Add("\nUnavailable locations\n" + string.Join("\n", tree.MissingParts));
            Dialogs.Info(this, Words.Get("Scan times"), string.Join("\n", lines), review: true);
        }
    }
}
