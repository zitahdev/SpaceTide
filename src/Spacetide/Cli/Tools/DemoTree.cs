using System;
using System.Collections.Generic;
using Spacetide.Core;
using Spacetide.Core.Cleanup;

namespace Spacetide.Cli
{
    /// <summary>
    /// A made-up drive for the screenshots in the README and on the website: the folders a typical PC has, with
    /// believable sizes, file types and ages - and nothing from the PC the pictures are made on.  It exists only in
    /// memory; the same seed gives the same drive.  Used by --render --demo and --demo-history demo.
    /// </summary>
    static class DemoTree
    {
        // The public Cleanup picture shows full paths. Its paths and estimates both come from the made-up drive.
        internal static List<CleanupItem> Cleanup(FileTree tree)
        {
            const string local = @"C:\Users\Alex\AppData\Local\";
            var paths = new Dictionary<string, string>
            {
                ["temp-user"] = local + "Temp", ["temp-windows"] = @"C:\Windows\Temp", ["recycle"] = @"C:\$Recycle.Bin",
                ["wu-cache"] = @"C:\Windows\SoftwareDistribution\Download", ["shader-cache"] = local + @"NVIDIA\DXCache",
                ["chrome-cache"] = local + @"Google\Chrome\User Data\Default\Cache\Cache_Data",
                ["edge-cache"] = local + @"Microsoft\Edge\User Data\Default\Cache\Cache_Data", ["npm-cache"] = local + @"npm-cache\_cacache",
            };
            var items = CleanupCatalog.Build();
            items.RemoveAll(i => !paths.ContainsKey(i.Id));
            foreach (var item in items)
            {
                string path = paths[item.Id];
                item.Folders.Clear();
                if (item.Action == CleanupAction.CleanFolders) item.Folders.Add(path);
                item.Bytes = 0;
                int node = tree.FindByPath(path);
                if (node >= 0)
                {
                    long cutoff = (tree.ScannedAt.ToUniversalTime() - item.MinAge).ToFileTimeUtc();
                    foreach (int file in tree.Descendants(node))
                        if (!tree.IsDir(file) && tree.Modified[file] <= cutoff) { item.Bytes += tree.Size[file]; item.Files++; }
                }
                item.Measured = true;
            }
            return items;
        }

        /// <summary>One folder of the drive: how many files, how much data, what kind, how old (days, newest-oldest).</summary>
        sealed class Spec
        {
            public string Path;
            public int Files;
            public double GB;
            public string[] Ext;
            public int NewestDays, OldestDays;
            public int Subfolders;      // the files are spread over this many sub folders (0: all in the folder itself)
            public string[] SubNames;   // their names (else numbered)
        }

        static Spec F(string path, int files, double gb, string ext, int newest, int oldest, int subs = 0, string subNames = null) =>
            new Spec { Path = path, Files = files, GB = gb, Ext = ext.Split(','), NewestDays = newest, OldestDays = oldest, Subfolders = subs, SubNames = subNames?.Split(',') };

        static readonly Spec[] Drive =
        {
            // the user's own files
            F(@"Users\Alex\Videos\Family", 160, 41.5, "mp4,mov", 20, 1400, 6, "2021,2022,2023,2024,2025,2026"),
            F(@"Users\Alex\Videos\Screen recordings", 70, 13.2, "mp4", 0, 60),
            F(@"Users\Alex\Pictures\Camera Roll", 5200, 24.8, "jpg,heic,png", 1, 1500, 8, "2019,2020,2021,2022,2023,2024,2025,2026"),
            F(@"Users\Alex\Pictures\Wallpapers", 240, 0.9, "jpg,png", 100, 900),
            F(@"Users\Alex\Music\Library", 3400, 18.6, "flac,mp3", 200, 2500, 40),
            F(@"Users\Alex\Documents\Taxes", 180, 0.4, "pdf,xlsx", 30, 1500),
            F(@"Users\Alex\Documents\Work", 1300, 3.9, "docx,pptx,xlsx,pdf", 0, 700, 12),
            F(@"Users\Alex\Documents\Virtual Machines\Ubuntu 24.04", 6, 38.0, "vmdk,vmx,nvram", 3, 90),
            F(@"Users\Alex\Downloads", 420, 16.7, "zip,exe,msi,iso,pdf,mp4", 0, 400),
            F(@"Users\Alex\OneDrive\Photos", 2100, 9.5, "jpg,heic", 5, 800, 4),
            // caches and temporary files - what the Cleanup page finds
            F(@"Users\Alex\AppData\Local\Temp", 3100, 4.3, "tmp,log,etl,dmp", 0, 120, 30),
            F(@"Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data", 9800, 1.7, "", 0, 30),
            F(@"Users\Alex\AppData\Local\Microsoft\Edge\User Data\Default\Cache\Cache_Data", 5200, 0.8, "", 0, 30),
            F(@"Users\Alex\AppData\Local\npm-cache\_cacache", 41000, 3.6, "", 2, 300, 60),
            F(@"Users\Alex\AppData\Local\NVIDIA\DXCache", 900, 1.2, "bin,toc", 1, 60),
            F(@"Users\Alex\AppData\Roaming\Spotify\Storage", 4200, 6.1, "file", 0, 90, 16),
            F(@"Users\Alex\AppData\Local\Packages\Microsoft.WindowsTerminal\LocalState", 30, 0.02, "json,log", 0, 30),
            // projects, with the build folders the Cleanup page lists
            F(@"Users\Alex\source\repos\web-shop\node_modules", 52000, 1.4, "js,json,map,ts,md", 6, 200, 420),
            F(@"Users\Alex\source\repos\web-shop\src", 640, 0.04, "ts,tsx,css,svg", 0, 90, 18),
            F(@"Users\Alex\source\repos\web-shop\dist", 300, 0.12, "js,css,map", 0, 6),
            F(@"Users\Alex\source\repos\tide-engine\build", 2600, 7.4, "obj,pdb,lib,exe,dll", 0, 14, 22),
            F(@"Users\Alex\source\repos\tide-engine\src", 1800, 0.09, "cpp,h,cmake", 0, 400, 30),
            F(@"Users\Alex\source\repos\tide-engine\assets", 900, 5.2, "png,wav,fbx", 2, 300, 9),
            F(@"Users\Alex\.gradle\caches", 14000, 2.9, "jar,bin,lock", 10, 500, 80),
            F(@"Users\Alex\.nuget\packages", 22000, 3.3, "dll,nupkg,xml", 15, 600, 300),
            // programs and games
            F(@"Program Files\Adobe\Photoshop 2026", 6400, 4.9, "dll,exe,8bf,dat", 25, 60, 30),
            F(@"Program Files\Adobe\Premiere Pro 2026", 7100, 6.2, "dll,exe,prm", 25, 60, 30),
            F(@"Program Files\Microsoft Office\root", 9300, 4.6, "dll,exe,dat", 12, 40, 40),
            F(@"Program Files\Docker\Docker\resources", 600, 2.2, "exe,dll,iso", 8, 30, 6),
            F(@"Program Files\PostgreSQL\17", 3100, 1.7, "dll,exe,sql", 40, 200, 12),
            F(@"Program Files (x86)\Steam\steamapps\common\Skyreach", 2300, 92.4, "pak,bin,dll,exe", 3, 400, 12),
            F(@"Program Files (x86)\Steam\steamapps\common\Driftline Rally", 1400, 48.7, "pak,bin,exe", 9, 300, 8),
            F(@"Program Files (x86)\Steam\steamapps\common\Lanternfall", 900, 21.3, "pak,bin,exe", 40, 700, 6),
            F(@"Program Files (x86)\Steam\steamapps\shadercache", 1200, 3.4, "bin", 0, 30, 10),
            F(@"Program Files (x86)\Steam\steamapps\downloading", 40, 6.8, "pak", 0, 1),
            // Windows itself
            F(@"Windows\WinSxS", 62000, 10.4, "dll,manifest,cat,mum", 20, 900, 500),
            F(@"Windows\System32", 19000, 6.8, "dll,exe,sys,mui", 20, 900, 60),
            F(@"Windows\SysWOW64", 9000, 2.1, "dll,exe", 20, 900, 20),
            F(@"Windows\Installer", 420, 3.3, "msi,msp", 30, 1200),
            F(@"Windows\SoftwareDistribution\Download", 260, 2.6, "cab,esd,psf", 2, 40, 12),
            F(@"Windows\Temp", 700, 0.6, "tmp,log", 0, 60),
            F(@"ProgramData\Package Cache", 800, 2.4, "msi,cab,exe", 30, 900, 70),
            F(@"ProgramData\Microsoft\Windows Defender\Definition Updates", 40, 0.5, "vdm", 0, 10, 2),
        };

        /// <summary>Files at the top of the drive (name, GB, NTFS's own files are marked as such).</summary>
        static readonly (string Name, double GB, bool System)[] TopFiles =
        {
            ("pagefile.sys", 12.0, true),
            ("hiberfil.sys", 6.4, true),
            ("swapfile.sys", 0.25, true),
        };

        static readonly string[] Words = { "alpha", "brook", "cedar", "delta", "ember", "fjord", "grove", "harbor", "iris", "jade", "kestrel", "lumen", "marsh", "nova", "orbit", "pine", "quill", "reef", "slate", "tide", "umber", "vale", "willow", "zephyr" };

        /// <summary>A name such files have: camera names for photos and videos, tracks for music, and so on.</summary>
        static string FileName(string ext, DateTime when, int i, Random rnd)
        {
            string word = Words[rnd.Next(Words.Length)];
            switch (ext)
            {
                case "mp4": case "mov": return "VID_" + when.ToString("yyyyMMdd_HHmmss") + "." + ext;
                case "jpg": case "heic": return "IMG_" + (1000 + i % 9000) + "." + ext;
                case "png": return "Screenshot " + when.ToString("yyyy-MM-dd HHmmss") + ".png";
                case "flac": case "mp3": return (1 + i % 14).ToString("D2") + " - " + char.ToUpper(word[0]) + word.Substring(1) + " " + (i % 7 + 1) + "." + ext;
                case "vmdk": return "Ubuntu 24.04-disk" + (i + 1) + ".vmdk";
                case "pak": return "pakchunk" + i + "-Windows.pak";
                case "": return "f_" + (i * 2654435761u % 1000000).ToString("x6");   // browser and package caches
                case "docx": case "pptx": case "xlsx": case "pdf":
                    return char.ToUpper(word[0]) + word.Substring(1) + " " + new[] { "report", "notes", "budget", "plan", "invoice", "summary" }[i % 6] + (i % 3 == 0 ? " v" + (i % 4 + 2) : "") + "." + ext;
                default: return word + (i % 3 == 0 ? "_" + (i % 97) : "") + "." + ext;
            }
        }

        public static FileTree Make(DateTime now, int seed = 11)
        {
            var rnd = new Random(seed);
            var b = new TreeBuilder(1 << 19, 1 << 23, false);
            int root = b.AddNode(-1, @"C:\", NodeFlags.Directory);
            var folders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [""] = root };

            int Folder(string path)
            {
                if (folders.TryGetValue(path, out int id)) return id;
                int cut = path.LastIndexOf('\\');
                int parent = Folder(cut < 0 ? "" : path.Substring(0, cut));
                id = b.AddNode(parent, cut < 0 ? path : path.Substring(cut + 1), NodeFlags.Directory);   // its last change: its newest file's
                folders[path] = id;
                return id;
            }

            foreach (var s in Drive)
            {
                int dir = Folder(s.Path);
                long total = (long)(s.GB * (1L << 30));
                // sizes that vary like real files: a few large ones, many small ones
                var weights = new double[s.Files];
                double sum = 0;
                for (int i = 0; i < s.Files; i++) sum += weights[i] = Math.Exp(rnd.NextDouble() * rnd.NextDouble() * 7);
                for (int i = 0; i < s.Files; i++)
                {
                    int parent = dir;
                    if (s.Subfolders > 0)
                    {
                        int k = rnd.Next(s.Subfolders);
                        string sub = s.SubNames != null && k < s.SubNames.Length ? s.SubNames[k] : Words[k % Words.Length] + (k >= Words.Length ? "-" + (k / Words.Length) : "");
                        parent = Folder(s.Path + "\\" + sub);
                    }
                    string ext = s.Ext[rnd.Next(s.Ext.Length)];
                    // age: most files near the old end, a share recent (what the Activity colours show)
                    double t = Math.Pow(rnd.NextDouble(), 0.6);
                    double days = s.NewestDays + (s.OldestDays - s.NewestDays) * t;
                    var when = now.AddDays(-days).AddMinutes(-rnd.Next(1440));
                    int id = b.AddNode(parent, FileName(ext, when, i, rnd), NodeFlags.None);
                    long size = (long)(total * weights[i] / sum);
                    b.Size[id] = size;
                    b.Alloc[id] = (size + 4095) / 4096 * 4096;
                    b.Modified[id] = when.ToUniversalTime().ToFileTimeUtc();
                }
            }
            foreach (var f in TopFiles)
            {
                int id = b.AddNode(root, f.Name, f.System ? NodeFlags.Hidden | NodeFlags.System : NodeFlags.None);
                b.Size[id] = b.Alloc[id] = (long)(f.GB * (1L << 30));
                b.Modified[id] = now.AddHours(-3).ToUniversalTime().ToFileTimeUtc();
            }

            var tree = FileTree.Build(b, root, @"C:\", SizeMetric.OnDisk, 30);
            tree.RequestedPath = tree.VolumeRoot = @"C:\";
            tree.FileSystem = "NTFS";
            tree.ScanMethod = "NTFS MFT (made-up drive)";
            tree.ScannedAt = tree.FullScanAt = now;
            tree.Elapsed = TimeSpan.FromSeconds(2.8);
            tree.VolumeTotalBytes = 931L << 30;
            tree.VolumeFreeBytes = tree.VolumeTotalBytes - tree.Alloc[tree.Root] - (21L << 30);   // some of the drive in no file
            return tree;
        }
    }
}
