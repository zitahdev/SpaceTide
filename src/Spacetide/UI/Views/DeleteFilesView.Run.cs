using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using static Spacetide.Core.FileErasure;

namespace Spacetide.UI.Views
{
    internal partial class DeleteFilesView
    {
        async void Review_Click(object sender, RoutedEventArgs e)
        {
            if (_stop != null || _adding || !Review.IsEnabled || !TryPasses(out int passes)) return;
            var batch = WithoutCoveredItems(Picked.Batch<Target>());
            if (batch.Length == 0) return;
            int folders = batch.Count(item => item.IsFolder);
            var method = Choice;
            bool overwrite = method >= Method.Zero;
            bool verify = overwrite && (method == Method.ThreePass || Verify.IsChecked == true);
            string chosen = MethodPicker.Choices[(int)method].Content.ToString();
            string action = method == Method.Recycle ? Words.Get("Move to Recycle Bin") : overwrite ? Words.Get("Overwrite and delete") : Words.Get("Delete permanently");
            string why = overwrite ? $"{chosen}. {passes} full {(passes == 1 ? "write" : "writes")} per file" + (verify ? ", then read back and verify" : "") + " before permanent deletion. Stopping can leave a partly overwritten file." :
                method == Method.Delete ? Words.Get("Skip the Recycle Bin. This cannot be undone.") : Words.Get("You can restore these items until the bin is emptied.");
            using var stop = _stop = new CancellationTokenSource();
            Picked.Locked = true;
            MethodPicker.IsEnabled = OverwriteOptions.IsEnabled = false;
            var removed = new HashSet<string>(StringComparer.Ordinal);
            var removedFolders = new HashSet<string>(StringComparer.Ordinal);
            var changedFolders = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var running = new Controls.RunningButton(Review, stop, Words.Get("Stop"));
                using var turn = _main.ScheduleWork("delete", action, stop.Token, resource: MainWindow.WorkResource.FileChanges);
                if (!await turn.Ready) return;
                if (batch.Any(item => item.NeedsFolderReview)) await ReviewFolderPreviews(batch, stop);
                stop.Token.ThrowIfCancellationRequested();
                string what = CountLabel(batch.Sum(item => (long)item.FileCount), "file", "files");
                if (folders > 0)
                    what = CountLabel(folders, "selected folder", "selected folders") + ", " +
                        CountLabel(batch.Sum(item => (long)item.SubfolderCount), "subfolder", "subfolders") + " and " + what;
                what += $" ({Format.Bytes(batch.Sum(item => item.Bytes))})";
                if (!Dialogs.Confirm(_main, action + "?", what + "\n\n" + why, action, danger: true, review: true,
                    paths: batch.Select(f => f.Path).ToArray())) return;
                var pause = new WorkPause();
                using var busy = _main.ShowBusy("delete", action, stop.Cancel, Words.Get("Stop"), pause: pause);
                var watch = Stopwatch.StartNew();
                using var history = Actions.History("Delete");
                IntPtr window = new WindowInteropHelper(_main).Handle;
                var errors = new List<string>();
                int failed = 0, completed = 0, shellPermanent = 0;
                void Done(Target file, bool recycled)
                {
                    if (!removed.Add(file.Path)) return;
                    completed++;
                    if (file.Folder != null) removedFolders.Add(file.Path);
                    history.Record(recycled ? FileHistory.Recycled : FileHistory.Deleted, file.Path,
                        recycled || file.Folder == null ? file.Bytes : -1);
                }
                void Failed(string message)
                {
                    failed++;
                    if (errors.Count < 12) errors.Add(message);
                }
                await Task.Run(() => WorkPause.Run(pause, () =>
                {
                    if (method == Method.Recycle)
                    {
                        var byPath = batch.ToDictionary(f => f.Path, StringComparer.Ordinal);
                        string error = ShellRecycle.Run(batch.Select(f => f.Path).ToArray(), window,
                            (path, recycled) => { Done(byPath[path], recycled); if (!recycled) shellPermanent++; },
                            path =>
                            {
                                pause.Wait(stop.Token);   // asked of each file before Windows recycles it
                                if (stop.IsCancellationRequested) return false;
                                var item = byPath[path];
                                if (item.Folder != null) CheckFolder(item, stop.Token);
                                else if (!item.Same(FileErasure.Review(path)))
                                    throw new IOException(Words.Get("The file changed since review. Add it again."));
                                return true;
                            }, failed: (path, reason) => Failed(path + "\n" + reason), stop: stop.Token);
                        if (error != null) errors.Add(error);
                        return;
                    }
                    using var writer = new FileErasure.Writer(method, passes, verify);
                    for (int i = 0; i < batch.Length && !stop.IsCancellationRequested; i++)
                    {
                        var file = batch[i];
                        void Progress(int pass, long offset)
                        {
                            if (watch.ElapsedMilliseconds < 140) return;
                            watch.Restart();
                            double fraction = (i + ((pass - 1) + offset / (double)Math.Max(1, file.Bytes)) / (passes + (verify ? 1 : 0))) / batch.Length;
                            string detail = $"{i + 1:N0} of {batch.Length:N0}  {file.Name}" + (pass > passes ? "  (verifying)" : overwrite ? $"  (pass {pass} of {passes})" : "");
                            Dispatcher.Invoke(() => busy.Update(action, fraction, detail));
                        }
                        try
                        {
                            Progress(1, 0);
                            if (file.Folder == null)
                            {
                                writer.Remove(file, stop.Token, Progress);
                                Done(file, false);
                                continue;
                            }
                            var folderProgress = new FastDelete.Progress
                            {
                                Removed = (path, bytes) =>
                                {
                                    if (path == file.Path) return;
                                    history.Record(FileHistory.Deleted, path, bytes);
                                    if (_queue.ContainsKey(path))
                                        lock (removed) removed.Add(path);
                                }
                            };
                            var result = RemoveFolder(file, overwrite ? writer : null, folderProgress, stop.Token);
                            if (result.RootRemoved) Done(file, false);
                            else
                            {
                                if (folderProgress.Files > 0 || folderProgress.Dirs > 0) changedFolders.Add(file.Path);
                                if (result.ErrorSamples.Count > 0)
                                    Failed(file.Path + "\n" + string.Join("\n", result.ErrorSamples) +
                                        "\nAdd the folder again to review its current contents.");
                            }
                        }
                        catch (OperationCanceledException) { break; }
                        catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException || ex is CryptographicException)
                        {
                            Failed(file.Path + "\n" + ShellRecycle.Failure(ex));
                        }
                    }
                }));
                string outcome = (stop.IsCancellationRequested ? "Stopped. " : "") +
                    (method == Method.Recycle ? $"Recycled {completed - shellPermanent:N0}" : $"Deleted {completed:N0}") +
                    $" of {QueueLabel(batch.Length, folders)}.";
                if (shellPermanent > 0) outcome += $" Windows permanently deleted {shellPermanent:N0}.";
                if (failed > errors.Count) errors.Add($"… and {failed - errors.Count:N0} more.");
                if (completed != batch.Length || errors.Count > 0)
                    Dialogs.Info(_main, outcome, string.Join("\n\n", errors.DefaultIfEmpty("Remaining items are still listed.")), review: true);
                else _main.Toast(outcome);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (!_main.IsClosed) _main.Toast(Words.Get("Deletion stopped."));
            }
            catch (Exception ex) { Dialogs.Info(_main, Words.Get("Deletion interrupted"), ex.Message); }
            finally
            {
                if (removedFolders.Count > 0)
                    foreach (string path in _queue.Keys)
                        if (HasQueuedAncestor(path, removedFolders)) removed.Add(path);
                foreach (string path in removed) _queue.Remove(path);
                _stop = null;
                Picked.Locked = false;
                MethodPicker.IsEnabled = OverwriteOptions.IsEnabled = true;
                Refilter();
                var tree = AppState.I.Tree;
                if (tree != null && (removed.Any(path => tree.FindByPath(path) >= 0) ||
                    changedFolders.Any(path => tree.FindByPath(path) >= 0) ||
                    (removedFolders.Count > 0 && ScanSet.Parts(tree.Target).Any(path => HasQueuedAncestor(path, removedFolders)))))
                    _main.RefreshAfterFileChanges();
            }
        }

        async Task ReviewFolderPreviews(Target[] batch, CancellationTokenSource stop)
        {
            var pause = new WorkPause();
            var progress = new ScanProgress { Pause = pause };
            using var busy = _main.ShowBusy("delete", Words.Get("Reviewing current folder contents"), stop.Cancel, Words.Get("Stop review"), holdsResults: false, pause: pause);
            string path = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            string lastDetail = null;
            timer.Tick += (s, e) =>
            {
                if (stop.IsCancellationRequested || _main.IsClosed) return;
                string detail = $"{CountLabel(Interlocked.Read(ref progress.Files), "file", "files")} · " +
                    $"{CountLabel(Interlocked.Read(ref progress.Dirs), "folder", "folders")}\n{Volatile.Read(ref path)}";
                if (detail != lastDetail) busy.Update(null, -1, lastDetail = detail);
            };
            timer.Start();
            try
            {
                await Task.Run(() =>
                {
                    for (int i = 0; i < batch.Length; i++)
                    {
                        var item = batch[i];
                        if (!item.NeedsFolderReview) continue;
                        pause.Wait(stop.Token);
                        Volatile.Write(ref path, item.Path);
                        try { batch[i] = ReviewFolder(item.Path, item.Stamp, progress, stop.Token); }
                        catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException || ex is ScanException)
                        { throw new IOException(item.Path + "\n\n" + ex.Message, ex); }
                    }
                    pause.Wait(stop.Token);
                }, stop.Token);
            }
            finally { timer.Stop(); }
        }

        static Target[] WithoutCoveredItems(IEnumerable<Target> items)
        {
            var selected = items.ToArray();
            var folders = new HashSet<string>(selected.Where(item => item.IsFolder).Select(item => item.Path), StringComparer.Ordinal);
            return folders.Count == 0 ? selected : selected.Where(item => !HasQueuedAncestor(item.Path, folders)).ToArray();
        }

        static bool HasQueuedAncestor(string path, HashSet<string> folders)
        {
            for (int i = path.LastIndexOf('\\'); i > 2; i = path.LastIndexOf('\\', i - 1))
                if (folders.Contains(path.Substring(0, i))) return true;
            return false;
        }
    }
}
