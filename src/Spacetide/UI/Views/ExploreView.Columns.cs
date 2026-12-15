using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// The folder tree's columns: the user picks which figures it shows (on disk, size, files, folders, type, installed app and more)
    /// from the Columns button or a right-click on the headers, and drags headers to order them.  Both are remembered.
    /// </summary>
    public partial class ExploreView
    {
        /// <summary>Every column, in the order a column turned on takes its place among the others.</summary>
        static readonly string[] ColumnKeys =
            { "name", "bar", "size", "disk", "logical", "totalPercent", "ofFolder", "files", "folders", "changed", "recent", "type", "app" };

        /// <summary>What the tree shows until the user chooses.</summary>
        static readonly string[] DefaultColumns = { "name", "bar", "size", "totalPercent", "ofFolder", "files", "changed", "recent", "app" };

        /// <summary>Names A to Z, then the entries without one.</summary>
        static readonly IComparer<string> NamedFirst = Comparer<string>.Create((x, y) =>
            x.Length == 0 ? (y.Length == 0 ? 0 : 1) : y.Length == 0 ? -1 : StringComparer.CurrentCultureIgnoreCase.Compare(x, y));

        GridViewColumn[] _columnByKey;     // in the order of ColumnKeys
        bool _arrangingColumns;

        GridViewColumnCollection TreeColumns => ((GridView)TreeList.View).Columns;

        void SetUpColumns()
        {
            _columnByKey = new[] { NameColumn, BarColumn, SizeColumn, DiskColumn, LogicalColumn, PercentColumn, ParentShareColumn,
                FilesColumn, FoldersColumn, ChangedColumn, RecentColumn, TypeColumn, AppColumn };
            // sized for the largest figure while drives are still being scanned, as the measure is
            Func<IEnumerable<string>> Bytes(Func<TreeRow, string> text) => () => DriveList
                ? new[] { Format.Bytes(long.MaxValue) } : _rows.Rows.Select(text);
            _columns
                .Add(DiskColumn, "disk", max: 240, texts: Bytes(r => r.DiskText))
                .Add(LogicalColumn, "logical", max: 240, texts: Bytes(r => r.LogicalText))
                .Add(FoldersColumn, "folders", max: 110,
                    texts: () => DriveList ? new[] { Format.Count(int.MaxValue) } : _rows.Rows.Select(r => r.FoldersText))
                .Add(TypeColumn, "type", max: 180, texts: () => _rows.Rows.Select(r => r.TypeText))
                // the badge's own padding besides the cell's
                .Add(AppColumn, "app", max: 200, pad: 40, texts: () => _rows.Rows.Select(r => r.AppName));
            _sort
                .Column(DiskColumn, "disk", descendingFirst: true)
                .Column(LogicalColumn, "logical", descendingFirst: true)
                .Column(FoldersColumn, "folders", descendingFirst: true)
                .Column(TypeColumn, "type", descendingFirst: false)
                .Column(AppColumn, "app", descendingFirst: false);
            // a header dragged to another place
            TreeColumns.CollectionChanged += (s, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Move && !_arrangingColumns) SaveColumnOrder();
            };
            ApplyColumns();
        }

        /// <summary>The user's columns in their order, with the required columns also added to older settings.</summary>
        static List<string> ChosenColumns()
        {
            var keys = new List<string>();
            string saved = Settings.Current.ExploreColumns;
            foreach (string key in string.IsNullOrEmpty(saved) ? DefaultColumns : saved.Split(','))
                if (Array.IndexOf(ColumnKeys, key) >= 0 && !keys.Contains(key)) keys.Add(key);
            if (!keys.Contains("name")) keys.Insert(0, "name");
            if (!keys.Contains("size")) InsertInPlace(keys, "size");
            return keys;
        }

        /// <summary>A column turned on goes after the nearest column that comes before it in <see cref="ColumnKeys"/>.</summary>
        static void InsertInPlace(List<string> keys, string key)
        {
            for (int i = Array.IndexOf(ColumnKeys, key) - 1; i >= 0; i--)
            {
                int at = keys.IndexOf(ColumnKeys[i]);
                if (at >= 0) { keys.Insert(at + 1, key); return; }
            }
            keys.Insert(0, key);
        }

        /// <summary>The figure the measure column shows already: on disk or size, as the tree measures it.</summary>
        bool TwinOfMeasure(string key)
        {
            if (Settings.Current.ExploreMeasure != TreeMeasure.Bytes) return false;
            bool logical = S.Tree?.Metric == SizeMetric.Logical;
            return key == "disk" ? !logical : key == "logical" && logical;
        }

        /// <summary>The location has an installed app: otherwise the app column would be empty.</summary>
        static bool LocationHasApps()
        {
            var t = S.Tree;
            if (t == null) return false;
            foreach (var app in S.Apps.All)
                if (app.Node >= 0 && app.Node < t.Count && t.IsAncestorOrSelf(S.ExploreRoot, app.Node)) return true;
            return false;
        }

        /// <summary>Puts the chosen columns in the list, in their order; a twin of the measure, or the app column where
        /// there are no apps, stays out until it has something of its own to show.</summary>
        void ApplyColumns(bool refit = false)
        {
            if (_columnByKey == null) return;
            bool hasApps = LocationHasApps();
            var want = new List<GridViewColumn>();
            foreach (string key in ChosenColumns())
                if (!TwinOfMeasure(key) && (key != "app" || hasApps)) want.Add(_columnByKey[Array.IndexOf(ColumnKeys, key)]);
            var have = TreeColumns;
            bool same = have.Count == want.Count;
            for (int i = 0; same && i < want.Count; i++) same = have[i] == want[i];
            if (same && !refit) return;
            if (!same)
            {
                _arrangingColumns = true;
                try
                {
                    have.Clear();
                    foreach (var column in want) have.Add(column);
                }
                finally { _arrangingColumns = false; }
            }
            _columns.ContentChanged();
        }

        void SaveColumns(List<string> keys)
        {
            Settings.Current.ExploreColumns = string.Join(",", keys);
            Settings.Current.Save();
            ApplyColumns();
        }

        void SaveColumnOrder()
        {
            var order = new List<string>();
            foreach (var column in TreeColumns) order.Add(ColumnKeys[Array.IndexOf(_columnByKey, column)]);
            // the chosen columns out of the list for now keep their place after the one they followed
            var before = ChosenColumns();
            for (int i = 0; i < before.Count; i++)
                if (!order.Contains(before[i])) order.Insert(i == 0 ? 0 : order.IndexOf(before[i - 1]) + 1, before[i]);
            // after the header has settled in its new place
            Dispatcher.BeginInvoke(new Action(() => SaveColumns(order)));
        }

        internal void ToggleColumn(string key)
        {
            if (key == "name" || key == "size") return;
            var keys = ChosenColumns();
            if (!keys.Remove(key)) InsertInPlace(keys, key);
            SaveColumns(keys);
        }

        /// <summary>The columns as they came, at their own widths.</summary>
        internal void ResetColumns()
        {
            _columns.ForgetWidths();
            Settings.Current.ExploreColumns = "";
            Settings.Current.Save();
            ApplyColumns(refit: true);
        }

        string ColumnTitle(string key) => HeaderSort.Title(_columnByKey[Array.IndexOf(ColumnKeys, key)]);

        /// <summary>A tick for each column; the menu stays open, so several can be changed in one go.</summary>
        internal void AddColumnChoices(ItemCollection items)
        {
            var chosen = ChosenColumns();
            for (int i = 1; i < ColumnKeys.Length; i++)
            {
                string key = ColumnKeys[i];
                if (TwinOfMeasure(key)) continue;   // named once, as the measure
                var item = new MenuItem { Header = ColumnTitle(key), IsCheckable = true, IsChecked = chosen.Contains(key), StaysOpenOnClick = true };
                if (key == "size")
                {
                    item.IsEnabled = false;
                    item.Header = ColumnTitle(key) + " (what the tree measures)";
                    item.ToolTip = Words.Get("Always shown. Choose what the tree measures with the button above it.");
                    ToolTipService.SetShowOnDisabled(item, true);
                }
                else
                {
                    item.Click += (s, e) => ToggleColumn(key);
                    if (key == "app" && !LocationHasApps()) item.ToolTip = Words.Get("Shown where this location has installed apps.");
                }
                items.Add(item);
            }
            items.Add(new Separator());
            Choice(items, "Reset columns", ResetColumns).ToolTip = Words.Get("Show the usual columns at their usual widths");
        }

        internal ContextMenu ColumnsMenu()
        {
            var menu = new ContextMenu();
            AddColumnChoices(menu.Items);
            return menu;
        }

        void Columns_Click(object sender, RoutedEventArgs e) => ToggleMenu(ColumnsButton, ColumnsMenu);

        /// <summary>A right-click on a header (or beside the last one): the columns, not a row's actions.</summary>
        void Header_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var menu = ColumnsMenu();
            menu.PlacementTarget = (UIElement)sender;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }
}
