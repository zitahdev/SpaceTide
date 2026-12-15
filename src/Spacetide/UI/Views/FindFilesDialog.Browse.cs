using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    // Where the list is: the open folder, what it shows, and how to move. With no search and no filter the list
    // holds what is directly in the open folder, folders first. A search or filter lists every match below it,
    // largest first. Without a scan the folder is read from the disk, one level at a time.
    internal sealed partial class FindFilesDialog
    {
        sealed class DiskItem
        {
            internal string Name, Path;
            internal long Bytes;   // a file's size, a drive's free space, -1 for a folder
            internal bool Folder, Drive;
        }

        readonly TextBlock _here = V.Text("");
        readonly CheckBox _addHere = new CheckBox { Content = Words.Get("Add this folder"), VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 12) };
        Button _up, _addAll;
        int _batchesMade;
        string _at;                       // the open folder, or null at the list of locations
        Row _hereRow;
        NameSearch.FolderScope _sized;    // the open folder's entries within the size filter, kept while a name is typed
        List<int> _hits;
        DiskItem[] _diskHits;
        int _offset, _total, _version;
        bool _searching;

        static string Top(string source)
        {
            if (string.IsNullOrEmpty(source) || ScanSet.IsSet(source)) return null;
            try { return ScanEngine.NormalizePath(source); }
            catch { return source; }
        }

        static string ParentOf(string path) => System.IO.Path.GetDirectoryName(path.Length > 3 ? path.TrimEnd('\\') : path);

        static bool SamePath(string a, string b) =>
            string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        int NodeAt(string path)
        {
            if (_tree == null || path == null) return -1;
            int node = _tree.FindByPath(path);
            return node >= 0 && _tree.IsAlive(node) && _tree.IsDir(node) ? node : -1;
        }

        FrameworkElement BuildHere()
        {
            var arrow = V.Icon("IcArrowUp", 14, null);
            _up = new Button { Content = arrow, MinWidth = 36, ToolTip = Words.Get("Up one folder (Alt+Up)") };
            arrow.SetBinding(Shape.FillProperty, new Binding(nameof(Control.Foreground)) { Source = _up });
            AutomationProperties.SetName(_up, Words.Get("Up one folder"));
            _up.Click += (s, e) => GoUp();
            DockPanel.SetDock(_addHere, Dock.Right);
            _addHere.Click += (s, e) => { if (_hereRow != null) Mark(new[] { _hereRow }, !_hereRow.Marked); };
            // One row says where the list is: the location, then the way down from it to the open folder.
            var lookIn = V.Text(Words.Get("Look in"), "Caption");
            lookIn.VerticalAlignment = VerticalAlignment.Center;
            lookIn.Margin = V.Space(left: 10);
            _source.Margin = V.Space(left: 8);
            _source.Click += async (s, e) =>
            {
                string target = await ScanSetDialog.AskAsync(_window, Source, LocationUse.FindFiles);
                if (target != null && !_closed && (_tree == null || !string.Equals(target, Source, StringComparison.OrdinalIgnoreCase)))
                    Load(target);
            };
            _here.VerticalAlignment = VerticalAlignment.Center;
            _here.Margin = V.Space(left: 10);
            return new DockPanel { Margin = V.Space(bottom: 8), Children = { _up, _addHere, lookIn, _source, _here } };
        }

        void ShowHere()
        {
            string at = _at;
            _up.IsEnabled = at != null;
            if (at == null)
            {
                _here.Text = "";
                _hereRow = null;
            }
            else
            {
                int node = NodeAt(at);
                _hereRow = node >= 0 ? NewRow(new Pick(_tree, node, _tree.Version)) :
                    NewRow(new DiskItem { Name = ScanSet.ShortName(at), Path = at, Bytes = -1, Folder = true, Drive = ScanSet.IsDriveRoot(at) });
                // The button names the location. Below it, only the folders opened from there are spelled out.
                string top = Top(Source), prefix = top == null ? null : top.TrimEnd('\\') + "\\";
                string below = top == null ? at : SamePath(at, top) ? "" :
                    at.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? at.Substring(prefix.Length) : at;
                _here.Text = below.Length == 0 ? "" : "›  " + below.TrimEnd('\\').Replace("\\", "  ›  ");
            }
            _here.ToolTip = at;
            _here.Visibility = _here.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateRows();
        }

        void Open(Row row)
        {
            if (!row.IsFolder) return;
            // A drive opened from This PC becomes the location, so an existing scan of it is used.
            if (_at == null && Source.Length == 0) Load(row.Path);
            else GoTo(row.Path);
        }

        void GoTo(string path)
        {
            _at = path;
            _sized = null;
            ShowHere();
            _clearingFilters = true;
            try { _name.Clear(); }
            finally { _clearingFilters = false; }
            Filter(debounce: false);
            _files.Focus();
        }

        void GoUp()
        {
            if (_at == null) return;
            string top = Top(Source), parent = ParentOf(_at);
            // Above the location itself: look in its parent, or in This PC above a drive.
            if (top != null && SamePath(_at, top)) Load(parent ?? "");
            else if (top == null && (parent == null || ScanSet.Parts(Source).Any(part => SamePath(part, _at)))) GoTo(null);
            else GoTo(parent);
        }

        void ListKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Back)
            {
                e.Handled = true;
                GoUp();
            }
            else if (e.Key == Key.Enter && _files.SelectedItems.Count == 1 && _files.SelectedItem is Row { IsFolder: true } row)
            {
                e.Handled = true;
                Open(row);
            }
            else if (e.Key == Key.Space && _files.SelectedItem is Row current)
            {
                e.Handled = true;
                MarkFrom(current, !current.Marked);
            }
        }

        void ListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !(ListSelection.ItemAt(_files, e)?.Content is Row row)) return;
            // Two quick clicks on a check box or on the open button are two clicks, not a double-click on the row.
            for (var hit = e.OriginalSource as DependencyObject; hit != null && !(hit is ListViewItem);
                 hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit))
                if (hit is ButtonBase) return;
            e.Handled = true;
            if (row.IsFolder) Open(row);
            else Mark(new[] { row }, !row.Marked);
        }

        void OpenRow_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button { DataContext: Row row })) return;
            e.Handled = true;
            Open(row);
        }

        void Reset()
        {
            _hits = null;
            _diskHits = null;
            _offset = 0;
            _total = 0;
            _empty.Text = "";
            if (_addAll != null) _addAll.Visibility = Visibility.Collapsed;
            SetRows(null);
            _pages.Update(0, _pageSize, 0);
            _pages.IsEnabled = true;
        }

        async void Filter(int offset = 0, bool debounce = true)
        {
            if (_clearingFilters) return;
            string name = _name.Text.Trim();
            if (offset == 0)
            {
                string size = _size.FilterLabel;
                string kindLabel = _kind == NameSearch.Kind.Files ? "Files only" : _kind == NameSearch.Kind.Folders ? "Folders only" : null;
                // The box above shows what is searched for. The chips name the filters that may be out of sight.
                _activeFilters.Show(ClearFilters,
                    (kindLabel, () => _allKinds.IsChecked = true, null),
                    (size, _size.ClearFilter, null));
            }
            _typing?.Cancel();
            if (_hits != null && _tree != null && _tree.Version != _version) { Load(Source); return; }
            var first = offset == 0 ? null : _hits;
            if (first == null) Reset();
            else _pages.IsEnabled = false;
            var tree = _tree;
            if (_closed) return;
            var kind = _kind;
            bool anyName = name.Length == 0;
            var query = anyName ? new NameSearch.Query(kind == NameSearch.Kind.Files ? "file:" : "*") : _name.ReadQuery();
            if (query.Problem != null) { _status.Text = query.Problem; return; }
            if (!_size.TryRange(out long min, out long max))
            { _status.Text = SizePicker.InvalidSize; return; }
            bool searching = !anyName || kind != NameSearch.Kind.All || min != 0 || max != long.MaxValue;
            string at = _at, source = Source;
            int[] roots = _roots;
            int folder = NodeAt(at);
            if (tree != null && at != null && folder < 0)
            {
                _empty.Text = Words.Get("This folder is not in the scan. Choose Refresh scan, or go up one folder.");
                return;
            }
            int version = tree?.Version ?? 0;
            string items = kind == NameSearch.Kind.Files ? "files" : kind == NameSearch.Kind.Folders ? "folders" : "items";
            using var edit = _typing = new CancellationTokenSource();
            _activity.Text = first != null ? Words.Get("Loading the next page…") : searching ? $"Finding matching {items}…" : Words.Get("Opening the folder…");
            if (first == null) _status.Text = "";
            using var loading = Loading.Begin(_window, _activity.Text, report: false, delayBar: true);
            try
            {
                if (first == null && debounce) await _pace.Pause(edit.Token);
                edit.Token.ThrowIfCancellationRequested();
                if (tree == null)
                {
                    var found = await Task.Run(() => ReadDisk(at, source, anyName ? null : query, kind, min, max, edit.Token), edit.Token);
                    if (edit.IsCancellationRequested || _closed) return;
                    _diskHits = found;
                    Show(found.Length);
                    return;
                }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int total = 0;
                var sized = _sized;
                // Grow the ordered prefix as needed. Switch to the parallel full sort near the end.
                int limit = first == null ? 2 * _pageSize : 8L * first.Count >= _total ? int.MaxValue : 2 * first.Count;
                var hits = await Task.Run(() =>
                {
                    if (!searching)
                    {
                        var contents = Contents(tree, folder, roots, edit.Token);
                        total = contents.Count;
                        return contents;
                    }
                    if (sized == null)
                    {
                        var within = folder >= 0 ? NameSearch.FolderScope.ForFolder(tree, folder) :
                            roots.Length == 1 && roots[0] == tree.Root ? null : NameSearch.FolderScope.Below(tree, roots);
                        sized = ToolFileSource.BySize(tree, within, min, max, edit.Token);
                    }
                    var list = NameSearch.FindIn(tree, sized, query, kind, limit, out total, edit.Token, NameSearch.Order.Size, true);
                    if (first != null)
                    {
                        ResultPager.KeepFirst(first, list);
                        if (list.Count > limit) list.RemoveRange(limit, list.Count - limit);
                    }
                    clock.Stop();
                    return list;
                }, edit.Token);
                if (first == null) _pace.Took(clock.ElapsedMilliseconds, finished: !edit.IsCancellationRequested);
                if (edit.IsCancellationRequested || _closed) return;
                if (version != tree.Version) { Load(Source); return; }
                _sized = sized;
                _version = version;
                _hits = hits;
                Show(total);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (edit.IsCancellationRequested) return;
                if (tree == null) _empty.Text = ex.Message;
                else _status.Text = ex.Message;
            }
            finally
            {
                if (_typing == edit)
                {
                    _typing = null;
                    _pages.IsEnabled = true;
                }
            }

            void Show(int count)
            {
                _searching = searching;
                _total = count;
                _offset = offset < count ? offset : 0;
                _where.Header = searching ? Words.Get("Location") : Words.Get("Contains");
                _addAll.Visibility = searching && tree != null && count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (searching) _status.Text = count > 0 ? $"{count:N0} matching {items}" :
                    tree != null ? $"No matching {items} in this location." :
                    at == null ? $"No matching {items}." : $"No matching {items} in this folder. Choose Scan now to search the folders inside it.";
                else
                {
                    _status.Text = count == 0 ? "" : count == 1 ? Words.Get("1 item") : $"{count:N0} items";
                    _empty.Text = count > 0 ? "" : at != null ? Words.Get("This folder is empty.") :
                        source.Length == 0 ? Words.Get("No local drives are ready.") : "";
                }
                Page();
            }
        }

        // Every match on every page becomes one item to add. Nothing is ticked row by row, and no row is made for
        // a match that is not on the page.
        async void AddAllMatches()
        {
            var tree = _tree;
            var shown = _hits;
            if (tree == null || shown == null || !_searching || _typing != null || _busy || _total == 0) return;
            int version = _version, total = _total;
            var sized = _sized;
            var kind = _kind;
            string name = _name.Text.Trim();
            var query = name.Length == 0 ? new NameSearch.Query(kind == NameSearch.Kind.Files ? "file:" : "*") : _name.ReadQuery();
            if (query.Problem != null) return;
            string what = string.Join(", ", new[] { name.Length == 0 ? null : "“" + name + "”",
                kind == NameSearch.Kind.Files ? "files only" : kind == NameSearch.Kind.Folders ? "folders only" : null, _size.FilterLabel }
                .Where(part => part != null));
            string where = _at != null ? ScanSet.ShortName(_at) : Source.Length == 0 ? Words.Get("This PC") : LocationButton.Label(Source);
            Busy(true);
            try
            {
                var token = _checking.Token;
                var (nodes, folders) = await Task.Run(() =>
                {
                    var all = shown.Count == total ? shown
                        : NameSearch.FindIn(tree, sized, query, kind, int.MaxValue, out _, token, NameSearch.Order.Size, true);
                    bool any = false;
                    foreach (int node in all)
                        if (tree.IsDir(node)) { any = true; break; }
                    return (all.ToArray(), any);
                }, token);
                if (_closed || !ReferenceEquals(tree, _tree) || tree.Version != version) return;
                Put(new Entry(tree, version, nodes, folders, "?results" + ++_batchesMade,
                    Counted(nodes.Length, "matching item", "matching items"), "In " + where + ": " + what));
                Problem(null);
                BasketChanged();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!_closed) Problem(ex.Message); }
            finally { Busy(false); }
        }

        // What is directly in a scanned folder, folders first and then by name as File Explorer orders them.
        static List<int> Contents(FileTree tree, int folder, int[] roots, CancellationToken token)
        {
            var inside = folder >= 0 || roots.Length == 1 && roots[0] == tree.Root ? tree.Children(folder >= 0 ? folder : tree.Root) : roots;
            var nodes = new List<int>();
            foreach (int node in inside)
                if (tree.IsAlive(node) && !tree.Has(node, NodeFlags.Virtual | NodeFlags.Metadata)) nodes.Add(node);
            token.ThrowIfCancellationRequested();
            var names = new string[nodes.Count];
            var folders = new bool[nodes.Count];
            var order = new int[nodes.Count];
            for (int i = 0; i < order.Length; i++)
            {
                names[i] = tree.GetName(nodes[i]);
                folders[i] = tree.IsDir(nodes[i]);
                order[i] = i;
            }
            var logical = Organizer.LogicalComparer.Instance;
            ParallelSort.Sort(order, (a, b) => folders[a] != folders[b] ? (folders[a] ? -1 : 1) : logical.Compare(names[a], names[b]));
            token.ThrowIfCancellationRequested();
            var sorted = new List<int>(order.Length);
            foreach (int i in order) sorted.Add(nodes[i]);
            return sorted;
        }

        // One level from the disk: the drives, the parts of a location that has no scan yet, or a folder's contents.
        static DiskItem[] ReadDisk(string folder, string source, NameSearch.Query query, NameSearch.Kind kind, long min, long max, CancellationToken token)
        {
            var items = new List<DiskItem>();
            var rules = IgnoredPaths.Current;
            if (rules.Hides(folder)) return Array.Empty<DiskItem>();
            bool sized = min != 0 || max != long.MaxValue;
            bool Matches(string name, bool directory, long size, long modified)
            {
                token.ThrowIfCancellationRequested();
                return (kind == NameSearch.Kind.All || directory == (kind == NameSearch.Kind.Folders)) &&
                    (!sized || !directory && size >= min && size <= max) &&
                    (query == null || NameSearch.Matches(name, query, size, modified, folder, directory));
            }
            if (folder == null && source.Length == 0)
            {
#if TESTS
                var drives = HomeView.FakeDrives ?? ScanSet.LocalDrives();
#else
                var drives = ScanSet.LocalDrives();
#endif
                foreach (var drive in drives)
                    items.Add(new DiskItem { Name = drive.Letter + ":  " + drive.DisplayLabel, Path = drive.Root, Bytes = drive.FreeBytes, Folder = true, Drive = true });
            }
            else if (folder == null)
            {
                foreach (string part in ScanSet.Parts(source))
                    items.Add(new DiskItem { Name = part, Path = part, Bytes = -1, Folder = true, Drive = ScanSet.IsDriveRoot(part) });
            }
            else
            {
                var files = FolderListing.List(folder);
                if (files == null) throw new IOException(Words.Get("Couldn’t open this folder. Choose a different location."));
                token.ThrowIfCancellationRequested();
                // Use the listing's metadata before sorting. A name alone cannot answer file:,
                // folder:, size:, date: or path:, and no second disk read is needed.
                if (query != null || kind != NameSearch.Kind.All || sized)
                    files.RemoveAll(f => !Matches(f.Name, f.IsFolder, f.Size, f.Modified));
                var order = Enumerable.Range(0, files.Count).ToArray();
                var logical = Organizer.LogicalComparer.Instance;
                ParallelSort.Sort(order, (a, b) =>
                {
                    var x = files[a];
                    var y = files[b];
                    return x.IsFolder != y.IsFolder ? (x.IsFolder ? -1 : 1) : logical.Compare(x.Name, y.Name);
                });
                foreach (int i in order)
                {
                    var file = files[i];
                    items.Add(new DiskItem { Name = file.Name, Path = System.IO.Path.Combine(folder, file.Name), Bytes = file.IsFolder ? -1 : file.Size, Folder = file.IsFolder });
                }
            }
            if (rules.Active) items.RemoveAll(item => rules.Hides(item.Path));
            if (folder == null) items.RemoveAll(item => !Matches(item.Name, true, -1, 0));
            return items.ToArray();
        }

#if TESTS
        internal static string[] ListedNames(string folder, string query) =>
            ReadDisk(folder, folder, new NameSearch.Query(query), NameSearch.Kind.All, 0, long.MaxValue, default)
                .Select(item => item.Name).ToArray();
#endif

        void ClearFilters()
        {
            _clearingFilters = true;
            try
            {
                _allKinds.IsChecked = true;
                _size.ClearFilter();
            }
            finally { _clearingFilters = false; }
            Filter(debounce: false);
        }

        void Page()
        {
            var rows = new List<Row>();
            if (_tree == null)
            {
                if (_diskHits == null) return;
                for (int i = _offset; i < _diskHits.Length && i - _offset < _pageSize; i++) rows.Add(NewRow(_diskHits[i]));
            }
            else
            {
                if (_hits == null) return;
                if (_tree.Version != _version) { Load(Source); return; }
                for (int i = _offset; i < _hits.Count && i - _offset < _pageSize; i++)
                    rows.Add(NewRow(new Pick(_tree, _hits[i], _version)));
            }
            SetRows(rows);
            _pages.Update(_offset, _pageSize, _total);
            if (rows.Count > 0) _files.ScrollIntoView(rows[0]);
        }
    }
}
