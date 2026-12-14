using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Interop;
using Spacetide.Core;
using Spacetide.UI;

namespace Spacetide
{
    [System.Security.SuppressUnmanagedCodeSecurity]
    internal sealed class SingleInstance : IDisposable
    {
        const int ShowWindow = 0x8001, CopyData = 0x004A;
        static readonly IntPtr MessageOnly = new IntPtr(-3);
        readonly string _name;
        Mutex _lifetime;
        HwndSource _receiver;

        internal SingleInstance()
        {
            using var user = WindowsIdentity.GetCurrent();
            _name = @"Local\Spacetide.Window." + user.User.Value;
        }

        internal static Mutex TryClaim(string name)
        {
            try
            {
                var mutex = new Mutex(false, name, out bool first);
                if (first) return mutex;
                mutex.Dispose();
            }
            catch (UnauthorizedAccessException) { } // An elevated owner can deny write access to its mutex.
            return null;
        }

        // Only the elected process creates a window or tray icon. Windows drops its claim even after a crash.
        internal bool StartOrActivate(string[] args, bool tray)
        {
            var wait = Stopwatch.StartNew();
            while ((_lifetime = TryClaim(_name)) == null)
            {
                if (tray) return false;
                var window = FindWindowEx(MessageOnly, IntPtr.Zero, null, _name);
                if (window != IntPtr.Zero)
                {
                    GetWindowThreadProcessId(window, out int pid);
                    AllowSetForegroundWindow(pid);
                    string scan = MainWindow.ScanArgument(args);
                    if (string.IsNullOrEmpty(scan))
                    {
                        if (PostMessage(window, ShowWindow, IntPtr.Zero, IntPtr.Zero)) return false;
                    }
                    else if (ForwardScan(window, scan, args)) return false;
                }
                if (wait.Elapsed > TimeSpan.FromSeconds(30))
                    throw new TimeoutException("SpaceTide is already starting. Try opening it again in a moment.");
                Thread.Sleep(40); // The owner is still starting, changing privileges, or finishing shutdown.
            }
            return true;
        }

        static bool ForwardScan(IntPtr window, string scan, string[] args)
        {
            // Resolve relative folders in the launching process's working directory.
            string target = ScanSet.Canonical(scan);
            if (target.Length == 0) throw new ArgumentException("The scan location is invalid.");
            var data = new ScanData { Bytes = target.Length * 2, Path = target };
            var sent = SendMessageTimeout(window, CopyData, IntPtr.Zero, ref data, 2, 5000, out var accepted);
            if (sent != IntPtr.Zero) return accepted != IntPtr.Zero;
            int error = Marshal.GetLastWin32Error();
            if (error == 1400) return false; // The previous window closed during the handoff.
            if (error == 5)
            {
                // Windows blocks paths sent to an elevated window. Only the plain show message crosses that boundary.
                PostMessage(window, ShowWindow, IntPtr.Zero, IntPtr.Zero);
                if (!Array.Exists(args, a => a.Equals("--no-elevate", StringComparison.OrdinalIgnoreCase)) &&
                    !Elevation.IsAdministrator && Elevation.RelaunchElevated("--scan " + MainWindow.QuoteArg(target))) return true;
                throw new InvalidOperationException("Open the folder from the running SpaceTide window to scan it.");
            }
            throw new InvalidOperationException("The running SpaceTide window could not accept the scan. Try again when it responds.");
        }

        internal void Listen()
        {
            _receiver = new HwndSource(new HwndSourceParameters(_name) { ParentWindow = MessageOnly, WindowStyle = 0 });
            _receiver.AddHook(Receive);
            ChangeWindowMessageFilterEx(_receiver.Handle, ShowWindow, 1, IntPtr.Zero);
        }

        IntPtr Receive(IntPtr window, int message, IntPtr sender, IntPtr data, ref bool handled)
        {
            if (message != ShowWindow && message != CopyData) return IntPtr.Zero;
            handled = true;
            if (BackgroundTasks.Exiting) return IntPtr.Zero;
            string target = null;
            if (message == CopyData)
            {
                if (data == IntPtr.Zero) return IntPtr.Zero;
                var scan = Marshal.PtrToStructure<ReceivedData>(data);
                if (scan.Path == IntPtr.Zero || scan.Bytes <= 0 || scan.Bytes > 65534 || (scan.Bytes & 1) != 0) return IntPtr.Zero;
                target = Marshal.PtrToStringUni(scan.Path, scan.Bytes / 2);
                if (target.IndexOf('\0') >= 0) return IntPtr.Zero;
            }
            _receiver.Dispatcher.BeginInvoke(new Action(() => BackgroundTasks.ShowMain(scanTarget: target)));
            return new IntPtr(1);
        }

        public void Dispose()
        {
            _receiver?.Dispose();
            _lifetime?.Dispose();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ScanData { public IntPtr Tag; public int Bytes; [MarshalAs(UnmanagedType.LPWStr)] public string Path; }
        [StructLayout(LayoutKind.Sequential)]
        struct ReceivedData { public IntPtr Tag; public int Bytes; public IntPtr Path; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr window, int message, uint action, IntPtr change);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, ref ScanData data, uint flags, uint timeout, out IntPtr result);
    }
}
