using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// Squarified, nested cushion treemap.  Layout is recursive but pruned by pixel area, and every leaf is shaded
    /// straight into a WriteableBitmap, with lighting inherited through the folder hierarchy or solid fills.
    /// Folder names, hover and selection are drawn over the map without moving the files.
    /// </summary>
    public sealed partial class TreemapChart : FrameworkElement, IFolderChart
    {
        struct Rc
        {
            public int Node;      // -1 = bucket of small items
            public int Parent;    // parent node id
            public double X, Y, W, H;
            public bool Leaf, Unshaded;
            public double TitleWidth;   // width of the folder label drawn over the chart, also its click target
            public int ChainEnd;  // last in a chain of folders sharing one label
            public int After;     // first rectangle past this folder's descendants, for pointer hit testing
            public int Count;     // items in a bucket of small items
            public long Bytes;    // their size
            public uint Color;
            public uint LabelBackground;
            public double S1x, S2x, S1y, S2y;
        }

        struct SmallItems
        {
            public long Bytes;
            public int Count;
        }

        // Only the current path is being laid out. Sibling folders can reuse the same work arrays.
        sealed class LayoutLevel
        {
            public readonly List<int> Nodes = new List<int>();
            public readonly List<double> Areas = new List<double>();
            public Rect[] Placed = Array.Empty<Rect>();
        }

        const double TitleHeight = 19;
        // Grow in place for small maps, then use the same disposable backing as the scan.
        // No managed array doubling and no stale rectangles to clear on every resize.
        sealed class Tiles
        {
            NativeGrowBuffer<Rc> _items = new NativeGrowBuffer<Rc>(0, 2L << 20, preferFileBacked: true);
            public int Count { get; private set; }
            public Rc this[int i]
            {
                get => (uint)i < (uint)Count ? _items[i] : throw new ArgumentOutOfRangeException(nameof(i));
                set
                {
                    if ((uint)i >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(i));
                    _items[i] = value;
                }
            }
            public void Add(Rc item)
            {
                if (Count == _items.Capacity) _items.EnsureCapacity(Math.Max(600, checked(Count * 2)));
                _items[Count++] = item;
            }
            public void Clear() => Count = 0;
            public void TrimExcess()
            {
                _items.Dispose();
                _items = new NativeGrowBuffer<Rc>(0, 2L << 20, preferFileBacked: true);
                Count = 0;
            }
        }
        readonly Tiles _rects = new Tiles();
        readonly List<LayoutLevel> _levels = new List<LayoutLevel>();
        readonly DrawingVisual _picture = new DrawingVisual();
        readonly DrawingVisual _labels = new DrawingVisual();
        readonly DrawingVisual _overlay = new DrawingVisual();
        readonly VisualCollection _visuals;
        WriteableBitmap _bmp, _spare;   // the picture on show, and the one painted before it (TreemapChart.Paint.cs)
        FileTree _tree;
        internal bool HasData => _tree != null;
        int _root = -1;
        int _hover = -1;
        int _highlightNode = -1;
        bool _dirty = true;
        Size _paintSize = Size.Empty;
        long _now;
        const int FreeSpace = -2, OtherUsed = -3;
        internal const int DefaultDepth = 24;
        internal bool? FreeSpaceOverride, OtherSpaceOverride;
        bool _showFreeSpace, _showOtherSpace;
        internal bool Scanning { get; set; }
        internal bool ExploreMode { get; set; }
        internal bool Zoomed { get; set; }

        public ColorMode Mode { get; set; } = ColorMode.Folder;
        bool _showNames = true;
        public bool ShowNames
        {
            get => _showNames;
            set { if (value != _showNames) { _showNames = value; Refresh(); } }
        }
        uint Background => Theme.SurfaceArgb;   // the card the chart sits on, in the current theme
        public int MaxDepth { get; set; } = DefaultDepth;

        public event Action<int> NodeClicked;
        public event Action<int, Point> NodeContextMenu;
        internal event Action<int> DrillDown;
        internal event Action ResetZoom;
        // A double click in the treemap zooms (DrillDown), as in other disk treemaps; it opens no file.
        event Action<int> IFolderChart.NodeOpened { add { } remove { } }

        public TreemapChart()
        {
            _visuals = new VisualCollection(this) { _picture, _labels, _overlay };
            ClipToBounds = true;
        }

        protected override int VisualChildrenCount => _visuals.Count;
        protected override Visual GetVisualChild(int index) => _visuals[index];

        public void SetData(FileTree tree, int root)
        {
            if (_tree != tree)
            {
                _rects.Clear();
                if (tree == null)
                {
                    _rects.TrimExcess();
                    _levels.Clear();
                    _bmp = _spare = null;
                    _paintSize = Size.Empty;
                    // A collapsed element keeps its last drawing, including any full-resolution bitmap.
                    _picture.RenderOpen().Close();
                    _labels.RenderOpen().Close();
                    _overlay.RenderOpen().Close();
                }
                _highlightNode = -1;
                _paletteTree = null;
            }
            _tree = tree;
            _root = root;
            _pathNode = -1;
            _hover = -1;
            Refresh();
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
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if ((_dirty || _paintSize != RenderSize) && IsVisible)
            {
                _dirty = false;
                _paintSize = RenderSize;
                Layout();
                Rasterize();
                using (var picture = _picture.RenderOpen())
                    if (_bmp != null) picture.DrawImage(_bmp, new Rect(0, 0, ActualWidth, ActualHeight));
                DrawLabels();
                DrawOverlay();
            }
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == VisibilityProperty)
            {
                if (IsVisible && _dirty) InvalidateVisual();
                else if (!IsVisible) _spare = null;   // keep _bmp for fast revisits, release the offscreen swap buffer while hidden
            }
        }

        // ------------------------------------------------------------------ layout

        void Layout()
        {
            _rects.Clear();
            _now = DateTime.UtcNow.ToFileTimeUtc();
            if (_tree == null || _root < 0 || ActualWidth < 10 || ActualHeight < 10) return;
            _palette = Settings.Current.Treemap.Colours;
            _extensionLayout = ByExtension;
            _showFreeSpace = FreeSpaceOverride ?? Settings.Current.TreemapFreeSpace;
            _showOtherSpace = OtherSpaceOverride ?? Settings.Current.TreemapOtherSpace;
            if (_extensionLayout) ExtensionLegend(_tree, _root);
            var r = new Rect(RenderSize);
            double s1x = 0, s2x = 0, s1y = 0, s2y = 0;
            LayoutChildren(_root, r, 0, -1, s1x, s2x, s1y, s2y);
        }

        static void AddRidge(double x1, double x2, double h, ref double s1, ref double s2)
        {
            double w = x2 - x1;
            if (w <= 0) return;
            s1 += 4 * h * (x2 + x1) / w;
            s2 -= 4 * h / w;
        }

        unsafe void LayoutChildren(int dir, Rect area, int depth, int branch, double s1x, double s2x, double s1y, double s2y)
        {
            long total = _tree.MetricOf(dir);
            int s = _tree.ChildStart[dir], c = _tree.ChildCount[dir];
            bool capacity = _tree.Metric == SizeMetric.OnDisk && (_showFreeSpace || _showOtherSpace);
            bool drives = capacity && _tree.IsSet && dir == _tree.Root && _tree.DriveSpace != null;
            if (drives)
            {
                total = 0;
                for (int k = 0; k < c; k++) total += DriveWeight(_tree.ChildList[s + k]);
            }
            else if (capacity && (dir == _root || (_tree.IsSet && depth == 1)))
            {
                var space = _tree.Capacity(dir);
                if (space.Total > 0)
                {
                    var (free, other) = SpaceTiles(total, space.Total, space.Free);
                    CutSpace(ref area, FreeSpace, dir, free, total + other + free);
                    CutSpace(ref area, OtherUsed, dir, other, total + other);
                    if (c == 0 && total > 0 && area.Width > 0 && area.Height > 0)
                        _rects.Add(new Rc { Node = dir, Parent = dir, X = area.X, Y = area.Y, W = area.Width, H = area.Height,
                            Leaf = true, Color = BranchColour(Math.Max(0, branch)) });
                }
            }
            if (total <= 0 || area.Width < 1 || area.Height < 1) return;
            double scale = area.Width * area.Height / total;
            // A few screen pixels are enough to show the texture of a folder of small files.
            const double minTileArea = 3;
            if (_levels.Count == depth) _levels.Add(new LayoutLevel());
            var level = _levels[depth];
            var nodes = level.Nodes;
            var areas = level.Areas;
            nodes.Clear();
            areas.Clear();
            int groups = _extensionLayout ? _palette.Length + 1 :
                Mode == ColorMode.Type ? (int)FileCategory.Folder + 1 : Mode == ColorMode.Age ? FileTypes.AgeBucketNames.Length : 1;
            SmallItems* small = stackalloc SmallItems[groups];
            for (int i = 0; i < groups; i++) small[i] = default;
            double sumAreas = 0;
            for (int k = 0; k < c; k++)
            {
                int ch = _tree.ChildList[s + k];
                long bytes = drives ? DriveWeight(ch) : _tree.MetricOf(ch);
                if (bytes <= 0) continue;
                double a = bytes * scale;
                if (a < minTileArea || nodes.Count >= 4000)
                {
                    int group = ColourGroup(ch);
                    small[group].Bytes += bytes;
                    small[group].Count++;
                    continue;
                }
                nodes.Add(k);   // the legend counts even siblings that are too small to draw
                areas.Add(a);
                sumAreas += a;
            }
            // Subpixel files still account for their actual type or age, even in a folder made entirely of them.
            for (int group = 0; group < groups; group++)
            {
                double rest = small[group].Bytes * scale;
                if (rest <= 0.5) continue;
                int at = 0;
                while (at < areas.Count && areas[at] >= rest) at++;
                nodes.Insert(at, ~group);
                areas.Insert(at, rest);
                sumAreas += rest;
            }
            if (nodes.Count == 0) return;
            // Scale areas so they fill the rectangle exactly.
            double fit = area.Width * area.Height / sumAreas;
            for (int i = 0; i < areas.Count; i++) areas[i] *= fit;

            if (level.Placed.Length < nodes.Count) level.Placed = new Rect[nodes.Capacity];
            var placed = level.Placed;
            Squarify(areas, area, placed);
            var light = Settings.Current.TreemapLight;
            double h = Settings.Current.Treemap.Gradient == TileGradient.Flat ? 0 : light.RidgeHeight * Math.Pow(light.RidgeFalloff, depth);
            for (int i = 0; i < nodes.Count; i++)
            {
                int childIndex = nodes[i];
                int ch = childIndex < 0 ? -1 : _tree.ChildList[s + childIndex];
                Rect r = placed[i];
                if (r.Width < 0.5 || r.Height < 0.5) continue;
                double c1x = s1x, c2x = s2x, c1y = s1y, c2y = s2y;
                if (h > 0)
                {
                    AddRidge(r.X, r.X + r.Width, h, ref c1x, ref c2x);
                    AddRidge(r.Y, r.Y + r.Height, h, ref c1y, ref c2y);
                }
                int br = depth == 0 ? childIndex : branch;
                if (ch < 0)
                {
                    int group = ~childIndex;
                    uint tint = Mode == ColorMode.Folder && !_extensionLayout ? RestColor(depth, br) : GroupColour(group);
                    _rects.Add(new Rc { Node = -1, Parent = dir, X = r.X, Y = r.Y, W = r.Width, H = r.Height, Leaf = true, Color = tint, Count = small[group].Count, Bytes = small[group].Bytes, S1x = c1x, S2x = c2x, S1y = c1y, S2y = c2y });
                    continue;
                }
                bool drive = drives && _tree.Capacity(ch).Total > 0;
                bool isDir = drive || (_tree.IsDir(ch) && _tree.ChildCount[ch] > 0);
                bool recurse = isDir && r.Width >= 3 && r.Height >= 3 && depth < MaxDepth;
                uint color = recurse ? Theme.BucketArgb : Mode == ColorMode.Folder && !_extensionLayout ? BranchColour(br) : GroupColour(ColourGroup(ch));
                if (!recurse)
                {
                    _rects.Add(new Rc { Node = ch, Parent = dir, X = r.X, Y = r.Y, W = r.Width, H = r.Height, Leaf = true, Color = color, S1x = c1x, S2x = c2x, S1y = c1y, S2y = c2y });
                    continue;
                }
                // A chain like Program Files (x86) > Steam > steamapps owns one rectangle and one label.
                int end = ch;
                if (!drive)
                    for (int only; (only = OnlyFolder(end)) >= 0;) end = only;
                int folderIndex = _rects.Count;
                var folder = new Rc { Node = ch, Parent = dir, X = r.X, Y = r.Y, W = r.Width, H = r.Height, Color = color, ChainEnd = end };
                _rects.Add(folder);
                LayoutChildren(end, r, depth + 1, br, c1x, c2x, c1y, c2y);
                folder.After = _rects.Count;
                _rects[folderIndex] = folder;
            }
        }

        long DriveWeight(int node)
        {
            var space = _tree.Capacity(node);
            long bytes = _tree.MetricOf(node);
            var (free, other) = SpaceTiles(bytes, space.Total, space.Free);
            return bytes + free + other;
        }

        (long Free, long Other) SpaceTiles(long bytes, long capacity, long available)
        {
            long free = Math.Min(capacity, Math.Max(0, available));
            return (_showFreeSpace ? free : 0, _showOtherSpace ? Math.Max(0, capacity - free - bytes) : 0);
        }

        void CutSpace(ref Rect area, int kind, int parent, long bytes, long total)
        {
            if (bytes <= 0 || area.IsEmpty) return;
            double share = bytes / (double)total;
            var tile = area;
            if (area.Width >= area.Height)
            {
                tile.Width *= share;
                area = new Rect(area.X + tile.Width, area.Y, Math.Max(0, area.Width - tile.Width), area.Height);
            }
            else
            {
                tile.Height *= share;
                area = new Rect(area.X, area.Y + tile.Height, area.Width, Math.Max(0, area.Height - tile.Height));
            }
            var rc = new Rc { Node = kind, Parent = parent, X = tile.X, Y = tile.Y, W = tile.Width, H = tile.Height,
                Leaf = true, Bytes = bytes };
            if (Settings.Current.Treemap.Theme == ChartTheme.Classic)
            {
                rc.Color = kind == FreeSpace ? ChartAppearance.ClassicFree : ChartAppearance.ClassicOther;
                double height = Settings.Current.TreemapLight.RidgeHeight;
                AddRidge(tile.Left, tile.Right, height, ref rc.S1x, ref rc.S2x);
                AddRidge(tile.Top, tile.Bottom, height, ref rc.S1y, ref rc.S2y);
            }
            else
            {
                rc.Unshaded = true;
                rc.Color = kind == FreeSpace ? Visuals.Shade(Theme.BucketArgb, Theme.IsLight ? 0.2 : -0.27) : Theme.TreeFrameArgb;
            }
            _rects.Add(rc);
        }

        string TileName(Rc rc)
        {
            if (rc.Node == FreeSpace) return "Free space";
            if (rc.Node != OtherUsed) return $"{rc.Count:N0} smaller items";
            var part = _tree.LiveSession?.For(_tree.IsSet ? _tree.GetName(rc.Parent) : _tree.RootPath);
            return Scanning && part?.Ready == null ? "Still to account for" : "Other used space";
        }

        /// <summary>
        /// In folder mode, subpixel siblings share their branch hue. At the root they span branches and use a neutral.
        /// </summary>
        uint RestColor(int depth, int branch) =>
            depth > 0 ? Visuals.Shade(BranchColour(branch), -0.16) : Theme.BucketArgb;

        internal static uint BranchColour(int index)
        {
            var colours = Settings.Current.Treemap.Colours;
            return colours[index % colours.Length];
        }

        int ColourGroup(int node)
        {
            if (_extensionLayout) return ExtensionSlot(node);
            switch (Mode)
            {
                case ColorMode.Type:
                    int leaf = _tree.IsDir(node) ? _tree.LargestLeaf(node) : node;
                    return (int)FileTypes.Of(_tree, leaf);
                case ColorMode.Age:
                    return FileTypes.AgeBucket(_tree.Modified[node], _now);
                default:
                    return 0;
            }
        }

        uint GroupColour(int group) => _extensionLayout ? (group == _palette.Length ? Theme.BucketArgb : _palette[group]) :
            Mode == ColorMode.Type ? Settings.Current.Treemap.TypeColour((FileCategory)group) : Settings.Current.Treemap.AgeColour(group);

        /// <summary>The one folder a folder holds when it holds nothing else that takes space; else -1.</summary>
        int OnlyFolder(int dir)
        {
            int s = _tree.ChildStart[dir], c = _tree.ChildCount[dir], only = -1;
            for (int k = 0; k < c; k++)
            {
                int ch = _tree.ChildList[s + k];
                if (_tree.MetricOf(ch) <= 0) continue;
                if (only >= 0 || !_tree.IsDir(ch) || _tree.ChildCount[ch] == 0) return -1;
                only = ch;
            }
            return only;
        }

        /// <summary>True when this tile stands for the node: its own, or one of the folders that share its label.</summary>
        bool Shows(Rc rc, int node)
        {
            if (rc.Node == node) return true;
            if (rc.Node < 0 || rc.ChainEnd <= 0 || rc.ChainEnd == rc.Node) return false;
            for (int v = rc.ChainEnd; v >= 0 && v != rc.Node; v = _tree.Parent[v])
                if (v == node) return true;
            return false;
        }

        /// <summary>A folder label: the folder, or the chain of folders that share it ("Program Files (x86) › Steam").</summary>
        string FolderTitle(Rc rc)
        {
            if (rc.ChainEnd == rc.Node || rc.ChainEnd <= 0) return _tree.GetName(rc.Node);
            var names = new List<string>();
            for (int v = rc.ChainEnd; v >= 0 && v != rc.Node; v = _tree.Parent[v]) names.Add(_tree.GetName(v));
            names.Add(_tree.GetName(rc.Node));
            names.Reverse();
            return string.Join("  \u203A  ", names);
        }

        /// <summary>Squarified layout (Bruls, Huizing &amp; van Wijk) of areas sorted descending.</summary>
        internal static void Squarify(List<double> areas, Rect r, Rect[] outRects)
        {
            int n = areas.Count;
            int start = 0;
            double x = r.X, y = r.Y, w = r.Width, h = r.Height;
            while (start < n)
            {
                double side = Math.Min(w, h);
                if (side <= 0) { Array.Clear(outRects, start, n - start); break; }
                int end = start;
                double sum = 0, worst = double.MaxValue;
                while (end < n)
                {
                    double s = sum + areas[end];
                    double big = areas[start], small = areas[end];
                    double side2 = side * side, s2 = s * s;
                    double wv = Math.Max(side2 * big / s2, s2 / (side2 * small));
                    if (end > start && wv > worst) break;
                    worst = wv;
                    sum = s;
                    end++;
                }
                if (w >= h)
                {
                    double rw = sum / h;
                    double yy = y;
                    for (int i = start; i < end; i++)
                    {
                        double ih = areas[i] / rw;
                        outRects[i] = new Rect(x, yy, rw, ih);
                        yy += ih;
                    }
                    x += rw;
                    w -= rw;
                }
                else
                {
                    double rh = sum / w;
                    double xx = x;
                    for (int i = start; i < end; i++)
                    {
                        double iw = areas[i] / rh;
                        outRects[i] = new Rect(xx, y, iw, rh);
                        xx += iw;
                    }
                    y += rh;
                    h -= rh;
                }
                start = end;
            }
        }

        // ------------------------------------------------------------------ text + overlay

        void DrawLabels()
        {
            using (var dc = _labels.RenderOpen())
            {
                if (_tree == null) return;
                if (_rects.Count == 0)
                {
                    var ft = Text(Words.Get("Nothing to show here"), 13, Visuals.FileBrush);
                    dc.DrawText(ft, new Point((ActualWidth - ft.Width) / 2, (ActualHeight - ft.Height) / 2));
                    return;
                }
                if (!ShowNames) return;   // tiles only
                Brush Ink(Rc rc) => Theme.Contrast(0xFFFFFFFF, rc.LabelBackground) >= 4.58 ? Brushes.White : Brushes.Black;
                var titles = new Stack<(Rect Box, int End)>();
                bool Clear(Rect box)
                {
                    foreach (var title in titles)
                        if (box.IntersectsWith(title.Box)) return false;
                    return true;
                }
                int budget = 900;
                for (int i = 0; i < _rects.Count; i++)
                {
                    if (budget <= 0) break;
                    var rc = _rects[i];
                    while (titles.Count > 0 && titles.Peek().End <= i) titles.Pop();
                    if (!rc.Leaf)
                    {
                        if (rc.W < 92 || rc.H < 56) continue;
                        var ft = Text(FolderTitle(rc) + "  " + Format.Bytes(_tree.MetricOf(rc.Node)), 12, Theme.TipText);
                        ft.MaxTextWidth = Math.Min(260, rc.W - 14);
                        ft.MaxLineCount = 1;
                        ft.Trimming = TextTrimming.CharacterEllipsis;
                        rc.TitleWidth = Math.Min(ft.Width, ft.MaxTextWidth) + 8;
                        var box = TitleBox(rc);
                        if (!Clear(box)) continue;
                        _rects[i] = rc;
                        LayoutMetrics.DrawBox(dc, Theme.TipBack, box, 3);
                        dc.DrawText(ft, new Point(box.X + 4, box.Y + (TitleHeight - ft.Height) / 2));
                        box.Inflate(1, 2);
                        titles.Push((box, rc.After));
                        budget--;
                        continue;
                    }
                    if (rc.W <= 40 || rc.H <= 17) continue;
                    double textHeight = Math.Min(rc.H, rc.H > 36 && rc.W > 56 ? 32 : 17);
                    if (!Clear(new Rect(rc.X + 3, rc.Y + (rc.H - textHeight) / 2, rc.W - 6, textHeight))) continue;
                    if (rc.Node < 0)
                    {
                        // the block of small items says what it is when there is room
                        if (rc.W > 96 && rc.H > 34)
                        {
                            var ink = Ink(rc);
                            var nt = Text(TileName(rc), 11.5, ink);
                            nt.MaxTextWidth = rc.W - 10;
                            nt.MaxLineCount = 1;
                            nt.Trimming = TextTrimming.CharacterEllipsis;
                            var bt = Text(Format.Bytes(rc.Bytes), 11, ink);
                            double by = rc.Y + (rc.H - nt.Height - bt.Height) / 2;
                            dc.DrawText(nt, new Point(rc.X + (rc.W - nt.Width) / 2, by));
                            dc.DrawText(bt, new Point(rc.X + (rc.W - bt.Width) / 2, by + nt.Height));
                            budget--;
                        }
                        continue;
                    }
                    if (rc.H <= 36 || rc.W <= 56)
                    {
                        // room for the name only
                        var ft = Text(_tree.GetName(rc.Node), rc.W > 56 ? 11.5 : 10.5, Ink(rc));
                        ft.MaxTextWidth = rc.W - 10;
                        ft.MaxLineCount = 1;
                        ft.Trimming = TextTrimming.CharacterEllipsis;
                        dc.DrawText(ft, new Point(rc.X + (rc.W - ft.Width) / 2, rc.Y + (rc.H - ft.Height) / 2));
                        budget--;
                    }
                    else
                    {
                        var ink = Ink(rc);
                        var ft = Text(_tree.GetName(rc.Node), 12, ink);
                        ft.MaxTextWidth = rc.W - 10;
                        ft.MaxLineCount = 1;
                        ft.Trimming = TextTrimming.CharacterEllipsis;
                        var st = Text(Format.Bytes(_tree.MetricOf(rc.Node)), 11, ink);
                        st.MaxTextWidth = rc.W - 10;
                        st.MaxLineCount = 1;
                        double ty = rc.Y + (rc.H - ft.Height - st.Height) / 2;
                        dc.DrawText(ft, new Point(rc.X + (rc.W - ft.Width) / 2, ty));
                        dc.DrawText(st, new Point(rc.X + (rc.W - st.Width) / 2, ty + ft.Height));
                        budget--;
                    }
                }
            }
        }

        FormattedText Text(string s, double size, Brush brush) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

        void DrawOverlay()
        {
            using (var dc = _overlay.RenderOpen())
            {
                if (_tree == null) return;
                if (_highlightNode >= 0 && _highlightNode == _root)
                {
                    int inset = Zoomed ? 3 : 1;
                    dc.DrawRectangle(null, Settings.Current.TreemapLight.SelectPen, new Rect(inset, inset, Math.Max(0, ActualWidth - 2 * inset), Math.Max(0, ActualHeight - 2 * inset)));
                }
                else if (_highlightNode >= 0)
                {
                    for (int i = 0; i < _rects.Count; i++)
                    {
                        var rc = _rects[i];
                        if (!Shows(rc, _highlightNode)) continue;
                        var pen = Settings.Current.TreemapLight.SelectPen;
                        dc.DrawRectangle(null, pen, new Rect(rc.X + 1, rc.Y + 1, Math.Max(0, rc.W - 2), Math.Max(0, rc.H - 2)));
                        break;
                    }
                }
                if (Zoomed) dc.DrawRectangle(null, Theme.MapZoomPen, new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)));
                if (_hover >= 0 && _hover < _rects.Count)
                {
                    var rc = _rects[_hover];
                    var fill = Theme.FlatHover;
                    var pen = Theme.HoverPen;
                    dc.DrawRectangle(fill, pen, new Rect(rc.X + 0.75, rc.Y + 0.75, Math.Max(0, rc.W - 1.5), Math.Max(0, rc.H - 1.5)));
                    // tooltip-style label
                    string name = rc.Node >= 0 ? _tree.GetName(rc.Node) : TileName(rc);
                    long bytes = rc.Node >= 0 ? _tree.MetricOf(rc.Node) : rc.Bytes;
                    string text = name + "   " + Format.Bytes(bytes);
                    var ft = Text(text, 12, Theme.TipText);
                    FormattedText path = null;
                    if (ExploreMode && rc.Node >= 0 && _tree.Parent[rc.Node] >= 0)
                    {
                        int parent = _tree.Parent[rc.Node];
                        if (_pathNode != parent) { _pathNode = parent; _hoverPath = _tree.GetPath(parent); }
                        path = Text(_hoverPath, 11, Theme.TipText);
                        path.MaxTextWidth = Math.Max(1, ActualWidth - 24);
                        path.MaxLineCount = 1;
                        path.Trimming = TextTrimming.CharacterEllipsis;
                    }
                    ft.MaxTextWidth = Math.Max(1, ActualWidth - 24);
                    ft.MaxLineCount = 1;
                    ft.Trimming = TextTrimming.CharacterEllipsis;
                    double width = Math.Max(ft.Width, path?.Width ?? 0), height = ft.Height + (path?.Height ?? 0);
                    double bx = Math.Max(8, Math.Min(_mouse.X + 14, ActualWidth - width - 10));
                    double by = Math.Max(5, Math.Min(_mouse.Y + 16, ActualHeight - height - 7));
                    var bgb = Theme.TipBack;
                    LayoutMetrics.DrawBox(dc, bgb, new Rect(bx - 8, by - 5, width + 16, height + 10), 6);
                    dc.DrawText(ft, new Point(bx, by));
                    if (path != null) dc.DrawText(path, new Point(bx, by + ft.Height));
                }
            }
        }

        // ------------------------------------------------------------------ input

        Point _mouse;
        int _pathNode = -1;
        string _hoverPath;

        static Rect TitleBox(Rc rc) => new Rect(rc.X + 3, rc.Y + 3, rc.TitleWidth, TitleHeight);

        int HitTest(Point p)
        {
            int best = -1;
            for (int i = 0; i < _rects.Count; i++)
            {
                var rc = _rects[i];
                if (p.X < rc.X || p.Y < rc.Y || p.X >= rc.X + rc.W || p.Y >= rc.Y + rc.H)
                {
                    if (!rc.Leaf) i = rc.After - 1;
                    continue;
                }
                if (rc.Leaf) return i;
                if (rc.TitleWidth > 0 && TitleBox(rc).Contains(p)) return i;
                best = i;
            }
            return best;
        }

        public int NodeAt(Point p)
        {
            int h = _dirty ? -1 : HitTest(p);
            if (h < 0) return -1;
            return _rects[h].Node == -1 ? _rects[h].Parent : _rects[h].Node;
        }

#if TESTS
        internal double LeafArea(int node)
        {
            double area = 0;
            for (int i = 0; i < _rects.Count; i++)
            {
                var tile = _rects[i];
                if (tile.Leaf && tile.Node == node) area += tile.W * tile.H;
            }
            return area / (ActualWidth * ActualHeight);
        }
#endif

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.GetPosition(this);
            int h = HitTest(_mouse);
            _hover = h;
            Cursor = h >= 0 && _rects[h].Node >= -1 ? Cursors.Hand : null;
            DrawOverlay();
        }

        public bool ShowHover(int node)
        {
            for (int i = 0; i < _rects.Count; i++)
            {
                if (!Shows(_rects[i], node)) continue;
                var rc = _rects[i];
                _mouse = new Point(rc.X + rc.W / 2, rc.Y + rc.H / 2);
                _hover = i;
                DrawOverlay();
                return true;
            }
            return false;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            DrawOverlay();
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (ExploreMode && PressAt(e.ChangedButton, e.ClickCount, e.GetPosition(this))) e.Handled = true;
        }

        internal bool PressAt(MouseButton button, int clicks, Point at)
        {
            if (button == MouseButton.Left)
            {
                if (clicks == 2)
                {
                    int node = NodeAt(at);
                    if (node >= 0) DrillDown?.Invoke(node);
                }
                else ClickAt(at);
                return true;
            }
            if (button == MouseButton.Middle && !_dirty && HitTest(at) >= 0)
            {
                ResetZoom?.Invoke();
                return true;
            }
            return false;
        }

        public void ClickAt(Point p)
        {
            int node = NodeAt(p);
            if (node >= 0) NodeClicked?.Invoke(node);
        }

        public void DoubleClickAt(Point p)
        {
            PressAt(MouseButton.Left, 1, p);
            PressAt(MouseButton.Left, 2, p);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (ExploreMode || _dirty) return;
            int hit = HitTest(e.GetPosition(this));
            if (hit < 0) return;
            var tile = _rects[hit];
            if (tile.Node >= -1 || tile.Parent != _root) NodeClicked?.Invoke(tile.Node >= 0 ? tile.Node : tile.Parent);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            Point p = e.GetPosition(this);
            int h = _dirty ? -1 : HitTest(p);
            if (h >= 0) NodeContextMenu?.Invoke(_rects[h].Node, p);
            e.Handled = true;
        }
    }
}
