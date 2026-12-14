using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Rename;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Search: every file and folder of the scan by name, as you type.  The names are already in memory, so this is
    /// immediate where Windows Search has to look them up (see <see cref="NameSearch"/>).  Words, patterns with * and
    /// ?, or - with the .* button, or written /between slashes/ - a regular expression.  What was found is marked in
    /// each name (each group of a regular expression in a colour of its own), and a long name is shortened at the
    /// front rather than lose it at the end.  A click on a column header puts all that was found in that column's
    /// order (not only the rows shown), in step with the Best match / Largest / Newest switch.
    /// </summary>
    public partial class SearchView : UserControl, IActivatable, IDetachable, IFolderTarget
    {
        public sealed class Row
        {
            readonly FileTree _tree;
            readonly NameSearch.Query _query;
            public readonly int Node;
            string _name, _folder, _size, _age;
            NameLine _line;

            internal Row(FileTree tree, int node, NameSearch.Query query)
            {
                _tree = tree;
                Node = node;
                _query = query;
            }

            // Column sizing samples names, sizes and ages. Only visible rows need paths, icons and highlights.
            public string Name => _name ??= _tree.GetName(Node);
            public string SizeText => _size ??= Format.Bytes(_tree.MetricOf(Node));
            public string AgeText => _age ??= Settings.Current.LastChange(_tree.Modified[Node]);
            internal void ClearAge() => _age = null;
            public NameLine Line => _line ??= Marked(Name, _query);
            public string Folder => _folder ??= FileTree.FolderOf(_tree.GetPath(Node));
            public ItemSymbol Icon => ItemSymbol.For(_tree, Node, Name);
        }

        readonly MainWindow _main;
        readonly GridColumns _columns;
        readonly HeaderSort _sort;
        readonly TypingPace _typing;
        readonly Action _unwatch;
        List<Row> _rows = new List<Row>();
        CancellationTokenSource _cts;
        Key _resultKey;
        readonly struct SearchOptions
        {
            internal readonly string Asked;
            internal readonly Lazy<NameSearch.FolderScope> Within;
            internal readonly NameSearch.Kind Kind;
            internal readonly NameSearch.Order Order;
            internal readonly bool Descending;

            internal SearchOptions(SearchView view)
            {
                Asked = view.Asked();
                Within = view._within;
                Kind = view.Kind;
                Order = view.Order;
                Descending = view._sort.Descending;
            }
        }
        SearchOptions _shown;
        bool _syncing;
        /// <summary>The scan's names as one string, held on to while the search is a regular expression (so that it is
        /// not made again at every key pressed), and let go of with it.</summary>
        NameSearch.NameText _text;

        public SearchView(MainWindow main)
        {
            _main = main;
            _typing = new TypingPace(200, Run);
            InitializeComponent();
            Pages.Turn += TurnPage;
            _columns = new GridColumns(List, "search")
                .Add(NameColumn, "name", min: 180, max: 420, texts: () => _rows.Select(r => r.Name), pad: 22 + 28)   // + the icon
                .Add(SizeColumn, "size", min: 78, max: 120, texts: () => _rows.Select(r => r.SizeText), semiBold: true)
                .Add(AgeColumn, "age", min: 96, max: 170, texts: () => _rows.Select(r => r.AgeText))
                .Add(FolderColumn, "folder", min: 180);
            // the column headers sort too, in step with the Best match / Largest / Newest switch
            _sort = new HeaderSort(List, (key, descending) =>
            {
                _syncing = true;
                SortBest.IsChecked = false;
                SortSize.IsChecked = key == "size" && descending;
                SortNew.IsChecked = key == "age" && descending;
                _syncing = false;
                Run();
            })
                .Column(NameColumn, "name", descendingFirst: false)
                .Column(SizeColumn, "size", descendingFirst: true)
                .Column(AgeColumn, "age", descendingFirst: true)
                .Column(FolderColumn, "folder", descendingFirst: false);
            Query.PreviewKeyDown += Query_PreviewKeyDown;
            Query.LostKeyboardFocus += (s, e) => _resultKey = Key.None;
            _unwatch = AppState.I.Watch(onTree: () => { if (IsVisible) RefreshScope(false); }, onData: () => { if (IsVisible) RefreshScope(false); });
            ListSelection.Attach(List, main, () => _shownTree, PickedNodes, Move, Run);
            // a search left on screen with results for a moment is one worth offering again
            _settle.Tick += (s, e) =>
            {
                _settle.Stop();
                RecentSearches.Add(_shown.Asked);
            };
            RecentSearches.Changed += ShowRecent;
        }

        readonly DispatcherTimer _settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public void Detach()
        {
            _typing.Stop();
            _cts?.Cancel();
            _pageLoad?.Cancel();
            _resultKey = Key.None;
            _unwatch?.Invoke();
            _columns.Detach();
            RecentSearches.Changed -= ShowRecent;
            _settle.Stop();
            _text = null;
        }

        /// <summary>The recent searches under the hint, while the box is empty.</summary>
        void ShowRecent()
        {
            var recent = RecentSearches.All;
            bool show = recent.Count > 0 && Query.Text.Trim().Length == 0;
            RecentPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            RecentList.Children.Clear();
            if (!show) return;
            foreach (string q in recent)
            {
                // the text as a TextBlock: a plain string would lose its first underscore (IMG_2024), read as a shortcut key
                var b = new Button { Content = new TextBlock { Text = q }, Padding = V.Space(10, 4, 10, 4), FontSize = 12.5, Margin = V.Space(right: 6, bottom: 6), ToolTip = "Search for " + q + " again" };
                b.Click += (s, e) =>
                {
                    Query.RegexEnabled = false;
                    Query.Text = q;   // (a regular expression is kept /between slashes/, and found as one again)
                    Query.CaretIndex = q.Length;
                    Run();
                    Query.Focus();
                };
                var menu = new ContextMenu();
                var remove = new MenuItem { Header = "Remove from recent searches" };
                remove.Click += (s, e) => RecentSearches.Remove(q);
                menu.Items.Add(remove);
                b.ContextMenu = menu;
                RecentList.Children.Add(b);
            }
        }

        void ClearRecent_Click(object sender, RoutedEventArgs e) => RecentSearches.Clear();

        /// <summary>The search as asked: what is in the box - /between slashes/ when the .* button makes it a regular
        /// expression, so that it is one again wherever it is typed or offered next.</summary>
        string Asked()
        {
            string text = Query.Text.Trim();
            bool slashed = text.Length > 2 && text[0] == '/' && text[text.Length - 1] == '/';
            return Query.RegexEnabled && text.Length > 0 && !slashed ? "/" + text + "/" : text;
        }

        /// <summary>The search in the box is being used (a result opened, Enter, sent to Rename...): it goes to the recent ones.</summary>
        void Used(string asked = null)
        {
            _settle.Stop();
            RecentSearches.Add(asked ?? _shown.Asked);
        }

        readonly BrowseScope _location = new BrowseScope();
        internal BrowseScope LocationScope => _location;
        Lazy<NameSearch.FolderScope> _within;
        int _scope = -1;
        FileTree _scopeTree;
        int _scopeVersion, _sizeFormat;
        FileDateStyle _fileDates;

        void Locations_Click(object sender, RoutedEventArgs e) => _main.ChooseLocations("search", _location.Target);

        public void SetFolder(int node)
        {
            var tree = AppState.I.Tree;
            if (tree == null || node < 0 || !tree.IsDir(node)) return;
            _location.Set(tree, node);
            Activated();
            _main.UpdateNavigation();
        }

        public void Activated() => RefreshScope(true);

        void RefreshScope(bool focus)
        {
            var t = AppState.I.Tree;
            if (t != _scopeTree)
            {
                _pageLoad?.Cancel();
                _hits = null;
                Pages.Update(0, _pageSize, 0);
                _rows = new List<Row>();
                List.ItemsSource = null; // row IDs belong to the previous index
                Bar.Visibility = Visibility.Hidden;
                ListSelection.ShowActions(ResultActions, false, reserveSpace: false);
                _shown = default;
                _shownTree = null;
                _text = null;
                _resultKey = Key.None;
            }
            if (t == null)
            {
                _typing.Stop();
                _cts?.Cancel();
                _settle.Stop();
                Main.Visibility = Visibility.Collapsed;
                Empty.Visibility = Visibility.Visible;
                Empty.Content = V.NeedScan(_main, "Search the Explore scan", "Choose drives or folders to scan, then search their files and folders here.", "search");
                Locations.SetTarget(null);
                _scopeTree = null;
                _within = null;
                _text = null;
                return;
            }
            Main.Visibility = Visibility.Visible;
            Empty.Visibility = Visibility.Collapsed;
            int scope = _location.Resolve(t);
            Locations.SetFolder(t, scope, SetFolder);
            Subtitle.Text = ListSelection.ScanSummary(t, scope, includeFolders: true);
            int pageSize = Settings.Current.PageSize(PagedList.Search);
            bool datesChanged = _fileDates != Settings.Current.FileDates;
            _fileDates = Settings.Current.FileDates;
            if (t != _scopeTree || scope != _scope || t.Version != _scopeVersion || _sizeFormat != Format.SizeFormatKey || pageSize != _pageSize)
            {
                _pageSize = pageSize;
                _scopeTree = t;
                _scope = scope;
                _scopeVersion = t.Version;
                _sizeFormat = Format.SizeFormatKey;
                _within = scope == t.Root ? null : new Lazy<NameSearch.FolderScope>(() => NameSearch.FolderScope.ForFolder(t, scope));
                if (!_typing.IsEnabled) Run(); // the pending edit will use the latest scan and scope
            }
            else if (datesChanged)
            {
                // Keep the search, its sort order and the current page.
                foreach (var row in _rows) row.ClearAge();
                List.Items.Refresh();
                _columns.ContentChanged();
            }
            if (focus) FocusQuery();
        }

        public void FocusQuery() => Dispatcher.BeginInvoke(new Action(() =>
        {
            Query.Focus();
            Query.SelectAll();
        }), DispatcherPriority.Input);

        void Query_TextChanged(object sender, EventArgs e)
        {
            _typing.Stop();
            _settle.Stop();
            _cts?.Cancel();
            _pageLoad?.Cancel();
            Pages.IsEnabled = false;
            _resultKey = Key.None;
            if (string.IsNullOrWhiteSpace(Query.Text) || Query.InvalidQuery) Run();
            else _typing.Start();
        }

        void Options_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            Run();
        }

        /// <summary>Best match, Largest, Newest: the same as a click on the column's header (none for the best match).</summary>
        void Sort_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing || _sort == null) return;
            if (ReferenceEquals(sender, SortSize)) _sort.Set("size", true);
            else if (ReferenceEquals(sender, SortNew)) _sort.Set("age", true);
            else _sort.Set(null, false);
            if (IsLoaded) Run();
        }

        /// <summary>Down goes into the results; Enter shows the chosen one (or the first) in Explore.</summary>
        void Query_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Down && e.Key != Key.Enter) return;
            if (_typing.IsEnabled || _cts != null)
            {
                _resultKey = e.Key;
                e.Handled = true;
                if (_typing.IsEnabled) Run();
                return;
            }
            if (_rows.Count == 0) return;
            GoToResult(e.Key);
            e.Handled = true;
        }

        void GoToResult(Key key)
        {
            if (key == Key.Down)
            {
                List.SelectedIndex = Math.Max(0, List.SelectedIndex);
                List.ScrollIntoView(List.SelectedItem);
                List.UpdateLayout();
                (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) as ListViewItem)?.Focus();
            }
            else
            {
                Used();
                Actions.ShowInExplore((List.SelectedItem as Row ?? _rows[0]).Node);
            }
        }

        NameSearch.Kind Kind => KindFiles.IsChecked == true ? NameSearch.Kind.Files : KindFolders.IsChecked == true ? NameSearch.Kind.Folders : NameSearch.Kind.All;

        NameSearch.Query Asking => Query.ReadQuery();

        /// <summary>The order asked for: the column whose header was clicked (or the switch), else the best match.</summary>
        NameSearch.Order Order => _sort.Key == "size" ? NameSearch.Order.Size : _sort.Key == "age" ? NameSearch.Order.Changed
                                : _sort.Key == "name" ? NameSearch.Order.Name : _sort.Key == "folder" ? NameSearch.Order.Folder : NameSearch.Order.Best;

        async void Run()
        {
            _typing.Stop();
            var t = AppState.I.Tree;
            _cts?.Cancel();
            _pageLoad?.Cancel();
            Pages.IsEnabled = false;
            var q = Asking;
            var options = new SearchOptions(this);
            if (t == null || q.IsEmpty || q.Problem != null)
            {
                _text = null;
                Show(t, null, 0, 0, q, null, options);
                return;
            }
            using var loading = Loading.Begin(this, "Searching file names");
            using var cts = _cts = new CancellationTokenSource();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int total = 0;
            List<int> hits;
            NameSearch.NameText text = null;
            string problem = null;
            try
            {
                int pageSize = _pageSize;
                hits = await Task.Run(() => NameSearch.FindIn(t, options.Within?.Value, q, options.Kind, pageSize, out total, out text,
                    cts.Token, options.Order, options.Descending), cts.Token);
            }
            catch (OperationCanceledException)
            {
                _typing.Took(clock.ElapsedMilliseconds, finished: false);
                return;
            }
            catch (TimeoutException ex)
            {
                hits = null;
                problem = ex.Message + " Try a simpler one.";
            }
            finally { if (_cts == cts) _cts = null; }
            if (cts.IsCancellationRequested || !ReferenceEquals(t, AppState.I.Tree))
            {
                _typing.Took(clock.ElapsedMilliseconds, finished: false);
                return;
            }
            _text = text;
            Show(t, hits, total, clock.ElapsedMilliseconds, q, problem, options);
            _typing.Took(clock.ElapsedMilliseconds);   // with the list laid out: the next key waits as long, if it is long
#if TESTS
            ListsShown++;
#endif
        }

#if TESTS
        /// <summary>For --typing-times: the list on show is the one for these words, and nothing more waits.</summary>
        internal bool ShowsResultsFor(string words) => !_typing.IsEnabled && _cts == null && _shown.Asked == words.Trim();
        internal int ListsShown { get; private set; }
#endif

        void Show(FileTree t, List<int> hits, int total, long ms, NameSearch.Query q, string problem, SearchOptions options)
        {
            _shown = options;
            _shownQuery = q.WithoutPathCache();
            _hits = hits;
            _total = total;
            _shownTreeVersion = t?.Version ?? 0;
            _pageOffset = 0;
            _shownTree = t;
            ShowPage();
            _columns.ContentChanged();
            Pages.IsEnabled = true;
            bool searched = !q.IsEmpty;
            problem = problem ?? q.Problem;
            Hint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool scanning = t?.LiveSession != null;
            HintTitle.Text = problem != null ? "That pattern cannot be used" : searched ? (scanning ? "No matches yet" : "Nothing found") : "Search this location";
            string what = _shown.Kind == NameSearch.Kind.Files ? "file" : _shown.Kind == NameSearch.Kind.Folders ? "folder" : "file or folder";
            HintText.Text = problem != null ? problem
                : searched && scanning ? "Matches appear as the scan finds them."
                : searched ? "No " + what + " in this location" + (q.IsRegex ? " matches this pattern." : q.HasFilters ? " matches these filters." : " matches your search.")
                : Query.RegexEnabled ? @"Enter a regular expression. For example, \.mp4$ finds names ending in .mp4." : "Enter part of a file or folder name. Use *.mp4 to find MP4 files.";
            // (what else can be asked, in a quieter line under it - only while nothing is asked yet)
            HintMore.Visibility = problem == null && !searched && !Query.RegexEnabled ? Visibility.Visible : Visibility.Collapsed;
            // Nothing found, and what was typed reads like the other kind of search: a regular expression typed as words
            // (\d, ^, [ ...: as words a backslash is a folder and a | is "either", which such a pattern seldom is), or *.mp4
            // typed with .* on.  One click searches that way.
            string typed = Query.Text.Trim();
            string kindFilter = _shown.Kind == NameSearch.Kind.Files ? "Files only"
                : _shown.Kind == NameSearch.Kind.Folders ? "Folders only" : null;
            ActiveFilters.Show(() => { Query.Text = ""; KindAll.IsChecked = true; },
                (kindFilter, () => KindAll.IsChecked = true, null),
                (typed.Length == 0 ? null : "Search: " + typed, () => Query.Text = "", null));
            bool slashed = typed.Length > 2 && typed[0] == '/' && typed[typed.Length - 1] == '/';
            _otherWayRegex = !q.IsRegex && typed.IndexOfAny(new[] { '\\', '^', '$', '[', '(', '{', '|', '+' }) >= 0;
            bool asWords = q.IsRegex && !slashed && problem != null && typed.IndexOfAny(new[] { '*', '?' }) >= 0 && typed.IndexOfAny(new[] { '\\', '(', '[', '|' }) < 0;
            OtherWay.Visibility = searched && _rows.Count == 0 && (_otherWayRegex || asWords) ? Visibility.Visible : Visibility.Collapsed;
            OtherWay.Content = _otherWayRegex ? "Try as a regular expression" : "Try as a wildcard pattern";
            string note = Query.PatternNotice != null ? " · " + Query.PatternNotice : q.IsRegex ? " (regular expression)" : "";
            Summary.Text = !searched || total == 0 ? "" : $"{total:N0} found in {Math.Max(1, ms):N0} ms" + note;
            Bar.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            FolderLink.Visibility = searched ? Visibility.Collapsed : Visibility.Visible;
            UpdateBar();
            ShowRecent();
            _settle.Stop();
            if (searched && _rows.Count > 0) _settle.Start();
            var key = _resultKey;
            _resultKey = Key.None;
            if (key != Key.None && _rows.Count > 0 && IsVisible) GoToResult(key);
        }

        int _total;
        bool _otherWayRegex;

        /// <summary>The other kind of search the hint offers: the .* button switched on (or off), and searched again.</summary>
        void OtherWay_Click(object sender, RoutedEventArgs e)
        {
            Query.RegexEnabled = _otherWayRegex;
            Query.Focus();
        }

        /// <summary>A name with what the search found in it marked.</summary>
        static NameLine Marked(string name, NameSearch.Query q)
        {
            var parts = new List<NamePart>();
            int at = 0;
            foreach (var (start, length, mark) in NameSearch.Marks(name, q))
            {
                if (start > at) parts.Add(new NamePart { Text = name.Substring(at, start - at) });
                parts.Add(new NamePart { Text = name.Substring(start, length), Mark = mark });
                at = start + length;
            }
            if (at < name.Length) parts.Add(new NamePart { Text = name.Substring(at) });
            return new NameLine { Parts = parts.ToArray(), Strong = true, KeepInView = true };
        }

        void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBar();

        void UpdateBar()
        {
            var t = _shownTree;
            bool current = t != null && t == AppState.I.Tree && t.Version == _shownTreeVersion && _rows.Count > 0;
            int count = current ? List.SelectedItems.Count : 0;
            int folders = count == 0 ? 0 : List.SelectedItems.Cast<Row>().Count(row => t.IsDir(row.Node));
            int files = count - folders;
            Picked.Text = ListSelection.Status(count, folders);
            if (count > 0)
            {
                RenameBtn.Content = $"Rename {count:N0} selected…";
                MoveBtn.Content = $"Move {files:N0} selected…";
                MoveBtn.Visibility = files > 0 ? Visibility.Visible : Visibility.Collapsed;
                RenameBtn.ToolTip = "Preview new names for the selected files and folders.";
                MoveBtn.ToolTip = "Preview a move for the selected files, or sort them into subfolders.";
                ListSelection.UpdateButtons(count, CopyBtn, OpenFolderBtn, ExploreBtn, DeleteBtn);
            }
            ListSelection.ShowActions(ResultActions, count > 0, reserveSpace: false);
        }

        void MatchActions_Click(object sender, RoutedEventArgs e)
        {
            var t = _shownTree;
            var matches = _hits;
            if (t == null || t != AppState.I.Tree || t.Version != _shownTreeVersion || matches == null || _total == 0 || _gathering) return;
            bool foldersOnly = _shown.Kind == NameSearch.Kind.Folders ||
                _shownQuery.Extra?.Any(group => group.All(term => term.Kind == NameSearch.TermKind.Folders && !term.Not)) == true ||
                (_total <= _pageSize && matches.All(t.IsDir));
            var menu = new ContextMenu { PlacementTarget = MatchActions, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var rename = new MenuItem { Header = foldersOnly ? "Rename matching folders…" : "Rename matching files…" };
            rename.Click += (s, a) =>
            {
                if (_hits == matches) Rename(allMatches: true, kind: foldersOnly ? NameSearch.Kind.Folders : NameSearch.Kind.Files);
            };
            menu.Items.Add(rename);
            if (!foldersOnly)
            {
                var move = new MenuItem { Header = "Move matching files…" };
                move.Click += (s, a) => { if (_hits == matches) Move(allMatches: true); };
                menu.Items.Add(move);
            }
            MatchActions.ContextMenu = menu;
            ButtonMenu.Open(menu);
        }

        /// <summary>The rows picked, in the order of the list (a numbered rename follows it), not the order clicked.</summary>
        List<int> PickedNodes()
        {
            if (List.SelectedItems.Count == 0) return new List<int>();
            var set = new HashSet<Row>(List.SelectedItems.Cast<Row>());
            return _rows.Where(set.Contains).Select(r => r.Node).ToList();
        }

        void OrganizeFolder_Click(object sender, RoutedEventArgs e) => OrganizeDialog.ShowFolder(_main, null);

        Row Selected => List.SelectedItems.Count == 1 ? List.SelectedItem as Row : null;

        void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!(ListSelection.ItemAt(List, e)?.Content is Row r)) return;
            Used();
            Actions.ShowInExplore(r.Node);
        }

        void ShowInExplore_Click(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            Used();
            Actions.ShowInExplore(Selected.Node);
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            var t = _shownTree;
            if (Selected == null || t == null || t != AppState.I.Tree) return;
            Used();
            ShellOps.ShowInExplorer(t.GetPath(Selected.Node));
        }

        /// <summary>Renaming happens on the Rename page: the files picked, or every file found, are opened there, in
        /// the order they have here.</summary>
        // Gather all matches on a worker, in the order shown in Search.
        bool _gathering;

        void Rename_Click(object sender, RoutedEventArgs e) => Rename();

        async void Rename(bool allMatches = false, NameSearch.Kind kind = NameSearch.Kind.All)
        {
            var t = _shownTree;
            if (t == null || t != AppState.I.Tree || t.Version != _shownTreeVersion || _gathering) return;
            // During typing the previous results stay visible. Bulk actions belong to that list.
            string asked = _shown.Asked;
            var q = _shownQuery.WithoutPathCache();
            var picked = allMatches ? null : PickedNodes();
            if (!allMatches && picked.Count == 0) return;
            var order = _shown.Order;
            bool descending = _shown.Descending;
            var within = _shown.Within;
            var displayed = _hits;
            int version = t.Version;
            bool complete = displayed != null && displayed.Count == _total && version == _shownTreeVersion && kind == _shown.Kind;
            _gathering = true;
            try
            {
                using var loading = Loading.Begin(this, "Gathering items to rename");
                if (allMatches)
                    picked = complete ? displayed : await Task.Run(() => NameSearch.FindIn(t, within?.Value, q, kind,
                        int.MaxValue, out _, CancellationToken.None, order, descending));
            }
            catch (TimeoutException ex) { _main?.Toast(ex.Message); return; }
            finally { _gathering = false; }
            if (picked.Count == 0 || t != AppState.I.Tree || t != _shownTree || version != t.Version || displayed != _hits) return;
            Used(asked);
            _main.RenameFiles(t, picked);
        }

        void Move_Click(object sender, RoutedEventArgs e) => Move();

        void Move() => Move(allMatches: false);

        /// <summary>The files to move or sort: the ones selected, or every file found (the dialog lets you choose).</summary>
        async void Move(bool allMatches)
        {
            const int Most = 50000;
            var t = _shownTree;
            if (t == null || t != AppState.I.Tree || t.Version != _shownTreeVersion || _gathering) return;
            var picked = allMatches ? new List<int>() : PickedNodes();
            if (_shown.Kind == NameSearch.Kind.Folders || (!allMatches && picked.All(t.IsDir))) return;
            string asked = _shown.Asked;
            var q = _shownQuery.WithoutPathCache();
            List<Core.Organize.Source> selected, all = null;
            string label = null;
            var within = _shown.Within;
            var displayed = _hits;
            int version = t.Version;
            _gathering = true;
            try
            {
                using var loading = Loading.Begin(this, "Gathering files to move");
                selected = await Task.Run(() =>
                {
                    var some = picked.Where(n => !t.IsDir(n)).Select(n => OrganizeDialog.FromNode(t, n)).ToList();
                    if (!q.IsEmpty && q.Problem == null)
                    {
                        // too many: the dialog opens all the same, and its search box says to narrow it down
                        var hits = NameSearch.FindIn(t, within?.Value, q, NameSearch.Kind.Files, Most + 1, out _);
                        if (hits.Count <= Most) all = hits.Select(n => OrganizeDialog.FromNode(t, n)).ToList();
                    }
                    return some;
                });
            }
            catch (TimeoutException ex) { _main?.Toast(ex.Message); return; }
            finally { _gathering = false; }
            if (t != AppState.I.Tree || t != _shownTree || version != t.Version || displayed != _hits) return;
            if (all != null) label = $"All {all.Count:N0} {(all.Count == 1 ? "file" : "files")} found";
            Used(asked);
            // the search goes along, to be changed in the dialog itself
            OrganizeDialog.Show(_main, OrganizeDialog.Intent.Move, selected, all, label, null, asked);
        }

        void CopyPath_Click(object sender, RoutedEventArgs e)
        {
            var t = _shownTree;
            var picked = PickedNodes();
            if (t == null || t != AppState.I.Tree || picked.Count == 0) return;
            Used();
            Actions.CopyPath(string.Join(Environment.NewLine, picked.Select(t.GetPath)));
        }

        /// <summary>To the Recycle Bin, or for good: the button offers both (Del and Shift+Del do the same).  What is
        /// gone is searched for again, so it leaves the list.</summary>
        void Delete_Click(object sender, RoutedEventArgs e)
        {
            var picked = PickedNodes();
            if (picked.Count == 0) return;
            Used();
            var displayedTree = _shownTree;
            Actions.DeleteMenu(DeleteBtn, picked.Count, () => Actions.Recycle(_main, displayedTree, picked, Run), () => Actions.DeletePermanently(_main, displayedTree, picked, Run), () => _main.ReviewDeletion(displayedTree, picked));
        }

#if TESTS
        /// <summary>Screenshots: --view search --action "*.mp4" searches at once (/\.mp4$/ as a regular expression).</summary>
        public void PrepareForRender(string action)
        {
            if (string.IsNullOrEmpty(action)) return;
            Query.Text = action;
            _typing.Stop();
            var t = AppState.I.Tree;
            var q = Asking;
            var options = new SearchOptions(this);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _cts?.Cancel();
            _cts = null;
            _pageLoad?.Cancel();
            var hits = NameSearch.FindIn(t, _within?.Value, q, Kind, _pageSize, out int total, CancellationToken.None, Order, _sort.Descending);
            Show(t, hits, total, clock.ElapsedMilliseconds, q, null, options);
            // as typed, not selected (opening the page selects the text, for a new search)
            Dispatcher.BeginInvoke(new Action(() => Query.Select(Query.Text.Length, 0)), DispatcherPriority.Background);
        }
#endif
    }
#if TESTS
    public partial class SearchView : IRenderPrep { }
#endif
}
