using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    /// <summary>What the Recover page says of a file, best first (the State column sorts by it).</summary>
    public enum RecoverState { Restored, InBin, Whole, WholeByStructure, InPoint, AsOfPoint, CannotCheck, Partly, SavedInPart, Checking, NotChecked, Erased, Broken, NotRead, NameOnly, FoundRecord }

    public sealed class RecoverRow : INotifyPropertyChanged
    {
        internal RecoverySource Source;
        internal int PreviewRecord = -1;
        public int File = -1;                   // which of the search's files; -1: an item of the Recycle Bin (or a made-up row)
        public int Deletion = -1;               // or: which deletion of Windows' record of changes - a file whose own record is gone
        public int Found = -1;                  // or: which of the files found in the drive's free space
        /// <summary>What the page keeps of a row by: its file, its deletion, or its place among the files found.</summary>
        public int Key => File >= 0 ? File : Found >= 0 ? int.MinValue + Found : -2 - Deletion;
        public RecycleBinList.Item BinItem;
        public string Name { get; set; }
        // A page can contain 20,000 records. Resolve paths and format cell values when they are displayed.
        string _sizeText, _whenText, _whenTip, _folder;
        public string SizeText => _sizeText ??= Format.Bytes(Bytes);
        bool HasDeletedTime => Deletion >= 0 || (File >= 0 && Source?.Search?.Files.DeletedAt[File] > 0);
        public string WhenText
        {
            get => _whenText ??= When <= 0 ? "Unknown" : (HasDeletedTime ? "deleted " : "changed ") + Format.Age(When);
            set => _whenText = value;
        }
        public string WhenTip
        {
            get
            {
                if (_whenTip != null || (File < 0 && Deletion < 0)) return _whenTip;
                if (Deletion >= 0) return _whenTip = "Deleted " + DeletedFiles.Day(When, true);
                var files = Source?.Search?.Files;
                if (files == null) return null;
                return _whenTip = (HasDeletedTime ? "Deleted " + DeletedFiles.Day(files.DeletedAt[File], true) + "; l" : "When it was deleted is not recorded. L")
                    + "ast changed " + DeletedFiles.Day(files.Modified[File], true);
            }
            set => _whenTip = value;
        }
        internal string OriginalPath()
        {
            if (!string.IsNullOrEmpty(BinItem.Original)) return BinItem.Original;
            var files = Source?.Search?.Files;
            if (files == null || File < 0 && Deletion < 0) return null;
            string path = File >= 0 ? files.PathOf(File, out int kind) : Recovery.PathOfGone(files, Deletion, out kind);
            return kind == DeletedFiles.PathLost ? null : path;
        }

        public string Folder
        {
            get
            {
                if (_folder != null || (File < 0 && Deletion < 0)) return _folder;
                var files = Source?.Search?.Files;
                if (files == null) return null;
                string path = File >= 0 ? files.PathOf(File, out int kind) : Recovery.PathOfGone(files, Deletion, out kind);
                return _folder = kind == DeletedFiles.PathLost ? Source.Volume.Root + " (folder unknown)" : System.IO.Path.GetDirectoryName(path);
            }
            set => _folder = value;
        }
        internal bool IsFolder;
        Geometry _icon;
        Brush _iconBrush;
        public Geometry Icon
        {
            get => _icon ??= Visuals.Icon(IsFolder ? "IcFolder" : "IcFile");
            set => _icon = value;
        }
        public Brush IconBrush
        {
            get => _iconBrush ??= IsFolder ? Theme.Live("Text2") : Visuals.CategoryBrush(FileTypes.OfName(Name));
            set => _iconBrush = value;
        }
        public string StateText { get; private set; }
        public Brush StateBrush { get; private set; }
        public string StateTip { get; private set; }
        public RecoverState State { get; private set; }
        /// <summary>What the list said of it when it was checked, before anything was restored.</summary>
        public string StateTextWhenChecked { get; private set; }
        public long Bytes, When;                // what the columns sort by

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>How large it is - known from the start, or (a file whose record is gone) once a restore point has it.</summary>
        public void Size(long bytes, bool known = true)
        {
            Bytes = bytes;
            _sizeText = known ? null : "";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }

        /// <summary>What the list says of the file from now on; <paramref name="tip"/>: how that is known, in a sentence.
        /// <paramref name="share"/>: of a file that is there in part, how much (percent; -1: not known).
        /// <paramref name="asOf"/>: of a file taken from a restore point as it was then, the day of that point.</summary>
        public void Set(RecoverState state, string tip = null, int share = -1, string asOf = null)
        {
            State = state;
            StateTip = tip;
            switch (state)
            {
                case RecoverState.Restored: StateText = Words.Get("Restored"); StateBrush = Theme.Live("Success"); break;
                case RecoverState.InBin: StateText = Words.Get("Ready to restore"); StateBrush = Theme.Live("Success"); break;
                case RecoverState.Whole: StateText = Words.Get("Complete"); StateBrush = Theme.Live("Success"); break;
                case RecoverState.WholeByStructure: StateText = Words.Get("Looks complete"); StateBrush = Theme.Live("Success"); break;
                case RecoverState.InPoint: StateText = Words.Get("In a restore point"); StateBrush = Theme.Live("Success"); break;
                case RecoverState.AsOfPoint: StateText = "Version from " + (asOf ?? "a restore point"); StateBrush = Theme.Live("Success"); break;
                case RecoverState.NameOnly: StateText = Words.Get("Name only"); StateBrush = Theme.Live("Muted"); break;
                case RecoverState.CannotCheck: StateText = Words.Get("Could not verify"); StateBrush = Theme.Live("Warning"); break;
                case RecoverState.Partly: StateText = share >= 0 ? $"Partial ({share}%)" : Words.Get("Partial"); StateBrush = Theme.Live("Warning"); break;
                case RecoverState.SavedInPart: StateText = share >= 0 ? $"Partially saved ({share}%)" : Words.Get("Partially saved"); StateBrush = Theme.Live("Warning"); break;
                case RecoverState.FoundRecord: StateText = Words.Get("Reading file record"); StateBrush = Theme.Live("Text2"); break;
                case RecoverState.Checking: StateText = Words.Get("Checking..."); StateBrush = Theme.Live("Text2"); break;
                case RecoverState.NotChecked: StateText = Words.Get("Not checked yet"); StateBrush = Theme.Live("Text2"); break;
                case RecoverState.Erased: StateText = Words.Get("Erased"); StateBrush = Theme.Live("Muted"); break;
                case RecoverState.Broken: StateText = Words.Get("Overwritten"); StateBrush = Theme.Live("Muted"); break;
                default: StateText = Words.Get("Could not read"); StateBrush = Theme.Live("Muted"); break;
            }
            if (state != RecoverState.Restored && state != RecoverState.SavedInPart && state != RecoverState.Checking) StateTextWhenChecked = StateText;
            var changed = PropertyChanged;
            if (changed == null) return;
            changed(this, new PropertyChangedEventArgs(nameof(StateText)));
            changed(this, new PropertyChangedEventArgs(nameof(StateBrush)));
            changed(this, new PropertyChangedEventArgs(nameof(StateTip)));
        }
    }

    /// <summary>
    /// Recover: deleted files that can still be had back.  Two kinds, kept apart because what can be promised
    /// differs: items in the Recycle Bin are put back exactly as they were; files deleted for good are looked for in
    /// the drive's own records (administrator rights), and each is read from the drive in full and judged by what it
    /// holds before the page calls it complete.  A file that is no longer whole but still there in part is said to
    /// be just that, with how much of it is left; what is left is saved only when asked for, and into a folder of
    /// its own - never among the complete files.  Where Windows keeps restore points of the drive, a file that the
    /// drive itself no longer holds whole is looked for in them, and so are the deleted files of which only Windows'
    /// record of changes still knows the name.  Restoring writes to a folder on another drive, never to the drive
    /// a file was deleted from - there every byte written could land on a file being looked for.  The page deletes
    /// nothing and changes nothing on the drive it looks at.
    /// </summary>
    public partial class RecoverView : UserControl, IActivatable, IDetachable
    {
        int MaxRows = Settings.Current.PageSize(PagedList.Recover);
        int _configuredPageSize = Settings.Current.PageSize(PagedList.Recover);
        readonly Stack<RecoveryCursor[]> _pageStarts = new Stack<RecoveryCursor[]>();
        RecoveryCursor[] _nextPage;
        List<RecoverRow> _simpleRows;
        int _simpleOffset;
        readonly MainWindow _main;
        readonly GridColumns _columns;
        readonly HeaderSort _sort;
        readonly TypingPace _searchDelay;
        TextFilter _pendingFilter;
        RecoverySource[] _sources = Array.Empty<RecoverySource>();
        string _target;
        int _binVersion;
        bool _detached;
        Task _work = Task.CompletedTask;
        readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        bool HasSearch => _sources.Any(source => source.Search != null);
        /// <summary>From a search until the page lets go of it, SpaceTide saves nothing of its own on the drives searched.</summary>
        IDisposable _writeHold;
        /// <summary>The drives of the last search (null before one).</summary>
        List<string> _heldRoots;
        List<RecoverRow> _shown = new List<RecoverRow>();
        CancellationTokenSource _checking;
        Task _checkTask = Task.CompletedTask;
        bool _ready;
#if TESTS
        bool _demo;
        bool _madeUp;       // screenshots and the trial on a made-up drive: no real drive is looked at
#else
        const bool _demo = false, _madeUp = false;
#endif

        public RecoverView(MainWindow main)
        {
            _main = main;
            _searchDelay = new TypingPace(250, () =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Rebuild();
                _searchDelay.Took(clock.ElapsedMilliseconds);
            });
            InitializeComponent();
            Pages.Turn += TurnPage;
            Pages.Previous.ToolTip = Words.Get("Previous page of matching files");
            Pages.Next.ToolTip = Words.Get("Next page of matching files");
            BrowseArea.SetListMinimum(96); // Keep the list header and several files visible alongside the damage map.
            BrowseArea.ExtraContentHeight = () => Math.Max(0, DriveProgress.DesiredSize.Height - DriveScroll.DesiredSize.Height);
            ScanTable.IsVisibleChanged += (s, e) => FitDriveDetails();
            DriveProgress.SizeChanged += (s, e) => FitDriveDetails();
            SearchTools.SizeChanged += (s, e) => FitDriveDetails();
            BrowseArea.SizeChanged += (s, e) => FitDriveDetails();
            PathCopy.Attach<RecoverRow>(List, row => row.OriginalPath());
            _columns = new GridColumns(List, "recover")
                .Add(NameColumn, "name", min: 180, max: 380, texts: () => _shown.Select(r => r.Name), pad: 22 + 28)
                .Add(SizeColumn, "size", min: 78, max: 120, texts: () => _shown.Select(r => r.SizeText), semiBold: true)
                .Add(StateColumn, "state", min: 150, max: 230, texts: () => _shown.Select(r => r.StateText), semiBold: true)
                .Add(WhenColumn, "when", min: 110, max: 170, texts: () => _shown.Select(r => r.WhenText))
                .Add(FolderColumn, "folder", min: 180);
            _sort = new HeaderSort(List, (key, descending) => ApplySort())
                .Column(NameColumn, "name", descendingFirst: false)
                .Column(SizeColumn, "size", descendingFirst: true)
                .Column(StateColumn, "state", descendingFirst: false)
                .Column(WhenColumn, "when", descendingFirst: true)
                .Column(FolderColumn, "folder", descendingFirst: false);
            _sort.Set("when", true);
            _checkRefresh.Tick += (s, e) => RefreshChecks();
            IsVisibleChanged += (s, e) => UpdateWriteHold();
            _ready = true;
            Rebuild();
            UpdateFreeSpaceButton();
        }

        /// <summary>
        /// The drives of the last search stay held (AppData.HoldWrites) while this page is on screen and while its search
        /// runs: leaving Recover lets SpaceTide save its own data there again, and coming back holds them again.
        /// </summary>
        void UpdateWriteHold()
        {
            bool wanted = !_detached && _heldRoots != null && (IsVisible || !_work.IsCompleted);
            if (wanted && _writeHold == null) _writeHold = AppData.HoldWrites(_heldRoots);
            else if (!wanted && _writeHold != null)
            {
                var held = _writeHold;
                _writeHold = null;
                held.Dispose();
            }
        }

        public void Detach()
        {
            _detached = true;
            _main.ShowToolActivity(this, "recover", null);
            _main.ShowToolActivity(this, "recover", null, operation: "file-checks");
            _lifetime.Cancel();
            _writeHold?.Dispose();
            _writeHold = null;
            _automaticChecks = false;
            _checking?.Cancel();
            _checkRefresh.Stop();
            _searchDelay.Stop();
            _columns.Detach();
            var sources = _sources;
            Task.WhenAll(_checkTask, _work).ContinueWith(_ =>
            {
                foreach (var source in sources) source.ClearSearch();
            });
        }

        public void Activated()
        {
            if (_madeUp || _detached) return;
            if (_configuredPageSize != Settings.Current.PageSize(PagedList.Recover))
            {
                MaxRows = _configuredPageSize = Settings.Current.PageSize(PagedList.Recover);
                Rebuild();
            }
            if (InitialLocations != null) LoadInitialLocations();
            else if (!_switching && !_choosing && BinSources.Length > 0) _ = LoadBins(BinSources);
        }

        /// <summary>What this drive does with deleted files - said before anyone counts on getting one back.</summary>
        void ShowNotice()
        {
            bool deleted = ShowDeleted.IsChecked == true;
            var sources = _resultDrive == null ? _sources : _sources.Where(OnResultDrive).ToArray();
            bool multiple = sources.Length > 1;
            bool? erases =
#if TESTS
                _demo ? _demoErases :
#endif
                multiple ? sources.Any(source => source.ErasesDeleted == true) : sources.FirstOrDefault()?.ErasesDeleted;
            bool needsAdmin = deleted && !_madeUp && !Elevation.IsAdministrator;
            string text;
            if (!deleted)
                text = Words.Get("Restore items to their original locations. Files deleted from removable or network drives may have skipped the Recycle Bin.");
            else if (needsAdmin)
                text = Words.Get("Restart as administrator to search the drive for permanently deleted files.");
            else if (multiple)
            {
                text = Words.Get("Save recovered files to a drive outside this selection.");
                if (erases == true)
                    text += " Deleted data may already be erased on " + string.Join(", ", sources.Where(source => source.ErasesDeleted == true).Select(source => source.Volume.Root)) + ".";
            }
            else if (erases == true)
                text = "This drive can erase deleted files within seconds. " +
                       Words.Get("SpaceTide checks each file to see what remains.");
            else if (erases == false)
                text = "Deleted files may still be recoverable until their space is reused. " +
                       "Avoid saving anything to this drive until recovery is finished.";
            else
                text = Words.Get("SpaceTide could not tell whether this drive erases deleted data. It checks each file it finds.");
            if (deleted && !needsAdmin && multiple)
            {
                var searched = sources.Where(s => s.Search != null && s.Volume.IsNtfs).ToArray();
                int points = searched.Sum(s => s.Search.Points.Points.Count);
                if (points > 0)
                {
                    var drives = searched.Where(s => s.Search.Points.Points.Count > 0).Select(s => s.Volume.Root);
                    text += $" {points:N0} restore {(points == 1 ? "point" : "points")} found" +
                        (sources.Length <= 6 ? " on " + string.Join(", ", drives) + "." : " on searched drives.");
                }
                else if (searched.Length > 0) text += " No restore points found on searched NTFS drives.";
            }
            else if (deleted && !needsAdmin) text +=
#if TESTS
                _demo ? _demoPoints :
#endif
                string.Concat(sources.Select(PointsNote));
            if (deleted && sources.Any(source => source.Search?.UnreadableIndexBlocks > 0)) text += " Parts of the drive's file index could not be read. Some names may be missing.";
            long unreadable = sources.Sum(source => source.Free?.UnreadableClusters ?? 0);
            if (deleted && unreadable > 0) text += $" Unreadable free clusters: {unreadable:N0}.";
            if (deleted && !needsAdmin && sources.Any(source => source.Volume != null && AppData.IsOnDrive(source.Volume.Root)))
                text += " SpaceTide keeps its own data on this drive, so from a search until you leave Recover it saves nothing there.";
            NoticeText.Text = text;
            NoticeIcon.Data = Visuals.Icon(deleted && erases == true ? "IcAlert" : "IcInfo");
            NoticeIcon.Fill = Theme.Live(deleted && (erases == true || needsAdmin) ? "Warning" : "Text2");
            ElevateBtn.Visibility = needsAdmin ? Visibility.Visible : Visibility.Collapsed;
            Notice.Visibility = Visibility.Visible;
        }

        /// <summary>After a search: whether Windows keeps restore points of the drive - the one way back from a drive that erases.</summary>
        static string PointsNote(RecoverySource source)
        {
            var found = source.Search;
            var volume = source.Volume;
            if (found == null || volume == null || !volume.IsNtfs) return "";
            var points = found.Points.Points;
            if (points.Count == 0) return " No restore points were found for this drive.";
            return $" Found {points.Count:N0} restore {(points.Count == 1 ? "point" : "points")} for this drive. The newest is from {DeletedFiles.Day(points[0].Made, true)}. " +
                   "SpaceTide checks them for earlier copies.";
        }

        void Elevate_Click(object sender, RoutedEventArgs e) => _main.RequestElevation();

        // ------------------------------------------------------------------ looking for deleted files

        async void Find_Click(object sender, RoutedEventArgs e)
        {
            if (_demo || _sources.Length == 0 || _scanStop != null || !_work.IsCompleted || _switching) return;
            ShowDeleted.IsChecked = true;
            if (!Elevation.IsAdministrator) { _main.RequestElevation(); return; }
            await (_work = FindFiles());
            UpdateWriteHold();   // a search that ended while another page was shown lets go of its drives
        }

        async Task FindFiles()
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _scanStop = stop;
            _searchPause = new WorkPause();
            using var turn = _main.ScheduleWork("recover", "Find deleted files in " + ScanSet.Label(_target), stop.Token);
            using var button = new Controls.RunningButton(FindBtn, stop, StopSearchLabel, StopSearchAndChecks);
            FindBtn.ToolTip = Words.Get("Stop searching all selected drives and pause file checks. Results from finished drives stay available.");
            Locations.IsEnabled = false;
            LostBtn.IsEnabled = false;
            UpdateRecoveryActivity();
            // before anything of SpaceTide's own is written (this search's own history entry included)
            var held = _writeHold;
            _heldRoots = (_locations ?? _sources).Where(source => source.Volume != null).Select(source => source.Volume.Root).ToList();
            _writeHold = AppData.HoldWrites(_heldRoots);
            held?.Dispose();
            using var history = new ScanHistory.BackgroundRun("Search for deleted files", _target);
            try
            {
                if (!await turn.Ready) { await history.FinishAsync("Stopped", "Removed from queue."); return; }
                UpdateRecoveryActivity();
                if (!_checkTask.IsCompleted)
                {
                    ScanPanel.Visibility = Visibility.Visible;
                    ScanDetails.IsEnabled = false;
                    ScanTable.Visibility = Visibility.Collapsed;
                    CheckPanel.Visibility = Visibility.Collapsed;
                    DiscoveryProgress.Visibility = Visibility.Visible;
                    ScanTotals.Text = "";
                    ScanHeading.Text = "Finishing the current file check before searching…";
                }
                await DropSearch(stop.Token);
                if (_detached) return;
                if (stop.IsCancellationRequested) { ScanHeading.Text = "Search stopped before it began"; await history.FinishAsync("Stopped", ScanHeading.Text); return; }
                await SearchDrives(_locations ?? _sources, stop);
                int failed = _runs.Count(r => r.Error != null);
                await history.FinishAsync(stop.IsCancellationRequested ? "Stopped" : failed == _runs.Length ? "Failed" : failed > 0 ? "Partial" : "Completed",
                    string.Join(Environment.NewLine, _runs.Select(r => r.Source.Volume.Root + "  " +
                        (r.Error ?? (r.Source.Search == null ? "Stopped" : $"{r.Source.Candidates.Count:N0} candidates, {r.Source.Gone.Count:N0} journal entries")))));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { await history.FinishAsync("Stopped", "Search stopped."); }
            catch (Exception ex) { await history.FinishAsync("Failed", ex.Message); throw; }
            finally
            {
                // A check can still be returning from a drive read after discovery or its queue entry ends.
                try { if (stop.IsCancellationRequested) await _checkTask; }
                finally
                {
                    _scanStop = null;
                    _searchPause = null;
                    UpdateRecoveryActivity();
                    _scanResultsReady = false;
                    if (!_detached)
                    {
                        FindBtn.IsEnabled = Locations.IsEnabled = true;
                        DiscoveryProgress.Visibility = Visibility.Collapsed;
                        _ = Dispatcher.BeginInvoke(new Action(UpdateBar), DispatcherPriority.Background);
                    }
                }
            }
        }

        /// <summary>
        /// The long search: every free cluster of the drive is read for files that lie there whole.  It finds what
        /// has no record left - without names - and takes as long as reading the free space takes.  It can be
        /// stopped, and keeps what it found until then.
        /// </summary>
        async void Lost_Click(object sender, RoutedEventArgs e)
        {
            if (_demo || _freeStop != null || !HasSearch || _switching || !_checkTask.IsCompleted || !_work.IsCompleted) return;
            FindBtn.IsEnabled = Locations.IsEnabled = false;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var button = new Controls.RunningButton(LostBtn, stop, Words.Get("Stop"));
            try
            {
                _freeStop = stop;
                _work = FindFreeSpace(stop);
                UpdateBar();
                await _work;
            }
            finally
            {
                _freeStop = null;
                button.Dispose();
                if (!_detached)
                {
                    FindBtn.IsEnabled = Locations.IsEnabled = true;
                    UpdateBar();
                }
            }
        }

        CancellationTokenSource _freeStop;

        async Task FindFreeSpace(CancellationTokenSource stop)
        {
            var sources = FreeSources.ToArray();
            using var turn = _main.ScheduleWork("recover", "Search free space on " + ScanSet.Label(_target), stop.Token);
            if (!await turn.Ready || stop.IsCancellationRequested) return;
            foreach (var source in sources)
            {
                if (stop.IsCancellationRequested) break;
                try { await SearchFreeSpace(source, stop); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { if (!_detached) Dialogs.Error(Window.GetWindow(this), source.Volume.Root, ex.Message); }
            }
        }

        async Task SearchFreeSpace(RecoverySource source, CancellationTokenSource stop)
        {
            var found = source.Search;
            var volume = source.Volume;
            var previousFree = source.Free;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long shown = 0, marked = 0;
            string title = $"Searching the free space of {volume.Root}";
            var pause = new WorkPause();
            var activity = _main.StartActivity("recover", title, stop.Cancel, pause);
            using var stopping = stop.Token.Register(() => activity.SetStopping(true));
            // the drive from its first cluster to its last: filled as far as the search has come, with a mark where each file was found
            var bar = activity.AddDriveMap(out var latest);
            long firstCluster = found.FirstCluster, clusters = Math.Max(1, found.EndCluster - found.FirstCluster);
            using var history = new ScanHistory.BackgroundRun(Words.Get("Free-space search"), volume.Root);
            FreeSpace free = null;
            try
            {
                free = await Task.Run(() => WorkPause.Run(pause, () => found.SearchFreeSpace(stop.Token, (done, of, files) =>
                {
                    // (told a few times a second, not for every megabyte read)
                    long now = sw.ElapsedMilliseconds;
                    if (now - Interlocked.Read(ref shown) < 250) return;
                    Interlocked.Exchange(ref shown, now);
                    double part = of > 0 ? done / (double)of : 0;
                    double ran = pause.Without(sw.Elapsed).TotalMilliseconds;     // (the time it was paused is not search time)
                    string left = part > 0.02 ? ", about " + Format.Duration(TimeSpan.FromMilliseconds(ran * (1 - part) / part)) + " left" : "";
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string percent = of > 0 ? $" ({part:P0})" : "";
                        activity.Report($"{title}{percent}  {files:N0} {(files == 1 ? "file" : "files")} found{left}", of > 0 ? part : -1);
                        bar.Fill(part);
                    }));
                }, long.MaxValue, (cluster, bytes, type, pieces) =>
                {
                    // each file as it is found (a drive may hold a hundred thousand: not every one is drawn)
                    long now = sw.ElapsedMilliseconds;
                    if (now - Interlocked.Read(ref marked) < 30) return;
                    Interlocked.Exchange(ref marked, now);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        bar.Mark((cluster - firstCluster) / (double)clusters);
                        latest.Text = $"Just found: a .{type} of {Format.Bytes(bytes)}" + (pieces > 1 ? $", put together from {pieces} pieces" : "");
                    }));
                })));
            }
            catch (OperationCanceledException) { await history.FinishAsync("Stopped", "Free-space search stopped."); throw; }
            catch (Exception ex) { await history.FinishAsync("Failed", ex.Message); throw; }
            finally { _main.RemoveActivity(activity); }
            await history.FinishAsync(free.Stopped ? "Stopped" : "Completed", $"{free.Count:N0} files found in free space.");
            if (_detached || found != source.Search) return;        // another drive was picked meanwhile
            for (int k = 0; previousFree != null && k < previousFree.Count; k++)
            {
                source.Restored.Remove(int.MinValue + k);
                source.Outcomes.Remove(int.MinValue + k);
            }
            source.Free = free;
            Rebuild();
            _main.Toast(free.Count == 0 ? $"No file was found whole in the free space of {volume.Root}" + (free.Stopped ? " (stopped before the end)" : "")
                                        : $"{free.Count:N0} {(free.Count == 1 ? "file" : "files")} found in the free space of {volume.Root}" + (free.Stopped ? " (stopped before the end)" : ""));
        }

        // ------------------------------------------------------------------ the list

        void Where_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready || (_sources.Length == 0 && !_demo)) return;
            Rebuild();
        }

        void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (_ready) Rebuild();
        }

        void Search_TextChanged(object sender, EventArgs e)
        {
            _searchDelay.Stop();
            _pendingFilter = Search.ReadFilter(allWords: true, wildcards: true);
            if (_pendingFilter.Problem != null) Rebuild();
            else _searchDelay.Start();
        }

        static RecoverState StateOf(Recovery.Outcome o) =>
            o.Proof == Proof.RestorePoint ? (o.Copy.AsDeleted ? RecoverState.InPoint : RecoverState.AsOfPoint) : StateOf(o.Proof);

        static RecoverState GoneState(Recovery.Outcome outcome) =>
            outcome.Proof == Proof.NotRead && outcome.What.StartsWith("only its name", StringComparison.Ordinal) ? RecoverState.NameOnly : StateOf(outcome);

        /// <summary>The day of the restore point a file is taken from, for the list.</summary>
        static string AsOf(Recovery.Outcome o) =>
            o.Proof == Proof.RestorePoint ? DateTime.FromFileTimeUtc(o.Copy.From.Made).ToLocalTime().ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture) : null;

        static RecoverState StateOf(Proof p) =>
            p == Proof.InRecord || p == Proof.EveryByte ? RecoverState.Whole : p == Proof.Structure ? RecoverState.WholeByStructure :
            p == Proof.NoCheck ? RecoverState.CannotCheck : p == Proof.Partly ? RecoverState.Partly : p == Proof.Erased ? RecoverState.Erased : p == Proof.Broken ? RecoverState.Broken : RecoverState.NotRead;

        static string TipOf(Recovery.Outcome o)
        {
            if (o.Proof == Proof.Partly) return Recovery.InPart(o) + " Select the file for details about the damage.";
            if (o.Proof == Proof.RestorePoint)
                return o.What + "." + (o.OnDrive.Length > 0 ? " (On the drive itself: " + o.OnDrive + ".)" : " (The drive reused this file's record. Only the change journal still lists its name.)");
            if (o.Proof == Proof.NotRead && o.What.StartsWith("only its name", StringComparison.Ordinal)) return char.ToUpper(o.What[0]) + o.What.Substring(1) + ".";
            string how = o.Proof == Proof.EveryByte ? "The entire file was read and its checksums matched."
                       : o.Proof == Proof.InRecord ? "The complete file fits inside its file record."
                       : o.Proof == Proof.Structure ? "Read in full. The file structure passed its checks. Internal damage can still go undetected."
                       : o.Proof == Proof.NoCheck ? "Data remains, but the check could not confirm it belongs to this file."
                       : "";
            string older = o.Copy == null ? "" : " An earlier state of it, as it was on " + DeletedFiles.Day(o.Copy.From.Made) + Words.Get(", is in a restore point.");
            return (how + " " + (o.What.Length > 0 ? char.ToUpper(o.What[0]) + o.What.Substring(1) + "." : "")).Trim() + older;
        }

        bool Wanted(RecoverState s) =>
            StateAll.IsChecked == true ||
            (StateWhole.IsChecked == true && (s == RecoverState.Whole || s == RecoverState.WholeByStructure || s == RecoverState.InPoint || s == RecoverState.AsOfPoint || s == RecoverState.Restored || s == RecoverState.InBin)) ||
            (StatePart.IsChecked == true && (s == RecoverState.Partly || s == RecoverState.SavedInPart)) ||
            (StateOpen.IsChecked == true && (s == RecoverState.NotChecked || s == RecoverState.Checking || s == RecoverState.FoundRecord)) ||
            (StateGone.IsChecked == true && (s == RecoverState.Erased || s == RecoverState.Broken || s == RecoverState.NotRead || s == RecoverState.NameOnly));

        RecoverRow RowOf(string name, long bytes, long when, string whenText, string whenTip, string folder, bool isFolder = false) => Sized(new RecoverRow
        {
            Name = name,
            When = when,
            WhenText = whenText,
            WhenTip = whenTip,
            Folder = folder,
            IsFolder = isFolder,
        }, bytes);

        static RecoverRow Sized(RecoverRow row, long bytes)
        {
            row.Size(Math.Max(0, bytes), bytes >= 0);
            return row;
        }

        /// <summary>The rows of the tab on show, after the filters.</summary>
        void Rebuild(bool keepPage = false)
        {
            bool ready = _demo || _sources.Length > 0;
            if (!keepPage) ShowResultLocation();
            FilterArea.Visibility = List.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            if (!ready)
            {
                RestoreBtn.Visibility = CheckBtn.Visibility = Visibility.Collapsed;
                ShowEmpty("Choose where to look for deleted files", "Select a local drive or folder to see its Recycle Bin items.");
                return;
            }
            if (!keepPage)
            {
                _pageStarts.Clear();
                _simpleOffset = 0;
                SetDriveChoices();
                ReadDateFilter();
                ShowActiveFilters();
            }
            _simpleRows = null;
            _nextPage = null;
            Pages.Visibility = Visibility.Collapsed;
            var matcher = _pendingFilter ?? Search.ReadFilter(allWords: true, wildcards: true);
            _pendingFilter = null;
            if (DateError.Visibility == Visibility.Visible)
            {
                ShowRows(new List<RecoverRow>());
                ShowEmpty("Check the date range", matcher.Problem ?? "");
                return;
            }
            if (matcher.Problem == null)
            {
                bool firstResults = _shown.Count == 0;
                BuildResults(Search.Text.Trim().Length == 0 ? null : (Func<string, bool>)matcher.Matches);
                if (_shown.Count > 0 && (firstResults || !keepPage)) _columns.ContentChanged();
            }
            if (matcher.Problem != null)
            {
                _nextPage = null;
                _simpleRows = null;
                Pages.Visibility = Visibility.Collapsed;
                ShowRows(new List<RecoverRow>());
                ShowEmpty("Check the name filter", matcher.Problem);
            }
        }

        internal void ExclusionsChanged()
        {
            if (_sources.Length > 0) Rebuild();
        }

        void BuildResults(Func<string, bool> filter)
        {
#if TESTS
            if (_demo)
            {
                bool bin = ShowBin.IsChecked == true;
                ShowSimpleResults(_demoRows.Where(r => (r.State == RecoverState.InBin) == bin && InDateRange(r.When) &&
                    (bin || Wanted(r.State)) && (filter == null || filter(r.Name))).ToList());
                return;
            }
#endif
            if (_sources.Length == 0) return;
            var rows = new List<RecoverRow>();
            if (ShowBin.IsChecked == true)
            {
                foreach (var source in VisibleSources)
                foreach (var item in source.Bin.Items)
                {
                    if (!item.Present || !InDateRange(item.RecycledAt) || !source.Includes(item.Original) ||
                        IgnoredPaths.Current.Block(item.Original, item.IsFolder) != null) continue;
                    string name = System.IO.Path.GetFileName(item.Original.TrimEnd('\\'));
                    if (filter != null && !filter(name)) continue;
                    var row = RowOf(name, item.Size, item.RecycledAt, item.RecycledAt > 0 ? "recycled " + Format.Age(item.RecycledAt) : "Unknown", "Moved to the Recycle Bin " + DeletedFiles.Day(item.RecycledAt, true),
                                    System.IO.Path.GetDirectoryName(item.Original.TrimEnd('\\')), item.IsFolder);
                    row.Source = source;
                    row.BinItem = item;
                    row.Set(RecoverState.InBin, Words.Get("The item is in the Recycle Bin and can be restored to its original location."));
                    rows.Add(row);
                }
                rows.Sort((a, b) => b.When.CompareTo(a.When));
                ShowSimpleResults(rows);
                return;
            }
            else
            {
                AddDeletedPage(rows, filter);
                if (_nextPage == null && _pageStarts.Count == 0) AddPreviewRows(rows, filter);
            }
            ShowRows(rows);
        }

        void TurnPage(int direction)
        {
            if (_simpleRows != null)
            {
                int offset = _simpleOffset + direction * MaxRows;
                if (offset < 0 || offset >= _simpleRows.Count) return;
                _simpleOffset = offset;
                ShowSimpleResults(_simpleRows);
            }
            else
            {
                if (direction > 0 && _nextPage != null) _pageStarts.Push(_nextPage);
                else if (direction < 0 && _pageStarts.Count > 0) _pageStarts.Pop();
                else return;
                Rebuild(true);
            }
            if (_shown.Count > 0) List.ScrollIntoView(_shown[0]);
        }

        void ShowSimpleResults(List<RecoverRow> rows)
        {
            _simpleRows = rows;
            _simpleOffset = Math.Min(_simpleOffset, Math.Max(0, (rows.Count - 1) / MaxRows * MaxRows));
            UpdatePageButtons(_simpleOffset / MaxRows, rows.Count - _simpleOffset > MaxRows);
            ShowRows(rows.Count <= MaxRows ? rows : rows.GetRange(_simpleOffset, Math.Min(MaxRows, rows.Count - _simpleOffset)));
        }

        void ShowRows(List<RecoverRow> rows)
        {
            _listedChecks.Clear();
            foreach (var row in rows)
            {
                if (row.File < 0 && row.Deletion < 0) continue;
                _listedChecks.Add((row.Source, row.Key), row);
                if (row.Source.Checking.Contains(row.Key)) row.Set(RecoverState.Checking);
            }
            _shown = rows;
            List.ItemsSource = rows;
            if (!(_sort.Key == "when" && _sort.Descending) || rows.Any(r => r.PreviewRecord >= 0)) ApplySort();
            ShowNotice();
            bool bin = ShowBin.IsChecked == true;
            StateFilter.Visibility = bin ? Visibility.Collapsed : Visibility.Visible;
            if (rows.Count > 0) EmptyNote.Visibility = Visibility.Collapsed;
            else if (_pageStarts.Count > 0) ShowEmpty("No matches left on this page", "Use Previous to return to earlier matches.");
            else if (bin && (Search.Text.Trim().Length > 0 || _fromTime != long.MinValue || _throughTime != long.MaxValue))
                ShowEmpty("No matching Recycle Bin items", "Try a different date or name.");
            else if (bin) ShowEmpty("No Recycle Bin items in these locations", "Choose \"Permanently deleted\" to search outside the Recycle Bin.");
            else if (_scanStop != null && _runs?.Any(run => !run.Done && OnResultDrive(run.Source)) == true) ShowEmpty("Looking for deleted files…", "Matching files appear here as the drives are read.");
            else if (_runs != null && !VisibleSources.Any(s => s.Search != null)) ShowEmpty("No results from this search", "See the drive status above.");
            else if (!HasSearch && !_demo) ShowEmpty("Search for permanently deleted files", Elevation.IsAdministrator
                ? "Choose \"Look for deleted files\" to search the drive's file records. The search is read-only."
                : "Restart as administrator to search this drive.");
            else ShowEmpty("Nothing to show", !VisibleSources.Any(src => src.Candidates.Count + src.Gone.Count + (src.Free?.Count ?? 0) > 0) && !_demo ? "No recoverable file matched these locations."
                                                                              : "No file matches the filters above.");
            if (!_updatingRows) UpdateBar();
        }

        void ShowEmpty(string title, string text)
        {
            EmptyTitle.Text = title;
            EmptyText.Text = text;
            EmptyNote.Visibility = Visibility.Visible;
        }

        void ApplySort()
        {
            if (_shown.Count == 0) return;
            bool d = _sort.Descending;
            List<RecoverRow> Order<TKey>(Func<RecoverRow, TKey> key) => (d ? _shown.OrderByDescending(key) : _shown.OrderBy(key)).ToList();
            _shown = _sort.Key switch
            {
                "name" => Order(r => r.Name),
                "size" => Order(r => r.Bytes),
                "state" => Order(r => (int)r.State),
                "folder" => Order(r => r.Folder),
                _ => Order(r => r.When),
            };
            List.ItemsSource = _shown;
        }

        void List_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_updatingRows) UpdateBar(); }

        Recovery.Outcome _mapped;
        Recovery.DamageRange[] _ranges;
        int _range;

        void ShowDamage()
        {
            var row = List.SelectedItems.Count == 1 ? List.SelectedItem as RecoverRow : null;
            Recovery.Outcome result = null;
            if (row != null && (row.State == RecoverState.Partly || row.State == RecoverState.SavedInPart))
                row.Source?.Outcomes.TryGetValue(row.Key, out result);
            if (ReferenceEquals(_mapped, result)) return;
            _mapped = result;
            DamagePanel.Visibility = result == null ? Visibility.Collapsed : Visibility.Visible;
            _ranges = result?.Ranges().ToArray();
            if (result == null) { DamageMap.ShowDamage(0, null); return; }
            DamageTitle.Text = "Original file: " + row.Name;
            DamageMap.ShowDamage(result.Bytes, _ranges);
            bool located = _ranges.Length > 0;
            DamageMap.Visibility = RangeLine.Visibility = located ? Visibility.Visible : Visibility.Collapsed;
            DamageLegend.Text = located ? "Full-height marks show unavailable bytes. Lower marks show zeros that may be original. Unmarked bytes have no located damage."
                                        : Words.Get("The check found damage but could not locate it within the file.");
            if (result.Blanks.UnmappedFrom < result.Written)
                DamageLegend.Text += $" Further zero ranges from byte {result.Blanks.UnmappedFrom:N0} were counted without recording their positions.";
            _range = 0;
            if (located) ShowRange();
        }

        void ShowRange()
        {
            DamageMap.SelectRange(_range);
            RangeText.Text = (_ranges.Length > 1 ? $"Range {_range + 1:N0} of {_ranges.Length:N0}: " : "") + _ranges[_range];
            RangeText.ToolTip = "Byte offsets in the original file, starting at zero. Both endpoints are included.";
            RangeButtons.Visibility = _ranges.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            PrevRange.IsEnabled = _range > 0;
            NextRange.IsEnabled = _range + 1 < _ranges.Length;
        }

        void PrevRange_Click(object sender, RoutedEventArgs e) { if (_range > 0) { _range--; ShowRange(); } }
        void NextRange_Click(object sender, RoutedEventArgs e) { if (_range + 1 < _ranges.Length) { _range++; ShowRange(); } }

        List<RecoverRow> PickedRows()
        {
            if (List.SelectedItems.Count == 0) return new List<RecoverRow>();
            var set = new HashSet<RecoverRow>(List.SelectedItems.Cast<RecoverRow>());
            return _shown.Where(set.Contains).ToList();
        }

        IEnumerable<RecoverySource> FreeSources => _sources.Where(s => s.Search != null && s.WholeDrive && OnResultDrive(s) &&
            (_locations == null || _locations.Any(l => l.WholeDrive && l.Volume.Root == s.Volume.Root)));

        void UpdateFreeSpaceButton()
        {
            if (_freeStop != null) return;
            bool searched = FreeSources.Any() || _demo;
            bool deleted = ShowDeleted.IsChecked == true;
            bool checking = !_checkTask.IsCompleted;
            LostBtn.IsEnabled = searched && deleted && !checking && _work.IsCompleted && _scanStop == null;
            LostBtn.ToolTip = !searched ? Words.Get("Select a whole drive and use Look for deleted files first. Files found in free space have no original folder.")
                : !deleted ? Words.Get("Choose Permanently deleted to search free space.")
                : checking ? Words.Get("Wait for the deleted file checks to finish.")
                : "Reads free space on " + (_demo ? "the drive" : string.Join(", ", FreeSources.Select(source => source.Volume.Root))) +
                  " for complete files whose records are gone. " +
                  "Original names and folders are unavailable. You can stop the search at any time. " +
                  "An SSD may have already erased this data.";
        }

        /// <summary>The line under the list, and buttons that say what they act on.</summary>
        void UpdateBar()
        {
            bool bin = ShowBin.IsChecked == true, checking = !_checkTask.IsCompleted;
            UpdateFreeSpaceButton();
            int picked = List.SelectedItems.Count;
            ShowDamage();
            Picked.Text = _shown.Count == 0 ? "" : picked == 0 ? "Ctrl+click to select items, Shift+click for a range, or Ctrl+A for this page." : picked == 1 ? Words.Get("1 selected") : $"{picked:N0} selected";
            int checkedFiles = _sources.Sum(source => source.CheckedCount);
            int total = _sources.Sum(source => source.Candidates.Count + source.Gone.Count);
            bool more = checkedFiles < total;
            if (!_detached)
                _main.ShowToolActivity(this, "recover", checking ? $"Checking deleted files ({checkedFiles:N0} of {total:N0} checked)" : null,
                    PauseChecks, _checking?.IsCancellationRequested == true, operation: "file-checks",
                    recoveryDrives: checking ? _sources.Count(s => !s.CheckTask.IsCompleted) : 0, stopLabel: "Stop file checks",
                    fraction: total == 0 ? -1 : checkedFiles / (double)total, pause: checking ? _checkPause : null);
            bool resume = !_automaticChecks && _runs != null && (more || _scanStop?.IsCancellationRequested == false);
            ShowCheckProgress(checking, resume, checkedFiles, total);
            if (bin) CheckBtn.Visibility = Visibility.Collapsed;
            RestoreBtn.Visibility = _shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (bin)
            {
                Summary.Text =
#if TESTS
                    _demo ? _demoSummaryBin :
#endif
                    $"{_shown.Count:N0} {(_shown.Count == 1 ? "item" : "items")} on this page from {_resultDrive ?? ScanSet.Label(_target)} ({Format.Bytes(_shown.Sum(r => r.Bytes))})";
                Summary.ToolTip = Summary.Text;
                RestoreBtn.Content = picked == 0 ? "Restore all on this page" : picked == 1 ? "Restore item" : $"Restore {picked:N0} items";
                RestoreBtn.ToolTip = "Restore to the original location. If the name is already in use, the item stays in the Recycle Bin.";
                RestoreBtn.IsEnabled = _scanStop == null && _work.IsCompleted && _shown.Count > 0;
                return;
            }
            int open = 0, whole = 0, fromPoints = 0, maybe = 0, gone = 0, restored = 0, saved = 0, partly = 0;
            long wholeBytes = 0;
            foreach (var row in _shown)
            {
                switch (row.State)
                {
                    case RecoverState.NotChecked: open++; break;
                    case RecoverState.InPoint:
                    case RecoverState.AsOfPoint: fromPoints++; goto case RecoverState.Whole;
                    case RecoverState.WholeByStructure:
                    case RecoverState.Whole: whole++; wholeBytes += row.Bytes; break;
                    case RecoverState.Restored: restored++; break;
                    case RecoverState.SavedInPart: saved++; break;
                    case RecoverState.Partly: partly++; break;
                    case RecoverState.CannotCheck: maybe++; break;
                    case RecoverState.Erased:
                    case RecoverState.Broken:
                    case RecoverState.NotRead:
                    case RecoverState.NameOnly: gone++; break;
                }
            }

            int couldBeWhole = VisibleSources.Sum(source => source.CouldBeWhole), lostPart = VisibleSources.Sum(source => source.LostPart);
            int carved = VisibleSources.Sum(source => source.Free?.Count ?? 0);
            int listed = VisibleSources.Sum(source => source.Candidates.Count + source.Gone.Count), others = listed - couldBeWhole - lostPart;
            Summary.ToolTip =
#if TESTS
                _demo ? _demoSummary :
#endif
                $"{couldBeWhole:N0} deleted files could still be whole" + (lostPart > 0 ? $", {lostPart:N0} have lost some data" : "") +
                  (others > 0 ? $", {others:N0} may have copies in a restore point" : "") +
                  (VisibleSources.Any(source => source.Free != null) ? $", {carved:N0} found in free space{(VisibleSources.Any(source => source.Free?.Stopped == true) ? " (search stopped early)" : "")}" : "") +
                  (_shown.Count < listed + carved ? $" ({_shown.Count:N0} listed)" : "") +
                  (restored > 0 ? $", {restored:N0} restored" : "") + (saved > 0 ? $", {saved:N0} saved in part" : "") +
                  $". Checked: {whole:N0} complete ({Format.Bytes(wholeBytes)}{(fromPoints > 0 ? $"; {fromPoints:N0} of them from restore points" : "")}), {partly:N0} partial, {maybe:N0} cannot be checked, {gone:N0} unavailable. {open:N0} not checked yet";
            Summary.Text = $"{_shown.Count:N0} {(_shown.Count == 1 ? "file" : "files")} on this page" +
                (whole > 0 ? $", {whole:N0} complete" : "") + (partly > 0 ? $", {partly:N0} partial" : "") +
                (open > 0 ? $", {open:N0} awaiting a check" : "") + (gone > 0 ? $", {gone:N0} unavailable" : "") +
                (maybe > 0 ? $", {maybe:N0} cannot be checked" : "") +
                (restored + saved > 0 ? $", {restored + saved:N0} saved" : "");
            bool selected = picked > 0 && List.SelectedItems.Cast<RecoverRow>().Any(r => r.State == RecoverState.NotChecked);
            CheckBtn.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            CheckBtn.Content = checking ? "Check selected first" : $"Check {picked:N0} selected";
            CheckBtn.IsEnabled = CanStartCheck && (_checking?.IsCancellationRequested != true || !checking) && selected;
            // With nothing picked the button acts on the complete files - or, under "In part", on those: the two are never restored in one go unasked.
            bool part = picked == 0 && StatePart.IsChecked == true;
            int count = part ? partly : whole;
            string kind = part ? "partial" : "complete", action = part ? "Save" : "Restore";
            RestoreBtn.Content = picked > 0 ? $"Restore {picked:N0} selected…" : count == 0 ? $"{action} {kind} files…"
                : $"{action} {count:N0} {kind} {(count == 1 ? "file" : "files")}…";
            RestoreBtn.ToolTip = part ? $"Save recoverable parts to \"{Recovery.NotCompleteFolder}\" on another drive. A note lists what is missing from each file."
                               : "Choose a folder on another drive. SpaceTide reads back each copy and saves complete files in the destination. " +
                                 $"Files found in free space go in \"{Recovery.FoundFolder}\". " +
                                 $"Partial files go in \"{Recovery.NotCompleteFolder}\", unverified files in \"{Recovery.NotCheckedFolder}\", " +
                                 $"and earlier versions in \"{Recovery.AsOfPointFolder}\".";
            RestoreBtn.IsEnabled = _scanStop == null && _work.IsCompleted && !checking && (picked > 0 || (part ? partly > 0 : whole > 0));
        }

        // ------------------------------------------------------------------ checking

        static bool Complete(RecoverState s) => s == RecoverState.Whole || s == RecoverState.WholeByStructure || s == RecoverState.InPoint || s == RecoverState.AsOfPoint;

        /// <summary>The row says what was found of its file.</summary>
        static void Said(RecoverRow row, Recovery.Outcome o)
        {
            // (of a file whose record is gone, the size is known only once a restore point has it)
            if (row.Deletion >= 0 && o.Proof == Proof.RestorePoint) row.Size(o.Bytes);
            row.Set(row.Deletion >= 0 ? GoneState(o) : StateOf(o), TipOf(o), o.Share, AsOf(o));
        }

        // ------------------------------------------------------------------ restoring and putting back

        async void Restore_Click(object sender, RoutedEventArgs e)
        {
            if (_demo || _scanStop != null) return;
            if (ShowBin.IsChecked == true)
            {
                if (_work.IsCompleted) { await (_work = PutBack()); UpdateBar(); }
                return;
            }
            if (!HasSearch || !_work.IsCompleted || !_checkTask.IsCompleted) return;
            var rows = PickedRows();
            // what is there only in part is saved when it was asked for: by picking it, or from under "In part"
            bool inPart = rows.Count > 0 || StatePart.IsChecked == true;
            if (rows.Count == 0)
                rows = StatePart.IsChecked == true ? _shown.Where(r => r.State == RecoverState.Partly).ToList()
                                                   : _shown.Where(r => Complete(r.State)).ToList();
            rows = rows.Where(r => (r.File >= 0 || r.Deletion >= 0 || r.Found >= 0) && r.State != RecoverState.Restored && r.State != RecoverState.SavedInPart).ToList();
            if (rows.Count == 0) return;
            var owner = Window.GetWindow(this);
            string folder = FolderPicker.Pick(owner, Words.Get("Restore into a folder on another drive"));
            if (string.IsNullOrEmpty(folder)) return;
            if (IsSourceDrive(folder))
            {
                Dialogs.Info(owner, Words.Get("Choose a folder on another drive"),
                    $"Writing to this drive could overwrite files you want to recover. Choose a folder on a different drive, such as a USB drive.");
                return;
            }
            var restoring = RestoreRows(rows, folder, inPart);
            _work = restoring;
            var done = await restoring;
            UpdateBar();
            if (done.Restored + done.InPart > 0)
                _main.Toast((done.Restored > 0 ? $"Restored {done.Restored:N0} {(done.Restored == 1 ? "file" : "files")} ({Format.Bytes(done.Bytes)}) to {folder}" : $"Saved to {folder}") +
                            (done.InPart > 0 ? $"{(done.Restored > 0 ? "; " : ": ")}saved {done.InPart:N0} partial {(done.InPart == 1 ? "file" : "files")} in \"{Recovery.NotCompleteFolder}\"" : ""));
            if (done.Erased + done.Broken + done.NotWhole + done.Failed > 0)
                Dialogs.Info(owner, done.Restored + done.InPart > 0 ? Words.Get("Some files were not restored") : Words.Get("Nothing was restored"),
                    (done.Erased > 0 ? $"{done.Erased:N0} contained only zeros.\n" : "") +
                    (done.Broken > 0 ? $"{done.Broken:N0} were overwritten.\n" : "") +
                    (done.NotWhole > 0 ? $"{done.NotWhole:N0} can be partly recovered. Select them or choose \"In part\" to save what remains.\n" : "") +
                    (done.Failed > 0 ? $"{done.Failed:N0} could not be read or written ({done.FirstFailure}).\n" : "") +
                    "\nNo copies were saved for these items.");
            if (done.FirstPath != null) ShellOps.ShowInExplorer(done.FirstPath);
        }

        sealed class Restoring
        {
            public int Restored, InPart, Erased, Broken, NotWhole, Failed;
            public long Bytes;
            public string FirstPath, FirstFailure;
        }

        /// <summary>Writes the rows' files into <paramref name="folder"/> one after another, with the progress on
        /// screen and a way to stop; each row then says what became of its file.  <paramref name="inPart"/>: of a
        /// file that is no longer whole, what is left is written too - into a folder of its own.</summary>
#if TESTS
        List<string> _partsSeen;        // (the page's own check: each file restored, the pieces it was shown in, and how far its bar was filled)
#endif

        async Task<Restoring> RestoreRows(List<RecoverRow> rows, string folder, bool inPart)
        {
            if (IsSourceDrive(folder))
                return new Restoring { Failed = rows.Count, FirstFailure = "Choose a destination outside the selected source drives." };
            using var history = Actions.History("Recover");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var done = new Restoring();
            using var turn = _main.ScheduleWork("recover", $"Restore {rows.Count:N0} files", cts.Token, resource: MainWindow.WorkResource.FileChanges);
            if (!await turn.Ready || cts.IsCancellationRequested) return done;
            long total = Math.Max(1, rows.Sum(r => r.Bytes)), bytesDone = 0;
            var pause = new WorkPause();
            using var busy = _main.ShowBusy("recover", $"Restoring {rows.Count:N0} files...", () => cts.Cancel(), holdsResults: false, pause: pause);
            try
            {
                foreach (var row in rows)
                {
                    if (cts.IsCancellationRequested) break;
                    string overall = $"{done.Restored:N0} of {rows.Count:N0} restored, working on {row.Name}";
                    busy.Update(null, bytesDone / (double)total, overall);
                    Recovery.Outcome o;
                    // The file as a bar: the pieces it lies in on the drive, one beside the other, each filled in as it
                    // is read and written; a stretch of it that is another file's now stays marked, and blank.
                    var bar = busy.Bar;
                    long size = Math.Max(1, row.Bytes), before = bytesDone, drawn = 0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    bool holes = false;
                    Task lastDraw = Task.CompletedTask;
                    Action<long> wrote = bytes =>
                    {
                        // (after each megabyte written: the copy waits, open, while the restore is paused)
                        pause.Wait(cts.Token);
                        cts.Token.ThrowIfCancellationRequested();
                        // (told for every megabyte written: drawn twenty times a second, and at its end)
                        long now = clock.ElapsedMilliseconds;
                        if (bytes >= 0 && bytes < size && now - Interlocked.Read(ref drawn) < 50) return;
                        Interlocked.Exchange(ref drawn, now);
                        lastDraw = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (bytes < 0) { busy.BarSays($"{row.Name}: written - reading the copy back"); return; }
                            double share = Math.Min(1, bytes / (double)size);
                            bar.Fill(share);
                            busy.BarSays($"{Format.Bytes(Math.Min(bytes, size))} of {row.SizeText}" + (bar.Pieces > 1 ? $" (piece {bar.PieceAt(share)} of {bar.Pieces})" : "") +
                                              (holes ? ". Marked bytes were unavailable on the drive." : ""));
                            busy.Update(null, Math.Min(1, (before + Math.Min(bytes, size)) / (double)total), overall);
                        })).Task;
                    };
                    try
                    {
                        var found = row.Source.Search;
                        var free = row.Source.Free;
                        ClusterRead read = (cluster, count, into) =>
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            return found.Read(cluster, count, into);
                        };
                        // (what a check of it found: when the drive gives the same bytes again, the file is not weighed a second time)
                        row.Source.Outcomes.TryGetValue(row.Key, out var known);
                        o = await Task.Run(() =>
                        {
                            pause.Wait(cts.Token);
                            cts.Token.ThrowIfCancellationRequested();
                            long[] pieces = { size }, gone = null;
                            if (row.File >= 0) Recovery.LayOf(found.Files, row.File, found.ClusterSize, found.InUse, out pieces, out gone);
                            else if (row.Found >= 0) pieces = free.PieceBytes(row.Found);
                            if (known?.Proof == Proof.RestorePoint) gone = null;
                            else if (known?.Proof == Proof.Partly && known.Unreadable > 0) gone = known.Unavailable;
                            holes = gone != null && gone.Length > 0;
                            lastDraw = Dispatcher.BeginInvoke(new Action(() =>
                            {
                                bar.Show(pieces, gone);
                                busy.BarSays(bar.Pieces > 1 ? $"{row.Name} lies in {bar.Pieces} pieces" : row.Name);
                            })).Task;
                            return row.File >= 0 ? Recovery.Restore(found.Files, row.File, found.ClusterSize, read, folder, inPart, found.InUse, found.Points, wrote, known)
                                 : row.Found >= 0 ? Recovery.RestoreFound(free, row.Found, found.Files.Root, found.ClusterSize, folder, wrote)
                                                  : Recovery.RestoreGone(found.Files, row.Deletion, found.Points, found.ClusterSize, folder, wrote);
                        });
                    }
                    catch (OperationCanceledException) { break; }
                    // an error nobody thought of counts against this one file: the others picked are still restored
                    catch (Exception ex)
                    {
                        App.WriteCrash("restore", ex);
                        o = new Recovery.Outcome { Proof = Proof.NotRead, What = ex.Message };
                    }
                    // A small file can finish before its queued progress reaches the screen.
                    finally { await lastDraw; }
#if TESTS
                    _partsSeen?.Add($"{row.Name}|{bar.Pieces}|{bar.Filled:0.00}");
#endif
                    bytesDone += row.Bytes;
                    row.Source.RememberRestore(row, o);
                    if (o.Path != null)
                    {
                        history.Record(o.Proof == Proof.Partly ? "Saved partial file" : "Restored", o.Path, o.Bytes);
                        if (o.Proof == Proof.Partly) done.InPart++;
                        else
                        {
                            done.Restored++;
                            done.Bytes += o.Bytes;
                        }
                        // (the folder shown afterwards is that of a complete file, when there is one)
                        if (done.FirstPath == null || (o.Proof != Proof.Partly && done.Restored == 1)) done.FirstPath = o.Path;
                        row.Source.Restored.Add(row.Key);
                        row.Set(o.Proof == Proof.Partly ? RecoverState.SavedInPart : RecoverState.Restored, "Written to " + o.Path + " and read back. " + TipOf(o), o.Share);
                    }
                    else
                    {
                        if (o.Proof == Proof.Erased) done.Erased++;
                        else if (o.Proof == Proof.Broken) done.Broken++;
                        else if (o.Proof == Proof.Partly) done.NotWhole++;
                        else
                        {
                            done.Failed++;
                            done.FirstFailure = done.FirstFailure ?? o.What;
                        }
                        Said(row, o);
                    }
                }
            }
            finally { busy.Dispose(); }
            return done;
        }

        async Task PutBack()
        {
            var rows = PickedRows();
            if (rows.Count == 0) rows = _shown.ToList();
            rows = rows.Where(r => r.State == RecoverState.InBin).ToList();
            if (rows.Count == 0) return;
            var owner = Window.GetWindow(this);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            using var turn = _main.ScheduleWork("recover", $"Restore {rows.Count:N0} items from the Recycle Bin", stop.Token,
                resource: MainWindow.WorkResource.FileChanges);
            if (!await turn.Ready || stop.IsCancellationRequested) return;
            if (rows.Count > 1 && !Dialogs.Confirm(owner, $"Restore {rows.Count:N0} items from the Recycle Bin?",
                    Words.Get("Items return to their original locations. If a name is already in use, that item stays in the Recycle Bin."), Words.Get("Restore")))
                return;
            using var history = Actions.History("Recover");
            int back = 0;
            var notBack = new List<string>();
            var pause = new WorkPause();
            using (var busy = _main.ShowBusy("recover", $"Restoring {rows.Count:N0} items from the Recycle Bin", stop.Cancel, pause: pause))
                await Task.Run(() =>
                {
                    foreach (var row in rows)
                    {
                        pause.Wait(stop.Token);
                        if (stop.IsCancellationRequested) break;
                        if (RecycleBinList.PutBack(row.BinItem, out string why))
                        {
                            history.Record("Restored from Recycle Bin", row.BinItem.Original, row.BinItem.Size);
                            back++;
                        }
                        else notBack.Add(row.Name + ": " + why);
                    }
                });
            _ = LoadBins(BinSources);
            if (back > 0) _main.Toast($"Restored {back:N0} {(back == 1 ? "item" : "items")}" + (AppState.I.Tree != null ? ". Press F5 to refresh the scan." : ""));
            if (notBack.Count > 0)
                Dialogs.Info(owner, Words.Get("Some items could not be restored"), string.Join("\n", notBack.Take(12)) + (notBack.Count > 12 ? $"\n... and {notBack.Count - 12:N0} more" : ""));
        }

        // ------------------------------------------------------------------ screenshots

#if TESTS
        List<RecoverRow> _demoRows = new List<RecoverRow>();
        string _demoSummary = "", _demoSummaryBin = "", _demoPoints = "";
        bool? _demoErases;

        /// <summary>
        /// --view recover --action "lab|&lt;an empty folder&gt;": the page's own steps on the made-up NTFS drive of the
        /// fixtures (thirteen deleted files: seven still there, two there in part, two more in a restore point - a
        /// folder next to the one restored into stands in for it) - its list, its check of every file, its restore
        /// into the folder, then its saving of what is left of the two in part - with what each row said, whether
        /// each restored file holds the bytes it should, and whether what is not complete, and what is only as it
        /// was on the day of the restore point, were kept apart; written to &lt;picture&gt;.recover.txt.  No real
        /// drive is read.
        /// </summary>
        internal Task LabForRender { get; private set; } = Task.CompletedTask;

        async Task RunLab(string folder)
        {
            var report = new List<string>();
            try
            {
                var volume = new VolumeInfo { Root = "X:\\", Letter = 'X', FileSystem = "NTFS", Label = Words.Get("Made up"), SeekPenalty = true, Trim = false, IsReady = true };
                var source = new RecoverySource(volume, new[] { volume.Root });
                _sources = new[] { source };
                _target = volume.Root;
                Locations.SetTarget(_target);
                FindBtn.IsEnabled = true;
                source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\Old\missing.mp4", Size = 1L << 32 });
                ShowBin.IsChecked = true;
                Rebuild();
                bool binEmpty = _shown.Count == 0 && EmptyNote.Visibility == Visibility.Visible && !RestoreBtn.IsEnabled;
                source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\Old\letter.txt", Size = 12, Present = true });
                source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\Old\folder", Size = 30, Present = true, IsFolder = true });
                Rebuild();
                bool binItems = _shown.Count == 2 && _shown.All(r => r.BinItem.Present) && RestoreBtn.IsEnabled &&
                                Summary.Text.Contains(Format.Bytes(42));
                report.Add($"Recycle Bin: a leftover record alone shows an empty bin: {binEmpty}. With a file and folder present, both are listed and counted: {binItems}.");
                bool FreeSpaceButton(bool enabled) => LostBtn.Visibility == Visibility.Visible && LostBtn.IsEnabled == enabled;
                ShowDeleted.IsChecked = true;
                bool beforeSearch = FreeSpaceButton(false);
                source.Search = DeletedSearch.From(Spacetide.Cli.RestoreFixtures.SampleDrive(out _));
                Rebuild();
                bool afterSearch = FreeSpaceButton(true);
                ShowBin.IsChecked = true;
                bool inBin = FreeSpaceButton(false);
                ShowDeleted.IsChecked = true;
                var finishCheck = new TaskCompletionSource<bool>();
                _checkTask = finishCheck.Task;
                UpdateBar();
                bool duringCheck = FreeSpaceButton(false);
                // A drive switch drops the current search even when its last checks are still finishing.
                var dropped = DropSearch();
                bool whileDropping = !dropped.IsCompleted && FreeSpaceButton(false);
                finishCheck.SetResult(true);
                await dropped;
                Rebuild();
                bool afterDrop = FreeSpaceButton(false);
                report.Add($"free space button visible with correct state: before search {beforeSearch}, after search {afterSearch}, in the bin {inBin}, during checks {duringCheck}, while dropping the search {whileDropping}, after dropping it {afterDrop}");

                var scan = Spacetide.Cli.RestoreFixtures.SampleDrive(out var original);
                source.Search = DeletedSearch.From(scan);
                // The restore point: it has the picture whose clusters are another file's now, as it was deleted -
                // and the film the drive erased, as it was ten days before.
                var d = scan.Files;
                int Of(string name) => Enumerable.Range(0, d.Count).First(i => d.NameOf(i) == name);
                string point = folder.TrimEnd('\\') + "-point";
                if (System.IO.Directory.Exists(point)) System.IO.Directory.Delete(point, true);
                var earlier = Spacetide.Cli.SampleFiles.Mp4(91, 30_000);
                Spacetide.Cli.RestoreFixtures.PutInPoint(point, @"Docs\taken.jpg", original["taken.jpg"], d.Modified[Of("taken.jpg")]);
                Spacetide.Cli.RestoreFixtures.PutInPoint(point, @"Docs\clip.mp4", earlier, d.Modified[Of("clip.mp4")] - 10 * 864_000_000_000L);
                var expected = new Dictionary<string, byte[]>(original) { ["clip.mp4"] = earlier };
                var points = new RestorePoints();
                points.Add(point, DateTime.UtcNow.AddDays(-2));
                source.Search.Points = points;
                source.Collect(CancellationToken.None);
                ShowDeleted.IsChecked = true;
                Rebuild();
                report.Add($"listed: {_shown.Count} files, {source.CouldBeWhole} of which could be whole and {source.LostPart} lost part of its space, of {source.Search.Files.Count} deleted");
                report.Add("notice: " + NoticeText.Text);
                StartCheck(_shown.ToList());
                await _checkTask;
                foreach (var r in _shown.OrderBy(r => r.Name)) report.Add($"checked: {r.Name,-22} {r.StateText}");
                var all = _shown.ToList();
                var partly = all.Where(r => r.State == RecoverState.Partly).ToList();
                List.SelectedItem = partly.Single(r => r.Name == "shared.txt");
                bool checkedMap = DamagePanel.Visibility == Visibility.Visible && _ranges.Length == 1 && _ranges[0].Unavailable &&
                                  _ranges[0].Start == scan.ClusterSize && _ranges[0].End == 2L * scan.ClusterSize;
                List.SelectedItem = null;
                // all of them, as "Restore" does with rows that were not asked for in part: only complete files are written
                _partsSeen = new List<string>();
                var done = await RestoreRows(all, folder, false);
                UpdateBar();
                report.Add($"restore of all {all.Count}: {done.Restored} restored ({done.Bytes:N0} bytes), {done.Erased} erased, {done.Broken} written over, {done.NotWhole} only in part, {done.Failed} not readable");
                int same = 0;
                foreach (var r in all.Where(r => r.State == RecoverState.Restored).OrderBy(r => r.Name))
                {
                    string path = source.Outcomes[r.File].Path;
                    bool ok = expected.TryGetValue(r.Name, out var bytes) && System.IO.File.ReadAllBytes(path).SequenceEqual(bytes);
                    if (ok) same++;
                    report.Add($"restored: {r.Name,-22} {(ok ? "the bytes it should hold" : "NOT the bytes it should hold")}  ->  {path}");
                }
                foreach (var r in all.Where(r => r.State != RecoverState.Restored).OrderBy(r => r.Name)) report.Add($"not restored: {r.Name,-18} {r.StateText}");
                int files = System.IO.Directory.GetFiles(folder, "*", System.IO.SearchOption.AllDirectories).Length;
                report.Add($"files in the folder: {files}");
                // then what is left of the ones in part, as "Save what is left" under "In part" does
                string apart = System.IO.Path.Combine(folder, Recovery.NotCompleteFolder), asOf = System.IO.Path.Combine(folder, Recovery.AsOfPointFolder);
                bool noneYet = !System.IO.Directory.Exists(apart);
                var saved = await RestoreRows(partly, folder, true);
                UpdateBar();
                foreach (var r in partly.OrderBy(r => r.Name)) report.Add($"in part: {r.Name,-23} {r.StateText}  ->  {source.Outcomes[r.File].Path}");
                var inApart = System.IO.Directory.Exists(apart) ? System.IO.Directory.GetFiles(apart, "*", System.IO.SearchOption.AllDirectories) : new string[0];
                int after = System.IO.Directory.GetFiles(folder, "*", System.IO.SearchOption.AllDirectories).Length;
                string Where(string name) => source.Outcomes[all.First(r => r.Name == name).File].Path ?? "";
                bool keptApart = partly.All(r => r.State == RecoverState.SavedInPart && source.Outcomes[r.File].Path.StartsWith(apart + "\\")) &&
                                 all.Where(r => r.State == RecoverState.Restored).All(r => !source.Outcomes[r.File].Path.StartsWith(apart + "\\")) &&
                                 Where("clip.mp4").StartsWith(asOf + "\\") && Where("taken.jpg") == System.IO.Path.Combine(folder, "Docs", "taken.jpg") &&
                                 all.Where(r => r.State == RecoverState.Restored && r.Name != "clip.mp4").All(r => !source.Outcomes[r.File].Path.StartsWith(asOf + "\\"));
                report.Add($"saved in part: {saved.InPart} (of {partly.Count}); files in \"{Recovery.NotCompleteFolder}\": {inApart.Length} (with the note); files in the folder now: {after}; kept apart: {keptApart}");
                // thirteen listed, ten of which could be whole on the drive: seven are (and come back byte for byte); one
                // whose clusters are another file's comes from the restore point as it was deleted, one that was erased
                // comes from it as it was ten days before (apart); one was written over, one is not readable and in no
                // point; two are there in part - written only when asked for, into their own folder
                string said(string name) => all.First(r => r.Name == name).StateTextWhenChecked;
                bool pass = _shown.Count == 13 && source.CouldBeWhole == 10 && source.LostPart == 1 && done.Restored == 9 && same == 9 && done.Erased == 0 && done.Broken == 1 && done.NotWhole == 2 && done.Failed == 1 && files == 9 &&
                            noneYet && partly.Count == 2 && saved.InPart == 2 && inApart.Length == 3 && after == 12 && keptApart &&
                            said("taken.jpg") == "In a restore point" && said("clip.mp4").StartsWith("Version from ") && NoticeText.Text.Contains("1 restore point");
                pass &= beforeSearch && afterSearch && inBin && duringCheck && whileDropping && afterDrop;
                pass &= binEmpty && binItems;
                // and the long search: the drive's free space holds one picture that no record names any more
                bool background;
                Controls.ToolActivity row;
                lock (scan) // hold the sample drive until the footer receives Stop
                {
                    LostBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    row = _main.ToolActivities.Children.OfType<Controls.ToolActivity>().Single(a => a.Page == "recover");
                    background = List.IsEnabled && Search.IsEnabled && LostBtn.IsEnabled && Equals(LostBtn.Content, "Stop") && !Locations.IsEnabled &&
                        !FindBtn.IsEnabled && !RestoreBtn.IsEnabled && !_main.BusyOverlay.IsVisible;
                    _main.ShowView("about");
                    var stop = MainWindow.Descendants<Button>(row).Single(b => b.IsVisible && Equals(b.Content, "Stop"));
                    background &= row.IsVisible && stop.IsEnabled;
                    stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    background &= !stop.IsEnabled && !LostBtn.IsEnabled && Equals(LostBtn.Content, "Stopping…");
                }
                await _work;
                background &= !_main.ToolActivities.Children.Contains(row) && _main.CurrentPage == "about" &&
                    (source.Free == null || source.Free.Stopped);
                _main.ShowView("recover");
                lock (scan)
                {
                    LostBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    LostBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    background &= !LostBtn.IsEnabled && Equals(LostBtn.Content, "Stopping…");
                }
                await _work;
                background &= Equals(LostBtn.Content, "Search free space") && LostBtn.IsEnabled;
                LostBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await _work;
                background &= LostBtn.IsEnabled && !(_main.ToolActivities.Children.OfType<Controls.ToolActivity>().Any(a => a.Page == "recover"));
                report.Add($"Free-space search: browsed results, stopped from another page and the initiating button, then searched again: {background}");
                pass &= background;
                var lost = _shown.Where(r => r.Found >= 0).ToList();
                foreach (var r in lost) report.Add($"found in free space: {r.Name,-12} {r.SizeText,9}  {r.StateText}");
                var got = await RestoreRows(lost, folder, false);
                string foundAt = lost.Count == 1 ? source.Outcomes[lost[0].Key].Path : null;
                bool foundOk = lost.Count == 1 && _shown.Count == 14 && lost[0].Name == "Found 0001.png" && lost[0].StateTextWhenChecked == "Complete" && got.Restored == 1 &&
                               foundAt == System.IO.Path.Combine(folder, Recovery.FoundFolder, "Found 0001.png") && System.IO.File.ReadAllBytes(foundAt).SequenceEqual(original["(no record)"]);
                report.Add($"free space: {lost.Count} found, {got.Restored} restored{(foundOk ? " byte for byte, into \"" + Recovery.FoundFolder + "\"" : " - NOT as it should be")}");
                pass &= foundOk;
                // while a file is restored it is shown as a bar: the pieces it lies in, filled in to its end
                bool bars = _partsSeen.Contains("two pieces.pdf|2|1.00") && _partsSeen.Contains("picture.png|1|1.00") && _partsSeen.Contains("Found 0001.png|1|1.00") && _partsSeen.Any(p => p.StartsWith("taken.jpg|"));
                report.Add("shown while restoring (file, pieces, filled): " + string.Join("; ", _partsSeen.Select(p => p.Replace("|", ", "))) + (bars ? "" : " - NOT as it should be"));
                pass &= bars;
                var journal = d.Journal = new DeleteJournal();
                journal.Add(701, 5, 1, false, "older.txt");
                journal.Add(700, 5, DateTime.UtcNow.ToFileTimeUtc(), false, "recent.txt");
                source.Gone = source.Search.Gone();
                Rebuild();
                var expectedOrder = _shown.Select(r => r.Key).ToArray();
                MaxRows = 3;
                Rebuild();
                var visited = new List<int>(_shown.Select(r => r.Key));
                while (Pages.Next.IsEnabled && visited.Count <= expectedOrder.Length)
                {
                    Pages.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    visited.AddRange(_shown.Select(r => r.Key));
                }
                bool paged = expectedOrder.Length == 16 && !Pages.Next.IsEnabled && _shown.Count == 1 &&
                             visited.SequenceEqual(expectedOrder) && _shown[0].Found == 0;
                Pages.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                paged &= _shown.Select(r => r.Key).SequenceEqual(expectedOrder.Skip(12).Take(3));
                Search.Text = "recent.txt";
                _searchDelay.Stop();
                Rebuild();
                paged &= _shown.Count == 1 && _shown[0].Name == "recent.txt" && Pages.Visibility == Visibility.Collapsed;
                Search.Text = "";
                _searchDelay.Stop();
                MaxRows = 20_000;
                source.Gone.Clear();
                d.Journal = null;
                Rebuild();
                List.SelectedItem = _shown.Single(r => r.Name == "torn.docx");
                long blankStart = original["torn.docx"].Length / scan.ClusterSize / 2 * scan.ClusterSize;
                bool maps = checkedMap && DamagePanel.Visibility == Visibility.Visible && _ranges.Length == 1 && !_ranges[0].Unavailable &&
                            _ranges[0].Start == blankStart && _ranges[0].End == blankStart + scan.ClusterSize;
                List.SelectedItem = _shown.Single(r => r.Name == "shared.txt");
                maps &= DamagePanel.Visibility == Visibility.Visible && _ranges.Length == 1 && _ranges[0].Unavailable &&
                        _ranges[0].Start == scan.ClusterSize && _ranges[0].End == 2L * scan.ClusterSize;
                report.Add($"original byte map: checked and saved partials show the zero range in torn.docx and the unavailable middle range in shared.txt: {maps}. {RangeText.Text}");
                pass &= maps;
                pass &= paged;
                report.Add($"paging: {visited.Count} matching records, journal entries and carved files visited in order. Previous page and filtered results: {paged}");
                pass &= await CheckDates(volume, folder, report);
                pass &= await CheckTwoSources(folder, source, report);
                pass &= await CheckLiveDrives(folder, report);
                report.Add(pass ? "RECOVER PAGE PASSED" : "RECOVER PAGE FAILED");
            }
            catch (Exception ex) { report.Add("RECOVER PAGE FAILED: " + ex); }
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "--render");
            if (at >= 0 && at + 1 < args.Length) System.IO.File.WriteAllLines(args[at + 1] + ".recover.txt", report);
        }

        /// <summary>Screenshots: a made-up hard disk with deleted files in every state ("ssd": the same as an SSD
        /// leaves it; "bin": the Recycle Bin tab; "restoring" and "searching": the card that shows while a file is
        /// written or the free space is searched).  No drive is read.</summary>
        public void PrepareForRender(string action)
        {
            _madeUp = true;
            if (action == "empty") return;
            if (action != null && action.StartsWith("lab|"))
            {
                LabForRender = RunLab(action.Substring(4));
                return;
            }
            _demo = true;
            _demoErases = action == "ssd";
            string drive = action == "ssd" ? "C:" : "D:";
            _target = drive + "\\";
            ShowSearchTarget();
            FindBtn.IsEnabled = true;
            long now = DateTime.UtcNow.ToFileTimeUtc(), hour = 36_000_000_000L;
            var rows = new List<RecoverRow>();
            void Add(string name, long bytes, double hoursAgo, string folder, RecoverState state, string tip, bool deletedKnown = true, int share = -1, string asOf = null)
            {
                long when = now - (long)(hoursAgo * hour);
                var row = RowOf(name, bytes, when, (state == RecoverState.InBin ? "recycled " : deletedKnown ? "deleted " : "changed ") + Format.Age(when), null, drive + folder,
                                state == RecoverState.InBin && name.IndexOf('.') < 0);
                row.Set(state, tip, share, asOf);
                rows.Add(row);
            }
            const string checkedTip = "The entire file was read and its checksums matched.";
            const string structureTip = "Read in full. The file structure passed its checks.";
            bool ssd = action == "ssd";
            RecoverState Unless(RecoverState s) => ssd ? RecoverState.Erased : s;
            // (on the SSD, Windows keeps restore points: what was on the drive when the newest was made is still to be had)
            string pointDay = DateTime.Now.AddDays(-2).ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture);
            const string pointTip = "The restore point has a copy with the same size and date as the deleted file. Only zeros remain on the drive.";
            _demoPoints = ssd ? $" Found 3 restore points for this drive. The newest is from {DeletedFiles.Day(DateTime.UtcNow.AddDays(-2).ToFileTimeUtc(), true)}. " +
                                "SpaceTide checks them for earlier copies."
                              : " No restore points were found for this drive.";
            Add("Budget 2025.xlsx", 84_210, 0.4, @"\Documents\Household", ssd ? RecoverState.InPoint : RecoverState.Whole, ssd ? pointTip : checkedTip);
            Add("Thesis - final draft.docx", 2_480_113, 0.4, @"\Documents\University", ssd ? RecoverState.AsOfPoint : RecoverState.Whole,
                ssd ? "An earlier version is available in a restore point. Only zeros remain on the drive." : checkedTip, asOf: pointDay);
            Add("IMG_20241106_184212.jpg", 4_812_330, 0.5, @"\Pictures\2024\Lisbon", Unless(RecoverState.WholeByStructure), structureTip);
            Add("IMG_20241106_184219.jpg", 5_120_872, 0.5, @"\Pictures\2024\Lisbon", Unless(RecoverState.WholeByStructure), structureTip);
            Add("IMG_20241106_184305.jpg", 4_655_190, 0.5, @"\Pictures\2024\Lisbon", ssd ? RecoverState.Erased : RecoverState.Partly,
                "Not complete: part of it was written over or erased. Rebuilt from the parts that could be read. JPEG picture: the top 81% of it; the rest is gray.", share: 81);
            Add("Lisbon - harbor at dusk.png", 9_340_556, 0.5, @"\Pictures\2024\Lisbon", Unless(RecoverState.Whole), checkedTip);
            Add("VID_20241106_190455.mp4", 1_288_490_188, 0.6, @"\Pictures\2024\Lisbon", Unless(RecoverState.WholeByStructure), structureTip);
            Add("notes.txt", 412, 1.2, @"\Documents", RecoverState.Whole, "The complete file fits inside its file record.");
            Add("Tax return 2024.pdf", 1_203_998, 2.5, @"\Documents\Household", ssd ? RecoverState.InPoint : RecoverState.WholeByStructure, ssd ? pointTip : structureTip);
            Add("interview-recording.wav", 188_412_044, 3, @"\Recordings", Unless(RecoverState.WholeByStructure), structureTip);
            Add("old-project-backup.zip", 734_003_201, 26, @"\Backups", RecoverState.Partly,
                "Not complete: part of it was written over or erased. Rebuilt from the parts that could be read. ZIP archive: 2,411 of its 2,480 entries are whole, each proven by its check sum.", false, 97);
            Add("camera-card-copy.avi", 1_844_220_928, 27, @"\Videos", RecoverState.Broken, "Does not begin as a file of its type does.", false);
            Add("database.bak", 52_428_800, 30, @"\Backups", Unless(RecoverState.CannotCheck), "Data remains, but the check could not confirm it belongs to this file.", false);
            Add("Kitchen plans v3.pdf", 3_887_120, 49, @"\Documents\House", RecoverState.NotChecked, null, false);
            Add("song-ideas.flac", 41_200_776, 72, @"\Music\Drafts", RecoverState.NotChecked, null, false);
            Add("Garden - before.jpg", 3_911_204, 96, @"\Pictures\2024\Garden", RecoverState.NotChecked, null, false);
            Add("Garden - after.jpg", 4_207_518, 96, @"\Pictures\2024\Garden", RecoverState.NotChecked, null, false);
            Add("Insurance letter.pdf", 288_402, 120, @"\Documents\Household", RecoverState.NotChecked, null, false);
            Add("Recipes.docx", 96_118, 170, @"\Documents", RecoverState.NotChecked, null, false);
            Add("Birthday 2024.mov", 2_644_118_530, 200, @"\Videos\Family", RecoverState.NotChecked, null, false);
            Add("scan0012.png", 6_120_044, 260, @"\Documents\Scans", RecoverState.NotChecked, null, false);
            Add("scan0013.png", 5_982_310, 260, @"\Documents\Scans", RecoverState.NotChecked, null, false);
            Add("Club members.xlsx", 44_870, 300, @"\Documents\Club", RecoverState.NotChecked, null, false);
            Add("presentation - final.pptx", 18_340_222, 340, @"\Documents\Work", RecoverState.NotChecked, null, false);
            Add("podcast-episode-41.mp3", 62_118_400, 410, @"\Recordings", RecoverState.NotChecked, null, false);
            Add("Flat - floor plan.pdf", 1_944_730, 480, @"\Documents\House", RecoverState.NotChecked, null, false);
            Add("old-phone-backup.7z", 3_388_114_022, 700, @"\Backups", RecoverState.NotChecked, null, false);
            Add("Holiday list.docx", 18_233, 0.2, @"\Documents", RecoverState.InBin, "The item is in the Recycle Bin and can be restored to its original location.");
            Add("Old invoices", 48_113_902, 5, @"\Documents\Work", RecoverState.InBin, "The item is in the Recycle Bin and can be restored to its original location.");
            Add("Screenshot 2024-11-02.png", 1_402_118, 90, @"\Pictures\Screenshots", RecoverState.InBin, "The item is in the Recycle Bin and can be restored to its original location.");
            _demoRows = rows;
            var deleted = rows.Where(r => r.State != RecoverState.InBin).ToList();
            var whole = deleted.Where(r => Complete(r.State)).ToList();
            int couldBeWhole = _sources.Sum(source => source.CouldBeWhole), lostPart = _sources.Sum(source => source.LostPart);
            int carved = _sources.Sum(source => source.Free?.Count ?? 0);
            int fromPoints = whole.Count(r => r.State == RecoverState.InPoint || r.State == RecoverState.AsOfPoint);
            _demoSummary = $"1,482 deleted files could still be whole, 64 have lost some data{(ssd ? ", 9,214 may have copies in a restore point" : "")}. " +
                           $"Checked: {whole.Count} complete ({Format.Bytes(whole.Sum(r => r.Bytes))}{(fromPoints > 0 ? $"; {fromPoints} of them from restore points" : "")}), " +
                           $"{deleted.Count(r => r.State == RecoverState.Partly)} partial, {deleted.Count(r => r.State == RecoverState.CannotCheck)} cannot be checked, " +
                           $"{deleted.Count(r => r.State == RecoverState.Erased || r.State == RecoverState.Broken)} unavailable. 1,531 not checked yet";
            _demoSummaryBin = $"3 items on this page from {drive}\\ ({Format.Bytes(rows.Where(r => r.State == RecoverState.InBin).Sum(r => r.Bytes))})";
            if (action == "bin") ShowBin.IsChecked = true; else ShowDeleted.IsChecked = true;
            Rebuild();
            if (action == "restoring")
            {
                // a film that lies in three pieces, the second being written; a stretch of it is another file's now
                var busy = _main.ShowBusy("recover", "Restoring 9 files...", () => { });
                busy.Update(null, 0.41, "3 of 9 restored, working on VID_20241106_190455.mp4");
                var bar = busy.Bar;
                bar.Show(new long[] { 420, 610, 170 }, new long[] { 905, 960 });
                bar.Fill(0.62);
                busy.BarSays("744 MB of 1.20 GB (piece 2 of 3). The marked part is gone.");
            }
            else if (action == "searching")
            {
                // the drive as far as the search has come, with a mark where each file was found
                string title = $"Searching the free space of {drive}\\";
                var activity = _main.StartActivity("recover", title, () => { });
                activity.Report($"{title} (46%)  37 files found, about 12 min left", 0.46);
                var bar = activity.AddDriveMap(out var latest);
                bar.Fill(0.46);
                foreach (double at in new[] { 0.03, 0.05, 0.11, 0.12, 0.19, 0.24, 0.26, 0.31, 0.37, 0.38, 0.43, 0.45 }) bar.Mark(at);
                latest.Text = Words.Get("Just found: a .jpg of 4.59 MB, put together from 2 pieces");
                LostBtn.Content = Words.Get("Stop");
                LostBtn.IsEnabled = true;
                FindBtn.IsEnabled = Locations.IsEnabled = RestoreBtn.IsEnabled = false;
            }
        }
#endif
    }
#if TESTS
    public partial class RecoverView : IRenderPrep { }
#endif
}
