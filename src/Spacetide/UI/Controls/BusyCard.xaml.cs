using System;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    // One card per operation. Late dispatcher callbacks can only update the card they started with.
    internal partial class BusyCard : UserControl, IDisposable
    {
        readonly ProgressEstimate _estimate = new ProgressEstimate();
        bool _unknown = true;
        readonly Action _cancel;
        Action _closed;
        internal event Action Changed;
        internal readonly string Page;
        internal readonly bool HoldsResults;
        /// <summary>The task's Pause (null when it cannot pause: then <see cref="NoPause"/> says why).</summary>
        internal readonly WorkPause Pause;
        internal readonly string NoPause;
        internal bool Stopping { get; private set; }
        internal Action Stop => _cancel == null ? null : (Action)RequestStop;
        internal string Summary => BusyText.Text + (BusyPercent.Text.Length == 0 ? "" : " (" + BusyPercent.Text + ")") +
            BusyTime.Text + (BusyDetail.Text.Length == 0 ? "" : "  " + BusyDetail.Text.Replace('\n', ' '));

        internal BusyCard(string page, string text, Action cancel, string cancelLabel, bool holdsResults, Action closed,
            WorkPause pause = null, string noPause = null)
        {
            InitializeComponent();
            Page = page;
            HoldsResults = holdsResults;
            _cancel = cancel;
            _closed = closed;
            Pause = cancel == null ? null : pause;
            NoPause = noPause;
            BusyText.Text = text;
            BusyCancel.Content = cancelLabel;
            BusyCancel.Visibility = cancel == null ? Visibility.Collapsed : Visibility.Visible;
            BusyPause.Visibility = cancel != null && (Pause != null || noPause != null) ? Visibility.Visible : Visibility.Collapsed;
            BusyPause.IsEnabled = Pause != null;
            // (with a pause, its words - Pause or Resume - are the tooltip, through the style)
            if (Pause == null) BusyPause.ToolTip = noPause;
            if (Pause != null) Pause.Changed += PauseChanged;
            ShowPaused();
        }

        internal void Update(string text, double fraction, string detail = null)
        {
            if (text != null) BusyText.Text = text;
            _unknown = fraction < 0;
            BusyProgress.IsIndeterminate = _unknown && Pause?.Paused != true;
            string time = _estimate.Update(fraction, Stopping || Pause?.Paused == true);
            BusyTime.Text = time.Length > 0 && !(detail?.Contains(" left") ?? false) &&
                !BusyText.Text.Contains(" left") ? "  ·  " + time : "";
            BusyProgress.Value = Math.Max(0, Math.Min(1, fraction));
            BusyPercent.Text = fraction < 0 ? "" : BusyProgress.Value.ToString("P0");
            BusyDetail.Text = detail ?? "";
            Changed?.Invoke();
        }

        internal PartsBar Bar
        {
            get { BusyParts.Visibility = Visibility.Visible; return BusyParts; }
        }

        internal void BarSays(string text)
        {
            BusyPartsText.Text = text ?? "";
        }

        void BusyCancel_Click(object sender, RoutedEventArgs e) => RequestStop();

        void BusyPause_Toggled(object sender, RoutedEventArgs e)
        {
            if (Pause == null || Pause.Paused == (BusyPause.IsChecked == true)) return;
            Pause.Set(BusyPause.IsChecked == true);
        }

        void PauseChanged()
        {
            if (Dispatcher.CheckAccess()) ShowPaused();
            else Dispatcher.BeginInvoke((Action)ShowPaused);
        }

        /// <summary>Paused, the card says so in amber, as the task's row in the footer does: a pause sign where the
        /// spinner turned, and a Paused badge at the start of its bar, which stays where the task got to.</summary>
        void ShowPaused()
        {
            bool paused = Pause?.Paused == true;
            BusyPause.IsChecked = paused;
            BusyPause.Content = paused ? Words.Get("Resume") : Words.Get("Pause");
            BusySpinner.Visibility = paused ? Visibility.Hidden : Visibility.Visible;
            BusyPausedMark.Visibility = BusyPausedBadge.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
            BusyProgress.IsIndeterminate = _unknown && !paused;
            Loading.SetHeld(BusyProgress, paused || Stopping);
            _estimate.Reset();
            BusyTime.Text = "";
            Changed?.Invoke();
        }

        void RequestStop()
        {
            if (Stopping || _closed == null) return;
            Stopping = true;
            BusyTime.Text = "";
            Loading.SetHeld(BusyProgress, true);
            BusyCancel.IsEnabled = BusyPause.IsEnabled = false;
            BusyCancel.Content = Words.Get("Stopping…");
            Changed?.Invoke();
            _cancel?.Invoke();
            // stopped, a paused task carries on only as far as its next check of the stop
            Pause?.Set(false);
        }

        public void Dispose()
        {
            var close = _closed;
            _closed = null;
            Changed = null;
            if (Pause != null) Pause.Changed -= PauseChanged;
            close?.Invoke();
        }
    }
}
