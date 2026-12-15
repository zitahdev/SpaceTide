using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Cleanup;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Cleanup section listing build output and dependency folders (node_modules, bin/obj, target, virtual
    /// environments, ...) found in the current scan.  Nothing is selected by default; deletion is permanent, uses the
    /// parallel delete engine and shows progress with Cancel.
    /// </summary>
    public sealed class DevFoldersPanel : StackPanel, IDetachable
    {
        Action _unwatch;

        /// <summary>Stops listening to the scan (the page is being replaced).</summary>
        public void Detach() { _readingSource?.Cancel(); _unwatch?.Invoke(); }

        const int MaxRows = 150;
        static readonly long InactiveTicks = TimeSpan.FromDays(90).Ticks;

        readonly MainWindow _main;
        readonly CleanupView _owner;
        readonly TextBlock _summary;
        List<DevFolder> _found;
        int _sourceNode = -1;
        string _source;
        FileTree _sourceTree;
        CancellationTokenSource _readingSource;
        readonly Controls.LocationButton _sourceButton = new Controls.LocationButton();
        readonly ListBox _list = new ListBox { SelectionMode = SelectionMode.Extended };
        readonly Button _delete, _selectOld, _selectNone;
        bool _settingSelection;
        FileTree _tree;
        int _version = -1;
        bool _finding;

        public bool IsReady { get; private set; }

        public DevFoldersPanel(MainWindow main) : this(main, null) { }

        internal DevFoldersPanel(MainWindow main, CleanupView owner)
        {
            _main = main;
            _owner = owner;
            PathCopy.Attach<ListBoxItem>(_list, row => (row.Tag as DevFolder)?.Path);
            var h = V.Text(Words.Get("Project build folders"), "H2");
            h.Margin = V.Space(2, 24, 0, 10);
            Children.Add(h);
            var card = new Border { Style = V.StyleOf("Card"), Padding = new Thickness(0) };
            var inner = new StackPanel();
            var head = new Grid { Margin = V.Space(16, 14, 16, 10) };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            var hs = new StackPanel();
            var desc = new TextBlock
            {
                Text = "Look for build folders such as node_modules, bin, obj and target, plus virtual environments and framework caches. " +
                       "Rebuilding them can take time. Windows, AppData and program folders are excluded.",
                Style = V.StyleOf("Sub"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
            };
            hs.Children.Add(desc);
            _sourceButton.Click += async (s, e) =>
            {
                string folder = FolderPicker.Pick(Window.GetWindow(this), Words.Get("Choose a drive or folder for project build folders"));
                if (folder != null) await SetSource(folder);
            };
            _sourceButton.SetSummary(Words.Get("Choose a project folder…"), Words.Get("Look for project build folders here"));
            hs.Children.Add(_sourceButton);
            _summary = V.Text("", "Caption");
            _summary.Margin = V.Space(top: 6);
            hs.Children.Add(_summary);
            hs.Children.Add(Loading.BarFor(this));
            head.Children.Add(hs);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = V.Space(16, 8, 16, 12) };
            _selectOld = V.Button(Words.Get("Select untouched 3+ months"), (s, e) => SelectInactive());
            _selectNone = V.Button(Words.Get("Clear"), (s, e) => _list.UnselectAll());
            _selectNone.Margin = V.Space(left: 6);
            _delete = V.Button(Words.Get("Delete selected"), (s, e) => DeleteSelected(), "Danger", "IcTrash");
            _delete.Margin = V.Space(left: 10);
            _delete.IsEnabled = false;
            _delete.Visibility = Visibility.Hidden;
            buttons.Children.Add(_selectOld);
            buttons.Children.Add(_selectNone);
            buttons.Children.Add(_delete);
            inner.Children.Add(head);
            ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.ToolTip = "Ctrl+click to select folders or Shift+click for a range.";
            _list.SelectionChanged += (s, e) => { if (!_settingSelection) UpdateDeleteButton(); };
            inner.Children.Add(_list);
            inner.Children.Add(buttons);
            card.Child = inner;
            Children.Add(card);
            _unwatch = AppState.I.Watch(onTree: () => { if (IsVisible) Refresh(); }, onData: () => { if (IsVisible) Refresh(); }, onApps: () => { if (IsVisible) Refresh(force: true); });
        }

        internal async Task SetSource(string path)
        {
            _readingSource?.Cancel();
            using var read = _readingSource = new CancellationTokenSource();
            using var busy = Loading.Begin(this, Words.Get("Reading project folders"));
            IsEnabled = false;
            try
            {
                var tree = await ToolFileSource.Read(path, read.Token);
                if (read.IsCancellationRequested) return;
                _sourceNode = ToolFileSource.Root(tree, path);
                _source = path;
                _sourceTree = tree;
                _sourceButton.SetTarget(path);
                Refresh(force: true);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!read.IsCancellationRequested) _main.Toast(ex.Message); }
            finally { if (_readingSource == read) { _readingSource = null; IsEnabled = true; } }
        }

        public void Refresh(bool force = false)
        {
            if (_source == null && AppState.I.Tree is FileTree initial && initial.LiveSession == null)
            {
                _source = AppState.I.FolderTarget;
                _sourceNode = AppState.I.Folder;
                _sourceTree = initial;
                _sourceButton.SetTarget(_source);
            }
            _sourceTree = IgnoredPaths.Current.Apply(_sourceTree);
            var t = _sourceTree;
            if (!force && t == _tree && t != null && t.Version == _version) return;
            if (force && _finding) _version = -1;
            Find();
        }

        async void Find()
        {
            if (_finding) return;
            var t = _sourceTree;
            _tree = t;
            _found = null;
            _version = t?.Version ?? -1;
            _list.Items.Clear();
            _delete.IsEnabled = false;
            ListSelection.ShowActions(_delete, false);
            if (t == null)
            {
                _summary.Text = Words.Get("Choose a drive or folder to find project build folders.");
                SetButtons(false);
                IsReady = true;
                return;
            }
            using var loading = Loading.Begin(this, Words.Get("Finding build folders"));
            using var stop = new CancellationTokenSource();
            var pause = new WorkPause();
            void Report() => _main.ShowToolActivity(_owner, "clean", "Finding project build folders", () => { stop.Cancel(); Report(); },
                stop.IsCancellationRequested, operation: "build-folders", pause: pause);
            using var turn = _main.ScheduleWork("clean", Words.Get("Find project build folders"), stop.Token, "build-folders");
            _finding = true;
            IsReady = false;
            _summary.Text = turn.Waiting ? Words.Get("Build folder search queued") : Words.Get("Looking through the scan...");
            SetButtons(false);
            // the installed apps' folders as nodes of this tree: a project folder read on its own is a tree of its own
            var apps = t == AppState.I.Tree ? AppState.I.Apps : AppState.I.Apps.ForMeasurement(t);
            List<DevFolder> found;
            using var history = new ScanHistory.BackgroundRun(Words.Get("Find project build folders"), t.Target);
            try
            {
                if (!await turn.Ready) throw new OperationCanceledException();
                Report();
                _summary.Text = Words.Get("Looking through the scan...");
                found = await Task.Run(() => WorkPause.Run(pause, () =>
                    DevFolders.Find(t, t.Root, DevFolders.DefaultExclusions(), apps.IsInstallFolder, 1L << 20, stop.Token)));
                await history.FinishAsync("Completed", $"{found.Count:N0} build folders found.");
            }
            catch (OperationCanceledException)
            {
                found = null;
                _summary.Text = Words.Get("Build folder search stopped.");
                await history.FinishAsync("Stopped", _summary.Text);
            }
            catch (Exception ex)
            {
                await history.FinishAsync("Failed", ex.Message);
                found = null;
                _summary.Text = "Could not search the scan: " + ex.Message;
            }
            finally { _main.ShowToolActivity(_owner, "clean", null, operation: "build-folders"); }
            _finding = false;
            if (_sourceTree != t || t.Version != _version)
            {
                Find(); // the scan changed while we were looking
                return;
            }
            found?.RemoveAll(f => IgnoredPaths.Current.Block(f.Path, true) != null);
            _found = found;
            if (found != null) Show(t);
            IsReady = true;
        }

        void SetButtons(bool on)
        {
            _selectOld.IsEnabled = on;
            _selectNone.IsEnabled = on;
        }

        void Show(FileTree t)
        {
            // Keep the exclusions and installed-app checks from the whole scan when browsing inside a protected tree.
            var found = _sourceNode == t.Root ? _found : _found.Where(f => t.IsAlive(_sourceNode) && t.IsAncestorOrSelf(_sourceNode, f.Node)).ToList();
            string where = Controls.LocationButton.Label(_source);
            _list.Items.Clear();
            _delete.IsEnabled = false;
            ListSelection.ShowActions(_delete, false);
            SetButtons(found.Count > 0);
            if (found.Count == 0)
            {
                _summary.Text = $"No build folders found in {where}.";
                return;
            }
            long total = found.Sum(f => f.Reclaimable);
            _summary.Text = $"{Format.Bytes(total)} reclaimable in {found.Count:N0} folders in {where}" +
                            (found.Count > MaxRows ? $". Showing the largest {MaxRows}." : "");
            long now = DateTime.Now.ToFileTime();
            for (int i = 0; i < found.Count && i < MaxRows; i++)
                _list.Items.Add(Row(found[i], now, i > 0));
            UpdateDeleteButton();
        }

        ListBoxItem Row(DevFolder f, long now, bool separator)
        {
            var g = new Grid { Margin = V.Space(16, 8, 16, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var mid = new StackPanel { Margin = V.Space(right: 12) };
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(V.Chip(f.Kind, V.Res("AccentSoft"), V.Res("AccentHover")));
            string project = Path.GetFileName(Path.GetDirectoryName(f.Path) ?? "") ?? "";
            var name = V.Text(project.Length > 0 ? project : f.Path, weight: FontWeights.SemiBold);
            name.Margin = V.Space(left: 8);
            name.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(name);
            mid.Children.Add(top);
            var path = V.Text(f.Path, "Caption");
            path.Margin = V.Space(top: 3);
            path.ToolTip = f.Path + (f.RebuildHint.Length > 0 ? "\n\nRebuild with: " + f.RebuildHint : "");
            mid.Children.Add(path);
            g.Children.Add(mid);
            bool inactive = f.LastChange > 0 && now - f.LastChange > InactiveTicks;
            var age = V.Text(f.LastChange > 0 ? Format.Age(f.LastChange) : "", "Caption");
            age.VerticalAlignment = VerticalAlignment.Center;
            age.ToolTip = Words.Get("Last change anywhere in the project");
            if (!inactive) age.Foreground = V.Res("Text2");
            Grid.SetColumn(age, 1);
            g.Children.Add(age);
            var size = V.Text(Format.Bytes(f.Reclaimable), size: 14, weight: FontWeights.SemiBold);
            size.HorizontalAlignment = HorizontalAlignment.Right;
            size.VerticalAlignment = VerticalAlignment.Center;
            size.Margin = V.Space(right: 14);
            size.ToolTip = $"{f.Files:N0} files" + (f.Total > f.Reclaimable ? $". {Format.Bytes(f.Total - f.Reclaimable)} is hard-linked elsewhere and would not be freed" : "");
            Grid.SetColumn(size, 2);
            g.Children.Add(size);
            var show = V.Button(Words.Get("Show"), (s, e) => Show(f));
            show.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(show, 3);
            g.Children.Add(show);
            return new ListBoxItem
            {
                Tag = f,
                Content = new Border { BorderBrush = V.Res("Line"), BorderThickness = V.Space(top: separator ? 1 : 0), Child = g }
            };
        }

        /// <summary>
        /// The folder in Explore.  The list may be of a folder read for this page alone, and a number of that scan is
        /// another item in the scan on show: there the folder is found by its path, and that scan is shown only when
        /// the one on show does not hold the folder.
        /// </summary>
        void Show(DevFolder f)
        {
            var t = _tree;
            if (t == null || !t.IsAlive(f.Node)) return;
            int node = f.Node;
            if (t != AppState.I.Tree)
            {
                int shown = AppState.I.Tree?.FindByPath(f.Path) ?? -1;
                if (shown >= 0) node = shown;
                else AppState.I.SetTree(t);
            }
            Actions.ShowInExplore(node);
        }

        void SelectInactive()
        {
            long now = DateTime.Now.ToFileTime();
            _settingSelection = true;
            try
            {
                foreach (ListBoxItem row in _list.Items)
                    if (row.Tag is DevFolder f) row.IsSelected = f.LastChange > 0 && now - f.LastChange > InactiveTicks;
            }
            finally { _settingSelection = false; }
            UpdateDeleteButton();
        }

        IEnumerable<DevFolder> SelectedFolders() => _list.SelectedItems.Cast<ListBoxItem>().Select(row => (DevFolder)row.Tag);

        void UpdateDeleteButton()
        {
            var sel = SelectedFolders().ToList();
            _delete.IsEnabled = sel.Count > 0 && !_finding;
            ListSelection.ShowActions(_delete, _delete.IsEnabled);
            var label = FindLabel(_delete);
            if (label != null) label.Text = sel.Count == 0 ? Words.Get("Delete selected") : $"Delete {sel.Count:N0} ({Format.Bytes(sel.Sum(f => f.Reclaimable))})";
        }

        static TextBlock FindLabel(Button b) => (b.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault() ?? null;

        async void DeleteSelected()
        {
            var t = _tree;
            if (t == null || _sourceTree != t) return;
            var owner = Window.GetWindow(this);
            var chosen = new List<DevFolder>();
            var protectedOnes = new List<string>();
            foreach (var folder in SelectedFolders())
            {
                if (!t.IsAlive(folder.Node)) continue;
                if (Safety.CanDelete(t, folder.Node, out string reason)) chosen.Add(folder);
                else protectedOnes.Add(folder.Path + " - " + reason);
            }
            if (chosen.Count == 0)
            {
                if (protectedOnes.Count > 0) Dialogs.Info(owner, Words.Get("Protected"), string.Join("\n", protectedOnes));
                return;
            }
            using var turn = _main.ScheduleWork("clean", Words.Get("Delete selected build folders"), operation: "delete-build-folders", resource: MainWindow.WorkResource.FileChanges);
            int version = t.Version;
            if (!await turn.Ready) return;
            if (_sourceTree != t || t.Version != version) { _main.Toast(Words.Get("The scan changed. Select the build folders again.")); return; }
            ScannedDelete.Stamp[] reviewed;
            try
            {
                reviewed = await Task.Run(() => chosen.Select(c => ScannedDelete.Review(t, c.Node, c.Path)).ToArray());
            }
            catch (Exception ex) { Dialogs.Info(owner, Words.Get("Review the build folders again"), ex.Message); return; }
            long bytes = chosen.Sum(c => c.Reclaimable);
            long files = chosen.Sum(c => (long)c.Files);
            string skip = protectedOnes.Count > 0 ? $"\n\n{protectedOnes.Count:N0} protected folders will be skipped." : "";
            if (!Dialogs.Confirm(owner, $"Delete {chosen.Count:N0} build folders?",
                    $"{Format.Bytes(bytes)} in {files:N0} scanned files will be deleted permanently, with everything else in these folders. Your build tools recreate them the next time you build or restore, but not files you saved there yourself.{skip}",
                    Words.Get("Delete permanently"), danger: true, review: true, paths: chosen.Select(c => c.Path).ToArray()))
                return;
            if (_sourceTree != t || t.Version != version) { _main.Toast(Words.Get("The scan changed. Select the build folders again.")); return; }

            using var history = Actions.History("Build folders");
            var progress = new FastDelete.Progress { Removed = (path, size) => history.Record(FileHistory.Deleted, path, size) };
            var cts = new CancellationTokenSource();
            var pause = new WorkPause();
            var sw = Stopwatch.StartNew();
            long totalFiles = Math.Max(1, files);
            using var busy = _main.ShowBusy("clean", Words.Get("Deleting build folders..."), () => cts.Cancel(), pause: pause);
            string current = "";
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (s, e) =>
            {
                long done = Interlocked.Read(ref progress.Files);
                double rate = done / Math.Max(0.2, pause.Without(sw.Elapsed).TotalSeconds);
                busy.Update(null, Math.Min(1, done / (double)totalFiles),
                    $"{done:N0} of {totalFiles:N0} files ({Format.Bytes(Interlocked.Read(ref progress.Bytes))}) at {rate:N0} files/s, {current}");
            };
            timer.Start();
            var results = new List<(DevFolder Folder, FastDelete.Result Result)>();
            await Task.Run(() => WorkPause.Run(pause, () =>
            {
                for (int i = 0; i < chosen.Count; i++)
                {
                    var c = chosen[i];
                    WorkPause.Point(cts.Token);
                    if (cts.IsCancellationRequested) break;
                    current = c.Path;
                    var r = ScannedDelete.Remove(t, c.Node, c.Path, reviewed[i], progress, cts.Token, FastDelete.DefaultThreads(c.Path));
                    lock (results) results.Add((c, r));
                }
            }));
            timer.Stop();
            sw.Stop();
            busy.Dispose();

            int removed = 0, failed = 0;
            long freed = 0;
            var errors = new List<string>();
            foreach (var (folder, result) in results)
            {
                if (result.RootRemoved)
                {
                    if (t.IsAlive(folder.Node)) t.Remove(folder.Node);
                    removed++;
                    freed += folder.Reclaimable;
                }
                else
                {
                    failed++;
                    errors.AddRange(result.ErrorSamples.Take(3));
                }
            }
            if (t == AppState.I.Tree) AppState.I.NotifyDataChanged();
            else if (removed > 0 && AppState.I.Tree is FileTree active && results.Any(r => active.FindByPath(r.Folder.Path) >= 0))
                _main.RefreshAfterFileChanges();
            bool cancelled = cts.IsCancellationRequested;
            if (failed > 0 || cancelled)
            {
                string msg = (cancelled ? "Stopped. " : "") + $"{removed:N0} folders were removed, {failed:N0} could not be removed completely" +
                             (errors.Count > 0 ? ":\n\n" + string.Join("\n", errors.Take(8)) : ".") + "\n\nRescan to refresh the sizes.";
                Dialogs.Info(owner, cancelled ? Words.Get("Stopped") : Words.Get("Not everything was removed"), msg);
            }
            else _main.Toast($"Deleted {removed:N0} build folders - {Format.Bytes(freed)} freed in {Format.Duration(pause.Without(sw.Elapsed))}");
            Refresh(force: true);
        }
    }
}
