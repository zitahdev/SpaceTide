using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Spacetide.UI.Controls
{
    // Reuse the task icon. With a known total it travels with the actual fill edge.
    // For an unknown total only the icon moves, so its position never implies a percentage.
    public sealed class ProgressRunner : Decorator
    {
        public static readonly DependencyProperty TravelProperty = DependencyProperty.Register(
            nameof(Travel), typeof(bool), typeof(ProgressRunner), new PropertyMetadata(false, Changed));
        public static readonly DependencyProperty FrontProperty = DependencyProperty.Register(
            nameof(Front), typeof(double), typeof(ProgressRunner), new PropertyMetadata(0d, Changed));

        public bool Travel { get => (bool)GetValue(TravelProperty); set => SetValue(TravelProperty, value); }
        public double Front { get => (double)GetValue(FrontProperty); set => SetValue(FrontProperty, value); }

        readonly TranslateTransform _position = new TranslateTransform();
        readonly ScaleTransform _direction = new ScaleTransform();
        readonly TransformGroup _movement;

        public ProgressRunner()
        {
            _movement = new TransformGroup { Children = { _direction, _position } };
            IsVisibleChanged += (s, e) => Move();
            SizeChanged += (s, e) => Move();
        }

        static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var runner = (ProgressRunner)d;
            if (e.Property == FrontProperty && runner.Travel) return;
            runner.Move();
        }

        void Move()
        {
            if (Child == null) return;
            double size = Child.RenderSize.Width;
            double span = Math.Max(0, ActualWidth - size);
            if (_position.HasAnimatedProperties)
            {
                _position.BeginAnimation(TranslateTransform.XProperty, null);
                _direction.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            }
            if (!IsVisible || size == 0) return;
            if (Child.RenderTransform != _movement) Child.RenderTransform = _movement;
            _direction.CenterX = size / 2;
            if (!Travel || span == 0)
            {
                _position.X = Math.Max(0, Math.Min(span, Front - size / 2));
                return;
            }
            var lap = TimeSpan.FromSeconds(Math.Max(1, Math.Min(4, span / 180)));
            _position.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, span, lap)
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
            });
            _direction.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimationUsingKeyFrames
            {
                Duration = lap + lap, RepeatBehavior = RepeatBehavior.Forever,
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                    new DiscreteDoubleKeyFrame(-1, KeyTime.FromTimeSpan(lap)),
                }
            });
        }
    }
}
