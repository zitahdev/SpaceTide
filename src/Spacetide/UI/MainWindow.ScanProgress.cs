using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        Action _checkCancel;
        /// <summary>What the card's buttons stop and pause: "the scan" or "the check".</summary>
        string _scanTask = "the scan";
        readonly ProgressEstimate _scanEstimate = new ProgressEstimate();

        void CancelScan_Click(object sender, RoutedEventArgs e)
        {
            StopScan.IsEnabled = PauseScan.IsEnabled = false;
            StopScan.Content = Words.Get("Stopping…");
            if (_checkCancel != null) _checkCancel();
            else _scanCts?.Cancel();
            UpdateScanProgress();
        }

        /// <summary>Holds the scan or check of the card where it is (what was read so far stays open to browse), or
        /// carries it on.  (Checked and Unchecked rather than Click: a screen reader toggles it without a click.)</summary>
        void PauseScan_Toggled(object sender, RoutedEventArgs e)
        {
            var pause = _progress?.Pause;
            if (pause == null || pause.Paused == (PauseScan.IsChecked == true)) return;
            pause.Set(PauseScan.IsChecked == true);
            ShowPaused();
            UpdateScanProgress();
            UpdateStatus();
            RefreshActivityCounts();
        }

        /// <summary>The card's Stop and Pause buttons, for a new scan or check of <see cref="_progress"/>.</summary>
        void ResetScanControls(string task)
        {
            _scanTask = task;
            _scanEstimate.Reset();
            ShowScanFraction(-1);
            _noticeBeforePause = null;   // the notice of the new scan or check, set just before
            _titleBeforePause = null;
            StopScan.IsEnabled = PauseScan.IsEnabled = true;
            StopScan.Content = "Stop " + task;
            ShowPaused();
        }

        string _noticeBeforePause;
        string _titleBeforePause;

        /// <summary>Paused, the card says so three ways, in amber: a pause sign in the ring where the spinner turned, a
        /// Paused badge before the title, and the notice under it.</summary>
        void ShowPaused()
        {
            bool paused = _progress?.Pause?.Paused == true;
            PauseScan.IsChecked = paused;
            PauseScan.Content = (paused ? "Resume " : "Pause ") + _scanTask;
            ScanSpinner.Visibility = paused ? Visibility.Hidden : Visibility.Visible;
            ScanPausedMark.Visibility = ScanPausedBadge.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
            if (paused)
            {
                _titleBeforePause ??= ScanTitle.Text;
                var target = ActiveScan?.Target ?? AppState.I.Tree?.Target;
                if (target != null) ScanTitle.Text = ScanSet.Label(target);
                _noticeBeforePause ??= LiveNotice.Text;
                LiveNotice.Text = $"Paused. Nothing more is read until you resume {_scanTask}.";
            }
            else if (_noticeBeforePause != null)
            {
                ScanTitle.Text = _titleBeforePause;
                _titleBeforePause = null;
                LiveNotice.Text = _noticeBeforePause;
                _noticeBeforePause = null;
            }
        }

        void BeginCheckFooter(FileTree tree, ScanProgress progress, Action cancel, bool journal = false)
        {
            if (progress.Live == null && !tree.IsSet)
            {
                progress.Live = new LiveScan(tree.Target, trackFolders: false);
                progress.Live.Parts[0].Progress = progress;
                progress.Live.Parts[0].Checking = true;
            }
            _checkCancel = cancel;
            LiveNotice.Text = journal ? Words.Get("Checking the Windows change journal. You can keep using the current results.")
                : Words.Get("Checking saved results. Files, sizes, and charts may change as drives finish.");
            progress.Pause ??= new WorkPause();
            _progress = progress;
            ResetScanControls("the check");
            _liveStatus = null;
            ScanTitle.Text = (journal ? "Checking the change journal for " : "Checking the saved scan for ") + ScanSet.Label(tree.Target);
            BrowseScan.Visibility = SwitchToInstant.Visibility = ScanModeBadge.Visibility = Visibility.Collapsed;
            ScanFooter.Visibility = Visibility.Visible;
            TrackScan(_current);
            UpdateScanProgress();
            _scanTimer.Start();
        }

        void EndCheckFooter(ScanProgress progress)
        {
            if (_progress != progress) return;
            _scanTimer.Stop();
            _checkCancel = null;
            _progress = null;
            UpdateChangesLocations();
            if (_current == "home") (GetView("home") as HomeView)?.RefreshDriveCards();
            ScanLocationsProgress.Show(null);
            ScanFooter.Visibility = Visibility.Collapsed;
            TrackScan(null);
        }

        string _scanPath = "";
        internal void ShowSavedExplore(int root)
        {
            ++_locationRequest;
            _browseLive = false;
            AppState.I.OpenExploreLocation(root);
            ShowView("explore");
            GetView<ExploreView>("explore").ExpandCurrentFolder();
        }
        bool _browseLive;
        string _liveStatus;
        internal LiveScan ActiveScan => _progress?.Live;
        FileTree _liveTree;
        Task _publishing = Task.CompletedTask;
        DateTime _nextPublication;
        long _publishedEntries;
        int _publishedReady;
        Task _folderRead = Task.CompletedTask;
        CancellationTokenSource _folderCancel;
        int _folderRequest;
        bool UsingResults => HoldingResults || !IsEnabled || System.Windows.Input.Mouse.Captured != null;

        Task RequestLiveFolder(string path)
        {
            var scan = ActiveScan;
            if (_scanCts == null || _scanCts.IsCancellationRequested || scan == null || !_browseLive || AppState.I.Tree != _liveTree)
                return Task.CompletedTask;
            var part = scan.For(path);
            if (part == null) path = null;
            if (string.Equals(scan.PreferredPath, path, StringComparison.OrdinalIgnoreCase) &&
                (!_folderRead.IsCompleted || part == null || part.Unavailable || _liveTree.FindByPath(path) >= 0)) return _folderRead;
            scan.PreferredPath = path;
            int request = ++_folderRequest;
            _folderCancel?.Cancel();
            _folderCancel = null;
            _publishedReady = -1;
            if (part == null || part.Unavailable) return _folderRead = Task.CompletedTask;
            var cancel = _folderCancel = CancellationTokenSource.CreateLinkedTokenSource(_scanCts.Token);
            return _folderRead = Read();

            async Task Read()
            {
                try { await PublishAsync(scan, path, _liveTree.Metric, _liveTree.RecentDays, cancel.Token, request); }
                finally
                {
                    if (_folderCancel == cancel) _folderCancel = null;
                    cancel.Dispose();
                }
            }
        }

        const int PreviewIntervalMs = 900;

        // A second preview copies every published MFT column just as the final index needs the most
        // memory. If reading should finish within one preview interval, let the final tree take its
        // place. A stalled read can defer at most one interval. Explicit folder requests never wait.
        internal static bool WaitForFinalIndex(double fraction, double elapsedMs, double overdueMs, bool paused) =>
            !paused && fraction > 0 && overdueMs < PreviewIntervalMs &&
            elapsedMs * (1 - fraction) < PreviewIntervalMs * fraction;

        void PublishAvailable(ScanProgress progress)
        {
            var current = AppState.I.Tree;
            var scan = progress.Live;
            if (!_browseLive || current != _liveTree || current == null || scan == null || !_publishing.IsCompleted || !_folderRead.IsCompleted ||
                UsingResults || _scanCts == null || _scanCts.IsCancellationRequested) return;
            int ready = scan.Parts.Count(part => part.Ready != null || part.Unavailable);
            if (ready == scan.Parts.Length) return;
            if (current.LiveSession == null && ready == 0) return;
            long entries = Interlocked.Read(ref progress.Files) + Interlocked.Read(ref progress.Dirs);
            long added = entries - _publishedEntries;
            if (ready == _publishedReady)
            {
                double overdue = (DateTime.UtcNow - _nextPublication).TotalMilliseconds;
                if (overdue < 0 || added == 0 || (added < _publishedEntries / 10 && overdue < 5000)) return;
                if (scan.Parts.Length == 1 && scan.Parts[0].Progress?.Records != null &&
                    WaitForFinalIndex(progress.Fraction, progress.Clock.Elapsed.TotalMilliseconds, overdue, progress.Pause?.Paused == true)) return;
            }
            _publishedEntries = entries;
            _publishedReady = ready;
            _publishing = PublishAsync(scan, null, current.Metric, current.RecentDays, _scanCts.Token, _folderRequest);
        }

        async Task PublishAsync(LiveScan scan, string focus, SizeMetric metric, int days, CancellationToken token, int request)
        {
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var tree = await Task.Run(() => scan.Snapshot(metric, days, focus, token), token);
                while (focus != null && UsingResults && request == _folderRequest && !IsClosed)
                    await Task.Delay(30, token);
                if (token.IsCancellationRequested || ActiveScan != scan || request != _folderRequest || IsClosed) return;
                _nextPublication = DateTime.UtcNow.AddMilliseconds(Math.Max(PreviewIntervalMs, timer.ElapsedMilliseconds * 3));
                var state = AppState.I;
                var old = state.Tree;
                if (!_browseLive || old != _liveTree || UsingResults)
                { _publishedReady = -1; return; }
                if (old.Metric != metric || old.RecentDays != days)
                {
                    _publishedReady = -1;
                    if (focus != null) await PublishAsync(scan, focus, old.Metric, old.RecentDays, token, request);
                    return;
                }
                string folder = old.GetPath(state.Folder), selection = old.GetPath(state.Selected);
                scan.ApplyEdits(tree);
                _liveTree = tree;
                state.SetTree(tree, folder, selection);
                // A freshly listed folder is already a live preview. Give the MFT reader
                // one normal publication interval before copying its partially built index.
                if (focus != null && scan.Parts.Length == 1 && scan.Parts[0].Progress?.Records != null)
                {
                    _publishedReady = 0;
                    _publishedEntries = 0;
                }
                if (old != null && old != tree && old.LiveSession == scan) old.TrimWorkingSet();
                ActivateLivePage();
                UpdateStatus();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { App.WriteCrash("live index", ex); }
        }

        void ActivateLivePage()
        {
            // Search, Largest files, Apps and Explore already subscribe to tree replacements.
            if (_current == "types" || _current == "clean")
                (GetView(_current) as IActivatable)?.Activated();
        }

        void UpdateChangesLocations()
        {
            if (_current == "changes" && _views.TryGetValue("changes", out var view))
                ((GrowthView)view).ShowLiveLocations(ActiveScan);
        }

        internal bool BrowseLocation(string path, bool chooseRoot = true)
        {
            var scan = ActiveScan;
            if (scan == null || path == null || (path != scan.Target && scan.For(path) == null)) return false;
            var tree = _liveTree ?? AppState.I.Tree;
            if (tree == null || (path != tree.Target && tree.FindByPath(path) < 0)) return false;
            if (tree != AppState.I.Tree) AppState.I.SetTree(tree);
            ShowScanLocation("explore", tree, path, chooseRoot);
            return true;
        }

        void BrowseScan_Click(object sender, RoutedEventArgs e)
        {
            var state = AppState.I;
            bool resume = state.Tree == _liveTree && _liveTree != null && state.Folder != _liveTree.Root;
            BrowseLocation(resume ? _liveTree.GetPath(state.Folder) : ActiveScan?.Target, chooseRoot: !resume);
        }

        ScanMethod _scanMethod;
        int _knownVolumes;

        void UpdateScanVolumes(LiveScan scan)
        {
            int known = scan.Parts.Count(p => p.Volume != null || Wsl.IsBridgePath(p.Path));
            if (known == _knownVolumes) return;
            _knownVolumes = known;
            var volumes = scan.Parts.Select(p => p.Volume).Where(v => v != null).ToArray();
            SwitchToInstant.Visibility = !Elevation.IsAdministrator && volumes.Any(ScanEngine.CanFastScanIfElevated) ? Visibility.Visible : Visibility.Collapsed;
            _scanWhySlow = volumes.Select(v => ScanEngine.WhyNotFast(v, _scanMethod)).FirstOrDefault(s => s != null);
            _scanHasNtfsHardDisk = volumes.Any(v => v.IsNtfs && v.SeekPenalty == true);
            _scanFileSystem = string.Join(", ", scan.Parts.Select(p => Wsl.IsBridgePath(p.Path) ? "WSL" : p.Volume?.FileSystemName)
                .Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase));
            _scanModeShown = null;
        }

        /// <summary>What a toast adds when folders of a set were not there.</summary>
        static string MissingNote(FileTree t) =>
            t.MissingParts.Length == 0 ? ""
            : " - " + (t.MissingParts.Length == 1 ? t.MissingParts[0] + " was" : string.Join(", ", t.MissingParts) + " were") +
              " not there, so this scan is not compared with the others on the Changes page";

        void UpdateScanProgress()
        {
            var p = _progress;
            if (p == null) return;
            ScanLocationsProgress.Show(p.Live);
            if (_checkCancel == null) PublishAvailable(p);
            if (_checkCancel == null && p.Live != null) UpdateScanVolumes(p.Live);
            ScanFiles.Text = Format.Count(Interlocked.Read(ref p.Files));
            ScanDirs.Text = Format.Count(Interlocked.Read(ref p.Dirs));
            ScanBytes.Text = Format.Bytes(Interlocked.Read(ref p.Bytes));
            if (_checkCancel == null) ShowScanMode(p.Method);
            ShowScanFraction(p.Fraction);
            ScanPath.Text = p.Drives.Length > 0 ? p.Drives
                          : p.Phase == "Scanning folders" ? p.CurrentPath : p.Phase + "...";
            if (p.Live != null)
            {
                string status = string.Join(", ", p.Live.Parts.Select(part => ScanSet.ShortName(part.Path) + " " + part.Status));
                if (p.Live.Parts.Length > 1) ScanPath.Text = p.Phase;
                if (_liveStatus != status)
                {
                    _liveStatus = status;
                    if (AppState.I.Tree?.LiveSession == p.Live && _views.TryGetValue("explore", out var page))
                        ((ExploreView)page).UpdateScanStates();
                    if (_current == "home") (GetView("home") as HomeView)?.RefreshDriveCards();
                    UpdateChangesLocations();
                }
            }
            // said on this line, which never wraps, so that the card keeps its height and its buttons their place
            if (!StopScan.IsEnabled) ScanPath.Text = Words.Get("Stopping…");
            else if (p.Pause?.Paused == true) ScanPath.Text = "";
        }

        /// <summary>Why the scan being started will be a standard one (<see cref="ScanEngine.WhyNotFast"/>); null when
        /// it should be a Fast scan.</summary>
        string _scanWhySlow;
        string _scanFileSystem = "";
        bool _scanHasNtfsHardDisk;
        string _scanModeShown;

        void ShowScanFraction(double fraction)
        {
            bool held = _progress?.Pause?.Paused == true || !StopScan.IsEnabled;
            ScanMeter.IsIndeterminate = fraction < 0;
            ScanMeter.Value = Math.Max(0, Math.Min(1, fraction));
            Loading.SetHeld(ScanMeter, held);
            string time = _scanEstimate.Update(fraction, held, _progress?.Phase);
            ScanTime.Text = time.Length == 0 ? "" : "   " + time + " in this step";
            ScanRing.Value = Math.Max(0, fraction);
            ScanSpinner.Margin = fraction >= 0 ? new Thickness(6) : new Thickness(0);
            ScanPct.Text = fraction >= 0 ? (int)(fraction * 100) + "%" : "";
            // no gap before the title when there is no percentage, so that it starts where the lines under it do
            ScanPct.Visibility = fraction >= 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// The line of the scan card that says which way the drive is read - made so that it cannot be misread.
        /// Fast scan: green, with the bolt.  A standard scan: amber, with a clock, called slow, and the reason under
        /// it.  A scan that will be slow says so from the start; one that should be fast waits for the scan's own
        /// word (<paramref name="method"/>, empty until then) before it says "Fast scan".
        /// </summary>
        void ShowScanMode(string method)
        {
            bool known = method.Length > 0;
            bool mixed = method == ScanEngine.MixedMethod;   // several drives, some of them by a standard scan
            bool linux = known && Format.ScanName(method) == WslScanner.Name;   // a Linux distro, listing itself: neither fast nor slow
            bool fast = known && !mixed && !linux && Format.ScanName(method) == "Fast scan";
            bool slow = !linux && (mixed || (known ? !fast : _scanWhySlow != null));
            string shown = fast ? "fast" : linux ? "linux" : mixed ? "mixed" : slow ? "slow" : "";
            if (shown == _scanModeShown) return;   // (asked several times a second while a scan runs)
            _scanModeShown = shown;

            // what stands behind a slow scan: the reason known beforehand, or - Fast scan was expected - that it failed
            string why = !slow ? null
                : _scanWhySlow ?? (mixed ? "Fast scan cannot read every drive of this scan" : "Fast scan could not read this drive");
            string colour = fast ? "Success" : slow ? "Warning" : linux ? "AccentHover" : "Text2";
            ScanMethodText.Text = (fast ? "Fast scan" : linux ? WslScanner.Name : mixed ? "Fast and standard scans" : slow ? "Standard scan" : "Starting...") +
                                  ((fast || slow || linux) && _scanFileSystem.Length > 0 ? " on " + _scanFileSystem : "");
            ScanMethodText.Foreground = Theme.Live(colour);
            ScanMethodIcon.Data = Visuals.Icon(fast ? "IcBolt" : linux ? "IcTerminal" : "IcClock");
            ScanMethodIcon.Fill = Theme.Live(colour);
            ScanMethodIcon.Visibility = fast || slow || linux ? Visibility.Visible : Visibility.Collapsed;
            ScanModeBadge.Background = fast ? Theme.Live("SuccessSoft") : slow ? Theme.Live("WarningSoft") : linux ? Theme.Live("AccentSoft") : Brushes.Transparent;
            ScanMethodWhy.Text = linux ? Words.Get("SpaceTide starts the Linux distribution if needed and reads its file list.")
                : fast && _scanHasNtfsHardDisk ? Words.Get("Reading the full file index can take longer on a hard disk.")
                : !slow ? ""
                : why + "." + (mixed ? " Fast scan reads supported drives. Other drives are scanned folder by folder."
                    : SwitchToInstant.Visibility == Visibility.Visible ? " Switch to Fast scan to restart SpaceTide and read the drive’s file index."
                    : Settings.Current.ScanWith == ScanMethod.Enumerate ? " Turn on Fast scan in Settings, under Scanning."
                    : " This drive is scanned folder by folder.");
            ScanMethodWhy.Visibility = ScanMethodWhy.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
