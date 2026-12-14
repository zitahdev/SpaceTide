using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    internal partial class PermissionReportDialog : UserControl
    {
        readonly int PageSize = Settings.Current.PageSize(PagedList.Permissions);
        readonly Window _window;
        readonly FileTree _tree;
        readonly int[] _nodes;
        PermissionReport _report;
        PermissionReport.MatchesView _matches;
        CancellationTokenSource _read, _lookup, _filter, _export;
        readonly TypingPace _pace = new TypingPace(150);
        int _page;
        DateTime _readAt;
        bool _clearing;

        internal static void Show(Window owner, FileTree tree, int[] nodes)
        {
            var view = Create(owner, tree, nodes);
            view._window.Show();
            view.Read();
        }

        static PermissionReportDialog Create(Window owner, FileTree tree, int[] nodes)
        {
            var w = Dialogs.NewWindow(owner, "Permission report");
            double scale = MainWindow.UiScale;
            var view = new PermissionReportDialog(w, tree, nodes);
            w.SizeToContent = SizeToContent.Manual;
            w.ResizeMode = ResizeMode.CanResizeWithGrip;
            w.Width = Math.Min(1016 * scale, SystemParameters.WorkArea.Width);
            w.Height = Math.Min(635 * scale, SystemParameters.WorkArea.Height);
            w.MinWidth = Math.Min(705 * scale, w.Width);
            w.MinHeight = Math.Min(500 * scale, w.Height);
            w.Content = Dialogs.Shadowed(new Border { Style = V.StyleOf("Card"), Padding = new Thickness(18),
                Margin = new Thickness(16), LayoutTransform = new ScaleTransform(scale, scale), Child = view });
            w.KeyDown += (s, e) => { if (e.Key == Key.Escape) w.Close(); };
            w.Closed += (s, e) => { view._read?.Cancel(); view._lookup?.Cancel(); view._filter?.Cancel(); view._export?.Cancel(); };
            return view;
        }

        PermissionReportDialog(Window window, FileTree tree, int[] nodes)
        {
            _window = window; _tree = tree; _nodes = nodes;
            InitializeComponent();
            PathCopy.Attach<Row>(Results, row => row.Path);
            HeaderHost.Content = Dialogs.Header(window.Title, window.Close);
            Location.Text = nodes.Length == 1 ? tree.GetPath(nodes[0]) : $"{nodes.Length:N0} selected items";
            Location.ToolTip = Location.Text;
            bool folder = nodes.Length == 1 && tree.IsDir(nodes[0]) && !tree.Has(nodes[0], NodeFlags.Junction);
            (folder ? Children : Selected).IsChecked = true;
            ScopePicker.IsEnabled = folder;
            foreach (var choice in ScopePicker.Choices) choice.Checked += (s, e) => Read();
            Account.FilterChanged += (s, e) => Apply(true);
            OwnerSearch.FilterChanged += (s, e) => Apply(true);
            foreach (var picker in new[] { Origin, Access, Rights, State })
                foreach (var choice in picker.Choices) choice.Checked += (s, e) => Apply(false);
        }

        static int Index(Picker p) => p.Choices.IndexOf(p.Choices.First(c => c.IsChecked == true));
        void Filters_Click(object sender, RoutedEventArgs e)
        {
            FilterPanel.Visibility = FilterPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        }

        void ResetFilters()
        {
            _clearing = true;
            Account.Clear(); OwnerSearch.Clear();
            foreach (var picker in new[] { Origin, Access, Rights, State }) picker.Choices[0].IsChecked = true;
            _clearing = false;
            Apply(false);
        }

        static (string, Action, string) ActiveChoice(Picker picker)
        {
            int selected = Index(picker);
            return (selected == 0 ? null : picker.Choices[selected].Content as string,
                () => picker.Choices[0].IsChecked = true, null);
        }
        void Refresh_Click(object sender, RoutedEventArgs e) => Read();
        void Stop_Click(object sender, RoutedEventArgs e)
        {
            Status.Text = "Stopping…";
            _read?.Cancel(); _export?.Cancel();
        }

        async void Read()
        {
            _read?.Cancel(); _lookup?.Cancel(); _filter?.Cancel();
            using var current = new CancellationTokenSource();
            _read = current;
            var scope = (PermissionReport.Scope)Index(ScopePicker);
            using var reading = Loading.Begin(this, "Reading permissions", report: false);
            var progress = new PermissionReport.Progress();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            timer.Tick += (s, e) =>
            {
                if (_read != current || current.IsCancellationRequested) { timer.Stop(); return; }
                int total = Volatile.Read(ref progress.Total), done = Volatile.Read(ref progress.Done);
                if (total > 0)
                {
                    string time = reading.Report(done / (double)total);
                    Status.Text = $"Read {done:N0} of {total:N0}" + (time.Length > 0 ? " · " + time : "");
                }
            };
            _matches = null; _report = null; Results.ItemsSource = null;
            Count.Text = ""; Pages.Visibility = Visibility.Collapsed; DetailPane.Visibility = Visibility.Hidden;
            Status.Text = "Reading permissions…"; Message.Text = "";
            Save.IsEnabled = Inspect.IsEnabled = Previous.IsEnabled = Next.IsEnabled = false;
            Stop.Visibility = Visibility.Visible;
            timer.Start();
            try
            {
                bool names = Settings.Current.ResolvePermissionAccounts;
                var data = await Task.Run(() => PermissionReport.Read(_tree, _nodes, scope, false, progress, current.Token));
                if (current.IsCancellationRequested) return;
                _report = data;
                _readAt = DateTime.Now;
                Apply(false);
                if (names) Resolve(data);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!current.IsCancellationRequested) { Status.Text = ""; Message.Text = ex.GetBaseException().Message; } }
            finally
            {
                timer.Stop();
                if (_read == current)
                {
                    if (current.IsCancellationRequested) Status.Text = "Report stopped.";
                    _read = null;
                    Stop.Visibility = Visibility.Collapsed;
                }
            }
        }

        async void Resolve(PermissionReport data)
        {
            using var current = new CancellationTokenSource();
            using var lookup = Loading.Begin(this, "Looking up account names", report: false, delayBar: true);
            _lookup = current;
            LookupStatus.Visibility = Visibility.Visible;
            try
            {
                var named = await Task.Run(() => data.WithAccountNames(current.Token));
                if (!current.IsCancellationRequested && named != data)
                {
                    _report = named;
                    if (_export == null) Apply(false, preservePosition: true);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (_lookup == current) { _lookup = null; LookupStatus.Visibility = Visibility.Collapsed; }
            }
        }

        async void Apply(bool typing, bool preservePosition = false)
        {
            if (_clearing) return;
            _filter?.Cancel();
            var report = _report;
            if (report == null) return;
            using var current = new CancellationTokenSource();
            _filter = current;
            int previousPage = preservePosition ? _page : 0;
            int selectedNode = preservePosition && Results.SelectedItem is Row selectedRow ? selectedRow.Node : -1;
            _matches = null; Save.IsEnabled = Inspect.IsEnabled = Previous.IsEnabled = Next.IsEnabled = false;
            var f = new PermissionReport.Filter
            {
                OwnerFilter = OwnerSearch.ReadFilter(), AccountFilter = Account.ReadFilter(),
                Owner = OwnerSearch.Text.Trim(), Account = Account.Text.Trim(), Origin = (PermissionReport.Source)Index(Origin),
                Access = Index(Access) switch { 1 => AceQualifier.AccessAllowed, 2 => AceQualifier.AccessDenied, _ => (AceQualifier?)null },
                Permission = (PermissionReport.Right)Index(Rights), ProtectedOnly = Index(State) == 1, ErrorsOnly = Index(State) == 2,
            };
            int active = (f.Owner.Length > 0 ? 1 : 0) + (f.Origin != PermissionReport.Source.All ? 1 : 0)
                + (f.Access.HasValue ? 1 : 0) + (f.Permission != PermissionReport.Right.Any ? 1 : 0) + (Index(State) != 0 ? 1 : 0);
            FilterButton.Content = active == 0 ? "Filters" : $"Filters ({active})";
            ActiveFilters.Show(ResetFilters, ActiveChoice(Origin), ActiveChoice(Access), ActiveChoice(Rights), ActiveChoice(State),
                (f.Owner.Length == 0 ? null : "Owner: " + f.Owner, OwnerSearch.Clear, null),
                (f.Account.Length == 0 ? null : "Account: " + f.Account, Account.Clear, null));
            try
            {
                if ((f.OwnerFilter.Problem ?? f.AccountFilter.Problem) is string invalid) throw new FormatException(invalid);
                if (typing) await _pace.Pause(current.Token);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using var filtering = Loading.Begin(this, "Filtering permissions", report: false, delayBar: true);
                var found = await Task.Run(() => report.Find(f, current.Token), current.Token);
                _pace.Took(clock.ElapsedMilliseconds, finished: !current.IsCancellationRequested);
                if (current.IsCancellationRequested) return;
                if ((f.OwnerFilter.Problem ?? f.AccountFilter.Problem) is string problem) throw new FormatException(problem);
                _matches = found; _page = Math.Min(previousPage, Math.Max(0, found.Rows.Count - 1) / PageSize);
                ShowPage();
                if (selectedNode >= 0 && Results.Items.OfType<Row>().FirstOrDefault(r => r.Node == selectedNode) is Row keep)
                    Results.SelectedItem = keep;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (current.IsCancellationRequested) return;
                Results.ItemsSource = null;
                Count.Text = "0";
                Pages.Visibility = Visibility.Collapsed;
                Message.Text = ex.Message;
                Status.Text = "";
            }
            finally { if (_filter == current) _filter = null; }
        }

        sealed class Row
        {
            public int Node { get; set; }
            public string Name { get; set; }
            public string Path { get; set; }
            public string Owner { get; set; }
            public string Own { get; set; }
            public string Inherited { get; set; }
            public string State { get; set; }
            public bool Folder { get; set; }
            public bool Problem { get; set; }
            public string Note { get; set; }
            public string Description => Name + ", " + Note;
            internal PermissionReport.Profile Profile;
            public string Detail => Path + "\n" + State + (string.IsNullOrEmpty(Own) ? "" : "\nExplicit: " + Own)
                + (string.IsNullOrEmpty(Inherited) ? "" : "\nInherited: " + Inherited);
        }
        void ShowPage()
        {
            int start = _page * PageSize, total = _matches.Rows.Count;
            var rows = new Row[Math.Min(PageSize, total - start)];
            for (int i = 0; i < rows.Length; i++)
            {
                var item = _report.Items[_matches.Rows[start + i]];
                var summary = _matches.Summaries[item.Profile];
                string note = summary.ExplicitCount > 0 ? $"{summary.ExplicitCount:N0} explicit" : "";
                if (summary.InheritedCount > 0) note += (note.Length > 0 ? ", " : "") + $"{summary.InheritedCount:N0} inherited";
                if (summary.DeniedCount > 0) note += $" ({summary.DeniedCount:N0} deny " + (summary.DeniedCount == 1 ? "rule)" : "rules)");
                if (note.Length == 0) note = summary.State;
                rows[i] = new Row { Node = item.Node, Name = ExploreView.ShortName(_tree.GetName(item.Node)), Path = _tree.GetPath(item.Node), Owner = summary.Owner, Own = summary.Own,
                    Inherited = summary.Inherited, State = summary.State, Folder = _tree.IsDir(item.Node), Note = note, Profile = item.Profile,
                    Problem = item.Profile.Error != null || summary.DeniedCount > 0 };
            }
            Results.ItemsSource = rows;
            if (rows.Length > 0) { Results.SelectedIndex = 0; Results.ScrollIntoView(rows[0]); }
            Count.Text = total.ToString("N0");
            Pages.Visibility = total > PageSize ? Visibility.Visible : Visibility.Collapsed;
            Previous.IsEnabled = start > 0; Next.IsEnabled = start + rows.Length < total;
            Save.IsEnabled = total > 0 && _export == null;
            Status.Text = total > PageSize ? $"{start + 1:N0}–{start + rows.Length:N0} of {total:N0} matching items" :
                total == _report.Items.Length ? $"Permissions read at {_readAt:t}" : $"{total:N0} of {_report.Items.Length:N0} items match";
            Message.Text = total == 0 ? "No items match these filters." : "";
        }
        void Previous_Click(object sender, RoutedEventArgs e) { _page--; ShowPage(); }
        void Next_Click(object sender, RoutedEventArgs e) { _page++; ShowPage(); }
        void Selection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (DetailPane == null) return;
            if (_matches == null || !(Results.SelectedItem is Row row))
            {
                DetailPane.Visibility = Visibility.Hidden;
                Preview.ItemsSource = null;
                return;
            }
            DetailPane.Visibility = Visibility.Visible;
            Inspect.IsEnabled = true;
            ItemName.Text = row.Name; ItemName.ToolTip = row.Name;
            ItemPath.Text = row.Path; ItemPath.ToolTip = row.Path;
            var acl = row.Profile.Acl;
            DetailOwner.Text = string.IsNullOrEmpty(row.Owner) ? "Unavailable" : row.Owner;
            DetailOwner.ToolTip = acl?.Owner?.Value;
            DetailState.Text = acl == null ? "Unavailable" : acl.InheritanceEnabled ? "Enabled" : "Disabled";
            var rules = acl?.Entries.Where(rule => _report.Matches(rule, _matches.Filter)).ToArray() ?? Array.Empty<FilePermissions.Entry>();
            foreach (var rule in rules) if (rule.Identity != null) rule.SetAccount(_report.Name(rule.Identity));
            RulesTitle.Text = (_matches.Filter.HasRuleFilter ? "Matching rules" : "Access rules") + $" ({rules.Length:N0})";
            RuleMessage.Text = row.Profile.Error ?? acl?.EmptyMessage ?? "";
            RuleMessage.Visibility = RuleMessage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Preview.ItemsSource = rules;
        }
        void Inspect_Click(object sender, RoutedEventArgs e)
        {
            if (_matches != null && Results.SelectedItem is Row r)
                PermissionsDialog.Show(_window, _tree, r.Node, r.Path);
        }

        async void Save_Click(object sender, RoutedEventArgs e)
        {
            var data = _report;
            var matches = _matches;
            if (data == null || matches == null || _export != null) return;
            var dialog = new SaveFileDialog { Title = "Export matching permission entries", FileName = "SpaceTide permissions",
                Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|HTML (*.html)|*.html|Text (*.txt)|*.txt", AddExtension = true, OverwritePrompt = true };
            if (dialog.ShowDialog(_window) != true) return;
            string file = dialog.FileName;
            using var current = new CancellationTokenSource();
            _export = current;
            Refresh.IsEnabled = ScopePicker.IsEnabled = Account.IsEnabled = FilterButton.IsEnabled = Filters.IsEnabled = Save.IsEnabled = false;
            Stop.Visibility = Visibility.Visible;
            Status.Text = "Writing permission report…";
            try
            {
                using var exporting = Loading.Begin(this, "Exporting permissions", report: false);
                await Task.Run(() => PermissionExport.Write(file, data, matches, current.Token));
                Status.Text = "Saved " + Path.GetFileName(file);
            }
            catch (OperationCanceledException) { Status.Text = "Export stopped."; }
            catch (Exception ex) { if (_window.IsVisible) Dialogs.Info(_window, "Could not export permissions", ex.Message); }
            finally
            {
                _export = null;
                Stop.Visibility = Visibility.Collapsed;
                ScopePicker.IsEnabled = _nodes.Length == 1 && _tree.IsDir(_nodes[0]) && !_tree.Has(_nodes[0], NodeFlags.Junction);
                Account.IsEnabled = FilterButton.IsEnabled = Save.IsEnabled = Filters.IsEnabled = Refresh.IsEnabled = true;
                if (_report != data && _window.IsVisible) Apply(false);
            }
        }
    }
}
