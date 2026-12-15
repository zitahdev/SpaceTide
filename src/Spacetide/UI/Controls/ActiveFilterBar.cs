using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    public sealed class ActiveFilterBar : DockPanel
    {
        (string Text, Action Remove, string Details)[] _shown = Array.Empty<(string, Action, string)>();
        readonly OverflowGroup _filters = new OverflowGroup { MenuTip = Words.Get("View or remove individual filters") };

        public ActiveFilterBar()
        {
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Center;
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
            KeyboardNavigation.SetTabIndex(_filters, 0);
            Visibility = Visibility.Collapsed;
            _filters.FillMenu = FilterMenu;
            _filters.More.MinHeight = 28;
            _filters.More.Padding = V.Space(9, 0, 9, 2);
            _filters.More.Margin = V.Space(right: 8);
        }

        void FilterMenu(ItemCollection items)
        {
            foreach (var filter in _shown)
            {
                if (string.IsNullOrEmpty(filter.Text)) continue;
                var label = V.Text("Remove " + filter.Text);
                label.MaxWidth = 340;
                var item = new MenuItem { Header = label, ToolTip = filter.Details ?? filter.Text };
                System.Windows.Automation.AutomationProperties.SetName(item, label.Text);
                item.Click += (s, e) => filter.Remove();
                items.Add(item);
            }
        }

        internal void Show(Action clear, params (string Text, Action Remove, string Details)[] filters)
        {
            if (SameFilters(filters)) return;
            _shown = filters;
            Children.Clear();
            _filters.Items.Clear();
            int count = 0;
            foreach (var filter in filters)
            {
                if (string.IsNullOrEmpty(filter.Text)) continue;
                if (count++ == 0)
                {
                    var label = V.Text(Words.Get("Filtered by"), "Caption");
                    label.VerticalAlignment = VerticalAlignment.Center;
                    label.Margin = V.Space(left: 2, right: 10);
                    _filters.Items.Add(label);
                }
                _filters.Items.Add(V.FilterChip(filter.Text, filter.Remove, filter.Details));
            }
            if (count == 0)
            {
                Visibility = Visibility.Collapsed;
                return;
            }
            _filters.Label = count == 1 ? Words.Get("1 active filter") : $"{count} active filters";
            var reset = V.Button(Words.Get("Clear filters"), (s, e) => clear(), "LinkButton");
            reset.VerticalAlignment = VerticalAlignment.Center;
            reset.Margin = V.Space(left: 4);
            SetDock(reset, Dock.Right);
            KeyboardNavigation.SetTabIndex(reset, 1);
            Children.Add(reset);
            Children.Add(_filters);
            Visibility = Visibility.Visible;
        }

        bool SameFilters((string Text, Action Remove, string Details)[] filters)
        {
            if (_shown.Length != filters.Length) return false;
            for (int i = 0; i < filters.Length; i++)
                if (_shown[i].Text != filters[i].Text || _shown[i].Details != filters[i].Details) return false;
            return true;
        }
    }
}
