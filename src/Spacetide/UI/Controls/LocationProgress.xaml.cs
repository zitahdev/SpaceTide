using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Spacetide.Core.Scanning;

namespace Spacetide.UI.Controls
{
    // Leave space for results and navigation on the minimum-height window.
    public sealed class ProgressListHeight : IValueConverter
    {
        internal static double ForHeight(double height) => Math.Max(74, Math.Min(176, (height - 420) * 0.36));
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is double height ? ForHeight(height) : 100;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public partial class LocationProgress : UserControl
    {
        LiveScan _scan;
        Row[] _rows;
        public LocationProgress() { InitializeComponent(); }

        internal void Show(LiveScan scan)
        {
            if (scan?.Parts.Length < 2) scan = null;
            if (_scan != scan)
            {
                _scan = scan;
                Rows.ItemsSource = _rows = null;
                Expand(false);
            }
            Visibility = scan == null ? Visibility.Collapsed : Visibility.Visible;
            if (scan == null) return;
            int finished = 0;
            string label = "";
            bool mixed = false;
            foreach (var part in scan.Parts)
            {
                var ready = part.Ready;
                if (ready != null || part.Unavailable) finished++;
                if (mixed) continue;
                string method = MethodLabel(ready, part.Progress);
                if (label.Length == 0) label = method;
                else if (method.Length != 0 && method != label) mixed = true;
            }
            if (mixed) label = Words.Get("Mixed scan methods");
            Summary.Text = (label.Length == 0 ? "" : label + " · ") + $"{finished:N0} of {scan.Parts.Length:N0} locations finished";
            if (_rows != null && Rows.Visibility == Visibility.Visible)
                foreach (var row in _rows) row.Update();
        }

        static string MethodLabel(Core.FileTree ready, ScanProgress progress)
        {
            string method = ready?.ScanMethod ?? progress?.Method;
            return string.IsNullOrEmpty(method) ? "" : method == "Change journal" ? method : Core.Format.ScanName(method);
        }

        void Toggle_Click(object sender, RoutedEventArgs e) => Expand(Rows.Visibility != Visibility.Visible);

        void Expand(bool expanded)
        {
            Rows.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            Chevron.Data = Visuals.Icon(expanded ? "IcChevronDown" : "IcChevronRight");
            if (!expanded || _scan == null) return;
            if (_rows == null) Rows.ItemsSource = _rows = _scan.Parts.Select(p => new Row(p)).ToArray();
            foreach (var row in _rows) row.Update();
        }

        sealed class Row : INotifyPropertyChanged
        {
            readonly LiveScan.Part _part;
            readonly ProgressEstimate _estimate = new ProgressEstimate();
            public bool Held { get; private set; }
            public Row(LiveScan.Part part) { _part = part; }
            public string Path => _part.Path;
            public string Method { get; private set; } = "";
            public string Step { get; private set; }
            public string Elapsed { get; private set; }
            public string Latest { get; private set; }
            public string Detail => Path + "  " + (Method.Length == 0 ? "" : Method + " · ") + Step +
                (string.IsNullOrEmpty(Latest) ? "" : Environment.NewLine + Latest);
            public double Fraction { get; private set; }
            public bool Unknown { get; private set; }
            public string Percent => HasFraction ? Fraction.ToString("P0") : "";
            bool HasFraction { get; set; }
            public Visibility Meter { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;

            internal void Update()
            {
                var progress = _part.Progress;
                string elapsed = progress == null ? "—" : Core.Format.Duration(progress.DriveElapsed);
                string status = _part.Status;
                bool finished = status == "Ready";
                bool paused = status == "Paused";
                bool active = progress != null && !finished && status != "Unavailable";
                string method = MethodLabel(_part.Ready, progress);
                string step = finished ? "Finished" : status;
                if (active && !paused && progress.Phase != "Starting") step = progress.Phase;
                string latest = active ? progress.CurrentPath : "";
                double fraction = active ? progress.Fraction : 0;
                var meter = active ? Visibility.Visible : Visibility.Collapsed;
                string time = _estimate.Update(fraction, paused || !active, step);
                if (time.Length != 0) step += " · " + time;
                bool hasFraction = fraction >= 0;
                bool unknown = !hasFraction && !paused;
                fraction = Math.Max(0, fraction);
                if (Method == method && Step == step && Latest == latest && Elapsed == elapsed && Fraction == fraction &&
                    HasFraction == hasFraction && Unknown == unknown && Meter == meter) return;
                Held = paused;
                Method = method;
                Elapsed = elapsed;
                Step = step;
                Latest = latest;
                Fraction = fraction;
                HasFraction = hasFraction;
                Unknown = unknown;
                Meter = meter;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }
        }
    }
}
