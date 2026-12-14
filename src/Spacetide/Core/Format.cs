using System;
using System.Globalization;

namespace Spacetide.Core
{
    public static class Format
    {
        static readonly string[] Units = { "KB", "MB", "GB", "TB", "PB" };

        /// <summary>False (default): 1 GB = 1024^3 bytes, the way Windows shows sizes.  True: 1 GB = 1000^3, the way drive makers count.</summary>
        public static bool DecimalUnits;
        // 0 selects a unit per value, 1 is bytes, 2 is KB, through 6 for PB.
        public static int DisplayUnit;
        public static int DecimalPlaces = -1;
        public static int SizeFormatKey => (DecimalUnits ? 64 : 0) + DisplayUnit * 8 + DecimalPlaces + 1;

        public static string Bytes(long bytes)
        {
            if (DisplayUnit != 0)
            {
                if (DisplayUnit == 1) return bytes.ToString("N0", CultureInfo.CurrentCulture) + " B";
                double value = bytes / Math.Pow(DecimalUnits ? 1000 : 1024, DisplayUnit - 1);
                return value.ToString("N" + (DecimalPlaces < 0 ? 2 : DecimalPlaces), CultureInfo.CurrentCulture) + " " + Units[DisplayUnit - 2];
            }
            if (bytes < 0) return "-" + Bytes(bytes == long.MinValue ? long.MaxValue : -bytes);
            double step = DecimalUnits ? 1000 : 1024;
            if (bytes < step) return bytes.ToString(CultureInfo.CurrentCulture) + " B";
            double v = bytes;
            int i = -1;
            do
            {
                v /= step;
                i++;
            } while (v >= step && i < Units.Length - 1);
            string fmt = DecimalPlaces >= 0 ? "F" + DecimalPlaces : v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00";
            return v.ToString(fmt, CultureInfo.CurrentCulture) + " " + Units[i];
        }

        /// <summary>
        /// What a scan is called on screen.  The app has two ways of reading a drive; people only need to know that
        /// one of them is the fast one, not how either works.
        /// </summary>
        public static string ScanName(string method) =>
            method != null && (method.StartsWith("NTFS MFT", StringComparison.Ordinal) || method == Scanning.FatScanner.Method) ? "Fast scan"
            : method == Scanning.WslScanner.Method ? Scanning.WslScanner.Name   // a Linux distro, listed by itself: neither of the two
            : "Standard scan";

        public static string SignedBytes(long bytes) => bytes > 0 ? "+" + Bytes(bytes) : Bytes(bytes);

        public static string Count(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

        public static string Percent(double fraction)
        {
            if (double.IsNaN(fraction) || double.IsInfinity(fraction)) return "";
            double p = fraction * 100;
            if (p > 0 && p < 0.1) return "<0.1%";
            return p.ToString(p >= 10 ? "0" : "0.0", CultureInfo.CurrentCulture) + "%";
        }

        public static string Duration(TimeSpan t)
        {
            if (t.TotalSeconds < 1) return ((int)t.TotalMilliseconds) + " ms";
            if (t.TotalSeconds < 60) return t.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";
            if (t.TotalMinutes < 60) return $"{(int)t.TotalMinutes} min {t.Seconds} s";
            return $"{(int)t.TotalHours} h {t.Minutes} min";
        }

        public static DateTime FromFileTime(long ft)
        {
            if (ft <= 0) return DateTime.MinValue;
            try { return DateTime.FromFileTimeUtc(ft).ToLocalTime(); }
            catch { return DateTime.MinValue; }
        }

        public static string Date(long fileTime)
        {
            var d = FromFileTime(fileTime);
            return d == DateTime.MinValue ? "" : d.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        }

        public static string Age(long fileTime)
        {
            var d = FromFileTime(fileTime);
            if (d == DateTime.MinValue) return "";
            var span = DateTime.Now - d;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
            if (span.TotalDays < 1) return $"{(int)span.TotalHours} h ago";
            if (span.TotalDays < 2) return "yesterday";
            if (span.TotalDays < 31) return $"{(int)span.TotalDays} days ago";
            if (span.TotalDays < 365) { int m = Math.Max(1, (int)(span.TotalDays / 30.4)); return m == 1 ? "1 month ago" : $"{m} months ago"; }
            double years = span.TotalDays / 365.25;
            return years < 2 ? "1 year ago" : $"{(int)years} years ago";
        }
    }
}
