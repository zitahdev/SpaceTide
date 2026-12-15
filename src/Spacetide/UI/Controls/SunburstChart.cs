using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    internal enum SunburstGrouping { Items, Folders, Files }

    /// <summary>
    /// Interactive ring chart: the current folder in the middle, each ring one level deeper, angle proportional to size.
    /// Drawn with two DrawingVisual layers (segments, hover overlay) so hovering never re-tessellates the whole chart.
    /// </summary>
    public sealed class SunburstChart : FrameworkElement, IFolderChart
    {
        const int SmallerItems = -1, SmallerFolders = -4;
        internal const int DirectFiles = -3;
        internal const string DirectFilesLabel = "Files here";

        struct Seg
        {
            public int Node;       // Negative values are groups.
            public int Parent;
            public int Depth;
            public double A0, A1;
            public uint Color;
            public long Bytes;
            public int Count;      // for buckets
        }

        readonly List<Seg> _segs = new List<Seg>(4096);
        readonly List<List<int>> _rings = new List<List<int>>();
        readonly DrawingVisual _base = new DrawingVisual();
        readonly DrawingVisual _overlay = new DrawingVisual();
        readonly VisualCollection _visuals;
        readonly Dictionary<uint, Brush> _brushes = new Dictionary<uint, Brush>();
        FileTree _tree;
        int _root = -1;
        int _hover = -1;           // segment index, -2 = centre
        int _highlightNode = -1;
        double _cx, _cy, _r0;
        // Inner rings are the ones people read, so they are the widest; deeper rings get thinner and are detail.
        static readonly double[] RingWeight = { 1.9, 1.35, 1.0, 0.75, 0.6, 0.5, 0.45, 0.4 };
        internal static int LevelCount => RingWeight.Length;
        readonly double[] _ringIn = new double[RingWeight.Length + 1];   // where each ring starts; one more entry for the outer edge
        int _ringCount;
        bool _dirty = true;     // the segments are not of the folder and size on show
        bool _undrawn = true;   // they are, but have not been drawn yet

        internal uint[] Palette;
        internal double? PieOpening;
        internal bool Raised;
        double _tilt = 1, _depth;
        internal SunburstGrouping? GroupingOverride;
        internal SunburstGrouping Grouping => Mode == ColorMode.Folder
            ? GroupingOverride ?? Settings.Current.SunburstColorGrouping : SunburstGrouping.Items;
        public int MaxDepth { get; set; } = 5;
        public ColorMode Mode { get; set; } = ColorMode.Folder;
        public bool ShowNames { get; set; } = true;
        Color Surface => Theme.SurfaceColor;   // the card the chart sits on, in the current theme

        public event Action<int> NodeClicked;          // folder or file node; -2 = centre (go up)
        public event Action<int, Point> NodeContextMenu;
        public event Action<int> NodeOpened;

        public SunburstChart()
        {
            _visuals = new VisualCollection(this) { _base, _overlay };
            ClipToBounds = false;
            Focusable = false;
        }

#if TESTS
        internal int LabelsForTest => CountLabels(_base.Drawing);
        internal int RingsForTest => _ringCount;
        internal long SliceBytesForTest(int node) => _segs.Find(s => s.Node == node).Bytes;

        static int CountLabels(Drawing drawing)
        {
            if (drawing is GlyphRunDrawing) return 1;
            if (!(drawing is DrawingGroup group)) return 0;
            int count = 0;
            foreach (Drawing child in group.Children) count += CountLabels(child);
            return count;
        }
#endif

        protected override int VisualChildrenCount => _visuals.Count;
        protected override Visual GetVisualChild(int index) => _visuals[index];

        /// <summary>The folder to show, drawn in the next frame as it is: no intro, so a run of clicks or turns of the
        /// wheel shows each folder as soon as it is there.</summary>
        public void SetData(FileTree tree, int root)
        {
            _tree = tree;
            _root = root;
            if (tree == null)
            {
                _segs.Clear();
                _rings.Clear();
                _brushes.Clear();
                _base.RenderOpen().Close();
                _overlay.RenderOpen().Close();
                _highlightNode = -1;
            }
            _hover = -1;
            _dirty = true;
            InvalidateVisual();
        }

        public void Refresh()
        {
            _dirty = true;
            InvalidateVisual();
        }

        public void SetHighlight(int node)
        {
            if (node == _highlightNode) return;
            _highlightNode = node;
            if (!_dirty) DrawOverlay();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            _dirty = true;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Transparent background so the whole area receives mouse input.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (!EnsureLayout() || !_undrawn) return;
            _undrawn = false;
            DrawBase();
            DrawOverlay();
        }

        /// <summary>Lays the shown folder out if that has not been done at this size; false while the chart is not on
        /// screen.  Input calls it too, so a click or a turn of the wheel before the next frame finds the new folder.</summary>
        bool EnsureLayout()
        {
            if (!IsVisible) return false;
            if (!_dirty) return true;
            _dirty = false;
            _undrawn = true;
            _hover = -1;   // a number in the segments as they were: the next move of the mouse finds the one there now
            Layout();
            return true;
        }

        // ------------------------------------------------------------------ layout

        void Layout()
        {
            _segs.Clear();
            foreach (var r in _rings) r.Clear();
            while (_rings.Count < MaxDepth) _rings.Add(new List<int>());
            double w = ActualWidth, h = ActualHeight;
            _cx = w / 2;
            _cy = h / 2;
            _tilt = Raised ? 0.68 : 1;
            _depth = Raised ? Math.Min(32, Math.Min(h * 0.115, w * 0.08)) : 0;
            _cy -= _depth / 2;
            double radius = Math.Max(10, Math.Min(w, (h - _depth) / _tilt) / 2 - 6);
            // In a small comparison pane leave room for a complete size and the way back up.
            _r0 = PieOpening.HasValue ? radius * PieOpening.Value : Math.Max(radius * 0.30, Math.Min(28, radius * 0.46));
            _ringCount = 0;
            if (_tree == null || _root < 0 || _tree.MetricOf(_root) <= 0) return;
            long now = DateTime.UtcNow.ToFileTimeUtc();
            LayoutNode(_root, 0, 0, 360, -1, now, Grouping);
            for (int depth = Math.Min(MaxDepth, RingWeight.Length) - 1; depth >= 0; depth--)
            {
                if (_rings[depth].Count == 0) continue;
                _ringCount = depth + 1;
                break;
            }
            if (_ringCount == 0) return;
            double sum = 0;
            for (int d = 0; d < _ringCount; d++) sum += RingWeight[d];
            double at = _r0;
            for (int d = 0; d < _ringCount; d++)
            {
                _ringIn[d] = at;
                at += (radius - _r0) * RingWeight[d] / sum;
            }
            _ringIn[_ringCount] = at;
        }

        internal static uint NeutralItemColor => Visuals.Shade(Theme.BucketArgb, Theme.IsLight ? -0.22 : 0.47);

        internal uint ItemColor(FileTree tree, int node, int branch, int depth, long now)
            => ItemColor(tree, node, branch, depth, now, Grouping);

        uint ItemColor(FileTree tree, int node, int branch, int depth, long now, SunburstGrouping grouping)
        {
            if (grouping == SunburstGrouping.Files)
            {
                if (tree.IsDir(node)) return NeutralItemColor;
                branch = node;
            }
            return Visuals.NodeColor(tree, node, Mode, branch, depth, now, Palette);
        }

        void LayoutNode(int node, int depth, double a0, double a1, int branch, long now, SunburstGrouping grouping)
        {
            if (depth >= Math.Min(MaxDepth, RingWeight.Length)) return;
            bool foldersOnly = grouping == SunburstGrouping.Folders;
            bool groupFiles = foldersOnly && depth == 0;
            if (foldersOnly && !groupFiles && _tree.Dirs[node] == 0) return;
            long total = _tree.MetricOf(node);
            if (total <= 0) return;
            double span = a1 - a0;
            // Minimum visible sweep grows with depth so outer rings stay readable rather than noisy.
            double minSweep = depth == 0 ? 0.5 : depth == 1 ? 0.9 : depth == 2 ? 1.4 : 2.0;
            double a = a0;
            int s = _tree.ChildStart[node], c = _tree.ChildCount[node];
            long fileBytes = 0;
            int k = 0;
            for (; k < c; k++)
            {
                int ch = _tree.ChildList[s + k];
                long m = _tree.MetricOf(ch);
                if (m <= 0) break;
                double sweep = span * m / total;
                if (sweep < minSweep) break;
                bool isFolder = _tree.IsDir(ch);
                if (foldersOnly && !isFolder)
                {
                    if (groupFiles) fileBytes += m;
                    continue;
                }
                int br = depth == 0 ? k : branch;
                AddSlice(new Seg
                {
                    Node = ch,
                    Parent = node,
                    Depth = depth,
                    A0 = a,
                    A1 = a + sweep,
                    Bytes = m,
                    Color = ItemColor(_tree, ch, br, depth, now, grouping),
                });
                if (isFolder && _tree.ChildCount[ch] > 0 && sweep >= 1.8)
                    LayoutNode(ch, depth + 1, a, a + sweep, br, now, grouping);
                a += sweep;
            }
            if (k < c && a1 - a > 0.05)
            {
                long rest = 0;
                int count = c - k;
                if (foldersOnly)
                {
                    count = 0;
                    for (int j = k; j < c; j++)
                    {
                        int ch = _tree.ChildList[s + j];
                        long bytes = _tree.MetricOf(ch);
                        if (bytes <= 0) break;
                        if (_tree.IsDir(ch)) { rest += bytes; count++; }
                        else if (groupFiles) fileBytes += bytes;
                    }
                }
                else
                    for (int j = k; j < c; j++) rest += _tree.MetricOf(_tree.ChildList[s + j]);
                if (rest > 0)
                {
                    double end = Math.Min(a1, a + span * rest / total);
                    AddSlice(new Seg { Node = foldersOnly ? SmallerFolders : SmallerItems, Parent = node, Depth = depth,
                        A0 = a, A1 = end, Bytes = rest, Count = count, Color = Theme.BucketArgb });
                    a = end;
                }
            }
            // Nested files already contribute to their parent slice. Loose files at the chart root need their own share.
            if (fileBytes > 0)
            {
                double end = Math.Min(a1, a + span * fileBytes / total);
                if (end - a > 0.05)
                    AddSlice(new Seg { Node = DirectFiles, Parent = node, Depth = depth, A0 = a, A1 = end,
                        Bytes = fileBytes, Color = NeutralItemColor });
            }
        }

        void AddSlice(Seg slice)
        {
            _rings[slice.Depth].Add(_segs.Count);
            _segs.Add(slice);
        }

        // ------------------------------------------------------------------ drawing

        Brush BrushFor(uint argb)
        {
            if (!_brushes.TryGetValue(argb, out var b))
            {
                b = new SolidColorBrush(Visuals.FromArgb(argb));
                b.Freeze();
                if (_brushes.Count > 4096) _brushes.Clear();
                _brushes[argb] = b;
            }
            return b;
        }

        static Point Polar(double cx, double cy, double r, double deg)
        {
            double rad = deg * Math.PI / 180.0;
            return new Point(cx + r * Math.Sin(rad), cy - r * Math.Cos(rad));
        }

        Geometry SegmentGeometry(double rIn, double rOut, double a0, double a1)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                if (a1 - a0 >= 359.99)
                {
                    // full ring: two half arcs per circle
                    ctx.BeginFigure(Polar(_cx, _cy, rOut, 0), true, true);
                    ctx.ArcTo(Polar(_cx, _cy, rOut, 180), new Size(rOut, rOut), 0, false, SweepDirection.Clockwise, true, false);
                    ctx.ArcTo(Polar(_cx, _cy, rOut, 359.999), new Size(rOut, rOut), 0, false, SweepDirection.Clockwise, true, false);
                    ctx.BeginFigure(Polar(_cx, _cy, rIn, 0), true, true);
                    ctx.ArcTo(Polar(_cx, _cy, rIn, 180), new Size(rIn, rIn), 0, false, SweepDirection.Clockwise, true, false);
                    ctx.ArcTo(Polar(_cx, _cy, rIn, 359.999), new Size(rIn, rIn), 0, false, SweepDirection.Clockwise, true, false);
                }
                else
                {
                    bool large = a1 - a0 > 180;
                    ctx.BeginFigure(Polar(_cx, _cy, rIn, a0), true, true);
                    ctx.LineTo(Polar(_cx, _cy, rOut, a0), true, false);
                    ctx.ArcTo(Polar(_cx, _cy, rOut, a1), new Size(rOut, rOut), 0, large, SweepDirection.Clockwise, true, false);
                    ctx.LineTo(Polar(_cx, _cy, rIn, a1), true, false);
                    ctx.ArcTo(Polar(_cx, _cy, rIn, a0), new Size(rIn, rIn), 0, large, SweepDirection.Counterclockwise, true, false);
                }
            }
            if (Raised) g.Transform = new ScaleTransform(1, _tilt, _cx, _cy);
            g.FillRule = FillRule.EvenOdd;
            g.Freeze();
            return g;
        }

        void RingRadii(int depth, out double rIn, out double rOut)
        {
            double inset = Math.Min(1.5, (_ringIn[depth + 1] - _ringIn[depth]) * 0.2);
            rIn = _ringIn[depth] + inset;
            rOut = _ringIn[depth + 1] - inset;
        }

        // Orthographic extrusion. The far half of the hole and near half of the rim
        // are visible. Draw each exposed arc once, behind the top faces and labels.
        void DrawRim(DrawingContext dc, Seg slice, double r, double start, double end)
        {
            double a = Math.Max(start, slice.A0), b = Math.Min(end, slice.A1);
            if (a >= b || r <= 0) return;
            Point Face(double angle)
            {
                var p = Polar(_cx, _cy, r, angle);
                return new Point(p.X, _cy + (p.Y - _cy) * _tilt);
            }
            var first = Face(a);
            var last = Face(b);
            var drop = new Vector(0, _depth);
            var ellipse = new Size(r, r * _tilt);
            var side = new StreamGeometry();
            using (var path = side.Open())
            {
                path.BeginFigure(first, true, true);
                path.ArcTo(last, ellipse, 0, false, SweepDirection.Clockwise, true, false);
                path.LineTo(last + drop, true, false);
                path.ArcTo(first + drop, ellipse, 0, false, SweepDirection.Counterclockwise, true, false);
            }
            side.Freeze();
            var wall = new LinearGradientBrush(Visuals.FromArgb(Visuals.Shade(slice.Color, -0.28)),
                Visuals.FromArgb(Visuals.Shade(slice.Color, -0.62)), 90);
            wall.Freeze();
            dc.DrawGeometry(wall, null, side);
        }

        void DrawBase()
        {
            using (var dc = _base.RenderOpen())
            {
                if (_segs.Count == 0)
                {
                    if (_tree != null)
                        DrawCentered(dc, "Empty folder", 14, Visuals.FileBrush, _cy);
                    return;
                }
                var sep = new Pen(new SolidColorBrush(Surface), 1.2);
                sep.Freeze();
                Brush LabelOn(uint argb) => 0.299 * ((argb >> 16) & 0xFF) + 0.587 * ((argb >> 8) & 0xFF) + 0.114 * (argb & 0xFF) > 165 ? Theme.OnLight : Theme.OnDark;
                double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                if (Raised)
                {
                    RingRadii(0, out double inner, out double outer);
                    foreach (var slice in _segs)
                    {
                        DrawRim(dc, slice, outer, 90, 270);
                        if (_r0 == 0) continue;
                        DrawRim(dc, slice, inner, 0, 90);
                        DrawRim(dc, slice, inner, 270, 360);
                    }
                }
                foreach (var s in _segs)
                {
                    RingRadii(s.Depth, out double rIn, out double rOut);
                    dc.DrawGeometry(BrushFor(s.Color), sep, SegmentGeometry(rIn, rOut, s.A0, s.A1));
                }
                if (!ShowNames) return;
                // Reject slices too small for text before measuring file names. Every ring can carry a label.
                var face = new Typeface("Segoe UI Semibold");
                const double innerFont = 12.5, outerFont = 11.5;
                double innerLine = new FormattedText("Ag", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, innerFont, Theme.Text, ppd).Height;
                double outerLine = new FormattedText("Ag", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, outerFont, Theme.Text, ppd).Height;
                foreach (var s in _segs)
                {
                    if (s.Node < 0 && s.Node != DirectFiles) continue;
                    double sweep = (s.A1 - s.A0) * Math.PI / 180;
                    RingRadii(s.Depth, out double rIn, out double rOut);
                    double ring = rOut - rIn, rMid = (rIn + rOut) / 2;
                    double line = s.Depth == 0 ? innerLine : outerLine;
                    if (ring < line + 2 || sweep * rOut < 18) continue;
                    string name = s.Node == DirectFiles ? DirectFilesLabel : _tree.GetName(s.Node);
                    var ft = new FormattedText(name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        face, s.Depth == 0 ? innerFont : outerFont, LabelOn(s.Color), ppd)
                    { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                    if (PieOpening.HasValue)
                    {
                        // A box inside the slice's inscribed circle stays clear of its neighbours even
                        // on the diagonals. Keep labels upright, and leave slivers to the hover readout.
                        double anchor = rIn + ring * 0.61;
                        double safe = Math.Min(rOut - anchor, anchor * Math.Sin(Math.Min(Math.PI, sweep) / 2)) - 3;
                        if (safe * _tilt < 15) continue;
                        var point = Polar(_cx, _cy, anchor, (s.A0 + s.A1) / 2);
                        double lineHeight = ft.Height;
                        point.Y = _cy + (point.Y - _cy) * _tilt;
                        bool twoLines = safe * _tilt >= 28;
                        double h = twoLines ? lineHeight : lineHeight / 2;
                        double max = 2 * Math.Sqrt(Math.Max(0, safe * safe - h * h / (_tilt * _tilt)));
                        if (max < 26) continue;
                        var percent = new FormattedText(Format.Percent(sweep / (2 * Math.PI)), CultureInfo.CurrentUICulture,
                            FlowDirection.LeftToRight, face, 11.5, LabelOn(s.Color), ppd);
                        if (!twoLines && ft.Width > max) ft = percent;
                        if (ft.Width > max && max < 52) continue;
                        ft.MaxTextWidth = max;
                        dc.DrawText(ft, new Point(point.X - ft.Width / 2, point.Y - h));
                        if (twoLines && percent.Width <= max)
                            dc.DrawText(percent, new Point(point.X - percent.Width / 2, point.Y));
                        continue;
                    }
                    double full = ft.Width;
                    line = ft.Height;
                    // Room along the arc: a straight line of text leaves the curved ring at its ends, so its corners
                    // must still be inside the outer edge.
                    double reach = (rOut - 1) * (rOut - 1) - (rMid + line / 2) * (rMid + line / 2);
                    double slope = sweep < Math.PI ? Math.Tan(sweep / 2) : double.PositiveInfinity;
                    double wedgeWidth = 2 * (rMid - line / 2) * slope - 4;
                    double along = ring >= line + 2 && reach > 0 ? Math.Min(wedgeWidth, 2 * Math.Sqrt(reach)) : 0;
                    // Place radial names toward the outer edge, where even a narrow slice can be wide enough.
                    double halfLine = line / 2 + 1;
                    double outer = Math.Sqrt(Math.Max(0, (rOut - 4) * (rOut - 4) - halfLine * halfLine));
                    double across = outer - Math.Max(rIn + 4, halfLine / slope);
                    bool radial = full > along && across > along;
                    double room = Math.Min(radial ? across : along, 170);
                    if (room < (full > room ? 30 : 18)) continue;   // a cut name needs room for a few letters to be worth it
                    ft.MaxTextWidth = room;
                    if (ft.Width < 14) continue;
                    double mid = (s.A0 + s.A1) / 2;
                    var p = Polar(_cx, _cy, radial ? outer - ft.Width / 2 : rMid, mid);
                    // never upside down: flipped on the lower half (along the arc) and on the left half (across the ring)
                    double turn = radial ? (mid < 180 ? mid - 90 : mid + 90) : (mid > 90 && mid < 270 ? mid + 180 : mid);
                    dc.PushTransform(new RotateTransform(turn, p.X, p.Y));
                    dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
                    dc.Pop();
                }
            }
        }

        void DrawOverlay()
        {
            using (var dc = _overlay.RenderOpen())
            {
                if (_tree == null || _root < 0) return;
                double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                // Highlight of the selected node (from the tree list).
                if (_highlightNode >= 0)
                {
                    for (int i = 0; i < _segs.Count; i++)
                    {
                        if (_segs[i].Node != _highlightNode) continue;
                        var s = _segs[i];
                        RingRadii(s.Depth, out double rIn, out double rOut);
                        var pen = new Pen(Theme.Accent, 2.2);
                        pen.Freeze();
                        dc.DrawGeometry(null, pen, SegmentGeometry(rIn, rOut, s.A0, s.A1));
                        break;
                    }
                }
                // Hovered segment + its ancestors' arcs.
                int info = _root;
                long infoBytes = _tree.MetricOf(_root);
                string infoName = _root == _tree.Root ? Spacetide.UI.Views.ExploreView.ShortName(_tree.RootPath) : _tree.GetName(_root);
                string infoExtra = "";
                if (_hover >= 0)
                {
                    var s = _segs[_hover];
                    RingRadii(s.Depth, out double rIn, out double rOut);
                    // brightened, not covered: the name written on the segment stays readable under the mouse
                    var hl = Theme.HoverTint;
                    var pen = new Pen(Theme.HoverPen.Brush, 1.6);
                    pen.Freeze();
                    dc.DrawGeometry(hl, pen, SegmentGeometry(rIn - 1, rOut + 2, s.A0, s.A1));
                    infoBytes = s.Bytes;
                    if (s.Node >= 0)
                    {
                        info = s.Node;
                        infoName = _tree.GetName(s.Node);
                    }
                    else
                    {
                        info = -1;
                        infoName = s.Node switch
                        {
                            DirectFiles => DirectFilesLabel,
                            SmallerFolders => $"{s.Count:N0} smaller folders",
                            _ => $"{s.Count:N0} smaller items",
                        };
                    }
                    long parentBytes = _tree.MetricOf(_root);
                    infoExtra = parentBytes > 0 ? Format.Percent(infoBytes / (double)parentBytes) + " of this folder" : "";
                }
                else
                {
                    infoExtra = $"{_tree.Files[_root]:N0} {Words.Get("files")}";
                }

                if (_r0 * _tilt >= 24) DrawCentre(dc, infoName, infoBytes, infoExtra, ppd);

                // The name of what is under the mouse, right at the mouse: slivers too thin for a name of their own
                // are named this way, and nobody has to look away to the centre to read it.
                if (_hover >= 0)
                {
                    string tip = infoName + "   " + Format.Bytes(infoBytes) + (infoExtra.Length > 0 ? ", " + infoExtra : "");
                    var tf = new FormattedText(tip, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Theme.TipText, ppd)
                    { MaxTextWidth = Math.Max(40, ActualWidth - 28), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                    double bx = Math.Min(Math.Max(10, _mouse.X + 14), Math.Max(10, ActualWidth - tf.Width - 12));
                    double by = Math.Min(Math.Max(8, _mouse.Y + 18), Math.Max(8, ActualHeight - tf.Height - 10));
                    var back = Theme.TipBack;
                    LayoutMetrics.DrawBox(dc, back, new Rect(bx - 8, by - 5, tf.Width + 16, tf.Height + 10), 6);
                    dc.DrawText(tf, new Point(bx, by));
                }
            }
        }

        void DrawCentre(DrawingContext dc, string infoName, long infoBytes, string infoExtra, double ppd)
        {
            // Centre disc with name / size.  Inside a folder it is also the way back up, and says so all the time
            // (an "Up" button, not a hint that only appears when the mouse happens to be there).
            bool canGoUp = AppState.I.CanGoUpFrom(_tree, _root);
            bool overCentre = _hover == -2 && canGoUp;
            var accent = Theme.AccentColor;
            var disc = overCentre ? Theme.Elevated : Theme.Track;
            Pen discPen = null;
            if (overCentre)
            {
                discPen = new Pen(new SolidColorBrush(accent), 2);
                discPen.Freeze();
            }
            dc.DrawEllipse(disc, discPen, new Point(_cx, _cy), _r0 - 3, _r0 * _tilt - 3);
            bool small = _r0 * _tilt < 36;
            double maxW = (_r0 - (small ? 5 : 8)) * 1.8;
            bool tight = _r0 * _tilt < 52;
            var nameFt = new FormattedText(infoName, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12.5, Visuals.FileBrush, ppd)
            { MaxTextWidth = Math.Max(20, maxW), MaxLineCount = canGoUp || tight ? 1 : 2, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
            // the size is shown whole: on a small disc its font shrinks instead of the figure being cut ("446...")
            var bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            string sizeText = Format.Bytes(infoBytes);
            double sizeFont = Math.Max(13, Math.Min(26, _r0 * _tilt * 0.26));
            double sizeWidth = new FormattedText(sizeText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold, sizeFont, Theme.Text, ppd).Width;
            if (sizeWidth > maxW - 2) sizeFont = Math.Max(9, sizeFont * (maxW - 2) / sizeWidth);
            var sizeFt = new FormattedText(sizeText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold, sizeFont, Theme.Text, ppd);
            var extraFt = new FormattedText(infoExtra, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11.5, Visuals.MetaBrush, ppd)
            { TextAlignment = TextAlignment.Center, MaxTextWidth = Math.Max(20, maxW), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            const double PillH = 20;
            // a small disc keeps its room for the button; and a figure is shown whole or not at all (never "3,945 fi...")
            var extraWhole = new FormattedText(infoExtra, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11.5, Visuals.MetaBrush, ppd);
            bool showExtra = !small && !(canGoUp && tight) && extraWhole.Width <= maxW;
            bool showName = !small && !(canGoUp && _r0 * _tilt < 44);
            bool showSize = sizeFt.Width <= maxW;
            double total = (showName ? nameFt.Height + 1 : 0) + (showSize ? sizeFt.Height : 0) +
                (showExtra ? 3 + extraFt.Height : 0) + (canGoUp ? small ? 14 : 6 + PillH : 0);
            double y = _cy - total / 2;
            double x = _cx - Math.Max(20, maxW) / 2;
            if (showName)
            {
                dc.DrawText(nameFt, new Point(x, y));
                y += nameFt.Height + 1;
            }
            if (showSize)
            {
                dc.DrawText(sizeFt, new Point(_cx - sizeFt.Width / 2, y));
                y += sizeFt.Height;
            }
            if (showExtra)
            {
                y += 3;
                dc.DrawText(extraFt, new Point(x, y));
                y += extraFt.Height;
            }
            if (canGoUp && small)
            {
                dc.PushTransform(new MatrixTransform(0.5, 0, 0, 0.5, _cx - 6, y + 1));
                dc.DrawGeometry(Theme.Accent, null, Visuals.Icon("IcArrowUp"));
                dc.Pop();
            }
            else if (canGoUp)
            {
                y += 6;
                var ink = overCentre ? (Brush)Application.Current.FindResource("PrimaryInk") : Theme.Accent;
                var upFt = new FormattedText("Up", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 11.5, ink, ppd);
                double w = 9 + 11 + 5 + upFt.Width + 11;
                var pill = new Rect(_cx - w / 2, y, w, PillH);
                var fill = new SolidColorBrush(overCentre ? accent : Color.FromArgb(0x30, accent.R, accent.G, accent.B));
                fill.Freeze();
                LayoutMetrics.DrawBox(dc, fill, pill, PillH / 2);
                dc.PushTransform(new MatrixTransform(11.0 / 24, 0, 0, 11.0 / 24, pill.X + 9, y + (PillH - 11) / 2));
                dc.DrawGeometry(ink, null, Visuals.Icon("IcArrowUp"));
                dc.Pop();
                dc.DrawText(upFt, new Point(pill.X + 9 + 11 + 5, y + (PillH - upFt.Height) / 2));
            }
        }

        Point _mouse;

        /// <summary>Shows the chart as if the mouse were over a node, or over the centre for -2 (screenshots and tests).</summary>
        public bool ShowHover(int node)
        {
            if (node == -2)
            {
                _hover = -2;
                DrawOverlay();
                return true;
            }
            for (int i = 0; i < _segs.Count; i++)
            {
                if (_segs[i].Node != node) continue;
                var s = _segs[i];
                RingRadii(s.Depth, out double rIn, out double rOut);
                _mouse = Polar(_cx, _cy, (rIn + rOut) / 2, (s.A0 + s.A1) / 2);
                _mouse.Y = _cy + (_mouse.Y - _cy) * _tilt;
                _hover = i;
                DrawOverlay();
                return true;
            }
            return false;
        }

        void DrawCentered(DrawingContext dc, string text, double size, Brush brush, double y)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(_cx - ft.Width / 2, y - ft.Height / 2));
        }

        // ------------------------------------------------------------------ input

        int HitTest(Point p)
        {
            double dx = p.X - _cx, dy = (p.Y - _cy) / _tilt;
            if (Raised && _ringCount > 0 && dy > 0)
            {
                double outer = _ringIn[_ringCount];
                if (Math.Abs(dx) < outer)
                {
                    double edge = Math.Sqrt(outer * outer - dx * dx);
                    if (dy > edge && dy <= edge + _depth / _tilt) dy = edge * 0.999999;
                }
            }
            double r = Math.Sqrt(dx * dx + dy * dy);
            if (r < _r0 - 2) return -2;
            int ring = -1;
            for (int d = 0; d < _ringCount; d++)
                if (r < _ringIn[d + 1]) { ring = d; break; }
            if (ring < 0 || ring >= _rings.Count) return -1;
            double ang = Math.Atan2(dx, -dy) * 180 / Math.PI;
            if (ang < 0) ang += 360;
            var list = _rings[ring];
            int lo = 0, hi = list.Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (_segs[list[mid]].A0 <= ang) { found = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (found < 0) return -1;
            int idx = list[found];
            return ang < _segs[idx].A1 ? idx : -1;
        }

        public int NodeAt(Point p)
        {
            int h = EnsureLayout() ? HitTest(p) : -1;
            return h >= 0 ? _segs[h].Node : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!EnsureLayout()) return;
            _mouse = e.GetPosition(this);
            int h = HitTest(_mouse);
            if (h == _hover && h < 0) return;      // over a segment the label follows the mouse; elsewhere nothing moves
            _hover = h;
            Cursor = h >= 0 || (h == -2 && _tree != null && AppState.I.CanGoUpFrom(_tree, _root)) ? Cursors.Hand : null;
            DrawOverlay();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover == -1) return;
            _hover = -1;
            DrawOverlay();
        }

        // As in the other charts (CellChart): a click acts when the button is let go over the chart it was pressed on, and
        // the second click of a double click opens a file clicked twice, goes up again from the centre, and otherwise
        // leaves the folder the first click opened as it is.
        int _presses;
        int _clicked = NoTarget;
        const int NoTarget = int.MinValue;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            _presses = e.ClickCount;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            int presses = _presses;
            _presses = 0;
            if (presses == 1) ClickAt(e.GetPosition(this));
            else if (presses > 1) SecondClickAt(e.GetPosition(this));
        }

        /// <summary>What a click here leads to: a file or folder, the folder of a block of smaller items, or -2 (up).</summary>
        int TargetAt(Point p)
        {
            if (!EnsureLayout()) return NoTarget;
            int h = HitTest(p);
            if (h == -2) return -2;
            if (h < 0) return NoTarget;
            var s = _segs[h];
            return s.Node >= 0 ? s.Node : s.Parent;
        }

        public void ClickAt(Point p)
        {
            _clicked = TargetAt(p);
            if (_clicked != NoTarget) NodeClicked?.Invoke(_clicked);
        }

        void SecondClickAt(Point p)
        {
            int target = TargetAt(p);
            if (target == -2 && _clicked == -2) NodeClicked?.Invoke(-2);
            else if (target >= 0 && target == _clicked && _tree != null && !_tree.IsDir(target)) NodeOpened?.Invoke(target);
        }

        public void DoubleClickAt(Point p)
        {
            ClickAt(p);
            SecondClickAt(p);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            int h = EnsureLayout() ? HitTest(e.GetPosition(this)) : -1;
            int node = h >= 0 ? _segs[h].Node : h == -2 ? _root : -1;
            if (node >= 0) NodeContextMenu?.Invoke(node, e.GetPosition(this));
            e.Handled = true;
        }
    }
}
