using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Calendar = System.Windows.Controls.Calendar;

namespace Spacetide.UI.Controls
{
    /// <summary>The same calendar for editable dates and saved scans. Browsing never commits a date.</summary>
    public partial class DateNavigator : UserControl
    {
        enum Level { Days, Months, Years }

        readonly Button[] _tiles = new Button[42];
        readonly DateTimeFormatInfo _format = CultureInfo.CurrentCulture.DateTimeFormat;
        DatePicker _picker;
        Dictionary<DateTime, List<int>> _scans;
        DateTime[] _scanDays;
        DateTime? _selected, _from, _to;
        Button _focusTile;
        DateTime _month;
        Level _level;

        internal event Action<DateTime> DayPicked;

        public DateNavigator()
        {
            InitializeComponent();
            for (int i = 0; i < 7; i++)
            {
                var day = (DayOfWeek)(((int)_format.FirstDayOfWeek + i) % 7);
                Week.Children.Add(new TextBlock
                {
                    Text = _format.GetAbbreviatedDayName(day), Style = (Style)FindResource("Caption"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                });
            }
            var style = (Style)FindResource("Tile");
            for (int i = 0; i < _tiles.Length; i++)
            {
                var tile = new Button { Style = style };
                tile.Click += ChooseTile;
                Tiles.Children.Add(tile);
                _tiles[i] = tile;
            }
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (TemplatedParent is not Calendar calendar || calendar.Parent is not Popup popup ||
                popup.PlacementTarget is not DatePicker picker) return;

            _picker = picker;
            _selected = picker.SelectedDate;
            Actions.Visibility = Visibility.Visible;
            Clear.IsEnabled = _selected.HasValue;
            Today.IsEnabled = Allowed(DateTime.Today);
            TodayLabel.Text = DateTime.Today.ToString("MMM d, yyyy");
            Show(_selected ?? picker.DisplayDate, Level.Days);
            // Let the popup finish opening before giving its date the keyboard.
            Dispatcher.InvokeAsync(() =>
            {
                if (IsVisible && picker.IsDropDownOpen && _level == Level.Days) _focusTile?.Focus();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }

        // A null index means any day can be picked. An empty index means there are no saved scans.
        internal void ShowHistory(Dictionary<DateTime, List<int>> scans, DateTime[] days, DateTime? selected,
            DateTime? from, DateTime? to, bool center)
        {
            bool reset = _scanDays != days || center;
            _scans = scans;
            _scanDays = days;
            _selected = selected;
            _from = from;
            _to = to;
            Show(reset ? selected ?? DateTime.Today : _month, Level.Days);
        }

        bool Allowed(DateTime date) => _scans != null ? _scans.ContainsKey(date) :
            !(_picker.DisplayDateStart > date || _picker.DisplayDateEnd < date || _picker.BlackoutDates.Contains(date));

        // First available date at or after this date, or the last strictly before it.
        DateTime? Available(DateTime start, bool earlier = false)
        {
            if (_scanDays == null)
            {
                if (earlier && start == DateTime.MinValue) return null;
                var date = earlier ? start.AddDays(-1) : start;
                return _picker.DisplayDateStart > date || _picker.DisplayDateEnd < date ? null : date;
            }
            int index = Array.BinarySearch(_scanDays, start);
            if (index < 0) index = ~index;
            if (earlier) index--;
            return index >= 0 && index < _scanDays.Length ? _scanDays[index] : (DateTime?)null;
        }

        bool HasDates(DateTime start, bool wholeYear)
        {
            var first = _picker?.DisplayDateStart > start ? _picker.DisplayDateStart.Value : start;
            return Available(first) is DateTime d && d.Year == start.Year && (wholeYear || d.Month == start.Month);
        }

        int FirstYear => (_month.Year - 1) / 12 * 12 + 1;

        DateTime? Adjacent(int direction)
        {
            int span = _level == Level.Days ? 1 : _level == Level.Months ? 12 : 144;
            var start = _level == Level.Days ? _month : new DateTime(_level == Level.Years ? FirstYear : _month.Year, 1, 1);
            if (direction > 0 && (9999 - start.Year) * 12 + 12 - start.Month < span) return null;
            var next = direction < 0 ? Available(start, earlier: true) : Available(start.AddMonths(span));
            if (!next.HasValue || _scanDays != null || _level == Level.Days) return next;

            // Preserve the month when paging years, including the final partial page.
            int year = Math.Min(9999, _month.Year + direction * (span / 12));
            var month = new DateTime(year, _month.Month, 1);
            return HasDates(month, false) ? month : next;
        }

        void Show(DateTime date, Level level, bool focus = false)
        {
            _month = new DateTime(date.Year, date.Month, 1);
            _level = level;
            bool days = level == Level.Days, years = level == Level.Years;
            Month.Content = _format.GetMonthName(date.Month);
            Year.Content = date.Year.ToString("0000");
            Month.Tag = level == Level.Months ? "Open" : null;
            Year.Tag = years ? "Open" : null;
            string period = days ? "month" : years ? "12 years" : "year";
            Previous.ToolTip = "Previous " + period;
            Next.ToolTip = "Next " + period;
            AutomationProperties.SetName(Previous, (string)Previous.ToolTip);
            AutomationProperties.SetName(Next, (string)Next.ToolTip);
            Previous.IsEnabled = Adjacent(-1).HasValue;
            Next.IsEnabled = Adjacent(1).HasValue;
            Week.Visibility = days ? Visibility.Visible : Visibility.Collapsed;
            Jump.Visibility = years ? Visibility.Visible : Visibility.Collapsed;
            if (years)
            {
                YearNumber.Text = (string)Year.Content;
                YearNumber.SelectAll();
            }
            Tiles.Columns = days ? 7 : 3;
            Tiles.Rows = days ? 6 : 4;
            int lead = ((int)_month.DayOfWeek - (int)_format.FirstDayOfWeek + 7) % 7;
            var today = DateTime.Today;
            _focusTile = null;
            for (int i = 0; i < _tiles.Length; i++)
            {
                var tile = _tiles[i];
                if (!days && i >= 12)
                {
                    tile.Visibility = Visibility.Collapsed;
                    continue;
                }
                long ticks = _month.Ticks + (i - lead) * TimeSpan.TicksPerDay;
                if (days ? ticks < 0 || ticks > DateTime.MaxValue.Ticks : years && FirstYear + i > 9999)
                {
                    tile.Visibility = Visibility.Hidden;
                    continue;
                }
                var value = days ? new DateTime(ticks) : years ? new DateTime(FirstYear + i, 1, 1) : new DateTime(date.Year, i + 1, 1);
                bool current = years ? value.Year == date.Year : value.Month == date.Month;
                bool selected = days ? value == _selected : current;
                bool marked = days && (value == _from || value == _to);
                bool enabled = days ? Allowed(value) : HasDates(value, years);
                bool saved = days && enabled && _scans != null;
                string label = days ? value.Day.ToString() : years ? value.Year.ToString("0000") : _format.GetAbbreviatedMonthName(i + 1);
                string name = days ? value.ToLongDateString() : years ? label : _format.GetMonthName(i + 1) + " " + date.Year;
                if (saved)
                {
                    int count = _scans[value].Count;
                    name += count == 1 ? ", 1 scan" : $", {count:N0} scans";
                    if (value == _from) name += ", From";
                    if (value == _to) name += ", To";
                }
                if (days && value == today) name += ", today";
                if (selected && enabled) name += ", selected";
                tile.Visibility = Visibility.Visible;
                tile.IsEnabled = enabled;
                tile.Tag = value;
                tile.Content = label;
                tile.ToolTip = saved ? name : null;
                AutomationProperties.SetName(tile, name);
                tile.FontWeight = selected || saved || !days ? FontWeights.SemiBold : FontWeights.Normal;
                tile.Opacity = !enabled ? 0.52 : days && !current && !selected && !saved ? 0.65 : 1;
                tile.Background = selected && enabled ? Theme.Live("ButtonFill") : saved ? Theme.Live("AccentSoft")
                    : !days && enabled ? Theme.Live("HoverOverlay") : Brushes.Transparent;
                tile.Foreground = Theme.Live(selected && enabled ? "ButtonInk" : !days || current || saved ? "Text" : "Muted");
                tile.BorderBrush = marked ? Theme.Live("Accent") : days && value == today
                    ? Theme.Live(_picker != null ? "Accent" : "FieldLine") : Brushes.Transparent;
                if (enabled && (_focusTile == null || current && (selected || value == date))) _focusTile = tile;
            }
            if (focus)
            {
                if (years) YearNumber.Focus();
                else _focusTile?.Focus();
            }
        }

        void Step(object sender, RoutedEventArgs e)
        {
            if (Adjacent(sender == Previous ? -1 : 1) is DateTime d) Show(d, _level);
        }

        void ChooseMonth(object sender, RoutedEventArgs e) => Show(_month, _level == Level.Months ? Level.Days : Level.Months, true);
        void ChooseYear(object sender, RoutedEventArgs e) => Show(_month, _level == Level.Years ? Level.Days : Level.Years, true);

        void YearEdited(object sender, TextChangedEventArgs e)
        {
            bool valid = int.TryParse(YearNumber.Text, NumberStyles.None, CultureInfo.CurrentCulture, out int year) && year >= 1 && year <= 9999;
            Go.IsEnabled = valid && HasDates(new DateTime(year, 1, 1), true);
            Go.ToolTip = Go.IsEnabled ? null : !valid ? Words.Get("Enter a year from 1 to 9999.") :
                _scans != null ? Words.Get("No saved scans in this year.") : Words.Get("This year is outside the date range.");
        }

        void JumpToYear(object sender, RoutedEventArgs e)
        {
            if (Go.IsEnabled) ShowYear(int.Parse(YearNumber.Text));
        }

        void ShowYear(int year)
        {
            var month = new DateTime(year, _month.Month, 1);
            if (!HasDates(month, false)) month = Available(new DateTime(year, 1, 1)) ?? month;
            Show(month, Level.Months, true);
        }

        void ChooseTile(object sender, RoutedEventArgs e)
        {
            var date = (DateTime)((Button)sender).Tag;
            if (_level == Level.Years) ShowYear(date.Year);
            else if (_level == Level.Months) Show(date, Level.Days, true);
            else if (_picker != null) Commit(date);
            else DayPicked?.Invoke(date);
        }

        void PickToday(object sender, RoutedEventArgs e) => Commit(DateTime.Today);
        void ClearDate(object sender, RoutedEventArgs e) => Commit(null);

        void Commit(DateTime? date)
        {
            _picker.SetCurrentValue(DatePicker.SelectedDateProperty, date);
            _picker.IsDropDownOpen = false;
            _picker.Focus();
        }

        void Navigate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _picker != null)
            {
                _picker.IsDropDownOpen = false;
                _picker.Focus();
            }
            else if (e.Key == Key.Enter && e.OriginalSource == YearNumber) JumpToYear(sender, e);
            else if (e.Key == Key.PageUp || e.Key == Key.PageDown)
            {
                if (Adjacent(e.Key == Key.PageUp ? -1 : 1) is DateTime page) Show(page, _level, true);
            }
            else if (e.OriginalSource is Button cell && cell.Tag is DateTime date)
            {
                int offset = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -Tiles.Columns, Key.Down => Tiles.Columns, _ => 0 };
                if (offset == 0) return;
                FocusOffset(cell, date, offset);
            }
            else return;
            e.Handled = true;
        }

        void FocusOffset(Button cell, DateTime date, int offset)
        {
            if (_level == Level.Days && _picker != null)
            {
                long ticks = date.Ticks + offset * TimeSpan.TicksPerDay;
                if (ticks < 0 || ticks > DateTime.MaxValue.Ticks) return;
                var target = new DateTime(ticks);
                if (!Allowed(target)) return;
                if (target.Month != _month.Month) Show(target, Level.Days);
                foreach (var tile in _tiles)
                    if (tile.IsVisible && Equals(tile.Tag, target)) { tile.Focus(); break; }
                return;
            }
            int direction = Math.Sign(offset);
            int count = Tiles.Rows * Tiles.Columns;
            for (int i = Array.IndexOf(_tiles, cell) + offset; i >= 0 && i < count; i += direction)
                if (_tiles[i].IsVisible && _tiles[i].IsEnabled) { _tiles[i].Focus(); return; }
            if (Adjacent(direction) is DateTime page) Show(page, _level, true);
        }
    }
}
