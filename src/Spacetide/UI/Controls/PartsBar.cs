using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// A file - or a drive - as a bar, while it is worked on: the pieces it lies in, one beside the other; how far
    /// it is filled in, which shows the piece that is being filled; the stretches of it that are gone; and marks
    /// where something was found.
    /// </summary>
    public sealed class PartsBar : FrameworkElement
    {
        double[] _ends = { 1 };                 // where each piece ends, as a share of the whole (the last: 1)
        double[] _gone = new double[0];         // stretches that are not there any more: pairs (from, to)
        readonly List<double> _marks = new List<double>();
        double _filled;
        Recovery.DamageRange[] _damage;
        long _fileBytes;
        int _selectedRange = -1;

        /// <summary>The pieces now shown, and how far they are filled (for the page's own check).</summary>
        public int Pieces => _ends.Length;
        public double Filled => _filled;
        public int Marks => _marks.Count;

        /// <summary>A new thing to show: its pieces by their lengths (any unit), and the stretches of it that are gone
        /// (pairs, from and to, in the same unit).  Nothing is filled yet.</summary>
        public void Show(long[] pieces, long[] gone = null)
        {
            _damage = null;
            long all = 0;
            foreach (long p in pieces ?? new long[0]) all += Math.Max(0, p);
            var ends = new List<double>();
            long upTo = 0;
            if (all > 0)
                foreach (long p in pieces)
                {
                    if (p <= 0) continue;
                    upTo += p;
                    ends.Add(upTo / (double)all);
                }
            _ends = ends.Count > 0 ? ends.ToArray() : new[] { 1.0 };
            _ends[_ends.Length - 1] = 1;
            _gone = new double[gone == null || all == 0 ? 0 : gone.Length / 2 * 2];
            for (int i = 0; i < _gone.Length; i++) _gone[i] = Math.Max(0, Math.Min(1, gone[i] / (double)all));
            _marks.Clear();
            _filled = 0;
            InvalidateVisual();
        }

        internal void ShowDamage(long bytes, Recovery.DamageRange[] damage)
        {
            _fileBytes = bytes;
            _damage = damage;
            _selectedRange = -1;
            InvalidateVisual();
        }

        internal void SelectRange(int index) { _selectedRange = index; InvalidateVisual(); }

        /// <summary>How far it is filled in now, as a share of the whole.</summary>
        public void Fill(double share)
        {
            share = Math.Max(0, Math.Min(1, share));
            if (share == _filled) return;
            _filled = share;
            InvalidateVisual();
        }

        /// <summary>Which piece is being filled at that share of the whole (the first is 1).</summary>
        public int PieceAt(double share)
        {
            for (int i = 0; i < _ends.Length; i++)
                if (share < _ends[i]) return i + 1;
            return _ends.Length;
        }

        /// <summary>A mark where something was found, at a share of the whole.</summary>
        public void Mark(double at)
        {
            if (_marks.Count < 4096) _marks.Add(Math.Max(0, Math.Min(1, at)));
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            Brush track = Theme.Track, fill = TryFindResource("Accent") as Brush ?? Brushes.Teal, gone = TryFindResource("Warning") as Brush ?? Brushes.Orange,
                  mark = TryFindResource("Text") as Brush ?? Brushes.White;
            if (_damage != null)
            {
                dc.DrawRectangle(track, null, new Rect(0, 0, w, h));
                if (_fileBytes <= 0) return;
                // Distinct shapes as well as colors. Coalesce subpixel ranges of the same kind for drawing.
                void DrawRanges(bool unavailable, Brush brush, double y, double height)
                {
                    double start = -1, end = 0;
                    foreach (var r in _damage)
                    {
                        if (r.Unavailable != unavailable) continue;
                        double x = Math.Min(w - Math.Min(1, w), r.Start / (double)_fileBytes * w);
                        double to = Math.Min(w, Math.Max(x + 1, r.End / (double)_fileBytes * w));
                        if (start >= 0 && x > end) { dc.DrawRectangle(brush, null, new Rect(start, y, end - start, height)); start = -1; }
                        if (start < 0) start = x;
                        end = to;
                    }
                    if (start >= 0) dc.DrawRectangle(brush, null, new Rect(start, y, end - start, height));
                }
                DrawRanges(false, fill, h / 2, h / 2);
                DrawRanges(true, gone, 0, h);
                if (_damage.Length > 1 && _selectedRange >= 0)
                {
                    var r = _damage[_selectedRange];
                    double x = Math.Min(w - Math.Min(1, w), r.Start / (double)_fileBytes * w);
                    double right = Math.Min(w, Math.Max(x + 1, r.End / (double)_fileBytes * w));
                    dc.DrawLine(new Pen(mark, 1), new Point(x, 0.5), new Point(right, 0.5));
                }
                return;
            }
            const double Gap = 3;       // between two pieces
            double from = 0;
            for (int i = 0; i < _ends.Length; i++)
            {
                double to = _ends[i];
                double x0 = from * w + (i > 0 ? Gap / 2 : 0), x1 = Math.Max(x0 + 1, to * w - (i < _ends.Length - 1 ? Gap / 2 : 0));
                LayoutMetrics.DrawBox(dc, track, new Rect(x0, 0, x1 - x0, h), 2);
                if (_filled > from && to > from)
                {
                    double part = Math.Min(1, (_filled - from) / (to - from));
                    LayoutMetrics.DrawBox(dc, fill, new Rect(x0, 0, Math.Max(1, part * (x1 - x0)), h), 2);
                }
                from = to;
            }
            // what is gone stays hollow, whatever is filled in around it
            for (int i = 0; i + 1 < _gone.Length; i += 2)
                dc.DrawRectangle(gone, null, new Rect(_gone[i] * w, h * 0.3, Math.Max(2, (_gone[i + 1] - _gone[i]) * w), h * 0.4));
            foreach (double m in _marks) dc.DrawRectangle(mark, null, new Rect(Math.Min(w - 2, m * w), -2, 2, h + 4));
        }
    }
}
