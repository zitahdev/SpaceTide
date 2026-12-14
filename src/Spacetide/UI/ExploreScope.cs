using System;
using System.Diagnostics;
using Spacetide.Core;
using Spacetide.Core.Programs;

namespace Spacetide.UI
{
    /// <summary>
    /// The scan as Explore shows it: <see cref="AppState"/>'s, through Explore's filters when any are on.  The view has
    /// the scan's entries under the same numbers, so the folder, the selection and navigation are AppState's own;
    /// only a folder or item the filters hide is shown as the nearest one above it that they leave.  The view is made
    /// again (on all cores) when the scan, its measure or the filters change, and kept in the same object while the scan
    /// is the same, so Explore keeps its open folders.  A scan still running is shown whole.
    /// </summary>
    internal sealed class ExploreScope
    {
        public static readonly ExploreScope I = new ExploreScope();
        static AppState A => AppState.I;

        FileTree _source, _view;
        int _sourceVersion;
        SizeMetric _metric;
        int _recentDays;
        string _key;
        bool _filtered;

        public event Action TreeChanged, FolderChanged, SelectionChanged, DataChanged, AppsChanged;

        ExploreScope()
        {
            A.TreeChanged += () =>
            {
                _filtered = Filtering;
                TreeChanged?.Invoke();
            };
            A.FolderChanged += () => FolderChanged?.Invoke();
            A.SelectionChanged += () => SelectionChanged?.Invoke();
            A.DataChanged += () => DataChanged?.Invoke();
            A.AppsChanged += () => AppsChanged?.Invoke();
        }

        static ItemFilter Rules => Settings.Current.ExploreFilter;

        /// <summary>Diagnostics: how long the last view took to make.</summary>
        public static string LastViewInfo = "";

        public FileTree Tree
        {
            get
            {
                var source = A.Tree;
                if (source == null || source.LiveSession != null || !Rules.Active)
                {
                    if (_view != null) { _view = null; _source = null; }
                    return source;
                }
                string key = Rules.Key;
                if (_view != null && _source == source && _sourceVersion == source.Version && _metric == source.Metric &&
                    _recentDays == source.RecentDays && _key == key) return _view;
                var sw = Stopwatch.StartNew();
                var result = Rules.Evaluate(source);
                long tRules = sw.ElapsedMilliseconds;
                var fresh = source.WithHidden(result.Hide);
                LastViewInfo = $"{source.Count:N0} entries: rules {tRules} ms, view {sw.ElapsedMilliseconds - tRules} ms, {fresh.FilteredFiles:N0} files hidden";
                // the same scan: the same object, so what Explore drew from it follows
                if (_view != null && _source == source) _view.TakeView(fresh);
                else _view = fresh;
                _source = source;
                _sourceVersion = source.Version;
                _metric = source.Metric;
                _recentDays = source.RecentDays;
                _key = key;
                return _view;
            }
        }

        /// <summary>The filters are in force for the scan on screen (not paused, and the scan has finished).</summary>
        public bool Filtering => A.Tree != null && A.Tree.LiveSession == null && Rules.Active;

        /// <summary>
        /// The filters changed: Explore is told as for another scan when it goes from the whole scan to a view or back,
        /// and as for changed sizes while it stays a view.
        /// </summary>
        public void FiltersChanged()
        {
            bool was = _filtered;
            _filtered = Filtering;
            if (was != _filtered || _view == null)
            {
                TreeChanged?.Invoke();
                FolderChanged?.Invoke();
                SelectionChanged?.Invoke();
            }
            else DataChanged?.Invoke();
        }

        /// <summary>The entry itself when the view shows it, else the nearest folder above it that it shows.</summary>
        int Shown(int node)
        {
            var view = _view;
            if (node < 0 || view == null || !Filtering || A.Tree != _source) return node;
            var tree = Tree;
            while (node >= 0 && node != tree.Root && (tree.Flags[node] & NodeFlags.Exists) == 0) node = tree.Parent[node];
            return node < 0 ? tree.Root : node;
        }

        public int Folder => Shown(A.Folder);
        public int Selected => Shown(A.Selected);
        public int ExploreRoot => Shown(A.ExploreRoot);
        public string BrowseTarget => A.BrowseTarget;
        public string FolderTarget => A.FolderTarget;
        public InstalledApps Apps => A.Apps;

        public void Select(int id) => A.Select(id);
        public void Navigate(int folder, bool pushHistory = true) => A.Navigate(folder, pushHistory);
        public void GoUp()
        {
            var tree = Tree;
            int folder = Folder;
            if (tree != null && folder >= 0 && folder != ExploreRoot) A.Navigate(tree.Parent[folder]);
        }
        public void NotifyDataChanged() => A.NotifyDataChanged();
        internal void RequestFolder(int node) => A.RequestFolder(node);
    }
}
