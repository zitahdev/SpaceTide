#if TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        async Task CheckSunburstDetails(ExploreView page, Action<bool, string> check)
        {
            var source = new TreeBuilder(36, 2048, false);
            int root = source.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = source.AddNode(root, "Archive", NodeFlags.Directory);
            int nested = source.AddNode(folder, "Nested.bin", NodeFlags.None);
            source.Alloc[nested] = source.Size[nested] = 180000;
            int child = source.AddNode(folder, "Subfolder", NodeFlags.Directory);
            int leaf = source.AddNode(child, "Leaf.bin", NodeFlags.None);
            source.Alloc[leaf] = source.Size[leaf] = 60000;
            long looseBytes = 0;
            int first = -1;
            for (int i = 0; i < 30; i++)
            {
                int file = source.AddNode(root, $"File-{i:00}.bin", NodeFlags.None);
                if (i == 0) first = file;
                source.Alloc[file] = source.Size[file] = i == 29 ? 1 : (30 - i) * 10000;
                looseBytes += source.Size[file];
            }
            var tree = FileTree.Build(source, root, @"T:\");
            AppState.I.SetTree(tree);
            page.ShowChart(ChartKind.Sunburst);
            page.ColSunburstFolders.IsChecked = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var plot = page.Sunburst;
            check(plot.ShowHover(folder) && plot.ShowHover(child) && !plot.ShowHover(first) && !plot.ShowHover(nested) && !plot.ShowHover(leaf) &&
                plot.SliceBytesForTest(folder) == 240000 && plot.SliceBytesForTest(child) == 60000 &&
                plot.SliceBytesForTest(SunburstChart.DirectFiles) == looseBytes,
                "Sunburst Folders keeps nested folder slices and byte totals, with one slice for all loose files.");

            AppState.I.Navigate(child);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(!plot.ShowHover(leaf) && plot.SliceBytesForTest(SunburstChart.DirectFiles) == 60000,
                "A file-only folder in Sunburst Folders takes one Files here slice.");
            AppState.I.Navigate(root);
            page.ColSunburstFiles.IsChecked = true;
            check(page.Sunburst.ItemColor(tree, folder, 1, 0, 0) == SunburstChart.NeutralItemColor &&
                page.Sunburst.ItemColor(tree, first, 0, 0, 0) != SunburstChart.NeutralItemColor,
                "Sunburst Files colors files and uses the neutral color for folders.");
            page.ShowChart(ChartKind.Treemap);
            page.ShowChart(ChartKind.Sunburst);
            check(page.ColSunburstFiles.IsChecked == true, "Switching charts keeps the Sunburst color choice.");
            page.ColFolder.IsChecked = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(plot.ShowHover(first) && plot.ShowHover(nested) && plot.ShowHover(leaf),
                "Sunburst Items shows individual files at every depth again.");

            AppState.I.Navigate(child);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var edge = new Point(plot.ActualWidth / 2, plot.ActualHeight / 2 - Math.Min(plot.ActualWidth, plot.ActualHeight) * 0.4);
            check(plot.NodeAt(edge) == leaf, "A single Sunburst ring fills the available radius and takes input near its outside edge.");

            AppState.I.Navigate(root);
            plot.Width = 260;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            int narrowLabels = plot.LabelsForTest;
            plot.Width = 620;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(plot.LabelsForTest > narrowLabels, "A wider Sunburst draws more labels when its slices have room.");
            plot.ClearValue(FrameworkElement.WidthProperty);
        }

        async Task CheckExploreColumnWidths(ExploreView page, Action<bool, string> check, string output)
        {
            const long bytes = 12439145635840;
            var builder = new TreeBuilder(8, 1024, false);
            int root = builder.AddNode(-1, @"T:\", NodeFlags.Directory);
            foreach (var name in new[] { "First.bin", "Second.bin" })
            {
                int id = builder.AddNode(root, name, NodeFlags.None);
                builder.Size[id] = builder.Alloc[id] = bytes / 2;
            }
            AppState.I.SetTree(FileTree.Build(builder, root, @"T:\"));
            var list = page.TreeList;
            UpdateLayout();
            Thumb Grip(GridViewColumn column)
            {
                var header = Find<GridViewColumnHeader>(list, h => h.Column == column);
                return (Thumb)header.Template.FindName("PART_HeaderGripper", header);
            }
            bool CanGrab(Thumb grip)
            {
                var line = Find<System.Windows.Shapes.Rectangle>(grip, r => true);
                var at = line.TranslatePoint(new Point(line.ActualWidth / 2, line.ActualHeight / 2), list);
                for (var hit = list.InputHitTest(at) as Visual; hit != null; hit = VisualTreeHelper.GetParent(hit) as Visual)
                    if (hit == grip) return true;
                return false;
            }
            void Drag(Thumb grip, double delta, bool cancel = false)
            {
                grip.RaiseEvent(new DragStartedEventArgs(0, 0));
                grip.RaiseEvent(new DragDeltaEventArgs(delta, 0));
                UpdateLayout();
                grip.RaiseEvent(new DragCompletedEventArgs(delta, 0, cancel));
                UpdateLayout();
            }
            var size = page.SizeColumn;
            var bar = page.BarColumn;
            var last = page.TypeColumn;
            var nameColumn = page.NameColumn;
            var columns = ((GridView)list.View).Columns;
            var scroll = Find<ScrollViewer>(list, _ => true);
            double[] Widths() => columns.Select(c => c.Width).ToArray();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(columns.Last() == last && columns[columns.Count - 2] == page.RecentColumn &&
                columns.Contains(page.ChangedColumn) && columns.Contains(page.FilesColumn) &&
                columns.All(c => c.Width > 0) && scroll.ScrollableWidth > 0,
                "The narrow tree keeps its default columns and offers a horizontal scrollbar to reach them.");
            scroll.ScrollToRightEnd();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var lastGrip = Grip(last);
            var lastLabel = Find<TextBlock>(list, t => t.Text == HeaderSort.Title(last));
            var heading = new TextBlock { Text = lastLabel.Text, FontFamily = lastLabel.FontFamily, FontSize = lastLabel.FontSize, FontWeight = lastLabel.FontWeight };
            heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            check(CanGrab(lastGrip) && last.Width >= heading.DesiredSize.Width + 16 &&
                Find<GridViewColumnHeader>(list, h => h.Role == GridViewColumnHeaderRole.Padding) is GridViewColumnHeader padding &&
                ((Thumb)padding.Template.FindName("PART_HeaderGripper", padding)).Visibility == Visibility.Collapsed,
                "The last heading fits its label and its divider receives pointer hits after scrolling right.");
            var beforeDrag = Widths();
            double extent = scroll.ScrollableWidth;
            Drag(lastGrip, 56);
            check(Widths().Select((width, i) => width - beforeDrag[i]).SequenceEqual(beforeDrag.Select((_, i) => i == columns.Count - 1 ? 56d : 0d)) &&
                scroll.ScrollableWidth > extent && ColumnFit.Load("explore").TryGetValue("type", out double trailingWidth) && trailingWidth == last.Width,
                "The rightmost divider changes and saves only the last column and extends the scrollbar.");
            last.Width = double.NaN;
            scroll.ScrollToRightEnd();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(Widths().SequenceEqual(beforeDrag) && ColumnFit.Load("explore").Count == 0,
                "The rightmost divider also resets to automatic width.");

            var changed = page.RecentColumn;
            int changedIndex = columns.IndexOf(changed);
            var changedGrip = Grip(changed);
            check(CanGrab(changedGrip), "The divider immediately before the last heading still receives pointer hits.");
            Drag(changedGrip, 96);
            AppState.I.NotifyDataChanged();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var saved = ColumnFit.Load("explore");
            check(saved.TryGetValue("recent", out var stored) &&
                Widths().Select((width, i) => width - beforeDrag[i]).SequenceEqual(beforeDrag.Select((_, i) => i == changedIndex ? 96d : 0d)) &&
                saved.Count == 1 && Math.Abs(stored - changed.Width) <= 0.5,
                "The divider before the last heading changes and saves only its own column, including after a refresh.");
            Drag(changedGrip, -48, cancel: true);
            check(Math.Abs(changed.Width - stored) <= 0.5, "Canceling a drag restores the dragged column.");
            changed.Width = double.NaN;
            scroll.ScrollToLeftEnd();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(Widths().SequenceEqual(beforeDrag) && ColumnFit.Load("explore").Count == 0,
                "Double-clicking the divider restores the measured width and follows future content again.");

            Width = 1500;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            scroll.ScrollToLeftEnd();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var label = Find<TextBlock>(list, t => t.Text == Format.Bytes(bytes));
            var probe = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            check(label.ActualWidth + 0.5 >= probe.DesiredSize.Width, "The complete multi-terabyte byte count fits automatically.");
            var barGrip = Grip(bar);
            var sizeGrip = Grip(size);
            check(CanGrab(barGrip) && CanGrab(sizeGrip), "Both dividers bordering On disk receive pointer hits.");
            double barStart = bar.Width, sizeStart = size.Width;
            var half = Find<FolderShareBar>(list, b => b.Fraction == 0.5);
            double track = half.ActualWidth;
            Drag(barGrip, -12);
            check(Math.Abs(bar.Width - (barStart - 12)) < 0.5 && size.Width == sizeStart &&
                Math.Abs(half.ActualWidth - (track - 12)) < 0.5 &&
                Math.Abs(VisualTreeHelper.GetDrawing(half).Children.Last().Bounds.Width - half.ActualWidth / 2) < 0.5,
                "Dragging the bar divider changes only the proportional bars and keeps the entire byte value visible.");
            bar.Width = double.NaN;
            Drag(Grip(nameColumn), 24 - nameColumn.Width);
            Width = 2300;
            AppState.I.NotifyDataChanged();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(nameColumn.Width == 24 && CanGrab(Grip(nameColumn)) && ColumnFit.Load("explore").TryGetValue("name", out var manual) && manual == 24,
                "Name can shrink to 24 and stays there through a refresh and a wider viewport.");
            nameColumn.Width = double.NaN;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(Widths().SequenceEqual(beforeDrag), "In a wide viewport Name returns to its compact content width.");
            // rows enough for the vertical scroll bar: the fitted tree has no sideways one beside it
            var many = new TreeBuilder(8, 1024, false);
            int top = many.AddNode(-1, @"T:\", NodeFlags.Directory);
            for (int i = 0; i < 80; i++)
            {
                int id = many.AddNode(top, "File " + i + ".bin", NodeFlags.None);
                many.Size[id] = many.Alloc[id] = 1000 + i;
            }
            AppState.I.SetTree(FileTree.Build(many, top, @"T:\"));
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible && scroll.ScrollableWidth == 0,
                "With its vertical scroll bar showing, the fitted tree has no sideways scroll bar.");
            await Capture(Path.ChangeExtension(output, ".columns.png"), list);
            Width = 1040;
        }

        static bool CompactCommand(MenuItem item)
        {
            if (item == null || item.ActualHeight < 19 || item.ActualHeight > 22) return false;
            var label = Descendants<TextBlock>(item).FirstOrDefault(t => Equals(t.Text, item.Header));
            return label != null && label.FontSize == 12 && label.ActualHeight <= item.ActualHeight &&
                item.InputHitTest(new Point(5, .5)) != null && item.InputHitTest(new Point(5, item.ActualHeight - .5)) != null;
        }

        /// <summary>
        /// A right-click on a row of the file list opens its menu and leaves the row picked and the chart where they
        /// were; "Show in chart" in that menu then moves them.  A left press through the same path must still
        /// pick, so that the check cannot pass on a press that never reached the row.
        /// </summary>
        async Task CheckRowRightClick(ExploreView page, Func<int, TreeRow> row, int folder, int nested, Action<bool, string> check)
        {
            var state = AppState.I;
            ListViewItem Item(int n)
            {
                page.TreeList.ScrollIntoView(row(n));
                page.TreeList.UpdateLayout();
                return (ListViewItem)page.TreeList.ItemContainerGenerator.ContainerFromItem(row(n));
            }
            UIElement Cells(int n) => Find<GridViewRowPresenter>(Item(n), _ => true);
            void Press(int n, MouseButton button)
            {
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button) { RoutedEvent = Mouse.PreviewMouseDownEvent };
                Cells(n).RaiseEvent(down);
                down.RoutedEvent = Mouse.MouseDownEvent;   // as WPF raises it after its preview: handled if the preview was
                Cells(n).RaiseEvent(down);
            }
            // as WPF does on the button's release: the menu opens unless the event is handled
            ContextMenu RightClick(int n)
            {
                Press(n, MouseButton.Right);
                var opening = (ContextMenuEventArgs)typeof(ContextMenuEventArgs).GetConstructor(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                    new[] { typeof(object), typeof(bool), typeof(double), typeof(double) }, null).Invoke(new object[] { Cells(n), true, 4.0, 4.0 });
                opening.RoutedEvent = ContextMenuService.ContextMenuOpeningEvent;
                Cells(n).RaiseEvent(opening);
                if (opening.Handled) return null;
                page.TreeList.ContextMenu.PlacementTarget = page.TreeList;
                page.TreeList.ContextMenu.IsOpen = true;
                return page.TreeList.ContextMenu;
            }
            MenuItem ShowInChart(ContextMenu menu) => menu?.Items.OfType<MenuItem>().SingleOrDefault(i => Equals(i.Header, "Show in chart"));
            bool Picked(int n) => state.Selected == n && state.Folder == n && (page.TreeList.SelectedItem as TreeRow)?.Node == n;
            Task Settle() => Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle).Task;

            Press(folder, MouseButton.Left);
            await Settle();
            check(Picked(folder), "A left press on a row picks it and shows it in the chart.");

            var item = Item(nested);
            var shade = (Border)item.Template.FindName("Bd", item);
            var menu = RightClick(nested);
            await Settle();
            var show = ShowInChart(menu);
            var hover = (SolidColorBrush)page.FindResource("HoverOverlay");
            check(menu != null && menu.IsOpen && Picked(folder) && !item.IsSelected && show != null && show.IsEnabled &&
                shade.Background is SolidColorBrush b && b.Color == hover.Color,
                "A right-click on another row opens its menu, shades that row and leaves the picked row and the chart as they were.");
            check(CompactCommand(show), "The tree menu uses compact labels and the whole row receives clicks.");
            if (menu != null) menu.IsOpen = false;
            await Settle();
            check(shade.ReadLocalValue(Border.BackgroundProperty) == DependencyProperty.UnsetValue, "Closing the menu takes the shade off the row.");
            show?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            check(Picked(nested), "Show in chart picks the folder and shows it in the chart.");

            menu = RightClick(nested);
            await Settle();
            check(ShowInChart(menu)?.IsEnabled == false && shade.ReadLocalValue(Border.BackgroundProperty) == DependencyProperty.UnsetValue,
                "On the picked folder the chart already shows, Show in chart is greyed out and the row keeps its picked colour.");
            if (menu != null) menu.IsOpen = false;
            page.TreeList.SelectedItems.Add(row(folder));
            menu = RightClick(folder);
            await Settle();
            check(page.TreeList.SelectionMode == SelectionMode.Extended && page.TreeList.SelectedItems.Count == 2 &&
                state.Selected == nested && menu != null && ShowInChart(menu) == null &&
                menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Compress") && i.HasItems),
                "Right-clicking a multi-selection offers compression for the batch without navigating the chart.");
            if (menu != null) menu.IsOpen = false;
            page.TreeList.SelectedItems.Remove(row(folder));
        }

        async Task CheckPaneLayouts(ExploreView page, int node, Action<bool, string> check)
        {
            double width = Width, height = Height;
            var s = Settings.Current;
            var oldPosition = s.ExploreChartPosition;
            int treeWidth = s.ExploreTreeWidth, chartHeight = s.TreemapHeightPercent;
            async Task Draw() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            Rect Box(FrameworkElement e) => e.TransformToAncestor(page.Body).TransformBounds(new Rect(e.RenderSize));
            MenuItem[] Choices(ContextMenu menu) => menu.Items.OfType<MenuItem>().Where(i => i.IsCheckable).ToArray();
            var positions = new[] { "Right of tree", "Left of tree", "Above tree", "Below tree" };
            bool stable = true;
            bool checkSpacing = true;
            void Pick(string label)
            {
                page.LayoutButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = page.LayoutButton.ContextMenu;
                var choices = Choices(menu);
                stable &= menu.IsOpen && choices.Length == 4 && choices.All(i => i.IsVisible && i.IsEnabled) &&
                    choices.Take(4).Select(i => (string)i.Header).SequenceEqual(positions);
                if (checkSpacing)
                {
                    menu.UpdateLayout();
                    var first = choices[0];
                    var next = choices[1];
                    var top = (Border)first.Template.FindName("Bd", first);
                    var bottom = (Border)next.Template.FindName("Bd", next);
                    double gap = bottom.TranslatePoint(new Point(), menu).Y - top.TranslatePoint(new Point(0, top.ActualHeight), menu).Y;
                    check(gap >= 4 && first.InputHitTest(new Point(5, first.ActualHeight - .5)) != null &&
                        next.InputHitTest(new Point(5, .5)) != null, "Adjacent menu highlights have a visible gap and both row edges receive clicks.");
                    checkSpacing = false;
                }
                var target = choices.Single(i => Equals(i.Header, label));
                menu.IsOpen = false;
                target.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var reopened = page.LayoutMenu();
                var active = Choices(reopened).Where(i => i.IsChecked).ToArray();
                stable &= active.Length == 1 && Equals(active[0].Header, label) &&
                    !reopened.Items.OfType<MenuItem>().Any(i => (i.Header as string)?.Contains("details") == true);
            }
            try
            {
                foreach (var size in new[] { new Size(1040, 640), new Size(1280, 800), new Size(1650, 960) })
                {
                    Width = size.Width;
                    Height = size.Height;
                    foreach (var position in positions)
                    {
                        bool stacked = position == "Above tree" || position == "Below tree";
                        Pick(position);
                        var failures = new List<string>();
                        foreach (var chart in Charts.All)
                        {
                            page.ShowChart(chart.Kind);
                            await Draw();
                            var plot = (FrameworkElement)page.ChartForTest;
                            var card = Box(page.ChartCard);
                            var list = Box(page.ListCard);
                            var tools = Box(page.ChartTools);
                            var graph = Box(plot);
                            bool panes = position == "Above tree" ? card.Bottom <= list.Top :
                                position == "Below tree" ? card.Top >= list.Bottom :
                                position == "Left of tree" ? card.Right <= list.Left : card.Left >= list.Right;
                            // the two panes share the page between them: each spans it the other way
                            panes &= stacked ? Math.Abs(card.Width - page.Body.ActualWidth) <= 1 && Math.Abs(list.Width - page.Body.ActualWidth) <= 1 :
                                Math.Abs(card.Height - page.Body.ActualHeight) <= 1 && Math.Abs(list.Height - page.Body.ActualHeight) <= 1;
                            var options = page.ChartOptions;
                            bool freeSpace = chart.Kind != ChartKind.FolderMap && chart.Kind != ChartKind.Treemap ? !page.FreeSpaceHost.IsVisible :
                                page.ChartOptions.IsVisible || page.FreeSpaceHost.IsVisible && Box(page.FreeSpaceHost).Right <= card.Right;
                            // the row holds everything it shows in one line
                            var row = Box(page.ViewMore);
                            bool oneLine = page.Switches.Children.OfType<FrameworkElement>().Where(e => e.IsVisible)
                                .All(e => Math.Abs(Box(e).Top + Box(e).Height / 2 - (row.Top + row.Height / 2)) < 8);
                            bool controls = tools.Left >= card.Left && tools.Right <= card.Right + 1 && tools.Bottom <= graph.Top + 1 &&
                                Box(options).Right <= card.Right && Box(options).Left >= row.Right - 1 && options.IsVisible && freeSpace && oneLine &&
                                Math.Abs(Box(options).Top - Box(page.ViewMore).Top) < 8 &&
                                (page.NamesToggle.IsVisible && page.FullToggle.IsVisible && page.FindName("EnlargeToggle") == null || page.ChartOptions.IsVisible);
                            if (!panes || !controls || !plot.IsVisible ||
                                graph.Height < 80 || graph.Width < 145 || page.ChartMenu().Items.OfType<MenuItem>().Count(i => i.Tag is ChartKind) != Charts.All.Length)
                                failures.Add(chart.Name + " " + (int)graph.Width + "x" + (int)graph.Height);
                        }
                        check(failures.Count == 0, $"All charts fit {size.Width} × {size.Height}, {position}, with reachable controls" +
                            (failures.Count == 0 ? "." : " (" + string.Join(", ", failures) + ")."));
                    }
                }
                Width = 1040;
                Height = 640;
                Pick("Right of tree");
                page.ShowChart(ChartKind.Cloud);
                await Draw();
                void ChartOption(string name)
                {
                    page.ChartOptions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var menu = page.ChartOptions.ContextMenu;
                    var option = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, name));
                    menu.IsOpen = false;
                    option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                bool labels = page.NamesToggle.IsChecked == true;
                ChartOption("Show sizes");
                bool changed = page.NamesToggle.IsChecked != labels;
                ChartOption("Show sizes");
                ChartOption("Full screen");
                await Draw();
                bool expanded = page.FullToggle.IsChecked == true && page.LeaveFullBtn.IsVisible;
                page.LeaveFullBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Draw();
                check(changed && page.NamesToggle.IsChecked == labels && expanded && page.ListCard.IsVisible,
                    "The narrow chart menu toggles its size labels and opens full screen; leaving restores the split.");
                Width = 1650;
                Height = 960;
                await Draw();
                // A real splitter gesture must update both panels and persist the ratio.
                double start = page.ListCard.ActualWidth;
                page.Splitter.RaiseEvent(new DragStartedEventArgs(0, 0));
                page.Splitter.RaiseEvent(new DragDeltaEventArgs(75, 0));
                await Draw();
                check(Math.Abs(page.ListCard.ActualWidth - start - 75) <= 2, "The tree and chart move while the vertical divider is held.");
                page.Splitter.RaiseEvent(new DragCompletedEventArgs(75, 0, false));
                await Draw();
                check(Math.Abs(page.ListCard.ActualWidth - start - 75) <= 2 &&
                    Math.Abs(s.ExploreTreeWidth / 100.0 - page.ListCard.ActualWidth / (page.Body.ActualWidth - 10)) < .01,
                    "Dragging the column divider resizes both panes and saves the new ratio.");
                page.ShowChart(ChartKind.Treemap);
                await Draw();
                var itemMenu = page.TreemapMenu(node, new Point());
                var recycle = itemMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Move to Recycle Bin"));
                check(!itemMenu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Item details")) && !page.Body.Children.OfType<FrameworkElement>()
                    .Any(e => e.IsVisible && e != page.ListCard && e != page.ChartCard && e != page.Splitter && e != page.HeightSplitter && e != page.DockPreview && e != page.DockGuides),
                    "Explore has the tree and the chart, no item details: an item's menu has its actions.");
                bool reviewed = false;
                // Close the real modal with Cancel. No removal should ever be confirmed by this check.
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this && w.IsVisible);
                    if (dialog == null) return;
                    var cancel = Find<Button>(dialog, b => b.IsCancel);
                    reviewed = dialog.Title == "Move to Recycle Bin?" && cancel?.IsDefault == true &&
                        Find<TextBlock>(dialog, t => t.Text.Contains(AppState.I.Tree.GetPath(node))) != null;
                    if (cancel == null) dialog.Close();
                    else cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }), DispatcherPriority.ApplicationIdle);
                recycle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                check(reviewed && AppState.I.Tree.IsAlive(node), "Move to Recycle Bin opens an owned confirmation showing the target path. Cancel keeps the item.");
                check(ArrangePage.IsVisible && !page.TreeGrip.IsVisible && !page.ChartGrip.IsVisible, "Explore reserves dragging for Arrange layout.");
                ArrangePage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Draw();
                check(FinishArrangement.IsVisible && ResetArrangement.IsVisible && !ArrangePage.IsVisible &&
                    FinishArrangement.ActualWidth >= 100 && FinishArrangement.ActualHeight >= 32,
                    "Arrange layout replaces the title action with Done and Reset on the page.");
                check(page.TreeGrip.IsVisible && page.ChartGrip.IsVisible && page.Splitter.IsVisible, "Arrange layout exposes both panes and keeps the divider available.");
                bool Drag(Thumb grip, Point at, bool cancel = false)
                {
                    var start = new Point(grip.ActualWidth / 2, grip.ActualHeight / 2);
                    var delta = at - grip.TranslatePoint(start, page.Body);
                    grip.RaiseEvent(new DragStartedEventArgs(start.X, start.Y));
                    grip.RaiseEvent(new DragDeltaEventArgs(delta.X, delta.Y));
                    bool preview = page.DockPreview.IsVisible;
                    grip.RaiseEvent(new DragCompletedEventArgs(delta.X, delta.Y, cancel));
                    return preview && !page.DockPreview.IsVisible;
                }
                var bottom = new Point(page.Body.ActualWidth / 2, page.Body.ActualHeight - 3);
                var right = new Point(page.Body.ActualWidth - 3, page.Body.ActualHeight / 2);
                var top = new Point(page.Body.ActualWidth / 2, 3);
                bool canceled = Drag(page.ChartGrip, bottom, cancel: true) && s.ExploreChartPosition == ChartPosition.Right;
                bool outside = !Drag(page.ChartGrip, new Point(-10, -10)) && s.ExploreChartPosition == ChartPosition.Right;
                check(canceled && outside, "Canceling a chart drag or dropping outside leaves its position intact.");
                var gripStart = new Point(page.ChartGrip.ActualWidth / 2, page.ChartGrip.ActualHeight / 2);
                var origin = page.ChartGrip.TranslatePoint(gripStart, page.Body);
                page.ChartGrip.RaiseEvent(new DragStartedEventArgs(gripStart.X, gripStart.Y));
                await Draw();
                var leftGuide = Descendants<TextBlock>(page.DockGuides).Single(t => t.Text == "←  Left");
                var leftDelta = leftGuide.TranslatePoint(new Point(leftGuide.ActualWidth / 2, leftGuide.ActualHeight / 2), page.Body) - origin;
                page.ChartGrip.RaiseEvent(new DragDeltaEventArgs(leftDelta.X, leftDelta.Y));
                await Draw();
                var previews = Descendants<Border>(page.DockPreview).Where(b => b.Background is VisualBrush).ToArray();
                bool swap = ArrangeHint.Text.Contains("swap");
                page.ChartGrip.RaiseEvent(new DragDeltaEventArgs(top.X - origin.X, top.Y - origin.Y));
                await Draw();
                check(swap && previews.Length == 2 && previews.All(b => b.IsVisible && page.DockPreview.IsAncestorOf(b)) &&
                    ArrangeHint.Text.Contains("top"), "Dragging from the Left guide to the top reuses both live panels before release.");
                page.ChartGrip.RaiseEvent(new DragCompletedEventArgs(0, 0, true));
                check(page.DockPreview.Children.Count == 0 && s.ExploreChartPosition == ChartPosition.Right,
                    "Canceling a retargeted drag releases both previews and preserves the layout.");
                bool dropped = Drag(page.ChartGrip, bottom);
                await Draw();
                Rect bottomCard = Box(page.ChartCard);
                page.ShowChart(ChartKind.Sunburst);
                page.ShowChart(ChartKind.FolderMap);
                await Draw();
                check(dropped && Box(page.ChartCard) == bottomCard && bottomCard.Top >= Box(page.ListCard).Bottom &&
                    Math.Abs(bottomCard.Width - page.Body.ActualWidth) <= 1, "Dropping the chart at the bottom spans the full width and survives chart switches.");
                // The space between the two cards and the sidebar belongs to the left edge too.
                double w = page.Body.ActualWidth, h = page.Body.ActualHeight;
                var margin = page.Body.Margin;
                var leftGutter = new Point(1 - margin.Left, bottomCard.Top);
                var rightGutter = new Point(w + margin.Right - 1, h / 2);
                var bottomGutter = new Point(w / 2, h + margin.Bottom - 1);
                var topGutter = new Point(w / 2, 1 - page.Toolbar.Margin.Bottom);
                bool nearLeft = Drag(page.ChartGrip, leftGutter);
                await Draw();
                check(nearLeft && s.ExploreChartPosition == ChartPosition.Left && Box(page.ChartCard).Right <= Box(page.ListCard).Left,
                    "Dragging a lower chart to the left margin previews and docks it beside the tree.");
                bool corner = Drag(page.ChartGrip, new Point(22, 20));
                await Draw();
                check(corner && s.ExploreChartPosition == ChartPosition.Top,
                    "Overlapping drop zones use the nearest edge in screen units.");
                bool nearRight = Drag(page.ChartGrip, rightGutter);
                await Draw();
                check(nearRight && s.ExploreChartPosition == ChartPosition.Right && Box(page.ChartCard).Left >= Box(page.ListCard).Right,
                    "The right margin docks the chart on the right.");
                bool nearTop = Drag(page.ChartGrip, topGutter);
                await Draw();
                check(nearTop && s.ExploreChartPosition == ChartPosition.Top && Box(page.ChartCard).Bottom <= Box(page.ListCard).Top,
                    "The gap under the toolbar docks the chart above the tree.");
                bool nearBottom = Drag(page.ChartGrip, bottomGutter);
                await Draw();
                check(nearBottom && s.ExploreChartPosition == ChartPosition.Bottom && Box(page.ChartCard) == bottomCard,
                    "The bottom margin restores the lower chart with its original height.");
                check(!Drag(page.ChartGrip, new Point(-100, h / 2)) && s.ExploreChartPosition == ChartPosition.Bottom,
                    "A drop well past the margin does not move a pane.");
                bool treeMoved = Drag(page.TreeGrip, right);
                await Draw();
                check(treeMoved && s.ExploreChartPosition == ChartPosition.Left && Box(page.ChartCard).Right <= Box(page.ListCard).Left,
                    "Dropping the tree at the right moves the chart to the left.");
                var initialRatio = s.ExploreTreeWidth;
                page.Splitter.RaiseEvent(new DragStartedEventArgs(0, 0));
                page.Splitter.RaiseEvent(new DragDeltaEventArgs(-48, 0));
                await Draw();
                page.Splitter.RaiseEvent(new DragCompletedEventArgs(-48, 0, false));
                double treeShare = page.ListCard.ActualWidth / (page.Body.ActualWidth - page.Splitter.ActualWidth);
                check(s.ExploreTreeWidth > initialRatio && Math.Abs(s.ExploreTreeWidth / 100.0 - treeShare) < .01,
                    "Moving the divider with a left-hand chart saves the tree's share on the right.");
                bool upTop = Drag(page.ChartGrip, top);
                FinishArrangement.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Draw();
                check(!ArrangeBar.IsVisible && ArrangePage.IsVisible && !page.ChartGrip.IsVisible, "Done restores the normal toolbar and chart input.");
                check(upTop && s.ExploreChartPosition == ChartPosition.Top && Box(page.ChartCard).Bottom <= Box(page.ListCard).Top &&
                    Math.Abs(Box(page.ListCard).Width - page.Body.ActualWidth) <= 1, "Dropping the chart at the top puts it above the tree, both the page's width.");
                check(stable, "All four chart edges stay directly selectable, with one chart position checked after every choice.");

                var resources = Application.Current.Resources;
                const string divider = "Divider.explore";
                object dividerSize = resources[divider];
                resources.Remove(divider);
                try
                {
                    Pick("Right of tree");
                    await Draw();
                    bool sideBySide = double.IsNaN(page.Splitter.Width) && Box(page.ListCard).Right <= Box(page.ChartCard).Left;
                    Pick("Above tree");
                    await Draw();
                    check(sideBySide && double.IsNaN(page.HeightSplitter.Height) && Box(page.ChartCard).Bottom <= Box(page.ListCard).Top,
                        "Explore lays out both pane orientations when the divider has no explicit size.");
                }
                finally { resources[divider] = dividerSize; }
            }
            finally
            {
                Width = width;
                Height = height;
                s.ExploreChartPosition = oldPosition;
                s.ExploreTreeWidth = treeWidth;
                s.TreemapHeightPercent = chartHeight;
                page.ApplyPaneLayout();
                page.ShowChart(ChartKind.Sunburst);
                await Draw();
            }
        }

        async Task CheckExploreControls(string output)
        {
            var report = new List<string>();
            void Check(bool ok, string name)
            {
                report.Add((ok ? "PASS " : "FAIL ") + name);
                File.WriteAllLines(output, report);
            }
            int root = -1, folder = -1, nested = -1, file = -1, empty = -1, denied = -1, zero = -1;
            FileTree Snapshot()
            {
                var source = new TreeBuilder(32, 2048, false);
                root = source.AddNode(-1, @"T:\", NodeFlags.Directory);
                folder = source.AddNode(root, "Projects", NodeFlags.Directory);
                nested = source.AddNode(folder, "Notes", NodeFlags.Directory);
                file = source.AddNode(nested, "notes.txt", NodeFlags.None);
                source.Alloc[file] = 2048;
                source.Size[file] = 512;
                source.Modified[file] = DateTime.UtcNow.AddMonths(-3).ToFileTimeUtc();
                empty = source.AddNode(folder, "Empty", NodeFlags.Directory);
                denied = source.AddNode(folder, "Private", NodeFlags.Directory | NodeFlags.Denied);
                zero = source.AddNode(folder, "zero.txt", NodeFlags.None);
                int other = source.AddNode(root, "other.txt", NodeFlags.None);
                source.Alloc[other] = 6144;
                source.Size[other] = 512;
                source.Modified[other] = DateTime.UtcNow.ToFileTimeUtc();
                return FileTree.Build(source, root, @"T:\");
            }
            var t = Snapshot();
            var state = AppState.I;
            state.SetTree(t);
            ShowView("explore");
            var page = GetView<ExploreView>("explore");
            // Leave before the first file rows are drawn and change the selection while Explore is away.
            await Dispatcher.InvokeAsync(() => ShowView("about"), DispatcherPriority.Input);
            state.Navigate(folder);
            state.Select(nested);
            ShowView("explore");
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            Check(page.TreeList.IsVisible && page.TreeList.SelectedItem is TreeRow selected && selected.Node == nested &&
                page.TreeList.ItemContainerGenerator.ContainerFromItem(selected) != null && ((FrameworkElement)page.ChartForTest).IsVisible,
                "Returning during the first layout draws the chart and scrolls to the current selection.");
            page.ShowChart(ChartKind.Sunburst);
            UpdateLayout();
            Rect ChartBox() => page.ChartCard.TransformToAncestor(page.Body).TransformBounds(new Rect(page.ChartCard.RenderSize));
            var originalChartBox = ChartBox();
            page.ChartMenu().Items.OfType<MenuItem>().Single(i => Equals(i.Tag, ChartKind.Treemap))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UpdateLayout();
            Check(page.Treemap.IsVisible && ChartBox() == originalChartBox,
                "Switching from Sunburst to Treemap before touching Layout keeps the same chart bounds.");
            Check(Settings.Current.ExploreChartPosition == ChartPosition.Bottom && page.HeightSplitter.IsVisible &&
                page.ListCard.ActualWidth == page.ChartCard.ActualWidth && Math.Abs(page.ListCard.ActualHeight - page.ChartCard.ActualHeight) <= 1,
                "Explore starts with equal full-width panes and the chart below the tree.");
            // Exercise the tall plot and the narrow tree footer in the side-by-side layout.
            page.LayoutMenu().Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Right of tree"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await CheckSunburstDetails(page, Check);
            state.SetTree(t);
            TreeRow Row(int n) => page.TreeList.Items.Cast<TreeRow>().FirstOrDefault(r => r.Node == n);
            void Activate(int n)
            {
                var row = Row(n);
                page.TreeList.ScrollIntoView(row);
                page.TreeList.UpdateLayout();
                var item = page.TreeList.ItemContainerGenerator.ContainerFromItem(row);
                page.TreeList.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Control.MouseDoubleClickEvent, Source = item });
            }
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Pick(Button menu, params string[] labels)
            {
                Click(menu);
                var items = menu.ContextMenu.Items;
                MenuItem choice = null;
                foreach (string text in labels)
                {
                    choice = items.OfType<MenuItem>().Single(item => Equals(item.Header, text));
                    items = choice.Items;
                }
                menu.ContextMenu.IsOpen = false;
                choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            async Task CheckDriveDetails()
            {
                var b = new TreeBuilder(16, 512, false);
                int drive = b.AddNode(-1, @"T:\", NodeFlags.Directory);
                int media = b.AddNode(drive, "Media", NodeFlags.Directory);
                int assets = b.AddNode(drive, "Assets", NodeFlags.Directory);
                int primary = b.AddNode(media, "Footage.mov", NodeFlags.HardLink);
                int alias = b.AddNode(assets, "Source.mov", NodeFlags.LinkDuplicate);
                int video = b.AddNode(media, "Editing.mp4", NodeFlags.None);
                int photos = b.AddNode(assets, "Photos.zip", NodeFlags.None);
                const long gb = 1L << 30;
                b.Size[primary] = b.Alloc[primary] = 10 * gb;
                b.Size[video] = b.Alloc[video] = 32 * gb;
                b.Size[photos] = b.Alloc[photos] = 8 * gb;
                var scan = FileTree.Build(b, drive, @"T:\");
                scan.VolumeRoot = scan.RootPath;
                scan.VolumeTotalBytes = 100 * gb;
                scan.VolumeFreeBytes = 40 * gb;
                state.SetTree(scan);
                IEnumerable<TreeRow> Rows() => page.TreeList.Items.Cast<TreeRow>();
                TreeRow Detail(string name) => Rows().SingleOrDefault(r => r.IsDetail && r.Name == name);
                Check(!Rows().Any(r => r.IsDetail) && Row(drive).SizeText == Format.Bytes(50 * gb),
                    "By default the tree lists only scanned entries and counts each hard-linked file once.");
                Pick(page.TreeOptions, "Show free space");
                Check(Detail("Free space")?.Fraction == 0.4 && Row(drive).SizeText == Format.Bytes(100 * gb) &&
                    Row(media).Fraction == 0.42 && Detail("Unaccounted space") == null,
                    "Free space uses drive capacity even when the unaccounted row is hidden.");
                Pick(page.TreeOptions, "Show unaccounted space");
                Pick(page.TreeOptions, "Show hard links");
                Check(Rows().Skip(1).Select(r => r.Name).SequenceEqual(new[] { "Media", "Free space", "Unaccounted space", "Assets", "Hard links" }) &&
                    Detail("Unaccounted space")?.Fraction == 0.1 && scan.Alloc[drive] == 50 * gb,
                    "Drive entries are ordered with siblings by size and leave the scan unchanged.");
                Activate(Detail("Hard links").Node);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                Check(Row(~primary)?.Tip.Contains(scan.GetPath(primary)) == true && Row(~alias)?.SizeText == "Shared",
                    "The hard links group distinguishes the counted name from other names.");
                page.TreeList.SelectedItem = Detail("Free space");
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(page.TreeList), 0, Key.Delete)
                    { RoutedEvent = Keyboard.KeyDownEvent };
                page.TreeList.RaiseEvent(key);
                Check(key.Handled && state.Selected < 0 && page.TreeList.SelectedItem == Detail("Free space"),
                    "A selected drive summary cannot delete a file.");
                await Capture(output + ".space.png");
                Activate(~alias);
                Check(state.Selected == alias && Row(alias)?.Icon == ItemSymbol.SharedName && page.TreeList.SelectedItem == Row(alias),
                    "Opening a hard link shortcut reveals its original row.");
                void Sort(GridViewColumn column)
                {
                    var header = Find<GridViewColumnHeader>(page.TreeList, h => h.Column == column);
                    header.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
                }
                Sort(page.NameColumn);
                Check(Rows().Skip(1).First().Name == "Assets" && Row(~alias) != null,
                    "Name sorting includes the summary rows and preserves the expanded hard links group.");
                Sort(page.SizeColumn);
                Sort(page.SizeColumn);
                Check(Rows().Skip(1).First().Name == "Hard links" && Row(~alias) != null,
                    "Ascending size sorts drive summaries and linked names without reading virtual node IDs as files.");
                Sort(page.SizeColumn);
                page.MetricSize.IsChecked = true;
                Check(Detail("Free space") == null && Detail("Unaccounted space") == null && Row(~primary) != null,
                    "Logical sizes keep link shortcuts but exclude drive capacity.");
                page.MetricDisk.IsChecked = true;
                page.MetricFiles.IsChecked = true;
                Check(Detail("Free space") == null && Detail("Unaccounted space") == null,
                    "File counts do not include summary rows.");
                page.MetricDisk.IsChecked = true;
                await page.ChangeDepth(int.MaxValue);
                Check(Rows().Count(r => r.IsDetail) == 5 && Row(primary)?.Icon == ItemSymbol.HardLink &&
                    Row(alias)?.Icon == ItemSymbol.SharedName && Row(drive).SizeText == Format.Bytes(100 * gb),
                    "Expand all keeps both names and their markers without adding the bytes twice.");
                var hidden = new bool[scan.Count];
                hidden[video] = true;
                var rows = new TreeRowList();
                rows.Reset(scan.WithHidden(hidden));
                Check(!rows.Rows.Any(r => r.IsDetail), "Filtered files never appear as unexplained drive usage.");
                var set = new TreeBuilder(8, 128, false);
                int top = set.AddNode(-1, "Drives", NodeFlags.Directory);
                int first = set.AddNode(top, @"T:\", NodeFlags.Directory);
                int second = set.AddNode(top, @"U:\", NodeFlags.Directory);
                int shared = set.AddNode(first, "Media", NodeFlags.Directory);
                int link = set.AddNode(shared, "Media.mov", NodeFlags.HardLink);
                set.AddNode(first, "Video.mov", NodeFlags.LinkDuplicate);
                set.Size[link] = set.Alloc[link] = gb;
                var drives = FileTree.Build(set, top, "Drives");
                drives.Parts = new[] { @"T:\", @"U:\" };
                drives.DriveSpace = new Dictionary<int, (long, long)> { [first] = (2 * gb, gb), [second] = (8 * gb, 8 * gb) };
                rows.Reset(drives);
                rows.Expand(rows.Find(first));
                rows.Expand(rows.Find(second));
                Check(rows.Rows[1].Node == second && rows.Find(second).Fraction == 0.8 &&
                    rows.Rows.Count(r => r.Name == "Free space") == 2 && rows.Rows.Single(r => r.CanOpen && r.IsDetail).Node == ~first,
                    "A set orders whole drives by capacity, includes empty drives and lists hard links only on their drive.");
                rows.Reroot(first);
                Check(rows.Rows.Single(r => r.Name == "Free space").TotalFraction == 0.5,
                    "Moving into a drive makes its capacity the denominator for the whole location.");
                rows.Reroot(shared);
                Check(!rows.Rows.Any(r => r.IsDetail), "A subfolder cannot acquire the entire drive's free space.");
                page.SetTreeDetails(false, false, false);
                Check(!Rows().Any(r => r.IsDetail) && Row(drive).SizeText == Format.Bytes(50 * gb),
                    "Disabling drive details restores the original totals in an expanded tree.");
                state.SetTree(t);
            }
            await CheckDriveDetails();
            double oldWidth = Width;
            foreach (int width in new[] { 1040, 1800 })
            {
                Width = width;
                page.ShowChart(width == 1040 ? ChartKind.Cloud : ChartKind.Sunburst);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                var treeTools = page.TreeTools.TransformToAncestor(page).TransformBounds(new Rect(page.TreeTools.RenderSize));
                var chartTools = page.ChartTools.TransformToAncestor(page.ChartCard).TransformBounds(new Rect(page.ChartTools.RenderSize));
                var plot = (FrameworkElement)page.ChartForTest;
                var margin = plot.TranslatePoint(new Point(), page.ChartCard);
                Check(chartTools.Left >= 0 && chartTools.Right <= page.ChartCard.ActualWidth + 1 && chartTools.Bottom <= margin.Y + 1 &&
                    treeTools.Right <= page.ActualWidth && LocationNav.Content == NavTools &&
                    page.ChartMenuName.IsVisible == (width == 1040) && page.ChartMenu().Items.OfType<MenuItem>().Count(i => i.Tag is ChartKind) == Charts.All.Length,
                    $"At {width} wide the chart controls fit directly above the plot and navigation sits beside the address.");
                if (width == 1040)
                {
                    Check(page.TreeDisplay.More.IsVisible && !page.UnitsButton.IsVisible && !page.ColumnsButton.IsVisible &&
                        page.ShowEmptyFolders.IsVisible && page.TreeDisplay.ActualHeight <= 33,
                        "The narrow tree footer groups its two menus and keeps the empty-folder switch.");
                    Pick(page.TreeDisplay.More, "Units", "KB");
                    Check(page.UnitsSummary.Text == "KB", "The compact View menu changes the actual tree units.");
                }
                else
                {
                    Check(page.UnitsButton.IsVisible && page.ColumnsButton.IsVisible && !page.TreeDisplay.More.IsVisible &&
                        page.UnitsSummary.Text == "KB", "Widening restores the individual controls and keeps their selection.");
                    Pick(page.UnitsButton, "Automatic");
                }
            }
            foreach (var chart in Charts.All)
            {
                page.ShowChart(chart.Kind);
                page.UpdateLayout();
                var menu = page.ChartMenu().Items.OfType<MenuItem>().ToList();
                var shortcut = page.ChartShortcuts.Children.OfType<RadioButton>().SingleOrDefault(b => Equals(b.Content, chart.Name));
                var button = shortcut?.IsVisible == true ? (ToggleButton)shortcut : page.ViewMore;
                Check(button.IsChecked == true && Equals(button.Background, FindResource("Accent")) &&
                    Equals(button.Foreground, FindResource("PrimaryInk")) && menu.Count(item => item.IsChecked) == 1 &&
                    menu.Single(item => Equals(item.Tag, chart.Kind)).IsChecked && (shortcut?.IsVisible == true ? Equals(button.Content, chart.Name) :
                        page.ChartMenuName.IsVisible && page.ChartMenuName.Text == chart.Name),
                    chart.Name + " has a named, highlighted selection and one checked menu entry.");
            }
            page.ShowChart(ChartKind.Cloud);
            void EditShortcuts(Action<ListBox, Action<string>> edit)
            {
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "Arrange chart shortcuts");
                    var list = Descendants<ListBox>(dialog).Single();
                    edit(list, name => Click(Descendants<Button>(dialog).Single(b => Equals(b.Content, name))));
                }), DispatcherPriority.ApplicationIdle);
                var arrange = page.ChartMenu().Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Arrange chart shortcuts…"));
                arrange.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, arrange));
            }
            var defaultOrder = Charts.ReadOrder(null);
            EditShortcuts((list, click) =>
            {
                Check(list.Items.Count == Charts.All.Length && list.SelectedIndex == Array.IndexOf(defaultOrder, ChartKind.Cloud),
                    "Arrange shortcuts opens with every chart and the current chart selected.");
                for (int i = list.SelectedIndex; i > 0; i--) click("Move up");
                click("Save");
            });
            var customOrder = new[] { ChartKind.Cloud }.Concat(defaultOrder.Where(k => k != ChartKind.Cloud)).ToArray();
            var shortcutButtons = page.ChartShortcuts.Children.OfType<RadioButton>().ToArray();
            Check(Settings.Current.ChartOrder.SequenceEqual(customOrder) && Settings.Current.Chart == ChartKind.Cloud &&
                shortcutButtons.Select(b => b.Content as string).SequenceEqual(customOrder.Take(4).Select(k => Charts.Of(k).Name)) &&
                shortcutButtons[0].IsChecked == true && shortcutButtons.All(b => b.AllowDrop),
                "Promoting Name cloud moves it onto the toolbar, keeps it selected and leaves all four slots draggable.");
            double oldMaximum = page.ChartCard.MaxWidth;
            page.ChartCard.MaxWidth = 430;
            page.UpdateLayout();
            var compactChoices = page.ChartMenu().Items.OfType<MenuItem>().Where(i => i.Tag is ChartKind).ToList();
            Check(!page.ChartShortcuts.IsVisible && page.ChartMenuName.Text == "Name cloud" && page.ChartMenuName.IsVisible &&
                compactChoices.Select(i => (ChartKind)i.Tag).SequenceEqual(customOrder) && compactChoices.First().IsChecked,
                "The compact picker keeps the custom order, highlighted chart and all other choices.");
            page.ChartCard.MaxWidth = oldMaximum;
            page.UpdateLayout();
            page.NextChart(-1);
            bool wrapped = Settings.Current.Chart == customOrder.Last();
            page.NextChart(1);
            Check(wrapped && Settings.Current.Chart == ChartKind.Cloud, "Chart cycling wraps in both directions in the chosen order.");
            EditShortcuts((list, click) =>
            {
                click("Reset order");
                Window.GetWindow(list).Close();
            });
            Check(Settings.Current.ChartOrder.SequenceEqual(customOrder), "Closing the shortcut editor discards a pending reset.");
            EditShortcuts((list, click) => { click("Reset order"); click("Save"); });
            Check(Settings.Current.ChartOrder.SequenceEqual(defaultOrder) && Settings.Current.Chart == ChartKind.Cloud &&
                page.ViewMore.IsChecked == true, "Reset restores the default shortcuts while keeping the active overflow chart.");
            page.ShowChart(ChartKind.Sunburst);
            var labels = page.NamesToggle;
            labels.IsChecked = true;
            page.ToggleNames();
            var thumb = (FrameworkElement)labels.Template.FindName("Thumb", labels);
            bool off = labels.IsChecked == false && thumb.HorizontalAlignment == HorizontalAlignment.Left;
            foreach (var kind in new[] { ChartKind.Bars, ChartKind.Cloud, ChartKind.Timeline, ChartKind.Sizes, ChartKind.Kinds })
            {
                page.ShowChart(kind);
                bool startsOn = labels.IsEnabled && labels.IsChecked == true && page.ChartForTest.ShowNames;
                page.ToggleNames();
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                var without = Pixels(page.ChartImage(1));
                bool keptOff = labels.IsEnabled && labels.IsChecked == false && !page.ChartForTest.ShowNames;
                page.ToggleNames();
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                Check(startsOn && keptOff && page.ChartForTest.ShowNames && !without.SequenceEqual(Pixels(page.ChartImage(1))),
                    kind + " starts with its own labels setting and visibly changes its annotations when toggled.");
            }
            page.ShowChart(ChartKind.Sunburst);
            bool remembered = labels.IsEnabled && labels.IsChecked == false;
            page.ToggleNames();
            Check(off && remembered && labels.IsChecked == true && thumb.HorizontalAlignment == HorizontalAlignment.Right,
                "The Labels switch moves its thumb from left to right and restores the Sunburst preference on return.");
            Settings.Current.Simple = true;
            page.ApplySimple();
            Click(page.TreeOptions);
            bool FullExport(ItemCollection choices) => choices.OfType<MenuItem>().Where(item => item.IsEnabled)
                .Select(i => i.Header).SequenceEqual(new[] { "Save PNG…", "Save high-resolution PNG (2×)…", "Copy chart image", "Export current view to CSV…", "Export full scan to CSV…" });
            var simpleExport = page.TreeOptions.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Export"));
            Check(!page.ExportBtn.IsVisible && FullExport(simpleExport.Items),
                "Simple view keeps chart images and both CSV scopes in Tree options.");
            Click(page.TreeOptions);
            Settings.Current.Simple = false;
            page.ApplySimple();
            Click(page.ExportBtn);
            Check(page.ExportBtn.IsVisible && page.ExportBtn.ContextMenu.IsOpen && FullExport(page.ExportBtn.ContextMenu.Items),
                "The chart footer offers two PNG resolutions, clipboard and current view and full scan CSV exports.");
            Click(page.ExportBtn);
            string png = Path.ChangeExtension(output, ".chart.png");
            var one = page.ChartImage(1);
            var two = page.ChartImage(2);
            ExploreView.WriteExport(png, temp => ExploreView.WritePng(two, temp));
            using (var stream = File.OpenRead(png))
            {
                var decoded = new System.Windows.Media.Imaging.PngBitmapDecoder(stream, System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                Check(Math.Abs(two.PixelWidth - 2 * one.PixelWidth) <= 1 && decoded.PixelWidth == two.PixelWidth &&
                    decoded.PixelHeight == two.PixelHeight && !page.ExportBtn.ContextMenu.IsOpen, "High-resolution chart PNG round-trips at twice the dimensions.");
            }
            Click(page.TreeOptions);
            bool menuOpened = page.TreeOptions.ContextMenu.IsOpen;
            var firstOption = page.TreeOptions.ContextMenu.Items.OfType<MenuItem>().First();
            bool hadEmpty = Settings.Current.HideEmptyFolders;
            var rightUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent };
            firstOption.RaiseEvent(rightUp);
            Check(!ContextMenuService.GetIsEnabled(page.TreeOptions) && ContextMenuService.GetIsEnabled(page.TreeList) && rightUp.Handled &&
                Settings.Current.HideEmptyFolders == hadEmpty && page.TreeOptions.ContextMenu.IsOpen,
                "A dropdown blocks right-click activation and right-click choices while the file list keeps its context menu.");
            Click(page.TreeOptions);
            Check(menuOpened && !page.TreeOptions.ContextMenu.IsOpen, "A second Tree options press closes its menu.");
            Click(page.TreeOptions);
            var units = page.TreeOptions.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Units"));
            units.IsSubmenuOpen = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var automatic = units.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Automatic"));
            Check(automatic.IsVisible && automatic.IsChecked &&
                automatic.Template.FindName("Checkmark", automatic) is FrameworkElement mark && mark.IsVisible,
                "The units submenu opens on screen and marks its current choice.");
            page.TreeOptions.ContextMenu.IsOpen = false;
            Width = oldWidth;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            // Exercise the live-tree branch without opening the drive or a file on the host.
            t.LiveSession = new LiveScan(t.Target);
            page.TreeList.SelectedItem = Row(folder);
            Check(!Row(folder).IsExpanded && state.Folder == folder, "A single click selects a closed folder and keeps it closed during a scan.");
            Activate(folder);
            Check(Row(folder).IsExpanded && Row(nested) != null, "A double-click opens the folder.");
            Activate(folder);
            Check(!Row(folder).IsExpanded && Row(nested) == null, "The next double-click closes the same folder.");
            Pick(page.DepthButton, "All levels");
            Activate(nested);
            var snapshot = Snapshot();
            snapshot.LiveSession = t.LiveSession;
            state.SetTree(snapshot);
            Check(Row(folder).IsExpanded && !Row(nested).IsExpanded && Row(file) == null,
                "A live snapshot preserves both the chosen depth and a folder folded by hand.");
            t = Snapshot();
            state.SetTree(t);
            Check(Row(folder).IsExpanded && !Row(nested).IsExpanded, "The final scan retains the live tree depth.");
            Pick(page.DepthButton, "2 levels");
            Check(Row(nested) != null && !Row(nested).IsExpanded && Row(file) == null, "Depth is measured from the visible root.");
            Pick(page.DepthButton, "All levels");
            string opened = null;
            page.OpenFileForTest = path => opened = path;
            Activate(file);
            Check(opened == t.GetPath(file), "Double-click dispatches the exact file path to the Windows open action.");
            await CheckRowRightClick(page, Row, folder, nested, Check);
            Pick(page.TreeOptions, "Hide empty folders");
            Check(page.ShowEmptyFolders.IsChecked == false && Row(empty) == null && Row(denied) != null && Row(zero) != null,
                "Hide empty folders turns the footer switch off and retains unreadable folders and zero-byte files.");
            string filteredCsv = Path.ChangeExtension(output, ".filtered.csv");
            int filtered = Export.WriteReport(t, folder, filteredCsv, CsvScope.DirectChildren, includeEmpty: false);
            var records = File.ReadAllLines(filteredCsv);
            Check(filtered == 3 && records.Any(s => s.StartsWith(t.GetPath(denied) + ",")) &&
                records.Any(s => s.StartsWith(t.GetPath(zero) + ",")) && !records.Any(s => s.StartsWith(t.GetPath(empty) + ",")),
                "Filtered CSV retains unreadable folders and zero-byte files and omits confirmed empty folders.");
            page.MetricSize.IsChecked = true;
            Check(Row(folder).SizeText == Format.Bytes(512), "Logical size uses file lengths.");
            page.MetricDisk.IsChecked = true;
            Check(Row(folder).SizeText == Format.Bytes(2048), "Allocated space uses disk allocation.");
            var measure = Find<Picker>(page.TreeTools, p => p.Choices.Contains(page.MetricFiles));
            measure.PickForTest("File count");
            var face = Find<Button>(measure, b => AutomationProperties.GetName(b) == "File count");
            Check(face != null && Equals(face.Background, page.TreeOptions.Background) && face.ActualHeight == page.TreeOptions.ActualHeight &&
                Find<System.Windows.Shapes.Path>(face, p => Equals(p.Data, page.FindResource("IcChevronDown"))) != null,
                "File count opens from its picker and uses the same button fill, height and chevron as the toolbar.");
            Check(Row(folder).SizeText == "2" && Row(file).SizeText == "1" && Row(root).SizeText == "3", "File counts include files throughout the subtree.");
            page.MetricPercent.IsChecked = true;
            Check(Row(root).SizeText == "100%" && Row(folder).SizeText == "25%" && Row(nested).SizeText == "100%", "Percentage is relative to each row's parent.");
            page.MetricDisk.IsChecked = true;
            Pick(page.TreeOptions, "Units", "KB");
            Pick(page.UnitsButton, "Decimal places", "3");
            Check(Row(folder).SizeText == (2d).ToString("N3") + " KB" && page.UnitsSummary.IsVisible &&
                page.UnitsSummary.Text == "KB (3 decimals)" && page.ShowEmptyFolders.IsVisible && page.ShowEmptyFolders.IsChecked == false,
                "The tree menu and footer picker share the applied unit, precision and empty-folder state.");
            Pick(page.UnitsButton, "Bytes");
            Check(page.UnitsSummary.Text == "Bytes" && Row(folder).SizeText == Format.Bytes(2048),
                "Selecting bytes in the footer updates tree sizes and leaves decimal places out of the caption.");
            Pick(page.UnitsButton, "Automatic");
            Pick(page.TreeOptions, "Decimal places", "Automatic");
            page.ShowEmptyFolders.IsChecked = true;
            Click(page.TreeOptions);
            Check(page.UnitsSummary.Text == "Auto" && Row(empty) != null && !Settings.Current.HideEmptyFolders &&
                !page.TreeOptions.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Hide empty folders")).IsChecked,
                "The footer switch restores empty folders and updates Tree options.");
            Click(page.TreeOptions);
            Pick(page.DepthButton, "Collapse all");
            Check(page.TreeList.Items.Count == 1, "Collapse all returns to a single root row.");

            state.Navigate(folder);
            var rules = Settings.Current.ExploreFilter;
            string oldFiles = rules.HideFiles;
            try
            {
                rules.HideFiles = "zero.txt";
                ExploreScope.I.FiltersChanged();
                page.SetHideEmptyFolders(true);
                var current = await ExportPaths(page.ExportBtn);
                Check(current.Length == 4 && new HashSet<string>(current).SetEquals(new[] { folder, nested, file, denied }.Select(t.GetPath)),
                    "Explore current view CSV keeps nested entries and applies the folder scope, filters and empty-folder setting.");
                var full = await ExportPaths(page.ExportBtn, "Export full scan to CSV…");
                Check(full.Length == t.Count && new HashSet<string>(full).SetEquals(Enumerable.Range(0, t.Count).Select(t.GetPath)),
                    "Full scan CSV still includes other locations, filtered files and hidden empty folders.");
            }
            finally
            {
                page.SetHideEmptyFolders(false);
                rules.HideFiles = oldFiles;
                ExploreScope.I.FiltersChanged();
            }
            ShowView("types");
            string ScopeName() => AutomationProperties.GetName((DependencyObject)PageLocation.Content);
            Check(ScopeName().EndsWith(t.GetPath(folder)) && state.Folder == folder && state.ExploreRoot == root,
                "Sidebar File types follows the browsed folder inside the larger scan.");
            ShowFileTypesIn(nested);
            Check(ScopeName().EndsWith(t.GetPath(nested)) && state.Folder == folder, "Explicit File types targets its folder without moving Explore.");
            UpdateLayout();
            Check(UpBtn.IsVisible && UpBtn.IsEnabled && BackBtn.IsEnabled, "File types can navigate its own folder from the shared toolbar.");
            Click(UpBtn);
            Check(ScopeName().EndsWith(t.GetPath(folder)) && state.Folder == folder, "Up changes the File types scope to its parent.");
            Click(BackBtn);
            Check(ScopeName().EndsWith(t.GetPath(nested)) && state.Folder == folder, "Back restores the File types folder without moving Explore.");
            ShowView("settings");
            UpdateLayout();
            Check(PaneHeader.Visibility == Visibility.Collapsed && !ScopeBand.IsVisible && !BackBtn.IsVisible &&
                !UpBtn.IsVisible && !RefreshBtn.IsVisible && ReferenceEquals(state.Tree, t) && state.Folder == folder,
                "Settings leaves out the entire location and navigation row and keeps the current scan and folder.");
            Check(BackBtn.IsEnabled, "The Back shortcut is available in Settings.");
            NavigateBack();
            Check(_current == "types" && ScopeName().EndsWith(t.GetPath(nested)), "Going back from Settings restores the previous pane and its folder.");
            await OpenLocations("explore", t.GetPath(folder));
            foreach (string targetPage in new[] { "search", "files", "types" })
            {
                ShowView(targetPage);
                Check(ScopeName().EndsWith(t.GetPath(folder)), targetPage + " follows the explicitly chosen scan location.");
                Check(Find<Button>(ViewHost, button => Equals(button.Content, "Whole scan") || Equals(button.Content, "Show entire scan")) == null,
                    targetPage + " uses shared location navigation without a separate whole-scan button.");
            }
            ShowView("apps");
            UpdateLayout();
            var apps = GetView<AppsView>("apps");
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var appHeaders = Descendants<GridViewColumnHeader>(apps.List).Where(h => h.Focusable)
                .OrderBy(h => h.TabIndex).Select(h => h.Column);
            Check(appHeaders.SequenceEqual(((GridView)apps.List.View).Columns.Where(c => c != apps.ActionsColumn)),
                "Only sortable Apps headers take keyboard focus, in column order.");
            var installed = Find<GridViewColumnHeader>(apps.List, h => h.Column == apps.InstalledColumn);
            IEnumerable<DateTime?> InstallDates() => apps.List.Items.Cast<AppRow>().Select(r => r.App.InstallDate);
            void SortInstalled(Key key) => installed.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(installed), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            SortInstalled(Key.Space);
            Check(apps.InstalledColumn.Header.ToString().EndsWith("▼") && InstallDates().SequenceEqual(InstallDates().OrderByDescending(d => d)),
                "Space sorts Apps by newest installation first, with missing dates last.");
            SortInstalled(Key.Enter);
            Check(apps.InstalledColumn.Header.ToString().EndsWith("▲") && InstallDates().SequenceEqual(InstallDates().OrderBy(d => d ?? DateTime.MaxValue)),
                "Enter reverses the sort and keeps missing dates last.");
            ClickHeader(apps.List, apps.SizeColumn);
            Button ShowAllApps() => Find<Button>(apps.Locations, b => Equals(b.Content, "Show all") && b.IsVisible);
            Check(PageLocation.Content == null && apps.Locations.IsVisible && apps.Locations.Target == null,
                "Apps initially includes the full Windows installation even while browsing a folder.");
            Check(ShowAllApps() == null, "The full Apps inventory has no Show all shortcut.");
            string installSource = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "SpaceTide-install-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                File.WriteAllText(Path.Combine(installSource, "sample.txt"), "sample");
                apps.Locations.SetTarget(installSource);
                Click(apps.MeasureLocations);
                for (int i = 0; i < 500 && !apps.Locations.IsEnabled; i++) await Task.Delay(20);
                Check(apps.Locations.IsEnabled && apps.MeasuredSourceForTest?.FindByPath(installSource) >= 0 &&
                    state.Tree == t && state.Folder == folder, "Measuring a separate install location preserves the Explore tree and folder.");
            }
            finally { File.Delete(Path.Combine(installSource, "sample.txt")); Directory.Delete(installSource); }
            apps.Locations.SetTarget(t.GetPath(folder));
            Check(apps.List.Items.Count == 0, "The tool's installation filter excludes apps located elsewhere.");
            var chooserCheck = Dispatcher.InvokeAsync(async () =>
            {
                for (int i = 0; i < 200 && OwnedWindows.Count == 0; i++) await Task.Delay(20);
                var dialog = OwnedWindows.Cast<Window>().SingleOrDefault();
                if (dialog == null) { Check(false, "Change location opened the picker."); return; }
                try
                {
                    var size = dialog.RenderSize;
                    await Task.Delay(200);
                    string path = t.GetPath(folder);
                    var selectedFolder = Find<StackPanel>(dialog, row => Equals(row.ToolTip, path) && row.IsVisible);
                    Check(OwnedWindows.Count == 1 && dialog.IsVisible && dialog.Owner == this && dialog.RenderSize == size &&
                        selectedFolder != null && Find<TextBlock>(selectedFolder, tb => tb.Text == ScanSet.ShortName(path)) != null,
                        "Change location opens one stable owned picker with the current folder selected.");
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            Click(Find<LocationButton>(apps.Locations, b => b.IsVisible));
            await chooserCheck;
            Check(apps.Locations.Target == t.GetPath(folder), "Closing the picker preserves the inventory filter.");
            Click(ShowAllApps());
            ShowView("search");
            ShowView("apps");
            Check(apps.Locations.Target == null, "Show all remains an explicit inventory choice across page changes.");
            int inventoryCount = apps.List.Items.Count;
            var local = new List<VolumeInfo> { new VolumeInfo { Root = @"T:\" }, new VolumeInfo { Root = @"U:\" } };
            LocationButton.NoteLocalDrives(local);
            try
            {
                apps.Locations.SetTarget(t.GetPath(folder));
                apps.Locations.SetTarget(ScanSet.Canonical(local.Select(drive => drive.Root)));
                Check(apps.Locations.Target == null && ShowAllApps() == null && apps.List.Items.Count == inventoryCount,
                    "Selecting This PC restores the full Apps inventory and hides Show all.");
            }
            finally { LocationButton.NoteLocalDrives(ScanSet.LocalDrives()); }
            state.Navigate(nested);
            ShowView("search");
            var search = GetView<SearchView>("search");
            search.Query.Text = "*.txt";
            for (int i = 0; i < 100 && search.List.Items.Count == 0; i++) await Task.Delay(20);
            Check(ScopeName().EndsWith(t.GetPath(nested)) && search.List.Items.OfType<SearchView.Row>().Select(r => r.Node).SequenceEqual(new[] { file }),
                "Search inherits the nested folder and excludes matching files in its parent and sibling locations.");
            ShowView("apps");
            Check(apps.Locations.Target == null, "Browsing another folder preserves the full Windows inventory.");
            ShowView("dupes");
            UpdateLayout();
            var duplicates = GetView<DuplicatesView>("dupes");
            Check(duplicates.ScopeButton.Target == null && !duplicates.FindBtn.IsEnabled,
                "Duplicates waits for its own locations even when Explore has a folder selected.");
            duplicates.SetFolder(nested);
            UpdateLayout();
            var dupeTitle = Find<TextBlock>(ViewHost, text => text.Text == "Duplicate files");
            var dupeLocation = Find<TextBlock>(ViewHost, text => text.Text == t.GetPath(nested));
            ShowView("clean");
            UpdateLayout();
            var cleanTitle = Find<TextBlock>(ViewHost, text => text.Text == "Free up space");
            var cleanLocation = Find<TextBlock>(ViewHost, text => text.Text == t.GetPath(nested));
            bool SameType(TextBlock a, TextBlock b) => a != null && b != null && a.FontFamily.Equals(b.FontFamily) &&
                a.FontSize == b.FontSize && a.FontWeight == b.FontWeight && TextOptions.GetTextFormattingMode(a) == TextOptions.GetTextFormattingMode(b);
            Check(SameType(cleanTitle, dupeTitle) && SameType(cleanLocation, dupeLocation),
                "Cleanup and Duplicates render their headings and location labels with matching typography.");
            var recovery = GetView<RecoverView>("recover");
            ShowView("recover");
            UpdateLayout();
            Check(recovery.SelectedLocations == null && recovery.Locations.IsVisible && !recovery.FindBtn.IsEnabled &&
                recovery.EmptyNote.IsVisible && !recovery.RestoreBtn.IsVisible,
                "Recover starts with its own empty location picker and no implied drive or restore action.");
            recovery.PrepareForRender("demo");
            DrivesView.Fake = Cli.DemoDrives.Make(DateTime.Now);
            foreach (string pageKey in new[] { "home", "search", "files", "types", "apps", "dupes", "rename", "copy", "delete", "recover", "changes", "drives", "clean", "settings", "about", "explore" })
            {
                ShowView(pageKey);
                UpdateLayout();
                bool browse = pageKey is "home" or "explore" or "search" or "files" or "types" or "changes";
                var picker = Find<LocationButton>(browse ? (DependencyObject)PageLocation : ViewHost, p => p.IsVisible);
                if (browse)
                {
                    Check(LocationNav.Content == NavTools && BackBtn.IsVisible && UpBtn.IsVisible && RefreshBtn.IsVisible,
                        pageKey + " shows the shared navigation buttons.");
                    Check(ScopeBand.IsVisible && picker != null && ScopeBand.ActualHeight <= 46 &&
                        Find<LocationButton>(ViewHost, p => p.IsVisible) == null &&
                        (pageKey == "explore" ? ScopeName().EndsWith(state.BrowseTarget) &&
                        Find<TextBlock>(ScopeTrail, text => text.Text == t.GetName(nested)) != null : ScopeName().EndsWith(t.GetPath(nested))),
                        pageKey + " shows its current folder in the compact location header.");
                }
                else
                {
                    Check(!PaneHeader.IsVisible && !ScopeBand.IsVisible && PageLocation.Content == null &&
                        !BackBtn.IsVisible && !UpBtn.IsVisible && !RefreshBtn.IsVisible, pageKey + " omits all browse controls.");
                    if (pageKey is not ("settings" or "about"))
                        Check(StatusLeft.Text.StartsWith("Explore scan of " + t.RootPath),
                            pageKey + " identifies the separate Explore scan in the footer.");
                }
                if (pageKey == "recover")
                    Check(picker == recovery.Locations && AutomationProperties.GetName(picker).EndsWith(recovery.SelectedLocations),
                        "Recover displays the recovery source within the tool.");
                else if (pageKey == "drives")
                {
                    var drives = GetView<DrivesView>("drives");
                    Check(drives.Locations.IsVisible && drives.Locations.Target == null,
                        "Drive health shows all physical drives when first opened.");
                    for (int i = 0; i < 400 && !drives.IsReady; i++) await Task.Delay(25);
                    drives.Locations.SetTarget(@"D:\Photos|D:\Music");
                    UpdateLayout();
                    Check(drives.Locations.Target == @"D:\" && AutomationProperties.GetName(picker).EndsWith(@"D:\") &&
                        Find<TextBlock>(drives, text => text.Text == "Showing 1 of 3 physical drives") != null,
                        "Two folders on one volume show one drive in the tool filter and one matching card.");
                    Click(Find<Button>(drives.Locations, b => Equals(b.Content, "Show all") && b.IsVisible));
                    ShowView("changes");
                    ShowView("drives");
                    UpdateLayout();
                    Check(drives.Locations.Target == null && AutomationProperties.GetName(picker).EndsWith("All drives") &&
                        Find<TextBlock>(drives, text => text.Text.StartsWith("Read 3 drives")) != null,
                        "Show all restores all drives and holds when returning to Drive health.");
                }

            }
            var projects = new TreeBuilder(12, 1024, false);
            int drive = projects.AddNode(-1, @"T:\", NodeFlags.Directory);
            foreach (string name in new[] { "First", "Second" })
            {
                int project = projects.AddNode(drive, name, NodeFlags.Directory);
                projects.AddNode(project, "package.json", NodeFlags.None);
                int packages = projects.AddNode(project, "node_modules", NodeFlags.Directory);
                int bundle = projects.AddNode(packages, "bundle.js", NodeFlags.None);
                projects.Alloc[bundle] = projects.Size[bundle] = 2 << 20;
            }
            var indexed = FileTree.Build(projects, drive, @"T:\");
            state.SetTree(indexed);
            foreach (string name in new[] { "First", "Second" })
            {
                string path = @"T:\" + name;
                ShowView("clean");
                var clean = GetView<CleanupView>("clean");
                await clean.SetProjectSource(path);
                for (int i = 0; i < 200 && !clean.DevReady; i++) await Task.Delay(20);
                UpdateLayout();
                var visible = Find<TextBlock>(clean, tb => tb.Text == Path.Combine(path, "node_modules"));
                string other = name == "First" ? @"T:\Second\node_modules" : @"T:\First\node_modules";
                Check(state.Tree == indexed && state.Folder == indexed.Root && !PaneHeader.IsVisible && Find<LocationButton>(clean, p => AutomationProperties.GetName(p).EndsWith(path)) != null &&
                    visible != null && Find<TextBlock>(clean, tb => tb.Text == other) == null,
                    "Changing location in Cleanup reuses the scan and lists only the build folders in " + name + ".");
            }
            var longPath = new TreeBuilder(32, 2048, false);
            int start = longPath.AddNode(-1, @"T:\", NodeFlags.Directory), end = start;
            for (int i = 0; i < 20; i++) end = longPath.AddNode(end, "Long folder name " + i, NodeFlags.Directory);
            state.SetTree(FileTree.Build(longPath, start, @"T:\"));
            state.Navigate(end);
            ShowView("search");
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var pathScroll = Find<ScrollViewer>(PageLocation, sc => sc.ScrollableWidth > 0);
            Check(pathScroll != null && Math.Abs(pathScroll.HorizontalOffset - pathScroll.ScrollableWidth) < 1 &&
                ChangeLocation.TranslatePoint(new Point(ChangeLocation.ActualWidth, 0), ScopeBand).X <= ScopeBand.ActualWidth &&
                ScopeName().EndsWith(state.FolderTarget), "A long path keeps its last folder and Change location visible, with the full accessible name.");
            ShowView("explore");
            // Restoring the non-bulk list also needs to handle paths deeper than the native thread stack.
            const int depth = 4096;
            var deep = new TreeBuilder(depth + 2, depth * 3, false);
            int top = deep.AddNode(-1, @"T:\", NodeFlags.Directory), parent = top;
            for (int i = 0; i < depth; i++) parent = deep.AddNode(parent, "d", NodeFlags.Directory);
            int leaf = deep.AddNode(parent, "f", NodeFlags.None);
            var deepRows = new TreeRowList();
            deepRows.Reset(FileTree.Build(deep, top, @"T:\"));
            for (int i = 1; i <= depth; i++) deepRows.Expand(deepRows.Rows[i]);
            deepRows.Rebuild();
            Check(deepRows.Rows.Count == depth + 2 && deepRows.Rows[depth + 1].Node == leaf,
                "Rebuilding the expanded tree preserves a file 4,096 folders deep.");
            CheckContinuousFolder(Check);
            await CheckFolderScroll(page, Check, output);
            // A wide folder must support direct access beyond the first 250 entries without constructing labels for all of them.
            const int count = 300000;
            var b = new TreeBuilder(count + 2, count * 12, false);
            root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            folder = b.AddNode(root, "Wide", NodeFlags.Directory);
            for (int i = 0; i < count; i++) b.AddNode(folder, i + ".txt", NodeFlags.None);
            t = FileTree.Build(b, root, @"T:\");
            state.SetTree(t);
            var clock = Stopwatch.StartNew();
            var building = page.ChangeDepth(int.MaxValue);
            await Dispatcher.Yield(DispatcherPriority.Input);
            bool responsive = !building.IsCompleted;
            await building;
            page.TreeList.UpdateLayout();
            var last = (TreeRow)page.TreeList.Items[count + 1];
            page.TreeList.ScrollIntoView(last);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(responsive && page.CreatedRows < 1000 && page.TreeList.Items.Count == count + 2 && last.Depth == 2 &&
                page.TreeList.ItemContainerGenerator.ContainerFromItem(last) != null,
                $"All {count:N0} files are scrollable, including the final row, in {clock.ElapsedMilliseconds:N0} ms, {page.CreatedRows:N0} row objects created; input ran during expansion.");
            await page.ChangeDepth(0);
            building = page.ChangeDepth(int.MaxValue);
            Click(page.DepthButton);
            await building;
            Check(page.TreeList.Items.Count == 1, "Canceling expansion leaves the previous tree intact.");
            Width = 1040;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            Pick(page.TreeOptions, "Units", "Bytes");
            await CheckExploreColumnWidths(page, Check, output);
            Pick(page.TreeOptions, "Units", "Automatic");
            await CheckExploreColumnChoice(page, Check, output);
            Width = oldWidth;
            var paneTree = Snapshot();
            state.SetTree(paneTree);
            await CheckPaneLayouts(page, file, Check);
            await CheckTreemapControls(page, Check);
            await CheckFolderMap(page, Check);
            await CheckChartPaneSettings(page, Check, output);
            await CheckResultPaging(Check);
            report.Add(report.Any(line => line.StartsWith("FAIL")) ? "EXPLORE CONTROLS FAILED" : "EXPLORE CONTROLS PASSED");
            File.WriteAllLines(output, report);
        }

        static void CheckContinuousFolder(Action<bool, string> check)
        {
            const int count = 459;
            var b = new TreeBuilder(count + 4, 6000, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = b.AddNode(root, "Wide", NodeFlags.Directory);
            int sibling = b.AddNode(root, "Sibling", NodeFlags.Directory);
            int nested = b.AddNode(sibling, "Nested.txt", NodeFlags.None);
            for (int i = 0; i < count; i++) b.AddNode(folder, i.ToString("D4") + ".txt", NodeFlags.None);
            var tree = FileTree.Build(b, root, @"T:\");
            var list = new TreeRowList { Order = (t, children) => Array.Sort(children) };
            list.Reset(tree);
            list.Expand(list.Find(sibling));
            var branch = list.Find(folder);
            list.Expand(branch);
            int[] Visible() => list.Rows.Where(r => r.Node >= 0 && tree.Parent[r.Node] == folder).Select(r => r.Node).ToArray();
            int[] expected = Enumerable.Range(nested + 1, count).ToArray();
            check(Visible().SequenceEqual(expected) && list.Rows.Count == count + 4,
                "Expanding a 459-file folder shows every file in sort order beside the open sibling.");
            list.Collapse(branch);
            var last = list.Reveal(expected.Last());
            check(last?.Node == expected.Last() && Visible().SequenceEqual(expected) && list.Find(nested) != null,
                "Revealing the final file opens its ancestors and keeps the sibling expanded.");
            tree.Remove(expected[0]);
            list.RefreshAll();
            bool refreshed = Visible().SequenceEqual(expected.Skip(1));
            list.Rebuild();
            check(refreshed && Visible().SequenceEqual(expected.Skip(1)) && list.Find(nested) != null,
                "Rebuilding after deletion preserves both expansions and the remaining sorted files.");
        }

        static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource image)
        {
            int stride = image.PixelWidth * 4;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        static bool AddAtTopRight(ExploreView page)
        {
            var add = page.PanelAddForTest;
            if (!add.IsVisible || !add.IsEnabled || page.ChartTools.IsVisible || page.ChartSplit.IsAncestorOf(add)) return false;
            Rect Box(FrameworkElement item) => new Rect(item.TranslatePoint(new Point(), page.ChartSplit), item.RenderSize);
            var box = Box(add);
            if (Math.Abs(box.Right - page.ChartSplit.ActualWidth) > 1 || Math.Abs(box.Top) > 1) return false;
            for (int i = -1; i < page.PanelCountForTest; i++)
            {
                var close = i == -1 ? page.MainCloseForTest : page.PanelCloseForTest(i);
                if (box.IntersectsWith(Box(close)) || box.IntersectsWith(Box(page.PanelSettingsButtonForTest(i))) ||
                    box.IntersectsWith(Box(page.PanelTypeButtonForTest(i)))) return false;
            }
            return true;
        }

        async Task CheckChartGrid(ExploreView page, Action<bool, string> check)
        {
            var s = Settings.Current;
            var saved = (Width, Height, s.Simple, s.ExploreTreeWidth, s.TreemapHeightPercent, s.ExploreChartPosition);
            Task Draw() => Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle).Task;
            Rect Bounds(FrameworkElement e) => e.TransformToAncestor(page.ChartCard).TransformBounds(new Rect(e.RenderSize));
            bool Reachable(ButtonBase button)
            {
                if (!button.IsVisible || !button.IsEnabled || button.ActualWidth < 20 || button.ActualHeight < 20) return false;
                var box = Bounds(button);
                if (!new Rect(page.ChartCard.RenderSize).Contains(box)) return false;
                var hit = page.ChartCard.InputHitTest(new Point(box.Left + box.Width / 2, box.Top + box.Height / 2)) as DependencyObject;
                return hit != null && (hit == button || button.IsAncestorOf(hit));
            }
            try
            {
                foreach (var (position, width, simple, tree) in new[] {
                    (ChartPosition.Right, 1366, false, 55), (ChartPosition.Right, 1040, true, 55),
                    (ChartPosition.Left, 1040, false, 80), (ChartPosition.Top, 1040, true, 55),
                    (ChartPosition.Bottom, 1040, false, 55) })
                {
                    Width = width;
                    Height = width == 1040 ? 640 : 768;
                    s.Simple = simple;
                    s.ExploreTreeWidth = tree;
                    s.TreemapHeightPercent = 50;
                    s.ExploreChartPosition = position;
                    page.ApplySimple();
                    page.ApplyPaneLayout();
                    await Draw();
                    var firstAdd = simple ? page.PanelAddForTest : page.AddChartBtn;
                    bool fits = Reachable(firstAdd);
                    for (int count = 2; count <= 4; count++)
                    {
                        var add = count == 2 ? firstAdd : page.PanelAddForTest;
                        fits &= Reachable(add);
                        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Draw();
                        fits &= page.PanelCountForTest == count - 1 && page.PanelAddForTest.IsVisible == (count < 4);
                        if (count < 4) fits &= AddAtTopRight(page);
                        var plots = new List<Rect>();
                        for (int i = -1; i < page.PanelCountForTest; i++)
                        {
                            var picker = page.PanelTypeButtonForTest(i);
                            var options = page.PanelSettingsButtonForTest(i);
                            var close = i < 0 ? page.MainCloseForTest : page.PanelCloseForTest(i);
                            var name = page.PanelNameForTest(i);
                            var plot = Bounds((FrameworkElement)(i < 0 ? page.ChartForTest : page.PanelChartForTest(i)));
                            fits &= Reachable(picker) && Reachable(options) && Reachable(close) &&
                                Bounds(picker).Right <= Bounds(options).Left && Bounds(options).Right <= Bounds(close).Left &&
                                Bounds(close).Bottom <= plot.Top && plot.Width >= 110 && plot.Height >= 80 &&
                                !plots.Any(r => r.IntersectsWith(plot)) && Bounds(page.ChartSplit).Contains(plot);
                            if (name.IsVisible)
                                fits &= Equals(name.Foreground, FindResource("PrimaryInk")) &&
                                    name.Text == Charts.Of(i < 0 ? s.Chart : page.PanelKindForTest(i)).Name;
                            plots.Add(plot);
                        }
                        if (s.ChartStacked) fits &= page.ChartSplit.RowDefinitions.Count == 1;
                        if (count == 2 && width == 1366)
                        {
                            SetArranging(true);
                            await Draw();
                            var grips = page.ChartSplit.Children.OfType<SectionHandle>().ToArray();
                            var origin = grips.Single(t => Grid.GetRow(t) == 0 && Grid.GetColumn(t) == 0);
                            var other = grips.Single(t => t != origin);
                            var change = other.TranslatePoint(new Point(), origin);
                            origin.RaiseEvent(new DragStartedEventArgs(15, 15));
                            origin.RaiseEvent(new DragDeltaEventArgs(change.X, change.Y));
                            await Draw();
                            bool pinned = AddAtTopRight(page);
                            origin.RaiseEvent(new DragCompletedEventArgs(change.X, change.Y, false));
                            SetArranging(false);
                            await Draw();
                            check(pinned && AddAtTopRight(page) && Reachable(page.PanelAddForTest) &&
                                (Grid.GetRow(page.MainCell) != 0 || Grid.GetColumn(page.MainCell) != 0),
                                "Add chart stays at the upper right during and after swapping the first chart.");
                            SetArranging(true);
                            ResetArrangement.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            SetArranging(false);
                            await Draw();
                            check(s.ExploreChartPosition == ChartPosition.Bottom && page.HeightSplitter.IsVisible,
                                "Reset layout returns the charts below the tree.");
                            s.ExploreChartPosition = position;
                            page.ApplyPaneLayout();
                            await Draw();
                        }
                        if (count == 3 && !s.ChartStacked)
                            fits &= Grid.GetColumnSpan(page.MainCell) == 3 && page.ChartSplit.ColumnDefinitions.Count == 3 &&
                                page.ChartSplit.Children.OfType<GridSplitter>().Any(d => Grid.GetColumn(d) == 1 && Grid.GetRow(d) == 2 && d.IsVisible);
                        if (count == 3 && width == 1366)
                        {
                            // Widen the charts until one plot spans both rows beside the other two.
                            s.ExploreTreeWidth = 30;
                            page.ApplyPaneLayout();
                            SetArranging(true);
                            await Draw();
                            var handles = page.ChartSplit.Children.OfType<SectionHandle>().ToArray();
                            var tall = handles.Single(t => Grid.GetRowSpan(t) == 3);
                            var lower = handles.Single(t => Grid.GetRow(t) == 2);
                            var offset = tall.TranslatePoint(new Point(), lower);
                            lower.RaiseEvent(new DragStartedEventArgs(20, 20));
                            lower.RaiseEvent(new DragDeltaEventArgs(offset.X, offset.Y));
                            await Draw();
                            check(lower.Directions.Contains("←") && Descendants<TextBlock>(page.ChartSplit)
                                .Any(t => t.IsVisible && t.Text.StartsWith("←") && t.Text.EndsWith((string)lower.Tag)),
                                "Swapping the lower plot with a full-height neighbour previews a move to the left.");
                            lower.RaiseEvent(new DragCompletedEventArgs(offset.X, offset.Y, true));
                            SetArranging(false);
                            s.ExploreTreeWidth = tree;
                            page.ApplyPaneLayout();
                            await Draw();
                        }
                    }
                    if (width == 1366)
                    {
                        var neighbour = (FrameworkElement)page.PanelChartForTest(0);
                        var before = Bounds(neighbour);
                        page.ShowChart(ChartKind.Treemap);
                        await Draw();
                        check(Bounds(neighbour) == before, "Changing the first chart's legend keeps neighbouring plots in place.");
                        page.ShowChart(ChartKind.Sunburst);
                        await Draw();
                        var split = page.ChartSplit.Children.OfType<GridSplitter>().Single(d => d.ResizeDirection == GridResizeDirection.Columns);
                        double initial = page.MainCell.ActualWidth;
                        split.RaiseEvent(new DragStartedEventArgs(0, 0));
                        split.RaiseEvent(new DragDeltaEventArgs(26, 0));
                        await Draw();
                        split.RaiseEvent(new DragCompletedEventArgs(26, 0, false));
                        check(Math.Abs(page.MainCell.ActualWidth - initial - 26) < 2, "A divider resizes adjacent charts outside Arrange layout.");
                        SetArranging(true);
                        await Draw();
                        var grips = page.ChartSplit.Children.OfType<Thumb>().Where(t => !(t is GridSplitter)).ToArray();
                        var first = grips.Single(t => Grid.GetColumn(t) == 0 && Grid.GetRow(t) == 0);
                        var next = grips.Single(t => Grid.GetColumn(t) == 2 && Grid.GetRow(t) == 0);
                        bool Hit(Thumb grip)
                        {
                            var center = grip.TranslatePoint(new Point(grip.ActualWidth / 2, grip.ActualHeight / 2), page.Body);
                            return page.Body.InputHitTest(center) is DependencyObject hit && (hit == grip || grip.IsAncestorOf(hit));
                        }
                        check(page.ChartGrip.ActualHeight == page.ChartCard.ActualHeight && Hit(page.ChartGrip) && grips.All(Hit),
                            "The centered All charts handle and every individual plot have independent drag targets.");
                        var delta = next.TranslatePoint(new Point(), first);
                        first.RaiseEvent(new DragStartedEventArgs(20, 20));
                        first.RaiseEvent(new DragDeltaEventArgs(delta.X, delta.Y));
                        await Draw();
                        check(page.ChartGrip.Opacity == 0 && ArrangeHint.Text.Contains("swap") &&
                            Descendants<TextBlock>(page.ChartSplit).Any(t => t.IsVisible && t.Text.Contains("Right")) &&
                            Descendants<TextBlock>(page.ChartSplit).Any(t => t.IsVisible && t.Text.Contains("Down")),
                            "A chart swap shows the legal directions and hides the group label while dragging.");
                        first.RaiseEvent(new DragCompletedEventArgs(delta.X, delta.Y, false));
                        await Draw();
                        check(grips.Length == 4 && Grid.GetColumn(page.MainCell) == 2 && Bounds(neighbour).Left < Bounds(page.MainCell).Left,
                            "Arrange layout swaps two individual charts without closing either.");
                        ResetArrangement.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        SetArranging(false);
                        s.ExploreChartPosition = position;
                        page.ApplyPaneLayout();
                        await Draw();
                        check(Grid.GetColumn(page.MainCell) == 0 && Math.Abs(page.MainCell.ActualWidth - initial) < 2,
                            "Reset layout restores the original charts and their split.");
                    }
                    var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                        { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                    page.PanelTypeButtonForTest(0).RaiseEvent(wheel);
                    fits &= !wheel.Handled;
                    for (int remaining = page.PanelCountForTest; remaining > 0; remaining--)
                    {
                        page.PanelCloseForTest(0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Draw();
                        fits &= page.PanelCountForTest == remaining - 1 && Reachable(remaining == 1 ? firstAdd : page.PanelAddForTest);
                    }
                    check(fits, $"Add, choose, configure and close one to four charts at {width} wide, {position}, simple view {simple}.");
                }
            }
            finally
            {
                (Width, Height, s.Simple, s.ExploreTreeWidth, s.TreemapHeightPercent, s.ExploreChartPosition) = saved;
                page.ApplySimple();
                page.ApplyPaneLayout();
                await Draw();
            }
        }

        async Task CheckChartPaneSettings(ExploreView page, Action<bool, string> check, string output)
        {
            var b = new TreeBuilder(8, 512, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = b.AddNode(root, "Archive", NodeFlags.Directory);
            int nested = b.AddNode(folder, "Photos", NodeFlags.Directory);
            int photo = b.AddNode(nested, "Photo.jpg", NodeFlags.None);
            int video = b.AddNode(root, "Video.mp4", NodeFlags.None);
            b.Alloc[photo] = b.Size[photo] = 1000000;
            b.Alloc[video] = b.Size[video] = 1000000;
            var tree = FileTree.Build(b, root, @"T:\");
            tree.VolumeRoot = tree.RootPath;
            tree.VolumeTotalBytes = 4000000;
            tree.VolumeFreeBytes = 2000000;
            AppState.I.SetTree(tree);
            AppState.I.OpenExploreLocation(root);
            page.ShowChart(ChartKind.Sunburst);
            await CheckChartGrid(page, check);
            page.AddChartPanel(ChartKind.Sunburst);
            async Task Draw() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            await Draw();

            MenuItem Option(int pane, params string[] path)
            {
                var button = page.PanelSettingsButtonForTest(pane);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = button.ContextMenu;
                var items = menu.Items;
                MenuItem item = null;
                foreach (string label in path)
                {
                    item = items.OfType<MenuItem>().Single(i => Equals(i.Header, label));
                    items = item.Items;
                }
                menu.IsOpen = false;
                return item;
            }
            void Pick(int pane, params string[] path) => Option(pane, path).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            bool BesidePicker(int pane)
            {
                var choice = page.PanelTypeButtonForTest(pane);
                var settings = page.PanelSettingsButtonForTest(pane);
                var gap = settings.TranslatePoint(new Point(), choice).X - choice.ActualWidth;
                return choice.IsVisible && settings.IsVisible && gap >= 6 && gap <= 11;
            }
            var primary = page.Sunburst;
            var extra = (SunburstChart)page.PanelChartForTest(0);
            int primaryLabels = primary.LabelsForTest;
            check(primaryLabels > 0 && extra.LabelsForTest > 0 && BesidePicker(-1) && BesidePicker(0),
                "Both Sunbursts draw labels and leave at least six units between their chart-type dropdowns and settings.");
            var add = page.PanelAddForTest;
            var resize = page.PanelResizeForTest(-1);
            bool InHeading(Button button) => button.IsVisible && page.MainHeading.IsAncestorOf(button) &&
                button.TranslatePoint(new Point(button.ActualWidth, 0), page.MainCloseForTest).X <= 0;
            check(!page.ChartTools.IsVisible && page.MainHeading.TranslatePoint(new Point(), page.ChartSplit).Y == 0 &&
                AddAtTopRight(page) && !resize.IsVisible && !page.PanelResizeForTest(0).IsVisible,
                "The chart area has Add at the upper right and no expand button on either chart.");
            Pick(-1, "Hide folder list and navigation");
            await Draw();
            check(!page.ListCard.IsVisible && primary.IsVisible && extra.IsVisible && InHeading(resize) && !page.ChartTools.IsVisible,
                "Hiding the folder list keeps both charts and the return button in the same layout.");
            resize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Draw();
            check(page.ListCard.IsVisible && AddAtTopRight(page), "The inline return button restores the folder list with Add at the upper right.");
            page.ExportBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var exports = page.ExportBtn.ContextMenu.Items.OfType<MenuItem>().Where(item => item.HasItems).ToArray();
            page.ExportBtn.ContextMenu.IsOpen = false;
            var firstImage = Pixels(page.ChartImage(1));
            var secondImage = Pixels(page.ChartImage(1, 1));
            Pick(0, "Show labels");
            Pick(0, "Levels", "1 level");
            Pick(0, "Color", "Activity");
            await Draw();
            check(!extra.ShowNames && extra.LabelsForTest == 0 && extra.RingsForTest == 1 && extra.Mode == ColorMode.Age &&
                primary.ShowNames && primary.LabelsForTest == primaryLabels && primary.RingsForTest == 3 && primary.Mode == ColorMode.Folder &&
                !Option(0, "Show labels").IsChecked && Option(0, "Levels", "1 level").IsChecked,
                "Labels, rings and color redraw only the Sunburst pane whose settings changed.");
            check(exports.Select(item => item.Header).SequenceEqual(new[] { "1. Sunburst", "2. Sunburst" }) &&
                exports.All(item => item.Items.Count == 3) && firstImage.SequenceEqual(Pixels(page.ChartImage(1))) &&
                !secondImage.SequenceEqual(Pixels(page.ChartImage(1, 1))),
                "Export distinguishes two copies of the same chart and only the changed pane's image changes.");

            var typeButton = page.PanelTypeButtonForTest(0);
            void ChooseChart(ChartKind kind)
            {
                typeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = typeButton.ContextMenu;
                menu.IsOpen = false;
                menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, kind)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            ChooseChart(ChartKind.Treemap);
            await Draw();
            var treemap = (TreemapChart)page.PanelChartForTest(0);
            var levels = Option(0, "Levels").Items.OfType<MenuItem>().ToArray();
            check(levels.Length == 5 && levels.All(i => !i.HasItems) && levels[0].IsChecked &&
                levels.Select(i => i.Header).SequenceEqual(new[] { "Automatic", "1 level", "2 levels", "3 levels", "Custom…" }),
                "Treemap offers automatic depth, three shortcuts and a custom limit without nested ranges.");
            Pick(0, "Levels", "1 level");
            await Draw();
            check(treemap.LeafArea(folder) > 0 && treemap.LeafArea(photo) == 0, "One level stops at the top folder.");
            Pick(0, "Levels", "Automatic");
            await Draw();
            check(treemap.MaxDepth == TreemapChart.DefaultDepth && treemap.LeafArea(photo) > 0,
                "Automatic restores the nested file.");

            void EditLimit(string choice, bool cancel)
            {
                var item = Option(0, "Levels", choice);
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = OwnedWindows.OfType<Window>().Single(w => w.IsVisible && w.Title == "Treemap levels");
                    var input = Find<TextBox>(dialog, b => true);
                    var apply = Find<Button>(dialog, b => b.IsDefault);
                    int max = ChartDisplay.MaxLevels(ChartKind.Treemap);
                    bool valid = input.Text == (cancel ? "17" : max.ToString());
                    foreach (string value in new[] { "", "0", "1.5", (max + 1).ToString(), "invalid" })
                    {
                        input.Text = value;
                        valid &= !apply.IsEnabled;
                    }
                    input.Text = cancel ? max.ToString() : "17";
                    check(valid && apply.IsEnabled, "The dialog shows the current limit and accepts only whole numbers in range.");
                    var button = cancel ? Find<Button>(dialog, b => b.IsCancel) : apply;
                    if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else dialog.Close();
                }), DispatcherPriority.ApplicationIdle);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            EditLimit("Custom…", false);
            EditLimit("Custom (17 levels)…", true);
            check(treemap.MaxDepth == 16 && Option(0, "Levels", "Custom (17 levels)…").IsChecked,
                "Cancel preserves the custom Treemap limit and the menu shows it.");

            ChooseChart(ChartKind.FolderMap);
            Pick(0, "Levels", "2 levels");
            Pick(0, "Show drive free space");
            await Draw();
            var map = (FolderMapChart)page.PanelChartForTest(0);
            check(map.ShowNames && !page.ChartFilters.IsVisible && map.Tiles().Any(c => c.Depth == 1) && map.Tiles().All(c => c.Depth < 2 && c.Node != FolderMapChart.FreeSpace),
                "The second pane uses its own Folder map depth and drive-space setting.");
            Pick(0, "Full screen");
            await Draw();
            var exit = page.PanelResizeForTest(0);
            check(exit.IsVisible && map.IsVisible && !page.ChartTools.IsVisible && !page.ChartFilters.IsVisible && map.Levels == 2,
                "A full-screen Folder map has an inline exit and keeps its depth without showing a filter.");
            exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Draw();
            check(!exit.IsVisible && primary.IsVisible && map.IsVisible && page.ListCard.IsVisible,
                "Exiting the second chart restores both panes and removes its exit button.");
            ChooseChart(ChartKind.Sunburst);
            await Draw();
            extra = (SunburstChart)page.PanelChartForTest(0);
            check(extra.LabelsForTest == 0 && extra.RingsForTest == 1 && extra.Mode == ColorMode.Age,
                "Switching back to Sunburst restores that pane's Sunburst settings.");

            string file = Path.ChangeExtension(output, ".chart-settings.ini");
            File.WriteAllLines(file, Settings.Current.Entries().Select(kv => kv.Key + "=" + kv.Value));
            var saved = Settings.Read(file);
            var savedSunburst = saved.ChartDisplays[1][(int)ChartKind.Sunburst];
            var savedMap = saved.ChartDisplays[1][(int)ChartKind.FolderMap];
            check(saved.ChartDisplays[1][(int)ChartKind.Treemap].Levels == 17, "The pane retains its custom Treemap limit on disk.");
            check(saved.Chart == ChartKind.Sunburst && saved.ExtraCharts.SequenceEqual(new[] { ChartKind.Sunburst }) &&
                savedSunburst.Labels == false && savedSunburst.Levels == 1 && savedSunburst.Coloring == ChartColoring.Activity &&
                savedMap.Levels == 2 && savedMap.FreeSpace == false, "Settings retain separate chart panes and their choices on disk.");

            Pick(-1, "Full screen");
            await Draw();
            check(primary.IsVisible && !extra.IsVisible && !page.ListCard.IsVisible &&
                primary.ActualWidth >= page.ChartSplit.ActualWidth - 1,
                "Full screen from the first chart fills the screen with that chart alone.");
            bool left = page.LeaveEnlarged();
            await Draw();
            check(left && primary.IsVisible && extra.IsVisible && page.ListCard.IsVisible,
                "Esc restores the folder list and both charts.");

            Pick(0, "Full screen");
            await Draw();
            check(extra.IsVisible && !primary.IsVisible && !page.ListCard.IsVisible && !extra.ShowNames &&
                extra.ActualWidth >= page.ChartSplit.ActualWidth - 1 && Option(0, "Full screen").IsChecked,
                "Full screen from the second chart shows only that instance, with its own display settings.");
            Pick(0, "Add chart");
            await Draw();
            check(page.PanelCountForTest == 2 && primary.IsVisible && extra.IsVisible && page.ListCard.IsVisible,
                "Adding a chart from the second chart returns from full screen and shows the new chart alongside both originals.");
            Pick(-1, "Add chart");
            await Draw();
            check(page.PanelCountForTest == 3 && !add.IsVisible && Enumerable.Range(-1, 4).All(i => !Option(i, "Add chart").IsEnabled),
                "The first chart can add charts too, and every menu disables adding at four charts.");
            page.RemovePanelForTest(2);
            await Draw();
            check(AddAtTopRight(page), "Closing the fourth chart brings back the upper-right Add button.");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Draw();
            check(page.PanelCountForTest == 3 && !add.IsVisible && !page.ChartTools.IsVisible,
                "Inline Add opens a fourth chart without reserving a toolbar row.");
            page.RemovePanelForTest(2);
            page.RemovePanelForTest(1);

            page.MainCloseForTest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Draw();
            check(page.PanelCountForTest == 0 && page.ChartTools.IsVisible && !page.MainHeading.IsVisible &&
                primary.LabelsForTest == 0 && primary.RingsForTest == 1 && primary.Mode == ColorMode.Age,
                "Closing the first pane preserves the remaining pane's settings when it takes over the toolbar.");
        }

        async Task CheckFolderScroll(ExploreView page, Action<bool, string> check, string output)
        {
            const int count = 459;
            var b = new TreeBuilder(count + 6, 8192, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int media = b.AddNode(root, "Media", NodeFlags.Directory);
            int folder = b.AddNode(media, "Archive", NodeFlags.Directory);
            int first = b.AddNode(folder, "First.txt", NodeFlags.None);
            int second = b.AddNode(folder, "Second.txt", NodeFlags.None);
            b.Alloc[first] = b.Size[first] = 100;
            b.Alloc[second] = b.Size[second] = 150;
            for (int i = 1; i < count; i++)
            {
                int id = b.AddNode(media, $"Clip {i:D3}.mp4", NodeFlags.None);
                b.Alloc[id] = b.Size[id] = count - i;
            }
            var tree = FileTree.Build(b, root, @"T:\");
            AppState.I.SetTree(tree);
            AppState.I.Select(media);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);   // the list follows once the chart is drawn
            var branch = (TreeRow)page.TreeList.SelectedItem;
            Button Chevron(TreeRow row) => Find<Button>(
                page.TreeList.ItemContainerGenerator.ContainerFromItem(row) as ListViewItem, btn => btn.DataContext == row);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            Chevron(branch).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Capture(Path.ChangeExtension(output, ".folder.png"), page.TreeList);
            int childIdx = -1;
            int mediaStart = tree.ChildStart[media];
            for (int k = 0; k < count; k++)
                if (tree.ChildList[mediaStart + k] == folder) { childIdx = k; break; }
            int position = childIdx + 2;
            var archive = (TreeRow)page.TreeList.Items[position];
            page.TreeList.ScrollIntoView(archive);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            Chevron(archive).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(archive.IsExpanded && page.TreeList.ItemContainerGenerator.ContainerFromItem(archive) != null &&
                page.TreeList.Items.Count == count + 4 && ((TreeRow)page.TreeList.Items[position + 1]).Node == second,
                "Expanding a folder halfway down a scrolled list keeps the folder visible and inserts its children in place.");

            string path = tree.GetPath(media);
            var sample = FileTree.FolderFromScan(tree, media, path);
            var session = new LiveScan(path);
            session.Parts[0].Ready = sample;
            var preview = new LiveScanView(session, default);
            var previous = ViewHost.Content;
            try
            {
                ViewHost.Content = preview;
                preview.ShowSample(sample, true);
                preview.UpdateLayout();
                var rows = preview.Entries;
                rows.SelectedIndex = count - 1;
                string selected = preview.SelectedPath;
                rows.ScrollIntoView(rows.SelectedItem);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                check(rows.Items.Count == count && rows.ItemContainerGenerator.ContainerFromIndex(count - 1) != null,
                    "The live scan folder browser can scroll directly to entry 459.");
                preview.Tick();
                for (int i = 0; i < 100 && preview.State.Text != "Ready"; i++) await Task.Delay(20);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                check(preview.State.Text == "Ready" && rows.Items.Count == count && preview.SelectedPath == selected &&
                    rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem) != null,
                    "Publishing final folder totals preserves the live selection and scrolled position.");
            }
            finally { ViewHost.Content = previous; }
        }

        async Task CheckFolderMap(ExploreView page, Action<bool, string> check)
        {
            var b = new TreeBuilder(16, 512, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = b.AddNode(root, "Media", NodeFlags.Directory);
            int nested = b.AddNode(folder, "Clips", NodeFlags.Directory);
            void File(int parent, string name, long bytes)
            {
                int file = b.AddNode(parent, name, NodeFlags.None);
                b.Alloc[file] = bytes;
                b.Size[file] = bytes * 2;
            }
            File(root, "first.bin", 150);
            File(root, "second.bin", 50);
            File(root, "empty.txt", 0);
            File(nested, "clip.mov", 300);
            var t = FileTree.Build(b, root, @"T:\");
            t.VolumeRoot = t.RootPath;
            t.VolumeTotalBytes = 1000;
            t.VolumeFreeBytes = 400;
            var state = AppState.I;
            state.SetTree(t);
            state.OpenExploreLocation(root);
            page.ShowChart(ChartKind.FolderMap);
            async Task Draw() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            void Pick(string title)
            {
                page.ChartOptions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = page.ChartOptions.ContextMenu;
                var levels = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Levels"));
                var item = levels.Items.OfType<MenuItem>().Single(m => Equals(m.Header, title));
                menu.IsOpen = false;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            var map = page.FolderMap;
            double Area(Rect r) => r.Width * r.Height;
            Point Center(Rect r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            await Draw();
            var tiles = map.Tiles().ToArray();
            var free = tiles.Single(c => c.Node == FolderMapChart.FreeSpace);
            var unknown = tiles.Single(c => c.Node == FolderMapChart.Unaccounted);
            double area = map.ActualWidth * map.ActualHeight;
            check(Math.Abs(Area(free.Box) / area - .4) < .001 && Math.Abs(Area(unknown.Box) / area - .1) < .001 &&
                map.NodeAt(Center(free.Box)) == -1 && map.NodeAt(Center(unknown.Box)) == -1,
                "Folder map reserves the actual free and unaccounted drive shares and gives neither a file target.");
            map.ClickAt(Center(free.Box));
            var top = tiles.Single(c => c.Node == folder);
            var sub = tiles.Single(c => c.Node == nested);
            var group = tiles.Single(c => c.Node == FolderMapChart.DirectFiles && c.Parent == root);
            check(state.Folder == root && top.Box.Contains(sub.Box) && sub.Depth == 2 && group.Count == 3 && group.Bytes == 200 &&
                Math.Abs(Area(top.Box) / (Area(top.Box) + Area(group.Box)) - .6) < .02 && page.Legend.Children.Count == 7,
                "Nested rectangles preserve parentage, blue levels and the size of all direct files, including empty files in the count.");
            page.ChartOptions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var chartMenu = page.ChartOptions.ContextMenu;
            var depthMenu = chartMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Levels"));
            chartMenu.IsOpen = false;
            check(page.FreeSpaceHost.IsVisible && page.FreeSpaceToggle.IsChecked == true && page.FreeSpaceToggle.IsEnabled &&
                !depthMenu.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Show drive free space")) &&
                chartMenu.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Show drive free space")) &&
                page.FolderMapMenuForTest().Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Show drive free space")),
                "Drive free space has its own switch and menu item beside the Levels submenu, and stays in right-click options.");
            page.FreeSpaceToggle.IsChecked = false;
            await Draw();
            check(page.FreeSpaceToggle.IsChecked == false && !map.Tiles().Any(c => c.Node == FolderMapChart.FreeSpace || c.Node == FolderMapChart.Unaccounted) &&
                Area(map.Tiles().Single(c => c.Node == folder).Box) > Area(top.Box), "Turning off drive space expands the folder hierarchy.");
            Pick("1 level");
            await Draw();
            check(map.Tiles().Count() == 1 && map.Tiles().Single().Depth == 0 && page.Legend.Children.Count == 1,
                "The selected depth limits both the hierarchy and its level key.");
            check(page.ChartFilters.Visibility == Visibility.Collapsed && map.Tiles().Single().Bytes == t.MetricOf(root),
                "One level keeps the whole folder total without showing a filter.");
            Settings.Current.ExploreFilter.HideFiles = "first.bin";
            ExploreScope.I.FiltersChanged();
            await Draw();
            var clear = Find<Button>(page.ChartFilters, b => Equals(b.Content, "Clear filters"));
            check(clear?.IsVisible == true && map.Tiles().Single().Bytes == t.MetricOf(root) - 150,
                "An Explore rule shows the filter bar and excludes the hidden file from the total.");
            clear?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Draw();
            check(page.ChartFilters.Visibility == Visibility.Collapsed && map.Levels == 1 && map.Tiles().Single().Bytes == t.MetricOf(root),
                "Clearing filters restores the file and keeps the selected Folder map depth.");
            Pick("Default");
            await Draw();
            check(map.Levels == FolderMapChart.LevelCount && page.ChartFilters.Visibility == Visibility.Collapsed &&
                map.Tiles().Any(c => c.Depth == 2), "Default in Levels restores the full Folder map depth.");
            Pick("7 levels");
            page.FreeSpaceToggle.IsChecked = true;
            await Draw();
            var at = map.Tiles().Single(c => c.Node == nested).Box.TopLeft + new Vector(4, 4);
            map.ClickAt(at);
            await Draw();
            check(state.Folder == nested && !map.Tiles().Any(c => c.Node == FolderMapChart.FreeSpace) &&
                map.Tiles().Single(c => c.Node == FolderMapChart.DirectFiles).Bytes == 300,
                "Clicking a nested header opens that folder and omits whole-drive capacity there.");
            state.Navigate(root);
            state.SetMetric(SizeMetric.Logical);
            await Draw();
            check(!map.Tiles().Any(c => c.Node == FolderMapChart.FreeSpace || c.Node == FolderMapChart.Unaccounted) &&
                map.Tiles().Single(c => c.Node == FolderMapChart.DirectFiles && c.Parent == root).Bytes == 400 && !page.FreeSpaceToggle.IsEnabled,
                "Logical-size folder maps group logical file bytes and omit physical capacity (the free space switch is unavailable).");
            state.SetMetric(SizeMetric.OnDisk);
            double width = Width;
            var settings = Settings.Current;
            var position = settings.ExploreChartPosition;
            settings.ExploreChartPosition = ChartPosition.Right;
            Width = 1040;
            page.ApplyPaneLayout();
            await Draw();
            var bands = page.Legend.Children.OfType<FrameworkElement>().ToArray();
            var bounds = bands.Select(e => e.TransformToAncestor(page.ChartFooter).TransformBounds(new Rect(e.RenderSize))).ToArray();
            check(bounds.Length == FolderMapChart.LevelCount && Grid.GetRow(page.LegendArea) == 0 &&
                bounds.All(r => Math.Abs(r.Top - bounds[0].Top) < 1 && r.Right <= page.ChartFooter.ActualWidth + 1),
                "In a narrow chart, all Folder map levels fit in one row above Move and Export.");
            Width = width;
            settings.ExploreChartPosition = position;
            page.ApplyPaneLayout();
            await Draw();
        }

        async Task CheckTreemapControls(ExploreView page, Action<bool, string> check)
        {
            var b = new TreeBuilder(16, 512, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = b.AddNode(root, "Media", NodeFlags.Directory);
            int nested = b.AddNode(folder, "Clips", NodeFlags.Directory);
            int clip = b.AddNode(nested, "one.MP4", NodeFlags.None);
            int second = b.AddNode(folder, "two.mp4", NodeFlags.None);
            int archive = b.AddNode(root, "photos.zip", NodeFlags.None);
            int small = b.AddNode(root, "tiny.txt", NodeFlags.None);
            foreach (int n in new[] { clip, second, archive }) b.Alloc[n] = b.Size[n] = 1000000;
            b.Size[small] = b.Alloc[small] = 1;
            var tree = FileTree.Build(b, root, @"T:\");
            var state = AppState.I;
            state.SetTree(tree);
            state.OpenExploreLocation(root);
            page.ShowChart(ChartKind.Treemap);
            page.ColExtension.IsChecked = true;
            async Task Draw() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            await Draw();
            var map = page.Treemap;
            void Option(string title)
            {
                var item = page.TreemapOptionsMenu().Items.OfType<MenuItem>().Single(m => Equals(m.Header, title));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            bool Below() => page.ChartCard.Parent == page.Body && page.HeightSplitter.IsVisible &&
                page.ChartCard.ActualWidth >= page.Body.ActualWidth - 1;
            Option("Below tree");
            await Draw();
            check(Below() && Math.Abs(page.ChartCard.ActualHeight - page.ListCard.ActualHeight) <= 1,
                "The treemap docks below the tree at half height and spans the available width.");
            double travel = -(page.Body.ActualHeight - page.HeightSplitter.ActualHeight) / 10;
            page.HeightSplitter.RaiseEvent(new DragStartedEventArgs(0, 0));
            page.HeightSplitter.RaiseEvent(new DragDeltaEventArgs(0, travel));
            await Draw();
            check(Math.Abs(page.ChartCard.ActualHeight / (page.Body.ActualHeight - page.HeightSplitter.ActualHeight) - .60) < .01,
                "The chart height follows the horizontal divider before release.");
            page.HeightSplitter.RaiseEvent(new DragCompletedEventArgs(0, travel, false));
            await Draw();
            check(Math.Abs(page.ChartCard.ActualHeight / (page.Body.ActualHeight - 10) - .60) < .01,
                "Dragging the actual row divider enlarges the lower chart.");
            Option("Right of tree");
            await Draw();
            check(Grid.GetColumn(page.ChartCard) == 2 && !page.HeightSplitter.IsVisible && Settings.Current.TreemapHeightPercent == 60,
                "Resizing the split saves its proportion and the chart can return beside the tree.");
            Option("Below tree");
            page.ChartsOnlyMenuForTest().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Draw();
            bool enlarged = Grid.GetColumnSpan(page.ChartCard) == 3 && !page.ListCard.IsVisible;
            page.LeaveEnlarged();
            await Draw();
            check(enlarged && Below() && Math.Abs(page.ChartCard.ActualHeight / (page.Body.ActualHeight - 10) - .60) < .01,
                "Returning from the enlarged chart restores the chosen split height.");
            Option("Split equally");
            Option("Show legend");
            await Draw();
            check(Below() && !page.Legend.IsVisible && Settings.Current.TreemapHeightPercent == 50, "The equal split and legend controls apply immediately.");
            Option("Show legend");
            await Draw();
            Point Spot(int node)
            {
                for (int y = 3; y < map.ActualHeight; y += 5)
                    for (int x = 3; x < map.ActualWidth; x += 5)
                        if (map.NodeAt(new Point(x, y)) == node) return new Point(x, y);
                throw new InvalidOperationException("Missing treemap tile: " + tree.GetPath(node));
            }
            MenuItem Command(ContextMenu menu, string title) => menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, title));
            var ext = map.ExtensionLegend(tree, root);
            check(map.ByExtension && ext.Count(e => e.Name == ".mp4") == 1 && ext[0].Name == ".mp4" &&
                ext.Single(e => e.Name == ".zip").Slot != ext[0].Slot, "Extension colors and legend combine mixed-case files across folders and distinguish the archive.");
            var at = Spot(clip);
            map.ClickAt(at);
            await Draw();   // the list follows once the chart is drawn
            check(state.Selected == clip && state.Folder == root && page.TreeList.SelectedItem is TreeRow row && row.Node == clip,
                "A file tile selects the actual nested file in the tree and leaves the map at the root.");
            page.WheelAt(60, at);
            bool half = state.Selected == clip;
            page.WheelAt(60, at);
            var menu = page.TreemapMenu(clip, at);
            check(half && state.Selected == nested && Equals(((MenuItem)menu.Items[0]).Header, "Clips") && Command(menu, "Reselect child").IsEnabled,
                "Two half-wheel steps select the enclosing folder and its context menu applies to that folder.");
            menu.PlacementTarget = page;
            menu.IsOpen = true;
            await Draw();
            check(CompactCommand(Command(menu, "Treemap options")) && menu.Items.OfType<Separator>().All(s => s.ActualHeight <= 6),
                "The treemap uses the same compact commands and narrow separators.");
            menu.IsOpen = false;
            page.WheelAt(120, at);
            page.WheelAt(-240, at);
            check(state.Selected == clip && state.Folder == root, "Two backward wheel steps restore the exact child path.");
            page.WheelAt(120, Spot(archive), control: true);
            check(state.Folder == nested && state.Selected == clip, "Ctrl+wheel zooms to the selected file's folder even when the pointer is elsewhere.");
            await Draw();
            var zoomLabel = Find<TextBlock>(page.TreeList, e => e.Text == "Clips");
            var zoomBorder = zoomLabel?.Parent as Border;
            var selected = (TreeRow)page.TreeList.SelectedItem;
            check(page.ZoomFolderId == nested && map.Zoomed && zoomBorder?.BorderBrush == page.FindResource("MapZoom") && selected.Node == clip &&
                selected.Fraction == 1 && Math.Abs(selected.TotalFraction - 1.0 / 3) < .00001 && selected.TotalPercent == (1.0 / 3).ToString("0.00%"),
                "The zoom folder has a blue name outline while the selected file reports 100% of its parent and one-third of the location.");
            page.TreeList.SelectedItem = page.TreeList.Items.Cast<TreeRow>().Single(r => r.Node == archive);
            check(state.Selected == archive && state.Folder == nested && page.ZoomFolderId == nested,
                "Selecting a row outside the zoomed folder keeps the treemap at its current zoom.");

            var zoomRow = page.TreeList.Items.Cast<TreeRow>().Single(r => r.Node == nested);
            void CollapseZoomFolder()
            {
                var container = (ListViewItem)page.TreeList.ItemContainerGenerator.ContainerFromItem(zoomRow);
                var chevron = Find<Button>(container, b => b.DataContext == zoomRow);
                chevron.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            CollapseZoomFolder();
            await Draw();
            check(!zoomRow.IsExpanded && state.Selected == archive && state.Folder == nested,
                "Collapsing the zoomed folder keeps the selection outside that branch and the current zoom.");
            map.ClickAt(Spot(clip));
            await Draw();
            var clipSpot = Spot(clip);
            CollapseZoomFolder();
            await Draw();
            check(!zoomRow.IsExpanded && page.TreeList.SelectedItem == null && state.Selected == -1 &&
                state.Folder == nested && page.ZoomFolderId == nested && map.NodeAt(clipSpot) == clip,
                "Collapsing the zoomed folder clears the hidden file's selection and keeps its tile in place.");
            map.ClickAt(clipSpot);
            await Draw();
            await page.ChangeDepth(0);
            await Draw();
            check(page.TreeList.Items.Count == 1 && page.TreeList.SelectedItem == null && state.Selected == -1 &&
                state.Folder == nested && map.NodeAt(clipSpot) == clip,
                "Collapse all clears the hidden selection and preserves the current treemap zoom.");
            map.ClickAt(Spot(clip));
            page.WheelAt(-120, at, control: true);
            check(state.Folder == folder && state.Selected == clip, "Ctrl+wheel back goes up one zoom level while retaining the selected file.");
            await Draw();
            map.PressAt(MouseButton.Left, 2, Spot(clip));
            check(state.Folder == nested && state.Selected == clip, "Double-clicking a nested file zooms to its containing folder.");
            await Draw();
            map.PressAt(MouseButton.Middle, 1, Spot(clip));
            check(state.Folder == root && state.Selected == clip, "Middle-click restores the full scoped map and keeps the file selected.");
            await Draw();
            map.PressAt(MouseButton.Left, 2, Spot(clip));
            await Draw();
            menu = page.TreemapMenu(clip, Spot(clip));
            Command(menu, "Reset zoom").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Draw();
            menu = page.TreemapMenu(archive, Spot(archive));
            check(state.Selected == archive && state.Folder == root && Command(menu, "Open").IsEnabled && !Command(menu, "Zoom out").IsEnabled &&
                !Command(menu, "Reselect child").IsEnabled, "Right-clicking another file targets its actions and respects the root zoom boundary.");
            var capacity = page.TreemapMenu(-2, at);
            check(!capacity.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Open") || Equals(m.Header, "Properties")),
                "Capacity tiles have chart navigation without filesystem actions.");
            page.TreeList.SelectedItem = page.TreeList.Items.Cast<TreeRow>().Single(r => r.Node == folder);
            check(state.Selected == folder && state.Folder == root, "Selecting a folder in the tree also highlights it without zooming.");
            page.ColType.IsChecked = true;
            page.Legend.MaxWidth = 135;
            page.ShowChart(ChartKind.Treemap);
            await Draw();
            var more = page.Legend.Children.OfType<Button>().Single();
            var visible = page.Legend.Children.OfType<StackPanel>().Where(chip => chip.IsVisible).ToArray();
            var rows = visible.Select(chip => Math.Round(chip.TranslatePoint(new Point(), page.Legend).Y)).Distinct().Count();
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(more.IsVisible && rows is 1 or 2 && more.ContextMenu.Items.Count + visible.Length == FileTypes.All.Count() &&
                page.ExportBtn.ActualHeight == page.ExportBtn.DesiredSize.Height && page.Legend.ActualHeight <= 52,
                "The narrow legend has at most two rows, with every remaining key in More and the Export button at its usual height.");
            more.ContextMenu.IsOpen = false;
            page.Legend.MaxWidth = double.PositiveInfinity;
            page.ShowChart(ChartKind.Treemap);
            state.OpenExploreLocation(folder);
            page.WheelAt(120, at);
            page.WheelAt(-120, at, control: true);
            check(state.Folder == folder && state.Selected == folder && state.ExploreRoot == folder, "Wheel navigation stops at a scoped scan root.");
            await Draw();
            check(page.ZoomFolderId == -1 && !map.Zoomed && ((TreeRow)page.TreeList.SelectedItem).TotalFraction == 1,
                "Opening a scoped tree resets the zoom marker and the total percentage denominator.");
            await CheckTreemapSpace(page, check);
        }

        async Task CheckTreemapSpace(ExploreView page, Action<bool, string> check)
        {
            FileTree Volume(string path, long bytes)
            {
                var b = new TreeBuilder(4, 128, false);
                int root = b.AddNode(-1, path, NodeFlags.Directory);
                int file = b.AddNode(root, "sample.bin", NodeFlags.None);
                b.Size[file] = b.Alloc[file] = bytes;
                return FileTree.Build(b, root, path);
            }
            var a = Volume(@"T:\", 100);
            var bDrive = Volume(@"U:\", 300);
            var set = FileTree.Combine(new[] { (a, a.Root, a.RootPath), (bDrive, bDrive.Root, bDrive.RootPath) }, @"T:\|U:\", SizeMetric.OnDisk, 30);
            int first = set.FindByPath(a.RootPath), second = set.FindByPath(bDrive.RootPath);
            set.DriveSpace = new Dictionary<int, (long, long)> { [first] = (1000, 750), [second] = (300, 0) };
            var state = AppState.I;
            state.SetTree(set);
            state.OpenExploreLocation(set.Root);
            var map = page.Treemap;
            int file = set.FindByPath(@"T:\sample.bin");
            async Task Verify(bool free, bool other, string label)
            {
                void SetOption(string name, bool value)
                {
                    var item = page.TreemapOptionsMenu().Items.OfType<MenuItem>().Single(m => Equals(m.Header, name));
                    if (item.IsChecked != value) item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                SetOption("Show free space", free);
                SetOption("Show unaccounted space", other);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                double total = 400 + (free ? 750 : 0) + (other ? 150 : 0);
                check(Math.Abs(map.LeafArea(file) - 100 / total) < .001 &&
                    Math.Abs(map.LeafArea(-2) - (free ? 750 / total : 0)) < .001 && Math.Abs(map.LeafArea(-3) - (other ? 150 / total : 0)) < .001,
                    "Combined drives use the correct file and capacity areas with " + label + ".");
            }
            await Verify(false, false, "only scanned files");
            await Verify(true, false, "free space");
            await Verify(false, true, "unaccounted space");
            await Verify(true, true, "both capacity tiles");
            state.Navigate(first);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(Math.Abs(map.LeafArea(file) - .1) < .001 && Math.Abs(map.LeafArea(-2) - .75) < .001,
                "Zooming into one drive weights capacity against that drive.");
            state.SetMetric(SizeMetric.Logical);
            state.NotifyDataChanged();
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(Math.Abs(map.LeafArea(file) - 1) < .001 && map.LeafArea(-2) == 0 && map.LeafArea(-3) == 0,
                "Logical size shows files even when both physical capacity options are enabled.");
        }
    }
}
#endif
