using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Spacetide.Core.Programs
{
    public sealed class InstalledApp
    {
        public string Name = "";
        public string Publisher = "";
        public string Version = "";
        public string InstallLocation = "";
        public string UninstallString = "";
        public string QuietUninstallString = "";
        public string DisplayIcon = "";
        public string RegistryPath = "";
        public string Source = "";            // "All users", "All users (32-bit)", "Current user", "Microsoft Store"
        public string ProductCode = "";       // MSI product code {GUID}
        public string PackageFullName = "";   // Store apps
        public DateTime? InstallDate;
        public long EstimatedBytes;
        public bool IsMsi;
        public bool IsStore;
        public readonly List<string> CandidateFolders = new List<string>();

        // Found on the drive itself, so it is known before (and without) any scan:
        public string DiskFolder = "";         // the folder the app lives in, or "" when it could not be worked out
        public string FoundBy = "";            // "install location", "program files", "package folder", "folder name"

        // Resolved against the current scan:
        public int Node = -1;
        public string Folder = "";
        public string MatchedBy = "";          // how the folder was found

        // A game from a launcher that keeps its own list instead of telling Windows (Battle.net, Epic Games Launcher):
        public string Launcher = "";
        public string LauncherId = "";        // Battle.net installation UID, distinct even in the same folder
        public string EditionFolder = "";     // files specific to one edition, alongside the shared game data
        public bool SharesFolder;             // several entries claim the same folder without an individual breakdown
        internal InstalledApp CopyForMeasurement() => (InstalledApp)MemberwiseClone();
        public string OwnFolder => EditionFolder.Length > 0 ? EditionFolder : DiskFolder.Length > 0 ? DiskFolder : InstallLocation;
        internal int InstallationNode(FileTree tree) => EditionFolder.Length > 0 && Node >= 0 && Node != tree.Root &&
            !(tree.IsSet && tree.Parent[Node] == tree.Root) ? tree.Parent[Node] : Node;
        public bool UninstallInLauncher;      // no uninstaller to start: Uninstall opens the launcher, where it is done
        public bool NoRemove;                 // Windows marks it as not removable ("NoRemove"), as Microsoft Edge is
        public bool IsGame;                   // installed by a game store or launcher (see InstalledApps.LooksLikeGame)

        /// <summary>The same app in a list read again later: its registry entry; a Store app's package family (a new
        /// version is the same app); a launcher's game by its folder.</summary>
        public string Key =>
            IsStore ? "store:" + Family(PackageFullName) :
            LauncherId.Length > 0 ? Launcher + ":" + InstallLocation + "|" + LauncherId :
            RegistryPath.Length > 0 ? RegistryPath :
            Launcher + ":" + InstallLocation;

        static string Family(string packageFullName)
        {
            var parts = packageFullName.Split('_');
            return parts[0] + "_" + (parts.Length > 4 ? parts[4] : "");
        }

        public bool CanUninstall => !NoRemove && (IsStore ? PackageFullName.Length > 0 : UninstallString.Length > 0 || (!UninstallInLauncher && ProductCode.Length > 0));

        /// <summary>Why there is no Uninstall, for its tooltip.</summary>
        public string WhyNotUninstall =>
            NoRemove ? "Windows does not allow removing " + Name + " (its own Settings page grays this out too)." :
            UninstallInLauncher ? "SpaceTide could not find " + Launcher + " to uninstall this game." :
            "This app does not register an uninstaller.";

        /// <summary>What the Uninstall button does, for its confirmation.</summary>
        public string HowUninstalled =>
            IsStore ? "This removes the Microsoft Store app for your account, along with the data it keeps for you (its settings and anything saved inside the app). Files you saved to your own folders stay." :
            UninstallInLauncher && Launcher == "Battle.net" ? "In Battle.net, check that " + Name + " is selected. Open the gear menu beside Play and choose Uninstall." :
            UninstallInLauncher ? "In the Epic Games Launcher Library, open the ... menu beside " + Name + " and choose Uninstall." :
            Launcher.Length > 0 ? "This starts " + Launcher + "'s uninstaller for " + Name + "." :
            "This starts the app's own uninstaller" + (Publisher.Length > 0 ? " from " + Publisher : "") + ".";
        public override string ToString() => Name;
    }

    /// <summary>
    /// Reads "Apps &amp; features" / "Programs and Features" entries from the registry (64-bit, 32-bit and per-user
    /// uninstall keys plus Microsoft Store packages), works out which folder each app lives in, and launches the
    /// app's own uninstaller.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public sealed partial class InstalledApps
    {
        public static readonly InstalledApps Empty = new InstalledApps(new List<InstalledApp>());

        public IReadOnlyList<InstalledApp> All => _apps;
        readonly List<InstalledApp> _apps;
        Dictionary<int, InstalledApp> _byNode = new Dictionary<int, InstalledApp>();
        FileTree _tree;

        InstalledApps(List<InstalledApp> apps)
        {
            _apps = apps;
            // An explicit install location can belong to several products, even if Windows gives them different names.
            var owners = new Dictionary<string, InstalledApp>(apps.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var app in apps)
            {
                string folder = app.DiskFolder.Length > 0 ? app.DiskFolder : app.InstallLocation;
                if (folder.Length == 0) continue;
                if (owners.TryGetValue(folder, out var first))
                {
                    first.SharesFolder = first.EditionFolder.Length == 0;
                    app.SharesFolder = app.EditionFolder.Length == 0;
                }
                else owners.Add(folder, app);
            }
        }

        // ------------------------------------------------------------------ loading

        public static InstalledApps Load()
        {
            var list = new List<InstalledApp>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            ReadHive(list, seen, RegistryHive.LocalMachine, RegistryView.Registry64, key, "All users");
            if (Environment.Is64BitOperatingSystem)
                ReadHive(list, seen, RegistryHive.LocalMachine, RegistryView.Registry32, key, "All users (32-bit)");
            ReadHive(list, seen, RegistryHive.CurrentUser, RegistryView.Registry64, key, "Current user");
            if (Environment.Is64BitOperatingSystem)
                ReadHive(list, seen, RegistryHive.CurrentUser, RegistryView.Registry32, key, "Current user");
            if (OsVersion.IsWindows8OrNewer) ReadStorePackages(list);
            ReadLauncherGames(list);
            LocateOnDisk(list);
            foreach (var app in list) app.IsGame = LooksLikeGame(app);
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return new InstalledApps(list);
        }

        static void ReadHive(List<InstalledApp> list, HashSet<string> seen, RegistryHive hive, RegistryView view, string path, string source)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var uninst = root.OpenSubKey(path))
                {
                    if (uninst == null) return;
                    foreach (string sub in uninst.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = uninst.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                var app = ReadEntry(k, sub);
                                if (app == null) continue;
                                string dedupe = sub + "|" + app.Name;
                                if (!seen.Add(dedupe)) continue;
                                app.Source = source;
                                app.RegistryPath = (hive == RegistryHive.LocalMachine ? "HKLM\\" : "HKCU\\") +
                                                   (view == RegistryView.Registry32 && Environment.Is64BitOperatingSystem ? @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\" : path + "\\") + sub;
                                list.Add(app);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static string Str(RegistryKey k, string name) => (k.GetValue(name) as string ?? "").Trim();

        static InstalledApp ReadEntry(RegistryKey k, string keyName)
        {
            string name = Str(k, "DisplayName");
            if (name.Length == 0) return null;
            if (k.GetValue("SystemComponent") is int sc && sc == 1) return null;
            if (Str(k, "ParentKeyName").Length > 0 || Str(k, "ParentDisplayName").Length > 0) return null;
            bool noRemove = k.GetValue("NoRemove") is int nr && nr == 1;
            string release = Str(k, "ReleaseType");
            if (release.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0 || release.IndexOf("Hotfix", StringComparison.OrdinalIgnoreCase) >= 0) return null;

            var app = new InstalledApp
            {
                Name = name,
                Publisher = Str(k, "Publisher"),
                Version = Str(k, "DisplayVersion"),
                InstallLocation = CleanPath(Str(k, "InstallLocation")),
                UninstallString = Str(k, "UninstallString"),
                QuietUninstallString = Str(k, "QuietUninstallString"),
                DisplayIcon = Str(k, "DisplayIcon"),
                NoRemove = noRemove,
            };
            app.IsMsi = k.GetValue("WindowsInstaller") is int wi && wi == 1;
            if (app.IsMsi && Guid.TryParseExact(keyName, "B", out _)) app.ProductCode = keyName;
            if (k.GetValue("EstimatedSize") is int kb && kb > 0) app.EstimatedBytes = kb * 1024L;
            string date = Str(k, "InstallDate");
            if (date.Length == 8 && DateTime.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                app.InstallDate = d;

            if (app.InstallLocation.Length > 0) app.CandidateFolders.Add(app.InstallLocation);
            // An icon that is a program (or part of one) sits in the app's folder; a loose .ico can be anywhere.
            string icon = ExePath(app.DisplayIcon, iconSyntax: true);
            if (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || icon.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) AddFolderOf(app, icon);
            string uninstallExe = ExePath(app.UninstallString, iconSyntax: false);
            if (uninstallExe.Length > 0) AddFolderOf(app, uninstallExe);
            return app;
        }

        // Where installers keep their own copies and shared parts.  A program found there says nothing about where
        // the app itself lives (PowerShell's uninstaller, for one, sits in "Package Cache").
        static readonly string[] NotTheApp =
        {
            @"\package cache\", @"\installshield installation information\", @"\common files\", @"\downloaded installations\",
            @"\start menu\", @"\temp\", @"\windows\installer\",
        };

        static readonly string[] InstallerSubfolders = { "uninst", "setup", "install" };

        static void AddFolderOf(InstalledApp app, string file)
        {
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (string.IsNullOrEmpty(dir)) return;
                string lower = (dir + "\\").ToLowerInvariant();
                if (NotTheApp.Any(m => lower.Contains(m))) return;
                string leaf = Path.GetFileName(dir) ?? "";
                // Uninstallers often live in a sub folder ("uninstall", "_uninst", "Setup"): the app is one level up.
                if (InstallerSubfolders.Any(w => leaf.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) dir = Path.GetDirectoryName(dir) ?? dir;
                if (!app.CandidateFolders.Contains(dir, StringComparer.OrdinalIgnoreCase)) app.CandidateFolders.Add(dir);
            }
            catch { }
        }

        static string CleanPath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"').Trim()).Replace('/', '\\');
            // some installers register a doubled separator in the middle of the path; one is enough
            // (the first two characters are left alone, so a network path keeps its leading pair)
            while (p.Length > 2 && p.IndexOf(@"\\", 2, StringComparison.Ordinal) >= 0) p = p.Substring(0, 2) + p.Substring(2).Replace(@"\\", @"\");
            if (p.Length > 3) p = p.TrimEnd('\\');
            return p;
        }

        /// <summary>Extracts the executable path from a command line or icon reference ("path,index").</summary>
        public static string ExePath(string command, bool iconSyntax)
        {
            if (string.IsNullOrWhiteSpace(command)) return "";
            string c = Environment.ExpandEnvironmentVariables(command.Trim());
            string path;
            if (c.StartsWith("\""))
            {
                int end = c.IndexOf('"', 1);
                path = end > 1 ? c.Substring(1, end - 1) : c.Trim('"');
            }
            else
            {
                int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe > 0) path = c.Substring(0, exe + 4);
                else if (iconSyntax)
                {
                    int comma = c.LastIndexOf(',');
                    path = comma > 0 ? c.Substring(0, comma) : c;
                }
                else path = c.Split(' ')[0];
            }
            path = path.Trim();
            if (path.IndexOf(':') != 1) return ""; // only absolute local paths
            string lower = path.ToLowerInvariant();
            if (lower.Contains("\\windows\\system32\\") || lower.Contains("\\windows\\syswow64\\") || lower.EndsWith("msiexec.exe") || lower.Contains("\\installer\\"))
                return "";
            return path;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        static readonly string[] FrameworkPrefixes =
        {
            "Microsoft.VCLibs", "Microsoft.NET.Native", "Microsoft.UI.Xaml", "Microsoft.WindowsAppRuntime", "Microsoft.Services.Store",
            "Microsoft.DirectXRuntime", "Microsoft.Advertising", "Microsoft.Windows.", "windows.", "Microsoft.Win32WebViewHost",
            "Microsoft.LanguageExperiencePack", "Microsoft.Language", "MicrosoftWindows.", "Microsoft.AAD.", "Microsoft.AccountsControl",
            "Microsoft.Wallet", "Microsoft.VP9", "Microsoft.HEIF", "Microsoft.WebMedia", "Microsoft.WebpImage", "Microsoft.HEVC",
            "Microsoft.RawImage", "Microsoft.AV1", "Microsoft.MPEG2", "Microsoft.Winget", "Microsoft.DesktopAppInstaller",
        };

        static void ReadStorePackages(List<InstalledApp> list)
        {
            const string key = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            try
            {
                using (var pk = Registry.CurrentUser.OpenSubKey(key))
                {
                    if (pk == null) return;
                    var byFamily = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
                    foreach (string full in pk.GetSubKeyNames())
                    {
                        if (full.IndexOf("_split.", StringComparison.OrdinalIgnoreCase) >= 0 || full.IndexOf("_neutral_~_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (FrameworkPrefixes.Any(p => full.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                        using (var k = pk.OpenSubKey(full))
                        {
                            if (k == null) continue;
                            string folder = Str(k, "PackageRootFolder");
                            if (folder.Length == 0 || folder.StartsWith(windir, StringComparison.OrdinalIgnoreCase)) continue;
                            string name = Str(k, "DisplayName");
                            if (name.StartsWith("@"))
                            {
                                var sb = new StringBuilder(512);
                                name = SHLoadIndirectString(name, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : "";
                            }
                            if (name.Length == 0 || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) continue;
                            var parts = full.Split('_');
                            var app = new InstalledApp
                            {
                                Name = name,
                                Publisher = parts.Length > 0 ? parts[0].Split('.')[0] : "",
                                Version = parts.Length > 1 ? parts[1] : "",
                                InstallLocation = folder,
                                PackageFullName = full,
                                IsStore = true,
                                Source = "Microsoft Store",
                                RegistryPath = "HKCU\\" + key + "\\" + full,
                            };
                            app.CandidateFolders.Add(folder);
                            // keep only the newest version per package family
                            string family = parts[0] + "_" + (parts.Length > 4 ? parts[4] : "");
                            if (byFamily.TryGetValue(family, out var existing) && string.CompareOrdinal(existing.Version, app.Version) >= 0) continue;
                            byFamily[family] = app;
                        }
                    }
                    list.AddRange(byFamily.Values);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ finding each app's folder on the drive

        /// <summary>
        /// Works out where each app lives without needing a scan: first from what the app registered (its install
        /// location, then the folder of its icon or uninstaller), then - for apps that registered nothing usable - by
        /// the name of a folder under Program Files.  The second way is a guess and is labelled as one.
        /// </summary>
        static void LocateOnDisk(List<InstalledApp> apps)
        {
            foreach (var app in apps)
            {
                foreach (string f in app.CandidateFolders)
                {
                    if (!Usable(app, f)) continue;
                    bool exists;
                    try { exists = Directory.Exists(f); } catch { exists = false; }
                    if (!exists) continue;
                    app.DiskFolder = f.TrimEnd('\\');
                    app.FoundBy = app.IsStore ? "package folder" : f.Equals(app.InstallLocation, StringComparison.OrdinalIgnoreCase) ? "install location" : "program files";
                    break;
                }
            }

            // Several apps pointing at one folder through their uninstaller usually share a launcher or a platform
            // (games and their store, add-ons and their host).  The folder stays with the apps that registered it as
            // their own or carry its name; the others are looked up by name below.
            foreach (var group in apps.Where(a => a.DiskFolder.Length > 0 && !a.IsStore).GroupBy(a => a.DiskFolder, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
            {
                string leaf = Normalize(Path.GetFileName(group.Key) ?? "");
                foreach (var app in group)
                {
                    if (app.FoundBy == "install location") continue;
                    string product = ProductKey(app.Name);
                    bool fits = leaf.Length >= 3 && product.Length >= 3 && (product.Contains(leaf) || leaf.Contains(product));
                    if (fits) continue;
                    app.DiskFolder = "";
                    app.FoundBy = "";
                }
            }
            var taken = new HashSet<string>(apps.Where(a => a.DiskFolder.Length > 0).Select(a => a.DiskFolder), StringComparer.OrdinalIgnoreCase);

            // folders one and two levels below the places programs are installed to
            var candidates = new List<NamedFolder<string>>();
            var roots = new List<string>();
            foreach (var sf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string r = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(r) && !roots.Contains(r, StringComparer.OrdinalIgnoreCase)) roots.Add(r);
            }
            string pf64 = Environment.GetEnvironmentVariable("ProgramW6432");
            if (!string.IsNullOrEmpty(pf64) && !roots.Contains(pf64, StringComparer.OrdinalIgnoreCase)) roots.Add(pf64);
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            foreach (string root in roots)
            {
                foreach (string dir in SafeDirs(root))
                {
                    string cn = Normalize(Path.GetFileName(dir));
                    candidates.Add(new NamedFolder<string>("", cn, dir));
                    foreach (string sub in SafeDirs(dir))
                        candidates.Add(new NamedFolder<string>(cn, Normalize(Path.GetFileName(sub)), sub));
                }
            }
            if (candidates.Count == 0) return;
            foreach (var app in apps)
            {
                if (app.DiskFolder.Length > 0 || app.IsStore) continue;
                if (!BestByName(app, candidates, taken, out string best)) continue;
                app.DiskFolder = best;
                app.FoundBy = "folder name";
                taken.Add(best);
            }
        }

        static readonly string WindowsFolder = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "").TrimEnd('\\');

        /// <summary>A folder that can be an app's own: not a shared one (Program Files, Common Files, ...) and, except
        /// for Store apps, not inside the Windows folder.</summary>
        static bool Usable(InstalledApp app, string folder) =>
            folder != null && folder.Length >= 4 && !IsGenericFolder(folder) &&
            (app.IsStore || WindowsFolder.Length == 0 || !folder.StartsWith(WindowsFolder + "\\", StringComparison.OrdinalIgnoreCase));

        static string[] SafeDirs(string path)
        {
            try { return Directory.GetDirectories(path); }
            catch { return Array.Empty<string>(); }
        }

        /// <summary>A folder under Program Files (Parent is empty) or one level below that, by its normalized names.</summary>
        readonly struct NamedFolder<T>
        {
            public readonly string Parent, Leaf, Key;
            public readonly T Value;

            public NamedFolder(string parent, string leaf, T value)
            {
                Parent = parent;
                Leaf = leaf;
                Value = value;
                string key = parent + leaf;
                Key = key.Length >= 3 && !GenericNames.Contains(key) ? key : null;
            }
        }

        /// <summary>The product name without what installers append to it: "(x64)", "version 8.1", "release 0.80", "7.6.10.0-x64".</summary>
        static string ProductKey(string name) => Normalize(StripVersion(name));

        static string StripVersion(string name)
        {
            const System.Text.RegularExpressions.RegexOptions I = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            string n = System.Text.RegularExpressions.Regex.Replace(name, @"[\(\[].*?[\)\]]", " ");
            n = System.Text.RegularExpressions.Regex.Replace(n, @"\bv?\d+(\.\d+)+.*$", " ", I);
            n = System.Text.RegularExpressions.Regex.Replace(n, @"\b(version|release|x64|x86|64-bit|32-bit|amd64)\b.*$", " ", I);
            return n;
        }

        /// <summary>The product name with its major and minor version: "Python 3.12.2 (64-bit)" gives "python312".</summary>
        static string ProductVersionKey(string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(name, @"\b(\d+)\.(\d+)");
            return m.Success ? ProductKey(name) + m.Groups[1].Value + m.Groups[2].Value : "";
        }

        /// <summary>
        /// The folder whose name fits the app's name best.  Exact names win over the product name without its
        /// version, which wins over partial fits; nothing is returned when no folder fits well enough.
        /// </summary>
        static bool BestByName<T>(InstalledApp app, List<NamedFolder<T>> candidates, ICollection<T> taken, out T best)
        {
            best = default(T);
            string an = Normalize(app.Name);
            string product = ProductKey(app.Name);
            string versioned = ProductVersionKey(app.Name);
            string pn = Normalize(app.Publisher);
            if (an.Length < 4) return false;
            string publisherAndName = pn + an, publisherAndProduct = pn + product;
            int bestScore = 0;
            foreach (var c in candidates)
            {
                string key = c.Key;
                if (key == null || taken.Contains(c.Value)) continue;
                bool inner = c.Parent.Length > 0;
                int score = 0;
                if (key == an || key == publisherAndName) score = 7;
                // one level down, the product with its version is the most exact name there is ("Python312")
                else if (inner && versioned.Length >= 6 && c.Leaf == versioned) score = 6;
                else if (product.Length >= 4 && (key == product || key == publisherAndProduct)) score = 5;
                // ...and the folder's own name is enough when it is long enough not to be a "bin" or "data"
                else if (inner && c.Leaf.Length >= 8 && (c.Leaf == an || c.Leaf == product)) score = 4;
                // "Epson Event Manager" in "Epson Software\Event Manager": the name is the vendor's folder plus this one
                else if (inner && c.Leaf.Length >= 6 && product.Length > c.Leaf.Length + 3 && product.EndsWith(c.Leaf) &&
                         c.Parent.StartsWith(product.Substring(0, product.Length - c.Leaf.Length))) score = 3;
                else if (key.Length >= 6 && an.StartsWith(key) && key.Length >= an.Length * 0.6) score = 2;
                else if (pn.Length > 0 && key.StartsWith(pn) && key.Length > pn.Length + 3 && an.StartsWith(key.Substring(pn.Length))) score = 1;
                // "Windows PC Health Check" in "PCHealthCheck": the folder drops the vendor's word in front
                else if (!inner && c.Leaf.Length >= 8 && product.EndsWith(c.Leaf) && c.Leaf.Length * 2 >= product.Length) score = 1;
                if (score > bestScore) { bestScore = score; best = c.Value; }
            }
            return bestScore > 0;
        }

        // ---- test hooks: the folder logic without a registry or a drive

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>The folder (from "parent|leaf|path" entries, parent empty for a top-level folder) that the name matching picks, or null.</summary>
        internal static string MatchFolderForTest(string appName, string publisher, params string[] folders)
        {
            var candidates = new List<NamedFolder<string>>();
            foreach (string f in folders)
            {
                var p = f.Split('|');
                candidates.Add(new NamedFolder<string>(Normalize(p[0]), Normalize(p[1]), p[2]));
            }
            return BestByName(new InstalledApp { Name = appName, Publisher = publisher }, candidates, new HashSet<string>(), out string best) ? best : null;
        }
#endif

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>The folder a program file (an uninstaller, an icon's .exe) says the app is in, or null when it says nothing.</summary>
        internal static string FolderOfForTest(string file)
        {
            var app = new InstalledApp();
            AddFolderOf(app, file);
            return app.CandidateFolders.Count > 0 ? app.CandidateFolders[0] : null;
        }
#endif

#if TESTS   // the developer copy only: tests and screenshots use it
        internal static string CleanPathForTest(string p) => CleanPath(p);

        /// <summary>A list of apps described by hand, to attach to a made-up scan.</summary>
        internal static InstalledApps ForTest(params InstalledApp[] apps) => new InstalledApps(apps.ToList());
#endif

        // ------------------------------------------------------------------ matching against a scan

        static readonly HashSet<string> GenericFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static InstalledApps()
        {
            void G(Environment.SpecialFolder f)
            {
                try
                {
                    string p = Environment.GetFolderPath(f);
                    if (!string.IsNullOrEmpty(p)) GenericFolders.Add(p.TrimEnd('\\'));
                }
                catch { }
            }
            G(Environment.SpecialFolder.Windows);
            G(Environment.SpecialFolder.System);
            G(Environment.SpecialFolder.SystemX86);
            G(Environment.SpecialFolder.ProgramFiles);
            G(Environment.SpecialFolder.ProgramFilesX86);
            G(Environment.SpecialFolder.CommonProgramFiles);
            G(Environment.SpecialFolder.CommonProgramFilesX86);
            G(Environment.SpecialFolder.CommonApplicationData);
            G(Environment.SpecialFolder.UserProfile);
            G(Environment.SpecialFolder.ApplicationData);
            G(Environment.SpecialFolder.LocalApplicationData);
            G(Environment.SpecialFolder.Desktop);
            G(Environment.SpecialFolder.MyDocuments);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            GenericFolders.Add(Path.Combine(local, "Programs"));
            GenericFolders.Add(Path.Combine(local, "Temp"));
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            GenericFolders.Add(Path.Combine(pf, "WindowsApps"));
            GenericFolders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Package Cache"));
            foreach (var d in DriveInfoSafe()) GenericFolders.Add(d.TrimEnd('\\'));
        }

        static IEnumerable<string> DriveInfoSafe()
        {
            for (char c = 'A'; c <= 'Z'; c++) yield return c + ":";
        }

        public static bool IsGenericFolder(string path) => GenericFolders.Contains((path ?? "").TrimEnd('\\'));

        internal InstalledApps ForMeasurement(FileTree tree)
        {
            var inventory = new InstalledApps(_apps.Select(app => app.CopyForMeasurement()).ToList());
            inventory.Attach(tree);
            return inventory;
        }

        public void Attach(FileTree tree)
        {
            _tree = tree;
            var map = new Dictionary<int, InstalledApp>();
            foreach (var app in _apps)
            {
                app.Node = -1;
                app.Folder = "";
                app.MatchedBy = "";
                if (tree == null) continue;
                // Found on the drive: that folder or nothing.  When it is not in this scan (a game in a Steam library
                // on another drive, a folder outside the scanned one), the app is not in this scan - the folder of the
                // uninstaller it uses (Steam's, for every Steam game) must not stand in for it.
                // Not found on the drive (its folder was gone when the apps were read): only the folder it registered as
                // its own, as this scan saw it.  The folder of its icon or uninstaller was turned down by LocateOnDisk.
                string own = app.OwnFolder;
                if (!Usable(app, own)) continue;
                int found = tree.FindByPath(own);
                if (found < 0 || !tree.IsDir(found)) continue;
                app.Node = found;
                app.Folder = tree.GetPath(found);
                app.MatchedBy = app.DiskFolder.Length > 0 ? app.FoundBy : app.IsStore ? "package folder" : "install location";
            }
            if (tree != null) MatchByName(tree);
            foreach (var app in _apps)
            {
                if (app.Node < 0) continue;
                // A shared folder still belongs to installed software. Explore can only offer a particular
                // game's Uninstall when the folder identifies it unambiguously.
                int installation = app.InstallationNode(tree);
                if (installation != app.Node) map[installation] = null;
                map[app.Node] = map.ContainsKey(app.Node) || app.SharesFolder ? null : app;
            }
            _byNode = map;
        }

        static string Normalize(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            string r = sb.ToString();
            foreach (var junk in new[] { "x64", "x86", "64bit", "32bit", "amd64" }) r = r.Replace(junk, "");
            return r;
        }

        static readonly HashSet<string> GenericNames = new HashSet<string>
        {
            "microsoft", "common", "commonfiles", "windows", "google", "intel", "amd", "nvidia", "nvidiacorporation", "adobe",
            "programs", "packages", "temp", "cache", "data", "app", "apps", "bin", "tools", "realtek", "dell", "hp", "lenovo",
        };

        /// <summary>For apps without a usable path, guess their folder under Program Files by name.</summary>
        void MatchByName(FileTree tree)
        {
            var roots = new List<int>();
            foreach (var sf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                int n = tree.FindByPath(Environment.GetFolderPath(sf));
                if (n >= 0 && !roots.Contains(n)) roots.Add(n);
            }
            int lp = tree.FindByPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            if (lp >= 0) roots.Add(lp);
            if (roots.Count == 0) return;

            var candidates = new List<NamedFolder<int>>();
            foreach (int r in roots)
                foreach (int c in tree.Children(r))
                {
                    if (!tree.IsDir(c)) continue;
                    string cn = Normalize(tree.GetName(c));
                    candidates.Add(new NamedFolder<int>("", cn, c));
                    foreach (int g in tree.Children(c))
                        if (tree.IsDir(g)) candidates.Add(new NamedFolder<int>(cn, Normalize(tree.GetName(g)), g));
                }
            var taken = new HashSet<int>(_apps.Where(a => a.Node >= 0).Select(a => a.Node));
            foreach (var app in _apps)
            {
                // an app already located on the drive, outside this scan, must not be pinned on a look-alike inside it
                if (app.Node >= 0 || app.IsStore || app.DiskFolder.Length > 0 || app.EditionFolder.Length > 0) continue;
                if (!BestByName(app, candidates, taken, out int best)) continue;
                app.Node = best;
                app.Folder = tree.GetPath(best);
                app.MatchedBy = "folder name";
                taken.Add(best);
            }
        }

        public bool IsInstallFolder(int id) => _byNode.ContainsKey(id);

        /// <summary>Whether these apps were matched against this tree: a node of another tree means nothing here.</summary>
        public bool AttachedTo(FileTree tree) => _tree == tree;

        /// <summary>The single app installed exactly in this folder, or null.</summary>
        public InstalledApp ForNode(int id) => id >= 0 && _byNode.TryGetValue(id, out var a) ? a : null;

        /// <summary>The app whose folder contains this node (nearest), or null.</summary>
        public InstalledApp Containing(int id)
        {
            if (_tree == null || _byNode.Count == 0) return null;
            for (int v = id; v >= 0; v = _tree.Parent[v])
            {
                if (_byNode.TryGetValue(v, out var a)) return a;
                if (v == _tree.Root) break;
            }
            return null;
        }

        // ------------------------------------------------------------------ uninstalling

        /// <summary>Starts the app's own uninstaller (it shows its own UI / UAC prompt).  Returns an error message or null.</summary>
        public static string Uninstall(InstalledApp app)
        {
            try
            {
                if (!app.CanUninstall) return app.WhyNotUninstall;
                if (app.IsStore)
                {
                    // Visible window so progress and any error from Windows are shown to the user.
                    string pkg = InQuotes(app.PackageFullName);
                    string cmd = "Write-Host 'Removing " + InQuotes(app.Name) + "...'; Remove-AppxPackage -Package '" + pkg +
                                 "'; if ($?) { Write-Host 'Done.' -ForegroundColor Green }; Start-Sleep -Seconds 3";
                    Process.Start(new ProcessStartInfo(ShellOps.SystemProgram(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -ExecutionPolicy Bypass -Command \"" + cmd + "\"") { UseShellExecute = true });
                    return null;
                }
                if (app.ProductCode.Length > 0 && (app.UninstallString.Length == 0 || app.UninstallString.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    Process.Start(new ProcessStartInfo(ShellOps.SystemProgram("msiexec.exe"), "/x " + app.ProductCode) { UseShellExecute = true });
                    return null;
                }
                string s = app.UninstallInLauncher ? app.UninstallString : Environment.ExpandEnvironmentVariables(app.UninstallString);
                if (s.Length == 0) return "This app does not register an uninstaller. Use Windows Settings > Apps instead.";
                Process.Start(UninstallCommand(s));
                return null;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return "The uninstaller was canceled.";
            }
            catch (Exception ex)
            {
                return "Could not start the uninstaller: " + ex.Message;
            }
        }

        /// <summary>
        /// Text for inside a PowerShell '...' string on a command line.  PowerShell ends such a string at a curly
        /// apostrophe as well, and many games are named with one, so each kind is doubled; a double quote is left out.
        /// </summary>
        internal static string InQuotes(string text)
        {
            var sb = new System.Text.StringBuilder(text.Length + 4);
            foreach (char c in text)
            {
                if (c == '"') continue;
                sb.Append(c);
                if (c == '\'' || (c >= (char)0x2018 && c <= (char)0x201B)) sb.Append(c);
            }
            return sb.ToString();
        }

        internal static ProcessStartInfo UninstallCommand(string command)
        {
            string s = command.Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme > 1 && Uri.CheckSchemeName(s.Substring(0, scheme)))
                return new ProcessStartInfo(s) { UseShellExecute = true };
            SplitCommand(s, out string exe, out string args);
            if (exe.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                args = System.Text.RegularExpressions.Regex.Replace(args, @"(^|\s)/I(\s*\{)", "$1/X$2", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // "MsiExec.exe /X{...}" names one of Windows' own programs: by its full path, see ShellOps.SystemProgram
            return new ProcessStartInfo(ShellOps.OwnProgram(exe), args) { UseShellExecute = true };
        }

        public static void SplitCommand(string s, out string exe, out string args)
        {
            s = s.Trim();
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                exe = end > 0 ? s.Substring(1, end - 1) : s.Trim('"');
                args = end > 0 ? s.Substring(end + 1).Trim() : "";
                return;
            }
            int i = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0)
            {
                exe = s.Substring(0, i + 4);
                args = s.Substring(i + 4).Trim();
                return;
            }
            int sp = s.IndexOf(' ');
            exe = sp > 0 ? s.Substring(0, sp) : s;
            args = sp > 0 ? s.Substring(sp + 1) : "";
        }

        public static void OpenAppsSettings()
        {
            try
            {
                if (OsVersion.IsWindows10OrNewer) Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
                else Process.Start(new ProcessStartInfo(ShellOps.SystemProgram("control.exe"), "appwiz.cpl") { UseShellExecute = true });
            }
            catch { }
        }
    }
}
