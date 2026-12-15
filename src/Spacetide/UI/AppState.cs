using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Programs;
using Spacetide.Core.Scanning;

namespace Spacetide.UI
{
    public enum ColorMode { Folder, Type, Age }

    /// <summary>Process-wide UI state shared by all views (current scan, folder, selection, installed apps).</summary>
    public sealed class AppState
    {
        public static readonly AppState I = new AppState();

        public FileTree Tree { get; private set; }
        public int Folder { get; private set; } = -1;
        public int ExploreRoot { get; private set; } = -1;
        internal string BrowseTarget => Tree == null ? null : ExploreRoot >= 0 && ExploreRoot != Tree.Root ?
            Tree.GetPath(ExploreRoot) : Tree.Target;
        internal string FolderTarget => Tree == null ? null : Folder >= 0 && Folder != Tree.Root ? Tree.GetPath(Folder) : Tree.Target;
        internal int NavigationVersion { get; private set; }
        internal bool CanGoUpFrom(FileTree tree, int node) => tree != null && node != (tree.Source == Tree ? ExploreScope.I.ExploreRoot : tree.Root);
        public int Selected { get; private set; } = -1;
        public readonly Dictionary<string, FileTree> Trees = new Dictionary<string, FileTree>(StringComparer.OrdinalIgnoreCase);
        readonly Stack<int> _back = new Stack<int>();

        public InstalledApps Apps { get; private set; } = InstalledApps.Empty;
        public Task AppsLoading { get; private set; }

        public event Action TreeChanged;
        public event Action FolderChanged;
        public event Action SelectionChanged;
        public event Action DataChanged;      // sizes changed (deletions, metric switch)
        public event Action AppsChanged;

        public bool IsScanning { get; set; }

        AppListWatcher _appListWatcher;
        readonly object _watcherLock = new object();
        int _appsRead;

        void EnsureAppListWatcher()
        {
            if (Volatile.Read(ref _appListWatcher) != null) return;
            lock (_watcherLock)
            {
                if (_appListWatcher != null) return;
                var w = AppListWatcher.ForInstalledApps();
                w.Changed += () => Application.Current?.Dispatcher.BeginInvoke(new Action(LoadAppsAsync));
                w.Start();
                Volatile.Write(ref _appListWatcher, w);
            }
        }

        /// <summary>
        /// Reads the installed apps (in the background).  The first call also starts watching that list, so an app
        /// installed or uninstalled anywhere - Steam, Windows' Settings, its own uninstaller - is read again without a
        /// restart; one that left the list is handed to <see cref="UninstallWatcher.Noticed"/>, which updates the scan
        /// once its folder is gone.  Call on the UI thread.
        /// </summary>
        public void LoadAppsAsync()
        {
            int read = ++_appsRead;
            AppsLoading = Task.Run(() =>
            {
                EnsureAppListWatcher();
                return InstalledApps.Load();
            }).ContinueWith(t =>
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (read != _appsRead || t.Status != TaskStatus.RanToCompletion) return;   // a newer read is on its way
                    var before = Apps;
                    Apps = t.Result;
                    if (Tree != null) Apps.Attach(Tree);
                    AppsChanged?.Invoke();
                    if (before.All.Count > 0)
                        foreach (var gone in InstalledApps.Gone(before, Apps)) UninstallWatcher.Noticed(gone);
                    // The list that was replaced lets go of the scan.  The very first is the empty one every start begins
                    // with, which lives as long as the app does: a scan opened before the apps were read stayed in
                    // memory through it while the window waited in the notification area.
                    before.Attach(null);
                }));
            });
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Apps described by hand in place of the installed ones, matched to the scan on screen.</summary>
        internal void SetAppsForTest(InstalledApps apps)
        {
            Apps = apps;
            if (Tree != null) Apps.Attach(Tree);
            AppsChanged?.Invoke();
        }
#endif

        /// <summary>Diagnostics: where the time of the last <see cref="SetTree"/> went.</summary>
        public string LastSetTreeInfo = "";

        /// <summary>
        /// Lets go of every scan (the app waits in the notification area and should take little memory); the saved
        /// scan is opened again when the window is shown.
        /// </summary>
        /// <summary>
        /// A copy of a scan kept from earlier in this session (not the one on screen) is out of date, because the scan
        /// was done again without the window: let go of it, so that Overview opens the newer saved one.
        /// </summary>
        public void Forget(string target)
        {
            foreach (var key in Trees.Where(kv => kv.Value != Tree && string.Equals(kv.Value.Target.TrimEnd('\\'), (target ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                                     .Select(kv => kv.Key).ToList())
                Trees.Remove(key);
        }

        public void Release()
        {
            Trees.Clear();
            Apps.Attach(null);
            SetTree(null);
        }

        /// <summary>
        /// Listens to the scan's events and returns what stops it again: a page that is replaced (a theme switch, the
        /// window closed to the notification area) must not stay reachable through these events, with its scan.
        /// </summary>
        public Action Watch(Action onTree = null, Action onData = null, Action onApps = null)
        {
            if (onTree != null) TreeChanged += onTree;
            if (onData != null) DataChanged += onData;
            if (onApps != null) AppsChanged += onApps;
            return () =>
            {
                if (onTree != null) TreeChanged -= onTree;
                if (onData != null) DataChanged -= onData;
                if (onApps != null) AppsChanged -= onApps;
            };
        }

        public void SetTree(FileTree tree, string folder = null, string selection = null, string exploreLocation = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            tree = IgnoredPaths.Current.Apply(tree);
            var previous = Tree;
            string scope = previous != null && ExploreRoot >= 0 && ExploreRoot != previous.Root &&
                tree != null && string.Equals(previous.Target, tree.Target, StringComparison.OrdinalIgnoreCase)
                ? previous.GetPath(ExploreRoot) : null;
            var back = previous != null && tree != null && (previous.FullIndex == tree.FullIndex ||
                previous.LiveSession != null && (tree.LiveSession == previous.LiveSession || tree.Target == previous.Target))
                ? _back.Reverse().Select(previous.GetPath).ToArray() : null;
            Tree = tree;
            _back.Clear();
            if (tree != null)
            {
                // Keep only the most recent set's extra drive indexes, even when Overview remembers several sets.
                if (tree.RefreshDrives != null)
                    foreach (var other in Trees.Values)
                        if (other != tree) other.RefreshDrives = null;
                if (tree.LiveSession == null) Remember(tree);
                if (previous != null && previous != tree) previous.TrimWorkingSet();
                foreach (var other in Trees.Values)
                    if (other != tree) other.TrimWorkingSet();
                // the scan to open with next time: written to the settings once the page is drawn, not before
                string shown = tree.Target;
                if (tree.LiveSession == null && !Settings.Disabled)
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => Settings.Current.NoteShown(shown)), DispatcherPriority.ApplicationIdle);
                Apps.Attach(tree);
                int start = tree.FindByPath(folder ?? tree.RequestedPath);
                Folder = start >= 0 && tree.IsDir(start) ? start : tree.Root;
                int root = tree.FindByPath(exploreLocation ?? scope ?? tree.RequestedPath);
                if (root < 0 && tree.IsSet && tree.Parts.Length == 1 && tree.ChildCount[tree.Root] == 1)
                {
                    root = tree.ChildList[tree.ChildStart[tree.Root]];
                    if (Folder == tree.Root) Folder = root;
                }
                ExploreRoot = root >= 0 && tree.IsAncestorOrSelf(root, Folder) ? root : tree.Root;
                if (back != null)
                    foreach (string path in back)
                    {
                        int n = path == previous.RootPath ? tree.Root : tree.FindByPath(path);
                        if (n >= 0) _back.Push(n);
                    }
            }
            else ExploreRoot = Folder = -1;
            int picked = selection == null || tree == null ? -1 : tree.FindByPath(selection);
            Selected = picked >= 0 ? picked : Folder;
            long tApps = sw.ElapsedMilliseconds;
            TreeChanged?.Invoke();
            long tTree = sw.ElapsedMilliseconds;
            FolderChanged?.Invoke();
            long tFolder = sw.ElapsedMilliseconds;
            SelectionChanged?.Invoke();
            LastSetTreeInfo = $"apps {tApps} ms, tree handlers {tTree - tApps} ms, folder handlers {tFolder - tTree} ms, selection handlers {sw.ElapsedMilliseconds - tFolder} ms";
        }

        internal void ApplyExclusions()
        {
            var rules = IgnoredPaths.Current;
            var tree = Tree;
            foreach (var key in Trees.Keys.ToArray())
                if (Trees[key] != tree) Trees[key] = rules.Apply(Trees[key]);
            if (tree == null) { TreeChanged?.Invoke(); return; }
            string Nearest(int id)
            {
                while (id >= 0 && id != tree.Root && rules.Hides(tree.GetPath(id))) id = tree.Parent[id];
                return id < 0 ? null : tree.GetPath(id);
            }
            SetTree(tree, Nearest(Folder), Nearest(Selected), Nearest(ExploreRoot));
        }

        internal void Remember(FileTree tree)
        {
            tree = IgnoredPaths.Current.Apply(tree);
            Trees[tree.IsSet ? tree.Target : tree.VolumeRoot.Length > 0 ? tree.VolumeRoot : tree.RootPath] = tree;
            if (tree != Tree) tree.TrimWorkingSet();
        }

        internal void RequestFolder(int node)
        {
            var tree = Tree;
            if (tree?.LiveSession == null || node < 0 || !tree.IsDir(node) || tree.Has(node, NodeFlags.Junction)) return;
            tree.LiveSession.FolderRequested?.Invoke(tree.IsSet && node == tree.Root ? null : tree.GetPath(node));
        }

        internal void OpenExploreLocation(int root)
        {
            if (root == Tree.Root && Tree.IsSet && Tree.Parts.Length == 1 && Tree.ChildCount[root] == 1)
                root = Tree.ChildList[Tree.ChildStart[root]];
            RequestFolder(root);
            NavigationVersion++;
            if (ExploreRoot == root && Folder == root && Selected == root && _back.Count == 0) return;
            _back.Clear();
            Folder = Selected = ExploreRoot = root;
            FolderChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        public void Navigate(int folder, bool pushHistory = true)
        {
            if (Tree == null || folder < 0) return;
            if (!Tree.IsDir(folder)) folder = Tree.Parent[folder];
            RequestFolder(folder);
            if (folder < 0 || folder == Folder) return;
            if (ExploreRoot != Tree.Root && !Tree.IsAncestorOrSelf(ExploreRoot, folder))
            {
                ExploreRoot = Tree.Root;
                _back.Clear();
            }
            if (pushHistory && Folder >= 0) _back.Push(Folder);
            NavigationVersion++;
            Folder = folder;
            FolderChanged?.Invoke();
        }

        public bool CanGoBack => _back.Count > 0;

        public void GoBack()
        {
            while (_back.Count > 0)
            {
                int f = _back.Pop();
                if (Tree != null && f < Tree.Count && Tree.IsAlive(f)) { Navigate(f, false); return; }
            }
        }

        public void GoUp()
        {
            if (Tree == null || Folder < 0 || Folder == ExploreRoot) return;
            Navigate(Tree.Parent[Folder]);
        }

        public void Select(int id)
        {
            if (id == Selected) return;
            Selected = id;
            SelectionChanged?.Invoke();
        }

        public void SetMetric(SizeMetric m)
        {
            if (Tree == null || Tree.Metric == m) return;
            Tree.SortChildren(m);
            DataChanged?.Invoke();
        }

        public void NotifyDataChanged()
        {
            if (Tree != null && !Tree.IsAlive(ExploreRoot)) ExploreRoot = Tree.Root;
            bool moved = false;
            if (Tree != null && (Folder < 0 || !Tree.IsAlive(Folder))) { Folder = ExploreRoot; moved = true; }
            if (Tree != null && Selected >= 0 && !Tree.IsAlive(Selected)) Selected = Folder;
            DataChanged?.Invoke();
            // the folder on show went with what was removed: what follows the folder (the charts) is told it is another now
            if (moved) FolderChanged?.Invoke();
        }
    }
}
