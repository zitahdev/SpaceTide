using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Spacetide.Core.Drives
{
    /// <summary>
    /// The speed tests run on this PC, so a drive's result can be set beside its last one: speed-tests.txt in the
    /// data folder, one test a line (tab-separated: when, the drive's key, the letter, the file size, then the six
    /// speeds in MB/s).  The last 12 of each drive are kept.
    /// </summary>
    public static class SpeedHistory
    {
        const int KeepPerDrive = 12;

        /// <summary>Test and screenshot runs leave the real history alone.</summary>
        public static bool Disabled;

        static string FilePath => AppData.Sub("speed-tests.txt");

        public static List<SpeedResult> Load(string file = null)
        {
            var list = new List<SpeedResult>();
            try
            {
                string path = file ?? FilePath;
                if (!File.Exists(path)) return list;
                foreach (string line in File.ReadAllLines(path))
                    if (Parse(line) is SpeedResult r) list.Add(r);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return list;
        }

        /// <summary>The tests of one drive, the latest first.</summary>
        public static List<SpeedResult> Of(string driveKey, List<SpeedResult> all = null) =>
            (all ?? Load()).Where(r => r.DriveKey == driveKey).OrderByDescending(r => r.When).ToList();

        public static void Add(SpeedResult r, string file = null)
        {
            if (Disabled && file == null || r.Error != null) return;
            try
            {
                // nothing of SpaceTide's own goes on a drive while its deleted files are looked for (AppData.HoldWrites)
                if (file == null && AppData.WritesHeld) return;
                string path = file ?? FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var all = Load(path);
                all.Add(r);
                var kept = all.GroupBy(x => x.DriveKey).SelectMany(g => g.OrderByDescending(x => x.When).Take(KeepPerDrive)).OrderBy(x => x.When);
                // a whole new file, then put in place of the old one: a crash or a full disk while saving leaves the
                // earlier tests, never a cut-short file
                string tmp = path + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(string.Concat(kept.Select(x => Line(x) + Environment.NewLine)));
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                Snapshots.ReplaceWith(tmp, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <summary>Forgets every test (Settings, "Stored on this PC").</summary>
        public static void Clear()
        {
            if (Disabled) return;
            try { File.Delete(FilePath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static string Line(SpeedResult r) => string.Join("\t", r.When.ToString("yyyy-MM-ddTHH:mm:ss", Inv), r.DriveKey.Replace('\t', ' '),
            r.Letter.ToString(), r.FileBytes.ToString(Inv), F(r.SeqRead), F(r.SeqWrite), F(r.Rnd32Read), F(r.Rnd32Write), F(r.Rnd1Read), F(r.Rnd1Write));

        static string F(double v) => v.ToString("0.0", Inv);

        internal static SpeedResult Parse(string line)
        {
            var p = line.Split('\t');
            if (p.Length < 10 || !DateTime.TryParseExact(p[0], "yyyy-MM-ddTHH:mm:ss", Inv, DateTimeStyles.None, out var when) || p[2].Length != 1 ||
                !long.TryParse(p[3], NumberStyles.Integer, Inv, out long size)) return null;
            var v = new double[6];
            for (int i = 0; i < 6; i++)
                if (!double.TryParse(p[4 + i], NumberStyles.Float, Inv, out v[i]) || v[i] < 0) return null;
            return new SpeedResult
            {
                When = when, DriveKey = p[1], Letter = p[2][0], FileBytes = size,
                SeqRead = v[0], SeqWrite = v[1], Rnd32Read = v[2], Rnd32Write = v[3], Rnd1Read = v[4], Rnd1Write = v[5],
            };
        }
    }
}
