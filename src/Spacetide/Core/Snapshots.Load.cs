using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Spacetide.Core
{
    // Snapshots, loading a scan back, and the cache of states already put together.  The file format and how the parts fit together: Snapshots.cs.
    public static partial class Snapshots
    {
        // ================================================================== loading

#if TESTS   // the developer copy only: tests and checks use it
        public static Data Load(Info info) => Load(info.File);
#endif

        /// <summary>Reconstructs a scan (its keyframe plus the deltas up to it).</summary>
        public static Data Load(string file)
        {
            var s = ReadState(file, out var info);
            return Materialize(s, info);
        }

        static Data Materialize(State s, Info info)
        {
            var d = new Data(s.Count) { Info = info };
            for (int i = 0; i < s.Count; i++)
                d.ByPath[s.Paths[i]] = new Entry { LoadSlot = i + 1, Alloc = s.Alloc[i], Size = s.Size[i], Files = s.Files[i] };
            return d;
        }

        static State ReadState(string file, out Info info)
        {
            file = Path.GetFullPath(file);
            var idx = IndexOf(Path.GetDirectoryName(file));
            string name = Path.GetFileName(file);
            if (idx.Get(name) == null) Refresh(idx);
            var s = LoadState(idx, name);
            info = idx.Get(name)?.Clone() ?? new Info { File = file, Name = name };
            return s;
        }

        sealed class StaleException : IOException
        {
            public StaleException(string what) : base(what) { }
        }

        /// <summary>The state of a scan: from the nearest cached scan on its chain, or its keyframe, forward.</summary>
        static State LoadState(DirIndex idx, string name)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var chain = new List<Info>();
                    State s = null;
                    Info target;
                    lock (idx.Sync)
                    {
                        if (!idx.ByName.TryGetValue(name, out target)) throw new StaleException("The scan " + name + " is not in the history.");
                        var cur = target;
                        while (true)
                        {
                            s = CacheGet(cur);
                            if (s != null) break;
                            chain.Add(cur);
                            if (cur.IsKeyframe) break;
                            if (chain.Count > 100000) throw new InvalidDataException("The history of " + name + " loops.");
                            if (!idx.ByName.TryGetValue(cur.Base, out cur)) throw new StaleException("The scan " + name + " builds on one that is missing.");
                        }
                    }
                    int at = chain.Count - 1;
                    if (s == null) s = ReadKeyframe(chain[at--]);
                    if (at >= 0)
                    {
                        // the deltas are applied to a dictionary (work per delta ~ its size, not the scan's), sorted once at the end
                        var w = new Work(s);
                        for (; at >= 0; at--) ApplyDelta(chain[at], w);
                        s = w.ToState();
                    }
                    if (chain.Count > 0) CachePut(target, s);
                    return s;
                }
                catch (Exception ex) when (attempt < 2 && (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException))
                {
                    Refresh(idx); // another process may have rebased or deleted files under us: look again
                }
                catch (Exception ex) when (!(ex is InvalidDataException))
                {
                    throw new InvalidDataException("Could not read the scan " + name + ": " + ex.Message, ex);
                }
            }
        }

        /// <summary>Reads a file whose index entry is <paramref name="info"/>: its SCSNAP2 header (null for SCSNAP1) and the raw body.</summary>
        static byte[] ReadFile(Info info, out Info header, out byte[] raw)
        {
            byte[] data;
            using (var fs = OpenRead(info.File))
            {
                data = new byte[fs.Length];
                if (ReadFully(fs, data, 0, data.Length) != data.Length) throw new StaleException("short read");
            }
            raw = null;
            header = null;
            if (!IsV2(data))
            {
                if (info.Version >= 2) throw new StaleException(info.Name + " changed");
                return data;
            }
            int headLen = BitConverter.ToInt32(data, 8);
            if (headLen <= 0 || 12 + headLen > data.Length) throw new InvalidDataException("damaged header");
            using (var r = new BinaryReader(new MemoryStream(data, 12, headLen), Encoding.UTF8)) header = ParseHeader(r);
            // the file must still be the one the index describes (another process may have rebased or replaced it)
            if (info.Version < 2 || header.Hash != info.Hash || header.IsKeyframe != info.IsKeyframe ||
                !string.Equals(header.Base, info.Base, StringComparison.OrdinalIgnoreCase)) throw new StaleException(info.Name + " changed");
            if (header.RawLength < 0 || header.RawLength > 1 << 30) throw new InvalidDataException("damaged header");
            raw = new byte[header.RawLength];
            using (var z = new DeflateStream(new MemoryStream(data, 12 + headLen, data.Length - 12 - headLen), CompressionMode.Decompress))
            {
                if (ReadFully(z, raw, 0, raw.Length) != raw.Length || z.ReadByte() >= 0) throw new InvalidDataException("damaged body");
            }
            return data;
        }

        static State ReadKeyframe(Info info)
        {
            byte[] data = ReadFile(info, out var h, out var raw);
            if (h == null) return ReadV1(data);
            if (!h.IsKeyframe) throw new StaleException(info.Name + " changed");
            var b = Body.Decode(raw, checkOrder: true);
            if (b.Removed.Length != 0) throw new InvalidDataException("damaged keyframe");
            int n = b.Changed.Length;
            // Reuse the decoded columns, and verify the same order-independent hash in parallel for large scans.
            var a = b.DA;
            var s = b.DS;
            var f = new int[n];
            long hashSum = 0;
            void Sum(int start, int end)
            {
                ulong part = 0;
                for (int i = start; i < end; i++)
                {
                    s[i] = unchecked(a[i] + s[i]);
                    f[i] = (int)b.DF[i];
                    part = unchecked(part + EntryHash(b.Changed[i], a[i], s[i], f[i]));
                }
                Interlocked.Add(ref hashSum, unchecked((long)part));
            }
            const int chunk = 8192;
            if (n < 4 * chunk) Sum(0, n);
            else System.Threading.Tasks.Parallel.For(0, 1 + (n - 1) / chunk,
                k => Sum(k * chunk, k * chunk + Math.Min(chunk, n - k * chunk)));
            ulong hash = unchecked((ulong)hashSum);
            if (n != h.Folders || hash != h.Hash) throw new InvalidDataException("The scan " + info.Name + " does not add up (damaged).");
            return new State(b.Changed, a, s, f, hash, true); // Decode checked the order
        }

        static void ApplyDelta(Info info, Work w)
        {
            ReadFile(info, out var h, out var raw);
            if (h == null || h.IsKeyframe) throw new StaleException(info.Name + " changed");
            if (w.Hash != h.BaseHash) throw new StaleException("the base of " + info.Name + " changed");
            w.Apply(Body.Decode(raw, checkOrder: false)); // the dictionary does not need the order; the hash still checks everything
            if (w.Count != h.Folders || w.Hash != h.Hash) throw new InvalidDataException("The scan " + info.Name + " does not add up (damaged or built on a different scan).");
        }

        static State ReadV1(byte[] data)
        {
            var raw = new MemoryStream(data.Length * 4);
            using (var z = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress)) z.CopyTo(raw, 1 << 16);
            raw.Position = 0;
            using (var r = new BinaryReader(raw, Encoding.UTF8))
            {
                if (r.ReadString() != MagicV1) throw new InvalidDataException("Not a SpaceTide snapshot.");
                string root = r.ReadString();
                r.ReadInt64(); r.ReadInt64(); r.ReadInt64(); r.ReadInt32();
                int count = r.ReadInt32();
                if (count < 0 || count > 50_000_000) throw new InvalidDataException("damaged snapshot");
                // kept in file order (sorted only if it is ever encoded against); of exact duplicates the last one counts
                var paths = new string[count];
                var slot = new Dictionary<string, int>(count, StringComparer.Ordinal);
                var p = new string[count];
                var a = new long[count];
                var s = new long[count];
                var f = new int[count];
                int m = 0;
                for (int i = 0; i < count; i++)
                {
                    int parent = r.ReadInt32();
                    string name = r.ReadString();
                    if (parent >= i) throw new InvalidDataException("damaged snapshot");
                    string path = parent < 0 ? root.TrimEnd('\\') : paths[parent] + "\\" + name;
                    paths[i] = path;
                    if (!slot.TryGetValue(path, out int k))
                    {
                        slot.Add(path, k = m++);
                        p[k] = path;
                    }
                    a[k] = r.ReadInt64();
                    s[k] = r.ReadInt64();
                    f[k] = r.ReadInt32();
                }
                ulong h = 0;
                for (int k = 0; k < m; k++) h = unchecked(h + EntryHash(p[k], a[k], s[k], f[k]));
                if (m < count)
                {
                    Array.Resize(ref p, m);
                    Array.Resize(ref a, m);
                    Array.Resize(ref s, m);
                    Array.Resize(ref f, m);
                }
                return new State(p, a, s, f, h, false);
            }
        }

        static FileStream OpenRead(string file) =>
            new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);

        static int ReadFully(Stream s, byte[] buf, int off, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, off + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        // ------------------------------------------------------------------ cache of reconstructed states

        sealed class Cached
        {
            public string File;
            public ulong Ident;
            public WeakReference<State> State;
        }

        static readonly List<Cached> Cache = new List<Cached>(); // most recent first

        static State CacheGet(Info i)
        {
            lock (Gate)
            {
                for (int k = Cache.Count - 1; k >= 0; k--)
                {
                    var c = Cache[k];
                    if (!c.State.TryGetTarget(out var state))
                    {
                        Cache.RemoveAt(k);
                        continue;
                    }
                    if (c.Ident != i.Ident || !string.Equals(c.File, i.File, StringComparison.OrdinalIgnoreCase)) continue;
                    if (k > 0) { Cache.RemoveAt(k); Cache.Insert(0, c); }
                    return state;
                }
            }
            return null;
        }

        static void CachePut(Info i, State s)
        {
            lock (Gate)
            {
                Cache.RemoveAll(c => !c.State.TryGetTarget(out _) || string.Equals(c.File, i.File, StringComparison.OrdinalIgnoreCase));
                Cache.Insert(0, new Cached { File = i.File, Ident = i.Ident, State = new WeakReference<State>(s) });
                while (Cache.Count > CachedStates) Cache.RemoveAt(Cache.Count - 1);
            }
        }

        static void CacheRemove(string file)
        {
            lock (Gate) Cache.RemoveAll(c => string.Equals(c.File, file, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Drops reconstructed snapshot folder tables so post-scan cleanup returns private memory to baseline.</summary>
        internal static void TrimStateCache()
        {
            lock (Gate) Cache.Clear();
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Which named mutex serializes writers here ("Global", "Local", or "none" = within this process only).</summary>
        internal static string WriterLockKind => RootLock.LastKind;

        /// <summary>Forgets the cached states and (unless <paramref name="statesOnly"/>) the indexes (tests measure cold loading with it).</summary>
        internal static void ClearCaches(bool statesOnly = false)
        {
            lock (Gate)
            {
                Cache.Clear();
                if (!statesOnly) Indexes.Clear();
            }
        }
#endif
    }
}
