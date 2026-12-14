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
    // Snapshots, each history folder's index and the lock that serializes its writers.  The file format and how the parts fit together: Snapshots.cs.
    public static partial class Snapshots
    {
        // ------------------------------------------------------------------ the index

        sealed class DirIndex
        {
            public readonly string Dir;
            public readonly object Sync = new object();
            public readonly Dictionary<string, Info> ByName = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, (long len, long stamp)> Bad = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
            public bool FileRead, Dirty;
            List<Info> _sorted;

            public DirIndex(string dir) { Dir = dir; }

            public void Reset()
            {
                ByName.Clear();
                Bad.Clear();
                _sorted = null;
                FileRead = false;
                Dirty = false;
            }

            public Info Get(string name)
            {
                lock (Sync) return ByName.TryGetValue(name, out var i) ? i : null;
            }

            public void Put(Info i)
            {
                lock (Sync)
                {
                    ByName[i.Name] = i;
                    Bad.Remove(i.Name);
                    _sorted = null;
                    Dirty = true;
                }
            }

            public void Remove(string name)
            {
                lock (Sync)
                {
                    if (ByName.Remove(name)) { _sorted = null; Dirty = true; }
                }
            }

            /// <summary>Oldest first (call with Sync held).</summary>
            public List<Info> Sorted()
            {
                if (_sorted == null)
                {
                    _sorted = ByName.Values.ToList();
                    _sorted.Sort((a, b) => a.Taken.CompareTo(b.Taken));
                }
                return _sorted;
            }

            public void Changed() => _sorted = null;
        }

        static readonly object Gate = new object();
        static readonly Dictionary<string, DirIndex> Indexes = new Dictionary<string, DirIndex>(StringComparer.OrdinalIgnoreCase);

        static DirIndex IndexOf(string dir)
        {
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            lock (Gate)
            {
                if (!Indexes.TryGetValue(dir, out var idx)) Indexes[dir] = idx = new DirIndex(dir);
                return idx;
            }
        }

        /// <summary>
        /// Brings the index in line with the folder: one enumeration (names, sizes and times come with it), headers read
        /// only for files that are new or changed, entries of vanished files dropped.  Returns the scans oldest first.
        /// </summary>
        static List<Info> Refresh(DirIndex idx)
        {
            lock (idx.Sync)
            {
                if (!Directory.Exists(idx.Dir))
                {
                    if (idx.ByName.Count > 0 || idx.Bad.Count > 0) idx.Reset();
                    return new List<Info>();
                }
                if (!idx.FileRead)
                {
                    idx.FileRead = true;
                    ReadIndex(idx);
                }
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool changed = false;
                foreach (var fi in new DirectoryInfo(idx.Dir).EnumerateFiles("*.snap"))
                {
                    string name = fi.Name;
                    if (!name.EndsWith(".snap", StringComparison.OrdinalIgnoreCase)) continue;
                    seen.Add(name);
                    long len = fi.Length, stamp = fi.LastWriteTimeUtc.Ticks;
                    if (idx.ByName.TryGetValue(name, out var known) && known.Bytes == len && known.Stamp == stamp) continue;
                    if (idx.Bad.TryGetValue(name, out var bad) && bad.len == len && bad.stamp == stamp) continue;
                    var h = ReadHeader(fi.FullName);
                    changed = true;
                    if (h == null)
                    {
                        idx.ByName.Remove(name);
                        idx.Bad[name] = (len, stamp);
                        continue;
                    }
                    h.Name = name;
                    h.File = fi.FullName;
                    h.Bytes = len;
                    h.Stamp = stamp;
                    idx.ByName[name] = h;
                    idx.Bad.Remove(name);
                }
                if (idx.ByName.Count != seen.Count || idx.Bad.Keys.Any(k => !seen.Contains(k)))
                {
                    foreach (var gone in idx.ByName.Keys.Where(k => !seen.Contains(k)).ToList()) { idx.ByName.Remove(gone); changed = true; }
                    foreach (var gone in idx.Bad.Keys.Where(k => !seen.Contains(k)).ToList()) idx.Bad.Remove(gone);
                }
                if (changed)
                {
                    idx.Changed();
                    idx.Dirty = true;
                }
                return idx.Sorted();
            }
        }

        static Info ReadHeader(string file)
        {
            try
            {
                using (var fs = OpenRead(file))
                {
                    var head = new byte[12];
                    if (ReadFully(fs, head, 0, 12) == 12 && IsV2(head))
                    {
                        int len = BitConverter.ToInt32(head, 8);
                        if (len <= 0 || len > 1 << 20) return null;
                        var buf = new byte[len];
                        if (ReadFully(fs, buf, 0, len) != len) return null;
                        using (var r = new BinaryReader(new MemoryStream(buf), Encoding.UTF8)) return ParseHeader(r);
                    }
                    fs.Position = 0;
                    using (var z = new DeflateStream(fs, CompressionMode.Decompress, true))
                    using (var r = new BinaryReader(z, Encoding.UTF8))
                    {
                        if (r.ReadString() != MagicV1) return null;
                        return new Info
                        {
                            Version = 1,
                            IsKeyframe = true,
                            RootPath = r.ReadString(),
                            Taken = DateTime.FromBinary(r.ReadInt64()),
                            UsedBytes = r.ReadInt64(),
                            TotalAlloc = r.ReadInt64(),
                            Files = r.ReadInt32(),
                            Folders = r.ReadInt32(),
                        };
                    }
                }
            }
            catch { return null; }
        }

        static bool IsV2(byte[] b)
        {
            if (b.Length < MagicV2.Length) return false;
            for (int i = 0; i < MagicV2.Length; i++)
                if (b[i] != MagicV2[i]) return false;
            return true;
        }

        static void ReadIndex(DirIndex idx)
        {
            try
            {
                string path = Path.Combine(idx.Dir, IndexName);
                if (!File.Exists(path)) return;
                using (var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)), Encoding.UTF8))
                {
                    if (!r.ReadBytes(8).SequenceEqual(IndexMagic)) return;
                    int n = r.ReadInt32();
                    var tmp = new List<Info>(n);
                    for (int k = 0; k < n; k++)
                    {
                        string name = r.ReadString();
                        long bytes = r.ReadInt64(), stamp = r.ReadInt64();
                        int version = r.ReadByte();
                        var i = ParseHeader(r);
                        i.Version = version;
                        i.Name = name;
                        i.File = Path.Combine(idx.Dir, name);
                        i.Bytes = bytes;
                        i.Stamp = stamp;
                        tmp.Add(i);
                    }
                    foreach (var i in tmp) idx.ByName[i.Name] = i;
                    idx.Changed();
                }
            }
            catch { } // a damaged index is rebuilt from the files
        }

        /// <summary>Writes the index if it changed (atomically; it is only a cache of the headers, the files are the truth).</summary>
        static void WriteIndex(DirIndex idx)
        {
            if (!IsHistoryDir(idx.Dir)) return;
            byte[] data;
            lock (idx.Sync)
            {
                if (!idx.Dirty || !Directory.Exists(idx.Dir)) return;
                var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(IndexMagic);
                    var all = idx.Sorted();
                    w.Write(all.Count);
                    foreach (var i in all)
                    {
                        w.Write(i.Name);
                        w.Write(i.Bytes);
                        w.Write(i.Stamp);
                        w.Write((byte)i.Version);
                        w.Write(HeaderBytes(i));
                    }
                }
                data = ms.ToArray();
                idx.Dirty = false;
            }
            string tmp = Path.Combine(idx.Dir, "index-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(tmp, data);
                ReplaceWith(tmp, Path.Combine(idx.Dir, IndexName));
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                lock (idx.Sync) idx.Dirty = true;
            }
        }

        /// <summary>Listing heals the index; it saves it only when no writer is busy with this folder.</summary>
        static void SaveIndexIfIdle(DirIndex idx)
        {
            if (!idx.Dirty) return;
            using (var l = RootLock.TryTake(idx.Dir))
                if (l != null) WriteIndex(idx);
        }

        // ================================================================== the lock for writers

        /// <summary>
        /// Serializes writers of one history folder: within this process (a monitor) and across processes and sessions (a
        /// Global\ named mutex that everyone may open, so an elevated and a normal instance can share it; Local\ if that is
        /// not possible).  Released on the thread that took it.
        /// </summary>
        sealed class RootLock : IDisposable
        {
            static readonly Dictionary<string, object> Monitors = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            readonly object _mon;
            Mutex _m;
            bool _owned, _entered;

            public RootLock(string dir) : this(dir, 120_000, true) { }

            RootLock(string dir, int timeoutMs, bool throwOnTimeout)
            {
                dir = Path.GetFullPath(dir).TrimEnd('\\');
                lock (Monitors)
                {
                    if (!Monitors.TryGetValue(dir, out _mon)) Monitors[dir] = _mon = new object();
                }
                _entered = Monitor.TryEnter(_mon, timeoutMs);
                if (!_entered)
                {
                    if (throwOnTimeout) throw new TimeoutException("The scan history is busy.");
                    return;
                }
                _m = CreateMutex(dir);
                if (_m == null) { _owned = false; return; }
                try { _owned = _m.WaitOne(timeoutMs); }
                catch (AbandonedMutexException) { _owned = true; } // its owner died; the files are consistent at every step
                if (!_owned)
                {
                    Dispose();
                    if (throwOnTimeout) throw new TimeoutException("The scan history is busy.");
                }
            }

            public bool Held => _entered && (_owned || _m == null);

            /// <summary>The lock if nobody holds it right now, else null.</summary>
            public static RootLock TryTake(string dir)
            {
                var l = new RootLock(dir, 0, false);
                if (l.Held) return l;
                l.Dispose();
                return null;
            }

            /// <summary>Which mutex the last lock got: "Global", "Local" (this session only) or "none" (this process only).</summary>
            internal static string LastKind = "";

            static Mutex CreateMutex(string dir)
            {
                string name = "Spacetide.History." + Fnv(dir.ToUpperInvariant()).ToString("x16", CultureInfo.InvariantCulture);
                try
                {
                    var sec = new MutexSecurity();
                    sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Allow));
                    var m = new Mutex(false, @"Global\" + name, out _, sec);
                    LastKind = "Global";
                    return m;
                }
                catch { }
                try
                {
                    var m = new Mutex(false, @"Local\" + name);
                    LastKind = "Local";
                    return m;
                }
                catch
                {
                    LastKind = "none";
                    return null;
                }
            }

            static ulong Fnv(string s)
            {
                ulong h = 14695981039346656037UL;
                unchecked
                {
                    foreach (char c in s) h = (h ^ c) * 1099511628211UL;
                }
                return h;
            }

            public void Dispose()
            {
                if (_m != null)
                {
                    if (_owned)
                    {
                        try { _m.ReleaseMutex(); } catch { }
                        _owned = false;
                    }
                    _m.Dispose();
                    _m = null;
                }
                if (_entered)
                {
                    _entered = false;
                    Monitor.Exit(_mon);
                }
            }
        }
    }
}
