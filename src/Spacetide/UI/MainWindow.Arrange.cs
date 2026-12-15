using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        readonly Dictionary<FrameworkElement, (Action<bool> Show, Action Reset)> _sections =
            new Dictionary<FrameworkElement, (Action<bool>, Action)>();
        internal bool Arranging { get; private set; }

        // Pages are cached. Only the visible page participates, including when its content changes in place.
        internal static void RegisterLayout(FrameworkElement host, Action<bool> show, Action reset)
        {
            MainWindow owner = null;
            void Update()
            {
                var window = host.IsVisible && host.IsLoaded ? GetWindow(host) as MainWindow : null;
                if (window == owner) return;
                if (owner != null)
                {
                    owner._sections.Remove(host);
                    if (owner.Arranging) show(false);
                    if (owner._sections.Count == 0)
                    {
                        owner.SetArranging(false);
                        owner.ArrangePage.Visibility = Visibility.Collapsed;
                    }
                }
                owner = window;
                if (owner == null) return;
                owner._sections[host] = (show, reset);
                if (!owner.Arranging) owner.ArrangePage.Visibility = Visibility.Visible;
                owner.ArrangePage.ToolTip = ArrangeInstructions;
                if (owner.Arranging) show(true);
            }
            host.Loaded += (s, e) => Update();
            host.Unloaded += (s, e) => Update();
            host.IsVisibleChanged += (s, e) => Update();
        }

        internal void SetArranging(bool on)
        {
            Arranging = on && _sections.Count != 0;
            ArrangeBar.Visibility = Arranging ? Visibility.Visible : Visibility.Collapsed;
            NavigationBand.Visibility = Arranging ? Visibility.Collapsed : Visibility.Visible;
            ArrangePage.Visibility = Arranging || _sections.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            ArrangeHint.Text = ArrangeInstructions;
            foreach (var group in _sections.Values.ToArray()) group.Show(Arranging);
            if (Arranging) FinishArrangement.Focus();
            else if (ArrangeBar.IsKeyboardFocusWithin) ArrangePage.Focus();
        }

        internal const string ArrangeInstructions = "Drag a section or use the arrow keys. Changes save automatically.";

        void ArrangePage_Click(object sender, RoutedEventArgs e) => SetArranging(sender == ArrangePage);

        void ResetArrangement_Click(object sender, RoutedEventArgs e)
        {
            foreach (var group in _sections.Values.ToArray()) group.Reset();
            Settings.Current.Save();
        }
    }
}
