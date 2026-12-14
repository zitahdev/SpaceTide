using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Spacetide.Core.Cleanup
{
    public enum Risk { Safe, Review }
    public enum CleanupAction { CleanFolders, EmptyRecycleBin, RunCommand, Open, Navigate }

    public sealed class CleanupItem
    {
        public string Id = "";
        public string Group = "";
        public string Title = "";
        public string Description = "";
        public string Icon = "IcBroom";
        public Risk Risk = Risk.Safe;
        public readonly List<string> Folders = new List<string>();
        public string FilePattern;
        public string[] ExcludeDirs;                  // sub folder names that are never touched
        public TimeSpan MinAge = TimeSpan.Zero;
        public bool PreviewTempFiles;
        public bool NeedsAdmin;
        public string[] BlockingProcesses = new string[0];
        public string BlockingName = "";
        public CleanupAction Action = CleanupAction.CleanFolders;
        public string ActionLabel = "Clean";
        public string CommandFile = "", CommandArgs = "";
        public bool CommandElevated;
        public string OpenTarget = "";
        public string NavigateTarget = "";            // view key / folder for Navigate actions
        public Func<FileTree, long> TreeMeasure;      // size from the scan (big system items)
        public long FixedEstimate = -1;               // shown when a size cannot be measured

        // measurement results
        public long Bytes = -1;
        public int Files;
        public string Note = "";
        public bool Measured;

        public bool Blocked => BlockingProcesses.Any(p => Process.GetProcessesByName(p).Length > 0);
    }

    /// <summary>
    /// Cleanup targets for Windows and common apps. "Select suggested" chooses safe folder cleanups. Review items need
    /// an explicit choice, either because the contents may still matter or because they open a separate tool.
    /// </summary>
    public static class CleanupCatalog
    {
        static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        static string SystemDrive => (Env("SystemDrive").Length > 0 ? Env("SystemDrive") : "C:") + "\\";

        public static List<CleanupItem> Build()
        {
            var list = new List<CleanupItem>();

            // ---------------------------------------------------------------- Windows
            // With TMP and TEMP unset, Windows answers the profile folder, then Windows itself: never offer those as temporary files
            string userTemp = Path.GetTempPath();
            if (Safety.WhyKept(userTemp.TrimEnd('\\'), true) != null) userTemp = null;
            Add(list, new CleanupItem
            {
                Id = "temp-user", Group = "Windows", Title = "Temporary files (your account)", Icon = "IcClock", Risk = Risk.Review,
                Description = "May contain exports or unfinished work. Select this location to permanently delete all eligible files, or choose individual folders.",
                PreviewTempFiles = true, ActionLabel = "Choose folders…",
                MinAge = TimeSpan.FromDays(1),
            }, userTemp);
            Add(list, new CleanupItem
            {
                Id = "temp-windows", Group = "Windows", Title = "Temporary files (Windows)", Icon = "IcClock", NeedsAdmin = true, Risk = Risk.Review,
                Description = "Windows or an installer may still need these files. Select this location to permanently delete all eligible files, or choose individual folders.",
                PreviewTempFiles = true, ActionLabel = "Choose folders…",
                MinAge = TimeSpan.FromDays(1),
            }, Path.Combine(WinDir, "Temp"));
            list.Add(new CleanupItem
            {
                Id = "recycle", Group = "Windows", Title = "Recycle Bin", Icon = "IcTrash", Action = CleanupAction.EmptyRecycleBin, ActionLabel = "Empty",
                Description = "Empty the Recycle Bin on all drives to free space.",
            });
            Add(list, new CleanupItem
            {
                Id = "wu-cache", Group = "Windows", Title = "Windows Update download cache", Icon = "IcDownload", NeedsAdmin = true,
                Description = "Update packages that were already downloaded. Windows downloads them again if they are still needed.",
                MinAge = TimeSpan.FromDays(1),
            }, Path.Combine(WinDir, @"SoftwareDistribution\Download"));
            Add(list, new CleanupItem
            {
                Id = "thumbs", Group = "Windows", Title = "Thumbnail cache", Icon = "IcFiles", FilePattern = "thumbcache_*.db",
                Description = "File Explorer rebuilds picture previews automatically. Previews in use are skipped.",
            }, Path.Combine(Local, @"Microsoft\Windows\Explorer"));
            Add(list, new CleanupItem
            {
                Id = "error-reports", Group = "Windows", Title = "Error reports and crash dumps", Icon = "IcAlert",
                Description = "Windows Error Reporting archives and application crash dumps that were already handled.",
            }, Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue"),
               Path.Combine(Local, @"Microsoft\Windows\WER"), Path.Combine(Local, "CrashDumps"));
            Add(list, new CleanupItem
            {
                Id = "memory-dumps", Group = "Windows", Title = "System memory dumps", Icon = "IcAlert", NeedsAdmin = true,
                Description = "Snapshots of memory written after blue screens or driver crashes. Only useful for diagnosing those crashes.",
            }, Path.Combine(WinDir, "MEMORY.DMP"), Path.Combine(WinDir, "Minidump"), Path.Combine(WinDir, "LiveKernelReports"));
            Add(list, new CleanupItem
            {
                Id = "shader-cache", Group = "Windows", Title = "DirectX and graphics shader caches", Icon = "IcSparkle",
                Description = "Windows and graphics drivers rebuild these files. Games may load more slowly the next time.",
            }, Path.Combine(Local, "D3DSCache"), Path.Combine(Local, @"NVIDIA\DXCache"), Path.Combine(Local, @"NVIDIA\GLCache"),
               Path.Combine(Local, @"AMD\DxCache"), Path.Combine(Local, @"AMD\DxcCache"), Path.Combine(Local, @"AMD\GLCache"));
            Add(list, new CleanupItem
            {
                Id = "inetcache", Group = "Windows", Title = "Temporary Internet Files", Icon = "IcDownload",
                Description = "The Internet Explorer / WebView cache used by Windows and some apps. Outlook's attachment folder and Office's own temporary files are excluded.",
                // Content.Word and Content.MSO hold Office's temporary copies, which can be the only copy after a crash
                MinAge = TimeSpan.FromDays(1), ExcludeDirs = new[] { "Content.Outlook", "Content.Word", "Content.MSO" },
            }, Path.Combine(Local, @"Microsoft\Windows\INetCache"));

            // ---------------------------------------------------------------- browsers
            // Chrome and Edge layouts were verified; other Chromium browsers are only measured and opened.
            AddChromium(list, "chrome-cache", "Google Chrome cache", Path.Combine(Local, @"Google\Chrome\User Data"), new[] { "chrome" }, "Chrome", verified: true);
            AddChromium(list, "edge-cache", "Microsoft Edge cache", Path.Combine(Local, @"Microsoft\Edge\User Data"), new[] { "msedge" }, "Edge", verified: true);
            AddChromium(list, "brave-cache", "Brave cache", Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data"), new[] { "brave" }, "Brave", verified: false);
            AddChromium(list, "vivaldi-cache", "Vivaldi cache", Path.Combine(Local, @"Vivaldi\User Data"), new[] { "vivaldi" }, "Vivaldi", verified: false);
            string ff = Path.Combine(Local, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ff))
            {
                var dirs = SafeDirs(ff).Select(p => Path.Combine(p, "cache2")).Where(Directory.Exists).ToArray();
                Add(list, new CleanupItem
                {
                    Id = "firefox-cache", Group = "Browsers", Title = "Firefox cache", Icon = "IcDownload", BlockingProcesses = new[] { "firefox" }, BlockingName = "Firefox",
                    Description = "Cached web pages and images. Your history, passwords and logins are not touched.",
                }, dirs);
            }

            // ---------------------------------------------------------------- apps
            AddChromiumApp(list, "discord-cache", "Discord cache", Path.Combine(Roaming, "discord"), new[] { "Discord" }, "Discord", verified: true);
            AddChromiumApp(list, "teams-cache", "Microsoft Teams (classic) cache", Path.Combine(Roaming, @"Microsoft\Teams"), new[] { "Teams" }, "Teams", verified: false);
            AddChromiumApp(list, "slack-cache", "Slack cache", Path.Combine(Roaming, "Slack"), new[] { "slack" }, "Slack", verified: false);
            Add(list, new CleanupItem
            {
                Id = "vscode-cache", Group = "Apps", Title = "Visual Studio Code caches", Icon = "IcCode", BlockingProcesses = new[] { "Code" }, BlockingName = "VS Code",
                Description = "Web caches and cached extension installers of VS Code. Settings and extensions are not touched.",
            }, Path.Combine(Roaming, @"Code\Cache"), Path.Combine(Roaming, @"Code\CachedData"), Path.Combine(Roaming, @"Code\Code Cache"),
               Path.Combine(Roaming, @"Code\GPUCache"), Path.Combine(Roaming, @"Code\CachedExtensionVSIXs"));

            // ---------------------------------------------------------------- developer caches
            Add(list, new CleanupItem
            {
                Id = "npm-cache", Group = "Developers", Title = "npm package cache", Icon = "IcCode",
                Description = "Downloaded npm packages (same as 'npm cache clean --force'). Packages are downloaded again when needed.",
            }, Path.Combine(Local, "npm-cache"), Path.Combine(Roaming, "npm-cache"));
            Add(list, new CleanupItem
            {
                Id = "pip-cache", Group = "Developers", Title = "pip download cache", Icon = "IcCode",
                Description = "Python wheels pip downloaded before (same as 'pip cache purge').",
            }, Path.Combine(Local, @"pip\Cache"));
            // The following caches are measured and opened only; clean them with the tool's own command.
            Add(list, OpenOnly(new CleanupItem
            {
                Id = "yarn-cache", Group = "Developers", Title = "Yarn cache", Icon = "IcCode",
                Description = "Downloaded Yarn packages. Free the space with 'yarn cache clean'.",
            }), Path.Combine(Local, @"Yarn\Cache"));
            Add(list, OpenOnly(new CleanupItem
            {
                Id = "nuget-cache", Group = "Developers", Title = "NuGet package caches", Icon = "IcCode",
                Description = "Global NuGet packages and HTTP cache. Free the space with 'dotnet nuget locals all --clear'; projects restore them on the next build.",
            }), Path.Combine(Profile, @".nuget\packages"), Path.Combine(Local, @"NuGet\v3-cache"), Path.Combine(Local, @"NuGet\plugins-cache"));
            Add(list, OpenOnly(new CleanupItem
            {
                Id = "gradle-cache", Group = "Developers", Title = "Gradle caches", Icon = "IcCode",
                Description = "Downloaded dependencies and build caches of Gradle (re-downloaded on the next build). Delete them only while no Gradle build is running.",
            }), Path.Combine(Profile, @".gradle\caches"));
            Add(list, OpenOnly(new CleanupItem
            {
                Id = "cargo-cache", Group = "Developers", Title = "Cargo registry cache", Icon = "IcCode",
                Description = "Downloaded crate archives of Rust's Cargo (re-downloaded when needed).",
            }), Path.Combine(Profile, @".cargo\registry\cache"));

            // ---------------------------------------------------------------- big system items (handed to Windows tools)
            string hiber = Path.Combine(SystemDrive, "hiberfil.sys");
            if (FileExistsSafe(hiber))
                list.Add(new CleanupItem
                {
                    Id = "hibernation", Group = "Bigger wins", Title = "Hibernation file", Icon = "IcBolt", Risk = Risk.Review, NeedsAdmin = true,
                    Description = "hiberfil.sys stores memory for hibernation and Fast Startup. Turning hibernation off deletes it (Fast Startup is disabled too).",
                    Action = CleanupAction.RunCommand, ActionLabel = "Turn off", CommandFile = "cmd.exe", CommandArgs = "/k powercfg.exe /hibernate off && echo Hibernation is now off.",
                    CommandElevated = true, TreeMeasure = t => RootFileSize(t, "hiberfil.sys"), Folders = { },
                });
            if (OsVersion.IsWindows8OrNewer)
                list.Add(new CleanupItem
                {
                    Id = "component-store", Group = "Bigger wins", Title = "Windows component store (WinSxS)", Icon = "IcCompress", NeedsAdmin = true,
                    Description = "Superseded Windows update components. Cleaned with Microsoft's own tool (DISM /StartComponentCleanup). The size shown is what is unique to WinSxS.",
                    Action = CleanupAction.RunCommand, ActionLabel = "Run DISM", CommandFile = "cmd.exe",
                    CommandArgs = "/k Dism.exe /Online /Cleanup-Image /StartComponentCleanup", CommandElevated = true,
                    TreeMeasure = t => NodeSize(t, Path.Combine(WinDir, "WinSxS")),
                });
            if (Directory.Exists(Path.Combine(SystemDrive, "Windows.old")) || Directory.Exists(Path.Combine(SystemDrive, "$Windows.~BT")) || Directory.Exists(Path.Combine(SystemDrive, "$Windows.~WS")))
                list.Add(new CleanupItem
                {
                    Id = "windows-old", Group = "Bigger wins", Title = "Previous Windows installation", Icon = "IcHistory",
                    Description = "Windows.old and upgrade leftovers. Remove them with Disk Cleanup > Clean up system files > Previous Windows installation(s).",
                    Action = CleanupAction.RunCommand, ActionLabel = "Disk Cleanup", CommandFile = "cleanmgr.exe", CommandArgs = "/d " + SystemDrive.TrimEnd('\\'),
                    TreeMeasure = t => NodeSize(t, Path.Combine(SystemDrive, "Windows.old")) + NodeSize(t, Path.Combine(SystemDrive, "$Windows.~BT")) + NodeSize(t, Path.Combine(SystemDrive, "$Windows.~WS")),
                });
            list.Add(new CleanupItem
            {
                Id = "restore-points", Group = "Bigger wins", Title = "System Restore points", Icon = "IcShield", Risk = Risk.Review,
                Description = "Restore points and shadow copies live in System Volume Information (measurable when scanned as administrator). Limit their space in System Protection.",
                Action = CleanupAction.Open, ActionLabel = "Open settings", OpenTarget = "SystemPropertiesProtection.exe",
                TreeMeasure = t => NodeSize(t, Path.Combine(SystemDrive, "System Volume Information")),
            });
            string pagefile = Path.Combine(SystemDrive, "pagefile.sys");
            list.Add(new CleanupItem
            {
                Id = "pagefile", Group = "Bigger wins", Title = "Page file", Icon = "IcCog", Risk = Risk.Review,
                Description = "Virtual memory. Windows sizes it automatically; only change it if you know you need to (Advanced > Virtual memory).",
                Action = CleanupAction.Open, ActionLabel = "Open settings", OpenTarget = "SystemPropertiesPerformance.exe",
                TreeMeasure = t => RootFileSize(t, "pagefile.sys"),
            });
            if (OsVersion.IsWindows10OrNewer)
            {
                list.Add(new CleanupItem
                {
                    Id = "compactos", Group = "Bigger wins", Title = "Compress Windows (CompactOS)", Icon = "IcCompress", Risk = Risk.Review, NeedsAdmin = true,
                    Description = "Transparently compresses Windows system files - typically saves 2-4 GB with no visible slowdown on modern PCs.",
                    Action = CleanupAction.RunCommand, ActionLabel = "Compress", CommandFile = "cmd.exe", CommandArgs = "/k compact.exe /CompactOS:always",
                    CommandElevated = true, FixedEstimate = 3L << 30,
                });
                list.Add(new CleanupItem
                {
                    Id = "storage-sense", Group = "Bigger wins", Title = "Storage Sense", Icon = "IcCog", Risk = Risk.Review,
                    Description = "Let Windows automatically empty temp files, the Recycle Bin and old Downloads on a schedule.",
                    Action = CleanupAction.Open, ActionLabel = "Open settings", OpenTarget = "ms-settings:storagesense",
                });
            }
            list.Add(new CleanupItem
            {
                Id = "disk-cleanup", Group = "Bigger wins", Title = "Windows Disk Cleanup", Icon = "IcBroom", Risk = Risk.Review,
                Description = "Microsoft's built-in cleaner, including Windows Update clean-up and Delivery Optimization files.",
                Action = CleanupAction.RunCommand, ActionLabel = "Open", CommandFile = "cleanmgr.exe", CommandArgs = "/d " + SystemDrive.TrimEnd('\\'),
            });
            return list;
        }

        static IEnumerable<string> SafeDirs(string path)
        {
            try { return Directory.GetDirectories(path); }
            catch { return new string[0]; }
        }

        static bool FileExistsSafe(string path)
        {
            try { return File.Exists(path) || new DirectoryInfo(Path.GetDirectoryName(path)).GetFiles(Path.GetFileName(path)).Length > 0; }
            catch { return false; }
        }

        static void Add(List<CleanupItem> list, CleanupItem item, params string[] folders)
        {
            foreach (var f in folders)
                if (!string.IsNullOrEmpty(f) && (Directory.Exists(f) || File.Exists(f))) item.Folders.Add(f);
            if (item.Folders.Count == 0) return;
            if (item.Action == CleanupAction.Open && string.IsNullOrEmpty(item.OpenTarget)) item.OpenTarget = item.Folders[0];
            list.Add(item);
        }

        /// <summary>Locations whose layout was not verified: show their size and open the folder, but never delete automatically.</summary>
        static CleanupItem OpenOnly(CleanupItem item)
        {
            item.Action = CleanupAction.Open;
            item.ActionLabel = "Open folder";
            item.Risk = Risk.Review;
            return item;
        }

        // Service Worker CacheStorage is deliberately excluded: some web apps keep offline data there.
        static readonly string[] ChromiumCacheDirs = { "Cache", "Code Cache", "GPUCache", @"Service Worker\ScriptCache" };

        static void AddChromium(List<CleanupItem> list, string id, string title, string userData, string[] procs, string procName, bool verified)
        {
            if (!Directory.Exists(userData)) return;
            var folders = new List<string>();
            foreach (var profile in SafeDirs(userData))
            {
                string name = Path.GetFileName(profile);
                if (name != "Default" && !name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) && name != "Guest Profile") continue;
                foreach (var c in ChromiumCacheDirs) folders.Add(Path.Combine(profile, c));
            }
            folders.Add(Path.Combine(userData, "ShaderCache"));
            folders.Add(Path.Combine(userData, "GrShaderCache"));
            var item = new CleanupItem
            {
                Id = id, Group = "Browsers", Title = title, Icon = "IcDownload", BlockingProcesses = procs, BlockingName = procName,
                Description = "Cached web pages, images and scripts for every profile. History, passwords, cookies, logins and offline site data are not touched.",
            };
            if (!verified)
            {
                OpenOnly(item);
                item.Description = "Cached web pages and images. Clear them from the browser's own settings (Privacy > Clear browsing data > Cached images and files).";
                item.OpenTarget = userData;
            }
            Add(list, item, folders.ToArray());
        }

        static void AddChromiumApp(List<CleanupItem> list, string id, string title, string root, string[] procs, string procName, bool verified)
        {
            if (!Directory.Exists(root)) return;
            var item = new CleanupItem
            {
                Id = id, Group = "Apps", Title = title, Icon = "IcApps", BlockingProcesses = procs, BlockingName = procName,
                Description = "Web caches of the app. Your account, messages and settings are not touched.",
            };
            if (!verified)
            {
                OpenOnly(item);
                item.Description = "Web caches of the app. Close the app, then delete the Cache, Code Cache and GPUCache folders inside.";
                item.OpenTarget = root;
            }
            Add(list, item, Path.Combine(root, "Cache"), Path.Combine(root, "Code Cache"), Path.Combine(root, "GPUCache"), Path.Combine(root, @"Service Worker\ScriptCache"));
        }

        static long NodeSize(FileTree t, string path)
        {
            if (t == null) return -1;
            int n = t.FindByPath(path);
            return n >= 0 ? t.Alloc[n] : 0;
        }

        static long RootFileSize(FileTree t, string name)
        {
            if (t != null)
            {
                int vr = t.FindByPath(SystemDrive);
                if (vr >= 0)
                {
                    int n = t.FindChild(vr, name);
                    return n >= 0 ? t.Alloc[n] : 0;
                }
            }
            try
            {
                var fi = new DirectoryInfo(SystemDrive).GetFiles(name);
                return fi.Length > 0 ? fi[0].Length : 0;
            }
            catch { return -1; }
        }

        /// <summary>Measures an item (folders are walked directly, big system items come from the scan).</summary>
        public static void Measure(CleanupItem item, FileTree tree, CancellationToken ct)
        {
            item.Note = "";
            try
            {
                if (item.Action == CleanupAction.EmptyRecycleBin)
                {
                    if (ShellOps.QueryRecycleBin(null, out long bytes, out long count))
                    {
                        item.Bytes = bytes;
                        item.Files = (int)Math.Min(int.MaxValue, count);
                    }
                }
                else if (item.TreeMeasure != null)
                {
                    bool treeOnSystem = tree != null && string.Equals(tree.VolumeRoot, SystemDrive, StringComparison.OrdinalIgnoreCase);
                    item.Bytes = item.TreeMeasure(treeOnSystem ? tree : null);
                    if (item.Bytes < 0) item.Note = "Scan drive " + SystemDrive.TrimEnd('\\') + " to measure.";
                    else if (item.Id == "restore-points" && treeOnSystem && tree.ScanMethod != "NTFS MFT") item.Note = "Only measurable when scanned as administrator.";
                }
                else if (item.Folders.Count > 0)
                {
                    long total = 0;
                    int files = 0, failed = 0;
                    foreach (var f in item.Folders)
                    {
                        var r = CleanupRunner.Measure(f, item.FilePattern, item.MinAge, ct, item.ExcludeDirs);
                        total += r.Bytes;
                        files += r.Files;
                        failed += r.Failed;
                    }
                    item.Bytes = total;
                    item.Files = files;
                    if (failed > 0 && item.NeedsAdmin && !Elevation.IsAdministrator) item.Note = "Needs administrator rights to measure and clean fully.";
                }
                else if (item.FixedEstimate > 0)
                {
                    item.Bytes = item.FixedEstimate;
                    item.Note = "Typical saving (estimate).";
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { item.Note = ex.Message; }
            item.Measured = true;
        }

        public static CleanupRunner.Result Clean(CleanupItem item, CancellationToken ct, CleanupRunner.Progress progress = null)
        {
            var total = new CleanupRunner.Result();
            if (item.Action != CleanupAction.CleanFolders) return total; // open-only items are never deleted automatically
            foreach (var f in item.Folders)
            {
                var r = CleanupRunner.Clean(f, item.FilePattern, item.MinAge, ct, item.ExcludeDirs, progress);
                total.Bytes += r.Bytes;
                total.Files += r.Files;
                total.Failed += r.Failed;
                total.Skipped += r.Skipped;
                foreach (var e in r.Errors) if (total.Errors.Count < 10) total.Errors.Add(e);
            }
            return total;
        }

        public static string RunCommand(CleanupItem item)
        {
            try
            {
                // Windows' own programs by their full path, and started in Windows' folder: cmd.exe looks for what it
                // is told to run (powercfg, Dism, compact) in the folder it starts in before anywhere else
                var psi = new ProcessStartInfo(ShellOps.OwnProgram(item.CommandFile), item.CommandArgs)
                    { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory };
                if (item.CommandElevated && !Elevation.IsAdministrator) psi.Verb = "runas";
                Process.Start(psi);
                return null;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Canceled."; }
            catch (Exception ex) { return ex.Message; }
        }

        public static void Open(CleanupItem item) => ShellOps.OpenWithShell(item.OpenTarget);
    }
}
