using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Spacetide.Core
{
    /// <summary>Explorer integration and safe deletion helpers.</summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static class ShellOps
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb;
            public string lpFile;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct SHQUERYRBINFO_X86
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        static extern int SHQueryRecycleBinX86(string pszRootPath, ref SHQUERYRBINFO_X86 pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        const uint SHERB_NOCONFIRMATION = 1, SHERB_NOPROGRESSUI = 2, SHERB_NOSOUND = 4;

        /// <summary>
        /// The full path of one of Windows' own programs.  A bare name is looked for in the working folder first, and this
        /// app runs as administrator: a "powershell.exe" lying in a folder someone looks at must never be the one started.
        /// </summary>
        internal static string SystemProgram(string name) => Path.Combine(Environment.SystemDirectory, name);

        /// <summary>A bare name of one of Windows' own programs ("cmd.exe", "devmgmt.msc") as its full path; anything else as it is.</summary>
        internal static string OwnProgram(string target)
        {
            if (target.Length == 0 || target.IndexOfAny(NotInNames) >= 0) return target;
            string full = SystemProgram(target);
            return File.Exists(full) ? full : target;
        }

        static readonly char[] NotInNames = Path.GetInvalidFileNameChars();
        static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        /// <summary>Opens Explorer with the item selected (or the folder opened).</summary>
        public static void ShowInExplorer(string path)
        {
            try
            {
                if (File.Exists(path) || Directory.Exists(path))
                    Process.Start(Explorer, "/select,\"" + path + "\"");
                else
                {
                    string parent = Path.GetDirectoryName(path);
                    if (parent != null && Directory.Exists(parent)) Process.Start(Explorer, "\"" + parent + "\"");
                }
            }
            catch { }
        }

        /// <summary>
        /// Opens a file with the program Windows has for it.  Explorer does the opening, so the program runs with
        /// the user's normal rights even when this app runs as administrator.
        /// </summary>
        public static void Open(string path)
        {
            try { if (File.Exists(path) || Directory.Exists(path)) Process.Start(Explorer, "\"" + path + "\""); } catch { }
        }

        /// <summary>A PowerShell window in the folder (with this app's rights, so as administrator when it has them).</summary>
        public static void OpenPowerShell(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
                if (folder == null || !Directory.Exists(folder)) return;
                Process.Start(new ProcessStartInfo(SystemProgram(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoExit -NoLogo") { WorkingDirectory = folder, UseShellExecute = true });
            }
            catch { }
        }

        public static string PowerShellLabel => Elevation.IsAdministrator ? "PowerShell here (administrator)" : "PowerShell here";

        public static void OpenFolder(string path)
        {
            try { Process.Start(Explorer, "\"" + path + "\""); } catch { }
        }

        public static void OpenWithShell(string target, string args = null)
        {
            try { Process.Start(new ProcessStartInfo(OwnProgram(target), args ?? "") { UseShellExecute = true }); } catch { }
        }

        public static void ShowProperties(string path)
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO)),
                lpVerb = "properties",
                lpFile = path,
                nShow = 1,
                fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
            };
            ShellExecuteEx(ref info);
        }

        // A built-in reader ejects its media through Explorer. Windows reports when it can be removed.
        internal static string RequestMediaEject(VolumeInfo drive, IntPtr owner)
        {
            if (drive.Kind != DriveKind.Removable || drive.Eject?.VolumeName == null ||
                VolumeInfo.VolumeName(drive.Letter) != drive.Eject.VolumeName) return "The drive has changed.";
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO)), hwnd = owner, lpVerb = "eject",
                lpFile = drive.Letter + @":\", nShow = 1, fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
            };
            return ShellExecuteEx(ref info) ? null : new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message;
        }

        /// <summary>Moves files/folders to the Recycle Bin.  Returns true if the shell reported success.</summary>
        public static bool MoveToRecycleBin(string[] paths, IntPtr owner, out string error)
        {
            error = paths == null || paths.Length == 0 ? null : ShellRecycle.Run(paths, owner, null);
            return error == null;
        }

        public static bool QueryRecycleBin(string root, out long bytes, out long items)
        {
            int hr;
            if (IntPtr.Size == 8)
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                hr = SHQueryRecycleBin(root, ref info);
                bytes = info.i64Size;
                items = info.i64NumItems;
            }
            else
            {
                var info = new SHQUERYRBINFO_X86 { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO_X86)) };
                hr = SHQueryRecycleBinX86(root, ref info);
                bytes = info.i64Size;
                items = info.i64NumItems;
            }
            return hr == 0;
        }

        public static bool EmptyRecycleBin(IntPtr owner)
        {
            int hr = SHEmptyRecycleBin(owner, null, SHERB_NOCONFIRMATION | SHERB_NOSOUND);
            return hr == 0 || hr == unchecked((int)0x8000FFFF); // E_UNEXPECTED when already empty
        }
    }
}
