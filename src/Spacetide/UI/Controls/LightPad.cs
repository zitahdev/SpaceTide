using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Where the treemap's light comes from: a dot on a square, each axis from -1 (left, top) to 1 (right, bottom).
    /// Click or drag to move it; the arrow keys move it a tenth at a time.
    /// </summary>
    internal sealed class LightPad : FrameworkElement
    {
        double _x, _y;

        public event Action<double, double> Moved;

        public LightPad()
        {
            Width = Height = 76;
            Focusable = true;
            Cursor = Cursors.Cross;
            FocusVisualStyle = (Style)Application.Current.TryFindResource("KeyboardFocusMark");
        }

        public void SetLight(double x, double y)
        {
            _x = Math.Max(-1, Math.Min(1, x));
            _y = Math.Max(-1, Math.Min(1, y));
            AutomationProperties.SetItemStatus(this, Describe(_x, _y));
            InvalidateVisual();
        }

        /// <summary>Where the light is, in words: "from the top left", "from above".</summary>
        internal static string Describe(double x, double y)
        {
            string across = x < -0.15 ? "left" : x > 0.15 ? "right" : "";
            string down = y < -0.15 ? "top" : y > 0.15 ? "bottom" : "";
            if (across.Length == 0 && down.Length == 0) return "Light from straight above";
            return "Light from the " + (down.Length > 0 && across.Length > 0 ? down + " " + across : down + across);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            double cx = size.Width / 2, cy = size.Height / 2, r = Math.Min(cx, cy) - 1;
            var line = new Pen(Theme.Live("Muted"), 1);
            LayoutMetrics.DrawBox(dc, Theme.Live("SegmentHostBg"), new Rect(0.5, 0.5, size.Width - 1, size.Height - 1), 6, new Pen(Theme.Live("BorderBrush"), 1));
            dc.DrawEllipse(null, line, new Point(cx, cy), r * 0.82, r * 0.82);
            dc.DrawLine(line, new Point(cx - r * 0.82, cy), new Point(cx + r * 0.82, cy));
            dc.DrawLine(line, new Point(cx, cy - r * 0.82), new Point(cx, cy + r * 0.82));
            var dot = new Point(cx + _x * r * 0.82, cy + _y * r * 0.82);
            dc.DrawEllipse(Theme.Live("Accent"), new Pen(Theme.Live("CardBg"), 2), dot, 6, 6);
        }

        void MoveTo(Point p)
        {
            double cx = ActualWidth / 2, cy = ActualHeight / 2, r = (Math.Min(cx, cy) - 1) * 0.82;
            SetLight((p.X - cx) / r, (p.Y - cy) / r);
            Moved?.Invoke(_x, _y);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            CaptureMouse();
            MoveTo(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (IsMouseCaptured) MoveTo(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double dx = e.Key == Key.Left ? -0.1 : e.Key == Key.Right ? 0.1 : 0, dy = e.Key == Key.Up ? -0.1 : e.Key == Key.Down ? 0.1 : 0;
            if (dx == 0 && dy == 0) return;
            SetLight(Math.Round((_x + dx) * 10) / 10, Math.Round((_y + dy) * 10) / 10);
            Moved?.Invoke(_x, _y);
            e.Handled = true;
        }
    }
}
