using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Ranked bars: the biggest things in the shown folder, largest first, each bar as long as its size and split into
    /// what is inside it.  The plainest of the charts - lengths on one scale are the easiest thing to compare - and
    /// the split shows at a glance whether a folder is one big thing or many small ones.
    /// </summary>
    public sealed class BarsChart : CellChart
    {
        struct Row
        {
            public int Node;       // -1 = the row of smaller items
            public double Y, BarY, BarH;
            public long Bytes;
            public int Count;
        }

        const double HeaderH = 34, MinRowH = 36, MaxRowH = 52, TextH = 21;
        readonly List<Row> _rows = new List<Row>();
        double _w;

        protected override void Layout(Size size, long now)
        {
            _rows.Clear();
            _w = size.Width;
            double h = size.Height;
            long total = Tree.MetricOf(Root);
            Cells.Add(new Cell { Node = UpNode, Parent = Root, Box = new Rect(0, 0, _w, HeaderH - 8), Flat = true, Bytes = total });
            if (total <= 0) return;

            int s = Tree.ChildStart[Root], c = Tree.ChildCount[Root];
            int n = 0;
            while (n < c && Tree.MetricOf(Tree.ChildList[s + n]) > 0) n++;
            if (n == 0) return;
            double avail = h - HeaderH;
            int capacity = Math.Max(1, (int)(avail / (Detail == 0 ? 30 : Detail == 2 ? 50 : MinRowH)));
            // When not everything fits, the last row collects the rest so the bars still add up to the folder.
            int shown = n <= capacity ? n : capacity - 1;
            long rest = 0;
            for (int k = shown; k < n; k++) rest += Tree.MetricOf(Tree.ChildList[s + k]);
            int rows = shown + (rest > 0 ? 1 : 0);
            double rowH = Math.Min(Detail == 2 ? 66 : Detail == 0 ? 36 : MaxRowH, avail / rows);
            double barH = Snap(Math.Max(7, Math.Min(14, rowH - TextH - 9)));
            long largest = Math.Max(rest, shown > 0 ? Tree.MetricOf(Tree.ChildList[s]) : 0);
            if (largest <= 0) return;

            for (int k = 0; k < rows; k++)
            {
                double y = Snap(HeaderH + k * rowH);
                double barY = Snap(y + (ShowNames ? TextH : (rowH - barH) / 2));
                bool bucket = k >= shown;
                int node = bucket ? -1 : Tree.ChildList[s + k];
                long m = bucket ? rest : Tree.MetricOf(node);
                _rows.Add(new Row { Node = node, Y = y, BarY = barY, BarH = barH, Bytes = m, Count = bucket ? c - shown : 0 });
                // the whole row takes the mouse; the coloured parts of its bar lie on top of it
                Cells.Add(new Cell { Node = node, Parent = Root, Box = new Rect(0, y, _w, Math.Max(Px, Snap(rowH) - 2 * Px)), Flat = true, Bytes = m, Count = bucket ? c - shown : 0 });
                double len = Math.Max(2 * Px, _w * m / largest);
                if (bucket) Cells.Add(new Cell { Node = -1, Parent = Root, Depth = 1, Box = new Rect(0, barY, Snap(len), barH), Color = Theme.BucketArgb, Bytes = m, Count = c - shown });
                else AddParts(node, k, len, barY, barH, m, now);
            }
        }

        /// <summary>Splits one bar into the largest things inside that folder; whatever is too thin to see ends the bar as one muted part.</summary>
        void AddParts(int node, int index, double len, double y, double h, long bytes, long now)
        {
            uint color = Visuals.NodeColor(Tree, node, Mode, index, 0, now, Palette);
            int cs = Tree.ChildStart[node], cc = Tree.IsDir(node) ? Tree.ChildCount[node] : 0;
            double x = 0;
            long used = 0;
            int j = 0;
            if (len >= 10)
            {
                for (; j < cc; j++)
                {
                    int sub = Tree.ChildList[cs + j];
                    long sm = Tree.MetricOf(sub);
                    if (sm <= 0) break;
                    double sw = len * sm / bytes;
                    if (sw < 3) break;
                    // In folder colouring a bar keeps its folder's hue and its parts step towards lighter, so the bar
                    // still reads as one thing; in the other colourings every part shows its own type or age.
                    uint part = Mode == ColorMode.Folder ? Visuals.Shade(color, Math.Min(0.42, j * 0.07)) : Visuals.NodeColor(Tree, sub, Mode, index, 1, now, Palette);
                    double left = Snap(x), right = Snap(x + sw);
                    Cells.Add(new Cell { Node = sub, Parent = node, Depth = 1, Box = new Rect(left, y, Math.Max(Px, right - left - (sw >= 4 ? Px : 0)), h), Color = part, Bytes = sm });
                    x += sw;
                    used += sm;
                }
            }
            double restW = len - x;
            if (j == 0)
                Cells.Add(new Cell { Node = node, Parent = Root, Depth = 1, Box = new Rect(0, y, Math.Max(2 * Px, Snap(len)), h), Color = color, Bytes = bytes });
            else if (restW >= Px && bytes - used > 0)
                Cells.Add(new Cell { Node = -1, Parent = node, Depth = 1, Box = new Rect(Snap(x), y, Math.Max(Px, Snap(len) - Snap(x)), h), Color = Visuals.Shade(Visuals.Desaturate(color, 0.4), -0.5), Bytes = bytes - used, Count = cc - j });
        }

        protected override void DrawUnder(DrawingContext dc)
        {
            foreach (var r in _rows)
                LayoutMetrics.DrawBox(dc, TrackBrush, new Rect(0, r.BarY, _w, r.BarH), 3);
            dc.DrawRectangle(LineBrush, null, new Rect(0, Snap(HeaderH - 5), _w, Px));
        }

        protected override void DrawOver(DrawingContext dc)
        {
            long total = Tree.MetricOf(Root);
            // Narrow panes need the item names more than a separate percentage column. Hover still gives both.
            double percentWidth = _w >= 190 ? 46 : 2;
            const double textLeft = 22;
            // header: the shown folder and its size; it leads up, like the centre of the sunburst
            bool canGoUp = AppState.I.CanGoUpFrom(Tree, Root);
            DrawIcon(dc, canGoUp ? "IcArrowUp" : "IcFolder", 2, 5, 14, canGoUp ? UpBrush : Visuals.FolderBrush);
            var whole = Text(Format.Bytes(total), 13, Ink, semibold: true);
            double sizeLeft = _w - percentWidth - whole.Width;
            var title = Line(NameOf(Root), 13, Ink, sizeLeft - textLeft - 8, semibold: true);
            dc.DrawText(title, new Point(textLeft, 3));
            dc.DrawText(whole, new Point(sizeLeft, 3));

            if (!ShowNames) return;
            foreach (var r in _rows)
            {
                bool dir = r.Node >= 0 && Tree.IsDir(r.Node);
                if (r.Node >= 0) DrawIcon(dc, dir ? "IcFolder" : "IcFile", 2, r.Y + 3, 13, dir ? Visuals.FolderBrush : Visuals.FileBrush);
                string name = r.Node >= 0 ? NameOf(r.Node) : $"{r.Count:N0} smaller items";
                var sizeFt = Text(Format.Bytes(r.Bytes), 12.5, Ink, semibold: true);
                sizeLeft = _w - percentWidth - sizeFt.Width;
                double left = r.Node >= 0 ? textLeft : 2;
                var nameFt = Line(name, 12.5, r.Node >= 0 ? Ink : InkSoft, sizeLeft - left - 8);
                dc.DrawText(nameFt, new Point(left, r.Y + 1));
                dc.DrawText(sizeFt, new Point(sizeLeft, r.Y + 1));
                if (percentWidth <= 2) continue;
                var pctFt = Text(total > 0 ? Format.Percent(r.Bytes / (double)total) : "", 11.5, Visuals.FileBrush);
                dc.DrawText(pctFt, new Point(_w - pctFt.Width - 2, r.Y + 2));
            }
        }
    }
}
