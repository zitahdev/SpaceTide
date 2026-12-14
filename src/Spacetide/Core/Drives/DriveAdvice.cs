using System;
using System.Collections.Generic;
using System.Linq;

namespace Spacetide.Core.Drives
{
    public enum AdviceLevel { Tip, Watch, Urgent }

    /// <summary>What a piece of advice can open: a page of the app or a tool of Windows.</summary>
    public enum AdviceAction { None, Backup, Cleanup, LargestFiles, Optimize, DeviceManager }

    public sealed class Advice
    {
        public AdviceLevel Level;
        public string Text = "";
        public AdviceAction Action;
        public char Letter;     // the volume it is about, if one
    }

    /// <summary>
    /// What would help a drive, from its readings, its volumes and its last speed test - in plain words, the most
    /// important first, each with the one thing to open that does it where there is one.  Nothing here changes a
    /// setting by itself: the advice says what to do, and the person does it.
    /// </summary>
    public static class DriveAdvice
    {
        public static List<Advice> For(DriveHealth d, SpeedResult latest = null, SpeedResult before = null, bool? windowsSendsTrim = null)
        {
            var list = new List<Advice>();
            void Add(AdviceLevel level, string text, AdviceAction action = AdviceAction.None, char letter = '\0') =>
                list.Add(new Advice { Level = level, Text = text, Action = action, Letter = letter });

            // ---- its health
            if (d.Verdict == HealthVerdict.Bad)
                Add(AdviceLevel.Urgent, "Back up important files to another drive now and plan to replace this drive.", AdviceAction.Backup);
            else if (d.Verdict == HealthVerdict.Watch)
                Add(AdviceLevel.Watch, "Keep a current backup and check these readings again. Replace the drive if the warning counts rise.", AdviceAction.Backup);

            // ---- heat: a drive too hot slows itself down to cool off
            if (d.TempC is int t && t >= d.WarnAt)
                Add(AdviceLevel.Watch, $"The drive is at {t} °C and may slow down near {d.WarnAt} °C. Check its airflow and cooling.");
            if (d.MinutesOverCritical > 0 || d.MinutesOverWarning >= 60)
            {
                string heat = d.MinutesOverCritical > 0 ? $"{DriveHealth.HeatDuration(d.MinutesOverCritical.Value)} above its critical temperature" : "";
                if (d.MinutesOverWarning > 0)
                    heat = $"{DriveHealth.HeatDuration(d.MinutesOverWarning.Value)} above its warning temperature" + (heat.Length > 0 ? " and " + heat : "");
                Add(d.MinutesOverCritical > 0 ? AdviceLevel.Watch : AdviceLevel.Tip,
                    $"The drive recorded {heat}. Check that air can circulate around it.");
            }

            // ---- how it is connected
            if (d.LinkSlower)
                Add(AdviceLevel.Tip, d.IsNvme
                    ? $"The drive is connected at {d.Link}. It supports {d.LinkMax}, a link up to " +
                      $"{d.LinkMaxMBps / Math.Max(1, d.LinkMBps):0.#} times as fast. Check your motherboard manual for a compatible slot. " +
                      "A drive speed test measures actual transfer speeds."
                    : $"The drive supports {d.LinkMax} and is connected at {d.Link}. Check the SATA port and cable if transfers seem slow.");
            if (d.CrcErrors > 0)
                Add(AdviceLevel.Tip, $"The drive has reported {d.CrcErrors:N0} transfer error{(d.CrcErrors == 1 ? "" : "s")}. If the count rises, " +
                                     "check the SATA cable at both ends or try another cable.");

            // ---- its settings
            if (d.WriteCache == false && !d.Removable && !d.IsUsb)
                Add(AdviceLevel.Tip, "Write caching is off for this drive, which makes writing much slower. It is turned on in Device Manager: the drive's Properties, Policies, " +
                                     "\"Enable write caching on the device\".", AdviceAction.DeviceManager);
            if (d.Ssd == true && d.Trim == true && windowsSendsTrim == false && d.Volumes.Any(v => v.Info.IsNtfs))
                Add(AdviceLevel.Tip, "Windows is set not to tell this SSD what was deleted (TRIM is off), which slows an SSD down as it fills up. To turn it on, run in an " +
                                     "administrator PowerShell:  fsutil behavior set DisableDeleteNotify 0");

            // ---- its volumes: room, and Windows' upkeep
            foreach (var v in d.Volumes)
            {
                var info = v.Info;
                char l = info.Letter;
                if (info.TotalBytes > 0 && info.FreeBytes < info.TotalBytes / 10)
                {
                    string full = Format.Percent(info.UsedBytes / (double)info.TotalBytes);
                    if (d.Ssd == true)
                        Add(AdviceLevel.Watch, $"{l}: is {full} full ({Format.Bytes(info.FreeBytes)} free). An SSD that is nearly full writes more slowly and wears faster: " +
                                               "keeping 10-20% of it free helps both.", AdviceAction.Cleanup, l);
                    else
                        Add(AdviceLevel.Tip, $"{l}: is {full} full ({Format.Bytes(info.FreeBytes)} free). The largest files and what Cleanup can remove are where room comes from.",
                            AdviceAction.LargestFiles, l);
                }
                if (d.Ssd == false && v.FragmentedPercent >= 10)
                    Add(AdviceLevel.Tip, $"{l}: was {v.FragmentedPercent}% fragmented when Windows last optimized it. Optimizing puts files back in one piece, which a hard disk " +
                                         "reads much faster.", AdviceAction.Optimize, l);
                else if (v.Optimized is DateTime when && !d.Removable && (DateTime.Now - when).TotalDays > 45)
                    Add(AdviceLevel.Tip, $"Windows last optimized {l}: {(int)(DateTime.Now - when).TotalDays} days ago" +
                                         (d.Ssd == true ? " - on an SSD that means telling it which space is free to reuse, which keeps it fast" : "") +
                                         ". Check that Optimize Drives runs on a schedule.", AdviceAction.Optimize, l);
            }

            // ---- age and power cuts
            if (d.Ssd == false && d.PowerOnHours > 5 * 8766)
                Add(AdviceLevel.Tip, $"It has been running for {DriveHealth.Hours(d.PowerOnHours.Value)}. Hard disks often start to fail after about five years of running: " +
                                     "keep its backup current.", AdviceAction.Backup);
            if (d.UnsafeShutdowns >= 20 && d.PowerCycles > 0 && d.UnsafeShutdowns * 5 > d.PowerCycles)
                Add(AdviceLevel.Tip, $"It lost power without warning {d.UnsafeShutdowns:N0} times in {d.PowerCycles:N0} starts. Shutting down from Start rather than " +
                                     "with the power button, and a UPS where power cuts are common, keep data from being lost mid-write.");

            // ---- its speed, from the last test
            if (latest != null && latest.Error == null && latest.SeqRead > 0)
            {
                double link = d.LinkMBps;
                if (d.IsNvme && link > 0 && latest.SeqRead < 0.4 * link)
                    Add(AdviceLevel.Tip, $"It read {latest.SeqRead:N0} MB/s, while its connection carries up to about {link:N0} MB/s. A drive this far below that is often " +
                                         "too hot, nearly full, or busy with other work during the test: test it again when the PC is quiet.");
                else if (d.IsSata && d.Ssd == true && latest.SeqRead < 300)
                    Add(AdviceLevel.Tip, $"It read {latest.SeqRead:N0} MB/s; a SATA SSD normally reads 500 MB/s or more. Check its port and cable, and test it again when the PC is quiet.");
                else if (d.Ssd == false && !d.IsUsb && latest.SeqRead < 60)
                    Add(AdviceLevel.Tip, $"It read {latest.SeqRead:N0} MB/s; a hard disk normally reads 100 MB/s or more. A drive this slow may be struggling - keep its backup current.");
                else if (d.IsUsb && latest.SeqRead < 45)
                    Add(AdviceLevel.Tip, $"It read {latest.SeqRead:N0} MB/s, about as fast as USB 2.0 goes. In a USB 3 port (often blue, or marked SS) it could be many times faster.");
                if (before != null && before.Error == null && before.SeqRead > 0 && latest.SeqRead < 0.7 * before.SeqRead)
                    Add(AdviceLevel.Tip, $"It read {Format.Percent(1 - latest.SeqRead / before.SeqRead)} slower than when tested on {before.When:d}. A drive slows down when " +
                                         "it is hotter, fuller, or busy: if it stays slower, look at its temperature and free space.");
            }
            return list.OrderByDescending(a => a.Level).ToList();
        }
    }
}
