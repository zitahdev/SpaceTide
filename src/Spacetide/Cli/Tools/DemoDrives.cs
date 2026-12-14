using System;
using System.Collections.Generic;
using Spacetide.Core;
using Spacetide.Core.Drives;

namespace Spacetide.Cli
{
    /// <summary>The made-up drives of the Drive health page's pictures - the same three as Overview's made-up PC
    /// (--fake-drives) - with one thing each that the page has advice for: heat and a slower slot, a few worn-out
    /// sectors and a fragmented disk, a USB drive that reports nothing.</summary>
    static class DemoDrives
    {
        public static List<DriveHealth> Make(DateTime now)
        {
            DriveVolume Vol(char l, string label, string fs, long totalGb, long freeGb, DriveKind kind, int? frag, int daysAgo) => new DriveVolume
            {
                Info = new VolumeInfo { Root = l + @":\", Letter = l, Label = label, FileSystem = fs, TotalBytes = totalGb << 30, FreeBytes = freeGb << 30,
                    ClusterSize = fs == "NTFS" ? 4096u : 131072u, SectorSize = 512, Kind = kind, IsReady = true },
                Optimized = daysAgo >= 0 ? now.AddDays(-daysAgo) : (DateTime?)null,
                FragmentedPercent = frag,
            };
            var ssd = new DriveHealth
            {
                Number = 0, Model = "Samsung SSD 980 PRO 500GB", Firmware = "5B2QGXA7", Serial = "demo-1", Bus = "NVMe", Ssd = true, Bytes = 500_107_862_016,
                TempC = 51, TempWarnC = 82, TempCritC = 85, LifeUsedPercent = 7, SparePercent = 100, SpareThresholdPercent = 10,
                PowerOnHours = 9_860, PowerCycles = 1_412, UnsafeShutdowns = 21, MediaErrors = 0, ErrorLogEntries = 0,
                BytesWritten = 41_230_000_000_000, BytesRead = 63_870_000_000_000, MinutesOverWarning = 95, MinutesOverCritical = 0, CriticalWarning = 0,
                LinkGen = 3, LinkWidth = 4, LinkMaxGen = 4, LinkMaxWidth = 4, WriteCache = true, FlushOff = false, Trim = true,
            };
            ssd.Volumes.Add(Vol('C', "Windows", "NTFS", 476, 61, DriveKind.Fixed, 0, 2));
            ssd.Volumes[0].Info.JournalActive = true;
            ssd.Volumes[0].Info.JournalTargetBytes = 32L << 20;
            var hdd = new DriveHealth
            {
                Number = 1, Model = "WDC WD20EZAZ-00GGJB0", Firmware = "80.00A80", Serial = "demo-2", Bus = "SATA", Ssd = false, Rpm = 5400, Bytes = 2_000_398_934_016,
                TempC = 38, TempWarnC = 60, PowerOnHours = 31_450, PowerCycles = 2_208, BytesWritten = 48_100_000_000_000, BytesRead = 112_400_000_000_000,
                Reallocated = 8, Pending = 0, Uncorrectable = 0, ReportedUncorrectable = 0, CrcErrors = 3, FailurePredicted = false,
                LinkGen = 3, LinkMaxGen = 3, WriteCache = true, FlushOff = false, Trim = false,
                Attributes = new[]
                {
                    new SmartAttribute { Id = 5, Current = 200, Worst = 200, Raw = 8 }, new SmartAttribute { Id = 9, Current = 57, Worst = 57, Raw = 31_450 },
                    new SmartAttribute { Id = 194, Current = 112, Worst = 98, Raw = 38 }, new SmartAttribute { Id = 197, Current = 200, Worst = 200, Raw = 0 },
                    new SmartAttribute { Id = 199, Current = 200, Worst = 200, Raw = 3 },
                },
            };
            hdd.Volumes.Add(Vol('D', "Data", "NTFS", 1863, 642, DriveKind.Fixed, 14, 9));
            hdd.Volumes[0].Info.JournalActive = false;
            var usb = new DriveHealth { Number = 2, Model = "Seagate Expansion HDD", Serial = "demo-3", Bus = "USB", Ssd = false, Bytes = 1_000_204_886_016, Removable = false, WriteCache = false };
            usb.Volumes.Add(Vol('E', "Backup", "exFAT", 931, 212, DriveKind.Removable, null, -1));
            var list = new List<DriveHealth> { ssd, hdd, usb };
            foreach (var d in list) d.Judge();
            return list;
        }

        /// <summary>Speed tests of the made-up drives: the SSD twice, a month apart.</summary>
        public static List<SpeedResult> Tests(DateTime now, List<DriveHealth> drives) => new List<SpeedResult>
        {
            new SpeedResult { When = now.AddDays(-34).AddHours(-3), Letter = 'C', DriveKey = drives[0].Key, FileBytes = 1L << 30,
                              SeqRead = 3_512, SeqWrite = 2_987, Rnd32Read = 618, Rnd32Write = 431, Rnd1Read = 69.4, Rnd1Write = 181.2 },
            new SpeedResult { When = now.AddMinutes(-6), Letter = 'C', DriveKey = drives[0].Key, FileBytes = 1L << 30,
                              SeqRead = 3_487, SeqWrite = 2_941, Rnd32Read = 607, Rnd32Write = 425, Rnd1Read = 68.1, Rnd1Write = 179.6 },
            new SpeedResult { When = now.AddDays(-2), Letter = 'D', DriveKey = drives[1].Key, FileBytes = 1L << 30,
                              SeqRead = 182, SeqWrite = 176, Rnd32Read = 1.9, Rnd32Write = 2.4, Rnd1Read = 0.6, Rnd1Write = 1.1 },
        };
    }
}
