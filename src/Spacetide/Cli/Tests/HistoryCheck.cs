using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Spacetide.Core;

namespace Spacetide.Cli
{
    /// <summary>
    /// --history-check &lt;folder of .snap files&gt; &lt;empty scratch dir&gt;: takes a copy of real growth history (SCSNAP1),
    /// re-saves it as an SCSNAP2 chain in a scratch data folder and checks that every scan reads back exactly as it was,
    /// before and after deleting scans; reports sizes and times, and the worst case on a long made-up chain.  The source
    /// folder is only read; everything is written below the scratch directory.
    /// </summary>
    static class HistoryCheck
    {
        static int _fail;

        static void Check(StringBuilder sb, bool ok, string what)
        {
            sb.AppendLine((ok ? "PASS  " : "FAIL  ") + what);
            if (!ok) _fail++;
        }

        /// <summary>
        /// Times are reported against their target but do not fail the check: they depend on what else this machine is
        /// doing (TIME = within the target, SLOW = over it).
        /// </summary>
        static void Timing(StringBuilder sb, bool ok, string what) => sb.AppendLine((ok ? "TIME  " : "SLOW  ") + what);

        public static bool Run(StringBuilder sb, string source, string scratch)
        {
            _fail = 0;
            scratch = Path.GetFullPath(scratch);
            if (Directory.Exists(scratch) && Directory.EnumerateFileSystemEntries(scratch).Any())
                throw new InvalidOperationException("The scratch directory must be empty or not exist: " + scratch);
            Directory.CreateDirectory(scratch);
            string oldData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            int keepDays = Snapshots.KeepDays;
            bool thinOut = Snapshots.ThinOut;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(scratch, "data"));
            Snapshots.KeepDays = 0;
            Snapshots.ThinOut = false;
            Snapshots.ClearCaches();
            try
            {
                sb.AppendLine();
                sb.AppendLine("=== Growth history check: " + source + " (scratch " + scratch + ") ===");
                Body(sb, source, scratch);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", oldData);
                Snapshots.KeepDays = keepDays;
                Snapshots.ThinOut = thinOut;
                Snapshots.ClearCaches();
            }
            sb.AppendLine(_fail == 0 ? "ALL HISTORY CHECKS PASSED" : _fail + " HISTORY CHECK(S) FAILED");
            return _fail == 0;
        }

        static void Body(StringBuilder sb, string source, string scratch)
        {
            var src = Directory.GetFiles(source, "*.snap").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
            if (src.Count == 0) throw new ArgumentException("No .snap files in " + source);
            string v1dir = Path.Combine(scratch, "v1");
            Directory.CreateDirectory(v1dir);
            var copies = new List<string>();
            foreach (string f in src)
            {
                string c = Path.Combine(v1dir, Path.GetFileName(f));
                File.Copy(f, c);
                copies.Add(c);
            }

            // ---- 1. the old files, read by an independent copy of the old reader and by the new store
            sb.AppendLine("-- 1. SCSNAP1 files read by the new store --");
            var originals = new List<Snapshots.Data>();
            var byName = new Dictionary<string, Snapshots.Data>(StringComparer.OrdinalIgnoreCase);
            long v1Total = 0;
            foreach (string f in copies)
            {
                Snapshots.Data reference;
                try { reference = ReadV1Reference(f); }
                catch (Exception ex) when (ex is InvalidDataException || ex is EndOfStreamException)
                {
                    Check(sb, false, $"{Path.GetFileName(f)} could not be read as a legacy SCSNAP1 snapshot. Use a folder containing only SCSNAP1 files.");
                    return;
                }
                var sw = Stopwatch.StartNew();
                var viaStore = Snapshots.Load(f);
                sw.Stop();
                string diff = Diff(reference, viaStore);
                Check(sb, diff == null, $"{Path.GetFileName(f)}: {reference.ByPath.Count:N0} folders, {new FileInfo(f).Length:N0} B, read in {sw.Elapsed.TotalMilliseconds:N0} ms" + (diff == null ? "" : " - " + diff));
                originals.Add(reference);
                byName[Name(reference.Info.Taken)] = reference;
                v1Total += new FileInfo(f).Length;
            }
            string root = originals[0].Info.RootPath;

            // ---- 2. old files inside the history folder: listed, loaded, then the drive's history deleted
            sb.AppendLine("-- 2. SCSNAP1 files as a drive's history --");
            string hdir = Snapshots.DirFor(root);
            Directory.CreateDirectory(hdir);
            foreach (string f in copies) File.Copy(f, Path.Combine(hdir, Name(ReadV1Reference(f).Info.Taken)));
            var listed = Snapshots.List(root);
            Check(sb, listed.Count == copies.Count && listed.All(i => i.IsKeyframe && i.Bytes > 0 && i.Folders > 0), $"all {listed.Count} old scans listed as keyframes with sizes and folder counts");
            int same = listed.Count(i => byName.TryGetValue(Path.GetFileName(i.File), out var o) && Diff(o, Snapshots.Load(i)) == null);
            Check(sb, same == copies.Count, $"every listed old scan loads identically ({same}/{copies.Count})");
            int removed = Snapshots.DeleteDrive(root);
            Check(sb, removed == copies.Count && Snapshots.List(root).Count == 0 && !Directory.Exists(hdir), $"DeleteDrive removed all {removed} and the folder");

            // ---- 3. re-saved as an SCSNAP2 chain, oldest first
            sb.AppendLine("-- 3. Re-saved as SCSNAP2, oldest first --");
            var saveMs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in originals)
            {
                var sw = Stopwatch.StartNew();
                string file = Snapshots.Save(o);
                sw.Stop();
                saveMs[Path.GetFileName(file)] = sw.Elapsed.TotalMilliseconds;
            }
            var chain = Snapshots.List(root);
            chain.Reverse();
            long v2Total = 0;
            for (int i = 0; i < chain.Count; i++)
            {
                var info = chain[i];
                long v1 = new FileInfo(copies[i]).Length;
                v2Total += info.Bytes;
                sb.AppendLine($"  {Path.GetFileName(info.File)}  {(info.IsKeyframe ? "keyframe" : "delta   ")}  {info.Bytes,9:N0} B (SCSNAP1 {v1,9:N0} B)  {info.Folders,7:N0} folders  saved in {saveMs[Path.GetFileName(info.File)],5:N0} ms");
            }
            sb.AppendLine($"  Total: SCSNAP1 {v1Total:N0} B, SCSNAP2 {v2Total:N0} B = {100.0 * v2Total / v1Total:0.0}% ({v1Total / Math.Max(1.0, v2Total):0.0}x smaller)");
            Check(sb, chain.Count == originals.Count && chain.Any(i => !i.IsKeyframe), "the chain holds every scan and at least one delta");
            Verify(sb, root, byName, "after re-saving", true);

            // ---- 4. listing
            Snapshots.ClearCaches();
            var lw = Stopwatch.StartNew();
            Snapshots.List(root);
            lw.Stop();
            var warm = Stopwatch.StartNew();
            for (int k = 0; k < 20; k++) Snapshots.List(root);
            warm.Stop();
            sb.AppendLine($"  List: {lw.Elapsed.TotalMilliseconds:0.0} ms after start (index file), {warm.Elapsed.TotalMilliseconds / 20:0.00} ms warm");

            // ---- 5. deleting: a delta another builds on, the first keyframe, a keyframe in the middle, the last
            sb.AppendLine("-- 4. Deleting scans (the kept ones that build on them are re-encoded first) --");
            Delete(sb, root, byName, "a delta that another delta builds on", l =>
            {
                var bases = new HashSet<string>(l.Where(i => !i.IsKeyframe).Select(i => i.Base), StringComparer.OrdinalIgnoreCase);
                return l.Where(i => !i.IsKeyframe && bases.Contains(Path.GetFileName(i.File))).OrderBy(i => Math.Abs(l.IndexOf(i) - l.Count / 2)).FirstOrDefault();
            });
            Delete(sb, root, byName, "a keyframe in the middle that others build on", l =>
            {
                var bases = new HashSet<string>(l.Where(i => !i.IsKeyframe).Select(i => i.Base), StringComparer.OrdinalIgnoreCase);
                return l.Skip(1).FirstOrDefault(i => i.IsKeyframe && bases.Contains(Path.GetFileName(i.File)));
            });
            Delete(sb, root, byName, "the first scan", l => l.FirstOrDefault());
            Delete(sb, root, byName, "the last scan", l => l.LastOrDefault());

            // ---- 6. long made-up chains from the newest real scan: chain bounds, worst-case load, save times, mass deletion
            sb.AppendLine("-- 5. A long chain: 150 scans, each with ~1,200 changed, 300 new and 300 removed folders --");
            LongChain(sb, originals[originals.Count - 1], "Q:\\", 150, 1200, 300, 300);
            sb.AppendLine("-- 6. Many small steps: 130 scans, each with 40 changed, 5 new and 5 removed folders --");
            LongChain(sb, originals[originals.Count - 1], "P:\\", 130, 40, 5, 5);
            // the first chain after the upgrade: deltas on the newest SCSNAP1 file
            Snapshots.DeleteDrive(root);
            sb.AppendLine("-- 6b. Deltas on the newest SCSNAP1 file: 40 scans with ~1,200 changed, 300 new and 300 removed folders --");
            LongChain(sb, originals[originals.Count - 1], null, 40, 1200, 300, 300, copies[copies.Count - 1]);
            sb.AppendLine("-- 6c. Deltas on the newest SCSNAP1 file: 110 scans with 40 changed, 5 new and 5 removed folders --");
            LongChain(sb, originals[originals.Count - 1], null, 110, 40, 5, 5, copies[copies.Count - 1]);
            sb.AppendLine("  writers are serialized across processes by a named mutex: " + Snapshots.WriterLockKind +
                          (Snapshots.WriterLockKind == "Global" ? " (every session)" : Snapshots.WriterLockKind == "Local" ? " (this session only)" : " (none: this process only)"));

            // ---- 7. thousands of scans
            sb.AppendLine("-- 7. Listing 5,000 scans --");
            ManyScans(sb, scratch);
        }

        static string Name(DateTime taken) => taken.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".snap";

        static void Delete(StringBuilder sb, string root, Dictionary<string, Snapshots.Data> byName, string what, Func<List<Snapshots.Info>, Snapshots.Info> pick)
        {
            var l = Snapshots.List(root);
            l.Reverse();
            var victim = pick(l);
            if (victim == null)
            {
                sb.AppendLine($"  (no {what} to delete in this history)");
                return;
            }
            var sw = Stopwatch.StartNew();
            int n = Snapshots.Delete(new[] { victim });
            sw.Stop();
            byName.Remove(Path.GetFileName(victim.File));
            sb.AppendLine($"  deleted {what}: {Path.GetFileName(victim.File)} ({(victim.IsKeyframe ? "keyframe" : "delta")}) in {sw.Elapsed.TotalMilliseconds:N0} ms");
            Check(sb, n == 1 && !File.Exists(victim.File), "  the file is gone");
            Verify(sb, root, byName, "after deleting " + what, false);
        }

        /// <summary>Load with no cached state: the median of three runs (this machine may be busy with other work).</summary>
        static double TimeLoad(Snapshots.Info info, out Snapshots.Data d) => TimeLoad(info, out d, out _);

        static double TimeLoad(Snapshots.Info info, out Snapshots.Data d, out double best)
        {
            var t = new double[3];
            d = null;
            for (int k = 0; k < t.Length; k++)
            {
                Snapshots.ClearCaches(statesOnly: true);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var sw = Stopwatch.StartNew();
                d = Snapshots.Load(info);
                sw.Stop();
                t[k] = sw.Elapsed.TotalMilliseconds;
            }
            Array.Sort(t);
            best = t[0];
            return t[1];
        }

        /// <summary>Every scan in the history loads (with no cached state) exactly as it was saved.</summary>
        static void Verify(StringBuilder sb, string root, Dictionary<string, Snapshots.Data> byName, string when, bool times)
        {
            var l = Snapshots.List(root);
            l.Reverse();
            int ok = 0;
            string firstDiff = null;
            var cold = new List<double>();
            var warm = new List<double>();
            var line = new StringBuilder();
            foreach (var info in l)
            {
                cold.Add(TimeLoad(info, out var d));
                var sw = Stopwatch.StartNew();
                Snapshots.Load(info);
                sw.Stop();
                warm.Add(sw.Elapsed.TotalMilliseconds);
                string diff = byName.TryGetValue(Path.GetFileName(info.File), out var o) ? Diff(o, d) : "not one of the originals";
                if (diff == null) ok++;
                else firstDiff ??= Path.GetFileName(info.File) + ": " + diff;
                line.Append(info.IsKeyframe ? " K" : " d").Append(info.Bytes / 1024).Append("k");
            }
            sb.AppendLine("  chain (oldest first):" + line);
            if (times)
                sb.AppendLine("  Load with no cached state: " + string.Join(", ", cold.Select(t => t.ToString("0"))) + " ms; again (cached): " +
                              string.Join(", ", warm.Select(t => t.ToString("0.0"))) + " ms");
            Check(sb, ok == l.Count && l.Count == byName.Count, $"{when}: all {l.Count} scans load identically to the originals (keys, on disk, size, files)" + (firstDiff == null ? "" : " - " + firstDiff));
        }

        /// <summary>
        /// A long made-up history from <paramref name="start"/>: its first scan is saved as a keyframe, or (with
        /// <paramref name="v1Seed"/>) is that SCSNAP1 file itself, the way the first chain after the upgrade starts.
        /// </summary>
        static void LongChain(StringBuilder sb, Snapshots.Data start, string root, int steps, int changes, int adds, int removes, string v1Seed = null)
        {
            if (v1Seed != null) root = start.Info.RootPath;
            string newKey = root.TrimEnd('\\');
            string oldKey = start.Info.RootPath.TrimEnd('\\');
            var state = new Dictionary<string, (long a, long s, int f)>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in start.ByPath) state[newKey + kv.Key.Substring(oldKey.Length)] = (kv.Value.Alloc, kv.Value.Size, kv.Value.Files);
            var keys = state.Keys.ToList();
            var rnd = new Random(7);
            var t0 = v1Seed != null ? start.Info.Taken : new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local);
            var expected = new Dictionary<string, Snapshots.Data>(StringComparer.OrdinalIgnoreCase);
            var stepOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var saveDelta = new List<double>();
            var saveKey = new List<double>();
            for (int step = 0; step < steps; step++)
            {
                if (step == 0 && v1Seed != null)
                {
                    string dir = Snapshots.DirFor(root);
                    Directory.CreateDirectory(dir);
                    string seeded = Path.Combine(dir, Name(t0));
                    File.Copy(v1Seed, seeded);
                    expected[Path.GetFileName(seeded)] = start;
                    stepOf[Path.GetFileName(seeded)] = 0;
                    continue;
                }
                if (step > 0)
                {
                    for (int k = 0; k < changes; k++)
                    {
                        string p = keys[rnd.Next(keys.Count)];
                        var e = state[p];
                        long a = Math.Max(0, e.a + 4096L * rnd.Next(-200, 400));
                        state[p] = (a, Math.Max(0, a - rnd.Next(0, 4096)), Math.Max(0, e.f + rnd.Next(-3, 10)));
                    }
                    for (int k = 0; k < adds; k++)
                    {
                        string p = keys[rnd.Next(keys.Count)] + "\\new " + step + "-" + k;
                        long a = (1L << 20) + 4096L * rnd.Next(0, 100000);
                        state[p] = (a, a - rnd.Next(0, 4096), rnd.Next(1, 500));
                        keys.Add(p);
                    }
                    for (int k = 0; k < removes; k++)
                    {
                        int at = rnd.Next(1, keys.Count);
                        state.Remove(keys[at]);
                        keys[at] = keys[keys.Count - 1];
                        keys.RemoveAt(keys.Count - 1);
                    }
                }
                var d = new Snapshots.Data(state.Count)
                {
                    Info = new Snapshots.Info { RootPath = root, Taken = t0.AddHours(step), UsedBytes = 1L << 40, TotalAlloc = state[newKey].a, Files = state[newKey].f },
                };
                foreach (var kv in state) d.ByPath[kv.Key] = new Snapshots.Entry { Alloc = kv.Value.a, Size = kv.Value.s, Files = kv.Value.f };
                var sw = Stopwatch.StartNew();
                string file = Snapshots.Save(d);
                sw.Stop();
                var saved = Snapshots.List(root)[0];
                (saved.IsKeyframe ? saveKey : saveDelta).Add(sw.Elapsed.TotalMilliseconds);
                stepOf[Path.GetFileName(file)] = step;
                if (step % 10 == 0 || step == steps - 1) expected[Path.GetFileName(file)] = d;
            }

            var l = Snapshots.List(root);
            l.Reverse();
            long bytes = l.Sum(i => i.Bytes);
            sb.AppendLine($"  {l.Count} scans of {l.Last().Folders:N0} folders: {Shape(l)}, {bytes:N0} B in all = {bytes / l.Count:N0} B per scan");
            sb.AppendLine($"  keyframes: " + string.Join(" ", l.Where(i => i.IsKeyframe).Select(i => (i.Bytes / 1024) + "k")) +
                          $"; deltas {l.Where(i => !i.IsKeyframe).Select(i => i.Bytes).DefaultIfEmpty().Min() / 1024.0:0.0}-{l.Where(i => !i.IsKeyframe).Select(i => i.Bytes).DefaultIfEmpty().Max() / 1024.0:0.0}k");
            sb.AppendLine($"  Save: delta {saveDelta.DefaultIfEmpty().Average():0} ms average / {saveDelta.DefaultIfEmpty().Max():0} ms most; keyframe {saveKey.DefaultIfEmpty().Average():0} / {saveKey.DefaultIfEmpty().Max():0} ms");
            LoadAll(sb, root, expected, "long chain");

            // the same scans read one after the other, as when stepping through the history (the cache helps)
            Snapshots.ClearCaches(statesOnly: true);
            var seq = Stopwatch.StartNew();
            foreach (var i in l) Snapshots.Load(i);
            seq.Stop();
            sb.AppendLine($"  Loading all {l.Count} oldest first (cache on): {seq.Elapsed.TotalMilliseconds / l.Count:0.0} ms each");

            // every second scan deleted at once (what thinning out does): the kept ones are re-encoded
            var odd = l.Where(i => stepOf[Path.GetFileName(i.File)] % 2 == 1).ToList();
            var del = Stopwatch.StartNew();
            int n = Snapshots.Delete(odd);
            del.Stop();
            var after = Snapshots.List(root);
            after.Reverse();
            sb.AppendLine($"  deleted every second scan ({n}) in {del.Elapsed.TotalMilliseconds:N0} ms; now {Shape(after)}, {after.Sum(i => i.Bytes):N0} B");
            Check(sb, n == odd.Count && after.Count == l.Count - odd.Count, $"long chain: {n} of {odd.Count} deleted, {after.Count} kept");
            LoadAll(sb, root, expected, "after deleting every second scan");
            Snapshots.DeleteDrive(root);
        }

        static string Shape(List<Snapshots.Info> l)
        {
            int run = 0, longest = 0;
            foreach (var i in l)
            {
                run = i.IsKeyframe ? 0 : run + 1;
                longest = Math.Max(longest, run);
            }
            return $"{l.Count(i => i.IsKeyframe)} keyframes, longest run of deltas {longest}";
        }

        /// <summary>Every scan loaded with no cached state: times, and the sampled ones compared.</summary>
        static void LoadAll(StringBuilder sb, string root, Dictionary<string, Snapshots.Data> expected, string what)
        {
            var l = Snapshots.List(root);
            l.Reverse();
            var times = new List<(double ms, double best, int pos)>();
            int ok = 0, checkedCount = 0, run = 0;
            foreach (var i in l)
            {
                run = i.IsKeyframe ? 0 : run + 1;
                double ms = TimeLoad(i, out var d, out double best);
                times.Add((ms, best, run));
                if (expected.TryGetValue(Path.GetFileName(i.File), out var e))
                {
                    checkedCount++;
                    if (Diff(e, d) == null) ok++;
                }
            }
            var sorted = times.Select(t => t.ms).OrderBy(x => x).ToList();
            var worst = times.OrderByDescending(t => t.ms).First();
            var worstBest = times.OrderByDescending(t => t.best).First();
            var longest = times.OrderByDescending(t => t.pos).First();
            sb.AppendLine($"  Load with no cached state (median of 3 runs): median {sorted[sorted.Count / 2]:0} ms, 90th percentile {sorted[sorted.Count * 9 / 10]:0} ms, " +
                          $"worst {worst.ms:0} ms ({worst.pos} deltas after its keyframe); the longest chain ({longest.pos} deltas) {longest.ms:0} ms");
            Check(sb, ok == checkedCount && checkedCount >= 4, $"{what}: {ok}/{checkedCount} sampled scans load identically");
            // Judged on the best run, so that other programs busy on this machine do not count: a scan that was slow in all
            // three runs is timed three more times a moment later (a slow load that is real stays slow).
            int retimed = 0;
            for (int k = 0; k < times.Count; k++)
            {
                if (times[k].best < 60) continue;
                retimed++;
                TimeLoad(l[k], out _, out double again);
                times[k] = (times[k].ms, Math.Min(times[k].best, again), times[k].pos);
            }
            worstBest = times.OrderByDescending(t => t.best).First();
            Timing(sb, worstBest.best < 60, $"{what}: the slowest scan loads in {worstBest.best:0} ms at best ({worstBest.pos} deltas after its keyframe); target 60 ms" +
                                            (retimed > 0 ? $" ({retimed} timed again after a slow first round)" : ""));
        }

        static void ManyScans(StringBuilder sb, string scratch)
        {
            const string Root = "L:\\";
            var d = new Snapshots.Data { Info = new Snapshots.Info { RootPath = Root, Taken = new DateTime(2020, 1, 1), TotalAlloc = 1L << 30 } };
            d.ByPath["L:"] = new Snapshots.Entry { Alloc = 1L << 30, Size = 1L << 30, Files = 10 };
            for (int i = 0; i < 50; i++) d.ByPath["L:\\folder " + i] = new Snapshots.Entry { Alloc = 1L << 21, Size = 1L << 21, Files = i };
            string first = Snapshots.Save(d);
            string dir = Path.GetDirectoryName(first);
            var t = new DateTime(2020, 1, 1);
            var cp = Stopwatch.StartNew();
            for (int i = 1; i < 5000; i++) File.Copy(first, Path.Combine(dir, Name(t.AddMinutes(17 * i))));
            cp.Stop();
            File.Delete(Path.Combine(dir, "index.dat"));
            Snapshots.ClearCaches();
            var sw = Stopwatch.StartNew();
            int n = Snapshots.List(Root).Count;
            sw.Stop();
            double noIndex = sw.Elapsed.TotalMilliseconds;
            Snapshots.ClearCaches();
            sw.Restart();
            Snapshots.List(Root);
            sw.Stop();
            double withIndex = sw.Elapsed.TotalMilliseconds;
            double warm = 0, best = double.MaxValue;
            for (int k = 0; k < 10; k++)
            {
                sw.Restart();
                Snapshots.List(Root);
                sw.Stop();
                warm += sw.Elapsed.TotalMilliseconds / 10;
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
            }
            sw.Restart();
            var drives = Snapshots.Drives();
            sw.Stop();
            sb.AppendLine($"  {n:N0} scans: first listing without an index {noIndex:N0} ms (reads every header), after a restart with the index {withIndex:N0} ms, " +
                          $"warm {warm:0.0} ms on average ({best:0.0} at best); Drives() {sw.Elapsed.TotalMilliseconds:0.0} ms");
            Check(sb, n == 5000, "all 5,000 listed");
            Timing(sb, best < 50, $"warm listing of 5,000 in {best:0.0} ms at best of 10; target 50 ms");
            Check(sb, drives.Any(x => x.RootPath == Root && x.Count == 5000), "Drives() reports them");
            Snapshots.DeleteDrive(Root);
        }

        /// <summary>The old reader, unchanged, as the reference for what an SCSNAP1 file holds.</summary>
        internal static Snapshots.Data ReadV1Reference(string file)
        {
            using (var fs = File.OpenRead(file))
            using (var z = new DeflateStream(fs, CompressionMode.Decompress))
            using (var r = new BinaryReader(z, Encoding.UTF8))
            {
                if (r.ReadString() != "SCSNAP1") throw new InvalidDataException("Not a SpaceTide snapshot.");
                var d = new Snapshots.Data
                {
                    Info = new Snapshots.Info
                    {
                        File = file,
                        RootPath = r.ReadString(),
                        Taken = DateTime.FromBinary(r.ReadInt64()),
                        UsedBytes = r.ReadInt64(),
                        TotalAlloc = r.ReadInt64(),
                        Files = r.ReadInt32(),
                    }
                };
                int count = r.ReadInt32();
                var paths = new string[count];
                for (int i = 0; i < count; i++)
                {
                    int parent = r.ReadInt32();
                    string name = r.ReadString();
                    var e = new Snapshots.Entry { Alloc = r.ReadInt64(), Size = r.ReadInt64(), Files = r.ReadInt32() };
                    string p = parent < 0 ? d.Info.RootPath.TrimEnd('\\') : paths[parent] + "\\" + name;
                    paths[i] = p;
                    d.ByPath[p] = e;
                }
                return d;
            }
        }

        /// <summary>Null when both hold exactly the same folders (same key strings) with the same three values and the same totals.</summary>
        internal static string Diff(Snapshots.Data expected, Snapshots.Data got)
        {
            if (got == null) return "nothing loaded";
            if (expected.ByPath.Count != got.ByPath.Count) return $"{got.ByPath.Count} folders instead of {expected.ByPath.Count}";
            var exact = new HashSet<string>(got.ByPath.Keys, StringComparer.Ordinal);
            foreach (var kv in expected.ByPath)
            {
                if (!exact.Contains(kv.Key)) return "missing or differently cased: " + kv.Key;
                var e = got.ByPath[kv.Key];
                if (e.Alloc != kv.Value.Alloc || e.Size != kv.Value.Size || e.Files != kv.Value.Files)
                    return $"{kv.Key}: {e.Alloc}/{e.Size}/{e.Files} instead of {kv.Value.Alloc}/{kv.Value.Size}/{kv.Value.Files}";
            }
            var a = expected.Info;
            var b = got.Info;
            if (b == null || !string.Equals(a.RootPath, b.RootPath, StringComparison.Ordinal) || a.UsedBytes != b.UsedBytes || a.TotalAlloc != b.TotalAlloc ||
                a.Files != b.Files || a.Taken != b.Taken) return "the totals differ";
            return null;
        }
    }
}
