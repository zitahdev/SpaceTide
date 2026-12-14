using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Spacetide.Core;
using Spacetide.Core.Programs;

namespace Spacetide.UI
{
    /// <summary>
    /// After an uninstaller is started, watches for the app's registry entry or folder to disappear (many
    /// uninstallers relaunch themselves and exit at once, so the process is not a reliable signal), then updates
    /// the scan and tells the user what was freed or what was left behind.  It never deletes anything itself.
    /// </summary>
    public static class UninstallWatcher
    {
        /// <summary>Apps whose uninstaller SpaceTide started and is watching (by <see cref="InstalledApp.Key"/>).</summary>
        static readonly HashSet<string> Watching = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// An app that left Windows' list without SpaceTide starting its uninstaller (Steam, Windows' Settings, its own
        /// uninstaller).  Only what the scan shows matters here: when the app's folder is in the scan and is gone, the
        /// scan is updated at once; while the folder is still there (many uninstallers delete files after removing their
        /// entry), it is watched as after an uninstall started here.
        /// </summary>
        public static void Noticed(InstalledApp app)
        {
            if (Watching.Contains(app.Key)) return;   // started here: Watch reports it
            var t = AppState.I.Tree;
            string folder = app.Folder.Length > 0 ? app.Folder : app.OwnFolder;
            if (t == null || folder.Length == 0) return;
            int node = t.FindByPath(folder);
            if (app.UninstallInLauncher || app.SharesFolder)
            {
                // The catalog confirms removal even if saves remain. Remeasure the shared archives as well.
                if (node >= 0 || t.FindByPath(app.InstallLocation) >= 0)
                    (Application.Current?.MainWindow as MainWindow)?.RefreshAfterFileChanges();
                return;
            }
            if (node < 0 || node == t.Root || !t.IsDir(node) || !t.IsAlive(node)) return;   // not in this scan: nothing on screen changes
            app.Node = node;
            if (Directory.Exists(folder))
            {
                Watch(app);
                return;
            }
            long size = t.Alloc[node];
            t.Remove(node);
            AppState.I.NotifyDataChanged();
            (Application.Current?.MainWindow as MainWindow)?.Toast($"{app.Name} was uninstalled - about {Format.Bytes(size)} freed");
        }

        public static void Watch(InstalledApp app)
        {
            // AppListWatcher watches the launcher manifests and Windows entries. Only their disappearance proves
            // which game was removed when two installations share files or the launcher keeps the game folder.
            if (app.UninstallInLauncher || app.SharesFolder) return;
            var shown = AppState.I.Tree;
            string folder = app.Folder.Length > 0 ? app.Folder : app.InstallLocation;
            // by its folder: the app's own number may be of a scan measured for the Apps page alone, where the same
            // number in the scan on show is some other folder
            int node = shown == null ? -1 : shown.FindByPath(folder);
            long size = node >= 0 ? shown.Alloc[node] : app.EstimatedBytes;
            // Only a weak hold on the scan: the watch can run for half an hour, and a scan replaced in that time (or let
            // go when the window closes to the notification area) must not be kept in memory by it - a whole drive's
            // is hundreds of megabytes.
            var tree = shown == null ? null : new WeakReference<FileTree>(shown);
            // only watch for things that exist now, so a stale InstallLocation or registry path can't fake a result
            bool watchFolder = !string.IsNullOrEmpty(folder) && Directory.Exists(folder);
            bool watchReg = !string.IsNullOrEmpty(app.RegistryPath) && RegistryEntryExists(app.RegistryPath);
            if (!watchFolder && !watchReg) return;
            string key = app.Key;
            if (!Watching.Add(key)) return;
            var started = DateTime.Now;
            DateTime? regGoneAt = null;
            bool reportedLeftover = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            void Done()
            {
                timer.Stop();
                Watching.Remove(key);
            }
            timer.Tick += (s, e) =>
            {
                var main = Application.Current?.MainWindow as MainWindow;
                if (main != null && main.IsBusy) return; // a scan or refresh is replacing the tree: look again on the next tick
                bool regGone = watchReg && !RegistryEntryExists(app.RegistryPath);
                bool folderGone = watchFolder && !Directory.Exists(folder);
                bool timedOut = (DateTime.Now - started).TotalMinutes > 30;
                if (folderGone)
                {
                    // the folder is what frees the space: update the scan and report it
                    Done();
                    // the scan may have been refreshed since the uninstaller started: find the folder in the scan shown now
                    var t = AppState.I.Tree;
                    int now = t == null ? -1 : tree != null && tree.TryGetTarget(out var was) && ReferenceEquals(t, was) ? node : t.FindByPath(folder);
                    if (t != null && now >= 0 && now < t.Count && now != t.Root && t.IsDir(now) && t.IsAlive(now))
                    {
                        t.Remove(now);
                        AppState.I.NotifyDataChanged();
                    }
                    string freed = size > 0 ? $" - about {Format.Bytes(size)} freed" : "";
                    main?.Toast(watchReg && !regGone ? $"{app.Name}'s folder was removed{freed}" : $"{app.Name} was uninstalled{freed}");
                    AppState.I.LoadAppsAsync();
                    return;
                }
                if (regGone)
                {
                    if (regGoneAt == null)
                    {
                        regGoneAt = DateTime.Now;
                        AppState.I.LoadAppsAsync();
                    }
                    if (!watchFolder)
                    {
                        Done();
                        main?.Toast($"{app.Name} was uninstalled");
                        return;
                    }
                    // Some uninstallers remove their registry entry first and delete files for minutes afterwards, so
                    // keep watching the folder; after a while, tell the user once that files are still there.
                    if (!reportedLeftover && (DateTime.Now - regGoneAt.Value).TotalMinutes >= 2)
                    {
                        reportedLeftover = true;
                        main?.Toast($"{app.Name} was uninstalled. Its folder still exists. Press F5 to see what remains.");
                    }
                }
                if (timedOut) Done(); // still running, abandoned, or files left behind: stop quietly
            };
            timer.Start();
        }

        static bool RegistryEntryExists(string path)
        {
            try
            {
                int slash = path.IndexOf('\\');
                if (slash < 0) return true;
                string hive = path.Substring(0, slash), sub = path.Substring(slash + 1);
                var h = hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                using (var root = RegistryKey.OpenBaseKey(h, RegistryView.Registry64))
                using (var k = root.OpenSubKey(sub))
                    return k != null;
            }
            catch { return true; } // when unsure, keep watching rather than report a false result
        }
    }
}
