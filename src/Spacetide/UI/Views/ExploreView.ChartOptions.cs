using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        ChartDisplay DisplayFor(ChartKind kind, ChartPanel panel = null) =>
            (panel == null ? Settings.Current.ChartDisplays[0] : panel.Displays)?[(int)kind] ?? default;

        void ApplyDisplay(ChartKind kind, IFolderChart chart, ChartDisplay display)
        {
            var settings = Settings.Current;
            display.Labels ??= settings.ChartNames;
            settings.Appearance(kind).ApplyTo(chart, display);
        }

        void SetDisplay(ChartKind kind, ChartPanel panel, ChartDisplay display)
        {
            if (panel != null && !_panels.Contains(panel)) return;
            var settings = Settings.Current;
            var previous = DisplayFor(kind, panel);
            var displays = panel == null ? settings.ChartDisplays[0] ??= new ChartDisplay[Charts.All.Length] : panel.Displays;
            displays[(int)kind] = display;
            settings.Save();
            if ((panel?.Kind ?? _kind) != kind) return;
            ApplyDisplay(kind, panel?.Chart ?? _charts[(int)kind], display);
            bool folderLevelsChanged = kind == ChartKind.FolderMap && previous.Levels != display.Levels;
            if (panel != null) return;
            SyncChartOptions();
            if (previous.Legend != display.Legend) UpdateLegendVisibility();
            if (previous.Coloring != display.Coloring || folderLevelsChanged) BuildLegend();
        }

        void SyncChartOptions()
        {
            var display = DisplayFor(_kind);
            _syncingChartOptions = true;
            NamesToggle.IsChecked = display.Labels ?? Settings.Current.ChartNames;
            SyncChartColoring();
            _syncingChartOptions = false;
            UpdateFreeSpaceToggle();
        }

        bool _syncingChartOptions;

        void SetChartLevels(ChartKind kind, ChartPanel panel, int levels)
        {
            var display = DisplayFor(kind, panel);
            display.Levels = levels;
            SetDisplay(kind, panel, display);
        }

        void AddLevelsMenu(ItemCollection items, ChartKind kind, ChartPanel panel)
        {
            int max = ChartDisplay.MaxLevels(kind);
            if (max == 0) return;
            var menu = new MenuItem { Header = Words.Get("Levels") };
            items.Add(menu);
            int selected = DisplayFor(kind, panel).Levels;
            bool treemap = kind == ChartKind.Treemap;
            int shortcuts = treemap ? 3 : max;
            var reset = Choice(menu.Items, treemap ? Words.Get("Automatic") : Words.Get("Default"), () => SetChartLevels(kind, panel, 0), selected == 0);
            if (treemap) reset.ToolTip = Words.Get("Show as many levels as fit.");
            for (int i = 1; i <= shortcuts; i++)
            {
                int levels = i;
                Choice(menu.Items, levels == 1 ? Words.Get("1 level") : levels + " levels",
                    () => SetChartLevels(kind, panel, levels), selected == levels);
            }
            if (treemap)
                Choice(menu.Items, selected > shortcuts ? $"Custom ({selected} levels)…" : Words.Get("Custom…"),
                    () => CustomTreemapLevels(panel, selected, max), selected > shortcuts);
        }

        void CustomTreemapLevels(ChartPanel panel, int selected, int max)
        {
            const string title = "Treemap levels";
            var window = Dialogs.NewWindow(Window.GetWindow(this), title);
            var label = V.Text($"Maximum levels (1–{max})");
            label.VerticalAlignment = VerticalAlignment.Center;
            int levels = selected == 0 ? max : selected;
            var input = new TextBox { Text = levels.ToString(), Width = 64, TextAlignment = TextAlignment.Center };
            AutomationProperties.SetLabeledBy(input, label);
            DockPanel.SetDock(input, Dock.Right);
            var field = new DockPanel { Children = { input, label } };
            var cancel = V.Button(Words.Get("Cancel"), (s, e) => window.Close());
            cancel.IsCancel = true;
            cancel.Margin = V.Space(right: 8);
            var apply = V.Button(Words.Get("Apply"), (s, e) => window.DialogResult = true, "Primary");
            apply.IsDefault = true;
            input.TextChanged += (s, e) => apply.IsEnabled = int.TryParse(input.Text, out levels) && levels >= 1 && levels <= max;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = V.Space(top: 16), Children = { cancel, apply } };
            var card = new Border { Style = V.StyleOf("Card"), Width = 330, Margin = new Thickness(18),
                Padding = new Thickness(20), LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
                Child = new StackPanel { Children = { Dialogs.Header(title, window.Close), field, buttons } } };
            window.Content = Dialogs.Shadowed(card);
            window.Loaded += (s, e) => { input.Focus(); input.SelectAll(); };
            if (Dialogs.ShowModal(window) == true)
                SetChartLevels(ChartKind.Treemap, panel, levels);
        }

        void SetPaneColoring(ChartKind kind, ChartPanel panel, ChartColoring? coloring)
        {
            var display = DisplayFor(kind, panel);
            display.Coloring = coloring;
            SetDisplay(kind, panel, display);
        }

        void AddColorMenu(ItemCollection items, ChartKind kind, ChartPanel panel)
        {
            if (kind == ChartKind.FolderMap) return;
            var menu = new MenuItem { Header = Words.Get("Color") };
            items.Add(menu);
            var selected = DisplayFor(kind, panel).Coloring;
            Choice(menu.Items, Words.Get("Default"), () => SetPaneColoring(kind, panel, null), !selected.HasValue);
            void Color(string label, ChartColoring value) =>
                Choice(menu.Items, label, () => SetPaneColoring(kind, panel, value), selected == value);
            if (kind == ChartKind.Treemap) Color(Words.Get("Extensions"), ChartColoring.Extensions);
            Color(Words.Get("Items"), ChartColoring.Items);
            if (kind == ChartKind.Sunburst)
            {
                Color(Words.Get("Folders"), ChartColoring.Folders);
                Color(Words.Get("Files"), ChartColoring.Files);
            }
            Color(Words.Get("File types"), ChartColoring.FileTypes);
            Color(Words.Get("Activity"), ChartColoring.Activity);
        }

        void AddSpaceOptions(ItemCollection items, ChartKind kind, ChartPanel panel, string freeSpaceLabel = "Show drive free space")
        {
            bool on = FreeSpaceOn(kind, panel);
            Choice(items, freeSpaceLabel, () => SetFreeSpace(kind, panel, !on), on).IsEnabled = CanShowFreeSpace;
            if (kind != ChartKind.Treemap) return;
            var display = DisplayFor(kind, panel);
            bool other = display.OtherSpace ?? Settings.Current.TreemapOtherSpace;
            Choice(items, Words.Get("Show unaccounted space"), () =>
            {
                var updated = DisplayFor(kind, panel);
                updated.OtherSpace = !other;
                SetDisplay(kind, panel, updated);
            }, other).IsEnabled = CanShowFreeSpace;
        }

        ContextMenu ChartSettingsMenu(ChartPanel panel = null)
        {
            var kind = panel?.Kind ?? _kind;
            var menu = new ContextMenu();
            var items = menu.Items;
            bool labels = DisplayFor(kind, panel).Labels ?? Settings.Current.ChartNames;
            Choice(items, kind == ChartKind.Cloud ? Words.Get("Show sizes") : Words.Get("Show labels"),
                () => SetChartLabels(kind, panel, !labels), labels);
            AddLevelsMenu(items, kind, panel);
            AddColorMenu(items, kind, panel);
            if (kind == ChartKind.FolderMap || kind == ChartKind.Treemap)
                AddSpaceOptions(items, kind, panel);
            if (panel == null && kind == ChartKind.Treemap) AddLegendOption(items);
            items.Add(new Separator());
            if (panel == null && _room != ChartRoom.Screen)
                Choice(items, Words.Get("Hide folder list and navigation"),
                    () => SetRoom(_room == ChartRoom.Page ? ChartRoom.Window : ChartRoom.Page), _room != ChartRoom.Page);
            Choice(items, Words.Get("Full screen"), () => ToggleFullScreen(panel), _room == ChartRoom.Screen);
            Choice(items, Words.Get("Add chart"), () => AddChartPanel()).IsEnabled = AddChartBtn.IsEnabled;
            return menu;
        }

        void AddLegendOption(ItemCollection items)
        {
            bool on = DisplayFor(ChartKind.Treemap).Legend ?? Settings.Current.TreemapLegend;
            Choice(items, Words.Get("Show legend"), () =>
            {
                var display = DisplayFor(ChartKind.Treemap);
                display.Legend = !on;
                SetDisplay(ChartKind.Treemap, null, display);
            }, on);
        }

        void SetChartLabels(ChartKind kind, ChartPanel panel, bool on)
        {
            var display = DisplayFor(kind, panel);
            display.Labels = on;
            SetDisplay(kind, panel, display);
        }
    }
}
