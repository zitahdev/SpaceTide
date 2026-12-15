using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed class ZoomFolderMatch : IMultiValueConverter
    {
        public object Convert(object[] values, Type type, object parameter, CultureInfo culture) =>
            values[0] is int node && node >= 0 && values[1] is int zoom && node == zoom;
        public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    public partial class ExploreView
    {
        public static readonly DependencyProperty ZoomFolderIdProperty = DependencyProperty.Register(nameof(ZoomFolderId),
            typeof(int), typeof(ExploreView), new PropertyMetadata(-1));
        public int ZoomFolderId => (int)GetValue(ZoomFolderIdProperty);

        void UpdateZoomMarker()
        {
            Treemap.Zoomed = S.Tree != null && S.Folder >= 0 && S.Folder != S.ExploreRoot;
            foreach (var panel in _panels)
                if (panel.Chart is TreemapChart map) map.Zoomed = Treemap.Zoomed;
            SetValue(ZoomFolderIdProperty, _kind == ChartKind.Treemap && Treemap.Zoomed ? S.Folder : -1);
        }

        void UpdateLegendVisibility() => Legend.Visibility = (_fullScreenPanel == null && (_kind == ChartKind.Treemap ?
            DisplayFor(_kind).Legend ?? Settings.Current.TreemapLegend : _kind == ChartKind.FolderMap || ChartCard.ActualHeight >= 300))
            ? Visibility.Visible : Visibility.Collapsed;

        static void Place(FrameworkElement pane, int column, int row, int columns = 1, int rows = 1)
        {
            Grid.SetColumn(pane, column);
            Grid.SetRow(pane, row);
            Grid.SetColumnSpan(pane, columns);
            Grid.SetRowSpan(pane, rows);
        }

        internal void ApplyPaneLayout()
        {
            var settings = Settings.Current;
            bool page = _room == ChartRoom.Page;
            bool charts = settings.ExploreChartVisible;
            bool stacked = settings.ChartStacked;
            bool verticalSplit = page && charts && !stacked;
            bool horizontalSplit = page && charts && stacked;
            int chartCol = settings.ExploreChartPosition == ChartPosition.Left ? 0 : 2;
            int chartRow = settings.ExploreChartPosition == ChartPosition.Top ? 0 : 2;

            if (stacked)
            {
                Place(ListCard, 0, 2 - chartRow, 3);
                Place(ChartCard, 0, chartRow, 3);
                Place(HeightSplitter, 0, 1, 3);
            }
            else
            {
                Place(ListCard, 2 - chartCol, 0, 1, 3);
                Place(ChartCard, chartCol, 0, 1, 3);
                Place(Splitter, 1, 0, 1, 3);
            }
            if (!page) Place(ChartCard, 0, 0, 3, 3);
            if (!charts) Place(ListCard, 0, 0, 3, 3);
            ListCard.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
            UpdateArrangement();
            ChartCard.Visibility = LayoutButton.Visibility = charts ? Visibility.Visible : Visibility.Collapsed;
            ShowChartBtn.Visibility = charts ? Visibility.Collapsed : Visibility.Visible;
            Splitter.Visibility = verticalSplit ? Visibility.Visible : Visibility.Collapsed;
            HeightSplitter.Visibility = horizontalSplit ? Visibility.Visible : Visibility.Collapsed;
            var cols = Body.ColumnDefinitions;
            var rows = Body.RowDefinitions;
            cols[1].Width = verticalSplit ? GridLength.Auto : new GridLength(0);
            rows[1].Height = horizontalSplit ? GridLength.Auto : new GridLength(0);
            int left = chartCol == 0 ? 100 - settings.ExploreTreeWidth : settings.ExploreTreeWidth;
            int bottom = chartRow == 0 ? 100 - settings.TreemapHeightPercent : settings.TreemapHeightPercent;
            cols[0].Width = new GridLength(verticalSplit ? left : 1, GridUnitType.Star);
            cols[2].Width = verticalSplit ? new GridLength(100 - left, GridUnitType.Star) : new GridLength(0);
            rows[0].Height = new GridLength(horizontalSplit ? 100 - bottom : 1, GridUnitType.Star);
            rows[2].Height = horizontalSplit ? new GridLength(bottom, GridUnitType.Star) : new GridLength(0);
            FitPaneMinimums();
        }

        static (double Tree, double Chart) PaneMinimums(double room, bool stacked)
        {
            if (!stacked) return (Math.Min(330, room * .48), Math.Min(305, room * .48));
            double tree = Math.Min(110, room * .5);
            return (tree, Math.Min(210, room - tree));
        }

        // Keep both panes reachable even at large interface scales or with a maximized chart on a small monitor.
        void FitPaneMinimums()
        {
            double width = Math.Max(0, Body.ActualWidth - Splitter.ActualWidth);
            double height = Math.Max(0, Body.ActualHeight - HeightSplitter.ActualHeight);
            bool splitX = Splitter.Visibility == Visibility.Visible, splitY = HeightSplitter.Visibility == Visibility.Visible;
            var settings = Settings.Current;
            bool chartLeft = settings.ExploreChartPosition == ChartPosition.Left;
            var (treeWidth, chartWidth) = PaneMinimums(width, false);
            Body.ColumnDefinitions[0].MinWidth = splitX ? (chartLeft ? chartWidth : treeWidth) : 0;
            Body.ColumnDefinitions[2].MinWidth = splitX ? (chartLeft ? treeWidth : chartWidth) : 0;
            bool chartTop = settings.ExploreChartPosition == ChartPosition.Top;
            var (treeMin, chartMin) = PaneMinimums(height, true);
            Body.RowDefinitions[0].MinHeight = splitY ? (chartTop ? chartMin : treeMin) : 0;
            Body.RowDefinitions[2].MinHeight = splitY ? (chartTop ? treeMin : chartMin) : 0;
        }

        void SaveSplit(bool vertical)
        {
            if (_room != ChartRoom.Page) return;
            var cols = Body.ColumnDefinitions;
            var rows = Body.RowDefinitions;
            double first = vertical ? cols[0].Width.Value : rows[2].Height.Value;
            double total = first + (vertical ? cols[2].Width.Value : rows[0].Height.Value);
            if (total <= 0) return;
            int percent = Math.Max(1, Math.Min(99, (int)Math.Round(100 * first / total)));
            var settings = Settings.Current;
            // the splitter between tree and chart: across them side by side, between them stacked
            if (vertical) settings.ExploreTreeWidth = settings.ExploreChartPosition == ChartPosition.Left ? 100 - percent : percent;
            else settings.TreemapHeightPercent = settings.ExploreChartPosition == ChartPosition.Top ? 100 - percent : percent;
            settings.Save();
        }

        void HeightSplitter_DragCompleted(object sender, DragCompletedEventArgs e) { if (!e.Canceled) SaveSplit(false); }
        void HeightSplitter_KeyUp(object sender, KeyEventArgs e) { if (e.Key == Key.Up || e.Key == Key.Down) SaveSplit(false); }
        void Splitter_DragCompleted(object sender, DragCompletedEventArgs e) { if (!e.Canceled) SaveSplit(true); }
        void Splitter_KeyUp(object sender, KeyEventArgs e) { if (e.Key == Key.Left || e.Key == Key.Right) SaveSplit(true); }

        void ResetSplit(object sender, MouseButtonEventArgs e)
        {
            Arrange(() =>
            {
                if (sender == Splitter) Settings.Current.ExploreTreeWidth = 55;
                else Settings.Current.TreemapHeightPercent = 50;
            });
            e.Handled = true;
        }

        void Arrange(Action change)
        {
            change();
            Settings.Current.Save();
            ApplyPaneLayout();
        }

        void ChartOptions_Click(object sender, RoutedEventArgs e) => ToggleMenu(ChartOptions, () => ChartSettingsMenu());

        internal static readonly (string Label, ChartPosition Value)[] ChartPositions =
        {
            ("Right of tree", ChartPosition.Right), ("Left of tree", ChartPosition.Left),
            ("Above tree", ChartPosition.Top), ("Below tree", ChartPosition.Bottom),
        };

        internal void UseClassicTreemap()
        {
            var settings = Settings.Current;
            settings.Treemap.SelectTheme(ChartTheme.Classic);
            settings.Treemap.Gradient = TileGradient.Cushion;
            settings.Treemap.Strength = GradientStrength.Strong;
            settings.ExploreChartVisible = true;
            settings.ExploreChartPosition = ChartPosition.Bottom;
            settings.SetChartColoring(ChartKind.Treemap, ChartColoring.Extensions);
            var display = DisplayFor(ChartKind.Treemap);
            display.Coloring = null;
            display.Labels = false;
            display.Legend = true;
            SetDisplay(ChartKind.Treemap, null, display);
            ApplyDisplay(ChartKind.Treemap, Treemap, display);
            ShowChart(ChartKind.Treemap);
            TreemapAppearanceChanged();
        }

        void SetChartPosition(ChartPosition position) => Arrange(() => Settings.Current.ExploreChartPosition = position);

        void AddChartPositions(ItemCollection items)
        {
            MenuHeading(items, "Chart position");
            foreach (var (label, position) in ChartPositions)
                LayoutChoice(items, label, () => SetChartPosition(position), Settings.Current.ExploreChartPosition == position, Sketch(position));
        }

        static MenuItem LayoutChoice(ItemCollection items, string text, Action action, bool selected, FrameworkElement sketch)
        {
            var item = Choice(items, text, action, selected);
            item.Icon = sketch;
            item.SetResourceReference(StyleProperty, "LayoutChoice");
            return item;
        }

        static void MenuNote(ItemCollection items, string text)
        {
            var note = new MenuItem { Header = text };
            note.SetResourceReference(StyleProperty, "MenuNote");
            items.Add(note);
        }

        /// <summary>
        /// A layout drawn small for its choice in the menu, so the choices can be told apart at a glance: the folder
        /// tree as lines and the chart as a ring, each where that layout puts it.
        /// </summary>
        internal static FrameworkElement Sketch(ChartPosition chart)
        {
            const double W = 36, H = 24, Gap = 2;
            bool stacked = chart == ChartPosition.Top || chart == ChartPosition.Bottom;
            bool chartFirst = chart == ChartPosition.Left || chart == ChartPosition.Top;
            var first = stacked ? new Rect(0, 0, W, (H - Gap) / 2) : new Rect(0, 0, (W - Gap) / 2, H);
            var second = stacked ? new Rect(0, first.Bottom + Gap, W, first.Height) : new Rect(first.Right + Gap, 0, first.Width, H);
            Rect tree = chartFirst ? second : first, plot = chartFirst ? first : second;
            var canvas = new Canvas { Width = W, Height = H, SnapsToDevicePixels = true, IsHitTestVisible = false };
            Border Pane(Rect r)
            {
                var pane = new LayoutBorder(2) { Width = r.Width, Height = r.Height, BorderThickness = new Thickness(1) };
                pane.SetResourceReference(Border.BorderBrushProperty, "Text2");
                Canvas.SetLeft(pane, r.X);
                Canvas.SetTop(pane, r.Y);
                canvas.Children.Add(pane);
                return pane;
            }
            var lines = new StackPanel { Margin = new Thickness(3, 2, 3, 0) };
            for (int i = 0; i < Math.Max(1, Math.Min(4, (int)((tree.Height - 3) / 3))); i++)
            {
                var line = new Rectangle { Height = 1, Margin = new Thickness(0, 1.5, i % 2 == 0 ? 0 : 4, 0.5) };
                line.SetResourceReference(Shape.FillProperty, "Muted");
                lines.Children.Add(line);
            }
            Pane(tree).Child = lines;
            double ring = Math.Max(5, Math.Min(plot.Width, plot.Height) - (Math.Min(plot.Width, plot.Height) > 14 ? 6 : 4));
            var circle = new Ellipse { Width = ring, Height = ring, StrokeThickness = 1.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            circle.SetResourceReference(Shape.StrokeProperty, "Accent");
            Pane(plot).Child = circle;
            return canvas;
        }

        /// <summary>The tree and the chart change sides.</summary>
        void SwapPanes()
        {
            var position = Settings.Current.ExploreChartPosition;
            SetChartPosition(position == ChartPosition.Right ? ChartPosition.Left : position == ChartPosition.Left ? ChartPosition.Right :
                position == ChartPosition.Top ? ChartPosition.Bottom : ChartPosition.Top);
        }

        /// <summary>The tree's share of the room it shares with the chart, in percent.</summary>
        void GiveTree(int percent) => Arrange(() =>
        {
            var settings = Settings.Current;
            if (settings.ChartStacked) settings.TreemapHeightPercent = 100 - percent;   // the chart's share of the height
            else settings.ExploreTreeWidth = percent;
        });

        void Layout_Click(object sender, RoutedEventArgs e) => ToggleMenu(LayoutButton, LayoutMenu);

        /// <summary>
        /// The ways to lay Explore out, each drawn small beside its name: where the chart goes and how the room is
        /// shared. Arrange layout offers the same choices by dragging.
        /// </summary>
        internal ContextMenu LayoutMenu()
        {
            var menu = new ContextMenu();
            var settings = Settings.Current;
            AddChartPositions(menu.Items);
            Choice(menu.Items, Words.Get("Swap tree and chart"), SwapPanes);
            menu.Items.Add(new Separator());
            MenuHeading(menu.Items, "Room");
            Choice(menu.Items, Words.Get("More room for the tree"), () => GiveTree(65));
            Choice(menu.Items, Words.Get("Split equally"), SplitEqually);
            Choice(menu.Items, Words.Get("More room for the chart"), () => GiveTree(35));
            menu.Items.Add(new Separator());
            MenuNote(menu.Items, "Choose Arrange layout, then drag the tree or charts to any side.");
            return menu;
        }

        void SplitEqually() => Arrange(() =>
        {
            var settings = Settings.Current;
            if (settings.ChartStacked) settings.TreemapHeightPercent = 50;
            else settings.ExploreTreeWidth = 50;
        });

        MenuItem FolderMapMenu(ChartPanel panel = null)
        {
            var menu = new MenuItem { Header = Words.Get("Folder map options") };
            AddLevelsMenu(menu.Items, ChartKind.FolderMap, panel);
            AddSpaceOptions(menu.Items, ChartKind.FolderMap, panel);
            return menu;
        }
#if TESTS
        internal MenuItem FolderMapMenuForTest() => FolderMapMenu();
#endif

        internal void FolderMapAppearanceChanged()
        {
            FolderMap.Refresh();
            foreach (var panel in _panels)
                if (panel.Kind == ChartKind.FolderMap) panel.Chart.Refresh();
            UpdateFreeSpaceToggle();
            if (_kind == ChartKind.FolderMap) BuildLegend();
        }

        // The single-chart toolbar can give drive free space its own switch.
        bool ShowsFreeSpace => _kind == ChartKind.FolderMap || _kind == ChartKind.Treemap;
        bool FreeSpaceOn(ChartKind kind, ChartPanel panel = null) =>
            DisplayFor(kind, panel).FreeSpace ?? (kind == ChartKind.Treemap ? Settings.Current.TreemapFreeSpace : Settings.Current.FolderMapFreeSpace);
        bool CanShowFreeSpace => S.Tree == null || S.Tree.Metric == Core.SizeMetric.OnDisk;

        void UpdateFreeSpaceToggle()
        {
            bool shown = ShowsFreeSpace;
            FreeSpaceHost.Visibility = shown && !_freeSpaceInMenu ? Visibility.Visible : Visibility.Collapsed;
            if (!shown) return;
            _syncingFreeSpace = true;
            FreeSpaceToggle.IsChecked = FreeSpaceOn(_kind);
            _syncingFreeSpace = false;
            // the free space is part of the drive's size on disk; with the files' own sizes there is nothing to set it against
            bool onDisk = CanShowFreeSpace;
            FreeSpaceToggle.IsEnabled = onDisk;
            FreeSpaceToggle.ToolTip = onDisk ? Words.Get("Show the drive's free space in the chart")
                : Words.Get("The free space is shown with sizes on disk. Choose On disk to see it.");
        }

        bool _syncingFreeSpace;
        void FreeSpace_Changed(object sender, RoutedEventArgs e)
        {
            if (!_syncingFreeSpace && _ready) SetFreeSpace(_kind, null, FreeSpaceToggle.IsChecked == true);
        }

        void SetFreeSpace(ChartKind kind, ChartPanel panel, bool on)
        {
            var display = DisplayFor(kind, panel);
            display.FreeSpace = on;
            SetDisplay(kind, panel, display);
        }

        internal MenuItem TreemapOptionsMenu() => TreemapOptionsMenu(null);

        MenuItem TreemapOptionsMenu(ChartPanel panel)
        {
            var menu = new MenuItem { Header = Words.Get("Treemap options") };
            AddChartPositions(menu.Items);
            Choice(menu.Items, Words.Get("Split equally"), SplitEqually);
            menu.Items.Add(new Separator());
            AddLevelsMenu(menu.Items, ChartKind.Treemap, panel);
            AddSpaceOptions(menu.Items, ChartKind.Treemap, panel, "Show free space");
            if (panel == null)
            {
                AddLegendOption(menu.Items);
                menu.Items.Add(new Separator());
                Choice(menu.Items, Words.Get("Use classic treemap"), UseClassicTreemap);
                Choice(menu.Items, Words.Get("View file types in this folder"), () => FileTypesRequested?.Invoke(S.Folder));
            }
            return menu;
        }
    }
}
