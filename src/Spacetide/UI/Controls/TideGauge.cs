using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// How full a drive is, drawn like the app's mark: the drive as a circle, the used space as water up to that
    /// level with a wave on top.  Aqua normally, coral when little room is left.  One geometry, no animation.
    ///
    /// The figure in the middle is drawn here too, and in two colours: what of it is under water in the ink that reads
    /// on the water, what is above it in the page's text colour.  The water line crosses the figure for every drive
    /// between a quarter and three quarters full, and in one colour half of "66%" was dark on dark (or white on white).
    /// </summary>
    public sealed class TideGauge : FrameworkElement
    {
        public double Value { get; set; }   // 0..1 used
        public bool Low { get; set; }
        public string Figure { get; set; }    // "66%", in the middle
        public string Caption { get; set; }   // "used", under it

        // on the coral of a nearly full drive, dark ink in every look
        static readonly Color LowInk = Color.FromRgb(0x04, 0x22, 0x2C);

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size < 8) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            double r = size / 2 - 1.5, inner = r - 5;
            var ring = new Pen(Theme.Track, 3);
            ring.Freeze();
            dc.DrawEllipse(null, ring, c, r - 1.5, r - 1.5);

            Color a = Low ? Color.FromRgb(0xFF, 0x8C, 0x42) : Theme.AccentColor;
            Color b = Low ? Color.FromRgb(0xFF, 0x5C, 0x7A) : Theme.WaterColor;
            var water = new LinearGradientBrush(a, b, 90);
            water.Freeze();
            // the water surface: a gentle wave across the circle at the used level
            double v = Math.Max(0, Math.Min(1, Value));
            double level = c.Y + inner - 2 * inner * v;
            double amp = Math.Min(3, inner * 0.08) * (v > 0.03 && v < 0.97 ? 1 : 0);
            var wave = new StreamGeometry();
            using (var g = wave.Open())
            {
                double x0 = c.X - inner, x1 = c.X + inner, w = x1 - x0;
                g.BeginFigure(new Point(x0, level), true, true);
                g.BezierTo(new Point(x0 + w * 0.17, level - amp), new Point(x0 + w * 0.33, level - amp), new Point(x0 + w * 0.5, level), true, true);
                g.BezierTo(new Point(x0 + w * 0.67, level + amp), new Point(x0 + w * 0.83, level + amp), new Point(x1, level), true, true);
                g.LineTo(new Point(x1, c.Y + inner + 2), false, false);
                g.LineTo(new Point(x0, c.Y + inner + 2), false, false);
            }
            wave.Freeze();
            dc.PushClip(new EllipseGeometry(c, inner, inner));
            var back = Theme.IsLight ? Color.FromArgb(0x14, a.R, a.G, a.B) : Color.FromArgb(0x1C, a.R, a.G, a.B);
            dc.DrawEllipse(new SolidColorBrush(back), null, c, inner, inner);
            dc.DrawGeometry(water, null, wave);
            dc.Pop();

            if (string.IsNullOrEmpty(Figure)) return;
            var dry = Geometry.Combine(new RectangleGeometry(new Rect(RenderSize)), wave, GeometryCombineMode.Exclude, null);
            dry.Freeze();
            dc.PushClip(dry);
            DrawFigure(dc, c, ((SolidColorBrush)Theme.Text).Color);
            dc.Pop();
            dc.PushClip(wave);
            DrawFigure(dc, c, Low ? LowInk : Theme.WaterInkColor);
            dc.Pop();
        }

        void DrawFigure(DrawingContext dc, Point c, Color ink)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var strong = new SolidColorBrush(ink);
            strong.Freeze();
            var soft = new SolidColorBrush(Color.FromArgb(0xD9, ink.R, ink.G, ink.B));   // the caption, a little quieter
            soft.Freeze();
            FormattedText Line(string text, double size, FontWeight weight, Brush brush) =>
                new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, null,
                    TextFormattingMode.Display, dpi.PixelsPerDip);
            var figure = Line(Figure, 19, FontWeights.SemiBold, strong);
            var caption = string.IsNullOrEmpty(Caption) ? null : Line(Caption, 11.5, FontWeights.Normal, soft);
            // on whole pixels, as text laid out for the screen has to be to stay sharp
            double Snap(double v, double scale) => Math.Round(v * scale) / scale;
            double top = c.Y - (figure.Height + (caption?.Height ?? 0)) / 2;
            dc.DrawText(figure, new Point(Snap(c.X - figure.Width / 2, dpi.DpiScaleX), Snap(top, dpi.DpiScaleY)));
            if (caption != null) dc.DrawText(caption, new Point(Snap(c.X - caption.Width / 2, dpi.DpiScaleX), Snap(top + figure.Height, dpi.DpiScaleY)));
        }
    }
}
