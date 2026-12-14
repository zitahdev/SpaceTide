using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    public sealed unsafe partial class NtfsMftScanner
    {
        const int QueuedReadBytes = 128 << 10;
        const int QueueDepth = 32;

        // With few gaps, large sequential reads have less overhead. A zero bitmap byte identifies
        // eight consecutive unused records. Count only complete bytes belonging to this index.
        bool HasReadGaps()
        {
            if (_bitmap == null) return false;
            int bytes = _records / 8;
            int empty = 0;
            for (int i = 0; i < bytes; i++)
                if (_bitmap[i] == 0) empty++;
            // A nearly empty index also finishes sooner on the ordinary plan. The exact transfer size is
            // known after planning. This upper bound avoids splitting a small read into smaller pieces.
            return empty >= (bytes + 15) / 16 && (long)(bytes - empty + 1) * 8 * _recSize >= (32L << 20);
        }

        // Each slot owns its buffer until Windows finishes the read and the worker finishes parsing it.
        // Consume in submission order so consecutive records stay together in each worker's name pool.
        void ReadQueued(Worker w, int depth, int stride)
        {
            var chunks = new Chunk[depth];
            var events = new EventWaitHandle[depth];
            var pending = new bool[depth];
            NativeOverlapped* operations = stackalloc NativeOverlapped[depth];
            using (var file = OpenData(overlapped: true))
            {
                try
                {
                    for (int i = 0; i < depth; i++)
                        events[i] = new EventWaitHandle(false, EventResetMode.ManualReset);

                    int head = 0, count = 0;
                    bool end = false;
                    while (!_ct.IsCancellationRequested && _error == null)
                    {
                        // reads already asked for finish meanwhile; their buffers wait here with the worker
                        _p.WaitWhilePaused(_ct);
#if TESTS
                        long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                        while (!end && count < depth)
                        {
                            int ci = Interlocked.Increment(ref _nextChunk);
                            if (ci >= _chunks.Length) { end = true; break; }
                            int slot = (head + count) % depth;
                            var chunk = chunks[slot] = _chunks[ci];
                            count++;
                            if (!DiskOffset(chunk, out long offset)) continue;

                            operations[slot] = new NativeOverlapped
                            {
                                OffsetLow = (int)offset, OffsetHigh = (int)(offset >> 32),
                                EventHandle = events[slot].SafeWaitHandle.DangerousGetHandle()
                            };
                            events[slot].Reset();
                            byte* target = (byte*)w.Buffer + slot * stride;
                            if (!Native.ReadFileAsync(file, target, (uint)chunk.Bytes, IntPtr.Zero, operations + slot) &&
                                Marshal.GetLastWin32Error() != 997) // ERROR_IO_PENDING
                                throw new ScanException("Could not queue an MFT read.");
                            pending[slot] = true;
                        }
                        if (count == 0) break;

                        var c = chunks[head];
                        byte* buffer = (byte*)w.Buffer + head * stride;
                        bool read;
                        if (pending[head])
                        {
                            read = Native.GetOverlappedResult(file, operations + head, out uint bytes, true) && bytes == (uint)c.Bytes;
                            pending[head] = false;
                        }
                        else
                        {
                            // A chunk crossing an extent boundary, or including a sparse extent, needs the full run-list reader.
                            read = ReadStream(w.Handle, _mftExtents, c.StreamOffset, c.Bytes, buffer);
                        }
#if TESTS
                        w.TRead += System.Diagnostics.Stopwatch.GetTimestamp() - start;
#endif
                        if (read) ParseChunk(w, c, buffer);
                        else Interlocked.Increment(ref _readErrors);
                        head = (head + 1) % depth;
                        count--;
                    }
                }
                finally
                {
                    // Cancellation, a short read, or a parsing exception can leave other reads in flight.
                    // Join those reads before releasing their events or returning the worker's buffer.
                    for (int i = 0; i < depth; i++)
                    {
                        if (pending[i]) Native.GetOverlappedResult(file, operations + i, out _, true);
                        events[i]?.Dispose();
                    }
                }
            }
        }

        // A malformed run list can describe the same bytes twice. Only use the single-extent shortcut when
        // it agrees with ReadStream's coverage check for every chunk.
        bool OrderedExtents()
        {
            long end = 0;
            foreach (var run in _mftExtents)
            {
                if (run.Vcn < end || run.Clusters <= 0 || run.Vcn > long.MaxValue / _clusterSize - run.Clusters) return false;
                end = run.Vcn + run.Clusters;
            }
            return true;
        }

        bool DiskOffset(Chunk c, out long offset)
        {
            foreach (var run in _mftExtents)
            {
                long start = run.Vcn * _clusterSize;
                if (c.StreamOffset < start) break;
                if (run.Lcn < 0 || c.StreamOffset + c.Bytes > start + run.Clusters * _clusterSize) continue;
                offset = _dataBase + run.Lcn * _clusterSize + (c.StreamOffset - start);
                return true;
            }
            offset = 0;
            return false;
        }
    }
}
