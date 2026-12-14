using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Drives
{
    /// <summary>One speed test of a drive: MB/s (10^6 bytes, as drive makers and other speed tests count) in each way.</summary>
    public sealed class SpeedResult
    {
        public DateTime When;
        public char Letter;
        public string DriveKey = "";
        public long FileBytes;
        /// <summary>Large blocks (1 MB, 8 at a time, one after another - copying big files), then small ones (4 KB,
        /// anywhere in the file) 32 at a time and one at a time (starting programs, opening many small files).</summary>
        public double SeqRead, SeqWrite, Rnd32Read, Rnd32Write, Rnd1Read, Rnd1Write;
        public string Error;

        public static double Iops(double mbps) => mbps * 1e6 / 4096;
    }

    /// <summary>
    /// Times a drive the way the well-known disk speed tests do: a test file of its own on the drive, written once,
    /// then read and written in large and small blocks for a couple of seconds each - with Windows' cache left out
    /// (FILE_FLAG_NO_BUFFERING), so what is timed is the drive.  Requests are kept in flight with an I/O completion
    /// port on one thread, so "32 at a time" really is 32 waiting at the drive, as an NVMe SSD needs to show its speed.
    /// The file is hidden, and Windows deletes it when the test ends however it ends (FILE_FLAG_DELETE_ON_CLOSE).
    /// </summary>
    public static unsafe class SpeedTest
    {
        public const long DefaultBytes = 1L << 30;
        const int Large = 1 << 20, Small = 4096, Prepare = 8 << 20;

        /// <summary>Where the test file goes: the temporary folder where that is on the drive (always writable, and
        /// the system drive's root is not), else the drive's root.</summary>
        public static string FileFor(char letter)
        {
            string root = char.ToUpperInvariant(letter) + @":\";
            string temp = Path.GetTempPath();
            return Path.Combine(temp.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? temp : root, "SpaceTide speed test.tmp");
        }

        /// <summary>The size of the test file: <paramref name="wanted"/>, less on a drive with little room (a tenth of
        /// its free space, down to 64 MB); 0 where even that does not fit.</summary>
        public static long SizeFor(long free, long wanted = DefaultBytes)
        {
            long size = Math.Min(wanted, free / 10) / (64L << 20) * (64L << 20);
            return size >= 64L << 20 ? size : 0;
        }

        /// <param name="progress">which step, 0 to 6, and what it is called - on the test's own thread</param>
        public static SpeedResult Run(char letter, long fileBytes, double seconds, Action<int, string> progress, CancellationToken cancel) =>
            Run(FileFor(letter), fileBytes, seconds, progress, cancel);

        /// <summary>The same with the test file at <paramref name="path"/> (the tests put it in a folder of their own).</summary>
        internal static SpeedResult Run(string path, long fileBytes, double seconds, Action<int, string> progress, CancellationToken cancel)
        {
            var r = new SpeedResult { When = DateTime.Now, Letter = char.ToUpperInvariant(path[0]), FileBytes = fileBytes };
            using (var h = N.CreateFileW(path, Native.GENERIC_READ | N.GENERIC_WRITE | N.DELETE, 0, IntPtr.Zero, N.CREATE_ALWAYS,
                       Native.FILE_ATTRIBUTE_HIDDEN | N.FILE_ATTRIBUTE_NOT_CONTENT_INDEXED | Native.FILE_FLAG_NO_BUFFERING | N.FILE_FLAG_OVERLAPPED | N.FILE_FLAG_DELETE_ON_CLOSE, IntPtr.Zero))
            {
                if (h.IsInvalid)
                {
                    int e = Marshal.GetLastWin32Error();
                    r.Error = e == 5 ? "SpaceTide may not write a file on this drive (try it started as administrator)"
                            : e == 19 ? "This drive is write-protected"
                            : "The test file could not be made (" + Message(e) + ")";
                    return r;
                }
                IntPtr port = N.CreateIoCompletionPort(h, IntPtr.Zero, UIntPtr.Zero, 1);
                IntPtr mem = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)Prepare, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                var ovs = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped) * 32);
                try
                {
                    if (port == IntPtr.Zero || mem == IntPtr.Zero) { r.Error = "Windows could not set the test up"; return r; }
                    // data that does not compress: some drives store zeros or repeats in less time than real data
                    ulong x = 0x9E3779B97F4A7C15UL ^ (ulong)DateTime.UtcNow.Ticks;
                    for (ulong* p = (ulong*)mem, end = p + Prepare / 8; p < end; p++) *p = x = Next(x);
                    if (!N.SetFilePointerEx(h, fileBytes, out _, 0) || !N.SetEndOfFile(h)) { r.Error = "There is not enough free space on this drive for the test"; return r; }

                    // the file written once from start to end, one request at a time: a write past what was written before
                    // makes Windows wait (it has to know the file holds data there), so this pass is not timed
                    progress?.Invoke(0, "Writing the test file");
                    if (!Pass(h, port, (byte*)mem, ovs, true, Prepare, 1, false, fileBytes, double.MaxValue, fileBytes, cancel, out _, out string err)) return Failed(r, err, cancel);
                    var steps = new (string Name, bool Write, int Block, int Depth, bool Random)[]
                    {
                        ("Reading large blocks", false, Large, 8, false),
                        ("Writing large blocks", true, Large, 8, false),
                        ("Reading small blocks, 32 at a time", false, Small, 32, true),
                        ("Writing small blocks, 32 at a time", true, Small, 32, true),
                        ("Reading small blocks, one at a time", false, Small, 1, true),
                        ("Writing small blocks, one at a time", true, Small, 1, true),
                    };
                    var mbps = new double[steps.Length];
                    for (int i = 0; i < steps.Length; i++)
                    {
                        var s = steps[i];
                        progress?.Invoke(i + 1, s.Name);
                        // large blocks: up to four times through the file, so a fast SSD is not written more than it takes to time it
                        if (!Pass(h, port, (byte*)mem, ovs, s.Write, s.Block, s.Depth, s.Random, fileBytes, seconds, s.Random ? long.MaxValue : 4 * fileBytes, cancel, out mbps[i], out err))
                            return Failed(r, err, cancel);
                    }
                    r.SeqRead = mbps[0]; r.SeqWrite = mbps[1]; r.Rnd32Read = mbps[2]; r.Rnd32Write = mbps[3]; r.Rnd1Read = mbps[4]; r.Rnd1Write = mbps[5];
                    return r;
                }
                finally
                {
                    Marshal.FreeHGlobal((IntPtr)ovs);
                    if (mem != IntPtr.Zero) Native.VirtualFree(mem, UIntPtr.Zero, Native.MEM_RELEASE);
                    if (port != IntPtr.Zero) N.CloseHandle(port);
                }
            }
        }

        static SpeedResult Failed(SpeedResult r, string err, CancellationToken cancel)
        {
            r.Error = cancel.IsCancellationRequested ? "Stopped" : err ?? "The drive did not answer";
            return r;
        }

        static ulong Next(ulong x)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            return x;
        }

        /// <summary>
        /// One timed pass: <paramref name="depth"/> requests of <paramref name="block"/> bytes kept in flight - each
        /// one answered is sent again at the next place (in order, or anywhere at random) until the time is up or
        /// <paramref name="maxBytes"/> are done.  The time runs from the first request to the last answer.  The
        /// requests are all answered before this returns, whatever happens, since they point into memory freed after.
        /// </summary>
        static bool Pass(SafeFileHandle h, IntPtr port, byte* mem, NativeOverlapped* ovs, bool write, int block, int depth, bool random,
                         long fileBytes, double seconds, long maxBytes, CancellationToken cancel, out double mbps, out string error)
        {
            mbps = 0;
            var io = new Io { H = h, Mem = mem, Ovs = ovs, Write = write, Random = random, Block = block, Blocks = fileBytes / block,
                              X = 0x2545F4914F6CDD1DUL ^ (ulong)Stopwatch.GetTimestamp() };
            long done = 0;
            int pending = 0;
            var sw = Stopwatch.StartNew();
            for (int slot = 0; slot < depth && Send(ref io, slot); slot++) pending++;
            while (pending > 0)
            {
                bool ok = N.GetQueuedCompletionStatus(port, out uint bytes, out _, out NativeOverlapped* ov, 500);
                if (ov == null)
                {
                    if (!io.Stop && cancel.IsCancellationRequested) { io.Stop = true; N.CancelIoEx(h, null); }
                    continue;   // (nothing answered in half a second: a busy or slow drive)
                }
                pending--;
                if (!ok)
                {
                    int e = Marshal.GetLastWin32Error();
                    if (io.Error == null && e != 995) io.Error = Message(e);       // (995: one of ours, cancelled)
                    io.Stop = true;
                    continue;
                }
                done += bytes;
                if (!io.Stop && (done >= maxBytes || cancel.IsCancellationRequested || sw.Elapsed.TotalSeconds >= seconds)) io.Stop = true;
                if (!io.Stop && Send(ref io, (int)(ov - ovs))) pending++;
            }
            double s = sw.Elapsed.TotalSeconds;
            error = io.Error;
            if (error != null || cancel.IsCancellationRequested) return false;
            if (done == 0) { error = "The drive did not answer"; return false; }
            mbps = done / s / 1e6;
            return true;
        }

        /// <summary>What one pass needs to send a request.</summary>
        struct Io
        {
            public SafeFileHandle H;
            public byte* Mem;
            public NativeOverlapped* Ovs;
            public bool Write, Random, Stop;
            public int Block;
            public long Blocks, Next;
            public ulong X;
            public string Error;
        }

        /// <summary>Sends request <paramref name="slot"/>, with a buffer of its own, at the next place in the file.</summary>
        static bool Send(ref Io io, int slot)
        {
            long at;
            if (io.Random) { io.X = Next(io.X); at = (long)(io.X % (ulong)io.Blocks) * io.Block; }
            else { at = io.Next; io.Next += io.Block; if (io.Next >= io.Blocks * io.Block) io.Next = 0; }
            var ov = io.Ovs + slot;
            *ov = default;
            ov->OffsetLow = (int)(at & 0xFFFFFFFF);
            ov->OffsetHigh = (int)(at >> 32);
            byte* buf = io.Mem + (long)slot * io.Block;     // (depth x block never passes the 8 MB set aside)
            if (io.Write ? N.WriteFile(io.H, buf, (uint)io.Block, null, ov) : N.ReadFile(io.H, buf, (uint)io.Block, null, ov)) return true;
            int e = Marshal.GetLastWin32Error();
            if (e == 997) return true;      // ERROR_IO_PENDING: on its way
            if (io.Error == null) io.Error = Message(e);
            io.Stop = true;
            return false;
        }

        static string Message(int win32) => new System.ComponentModel.Win32Exception(win32).Message.TrimEnd('.');

        [System.Security.SuppressUnmanagedCodeSecurity]
        static class N
        {
            public const uint GENERIC_WRITE = 0x40000000, DELETE = 0x00010000, CREATE_ALWAYS = 2;
            public const uint FILE_ATTRIBUTE_NOT_CONTENT_INDEXED = 0x2000, FILE_FLAG_OVERLAPPED = 0x40000000, FILE_FLAG_DELETE_ON_CLOSE = 0x04000000;

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr CreateIoCompletionPort(SafeFileHandle file, IntPtr existing, UIntPtr key, uint threads);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool GetQueuedCompletionStatus(IntPtr port, out uint bytes, out UIntPtr key, out NativeOverlapped* overlapped, uint ms);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool ReadFile(SafeFileHandle file, byte* buffer, uint count, uint* read, NativeOverlapped* overlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool WriteFile(SafeFileHandle file, byte* buffer, uint count, uint* written, NativeOverlapped* overlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool CancelIoEx(SafeFileHandle file, NativeOverlapped* overlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool SetFilePointerEx(SafeFileHandle file, long distance, out long position, uint method);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool SetEndOfFile(SafeFileHandle file);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool CloseHandle(IntPtr handle);
        }
    }
}
