using System;
using System.Collections.Generic;

namespace Spacetide.Core.Drives
{
    /// <summary>What the readings of a drive add up to: nothing to do, keep an eye on it, or back it up now.</summary>
    public enum HealthVerdict { Unknown, Good, Watch, Bad }

    /// <summary>A volume on a drive, with what Windows' "Optimize Drives" last found there.</summary>
    public sealed class DriveVolume
    {
        public VolumeInfo Info;
        /// <summary>When Windows last optimized it (defragmented a hard disk, trimmed an SSD); null: not known.</summary>
        public DateTime? Optimized;
        /// <summary>How fragmented its last optimization found it, in percent; null: not known.</summary>
        public int? FragmentedPercent;

        internal string ChangeTracking => Info.JournalActive == true
            ? (Info.JournalTargetBytes > 0 ? $"On ({Format.Bytes(Info.JournalTargetBytes)} target)" : "On")
            : Info.JournalActive == false ? "Off" : "Unknown";
    }

    /// <summary>One ATA SMART attribute as the drive reports it.</summary>
    public struct SmartAttribute
    {
        public byte Id, Current, Worst;
        public long Raw;
    }

    /// <summary>
    /// One physical drive: what it is, how it is connected, and the health it reports about itself - an NVMe SSD's
    /// health log, a SATA drive's SMART attributes, the temperature Windows reads.  Every reading is null where the
    /// drive did not give it (a USB stick, a memory card, a drive behind a RAID controller).  Read by
    /// <see cref="DriveReader"/>, judged by <see cref="Judge"/>.
    /// </summary>
    public sealed class DriveHealth
    {
        public int Number;                      // \\.\PhysicalDriveN
        public string Model = "", Firmware = "", Serial = "";
        public string Bus = "";                 // NVMe, SATA, USB, ...
        public bool? Ssd;                       // false: a spinning disk
        public int Rpm;                         // a hard disk's speed; 0: not known or an SSD
        public long Bytes;
        public bool Removable;
        public readonly List<DriveVolume> Volumes = new List<DriveVolume>();
        /// <summary>The drive was resting (spun down) and was not woken to be read: only what Windows already knew is filled in.</summary>
        public bool Asleep;

        // ---- readings
        public int? TempC, TempWarnC, TempCritC;
        public int? LifeUsedPercent;            // NVMe "percentage used"; on a SATA SSD 100 minus its wear attribute
        public int? SparePercent, SpareThresholdPercent;
        public long? PowerOnHours, PowerCycles, UnsafeShutdowns;
        public long? MediaErrors, ErrorLogEntries;      // NVMe
        public long? Reallocated, Pending, Uncorrectable, ReportedUncorrectable, CrcErrors;    // ATA
        public long? BytesRead, BytesWritten;
        public long? MinutesOverWarning, MinutesOverCritical;   // NVMe: time spent hot
        public int CriticalWarning = -1;        // NVMe critical warning bits; -1: not read
        public bool? FailurePredicted;          // ATA: the drive's own verdict
        public SmartAttribute[] Attributes;     // ATA: all of them, for the details

        // ---- connection and settings
        public int LinkGen, LinkWidth, LinkMaxGen, LinkMaxWidth;   // PCIe 1..5 / lanes; SATA 1..3 (width 0)
        public bool? WriteCache;                // the drive's write cache is on
        public bool? FlushOff;                  // "Turn off Windows write-cache buffer flushing" is ticked
        public bool? Trim;                      // Windows' DeviceTrimDescriptor for this drive
        internal string DeviceTrim => Trim == true ? "Enabled (Windows can tell the drive which space is free to reuse)"
            : Trim == false ? "Disabled" : "Unknown";

        public HealthVerdict Verdict;
        /// <summary>Why the verdict is what it is: whole sentences, without the full stop.</summary>
        public readonly List<string> Reasons = new List<string>();
        public double ReadMs;                   // how long this drive took to read

        public bool IsNvme => Bus == "NVMe";
        public bool IsSata => Bus == "SATA" || Bus == "ATA";
        public bool IsUsb => Bus == "USB";
        public bool HasHealth => CriticalWarning >= 0 || FailurePredicted != null || Attributes != null;

        /// <summary>A key for this drive that stays the same between runs, for its speed tests (the serial number is
        /// kept only as a hash: nothing in the data folder names it).</summary>
        public string Key => Model + "#" + Hash(Serial).ToString("x8");

        static uint Hash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s ?? "") h = (h ^ c) * 16777619;
            return h;
        }

        /// <summary>"NVMe SSD", "SATA SSD", "Hard disk, 7200 rpm", "USB drive" - what people call it.</summary>
        public string Kind
        {
            get
            {
                if (IsUsb) return Ssd == true ? "USB SSD" : Ssd == false ? "USB hard disk" : "USB drive";
                if (Ssd == false) return Rpm > 1 ? $"Hard disk, {Rpm} rpm" : "Hard disk";
                if (IsNvme) return "NVMe SSD";
                if (Ssd == true) return (Bus.Length > 0 ? Bus + " " : "") + "SSD";
                return Bus.Length > 0 ? Bus + " drive" : "Drive";
            }
        }

        /// <summary>"PCIe 4.0 ×4", "SATA 6 Gb/s"; "" where not known.</summary>
        public static string LinkName(bool pcie, int gen, int width)
        {
            if (gen <= 0) return "";
            if (pcie) return $"PCIe {gen}.0" + (width > 0 ? $" ×{width}" : "");
            return gen == 1 ? "SATA 1.5 Gb/s" : gen == 2 ? "SATA 3 Gb/s" : gen == 3 ? "SATA 6 Gb/s" : "";
        }

        public string Link => LinkName(IsNvme, LinkGen, LinkWidth);
        public string LinkMax => LinkName(IsNvme, LinkMaxGen, LinkMaxWidth);

        /// <summary>Connected below what the drive can do (a slower slot or port).</summary>
        public bool LinkSlower => LinkGen > 0 && LinkMaxGen > 0 && (LinkGen < LinkMaxGen || (IsNvme && LinkWidth > 0 && LinkWidth < LinkMaxWidth));

        /// <summary>The most a connection can carry, in MB/s (after the link's own overhead); 0: not known.  PCIe
        /// 3.0 carries about 985 MB/s a lane and doubles with each generation; SATA 6 Gb/s about 600 MB/s.</summary>
        public static double Carries(bool pcie, int gen, int width)
        {
            if (gen <= 0) return 0;
            if (!pcie) return gen == 1 ? 150 : gen == 2 ? 300 : 600;
            double lane = gen == 1 ? 250 : gen == 2 ? 500 : 985 * Math.Pow(2, gen - 3);
            return lane * Math.Max(1, width);
        }

        public double LinkMBps => Carries(IsNvme, LinkGen, LinkWidth);
        public double LinkMaxMBps => Carries(IsNvme, LinkMaxGen, LinkMaxWidth > 0 ? LinkMaxWidth : LinkWidth);

        /// <summary>The warning temperature to judge by: the drive's own, or a usual one for its kind.</summary>
        public int WarnAt => TempWarnC is int w && w > 30 && w < 120 ? w : Ssd == false ? 55 : 70;

        /// <summary>Works out <see cref="Verdict"/> and <see cref="Reasons"/> from the readings.  Only what the
        /// drive itself counts as damage or wear decides it - heat, a slow link or a full drive are advice
        /// (<see cref="DriveAdvice"/>), not ill health.</summary>
        public void Judge()
        {
            Reasons.Clear();
            Verdict = HasHealth ? HealthVerdict.Good : HealthVerdict.Unknown;
            void Bad(string why) { Verdict = HealthVerdict.Bad; Reasons.Add(why); }
            void Watch(string why) { if (Verdict != HealthVerdict.Bad) Verdict = HealthVerdict.Watch; Reasons.Add(why); }

            if (CriticalWarning > 0)
            {
                if ((CriticalWarning & 0x01) != 0) Bad("Its spare room for worn-out cells is nearly used up");
                if ((CriticalWarning & 0x04) != 0) Bad("It reports that it is no longer reliable");
                if ((CriticalWarning & 0x08) != 0) Bad("It has made itself read-only to protect your data");
                if ((CriticalWarning & 0x10) != 0) Bad("The memory that protects its data during a power cut has failed");
                if ((CriticalWarning & 0x02) != 0) Watch("It says it is too hot or too cold");
            }
            if (SparePercent is int spare && SpareThresholdPercent is int thr && thr > 0 && spare < thr && (CriticalWarning & 0x01) == 0)
                Bad($"Its spare room is down to {spare}% (its limit is {thr}%)");
            if (FailurePredicted == true) Bad("The drive itself expects to fail soon");
            if (LifeUsedPercent is int used)
            {
                if (used >= 100) Watch($"It has used {used}% of the writing it was made for");
                else if (used >= 90) Watch($"It has used {used}% of its rated life");
            }
            if (MediaErrors > 0) Watch($"It could not read or write data {MediaErrors:N0} time{(MediaErrors == 1 ? "" : "s")}");
            if (Reallocated > 0) Watch($"{Reallocated:N0} worn-out sector{(Reallocated == 1 ? " was" : "s were")} replaced by spares");
            if (Pending > 0) Watch($"{Pending:N0} sector{(Pending == 1 ? " is" : "s are")} waiting to be replaced (hard to read)");
            if (Uncorrectable > 0) Watch($"{Uncorrectable:N0} sector{(Uncorrectable == 1 ? "" : "s")} could not be read at all");
            else if (ReportedUncorrectable > 0) Watch($"It could not read data {ReportedUncorrectable:N0} time{(ReportedUncorrectable == 1 ? "" : "s")}");
        }

        /// <summary>The reasons as they are read out: "Its spare room is down to 4%. 8 worn-out sectors were replaced by spares."</summary>
        public string ReasonText => Reasons.Count == 0 ? "" : string.Join(". ", Reasons) + ".";

        public string VerdictText => Verdict switch
        {
            HealthVerdict.Good => "Good",
            HealthVerdict.Watch => "Keep an eye on it",
            HealthVerdict.Bad => "Back it up now",
            _ => Asleep ? "Resting" : "Not reported",
        };

        public static string HeatDuration(long minutes) => minutes < 120 ? $"{minutes} min" : Hours(minutes / 60);

        /// <summary>"1 year 166 days", "45 days", "18 hours".</summary>
        public static string Hours(long hours)
        {
            if (hours < 48) return hours == 1 ? "1 hour" : $"{hours:N0} hours";
            long days = hours / 24, years = days / 365;
            days %= 365;
            if (years == 0) return $"{days:N0} days";
            return (years == 1 ? "1 year" : $"{years:N0} years") + (days > 0 ? $" {days} day{(days == 1 ? "" : "s")}" : "");
        }

        /// <summary>Bytes as drive makers count them (1 TB = 10^12 bytes): "77.5 TB" - the figure on the drive's box.</summary>
        public static string MakerBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            double v = bytes;
            int i = 0;
            while (v >= 1000 && i < units.Length - 1) { v /= 1000; i++; }
            return v.ToString(v >= 100 || i == 0 ? "0" : v >= 10 ? "0.0" : "0.00", System.Globalization.CultureInfo.CurrentCulture) + " " + units[i];
        }
    }
}
