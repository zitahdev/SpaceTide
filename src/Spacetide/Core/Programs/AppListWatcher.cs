using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace Spacetide.Core.Programs
{
    /// <summary>
    /// Tells when the list of installed apps may have changed: an app installed or uninstalled anywhere - Windows'
    /// Settings, Steam, an app's own uninstaller.  It watches the registry keys the list is read from (Windows wakes a
    /// waiting thread when anything below them changes) and the files Battle.net and the Epic Games Launcher keep
    /// their lists in.  One install or uninstall writes many values, so changes are gathered until things have been
    /// quiet for a moment, and <see cref="Changed"/> is raised once, on a background thread.
    /// </summary>
    public sealed class AppListWatcher : IDisposable
    {
        public event Action Changed;

        readonly List<(RegistryHive Hive, RegistryView View, string Path)> _keys;
        readonly List<(string Folder, string Filter)> _files;
        readonly int _quietMs;
        readonly ManualResetEvent _stop = new ManualResetEvent(false);
        readonly List<FileSystemWatcher> _fileWatchers = new List<FileSystemWatcher>();
        Timer _quiet;
        Thread _thread;

        public AppListWatcher(IEnumerable<(RegistryHive, RegistryView, string)> keys, IEnumerable<(string, string)> files, int quietMs = 1500)
        {
            _keys = new List<(RegistryHive, RegistryView, string)>(keys);
            _files = new List<(string, string)>(files);
            _quietMs = quietMs;
        }

        /// <summary>Where the installed apps come from (see <see cref="InstalledApps.Load"/>).</summary>
        public static AppListWatcher ForInstalledApps()
        {
            const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            var keys = new List<(RegistryHive, RegistryView, string)>
            {
                (RegistryHive.LocalMachine, RegistryView.Registry64, uninstall),
                (RegistryHive.CurrentUser, RegistryView.Registry64, uninstall),
                (RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"),
            };
            if (Environment.Is64BitOperatingSystem) keys.Add((RegistryHive.LocalMachine, RegistryView.Registry32, uninstall));
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var files = new List<(string, string)>
            {
                (Path.Combine(data, @"Battle.net\Agent"), "product.db"),
                (Path.Combine(data, @"Epic\EpicGamesLauncher\Data\Manifests"), "*.item"),
            };
            return new AppListWatcher(keys, files);
        }

        public void Start()
        {
            if (_thread != null) return;
            _quiet = new Timer(_ => { try { Changed?.Invoke(); } catch { } }, null, Timeout.Infinite, Timeout.Infinite);
            foreach (var (folder, filter) in _files)
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    var w = new FileSystemWatcher(folder, filter) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                    w.Changed += (s, e) => Noticed();
                    w.Created += (s, e) => Noticed();
                    w.Deleted += (s, e) => Noticed();
                    w.Renamed += (s, e) => Noticed();
                    w.EnableRaisingEvents = true;
                    _fileWatchers.Add(w);
                }
                catch { }   // a folder that cannot be watched: that list is read at the next start, as before
            }
            _thread = new Thread(WatchRegistry) { IsBackground = true, Name = "app-list-watcher" };
            _thread.Start();
        }

        /// <summary>Something changed: (re)start the quiet period, after which <see cref="Changed"/> is raised.</summary>
        void Noticed() => _quiet?.Change(_quietMs, Timeout.Infinite);

        /// <summary>
        /// One thread asks Windows to signal an event when anything below each key changes, and waits.  A request is
        /// used up when it fires, so only the key that fired is asked again; doing it all on this one thread also
        /// keeps it working on Windows 7, where a request ends with the thread that made it.
        /// </summary>
        void WatchRegistry()
        {
            var keys = new List<RegistryKey>();
            var events = new List<AutoResetEvent>();
            try
            {
                foreach (var (hive, view, path) in _keys)
                {
                    try
                    {
                        var k = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(path);
                        if (k == null) continue;
                        var e = new AutoResetEvent(false);
                        if (!Ask(k, e)) { k.Dispose(); e.Dispose(); continue; }
                        keys.Add(k);
                        events.Add(e);
                    }
                    catch { }
                }
                var handles = new List<WaitHandle> { _stop };
                handles.AddRange(events);
                var all = handles.ToArray();
                while (true)
                {
                    int i = WaitHandle.WaitAny(all);
                    if (i == 0) return;
                    Noticed();
                    Ask(keys[i - 1], events[i - 1]);
                }
            }
            catch { }   // watching stops; the list is still read again at the next start
            finally
            {
                foreach (var k in keys) k.Dispose();
                foreach (var e in events) e.Dispose();
            }
        }

        static bool Ask(RegistryKey key, AutoResetEvent signal) =>
            Native.RegNotifyChangeKeyValue(key.Handle, true, Native.REG_NOTIFY_CHANGE_NAME | Native.REG_NOTIFY_CHANGE_LAST_SET,
                signal.SafeWaitHandle, true) == 0;

        public void Dispose()
        {
            _stop.Set();
            foreach (var w in _fileWatchers) w.Dispose();
            _fileWatchers.Clear();
            _quiet?.Dispose();
            _quiet = null;
        }
    }
}
