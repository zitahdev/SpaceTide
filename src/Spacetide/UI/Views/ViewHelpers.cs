using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    /// <summary>Small factory helpers that keep the code-built parts of the views consistent with the theme.</summary>
    static class V
    {
        public static Brush Res(string key) => Theme.Live(key);   // follows theme switches (see Theme.Live)
        public static Style StyleOf(string key) => (Style)Application.Current.FindResource(key);

        public static string[] ClipboardPaths(bool typing)
        {
            try
            {
                return ClipboardPaths(Clipboard.GetDataObject(), typing);
            }
            catch { return null; }   // another program can hold the clipboard
        }

        internal static string[] ClipboardPaths(IDataObject data, bool typing)
        {
            if (data?.GetData(DataFormats.FileDrop) is string[] paths) return paths;
            if (typing || !(data?.GetData(DataFormats.UnicodeText) is string pathText)) return null;
            return pathText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim().Trim('"')).Where(line => line.Length > 3 && System.IO.Path.IsPathRooted(line)).ToArray();
        }

        // WPF takes doubles. Keep the whole-number layout values compact at each call site.
        public static Thickness Space(int left = 0, int top = 0, int right = 0, int bottom = 0) =>
            new Thickness(left, top, right, bottom);

        public static TextBlock Text(string text) => Text(text, null);

        public static TextBlock Text(string text, string style)
        {
            var tb = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
            if (style != null) tb.Style = StyleOf(style);
            return tb;
        }

        public static TextBlock Text(string text, string style = null, double size = 0, Brush brush = null, FontWeight? weight = null)
        {
            var tb = Text(text, style);
            if (size > 0) tb.FontSize = size;
            if (brush != null) tb.Foreground = brush;
            if (weight.HasValue) tb.FontWeight = weight.Value;
            return tb;
        }

        public static Path Icon(string key, double size, Brush fill) =>
            new Path { Data = Visuals.Icon(key), Width = size, Height = size, Stretch = Stretch.Uniform, Fill = fill, VerticalAlignment = VerticalAlignment.Center };

        public static Button Button(string text, RoutedEventHandler click, string style = null, string icon = null)
        {
            var b = new Button();
            if (style != null) b.Style = StyleOf(style);
            if (icon != null)
            {
                // the icon and the label take the button's colour (red on a Danger button, dark on the Primary one)
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var ic = Icon(icon, 13, null);
                ic.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { Source = b });
                sp.Children.Add(ic);
                var label = new TextBlock { Text = text, Margin = V.Space(left: 7) };
                label.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = b });
                sp.Children.Add(label);
                b.Content = sp;
            }
            else b.Content = text;
            b.Click += click;
            return b;
        }

        public static Border Chip(string text, Brush bg, Brush fg)
        {
            return new LayoutBorder(8)
            {
                Background = bg,
                Padding = V.Space(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = 11, Foreground = fg, FontWeight = FontWeights.SemiBold },
            };
        }

        /// <summary>How wide a scrolling page of cards grows (Overview, Cleanup, Changes, Drive health): the same for
        /// all of them, so their edges stay where they are from one page to the next.</summary>
        public const double WidePage = 1280;
        /// <summary>How wide a page that is mostly sentences grows (Settings, About).</summary>
        public const double ReadingPage = 900;

        /// <summary>
        /// The frame of every scrolling page: the same margin on every page, and content that stops growing at
        /// <paramref name="maxWidth"/>, so lines of text stay readable on a very wide window.  Beyond that width the
        /// content stands in the middle, the room left over shared between its two sides - at the left edge, a
        /// maximized window was a column of cards and an empty half.
        /// </summary>
        public static ScrollViewer Page(FrameworkElement content, double maxWidth)
        {
            var g = new Grid();
            g.SetResourceReference(FrameworkElement.MarginProperty, "PageMargin");
            content.MaxWidth = maxWidth;   // (stretched and no wider than this: WPF puts such an element in the middle)
            g.Children.Add(content);
            return new ScrollViewer { Content = g, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }

        /// <summary>
        /// One rounded bar split into coloured parts with a legend under it - the same picture on Overview ("what is
        /// using the drive") and on Cleanup ("what the cleanable space is made of").
        /// </summary>
        public static void Composition(Grid bar, Panel legend, System.Collections.Generic.IList<(string Name, long Bytes, Brush Fill, Action Click)> parts)
        {
            bar.Children.Clear();
            bar.ColumnDefinitions.Clear();
            legend.Children.Clear();
            long total = 0;
            foreach (var p in parts) total += p.Bytes;
            if (total <= 0) return;
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.004, p.Bytes / (double)total), GridUnitType.Star) });
                var seg = new Border
                {
                    Background = p.Fill,
                    Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                    ToolTip = $"{p.Name}: {Format.Bytes(p.Bytes)} ({Format.Percent(p.Bytes / (double)total)})",
                    Cursor = p.Click != null ? System.Windows.Input.Cursors.Hand : null,
                };
                if (i == 0 || i == parts.Count - 1)
                    seg.SetResourceReference(Border.CornerRadiusProperty, parts.Count == 1 ? "Radius9" : i == 0 ? "BarStartCorners" : "BarEndCorners");
                var click = p.Click;
                if (click != null) seg.MouseLeftButtonUp += (s, e) => click();
                Grid.SetColumn(seg, i);
                bar.Children.Add(seg);

                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(right: 18, bottom: 6), Background = Brushes.Transparent };
                item.Children.Add(new LayoutBorder(3) { Width = 9, Height = 9, Background = p.Fill, VerticalAlignment = VerticalAlignment.Center });
                item.Children.Add(new TextBlock { Text = p.Name, Margin = V.Space(left: 7), FontSize = 12.5, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis });
                item.Children.Add(new TextBlock { Text = Format.Bytes(p.Bytes), Style = StyleOf("Caption"), Margin = V.Space(left: 6, top: 1), VerticalAlignment = VerticalAlignment.Center });
                if (click != null)
                {
                    item.Cursor = System.Windows.Input.Cursors.Hand;
                    item.MouseLeftButtonUp += (s, e) => click();
                }
                legend.Children.Add(item);
            }
        }

        /// <summary>Shown by views that need scan data.</summary>
        public static FrameworkElement NeedScan(MainWindow main, string title, string text, string view = null)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 460 };
            var ic = new LayoutBorder(18) { Width = 64, Height = 64, Background = Res("AccentSoft"), HorizontalAlignment = HorizontalAlignment.Center };
            ic.Child = Icon("IcPie", 28, Res("AccentHover"));
            sp.Children.Add(ic);
            var t = Text(title, "H2");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = V.Space(top: 18, bottom: 6);
            sp.Children.Add(t);
            var s = new TextBlock { Text = text, Style = StyleOf("Sub"), TextAlignment = TextAlignment.Center };
            sp.Children.Add(s);
            var b = Button(view == null ? Words.Get("Choose a drive to scan") : Words.Get("Choose locations"), (o, e) =>
            {
                if (view == null) main.ShowView("home");
                else main.ChooseLocations(view, null);
            }, "Primary");
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.Margin = V.Space(top: 18);
            sp.Children.Add(b);
            if (view == "explore")
            {
                var pc = Button(Words.Get("This PC"), (o, e) => main.OpenThisPc(), null, "IcDrive");
                pc.HorizontalAlignment = HorizontalAlignment.Center;
                pc.Margin = V.Space(top: 8);
                sp.Children.Add(pc);
            }
            return sp;
        }

#if TESTS
        /// <summary>Screenshots: every fold open (--folds-open), to see what is under them.</summary>
        internal static bool OpenAllFolds;
#endif

        // folds opened while the app runs (pages are built again on a theme switch and after some changes)
        static readonly System.Collections.Generic.Dictionary<string, bool> _folds = new System.Collections.Generic.Dictionary<string, bool>();

        /// <summary>
        /// Options most people leave alone, folded under a quiet link - the same everywhere: a chevron and "3 more
        /// settings" (or "More name options"); a click shows them in place below it, and the link then folds them again.
        /// <paramref name="key"/> keeps it open while the app runs.  A fold with something changed inside starts open
        /// (<paramref name="startOpen"/>), so nothing that was set is ever out of sight.
        /// </summary>
        public static FrameworkElement Fold(string key, string more, string fewer, bool startOpen, FrameworkElement content, double indent = 0)
        {
            bool open = startOpen || (_folds.TryGetValue(key, out bool was) && was);
#if TESTS
            if (OpenAllFolds) open = true;
#endif
            var panel = new StackPanel();
            var chevron = Icon(open ? "IcChevronDown" : "IcChevronRight", 10, Res("Accent2"));
            var label = new TextBlock { Text = open ? fewer : more, Margin = V.Space(left: 7), Foreground = Res("Accent2"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var link = new Button
            {
                Style = StyleOf("LinkButton"),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { chevron, label } },
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(indent, 10, 0, 10),
            };
            content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            link.Click += (s, e) =>
            {
                open = !open;
                _folds[key] = open;
                content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                chevron.Data = Visuals.Icon(open ? "IcChevronDown" : "IcChevronRight");
                label.Text = open ? fewer : more;
            };
            panel.Children.Add(link);
            panel.Children.Add(content);
            return panel;
        }

        /// <summary>An active filter, as a chip: what it keeps, and an x that takes it off.</summary>
        public static Border FilterChip(string text, Action remove, string details = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = text, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = details ?? text, VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(bottom: 2),
                FontSize = 12.5, Foreground = Res("Text") });
            var x = new Button
            {
                Style = StyleOf("IconButton"),
                Width = 20,
                Height = 20,
                Padding = new Thickness(5),
                Margin = V.Space(left: 6, right: -4),
                ToolTip = Words.Get("Remove this filter"),
                Content = Icon("IcClose", 9, Res("Text2")),
            };
            System.Windows.Automation.AutomationProperties.SetName(x, "Remove " + text + " filter");
            x.Click += (s, e) => remove();
            row.Children.Add(x);
            return new LayoutBorder(14)
            {
                Background = Res("AccentSoft"),
                BorderBrush = Res("SelectionBg"),
                BorderThickness = new Thickness(1),
                Padding = V.Space(11, 3, 6, 3),
                Margin = V.Space(right: 8),
                Child = row,
            };
        }

        /// <summary>
        /// A segmented choice - the filters and options of every page look like this: one rounded strip, the chosen
        /// segment raised.  <paramref name="set"/> runs when the user picks another one.
        /// </summary>
        public static Border Segments<T>(string group, T current, Action<T> set, params (string Label, T Value)[] options)
        {
            var host = new Border { Style = StyleOf("SegmentHost"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var o in options)
            {
                // a value that is not one of the offered choices (edited by hand) simply shows nothing selected
                var rb = new RadioButton { Style = StyleOf("Segment"), GroupName = group, Content = o.Label, IsChecked = Equals(o.Value, current) };
                var value = o.Value;
                rb.Checked += (s, e) => set(value);
                sp.Children.Add(rb);
            }
            host.Child = sp;
            return host;
        }

        public static Grid Bar(double fraction, double width, Brush fill = null)
        {
            var g = new Grid { Width = width, Height = 6, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(new LayoutBorder(3) { Background = Res("Track") });
            g.Children.Add(new LayoutBorder(3)
            {
                Width = Math.Max(0, Math.Min(1, fraction)) * width,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = fill ?? Theme.Live("AccentGradientH"),
            });
            return g;
        }
    }
}
