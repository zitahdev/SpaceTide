using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Spacetide.Cli;

namespace Spacetide
{
    public partial class App : Application
    {
        public static string DataDir
        {
            get
            {
                string d = Core.AppData.Dir;
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        /// <summary>True for screenshot / benchmark runs: never block on message boxes.</summary>
        public static bool Unattended;

        /// <summary>The window (or, started with Windows, the icon) is up: an error from then on is one to keep running
        /// after.  One before it has nothing to keep running, and ends the start.</summary>
        static bool _started;
        SingleInstance _instance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Unattended checks must receive an I/O error if media disappears, even on an empty card reader.
            Core.Native.SetErrorMode(Core.Native.GetErrorMode() | Core.Native.SEM_FAILCRITICALERRORS);
            Unattended = Array.Exists(e.Args, a => string.Equals(a, "--render", StringComparison.OrdinalIgnoreCase) ||
                                                   string.Equals(a, "--render-all", StringComparison.OrdinalIgnoreCase) ||
                                                   string.Equals(a, "--offscreen", StringComparison.OrdinalIgnoreCase));
            InstallCrashHandlers();

            if (e.Args.Length > 0 && e.Args[0] == UI.ExplorerMenu.Switch)
            {
                Shutdown(UI.ExplorerMenu.Host(e.Args));
                return;
            }

            bool transfer = Core.ShellIntegration.TransferRequest(e.Args, out bool move, out string source);
            if (transfer && source == null) { Shutdown(1); return; }

            if (e.Args.Length > 0 && e.Args[0] == Core.Scanning.UsnJournal.SetupSwitch)
            {
                Shutdown(e.Args.Length == 3 && e.Args[1].Length == 1
                    ? Core.Scanning.UsnJournal.CreateIfInactive(e.Args[1][0], e.Args[2]) : 87);
                return;
            }

            // The background follower: no window, just a loop that reads the change journal now and then.
            if (Array.Exists(e.Args, a => string.Equals(a, "--follow", StringComparison.OrdinalIgnoreCase)))
            {
                // optional, for tests: --interval <seconds> --cycles <n>
                int interval = 20, cycles = int.MaxValue;
                for (int i = 0; i + 1 < e.Args.Length; i++)
                {
                    if (string.Equals(e.Args[i], "--interval", StringComparison.OrdinalIgnoreCase)) int.TryParse(e.Args[i + 1], out interval);
                    if (string.Equals(e.Args[i], "--cycles", StringComparison.OrdinalIgnoreCase)) int.TryParse(e.Args[i + 1], out cycles);
                }
                Shutdown(Core.Scanning.JournalFollower.Run(Math.Max(1, interval), Math.Max(1, cycles)));
                return;
            }

            if (CommandLine.IsHeadless(e.Args))
            {
                // A command has no window, so nothing may be left of it after an error: the crash handler's message box
                // would leave it in memory unseen - and one started as administrator cannot be ended by its user then.
                int code;
                try { code = CommandLine.Run(e.Args); }
                catch (Exception ex)
                {
                    WriteCrash("a command", ex);
                    code = 3;
                }
                Shutdown(code);
                return;
            }

            bool Has(string flag) => Array.Exists(e.Args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            bool trayStart = Has("--tray");
            bool diagnostic = false;
#if TESTS
            diagnostic = Unattended || Has("--reopen-test") || Has("--scan-test") || Has("--tray-test");
            UI.BackgroundTasks.SkipStartupRegistration = diagnostic;
#endif
#if TESTS
            bool transferTest = Has("--transfer-test");
            transfer |= transferTest;
#endif
            // Explorer transfers run in a compact window at the caller's privilege level.
            if (!diagnostic && !transfer)
            {
                Core.Elevation.WaitForRestart(e.Args);
                _instance = new SingleInstance();
                if (!_instance.StartOrActivate(e.Args, trayStart))
                {
                    Shutdown(0);
                    return;
                }
            }

            // Test / screenshot modes never touch the user's settings.
            UI.Settings.Disabled = Unattended;
            Core.Drives.SpeedHistory.Disabled = UI.Settings.Disabled;
            UI.Settings.Load();
            string language = UI.Settings.Current.DisplayLanguage;
#if TESTS
            if (diagnostic)
            {
                int index = Array.IndexOf(e.Args, "--language");
                language = index >= 0 && index + 1 < e.Args.Length ? e.Args[index + 1] : "en";
            }
#endif
            UI.Words.Initialize(language);
            UI.Settings.Current.Apply(); // also in test modes: they must not write history
            UI.DividerSizes.Apply();
            // "Start as administrator" in Settings (off unless switched on): ask Windows now for the rights Fast scan
            // needs.  Never in test or screenshot runs, and never for a standard account (Windows would ask that user
            // for somebody else's password at every start; they can still ask for it with the switch in the title bar).
            bool testRun = transfer || UI.Settings.Disabled || Has("--no-elevate") || Has("--reopen-test") || Has("--scan-test") || Has("--tray-test");
            // --tray: started with Windows, into the notification area.  That start never asks for administrator rights
            // (no permission prompt at every sign-in); its checks use Windows' record of changes instead of Fast scan.
            if (trayStart && !UI.Settings.Current.TrayMode)
            {
                UI.BackgroundTasks.SetStartWithWindows(false);   // left over from when the icon was switched on: tidy it away
                Shutdown(0);
                return;
            }
            if (UI.Settings.Current.AlwaysAdmin && !testRun && !trayStart && !Core.Elevation.IsAdministrator && Core.Elevation.CanElevateWithConsent)
            {
                string args = string.Join(" ", Array.ConvertAll(e.Args, UI.MainWindow.QuoteArg));
                if (Core.Elevation.RelaunchElevated(args, restarting: true))
                {
                    Shutdown(0);
                    return;
                }
            }

            if (!HasNet48())
            {
                MessageBox.Show("SpaceTide needs .NET Framework 4.8 or later.\n\nIt is built into Windows 10 (May 2019 Update and later) and Windows 11. " +
                                "On Windows 7 SP1 or 8.1, install it from Microsoft's website and reopen SpaceTide.",
                    "SpaceTide", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }

            string scan = transfer || trayStart ? null : UI.MainWindow.ScanArgument(e.Args);
            bool directScan = !Unattended && !string.IsNullOrEmpty(scan) && !Has("--recover-locations");
            if (directScan)
            {
                UI.WarmUp.AwaitingInteraction = true;
                UI.WarmUp.PrepareScan();
            }
            var opening = directScan && !diagnostic && !Core.ScanSet.IsSet(scan)
                ? new UI.MainWindow.OpeningScan(scan) : null;

            // Start loading the saved scan on a background thread now so disk I/O and decompression overlap with
            // theme loading, window creation and the first frame instead of waiting until MainWindow.Loaded fires.
            if (!UI.Settings.Disabled && UI.Settings.Current.ReopenLastScan && !trayStart &&
                (e.Args.Length == 0 || Has("--reopen-test") ||
                 (!Array.Exists(e.Args, a => a.StartsWith("--", StringComparison.Ordinal) && !string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase)) &&
                  scan == null)))
            {
                UI.StartupPreload.Begin(UI.Settings.Current.RecentDays);
            }

            // Every start compiles the same methods before the window can show.  The runtime notes which (a small file
            // beside the settings) and, from the second start on, compiles them ahead on the other processors while
            // this one makes the window.  Only for a start that shows the window, so no other kind of run replaces
            // the list with its own.
            if (!transfer && !UI.Settings.Disabled && !trayStart)
            {
                try
                {
                    System.Runtime.ProfileOptimization.SetProfileRoot(DataDir);
                    System.Runtime.ProfileOptimization.StartProfile("start.jit");
                }
                catch { }
            }

            // The look: the user's choice (dark by default); test and screenshot runs are dark unless --theme says
            // otherwise, so their pictures do not depend on the PC they run on.  --look "Deep tide" names one of
            // the looks, for a picture of it (it counts for the dark or the light list, whichever has it).
            var theme = UI.Settings.Disabled ? UI.ThemeMode.Dark : UI.Settings.Current.Theme;
            for (int i = 0; i + 1 < e.Args.Length; i++)
            {
                if (string.Equals(e.Args[i], "--theme", StringComparison.OrdinalIgnoreCase) && Enum.TryParse(e.Args[i + 1], true, out UI.ThemeMode forced)) theme = forced;
                if (string.Equals(e.Args[i], "--look", StringComparison.OrdinalIgnoreCase))
                {
                    UI.Theme.DarkName = UI.Theme.LightName = e.Args[i + 1];
                    // in a picture, the Settings page then names the look that is on (nothing is saved in such a run)
                    if (UI.Settings.Disabled) UI.Settings.Current.DarkTheme = UI.Settings.Current.LightTheme = e.Args[i + 1];
                }
            }
            if (UI.Settings.Disabled) UI.Settings.Current.Theme = theme;
#if TESTS
            if (UI.Settings.Disabled && Has("--classic")) UI.Settings.Current.ClassicLayout = true;
#endif
            UI.LayoutMetrics.Apply();
            UI.Theme.Apply(theme);
            UI.IconThemes.Apply(UI.Settings.Current.Icons);
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu),
                System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler(UI.Controls.MenuPopup.PointerMenu));
            if (transfer)
            {
#if TESTS
                if (transferTest)
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    UI.TransferWindow.Test(e.Args);
                    return;
                }
#endif
                MainWindow = new UI.TransferWindow(source, move);
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow.Show();
                return;
            }
            if (!diagnostic && !UI.Settings.Disabled) Task.Run(() => Core.ShellIntegration.RepairIfMoved());   // the Explorer menu follows the exe when it moved

            if (trayStart)
            {
                // only the icon: no window and no scan in memory until the user opens it
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            else
            {
                // A static scan needs no additional hardware surfaces. Switch to normal WPF
                // acceleration on the first interaction for browsing and animation.
                var rendering = System.Windows.Media.RenderOptions.ProcessRenderMode;
                if (directScan) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                var window = new UI.MainWindow(e.Args, scan) { Opening = opening };
                MainWindow = window;
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                if (opening?.Scan.Status == TaskStatus.RanToCompletion)
                    opening.FirstLayout = window.ShowFinishedScan(opening);
                window.Show();
                if (directScan)
                {
                    // Do not hold both the scanner's temporary buffers and the hardware
                    // renderer's surfaces during startup. Interaction always takes priority.
                    void Restore(object sender, EventArgs args)
                    {
                        window.PreviewMouseDown -= Restore;
                        window.PreviewKeyDown -= Restore;
                        window.PreviewMouseWheel -= Restore;
                        window.Closed -= Restore;
                        System.Windows.Media.RenderOptions.ProcessRenderMode = rendering;
                        UI.WarmUp.AwaitingInteraction = false;
                        if (!window.IsClosed && !UI.Settings.Disabled) UI.WarmUp.Start(Dispatcher);
                    }
                    window.PreviewMouseDown += Restore;
                    window.PreviewKeyDown += Restore;
                    window.PreviewMouseWheel += Restore;
                    window.Closed += Restore;
                    // Keep start.jit confined to startup even when the result is left on screen.
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        try { System.Runtime.ProfileOptimization.StartProfile(null); } catch { }
                    }));
                }
            }
            UI.BackgroundTasks.Apply();   // the icon, the scheduled checks and the start with Windows, as the settings say
            _instance?.Listen();
            _started = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { base.OnExit(e); }
            finally { _instance?.Dispose(); }
        }

        static bool HasNet48()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    object rel = k?.GetValue("Release");
                    return rel is int r && r >= 528040;
                }
            }
            catch { return true; }
        }

        void InstallCrashHandlers()
        {
            // Windows signing out or shutting down closes the window for good, whatever the settings say: no question
            // about the notification area then (asked on a first close, it stood in the way of saving), no hiding.
            // (This was set only with the notification-area icon on.)
            SessionEnding += (s, ev) => UI.BackgroundTasks.Exiting = true;
            DispatcherUnhandledException += (s, ev) =>
            {
                WriteCrash("UI thread", ev.Exception);
                ev.Handled = true;
                // Before the window is up there is nothing to keep running: the start ends, saying why.  (It stayed in
                // memory with no window, unseen, and each new try added one.)
                if (Unattended || !_started)
                {
                    if (!Unattended)
                        try { MessageBox.Show("SpaceTide could not start.\n\n" + ev.Exception.Message + CrashNote(), "SpaceTide", MessageBoxButton.OK, MessageBoxImage.Error); }
                        catch { }
                    Shutdown(2);
                    return;
                }
                try
                {
                    MessageBox.Show("SpaceTide encountered an error and will try to keep running.\n\n" + ev.Exception.Message + CrashNote(),
                        "SpaceTide", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, ev) => WriteCrash("background thread", ev.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (s, ev) =>
            {
                WriteCrash("task", ev.Exception);
                ev.SetObserved();
            };
        }

        /// <summary>Where the details of an error were written; nothing when not even the data folder can be named
        /// (the message is shown all the same).</summary>
        static string CrashNote()
        {
            try { return "\n\nDetails were written to " + Path.Combine(DataDir, "crash.log"); }
            catch { return ""; }
        }

        public static void WriteCrash(string where, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Unhandled exception on {where} (v{typeof(App).Assembly.GetName().Version}, {Core.OsVersion.FriendlyName})");
                sb.AppendLine(ex?.ToString() ?? "(null)");
                sb.AppendLine();
                File.AppendAllText(Path.Combine(DataDir, "crash.log"), sb.ToString());
            }
            catch { }
        }
    }
}
