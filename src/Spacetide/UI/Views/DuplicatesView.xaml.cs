using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;

namespace Spacetide.UI.Views
{
    public sealed class DupRow : INotifyPropertyChanged
    {
        public bool IsHeader { get; set; }
        public DuplicateGroup Group;
        public DupFile File;
        public string Title { get; set; }
        string _sub;
        public string Sub
        {
            get => _sub ??= File == null ? null : (File.ProgramFile ? "Program file, modified " : "") + Format.Date(File.Modified);
            set => _sub = value;
        }
        // Show keep badges only in sets where at least one copy is marked.
        public Visibility KeepVisibility => !IsHeader && Group != null && Group.Files.Any(f => f.Selected) && (!File.Selected || (File == Group.Files[0] && Group.Files.All(f => f.Selected))) ? Visibility.Visible : Visibility.Collapsed;
        public string Copies => IsHeader ? Group.Files.Count.ToString("N0") : "";
        public string Reclaimable => IsHeader && !_program ? Format.Bytes(Group.Wasted) : "";
        bool _program;

        public void UpdateHeader(bool program)
        {
            _program = program;
            Title = $"{Path.GetFileName(Group.Files[0].Path)} ({Format.Bytes(Group.Size)} each)";
            Sub = program ? "Review program files individually" : Format.Date(Group.Files.Max(f => f.Modified));
            Raise(nameof(Title));
            Raise(nameof(Sub));
            Raise(nameof(Copies));
            Raise(nameof(Reclaimable));
        }

        public void RefreshKeep() => Raise(nameof(KeepVisibility));
        internal void RefreshMark() => Raise(nameof(Marked));
        internal Action MarkChanged;

        public bool Marked
        {
            get => File?.Selected == true;
            set
            {
                if (File == null || File.Selected == value) return;
                File.Selected = value;
                RefreshMark();
                MarkChanged?.Invoke();
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public partial class DuplicatesView : UserControl, IActivatable, IFolderTarget, IDetachable
    {
        readonly MainWindow _main;
        readonly GridColumns _columns;
        readonly HeaderSort _sort;
        string _target;
        FileTree _searchTree;   // the scan the shown sets were found in: their entry numbers are of it
        List<DuplicateGroup> _groups = new List<DuplicateGroup>();
        IList<DupRow> _rows = new List<DupRow>();   // a live collection while a search is running
        CancellationTokenSource _cts;
        WorkPause _pause;
        DupProgress _progress;
        ScanProgress _scanProgress;
        string _searchLocations;
        string _scanSourceNote;
        LiveResults _live;
        readonly Controls.SizePicker _size = new Controls.SizePicker(minimumOnly: true);
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        public DuplicatesView(MainWindow main)
        {
            _main = main;
            InitializeComponent();
            PathCopy.Attach<DupRow>(Results, row => row.File?.Path);
            MarkTools.FillMenu = items =>
            {
                foreach (var choice in KeepRule.Choices)
                {
                    var item = new MenuItem { Header = choice.Content, IsCheckable = true, IsChecked = choice.IsChecked == true };
                    item.Click += (s, e) => { choice.IsChecked = true; Select_Click(s, e); };
                    items.Add(item);
                }
            };
            SizeControls.Content = _size;
            _size.Changed += (s, e) => DescribeOptions();
            SkipSystem.Checked += (s, e) => DescribeOptions();
            SkipSystem.Unchecked += (s, e) => DescribeOptions();
            DescribeOptions();
            _columns = new GridColumns(Results, "dupes")
                .Add(MarkColumn, "pick", min: 54).Add(PathColumn, "path", min: 150).Add(ModifiedColumn, "modified")
                .Add(CopiesColumn, "copies", min: 62).Add(ReclaimableColumn, "reclaimable", min: 138).Add(StatusColumn, "status");
            _sort = new HeaderSort(Results, (key, descending) =>
            {
                if (_cts == null && _groups.Count > 0) ListGroups();
            }).Column(PathColumn, "path", descendingFirst: false)
                .Column(ModifiedColumn, "modified", descendingFirst: true)
                .Column(CopiesColumn, "copies", descendingFirst: true)
                .Column(ReclaimableColumn, "reclaimable", descendingFirst: true);
            _sort.Set("reclaimable", true);
            _timer.Tick += (s, e) => UpdateProgress();
        }

        /// <summary>The scan was replaced (rescan or refresh): keep looking at the same folder, found again by path.
        /// Results stay usable because files are always addressed by path, never by their position in a scan.</summary>
        public void Detach()
        {
            _main.ShowToolActivity(this, "dupes", null);
            _cts?.Cancel();
            _columns.Detach();
        }

        void DescribeOptions()
        {
            if (_size.TryRange(out long min, out _))
                ShowOptions.ToolTip = $"Minimum file size: {Format.Bytes(min)}. " +
                    (SkipSystem.IsChecked == true ? "System folders are skipped." : "System folders are included.");
        }

        public void Activated()
        {
            if (_target == null) SetLocations(null);
        }

        public void SetFolder(int node)
        {
            var t = AppState.I.Tree;
            if (t == null || node < 0) return;
            SetLocations(node == t.Root && t.IsSet ? t.Target : t.GetPath(t.IsDir(node) ? node : t.Parent[node]));
        }

        internal void SetLocations(string target)
        {
            if (string.Equals(_target, target, StringComparison.OrdinalIgnoreCase) && _target != null) return;
            _cts?.Cancel();
            _target = target;
            ScopeButton.SetTarget(target);
            if (_cts == null) FindBtn.IsEnabled = !string.IsNullOrEmpty(target);
            ClearResults();
        }

        internal void ExclusionsChanged(IgnoredPaths previous)
        {
            var rules = IgnoredPaths.Current;
            if (_cts != null)
            {
                var roots = ScanSet.Parts(_target);
                if (!rules.Paths.Any(p => !previous.Hides(p) &&
                    roots.Any(root => ScanSet.Contains(root, p) || ScanSet.Contains(p, root)))) return;
                _cts.Cancel();
                ClearResults();
                ShowState(false, Words.Get("Ignore list changed"), Words.Get("Choose Find duplicates to search again with the new exclusions."));
                return;
            }
            if (_groups.Count == 0) return;
            foreach (var group in _groups) group.Files.RemoveAll(file => rules.Hides(file.Path));
            _groups.RemoveAll(group => group.Files.Count < 2);
            if (_groups.Count == 0) ClearResults();
            else ShowResults(TimeSpan.Zero);
        }

        void ClearResults()
        {
            _groups = new List<DuplicateGroup>();
            _rows = new List<DupRow>();
            _live = null;
            _searchTree = null;
            Results.ItemsSource = null;
            ResultSummary.Text = "";
            ShowState(false, _target == null ? Words.Get("Choose where to look for duplicates") : Words.Get("Ready to compare files"),
                _target == null ? Words.Get("Select one or more drives or folders above.") : Words.Get("Select Find duplicates to compare files in these locations."));
            UpdateSelection();
        }

        /// <summary>With results: the list and its tools.  Without: one friendly line in the middle, and no disabled controls.</summary>
        void ShowState(bool hasResults, string title = "", string text = "")
        {
            var tools = hasResults ? Visibility.Visible : Visibility.Collapsed;
            SelectTools.Visibility = tools;
            SelectTools.IsEnabled = hasResults;
            Results.Visibility = tools;
            ResultHeader.Visibility = tools;
            EmptyHint.Visibility = hasResults ? Visibility.Collapsed : Visibility.Visible;
            EmptyTitle.Text = title;
            EmptyText.Text = text;
        }

        async void ChangeScope_Click(object sender, RoutedEventArgs e)
        {
            await ChooseLocations();
        }

        async Task<bool> ChooseLocations()
        {
            string target = await ScanSetDialog.AskAsync(Window.GetWindow(this), _target, LocationUse.Compare);
            if (target == null) return false;
            SetLocations(target);
            return true;
        }

        async void Find_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) return;
            if (!string.IsNullOrEmpty(_target) || await ChooseLocations()) _ = Search();
        }

        internal void DefaultAction()
        {
            if (_cts == null && FindBtn.IsEnabled) Find_Click(null, null);
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Used by the smoke test (--render-all).</summary>
        public Task RunSearchForTest()
        {
            _size.SetPresetForTest(100 * Controls.SizePicker.Kilobyte);
            SkipSystem.IsChecked = false;
            return Search();
        }

        internal Task RecycleForTest() => Remove(hardLink: false);

        internal Func<CancellationToken, Task> WaitForTest;
#endif

        async Task Search()
        {
            if (_cts != null || string.IsNullOrEmpty(_target)) return;
            if (!_size.TryRange(out long min, out _))
            {
                Dialogs.Info(Window.GetWindow(this), Words.Get("Check the custom size"), Words.Get("Enter a number of zero or more, such as 1.5. The size must be below 8 EB."));
                return;
            }
            using var history = new ScanHistory.BackgroundRun(Words.Get("Duplicate search"), _target);
            var result = await SearchLocations(_target, min);
            await history.FinishAsync(result.Status, result.Detail);
        }

        async Task<(string Status, string Detail)> SearchLocations(string target, long min)
        {
            string[] paths = ScanSet.Parts(target).Where(path => !IgnoredPaths.Current.Hides(path)).ToArray();
            if (paths.Length == 0)
            {
                _main.Toast(IgnoredPaths.Reason);
                return ("Stopped", IgnoredPaths.Reason);
            }
            target = string.Join("|", paths);
            var scan = Settings.Current.ScanOptionsFor(target);
            bool useSaved = Settings.Current.ReopenLastScan;
            scan.UseSavedDriveIndex = useSaved;
            scan.HistoryName = "Index locations for duplicates";
            bool useExisting = UseExistingScan.IsChecked == true;
            bool skip = SkipSystem.IsChecked == true, driveReads = Settings.Current.DuplicatesFromDrive;
            _cts = new CancellationTokenSource();
            var pause = _pause = new WorkPause();
            _progress = new DupProgress();
            var token = _cts.Token;
            var progress = _progress;
            ScopeButton.IsEnabled = false;
            UseExistingScan.IsEnabled = false;
            using var button = new Controls.RunningButton(FindBtn, _cts, Words.Get("Stop"), StopSearchNow);
            var live = _live = new LiveResults();
            _groups = new List<DuplicateGroup>();
            _rows = live.Rows;
            _searchTree = null;
            _scanSourceNote = null;
            Results.ItemsSource = _rows;
            ResultSummary.Text = "";
            ShowState(false, Words.Get("Searching for duplicates"), Words.Get("Matching files will appear here as they are found."));
            UpdateSelection();
            _searchLocations = ScanSet.Describe(target);
            _scanProgress = new ScanProgress { Pause = pause };   // the locations read first pause with the search
            var scanProgress = _scanProgress;
            progress.Stage = Words.Get("Checking installed app folders");
            using var turn = _main.ScheduleWork("dupes", "Find duplicates in " + _searchLocations, token);
            ProgressPanel.Visibility = Visibility.Visible;
            if (turn.Waiting)
            {
                StageText.Text = Words.Get("Queued");
                SearchPath.Text = _searchLocations;
                _searchEstimate.Reset();
                Loading.SetHeld(Progress, false);
                Progress.IsIndeterminate = true;
                ProgressPercent.Text = ProgressText.Text = "";
            }
            var sw = new System.Diagnostics.Stopwatch();
            FileTree newIndex = null;
            int version = 0;
            try
            {
                if (!await turn.Ready) throw new OperationCanceledException();
                token.ThrowIfCancellationRequested();
                sw.Start();
                _timer.Start();
                UpdateProgress();
#if TESTS
                var appsLoading = WaitForTest?.Invoke(token) ?? AppState.I.AppsLoading;
#else
                var appsLoading = AppState.I.AppsLoading;
#endif
                if (appsLoading != null && !appsLoading.IsCompleted)
                {
                    var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (token.Register(() => stopped.TrySetResult(true)))
                        await Task.WhenAny(appsLoading, stopped.Task);
                }
                token.ThrowIfCancellationRequested();
                if (appsLoading != null) await appsLoading;
                var programFolders = AppState.I.Apps.All.SelectMany(a => new[] { a.DiskFolder, a.Folder }).Where(p => !string.IsNullOrEmpty(p))
                    .ToArray();
                // A saved tree is a dated list. The regular search checks the drive for current files.
                progress.Stage = Words.Get("Checking existing scans");
                var index = useExisting ? await ToolFileSource.OpenIndex(scan, null, useSaved, token)
                    : new ToolFileSource.Index { Missing = target };
                token.ThrowIfCancellationRequested();
                if (index.Tree == null)
                {
                    progress.Stage = Words.Get("Reading the selected locations");
                    scan.Path = index.Missing;
                    newIndex = await Task.Run(() =>
                    {
                        if (ScanSet.IsSet(scan.Path)) scanProgress.Live = new LiveScan(scan.Path, trackFolders: false);
                        try { return index.Scan(target, scan, scanProgress, token); }
                        finally { scanProgress.Live = null; }
                    }, token);
                    token.ThrowIfCancellationRequested();
                }
                var tree = index.Tree;
                var scopes = paths.Select(tree.FindByPath).ToArray();
                var missing = paths.Where((_, i) => scopes[i] < 0 || !tree.IsDir(scopes[i]) || !tree.IsAlive(scopes[i])).ToArray();
                if (missing.Length > 0) throw new IOException("Could not read these locations:\n" + string.Join("\n", missing));
                if (tree != newIndex) _scanSourceNote = index.DateLabel;
                if (newIndex != null || tree.FromCache) _main.RememberToolScan(newIndex ?? tree, save: false);
                _searchTree = tree;
                version = tree.Version;
                var all = await Task.Run(() => WorkPause.Run(pause, () =>
                {
                    if (tree != newIndex)
                        foreach (string path in paths)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!Directory.Exists(path)) throw ScanUnavailableException.ForPath(path);
                        }
                    var volumes = paths.GroupBy(VolumeInfo.GetVolumeRoot, StringComparer.OrdinalIgnoreCase).Select(g => VolumeInfo.ForPath(g.First()));
                    var opt = DupOptions.For(volumes, min, skip);
                    opt.ReadFromDrive = driveReads;
                    var safety = new DuplicateSafety(programFolders.Concat(DuplicateFinder.SystemFolders()));
                    bool firstMatch = true;
                    opt.MatchFound = (first, copy, newSet) =>
                    {
                        live.Found(first, copy, newSet, safety, tree);
                        if (!firstMatch) return;
                        firstMatch = false;
                        // Paint the first pair promptly even if hundreds more have arrived before this callback.
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (_live == live) UpdateProgress(firstPair: true); }));
                    };
                    return DuplicateFinder.Find(tree, scopes, opt, progress, token);
                }), token);
                if (version != tree.Version) return ScanChanged();
                if (_live == live)
                {
                    _groups = all;
                    ShowResults(pause.Without(sw.Elapsed));
                }
                return ("Completed", $"{all.Count:N0} duplicate sets, {Format.Bytes(all.Sum(g => g.Wasted))} in extra copies. {progress.Done:N0} files checked, {Format.Bytes(progress.BytesHashed)} read." +
                    (_scanSourceNote == null ? "" : " " + _scanSourceNote + "."));
            }
            catch (OperationCanceledException)
            {
                if (_live == live && _searchTree != null && _searchTree.Version != version) return ScanChanged();
                if (_live == live)
                {
                    live.Drain(this, finishing: true);
                    ShowResults(pause.Without(sw.Elapsed), stopped: true);
                }
                return ("Stopped", $"{progress.Stage}. {progress.Done:N0} files checked, {Format.Bytes(progress.BytesHashed)} read.");
            }
            catch (Exception ex)
            {
                if (_live == live)
                {
                    live.Drain(this, finishing: true);
                    if (_groups.Count > 0) ShowResults(pause.Without(sw.Elapsed), stopped: true);
                    else ShowState(false, Words.Get("Search interrupted"), Words.Get("Press Find duplicates to try again."));
                    Dialogs.Error(Window.GetWindow(this), Words.Get("Duplicate search failed"), ex.Message);
                }
                return ("Failed", ex.Message);
            }
            finally
            {
                if (newIndex != null && !_main.IsClosed) _main.RememberToolScan(newIndex, save: true);
                _timer.Stop();
                ProgressPanel.Visibility = Visibility.Collapsed;
                _cts.Dispose();
                _cts = null;
                _pause = null;
                _live = null;
                _progress = null;
                _scanProgress = null;
                LocationDetails.Show(null);
                _main.ShowToolActivity(this, "dupes", null);
                ScopeButton.IsEnabled = true;
                UseExistingScan.IsEnabled = true;
                FindBtn.IsEnabled = !string.IsNullOrEmpty(_target);
                UpdateSelection();
            }

            (string Status, string Detail) ScanChanged()
            {
                const string message = "The scan changed while finding duplicates. Start the search again.";
                if (_live == live)
                {
                    ClearResults();
                    ShowState(false, Words.Get("Scan changed"), message);
                }
                return ("Interrupted", message);
            }
        }

        void StopSearchNow()
        {
            _cts?.Cancel();
            if (_timer.IsEnabled) UpdateProgress();
            else StageText.Text = Words.Get("Stopping search…");
        }

        void Results_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var item = ListSelection.ItemAt(Results, e);
            if (!(item?.Content is DupRow row) || row.File == null) return;
            for (var hit = e.OriginalSource as Visual; hit != null && hit != item; hit = VisualTreeHelper.GetParent(hit) as Visual)
                if (hit is CheckBox) return;
            ShellOps.ShowInExplorer(row.File.Path);
        }

        readonly ProgressEstimate _searchEstimate = new ProgressEstimate();

        void UpdateProgress(bool firstPair = false)
        {
            var p = _progress;
            if (p == null) return;
            string stage = p.Stage;
            var file = p.CurrentFile;
            bool scanning = stage == "Reading the selected locations";
            string doing = file != null ? stage + " (" + Format.Bytes(file.Size) + ")" : stage;
            if (scanning && _scanProgress.Live == null && _scanProgress.Phase != "Starting")
                doing += " · " + _scanProgress.Phase;
            if (!scanning && _scanSourceNote != null) doing += " · " + _scanSourceNote;
            StageText.Text = _cts?.IsCancellationRequested == true ? Words.Get("Stopping search…") : _pause?.Paused == true ? "Paused. " + doing : doing;
            long candidates = Interlocked.Read(ref p.Candidates);
            double fraction = scanning ? _scanProgress.Fraction : p.Fraction;
            Progress.IsIndeterminate = scanning ? fraction < 0 : candidates == 0;
            Progress.Value = Math.Max(0, Math.Min(1, fraction));
            ProgressPercent.Text = Progress.IsIndeterminate ? "" : Progress.Value.ToString("P0");
            bool held = _pause?.Paused == true || _cts.IsCancellationRequested;
            Loading.SetHeld(Progress, held);
            string time = _searchEstimate.Update(Progress.IsIndeterminate ? -1 : fraction, held, scanning ? _scanProgress.Phase : stage);
            if (time.Length > 0) ProgressPercent.Text += " · " + time + " in this step";
            LocationDetails.Show(scanning ? _scanProgress.Live : null);
            string path = scanning ? _scanProgress.CurrentPath : stage == "Grouping files by size" ? p.GroupingPath : file?.Path;
            SearchPath.Text = string.IsNullOrEmpty(path) ? _searchLocations : path;
            ProgressText.Text = scanning ? $"{Interlocked.Read(ref _scanProgress.Files):N0} files listed"
                : candidates > 0 ? $"{Interlocked.Read(ref p.Sampled):N0} sampled, {Interlocked.Read(ref p.Done):N0} of {candidates:N0} files checked, {Format.Bytes(Interlocked.Read(ref p.BytesHashed))} read"
                : "";
            ProgressText.Visibility = ProgressText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            bool stopping = _cts.IsCancellationRequested;
            string detail = stage + (Progress.IsIndeterminate ? "" : " (" + ProgressPercent.Text + ")") +
                (ProgressText.Text.Length > 0 ? "   " + ProgressText.Text : "");
            _main.ShowToolActivity(this, "dupes", detail, StopSearchNow, stopping, fraction: Progress.IsIndeterminate ? -1 : Progress.Value,
                pause: _pause);
            if (!stopping) _live?.Drain(this, limit: firstPair ? 1 : 256);
        }

        void ShowResults(TimeSpan elapsed, bool stopped = false)
        {
            ListGroups();
            long wasted = _groups.Sum(g => g.Wasted);
            int copies = _groups.Sum(g => g.Files.Count);
            string scanNote = _scanSourceNote == null ? "" : " · " + _scanSourceNote;
            ResultSummary.Text = _groups.Count == 0 ? ""
                : $"{_groups.Count:N0} {(_groups.Count == 1 ? "set" : "sets")} containing {copies:N0} files, {Format.Bytes(wasted)} in extra copies" + (stopped ? " (stopped early)" : "") + scanNote;
            if (_groups.Count == 0) ShowState(false, stopped ? Words.Get("Search stopped") : Words.Get("No duplicates found"),
                stopped ? Words.Get("The search stopped before it finished checking these locations.") :
                    $"No copies matched these settings in the selected locations ({Format.Duration(elapsed)})." + scanNote);
            else ShowState(true);
            if (_cts == null) UpdateSelection();   // a search updates selection after it re-enables the controls
        }

        /// <summary>The sets in the chosen order, each followed by its copies.</summary>
        void ListGroups()
        {
            IOrderedEnumerable<DuplicateGroup> Order<T>(Func<DuplicateGroup,T> key, IComparer<T> comparer = null) =>
                _sort.Descending ? _groups.OrderByDescending(key, comparer) : _groups.OrderBy(key, comparer);
            var ordered = _sort.Key switch
            {
                "path" => Order(g => Path.GetFileName(g.Files[0].Path), StringComparer.CurrentCultureIgnoreCase),
                "modified" => Order(g => g.Files.Max(f => f.Modified)),
                "copies" => Order(g => g.Files.Count).ThenByDescending(g => g.Wasted),
                _ => Order(g => g.Wasted),
            };
            _rows = RowsOf(ordered).ToList();
            Results.ItemsSource = _rows;
        }

        /// <summary>Each set as a heading followed by its copies.</summary>
        IEnumerable<DupRow> RowsOf(IEnumerable<DuplicateGroup> groups)
        {
            foreach (var g in groups)
            {
                var header = new DupRow { IsHeader = true, Group = g };
                header.UpdateHeader(g.Files.Any(f => f.ProgramFile));
                yield return header;
                foreach (var f in g.Files) yield return FileRow(g, f);
            }
        }

        DupRow FileRow(DuplicateGroup g, DupFile f) =>
            new DupRow { Group = g, File = f, Title = f.Path, MarkChanged = UpdateSelection };

        void ApplyKeep(Func<IEnumerable<DupFile>, DupFile> keep)
        {
            foreach (var g in _groups)
            {
                var k = keep(g.Files);
                foreach (var f in g.Files)
                    f.Selected = f != k && !f.ProgramFile;
            }
            RefreshMarks();
        }

        void Select_Click(object sender, RoutedEventArgs e)
        {
            if (KeepRule.Choices[1].IsChecked == true) ApplyKeep(fs => fs.OrderBy(f => f.Modified).First());
            else if (KeepRule.Choices[2].IsChecked == true) ApplyKeep(fs => fs.OrderBy(f => f.Path.Length).ThenBy(f => f.Path).First());
            else ApplyKeep(fs => fs.OrderByDescending(f => f.Modified).First());
        }

        void ClearList_Click(object sender, RoutedEventArgs e)
        {
            if (_cts == null) ClearResults();
        }

        void Clear_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _groups)
                foreach (var f in g.Files) f.Selected = false;
            RefreshMarks();
        }

        void RefreshMarks()
        {
            foreach (var r in _rows) if (!r.IsHeader) r.RefreshMark();
            UpdateSelection();
        }

        void UpdateSelection()
        {
            foreach (var r in _rows) if (!r.IsHeader) r.RefreshKeep();
            int n = 0;
            long bytes = 0;
            bool allInGroup = false, hasMarks = false;
            foreach (var g in _groups)
            {
                int sel = g.Files.Count(f => f.Selected);
                hasMarks |= sel > 0;
                int removable = Math.Min(sel, g.Files.Count - 1);
                n += removable;
                bytes += removable * g.Size;
                if (sel == g.Files.Count && sel > 0) allInGroup = true;
            }
            SelectionText.Text = n == 0 ? Words.Get("Check the copies you want to change. One copy in each set stays.")
                : $"{n:N0} {(n == 1 ? "copy" : "copies")} to change ({Format.Bytes(bytes)})" + (allInGroup ? ". One copy will be kept in each fully marked set." : "");
            ClearMarks.IsEnabled = hasMarks;
            ClearList.IsEnabled = _cts == null && _groups.Count > 0;
            RemoveBtn.IsEnabled = LinkBtn.IsEnabled = _cts == null && n > 0;
            ListSelection.ShowActions(CopyActions, RemoveBtn.IsEnabled);
            _ticked = n;
        }

        /// <summary>The first unselected copy stays. If all are selected, the first copy stays.</summary>
        static DupFile Keeper(DuplicateGroup g) => g.Files.FirstOrDefault(f => !f.Selected) ?? g.Files[0];

        int _ticked;

        /// <summary>To the Recycle Bin, or for good: the button offers both, as wherever files are listed.</summary>
        void Remove_Click(object sender, RoutedEventArgs e) =>
            Actions.DeleteMenu(RemoveBtn, _ticked, async () => await Remove(hardLink: false), async () => await Remove(hardLink: false, permanent: true));

        async void HardLink_Click(object sender, RoutedEventArgs e) => await Remove(hardLink: true);

        async Task Remove(bool hardLink, bool permanent = false)
        {
            var t = _searchTree;
            if (t == null || _cts != null) return;
            int otherVolume = 0;
            var plan = new List<KeyValuePair<DupFile, DupFile>>(); // (keeper, victim)
            var setOf = new Dictionary<DupFile, DuplicateGroup>();  // each copy's set, noted once (not looked for among all sets per copy)
            foreach (var g in _groups)
            {
                var keep = Keeper(g);
                if (!g.Files.Any(f => f.Selected && f != keep)) continue;
                var keepers = hardLink ? g.Files.Where(f => !f.Selected || f == keep)
                    .GroupBy(f => VolumeInfo.GetVolumeRoot(f.Path), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(v => v.Key, v => v.First(), StringComparer.OrdinalIgnoreCase) : null;
                foreach (var f in g.Files)
                {
                    if (!f.Selected || f == keep) continue;
                    var source = keep;
                    if (hardLink && !keepers.TryGetValue(VolumeInfo.GetVolumeRoot(f.Path), out source))
                    {
                        otherVolume++;
                        continue;
                    }
                    plan.Add(new KeyValuePair<DupFile, DupFile>(source, f));
                    setOf[f] = g;
                }
            }
            if (plan.Count == 0)
            {
                if (otherVolume > 0) Dialogs.Info(Window.GetWindow(this), Words.Get("Hard links need a copy on the same drive"),
                    Words.Get("Deselect a copy on each volume where you want to create hard links."));
                return;
            }
            long bytes = plan.Sum(p => setOf[p.Value].Size);
            var owner = Window.GetWindow(this);
            using var turn = _main.ScheduleWork("dupes", hardLink ? Words.Get("Link duplicate copies") : Words.Get("Remove duplicate copies"), operation: "remove-copies", resource: MainWindow.WorkResource.FileChanges);
            if (!await turn.Ready || _searchTree != t || _cts != null) return;
            foreach (var p in plan)
            {
                if (Safety.CanDelete(t, p.Value.Node, out string reason)) continue;
                Dialogs.Info(owner, Words.Get("Protected item"), p.Value.Path + "\n\n" + reason);
                return;
            }
            var risky = plan.FirstOrDefault(p => p.Value.ProgramFile || (hardLink && p.Key.ProgramFile));
            string warning = risky.Value == null ? "" : "\n\n" + (hardLink
                ? "An update that writes to a linked program file can change another installation."
                : "A game or app may stop working if it expects a file at the removed path.") + "\n" + risky.Value.Path;
            if (hardLink)
            {
                if (!Dialogs.Confirm(owner, Words.Get("Replace copies with hard links?"),
                        $"{plan.Count:N0} copies ({Format.Bytes(bytes)}) will be replaced by hard links to the kept copy. The file names stay in place on the same volume.\n\n" +
                        "Editing any linked copy changes all of them. SpaceTide compares the contents byte for byte before linking." + warning +
                        (otherVolume > 0 ? $"\n\n{otherVolume:N0} selected copies will be skipped because the kept copy is on another volume." : ""),
                        Words.Get("Replace with hard links"), danger: true, review: true, paths: plan.Select(p => p.Value.Path).ToArray()))
                    return;
            }
            else if (!Dialogs.Confirm(owner, permanent ? Words.Get("Delete copies permanently?") : Words.Get("Move copies to the Recycle Bin?"),
                         $"{plan.Count:N0} copies ({Format.Bytes(bytes)}) will be " + (permanent ? "deleted permanently. This cannot be undone." : "moved to the Recycle Bin.") +
                         " The copy marked 'keep' in each set stays where it is." + (permanent ? Actions.ErasedNote(plan.Select(p => p.Value.Path)) : "") +
                         "\n\nEach copy is compared byte-for-byte with the kept file first." + warning,
                         permanent ? Words.Get("Delete permanently") : Words.Get("Move to Recycle Bin"), danger: true, review: true, paths: plan.Select(p => p.Value.Path).ToArray()))
                return;

            using var stop = new CancellationTokenSource();
            using var busy = _main.ShowBusy("dupes", hardLink ? Words.Get("Verifying and linking duplicates...") : Words.Get("Verifying duplicates..."), stop.Cancel);
            IntPtr hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
            var done = new List<DupFile>();
            var failed = new List<string>();
            int deletedByShell = 0;
            using var history = Actions.History("Duplicates");
            await Task.Run(() =>
            {
                var verifier = new DuplicateFinder.CopyVerifier();
                var action = hardLink ? DuplicateFinder.CopyAction.HardLink : permanent ? DuplicateFinder.CopyAction.Delete : DuplicateFinder.CopyAction.Verify;
                void ProcessCopy(KeyValuePair<DupFile, DupFile> pair)
                {
                    if (!verifier.Act(pair.Key.Path, pair.Value.Path, setOf[pair.Value].Size, action, t, out string reason, pair.Key.Node, pair.Value.Node))
                        throw new IOException(reason);
                }
                if (hardLink || permanent)
                {
                    foreach (var p in plan)
                    {
                        if (stop.IsCancellationRequested) break;
                        try { ProcessCopy(p); }
                        catch (Exception ex) { failed.Add(p.Value.Path + ": " + ShellRecycle.Failure(ex)); continue; }
                        done.Add(p.Value);
                        history.Record(hardLink ? FileHistory.Linked : FileHistory.Deleted, p.Value.Path, setOf[p.Value].Size, p.Key.Path);
                    }
                }
                else
                {
                    var byPath = plan.ToDictionary(p => p.Value.Path, StringComparer.Ordinal);
                    string error = ShellRecycle.Run(byPath.Keys.ToArray(), hwnd, (path, recycled) =>
                    {
                        var p = byPath[path];
                        if (!recycled) deletedByShell++;
                        done.Add(p.Value);
                        history.Record(recycled ? FileHistory.Recycled : FileHistory.Deleted, path, setOf[p.Value].Size, p.Key.Path);
                    }, path =>
                    {
                        ProcessCopy(byPath[path]);
                        return true;
                    }, failed: (path, reason) => failed.Add(path + ": " + reason), stop: stop.Token);
                    if (error != null) failed.Add(error);
                }
                if (stop.IsCancellationRequested && done.Count < plan.Count)
                    failed.Add("Stopped. Remaining copies were left in place.");
            });
            busy.Dispose();
            t = AppState.I.Tree;

            long freed = 0;
            var gone = new List<int>(done.Count);
            var touched = new HashSet<DuplicateGroup>();
            foreach (var f in done)
            {
                var g = setOf[f];
                freed += g.Size;
                touched.Add(g);
                // the entry the search found, in the scan it ran on; by path when the scan shown now is another one
                // (it can be refreshed in between)
                int node = t == null ? -1 : ReferenceEquals(t, _searchTree) && f.Node >= 0 && f.Node < t.Count ? f.Node : t.FindByPath(f.Path);
                if (node >= 0 && !t.IsDir(node) && t.IsAlive(node))
                {
                    if (hardLink)
                    {
                        t.AdjustFile(node, 0, 0);
                        t.Flags[node] |= NodeFlags.LinkDuplicate;
                    }
                    else gone.Add(node);
                }
            }
            t?.RemoveMany(gone);     // files only, so none inside another
            var doneSet = new HashSet<DupFile>(done);
            foreach (var g in touched) g.Files.RemoveAll(doneSet.Contains);
            _groups.RemoveAll(g => g.Files.Count < 2);
            AppState.I.NotifyDataChanged();
            ShowResults(TimeSpan.Zero);
            if (deletedByShell > 0) _main.Toast($"Recycled {done.Count - deletedByShell:N0} copies and permanently deleted {deletedByShell:N0}");
            else if (done.Count > 0) _main.Toast((hardLink ? "Linked " : permanent ? "Deleted " : "Recycled ") + done.Count.ToString("N0") + " duplicate(s), " + Format.Bytes(freed) + (hardLink || permanent ? " freed" : " moved to the Recycle Bin"));
            if (failed.Count > 0)
                Dialogs.Info(owner, Words.Get("Some copies were skipped"), string.Join("\n", failed.Take(12)) + (failed.Count > 12 ? $"\n... and {failed.Count - 12} more" : ""));
        }
    }
}
