using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    public static unsafe partial class ScanCache
    {
        internal struct SharedNamesResult : IDisposable
        {
            public NativeScratch<byte> Names;
            public NativeScratch<char> Wide;
            public NativeScratch<int> Starts;

            public void Dispose()
            {
                Names.Dispose();
                Wide.Dispose();
                Starts.Dispose();
            }
        }

        /// <summary>
        /// The names of a scan with each different name written once: an entry whose name an earlier one already has
        /// points at the earlier one's letters. A drive repeats a few names many times (index.js, LICENSE, en-US, the
        /// files of every package and every Windows component), so a saved scan opens with far less memory for its
        /// names. Readers find a name through its start and length as before, so nothing that reads names changes.
        /// The first entry of each name keeps it, and the names keep the order of their first entries: the same scan
        /// gives the same arrays each time, which lets a save reuse the blocks of the one before. The few names with a
        /// letter beyond U+00FF (<see cref="FileTree.WideNames"/>) are each copied as they are.
        /// All temporary and output buffers live in deterministic <see cref="NativeScratch{T}"/> allocations off the LOH.
        /// </summary>
        internal static SharedNamesResult ShareNames(NativeArray<byte> names, NativeArray<char> wide,
            NativeArray<int> nameStart, CompactLengths nameLen, int count, int[] extraStart, ushort[] extraLen)
        {
            int extra = extraStart?.Length ?? 0, n = count + extra;
            var result = new SharedNamesResult();
            if (n == 0) return result;

            bool large = n >= 65_536;
            var firstBuf = new NativeScratch<int>(n, preferFileBacked: large);
            try
            {
                int namesLen = names.Length, wideLen = wide.Length;
                int parts = n < 65536 ? 1 : Math.Min(Environment.ProcessorCount * 4, (n + 32767) / 32768);
                int From(int part) => (int)((long)n * part / parts);

                // Every name's hash. Its top bits choose a group, and each group is settled on one thread in entry order:
                // no locks, and the first entry of a name is the one met first.
                int bits = 0;
                while (bits < 12 && (n >> bits) > 4096) bits++;
                int groups = 1 << bits, shift = 32 - bits;
                var inGroup = new int[parts * groups];
                IntPtr firstInt = (IntPtr)firstBuf.Ptr;

                Parallel.For(0, parts, part =>
                {
                    byte* p0 = names.Ptr;
                    int* ns = nameStart.Ptr;
                    int* first = (int*)firstInt;
                    for (int i = From(part), end = From(part + 1); i < end; i++)
                    {
                        int at = i < count ? ns[i] : extraStart[i - count];
                        int k = i < count ? nameLen[i] : extraLen[i - count];
                        // the letters are read through a pointer: a name of a damaged saved scan must lie in them
                        if (at < 0 ? (long)~at + k > wideLen : (long)at + k > namesLen)
                            throw new InvalidDataException("A name lies outside the scan's letters.");
                        // Millions of unused MFT slots can otherwise all enter one hash bucket.
                        // Empty names consume no letters and need no deduplication.
                        if (bits > 0 && k == 0) { first[i] = i; continue; }
                        ulong h = 14695981039346656037;
                        if (at >= 0)
                        {
                            byte* c = p0 + at;
                            for (; k >= 8; k -= 8, c += 8) h = (h ^ *(ulong*)c) * 1099511628211;
                            for (; k > 0; k--, c++) h = (h ^ *c) * 1099511628211;
                        }
                        h ^= h >> 33; h *= 0xFF51AFD7ED558CCD; h ^= h >> 33; h *= 0xC4CEB9FE1A85EC53; h ^= h >> 33;
                        first[i] = (int)h;
                        if (bits > 0) inGroup[part * groups + (int)((uint)h >> shift)]++;
                    }
                });

                // The entries of each group, in entry order (each part writes its own stretch of a group).
                var groupStart = new int[groups + 1];
                groupStart[1] = n;
                using (var byGroupBuf = bits > 0 ? new NativeScratch<int>(n, preferFileBacked: large) : default)
                {
                    IntPtr byGroupInt = (IntPtr)byGroupBuf.Ptr;
                    if (bits > 0)
                    {
                        int at = 0;
                        for (int g = 0; g < groups; g++)
                        {
                            groupStart[g] = at;
                            for (int part = 0; part < parts; part++)
                            {
                                int c = inGroup[part * groups + g];
                                inGroup[part * groups + g] = at;
                                at += c;
                            }
                        }
                        groupStart[groups] = at;
                        Parallel.For(0, parts, part =>
                        {
                            int* first = (int*)firstInt;
                            int* byGroup = (int*)byGroupInt;
                            for (int i = From(part), end = From(part + 1); i < end; i++)
                                if ((i < count ? nameLen[i] : extraLen[i - count]) != 0)
                                    byGroup[inGroup[part * groups + (int)((uint)first[i] >> shift)]++] = i;
                        });
                    }

                    // An entry's hash makes way for itself if its name was not met before, or ~ the first entry with its name.
                    // The table holds the hash and the entry of each name met in the group. A name of the two-byte pool is
                    // never shared.
                    Parallel.For(0, groups, () => new long[64], (g, loop, table) =>
                    {
                        byte* p0 = names.Ptr;
                        int* ns = nameStart.Ptr;
                        int* first = (int*)firstInt;
                        int* byGroup = (int*)byGroupInt;
                        int lo = groupStart[g], hi = groupStart[g + 1], size = 64;
                        while (size < 2 * (hi - lo)) size <<= 1;
                        // A skewed group can contain millions of repetitions of a few names.
                        // Grow on distinct insertions, keeping the common small table reusable.
                        int capacity = size;
                        if (n < 500_000 || size > 16384) size = Math.Min(size, 1024);
                        int used = 0;
                        if (table.Length < size) table = new long[size];
                        else Array.Clear(table, 0, size);
                        int mask = size - 1;
                        for (int k = lo; k < hi; k++)
                        {
                            int i = byGroup == null ? k : byGroup[k], h = first[i];
                            int stI = i < count ? ns[i] : extraStart[i - count];
                            if (stI < 0)
                            {
                                first[i] = i;
                                continue;
                            }
                            int len = i < count ? nameLen[i] : extraLen[i - count];
                            long mine = ((long)(i + 1) << 32) | (uint)h;
                            for (int slot = h & mask; ; slot = (slot + 1) & mask)
                            {
                                long seen = table[slot];
                                if (seen == 0)
                                {
                                    table[slot] = mine;
                                    if (++used == size / 2 && size < capacity)
                                    {
                                        var old = table;
                                        table = new long[size * 2];
                                        mask = table.Length - 1;
                                        for (int j = 0; j < size; j++)
                                        {
                                            long entry = old[j];
                                            if (entry == 0) continue;
                                            int next = (int)entry & mask;
                                            while (table[next] != 0) next = (next + 1) & mask;
                                            table[next] = entry;
                                        }
                                        size *= 2;
                                    }
                                    first[i] = i;
                                    break;
                                }
                                int other = (int)(seen >> 32) - 1;
                                if ((int)seen == h)
                                {
                                    int oLen = other < count ? nameLen[other] : extraLen[other - count];
                                    if (oLen == len)
                                    {
                                        int oStart = other < count ? ns[other] : extraStart[other - count];
                                        if (Same(p0 + oStart, p0 + stI, len))
                                        {
                                            first[i] = ~other;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                        return table;
                    }, table => { });
                }

                // Places for the names not met before, in entry order, and their letters; then every repeat (~ the entry it
                // repeats, so the two are told apart) takes its first entry's place.
                var letterCount = new long[parts + 1];
                var wideCount = new long[parts + 1];
                Parallel.For(0, parts, part =>
                {
                    int* ns = nameStart.Ptr;
                    int* first = (int*)firstInt;
                    long sum = 0, wideSum = 0;
                    for (int i = From(part), end = From(part + 1); i < end; i++)
                    {
                        int st = i < count ? ns[i] : extraStart[i - count];
                        int ln = i < count ? nameLen[i] : extraLen[i - count];
                        if (st < 0) wideSum += ln;
                        else if (first[i] >= 0) sum += ln;
                    }
                    letterCount[part + 1] = sum;
                    wideCount[part + 1] = wideSum;
                });
                for (int part = 0; part < parts; part++)
                {
                    letterCount[part + 1] += letterCount[part];
                    wideCount[part + 1] += wideCount[part];
                }
                var sharedBuf = new NativeScratch<byte>((int)letterCount[parts], preferFileBacked: letterCount[parts] >= (4L << 20));
                NativeScratch<char> copiedWideBuf = default;
                try
                {
                    copiedWideBuf = new NativeScratch<char>((int)wideCount[parts], preferFileBacked: false);
                    IntPtr sharedInt = (IntPtr)sharedBuf.Ptr;
                    IntPtr wideOutInt = (IntPtr)copiedWideBuf.Ptr;
                    Parallel.For(0, parts, part =>
                    {
                        byte* src = names.Ptr, dst = (byte*)sharedInt;
                        char* srcW = wide.Ptr, dstW = (char*)wideOutInt;
                        int* ns = nameStart.Ptr, first = (int*)firstInt;
                        int at = (int)letterCount[part], wideAt = (int)wideCount[part];
                        for (int i = From(part), end = From(part + 1); i < end; i++)
                        {
                            int len = i < count ? nameLen[i] : extraLen[i - count];
                            int start = i < count ? ns[i] : extraStart[i - count];
                            if (start < 0)
                            {
                                if (len > 0) Buffer.MemoryCopy(srcW + ~start, dstW + wideAt, (long)len * sizeof(char), (long)len * sizeof(char));
                                first[i] = ~wideAt;
                                wideAt += len;
                                continue;
                            }
                            if (first[i] < 0) continue;
                            // Empty names share offset zero, even across worker partitions.
                            first[i] = len == 0 ? 0 : at;
                            if (len > 0) Buffer.MemoryCopy(src + start, dst + at, len, len);
                            at += len;
                        }
                    });
                    Parallel.For(0, parts, part =>
                    {
                        int* ns = nameStart.Ptr, first = (int*)firstInt;
                        for (int i = From(part), end = From(part + 1); i < end; i++)
                        {
                            int st = i < count ? ns[i] : extraStart[i - count];
                            if (first[i] < 0 && st >= 0) first[i] = first[~first[i]];
                        }
                    });
                    result.Names = sharedBuf;
                    result.Wide = copiedWideBuf;
                    result.Starts = firstBuf;
                    return result;
                }
                catch
                {
                    copiedWideBuf.Dispose();
                    sharedBuf.Dispose();
                    throw;
                }
            }
            catch
            {
                firstBuf.Dispose();
                throw;
            }
        }

#if TESTS
        /// <summary>Tests: managed-array convenience wrapper around <see cref="ShareNames(NativeArray{byte}, NativeArray{char}, NativeArray{int}, CompactLengths, int, int[], ushort[])"/>.</summary>
        internal static byte[] ShareNames(byte[] names, char[] wide, int[] nameStart, CompactLengths nameLen, int count,
            int[] extraStart, ushort[] extraLen, out int[] starts, out char[] sharedWide)
        {
            var nArr = NativeArray<byte>.FromManaged(names, preferFileBacked: false);
            var wArr = NativeArray<char>.FromManaged(wide, preferFileBacked: false);
            var sArr = NativeArray<int>.FromManaged(nameStart, preferFileBacked: false);
            using (var res = ShareNames(nArr, wArr, sArr, nameLen, count, extraStart, extraLen))
            {
                starts = new int[res.Starts.Length];
                if (starts.Length > 0) fixed (int* dp = starts) Buffer.MemoryCopy(res.Starts.Ptr, dp, (long)starts.Length * sizeof(int), (long)starts.Length * sizeof(int));
                var outNames = new byte[res.Names.Length];
                if (outNames.Length > 0) fixed (byte* dp = outNames) Buffer.MemoryCopy(res.Names.Ptr, dp, outNames.Length, outNames.Length);
                if (res.Wide.Length == 0) sharedWide = Array.Empty<char>();
                else
                {
                    sharedWide = new char[res.Wide.Length];
                    fixed (char* dp = sharedWide) Buffer.MemoryCopy(res.Wide.Ptr, dp, (long)sharedWide.Length * sizeof(char), (long)sharedWide.Length * sizeof(char));
                }
                return outNames;
            }
        }

        /// <summary>Tests: save in the format before names were one byte a letter (SCCACHE6), to check that it opens.</summary>
        internal static bool SaveTwoBytesForTests;

        /// <summary>Tests: the names as that format kept them - every letter two bytes, in one pool - with the starts of
        /// the names of the two-byte pool moved after the others.</summary>
        static char[] AsTwoBytes(byte* names, int namesLen, char* wide, int wideLen, int* starts, int startsLen)
        {
            var all = new char[namesLen + wideLen];
            for (int i = 0; i < namesLen; i++) all[i] = (char)names[i];
            if (wideLen > 0) fixed (char* dp = &all[namesLen]) Buffer.MemoryCopy(wide, dp, (long)wideLen * sizeof(char), (long)wideLen * sizeof(char));
            for (int i = 0; i < startsLen; i++)
                if (starts[i] < 0) starts[i] = namesLen + ~starts[i];
            return all;
        }
#endif

        static bool Same(byte* a, byte* b, int len)
        {
            if (a == b) return true;
            for (; len >= 8; len -= 8, a += 8, b += 8)
                if (*(ulong*)a != *(ulong*)b) return false;
            for (; len > 0; len--, a++, b++)
                if (*a != *b) return false;
            return true;
        }

        /// <summary>
        /// The names of a scan saved before SpaceTide kept them one byte a letter (SCCACHE6), as it keeps them now: each
        /// letter at the same place in the one-byte pool, and every name with a letter beyond U+00FF moved to the
        /// two-byte pool - entries and a Fast scan's further names alike. One pass over the letters on all cores; the
        /// entries are looked at again only on a drive that has such a name.
        /// </summary>
        static void FromTwoByteNames(FileTree t, char* old, int length, NativeArray<byte> bytesBuf)
        {
            int parts = length < (1 << 20) ? 1 : Math.Min(Environment.ProcessorCount * 4, length >> 18);
            var widePlaces = new List<int>[parts];
            IntPtr oldInt = (IntPtr)old;
            Parallel.For(0, parts, part =>
            {
                char* src = (char*)oldInt;
                byte* bytes = bytesBuf.Ptr;
                int from = (int)((long)length * part / parts), to = (int)((long)length * (part + 1) / parts);
                List<int> found = null;
                for (int i = from; i < to; i++)
                {
                    char c = src[i];
                    if (c > 0xFF) (found ?? (found = new List<int>())).Add(i);
                    bytes[i] = (byte)c;
                }
                widePlaces[part] = found;
            });
            t.Names = bytesBuf;
            t.WideNames = FileTree.NoWideNames;
            var places = widePlaces.Where(p => p != null).SelectMany(p => p).ToArray();   // in order: the parts are
            if (places.Length == 0) return;

            // A name is moved when one of those letters is in it; a name several entries share is moved once.
            bool Wide(int start, int len)
            {
                int k = Array.BinarySearch(places, start);
                if (k < 0) k = ~k;
                return k < places.Length && places[k] < start + len;
            }
            var moved = new Dictionary<long, int>();
            var letters = new List<char>();
            int Move(int start, int len)
            {
                long key = ((long)start << 16) | (uint)len;
                if (!moved.TryGetValue(key, out int at))
                {
                    moved[key] = at = letters.Count;
                    for (int i = 0; i < len; i++) letters.Add(old[start + i]);
                }
                return ~at;
            }
            var startsBuf = t.NameStart;
            var lengths = t.NameLen;
            var wideEntries = new System.Collections.Concurrent.ConcurrentBag<int>();
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, t.Count, 1 << 16), range =>
            {
                int* starts = startsBuf.Ptr;
                for (int i = range.Item1; i < range.Item2; i++)
                    if (lengths[i] > 0 && Wide(starts[i], lengths[i])) wideEntries.Add(i);
            });
            foreach (int i in wideEntries.OrderBy(i => i)) startsBuf[i] = Move(startsBuf[i], lengths[i]);
            var m = t.Mft;
            if (m != null)
            {
                foreach (var links in new[] { m.Links, m.Exchanged })
                {
                    Scanning.NtfsMftScanner.Link* lp = links.Ptr;
                    for (int i = 0, len = links.Length; i < len; i++)
                        if (lp[i].Len > 0 && Wide(lp[i].Start, lp[i].Len)) lp[i].Start = Move(lp[i].Start, lp[i].Len);
                }
            }
            t.WideNames = NativeArray<char>.FromManaged(letters.ToArray(), preferFileBacked: false);
            if (m != null) m.WideLength = t.WideNames.Length;
        }
    }
}
