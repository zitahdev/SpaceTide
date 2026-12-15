using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        void AddCharts(Panel page)
        {
            page.Children.Add(Section("IcPie", "Explore charts",
                Row("Classic treemap", "Place a shaded treemap below the tree. Each color represents a file extension, ranked by size.",
                    V.Button(Words.Get("Use classic treemap"), (s, e) =>
                    {
                        _main.GetView<ExploreView>("explore").UseClassicTreemap();
                        _editingChart = ChartKind.Treemap;
                        Build();
                    })),
                Row("Chart shortcuts", "Choose the four charts on the Explore toolbar and the order of the chart menu.",
                    V.Button(Words.Get("Arrange chart shortcuts…"), (s, e) =>
                    {
                        if (_main.GetView<ExploreView>("explore").ArrangeChartShortcuts(_main)) Build();
                    }))));
            page.Children.Add(Section("IcSparkle", "Customize a chart", ChartEditor()));
        }

        ChartPreview _preview;
        ChartKind? _editingChart;
        ChartKind _shownEditor;
        Action _refreshChartEditor;

        ChartKind EditorKind()
        {
            if (!string.IsNullOrWhiteSpace(_search.Text))
            {
                string query = _search.Text.Trim();
                foreach (var info in Charts.All)
                    if (query.IndexOf(info.Name, StringComparison.OrdinalIgnoreCase) >= 0) return info.Kind;
                // the treemap's own settings
                foreach (string word in new[] { "gradient", "light", "bright", "cushion", "tile height", "grid", "outline" })
                    if (query.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return ChartKind.Treemap;
            }
            return _editingChart ?? S.Chart;
        }

        FrameworkElement[] ChartEditor()
        {
            var kind = _shownEditor = EditorKind();
            var info = Charts.Of(kind);
            var picker = Picker.Of("", "settings-edit-chart", kind, value =>
            {
                _editingChart = value;
                // An explicit choice takes precedence over a chart name in the search box.
                if (_searched && EditorKind() != value) _search.Text = Charts.Of(value).Name;
                else Build();
            }, S.ChartOrder.Select(k => (Charts.Of(k).Name, k)).ToArray());
            var preview = _preview = new ChartPreview(kind);
            var rows = new List<FrameworkElement>
            {
                Row("Chart to customize", "Choose a chart to preview and edit.", picker),
            };
            AddPaletteRows(kind, rows, preview);
            if (kind == ChartKind.FolderMap)
            {
                rows.Add(Row("Folder map levels", "Set how many levels of subfolders appear on the map.",
                    Choice("folder-map-levels", S.FolderMapLevels, v =>
                    {
                        S.FolderMapLevels = v;
                        _refreshChartEditor();
                        _main.GetView<ExploreView>("explore").FolderMapAppearanceChanged();
                    }, Enumerable.Range(1, FolderMapChart.LevelCount).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray())));
                rows.Add(Row("Folder map drive capacity", "Show free and unaccounted space in the on-disk view of a whole drive.",
                    Toggle(S.FolderMapFreeSpace, v =>
                    {
                        S.FolderMapFreeSpace = v;
                        _refreshChartEditor();
                        _main.GetView<ExploreView>("explore").FolderMapAppearanceChanged();
                    })));
            }
            else if (kind != ChartKind.Treemap)
            {
                var option = DetailOptions(kind);
                var appearance = S.Appearance(kind);
                rows.Add(Row(info.Name + " " + option.Name, option.Description,
                    Choice("chart-detail", appearance.Detail, value =>
                    {
                        appearance.Detail = value;
                        _main.GetView<ExploreView>("explore").ChartAppearanceChanged(kind);
                        preview.Update();
                    }, (option.Low, 0), (option.Normal, 1), (option.High, 2))));
            }
            return rows.ToArray();
        }

        static (string Name, string Description, string Low, string Normal, string High) DetailOptions(ChartKind kind)
        {
            switch (kind)
            {
                case ChartKind.Pie3D:
                case ChartKind.Pie: return ("center", "Choose a filled pie or leave room for details in the center.", "Solid", "Small opening", "Large opening");
                case ChartKind.Sunburst: return ("rings", "Set how many folder levels the rings can show.", "3", "5", "8");
                case ChartKind.Icicle: return ("columns", "Set how many levels fit across the chart.", "2", "Auto", "7");
                case ChartKind.Flow: return ("levels", "Set how far the bands follow each folder.", "2", "Auto", "5");
                case ChartKind.Bubbles: return ("nesting", "Set how many levels of circles a folder can contain.", "1", "3", "4");
                case ChartKind.Bars: return ("row spacing", "Adjust the space between ranked items.", "Compact", "Standard", "Roomy");
                case ChartKind.Cloud: return ("text size", "Adjust the size of names in the cloud.", "Small", "Standard", "Large");
                case ChartKind.Scatter: return ("dot size", "Adjust the dots while keeping their relative sizes.", "Small", "Standard", "Large");
                case ChartKind.Squares: return ("square size", "Smaller squares show finer differences in space used.", "Small", "Standard", "Large");
                default: return ("column width", "Adjust the width of the stacked columns.", "Narrow", "Standard", "Wide");
            }
        }
    }
}
