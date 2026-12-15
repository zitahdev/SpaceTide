using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        TextBlock _zoomShown;

        /// <summary>Appearance: the theme and its looks, how large everything is and how the window is laid out, and
        /// what moves on screen.</summary>
        void AddAppearance(Panel page)
        {
            page.Children.Add(Section("IcSparkle", "Theme",
                Row("Light or dark", "Follow Windows to use the same theme as your other apps.",
                    Choice("theme", S.Theme, v =>
                    {
                        bool wasClassic = S.UseClassicLayout;
                        S.Theme = v;
                        S.ThemeChosen = true;
                        if (wasClassic != S.UseClassicLayout) _main.ApplyLayout(redraw: false);
                        if (Theme.Apply(v)) _main.Recolor();   // every page takes the new colours where it is, this one too
                        Dispatcher.BeginInvoke(new Action(Build));   // the looks to choose from are the dark ones or the light ones
                    }, (Words.Get("Dark"), ThemeMode.Dark), (Words.Get("Light"), ThemeMode.Light), (Words.Get("Classic"), ThemeMode.Classic), (Words.Get("Classic dark"), ThemeMode.ClassicDark), (Words.Get("Follow Windows"), ThemeMode.System))),
                // the looks of the side that shows (both when Windows decides): the first is the easiest to read
                S.Theme == ThemeMode.Light || S.WindowsTheme ? null : Row("Dark palette", $"For high-contrast text in the dark theme, choose {Looks(false)[0].Name}.",
                    LookPicker(false)),
                S.Theme == ThemeMode.Dark || S.WindowsTheme ? null : Row("Light palette", $"For high-contrast text in the light theme, choose {Looks(true)[0].Name}.",
                    LookPicker(true)),
                Row("Icon theme", "Use the same style for tools, charts, files and folders.", IconPicker()),
                Row("Sidebar icon colors", "Match the text, use the accent color or give tools distinct colors.",
                    Choice("sidebaricons", S.SidebarIcons, v =>
                    {
                        S.SidebarIcons = v;
                        _main.ApplySidebarColors();
                    }, (Words.Get("Neutral"), SidebarColors.Neutral), (Words.Get("Accent"), SidebarColors.Accent), (Words.Get("Multicolor"), SidebarColors.Multicolor)))));

            page.Children.Add(Section("IcExpand", "Size and layout",
                Row("Simple view", "Show Overview, Explore, Search and Rename. Select More tools for the full sidebar and chart controls.",
                    Toggle(S.Simple, v =>
                    {
                        S.Simple = v;
                        _main.ApplySimple();
                    })),
                S.WindowsTheme ? null : Row("Classic layout", "Use square corners and tighter spacing without changing text size.",
                    Toggle(S.ClassicLayout, v =>
                    {
                        S.ClassicLayout = v;
                        _main.ApplyLayout();
                    })),
                Row("Interface size", "Automatic fits your screen. Compact fits more content. Large makes text and controls bigger.",
                    Choice("uiscale", S.UiScale, v =>
                    {
                        S.UiScale = v;
                        _main.ApplyScale();
                    }, (Words.Get("Automatic"), UiScaleMode.Auto), (Words.Get("Compact"), UiScaleMode.Compact), (Words.Get("Normal"), UiScaleMode.Normal), (Words.Get("Large"), UiScaleMode.Large))),
                Row("Zoom", "Adjust the whole window with Ctrl and the mouse wheel or Ctrl +/−. Press Ctrl+0 to reset.",
                    ZoomControl()),
                Row("Sidebar width", "Drag the sidebar edge for a custom width. Double-click it to return to Standard.",
                    Choice("sidebar", S.SidebarWidth, v => _main.SetSidebarWidth(v),
                        (Words.Get("Narrow"), MainWindow.SidebarMin), (Words.Get("Standard"), MainWindow.SidebarStandard), (Words.Get("Wide"), 260), (Words.Get("Widest"), MainWindow.SidebarMax))),
                Row("Divider size", "Adjust the grab area between columns and panes for all sections or for one section.", DividerButton())));

            var example = new ProgressBar
            {
                Width = 116, VerticalAlignment = VerticalAlignment.Center, IsIndeterminate = true,
                ToolTip = Words.Get("Preview while the amount of work is unknown"),
            };
            AutomationProperties.SetName(example, Words.Get("Progress bar preview"));
            page.Children.Add(Section("IcPulse", "Motion and status",
                Row("Animations", "Animate section swaps, page changes and notifications. Turn this off to show changes immediately.",
                    Toggle(S.Animations, v => S.Animations = v)),
                Row("Task animation", "Choose the small icon beside a running task or drive.",
                    Pair(new Control { Style = V.StyleOf("TaskIndicator"), Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center },
                        Choice("taskanimation", S.Animation, v =>
                        {
                            S.Animation = v;
                            _main.ApplyTaskAnimation();
                        }, (Words.Get("Spinner"), TaskAnimation.Spinner), (Words.Get("Chomper"), TaskAnimation.Chomper), (Words.Get("Pulse"), TaskAnimation.Pulse), (Words.Get("Still"), TaskAnimation.Still)))),
                Row("Progress bars", "Automatic follows the Still setting for task icons. Other styles work independently.",
                    Pair(example, Choice("progress", S.ProgressStyle, v =>
                    {
                        S.ProgressStyle = v;
                        _main.ApplyTaskAnimation();
                    }, (Words.Get("Automatic"), BarMotion.Automatic), (Words.Get("Sweep"), BarMotion.Sweep), (Words.Get("Blocks"), BarMotion.Blocks),
                       (Words.Get("Moving chomper"), BarMotion.Chomper), (Words.Get("Static"), BarMotion.Still)))),
                Row("Memory use", "Show current memory use in the title bar. Point to it for a five-minute graph.",
                    Toggle(S.ShowMemory, v =>
                    {
                        S.ShowMemory = v;
                        _main.ApplyMemoryUse();
                    }))));
        }

        static Border IconPicker()
        {
            var strip = new WrapPanel();
            foreach (IconTheme style in Enum.GetValues(typeof(IconTheme)))
            {
                var sample = new StackPanel { Orientation = Orientation.Horizontal };
                var button = new RadioButton
                {
                    Style = V.StyleOf("Segment"), GroupName = "settings-icons", Content = sample,
                    IsChecked = S.Icons == style, Padding = V.Space(8, 8, 11, 8)
                };
                AutomationProperties.SetName(button, style.ToString());
                var ink = new System.Windows.Data.Binding("Foreground") { Source = button };
                foreach (var key in new[] { "IcHome", "ItemFolder", "IcTrash" })
                {
                    var icon = new System.Windows.Shapes.Path
                    {
                        Data = IconThemes.Sample(style, key), Width = 16, Height = 16, Stretch = Stretch.Uniform,
                        Margin = V.Space(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center
                    };
                    icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, ink);
                    sample.Children.Add(icon);
                }
                var label = new TextBlock { Text = style.ToString(), VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 6, bottom: 2) };
                label.SetBinding(TextBlock.ForegroundProperty, ink);
                sample.Children.Add(label);
                button.Checked += (s, e) =>
                {
                    S.Icons = style;
                    IconThemes.Apply(style);
                    S.Save();
                };
                strip.Children.Add(button);
            }
            return new Border { Style = V.StyleOf("SegmentHost"), Child = strip };
        }

        /// <summary>The zoom in tenths, a step down and up on either side of it, and a way back to 100%.</summary>
        FrameworkElement ZoomControl()
        {
            Button Step(string text, string name, double step)
            {
                var button = new Button { Content = text, Width = 36, MinHeight = 32, Padding = new Thickness(0), FontSize = 15 };
                AutomationProperties.SetName(button, name);
                button.Click += (s, e) => _main.ChangeZoom(step);
                return button;
            }
            _zoomShown = new TextBlock { Width = 54, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                                         FontWeight = FontWeights.SemiBold, Margin = V.Space(bottom: 2) };
            var reset = V.Button(Words.Get("Reset"), (s, e) => _main.ChangeZoom(0));
            reset.Margin = V.Space(left: 10);
            AutomationProperties.SetName(reset, Words.Get("Reset zoom to 100%"));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { Step("−", "Zoom out", -0.1), _zoomShown, Step("+", "Zoom in", +0.1), reset } };
            ZoomChanged();
            return row;
        }

        /// <summary>The zoom changed (here, or with Ctrl and the wheel anywhere): its row says the new size.</summary>
        internal void ZoomChanged()
        {
            if (_zoomShown == null) return;
            double zoom = Settings.ClampZoom(S.Zoom);
            _zoomShown.Text = Math.Round(zoom * 100) + "%";
            AutomationProperties.SetName(_zoomShown, "Zoom " + _zoomShown.Text);
        }

        static IReadOnlyList<Theme.Palette> Looks(bool light) => Theme.Looks(light);

        static Button DividerButton()
        {
            var button = new Button { Content = Words.Get("Adjust dividers ▾") };
            button.Click += (sender, args) =>
            {
                var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                foreach (var section in DividerSizes.Sections)
                {
                    // Preserve older preferences without offering adjustments for pages with no dividers.
                    if (section.Key == "home" || section.Key == "drives" || section.Key == "about" || section.Key == "clean") continue;
                    var item = new MenuItem { Header = section.Label };
                    bool all = section.Key == "default";
                    int current = S.DividerWidths.TryGetValue(section.Key, out int value) ? value : all ? DividerSizes.Sizes[0].Width : 0;
                    void Option(string label, int width)
                    {
                        var option = new MenuItem { Header = label, IsCheckable = true, IsChecked = width == current };
                        option.Click += (s, e) =>
                        {
                            if (width == 0) S.DividerWidths.Remove(section.Key);
                            else S.DividerWidths[section.Key] = width;
                            DividerSizes.Apply();
                            S.Save();
                        };
                        item.Items.Add(option);
                    }
                    if (!all) Option(Words.Get("Use default"), 0);
                    foreach (var size in DividerSizes.Sizes) Option(size.Label, size.Width);
                    menu.Items.Add(item);
                    if (all) menu.Items.Add(new Separator());
                }
                button.ContextMenu = menu;
                ButtonMenu.Open(menu);
            };
            return button;
        }

        /// <summary>The looks of one side as a strip to pick from: each a patch of its own colours - its window, a
        /// card and its accent - beside its name.  Picking one shows it at once.</summary>
        Border LookPicker(bool light)
        {
            var host = new Border { Style = V.StyleOf("SegmentHost") };
            var strip = new WrapPanel();
            string chosen = Theme.Find(light, light ? S.LightTheme : S.DarkTheme).Name;
            foreach (var look in Looks(light))
            {
                var patch = new LayoutBorder(4)
                {
                    Width = 22, Height = 16, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Visuals.FromArgb(look.Bg)), BorderBrush = new SolidColorBrush(Visuals.FromArgb(look.Border)),
                    Child = new LayoutBorder("SampleCorners")
                    {
                        Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, Margin = V.Space(right: 3),
                        Background = new SolidColorBrush(Visuals.FromArgb(look.Accent)),
                    },
                };
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(patch);
                var text = new TextBlock { Text = look.Name, Margin = V.Space(left: 7, bottom: 2), VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(text);
                var rb = new RadioButton { Style = V.StyleOf("Segment"), GroupName = light ? "settings-looklight" : "settings-lookdark", Content = label, IsChecked = look.Name == chosen, ToolTip = look.About, Padding = V.Space(9, 5, 11, 5) };
                // the name takes the segment's own colour and weight (bright and bold while it is the chosen one)
                text.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = rb });
                string name = look.Name;
                rb.Checked += (s, e) =>
                {
                    if (light) S.LightTheme = name; else S.DarkTheme = name;
                    S.Save();   // hands the names to Theme as well
                    if (Theme.Apply(S.Theme)) _main.Recolor();
                };
                strip.Children.Add(rb);
            }
            host.Child = strip;
            return host;
        }
    }
}
