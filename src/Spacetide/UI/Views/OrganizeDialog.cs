using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Move and sort files - two questions, then a preview of every change:
    /// <list type="number">
    /// <item>Which files: the ones a search found, the ones selected in a list, or the files of a folder (its own, or
    /// with its sub folders, all or only some, such as *.jpg).</item>
    /// <item>Where they go: where they are, or another folder (another drive too) - and sorted into sub folders by
    /// kind, year, year and month, or a template.</item>
    /// </list>
    /// Apply carries out exactly the list shown; Undo puts it back (later too, from Settings).  The choices are kept
    /// for the next time in this session.  See <see cref="Organizer"/> and <see cref="OrganizeRun"/>.  New names are
    /// the Rename page's job (RenameView), and only its: the files keep their names here.
    /// </summary>
    sealed class OrganizeDialog
    {
        /// <summary>What the dialog was opened for: files to put elsewhere, or a folder to sort.</summary>
        public enum Intent { Move, Folder }

        enum From { Found, Selected, Folder }

        sealed class Row
        {
            public string State { get; set; }
            public Brush StateBrush { get; set; }
            public string ProtectionReason { get; set; }
            public string Name { get; set; }
            public string Folder { get; set; }
            public Brush FolderBrush { get; set; }
            public string Tip { get; set; }
            public string SizeText { get; set; }
            public long Bytes;      // what the Size column sorts by
            public int Order;       // the order the preview starts in: what needs a look first
        }

        // the choices of the last run, kept for the next time the dialog is opened (this session)
        static string _lastDestination = "", _lastSort = "kind", _lastCustom = @"{date:yyyy}\{kind}";
        static bool _lastKeepFolders, _lastSubfolders;
        static ClashMode _lastClash = ClashMode.AddNumber;

        const int MostFiles = 50000;

        readonly MainWindow _main;
        readonly string _page;
        bool _inBackground;
        readonly Window _w;
        readonly List<Source> _selected;
        List<Source> _found;
        readonly string _foundLabel, _context;
        // opened from Search: the search itself, which can be changed here (null: a fixed list, such as Largest files')
        string _query;
        bool _queryRegex, _folderRegex;
        SearchBox _queryBox, _folderBox;
        string _searchNote = "";
        TextBlock _searchStatus;
        int _searchVersion;
        readonly TypingPace _searchDebounce;
        readonly Func<string, string> _protected;
        From _from;

        // the folder, when the files are a folder's
        string _folder = "";
        bool _subfolders = _lastSubfolders;
        string _filter = "";
        List<Source> _folderFiles = new List<Source>();
        string _folderNote = "";
        int _listVersion;
        CancellationTokenSource _listing;

        // place
        bool _elsewhere;
        string _destination = _lastDestination, _sortBy, _custom = _lastCustom;
        bool _keepFolders = _lastKeepFolders;
        ClashMode _clash = _lastClash;
        int _takenNames;   // of the plan on show: names that were taken (numbered, left out or not done)

        readonly Border _card;
        readonly FrameworkElement _shell;   // the card with its shadow behind it
        readonly StackPanel _options = new StackPanel();
        readonly ListView _list = new ListView();
        readonly TextBlock _summary, _problem;
        readonly StackPanel _footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        readonly TypingPace _debounce;
        readonly TypingPace _folderDebounce;
        Plan _plan;
        HeaderSort _sort;
        List<Row> _rows = new List<Row>();
        int _version;
        // the choices the plan on show was worked out for: the button runs it only while they are still the ones chosen
        int _planVersion = -1;
        Button _apply;
        bool _busy, _refreshed, _done;
        string _lastLog;
        CancellationTokenSource _cts;
        TextBlock _folderStatus;

        public bool Changed { get; private set; }

        /// <summary>Opens the dialog for files found or selected; afterwards, when anything changed, the scan is brought up to date.</summary>
        /// <param name="query">From Search: what was searched for - the dialog shows it in a box of its own, where it
        /// can be changed (the files found follow); <paramref name="found"/> may then be null (too many to pass).</param>
        public static void Show(MainWindow main, Intent intent, IList<Source> selected, IList<Source> found, string foundLabel, string context, string query = null)
        {
            var picked = selected?.Where(s => !s.Folder).ToList() ?? new List<Source>();
            var every = found?.Where(s => !s.Folder).ToList();
            var d = new OrganizeDialog(main, intent, picked, every, foundLabel, context, null, query);
            Dialogs.ShowModal(d._w);
        }

        /// <summary>Opens the dialog for the files of a folder; with no folder given, asks for one first.</summary>
        public static async void ShowFolder(MainWindow main, string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                folder = await ScanSetDialog.AskAsync(main, null, LocationUse.Organize);
                if (string.IsNullOrEmpty(folder)) return;
            }
            var d = new OrganizeDialog(main, Intent.Folder, new List<Source>(), null, null, null, folder);
            Dialogs.ShowModal(d._w);
        }

        /// <summary>A file of the scan, as the organize tools see it.</summary>
        public static Source FromNode(FileTree t, int n) => new Source
        {
            Path = t.GetPath(n),
            Size = t.Size[n],
            Modified = t.Modified[n],
            FileId = t.IdentityOf(n),
            Kind = FileTypes.Of(t, n),
            CloudOnly = t.Has(n, NodeFlags.Offline),
            Reparse = t.Has(n, NodeFlags.Reparse),
            HiddenSystem = t.Has(n, NodeFlags.Hidden) && t.Has(n, NodeFlags.System),
            Folder = t.IsDir(n),
            Node = n,
        };

        OrganizeDialog(MainWindow main, Intent intent, List<Source> selected, List<Source> found, string foundLabel, string context, string folder, string query = null)
        {
            _main = main;
            _page = main.CurrentPage;
            _selected = selected;
            _found = found;
            _foundLabel = query != null ? "Found by a search" : foundLabel;
            _context = context;
            _query = query;
            if (_query != null) _queryRegex = Patterns.Unwrap(ref _query);
            _from = folder != null ? From.Folder : selected.Count > 0 ? From.Selected : query != null || (found != null && found.Count > 0) ? From.Found : From.Folder;
            if (query != null && found != null) _searchNote = FoundNote(found.Count, found.Count);
            _folder = folder ?? "";
            // the part the dialog was opened for starts open: Move with another folder to choose, a folder sorted into
            // sub folders by kind (the commonest tidy-up, or the sorting chosen last time)
            _elsewhere = intent == Intent.Move;
            _sortBy = intent == Intent.Folder ? _lastSort : "none";
            var apps = AppState.I.Apps.All.Where(a => !string.IsNullOrEmpty(a.DiskFolder)).Select(a => (a.DiskFolder, a.Name)).ToList();
            _protected = p => Safety.CannotOrganize(p, apps);

            _w = Dialogs.NewWindow(main, "Move and sort files");
            double scale = MainWindow.UiScale;
            double w = Math.Max(820, Math.Min(1080, main.ActualWidth / scale - 60));
            double h = Math.Max(600, Math.Min(780, main.ActualHeight / scale - 40));

            var grid = new Grid();
            foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                grid.RowDefinitions.Add(new RowDefinition { Height = height });

            grid.Children.Add(Dialogs.Header("Move and sort files", () => { if (!_busy) _w.Close(); }));

            // the three questions; scrolls when the window is small and every part is open
            var scroll = new ScrollViewer
            {
                Content = _options,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = h * 0.55,
                Margin = V.Space(top: 6, bottom: 12),
            };
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            // the preview: fixed in height (the card's), so even thousands of rows scroll smoothly
            var view = new GridView();
            GridViewColumn state = StateColumn(), name = Column("Name", "Name", 330, null),
                           goes = Column("Goes to", "Folder", 450, "FolderBrush"), size = Column("Size", "SizeText", 78, null, right: true);
            foreach (var column in new[] { state, name, goes, size }) view.Columns.Add(column);
            _list.View = view;
            var columns = new GridColumns(_list, "organize")
                .Add(state, "state").Add(name, "name")
                .Add(goes, "folder", min: 120).Add(size, "size");
            // a click on a header sorts the preview by it, as on the pages (the first column: what needs a look first)
            _sort = new HeaderSort(_list, (key, descending) => ShowRows())
                .Column(state, "state", descendingFirst: false)
                .Column(name, "name", descendingFirst: false)
                .Column(goes, "folder", descendingFirst: false)
                .Column(size, "size", descendingFirst: true);
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
            var listCard = new Border { Style = V.StyleOf("Card"), Padding = new Thickness(0), Child = _list };
            Grid.SetRow(listCard, 2);
            grid.Children.Add(listCard);
            var loadingBar = Loading.BarFor(_w);
            loadingBar.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(loadingBar, 2);
            grid.Children.Add(loadingBar);

            var bottom = new Grid { MinHeight = 36, Margin = V.Space(top: 10) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition());
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var messages = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 2, right: 12) };
            _summary = V.Text("", "Sub");
            _summary.SetBinding(ToolTipService.ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _summary });
            messages.Children.Add(_summary);
            _problem = V.Text("", "Caption");
            _problem.Foreground = V.Res("DangerText");
            _problem.TextWrapping = TextWrapping.Wrap;
            messages.Children.Add(_problem);
            bottom.Children.Add(messages);
            _footer.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_footer, 1);
            bottom.Children.Add(_footer);
            Grid.SetRow(bottom, 3);
            grid.Children.Add(bottom);

            _card = new LayoutBorder(14)
            {
                Background = V.Res("CardBg"),
                BorderBrush = V.Res("BorderBrush"),
                BorderThickness = new Thickness(1),
                Padding = V.Space(24, 16, 16, 20),
                Margin = new Thickness(18),
                Width = w,
                Height = h,
                LayoutTransform = new ScaleTransform(scale, scale),
                Child = grid,
            };
            _shell = Dialogs.Shadowed(_card);
            _w.Content = _shell;
            _w.KeyDown += (s, e) => { if (e.Key == Key.Escape && !_busy) _w.Close(); };
            _w.Closing += (s, e) => { if (_busy) e.Cancel = true; };
            _w.Closed += (s, e) =>
            {
                columns.Detach();
                _folderDebounce.Stop();
                _listing?.Cancel();
                ++_listVersion;
                if (Changed && !main.IsClosed) main.RefreshAfterFileChanges();
            };
            _debounce = new TypingPace(180, Replan);
            _folderDebounce = new TypingPace(350, ListFolder);
            _searchDebounce = new TypingPace(250, Search);
            BuildOptions();
            ShowFooter(result: false);
            if (_from == From.Folder) ListFolder();
            else if (_query != null && _found == null) Search();   // too many to pass along: the box says so
            else Replan();
        }

        List<Source> Current => _from == From.Folder ? _folderFiles : _from == From.Selected ? _selected : _found ?? new List<Source>();

        // ------------------------------------------------------------------ the search, changed here

        static string FoundNote(int files, int total) =>
            total > MostFiles ? $"{total:N0} files have a name like that - more than {MostFiles:N0} at a time: add a few letters"
            : files == 0 ? "No file of the scan has a name like that."
            : $"{files:N0} {(files == 1 ? "file" : "files")} in {AppState.I.Tree?.RootPath}. Search by name or pattern (for example, *.jpg).";

        /// <summary>The files of the scan whose names match the search box, as the Search page finds them (files only).</summary>
        async void Search()
        {
            if (_query == null) return;
            int version = ++_searchVersion;
            var t = AppState.I.Tree;
            var q = _queryBox?.ReadQuery() ?? new NameSearch.Query(_query, _queryRegex);
            if (t == null || q.IsEmpty || q.Problem != null)
            {
                _found = new List<Source>();
                SetSearchNote(q.Problem != null ? q.Problem : t == null ? "Scan a drive or folder to search its files." : "Type part of a name, or a pattern such as *.jpg.");
                Replan();
                return;
            }
            using var loading = Loading.Begin(_w, "Searching file names");
            SetSearchNote("Searching...");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<Source> files;
            int total = 0;
            try
            {
                files = await Task.Run(() =>
                {
                    var hits = NameSearch.Find(t, q, NameSearch.Kind.Files, MostFiles + 1, out int all, CancellationToken.None);
                    total = all;
                    return hits.Count > MostFiles ? new List<Source>() : hits.Select(n => FromNode(t, n)).ToList();
                });
            }
            catch (Exception ex)
            {
                if (version == _searchVersion) SetSearchNote("Could not search: " + ex.Message);
                return;
            }
            _searchDebounce.Took(clock.ElapsedMilliseconds, finished: version == _searchVersion);
            if (version != _searchVersion) return;
            _found = files;
            _refreshed = false;
            SetSearchNote(FoundNote(files.Count, total));
            Replan();
        }

        void SetSearchNote(string text)
        {
            _searchNote = text;
            if (_searchStatus != null) _searchStatus.Text = text;
        }

        // ------------------------------------------------------------------ the questions

        void BuildOptions()
        {
            _options.Children.Clear();
            BuildFiles();
            BuildPlace();
            // (how a taken name is settled is asked beside the button, when one is taken: ShowFooter)
        }

        void BuildFiles()
        {
            var choices = new List<(string, From)>();
            if (_query != null || (_found != null && _found.Count > 0)) choices.Add((_foundLabel, From.Found));
            if (_selected.Count > 0) choices.Add(($"Selected in the list ({_selected.Count:N0})", From.Selected));
            choices.Add(("Folders and drives", From.Folder));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (choices.Count > 1)
                row.Children.Add(V.Segments("organize-from", _from, v =>
                {
                    _listing?.Cancel();
                    ++_listVersion;
                    _from = v;
                    _refreshed = false;
                    BuildOptions();
                    if (v == From.Folder) ListFolder();
                    else Replan();
                }, choices.ToArray()));
            if (!string.IsNullOrEmpty(_context) && _from != From.Folder && !(_query != null && _from == From.Found))
            {
                var ctx = V.Text(_context, "Caption");
                ctx.VerticalAlignment = VerticalAlignment.Center;
                ctx.Margin = new Thickness(choices.Count > 1 ? 12 : 0, 0, 0, 0);
                row.Children.Add(ctx);
            }
            if (row.Children.Count > 0) _options.Children.Add(Field("Which files", row, section: true));
            if (_query != null && _from == From.Found)
            {
                // the search, to change here: the files found and the preview follow as you type
                var box = _queryBox = new SearchBox { Text = _query, RegexEnabled = _queryRegex, Width = 340, HorizontalAlignment = HorizontalAlignment.Left, Tag = "A name, or a pattern such as *.jpg" };
                if (_queryRegex) box.ReadQuery();
                box.FilterChanged += (s, e) =>
                {
                    _query = box.Text;
                    _queryRegex = box.RegexEnabled;
                    ++_searchVersion;
                    ++_version;
                    _found = new List<Source>();
                    ShowPlan(null);
                    _searchDebounce.Stop();
                    if (box.InvalidQuery) Search();
                    else _searchDebounce.Start();
                };
                _searchStatus = V.Text(_searchNote, "Caption");
                _options.Children.Add(Field("Search for", box, _searchStatus));
            }
            if (_from != From.Folder) return;

            var where = new LocationButton();
            where.SetTarget(_folder);
            where.Click += async (s, e) =>
            {
                string target = await ScanSetDialog.AskAsync(_w, _folder, LocationUse.Organize);
                if (target == null) return;
                _folder = target;
                where.SetTarget(target);
                ListFolder();
            };
            _options.Children.Add(Field(row.Children.Count > 0 ? "Locations" : "Which files", where, section: row.Children.Count == 0));

            var which = new StackPanel { Orientation = Orientation.Horizontal };
            which.Children.Add(V.Segments("organize-depth", _subfolders, v =>
            {
                _subfolders = v;
                ListFolder();
            }, ("Top-level files", false), ("Include subfolders", true)));
            var only = V.Text("Name filter", "Sub");
            only.VerticalAlignment = VerticalAlignment.Center;
            only.Margin = V.Space(left: 16, right: 8);
            which.Children.Add(only);
            var filter = _folderBox = new SearchBox { Text = _filter, RegexEnabled = _folderRegex, Width = 190, Tag = "Name or *.jpg" };
            filter.FilterChanged += (s, e) =>
            {
                _filter = filter.Text;
                _folderRegex = filter.RegexEnabled;
                ++_listVersion;
                ++_version;
                _listing?.Cancel();
                _folderFiles = new List<Source>();
                ShowPlan(null);
                _folderDebounce.Stop();
                if (filter.InvalidQuery) ListFolder();
                else _folderDebounce.Start();
            };
            filter.ToolTip = "Leave blank to include every name. Turn on .* to match a regular expression.";
            which.Children.Add(filter);
            _folderStatus = V.Text(_folderNote, "Caption");
            _options.Children.Add(Field("Files", which, _folderStatus));
        }

        void BuildPlace()
        {
            var to = new StackPanel { Orientation = Orientation.Horizontal };
            to.Children.Add(V.Segments("organize-where", _elsewhere, v =>
            {
                _elsewhere = v;
                BuildOptions();
                Replan();
            }, ("Current folders", false), ("Another folder", true)));
            _options.Children.Add(Field("Destination", to, section: true));
            if (_elsewhere)
            {
                var dest = new StackPanel { Orientation = Orientation.Horizontal };
                var box = Box(_destination, 340, t => _destination = t);
                EndShown(box);
                dest.Children.Add(box);
                var choose = V.Button("Choose...", (s, e) =>
                {
                    string p = FolderPicker.Pick(_w, "Choose a destination folder");
                    if (!string.IsNullOrEmpty(p)) box.Text = p;
                });
                choose.Margin = V.Space(left: 8);
                dest.Children.Add(choose);
                var keep = new CheckBox { Content = "Keep folder structure", IsChecked = _keepFolders, Margin = V.Space(left: 14), VerticalAlignment = VerticalAlignment.Center,
                                          ToolTip = "Keep the folder structure below the files' common parent." };
                keep.Click += (s, e) => { _keepFolders = keep.IsChecked == true; Replan(); };
                dest.Children.Add(keep);
                _options.Children.Add(Field("Folder", dest, V.Text("For moves to another drive, SpaceTide verifies each copy before deleting the original.", "Caption")));
            }
            var sort = new StackPanel { Orientation = Orientation.Horizontal };
            var kindHint = V.Text("Creates folders such as Images, Video and Documents.", "Caption");
            kindHint.Visibility = _sortBy == "kind" ? Visibility.Visible : Visibility.Collapsed;
            TextBox custom = null;
            sort.Children.Add(V.Segments("organize-sort", _sortBy, v =>
            {
                _sortBy = v;
                kindHint.Visibility = v == "kind" ? Visibility.Visible : Visibility.Collapsed;
                custom.Visibility = v == "custom" ? Visibility.Visible : Visibility.Collapsed;
                Replan();
            }, ("No subfolders", "none"), ("By kind", "kind"), ("By year", "year"), ("By year and month", "month"), ("Custom", "custom")));
            custom = Box(_custom, 220, t => _custom = t);
            custom.Margin = V.Space(left: 12);
            custom.ToolTip = @"Folders from placeholders, such as {kind}\{date:yyyy} or Photos\{date:yyyy-MM}";
            custom.Visibility = _sortBy == "custom" ? Visibility.Visible : Visibility.Collapsed;
            sort.Children.Add(custom);
            _options.Children.Add(Field("Sort into", sort, kindHint));
        }

        MoveRule MoveRuleNow() => !_elsewhere && _sortBy == "none" ? null : new MoveRule
        {
            Destination = _elsewhere ? _destination : "",
            KeepStructure = _elsewhere && _keepFolders,
            Subfolders = _sortBy == "kind" ? "{kind}" : _sortBy == "year" ? "{date:yyyy}" : _sortBy == "month" ? @"{date:yyyy}\{date:MM}" : _sortBy == "custom" ? _custom : "",
        };

        /// <summary>A long path shows its end - the folder's own name - not the drive and the first folders.</summary>
        static void EndShown(TextBox b)
        {
            b.Loaded += (s, e) => { if (!b.IsKeyboardFocused) b.ScrollToHorizontalOffset(double.MaxValue); };
            b.TextChanged += (s, e) => { if (!b.IsKeyboardFocused) b.Dispatcher.BeginInvoke(new Action(() => b.ScrollToHorizontalOffset(double.MaxValue)), DispatcherPriority.Loaded); };
        }

        TextBox Box(string text, double width, Action<string> set, bool debounce = true)
        {
            var b = new TextBox { Text = text ?? "", Width = width, MinHeight = 32, Padding = V.Space(left: 8, right: 8), VerticalContentAlignment = VerticalAlignment.Center };
            b.TextChanged += (s, e) =>
            {
                set(b.Text);
                if (!debounce) return;
                PlanOutdated();
                _debounce.Stop();
                _debounce.Start();
            };
            return b;
        }

        /// <summary>A labelled row: the label level with the middle of the first line beside it (32 px high: boxes, buttons
        /// and choices all are), and a note under the row when there is one.</summary>
        FrameworkElement Field(string label, FrameworkElement content, TextBlock note = null, bool section = false)
        {
            // a section (which files, their names, where they go) starts with its name in bold, a little apart from
            // the one before; the rows under it are labelled small
            var g = new Grid { Margin = new Thickness(0, section ? (_options.Children.Count == 0 ? 2 : 18) : 8, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var l = V.Text(label, section ? "H3" : "Label");
            l.VerticalAlignment = VerticalAlignment.Top;
            l.Margin = new Thickness(0, section ? 6 : 9, 8, 0);
            g.Children.Add(l);
            var right = new StackPanel();
            content.MinHeight = Math.Max(content.MinHeight, 32);
            right.Children.Add(content);
            if (note != null)
            {
                note.Margin = V.Space(top: 4);
                note.TextWrapping = TextWrapping.Wrap;
                right.Children.Add(note);
            }
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        }

        static GridViewColumn StateColumn()
        {
            var cell = new FrameworkElementFactory(typeof(Grid));
            cell.AppendChild(TextCell(nameof(Row.State), nameof(Row.StateBrush)));
            var shield = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            shield.SetValue(FrameworkElement.StyleProperty, V.StyleOf("ProtectionShield"));
            shield.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            cell.AppendChild(shield);
            return new GridViewColumn { Header = "", Width = 110, CellTemplate = new DataTemplate { VisualTree = cell } };
        }

        static GridViewColumn Column(string header, string text, double width, string brush, bool right = false) =>
            new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = TextCell(text, brush, right) } };

        static FrameworkElementFactory TextCell(string text, string brush, bool right = false)
        {
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(text));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (brush != null) tb.SetBinding(TextBlock.ForegroundProperty, new Binding(brush));
            if (right) tb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            tb.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Tip"));
            return tb;
        }

        // ------------------------------------------------------------------ the folder's files

        async void ListFolder()
        {
            if (_from != From.Folder) return;
            _listing?.Cancel();
            int version = ++_listVersion;
            string folder = (_folder ?? "").Trim().Trim('"');
            bool deep = _subfolders;
            string filter = _filter;
            var query = _folderBox.ReadQuery();
            _folderFiles = new List<Source>();
            ++_version;
            ShowPlan(null);
            if (query.Problem != null) { SetFolderNote(query.Problem); return; }
            if (folder.Length == 0)
            {
                SetFolderNote("Choose source folders or drives.");
                return;
            }
            using var loading = Loading.Begin(_w, "Listing source files");
            using var listing = new CancellationTokenSource();
            _listing = listing;
            SetFolderNote("Listing files...");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<Source> files;
            bool more;
            try
            {
                var r = await Task.Run(() =>
                {
                    var roots = ScanSet.Parts(folder);
                    if (roots.Any(p => !Path.IsPathRooted(p) || !Directory.Exists(p)))
                        return (l: (List<Source>)null, m: false);
                    var l = Organizer.FilesIn(roots, deep, query, MostFiles, out bool m, listing.Token);
                    return (l, m);
                });
                files = r.l;
                more = r.m;
            }
            catch (Exception ex)
            {
                if (version == _listVersion) SetFolderNote("Could not list it: " + ex.Message);
                return;
            }
            finally { if (_listing == listing) _listing = null; }
            _folderDebounce.Took(clock.ElapsedMilliseconds, finished: version == _listVersion);
            if (version != _listVersion) return;
            if (files == null)
            {
                SetFolderNote("A selected folder is unavailable. Choose the locations again.");
                ShowPlan(null);
                return;
            }
            _folderFiles = files;
            _refreshed = true;   // read from the disk just now
            SetFolderNote(files.Count == 0 ? (filter.Trim().Length > 0 ? "No files match this name filter." : "No files found" + (deep ? "." : ". Try including subfolders.")) :
                          $"{files.Count:N0} {(files.Count == 1 ? "file" : "files")}" + (more ? $" - the first {MostFiles:N0}; narrow it down with the filter" : ""));
            Replan();
        }

        void SetFolderNote(string text)
        {
            _folderNote = text;
            if (_folderStatus != null) _folderStatus.Text = text;
        }

        // ------------------------------------------------------------------ the plan and its preview

        /// <summary>What is chosen changed: the plan on show is of the choices before, and its button waits for the new one.</summary>
        int PlanOutdated()
        {
            if (_apply != null) _apply.IsEnabled = false;
            return ++_version;
        }

        async void Replan()
        {
            if (_busy || _done) return;
            int version = PlanOutdated();
            var sources = Current;
            var move = MoveRuleNow() ?? new MoveRule();   // nothing chosen yet: every file stays where it is
            var clash = _clash;
            var world = Organizer.World.Real(_protected);
            bool refresh = !_refreshed;
            if (sources.Count == 0)
            {
                ShowPlan(null);
                return;
            }
            using var loading = Loading.Begin(_w, "Checking proposed moves");
            _summary.Text = "Preparing the preview…";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Plan plan;
            try
            {
                plan = await Task.Run(() =>
                {
                    // once: the sizes and dates as they are now, not as at the scan (Apply checks against these)
                    if (refresh) Organizer.Refresh(sources);
                    return Organizer.Move(sources, move, clash, world);
                });
            }
            catch (Exception ex)
            {
                if (version == _version) _summary.Text = "Could not prepare the preview: " + ex.Message;
                return;
            }
            if (version != _version || _busy || _done)
            {
                _debounce.Took(clock.ElapsedMilliseconds, finished: false);
                return;
            }
            _refreshed = true;
            ShowPlan(plan);
            _debounce.Took(clock.ElapsedMilliseconds);
        }

        void ShowPlan(Plan plan)
        {
            _plan = plan;
            _planVersion = _version;
            if (plan == null)
            {
                _rows = new List<Row>();
                _list.ItemsSource = null;
                _summary.Text = _from == From.Folder ? "Choose source locations to preview each file and its destination." : "No files to move or sort.";
                _problem.Text = "";
                _takenNames = 0;
                ShowFooter(result: false);
                return;
            }
            // what will not be done first (it needs a look), then the changes by where they go, then what stays as it is
            int Rank(Step s) => s.Status == StepStatus.Ready || s.Status == StepStatus.Done ? 1 : s.Status == StepStatus.Unchanged ? 2 : 0;
            _rows = plan.Steps.OrderBy(Rank).ThenBy(s => Rank(s) == 1 ? s.To : "", StringComparer.OrdinalIgnoreCase).Select(RowOf).ToList();
            ShowRows();
            int ready = plan.Ready, numbered = plan.Steps.Count(s => s.Status == StepStatus.Ready && s.Numbered);
            int unchanged = plan.Count(StepStatus.Unchanged), clash = plan.Count(StepStatus.Clash), invalid = plan.Count(StepStatus.Invalid);
            int prot = plan.Count(StepStatus.Protected), skipped = plan.Count(StepStatus.Skipped);
            _takenNames = numbered + clash + skipped;
            bool needsDestination = _elsewhere && string.IsNullOrWhiteSpace(_destination);
            var parts = new List<string>();
            if (ready == 0)
                parts.Add(needsDestination ? "Choose a destination folder"
                          : MoveRuleNow() == null ? "Choose a destination folder or a way to group files into subfolders" : "Nothing would change");
            else parts.Add(ready == 1 ? "1 file moves" : $"{ready:N0} files move");
            if (numbered > 0) parts.Add($"{numbered:N0} numbered to avoid name conflicts");
            if (unchanged > 0 && !needsDestination) parts.Add($"{unchanged:N0} unchanged");
            if (clash + invalid > 0) parts.Add($"{clash + invalid:N0} cannot be moved");
            if (prot > 0) parts.Add($"{prot:N0} protected");
            if (skipped > 0) parts.Add($"{skipped:N0} skipped");
            long cross = plan.CrossDriveBytes;
            _summary.Text = string.Join(", ", parts) + (cross > 0
                ? $". SpaceTide will copy {Format.Bytes(cross)} to another drive and verify each file before deleting the original."
                : ".");
            _problem.Text = plan.Problem ?? "";
            ShowFooter(result: false);
        }

        /// <summary>The rows in the order of the header clicked, or as the preview orders them.</summary>
        void ShowRows()
        {
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Order == 0) _rows[i].Order = i + 1;
            bool d = _sort.Descending;
            IEnumerable<Row> rows = _rows;
            switch (_sort.Key)
            {
                case "name": rows = ByText(r => r.Name, Organizer.LogicalComparer.Instance, d); break;
                case "folder": rows = ByText(r => r.Folder, StringComparer.CurrentCultureIgnoreCase, d); break;
                case "size": rows = d ? rows.OrderByDescending(r => r.Bytes) : rows.OrderBy(r => r.Bytes); break;
                case "state": rows = d ? rows.OrderByDescending(r => r.Order) : rows.OrderBy(r => r.Order); break;
            }
            _list.ItemsSource = rows.ToList();
        }

        /// <summary>The rows by a text, as OrderBy and OrderByDescending give them (equal texts keep their order) - each
        /// comparison is a call into Windows, so a long list is sorted on all cores.</summary>
        List<Row> ByText(Func<Row, string> text, IComparer<string> by, bool descending)
        {
            var keys = new string[_rows.Count];
            var order = new int[_rows.Count];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = text(_rows[i]);
                order[i] = i;
            }
            ParallelSort.Sort(keys, order, descending ? Comparer<string>.Create((a, b) => by.Compare(b, a)) : by);
            var sorted = new List<Row>(order.Length);
            foreach (int i in order) sorted.Add(_rows[i]);
            return sorted;
        }

        Row RowOf(Step s)
        {
            Brush text = V.Res("Text"), muted = V.Res("Muted");
            bool moved = s.To.Length > 0 && !string.Equals(Path.GetDirectoryName(s.To), s.From.Dir, StringComparison.OrdinalIgnoreCase);
            string state;
            Brush brush;
            switch (s.Status)
            {
                case StepStatus.Ready:
                    state = s.CrossDrive ? "to other drive" : s.Numbered ? "number added" : "move";
                    brush = V.Res("Accent2");
                    break;
                case StepStatus.Done: state = "done"; brush = V.Res("Success"); break;
                case StepStatus.Unchanged: state = "no change"; brush = muted; break;
                case StepStatus.Failed: state = "not done"; brush = V.Res("DangerText"); break;
                case StepStatus.Protected: state = null; brush = V.Res("Warning"); break;
                case StepStatus.Skipped: state = "skipped"; brush = muted; break;
                case StepStatus.Clash: state = "name taken"; brush = V.Res("Warning"); break;
                default: state = "not valid"; brush = V.Res("DangerText"); break;
            }
            var row = new Row
            {
                State = state,
                StateBrush = brush,
                ProtectionReason = s.Status == StepStatus.Protected ? (s.Note.Length > 0 ? s.Note : "Protected from moving") : null,
                Name = s.From.Name,
                // the name stays - unless it was taken where the file goes: then with the number it gets there
                Folder = !moved ? "stays where it is" : ShortFolder(s.From.Dir, Path.GetDirectoryName(s.To)) + (s.Numbered ? "  as " + Path.GetFileName(s.To) : ""),
                FolderBrush = moved ? text : muted,
                Tip = s.From.Path + (s.To.Length > 0 ? "\n→ " + s.To : "") + (s.Note.Length > 0 ? "\n" + s.Note : ""),
                SizeText = Format.Bytes(s.From.Size),
                Bytes = s.From.Size,
            };
            // a file that will not be done: why, in place of where it would go
            if (s.Status != StepStatus.Ready && s.Status != StepStatus.Done && s.Status != StepStatus.Unchanged && s.Note.Length > 0)
            {
                row.Folder = s.Note;
                row.FolderBrush = brush;
            }
            else if (s.Status == StepStatus.Done && s.Note.Length > 0) row.Folder += "  (" + s.Note + ")";
            return row;
        }

        /// <summary>
        /// Where a file goes, by the part that differs: sorted where it is, "Holiday photos\Images" (its folder's name
        /// and the new sub folder); put elsewhere, from the chosen folder on.  A whole path would be cut off at the end,
        /// just where the new folder is (the tooltip has it in full).
        /// </summary>
        string ShortFolder(string from, string to)
        {
            string Under(string root)
            {
                root = (root ?? "").TrimEnd('\\');
                if (root.Length == 0 || !to.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
                string name = Path.GetFileName(root);
                return (name.Length > 0 ? name : root) + to.Substring(root.Length);
            }
            string dest = _elsewhere ? (_destination ?? "").Trim().Trim('"') : "";
            return Under(from) ?? (dest.Length > 3 ? Under(dest) : null) ?? to;
        }

        // ------------------------------------------------------------------ doing it, and undoing it

        /// <summary>The bottom row holds only what acts: the run, and afterwards Undo.  Closing is the x at the top (or Esc).</summary>
        void ShowFooter(bool result)
        {
            _problem.Visibility = string.IsNullOrEmpty(_problem.Text) ? Visibility.Collapsed : Visibility.Visible;
            _summary.TextWrapping = _busy ? TextWrapping.NoWrap : TextWrapping.Wrap;
            _summary.TextTrimming = _busy ? TextTrimming.CharacterEllipsis : TextTrimming.None;
            _footer.Children.Clear();
            _apply = null;
            if (_busy)
            {
                var background = V.Button("Continue in background", (s, e) => { _inBackground = true; _w.Hide(); }, "Ghost");
                background.Margin = V.Space(right: 10);
                _footer.Children.Add(background);
                var stop = V.Button("Stop", (s, e) => _cts?.Cancel());
                stop.MinWidth = 90;
                _footer.Children.Add(stop);
                return;
            }
            if (result)
            {
                // after a run: Done is the main button (closing is the expected next step), Undo beside it - never
                // the only button, which someone wanting to close would click and so put everything back
                if (_lastLog != null)
                {
                    var undo = V.Button("Undo", (s, e) => UndoLast());
                    undo.MinWidth = 90;
                    undo.Margin = V.Space(right: 10);
                    undo.ToolTip = "Restore the original locations. You can also undo later in Settings.";
                    _footer.Children.Add(undo);
                }
                var done = V.Button("Done", (s, e) => _w.Close(), "Primary");
                done.MinWidth = 110;
                done.IsDefault = true;
                _footer.Children.Add(done);
                return;
            }
            var plan = _plan;
            int n = plan?.Ready ?? 0;
            // the button says what it will do, also while there is nothing to do yet
            string verb = _elsewhere ? "Move" : "Sort";
            string label = n == 0 ? verb + " files"
                         : verb + " " + n.ToString("N0") + (n == 1 ? " file" : " files") +
                           (!_elsewhere ? " into folders" : "") +
                           (plan.CrossDriveBytes > 0 ? " (" + Format.Bytes(plan.CrossDriveBytes) + ")" : "");
            // How a taken name is settled is asked when one is taken - here, beside the button, in the words of the
            // Rename page - and stays on show once it is set to leave such files out.  (It was the dialog's last
            // question for every move, though in most no name is taken.)
            if (_takenNames > 0 || _clash != ClashMode.AddNumber)
            {
                var asks = V.Text("If a name is taken", "Caption");
                asks.VerticalAlignment = VerticalAlignment.Center;
                asks.Margin = V.Space(right: 8);
                _footer.Children.Add(asks);
                var choice = V.Segments("organize-clash", _clash, v => { _clash = v; Replan(); }, ("Add a number (2)", ClashMode.AddNumber), ("Skip file", ClashMode.Skip));
                choice.Margin = V.Space(right: 14);
                _footer.Children.Add(choice);
            }
            var apply = V.Button(label, (s, e) => Apply(), "Primary");
            apply.MinWidth = 140;
            apply.IsEnabled = plan != null && plan.CanApply && _planVersion == _version;
            _apply = apply;
            _footer.Children.Add(apply);
        }

        async void Apply()
        {
            var plan = _plan;
            if (plan == null || !plan.CanApply || _busy || _done || _planVersion != _version) return;
            // files copied to another drive go into its free space, where Recover may be looking for deleted files
            if (_elsewhere && plan.CrossDriveBytes > 0 && AppData.IsHeld(_destination))
            {
                Dialogs.Info(_w, "Recover is searching that drive",
                    "Moving files there would write them into the free space where the deleted files are. Recover what you need and leave Recover first, then move them.");
                return;
            }
            // the choices are kept for the next time
            _lastDestination = _destination;
            _lastSort = _sortBy == "none" ? _lastSort : _sortBy;
            _lastCustom = _custom;
            _lastKeepFolders = _keepFolders;
            _lastSubfolders = _subfolders;
            _lastClash = _clash;

            _busy = true;
            using var loading = Loading.Begin(_w, "Moving files");
            _options.IsEnabled = false;
            _cts = new CancellationTokenSource();
            var progress = new OrganizeRun.Progress();
            int total = plan.Ready;
            long bytes = plan.CrossDriveBytes;
            ShowFooter(false);
            using var turn = _main.ScheduleWork(_page, $"Move {total:N0} files", _cts.Token, resource: MainWindow.WorkResource.FileChanges);
            if (turn.Waiting) _summary.Text = "Waiting in the queue";
            if (!await turn.Ready || _cts.IsCancellationRequested)
            {
                _busy = false;
                _options.IsEnabled = true;
                Replan();
                FinishInBackground("Move removed from queue");
                return;
            }
            var pause = new WorkPause();
            using var busy = _main.ShowBusy(_page, $"Moving {total:N0} files", _cts.Cancel, pause: pause);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (s, e) =>
            {
                int done = progress.Done + progress.Failed;
                _summary.Text = $"Working on {done:N0} of {total:N0}" +
                                (bytes > 0 ? $", {Format.Bytes(Interlocked.Read(ref progress.Bytes))} of {Format.Bytes(bytes)} copied" : "") +
                                "\n" + progress.Current;
                busy.Update(null, done / (double)total, _summary.Text);
            };
            timer.Start();
            string what = _elsewhere ? "Moved " : "Sorted ";
            string where = _from == From.Folder ? "in " + ScanSet.Describe(_folder)
                         : _from == From.Found && _query != null ? "found by \"" + _query.Trim() + "\""
                         : _context;
            string title = what + total.ToString("N0") + (total == 1 ? " file" : " files") + (string.IsNullOrEmpty(where) ? "" : " - " + where);
            string log = null, error = null;
            try { log = await Task.Run(() => WorkPause.Run(pause, () => OrganizeRun.Apply(plan, title, progress, _cts.Token))); }
            catch (Exception ex) { App.WriteCrash("organize", ex); error = ex.Message; }
            timer.Stop();
            busy.Dispose();
            _busy = false;
            _done = true;
            _lastLog = log;
            if (progress.Done > 0) Changed = true;
            _rows = plan.Steps.Where(s => s.Status == StepStatus.Done || s.Status == StepStatus.Failed || s.Status == StepStatus.Ready)
                              .OrderBy(s => s.Status == StepStatus.Failed ? 0 : 1).Select(RowOf).ToList();
            ShowRows();
            var failed = plan.Steps.Where(s => s.Status == StepStatus.Failed).ToList();
            _summary.Text = $"Done: {progress.Done:N0} {(progress.Done == 1 ? "file" : "files")} moved." +
                            (failed.Count > 0 ? $"  {failed.Count:N0} could not be ({failed[0].Note}{(failed.Count > 1 ? ", and others - see the list" : "")})." : "") +
                            (_cts.IsCancellationRequested ? "  Stopped before the end." : "") +
                            (error != null ? "  Stopped by an error: " + error : "") +
                            (log != null ? "  Undo puts them back, now or later from Settings." : "");
            _problem.Text = "";
            ShowFooter(result: true);
            FinishInBackground(_summary.Text);
        }

        void FinishInBackground(string summary)
        {
            if (!_inBackground) return;
            _main.Toast(summary);
            _w.Close();
        }

        async void UndoLast()
        {
            string log = _lastLog;
            if (log == null || _busy) return;
            _busy = true;
            _cts = new CancellationTokenSource();
            ShowFooter(false);
            using var loading = Loading.Begin(_w, "Putting files back");
            using var turn = _main.ScheduleWork(_page, "Undo file moves", _cts.Token, resource: MainWindow.WorkResource.FileChanges);
            if (turn.Waiting) _summary.Text = "Waiting in the queue";
            if (!await turn.Ready || _cts.IsCancellationRequested)
            {
                _busy = false;
                ShowFooter(result: true);
                FinishInBackground("Undo removed from queue");
                return;
            }
            var pause = new WorkPause();
            using var busy = _main.ShowBusy(_page, "Putting the files back...", _cts.Cancel, pause: pause);
            _summary.Text = "Putting the files back...";
            var progress = new OrganizeRun.Progress();
            List<string> problems = null;
            int back = 0;
            try { back = await Task.Run(() => WorkPause.Run(pause, () => OrganizeRun.Undo(log, progress, _cts.Token, out problems))); }
            catch (Exception ex) { problems = new List<string> { ex.Message }; }
            _busy = false;
            _lastLog = null;
            Changed = true;
            _summary.Text = $"Put {back:N0} {(back == 1 ? "file" : "files")} back." +
                            (problems != null && problems.Count > 0 ? $"  {problems.Count:N0} could not be: {problems[0]}{(problems.Count > 1 ? " (and others)" : "")}" : "");
            ShowFooter(result: true);
            busy.Dispose();
            FinishInBackground(_summary.Text);
        }

#if TESTS   // the developer copy only: screenshots use it
        /// <summary>Screenshots: the card as it opens - for these files, or for a folder - without a window.</summary>
        internal static FrameworkElement ForRender(MainWindow main, Intent intent, List<Source> files, string label, string context, string folder, string query = null)
        {
            var d = new OrganizeDialog(main, intent, new List<Source>(), files, label, context, folder, query);
            d._w.Content = null;
            RenderDialog = d;
            return d._shell;
        }

        /// <summary>The dialog of the last <see cref="ForRender"/>, for --dialog-apply.</summary>
        internal static OrganizeDialog RenderDialog;

        /// <summary>--dialog-apply: once the preview is worked out, the button pressed - the dialog's own Apply, as a
        /// click runs it - and back when it is done (the result is then on screen: what was done, Undo and Done).</summary>
        internal async Task<string> ApplyForRender()
        {
            for (int i = 0; i < 100 && (_plan == null || !_plan.CanApply); i++) await Task.Delay(50);
            if (_plan == null || !_plan.CanApply) return "nothing to apply: " + (_plan?.Problem ?? "no plan");
            int ready = _plan.Ready;
            Apply();
            for (int i = 0; i < 400 && !_done; i++) await Task.Delay(50);
            return _done ? $"applied: {ready} ready, log {(_lastLog != null ? "written" : "MISSING")}, footer [{string.Join(", ", _footer.Children.OfType<Button>().Select(b => b.Content))}]"
                         : "apply did not finish";
        }

        /// <summary>--dialog-apply, after the picture: the dialog's own Undo, as a click runs it.</summary>
        internal async Task<string> UndoForRender()
        {
            if (_lastLog == null) return "nothing to undo";
            UndoLast();
            for (int i = 0; i < 400 && (_busy || _lastLog != null); i++) await Task.Delay(50);
            return _lastLog == null && !_busy ? "undone: " + _summary.Text : "undo did not finish";
        }
#endif
    }
}
