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
    // The main window: the window itself: interface size, placement on screen, and its own title bar.
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ interface size

        /// <summary>The factor the whole interface is drawn at (Settings: Auto / Compact / Normal / Large).</summary>
        public static double UiScale { get; private set; } = 1.0;

        const double DesignWidth = 1440, DesignHeight = 900, DesignMinWidth = 1040, DesignMinHeight = 640;

        /// <summary>The sidebar's standard width and how far it can be dragged (design units).  The pages keep the
        /// room they are laid out for (the window's smallest width less the standard sidebar): a wider sidebar makes
        /// the smallest window wider by as much.</summary>
        internal const int SidebarStandard = 214, SidebarMin = 184, SidebarMax = 320;
        internal static int ClampSidebar(int width) => Math.Max(SidebarMin, Math.Min(SidebarMax, width));
        double SmallestWidth => DesignMinWidth - SidebarStandard + Settings.Current.SidebarWidth;

        void ApplySidebar()
        {
            var column = RootGrid.ColumnDefinitions[0];
            bool hidden = Settings.Current.SidebarHidden || _chartRoom != ChartRoom.Page;
            NavRail.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            SidebarButton.ToolTip = hidden ? Words.Get("Show sidebar (Ctrl+B)") : Words.Get("Hide sidebar (Ctrl+B)");
            SidebarIcon.Data = Visuals.Icon(hidden ? "IcShowSidebar" : "IcHideSidebar");
            column.MinWidth = hidden ? 0 : SidebarMin;
            column.Width = new GridLength(hidden ? 0 : Settings.Current.SidebarWidth);
            FitSidebarRoom();
        }

        void Sidebar_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

        void ToggleSidebar()
        {
            var s = Settings.Current;
            s.SidebarHidden = !s.SidebarHidden;
            if (s.SidebarHidden && (NavRail.IsKeyboardFocusWithin || SidebarSplitter.IsKeyboardFocused))
                SidebarButton.Focus();
            ApplySidebar();
            if (!s.SidebarHidden && _navMap.TryGetValue(_current, out var item)) RevealNavItem(item);
            s.Save();
        }

        /// <summary>The sidebar widens only as far as the page keeps its room: on a screen narrower than the window's
        /// smallest width it gives way first.</summary>
        void FitSidebarRoom()
        {
            double room = RootGrid.ActualWidth > 0 ? RootGrid.ActualWidth - (DesignMinWidth - SidebarStandard) : SidebarMax;
            RootGrid.ColumnDefinitions[0].MaxWidth = Math.Max(SidebarMin, Math.Min(SidebarMax, room));
        }

        /// <summary>Settings' "Sidebar width": the sidebar at a width chosen there, kept within what it can be dragged to.</summary>
        internal void SetSidebarWidth(int width)
        {
            Settings.Current.SidebarWidth = ClampSidebar(width);
            ApplySidebar();
            ApplyMinimumSize();
        }

        void SaveSidebar()
        {
            var s = Settings.Current;
            int width = ClampSidebar((int)Math.Round(RootGrid.ColumnDefinitions[0].ActualWidth));
            // the splitter leaves the column a pixel width; keep it, and the window's smallest width, in step
            RootGrid.ColumnDefinitions[0].Width = new GridLength(width);
            if (width == s.SidebarWidth) return;
            s.SidebarWidth = width;
            s.Save();
            ApplyMinimumSize();
        }

        void Sidebar_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => SaveSidebar();

        void Sidebar_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Left || e.Key == System.Windows.Input.Key.Right) SaveSidebar();
        }

        void Sidebar_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            RootGrid.ColumnDefinitions[0].Width = new GridLength(SidebarStandard);
            RootGrid.UpdateLayout();
            SaveSidebar();
            e.Handled = true;
        }

        void ApplyMinimumSize()
        {
            var work = SystemParameters.WorkArea;
            MinWidth = Math.Min(SmallestWidth * UiScale, work.Width);
            MinHeight = Math.Min(DesignMinHeight * UiScale, work.Height);
        }

        /// <summary>The share of the screen's width and height a first start takes: about half its area.</summary>
        const double StartShare = 0.75;

        /// <summary>
        /// Scales everything inside the window and keeps the window itself within the screen.  The first call also
        /// chooses the start-up size: about three quarters of the usable width and height (half the area), never more
        /// than the design size and never less than the smallest size the pages are laid out for.  A 1920x1080
        /// display at Windows' 125% setting offers 1536x824 units, so the window starts at about 1150x620, centred.
        /// </summary>
        /// <summary>Text and everything else larger or smaller (Ctrl and + / -, Ctrl and the mouse wheel); 0 goes back to 100%.</summary>
        public void ChangeZoom(double step)
        {
            var s = Settings.Current;
            double z = step == 0 ? 1.0 : Settings.ClampZoom(s.Zoom + step);
            if (Math.Abs(z - s.Zoom) < 0.001 && step != 0) return;
            s.Zoom = z;
            s.Save();
            ApplyScale();
            if (ViewHost.Content is Views.SettingsView settings) settings.ZoomChanged();   // its "Zoom" says the new size
            Toast($"Size {Math.Round(z * 100)}%" + (Math.Abs(z - 1) < 0.001 ? "" : ". Press Ctrl+0 to return to 100%."));
        }

        protected override void OnPreviewMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
        {
            if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control &&
                !(e.OriginalSource is TreemapChart map && map.ExploreMode))
            {
                ChangeZoom(e.Delta > 0 ? 0.1 : -0.1);
                e.Handled = true;
                return;
            }
            base.OnPreviewMouseWheel(e);
        }

        public void ApplyScale(bool initial = false)
        {
            double scale = Settings.Current.ScaleFactor;
            string forced = Arg("--scale");
            if (forced != null && double.TryParse(forced, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double f) && f >= 0.5 && f <= 2) scale = f;
            else if (Settings.Disabled) scale = 1.0; // test runs are always drawn at the design size
            UiScale = scale;
            RootGrid.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? null : new ScaleTransform(scale, scale);
            ApplyCaption();
            var work = SystemParameters.WorkArea;
            ApplySidebar();
            ApplyMinimumSize();
            if (initial)
            {
                Width = Math.Min(work.Width, Math.Max(MinWidth, Math.Min(DesignWidth * scale, Math.Round(work.Width * StartShare))));
                Height = Math.Min(work.Height, Math.Max(MinHeight, Math.Min(DesignHeight * scale, Math.Round(work.Height * StartShare))));
            }
            else if (WindowState == WindowState.Normal)
            {
                if (Width < MinWidth) Width = MinWidth;
                if (Height < MinHeight) Height = MinHeight;
            }
        }

        // ------------------------------------------------------------------ window placement

        /// <summary>Restores the last size and position, but only if it is still on a connected screen.</summary>
        void RestorePlacement()
        {
            var s = Settings.Current;
            // Sizes saved before version 2 of the placement were the old start-up size (nearly the whole screen):
            // the first start after the update uses the new, smaller default instead.
            if (s.WinLayout < 2) return;
            if (double.IsNaN(s.WinLeft) || double.IsNaN(s.WinWidth) || s.WinWidth < MinWidth || s.WinHeight < MinHeight) return;
            double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
            double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
            double visibleW = Math.Min(s.WinLeft + s.WinWidth, vr) - Math.Max(s.WinLeft, vl);
            double visibleH = Math.Min(s.WinTop + s.WinHeight, vb) - Math.Max(s.WinTop, vt);
            bool titleOnScreen = s.WinTop >= vt - 4 && s.WinTop + 40 <= vb;
            if (visibleW < 200 || visibleH < 120 || !titleOnScreen) return; // monitor gone: keep the centred default
            // A size remembered from before the window was fitted to the screen can be larger than the screen's usable
            // area (it was on a 1920x1080 display at 125%).  Forget it and keep the fitted, centred default.
            var work = SystemParameters.WorkArea;
            double midX = s.WinLeft + s.WinWidth / 2, midY = s.WinTop + s.WinHeight / 2;
            bool onMain = midX >= work.Left && midX < work.Right && midY >= work.Top && midY < work.Bottom;
            if (onMain && !s.WinMaximized && (s.WinWidth > work.Width || s.WinHeight > work.Height)) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WinLeft;
            Top = s.WinTop;
            Width = Math.Min(s.WinWidth, SystemParameters.VirtualScreenWidth);
            Height = Math.Min(s.WinHeight, SystemParameters.VirtualScreenHeight);
            if (onMain)
            {
                // always the whole window on the screen: never off an edge, never under the taskbar
                Width = Math.Min(Width, work.Width);
                Height = Math.Min(Height, work.Height);
                Left = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
                Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
            }
            if (s.WinMaximized) SourceInitialized += (o, e) => WindowState = WindowState.Maximized;
        }

        void SavePlacement()
        {
            if (Settings.Disabled) return;
            var s = Settings.Current;
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (!r.IsEmpty && r.Width > 0)
            {
                s.WinLeft = r.Left;
                s.WinTop = r.Top;
                s.WinWidth = r.Width;
                s.WinHeight = r.Height;
            }
            s.WinMaximized = (WindowState == WindowState.Minimized ? _beforeMinimize : WindowState) == WindowState.Maximized;
            s.WinLayout = 2;
            s.Save();
        }

        // ------------------------------------------------------------------ the chart on the whole window or screen

        ChartRoom _chartRoom;
        bool _covering;
        WINDOWPLACEMENT _placement;
        WindowStyle _windowStyle;
        ResizeMode _resizeMode;
        Thickness _resizeBorder;

        /// <summary>
        /// Gives Explore's chart the room the page asks for.  On the whole window the list of tools and the status
        /// line step aside; on the whole screen the title bar goes too and the window covers the screen, taskbar
        /// included.  Back on the page everything is where it was - the window maximised again if it was.
        /// </summary>
        public void SetChartRoom(ChartRoom room)
        {
            if (room == _chartRoom) return;
            _chartRoom = room;
            PlaceExplorePath();
            bool wide = room != ChartRoom.Page, screen = room == ChartRoom.Screen;
            SidebarButton.Visibility = StatusBar.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            ApplySidebar();
            RootGrid.RowDefinitions[3].Height = new GridLength(wide ? 0 : 28);
            TitleBar.Visibility = screen ? Visibility.Collapsed : Visibility.Visible;
            // A note lies on the lower edge of a page.  A chart that has the room has its legend and the line on what
            // is selected there, so meanwhile notes come in at the top: just under the page's buttons, on the strip
            // that heads the chart - where a note on how to leave full screen is looked for anyway.
            ToastHost.VerticalAlignment = wide ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            ToastHost.Margin = wide ? V.Space(24, 54, 24, 0) : V.Space(24, 0, 24, 30);
            ApplyCaption();
            CoverScreen(screen);
        }

        /// <summary>The strip at the top of the window that Windows takes for its title bar (drag to move, double
        /// click to maximise): as high as the title bar is drawn - and nothing while the chart has the whole screen,
        /// where the top of the window is the page's own buttons.</summary>
        void ApplyCaption()
        {
            double height = _chartRoom == ChartRoom.Screen ? 0 : Settings.Current.UseClassicLayout ? 36 : 46;
            RootGrid.RowDefinitions[0].Height = new GridLength(height);
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (chrome != null) chrome.CaptionHeight = height * UiScale;
        }

        internal void ApplyLayout(bool redraw = true)
        {
            LayoutMetrics.Apply();
            ApplyCaption();
            // A simultaneous palette change already redraws the custom bars and charts.
            if (redraw)
                foreach (var view in _views.Values) Redraw(view);
        }

        /// <summary>The window as it is without a chart filling it (before it closes or hides, so that its own size
        /// and place are what is remembered).</summary>
        void LeaveChartRoom()
        {
            if (_chartRoom == ChartRoom.Page) return;
            if (_views.TryGetValue("explore", out var explore) && explore is ExploreView page) page.LeaveFull();
            SetChartRoom(ChartRoom.Page);
        }

        /// <summary>
        /// Puts the window over the whole of the screen it is on, or back where it was.  Windows takes a window that
        /// covers a screen for a full-screen one and keeps the taskbar under it; staying on top while it is the
        /// active window makes sure of that, and stepping down when another window is chosen lets that one show.
        /// </summary>
        void CoverScreen(bool on)
        {
            if (on == _covering) return;
            // a window drawn off-screen for a picture is never moved onto the screen (but in the runs that check just this)
            if ((Arg("--render") != null || Arg("--render-all") != null) && Arg("--cover-test") == null && Arg("--input-test") == null) return;
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (on)
            {
                var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO)) };
                var placement = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
                if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* the nearest screen */), ref info) || !GetWindowPlacement(hwnd, ref placement)) return;
                _placement = placement;
                _windowStyle = WindowStyle;
                _resizeMode = ResizeMode;
                _resizeBorder = chrome?.ResizeBorderThickness ?? default;
                _covering = true;
                if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;   // maximised keeps clear of the taskbar
                // Hiding the WPF title bar alone leaves Windows able to paint its caption over the chart.
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;   // no edges to drag at the screen's edges
                if (chrome != null) chrome.ResizeBorderThickness = new Thickness(0);
                SetWindowPos(hwnd, IntPtr.Zero, info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right - info.rcMonitor.Left,
                    info.rcMonitor.Bottom - info.rcMonitor.Top, 0x0004 /* keep the order */ | 0x0020 /* frame changed */);
                Topmost = IsActive;
            }
            else
            {
                _covering = false;
                Topmost = false;
                WindowStyle = _windowStyle;
                ResizeMode = _resizeMode;
                if (chrome != null) chrome.ResizeBorderThickness = _resizeBorder;
                SetWindowPlacement(hwnd, ref _placement);
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (_covering) Topmost = true;
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            if (_covering) Topmost = false;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct WINDOWPLACEMENT { public int length, flags, showCmd, minX, minY, maxX, maxY; public RECT rcNormalPosition; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr window, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        // ------------------------------------------------------------------ window chrome

        void UpdateMaxState()
        {
            double pad = SystemParameters.WindowResizeBorderThickness.Left + 4;
            RootBorder.Padding = WindowState == WindowState.Maximized ? new Thickness(pad) : new Thickness(0);
            MaxIcon.Data = Visuals.Icon(WindowState == WindowState.Maximized ? "IcRestore" : "IcMaximize");
        }

        void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object sender, RoutedEventArgs e) => Close();

        void ShowAccessStatus(bool administrator)
        {
            AccessStatus.Text = administrator ? Words.Get("Running as administrator") : Words.Get("Running with standard permissions");
            AccessStatus.ToolTip = administrator
                ? Words.Get("SpaceTide has permission to read drive indexes directly for Fast scan on supported drives.")
                : Words.Get("SpaceTide can scan folders your Windows account can open. Fast scan needs administrator access.");
        }

        /// <summary>Fast scan is in use when the app has administrator rights and standard scans were not asked for.</summary>
        internal static bool FastScanOn => Elevation.IsAdministrator && Settings.Current.ScanWith != ScanMethod.Enumerate;

        /// <summary>The memory figure at the top right: shown unless Settings (Appearance, Memory use) turns it off.</summary>
        public void ApplyMemoryUse() => MemoryUse.Visibility = Settings.Current.ShowMemory ? Visibility.Visible : Visibility.Collapsed;

        internal void EnableFastScan()
        {
            var s = Settings.Current;
            if (s.ScanWith == ScanMethod.Enumerate)
            {
                s.ScanWith = ScanMethod.Auto;
                s.Save();
            }
            if (Elevation.IsAdministrator) Toast(Words.Get("Fast scan is on"));
            else RequestElevation();
            UpdateScanModeControls();
        }

        void UpdateScanModeControls()
        {
            UpdateAdminNotice();
            if (_views.TryGetValue("settings", out var settingsPage)) (settingsPage as SettingsView)?.Refresh();
            if (_views.TryGetValue("home", out var homePage)) (homePage as HomeView)?.Refresh();   // its drive cards say how each drive will be read
        }

        /// <summary>The startup message about Fast scan, while it shows: gone once Fast scan is in use, otherwise
        /// saying what it takes - a restart as administrator, or the switch turned back on.</summary>
        void UpdateAdminNotice()
        {
            if (AdminNotice.Visibility != Visibility.Visible) return;
            if (FastScanOn) AdminNotice.Visibility = Visibility.Collapsed;
            else AdminNotice.Tag = Settings.Current.ScanWith == ScanMethod.Enumerate ? "Off" : null;
        }

        void CloseAdminNotice_Click(object sender, RoutedEventArgs e) => AdminNotice.Visibility = Visibility.Collapsed;

        internal void RefreshStartupReminder() => AdminNotice.DataContext = !Settings.Current.HideAdminNotice;

        void AdminNoticePreference_Changed(object sender, RoutedEventArgs e)
        {
            bool hide = ((ToggleSwitch)sender).IsChecked != true;
            if (Settings.Current.HideAdminNotice == hide) return;
            Settings.Current.HideAdminNotice = hide;
            RefreshStartupReminder();
            Settings.Current.Save();
            if (_views.TryGetValue("settings", out var settingsPage)) (settingsPage as SettingsView)?.Refresh();   // its "Fast scan reminder"
        }

        /// <summary>The message's button: Fast scan switched off is turned back on (with the question about a restart
        /// when that needs one); otherwise SpaceTide restarts as administrator.</summary>
        void AdminNoticeAction_Click(object sender, RoutedEventArgs e)
        {
            if (Settings.Current.ScanWith == ScanMethod.Enumerate) EnableFastScan();
            else RestartAsAdmin();
        }

        void EnableFastScan_Click(object sender, RoutedEventArgs e) => EnableFastScan();

        public void RequestElevation()
        {
            if (Elevation.IsAdministrator) return;
            if (!Dialogs.Confirm(this, Words.Get("Restart as administrator?"),
                    (ViewHost.Content is RecoverView ? "Recover needs administrator rights to read deleted files from the selected drives." :
                    "Fast scan needs administrator rights to read the drive’s file index directly. It also includes folders you normally can’t open.") +
                    "\n\nWindows will ask for permission (UAC).",
                    Words.Get("Restart as administrator")))
                return;
            RestartAsAdmin();
        }

        void RestartAsAdmin()
        {
            var t = AppState.I.Tree;
            string target = string.IsNullOrEmpty(t?.RequestedPath) ? t?.RootPath : t.RequestedPath;
            if (AppState.I.IsScanning) target = _scanPath;
            string args = ViewHost.Content is RecoverView recovery && !string.IsNullOrEmpty(recovery.SelectedLocations)
                ? "--recover-locations " + QuoteArg(recovery.SelectedLocations)
                : string.IsNullOrEmpty(target) ? "--no-elevate" : "--scan " + QuoteArg(target);
            if (Elevation.RelaunchElevated(args, restarting: true))
            {
                _scanCts?.Cancel();
                BackgroundTasks.Exit();
            }
        }

        /// <summary>Quotes a path for a command line. A trailing backslash must be doubled ("C:\\") or it would escape the quote.</summary>
        public static string QuoteArg(string path)
        {
            if (string.IsNullOrEmpty(path)) return "\"\"";
            int trailing = 0;
            for (int i = path.Length - 1; i >= 0 && path[i] == '\\'; i--) trailing++;
            return "\"" + path + new string('\\', trailing) + "\"";
        }
    }
}
