using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class GrowthView
    {
        internal static void CheckEndpoints(Action<bool, string> check)
        {
            TideChart.CheckPointerSelection(check);
            TideChart.CheckDayView(check);
            var view = new GrowthView(null);
            var start = new DateTime(2026, 1, 1);
            var points = new List<TideChart.Pt>();
            for (int i = 0; i < 6; i++)
            {
                DateTime taken = start.AddDays(i);
                points.Add(new TideChart.Pt { Time = taken, IsNow = i == 5 });
                if (i < 5) view._snaps.Add(new Snapshots.Info { Taken = taken });
            }
            view._chart.SetPoints(points, 1, 5);
            view._calendar.SetScans(view._snaps.Select(scan => new ScanCalendar.Scan { Time = scan.Taken }).ToList());

            view._toDate.IsChecked = true;
            check(view._pickTo && view._toDate.IsChecked == true && view._fromDate.IsChecked == false &&
                !view._historyPopup.IsOpen && view._chart.From == 1 && view._chart.To == 5,
                "Selecting To highlights the endpoint without opening Scan history or moving either date");
            view._chart.StepEndpoint(-1);
            view.OnPointPicked(3, true);
            check(view._chart.From == 1 && view._chart.To == 3, "Moving To with an arrow or a scan selection leaves From in place");
            view.OnPointPicked(0, true);
            view.OnPointPicked(3, false);
            view.OnPointPicked(4, false);
            check(view._chart.From == 1 && view._chart.To == 3, "Scans on or across the other endpoint leave both dates in place");
            view.SelectEndpoint(false);
            view._chart.StepEndpoint(1);
            check(view._fromDate.IsChecked == true && view._toDate.IsChecked == false && view._chart.From == 2 && view._chart.To == 3,
                "Switching to From updates its selection and leaves To in place");
            view.SelectEndpoint(true);
            view.OnPointPicked(5, true);
            check(view._chart.From == 2 && view._chart.To == 5, "To can be set back to the current scan explicitly");

            view._historyFrom = 2;
            view._historyTo = 5;
            view.UpdateHistoryPicker(center: true);
            view.PickHistoryPoint(1);
            check(!view._historyPickingTo && view._historyFromButton.IsChecked == true && view._chart.From == 1 && view._chart.To == 5,
                "Picking a start scan in Scan history keeps From selected");
            view.PickHistoryPoint(0);
            check(!view._historyPickingTo && view._chart.From == 0 && view._chart.To == 5,
                "A second start pick corrects From and leaves To in place");
            view._historyToButton.IsChecked = true;
            view.PickHistoryPoint(3);
            check(view._historyPickingTo && view._chart.From == 0 && view._chart.To == 3,
                "Switching to To and choosing a scan updates only the end of the comparison");
            view._historyFromButton.IsChecked = true;
            view.PickHistoryPoint(4);
            check(!view._historyPickingTo && view._historyTo == -1 && view._chart.From == 0 && view._chart.To == 3,
                "A new start after the old end waits for a new end scan");
            view.PickHistoryPoint(2);
            check(view._historyTo == 3 && view._chart.From == 2 && view._chart.To == 3,
                "Correcting a start beyond the end restores the still-valid end scan");
            view.PickHistoryPoint(4);
            view._historyToButton.IsChecked = true;
            view.PickHistoryPoint(4);
            check(view._historyTo == -1 && view._chart.From == 2 && view._chart.To == 3,
                "Scan history requires a distinct end scan");
            view.PickHistoryPoint(5);
            check(view._chart.From == 4 && view._chart.To == 5, "Scan history can compare a later start to the current scan");

            var calendar = new ScanCalendar();
            calendar.SetScans(new[] { new ScanCalendar.Scan { Time = start }, new ScanCalendar.Scan { Time = start.AddHours(1) } });
            calendar.SetSelection(0, 1, true, center: true);
            int requested = -1, picked = -1;
            calendar.DeleteRequested += index => requested = index;
            calendar.Picked += index => picked = index;
            IEnumerable<Button> Buttons(DependencyObject parent)
            {
                if (parent is Button button) yield return button;
                foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                    foreach (var nested in Buttons(child)) yield return nested;
            }
            string deleteName = "Delete saved scan from " + start.AddHours(1).ToString("G");
            var deleteButton = Buttons(calendar).Single(button => Equals(button.ToolTip, deleteName));
            deleteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(requested == 1 && picked == -1, "The delete button targets its exact scan without picking it as an endpoint");

            var earlier = new DateTime(2024, 2, 29);
            calendar.SetScans(new[] { new ScanCalendar.Scan { Time = earlier }, new ScanCalendar.Scan { Time = start },
                new ScanCalendar.Scan { Time = start.AddHours(1) } });
            calendar.SetSelection(0, 1, true, center: true);
            var dates = ((Grid)calendar.Child).Children.OfType<DateNavigator>().Single();
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Button[] Choices() => dates.Tiles.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible && b.IsEnabled).ToArray();
            Click(dates.Previous);
            check(!dates.Previous.IsEnabled && dates.Next.IsEnabled && Equals(Choices().Single().Tag, earlier),
                "The scan calendar skips empty months and only enables days with scans");
            Click(Choices().Single());
            check(picked == -1, "Picking To on the From day cannot choose the same scan");
            Click(dates.Year);
            dates.YearNumber.Text = "2025";
            check(!dates.Go.IsEnabled, "The year jump cannot enter a year without scans");
            dates.YearNumber.Text = "2026";
            Click(dates.Go);
            Click(Choices().Single());
            Click(Choices().Single());
            check(picked == -1 && Buttons(calendar).Any(b => Equals(b.ToolTip, deleteName)),
                "Choosing a year, month and day with multiple scans leaves the time choice open");
            calendar.SetSelection(0, 1, false, center: true);
            Click(Choices().Single());
            check(picked == 0, "A day with one eligible scan picks the exact endpoint");

            var dayButton = ((StackPanel)view._allRange.Parent).Children.OfType<RadioButton>().Single(button => Equals(button.Content, "Day"));
            dayButton.IsChecked = true;
            check(view._chart.From == 4 && view._chart.To == 5 && view._chartContext.Text.Contains("Only one scan on this day") &&
                view._chartContext.Text.Contains("From is outside the chart range"),
                "Day explains a single scan and an off-chart comparison while keeping the chosen endpoints");
            view._historyFromButton.IsChecked = true;
            view.PickHistoryPoint(3);
            check(view._allRange.IsChecked == true && !view._chart.VisibleDay.HasValue &&
                view._chart.From == 3 && view._chart.To == 5 && view._chartContext.Visibility == Visibility.Collapsed,
                "Picking an earlier calendar date in Scan history shows both ends on the chart");
        }

        internal static void CheckPaging(Action<bool, string> check)
        {
            var settings = Settings.Current;
            int original = settings.PageSize(PagedList.Growth);
            try
            {
                CheckPages(PageSizes.Default(PagedList.Growth), check);
                CheckPages(40, check);
            }
            finally { settings.SetPageSize(PagedList.Growth, original); }
        }

        static void CheckPages(int size, Action<bool, string> check)
        {
            Settings.Current.SetPageSize(PagedList.Growth, size);
            // Previously saved card heights must not crop the history graph or the tables.
            var layouts = Settings.Current.SectionLayouts;
            const string key = "changes.Sizes";
            bool hadSizes = layouts.TryGetValue(key, out string previousSizes);
            layouts[key] = "160,160,160";
            GrowthView view;
            try { view = new GrowthView(null); }
            finally
            {
                if (hadSizes) layouts[key] = previousSizes;
                else layouts.Remove(key);
            }
            int total = 2 * size + 11, largest = total + 10;
            const long mb = 1L << 20;
            string PathAt(int i) => @"T:\Generated\folder-" + i.ToString("D2");
            for (int i = 0; i < total; i++)
                view._changes.Add(new Snapshots.Change { Path = PathAt(i), Now = (largest - i) * mb });
            view.Refilter();
            var list = view._snapList.Items;
            string summary = view._filterSummary.Text;
            string RowPath(int i) => (string)((FolderRow)list[i]).Name.ToolTip;
            double BarAt(int i) => ((FolderRow)list[i]).Proportion;
            void Turn(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var pager = view._changePages;
            var previous = pager.Previous;
            var next = pager.Next;

            check(list.Count == size && RowPath(0) == PathAt(0) && RowPath(size - 1) == PathAt(size - 1) && !previous.IsEnabled && next.IsEnabled,
                $"Growth opens on the first {size} changes in order");
            Turn(next);
            check(list.Count == size && RowPath(0) == PathAt(size) && RowPath(size - 1) == PathAt(2 * size - 1) && previous.IsEnabled && next.IsEnabled &&
                  pager.Range.Text == $"{size + 1:N0}–{2 * size:N0} of {total:N0}" && view._filterSummary.Text == summary &&
                  Math.Abs(BarAt(0) - (double)(largest - size) / largest) < 0.001,
                "Next replaces Growth's rows and keeps totals and bar scale for the full comparison");
            Turn(next);
            Turn(next);
            check(list.Count == 11 && RowPath(0) == PathAt(2 * size) && RowPath(10) == PathAt(total - 1) && previous.IsEnabled && !next.IsEnabled,
                "the last Growth page stops at the last change");
            var proportion = ((GridView)view._snapList.View).Columns[1];
            // The page owns vertical scrolling, even when a result page is taller than the window.
            view.Measure(new Size(1040, 640));
            view.Arrange(new Rect(0, 0, 1040, 640));
            view.UpdateLayout();
            Rect Bounds(FrameworkElement element) => new Rect(element.TranslatePoint(new Point(), view), element.RenderSize);
            var counts = Bounds(view._filterSummary);
            var range = Bounds(pager.Range);
            var back = Bounds(previous);
            var forward = Bounds(next);
            var table = Bounds(view._snapList);
            double Center(Rect box) => box.Top + box.Height / 2;
            check(Math.Abs(counts.Left - table.Left) <= 1 && counts.Right <= range.Left && range.Right < back.Left &&
                back.Right < forward.Left && Math.Abs(forward.Right - table.Right) <= 1 && forward.Bottom < table.Top &&
                Math.Abs(Center(counts) - Center(range)) <= 1 && Math.Abs(Center(range) - Center(forward)) <= 1,
                "Changes aligns the summary and range with the page buttons above the table at its right edge");
            var sections = view._page.Children.OfType<SectionGrid>().Single();
            var cards = sections.Children.OfType<Border>().ToArray();
            check(cards.Length == 3 && cards.Any(c => c.IsAncestorOf(view._chart)) &&
                cards.Any(c => c.IsAncestorOf(view._snapList)) && cards.Any(c => c.IsAncestorOf(view._recentList)) &&
                cards.All(c => sections.RowDefinitions[Grid.GetRow(c)].Height.IsAuto && c.ActualHeight >= c.DesiredSize.Height - 1) &&
                !sections.Children.OfType<GridSplitter>().Any() && !sections.Children.OfType<ScrollViewer>().Any(),
                "Changes ignores old heights and fits all three cards without resize handles or nested scrolling");
            view._snapList.Measure(new Size(850, 400));
            view._snapList.Arrange(new Rect(0, 0, 850, 400));
            view._snapList.UpdateLayout();
            GridViewColumnHeader FindHeader(DependencyObject parent)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is GridViewColumnHeader found && found.Column == proportion) return found;
                    var nested = FindHeader(child);
                    if (nested != null) return nested;
                }
                return null;
            }
            var header = FindHeader(view._snapList);
            header?.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
            check(header?.Content is string title && title.StartsWith("Size Proportion") &&
                RowPath(0) == PathAt(total - 1) && pager.Range.Text == $"1–{size:N0} of {total:N0}" &&
                Math.Abs(BarAt(0) - 11.0 / largest) < 0.001,
                $"the Size Proportion header reverses Growth's order across pages and keeps the original scale ({header?.Content}, {RowPath(0)}, {BarAt(0):F3})");
            header?.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
            Turn(next);
            Turn(next);
            Turn(previous);
            check(list.Count == size && RowPath(0) == PathAt(size) && RowPath(size - 1) == PathAt(2 * size - 1),
                "Previous returns to the same middle page");
            view._changeSearch.Text = "folder-5";
            check(list.Count == 10 && Enumerable.Range(0, 10).All(i => RowPath(i) == PathAt(50 + i)) && BarAt(0) == 1 &&
                  view._changePages.Visibility == Visibility.Collapsed,
                "typing a filter recomputes the first page and bar scale");
            var clear = view._changeFilters.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Content, "Clear filters"));
            if (clear != null) Turn(clear);
            check(clear != null && view._changeSearch.Text.Length == 0 && view._changeFilters.Visibility == Visibility.Collapsed &&
                list.Count == size && RowPath(0) == PathAt(0), "clearing the active filters resets Growth to page one");
            view.ClearChanges();
            Turn(next);
            Turn(previous);
            check(list.Count == 0 && view._changePages.Visibility == Visibility.Collapsed, "a previous comparison cannot show rows while the next one loads");
        }
    }
}

namespace Spacetide.UI.Controls
{
    public sealed partial class TideChart
    {
        internal static void CheckDayView(Action<bool, string> check)
        {
            if (Theme.Muted == null) Theme.Apply(Theme.Mode);
            var chart = new TideChart();
            chart.Measure(new Size(1000, 200));
            chart.Arrange(new Rect(0, 0, 1000, 200));
            var date = new DateTime(2026, 12, 8);
            var older = new Pt { Time = date.AddMinutes(-1), Value = 500L << 30 };
            var current = new Pt { Time = date.AddMinutes(78), Value = 600L << 30, IsNow = true };
            chart.SetSpan(DaySpan);

            DrawingGroup Render()
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) chart.OnRender(dc);
                return visual.Drawing;
            }

            IEnumerable<string> Labels(Drawing drawing)
            {
                if (drawing is GlyphRunDrawing glyph) yield return new string(glyph.GlyphRun.Characters.ToArray());
                else if (drawing is DrawingGroup group)
                    foreach (string label in group.Children.SelectMany(Labels)) yield return label;
            }

            chart.SetPoints(new List<Pt> { new Pt { Time = date, Value = current.Value }, current }, 0, 1);
            Render();
            check(chart._xy.Count == 2 && chart._xy[0].X < chart._xy[1].X && chart._xy[0].Y == chart._xy[1].Y,
                "two unchanged scans at different times draw a flat line");
            chart.SetPoints(new List<Pt> { older, current }, 0, 1);
            var single = Render();
            check(chart.VisibleDay == date && chart._shown.SequenceEqual(new[] { 1 }) && chart._fromLabel.IsEmpty && !chart._toLabel.IsEmpty &&
                single.Children.OfType<GeometryDrawing>().All(drawing => !(drawing.Geometry is StreamGeometry)),
                "Day excludes the previous date and draws a lone scan as a dot with no line");
            var ticks = Labels(single).ToList();
            check(new[] { "00:00", "03:00", "06:00", "09:00", "12:00", "15:00", "18:00", "21:00", "23:59" }.All(ticks.Contains),
                "Day labels midnight, the three-hour marks and 23:59 (" + string.Join(", ", ticks) + ")");

            var midnight = new Pt { Time = date, Value = 550L << 30 };
            var shortlyBefore = new Pt { Time = date.AddMinutes(74), Value = 575L << 30 };
            chart.SetPoints(new List<Pt> { older, midnight, shortlyBefore, current }, 1, 3);
            var sameDay = Render();
            check(chart._shown.SequenceEqual(new[] { 1, 2, 3 }) && chart._xy[0].X == chart._plot.Left &&
                Math.Abs((chart._xy[2].X - chart._plot.Left) / chart._plot.Width - 78.0 / 1440) < 0.000001 &&
                Math.Abs((chart._xy[2].X - chart._xy[1].X) / chart._plot.Width - 4.0 / 1440) < 0.000001 &&
                sameDay.Children.OfType<GeometryDrawing>().Any(drawing => drawing.Geometry is StreamGeometry) && !chart._fromLabel.IsEmpty,
                "Midnight is included and the line connects only scans at their actual clock times");
        }

        internal static void CheckPointerSelection(Action<bool, string> check)
        {
            var chart = new TideChart();
            var day = new DateTime(2026, 1, 1);
            chart.SetPoints(Enumerable.Range(0, 4).Select(i => new Pt { Time = day.AddDays(i) }).ToList(), 0, 3);
            chart._plot = new Rect(0, 0, 200, 100);
            chart._shown.AddRange(new[] { 0, 1, 2, 3 });
            chart._xy.AddRange(new[] { new Point(20, 70), new Point(70, 65), new Point(120, 35), new Point(170, 30) });
            var dot = new Point(70, 65);
            var emptySpace = new Point(70, 20);
            int picked = -1;
            chart.PointPicked += (index, _) => picked = index;

            check(!chart.Focusable && !chart.BeginPointPress(emptySpace, false) && !chart.FinishPointPress(emptySpace, false) && picked == -1,
                "Empty chart space aligned with a scan neither picks it nor focuses the whole chart");
            chart.BeginPointPress(emptySpace, false);
            check(!chart.FinishPointPress(dot, false) && picked == -1,
                "Dragging from empty chart space onto a scan does not pick it");
            chart.BeginPointPress(dot, false);
            chart.CancelPointPressIfMoved(emptySpace);
            check(!chart.FinishPointPress(dot, false) && picked == -1,
                "Dragging away from a scan and back is not a click");
            check(chart.BeginPointPress(dot, false) && chart.FinishPointPress(new Point(70.25, 65.25), false) && picked == 1,
                "Pressing and releasing near the same scan picks it");

            chart._fromLabel = new Rect(25, 5, 30, 14);
            chart._dragTo = true;
            chart._dragPreview = 3;
            check(chart.EndpointAt(new Point(30, 10)) == 0 && chart.EndpointAt(new Point(170, 30)) == 3 && chart.DragPoint(120) == 2,
                "Endpoint labels and markers remain interactive, and dragging To snaps to another scan");
        }
    }
}
