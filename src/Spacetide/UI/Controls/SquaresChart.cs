using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Squares: the folder as a sheet of small squares that each stand for the same amount of space, so space can be
    /// counted - "Videos is forty squares, a square is a gigabyte".  The squares of one folder lie together (they
    /// follow a curve that fills the sheet without jumping), and the shades inside a folder are the things in it.
    /// </summary>
    public sealed class SquaresChart : CellChart
    {
        struct Plate
        {
            public int Node;
            public double X, Y, Room;
            public uint Color;
        }

        readonly List<Plate> _tags = new List<Plate>();
        string _unit = "";
        int[] _path = new int[0];
        int[] _owner = new int[0];   // for every place on the sheet, which of the folder's things its square belongs to
        int[] _cellAt = new int[0];  // ...and which cell its square is
        int _cols, _rows;
        double _side, _ox, _oy;

        protected override bool Grouped => true;

        /// <summary>The squares of a folder are those of everything inside it.</summary>
        protected override bool Shows(Cell c, int node) => c.Node >= 0 && !c.Flat && Tree.IsAncestorOrSelf(node, c.Node);

        protected override void Layout(Size size, long now)
        {
            _tags.Clear();
            _unit = "";
            double w = size.Width, h = size.Height - HeadH;
            long total = Tree.MetricOf(Root);
            AddHead(w, total);
            if (total <= 0 || h < 30) return;
            // about 1,500 squares, each large enough to point at
            _side = Snap(Math.Max(9, Math.Min(22, Math.Sqrt(w * h / 1500))) * (Detail == 0 ? 0.75 : Detail == 2 ? 1.5 : 1));
            _cols = Math.Max(1, (int)(w / _side));
            _rows = Math.Max(1, (int)(h / _side));
            int n = _cols * _rows;
            _ox = Snap((w - _cols * _side) / 2);
            _oy = Snap(HeadH + (h - _rows * _side) / 2);
            if (_path.Length != n || _pathCols != _cols)
            {
                _path = Curve(_cols, _rows);
                _pathCols = _cols;
            }
            _unit = "Each square is " + Format.Bytes(total / n);
            if (_owner.Length != n)
            {
                _owner = new int[n];
                _cellAt = new int[n];
            }
            Array.Clear(_cellAt, 0, n);   // 0: no square there (the first cell is the strip above the sheet)

            var top = Share(Root, n, out long rest, out int restCount);
            int at = 0;
            for (int k = 0; k < top.Count; k++)
            {
                int node = top[k].Node, count = Math.Min(top[k].Squares, n - at);   // (never past the sheet)
                if (count <= 0) continue;
                for (int i = at; i < at + count; i++) _owner[_path[i]] = k;
                if (node < 0)
                {
                    Fill(at, count, -1, Root, Theme.BucketArgb, rest, restCount);
                    at += count;
                    continue;
                }
                uint color = Visuals.NodeColor(Tree, node, Mode, k, 0, now, Palette);
                long bytes = Tree.MetricOf(node);
                int start = at;
                long innerRest = 0;
                int innerCount = 0;
                // the shades inside a patch are what the folder holds - for a chain of folders, what the last one does
                int end = Tree.IsDir(node) && Tree.ChildCount[node] > 0 ? ChainEnd(node) : node;
                var inner = count >= 2 && Tree.IsDir(end) && Tree.ChildCount[end] > 0 ? Share(end, count, out innerRest, out innerCount) : null;
                if (inner == null || inner.Count < 2) Fill(at, count, node, Root, color, bytes, 0);
                else
                {
                    int sub = at, j = 0;
                    foreach (var part in inner)
                    {
                        if (part.Squares == 0) continue;
                        // in folder colouring a folder keeps its hue and its parts step lighter and back, so each
                        // is told from its neighbour; in the other colourings every part has its own colour
                        uint shade = part.Node < 0 ? Visuals.Shade(Visuals.Desaturate(color, 0.4), -0.45)
                            : Mode == ColorMode.Folder ? Visuals.Shade(color, 0.09 * (j % 5)) : Visuals.NodeColor(Tree, part.Node, Mode, k, 1, now, Palette);
                        if (part.Node < 0) Fill(sub, part.Squares, -1, end, shade, innerRest, innerCount);
                        else Fill(sub, part.Squares, part.Node, end, shade, Tree.MetricOf(part.Node), 0);
                        sub += part.Squares;
                        j++;
                    }
                }
                at += count;
                if (count >= 8) AddTag(node, start, count, color);
            }
        }

        int _pathCols;

        internal struct Part
        {
            public int Node, Squares;
            public double Exact;
        }

        /// <summary>
        /// Shares <paramref name="squares"/> out among the things in a folder by size, largest first: each gets its
        /// share rounded down, and the squares left over go to those that were rounded down by most.  What is too
        /// small for half a square is counted together (node -1, last).
        /// </summary>
        List<Part> Share(int dir, int squares, out long rest, out int restCount)
        {
            var parts = new List<Part>();
            long total = Tree.MetricOf(dir), used = 0;
            int s = Tree.ChildStart[dir], c = Tree.ChildCount[dir], k = 0;
            for (; k < c && total > 0; k++)
            {
                int ch = Tree.ChildList[s + k];
                long m = Tree.MetricOf(ch);
                double exact = (double)squares * m / total;
                if (m <= 0 || exact < 0.5) break;
                parts.Add(new Part { Node = ch, Exact = exact });
                used += m;
            }
            rest = Math.Max(0, total - used);
            restCount = c - k;
            if (rest > 0 && total > 0) parts.Add(new Part { Node = -1, Exact = (double)squares * rest / total });
            Round(parts, squares);
            return parts;
        }

        /// <summary>Whole squares for exact shares, adding up to <paramref name="squares"/> (the largest remainders first).</summary>
        internal static void Round(List<Part> list, int squares)
        {
            if (list.Count == 0) return;
            int given = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                p.Squares = (int)Math.Floor(p.Exact);
                given += p.Squares;
                list[i] = p;
            }
            while (given < squares)
            {
                int best = -1;
                double most = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    double left = list[i].Exact - list[i].Squares;
                    if (left > most) { most = left; best = i; }
                }
                var p = list[best];
                p.Squares++;
                p.Exact = p.Squares;   // has had its extra square
                list[best] = p;
                given++;
            }
        }

        void Fill(int from, int count, int node, int parent, uint color, long bytes, int items)
        {
            double gap = _side >= 12 ? 2 * Px : Px;
            for (int i = from; i < from + count && i < _path.Length; i++)
            {
                int cell = _path[i];
                _cellAt[cell] = Cells.Count;
                Cells.Add(new Cell
                {
                    Node = node, Parent = parent, Depth = parent == Root ? 0 : 1, Color = color, Bytes = bytes, Count = items,
                    Box = new Rect(_ox + cell % _cols * _side, _oy + cell / _cols * _side, _side - gap, _side - gap),
                });
            }
        }

        /// <summary>The selection is one line around all of its squares, not a frame around each.</summary>
        protected override bool DrawSelection(DrawingContext dc, int node)
        {
            if (_cellAt.Length != _cols * _rows || Cells.Count <= 1) return true;
            bool In(int x, int y)
            {
                if (x < 0 || y < 0 || x >= _cols || y >= _rows) return false;
                int i = _cellAt[x + y * _cols];
                return i > 0 && i < Cells.Count && Shows(Cells[i], node);
            }
            double half = (_side >= 12 ? 2 * Px : Px) / 2, t = 2;
            for (int y = 0; y < _rows; y++)
                for (int x = 0; x < _cols; x++)
                {
                    if (!In(x, y)) continue;
                    double l = _ox + x * _side - half, top = _oy + y * _side - half;
                    if (!In(x - 1, y)) dc.DrawRectangle(UpBrush, null, new Rect(l - t / 2, top - t / 2, t, _side + t));
                    if (!In(x + 1, y)) dc.DrawRectangle(UpBrush, null, new Rect(l + _side - t / 2, top - t / 2, t, _side + t));
                    if (!In(x, y - 1)) dc.DrawRectangle(UpBrush, null, new Rect(l - t / 2, top - t / 2, _side + t, t));
                    if (!In(x, y + 1)) dc.DrawRectangle(UpBrush, null, new Rect(l - t / 2, top + _side - t / 2, _side + t, t));
                }
            return true;
        }

        /// <summary>A name for a folder's patch of squares: on the square of the patch nearest its middle.</summary>
        void AddTag(int node, int from, int count, uint color)
        {
            double sx = 0, sy = 0;
            for (int i = from; i < from + count; i++)
            {
                sx += _path[i] % _cols;
                sy += _path[i] / _cols;
            }
            sx /= count;
            sy /= count;
            int best = _path[from];
            double near = double.MaxValue;
            for (int i = from; i < from + count; i++)
            {
                double dx = _path[i] % _cols - sx, dy = _path[i] / _cols - sy, d = dx * dx + dy * dy;
                if (d < near) { near = d; best = _path[i]; }
            }
            _tags.Add(new Plate
            {
                Node = node, Color = color, Room = Math.Sqrt(count) * _side * 1.5,
                X = _ox + (best % _cols + 0.5) * _side, Y = _oy + (best / _cols + 0.5) * _side,
            });
        }

        /// <summary>
        /// Every cell of a grid once, each next to the one before: a Hilbert curve for any width and height (after
        /// Jakub Cerveny's "gilbert").  A run of cells along it is a compact patch, not a long strip.
        /// </summary>
        internal static int[] Curve(int cols, int rows)
        {
            var cells = new int[cols * rows];
            int at = 0;
            if (cols >= rows) Walk(0, 0, cols, 0, 0, rows, cols, cells, ref at);
            else Walk(0, 0, 0, rows, cols, 0, cols, cells, ref at);
            return cells;
        }

        static void Walk(int x, int y, int ax, int ay, int bx, int by, int cols, int[] cells, ref int at)
        {
            int w = Math.Abs(ax + ay), h = Math.Abs(bx + by);
            int dax = Math.Sign(ax), day = Math.Sign(ay), dbx = Math.Sign(bx), dby = Math.Sign(by);
            if (h == 1)
            {
                for (int i = 0; i < w; i++, x += dax, y += day) cells[at++] = x + y * cols;
                return;
            }
            if (w == 1)
            {
                for (int i = 0; i < h; i++, x += dbx, y += dby) cells[at++] = x + y * cols;
                return;
            }
            // halves, rounded down (also below zero)
            int ax2 = ax >> 1, ay2 = ay >> 1, bx2 = bx >> 1, by2 = by >> 1;
            int w2 = Math.Abs(ax2 + ay2), h2 = Math.Abs(bx2 + by2);
            if (2 * w > 3 * h)
            {
                if (w2 % 2 != 0 && w > 2)
                {
                    ax2 += dax;
                    ay2 += day;
                }
                // long and flat: two halves side by side
                Walk(x, y, ax2, ay2, bx, by, cols, cells, ref at);
                Walk(x + ax2, y + ay2, ax - ax2, ay - ay2, bx, by, cols, cells, ref at);
            }
            else
            {
                if (h2 % 2 != 0 && h > 2)
                {
                    bx2 += dbx;
                    by2 += dby;
                }
                // a step up, the long way across, a step down
                Walk(x, y, bx2, by2, ax2, ay2, cols, cells, ref at);
                Walk(x + bx2, y + by2, ax, ay, bx - bx2, by - by2, cols, cells, ref at);
                Walk(x + (ax - dax) + (bx2 - dbx), y + (ay - day) + (by2 - dby), -bx2, -by2, -(ax - ax2), -(ay - ay2), cols, cells, ref at);
            }
        }

        protected override void DrawOver(DrawingContext dc)
        {
            DrawHead(dc, ActualWidth, _unit);
            // a line wherever one thing's squares end and the next one's begin: in the colourings where neighbours
            // can have the same colour, it is what tells them apart
            if (_owner.Length == _cols * _rows && Cells.Count > 1)
            {
                double gap = _side >= 12 ? 2 * Px : Px;
                for (int y = 0; y < _rows; y++)
                    for (int x = 0; x < _cols; x++)
                    {
                        int own = _owner[x + y * _cols];
                        if (x + 1 < _cols && _owner[x + 1 + y * _cols] != own)
                            dc.DrawRectangle(Ink, null, new Rect(_ox + (x + 1) * _side - gap, _oy + y * _side - gap / 2, gap, _side));
                        if (y + 1 < _rows && _owner[x + (y + 1) * _cols] != own)
                            dc.DrawRectangle(Ink, null, new Rect(_ox + x * _side - gap / 2, _oy + (y + 1) * _side - gap, _side, gap));
                    }
            }
            if (!ShowNames) return;
            foreach (var t in _tags)
            {
                var ft = Line(NameOf(t.Node), 11.5, OnDark, Math.Max(36, t.Room), semibold: true);
                if (ft.Width < 14) continue;
                double x = Math.Max(2, Math.Min(ActualWidth - ft.Width - 14, t.X - ft.Width / 2 - 6));
                var pill = new Rect(x, t.Y - ft.Height / 2 - 2, ft.Width + 12, ft.Height + 4);
                // a small plate in the folder's own colour, darkened: readable on any square under it
                LayoutMetrics.DrawBox(dc, BrushFor((Visuals.Shade(t.Color, -0.68) & 0x00FFFFFFu) | 0xE6000000u), pill, 5);
                dc.DrawText(ft, new Point(pill.X + 6, pill.Y + 2));
            }
        }
    }
}
