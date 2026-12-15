using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Scatter: the big things in the shown folder as dots - the higher the larger, the further left the longer
    /// untouched.  What sits top left is large and has not changed for years: the first place to look when space is
    /// needed.  Large folders are opened up into their parts, so the dots are things worth judging one by one.
    /// </summary>
    public sealed class ScatterChart : CellChart
    {
        struct Dot
        {
            public int Node, Branch;
            public long Bytes;
            public double Days;
        }

        struct Tick
        {
            public double At;
            public string Text;
        }

        const int MaxDots = 150;
        const double NewestDays = 0.5;
        static readonly (double Days, string Text)[] Ages =
        {
            (1, "1 day"), (7, "1 week"), (30, "1 month"), (91, "3 months"), (365, "1 year"), (1096, "3 years"), (3653, "10 years"), (10958, "30 years"),
        };

        readonly List<Dot> _dots = new List<Dot>();
        readonly List<Tick> _across = new List<Tick>(), _up = new List<Tick>();
        readonly List<int> _labelled = new List<int>();   // cells, largest first
        Rect _plot;
        long _cutShare, _minShare;

        protected override void Layout(Size size, long now)
        {
            _dots.Clear();
            _across.Clear();
            _up.Clear();
            _labelled.Clear();
            double w = size.Width, h = size.Height;
            long total = Tree.MetricOf(Root);
            AddHead(w, total);
            _plot = new Rect(54, HeadH + 10, Math.Max(0, w - 54 - 14), Math.Max(0, h - HeadH - 10 - 26));
            if (total <= 0 || _plot.Width < 60 || _plot.Height < 60) return;
            _cutShare = Math.Max(1, total / 16);
            _minShare = Math.Max(1, total / 300);
            Cut(Root, 0, -1, now);
            if (_dots.Count == 0) return;
            _dots.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));   // the small ones drawn last, on top

            long most = _dots[0].Bytes, least = _dots[_dots.Count - 1].Bytes;
            double oldest = 0;
            foreach (var d in _dots) oldest = Math.Max(oldest, d.Days);
            // the axis ends on a mark: the first one at or past the oldest thing shown (a year at least)
            double span = Ages[Ages.Length - 1].Days;
            foreach (var a in Ages)
                if (a.Days >= Math.Max(365, oldest)) { span = a.Days; break; }
            double logNew = Math.Log(NewestDays), logOld = Math.Log(span);
            double lo = Math.Log(Math.Max(1, least) * 0.7), hi = Math.Log(Math.Max(2, most) * 1.25);
            double rMax = Math.Max(10, Math.Min(34, Math.Min(_plot.Width, _plot.Height) / 13)) * (Detail == 0 ? 0.7 : Detail == 2 ? 1.4 : 1);
            var inner = new Rect(_plot.X + 12, _plot.Y + 8, Math.Max(1, _plot.Width - 24), Math.Max(1, _plot.Height - 16));
            double X(double days) => inner.Right - (Math.Log(Math.Max(NewestDays, Math.Min(span, days))) - logNew) / (logOld - logNew) * inner.Width;
            double Y(double bytes) => inner.Bottom - (Math.Log(bytes) - lo) / (hi - lo) * inner.Height;

            foreach (var a in Ages)
                if (a.Days <= span) _across.Add(new Tick { At = X(a.Days), Text = a.Text });
            double step = Format.DecimalUnits ? 1000 : 1024;
            // round amounts of each unit (1, 2, 5, 10 ... 500 KB, MB, GB...), as many as have room for their figures
            string[] units = { "KB", "MB", "GB", "TB", "PB" };
            double unit = step;
            for (int u = 0; u < units.Length; u++, unit *= step)
                foreach (int n in new[] { 1, 2, 5, 10, 20, 50, 100, 200, 500 })
                {
                    double mark = unit * n;
                    if (Math.Log(mark) < lo || Math.Log(mark) > hi) continue;
                    double y = Y(mark);
                    if (_up.Count > 0 && Math.Abs(y - _up[_up.Count - 1].At) < 26) continue;
                    _up.Add(new Tick { At = y, Text = n + " " + units[u] });
                }

            RoundPen = new Pen(Theme.Surface, 1);
            RoundPen.Freeze();
            foreach (var d in _dots)
            {
                double r = Math.Max(4, Math.Sqrt(d.Bytes / (double)most) * rMax);
                double cx = X(d.Days), cy = Y(d.Bytes);
                uint color = Visuals.NodeColor(Tree, d.Node, Mode, d.Branch, 0, now, Palette);
                string where = Tree.Parent[d.Node] == Root ? "" : " in " + Within(Tree.Parent[d.Node]);
                Cells.Add(new Cell
                {
                    Node = d.Node, Parent = Root, Box = new Rect(cx - r, cy - r, 2 * r, 2 * r), Round = true, Bytes = d.Bytes,
                    Color = (color & 0x00FFFFFFu) | 0xDC000000u,
                    Note = (Tree.Modified[d.Node] > 0 ? "last changed " + Format.Age(Tree.Modified[d.Node]) : "no date") + where,
                });
                _labelled.Add(Cells.Count - 1);
            }
        }

        /// <summary>The things to plot below a folder: what is large is opened up into its parts (as long as most of it
        /// is in parts worth a dot), what is small is left out.</summary>
        void Cut(int node, int depth, int branch, long now)
        {
            int s = Tree.ChildStart[node], c = Tree.ChildCount[node];
            for (int k = 0; k < c && _dots.Count < MaxDots; k++)
            {
                int ch = Tree.ChildList[s + k];
                long m = Tree.MetricOf(ch);
                if (m < _minShare || m <= 0) break;
                int br = depth == 0 ? k : branch;
                if (depth < 5 && m >= _cutShare && Tree.IsDir(ch) && MostlyLarge(ch, m)) Cut(ch, depth + 1, br, now);
                else
                {
                    long changed = Tree.Modified[ch];
                    _dots.Add(new Dot { Node = ch, Branch = br, Bytes = m, Days = changed <= 0 ? 1e9 : Math.Max(0, (now - changed) / 864000000000.0) });
                }
            }
        }

        bool MostlyLarge(int dir, long bytes)
        {
            long large = 0;
            int s = Tree.ChildStart[dir], c = Tree.ChildCount[dir];
            for (int k = 0; k < c; k++)
            {
                long m = Tree.MetricOf(Tree.ChildList[s + k]);
                if (m < _minShare) break;
                large += m;
            }
            return large >= bytes / 2;
        }

        /// <summary>A folder's path from the shown folder down ("Alex\Videos").</summary>
        string Within(int dir)
        {
            var names = new List<string>();
            for (int v = dir; v >= 0 && v != Root && names.Count < 12; v = Tree.Parent[v]) names.Add(NameOf(v));
            names.Reverse();
            return string.Join("\\", names);
        }

        protected override void DrawUnder(DrawingContext dc)
        {
            if (_dots.Count == 0) return;
            double lastLeft = double.MaxValue;   // the marks run from the newest, at the right, to the oldest
            foreach (var t in _across)
            {
                dc.DrawRectangle(LineBrush, null, new Rect(Snap(t.At), _plot.Y, Px, _plot.Height));
                var ft = Text(t.Text, 10.5, Theme.Muted);
                double x = Math.Max(_plot.X, Math.Min(_plot.Right - ft.Width, t.At - ft.Width / 2));
                if (x + ft.Width > lastLeft - 8) continue;   // no room beside the mark before it
                dc.DrawText(ft, new Point(x, _plot.Bottom + 5));
                lastLeft = x;
            }
            foreach (var t in _up)
            {
                dc.DrawRectangle(LineBrush, null, new Rect(_plot.X, Snap(t.At), _plot.Width, Px));
                var ft = Text(t.Text, 10.5, Theme.Muted);
                dc.DrawText(ft, new Point(_plot.X - ft.Width - 6, t.At - ft.Height / 2));
            }
            dc.DrawRectangle(LineBrush, null, new Rect(_plot.X, Snap(_plot.Bottom), _plot.Width, Px));
        }

        protected override void DrawOver(DrawingContext dc)
        {
            DrawHead(dc, ActualWidth, Words.Get("Higher: larger.  Further left: longer untouched"));
            if (!ShowNames) return;
            // a name inside every dot it fits in; beside the largest of the others, where it covers no dot and no name
            var taken = new List<Rect>();
            foreach (int i in _labelled) taken.Add(Cells[i].Box);
            int beside = 12;
            foreach (int i in _labelled)
            {
                var c = Cells[i];
                double r = c.Box.Width / 2, cx = c.Box.X + r, cy = c.Box.Y + r;
                bool light = IsLight(c.Color);
                var ft = Line(NameOf(c.Node), 11, light ? OnLight : OnDark, 2 * r - 8, semibold: true);
                var whole = Text(NameOf(c.Node), 11, Ink);
                if (r >= 14 && (ft.Width >= whole.Width - 0.5 || ft.Width >= 40))
                {
                    var at = new Rect(cx - ft.Width / 2, cy - ft.Height / 2, ft.Width, ft.Height);
                    dc.DrawText(ft, at.Location);
                    continue;   // (its own dot is taken already)
                }
                if (beside <= 0) continue;
                var name = Line(NameOf(c.Node), 11, Ink, 130);
                foreach (var at in new[]
                {
                    new Rect(cx + r + 4, cy - name.Height / 2, name.Width, name.Height),
                    new Rect(cx - r - 4 - name.Width, cy - name.Height / 2, name.Width, name.Height),
                    new Rect(cx - name.Width / 2, cy - r - name.Height - 1, name.Width, name.Height),
                    new Rect(cx - name.Width / 2, cy + r + 1, name.Width, name.Height),
                })
                {
                    if (at.X < _plot.X || at.Right > ActualWidth - 2 || at.Y < HeadH || at.Bottom > _plot.Bottom) continue;
                    bool free = true;
                    foreach (var t in taken)
                        if (t != c.Box && t.IntersectsWith(at)) { free = false; break; }
                    if (!free) continue;
                    dc.DrawText(name, at.Location);
                    taken.Add(at);
                    beside--;
                    break;
                }
            }
        }
    }
}
