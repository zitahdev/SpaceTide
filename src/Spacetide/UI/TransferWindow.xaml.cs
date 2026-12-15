using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Copy;

namespace Spacetide.UI
{
    /// <summary>Explorer passes the source only. The user chooses a destination and starts the transfer here.</summary>
    internal partial class TransferWindow : Window
    {
        readonly bool _move;
        readonly string _source;
        readonly ProgressEstimate _estimate = new ProgressEstimate();
        readonly WorkPause _pause = new WorkPause();
        CancellationTokenSource _stop;
        bool _finished;

        internal TransferWindow(string source, bool move)
        {
            InitializeComponent();
            _move = move;
            _source = source;
            Caption.Text = move ? Words.Get("Move") : Words.Get("Copy");
            Go.Content = Caption.Text;
            Title = Caption.Text + " with SpaceTide";
            Headline.Text = Path.GetFileName(source);
            Headline.ToolTip = Origin.Text = source;
            Origin.ToolTip = source;
            if (move)
            {
                Mark.Data = (System.Windows.Media.Geometry)FindResource("IcArrowRight");
                Verify.Content = Words.Get("Verify each copy before removing the original");
                Verify.IsEnabled = false;
            }
            Loaded += (s, e) => Destination.Focus();
        }

        void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        void Browse(object sender, RoutedEventArgs e)
        {
            string folder = FolderPicker.Pick(this, Words.Get("Choose a destination folder"));
            if (folder != null) Destination.Text = folder;
        }

        void DestinationChanged(object sender, RoutedEventArgs e)
        {
            if (Go == null) return;
            Go.IsEnabled = !string.IsNullOrWhiteSpace(Destination.Text);
            Problem.Visibility = Visibility.Collapsed;
        }

        void WindowKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Destination.IsKeyboardFocused && Go.IsVisible && Go.IsEnabled)
            {
                e.Handled = true;
                Start(Go, e);
                return;
            }
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        }

        void Dismiss(object sender, RoutedEventArgs e) => Close();

        void ClosingWindow(object sender, CancelEventArgs e)
        {
            if (_stop == null) return;
            // The worker may still be checking a copy or finishing a move. Let it report the actual outcome.
            e.Cancel = true;
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
            _pause.Set(false);
            Cancel.IsEnabled = Pause.IsEnabled = false;
            Estimate.Text = Words.Get("Stopping…");
        }

        void TogglePause(object sender, RoutedEventArgs e)
        {
            _pause.Set(!_pause.Paused);
            Pause.Content = _pause.Paused ? Words.Get("Resume") : Words.Get("Pause");
            _estimate.Reset();
            Estimate.Text = _pause.Paused ? Words.Get("Paused") : "";
        }

        void BeginProgress(string target)
        {
            Choices.Visibility = Go.Visibility = Visibility.Collapsed;
            Meter.Visibility = Visibility.Visible;
            Bar.IsIndeterminate = true;
            Headline.Text = _move ? Words.Get("Preparing to move") : Words.Get("Preparing to copy");
            Origin.Text = Path.GetFileName(_source) + "  →  " + target;
            Origin.ToolTip = _source + "\n" + target;
            Count.Text = Words.Get("Checking files and available space…");
            Cancel.Content = Words.Get("Stop");
        }

        void Display(string title, double fraction, string count, string speed, string estimate)
        {
            Headline.Text = title;
            Bar.IsIndeterminate = fraction < 0;
            Bar.Value = Math.Max(0, fraction);
            Percent.Text = fraction < 0 ? "" : $"{Math.Floor(fraction * 100):0}%";
            Count.Text = count;
            Speed.Text = speed;
            Estimate.Text = estimate;
        }

        void Finish(string title, string text)
        {
            _finished = true;
            Headline.Text = title;
            Meter.Visibility = Pause.Visibility = Visibility.Collapsed;
            Summary.Visibility = Visibility.Visible;
            Report.Text = text;
            Estimate.Text = Percent.Text = "";
            Cancel.Content = Words.Get("Close");
            Cancel.IsEnabled = true;
            Cancel.Focus();
        }

        async void Start(object sender, RoutedEventArgs e) => await Transfer();

        async Task Transfer()
        {
            if (_stop != null || _finished) return;
            string target = Destination.Text.Trim().Trim('"');
            if (!ShellIntegration.AbsolutePath(target))
            {
                Problem.Text = @"Choose a folder or enter its full path, such as E:\Backup.";
                Problem.Visibility = Visibility.Visible;
                Destination.Focus();
                return;
            }

            using var stop = _stop = new CancellationTokenSource();
            bool verify = _move || Verify.IsChecked == true;
            BeginProgress(target);
            long listed = 0, size = 0;
            var watch = Stopwatch.StartNew();
            var progress = new CopyProgress();
            CopyPlan plan = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (s, e) =>
            {
                if (stop.IsCancellationRequested || _pause.Paused) return;
                if (plan == null)
                {
                    long files = Interlocked.Read(ref listed);
                    if (files > 0) Count.Text = $"{files:N0} files · {Format.Bytes(Interlocked.Read(ref size))}";
                    return;
                }
                var active = watch.Elapsed - _pause.Held;
                var sample = CopyStatus.Read(plan, progress, active);
                Display(sample.Title, sample.Fraction, sample.Count, sample.Speed,
                    _estimate.Sample(sample.Fraction, active.TotalSeconds, phase: sample.Title));
            };
            timer.Start();
            bool started = false;
            try
            {
                plan = await Task.Run(() => CopyPlan.Make(new[] { _source }, target, CopyClash.Skip,
                    Environment.ProcessorCount, stop.Token, (files, bytes) =>
                    {
                        Interlocked.Exchange(ref listed, files);
                        Interlocked.Exchange(ref size, bytes);
                    }, _move));
                stop.Token.ThrowIfCancellationRequested();
                string room = CopyRun.NoRoom(plan);
                if (room != null) throw new IOException(room);
                Pause.Visibility = Visibility.Visible;
                watch.Restart();
                started = true;
                var result = await Task.Run(() => WorkPause.Run(_pause, () =>
                    CopyRun.Run(plan, new CopyOptions { Move = _move, Verify = verify, Pause = _pause }, stop.Token, progress)));
                var report = CopyStatus.Describe(result, watch.Elapsed - _pause.Held);
                bool incomplete = result.Failed + result.Kept + result.Skipped + result.LinksLeft + result.StreamsLost > 0;
                string title = result.Stopped ? Words.Get("Stopped") : incomplete ? Words.Get("Review the results") : _move ? Words.Get("Move complete") : Words.Get("Copy complete");
                Finish(title, report.Summary + (string.IsNullOrEmpty(report.Details) ? "" : "\n\n" + report.Details));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                Finish("Stopped", started ? Words.Get("Completed transfers are kept. Check the destination before retrying.") : Words.Get("No files were changed."));
            }
            catch (Exception ex)
            {
                if (started || stop.IsCancellationRequested)
                    Finish("Transfer interrupted", ex.Message);
                else
                {
                    Choices.Visibility = Go.Visibility = Problem.Visibility = Visibility.Visible;
                    Meter.Visibility = Visibility.Collapsed;
                    Cancel.Content = Words.Get("Cancel");
                    Cancel.IsEnabled = true;
                    Headline.Text = Path.GetFileName(_source);
                    Origin.Text = _source;
                    Origin.ToolTip = _source;
                    Problem.Text = ex.Message;
                    Destination.Focus();
                }
            }
            finally { timer.Stop(); _stop = null; }
        }
    }
}
