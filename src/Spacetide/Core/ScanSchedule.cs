using System;
using System.Globalization;
using System.Linq;

namespace Spacetide.Core
{
    public enum ScheduleKind { Off, Every, Daily, Weekly, Monthly }

    /// <summary>
    /// When scans are made by themselves: so many hours after the last one, every day at a time, on some days of the
    /// week at a time, or on a day of the month at a time.  Only the rule - kept apart from the window and the
    /// clock, so the tests can check it.  The scans run while SpaceTide is open or waits in the notification area;
    /// a time that passed while it was not running (the PC was off) is made up for once, at the next chance.
    /// </summary>
    public sealed class ScanSchedule
    {
        public ScheduleKind Kind;
        /// <summary>Every: so many hours after the last scan.</summary>
        public int Hours = 24;
        /// <summary>Daily, Weekly, Monthly: the time of day, in minutes after midnight (02:00 unless chosen).</summary>
        public int Minute = 2 * 60;
        /// <summary>Weekly: the days, Monday in bit 0 to Sunday in bit 6.</summary>
        public int Days = 1;
        /// <summary>Monthly: the day of the month, 1 to 31; in a shorter month, its last day.</summary>
        public int Day = 1;

        public bool IsOff => Kind == ScheduleKind.Off;

        public static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

        /// <summary>
        /// When the next scan is due after one made at <paramref name="last"/>; null when there is none (off, or a
        /// week with no day ticked).  Never in the past: a time that has passed - the PC was off or asleep - is due
        /// now, once, not once for every time missed.  A last scan "in the future" (the clock was put back) counts
        /// as now.
        /// </summary>
        public DateTime? NextDue(DateTime last, DateTime now)
        {
            if (last > now) last = now;
            DateTime due;
            switch (Kind)
            {
                case ScheduleKind.Every:
                    if (Hours <= 0) return null;
                    due = last.AddHours(Hours);
                    break;
                case ScheduleKind.Daily:
                    due = At(last.Date);
                    if (due <= last) due = At(last.Date.AddDays(1));
                    break;
                case ScheduleKind.Weekly:
                    if ((Days & 0x7F) == 0) return null;
                    due = DateTime.MaxValue;
                    for (int i = 0; i <= 7 && due == DateTime.MaxValue; i++)
                    {
                        var day = last.Date.AddDays(i);
                        if (OnDay(day) && At(day) > last) due = At(day);
                    }
                    break;
                case ScheduleKind.Monthly:
                    var month = new DateTime(last.Year, last.Month, 1);
                    due = InMonth(month);
                    if (due <= last) due = InMonth(month.AddMonths(1));
                    break;
                default:
                    return null;
            }
            return due < now ? now : due;
        }

        DateTime At(DateTime day) => day.AddMinutes(Minute);

        /// <summary>Whether the week's schedule has this day (.NET counts the days from Sunday, the schedule from Monday).</summary>
        bool OnDay(DateTime day) => (Days >> (((int)day.DayOfWeek + 6) % 7) & 1) != 0;

        DateTime InMonth(DateTime first) => At(first.AddDays(Math.Min(Math.Max(1, Day), DateTime.DaysInMonth(first.Year, first.Month)) - 1));

        public string Time => (Minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (Minute % 60).ToString("00", CultureInfo.InvariantCulture);

        /// <summary>A time as typed - 2:30, 02.30, 0230, 14 - in minutes after midnight; -1 when it is not a time.</summary>
        public static int ParseTime(string text)
        {
            string t = (text ?? "").Trim().Replace('.', ':').Replace(' ', ':');
            int h, m = 0;
            string[] parts = t.Split(':');
            if (parts.Length == 2)
            {
                if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out h) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m)) return -1;
            }
            else if (parts.Length == 1 && t.Length >= 3 && t.Length <= 4)
            {
                // (digits of other scripts are digits to char.IsDigit and not to int.Parse, which then failed)
                if (!int.TryParse(t.Substring(0, t.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out h) ||
                    !int.TryParse(t.Substring(t.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out m)) return -1;
            }
            else if (parts.Length != 1 || !int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out h)) return -1;
            return h >= 0 && h <= 23 && m >= 0 && m <= 59 ? h * 60 + m : -1;
        }

        /// <summary>The schedule in words, as the end of "Scans are made ...".</summary>
        public string Describe()
        {
            switch (Kind)
            {
                case ScheduleKind.Every: return Hours == 1 ? "every hour" : Hours == 24 ? "every day" : "every " + Hours + " hours";
                case ScheduleKind.Daily: return "every day at " + Time;
                case ScheduleKind.Weekly:
                    var days = Enumerable.Range(0, 7).Where(i => (Days >> i & 1) != 0).Select(i => DayNames[i]).ToList();
                    return days.Count == 0 ? "on no day yet (choose a day)" : days.Count == 7 ? "every day at " + Time : "on " + string.Join(", ", days) + " at " + Time;
                case ScheduleKind.Monthly: return (Day >= 29 ? "on day " + Day + " of each month (or its last day)" : "on day " + Day + " of each month") + " at " + Time;
                default: return "never";
            }
        }

        /// <summary>As the settings file keeps it: "off", "every 6", "daily 02:00", "weekly 21 02:00" (the days as a
        /// number, Monday = 1 ... Sunday = 64, added up), "monthly 15 02:00".</summary>
        public override string ToString()
        {
            switch (Kind)
            {
                case ScheduleKind.Every: return "every " + Hours.ToString(CultureInfo.InvariantCulture);
                case ScheduleKind.Daily: return "daily " + Time;
                case ScheduleKind.Weekly: return "weekly " + (Days & 0x7F).ToString(CultureInfo.InvariantCulture) + " " + Time;
                case ScheduleKind.Monthly: return "monthly " + Day.ToString(CultureInfo.InvariantCulture) + " " + Time;
                default: return "off";
            }
        }

        /// <summary>Reads what <see cref="ToString"/> wrote; anything else - a damaged line - is "off".</summary>
        public static ScanSchedule Parse(string text)
        {
            var s = new ScanSchedule();
            string[] p = (text ?? "").Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) return s;
            int Number(int at, int min, int max, int otherwise) =>
                p.Length > at && int.TryParse(p[at], NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v >= min && v <= max ? v : otherwise;
            int TimeAt(int at) => p.Length > at && ParseTime(p[at]) >= 0 ? ParseTime(p[at]) : 2 * 60;
            switch (p[0].ToLowerInvariant())
            {
                case "every":
                    s.Hours = Number(1, 1, 24 * 31, 0);
                    s.Kind = s.Hours > 0 ? ScheduleKind.Every : ScheduleKind.Off;
                    if (s.Hours == 0) s.Hours = 24;
                    break;
                case "daily":
                    s.Kind = ScheduleKind.Daily;
                    s.Minute = TimeAt(1);
                    break;
                case "weekly":
                    s.Kind = ScheduleKind.Weekly;
                    s.Days = Number(1, 0, 127, 1);
                    s.Minute = TimeAt(2);
                    break;
                case "monthly":
                    s.Kind = ScheduleKind.Monthly;
                    s.Day = Number(1, 1, 31, 1);
                    s.Minute = TimeAt(2);
                    break;
            }
            return s;
        }
    }
}
