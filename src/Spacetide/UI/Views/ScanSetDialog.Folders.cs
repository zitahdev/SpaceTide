using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    sealed partial class ScanSetDialog
    {
        // Let the list use the remaining height instead of stacking a scrolling list inside
        // another scroller. Only a tall bank of drive controls needs its own scrollbar.
        sealed class SelectionArea : DockPanel
        {
            internal readonly ScrollViewer Controls = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };

            internal SelectionArea()
            {
                SetDock(Controls, Dock.Top);
                Children.Add(Controls);
            }

            protected override Size MeasureOverride(Size constraint)
            {
                bool hasRows = Children.Count > 1 && Children[1].Visibility == Visibility.Visible;
                Controls.MaxHeight = hasRows ? Math.Max(60, constraint.Height - 80) : double.PositiveInfinity;
                return base.MeasureOverride(constraint);
            }
        }

        static Style _selectedFoldersStyle;
        internal static Style SelectedItemsStyle => _selectedFoldersStyle ??=
            (Style)Application.LoadComponent(new Uri("/SpaceTide;component/UI/Views/SelectedFolders.xaml", UriKind.Relative));
        ItemsControl _folderList;
        ObservableCollection<FolderItem> _folders;

        sealed class FolderItem : INotifyPropertyChanged
        {
            readonly ScanSetDialog _dialog;
            public string Path { get; }
            public string Name { get; }
            public string Parent { get; }
            public bool IsFile => false;
            public string IncludedIn => _dialog._included.TryGetValue(Path, out string parent) ? parent : null;
            public event PropertyChangedEventHandler PropertyChanged;

            public void RefreshIncludedIn() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IncludedIn)));

            public FolderItem(string path, ScanSetDialog dialog)
            {
                _dialog = dialog;
                Path = path;
                Name = ScanSet.ShortName(path);
                int slash = path.TrimEnd('\\').LastIndexOf('\\');
                if (slash > 0) Parent = path.Substring(0, slash == 2 && path[1] == ':' ? 3 : slash);
            }
        }

        void BrowsePaths()
        {
            var picked = FolderPicker.PickMany(_w, Words.Get("Choose folders"), Words.Get("Select folders"));
            int before = _chosen.Count;
            var have = new HashSet<string>(_chosen, StringComparer.OrdinalIgnoreCase);
            foreach (string p in picked)
            {
                string n;
                try { n = Core.Scanning.ScanEngine.NormalizePath(p); } catch { continue; }
                _initialMode = false;
                if (have.Add(n)) _chosen.Add(n);
            }
            if (_chosen.Count != before) Rebuild();
        }

        void RefreshFolders()
        {
            if (_use != LocationUse.Drives && (_folderList != null || _chosen.Count != 0))
            {
                var paths = _chosen.Where(p => !ScanSet.IsDriveRoot(p) ||
                    !_drives.Any(d => string.Equals(p, d.Root, StringComparison.OrdinalIgnoreCase)));
                _folders = new ObservableCollection<FolderItem>(paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new FolderItem(p, this)));
                if (_folders.Count != 0) _folderList ??= CreateFolderList();
                if (_folderList != null) _folderList.ItemsSource = _folders;
            }
            ShowSelection();
        }

        ItemsControl CreateFolderList()
        {
            var list = new ItemsControl { Style = SelectedItemsStyle };
            list.ContextMenu = new ContextMenu();
            list.ContextMenuOpening += (s, e) =>
            {
                if (!(e.OriginalSource is FrameworkElement { DataContext: FolderItem row })) { e.Handled = true; return; }
                var menu = new ContextMenu();
                PathCopy.AddIgnore(menu, () => new[] { row.Path }, () =>
                {
                    _chosen.Remove(row.Path);
                    _folders.Remove(row);
                    ShowSelection();
                });
                list.ContextMenu = menu;
            };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(RemoveFolder));
            list.PreviewMouseWheel += FolderListWheel;
            _area.Children.Add(list);
            return list;
        }

        void RemoveFolder(object sender, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is Button button) || !(button.DataContext is FolderItem row)) return;
            int index = _folders.IndexOf(row);
            _chosen.Remove(row.Path);
            _folders.RemoveAt(index);
            ShowSelection();
            _folderList.UpdateLayout();
            int next = Math.Min(index, _folderList.Items.Count - 1);
            if (next < 0 || !(_folderList.ItemContainerGenerator.ContainerFromIndex(next) is UIElement container)
                || !container.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) _typed.Focus();
        }

        void FolderListWheel(object sender, MouseWheelEventArgs e)
        {
            if (!(_folderList.Template?.FindName("FolderScroll", _folderList) is ScrollViewer scroll)) return;
            if (e.Delta > 0 ? scroll.VerticalOffset > 0 : scroll.VerticalOffset < scroll.ScrollableHeight) return;
            // On a small screen, continue scrolling the rest of the dialog at either end of the list.
            e.Handled = true;
            _area.Controls.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = Mouse.MouseWheelEvent });
        }
    }
}
