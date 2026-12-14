using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Spacetide.UI.Controls
{
    /// <summary>Simple multi-segment donut with a caption in the middle.</summary>
    public sealed class DonutChart : FrameworkElement
    {
        public sealed class Slice
        {
            public double Value;
            public Color Color;
            public string Label;
        }

        readonly List<Slice> _slices = new List<Slice>();
        public string CenterTitle = "";
        public string CenterValue = "";

        public void SetSlices(IEnumerable<Slice> slices, string title, string value)
        {
            _slices.Clear();
            _slices.AddRange(slices);
            CenterTitle = title;
            CenterValue = value;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 10) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            double thick = size * 0.13;
            double r = size / 2 - thick / 2 - 2;
            double total = 0;
            foreach (var s in _slices) total += Math.Max(0, s.Value);
            var track = new Pen(Theme.Track, thick);
            dc.DrawEllipse(null, track, c, r, r);
            if (total > 0)
            {
                double a = 0;
                foreach (var s in _slices)
                {
                    double sweep = 360 * Math.Max(0, s.Value) / total;
                    if (sweep < 0.4) { a += sweep; continue; }
                    double gap = sweep > 3 && sweep < 359.9 ? 1.2 : 0;   // a single slice is a whole ring, without a seam
                    DrawArc(dc, c, r, a + gap / 2, a + sweep - gap / 2, new Pen(new SolidColorBrush(s.Color), thick));
                    a += sweep;
                }
            }
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var v = new FormattedText(CenterValue, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), Math.Max(14, size * 0.085), Theme.Text, ppd);
            var t = new FormattedText(CenterTitle, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12,
                Theme.Text2, ppd);
            dc.DrawText(v, new Point(c.X - v.Width / 2, c.Y - v.Height / 2 - 6));
            dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y + v.Height / 2 - 4));
        }

        static void DrawArc(DrawingContext dc, Point c, double r, double a0, double a1, Pen pen)
        {
            if (a1 - a0 >= 359.9)
            {
                dc.DrawEllipse(null, pen, c, r, r);
                return;
            }
            Point P(double deg)
            {
                double rad = deg * Math.PI / 180;
                return new Point(c.X + r * Math.Sin(rad), c.Y - r * Math.Cos(rad));
            }
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(P(a0), false, false);
                ctx.ArcTo(P(a1), new Size(r, r), 0, a1 - a0 > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }
}
