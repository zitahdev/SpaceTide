using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-fat: what a Fast scan of a FAT32 and of an exFAT drive costs, on large made-up volumes held in memory
    /// (<see cref="FatImages.MakeBig"/>) - no drive is read, so no administrator rights and no stick are needed.
    /// <list type="bullet">
    /// <item>Counted exactly: how many reads the scan asks for and how many bytes, with the settings the scan uses for a
    /// USB stick, an SSD and a spinning disk; that it finds every folder and file as made; the time the scan's own
    /// work takes when reading costs nothing, and the memory it goes through.</item>
    /// <item>Worked out, not measured: how long those reads would take on three made-up devices (a read's delay, plus
    /// the bytes at the device's speed).  It ranks ways of reading against each other; it is no drive's time.</item>
    /// </list>
    /// </summary>
    static class FatBench
    {
        sealed class Device
        {
            public string Name = "";
            public bool Seeks, Usb;
            public double ReadMs, MbPerSecond;
            public int AtOnce;          // reads the device answers at the same time
        }

        static readonly Device[] Devices =
        {
            new Device { Name = "USB stick", Usb = true, ReadMs = 1, MbPerSecond = 30, AtOnce = 1 },
            new Device { Name = "SSD", ReadMs = 0.05, MbPerSecond = 500, AtOnce = 32 },
            new Device { Name = "spinning disk", Seeks = true, ReadMs = 8, MbPerSecond = 150, AtOnce = 1 },
        };

        /// <summary>Every read a scan asks for, in the order asked, and whether others were under way with it.</summary>
        sealed class ReadLog
        {
            public readonly List<(long Offset, int Count, bool WithOthers)> Reads = new List<(long, int, bool)>();

            public FatVolume.ReadAt Over(FatImages.Sparse image) => (offset, buffer, count) =>
            {
                image.Read(offset, buffer, count);
                // inside the scan's parallel loop every read runs in a task; the reads it makes one by one do not
                lock (Reads) Reads.Add((offset, count, Task.CurrentId != null));
            };

            public long Bytes => Reads.Sum(r => (long)r.Count);
            public int Largest => Reads.Count == 0 ? 0 : Reads.Max(r => r.Count);

            /// <summary>Bytes that were read more than once (the same place asked for again).</summary>
            public long Again
            {
                get
                {
                    long once = 0, end = -1;
                    foreach (var r in Reads.OrderBy(r => r.Offset))
                    {
                        long from = Math.Max(r.Offset, end), to = r.Offset + r.Count;
                        if (to > from) once += to - from;
                        end = Math.Max(end, to);
                    }
                    return Bytes - once;
                }
            }

            /// <summary>Reads that asked only for bytes an earlier read had already brought (what keeping them would save).</summary>
            public int Held
            {
                get
                {
                    // the places read so far, as stretches that do not touch, by where they start
                    var starts = new SortedList<long, long>();
                    int held = 0;
                    foreach (var r in Reads)
                    {
                        long from = r.Offset, to = r.Offset + r.Count;
                        int lo = 0, hi = starts.Count - 1, at = -1;
                        while (lo <= hi)
                        {
                            int mid = (lo + hi) / 2;
                            if (starts.Keys[mid] <= from) { at = mid; lo = mid + 1; }
                            else hi = mid - 1;
                        }
                        if (at >= 0 && starts.Values[at] >= to) { held++; continue; }
                        // join it with the stretches it touches
                        if (at >= 0 && starts.Values[at] >= from) from = starts.Keys[at];
                        else at++;
                        while (at < starts.Count && starts.Keys[at] <= to)
                        {
                            to = Math.Max(to, starts.Values[at]);
                            starts.RemoveAt(at);
                        }
                        starts[from] = to;
                    }
                    return held;
                }
            }

            /// <summary>The time these reads would take on a made-up device: each read's delay (shared by as many as the
            /// device answers at once, for reads that were under way together; none for a read that goes on where the
            /// one before it ended, on a disk that seeks), plus all bytes at the device's speed.</summary>
            public double ModelMs(Device d)
            {
                double ms = Bytes / (d.MbPerSecond * 1024 * 1024) * 1000;
                long end = -1;
                foreach (var r in Reads)
                {
                    if (d.Seeks) ms += r.Offset == end ? 0 : d.ReadMs;
                    else ms += r.WithOthers ? d.ReadMs / d.AtOnce : d.ReadMs;
                    end = r.Offset + r.Count;
                }
                return ms;
            }
        }

        public static bool Run(StringBuilder sb, int folders, int files)
        {
            bool ok = true;
            sb.AppendLine("Reads and bytes are counted; \"scan's own time\" is measured with reading from memory; the device times are");
            sb.AppendLine("WORKED OUT from the reads (a delay a read, plus the bytes at a speed) - a model to compare ways of reading, not a drive's time.");
            foreach (bool exfat in new[] { true, false })
            {
                var made = Stopwatch.StartNew();
                var big = FatImages.MakeBig(exfat, folders, files);
                sb.AppendLine();
                sb.AppendLine($"=== {(exfat ? "exFAT" : "FAT32")}, {Format.Bytes(big.Image.Length)}, {big.ClusterSize / 1024} KB clusters: {big.Folders:N0} folders, {big.Files:N0} files ({Format.Bytes(big.Bytes)}) ===");
                sb.AppendLine($"    the folders take {big.FolderClusters:N0} clusters; {big.LongFolders:N0} have more than one, {big.FoldersInPieces:N0} of them in pieces; " +
                              $"made in {made.ElapsedMilliseconds:N0} ms, {Format.Bytes(big.Image.Held)} held");
                string first = null;
                List<FatVolume.Entry> whole = null;
                sb.AppendLine($"    {"read as for a",-16}{"reads",9}{"bytes read",13}{"read twice",12}{"largest",10}{"at once",9}{"merge gap",11}{"worked-out time",17}");
                foreach (var d in Devices)
                {
                    var log = new ReadLog();
                    var v = FatVolume.Open(log.Over(big.Image), out string why);
                    if (v == null) { sb.AppendLine("    not opened: " + why); return false; }
                    FatScanner.Tune(v, d.Seeks, d.Usb);
                    var list = whole = v.ReadTree(CancellationToken.None);
                    string digest = Digest(list);
                    first ??= digest;
                    string wrong = big.Wrong(list);
                    bool same = wrong == null && digest == first && log.Reads.Count == v.Reads + 1 && log.Bytes == v.BytesRead + 512;
                    ok &= same;
                    sb.AppendLine($"    {d.Name,-16}{log.Reads.Count,9:N0}{Format.Bytes(log.Bytes),13}{Format.Bytes(log.Again),12}{Format.Bytes(log.Largest),10}{v.Parallelism,9}{Format.Bytes(v.MergeGap),11}" +
                                  $"{log.ModelMs(d) / 1000,14:N2} s  " + $"({log.Held:N0} reads for bytes already read)" + (same ? "" : "  WRONG: " + (wrong ?? "not the list the first way of reading gave, or reads miscounted")));
                }
                sb.AppendLine($"    the list read: {first}");

                // one folder of the volume on its own, as a scan of a folder reads it: the first with a sixtieth to a
                // twelfth of all the folders below it
                var below = new int[whole.Count];
                for (int i = whole.Count - 1; i > 0; i--)
                    if (whole[i].IsDirectory) below[whole[i].Parent] += below[i] + 1;
                int pick = Enumerable.Range(1, whole.Count - 1).FirstOrDefault(i => whole[i].IsDirectory && below[i] >= folders / 60 && below[i] <= folders / 12);
                if (pick > 0)
                {
                    var names = new List<string>();
                    for (int i = pick; i > 0; i = whole[i].Parent) names.Add(whole[i].Name);
                    names.Reverse();
                    string under = string.Join("\\", names), firstUnder = null;
                    sb.AppendLine($"    one folder of it on its own ({under}: {below[pick]:N0} folders below it):");
                    foreach (var d in Devices)
                    {
                        var log = new ReadLog();
                        var v = FatVolume.Open(log.Over(big.Image), out _);
                        FatScanner.Tune(v, d.Seeks, d.Usb);
                        string digest = Digest(v.ReadTree(under, CancellationToken.None));
                        firstUnder ??= digest;
                        ok &= digest == firstUnder;
                        sb.AppendLine($"    {d.Name,-16}{log.Reads.Count,9:N0}{Format.Bytes(log.Bytes),13}{Format.Bytes(log.Again),12}{Format.Bytes(log.Largest),10}{v.Parallelism,9}{Format.Bytes(v.MergeGap),11}" +
                                      $"{log.ModelMs(d) / 1000,14:N2} s  " + (digest == firstUnder ? "" : "  WRONG: not the list the first way of reading gave"));
                    }
                    sb.AppendLine($"    the list read: {firstUnder}");
                }

                // the scan's own work: reading from memory, no log.  The best of 5, with the settings of an SSD (32 at once)
                // and of a spinning disk (one at a time).
                foreach (var d in new[] { Devices[1], Devices[2] })
                {
                    double bestRead = double.MaxValue, bestBuild = double.MaxValue, cpu = 0, reader = 0, parse = 0;
                    long allocated = 0;
                    int young = 0, full = 0;
                    for (int round = 0; round < 5; round++)
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        AppDomain.MonitoringIsEnabled = true;
                        long a0 = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                        int g0 = GC.CollectionCount(0), g2 = GC.CollectionCount(2);
                        var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
                        var sw = Stopwatch.StartNew();
                        var v = FatVolume.Open(big.Image.Read, out _);
                        FatScanner.Tune(v, d.Seeks, d.Usb);
                        var entries = v.ReadTree(CancellationToken.None);
                        double read = sw.Elapsed.TotalMilliseconds;
                        var cpu1 = Process.GetCurrentProcess().TotalProcessorTime;
                        long a1 = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                        int g1 = GC.CollectionCount(0), g3 = GC.CollectionCount(2);
                        sw.Restart();
                        var tree = FatScanner.Build(entries, @"C:\", SizeMetric.OnDisk, 30);
                        double build = sw.Elapsed.TotalMilliseconds;
                        ok &= tree.Files[tree.Root] == big.Files && tree.Dirs[tree.Root] == big.Folders;
                        // each part at its best: the rounds differ by what else the PC is doing
                        bestBuild = Math.Min(bestBuild, build);
                        parse = Math.Min(round == 0 ? double.MaxValue : parse, v.ParseTicks * 1000.0 / Stopwatch.Frequency);
                        reader = Math.Min(round == 0 ? double.MaxValue : reader, v.ReaderTicks * 1000.0 / Stopwatch.Frequency);
                        if (read >= bestRead) continue;
                        bestRead = read;
                        cpu = (cpu1 - cpu0).TotalMilliseconds;
                        allocated = a1 - a0;
                        young = g1 - g0;
                        full = g3 - g2;
                    }
                    sb.AppendLine($"    the scan's own time, read as for a {d.Name,-13} (best of 5): {bestRead,7:N1} ms - {parse:N1} ms taking the entries apart, {reader:N1} ms inside the made-up drive " +
                                  $"(all threads added up); {cpu:N0} ms of processor time, {Format.Bytes(allocated)} of memory gone through, {young} + {full} collections; building the tree {bestBuild:N1} ms");
                }
            }
            sb.AppendLine();
            sb.AppendLine(ok ? "RESULT: PASS - every scan found every folder and file as made, the same list whichever way it was read"
                             : "RESULT: FAIL - a scan did not find the volume as made");
            return ok;
        }

        /// <summary>The whole list in its order, every field of every entry, in a few letters: two scans with the same
        /// digest gave the same list, entry for entry.</summary>
        static string Digest(List<FatVolume.Entry> list)
        {
            ulong h = 14695981039346656037;
            void Mix(long v)
            {
                for (int k = 0; k < 8; k++) h = (h ^ (byte)(v >> (8 * k))) * 1099511628211;
            }
            foreach (var e in list)
            {
                Mix(e.Parent);
                foreach (char c in e.Name ?? "") h = (h ^ c) * 1099511628211;
                Mix(e.Size);
                Mix(e.Allocated);
                Mix(e.Modified);
                Mix(e.Created);
                Mix(e.Attributes);
            }
            return $"{list.Count - 1:N0} entries, digest {h:X16}";
        }
    }
}
