using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Spacetide.UI
{
    /// <summary>Remembered widths, stored as "key:width,key:width" per table.</summary>
    internal static class ColumnFit
    {
        internal const double MinimumWidth = 24, MaximumWidth = 65535;

        public static Dictionary<string, double> Load(string list)
        {
            var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (!Settings.Current.ColumnWidths.TryGetValue(list, out string text)) return d;
            foreach (string part in text.Split(','))
            {
                int colon = part.IndexOf(':');
                if (colon > 0 && double.TryParse(part.Substring(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                    v >= MinimumWidth && v <= MaximumWidth)
                    d[part.Substring(0, colon)] = v;
            }
            return d;
        }

        public static void Save(string list, IDictionary<string, double> widths)
        {
            var sb = new StringBuilder();
            foreach (var kv in widths)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(kv.Key).Append(':').Append(Math.Round(kv.Value).ToString(CultureInfo.InvariantCulture));
            }
            if (sb.Length == 0) Settings.Current.ColumnWidths.Remove(list);
            else Settings.Current.ColumnWidths[list] = sb.ToString();
            Settings.Current.Save();
        }
    }

    /// <summary>Fits each table column to its content or remembered width and lets the table scroll sideways.</summary>
    public sealed class GridColumns
    {
        public static readonly DependencyProperty GripWidthProperty = DependencyProperty.RegisterAttached(
            "GripWidth", typeof(double), typeof(GridColumns), new PropertyMetadata(10d));
        public static double GetGripWidth(DependencyObject list) => (double)list.GetValue(GripWidthProperty);

        static readonly Typeface Regular = new Typeface("Segoe UI");
        static readonly Typeface SemiBoldFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        sealed class Column
        {
            public string Key;
            public double DefaultWidth, AutomaticWidth, Min, Max, Pad;
            public Func<IEnumerable<string>> Texts;
            public Func<double> ExtraPad;
            public bool SemiBold;
        }

        readonly ListView _list;
        readonly GridViewColumnCollection _order;
        readonly string _name;
        readonly Dictionary<GridViewColumn, Column> _columns = new Dictionary<GridViewColumn, Column>();
        readonly Dictionary<string, double> _user;
        GridViewColumn _dragged;
        double _startWidth;
        bool _fitting;

        public GridColumns(ListView list, string name)
        {
            _list = list;
            _order = ((GridView)list.View).Columns;
            _name = name;
            _user = ColumnFit.Load(name);
            list.SetResourceReference(GripWidthProperty, "Divider." + name);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            list.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnDragStarted), true);
            list.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnDragCompleted), true);
        }

        /// <param name="pad">Room the cell needs besides its text, such as an icon before it.</param>
        public GridColumns Add(GridViewColumn column, string key, double min = 40, double max = 400,
            Func<IEnumerable<string>> texts = null, bool semiBold = false, double pad = 22, Func<double> extraPad = null)
        {
            double width = double.IsNaN(column.Width) ? min : Math.Max(min, column.Width);
            _columns.Add(column, new Column
            {
                Key = key, DefaultWidth = width, AutomaticWidth = width, Min = min, Max = max,
                Texts = texts, SemiBold = semiBold, Pad = pad, ExtraPad = extraPad,
            });
            column.Width = _user.TryGetValue(key, out double saved) ? saved : width;
            ((INotifyPropertyChanged)column).PropertyChanged += OnWidthChanged;
            return this;
        }

        public void Detach()
        {
            _list.RemoveHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnDragStarted));
            _list.RemoveHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnDragCompleted));
            foreach (INotifyPropertyChanged column in _columns.Keys) column.PropertyChanged -= OnWidthChanged;
            _columns.Clear();
            _dragged = null;
        }

        /// <summary>Update automatic widths from the headings and a sample of up to 150 rows.</summary>
        public void ContentChanged()
        {
            double ppd = VisualTreeHelper.GetDpi(_list).PixelsPerDip;
            var measured = new HashSet<string>(StringComparer.Ordinal);
            _fitting = true;
            try
            {
                foreach (var header in _order)
                {
                    if (!_columns.TryGetValue(header, out var c)) continue;
                    c.AutomaticWidth = Measure(header, c, ppd, measured);
                    if (header == _dragged) continue;
                    double width = _user.TryGetValue(c.Key, out double saved) ? saved : c.AutomaticWidth;
                    if (Math.Abs(header.Width - width) > 0.5) header.Width = width;
                }
            }
            finally { _fitting = false; }
        }

        static double Measure(GridViewColumn header, Column c, double ppd, HashSet<string> measured)
        {
            string title = header.Header as string;
            double heading = string.IsNullOrEmpty(title) ? 0 : TextWidth(title, SemiBoldFace, 11.5, ppd) + 18;
            if (c.Texts == null) return Math.Max(c.DefaultWidth, Math.Ceiling(heading));

            measured.Clear();
            double inset = c.Pad + (c.ExtraPad?.Invoke() ?? 0);
            double widest = 0;
            int seen = 0;
            foreach (string text in c.Texts())
            {
                if (++seen > 150) break;
                if (string.IsNullOrEmpty(text) || !measured.Add(text)) continue;
                widest = Math.Max(widest, TextWidth(text, c.SemiBold ? SemiBoldFace : Regular, 13, ppd));
                if (widest + inset >= c.Max) break;
            }
            double content = widest > 0 ? Math.Min(c.Max, widest + inset) : 0;
            return Math.Max(c.Min, Math.Ceiling(Math.Max(heading, content)));
        }

        static double TextWidth(string text, Typeface face, double size, double ppd) =>
            new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Brushes.White, ppd).Width;

        /// <summary>Forget all manual widths. The caller saves the settings and updates the content.</summary>
        public void ForgetWidths()
        {
            _user.Clear();
            Settings.Current.ColumnWidths.Remove(_name);
        }

        static GridViewColumn DragColumn(RoutedEventArgs e) =>
            e.OriginalSource is Thumb thumb && thumb.TemplatedParent is GridViewColumnHeader header ? header.Column : null;

        void OnDragStarted(object sender, DragStartedEventArgs e)
        {
            var header = DragColumn(e);
            if (header == null || !_columns.ContainsKey(header)) return;
            _dragged = header;
            _startWidth = header.Width;
        }

        void OnDragCompleted(object sender, DragCompletedEventArgs e)
        {
            var header = DragColumn(e);
            if (header == null || header != _dragged) return;
            var c = _columns[header];
            if (e.Canceled)
            {
                _fitting = true;
                try { header.Width = _user.ContainsKey(c.Key) ? _startWidth : c.AutomaticWidth; }
                finally { _fitting = false; }
            }
            else if (header.Width != _startWidth) RememberWidth(c, header.Width);
            _dragged = null;
        }

        void OnWidthChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_fitting || e.PropertyName != nameof(GridViewColumn.Width) ||
                !(sender is GridViewColumn header) || !_columns.TryGetValue(header, out var c)) return;
            _fitting = true;
            try
            {
                if (double.IsNaN(header.Width))
                {
                    header.Width = c.AutomaticWidth;
                    if (_user.Remove(c.Key)) ColumnFit.Save(_name, _user);
                }
                else
                {
                    header.Width = Math.Min(ColumnFit.MaximumWidth, Math.Max(ColumnFit.MinimumWidth, header.Width));
                    if (header != _dragged) RememberWidth(c, header.Width);
                }
            }
            finally { _fitting = false; }
        }

        void RememberWidth(Column c, double width)
        {
            _user[c.Key] = width;
            ColumnFit.Save(_name, _user);
        }
    }
}
