using System;
using System.Collections.Generic;
using System.IO;

namespace Spacetide.Core
{
    /// <summary>Guard rails for user-initiated deletion.</summary>
    public static class Safety
    {
        static readonly HashSet<string> ProtectedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> ProtectedRootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System Volume Information", "$Recycle.Bin", "Recovery", "Boot", "$WinREAgent", "Config.Msi", "Documents and Settings",
            "pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT", "$SysReset", "$Windows.~BT", "$Windows.~WS", "Windows.old",
        };

        public static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        static Safety()
        {
            foreach (Environment.SpecialFolder f in new[]
            {
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
                Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.StartMenu,
                Environment.SpecialFolder.Programs, Environment.SpecialFolder.Startup, Environment.SpecialFolder.Fonts,
            })
            {
                try
                {
                    string p = Environment.GetFolderPath(f);
                    if (!string.IsNullOrEmpty(p)) ProtectedFolders.Add(p.TrimEnd('\\'));
                }
                catch { }
            }
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
            {
                string users = Path.GetDirectoryName(profile);
                if (!string.IsNullOrEmpty(users)) ProtectedFolders.Add(users.TrimEnd('\\'));
                ProtectedFolders.Add(Path.Combine(profile, "Downloads"));
                ProtectedFolders.Add(Path.Combine(profile, "AppData"));
                ProtectedFolders.Add(Path.Combine(profile, "OneDrive"));
            }
            // every account's profile, not only this one's: a copy started with another administrator's name ("Restart
            // as administrator" on a standard account) has that administrator's folders above, and the person's own
            // would otherwise be no better kept than any other folder
            foreach (string other in Profiles())
            {
                ProtectedFolders.Add(other);
                foreach (string sub in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "AppData", "OneDrive" })
                    ProtectedFolders.Add(Path.Combine(other, sub));
            }
            // and each as its drive has it, where a link is on the way to it (Documents moved to another drive and
            // linked back): a scan of that drive finds it under that path
            foreach (string p in new List<string>(ProtectedFolders))
            {
                string real = RealPath(p);
                if (real != null) ProtectedFolders.Add(real.TrimEnd('\\'));
            }
        }

#if TESTS   // the developer copy only: its tests add a made-up profile folder, and take it out again
        internal static HashSet<string> Protected => ProtectedFolders;
#endif

        /// <summary>The profile folder of every account Windows keeps one for on this PC (ProfileList in HKLM).</summary>
        internal static List<string> Profiles()
        {
            var list = new List<string>();
            try
            {
                using (var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,
                           Environment.Is64BitOperatingSystem ? Microsoft.Win32.RegistryView.Registry64 : Microsoft.Win32.RegistryView.Default))
                using (var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                {
                    if (key == null) return list;
                    foreach (string account in key.GetSubKeyNames())
                        try
                        {
                            using (var one = key.OpenSubKey(account))
                                if (one?.GetValue("ProfileImagePath") is string path && path.Trim().Length > 3)
                                    list.Add(Environment.ExpandEnvironmentVariables(path.Trim()).TrimEnd('\\'));
                        }
                        catch { }
                }
            }
            catch { }
            return list;
        }

        // ------------------------------------------------------------------ one place under two paths

        /// <summary>
        /// A file's or folder's path as the drive it is on has it, with every junction, link and "subst" letter on
        /// the way followed.  Null when it is not there or cannot be asked - and for anything not on a drive of this
        /// PC, which is never opened to find out: a network may not answer, and a Linux distro would be started.
        /// </summary>
        internal static string RealPath(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || path.Length < 3 || path[1] != ':' || path[2] != '\\' || Native.GetDriveTypeW(path.Substring(0, 3)) == 4) return null;
                // opened for nothing but its name: a running distro's disk, or a file in use, stays as it is
                using (var h = Native.CreateFileW(@"\\?\" + path, 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    var sb = new System.Text.StringBuilder(1024);
                    uint n = Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                    if (n == 0 || n >= sb.Capacity) return null;
                    string real = sb.ToString();
                    return real.Length > 6 && real.StartsWith(@"\\?\", StringComparison.Ordinal) && real[5] == ':' ? real.Substring(4) : null;
                }
            }
            catch { return null; }
        }

        static readonly Dictionary<string, string> MappedRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static DateTime _mappedRootsAt;

        /// <summary>
        /// Whether a path on a mapped network letter (Z:\Films\a.mkv) is the place Windows names for an open file there:
        /// it names that by the server (\\?\UNC\nas\media\Films\a.mkv), never by the letter, so the two never compared
        /// equal and nothing on a mapped drive could be deleted.  The letter's own place is asked of the network here,
        /// once a minute at most - a file on that drive is open at this point, so it does answer.
        /// </summary>
        internal static bool IsOnMappedDrive(string path, string final)
        {
            try
            {
                if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || Native.GetDriveTypeW(path.Substring(0, 3)) != 4) return false;
                string letter = path.Substring(0, 3), root;
                lock (MappedRoots)
                {
                    if ((DateTime.UtcNow - _mappedRootsAt).Duration().TotalSeconds > 60)
                    {
                        MappedRoots.Clear();
                        _mappedRootsAt = DateTime.UtcNow;
                    }
                    if (!MappedRoots.TryGetValue(letter, out root))
                    {
                        using (var h = Native.CreateFileW(@"\\?\" + letter, 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                        {
                            var sb = new System.Text.StringBuilder(1024);
                            uint n = h.IsInvalid ? 0 : Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                            root = n == 0 || n >= sb.Capacity ? null : sb.ToString().TrimEnd('\\');
                        }
                        MappedRoots[letter] = root;
                    }
                }
                return root != null && string.Equals(final, root + path.Substring(2), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static readonly Dictionary<string, string> RealStarts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static DateTime _realStartsAt;

        /// <summary>
        /// A scanned item's path as its drive has it, when the scan was started through a link or a "subst" letter -
        /// every path in such a scan begins with that way in, and what is on record (a distro's disk, a profile
        /// folder) is known by the other.  Null when the scan's own paths are the drive's.  (Nothing below where a
        /// scan starts is reached through a link: scans do not follow them.)
        /// </summary>
        internal static string RealOf(FileTree t, int id, string path)
        {
            string start = t.RootPath;
            if (t.IsSet)
            {
                // a scan of several places: the one this is in
                int top = id;
                while (top >= 0 && t.Parent[top] != t.Root) top = t.Parent[top];
                if (top < 0) return null;
                start = t.GetPath(top);
            }
            start = start.TrimEnd('\\');
            if (start.Length < 2 || path.Length < start.Length) return null;
            string real;
            lock (RealStarts)
            {
                // asked once a minute at most: the check before a delete asks for every item picked
                if ((DateTime.UtcNow - _realStartsAt).Duration().TotalSeconds > 60)
                {
                    RealStarts.Clear();
                    _realStartsAt = DateTime.UtcNow;
                }
                if (!RealStarts.TryGetValue(start, out real))
                {
                    real = RealPath(start.Length == 2 ? start + "\\" : start)?.TrimEnd('\\');
                    if (string.Equals(real, start, StringComparison.OrdinalIgnoreCase)) real = null;
                    RealStarts[start] = real;
                }
            }
            return real == null ? null : real + path.Substring(start.Length);
        }

        /// <summary>Whether a file or folder lies somewhere inside a folder (the folder itself does not).  Nothing is
        /// made to find out: the check before a delete asks it for every item picked.</summary>
        internal static bool Holds(string folder, string inside)
        {
            int n = folder.Length;
            while (n > 0 && folder[n - 1] == '\\') n--;
            return n > 0 && inside.Length > n && inside[n] == '\\' && string.Compare(inside, 0, folder, 0, n, StringComparison.OrdinalIgnoreCase) == 0;
        }

        // ------------------------------------------------------------------ renaming and moving (Organize)

        /// <summary>The places the organize tools never touch, and why (made once, when the class is first used).</summary>
        static readonly List<(string Folder, string Why)> OrganizeNever = MakeOrganizeNever();

        static List<(string Folder, string Why)> MakeOrganizeNever()
        {
            var list = new List<(string Folder, string Why)>();
            void Never(string path, string why)
            {
                if (!string.IsNullOrEmpty(path)) list.Add((path.TrimEnd('\\'), why));
            }
            string Of(Environment.SpecialFolder f)
            {
                try { return Environment.GetFolderPath(f); }
                catch { return null; }
            }
            const string programs = "inside Program Files: programs expect their files where they put them";
            const string appData = "inside AppData, where programs keep their settings and data";
            Never(Of(Environment.SpecialFolder.ProgramFiles), programs);
            Never(Of(Environment.SpecialFolder.ProgramFilesX86), programs);
            Never(Of(Environment.SpecialFolder.CommonApplicationData), "inside ProgramData, where programs keep their data");
            Never(Of(Environment.SpecialFolder.ApplicationData), appData);
            Never(Of(Environment.SpecialFolder.LocalApplicationData), appData);
            string profile = Of(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile)) Never(Path.Combine(profile, "AppData"), appData);
            return list;
        }

        /// <summary>
        /// Why a file may not be moved by the organize tools, or a folder not be moved into (null: allowed).
        /// Unlike deleting, a whole place is out of bounds - Windows, Program Files, ProgramData, AppData and the folder
        /// of every installed app and game - because programs expect their files to stay where they put them.  The
        /// user's own folders (Downloads, Desktop, Documents...) are what the tools are for.
        /// </summary>
        public static string CannotOrganize(string path, IEnumerable<(string Folder, string Name)> appFolders = null)
        {
            string reason = CannotRenameFile(path);
            if (reason != null) return reason;
            foreach (var (folder, why) in OrganizeNever)
                if (IsUnder(path, folder)) return why;
            if (appFolders != null)
                foreach (var (folder, name) in appFolders)
                    if (!string.IsNullOrEmpty(folder) && Trimmed(folder) > 3 && IsUnder(path, folder))
                        return "inside " + name + "'s folder: the program expects its files where they are";
            return null;
        }

        // A rename stays in the same directory. An installation or profile protects its own
        // location, while the OS, its managed trees and virtual disks still need full protection.
        internal static string CannotRenameFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return "no path";
            if (IgnoredPaths.Current.Hides(path)) return IgnoredPaths.Reason;
            string linux = Wsl.WhyNotOrganized(path);
            if (linux != null) return linux;
            if (IsUnder(path, WindowsDir)) return "inside the Windows folder";
            int rootLen = RootLength(path);
            if (rootLen > 0 && path.Length > rootLen)
            {
                int slash = path.IndexOf('\\', rootLen);
                int topLen = (slash < 0 ? path.Length : slash) - rootLen;
                if (topLen > 0 && MatchesProtectedRoot(path, rootLen, topLen))
                    return "a place Windows manages (" + path.Substring(rootLen, topLen) + ")";
            }
            return null;
        }

        internal static string CannotRenameFolder(string path)
        {
            string why = CannotRenameFile(path);
            if (why != null) return why;
            if (ScanSet.IsDriveRoot(path)) return "This is the root of a drive.";
            return WhyKept(path, true);
        }

        // One lookup per folder, including when adding a large tree. Index just the installation
        // and its ancestors. Renaming anything further down keeps the installation in place.
        internal static Func<string, string> RenameFolderCheck(IEnumerable<(string Folder, string Name)> apps)
        {
            var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (folder, name) in apps)
            {
                if (string.IsNullOrEmpty(folder) || Trimmed(folder) <= 3) continue;
                string path = folder.TrimEnd('\\');
                kept[path] = "This is the installation folder for " + name + ".";
                for (int i = path.LastIndexOf('\\'); i > 2; i = path.LastIndexOf('\\', i - 1))
                {
                    string parent = path.Substring(0, i);
                    if (kept.ContainsKey(parent)) break;
                    kept.Add(parent, "This folder contains " + name + "'s installation.");
                }
            }
            return path => CannotRenameFolder(path) ?? (kept.TryGetValue(path.TrimEnd('\\'), out string why) ? why : null);
        }

        static int RootLength(string path)
        {
            if (path.Length >= 3 && (uint)((path[0] | 32) - 'a') <= 25 && path[1] == ':' && path[2] == '\\') return 3;
            return Path.GetPathRoot(path)?.Length ?? 0;
        }

        static readonly string[] ProtectedRootList = new List<string>(ProtectedRootNames).ToArray();

        static bool MatchesProtectedRoot(string path, int start, int length)
        {
            var list = ProtectedRootList;
            for (int i = 0; i < list.Length; i++)
            {
                string item = list[i];
                if (item.Length == length && string.Compare(path, start, item, 0, length, StringComparison.OrdinalIgnoreCase) == 0)
                    return true;
            }
            return false;
        }

        /// <summary>Whether a path is a folder or inside it (a trailing \ on the folder makes no difference).  Asked of
        /// every file a plan moves, for each installed app: no text is made for it.</summary>
        public static bool IsUnder(string path, string folder)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
            int n = Trimmed(folder);
            return path.Length >= n && string.Compare(path, 0, folder, 0, n, StringComparison.OrdinalIgnoreCase) == 0 &&
                   (path.Length == n || path[n] == '\\');
        }

        /// <summary>The length of a folder's path without the \ at its end.</summary>
        static int Trimmed(string folder)
        {
            int n = folder.Length;
            while (n > 0 && folder[n - 1] == '\\') n--;
            return n;
        }

        /// <summary>Whether the user may delete/recycle a node from the explorer views.</summary>
        public static bool CanDelete(FileTree t, int id, out string reason) => CanDelete(t, id, null, out reason);

        internal static bool CanDelete(FileTree t, int id, string path, out string reason)
        {
            reason = null;
            if (t == null || (uint)id >= (uint)t.Count || !t.Has(id, NodeFlags.Exists) || !t.IsAlive(id))
            { reason = "The item is no longer in this scan."; return false; }
            if (id == t.Root) { reason = "The scanned root itself cannot be deleted."; return false; }
            if (t.IsSet && t.Parent[id] == t.Root) { reason = "This location is part of the scan and cannot be deleted here. Open it to review its contents."; return false; }
            var f = t.Flags[id];
            if ((f & NodeFlags.Virtual) != 0) { reason = "This entry is a summary, not a real file or folder."; return false; }
            if ((f & NodeFlags.Metadata) != 0) { reason = "This is internal NTFS file-system data managed by Windows."; return false; }
            path ??= t.GetPath(id);
            bool folder = t.IsDir(id);
            reason = WhyKept(path, folder);
            if (reason == null)
            {
                // and by the path its drive has it under, when the scan was started through a link
                string real = RealOf(t, id, path);
                if (real != null) reason = WhyKept(real, folder);
            }
            return reason == null;
        }

        /// <summary>Why what is at a path must not be deleted; null when it may be.</summary>
        internal static string WhyKept(string path, bool folder)
        {
            // a Linux distro: nothing inside it, and not the one file or folder on the Windows drive that it is
            if (IgnoredPaths.Current.Block(path, folder) is string ignored) return ignored;
            string linux = Wsl.WhyLeftAlone(path);
            if (linux != null) return linux;
            if (IsUnder(path, WindowsDir))
                return "Windows manages these files. Deleting them could stop Windows from working.\n\n" +
                       "Use the Cleanup page instead (temporary files, Windows Update cache, component store clean-up).";
            if (ProtectedFolders.Contains(path.TrimEnd('\\')))
                return "SpaceTide protects this Windows or profile folder. Open it and select individual items inside.";
            string root = Path.GetPathRoot(path);
            int end = path.IndexOf('\\', root.Length);
            if (ProtectedRootNames.Contains(path.Substring(root.Length, (end < 0 ? path.Length : end) - root.Length)))
                return "This item is managed by Windows. See the Cleanup page for safe ways to shrink it.";
            if (!folder) return null;
            // nor a folder with one of those somewhere in it - Documents moved to another drive, the Desktop of a work
            // OneDrive, a distro's disk: it would go with the folder, picked along with it or not
            foreach (string kept in ProtectedFolders)
                if (Holds(path, kept))
                    return "This folder holds a Windows system or profile folder (" + kept + "), which would go with it. Look inside the folder for what else is large.";
            return Wsl.WhyHolderLeftAlone(path);
        }
    }
}
