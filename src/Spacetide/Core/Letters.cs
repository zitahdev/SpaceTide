using System;
using System.Runtime.CompilerServices;

namespace Spacetide.Core
{
    /// <summary>
    /// A letter of a scan's names, read the same way from either of its two pools (<see cref="FileTree.Names"/>).
    /// Code that reads names letter by letter is written once over this and the compiler makes a copy for each pool,
    /// with the read inlined: no call and no test per letter.
    /// </summary>
    internal interface ILetters
    {
        char this[int i] { get; }
        string Text(int start, int len);
    }

    /// <summary>Names of one byte a letter (U+0000 to U+00FF, Latin-1): nearly every name, read straight from native memory.</summary>
    internal readonly unsafe struct ByteLetters : ILetters
    {
        readonly byte* _p;
        readonly NativeArray<byte> _buf;
        public ByteLetters(NativeArray<byte> a) { _buf = a; _p = a.Ptr; }
        public char this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (char)_p[i];
        }
        public string Text(int start, int len) => Letters.Text(_buf, start, len);
    }

    /// <summary>Names with a letter beyond U+00FF, two bytes a letter, read straight from native memory.</summary>
    internal readonly unsafe struct CharLetters : ILetters
    {
        readonly char* _p;
        readonly NativeArray<char> _buf;
        public CharLetters(NativeArray<char> a) { _buf = a; _p = a.Ptr; }
        public char this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _p[i];
        }
        public string Text(int start, int len) => Letters.Text(_buf, start, len);
    }

    /// <summary>Managed char[] view for callers that match a standalone string/buffer outside a <see cref="FileTree"/>.</summary>
    internal readonly struct ManagedCharLetters : ILetters
    {
        readonly char[] _a;
        public ManagedCharLetters(char[] a) => _a = a;
        public char this[int i] => _a[i];
        public string Text(int start, int len) => new string(_a, start, len);
    }

    internal readonly struct StringLetters : ILetters
    {
        readonly string _name;
        public StringLetters(string name) => _name = name;
        public char this[int i] => _name[i];
        public string Text(int start, int len) => _name.Substring(start, len);
    }

    /// <summary>Moving letters between strings, the one-byte pool and the two-byte pool.</summary>
    internal static unsafe class Letters
    {
        /// <summary>True when every letter fits one byte: four letters at a time.</summary>
        public static bool Narrow(string s, int start, int len)
        {
            if ((uint)start > (uint)s.Length || (uint)len > (uint)(s.Length - start)) throw new ArgumentOutOfRangeException(nameof(len));
            fixed (char* p = s)
            {
                char* c = p + start;
                ulong or = 0;
                int i = 0;
                for (; i + 4 <= len; i += 4) or |= *(ulong*)(c + i);
                for (; i < len; i++) or |= c[i];
                return (or & 0xFF00FF00FF00FF00UL) == 0;
            }
        }

        public static bool Narrow(string s) => Narrow(s, 0, s.Length);

        /// <summary>Copies <paramref name="len"/> letters to one byte each; false (and part of them written) when one
        /// does not fit a byte.  Eight letters at a time: one test of both halves, one store.</summary>
        public static bool TryNarrow(char* src, byte* dst, int len)
        {
            int i = 0;
            for (; i + 8 <= len; i += 8)
            {
                ulong a = *(ulong*)(src + i), b = *(ulong*)(src + i + 4);
                if (((a | b) & 0xFF00FF00FF00FF00UL) != 0) return false;
                *(ulong*)(dst + i) = Pack(a) | ((ulong)Pack(b) << 32);
            }
            if (i + 4 <= len)
            {
                ulong a = *(ulong*)(src + i);
                if ((a & 0xFF00FF00FF00FF00UL) != 0) return false;
                *(uint*)(dst + i) = Pack(a);
                i += 4;
            }
            for (; i < len; i++)
            {
                char c = src[i];
                if (c > 0xFF) return false;
                dst[i] = (byte)c;
            }
            return true;
        }

        /// <summary>Copies letters of one byte each into .NET's two: eight at a time, each half spread out by two
        /// shifts and masks.  Inlined: names are short, and a call costs as much as the copy.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Widen(byte* src, char* dst, int len)
        {
            int i = 0;
            for (; i + 8 <= len; i += 8)
            {
                ulong v = *(ulong*)(src + i);
                ulong lo = v & 0xFFFFFFFFUL, hi = v >> 32;
                lo = (lo | (lo << 16)) & 0x0000FFFF0000FFFFUL;
                hi = (hi | (hi << 16)) & 0x0000FFFF0000FFFFUL;
                *(ulong*)(dst + i) = (lo | (lo << 8)) & 0x00FF00FF00FF00FFUL;
                *(ulong*)(dst + i + 4) = (hi | (hi << 8)) & 0x00FF00FF00FF00FFUL;
            }
            if (i + 4 <= len)
            {
                ulong v = *(uint*)(src + i);
                v = (v | (v << 16)) & 0x0000FFFF0000FFFFUL;
                *(ulong*)(dst + i) = (v | (v << 8)) & 0x00FF00FF00FF00FFUL;
                i += 4;
            }
            for (; i < len; i++) dst[i] = (char)src[i];
        }

        /// <summary>Writes a string that <see cref="Narrow(string, int, int)"/> passed into raw one-byte memory, eight letters at a time.</summary>
        public static void CopyNarrow(string s, int start, byte* dest, int len)
        {
            if (len == 0) return;
            fixed (char* p = s)
            {
                char* c = p + start;
                int i = 0;
                for (; i + 8 <= len; i += 8)
                    *(ulong*)(dest + i) = Pack(*(ulong*)(c + i)) | ((ulong)Pack(*(ulong*)(c + i + 4)) << 32);
                if (i + 4 <= len)
                {
                    *(uint*)(dest + i) = Pack(*(ulong*)(c + i));
                    i += 4;
                }
                for (; i < len; i++) dest[i] = (byte)c[i];
            }
        }

        public static void CopyNarrow(string s, int start, byte[] dest, int at, int len)
        {
            if (len == 0) return;
            if ((uint)start > (uint)s.Length || len > s.Length - start || (uint)at > (uint)dest.Length || len > dest.Length - at)
                throw new ArgumentOutOfRangeException(nameof(len));
            fixed (byte* d = &dest[at])
                CopyNarrow(s, start, d, len);
        }

        public static void CopyNarrow(string s, int start, NativeArray<byte> dest, int at, int len)
        {
            if (len == 0) return;
            if ((uint)start > (uint)s.Length || len > s.Length - start || (uint)at > (uint)dest.Length || len > dest.Length - at)
                throw new ArgumentOutOfRangeException(nameof(len));
            CopyNarrow(s, start, dest.Ptr + at, len);
            GC.KeepAlive(dest);
        }

        /// <summary>Four letters below U+0100, as .NET holds them (two bytes each), packed into four bytes.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint Pack(ulong v)
        {
            v = (v | (v >> 8)) & 0x0000FFFF0000FFFFUL;
            return (uint)(v | (v >> 16));
        }

        public static string Text(byte* names, int start, int len)
        {
            if (len == 0) return string.Empty;
            string s = new string('\0', len);
            fixed (char* d = s)
                Widen(names + start, d, len);
            return s;
        }

        public static string Text(byte[] names, int start, int len)
        {
            if (len == 0) return string.Empty;
            if ((uint)start > (uint)names.Length || len > names.Length - start) throw new ArgumentOutOfRangeException(nameof(start));
            fixed (byte* p = names) return Text(p, start, len);
        }

        public static string Text(NativeArray<byte> names, int start, int len)
        {
            if (len == 0) return string.Empty;
            if ((uint)start > (uint)names.Length || len > names.Length - start) throw new ArgumentOutOfRangeException(nameof(start));
            string s = Text(names.Ptr, start, len);
            GC.KeepAlive(names);
            return s;
        }

        public static string Text(NativeArray<char> wide, int start, int len)
        {
            if (len == 0) return string.Empty;
            if ((uint)start > (uint)wide.Length || len > wide.Length - start) throw new ArgumentOutOfRangeException(nameof(start));
            string s = new string(wide.Ptr, start, len);
            GC.KeepAlive(wide);
            return s;
        }

        public static string Text(NativeArray<byte> names, NativeArray<char> wide)
        {
            if (wide.Length == 0) return Text(names, 0, names.Length);
            string s = new string('\0', checked(names.Length + wide.Length));
            fixed (char* d = s)
            {
                if (names.Length > 0) Widen(names.Ptr, d, names.Length);
                Buffer.MemoryCopy(wide.Ptr, d + names.Length, 2L * wide.Length, 2L * wide.Length);
            }
            GC.KeepAlive(names);
            GC.KeepAlive(wide);
            return s;
        }

        public static string Text(byte[] names, char[] wide, int start, int len)
            => start >= 0 ? Text(names, start, len) : new string(wide, ~start, len);

        public static string Text(NativeArray<byte> names, NativeArray<char> wide, int start, int len)
            => start >= 0 ? Text(names, start, len) : Text(wide, ~start, len);

        public static string Text(byte* names, char* wide, int start, int len)
        {
            if (len == 0) return string.Empty;
            return start >= 0 ? Text(names, start, len) : new string(wide, ~start, len);
        }

        public static void CopyTo(byte* names, char* wide, int start, int len, char[] dest, int at)
        {
            if (len == 0) return;
            fixed (char* d = &dest[at])
            {
                if (start < 0) Buffer.MemoryCopy(wide + ~start, d, 2L * len, 2L * len);
                else Widen(names + start, d, len);
            }
        }

        public static void CopyTo(byte[] names, char[] wide, int start, int len, char[] dest, int at)
        {
            if (start < 0) { Array.Copy(wide, ~start, dest, at, len); return; }
            if (len == 0) return;
            if ((uint)start > (uint)names.Length || len > names.Length - start || (uint)at > (uint)dest.Length || len > dest.Length - at)
                throw new ArgumentOutOfRangeException(nameof(len));
            fixed (byte* p = &names[start])
            fixed (char* d = &dest[at])
                Widen(p, d, len);
        }

        public static void CopyTo(NativeArray<byte> names, NativeArray<char> wide, int start, int len, char[] dest, int at)
        {
            if (len == 0) return;
            if (start < 0)
            {
                if ((uint)~start > (uint)wide.Length || len > wide.Length - ~start || (uint)at > (uint)dest.Length || len > dest.Length - at)
                    throw new ArgumentOutOfRangeException(nameof(len));
                fixed (char* d = &dest[at])
                    Buffer.MemoryCopy(wide.Ptr + ~start, d, 2L * len, 2L * len);
                GC.KeepAlive(wide);
                return;
            }
            if ((uint)start > (uint)names.Length || len > names.Length - start || (uint)at > (uint)dest.Length || len > dest.Length - at)
                throw new ArgumentOutOfRangeException(nameof(len));
            fixed (char* d = &dest[at])
                Widen(names.Ptr + start, d, len);
            GC.KeepAlive(names);
        }

        public static char Last(NativeArray<byte> names, NativeArray<char> wide, int start, int len)
            => len == 0 ? '\0' : start >= 0 ? (char)names[start + len - 1] : wide[~start + len - 1];
    }
}
