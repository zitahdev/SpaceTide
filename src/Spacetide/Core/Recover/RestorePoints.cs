using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// Windows' restore points, as a place to get a deleted file back from.  A restore point (a "shadow copy") is
    /// the whole drive as it was at one moment, kept by Windows itself: before a cluster is written over or given
    /// up, what it held is put aside.  So a file that was on the drive when the point was made can be read from it
    /// whole - through Windows' own file system, not by putting clusters together - whatever has become of it
    /// since: deleted, erased by an SSD, its space another file's.  That is the one way back from an SSD that
    /// erases what is deleted.  What it cannot give: a file made after the newest point, and changes made to a file
    /// after it.
    /// <para>A file is looked for in a point first by its number in the drive's index (record number and use
    /// count) - then it is the very file, wherever it lay and whatever it was called at the time - and failing
    /// that by the place it had.  Listing a drive's points needs administrator rights.  Everything here reads.</para>
    /// </summary>
    public sealed class RestorePoints : IDisposable
    {
        public sealed class Point
        {
            /// <summary>Where the drive as it was begins: "\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy12" - or, in
            /// a test, a folder standing in for one.  No backslash at the end.</summary>
            public string Root;
            /// <summary>When it was made (FILETIME, UTC).</summary>
            public long Made;
            /// <summary>The name Windows knows it by (empty for a folder standing in for one).</summary>
            public string Id = "";
            internal string Volume;             // what a file's place, asked of Windows by its number, is counted from
            internal SafeFileHandle Folder;     // its top folder, kept open: files are asked for by number through it
        }

        /// <summary>A file as a restore point holds it.</summary>
        public sealed class Copy
        {
            public Point From;
            public string Path;
            public long Size, Modified, Created;
            /// <summary>Found by its number in the index: the very file, not another of the same name.</summary>
            public bool SameFile;
            /// <summary>It has the size and the date the deleted file had: nothing was changed between the point and the deleting.</summary>
            public bool AsDeleted;
        }

        /// <summary>The newest first.</summary>
        public readonly List<Point> Points = new List<Point>();
        /// <summary>Why there are none, in a few words (null when there are some).</summary>
        public string Why;

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct FILE_ID_DESCRIPTOR
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public int Type;
            [FieldOffset(8)] public long FileId;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeFileHandle OpenFileById(SafeFileHandle volumeHint, ref FILE_ID_DESCRIPTOR id, uint access, uint share, IntPtr security, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint chars, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder name, uint chars);

        const string Device = @"\\?\GLOBALROOT\";

        // ------------------------------------------------------------------ which there are

        /// <summary>The restore points Windows keeps of the drive <paramref name="volumeRoot"/> ("C:\").  With none,
        /// <see cref="Why"/> says why: none are kept, or they could not be asked for.</summary>
        public static RestorePoints Of(string volumeRoot)
        {
            var r = new RestorePoints();
            if (!Elevation.IsAdministrator) { r.Why = "restore points can be looked into only with administrator rights"; return r; }
            var name = new StringBuilder(64);
            if (string.IsNullOrEmpty(volumeRoot) || !GetVolumeNameForVolumeMountPointW(volumeRoot.TrimEnd('\\') + "\\", name, 64)) { r.Why = "Windows does not name this drive"; return r; }
            // (so that a file in a restore point can be read whoever it belonged to)
            Elevation.TryEnablePrivilege("SeBackupPrivilege");
            try
            {
                foreach (object item in (IEnumerable)Call(Wmi(), "ExecQuery", "SELECT ID, DeviceObject, VolumeName, InstallDate FROM Win32_ShadowCopy"))
                {
                    string device = Get(item, "DeviceObject") as string;
                    if (!string.Equals(Get(item, "VolumeName") as string, name.ToString(), StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(device)) continue;
                    r.Add(device.TrimEnd('\\'), WmiTime(Get(item, "InstallDate") as string), Get(item, "ID") as string ?? "");
                }
            }
            catch (Exception ex) when (Expected(ex)) { r.Why = "Windows did not list them (" + Reason(ex) + ")"; }
            if (r.Points.Count == 0 && r.Why == null) r.Why = "Windows keeps none of this drive";
            return r;
        }

        /// <summary>Adds a point - or, in a test, a folder standing in for one.</summary>
        public void Add(string root, DateTime madeUtc, string id = "")
        {
            var p = new Point { Root = root.TrimEnd('\\'), Made = madeUtc.ToFileTimeUtc(), Id = id };
            p.Volume = p.Root.StartsWith(Device, StringComparison.OrdinalIgnoreCase) ? p.Root : System.IO.Path.GetPathRoot(p.Root).TrimEnd('\\');
            p.Folder = Native.CreateFileW(p.Root + "\\", Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            Points.Add(p);
            Points.Sort((a, b) => b.Made.CompareTo(a.Made));
            Why = null;
        }

        public void Dispose()
        {
            foreach (var p in Points) p.Folder?.Dispose();
        }

        // ------------------------------------------------------------------ a file in them

        /// <summary>
        /// The file as the newest restore point that has it holds it; null when none does.
        /// <paramref name="reference"/>: its number in the drive's index while it was there - record number, and in
        /// the top 16 bits the use count (0: not known).  <paramref name="path"/>: where it was ("C:\Docs\a.txt";
        /// null: not known).  <paramref name="size"/> and <paramref name="modified"/>: as the record of the deleted
        /// file gives them (-1: not known) - a copy that has both is the file as it was deleted.
        /// </summary>
        public Copy Find(long reference, string path, long size, long modified)
        {
            foreach (var p in Points)
            {
                // (a point is the nearer to what was deleted the newer it is: the first that has the file is the one)
                var c = ByNumber(p, reference) ?? ByPath(p, path);
                if (c == null) continue;
                c.AsDeleted = c.Size == size && c.Modified == modified;
                return c;
            }
            return null;
        }

        Copy ByNumber(Point p, long reference)
        {
            if (reference == 0 || p.Folder == null || p.Folder.IsInvalid) return null;
            var id = new FILE_ID_DESCRIPTOR { Size = 24, FileId = reference };
            using (var h = OpenFileById(p.Folder, ref id, Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.FILE_FLAG_BACKUP_SEMANTICS))
            {
                if (h.IsInvalid) return null;      // no file had that number then - or, with another use count, another file had it
                var c = Info(p, h);
                if (c == null) return null;
                var sb = new StringBuilder(1024);
                uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 4);       // (4: counted from the top of its volume)
                if (n >= sb.Capacity)
                {
                    sb = new StringBuilder((int)n + 1);
                    n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 4);
                }
                if (n == 0 || n >= sb.Capacity) return null;
                c.Path = p.Volume + sb;
                c.SameFile = true;
                // (a folder standing in for a point is part of a drive, and a number is good for the whole drive: only what lies in the folder counts)
                return c.Path.StartsWith(p.Root + "\\", StringComparison.OrdinalIgnoreCase) ? c : null;
            }
        }

        static Copy ByPath(Point p, string path)
        {
            if (path == null || path.Length < 4 || path[1] != ':' || path[2] != '\\') return null;
            string full = p.Root + path.Substring(2);
            using (var h = Native.CreateFileW(full, Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var c = Info(p, h);
                if (c != null) c.Path = full;
                return c;
            }
        }

        static Copy Info(Point p, SafeFileHandle h)
        {
            if (!GetFileInformationByHandle(h, out var info) || (info.Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) return null;
            return new Copy { From = p, Size = (long)info.SizeHigh << 32 | info.SizeLow, Modified = info.Written, Created = info.Created };
        }

        /// <summary>The copy's contents, for reading.  Throws <see cref="IOException"/> when it cannot be opened.</summary>
        public static Stream Open(Copy c)
        {
            var h = Native.CreateFileW(c.Path, Native.GENERIC_READ, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new IOException("the copy in the restore point could not be opened (error " + error + ")");
            }
            return new FileStream(h, FileAccess.Read, 1 << 16);
        }

        // ------------------------------------------------------------------ asking Windows (WMI, without a reference to its library)

        static object Wmi() => Call(Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)), "ConnectServer", ".", @"root\cimv2");
        static object Call(object o, string method, params object[] with) => o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, with, CultureInfo.InvariantCulture);
        static object Get(object o, string property) => o.GetType().InvokeMember(property, BindingFlags.GetProperty, null, o, null, CultureInfo.InvariantCulture);
        static void Set(object o, string property, object value) => o.GetType().InvokeMember(property, BindingFlags.SetProperty, null, o, new[] { value }, CultureInfo.InvariantCulture);

        static bool Expected(Exception ex) =>
            ex is COMException || ex is TargetInvocationException || ex is UnauthorizedAccessException || ex is InvalidCastException || ex is MissingMemberException ||
            ex is ArgumentException || ex is FormatException || ex is NullReferenceException;

        static string Reason(Exception ex) => (ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex).Message.Trim();

        /// <summary>A time as WMI writes it ("20241126101530.123456+060": local time, and how many minutes it is ahead of UTC).</summary>
        internal static DateTime WmiTime(string text)
        {
            if (text == null || text.Length < 25) throw new FormatException("a date Windows gave is not one");
            var local = DateTime.ParseExact(text.Substring(0, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            return DateTime.SpecifyKind(local.AddMinutes(-int.Parse(text.Substring(21, 4), CultureInfo.InvariantCulture)), DateTimeKind.Utc);
        }

        /// <summary>
        /// Has Windows make a restore point of the drive now, and gives the name it knows it by (null, with the
        /// reason, when Windows refuses).  This is the one thing here that changes anything: it takes space on the
        /// drive, and where the space set aside for restore points is full, Windows drops the oldest to make room.
        /// Only the check on a real drive does it, when asked to (--verify-undelete ... --restore-point), and it
        /// removes the point again afterwards (<see cref="Remove"/>).  Administrator rights.
        /// </summary>
        public static string Make(string volumeRoot, out string why)
        {
            why = null;
            try
            {
                object kind = Call(Wmi(), "Get", "Win32_ShadowCopy");
                object ask = Call(Get(Call(Get(kind, "Methods_"), "Item", "Create"), "InParameters"), "SpawnInstance_");
                Set(ask, "Volume", volumeRoot.TrimEnd('\\') + "\\");
                Set(ask, "Context", "ClientAccessible");
                object answer = Call(kind, "ExecMethod_", "Create", ask);
                int code = Convert.ToInt32(Get(answer, "ReturnValue"), CultureInfo.InvariantCulture);
                if (code == 0) return Get(answer, "ShadowID") as string;
                why = "Windows answered " + code + (code == 1 ? " (access denied)" : code == 10 ? " (the drive cannot have restore points)" : code == 12 ? " (there is no room for one)" : "");
            }
            catch (Exception ex) when (Expected(ex)) { why = Reason(ex); }
            return null;
        }

        /// <summary>Removes a restore point that <see cref="Make"/> made.</summary>
        public static bool Remove(string id, out string why)
        {
            why = null;
            try
            {
                Call(Call(Wmi(), "Get", "Win32_ShadowCopy.ID='" + id + "'"), "Delete_");
                return true;
            }
            catch (Exception ex) when (Expected(ex)) { why = Reason(ex); }
            return false;
        }
    }
}
