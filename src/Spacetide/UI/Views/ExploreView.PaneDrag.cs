using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        Point _gripStart;
        ChartPosition _dropEdge;

        void PaneGrip_Started(object sender, DragStartedEventArgs e)
        {
            _gripStart = new Point(e.HorizontalOffset, e.VerticalOffset);
            DockPreview.Visibility = Visibility.Collapsed;
            ((Thumb)sender).Focus();
        }

        readonly Border[] _guides = new Border[4];   // in the order of ChartPosition: right, bottom, left, top

        /// <summary>
        /// While the tree or the chart is dragged: a compass in the middle of the page with the four sides it can go
        /// to, the one it would go to lit.  Dropped on one of them, or near that side of the page, it goes there.
        /// </summary>
        internal void ShowGuides(bool show, ChartPosition? lit = null)
        {
            if (!show)
            {
                DockGuides.Visibility = Visibility.Collapsed;
                return;
            }
            if (_guides[0] == null)
            {
                string[] names = { "Right", "Bottom", "Left", "Top" };
                string[] arrows = { "IcArrowRight", "IcArrowUp", "IcArrowLeft", "IcArrowUp" };   // down: up, turned
                var compass = new Grid();
                for (int i = 0; i < 3; i++)
                {
                    compass.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    compass.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                for (int i = 0; i < 4; i++)
                {
                    var arrow = new System.Windows.Shapes.Path { Width = 12, Height = 12, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 6, 0), Data = Visuals.Icon(arrows[i]), RenderTransformOrigin = new Point(0.5, 0.5) };
                    if (i == 1) arrow.RenderTransform = new RotateTransform(180);
                    var label = new TextBlock { Text = names[i], FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    var guide = new LayoutBorder(8)
                    {
                        Padding = new Thickness(10, 7, 12, 7), Margin = new Thickness(3), MinWidth = 78,
                        Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { arrow, label } },
                    };
                    Grid.SetColumn(guide, i == 0 ? 2 : i == 2 ? 0 : 1);
                    Grid.SetRow(guide, i == 1 ? 2 : i == 3 ? 0 : 1);
                    _guides[i] = guide;
                    compass.Children.Add(guide);
                }
                var hub = new System.Windows.Shapes.Path { Width = 13, Height = 13, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Data = Geometry.Parse("M7,0 L10,3 H8 V6 H11 V4 L14,7 L11,10 V8 H8 V11 H10 L7,14 L4,11 H6 V8 H3 V10 L0,7 L3,4 V6 H6 V3 H4 Z") };   // the handles' arrow
                hub.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
                Grid.SetColumn(hub, 1);
                Grid.SetRow(hub, 1);
                compass.Children.Add(hub);
                var frame = new LayoutBorder(14)
                {
                    BorderThickness = new Thickness(1), Padding = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = compass,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black },
                };
                frame.SetResourceReference(Border.BackgroundProperty, "Elevated");
                frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                DockGuides.Children.Add(frame);
            }
            for (int i = 0; i < 4; i++)
            {
                bool on = lit.HasValue && (int)lit.Value == i;
                var guide = _guides[i];
                guide.SetResourceReference(Border.BackgroundProperty, on ? "Accent" : "Track");
                var parts = (StackPanel)guide.Child;
                ((System.Windows.Shapes.Path)parts.Children[0]).SetResourceReference(System.Windows.Shapes.Shape.FillProperty, on ? "PrimaryInk" : "Text2");
                ((TextBlock)parts.Children[1]).SetResourceReference(TextBlock.ForegroundProperty, on ? "PrimaryInk" : "Text");
            }
            DockGuides.Visibility = Visibility.Visible;
        }

        /// <summary>The side of the compass button under the pointer (in the page body's coordinates), if any.</summary>
        ChartPosition? GuideAt(Point pointer)
        {
            if (DockGuides.Visibility != Visibility.Visible || _guides[0] == null) return null;
            for (int i = 0; i < 4; i++)
            {
                var guide = _guides[i];
                if (guide.ActualWidth <= 0 || !guide.IsDescendantOf(Body)) continue;
                var box = guide.TransformToAncestor(Body).TransformBounds(new Rect(guide.RenderSize));
                if (box.Contains(pointer)) return (ChartPosition)i;
            }
            return null;
        }

        void PaneGrip_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || !((Thumb)sender).IsDragging) return;
            ((Thumb)sender).CancelDrag();
            e.Handled = true;
        }

        void PaneGrip_Moved(object sender, DragDeltaEventArgs e)
        {
            var grip = (Thumb)sender;
            var pointer = grip.TranslatePoint(new Point(_gripStart.X + e.HorizontalChange, _gripStart.Y + e.VerticalChange), Body);
            var bounds = new Rect(Body.RenderSize);
            DockPreview.Visibility = Visibility.Collapsed;
            bool moved = Math.Abs(e.HorizontalChange) >= SystemParameters.MinimumHorizontalDragDistance ||
                         Math.Abs(e.VerticalChange) >= SystemParameters.MinimumVerticalDragDistance;
            ShowGuides(moved && _room == ChartRoom.Page);
            if (_room != ChartRoom.Page || !bounds.Contains(pointer) || bounds.Width <= 0 || bounds.Height <= 0 || !moved) return;

            double x = pointer.X / bounds.Width, y = pointer.Y / bounds.Height;
            double horizontal = Math.Min(x, 1 - x), vertical = Math.Min(y, 1 - y);
            var onGuide = GuideAt(pointer);
            if (onGuide == null && Math.Min(horizontal, vertical) > .30) return;
            _dropEdge = onGuide ?? (horizontal < vertical ? (x < .5 ? ChartPosition.Left : ChartPosition.Right) :
                (y < .5 ? ChartPosition.Top : ChartPosition.Bottom));
            ShowGuides(true, _dropEdge);
            var preview = EdgeBounds(bounds, _dropEdge);
            string label = (grip == TreeGrip ? "Tree" : "Chart") + " at " + _dropEdge.ToString().ToLowerInvariant();
            Canvas.SetLeft(DockOutline, preview.X);
            Canvas.SetTop(DockOutline, preview.Y);
            DockOutline.Width = preview.Width;
            DockOutline.Height = preview.Height;
            DockLabel.Text = label;
            DockPreview.Visibility = Visibility.Visible;
        }

        static Rect EdgeBounds(Rect area, ChartPosition edge)
        {
            if (edge == ChartPosition.Left || edge == ChartPosition.Right)
            {
                area.Width /= 2;
                if (edge == ChartPosition.Right) area.X += area.Width;
            }
            else
            {
                area.Height /= 2;
                if (edge == ChartPosition.Bottom) area.Y += area.Height;
            }
            return area;
        }

        void PaneGrip_Ended(object sender, DragCompletedEventArgs e)
        {
            bool drop = !e.Canceled && DockPreview.Visibility == Visibility.Visible && _room == ChartRoom.Page && Body.IsVisible;
            DockPreview.Visibility = Visibility.Collapsed;
            ShowGuides(false);
            // a click, not a drag: every layout, in the menu the Layout button opens
            if (!e.Canceled && Math.Abs(e.HorizontalChange) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(e.VerticalChange) < SystemParameters.MinimumVerticalDragDistance && _room == ChartRoom.Page && sender is Thumb grip && grip.IsMouseOver)
            {
                var menu = LayoutMenu();
                menu.PlacementTarget = grip;
                menu.Placement = PlacementMode.Top;
                ButtonMenu.Open(menu);
                return;
            }
            if (!drop) return;
            var position = _dropEdge;
            if (sender == TreeGrip)
                position = position == ChartPosition.Left ? ChartPosition.Right : position == ChartPosition.Right ? ChartPosition.Left :
                    position == ChartPosition.Top ? ChartPosition.Bottom : ChartPosition.Top;
            SetChartPosition(position);
        }
    }
}
