using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    public partial class RecoverView
    {
        MainWindow.WorkSlot _checkTurn;
        // the Pause of the running checks (their row in the footer): held, every checker waits before its next file
        WorkPause _checkPause;
        bool _automaticChecks, _checkFilterDirty;
        readonly Stopwatch _filterRefreshClock = Stopwatch.StartNew();
        long _nextFilterRefresh;
        static int CheckSlots => Math.Max(2, DeletedSearch.Checkers);
        readonly SemaphoreSlim _checkSlots = new SemaphoreSlim(CheckSlots);
        readonly DispatcherTimer _checkRefresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        readonly Dictionary<(RecoverySource, int), RecoverRow> _listedChecks = new Dictionary<(RecoverySource, int), RecoverRow>();

        void Check_Click(object sender, RoutedEventArgs e)
        {
            if (_demo || !CanStartCheck) return;
            StartCheck(PickedRows().Where(r => r.State == RecoverState.NotChecked).ToList());
        }

        bool CanStartCheck => _scanStop == null ? _work.IsCompleted : _scanResultsReady && !_scanStop.IsCancellationRequested;

        const string PauseChecksLabel = "Pause file checks";

        void CheckPause_Click(object sender, RoutedEventArgs e)
        {
            if (!_checkTask.IsCompleted)
            {
                if (_checkPause?.Paused == true) _checkPause.Set(false);   // held from the footer: carry on
                else PauseChecks();
                return;
            }
            if (!CanStartCheck) return;
            _automaticChecks = true;
            foreach (var source in _sources)
                if (source.Search != null) StartSourceChecks(source);
            UpdateBar();
        }

        void PauseChecks()
        {
            _automaticChecks = false;
            foreach (var source in _sources) source.PriorityChecks.Clear();
            _checking?.Cancel();
            _checkPause?.Set(false);
            UpdateBar();
        }

        void StartCheck(List<RecoverRow> rows)
        {
            foreach (var group in rows.Where(r => r.File >= 0 || r.Deletion >= 0).GroupBy(r => r.Source))
            {
                foreach (var row in group) group.Key.PriorityChecks.Enqueue(row.Key);
                StartSourceChecks(group.Key);
            }
        }

        void StartSourceChecks(RecoverySource source)
        {
            if (!source.CheckTask.IsCompleted || _detached || source.Search == null) return;
            if (_checkTask.IsCompleted)
            {
                _checkTurn?.Dispose();
                _checking?.Dispose();
                _checking = new CancellationTokenSource();
                if (_checkPause != null) _checkPause.Changed -= CheckPauseChanged;
                _checkPause = new WorkPause();
                _checkPause.Changed += CheckPauseChanged;
                _checkTurn = _main.ScheduleWork("recover", "Check deleted files", _checking.Token, "file-checks");
            }
            source.CheckTask = CheckSource(source, _checking.Token);
            _checkTask = Task.WhenAll(_sources.Select(s => s.CheckTask));
            _checkRefresh.Start();
            UpdateBar();
        }

        void CheckPauseChanged() => Dispatcher.BeginInvoke(new Action(() => { if (!_detached) UpdateBar(); }));

        // Only the dispatcher owns cursors, selections and results. Workers receive a bounded batch
        // of record numbers, never a page or a list of every file on the drive.
        bool NextCheck(RecoverySource source, out int key)
        {
            int files = source.Candidates.Count;
            while (true)
            {
                if (source.PriorityChecks.Count > 0) key = source.PriorityChecks.Dequeue();
                else if (_automaticChecks && source.CheckPosition < files + source.Gone.Count)
                {
                    int pos = source.CheckPosition++;
                    key = pos < files ? source.Candidates[pos] : -2 - source.Gone[pos - files];
                }
                else { key = 0; return false; }
                if (!source.HasOutcome(key) && source.Checking.Add(key)) return true;
            }
        }

        async Task CheckSource(RecoverySource source, CancellationToken token)
        {
            int previous = source.CheckedCount;
            var pause = _checkPause;
            var found = source.Search;
            var files = found.Files;
            bool Read(long cluster, int count, byte[] buffer)
            {
                token.ThrowIfCancellationRequested();
                return found.Read(cluster, count, buffer);
            }
            async Task Worker()
            {
                // Tiny files already held in their records can share a dispatch. A file that
                // needs the disk gets its own turn, so other drives and selected files can get in.
                var keys = new int[64];
                var results = new Recovery.Outcome[keys.Length];
                while (!token.IsCancellationRequested)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    await _checkSlots.WaitAsync(token);
                    int count = 0, start = source.CheckPosition;
                    try
                    {
                        while (!token.IsCancellationRequested && count < keys.Length && NextCheck(source, out int key))
                        {
                            keys[count++] = key;
                            if (_listedChecks.TryGetValue((source, key), out var row)) row.Set(RecoverState.Checking);
                            if (key < 0 || files.Data[key] == DeletedFiles.Clusters) break;
                        }
                        if (count == 0) return;
                        await Task.Run(() =>
                        {
                            for (int i = 0; i < count && !token.IsCancellationRequested; i++)
                            {
                                // (between files: a read of the drive is never left half done)
                                pause.Wait(token);
                                if (token.IsCancellationRequested) break;
                                int key = keys[i];
                                try
                                {
                                    results[i] = key >= 0 ? Recovery.Examine(files, key, found.ClusterSize, Read, found.InUse, found.Points, token)
                                                          : Recovery.ExamineGone(files, -2 - key, found.Points);
                                }
                                // (any error but a stop: one left unanswered was handed to every checker in turn, and ended them all)
                                catch (Exception ex) when (!(ex is OperationCanceledException))
                                {
                                    results[i] = new Recovery.Outcome { Proof = Proof.NotRead, What = ex.Message };
                                }
                            }
                        });
                    }
                    finally
                    {
                        _checkSlots.Release();
                        bool filtered = ShowDeleted.IsChecked == true && StateAll.IsChecked != true && OnResultDrive(source);
                        for (int i = 0; i < count; i++)
                        {
                            int key = keys[i];
                            source.Checking.Remove(key);
                            _listedChecks.TryGetValue((source, key), out var row);
                            var result = results[i];
                            if (result == null)
                            {
                                // A stop can interrupt any lane. Resume from the earliest unfinished batch.
                                source.CheckPosition = Math.Min(source.CheckPosition, start);
                                row?.Set(RecoverState.NotChecked);
                                continue;
                            }
                            source.RememberCheck(key, result);
                            results[i] = null;
                            if (row != null) Said(row, result);
                            if (filtered && !_checkFilterDirty &&
                                (row != null || (InDateRange(key < 0 ? files.Journal.Time[-2 - key] : files.DeletedOrModified(key)) &&
                                                 Wanted(key < 0 ? GoneState(result) : StateOf(result)))))
                                _checkFilterDirty = true;
                        }
                    }
                }
            }
            // Reserve capacity for drives still scanning. A slow read on this drive must
            // leave another ready drive room to start, even before that read returns.
            int drives = _sources.Length, slots = CheckSlots;
            int workers = Math.Max(1, slots / drives + (Array.IndexOf(_sources, source) < slots % drives ? 1 : 0));
            using var history = new ScanHistory.BackgroundRun("Check deleted files", string.Join("|", source.Paths));
            try
            {
                if (!await _checkTurn.Ready) { _automaticChecks = false; await history.FinishAsync("Stopped", "Removed from queue."); return; }
                await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Worker()));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { await history.FinishAsync("Failed", ex.Message); throw; }
            finally
            {
                await history.FinishAsync(token.IsCancellationRequested ? "Stopped" : "Completed", $"{source.CheckedCount - previous:N0} files checked.");
                if (!_detached) _ = Dispatcher.BeginInvoke(new Action(RefreshChecks), DispatcherPriority.Background);
            }
        }

        void RefreshChecks()
        {
            if (_checkTask.IsCompleted || _detached)
            {
                _checkRefresh.Stop();
                _checkTurn?.Dispose();
                _checkTurn = null;
            }
            if (_detached) return;
            if (_runs != null)
            {
                foreach (var run in _runs)
                    if (run.Done && run.Source.Search != null) run.Show();
            }
            long now = _filterRefreshClock.ElapsedMilliseconds;
            if (_checkFilterDirty && ShowDeleted.IsChecked == true && StateAll.IsChecked != true &&
                (_checkTask.IsCompleted || now >= _nextFilterRefresh))
            {
                _checkFilterDirty = false;
                RefreshLiveRows();
                long finished = _filterRefreshClock.ElapsedMilliseconds;
                // Leave time for input even when finding a page of rare matches is expensive.
                _nextFilterRefresh = finished + Math.Max(1000, 9 * (finished - now));
            }
            else UpdateBar();
        }

        readonly ProgressEstimate _checkEstimate = new ProgressEstimate();
        int _estimatedChecks;

        void ShowCheckProgress(bool checking, bool resume, int checkedFiles, int total)
        {
            bool searching = _runs != null && _runs.Any(run => !run.Done);
            bool show = (_scanStop == null || _scanResultsReady) && _runs != null && (checking || resume || (total > 0 && !searching));
            CheckPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            CheckPauseBtn.Visibility = show && (checking || resume) ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            bool stopping = checking && _checking?.IsCancellationRequested == true;
            bool held = checking && !stopping && _checkPause?.Paused == true;
            CheckHeading.Text = stopping ? "Pausing file checks…" : held ? "File checks paused" : checking
                ? _automaticChecks ? "Checking files across all pages" : "Checking selected files"
                : resume ? "File checks paused" : "File checks complete";
            double fraction = total > 0 ? checkedFiles / (double)total : 0;
            CheckCounts.Text = total == 0 ? "" : $"{checkedFiles:N0} of {total:N0} checked{(searching ? " on ready drives" : "")} ({Math.Floor(100 * fraction):0}%)";
            CheckProgress.Visibility = checking && !stopping ? Visibility.Visible : Visibility.Collapsed;
            CheckProgress.IsIndeterminate = checkedFiles == 0 && !held;
            CheckProgress.Value = fraction;
            Loading.SetHeld(CheckProgress, held || stopping);
            if (_estimatedChecks != total) _checkEstimate.Reset();
            _estimatedChecks = total;
            string time = _checkEstimate.Update(fraction, held || stopping || !checking);
            if (time.Length != 0) CheckCounts.Text += " · " + time;
            CheckPauseBtn.IsEnabled = !stopping && (checking || CanStartCheck);
            CheckPauseBtn.Content = stopping ? "Pausing…" : held ? "Resume file checks" : checking ? PauseChecksLabel : "Resume file checks";
            CheckPauseBtn.ToolTip = held ? "Continue checking files from where they were paused."
                : checking ? "Pause file checks. Any drive searches will continue."
                : "Continue checking the remaining files on searched drives.";
        }
    }
}
