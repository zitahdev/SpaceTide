using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --selftest (administrator): Fast scan against the drive's used space (gate A) and against a standard scan,
    /// folder by folder (gate B), plus how fast the index can be read with different numbers of readers.
    /// </summary>
    static class SelfTest
    {
        public static bool Run(StringBuilder sb, string drive)
        {
            var vol = VolumeInfo.ForPath(drive);
            sb.AppendLine($"Volume {vol.Root}: {vol.FileSystem}, {Format.Bytes(vol.TotalBytes)} total, {Format.Bytes(vol.UsedBytes)} used, cluster {vol.ClusterSize} B, {vol.DeviceDescription} {vol.Model}");
            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("NOT ELEVATED: run this from an administrator prompt to test the MFT scanner.");
                return true;
            }

            sb.AppendLine();
            sb.AppendLine("=== 1. MFT scan (cold) ===");
            var sw = Stopwatch.StartNew();
            var mft = ScanReport.Scan(drive, ScanMethod.Mft);
            sw.Stop();
            ScanReport.Describe(sb, mft, sw.Elapsed);

            sb.AppendLine();
            sb.AppendLine("=== 2. MFT scan (warm) ===");
            sw.Restart();
            var mft2 = ScanReport.Scan(drive, ScanMethod.Mft);
            sw.Stop();
            sb.AppendLine($"Scan time: {sw.ElapsedMilliseconds:N0} ms, {mft2.Files[mft2.Root]:N0} files, {Format.Bytes(mft2.Alloc[mft2.Root])}");
            mft2 = null;

            long used = mft.VolumeTotalBytes - mft.VolumeFreeBytes;
            double coverage = used > 0 ? 100.0 * mft.Alloc[mft.Root] / used : 0;
            sb.AppendLine();
            sb.AppendLine($"GATE A (MFT on-disk total vs used clusters): {Format.Bytes(mft.Alloc[mft.Root])} of {Format.Bytes(used)} = {coverage:0.00}%  -> {(coverage >= 97.5 && coverage <= 101 ? "PASS" : "CHECK")}");

            sb.AppendLine();
            sb.AppendLine("=== MFT read throughput (reading only, no parsing) ===");
            foreach (var (readers, chunk, buffered) in new[] { (1, 2, false), (4, 2, false), (8, 2, false), (16, 2, false), (4, 8, false), (8, 8, false), (16, 8, false), (8, 2, true) })
                sb.AppendLine("  " + NtfsMftScanner.BenchmarkRead(vol, readers, chunk, buffered));
            // the same sectors read straight from the disk underneath the volume (used automatically when it returns the same bytes)
            foreach (var (readers, chunk) in new[] { (1, 2), (4, 2), (8, 2), (4, 8), (8, 8), (16, 8) })
                sb.AppendLine("  " + NtfsMftScanner.BenchmarkRead(vol, readers, chunk, false, direct: true));

            sb.AppendLine();
            sb.AppendLine("=== Full MFT scans with other settings ===");
            foreach (var (readers, chunk, route) in new[] { (8, 8, 1), (8, 8, 0), (4, 2, 0), (16, 2, 0), (16, 8, 0), (8, 8, 1), (8, 8, 0) })
            {
                NtfsMftScanner.WorkersOverride = readers;
                NtfsMftScanner.ChunkMBOverride = chunk;
                NtfsMftScanner.RouteOverride = route;
                try
                {
                    sw.Restart();
                    var tt = ScanReport.Scan(drive, ScanMethod.Mft);
                    sw.Stop();
                    sb.AppendLine($"  {readers,2} readers x {chunk} MB, {(route == 1 ? "volume route forced" : "automatic route")}: {sw.ElapsedMilliseconds:N0} ms wall, {tt.Elapsed.TotalMilliseconds:N0} ms engine, " +
                                  $"{tt.Files[tt.Root]:N0} files, {tt.Alloc[tt.Root]:N0} bytes on disk");
                    foreach (var n in tt.Notes) if (n.StartsWith("Phases")) sb.AppendLine("      " + n);
                }
                finally
                {
                    NtfsMftScanner.WorkersOverride = 0;
                    NtfsMftScanner.ChunkMBOverride = 0;
                    NtfsMftScanner.RouteOverride = 0;
                }
            }

            sb.AppendLine();
            sb.AppendLine("=== 3. Directory enumeration scan (elevated, backup privilege) ===");
            sw.Restart();
            var en = ScanReport.Scan(drive, ScanMethod.Enumerate);
            sw.Stop();
            ScanReport.Describe(sb, en, sw.Elapsed);

            sb.AppendLine();
            sb.AppendLine("=== GATE B: per-folder comparison (MFT vs enumeration) ===");
            var paths = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "WinSxS"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"),
            };
            foreach (string p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(p) || !p.StartsWith(drive, StringComparison.OrdinalIgnoreCase)) continue;
                int a = mft.FindByPath(p), b = en.FindByPath(p);
                if (a < 0 || b < 0) { sb.AppendLine($"{p}: not found (mft {a}, enum {b})"); continue; }
                sb.AppendLine($"{p}");
                sb.AppendLine($"    MFT : {mft.Files[a],10:N0} files {mft.Dirs[a],9:N0} dirs  size {mft.Size[a],16:N0}  on disk {mft.Alloc[a],16:N0}");
                sb.AppendLine($"    Enum: {en.Files[b],10:N0} files {en.Dirs[b],9:N0} dirs  size {en.Size[b],16:N0}  on disk {en.Alloc[b],16:N0}  denied {CountDenied(en, b)}");
                sb.AppendLine($"    logical size difference {Percent(mft.Size[a], en.Size[b]):+0.00;-0.00;0}%");
                // the children that differ most point at what was read wrongly
                var diffs = new List<Tuple<long, string>>();
                foreach (int c in mft.Children(a))
                {
                    string name = mft.GetName(c);
                    int oc = en.FindChild(b, name);
                    long other = oc >= 0 ? en.Size[oc] : 0;
                    diffs.Add(Tuple.Create(mft.Size[c] - other, name));
                }
                foreach (var d in diffs.OrderByDescending(x => Math.Abs(x.Item1)).Take(5))
                    if (d.Item1 != 0) sb.AppendLine($"      {Format.SignedBytes(d.Item1),12}  {d.Item2}");
            }

            sb.AppendLine();
            sb.AppendLine("=== Top of drive (MFT) ===");
            foreach (int c in mft.Children(mft.Root).Take(25))
                sb.AppendLine($"  {Format.Bytes(mft.Alloc[c]),10}  {Format.Bytes(mft.Size[c]),10}  {mft.Files[c],9:N0} files  {mft.GetName(c)}{(mft.Has(c, NodeFlags.Metadata) ? "  [NTFS metadata]" : "")}");
            return true;
        }

        static int CountDenied(FileTree t, int node)
        {
            int n = 0;
            foreach (int d in t.Descendants(node, true))
                if (t.Has(d, NodeFlags.Denied)) n++;
            return n;
        }

        static double Percent(long a, long b) => b == 0 ? (a == 0 ? 0 : 100) : 100.0 * (a - b) / b;
    }
}
