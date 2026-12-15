using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Flow: the shown folder as a bar on the left, and a band from it to each thing inside it, as wide as that thing
    /// is large - and on from there, level by level.  Where the space goes is followed with the eye, like water
    /// through a delta; names stand beside the bars, not squeezed into them.
    /// </summary>
    public sealed class FlowChart : CellChart
    {
        struct Band
        {
            public double X0, X1, FromTop, FromBottom, ToTop, ToBottom;
            public uint Color;
        }

        struct Stop
        {
            public int Node, Parent, Count;
            public double X, Y, H, LabelW;
            public long Bytes;
            public uint Color;
        }

        const double BarW = 10;
        readonly List<Band> _bands = new List<Band>();
        readonly List<Stop> _stops = new List<Stop>();
        double[] _x = new double[0], _next = new double[0];
        int _levels;
        double _top, _bottom;

        protected override void Layout(Size size, long now)
        {
            _bands.Clear();
            _stops.Clear();
            double w = size.Width, h = size.Height;
            long total = Tree.MetricOf(Root);
            AddHead(w, total);
            if (total <= 0) return;
            // as many levels as fit with room for a name beside each bar
            _levels = Detail == 0 ? 2 : Detail == 2 ? 5 : Math.Max(2, Math.Min(5, (int)(w / 150)));
            double unit = w / (0.4 + (_levels - 1) + 0.85);
            _x = new double[_levels + 1];
            _next = new double[_levels + 1];
            for (int k = 1; k <= _levels; k++) _x[k] = Snap(0.4 * unit + (k - 1) * unit);
            _top = HeadH + 2;
            _bottom = h - 2;
            double room = _bottom - _top;
            // Once to see how much the gaps between the bars push the columns down, then again with the bars that
            // much shorter; what a last folder's gaps still add is squeezed out of every height alike.
            double over = Run(room / total, now, false) - _bottom;
            double scale = over > 0 ? room / total * Math.Max(0.45, (room - over) / room) : room / total;
            double end = Run(scale, now, true);
            double squeeze = end > _bottom ? room / (end - _top) : 1;
            for (int i = 0; i < _stops.Count; i++)
            {
                var s = _stops[i];
                s.Y = Snap(_top + (s.Y - _top) * squeeze);
                s.H = Math.Max(Px, s.H * squeeze);
                _stops[i] = s;
            }
            for (int i = 0; i < _bands.Count; i++)
            {
                var b = _bands[i];
                b.FromTop = _top + (b.FromTop - _top) * squeeze;
                b.FromBottom = _top + (b.FromBottom - _top) * squeeze;
                b.ToTop = _top + (b.ToTop - _top) * squeeze;
                b.ToBottom = _top + (b.ToBottom - _top) * squeeze;
                _bands[i] = b;
            }
            // the shown folder: its bar leads up, like the strip above
            Cells.Add(new Cell { Node = UpNode, Parent = Root, Box = new Rect(0, _top, BarW, Math.Max(Px, total * scale * squeeze)), Color = Theme.ElevatedArgb, Bytes = total });
            foreach (var s in _stops)
            {
                // the name beside the bar takes the mouse with it; the bar itself is what lights up
                double labelW = s.LabelW > 0 && s.H >= 12 ? s.LabelW : 0;
                Cells.Add(new Cell { Node = s.Node, Parent = s.Parent, Box = new Rect(s.X, s.Y, BarW + (labelW > 0 ? 6 + labelW : 0), s.H), Flat = true, Bytes = s.Bytes, Count = s.Count });
                Cells.Add(new Cell { Node = s.Node, Parent = s.Parent, Depth = 1, Box = new Rect(s.X, s.Y, BarW, s.H), Color = s.Color, Bytes = s.Bytes, Count = s.Count });
            }
        }

        /// <summary>Lays the levels out at this many units for a byte; returns how far down the lowest bar reaches.</summary>
        double Run(double scale, long now, bool keep)
        {
            for (int k = 0; k < _next.Length; k++) _next[k] = _top;
            double end = _top;
            Spread(Root, 1, _top, scale, -1, now, keep, ref end);
            return end;
        }

        void Spread(int node, int level, double fromTop, double scale, int branch, long now, bool keep, ref double end)
        {
            if (level > _levels) return;
            long total = Tree.MetricOf(node);
            if (total <= 0) return;
            double gap = level == 1 ? 8 : level == 2 ? 5 : 3, min = level == 1 ? 2 : 3;
            double x = _x[level], labelW = (level < _levels ? _x[level + 1] : ActualWidth) - x - BarW - 14;
            double from = fromTop;           // where on the folder's own bar the next band leaves
            double y = Math.Max(_next[level], fromTop);
            int s = Tree.ChildStart[node], c = Tree.ChildCount[node], k = 0;
            for (; k < c; k++)
            {
                int ch = Tree.ChildList[s + k];
                long m = Tree.MetricOf(ch);
                if (m <= 0) break;
                double hgt = m * scale;
                if (hgt < min) break;
                int br = level == 1 ? k : branch;
                uint color = Visuals.NodeColor(Tree, ch, Mode, br, level - 1, now, Palette);
                if (keep)
                {
                    _stops.Add(new Stop { Node = ch, Parent = node, X = x, Y = y, H = hgt, Bytes = m, Color = color, LabelW = labelW });
                    _bands.Add(new Band { X0 = _x[level - 1] + BarW, X1 = x, FromTop = from, FromBottom = from + hgt, ToTop = y, ToBottom = y + hgt, Color = color });
                }
                if (Tree.IsDir(ch) && Tree.ChildCount[ch] > 0 && hgt >= 6) Spread(ch, level + 1, y, scale, br, now, keep, ref end);
                end = Math.Max(end, y + hgt);
                from += hgt;
                y += hgt + gap;
            }
            if (k < c)
            {
                long rest = 0;
                for (int j = k; j < c; j++) rest += Tree.MetricOf(Tree.ChildList[s + j]);
                double hgt = rest * scale;
                if (hgt >= 1)
                {
                    if (keep)
                    {
                        _stops.Add(new Stop { Node = -1, Parent = node, Count = c - k, X = x, Y = y, H = hgt, Bytes = rest, Color = Theme.BucketArgb, LabelW = labelW });
                        _bands.Add(new Band { X0 = _x[level - 1] + BarW, X1 = x, FromTop = from, FromBottom = from + hgt, ToTop = y, ToBottom = y + hgt, Color = Theme.BucketArgb });
                    }
                    end = Math.Max(end, y + hgt);
                    y += hgt + gap;
                }
            }
            _next[level] = y;
        }

        protected override void DrawUnder(DrawingContext dc)
        {
            // the bands: see-through, so the card shows and the names on them stay readable
            uint alpha = Theme.IsLight ? 0x70000000u : 0x58000000u;
            foreach (var b in _bands)
            {
                double mid = (b.X0 + b.X1) / 2;
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(b.X0, b.FromTop), true, true);
                    ctx.BezierTo(new Point(mid, b.FromTop), new Point(mid, b.ToTop), new Point(b.X1, b.ToTop), true, false);
                    ctx.LineTo(new Point(b.X1, b.ToBottom), true, false);
                    ctx.BezierTo(new Point(mid, b.ToBottom), new Point(mid, b.FromBottom), new Point(b.X0, b.FromBottom), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(BrushFor((b.Color & 0x00FFFFFFu) | alpha), null, g);
            }
        }

        protected override void DrawOver(DrawingContext dc)
        {
            DrawHead(dc, ActualWidth, Words.Get("A band is as wide as what it leads to is large"));
            if (!ShowNames) return;
            int budget = 400;
            foreach (var s in _stops)
            {
                if (budget <= 0) break;
                if (s.H < 12 || s.LabelW < 30) continue;
                string name = s.Node >= 0 ? NameOf(s.Node) : $"{s.Count:N0} smaller";
                double tx = s.X + BarW + 6;
                bool two = s.H >= 30;
                var nameFt = Line(name, s.H < 16 ? 10.5 : 12, s.Node >= 0 ? Ink : InkSoft, s.LabelW, semibold: s.Node >= 0 && s.H >= 16);
                double ty = s.Y + (s.H - nameFt.Height - (two ? 13 : 0)) / 2;
                dc.DrawText(nameFt, new Point(tx, ty));
                if (two) dc.DrawText(Line(Format.Bytes(s.Bytes), 11, InkSoft, s.LabelW), new Point(tx, ty + nameFt.Height - 1));
                else if (s.LabelW - nameFt.Width > 56)
                    dc.DrawText(Text(Format.Bytes(s.Bytes), 10.5, InkSoft), new Point(tx + nameFt.Width + 7, ty + (nameFt.Height - 14) / 2 + 0.5));
                budget--;
            }
        }
    }
}
