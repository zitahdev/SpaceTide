using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    public sealed class RecoveryList : ListView
    {
        internal void SelectRows(IEnumerable<RecoverRow> rows) => SetSelectedItems(rows);
    }

    public partial class RecoverView
    {
        RecoverySource[] _locations, _driveChoices;
        RecoverySource[] BinSources => _locations ?? _sources;
        RecoverySource[] TabSources => ShowBin.IsChecked == true ? BinSources : _sources;
        IEnumerable<RecoverySource> VisibleSources => TabSources.Where(OnResultDrive);
        string _resultDrive;
        bool OnResultDrive(RecoverySource source) => _resultDrive == null || source.Volume.Root == _resultDrive;
        CancellationTokenSource _scanStop;
        // the Pause of the search for deleted files (its row in the footer): its readers wait before their next part of the drive
        WorkPause _searchPause;
        DriveSearch[] _runs;
        RecoverySource.OpenDrive _openDrive = DeletedSearch.Open;

        void SetDriveChoices()
        {
            var sources = TabSources;
            if (_driveChoices == sources) return;
            _driveChoices = sources;
            if (!sources.Any(s => s.Volume.Root == _resultDrive)) _resultDrive = null;
            DriveFilter.Choices.Clear();
            foreach (string root in new string[] { null }.Concat(sources.Select(s => s.Volume.Root)))
            {
                var choice = new RadioButton { Content = root ?? "All drives", Tag = root, IsChecked = root == _resultDrive };
                DriveFilter.Choices.Add(choice);
                choice.Checked += (s, e) => { _resultDrive = root; if (_ready) Rebuild(); };
            }
            DriveFilter.Visibility = sources.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        void ChooseResultDrive(string root)
        {
            var choice = DriveFilter.Choices.FirstOrDefault(b => (string)b.Tag == root);
            if (choice != null) choice.IsChecked = true;
        }

        void ShowDriveFiles(string root)
        {
            ShowDeleted.IsChecked = true;
            ChooseResultDrive(root);
        }

        sealed class DriveSearch
        {
            internal readonly RecoverySource Source;
            internal readonly DeletedSearchProgress Progress;
            internal readonly TextBlock Phase, Latest;
            internal readonly Button DriveButton;
            readonly TextBlock _count, _percent;
            readonly ProgressBar _bar;
            readonly System.Windows.Shapes.Path _icon;
            internal bool Done;
            internal string Error;
            internal int Version;

            internal DriveSearch(RecoverySource source, Grid table, Action<string> showFiles)
            {
                Source = source;
                Progress = new DeletedSearchProgress(source.WholeDrive);
                int row = table.RowDefinitions.Count;
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                void Cell(FrameworkElement element, int column)
                {
                    Grid.SetRow(element, row);
                    Grid.SetColumn(element, column);
                    table.Children.Add(element);
                }

                var drive = new DockPanel { MinHeight = 25 };
                _icon = V.Icon("IcDrive", 13, V.Res("Text2"));
                _icon.Margin = V.Space(right: 7);
                drive.Children.Add(_icon);
                var letter = V.Text(source.Volume.Root.TrimEnd('\\'), weight: FontWeights.SemiBold);
                letter.VerticalAlignment = VerticalAlignment.Center;
                drive.Children.Add(letter);
                var label = V.Text(source.Volume.Label, brush: V.Res("Muted"));
                label.Margin = V.Space(left: 6);
                label.VerticalAlignment = VerticalAlignment.Center;
                drive.Children.Add(label);
                DriveButton = new Button
                {
                    Content = drive, Style = V.StyleOf("LinkButton"), Margin = V.Space(right: 10),
                    HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = "Show files from " + source.Volume.DisplayName,
                };
                System.Windows.Automation.AutomationProperties.SetName(DriveButton, (string)DriveButton.ToolTip);
                DriveButton.Click += (s, e) => showFiles(source.Volume.Root);
                Cell(DriveButton, 0);

                Phase = V.Text("");
                Phase.Margin = V.Space(right: 8);
                Phase.VerticalAlignment = VerticalAlignment.Center;
                Cell(Phase, 1);

                var meter = new DockPanel { Margin = V.Space(right: 10), VerticalAlignment = VerticalAlignment.Center };
                _percent = V.Text("", size: 12, brush: V.Res("Text2"));
                _percent.Width = 38;
                _percent.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(_percent, Dock.Right);
                meter.Children.Add(_percent);
                _bar = new ProgressBar { Height = 4, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
                meter.Children.Add(_bar);
                Cell(meter, 2);

                _count = V.Text("");
                _count.TextAlignment = TextAlignment.Right;
                _count.VerticalAlignment = VerticalAlignment.Center;
                Cell(_count, 3);
                Latest = V.Text("", brush: V.Res("Text2"));
                Latest.Margin = V.Space(18, 3, 0, 3);
                Latest.VerticalAlignment = VerticalAlignment.Center;
                Cell(Latest, 4);
            }

            internal void Show()
            {
                var read = Progress.Read;
                bool ready = Done && Source.Search != null;
                int total = ready ? Source.Candidates.Count + Source.Gone.Count : 0;
                bool checking = ready && !Source.CheckTask.IsCompleted;
                Phase.Text = ready ? checking ? Words.Get("Checking files") : total > 0 && Source.CheckedCount == total ? Words.Get("Files checked") : Words.Get("Ready to browse")
                                   : Done ? Error ?? "Stopped" : read.Phase;
                Phase.TextWrapping = Error == null ? TextWrapping.NoWrap : TextWrapping.Wrap;
                bool complete = ready && Source.CheckedCount == total && !checking;
                Phase.Foreground = V.Res(complete ? "Success" : Error != null ? "Warning" : "Text");
                Phase.ToolTip = ready ? $"{Source.CheckedCount:N0} of {total:N0} files checked. Click the drive to browse." : Phase.Text;
                _icon.Data = Visuals.Icon(complete ? "IcCheck" : Error != null ? "IcAlert" : "IcDrive");
                _icon.Fill = V.Res(complete ? "Success" : Error != null ? "Warning" : "Text2");

                double fraction = checking && total > 0 ? Source.CheckedCount / (double)total : Progress.Fraction;
                long folders = Interlocked.Read(ref read.Dirs);
                _bar.Visibility = Done && !checking ? Visibility.Hidden : Visibility.Visible;
                Loading.SetHeld(_bar, !checking && read.Pause?.Paused == true);
                _bar.IsIndeterminate = !Done && fraction < 0;
                _bar.Value = Math.Max(0, fraction);
                _percent.Text = (Done && !checking) || fraction < 0 ? "" : fraction.ToString("P0");
                _bar.ToolTip = checking ? Phase.ToolTip : folders > 0 ? $"{folders:N0} folders read" : Phase.Text;
                if (!Done && read.Phase == DeletedSearchProgress.IndexPhase && fraction > 0 && fraction < 1)
                {
                    long bytes = Interlocked.Read(ref read.BytesRead);
                    double elapsed = read.DriveElapsed.TotalSeconds;
                    if (elapsed >= 2 && fraction >= .02 && read.Pause?.Paused != true)
                    {
                        var left = TimeSpan.FromSeconds(elapsed * (1 - fraction) / fraction);
                        Phase.Text = $"Index (about {Format.Duration(left)} left)";
                    }
                    Phase.ToolTip = _bar.ToolTip = $"Reading index records ({Format.Bytes(bytes)} of {Format.Bytes(Interlocked.Read(ref read.BytesToRead))}). " +
                        "The estimate covers this step only. SpaceTide checks the files after reading the index.";
                }
                _count.Text = Interlocked.Read(ref read.Files).ToString("N0");
                Latest.Text = Progress.LatestName ?? "—";
                Latest.ToolTip = Latest.Text;
            }
        }

        async Task SearchDrives(RecoverySource[] locations, CancellationTokenSource stop)
        {
            // Workers own their search handles and arrays until the whole drive is ready for browsing.
            _automaticChecks = true;
            _sources = locations.ToArray();
            _searchedTarget = _target;
            _scanResultsReady = true;
            DriveProgress.RowDefinitions.Clear();
            DriveProgress.Children.Clear();
            _runs = locations.Select(s => new DriveSearch(new RecoverySource(s.Volume, s.Paths), DriveProgress, ShowDriveFiles)).ToArray();
            ScanPanel.Visibility = Visibility.Visible;
            ScanDetails.IsEnabled = true;
            ShowScanDetails(locations.Length <= 6);
            Rebuild();
            RefreshScan();
            UpdateRecoveryActivity();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += (s, e) => { if (!_detached) RefreshScan(); };
            timer.Start();
            async Task One(int index)
            {
                var run = _runs[index];
                var pause = _searchPause;
                run.Progress.Read.Pause = pause;
                run.Error = await Task.Run(() => WorkPause.Run(pause, () => run.Source.Look(stop.Token, run.Progress, _openDrive)));
                run.Done = true;
                if (_detached) { run.Source.ClearSearch(); return; }
                _sources[index] = run.Source;
                UpdateRecoveryActivity();
                if (_automaticChecks && run.Source.Search != null) StartSourceChecks(run.Source);
                // Coalesce simultaneous drive completions on the same tick as the counters.
                _resultsChanged |= OnResultDrive(run.Source);
            }
            try { await Task.WhenAll(Enumerable.Range(0, locations.Length).Select(One)); }
            finally { timer.Stop(); }
            if (_detached) return;
            RefreshScan();
            if (_runs.All(r => r.Source.Search != null)) ShowScanDetails(false);
        }

        bool _resultsChanged, _scanResultsReady;
        void RefreshScan()
        {
            foreach (var run in _runs)
            {
                run.Show();
                int version = Volatile.Read(ref run.Progress.Version);
                if (version == run.Version) continue;
                run.Version = version;
                _resultsChanged |= OnResultDrive(run.Source) && _shown.Count < MaxRows;
            }
            int ready = _runs.Count(r => r.Done && r.Source.Search != null);
            int finished = _runs.Count(r => r.Done);
            int failed = _runs.Count(r => r.Error != null);
            string drives = _runs.Length == 1 ? "drive" : "drives";
            ScanHeading.Text = finished == _runs.Length ? Words.Get("Drive details") : _scanStop.IsCancellationRequested ? Words.Get("Stopping search")
                : _searchPause?.Paused == true ? Words.Get("Search paused") : Words.Get("Searching for deleted files");
            Loading.SetHeld(DiscoveryProgress, _searchPause?.Paused == true || _scanStop?.IsCancellationRequested == true);
            DiscoveryProgress.Visibility = finished < _runs.Length ? Visibility.Visible : Visibility.Collapsed;
            ScanTotals.Text = finished == _runs.Length
                ? $"{ready} of {_runs.Length} {drives} searched" + (failed > 0 ? $", {failed} failed" : "") +
                  (finished > ready + failed ? $", {finished - ready - failed} stopped" : "")
                : $"{finished} of {_runs.Length} {drives} finished";
            if (_resultsChanged && ShowDeleted.IsChecked == true && _pageStarts.Count == 0) RefreshLiveRows();
            _resultsChanged = false;
        }

        void UpdateRecoveryActivity()
        {
            if (_detached) return;
            bool searching = _scanResultsReady && _runs != null;
            int remaining = searching ? _runs.Count(r => !r.Done) : 0;
            string detail = null;
            if (_scanStop != null && (!searching || remaining > 0))
            {
                detail = Words.Get("Searching for deleted files");
                if (searching && _runs.Length > 1) detail += $" (search finished on {_runs.Length - remaining} of {_runs.Length} drives)";
            }
            _main.ShowToolActivity(this, "recover", detail, StopSearchAndChecks, _scanStop?.IsCancellationRequested == true,
                recoveryDrives: remaining, stopLabel: StopSearchLabel, pause: detail != null ? _searchPause : null);
        }

        void FitDriveDetails()
        {
            bool expanded = ScanTable.IsVisible && DriveProgress.RowDefinitions.Count > 1;
            BrowseArea.EnableResize(expanded);
            if (!expanded) return;
            double chosen = BrowseArea.ChosenHeight(0);
            double other = ((FrameworkElement)SearchTools.Content).DesiredSize.Height - DriveScroll.DesiredSize.Height;
            double desired = chosen > 0 ? Math.Max(74, chosen - other) : Controls.ProgressListHeight.ForHeight(_main.ActualHeight);
            // Keep the last drive in view when scrolled to the end. In a compact window the
            // notice below the list can scroll with the panel.
            double room = (chosen > 0 ? chosen : SearchTools.MaxHeight) - other + Notice.DesiredSize.Height;
            DriveScroll.MaxHeight = Math.Min(desired, Math.Max(25, room));
        }

        void ShowScanDetails(bool expanded)
        {
            ScanTable.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            ScanChevron.Data = Visuals.Icon(expanded ? "IcChevronDown" : "IcChevronRight");
            string action = expanded ? Words.Get("Hide drive details") : Words.Get("Show drive details");
            System.Windows.Automation.AutomationProperties.SetName(ScanDetails, action);
            ScanDetails.ToolTip = action;
        }

        void ScanDetails_Click(object sender, RoutedEventArgs e) => ShowScanDetails(ScanTable.Visibility != Visibility.Visible);

        const string StopSearchLabel = "Stop search and checks";

        void StopSearchAndChecks()
        {
            _scanStop?.Cancel();
            _searchPause?.Set(false);
            PauseChecks();
            UpdateRecoveryActivity();
            if (_scanResultsReady) RefreshScan();
            else ScanHeading.Text = Words.Get("Stopping search…");
        }

        void AddPreviewRows(List<RecoverRow> rows, Func<string, bool> filter)
        {
            if (_runs == null || !Wanted(RecoverState.FoundRecord)) return;
            foreach (var run in _runs)
            {
                if (run.Done || !OnResultDrive(run.Source)) continue;
                foreach (var file in run.Progress.Names())
                {
                    if (rows.Count >= MaxRows) return;
                    if (!InDateRange(file.Modified) || (filter != null && !filter(file.Name))) continue;
                    var row = RowOf(file.Name, file.Bytes, file.Modified, null,
                        file.Modified > 0 ? "Last changed " + DeletedFiles.Day(file.Modified, true) : null, run.Source.Volume.Root);
                    row.Source = run.Source;
                    row.PreviewRecord = file.Record;
                    row.Set(RecoverState.FoundRecord, Words.Get("Found in the drive's records. Its folder and recovery information are being checked."));
                    rows.Add(row);
                }
            }
        }

        // Record numbers are local to a drive. A preview and its finished row share the same identity.
        static (string Drive, int Key) Identity(RecoverRow row) => (row.Source.Volume.Root,
            row.PreviewRecord >= 0 ? row.PreviewRecord : row.File >= 0 ? row.Source.Search.Files.Record[row.File] : row.Key);

        static ScrollViewer ListScroll(DependencyObject parent)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                var viewer = child as ScrollViewer ?? ListScroll(child);
                if (viewer != null) return viewer;
            }
            return null;
        }

        bool _updatingRows;

        void RefreshLiveRows()
        {
            var scroll = ListScroll(List);
            int top = (int)(scroll?.VerticalOffset ?? 0);
            var anchor = top > 0 && top < _shown.Count ? _shown[top] : null;
            var selected = new HashSet<(string, int)>(List.SelectedItems.Cast<RecoverRow>().Select(Identity));
            _updatingRows = true;
            try
            {
                Rebuild(true);
                if (selected.Count > 0) List.SelectRows(_shown.Where(r => selected.Contains(Identity(r))));
            }
            finally { _updatingRows = false; }
            UpdateBar();
            if (anchor == null) return;
            var id = Identity(anchor);
            int at = _shown.FindIndex(r => Identity(r) == id);
            scroll?.ScrollToVerticalOffset(at >= 0 ? at : top);
        }
    }
}
