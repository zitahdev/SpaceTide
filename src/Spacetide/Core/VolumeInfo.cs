using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Spacetide.Core
{
    public enum DriveKind { Unknown, Removable, Fixed, Network, Optical, RamDisk }

    /// <summary>Static information about a volume (file system, capacity, device type).</summary>
    public sealed class VolumeInfo
    {
        public string Root = "";          // "C:\" or "\\server\share\"
        public char Letter;               // 'C' or '\0'
        public string Label = "";
        public string FileSystem = "";
        public long TotalBytes, FreeBytes;
        public uint ClusterSize, SectorSize;
        public DriveKind Kind;
        public bool? SeekPenalty;         // true = rotational disk
        public bool? Trim;                // true = the drive erases clusters Windows reports as freed (an SSD)
        public string BusType = "";       // NVMe / SATA / USB / ...
        public string Model = "";
        public bool IsReady;
        internal Drives.DriveReader.EjectTarget Eject;
        internal bool? JournalActive;
        internal long JournalTargetBytes;
        internal string JournalVolumeName;  // remembers which volume the drive card offered to configure

        internal void ReadChangeJournal()
        {
            Scanning.UsnJournal.Query(Root, out JournalActive, out JournalTargetBytes);
            JournalVolumeName = JournalActive == false ? VolumeName(Letter) : null;
        }

        internal static string VolumeName(char letter)
        {
            if (letter < 'A' || letter > 'Z') return null;
            var name = new StringBuilder(64);
            return Native.GetVolumeNameForVolumeMountPointW(letter + @":\", name, 64) ? name.ToString().TrimEnd('\\') : null;
        }

        public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
        public bool IsNtfs => string.Equals(FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The file system as people know it, for the window.  Windows says "FAT" for FAT12 and FAT16 alike; which of
        /// the two it is follows from how many clusters the volume has (fewer than 4,085: FAT12 - a floppy, a tiny card).
        /// </summary>
        public string FileSystemName =>
            !string.Equals(FileSystem, "FAT", StringComparison.OrdinalIgnoreCase) || ClusterSize == 0 || TotalBytes <= 0 ? FileSystem
            : TotalBytes / ClusterSize < 4085 ? "FAT12" : "FAT16";
        public bool IsLocal => Kind == DriveKind.Fixed || Kind == DriveKind.Removable || Kind == DriveKind.RamDisk;

        internal string DisplayLabel => !string.IsNullOrWhiteSpace(Label) ? Label :
            Kind == DriveKind.Removable ? "Removable drive" : Kind == DriveKind.Network ? "Network drive" : "Local disk";

        public string DisplayName => Letter != '\0' ? $"{DisplayLabel} ({Letter}:)" : $"{DisplayLabel} ({Root})";

        public string DeviceDescription
        {
            get
            {
                string media = SeekPenalty == true ? "HDD" : SeekPenalty == false ? "SSD" : "";
                if (Kind == DriveKind.Network) return "Network";
                if (Kind == DriveKind.Removable && media == "") media = "Removable";
                if (BusType == "NVMe" && media == "SSD") return "NVMe SSD";
                return (BusType + " " + media).Trim();
            }
        }

        /// <summary>Recommended directory-enumeration parallelism for this device.</summary>
        public int RecommendedThreads
        {
            get
            {
                int cpu = Environment.ProcessorCount;
                if (Kind == DriveKind.Network) return 24;
                if (SeekPenalty == true) return 4;
                // Concurrent folder opens contend inside Windows on local NTFS NVMe drives.
                int limit = Kind == DriveKind.Fixed && IsNtfs && SeekPenalty == false && BusType == "NVMe" ? 8 : 32;
                return Math.Max(4, Math.Min(cpu * 2, limit));
            }
        }

        public static string GetVolumeRoot(string path)
        {
            var sb = new StringBuilder(1024);
            if (Native.GetVolumePathNameW(path, sb, sb.Capacity)) return sb.ToString();
            return Path.GetPathRoot(path) ?? path;
        }

        /// <summary>
        /// True when <paramref name="folder"/> is on a network drive that is a share of the drive
        /// <paramref name="sourceRoot"/> of this PC (\\localhost\c$, or a letter mapped to one): the same volume under
        /// another name, known by its serial number.  Asked of network paths only: two local drives can share a serial
        /// number (one cloned from the other) and still be two drives.
        /// </summary>
        public static bool IsShareOf(string folder, string sourceRoot)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(sourceRoot)) return false;
                string root = GetVolumeRoot(Path.GetFullPath(folder));
                if (!root.EndsWith("\\")) root += "\\";
                if (!root.StartsWith(@"\\") && Native.GetDriveTypeW(root) != 4) return false;
                string source = sourceRoot.EndsWith("\\") ? sourceRoot : sourceRoot + "\\";
                return Native.GetVolumeInformationW(root, null, 0, out uint there, out _, out _, null, 0) &&
                       Native.GetVolumeInformationW(source, null, 0, out uint here, out _, out _, null, 0) && there == here;
            }
            catch { return false; }
        }

        public static VolumeInfo ForPath(string path)
        {
            string root = GetVolumeRoot(path);
            if (!root.EndsWith("\\")) root += "\\";
            return Query(root);
        }

        /// <summary>Every drive with a letter that is ready.  <paramref name="localOnly"/>: only fixed, removable and RAM
        /// drives are asked about themselves - a network drive whose server is off answers only when Windows gives up
        /// on it, and a disc drive spins up its disc.</summary>
        public static List<VolumeInfo> GetAll(bool localOnly = false)
        {
            var list = new List<VolumeInfo>();
            uint mask = Native.GetLogicalDrives();
            for (int i = 0; i < 26; i++)
            {
                if ((mask & (1u << i)) == 0) continue;
                string root = (char)('A' + i) + ":\\";
                uint type = localOnly ? Native.GetDriveTypeW(root) : 0;
                if (localOnly && type != 2 && type != 3 && type != 6) continue;    // (removable, fixed, RAM: as IsLocal)
                var v = Query(root);
                if (v.IsReady) list.Add(v);
            }
            return list;
        }

        /// <summary>
        /// True for the root of a drive with a letter ("C:\" or "C:"), the only roots that \\.\C: opens.  A drive
        /// mounted in a folder ("C:\Mount\Data\") has no letter of its own: \\.\C: is the drive it is mounted on, so its
        /// index, change journal and clusters are never read through that name.
        /// </summary>
        public static bool IsLetterRoot(string root) =>
            !string.IsNullOrEmpty(root) && root.Length <= 3 && root.Length >= 2 && root[1] == ':' && char.IsLetter(root[0]) &&
            (root.Length == 2 || root[2] == '\\');

        public static unsafe VolumeInfo Query(string root)
        {
            var v = new VolumeInfo { Root = root };
            if (IsLetterRoot(root)) v.Letter = char.ToUpperInvariant(root[0]);
            switch (Native.GetDriveTypeW(root))
            {
                case 2: v.Kind = DriveKind.Removable; break;
                case 3: v.Kind = DriveKind.Fixed; break;
                case 4: v.Kind = DriveKind.Network; break;
                case 5: v.Kind = DriveKind.Optical; break;
                case 6: v.Kind = DriveKind.RamDisk; break;
                default: v.Kind = DriveKind.Unknown; break;
            }
            if (root.StartsWith(@"\\")) v.Kind = DriveKind.Network;

            var label = new StringBuilder(261);
            var fs = new StringBuilder(261);
            if (Native.GetVolumeInformationW(root, label, label.Capacity, out _, out _, out _, fs, fs.Capacity))
            {
                v.Label = label.ToString();
                v.FileSystem = fs.ToString();
                v.IsReady = true;
            }
            if (Native.GetDiskFreeSpaceExW(root, out _, out ulong total, out ulong free))
            {
                v.TotalBytes = (long)total;
                v.FreeBytes = (long)free;
                v.IsReady = true;
            }
            if (Native.GetDiskFreeSpaceW(root, out uint spc, out uint bps, out _, out _))
            {
                v.ClusterSize = spc * bps;
                v.SectorSize = bps;
            }
            if (v.Letter != '\0' && v.Kind != DriveKind.Network && v.IsReady) QueryDevice(v);
            return v;
        }

        // ---- storage device properties (works without administrator rights) ----

        [StructLayout(LayoutKind.Sequential)]
        struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public int Additional; }

        static unsafe void QueryDevice(VolumeInfo v)
        {
            using (var h = Native.CreateFileW(@"\\.\" + v.Letter + ":", 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return;
                byte* buf = stackalloc byte[1024];
                var q = new STORAGE_PROPERTY_QUERY { PropertyId = 7 /* StorageDeviceSeekPenaltyProperty */, QueryType = 0 };
                if (Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, &q, (uint)sizeof(STORAGE_PROPERTY_QUERY), buf, 1024, out uint ret, IntPtr.Zero) && ret >= 9)
                    v.SeekPenalty = buf[8] != 0;

                q.PropertyId = 8; // StorageDeviceTrimProperty
                if (Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, &q, (uint)sizeof(STORAGE_PROPERTY_QUERY), buf, 1024, out ret, IntPtr.Zero) && ret >= 9)
                    v.Trim = buf[8] != 0;

                q.PropertyId = 0; // StorageDeviceProperty
                if (Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, &q, (uint)sizeof(STORAGE_PROPERTY_QUERY), buf, 1024, out ret, IntPtr.Zero) && ret >= 36)
                {
                    uint productOfs = *(uint*)(buf + 16);
                    uint vendorOfs = *(uint*)(buf + 12);
                    int bus = *(int*)(buf + 28);
                    v.BusType = bus switch
                    {
                        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "1394", 6 => "Fibre", 7 => "USB", 8 => "RAID",
                        9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 14 => "Virtual",
                        15 => "Storage Spaces", 17 => "NVMe", _ => "",
                    };
                    string vendor = ReadAnsi(buf, vendorOfs, ret);
                    string product = ReadAnsi(buf, productOfs, ret);
                    v.Model = (vendor + " " + product).Trim();
                }
            }
        }

        static unsafe string ReadAnsi(byte* buf, uint ofs, uint len)
        {
            if (ofs == 0 || ofs >= len) return "";
            var sb = new StringBuilder();
            for (uint i = ofs; i < len && buf[i] != 0; i++) sb.Append((char)buf[i]);
            return sb.ToString().Trim();
        }
    }
}
