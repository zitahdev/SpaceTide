using System;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    // Inventory pages open with the whole PC, including items whose location is unknown.
    public sealed class LocationFilter : WrapPanel
    {
        readonly LocationButton _picker = new LocationButton();
        readonly Button _clear = new Button { Content = Words.Get("Show all"), ToolTip = Words.Get("Show all locations on this PC"), Margin = V.Space(left: 8) };
        internal string[] Paths { get; private set; } = Array.Empty<string>();
        internal string Target { get; private set; }
        readonly bool _drivesOnly;
        public event EventHandler Changed;

        public LocationFilter() : this(false) { }

        internal LocationFilter(bool drivesOnly)
        {
            _drivesOnly = drivesOnly;
            Children.Add(_picker);
            Children.Add(_clear);
            _picker.Click += (s, e) => Choose();
            _clear.Click += (s, e) => SetTarget(null);
            SetTarget(null);
        }

        internal async void Choose()
        {
            string target = await ScanSetDialog.AskAsync(Window.GetWindow(this), Target, _drivesOnly ? LocationUse.Drives : LocationUse.Filter);
            if (target == null) return;
            SetTarget(target);
        }

        internal void SetTarget(string target)
        {
            if (_drivesOnly && !string.IsNullOrEmpty(target))
                target = ScanSet.Canonical(Array.ConvertAll(ScanSet.Parts(target), p => VolumeInfo.GetVolumeRoot(Safety.RealPath(p) ?? p)));
            // The whole-PC inventory includes apps whose installation path is unknown.
            if (!_drivesOnly && ScanSet.IsSet(target) && LocationButton.CoversThisPc(target)) target = null;
            Target = target;
            Paths = ScanSet.Parts(target);
            if (Paths.Length == 0) _picker.SetSummary(_drivesOnly ? Words.Get("All drives") : Words.Get("All locations"), _drivesOnly ? Words.Get("Filter physical drives by volume") : Words.Get("Filter by installation location"));
            else _picker.SetTarget(target);
            _clear.Visibility = Paths.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
