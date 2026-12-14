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
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Breakdown by file category and extension of the scan or an explicitly chosen folder.
    /// </summary>
    public sealed class FileTypesView : UserControl, IActivatable, IDetachable, IFolderTarget
    {
        Action _unwatch;

        /// <summary>Stops listening to the scan (the page is being replaced).</summary>
        public void Detach()
        {
            _unwatch?.Invoke();
            _columns.Detach();
        }

        internal sealed class Agg
        {
            public long Bytes;
            public int Count;
            public int Sample;
        }

        readonly MainWindow _main;
        readonly Grid _root = new Grid();
        readonly Grid _page = new Grid();
        readonly ContentControl _empty = new ContentControl { Visibility = Visibility.Collapsed };
        readonly DonutChart _donut = new DonutChart { Width = 300, Height = 300 };
        readonly StackPanel _legend = new StackPanel { Margin = V.Space(top: 18) };
        readonly ListView _table = new ListView { Cursor = System.Windows.Input.Cursors.Hand };
        readonly GridColumns _columns;
        readonly HeaderSort _sort;
        readonly TextBlock _subtitle;
        readonly LocationButton _locations = new LocationButton();
        internal FrameworkElement LocationControl => _locations;
        int _scope = -1;
        readonly BrowseScope _location = new BrowseScope();
        internal BrowseScope LocationScope => _location;

        public sealed class ExtRow
        {
            public string Ext { get; set; }
            public string TypeName { get; set; }
            public Brush Chip { get; set; }
            public string SizeText { get; set; }
            /// <summary>The bar and the rest of its track, as shares of the column: the bar is as long as the list has room for.</summary>
            public GridLength BarPart { get; set; }
            public GridLength BarRest { get; set; }
            public string FilesText { get; set; }
            public string AvgText { get; set; }
            public string ExtKey { get; set; }
            public long Bytes, Average;     // what the columns sort by
            public int Files;
        }

        FileTree _tree;
        int _sizeFormat;
        int _version = -1;
        int _request;   // counts started; only the newest one's answer is shown

        public FileTypesView(MainWindow main)
        {
            _main = main;
            Content = _root;
            var page = _page;
            page.SetResourceReference(MarginProperty, "ListMargin");
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            // laid out as Largest files is, which shows the same folder: the title, under it the folder - one button
            // per folder of its path (a click widens it) - and beside both the way to pick another
            var head = new StackPanel();
            head.Children.Add(V.Text("File types", "H1"));
            var where = new DockPanel { Margin = V.Space(top: 4, bottom: 10) };
            _locations.Click += (s, e) => _main.ChooseLocations("types", _location.Target);
            where.Children.Add(_locations);
            _subtitle = V.Text("", "Sub");
            _subtitle.VerticalAlignment = VerticalAlignment.Center;
            where.Children.Add(_subtitle);
            head.Children.Add(where);
            page.Children.Add(head);

            var body = new Grid();
            var chartColumn = new ColumnDefinition { Width = new GridLength(380) };
            body.ColumnDefinitions.Add(chartColumn);
            // on a small window the chart gives the table some of its room
            body.SizeChanged += (s, e) =>
            {
                double w = Math.Max(300, Math.Min(380, Math.Floor(body.ActualWidth * 0.34)));
                if (Math.Abs(chartColumn.Width.Value - w) < 1) return;
                chartColumn.Width = new GridLength(w);
                _donut.Width = _donut.Height = w - 80;
            };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(body, 1);
            var left = new Border { Style = V.StyleOf("Card") };
            var ls = new StackPanel();
            ls.Children.Add(_donut);
            ls.Children.Add(_legend);
            left.Child = new ScrollViewer { Content = ls, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            body.Children.Add(left);
            var right = new Border { Style = V.StyleOf("Card"), Padding = new Thickness(0) };
            var view = (GridView)Application.LoadComponent(new Uri("/SpaceTide;component/UI/Views/FileTypeRow.xaml", UriKind.Relative));
            _table.View = view;
            var cols = view.Columns;
            _columns = new GridColumns(_table, "types")
                .Add(cols[0], "ext", min: 110, max: 210, texts: () => _rowsShown.Select(r => r.Ext), semiBold: true, pad: 50)
                .Add(cols[1], "type", min: 116, max: 190, texts: () => _rowsShown.Select(r => r.TypeName))
                .Add(cols[2], "size", min: 84, max: 120, texts: () => _rowsShown.Select(r => r.SizeText), semiBold: true)
                .Add(cols[3], "bar")
                .Add(cols[4], "files", min: 70, max: 120, texts: () => _rowsShown.Select(r => r.FilesText))
                .Add(cols[5], "avg", min: 84, max: 120, texts: () => _rowsShown.Select(r => r.AvgText));
            _sort = new HeaderSort(_table, (key, descending) => ApplySort())
                .Column(cols[0], "ext", descendingFirst: false)
                .Column(cols[1], "type", descendingFirst: false)
                .Column(cols[2], "size", descendingFirst: true)
                .Column(cols[3], "share", descendingFirst: true)
                .Column(cols[4], "files", descendingFirst: true)
                .Column(cols[5], "avg", descendingFirst: true);
            _sort.Set("size", true);
            var menu = _table.ContextMenu = new ContextMenu();
            var copy = new MenuItem { Header = "Copy extension", InputGestureText = "Ctrl+C" };
            var details = new MenuItem { Header = "Copy row", InputGestureText = "Ctrl+Shift+C" };
            menu.Items.Add(copy);
            menu.Items.Add(details);
            _table.ContextMenuOpening += (s, e) => e.Handled = !ToolList.PickRowAt(_table, e);
            void Copy(bool fullRow)
            {
                if (!(_table.SelectedItem is ExtRow row)) return;
                Actions.CopyText(fullRow ? string.Join("\t", row.Ext, row.TypeName, row.SizeText, row.FilesText, row.AvgText) : row.Ext, _main);
            }
            copy.Click += (s, e) => Copy(false);
            details.Click += (s, e) => Copy(true);
            _table.KeyDown += (s, e) =>
            {
                var mods = Keyboard.Modifiers;
                if (e.Key != Key.C || mods != ModifierKeys.Control && mods != (ModifierKeys.Control | ModifierKeys.Shift)) return;
                e.Handled = true;
                Copy(mods != ModifierKeys.Control);
            };
            _table.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (ListSelection.ItemAt(_table, e)?.Content is ExtRow row && row.ExtKey != null) OpenExtension(row.ExtKey);
            };
            right.Child = _table;
            Grid.SetColumn(right, 2);
            body.Children.Add(right);
            page.Children.Add(body);
            _root.Children.Add(page);
            _root.Children.Add(_empty);
            _unwatch = AppState.I.Watch(onData: () => { if (IsVisible) Activated(); });
        }

        List<ExtRow> _rowsShown = new List<ExtRow>();

        void ApplySort()
        {
            if (_rowsShown.Count == 0) return;
            bool d = _sort.Descending;
            IEnumerable<ExtRow> r;
            switch (_sort.Key)
            {
                case "ext": r = d ? _rowsShown.OrderByDescending(x => x.Ext, StringComparer.CurrentCultureIgnoreCase) : _rowsShown.OrderBy(x => x.Ext, StringComparer.CurrentCultureIgnoreCase); break;
                case "type": r = d ? _rowsShown.OrderByDescending(x => x.TypeName, StringComparer.CurrentCultureIgnoreCase) : _rowsShown.OrderBy(x => x.TypeName, StringComparer.CurrentCultureIgnoreCase); break;
                case "files": r = d ? _rowsShown.OrderByDescending(x => x.Files) : _rowsShown.OrderBy(x => x.Files); break;
                case "avg": r = d ? _rowsShown.OrderByDescending(x => x.Average) : _rowsShown.OrderBy(x => x.Average); break;
                default: r = d ? _rowsShown.OrderByDescending(x => x.Bytes) : _rowsShown.OrderBy(x => x.Bytes); break;
            }
            _rowsShown = r.ToList();
            _table.ItemsSource = _rowsShown;
        }

        /// <summary>False while the breakdown is being computed (used by the timing harness).</summary>
        public bool IsReady { get; private set; } = true;

        public async void Activated()
        {
            IsReady = false;
            try { await ActivatedCore(); }
            finally { IsReady = true; }
        }

        async Task ActivatedCore()
        {
            var t = AppState.I.Tree;
            if (t == null)
            {
                _page.Visibility = Visibility.Collapsed;
                _empty.Visibility = Visibility.Visible;
                _empty.Content = V.NeedScan(_main, "Nothing scanned yet", "Scan a drive to see which kinds of files take the most space.", "types");
                _tree = null;
                _request++;
                _locations.SetTarget(null);
                return;
            }
            _page.Visibility = Visibility.Visible;
            _empty.Visibility = Visibility.Collapsed;
            int scope = _location.Resolve(t);
            if (t == _tree && t.Version == _version && _sizeFormat == Format.SizeFormatKey && scope == _scope) return;
            _tree = t;
            _version = t.Version;
            _sizeFormat = Format.SizeFormatKey;
            _scope = scope;
            _locations.SetFolder(t, scope, SetFolder);
            _subtitle.Text = "Choose a category or extension to open its files in Largest files.";
            var cats = new long[16];
            Dictionary<ulong, Agg> exts = null;
            using var loading = Loading.Begin(this, "Counting files by type");
            int request = ++_request;
            await Task.Run(() => exts = Aggregate(t, scope, cats));
            // a later count started meanwhile (another folder, a newer scan): its answer is the one to show, however
            // long this one took
            if (request != _request) return;
            long total = cats.Sum();

            _donut.SetSlices(FileTypes.All.Select(c => new DonutChart.Slice { Value = cats[(int)c], Color = Visuals.FromArgb(FileTypes.Color(c)), Label = FileTypes.Name(c) }),
                "in files", Format.Bytes(total));
            _legend.Children.Clear();
            foreach (var c in FileTypes.All.OrderByDescending(c => cats[(int)c]))
            {
                if (cats[(int)c] <= 0) continue;
                var row = new Grid { Margin = V.Space(top: 3, bottom: 3), Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new LayoutBorder(3) { Width = 10, Height = 10, Background = Visuals.CategoryBrush(c), VerticalAlignment = VerticalAlignment.Center });
                // one word, as in the table and the Largest files filters; the full name on hover
                var name = V.Text(FileTypes.ShortName(c));
                row.ToolTip = FileTypes.Name(c);
                Grid.SetColumn(name, 1);
                row.Children.Add(name);
                var val = V.Text(Format.Bytes(cats[(int)c]) + " (" + Format.Percent(cats[(int)c] / (double)Math.Max(1, total)) + ")", brush: V.Res("Text2"));
                Grid.SetColumn(val, 2);
                row.Children.Add(val);
                var cat = c;
                row.MouseLeftButtonUp += (s, e) => OpenCategory(cat);
                _legend.Children.Add(row);
            }

            var rows = new List<ExtRow>(exts.Count);
            foreach (var kv in exts.OrderByDescending(k => k.Value.Bytes))
            {
                var a = kv.Value;
                var cat = kv.Key <= 1 ? FileCategory.Other : FileTypes.Of(t, a.Sample);
                string extension = kv.Key > 1 ? t.GetExtension(a.Sample) : null;
                rows.Add(new ExtRow
                {
                    Ext = kv.Key == 1 ? "(no extension)" : kv.Key == 0 ? "(other)" : "." + extension,
                    TypeName = FileTypes.ShortName(cat),
                    Chip = Visuals.CategoryBrush(cat),
                    SizeText = Format.Bytes(a.Bytes),
                    BarPart = new GridLength(Math.Max(0, Math.Min(1, a.Bytes / (double)Math.Max(1, total) * 4)), GridUnitType.Star),
                    BarRest = new GridLength(1 - Math.Max(0, Math.Min(1, a.Bytes / (double)Math.Max(1, total) * 4)), GridUnitType.Star),
                    FilesText = a.Count.ToString("N0"),
                    AvgText = Format.Bytes(a.Bytes / Math.Max(1, a.Count)),
                    ExtKey = extension,
                    Bytes = a.Bytes,
                    Files = a.Count,
                    Average = a.Bytes / Math.Max(1, a.Count),
                });
            }
            _rowsShown = rows;
            if ((_sort.Key == "size" || _sort.Key == "share") && _sort.Descending || rows.Count == 0) _table.ItemsSource = rows;
            else ApplySort();
            _columns.ContentChanged();
        }

        /// <summary>Looks at one folder (from Explore's "File types", or a folder of the path above the chart).</summary>
        public void SetFolder(int node)
        {
            var t = AppState.I.Tree;
            if (t == null || node < 0 || node >= t.Count) return;
            if (!t.IsDir(node)) node = t.Parent[node];
            if (node < 0) return;
            _location.Set(t, node);
            if (IsVisible) Activated();
            _main.UpdateNavigation();
        }

        void OpenCategory(FileCategory c)
        {
            _main.ShowLargestFilesIn(_scope);   // the same folder
            _main.GetView<LargestFilesView>("files")?.ShowCategory(c);
        }

        void OpenExtension(string ext)
        {
            _main.ShowLargestFilesIn(_scope);   // the same folder
            _main.GetView<LargestFilesView>("files")?.ShowExtension(ext);
        }

        internal static Dictionary<ulong, Agg> Aggregate(FileTree t, int scope, long[] cats)
        {
            var map = new Dictionary<ulong, Agg>();
            var metric = t.MetricArray;
            var selection = NameSearch.FolderScope.ForFolder(t, scope);
            var reach = selection == null && !t.AllReachable ? t.Reachable() : null;
            var nodes = selection?.Nodes;
            var bits = selection?.Bits;
            int end = nodes?.Length ?? t.Count;
            if (end == 0) return map;
            int chunk = end < 65536 ? 4096 : 65536;
            var sync = new object();
            System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, end, chunk),
                () => Tuple.Create(new Dictionary<ulong, Agg>(), new long[16]),
                (range, state, local) =>
                {
                    var lm = local.Item1;
                    var lc = local.Item2;
                    for (int i = range.Item1; i < range.Item2; i++)
                    {
                        int n = nodes == null ? i : nodes[i];
                        if (reach != null && !reach[n] || bits != null && (bits[n >> 5] & (1u << n)) == 0) continue;
                        var f = t.Flags[n];
                        if ((f & (NodeFlags.Directory | NodeFlags.LinkDuplicate)) != 0) continue;
                        long m = metric[n];
                        var c = FileTypes.Of(t, n, out ulong key);
                        if ((f & NodeFlags.Metadata) != 0) c = FileCategory.System;
                        lc[(int)c] += m;
                        if (!lm.TryGetValue(key, out var a)) lm[key] = a = new Agg { Sample = n };
                        if (n < a.Sample) a.Sample = n;
                        a.Bytes += m;
                        a.Count++;
                    }
                    return local;
                },
                local =>
                {
                    lock (sync)
                    {
                        for (int i = 0; i < 16; i++)
                            cats[i] += local.Item2[i];
                        foreach (var kv in local.Item1)
                        {
                            if (!map.TryGetValue(kv.Key, out var a)) map[kv.Key] = a = new Agg { Sample = kv.Value.Sample };
                            if (kv.Value.Sample < a.Sample) a.Sample = kv.Value.Sample;
                            a.Bytes += kv.Value.Bytes;
                            a.Count += kv.Value.Count;
                        }
                    }
                });
            return map;
        }
    }
}
