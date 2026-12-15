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
using Spacetide.Core.Copy;

namespace Spacetide.UI.Views
{
    internal partial class CopyView
    {
        async void Go_Click(object sender, RoutedEventArgs e)
        {
            if (_stop != null || _adding || !Go.IsEnabled) return;
            bool review = ReviewMove;
            if (Picked.Results is ScanFiles files && !files.Current)
            {
                _main.Toast(Words.Get("The scan changed. Open the matching files again."));
                return;
            }
            var batch = review ? null : WithoutCovered(Picked.Batch<Item>());
            if (!review && batch.Length == 0) return;
            bool move = Moving;
            var clash = Clash;
            string action = move ? Words.Get("Move") : Words.Get("Copy"), doing = move ? Words.Get("Moving") : Words.Get("Copying");
            string target;
            try
            {
                target = Here ? "" : Environment.ExpandEnvironmentVariables(To.Text.Trim().Trim('"'));
                if (!Here)
                {
                    string full = IgnoredPaths.Normalize(target) ?? throw new ArgumentException();
                    if (!review) target = full;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
            {
                Dialogs.Info(_main, Words.Get("Choose where the items go"), "Enter a whole path, such as E:\\Backup, or choose a folder with Browse.");
                return;
            }
            bool verify = move || Verify.IsChecked == true;
            using var stop = _stop = new CancellationTokenSource();
            Picked.Locked = true;
            Where.IsEnabled = Sorting.IsEnabled = Choices.IsEnabled = false;
            CopyResult result = null;
            var watch = Stopwatch.StartNew();
            var pause = new WorkPause();
            try
            {
                using var running = new Controls.RunningButton(Go, stop, Words.Get("Stop"));
                using var turn = _main.ScheduleWork("copy", action, stop.Token, resource: MainWindow.WorkResource.FileChanges);
                if (!await turn.Ready) return;

                if (review)
                {
                    await MoveWithPreview(target, pause, stop);
                    return;
                }

                // what there is to copy, and what is in its way
                long listedFiles = 0, listedBytes = 0;
                CopyPlan plan;
                using (var listing = _main.ShowBusy("copy", "Reading what to " + (move ? "move" : "copy"), stop.Cancel, Words.Get("Stop"), holdsResults: false))
                using (Every(150, () => listing.Update(null, -1,
                    $"{ToolList.Count(Interlocked.Read(ref listedFiles), "file", "files")} · {Format.Bytes(Interlocked.Read(ref listedBytes))}")))
                    plan = await Task.Run(() => CopyPlan.Make(batch.Select(item => item.Path).ToArray(), target, clash, Environment.ProcessorCount,
                        stop.Token, (files, bytes) => { Interlocked.Exchange(ref listedFiles, files); Interlocked.Exchange(ref listedBytes, bytes); }, move));
                stop.Token.ThrowIfCancellationRequested();
                string room = CopyRun.NoRoom(plan);
                if (room != null)
                {
                    Dialogs.Info(_main, Words.Get("Not enough room"), room);
                    return;
                }
                if (plan.Replaced > 0 && !Dialogs.Confirm(_main, $"Replace {ToolList.Count(plan.Replaced, "file", "files")}?",
                        $"{ToolList.Count(plan.Replaced, "file", "files")} ({Format.Bytes(plan.ReplacedBytes)}) in {target} " +
                        (plan.Replaced == 1 ? "is" : "are") + " replaced by the " + (plan.Replaced == 1 ? "file" : "files") + " you " +
                        (move ? "move" : "copy") + " there. A replaced file does not go to the Recycle Bin.", Words.Get("Replace"), danger: true))
                    return;

                watch.Restart();
                var progress = new CopyProgress();
                using var busy = _main.ShowBusy("copy", doing, stop.Cancel, Words.Get("Stop"), pause: pause);
                using (Every(150, () =>
                {
                    var sample = CopyStatus.Read(plan, progress, watch.Elapsed - pause.Held);
                    string folder = progress.Folder();
                    string detail = sample.Count + (sample.Speed.Length == 0 ? "" : " · " + sample.Speed);
                    busy.Update(sample.Title, sample.Fraction, folder == null ? detail : detail + "\n" + folder);
                }))
                    result = await Task.Run(() => WorkPause.Run(pause, () =>
                        CopyRun.Run(plan, new CopyOptions { Move = move, Verify = verify, Pause = pause },
                            stop.Token, progress)));
                Report(result, watch.Elapsed - pause.Held);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (!_main.IsClosed) _main.Toast("Stopped. Nothing was " + (move ? "moved." : "copied."));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!_main.IsClosed) Dialogs.Info(_main, move ? Words.Get("This cannot be moved") : Words.Get("This cannot be copied"), ex.Message);
            }
            catch (Exception ex)
            {
                if (!_main.IsClosed) Dialogs.Info(_main, (move ? "The move" : "The copy") + " was interrupted", ex.Message);
            }
            finally
            {
                _stop = null;
                Picked.Locked = false;
                Where.IsEnabled = Sorting.IsEnabled = Choices.IsEnabled = true;
                if (result != null)
                {
                    // what is done leaves the list; what is not stays, to be tried again (with "Skip it", only the rest is copied)
                    bool whole = !result.Stopped && result.Failed == 0 && result.Kept == 0;
                    if (!move && whole && Picked.Results is ScanFiles scan)
                    {
                        scan.Remove(batch);
                        if (scan.Count == 0) Picked.Results = null;
                    }
                    else foreach (var item in batch)
                        if (move ? !Exists(item) : whole) _queue.Remove(item.Path);
                    var tree = AppState.I.Tree;
                    if (tree != null && (result.Files + result.Moved + result.FoldersMoved + result.FoldersMade > 0) &&
                        (Holds(tree, target) || move && batch.Any(item => Holds(tree, item.Path))))
                        _main.RefreshAfterFileChanges();
                }
                if (!_main.IsClosed) ExclusionsChanged();
            }
        }

        /// <summary>Says what a run did: in passing when all went well, in a window that stays when something did not.</summary>
        void Report(CopyResult r, TimeSpan took)
        {
            if (_main.IsClosed) return;
            var result = CopyStatus.Describe(r, took);
            if (result.Details == null) _main.Toast(result.Summary);
            else Dialogs.Info(_main, result.Summary, result.Details, review: true);
        }

        static IDisposable Every(int milliseconds, Action tick)
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (s, e) => tick();
            timer.Start();
            return new Ticking(timer);
        }

        sealed class Ticking : IDisposable
        {
            readonly DispatcherTimer _timer;
            internal Ticking(DispatcherTimer timer) => _timer = timer;
            public void Dispose() => _timer.Stop();
        }

        static bool Exists(Item item)
        {
            try { return (int)new FileInfo(Core.Organize.Organizer.Long(item.Path)).Attributes != -1; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }
        }

        /// <summary>Whether a scan holds a path, or the nearest folder above it that it could hold.</summary>
        static bool Holds(FileTree tree, string path)
        {
            for (string p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                if (tree.FindByPath(p) >= 0) return true;
            return false;
        }

        /// <summary>The picked items without those inside a picked folder, which goes with everything in it.</summary>
        static Item[] WithoutCovered(IEnumerable<Item> items)
        {
            var picked = items.ToArray();
            var folders = new HashSet<string>(picked.Where(item => item.IsFolder).Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
            if (folders.Count == 0) return picked;
            return picked.Where(item =>
            {
                for (int i = item.Path.LastIndexOf('\\'); i > 2; i = item.Path.LastIndexOf('\\', i - 1))
                    if (folders.Contains(item.Path.Substring(0, i))) return false;
                return true;
            }).ToArray();
        }
    }
}
