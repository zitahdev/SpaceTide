using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Spacetide.UI
{
    /// <summary>A page or dialog can have several reads in flight. Its bar follows that view across navigation.
    /// Location reads can wait to show the bar, and disposing a read clears its contribution to the bar.</summary>
    public sealed class Loading : IDisposable
    {
        public static readonly DependencyProperty AnimationProperty = DependencyProperty.RegisterAttached(
            "Animation", typeof(TaskAnimation), typeof(Loading), new PropertyMetadata(TaskAnimation.Spinner));
        public static TaskAnimation GetAnimation(DependencyObject owner) => (TaskAnimation)owner.GetValue(AnimationProperty);
        public static void SetAnimation(DependencyObject owner, TaskAnimation value) => owner.SetValue(AnimationProperty, value);

        public static readonly DependencyProperty MotionProperty = DependencyProperty.RegisterAttached(
            "Motion", typeof(BarMotion), typeof(Loading), new PropertyMetadata(BarMotion.Sweep));
        public static BarMotion GetMotion(DependencyObject owner) => (BarMotion)owner.GetValue(MotionProperty);
        public static void SetMotion(DependencyObject owner, BarMotion value) => owner.SetValue(MotionProperty, value);

        public static readonly DependencyProperty HeldProperty = DependencyProperty.RegisterAttached(
            "Held", typeof(bool), typeof(Loading), new PropertyMetadata(false));
        public static bool GetHeld(DependencyObject owner) => (bool)owner.GetValue(HeldProperty);
        public static void SetHeld(DependencyObject owner, bool value) => owner.SetValue(HeldProperty, value);

        public static readonly DependencyProperty PendingProperty = DependencyProperty.RegisterAttached(
            "Pending", typeof(int), typeof(Loading), new PropertyMetadata(0));

        public static int GetPending(DependencyObject owner) => (int)owner.GetValue(PendingProperty);

        public static readonly DependencyProperty ShowBarProperty = DependencyProperty.RegisterAttached(
            "ShowBar", typeof(bool), typeof(Loading), new PropertyMetadata(false));
        public static bool GetShowBar(DependencyObject owner) => (bool)owner.GetValue(ShowBarProperty);

        public static readonly DependencyProperty ActivityProperty = DependencyProperty.RegisterAttached(
            "Activity", typeof(string), typeof(Loading), new PropertyMetadata(""));
        public static string GetActivity(DependencyObject owner) => (string)owner.GetValue(ActivityProperty);
        public static readonly DependencyProperty FractionProperty = DependencyProperty.RegisterAttached(
            "Fraction", typeof(double), typeof(Loading), new PropertyMetadata(-1d));
        public static double GetFraction(DependencyObject owner) => (double)owner.GetValue(FractionProperty);

        readonly ProgressEstimate _estimate = new ProgressEstimate();
        double _fraction = -1;

        internal string Report(double fraction, string phase = null)
        {
            _fraction = fraction >= 0 ? Math.Min(1, fraction) : -1;
            if (_owner?.GetValue(OperationsProperty) is List<Loading> operations && operations[operations.Count - 1] == this)
                _owner.SetValue(FractionProperty, _fraction);
            return _estimate.Update(_fraction, phase: phase);
        }

        static readonly DependencyProperty OperationsProperty = DependencyProperty.RegisterAttached(
            "Operations", typeof(List<Loading>), typeof(Loading));

        static readonly DependencyProperty ObserverProperty = DependencyProperty.RegisterAttached(
            "Observer", typeof(Action<Loading, bool>), typeof(Loading));

        internal static void Observe(DependencyObject owner, Action<Loading, bool> observer)
        {
            owner.SetValue(ObserverProperty, observer);
            if (observer != null && owner.GetValue(OperationsProperty) is List<Loading> active)
                foreach (var item in active) if (item._report) observer(item, true);
        }

        readonly bool _report;
        internal readonly string Activity;
        DependencyObject _owner;
        DispatcherTimer _barDelay;

        Loading(DependencyObject owner, string activity, bool report, bool delayBar)
        {
            _owner = owner;
            Activity = activity;
            _report = report;
            var operations = (List<Loading>)owner.GetValue(OperationsProperty);
            if (operations == null) owner.SetValue(OperationsProperty, operations = new List<Loading>());
            operations.Add(this);
            owner.SetValue(FractionProperty, -1d);
            owner.SetValue(ActivityProperty, activity);
            owner.SetValue(PendingProperty, operations.Count);
            if (delayBar)
            {
                // Avoid painting a brief flash on fast reads. The read itself starts immediately.
                _barDelay = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(240) };
                _barDelay.Tick += ShowDelayedBar;
                _barDelay.Start();
            }
            else owner.SetValue(ShowBarProperty, true);
            if (report) ((Action<Loading, bool>)owner.GetValue(ObserverProperty))?.Invoke(this, true);
        }

        void ShowDelayedBar(object sender, EventArgs e)
        {
            _barDelay.Stop();
            _barDelay = null;
            _owner.SetValue(ShowBarProperty, true);
        }

        internal static Loading Begin(DependencyObject owner, string activity = "Loading", bool report = true, bool delayBar = false) =>
            new Loading(owner, activity, report, delayBar);

        internal static ProgressBar BarFor(DependencyObject owner)
        {
            var bar = new ProgressBar { DataContext = owner };
            bar.SetResourceReference(FrameworkElement.StyleProperty, "LoadingBar");
            return bar;
        }

        public void Dispose()
        {
            if (_owner == null) return;
            var operations = (List<Loading>)_owner.GetValue(OperationsProperty);
            operations.Remove(this);
            _owner.SetValue(FractionProperty, operations.Count > 0 ? operations[operations.Count - 1]._fraction : -1d);
            _owner.SetValue(PendingProperty, operations.Count);
            _owner.SetValue(ActivityProperty, operations.Count > 0 ? operations[operations.Count - 1].Activity : "");
            if (_barDelay == null) _owner.SetValue(ShowBarProperty, operations.Exists(load => load._barDelay == null));
            else _barDelay.Stop();
            if (operations.Count == 0) _owner.ClearValue(OperationsProperty);
            if (_report) ((Action<Loading, bool>)_owner.GetValue(ObserverProperty))?.Invoke(this, false);
            _owner = null;
        }
    }
}
