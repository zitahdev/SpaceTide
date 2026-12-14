using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Input;

namespace Spacetide.UI
{
    internal static class ButtonMenu
    {
        /// <summary>The clear room between a control and the list or menu it opens (and a menu and its submenu):
        /// flush against its button a menu looked stuck to it.</summary>
        internal const double Gap = 6;

        // A dropdown uses WPF's menu navigation and placement. Its button owns the opening gesture.
        internal static void Open(ContextMenu menu)
        {
            if (menu.PlacementTarget is FrameworkElement owner && owner.ContextMenu == menu)
                ContextMenuService.SetIsEnabled(owner, false);
            // the gap is room inside the menu, above its card and below it, rather than an offset: WPF opens a menu on
            // the other side of its button when there is no room on its own, and the same gap is then there too
            // (the 8 on the right is its shadow's, as the style has it)
            menu.Padding = new Thickness(0, Gap, 8, Gap);
            menu.PreviewMouseDown += IgnoreRightClick;
            menu.PreviewMouseUp += IgnoreRightClick;
            menu.IsOpen = true;
        }

        // WPF dismisses a captured menu before it sends the same mouse press to its owner.
        // Keep that press from opening a fresh menu. Keyboard and subsequent pointer input can reopen it.
        static ButtonBase _dismissingButton;
        internal static void Toggle(ButtonBase button, Func<ContextMenu> build, PlacementMode placement = PlacementMode.Bottom)
        {
            if (button.ContextMenu?.IsOpen == true)
            {
                button.ContextMenu.IsOpen = false;
                return;
            }
            if (_dismissingButton == button) return;
            var menu = build();
            button.ContextMenu = menu;
            menu.PlacementTarget = button;
            menu.Placement = placement;
            // The popup can finish its close animation after the input reaches the button. Observe the
            // outside press while the menu owns mouse capture, including presses handled by MenuBase.
            menu.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent, new MouseButtonEventHandler((s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left || !new Rect(button.RenderSize).Contains(e.GetPosition(button))) return;
                _dismissingButton = button;
                button.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_dismissingButton == button) _dismissingButton = null;
                }), DispatcherPriority.Background);
            }), true);
            Open(menu);
        }

        static void IgnoreRightClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Right) e.Handled = true;
        }
    }
}
