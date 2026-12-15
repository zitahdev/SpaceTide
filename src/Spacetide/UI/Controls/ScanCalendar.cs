using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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
        DateTime[] _days;
        DateTime? _day;           // the day whose scans are listed
        int _from = -1, _to = -1;
        bool _pickingTo;
        DateNavigator _navigator;
        readonly TextBlock _dayTitle;
        readonly StackPanel _dayList = new StackPanel();

        public ScanCalendar()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(286) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33) });
            g.ColumnDefinitions.Add(new ColumnDefinition());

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
            _days = null;
        }

        /// <summary>Mark the comparison range while keeping the current month in view during a pick.</summary>
        public void SetSelection(int from, int to, bool pickingTo, bool center)
        {
            _from = from;
            _to = to;
            _pickingTo = pickingTo;
            if (center && DateOf(pickingTo ? to : from) is DateTime day) _day = day;

            // Only build the tiles and the navigation index if the user opens scan history.
            if (_navigator == null)
            {
                _navigator = new DateNavigator { VerticalAlignment = VerticalAlignment.Top };
                _navigator.DayPicked += PickDay;
                ((Grid)Child).Children.Add(_navigator);
            }
            _days ??= _byDay.Keys.OrderBy(d => d).ToArray();
            _navigator.ShowHistory(_byDay, _days, _day, DateOf(from), DateOf(to), center);
            ShowDay();
        }

        DateTime? DateOf(int index) => index >= 0 && index < _scans.Count ? _scans[index].Time.Date : (DateTime?)null;

        void PickDay(DateTime day)
        {
            _day = day;
            var list = _byDay[day];
            if (list.Count == 1 && CanPick(list[0])) Picked?.Invoke(list[0]);
            else SetSelection(_from, _to, _pickingTo, center: false);
        }

        bool CanPick(int index) => !_pickingTo || index > _from;

        void ShowDay()
        {
            _dayList.Children.Clear();
            if (_day == null || !_byDay.TryGetValue(_day.Value, out var list))
            {
                _dayTitle.Text = _scans.Count == 0 ? Words.Get("No earlier scans yet") : Words.Get("Pick a marked day");
                var hint = V.Text(_scans.Count == 0 ? Words.Get("Scans show up here from the next one on.") :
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
