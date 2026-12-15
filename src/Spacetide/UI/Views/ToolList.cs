using System;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// What the pages that do something with a list of picked files and folders (Rename, Copy / Move, Delete) say and
    /// do alike, kept in one place so that they stay alike: what a batch is called, and how rows leave the list -
    /// "Remove from list" on a right-click, and Del.  Neither changes anything on the disk.  The list itself that
    /// Copy / Move and Delete show is <see cref="Controls.QueueList"/>; the buttons and the hint they share with
    /// Rename are the styles AddItems, ClearList, ListedNames and DropHint.
    /// </summary>
    static class ToolList
    {
        /// <summary>"1 file", "3 folders", "5 items": what the action button and the questions call a batch.</summary>
        public static string Items(long count, long folders) => folders == 0 ? Count(count, "file", "files") :
            folders == count ? Count(count, "folder", "folders") : Count(count, "item", "items");

        public static string Count(long count, string one, string many) => $"{count:N0} {Words.Get(count == 1 ? one : many)}";

        /// <summary>The menu item that takes the rows picked off the list.</summary>
        public static MenuItem RemoveItem(Action remove)
        {
            var icon = new Path { Data = Visuals.Icon("IcClose"), Width = 14, Height = 14, Stretch = Stretch.Uniform };
            icon.SetResourceReference(Shape.FillProperty, "Text2");   // (the menu may outlive a change of theme)
            var item = new MenuItem { Header = Words.Get("Remove from list"), InputGestureText = "Del", Icon = icon };
            item.Click += (s, e) => remove();
            return item;
        }

        /// <summary>A right-click on a row that is not picked picks it alone first, as File Explorer does.  False on
        /// no row (the headers, the empty space below): no menu then.</summary>
        public static bool PickRowAt(ListBox list, ContextMenuEventArgs e)
        {
            if (!list.IsEnabled) return false;
            if (e.CursorLeft < 0 && e.CursorTop < 0 && list.SelectedItem != null && e.OriginalSource == list) return true;
            var row = e.OriginalSource is System.Windows.DependencyObject hit ? ItemsControl.ContainerFromElement(list, hit) as ListBoxItem : null;
            if (row == null) return false;
            if (!row.IsSelected)
            {
                list.UnselectAll();
                row.IsSelected = true;
            }
            return true;
        }

        /// <summary>Del takes the rows picked off the list, as the menu item does.</summary>
        public static void RemoveOnDel(ListView list, Action remove) => list.KeyDown += (s, e) =>
        {
            if (e.Key != Key.Delete) return;
            remove();
            e.Handled = true;
        };
    }
}
