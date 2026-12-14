using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Drives;

namespace Spacetide.Cli
{
    /// <summary>
    /// Drive health without a drive: an NVMe health log, ATA SMART data, IDENTIFY data and device statistics written
    /// out here byte by byte as the specifications lay them out, read back, judged, and turned into advice; the speed
    /// history's file; and one short real speed test in the fixtures' own folder.  That real drives answer the way these
    /// bytes are written is seen with --drives on a PC (and was, on NVMe and SATA drives, when this was written).
    /// </summary>
    static class DriveFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- Drive health: readings made up byte by byte, verdicts, advice, the speed test --");
            Nvme(check);
            Ata(check);
            Advice(check);
            Eject(check);
            History(dir, check);
            Speed(dir, check);
            ThisPc(sb, check);
        }

        static void Eject(Action<bool, string> check)
        {
            var external = new Dictionary<int, string> { [1] = "usb" };
            var windows = new List<int> { 0 };
            var disk = new List<int> { 1 };
            bool Offered(DriveKind kind, out string id) => DriveReader.Ejectable(kind, disk, windows, external, out id);
            check(Offered(DriveKind.Fixed, out string usb) && usb == "usb", "Windows can eject a USB disk that reports fixed media");
            disk[0] = 2;
            check(Offered(DriveKind.Removable, out string reader) && reader == null && !Offered(DriveKind.Fixed, out _),
                "a built-in reader ejects its card and an internal fixed disk has no Eject action");
            disk.Add(1);
            check(!Offered(DriveKind.Removable, out _), "a volume spanning devices cannot eject either disk");
            disk.RemoveAt(0);
            external[0] = "usb";
            check(!Offered(DriveKind.Fixed, out _) && !DriveReader.Ejectable(DriveKind.Removable, windows, windows, external, out _),
                "Windows and other volumes on its device cannot be ejected");
            var target = new DriveReader.EjectTarget("volume1", "usb1", 1);
            check(target.Matches(new DriveReader.EjectTarget("VOLUME1", "USB1", 1)) && !target.Matches(null) &&
                !target.Matches(new DriveReader.EjectTarget("volume2", "usb1", 1)) && !target.Matches(new DriveReader.EjectTarget("volume1", "usb2", 1)),
                "eject requires the same volume and device after confirmation, including when a letter is reused");
            var card = new DriveReader.EjectTarget("partition1", null, 2);
            check(card.SameDevice(new DriveReader.EjectTarget("partition2", null, 2)) &&
                !card.SameDevice(new DriveReader.EjectTarget("partition3", null, 3)),
                "eject groups the partitions of a memory card separately from a second reader");
        }

        static void Put16(byte[] b, int at, int v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }
        static void Put32(byte[] b, int at, uint v) => BitConverter.GetBytes(v).CopyTo(b, at);
        static void Put64(byte[] b, int at, long v) => BitConverter.GetBytes(v).CopyTo(b, at);

        static byte[] NvmeLog(int warning = 0, int kelvin = 330, int spare = 100, int threshold = 10, int used = 3, long media = 0)
        {
            var log = new byte[512];
            log[0] = (byte)warning;
            Put16(log, 1, kelvin);
            log[3] = (byte)spare;
            log[4] = (byte)threshold;
            log[5] = (byte)used;
            Put64(log, 32, 1_000_000);       // data units read: thousands of 512-byte sectors
            Put64(log, 48, 2_000_000);
            Put64(log, 112, 765);
            Put64(log, 128, 12_675);
            Put64(log, 144, 30);
            Put64(log, 160, media);
            Put64(log, 176, 2);
            Put32(log, 192, 1226);
            Put32(log, 196, 413);
            return log;
        }

        static DriveHealth Nvme(byte[] log)
        {
            var d = new DriveHealth { Bus = "NVMe", Ssd = true, Serial = "x" };
            DriveParse.NvmeHealth(log, d);
            d.Judge();
            return d;
        }

        static void Nvme(Action<bool, string> check)
        {
            var d = Nvme(NvmeLog());
            check(d.CriticalWarning == 0 && d.TempC == 57 && d.SparePercent == 100 && d.SpareThresholdPercent == 10 && d.LifeUsedPercent == 3 &&
                  d.BytesRead == 512_000_000_000 && d.BytesWritten == 1_024_000_000_000 && d.PowerCycles == 765 && d.PowerOnHours == 12_675 &&
                  d.UnsafeShutdowns == 30 && d.MediaErrors == 0 && d.ErrorLogEntries == 2 && d.MinutesOverWarning == 1226 && d.MinutesOverCritical == 413,
                  $"an NVMe health log is read field by field ({d.TempC} °C, {d.LifeUsedPercent}% used, {DriveHealth.MakerBytes(d.BytesWritten ?? 0)} written, {d.PowerOnHours} hours)");
            check(d.Verdict == HealthVerdict.Good && d.Reasons.Count == 0 && d.VerdictText == "Good", "a drive with nothing wrong in its log is judged good, with no reasons");
            var spare = Nvme(NvmeLog(spare: 4));
            var unreliable = Nvme(NvmeLog(warning: 0x04));
            var readOnly = Nvme(NvmeLog(warning: 0x08));
            check(spare.Verdict == HealthVerdict.Bad && spare.ReasonText.Contains("4%") && unreliable.Verdict == HealthVerdict.Bad && readOnly.Verdict == HealthVerdict.Bad &&
                  readOnly.ReasonText.Contains("read-only"),
                  "spare room below its limit, \"no longer reliable\" and read-only are each told as \"back it up now\" (" + spare.ReasonText + ")");
            var worn = Nvme(NvmeLog(used: 95));
            var errors = Nvme(NvmeLog(media: 3));
            var hot = Nvme(NvmeLog(warning: 0x02));
            check(worn.Verdict == HealthVerdict.Watch && errors.Verdict == HealthVerdict.Watch && errors.ReasonText.Contains("3 times") && hot.Verdict == HealthVerdict.Watch,
                  "95% of its life used, data errors and its own heat warning are each told as \"keep an eye on it\"");
            var none = new DriveHealth { Bus = "USB" };
            none.Judge();
            check(none.Verdict == HealthVerdict.Unknown && none.VerdictText == "Not reported" && !none.HasHealth, "a drive that reports nothing is said not to - never called good");
            var cold = Nvme(NvmeLog(kelvin: 0));
            check(cold.TempC == null, "a temperature of 0 kelvin (not reported) is no temperature, not -273 °C");
            var mixed = Nvme(NvmeLog(spare: 4, used: 95));
            check(mixed.Verdict == HealthVerdict.Bad && mixed.Reasons.Count == 2, "the worst reason decides, and every reason is said");
        }

        static byte[] Smart(params (byte Id, byte Current, long Raw)[] attrs)
        {
            var b = new byte[512];
            Put16(b, 0, 0x10);
            for (int i = 0; i < attrs.Length; i++)
            {
                int at = 2 + i * 12;
                b[at] = attrs[i].Id;
                b[at + 3] = attrs[i].Current;
                b[at + 4] = attrs[i].Current;
                for (int k = 0; k < 6; k++) b[at + 5 + k] = (byte)(attrs[i].Raw >> (8 * k));
            }
            return b;
        }

        static byte[] Identify(int caps, int now, int rate, string firmware = "01.01H01")
        {
            var id = new byte[512];
            for (int i = 0; i < 8; i++) id[23 * 2 + (i ^ 1)] = (byte)(i < firmware.Length ? firmware[i] : ' ');   // byte-swapped words
            Put16(id, 76 * 2, caps);
            Put16(id, 77 * 2, now);
            Put16(id, 217 * 2, rate);
            return id;
        }

        static void Ata(Action<bool, string> check)
        {
            // a hard disk: as a real 7200 rpm SATA disk answered, with a few numbers changed to see them read
            var hdd = new DriveHealth { Bus = "SATA", Serial = "y" };
            DriveParse.AtaIdentify(Identify(0x970E, 0x0076, 7200), hdd);
            var stats = new byte[512];
            long Valid(long v) => v | 3L << 62;
            Put64(stats, 8, Valid(765));
            Put64(stats, 16, Valid(12_751));
            Put64(stats, 24, Valid(30_508_000_479));
            Put64(stats, 40, 1L << 63 | 99);      // supported, but not valid now: left alone
            DriveParse.AtaDeviceStatistics(stats, hdd);
            DriveParse.AtaAttributes(Smart((1, 100, 0), (5, 100, 8), (9, 100, 99_999), (12, 100, 999), (194, 63, 0x0033_0025_0021), (197, 100, 0), (198, 100, 0), (199, 100, 3)), hdd);
            hdd.FailurePredicted = false;
            hdd.Judge();
            check(hdd.Ssd == false && hdd.Rpm == 7200 && hdd.Firmware == "01.01H01" && hdd.LinkGen == 3 && hdd.LinkMaxGen == 3 && !hdd.LinkSlower && hdd.Link == "SATA 6 Gb/s" &&
                  hdd.Kind == "Hard disk, 7200 rpm",
                  $"ATA IDENTIFY gives the firmware, the SATA link ({hdd.Link}) and the rotation rate ({hdd.Kind})");
            check(hdd.PowerOnHours == 12_751 && hdd.PowerCycles == 765 && hdd.BytesWritten == 30_508_000_479L * 512 && hdd.BytesRead == null,
                  "device statistics give hours, starts and data written; an entry not marked valid is left out; they win over the SMART attributes' own counts");
            check(hdd.TempC == 33 && hdd.Reallocated == 8 && hdd.Pending == 0 && hdd.Uncorrectable == 0 && hdd.CrcErrors == 3 && hdd.Attributes.Length == 8,
                  $"SMART attributes: the temperature from its lowest byte ({hdd.TempC} °C, not the lowest and highest kept above it), replaced sectors, cable errors");
            check(hdd.Verdict == HealthVerdict.Watch && hdd.ReasonText == "8 worn-out sectors were replaced by spares.", "replaced sectors are \"keep an eye on it\": " + hdd.ReasonText);
            var failing = new DriveHealth { Bus = "SATA" };
            DriveParse.AtaAttributes(Smart((5, 100, 0)), failing);
            failing.FailurePredicted = true;
            failing.Judge();
            check(failing.Verdict == HealthVerdict.Bad, "a drive that predicts its own failure is \"back it up now\"");

            // a SATA SSD on a slower port: its life from the attribute that counts down, the best known one first
            var ssd = new DriveHealth { Bus = "SATA" };
            DriveParse.AtaIdentify(Identify(0x000E, 0x0004, 1), ssd);
            DriveParse.AtaAttributes(Smart((177, 90, 12), (231, 87, 0), (9, 100, 400)), ssd);
            ssd.Judge();
            check(ssd.Ssd == true && ssd.LifeUsedPercent == 13 && ssd.PowerOnHours == 400 && ssd.LinkGen == 2 && ssd.LinkMaxGen == 3 && ssd.LinkSlower && ssd.Kind == "SATA SSD",
                  $"a SATA SSD: rotation rate 1, life used from attribute 231 before 177 ({ssd.LifeUsedPercent}%), and a 3 Gb/s link below the 6 it can do");

            var t = new byte[40];
            Put32(t, 0, 1);
            Put32(t, 4, 40);
            Put16(t, 8, 89);
            Put16(t, 10, 87);
            Put16(t, 12, 1);
            Put16(t, 24 + 2, 60);
            var withTemp = new DriveHealth();
            DriveParse.Temperature(t, 40, withTemp);
            var noCritical = new DriveHealth();
            Put16(t, 8, -32768);
            DriveParse.Temperature(t, 40, noCritical);
            check(withTemp.TempC == 60 && withTemp.TempWarnC == 87 && withTemp.TempCritC == 89 && withTemp.WarnAt == 87 && noCritical.TempCritC == null,
                  "Windows' temperature property: the sensor's reading and the warning and critical temperatures, -32768 being none");
            check(new DriveHealth { Ssd = false }.WarnAt == 55 && new DriveHealth { Ssd = true }.WarnAt == 70, "without its own warning temperature a drive is judged by a usual one for its kind");

            var st = new byte[16];
            Put16(st, 0, 2026); Put16(st, 2, 12); Put16(st, 6, 1); Put16(st, 8, 13); Put16(st, 10, 5);
            var bad = (byte[])st.Clone();
            Put16(bad, 2, 13);
            check(DriveParse.OptimizeTime(st) == new DateTime(2026, 12, 1, 13, 5, 0) && DriveParse.OptimizeTime(bad) == null && DriveParse.OptimizeTime(null) == null,
                  "the time Optimize Drives keeps of its last run is read, and a date that cannot be is none");
            check(DriveHealth.Hours(12_751) == "1 year 166 days" && DriveHealth.Hours(30) == "30 hours" && DriveHealth.Hours(24 * 365) == "1 year" &&
                  DriveHealth.MakerBytes(77_470_000_000_000) == 77.5.ToString("0.0") + " TB",
                  "hours read as years and days, and bytes as drive makers count them");
        }

        static DriveVolume Vol(char l, long totalGb, long freeGb, int? frag = 0, int daysAgo = 1) => new DriveVolume
        {
            Info = new VolumeInfo { Root = l + @":\", Letter = l, FileSystem = "NTFS", TotalBytes = totalGb << 30, FreeBytes = freeGb << 30, Kind = DriveKind.Fixed, IsReady = true },
            Optimized = DateTime.Now.AddDays(-daysAgo),
            FragmentedPercent = frag,
        };

        static void Advice(Action<bool, string> check)
        {
            var fine = Nvme(NvmeLog());
            fine.MinutesOverWarning = 0;
            fine.MinutesOverCritical = 0;
            fine.LinkGen = fine.LinkMaxGen = 4; fine.LinkWidth = fine.LinkMaxWidth = 4;
            fine.Trim = true;
            fine.WriteCache = true;
            fine.Volumes.Add(Vol('C', 1000, 400));
            check(DriveAdvice.For(fine, null, null, true).Count == 0, "a healthy, cool, roomy drive in the right slot has no advice");

            var volume = fine.Volumes[0];
            var info = volume.Info;
            check(volume.ChangeTracking == "Unknown" && !UI.TrackingSetup.Offered(info, false), "unknown journal status offers no setup");
            info.JournalActive = true;
            info.JournalTargetBytes = 96L << 20;
            check(volume.ChangeTracking.Contains(Format.Bytes(96L << 20)) && UI.TrackingSetup.Offered(info, false) && !UI.TrackingSetup.Offered(info, true),
                  "an existing journal shows its own target and only offers setup when faster rescans are off in SpaceTide");
            info.JournalActive = false;
            check(volume.ChangeTracking == "Off" && UI.TrackingSetup.Offered(info, true), "a local NTFS drive can enable its missing journal");
            info.FileSystem = "exFAT";
            check(!UI.TrackingSetup.Offered(info, false) && !DriveAdvice.For(fine, windowsSendsTrim: false).Any(x => x.Text.Contains("TRIM")),
                  "exFAT volumes offer neither NTFS setup nor advice about the NTFS TRIM setting");

            var hot = Nvme(NvmeLog());     // 1226 minutes above its warning temperature, 413 above critical
            hot.TempC = 84;
            hot.TempWarnC = 82;
            var a = DriveAdvice.For(hot);
            check(a.Count == 2 && a.All(x => x.Level == AdviceLevel.Watch) && a.Any(x => x.Text.Contains("84 °C")) && a.Any(x => x.Text.Contains("20 hours") && x.Text.Contains("6 hours")),
                  "heat: hot right now, and the hours spent above its warning and critical temperatures (" + string.Join(" / ", a.Select(x => x.Text.Substring(0, 30))) + "...)");

            var slot = Nvme(NvmeLog());
            slot.MinutesOverWarning = slot.MinutesOverCritical = 0;
            slot.LinkGen = 3; slot.LinkWidth = 4; slot.LinkMaxGen = 4; slot.LinkMaxWidth = 4;
            var s = DriveAdvice.For(slot, new SpeedResult { SeqRead = 1000, When = DateTime.Now }, new SpeedResult { SeqRead = 3400, When = DateTime.Now.AddDays(-9) });
            check(slot.LinkMBps == 3940 && s.Any(x => x.Text.Contains("PCIe 3.0 ×4") && x.Text.Contains("2 times as fast")) &&
                  s.Any(x => x.Text.Contains(1000.ToString("N0") + " MB/s") && x.Text.Contains(3940.ToString("N0"))) && s.Any(x => x.Text.Contains("slower than when tested")),
                  "an NVMe SSD in a slower slot; a speed test far below its connection; and slower than its last test - each said");

            var full = Nvme(NvmeLog());
            full.MinutesOverWarning = full.MinutesOverCritical = 0;
            full.Trim = true;
            full.Volumes.Add(Vol('C', 1000, 40));
            var trimOff = DriveAdvice.For(full, null, null, false);
            check(trimOff.Any(x => x.Action == AdviceAction.Cleanup && x.Letter == 'C' && x.Level == AdviceLevel.Watch) && trimOff.Any(x => x.Text.Contains("fsutil behavior set DisableDeleteNotify 0")),
                  "a nearly full SSD is told to make room (Cleanup), and TRIM switched off in Windows is said with how to turn it on");

            var disk = new DriveHealth { Bus = "SATA", Ssd = false, PowerOnHours = 50_000, WriteCache = false, CrcErrors = 5, FailurePredicted = false, Attributes = new SmartAttribute[0] };
            disk.Volumes.Add(Vol('D', 2000, 1000, frag: 14));
            disk.Volumes.Add(Vol('G', 2000, 1000, frag: 0, daysAgo: 90));
            disk.Judge();
            var d = DriveAdvice.For(disk);
            check(d.Any(x => x.Action == AdviceAction.Optimize && x.Letter == 'D' && x.Text.Contains("14%")) && d.Any(x => x.Action == AdviceAction.Optimize && x.Letter == 'G' && x.Text.Contains("90 days")) &&
                  d.Any(x => x.Action == AdviceAction.DeviceManager) && d.Any(x => x.Text.Contains("cable")) && d.Any(x => x.Text.Contains("five years")),
                  "a hard disk: fragmented, not optimized for 90 days, write caching off, cable errors, and its age - each with what to open");

            var dying = Nvme(NvmeLog(warning: 0x04));
            dying.TempC = 90;
            var first = DriveAdvice.For(dying).FirstOrDefault();
            check(first != null && first.Level == AdviceLevel.Urgent && first.Action == AdviceAction.Backup, "a failing drive's first advice is to back it up now");

            var usb = new DriveHealth { Bus = "USB", Ssd = false, WriteCache = false };
            var u = DriveAdvice.For(usb, new SpeedResult { SeqRead = 35, When = DateTime.Now });
            check(u.Count == 1 && u[0].Text.Contains("USB 3"), "a USB drive is not told to turn write caching on (that is how Windows keeps it safe to pull out), and USB 2.0 speed is said");
        }

        static void History(string dir, Action<bool, string> check)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "speed-tests.txt");
            var r = new SpeedResult { When = new DateTime(2026, 12, 1, 13, 50, 17), Letter = 'F', DriveKey = "Samsung SSD 990 PRO#1a2b3c4d", FileBytes = 1L << 30,
                                      SeqRead = 6991.2, SeqWrite = 6819.4, Rnd32Read = 726.1, Rnd32Write = 499.0, Rnd1Read = 71.1, Rnd1Write = 194.7 };
            var back = SpeedHistory.Parse(SpeedHistory.Line(r));
            check(back != null && back.When == r.When && back.Letter == 'F' && back.DriveKey == r.DriveKey && back.FileBytes == r.FileBytes && back.SeqRead == 6991.2 && back.Rnd1Write == 194.7,
                  "a speed test is written as a line and read back the same");
            for (int i = 0; i < 15; i++)
            {
                var x = SpeedHistory.Parse(SpeedHistory.Line(r));
                x.When = r.When.AddDays(i);
                SpeedHistory.Add(x, file);
            }
            var other = SpeedHistory.Parse(SpeedHistory.Line(r));
            other.DriveKey = "another#00000000";
            SpeedHistory.Add(other, file);
            File.AppendAllText(file, "not a test\r\n2026-12-01T13:50:17\tbroken\r\n");
            var all = SpeedHistory.Load(file);
            var mine = SpeedHistory.Of(r.DriveKey, all);
            check(all.Count == 13 && mine.Count == 12 && mine[0].When == r.When.AddDays(14) && SpeedHistory.Of("another#00000000", all).Count == 1,
                  $"the last 12 tests of each drive are kept, the latest first, and lines that are not tests are passed over ({all.Count} read)");
            check(SpeedTest.SizeFor(100L << 30) == 1L << 30 && SpeedTest.SizeFor(2L << 30) == 192L << 20 && SpeedTest.SizeFor(500L << 20) == 0,
                  "the test file is 1 GB, a tenth of the free space where that is less (in steps of 64 MB), and no test where not even 64 MB fits");
        }

        static void Speed(string dir, Action<bool, string> check)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "speed test.tmp");
            int steps = 0;
            var r = SpeedTest.Run(file, 64L << 20, 0.15, (i, what) => steps++, CancellationToken.None);
            check(r.Error == null && steps == 7 && r.SeqRead > 0 && r.SeqWrite > 0 && r.Rnd32Read > 0 && r.Rnd32Write > 0 && r.Rnd1Read > 0 && r.Rnd1Write > 0 && !File.Exists(file),
                  r.Error == null ? $"a short speed test runs all seven steps and removes its file ({r.SeqRead:N0} / {r.SeqWrite:N0} MB/s large, {r.Rnd1Read:N1} / {r.Rnd1Write:N1} MB/s small one at a time)"
                                  : "a short speed test: " + r.Error);
            using (var cts = new CancellationTokenSource())
            {
                var stopped = SpeedTest.Run(file, 64L << 20, 5, (i, what) => { if (i == 2) cts.Cancel(); }, cts.Token);
                check(stopped.Error == "Stopped" && !File.Exists(file), "a speed test stopped halfway says so, and its file is gone");
            }
            var none = SpeedTest.Run(Path.Combine(dir, "no such folder", "x.tmp"), 64L << 20, 0.1, null, CancellationToken.None);
            check(none.Error != null && none.Error.StartsWith("The test file could not be made"), "where the test file cannot be made, that is said: " + none.Error);
        }

        static void ThisPc(StringBuilder sb, Action<bool, string> check)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var drives = DriveReader.ReadAll();
            sw.Stop();
            char system = char.ToUpperInvariant(Environment.GetFolderPath(Environment.SpecialFolder.Windows)[0]);
            bool found = drives.Any(d => d.Volumes.Any(v => v.Info.Letter == system));
            check(drives.Count > 0 && found, $"this PC's drives are read without administrator rights: {drives.Count} in {sw.ElapsedMilliseconds:N0} ms, " +
                                             $"{drives.Count(d => d.HasHealth)} reporting their health, the system drive {system}: on one of them");
            var demo = DemoDrives.Make(DateTime.Now);
            check(demo.Select(d => d.Verdict).SequenceEqual(new[] { HealthVerdict.Good, HealthVerdict.Watch, HealthVerdict.Unknown }),
                  "the screenshots' made-up drives are judged as the pictures mean them: good, keep an eye on it, not reported");
        }
    }
}
