using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Spacetide.UI.Controls
{
    /// <summary>Keep menus in their owning window. WPF can still use the second choice when the
    /// window itself crosses the edge of a monitor.</summary>
    public sealed class MenuPopup : Popup
    {
        public bool Submenu { get; set; }

        public MenuPopup()
        {
            Placement = PlacementMode.Custom;
            CustomPopupPlacementCallback = (size, target, offset) =>
                Positions(Bounds(PlacementTarget), size, target, Submenu);
        }

        protected override void OnOpened(EventArgs e)
        {
            if (Submenu && Child is FrameworkElement body)
            {
                var room = Bounds(PlacementTarget);
                if (!room.IsEmpty)
                    body.MaxHeight = Math.Floor(room.Height / VisualTreeHelper.GetDpi(PlacementTarget).DpiScaleY);
            }
            base.OnOpened(e);
        }

        // Popup placement uses screen pixels, including the scale of the target's ancestors.
        // Submenu rows live in a different HWND, so follow their owning menu back to the page.
        static Rect Bounds(UIElement target)
        {
            if (target == null || PresentationSource.FromVisual(target) == null) return Rect.Empty;
            DependencyObject owner = target;
            while (owner is MenuItem item) owner = ItemsControl.ItemsControlFromItemContainer(item);
            if (owner is ContextMenu menu) owner = menu.PlacementTarget;
            if (owner == null || Window.GetWindow(owner) is not Window window || !window.IsVisible) return Rect.Empty;
            var origin = target.PointToScreen(new Point());
            var bounds = new Rect(window.PointToScreen(new Point()), window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight)));
            bounds.Offset(-origin.X, -origin.Y);
            return bounds;
        }

        static CustomPopupPlacement[] Positions(Rect room, Size size, Size target, bool sideways)
        {
            double along = 0;
            bool after = true;
            if (!room.IsEmpty)
            {
                double start = sideways ? room.Top : room.Left;
                double end = sideways ? room.Bottom - size.Height : room.Right - size.Width;
                along = Math.Max(start, Math.Min(0, end));
                // Open down (right for a submenu) if it fits, otherwise use the larger side.
                after = sideways ? room.Right - target.Width >= Math.Min(size.Width, -room.Left)
                    : room.Bottom - target.Height >= Math.Min(size.Height, -room.Top);
            }
            var axis = sideways ? PopupPrimaryAxis.Vertical : PopupPrimaryAxis.Horizontal;
            var first = sideways ? new Point(target.Width, along) : new Point(along, target.Height);
            var second = sideways ? new Point(-size.Width, along) : new Point(along, -size.Height);
            if (sideways && !room.IsEmpty)
            {
                first.X = Math.Min(first.X, room.Right - size.Width);
                second.X = Math.Max(second.X, room.Left);
            }
            return new[] { new CustomPopupPlacement(after ? first : second, axis),
                new CustomPopupPlacement(after ? second : first, axis) };
        }

        internal static void FromButton(ContextMenu menu)
        {
            var target = menu.PlacementTarget;
            var room = Bounds(target);
            if (room.IsEmpty) return;
            double height = target.PointToScreen(new Point(0, target.RenderSize.Height)).Y - target.PointToScreen(new Point()).Y;
            Place(menu, room, height);
        }

        static void Place(ContextMenu menu, Rect room, double height, Point? pointer = null)
        {
            var dpi = VisualTreeHelper.GetDpi(menu.PlacementTarget);
            double available = Math.Max(0, Math.Max(-room.Top, room.Bottom - height));
            var placement = menu.Placement;
            var rectangle = menu.PlacementRectangle;
            var callback = menu.CustomPopupPlacementCallback;
            double maxHeight = menu.MaxHeight, maxWidth = menu.MaxWidth;
            if (pointer.HasValue) menu.PlacementRectangle = new Rect(pointer.Value, new Size());
            menu.MaxHeight = Math.Min(menu.MaxHeight, Math.Floor(available / dpi.DpiScaleY));
            menu.MaxWidth = Math.Min(menu.MaxWidth, Math.Floor(room.Width / dpi.DpiScaleX));
            menu.CustomPopupPlacementCallback = (size, button, offset) => Positions(room, size, button, false);
            menu.Placement = PlacementMode.Custom;
            menu.Closed += Restore;
            void Restore(object source, RoutedEventArgs args)
            {
                menu.Closed -= Restore;
                menu.Placement = placement;
                menu.CustomPopupPlacementCallback = callback;
                menu.MaxHeight = maxHeight;
                menu.MaxWidth = maxWidth;
                if (pointer.HasValue) menu.PlacementRectangle = rectangle;
            }
        }

        // Keep right-click menus at the click, including lists whose menus are rebuilt on opening.
        // The tray has no window target and keyboard invocation keeps its native focus placement.
        internal static void PointerMenu(object sender, RoutedEventArgs e)
        {
            var menu = (ContextMenu)sender;
            if (menu.Placement != PlacementMode.MousePoint && menu.Placement != PlacementMode.Mouse) return;
            if (menu.PlacementTarget != null) FromPointer(menu, Mouse.GetPosition(menu.PlacementTarget));
        }

        internal static void FromPointer(ContextMenu menu, Point point)
        {
            var target = menu.PlacementTarget;
            var room = Bounds(target);
            if (room.IsEmpty) return;
            var delta = target.PointToScreen(point) - target.PointToScreen(new Point());
            if (!room.Contains((Point)delta)) return;
            room.Offset(-delta.X, -delta.Y);
            Place(menu, room, 0, point);
        }
    }
}
