using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Spacetide.UI.Views
{
    // A drop chooses the gap on either side of a shortcut or a list row. Each surface accepts only its own drag.
    sealed class ChartOrderDrag
    {
        readonly Orientation _orientation;
        readonly Action<int, int> _move;
        FrameworkElement _pressed;
        int _pressedIndex;
        int _from = -1;
        Point _down;
        GapMark _mark;
        AdornerLayer _layer;

        public ChartOrderDrag(FrameworkElement host, Orientation orientation, Action<int, int> move)
        {
            _orientation = orientation;
            _move = move;
            host.PreviewMouseLeftButtonDown += (s, e) => _pressed = null;
            host.PreviewMouseLeftButtonUp += (s, e) => _pressed = null;
            host.PreviewMouseMove += StartDrag;
        }

        void StartDrag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) _pressed = null;
            if (_pressed == null) return;
            var distance = e.GetPosition(_pressed) - _down;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var source = _pressed;
            _pressed = null;
            _from = _pressedIndex;
            e.Handled = true;
            try
            {
                Mouse.Capture(null);
                DragDrop.DoDragDrop(source, new DataObject("SpaceTide.ChartOrder", ""), DragDropEffects.Move);
            }
            finally { ClearMark(); _from = -1; }
        }

        public void Attach(FrameworkElement item, int index)
        {
            item.AllowDrop = true;
            item.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _pressed = item;
                _pressedIndex = index;
                _down = e.GetPosition(item);
            };
            item.DragOver += (s, e) =>
            {
                e.Handled = true;
                e.Effects = _from >= 0 ? DragDropEffects.Move : DragDropEffects.None;
                if (_from < 0) return;
                bool after = After(item, e);
                if (_mark?.AdornedElement == item && _mark.After == after) return;
                ClearMark();
                _layer = AdornerLayer.GetAdornerLayer(item);
                if (_layer != null)
                {
                    _mark = new GapMark(item, _orientation, after);
                    _layer.Add(_mark);
                }
                if (_orientation == Orientation.Vertical) item.BringIntoView();
            };
            item.DragLeave += (s, e) => { if (_mark?.AdornedElement == item) ClearMark(); };
            item.Drop += (s, e) =>
            {
                e.Handled = true;
                if (_from >= 0) _move(_from, index + (After(item, e) ? 1 : 0));
            };
        }

        bool After(FrameworkElement item, DragEventArgs e) => _orientation == Orientation.Horizontal
            ? e.GetPosition(item).X >= item.ActualWidth / 2 : e.GetPosition(item).Y >= item.ActualHeight / 2;

        void ClearMark()
        {
            if (_mark != null) _layer.Remove(_mark);
            _mark = null;
        }

        sealed class GapMark : Adorner
        {
            readonly Orientation _orientation;
            public readonly bool After;
            public GapMark(UIElement item, Orientation orientation, bool after) : base(item)
            {
                _orientation = orientation;
                After = after;
                IsHitTestVisible = false;
            }

            protected override void OnRender(DrawingContext dc)
            {
                var size = AdornedElement.RenderSize;
                var mark = _orientation == Orientation.Horizontal
                    ? new Rect(After ? Math.Max(0, size.Width - 2) : 0, 0, 2, size.Height)
                    : new Rect(0, After ? Math.Max(0, size.Height - 2) : 0, size.Width, 2);
                dc.DrawRectangle(V.Res("Accent"), null, mark);
            }
        }
    }
}
