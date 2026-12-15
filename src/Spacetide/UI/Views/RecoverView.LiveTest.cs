#if TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Spacetide.Cli;
using Spacetide.Core;
using Spacetide.Core.Recover;
using Spacetide.Core.Scanning;

namespace Spacetide.UI.Views
{
    public partial class RecoverView
    {
        // Hold each generated drive after its records have been decoded. Drive completion, failure and cancellation
        // can then be delivered in a known order while the window keeps accepting input.
        async Task<bool> CheckLiveDrives(string folder, List<string> report)
        {
            var labels = new[] { "System", "Projects", "Archive", "Photos", "Backup" };
            var locations = "HIJKL".Select((letter, index) =>
            {
                var volume = new VolumeInfo { Letter = letter, Root = letter + @":\", FileSystem = "NTFS", Label = labels[index] };
                return new RecoverySource(volume, new[] { volume.Root });
            }).ToArray();
            var image = MftBench.Make(36_000, out _, deleted: true);
            var gates = locations.Select(s => new ManualResetEventSlim()).ToArray();
            int readers = NtfsMftScanner.WorkersOverride;
            NtfsMftScanner.WorkersOverride = 1;
            _openDrive = (VolumeInfo volume, CancellationToken token, out string why, DeletedSearchProgress progress) =>
            {
                why = null;
                int index = volume.Letter - 'H';
                void WaitForDrive()
                {
                    if (!gates[index].Wait(TimeSpan.FromSeconds(30), token)) throw new TimeoutException();
                }
                if (index > 0)
                    progress.IndexBlockForTest = () => { if (progress.Read.Fraction >= index / 5.0) WaitForDrive(); };
                var scan = NtfsMftScanner.FindDeletedInImage(image, null, 0, progress, token);
                try
                {
                    scan.Files.Root = volume.Letter + ":";
                    for (int i = 0; i < scan.Files.Count; i++) scan.Files.Modified[i] += i * 5L + index;
                    if (index == 0) WaitForDrive();
                    if (index == 2) { why = "Drive disconnected"; scan.Dispose(); return null; }
                    return DeletedSearch.From(scan);
                }
                catch { scan.Dispose(); throw; }
            };
            _locations = locations;
            _target = ScanSet.Canonical(locations.Select(s => s.Volume.Root));
            ShowSearchTarget();
            _work = FindFiles();
            int held = 0;
            try
            {
                await Until(() => _shown.Any() && _runs.Select((r, i) => r.Progress.Read.Fraction >= (i == 0 ? 0.999 : i / 5.0)).All(reached => reached));
                bool preview = !_work.IsCompleted && !HasSearch && _shown.All(r => r.State == RecoverState.FoundRecord) &&
                    DriveProgress.RowDefinitions.Count == 5 && DriveHeadings.IsVisible && ScanPanel.IsVisible && List.IsEnabled && !CheckBtn.IsEnabled &&
                    DiscoveryProgress.IsVisible && DiscoveryProgress.IsIndeterminate;
                DateFilter.PickForTest("Custom range");
                DateFrom.SelectedDate = DateTime.Today.AddYears(5);
                preview &= _shown.Count == 0;
                DateFilter.PickForTest("Any time");
                preview &= _shown.Count > 0;
                while (held < CheckSlots) { await _checkSlots.WaitAsync(); held++; }
                bool footer = _main.ActivityTotal.Text == "1 recovery task across 5 active drives";
                bool serial = Settings.Current.OneJobAtATime;
                try
                {
                    Settings.Current.OneJobAtATime = true;
                    _main.ApplyWorkMode();
                    gates[0].Set();
                    await Until(() => _shown.Count == MaxRows && _shown[0].File >= 0);
                    footer &= _main.ActivityTotal.Text == "1 recovery task across 4 active drives, 1 queued";
                }
                finally { Settings.Current.OneJobAtATime = serial; _main.ApplyWorkMode(); }
                await Until(() => _main.ActivityTotal.Text == "2 recovery tasks across 5 active drives");
                using (var other = _main.ShowBusy("about", "Reading file details", holdsResults: false))
                    footer &= _main.ActivityTotal.Text == "2 recovery tasks across 5 active drives, 1 other running";
                await _main.Capture(Path.Combine(folder, "live-five-drives.png"));
                await _main.Capture(Path.Combine(folder, "drive-progress.png"), ScanPanel);
                ScanDetails.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                bool folded = ScanTable.Visibility == Visibility.Collapsed && _shown.Count == MaxRows;
                ScanDetails.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                folded &= ScanTable.Visibility == Visibility.Visible;
                var firstSearch = _sources[0].Search;
                var scroll = ListScroll(List);
                scroll.ScrollToVerticalOffset(500);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var anchor = Identity(_shown[(int)scroll.VerticalOffset]);
                List.SelectedItem = _shown[(int)scroll.VerticalOffset + 2];
                var picked = Identity((RecoverRow)List.SelectedItem);
                bool startedOnReady = !_work.IsCompleted && !_sources[0].CheckTask.IsCompleted;
                CheckPauseBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await _checkTask;
                _checkSlots.Release(held);
                held = 0;
                gates[1].Set();
                await Until(() => _shown.Any(r => r.Source.Volume.Letter == 'I'));
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                bool stayed = Identity(_shown[(int)scroll.VerticalOffset]) == anchor &&
                    List.SelectedItem is RecoverRow still && Identity(still) == picked;
                _runs[0].DriveButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                bool paused = _sources.Take(2).All(s => s.CheckedCount == 0 && s.CheckTask.IsCompleted);
                footer &= _main.ActivityTotal.Text == "1 recovery task across 3 active drives";
                var timed = _shown.Take(300).ToList();
                List.SelectRows(timed);
                var clock = Stopwatch.StartNew();
                Check_Click(CheckBtn, null);
                await _checkTask;
                report.Add($"First 300 resident files: {clock.ElapsedMilliseconds} ms; {timed.Count(r => r.State == RecoverState.Whole)} whole.");
                bool checkedWhileSearching = !_work.IsCompleted && timed.All(r => r.State == RecoverState.Whole) &&
                    _sources[0].CheckedCount == 300 && firstSearch != null;
                List.SelectedItem = null;
                int count = _shown.Count;
                bool filter = count == MaxRows && _shown.All(r => r.Source.Volume.Letter == 'H');
                // Ask for a file at the end of the page while the automatic queue is active.
                // Record its completion position on the dispatcher before regular work can catch up.
                var requested = _shown.Last();
                int priorityPosition = 0;
                requested.PropertyChanged += (sender, args) =>
                {
                    if (priorityPosition == 0 && requested.State == RecoverState.Whole)
                        priorityPosition = requested.Source.CheckedCount;
                };
                while (held < CheckSlots) { await _checkSlots.WaitAsync(); held++; }
                CheckPauseBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                List.SelectedItem = requested;
                Check_Click(CheckBtn, null);
                _checkSlots.Release(held);
                held = 0;
                var completeTime = Stopwatch.StartNew();
                await Until(() => priorityPosition > 0);
                bool priority = priorityPosition < 300 + 64 * CheckSlots + 1;
                ChooseResultDrive(locations[3].Volume.Root);
                filter &= _shown.Count > 0 && _shown.All(r => r.Source.Volume.Letter == 'K' && r.State == RecoverState.FoundRecord);
                // Keep browsing a drive whose scan is still blocked while the other drives check
                // every record, including results beyond their first page and outside this filter.
                await _checkTask;
                bool exhausted = !_work.IsCompleted && _sources.Take(2).All(src =>
                    src.Candidates.Count > MaxRows && src.CheckedCount == src.Candidates.Count + src.Gone.Count &&
                    src.Candidates.All(src.HasOutcome) && src.Gone.All(i => src.HasOutcome(-2 - i)));
                report.Add($"Background checks: {_sources.Take(2).Sum(src => src.CheckedCount):N0} files on two ready drives, {completeTime.ElapsedMilliseconds} ms after resume. Started on first ready drive {startedOnReady}, stop held across second drive {paused}, selected file checked first {priority} (file {priorityPosition:N0}), all pages checked while browsing a different drive {exhausted}.");
                ChooseResultDrive(null);
                gates[2].Set();
                await Until(() => _runs[2].Phase.Text == "Drive disconnected");
                footer &= _main.ActivityTotal.Text == "1 recovery task across 2 active drives";
                bool stopInPlace = FindBtn.IsVisible && FindBtn.IsEnabled && Equals(FindBtn.Content, "Stop search and checks");
                FindBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                stopInPlace &= !FindBtn.IsEnabled && Equals(FindBtn.Content, "Stopping…");
                await _work;
                footer &= _main.ActivityButton.Visibility == Visibility.Collapsed;
                ChooseResultDrive(locations[0].Volume.Root);
                bool kept = count == _shown.Count && ReferenceEquals(firstSearch, _sources[0].Search) &&
                    _runs.Count(r => r.Source.Search != null) == 2 && _runs.Count(r => r.Error != null) == 1 &&
                    _runs.All(r => r.Done) && stopInPlace && FindBtn.IsEnabled && Equals(FindBtn.Content, "Look for deleted files") &&
                    _shown.All(r => r.State == RecoverState.Whole);
                ChooseResultDrive(null);
                bool all = _shown.Any(r => r.Source.Volume.Letter == 'I') && _shown.All(r => r.File >= 0);
                SetSearchLocations(locations[1].Volume.Root, new[] { locations[1] });
                bool retainedOnChange = _resultDrive == locations[1].Volume.Root && _shown.Count == MaxRows &&
                    _sources.Length == 5 && ReferenceEquals(_sources[0].Search, firstSearch) &&
                    Intro.Text.Contains("Previous search") && Equals(Intro.ToolTip, ScanSet.Describe(_searchedTarget));
                ChooseResultDrive(null);
                retainedOnChange &= _shown.Any(r => r.Source.Volume.Letter == 'H');
                var bar = scroll.Template.FindName("PART_VerticalScrollBar", scroll) as ScrollBar;
                var track = bar?.Track;
                bool positions = track != null;
                foreach (double fraction in new[] { 0.0, 0.5, 1.0 })
                {
                    scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * fraction);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    if (track == null) continue;
                    double distance = track.ActualHeight - track.Thumb.ActualHeight;
                    double y = track.Thumb.TranslatePoint(new Point(), track).Y;
                    positions &= Math.Abs(y - distance * fraction) < 1 && track.Thumb.ActualHeight >= 24;
                }
                report.Add($"Five live drives: early records {preview}, details collapse {folded}, selection and scroll anchor kept {stayed}, drive filter {filter}, " +
                    $"checked before completion {checkedWhileSearching}, search location change retained results {retainedOnChange}, completed drives retained after failure and cancellation {kept}, all drives restored by the filter {all}, scrollbar top/middle/end {positions}.");
                report.Add($"Recovery footer counts searching and checking drives across queueing, pausing, a failed drive, concurrent work and cancellation: {footer}.");
                // The same merged results must be reachable in order at the shipping page size.
                var expected = _shown.Select(Identity).ToArray();
                int largePage = MaxRows;
                MaxRows = PageSizes.Default(PagedList.Recover);
                Rebuild();
                bool pages = expected.Length == largePage;
                for (int start = 0; start < expected.Length; start += MaxRows)
                {
                    if (start > 0) Pages.Next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    int take = Math.Min(MaxRows, expected.Length - start);
                    pages &= _shown.Count == MaxRows && _shown.Take(take).Select(Identity).SequenceEqual(expected.Skip(start).Take(take));
                }
                report.Add($"First {expected.Length:N0} results in order across drives at {MaxRows:N0} rows per page: {pages}.");
                MaxRows = largePage;
                Rebuild();
                var pair = locations.Take(2).ToArray();
                bool slow = await CheckSlowDrive(pair, folder, report);
                bool stopActive = await CheckCombinedStop(pair, false, report);
                bool stopQueued = await CheckCombinedStop(pair, true, report);
                return pages && footer && priority && slow && stopActive && stopQueued && startedOnReady && paused && exhausted && preview && folded && stayed && filter && kept && all && positions && checkedWhileSearching && retainedOnChange;
            }
            finally
            {
                if (held > 0) _checkSlots.Release(held);
                foreach (var gate in gates) gate.Set();
                await _work;
                await _checkTask;
                foreach (var gate in gates) gate.Dispose();
                _openDrive = DeletedSearch.Open;
                NtfsMftScanner.WorkersOverride = readers;
            }
        }

        static async Task Until(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 10000) await Task.Delay(20);
            if (!condition()) throw new InvalidOperationException("Timed out waiting for recovery results");
        }

        async Task<bool> CheckCombinedStop(RecoverySource[] locations, bool queuedChecks, List<string> report)
        {
            using var reading = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            _openDrive = (VolumeInfo volume, CancellationToken token, out string why, DeletedSearchProgress progress) =>
            {
                why = null;
                if (volume == locations[1].Volume && !release.Wait(TimeSpan.FromSeconds(20), token)) throw new TimeoutException();
                var scan = RestoreFixtures.SampleDrive(out _);
                scan.Files.Root = volume.Root.TrimEnd('\\');
                var bits = scan.BitsNow;
                scan.BitsNow = (first, buffer) =>
                {
                    reading.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException();
                    return bits(first, buffer);
                };
                return DeletedSearch.From(scan);
            };
            bool serial = Settings.Current.OneJobAtATime;
            try
            {
                Settings.Current.OneJobAtATime = queuedChecks;
                _main.ApplyWorkMode();
                _locations = locations;
                _work = FindFiles();
                await Until(() => _runs[0].Done && !_sources[0].CheckTask.IsCompleted && (queuedChecks ? _checkTurn.Waiting : reading.IsSet));
                var found = _sources[0].Search;
                int checkedBefore = _sources[0].CheckedCount;
                var checkToken = _checking.Token;
                bool controls = FindBtn.IsEnabled && Equals(FindBtn.Content, "Stop search and checks") &&
                    CheckPauseBtn.IsVisible && Equals(CheckPauseBtn.Content, "Pause file checks");
                if (queuedChecks)
                {
                    _main.ShowView("about");
                    var row = _main.ToolActivities.Children.OfType<Controls.ToolActivity>().Single(r => r.Key == "recover");
                    var stop = MainWindow.Descendants<System.Windows.Controls.Button>(row)
                        .Single(b => b.IsVisible && Equals(b.Content, "Stop search and checks"));
                    stop.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                else FindBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                bool cancelled = _scanStop.IsCancellationRequested && checkToken.IsCancellationRequested && !_automaticChecks &&
                    !FindBtn.IsEnabled && Equals(FindBtn.Content, "Stopping…") && !CanStartCheck;
                await Until(() => _runs[1].Done);
                if (!queuedChecks) cancelled &= !_work.IsCompleted && !FindBtn.IsEnabled;
                release.Set();
                await Until(() => _work.IsCompleted && _checkTask.IsCompleted);
                _main.ShowView("recover");
                await Until(() => CheckPauseBtn.IsEnabled && Equals(CheckPauseBtn.Content, "Resume file checks"));
                bool retained = _sources[0].Search == found && _sources[1].Search == null && _sources[0].CheckedCount >= checkedBefore &&
                    _sources[0].CheckedCount < _sources[0].Candidates.Count && _sources[0].Checking.Count == 0 &&
                    _main.ActivityButton.Visibility == Visibility.Collapsed;
                CheckPauseBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await _checkTask;
                bool resumed = _sources[0].Candidates.All(_sources[0].HasOutcome) && _sources[1].Search == null;
                report.Add($"Stop search and checks from the {(queuedChecks ? "footer with queued checks" : "pane during a file read")}: controls {controls}, both stages stopped {cancelled}, partial results retained {retained}, remaining files checked on resume {resumed}.");
                return controls && cancelled && retained && resumed;
            }
            finally
            {
                release.Set();
                await _work;
                await _checkTask;
                Settings.Current.OneJobAtATime = serial;
                _main.ApplyWorkMode();
            }
        }

        async Task<bool> CheckSlowDrive(RecoverySource[] locations, string folder, List<string> report)
        {
            using var reading = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int large = -1;
            _openDrive = (VolumeInfo volume, CancellationToken token, out string why, DeletedSearchProgress progress) =>
            {
                why = null;
                bool slow = volume == locations[0].Volume;
                if (!slow && !reading.Wait(TimeSpan.FromSeconds(15), token)) throw new TimeoutException();
                var scan = RestoreFixtures.SampleDrive(out _);
                var files = scan.Files;
                files.Root = volume.Root.TrimEnd('\\');
                if (slow)
                {
                    // The initialized prefix is one cluster of erased data. The unwritten tail
                    // reads as zeros and takes the file past both former automatic byte limits.
                    large = Enumerable.Range(0, files.Count).Single(i => files.NameOf(i) == "clip.mp4");
                    files.Size[large] = (2L << 30) + scan.ClusterSize;
                    files.Written[large] = scan.ClusterSize;
                    files.Modified[large] = DateTime.UtcNow.ToFileTimeUtc();
                    var bits = scan.BitsNow;
                    scan.BitsNow = (first, buffer) =>
                    {
                        reading.Set();
                        if (!release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
                        return bits(first, buffer);
                    };
                }
                var search = DeletedSearch.From(scan);
                files.Journal = new DeleteJournal();
                files.Journal.Add(701, 5, 1, false, "journal-only.txt");
                search.Points.Add(folder, DateTime.UtcNow);
                return search;
            };
            _locations = locations;
            _work = FindFiles();
            try
            {
                await _work;
                var first = _sources[0];
                var other = _sources[1];
                await other.CheckTask;
                ChooseResultDrive(other.Volume.Root);
                bool independent = reading.IsSet && !first.CheckTask.IsCompleted && other.Gone.Count == 1 &&
                    other.CheckedCount == other.Candidates.Count + other.Gone.Count &&
                    _shown.Any(r => r.Deletion >= 0 && r.State == RecoverState.NameOnly);
                int pageSize = MaxRows;
                MaxRows = 5;
                Rebuild();
                Pages.Next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                int done = _sources.Sum(s => s.CheckedCount), total = _sources.Sum(s => s.Candidates.Count + s.Gone.Count);
                bool progress = _main.ActivityTotal.Text == "1 recovery task on 1 active drive" &&
                    Pages.Range.Text == "Page 2" && !ScanTable.IsVisible && !DiscoveryProgress.IsVisible &&
                    CheckProgress.IsVisible && !CheckProgress.IsIndeterminate && CheckHeading.Text.Contains("all pages") &&
                    CheckCounts.Text.Contains($"{done:N0} of {total:N0}") && CheckProgress.Value == done / (double)total;
                await _main.Capture(Path.Combine(folder, "checking-page-two.png"));
                MaxRows = pageSize;
                Rebuild();
                CheckPauseBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                release.Set();
                await _checkTask;
                bool stopped = !first.HasOutcome(large) && first.Checking.Count == 0;
                ChooseResultDrive(first.Volume.Root);
                progress &= !CheckProgress.IsVisible && CheckHeading.Text == "File checks paused" && CheckPauseBtn.IsEnabled;
                StateOpen.IsChecked = true;
                bool visibleBeforeResume = _shown.Any(row => row.File == large);
                CheckPauseBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await _checkTask;
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                bool liveFilter = visibleBeforeResume && _shown.Count == 0;
                StateAll.IsChecked = true;
                bool resumed = first.ListedOutcome(large)?.Proof == Proof.Erased &&
                    first.CheckedCount == first.Candidates.Count + first.Gone.Count;
                progress &= !CheckProgress.IsVisible && !CheckPauseBtn.IsVisible && CheckHeading.Text == "File checks complete";
                report.Add($"Check progress: global count and animated bar on page two with drive details folded, paused and complete states: {progress}.");
                report.Add($"Slow drive: the later drive finished automatically, including its journal-only file, while the first drive was reading {independent}. Stop interrupted the pending read {stopped}. Resume checked the file larger than 2 GiB and every remaining record {resumed}. The unchecked filter emptied automatically {liveFilter}.");
                return independent && stopped && resumed && liveFilter && progress;
            }
            finally
            {
                release.Set();
                await _work;
                await _checkTask;
            }
        }

        internal async Task<bool> CheckManyDriveLayout(string[] paths, string image)
        {
            _madeUp = true;
            _demo = false;
            ShowDeleted.IsChecked = true;
            using var hold = new ManualResetEventSlim();
            _locations = paths.Select(path => new RecoverySource(new VolumeInfo { Root = path, Letter = path[0], FileSystem = "NTFS" }, new[] { path })).ToArray();
            _target = ScanSet.Canonical(paths);
            _openDrive = (VolumeInfo volume, CancellationToken token, out string why, DeletedSearchProgress progress) =>
            {
                why = null;
                if (volume.Root == paths.Last()) hold.Wait(token);
                var scan = RestoreFixtures.SampleDrive(out _);
                scan.Files.Root = volume.Letter + ":";
                progress.Found(scan.Files, 0);
                return DeletedSearch.From(scan);
            };
            _work = FindFiles();
            try
            {
                var clock = Stopwatch.StartNew();
                while ((_runs == null || _runs.Count(r => r.Done) < paths.Length - 1 || _shown.Count == 0) &&
                       clock.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(30);
                bool compact = ScanTable.Visibility == Visibility.Collapsed && _shown.Count > 0 && List.IsEnabled;
                _main.ShowView("about");
                var activity = _main.ToolActivities.Children.OfType<Controls.ToolActivity>().Single(row => row.Key == "recover");
                var link = MainWindow.Descendants<System.Windows.Controls.Button>(activity)
                    .Single(b => Equals(b.Content, "Recover"));
                compact &= activity.IsVisible;
                link.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                compact &= _main.ViewHost.Content == this && activity.IsVisible && _main.BusyOverlay.Visibility != Visibility.Visible;
                ScanDetails.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                UpdateLayout();
                DriveScroll.ScrollToEnd();
                UpdateLayout();
                var last = _runs.Last().DriveButton;
                double lastBottom = last.TranslatePoint(new Point(0, last.ActualHeight), DriveScroll).Y;
                double panelBottom = last.TranslatePoint(new Point(0, last.ActualHeight), SearchTools).Y;
                bool bounded = DriveScroll.ActualHeight <= DriveScroll.MaxHeight && DriveScroll.ScrollableHeight > 0 &&
                    panelBottom >= last.ActualHeight && panelBottom <= SearchTools.ActualHeight + 1 &&
                    lastBottom > 0 && lastBottom <= DriveScroll.ActualHeight + 1 && List.ActualHeight >= 75;
                await Task.Delay(180);
                await _main.Capture(image);
                last.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return compact && bounded && _resultDrive == paths.Last();
            }
            finally
            {
                hold.Set();
                await _work;
                await _checkTask;
                _openDrive = DeletedSearch.Open;
            }
        }

    }
}
#endif
