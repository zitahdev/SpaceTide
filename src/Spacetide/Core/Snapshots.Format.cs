using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Spacetide.Core
{
    // Snapshots, the state of one scan and how it is encoded in a file.  The file format and how the parts fit together: Snapshots.cs.
    public static unsafe partial class Snapshots
    {
        // ================================================================== the state and its encoding

        /// <summary>
        /// One scan's folders (exact-case paths, no duplicates) with an order-independent content hash.  Never changed once
        /// made.  Encoding needs the paths sorted ordinally: <see cref="Sorted"/> gives that order (made once, on demand,
        /// for a state rebuilt along a chain, which comes out in no particular order).
        /// </summary>
        sealed class State
        {
            public static readonly State Empty = new State(new string[0], new long[0], new long[0], new int[0], 0, true);
            public readonly string[] Paths;
            public readonly long[] Alloc, Size;
            public readonly int[] Files;
            public readonly ulong Hash;
            readonly bool _isSorted;
            State _sorted;
            public int Count => Paths.Length;

            public State(string[] paths, long[] alloc, long[] size, int[] files, ulong hash, bool sorted)
            {
                Paths = paths;
                Alloc = alloc;
                Size = size;
                Files = files;
                Hash = hash;
                _isSorted = sorted;
            }

            public State Sorted()
            {
                if (_isSorted) return this;
                var done = _sorted;
                if (done != null) return done;
                int n = Count;
                var order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                string[] keys;
                if (n >= 16384)
                {
                    var src = Paths;
                    ParallelSort.Sort(order, (x, y) => string.CompareOrdinal(src[x], src[y]));
                    keys = new string[n];
                    for (int i = 0; i < n; i++) keys[i] = src[order[i]];
                }
                else
                {
                    keys = (string[])Paths.Clone();
                    Array.Sort(keys, order, StringComparer.Ordinal);
                }
                var a = new long[n];
                var s = new long[n];
                var f = new int[n];
                for (int i = 0; i < n; i++)
                {
                    int o = order[i];
                    a[i] = Alloc[o];
                    s[i] = Size[o];
                    f[i] = Files[o];
                }
                return _sorted = new State(keys, a, s, f, Hash, true);
            }

            /// <summary>From entries in any order; of exact duplicates the last one counts.</summary>
            public static State Build(List<string> paths, List<long> alloc, List<long> size, List<int> files)
            {
                int n = paths.Count;
                var keys = paths.ToArray();
                var order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                if (n >= 16384)
                {
                    var src = keys;
                    ParallelSort.Sort(order, (x, y) => string.CompareOrdinal(src[x], src[y]));
                    keys = new string[n];
                    for (int i = 0; i < n; i++) keys[i] = src[order[i]];
                }
                else Array.Sort(keys, order, StringComparer.Ordinal);
                var a = new long[n];
                var s = new long[n];
                var f = new int[n];
                int m = 0;
                ulong h = 0;
                for (int i = 0; i < n;)
                {
                    int j = i, best = order[i];
                    while (j + 1 < n && string.CompareOrdinal(keys[j + 1], keys[i]) == 0)
                    {
                        j++;
                        if (order[j] > best) best = order[j];
                    }
                    keys[m] = keys[i];   // sorted in place; m never advances beyond i
                    a[m] = alloc[best];
                    s[m] = size[best];
                    f[m] = files[best];
                    h = unchecked(h + EntryHash(keys[m], a[m], s[m], f[m]));
                    m++;
                    i = j + 1;
                }
                if (m < n)
                {
                    Array.Resize(ref keys, m);
                    Array.Resize(ref a, m);
                    Array.Resize(ref s, m);
                    Array.Resize(ref f, m);
                }
                return new State(keys, a, s, f, h, true);
            }
        }

        static ulong EntryHash(string path, long alloc, long size, int files) => EntryHash(PathHash(path), alloc, size, files);

        static ulong PathHash(string path)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                int len = path.Length;
                fixed (char* p = path)
                {
                    char* q = p, end = p + len;
                    while (q < end) h = (h ^ *q++) * 1099511628211UL;
                }
                return h;
            }
        }

        static ulong EntryHash(ulong pathHash, long alloc, long size, int files)
        {
            unchecked
            {
                ulong h = Mix(pathHash ^ ((ulong)alloc * 0x9E3779B97F4A7C15UL));
                h = Mix(h ^ ((ulong)size * 0xC2B2AE3D27D4EB4FUL));
                return Mix(h ^ ((ulong)(uint)files * 0x165667B19E3779F9UL));
            }
        }

        static ulong Mix(ulong x)
        {
            unchecked
            {
                x ^= x >> 33;
                x *= 0xff51afd7ed558ccdUL;
                x ^= x >> 33;
                x *= 0xc4ceb9fe1a85ec53UL;
                x ^= x >> 33;
                return x;
            }
        }

        /// <summary>
        /// Body of a delta from <paramref name="b"/> to <paramref name="s"/> (a keyframe when b is empty): removed paths,
        /// changed or added paths, then the differences column by column.  Values of a path are taken relative to the
        /// base's entry with exactly the same path (a folder renamed only in case is removed and added).
        /// </summary>
        static Writer EncodeBody(State b, State s)
        {
            b = b.Sorted();
            s = s.Sorted();
            // A keyframe writes every row in the order it already has, with zero as its base.
            if (b.Count == 0)
            {
                var full = new Writer(64 + s.Count * 24);
                full.VarU(0);
                full.VarU((ulong)s.Count);
                WritePaths(full, s.Paths);
                foreach (long value in s.Alloc) full.VarS(value);
                for (int k = 0; k < s.Count; k++) full.VarS(unchecked(s.Size[k] - s.Alloc[k]));
                foreach (int value in s.Files) full.VarS(value);
                return full;
            }
            var removed = new List<int>();
            var changed = new List<int>();
            var baseOf = new List<int>();
            int i = 0, j = 0;
            while (i < b.Count || j < s.Count)
            {
                int c = i >= b.Count ? 1 : j >= s.Count ? -1 : string.CompareOrdinal(b.Paths[i], s.Paths[j]);
                if (c < 0) removed.Add(i++);
                else if (c > 0) { changed.Add(j++); baseOf.Add(-1); }
                else
                {
                    if (b.Alloc[i] != s.Alloc[j] || b.Size[i] != s.Size[j] || b.Files[i] != s.Files[j]) { changed.Add(j); baseOf.Add(i); }
                    i++;
                    j++;
                }
            }
            var w = new Writer(64 + changed.Count * 24 + removed.Count * 16);
            w.VarU((ulong)removed.Count);
            WritePaths(w, b.Paths, removed);
            w.VarU((ulong)changed.Count);
            WritePaths(w, s.Paths, changed);
            unchecked
            {
                for (int k = 0; k < changed.Count; k++)
                {
                    int n = changed[k], o = baseOf[k];
                    w.VarS(s.Alloc[n] - (o < 0 ? 0 : b.Alloc[o]));
                }
                for (int k = 0; k < changed.Count; k++)
                {
                    int n = changed[k], o = baseOf[k];
                    w.VarS((s.Size[n] - s.Alloc[n]) - (o < 0 ? 0 : b.Size[o] - b.Alloc[o]));
                }
                for (int k = 0; k < changed.Count; k++)
                {
                    int n = changed[k], o = baseOf[k];
                    w.VarS((long)s.Files[n] - (o < 0 ? 0 : b.Files[o]));
                }
            }
            return w;
        }

        /// <summary>A decoded body: removed paths, changed or added paths, and their differences.</summary>
        sealed class Body
        {
            public string[] Removed, Changed;
            public long[] DA, DS, DF;

            public static Body Decode(byte[] raw, bool checkOrder)
            {
                char[] buf = new char[256];
                var b = new Body();
                fixed (byte* rawBase = raw)
                {
                    var r = new Reader(raw, rawBase, raw.Length);
                    b.Removed = ReadPaths(ref r, r.Count(), ref buf, checkOrder);
                    int nc = r.Count();
                    b.Changed = ReadPaths(ref r, nc, ref buf, checkOrder);
                    b.DA = new long[nc];
                    b.DS = new long[nc];
                    b.DF = new long[nc];
                    for (int k = 0; k < nc; k++) b.DA[k] = r.VarS();
                    for (int k = 0; k < nc; k++) b.DS[k] = r.VarS();
                    for (int k = 0; k < nc; k++) b.DF[k] = r.VarS();
                    if (!r.AtEnd) throw new InvalidDataException("damaged body");
                }
                return b;
            }
        }

        /// <summary>
        /// A state being rebuilt along a chain: entries in growable arrays, found through a dictionary keyed by exact path,
        /// so a delta costs work in proportion to its own size, not the scan's.  The result comes out unsorted.
        /// </summary>
        sealed class Work
        {
            readonly Dictionary<string, int> _slot;
            string[] _p;
            long[] _a, _s;
            int[] _f;
            int _used;
            public ulong Hash;
            public int Count => _slot.Count;

            public Work(State start)
            {
                int n = start.Count, cap = n + 1024;
                _slot = new Dictionary<string, int>(cap, StringComparer.Ordinal);
                _p = new string[cap];
                _a = new long[cap];
                _s = new long[cap];
                _f = new int[cap];
                Array.Copy(start.Paths, _p, n);
                Array.Copy(start.Alloc, _a, n);
                Array.Copy(start.Size, _s, n);
                Array.Copy(start.Files, _f, n);
                for (int i = 0; i < n; i++) _slot.Add(start.Paths[i], i);
                _used = n;
                Hash = start.Hash;
            }

            public void Apply(Body b)
            {
                unchecked
                {
                    foreach (string p in b.Removed)
                    {
                        if (!_slot.TryGetValue(p, out int i)) throw new InvalidDataException("damaged body (removes a folder that is not there)");
                        Hash -= EntryHash(PathHash(p), _a[i], _s[i], _f[i]);
                        _slot.Remove(p);
                        _p[i] = null;
                    }
                    for (int k = 0; k < b.Changed.Length; k++)
                    {
                        string p = b.Changed[k];
                        ulong ph = PathHash(p);
                        if (_slot.TryGetValue(p, out int i))
                        {
                            Hash -= EntryHash(ph, _a[i], _s[i], _f[i]);
                            long slack = _s[i] - _a[i];
                            _a[i] += b.DA[k];
                            _s[i] = _a[i] + slack + b.DS[k];
                            _f[i] = (int)(_f[i] + b.DF[k]);
                        }
                        else
                        {
                            if (_used == _p.Length)
                            {
                                int cap = _p.Length * 2;
                                Array.Resize(ref _p, cap);
                                Array.Resize(ref _a, cap);
                                Array.Resize(ref _s, cap);
                                Array.Resize(ref _f, cap);
                            }
                            i = _used++;
                            _slot.Add(p, i);
                            _p[i] = p;
                            _a[i] = b.DA[k];
                            _s[i] = b.DA[k] + b.DS[k];
                            _f[i] = (int)b.DF[k];
                        }
                        Hash += EntryHash(ph, _a[i], _s[i], _f[i]);
                    }
                }
            }

            public State ToState()
            {
                int n = _slot.Count, m = 0;
                var p = new string[n];
                var a = new long[n];
                var s = new long[n];
                var f = new int[n];
                for (int i = 0; i < _used; i++)
                {
                    if (_p[i] == null) continue;
                    if (m == n) throw new InvalidDataException("damaged history");
                    p[m] = _p[i];
                    a[m] = _a[i];
                    s[m] = _s[i];
                    f[m] = _f[i];
                    m++;
                }
                if (m != n) throw new InvalidDataException("damaged history");
                return new State(p, a, s, f, Hash, false);
            }
        }

        /// <summary>Front coding: characters shared with the previous path, then the rest (UTF-8, or UTF-16 when the name is not valid Unicode).</summary>
        static void WritePaths(Writer w, string[] paths, List<int> selected = null)
        {
            string prev = "";
            int count = selected == null ? paths.Length : selected.Count;
            for (int i = 0; i < count; i++)
            {
                string p = paths[selected == null ? i : selected[i]];
                int n = Math.Min(prev.Length, p.Length), k = 0;
                while (k < n && prev[k] == p[k]) k++;
                if (k > 0 && char.IsHighSurrogate(p[k - 1])) k--; // never split a surrogate pair
                w.VarU((ulong)k);
                w.Text(p, k);
                prev = p;
            }
        }

        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        static string[] ReadPaths(ref Reader r, int n, ref char[] buf, bool checkOrder)
        {
            var result = new string[n];
            int prevLen = 0;
            for (int k = 0; k < n; k++)
            {
                int prefix = r.Count();
                ulong v = r.VarU();
                if (prefix > prevLen || v > int.MaxValue) throw new InvalidDataException("damaged body");
                int len = (int)(v >> 1);
                int chars;
                if ((v & 1) == 0)
                {
                    if (buf.Length < prefix + len) Array.Resize(ref buf, Math.Max(buf.Length * 2, prefix + len));
                    chars = r.Utf8(len, buf, prefix);
                }
                else
                {
                    if ((len & 1) != 0) throw new InvalidDataException("damaged body");
                    chars = len / 2;
                    if (buf.Length < prefix + chars) Array.Resize(ref buf, Math.Max(buf.Length * 2, prefix + chars));
                    r.Utf16(len, buf, prefix);
                }
                prevLen = prefix + chars;
                result[k] = new string(buf, 0, prevLen);
                if (checkOrder && k > 0 && string.CompareOrdinal(result[k - 1], result[k]) >= 0) throw new InvalidDataException("damaged body (paths out of order)");
            }
            return result;
        }

        sealed class Writer
        {
            byte[] _b;
            int _n;

            public Writer(int capacity) { _b = new byte[Math.Max(64, capacity)]; }

            void Room(int k)
            {
                if (_n + k > _b.Length) Array.Resize(ref _b, Math.Max(_b.Length * 2, _n + k));
            }

            public void VarU(ulong v)
            {
                Room(10);
                while (v >= 0x80)
                {
                    _b[_n++] = (byte)(v | 0x80);
                    v >>= 7;
                }
                _b[_n++] = (byte)v;
            }

            public void VarS(long v) => VarU(unchecked((ulong)((v << 1) ^ (v >> 63))));

            public void Text(string s, int from)
            {
                int len = s.Length - from;
                int bytes = len;
                bool valid = true;
                for (int i = from; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c < 0x80) continue;
                    if (c < 0x800) { bytes++; continue; }
                    bytes += 2;
                    if (char.IsHighSurrogate(c))
                    {
                        if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
                        else valid = false;
                    }
                    else if (char.IsLowSurrogate(c)) valid = false;
                }
                if (bytes == len)
                {
                    VarU((ulong)len << 1);
                    Room(len);
                    for (int i = from; i < s.Length; i++) _b[_n++] = (byte)s[i];
                }
                else if (valid)
                {
                    VarU((ulong)bytes << 1);
                    Room(bytes);
                    _n += Encoding.UTF8.GetBytes(s, from, len, _b, _n);
                }
                else
                {
                    VarU(((ulong)len * 2 << 1) | 1);
                    Room(len * 2);
                    for (int i = from; i < s.Length; i++)
                    {
                        _b[_n++] = (byte)s[i];
                        _b[_n++] = (byte)(s[i] >> 8);
                    }
                }
            }

            public byte[] Compress(out int rawLength)
            {
                rawLength = _n;
                using (var ms = new MemoryStream(_n / 3 + 64))
                {
                    using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true)) z.Write(_b, 0, _n);
                    return ms.ToArray();
                }
            }
        }

        struct Reader
        {
            readonly byte[] _b;
            readonly byte* _base;
            byte* _p;
            readonly byte* _end;

            public Reader(byte[] b, byte* rawBase, int length)
            {
                _b = b;
                _base = rawBase;
                _p = rawBase;
                _end = rawBase + length;
            }

            public bool AtEnd => _p == _end;

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public ulong VarU()
            {
                byte* p = _p;
                if (p >= _end) throw new InvalidDataException("damaged body");
                byte x = *p++;
                if (x < 0x80) { _p = p; return x; }
                return VarUSlow(p, x);
            }

            ulong VarUSlow(byte* p, byte first)
            {
                ulong v = (ulong)(first & 0x7F);
                for (int shift = 7; shift < 64; shift += 7)
                {
                    if (p >= _end) throw new InvalidDataException("damaged body");
                    byte x = *p++;
                    v |= (ulong)(x & 0x7F) << shift;
                    if (x < 0x80) { _p = p; return v; }
                }
                throw new InvalidDataException("damaged body");
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public long VarS()
            {
                ulong v = VarU();
                return unchecked((long)(v >> 1) ^ -(long)(v & 1));
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public int Count()
            {
                ulong v = VarU();
                if (v > int.MaxValue) throw new InvalidDataException("damaged body");
                return (int)v;
            }

            public int Utf8(int len, char[] buf, int at)
            {
                if (len > _end - _p) throw new InvalidDataException("damaged body");
                byte* p = _p, stop = p + len;
                int k = at;
                fixed (char* dst = buf)
                {
                    while (p < stop && *p < 0x80) dst[k++] = (char)*p++;
                }
                if (p < stop)
                {
                    k += StrictUtf8.GetChars(_b, (int)(p - _base), (int)(stop - p), buf, k);
                    p = stop;
                }
                _p = p;
                return k - at;
            }

            public void Utf16(int len, char[] buf, int at)
            {
                if (len > _end - _p) throw new InvalidDataException("damaged body");
                fixed (char* dst = buf)
                    Buffer.MemoryCopy(_p, dst + at, (long)(buf.Length - at) * 2, len);
                _p += len;
            }
        }
    }
}
