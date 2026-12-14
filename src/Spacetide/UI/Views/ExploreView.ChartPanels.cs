using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Charts added beside Explore's own: two to four pictures of the same folder at once, each chosen from its own
    /// shortcut bar and settings. They follow the same folder and selection, and a
    /// click, a double-click, the wheel or a right-click in any of them does what it does in that chart on its own.
    /// </summary>
    public partial class ExploreView
    {
        sealed class ChartPanel
        {
            public ChartKind Kind;
            public IFolderChart Chart;
            public Grid Host;
            public PanelPicker Picker;
            public ChartDisplay[] Displays;
        }

        sealed class PanelPicker
        {
            public Border Slot;
            public Button Close;
            public Button Options;
            public Button Add;
            public Button Resize;
            public RadioButton[] Shortcuts = new RadioButton[Charts.ShortcutCount];
            public ToggleButton More;
            public System.Windows.Shapes.Path MoreIcon;
            public TextBlock Name;
        }

        readonly List<ChartPanel> _panels = new List<ChartPanel>();
        PanelPicker _mainPicker;

        /// <summary>Which chart this is: one of the toolbar's, or the one of a panel.</summary>
        ChartKind KindOf(IFolderChart chart)
        {
            int i = Array.IndexOf(_charts, chart);
            if (i >= 0) return (ChartKind)i;
            foreach (var panel in _panels)
                if (panel.Chart == chart) return panel.Kind;
            return _kind;
        }

        IFolderChart ChartUnder(object source)
        {
            // The card's own padding belongs to the visible chart. Its controls don't navigate folders.
            if (source == ChartCard) return VisibleChart;
            for (var d = source as DependencyObject; d != null && d != ChartSplit;
                 d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is IFolderChart chart) return chart;
            return null;
        }

        void Listen(IFolderChart chart)
        {
            chart.NodeClicked += node => ChartClicked(chart, node);
            chart.NodeContextMenu += (node, at) => ChartContext(chart, node, at);
            chart.NodeOpened += OpenFile;
            if (chart is TreemapChart map)
            {
                map.ExploreMode = true;
                map.DrillDown += node => S.Navigate(node == S.Folder ? S.ExploreRoot : node);
                map.ResetZoom += () => S.Navigate(S.ExploreRoot);
            }
        }

        void AddChart_Click(object sender, RoutedEventArgs e) => AddChartPanel();
        void CloseChart_Click(object sender, RoutedEventArgs e) => CloseMainChart();
        void ShowChart_Click(object sender, RoutedEventArgs e) => SetChartPaneVisible(true);

        void SetChartPaneVisible(bool visible)
        {
            var settings = Settings.Current;
            if (settings.ExploreChartVisible == visible) return;
            settings.ExploreChartVisible = visible;
            settings.Save();
            if (!visible && _room != ChartRoom.Page) LeaveFull();
            else ApplyPaneLayout();
        }

        void CloseMainChart()
        {
            if (_panels.Count > 0)
            {
                if (_room == ChartRoom.Screen) LeaveEnlarged();
                RemovePanel(_panels[0], promote: true);
            }
            else SetChartPaneVisible(false);
        }

        /// <summary>Another chart beside those on show: this one, or the first in the shortcut order that is not on show yet.</summary>
        internal void AddChartPanel(ChartKind? chosen = null)
        {
            if (_panels.Count >= Charts.MostPanels) return;
            if (_room == ChartRoom.Screen) LeaveEnlarged();
            SetChartPaneVisible(true);
            var kind = chosen ?? Settings.Current.ChartOrder.First(k => k != _kind && _panels.All(p => p.Kind != k));
            AddPanel(kind);
            SavePanels();
            ArrangePanels();
        }

        /// <summary>The charts saved with the settings, beside the chart of the toolbar.</summary>
        void RestorePanels()
        {
            if (_fullScreenPanel != null) LeaveEnlarged();
            foreach (var panel in _panels) ChartSplit.Children.Remove(panel.Host);
            _panels.Clear();
            var settings = Settings.Current;
            for (int i = 0; i < settings.ExtraCharts.Length; i++)
            {
                var displays = settings.ChartDisplays[i + 1] ??= new ChartDisplay[Charts.All.Length];
                AddPanel(settings.ExtraCharts[i], displays);
            }
            ArrangePanels();
        }

        void AddPanel(ChartKind kind, ChartDisplay[] displays = null)
        {
            var panel = new ChartPanel { Host = new Grid { ClipToBounds = true }, Displays = displays ?? new ChartDisplay[Charts.All.Length] };
            panel.Host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.Host.RowDefinitions.Add(new RowDefinition());
            var heading = new Border();
            panel.Host.Children.Add(heading);
            _panels.Add(panel);
            ChartSplit.Children.Add(panel.Host);
            panel.Picker = CreatePanelPicker(heading, () => panel.Kind, kind => ChoosePanelChart(panel, kind),
                () => PanelMenu(panel), () => ChartSettingsMenu(panel), () => RemovePanel(panel));
            SetPanelChart(panel, kind);
        }

        const int PanelShortcutWidth = 23, PanelMenuWidth = 34, PanelArrowWidth = 20, PanelOptionsWidth = 28, PanelOptionsGap = 6;

        PanelPicker CreatePanelPicker(Border heading, Func<ChartKind> current, Action<ChartKind> choose,
            Func<ContextMenu> menu, Func<ContextMenu> settings, Action closeChart)
        {
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            heading.Child = bar;
            var picker = new PanelPicker { Slot = new Border { ClipToBounds = true } };
            picker.Close = new Button
            {
                Style = (Style)FindResource("IconButton"), Width = 26, Height = 26, Padding = new Thickness(7),
                ToolTip = "Close this chart", VerticalAlignment = VerticalAlignment.Center,
                Content = new System.Windows.Shapes.Path { Data = Visuals.Icon("IcClose"), Style = (Style)FindResource("Icon"), Width = 10, Height = 10 },
            };
            picker.Close.Click += (s, e) => closeChart();
            DockPanel.SetDock(picker.Close, Dock.Right);
            bar.Children.Add(picker.Close);
            bar.Children.Add(picker.Slot);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            var strip = new DockPanel();
            picker.Slot.Child = strip;
            if (heading == MainHeading)
            {
                picker.Add = new Button { Style = (Style)FindResource("AddChartButton"), Margin = new Thickness(0, 0, 4, 0) };
                picker.Add.Click += AddChart_Click;
                DockPanel.SetDock(picker.Add, Dock.Right);
                strip.Children.Add(picker.Add);
            }
            strip.Children.Add(controls);
            controls.Children.Add(new Border
            {
                Style = (Style)FindResource("SegmentHost"), Padding = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Left, Child = buttons,
            });
            var style = (Style)FindResource("ChartChoice");
            for (int i = 0; i < picker.Shortcuts.Length; i++)
            {
                var button = new RadioButton { Style = style, Width = PanelShortcutWidth, Height = 23, Padding = new Thickness(0) };
                button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { PickerIcon(button, 13) } };
                button.Click += (s, e) => choose((ChartKind)button.Tag);
                buttons.Children.Add(picker.Shortcuts[i] = button);
            }
            var more = new ToggleButton { Style = style, Width = PanelMenuWidth, Height = 23, Padding = new Thickness(0), ClickMode = ClickMode.Press };
            picker.More = more;
            picker.MoreIcon = PickerIcon(more, 13);
            picker.Name = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center };
            picker.Name.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryInk");
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(picker.MoreIcon);
            var arrow = PickerIcon(more, 7);
            arrow.Data = Visuals.Icon("IcChevronDown");
            arrow.Margin = new Thickness(4, 1, 0, 0);
            content.Children.Add(arrow);
            more.Content = content;
            more.Click += (s, e) =>
            {
                FitPanelPicker(picker, current());
                ToggleMenu(more, menu);
            };
            buttons.Children.Add(more);
            Button ActionButton(string icon, string label)
            {
                var button = new Button
                {
                    Style = (Style)FindResource("IconButton"), Width = PanelOptionsWidth, Height = 26, Padding = new Thickness(6),
                    ToolTip = label, VerticalAlignment = VerticalAlignment.Center,
                    Content = new System.Windows.Shapes.Path { Data = Visuals.Icon(icon), Style = (Style)FindResource("Icon"), Width = 15, Height = 15 },
                };
                AutomationProperties.SetName(button, label);
                controls.Children.Add(button);
                return button;
            }
            var options = picker.Options = ActionButton("IcMore", "Chart settings");
            options.Margin = new Thickness(PanelOptionsGap, 0, 0, 0);
            options.ClickMode = ClickMode.Press;
            options.Click += (s, e) => ToggleMenu(options, settings);
            picker.Resize = ActionButton("IcFullscreenExit", "Exit full screen (Esc)");
            picker.Resize.Click += (s, e) => LeaveEnlarged();
            picker.Slot.SizeChanged += (s, e) => { if (e.WidthChanged) FitPanelPicker(picker, current()); };
            RefreshPanelShortcuts(picker, current());
            return picker;
        }

        static System.Windows.Shapes.Path PickerIcon(Control button, double size)
        {
            var icon = new System.Windows.Shapes.Path { Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding(nameof(Control.Foreground)) { Source = button });
            return icon;
        }

        void RefreshPanelShortcuts(PanelPicker picker, ChartKind current)
        {
            for (int i = 0; i < picker.Shortcuts.Length; i++)
            {
                var button = picker.Shortcuts[i];
                var info = Charts.Of(Settings.Current.ChartOrder[i]);
                button.Tag = info.Kind;
                ((System.Windows.Shapes.Path)((StackPanel)button.Content).Children[0]).Data = Visuals.Icon(info.Icon);
                button.ToolTip = info.Name + " — " + info.About;
                AutomationProperties.SetName(button, info.Name);
            }
            FitPanelPicker(picker, current);
        }

        void FitPanelPicker(PanelPicker picker, ChartKind current)
        {
            // Reserve the picker frame, dropdown, settings and Add before allocating space to shortcuts.
            var info = Charts.Of(current);
            var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
            double space = Math.Floor(picker.Slot.ActualWidth) - PanelMenuWidth - PanelOptionsWidth - PanelOptionsGap - 6;
            picker.Name.Text = info.Name;
            picker.Name.Visibility = Visibility.Visible;
            picker.Name.Measure(any);
            double nameWidth = Math.Ceiling(picker.Name.DesiredSize.Width);
            bool main = picker.Add != null && _room != ChartRoom.Screen;
            if (picker.Add != null)
            {
                bool add = main && _panels.Count < Charts.MostPanels;
                picker.Add.Visibility = add ? Visibility.Visible : Visibility.Collapsed;
                if (add)
                {
                    picker.Add.Content = "Add chart";
                    picker.Add.Measure(any);
                    if (space < picker.Add.DesiredSize.Width + nameWidth + PanelOptionsWidth)
                    {
                        picker.Add.Content = "";
                        picker.Add.Measure(any);
                    }
                    space -= picker.Add.DesiredSize.Width;
                }
            }
            bool resize = _room == ChartRoom.Screen || main && _room == ChartRoom.Window;
            picker.Resize.Visibility = resize ? Visibility.Visible : Visibility.Collapsed;
            if (resize)
            {
                space -= PanelOptionsWidth;
                string label = (string)LeaveFullBtn.ToolTip;
                picker.Resize.ToolTip = label;
                AutomationProperties.SetName(picker.Resize, label);
            }
            if (space < nameWidth)
            {
                picker.Name.Visibility = Visibility.Collapsed;
                nameWidth = 0;
            }
            // Reserve room for a long shortcut name, so switching from Bars to Folder map keeps the bar in place.
            double extra = IsShortcut(current) ? PanelMenuWidth - PanelArrowWidth : 0;
            bool shortcuts = space + extra >= Charts.ShortcutCount * PanelShortcutWidth + Math.Max(80, nameWidth) &&
                (!Settings.Current.Simple || _panels.Count > 0);
            ToggleButton selected = picker.More;
            for (int i = 0; i < picker.Shortcuts.Length; i++)
            {
                var button = picker.Shortcuts[i];
                button.Visibility = shortcuts ? Visibility.Visible : Visibility.Collapsed;
                button.IsChecked = shortcuts && Equals(button.Tag, current);
                if (button.IsChecked == true) selected = button;
                button.Width = PanelShortcutWidth + (button == selected ? nameWidth : 0);
            }
            var target = (StackPanel)selected.Content;
            if (picker.Name.Parent != target)
            {
                (picker.Name.Parent as Panel)?.Children.Remove(picker.Name);
                target.Children.Insert(1, picker.Name);
            }
            picker.More.IsChecked = selected == picker.More;
            picker.More.Width = selected == picker.More ? PanelMenuWidth + nameWidth : PanelArrowWidth;
            picker.MoreIcon.Visibility = selected == picker.More ? Visibility.Visible : Visibility.Collapsed;
            picker.MoreIcon.Data = Visuals.Icon(info.Icon);
            picker.More.ToolTip = "Choose a chart. Current chart: " + info.Name;
            AutomationProperties.SetName(picker.More, (string)picker.More.ToolTip);
            AutomationProperties.SetName(picker.Options, info.Name + " chart settings");
            AutomationProperties.SetName(picker.Close, "Close " + info.Name + " chart");
        }

        ContextMenu MainPanelMenu()
        {
            var menu = ChartMenu();
            menu.Items.Add(new Separator());
            Choice(menu.Items, "Close this chart", CloseMainChart);
            return menu;
        }

        void SetPanelChart(ChartPanel panel, ChartKind kind)
        {
            if (panel.Chart != null) panel.Host.Children.Remove((UIElement)panel.Chart);
            var chart = ChartPreview.CreateChart(kind);
            var element = (FrameworkElement)chart;
            element.Margin = ((FrameworkElement)_charts[(int)kind]).Margin;
            Grid.SetRow(element, 1);
            panel.Host.Children.Add(element);
            panel.Kind = kind;
            panel.Chart = chart;
            ApplyDisplay(kind, chart, DisplayFor(kind, panel));
            Listen(chart);
            if (chart is TreemapChart map) map.Zoomed = Treemap.Zoomed;
            if (S.Tree != null && S.Folder >= 0)
            {
                GiveFolder(chart, S.Tree, S.Folder);
                chart.SetHighlight(S.Selected);
            }
            FitPanelPicker(panel.Picker, kind);
        }

        ContextMenu PanelMenu(ChartPanel panel)
        {
            var menu = new ContextMenu();
            foreach (var kind in Settings.Current.ChartOrder)
            {
                var item = ChartChoice(kind, kind == panel.Kind);
                item.Click += (s, a) => ChoosePanelChart(panel, kind);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            Choice(menu.Items, "Close this chart", () => RemovePanel(panel));
            return menu;
        }

        void ChoosePanelChart(ChartPanel panel, ChartKind kind)
        {
            if (panel.Kind == kind || !_panels.Contains(panel)) return;
            SetPanelChart(panel, kind);
            SavePanels();
        }

        void RemovePanel(ChartPanel panel, bool promote = false)
        {
            if (panel == _fullScreenPanel) LeaveEnlarged();
            if (!_panels.Remove(panel)) return;
            ChartSplit.Children.Remove(panel.Host);
            if (promote)
            {
                Settings.Current.Chart = panel.Kind;
                Settings.Current.ChartDisplays[0] = panel.Displays;
                ApplyMainDisplays();
            }
            SavePanels();
            if (promote) ShowChart(panel.Kind);
            ArrangePanels();
        }

        void SavePanels()
        {
            Settings.Current.ExtraCharts = _panels.Select(p => p.Kind).ToArray();
            for (int i = 0; i < Charts.MostPanels; i++)
                Settings.Current.ChartDisplays[i + 1] = i < _panels.Count ? _panels[i].Displays : null;
            Settings.Current.Save();
        }

        (int Columns, int Rows, bool SpanTop) _panelLayout;

        // Use the space left after the legend and filters. A shallow strip needs a single row even at four
        // charts. In a squarer pane, let the first of three charts occupy the spare cell.
        (int Columns, int Rows, bool SpanTop) PanelLayout()
        {
            int count = _room == ChartRoom.Screen ? 1 : 1 + _panels.Count;
            if (count == 1) return (1, 1, false);
            double w = ChartSplit.ActualWidth, h = ChartSplit.ActualHeight;
            if (w >= count * 150 && w >= h * (count == 2 ? 1.25 : count == 3 ? 2 : 2.75))
                return (count, 1, false);
            if (count == 2 || h >= count * 150 && h >= w * (count == 3 ? 1.7 : 2.2))
                return (1, count, false);
            return (2, 2, count == 3 && w < h * 1.25);
        }

        void ChartSplit_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_panels.Count > 0 && PanelLayout() != _panelLayout) ArrangePanels();
        }

        void ArrangePanels()
        {
            bool single = _room == ChartRoom.Screen;
            int count = single ? 1 : 1 + _panels.Count;
            var (columns, rows, spanTop) = _panelLayout = PanelLayout();
            bool span = columns * rows > count;
            static void Cells<T>(IList<T> list, int n, Func<T> make)
            {
                while (list.Count > n) list.RemoveAt(list.Count - 1);
                while (list.Count < n) list.Add(make());
            }
            Cells(ChartSplit.ColumnDefinitions, columns, () => new ColumnDefinition());
            Cells(ChartSplit.RowDefinitions, rows, () => new RowDefinition());
            for (int i = 0; i <= _panels.Count; i++)
            {
                var panel = i == 0 ? null : _panels[i - 1];
                var cell = (FrameworkElement)panel?.Host ?? MainCell;
                cell.Visibility = !single || panel == _fullScreenPanel ? Visibility.Visible : Visibility.Collapsed;
                if (cell.Visibility == Visibility.Collapsed) continue;
                if (panel != null) FitPanelPicker(panel.Picker, panel.Kind);
                int index = single ? 0 : i;
                int column = index % columns, row = index / columns;
                if (span && index > 0)
                {
                    column = spanTop ? index - 1 : 1;
                    row = spanTop ? 1 : index - 1;
                }
                int across = spanTop && index == 0 ? 2 : 1;
                int down = span && !spanTop && index == 0 ? 2 : 1;
                Place(cell, column, row, across, down);
                // Divide each gap between the neighbouring cells so the plots have equal room.
                cell.Margin = new Thickness(12.0 * column / columns, 12.0 * row / rows,
                    12.0 * (columns - column - across) / columns, 12.0 * (rows - row - down) / rows);
            }
            DrawDividers(columns, rows, spanTop, span && !spanTop);
            UpdateChartHeader();
        }

        void UpdateChartHeader()
        {
            bool compact = _panels.Count > 0 || Settings.Current.Simple;
            if (compact && _mainPicker == null)
                _mainPicker = CreatePanelPicker(MainHeading, () => _kind, ShowChart, MainPanelMenu, () => ChartSettingsMenu(), CloseMainChart);
            MainHeading.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            ChartTools.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            FitChartFooter();
            FitToolbar();
            AddChartBtn.IsEnabled = _panels.Count < Charts.MostPanels;
        }

        readonly List<UIElement> _dividers = new List<UIElement>();

        void DrawDividers(int columns, int rows, bool spanTop, bool spanLeft)
        {
            foreach (var line in _dividers) ChartSplit.Children.Remove(line);
            _dividers.Clear();
            void Line(int column, int row, bool vertical, int span)
            {
                var line = new Border
                {
                    Width = vertical ? 1 : double.NaN, Height = vertical ? double.NaN : 1, IsHitTestVisible = false,
                    HorizontalAlignment = vertical ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
                    VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Top,
                    Margin = vertical ? new Thickness(12.0 * column / columns - 6, spanTop ? 6 : 0, 0, 0)
                        : new Thickness(spanLeft ? 6 : 0, 12.0 * row / rows - 6, 0, 0),
                };
                line.SetResourceReference(Border.BackgroundProperty, "Line");
                Grid.SetColumn(line, column);
                Grid.SetRow(line, row);
                if (vertical) Grid.SetRowSpan(line, span); else Grid.SetColumnSpan(line, span);
                ChartSplit.Children.Add(line);
                _dividers.Add(line);
            }
            for (int column = 1; column < columns; column++) Line(column, spanTop ? 1 : 0, true, spanTop ? 1 : rows);
            for (int row = 1; row < rows; row++) Line(spanLeft ? 1 : 0, row, false, spanLeft ? 1 : columns);
        }

#if TESTS
        internal bool ChartsOnlyForTest => _room != ChartRoom.Page;
        internal MenuItem ChartsOnlyMenuForTest() => ChartSettingsMenu().Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Hide folder list and navigation"));
        internal int PanelCountForTest => _panels.Count;
        internal IFolderChart PanelChartForTest(int i) => _panels[i].Chart;
        internal ChartKind PanelKindForTest(int i) => _panels[i].Kind;
        internal RadioButton[] PanelShortcutsForTest(int i) => _panels[i].Picker.Shortcuts;
        internal Button PanelSettingsButtonForTest(int i) => i < 0 ? _mainPicker.Options : _panels[i].Picker.Options;
        internal ToggleButton PanelTypeButtonForTest(int i) => i < 0 ? _mainPicker.More : _panels[i].Picker.More;
        internal Button MainCloseForTest => _mainPicker.Close;
        internal Button PanelCloseForTest(int i) => _panels[i].Picker.Close;
        internal TextBlock PanelNameForTest(int i) => (i < 0 ? _mainPicker : _panels[i].Picker).Name;
        internal Button PanelAddForTest => _mainPicker.Add;
        internal Button PanelResizeForTest(int i) => i < 0 ? _mainPicker.Resize : _panels[i].Picker.Resize;
        internal void RemovePanelForTest(int i) => RemovePanel(_panels[i]);
#endif
    }
}
