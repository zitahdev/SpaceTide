using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace Spacetide.Core
{
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static class Elevation
    {
        static bool? _admin;

        public static bool IsAdministrator
        {
            get
            {
                if (_admin == null)
                {
                    try
                    {
                        using (var id = WindowsIdentity.GetCurrent())
                            _admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                    catch { _admin = false; }
                }
                return _admin.Value;
            }
        }

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

        /// <summary>
        /// True when this account is an administrator running with the usual limited rights, so that Windows only has
        /// to ask "Yes or No?" to give the app full rights.  False for a standard account (Windows would ask for an
        /// administrator's password instead) and when the app already has full rights.
        /// </summary>
        public static bool CanElevateWithConsent
        {
            get
            {
                IntPtr token = IntPtr.Zero;
                try
                {
                    if (!Native.OpenProcessToken(Native.GetCurrentProcess(), Native.TOKEN_QUERY, out token)) return false;
                    const int TokenElevationType = 18, Limited = 3;
                    return GetTokenInformation(token, TokenElevationType, out int type, sizeof(int), out _) && type == Limited;
                }
                catch { return false; }
                finally
                {
                    if (token != IntPtr.Zero) Native.CloseHandle(token);
                }
            }
        }

        public static string ExecutablePath => Process.GetCurrentProcess().MainModule?.FileName ?? "";

        /// <summary>Starts a new elevated instance (UAC prompt).  Returns false if the user declined.</summary>
        public static bool RelaunchElevated(string arguments, bool restarting = false)
        {
            try
            {
                if (restarting)
                    using (var self = Process.GetCurrentProcess()) arguments += " --restart-after " + self.Id;
                var psi = new ProcessStartInfo(ExecutablePath, arguments ?? "")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                };
                Process.Start(psi)?.Dispose();
                return true;
            }
            catch (Win32Exception)
            {
                return false; // ERROR_CANCELLED: the user said no
            }
        }

        // The old window can still be saving its scan when Windows starts the elevated replacement.
        internal static void WaitForRestart(string[] args)
        {
            if (args.Length < 2 || args[args.Length - 2] != "--restart-after" ||
                !int.TryParse(args[args.Length - 1], out int pid) || !IsAdministrator) return;
            try
            {
                using var self = Process.GetCurrentProcess();
                using var old = Process.GetProcessById(pid);
                if (old.Id != self.Id && old.SessionId == self.SessionId &&
                    string.Equals(old.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase)) old.WaitForExit();
            }
            catch (ArgumentException) { } // The original process has already exited.
            catch (InvalidOperationException) { } // It exited while the process information was being read.
        }

        public static bool TryEnablePrivilege(string privilege)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!Native.OpenProcessToken(Native.GetCurrentProcess(), Native.TOKEN_ADJUST_PRIVILEGES | Native.TOKEN_QUERY, out token))
                    return false;
                if (!Native.LookupPrivilegeValueW(null, privilege, out long luid)) return false;
                var tp = new Native.TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = Native.SE_PRIVILEGE_ENABLED };
                if (!Native.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 0;
            }
            catch { return false; }
            finally
            {
                if (token != IntPtr.Zero) Native.CloseHandle(token);
            }
        }
    }

    /// <summary>Real Windows version (RtlGetVersion is not affected by compatibility shims).</summary>
    public static class OsVersion
    {
        static Version _v;
        static int _build;

        public static Version Version
        {
            get
            {
                if (_v == null)
                {
                    var info = new Native.RTL_OSVERSIONINFOEX { dwOSVersionInfoSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.RTL_OSVERSIONINFOEX)) };
                    if (Native.RtlGetVersion(ref info) == 0)
                    {
                        _v = new Version(info.dwMajorVersion, info.dwMinorVersion, info.dwBuildNumber);
                        _build = info.dwBuildNumber;
                    }
                    else
                    {
                        _v = Environment.OSVersion.Version;
                        _build = _v.Build;
                    }
                }
                return _v;
            }
        }

        public static int Build { get { _ = Version; return _build; } }
        public static bool IsWindows8OrNewer => Version >= new Version(6, 2);
        public static bool IsWindows10OrNewer => Version.Major >= 10;

        public static string FriendlyName
        {
            get
            {
                var v = Version;
                if (v.Major >= 10) return (Build >= 22000 ? "Windows 11" : "Windows 10") + $" (build {Build})";
                if (v.Major == 6 && v.Minor == 3) return "Windows 8.1";
                if (v.Major == 6 && v.Minor == 2) return "Windows 8";
                if (v.Major == 6 && v.Minor == 1) return "Windows 7";
                return "Windows " + v;
            }
        }
    }
}
