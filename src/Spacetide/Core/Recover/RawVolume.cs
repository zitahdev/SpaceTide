using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// A mounted volume's sectors, read-only, through Windows (administrator rights required).  One handle and one
    /// read at a time: listing deleted entries reads far less than a scan does, so the scan's faster route - the disk
    /// under the volume, many reads at once (FatScanner) - is not needed here, and through the volume a BitLocker
    /// drive reads decrypted.  A volume opened without Windows' cache is read in whole sectors into aligned memory,
    /// so each read is widened to whole 4 KB pieces and the part asked for copied out.
    /// </summary>
    public sealed unsafe class RawVolume : IDisposable
    {
        const int Align = 4096, Chunk = 1 << 20;
        readonly SafeFileHandle _h;
        readonly IntPtr _buf;
        readonly object _lock = new object();

        public long BytesRead;
        public int Reads;

        public RawVolume(char letter)
        {
            _h = Native.CreateFileW(@"\\.\" + letter + ":", Native.GENERIC_READ, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero);
            if (_h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                _h.Dispose();
                throw new IOException(err == 5 ? "access denied opening the drive (administrator rights are required)" : "could not open the drive (error " + err + ")");
            }
            _buf = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(Chunk + Align), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (_buf == IntPtr.Zero) { _h.Dispose(); throw new OutOfMemoryException(); }
        }

        /// <summary>Fills <paramref name="buffer"/>[0..count) from <paramref name="offset"/> on the volume.</summary>
        public void Read(long offset, byte[] buffer, int count)
        {
            lock (_lock)
            {
                int done = 0;
                while (done < count)
                {
                    long at = offset + done, start = at / Align * Align;
                    int skip = (int)(at - start), want = Math.Min(count - done, Chunk - skip);
                    int len = (skip + want + Align - 1) / Align * Align, got = 0;
                    while (got < len)
                    {
                        long o = start + got;
                        var ov = new NativeOverlapped { OffsetLow = (int)(o & 0xFFFFFFFF), OffsetHigh = (int)(o >> 32) };
                        if (!Native.ReadFile(_h, (byte*)_buf + got, (uint)(len - got), out uint n, &ov) || n == 0) break;
                        got += (int)n;
                    }
                    if (got < skip + want) throw new IOException($"the drive could not be read at {at:N0}");
                    Marshal.Copy(_buf + skip, buffer, done, want);
                    done += want;
                    BytesRead += want;
                    Reads++;
                }
            }
        }

        public void Dispose()
        {
            Native.VirtualFree(_buf, UIntPtr.Zero, Native.MEM_RELEASE);
            _h.Dispose();
        }
    }
}
