using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI
{
    /// <summary>Shared user actions on scanned items (open, reveal, recycle, delete).</summary>
    public static class Actions
    {
        static AppState S => AppState.I;

        internal static FileHistory History(string source) => new FileHistory(source, error =>
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Dialogs.Info(Application.Current.MainWindow,
                Words.Get("File changes missing from log"), "SpaceTide could not record some file changes.\n\n" + error))));

        public static void ShowInExplore(int node)
        {
            var t = S.Tree;
            if (t == null || node < 0) return;
            S.Select(node);
            S.Navigate(t.IsDir(node) ? node : t.Parent[node]);
            (Application.Current.MainWindow as MainWindow)?.ShowView("explore");
        }

        public static void CopyPath(string path, Window owner = null) => CopyText(path, owner, "Could not copy path");

        internal static void CopyText(string text, Window owner, string failure = "Could not copy text")
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (ExternalException)
            {
                Dialogs.Info(owner ?? Application.Current?.MainWindow,
                    failure, Words.Get("The Windows clipboard is unavailable. Try copying again."));
            }
        }

        /// <summary>
        /// What of the items picked may be removed, in the order they were picked.  Not what is protected
        /// (<paramref name="blocked"/> of them; the first reason is kept, to be shown when nothing is left), and not
        /// what lies inside a folder that goes too: it goes with the folder, and counted again it would be taken off
        /// the totals a second time.
        /// </summary>
        internal static List<int> Removable(FileTree t, IList<int> nodes, out string firstReason, out int blocked)
        {
            firstReason = null;
            var ok = new HashSet<int>();
            blocked = 0;
            var seen = new HashSet<int>();
            foreach (int n in nodes)
            {
                if (!seen.Add(n)) continue;
                if (Safety.CanDelete(t, n, out string reason)) ok.Add(n);
                else { blocked++; firstReason ??= reason; }
            }
            var allowed = new List<int>();
            foreach (int n in nodes)
            {
                if (!ok.Contains(n) || !seen.Remove(n)) continue;
                bool inside = false;
                for (int a = t.Parent[n]; a >= 0 && !inside; a = a == t.Root ? -1 : t.Parent[a]) inside = ok.Contains(a);
                if (!inside) allowed.Add(n);
            }
            return allowed;
        }

        /// <summary>The two ways to remove something, as menu entries: the same words, and the same keys beside
        /// them, wherever files are listed.</summary>
        public static void AddDeleteItems(ContextMenu m, int count, Action recycle, Action delete, bool enabled = true, Action review = null)
        {
            void Item(string header, string icon, string keys, Action a)
            {
                var mi = new MenuItem { Header = header, InputGestureText = keys, IsEnabled = enabled };
                mi.Icon = new System.Windows.Shapes.Path { Data = Visuals.Icon(icon), Width = 14, Height = 14, Stretch = Stretch.Uniform, Fill = Theme.Live("Text2") };
                mi.Click += (s, e) => a();
                m.Items.Add(mi);
            }
            Item(count == 1 ? Words.Get("Move to Recycle Bin") : $"Move {count:N0} to Recycle Bin", "IcTrash", "Del", recycle);
            if (review != null) Item(Words.Get("Review deletion options…"), "IcTrash", "", review);
            Item(count == 1 ? Words.Get("Delete permanently...") : $"Delete {count:N0} permanently...", "IcClose", "Shift+Del", delete);
        }

        /// <summary>A "Delete..." button was clicked: the two ways, in a menu at the button.  Each still asks before
        /// anything goes.</summary>
        public static void DeleteMenu(FrameworkElement at, int count, Action recycle, Action delete, Action review = null)
        {
            var m = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            AddDeleteItems(m, count, recycle, delete, review: review);
            ButtonMenu.Open(m);
        }

        /// <summary>Moves scanned items to the Recycle Bin after a safety filter and a question (none with
        /// <paramref name="ask"/> false: the page asked one of its own).</summary>
        public static void Recycle(Window owner, FileTree tree, IList<int> nodes, Action after = null, bool ask = true) => Remove(owner, tree, nodes, after, false, ask);

        /// <summary>Deletes scanned items for good - not into the Recycle Bin - after the same safety filter and a
        /// question that says so, with its progress on screen and a way to stop.</summary>
        public static void DeletePermanently(Window owner, FileTree tree, IList<int> nodes, Action after = null, bool ask = true) => Remove(owner, tree, nodes, after, true, ask);

        /// <summary>A paragraph more for a question about deleting for good, when a drive these are on is an SSD that
        /// erases what is deleted: "cannot be undone" then also means that no recovery program will help.  Empty on
        /// any other drive.</summary>
        public static string ErasedNote(IEnumerable<string> paths)
        {
            string note = paths.Select(p => Path.GetPathRoot(p) ?? "").Distinct(StringComparer.OrdinalIgnoreCase)
                               .Select(Core.Recover.TrimStatus.DeleteNote).FirstOrDefault(n => n != null);
            return note == null ? "" : "\n\n" + note;
        }

        static async void Remove(Window owner, FileTree t, IList<int> nodes, Action after, bool permanent, bool ask)
        {
            t = t?.Source;   // Explore's filtered view: the files are the scan's
            var main = owner as MainWindow ?? Application.Current.MainWindow as MainWindow;
            if (t == null || t != S.Tree) { main?.Toast(Words.Get("The scan changed. Select the items again.")); return; }
            if (nodes.Count == 0) return;
            int version = t.Version;
            string page = main?.CurrentPage;
            using var turn = main?.ScheduleWork(page, permanent ? Words.Get("Delete selected items") : Words.Get("Recycle selected items"), operation: "remove", resource: MainWindow.WorkResource.FileChanges);
            if (turn != null)
            {
                bool queued = turn.Waiting;
                if (queued) nodes = nodes.ToArray();
                if (!await turn.Ready) return;
                if (t != S.Tree || t.Version != version) { main.Toast(Words.Get("The scan changed. Select the items again.")); return; }
                ask |= queued;
            }
            var allowed = Removable(t, nodes, out string firstReason, out int blocked);
            if (allowed.Count == 0)
            {
                Dialogs.Info(owner, Words.Get("Protected item"), firstReason ?? "Nothing can be removed.");
                return;
            }
            var paths = allowed.Select(n => t.GetPath(n)).ToArray();
            var reviewed = new ScannedDelete.Stamp[paths.Length];
            var workers = new ParallelOptions { MaxDegreeOfParallelism = FastDelete.DefaultThreads(paths[0]) };
            using (main?.ShowBusy(page, Words.Get("Checking selected items...")))
            {
                try
                {
                    await Task.Run(() => Parallel.For(0, paths.Length, workers, i =>
                    {
                        try { reviewed[i] = ScannedDelete.Review(t, allowed[i], paths[i]); }
                        catch (Exception ex) { throw new IOException(paths[i] + "\n" + ex.Message, ex); }
                    }));
                }
                catch (AggregateException ex)
                {
                    Dialogs.Info(owner, Words.Get("Review the selection again"), ex.Flatten().InnerExceptions[0].Message, review: true);
                    return;
                }
            }
            if (S.Tree != t || t.Version != version) { main?.Toast(Words.Get("The scan changed. Select the items again.")); return; }
            long bytes = allowed.Sum(n => t.Alloc[n]);
            long files = Math.Max(1, allowed.Sum(n => t.IsDir(n) ? (long)t.Files[n] : 1));
            bool one = allowed.Count == 1;
            if (ask)
            {
                string skipped = blocked > 0 ? $"\n\nProtected items skipped: {blocked:N0}." : "";
                string what = !one ? allowed.Count.ToString("N0") + " items" : "\"" + paths[0] + "\"";
                string size = Format.Bytes(bytes) + (permanent && !(one && !t.IsDir(allowed[0])) ? $", {files:N0} files" : "");
                string button = permanent ? Words.Get("Delete permanently") : Words.Get("Move to Recycle Bin");
                if (!Dialogs.Confirm(owner, button + "?", $"{what} ({size}) will be " +
                        (permanent ? "deleted permanently. This cannot be undone." + skipped + ErasedNote(paths)
                                   : "moved to the Recycle Bin." + skipped + "\n\nThe space is freed when you empty the Recycle Bin."),
                        button, danger: true, review: true, paths: one ? null : paths))
                    return;
            }
            if (S.Tree != t || t.Version != version) { main?.Toast(Words.Get("The scan changed. Select the items again.")); return; }
            using var history = History("Files");
            string problem = null, done = null;   // what went wrong, and what to say when it all went
            var gone = new bool[paths.Length];
            int deletedByShell = 0;
            using var cts = new System.Threading.CancellationTokenSource();
            using var busy = main?.ShowBusy(page, permanent
                ? one ? "Deleting " + t.GetName(allowed[0]) + "..." : $"Deleting {allowed.Count:N0} items..."
                : Words.Get("Moving to the Recycle Bin..."), cts.Cancel);
            if (permanent)
            {
                var progress = new FastDelete.Progress { Removed = (path, size) => history.Record(FileHistory.Deleted, path, size) };
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                timer.Tick += (s, e) =>
                {
                    long now = System.Threading.Interlocked.Read(ref progress.Files);
                    double rate = now / Math.Max(0.2, sw.Elapsed.TotalSeconds);
                    string eta = rate > 0 && now < files ? ", about " + Format.Duration(TimeSpan.FromSeconds((files - now) / rate)) + " left" : "";
                    busy?.Update(null, Math.Min(1, now / (double)files), $"{now:N0} of {files:N0} files ({Format.Bytes(System.Threading.Interlocked.Read(ref progress.Bytes))}) at {rate:N0} files/s{eta}");
                };
                timer.Start();
                var result = new FastDelete.Result();
                try
                {
                    await Task.Run(() => Parallel.For(0, paths.Length, workers, (i, loop) =>
                    {
                        if (cts.IsCancellationRequested) { loop.Stop(); return; }
                        var item = ScannedDelete.Remove(t, allowed[i], paths[i], reviewed[i], progress, cts.Token,
                            paths.Length == 1 ? workers.MaxDegreeOfParallelism : 1);
                        gone[i] = item.RootRemoved;
                        foreach (string error in item.ErrorSamples) result.Error(error);
                    }));
                }
                finally { timer.Stop(); }
                problem = cts.IsCancellationRequested ? "Stopped. " + progress.Files.ToString("N0") + " files were already deleted."
                        : result.ErrorSamples.Count > 0 ? string.Join("\n", result.ErrorSamples) : Words.Get("Some items could not be removed (they may be in use).");
                done = $"Deleted {progress.Files:N0} {(progress.Files == 1 ? "file" : "files")} ({Format.Bytes(progress.Bytes)}) in {Format.Duration(sw.Elapsed)}";
            }
            else
            {
                IntPtr hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
                problem = await Task.Run(() =>
                {
                    var index = new Dictionary<string, int>(paths.Length, StringComparer.Ordinal);
                    for (int i = 0; i < paths.Length; i++) index[paths[i]] = i;
                    var failures = new FastDelete.Result();
                    string error = ShellRecycle.Run(paths, hwnd, (path, recycled) =>
                    {
                        int i = index[path];
                        gone[i] = true;
                        if (!recycled) deletedByShell++;
                        history.Record(recycled ? FileHistory.Recycled : FileHistory.Deleted, path, t.Alloc[allowed[i]]);
                    }, path =>
                    {
                        int i = index[path];
                        if (!reviewed[i].Matches(ScannedDelete.Review(t, allowed[i], path)))
                            throw new IOException(Words.Get("The item changed. Refresh and select it again."));
                        ScannedDelete.CheckRecycleContents(t, allowed[i], path);
                        return true;
                    }, failed: (path, reason) => failures.Error(path + "\n" + reason), stop: cts.Token);
                    if (cts.IsCancellationRequested) failures.Error("Stopped. Remaining items were left in place.");
                    if (error != null) failures.Error(error);
                    return failures.Errors == 0 ? null : string.Join("\n\n", failures.ErrorSamples);
                });
                problem = problem ?? "They may be in use.";
            }
            busy?.Dispose();
            var went = new List<int>(allowed.Count);
            long freed = 0;
            for (int i = 0; i < allowed.Count; i++)
            {
                if (!gone[i]) continue;
                freed += t.Alloc[allowed[i]];
                went.Add(allowed[i]);
            }
            t.RemoveMany(went);
            int removed = went.Count;
            S.NotifyDataChanged();
            after?.Invoke();
            // recycled: say what went, also when not all of it did; deleted for good: only when all of it did
            if (deletedByShell > 0) done = $"Recycled {removed - deletedByShell:N0} items and permanently deleted {deletedByShell:N0}";
            else if (!permanent) done = removed > 0 ? $"Moved {removed:N0} {(removed == 1 ? "item" : "items")} ({Format.Bytes(freed)}) to the Recycle Bin" : null;
            else if (removed < allowed.Count) done = null;
            if (done != null) main?.Toast(done);
            if (removed < allowed.Count) Dialogs.Error(owner, permanent ? Words.Get("Not everything was removed") : Words.Get("Some items were not moved"), problem + "\n\nRescan to refresh the sizes.");
        }
    }
}
