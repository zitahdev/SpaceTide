using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI;

namespace Spacetide.Cli
{
    /// <summary>
    /// The background checks without clicking anything: the scheduling and notification rules (part of --fixtures),
    /// a real check of a saved scan with nothing on screen (--test-background), and the notification-area icon
    /// being added and removed again (--test-tray).
    /// </summary>
    static class BackgroundChecks
    {
        /// <summary>The rules: when a check is due, and what is worth a notification.</summary>
        public static void Rules(StringBuilder sb, Action<bool, string> check)
        {
            sb.AppendLine("-- background checks: schedule and notifications --");
            var now = new DateTime(2026, 11, 23, 12, 0, 0);
            ScanSchedule Every(int hours) => new ScanSchedule { Kind = hours > 0 ? ScheduleKind.Every : ScheduleKind.Off, Hours = hours };
            check(Every(0).NextDue(now.AddHours(-1), now) == null, "checks off: never due");
            check(Every(6).NextDue(now.AddHours(-2), now) == now.AddHours(4), "6-hourly, last scan 2 h ago: due in 4 h");
            check(Every(6).NextDue(now.AddHours(-30), now) == now, "6-hourly, PC was off for a day: due now, not 4 checks in a row");
            check(Every(1).NextDue(now.AddHours(5), now) == now.AddHours(1), "a last scan in the future (clock put back) counts as now");
            check(Every(1).NextDue(now.AddMinutes(-59), now) == now.AddMinutes(1), "hourly: due one hour after the last scan, to the minute");

            // a time of day, days of the week, a day of the month ("now" is a Monday, at noon)
            DateTime On(int month, int day, int hour, int minute = 0, int year = 2026) => new DateTime(year, month, day, hour, minute, 0);
            var daily = new ScanSchedule { Kind = ScheduleKind.Daily, Minute = 2 * 60 + 30 };
            check(daily.NextDue(now.AddHours(-1), now) == On(11, 24, 2, 30) && daily.NextDue(On(11, 23, 2, 30).AddSeconds(40), now) == On(11, 24, 2, 30),
                "daily at 02:30: after a scan this morning - at 11:00, or the scheduled one itself - due tomorrow at 02:30");
            check(new ScanSchedule { Kind = ScheduleKind.Daily, Minute = 18 * 60 }.NextDue(now.AddHours(-1), now) == On(11, 23, 18), "daily at 18:00, at noon: due today at 18:00");
            check(daily.NextDue(On(11, 20, 9), now) == now, "daily, the PC off for three days: due now, once - not three times");
            var weekly = new ScanSchedule { Kind = ScheduleKind.Weekly, Days = 1 << 2 | 1 << 6, Minute = 60 };
            check(weekly.NextDue(now, now) == On(11, 25, 1) && weekly.NextDue(On(11, 25, 1).AddSeconds(5), On(11, 25, 9)) == On(11, 29, 1),
                "weekly on Wednesdays and Sundays at 01:00: on a Monday due on Wednesday, and after that one on Sunday");
            check(new ScanSchedule { Kind = ScheduleKind.Weekly, Days = 1, Minute = 9 * 60 }.NextDue(now, now) == On(11, 30, 9), "weekly on Mondays at 09:00, on a Monday at noon: next Monday");
            check(new ScanSchedule { Kind = ScheduleKind.Weekly, Days = 0 }.NextDue(now, now) == null, "a week with no day ticked: never due");
            var monthly = new ScanSchedule { Kind = ScheduleKind.Monthly, Day = 31, Minute = 3 * 60 };
            check(monthly.NextDue(now, now) == On(11, 30, 3) && monthly.NextDue(On(11, 30, 3).AddSeconds(1), On(12, 1, 0)) == On(12, 31, 3),
                "monthly on the 31st at 03:00: in November its last day, the 30th; then the 31st of December");
            check(new ScanSchedule { Kind = ScheduleKind.Monthly, Day = 29, Minute = 0 }.NextDue(On(2, 1, 0, 0, 2027), On(2, 1, 0, 0, 2027)) == On(2, 28, 0, 0, 2027),
                "monthly on the 29th, in a February of 28 days: the 28th");
            // as the settings file keeps it, as it is typed, and in words
            string[] kept = { "off", "every 6", "daily 02:30", "weekly 68 01:00", "monthly 31 03:00" };
            check(kept.All(k => ScanSchedule.Parse(k).ToString() == k) && weekly.ToString() == kept[3] && ScanSchedule.Parse("nonsense").IsOff && ScanSchedule.Parse("every 0").IsOff &&
                  ScanSchedule.Parse("daily 99:99").ToString() == "daily 02:00" && ScanSchedule.Parse(null).IsOff,
                "a schedule is read back from the settings file as it was written (" + string.Join(" / ", kept) + "); a damaged line is off, or the usual time");
            check(ScanSchedule.ParseTime("2:30") == 150 && ScanSchedule.ParseTime("02.30") == 150 && ScanSchedule.ParseTime("0230") == 150 && ScanSchedule.ParseTime("730") == 450 &&
                  ScanSchedule.ParseTime("14") == 840 && ScanSchedule.ParseTime("24:00") < 0 && ScanSchedule.ParseTime("12:60") < 0 && ScanSchedule.ParseTime("soon") < 0 && ScanSchedule.ParseTime("") < 0,
                "a time is taken as typed - 2:30, 02.30, 0230, 730, 14 - and what is not a time is refused");
            check(ScanSchedule.ParseTime("\u0661\u0662\u0663\u0660") < 0 && ScanSchedule.ParseTime("12a") < 0, "a time typed in the digits of another script is refused, not an error");
            check(Every(6).Describe() == "every 6 hours" && daily.Describe() == "every day at 02:30" && weekly.Describe() == "on Wed, Sun at 01:00" && monthly.Describe().StartsWith("on day 31 of each month"),
                "a schedule says itself in words: " + weekly.Describe() + "; " + monthly.Describe());
            long gb = 1L << 30, total = 500 * gb;
            var day = TimeSpan.FromHours(24);
            check(BackgroundSchedule.Alert("C:\\", 400 * gb, 406 * gb, total, 5 * gb, day) != null, "grew 6 GB with a 5 GB limit: notified");
            check(BackgroundSchedule.Alert("C:\\", 400 * gb, 404 * gb, total, 5 * gb, day) == null, "grew 4 GB with a 5 GB limit: quiet");
            check(BackgroundSchedule.Alert("C:\\", 400 * gb, 300 * gb, total, 5 * gb, day) == null, "shrank: never a notification");
            check(BackgroundSchedule.Alert("C:\\", 300 * gb, 360 * gb, total, 0, day) == null, "notifications off: quiet even after 60 GB (while the drive is not nearly full)");
            check(BackgroundSchedule.Alert("C:\\", 448 * gb, 452 * gb, total, 0, day)?.Contains("almost full") == true, "crossing into the last tenth: 'almost full' even with notifications off");
            check(BackgroundSchedule.Alert("C:\\", 452 * gb, 455 * gb, total, 0, day) == null, "already in the last tenth: not said again at every check");
            check(BackgroundSchedule.Alert("C:\\", 0, 455 * gb, total, 5 * gb, day) == null, "no earlier figure (a folder scan): quiet");
            check(BackgroundSchedule.Alert("C:", 399 * gb, 400 * gb, total, 0, day, 20) == null &&
                  BackgroundSchedule.Alert("C:", 400 * gb, 401 * gb, total, 0, day, 20)?.Contains("almost full") == true &&
                  BackgroundSchedule.Alert("C:", 401 * gb, 402 * gb, total, 0, day, 20) == null &&
                  BackgroundSchedule.Alert("C:", 400 * gb, 401 * gb, total, 0, day, 5) == null,
                "a custom free space threshold warns once on crossing, never at equality or while already low");
            string text = BackgroundSchedule.Alert("D:\\", 100 * gb, 112 * gb, total, 5 * gb, TimeSpan.FromHours(6)) ?? "";
            check(text.StartsWith("D:\\ grew by 12.0 GB in 6 hours"), "the notification says the drive, the growth and the time: " + text);

            string name = @"Local\Spacetide.Fixture." + Guid.NewGuid();
            using (var first = SingleInstance.TryClaim(name))
            using (var second = SingleInstance.TryClaim(name))
                check(first != null && second == null, "only the first window or tray start gets the instance");
            using (var next = SingleInstance.TryClaim(name))
                check(next != null, "after the instance exits, the next start can open a window");

            // the drives a scan of "all drives" takes: only local ones are asked about themselves (a network drive
            // whose server is off would hold the window until Windows gives up on it)
            var local = ScanSet.LocalDrives();
            string system = Path.GetPathRoot(Environment.SystemDirectory) ?? "";
            check(local.All(v => v.IsLocal && v.IsReady) && local.Any(v => string.Equals(v.Root, system, StringComparison.OrdinalIgnoreCase)),
                "the local drives are local, and the system drive is among them: " + string.Join(", ", local.Select(v => v.Letter + ":")));
        }

        /// <summary>
        /// A saved scan of <paramref name="folder"/> is made in the scratch data folder, then brought up to date twice
        /// the way the app does it with its window closed.  Reports time and memory, and checks the history and the
        /// saved scan moved on.
        /// </summary>
        public static bool Check(StringBuilder sb, string folder)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPACETIDE_DATA")))
            {
                sb.AppendLine("Set SPACETIDE_DATA to a scratch folder first: this writes a saved scan and history there.");
                return false;
            }
            bool ok = true;
            void Check(bool c, string what)
            {
                sb.AppendLine((c ? "PASS  " : "FAIL  ") + what);
                ok &= c;
            }
            Settings.Disabled = false;
            Snapshots.Enabled = true;
            var first = ScanReport.Scan(folder, ScanMethod.Auto);
            ScanCache.TrySave(first);
            Snapshots.TrySave(first);
            string root = first.RootPath;
            first = null;
            GC.Collect();
            var proc = Process.GetCurrentProcess();
            for (int round = 1; round <= 2; round++)
            {
                Thread.Sleep(1100);   // a different second: the history keeps one scan per second
                if (round == 2) File.WriteAllBytes(Path.Combine(folder, "spacetide-check-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp"), new byte[3 << 20]);
                var before = ScanCache.List().First(i => string.Equals(i.RootPath, root, StringComparison.OrdinalIgnoreCase));
                int snapsBefore = Snapshots.List(root).Count;
                var sw = Stopwatch.StartNew();
                var r = BackgroundTasks.CheckWithoutWindow();
                sw.Stop();
                proc.Refresh();
                var after = ScanCache.List().First(i => string.Equals(i.RootPath, root, StringComparison.OrdinalIgnoreCase));
                int snapsAfter = Snapshots.List(root).Count;
                sb.AppendLine($"round {round}: {r?.How ?? "no result"} in {sw.ElapsedMilliseconds:N0} ms; managed memory after {GC.GetTotalMemory(false) / 1048576.0:N1} MB, " +
                              $"working set {proc.WorkingSet64 / 1048576.0:N0} MB; history {snapsBefore} -> {snapsAfter} scans");
                Check(r != null && string.Equals(r.Root, root, StringComparison.OrdinalIgnoreCase), $"round {round}: the saved scan of {root} was checked");
                Check(after.ScannedAt > before.ScannedAt, $"round {round}: the saved scan is newer afterwards (the next check is due later)");
                Check(snapsAfter == snapsBefore + 1, $"round {round}: one more scan in the growth history");
            }
            foreach (var f in Directory.GetFiles(folder, "spacetide-check-*.tmp")) File.Delete(f);
            return ok;
        }

        /// <summary>Adds the icon, gives it a tooltip and removes it again after a moment (no notification is shown).</summary>
        public static bool Tray(StringBuilder sb)
        {
            try
            {
                using (var t = new TrayIcon())
                {
                    t.SetTip("SpaceTide - test icon, removed in a moment");
                    var until = DateTime.Now.AddMilliseconds(800);
                    while (DateTime.Now < until)
                    {
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
                        Thread.Sleep(50);
                    }
                    sb.AppendLine((t.Added ? "PASS  " : "FAIL  ") + "the notification-area icon was added (and is removed again now)");
                    return t.Added;
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("FAIL  the notification-area icon could not be made: " + ex.Message);
                return false;
            }
        }
    }
}
