using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public sealed class FileSelectionList : ListView
    {
        public FileSelectionList()
        {
            SelectionMode = SelectionMode.Extended;
            SetResourceReference(StyleProperty, typeof(ListView));
        }

        internal void ReplaceSelection(IEnumerable items) => SetSelectedItems(items);
    }

    /// <summary>
    /// What the lists of files where several rows can be picked (Search, Largest files) share: the line under the
    /// list that says how to pick several, and the right-click menu for the rows picked - for one file the usual file
    /// menu, for several what can be done to all of them at once (open them in Rename, move or sort, copy the paths,
    /// recycle or delete) - and the keys that remove them, as in File Explorer: Del to the Recycle Bin, Shift+Del for
    /// good.  Renaming itself happens on the Rename page only: here the files are sent there.
    /// </summary>
    static class ListSelection
    {
        public static string ScanSummary(FileTree tree, int folder, bool includeFolders)
        {
            long count = tree.Files[folder] + (includeFolders ? tree.Dirs[folder] : 0);
            string items = includeFolders ? "files and folders" : count == 1 ? "file" : "files";
            return $"{Words.Get("Explore scan")} ({count:N0} {Words.Get(items)}" + (tree.LiveSession == null ? ")" : " so far)");
        }

        internal static void ResultMenu(Button button, Action rename, Action move, Action exportMatches = null)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            bool page = exportMatches == null;
            MenuItem Item(string label, Action open)
            {
                var item = new MenuItem { Header = label };
                item.Click += (s, e) => open();
                menu.Items.Add(item);
                return item;
            }
            Item(page ? Words.Get("Rename files on this page…") : move == null ? Words.Get("Rename matching folders…") : Words.Get("Rename matching files…"), rename);
            if (move != null) Item(page ? Words.Get("Move files on this page…") : Words.Get("Move matching files…"), move);
            if (exportMatches != null)
            {
                menu.Items.Add(new Separator());
                var export = Item(Words.Get("Export current view to CSV…"), exportMatches);
                export.IsEnabled = AppState.I.Tree?.LiveSession == null;
                ToolTipService.SetShowOnDisabled(export, true);
                export.ToolTip = export.IsEnabled ? Words.Get("All results on every page with the current filters applied.") : Words.Get("Wait for the scan to finish.");
            }
            button.ContextMenu = menu;
            ButtonMenu.Open(menu);
        }

        public static void UpdateButtons(int count, Button copy, Button open, Button explore, Button delete)
        {
            copy.Content = count > 1 ? $"Copy {count:N0} paths" : Words.Get("Copy path");
            delete.Content = count > 1 ? $"Delete {count:N0}..." : Words.Get("Delete...");
            open.Visibility = explore.Visibility = count == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        public static void ShowActions(FrameworkElement actions, bool show, bool reserveSpace = true)
        {
            var visibility = show ? Visibility.Visible : reserveSpace ? Visibility.Hidden : Visibility.Collapsed;
            if (actions.Visibility == visibility) return;
            actions.BeginAnimation(UIElement.OpacityProperty, null);
            if (show && Settings.Current.Animations && SystemParameters.ClientAreaAnimation)
                actions.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
            actions.Visibility = visibility;
        }

        public static ListViewItem ItemAt(ListView list, RoutedEventArgs e) =>
            e.OriginalSource is DependencyObject hit ? ItemsControl.ContainerFromElement(list, hit) as ListViewItem : null;

        /// <summary>The line under the list: how to pick several while none is picked, then how many are.</summary>
        public static string Status(int selected, int folders)
        {
            // short: in a small window the line is cut at the end (the tooltip has it whole)
            if (selected == 0) return "Ctrl+A selects this page. Ctrl+click adds items. Shift+click selects a range.";
            string what = selected == 1 ? Words.Get("1 selected") : $"{selected:N0} selected";
            if (folders > 0 && folders < selected) what += $" ({folders:N0} {(folders == 1 ? "folder" : "folders")}, not moved from here)";
            return what + ". Right-click for more. Ctrl+click to add or remove an item.";
        }

        /// <summary>
        /// The right-click menu of <paramref name="list"/>.  A right-click on a row that is not picked picks it alone
        /// first, as File Explorer does; on no row (the headers, the empty space below), no menu.
        /// </summary>
        /// <param name="move">Opens the files picked in Copy / Move.</param>
        public static void Attach(ListView list, MainWindow main, Func<FileTree> displayedTree, Func<List<int>> picked,
                                  Action move, Action afterDelete = null)
        {
            PathCopy.Keys(list, () =>
            {
                var tree = displayedTree();
                return tree != null && tree == AppState.I.Tree ? picked().Select(tree.GetPath) : Enumerable.Empty<string>();
            });
            if (list.ContextMenu == null) list.ContextMenu = new ContextMenu();   // without one, the event does not come
            list.ContextMenuOpening += (s, e) =>
            {
                var t = displayedTree();
                var item = ItemAt(list, e);
                if (t == null || t != AppState.I.Tree || item == null)
                {
                    e.Handled = true;
                    return;
                }
                if (!item.IsSelected)
                {
                    list.SelectedItems.Clear();
                    item.IsSelected = true;
                }
                var nodes = picked();
                if (nodes.Count == 0)
                {
                    e.Handled = true;
                    return;
                }
                int version = t.Version;
                list.ContextMenu = Menu(main, t, nodes, () =>
                {
                    if (displayedTree() == t && t == AppState.I.Tree && t.Version == version && nodes.SequenceEqual(picked())) move();
                    else main.Toast(Words.Get("The selection changed. Select the files again."));
                }, afterDelete);
            };
            list.KeyDown += (s, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Delete) return;
                var t = displayedTree();
                var nodes = picked();
                if (nodes.Count == 0) return;
                if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Shift) Actions.DeletePermanently(main, t, nodes, afterDelete);
                else Actions.Recycle(main, t, nodes, afterDelete);
                e.Handled = true;
            };
        }

        internal static ContextMenu Menu(MainWindow main, FileTree t, List<int> nodes, Action move, Action afterDelete)
        {
            var m = new ContextMenu();
            void Item(string header, string icon, Action a)
            {
                var mi = new MenuItem { Header = header };
                mi.Icon = new System.Windows.Shapes.Path { Data = Visuals.Icon(icon), Width = 14, Height = 14, Stretch = Stretch.Uniform, Fill = Theme.Live("Text2") };
                mi.Click += (s, e) => a();
                m.Items.Add(mi);
            }
            int files = nodes.Count(n => !t.IsDir(n));
            void Rename()
            {
                if (t.Source == AppState.I.Tree && nodes.All(n => t.IsAlive(n))) main.RenameFiles(t, nodes);
                else main.Toast(Words.Get("The scan changed. Select the files again."));
            }
            if (nodes.Count == 1)
            {
                int node = nodes[0];
                string path = t.GetPath(node);
                bool dir = t.IsDir(node);
                Item(Words.Get("Open"), dir ? "IcFolderOpen" : "IcFile", () => ShellOps.Open(path));
                Item(Words.Get("Show in Explore"), "IcPie", () => Actions.ShowInExplore(node));
                Item(Words.Get("Open in File Explorer"), "IcOpenExternal", () => ShellOps.ShowInExplorer(path));
                Item(ShellOps.PowerShellLabel, "IcTerminal", () => ShellOps.OpenPowerShell(dir ? path : FileTree.FolderOf(path)));
                PathCopy.Add(m, main, () => new[] { path });
                m.Items.Add(new Separator());
                Item(Words.Get("Add to Copy / Move…"), "IcCopy", () => main.AddToCopy(t, nodes));
                Item(Words.Get("Add to Delete…"), "IcTrash", () => main.ReviewDeletion(t, nodes));
                if (dir)
                {
                    Item(Words.Get("Open folder in Rename"), "IcLabel", Rename);
                    Item(Words.Get("Open its files in Rename"), "IcLabel", () => main.RenameFolder(path));
                    Item(Words.Get("Sort the files in here..."), "IcFolderOpen", () => OrganizeDialog.ShowFolder(main, path));
                }
                else
                {
                    Item(Words.Get("Open in Rename"), "IcLabel", Rename);
                    Item(Words.Get("Move or sort..."), "IcFolderOpen", move);
                }
                FileStorageMenu.Add(m, main, t, nodes);
                m.Items.Add(new Separator());
                Actions.AddDeleteItems(m, 1, () => Actions.Recycle(main, t, nodes, afterDelete), () => Actions.DeletePermanently(main, t, nodes, afterDelete));
                PermissionsDialog.AddItem(m, main, t, node, path);
                Item(Words.Get("Properties"), "IcInfo", () => ShellOps.ShowProperties(path));
                return m;
            }
            Item(Words.Get("Add to Copy / Move…"), "IcCopy", () => main.AddToCopy(t, nodes));
            Item(Words.Get("Add to Delete…"), "IcTrash", () => main.ReviewDeletion(t, nodes));
            Item($"Open {nodes.Count:N0} items in Rename", "IcLabel", Rename);
            if (files > 0)
            {
                string n = files == 1 ? "1 file" : $"{files:N0} files";
                Item("Move or sort " + n + "...", "IcFolderOpen", move);
                m.Items.Add(new Separator());
            }
            PathCopy.Add(m, main, () => nodes.Select(t.GetPath), $"Copy {nodes.Count:N0} paths");
            FileStorageMenu.Add(m, main, t, nodes);
            Item(Words.Get("Permission report for selected items…"), "IcShield", () => PermissionReportDialog.Show(main, t, nodes.ToArray()));
            m.Items.Add(new Separator());
            Actions.AddDeleteItems(m, nodes.Count, () => Actions.Recycle(main, t, nodes, afterDelete), () => Actions.DeletePermanently(main, t, nodes, afterDelete));
            return m;
        }
    }
}
