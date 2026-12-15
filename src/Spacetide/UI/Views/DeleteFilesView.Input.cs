using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;
using static Spacetide.Core.FileErasure;

namespace Spacetide.UI.Views
{
    internal partial class DeleteFilesView
    {
        internal string SearchLocation { get; private set; }

        async void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_adding || _stop != null) return;
            var choice = ScanSetDialog.AddItems(_main, SearchLocation, _queue.Keys, deleting: true);
            if (!choice.Show()) return;
            var added = choice.Search.Result;
            if (choice.Search.Source.Length > 0) SearchLocation = choice.Search.Source;
            // Items of a scan are reviewed from it. Paths no scan holds are reviewed on the disk.
            var picks = added.Scanned.SelectMany(part => part.Nodes.Select(node => (part.Tree, part.Version, Node: node))).ToList();
            if (picks.Count > 0)
                await AddCore(picks, item => item.Tree.GetPath(item.Node), (item, path, progress, stop) =>
                {
                    if (item.Tree.Version != item.Version || !item.Tree.IsAlive(item.Node))
                        throw new IOException(Words.Get("This item changed since the scan. Select it again."));
                    return InspectSelection(item.Tree, item.Node, path, progress);
                });
            if (added.Items.Length > 0) await AddPaths(added.Items, added.Folders);
        }

        internal bool OnKey(Key key, ModifierKeys mods, bool typing) => Picked.OnKey(key, mods, typing);

        internal Task AddSelection(FileTree tree, IEnumerable<int> nodes) =>
            AddCore(nodes, n => (uint)n < (uint)tree.Count ? tree.GetPath(n) : null,
                (n, path, progress, _) => InspectSelection(tree, n, path, progress));

        static Target InspectSelection(FileTree tree, int n, string path, ScanProgress progress)
        {
            if (path != null && tree.IsDir(n))
            {
                var folder = PreviewFolder(tree, n, path);
                progress.Method = "Scan preview";
                progress.Phase = Words.Get("Folder totals from scan");
                Interlocked.Exchange(ref progress.Files, folder.FileCount);
                Interlocked.Exchange(ref progress.Dirs, folder.SubfolderCount);
                return folder;
            }
            if (!Safety.CanDelete(tree, n, path, out string reason)) throw new IOException(reason);
            var target = FileErasure.Review(path);
            if (!MatchesScan(target, tree, n))
                throw new IOException(Words.Get("This file changed since the scan. Refresh and select it again."));
            return target;
        }

        internal Task AddPaths(string[] paths, string[] selectedFolders = null)
        {
            // An indexed folder in a mixed selection gets the same preview and final review as a search pick.
            var previews = new Dictionary<string, (FileTree Tree, int Node)>(StringComparer.Ordinal);
            var folders = selectedFolders == null ? null : new HashSet<string>(selectedFolders, StringComparer.OrdinalIgnoreCase);
            if (folders != null)
                foreach (var path in folders)
                {
                    var tree = ToolFileSource.FindIndexed(path, null, out var roots);
                    if (tree != null && roots[0] != tree.Root && tree.GetPath(roots[0]) == path)
                        previews[path] = (tree, roots[0]);
                }
            return AddCore(paths.Distinct(StringComparer.Ordinal), path => path, (_, path, progress, stop) =>
            {
                CheckLocalPath(path);
                if (previews.TryGetValue(path, out var pick)) return InspectSelection(pick.Tree, pick.Node, path, progress);
                bool directory = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
                if (folders != null && folders.Contains(path) != directory)
                    throw new IOException("An item changed. Select it again. " + path);
                return directory ? ReviewFolder(path, progress: progress, stop: stop) : FileErasure.Review(path);
            });
        }

        async Task AddCore<T>(IEnumerable<T> candidates, Func<T, string> pathOf,
            Func<T, string, ScanProgress, CancellationToken, Target> inspect)
        {
            if (_adding || _stop != null) { _main.Toast(Words.Get("Finish the current file operation before adding more files.")); return; }
            int? count = (candidates as IReadOnlyCollection<T>)?.Count ?? (candidates as ICollection<T>)?.Count;
            const string title = "Reviewing files and folders";
            using var stop = _reviewStop = new CancellationTokenSource();
            var pause = new WorkPause();
            var progress = new ScanProgress { Pause = pause };
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            BusyCard busy = null;
            string current = null, lastDetail = null;
            int reviewed = 0;
            timer.Tick += (s, e) =>
            {
                if (stop.IsCancellationRequested || _main.IsClosed) return;
                busy ??= _main.ShowBusy("delete", title, stop.Cancel, "Stop review", holdsResults: false, pause: pause);
                int done = Volatile.Read(ref reviewed);
                string path = Volatile.Read(ref current);
                string detail = count is int total ? $"Reviewed {done:N0} of {total:N0} selected" : $"Reviewed {done:N0} selected";
                if (progress.Method.Length != 0)
                {
                    string phase = progress.Phase switch
                    {
                        "Starting" or "Scanning folders" => Words.Get("Reading folder contents"),
                        "Done" => Words.Get("Folder contents reviewed"),
                        "Folder totals from scan" => progress.Phase,
                        _ => Words.Get("Preparing folder review")
                    };
                    string files = CountLabel(Interlocked.Read(ref progress.Files), "file", "files");
                    string folders = CountLabel(Interlocked.Read(ref progress.Dirs), "folder", "folders");
                    detail = $"{phase} · {files} · {folders}\n{detail}";
                }
                if (path != null) detail += "\n" + path;
                if (detail != lastDetail || busy.BusyProgress.IsIndeterminate == pause.Paused)
                    busy.Update(null, -1, lastDetail = detail);
            };

            void EndProgress()
            {
                timer.Stop();
                busy?.Dispose();
                busy = null;
            }

            _adding = true;
            IsEnabled = false;
            timer.Start();
            try
            {
                var result = await Task.Run(() =>
                {
                    var accepted = new List<Target>();
                    var errors = new List<string>();
                    int skipped = 0;
                    foreach (var item in candidates)
                    {
                        pause.Wait(stop.Token);
                        stop.Token.ThrowIfCancellationRequested();
                        string path = pathOf(item);
                        progress.Method = "";
                        Volatile.Write(ref current, path);
                        try { accepted.Add(inspect(item, path, progress, stop.Token)); }
                        catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException ||
                            ex is ArgumentException || ex is ScanException)
                        {
                            skipped++;
                            if (errors.Count < 5) errors.Add((path == null ? "" : path + "\n") + ex.Message);
                        }
                        Volatile.Write(ref reviewed, accepted.Count + skipped);
                    }
                    pause.Wait(stop.Token);
                    return (accepted, errors, skipped);
                }, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                EndProgress();
                foreach (var file in result.accepted) _queue[file.Path] = file;
                if (result.skipped > result.errors.Count) result.errors.Add($"… and {result.skipped - result.errors.Count:N0} more.");
                if (result.skipped > 0)
                    Dialogs.Info(_main, $"Skipped {CountLabel(result.skipped, "item", "items")}", string.Join("\n\n", result.errors));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (!_main.IsClosed) _main.Toast(Words.Get("Review stopped. No items added."));
            }
            catch (Exception ex)
            {
                EndProgress();
                if (!_main.IsClosed) Dialogs.Info(_main, Words.Get("Could not add this selection"), ex.Message);
            }
            finally
            {
                EndProgress();
                _reviewStop = null;
                _adding = false;
                IsEnabled = true;
                if (!stop.IsCancellationRequested) Refilter();
            }
        }
    }
}
