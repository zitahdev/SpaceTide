using System;
using System.Runtime.CompilerServices;

namespace Spacetide.Core.Duplicates
{
    /// <summary>Streaming xxHash64 by Yann Collet. See THIRD-PARTY-NOTICES.txt for the upstream license.</summary>
    public sealed unsafe class XxHash64
    {
        const ulong P1 = 0x9E3779B185EBCA87UL, P2 = 0xC2B2AE3D27D4EB4FUL, P3 = 0x165667B19E3779F9UL, P4 = 0x85EBCA77C2B2AE63UL, P5 = 0x27D4EB2F165667C5UL;
        ulong _v1, _v2, _v3, _v4, _total;
        readonly byte[] _mem = new byte[32];
        int _memSize;
        readonly ulong _seed;

        public XxHash64(ulong seed = 0)
        {
            _seed = seed;
            Reset();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _v1 = _seed + P1 + P2;
            _v2 = _seed + P2;
            _v3 = _seed;
            _v4 = _seed - P1;
            _total = 0;
            _memSize = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Rotl(ulong x, int r) => (x << r) | (x >> (64 - r));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Round(ulong acc, ulong input)
        {
            acc += input * P2;
            acc = (acc << 31) | (acc >> 33);
            return acc * P1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Merge(ulong acc, ulong val)
        {
            val *= P2;
            val = (val << 31) | (val >> 33);
            val *= P1;
            acc ^= val;
            return acc * P1 + P4;
        }

        public void Update(byte[] data, int offset, int count)
        {
            if (count <= 0) return;
            fixed (byte* p = &data[offset]) Update(p, count);
        }

        public void Update(byte* p, int len)
        {
            if (len <= 0) return;
            _total += (ulong)len;
            if (_memSize + len < 32)
            {
                fixed (byte* m = _mem)
                    Buffer.MemoryCopy(p, m + _memSize, 32 - _memSize, len);
                _memSize += len;
                return;
            }
            byte* end = p + len;
            ulong v1 = _v1, v2 = _v2, v3 = _v3, v4 = _v4;
            if (_memSize > 0)
            {
                int fill = 32 - _memSize;
                fixed (byte* m = _mem)
                {
                    Buffer.MemoryCopy(p, m + _memSize, fill, fill);
                    v1 = Round(v1, *(ulong*)m);
                    v2 = Round(v2, *(ulong*)(m + 8));
                    v3 = Round(v3, *(ulong*)(m + 16));
                    v4 = Round(v4, *(ulong*)(m + 24));
                }
                p += fill;
                _memSize = 0;
            }
            if (end - p >= 64)
            {
                byte* limit64 = end - 64;
                do
                {
                    v1 = Round(v1, *(ulong*)p);
                    v2 = Round(v2, *(ulong*)(p + 8));
                    v3 = Round(v3, *(ulong*)(p + 16));
                    v4 = Round(v4, *(ulong*)(p + 24));
                    v1 = Round(v1, *(ulong*)(p + 32));
                    v2 = Round(v2, *(ulong*)(p + 40));
                    v3 = Round(v3, *(ulong*)(p + 48));
                    v4 = Round(v4, *(ulong*)(p + 56));
                    p += 64;
                }
                while (p <= limit64);
            }
            if (p + 32 <= end)
            {
                v1 = Round(v1, *(ulong*)p);
                v2 = Round(v2, *(ulong*)(p + 8));
                v3 = Round(v3, *(ulong*)(p + 16));
                v4 = Round(v4, *(ulong*)(p + 24));
                p += 32;
            }
            _v1 = v1; _v2 = v2; _v3 = v3; _v4 = v4;
            int rem = (int)(end - p);
            if (rem > 0)
            {
                fixed (byte* m = _mem)
                    Buffer.MemoryCopy(p, m, 32, rem);
                _memSize = rem;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Finalize(ulong h, byte* p, byte* end)
        {
            while (p + 8 <= end)
            {
                h ^= Round(0, *(ulong*)p);
                h = ((h << 27) | (h >> 37)) * P1 + P4;
                p += 8;
            }
            if (p + 4 <= end)
            {
                h ^= *(uint*)p * P1;
                h = ((h << 23) | (h >> 41)) * P2 + P3;
                p += 4;
            }
            while (p < end)
            {
                h ^= *p * P5;
                h = ((h << 11) | (h >> 53)) * P1;
                p++;
            }
            h ^= h >> 33;
            h *= P2;
            h ^= h >> 29;
            h *= P3;
            h ^= h >> 32;
            return h;
        }

        public ulong Digest()
        {
            ulong h;
            if (_total >= 32)
            {
                h = Rotl(_v1, 1) + Rotl(_v2, 7) + Rotl(_v3, 12) + Rotl(_v4, 18);
                h = Merge(h, _v1);
                h = Merge(h, _v2);
                h = Merge(h, _v3);
                h = Merge(h, _v4);
            }
            else h = _seed + P5;
            h += _total;
            fixed (byte* m = _mem)
                return Finalize(h, m, m + _memSize);
        }

        /// <summary>Zero-allocation one-shot xxHash64 over a pinned buffer.</summary>
        public static ulong Hash(byte* p, int len, ulong seed = 0)
        {
            byte* end = p + len;
            ulong h;
            if (len >= 32)
            {
                ulong v1 = seed + P1 + P2;
                ulong v2 = seed + P2;
                ulong v3 = seed;
                ulong v4 = seed - P1;
                if (len >= 64)
                {
                    byte* limit64 = end - 64;
                    do
                    {
                        v1 = Round(v1, *(ulong*)p);
                        v2 = Round(v2, *(ulong*)(p + 8));
                        v3 = Round(v3, *(ulong*)(p + 16));
                        v4 = Round(v4, *(ulong*)(p + 24));
                        v1 = Round(v1, *(ulong*)(p + 32));
                        v2 = Round(v2, *(ulong*)(p + 40));
                        v3 = Round(v3, *(ulong*)(p + 48));
                        v4 = Round(v4, *(ulong*)(p + 56));
                        p += 64;
                    }
                    while (p <= limit64);
                }
                if (p + 32 <= end)
                {
                    v1 = Round(v1, *(ulong*)p);
                    v2 = Round(v2, *(ulong*)(p + 8));
                    v3 = Round(v3, *(ulong*)(p + 16));
                    v4 = Round(v4, *(ulong*)(p + 24));
                    p += 32;
                }
                h = Rotl(v1, 1) + Rotl(v2, 7) + Rotl(v3, 12) + Rotl(v4, 18);
                h = Merge(h, v1);
                h = Merge(h, v2);
                h = Merge(h, v3);
                h = Merge(h, v4);
            }
            else h = seed + P5;
            h += (ulong)len;
            return Finalize(h, p, end);
        }

        public static ulong Hash(byte[] data, int offset, int count, ulong seed = 0)
        {
            if (count <= 0) return Hash((byte*)null, 0, seed);
            fixed (byte* p = &data[offset])
                return Hash(p, count, seed);
        }
    }
}
