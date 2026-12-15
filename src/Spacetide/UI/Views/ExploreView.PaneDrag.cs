using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        Point _gripStart;
        ChartPosition _dropEdge;
        bool _arranging;
        MovePreview _paneDrag;

        void UpdateArrangement()
        {
            bool page = _arranging && _room == ChartRoom.Page && Settings.Current.ExploreChartVisible;
            TreeGrip.Visibility = ChartGrip.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
            Place(TreeGrip, Grid.GetColumn(ListCard), Grid.GetRow(ListCard), Grid.GetColumnSpan(ListCard), Grid.GetRowSpan(ListCard));
            Place(ChartGrip, Grid.GetColumn(ChartCard), Grid.GetRow(ChartCard), Grid.GetColumnSpan(ChartCard), Grid.GetRowSpan(ChartCard));
            if (!page) StopPanePreview();
            ChartGrip.Tag = _panels.Count > 0 ? Words.Get("All charts") : "Chart";
            _chartMoves?.Show(_arranging && _room != ChartRoom.Screen);
        }

        void ResetLayout()
        {
            var settings = Settings.Current;
            settings.ExploreChartPosition = Settings.DefaultChartPosition;
            settings.ExploreTreeWidth = 55;
            settings.TreemapHeightPercent = 50;
            foreach (string key in settings.SectionLayouts.Keys.Where(k => k.StartsWith("Charts.")).ToArray())
                settings.SectionLayouts.Remove(key);
            ApplyPaneLayout();
            ArrangePanels();
        }

        void PaneGrip_Started(object sender, DragStartedEventArgs e)
        {
            StopPanePreview();
            var grip = (SectionHandle)sender;
            _gripStart = grip.TranslatePoint(new Point(e.HorizontalOffset, e.VerticalOffset), Body);
            grip.Focus();
            _chartMoves?.HideHandles();
            _paneDrag = new MovePreview(Body, grip == TreeGrip ? ListCard : ChartCard, (string)grip.Tag,
                new[] { true, true, true, true }, DockPreview, DockGuides);
        }

        void StopPanePreview()
        {
            _paneDrag?.Close();
            _paneDrag = null;
        }

        void PaneGrip_KeyDown(object sender, KeyEventArgs e)
        {
            if (((Thumb)sender).IsDragging) return;
            switch (e.Key)
            {
                case Key.Left: DockPane(sender, ChartPosition.Left); break;
                case Key.Right: DockPane(sender, ChartPosition.Right); break;
                case Key.Up: DockPane(sender, ChartPosition.Top); break;
                case Key.Down: DockPane(sender, ChartPosition.Bottom); break;
                default: return;
            }
            e.Handled = true;
        }

        void PaneGrip_Moved(object sender, DragDeltaEventArgs e)
        {
            if (_paneDrag == null || _room != ChartRoom.Page) return;
            var grip = (SectionHandle)sender;
            var pointer = new Point(_gripStart.X + e.HorizontalChange, _gripStart.Y + e.VerticalChange);
            var bounds = new Rect(Body.RenderSize);
            if (!MovePreview.Moved(e) || bounds.Width <= 0 || bounds.Height <= 0 || !_paneDrag.TrySnapToPane(ref pointer))
            {
                _paneDrag.Select(-1, pointer);
                return;
            }

            // Each edge owns the outer 30% of its axis. Where two overlap, use the closer
            // edge in screen units so a wide layout doesn't favour the left and right sides.
            double horizontal = Math.Min(pointer.X, bounds.Width - pointer.X);
            double vertical = Math.Min(pointer.Y, bounds.Height - pointer.Y);
            bool side = horizontal <= bounds.Width * .30, end = vertical <= bounds.Height * .30;
            var guide = _paneDrag.GuideAt(pointer);
            if (guide == null && !side && !end)
            {
                _paneDrag.Select(-1, pointer);
                return;
            }
            var edge = guide ?? (side && (!end || horizontal < vertical)
                ? (pointer.X < bounds.Width / 2 ? ChartPosition.Left : ChartPosition.Right)
                : (pointer.Y < bounds.Height / 2 ? ChartPosition.Top : ChartPosition.Bottom));
            if (edge == _dropEdge && DockPreview.IsVisible) return;
            _dropEdge = edge;
            var chart = grip == ChartGrip ? _dropEdge : Opposite(_dropEdge);
            var current = Settings.Current.ExploreChartPosition;
            string hint = chart == current ? Words.Get("Already on this side") : chart == Opposite(current)
                ? $"Release to swap {TreeGrip.Tag} and {ChartGrip.Tag}" : $"Release to place {grip.Tag} at the {_dropEdge.ToString().ToLowerInvariant()}";
            if (!_paneDrag.Select((int)_dropEdge, pointer, _dropEdge, hint)) return;

            // Project the saved proportions and minimums for the destination orientation.
            bool stacked = chart == ChartPosition.Top || chart == ChartPosition.Bottom;
            double gap = (double)FindResource("Divider.explore");
            double room = Math.Max(0, (stacked ? bounds.Height : bounds.Width) - gap);
            var (treeMin, chartMin) = PaneMinimums(room, stacked);
            double share = stacked ? Settings.Current.TreemapHeightPercent : 100 - Settings.Current.ExploreTreeWidth;
            double chartSize = Math.Max(chartMin, Math.Min(room - treeMin, Math.Round(room * share / 100)));
            bool first = chart == ChartPosition.Left || chart == ChartPosition.Top;
            Rect Slot(double offset, double length) => stacked ? new Rect(0, offset, bounds.Width, length) : new Rect(offset, 0, length, bounds.Height);
            var chartBox = Slot(first ? 0 : room - chartSize + gap, chartSize);
            var treeBox = Slot(first ? chartSize + gap : 0, room - chartSize);
            _paneDrag.Cover(bounds);
            _paneDrag.Place(ChartCard, (string)ChartGrip.Tag, chartBox, grip == ChartGrip, chart);
            _paneDrag.Place(ListCard, (string)TreeGrip.Tag, treeBox, grip == TreeGrip, Opposite(chart));
        }

        static ChartPosition Opposite(ChartPosition edge) => (ChartPosition)(((int)edge + 2) % 4);

        void PaneGrip_Ended(object sender, DragCompletedEventArgs e)
        {
            bool drop = !e.Canceled && DockPreview.IsVisible && _room == ChartRoom.Page && Body.IsVisible;
            StopPanePreview();
            if (drop) DockPane(sender, _dropEdge);
            else UpdateArrangement();
        }

        void DockPane(object sender, ChartPosition position)
        {
            SetChartPosition(sender == TreeGrip ? Opposite(position) : position);
        }
    }
}
