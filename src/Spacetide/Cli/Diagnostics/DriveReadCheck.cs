using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --check-drive-reads (administrator): the duplicate search's direct drive reads (RawFiles) against normal reads, on
    /// the same files.  Do they bring the same bytes, and how much faster are they?
    /// <list type="number">
    /// <item>The speed is timed on four separate groups of files, each as cold as the others: the normal way, straight
    /// from the drive, and the two parts of that - mapping a file, and the reads (with 16 readers and with 1).</item>
    /// <item>Then every file is read the other way too, and the hashes are compared.</item>
    /// <item>Then whole files are compared the same way: the files in the most pieces on the drive, and the largest.</item>
    /// </list>
    /// Read-only: nothing is written anywhere.
    /// </summary>
    static class DriveReadCheck
    {
        const int Readers = 16;

        sealed class Item
        {
            public string Path;
            public long Size;
            public ulong Normal, Raw;
            public bool HasNormal, HasRaw;
        }

        public static bool Run(StringBuilder sb, string folder, int sample, string also = null)
        {
            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("Run this from an administrator PowerShell: reading a drive directly needs administrator rights.");
                return false;
            }
            var t = ScanReport.Scan(ScanEngine.NormalizePath(folder), ScanMethod.Auto);
            int scope = t.FindByPath(t.RequestedPath);
            if (scope < 0) scope = t.Root;
            var all = new List<Item>();
            var stack = new Stack<int>();
            stack.Push(scope);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                for (int k = 0; k < t.ChildCount[v]; k++)
                {
                    int c = t.ChildList[t.ChildStart[v] + k];
                    var f = t.Flags[c];
                    if ((f & NodeFlags.Directory) != 0)
                    {
                        if ((f & (NodeFlags.Junction | NodeFlags.Metadata | NodeFlags.Virtual)) == 0) stack.Push(c);
                        continue;
                    }
                    if ((f & (NodeFlags.Offline | NodeFlags.LinkDuplicate | NodeFlags.Metadata | NodeFlags.Deleted |
                              NodeFlags.Compressed | NodeFlags.Sparse | NodeFlags.Encrypted | NodeFlags.Reparse)) != 0) continue;
                    if (t.Size[c] > 2L * DuplicateFinder.Probe) all.Add(new Item { Path = t.GetPath(c), Size = t.Size[c] });
                }
            }
            // a new choice of files every run: a run before has opened its files, and an opened file is no longer cold
            int seed = Environment.TickCount & 0x7FFFFFFF;
            var rnd = new Random(seed);
            var files = all.OrderBy(_ => rnd.Next()).Take(sample).ToList();
            var g = Enumerable.Range(0, 5).Select(k => files.Where((x, i) => i % 5 == k).ToList()).ToArray();
            var disk = VolumeInfo.ForPath(t.GetPath(scope));
            sb.AppendLine($"=== Reading straight from the drive: {t.GetPath(scope)} ===");
            sb.AppendLine($"drive: {disk.Model} ({disk.BusType}{(disk.SeekPenalty == true ? ", spinning" : "")}), {disk.FileSystem}, clusters of {Format.Bytes(disk.ClusterSize)}");
            sb.AppendLine($"{files.Count:N0} plain files of more than 32 KB (of {all.Count:N0}; seed {seed}), in five groups of {g[0].Count:N0}; " +
                          $"{Readers} readers at a time unless said");

            var raw = RawFiles.ForChecks();
            // the readers' volume handles first, each with a first read: a search opens them once, and on this PC the
            // first read on a volume handle has taken up to 0.7 s
            var workers = Enumerable.Range(0, Readers).Select(_ => raw.Rent()).ToList();
            var open = Stopwatch.StartNew();
            double first = 0;
            bool opened = files.Count > 0 && raw.Open(workers[0], files[0].Path, out first);
            double openFirst = open.Elapsed.TotalMilliseconds, restMax = 0, restSum = 0;
            open.Restart();
            for (int k = 1; k < workers.Count && opened; k++)
            {
                opened = raw.Open(workers[k], files[0].Path, out double ms);
                restMax = Math.Max(restMax, ms);
                restSum += ms;
            }
            double openRest = open.Elapsed.TotalMilliseconds;
            foreach (var w in workers) raw.Return(w);
            sb.AppendLine(opened
                ? $"opening the drive for direct reads: the first handle {openFirst:N0} ms (its first read {first:N0} ms); the other {Readers - 1} {openRest:N0} ms " +
                  $"(first reads {restSum:N0} ms in all, the longest {restMax:N0} ms) - once a search"
                : "the drive could not be opened for direct reads (see below)");

            // 1. the first and last 16 KB: the parts of the direct way, then the direct way before and after the normal way
            // (the normal way leaves Windows' antivirus busy for a while), each on a group of its own
            Action<Item, RawFiles.Worker> normalEnds = (x, w) =>
                x.HasNormal = DuplicateFinder.TryHash(x.Path, x.Size, DuplicateFinder.HashMode.Ends, Buf(), new DupProgress(), CancellationToken.None, out x.Normal);
            Action<Item, RawFiles.Worker> rawEnds = (x, w) => x.HasRaw = RawHash(raw, w, x, whole: false, out x.Raw);
            var plans = new ConcurrentDictionary<Item, List<RawFiles.Piece>>();
            Action<Item, RawFiles.Worker> map = (x, w) =>
            {
                var pl = raw.PlanEnds(w, x.Path, x.Size, DuplicateFinder.Probe, out _);
                if (pl != null) plans[x] = pl;
            };
            double msMapA = Time(raw, g[0], map);
            double msMapB = Time(raw, g[1], map);
            var mA = g[0].Where(plans.ContainsKey).ToList();
            var mB = g[1].Where(plans.ContainsKey).ToList();
            int readsA = mA.Sum(x => plans[x].Count), readsB = mB.Sum(x => plans[x].Count), failed = 0;
            double r16 = Time(raw, mA, (x, w) => { if (!raw.ReadOnly(w, x.Path, plans[x])) Interlocked.Increment(ref failed); });
            double r1 = Time(raw, mB, (x, w) => { if (!raw.ReadOnly(w, x.Path, plans[x])) Interlocked.Increment(ref failed); }, 1);
            double msDirect = Time(raw, g[2], rawEnds);
            double msNormal = Time(raw, g[3], normalEnds);
            double msDirectAfter = Time(raw, g[4], rawEnds);
            int direct = g[2].Count(x => x.HasRaw), directAfter = g[4].Count(x => x.HasRaw);
            string Per(double ms, int n) => $"{ms,8:N0} ms  ({ms * 1000 / Math.Max(1, n),6:N0} us";
            sb.AppendLine($"parts of the direct way - group 1, opened for attributes, mapped: {Per(msMapA, g[0].Count)} a file; {mA.Count:N0} mapped)");
            sb.AppendLine($"                          group 2, the same:                      {Per(msMapB, g[1].Count)} a file; {mB.Count:N0} mapped)");
            sb.AppendLine($"                          group 1's reads, {Readers} readers:            {Per(r16, readsA)} a read, {readsA:N0} reads)");
            sb.AppendLine($"                          group 2's reads, 1 reader:              {Per(r1, readsB)} a read, {readsB:N0} reads){(failed > 0 ? $"; {failed:N0} files' reads failed" : "")}");
            sb.AppendLine($"group 3, straight from the drive, all of it:                     {Per(msDirect, g[2].Count)} a file; {direct:N0} of {g[2].Count:N0} read that way)");
            sb.AppendLine($"group 4, the normal way (open, read both ends, close):           {Per(msNormal, g[3].Count)} a file)");
            sb.AppendLine($"group 5, straight from the drive, right after the normal way:    {Per(msDirectAfter, g[4].Count)} a file; {directAfter:N0} of {g[4].Count:N0} read that way)");
            if (msDirect > 0 && direct > 0)
                sb.AppendLine($"  -> straight from the drive: {msNormal / Math.Max(1, g[3].Count) / (msDirect / g[2].Count):0.0} times as fast as the normal way " +
                              $"({msNormal / Math.Max(1, g[3].Count) / (msDirectAfter / Math.Max(1, g[4].Count)):0.0} right after it)");

            // 2. every file the other way too
            var a = g[0].Concat(g[1]).Concat(g[3]).ToList();
            var b = g[0].Concat(g[1]).Concat(g[2]).Concat(g[4]).ToList();
            Time(raw, a, rawEnds);
            Time(raw, b, normalEnds);
            var both = files.Where(x => x.HasRaw && x.HasNormal).ToList();
            var differ = both.Where(x => x.Raw != x.Normal).ToList();
            sb.AppendLine($"first and last 16 KB compared: {both.Count:N0} files read both ways, {differ.Count:N0} differ");
            var dw = raw.Rent();
            foreach (var x in differ.Take(20)) sb.AppendLine("  DIFFERENT: " + Describe(x) + "\n    " + Detail(raw, dw, x));
            // files named on the command line (ones that read differently before): what the direct way makes of them now
            foreach (var path in (also ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var x = new Item { Path = path.Trim(), Size = File.Exists(path.Trim()) ? new FileInfo(path.Trim()).Length : 0 };
                sb.AppendLine("  NAMED: " + Describe(x) + "\n    " + Detail(raw, dw, x));
            }
            raw.Return(dw);

            // 3. whole files: those in the most pieces on the drive, then the largest - where reading the whole of a file
            // straight from the drive could go wrong, and the trial (which reads only the ends) would not see it.  Up to
            // 1 GB each and 4 GB in all; most are warm by now, so this is about the bytes, not the speed.
            var pieces = new ConcurrentDictionary<Item, int>();
            var look = all.Where(x => x.Size <= 1L << 30).OrderBy(_ => rnd.Next()).Take(20000).ToList();
            Time(raw, look, (x, w) => pieces[x] = raw.Pieces(x.Path, x.Size));
            var wholes = new List<Item>();
            var counts = new List<int>();
            long sum = 0;
            foreach (var kv in pieces.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ThenByDescending(kv => kv.Key.Size))
            {
                if (wholes.Count >= 200) break;
                if (sum + kv.Key.Size > 4L << 30) continue;
                wholes.Add(new Item { Path = kv.Key.Path, Size = kv.Key.Size });
                counts.Add(kv.Value);
                sum += kv.Key.Size;
            }
            if (counts.Count > 0)
                sb.AppendLine($"whole files chosen: {wholes.Count:N0} ({Format.Bytes(sum)}) of {look.Count:N0} looked at; pieces on the drive: up to {counts.Max():N0}, " +
                              $"{counts.Average():0.0} on average, {counts.Count(c => c > 1):N0} of them in more than one; the largest {Format.Bytes(wholes.Max(x => x.Size))}");
            double wn = Time(raw, wholes, (x, w) => x.HasNormal = DuplicateFinder.TryHash(x.Path, x.Size, DuplicateFinder.HashMode.Full, Buf(), new DupProgress(), CancellationToken.None, out x.Normal), 8);
            double wr = Time(raw, wholes, (x, w) => x.HasRaw = RawHash(raw, w, x, whole: true, out x.Raw), 8);
            var wboth = wholes.Where(x => x.HasRaw && x.HasNormal).ToList();
            var wdiffer = wboth.Where(x => x.Raw != x.Normal).ToList();
            sb.AppendLine($"whole files compared: {wboth.Count:N0} of {wholes.Count:N0} read both ways, {wdiffer.Count:N0} differ; " +
                          $"normal {wn:N0} ms, straight from the drive {wr:N0} ms");
            foreach (var x in wdiffer.Take(20)) sb.AppendLine("  DIFFERENT: " + Describe(x) + "; " + OpenIn(x.Path));
            sb.AppendLine(raw.Summary());
            raw.Close();

            bool pass = differ.Count == 0 && wdiffer.Count == 0 && both.Count > 0;
            sb.AppendLine(pass ? "RESULT: PASS - every file compared read the same both ways"
                         : both.Count == 0 ? "RESULT: NOTHING COMPARED - no file could be read both ways (see why above)"
                         : "RESULT: DIFFERENT - some files read differently straight from the drive (listed above); the search would then read that drive the normal way");
            return pass;
        }

        static readonly ThreadLocal<byte[]> _buf = new ThreadLocal<byte[]>(() => new byte[1 << 20]);
        static byte[] Buf() => _buf.Value;

        static bool RawHash(RawFiles raw, RawFiles.Worker w, Item x, bool whole, out ulong hash) =>
            raw.TryHash(w, x.Path, x.Size, whole, DuplicateFinder.Probe, Buf(), new DupProgress(), CancellationToken.None, out hash, out _);

        /// <summary>The work on every item, <paramref name="readers"/> at a time, each with a worker of the search's own
        /// (its volume handles already open).</summary>
        static double Time(RawFiles raw, List<Item> items, Action<Item, RawFiles.Worker> work, int readers = Readers)
        {
            var sw = Stopwatch.StartNew();
            Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = readers }, () => raw.Rent(),
                (x, state, w) => { work(x, w); return w; }, raw.Return);
            return sw.Elapsed.TotalMilliseconds;
        }

        static string Describe(Item x)
        {
            try
            {
                var fi = new FileInfo(x.Path);
                return $"{x.Path}  ({Format.Bytes(x.Size)}, {fi.Attributes}, made {fi.CreationTime:g}, changed {fi.LastWriteTime:g})";
            }
            catch { return x.Path; }
        }

        /// <summary>For a file that read differently: read again both ways, back to back; which end differs, whether the
        /// normal bytes there are zeros, what the file's record says, and who has it open.</summary>
        static string Detail(RawFiles raw, RawFiles.Worker w, Item x)
        {
            int probe = DuplicateFinder.Probe;
            var direct = new byte[2 * probe];
            var normal = new byte[2 * probe];
            bool okD = raw.TryHash(w, x.Path, x.Size, false, probe, direct, new DupProgress(), CancellationToken.None, out _, out _);
            bool okN = DuplicateFinder.TryHash(x.Path, x.Size, DuplicateFinder.HashMode.Ends, normal, new DupProgress(), CancellationToken.None, out _);
            string again;
            if (!okD) again = "straight from the drive now: not read that way (its reason is counted below)";
            else if (!okN) again = "the normal way now: could not be read";
            else
            {
                bool head = Same(direct, normal, 0, probe), tail = Same(direct, normal, probe, probe);
                again = head && tail ? "read again back to back: the same now (it changed between the two reads)"
                      : "read again back to back: still differs, " + (head ? "" : "the first 16 KB" + (tail ? "" : " and ")) + (tail ? "" : "the last 16 KB") +
                        (!tail && Zeros(normal, probe, probe) ? " (read the normal way, the last 16 KB are all zeros)" : "") +
                        (!head && Zeros(normal, 0, probe) ? " (read the normal way, the first 16 KB are all zeros)" : "");
            }
            return again + "; " + raw.RecordInfo(w, x.Path) + "; " + OpenIn(x.Path);
        }

        static bool Same(byte[] a, byte[] b, int at, int n)
        {
            for (int i = at; i < at + n; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        static bool Zeros(byte[] a, int at, int n)
        {
            for (int i = at; i < at + n; i++)
                if (a[i] != 0) return false;
            return true;
        }

        /// <summary>Which other programs have the file open (a program writing through a mapped view changes no date).</summary>
        static string OpenIn(string path)
        {
            using (var h = Native.CreateFileW(@"\\?\" + path, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero,
                       Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid) return "could not be opened to ask";
                if (!RawFiles.OpenedBy(h, out var ids)) return "open in no other program";
                if (ids.Count == 0) return "Windows would not say who has it open";
                return "open in " + string.Join(", ", ids.Select(id =>
                {
                    try { return Process.GetProcessById((int)id).ProcessName; }
                    catch { return "process " + id; }
                }).Distinct());
            }
        }
    }
}
