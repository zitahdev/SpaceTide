using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Programs;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>How much room Explore's chart has: its card on the page, the whole window, or the whole screen.</summary>
    public enum ChartRoom { Page, Window, Screen }

    public partial class ExploreView : UserControl, IDetachable, IThemeAware
    {
        readonly TreeRowList _rows = new TreeRowList();
        bool _suppress;
        int _treeVersion;
        SizeMetric _treeMetric;
        bool _ready;
        bool _firstLayout = true;
        IFolderChart[] _charts;                 // in the order of ChartKind
        GridColumns _columns;
        ChartKind _kind = ChartKind.Sunburst;
        // the scan through Explore's filters, when any are on (AppState's own otherwise)
        static ExploreScope S => ExploreScope.I;

        /// <summary>Raised when the user asks to look for duplicates inside a folder.</summary>
        public event Action<int> FindDuplicatesRequested;

        /// <summary>Raised when the user asks for the largest files inside a folder.</summary>
        public event Action<int> LargestFilesRequested;
        public event Action<int> FileTypesRequested;

        // Files need neither a folder chevron nor the treemap zoom outline.
        sealed class TreeCells : DataTemplateSelector
        {
            public DataTemplate Entry, File, Location;
            public override DataTemplate SelectTemplate(object item, DependencyObject container)
            {
                if (item is TreeRow row)
                {
                    if (row.ScanStatus != null) return Location;
                    if (File != null && !row.CanOpen) return File;
                }
                return Entry;
            }
        }

        public ExploreView()
        {
            InitializeComponent();
            MainWindow.RegisterLayout(ChartCard, on => { _arranging = on; UpdateArrangement(); }, ResetLayout);
            NameColumn.CellTemplateSelector = new TreeCells
            {
                Entry = (DataTemplate)FindResource("TreeName"), File = (DataTemplate)FindResource("FileName"),
                Location = (DataTemplate)FindResource("LiveLocationName")
            };
            // Only live locations need an extra presenter and a binding that tracks scan status.
            BarColumn.CellTemplateSelector = new TreeCells
            {
                Entry = (DataTemplate)FindResource("SizeShare"), Location = (DataTemplate)FindResource("LiveSizeShare")
            };
            _charts = new IFolderChart[] { Sunburst, Treemap, Icicle, Bars, Bubbles, Flow, Squares, Scatter, Cloud, Timeline, Sizes, Kinds, FolderMap, Pie, Pie3D };
            ApplyMainDisplays();
            BuildChartShortcuts();
            TreeDisplay.More.MinHeight = 28;
            TreeDisplay.More.Padding = V.Space(9, 0, 9, 2);
            TreeDisplay.More.Margin = V.Space(0, 2, 8, 2);
            TreeDisplay.FillMenu = items => AddDisplayChoices(items, false);
            UpdateTreeSummary();
            AddFilterChip();
            _ready = true;
            TreeList.Visibility = Visibility.Collapsed;
            Loaded += ShowFirstLayout;
            _columns = new GridColumns(TreeList, "explore")
                .Add(NameColumn, "name", min: 156, max: 300, pad: 74, texts: () => _rows.Rows.Select(r => r.Name),
                    extraPad: () => S.Tree?.LiveSession != null && (DriveList || !S.Tree.IsSet) ? 88 :
                        _rows.HasDetails ? (DriveList ? 44 : 28) : 0)
                .Add(BarColumn, "bar", min: 88)
                .Add(SizeColumn, "size", max: 240, texts: () => DriveList ? new[] {
                    Settings.Current.ExploreMeasure == TreeMeasure.Files ? Format.Count(int.MaxValue) :
                    Settings.Current.ExploreMeasure == TreeMeasure.Percentage ? "100%" : Format.Bytes(long.MaxValue) }
                    : _rows.Rows.Select(r => r.SizeText), semiBold: true)
                .Add(PercentColumn, "totalPercent")
                .Add(ParentShareColumn, "ofFolder", min: 70)
                .Add(FilesColumn, "files", max: 110, texts: () => DriveList ? new[] { Format.Count(int.MaxValue) } : _rows.Rows.Select(r => r.FilesText))
                .Add(ChangedColumn, "changed", max: 170, texts: () => DriveList ? new[] { Settings.Current.FileDates == FileDateStyle.Relative
                    ? "11 months ago" : Settings.Current.LastChange(DateTime.Now.ToFileTimeUtc()) } : _rows.Rows.Select(r => r.ModifiedText))
                .Add(RecentColumn, "recent", max: 110, texts: () => DriveList ? new[] { Format.Bytes(long.MaxValue) } : _rows.Rows.Select(r => r.RecentText));
            // a click on a header sorts each folder's contents by that column (the charts stay largest first)
            _sort = new HeaderSort(TreeList, (key, descending) =>
            {
                Settings.Current.ExploreSort = key;
                Settings.Current.ExploreDescending = descending;
                Settings.Current.Save();
                _rows.Order = SortOrder(key, descending);
                RebuildTree();
            })
                .Column(NameColumn, "name", descendingFirst: false)
                .Column(BarColumn, "share", descendingFirst: true)
                .Column(PercentColumn, "totalShare", descendingFirst: true)
                .Column(SizeColumn, "size", descendingFirst: true)
                .Column(ParentShareColumn, "parentShare", descendingFirst: true)
                .Column(FilesColumn, "files", descendingFirst: true)
                .Column(ChangedColumn, "changed", descendingFirst: true)
                .Column(RecentColumn, "recent", descendingFirst: true);
            SetUpColumns();
            var settings = Settings.Current;
            if (_sort.HasKey(settings.ExploreSort)) _sort.Set(settings.ExploreSort, settings.ExploreDescending);
            else ResetTreeSort();
            foreach (var chart in _charts) Listen(chart);
            S.TreeChanged += OnTreeChanged;
            S.FolderChanged += OnFolderChanged;
            S.SelectionChanged += OnSelectionChanged;
            S.DataChanged += OnDataChanged;
            S.AppsChanged += OnAppsChanged;
            Body.SizeChanged += (s, e) => FitPaneMinimums();
            HeightSplitter.SizeChanged += (s, e) => { if (e.HeightChanged) FitPaneMinimums(); };
            Splitter.SizeChanged += (s, e) => { if (e.WidthChanged) FitPaneMinimums(); };
            SizeChangedEventHandler fitLegendWidth = (s, e) => { if (e.WidthChanged) FitLegend(); };
            ChartFooter.SizeChanged += fitLegendWidth;
            ChartActions.SizeChanged += fitLegendWidth;
            ChartCard.SizeChanged += (s, e) => FitChartFooter();
            ChartTools.SizeChanged += (s, e) => { if (e.WidthChanged) FitToolbar(); };
            ChartSplit.SizeChanged += ChartSplit_SizeChanged;
            ApplyToolbarMode();
            ApplyPaneLayout();
            RestorePanels();
            // The folder change below builds the legend with the restored chart and colours.
            ShowChart(Settings.Current.Chart, updateLegend: S.Tree == null);
            if (S.Tree != null) OnTreeChanged();
            TreeList.ItemsSource = _rows.Rows;
            if (S.Tree != null) OnFolderChanged();
            else ShowEmptyState(true);
        }

        async void ShowFirstLayout(object sender, RoutedEventArgs e)
        {
            // Building the page, drawing its chart and realizing its file rows each cost a layout pass on
            // the first visit. Let navigation, keyboard input and Stop run between those passes.
            Loaded -= ShowFirstLayout;
            await Dispatcher.Yield(DispatcherPriority.Background);
            _firstLayout = false;
            if (S.Tree != null)
            {
                Body.Visibility = Visibility.Visible;
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            TreeList.Visibility = Visibility.Visible;
            if (TreeList.SelectedItem != null) TreeList.ScrollIntoView(TreeList.SelectedItem);
        }

        /// <summary>Simple view uses the compact chart header with the display options in its menu.</summary>
        public void ApplySimple() => ApplyToolbarMode();

        void ApplyToolbarMode()
        {
            Switches.Visibility = ExportBtn.Visibility = Settings.Current.Simple ? Visibility.Collapsed : Visibility.Visible;
            UpdateChartHeader();
            FitLegend();
        }

        internal void UpdateScanStates() => _rows.UpdateScanStates();

        // A scan replaces these rows repeatedly. Size the columns for their units, independently of which drive is ready.
        static bool DriveList => S.Tree?.IsSet == true && S.ExploreRoot == S.Tree.Root;

        bool CompactToolbar => ChartCard.ActualWidth < 640;
        void FitToolbar(bool settled = false)
        {
            if (MainHeading.Visibility == Visibility.Visible)
            {
                if (_fullScreenPanel == null) FitPanelPicker(_mainPicker, _kind);
                return;
            }
            bool compact = CompactToolbar;
            bool overflow = ChartCard.ActualWidth < 465;
            ColourPicker.Caption = ChartCard.ActualWidth < 310 || !overflow && ChartCard.ActualWidth < 535 ? "" : Words.Get("Color");
            NamesToggle.Visibility = FullToggle.Visibility = ChartToolDivider.Visibility =
                overflow ? Visibility.Collapsed : Visibility.Visible;
            ChartCaption.Visibility = ChartCard.ActualWidth >= 680 ? Visibility.Visible : Visibility.Collapsed;
            ChartShortcuts.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            ColourPicker.Visibility = _kind != ChartKind.FolderMap ? Visibility.Visible : Visibility.Collapsed;
            UpdateChartButton();
            // Reserve Add and Close before fitting the optional controls. The settings menu carries all of them.
            _freeSpaceInMenu = overflow;
            AddChartBtn.Visibility = _room == ChartRoom.Screen ? Visibility.Collapsed : Visibility.Visible;
            AddChartBtn.Content = Words.Get("Add chart");
            UpdateFreeSpaceToggle();
            if (Switches.Visibility != Visibility.Visible || ChartTools.ActualWidth <= 0) return;
            var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
            double room = ChartTools.ActualWidth;
            if (LeaveFullBtn.Visibility == Visibility.Visible)
            {
                LeaveFullBtn.Measure(any);
                room -= LeaveFullBtn.DesiredSize.Width;
            }
            if (CloseChartBtn.Visibility == Visibility.Visible)
            {
                CloseChartBtn.Measure(any);
                room -= CloseChartBtn.DesiredSize.Width;
            }
            // Once it fits, the remaining controls can stay without another measure.
            bool fitted = false;
            bool Fits()
            {
                if (fitted) return true;
                AddChartBtn.Measure(any);
                double need = AddChartBtn.DesiredSize.Width;
                foreach (UIElement item in Switches.Children)
                    if (item.Visibility == Visibility.Visible)
                    {
                        // measured afresh: a part that changed inside it (the name of the chosen chart) is not
                        // measured again through an element that did not
                        InvalidateMeasures(item);
                        item.Measure(any);
                        need += item.DesiredSize.Width;
                    }
                return fitted = need <= room;
            }
            if (ChartCaption.Visibility == Visibility.Visible && !Fits()) ChartCaption.Visibility = Visibility.Collapsed;
            if (ColourPicker.Visibility == Visibility.Visible && ColourPicker.Caption != "" && !Fits()) ColourPicker.Caption = "";
            if (FreeSpaceHost.Visibility == Visibility.Visible && !Fits())
            {
                _freeSpaceInMenu = true;
                UpdateFreeSpaceToggle();
            }
            if (ColourPicker.Visibility == Visibility.Visible && !Fits()) ColourPicker.Visibility = Visibility.Collapsed;
            if (!overflow && !Fits()) FullToggle.Visibility = Visibility.Collapsed;
            if (!overflow && !Fits()) NamesToggle.Visibility = ChartToolDivider.Visibility = Visibility.Collapsed;
            if (!Fits())
            {
                AddChartBtn.Content = "";
                if (!Fits()) ChartMenuName.Visibility = Visibility.Collapsed;
            }
            // A control first shown just now can come out a few pixels wider once drawn: if
            // the row then breaks in two, it is fitted once more with the drawn sizes.
            if (settled || _refitQueued) return;
            _refitQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _refitQueued = false;
                double line = 0;
                foreach (UIElement item in Switches.Children)
                    if (item.Visibility == Visibility.Visible) line = Math.Max(line, item.DesiredSize.Height);
                if (Switches.ActualHeight > line + 0.5) FitToolbar(settled: true);
            }), DispatcherPriority.Loaded);
        }

        bool _refitQueued;

        static void InvalidateMeasures(DependencyObject element)
        {
            if (element is UIElement e) e.InvalidateMeasure();
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(element); i < n; i++) InvalidateMeasures(VisualTreeHelper.GetChild(element, i));
        }

        bool _freeSpaceInMenu;

        void UpdateChartButton()
        {
            var chart = Charts.Of(_kind);
            bool more = !IsShortcut(_kind);
            bool showName = CompactToolbar || more;
            ChartMenuName.Text = chart.Name;
            ChartMenuName.Visibility = showName ? Visibility.Visible : Visibility.Collapsed;
            ViewMore.IsChecked = showName;
            System.Windows.Automation.AutomationProperties.SetName(ViewMore, "Choose chart. Current chart: " + chart.Name);
            ViewMoreIcon.Data = Visuals.Icon(chart.Icon);
            ViewMoreIcon.Visibility = showName ? Visibility.Visible : Visibility.Collapsed;
            ViewMore.ToolTip = Words.Get("Choose a chart or arrange shortcuts (C shows the next chart)");
        }

        Window Owner => Window.GetWindow(this);

        // ------------------------------------------------------------------ state changes

        /// <summary>Stops listening to every app-wide event (the page is being replaced): a forgotten one would keep
        /// the page, its charts and the scan they draw alive.</summary>
        /// <summary>The legend takes the palette of the new theme (the charts are drawn again by the window).</summary>
        public void ThemeChanged() => BuildLegend();

        internal void ChartAppearanceChanged(ChartKind kind)
        {
            if (kind == ChartKind.Treemap) { TreemapAppearanceChanged(); return; }
            ApplyDisplay(kind, _charts[(int)kind], DisplayFor(kind));
            foreach (var panel in _panels)
                if (panel.Kind == kind) ApplyDisplay(kind, panel.Chart, DisplayFor(kind, panel));
            if (_kind == kind) BuildLegend();
        }

        internal void TreemapAppearanceChanged()
        {
            ApplyPaneLayout();
            UpdateLegendVisibility();
            Treemap.Refresh();
            foreach (var panel in _panels)
                if (panel.Kind == ChartKind.Treemap) panel.Chart.Refresh();
            UpdateFreeSpaceToggle();
            if (_kind == ChartKind.Treemap) BuildLegend();
        }

        public void Detach()
        {
            S.TreeChanged -= OnTreeChanged;
            S.FolderChanged -= OnFolderChanged;
            S.SelectionChanged -= OnSelectionChanged;
            S.DataChanged -= OnDataChanged;
            S.AppsChanged -= OnAppsChanged;
            _rows.CancelDepth();
            _columns.Detach();
        }

        void OnAppsChanged()
        {
            _rows.RefreshAll();
            ApplyColumns(refit: true);
        }

        void OnTreeChanged()
        {
            ResetTreemapInput();
            UpdateZoomMarker();
            var t = S.Tree;
            ShowEmptyState(t == null);
            if (t == null)
            {
                _charts[(int)_kind].SetData(null, -1);
                if (_kind != ChartKind.Treemap) Treemap.SetData(null, -1);
                foreach (var panel in _panels) panel.Chart.SetData(null, -1);
                _legendEntries.Clear();
                Legend.Children.Clear();
            }
            _suppress = true;
            _treeVersion = t?.Version ?? -1;
            _treeMetric = t?.Metric ?? SizeMetric.OnDisk;
            SyncMeasure();
            _rows.Reset(t, ListRoot);
            _listLocation = S.ExploreRoot;
            _suppress = false;
            if (_rows.LiveDepth is int depth) _ = ChangeDepth(depth, restoreLive: true);
            UpdateColumnHeaders();
            _columns.ContentChanged();
        }

        void ShowEmptyState(bool empty)
        {
            if (empty) { Locations.SetTarget(null); Crumbs.Children.Clear(); SetRoom(ChartRoom.Page); }   // no scan, no chart to fill the window with
            Toolbar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            Body.Visibility = empty || _firstLayout ? Visibility.Collapsed : Visibility.Visible;
            Empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (empty && Empty.Content == null && Application.Current.MainWindow is MainWindow main)
                Empty.Content = V.NeedScan(main, Words.Get("Nothing scanned yet"), Words.Get("Scan a drive or folder to explore its files by size."), "explore");
        }

        void UpdateColumnHeaders()
        {
            var t = S.Tree;
            BarColumn.Header = Settings.Current.ExploreMeasure == TreeMeasure.Files ? Words.Get("File Proportion") : Words.Get("Size Proportion");
            SizeColumn.Header = Settings.Current.ExploreMeasure == TreeMeasure.Files ? Words.Get("File count") :
                Settings.Current.ExploreMeasure == TreeMeasure.Percentage ? Words.Get("% of parent") :
                t != null && t.Metric == SizeMetric.Logical ? Words.Get("Size") : Words.Get("On disk");
            RecentColumn.Header = t == null ? Words.Get("Recent writes") : "Last " + t.RecentDays + " days";
            ApplyColumns();   // the measure may now show what another column did
            _sort?.UpdateHeaders();
        }

        HeaderSort _sort;

        /// <summary>
        /// How a folder's children are put in order for a column; null for the scan's own order (largest first).
        /// The sort keys are read once per folder, so even a folder with 100,000 entries sorts in a moment.
        /// </summary>
        Action<FileTree, int[]> SortOrder(string key, bool descending)
        {
            if (key == "share" || key == "totalShare" || key == "parentShare") key = "size"; // siblings have the same denominators
            if (key == "size" && Settings.Current.ExploreMeasure == TreeMeasure.Files) key = "fileCount";
            if (key == "size" && descending) return null;
            return (t, a) =>
            {
                if (key == "name")
                {
                    var names = new string[a.Length];
                    for (int i = 0; i < a.Length; i++) names[i] = a[i] < 0 ? _rows.SortDetails.Get(a[i]).Name : t.GetName(a[i]);
                    ParallelSort.Sort(names, a, StringComparer.CurrentCultureIgnoreCase);   // a folder of 100,000 on all cores
                }
                else if (key == "type" || key == "app")
                {
                    // A to Z, and the entries without one (folders, or folders that are no app's) after them
                    var names = new string[a.Length];
                    for (int i = 0; i < a.Length; i++)
                    {
                        int n = a[i];
                        names[i] = n < 0 ? "" : key == "app" ? S.Apps.ForNode(n)?.Name ?? "" : t.IsDir(n) ? "" : FileTypes.Name(FileTypes.Of(t, n));
                    }
                    ParallelSort.Sort(names, a, NamedFirst);
                }
                else
                {
                    var k = new long[a.Length];
                    for (int i = 0; i < a.Length; i++)
                    {
                        int n = a[i];
                        if (n < 0)
                        {
                            k[i] = key == "size" || key == "disk" ? _rows.SortDetails.Bytes(n) : 0;
                            continue;
                        }
                        k[i] = key == "fileCount" ? (t.IsDir(n) ? t.Files[n] : 1) : key == "files" ? t.Files[n] : key == "changed" ? t.Modified[n] : key == "recent" ? (t.Recent != null ? t.Recent[n] : 0) :
                            key == "disk" ? _rows.SortDetails?.Bytes(n) ?? t.Alloc[n] : key == "logical" ? t.Size[n] :
                            key == "folders" ? t.Dirs[n] : _rows.SortDetails?.Bytes(n) ?? t.MetricOf(n);
                    }
                    Array.Sort(k, a);
                }
                if (descending) Array.Reverse(a);
            };
        }

        void OnFolderChanged()
        {
            var t = S.Tree;
            if (t == null) return;
            int f = S.Folder;
            UpdateZoomMarker();
            FollowListRoot(t);
            // Hidden charts bind to the current folder on selection. Never retain the old scan in them.
            if (_kind != ChartKind.Treemap && Treemap.HasData) Treemap.SetData(null, -1);
            GiveFolder(_charts[(int)_kind], t, f);
            foreach (var panel in _panels) GiveFolder(panel.Chart, t, f);
            BuildCrumbs();
            BuildLegend();
            SyncList(folderChanged: true);
            UpdateFullInfo();
        }

        static void GiveFolder(IFolderChart chart, FileTree t, int folder)
        {
            if (chart is TreemapChart map) map.Scanning = t.LiveSession != null;
            chart.SetData(t, folder);
        }

        void OnSelectionChanged()
        {
            if (!_steppingSelection) _reselectChildren.Clear();
            UpdateFullInfo();
            _charts[(int)_kind].SetHighlight(S.Selected);
            foreach (var panel in _panels) panel.Chart.SetHighlight(S.Selected);
            if (TreeList.SelectedItem is TreeRow r && (r.Node == S.Selected || r.IsDetail && S.Selected < 0)) return;
            // a key in the list moves on from the row it chose, at once; what the charts choose is shown once they are drawn
            if (TreeList.IsKeyboardFocusWithin) RevealAndSelect(S.Selected);
            else SyncList(folderChanged: false);
        }

        bool _listQueued, _listFolderChanged;

        /// <summary>
        /// The folder list follows the chart once the chart is drawn and the input read: revealing a row deep in a long
        /// list costs more than drawing the chart, and while the wheel or the keys move quickly only the folder they stop
        /// in is revealed.
        /// </summary>
        void SyncList(bool folderChanged)
        {
            _listFolderChanged |= folderChanged;
            if (_listQueued) return;
            _listQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(SyncListNow));
        }

        void SyncListNow()
        {
            _listQueued = false;
            bool folderChanged = _listFolderChanged;
            _listFolderChanged = false;
            var t = S.Tree;
            if (t == null || S.Folder < 0) return;
            int f = S.Folder;
            int selected = S.Selected;
            int sel = _kind == ChartKind.Treemap || t.IsAncestorOrSelf(f, selected) ? selected : f;
            if (sel >= 0 && (folderChanged || !(TreeList.SelectedItem is TreeRow shown && shown.Node == sel))) RevealAndSelect(sel);
            if (folderChanged && _openWhenReady != null)
            {
                int pending = t.FindByPath(_openWhenReady);
                if (pending >= 0 && t.ChildCount[pending] > 0 && _rows.Find(pending) is TreeRow row)
                {
                    _rows.Expand(row);
                    _openWhenReady = null;
                }
            }
        }

        void OnDataChanged()
        {
            var tree = S.Tree;
            bool metricChanged = tree != null && _treeMetric != tree.Metric;
            bool structureChanged = tree != null && _treeVersion != tree.Version;
            if (structureChanged && _treemapMenu?.IsOpen == true) _treemapMenu.IsOpen = false;
            _treeVersion = tree?.Version ?? -1;
            if (metricChanged)
            {
                _treeMetric = tree.Metric;
                _suppress = true;
                SyncMeasure();
                _suppress = false;
            }
            UpdateColumnHeaders();
            UpdateTreeSummary();
            FollowListRoot(tree);
            if (metricChanged || structureChanged) RebuildTree();
            else
            {
                _rows.RefreshAll();
                if (TreeList.SelectedItem == null) SelectVisibleAncestor();
            }
            _columns.ContentChanged();
            if (_kind != ChartKind.Treemap && Treemap.HasData) Treemap.SetData(null, -1);
            _charts[(int)_kind].Refresh();
            foreach (var panel in _panels) panel.Chart.Refresh();
            if (metricChanged) UpdateFreeSpaceToggle();
            BuildCrumbs();
            BuildLegend();
            UpdateFullInfo();
        }

        /// <summary>
        /// The top of the folder list: Explore's location, except in a scan of several drives or folders (This PC).
        /// There, once the chart is inside one of them, the path reads "This PC > G:\" and the list shows G:\ alone,
        /// never the other drives' files under that path.  Up, Back or This PC in the path list them all again.
        /// </summary>
        static int ListRoot
        {
            get
            {
                var t = S.Tree;
                int location = S.ExploreRoot, node = S.Folder;
                if (t == null || !t.IsSet || location != t.Root || node < 0 || node == location) return location;
                while (node >= 0 && t.Parent[node] != location) node = t.Parent[node];
                return node >= 0 ? node : location;
            }
        }

        int _listLocation = -1;   // the location the list was made for: moving between its drives keeps what was open

        void FollowListRoot(FileTree t)
        {
            int root = ListRoot;
            if (_rows.Root == root) return;
            if (_rows.Tree == t && _listLocation == S.ExploreRoot) _rows.Reroot(root);
            else _rows.Reset(t, root);
            _listLocation = S.ExploreRoot;
        }

        void RevealAndSelect(int node)
        {
            if (S.Tree == null || node < 0) return;
            var row = _rows.Reveal(node);
            if (row == null) return;
            _suppress = true;
            TreeList.SelectedItem = row;
            TreeList.ScrollIntoView(row);
            _suppress = false;
        }

        // ------------------------------------------------------------------ toolbar

        string _openWhenReady;
        internal void ExpandCurrentFolder()
        {
            var tree = S.Tree;
            _openWhenReady = tree?.LiveSession != null && tree.ChildCount[S.Folder] == 0 ? tree.GetPath(S.Folder) : null;
            if (_rows.Find(S.Folder) is TreeRow row) _rows.Expand(row);
        }

        void Locations_Click(object sender, RoutedEventArgs e) =>
            (Window.GetWindow(this) as MainWindow)?.ChooseLocations("explore", S.FolderTarget);


        void BuildCrumbs()
        {
            // too long for its room: the start gives way, never the folder you are in
            Dispatcher.BeginInvoke(new Action(() => CrumbScroll.ScrollToRightEnd()), System.Windows.Threading.DispatcherPriority.Loaded);
            Crumbs.Children.Clear();
            var t = S.Tree;
            if (t == null) return;
            var chain = new List<int>();
            for (int v = S.Folder; v >= 0; v = t.Parent[v])
            {
                chain.Add(v);
                if (v == S.ExploreRoot) break;
            }
            chain.Reverse();
            Locations.SetTarget(S.BrowseTarget);
            for (int i = _room == ChartRoom.Page ? 1 : 0; i < chain.Count; i++)
            {
                int node = chain[i];
                if (i > 0)
                    Crumbs.Children.Add(new System.Windows.Shapes.Path { Data = Visuals.Icon("IcChevronRight"), Width = 10, Height = 10, Stretch = Stretch.Uniform, Fill = Theme.Live("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 2, right: 2) });
                bool last = i == chain.Count - 1;
                var btn = new Button
                {
                    Style = (Style)FindResource("Ghost"),
                    Padding = _room == ChartRoom.Page ? V.Space(7, 3, 7, 5) : V.Space(7, 4, 7, 4),
                    Foreground = last ? Theme.Live("Text") : Theme.Live("Text2"),
                    FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal,
                    Content = new TextBlock { Text = node == t.Root && t.IsSet ? LocationButton.Label(t.Target) : node == t.Root ? t.RootPath : t.GetName(node), MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = last ? Theme.Live("Text") : Theme.Live("Text2") },
                    ToolTip = Format.Bytes(t.MetricOf(node)),
                };
                btn.Click += (s, e) => { S.Select(node); S.Navigate(node); };
                Crumbs.Children.Add(btn);
            }
        }

        /// <summary>The labels switch in the single-chart toolbar.</summary>
        void Names_Changed(object sender, RoutedEventArgs e)
        {
            if (_ready && !_syncingChartOptions) SetChartLabels(_kind, null, NamesToggle.IsChecked == true);
        }

        ChartRoom _room, _under;      // where the chart is, and where it was before it took the whole screen
        ChartPanel _fullScreenPanel;  // null when the main chart fills the screen

        ChartKind VisibleChartKind => _fullScreenPanel?.Kind ?? _kind;
        IFolderChart VisibleChart => _fullScreenPanel?.Chart ?? _charts[(int)_kind];

        void FullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

        void LeaveFull_Click(object sender, RoutedEventArgs e) => LeaveEnlarged();

        /// <summary>F11: the chart on the whole screen, and back to where it was.</summary>
        public void ToggleFullScreen() => ToggleFullScreen(null);

        void ToggleFullScreen(ChartPanel panel) => SetRoom(_room == ChartRoom.Screen ? _under : ChartRoom.Screen, panel);

        /// <summary>Esc: one step back - from the whole screen to where the chart was before, from the whole window
        /// to the page.  False when the chart was on the page.</summary>
        public bool LeaveEnlarged()
        {
            if (_room == ChartRoom.Page) return false;
            SetRoom(_room == ChartRoom.Screen ? _under : ChartRoom.Page);
            return true;
        }

        /// <summary>Back to the page whatever the chart filled (another page opens, the window closes).</summary>
        public void LeaveFull() => SetRoom(ChartRoom.Page);

        /// <summary>
        /// Gives the chart its card on the page, the whole window or the whole screen.  On the window or the screen
        /// the list steps aside and the main window hides what is around the page; the toolbar stays -
        /// the way up and back, the path, the chart's switches - and one line under the chart says what is selected.
        /// The chart keeps its usual selection, zoom and context menu.
        /// </summary>
        void SetRoom(ChartRoom room, ChartPanel panel = null)
        {
            if (S.Tree == null || !Settings.Current.ExploreChartVisible) room = ChartRoom.Page;
            if (room != _room)
            {
                bool screenChanged = room == ChartRoom.Screen || _room == ChartRoom.Screen;
                if (room == ChartRoom.Screen) _under = _room;
                _fullScreenPanel = room == ChartRoom.Screen ? panel : null;
                _room = room;
                bool wide = room != ChartRoom.Page;
                TreeTools.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                ApplyPaneLayout();
                LeaveFullBtn.Visibility = FullInfo.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
                LeaveFullBtn.ToolTip = room == ChartRoom.Screen ? Words.Get("Exit full screen (Esc)") : Words.Get("Return to the folder list (Esc)");
                if (screenChanged && _panels.Count > 0) ArrangePanels();
                else FitToolbar();
                if (screenChanged) UpdateLegendVisibility();
                var main = Application.Current.MainWindow as MainWindow;
                main?.SetChartRoom(room);
                BuildCrumbs();
                if (room == ChartRoom.Screen) main?.Toast(Words.Get("Esc or F11 leaves full screen"));
                UpdateFullInfo();
                if (_ready) VisibleChart.Refresh();
            }
            FullToggle.IsChecked = _room == ChartRoom.Screen;
        }

        int _lastTurn, _turned;
        IFolderChart _wheelChart;
        Point _wheelAt;
        int _wheelDelta;
        bool _wheelQueued;

        /// <summary>
        /// The treemap steps the selection (with Ctrl, its zoom). The other charts go a folder in towards the pointer, or
        /// one out, for each notch.
        /// </summary>
        void Chart_Wheel(object sender, MouseWheelEventArgs e)
        {
            if (S.Tree == null || S.Folder < 0) return;
            var chart = ChartUnder(e.OriginalSource);
            if (chart == null) return;
            e.Handled = true;
            if (KindOf(chart) == ChartKind.Treemap)
            {
                TreemapWheel(e.Delta, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
                return;
            }
            QueueTurn(chart, e.Delta, e.GetPosition((IInputElement)chart));
        }

#if TESTS
        /// <summary>The wheel turned over this point of the chart of the toolbar, as the mouse turns it (queued).</summary>
        internal void QueueTurnForTest(int delta, Point at) => QueueTurn(_charts[(int)_kind], delta, at);
#endif

        void QueueTurn(IFolderChart chart, int delta, Point at)
        {
            // Notches that come faster than the chart is drawn are added up and taken together once the input is read:
            // a quick spin goes as many folders as it was turned, and the chart is drawn for the folder it ends in.
            if (chart != _wheelChart) _wheelDelta = 0;
            _wheelChart = chart;
            _wheelAt = at;
            _wheelDelta += delta;
            if (_wheelQueued) return;
            _wheelQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _wheelQueued = false;
                int turned = _wheelDelta;
                _wheelDelta = 0;
                if (((UIElement)_wheelChart).IsVisible) Turn(_wheelChart, turned, _wheelAt);
            }));
        }

        /// <summary>The wheel turned over this point of the chart of the toolbar.</summary>
        internal void WheelAt(int delta, Point at, bool control = false)
        {
            if (S.Tree == null || S.Folder < 0) return;
            if (_kind == ChartKind.Treemap) TreemapWheel(delta, control);
            else Turn(_charts[(int)_kind], delta, at);
        }

        /// <summary>
        /// One folder for each notch of the wheel (120), every notch counted: a touchpad or a fine wheel sends smaller
        /// turns, which add up to a notch first; a pause or a turn the other way starts the count afresh.
        /// </summary>
        void Turn(IFolderChart chart, int delta, Point at)
        {
            var t = S.Tree;
            if (t == null || S.Folder < 0) return;
            int now = Environment.TickCount;
            if (unchecked(now - _lastTurn) > 300 || (delta > 0) != (_turned > 0)) _turned = 0;
            _lastTurn = now;
            _turned += delta;
            int steps = _turned / 120;
            _turned %= 120;
            for (; steps < 0 && S.Folder != S.ExploreRoot; steps++) WheelOut();
            // in: the folder under the pointer, then the one under it in that folder's chart, laid out but not drawn
            for (; steps > 0; steps--)
            {
                int node = chart.NodeAt(at);
                while (node >= 0 && node != t.Root && t.Parent[node] != S.Folder) node = t.Parent[node];
                if (node < 0 || node == t.Root || !t.IsDir(node) || t.ChildCount[node] == 0) break;
                WheelInto(node);
            }
        }

        /// <summary>One turn of the wheel towards you: the chart shows the folder above.</summary>
        internal void WheelOut()
        {
            S.GoUp();
            S.Select(S.Folder);
        }

        /// <summary>One turn of the wheel away from you over a folder of the chart: the chart shows that folder.</summary>
        internal void WheelInto(int node)
        {
            S.Select(node);
            S.Navigate(node);
        }

        /// <summary>The N key: the same as clicking the Labels switch.</summary>
        public void ToggleNames()
        {
            if (_fullScreenPanel == null) NamesToggle.IsChecked = NamesToggle.IsChecked != true;
            else
            {
                var kind = _fullScreenPanel.Kind;
                bool names = DisplayFor(kind, _fullScreenPanel).Labels ?? Settings.Current.ChartNames;
                SetChartLabels(kind, _fullScreenPanel, !names);
            }
        }

        bool _settingKind;

        static bool IsShortcut(ChartKind kind) => Array.IndexOf(Settings.Current.ChartOrder, kind, 0, Charts.ShortcutCount) >= 0;

        void BuildChartShortcuts()
        {
            var drag = new ChartOrderDrag(ChartShortcuts, Orientation.Horizontal, (from, gap) =>
            {
                var order = Settings.Current.ChartOrder;
                if (!Charts.Move(order, order[from], gap)) return;
                ApplyChartOrder(order);
            });
            for (int i = 0; i < Charts.ShortcutCount; i++)
            {
                var button = new RadioButton { Style = (Style)FindResource("ChartShortcut") };
                int slot = i;
                button.Checked += (s, e) => { if (_ready && !_settingKind) ShowChart(Settings.Current.ChartOrder[slot]); };
                ChartShortcuts.Children.Add(button);
                drag.Attach(button, slot);
            }
            RefreshChartShortcuts();
        }

        void RefreshChartShortcuts()
        {
            _settingKind = true;
            for (int i = 0; i < ChartShortcuts.Children.Count; i++)
            {
                var button = (RadioButton)ChartShortcuts.Children[i];
                var info = Charts.Of(Settings.Current.ChartOrder[i]);
                button.Content = info.Name;
                button.SetResourceReference(TagProperty, info.Icon);
                button.ToolTip = info.Name + " — " + info.About + ". " + (info.Kind == ChartKind.Treemap
                    ? "Click a tile to select, double-click to zoom, or right-click for actions. " : "") + "Drag the shortcut to move it.";
                System.Windows.Automation.AutomationProperties.SetName(button, info.Name);
                button.IsChecked = info.Kind == _kind;
            }
            _settingKind = false;
            UpdateChartButton();
            if (_mainPicker != null) RefreshPanelShortcuts(_mainPicker, _kind);
            foreach (var panel in _panels) RefreshPanelShortcuts(panel.Picker, panel.Kind);
        }

        void ApplyChartOrder(ChartKind[] order)
        {
            Settings.Current.ChartOrder = order;
            Settings.Current.Save();
            RefreshChartShortcuts();
        }

        internal bool ArrangeChartShortcuts(Window owner)
        {
            var order = ChartOrderDialog.Choose(owner, Settings.Current.ChartOrder, _kind);
            if (order == null) return false;
            ApplyChartOrder(order);
            return true;
        }

        /// <summary>The fifth button: every chart by name, with a line on what it is good for.</summary>
        void MoreCharts_Click(object sender, RoutedEventArgs e)
        {
            ViewMore.IsChecked = CompactToolbar || !IsShortcut(_kind);
            ToggleMenu(ViewMore, ChartMenu);
        }

        /// <summary>The menu of the fifth button, under it.</summary>
        internal ContextMenu ChartMenu()
        {
            var menu = new ContextMenu { PlacementTarget = ViewMore, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var kind in Settings.Current.ChartOrder)
            {
                var item = ChartChoice(kind, kind == _kind);
                item.Click += (s, a) => ShowChart(kind);
                menu.Items.Add(item);
                if (menu.Items.Count == Charts.ShortcutCount) menu.Items.Add(new Separator());
            }
            menu.Items.Add(new Separator());
            var arrange = new MenuItem { Header = Words.Get("Arrange chart shortcuts…") };
            arrange.Click += (s, e) => ArrangeChartShortcuts(Owner);
            menu.Items.Add(arrange);
            return menu;
        }

        /// <summary>A chart in a menu of charts: its icon, its name and a line on what it is good for.</summary>
        MenuItem ChartChoice(ChartKind kind, bool on)
        {
            var info = Charts.Of(kind);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = info.Name, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal });
            text.Children.Add(new TextBlock { Text = info.About, Style = (Style)FindResource("Caption"), FontSize = 11.5 });
            return new MenuItem
            {
                Header = text, Tag = kind, IsCheckable = true, IsChecked = on,
                Icon = new System.Windows.Shapes.Path { Data = Visuals.Icon(info.Icon), Width = 15, Height = 15, Stretch = Stretch.Uniform, Fill = Theme.Live(on ? "Accent" : "Text2") },
            };
        }

        /// <summary>The C key: the next chart, or with Shift the one before.</summary>
        public void NextChart(int step)
        {
            var order = Settings.Current.ChartOrder;
            var next = order[(Array.IndexOf(order, VisibleChartKind) + step % order.Length + order.Length) % order.Length];
            if (_fullScreenPanel == null) ShowChart(next);
            else ChoosePanelChart(_fullScreenPanel, next);
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Screenshots: the chart on show, as if the mouse were over this node (-2: the sunburst's centre).</summary>
        internal bool HoverForRender(int node) => node == -2 ? Sunburst.ShowHover(-2) : _charts.FirstOrDefault(c => ((FrameworkElement)c).Visibility == Visibility.Visible)?.ShowHover(node) ?? false;

        /// <summary>The chart on show (the tests that turn the wheel and click in it ask it what is drawn where).</summary>
        internal IFolderChart ChartForTest => _charts[(int)_kind];
#endif

        public void ShowChart(ChartKind kind) => ShowChart(kind, updateLegend: true);

        void ShowChart(ChartKind kind, bool updateLegend)
        {
            if (!Enum.IsDefined(typeof(ChartKind), kind)) kind = ChartKind.Treemap;
            if (_kind != kind)
            {
                ResetTreemapInput();
                // Switching views of the same folder can reuse the expensive raster. A folder,
                // data or scan change discards it even when the treemap is hidden.
                if (_kind != ChartKind.Treemap) _charts[(int)_kind].SetData(null, -1);
                if (S.Tree != null && S.Folder >= 0)
                {
                    if (kind != ChartKind.Treemap || !Treemap.HasData) GiveFolder(_charts[(int)kind], S.Tree, S.Folder);
                    _charts[(int)kind].SetHighlight(S.Selected);
                }
            }
            _kind = kind;
            UpdateZoomMarker();
            UpdateLegendVisibility();
            ColExtension.Visibility = kind == ChartKind.Treemap ? Visibility.Visible : Visibility.Collapsed;
            _settingKind = true;
            ColSunburstFolders.Visibility = ColSunburstFiles.Visibility = kind == ChartKind.Sunburst ? Visibility.Visible : Visibility.Collapsed;
            SyncChartOptions();
            // the button of the chart on show is the marked one; a chart from the menu marks the menu's button,
            // which then carries that chart's icon
            for (int i = 0; i < ChartShortcuts.Children.Count; i++)
                ((RadioButton)ChartShortcuts.Children[i]).IsChecked = Settings.Current.ChartOrder[i] == kind;
            UpdateChartButton();
            _settingKind = false;
            // Only the chart on screen lays itself out; the others wait until they are chosen.
            for (int i = 0; i < _charts.Length; i++)
                ((UIElement)_charts[i]).Visibility = i == (int)kind ? Visibility.Visible : Visibility.Collapsed;
            if (kind == ChartKind.Treemap) Treemap.InvalidateVisual();
            else _charts[(int)kind].Refresh();
            if (updateLegend) BuildLegend();
            bool cloud = kind == ChartKind.Cloud;
            NamesToggle.Content = cloud ? Words.Get("Sizes") : Words.Get("Labels");
            System.Windows.Automation.AutomationProperties.SetName(NamesToggle, cloud ? Words.Get("Size labels in name cloud") : Words.Get("Chart labels"));
            NamesToggle.ToolTip = cloud ? Words.Get("Show sizes below names (N)") : Words.Get("Show chart labels (N)");
            FitToolbar();
            if (Settings.Current.Chart != kind)
            {
                Settings.Current.Chart = kind;
                Settings.Current.Save();
            }
        }

        void Color_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppress || !_ready || _settingKind || _syncingChartOptions) return;
            var coloring = ((RadioButton)sender).Name switch
            {
                nameof(ColType) => ChartColoring.FileTypes,
                nameof(ColAge) => ChartColoring.Activity,
                nameof(ColExtension) => ChartColoring.Extensions,
                nameof(ColSunburstFolders) => ChartColoring.Folders,
                nameof(ColSunburstFiles) => ChartColoring.Files,
                _ => ChartColoring.Items,
            };
            SetPaneColoring(_kind, null, coloring);
        }

        void SyncChartColoring()
        {
            var button = (DisplayFor(_kind).Coloring ?? Settings.Current.ChartColoringFor(_kind)) switch
            {
                ChartColoring.FileTypes => ColType,
                ChartColoring.Activity => ColAge,
                ChartColoring.Extensions => ColExtension,
                ChartColoring.Folders => ColSunburstFolders,
                ChartColoring.Files => ColSunburstFiles,
                _ => ColFolder,
            };
            button.IsChecked = true;
        }

        internal void ChangeChartColoring(ChartKind kind, ChartColoring coloring)
        {
            var settings = Settings.Current;
            if (settings.ChartColoringFor(kind) == coloring) return;
            settings.SetChartColoring(kind, coloring);
            ApplyDisplay(kind, _charts[(int)kind], DisplayFor(kind));
            foreach (var panel in _panels)
                if (panel.Kind == kind) ApplyDisplay(kind, panel.Chart, DisplayFor(kind, panel));
            if (_kind != kind) return;
            SyncChartOptions();
            BuildLegend();
        }

        void ApplyMainDisplays()
        {
            foreach (var chart in Charts.All) ApplyDisplay(chart.Kind, _charts[(int)chart.Kind], DisplayFor(chart.Kind));
        }

        internal void ResetDisplay()
        {
            ApplyMainDisplays();
            RefreshChartShortcuts();
            Treemap.Refresh();
            RestorePanels();
            ApplyPaneLayout();
            ShowChart(Settings.Current.Chart);
            _suppress = true;
            ResetTreeSort();
            SyncMeasure();
            _suppress = false;
            if (S.Tree != null) RebuildTree();
            UpdateTreeSummary();
            ResetColumns();
        }

        void ResetTreeSort()
        {
            var settings = Settings.Current;
            settings.ExploreSort = "size";
            settings.ExploreDescending = true;
            _sort.Set("size", true);
            _rows.Order = SortOrder("size", true);
        }

        void Metric_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppress || !_ready || S.Tree == null) return;
            var settings = Settings.Current;
            settings.ExploreMeasure = MetricFiles.IsChecked == true ? TreeMeasure.Files :
                MetricPercent.IsChecked == true ? TreeMeasure.Percentage : TreeMeasure.Bytes;
            bool logical = settings.ExploreMeasure == TreeMeasure.Bytes ? MetricSize.IsChecked == true : S.Tree.Metric == SizeMetric.Logical;
            settings.LogicalSize = logical;
            ResetTreeSort();
            settings.Save();
            var metric = logical ? SizeMetric.Logical : SizeMetric.OnDisk;
            bool metricChanged = S.Tree.Metric != metric;
            if (metricChanged) S.Tree.SortChildren(metric);
            S.NotifyDataChanged();
            if (!metricChanged) RebuildTree();
        }

        readonly List<(uint Color, string Name, string Size, int Node, double Width)> _legendEntries =
            new List<(uint, string, string, int, double)>();
        Button _legendMore;
        double _legendMoreWidth;
        int _visibleLegendEntries;

        void FileTypes_Click(object sender, RoutedEventArgs e) => FileTypesRequested?.Invoke(S.Folder);

        void BuildLegend()
        {
            var link = _kind == ChartKind.Treemap && Treemap.ByExtension && S.Tree != null
                ? Visibility.Visible : Visibility.Collapsed;
            if (FileTypesButton.Visibility != link)
            {
                FileTypesButton.Visibility = link;
                // Size the legend with the new buttons now. Waiting for SizeChanged wraps the legend
                // twice and makes the treemap repaint at two different heights on every switch.
                ChartActions.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            var palette = Settings.Current.Appearance(_kind).RenderPalette;
            if (_legendMore?.ContextMenu != null) _legendMore.ContextMenu.IsOpen = false;
            _legendEntries.Clear();
            Legend.Children.Clear();
            Legend.ItemWidth = double.NaN;
            Legend.HorizontalAlignment = _kind == ChartKind.FolderMap ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            if (_kind == ChartKind.FolderMap)
            {
                for (int i = 0; i < FolderMap.Levels; i++)
                {
                    uint color = palette == null ? FolderMapChart.LevelColor(i) : palette[i];
                    var band = new StackPanel { Background = new SolidColorBrush(Visuals.FromArgb(color)),
                        Margin = new Thickness(1), ToolTip = i == 0 ? Words.Get("Folder shown in the chart") : i == 1 ? Words.Get("One level below the chart root") : $"{i} levels below the chart root" };
                    var label = new TextBlock { Margin = V.Space(0, 2, 0, 2), TextAlignment = TextAlignment.Center,
                        FontSize = 11.5, Foreground = FolderMapChart.LabelInk(color), TextTrimming = TextTrimming.CharacterEllipsis };
                    System.Windows.Automation.AutomationProperties.SetName(label, "Level " + i);
                    band.Children.Add(label);
                    Legend.Children.Add(band);
                }
            }
            else if (_kind == ChartKind.Treemap && Treemap.ByExtension)
            {
                foreach (var entry in Treemap.ExtensionLegend(S.Tree, S.Folder)) AddChip(TreemapChart.BranchColour(entry.Slot), entry.Name);
            }
            else if (_charts[(int)_kind].Mode == ColorMode.Type)
            {
                foreach (var c in FileTypes.All)
                    AddChip(ChartAppearance.CategoryColour(palette, c), FileTypes.Name(c).Split(',')[0].Split('&')[0].Trim());
            }
            else if (_charts[(int)_kind].Mode == ColorMode.Age)
            {
                for (int i = 0; i < FileTypes.AgeBucketNames.Length; i++) AddChip(_kind == ChartKind.Treemap ? Settings.Current.Treemap.AgeColour(i) : palette == null ? FileTypes.AgeColor(i) : palette[i], FileTypes.AgeBucketNames[i]);
            }
            else if (S.Tree == null || S.Folder < 0)
            {
                // nothing scanned yet: nothing to name
            }
            else if (_kind == ChartKind.Bars)
            {
                // the bars name their own rows; one line on how to use them is enough
                Legend.Children.Add(new TextBlock { Text = Words.Get("Each bar shows a folder's contents. Click a bar to zoom in or its title to go up."), Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            }
            else
            {
                // Name the largest items at this level in the same colors as their chart slices.
                var t = S.Tree;
                long total = t.MetricOf(S.Folder);
                int start = t.ChildStart[S.Folder], count = t.ChildCount[S.Folder];
                var grouping = _kind == ChartKind.Sunburst ? Sunburst.Grouping : SunburstGrouping.Items;
                if (total > 0 && grouping != SunburstGrouping.Items)
                    AddChip(SunburstChart.NeutralItemColor, grouping == SunburstGrouping.Files ? "Folders" : SunburstChart.DirectFilesLabel);
                for (int k = 0; k < count && k < 10; k++)
                {
                    int node = t.ChildList[start + k];
                    long bytes = t.MetricOf(node);
                    if (bytes <= 0 || (k > 0 && bytes < total / 100)) break;
                    if (grouping == SunburstGrouping.Folders && !t.IsDir(node) || grouping == SunburstGrouping.Files && t.IsDir(node)) continue;
                    uint colour = _kind == ChartKind.Treemap ? TreemapChart.BranchColour(k) : _charts[(int)_kind] is SunburstChart rings
                        ? rings.ItemColor(t, node, k, 0, 0) : Visuals.NodeColor(t, node, ColorMode.Folder, k, 0, 0, palette);
                    AddChip(colour, t.GetName(node), Format.Bytes(bytes), node);
                }
                if (Legend.Children.Count == 0)
                    Legend.Children.Add(new TextBlock { Text = Words.Get("This folder is empty."), Style = (Style)FindResource("Caption") });
            }
            if (_legendEntries.Count > 0)
            {
                if (_legendMore == null)
                {
                    _legendMore = V.Button(Words.Get("More"), (s, e) => ToggleMenu(_legendMore, LegendMenu));
                    _legendMore.Padding = new Thickness(6, 1, 6, 1);
                    _legendMore.Margin = new Thickness(4, 0, 0, 0);
                    _legendMore.ToolTip = Words.Get("Show more legend entries");
                    System.Windows.Automation.AutomationProperties.SetName(_legendMore, Words.Get("More legend entries"));
                }
                Legend.Children.Add(_legendMore);
                _legendMore.Visibility = Visibility.Visible;
                _legendMore.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _legendMoreWidth = _legendMore.DesiredSize.Width;
            }
            FitLegend();
        }

        void FitChartFooter()
        {
            UpdateLegendVisibility();
            // Changing the first chart's legend shouldn't move and redraw its neighbours. Keep room for
            // two lines where the key sits between Move and Export, unless the charts are in a shallow strip.
            ChartFooter.MinHeight = _panels.Count > 0 && _room != ChartRoom.Screen &&
                ChartCard.ActualWidth >= 400 && ChartCard.ActualHeight >= 360 ? 48 : 0;
        }

        void FitLegend()
        {
            const double fullLabelWidth = 45;
            bool levelKey = _kind == ChartKind.FolderMap;
            int levels = FolderMap.Levels;
            double footerWidth = ChartFooter.ActualWidth;
            double betweenButtons = footerWidth - ChartActions.DesiredSize.Width;
            bool above = Legend.Children.Count > 0 && betweenButtons < (levelKey ? levels * fullLabelWidth + 2 : 175);
            Grid.SetRow(LegendArea, above ? 0 : 1);
            Grid.SetColumn(LegendArea, above ? 0 : 1);
            Grid.SetColumnSpan(LegendArea, above ? 3 : 1);
            LegendArea.Margin = new Thickness(0, 0, 0, above ? 6 : 0);
            double width = Math.Floor(Math.Min(above ? footerWidth : betweenButtons, Legend.MaxWidth));
            if (!levelKey)
            {
                FitLegendEntries(width);
                return;
            }
            double itemWidth = Math.Max(1, Math.Floor((width - 2) / levels));
            Legend.ItemWidth = itemWidth;
            for (int i = 0; i < Legend.Children.Count; i++)
            {
                var label = (TextBlock)((StackPanel)Legend.Children[i]).Children[0];
                label.Text = itemWidth >= fullLabelWidth ? "Level " + i : i.ToString();
            }
        }

        void FitLegendEntries(double width)
        {
            if (_legendEntries.Count == 0) return;
            int visible = 0, secondRowStart = -1;
            double used = 0;
            for (; visible < _legendEntries.Count; visible++)
            {
                double entryWidth = _legendEntries[visible].Width;
                if (entryWidth > width) break;
                if (used + entryWidth > width)
                {
                    if (secondRowStart >= 0) break;
                    secondRowStart = visible;
                    used = 0;
                }
                used += entryWidth;
            }
            bool overflow = visible < _legendEntries.Count;
            if (overflow && secondRowStart >= 0)
                while (visible > secondRowStart && used + _legendMoreWidth > width)
                    used -= _legendEntries[--visible].Width;
            _visibleLegendEntries = visible;
            for (int i = 0; i < _legendEntries.Count; i++)
                Legend.Children[i].Visibility = i < visible ? Visibility.Visible : Visibility.Collapsed;
            _legendMore.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        }

        ContextMenu LegendMenu()
        {
            var menu = new ContextMenu();
            for (int i = _visibleLegendEntries; i < _legendEntries.Count; i++)
            {
                var entry = _legendEntries[i];
                var item = new MenuItem
                {
                    Header = entry.Size == null ? entry.Name : entry.Name + "  (" + entry.Size + ")",
                    Icon = LegendMarker(entry.Color, entry.Node, 12)
                };
                if (entry.Node >= 0) item.Click += (s, e) => ChartClicked(entry.Node);
                menu.Items.Add(item);
            }
            return menu;
        }

        FrameworkElement LegendMarker(uint color, int node, double size)
        {
            var fill = new SolidColorBrush(Visuals.FromArgb(color));
            if (node >= 0) return V.Icon(S.Tree.IsDir(node) ? "IcFolder" : "IcFile", size, fill);
            return new LayoutBorder("SwatchCorners") { Width = size, Height = size, Background = fill, VerticalAlignment = VerticalAlignment.Center };
        }

        void AddLegendEntry(StackPanel chip, uint color, string text, string size, int node)
        {
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _legendEntries.Add((color, text, size, node, chip.DesiredSize.Width));
            Legend.Children.Add(chip);
        }

        void AddChip(uint color, string text, string size, int node)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(7, 3, 7, 3), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Show " + text };
            sp.Children.Add(LegendMarker(color, node, 11));
            sp.Children.Add(new TextBlock { Text = text, Margin = V.Space(left: 6), FontSize = 12.5, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = size, Margin = V.Space(left: 6, top: 1), FontSize = 11.5, Foreground = Theme.Live("Muted"), VerticalAlignment = VerticalAlignment.Center });
            sp.MouseLeftButtonUp += (o, e) => ChartClicked(node);
            AddLegendEntry(sp, color, text, size, node);
        }

        void AddChip(uint color, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(6, 2, 6, 2) };
            sp.Children.Add(LegendMarker(color, -1, 9));
            sp.Children.Add(new TextBlock { Text = text, Margin = V.Space(left: 5), FontSize = 11.5, Foreground = Theme.Live("Text2") });
            AddLegendEntry(sp, color, text, null, -1);
        }

        // ------------------------------------------------------------------ tree list

        void TreeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress || S.Tree == null || TreeList.SelectedItems.Count > 1) return;
            if (!(TreeList.SelectedItem is TreeRow row)) return;
            var t = S.Tree;
            _openWhenReady = null;
            if (row.IsDetail) { S.Select(-1); return; }
            S.Select(row.Node);
            if (_kind != ChartKind.Treemap) S.Navigate(t.IsDir(row.Node) ? row.Node : t.Parent[row.Node]);
        }

        void Chevron_Click(object sender, RoutedEventArgs e)
        {
            _openWhenReady = null;
            if ((sender as FrameworkElement)?.DataContext is TreeRow row) ToggleFolder(row);
            e.Handled = true;
        }

        void ToggleFolder(TreeRow row)
        {
            if (row.IsDetail)
            {
                _rows.Toggle(row);
                _columns.ContentChanged();
                return;
            }
            bool collapsing = row.IsExpanded;
            if (!collapsing && S.Tree?.LiveSession != null)
            {
                S.RequestFolder(row.Node);
                if (S.Tree.ChildCount[row.Node] == 0) _openWhenReady = S.Tree.GetPath(row.Node);
            }
            if (collapsing && _kind == ChartKind.Treemap)
            {
                int selected = S.Selected;
                if (selected != row.Node && S.Tree?.IsAncestorOrSelf(row.Node, selected) == true)
                {
                    // Clear the row before removing it so WPF does not search for it in the remaining list.
                    TreeList.SelectedItem = null;
                    S.Select(-1);
                }
            }
            _rows.Toggle(row);
        }

        void TreeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ListSelection.ItemAt(TreeList, e) is ListViewItem item &&
                item.Content is TreeRow row)
            {
                for (var hit = e.OriginalSource as Visual; hit != null && hit != item; hit = VisualTreeHelper.GetParent(hit) as Visual)
                    if (hit is Button) return;
                if (e.ChangedButton != MouseButton.Left) return;
                ActivateRow(row);
                e.Handled = true;
            }
        }

#if TESTS
        internal Action<string> OpenFileForTest;
#endif
        void ActivateRow(TreeRow row)
        {
            _openWhenReady = null;
            if (row.IsDetail)
            {
                if (row.CanOpen) ToggleFolder(row);
                else if (row.ShortcutTarget >= 0)
                {
                    RevealAndSelect(row.ShortcutTarget);
                    S.Select(row.ShortcutTarget);
                }
                return;
            }
            if (S.Tree.IsDir(row.Node)) ToggleFolder(row);
            else OpenFile(row.Node);
        }

        /// <summary>A file double-clicked in the list or a chart opens in its program, as in File Explorer.</summary>
        void OpenFile(int node)
        {
            var t = S.Tree;
            if (t == null || node < 0 || t.IsDir(node) || t.Has(node, NodeFlags.Virtual)) return;
            string path = t.GetPath(node);
#if TESTS
            if (OpenFileForTest != null) { OpenFileForTest(path); return; }
#endif
            ShellOps.Open(path);
        }

        void TreeList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // A virtual tree can contain millions of rows. Never materialize them all with Ctrl+A.
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) e.Handled = true;
        }

        List<int> SelectedNodes(FileTree tree)
        {
            var nodes = new List<int>(TreeList.SelectedItems.Count);
            foreach (TreeRow r in TreeList.SelectedItems)
            {
                if (r.IsDetail || tree.Has(r.Node, NodeFlags.Virtual | NodeFlags.Metadata) || tree.IsSet && r.Node == tree.Root)
                    return null;
                nodes.Add(r.Node);
            }
            return nodes;
        }

        void TreeList_KeyDown(object sender, KeyEventArgs e)
        {
            if (!(TreeList.SelectedItem is TreeRow row) || S.Tree == null) return;
            if (TreeList.SelectedItems.Count > 1)
            {
                if (e.Key != Key.Delete && e.Key != Key.C && e.Key != Key.Enter) return;
                e.Handled = true;
                var t = S.Tree;
                if (e.Key == Key.Enter || _rows.Tree != t || SelectedNodes(t) is not List<int> nodes) return;
                if (e.Key == Key.Delete)
                {
                    if (Keyboard.Modifiers == ModifierKeys.Shift) Actions.DeletePermanently(Owner, t, nodes);
                    else Actions.Recycle(Owner, t, nodes);
                }
                else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    Actions.CopyPath(PathCopy.Format(nodes.Select(t.GetPath),
                        Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? PathCopy.Form.Quoted : PathCopy.Form.Full), Owner);
                return;
            }
            if (row.IsDetail)
            {
                if (e.Key == Key.Enter) ActivateRow(row);
                else if (e.Key == Key.Right && !row.IsExpanded && row.HasChildren) ToggleFolder(row);
                else if (e.Key == Key.Left)
                {
                    if (row.IsExpanded) ToggleFolder(row);
                    else
                    {
                        int i = TreeList.SelectedIndex;
                        while (i > 0 && _rows.Rows.Entries[i].Depth >= row.Depth) i--;
                        TreeList.SelectedIndex = i;
                    }
                }
                else if (e.Key != Key.Delete && e.Key != Key.C) return;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.C && (Keyboard.Modifiers == ModifierKeys.Control || Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                var form = Keyboard.Modifiers == ModifierKeys.Control ? PathCopy.Form.Full : PathCopy.Form.Quoted;
                Actions.CopyPath(PathCopy.Format(PathsOf(S.Tree, row.Node), form), Owner);
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.Right:
                    if (!row.IsExpanded && (row.HasChildren || S.Tree.LiveSession != null && S.Tree.IsDir(row.Node))) ToggleFolder(row);
                    e.Handled = true;
                    break;
                case Key.Left:
                    if (row.IsExpanded) ToggleFolder(row);
                    else if (row.Node != _rows.Root) S.Select(S.Tree.Parent[row.Node]);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    ActivateRow(row);
                    e.Handled = true;
                    break;
                case Key.Delete:   // as in File Explorer: to the Recycle Bin, with Shift for good
                    if (Keyboard.Modifiers == ModifierKeys.Shift) DeletePermanently(_rows.Tree, row.Node);
                    else Recycle(_rows.Tree, row.Node);
                    e.Handled = true;
                    break;
            }
        }

        // A right-click only opens the row's menu.  Picking the row would move the chart to it, which
        // the menu's "Show in chart" is for.
        void TreeList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ListSelection.ItemAt(TreeList, e) != null) e.Handled = true;
        }

        void TreeList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var item = ListSelection.ItemAt(TreeList, e);
            var row = item?.Content as TreeRow;
            if (row == null && e.CursorLeft < 0) row = TreeList.SelectedItem as TreeRow;
            if (row == null || row.IsDetail || S.Tree == null || S.Tree != _rows.Tree)
            {
                e.Handled = true;
                return;
            }
            if (TreeList.SelectedItems.Count > 1 && (item == null || item.IsSelected))
            {
                var t = S.Tree;
                if (Owner is not MainWindow main || SelectedNodes(t) is not List<int> nodes)
                {
                    e.Handled = true;
                    return;
                }
                var sameScan = FileStorageMenu.ScanGuard(t);
                var batch = ListSelection.Menu(main, t, nodes, () =>
                {
                    if (!sameScan()) { main.Toast(Words.Get("The scan changed. Select the files again.")); return; }
                    main.MoveFiles(t, nodes.Where(n => !t.IsDir(n)).ToList());
                }, null);
                batch.Style = (Style)FindResource("ExploreCommands");
                TreeList.ContextMenu = batch;
                return;
            }
            var menu = BuildMenu(row.Node);
            // the row keeps its hover shade while its menu is open, to show which one the menu is for
            if (item != null && !item.IsSelected && item.Template?.FindName("Bd", item) is Border shade)
            {
                menu.Opened += (s, a) => shade.SetResourceReference(Border.BackgroundProperty, "HoverOverlay");
                menu.Closed += (s, a) => shade.ClearValue(Border.BackgroundProperty);
            }
            TreeList.ContextMenu = menu;
        }

        void ChartClicked(int node) => ChartClicked(_charts[(int)_kind], node);

        void ChartClicked(IFolderChart chart, int node)
        {
            var t = S.Tree;
            if (t == null) return;
            if (node == -2)
            {
                S.GoUp();
                S.Select(S.Folder);
                return;
            }
            if (node < 0) return;
            bool treemap = KindOf(chart) == ChartKind.Treemap;
            if (treemap) _reselectChildren.Clear();
            S.Select(node);
            if (treemap) return;
            if (t.IsDir(node) && (t.ChildCount[node] > 0 || t.LiveSession != null && !t.Has(node, NodeFlags.Junction))) S.Navigate(node);
        }

        void ChartContext(IFolderChart chart, int node, Point p)
        {
            if (S.Tree == null) return;
            var menu = chart is TreemapChart map ? TreemapMenu(map, node, p) : BuildMenu(node);
            if (chart is FolderMapChart) menu.Items.Add(FolderMapMenu(_panels.Find(panel => panel.Chart == chart)));
            AddExportSubmenu(menu.Items);
            menu.PlacementTarget = this;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        // ------------------------------------------------------------------ actions

        ContextMenu ItemMenu() => new ContextMenu { Style = (Style)FindResource("ExploreCommands") };

        ContextMenu BuildMenu(int node, ContextMenu menu = null)
        {
            var t = S.Tree;
            string path = t.GetPath(node);
            bool dir = t.IsDir(node);
            bool real = !t.Has(node, NodeFlags.Virtual);
            Safety.CanDelete(t, node, path, out string deleteReason);
            var m = menu ?? ItemMenu();
            MenuItem Item(string header, string icon, Action a, bool enabled = true, string reason = null)
            {
                var mi = new MenuItem { Header = header, IsEnabled = enabled };
                if (reason != null)
                {
                    mi.ToolTip = reason;
                    ToolTipService.SetShowOnDisabled(mi, true);
                }
                if (icon != null) mi.Icon = new System.Windows.Shapes.Path { Data = Visuals.Icon(icon), Width = 14, Height = 14, Stretch = Stretch.Uniform, Fill = Theme.Live("Text2") };
                mi.Click += (s, e) => a();
                m.Items.Add(mi);
                return mi;
            }
            if (!dir) Item(Words.Get("Open"), "IcFile", () => ShellOps.Open(path), real);
            Item(Words.Get("Open in Explorer"), "IcOpenExternal", () => ShellOps.ShowInExplorer(path), real);
            Item(ShellOps.PowerShellLabel, "IcTerminal", () => ShellOps.OpenPowerShell(dir ? path : FileTree.FolderOf(path)), real);
            if (dir && menu == null) Item(Words.Get("Show in chart"), "IcPie", () => { S.Select(node); S.Navigate(node); }, S.Selected != node || S.Folder != node);
            PathCopy.Add(m, this, () => PathsOf(t, node), CopyPathLabel(t, node), shortcuts: menu == null,
                canIgnore: real && !(t.IsSet && node == t.Root) && !t.Has(node, NodeFlags.Metadata));
            if (dir) Item(Words.Get("Largest files in this folder"), "IcFile", () => LargestFilesRequested?.Invoke(node), real);
            if (dir) Item(Words.Get("Kinds of files in this folder"), "IcTreemap", () => FileTypesRequested?.Invoke(node), real);
            if (dir) Item(Words.Get("Find duplicates in this folder"), "IcFiles", () => FindDuplicatesRequested?.Invoke(node), real);
            // new names, or sorted into sub folders: a folder's files, or this one file
            var main = Application.Current.MainWindow as MainWindow;
            if (main != null && real && !(t.IsSet && node == t.Root))
            {
                m.Items.Add(new Separator());
                Item(Words.Get("Add to Copy / Move…"), "IcCopy", () => main.AddToCopy(t, new[] { node }));
                Item(Words.Get("Add to Delete…"), "IcTrash", () => main.ReviewDeletion(t, new[] { node }), deleteReason == null, deleteReason);
                if (dir)
                {
                    string renameReason = RenameView.FolderRestriction(t, node, path, RenameView.Protect().Folders);
                    Item(Words.Get("Open folder in Rename"), "IcLabel", () => main.RenameFiles(t, new[] { node }), reason: renameReason);
                    Item(Words.Get("Open its files in Rename"), "IcLabel", () => main.RenameFolder(path));
                    Item(Words.Get("Sort the files in here..."), "IcFolderOpen", () => OrganizeDialog.ShowFolder(main, path));
                }
                else
                {
                    Item(Words.Get("Open in Rename"), "IcLabel", () => main.RenameFiles(t, new[] { node }));
                    Item(Words.Get("Move..."), "IcFolderOpen", () => main.MoveFiles(t, new[] { node }));
                }
                FileStorageMenu.Add(m, main, t, new[] { node });
            }
            m.Items.Add(new Separator());
            var app = S.Apps.Containing(node);
            if (app != null)
            {
                // greyed out, with the reason, where only the app's launcher can remove it
                var uninstall = Item("Uninstall " + Trim(app.Name, 40).Replace("_", "__") + "...", "IcApps", () => Uninstall(app), app.CanUninstall);
                if (!app.CanUninstall)
                {
                    uninstall.ToolTip = app.WhyNotUninstall;
                    ToolTipService.SetShowOnDisabled(uninstall, true);
                }
            }
            Actions.AddDeleteItems(m, 1, () => Recycle(t, node), () => DeletePermanently(t, node), real && deleteReason == null);
            m.Items.Add(new Separator());
            PermissionsDialog.AddItem(m, main, t, node, path);
            Item(Words.Get("Properties"), "IcInfo", () => ShellOps.ShowProperties(path), real);
            return m;
        }

        static string Trim(string s, int n) => s.Length <= n ? s : s.Substring(0, n - 1) + "...";

        /// <summary>The path to show or copy: for the top of a set, its drives and folders, one per line.</summary>
        static IEnumerable<string> PathsOf(FileTree t, int id) =>
            t.IsSet && id == t.Root ? t.Parts : new[] { t.GetPath(id) };

        static string CopyPathLabel(FileTree t, int id) =>
            t.IsSet && id == t.Root ? "Copy location paths" : "Copy path";

        /// <summary>With the chart on the whole window or screen, one line under it says what is selected.</summary>
        void UpdateFullInfo()
        {
            if (_room == ChartRoom.Page) return;
            var t = S.Tree;
            int id = S.Selected >= 0 ? S.Selected : S.Folder;
            if (t == null || id < 0 || id >= t.Count)
            {
                FullInfo.Text = "";
                return;
            }
            string name = id == t.Root ? ShortName(t.RootPath) : t.GetName(id);
            string path = t.IsSet && id == t.Root ? string.Join(", ", t.Parts) : t.GetPath(id);
            int parent = id == S.ExploreRoot || id == t.Root ? -1 : t.Parent[id];
            var bits = new List<string> { name, Format.Bytes(t.MetricOf(id)) };
            if (parent >= 0 && t.MetricOf(parent) > 0)
                bits.Add(Format.Percent(t.MetricOf(id) / (double)t.MetricOf(parent)) + " of " + (parent == t.Root ? ShortName(t.RootPath) : t.GetName(parent)));
            if (t.IsDir(id)) bits.Add(t.Files[id].ToString("N0") + " files");
            if (t.Modified[id] > 0) bits.Add("last change " + Format.Age(t.Modified[id]));
            if (path != name) bits.Add(path);   // a drive's name is its whole path ("C:\")
            FullInfo.Text = string.Join(", ", bits);
        }

        /// <summary>"DriverStore" for C:\Windows\System32\DriverStore; a drive keeps its letter ("C:\").</summary>
        internal static string ShortName(string path)
        {
            string trimmed = (path ?? "").TrimEnd('\\');
            int cut = trimmed.LastIndexOf('\\');
            return cut < 0 || cut == trimmed.Length - 1 ? path : trimmed.Substring(cut + 1);
        }

        public void Uninstall(InstalledApp app)
        {
            string size = app.Node >= 0 && S.Tree != null && app.EditionFolder.Length == 0 && !app.SharesFolder
                ? " It currently uses " + Format.Bytes(S.Tree.Alloc[app.Node]) + "." : "";
            if (!app.UninstallInLauncher && !Dialogs.Confirm(Owner, "Uninstall " + app.Name + "?",
                    app.HowUninstalled + size + "\n\nFollow its steps - SpaceTide updates the charts when it is gone.",
                    Words.Get("Start uninstaller"), danger: true))
                return;
            string err = InstalledApps.Uninstall(app);
            if (err != null) Dialogs.Error(Owner, Words.Get("Could not uninstall"), err);
            else
            {
                if (app.UninstallInLauncher) (Owner as MainWindow)?.Toast(app.HowUninstalled);
                UninstallWatcher.Watch(app);
            }
        }

        void Recycle(FileTree t, int node)
        {
            if (t != S.Tree) { (Owner as MainWindow)?.Toast(Words.Get("The scan changed. Select the item again.")); return; }
            if (!Safety.CanDelete(t, node, out string reason))
            {
                Dialogs.Info(Owner, Words.Get("Protected item"), reason);
                return;
            }
            var app = S.Apps.Containing(node);
            string path = t.GetPath(node);
            bool CurrentTarget() => S.Tree == t && t.IsAlive(node) && string.Equals(path, t.GetPath(node), StringComparison.OrdinalIgnoreCase);
            string extra = app != null ? "\n\nThis belongs to the installed app \"" + app.Name + "\". Use its uninstaller to remove the app." : "";
            string what = t.IsDir(node) ? $"{Format.Bytes(t.Alloc[node])}, {t.Files[node]:N0} files" : Format.Bytes(t.Alloc[node]);
            if (t.IsDir(node) && t.Files[node] >= 20000)
            {
                // Windows' own Recycle Bin handling crawls through very large folders (and may refuse them anyway).
                int choice = Dialogs.Choose(Owner, Words.Get("Move to Recycle Bin?"),
                    $"\"{path}\" ({what}). Moving a folder this large to the Recycle Bin can take a while. " +
                    "Windows may offer to delete it permanently if it won't fit.\n\n" +
                    $"Permanent deletion skips the Recycle Bin and cannot be undone.{Actions.ErasedNote(new[] { t.GetPath(node) })}{extra}",
                    new[] { Words.Get("Move to Recycle Bin"), Words.Get("Delete permanently"), Words.Get("Cancel") }, dangerIndex: 1, primaryIndex: 2);
                // asked just now: done without a second question
                if (!CurrentTarget()) return;
                if (choice == 0) Actions.Recycle(Owner, t, new[] { node }, ask: false);
                else if (choice == 1) Actions.DeletePermanently(Owner, t, new[] { node }, ask: false);
                return;
            }
            if (!Dialogs.Confirm(Owner, Words.Get("Move to Recycle Bin?"),
                    $"\"{path}\" ({what}) will be moved to the Recycle Bin.{extra}\n\nThe space is freed when you empty the Recycle Bin.",
                    Words.Get("Move to Recycle Bin"), danger: true, review: true) || !CurrentTarget())
                return;
            Actions.Recycle(Owner, t, new[] { node }, ask: false);
        }

        /// <summary>For good, not into the Recycle Bin: asked about, shown and done as everywhere (Actions).</summary>
        void DeletePermanently(FileTree t, int node) => Actions.DeletePermanently(Owner, t, new[] { node });
    }
}
