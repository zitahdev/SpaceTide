using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Bubbles: every file and folder a circle whose area is the space it takes, and a folder's circle holds the
    /// circles of what is in it.  Less exact than tiles - circles leave gaps - but what belongs together is plain at
    /// a glance, and a big thing deep down stands out as a big circle inside small ones.
    /// </summary>
    public sealed class BubbleChart : CellChart
    {
        const int MaxTop = 44, MaxInner = 26, MaxDepth = 3;
        /// <summary>A folder's circle shows what is inside it from this radius on, and its name above them from the second.</summary>
        const double MinOpen = 24, MinTitled = 40;
        readonly List<Label> _labels = new List<Label>();

        struct Label
        {
            public int Cell;
            public bool Title;     // the name of a folder, above the circles inside it
            public int End;        // ...and of the folders that share its circle, down to this one
        }

        /// <summary>Folders whose only content is one folder share a circle: the first of them, and the last.</summary>
        readonly Dictionary<int, int> _chains = new Dictionary<int, int>();

        protected override bool Shows(Cell c, int node)
        {
            if (c.Node == node) return true;
            if (c.Node < 0 || !_chains.TryGetValue(c.Node, out int end)) return false;
            for (int v = end; v >= 0 && v != c.Node; v = Tree.Parent[v])
                if (v == node) return true;
            return false;
        }

        protected override void Layout(Size size, long now)
        {
            _labels.Clear();
            _chains.Clear();
            double w = size.Width, h = size.Height;
            long total = Tree.MetricOf(Root);
            AddHead(w, total);
            if (total <= 0) return;
            var area = new Rect(0, HeadH, w, h - HeadH);
            // the smallest share worth a circle of its own: about three units across
            double minShare = 3.5 * 3.5 * Math.PI / (0.6 * area.Width * area.Height);
            var items = Gather(Root, MaxTop, minShare, out long rest, out int restCount);
            if (items.Count == 0) return;
            int n = items.Count + (rest > 0 ? 1 : 0);
            var r = new double[n];
            var x = new double[n];
            var y = new double[n];
            var node = new int[n];
            Order(items, rest, r, node);
            // spread sideways in a wide chart, so the circles fill the card and not a disc in its middle
            PackCircles(r, x, y, Math.Max(0.6, Math.Min(2.6, area.Width / area.Height)));
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                x0 = Math.Min(x0, x[i] - r[i]); x1 = Math.Max(x1, x[i] + r[i]);
                y0 = Math.Min(y0, y[i] - r[i]); y1 = Math.Max(y1, y[i] + r[i]);
            }
            double s = Math.Min((area.Width - 4) / (x1 - x0), (area.Height - 4) / (y1 - y0));
            double ox = area.X + area.Width / 2 - (x0 + x1) / 2 * s, oy = area.Y + area.Height / 2 - (y0 + y1) / 2 * s;
            for (int i = 0; i < n; i++)
                Place(node[i], Root, ox + x[i] * s, oy + y[i] * s, r[i] * s, 0, items.IndexOf(node[i]), rest, restCount, now);   // (its place in the folder is its colour)
        }

        /// <summary>The children of a folder worth a circle of their own, largest first; the others as one sum.</summary>
        List<int> Gather(int dir, int max, double minShare, out long rest, out int restCount)
        {
            var list = new List<int>();
            long total = Tree.MetricOf(dir), used = 0;
            int s = Tree.ChildStart[dir], c = Tree.ChildCount[dir], k = 0;
            for (; k < c && list.Count < max; k++)
            {
                int ch = Tree.ChildList[s + k];
                long m = Tree.MetricOf(ch);
                if (m <= 0 || m < total * minShare) break;
                list.Add(ch);
                used += m;
            }
            rest = 0;
            for (int j = k; j < c; j++) rest += Tree.MetricOf(Tree.ChildList[s + j]);
            restCount = c - k;
            if (rest < total * minShare) rest = 0;   // too little for a circle: left out
            return list;
        }

        /// <summary>Radii (the root of the size, so areas compare) with the circle of smaller items where its size puts it.</summary>
        void Order(List<int> items, long rest, double[] r, int[] node)
        {
            int at = 0;
            bool placed = rest <= 0;
            foreach (int ch in items)
            {
                long m = Tree.MetricOf(ch);
                if (!placed && rest >= m)
                {
                    r[at] = Math.Sqrt(rest);
                    node[at++] = -1;
                    placed = true;
                }
                r[at] = Math.Sqrt(m);
                node[at++] = ch;
            }
            if (!placed)
            {
                r[at] = Math.Sqrt(rest);
                node[at] = -1;
            }
        }

        /// <summary>One circle, and - for a folder with room - the circles of what is in it.</summary>
        void Place(int node, int parent, double cx, double cy, double radius, int depth, int branch, long rest, int restCount, long now)
        {
            double pr = Math.Max(0.5, radius - (radius > 6 ? 1 : 0.25));   // a little air between neighbours
            var box = new Rect(cx - pr, cy - pr, 2 * pr, 2 * pr);
            if (node < 0)
            {
                Cells.Add(new Cell { Node = -1, Parent = parent, Depth = depth, Box = box, Color = Theme.BucketArgb, Bytes = rest, Count = restCount, Round = true });
                if (pr >= 22) _labels.Add(new Label { Cell = Cells.Count - 1 });
                return;
            }
            long bytes = Tree.MetricOf(node);
            uint color = Visuals.NodeColor(Tree, node, Mode, branch, depth, now, Palette);
            bool open = Tree.IsDir(node) && Tree.ChildCount[node] > 0 && pr >= MinOpen && depth + 1 < (Detail == 0 ? 1 : Detail == 2 ? 4 : MaxDepth);
            List<int> inner = null;
            long innerRest = 0;
            int innerRestCount = 0;
            bool titled = pr >= MinTitled;
            double ir = pr - (titled ? 10 : 3), icy = cy + (titled ? 6 : 0);
            int end = node;
            if (open)
            {
                end = ChainEnd(node);   // what is shown inside is what the last folder of a chain holds
                double share = 3.2 / (0.85 * ir);
                inner = Gather(end, MaxInner, share * share, out innerRest, out innerRestCount);
                if (inner.Count == 0) open = false;
            }
            if (!open)
            {
                Cells.Add(new Cell { Node = node, Parent = parent, Depth = depth, Box = box, Color = color, Bytes = bytes, Round = true });
                if (pr >= 15) _labels.Add(new Label { Cell = Cells.Count - 1 });
                return;
            }
            // a folder that shows its contents steps back: a dark (on the light theme, pale) disc of its own hue in
            // folder colouring, a neutral one otherwise, so that the colours of what is inside are the ones seen
            // (a disc inside a disc is a step nearer the hue, so that it is told from the one around it)
            uint disc = Mode == ColorMode.Folder ? Visuals.Shade(Visuals.NodeColor(Tree, node, Mode, branch, 0, now, Palette), Theme.IsLight ? 0.7 - 0.16 * depth : -0.66 + 0.17 * depth)
                : depth == 0 ? Theme.TreeFrameArgb : Theme.TreeHeadArgb;
            Cells.Add(new Cell { Node = node, Parent = parent, Depth = depth, Box = box, Color = disc, Bytes = bytes, Round = true });
            if (titled) _labels.Add(new Label { Cell = Cells.Count - 1, Title = true, End = end });
            if (end != node) _chains[node] = end;
            int n = inner.Count + (innerRest > 0 ? 1 : 0);
            var r = new double[n];
            var x = new double[n];
            var y = new double[n];
            var ids = new int[n];
            Order(inner, innerRest, r, ids);
            PackCircles(r, x, y, 1);
            Enclose(r, x, y, out double ex, out double ey, out double er);
            double s = ir / er;
            for (int i = 0; i < n; i++)
                Place(ids[i], end, cx + (x[i] - ex) * s, icy + (y[i] - ey) * s, r[i] * s, depth + 1, branch, innerRest, innerRestCount, now);
        }

        /// <summary>
        /// Places circles of the given radii (largest first) without overlap, close around the first: each new one
        /// touches two that are already there, at the free place nearest the middle.  <paramref name="stretch"/> above
        /// 1 prefers places to the left and right, for a chart that is wider than it is high.
        /// </summary>
        internal static void PackCircles(double[] r, double[] x, double[] y, double stretch)
        {
            int n = r.Length;
            if (n == 0) return;
            x[0] = y[0] = 0;
            if (n == 1) return;
            x[1] = r[0] + r[1];
            y[1] = 0;
            for (int k = 2; k < n; k++)
            {
                double best = double.MaxValue, bx = 0, by = 0;
                for (int i = 0; i < k; i++)
                    for (int j = i + 1; j < k; j++)
                    {
                        double dx = x[j] - x[i], dy = y[j] - y[i], d = Math.Sqrt(dx * dx + dy * dy);
                        double ri = r[i] + r[k], rj = r[j] + r[k];
                        if (d > ri + rj || d < 1e-12) continue;   // too far apart for one circle to touch both
                        double a = (ri * ri - rj * rj + d * d) / (2 * d);
                        double hh = ri * ri - a * a;
                        if (hh < 0) continue;
                        double up = Math.Sqrt(hh), mx = x[i] + a * dx / d, my = y[i] + a * dy / d;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            double cx = mx - side * up * dy / d, cy = my + side * up * dx / d;
                            double score = cx * cx / (stretch * stretch) + cy * cy;
                            if (score >= best) continue;
                            bool free = true;
                            for (int m = 0; m < k && free; m++)
                            {
                                if (m == i || m == j) continue;
                                double ex = cx - x[m], ey = cy - y[m], rr = r[m] + r[k];
                                if (ex * ex + ey * ey < rr * rr * (1 - 1e-9)) free = false;
                            }
                            if (!free) continue;
                            best = score;
                            bx = cx;
                            by = cy;
                        }
                    }
                if (best == double.MaxValue)
                {
                    // (never seen: there is always a free place on the outside) - to the right of everything
                    for (int m = 0; m < k; m++) bx = Math.Max(bx, x[m] + r[m]);
                    bx += r[k];
                    by = 0;
                }
                x[k] = bx;
                y[k] = by;
            }
        }

        /// <summary>The smallest circle around all of them, near enough: from the middle of their bounds, step by step
        /// towards whichever circle reaches out furthest, for as long as that makes the circle around them smaller.</summary>
        internal static void Enclose(double[] r, double[] x, double[] y, out double cx, out double cy, out double radius)
        {
            int n = r.Length;
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                x0 = Math.Min(x0, x[i] - r[i]); x1 = Math.Max(x1, x[i] + r[i]);
                y0 = Math.Min(y0, y[i] - r[i]); y1 = Math.Max(y1, y[i] + r[i]);
            }
            cx = (x0 + x1) / 2;
            cy = (y0 + y1) / 2;
            double Reach(double px, double py, out int which)
            {
                double far = 0;
                which = 0;
                for (int i = 0; i < n; i++)
                {
                    double d = Math.Sqrt((x[i] - px) * (x[i] - px) + (y[i] - py) * (y[i] - py)) + r[i];
                    if (d > far) { far = d; which = i; }
                }
                return far;
            }
            radius = Reach(cx, cy, out int furthest);
            double step = radius / 2;
            while (step > radius * 1e-4)
            {
                double dx = x[furthest] - cx, dy = y[furthest] - cy, d = Math.Sqrt(dx * dx + dy * dy);
                if (d < 1e-12) break;
                double nx = cx + dx / d * step, ny = cy + dy / d * step;
                double nr = Reach(nx, ny, out int nf);
                if (nr < radius)
                {
                    cx = nx;
                    cy = ny;
                    radius = nr;
                    furthest = nf;
                }
                else step /= 2;
            }
        }

        protected override void DrawOver(DrawingContext dc)
        {
            DrawHead(dc, ActualWidth, Words.Get("A circle's area is its size"));
            if (!ShowNames) return;
            foreach (var l in _labels)
            {
                var c = Cells[l.Cell];
                double r = c.Box.Width / 2, cx = c.Box.X + r, cy = c.Box.Y + r;
                bool light = IsLight(c.Color);
                if (l.Title)
                {
                    // above the circles inside: as wide as the disc is, that far from its top
                    double room = 2 * Math.Sqrt(Math.Max(0, r * r - (r - 13) * (r - 13))) - 10;
                    var title = Line(ChainName(c.Node, l.End), 11, light ? OnLight : OnDark, room, semibold: true);
                    if (title.Width >= 14) dc.DrawText(title, new Point(cx - title.Width / 2, c.Box.Y + 5));
                    continue;
                }
                string name = c.Node >= 0 ? NameOf(c.Node) : $"{c.Count:N0} smaller";
                var nameFt = Line(name, r < 24 ? 10.5 : 12, c.Node < 0 ? (light ? OnLightSoft : OnDarkSoft) : light ? OnLight : OnDark, 2 * r - 8, semibold: c.Node >= 0);
                if (nameFt.Width < 14) continue;
                bool two = r >= 30;
                double textH = nameFt.Height + (two ? 14 : 0), ty = cy - textH / 2;
                dc.DrawText(nameFt, new Point(cx - nameFt.Width / 2, ty));
                if (!two) continue;
                var sizeFt = Line(Format.Bytes(c.Bytes), 11, light ? OnLightSoft : OnDarkSoft, 2 * r - 12);
                dc.DrawText(sizeFt, new Point(cx - sizeFt.Width / 2, ty + nameFt.Height - 1));
            }
        }
    }
}
