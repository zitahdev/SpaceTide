using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        Button _filterChip;
        TextBlock _filterChipText;
        string _chartExclusions;

        static ItemFilter Filters => Settings.Current.ExploreFilter;

        /// <summary>What the footer says of the filters, or null while it says nothing (checks).</summary>
        internal string FilterChipText => _filterChip?.Visibility == Visibility.Visible ? _filterChipText.Text : null;

        /// <summary>
        /// A button in the folder list's footer while Explore's filters are set: how much they hide, and a menu to edit,
        /// pause or clear them.  Hidden when no filter is set.
        /// </summary>
        void AddFilterChip()
        {
            _filterChipText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var arrow = V.Icon("IcChevronDown", 9, V.Res("Text2"));
            arrow.Margin = V.Space(left: 7, top: 1);
            _filterChip = new Button
            {
                ClickMode = ClickMode.Press, Padding = V.Space(9, 0, 9, 2), MinHeight = 28, Margin = V.Space(0, 2, 16, 2),
                ToolTip = Words.Get("Explore leaves out what the filters hide. Other pages show every file."),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _filterChipText, arrow } },
            };
            AutomationProperties.SetAutomationId(_filterChip, "ExploreFilters");
            _filterChip.Click += (s, e) => ToggleMenu(_filterChip, () =>
            {
                var menu = new ContextMenu();
                AddFilterChoices(menu.Items);
                return menu;
            });
            var footer = (Panel)ShowEmptyFolders.Parent;
            footer.Children.Insert(footer.Children.IndexOf(ShowEmptyFolders), _filterChip);
            void Update() => UpdateFilterChip();
            // while the page is shown: the scan or the filters changed
            _filterChip.Loaded += (s, e) =>
            {
                S.TreeChanged += Update;
                S.DataChanged += Update;
                UpdateFilterChip();
            };
            _filterChip.Unloaded += (s, e) =>
            {
                S.TreeChanged -= Update;
                S.DataChanged -= Update;
            };
            UpdateFilterChip();
        }

        void UpdateFilterChip()
        {
            if (_filterChip == null) return;
            var f = Filters;
            var tree = S.Tree;
            string exclusions = null;
            _filterChip.Visibility = f.RuleCount > 0 && tree != null ? Visibility.Visible : Visibility.Collapsed;
            if (_filterChip.Visibility == Visibility.Visible)
            {
                bool invalid = !f.Paused && f.Problem() != null;
                string text = f.Paused ? Words.Get("Filters paused") :
                    invalid ? Words.Get("Filters need fixing") :
                    tree.FilteredFrom == null ? Words.Get("Filters apply when the scan finishes") :
                    tree.FilteredFiles == 0 ? Words.Get("Filters hide nothing here") :
                    $"Filters hide {tree.FilteredFiles:N0} {(tree.FilteredFiles == 1 ? "file" : "files")} ({Format.Bytes(tree.FilteredBytes)})";
                _filterChipText.Text = text;
                AutomationProperties.SetName(_filterChip, text);
                if (!f.Paused && !invalid && tree.FilteredFrom != null) exclusions = text;
            }
            if (exclusions == _chartExclusions) return;
            _chartExclusions = exclusions;
            void Clear() => SetFilters(Filters.Clear);
            ChartFilters.Show(Clear, (exclusions == null ? null : "Explore rules", Clear, exclusions));
        }

        /// <summary>The Filters submenu of Tree options.</summary>
        MenuItem FiltersMenu()
        {
            var filters = new MenuItem { Header = Words.Get("Filters") };
            AddFilterChoices(filters.Items);
            return filters;
        }

        /// <summary>Edit the filters on the Settings page, and pause or clear them when any are set.</summary>
        void AddFilterChoices(ItemCollection items)
        {
            var f = Filters;
            Choice(items, Words.Get("Edit filters…"), () =>
            {
                if (!(Window.GetWindow(this) is MainWindow main)) return;
                main.ShowView("settings");
                main.GetView<SettingsView>("settings").ShowExploreFilters();
            });
            if (f.RuleCount == 0) return;
            Choice(items, Words.Get("Pause filters"), () => SetFilters(() => f.Paused = !f.Paused), f.Paused);
            Choice(items, Words.Get("Clear filters"), () => SetFilters(f.Clear));
        }

        void SetFilters(System.Action change)
        {
            change();
            Settings.Current.Save();
            ExploreScope.I.FiltersChanged();
            UpdateFilterChip();
        }
    }
}
