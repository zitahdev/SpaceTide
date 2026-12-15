using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        int _depthRequest;
        bool _buildingDepth;
#if TESTS
        internal int CreatedRows => System.Linq.Enumerable.Count(_rows.Rows.Entries, entry => entry.Row != null);
#endif

        internal void RefreshFolderNames()
        {
            // Keep the virtual tree and its selection. Only realized folders can have a name binding.
            var entries = _rows.Rows.Entries;
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Row is TreeRow row && row.CanOpen) row.RefreshWeight();
        }

        void SyncMeasure()
        {
            var mode = Settings.Current.ExploreMeasure;
            (mode == TreeMeasure.Files ? MetricFiles : mode == TreeMeasure.Percentage ? MetricPercent :
                S.Tree?.Metric == SizeMetric.Logical ? MetricSize : MetricDisk).IsChecked = true;
            _rows.Order = SortOrder(_sort?.Key ?? "size", _sort?.Descending ?? true);
        }

        static void MenuHeading(ItemCollection items, string title)
        {
            var heading = new MenuItem { Header = title };
            heading.SetResourceReference(StyleProperty, "MenuHeading");
            items.Add(heading);
        }

        static MenuItem Choice(ItemCollection items, string text, Action action, bool? selected = null)
        {
            var item = new MenuItem { Header = text, IsCheckable = selected.HasValue, IsChecked = selected == true };
            item.Click += (s, e) => action();
            items.Add(item);
            return item;
        }

        static void ToggleMenu(ButtonBase button, Func<ContextMenu> build) => ButtonMenu.Toggle(button, build);

        static readonly string[] UnitNames = { "Automatic", "Bytes", "KB", "MB", "GB", "TB", "PB" };

        void UpdateTreeSummary()
        {
            var s = Settings.Current;
            string units = s.DisplayUnit == 0 ? "Auto" : UnitNames[s.DisplayUnit];
            if (s.DecimalPlaces >= 0 && s.DisplayUnit != 1)
                units += " (" + s.DecimalPlaces + (s.DecimalPlaces == 1 ? " decimal)" : " decimals)");
            UnitsSummary.Text = units;
            TreeDisplay.MenuTip = $"Columns, size units ({units}) and decimal places";
            ShowEmptyFolders.IsChecked = !s.HideEmptyFolders;
        }
        void Depth_Click(object sender, RoutedEventArgs e)
        {
            if (_buildingDepth) { _rows.CancelDepth(); return; }
            ToggleMenu(DepthButton, DepthMenu);
        }

        ContextMenu DepthMenu()
        {
            var menu = new ContextMenu();
            Choice(menu.Items, Words.Get("Collapse all"), () => _ = ChangeDepth(0));
            for (int i = 1; i <= 5; i++)
            {
                int depth = i;
                Choice(menu.Items, i == 1 ? Words.Get("1 level") : i + " levels", () => _ = ChangeDepth(depth));
            }
            Choice(menu.Items, Words.Get("All levels"), () => _ = ChangeDepth(int.MaxValue));
            return menu;
        }

        internal async Task ChangeDepth(int? levels, bool restoreLive = false)
        {
            _openWhenReady = null;
            int request = ++_depthRequest;
            _buildingDepth = true;
            using var activity = Loading.Begin(this, Words.Get("Updating folder tree"));
            DepthButton.Content = Words.Get("Cancel");
            DepthButton.ToolTip = Words.Get("Cancel tree expansion");
            try
            {
                if (!await _rows.SetDepth(levels, n => DepthButton.ToolTip = $"{n:N0} entries listed. Click to cancel.",
                    () => TreeList.SelectedItem = null, restoreLive)) return;
                SelectVisibleAncestor(clearHiddenSelection: levels.HasValue && !restoreLive && _kind == ChartKind.Treemap);
                _columns.ContentChanged();
            }
            finally
            {
                if (request == _depthRequest)
                {
                    _buildingDepth = false;
                    DepthButton.Content = Words.Get("Expand");
                    DepthButton.ToolTip = Words.Get("Expand the folder tree to a depth, or collapse all folders");
                }
            }
        }

        void SelectVisibleAncestor(bool clearHiddenSelection = false)
        {
            var tree = S.Tree;
            if (tree == null) return;
            int node = S.Selected;
            var row = _rows.Find(node);
            if (row == null && clearHiddenSelection)
            {
                S.Select(-1);
                return;
            }
            while (row == null && node >= 0)
            {
                node = tree.Parent[node];
                row = _rows.Find(node);
            }
            if (row == null) return;
            _suppress = true;
            TreeList.SelectedItem = row;
            _suppress = false;
            if (S.Selected != node)
            {
                S.Select(node);
                if (_kind != ChartKind.Treemap) S.Navigate(tree.IsDir(node) ? node : tree.Parent[node]);
            }
        }

        void RebuildTree()
        {
            if (_rows.Bulk) { _ = ChangeDepth(null); return; }
            _rows.CancelDepth();
            _rows.Rebuild();
            _columns.ContentChanged();
            RevealAndSelect(S.Selected);
            if (TreeList.SelectedItem == null) SelectVisibleAncestor();
        }

        void TreeOptions_Click(object sender, RoutedEventArgs e) => ToggleMenu(TreeOptions, TreeMenu);

        void ShowEmptyFolders_Changed(object sender, RoutedEventArgs e) => SetHideEmptyFolders(ShowEmptyFolders.IsChecked != true);

        internal void SetHideEmptyFolders(bool hide)
        {
            if (Settings.Current.HideEmptyFolders == hide) return;
            Settings.Current.HideEmptyFolders = hide;
            ShowEmptyFolders.IsChecked = !hide;
            Settings.Current.Save();
            RebuildTree();
        }

        internal void SetTreeDetails(bool? free = null, bool? unaccounted = null, bool? links = null)
        {
            var s = Settings.Current;
            s.TreeFreeSpace = free ?? s.TreeFreeSpace;
            s.TreeUnaccounted = unaccounted ?? s.TreeUnaccounted;
            s.TreeHardLinks = links ?? s.TreeHardLinks;
            s.Save();
            RebuildTree();
        }

        void FormatChanged()
        {
            Format.DisplayUnit = Settings.Current.DisplayUnit;
            Format.DecimalPlaces = Settings.Current.DecimalPlaces;
            Settings.Current.Save();
            S.NotifyDataChanged();
        }

        void AddUnitChoices(ItemCollection items)
        {
            var settings = Settings.Current;
            for (int i = 0; i < UnitNames.Length; i++)
            {
                int unit = i;
                Choice(items, UnitNames[i], () => { settings.DisplayUnit = unit; FormatChanged(); }, unit == settings.DisplayUnit);
            }
        }

        MenuItem DecimalPlacesMenu()
        {
            var settings = Settings.Current;
            var places = new MenuItem { Header = Words.Get("Decimal places") };
            for (int i = -1; i <= 3; i++)
            {
                int digits = i;
                Choice(places.Items, i < 0 ? Words.Get("Automatic") : i.ToString(), () => { settings.DecimalPlaces = digits; FormatChanged(); }, digits == settings.DecimalPlaces);
            }
            return places;
        }

        void Units_Click(object sender, RoutedEventArgs e) => ToggleMenu(UnitsButton, () =>
        {
            var menu = new ContextMenu();
            AddUnitChoices(menu.Items);
            menu.Items.Add(new Separator());
            menu.Items.Add(DecimalPlacesMenu());
            return menu;
        });

        void AddDisplayChoices(ItemCollection items, bool includeEmptyFolders)
        {
            var settings = Settings.Current;
            var columns = new MenuItem { Header = Words.Get("Columns") };
            AddColumnChoices(columns.Items);
            items.Add(columns);
            if (includeEmptyFolders)
                Choice(items, Words.Get("Hide empty folders"), () => SetHideEmptyFolders(!settings.HideEmptyFolders), settings.HideEmptyFolders);
            var units = new MenuItem { Header = Words.Get("Units") };
            AddUnitChoices(units.Items);
            items.Add(units);
            items.Add(DecimalPlacesMenu());
        }

        ContextMenu TreeMenu()
        {
            var settings = Settings.Current;
            var menu = new ContextMenu();
            AddDisplayChoices(menu.Items, true);
            menu.Items.Add(new Separator());
            Choice(menu.Items, Words.Get("Show free space"), () => SetTreeDetails(free: !settings.TreeFreeSpace), settings.TreeFreeSpace)
                .ToolTip = Words.Get("Include available space in the size and percentages of each whole drive. Choose Size on disk.");
            Choice(menu.Items, Words.Get("Show unaccounted space"), () => SetTreeDetails(unaccounted: !settings.TreeUnaccounted), settings.TreeUnaccounted)
                .ToolTip = Words.Get("Show space in use outside the files in a completed, unfiltered drive scan. Choose Size on disk.");
            Choice(menu.Items, Words.Get("Show hard links"), () => SetTreeDetails(links: !settings.TreeHardLinks), settings.TreeHardLinks)
                .ToolTip = Words.Get("Mark files with multiple names and list their paths together. Their space is counted once.");
            menu.Items.Add(new Separator());
            menu.Items.Add(FiltersMenu());
            if (settings.Simple) AddExportSubmenu(menu.Items);
            if (_kind == ChartKind.Treemap) menu.Items.Add(TreemapOptionsMenu());
            if (_kind == ChartKind.FolderMap) menu.Items.Add(FolderMapMenu());
            return menu;
        }
    }
}
