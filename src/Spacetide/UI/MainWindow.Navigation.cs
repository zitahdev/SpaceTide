using System.Collections.Generic;
using System.Windows;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        readonly List<string> _previousPanes = new List<string>();

        void RememberPane(string key)
        {
            if (_previousPanes.Count == 64) _previousPanes.RemoveAt(0);
            _previousPanes.Add(key);
        }

        (BrowseScope Scope, int Parent, int Previous, bool Shared) FolderNavigation()
        {
            var state = AppState.I;
            var tree = state.Tree;
            if (tree == null) return (null, -1, -1, false);
            var view = ViewHost.Content;
            var scope = view switch
            {
                SearchView search => search.LocationScope,
                LargestFilesView files => files.LocationScope,
                FileTypesView types => types.LocationScope,
                _ => null
            };
            if (scope == null && !(view is ExploreView or GrowthView or HomeView))
                return (null, -1, -1, false);

            int folder = scope?.Resolve(tree) ?? state.Folder;
            if (scope?.UsesOwnFolder != true)
                return (scope, folder < 0 || folder == state.ExploreRoot ? -1 : tree.Parent[folder], -1, true);

            int parent = folder == state.ExploreRoot || folder == tree.Root ? -1 : tree.Parent[folder];
            return (scope, parent, scope.Previous(tree), false);
        }

        internal void UpdateNavigation()
        {
            var state = AppState.I;
            var folder = FolderNavigation();
            var live = ViewHost.Content as LiveScanView;
            bool folderBack = live?.CanGoBack ?? (folder.Previous >= 0 || folder.Shared && state.CanGoBack);
            BackBtn.IsEnabled = folderBack || _previousPanes.Count > 0;
            BackBtn.ToolTip = folderBack ? Words.Get("Back to the previous folder (Alt+Left)") : Words.Get("Back to the previous pane (Alt+Left)");
            UpBtn.IsEnabled = live?.CanGoUp ?? folder.Parent >= 0;

            RefreshBtn.IsEnabled = state.Tree != null || state.IsScanning;
        }

        void Back_Click(object sender, RoutedEventArgs e) => NavigateBack();

        /// <summary>The mouse's back button does what Back and Alt+Left do, as in File Explorer and web browsers.</summary>
        protected override void OnPreviewMouseDown(System.Windows.Input.MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (e.ChangedButton != System.Windows.Input.MouseButton.XButton1 || !BackBtn.IsEnabled || BusyOverlay.IsVisible) return;
            NavigateBack();
            e.Handled = true;
        }

        void NavigateBack()
        {
            var state = AppState.I;
            var folder = FolderNavigation();
            if (ViewHost.Content is LiveScanView live && live.CanGoBack) live.Back();
            else if (folder.Previous >= 0) folder.Scope.GoBack(state.Tree, folder.Previous);
            else if (folder.Shared && state.CanGoBack) state.GoBack();
            else if (_previousPanes.Count > 0)
            {
                int last = _previousPanes.Count - 1;
                string pane = _previousPanes[last];
                _previousPanes.RemoveAt(last);
                ShowView(pane, rememberPane: false);
                return;
            }
            if (folder.Scope != null) ((IActivatable)ViewHost.Content).Activated();
            UpdateNavigation();
        }

        void Up_Click(object sender, RoutedEventArgs e) => NavigateUp();

        void NavigateUp()
        {
            if (ViewHost.Content is LiveScanView live)
            {
                live.GoUp();
                return;
            }
            var folder = FolderNavigation();
            if (folder.Parent < 0) return;
            if (!folder.Shared) ((IFolderTarget)ViewHost.Content).SetFolder(folder.Parent);
            else
            {
                var state = AppState.I;
                state.GoUp();
                state.Select(state.Folder);
                if (folder.Scope != null) ((IActivatable)ViewHost.Content).Activated();
            }
        }

        void Refresh_Click(object sender, RoutedEventArgs e) => Rescan();
    }
}
