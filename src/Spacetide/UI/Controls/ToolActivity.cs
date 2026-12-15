using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    internal sealed class ToolActivity : Border
    {
        internal readonly string Key;
        internal readonly string Page;
        internal bool Queued { get; }
        internal bool Paused => _pause?.Paused == true;
        internal event Action PauseStateChanged;
        internal int? RecoveryDrives { get; set; }
        Button _start;
        readonly ProgressBar _meter;
        readonly ProgressEstimate _estimate = new ProgressEstimate();
        string _time = "";
        readonly DockPanel _panel = new DockPanel();
        readonly string _title;
        readonly TextBlock _detail;
        readonly Button _stop;
        readonly ToggleButton _pauseButton;
        readonly Control _indicator;
        readonly Path _pausedMark;
        readonly ContentControl _pausedBadge;
        Action _requestStop;
        WorkPause _pause;

        internal ToolActivity(string key, string page, string title, bool queued, Action open)
        {
            Key = key;
            Page = page;
            Queued = queued;
            _title = title;
            Style = V.StyleOf("TaskRow");
            var panel = _panel;
            // as wide as the scan card's ring, so that the Stop and Pause buttons of all work stand in one column
            var status = new Grid { Width = 30, Height = 20, Margin = V.Space(right: 10), VerticalAlignment = VerticalAlignment.Center };
            if (queued) status.Children.Add(V.Icon("IcHistory", 14, V.Res("Text2")));
            else
            {
                _indicator = new Control { Style = V.StyleOf("TaskIndicator"), Width = 14, Height = 14 };
                status.Children.Add(_indicator);
                _pausedMark = new Path { Style = V.StyleOf("TaskPausedMark"), Visibility = Visibility.Collapsed };
                status.Children.Add(_pausedMark);
            }
            _meter = new ProgressBar { Height = 5, Maximum = 1, Visibility = Visibility.Collapsed, Margin = V.Space(left: 114, top: 4, right: 12) };
            AutomationProperties.SetName(_meter, title);
            DockPanel.SetDock(status, Dock.Left);
            panel.Children.Add(status);
            // Stop, then Pause, before the name, as on the scan card.  A queued job has neither yet, and a job that
            // cannot be stopped neither: their places stay, empty, so that every name starts in the same column.
            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = V.Space(right: 12) };
            DockPanel.SetDock(controls, Dock.Left);
            panel.Children.Add(controls);
            _pauseButton = new ToggleButton { Content = "Pause " + title, Style = V.StyleOf("TaskPauseToggle"), Margin = V.Space(left: 6) };
            _pauseButton.Checked += PauseToggled;
            _pauseButton.Unchecked += PauseToggled;
            if (queued)
            {
                _stop = new Button { Content = Words.Get("Remove"), Padding = V.Space(10, 2, 10, 2) };
                controls.Children.Add(new Border { Width = 28 });
                _pauseButton.Visibility = Visibility.Hidden;
            }
            else _stop = new Button { Content = Words.Get("Stop"), Style = V.StyleOf("TaskStopButton") };
            AutomationProperties.SetName(_stop, "Stop " + title);
            _stop.Click += (s, e) => RequestStop();
            if (!queued) controls.Children.Add(_stop);
            controls.Children.Add(_pauseButton);
            var link = V.Button(title, (s, e) => open(), "LinkButton");
            link.MinWidth = 95;
            link.VerticalAlignment = VerticalAlignment.Center;
            link.HorizontalContentAlignment = HorizontalAlignment.Left;
            link.ToolTip = "Open " + title;
            DockPanel.SetDock(link, Dock.Left);
            panel.Children.Add(link);
            if (queued)
            {
                DockPanel.SetDock(_stop, Dock.Right);
                panel.Children.Add(_stop);
            }
            _pausedBadge = new ContentControl { Style = V.StyleOf("PausedBadge"), Margin = V.Space(left: 12), Visibility = Visibility.Collapsed };
            DockPanel.SetDock(_pausedBadge, Dock.Left);
            panel.Children.Add(_pausedBadge);
            _detail = V.Text("");
            _detail.TextTrimming = TextTrimming.CharacterEllipsis;
            _detail.Margin = V.Space(left: 12, right: 12);
            _detail.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(_detail);
            Child = new StackPanel { Children = { panel, _meter } };
        }

        internal void Waiting(string title, int position, Action start, Action remove, string blockedReason)
        {
            if (_start == null)
            {
                _start = V.Button(Words.Get("Start now"), (s, e) => start(), "Ghost");
                _start.Padding = V.Space(8, 2, 8, 2);
                DockPanel.SetDock(_start, Dock.Right);
                var panel = _panel;
                panel.Children.Insert(panel.Children.IndexOf(_stop) + 1, _start);
            }
            _start.IsEnabled = blockedReason == null;
            _start.ToolTip = blockedReason ?? "Run this job now";
            Update($"Queued #{position}   {title}", remove, false);
            _stop.Content = Words.Get("Remove");
            AutomationProperties.SetName(_stop, "Remove " + title + " from queue");
        }

        internal PartsBar AddDriveMap(out TextBlock latest)
        {
            var panel = _panel;
            panel.Children.Remove(_detail);
            var stack = new StackPanel { Margin = _detail.Margin };
            _detail.Margin = new Thickness(0);
            stack.Children.Add(_detail);
            var map = new DockPanel();
            var bar = new PartsBar { Width = 140, Height = 7, Margin = V.Space(right: 10),
                ToolTip = Words.Get("Search progress and locations of files found") };
            map.Children.Add(bar);
            latest = V.Text("", "Caption");
            latest.TextTrimming = TextTrimming.CharacterEllipsis;
            map.Children.Add(latest);
            stack.Children.Add(map);
            panel.Children.Add(stack);
            return bar;
        }

        internal void Report(string text, double fraction, string stopLabel = null)
        {
            _meter.Visibility = Queued ? Visibility.Collapsed : Visibility.Visible;
            _meter.IsIndeterminate = fraction < 0;
            _time = _estimate.Update(fraction, Paused || _stopping || text?.Contains(" left") == true);
            _meter.Value = Math.Max(0, Math.Min(1, fraction));
            AutomationProperties.SetName(_stop, (stopLabel ?? "Stop " + _title) + ", " + text);
            _text = text;
            ShowDetail();
        }

        string _text = "";
        bool _stopping;

        // a round Stop has no words to turn into "Stopping…": the line beside it says so
        void ShowDetail()
        {
            string shown = _stopping && !Queued ? "Stopping…   " + _text : _text;
            if (_time.Length != 0 && !_stopping && !Paused) shown = _time + "  ·  " + shown;
            _detail.Text = shown;
            _detail.ToolTip = shown;
        }

        internal void SetStopping(bool stopping, string stopLabel = null)
        {
            _stop.IsEnabled = !stopping;
            _stop.Content = stopping ? Words.Get("Stopping…") : stopLabel ?? "Stop";
            if (Queued) return;
            _stop.ToolTip = stopping ? Words.Get("Stopping…") : stopLabel ?? "Stop " + _title;
            _stopping = stopping;
            Loading.SetHeld(_meter, stopping || Paused);
            if (stopping) _pauseButton.IsEnabled = false;
            ShowDetail();
        }

        /// <summary>
        /// The job's text, its Stop (null: it cannot be stopped) and its Pause: <paramref name="pause"/> for a job that
        /// can be paused; otherwise <paramref name="noPause"/>, why it cannot, which the greyed button says.
        /// </summary>
        internal void Update(string text, Action stop, bool stopping, double fraction = -1, string stopLabel = null,
            WorkPause pause = null, string noPause = null)
        {
            Report(text, fraction, stopLabel);
            _requestStop = stop;
            _stop.Visibility = stop != null ? Visibility.Visible : Queued ? Visibility.Collapsed : Visibility.Hidden;
            if (!Queued)
            {
                Watch(stop != null ? pause : null);
                _pauseButton.Visibility = stop != null && (pause != null || noPause != null) ? Visibility.Visible : Visibility.Hidden;
                // with a pause, its words (Content, through the style) are the tooltip; without, why not
                if (pause == null) _pauseButton.ToolTip = noPause;
                else _pauseButton.ClearValue(ToolTipProperty);
            }
            SetStopping(stopping, stopLabel);
            if (!Queued) _pauseButton.IsEnabled = _pause != null && !stopping;
            ShowPaused();
        }

        void RequestStop()
        {
            _requestStop?.Invoke();
            // stopped, a paused job carries on only as far as its next check of the stop
            _pause?.Set(false);
        }

        /// <summary>Lets the job carry on if it is paused: nothing would be left on screen to resume it.</summary>
        internal void Release() => _pause?.Set(false);

        internal void DetachPause() => Watch(null);

        void Watch(WorkPause pause)
        {
            if (pause == _pause) return;
            if (_pause != null) _pause.Changed -= PauseChanged;
            _pause = pause;
            if (_pause != null) _pause.Changed += PauseChanged;
        }

        void PauseChanged()
        {
            if (Dispatcher.CheckAccess()) ShowPaused();
            else Dispatcher.BeginInvoke((Action)ShowPaused);
        }

        void PauseToggled(object sender, RoutedEventArgs e)
        {
            if (_pause == null || _pause.Paused == (_pauseButton.IsChecked == true)) return;
            _pause.Set(_pauseButton.IsChecked == true);
        }

        /// <summary>Paused, the row says so in amber: a pause sign where its spinner turned, and a Paused badge by
        /// its name; its Pause button shows Play.</summary>
        void ShowPaused()
        {
            if (Queued) return;
            bool paused = Paused;
            bool changed = paused != (_pausedBadge.Visibility == Visibility.Visible);
            _pauseButton.IsChecked = paused;
            _pauseButton.Content = (paused ? "Resume " : "Pause ") + _title;
            AutomationProperties.SetName(_pauseButton, (paused ? "Resume " : "Pause ") + _title);
            _indicator.Visibility = paused ? Visibility.Hidden : Visibility.Visible;
            _pausedMark.Visibility = _pausedBadge.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
            if (changed)
            {
                Loading.SetHeld(_meter, paused || _stopping);
                _estimate.Reset();
                _time = "";
                ShowDetail();
                PauseStateChanged?.Invoke();
            }
        }
    }
}
