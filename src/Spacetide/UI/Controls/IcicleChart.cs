using System;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Icicle chart: the sunburst unrolled.  The shown folder is the strip on the left, every column to the right is
    /// one level deeper, and the height of a block is its share of the space.  Heights are easier to compare than
    /// angles, and names fit in the blocks.
    /// </summary>
    public sealed class IcicleChart : CellChart
    {
        const double RootW = 30;
        internal const int LevelCount = 7;
        internal int LevelsOverride;
        static uint BucketColor => Theme.BucketArgb;
        int _levels = 5;
        double _colW;

        protected override void Layout(Size size, long now)
        {
            double w = size.Width, h = size.Height;
            long total = Tree.MetricOf(Root);
            Cells.Add(new Cell { Node = UpNode, Parent = Root, Box = new Rect(0, 0, RootW - 3 * Px, h), Color = Theme.ElevatedArgb, Bytes = total });
            if (total <= 0) return;
            // as many levels as fit with room for a name in each (a narrow window shows fewer, wider columns)
            _levels = LevelsOverride > 0 ? LevelsOverride :
                Detail == 0 ? 2 : Detail == 2 ? LevelCount : Math.Max(3, Math.Min(6, (int)((w - RootW) / 96)));
            _colW = (w - RootW) / _levels;
            LayoutNode(Root, 0, 0, h, -1, now);
        }

        void LayoutNode(int node, int depth, double y0, double y1, int branch, long now)
        {
            if (depth >= _levels) return;
            long total = Tree.MetricOf(node);
            if (total <= 0) return;
            double span = y1 - y0;
            // The smallest block worth drawing grows with depth, so the right-hand columns stay calm instead of noisy.
            double min = depth == 0 ? 2 : depth == 1 ? 3 : 4;
            double x = Snap(RootW + depth * _colW);
            double cw = Math.Max(Px, Snap(RootW + (depth + 1) * _colW) - x - 2 * Px);
            double y = y0;
            int s = Tree.ChildStart[node], c = Tree.ChildCount[node];
            int k = 0;
            for (; k < c; k++)
            {
                int ch = Tree.ChildList[s + k];
                long m = Tree.MetricOf(ch);
                if (m <= 0) break;
                double hgt = span * m / total;
                if (hgt < min) break;
                int br = depth == 0 ? k : branch;
                Cells.Add(new Cell
                {
                    Node = ch,
                    Parent = node,
                    Depth = depth,
                    Box = Block(x, cw, y, y + hgt),
                    Color = Visuals.NodeColor(Tree, ch, Mode, br, depth, now, Palette),
                    Bytes = m,
                });
                if (Tree.IsDir(ch) && Tree.ChildCount[ch] > 0 && hgt >= 5) LayoutNode(ch, depth + 1, y, y + hgt, br, now);
                y += hgt;
            }
            if (k < c && y1 - y > 0.75)
            {
                long rest = 0;
                for (int j = k; j < c; j++) rest += Tree.MetricOf(Tree.ChildList[s + j]);
                if (rest > 0)
                    Cells.Add(new Cell { Node = -1, Parent = node, Depth = depth, Box = Block(x, cw, y, Math.Min(y1, y + span * rest / total)), Color = BucketColor, Bytes = rest, Count = c - k });
            }
        }

        /// <summary>A block between two heights, with one pixel of air under it when it is tall enough to spare one.</summary>
        Rect Block(double x, double w, double top, double bottom)
        {
            double t = Snap(top), b = Snap(bottom);
            double h = b - t;
            if (h >= 3 * Px) h -= Px;
            return new Rect(x, t, w, Math.Max(Px, h));
        }

        protected override void DrawOver(DrawingContext dc)
        {
            int budget = 700;
            foreach (var c in Cells)
            {
                if (c.Node == UpNode)
                {
                    DrawRootStrip(dc, c);
                    continue;
                }
                if (budget <= 0) break;
                if (!ShowNames || c.Box.Width < 40 || c.Box.Height < 13) continue;
                bool light = IsLight(c.Color);
                string name = c.Node >= 0 ? NameOf(c.Node) : $"{c.Count:N0} smaller";
                var nameFt = Line(name, c.Box.Height < 17 ? 10.5 : 12, c.Node < 0 ? (light ? OnLightSoft : OnDarkSoft) : light ? OnLight : OnDark, c.Box.Width - 12, semibold: c.Node >= 0);
                if (nameFt.Width < 14) continue;
                bool two = c.Box.Height >= 34;
                double textH = nameFt.Height + (two ? 14 : 0);
                double ty = c.Box.Y + (c.Box.Height - textH) / 2;
                dc.DrawText(nameFt, new Point(c.Box.X + 6, ty));
                if (two)
                {
                    var sizeFt = Line(Format.Bytes(c.Bytes), 11, light ? OnLightSoft : OnDarkSoft, c.Box.Width - 12);
                    dc.DrawText(sizeFt, new Point(c.Box.X + 6, ty + nameFt.Height - 1));
                }
                budget--;
            }
        }

        /// <summary>The shown folder, written bottom to top along the left edge; an arrow says it leads up.</summary>
        void DrawRootStrip(DrawingContext dc, Cell c)
        {
            bool canGoUp = AppState.I.CanGoUpFrom(Tree, Root);
            double cx = c.Box.X + c.Box.Width / 2, cy = c.Box.Y + c.Box.Height / 2;
            double top = canGoUp ? 28 : 8;
            if (canGoUp) DrawIcon(dc, "IcArrowUp", cx - 7, 8, 14, UpBrush);
            var ft = Line(NameOf(Root) + "   " + Format.Bytes(c.Bytes), 12, Ink, Math.Max(20, c.Box.Height - top - 12));
            double mid = top + (c.Box.Height - top) / 2;
            dc.PushTransform(new RotateTransform(-90, cx, mid));
            dc.DrawText(ft, new Point(cx - ft.Width / 2, mid - ft.Height / 2));
            dc.Pop();
        }
    }
}
