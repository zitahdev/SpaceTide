using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Drives
{
    /// <summary>
    /// Reads every drive's health the way Windows lets anyone read it - no administrator rights needed: the drive is
    /// opened only to ask questions (no read or write access), and each question is one Windows passes on to the
    /// drive for every user.  An NVMe SSD gives its health log; a SATA drive its SMART attributes (handed over with
    /// Windows' failure prediction), its IDENTIFY data and its device statistics.  All drives are read at once.
    /// A hard disk that has spun down to rest is not woken unless asked (<c>wake</c>): reading it would spin it up.
    /// </summary>
    public static unsafe partial class DriveReader
    {
        public static List<DriveHealth> ReadAll(bool wake = false, System.Threading.CancellationToken token = default)
        {
            var disks = Disks();
            var result = new DriveHealth[disks.Count];
            Parallel.For(0, disks.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, disks.Count), CancellationToken = token }, i =>
            {
                WorkPause.Point(token);
                token.ThrowIfCancellationRequested();
                result[i] = Read(disks[i].Path, disks[i].Number, disks[i].InstanceId, wake);
            });
            var byNumber = result.ToDictionary(d => d.Number);
            foreach (var v in VolumeInfo.GetAll())
            {
                WorkPause.Point(token);
                token.ThrowIfCancellationRequested();
                if (v.Letter == '\0' || !v.IsLocal) continue;
                var numbers = DisksOf(v.Letter);
                if (numbers.Count == 0) continue;
                var dv = new DriveVolume { Info = v };
                Optimization(v.Letter, dv);
                // Querying a spanned volume can touch any of its disks.
                if (v.IsNtfs && numbers.All(n => byNumber.TryGetValue(n, out var disk) && !disk.Asleep))
                    v.ReadChangeJournal();
                foreach (int n in numbers)
                    if (byNumber.TryGetValue(n, out var disk)) disk.Volumes.Add(dv);
            }
            return result.OrderBy(d => d.Volumes.Count > 0 ? d.Volumes[0].Info.Letter : 'Z').ThenBy(d => d.Number).ToList();
        }

        /// <summary>One drive again (after "Wake and read"), with its volumes as they were.</summary>
        public static DriveHealth ReadOne(DriveHealth was, bool wake)
        {
            var disk = Disks().FirstOrDefault(x => x.Number == was.Number);
            var d = Read(disk.Path ?? @"\\.\PhysicalDrive" + was.Number, was.Number, disk.InstanceId, wake);
            d.Volumes.AddRange(was.Volumes);
            if (was.Asleep && !d.Asleep)
                foreach (var v in d.Volumes)
                    if (v.Info.IsNtfs && DisksOf(v.Info.Letter).SequenceEqual(new[] { d.Number })) v.Info.ReadChangeJournal();
            return d;
        }

        struct Disk { public string Path, InstanceId; public int Number; }

        /// <summary>The drives Windows has, from its list of disk devices; where that list cannot be had, the
        /// numbers \\.\PhysicalDrive0 to 31 are tried.</summary>
        static List<Disk> Disks()
        {
            var list = new List<Disk>();
            var seen = new HashSet<int>();
            foreach (string path in N.DiskInterfaces())
            {
                int number = DeviceNumber(path);
                if (number < 0 || !seen.Add(number)) continue;
                list.Add(new Disk { Path = path, Number = number, InstanceId = N.InstanceId(path) });
            }
            if (list.Count == 0)
                for (int i = 0; i < 32; i++)
                {
                    string path = @"\\.\PhysicalDrive" + i;
                    if (DeviceNumber(path) == i) list.Add(new Disk { Path = path, Number = i });
                }
            return list;
        }

        static int DeviceNumber(string path)
        {
            using (var h = Open(path))
            {
                if (h.IsInvalid) return -1;
                uint* sdn = stackalloc uint[3];
                return Native.DeviceIoControl(h, N.IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, sdn, 12, out uint ret, IntPtr.Zero) && ret >= 8 ? (int)sdn[1] : -1;
            }
        }

        static SafeFileHandle Open(string path) =>
            Native.CreateFileW(path, 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);

        /// <summary>The drives a volume lies on (more than one for a volume spanned over several).</summary>
        static List<int> DisksOf(char letter)
        {
            var list = new List<int>();
            using (var h = Open(@"\\.\" + letter + ":"))
            {
                if (h.IsInvalid) return list;
                byte* buf = stackalloc byte[1024];
                if (!Native.DeviceIoControl(h, N.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, buf, 1024, out uint ret, IntPtr.Zero) || ret < 8) return list;
                uint count = *(uint*)buf;
                for (uint i = 0; i < count && 8 + (i + 1) * 24 <= ret; i++)
                {
                    int n = (int)*(uint*)(buf + 8 + i * 24);
                    if (!list.Contains(n)) list.Add(n);
                }
            }
            return list;
        }

        /// <summary>What "Optimize Drives" keeps of its last run on a volume (in the registry, readable by anyone).</summary>
        static void Optimization(char letter, DriveVolume dv)
        {
            var name = new StringBuilder(64);
            if (!N.GetVolumeNameForVolumeMountPointW(letter + @":\", name, 64)) return;
            string id = name.ToString().TrimEnd('\\');
            int at = id.IndexOf("Volume{", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return;
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hk.OpenSubKey(@"SOFTWARE\Microsoft\Dfrg\Statistics\" + id.Substring(at)))
                {
                    if (key == null) return;
                    dv.Optimized = DriveParse.OptimizeTime(key.GetValue("LastRunTime") as byte[]);
                    if (dv.Optimized != null && key.GetValue("LastRunPercentFragmentation") is int frag && frag >= 0 && frag <= 100) dv.FragmentedPercent = frag;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is System.IO.IOException) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyQuery { public int PropertyId, QueryType, Additional; }

        static bool Query(SafeFileHandle h, int property, byte* buf, uint size, out uint ret)
        {
            var q = new PropertyQuery { PropertyId = property };
            return Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, &q, (uint)sizeof(PropertyQuery), buf, size, out ret, IntPtr.Zero);
        }

        static string Ansi(byte* buf, uint ofs, uint len)
        {
            if (ofs == 0 || ofs >= len) return "";
            var sb = new StringBuilder();
            for (uint i = ofs; i < len && buf[i] != 0; i++) sb.Append((char)buf[i]);
            return sb.ToString().Trim().TrimEnd('.');
        }

        static DriveHealth Read(string path, int number, string instanceId, bool wake)
        {
            var sw = Stopwatch.StartNew();
            var d = new DriveHealth { Number = number };
            using (var h = Open(path))
            {
                if (h.IsInvalid) { d.Judge(); return d; }
                byte* buf = stackalloc byte[4096];
                if (Query(h, 0, buf, 4096, out uint ret) && ret >= 36)     // StorageDeviceProperty
                {
                    d.Removable = buf[10] != 0;
                    string vendor = Ansi(buf, *(uint*)(buf + 12), ret), product = Ansi(buf, *(uint*)(buf + 16), ret);
                    d.Model = vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) && vendor != "NVMe" && vendor != "ATA" ? vendor + " " + product : product;
                    d.Firmware = Ansi(buf, *(uint*)(buf + 20), ret);
                    d.Serial = Ansi(buf, *(uint*)(buf + 24), ret);
                    d.Bus = *(int*)(buf + 28) switch
                    {
                        1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
                        14 => "Virtual", 15 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS", _ => "",
                    };
                }
                if (Query(h, 7, buf, 4096, out ret) && ret >= 9) d.Ssd = buf[8] == 0;     // seek penalty
                if (Query(h, 8, buf, 4096, out ret) && ret >= 9) d.Trim = buf[8] != 0;
                if (Native.DeviceIoControl(h, N.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, buf, 4096, out ret, IntPtr.Zero) && ret >= 32) d.Bytes = *(long*)(buf + 24);
                if (Query(h, 4, buf, 4096, out ret) && ret >= 27)      // write cache
                {
                    int enabled = *(int*)(buf + 12);
                    if (enabled == 1 || enabled == 2) d.WriteCache = enabled == 2;
                    d.FlushOff = buf[25] != 0;
                }
                if (d.IsNvme && instanceId != null) N.PcieLink(instanceId, d);

                // what follows asks the drive itself: a hard disk at rest would spin up for it
                if (!wake && N.GetDevicePowerState(h, out bool on) && !on)
                {
                    d.Asleep = true;
                    d.ReadMs = sw.Elapsed.TotalMilliseconds;
                    d.Judge();
                    return d;
                }
                if (Query(h, 52, buf, 4096, out ret)) DriveParse.Temperature(Copy(buf, ret), (int)ret, d);
                if (d.IsNvme) DriveParse.NvmeHealth(Protocol(h, 3, 2, 2, 0), d);       // NVMe, log page, health information
                else
                {
                    DriveParse.AtaIdentify(Protocol(h, 2, 1, 0, 0), d);                  // ATA, IDENTIFY DEVICE
                    DriveParse.AtaDeviceStatistics(Protocol(h, 2, 2, 0x04, 1), d);       // ATA, log 4 (device statistics), page 1
                    if (Native.DeviceIoControl(h, N.IOCTL_STORAGE_PREDICT_FAILURE, null, 0, buf, 516, out ret, IntPtr.Zero) && ret >= 516)
                    {
                        d.FailurePredicted = *(uint*)buf != 0;
                        var smart = new byte[512];
                        Marshal.Copy((IntPtr)(buf + 4), smart, 0, 512);
                        DriveParse.AtaAttributes(smart, d);
                    }
                }
            }
            d.ReadMs = sw.Elapsed.TotalMilliseconds;
            d.Judge();
            return d;
        }

        static byte[] Copy(byte* buf, uint len)
        {
            var b = new byte[len];
            Marshal.Copy((IntPtr)buf, b, 0, (int)len);
            return b;
        }

        /// <summary>
        /// A question in the drive's own protocol, through Windows' storage property query
        /// (StorageDeviceProtocolSpecificProperty): NVMe (3) or ATA (2), what kind of data (identify 1, log page 2),
        /// which log, and which part of it.  512 bytes back, or null.
        /// </summary>
        static byte[] Protocol(SafeFileHandle h, int protocol, int dataType, int request, int subRequest)
        {
            const int Header = 8, Specific = 40, Data = 512;
            byte* io = stackalloc byte[Header + Specific + Data];
            for (int i = 0; i < Header + Specific + Data; i++) io[i] = 0;
            *(int*)io = 50;             // StorageDeviceProtocolSpecificProperty, PropertyStandardQuery
            int* p = (int*)(io + Header);
            p[0] = protocol;
            p[1] = dataType;
            p[2] = request;             // ProtocolDataRequestValue: the log or identify structure
            p[3] = subRequest;          // ProtocolDataRequestSubValue
            p[4] = Specific;            // where the data goes, from the start of STORAGE_PROTOCOL_SPECIFIC_DATA
            p[5] = Data;
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, io, Header + Specific + Data, io, Header + Specific + Data, out uint ret, IntPtr.Zero))
                return null;
            int ofs = p[4], len = p[5];
            if (ofs < Specific || len < Data || (long)Header + ofs + Data > ret) return null;   // (long: an offset near 2 GB would wrap round)
            var b = new byte[Data];
            Marshal.Copy((IntPtr)(io + Header + ofs), b, 0, Data);
            return b;
        }

        [System.Security.SuppressUnmanagedCodeSecurity]
        static partial class N
        {
            public const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
            public const uint IOCTL_STORAGE_PREDICT_FAILURE = 0x002D1100;
            public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
            public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool GetDevicePowerState(SafeFileHandle device, out bool on);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder name, uint chars);

            [StructLayout(LayoutKind.Sequential)]
            struct DEVPROPKEY { public Guid Fmtid; public uint Pid; }

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid cls, string device, uint flags);

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string device, char[] buffer, uint length, uint flags);

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            static extern int CM_Get_Device_Interface_PropertyW(string iface, ref DEVPROPKEY key, out uint type, byte[] buffer, ref uint size, uint flags);

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            static extern int CM_Locate_DevNodeW(out uint devInst, string id, uint flags);

            [DllImport("cfgmgr32.dll")]
            static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

            [DllImport("cfgmgr32.dll")]
            static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte* buffer, ref uint size, uint flags);

            static readonly Guid DiskClass = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");      // GUID_DEVINTERFACE_DISK
            static readonly Guid PciDevice = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");      // DEVPKEY_PciDevice_*

            /// <summary>The disks Windows has now (CM_GET_DEVICE_INTERFACE_LIST_PRESENT).</summary>
            public static List<string> DiskInterfaces()
            {
                var list = new List<string>();
                try
                {
                    var g = DiskClass;
                    if (CM_Get_Device_Interface_List_SizeW(out uint len, ref g, null, 0) != 0 || len <= 1) return list;
                    var buf = new char[len];
                    if (CM_Get_Device_Interface_ListW(ref g, null, buf, len, 0) != 0) return list;
                    foreach (string s in new string(buf).Split('\0'))
                        if (s.Length > 0) list.Add(s);
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { }
                return list;
            }

            public static string InstanceId(string iface)
            {
                try
                {
                    var key = new DEVPROPKEY { Fmtid = new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), Pid = 256 };   // DEVPKEY_Device_InstanceId
                    uint size = 1024;
                    var buf = new byte[size];
                    if (CM_Get_Device_Interface_PropertyW(iface, ref key, out uint type, buf, ref size, 0) != 0 || type != 0x12) return null;
                    return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { return null; }
            }

            /// <summary>The PCIe link of the NVMe drive's controller: the generation and lanes it runs at, and the
            /// most it can do (DEVPKEY_PciDevice_CurrentLinkSpeed, -Width, MaxLinkSpeed, -Width).</summary>
            public static void PcieLink(string instanceId, DriveHealth d)
            {
                try
                {
                    if (CM_Locate_DevNodeW(out uint dev, instanceId, 0) != 0 || CM_Get_Parent(out uint parent, dev, 0) != 0) return;
                    uint Get(uint pid)
                    {
                        var key = new DEVPROPKEY { Fmtid = PciDevice, Pid = pid };
                        uint v = 0, size = 4;
                        return CM_Get_DevNode_PropertyW(parent, ref key, out uint type, (byte*)&v, ref size, 0) == 0 && type == 7 && size == 4 ? v : 0;   // DEVPROP_TYPE_UINT32
                    }
                    uint gen = Get(9), width = Get(10), maxGen = Get(11), maxWidth = Get(12);
                    if (gen < 1 || gen > 7) return;
                    d.LinkGen = (int)gen;
                    d.LinkWidth = width <= 32 ? (int)width : 0;
                    d.LinkMaxGen = maxGen >= 1 && maxGen <= 7 ? (int)maxGen : 0;
                    d.LinkMaxWidth = maxWidth <= 32 ? (int)maxWidth : 0;
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { }
            }
        }
    }
}
