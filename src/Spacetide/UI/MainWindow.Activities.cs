using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        readonly List<BusyCard> _cards = new List<BusyCard>();
        readonly Dictionary<Loading, ToolActivity> _loads = new Dictionary<Loading, ToolActivity>();
        readonly Dictionary<Loading, string> _shortLoads = new Dictionary<Loading, string>();
        DispatcherTimer _loadDelay;
        string _scanPage;
        bool _scanInExplore;
        bool ScanAlsoInExplore => _scanPage != null && _scanPage != "explore" && ActiveScan != null && AppState.I.Tree?.LiveSession == ActiveScan;
        bool _expandedActivities = true;

        internal string CurrentPage => _current;
        internal void ApplyTaskAnimation()
        {
            var s = Settings.Current;
            Application.Current.Resources["TaskAnimationChoice"] = s.Animation;
            Application.Current.Resources["ProgressMotionChoice"] = s.ProgressStyle != BarMotion.Automatic ? s.ProgressStyle :
                s.Animation == TaskAnimation.Still ? BarMotion.Still : BarMotion.Sweep;
        }

        void TaskAnimation_Click(object sender, RoutedEventArgs e)
        {
            ShowView("settings");
            GetView<Views.SettingsView>("settings").ShowTaskAnimation();
        }

        bool HoldingResults => _cards.Any(card => card.HoldsResults);
        internal bool HasActiveWork => IsBusy || ToolActivities.Children.Count > 0 || _slots.Count > 0 || _shortLoads.Count > 0;

        void PageLoadChanged(string page, Loading load, bool started)
        {
            if (IsClosed) return;
            if (started)
            {
                // Typing a query can start and finish a preview between two paints. Give it its
                // in-page bar immediately and reserve a footer row only for longer reads.
                _shortLoads.Add(load, page);
                if (_loadDelay == null)
                {
                    _loadDelay = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(240) };
                    _loadDelay.Tick += (s, e) =>
                    {
                        _loadDelay.Stop();
                        foreach (var pending in _shortLoads)
                        {
                            var row = AddActivity(pending.Value);
                            row.Update(pending.Key.Activity, null, false);
                            _loads.Add(pending.Key, row);
                        }
                        _shortLoads.Clear();
                        RefreshActivityCounts();
                    };
                }
                if (!_loadDelay.IsEnabled) _loadDelay.Start();
            }
            else if (_shortLoads.Remove(load))
            {
                if (_shortLoads.Count == 0) _loadDelay.Stop();
            }
            else if (_loads.TryGetValue(load, out var row))
            {
                _loads.Remove(load);
                RemoveActivity(row);
            }
        }

        /// <summary>A task's card over its page, and its row in the footer.  A task that can be stopped has a Pause beside
        /// Stop: <paramref name="pause"/>, which its workers wait at between files, or, for one that cannot pause,
        /// <paramref name="noPause"/>: why not, on the greyed button.</summary>
        internal BusyCard ShowBusy(string page, string text, Action cancel = null, string cancelLabel = "Cancel", bool holdsResults = true,
            WorkPause pause = null, string noPause = null)
        {
            var row = AddActivity(page);
            BusyCard card = null;
            card = new BusyCard(page, text, cancel, cancelLabel, holdsResults, () =>
            {
                _cards.Remove(card);
                RemoveActivity(row);
                ShowCurrentCard();
            }, pause, noPause);
            void Report() => row.Update(card.Summary, card.Stop, card.Stopping, card.BusyProgress.IsIndeterminate ? -1 : card.BusyProgress.Value,
                pause: card.Pause, noPause: card.NoPause);
            card.Changed += Report;
            Report();
            _cards.Add(card);
            ShowCurrentCard();
            RefreshActivityCounts();
            return card;
        }

        void ShowCurrentCard()
        {
            var card = _cards.LastOrDefault(c => c.Page == _current);
            BusyOverlay.Content = card;
            BusyOverlay.Visibility = card == null ? Visibility.Collapsed : Visibility.Visible;
            // The originating pane stays protected even when the keyboard previously had focus in it.
            ViewHost.IsEnabled = card == null;
            PageLocation.IsEnabled = card == null;
            NavTools.IsEnabled = card == null;
        }

        ToolActivity AddActivity(string page, string key = null, bool queued = false)
        {
            var row = new ToolActivity(key, page, _navMap[page].Content.ToString(), queued, () => ShowView(page));
            if (!queued) row.PauseStateChanged += RefreshActivityCounts;
            int index = ToolActivities.Children.Count;
            if (!queued)
                while (index > 0 && ((ToolActivity)ToolActivities.Children[index - 1]).Queued) index--;
            ToolActivities.Children.Insert(index, row);
            return row;
        }

        internal ToolActivity StartActivity(string page, string title, Action stop, WorkPause pause = null, string noPause = null)
        {
            var row = AddActivity(page);
            row.Update(title, () =>
            {
                row.SetStopping(true);
                stop();
            }, false, pause: pause, noPause: noPause);
            RefreshActivityCounts();
            return row;
        }

        internal void RemoveActivity(ToolActivity row)
        {
            row.PauseStateChanged -= RefreshActivityCounts;
            row.DetachPause();
            ToolActivities.Children.Remove(row);
            RefreshActivityCounts();
        }

        internal void ShowToolActivity(FrameworkElement owner, string page, string text, Action stop = null,
            bool stopping = false, string operation = null, double fraction = -1, int? recoveryDrives = null, string stopLabel = null,
            WorkPause pause = null, string noPause = null)
        {
            if (IsClosed || !_views.TryGetValue(page, out var view) || view != owner) return;
            string key = operation ?? page;
            var row = ToolActivities.Children.OfType<ToolActivity>().FirstOrDefault(a => a.Page == page && a.Key == key);
            if (text == null)
            {
                if (row != null) RemoveActivity(row);
                return;
            }
            if (_slots.Any(slot => slot.Waiting && slot.Page == page && slot.Key == key)) return;
            if (row == null || row.RecoveryDrives != recoveryDrives)
            {
                row ??= AddActivity(page, key);
                row.RecoveryDrives = recoveryDrives;
                RefreshActivityCounts();
            }
            row.Update(text, stop, stopping, fraction, stopLabel, pause, noPause);
        }

        void TrackScan(string page)
        {
            _scanPage = page;
            RefreshActivityCounts();
        }

        void RefreshActivityCounts()
        {
            if (IsClosed) return;
            int running = 0, paused = 0, waiting = 0, recovery = 0, drives = 0;
            bool scanPaused = _progress?.Pause?.Paused == true;
            _scanInExplore = ScanAlsoInExplore;
            foreach (var entry in _navMap)
            {
                bool ownsScan = entry.Key == _scanPage;
                int active = ownsScan && !scanPaused ? 1 : 0, held = ownsScan && scanPaused ? 1 : 0, queued = 0;
                foreach (ToolActivity row in ToolActivities.Children)
                {
                    if (row.Page != entry.Key) continue;
                    if (row.Queued) queued++;
                    else if (row.Paused) held++;
                    else
                    {
                        active++;
                        if (row.RecoveryDrives is int n) { recovery++; drives += n; }
                    }
                }
                running += active;
                paused += held;
                waiting += queued;
                // The results can be open in Explore while the task belongs to another section.
                if (entry.Key == "explore" && _scanInExplore)
                {
                    if (scanPaused) held++;
                    else active++;
                }
                int count = active + held + queued;
                var nav = entry.Value;
                string status = Counts(active, held, queued);
                if (AutomationProperties.GetItemStatus(nav) == status) continue;
                AutomationProperties.SetItemStatus(nav, status);
                nav.SetValue(Loading.PendingProperty, count);
                nav.SetValue(Loading.ActivityProperty, active > 0 ? (held > 0 ? "Mixed" : "Running")
                    : held > 0 ? "Paused" : queued > 0 ? "Queued" : "");
                nav.Visibility = count > 0 || !Settings.Current.Simple || entry.Key == _current || _opened.Contains(entry.Key) ||
                    Array.IndexOf(MainTools, entry.Key) >= 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            string summary;
            if (recovery > 0)
            {
                summary = recovery == 1 ? Words.Get("1 recovery task") : $"{recovery} recovery tasks";
                if (drives > 0) summary += drives == 1 ? " on 1 active drive" : $" across {drives} active drives";
                if (running > recovery) summary += $", {running - recovery} other running";
                if (paused > 0) summary += $", {paused} paused";
                if (waiting > 0) summary += $", {waiting} queued";
            }
            else summary = Counts(running, paused, waiting);
            ActivityTotal.Text = summary;
            int total = running + paused + waiting;
            ActivityButton.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (total == 0 && _slots.Count == 0) _expandedActivities = true;
            var details = _expandedActivities ? Visibility.Visible : Visibility.Collapsed;
            ScanDetailsHost.Visibility = ToolDetailsHost.Visibility = details;
            ActivityChevron.Data = Visuals.Icon(_expandedActivities ? "IcChevronDown" : "IcChevronRight");
            ActivityButton.ToolTip = _expandedActivities ? Words.Get("Hide activity details") : Words.Get("Show activity details");
            AutomationProperties.SetName(ActivityButton, ActivityTotal.Text + ". " + ActivityButton.ToolTip);
        }

        static string Counts(int running, int paused, int queued)
        {
            string summary = running > 0 ? $"{running} running" : "";
            if (paused > 0) summary += (summary.Length > 0 ? ", " : "") + $"{paused} paused";
            if (queued > 0) summary += (summary.Length > 0 ? ", " : "") + $"{queued} queued";
            return summary;
        }

        void ActivityButton_Click(object sender, RoutedEventArgs e)
        {
            _expandedActivities = !_expandedActivities;
            RefreshActivityCounts();
        }

        void CloseActivityList()
        {
            _loadDelay?.Stop();
            foreach (var stop in _additionalScans.Values.ToArray()) stop.Cancel();
            foreach (var slot in _slots.ToArray()) if (slot.Waiting) slot.Remove();
            foreach (var view in _views.Values) Loading.Observe(view, null);
        }
    }
}
