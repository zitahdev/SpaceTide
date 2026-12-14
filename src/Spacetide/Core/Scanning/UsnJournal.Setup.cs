using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Spacetide.Core.Scanning
{
    public static unsafe partial class UsnJournal
    {
        internal const string SetupSwitch = "--enable-change-tracking";
        internal const int TargetMiB = 32;
        internal const int Cancelled = 1223;
        /// <summary>ERROR_BUSY: SpaceTide is looking for deleted files on the drive (AppData.HoldWrites).</summary>
        internal const int DriveSearched = 170;

        struct JournalSize
        {
            public ulong MaximumSize, AllocationDelta;
        }

        // Only the setup runs elevated. The open window and its in-memory scans stay in place.
        internal static int EnableTracking(char letter, string expectedName)
        {
            if (expectedName == null || VolumeInfo.VolumeName(letter) != expectedName) return 21; // drive is no longer ready
            if (AppData.IsHeld(letter + @":\")) return DriveSearched;
            if (Elevation.IsAdministrator) return CreateIfInactive(letter, expectedName);
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Elevation.ExecutablePath, SetupSwitch + " " + letter + " " + expectedName)
                {
                    UseShellExecute = true, Verb = "runas",
                }))
                {
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex) { return ex.NativeErrorCode; }
        }

        // Recheck after UAC. A different drive can have taken the letter, or another app may already have set
        // up a journal with its own size. Query and create on the same volume handle.
        internal static int CreateIfInactive(char letter, string expectedName)
        {
            string name = VolumeInfo.VolumeName(letter);
            if (name == null || name != expectedName) return 21;
            if (!Elevation.IsAdministrator) return 5;
            // the journal is made in the drive's free space: never while SpaceTide looks for deleted files there
            if (AppData.IsHeld(letter + @":\")) return DriveSearched;
            string root = name + "\\";
            uint kind = Native.GetDriveTypeW(root);
            if (kind != 2 && kind != 3 && kind != 6) return 50; // only local volumes
            var fs = new StringBuilder(32);
            if (!Native.GetVolumeInformationW(root, null, 0, out _, out _, out _, fs, fs.Capacity)) return Marshal.GetLastWin32Error();
            if (!string.Equals(fs.ToString(), "NTFS", StringComparison.OrdinalIgnoreCase)) return 50;
            using (var h = Native.CreateFileW(name, Native.GENERIC_READ | 0x40000000 /* GENERIC_WRITE */, Native.FILE_SHARE_ALL,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return Marshal.GetLastWin32Error();
                USN_JOURNAL_DATA data;
                if (Native.DeviceIoControl(h, FSCTL_QUERY_USN_JOURNAL, null, 0, &data, (uint)sizeof(USN_JOURNAL_DATA), out _, IntPtr.Zero)) return 0;
                int error = Marshal.GetLastWin32Error();
                if (error != ERROR_JOURNAL_NOT_ACTIVE) return error;

                const uint FSCTL_CREATE_USN_JOURNAL = 0x000900e7;
                var size = new JournalSize { MaximumSize = TargetMiB << 20, AllocationDelta = 8 << 20 };
                if (!Native.DeviceIoControl(h, FSCTL_CREATE_USN_JOURNAL, &size, (uint)sizeof(JournalSize), null, 0, out _, IntPtr.Zero)) return Marshal.GetLastWin32Error();
                return Native.DeviceIoControl(h, FSCTL_QUERY_USN_JOURNAL, null, 0, &data, (uint)sizeof(USN_JOURNAL_DATA), out _, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();
            }
        }
    }
}
