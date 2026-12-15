using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public sealed class FileRow
    {
        public int Node { get; set; }
        public string Name { get; set; }
        public string SizeText { get; set; }
        public double Proportion { get; set; }
        public string TypeText { get; set; }
        public string AgeText { get; set; }
        public string Folder { get; set; }
        internal FileCategory Category;
        public Controls.ItemSymbol Icon => Controls.ItemSymbol.File(Category);
        public Brush IconBrush => Visuals.CategoryBrush(Category);
        public long Bytes;          // what the columns sort by
        public long ModifiedTime;
    }

    public partial class LargestFilesView : UserControl, IActivatable, IFolderTarget, IDetachable
    {
        Action _unwatch;

        /// <summary>Stops listening to the scan (the page is being replaced).</summary>
        public void Detach()
        {
            _cts?.Cancel();
            _pageLoad?.Cancel();
            _unwatch?.Invoke();
            _columns?.Detach();
        }

        readonly HeaderSort _sort;

        /// <summary>The list in the order of the column header the user clicked (largest first until then).</summary>
        void ApplySort()
        {
            if (_shown.Count == 0) return;
            bool d = _sort.Descending;
            var sorted = _sort.Key switch
            {
                "name" => Order(_shown, r => r.Name, d),
                "type" => Order(_shown, r => r.TypeText, d),
                "age" => Order(_shown, r => r.ModifiedTime, d),
                "folder" => Order(_shown, r => r.Folder, d),
                _ => Order(_shown, r => r.Bytes, d),
            };
            _shown = sorted.ToList();
            List.ItemsSource = _shown;
        }

        static IOrderedEnumerable<T> Order<T, TKey>(IEnumerable<T> rows, Func<T, TKey> key, bool descending) =>
            descending ? rows.OrderByDescending(key) : rows.OrderBy(key);

        internal const int MaxRows = 1000;
        readonly MainWindow _main;
        readonly GridColumns _columns;
        List<FileRow> _shown = new List<FileRow>();
        int _sizeFormat;
        FileDateStyle _fileDates;
        int _version = -1;
        FileTree _tree;
        int _scope = -1;
        readonly BrowseScope _location = new BrowseScope();
        internal BrowseScope LocationScope => _location;
        CancellationTokenSource _cts;
        readonly TypingPace _searchDelay;
        bool _ready;

        public LargestFilesView(MainWindow main)
        {
            _main = main;
            _searchDelay = new TypingPace(250, () => Refresh(force: true));
            InitializeComponent();
            Pages.Turn += TurnPage;
            _columns = new GridColumns(List, "files")
                .Add(NameColumn, "name", min: 180, max: 380, texts: () => _shown.Select(r => r.Name), pad: 22 + 28)   // + the file icon (4 + 14 + 10)
                .Add(BarColumn, "bar")
                .Add(SizeColumn, "size", min: 78, max: 120, texts: () => _shown.Select(r => r.SizeText), semiBold: true)
                .Add(TypeColumn, "type", min: 70, max: 150, texts: () => _shown.Select(r => r.TypeText))
                .Add(AgeColumn, "age", min: 96, max: 170, texts: () => _shown.Select(r => r.AgeText))
                .Add(FolderColumn, "folder", min: 180);
            _sort = new HeaderSort(List, (key, descending) => ApplySort())
                .Column(NameColumn, "name", descendingFirst: false)
                .Column(BarColumn, "share", descendingFirst: true)
                .Column(SizeColumn, "size", descendingFirst: true)
                .Column(TypeColumn, "type", descendingFirst: false)
                .Column(AgeColumn, "age", descendingFirst: true)
                .Column(FolderColumn, "folder", descendingFirst: false);
            _sort.Set("size", true);
            ListSelection.Attach(List, main, () => _tree, PickedNodes, Move);
            foreach (var b in new[] { RenameBtn, MoveBtn }) ToolTipService.SetShowOnDisabled(b, true);
            foreach (var kind in FileTypes.All)
            {
                var choice = new CheckBox { Content = FileTypes.ShortName(kind), Tag = KindBit(kind) };
                choice.Checked += Kind_Changed;
                choice.Unchecked += Kind_Changed;
                Categories.Choices.Add(choice);
            }
            _ready = true;
            _unwatch = AppState.I.Watch(onTree: () => { if (IsVisible) Refresh(force: true); }, onData: () => { if (IsVisible) Refresh(force: true); });
        }

        internal static int KindBit(FileCategory kind) => 1 << (int)kind;

        int CheckedKinds()
        {
            int kinds = 0;
            foreach (var choice in Categories.Choices)
                if (choice is CheckBox && choice.IsChecked == true) kinds |= (int)choice.Tag;
            return kinds;
        }

        void Kind_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            AllKinds.IsChecked = CheckedKinds() == 0;
            ApplyFilters();
        }

        void AllKinds_Click(object sender, RoutedEventArgs e) => ChangeFilters(() => SetKinds(0));

        public void Activated() => Refresh(force: false);

        /// <summary>Looks inside one folder only (from Explore's "Largest files", or the path above the list).</summary>
        public void SetFolder(int node)
        {
            var t = AppState.I.Tree;
            if (t == null || node < 0) return;
            if (!t.IsDir(node)) node = t.Parent[node];
            _location.Set(t, node < 0 ? t.Root : node);
            Refresh(force: true);
            _main.UpdateNavigation();
        }

        void ChooseFolder_Click(object sender, RoutedEventArgs e)
            => _main.ChooseLocations("files", _location.Target);

        /// <summary>From File types: the files of one extension - written into the name filter, where it can be seen,
        /// changed, and taken off like any other.</summary>
        public void ShowExtension(string ext) => SetFilters(0, "*." + ext);

        /// <summary>From File types: one kind of file, and no other filter left over from before.</summary>
        public void ShowCategory(FileCategory c) => SetFilters(KindBit(c), "");

        void SetFilters(int kinds, string search) => ChangeFilters(() =>
        {
            SetKinds(kinds);
            AgeAny.IsChecked = true;
            Search.RegexEnabled = false;
            Search.Text = search;
        });

        void SetKinds(int kinds)
        {
            foreach (var choice in Categories.Choices)
                if (choice is CheckBox) choice.IsChecked = ((int)choice.Tag & kinds) != 0;
            AllKinds.IsChecked = kinds == 0;
        }

        void ChangeFilters(Action change)
        {
            _ready = false;
            try { change(); }
            finally { _ready = true; }
            ApplyFilters();
        }

        void ApplyFilters()
        {
            _searchDelay.Stop();
            Refresh(force: true);
        }

        /// <summary>Keep several selected kinds together in one filter chip.</summary>
        void ShowActiveFilters(int kinds, string age, string search)
        {
            var names = kinds == 0 ? Array.Empty<string>()
                : FileTypes.All.Where(kind => (kinds & KindBit(kind)) != 0).Select(FileTypes.ShortName).ToArray();
            string kind = names.Length == 0 ? null : names.Length == 1 ? names[0] : $"{names.Length} kinds";
            ActiveFilters.Show(() => SetFilters(0, ""),
                (kind, () => ChangeFilters(() => SetKinds(0)), string.Join(", ", names)),
                (age, () => AgeAny.IsChecked = true, null),
                (search.Length == 0 ? null : "Search: " + search, () => Search.Text = "", null));
        }

#if TESTS
        /// <summary>Screenshots: --action "video+images+old" - kinds, "old" (older than a year), or a search.</summary>
        public void PrepareForRender(string action)
        {
            if (string.IsNullOrEmpty(action)) return;
            ChangeFilters(() =>
            {
                int kinds = 0;
                foreach (string part in action.Split('+'))
                {
                    var kind = FileTypes.All.Where(c => string.Equals(FileTypes.ShortName(c), part, StringComparison.OrdinalIgnoreCase)).Select(c => (FileCategory?)c).FirstOrDefault();
                    if (kind != null) kinds |= KindBit(kind.Value);
                    else if (part == "old") AgeYear.IsChecked = true;
                    else Search.Text = part;
                }
                if (kinds != 0) SetKinds(kinds);
            });
        }
#endif

        void PageActions_Click(object sender, RoutedEventArgs e)
        {
            var rows = _shown;
            if (!CanUseResults || rows.Count == 0) return;
            bool all = sender == MatchActions;
            async void Open(bool move)
            {
                if (!CanUseResults || rows != _shown) return;
                if (all && !await ReadAll()) return;
                if (!CanUseResults || rows != _shown || !IsVisible) return;
                var nodes = all ? _ranked : rows.Select(r => r.Node).ToList();
                if (move) _main.MoveFiles(_tree, nodes);
                else _main.RenameFiles(_tree, nodes);
            }
            void Save()
            {
                if (CanUseResults && rows == _shown)
                    _ = ExploreView.SaveMatches(_main, _tree, _matched, AllMatches());
            }
            ListSelection.ResultMenu((Button)sender, () => Open(false), () => Open(true), all ? Save : null);
        }

        void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (_ready) ApplyFilters();
        }

        void Search_TextChanged(object sender, EventArgs e)
        {
            if (!_ready) return;
            _pageLoad?.Cancel();
            if (Pages != null) BulkActions.IsEnabled = Pages.IsEnabled = false;
            _searchDelay.Stop();
            _cts?.Cancel();
            if (Search.InvalidQuery) Refresh(force: true);
            else _searchDelay.Start();
        }

        /// <summary>False while the list is being computed (used by the timing harness).</summary>
        public bool IsReady { get; private set; } = true;

        async void Refresh(bool force)
        {
            IsReady = false;
            try { await RefreshCore(force); }
            finally { IsReady = true; }
        }

        async Task RefreshCore(bool force)
        {
            var t = AppState.I.Tree;
            if (t == null)
            {
                _cts?.Cancel();
                _pageLoad?.Cancel();
                _ranked = null;
                _readAll = null;
                _tree = null;
                Main.Visibility = Visibility.Collapsed;
                Empty.Visibility = Visibility.Visible;
                Empty.Content = V.NeedScan(_main, Words.Get("Largest files in the Explore scan"), Words.Get("Choose drives or folders to scan, then see their largest files here."), "files");
                Locations.SetTarget(null);
                return;
            }
            Main.Visibility = Visibility.Visible;
            Empty.Visibility = Visibility.Collapsed;
            int scope = _location.Resolve(t);
            int pageSize = Settings.Current.PageSize(PagedList.LargestFiles);
            bool datesChanged = _fileDates != Settings.Current.FileDates;
            _fileDates = Settings.Current.FileDates;
            if (!force && t == _tree && t.Version == _version && _sizeFormat == Format.SizeFormatKey && scope == _scope &&
                pageSize == _pageSize)
            {
                if (datesChanged)
                {
                    foreach (var row in _shown) row.AgeText = Settings.Current.LastChange(row.ModifiedTime);
                    List.Items.Refresh();
                    _columns.ContentChanged();
                }
                return;
            }
            _pageSize = pageSize;
            _pageLoad?.Cancel();
            BulkActions.IsEnabled = Pages.IsEnabled = false;
            if (_tree != t || _version != t.Version || _scope != scope)
            {
                Locations.SetFolder(t, scope, SetFolder);
                Subtitle.Text = ListSelection.ScanSummary(t, scope, includeFolders: false);
                _ranked = null;
                _readAll = null;
                _shown = new List<FileRow>();
                List.ItemsSource = _shown;
                ResultActions.Visibility = Visibility.Hidden;
                BulkActions.Visibility = Hint.Visibility = Visibility.Collapsed;
            }
            _tree = t;
            _version = t.Version;
            _sizeFormat = Format.SizeFormatKey;
            _scope = scope;

            var ageChoice = Ages.Choices.FirstOrDefault(choice => choice.IsChecked == true);
            string age = null;
            (long From, long Through) dates = (0, long.MaxValue);
            if (ageChoice?.Tag is string period)
            {
                var now = DateTime.Now;
                if (NameSearch.DateRange(period, now, out long from, out long through))
                {
                    dates = (from, Math.Min(through, now.ToFileTimeUtc()));
                    age = (string)ageChoice.Content;
                }
            }
            string search = Search.Text.Trim();
            var query = Search.ReadQuery();
            int kinds = CheckedKinds();
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var loading = Loading.Begin(this, Words.Get("Finding the largest files"));
            List<int> top;
            long matchedBytes = 0;
            int matched = 0;
            string problem = query.Problem;
            try
            {
                top = problem != null ? new List<int>() : await Task.Run(() => Collect(t, scope, kinds, dates, query, token, out matchedBytes, out matched, pageSize), token);
            }
            catch (OperationCanceledException)
            {
                _searchDelay.Took(clock.ElapsedMilliseconds, finished: false);
                return;
            }
            catch (AggregateException ex) when (ex.Flatten().InnerExceptions.Any(error => error is System.Text.RegularExpressions.RegexMatchTimeoutException))
            {
                top = new List<int>();
                problem = TextFilter.TooSlow;
            }
            if (token.IsCancellationRequested || t != AppState.I.Tree)
            {
                _searchDelay.Took(clock.ElapsedMilliseconds, finished: false);
                return;
            }

            _ranked = top;
            _matched = matched;
            _pageOffset = 0;
            _readAll = top.Count == matched ? null : more => Collect(t, scope, kinds, dates, query, more, out _, out _, int.MaxValue);
            ShowPage();
            _columns.ContentChanged();
            BulkActions.IsEnabled = Pages.IsEnabled = !_searchDelay.IsEnabled;
            Hint.Visibility = matched == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (matched == 0)
            {
                HintTitle.Text = problem != null ? Words.Get("That pattern cannot be used") : t.LiveSession != null ? Words.Get("No matches yet") : Words.Get("No files found");
                HintText.Text = problem ?? (t.LiveSession != null ? "Matches appear as the scan finds them."
                    : t.Files[scope] == 0 ? "Choose another location to see its largest files." : "Try changing or clearing the filters above.");
            }
            ShowActiveFilters(kinds, age, search);
            Summary.Text = problem ?? $"{matched:N0} matching files ({Format.Bytes(matchedBytes)} in total)" +
                (Search.PatternNotice == null ? "" : " · " + Search.PatternNotice);
            _searchDelay.Took(clock.ElapsedMilliseconds);
#if TESTS
            _listedFor = search;
            ListsShown++;
#endif
        }

#if TESTS
        string _listedFor;
        /// <summary>For --typing-times: the list on show is the one for these words, and nothing more waits.</summary>
        internal bool ShowsResultsFor(string words) => !_searchDelay.IsEnabled && _listedFor == words.Trim();
        internal int ListsShown { get; private set; }
#endif

        static string TypeLabel(FileTree tree, int node, FileCategory kind)
        {
            if (kind != FileCategory.Other) return FileTypes.ShortName(kind);
            string extension = tree.GetExtension(node);
            return extension.Length > 0 ? "." + extension + " file" : "File";
        }

        // Largest files ranks by size first, then each page follows the clicked column.
        Func<CancellationToken, List<int>> AllMatches()
        {
            var tree = _tree;
            var ranked = _ranked;
            var read = _readAll;
            string key = _sort.Key;
            bool descending = _sort.Descending;
            if (descending && (key == "size" || key == "share")) return read ?? (_ => ranked);
            int size = _pageSize, offset = _pageOffset;
            var shown = _shown;
            return stop =>
            {
                var files = read == null ? ranked : read(stop);
                var ordered = new List<int>(files.Count);
                for (int start = 0; start < files.Count; start += size)
                {
                    stop.ThrowIfCancellationRequested();
                    if (start == offset)
                    {
                        ordered.AddRange(shown.Select(row => row.Node));
                        continue;
                    }
                    var page = Enumerable.Range(start, Math.Min(size, files.Count - start)).Select(i => files[i]);
                    ordered.AddRange(key switch
                    {
                        "name" => Order(page, tree.GetName, descending),
                        "type" => Order(page, n => TypeLabel(tree, n, FileTypes.Of(tree, n)), descending),
                        "age" => Order(page, n => tree.Modified[n], descending),
                        "folder" => Order(page, n => FileTree.FolderOf(tree.GetPath(n)), descending),
                        _ => Order(page, n => tree.MetricOf(n), descending)
                    });
                }
                return ordered;
            };
        }

        void ShowPage()
        {
            var t = _tree;
            int count = Math.Min(_pageSize, _ranked.Count - _pageOffset);
            var rows = new List<FileRow>(count);
            long largest = _ranked.Count > 0 ? Math.Max(1, t.MetricOf(_ranked[0])) : 1;
            for (int i = 0; i < count; i++)
            {
                int n = _ranked[_pageOffset + i];
                string path = t.GetPath(n);
                var c = FileTypes.Of(t, n);
                rows.Add(new FileRow
                {
                    Node = n,
                    Name = t.GetName(n),
                    SizeText = Format.Bytes(t.MetricOf(n)),
                    Proportion = t.MetricOf(n) / (double)largest,
                    // the same short names as the filter above ("Archives", "Programs", ...)
                    TypeText = TypeLabel(t, n, c),
                    AgeText = Settings.Current.LastChange(t.Modified[n]),
                    Folder = FileTree.FolderOf(path),
                    Category = c,
                    Bytes = t.MetricOf(n),
                    ModifiedTime = t.Modified[n],
                });
            }
            _shown = rows;
            if (!(_sort.Key == "size" && _sort.Descending)) ApplySort();   // the order the user clicked stays
            if (_shown == rows) List.ItemsSource = rows;
            Pages.Update(_pageOffset, _pageSize, _matched);
            BulkActions.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PageActions.Visibility = _matched > _pageSize ? Visibility.Visible : Visibility.Collapsed;
            UpdateBar();
        }

        void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBar();

        bool CurrentPage => _tree != null && _tree == AppState.I.Tree && _tree.Version == _version;

        void UpdateBar()
        {
            int picked = CurrentPage ? List.SelectedItems.Count : 0;
            Picked.Text = ListSelection.Status(picked, 0);
            if (picked > 0)
            {
                RenameBtn.Content = $"Rename {picked:N0} selected…";
                MoveBtn.Content = $"Move {picked:N0} selected…";
                ListSelection.UpdateButtons(picked, CopyBtn, OpenFolderBtn, ExploreBtn, DeleteBtn);
            }
            ListSelection.ShowActions(ResultActions, picked > 0);
        }

        /// <summary>One thread's share of <see cref="Collect"/>: its largest so far, and what it matched.</summary>
        sealed class Share
        {
            public readonly List<int> Top;
            public Share(int capacity) { Top = new List<int>(capacity); }
            public long Threshold, Bytes;
            public int Count;
            public System.Text.RegularExpressions.Regex Regex;
        }

        /// <summary>
        /// The largest files below <paramref name="scope"/> that pass the filters, and how many pass in all.  On all
        /// cores: each takes a stretch of the entries and keeps the largest it saw, and those are put together at the
        /// end (one thread going through an iterator took 68-75 ms for 2.4 million entries, at every change of the
        /// scope or a filter).  Files of the same size come in the order of the scan, whichever thread saw them.
        /// </summary>
        internal static List<int> Collect(FileTree t, int scope, int kinds, (long From, long Through) dates, NameSearch.Query query, CancellationToken ct,
            out long matchedBytes, out int matched, int limit = MaxRows)
        {
            if (t.Files[scope] == 0)
            {
                ct.ThrowIfCancellationRequested();
                matchedBytes = matched = 0;
                return new List<int>();
            }
            var metric = t.MetricArray;
            var flagsLo = t.Flags.LoBuf;
            var modified = t.Modified;
            var nameStart = t.NameStart;
            var nameLen = t.NameLen;
            const ushort SkipMask = (ushort)(NodeFlags.Directory | NodeFlags.Metadata | NodeFlags.LinkDuplicate);
            var namesArr = t.Names;
            var wideArr = t.WideNames;
            var names = new ByteLetters(namesArr);
            var wide = new CharLetters(wideArr);
            bool hasQuery = !query.IsEmpty;
            var memo = hasQuery ? query.MemoFor(t) : null;
            var selection = NameSearch.FolderScope.ForFolder(t, scope);
            var reach = selection == null && !t.AllReachable ? t.Reachable() : null;
            var below = selection?.Nodes;
            var bits = selection?.Bits;
            int n0 = below?.Length ?? t.Count;
            if (n0 == 0)
            {
                matchedBytes = matched = 0;
                return new List<int>();
            }
            var text = NameSearch.InputForRegex(t, query, n0, out var repeated, out var fastRegex, below, reach, bits);
            var regexRanks = NameSearch.RegexRanks(t, query, text, n0, out bool fresh);
            bool filterAge = dates.From != 0 || dates.Through != long.MaxValue;
            // One unsigned interval check catches timestamps below From as well as those above Through.
            ulong dateSpan = (ulong)(dates.Through - dates.From);
            bool compile = text?.Text != null && fresh && kinds == 0 && !filterAge && NameSearch.CompileForScan(query, n0);
            Comparison<int> larger = (a, b) => { int c = metric[b].CompareTo(metric[a]); return c != 0 ? c : a.CompareTo(b); };
            var previousNames = NameSearch.PreviousRegexNames(t, text, regexRanks, compile);
            bool eagerRegex = query.Regex != null && fastRegex == null && repeated == null;
            string simpleWord = hasQuery && !query.IsRegex && query.Problem == null && query.Extra == null &&
                query.Patterns.Length == 0 && query.Words.Length == 1 && query.Shifts != null ? query.Words[0] : null;
            byte[] simpleShifts = simpleWord != null ? query.Shifts : null;
            var shares = new List<Share>();
            long trimAt = 4L * limit;
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, n0, 1 << 15), new ParallelOptions { CancellationToken = ct },
                () => new Share((int)Math.Min(MaxRows * 4, trimAt)) { Regex = eagerRegex ? NameSearch.OwnRegex(query, compile) : null },
                (range, state, s) =>
                {
                    for (int k = range.Item1; k < range.Item2; k++)
                    {
                        int n = below != null ? below[k] : k;
                        if (reach != null && !reach[n] || bits != null && (bits[n >> 5] & (1u << n)) == 0) continue;
                        if (n == scope) continue;
                        if ((flagsLo[n] & SkipMask) != 0) continue;
                        if (filterAge && (ulong)(modified[n] - dates.From) > dateSpan) continue;
                        if (kinds != 0 && (kinds & KindBit(FileTypes.OfFile(namesArr, wideArr, nameStart[n], nameLen[n]))) == 0) continue;
                        if (simpleWord != null)
                        {
                            int ns = nameStart[n], nl = nameLen[n];
                            if ((ns >= 0 ? NameSearch.SkipIndexOf(names, ns, nl, simpleWord, simpleShifts)
                                         : NameSearch.SkipIndexOf(wide, ~ns, nl, simpleWord, simpleShifts)) < 0) continue;
                        }
                        else if (hasQuery && !NameSearch.MatchesFast(t, n, query, names, wide, metric, memo, text, compile, ref s.Regex, regexRanks, previousNames, repeated, fastRegex)) continue;
                        long m = metric[n];
                        s.Count++;
                        s.Bytes += m;
                        if (limit == 0 || m < s.Threshold) continue;
                        s.Top.Add(n);
                        if (s.Top.Count >= trimAt)
                        {
                            ParallelSort.KeepFirst(s.Top, limit, larger);
                            s.Threshold = metric[s.Top[s.Top.Count - 1]];
                        }
                    }
                    return s;
                },
                s =>
                {
                    ParallelSort.KeepFirst(s.Top, limit, larger);
                    lock (shares) shares.Add(s);
                });
            matchedBytes = 0;
            matched = 0;
            int kept = 0;
            foreach (var s in shares)
            {
                kept += s.Top.Count;
                matched += s.Count;
                matchedBytes += s.Bytes;
            }
            if (limit == int.MaxValue && kept >= ParallelSort.Min)
            {
                var all = new int[kept];
                int at = 0;
                foreach (var s in shares)
                {
                    s.Top.CopyTo(all, at);
                    at += s.Top.Count;
                }
                ParallelSort.Sort(all, larger);
                ct.ThrowIfCancellationRequested();
                return new List<int>(all);
            }
            var buf = new List<int>(kept);
            foreach (var s in shares) buf.AddRange(s.Top);
            ParallelSort.KeepFirst(buf, limit, larger);
            buf.Sort(larger);
            return buf;
        }

        /// <summary>The rows picked, in the order of the list (a numbered rename follows it), not the order clicked.</summary>
        List<int> PickedNodes()
        {
            if (List.SelectedItems.Count == 0) return new List<int>();
            var set = new HashSet<FileRow>(List.SelectedItems.Cast<FileRow>());
            return _shown.Where(set.Contains).Select(r => r.Node).ToList();
        }

        void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ListSelection.ItemAt(List, e)?.Content is FileRow r) Actions.ShowInExplore(r.Node);
        }


        void ShowInExplore_Click(object sender, RoutedEventArgs e)
        {
            if (List.SelectedItems.Count == 1 && List.SelectedItem is FileRow r) Actions.ShowInExplore(r.Node);
        }

        void OpenExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (List.SelectedItems.Count == 1 && List.SelectedItem is FileRow r) ShellOps.ShowInExplorer(AppState.I.Tree.GetPath(r.Node));
        }

        void CopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentPage && List.SelectedItems.Count > 0)
                Actions.CopyPath(string.Join(Environment.NewLine, PickedNodes().Select(_tree.GetPath)));
        }

        void Rename_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentPage && List.SelectedItems.Count > 0) _main.RenameFiles(_tree, PickedNodes());
        }

        void Move_Click(object sender, RoutedEventArgs e) => Move();

        void Move()
        {
            if (CurrentPage && List.SelectedItems.Count > 0) _main.MoveFiles(_tree, PickedNodes());
        }

        /// <summary>To the Recycle Bin, or for good: the button offers both (Del and Shift+Del do the same).</summary>
        void Delete_Click(object sender, RoutedEventArgs e)
        {
            var nodes = PickedNodes();
            if (nodes.Count == 0) return;
            var displayedTree = _tree;
            Actions.DeleteMenu(DeleteBtn, nodes.Count, () => Actions.Recycle(_main, displayedTree, nodes), () => Actions.DeletePermanently(_main, displayedTree, nodes), () => _main.ReviewDeletion(displayedTree, nodes));
        }
    }
#if TESTS
    public partial class LargestFilesView : IRenderPrep { }
#endif
}
