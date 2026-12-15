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
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Rename: new names for many files at once.
    /// <list type="bullet">
    /// <item>The files come from a folder, a file dialog, the clipboard (files copied in File Explorer), a drop - or
    /// from Search, Largest files and Explore, whose Rename sends them here.  Each folder is read once
        /// (<see cref="RenameList"/>). Only rules that need embedded details open files for preview.</item>
    /// <item>The rules run from the top (RenameView.Rules.cs).  Every key pressed in one
    /// works the whole list out again (<see cref="RenamePlan"/>) - at once for a few thousand files, on other
    /// threads for more, where a newer change overtakes the one being worked on.</item>
    /// <item>The list shows only the rows on screen: a row is made when it scrolls into view, and what changed in
    /// its name is compared then (<see cref="NameDiff"/>) - what goes struck out in red, what comes in green.</item>
    /// <item>Rename carries out exactly what is listed (<see cref="RenameRun"/>); the list then shows what was
    /// done, and Undo puts the names back.</item>
    /// </list>
    /// </summary>
    public partial class RenameView : UserControl, IActivatable, IDetachable
    {
        // kept while the app runs: the page is built again when the window comes back from the notification area
        static readonly List<Rule> Rules = new List<Rule>();
        static ClashMode _clash = ClashMode.AddNumber;
        static bool _deep;

        readonly MainWindow _main;
        readonly GridColumns _columns;
        readonly HeaderSort _sort;
        readonly DispatcherTimer _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        RenameList _list = RenameList.Empty;
        /// <summary>What the rows show.  Its own list is the one it was worked out for: after a run, the names before it.</summary>
        RenamePlan _shown;
        int _shownVersion;
        FileDateStyle _fileDates = Settings.Current.FileDates;
        RowList _rows;
        int _pageSize = Settings.Current.PageSize(PagedList.Rename), _pageOffset;
        Task _lastChange = Task.FromResult(true);   // changes of the list happen one after the other, in the order asked for
        int _changing;
        bool _planning, _planAgain, _running, _result, _tidyAfterPreview;
        string _lastLog;                // the last run made here, while it can be undone
        bool _scanStale;                // files of the scan on screen were renamed: it is brought up to date when the page is left
        CancellationTokenSource _run;
        WorkPause _pause;
        CancellationTokenSource _tagsCts;   // the files being read for what they say of themselves
        bool _readingAll;
        OrganizeRun.Progress _progress;
        Loading _runBar;
        int _progressTotal;
        string _progressWhat = "";

        public RenameView(MainWindow main)
        {
            _main = main;
            InitializeComponent();
            // The virtualized list can reveal more rules than its measured viewport contains.
            Sections.ExtraContentHeight = () => Math.Max(0, 2 + 32 * RuleList.Items.Count - RuleList.DesiredSize.Height);
            PathCopy.Keys(List, () => List.SelectedItems.Cast<Row>().Where(r => r.Index < _list.Count).Select(r => _list.PathOf(r.Index)));
            _columns = new GridColumns(List, "rename")
                .Add(StateColumn, "state")
                .Add(NameColumn, "name", min: 180, max: 420, texts: () => Sample(i => _list.Name[i]))
                .Add(KindColumn, "kind", min: 62, max: 95)
                .Add(NewColumn, "new", min: 200)
                .Add(ChangedColumn, "changed", min: 96, max: 170, texts: () => Sample(i => ModifiedText(_list.Modified[i])))
                .Add(FolderColumn, "folder", min: 140, max: 320, texts: () => _list.Folders.Take(150).Select(f => f.Path));
            _sort = new HeaderSort(List, SortBy)
                .Column(StateColumn, "state", descendingFirst: false)
                .Column(NameColumn, "name", descendingFirst: false)
                .Column(NewColumn, "new", descendingFirst: false)
                .Column(ChangedColumn, "changed", descendingFirst: false)
                .Column(FolderColumn, "folder", descendingFirst: false);
            ClashHost.Content = V.Segments("rename-clash", _clash, v =>
            {
                _clash = v;
                RulesChanged();
            }, (Words.Get("Add a number (2)"), ClashMode.AddNumber), (Words.Get("Skip file"), ClashMode.Skip));
            _progressTimer.Tick += (s, e) => ShowProgress();
            List.ContextMenu = new ContextMenu();   // without one, the event does not come
            List.ContextMenuOpening += List_ContextMenuOpening;
            ToolList.RemoveOnDel(List, RemoveSelected);
            NameFilter.FilterChanged += (s, e) => FilterFiles();
            Pages.Turn += TurnPage;
            BuildRules();
            List.SelectionChanged += Example_SelectionChanged;
            Replan();
        }

        void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged && (sender == Page || sender == ActionsBar))
            {
                // Keep the action beside the rules. Undo and the conflict choice can need their own line.
                RenameBtn.MinWidth = Page.ActualWidth < 900 ? 154 : 224;
                bool wrap = ActionsBar.ActualWidth + 600 > Page.ActualWidth;
                Grid.SetColumn(ActionsBar, wrap ? 0 : 1);
                Grid.SetColumnSpan(ActionsBar, wrap ? 2 : 1);
                Grid.SetRow(ActionsBar, wrap ? 2 : 1);
                ActionsBar.Margin = V.Space(top: wrap ? 8 : 0);
            }
            if (sender == EditorScroll && e.WidthChanged) _fitFields?.Invoke(e.NewSize.Width);
            if (e.HeightChanged) SizeRules();
        }

        void Example_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ExampleLabel.Visibility = e.NewSize.Width < 190 ? Visibility.Collapsed : Visibility.Visible;
        }

        void SizeRules()
        {
            // Keep the buttons anchored and leave room for preview rows even with options open.
            // Beyond five rows only the rules scroll. Include the list's two one-pixel insets.
            double room = Page.ActualHeight / 2 - 155 - EditorScroll.ActualHeight - RulePurpose.ActualHeight;
            if (VariableGuide.Visibility == Visibility.Visible) room -= VariableGuide.ActualHeight + 7;
            if (RuleWarning.Visibility == Visibility.Visible) room -= RuleWarning.ActualHeight + 6;
            double height = 2 + 32 * Math.Max(2, Math.Min(5, Math.Floor(room / 32)));
            double chosen = Sections.ChosenHeight(1);
            if (chosen > 0 && RuleDetails.IsVisible)
                height = Math.Max(34, chosen - 26 - (RuleContent.ActualHeight - RuleList.ActualHeight));
            if (height == RuleList.MaxHeight) return;
            RuleList.MaxHeight = height;
            RevealRule();
        }

        public void Detach()
        {
            _filterEdit?.Cancel();
            _tagsCts?.Cancel();
            _columns.Detach();
            _progressTimer.Stop();
        }

        IEnumerable<string> Sample(Func<int, string> text) => Enumerable.Range(0, Math.Min(150, _list.Count)).Select(text);

        /// <summary>Why a path is never renamed (a protected place); asked once per folder when it is read.</summary>
        internal static (Func<string, string> Files, Func<string, string> Folders) Protect()
        {
            var apps = AppState.I.Apps.All.Select(a => (a.DiskFolder, a.Name));
            return (Safety.CannotRenameFile, Safety.RenameFolderCheck(apps));
        }

        internal static string FolderRestriction(FileTree tree, int node, string path, Func<string, string> protect)
        {
            string reason = protect(path);
            if (reason != null) return reason;
            if (tree.Has(node, NodeFlags.Junction | NodeFlags.Reparse)) return "SpaceTide keeps linked folders at their original names.";
            if (tree.Has(node, NodeFlags.Offline)) return "The folder is only available in the cloud.";
            if (tree.Has(node, NodeFlags.System)) return "Windows marks this as a system folder.";
            return null;
        }

        // ------------------------------------------------------------------ the page comes and goes

        /// <summary>Shown again: the folders are read again, as files may have come, gone or changed meanwhile.</summary>
        public void Activated()
        {
            if (_fileDates != Settings.Current.FileDates)
            {
                _fileDates = Settings.Current.FileDates;
                _shownVersion++;
                _rows?.Refresh();
                _columns.ContentChanged();
            }
            int pageSize = Settings.Current.PageSize(PagedList.Rename);
            if (!_running && _pageSize != pageSize)
            {
                _pageSize = pageSize;
                if (!_filtering) ShowPage();
            }
            if (_list.Count > 0 && !_running && !_result) ReadAgain();
        }

        /// <summary>The page is left: if files of the scan were renamed here, the scan is brought up to date now -
        /// once, however many runs there were - so the other pages show the new names.</summary>
        public void Left()
        {
            if (!_scanStale || _running) return;
            _scanStale = false;
            _main.RefreshAfterFileChanges();
        }

        /// <summary>Keys the window passes on while this page is shown; true when the key was for it.</summary>
        public bool OnKey(Key key, ModifierKeys mods, bool typing)
        {
            if (mods != ModifierKeys.Control) return false;
            if (key == Key.Enter)
            {
                if (!_running) Rename_Click(null, null);   // (while it runs the button is Stop: not for a key held down)
                return true;
            }
            if (key != Key.V) return false;
            var paths = V.ClipboardPaths(typing);
            if (paths == null || paths.Length == 0) return false;
            TakeDropped(paths);
            return true;
        }

        internal void DefaultAction(bool typing)
        {
            // The window handles Enter before the focused text box sees it.
            if (typing && _suggestions?.Handle(Key.Enter) == true) return;
            if (_running || _changing > 0 || _planning) return;
            if (RenameBtn.IsVisible && RenameBtn.IsEnabled) Rename_Click(null, null);
            else if (!typing && _list.Count == 0) Add_Click(null, null);
        }

        // ------------------------------------------------------------------ the preview

        /// <summary>A rule changed (RenameView.Rules.cs), or how taken names are settled.</summary>
        void RulesChanged()
        {
            if (_running) return;
            (RuleList.SelectedItem as RuleItem)?.RefreshDescription();
            // sorted by what the rules made of the names: with the rules changed, the list is no longer in that order
            if (_sort.Key == "new" || _sort.Key == "state") _sort.Set(null, false);
            _result = false;
            Replan();
        }

        /// <summary>
        /// Works out what the rules do to the list, and shows it.  A few thousand files are done here and now - less
        /// than a trip to another thread would take; more are done on other threads, and what changed meanwhile
        /// is worked out right after (once, however many keys were pressed).
        /// </summary>
        async void Replan(bool readAll = false)
        {
            if (_running || _filtering) return;
            _exampleVersion++;
            if (_planning)
            {
                _planAgain = true;
                _tagsCts?.Cancel();
                return;
            }
            bool sample = MatchCount > 0 && RuleSet.WantsTags(Rules);
            string activity = readAll && _shown?.Rules.Sources == (FileTags.Sources.Photo | FileTags.Sources.Video)
                ? "Looking for dates inside photos and videos" : readAll ? "Reading tags for the name preview" :
                sample ? "Sampling files for the rename preview" : "Checking proposed names";
            using var loading = Loading.Begin(this, activity, delayBar: true);
            _planning = true;
            try
            {
                do
                {
                    bool tags = _planAgain ? MatchCount > 0 && RuleSet.WantsTags(Rules) : sample;
                    _planAgain = false;
                    var list = _list;
                    var included = _included;
                    var rules = Rules.Select(r => r.Copy()).ToList();
                    var clash = _clash;
                    bool quick = !tags && list.Count <= 4000 && (long)rules.Count * list.Count <= 32000;
                    if (!quick && !readAll)
                    {
                        RenameBtn.IsEnabled = false;
                        ExampleLabel.Text = "";
                        ExampleName.Text = Rules.Count == 0 ? "" : Words.Get("Updating preview…");
                        ShowRuleProblem(-1, null, false);
                    }
                    RenamePlan plan;
                    if (tags)
                    {
                        using var cts = _tagsCts = new CancellationTokenSource();
                        _readingAll = readAll;
                        readAll = false;   // a superseding edit starts a fresh sample
                        if (_readingAll)
                        {
                            ShowFooter();
                            Summary.Text = Words.Get("Preparing the full preview…");
                            Detail.Text = Words.Get("Rename is disabled until the check finishes.");
                        }
                        int selected = (List.SelectedItem as Row)?.Index ?? -1;
                        int page = included?[_pageOffset] ?? _pageOffset;
                        bool exampleShown = false;
                        var progress = new RenamePlan.TagPreview
                        {
                            First = selected >= 0 ? selected : page,
                            PageStart = page, SampleSize = _readingAll ? 0 : 8,
                            PhotoCacheMinimum = _readingAll ? 2048 : (int?)null,
                            Show = _readingAll ? null : (i, example) => Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_tagsCts != cts || cts.IsCancellationRequested || _list != list || _running ||
                                    (List.SelectedItem is Row row && row.Index != i)) return;
                                exampleShown = true;
                                DisplayExample(list.Name[i], list.Tags[i], example, null, -1, false);
                            }))
                        };
                        // Cached edits usually finish before the first tick. Avoid clearing and
                        // rebuilding all visible rows twice for every keystroke.
                        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                        bool reading = false;
                        timer.Tick += (s, e) =>
                        {
                            int total = progress.Total;
                            if (total == 0 || cts.IsCancellationRequested || _running) return;
                            if (!reading && !_readingAll)
                            {
                                _shown = null;
                                _shownVersion++;
                                _rows?.Refresh();
                                if (!exampleShown) ResetExample();
                                ShowFooter();
                            }
                            if (!reading)
                            {
                                ExplainPreview(progress.Rules);
                                ReadReason.Text += " Rename stays disabled until the full preview finishes.";
                            }
                            reading = true;
                            int read = Volatile.Read(ref progress.Read);
                            string eta = loading.Report((double)read / total);
                            bool photos = (progress.Sources & ~(FileTags.Sources.Photo | FileTags.Sources.Video)) == 0;
                            string what = !_readingAll ? Words.Get("Sampling") : photos ? Words.Get("Reading file headers") : Words.Get("Reading file tags");
                            Summary.Text = read < total ? $"{what}  ·  {read:N0} of {Files(total)}"
                                : _readingAll ? Words.Get("Checking names for conflicts…") : Words.Get("Preparing examples…");
                            int skipped = MatchCount - total;
                            string detail = !_readingAll ? Words.Get("Automatically checking examples") : skipped <= 0 ? Words.Get("Full preview in progress") :
                                skipped == 1 ? Words.Get("1 item already checked or skipped") : $"{skipped:N0} items already checked or skipped";
                            Detail.Text = eta.Length > 0 ? detail + "  ·  " + eta : detail;
                        };
                        timer.Start();
                        try
                        {
                            plan = await Task.Run(() => RenamePlan.Make(list, rules, clash, cts.Token, included, progress));
                        }
                        catch (OperationCanceledException) when (cts.IsCancellationRequested) { continue; }
                        finally
                        {
                            timer.Stop();
                            if (reading) loading.Report(-1);
                            _tagsCts = null;
                            _readingAll = false;
                        }
                        if (cts.IsCancellationRequested) continue;
                    }
                    else plan = quick ? RenamePlan.Make(list, rules, clash, included: included) : await Task.Run(() => RenamePlan.Make(list, rules, clash, included: included));
                    if (_running || _planAgain || !ReferenceEquals(list, _list) || included != _included || _filtering) continue;
                    _shown = plan;
                    _shownVersion++;
                    _rows?.Refresh();
                    if (plan.Pending > 0 && List.SelectedItem is Row chosen && plan.State[chosen.Index] == FileState.Pending)
                    {
                        _planAgain = true; // selection moved while the sample was being read
                        continue;
                    }
                    ShowExample();
                } while (_planAgain && !_filtering && !_running);
            }
            catch (Exception ex)
            {
                App.WriteCrash("rename plan", ex);
                _shown = null;
                ExplainPreview(null);
                Summary.Text = "Could not preview the new names: " + ex.Message;
                RenameBtn.IsEnabled = false;
                return;
            }
            finally
            {
                _planning = false;
                if (_tidyAfterPreview && !_filtering)
                {
                    _tidyAfterPreview = false;
                    if (_list.Count == 0) _main.TidyUpLater();
                }
            }
            ShowFooter();
        }

        static string Files(int n) => ToolList.Items(n, 0);

        void ExplainPreview(RuleSet rules)
        {
            ReadReason.Text = rules == null ? "" : ExplainReads(rules);
            ReadReason.Visibility = ReadReason.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        static string Items(int count, int directories) => ToolList.Items(count, directories);

        int MatchCount => _included?.Length ?? _list.Count;

        void ShowPage()
        {
            int total = MatchCount;
            _pageOffset = Math.Min(_pageOffset, Math.Max(0, total - 1)) / _pageSize * _pageSize;
            _rows = new RowList(this, _pageOffset, Math.Min(_pageSize, total - _pageOffset), _included);
            List.ItemsSource = _rows;
            Pages.Update(_pageOffset, _pageSize, total);
            if (_rows.Count > 0) List.ScrollIntoView(_rows[0]);
        }

        void TurnPage(int direction)
        {
            int offset = _pageOffset + direction * _pageSize;
            if (!Pages.IsEnabled || offset < 0 || offset >= MatchCount) return;
            _pageOffset = offset;
            ShowPage();
            if (!_readingAll && _shown?.Pending > 0) Replan();
            else if (!_planning) ShowExample();
        }

        /// <summary>The two lines under the list and the buttons beside them, for whatever the page is doing.</summary>
        void ShowFooter()
        {
            if (_running) return;   // the progress has the lines meanwhile
            if (!_readingAll) ExplainPreview(null);
            Pages.IsEnabled = !_filtering && _changing == 0;
            var p = _shown;
            bool current = p != null && ReferenceEquals(p.List, _list);
            ClearBtn.IsEnabled = _list.Count > 0;
            UndoBtn.Visibility = _lastLog != null ? Visibility.Visible : Visibility.Collapsed;
            UndoBtn.Content = _result ? Words.Get("Undo") : Words.Get("Undo the last run");
            BackBtn.Visibility = _result ? Visibility.Visible : Visibility.Collapsed;
            RenameBtn.Visibility = _result || _list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            // How a taken name is settled is asked when one is taken - and stays on show once it is set to leave
            // such files out.  With no name taken the choice does nothing, and was one more thing beside the button.
            bool clash = _clash != ClashMode.AddNumber || current && p.Numbered + p.Taken > 0;
            ClashChoice.Visibility = _result || !clash ? Visibility.Collapsed : Visibility.Visible;
            RenameBtn.Content = Words.Get("Rename");
            RenameBtn.ToolTip = Words.Get("Review and apply the names shown in the preview (Enter or Ctrl+Enter).");
            RenameBtn.IsEnabled = false;
            Summary.Foreground = V.Res("Text2");
            if (_result) return;       // the run's own lines stay until something changes
            if (_list.Count == 0)
            {
                Summary.Text = _changing > 0 ? Words.Get("Listing names, sizes and Windows dates…") : "";
                Detail.Text = "";
                return;
            }
            if (_filtering || _filterProblem != null || _included?.Length == 0)
            {
                Summary.Text = _filterProblem ?? (_filtering ? "Filtering items…" : "No items match this filter.");
                Detail.Text = "";
                return;
            }
            if (_readingAll)
            {
                if (current) ExplainPreview(p.Rules);
                RenameBtn.Content = Words.Get("Stop preview");
                RenameBtn.ToolTip = Words.Get("Keep the details already read. No files will be renamed.");
                RenameBtn.IsEnabled = true;
                return;
            }
            if (!current)
            {
                Summary.Text = _changing > 0 ? Words.Get("Listing names, sizes and Windows dates…") : Words.Get("Preparing rename preview…");
                Detail.Text = "";
                return;
            }
            if (p.Problem != null)
            {
                Summary.Text = p.Problem;
                Summary.Foreground = V.Res("DangerText");
                Detail.Text = p.ProblemRule >= 0 ? $"Fix rule {p.ProblemRule + 1} before applying the changes." : Words.Get("Check the rules before applying the changes.");
                return;
            }
            if (p.Pending > 0)
            {
                ExplainPreview(p.Rules);
                Summary.Text = $"{Files(p.Sampled)} sampled  ·  {Files(p.Pending)} still to check";
                Summary.Foreground = V.Res("Accent2");
                Detail.Text = Words.Get("Examples only. Select a file to preview it.");
                ReadReason.Text = "Rename is disabled until “Preview all names” finishes. " + ReadReason.Text;
                RenameBtn.Content = Words.Get("Preview all names");
                RenameBtn.ToolTip = Words.Get("Read the remaining file details and check all names. You can review them before renaming.");
                RenameBtn.IsEnabled = _changing == 0 && !_planning;
                return;
            }
            var parts = new List<string>();
            // a regular expression that looks for a dot - an extension, most likely - and sees the names without theirs
            bool dotUnseen = Rules.Any(r => r.On && r.Kind == RuleKind.Replace && !r.WholeName && (r.Text ?? "").Contains(@"\.") &&
                                            (r.Pattern || r.Text.Length > 2 && r.Text[0] == '/' && r.Text[r.Text.Length - 1] == '/'));
            int visible = MatchCount;
            string shown = Items(visible, p.DirectoriesShown);
            string ready = Items(p.Ready, p.DirectoriesReady);
            parts.Add(p.Ready == visible ? ready + (p.Ready == 1 ? " gets a new name" : " get new names")
                    : p.Ready > 0 ? $"{p.Ready:N0} of {shown} get{(p.Ready == 1 ? "s a new name" : " new names")}"
                    : shown + (p.Unchanged == 0 ? "" : Rules.Count == 0 ? ": add a rule to see new names"
                        : !Rules.Any(r => r.On) ? ": switch a rule on to see new names" : p.IsEmpty ? ": fill in a rule to see new names"
                        : dotUnseen ? ": no names change. Select “Include extension” to match the dot before the extension" : ": no names change"));
            if (_included != null) parts.Add($"{visible:N0} of {_list.Count:N0} items match the filter");
            if (p.Numbered > 0) parts.Add($"{p.Numbered:N0} numbered to avoid name conflicts");
            if (p.Unchanged > 0 && p.Ready > 0) parts.Add(p.Unchanged == 1 ? "1 stays as it is" : $"{p.Unchanged:N0} stay as they are");
            if (p.Taken > 0) parts.Add(p.Taken == 1 ? "1 name is taken" : $"{p.Taken:N0} names are taken");
            // (a file that does not say what a rule asks - no date taken, no artist - is not one whose name Windows refuses)
            if (p.Unsaid > 0) parts.Add(p.Unsaid == 1 ? "1 item lacks a required detail" : $"{p.Unsaid:N0} items lack a required detail");
            if (p.Invalid > p.Unsaid) parts.Add(p.Invalid - p.Unsaid == 1 ? "1 name is not allowed" : $"{p.Invalid - p.Unsaid:N0} names are not allowed");
            if (p.Protected > 0) parts.Add($"{p.Protected:N0} protected");
            if (p.Gone > 0) parts.Add($"{p.Gone:N0} no longer there");
            Summary.Text = string.Join(", ", parts);
            if (p.Rules.NeedsTags) Summary.Text = "Full preview complete  ·  " + Summary.Text;
            // short: in a small window the line is cut at the end (the tooltip has it whole)
            Detail.Text = p.Taken + p.Invalid > 0 ? Words.Get("Click the first column heading to group rows by status.")
                        : p.Numbers ? Words.Get("Numbers follow the list: click a column header to sort it.")
                        : Words.Get("Del removes rows from this list only. Ctrl+V adds copied files and folders.");
            RenameBtn.Content = p.Ready > 0 ? "Rename " + ready : Words.Get("Rename");
            RenameBtn.IsEnabled = p.CanApply && _changing == 0 && !_planning;
        }

        // ------------------------------------------------------------------ doing it, and undoing it

        /// <summary>From what a run did back to what the rules would do now - to the files as the disk has them now.</summary>
        void Back_Click(object sender, RoutedEventArgs e)
        {
            _result = false;
            ReadAgain();
        }

        async void Rename_Click(object sender, RoutedEventArgs e)
        {
            if (_running)
            {
                _run?.Cancel();   // the button reads Stop meanwhile
                return;
            }
            var plan = _shown;
            if (_readingAll && sender == RenameBtn) { Replan(); return; }
            if (_filtering || _filterProblem != null || plan == null || _result || _changing > 0 || _planning || !ReferenceEquals(plan.List, _list)) return;
            if (plan.Pending > 0 && plan.Problem == null) { Replan(readAll: true); return; }
            if (!plan.CanApply) return;
            int total = plan.Ready;
            string targetCount = Items(total, plan.DirectoriesReady);
            var places = plan.List.Folders.Where((f, i) => plan.Order[i] != null).Select(f => f.Path).ToList();
            string title = "Renamed " + targetCount + " in " + (places.Count == 1 ? places[0] : places.Count.ToString("N0") + " locations");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Busy("Renaming", total);
            using var turn = _main.ScheduleWork("rename", "Renaming " + targetCount, _run.Token, resource: MainWindow.WorkResource.FileChanges);
            if (turn.Waiting) Summary.Text = Words.Get("Queued");
            if (!await turn.Ready || _run.IsCancellationRequested) { Idle(); ShowFooter(); return; }
            var examples = plan.Order.Where(order => order != null).SelectMany(order => order)
                .Where(i => RenamePlan.WillRename(plan.State[i])).Take(8)
                .Select(i => plan.List.PathOf(i) + "  →  " + plan.NewName[i]).ToArray();
            string review = string.Join("\n", examples);
            if (total > examples.Length) review += $"\n… and {total - examples.Length:N0} more from the preview.";
            if (!Dialogs.Confirm(Window.GetWindow(this), "Rename " + targetCount + "?", review, "Rename " + targetCount, review: true))
            { Idle(); ShowFooter(); return; }
            using var loading = Loading.Begin(this, "Renaming " + targetCount, report: false);
            _runBar = loading;
            _progressTimer.Start();
            ShowProgress();
            string log = null, error = null;
            var pause = _pause;
            try { log = await Task.Run(() => WorkPause.Run(pause, () => RenameRun.Apply(plan, title, _progress, _run.Token))); }
            catch (Exception ex) { App.WriteCrash("rename", ex); error = ex.Message; }
            clock.Stop();
            bool stopped = _run.IsCancellationRequested;
            int done = _progress.Done, failed = _progress.Failed;
            Idle();
            if (log != null) _lastLog = log;
            if (done > 0) NoteScan(plan.DirectoriesReady > 0 ? null : places);
            // the list from now on has the new names; the rows show the run: the old name, the new one, how it went
            _list = _list.Renamed(plan);
            _result = true;
            _shownVersion++;
            _rows?.Refresh();
            ShowFooter();
            string first = failed > 0 ? plan.Note[Array.FindIndex(plan.State, s => s == FileState.Failed)] : null;
            int foldersDone = 0;
            if (plan.DirectoriesReady > 0)
                for (int i = 0; i < plan.State.Length; i++)
                    if (plan.State[i] == FileState.Renamed && plan.List.IsDirectory(i)) foldersDone++;
            Summary.Text = (done > 0 ? $"Renamed {Items(done, foldersDone)} in {Format.Duration(pause.Without(clock.Elapsed))}" : "Nothing was renamed") +
                           (failed > 0 ? $". Failed to rename {failed:N0}: {first}{(failed > 1 ? ", and other reasons - see the list" : "")}" : "") +
                           (stopped ? " (stopped early)" : "") +
                           (error != null ? ". Stopped by an error: " + error : "");
            Summary.Foreground = V.Res(failed > 0 || error != null ? "Warning" : done > 0 ? "Success" : "Text2");
            Detail.Text = log != null ? Words.Get("Undo here or in Settings to restore the original names.") : "";
        }

        async void Undo_Click(object sender, RoutedEventArgs e)
        {
            string log = _lastLog;
            if (log == null || _running || _changing > 0) return;
            Busy("Putting the old names back", 0);
            using var turn = _main.ScheduleWork("rename", Words.Get("Restoring original names"), _run.Token, resource: MainWindow.WorkResource.FileChanges);
            if (turn.Waiting) Summary.Text = Words.Get("Queued");
            if (!await turn.Ready || _run.IsCancellationRequested) { Idle(); ShowFooter(); return; }
            using var loading = Loading.Begin(this, Words.Get("Restoring original names"), report: false);
            _runBar = loading;
            _progressTimer.Start();
            ShowProgress();
            List<string> problems = null;
            int back = 0;
            var pause = _pause;
            try { back = await Task.Run(() => WorkPause.Run(pause, () => OrganizeRun.Undo(log, _progress, _run.Token, out problems))); }
            catch (Exception ex) { problems = new List<string> { ex.Message }; }
            Idle();
            if (problems == null || problems.Count == 0) _lastLog = null;   // else the run is kept, for another try
            if (back > 0) NoteScan(null);
            _result = false;
            ReadAgain();   // the list follows the disk: the old names again, and the preview of the rules on them
            if (problems != null && problems.Count > 0)
                Dialogs.Info(Window.GetWindow(this), $"{Files(back)} got the old name back - {problems.Count:N0} could not",
                    string.Join(Environment.NewLine, problems.Take(12)) + (problems.Count > 12 ? Environment.NewLine + "..." : ""));
            else _main.Toast(back == 1 ? Words.Get("1 item has its old name back") : $"{back:N0} items have their old names back");
        }

        /// <summary>While files are renamed or put back: the rules and the list wait, the lines show how far it is, the button stops it.</summary>
        void Busy(string what, int total)
        {
            ExplainPreview(null);
            _running = true;
            _run = new CancellationTokenSource();
            _pause = new WorkPause();
            _progress = new OrganizeRun.Progress();
            _progressTotal = total;
            _progressWhat = what;
            NameFilter.IsEnabled = RuleCard.IsEnabled = false;
            FileTools.IsEnabled = ClearBtn.IsEnabled = Pages.IsEnabled = false;
            UndoBtn.Visibility = BackBtn.Visibility = ClashChoice.Visibility = Visibility.Collapsed;
            RenameBtn.Visibility = Visibility.Visible;
            RenameBtn.Content = Words.Get("Stop");
            RenameBtn.ToolTip = Words.Get("Stop after the current item.");
            RenameBtn.IsEnabled = true;
            Summary.Foreground = V.Res("Text2");
            Summary.Text = what + "...";
            Detail.Text = "";
        }

        void Idle()
        {
            _progressTimer.Stop();
            _runBar = null;
            _main.ShowToolActivity(this, "rename", null);
            _running = false;
            NameFilter.IsEnabled = FileTools.IsEnabled = RuleCard.IsEnabled = true;
        }

        void ShowProgress()
        {
            if (!_running || _progress == null) return;
            int done = _progress.Done + _progress.Failed;
            string doing = _progressTotal > 0 ? $"{_progressWhat}: {done:N0} of {_progressTotal:N0}" : $"{_progressWhat}: {done:N0}";
            double fraction = _progressTotal > 0 ? done / (double)_progressTotal : -1;
            string time = _runBar?.Report(fraction, _pause?.Paused == true ? "Paused" : _progressWhat);
            if (!string.IsNullOrEmpty(time) && _pause?.Paused != true && !_run.IsCancellationRequested) doing += " · " + time;
            Summary.Text = _pause?.Paused == true ? "Paused. " + doing : doing;
            Detail.Text = _progress.Current;
            _main.ShowToolActivity(this, "rename", doing, _run.Cancel, _run.IsCancellationRequested,
                fraction: fraction, pause: _pause);
        }

        /// <summary>Files in these folders were renamed (null: the files of an earlier run, wherever they are): if the
        /// scan on screen has them, it is out of date now.</summary>
        void NoteScan(IEnumerable<string> folders)
        {
            var t = AppState.I.Tree;
            if (t != null && !_scanStale) _scanStale = folders == null || folders.Any(f => t.FindByPath(f) >= 0);
            if (!IsVisible) Left();   // the page was left while it was still renaming: the scan follows now
        }

#if TESTS   // the developer copy only: screenshots use it
        /// <summary>
        /// Screenshots: --view rename --action "folder|rule|rule" - the folder's files, and rules written as
        /// replace:find=with, add:text, add:text@end, remove:4, number, date, case:title, ext, tidy, name:{date} {n};
        /// then, in the order written: "type:IMG_" types into the first rule's first box, "sort:changed" sorts by that
        /// column, "clicks:NameColumn" clicks that column's header twice in a row (the second before the first sort is
        /// done), "off:2" takes the first two rows off the list, "run" presses Rename, "undo" presses Undo,
        /// "leave:search" goes to another page; "pick:Number" picks that rule from "+ Add a rule", "preset:Use .jpg for JPEG files"
        /// picks a preset from its submenu, "options:1" clicks the
        /// first rule's Options button, "drop:1" its "Remove rule", and "clear-rules" clears the rules.
        /// What each did is written to <see cref="RenderReport"/>.
        /// </summary>
        public void PrepareForRender(string action) => RenderSteps = RunSteps(action);

        internal Task RenderSteps { get; private set; } = Task.CompletedTask;

        async Task RunSteps(string action)
        {
            if (string.IsNullOrEmpty(action)) return;
            if (action.StartsWith("memory:", StringComparison.OrdinalIgnoreCase))
            {
                await CheckListMemory(action.Substring("memory:".Length));
                return;
            }
            var parts = action.Split('|');
            Rules.Clear();
            var then = new List<string>();
            foreach (string part in parts.Skip(1))
            {
                int colon = part.IndexOf(':');
                string kind = (colon < 0 ? part : part.Substring(0, colon)).Trim().ToLowerInvariant(), arg = colon < 0 ? "" : part.Substring(colon + 1);
                bool end = arg.EndsWith("@end");
                if (end) arg = arg.Substring(0, arg.Length - 4);
                switch (kind)
                {
                    case "replace": Rules.Add(new Rule(RuleKind.Replace) { Text = arg.Split('=')[0], With = arg.Contains("=") ? arg.Substring(arg.IndexOf('=') + 1) : "" }); break;
                    case "add": Rules.Add(new Rule(RuleKind.Add) { Text = arg, AtEnd = end }); break;
                    case "remove": Rules.Add(new Rule(RuleKind.Remove) { Count = int.TryParse(arg, out int n) ? n : 1, AtEnd = end }); break;
                    case "number": Rules.Add(new Rule(RuleKind.Number)); break;
                    case "date": Rules.Add(new Rule(RuleKind.Date) { Of = arg == "taken" ? DateOf.Taken : arg == "made" ? DateOf.Made : DateOf.Changed }); break;
                    case "case": Rules.Add(new Rule(RuleKind.Case) { Case = Enum.TryParse(arg, true, out CaseMode c) ? c : CaseMode.Title }); break;
                    case "ext": Rules.Add(new Rule(RuleKind.Extension)); break;
                    case "tidy": Rules.Add(new Rule(RuleKind.Tidy)); break;
                    case "name": Rules.Add(new Rule(RuleKind.Name) { Text = arg }); break;
                    default: then.Add(part); break;
                }
            }
            BuildRules();
            if (parts[0].Length > 0) TakeFolder(parts[0]);
            RulesChanged();
            async Task Settled()
            {
                for (int i = 0; i < 300 && (_changing > 0 || _planning || _running); i++) await Task.Delay(20);
            }
            foreach (string step in then)
            {
                await Settled();
                string arg = step.Contains(":") ? step.Substring(step.IndexOf(':') + 1) : "";
                if (step == "rules-check")
                {
                    await CheckRuleEditor();
                    continue;
                }
                if (step == "arrange-layout" || step == "rules-first" || step == "swap-preview")
                {
                    await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                    _main.SetArranging(true);
                    if (step == "swap-preview")
                    {
                        _main.UpdateLayout();
                        DragRulesToList(false, previewOnly: true);
                    }
                    else if (step == "rules-first")
                    {
                        _main.UpdateLayout();
                        DragRulesToList(false);
                        _main.SetArranging(false);
                    }
                    continue;
                }
                if (step.StartsWith("sort:")) SortBy(arg, false);
                else if (step.StartsWith("clicks:") && FindName(arg) is GridViewColumn clicked && HeaderOf(List, clicked) is GridViewColumnHeader header)
                {
                    // a column's header clicked twice in a row, the second click before the first sort is done (a quick
                    // double click): the list must end the other way round, as the arrow says
                    for (int k = 0; k < 2; k++) header.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, header));
                }
                else if (step.StartsWith("off:"))
                {
                    for (int i = 0; i < int.Parse(arg) && i < List.Items.Count; i++) List.SelectedItems.Add(List.Items[i]);
                    RemoveSelected();
                }
                else if (step.StartsWith("type:") && FirstBox(RuleRows) is TextBox box) box.Text = arg;   // as typed into the first rule
                else if (step.StartsWith("pick:"))
                {
                    // "+ Add a rule" pressed, and the rule of that name picked from the list it opens
                    AddRule.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var item = AddStep.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault(m => (m.Header as string) == arg);
                    if (AddStep.ContextMenu != null) AddStep.ContextMenu.IsOpen = false;
                    item?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                else if (step.StartsWith("preset:"))
                {
                    var owner = AddRule.Children.OfType<Button>().Single(b => Equals(b.Content, "Presets…"));
                    var menu = PresetMenu(owner);
                    var groups = menu.Items.OfType<MenuItem>().ToArray();
                    var preset = groups.SelectMany(group => group.Items.OfType<MenuItem>()).Single(p => Equals(p.Header, arg));
                    RenderReport.Add($"Presets: {groups.Length} submenus, {groups.Sum(g => g.Items.Count)} recipes. Picked {arg}.");
                    preset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                else if (step.StartsWith("options:") && int.TryParse(arg, out int ruleRow) && ruleRow >= 1 && ruleRow <= Rules.Count)
                {
                    // the "Options" button of that rule (1: the first) clicked: what is under it shows, or folds away again
                    SelectRule(ruleRow - 1);
                    var options = Descend(RuleRows).OfType<Button>().FirstOrDefault(b => b.Name == "RuleOptions");
                    options?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                else if (step.StartsWith("drop:") && int.TryParse(arg, out int goes) && goes >= 1 && goes <= Rules.Count)
                {
                    // that rule's "Remove rule" clicked
                    SelectRule(goes - 1);
                    RemoveRule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (step == "clear-rules")
                    AddRule.Children.OfType<Button>().Single(b => Equals(b.Content, "Clear rules"))
                        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                else if (step == "preview-all" && _shown?.Pending > 0 && RenameBtn.IsEnabled)
                    RenameBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else if (step.StartsWith("select:") && int.TryParse(arg, out int selected)) List.SelectedIndex = selected - 1;
                else if (step == "run" || step == "cancel-run")
                {
                    string accept = "Rename " + Files(_shown?.Ready ?? 0);
                    var answer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    answer.Tick += (s, e) =>
                    {
                        var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == accept + "?");
                        if (dialog == null) return;
                        var buttons = Descend(dialog).OfType<Button>().ToList();
                        bool safe = buttons.Any(b => b.IsCancel && b.IsDefault);
                        buttons.First(b => Equals(b.Content, step == "run" && safe ? accept : "Cancel"))
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        answer.Stop();
                    };
                    answer.Start();
                    Rename_Click(null, null);
                    await Settled();
                    answer.Stop();
                }
                else if (step == "undo") Undo_Click(null, null);
                else if (step.StartsWith("leave:"))
                {
                    // to another page (and "leave:rename" back here): the scan is brought up to date on the way, if files of it were renamed
                    _main.ShowView(arg);
                    await Task.Delay(200);
                    for (int i = 0; i < 600 && _main.IsBusy; i++) await Task.Delay(50);
                }
                await Task.Delay(40);
                await Settled();
                var p = _shown;
                var t = AppState.I.Tree;
                int last = _list.Count - 1;
                RenderReport.Add($"{step}: {_list.Count} listed, first \"{(last >= 0 ? _list.Name[0] : "")}\", last \"{(last >= 0 ? _list.Name[last] : "")}\"; {Summary.Text}" +
                                 (p != null ? $" [{p.State.Count(s => s == FileState.Renamed)} renamed, {p.State.Count(s => s == FileState.Failed)} failed]" : "") +
                                 (p?.Pending > 0 ? $" [{p.Pending} pending, {RenameBtn.Content}]" : "") +
                                 (t != null && last >= 0 ? $" [the scan {(t.FindByPath(_list.PathOf(last)) >= 0 ? "has" : "DOES NOT have")} the last file under this name]" : "") +
                                 (step.StartsWith("clicks:") && FindName(arg) is GridViewColumn col ? $" [header \"{col.Header}\"]" : "") +
                                 (step.StartsWith("pick:") || step.StartsWith("preset:") || step.StartsWith("options:") || step.StartsWith("drop:") || step == "clear-rules"
                                     ? $" [rules: {string.Join(", ", Rules.Select(r => r.Kind))}; options on show: {string.Join(", ", Descend(RuleRows).OfType<CheckBox>().Where(c => c.IsVisible && c.Content is string).Select(c => c.Content))}]" : ""));
            }
        }

        /// <summary>Everything drawn below an element, itself first.</summary>
        static IEnumerable<DependencyObject> Descend(DependencyObject parent)
        {
            yield return parent;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
                foreach (var below in Descend(System.Windows.Media.VisualTreeHelper.GetChild(parent, i))) yield return below;
        }

        static GridViewColumnHeader HeaderOf(DependencyObject parent, GridViewColumn column)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is GridViewColumnHeader h && ReferenceEquals(h.Column, column)) return h;
                var found = HeaderOf(child, column);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>What the steps of the last <see cref="PrepareForRender"/> did, a line each.</summary>
        internal static readonly List<string> RenderReport = new List<string>();
#endif
    }

#if TESTS
    public partial class RenameView : IRenderPrep { }
#endif
}
