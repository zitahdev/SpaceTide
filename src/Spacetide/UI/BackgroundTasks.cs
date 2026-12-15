using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.UI
{
    /// <summary>
    /// SpaceTide between uses: an icon in the notification area (when the user wants one), checks that bring the
    /// last scan up to date every few hours and add it to the growth history, a notification when a drive grew a
    /// lot, and the start with Windows.  While the window is closed the app holds no scan in memory: a check loads the
    /// saved scan, updates it, saves it and lets go of it again, at background priority.
    /// </summary>
    public static class BackgroundTasks
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunValue = "Spacetide";

        static TrayIcon _tray;
        static DispatcherTimer _timer;
        static DateTime _nextCheck;
        static bool _checking;
        static string _lastAlertTarget = "explore";

        /// <summary>The app is really ending (Exit in the menu, a restart as administrator, Windows signing out).</summary>
        public static bool Exiting { get; set; }

        /// <summary>Closing the window leaves the app running in the notification area.</summary>
        public static bool KeepsRunning => !Settings.Disabled && Settings.Current.TrayMode;

        /// <summary>When the last background check ran and what it said (the tooltip and the tests read it).</summary>
        public static string LastCheck { get; private set; } = "";

        /// <summary>Puts everything in place for the current settings; called at start and whenever they change.</summary>
        public static void Apply()
        {
            var app = Application.Current;
            if (app == null || Settings.Disabled) return;
            if (KeepsRunning)
            {
                if (_tray == null)
                {
                    _tray = new TrayIcon();
                    _tray.Clicked += () => ShowMain();
                    _tray.NotificationClicked += () => ShowMain(_lastAlertTarget, _lastAlertScan);
                    _tray.MenuRequested += ShowMenu;
                    UpdateTip();
                    app.Exit += (s, e) => Stop();
                }
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            else
            {
                Stop();
                app.ShutdownMode = app.MainWindow != null && app.MainWindow.IsVisible ? ShutdownMode.OnMainWindowClose : ShutdownMode.OnLastWindowClose;
            }
            _nextCheck = default;
            if (!Settings.Current.Schedule.IsOff)
            {
                if (_timer == null)
                {
                    // a minute is fine-grained enough, and checking the clock (not counting ticks) survives sleep
                    _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
                    _timer.Tick += (s, e) =>
                    {
                        // Between checks a tick only reads the clock. Revisit the list periodically for
                        // newly attached drives, and immediately on a clock rollback or settings change.
                        var now = DateTime.Now;
                        if (now >= _nextCheck || _nextCheck > now.AddMinutes(15)) _ = Check(dueOnly: true);
                    };
                }
                _timer.Start();
            }
            else _timer?.Stop();
            SetStartWithWindows(Settings.Current.TrayMode && Settings.Current.StartInTray);
        }

        static void Stop()
        {
            _tray?.Dispose();
            _tray = null;
        }

        // ------------------------------------------------------------------ window

        /// <summary>
        /// Shows the window (making it if the app started in the notification area), optionally on a page, and
        /// optionally with a saved scan other than the last one (the one a notification was about).
        /// </summary>
        public static async void ShowMain(string view = null, string scan = null, string scanTarget = null, string settingsCategory = null)
        {
            var app = Application.Current;
            // a check started while the window was closed lowered the whole process, the window with it: it goes on at
            // the usual priority now (ending the background mode twice, here and after the check, does no harm)
            SetBackgroundMode(false);
            if (!(app.MainWindow is MainWindow w) || w.IsClosed)
            {
                w = new MainWindow(scanTarget == null ? Array.Empty<string>() : new[] { "--scan", scanTarget });
                app.MainWindow = w;
                w.Show();
            }
            else
            {
                var opening = w.ShowFromTray();
                if (scanTarget != null)
                {
                    await opening;
                    if (!w.IsClosed) w.StartScan(scanTarget);
                }
            }
            if (scan != null)
            {
                // the window opens its last scan first; the one asked for, once that is done
                await w.WhenSettled();
                var shown = AppState.I.Tree;
                if (shown == null || !SameTarget(shown.Target, scan))
                {
                    var info = ScanCache.Find(scan);
                    if (info != null) await w.OpenSavedScan(info);
                }
            }
            if (view != null) w.ShowView(view);
            if (settingsCategory != null) w.GetView<Views.SettingsView>("settings").ShowCategory(settingsCategory);
        }

        /// <summary>Ends the app for real.</summary>
        public static void Exit()
        {
            Exiting = true;
            Stop();
            Application.Current.Shutdown();
        }

        static void ShowMenu(Point screenPixels)
        {
            var m = Menu();
            m.Placement = PlacementMode.AbsolutePoint;
            // the point arrives in screen pixels; the menu is placed in device-independent units
            double scale = Math.Max(0.5, PixelsPerDip());
            m.HorizontalOffset = screenPixels.X / scale;
            m.VerticalOffset = screenPixels.Y / scale;
            m.Opened += (s, e) => _tray?.BringMenuToFront(m);
            m.IsOpen = true;
        }

        /// <summary>
        /// The icon's right-click menu, in short groups: what it keeps an eye on (a line to read, not a button), the
        /// app and its quickest uses, the pages a check leads to, then Settings and Exit.  The app's own menu look,
        /// with an icon on each line.
        /// </summary>
        internal static ContextMenu Menu()
        {
            var m = new ContextMenu();
            void Item(string header, string icon, Action a, bool bold = false, string keys = null, bool enabled = true)
            {
                var path = new System.Windows.Shapes.Path { Data = Visuals.Icon(icon), Width = 14, Height = 14, Stretch = System.Windows.Media.Stretch.Uniform, Fill = Theme.Live("Text2") };
                var mi = new MenuItem { Header = header, Icon = path, InputGestureText = keys ?? "", IsEnabled = enabled, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
                mi.Click += (s, e) => a();
                m.Items.Add(mi);
            }
            string status = StatusText();
            if (status != null)
            {
                // a TextBlock: paths keep their underscores (a plain header reads one as a shortcut key)
                var line = new TextBlock { Text = status, FontSize = 12, Foreground = Theme.Live("Muted"), TextWrapping = TextWrapping.Wrap, MaxWidth = 276, LineHeight = 17, Margin = new Thickness(-26, 0, 0, 0) };   // level with the icons below
                m.Items.Add(new MenuItem { Header = line, IsHitTestVisible = false, Focusable = false });
                m.Items.Add(new Separator());
            }
            Item(Words.Get("Open SpaceTide"), "IcLogo", () => ShowMain(), bold: true);
            Item(Words.Get("Search..."), "IcSearch", () => ShowMain("search"), keys: "Ctrl+F");
            Item(_checking ? Words.Get("Checking...") : Words.Get("Check now"), "IcRefresh", () => CheckNow(), enabled: !_checking);
            m.Items.Add(new Separator());
            Item(Words.Get("Changes"), "IcHistory", () => ShowMain("changes"));
            Item(Words.Get("Free up space"), "IcBroom", () => ShowMain("clean"));
            m.Items.Add(new Separator());
            Item(Words.Get("Scheduled scans"), "IcCalendar", () => ShowMain("settings", settingsCategory: "schedule"));
            Item(Words.Get("Settings"), "IcCog", () => ShowMain("settings"));
            Item(Words.Get("Exit"), "IcClose", Exit);
            return m;
        }

        /// <summary>What the icon keeps an eye on, in two lines: the drive's free space, and when it was checked (and how
        /// often it will be).  Null before anything was scanned.</summary>
        static string StatusText()
        {
            try
            {
                var info = LastSaved();
                if (info == null) return null;
                // (a Linux distro is not asked how full it is: asking would start it)
                VolumeInfo vol = null;
                if (!info.IsSet && !Wsl.Touches(info.Target))
                {
                    // asked away from the window and waited for a moment only: a network drive whose server is off
                    // held the menu up until Windows gave up on it (its path stands in for its free space then)
                    string path = info.VolumeRoot.Length > 0 ? info.VolumeRoot : info.RootPath;
                    var ask = Task.Run(() => VolumeInfo.ForPath(path));
                    if (ask.Wait(300)) vol = ask.Result;
                }
                string first = info.IsSet ? info.RootPath : vol != null && vol.TotalBytes > 0 ? $"{Format.Bytes(vol.FreeBytes)} free on {vol.Root.TrimEnd('\\')}" : info.RootPath;
                var schedule = Settings.Current.Schedule;
                string how = schedule.IsOff ? "no regular checks" : "checked " + schedule.Describe();
                return first + "\nLast checked " + Format.Age(info.ScannedAt.ToUniversalTime().ToFileTimeUtc()) + ", " + how;
            }
            catch { return null; }
        }

        static double PixelsPerDip()
        {
            try
            {
                using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96.0;
            }
            catch { return 1; }
        }

        // ------------------------------------------------------------------ start with Windows

        static string ExePath => Process.GetCurrentProcess().MainModule?.FileName ?? "";

        /// <summary>The command Windows runs at sign-in: the app, in the notification area, without asking for rights.</summary>
        public static string StartCommand => "\"" + ExePath + "\" --tray";

#if TESTS
        // Reopen and tray diagnostics load saved settings, but Windows startup belongs to the installed app.
        internal static bool SkipStartupRegistration;
#endif

        public static void SetStartWithWindows(bool on)
        {
#if TESTS
            if (SkipStartupRegistration) return;
#endif
            try
            {
                if (!on)
                {
                    using (var ro = Registry.CurrentUser.OpenSubKey(RunKey, writable: false))
                        if (ro == null || ro.GetValue(RunValue) == null) return;
                }
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) return;
                    if (on)
                    {
                        if (!string.Equals(k.GetValue(RunValue) as string, StartCommand, StringComparison.OrdinalIgnoreCase)) k.SetValue(RunValue, StartCommand);
                    }
                    else if (k.GetValue(RunValue) != null) k.DeleteValue(RunValue, false);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ checks

        static bool SameTarget(string a, string b) => string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The saved scans the checks keep up to date: the last scan, whatever it is of, and every set of drives and
        /// folders on Overview that has a saved scan - those were chosen to be kept an eye on together.
        /// </summary>
        internal static List<ScanCache.Info> Watched()
        {
            var all = ScanCache.List();   // the newest first
            var result = new List<ScanCache.Info>();
            var settings = Settings.Current;
            if (settings.ScheduleSelected && !settings.Schedule.IsOff)
            {
                // Never fall back to the last location, even if all selected drives are offline.
                foreach (var letter in settings.ScheduleVolumes.Keys.OrderBy(c => c))
                    if (settings.WatchesDrive(letter)) AddDrive(letter + @":\");
                return result;
            }
            void AddDrive(string root)
            {
                if (result.Any(i => !i.IsSet && SameTarget(i.Target, root))) return;
                result.Add(all.FirstOrDefault(i => !i.IsSet && SameTarget(i.Target, root)) ??
                    new ScanCache.Info { RootPath = root, VolumeRoot = root });
            }
            var last = LastSaved(all);
            // Never a scan that reaches into a Linux distro: scanning it starts the distro, and that happens only
            // when the user asks for it - not on a timer, with nobody at the PC.
            if (last != null && !Wsl.Touches(last.Target)) result.Add(last);
            var sets = Settings.Current.ScanSets;
            foreach (var i in all)
                if (!ReferenceEquals(i, last) && i.IsSet && !Wsl.Touches(i.Target) && sets.Any(s => SameTarget(s, i.Target))) result.Add(i);
            // with a schedule of all drives: every drive of this PC as well - its saved scan, or, never scanned, the
            // drive as such (no file: its first scan is made when its time comes)
            if (Settings.Current.ScheduleAllDrives && !Settings.Current.Schedule.IsOff)
                foreach (var d in Drives()) AddDrive(d.Root);
            return result;
        }

        static List<VolumeInfo> _drives;
        static DateTime _drivesAt;

        /// <summary>This PC's drives, asked for at most every quarter of an hour: the schedule looks at its list every
        /// minute, and asking every drive about itself that often would keep sleeping disks awake.</summary>
        static List<VolumeInfo> Drives()
        {
            if (_drives == null || (DateTime.Now - _drivesAt).Duration().TotalMinutes >= 15)
            {
                _drives = ScanSet.LocalDrives();
                _drivesAt = DateTime.Now;
            }
            return _drives;
        }

        /// <summary>
        /// The saved scan of what was on screen last, else the newest saved scan.  (The newest alone would do only
        /// until a check of another scan saves that one.)
        /// </summary>
        internal static ScanCache.Info LastSaved(List<ScanCache.Info> all = null)
        {
            all = all ?? ScanCache.List();
            string last = Settings.Current.LastScan;
            return (string.IsNullOrEmpty(last) ? null : all.FirstOrDefault(i => SameTarget(i.Target, last))) ?? all.FirstOrDefault();
        }

        /// <summary>When each scan was last checked, for scans a check did not save again (it failed, or yielded).</summary>
        static readonly Dictionary<string, DateTime> CheckedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The watched scans whose time has come by the schedule, each on its own clock.</summary>
        internal static List<ScanCache.Info> DueNow(DateTime now)
        {
            var schedule = Settings.Current.Schedule;
            if (schedule.IsOff) return new List<ScanCache.Info>();
            return Watched().Where(i => NextCheck(i, now) <= now).ToList();
        }

        // The preview and the timer must use exactly the same clock, including a missed check.
        internal static DateTime? NextCheck(ScanCache.Info i, DateTime now)
        {
            var schedule = Settings.Current.Schedule;
            var since = Settings.Current.ScheduleSince;
            var last = CheckedAt.TryGetValue(i.Target, out var c) && c > i.ScannedAt ? c : i.ScannedAt;
            if ((schedule.Kind != ScheduleKind.Every || string.IsNullOrEmpty(i.File)) && since > last) last = since;
            return schedule.NextDue(last, now);
        }

        static CancellationTokenSource _checkCts;

        /// <summary>The user started something (a scan, F5): a check running without the window stops and is done later.</summary>
        public static void YieldToUser() => _checkCts?.Cancel();

        /// <summary>"Check now" in the icon's menu: every watched scan, due or not.</summary>
        public static void CheckNow() => _ = Check(dueOnly: false);

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>The tray test: "Check now", awaited; how many scans it checked.</summary>
        internal static async Task<int> CheckNowForTest()
        {
            await Check(dueOnly: false);
            return _lastCheckCount;
        }
#endif

        static int _lastCheckCount;

        /// <summary>
        /// Brings the watched scans up to date, one after the other: the one on screen behind the page, every other one
        /// without the window (loaded, updated, saved, let go of) at background priority.
        /// </summary>
        static async Task Check(bool dueOnly)
        {
            if (_checking || (dueOnly && Settings.Current.Schedule.IsOff)) return;
            _checking = true;
            try
            {
                var settings = Settings.Current;
                var since = settings.ScheduleSince;
                var selected = settings.ScheduleSelected && !settings.Schedule.IsOff;
                var targets = Watched();
                _nextCheck = default;
                if (dueOnly)
                {
                    var now = DateTime.Now;
                    var next = now.AddMinutes(15);
                    targets.RemoveAll(info =>
                    {
                        var due = NextCheck(info, now);
                        if (due <= now) return false;
                        if (due < next) next = due.Value;
                        return true;
                    });
                    if (targets.Count == 0) { _nextCheck = next; return; }
                }
                int done = 0;
                foreach (var info in targets)
                {
                    // A previous scan may have taken hours. Recheck the schedule and drive before each turn.
                    if (settings != Settings.Current || since != settings.ScheduleSince) break;
                    if (selected && !settings.WatchesDrive(info.RootPath[0])) continue;
                    var w = Application.Current.MainWindow as MainWindow;
                    bool visible = w != null && w.IsVisible && !w.IsClosed;
                    var shown = AppState.I.Tree;
                    if (w != null && !w.IsClosed && w.HasActiveWork) break;
                    // a check saves the scan and a snapshot: none while SpaceTide's data drive is searched for deleted files
                    if (Core.AppData.WritesHeld) break;
                    if (visible && shown != null && SameTarget(shown.Target, info.Target))
                    {
                        long usedBefore = Measure(shown);
                        await w.CheckQuietly(dueOnly);
                        var after = AppState.I.Tree;
                        // a set with a drive missing on either side: its total says nothing about growth
                        if (after != null && SameTarget(after.Target, shown.Target) && shown.MissingParts.Length == 0 && after.MissingParts.Length == 0)
                            Report(after.RootPath, after.Target, after.IsSet, usedBefore, Measure(after), after.VolumeTotalBytes, after.ScannedAt - shown.ScannedAt);
                    }
                    else
                    {
                        using var cts = _checkCts = new CancellationTokenSource();
                        using var turn = w == null || w.IsClosed ? null :
                            w.ScheduleWork("home", "Check " + ScanSet.Label(info.Target), cts.Token, "background-check");
                        if (turn != null && !await turn.Ready) { _checkCts = null; break; }
                        if (settings != Settings.Current || since != settings.ScheduleSince ||
                            selected && !settings.WatchesDrive(info.RootPath[0])) { _checkCts = null; continue; }
                        var progress = new ScanProgress { Pause = new WorkPause() };
                        // background priority is for the whole process: only while there is no window to slow down
                        bool lowPriority = !visible;
                        CheckResult r = null;
                        // one scan that cannot be made - its drive was unplugged, say - must not hold up the others,
                        // nor be tried again every minute: it waits for its next time
                        void ReportProgress()
                        {
                            if (Application.Current.MainWindow is MainWindow window && window.IsVisible && !window.IsClosed)
                                window.ShowBackgroundCheck(info.Target, progress, cts);
                        }
                        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
                        timer.Tick += (s, e) => ReportProgress();
                        ReportProgress();
                        timer.Start();
                        try { r = await Task.Run(() => CheckWithoutWindow(info, cts.Token, lowPriority, progress, scheduled: dueOnly)); }
                        catch (Exception ex) { App.WriteCrash("background check of " + info.Target, ex); }
                        finally
                        {
                            timer.Stop();
                            if (Application.Current.MainWindow is MainWindow window && !window.IsClosed) window.ShowBackgroundCheck(null, null, null);
                            _checkCts = null;
                        }
                        if (cts.IsCancellationRequested) break;   // yielded to the user: done later
                        if (r != null && !r.Incomplete) Report(r.Root, r.Target, r.IsSet, r.UsedBefore, r.UsedNow, r.Total, r.Since);
                        // a copy of it from earlier in this session is out of date now: Overview opens the saved one
                        if (r != null) AppState.I.Forget(info.Target);
                    }
                    CheckedAt[info.Target] = DateTime.Now;
                    done++;
                }
                _lastCheckCount = done;
                if (done > 0)
                {
                    UpdateTip();
                    if (Application.Current.MainWindow is MainWindow mw && mw.IsVisible) mw.RefreshOverview();
                }
            }
            catch (Exception ex) { App.WriteCrash("background check", ex); }
            finally { _checking = false; }
        }

        public sealed class CheckResult
        {
            public string Root = "", How = "", Target = "";
            public long UsedBefore, UsedNow, Total;
            public TimeSpan Since;
            public bool IsSet;   // drives and folders scanned together: the figures are what was scanned, not a drive's used space
            public bool Incomplete;   // a set with a drive missing before or now: no alert from its totals
        }

        /// <summary>What a check compares: the drive's used space, or for a set what was scanned.</summary>
        static long Measure(FileTree t) => t.IsSet ? t.Alloc[t.Root] : t.VolumeTotalBytes - t.VolumeFreeBytes;

#if TESTS   // the developer copy only: tests and checks use it
        /// <summary>The last scan, checked without the window (the tests, and the tray test).</summary>
        public static CheckResult CheckWithoutWindow() => CheckWithoutWindow(LastSaved(), CancellationToken.None, lowPriority: true);
#endif

        /// <summary>
        /// A saved scan, brought up to date and saved again, and recorded in the growth history - all without the
        /// window, and with <paramref name="lowPriority"/> at background priority (the check yields its processor time
        /// and disk reads to whatever the user is doing; it applies to the whole process, so only while the window is
        /// closed).  Nothing of it stays in memory afterwards.  Null when there is nothing to check or it was stopped.
        /// </summary>
        public static CheckResult CheckWithoutWindow(ScanCache.Info info, CancellationToken ct, bool lowPriority, ScanProgress progress = null, bool scheduled = false)
        {
            if (info == null) return null;
            progress ??= new ScanProgress();
            using var history = new ScanHistory(scheduled ? ScanHistory.Scheduled : "Background drive check", info.Target);
            bool background = lowPriority && SetBackgroundMode(true);
            try
            {
                var r = new CheckResult { Root = info.RootPath, Target = info.Target, IsSet = info.IsSet };
                var opts = Settings.Current.ScanOptionsFor(info.Target);
                opts.HistoryName = null;   // one record includes opening the saved scan, the check and any full-scan fallback
                opts.Background = true;   // nobody waits for a check: the window comes first
                FileTree fresh;
                if (info.IsSet)
                {
                    opts.UseSavedDriveIndex = opts.KeepRefreshState && Settings.Current.ReopenLastScan;
                    opts.KeepRefreshState = opts.UseSavedDriveIndex;
                    // The previous total comes from the last snapshot with every folder present.
                    var last = Snapshots.Enabled ? Snapshots.List(info.Target).OrderBy(s => s.Taken).LastOrDefault() : null;
                    fresh = ScanEngine.Scan(opts, progress, ct);
                    r.How = "scanned again";
                    r.UsedBefore = last?.TotalAlloc ?? 0;
                    r.Incomplete = last == null || fresh.MissingParts.Length > 0;
                    r.Since = fresh.ScannedAt - (last?.Taken ?? info.ScannedAt);
                }
                else if (string.IsNullOrEmpty(info.File))
                {
                    // a drive of the schedule that was never scanned: its first scan, with nothing to compare it with
                    fresh = ScanEngine.Scan(opts, progress, ct);
                    r.How = "scanned for the first time";
                    r.Incomplete = true;
                }
                else if (info.JournalId == 0 && !string.IsNullOrEmpty(info.Method))
                {
                    // Without a journal the saved tree cannot be refreshed. Its fixed header
                    // already has the old usage. Never inflate a second tree just for that figure.
                    r.UsedBefore = info.UsedBytes;
                    r.How = "scanned again";
                    fresh = ScanEngine.Scan(opts, progress, ct);
                    r.Since = fresh.ScannedAt - info.ScannedAt;
                }
                else
                {
                    var t = ScanCache.Load(info.File, Settings.Current.RecentDays);
                    opts = Settings.Current.ScanOptionsFor(scheduled && ScanSet.IsDriveRoot(info.Target) ? info.Target :
                        !string.IsNullOrEmpty(t.RequestedPath) ? t.RequestedPath : t.RootPath);
                    opts.HistoryName = null;
                    opts.Background = true;
                    r.UsedBefore = Measure(t);
                    fresh = null;
                    if ((opts.KeepRefreshState && t.Mft != null) || (t.FileId != null && t.JournalId != 0))
                        fresh = ScanEngine.Refresh(t, opts, progress, ct, out _);
                    r.How = fresh == null ? "scanned again" : ReferenceEquals(fresh, t) ? "nothing had changed" : "updated";
                    if (fresh == null) fresh = ScanEngine.Scan(opts, progress, ct);
                    // nothing had changed: the scan is still right, as of now - so it is saved with this time and the growth
                    // history gets a point for it (a few bytes) instead of a gap
                    if (ReferenceEquals(fresh, t)) t.ScannedAt = DateTime.Now;
                    r.Since = fresh.ScannedAt - info.ScannedAt;
                }
                fresh.FromCache = false;
                ScanCache.TrySave(fresh);
                Snapshots.TrySave(fresh);
                r.UsedNow = Measure(fresh);
                r.Total = fresh.VolumeTotalBytes;
                history.Finish(fresh.MissingParts.Length > 0 ? "Partial" : "Completed", r.How + Environment.NewLine + ScanHistory.Summary(fresh));
                LastCheck = $"{DateTime.Now:HH:mm}: {r.Root} {r.How}";
                return r;
            }
            catch (OperationCanceledException) { history.Finish("Stopped", progress.Phase); return null; }
            catch (ScanUnavailableException ex)
            {
                history.Finish("Unavailable", ex.Message);
                LastCheck = $"{DateTime.Now:HH:mm}: {ScanSet.Label(info.Target)} unavailable";
                return null;
            }
            catch (Exception ex) { history.Finish("Failed", ex.Message); throw; }
            finally
            {
                if (background) SetBackgroundMode(false);
                Snapshots.TrimStateCache();
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
            }
        }

        static string _lastAlertScan;   // what the last notification was about (a click opens its growth)

        static void Report(string root, string target, bool set, long usedBefore, long usedNow, long total, TimeSpan since)
        {
            long alert = Settings.Current.AlertGB > 0 ? (long)Settings.Current.AlertGB << 30 : 0;
            string text = set ? BackgroundSchedule.AlertScanned(root, usedBefore, usedNow, alert, since)
                              : BackgroundSchedule.Alert(root, usedBefore, usedNow, total, alert, since, Settings.Current.LowSpacePercent);
            if (text == null || _tray == null) return;
            _lastAlertTarget = "changes";
            _lastAlertScan = target;
            _tray.Notify("SpaceTide", text + " Click to see which folders grew.");
        }

        /// <summary>A notification from the icon (nothing when there is no icon).</summary>
        public static void Notify(string text) => _tray?.Notify("SpaceTide", text);

        /// <summary>The icon's tooltip: the drive of the last scan and its free space.  Worked out away from the window: a
        /// network drive whose server is off held up the window (at start, too) until Windows gave up on it.</summary>
        public static async void UpdateTip()
        {
            if (_tray == null) return;
            string tip = await Task.Run(TipText);
            if (tip != null) _tray?.SetTip(tip);
        }

        static string TipText()
        {
            try
            {
                var info = LastSaved();
                string tip = "SpaceTide";
                if (info != null)
                {
                    var vol = info.IsSet || Wsl.Touches(info.Target) ? null : VolumeInfo.ForPath(info.VolumeRoot.Length > 0 ? info.VolumeRoot : info.RootPath);
                    tip += info.IsSet ? " - " + info.RootPath : vol != null && vol.TotalBytes > 0 ? $" - {Format.Bytes(vol.FreeBytes)} free on {vol.Root}" : "";
                    tip += $"\nLast checked {Format.Age(info.ScannedAt.ToUniversalTime().ToFileTimeUtc())}";
                    int watched = !Settings.Current.Schedule.IsOff ? Watched().Count : 0;
                    if (watched > 1) tip += $"\nKeeping {watched} scans up to date";
                }
                return tip;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ priority

        const uint PROCESS_MODE_BACKGROUND_BEGIN = 0x00100000, PROCESS_MODE_BACKGROUND_END = 0x00200000;

        /// <summary>Lowers (or restores) the whole process's processor, disk and memory priority.</summary>
        static bool SetBackgroundMode(bool on)
        {
            try { return SetPriorityClass(GetCurrentProcess(), on ? PROCESS_MODE_BACKGROUND_BEGIN : PROCESS_MODE_BACKGROUND_END); }
            catch { return false; }
        }

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr process, uint priority);
    }
}
