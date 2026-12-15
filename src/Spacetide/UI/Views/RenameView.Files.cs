using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;

namespace Spacetide.UI.Views
{
    // The Rename page: how files come into its list, and how the list changes - added to, read again from the disk,
    // sorted, rows taken off.  Each change gives a new list (RenameList never changes once made), worked out off the
    // window's thread, one change at a time.
    public partial class RenameView
    {
        // ------------------------------------------------------------------ files in

        /// <summary>From Search, Largest files and Explore: these files, in this order, added to the existing preview.</summary>
        public void Take(IList<string> files)
        {
            if (StillRunning()) return;
            var protect = Protect();
            Change((list, ct) => Added(list, files, Array.Empty<string>(), false, protect.Files, ct, protectDirectory: protect.Folders));
            FocusRules();
        }

        internal void Take(FileTree tree, IList<int> nodes)
        {
            if (StillRunning()) return;
            var protect = Protect();
            Change((list, ct) => list.AddScanned(tree, nodes, protect.Files, protect.Folders, ct));
            FocusRules();
        }

        /// <summary>From a folder's menu: its files, added to the existing preview.</summary>
        public void TakeFolder(string folder)
        {
            if (StillRunning()) return;
            bool deep = _deep;
            var protect = Protect();
            Change((list, ct) => Added(list, Array.Empty<string>(), new[] { folder }, deep, protect.Files, ct, protectDirectory: protect.Folders));
            FocusRules();
        }

        /// <summary>Files sent over while a run is at work are not taken: the list in use is the run's.</summary>
        bool StillRunning()
        {
            if (_running) _main.Toast(Words.Get("A rename is in progress. Add these items when it finishes."));
            return _running;
        }

        /// <summary>Focus the selected rule's first visible field.</summary>
        void FocusRules() => Dispatcher.BeginInvoke(new Action(() =>
        {
            var box = FirstBox(RuleRows);
            if (box == null) return;
            box.Focus();
            box.SelectAll();
        }), DispatcherPriority.Input);

        static TextBox FirstBox(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is TextBox box && box.IsVisible) return box;
                var below = FirstBox(child);
                if (below != null) return below;
            }
            return null;
        }

        /// <summary>Add the paths themselves, as file or folder rows.</summary>
        internal void AddPaths(IList<string> paths)
        {
            if (_running || paths.Count == 0) return;
            var protect = Protect();
            Change((list, ct) => Added(list, paths, Array.Empty<string>(), false, protect.Files, ct,
                allowDirectories: true, protectDirectory: protect.Folders));
        }

        /// <summary>Add files or folder contents, reading each affected folder from disk.</summary>
        internal static RenameList Added(RenameList list, IList<string> files, IList<string> folders, bool deep,
            Func<string, string> protect, CancellationToken ct, bool allowDirectories = false, Func<string, string> protectDirectory = null)
        {
            if (files.Count > 0)
            {
                int before = list.Count;
                list = list.Plus(files, int.MaxValue, out _, allowDirectories);
                if (list.Count > before) list.ReadAdded(before, protect, protectDirectory, ct);
            }
            foreach (string folder in folders)
            {
                var reads = RenameList.ReadWhole(folder, deep, protect, ct);
                list = list.With(reads, true, protect, protectDirectory: protectDirectory);
            }
            return list;
        }

        internal string SearchLocation { get; private set; }

        void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            var choice = ScanSetDialog.AddItems(_main, SearchLocation, Enumerable.Range(0, _list.Count).Select(_list.PathOf),
                deleting: false, includeSubfolders: _deep);
            if (!choice.Show() || _running) return;
            if (choice.Search.Source.Length > 0) SearchLocation = choice.Search.Source;
            Take(choice.Search.Result);
        }

        // What the picker, or the question asked about dropped folders, gave to add.
        void Take(FindFilesDialog.AddResult added)
        {
            if (added.UsesContents) _deep = added.Deep;
            var protect = Protect();
            Change((list, ct) =>
            {
                try
                {
                    // Items of a scan are added from it. A folder no scan holds was read from the disk when its
                    // items were counted: they are added from that read, and the disk is not read for them again.
                    foreach (var part in added.Scanned)
                    {
                        if (part.Tree.Version != part.Version) throw new IOException(Words.Get("The scan changed. Select those items again."));
                        list = list.AddScanned(part.Tree, part.Nodes, protect.Files, protect.Folders, ct);
                    }
                    return Added(list, added.Items, added.Parts, added.Known, protect.Files, ct, protect.Folders);
                }
                finally { added.Release(); }
            });
            FocusRules();
        }

        /// <summary>Paths, and folders already read from the disk: the paths as rows of their own, then what each
        /// read folder gives - entries of its own, all its files. <paramref name="known"/> holds what was read, so
        /// nothing in it is read again.</summary>
        internal static RenameList Added(RenameList list, IList<string> items, IList<FolderPicks> folders, IList<FolderRead> known,
            Func<string, string> protect, CancellationToken ct, Func<string, string> protectDirectory)
        {
            int fresh = list.Count;
            if (items.Count > 0)
            {
                list = list.Plus(items, int.MaxValue, out _, allowDirectories: true);
                // A row whose folder is one of those read waits: it is checked with what that folder gives.
                if (list.Count > fresh)
                {
                    var later = new FolderRead[folders.Count];
                    for (int k = 0; k < later.Length; k++) later[k] = folders[k].Read;
                    list.ReadAdded(fresh, protect, protectDirectory, ct, known, later);
                }
            }
            return list.With(folders, fresh, known, protect, protectDirectory, ct);
        }

        /// <summary>Dropped or pasted on the page. Files go straight in. With a folder among them, renaming it
        /// could mean its own name or what is inside it, so that is asked first.</summary>
        internal async void TakeDropped(IList<string> paths)
        {
            if (_running || paths.Count == 0) return;
            using var reading = Loading.Begin(this, Words.Get("Checking items to rename"), delayBar: true);
            var found = await Task.Run(() => paths.Select(path =>
            {
                try
                {
                    string full = Core.Scanning.ScanEngine.NormalizePath(path);
                    return (Path: full, Folder: Directory.Exists(full));
                }
                catch { return (Path: path, Folder: false); }
            }).ToArray());
            reading.Dispose();
            if (_running) return;
            if (!found.Any(item => item.Folder))
            {
                AddPaths(paths);
                return;
            }
            var choice = ScanSetDialog.AddDropped(_main, found, Enumerable.Range(0, _list.Count).Select(_list.PathOf), _dropUse);
            if (!choice.Show() || _running) return;
            _dropUse = choice.Search.Rule;   // the same answer is offered for the next folders dropped
            Take(choice.Search.Result);
        }

        static FindFilesDialog.FolderUse _dropUse = FindFilesDialog.FolderUse.Self;

        void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            Change((list, ct) => RenameList.Empty);
        }

        void Page_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = !_running && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void Page_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) TakeDropped(paths);
            e.Handled = true;
        }

        // ------------------------------------------------------------------ the list changes

        /// <summary>
        /// A change of the list: worked out on another thread (it may read the disk) from the list as it then is, and
        /// put in place when done.  One at a time, in the order asked for, so none is lost to another.
        /// </summary>
        /// <param name="work">Gives the new list.</param>
        /// <param name="sameFiles">The same files in the same order (only what is known of them changed): the rows stay.</param>
        /// <param name="sorted">The order is the one a column header asked for: its arrow stays.</param>
        /// <param name="firstPage">Start on the first page after changing the order.</param>
        async void Change(Func<RenameList, CancellationToken, RenameList> work, bool sameFiles = false, bool sorted = false, bool firstPage = false)
        {
            using var loading = Loading.Begin(this, Words.Get("Listing names, sizes and Windows dates"), delayBar: true);
            var before = _lastChange;
            var done = new TaskCompletionSource<bool>();
            _lastChange = done.Task;
            _changing++;
            ShowFooter();
            await before;
            try
            {
                var from = _list;
                var next = await Task.Run(() => FilterIgnored(work(from, CancellationToken.None)));
                if (!_running && !ReferenceEquals(next, from))
                {
                    if (!sameFiles && !sorted) _sort.Set(null, false);
                    if (firstPage) _pageOffset = 0;
                    SetList(next, sameFiles);
                }
            }
            catch (Exception ex) { _main.Toast("That could not be read: " + ex.Message); }
            finally
            {
                _changing--;
                done.SetResult(true);
                ShowFooter();
            }
        }

        internal void ExclusionsChanged()
        {
            if (!_running && _list.Count > 0 && IgnoredPaths.Current.Active)
                Change((list, ct) => list, sorted: true);
        }

        static RenameList FilterIgnored(RenameList list)
        {
            var rules = IgnoredPaths.Current;
            if (!rules.Active || list.Count == 0) return list;
            var excluded = new List<int>();
            var folders = list.Folders.Select(f => (All: rules.Hides(f.Path), Some: rules.Below(f.Path))).ToArray();
            if (!folders.Any(folder => folder.All || folder.Some)) return list;
            for (int i = 0; i < list.Count; i++)
            {
                var folder = folders[list.Folder[i]];
                if (folder.All || folder.Some && rules.Block(list.PathOf(i), list.IsDirectory(i)) != null) excluded.Add(i);
            }
            return list.Without(excluded);
        }

        void SetList(RenameList list, bool sameFiles)
        {
            int oldCount = _list.Count;
            // A drive-sized list can leave gigabytes on the heap with no more allocations to trigger a
            // collection. A preview still in flight holds the old arrays until it has finished.
            if (oldCount >= 100000 && list.Count == 0) _tidyAfterPreview = true;
            _list = list;
            if (oldCount == 0 || list.Count == 0)
            {
                // Leave space for the tag explanation and preview rows when the list has files.
                Sections.SetListMinimum(list.Count > 0 ? 206 : 145);
                SizeRules();
            }
            _result = false;
            List.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyPreview.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (NameFilter.Text.Trim().Length > 0 || _filtering || _included != null) FilterFiles(firstPage: false);
            else
            {
                // other files, or another order: the rows are made anew (and the choice of rows goes)
                if (!sameFiles || _rows == null || oldCount != list.Count)
                {
                    _shown = null;
                    ShowPage();
                    _columns.ContentChanged();
                }
                Replan();
            }
        }

        int[] _included;
        bool _filtering;
        string _filterProblem;
        CancellationTokenSource _filterEdit;
        readonly TypingPace _filterPace = new TypingPace(140);

        async void FilterFiles(bool firstPage = true)
        {
            if (_running) return;
            _tagsCts?.Cancel();
            if (firstPage) _pageOffset = 0;
            _filterEdit?.Cancel();
            using var edit = _filterEdit = new CancellationTokenSource();
            var list = _list;
            var text = NameFilter.Text.Trim();
            var filter = NameFilter.ReadFilter(allWords: true, wildcards: true);
            _result = false;
            _shown = null;
            _filtering = true;
            ShowFooter();
            try
            {
                int[] matches = null;
                if (filter.Problem != null) matches = Array.Empty<int>();
                else if (text.Length > 0)
                {
                    await _filterPace.Pause(edit.Token);
                    using var filtering = Loading.Begin(this, Words.Get("Filtering renamed items"), delayBar: true);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    matches = await Task.Run(() =>
                    {
                        var ids = new List<int>();
                        for (int i = 0; i < list.Count && filter.Problem == null; i++)
                        {
                            if ((i & 255) == 0) edit.Token.ThrowIfCancellationRequested();
                            if (filter.Matches(list.Name[i])) ids.Add(i);
                        }
                        return filter.Problem == null ? ids.ToArray() : Array.Empty<int>();
                    }, edit.Token);
                    _filterPace.Took(clock.ElapsedMilliseconds, finished: !edit.IsCancellationRequested);
                }
                if (edit.IsCancellationRequested || list != _list) return;
                _included = matches;
                _filterProblem = filter.Problem;
                ShowPage();
                _filtering = false;
                Replan();
            }
            catch (OperationCanceledException) { }
            finally { if (_filterEdit == edit) _filterEdit = null; }
        }

        /// <summary>The folders read again: sizes, what else is in them, files that went - and a run undone elsewhere.</summary>
        void ReadAgain()
        {
            var protect = Protect();
            Change((list, ct) => list.Count == 0 ? list : list.With(list.ReadCurrent(protect.Files, ct),
                false, protect.Files, protectDirectory: protect.Folders), sameFiles: true);
        }

        /// <summary>The last order a header click made, and the list it was made from (set by the sort itself).</summary>
        (RenameList Result, RenameList From) _sorted;

        /// <summary>A click on a column header puts the list in that order (numbers follow the list).</summary>
        void SortBy(string key, bool descending)
        {
            if (_running || _list.Count < 2) return;
            var plan = _shown;
            var at = _list;
            Change((list, ct) =>
            {
                if (!ReferenceEquals(list, at))
                {
                    // A click made while the one before it was still being sorted (a quick second click reverses the
                    // order) finds that order on screen: the same files, nothing else changed - it sorts the list both
                    // clicks saw.  Anything else that changed in between means the click was on another list.
                    var last = _sorted;
                    if (!ReferenceEquals(list, last.Result) || !ReferenceEquals(last.From, at)) return list;
                    list = at;
                }
                var logical = Organizer.LogicalComparer.Instance;
                bool planned = plan != null && ReferenceEquals(plan.List, list);
                Comparison<int> by;
                switch (key)
                {
                    case "changed": by = (a, b) => list.Modified[a].CompareTo(list.Modified[b]); break;
                    case "folder": by = (a, b) => string.Compare(list.Folders[list.Folder[a]].Path, list.Folders[list.Folder[b]].Path, StringComparison.OrdinalIgnoreCase); break;
                    case "new" when planned: by = (a, b) => logical.Compare(plan.NewName[a] ?? list.Name[a], plan.NewName[b] ?? list.Name[b]); break;
                    case "state" when planned: by = (a, b) => Rank(plan.State[a]).CompareTo(Rank(plan.State[b])); break;   // what needs a look first
                    default: by = (a, b) => logical.Compare(list.Name[a], list.Name[b]); break;
                }
                var order = Enumerable.Range(0, list.Count).ToArray();
                // files that compare the same keep the order they were in; a long list is sorted on all cores
                Core.ParallelSort.Sort(order, (a, b) =>
                {
                    int c = by(a, b);
                    return c != 0 ? (descending ? -c : c) : a.CompareTo(b);
                });
                var result = list.InOrder(order);
                _sorted = (result, list);
                return result;
            }, sorted: true, firstPage: true);
        }

        static int Rank(FileState s) => s == FileState.Unchanged ? 3 : RenamePlan.WillRename(s) || s == FileState.Renamed ? (s == FileState.Numbered ? 1 : 2) : 0;

        /// <summary>Takes the rows picked off the list.  Nothing on the disk changes.</summary>
        void RemoveSelected()
        {
            // while a filter catches up the rows are still those of the list before, and their numbers mean other files now
            if (_running || _filtering || List.SelectedItems.Count == 0) return;
            var picked = List.SelectedItems.Cast<Row>().Select(r => r.Index).ToList();
            var at = _list;
            Change((list, ct) => ReferenceEquals(list, at) ? list.Without(picked) : list, sorted: true);
        }

        void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (_running || !ToolList.PickRowAt(List, e))
            {
                e.Handled = true;
                return;
            }
            var rows = List.SelectedItems.Cast<Row>().ToList();
            var m = new ContextMenu();
            void Item(string header, string icon, Action a, string gesture = null)
            {
                var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
                mi.Icon = new System.Windows.Shapes.Path { Data = Visuals.Icon(icon), Width = 14, Height = 14, Stretch = Stretch.Uniform, Fill = Theme.Live("Text2") };
                mi.Click += (s2, e2) => a();
                m.Items.Add(mi);
            }
            m.Items.Add(ToolList.RemoveItem(RemoveSelected));
            if (rows.Count == 1 && rows[0].Index < _list.Count)
            {
                string path = _list.PathOf(rows[0].Index);
                Item(Words.Get("Open folder"), "IcOpenExternal", () => ShellOps.ShowInExplorer(path));
            }
            PathCopy.Add(m, List, () => rows.Where(r => r.Index < _list.Count).Select(r => _list.PathOf(r.Index)),
                rows.Count == 1 ? "Copy current path" : $"Copy {rows.Count:N0} current paths");
            List.ContextMenu = m;
        }
    }
}
