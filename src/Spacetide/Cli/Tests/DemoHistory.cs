using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// Example growth history for screenshots: scans a folder once, then records earlier scans of it going back a few
    /// weeks, in which a few of its larger folders were smaller (they "grew" since) and the rest drift a little.
    /// Written to the data folder SPACETIDE_DATA names - run it with a scratch folder there, never the real one.
    /// Usage: --demo-history &lt;folder&gt; [--weeks 8] [--scans 26] [--drop GB] - or "demo" for the made-up drive (DemoTree).
    /// --drop adds a scan 13 minutes before the current one that held that much more (a cleanup just before it).
    /// </summary>
    static class DemoHistory
    {
        public static bool Run(StringBuilder sb, string folder, int weeks, int scans, long dropGb = 0)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPACETIDE_DATA")))
            {
                sb.AppendLine("Set SPACETIDE_DATA to a scratch folder first: this writes history there.");
                return false;
            }
            // "demo": the made-up drive of the README's pictures (DemoTree), as --render --demo shows it
            var t = string.Equals(folder, "demo", StringComparison.OrdinalIgnoreCase) ? DemoTree.Make(DateTime.Now) : ScanReport.Scan(folder, ScanMethod.Auto);
            string rootKey = Snapshots.KeyOf(t, t.Root);   // a set of folders: its folders are recorded by their own paths
            // every folder the history records (1 MB and more), with its path
            var nodes = new List<int>();
            var path = new Dictionary<int, string> { [t.Root] = rootKey };
            var stack = new Stack<int>();
            stack.Push(t.Root);
            while (stack.Count > 0)
            {
                int n = stack.Pop();
                nodes.Add(n);
                int s = t.ChildStart[n], c = t.ChildCount[n];
                for (int k = 0; k < c; k++)
                {
                    int ch = t.ChildList[s + k];
                    bool top = t.IsSet && n == t.Root;
                    if (!t.IsDir(ch) || (!top && t.Alloc[ch] < (1L << 20)) || t.Has(ch, NodeFlags.Virtual)) continue;
                    path[ch] = top ? t.GetName(ch).TrimEnd('\\') : path[n] + "\\" + t.GetName(ch);
                    stack.Push(ch);
                }
            }
            // the folders that grew: a few large ones a couple of levels down, each by its own share
            var growers = nodes.Where(n => n != t.Root && t.Alloc[n] > (64L << 20))
                               .OrderByDescending(n => t.Alloc[n]).Skip(1).Take(14)
                               .Where((n, i) => i % 3 == 0).Take(4).ToList();
            double[] share = { 0.30, 0.45, 0.22, 0.6 };
            var rnd = new Random(7);
            long usedNow = t.IsSet ? 0 : t.VolumeTotalBytes - t.VolumeFreeBytes;
            int written = 0;
            for (int k = scans; k >= 1; k--)
            {
                double back = (double)k / scans;   // 1 = the oldest scan
                var taken = t.ScannedAt.AddDays(-weeks * 7 * back).AddHours(rnd.NextDouble() * 10 - 5);
                // how much smaller each grower was then; the change reaches every folder above it
                var less = new Dictionary<int, long>();
                for (int g = 0; g < growers.Count; g++)
                {
                    double curve = Math.Pow(back, g % 2 == 0 ? 1.0 : 0.6) * (1 + (rnd.NextDouble() - 0.5) * 0.08);
                    long d = (long)(t.Alloc[growers[g]] * share[g] * Math.Min(1, curve));
                    for (int n = growers[g]; n >= 0; n = n == t.Root ? -1 : t.Parent[n])
                        less[n] = (less.TryGetValue(n, out long x) ? x : 0) + d;
                }
                var data = new Snapshots.Data();
                foreach (int n in nodes)
                {
                    long minus = less.TryGetValue(n, out long m) ? m : 0;
                    long alloc = Math.Max(0, t.Alloc[n] - minus), size = Math.Max(0, t.Size[n] - minus);
                    data.ByPath[path[n]] = new Snapshots.Entry { Alloc = alloc, Size = size, Files = t.Files[n] };
                }
                long rootLess = less.TryGetValue(t.Root, out long r) ? r : 0;
                data.Info = new Snapshots.Info
                {
                    RootPath = t.Target,
                    Taken = taken,
                    UsedBytes = usedNow > 0 ? usedNow - rootLess : 0,
                    TotalAlloc = t.Alloc[t.Root] - rootLess,
                    Files = t.Files[t.Root],
                };
                Snapshots.Save(data);
                written++;
            }
            if (dropGb > 0 && growers.Count > 0)
            {
                // a scan just before the current one, when the largest grower still held dropGb more
                long more = dropGb << 30;
                var data = new Snapshots.Data();
                foreach (int n in nodes)
                {
                    bool above = false;
                    for (int v = growers[0]; v >= 0; v = v == t.Root ? -1 : t.Parent[v]) if (v == n) { above = true; break; }
                    long plus = above ? more : 0;
                    data.ByPath[path[n]] = new Snapshots.Entry { Alloc = t.Alloc[n] + plus, Size = t.Size[n] + plus, Files = t.Files[n] };
                }
                data.Info = new Snapshots.Info
                {
                    RootPath = t.Target,
                    Taken = t.ScannedAt.AddMinutes(-13),
                    UsedBytes = usedNow > 0 ? usedNow + more : 0,
                    TotalAlloc = t.Alloc[t.Root] + more,
                    Files = t.Files[t.Root],
                };
                Snapshots.Save(data);
                written++;
            }
            sb.AppendLine($"{written} example scans of {t.RootPath} written over {weeks} weeks; growing: " +
                          string.Join(", ", growers.Select(n => path[n])));
            return true;
        }
    }
}
