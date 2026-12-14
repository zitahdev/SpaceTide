using System;
using System.Windows;
using System.Windows.Controls;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Cards or tiles in rows that end at the right edge: as many columns as fit at <see cref="MinItemWidth"/>, each an
    /// even share of the width.  (Cards of a fixed width in a WrapPanel left a strip unused at the end of every row,
    /// a different one at every window size, and their edge lined up with nothing above them.)  The items of a row
    /// are as tall as its tallest.
    /// </summary>
    public sealed class FillPanel : Panel
    {
        /// <summary>The least an item is wide: how many columns there are follows from it.</summary>
        public double MinItemWidth { get; set; } = 300;
        /// <summary>The most an item grows to; items at this width may end before the edge.</summary>
        public double MaxItemWidth { get; set; } = double.PositiveInfinity;
        /// <summary>The room between items, across and down.</summary>
        public double Gap { get; set; } = 16;
        /// <summary>Fewer items than columns share the whole width (tiles of one row).  Off, items keep the columns'
        /// width, so the rows of two panels with the same settings line up (cards).</summary>
        public bool ShareRow { get; set; }
        /// <summary>No item is narrower than the widest one wants to be: for items whose text must not be cut.</summary>
        public bool FitContent { get; set; }

        /// <summary>How many columns a width gives, and how wide each is (shared with the fixtures).</summary>
        public static int Columns(double width, int items, double minItem, double maxItem, double gap, bool shareRow, out double itemWidth)
        {
            minItem = Math.Max(1, Math.Min(minItem, Math.Max(1, width)));
            int columns = Math.Max(1, (int)Math.Floor((width + gap) / (minItem + gap)));
            if (shareRow && items > 0)
            {
                columns = Math.Min(columns, items);
                // more rows than one: as even as they can be (five as 3 + 2, not 4 and one left over)
                int rows = (items + columns - 1) / columns;
                columns = (items + rows - 1) / rows;
            }
            itemWidth = Math.Max(0, Math.Min(maxItem, (width - gap * (columns - 1)) / columns));
            return columns;
        }

        int Shown()
        {
            int n = 0;
            foreach (UIElement c in InternalChildren)
                if (c != null && c.Visibility != Visibility.Collapsed) n++;
            return n;
        }

        double _least;   // the least an item is wide, as last measured

        protected override Size MeasureOverride(Size available)
        {
            int count = Shown();
            _least = MinItemWidth;
            if (FitContent)
                foreach (UIElement c in InternalChildren)
                {
                    if (c == null || c.Visibility == Visibility.Collapsed) continue;
                    c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    _least = Math.Max(_least, Math.Ceiling(c.DesiredSize.Width));
                }
            // (asked how wide it would like to be with no limit: its items side by side at their least)
            double width = double.IsInfinity(available.Width) ? Math.Max(1, count) * _least + Gap * Math.Max(0, count - 1) : available.Width;
            int columns = Columns(width, count, _least, MaxItemWidth, Gap, ShareRow, out double itemWidth);
            double height = 0, row = 0;
            int at = 0;
            foreach (UIElement c in InternalChildren)
            {
                if (c == null || c.Visibility == Visibility.Collapsed) continue;
                c.Measure(new Size(itemWidth, double.PositiveInfinity));
                row = Math.Max(row, c.DesiredSize.Height);
                if (++at % columns == 0 || at == count)
                {
                    height += row + (at == count ? 0 : Gap);
                    row = 0;
                }
            }
            int used = Math.Min(columns, Math.Max(1, count));
            return new Size(double.IsInfinity(available.Width) ? used * itemWidth + Gap * (used - 1) : Math.Min(width, columns * itemWidth + Gap * (columns - 1)), height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            int count = Shown();
            int columns = Columns(final.Width, count, _least, MaxItemWidth, Gap, ShareRow, out double itemWidth);
            var shown = new UIElement[count];
            int n = 0;
            foreach (UIElement c in InternalChildren)
                if (c != null && c.Visibility != Visibility.Collapsed) shown[n++] = c;
            double y = 0;
            for (int start = 0; start < count; start += columns)
            {
                int end = Math.Min(count, start + columns);
                double row = 0;
                for (int i = start; i < end; i++) row = Math.Max(row, shown[i].DesiredSize.Height);
                for (int i = start; i < end; i++) shown[i].Arrange(new Rect((i - start) * (itemWidth + Gap), y, itemWidth, row));
                y += row + Gap;
            }
            return final;
        }
    }
}
