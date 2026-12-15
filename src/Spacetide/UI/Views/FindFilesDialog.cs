using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    // The picker behind Add in Rename, Delete and Copy / Move. The list on the left finds items: open folders as in File
    // Explorer, or search below the open folder. The list on the right holds what will be added, so nothing is
    // added unseen. This file builds the two panes and reads the location; the other parts hold the folder
    // navigation (Browse), the rows and their check boxes (Rows) and the items to add (Basket).
    internal sealed partial class FindFilesDialog
    {
        readonly Window _window;
        readonly bool _rename;
        readonly bool _copy;   // picked to be copied or moved: as for Delete a folder is one item, and nothing is refused
        readonly HashSet<string> _already;
        // The folders that hold something the tool's list has: only what is in them is looked up path by path.
        readonly Lazy<HashSet<string>> _alreadyIn;
        readonly bool _compact;   // asked on the Rename page for dropped folders: the items to add alone, no list to find in
        readonly Func<string, string> _renameFolderRestriction, _renameFileProtection;
        readonly LocationButton _source = new LocationButton();
        readonly SearchBox _name = new SearchBox { Tag = Words.Get("Search by name") };
        readonly SizePicker _size = new SizePicker { Margin = V.Space(left: 8) };
        readonly ActiveFilterBar _activeFilters = new ActiveFilterBar { Margin = V.Space(bottom: 8) };
        readonly FileSelectionList _files = new FileSelectionList();
        readonly ResultPager _pages = new ResultPager();
        readonly TextBlock _status = V.Text("", "Caption");
        readonly TextBlock _activity = V.Text("", weight: FontWeights.SemiBold);
        readonly TextBlock _scanTime = V.Text("", "Caption");
        readonly TextBlock _notice = V.Text("", "Caption");
        readonly TextBlock _empty = V.Text("", "Sub");
        readonly int _pageSize = Settings.Current.PageSize(PagedList.FilePicker);
        readonly TypingPace _pace = new TypingPace(140);
        RadioButton _allKinds;
        Button _scan;
        CancellationTokenSource _loading, _typing;
        NameSearch.Kind _kind = NameSearch.Kind.All;
        FileTree _tree;
        int[] _roots;
        ToolFileSource.Index _pending;
        bool _closed, _clearingFilters;

        internal string Source { get; private set; }

        internal DockPanel Body { get; } = new DockPanel { MaxHeight = 520, Margin = V.Space(top: 12), Background = Brushes.Transparent };

#if TESTS
        internal FileTree Tree => _tree;
#endif

        /// <param name="dropped">Files and folders dropped on the Rename page: only what to add from them is asked,
        /// starting from <paramref name="dropRule"/>, the answer given the last time.</param>
        internal FindFilesDialog(Window window, string source, IEnumerable<string> alreadyListed, bool rename, bool includeSubfolders,
            IList<(string Path, bool Folder)> dropped = null, FolderUse dropRule = FolderUse.Self, bool copy = false)
        {
            var rule = dropped != null ? dropRule : includeSubfolders ? FolderUse.Self | FolderUse.Deep : FolderUse.Self;
            Source = source ?? "";
            _rename = rename;
            _copy = copy;
            _compact = dropped != null;
            if (rename) (_renameFileProtection, _renameFolderRestriction) = RenameView.Protect();
            _already = new HashSet<string>(alreadyListed ?? Array.Empty<string>(), StringComparer.Ordinal);
            _alreadyIn = new Lazy<HashSet<string>>(() =>
            {
                var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in _already)
                {
                    int cut = path.LastIndexOf('\\');
                    if (cut > 0) folders.Add(path.Substring(0, cut <= 2 ? cut + 1 : cut));
                }
                return folders;
            });
            _window = window;
            PathCopy.Attach<Row>(_files, row => row.Path, ignored: ExclusionsChanged);
            _at = Top(Source);
            var fitter = _compact ? null : BuildColumns();
            FrameworkElement content;
            if (_compact) content = BuildBasket(rule);
            else
            {
                var panes = new Grid();
                panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13, GridUnitType.Star) });
                panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) });
                // Reserve the height while loading, but let the lists shrink before the footer clips.
                panes.Children.Add(new Border { Height = 520, IsHitTestVisible = false });
                panes.Children.Add(BuildFinder());
                var basket = BuildBasket(rule);
                Grid.SetColumn(basket, 2);
                panes.Children.Add(basket);
                content = panes;
            }
            var footer = BuildFooter();
            DockPanel.SetDock(footer, Dock.Bottom);
            Body.Children.Add(footer);
            Body.Children.Add(content);
            Body.AllowDrop = true;
            Body.PreviewDragOver += DragItems;
            Body.PreviewDrop += DropItems;
            _window.PreviewKeyDown += WindowKey;
            _window.Closed += (s, e) =>
            {
                _closed = true;
                _loading?.Cancel();
                _typing?.Cancel();
                _counting?.Cancel();
                _checking.Cancel();
                fitter?.Detach();
                // What was read from the disk to count goes with the window, unless Add handed it on.
                long held = 0;
                foreach (var entry in _entries)
                {
                    held += entry.Disk?.Entries ?? 0;
                    entry.Disk = null;
                }
                _tally = new Tally();
                if (Result == null && held >= LargeRead) GiveBack();
            };
            if (_compact)
            {
                foreach (var (path, folder) in dropped) Put(EntryFor(path, folder));
                Body.Loaded += (s, e) => _firstRule?.Focus();
                BasketChanged();
                return;
            }
            Body.Unloaded += (s, e) => _loading?.Cancel();
            Load(Source);
            Body.Loaded += (s, e) =>
            {
                if (string.IsNullOrEmpty(Source)) _files.Focus();
                else _name.Focus();
            };
            _name.FilterChanged += (s, e) => Filter();
            _size.Changed += (s, e) => { _sized = null; Filter(debounce: false); };
            BasketChanged();
        }

        FrameworkElement BuildFinder()
        {
            var head = new StackPanel();
            _scan = V.Button(Words.Get("Refresh scan"), (s, e) =>
            {
                if (_loading == null) Load(Source, refresh: _tree != null, scanIfNeeded: true);
                else
                {
                    _loading.Cancel();
                    _scan.Content = Words.Get("Stopping…");
                    _scan.IsEnabled = false;
                    _activity.Text = Words.Get("Stopping the location read…");
                }
            });
            _scan.IsEnabled = false;
            head.Children.Add(BuildHere());
            var more = new ToggleSwitch { Content = Words.Get("Show filters"), Padding = V.Space(bottom: 1), Margin = V.Space(left: 12), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = Words.Get("Show file, folder and size filters.") };
            DockPanel.SetDock(more, Dock.Right);
            _name.ToolTip = Words.Get("Search every folder below the open one.");
            head.Children.Add(new DockPanel { Margin = V.Space(bottom: 8), Children = { more, _name } });
            var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(bottom: 8) };
            filters.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(more.IsChecked))
                { Source = more, Converter = new BooleanToVisibilityConverter() });
            var picker = new Picker { Caption = Words.Get("Show") };
            foreach (var (kind, label) in new[] { (NameSearch.Kind.All, "Files and folders"), (NameSearch.Kind.Files, "Files"), (NameSearch.Kind.Folders, "Folders") })
            {
                var option = new RadioButton { Content = label, IsChecked = kind == _kind };
                if (kind == NameSearch.Kind.All) _allKinds = option;
                option.Checked += (s, e) => { _kind = kind; Filter(debounce: false); };
                picker.Choices.Add(option);
            }
            filters.Children.Add(picker);
            filters.Children.Add(_size);
            _size.ToolTip = Words.Get("Filter by size. For folders, this is the total size of their contents.");
            head.Children.Add(filters);
            head.Children.Add(_activeFilters);
            var bar = Loading.BarFor(_window);
            var waiting = new StackPanel { Margin = V.Space(bottom: 8) };
            waiting.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Visibility)) { Source = bar });
            _activity.SetBinding(ToolTipService.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _activity });
            _activity.Margin = V.Space(bottom: 4);
            waiting.Children.Add(_activity);
            waiting.Children.Add(bar);
            head.Children.Add(waiting);
            DockPanel.SetDock(head, Dock.Top);

            var below = new DockPanel { Margin = V.Space(top: 8), MinHeight = 30 };
            _pages.VerticalAlignment = VerticalAlignment.Center;
            _pages.Margin = V.Space(left: 8);
            DockPanel.SetDock(_pages, Dock.Right);
            below.Children.Add(_pages);
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.SetBinding(ToolTipService.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _status });
            _addAll = V.Button(Words.Get("Add all matching"), (s, e) => AddAllMatches(), "LinkButton");
            _addAll.Margin = V.Space(left: 12);
            _addAll.VerticalAlignment = VerticalAlignment.Center;
            _addAll.Visibility = Visibility.Collapsed;
            _addAll.ToolTip = Words.Get("Put every match, on every page, among the items to add.");
            below.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _status, _addAll } });
            DockPanel.SetDock(below, Dock.Bottom);
            _pages.Turn += direction =>
            {
                int offset = _offset + direction * _pageSize;
                if (_typing != null || offset < 0 || offset >= _total) return;
                if (_hits != null && offset >= _hits.Count) Filter(offset);
                else { _offset = offset; Page(); }
            };

            _empty.TextWrapping = TextWrapping.Wrap;
            _empty.TextTrimming = TextTrimming.None;
            _empty.TextAlignment = TextAlignment.Center;
            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.VerticalAlignment = VerticalAlignment.Center;
            _empty.Margin = V.Space(24, 0, 24, 0);
            _empty.IsHitTestVisible = false;
            return new DockPanel { Children = { head, below, new Grid { Children = { _files, _empty } } } };
        }

        /// <summary>Open the location: a scan already at hand is used at once, and reading a new one waits for Scan now.
        /// Until then the folders are listed from the disk, one at a time.</summary>
        async void Load(string source, bool refresh = false, bool scanIfNeeded = false)
        {
            source ??= "";
            _typing?.Cancel();
            _loading?.Cancel();
            using var read = _loading = new CancellationTokenSource();
            var token = read.Token;
            var pending = scanIfNeeded && source == Source ? _pending : null;
            bool sameSource = string.Equals(source, Source, StringComparison.OrdinalIgnoreCase);
            _pending = null;
            if (!string.Equals(source, Source, StringComparison.OrdinalIgnoreCase)) _at = Top(source);
            Source = source;
            var previous = _tree;
            var previousRoots = _roots;
            _tree = null;
            _roots = null;
            _sized = null;
            Reset();
            _scanTime.Visibility = Visibility.Collapsed;
            _notice.Visibility = Visibility.Collapsed;
            _source.SetTarget(source);
            _scan.IsEnabled = source.Length != 0;
            _scan.Visibility = _scan.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            ScanButton("Stop scan");
            ShowHere();
            UpdateAdd();
            try
            {
                if (source.Length == 0)
                {
                    Filter(debounce: false);
                    return;
                }
                _status.Text = "";
                _activity.Text = Words.Get("Checking for existing scan results…");
                using var loading = Loading.Begin(_window, Words.Get("Loading search locations"), report: false, delayBar: !refresh);
                var options = Settings.Current.ScanOptionsFor(source);
                var index = refresh ? new ToolFileSource.Index { Missing = source } :
                    pending ?? await ToolFileSource.OpenIndex(options, previous, Settings.Current.ReopenLastScan, token);
                token.ThrowIfCancellationRequested();
                bool scanned = index.Tree == null;
                if (scanned && !scanIfNeeded)
                {
                    _pending = index;
                    ShowNotice("Choose Scan now to search " + LocationButton.Label(index.Missing) + " and see folder sizes.");
                    Filter(debounce: false);
                    return;
                }
                if (scanned)
                {
                    options.Path = index.Missing;
                    options.LimitToFolder = true;
                    options.UseSavedDriveIndex = !refresh && Settings.Current.ReopenLastScan;
                    if (!refresh && options.KeepRefreshState && options.Method != ScanMethod.Enumerate && ScanSet.IsSet(options.Path))
                        options.PreviousDrives = MainWindow.RefreshDriveBaselines();
                    options.HistoryName = "Search for files and folders";
                    var progress = new ScanProgress();
                    string title = "Scanning " + LocationButton.Label(options.Path);
                    _activity.Text = title + "…";
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    timer.Tick += (s, e) =>
                    {
                        if (token.IsCancellationRequested || _closed) return;
                        string drives = progress.Drives;
                        string phase = progress.Phase;
                        string detail = drives.Length != 0 ? drives :
                            phase == "Starting" ? "" : phase + $" · {Interlocked.Read(ref progress.Files):N0} files";
                        string time = loading.Report(progress.Fraction, phase);
                        _activity.Text = (detail.Length == 0 ? title + "…" : title + " · " + detail) +
                            (time.Length > 0 ? " · " + time + " in this step" : "");
                    };
                    timer.Start();
                    FileTree fresh;
                    try { fresh = await Task.Run(() => index.Scan(source, options, progress, token), token); }
                    finally { timer.Stop(); }
                    token.ThrowIfCancellationRequested();
                    if (_window.Owner is MainWindow main) main.RememberToolScan(fresh, save: true);
                }
                else if (index.Tree.FromCache && _window.Owner is MainWindow owner) owner.RememberToolScan(index.Tree, save: false);
                var tree = index.Tree;
                if (tree.MissingParts.Length > 0) ShowNotice("Could not scan " + string.Join(", ", tree.MissingParts));
                if (!scanned || index.Parts.Count > 0)
                {
                    _scanTime.Text = index.DateLabel;
                    _scanTime.Visibility = Visibility.Visible;
                }
                // Read again, the location's earlier scan is out of date. A scan of another location is not.
                Use(tree, index.Roots, scanned && sameSource ? previous : null);
            }
            catch (OperationCanceledException)
            {
                if (_closed || _loading != read) return;
                if (refresh && previous != null)
                {
                    ShowNotice("Scan stopped. Showing the previous results.");
                    Use(previous, previousRoots);
                }
                else
                {
                    ShowNotice("Scan stopped. Choose Scan now to try again.");
                    Filter(debounce: false);
                }
            }
            catch (Exception ex) { if (!read.IsCancellationRequested) ShowNotice(ex.Message); }
            finally
            {
                if (_loading == read)
                {
                    _loading = null;
                    ScanButton(_tree == null ? "Scan now" : "Refresh scan");
                    _scan.IsEnabled = source.Length != 0;
                    UpdateAdd();
                }
            }
        }

        void Use(FileTree tree, int[] roots, FileTree outdated = null)
        {
            _tree = tree;
            _roots = roots;
            if (_at != null && NodeAt(_at) < 0)
            {
                // The open folder is gone, or the location is written another way in this scan: start at its top.
                _at = Top(Source);
                if (_at != null && NodeAt(_at) < 0) _at = roots.Length == 1 && roots[0] != tree.Root ? tree.GetPath(roots[0]) : null;
            }
            Rebind(outdated);
            ShowHere();
            Filter(debounce: false);
        }

        // Reading again is there when it is wanted, as a quiet link. A scan that is still owed, or one that
        // can be stopped, is a button.
        void ScanButton(string content)
        {
            _scan.Content = content;
            if (content == "Refresh scan") _scan.Style = V.StyleOf("LinkButton");
            else _scan.ClearValue(FrameworkElement.StyleProperty);
            _scan.MinWidth = content == "Refresh scan" ? 0 : 100;
        }

        void ShowNotice(string text)
        {
            _notice.Text = text;
            _notice.Visibility = Visibility.Visible;
        }
    }
}
