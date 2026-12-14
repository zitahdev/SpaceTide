using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core
{
    /// <summary>One Linux distro of the Windows Subsystem for Linux (WSL), as Windows has it on record.</summary>
    public sealed class WslDistro
    {
        public string Name = "";
        /// <summary>1: its files are ordinary files in a folder of the Windows drive.  2: they are inside one disk
        /// file (ext4.vhdx), in a Linux file system of their own.</summary>
        public int Version = 2;
        public bool IsDefault;
        /// <summary>WSL 2: the disk file all of the distro is in.  Empty for WSL 1.</summary>
        public string DiskFile = "";
        /// <summary>WSL 1: the folder its files are in.  Empty for WSL 2.</summary>
        public string Folder = "";
        /// <summary>WSL 2: how much of the Windows drive the disk file takes; -1 when it is not there or cannot be asked.</summary>
        public long DiskFileBytes = -1;
        /// <summary>Docker Desktop's distro: the second disk file, on which Docker keeps its images, containers and
        /// volumes.  WSL has no record of it; it is beside the distro's own (...\main and ...\disk, also where the
        /// user moved them).  Empty for any other distro.</summary>
        public string DataDisk = "";
        /// <summary>The same three as their drive has them, where a link is on the way to one (a distro's folder
        /// moved to another drive and linked back): what a scan of that drive finds it under.  Empty where that is
        /// the path above, or it is not there.</summary>
        public string RealDiskFile = "", RealFolder = "", RealDataDisk = "";

        /// <summary>Where Windows shows the distro's files.  Reading anything there starts the distro.</summary>
        public string Root => Wsl.BridgeRoot + Name;
    }

    /// <summary>
    /// What SpaceTide knows about WSL.  A distro's files are not on a Windows drive the way other files are: a WSL 2
    /// distro is one large disk file with a Linux file system (ext4) inside, which only the running distro can read,
    /// and Windows shows its files under \\wsl.localhost\name by asking it.  So looking inside means starting the
    /// distro - which nothing here does unless the user asked for exactly that.  Finding out which distros there
    /// are, and how large their disk files have grown, needs nothing started: that is in the registry and on the drive.
    /// </summary>
    public static class Wsl
    {
        const string NewBridge = @"\\wsl.localhost\", OldBridge = @"\\wsl$\";
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

        static string _bridge;

        /// <summary>The start of a distro's path: \\wsl.localhost\ on Windows 11, \\wsl$\ before it (which every
        /// version understands, but Windows 11 shows the newer one).</summary>
        public static string BridgeRoot
        {
            get
            {
                if (_bridge != null) return _bridge;
                int build = 0;
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                        int.TryParse(k?.GetValue("CurrentBuildNumber") as string, out build);
                }
                catch { }
                return _bridge = build >= 22000 ? NewBridge : OldBridge;
            }
        }

        /// <summary>The distros installed for this user, by name.  Read from the registry and the drive: nothing is
        /// started by asking.</summary>
        public static List<WslDistro> Distros()
        {
            var list = new List<WslDistro>();
            try
            {
                using (var lxss = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (lxss == null) return list;
                    string def = lxss.GetValue("DefaultDistribution") as string ?? "";
                    foreach (string id in lxss.GetSubKeyNames())
                        using (var k = lxss.OpenSubKey(id))
                        {
                            if (k == null) continue;
                            var d = FromRecord(k.GetValue("DistributionName") as string, k.GetValue("BasePath") as string, k.GetValue("VhdFileName") as string,
                                               k.GetValue("Version") as int? ?? 2, k.GetValue("State") as int? ?? 1);
                            if (d == null) continue;
                            d.IsDefault = string.Equals(id, def, StringComparison.OrdinalIgnoreCase);
                            if (d.DiskFile.Length > 0) d.DiskFileBytes = SizeOf(d.DiskFile);
                            Resolve(d);
                            list.Add(d);
                        }
                }
            }
            catch { }
            return list.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// A distro from what its registry key says; null for one that is not there to look at (half installed or
        /// being removed, or a record without a name or a place).
        /// </summary>
        internal static WslDistro FromRecord(string name, string basePath, string vhdFileName, int version, int state)
        {
            if (state != 1 || !IsName(name) || string.IsNullOrWhiteSpace(basePath)) return null;
            string folder = basePath.Trim();
            if (folder.StartsWith(@"\\?\", StringComparison.Ordinal)) folder = folder.Substring(4);
            folder = folder.TrimEnd('\\');
            var d = new WslDistro { Name = name, Version = version == 1 ? 1 : 2 };
            if (d.Version == 1) d.Folder = folder + @"\rootfs";
            else d.DiskFile = folder + "\\" + (string.IsNullOrWhiteSpace(vhdFileName) ? "ext4.vhdx" : vhdFileName.Trim());
            // Docker Desktop's images are on a disk of their own, which is on no record: named here by where Docker puts it
            int up = folder.LastIndexOf('\\');
            if (d.Version == 2 && up >= 2 && name.Equals("docker-desktop", StringComparison.OrdinalIgnoreCase))
                d.DataDisk = folder.Substring(0, up) + @"\disk\docker_data.vhdx";
            return d;
        }

        /// <summary>Fills in a distro's disks as their drive has them (<see cref="WslDistro.RealDiskFile"/>): asked of
        /// the drive, without reading a disk or starting anything.</summary>
        internal static void Resolve(WslDistro d)
        {
            string Other(string path)
            {
                string real = path.Length > 0 ? Safety.RealPath(path) : null;
                return real == null || string.Equals(real, path, StringComparison.OrdinalIgnoreCase) ? "" : real;
            }
            d.RealDiskFile = Other(d.DiskFile);
            d.RealFolder = Other(d.Folder);
            d.RealDataDisk = Other(d.DataDisk);
        }

        /// <summary>A distro's name as WSL allows it: letters, digits, dots, dashes and underscores.  Anything else
        /// is not passed to a command line.</summary>
        public static bool IsName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
            foreach (char c in name)
                if (!(c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_'))) return false;
            return true;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileSizeEx(SafeFileHandle h, out long size);

        /// <summary>A file's size as it is now.  (The folder's entry for a file that is open and growing - a running
        /// distro's disk - can be hours behind; the file itself is asked, without reading or locking it.)</summary>
        static long SizeOf(string file)
        {
            try
            {
                using (var h = Native.CreateFileW(file, 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
                    if (!h.IsInvalid && GetFileSizeEx(h, out long size)) return size;
                return new FileInfo(file).Length;
            }
            catch { return -1; }
        }

        // ------------------------------------------------------------------ paths

        /// <summary>Whether a path is inside a distro as Windows shows it (\\wsl.localhost\name\... or \\wsl$\name\...).</summary>
        public static bool IsBridgePath(string path) => TryParse(path, out _, out _);

        /// <summary>Whether a scan - of one folder, or of several - reaches into a distro: such a scan starts it.</summary>
        public static bool Touches(string target) => ScanSet.Parts(target).Any(IsBridgePath);

        /// <summary>
        /// Takes such a path apart: the distro, and the path inside it as Linux writes it ("/home/me").  The few
        /// characters a Linux name may have and a Windows name may not arrive as Windows shows them, moved up into
        /// Unicode's private range, and are put back.
        /// </summary>
        public static bool TryParse(string path, out string distro, out string linuxPath)
        {
            distro = linuxPath = null;
            string p = (path ?? "").Trim();
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
            string rest = p.StartsWith(NewBridge, StringComparison.OrdinalIgnoreCase) ? p.Substring(NewBridge.Length)
                        : p.StartsWith(OldBridge, StringComparison.OrdinalIgnoreCase) ? p.Substring(OldBridge.Length) : null;
            if (rest == null) return false;
            string[] parts = rest.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !IsName(parts[0])) return false;
            distro = parts[0];
            var sb = new StringBuilder();
            for (int i = 1; i < parts.Length; i++)
            {
                sb.Append('/');
                foreach (char c in parts[i]) sb.Append(c > 0xF000 && c < 0xF080 && ForWindows((char)(c - 0xF000)) == c ? (char)(c - 0xF000) : c);
            }
            linuxPath = sb.Length == 0 ? "/" : sb.ToString();
            return true;
        }

        /// <summary>A character of a Linux name as Windows shows it: one a Windows name may not have (\ : * ? " &lt; &gt; |
        /// and control characters) is moved up into Unicode's private range, as the bridge does it.</summary>
        internal static char ForWindows(char c) =>
            c < 32 || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|' ? (char)(0xF000 + c) : c;

        // ------------------------------------------------------------------ what belongs to a distro

        static List<WslDistro> _known;
        static DateTime _knownAt;
#if TESTS   // the developer copy only: its tests name distros that are not this PC's
        internal static List<WslDistro> Pretend;
#endif

        /// <summary>The distros, asked for at most once a minute (the checks before a delete ask for every file).</summary>
        static List<WslDistro> Known()
        {
#if TESTS
            if (Pretend != null) return Pretend;
#endif
            var known = _known;
            if (known == null || (DateTime.UtcNow - _knownAt).Duration().TotalSeconds > 60)
            {
                _known = known = Distros();
                _knownAt = DateTime.UtcNow;
            }
            return known;
        }

        /// <summary>
        /// Why a file or folder must be left alone because of WSL, as a sentence; null when WSL has nothing to do
        /// with it.  Inside a distro SpaceTide only looks.  And on the Windows drive, a WSL 2 distro's disk file is
        /// the whole distro, and a WSL 1 distro's folder holds files only Linux may change.
        /// </summary>
        public static string WhyLeftAlone(string path) => WhyLeftAlone(path, null);

        internal static string WhyLeftAlone(string path, List<WslDistro> distros)
        {
            switch (Belongs(path, distros, out string name))
            {
                case 1: return "This is inside the Linux distro " + name + " (WSL). SpaceTide only looks there: Linux has its own rules about who may change a file, and nothing deleted there goes to the Recycle Bin. Change it from Linux.";
                case 2: return "This file is the whole Linux distro " + name + " (WSL): every file in it is inside this one. To remove the distro, use \"wsl --unregister " + name + "\"; to see what is in it, use its card on Overview.";
                case 3: return "This is inside the Linux distro " + name + " (WSL 1). Its files carry Linux's own details, which a change made from Windows loses. Change it from Linux.";
                case 4: return "This file is the disk Docker Desktop keeps its images, containers and volumes on: all of them are inside this one file. To free space, remove what you no longer need in Docker Desktop.";
                default: return null;
            }
        }

        /// <summary>
        /// Why a folder must be left alone because of what is in it, as a sentence; null when it holds nothing of
        /// WSL's.  A folder with a distro's disk file, a WSL 1 distro's folder or Docker's data disk anywhere inside
        /// takes that with it when it goes, so it is as protected as what it holds - picked along with it or not.
        /// </summary>
        public static string WhyHolderLeftAlone(string folder) => WhyHolderLeftAlone(folder, null);

        internal static string WhyHolderLeftAlone(string folder, List<WslDistro> distros)
        {
            if (string.IsNullOrEmpty(folder) || folder.Length < 2 || folder[1] != ':') return null;
            foreach (var d in distros ?? Known())
            {
                if (Safety.Holds(folder, d.DiskFile) || Safety.Holds(folder, d.Folder) || Safety.Holds(folder, d.RealDiskFile) || Safety.Holds(folder, d.RealFolder))
                    return "This folder holds the Linux distro " + d.Name + " (WSL), which would go with it. To remove the distro, use \"wsl --unregister " + d.Name + "\". Look inside the folder for what else is large.";
                if (Safety.Holds(folder, d.DataDisk) || Safety.Holds(folder, d.RealDataDisk))
                    return "This folder holds the disk Docker Desktop keeps its images, containers and volumes on, which would go with it. Look inside the folder for what else is large.";
            }
            return null;
        }

        /// <summary>The same in a few words, for the lists of the rename and move tools ("not renamed: ...").</summary>
        public static string WhyNotOrganized(string path)
        {
            switch (Belongs(path, null, out string name))
            {
                case 1: return "inside the Linux distro " + name + ", where SpaceTide only looks";
                case 2: return "the disk of the Linux distro " + name + ": the whole distro is this file";
                case 3: return "inside the Linux distro " + name + ", whose files only Linux may change";
                case 4: return "the disk Docker Desktop keeps its images and containers on";
                default: return null;
            }
        }

        /// <summary>How a path belongs to a distro: 1 inside it as Windows shows it, 2 its disk file, 3 inside a
        /// WSL 1 distro's folder, 4 the data disk of Docker Desktop's; 0 not at all.  (Asked for every file of a
        /// rename: the usual answer must be quick.)</summary>
        static int Belongs(string path, List<WslDistro> distros, out string name)
        {
            name = null;
            if (string.IsNullOrEmpty(path) || path.Length < 3) return 0;
            if (path[0] == '\\') return TryParse(path, out name, out _) ? 1 : 0;
            if (path[1] != ':') return 0;   // on a Windows drive: only such a path can be a distro's disk or folder
            foreach (var d in distros ?? Known())
            {
                name = d.Name;
                if (Is(path, d.DiskFile) || Is(path, d.RealDiskFile)) return 2;
                if (In(path, d.Folder) || In(path, d.RealFolder)) return 3;
                if (Is(path, d.DataDisk) || Is(path, d.RealDataDisk)) return 4;
            }
            name = null;
            return 0;
        }

        // Rename normally checks the whole directory once. In a folder with a distro
        // disk, the disk itself needs checking by name even when its siblings are ordinary files.
        internal static bool ContainsDisk(string folder)
        {
            bool Here(string file) => file.Length > 0 && file.LastIndexOf('\\') == folder.Length && Safety.Holds(folder, file);
            foreach (var d in Known())
                if (Here(d.DiskFile) || Here(d.RealDiskFile) || Here(d.DataDisk) || Here(d.RealDataDisk)) return true;
            return false;
        }

        static bool Is(string path, string file) =>
            file.Length > 0 && path.Length >= file.Length && string.Equals(path.TrimEnd('\\'), file, StringComparison.OrdinalIgnoreCase);

        static bool In(string path, string folder) => folder.Length > 0 && path.Length >= folder.Length && Safety.IsUnder(path, folder);
    }
}
