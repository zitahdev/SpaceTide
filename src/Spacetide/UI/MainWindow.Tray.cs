using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    // The main window: the notification area: closing to it, and coming back.
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ notification area

        /// <summary>
        /// The window goes; the app stays in the notification area.  The scan is saved and let go of (a whole drive
        /// is hundreds of megabytes), and opened again from the saved copy when the window comes back.
        /// </summary>
        async void HideToTray()
        {
            LeaveChartRoom();   // it comes back as a window, whatever the chart filled
            SavePlacement();
            Hide();
            if (!Settings.Current.TrayHintShown)
            {
                Settings.Current.TrayHintShown = true;
                Settings.Current.Save();
                BackgroundTasks.Notify("SpaceTide is still running. Click the tray icon to reopen it, or right-click and choose Exit.");
            }
            _keptTrayWork = HasActiveWork;
            if (_keptTrayWork) return;   // keep the workers, their controls and their results for the next open
            SaveHistoryNow();
            var t = AppState.I.Tree;
            var inFlight = _saving;
            bool changed = OpenScanNeedsSave(t);
            // Let go of the scan at once; the save below holds its own reference until the file is written, and a
            // window opened again meanwhile waits for it (ShowFromTray), so it never opens an older copy.
            _savedTree = null;
            AppState.I.Release();
            RebuildViews();
            _hiddenSave = Task.Run(() =>
            {
                try { inFlight?.Wait(); } catch { }
                if (changed) ScanCache.TrySave(t);
            });
            t = null;
            await _hiddenSave;
            // finished tasks can keep what their work referred to (the scan): let go of them too
            _hiddenSave = null;
            if (_saving != null && _saving.IsCompleted) _saving = null;
            if (IsVisible) return;
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            TrimWorkingSet();   // what Task Manager shows drops to what the icon really needs
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        static void TrimWorkingSet()
        {
            try { SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1)); } catch { }
        }

        bool _keptTrayWork;
        WindowState _beforeMinimize = WindowState.Normal;
        Task _hiddenSave;   // the save made when the window was closed to the notification area

        /// <summary>The window was really closed (it cannot be shown again; a new one is made instead).</summary>
        public bool IsClosed { get; private set; }

        /// <summary>Back from the notification area: the window, and the saved scan in it.</summary>
        public Task ShowFromTray()
        {
            bool hidden = !IsVisible;
            if (hidden) Show();
            if (WindowState == WindowState.Minimized) WindowState = _beforeMinimize;
            if (ShowActivated) Activate();   // test windows (off-screen) never take the focus from the person at the PC
            if (hidden) _opening = ReopenAfterTray();
            return _opening;
        }

        async Task ReopenAfterTray()
        {
            if (_keptTrayWork) { _keptTrayWork = false; return; }
            if (_hiddenSave != null && !_hiddenSave.IsCompleted) await _hiddenSave;
            if (AppState.I.Tree == null && !IsBusy && Settings.Current.ReopenLastScan) await OpenLastScan();
        }

        Task _opening = Task.FromResult(0);   // the saved scan being opened as the window appears

        /// <summary>Once the window shows what it opens with (its last scan) and nothing is running in it.</summary>
        internal async Task WhenSettled()
        {
            for (int i = 0; i < 50 && !IsLoaded; i++) await Task.Delay(100);
            try { await _opening; } catch { }
            for (int i = 0; i < 300 && IsBusy; i++) await Task.Delay(100);
        }

        internal void ShowBackgroundCheck(string target, ScanProgress progress, CancellationTokenSource stop)
        {
            if (!_views.TryGetValue("home", out var home)) return;
            string detail = progress == null ? null : $"Checking {ScanSet.Label(target)}. {progress.Phase}" +
                (progress.Fraction < 0 ? "" : $" ({progress.Fraction:P0})");
            Action cancel = stop == null ? null : (Action)stop.Cancel;
            ShowToolActivity(home, "home", detail, cancel, stop?.IsCancellationRequested == true, operation: "background-check",
                pause: progress?.Pause);
        }

        /// <summary>The Overview page shows the scans' ages and sizes again (after a background check).</summary>
        internal void RefreshOverview()
        {
            if (_views.TryGetValue("home", out var v)) (v as HomeView)?.Refresh();
        }

        /// <summary>A scheduled check while the window is open: the scan on screen is brought up to date behind the page.</summary>
        internal async Task CheckQuietly()
        {
            var t = AppState.I.Tree;
            if (t == null || IsBusy || _quietUpdate || Wsl.Touches(t.Target)) return;   // (a Linux distro is never started by a check)
            bool viaChanges = t.FileId != null && t.JournalId != 0;
            bool viaFastScan = !viaChanges && FastScanOn && Format.ScanName(t.ScanMethod) == "Fast scan";
            // only a full standard scan would do: not without being asked - except for drives and folders the user
            // chose to keep an eye on together (a set), which are always scanned again in full
            if (!viaChanges && !viaFastScan && !t.IsSet) return;
            await UpdateBehindThePage(t, Format.Age(t.ScannedAt.ToUniversalTime().ToFileTimeUtc()), System.Diagnostics.Stopwatch.StartNew(), viaFastScan || t.IsSet);
        }
    }
}
