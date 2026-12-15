using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        void AddPaletteRows(ChartKind kind, List<FrameworkElement> rows, ChartPreview preview)
        {
            var appearance = S.Appearance(kind);
            var info = Charts.Of(kind);
            string name = info.Name;
            bool map = kind == ChartKind.Treemap;
            var swatches = new WrapPanel { MaxWidth = 410 };
            var presetLabel = new TextBlock { MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var presetArrow = V.Icon("IcChevronDown", 9, V.Res("Text2"));
            presetArrow.Margin = V.Space(left: 8, top: 1);
            var presets = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { presetLabel, presetArrow } },
            };
            presets.SetResourceReference(Button.BackgroundProperty, "SegmentHostBg");
            AutomationProperties.SetAutomationId(presets, kind + "Presets");
            var deletePreset = new Button { Content = Words.Get("Delete preset…") };
            AutomationProperties.SetAutomationId(deletePreset, kind + "DeletePreset");

            void ShowPreset()
            {
                string selected = appearance.SelectedPreset;
                presets.IsEnabled = appearance.PresetNames.Any();
                presetLabel.Text = selected ?? (presets.IsEnabled ? "Choose preset" : "No saved presets");
                presets.ToolTip = selected;
                AutomationProperties.SetName(presets, selected == null ? presetLabel.Text : "Choose preset, selected " + selected);
                deletePreset.IsEnabled = presets.IsEnabled;
            }
            void PaintSwatches()
            {
                var colours = appearance.EditorColours;
                for (int i = 0; i < swatches.Children.Count; i++)
                {
                    var button = (Button)swatches.Children[i];
                    var image = (Image)button.Content;
                    if (map) image.Source = TreemapChart.Swatch(colours[i], appearance);
                    else
                    {
                        var ink = new SolidColorBrush(Visuals.FromArgb(colours[i]));
                        image.Source = new DrawingImage(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(0, 0, 23, 18), 2, 2)));
                    }
                    string slot = kind == ChartKind.FolderMap ? "Level " + i :
                        appearance.Mode == ColorMode.Type ? ChartAppearance.SlotName(i) :
                        appearance.Mode == ColorMode.Age && i < Core.FileTypes.AgeBucketNames.Length ? Core.FileTypes.AgeBucketNames[i] : "Palette color " + (i + 1);
                    string label = $"{slot}  #{colours[i] & 0xFFFFFF:X6}";
                    button.ToolTip = label;
                    AutomationProperties.SetName(button, label);
                }
            }

            void RefreshPreview()
            {
                PaintSwatches();
                preview.Update();
            }

            void RefreshChart()
            {
                RefreshPreview();
                _main.GetView<ExploreView>("explore").ChartAppearanceChanged(kind);
            }

            _refreshChartEditor = RefreshPreview;
            var options = new List<(string, ChartTheme)>();
            if (!map) options.Add(("Original", ChartTheme.Original));
            options.AddRange(new[] { ("Prism", ChartTheme.Prism), ("Lagoon", ChartTheme.Lagoon), ("Ember", ChartTheme.Ember),
                ("Classic", ChartTheme.Classic), ("Custom", ChartTheme.Custom) });
            var themes = V.Segments("settings-treemap-theme", appearance.Theme, value =>
            {
                if (value == appearance.Theme && appearance.SelectedPreset == null) return;
                appearance.SelectTheme(value);
                ShowPreset();
                RefreshChart();
                S.Save();
            }, options.ToArray());
            themes.HorizontalAlignment = HorizontalAlignment.Stretch;
            var themeButtons = (StackPanel)themes.Child;
            var defaultTheme = (RadioButton)themeButtons.Children[0];
            var custom = (RadioButton)themeButtons.Children[themeButtons.Children.Count - 1];

            void ShowNamedPalette()
            {
                foreach (RadioButton button in themeButtons.Children) button.IsChecked = false;
                ShowPreset();
                RefreshChart();
                S.Save();
            }

            deletePreset.Click += (s, e) =>
            {
                string presetName = ConfirmPaletteDeletion(appearance);
                if (presetName == null) return;

                var changed = S.DeleteChartPreset(presetName);
                S.Save();
                ShowPreset();
                if (changed.Contains(kind))
                {
                    defaultTheme.IsChecked = true;
                    RefreshPreview();
                }
                if (changed.Count == 0) return;
                var explore = _main.GetView<ExploreView>("explore");
                foreach (var affected in changed) explore.ChartAppearanceChanged(affected);
            };
            presets.Click += (sender, args) =>
            {
                var menu = new ContextMenu { PlacementTarget = presets, Placement = PlacementMode.Bottom, MaxHeight = 320 };
                foreach (string name in appearance.PresetNames)
                {
                    var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = name == appearance.SelectedPreset };
                    item.Click += (s, e) =>
                    {
                        appearance.SelectPreset(name);
                        ShowNamedPalette();
                    };
                    menu.Items.Add(item);
                }
                menu.Closed += (s, e) => presets.ContextMenu = null;
                presets.ContextMenu = menu;
                ButtonMenu.Open(menu);
            };
            var savePreset = V.Button(Words.Get("Save preset…"), (s, e) =>
            {
                if (NamePalettePreset(appearance)) ShowNamedPalette();
            });
            ShowPreset();

            for (int i = 0; i < (kind == ChartKind.FolderMap ? FolderMapChart.LevelCount : 12); i++)
            {
                int index = i;
                var button = new Button { Width = 31, Height = 30, Padding = new Thickness(3), Margin = new Thickness(1),
                    Content = new Image { Width = 23, Height = 18, Stretch = Stretch.Fill } };
                button.Click += (sender, args) =>
                {
                    var dialog = new ColourDialog { Colour = appearance.EditorColours[index] };
                    if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                    appearance.SetColour(index, dialog.Colour);
                    ShowPreset();
                    custom.IsChecked = true;
                    RefreshChart();
                    S.Save();
                };
                swatches.Children.Add(button);
            }
            if (appearance.SelectedPreset != null) custom.IsChecked = false;
            PaintSwatches();
            if (kind != ChartKind.FolderMap)
            {
                var colorings = new List<(string, ChartColoring)>();
                if (map) colorings.Add(("Extensions", ChartColoring.Extensions));
                colorings.Add(("Items", ChartColoring.Items));
                if (kind == ChartKind.Sunburst)
                {
                    colorings.Add(("Folders", ChartColoring.Folders));
                    colorings.Add(("Files", ChartColoring.Files));
                }
                colorings.Add(("File types", ChartColoring.FileTypes));
                colorings.Add(("Activity", ChartColoring.Activity));
                rows.Add(Row(name + " color mode", "Choose the default color mode. A chart’s Explore menu can override it for that pane.",
                    Choice("chart-coloring", S.ChartColoringFor(kind), value =>
                    {
                        _main.GetView<ExploreView>("explore").ChangeChartColoring(kind, value);
                        RefreshPreview();
                    }, colorings.ToArray())));
            }
            rows.Add(Row(name + " preview", info.About, preview));
            rows.Add(Row(name + " theme", "Choose a palette. Custom starts with the current colors.", themes));
            rows.Add(Row(name + " colors", kind == ChartKind.FolderMap
                ? "Each swatch colors one folder level. Select it to change its color."
                : "Select a swatch to edit its color.", swatches));
            presets.Margin = V.Space(right: 8);
            deletePreset.Margin = V.Space(right: 14);
            var presetActions = new StackPanel { Orientation = Orientation.Horizontal, Children = { presets, deletePreset, savePreset } };
            rows.Add(Row("Shared color presets", $"Presets work on any chart in any color mode. Apply one to {name} or save its current colors.",
                presetActions));
            if (!map) return;
            var strength = Choice("treemap-strength", appearance.Strength, value =>
            {
                appearance.Strength = value;
                RefreshChart();
            }, (Words.Get("Soft"), GradientStrength.Soft), (Words.Get("Medium"), GradientStrength.Medium), (Words.Get("Strong"), GradientStrength.Strong));

            Action<TileGradient> lighting = null;
            var gradients = Choice("treemap-gradient", appearance.Gradient, value =>
            {
                appearance.Gradient = value;
                strength.IsEnabled = value != TileGradient.Flat;
                lighting?.Invoke(value);
                RefreshChart();
            }, (Words.Get("Glow"), TileGradient.Glow), (Words.Get("Cushion"), TileGradient.Cushion), (Words.Get("Flat"), TileGradient.Flat));

            strength.IsEnabled = appearance.Gradient != TileGradient.Flat;
            rows.Add(Row("Treemap free space", "Show free space when viewing a whole drive by size on disk.",
                Toggle(S.TreemapFreeSpace, v => { S.TreemapFreeSpace = v; RefreshChart(); })));
            rows.Add(Row("Treemap unaccounted space", "Show used space the scan could not match to files.",
                Toggle(S.TreemapOtherSpace, v => { S.TreemapOtherSpace = v; RefreshChart(); })));
            rows.Add(Row("Treemap legend", "Show the color key under the chart.",
                Toggle(S.TreemapLegend, v => { S.TreemapLegend = v; RefreshChart(); })));
            rows.Add(Row("Treemap gradient", "Choose how light falls across file tiles.", gradients));
            rows.Add(Row("Treemap gradient strength", "Adjust the highlights and shadows across the tiles.", strength));
            lighting = AddLightingRows(appearance, rows, RefreshChart);
        }

        string ConfirmPaletteDeletion(ChartAppearance appearance)
        {
            const string title = "Delete color preset?";
            var window = Dialogs.NewWindow(Window.GetWindow(this), title);
            var message = new TextBlock { Text = Words.Get("Delete a preset from all chart types. Any chart using it will return to its original colors."),
                Foreground = V.Res("Text2"), TextWrapping = TextWrapping.Wrap };
            var choices = new ListBox { ItemsSource = appearance.PresetNames, MaxHeight = 200, Margin = V.Space(top: 10) };
            ScrollViewer.SetHorizontalScrollBarVisibility(choices, ScrollBarVisibility.Auto);
            choices.SelectedItem = appearance.SelectedPreset ?? (choices.Items.Count == 1 ? choices.Items[0] as string : null);
            AutomationProperties.SetName(choices, Words.Get("Preset to delete"));
            var delete = V.Button(Words.Get("Delete preset"), (s, e) => window.DialogResult = choices.SelectedItem is string, "Danger");
            delete.IsEnabled = choices.SelectedItem != null;
            choices.SelectionChanged += (s, e) => delete.IsEnabled = choices.SelectedItem != null;
            var cancel = V.Button(Words.Get("Cancel"), (s, e) => window.DialogResult = false);
            cancel.IsCancel = true;
            cancel.IsDefault = true;
            var buttons = Pair(cancel, delete);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = V.Space(top: 16);
            var card = new Border { Style = V.StyleOf("Card"), Width = 390, Margin = new Thickness(18),
                Padding = new Thickness(20), LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
                Child = new StackPanel { Children = { Dialogs.Header(title, window.Close), message, choices, buttons } } };
            window.Content = Dialogs.Shadowed(card);
            window.Loaded += (s, e) =>
            {
                if (choices.SelectedItem != null) choices.ScrollIntoView(choices.SelectedItem);
                cancel.Focus();
            };
            return Dialogs.ShowModal(window) == true ? choices.SelectedItem as string : null;
        }

        bool NamePalettePreset(ChartAppearance appearance)
        {
            const string title = "Save color preset";
            var window = Dialogs.NewWindow(Window.GetWindow(this), title);
            var name = new TextBox { MaxLength = ChartAppearance.PresetNameLimit, MinHeight = 35,
                Padding = V.Space(left: 8, right: 8), VerticalContentAlignment = VerticalAlignment.Center };
            var label = V.Text(Words.Get("Preset name"));
            label.Margin = V.Space(bottom: 5);
            AutomationProperties.SetLabeledBy(name, label);
            var error = new TextBlock { Foreground = V.Res("DangerBrush"), TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed, Margin = V.Space(top: 8) };
            var cancel = V.Button(Words.Get("Cancel"), (s, e) => window.DialogResult = false);
            cancel.IsCancel = true;
            var save = V.Button(Words.Get("Save preset"), (s, e) =>
            {
                string problem = appearance.SavePreset(name.Text);
                if (problem == null) window.DialogResult = true;
                else
                {
                    error.Text = problem;
                    error.Visibility = Visibility.Visible;
                    name.Focus();
                }
            }, "Primary");
            save.IsDefault = true;
            var buttons = Pair(cancel, save);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = V.Space(top: 16);
            var card = new Border { Style = V.StyleOf("Card"), Width = 360, Margin = new Thickness(18),
                Padding = new Thickness(20), LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
                Child = new StackPanel { Children = { Dialogs.Header(title, window.Close), label, name, error, buttons } } };
            window.Content = Dialogs.Shadowed(card);
            window.Loaded += (s, e) => name.Focus();
            return Dialogs.ShowModal(window) == true;
        }
    }
}
