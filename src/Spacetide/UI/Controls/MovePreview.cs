using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Spacetide.UI.Controls
{
    public sealed class SectionHandle : Thumb
    {
        public static readonly DependencyProperty DirectionsProperty = DependencyProperty.Register(nameof(Directions),
            typeof(string), typeof(SectionHandle), new PropertyMetadata("↔ ↕"));

        public string Directions
        {
            get => (string)GetValue(DirectionsProperty);
            set => SetValue(DirectionsProperty, value);
        }
    }

    /// <summary>One drag. The overlays ignore input, so the live sections never move under a captured pointer.
    /// A VisualBrush can show both destinations without copying a large list or reopening a chart.</summary>
    internal sealed class MovePreview
    {
        readonly Grid _host;
        readonly MainWindow _window;
        readonly Canvas _targets, _guides;
        readonly Border[] _choices = new Border[4];
        readonly Rect[] _hits = new Rect[4];
        readonly FrameworkElement _source;
        readonly string _name;
        Border _ghost;
        const double EdgeReach = 24;
        readonly Rect _area, _dropArea;
        readonly bool _temporary;
        readonly string _moving;
        readonly bool _animate = Settings.Current.Animations;
        // At most one set of visuals per section reached in this drag. No page keeps them after release.
        sealed class Preview
        {
            internal Border Frame, Backing, Label, Outline;
            internal Rect Start;
        }
        readonly Dictionary<FrameworkElement, Preview> _panels = new Dictionary<FrameworkElement, Preview>();
        readonly Border[] _covers = new Border[2];
        AnimationClock _scale, _fade;
        int _covered;
        Rect _compass;
        int _target = -1;
        static readonly string[] Arrows = { "→", "↓", "←", "↑" };

        internal MovePreview(Grid host, FrameworkElement source, string name, bool[] allowed, Canvas targets = null, Canvas guides = null)
        {
            _host = host;
            _source = source;
            _name = name;
            _window = Window.GetWindow(host) as MainWindow;
            _area = new Rect(host.RenderSize);
            // Include the page padding in hit testing, but keep the preview inside the panes.
            _dropArea = _area;
            _dropArea.Inflate(EdgeReach, EdgeReach);
            if (_window != null && _window.ViewHost.IsAncestorOf(host))
            {
                var page = _window.ViewHost.TransformToDescendant(host).TransformBounds(new Rect(_window.ViewHost.RenderSize));
                _area.Intersect(page);
                _dropArea.Intersect(page);
            }
            _temporary = targets == null;
            _targets = targets ?? Layer();
            _guides = guides ?? Layer();
            _moving = "Moving " + name + "  ·  Esc cancels the drag";
            if (_window != null) _window.ArrangeHint.Text = _moving;
            Compass(allowed);
            _guides.Visibility = Visibility.Visible;
        }

        Canvas Layer()
        {
            var layer = new Canvas { IsHitTestVisible = false, ClipToBounds = true, Visibility = Visibility.Collapsed };
            Grid.SetRowSpan(layer, Math.Max(1, _host.RowDefinitions.Count));
            Grid.SetColumnSpan(layer, Math.Max(1, _host.ColumnDefinitions.Count));
            Panel.SetZIndex(layer, 10);
            _host.Children.Add(layer);
            return layer;
        }

        void Compass(bool[] allowed)
        {
            var grid = new Grid();
            for (int i = 0; i < 3; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            bool dock = allowed.All(a => a);
            string[] labels = { "Right", dock ? "Bottom" : "Down", "Left", dock ? "Top" : "Up" };
            for (int i = 0; i < 4; i++)
            {
                if (!allowed[i]) continue;
                var label = new TextBlock { Text = Arrows[i] + "  " + labels[i], FontWeight = FontWeights.SemiBold,
                    Foreground = Theme.Live("Text"), HorizontalAlignment = HorizontalAlignment.Center };
                var button = _choices[i] = new LayoutBorder(7)
                {
                    Background = Theme.Live("Track"), Margin = new Thickness(2), Padding = new Thickness(10, 6, 10, 6),
                    Child = label
                };
                Grid.SetColumn(button, i == 0 ? 2 : i == 2 ? 0 : 1);
                Grid.SetRow(button, i == 1 ? 2 : i == 3 ? 0 : 1);
                grid.Children.Add(button);
            }
            var frame = new LayoutBorder(12)
            {
                Background = Theme.Live("Elevated"), BorderBrush = Theme.Live("BorderBrush"), BorderThickness = new Thickness(1),
                Padding = new Thickness(5), Child = grid,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = .36 }
            };
            _guides.Children.Add(frame);
            frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = frame.DesiredSize;
            Canvas.SetLeft(frame, _area.X + (_area.Width - size.Width) / 2);
            Canvas.SetTop(frame, _area.Y + (_area.Height - size.Height) / 2);
            // The first mouse move can already be over an arrow, before the next layout pass.
            _compass = new Rect(Canvas.GetLeft(frame), Canvas.GetTop(frame), size.Width, size.Height);
            frame.Arrange(_compass);
            for (int i = 0; i < _choices.Length; i++)
                if (_choices[i] is Border button)
                    _hits[i] = new Rect(button.TranslatePoint(new Point(), frame) + (Vector)_compass.TopLeft, button.RenderSize);
        }

        internal ChartPosition? GuideAt(Point point)
        {
            for (int i = 0; i < _choices.Length; i++)
            {
                if (_choices[i] != null && _hits[i].Contains(point))
                    return (ChartPosition)i;
            }
            return null;
        }

        // A tall card can fill the viewport. Its offscreen neighbour is still reachable at the page edge.
        internal ChartPosition? ScrollEdge(Point point)
        {
            if (_area.Top > 0 && point.Y <= _area.Top + EdgeReach) return ChartPosition.Top;
            if (_area.Bottom < _host.ActualHeight && point.Y >= _area.Bottom - EdgeReach) return ChartPosition.Bottom;
            return null;
        }

        internal static bool Moved(DragDeltaEventArgs e) => Math.Abs(e.HorizontalChange) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(e.VerticalChange) >= SystemParameters.MinimumVerticalDragDistance;

        internal bool TrySnapToPane(ref Point point)
        {
            if (_area.Contains(point)) return true;
            if (_area.IsEmpty || !_dropArea.Contains(point)) return false;
            // Only extend straight edges. Beyond a corner there is no unambiguous destination.
            if (point.Y >= _area.Top && point.Y <= _area.Bottom)
                point.X = point.X < _area.Left ? _area.Left : _area.Right;
            else if (point.X >= _area.Left && point.X <= _area.Right)
                point.Y = point.Y < _area.Top ? _area.Top : _area.Bottom;
            else return false;
            return true;
        }

        // Only the small outline follows the pointer. A drag straight to a destination never needs it.
        internal bool Select(int target, Point pointer, ChartPosition? direction = null, string hint = null)
        {
            bool show = target >= 0;
            if (!show)
            {
                if (_ghost == null)
                {
                    _ghost = Frame(_source, true, out _);
                    ((Grid)_ghost.Child).Children.Add(Caption(_name, true));
                    _ghost.Width = Math.Min(174, _area.Width);
                    _ghost.Height = Math.Min(76, _area.Height);
                    _guides.Children.Insert(0, _ghost);
                }
                _ghost.Visibility = Visibility.Visible;
                Canvas.SetLeft(_ghost, Math.Max(_area.Left, Math.Min(pointer.X + 14, _area.Right - _ghost.Width)));
                Canvas.SetTop(_ghost, Math.Max(_area.Top, Math.Min(pointer.Y + 18, _area.Bottom - _ghost.Height)));
            }
            if (target == _target) return false;
            _target = target;
            _scale = _fade = null;
            // Crossing from one destination to another can interrupt a swap halfway through.
            _covered = 0;
            if (show)
                foreach (var panel in _panels.Values)
                {
                    var frame = panel.Frame;
                    panel.Start = _animate && frame.IsVisible && frame.IsArrangeValid
                        ? frame.TransformToAncestor(_targets).TransformBounds(new Rect(frame.RenderSize)) : Rect.Empty;
                    // Unlike the two docked panes, a chart or list may cease to be part of the swap.
                    if (_temporary) frame.Visibility = Visibility.Collapsed;
                    if (panel.Outline != null) panel.Outline.Visibility = Visibility.Collapsed;
                }
            _targets.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && _ghost != null) _ghost.Visibility = Visibility.Collapsed;
            if (_window != null) _window.ArrangeHint.Text = hint ?? _moving;
            for (int i = 0; i < _choices.Length; i++)
            {
                if (_choices[i] == null) continue;
                bool selected = direction == (ChartPosition)i;
                _choices[i].Background = Theme.Live(selected ? "Accent" : "Track");
                ((TextBlock)_choices[i].Child).Foreground = Theme.Live(selected ? "PrimaryInk" : "Text");
            }
            return show;
        }

        static Border Frame(FrameworkElement source, bool primary, out Border backing)
        {
            var content = new Grid { ClipToBounds = true };
            backing = new LayoutBorder(7) { Background = Theme.Live("Panel") };
            content.Children.Add(backing);
            content.Children.Add(new LayoutBorder(7)
            {
                Background = new VisualBrush(source) { AutoLayoutContent = false, Stretch = Stretch.Uniform, Opacity = .62 }
            });
            if (primary) content.Children.Add(new LayoutBorder(7) { Background = Theme.Live("AccentSoft"), Opacity = .8 });
            return new LayoutBorder(9)
            {
                Child = content,
                BorderBrush = Theme.Live(primary ? "Accent" : "Muted"), BorderThickness = new Thickness(primary ? 3 : 2)
            };
        }

        static Border Caption(string name, bool primary)
        {
            return new LayoutBorder(9)
            {
                Background = Theme.Live(primary ? "Accent" : "Elevated"),
                BorderBrush = Theme.Live(primary ? "Accent" : "Muted"), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(14, 7, 14, 7),
                Child = new TextBlock
                {
                    Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Theme.Live(primary ? "PrimaryInk" : "Text")
                }
            };
        }

        // Hide the old divider too when the new split comes to a different place.
        internal void Cover(Rect area)
        {
            var backing = _covers[_covered];
            if (backing == null)
            {
                _covers[_covered] = backing = new Border { Background = Theme.Live("Bg") };
                Panel.SetZIndex(backing, -2);
                _targets.Children.Add(backing);
            }
            _covered++;
            backing.Width = area.Width;
            backing.Height = area.Height;
            Canvas.SetLeft(backing, area.X);
            Canvas.SetTop(backing, area.Y);
        }

        internal void Place(FrameworkElement source, string name, Rect box, bool primary, ChartPosition? direction = null)
        {
            if (!_panels.TryGetValue(source, out var panel))
            {
                panel = new Preview { Start = Rect.Empty, Label = Caption(name, primary) };
                panel.Frame = Frame(source, primary, out panel.Backing);
                ((Grid)panel.Frame.Child).Children.Add(panel.Label);
                if (primary) Panel.SetZIndex(panel.Frame, 1);
                _targets.Children.Add(panel.Frame);
                _panels.Add(source, panel);
            }
            var frame = panel.Frame;
            frame.Visibility = Visibility.Visible;
            Canvas.SetLeft(frame, box.X);
            Canvas.SetTop(frame, box.Y);
            frame.Width = box.Width;
            frame.Height = box.Height;
            PlaceCaption(panel.Label, box, direction.HasValue ? Arrows[(int)direction.Value] + "   " + name : name);
            if (!_animate) return;
            var start = panel.Start.IsEmpty ? new Rect(source.TranslatePoint(new Point(), _host), source.RenderSize) : panel.Start;
            if (frame.HasAnimatedProperties)
            {
                frame.BeginAnimation(FrameworkElement.WidthProperty, null);
                frame.BeginAnimation(FrameworkElement.HeightProperty, null);
            }
            if ((start.TopLeft - box.TopLeft).LengthSquared > 2 || (start.BottomRight - box.BottomRight).LengthSquared > 2)
                Move(panel, start, box, primary);
            else
            {
                frame.RenderTransform = Transform.Identity;
                panel.Backing.BeginAnimation(UIElement.OpacityProperty, null);
                panel.Label.BeginAnimation(UIElement.OpacityProperty, null);
            }
        }

        void PlaceCaption(Border label, Rect box, string name)
        {
            var center = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            box.Intersect(_area);
            if (box.IsEmpty || box.Width < 30 || box.Height < 24) { label.Visibility = Visibility.Collapsed; return; }
            label.Visibility = Visibility.Visible;
            ((TextBlock)label.Child).Text = name;
            label.MaxWidth = box.Width - 8;
            label.MaxHeight = box.Height - 4;
            label.Measure(new Size(box.Width, box.Height));
            var size = label.DesiredSize;
            var at = new Rect(box.X + (box.Width - size.Width) / 2, box.Y + (box.Height - size.Height) / 2, size.Width, size.Height);
            if (_compass.IntersectsWith(at))
            {
                if (box.Left + size.Width + 14 < _compass.Left) at.X = box.Left + 10;
                else at.Y = box.Top + 6;
            }
            label.RenderTransform = new TranslateTransform(at.X + size.Width / 2 - center.X, at.Y + size.Height / 2 - center.Y);
        }

        // Move the whole panel. Pull the two previews toward opposite edges as they pass each other.
        // Only a change of slot size needs layout, and only in the preview, never in the source list or chart.
        void Move(Preview panel, Rect start, Rect end, bool primary)
        {
            const int duration = 300;
            var frame = panel.Frame;
            // Keep the destination visible even at the point where the two previews cross.
            if (panel.Outline == null)
            {
                panel.Outline = new LayoutBorder(9) { Background = Theme.Live("Panel"),
                    BorderBrush = frame.BorderBrush, BorderThickness = new Thickness(1), Opacity = .42 };
                Panel.SetZIndex(panel.Outline, -1);
                _targets.Children.Add(panel.Outline);
            }
            var outline = panel.Outline;
            outline.Visibility = Visibility.Visible;
            outline.Width = end.Width;
            outline.Height = end.Height;
            Canvas.SetLeft(outline, end.Left);
            Canvas.SetTop(outline, end.Top);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            DoubleAnimation Slide(double from, double to, bool reverse = false)
            {
                var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(reverse ? duration / 2 : duration))
                    { EasingFunction = ease, AutoReverse = reverse, FillBehavior = FillBehavior.Stop };
                animation.Freeze();
                return animation;
            }
            if (start.Width != end.Width) frame.BeginAnimation(FrameworkElement.WidthProperty, Slide(start.Width, end.Width));
            if (start.Height != end.Height) frame.BeginAnimation(FrameworkElement.HeightProperty, Slide(start.Height, end.Height));

            var offset = start.TopLeft - end.TopLeft;
            double edge = primary ? 0 : 1;
            frame.RenderTransformOrigin = Math.Abs(offset.X) > Math.Abs(offset.Y) ? new Point(.5, edge) : new Point(edge, .5);
            var scale = new ScaleTransform();
            var travel = new TranslateTransform();
            frame.RenderTransform = new TransformGroup { Children = { scale, travel } };
            // Share clocks across all panels in this transition. Only the front backing turns translucent.
            if (primary) panel.Backing.BeginAnimation(UIElement.OpacityProperty, Slide(1, .62, true));
            _fade ??= (AnimationClock)Slide(1, 0, true).CreateClock(false);
            _scale ??= (AnimationClock)Slide(1, .84, true).CreateClock(false);
            panel.Label.ApplyAnimationClock(UIElement.OpacityProperty, _fade);
            scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, _scale);
            scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty, _scale);
            if (offset.X != 0) travel.BeginAnimation(TranslateTransform.XProperty, Slide(offset.X, 0));
            if (offset.Y != 0) travel.BeginAnimation(TranslateTransform.YProperty, Slide(offset.Y, 0));
        }

        internal void Close()
        {
            if (_window != null) _window.ArrangeHint.Text = MainWindow.ArrangeInstructions;
            _guides.Visibility = _targets.Visibility = Visibility.Collapsed;
            _guides.Children.Clear();
            _targets.Children.Clear();
            if (!_temporary) return;
            _host.Children.Remove(_targets);
            _host.Children.Remove(_guides);
        }
    }
}
