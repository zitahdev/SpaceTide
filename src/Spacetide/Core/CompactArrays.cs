using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// Lossless 64-bit size array stored in 32 bits per entry inside a <see cref="NativeArray{T}"/>: bit 31 = 0 holds
    /// exact bytes below 2 GiB (over 99.9% of files), bits 31:30 = 10 hold exact 4 KiB multiples up to 4 TiB (100% of
    /// cluster-aligned on-disk sizes and folder totals below 4 TiB), and bits 31:30 = 11 index a rare overflow table
    /// for all remaining 64-bit values.
    /// </summary>
    public sealed unsafe class CompactLongs
    {
        internal const uint HighBit = 0x80000000u;
        internal const uint OverflowBit = 0x40000000u;
        internal const uint OverflowTag = 0xC0000000u;
        internal const uint IndexMask = 0x3FFFFFFFu;
        internal const long MaxInline = 0x7FFFFFFFL;         // 2,147,483,647 bytes (~2 GiB)
        internal const ulong MaxInline4K = 0x3FFFFFFFUL << 12; // 4,398,046,507,008 bytes (~4 TiB)

        internal readonly NativeArray<uint> LoBuf;
        internal readonly uint* Lo;
        public readonly int Length;
        internal long[] Hi;
        internal int HiCount;
        readonly object _growLock = new object();

        CompactLongs(NativeArray<uint> loBuf, long[] hi, int hiCount)
        {
            LoBuf = loBuf;
            Lo = loBuf.Ptr;
            Length = loBuf.Length;
            Hi = hi;
            HiCount = hiCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool TryEncodeInline(long value, out uint raw)
        {
            ulong u = (ulong)value;
            if (u <= MaxInline) { raw = (uint)u; return true; }
            if ((u & 0xFFFUL) == 0 && u <= MaxInline4K) { raw = HighBit | (uint)(u >> 12); return true; }
            raw = 0;
            return false;
        }

        public long this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                uint v = Lo[i];
                if ((v & HighBit) == 0) return v;
                if ((v & OverflowBit) == 0) return (long)(v & IndexMask) << 12;
                return Hi[v & IndexMask];
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                uint cur = Lo[i];
                if ((cur & OverflowTag) != OverflowTag)
                {
                    if (TryEncodeInline(value, out uint raw)) { Lo[i] = raw; return; }
                    SetOverflow(i, value);
                }
                else
                {
                    Hi[cur & IndexMask] = value;
                }
            }
        }

        void SetOverflow(int i, long value)
        {
            // Publish the expanded overflow table before storing the overflow tag so concurrent readers never observe an out-of-range slot.
            lock (_growLock)
            {
                uint cur = Lo[i];
                if ((cur & OverflowTag) == OverflowTag)
                {
                    Hi[cur & IndexMask] = value;
                    return;
                }
                int slot = HiCount;
                var hi = Hi;
                if (hi == null)
                {
                    hi = new long[64];
                    Volatile.Write(ref Hi, hi);
                }
                else if (slot >= hi.Length)
                {
                    var bigger = new long[Math.Max(64, hi.Length * 2)];
                    Array.Copy(hi, bigger, slot);
                    Volatile.Write(ref Hi, bigger);
                    hi = bigger;
                }
                hi[slot] = value;
                HiCount = slot + 1;
                Volatile.Write(ref Lo[i], OverflowTag | (uint)slot);
            }
        }

        /// <summary>Thread-safe write used by parallel tree building and copy passes.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetParallel(int i, long value)
        {
            uint cur = Lo[i];
            if ((cur & OverflowTag) != OverflowTag)
            {
                if (TryEncodeInline(value, out uint raw)) { Lo[i] = raw; return; }
                SetOverflow(i, value);
            }
            else
            {
                lock (_growLock) Hi[cur & IndexMask] = value;
            }
        }

        /// <summary>Commits a batch of overflow writes on one thread between parallel BFS levels with zero lock contention.</summary>
        internal void ApplyOverflowBatch(List<(int Index, long Value)> batch)
        {
            if (batch == null || batch.Count == 0) return;
            uint* lo = Lo;
            int need = HiCount + batch.Count;
            var hi = Hi;
            if (hi == null)
            {
                hi = Hi = new long[Math.Max(64, need)];
            }
            else if (need > hi.Length)
            {
                int cap = hi.Length;
                while (cap < need) cap = Math.Max(64, cap * 2);
                Array.Resize(ref hi, cap);
                Hi = hi;
            }
            int hc = HiCount;
            for (int k = 0; k < batch.Count; k++)
            {
                var item = batch[k];
                int idx = item.Index;
                uint cur = lo[idx];
                if ((cur & OverflowTag) == OverflowTag)
                {
                    hi[cur & IndexMask] = item.Value;
                }
                else
                {
                    int slot = hc++;
                    hi[slot] = item.Value;
                    lo[idx] = OverflowTag | (uint)slot;
                }
            }
            HiCount = hc;
        }

        internal void TrimOverflow()
        {
            if (Hi != null && Hi.Length != HiCount)
            {
                if (HiCount == 0) Hi = null;
                else if (Hi.Length - HiCount > 4096 && HiCount * 4 < Hi.Length * 3) Array.Resize(ref Hi, HiCount);
            }
        }

        internal static CompactLongs Allocate(int count, bool preferFileBacked = true) =>
            new CompactLongs(NativeArray<uint>.Allocate(count, preferFileBacked), null, 0);

        internal static CompactLongs FromRaw(NativeArray<uint> loBuf, long[] hi)
        {
            int hc = hi?.Length ?? 0;
            return new CompactLongs(loBuf, hc == 0 ? null : hi, hc);
        }

        internal static void ValidateRaw(NativeArray<uint> loBuf, long[] hi)
        {
            uint* lo = loBuf.Ptr;
            int len = loBuf.Length;
            uint hc = (uint)(hi?.Length ?? 0);
            if (hc == 0)
            {
                for (int i = 0; i < len; i++)
                    if ((lo[i] & OverflowTag) == OverflowTag)
                        throw new System.IO.InvalidDataException("Invalid cached size index.");
                return;
            }
            for (int i = 0; i < len; i++)
            {
                uint v = lo[i];
                if ((v & OverflowTag) == OverflowTag && (v & IndexMask) >= hc)
                    throw new System.IO.InvalidDataException("Invalid cached size index.");
            }
        }

        internal static CompactLongs From(long* src, int count, NativeArray<uint> dstLo, NativeGrowBuffer<long> source = null)
        {
            if (count == 0) return new CompactLongs(dstLo, null, 0);
            if (count < 65536)
            {
                uint* lo = dstLo.Ptr;
                List<(int Index, long Value)> big = null;
                for (int i = 0; i < count; i++)
                {
                    long v = src[i];
                    if (TryEncodeInline(v, out uint raw)) lo[i] = raw;
                    else (big ??= new List<(int, long)>()).Add((i, v));
                }
                if (big == null) return new CompactLongs(dstLo, null, 0);
                var hi = new long[big.Count];
                for (int k = 0; k < big.Count; k++)
                {
                    lo[big[k].Index] = OverflowTag | (uint)k;
                    hi[k] = big[k].Value;
                }
                return new CompactLongs(dstLo, hi, hi.Length);
            }
            IntPtr srcInt = (IntPtr)src;
            var parts = new ConcurrentBag<List<(int Index, long Value)>>();
            Parallel.ForEach(Partitioner.Create(0, count, 1 << 16), () => (List<(int, long)>)null, (range, state, local) =>
            {
                long* sp = (long*)srcInt;
                uint* lo = dstLo.Ptr;
                for (int i = range.Item1; i < range.Item2; i++)
                {
                    long v = sp[i];
                    if (TryEncodeInline(v, out uint raw)) lo[i] = raw;
                    else (local ??= new List<(int, long)>()).Add((i, v));
                }
                source?.ReleasePages(range.Item1, range.Item2 - range.Item1);
                return local;
            }, local => { if (local != null) parts.Add(local); });
            if (parts.IsEmpty) return new CompactLongs(dstLo, null, 0);
            int totalBig = 0;
            foreach (var list in parts) totalBig += list.Count;
            var merged = new long[totalBig];
            uint* dstPtr = dstLo.Ptr;
            int at = 0;
            foreach (var list in parts)
                for (int k = 0; k < list.Count; k++)
                {
                    dstPtr[list[k].Index] = OverflowTag | (uint)at;
                    merged[at++] = list[k].Value;
                }
            return new CompactLongs(dstLo, merged, merged.Length);
        }

        internal static CompactLongs From(long[] src, int count, NativeArray<uint> dstLo = null)
        {
            dstLo ??= NativeArray<uint>.Allocate(count);
            if (count == 0) return new CompactLongs(dstLo, null, 0);
            fixed (long* sp = src) return From(sp, count, dstLo);
        }

        internal static CompactLongs FromPacked(uint* srcLo, long[] srcHi, int srcHiCount, int count, NativeArray<uint> dstLo)
        {
            if (count > 0) NativeArray<uint>.CopyMemory(srcLo, dstLo.Ptr, (long)count * sizeof(uint));
            long[] hi = null;
            if (srcHiCount > 0 && srcHi != null)
            {
                hi = new long[srcHiCount];
                Array.Copy(srcHi, hi, srcHiCount);
            }
            return new CompactLongs(dstLo, hi, hi?.Length ?? 0);
        }

        internal CompactLongs Clone(NativeArray<uint> dstLo = null)
        {
            var loBuf = dstLo ?? LoBuf.Clone();
            if (dstLo != null && Length > 0) LoBuf.CopyTo(loBuf, Length);
            long[] hi = null;
            int hc = HiCount;
            if (hc > 0)
            {
                hi = new long[hc];
                Array.Copy(Hi, hi, hc);
            }
            return new CompactLongs(loBuf, hi, hc);
        }

        /// <summary>Resets directory slots to zero on a fresh clone prior to rebuilding filtered subtree totals.</summary>
        internal void ZeroMasked(ushort* flagsLo, ushort mask)
        {
            uint* lo = Lo;
            int n = Length;
            bool touchedHi = false;
            for (int i = 0; i < n; i++)
            {
                if ((flagsLo[i] & mask) != 0)
                {
                    if ((lo[i] & OverflowTag) == OverflowTag) touchedHi = true;
                    lo[i] = 0;
                }
            }
            if (touchedHi && HiCount > 0)
            {
                var used = new List<(int Index, long Value)>();
                var hi = Hi;
                for (int i = 0; i < n; i++)
                {
                    uint v = lo[i];
                    if ((v & OverflowTag) == OverflowTag) used.Add((i, hi[v & IndexMask]));
                }
                if (used.Count == 0) { Hi = null; HiCount = 0; }
                else
                {
                    var compacted = new long[used.Count];
                    for (int k = 0; k < used.Count; k++)
                    {
                        lo[used[k].Index] = OverflowTag | (uint)k;
                        compacted[k] = used[k].Value;
                    }
                    Hi = compacted;
                    HiCount = compacted.Length;
                }
            }
        }

        internal void CopyTo(long[] dst, int count)
        {
            if (count <= 0) return;
            fixed (long* dp = dst) CopyTo(dp, count);
        }

        internal void CopyTo(long* dst, int count)
        {
            uint* lo = Lo;
            var hi = Hi;
            if (hi == null)
            {
                for (int i = 0; i < count; i++)
                {
                    uint v = lo[i];
                    dst[i] = (v & HighBit) == 0 ? v : ((long)(v & IndexMask) << 12);
                }
                return;
            }
            for (int i = 0; i < count; i++)
            {
                uint v = lo[i];
                dst[i] = (v & HighBit) == 0 ? v : (v & OverflowBit) == 0 ? ((long)(v & IndexMask) << 12) : hi[v & IndexMask];
            }
        }
    }

    /// <summary>
    /// Lossless <see cref="NodeFlags"/> array stored as 16-bit flags (<see cref="NativeArray{T}"/> of <see cref="ushort"/>)
    /// plus a lazy 1-bit-per-node bitset for <see cref="NodeFlags.Junction"/> (bit 16).
    /// </summary>
    public sealed unsafe class CompactFlags
    {
        const uint JunctionBit = (uint)NodeFlags.Junction; // 1u << 16

        internal readonly NativeArray<ushort> LoBuf;
        internal readonly ushort* Lo;
        public readonly int Length;
        internal NativeArray<uint> JunctionBuf; // null when no node has NodeFlags.Junction
        internal uint* JunctionBits;
        readonly object _junctionLock = new object();

        CompactFlags(NativeArray<ushort> loBuf, NativeArray<uint> junctionBuf)
        {
            LoBuf = loBuf;
            Lo = loBuf.Ptr;
            Length = loBuf.Length;
            JunctionBuf = junctionBuf;
            JunctionBits = junctionBuf != null ? junctionBuf.Ptr : null;
        }

        public NodeFlags this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                uint v = Lo[i];
                uint* j = JunctionBits;
                if (j != null && (j[i >> 5] & (1u << (i & 31))) != 0) v |= JunctionBit;
                return (NodeFlags)v;
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                uint v = (uint)value;
                Lo[i] = (ushort)v;
                if ((v & JunctionBit) != 0) SetJunction(i);
                else if (JunctionBits != null) ClearJunction(i);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Has(int i, NodeFlags mask)
        {
            uint m = (uint)mask;
            if ((Lo[i] & (ushort)m) != 0) return true;
            if ((m & JunctionBit) == 0) return false;
            uint* j = JunctionBits;
            return j != null && (j[i >> 5] & (1u << (i & 31))) != 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetParallel(int i, NodeFlags value)
        {
            uint v = (uint)value;
            Lo[i] = (ushort)v;
            if ((v & JunctionBit) != 0) SetJunctionParallel(i);
        }

        void SetJunction(int i)
        {
            if (JunctionBuf == null)
            {
                var j = NativeArray<uint>.Allocate((Length + 31) >> 5, preferFileBacked: false);
                JunctionBits = j.Ptr;
                Volatile.Write(ref JunctionBuf, j);
            }
            JunctionBits[i >> 5] |= 1u << (i & 31);
        }

        void SetJunctionParallel(int i)
        {
            lock (_junctionLock)
            {
                if (JunctionBuf == null)
                {
                    var j = NativeArray<uint>.Allocate((Length + 31) >> 5, preferFileBacked: false);
                    JunctionBits = j.Ptr;
                    Volatile.Write(ref JunctionBuf, j);
                }
                JunctionBits[i >> 5] |= 1u << (i & 31);
            }
        }

        void ClearJunction(int i)
        {
            uint* j = JunctionBits;
            if (j != null) j[i >> 5] &= ~(1u << (i & 31));
        }

        internal static CompactFlags Allocate(int count, bool preferFileBacked = true) =>
            new CompactFlags(NativeArray<ushort>.Allocate(count, preferFileBacked), null);

        internal static CompactFlags FromRaw(NativeArray<ushort> loBuf, NativeArray<uint> junctionBuf) =>
            new CompactFlags(loBuf, junctionBuf);

        internal static CompactFlags From(NodeFlags* src, int count, NativeArray<ushort> dstLo, NativeArray<uint> dstJunc = null)
        {
            NativeArray<uint> junc = dstJunc;
            if (count < 65536)
            {
                ushort* lo = dstLo.Ptr;
                for (int i = 0; i < count; i++)
                {
                    uint v = (uint)src[i];
                    lo[i] = (ushort)v;
                    if ((v & JunctionBit) != 0)
                    {
                        junc ??= NativeArray<uint>.Allocate((count + 31) >> 5, preferFileBacked: false);
                        junc.Ptr[i >> 5] |= 1u << (i & 31);
                    }
                }
                return new CompactFlags(dstLo, junc);
            }
            var juncLock = new object();
            IntPtr srcInt = (IntPtr)src;
            int chunk = 65536;
            Parallel.For(0, (count + chunk - 1) / chunk, part =>
            {
                NodeFlags* sp = (NodeFlags*)srcInt;
                ushort* lo = dstLo.Ptr;
                int from = part * chunk, to = Math.Min(count, from + chunk);
                for (int i = from; i < to; i++)
                {
                    uint v = (uint)sp[i];
                    lo[i] = (ushort)v;
                    if ((v & JunctionBit) != 0)
                    {
                        var j = Volatile.Read(ref junc);
                        if (j == null)
                        {
                            lock (juncLock)
                                j = junc ?? (junc = NativeArray<uint>.Allocate((count + 31) >> 5, preferFileBacked: false));
                        }
                        j.Ptr[i >> 5] |= 1u << (i & 31);
                    }
                }
            });
            return new CompactFlags(dstLo, junc);
        }

        /// <summary>Compacts flags and builds the directory rank index in a single parallel pass directly into an arena.</summary>
        internal static CompactFlags FromAndIndex(NodeFlags* src, int count, NativeArray<ushort> dstLo,
            NativeArray<uint> dstJunc, NativeArray<DirIndex.Chunk> dstChunks, out DirIndex dirIndex)
        {
            int numChunks = (count + 63) >> 6;
            var chunksBuf = dstChunks ?? NativeArray<DirIndex.Chunk>.Allocate(numChunks, preferFileBacked: false);
            const uint DirFlag = (uint)NodeFlags.Directory;
            NativeArray<uint> junc = dstJunc;
            if (numChunks < 1024)
            {
                ushort* lo = dstLo.Ptr;
                DirIndex.Chunk* chunks = chunksBuf.Ptr;
                uint* jp = junc != null ? junc.Ptr : null;
                int rank = 0;
                for (int c = 0; c < numChunks; c++)
                {
                    int start = c << 6, end = Math.Min(start + 64, count);
                    ulong bits = 0;
                    for (int i = start; i < end; i++)
                    {
                        uint v = (uint)src[i];
                        lo[i] = (ushort)v;
                        if ((v & DirFlag) != 0) bits |= 1UL << (i - start);
                        if ((v & JunctionBit) != 0)
                        {
                            if (jp == null)
                            {
                                junc = NativeArray<uint>.Allocate((count + 31) >> 5, preferFileBacked: false);
                                jp = junc.Ptr;
                            }
                            jp[i >> 5] |= 1u << (i & 31);
                        }
                    }
                    chunks[c] = new DirIndex.Chunk { Bits = bits, Rank = rank };
                    rank += DirIndex.PopCount64(bits);
                }
                dirIndex = new DirIndex(chunksBuf, count, rank);
                return new CompactFlags(dstLo, junc);
            }
            var juncLock = new object();
            IntPtr srcInt = (IntPtr)src;
            Parallel.ForEach(Partitioner.Create(0, numChunks, 1024), range =>
            {
                NodeFlags* sp = (NodeFlags*)srcInt;
                ushort* lo = dstLo.Ptr;
                DirIndex.Chunk* cp = chunksBuf.Ptr;
                uint* jp = junc != null ? junc.Ptr : null;
                for (int c = range.Item1; c < range.Item2; c++)
                {
                    int start = c << 6, end = Math.Min(start + 64, count);
                    ulong bits = 0;
                    for (int i = start; i < end; i++)
                    {
                        uint v = (uint)sp[i];
                        lo[i] = (ushort)v;
                        if ((v & DirFlag) != 0) bits |= 1UL << (i - start);
                        if ((v & JunctionBit) != 0)
                        {
                            if (jp == null)
                            {
                                var j = Volatile.Read(ref junc);
                                if (j == null)
                                {
                                    lock (juncLock)
                                        j = junc ?? (junc = NativeArray<uint>.Allocate((count + 31) >> 5, preferFileBacked: false));
                                }
                                jp = j.Ptr;
                            }
                            jp[i >> 5] |= 1u << (i & 31);
                        }
                    }
                    cp[c] = new DirIndex.Chunk { Bits = bits, Rank = DirIndex.PopCount64(bits) };
                }
            });
            DirIndex.Chunk* all = chunksBuf.Ptr;
            int total = 0;
            for (int c = 0; c < numChunks; c++)
            {
                int pop = all[c].Rank;
                all[c].Rank = total;
                total += pop;
            }
            dirIndex = new DirIndex(chunksBuf, count, total);
            return new CompactFlags(dstLo, junc);
        }

        internal CompactFlags Clone(NativeArray<ushort> dstLo = null, NativeArray<uint> dstJunc = null)
        {
            var loBuf = dstLo ?? LoBuf.Clone();
            if (dstLo != null && Length > 0) LoBuf.CopyTo(loBuf, Length);
            NativeArray<uint> jBuf = null;
            if (JunctionBuf != null)
            {
                jBuf = dstJunc ?? JunctionBuf.Clone(preferFileBacked: false);
                if (dstJunc != null) JunctionBuf.CopyTo(jBuf, JunctionBuf.Length);
            }
            return new CompactFlags(loBuf, jBuf);
        }

        internal void CopyTo(NodeFlags[] dst, int count)
        {
            if (count <= 0) return;
            fixed (NodeFlags* dp = dst) CopyTo(dp, count);
        }

        internal void CopyTo(NodeFlags* dst, int count)
        {
            ushort* lo = Lo;
            uint* j = JunctionBits;
            if (j == null)
            {
                for (int i = 0; i < count; i++) dst[i] = (NodeFlags)lo[i];
                return;
            }
            for (int i = 0; i < count; i++)
            {
                uint v = lo[i];
                if ((j[i >> 5] & (1u << (i & 31))) != 0) v |= JunctionBit;
                dst[i] = (NodeFlags)v;
            }
        }
    }

    /// <summary>
    /// Lossless filename length array stored as 1 byte per entry inside a <see cref="NativeArray{T}"/> plus a lazy
    /// dictionary for rare lengths &gt;= 255 (such as multi-location root paths).
    /// </summary>
    public sealed unsafe class CompactLengths
    {
        internal readonly NativeArray<byte> LoBuf;
        internal readonly byte* Lo;
        public readonly int Length;
        internal Dictionary<int, ushort> Overflow;
        readonly object _lock = new object();

        CompactLengths(NativeArray<byte> loBuf, Dictionary<int, ushort> overflow)
        {
            LoBuf = loBuf;
            Lo = loBuf.Ptr;
            Length = loBuf.Length;
            Overflow = overflow;
        }

        public ushort this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                byte b = Lo[i];
                return b != 255 ? b : Overflow[i];
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                if (value < 255)
                {
                    if (Lo[i] == 255 && Overflow != null) Overflow.Remove(i);
                    Lo[i] = (byte)value;
                }
                else
                {
                    Lo[i] = 255;
                    (Overflow ??= new Dictionary<int, ushort>())[i] = value;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetParallel(int i, ushort value)
        {
            if (value < 255) { Lo[i] = (byte)value; return; }
            lock (_lock)
            {
                Lo[i] = 255;
                (Overflow ??= new Dictionary<int, ushort>())[i] = value;
            }
        }

        internal static CompactLengths Allocate(int count, bool preferFileBacked = true) =>
            new CompactLengths(NativeArray<byte>.Allocate(count, preferFileBacked), null);

        internal static CompactLengths FromRaw(NativeArray<byte> loBuf, Dictionary<int, ushort> overflow) =>
            new CompactLengths(loBuf, overflow != null && overflow.Count > 0 ? overflow : null);

        internal static CompactLengths From(ushort[] src, int count, NativeArray<byte> dstLo = null)
        {
            dstLo ??= NativeArray<byte>.Allocate(count, preferFileBacked: false);
            if (count == 0) return new CompactLengths(dstLo, null);
            fixed (ushort* sp = src) return From(sp, count, dstLo);
        }

        internal static CompactLengths From(ushort* src, int count, NativeArray<byte> dstLo)
        {
            if (count == 0) return new CompactLengths(dstLo, null);
            if (count < 65536)
            {
                byte* lo = dstLo.Ptr;
                Dictionary<int, ushort> hi = null;
                for (int i = 0; i < count; i++)
                {
                    ushort v = src[i];
                    if (v < 255) lo[i] = (byte)v;
                    else
                    {
                        lo[i] = 255;
                        (hi ??= new Dictionary<int, ushort>())[i] = v;
                    }
                }
                return new CompactLengths(dstLo, hi);
            }
            IntPtr srcInt = (IntPtr)src;
            var parts = new ConcurrentBag<List<(int Index, ushort Value)>>();
            Parallel.ForEach(Partitioner.Create(0, count, 1 << 16), () => (List<(int, ushort)>)null, (range, state, local) =>
            {
                ushort* sp = (ushort*)srcInt;
                byte* lo = dstLo.Ptr;
                for (int i = range.Item1; i < range.Item2; i++)
                {
                    ushort v = sp[i];
                    if (v < 255) lo[i] = (byte)v;
                    else
                    {
                        lo[i] = 255;
                        (local ??= new List<(int, ushort)>()).Add((i, v));
                    }
                }
                return local;
            }, local => { if (local != null) parts.Add(local); });
            if (parts.IsEmpty) return new CompactLengths(dstLo, null);
            var dict = new Dictionary<int, ushort>();
            foreach (var list in parts)
                foreach (var item in list) dict[item.Index] = item.Value;
            return new CompactLengths(dstLo, dict);
        }

        internal void CopyTo(ushort[] dst, int count)
        {
            if (count <= 0) return;
            fixed (ushort* dp = dst) CopyTo(dp, count);
        }

        internal void CopyTo(ushort* dst, int count)
        {
            byte* lo = Lo;
            var hi = Overflow;
            if (hi == null)
            {
                for (int i = 0; i < count; i++) dst[i] = lo[i];
                return;
            }
            for (int i = 0; i < count; i++)
            {
                byte b = lo[i];
                dst[i] = b != 255 ? b : hi[i];
            }
        }
    }

    /// <summary>
    /// Lossless 64-bit file identifier array storing the low 32-bit record number and 16-bit sequence number
    /// in 6 bytes per entry inside native buffers, with a lazy overflow dictionary for any value using bits 32..47.
    /// </summary>
    public sealed unsafe class CompactFileIds
    {
        const ulong MidMask = 0x0000FFFF00000000UL;

        internal readonly NativeArray<uint> LoBuf;
        internal readonly uint* Lo;
        internal readonly NativeArray<ushort> SeqBuf;
        internal readonly ushort* Seq;
        public readonly int Length;
        internal Dictionary<int, long> Overflow;

        CompactFileIds(NativeArray<uint> loBuf, NativeArray<ushort> seqBuf, Dictionary<int, long> overflow)
        {
            LoBuf = loBuf;
            Lo = loBuf.Ptr;
            SeqBuf = seqBuf;
            Seq = seqBuf.Ptr;
            Length = loBuf.Length;
            Overflow = overflow;
        }

        public long this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var hi = Overflow;
                if (hi != null && hi.TryGetValue(i, out long full)) return full;
                return ((long)Seq[i] << 48) | Lo[i];
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                ulong u = (ulong)value;
                Lo[i] = (uint)u;
                Seq[i] = (ushort)(u >> 48);
                if ((u & MidMask) != 0)
                    (Overflow ??= new Dictionary<int, long>())[i] = value;
                else if (Overflow != null)
                    Overflow.Remove(i);
            }
        }

        internal static CompactFileIds FromRaw(NativeArray<uint> loBuf, NativeArray<ushort> seqBuf, Dictionary<int, long> overflow) =>
            new CompactFileIds(loBuf, seqBuf, overflow != null && overflow.Count > 0 ? overflow : null);

        internal static CompactFileIds From(long* src, int count, NativeArray<uint> dstLo, NativeArray<ushort> dstSeq)
        {
            if (count == 0) return new CompactFileIds(dstLo, dstSeq, null);
            if (count < 65536)
            {
                uint* lo = dstLo.Ptr;
                ushort* seq = dstSeq.Ptr;
                Dictionary<int, long> hi = null;
                for (int i = 0; i < count; i++)
                {
                    ulong u = (ulong)src[i];
                    lo[i] = (uint)u;
                    seq[i] = (ushort)(u >> 48);
                    if ((u & MidMask) != 0) (hi ??= new Dictionary<int, long>())[i] = src[i];
                }
                return new CompactFileIds(dstLo, dstSeq, hi);
            }
            IntPtr srcInt = (IntPtr)src;
            var parts = new ConcurrentBag<List<(int Index, long Value)>>();
            Parallel.ForEach(Partitioner.Create(0, count, 1 << 16), () => (List<(int, long)>)null, (range, state, local) =>
            {
                long* sp = (long*)srcInt;
                uint* lo = dstLo.Ptr;
                ushort* seq = dstSeq.Ptr;
                for (int i = range.Item1; i < range.Item2; i++)
                {
                    ulong u = (ulong)sp[i];
                    lo[i] = (uint)u;
                    seq[i] = (ushort)(u >> 48);
                    if ((u & MidMask) != 0) (local ??= new List<(int, long)>()).Add((i, sp[i]));
                }
                return local;
            }, local => { if (local != null) parts.Add(local); });
            if (parts.IsEmpty) return new CompactFileIds(dstLo, dstSeq, null);
            var dict = new Dictionary<int, long>();
            foreach (var list in parts)
                foreach (var item in list) dict[item.Index] = item.Value;
            return new CompactFileIds(dstLo, dstSeq, dict);
        }

        internal void CopyTo(long[] dst, int count)
        {
            if (count <= 0) return;
            fixed (long* dp = dst) CopyTo(dp, count);
        }

        internal void CopyTo(long* dst, int count)
        {
            uint* lo = Lo;
            ushort* seq = Seq;
            var hi = Overflow;
            for (int i = 0; i < count; i++)
                dst[i] = ((long)seq[i] << 48) | lo[i];
            if (hi != null)
                foreach (var kv in hi)
                    if (kv.Key < count) dst[kv.Key] = kv.Value;
        }
    }

    /// <summary>
    /// Maps sparse node IDs (0..Count-1) to dense directory slots (0..DirCount-1) in 0.25 bytes/entry (16x smaller than
    /// int[Count]): 64 directory bits plus their cumulative popcount packed into one 16-byte cache-aligned chunk.
    /// </summary>
    public sealed unsafe class DirIndex
    {
        internal struct Chunk
        {
            public ulong Bits;
            public int Rank;
        }

        internal readonly NativeArray<Chunk> ChunksBuf;
        internal readonly Chunk* Chunks;
        public readonly int Count;
        public readonly int DirCount;

        internal DirIndex(NativeArray<Chunk> chunksBuf, int count, int dirCount)
        {
            ChunksBuf = chunksBuf;
            Chunks = chunksBuf.Ptr;
            Count = count;
            DirCount = dirCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int PopCount64(ulong v)
        {
            v -= (v >> 1) & 0x5555555555555555UL;
            v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
            return (int)((((v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL) * 0x0101010101010101UL) >> 56);
        }

        /// <summary>Dense slot 0..DirCount-1 if <paramref name="id"/> is a directory, or -1 if it is not.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int SlotOf(int id)
        {
            Chunk c = Chunks[id >> 6];
            int bit = id & 63;
            ulong bits = c.Bits;
            if (((bits >> bit) & 1UL) == 0) return -1;
            return c.Rank + PopCount64(bits & ((1UL << bit) - 1UL));
        }

        /// <summary>Dense slot 0..DirCount-1 when the caller already knows <paramref name="id"/> is a directory.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DirSlotOf(int id)
        {
            Chunk c = Chunks[id >> 6];
            return c.Rank + PopCount64(c.Bits & ((1UL << (id & 63)) - 1UL));
        }

        internal static DirIndex Build(NativeArray<ushort> flagsLoBuf, int n, NativeArray<Chunk> dstChunks = null) =>
            Build(flagsLoBuf.Ptr, n, dstChunks);

        internal static DirIndex Build(ushort* flagsLo, int n, NativeArray<Chunk> dstChunks = null)
        {
            int numChunks = (n + 63) >> 6;
            var chunksBuf = dstChunks ?? NativeArray<Chunk>.Allocate(numChunks, preferFileBacked: false);
            Chunk* chunks = chunksBuf.Ptr;
            const ushort DirFlag = (ushort)NodeFlags.Directory;
            if (numChunks < 1024)
            {
                int rank = 0;
                for (int c = 0; c < numChunks; c++)
                {
                    int start = c << 6, end = Math.Min(start + 64, n);
                    ulong bits = 0;
                    for (int i = start; i < end; i++)
                        if ((flagsLo[i] & DirFlag) != 0) bits |= 1UL << (i - start);
                    chunks[c] = new Chunk { Bits = bits, Rank = rank };
                    rank += PopCount64(bits);
                }
                return new DirIndex(chunksBuf, n, rank);
            }
            IntPtr flInt = (IntPtr)flagsLo;
            Parallel.ForEach(Partitioner.Create(0, numChunks, 1024), range =>
            {
                ushort* fl = (ushort*)flInt;
                Chunk* cp = chunksBuf.Ptr;
                for (int c = range.Item1; c < range.Item2; c++)
                {
                    int start = c << 6, end = Math.Min(start + 64, n);
                    ulong bits = 0;
                    for (int i = start; i < end; i++)
                        if ((fl[i] & DirFlag) != 0) bits |= 1UL << (i - start);
                    cp[c] = new Chunk { Bits = bits, Rank = PopCount64(bits) };
                }
            });
            int total = 0;
            for (int c = 0; c < numChunks; c++)
            {
                int pop = chunks[c].Rank;
                chunks[c].Rank = total;
                total += pop;
            }
            return new DirIndex(chunksBuf, n, total);
        }
    }

    /// <summary>
    /// Directory-only integer property view over a dense native array indexed by <see cref="FileTree"/>'s folder rank index.
    /// Returns 0 for files without allocating per-file storage.
    /// </summary>
    public sealed unsafe class DirIntMap
    {
        internal readonly DirIndex Index;
        internal readonly NativeArray<int> ValuesBuf;
        internal readonly int* Values;

        internal DirIntMap(DirIndex index, NativeArray<int> valuesBuf)
        {
            Index = index;
            ValuesBuf = valuesBuf;
            Values = valuesBuf.Ptr;
        }

        public int Length => Index.Count;

        public int this[int id]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                int s = Index.SlotOf(id);
                return s >= 0 ? Values[s] : 0;
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal set
            {
                int s = Index.SlotOf(id);
                if (s >= 0) Values[s] = value;
            }
        }

        internal int FindIndex(Predicate<int> match)
        {
            var index = Index;
            int* values = Values;
            int n = index.Count;
            bool zeroMatches = match(0);
            for (int i = 0; i < n; i++)
            {
                int s = index.SlotOf(i);
                if (s >= 0) { if (match(values[s])) return i; }
                else if (zeroMatches) return i;
            }
            return -1;
        }
    }

    /// <summary>
    /// Recent-bytes view storing subtotals only for directories (in <see cref="CompactLongs"/>) while computing file
    /// values on demand from <see cref="FileTree.Modified"/> and <see cref="FileTree.Alloc"/>.
    /// </summary>
    public sealed class RecentView
    {
        readonly FileTree _tree;
        internal readonly DirIndex Index;
        internal readonly CompactLongs DirValues;

        internal RecentView(FileTree tree, DirIndex index, CompactLongs dirValues)
        {
            _tree = tree;
            Index = index;
            DirValues = dirValues;
        }

        public long this[int id]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                int s = Index.SlotOf(id);
                return s >= 0 ? DirValues[s] : _tree.FileRecentOf(id);
            }
        }
    }
}
