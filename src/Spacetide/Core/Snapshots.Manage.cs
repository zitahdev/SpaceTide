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
    // Snapshots, listing the history, retention and deleting.  The file format and how the parts fit together: Snapshots.cs.
    public static partial class Snapshots
    {
        // ================================================================== retention and deleting

        /// <summary>
        /// Thins the history out the further back it goes (when <paramref name="thinOut"/>): one scan per hour for the last
        /// day, one per day for the last month, one per week before that; and nothing older than <paramref name="keepDays"/>
        /// (0 = no age limit).  The newest is always kept.
        /// </summary>
        internal static List<string> ToDelete(IList<KeyValuePair<string, DateTime>> newestFirst, DateTime now, int keepDays, bool thinOut = true)
        {
            var delete = new List<string>();
            var seen = new HashSet<string>();
            for (int i = 0; i < newestFirst.Count; i++)
            {
                var taken = newestFirst[i].Value;
                double ageDays = (now - taken).TotalDays;
                if (i == 0) { seen.Add(Bucket(taken, ageDays)); continue; }
                if ((keepDays > 0 && ageDays > keepDays) || (thinOut && !seen.Add(Bucket(taken, ageDays)))) delete.Add(newestFirst[i].Key);
            }
            return delete;
        }

        static string Bucket(DateTime taken, double ageDays)
        {
            if (ageDays < 1) return "h" + taken.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
            if (ageDays < 31) return "d" + taken.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            return "w" + taken.Year.ToString(CultureInfo.InvariantCulture) + "-" + ((taken.DayOfYear - 1) / 7).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Applies the current retention (KeepDays, ThinOut) to every recorded drive.  Returns how many scans were deleted.</summary>
        public static int ApplyRetention()
        {
            int n = 0;
            foreach (string dir in HistoryDirs())
                try
                {
                    var idx = IndexOf(dir);
                    using (new RootLock(dir))
                    {
                        n += ApplyRetentionLocked(idx, DateTime.Now, KeepDays, ThinOut);
                        Finish(idx);
                    }
                }
                catch { }
            return n;
        }

#if TESTS   // the developer copy only: tests and checks use it
        /// <summary>The current retention for one root at a given time (tests).</summary>
        internal static int ApplyRetention(string rootPath, DateTime now)
        {
            string dir = DirFor(rootPath);
            if (!Directory.Exists(dir)) return 0;
            var idx = IndexOf(dir);
            using (new RootLock(dir))
            {
                int n = ApplyRetentionLocked(idx, now, KeepDays, ThinOut);
                Finish(idx);
                return n;
            }
        }
#endif

        static int ApplyRetentionLocked(DirIndex idx, DateTime now, int keepDays, bool thinOut)
        {
            if (keepDays <= 0 && !thinOut) return 0;
            var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in Refresh(idx).GroupBy(i => i.RootPath.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase))
            {
                var newestFirst = root.OrderByDescending(i => i.Taken)
                    .Select(i => new KeyValuePair<string, DateTime>(i.Name, i.Taken)).ToList();
                foreach (string n in ToDelete(newestFirst, now, keepDays, thinOut)) drop.Add(n);
            }
            return drop.Count == 0 ? 0 : DeleteLocked(idx, drop);
        }

        /// <summary>
        /// Deletes the given scans.  Kept scans that build on a deleted one are re-encoded first (against the nearest kept
        /// older scan, or as a keyframe), so every remaining scan stays loadable.  Returns how many were deleted.
        /// </summary>
        public static int Delete(IEnumerable<Info> scans)
        {
            int n = 0;
            foreach (var g in scans.Where(s => s != null && !string.IsNullOrEmpty(s.File))
                         .GroupBy(s => Path.GetDirectoryName(Path.GetFullPath(s.File)), StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(g.Key)) continue;
                var idx = IndexOf(g.Key);
                using (new RootLock(g.Key))
                {
                    n += DeleteLocked(idx, new HashSet<string>(g.Select(s => Path.GetFileName(s.File)), StringComparer.OrdinalIgnoreCase));
                    Finish(idx);
                }
            }
            return n;
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Deletes every scan taken before <paramref name="cutoff"/>, of one root or (null) of every root.</summary>
        public static int DeleteOlderThan(string rootPath, DateTime cutoff)
        {
            int n = 0;
            foreach (string dir in rootPath == null ? HistoryDirs() : new List<string> { DirFor(rootPath) })
            {
                if (!Directory.Exists(dir)) continue;
                var idx = IndexOf(dir);
                using (new RootLock(dir))
                {
                    var drop = new HashSet<string>(Refresh(idx).Where(i => i.Taken < cutoff && (rootPath == null || SameRoot(i.RootPath, rootPath))).Select(i => i.Name),
                        StringComparer.OrdinalIgnoreCase);
                    if (drop.Count > 0) n += DeleteLocked(idx, drop);
                    Finish(idx);
                }
            }
            return n;
        }
#endif

        /// <summary>Deletes the whole history of one drive (or scanned folder).</summary>
        public static int DeleteDrive(string rootPath)
        {
            string dir = DirFor(rootPath);
            if (!Directory.Exists(dir)) return 0;
            var idx = IndexOf(dir);
            int n;
            using (new RootLock(dir))
            {
                var all = Refresh(idx);
                n = DeleteLocked(idx, new HashSet<string>(all.Where(i => SameRoot(i.RootPath, rootPath)).Select(i => i.Name), StringComparer.OrdinalIgnoreCase));
                if (n == all.Count) RemoveDir(idx); // with whatever unreadable files were left in it
                else Finish(idx);
            }
            return n;
        }

        /// <summary>Deletes the whole history (every drive).</summary>
        public static void DeleteAll()
        {
            foreach (string dir in HistoryDirs())
                try
                {
                    var idx = IndexOf(dir);
                    using (new RootLock(dir))
                    {
                        DeleteLocked(idx, new HashSet<string>(Refresh(idx).Select(i => i.Name), StringComparer.OrdinalIgnoreCase));
                        RemoveDir(idx);
                    }
                }
                catch { }
        }

        /// <summary>After deleting: a folder with no scans left goes (with its index); otherwise the index is saved.</summary>
        static void Finish(DirIndex idx)
        {
            bool empty;
            lock (idx.Sync) empty = idx.ByName.Count == 0 && idx.Bad.Count == 0;
            if (empty) RemoveDir(idx);
            else WriteIndex(idx);
        }

        /// <summary>After every scan was deleted newest first: the rest (index, unreadable files) and the folder.</summary>
        static void RemoveDir(DirIndex idx)
        {
            try { Directory.Delete(idx.Dir, true); } catch { }
            lock (idx.Sync) idx.Reset();
        }

        static int DeleteLocked(DirIndex idx, HashSet<string> drop)
        {
            var list = Refresh(idx);
            drop = new HashSet<string>(list.Where(i => drop.Contains(i.Name)).Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
            if (drop.Count == 0) return 0;

            // the longest chain that already builds on each scan (an overestimate: it still counts the scans being deleted)
            var down = new Dictionary<string, (int n, long b)>(StringComparer.OrdinalIgnoreCase);
            for (int k = list.Count - 1; k >= 0; k--)
            {
                var f = list[k];
                if (f.IsKeyframe) continue;
                down.TryGetValue(f.Name, out var mine);
                down.TryGetValue(f.Base, out var cur);
                down[f.Base] = (Math.Max(cur.n, mine.n + 1), Math.Max(cur.b, mine.b + f.Bytes));
            }

            // 1. re-encode, oldest first, every kept scan whose base goes
            var lastKept = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase); // per root
            foreach (var f in list)
            {
                if (drop.Contains(f.Name)) continue;
                string root = f.RootPath.TrimEnd('\\');
                lastKept.TryGetValue(root, out var g);
                lastKept[root] = f;
                if (f.IsKeyframe || !drop.Contains(f.Base)) continue;
                try
                {
                    var sf = LoadState(idx, f.Name);
                    State sg = null;
                    Chain chain = default;
                    if (g != null)
                    {
                        try { sg = LoadState(idx, g.Name); } catch { sg = null; }
                        chain = ChainOf(idx, idx.Get(g.Name) ?? g);
                    }
                    down.TryGetValue(f.Name, out var d);
                    var enc = Choose(sf, sg, chain, d.n, d.b);
                    var h = f.Clone();
                    h.IsKeyframe = enc.Key;
                    h.Base = enc.Key ? "" : g.Name;
                    h.BaseHash = enc.Key ? 0 : sg.Hash;
                    h.Hash = sf.Hash;
                    h.Folders = sf.Count;
                    h.Version = 2;
                    h.RawLength = enc.Raw;
                    WriteSnap(idx.Dir, h, enc.Body);
                    idx.Put(h);
                    CachePut(h, sf);
                }
                catch { } // unreadable already: leave it (its old base is then kept, below)
            }

            // 2. delete what no kept scan needs any more, newest first (so a crash leaves the older ones loadable)
            var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (idx.Sync)
            {
                foreach (var f in idx.ByName.Values)
                {
                    if (drop.Contains(f.Name)) continue;
                    var cur = f;
                    for (int guard = 0; !cur.IsKeyframe && guard < 100000; guard++)
                    {
                        if (!idx.ByName.TryGetValue(cur.Base, out cur)) break;
                        if (drop.Contains(cur.Name) && !needed.Add(cur.Name)) break;
                    }
                }
            }
            int deleted = 0;
            foreach (string name in drop.Where(n => !needed.Contains(n)).OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase))
            {
                string file = Path.Combine(idx.Dir, name);
                try
                {
                    File.Delete(file);
                    deleted++;
                    idx.Remove(name);
                    CacheRemove(file);
                }
                catch { }
            }
            return deleted;
        }

        // ================================================================== listing

        /// <summary>The scans of one root, newest first.  Reads only the index and file headers, never a body.</summary>
        public static List<Info> List(string rootPath)
        {
            var result = new List<Info>();
            try
            {
                string dir = DirFor(rootPath);
                if (!Directory.Exists(dir)) return result;
                var idx = IndexOf(dir);
                var all = Refresh(idx);
                for (int k = all.Count - 1; k >= 0; k--)
                    if (SameRoot(all[k].RootPath, rootPath)) result.Add(all[k].Clone());
                SaveIndexIfIdle(idx);
            }
            catch { }
            return result;
        }

        /// <summary>Every recorded drive (or scanned folder) with how many scans it has and the space they take.</summary>
        public static List<DriveHistory> Drives()
        {
            var result = new List<DriveHistory>();
            foreach (string dir in HistoryDirs())
            {
                try
                {
                    var idx = IndexOf(dir);
                    var all = Refresh(idx);
                    foreach (var g in all.GroupBy(i => i.RootPath.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase))
                        result.Add(new DriveHistory
                        {
                            RootPath = g.Last().RootPath,
                            Count = g.Count(),
                            Bytes = g.Sum(i => i.Bytes),
                            First = g.Min(i => i.Taken),
                            Last = g.Max(i => i.Taken),
                        });
                    SaveIndexIfIdle(idx);
                }
                catch { }
            }
            result.Sort((a, b) => string.Compare(a.RootPath, b.RootPath, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>Disk space used by the whole history, and how many scans that is.</summary>
        public static long TotalBytes(out int count)
        {
            long bytes = 0;
            count = 0;
            try
            {
                if (!Directory.Exists(SnapRoot)) return 0;
                foreach (var f in new DirectoryInfo(SnapRoot).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    bytes += f.Length;
                    if (f.Name.EndsWith(".snap", StringComparison.OrdinalIgnoreCase)) count++;
                }
            }
            catch { }
            return bytes;
        }

        static List<string> HistoryDirs()
        {
            try
            {
                return Directory.Exists(SnapRoot) ? Directory.GetDirectories(SnapRoot).ToList() : new List<string>();
            }
            catch { return new List<string>(); }
        }
    }
}
