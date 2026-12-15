using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        void AddScanning(Panel page)
        {
            page.Children.Add(Section("IcBolt", "Scan method and performance",
                Row("How drives are scanned", "Automatic uses Fast scan on supported NTFS, FAT and exFAT drives as administrator. Otherwise it reads folder by folder.",
                    Choice("scanwith", S.ScanWith, v => S.ScanWith = v,
                        (Words.Get("Automatic"), ScanMethod.Auto), (Words.Get("Fast scan"), ScanMethod.Mft), (Words.Get("Standard scan"), ScanMethod.Enumerate))),
                Row("Scan priority", "Lower gives other apps more processor time. Scans may take longer.",
                    Choice("scan-priority", S.ScanPriority, v => S.ScanPriority = v,
                        (Words.Get("Normal"), ScanPriority.Normal), (Words.Get("Lower"), ScanPriority.Low))),
                Row("Folders read at once", WorkersText(),
                    Choice("threads", S.ScanThreads, v => S.ScanThreads = v,
                        (Words.Get("Automatic"), 0), ("4", 4), ("8", 8), ("16", 16), ("32", 32)))));

            page.Children.Add(Section("IcRefresh", "Refreshing results",
                Row("Refresh changed folders", "F5 uses the Windows change journal when available. Press Ctrl+F5 for a full scan.",
                    Toggle(S.JournalRefresh, v => S.JournalRefresh = v)),
                Row("Track changes while SpaceTide is closed",
                    "Start a helper at Windows sign-in to remember changed folders. This helps standard scans refresh after a long break.",
                    Toggle(S.FollowChanges, v =>
                    {
                        string problem = JournalFollower.SetEnabled(v);
                        if (problem == null) S.FollowChanges = v;
                        else { _main.Toast(problem); Dispatcher.BeginInvoke(new Action(Build)); }
                    }))));

            page.Children.Add(Section("IcShield", "Advanced scan options",
                Row("Read duplicates directly from the drive",
                    "Speed up duplicate searches as administrator. SpaceTide still compares files byte for byte before removal.",
                    Toggle(S.DuplicatesFromDrive, v => S.DuplicatesFromDrive = v)),
                Row("Look up permission account names", "Show names in NTFS permission reports. Turn this off to use security IDs without contacting a domain controller.",
                    Toggle(S.ResolvePermissionAccounts, v => S.ResolvePermissionAccounts = v))));
        }

        int _workersShown;

        static int ScanWorkers()
        {
            var t = AppState.I.Tree;
            return t != null && t.ScanThreads > 0 && Format.ScanName(t.ScanMethod) == "Standard scan" ? t.ScanThreads : 0;
        }

        string WorkersText()
        {
            string text = Words.Get("For standard scans, Automatic chooses how many folders to read in parallel on each drive.");
            _workersShown = ScanWorkers();
            if (_workersShown > 0) text += $" The current scan used {_workersShown}.";
            return text;
        }

        /// <summary>Scheduled scans: every so many hours, or at a time of day, on days of the week or of the month.
        /// A change is the schedule's new start: a time chosen today is first due after now.</summary>
        void AddSchedule(Panel page)
        {
            var scheduled = new List<FrameworkElement>();
            void ScheduleChanged(bool rebuild = true)
            {
                S.ScheduleSince = DateTime.Now;
                S.Save();
                BackgroundTasks.Apply();
                if (rebuild) Dispatcher.BeginInvoke(new Action(Build));   // the rows that depend on it, and when the next one is
            }
            var schedule = S.Schedule;
            scheduled.Add(Row("Frequency",
                    "Check for changes while SpaceTide is open or in the tray. A missed check runs once when the app reopens.",
                    Choice("schedule", schedule.Kind, v =>
                    {
                        S.Schedule = new ScanSchedule { Kind = v, Hours = schedule.Hours, Minute = schedule.Minute, Days = schedule.Days, Day = schedule.Day };
                        ScheduleChanged();
                    }, (Words.Get("Off"), ScheduleKind.Off), (Words.Get("Interval"), ScheduleKind.Every), (Words.Get("Daily"), ScheduleKind.Daily), (Words.Get("Weekly"), ScheduleKind.Weekly), (Words.Get("Monthly"), ScheduleKind.Monthly))));
            // the time of day, typed: 02:00, 14.30, 730
            TextBox TimeBox()
            {
                var box = new TextBox { Text = schedule.Time, Width = 86, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = Words.Get("Use local time, for example 14:30. Press Enter to save.") };
                System.Windows.Automation.AutomationProperties.SetName(box, Words.Get("Scan time"));
                void Take()
                {
                    int minute = ScanSchedule.ParseTime(box.Text);
                    if (minute >= 0 && minute != schedule.Minute)
                    {
                        schedule.Minute = minute;
                        ScheduleChanged();
                    }
                    box.Text = schedule.Time;   // as it is kept, or - not a time - what it was
                }
                box.LostFocus += (s, e) => Take();
                box.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Take(); };
                return box;
            }
            WrapPanel Line(params UIElement[] parts)
            {
                var line = new WrapPanel();
                foreach (var p in parts) line.Children.Add(p);
                return line;
            }
            TextBlock Word(string text) => new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 8, right: 8), Foreground = V.Res("Text2") };
            if (schedule.Kind == ScheduleKind.Every)
                scheduled.Add(Row("Time between checks", "The interval starts after each location's last scan or check.",
                    Choice("scheduleevery", schedule.Hours, v =>
                    {
                        schedule.Hours = v;
                        ScheduleChanged(rebuild: false);
                    }, (Words.Get("1 hour"), 1), (Words.Get("6 hours"), 6), (Words.Get("12 hours"), 12), (Words.Get("24 hours"), 24))));
            else if (schedule.Kind == ScheduleKind.Daily)
                scheduled.Add(Row("Scan time", "Use this PC's local time.", TimeBox()));
            else if (schedule.Kind == ScheduleKind.Weekly)
            {
                var days = new WrapPanel();
                for (int i = 0; i < 7; i++)
                {
                    int bit = 1 << i;
                    var day = new CheckBox { Content = ScanSchedule.DayNames[i], IsChecked = (schedule.Days & bit) != 0, Margin = new Thickness(i == 0 ? 0 : 10, 5, 0, 5), VerticalAlignment = VerticalAlignment.Center };
                    day.Click += (s, e) =>
                    {
                        schedule.Days = day.IsChecked == true ? schedule.Days | bit : schedule.Days & ~bit;
                        ScheduleChanged();
                    };
                    days.Children.Add(day);
                }
                days.VerticalAlignment = VerticalAlignment.Center;
                scheduled.Add(Row("Days and time", schedule.Days == 0 ? "Choose at least one day to schedule a scan." : "Run on the selected days at this PC's local time.", Line(days, Line(Word("at"), TimeBox()))));
            }
            else if (schedule.Kind == ScheduleKind.Monthly)
            {
                var dayBox = new TextBox { Text = schedule.Day.ToString(), Width = 66, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = Words.Get("Enter a day from 1 to 31. Press Enter to save.") };
                System.Windows.Automation.AutomationProperties.SetName(dayBox, Words.Get("Day of the month"));
                void TakeDay()
                {
                    if (int.TryParse(dayBox.Text.Trim(), out int d) && d >= 1 && d <= 31 && d != schedule.Day)
                    {
                        schedule.Day = d;
                        ScheduleChanged();
                    }
                    dayBox.Text = schedule.Day.ToString();
                }
                dayBox.LostFocus += (s, e) => TakeDay();
                dayBox.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) TakeDay(); };
                scheduled.Add(Row("Day and time", "In shorter months, use the last day of the month.", Line(Word("Day"), dayBox, Word("at"), TimeBox())));
            }
            if (!schedule.IsOff)
                scheduled.Add(Row("Locations to check",
                    "Check the last scan and saved groups from Overview. “Include all drives” also checks each drive separately.",
                    Choice("scheduleall", S.ScheduleAllDrives, v =>
                    {
                        S.ScheduleAllDrives = v;
                        ScheduleChanged(rebuild: false);
                    }, (Words.Get("Saved locations"), false), (Words.Get("Include all drives"), true))));
            scheduled.Add(Row("System tray and alerts", S.TrayMode
                ? $"Checks can run with the window closed. The low space warning is set to {S.LowSpacePercent}% free."
                : "Closing the window stops scheduled checks. Turn on the system tray to keep checking and get low space warnings.",
                V.Button(Words.Get("Tray settings"), (s, e) => ShowCard("general", "Background work"))));
            page.Children.Add(Section("IcCalendar", "Scan schedule", scheduled));
            if (!_searched && schedule.Kind is ScheduleKind.Daily or ScheduleKind.Weekly or ScheduleKind.Monthly)
            {
                var sample = ScheduleSample(schedule);
                if (sample != null)
                {
                    var heading = V.Text(Words.Get("Upcoming scans in local time"), "H3");
                    heading.Margin = V.Space(top: 18);
                    page.Children.Add(heading);
                    page.Children.Add(sample);
                }
            }
        }
    }
}
