using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.Core.Duplicates;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-dupe-open: what the first look at a file costs a duplicate search, two ways, on files nothing has opened
    /// lately: (A) opening it to read its first and last 16 KB, as the search does; (B) opening it for its attributes
    /// only and asking where its data lies on the drive - the first step of reading the samples straight from the
    /// drive.  The files are split between the two alternately, so both get files equally cold.  Read-only.
    /// </summary>
    static unsafe class DupeOpenBench
    {
        public const uint FSCTL_GET_RETRIEVAL_POINTERS = 0x00090073;

        static string ProcessName(long id)
        {
            try { return System.Diagnostics.Process.GetProcessById((int)id).ProcessName + " (" + id + ")"; }
            catch { return "process " + id; }
        }

        public static bool Run(StringBuilder sb, string folder, int sample)
        {
            if (sample < 1) { sb.AppendLine("--sample must be at least 1."); return false; }
            var t = ScanReport.Scan(folder, ScanMethod.Enumerate);
            var files = new List<string>();
            for (int n = 0; n < t.Count; n++)
            {
                if (t.IsDir(n) || !t.IsAlive(n) || t.Size[n] < (1L << 20)) continue;
                if (t.Has(n, NodeFlags.Compressed | NodeFlags.Sparse | NodeFlags.Encrypted | NodeFlags.Reparse | NodeFlags.Offline | NodeFlags.LinkDuplicate | NodeFlags.Metadata)) continue;
                files.Add(t.GetPath(n));
            }
            if (files.Count == 0) { sb.AppendLine("No eligible files of at least 1 MB to measure."); return false; }
            var rnd = new Random(5);
            files = files.OrderBy(_ => rnd.Next()).Take(sample).ToList();
            var a = files.Where((f, i) => i % 3 == 0).ToList();
            var b = files.Where((f, i) => i % 3 == 1).ToList();
            var c = files.Where((f, i) => i % 3 == 2).ToList();
            sb.AppendLine($"{folder}: {files.Count:N0} files of 1 MB and more, split into groups of {a.Count:N0}, {b.Count:N0} and {c.Count:N0}, 16 at a time");

            var buf = new ThreadLocal<byte[]>(() => new byte[32 * 1024]);
            int okA = 0, okB = 0, extents = 0;
            var sw = Stopwatch.StartNew();
            Parallel.ForEach(a, new ParallelOptions { MaxDegreeOfParallelism = 16 }, f =>
            {
                try
                {
                    using (var fs = new FileStream(@"\\?\" + f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
                    {
                        var bb = buf.Value;
                        fs.Read(bb, 0, 16384);
                        fs.Seek(-16384, SeekOrigin.End);
                        fs.Read(bb, 16384, 16384);
                        Interlocked.Increment(ref okA);
                    }
                }
                catch { }
            });
            double msA = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            Parallel.ForEach(b, new ParallelOptions { MaxDegreeOfParallelism = 16 }, f =>
            {
                using (var h = Native.CreateFileW(@"\\?\" + f, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return;
                    long startVcn = 0;
                    var outBuf = new byte[16 + 16 * 64];
                    fixed (byte* o = outBuf)
                    {
                        bool ok = Native.DeviceIoControl(h, FSCTL_GET_RETRIEVAL_POINTERS, &startVcn, 8, o, (uint)outBuf.Length, out _, IntPtr.Zero);
                        if (ok || System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 234)   // ERROR_MORE_DATA: more extents than fit
                        {
                            Interlocked.Increment(ref okB);
                            Interlocked.Add(ref extents, *(int*)o);
                        }
                    }
                }
            });
            double msB = sw.Elapsed.TotalMilliseconds;

            // (C) as (B), and which other programs have the file open (read the normal way when any do)
            var who = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            int okC = 0, openElsewhere = 0;
            sw.Restart();
            Parallel.ForEach(c, new ParallelOptions { MaxDegreeOfParallelism = 16 }, f =>
            {
                using (var h = Native.CreateFileW(@"\\?\" + f, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return;
                    if (RawFiles.OpenedBy(h, out var others))
                    {
                        Interlocked.Increment(ref openElsewhere);
                        foreach (var id in others) who.AddOrUpdate(ProcessName(id), 1, (k, n) => n + 1);
                        if (others.Count == 0) who.AddOrUpdate("(Windows would not say)", 1, (k, n) => n + 1);
                    }
                    var runs = new List<RawFiles.Run>();
                    if (RawFiles.GetRuns(h, 0, 1, runs)) Interlocked.Increment(ref okC);
                }
            });
            double msC = sw.Elapsed.TotalMilliseconds;
            sb.AppendLine($"(A) open and read both ends:      {msA:N0} ms, {msA * 1000 / a.Count:N0} us a file, {okA:N0} of {a.Count:N0} read");
            if (b.Count > 0) sb.AppendLine($"(B) attributes and where it lies: {msB:N0} ms, {msB * 1000 / b.Count:N0} us a file, {okB:N0} of {b.Count:N0} mapped, {extents / (double)Math.Max(1, okB):0.0} pieces a file");
            if (c.Count > 0) sb.AppendLine($"(C) as (B), and who has it open:  {msC:N0} ms, {msC * 1000 / c.Count:N0} us a file, {okC:N0} of {c.Count:N0} mapped, {openElsewhere:N0} open in another program");
            foreach (var kv in who.OrderByDescending(kv => kv.Value)) sb.AppendLine($"    {kv.Key}: {kv.Value:N0}");
            return true;
        }
    }
}
