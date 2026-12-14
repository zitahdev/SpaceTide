using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// A border's rounded corners also cut what it holds.  WPF draws a <see cref="Border"/>'s corners round but lays
    /// its child out as a plain rectangle, so a list's square header, a scroll bar or a coloured footer that reaches
    /// the edge covers the curve and the card looks cut off at its corners.  With this on, the child is clipped to the
    /// border's inner rounded shape - only where it can reach a corner: a padding as deep as the radius keeps the child
    /// clear of the curve already, and then nothing is clipped (a clip costs a little on every frame drawn).
    /// </summary>
    public static class RoundClip
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(RoundClip), new PropertyMetadata(false, EnabledChanged));
        public static bool GetEnabled(DependencyObject border) => (bool)border.GetValue(EnabledProperty);
        public static void SetEnabled(DependencyObject border, bool value) => border.SetValue(EnabledProperty, value);

        // the clip this class gave a child: one the child brought itself is never replaced
        static readonly DependencyProperty GivenProperty = DependencyProperty.RegisterAttached(
            "Given", typeof(Geometry), typeof(RoundClip), new PropertyMetadata(null));

        static void EnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Border border)) return;
            if ((bool)e.NewValue)
            {
                border.SizeChanged += Fit;
                Apply(border);
            }
            else
            {
                border.SizeChanged -= Fit;
                Clear(border.Child);
            }
        }

        static void Fit(object sender, SizeChangedEventArgs e) => Apply((Border)sender);

        static void Clear(UIElement child)
        {
            if (child == null) return;
            var given = (Geometry)child.GetValue(GivenProperty);
            if (given != null && ReferenceEquals(child.Clip, given)) child.ClearValue(UIElement.ClipProperty);
            child.ClearValue(GivenProperty);
        }

        static void Apply(Border border)
        {
            var child = border.Child;
            if (child == null || border.ActualWidth <= 0 || border.ActualHeight <= 0) return;
            var given = (Geometry)child.GetValue(GivenProperty);
            if (child.Clip != null && !ReferenceEquals(child.Clip, given)) return;
            var line = border.BorderThickness;
            var pad = border.Padding;
            var corners = border.CornerRadius;
            double radius = Math.Max(Math.Max(corners.TopLeft, corners.TopRight), Math.Max(corners.BottomLeft, corners.BottomRight));
            double inner = Math.Max(0, radius - Math.Max(line.Left, line.Top));
            // the child is clear of every corner by the padding (and its own margin): nothing to cut
            var margin = child is FrameworkElement fe ? fe.Margin : default;
            if (inner <= 0 || Math.Min(Math.Min(pad.Left + margin.Left, pad.Right + margin.Right), Math.Min(pad.Top + margin.Top, pad.Bottom + margin.Bottom)) >= inner)
            {
                Clear(child);
                return;
            }
            var inside = new Rect(line.Left, line.Top,
                Math.Max(0, border.ActualWidth - line.Left - line.Right), Math.Max(0, border.ActualHeight - line.Top - line.Bottom));
            // the border's inner shape in the child's own coordinates
            Point origin;
            try { origin = border.TranslatePoint(new Point(inside.X, inside.Y), child); }
            catch (InvalidOperationException) { return; }   // not connected yet: the first size change comes back here
            var clip = new RectangleGeometry(new Rect(origin, inside.Size), inner, inner);
            clip.Freeze();
            child.SetValue(GivenProperty, clip);
            child.Clip = clip;
        }
    }
}
