using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// A month calendar and the selected day's scan times. Both endpoints are marked and the caller chooses
    /// which one a pick updates.
    /// </summary>
    public sealed class ScanCalendar : Border
    {
        public sealed class Scan
        {
            public DateTime Time;
            public long Bytes;
        }

        /// <summary>A scan was picked (its index in the list given to <see cref="SetScans"/>).</summary>
        public event Action<int> Picked;
        public event Action<int> DeleteRequested;

        List<Scan> _scans = new List<Scan>();
        readonly Dictionary<DateTime, List<int>> _byDay = new Dictionary<DateTime, List<int>>();
        DateTime _month;          // first day of the month on show
        DateTime? _day;           // the day whose scans are listed
        int _from = -1, _to = -1;
        bool _pickingTo;
        readonly TextBlock _title;
        readonly Button _prev, _next;
        readonly UniformGrid _days = new UniformGrid { Columns = 7, Rows = 6 };
        readonly UniformGrid _weekdays = new UniformGrid { Columns = 7, Rows = 1, Margin = V.Space(top: 10, bottom: 4) };
        readonly TextBlock _dayTitle;
        readonly StackPanel _dayList = new StackPanel();
        readonly DayOfWeek _firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

        public ScanCalendar()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(286) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33) });
            g.ColumnDefinitions.Add(new ColumnDefinition());

            // ---- the month
            var month = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _prev = Arrow("IcArrowLeft", "Earlier month with scans", -1);
            head.Children.Add(_prev);
            _title = V.Text("", weight: FontWeights.SemiBold, size: 14);
            _title.HorizontalAlignment = HorizontalAlignment.Center;
            _title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_title, 1);
            head.Children.Add(_title);
            _next = Arrow("IcArrowRight", "Later month with scans", +1);
            Grid.SetColumn(_next, 2);
            head.Children.Add(_next);
            month.Children.Add(head);
            for (int i = 0; i < 7; i++)
            {
                var d = (DayOfWeek)(((int)_firstDay + i) % 7);
                var t = V.Text(CultureInfo.CurrentCulture.DateTimeFormat.GetShortestDayName(d), "Caption");
                t.HorizontalAlignment = HorizontalAlignment.Center;
                _weekdays.Children.Add(t);
            }
            month.Children.Add(_weekdays);
            month.Children.Add(_days);
            g.Children.Add(month);

            // ---- the scans of the day
            var divider = new Border { Width = 1, Background = V.Res("BorderBrush"), HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetColumn(divider, 1);
            g.Children.Add(divider);
            var right = new StackPanel { Width = 276 };
            _dayTitle = V.Text("", weight: FontWeights.SemiBold, size: 14);
            _dayTitle.Margin = V.Space(top: 4, bottom: 10);
            right.Children.Add(_dayTitle);
            right.Children.Add(new ScrollViewer { Content = _dayList, MaxHeight = 236, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            Child = g;
        }

        Button Arrow(string icon, string tip, int dir)
        {
            var b = new Button { Style = V.StyleOf("IconButton"), ToolTip = tip, Content = V.Icon(icon, 13, V.Res("Text2")) };
            b.Click += (s, e) =>
            {
                var m = Step(dir);
                if (m.HasValue) ShowMonth(m.Value);
            };
            return b;
        }

        /// <summary>The saved scans, oldest first, as on the chart.</summary>
        public void SetScans(IList<Scan> scans)
        {
            _scans = scans.ToList();
            _byDay.Clear();
            for (int i = 0; i < _scans.Count; i++)
            {
                var d = _scans[i].Time.Date;
                if (!_byDay.TryGetValue(d, out var list)) _byDay[d] = list = new List<int>();
                list.Add(i);
            }
            _from = _to = -1;
            var show = _scans.Count > 0 ? _scans[_scans.Count - 1].Time.Date : DateTime.Today;
            _day = _byDay.ContainsKey(show) ? show : (DateTime?)null;
            // SetSelection draws the calendar when it is opened or when its visible range changes.
            _month = new DateTime(show.Year, show.Month, 1);
        }

        /// <summary>Mark the comparison range while keeping the current month in view during a pick.</summary>
        public void SetSelection(int from, int to, bool pickingTo, bool center)
        {
            _from = from;
            _to = to;
            _pickingTo = pickingTo;
            int active = pickingTo ? to : from;
            DateTime? day = DateOf(active);
            if (center && day.HasValue)
            {
                var d = day.Value;
                _day = d;
                ShowMonth(new DateTime(d.Year, d.Month, 1));
            }
            else ShowMonth(_month);
        }

        DateTime? DateOf(int index) => index >= 0 && index < _scans.Count ? _scans[index].Time.Date : (DateTime?)null;

        /// <summary>The nearest month before or after the one on show that has scans.</summary>
        DateTime? Step(int dir)
        {
            var months = _byDay.Keys.Select(d => new DateTime(d.Year, d.Month, 1)).Distinct().OrderBy(d => d).ToList();
            return dir < 0 ? months.Where(m => m < _month).Select(m => (DateTime?)m).LastOrDefault()
                           : months.Where(m => m > _month).Select(m => (DateTime?)m).FirstOrDefault();
        }

        void ShowMonth(DateTime month)
        {
            _month = month;
            _title.Text = month.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
            _prev.IsEnabled = Step(-1).HasValue;
            _next.IsEnabled = Step(+1).HasValue;   // (dimmed by the button's own style, as every button that cannot be used)
            _days.Children.Clear();
            int lead = ((int)month.DayOfWeek - (int)_firstDay + 7) % 7;
            var start = month.AddDays(-lead);
            var fromDay = DateOf(_from);
            var toDay = DateOf(_to);
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                _days.Children.Add(DayCell(d, d.Month == month.Month, _byDay.TryGetValue(d, out var list) ? list.Count : 0,
                    d == fromDay || d == toDay, d == _day));
            }
            ShowDay();
        }

        FrameworkElement DayCell(DateTime d, bool inMonth, int scans, bool picked, bool listed)
        {
            var cell = new LayoutBorder(8)
            {
                Height = 34,
                Margin = new Thickness(2),
                BorderThickness = new Thickness(1.5),
                BorderBrush = picked ? V.Res("Accent") : listed ? V.Res("BorderBrush") : Brushes.Transparent,
                Background = scans > 0 ? V.Res("AccentSoft") : Brushes.Transparent,
                Cursor = scans > 0 ? Cursors.Hand : null,
                ToolTip = scans > 0 ? (scans == 1 ? "1 scan" : scans + " scans") + " on " + d.ToString("ddd, MMM d yyyy", CultureInfo.CurrentCulture) : null,
            };
            var num = V.Text(d.Day.ToString(CultureInfo.CurrentCulture), size: 12.5,
                brush: scans > 0 ? V.Res("Text") : V.Res(inMonth ? "Text2" : "Muted"),
                weight: scans > 0 ? FontWeights.SemiBold : FontWeights.Normal);
            num.HorizontalAlignment = HorizontalAlignment.Center;
            num.VerticalAlignment = VerticalAlignment.Center;
            if (!inMonth) num.Opacity = 0.45;
            if (d == DateTime.Today) num.TextDecorations = TextDecorations.Underline;
            cell.Child = num;
            if (scans > 0)
            {
                cell.MouseEnter += (s, e) => { if (!picked) cell.BorderBrush = V.Res("AccentHover"); };
                cell.MouseLeave += (s, e) => cell.BorderBrush = picked ? V.Res("Accent") : d == _day ? V.Res("BorderBrush") : Brushes.Transparent;
                cell.MouseLeftButtonUp += (s, e) =>
                {
                    _day = d;
                    var list = _byDay[d];
                    if (list.Count == 1 && CanPick(list[0])) Picked?.Invoke(list[0]);
                    else ShowMonth(_month);
                };
            }
            return cell;
        }

        bool CanPick(int index) => !_pickingTo || index > _from;

        void ShowDay()
        {
            _dayList.Children.Clear();
            if (_day == null || !_byDay.TryGetValue(_day.Value, out var list))
            {
                _dayTitle.Text = _scans.Count == 0 ? "No earlier scans yet" : "Pick a marked day";
                var hint = V.Text(_scans.Count == 0 ? "Scans show up here from the next one on." :
                    $"{_scans.Count:N0} scans from {_scans[0].Time.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)} to {_scans[_scans.Count - 1].Time.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}.", "Caption");
                hint.TextWrapping = TextWrapping.Wrap;
                _dayList.Children.Add(hint);
                return;
            }
            _dayTitle.Text = _day.Value.ToString("dddd, MMMM d, yyyy", CultureInfo.CurrentCulture);
            foreach (int i in list)
            {
                var s = _scans[i];
                string endpoint = i == _from ? "From" : i == _to ? "To" : "";
                bool selected = endpoint.Length > 0;
                bool active = i == (_pickingTo ? _to : _from);
                bool enabled = CanPick(i);
                var row = new LayoutBorder(8)
                {
                    Padding = V.Space(8, 2, 2, 2),
                    Margin = V.Space(bottom: 4),
                    Background = active ? V.Res("AccentSoft") : Brushes.Transparent,
                    BorderBrush = active ? V.Res("Accent") : V.Res("BorderBrush"),
                    BorderThickness = new Thickness(1),
                };
                int index = i;
                string deleteLabel = "Delete saved scan from " + s.Time.ToString("G", CultureInfo.CurrentCulture);
                var delete = new Button
                {
                    Style = V.StyleOf("IconButton"), Content = V.Icon("IcTrash", 14, V.Res("Text2")),
                    ToolTip = deleteLabel, Margin = V.Space(left: 4)
                };
                System.Windows.Automation.AutomationProperties.SetName(delete, deleteLabel);
                delete.Click += (o, e) => DeleteRequested?.Invoke(index);
                var rowContent = new DockPanel();
                DockPanel.SetDock(delete, Dock.Right);
                rowContent.Children.Add(delete);
                var g = new Grid
                {
                    Background = Brushes.Transparent,
                    Cursor = enabled ? Cursors.Hand : null,
                    Opacity = enabled || selected ? 1 : 0.55,
                };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(V.Icon(selected ? "IcCheck" : "IcClock", 13, selected ? V.Res("AccentHover") : V.Res("Text2")));
                var time = V.Text(s.Time.ToString("HH:mm:ss", CultureInfo.CurrentCulture), weight: FontWeights.SemiBold);
                time.Margin = V.Space(left: 8);
                time.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(time, 1);
                g.Children.Add(time);
                var role = V.Text(endpoint, brush: V.Res("AccentHover"));
                role.Margin = V.Space(right: 8);
                role.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(role, 2);
                g.Children.Add(role);
                var size = V.Text(Format.Bytes(s.Bytes), brush: V.Res("Text2"));
                size.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(size, 3);
                g.Children.Add(size);
                rowContent.Children.Add(g);
                row.Child = rowContent;
                if (enabled)
                {
                    g.MouseEnter += (o, e) => { if (!active) row.Background = V.Res("HoverOverlay"); };
                    g.MouseLeave += (o, e) => { if (!active) row.Background = Brushes.Transparent; };
                    g.MouseLeftButtonUp += (o, e) => Picked?.Invoke(index);
                }
                _dayList.Children.Add(row);
            }
        }
    }
}
