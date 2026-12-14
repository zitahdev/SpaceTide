using System;

namespace Spacetide.Core
{
    /// <summary>
    /// The rules of the background checks, kept apart from the window so the tests can check them: when a change is
    /// worth telling the user about.  (When the next check is due is <see cref="ScanSchedule.NextDue"/>.)
    /// </summary>
    public static class BackgroundSchedule
    {
        /// <summary>
        /// What to tell the user after a check, or null: the used space grew by at least
        /// <paramref name="alertBytes"/> (0 = never), or the drive crossed its free space threshold.  Shrinking never alerts.
        /// </summary>
        public static string Alert(string drive, long usedBefore, long usedNow, long totalBytes, long alertBytes, TimeSpan since, int lowSpacePercent = 10)
        {
            if (totalBytes <= 0 || usedBefore <= 0 || usedNow <= 0) return null;
            long grew = usedNow - usedBefore;
            long freeNow = totalBytes - usedNow, freeBefore = totalBytes - usedBefore;
            long threshold = totalBytes / 100 * lowSpacePercent + totalBytes % 100 * lowSpacePercent / 100;
            if (alertBytes > 0 && grew >= alertBytes)
                return $"{drive} grew by {Format.Bytes(grew)} in {Span(since)}. {Format.Bytes(Math.Max(0, freeNow))} is free.";
            if (freeNow < threshold && freeBefore >= threshold && grew > 0)
                return $"{drive} is almost full: {Format.Bytes(Math.Max(0, freeNow))} is free.";
            return null;
        }

        /// <summary>
        /// The same for drives and folders scanned together (a set), which have no one drive to be full: a notification
        /// only when what was scanned grew by the alert size or more.
        /// </summary>
        public static string AlertScanned(string name, long before, long now, long alertBytes, TimeSpan since)
        {
            if (before <= 0 || now <= 0 || alertBytes <= 0 || now - before < alertBytes) return null;
            return $"{name} grew by {Format.Bytes(now - before)} in {Span(since)}.";
        }

        static string Span(TimeSpan s) =>
            s.TotalHours < 1.5 ? $"{Math.Max(1, (int)Math.Round(s.TotalMinutes))} minutes"
            : s.TotalDays < 2 ? $"{(int)Math.Round(s.TotalHours)} hours"
            : $"{(int)Math.Round(s.TotalDays)} days";
    }
}
