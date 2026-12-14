using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-read: how fast the drive hands over data when asked the same way the MFT scanner asks (large
    /// unbuffered reads on several threads) - measured on the largest ordinary file below a folder, read-only.
    /// It answers one question: is the MFT scan limited by the drive, or by how it is read?
    /// </summary>
    static unsafe class ReadBench
    {
        public static void Run(StringBuilder sb, FileTree t, long megabytes)
        {
            // the largest plain file (not sparse / compressed / cloud-only), so the bytes really come from the drive
            int best = -1;
            const NodeFlags Skip = NodeFlags.Directory | NodeFlags.Sparse | NodeFlags.Compressed | NodeFlags.Offline | NodeFlags.Reparse | NodeFlags.Encrypted | NodeFlags.LinkDuplicate;
            for (int i = 0; i < t.Count; i++)
                if ((t.Flags[i] & Skip) == 0 && t.IsAlive(i) && (best < 0 || t.Size[i] > t.Size[best])) best = i;
            if (best < 0) { sb.AppendLine("No suitable file found."); return; }
            string path = t.GetPath(best);
            long size = t.Size[best];
            long total = Math.Min(megabytes << 20, size / (64 << 20) * (64 << 20));
            if (total < 256L << 20) { sb.AppendLine($"The largest plain file is only {Format.Bytes(size)}; need at least 256 MB."); return; }
            sb.AppendLine($"Reading {Format.Bytes(total)} of a {Format.Bytes(size)} file ({Path.GetExtension(path)}), unbuffered, straight from the drive:");
            foreach (var cfg in new[] { new[] { 1, 2 }, new[] { 4, 2 }, new[] { 8, 2 }, new[] { 4, 8 }, new[] { 8, 8 }, new[] { 16, 8 }, new[] { 8, 32 }, new[] { 32, 1 } })
            {
                int readers = cfg[0], chunk = cfg[1] << 20;
                long per = total / readers / chunk * chunk;
                if (per == 0) continue;
                long done = 0;
                bool failed = false;
                var threads = new Thread[readers];
                var sw = Stopwatch.StartNew();
                for (int r = 0; r < readers; r++)
                {
                    long start = per * r;
                    threads[r] = new Thread(() =>
                    {
                        using (var h = Native.CreateFileW(path, Native.GENERIC_READ, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
                                   Native.FILE_FLAG_NO_BUFFERING | Native.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero))
                        {
                            if (h.IsInvalid) { failed = true; return; }
                            IntPtr buf = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)chunk, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                            try
                            {
                                for (long ofs = start; ofs < start + per; ofs += chunk)
                                {
                                    var ov = new NativeOverlapped { OffsetLow = (int)(ofs & 0xFFFFFFFF), OffsetHigh = (int)(ofs >> 32) };
                                    if (!Native.ReadFile(h, (byte*)buf, (uint)chunk, out uint got, &ov) || got == 0) { failed = true; return; }
                                    Interlocked.Add(ref done, got);
                                }
                            }
                            finally { Native.VirtualFree(buf, UIntPtr.Zero, Native.MEM_RELEASE); }
                        }
                    });
                    threads[r].Start();
                }
                foreach (var th in threads) th.Join();
                sw.Stop();
                sb.AppendLine(failed
                    ? $"  {readers,2} readers x {cfg[1],2} MB: could not read"
                    : $"  {readers,2} readers x {cfg[1],2} MB: {Format.Bytes(done)} in {sw.ElapsedMilliseconds:N0} ms = {done / 1048576.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds):N0} MB/s");
            }
        }
    }
}
