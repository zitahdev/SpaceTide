using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Name cloud: the names of what is in the shown folder, each written as large as the space it takes.  Nothing to
    /// decode - the biggest word is the biggest thing - and the one chart in which every name is read at once.
    /// </summary>
    public sealed class CloudChart : CellChart
    {
        struct Word
        {
            public FormattedText Name, Size;
            public Rect Box;
        }

        const int MaxWords = 70;
        readonly List<Word> _words = new List<Word>();
        int _left;

        /// <summary>
        /// The spiral every word is tried along, outwards from the middle: the same for every word and every chart, so
        /// its steps are worked out once. A sine and a cosine at each of up to 3,000 steps a word were most of what a
        /// folder of many items took, as nearly every word after the chart is full walks it to the end.
        /// </summary>
        const int SpiralSteps = 3000;
        static readonly double[] SpiralX = new double[SpiralSteps], SpiralY = new double[SpiralSteps], SpiralRadius = MakeSpiral();
        // the middle of the box at each step, in this chart (the spiral is wider than tall as the chart is)
        readonly double[] _stepX = new double[SpiralSteps], _stepY = new double[SpiralSteps];

        /// <summary>Radius × cosine and radius × sine of each step, and its radius, worked out as the walk did.</summary>
        static double[] MakeSpiral()
        {
            var radii = new double[SpiralSteps];
            double angle = 0;
            for (int step = 0; step < SpiralSteps; step++)
            {
                double radius = 1.5 * angle;
                SpiralX[step] = radius * Math.Cos(angle);
                SpiralY[step] = radius * Math.Sin(angle);
                radii[step] = radius;
                angle += Math.Max(0.04, 7 / (radius + 7));
            }
            return radii;
        }

        /// <summary>
        /// Whether a name still fits is only known once it is measured, and measuring a name is most of what the cloud
        /// costs: in a folder of tens of thousands of items with long names (C:\Windows\WinSxS) the chart was full after
        /// a dozen and the rest took seconds to find no room. The names are tried in the order of their size as before,
        /// but a few milliseconds at a time: the first with the frame that shows the folder, the rest while the window
        /// has nothing else to do, and a name found room for later is drawn when it is found. The picture in the end is
        /// the same; another folder, size or setting starts afresh and leaves what was left.
        /// </summary>
        const int SliceMs = 6;
        int _generation;                     // the layout's number: what is left of an earlier one is let go
        int _first, _count, _next;           // where the folder's items start, how many, and the next to try
        int _steps, _placed, _blocker;
        long _most, _now;
        double _big;
        Rect _area;
        // The smallest box that found no room.  One no smaller finds none either - the same places are tried, and
        // the words in the way only get more - so the spiral is not walked for it: in a folder of very many items
        // nearly every word after the chart is full, 3,000 places each.
        double _fullWidth, _fullHeight;
        // the words placed so far, as plain numbers: the spiral below asks "clear of all of them?" up to 3,000 times
        // a word, which through Rect.IntersectsWith was most of what drawing the chart took (an edge that touches
        // counts as in the way, as it does there)
        readonly double[] _wordLeft = new double[MaxWords], _wordTop = new double[MaxWords],
                          _wordRight = new double[MaxWords], _wordBottom = new double[MaxWords];

        protected override void Layout(Size size, long now)
        {
            _words.Clear();
            _left = 0;
            _generation++;
            _next = _count = 0;
            double w = size.Width, h = size.Height;
            long total = Tree.MetricOf(Root);
            AddHead(w, total);
            var area = new Rect(2, HeadH, w - 4, h - HeadH - 2);
            if (total <= 0 || area.Width < 40 || area.Height < 40) return;
            int s = Tree.ChildStart[Root], c = Tree.ChildCount[Root];
            long most = c > 0 ? Tree.MetricOf(Tree.ChildList[s]) : 0;
            if (most <= 0) return;
            _big = Math.Max(20, Math.Min(76, Math.Sqrt(area.Width * area.Height) / 8.5)) * (Detail == 0 ? 0.75 : Detail == 2 ? 1.25 : 1);
            double wide = Math.Max(0.7, Math.Min(2.4, area.Width / area.Height));
            double mx = area.X + area.Width / 2, my = area.Y + area.Height / 2;
            // the steps within reach of the chart, and where each puts a word's middle
            double reach = area.Width + area.Height;
            for (_steps = 0; _steps < SpiralSteps && SpiralRadius[_steps] <= reach; _steps++)
            {
                _stepX[_steps] = mx + SpiralX[_steps] * wide;
                _stepY[_steps] = my + SpiralY[_steps];
            }
            _area = area;
            _first = s;
            _count = c;
            _most = most;
            _now = now;
            _placed = _blocker = 0;
            _fullWidth = _fullHeight = double.MaxValue;
            Place();
        }

        /// <summary>Tries the next names for a slice of time, and leaves the rest for when the window is idle.</summary>
        void Place()
        {
            var clock = Stopwatch.StartNew();
            const double small = 10.5;
            var area = _area;
            double areaRight = area.Right, areaBottom = area.Bottom;
            for (; _next < _count && _words.Count < MaxWords; _next++)
            {
                if (clock.ElapsedMilliseconds >= SliceMs)
                {
                    int generation = _generation;
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => PlaceMore(generation)));
                    break;
                }
                int k = _next;
                int ch = Tree.ChildList[_first + k];
                long m = Tree.MetricOf(ch);
                if (m <= 0)
                {
                    _next = _count;
                    break;
                }
                double font = small + (_big - small) * Math.Sqrt(m / (double)_most);
                uint color = Visuals.NodeColor(Tree, ch, Mode, k, 0, _now, Palette);
                if (Theme.IsLight) color = Visuals.Shade(color, -0.3);   // a pale hue would be lost on the white card
                var name = Line(NameOf(ch), font, BrushFor(color), area.Width * 0.9, semibold: true);
                var bytes = ShowNames && font >= 14 ? Text(Format.Bytes(m), Math.Max(10, Math.Min(15, font * 0.42)), InkSoft) : null;
                double bw = Math.Max(name.Width, bytes?.Width ?? 0) + 12, bh = name.Height + (bytes != null ? bytes.Height - 2 : 0) + 4;
                if (bw >= _fullWidth && bh >= _fullHeight) continue;
                // outwards along a spiral from the middle, to the first place where the word is clear of the others
                Rect box = Rect.Empty;
                double halfWidth = bw / 2, halfHeight = bh / 2;
                for (int step = 0; step < _steps; step++)
                {
                    double l = _stepX[step] - halfWidth, tp = _stepY[step] - halfHeight, r = l + bw, b = tp + bh;
                    if (l < area.X || tp < area.Y || r > areaRight || b > areaBottom) continue;
                    // the word that was in the way at the last step is the likeliest to be in the way again: it goes first
                    bool free = true;
                    int blocker = _blocker;
                    if (blocker < _placed && l <= _wordRight[blocker] && r >= _wordLeft[blocker] && tp <= _wordBottom[blocker] && b >= _wordTop[blocker]) free = false;
                    for (int i = 0; free && i < _placed; i++)
                        if (l <= _wordRight[i] && r >= _wordLeft[i] && tp <= _wordBottom[i] && b >= _wordTop[i]) { free = false; _blocker = i; }
                    if (!free) continue;
                    box = new Rect(l, tp, bw, bh);
                    break;
                }
                if (box.IsEmpty)
                {
                    // no room left for a word this size: a smaller one may still fit
                    if (bw <= _fullWidth && bh <= _fullHeight) { _fullWidth = bw; _fullHeight = bh; }
                    continue;
                }
                _wordLeft[_placed] = box.Left; _wordTop[_placed] = box.Top; _wordRight[_placed] = box.Right; _wordBottom[_placed] = box.Bottom;
                _placed++;
                Cells.Add(new Cell { Node = ch, Parent = Root, Box = box, Flat = true, Bytes = m });
                _words.Add(new Word { Name = name, Size = bytes, Box = box });
            }
            _left = _count - _words.Count;
        }

        /// <summary>The next slice of names, unless the folder has been laid out again (or is about to be) since.</summary>
        void PlaceMore(int generation)
        {
            if (generation != _generation || Stale) return;
            if (!IsVisible)
            {
                Refresh();   // hidden meanwhile: laid out afresh when it is shown again
                return;
            }
            int words = _words.Count;
            Place();
            if (_words.Count != words) DrawAgain();
        }

#if TESTS
        /// <summary>True while names of the folder on show are still being tried.</summary>
        internal bool Placing => !Stale && _next < _count && _words.Count < MaxWords;
#endif

        protected override void DrawOver(DrawingContext dc)
        {
            DrawHead(dc, ActualWidth, _left > 0 ? $"The larger the name, the more space ({_left:N0} smaller items hidden)" : Words.Get("The larger the name, the more space"));
            foreach (var word in _words)
            {
                double y = word.Box.Y + 2;
                dc.DrawText(word.Name, new Point(word.Box.X + (word.Box.Width - word.Name.Width) / 2, y));
                if (word.Size != null) dc.DrawText(word.Size, new Point(word.Box.X + (word.Box.Width - word.Size.Width) / 2, y + word.Name.Height - 2));
            }
        }
    }
}
