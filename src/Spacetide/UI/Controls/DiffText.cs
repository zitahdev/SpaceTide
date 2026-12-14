using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Spacetide.Core.Rename;

namespace Spacetide.UI.Controls
{
    /// <summary>A name as a cell of a list shows it, in parts: what Rename changes, what Search found.</summary>
    public sealed class NameLine
    {
        public NamePart[] Parts;
        /// <summary>The name as it is now: its changed parts are what goes (red, struck through).  Otherwise the new
        /// name: its changed parts are what comes (green).</summary>
        public bool Old;
        /// <summary>The colour of the letters that stay.</summary>
        public Brush Text;
        /// <summary>A few words after the name (why it cannot be given), in their own colour.</summary>
        public string Note;
        public Brush NoteBrush;
        /// <summary>What is marked is in bold as well (Search: the eye goes to what was found).</summary>
        public bool Strong;
        /// <summary>A name too long for its column is shortened at the front - "…" and the rest - when what is marked
        /// or changed would otherwise be cut off at the end, out of sight.</summary>
        public bool KeepInView;
    }

    /// <summary>
    /// Shows a <see cref="NameLine"/> in a TextBlock: <c>c:DiffText.Line="{Binding ...}"</c>.  The colours are the
    /// theme's (DiffGone, DiffAdd and their text colours; MatchMark and GroupMark1 to 4 for what a pattern found), so
    /// the list follows a switch of theme.
    /// </summary>
    public static class DiffText
    {
        public static readonly DependencyProperty LineProperty =
            DependencyProperty.RegisterAttached("Line", typeof(NameLine), typeof(DiffText), new PropertyMetadata(null, OnLineChanged));

        public static void SetLine(DependencyObject d, NameLine value) => d.SetValue(LineProperty, value);
        public static NameLine GetLine(DependencyObject d) => (NameLine)d.GetValue(LineProperty);

        /// <summary>How many letters are left out at the front now (-1: the TextBlock is not yet watched for its width).</summary>
        static readonly DependencyProperty CutProperty =
            DependencyProperty.RegisterAttached("Cut", typeof(int), typeof(DiffText), new PropertyMetadata(-1));

        /// <summary>The theme's colour for a mark: 1 the match, 2 and up a group (four colours, then again).</summary>
        static Brush MarkBrush(int mark) => Theme.Live(mark <= 1 ? "MatchMark" : "GroupMark" + ((mark - 2) % 4 + 1));

        /// <summary>A group's line under its letters, in its hue at full strength: four tints alone are too alike.</summary>
        static TextDecoration GroupLine(int mark) =>
            new TextDecoration(TextDecorationLocation.Underline, new Pen(Theme.Live("GroupLine" + ((mark - 2) % 4 + 1)), 1.6), 1, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel);

        static void OnLineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is TextBlock tb)) return;
            var line = e.NewValue as NameLine;
            if (line != null && line.KeepInView && (int)tb.GetValue(CutProperty) < 0)
                tb.SizeChanged += (s, a) => Fit((TextBlock)s);   // a column made narrower or wider
            Show(tb, line, 0);
            if (line != null && line.KeepInView && tb.ActualWidth > 0) Fit(tb);
        }

        static void Show(TextBlock tb, NameLine line, int cut)
        {
            tb.SetValue(CutProperty, cut);
            tb.Inlines.Clear();
            if (line?.Parts == null) return;
            if (line.Text != null) tb.Foreground = line.Text;
            if (cut > 0) tb.Inlines.Add(new Run("…") { Foreground = Theme.Live("Muted") });
            int at = 0;
            foreach (var part in line.Parts)
            {
                string text = part.Text ?? "";
                int end = at + text.Length;
                if (end <= cut)
                {
                    at = end;
                    continue;
                }
                var run = new Run(at < cut ? text.Substring(cut - at) : text);
                at = end;
                if (part.Mark > 0)
                {
                    // what a pattern found: its colour behind the letters, which stay the text's own - and struck through
                    // in the old name when the new one does not keep it
                    run.Background = MarkBrush(part.Mark);
                    run.Foreground = Theme.Live("Text");
                    if (line.Strong) run.FontWeight = FontWeights.SemiBold;
                    var decorations = new TextDecorationCollection();
                    if (part.Mark >= 2) decorations.Add(GroupLine(part.Mark));
                    if (line.Old && part.Changed) decorations.Add(TextDecorations.Strikethrough);
                    if (decorations.Count > 0) run.TextDecorations = decorations;
                }
                else if (part.Changed)
                {
                    run.Background = Theme.Live(line.Old ? "DiffGone" : "DiffAdd");
                    run.Foreground = Theme.Live(line.Old ? "DiffGoneText" : "DiffAddText");
                    if (line.Old) run.TextDecorations = TextDecorations.Strikethrough;
                }
                tb.Inlines.Add(run);
            }
            if (!string.IsNullOrEmpty(line.Note)) tb.Inlines.Add(new Run((line.Parts.Length > 0 ? "   " : "") + line.Note) { Foreground = line.NoteBrush });
        }

        /// <summary>
        /// The name shortened at the front just enough for the end of the first marked or changed part to be in the
        /// column - at the start of a word when one is near - or not at all when it fits.  Measured as it is drawn.
        /// </summary>
        static void Fit(TextBlock tb)
        {
            var line = GetLine(tb);
            if (line?.Parts == null || !line.KeepInView) return;
            double room = tb.ActualWidth - 2;
            if (room <= 0) return;
            var all = new StringBuilder();
            int first = -1, end = -1;
            bool run = false;   // in the first stretch of marked or changed parts: a match and its groups side by side
            foreach (var part in line.Parts)
            {
                bool marked = part.Mark > 0 || part.Changed;
                if (marked && (first < 0 || run))
                {
                    if (first < 0) first = all.Length;
                    end = all.Length + (part.Text ?? "").Length;
                }
                run = marked && (run || first == all.Length);
                all.Append(part.Text);
            }
            string name = all.ToString();
            int cut = 0;
            if (first > 0)
            {
                var face = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
                double dip = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
                // what is left after the mark is cut off with a "…" of the TextBlock's own, which needs its room too
                string after = end < name.Length ? "…" : "";
                double Width(int from)
                {
                    var text = new FormattedText((from > 0 ? "…" : "") + name.Substring(from, end - from) + after, CultureInfo.CurrentUICulture, tb.FlowDirection, face, tb.FontSize, Brushes.Black, dip);
                    if (line.Strong)
                    {
                        // the marked letters are drawn bold, and take more room
                        int at = 0, shift = from > 0 ? 1 - from : -from;
                        foreach (var part in line.Parts)
                        {
                            int a = System.Math.Max(at, from), b = System.Math.Min(at + (part.Text ?? "").Length, end);
                            if (part.Mark > 0 && b > a) text.SetFontWeight(FontWeights.SemiBold, a + shift, b - a);
                            at += (part.Text ?? "").Length;
                        }
                    }
                    return text.WidthIncludingTrailingWhitespace;
                }
                if (Width(0) > room)
                {
                    // the fewest letters left out for the end of it to fit: found in halves
                    int lo = 1, hi = first;
                    while (lo < hi)
                    {
                        int mid = (lo + hi) / 2;
                        if (Width(mid) <= room) hi = mid;
                        else lo = mid + 1;
                    }
                    cut = lo;
                    // from the start of a word, if one starts a few letters on
                    for (int c = cut; c <= first && c < cut + 12; c++)
                        if (!char.IsLetterOrDigit(name[c - 1]) && char.IsLetterOrDigit(name[c]))
                        {
                            cut = c;
                            break;
                        }
                }
            }
            if (cut != (int)tb.GetValue(CutProperty)) Show(tb, line, cut);
        }
    }
}
