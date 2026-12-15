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
    /// <summary>
    /// History of past scans (every folder of at least 1 MB, with its size) so the Growth page can show which folders
    /// are actively eating space between scans.  Stored under %LOCALAPPDATA%\SpaceTide\snapshots\&lt;drive&gt;\.
    ///
    /// <para>File format "SCSNAP2" (one file per scan, named yyyyMMdd-HHmmss.snap):</para>
    /// <list type="bullet">
    /// <item>8 bytes "SCSNAP2\0", an int32 header length and an UNCOMPRESSED header: kind (0 = keyframe, 1 = delta),
    /// root path, time taken, used bytes, total on disk, files, number of folders, the base file name ("" for a
    /// keyframe), the base's state hash, this scan's state hash and the body's raw length.  Listing reads only this.</item>
    /// <item>A Deflate body.  A keyframe is a delta against the empty state, so there is one encoder: removed paths,
    /// then changed or added paths (both sorted ordinally, front coded), then three columns of zigzag varint
    /// differences (on disk, logical minus on disk, files) against the base's values for the same path.</item>
    /// </list>
    /// <para>A delta always names its base explicitly (the nearest older scan of the same root).  Every state carries an
    /// order-independent 64-bit hash of all its entries, which is checked after each reconstruction, so a wrong or
    /// changed base is reported instead of producing wrong numbers.  Old SCSNAP1 files are read as keyframes and never
    /// rewritten.  Files are only ever replaced atomically (temporary file + flush + MoveFileEx); deleting a scan first
    /// re-encodes the kept scans that build on it and only then deletes, so a crash at any point leaves every remaining
    /// file loadable.  Writers of one drive's history are serialized with a named mutex (another process, such as a
    /// scheduled headless scan, may save at the same time); readers take no lock and retry once if the files changed
    /// under them.  A per-folder index (index.dat, self-healing) keeps listing thousands of scans cheap.</para>
    /// <para>In parts: this file saves a scan; Snapshots.Format.cs is the state of one scan and its encoding,
    /// Snapshots.Load.cs puts a scan back together, Snapshots.Index.cs keeps each folder's index and writer lock,
    /// Snapshots.Manage.cs lists, thins out and deletes history, and Snapshots.Compare.cs finds what changed.</para>
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static partial class Snapshots
    {
        const string MagicV1 = "SCSNAP1";
        static readonly byte[] MagicV2 = { (byte)'S', (byte)'C', (byte)'S', (byte)'N', (byte)'A', (byte)'P', (byte)'2', 0 };
        static readonly byte[] IndexMagic = { (byte)'S', (byte)'C', (byte)'I', (byte)'D', (byte)'X', (byte)'2', 0, 0 };
        const string IndexName = "index.dat";
        const string NameFormat = "yyyyMMdd-HHmmss";

        /// <summary>History can be switched off (Settings); test runs never record any.</summary>
        public static bool Enabled = true;
        /// <summary>Scans older than this many days are removed after each save (0 = keep everything, the default).</summary>
        public static int KeepDays = 0;
        /// <summary>When true, older scans are thinned out after each save: hourly for a day, daily for a month, weekly after that.</summary>
        public static bool ThinOut = false;
        /// <summary>
        /// Reads the retention again just before a save applies it (the settings file, which another running SpaceTide
        /// may have changed since this one read it); null keeps <see cref="KeepDays"/> and <see cref="ThinOut"/>.
        /// </summary>
        public static Func<(int KeepDays, bool ThinOut)> ReadRetention;

        static (int KeepDays, bool ThinOut) Retention()
        {
            try { if (ReadRetention != null) return ReadRetention(); }
            catch { }
            return (KeepDays, ThinOut);
        }
        /// <summary>Smallest folder that is recorded.  Larger = smaller history files, coarser comparisons.</summary>
        public static long MinFolderBytes = 1L << 20;
        static long MinDirBytes => Math.Max(1L << 20, MinFolderBytes);

        // Keyframe policy.  A delta is written only when it is at most half the size of a keyframe, and a chain (keyframe
        // + deltas) is closed when it holds MaxChainDeltas deltas or its deltas together reach MaxChainBytes times the
        // keyframe's size: that bounds the work of reconstructing any scan.
        internal static int MaxChainDeltas = 64;
        internal static double MaxChainBytes = 1.5;
        internal static double MaxDeltaShare = 0.5;
        const int CachedStates = 3;

        public sealed class Info
        {
            public string File = "";
            public string RootPath = "";
            public DateTime Taken;
            public long UsedBytes, TotalAlloc;
            public int Files;
            /// <summary>Folders recorded in this scan.</summary>
            public int Folders;
            /// <summary>Size of this scan's history file.</summary>
            public long Bytes;
            /// <summary>True when the file holds every folder; false when it holds only the changes since an earlier scan.</summary>
            public bool IsKeyframe = true;

            internal string Name = "", Base = "";
            internal ulong Hash, BaseHash;
            internal int Version, RawLength;
            internal long Stamp; // last write time of the file (UTC ticks), with Bytes it tells when the file changed

            internal Info Clone() => (Info)MemberwiseClone();
            /// <summary>What a cached state must match: the content hash for SCSNAP2, the file itself for SCSNAP1.</summary>
            internal ulong Ident => Version >= 2 ? Hash : unchecked((ulong)Bytes * 0x9E3779B97F4A7C15UL ^ (ulong)Stamp);
            public override string ToString() => Taken.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        }

        public sealed class Entry
        {
            // One-based position in a loaded snapshot, used as a lookup hint during comparison.
            internal int LoadSlot;
            public long Alloc, Size;
            public int Files;
        }

        public sealed class Data
        {
            public Info Info;
            public readonly Dictionary<string, Entry> ByPath;
            public Data() : this(0) { }
            internal Data(int capacity) { ByPath = new Dictionary<string, Entry>(capacity, StringComparer.OrdinalIgnoreCase); }
        }

        public sealed class Change
        {
            public string Path = "";
            public int Node = -1;
            public long Then, Now;
            public long Delta => Now - Then;
            public bool IsNew => Then == 0 && Now > 0;
            public bool IsGone => Now == 0 && Then > 0;
        }

        /// <summary>One drive's (or folder's) history, for the settings page.</summary>
        public sealed class DriveHistory
        {
            public string RootPath = "";
            public int Count;
            public long Bytes;
            public DateTime First, Last;
        }

        // ================================================================== locations

        static string SnapRoot => AppData.Sub("snapshots");

        // a plain path keeps its readable folder name ("C__Users_me"); a set of folders gets a short one from a hash
        static string KeyFor(string rootPath) => ScanSet.FileKey(rootPath);

        /// <summary>
        /// The path recorded for the invisible top entry of a set.  Its folders are recorded under their own paths
        /// ("C:", "D:\Projects"), exactly as a scan of just that folder records them, so a folder in two sets - or
        /// scanned alone - is the same entry in each.  The top itself is never listed as a change.
        /// </summary>
        const string SetTop = "";

        internal static string DirFor(string rootPath) => Path.Combine(SnapRoot, KeyFor(rootPath));

        static bool SameRoot(string a, string b)
        {
            a ??= "";
            b ??= "";
            int la = a.Length, lb = b.Length;
            while (la > 0 && a[la - 1] == '\\') la--;
            while (lb > 0 && b[lb - 1] == '\\') lb--;
            return la == lb && string.Compare(a, 0, b, 0, la, StringComparison.OrdinalIgnoreCase) == 0;
        }

        /// <summary>Only folders of the history itself get an index file (never a folder a .snap file was merely opened from).</summary>
        static bool IsHistoryDir(string dir)
        {
            try
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd('\\'));
                return string.Equals(parent?.TrimEnd('\\'), Path.GetFullPath(SnapRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // ================================================================== saving

        public static void TrySave(FileTree t)
        {
            if (!Enabled || t == null) return;
            try { Save(t); } catch { }
        }

        /// <summary>Records the scan (as a delta against the previous scan of the same root when that is clearly smaller).</summary>
        public static string Save(FileTree t) => Save(t, t.ScannedAt, true);

        internal static string SavePart(FileTree tree, int node, string path, DateTime taken) =>
            SaveState(path, taken, tree.VolumeTotalBytes - tree.VolumeFreeBytes, tree.Alloc[node], tree.Files[node], FromTree(tree, node));

        internal static string Save(FileTree t, DateTime taken, bool includeParts)
        {
            // nothing of SpaceTide's own goes on a drive while its deleted files are looked for (AppData.HoldWrites)
            if (t.LiveSession != null || AppData.WritesHeld) return null;
            // A change to the ignore list must never look like data was deleted or added.
            t = t.FullIndex;
            if (!t.IsSet)
                return SavePart(t, t.Root, t.RootPath, taken);
            // A set: every folder in it goes on with its own history too - it is the same content as a scan of just
            // that folder - and the set has a history of its own, for exactly these folders.
            int s0 = t.ChildStart[t.Root], c0 = t.ChildCount[t.Root];
            for (int k = 0; includeParts && k < c0; k++)
            {
                int part = t.ChildList[s0 + k];
                if (t.Has(part, NodeFlags.Deleted)) continue;
                string path = t.GetName(part);
                long used = 0;
                if (t.PartUsedBytes == null || !t.PartUsedBytes.TryGetValue(path, out used))
                {
                    try { used = path.TrimEnd('\\').Length == 2 ? VolumeInfo.ForPath(path).UsedBytes : 0; } catch { used = 0; }
                }
                SaveState(path, taken, used, t.Alloc[part], t.Files[part], FromTree(t, part));
            }
            // With a folder missing (a drive that was not connected) the total would look as if it had been emptied:
            // such a scan is not a point of the set's history.
            if (t.MissingParts.Length > 0) return null;
            return SaveState(t.Target, taken, 0, t.Alloc[t.Root], t.Files[t.Root], FromTree(t, t.Root));
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Records a scan given as folder sizes (tests, and re-saving old history).</summary>
        internal static string Save(Data d) =>
            SaveState(d.Info.RootPath, d.Info.Taken, d.Info.UsedBytes, d.Info.TotalAlloc, d.Info.Files, FromData(d));
#endif

        /// <summary>The path an entry is recorded under: its own path; a set's top <see cref="SetTop"/>.</summary>
        internal static string KeyOf(FileTree t, int node) =>
            node == t.Root ? (t.IsSet ? SetTop : t.RootPath.TrimEnd('\\')) : t.GetPath(node).TrimEnd('\\');

        /// <summary>The recorded path of a child, from its parent's.</summary>
        static string ChildKey(FileTree t, int parent, string parentKey, int child) =>
            t.IsSet && parent == t.Root ? t.GetName(child).TrimEnd('\\') : parentKey + "\\" + t.GetName(child);

        static State FromTree(FileTree t, int start)
        {
            var paths = new List<string>(4096);
            var alloc = new List<long>(4096);
            var size = new List<long>(4096);
            var files = new List<int>(4096);
            var stack = new Stack<KeyValuePair<int, string>>();
            stack.Push(new KeyValuePair<int, string>(start, KeyOf(t, start)));
            while (stack.Count > 0)
            {
                var kv = stack.Pop();
                int n = kv.Key;
                paths.Add(kv.Value);
                alloc.Add(t.Alloc[n]);
                size.Add(t.Size[n]);
                files.Add(t.Files[n]);
                int s = t.ChildStart[n], c = t.ChildCount[n];
                bool top = t.IsSet && n == t.Root;   // a set's folders are recorded whatever their size
                for (int k = c - 1; k >= 0; k--)
                {
                    int ch = t.ChildList[s + k];
                    if (t.IsDir(ch) && (top || t.Alloc[ch] >= MinDirBytes) && !t.Has(ch, NodeFlags.Virtual))
                        stack.Push(new KeyValuePair<int, string>(ch, ChildKey(t, n, kv.Value, ch)));
                }
            }
            return State.Build(paths, alloc, size, files);
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        static State FromData(Data d)
        {
            int n = d.ByPath.Count;
            var paths = new List<string>(n);
            var alloc = new List<long>(n);
            var size = new List<long>(n);
            var files = new List<int>(n);
            foreach (var kv in d.ByPath)
            {
                paths.Add(kv.Key);
                alloc.Add(kv.Value.Alloc);
                size.Add(kv.Value.Size);
                files.Add(kv.Value.Files);
            }
            return State.Build(paths, alloc, size, files);
        }
#endif

        static string SaveState(string rootPath, DateTime taken, long used, long totalAlloc, int files, State s)
        {
            string dir = DirFor(rootPath);
            string name = taken.ToString(NameFormat, CultureInfo.InvariantCulture) + ".snap";
            var idx = IndexOf(dir);
            using (new RootLock(dir))
            {
                Directory.CreateDirectory(dir); // under the lock: a writer deleting the last scan removes the folder
                CleanTemp(dir);
                var list = Refresh(idx);
                // Keep legacy names. Two distinct readings in the same second each get their own point.
                var existing = idx.Get(name);
                if (existing?.Taken != taken)
                {
                    string precise = taken.ToString(NameFormat + "-fffffff", CultureInfo.InvariantCulture) + ".snap";
                    if (existing != null || idx.Get(precise) != null) name = precise;
                }
                string file = Path.Combine(dir, name);
                if (list.Any(i => !i.IsKeyframe && string.Equals(i.Base, name, StringComparison.OrdinalIgnoreCase))) return file;
                Info baseInfo = null;
                foreach (var i in list)
                    if (i.Taken < taken && SameRoot(i.RootPath, rootPath)) baseInfo = i;
                State bs = null;
                Chain chain = default;
                if (baseInfo != null)
                {
                    try { bs = LoadState(idx, baseInfo.Name); } catch { bs = null; } // unreadable base: start a new chain
                    chain = ChainOf(idx, baseInfo);
                }
                var enc = Choose(s, bs, chain, 0, 0);
                var h = new Info
                {
                    RootPath = rootPath,
                    Taken = taken,
                    UsedBytes = used,
                    TotalAlloc = totalAlloc,
                    Files = files,
                    Folders = s.Count,
                    IsKeyframe = enc.Key,
                    Name = name,
                    Base = enc.Key ? "" : baseInfo.Name,
                    BaseHash = enc.Key ? 0 : bs.Hash,
                    Hash = s.Hash,
                    Version = 2,
                    RawLength = enc.Raw,
                };
                WriteSnap(dir, h, enc.Body);
                idx.Put(h);
                CachePut(h, s);
                var (keepDays, thinOut) = Retention();
                if (keepDays > 0 || thinOut) ApplyRetentionLocked(idx, DateTime.Now, keepDays, thinOut);
                WriteIndex(idx);
                return file;
            }
        }

        sealed class Encoded
        {
            public byte[] Body;
            public int Raw;
            public bool Key;
        }

        static Encoded Encode(State b, State s)
        {
            var body = EncodeBody(b ?? State.Empty, s).Compress(out int length);
            return new Encoded { Body = body, Raw = length, Key = b == null };
        }

        /// <summary>
        /// Keyframe or delta: a delta only when there is a readable base, the chain stays within its bounds (including the
        /// scans that already build on this one, <paramref name="downDeltas"/> / <paramref name="downBytes"/>), and the delta
        /// is at most half the size of a keyframe.
        /// </summary>
        static Encoded Choose(State s, State bs, Chain chain, int downDeltas, long downBytes)
        {
            if (bs != null && chain.Ok && chain.Deltas + 1 + downDeltas <= MaxChainDeltas)
            {
                var d = Encode(bs, s);
                if (chain.DeltaBytes + d.Body.Length + downBytes <= MaxChainBytes * chain.KeyBytes)
                {
                    // the chain's keyframe, scaled to this scan's folder count, is a good guess of a keyframe's size
                    double guess = chain.KeyBytes * Math.Min(1.0, s.Count / (double)Math.Max(1, chain.KeyFolders));
                    if (d.Body.Length <= 0.8 * MaxDeltaShare * guess) return d;
                    var k = Encode(null, s);
                    return d.Body.Length <= MaxDeltaShare * k.Body.Length ? d : k;
                }
            }
            return Encode(null, s);
        }

        struct Chain
        {
            public bool Ok;
            public int Deltas, KeyFolders;
            public long DeltaBytes, KeyBytes;
        }

        /// <summary>The chain from <paramref name="f"/> back to its keyframe, from the index (no file is opened).</summary>
        static Chain ChainOf(DirIndex idx, Info f)
        {
            var c = new Chain();
            lock (idx.Sync)
            {
                var cur = f;
                for (int guard = 0; !cur.IsKeyframe; guard++)
                {
                    c.Deltas++;
                    c.DeltaBytes += cur.Bytes;
                    if (guard > 100000 || !idx.ByName.TryGetValue(cur.Base, out cur)) return default;
                }
                // an SCSNAP1 keyframe is ~1.4x the size of the same scan in SCSNAP2 and slower to read: budget as for the latter
                c.KeyBytes = cur.Version >= 2 ? cur.Bytes : cur.Bytes * 7 / 10;
                c.KeyFolders = cur.Folders;
                c.Ok = true;
            }
            return c;
        }

        static void WriteSnap(string dir, Info h, byte[] body)
        {
            string file = Path.Combine(dir, h.Name);
            string tmp = file + ".tmp";
            byte[] head = HeaderBytes(h);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
            {
                fs.Write(MagicV2, 0, MagicV2.Length);
                fs.Write(BitConverter.GetBytes(head.Length), 0, 4);
                fs.Write(head, 0, head.Length);
                fs.Write(body, 0, body.Length);
                fs.Flush(true); // on disk before it replaces anything
            }
            ReplaceWith(tmp, file);
            var fi = new FileInfo(file);
            h.File = file;
            h.Bytes = fi.Length;
            h.Stamp = fi.LastWriteTimeUtc.Ticks;
        }

        static byte[] HeaderBytes(Info h)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write((byte)(h.IsKeyframe ? 0 : 1));
                w.Write(h.RootPath);
                w.Write(h.Taken.ToBinary());
                w.Write(h.UsedBytes);
                w.Write(h.TotalAlloc);
                w.Write(h.Files);
                w.Write(h.Folders);
                w.Write(h.Base);
                w.Write(h.BaseHash);
                w.Write(h.Hash);
                w.Write(h.RawLength);
            }
            return ms.ToArray();
        }

        static Info ParseHeader(BinaryReader r) => new Info
        {
            Version = 2,
            IsKeyframe = r.ReadByte() == 0,
            RootPath = r.ReadString(),
            Taken = DateTime.FromBinary(r.ReadInt64()),
            UsedBytes = r.ReadInt64(),
            TotalAlloc = r.ReadInt64(),
            Files = r.ReadInt32(),
            Folders = r.ReadInt32(),
            Base = r.ReadString(),
            BaseHash = r.ReadUInt64(),
            Hash = r.ReadUInt64(),
            RawLength = r.ReadInt32(),
        };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string existing, string replacement, uint flags);

        /// <summary>Atomically puts <paramref name="tmp"/> in place of <paramref name="file"/> (replace + write-through).</summary>
        internal static void ReplaceWith(string tmp, string file)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (MoveFileExW(tmp, file, 1 /* REPLACE_EXISTING */ | 8 /* WRITE_THROUGH */)) return;
                int err = Marshal.GetLastWin32Error();
                // access denied / sharing violation / lock violation: a reader without delete sharing or a virus scanner
                if (attempt >= 20 || (err != 5 && err != 32 && err != 33))
                {
                    try { File.Delete(tmp); } catch { }
                    throw new IOException("Could not write " + Path.GetFileName(file) + ": " + new Win32Exception(err).Message);
                }
                Thread.Sleep(50);
            }
        }

        static void CleanTemp(string dir)
        {
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.tmp"))
                {
                    // snapshot temporaries are only written under the lock we hold; index temporaries by anyone
                    bool snapTmp = f.Name.EndsWith(".snap.tmp", StringComparison.OrdinalIgnoreCase);
                    if (snapTmp || (DateTime.UtcNow - f.LastWriteTimeUtc).TotalMinutes > 10)
                        try { f.Delete(); } catch { }
                }
            }
            catch { }
        }
    }
}
