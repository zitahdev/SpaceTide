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
    /// <summary>
    /// What the Explore page needs from a chart, whatever it looks like.  Every chart shows one folder, colours a
    /// top-level item the same way as the others do, and reports clicks as node ids (-2 = "go up one level").
    /// </summary>
    public interface IFolderChart
    {
        ColorMode Mode { get; set; }
        /// <summary>Names drawn on the chart; off, it shows colours and sizes only (the label at the cursor still
        /// names what is under it).  The bars chart, a ranked list, always shows them.</summary>
        bool ShowNames { get; set; }
        void SetData(FileTree tree, int root);
        void Refresh();
        void SetHighlight(int node);
        /// <summary>Test aid: shows the chart as if the mouse were over this node; false when it is not drawn.</summary>
        bool ShowHover(int node);
        /// <summary>The file or folder drawn at this point of the chart; -1 where there is none (the mouse wheel
        /// zooms in on what it is over).  A chart that has not drawn its folder yet lays it out first, so a click or a
        /// turn of the wheel that comes before the next frame still finds what is there.</summary>
        int NodeAt(Point p);
        /// <summary>A click at this point of the chart (a test clicks at a point of its choosing).</summary>
        void ClickAt(Point p);
        /// <summary>A double click at this point (a test's): the first click is a click as usual, the second opens a
        /// file clicked twice; on what leads up it goes up again, as a button would.</summary>
        void DoubleClickAt(Point p);
        event Action<int> NodeClicked;
        event Action<int, Point> NodeContextMenu;
        /// <summary>A file was double-clicked: it is opened, as File Explorer and the folder tree do.</summary>
        event Action<int> NodeOpened;
    }

    /// <summary>
    /// Base of the charts that are made of rectangles or circles (all but the sunburst and the treemap).  A chart only
    /// decides where its shapes go and what is written on them; drawing, hovering, the hover label, the selection
    /// outline and the mouse are here, so the charts behave alike.  Layout runs only while the chart is visible and
    /// something changed.
    /// </summary>
    public abstract class CellChart : FrameworkElement, IFolderChart
    {
        /// <summary>The shown folder itself: clicking it goes up one level.</summary>
        protected const int UpNode = -2;

        protected struct Cell
        {
            public int Node;       // -1 = several smaller items in one block, UpNode = the shown folder
            public int Parent;     // where a click on a block of smaller items leads
            public int Depth;
            public Rect Box;
            public uint Color;
            public long Bytes;
            public int Count;      // items in a block of smaller items
            public bool Flat;      // takes the mouse but is painted by the chart itself
            public bool Round;     // a circle (an ellipse) inside the box
            public string Note;    // said after the size in the label at the mouse, instead of the share of the folder
        }

        // (not sized ahead: only the chart on screen ever fills its list)
        protected readonly List<Cell> Cells = new List<Cell>();
        protected FileTree Tree;
        protected int Root = -1;
        /// <summary>One device pixel, in layout units.</summary>
        protected double Px = 1;

        readonly DrawingVisual _base = new DrawingVisual();
        readonly DrawingVisual _overlay = new DrawingVisual();
        readonly VisualCollection _visuals;
        readonly Dictionary<uint, Brush> _brushes = new Dictionary<uint, Brush>();
        int _hover = -1;
        // Whether the cells are of a layout made at this size.  Too small a chart (under 60 px) has none, and what a
        // chart keeps beside its cells - labels, words, rows - is then of the layout before and points past their end.
        bool _laidOut;
        int _highlightNode = -1;
        bool _dirty = true;     // the cells are not of the folder and size on show
        bool _undrawn = true;   // the cells are, but they have not been drawn yet
        Point _mouse;

        internal uint[] Palette;
        internal int Detail = 1;
        public ColorMode Mode { get; set; } = ColorMode.Folder;
        public bool ShowNames { get; set; } = true;

        public event Action<int> NodeClicked;
        public event Action<int, Point> NodeContextMenu;
        public event Action<int> NodeOpened;

        protected CellChart()
        {
            _visuals = new VisualCollection(this) { _base, _overlay };
            ClipToBounds = true;
            Focusable = false;
        }

        protected override int VisualChildrenCount => _visuals.Count;
        protected override Visual GetVisualChild(int index) => _visuals[index];

        /// <summary>Fills <see cref="Cells"/> for the shown folder.  Earlier cells lie under later ones.</summary>
        protected abstract void Layout(Size size, long now);

        /// <summary>Drawn under the cells (tracks, separators).</summary>
        protected virtual void DrawUnder(DrawingContext dc) { }

        /// <summary>Drawn over the cells (names and sizes).</summary>
        protected virtual void DrawOver(DrawingContext dc) { }

        /// <summary>True for a chart that draws one thing as many cells (the squares): the mouse over one of them
        /// brightens them all.</summary>
        protected virtual bool Grouped => false;

        /// <summary>Marks the selected file or folder in a way of the chart's own; false for the usual outline
        /// around its cell.</summary>
        protected virtual bool DrawSelection(DrawingContext dc, int node) => false;

        /// <summary>True when this cell stands for the node (the selection outline goes around it).</summary>
        protected virtual bool Shows(Cell c, int node) => c.Node == node;

        /// <summary>An outline around every round cell, for charts whose circles overlap; none otherwise.</summary>
        protected Pen RoundPen;

        /// <summary>The folder to show.  It is drawn at once, in the next frame: no fade, so a run of clicks or turns
        /// of the wheel shows each folder as soon as it is there.</summary>
        public void SetData(FileTree tree, int root)
        {
            Tree = tree;
            Root = root;
            if (tree == null)
            {
                Cells.Clear();
                Cells.TrimExcess();
                _base.RenderOpen().Close();
                _overlay.RenderOpen().Close();
                _brushes.Clear();
                _hover = _highlightNode = -1;
            }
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
            Refresh();
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == VisibilityProperty && IsVisible && _dirty) InvalidateVisual();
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
        /// screen (only the chart on screen lays itself out).  Input calls it too: a click or a turn of the wheel that
        /// comes before the frame that draws a new folder acts on that folder, not on nothing.</summary>
        bool EnsureLayout()
        {
            if (!IsVisible) return false;
            if (!_dirty) return true;
            _dirty = false;
            _undrawn = true;
            _hover = -1;
            Cells.Clear();
            Px = 1 / DeviceScale();
            bool usable = Tree != null && Root >= 0 && Root < Tree.Count && ActualWidth >= 60 && ActualHeight >= 60;
            _laidOut = usable;
            if (usable) Layout(RenderSize, DateTime.UtcNow.ToFileTimeUtc());
            return true;
        }

        /// <summary>True when the cells are not of the folder and size on show: a layout is due.</summary>
        protected bool Stale => _dirty;

        /// <summary>The cells drawn again as they are, the layout standing: for a chart that adds cells after it was
        /// first drawn (the name cloud places its names a few at a time).</summary>
        protected void DrawAgain()
        {
            if (_dirty || _undrawn) return;   // the next frame draws them all
            DrawBase();
            DrawOverlay();
        }

        /// <summary>Device pixels per layout unit here, including the interface-size setting.</summary>
        double DeviceScale()
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            try
            {
                var root = PresentationSource.FromVisual(this)?.RootVisual;
                if (root != null && TransformToAncestor(root) is MatrixTransform mt && mt.Matrix.M11 > 0) scale *= mt.Matrix.M11;
            }
            catch (InvalidOperationException) { } // not connected to a window (yet)
            return scale > 0 ? scale : 1;
        }

        /// <summary>Rounds a coordinate to a whole device pixel so edges and gaps stay crisp.</summary>
        protected double Snap(double v) => Math.Round(v / Px) * Px;

        // ------------------------------------------------------------------ drawing

        protected Brush BrushFor(uint argb)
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

        protected FormattedText Text(string s, double size, Brush brush, bool semibold = false) =>
            new FormattedText(s ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                semibold ? SemiboldFace : RegularFace, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        static readonly Typeface RegularFace = new Typeface("Segoe UI");
        static readonly Typeface SemiboldFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        /// <summary>One line of text that is cut off with an ellipsis at <paramref name="maxWidth"/>.</summary>
        protected FormattedText Line(string s, double size, Brush brush, double maxWidth, bool semibold = false)
        {
            var ft = Text(s, size, brush, semibold);
            ft.MaxTextWidth = Math.Max(1, maxWidth);
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
            return ft;
        }

        /// <summary>A 24-unit icon from the theme, drawn <paramref name="size"/> units large.</summary>
        protected static void DrawIcon(DrawingContext dc, string key, double x, double y, double size, Brush brush)
        {
            var g = Visuals.Icon(key);
            if (g == null || g.IsEmpty()) return;
            dc.PushTransform(new MatrixTransform(size / 24, 0, 0, size / 24, x, y));
            dc.DrawGeometry(brush, null, g);
            dc.Pop();
        }

        /// <summary>True when dark text reads better than white on this colour.</summary>
        protected static bool IsLight(uint argb) =>
            0.299 * ((argb >> 16) & 0xFF) + 0.587 * ((argb >> 8) & 0xFF) + 0.114 * (argb & 0xFF) > 150;

        // text drawn on a coloured cell: white or dark ink, whichever reads better on that colour
        protected static Brush OnDark => Theme.OnDark;
        protected static Brush OnDarkSoft => Theme.OnDarkSoft;
        protected static Brush OnLight => Theme.OnLight;
        protected static Brush OnLightSoft => Theme.OnLightSoft;
        // text drawn on the chart's own background (headers, names next to bars)
        protected static Brush Ink => Theme.Text;
        protected static Brush InkSoft => Theme.Text2;
        /// <summary>The colour of "this leads up one level", the same in every chart.</summary>
        protected static Brush UpBrush => Theme.Accent;
        protected static Brush TrackBrush => Theme.Track;
        protected static Brush LineBrush => Theme.Line;
        static Brush TipBrush => Theme.TipBack;
        static Brush FlatHover => Theme.FlatHover;
        static Pen HoverPen => Theme.HoverPen;
        static Pen SelectPen => Theme.SelectPen;

        protected string NameOf(int node) => node < 0 || Tree == null ? "" : Tree.GetName(node);

        /// <summary>
        /// The last of a chain of folders that each hold nothing but the next (Program Files (x86) > Steam >
        /// steamapps); the folder itself when it holds more than that.  A chart shows such a chain as one thing -
        /// one circle, one patch - named after all of them, and gives the room to what is inside the last.
        /// </summary>
        protected int ChainEnd(int dir)
        {
            for (;;)
            {
                int s = Tree.ChildStart[dir], c = Tree.ChildCount[dir], only = -1;
                for (int k = 0; k < c; k++)
                {
                    int ch = Tree.ChildList[s + k];
                    if (Tree.MetricOf(ch) <= 0) continue;
                    if (only >= 0 || !Tree.IsDir(ch) || Tree.ChildCount[ch] == 0) return dir;
                    only = ch;
                }
                if (only < 0) return dir;
                dir = only;
            }
        }

        /// <summary>A chain's name: its folders from the first to the last ("Program Files (x86)  ›  Steam").</summary>
        protected string ChainName(int first, int last)
        {
            if (last == first || last < 0) return NameOf(first);
            var names = new List<string>();
            for (int v = last; v >= 0 && v != first; v = Tree.Parent[v]) names.Add(NameOf(v));
            names.Add(NameOf(first));
            names.Reverse();
            return string.Join("  \u203A  ", names);
        }

        void DrawBase()
        {
            using (var dc = _base.RenderOpen())
            {
                if (Tree == null) return;
                bool any = false;
                foreach (var c in Cells)
                    if (c.Node != UpNode || c.Bytes > 0) { any = true; break; }
                if (_laidOut) DrawUnder(dc);
                bool square = Settings.Current.UseClassicLayout;
                foreach (var c in Cells)
                {
                    if (c.Flat || c.Box.Width <= 0 || c.Box.Height <= 0) continue;
                    if (c.Round)
                    {
                        dc.DrawEllipse(BrushFor(c.Color), RoundPen, Mid(c.Box), c.Box.Width / 2, c.Box.Height / 2);
                        continue;
                    }
                    double r = !square && Math.Min(c.Box.Width, c.Box.Height) >= 7 ? 2.5 : 0;
                    if (r > 0) dc.DrawRoundedRectangle(BrushFor(c.Color), null, c.Box, r, r);
                    else dc.DrawRectangle(BrushFor(c.Color), null, c.Box);
                }
                if (_laidOut) DrawOver(dc);
                if (!any)
                {
                    var ft = Text(Words.Get("Empty folder"), 14, Visuals.FileBrush);
                    dc.DrawText(ft, new Point((ActualWidth - ft.Width) / 2, (ActualHeight - ft.Height) / 2));
                }
            }
        }

        void DrawOverlay()
        {
            using (var dc = _overlay.RenderOpen())
            {
                if (Tree == null || Cells.Count == 0) return;
                if (_highlightNode >= 0 && !DrawSelection(dc, _highlightNode))
                {
                    foreach (var c in Cells)
                    {
                        if (c.Node == UpNode || !Shows(c, _highlightNode)) continue;
                        if (c.Round) dc.DrawEllipse(null, SelectPen, Mid(c.Box), Math.Max(0, c.Box.Width / 2 - 1), Math.Max(0, c.Box.Height / 2 - 1));
                        else LayoutMetrics.DrawBox(dc, null, Inset(c.Box, 1), 3, SelectPen);
                        break;
                    }
                }
                if (_hover < 0 || _hover >= Cells.Count) return;
                var h = Cells[_hover];
                bool up = h.Node == UpNode;
                bool canGoUp = up && AppState.I.CanGoUpFrom(Tree, Root);
                if (h.Flat)
                {
                    if (!up || canGoUp) LayoutMetrics.DrawBox(dc, FlatHover, h.Box, 5);
                }
                else if (h.Round)
                {
                    dc.DrawEllipse(Theme.HoverTint, HoverPen, Mid(h.Box), Math.Max(0, h.Box.Width / 2 - 0.75), Math.Max(0, h.Box.Height / 2 - 0.75));
                }
                else if (Grouped)
                {
                    // everything that is the same file or folder as the cell under the mouse
                    foreach (var c in Cells)
                        if (!c.Flat && c.Node == h.Node && c.Parent == h.Parent) dc.DrawRectangle(Theme.HoverTint, null, c.Box);
                }
                else if (!up || canGoUp)
                {
                    // brightened, not covered: the name written on the cell stays readable under the mouse
                    LayoutMetrics.DrawBox(dc, Theme.HoverTint, Inset(h.Box, 0.75), 2.5, HoverPen);
                }

                string text;
                if (up) text = canGoUp ? "Up to " + NameOf(Tree.Parent[Root]) : null;
                else text = HoverText(h);
                if (string.IsNullOrEmpty(text)) return;
                var ft = Line(text, 12, Theme.TipText, Math.Max(40, ActualWidth - 28));
                double bx = Math.Min(Math.Max(10, _mouse.X + 14), Math.Max(10, ActualWidth - ft.Width - 12));
                double by = Math.Min(Math.Max(8, _mouse.Y + 18), Math.Max(8, ActualHeight - ft.Height - 10));
                LayoutMetrics.DrawBox(dc, TipBrush, new Rect(bx - 8, by - 5, ft.Width + 16, ft.Height + 10), 6);
                dc.DrawText(ft, new Point(bx, by));
            }
        }

        protected virtual string HoverText(Cell cell)
        {
            string name = cell.Node >= 0 ? NameOf(cell.Node) : $"{cell.Count:N0} smaller items";
            long whole = Tree.MetricOf(Root);
            string share = cell.Note != null ? ", " + cell.Note : whole > 0 && cell.Bytes > 0
                ? " (" + Format.Percent(cell.Bytes / (double)whole) + " of this folder)" : "";
            return name + "   " + Format.Bytes(cell.Bytes) + share;
        }

        protected virtual int BrowsableNode(Cell cell) => cell.Node >= 0 ? cell.Node : -1;

        static Rect Inset(Rect r, double by) =>
            new Rect(r.X + by, r.Y + by, Math.Max(0, r.Width - 2 * by), Math.Max(0, r.Height - 2 * by));

        static Point Mid(Rect r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        // ------------------------------------------------------------------ the strip that names the shown folder

        /// <summary>Height of the strip at the top of a chart that names the shown folder and leads up one level.</summary>
        protected const double HeadH = 30;

        /// <summary>Adds that strip to the cells: a click on it goes up, as on the centre of the sunburst.</summary>
        protected void AddHead(double width, long bytes) =>
            Cells.Add(new Cell { Node = UpNode, Parent = Root, Box = new Rect(0, 0, width, HeadH - 6), Flat = true, Bytes = bytes });

        /// <summary>Draws it: an arrow up (or a folder, at the top of the scan), the folder's name and size, and at the
        /// right a few words on how to read the chart.</summary>
        protected void DrawHead(DrawingContext dc, double width, string note = null)
        {
            bool canGoUp = AppState.I.CanGoUpFrom(Tree, Root);
            DrawIcon(dc, canGoUp ? "IcArrowUp" : "IcFolder", 2, 5, 14, canGoUp ? UpBrush : Visuals.FolderBrush);
            var size = Text(Format.Bytes(Tree.MetricOf(Root)), 13, InkSoft);
            var title = Line(NameOf(Root), 13, Ink, Math.Max(30, width - 22 - size.Width - 12), semibold: true);
            dc.DrawText(title, new Point(22, 3));
            dc.DrawText(size, new Point(22 + title.Width + 9, 3));
            double used = 22 + title.Width + 9 + size.Width + 18;
            if (string.IsNullOrEmpty(note) || width - used < 60) return;
            var ft = Line(note, 11.5, Theme.Muted, width - used);
            dc.DrawText(ft, new Point(width - ft.Width - 2, 5));
        }

        // ------------------------------------------------------------------ input

        int HitTest(Point p)
        {
            for (int i = Cells.Count - 1; i >= 0; i--)
            {
                var c = Cells[i];
                if (!c.Box.Contains(p)) continue;
                if (!c.Round) return i;
                double rx = c.Box.Width / 2, ry = c.Box.Height / 2;
                if (rx <= 0 || ry <= 0) continue;
                double dx = (p.X - c.Box.X - rx) / rx, dy = (p.Y - c.Box.Y - ry) / ry;
                if (dx * dx + dy * dy <= 1) return i;
            }
            return -1;
        }

        public int NodeAt(Point p)
        {
            if (!EnsureLayout()) return -1;
            int h = HitTest(p);
            return h < 0 ? -1 : BrowsableNode(Cells[h]);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dirty) return;
            _mouse = e.GetPosition(this);
            int h = HitTest(_mouse);
            _hover = h;
            bool clickable = h >= 0 && (Cells[h].Node == UpNode ? AppState.I.CanGoUpFrom(Tree, Root) : Cells[h].Node >= 0 || Cells[h].Parent >= 0);
            Cursor = clickable ? Cursors.Hand : null;
            DrawOverlay();
        }

        public bool ShowHover(int node)
        {
            // a coloured cell of the node if there is one, else its whole row (the bars chart), else one that stands
            // for it among others (a square of a folder's patch)
            int found = Cells.FindIndex(c => c.Node == node && !c.Flat);
            if (found < 0) found = Cells.FindIndex(c => c.Node == node);
            if (found < 0) found = Cells.FindIndex(c => c.Node >= 0 && Shows(c, node));
            if (found < 0) return false;
            _mouse = new Point(Cells[found].Box.X + Cells[found].Box.Width / 2, Cells[found].Box.Y + Cells[found].Box.Height / 2);
            _hover = found;
            DrawOverlay();
            return true;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover == -1 || _dirty) return;
            _hover = -1;
            DrawOverlay();
        }

        // A click acts when the button is let go over the chart it was pressed on.  The second click of a double click
        // is part of the same gesture: a folder was opened by the first and stays open (the second would land on
        // whatever the folder holds there), a file clicked twice is opened, and the way up goes up again, as a button.
        int _presses;                       // 1 for the press held now, 2 or more for the second of a double click
        int _clicked = NoTarget;            // what the last first click was on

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

        /// <summary>What a click here leads to: a file or folder, the folder of a block of smaller items, or UpNode.</summary>
        int TargetAt(Point p)
        {
            if (!EnsureLayout()) return NoTarget;
            int h = HitTest(p);
            if (h < 0) return NoTarget;
            var c = Cells[h];
            return c.Node == UpNode ? UpNode : c.Node >= 0 ? c.Node : c.Parent >= 0 ? c.Parent : NoTarget;
        }

        public void ClickAt(Point p)
        {
            _clicked = TargetAt(p);
            if (_clicked != NoTarget) NodeClicked?.Invoke(_clicked);
        }

        void SecondClickAt(Point p)
        {
            int target = TargetAt(p);
            if (target == UpNode && _clicked == UpNode) NodeClicked?.Invoke(UpNode);
            else if (target >= 0 && target == _clicked && Tree != null && !Tree.IsDir(target)) NodeOpened?.Invoke(target);
        }

        public void DoubleClickAt(Point p)
        {
            ClickAt(p);
            SecondClickAt(p);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            if (EnsureLayout())
            {
                int h = HitTest(e.GetPosition(this));
                int node = h < 0 ? -1 : Cells[h].Node == UpNode ? Root : Cells[h].Node;
                if (node >= 0) NodeContextMenu?.Invoke(node, e.GetPosition(this));
            }
            e.Handled = true;
        }
    }
}
