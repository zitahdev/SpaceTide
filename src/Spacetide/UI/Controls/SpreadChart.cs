using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>What the columns of a <see cref="SpreadChart"/> stand for.</summary>
    public enum Spread { When, Size, Kind }

    /// <summary>
    /// Columns that spread the shown folder's space out along one question - when were its files last changed, how
    /// large are they, what kind are they - with every column split into the folders the space is in.  The Timeline
    /// shows whether a drive is filling up now or was filled years ago; File sizes whether it is a few huge files or
    /// a million small ones; Kinds what the space is.  A click on a part of a column opens that folder, and the same
    /// question is asked of it.
    /// </summary>
    public sealed class SpreadChart : CellChart
    {
        public Spread By { get; set; }

        struct Column
        {
            public int From, To;          // the buckets it adds up, first and last
            public string Label, Short, Sub, Long;   // (Short: the label where the column is narrow)
        }

        const int MaxStacks = 11, FirstYear = 1990;

        // What was counted, and of what: counting visits every file below the folder, so it is done once for a
        // folder and kept while the window is only resized or recoloured - and for the last few folders shown, so
        // going back up (the wheel turned back, the way up clicked) shows a folder counted before at once.  (The
        // scan is only pointed at, not held: a chart that is not on show does not lay itself out, and would keep a
        // scan long replaced in memory.)
        WeakReference _forTree;
        int _forVersion, _forBuckets;
        bool _forDecimal;
        SizeMetric _forMetric;
        const int Remembered = 8;
        readonly List<Counted> _counted = new List<Counted>(Remembered + 1);   // the latest first

        sealed class Counted
        {
            public int Root, Stacks, RestCount;
            public long[] Sum;
            public int[] Files, StackNode;
        }
        long[] _sum = new long[0];        // bytes: [bucket * _stacks + stack]
        int[] _files = new int[0];        // files per bucket
        int[] _stackNode = new int[0];    // the folder's largest children; the stack after them is everything else
        int _stacks, _restCount, _buckets;
        long[] _edges = new long[0];
        readonly List<Column> _columns = new List<Column>();
        readonly List<(double X, double W, long Bytes, int Column)> _drawn = new List<(double, double, long, int)>();
        double _plotTop, _plotBottom;

        static long[] _months = new long[0];   // when each month began, from January of FirstYear to this month
        static readonly int[] KindIndex = MakeKindIndex();

        static int[] MakeKindIndex()
        {
            var map = new int[32];
            int other = Array.IndexOf(FileTypes.All, FileCategory.Other);
            for (int i = 0; i < map.Length; i++) map[i] = other;
            for (int i = 0; i < FileTypes.All.Length; i++) map[(int)FileTypes.All[i]] = i;
            return map;
        }

        /// <summary>The month a time falls in, counted from January of <see cref="FirstYear"/>: earlier is the first,
        /// later than now the last.</summary>
        internal static int MonthOf(long fileTime, long[] months)
        {
            int lo = 0, hi = months.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (months[mid] <= fileTime) lo = mid;
                else hi = mid - 1;
            }
            return lo;
        }

        internal static long[] MonthStarts(DateTime today)
        {
            var starts = new long[(today.Year - FirstYear) * 12 + today.Month];
            for (int i = 0; i < starts.Length; i++) starts[i] = new DateTime(FirstYear + i / 12, i % 12 + 1, 1).ToFileTime();
            return starts;
        }

        // ------------------------------------------------------------------ counting

        void Count()
        {
            var t = Tree;
            if (By == Spread.When)
            {
                var today = DateTime.Now;
                if (_months.Length != (today.Year - FirstYear) * 12 + today.Month) _months = MonthStarts(today);
                _buckets = _months.Length;
            }
            else if (By == Spread.Size)
            {
                long u = Format.DecimalUnits ? 1000 : 1024;
                _edges = new[] { 10 * u, 100 * u, u * u, 10 * u * u, 100 * u * u, u * u * u, 10 * u * u * u };
                _buckets = _edges.Length + 1;
            }
            else _buckets = FileTypes.All.Length;
            if (!(ReferenceEquals(t, _forTree?.Target) && t.Version == _forVersion && t.Metric == _forMetric && _buckets == _forBuckets && Format.DecimalUnits == _forDecimal))
            {
                _counted.Clear();
                _forTree = new WeakReference(t);
                _forVersion = t.Version;
                _forMetric = t.Metric;
                _forBuckets = _buckets;
                _forDecimal = Format.DecimalUnits;
            }
            for (int i = 0; i < _counted.Count; i++)
            {
                var known = _counted[i];
                if (known.Root != Root) continue;
                _counted.RemoveAt(i);
                _counted.Insert(0, known);
                _sum = known.Sum;
                _files = known.Files;
                _stackNode = known.StackNode;
                _stacks = known.Stacks;
                _restCount = known.RestCount;
                return;
            }

            long total = t.MetricOf(Root);
            int s = t.ChildStart[Root], c = t.ChildCount[Root], k = 0;
            var kids = new List<int>();
            for (; k < c && kids.Count < MaxStacks; k++)
            {
                int ch = t.ChildList[s + k];
                long m = t.MetricOf(ch);
                if (m <= 0 || (k > 0 && m < total / 250)) break;
                kids.Add(ch);
            }
            _stackNode = kids.ToArray();
            _restCount = c - k;
            _stacks = kids.Count + 1;
            _sum = new long[_buckets * _stacks];
            _files = new int[_buckets];
            // Every file below the folder goes into its bucket - which month, kind or size it is - in the stack of the
            // child it is under.  The folder is cut into pieces, a child each, and a child too large for one thread into
            // its own children; the pieces are walked side by side, each thread adding up its own, and those are added
            // together: the same sums.  (One walk on one thread took 60-90 ms for a scan of millions the first time the
            // chart was drawn; with the files gathered by one thread and placed by all, that one walk was still 20 ms.)
            var pieces = new List<KeyValuePair<int, int>>(c);   // an entry, and the stack it is counted in
            for (int j = 0; j < c; j++) pieces.Add(new KeyValuePair<int, int>(t.ChildList[s + j], j < k ? j : kids.Count));
            int below = t.IsDir(Root) ? t.Files[Root] : 1;
            int most = Math.Max(2048, below / 64);
            for (int i = 0; i < pieces.Count; i++)
            {
                int node = pieces[i].Key, stack = pieces[i].Value;
                if (!t.IsDir(node) || t.Files[node] <= most) continue;
                int cs = t.ChildStart[node], cc = t.ChildCount[node];
                if (cc == 0 || pieces.Count + cc > 8192) continue;   // (a folder of very many items stays one piece)
                pieces[i] = new KeyValuePair<int, int>(t.ChildList[cs], stack);
                for (int x = 1; x < cc; x++) pieces.Add(new KeyValuePair<int, int>(t.ChildList[cs + x], stack));
                i--;   // its first child stands in its place, and is looked at next
            }
            var metric = t.MetricArray;
            var size = t.Size;
            var modified = t.Modified;
            var by = By;
            var months = _months;
            var edges = _edges;
            int stacks = _stacks, buckets = _buckets;
            // every file at or below an entry, added to its bucket in one stack
            void Walk(int top, int stack, long[] sum, int[] filesIn, ref int[] todo)
            {
                int depth = 0;
                todo[depth++] = top;
                while (depth > 0)
                {
                    int n = todo[--depth];
                    if (t.IsDir(n))
                    {
                        int cs = t.ChildStart[n], cc = t.ChildCount[n];
                        if (depth + cc > todo.Length) Array.Resize(ref todo, Math.Max(todo.Length * 2, depth + cc));
                        for (int i = 0; i < cc; i++) todo[depth++] = t.ChildList[cs + i];
                        continue;
                    }
                    long m = metric[n];
                    if (m <= 0) continue;   // takes no space (a cloud-only file, on disk)
                    int b;
                    if (by == Spread.When) b = MonthOf(modified[n], months);
                    else if (by == Spread.Kind) b = KindIndex[(int)FileTypes.Of(t, n)];
                    else
                    {
                        b = 0;
                        while (b < edges.Length && size[n] >= edges[b]) b++;
                    }
                    sum[b * stacks + stack] += m;
                    filesIn[b]++;
                }
            }
            var all = _sum;
            var allFiles = _files;
            if (below < 50000 || pieces.Count < 2)
            {
                // a small folder: threads would cost more than they save
                var todo = new int[1024];
                foreach (var p in pieces) Walk(p.Key, p.Value, all, allFiles, ref todo);
            }
            else
            {
                // (a piece at a time to each thread: they are far from the same size)
                System.Threading.Tasks.Parallel.ForEach(
                    System.Collections.Concurrent.Partitioner.Create(pieces, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering),
                    () => new Tally { Sum = new long[all.Length], Files = new int[buckets] },
                    (p, state, mine) =>
                    {
                        Walk(p.Key, p.Value, mine.Sum, mine.Files, ref mine.Todo);
                        return mine;
                    },
                    mine =>
                    {
                        lock (all)
                        {
                            for (int i = 0; i < all.Length; i++) all[i] += mine.Sum[i];
                            for (int i = 0; i < buckets; i++) allFiles[i] += mine.Files[i];
                        }
                    });
            }
            _counted.Insert(0, new Counted { Root = Root, Sum = all, Files = allFiles, StackNode = _stackNode, Stacks = _stacks, RestCount = _restCount });
            if (_counted.Count > Remembered) _counted.RemoveAt(Remembered);
        }

        /// <summary>What one thread has counted, and the entries it has still to look at.</summary>
        sealed class Tally
        {
            public long[] Sum;
            public int[] Files;
            public int[] Todo = new int[1024];
        }

#if TESTS   // the developer copy only
        /// <summary>Test aid: the bytes in all the columns together, and the files they were counted from.</summary>
        internal (long Bytes, long Files) CountedForTest()
        {
            long bytes = 0, files = 0;
            foreach (long v in _sum) bytes += v;
            foreach (int n in _files) files += n;
            return (bytes, files);
        }
#endif

        long BucketBytes(int bucket)
        {
            long v = 0;
            for (int i = 0; i < _stacks; i++) v += _sum[bucket * _stacks + i];
            return v;
        }

        // ------------------------------------------------------------------ the columns

        void MakeColumns(double width)
        {
            _columns.Clear();
            if (By == Spread.Size)
            {
                string[] label = { "< 10 KB", "10 - 100 KB", "100 KB - 1 MB", "1 - 10 MB", "10 - 100 MB", "100 MB - 1 GB", "1 - 10 GB", "> 10 GB" };
                string[] say = { "under 10 KB", "of 10 to 100 KB", "of 100 KB to 1 MB", "of 1 to 10 MB", "of 10 to 100 MB", "of 100 MB to 1 GB", "of 1 to 10 GB", "over 10 GB" };
                string[] brief = { "< 10K", "10-100K", "0.1-1M", "1-10M", "10-100M", "0.1-1G", "1-10G", "> 10G" };
                for (int i = 0; i < _buckets; i++) _columns.Add(new Column { From = i, To = i, Label = label[i], Short = brief[i], Long = "in files " + say[i] });
                return;
            }
            if (By == Spread.Kind)
            {
                for (int i = 0; i < _buckets; i++)
                    if (BucketBytes(i) > 0) _columns.Add(new Column { From = i, To = i, Label = FileTypes.ShortName(FileTypes.All[i]), Long = FileTypes.Name(FileTypes.All[i]) });
                return;
            }
            int first = 0, last = _buckets - 1;
            while (first <= last && BucketBytes(first) == 0) first++;
            if (first > last) return;
            // Months while they fit, then quarters, then years; years that still do not fit give way from the old
            // end, where they are added up as "earlier".
            int room = Math.Max(3, (int)(width / 34)), span = last - first + 1;
            var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedMonthNames;
            if (span <= room && span <= 30)
            {
                for (int m = first; m <= last; m++)
                    _columns.Add(new Column { From = m, To = m, Label = names[m % 12], Sub = m == first || m % 12 == 0 ? (FirstYear + m / 12).ToString() : null, Long = $"last changed in {names[m % 12]} {FirstYear + m / 12}" });
            }
            else if (last / 3 - first / 3 + 1 <= room && span <= 60)
            {
                for (int q = first / 3; q <= last / 3; q++)
                    _columns.Add(new Column
                    {
                        From = Math.Max(first, q * 3), To = Math.Min(last, q * 3 + 2), Label = "Q" + (q % 4 + 1),
                        Sub = q == first / 3 || q % 4 == 0 ? (FirstYear + q / 4).ToString() : null,
                        Long = $"last changed {names[q * 3 % 12]} to {names[(q * 3 + 2) % 12]} {FirstYear + q / 4}",
                    });
            }
            else
            {
                int firstYear = first / 12, lastYear = last / 12;
                int from = lastYear - firstYear + 1 > room ? lastYear - (room - 2) : firstYear;
                if (from > firstYear)
                    _columns.Add(new Column { From = first, To = from * 12 - 1, Label = "earlier", Long = $"last changed before {FirstYear + from}" });
                for (int y = from; y <= lastYear; y++)
                    _columns.Add(new Column { From = Math.Max(first, y * 12), To = Math.Min(last, y * 12 + 11), Label = (FirstYear + y).ToString(), Short = "'" + ((FirstYear + y) % 100).ToString("00"), Long = $"last changed in {FirstYear + y}" });
            }
        }

        protected override void Layout(Size size, long now)
        {
            _drawn.Clear();
            double w = size.Width, h = size.Height;
            long total = Tree.MetricOf(Root);
            AddHead(w, total);
            _columns.Clear();
            if (total <= 0) return;
            Count();
            MakeColumns(w);
            if (_columns.Count == 0) return;
            _plotTop = HeadH + 20;
            _plotBottom = Snap(h - 38);
            double plotH = _plotBottom - _plotTop;
            if (plotH < 20) return;

            int n = _columns.Count;
            var totals = new long[n];
            long tallest = 0;
            for (int j = 0; j < n; j++)
            {
                for (int b = _columns[j].From; b <= _columns[j].To; b++) totals[j] += BucketBytes(b);
                tallest = Math.Max(tallest, totals[j]);
            }
            if (tallest <= 0) return;
            double slot = w / n, bar = Math.Min(86, Math.Max(4, slot * (Detail == 0 ? 0.48 : Detail == 2 ? 0.92 : 0.72)));
            for (int j = 0; j < n; j++)
            {
                var col = _columns[j];
                double x = Snap(j * slot + (slot - bar) / 2), y = _plotBottom;
                _drawn.Add((j * slot, slot, totals[j], j));
                for (int i = 0; i < _stacks; i++)
                {
                    long v = 0;
                    for (int b = col.From; b <= col.To; b++) v += _sum[b * _stacks + i];
                    if (v <= 0) continue;
                    double hgt = plotH * v / tallest;
                    double top = Snap(y - hgt), bottom = Snap(y);
                    y -= hgt;
                    if (bottom - top < Px) continue;   // too little to see; the label at the mouse has the others
                    bool rest = i >= _stackNode.Length;
                    Cells.Add(new Cell
                    {
                        Node = rest ? -1 : _stackNode[i], Parent = Root, Count = rest ? _restCount : 0, Bytes = v, Note = col.Long,
                        Box = new Rect(x, top, Snap(bar), Math.Max(Px, bottom - top - (bottom - top >= 4 * Px ? Px : 0))),
                        Color = ColorOf(rest ? -1 : i, col, now),
                    });
                }
            }
        }

        /// <summary>A part of a column takes its folder's colour, as in every chart - but where the columns are what
        /// the colouring is about (kinds coloured by kind, the timeline by activity) the column's own, a shade lighter
        /// for each folder.</summary>
        uint ColorOf(int stack, Column col, long now)
        {
            uint own = 0;
            if (By == Spread.Kind && Mode == ColorMode.Type) own = ChartAppearance.CategoryColour(Palette, FileTypes.All[col.From]);
            else if (By == Spread.When && Mode == ColorMode.Age)
            {
                long from = _months[col.From], to = col.To + 1 < _months.Length ? _months[col.To + 1] : now;
                int age = FileTypes.AgeBucket(from + (to - from) / 2, now);
                own = Palette == null ? FileTypes.AgeColor(age) : Palette[age];
            }
            // (stack -1: everything too small for a part of its own - muted, in the column's colour where it has one)
            if (own != 0) return stack < 0 ? Visuals.Shade(Visuals.Desaturate(own, 0.4), -0.25) : Visuals.Shade(own, Math.Min(0.42, stack * 0.07));
            return stack < 0 ? Theme.BucketArgb : Visuals.NodeColor(Tree, _stackNode[stack], Mode, stack, 0, now, Palette);
        }

        protected override void DrawUnder(DrawingContext dc)
        {
            if (_drawn.Count == 0) return;
            double plotH = _plotBottom - _plotTop;
            for (int i = 1; i <= 3; i++) dc.DrawRectangle(LineBrush, null, new Rect(0, Snap(_plotBottom - plotH * i / 3), ActualWidth, Px));
            dc.DrawRectangle(TrackBrush, null, new Rect(0, _plotBottom, ActualWidth, Px));
        }

        protected override void DrawOver(DrawingContext dc)
        {
            DrawHead(dc, ActualWidth, By == Spread.When ? Words.Get("Space by when its files were last changed")
                : By == Spread.Size ? Words.Get("Space by the size of the files it is in") : Words.Get("Space by kind of file"));
            if (!ShowNames || _drawn.Count == 0) return;
            double plotH = _plotBottom - _plotTop;
            long tallest = 0;
            foreach (var d in _drawn) tallest = Math.Max(tallest, d.Bytes);
            // One way of writing for all the columns: the full labels if every one fits, else the short ones; and
            // the file counts whole ("1,234 files"), as bare figures, or - where even those do not fit - not at all.
            bool brief = false;
            int counts = By == Spread.When ? 0 : 2;
            var files = new int[_columns.Count];
            foreach (var d in _drawn)
            {
                var col = _columns[d.Column];
                if (col.Short != null && Text(col.Label, 11, Ink).Width > d.W - 4) brief = true;
                for (int b = col.From; b <= col.To; b++) files[d.Column] += _files[b];
                if (counts == 2 && Text(files[d.Column].ToString("N0") + " files", 10.5, Ink).Width > d.W - 4) counts = 1;
                if (counts == 1 && Text(files[d.Column].ToString("N0"), 10.5, Ink).Width > d.W - 4) counts = 0;
            }
            foreach (var d in _drawn)
            {
                var col = _columns[d.Column];
                double mid = d.X + d.W / 2;
                // the amount above the column, where it is told in full; the name under it, cut if it must be
                if (d.Bytes > 0)
                {
                    var amount = Text(Format.Bytes(d.Bytes), 10.5, InkSoft);
                    if (amount.Width <= d.W - 2) dc.DrawText(amount, new Point(mid - amount.Width / 2, _plotBottom - plotH * d.Bytes / tallest - amount.Height - 2));
                }
                var ft = Line(brief && col.Short != null ? col.Short : col.Label, 11, d.Bytes > 0 ? Ink : Theme.Muted, d.W - 2);
                dc.DrawText(ft, new Point(mid - ft.Width / 2, _plotBottom + 5));
                string sub = col.Sub;
                if (counts > 0 && d.Bytes > 0) sub = files[d.Column].ToString("N0") + (counts == 1 ? "" : files[d.Column] == 1 ? " file" : " files");
                if (string.IsNullOrEmpty(sub)) continue;
                var st = Text(sub, 10.5, Theme.Muted);
                dc.DrawText(st, new Point(Math.Max(0, Math.Min(ActualWidth - st.Width, mid - st.Width / 2)), _plotBottom + 19));
            }
        }
    }
}
