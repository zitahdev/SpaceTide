using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// The tide chart on the Growth page: every recorded scan as a point on a line of how much space was used, with
    /// the water under the line. Click a marker to select that endpoint, then a point to move it. Shift+click
    /// picks the ending scan directly. Either marker can also be dragged.
    ///
    /// It draws in one pass (no child elements), so thousands of scans cost a polyline and a few labels.
    /// </summary>
    public sealed partial class TideChart : FrameworkElement
    {
        public sealed class Pt
        {
            public DateTime Time;
            public long Value;
            public bool IsNow;
            public object Tag;
        }

        List<Pt> _all = new List<Pt>();
        readonly List<int> _shown = new List<int>();   // indices into _all inside the visible time range
        readonly List<Point> _xy = new List<Point>();  // screen position of each shown point
        internal static readonly TimeSpan DaySpan = TimeSpan.FromDays(1);
        TimeSpan? _span;                                // null = everything
        int _hover = -1;                                // index into _all
        Point _mouse;
        Rect _plot;
        DrawingGroup _dayTicks;
        (Rect Plot, Brush Ink, CultureInfo Culture, double Dpi) _dayTickStyle;
        Rect _fromLabel, _toLabel;
        bool _activeTo, _sweep;
        TranslateTransform _crest;
        bool _dragTo;
        Point _pressOrigin;
        int _pressedPoint = -1;
        int _dragPreview = -1;

        /// <summary>Index (into the points) of the scan compared from; -1 = none.</summary>
        public int From { get; private set; } = -1;
        /// <summary>Index of the scan compared to, initially the scan on screen.</summary>
        public int To { get; private set; } = -1;
        public string ValueName { get; set; } = "Used";

        /// <summary>A point was picked: (index, true when it became the "to" end).</summary>
        public event Action<int, bool> PointPicked;
        public event Action<bool> EndpointSelected;

        public TideChart()
        {
            Cursor = Cursors.Arrow;
            MinHeight = 150;
            ClipToBounds = true;
            IsVisibleChanged += (s, e) =>
            {
                _sweep = IsVisible;
                if (!IsVisible) StopSweep();
                else InvalidateVisual();
            };
        }

        public IReadOnlyList<Pt> Points => _all;

        public void SetPoints(List<Pt> pts, int from, int to)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            _pressedPoint = -1;
            _sweep = true;
            _all = pts ?? new List<Pt>();
            From = from;
            To = to;
            _hover = -1;
            _shown.Clear();
            _xy.Clear();
            InvalidateVisual();
        }

        public void SetSelection(int from, int to)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            From = from;
            To = to;
            InvalidateVisual();
        }

        public void SetActiveEndpoint(bool to)
        {
            if (_activeTo == to) return;
            _activeTo = to;
            InvalidateVisual();
        }

        internal bool CanPick(int index, bool to) => index >= 0 && index < _all.Count && From >= 0 &&
            (to ? index > From : index < To);

        internal void StepEndpoint(int direction)
        {
            int point = (_activeTo ? To : From) + direction;
            if (CanPick(point, _activeTo)) PointPicked?.Invoke(point, _activeTo);
        }

        /// <summary>Day shows a calendar date, longer spans look back from the current scan, and null shows all scans.</summary>
        public void SetSpan(TimeSpan? span)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            _pressedPoint = -1;
            _hover = -1;
            _shown.Clear();
            _xy.Clear();
            _sweep = true;
            _span = span;
            InvalidateVisual();
        }

        internal DateTime? VisibleDay => _span == DaySpan && _all.Count > 0 ? _all[_all.Count - 1].Time.Date : (DateTime?)null;

        DateTime VisibleStart => VisibleDay ?? (_span.HasValue ? _all[_all.Count - 1].Time - _span.Value : DateTime.MinValue);

        internal bool IsPointVisible(int index) => index >= 0 && index < _all.Count && _all[index].Time >= VisibleStart;

        protected override Size MeasureOverride(Size available) =>
            new Size(double.IsInfinity(available.Width) ? 600 : available.Width, double.IsInfinity(available.Height) ? 200 : Math.Min(available.Height, 220));

        // ------------------------------------------------------------------ drawing

        static readonly Typeface Face = new Typeface("Segoe UI");
        static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        FormattedText Txt(string s, double size, Brush b, bool semi = false) =>
            new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, semi ? Semi : Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        protected override void OnRender(DrawingContext dc)
        {
            StopSweep();
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // takes the mouse everywhere
            _shown.Clear();
            _xy.Clear();
            _fromLabel = _toLabel = Rect.Empty;
            if (_all.Count == 0 || w < 80 || h < 60) return;

            DateTime? day = VisibleDay;
            DateTime start = VisibleStart;
            int firstScan = 0, lastScan = _all.Count - 1;
            if (_span.HasValue)
            {
                while (firstScan < lastScan)
                {
                    int middle = (firstScan + lastScan) / 2;
                    if (_all[middle].Time < start) firstScan = middle + 1;
                    else lastScan = middle;
                }
            }
            for (int i = firstScan; i < _all.Count; i++) _shown.Add(i);
            DateTime t0 = day ?? (firstScan > 0 ? start : _all[0].Time);
            DateTime t1 = day?.AddTicks(TimeSpan.TicksPerDay - 1) ?? _all[_all.Count - 1].Time;
            bool onePoint = !day.HasValue && (t1 - t0).TotalSeconds < 60;
            if (onePoint) t0 = t1.AddMinutes(-30);

            long lo = long.MaxValue, hi = long.MinValue;
            foreach (int i in _shown)
            {
                lo = Math.Min(lo, _all[i].Value);
                hi = Math.Max(hi, _all[i].Value);
            }
            long range = Math.Max(hi - lo, Math.Max(hi / 50, 64L << 20));
            double vLo = Math.Max(0, lo - range * 0.25), vHi = hi + range * 0.2;

            var axisFt = Txt(Format.Bytes((long)vHi), 11, Theme.Muted);
            double left = Math.Max(44, axisFt.Width + 12);
            _plot = new Rect(left, 14, Math.Max(10, w - left - 14), Math.Max(10, h - 14 - 24));
            double seconds = Math.Max(1, (t1 - t0).TotalSeconds);
            double Y(long v) => _plot.Bottom - _plot.Height * (v - vLo) / Math.Max(1, vHi - vLo);

            // grid: three levels with their sizes
            var grid = new Pen(Theme.Line, 1);
            grid.Freeze();
            for (int k = 0; k <= 2; k++)
            {
                double v = vLo + (vHi - vLo) * k / 2;
                double y = Math.Round(_plot.Bottom - _plot.Height * k / 2) + 0.5;
                dc.DrawLine(grid, new Point(_plot.Left, y), new Point(_plot.Right, y));
                var ft = Txt(Format.Bytes((long)v), 11, Theme.Muted);
                dc.DrawText(ft, new Point(_plot.Left - ft.Width - 8, y - ft.Height / 2));
            }
            foreach (int i in _shown) _xy.Add(new Point(TimeX(_all[i].Time, t0, seconds), Y(_all[i].Value)));
            // Day uses clock time for both dots and labels, including when scans are close together.
            if (day.HasValue) DrawDayTicks(dc);
            else DrawHistoryTicks(dc, t0, t1, seconds, onePoint);

            if (_xy.Count > 1) DrawLineAndFill(dc);

            // tidemarks: the two scans being compared
            int from = _dragPreview >= 0 && !_dragTo ? _dragPreview : From;
            int to = _dragPreview >= 0 && _dragTo ? _dragPreview : To;
            if (from >= 0)
            {
                // two marks close together: their labels go on two lines so they do not run into each other
                int kf = _shown.IndexOf(from), kt = _shown.IndexOf(to);
                bool close = kf >= 0 && kt >= 0 && Math.Abs(_xy[kt].X - _xy[kf].X) < 60;
                // close together, "from" goes on the far side of its own line, so each word is next to its line
                bool activeTo = IsMouseCaptured ? _dragTo : _activeTo;
                _fromLabel = Mark(dc, from, "From", close ? 13 : 0, !activeTo, outside: close && _xy[kf].X < _xy[kt].X);
                _toLabel = Mark(dc, to, "To", 0, activeTo);
            }

            // dots, when there is room for them
            bool dots = _plot.Width / _xy.Count >= 7;
            for (int k = 0; k < _xy.Count; k++)
            {
                int i = _shown[k];
                bool chosen = i == from || i == to;
                if (!dots && !chosen && !_all[i].IsNow && i != _hover) continue;
                double r = chosen || i == _hover ? 5 : _all[i].IsNow ? 4.5 : 3;
                dc.DrawEllipse(_all[i].IsNow && !chosen ? Theme.Surface : Theme.Accent, new Pen(chosen ? Theme.Text : Theme.Accent, chosen ? 2 : 1.5), _xy[k], r, r);
            }

            if (_hover >= 0 && _dragPreview < 0) Tip(dc, _hover);
        }

        double TimeX(DateTime time, DateTime start, double seconds) =>
            _plot.Left + _plot.Width * Math.Max(0, Math.Min(1, (time - start).TotalSeconds / seconds));

        void DrawDayTicks(DrawingContext dc)
        {
            // Hover redraws the chart frequently, but day labels only change with the plot or theme.
            var style = (_plot, Theme.Muted, CultureInfo.CurrentCulture, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (_dayTicks == null || style != _dayTickStyle)
            {
                _dayTicks = new DrawingGroup();
                int labels = _plot.Width >= 440 ? 8 : _plot.Width >= 220 ? 4 : 2;
                double taken = double.MinValue;
                using (var ticks = _dayTicks.Open())
                {
                    for (int k = 0; k <= labels; k++)
                    {
                        var time = k == labels ? DaySpan - TimeSpan.FromMinutes(1) : TimeSpan.FromHours(k * (24 / labels));
                        var ft = Txt(time.ToString(@"hh\:mm", CultureInfo.InvariantCulture), 11, Theme.Muted);
                        double x = LabelX(_plot.Left + _plot.Width * k / labels, ft.Width);
                        if (x < taken + 10) continue;
                        taken = x + ft.Width;
                        ticks.DrawText(ft, new Point(x, _plot.Bottom + 6));
                    }
                }
                _dayTicks.Freeze();
                _dayTickStyle = style;
            }
            dc.DrawDrawing(_dayTicks);
        }

        double LabelX(double center, double width) => Math.Max(_plot.Left - 4, Math.Min(_plot.Right - width, center - width / 2));

        void DrawHistoryTicks(DrawingContext dc, DateTime t0, DateTime t1, double seconds, bool onePoint)
        {
            var raw = _xy.Select(p => p.X).ToArray();
            Spread(_xy, _plot.Left, _plot.Right);
            // where a time lies once the scans are spread: along the same stretch as the line it falls on
            double Along(DateTime t)
            {
                double r = TimeX(t, t0, seconds);
                if (raw.Length < 2 || r <= raw[0]) return _xy.Count > 0 ? Math.Min(r, _xy[0].X) : r;
                for (int k = 1; k < raw.Length; k++)
                    if (r <= raw[k])
                        return raw[k] - raw[k - 1] < 0.01 ? _xy[k].X : _xy[k - 1].X + (_xy[k].X - _xy[k - 1].X) * (r - raw[k - 1]) / (raw[k] - raw[k - 1]);
                return _xy[_xy.Count - 1].X;
            }

            double days = (t1 - t0).TotalDays;
            string fmt = days < 1.5 ? "HH:mm" : days < 7 ? "ddd HH:mm" : days < 300 ? "MMM d" : "MMM yyyy";
            int labels = Math.Max(2, Math.Min(6, (int)(_plot.Width / 120)));
            if (onePoint)
            {
                var ft1 = Txt(t1.ToString("MMM d, HH:mm", CultureInfo.CurrentCulture), 11, Theme.Muted);
                dc.DrawText(ft1, new Point(_plot.Right - ft1.Width, _plot.Bottom + 6));
                return;
            }
            string last = null;
            double taken = double.MinValue;
            for (int k = 0; k <= labels; k++)
            {
                var t = t0 + TimeSpan.FromSeconds((t1 - t0).TotalSeconds * k / labels);
                string label = t.ToString(fmt, CultureInfo.CurrentCulture);
                if (label == last) continue;   // two ticks on the same day say it once
                var ft = Txt(label, 11, Theme.Muted);
                double x = LabelX(Along(t), ft.Width);
                if (x < taken + 10) continue;     // squeezed together by the spread: the next one says it
                last = label;
                taken = x + ft.Width;
                dc.DrawText(ft, new Point(x, _plot.Bottom + 6));
            }
        }

        void DrawLineAndFill(DrawingContext dc)
        {
            var line = new StreamGeometry();
            var area = new StreamGeometry();
            using (var g = line.Open())
            using (var a = area.Open())
            {
                var first = _xy[0];
                a.BeginFigure(new Point(first.X, _plot.Bottom), true, true);
                g.BeginFigure(first, false, false);
                a.LineTo(first, false, false);
                for (int k = 1; k < _xy.Count; k++)
                {
                    g.LineTo(_xy[k], true, true);
                    a.LineTo(_xy[k], false, false);
                }
                a.LineTo(new Point(_xy[_xy.Count - 1].X, _plot.Bottom), false, false);
            }
            line.Freeze();
            area.Freeze();
            var c = Theme.AccentColor;
            var water = new LinearGradientBrush(Color.FromArgb(Theme.IsLight ? (byte)70 : (byte)90, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
            water.Freeze();
            dc.DrawGeometry(water, null, area);
            var pen = new Pen(Theme.Accent, 2) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, line);

            // One passing highlight on the actual observations. The chart itself never
            // moves. WPF animates only a brush, so long histories need no per-frame work.
            if (!_sweep || !IsVisible || !Settings.Current.Animations || !SystemParameters.ClientAreaAnimation ||
                App.Unattended || _xy.Count < 2) return;
            _sweep = false;
            var clear = Color.FromArgb(0, c.R, c.G, c.B);
            var crest = new LinearGradientBrush(clear, clear, 0);
            crest.GradientStops.Add(new GradientStop(Color.FromArgb(110, c.R, c.G, c.B), 0.46));
            crest.GradientStops.Add(new GradientStop(Theme.IsLight ? Colors.Teal : Colors.White, 0.52));
            crest.GradientStops.Add(new GradientStop(clear, 0.68));
            _crest = new TranslateTransform();
            crest.RelativeTransform = _crest;
            _crest.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1, 1, TimeSpan.FromSeconds(2.4))
                { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            dc.PushOpacity(0.16);
            dc.DrawGeometry(crest, null, area);
            dc.Pop();
            dc.DrawGeometry(null, new Pen(crest, 2.5) { LineJoin = PenLineJoin.Round }, line);
        }

        void StopSweep()
        {
            if (_crest == null) return;
            _crest.BeginAnimation(TranslateTransform.XProperty, null);
            _crest.X = 1;
            _crest = null;
        }

        /// <summary>Least room a scan gets on the chart.</summary>
        const double MinGap = 32;

        /// <summary>
        /// Scans close together in time - scan, clean up, scan again - would sit on one spot at the chart's scale, and
        /// what changed between them would be a vertical line hidden at the edge.  Every scan gets at least
        /// <see cref="MinGap"/> of room, taken from the stretches where scans are far apart; the rest keeps its time
        /// scale.
        /// </summary>
        static void Spread(List<Point> xy, double left, double right)
        {
            int n = xy.Count;
            if (n < 2) return;
            double gap = Math.Min(MinGap, (right - left) / (n - 1));
            var x = new double[n];
            for (int k = 0; k < n; k++) x[k] = xy[k].X;
            for (int k = 1; k < n; k++) x[k] = Math.Max(x[k], x[k - 1] + gap);
            x[n - 1] = Math.Min(x[n - 1], right);
            for (int k = n - 2; k >= 0; k--) x[k] = Math.Min(x[k], x[k + 1] - gap);
            if (x[0] < left - 0.5)   // cannot happen with the gap above, but never draw past the edge
                for (int k = 0; k < n; k++) x[k] = left + (right - left) * k / (n - 1);
            for (int k = 0; k < n; k++) xy[k] = new Point(x[k], xy[k].Y);
        }

        Rect Mark(DrawingContext dc, int index, string label, double down, bool active, bool outside = false)
        {
            int k = _shown.IndexOf(index);
            if (k < 0) return Rect.Empty;
            var p = _xy[k];
            Brush ink = active ? Theme.Accent : Theme.Text2;
            var dash = new Pen(ink, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
            dash.Freeze();
            dc.DrawLine(dash, new Point(Math.Round(p.X) + 0.5, _plot.Top - 4), new Point(Math.Round(p.X) + 0.5, _plot.Bottom));
            var ft = Txt(label, 10.5, ink, semi: true);
            double x = outside ? Math.Max(_plot.Left, p.X - 5 - ft.Width) : Math.Max(_plot.Left, Math.Min(_plot.Right - ft.Width - 8, p.X + 5));
            var origin = new Point(x, _plot.Top - 6 + down);
            dc.DrawText(ft, origin);
            return new Rect(origin, new Size(ft.Width, ft.Height));
        }

        void Tip(DrawingContext dc, int i)
        {
            var pt = _all[i];
            string when = pt.Time.ToString("ddd, MMM d yyyy, HH:mm", CultureInfo.CurrentCulture);
            if (pt.IsNow) when = "Current scan, " + when;
            string text = when + "   " + ValueName + " " + Format.Bytes(pt.Value);
            if (i > 0)
            {
                long d = pt.Value - _all[i - 1].Value;
                text += "   " + Format.SignedBytes(d) + " since the scan before";
            }
            var ft = Txt(text, 12, Theme.TipText);
            double bx = Math.Min(Math.Max(6, _mouse.X + 14), Math.Max(6, ActualWidth - ft.Width - 14));
            double by = Math.Max(4, _mouse.Y - ft.Height - 18);
            LayoutMetrics.DrawBox(dc, Theme.TipBack, new Rect(bx - 8, by - 5, ft.Width + 16, ft.Height + 10), 6);
            dc.DrawText(ft, new Point(bx, by));
        }

        // ------------------------------------------------------------------ mouse

        int Nearest(Point m)
        {
            const double radius = 14;
            if (_xy.Count == 0 || !_plot.Contains(m)) return -1;
            int best = -1;
            double bestDistance = radius * radius;
            // The points are laid out in time order. Only inspect points within reach of the pointer.
            int first = 0, last = _xy.Count;
            while (first < last)
            {
                int middle = (first + last) / 2;
                if (_xy[middle].X < m.X - radius) first = middle + 1;
                else last = middle;
            }
            for (int k = first; k < _xy.Count && _xy[k].X <= m.X + radius; k++)
            {
                double distance = (_xy[k] - m).LengthSquared;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = k;
                }
            }
            return best < 0 ? -1 : _shown[best];
        }

        int EndpointAt(Point mouse)
        {
            if (From < 0 || _xy.Count == 0) return -1;
            double Distance(int index)
            {
                int k = index - _shown[0];
                return k >= 0 && k < _xy.Count
                    ? (_xy[k] - mouse).LengthSquared : double.PositiveInfinity;
            }
            double from = Distance(From), to = Distance(To);
            if (Math.Min(from, to) <= 9 * 9) return from <= to ? From : To;
            if (_fromLabel.Contains(mouse)) return From;
            return _toLabel.Contains(mouse) ? To : -1;
        }

        int DragPoint(double x)
        {
            if (_xy.Count == 0 || (_dragPreview < 0 && Math.Abs(x - _pressOrigin.X) < SystemParameters.MinimumHorizontalDragDistance)) return -1;
            int offset = _shown[0];
            int first = _dragTo ? Math.Max(0, From + 1 - offset) : 0;
            int last = _dragTo ? _xy.Count - 1 : Math.Min(_xy.Count - 1, To - 1 - offset);
            if (first > last) return -1;
            while (first < last)
            {
                int middle = (first + last) / 2;
                if (x < (_xy[middle].X + _xy[middle + 1].X) / 2) last = middle;
                else first = middle + 1;
            }
            return offset + first;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouse = e.GetPosition(this);
            if (IsMouseCaptured)
            {
                int picked = DragPoint(_mouse.X);
                if (picked != _dragPreview)
                {
                    _dragPreview = picked;
                    InvalidateVisual();
                }
                return;
            }
            CancelPointPressIfMoved(_mouse);
            int n = Nearest(_mouse);
            Cursor = EndpointAt(_mouse) >= 0 ? Cursors.SizeWE : CanPick(n, PickTo) ? Cursors.Hand : Cursors.Arrow;
            if (n != _hover || n >= 0)
            {
                _hover = n;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            _pressedPoint = -1;
            if (_hover < 0) return;
            _hover = -1;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var mouse = e.GetPosition(this);
            int endpoint = EndpointAt(mouse);
            if (endpoint < 0)
            {
                if (BeginPointPress(mouse, PickTo)) e.Handled = true;
                return;
            }
            _pressedPoint = -1;
            if (!CaptureMouse()) return;
            _dragTo = endpoint == To;
            _pressOrigin = mouse;
            _hover = -1;
            Cursor = Cursors.SizeWE;
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _dragPreview = -1;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured)
            {
                int picked = DragPoint(e.GetPosition(this).X);
                ReleaseMouseCapture();
                EndpointSelected?.Invoke(_dragTo);
                // Comparing reads saved scans. Preview while dragging and compare only on release.
                if (picked >= 0 && picked != (_dragTo ? To : From)) PointPicked?.Invoke(picked, _dragTo);
                e.Handled = true;
                return;
            }
            if (FinishPointPress(e.GetPosition(this), PickTo)) e.Handled = true;
        }

        bool BeginPointPress(Point mouse, bool to)
        {
            _pressOrigin = mouse;
            int point = Nearest(mouse);
            _pressedPoint = CanPick(point, to) ? point : -1;
            return _pressedPoint >= 0;
        }

        void CancelPointPressIfMoved(Point mouse)
        {
            if (_pressedPoint >= 0 && (Math.Abs(mouse.X - _pressOrigin.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(mouse.Y - _pressOrigin.Y) >= SystemParameters.MinimumVerticalDragDistance)) _pressedPoint = -1;
        }

        bool FinishPointPress(Point mouse, bool to)
        {
            CancelPointPressIfMoved(mouse);
            int point = _pressedPoint;
            _pressedPoint = -1;
            if (!CanPick(point, to) || Nearest(mouse) != point) return false;
            PointPicked?.Invoke(point, to);
            return true;
        }

        bool PickTo => _activeTo || (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
    }
}
