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
        /// <summary>What a file counts for on the bar beside its bytes: making one takes about as long as writing this
        /// much (measured: some 12,000 small files a second where data goes at 2 GB/s).</summary>
        const long FileWeight = 128 << 10;

        async void Go_Click(object sender, RoutedEventArgs e)
        {
            if (_stop != null || _adding || !Go.IsEnabled) return;
            var batch = WithoutCovered(Picked.Batch<Item>());
            if (batch.Length == 0) return;
            bool move = Moving;
            var clash = Clash;
            string action = move ? "Move" : "Copy", doing = move ? "Moving" : "Copying";
            string target;
            try
            {
                target = Environment.ExpandEnvironmentVariables(To.Text.Trim().Trim('"'));
                if (!Path.IsPathRooted(target) || target.Length < 3) throw new ArgumentException();
                target = Path.GetFullPath(target);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
            {
                Dialogs.Info(_main, "Choose where the items go", "Enter a whole path, such as E:\\Backup, or choose a folder with Browse.");
                return;
            }
            bool verify = move || Verify.IsChecked == true;
            using var stop = _stop = new CancellationTokenSource();
            Picked.Locked = true;
            Where.IsEnabled = Choices.IsEnabled = false;
            CopyResult result = null;
            var watch = Stopwatch.StartNew();
            var pause = new WorkPause();
            try
            {
                using var running = new Controls.RunningButton(Go, stop, "Stop");
                using var turn = _main.ScheduleWork("copy", action, stop.Token, resource: MainWindow.WorkResource.FileChanges);
                if (!await turn.Ready) return;

                // what there is to copy, and what is in its way
                long listedFiles = 0, listedBytes = 0;
                CopyPlan plan;
                using (var listing = _main.ShowBusy("copy", "Reading what to " + (move ? "move" : "copy"), stop.Cancel, "Stop", holdsResults: false))
                using (Every(150, () => listing.Update(null, -1,
                    $"{ToolList.Count(Interlocked.Read(ref listedFiles), "file", "files")} · {Format.Bytes(Interlocked.Read(ref listedBytes))}")))
                    plan = await Task.Run(() => CopyPlan.Make(batch.Select(item => item.Path).ToArray(), target, clash, Environment.ProcessorCount,
                        stop.Token, (files, bytes) => { Interlocked.Exchange(ref listedFiles, files); Interlocked.Exchange(ref listedBytes, bytes); }, move));
                stop.Token.ThrowIfCancellationRequested();
                string room = CopyRun.NoRoom(plan);
                if (room != null)
                {
                    Dialogs.Info(_main, "Not enough room", room);
                    return;
                }
                if (plan.Replaced > 0 && !Dialogs.Confirm(_main, $"Replace {ToolList.Count(plan.Replaced, "file", "files")}?",
                        $"{ToolList.Count(plan.Replaced, "file", "files")} ({Format.Bytes(plan.ReplacedBytes)}) in {target} " +
                        (plan.Replaced == 1 ? "is" : "are") + " replaced by the " + (plan.Replaced == 1 ? "file" : "files") + " you " +
                        (move ? "move" : "copy") + " there. A replaced file does not go to the Recycle Bin.", "Replace", danger: true))
                    return;

                watch.Restart();
                var progress = new CopyProgress();
                long total = plan.Files + plan.Kept;
                using var busy = _main.ShowBusy("copy", doing, stop.Cancel, "Stop", pause: pause);
                using (Every(150, () =>
                {
                    long files = progress.Files(), bytes = progress.Bytes();
                    double seconds = Math.Max(0.05, (watch.Elapsed - pause.Held).TotalSeconds);
                    string text = progress.Phase == 3 ? "Removing the originals" : progress.Phase == 2 ? "Finishing" : doing;
                    string detail = progress.Phase == 3
                        ? $"{progress.Removed():N0} of {ToolList.Count(files, "file", "files")}"
                        : $"{files:N0} of {ToolList.Count(total, "file", "files")} · {Format.Bytes(bytes)} of {Format.Bytes(plan.Bytes)}" +
                          (bytes / seconds >= 1 << 20 ? $" · {Format.Bytes((long)(bytes / seconds))}/s" : files > 0 ? $" · {files / seconds:N0} files/s" : "");
                    string folder = progress.Folder();
                    double fraction = (bytes + (double)files * FileWeight) / Math.Max(1, plan.Bytes + (double)total * FileWeight);
                    busy.Update(text, plan.WholeFolders > 0 && total == 0 ? -1 : Math.Min(1, fraction), folder == null ? detail : detail + "\n" + folder);
                }))
                    result = await Task.Run(() => WorkPause.Run(pause, () =>
                        CopyRun.Run(plan, new CopyOptions { Move = move, Verify = verify, Pause = pause },
                            stop.Token, progress)));
                Report(result, plan, watch.Elapsed - pause.Held);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (!_main.IsClosed) _main.Toast("Stopped. Nothing was " + (move ? "moved." : "copied."));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!_main.IsClosed) Dialogs.Info(_main, move ? "This cannot be moved" : "This cannot be copied", ex.Message);
            }
            catch (Exception ex)
            {
                if (!_main.IsClosed) Dialogs.Info(_main, (move ? "The move" : "The copy") + " was interrupted", ex.Message);
            }
            finally
            {
                _stop = null;
                Picked.Locked = false;
                Where.IsEnabled = Choices.IsEnabled = true;
                if (result != null)
                {
                    // what is done leaves the list; what is not stays, to be tried again (with "Skip it", only the rest is copied)
                    bool whole = !result.Stopped && result.Failed == 0 && result.Kept == 0;
                    foreach (var item in batch)
                        if (move ? !Exists(item) : whole) _queue.Remove(item.Path);
                    var tree = AppState.I.Tree;
                    if (tree != null && (result.Files + result.Moved + result.FoldersMoved + result.FoldersMade > 0) &&
                        (Holds(tree, target) || move && batch.Any(item => Holds(tree, item.Path))))
                        _main.RefreshAfterFileChanges();
                }
                if (!_main.IsClosed) Picked.Refresh();
            }
        }

        /// <summary>Says what a run did: in passing when all went well, in a window that stays when something did not.</summary>
        void Report(CopyResult r, CopyPlan plan, TimeSpan took)
        {
            if (_main.IsClosed) return;
            bool move = r.Move;
            long gone = r.Moved + r.Removed;
            string done = move
                ? "Moved " + (gone == 0 && r.FoldersMoved > 0 ? ToolList.Count(r.FoldersMoved, "folder", "folders")
                    : ToolList.Count(gone, "file", "files") + (r.FoldersMoved > 0 ? " and " + ToolList.Count(r.FoldersMoved, "whole folder", "whole folders") : ""))
                : "Copied " + ToolList.Count(r.Files, "file", "files");
            if (r.Bytes > 0) done += " (" + Format.Bytes(r.Bytes) + ")";
            done += " in " + Format.Duration(took);
            if (r.Verified && r.Checked > 0) done += r.Files == 1 ? ", read back from the drive" : ", each read back from the drive";
            done = (r.Stopped ? "Stopped. " : "") + done + ".";
            var notes = new List<string>();
            if (r.Skipped > 0) notes.Add(ToolList.Count(r.Skipped, "file was", "files were") + " already there and left as " + (r.Skipped == 1 ? "it is." : "they are."));
            if (r.Kept > 0)
                notes.Add(ToolList.Count(r.Kept, "original was", "originals were") + " copied but not removed: a program has " +
                          (r.Kept == 1 ? "it" : "them") + " open, or " + (r.Kept == 1 ? "it" : "they") + " changed meanwhile.");
            if (r.LinksLeft > 0) notes.Add(ToolList.Count(r.LinksLeft, "link to another folder was", "links to other folders were") + " not followed.");
            if (r.StreamsLost > 0)
                notes.Add(ToolList.Count(r.StreamsLost, "file", "files") + " lost data stored beside " + (r.StreamsLost == 1 ? "it" : "them") +
                          ", which the drive written to cannot keep.");
            if (r.DatesLeft > 0) notes.Add(ToolList.Count(r.DatesLeft, "copy", "copies") + " could not be given the original's dates.");
            if (r.Failed == 0 && r.Kept == 0 && r.StreamsLost == 0)
            {
                _main.Toast(done + (notes.Count > 0 ? " " + string.Join(" ", notes) : ""));
                return;
            }
            var errors = new List<string>(r.Errors.Take(12).Select(error => error.Replace("\n", "\n    ")));
            if (r.ErrorCount > errors.Count) errors.Add($"… and {r.ErrorCount - errors.Count:N0} more.");
            string failed = r.Failed == 0 ? "" :
                ToolList.Count(r.Failed, "item", "items") + " could not be " + (move ? "moved" : "copied") + (move ? ", and stayed where " + (r.Failed == 1 ? "it was." : "they were.") : ".");
            Dialogs.Info(_main, r.Failed > 0 ? failed : done,
                string.Join("\n\n", new[] { r.Failed > 0 ? done : null }.Concat(notes).Concat(errors).Where(text => !string.IsNullOrEmpty(text))), review: true);
        }

        /// <summary>Calls <paramref name="tick"/> on this thread every so many milliseconds until disposed.</summary>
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
