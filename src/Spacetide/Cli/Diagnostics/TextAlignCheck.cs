using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Spacetide.Cli
{
    /// <summary>
    /// Text that is not level with its row, found from WPF's own layout (--render-all writes align.txt): a line off the
    /// middle of the button, toggle or drop-down it is the words of, off the middle of the icon, mark or control beside
    /// it, or off the baseline of the text beside it (a label beside its value).  A TextBlock given more height than its
    /// line draws the line at its top, and a Path drawn Stretch="Uniform" puts its shape at the top of its box: that is
    /// how words and icons come to ride high.  The middle of a line is the middle of its capitals, the middle of an icon
    /// the middle of the shape it draws.
    /// </summary>
    static class TextAlignCheck
    {
        const double InControl = 1.5;      // from the middle of its own button
        const double BesideControl = 2;    // from the middle of an icon, mark or control beside it
        const double OnBaseline = 1.5;     // from the baseline of the text beside it
        const double RowHeight = 56;       // anything taller (a picture, a gauge) sets a row of its own design

        /// <summary>One line each: where, what, the words and how far off (down is +).</summary>
        public static List<string> Find(FrameworkElement root, string where)
        {
            var problems = new List<string>();
            foreach (var tb in Descendants(root).OfType<TextBlock>())
            {
                if (!SingleLine(tb) || !(Measure(tb, root) is (double middle, double baseline))) continue;
                string text = Shorten(tb.Text);

                // the words of a button, toggle or drop-down: level with its middle
                var host = Ancestors(tb, root).TakeWhile(a => !(a is ScrollViewer) && !(a is TextBoxBase) && !(a is UserControl))
                                              .OfType<FrameworkElement>().FirstOrDefault(IsControl);
                if (host != null && host.ActualHeight <= 64 && Lines(host) == 1)
                {
                    double off = middle - Middle(host, root);
                    if (Math.Abs(off) >= InControl) problems.Add(Say(tb, where, "off the middle of its " + Kind(host), text, off));
                }

                // a line in a row: level with what is beside it
                DependencyObject child = tb;
                for (int depth = 0; depth < 5; depth++)
                {
                    if (ReferenceEquals(child, root)) break;
                    var parent = VisualTreeHelper.GetParent(child);
                    if (parent == null || parent is ScrollViewer || parent is UserControl || (parent is FrameworkElement pf && IsControl(pf))) break;
                    if (parent is Panel panel && child is FrameworkElement branch && IsRow(panel, branch))
                    {
                        var row = panel.Children.OfType<FrameworkElement>().Where(s => !ReferenceEquals(s, branch) && s.IsVisible && SameRow(panel, branch, s)).ToList();
                        if (Lines(branch) == 1 && branch.ActualHeight <= RowHeight && row.All(s => s.ActualHeight <= RowHeight))
                            foreach (var sibling in row)
                            {
                                if (OnlyText(sibling) is TextBlock other)
                                {
                                    if (Measure(other, root) is (double _, double theirs) && Math.Abs(baseline - theirs) >= OnBaseline)
                                        problems.Add(Say(tb, where, $"off the baseline of \"{Shorten(other.Text)}\" beside it", text, baseline - theirs));
                                    continue;
                                }
                                if (Reference(sibling, root) is (double y, string what) && Math.Abs(middle - y) >= BesideControl)
                                    problems.Add(Say(tb, where, "not level with the " + what + " beside it", text, middle - y));
                            }
                        break;
                    }
                    child = parent;
                }
            }
            return problems;
        }

        /// <summary>The checker on rows made to be wrong (each must be caught) and the same rows made right (none may be).</summary>
        public static (List<string> Wrong, List<string> Right) SelfCheck(Panel host)
        {
            FrameworkElement Rows(bool right)
            {
                // an icon pinned to the top of a 28 px row
                var icon = new Path { Data = Geometry.Parse("M3,4H21V8H3V4M3,10H15V14H3V10M3,16H9V20H3V16Z"), Width = 16, Height = 16, Stretch = Stretch.Uniform, Fill = Brushes.Gray,
                                      VerticalAlignment = right ? VerticalAlignment.Center : VerticalAlignment.Top };
                var name = new TextBlock { Text = "Windows", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                Grid.SetColumn(name, 1);
                var iconRow = new Grid { Height = 28, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }, Children = { icon, name } };
                // a button's words left at its top
                var button = new Button { Content = "Month", Height = 36, Width = 90, HorizontalAlignment = HorizontalAlignment.Left,
                                          VerticalContentAlignment = right ? VerticalAlignment.Center : VerticalAlignment.Top };
                // a small label beside a larger value, both at the top of the row: on two baselines
                var label = new TextBlock { Text = "System", FontSize = 12, Margin = new Thickness(0, right ? 3 : 0, 0, 0) };
                var value = new TextBlock { Text = "Windows 11", FontSize = 15 };
                Grid.SetColumn(value, 1);
                var facts = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(88) }, new ColumnDefinition() }, Children = { label, value } };
                var size = new TextBlock { Text = "565 GB", VerticalAlignment = right ? VerticalAlignment.Center : VerticalAlignment.Stretch };
                DockPanel.SetDock(size, Dock.Right);
                var file = new DockPanel { Children = { size, new StackPanel { Children = {
                    new TextBlock { Text = "Archive" }, new TextBlock { Text = "Folder", FontSize = 11.5 } } } } };
                return new StackPanel { Width = 400, Children = { iconRow, button, facts, file } };
            }
            var wrong = Rows(false);
            var right = Rows(true);
            var both = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Children = { wrong, right } };
            host.Children.Add(both);
            try
            {
                both.UpdateLayout();
                return (Find(wrong, "made wrong"), Find(right, "made right"));
            }
            finally { host.Children.Remove(both); }
        }

        /// <summary>Where a line's capitals stand (their middle and the baseline), in the root's coordinates.</summary>
        static (double Middle, double Baseline)? Measure(TextBlock tb, FrameworkElement root)
        {
            // a line height set with BlockLineHeight places the line otherwise; the app sets none, so it is not worked out here
            if (string.IsNullOrWhiteSpace(tb.Text) || !tb.IsDescendantOf(root) || tb.LineStackingStrategy == LineStackingStrategy.BlockLineHeight) return null;
            var face = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
            var ft = new FormattedText(tb.Text.Split('\n')[0], CultureInfo.CurrentCulture, tb.FlowDirection, face, tb.FontSize, Brushes.Black, null,
                                       TextOptions.GetTextFormattingMode(tb), VisualTreeHelper.GetDpi(tb).PixelsPerDip);
            // a taller LineHeight leaves the baseline where it is and adds the height below the line (measured on Drive health)
            double top = tb.Padding.Top, baseline = ft.Baseline;
            double caps = (face.TryGetGlyphTypeface(out var glyphs) ? glyphs.CapsHeight : 0.7) * tb.FontSize;
            double y = tb.TranslatePoint(new Point(0, top + baseline), root).Y;
            return (tb.TranslatePoint(new Point(0, top + baseline - caps / 2), root).Y, y);
        }

        public static bool ShareBaseline(TextBlock left, TextBlock right, FrameworkElement root) =>
            Measure(left, root) is (double _, double a) && Measure(right, root) is (double _, double b) && Math.Abs(a - b) <= 0.5;

        /// <summary>A line of text with nothing else on it: a block that does not wrap onto a second line.</summary>
        static bool SingleLine(TextBlock tb)
        {
            if (!tb.IsVisible || tb.ActualWidth <= 0 || tb.ActualHeight <= 0 || string.IsNullOrWhiteSpace(tb.Text) || tb.Text.IndexOf('\n') >= 0) return false;
            if (tb.TextWrapping == TextWrapping.NoWrap) return true;
            double natural = tb.DesiredSize.Height - tb.Margin.Top - tb.Margin.Bottom - tb.Padding.Top - tb.Padding.Bottom;
            double line = double.IsNaN(tb.LineHeight) ? tb.FontFamily.LineSpacing * tb.FontSize : tb.LineHeight;
            return natural < line * 1.5;
        }

        /// <summary>How many lines of text a branch shows; one that wraps counts as two.</summary>
        static int Lines(FrameworkElement branch)
        {
            var tops = new List<double>();
            var lines = branch is TextBlock self ? new FrameworkElement[] { self }
                : Descendants(branch).OfType<FrameworkElement>().Where(e => e is TextBlock || e is TextBoxBase).ToArray();
            foreach (var line in lines.Where(e => e.IsVisible && e.ActualHeight > 0))
            {
                if (line is TextBlock tb && (string.IsNullOrWhiteSpace(tb.Text) || tb.TemplatedParent is TextBoxBase)) continue;
                if (line is TextBlock one && !SingleLine(one)) return 2;
                if (line is TextBox box && (string.IsNullOrEmpty(box.Text) || box.LineCount > 1)) { if (box.LineCount > 1) return 2; continue; }
                double top = line.TranslatePoint(new Point(0, 0), branch).Y;   // a read-only box showing a path is a line too
                if (!tops.Any(t => Math.Abs(t - top) < line.ActualHeight / 2)) tops.Add(top);
            }
            return tops.Count;
        }

        /// <summary>A sibling made of one piece of text and nothing else, or null.</summary>
        static TextBlock OnlyText(FrameworkElement sibling)
        {
            if (IsControl(sibling) || IsMark(sibling) || Descendants(sibling).OfType<FrameworkElement>().Any(d => d.IsVisible && (IsControl(d) || IsMark(d)))) return null;
            var texts = (sibling is TextBlock self ? new[] { self } : Descendants(sibling).OfType<TextBlock>()).Where(t => t.IsVisible && t.ActualHeight > 0 && !string.IsNullOrWhiteSpace(t.Text)).ToList();
            return texts.Count == 1 ? texts[0] : null;   // a name over a subtitle is set as a block, not by its first line
        }

        /// <summary>The middle of a sibling that is not text alone: its control's words or box, or its icon or mark.</summary>
        static (double, string)? Reference(FrameworkElement sibling, FrameworkElement root)
        {
            if (sibling is StackPanel pair && pair.Orientation == Orientation.Vertical && pair.Children.Count == 2 &&
                pair.Children[0] is TextBlock first && pair.Children[1] is TextBlock second && SingleLine(first) && SingleLine(second) &&
                Measure(first, root) is (double top, double _) && Measure(second, root) is (double bottom, double _))
                return ((top + bottom) / 2, "two-line text");
            if (Lines(sibling) > 1) return null;
            var control = IsControl(sibling) ? sibling : Descendants(sibling).OfType<FrameworkElement>().FirstOrDefault(d => d.IsVisible && IsControl(d));
            if (control != null)
            {
                var words = control is TextBoxBase ? null : Descendants(control).OfType<TextBlock>().FirstOrDefault(SingleLine);
                if (words != null && Measure(words, root) is (double m, double _)) return (m, Kind(control) + " label");
                return (Middle(control, root), Kind(control));
            }
            var mark = IsMark(sibling) ? sibling : Descendants(sibling).OfType<FrameworkElement>().FirstOrDefault(d => d.IsVisible && IsMark(d));
            if (mark is Path path && !path.RenderedGeometry.Bounds.IsEmpty)
            {
                var drawn = path.RenderedGeometry.Bounds;
                return (path.TranslatePoint(new Point(0, drawn.Top + drawn.Height / 2), root).Y, "icon");
            }
            return mark != null ? (Middle(mark, root), "mark") : ((double, string)?)null;
        }

        static double Middle(FrameworkElement e, FrameworkElement root) => e.TranslatePoint(new Point(0, e.ActualHeight / 2), root).Y;

        static bool IsControl(FrameworkElement e) => e is ButtonBase || e is ComboBox || e is TextBoxBase;

        /// <summary>An icon, a picture, or a coloured dot or bar beside a word (a legend's swatch).</summary>
        static bool IsMark(FrameworkElement e) =>
            e is Shape || e is Image || e is UI.Controls.ItemIcon ||
            (e is Border b && b.Child == null && b.ActualWidth > 0 && b.ActualWidth <= 16 && b.ActualHeight <= 16);

        static bool IsRow(Panel panel, FrameworkElement child)
        {
            switch (panel)
            {
                case StackPanel s: return s.Orientation == Orientation.Horizontal;
                case WrapPanel w: return w.Orientation == Orientation.Horizontal;
                case DockPanel d: return DockPanel.GetDock(child) == Dock.Left || DockPanel.GetDock(child) == Dock.Right || (d.LastChildFill && ReferenceEquals(d.Children[d.Children.Count - 1], child));
                case Grid g: return g.ColumnDefinitions.Count > 1;
                default: return false;
            }
        }

        static bool SameRow(Panel panel, FrameworkElement child, FrameworkElement sibling)
        {
            switch (panel)
            {
                case Grid _:
                    return Grid.GetRow(child) == Grid.GetRow(sibling) && Grid.GetRowSpan(child) == 1 && Grid.GetRowSpan(sibling) == 1 && Grid.GetColumn(child) != Grid.GetColumn(sibling);
                case DockPanel d:
                    return DockPanel.GetDock(sibling) == Dock.Left || DockPanel.GetDock(sibling) == Dock.Right || (d.LastChildFill && ReferenceEquals(d.Children[d.Children.Count - 1], sibling));
                case WrapPanel _:
                    var a = child.TranslatePoint(new Point(0, child.ActualHeight / 2), panel).Y;
                    var b = sibling.TranslatePoint(new Point(0, sibling.ActualHeight / 2), panel).Y;
                    return Math.Abs(a - b) < child.ActualHeight;
                default: return true;
            }
        }

        static string Kind(FrameworkElement control) =>
            control is CheckBox ? "check box" : control is RadioButton ? "choice" : control is ToggleButton ? "toggle" :
            control is ComboBox ? "drop-down" : control is TextBoxBase ? "text box" : "button";

        static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is UIElement u && !u.IsVisible) continue;
                yield return child;
                foreach (var d in Descendants(child)) yield return d;
            }
        }

        static IEnumerable<DependencyObject> Ancestors(DependencyObject e, DependencyObject root)
        {
            for (var p = VisualTreeHelper.GetParent(e); p != null && !ReferenceEquals(p, root); p = VisualTreeHelper.GetParent(p))
                yield return p;
        }

        static string Say(TextBlock tb, string where, string kind, string text, double off)
        {
            string named = Ancestors(tb, null).OfType<FrameworkElement>().Select(a => a.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n) && !n.StartsWith("PART_", StringComparison.Ordinal));
            string view = Ancestors(tb, null).OfType<UserControl>().FirstOrDefault()?.GetType().Name ?? "window";
            return $"{where} > {view}{(named == null ? "" : " > " + named)}: {kind} - \"{text}\" ({off.ToString("+0.0;-0.0", CultureInfo.InvariantCulture)} px)";
        }

        static string Shorten(string text) => text.Length <= 60 ? text : text.Substring(0, 57) + "...";
    }
}
