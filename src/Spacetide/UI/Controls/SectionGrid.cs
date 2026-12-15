using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Spacetide.UI.Controls
{
    /// <summary>Moving sections is independent of sizing them. Only a second pane with its own
    /// content can share the available space with the main list.</summary>
    public sealed class SectionGrid : Grid
    {
        public string Section { get; set; }
        public string Labels { get; set; }
        public int FillIndex { get; set; }
        public bool Columns { get; set; }
        public int FirstPercent { get; set; } = 50;
        public int ResizeIndex { get; set; } = -1;
        internal Func<double> ExtraContentHeight { get; set; }

        // Let the parent handle the wheel at either end of a bounded pane.
        sealed class SectionScroll : ScrollViewer
        {
            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                if (e.Delta > 0 ? VerticalOffset > 0 : VerticalOffset < ScrollableHeight) base.OnMouseWheel(e);
            }
        }

        FrameworkElement[] _parts;
        GridSplitter _divider;
        SectionMoves _moves;
        int[] _sizes;
        int _visible;
        double _minimum = 145;
        bool _arranging, _resizable;
        string SizesKey => Section + ".Sizes";

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            var names = Labels.Split('|');
            _parts = Children.Cast<FrameworkElement>().ToArray();
            _moves = new SectionMoves(this, Section, _parts, names, Place);
            if (Columns || ResizeIndex >= 0)
            {
                _sizes = SectionMoves.Read(SizesKey, _parts.Length);
                _divider = SectionMoves.Divider(Section, Columns, "sections", SaveSizes, ResetSizes);
                Children.Add(_divider);
                if (Columns) SetColumn(_divider, 1);
                else _divider.SizeChanged += (s, args) => { if (args.HeightChanged) LimitSizes(); };
            }
            for (int i = 0; i < _parts.Length; i++)
            {
                // Ordinary pages scroll as a whole. Bounded pages need a fallback viewport for
                // controls that wrap in a small window.
                bool bounded = !Columns && FillIndex >= 0 && i != FillIndex;
                if (bounded && !(_parts[i] is ScrollViewer))
                {
                    var child = _parts[i];
                    Children.Remove(child);
                    var scroll = new SectionScroll { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = child, Focusable = false };
                    scroll.SetBinding(VisibilityProperty, new Binding("Visibility") { Source = child });
                    Children.Add(scroll);
                    _parts[i] = scroll;
                }
                if (bounded && _parts[i] is ScrollViewer viewport)
                    viewport.ScrollChanged += ContentChanged;
                _parts[i].IsVisibleChanged += (s, args) =>
                {
                    if (IsVisible && _visible != _parts.Count(p => p.Visibility != Visibility.Collapsed)) Place();
                };
                if (Columns) ColumnDefinitions.Add(new ColumnDefinition());
                else RowDefinitions.Add(new RowDefinition());
                if (i == _parts.Length - 1) break;
                if (Columns) ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                else RowDefinitions.Add(new RowDefinition());
            }
            MainWindow.RegisterLayout(this, on => _moves.Show(_arranging = on), () => { _moves.Reset(); RestoreSizes(); });
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible && _visible != _parts.Count(p => p.Visibility != Visibility.Collapsed)) Place();
            };
            SizeChanged += (s, args) => LimitSizes();
            Place();
        }

        void ContentChanged(object sender, ScrollChangedEventArgs e)
        {
            // A filter can wrap or a details panel can open without resizing the page.
            if (sender == e.OriginalSource && (e.ExtentHeightChange != 0 || e.ViewportWidthChange != 0)) LimitSizes();
        }

        internal ColumnDefinition ColumnFor(int id) => ColumnDefinitions[GetColumn(_parts[id])];
        internal GridSplitter ColumnDivider => _divider;
        RowDefinition RowFor(int id) => RowDefinitions[GetRow(_parts[id])];

        internal void SetListMinimum(double minimum)
        {
            _minimum = minimum;
            LimitSizes();
        }

        internal void EnableResize(bool enabled)
        {
            if (_resizable == enabled) { LimitSizes(); return; }
            _resizable = enabled;
            Place();
        }

        internal double ChosenHeight(int id)
        {
            if (_moves == null || !RowFor(id).Height.IsAbsolute) return 0;
            return Math.Min(RowFor(id).Height.Value, RowFor(id).MaxHeight);
        }

        void Place()
        {
            // Close gaps too when a section disappears.
            _visible = _parts.Count(p => p.Visibility != Visibility.Collapsed);
            int next = 0;
            foreach (int i in Enumerable.Range(0, _parts.Length).OrderBy(i => _parts[i].Visibility == Visibility.Collapsed).ThenBy(_moves.Position))
            {
                int pos = next++;
                var part = _parts[i];
                bool visible = part.Visibility != Visibility.Collapsed;
                if (Columns)
                {
                    SetColumn(part, 2 * pos);
                    int first = Section == "live-scan" ? Settings.Current.LiveScanTreeWidth :
                        _sizes[0] > 0 && _sizes[0] < 100 ? _sizes[0] : FirstPercent;
                    ColumnFor(i).Width = new GridLength(i == 0 ? first : 100 - first, GridUnitType.Star);
                }
                else
                {
                    SetRow(part, 2 * pos);
                    RowFor(i).MaxHeight = double.PositiveInfinity;
                    RowFor(i).Height = !visible ? new GridLength(0) : i == FillIndex ? new GridLength(1, GridUnitType.Star)
                        : _resizable && i == ResizeIndex && _sizes[i] > 0 ? new GridLength(_sizes[i]) : GridLength.Auto;
                }
            }
            if (!Columns)
            {
                bool split = _resizable && _parts[ResizeIndex].Visibility == Visibility.Visible;
                if (_divider != null)
                {
                    _divider.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
                    int row = GetRow(_parts[ResizeIndex]);
                    bool before = row < GetRow(_parts[FillIndex]);
                    SetRow(_divider, row + (before ? 1 : -1));
                    // Pair the pane with the zero-weight gap. The list takes the balance, even
                    // when a fixed filter bar has been moved between the two panes.
                    _divider.ResizeBehavior = before ? GridResizeBehavior.PreviousAndCurrent : GridResizeBehavior.CurrentAndNext;
                }
                for (int i = 1; i < RowDefinitions.Count; i += 2)
                {
                    var gap = RowDefinitions[i];
                    gap.Height = new GridLength(0, GridUnitType.Star);
                    if (split && i < 2 * _visible - 1)
                        gap.SetResourceReference(RowDefinition.MinHeightProperty, "SectionGap." + Section);
                    else gap.MinHeight = i < 2 * _visible - 1 ? 12 : 0;
                }
            }
            LimitSizes();
            _moves.Show(_arranging);
        }

        void LimitSizes()
        {
            if (Columns)
            {
                for (int i = 0; i < _parts.Length; i++)
                {
                    var column = ColumnFor(i);
                    column.MinWidth = Math.Min(160, ActualWidth * .35);
                    // Category names need little room. Leave space for the setting and its control on either side.
                    if (Section == "settings")
                        column.MaxWidth = i == 0 ? Math.Min(360, ActualWidth * .40) : double.PositiveInfinity;
                }
                return;
            }
            if (FillIndex < 0 || _visible == 0) return;
            double room = ActualHeight;
            for (int i = 1; i < RowDefinitions.Count; i += 2) room -= RowDefinitions[i].MinHeight;
            if (room <= 0) return;

            // Keep short cards readable. In a small window leave at least the list header and a few rows.
            double minimum = Math.Min(_visible > 2 ? 64 : 120,
                Math.Floor((room - Math.Min(96, room / 2)) / Math.Max(1, _visible - 1)));
            double required = 0;
            for (int i = 0; i < _parts.Length; i++)
            {
                var row = RowFor(i);
                if (_parts[i].Visibility == Visibility.Collapsed) { row.MinHeight = 0; continue; }
                if (i == FillIndex) continue;
                double natural = NaturalHeight(i);
                row.MinHeight = double.IsInfinity(natural) ? 0 : Math.Min(minimum, natural);
                required += row.MinHeight;
            }
            var list = RowFor(FillIndex);
            list.MinHeight = Math.Max(0, Math.Min(_minimum, room - required));
            room -= list.MinHeight;
            // Let the fixed rows fit first. Only the expandable pane gets a saved height.
            for (int index = 0; index < _parts.Length; index++)
            {
                int i = ResizeIndex < 0 ? index : (index + ResizeIndex + 1) % _parts.Length;
                if (i == FillIndex || _parts[i].Visibility == Visibility.Collapsed) continue;
                var row = RowFor(i);
                required -= row.MinHeight;
                double natural = NaturalHeight(i);
                double limit = natural;
                if (_resizable && i == ResizeIndex) limit += ExtraContentHeight?.Invoke() ?? 0;
                row.MaxHeight = Math.Max(row.MinHeight, Math.Min(limit, room - required));
                if (i == ResizeIndex && _resizable)
                    _divider.Visibility = row.MaxHeight > row.MinHeight + 1 ? Visibility.Visible : Visibility.Hidden;
                // An Auto row measures with infinite height. Bound the scroll viewport too so that
                // expanding details cannot paint past the divider into a neighbouring panel.
                _parts[i].MaxHeight = row.MaxHeight;
                room -= Math.Max(row.MinHeight, Math.Min(row.MaxHeight, row.Height.IsAbsolute ? row.Height.Value : natural));
            }
        }

        double NaturalHeight(int i)
        {
            // The viewport can stretch to an old saved height. Its content is measured without a height limit.
            if (_parts[i] is ScrollViewer scroll && scroll.Content is FrameworkElement child && child.DesiredSize.Height > 0)
                return Math.Ceiling(child.DesiredSize.Height);
            return double.PositiveInfinity;
        }

        void SaveSizes()
        {
            if (Columns)
            {
                double first = ColumnFor(0).Width.Value;
                int percent = Math.Max(1, Math.Min(99, (int)Math.Round(100 * first / (first + ColumnFor(1).Width.Value))));
                if (Section == "live-scan") Settings.Current.LiveScanTreeWidth = percent;
                else _sizes[0] = percent;
            }
            else
            {
                _sizes[ResizeIndex] = (int)Math.Round(RowFor(ResizeIndex).ActualHeight);
                LimitSizes();
            }
            if (Section != "live-scan") Settings.Current.SectionLayouts[SizesKey] = string.Join(",", _sizes);
            Settings.Current.Save();
        }

        void ResetSizes()
        {
            RestoreSizes();
            Settings.Current.Save();
        }

        void RestoreSizes()
        {
            Settings.Current.SectionLayouts.Remove(SizesKey);
            if (Section == "live-scan") Settings.Current.LiveScanTreeWidth = FirstPercent;
            if (_sizes != null) Array.Clear(_sizes, 0, _sizes.Length);
            Place();
        }

        internal static SectionGrid Create(string key, string names, int firstPercent, params FrameworkElement[] sections)
        {
            var grid = new SectionGrid { Section = key, Labels = names, Columns = firstPercent > 0, FirstPercent = firstPercent, FillIndex = -1 };
            grid.BeginInit();
            foreach (var section in sections) grid.Children.Add(section);
            grid.EndInit();
            return grid;
        }
    }
}
