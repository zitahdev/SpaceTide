using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Cleanup;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-cleanup: how long the Cleanup page takes to measure what this PC could clean - every item at once, as
    /// the page does it (what the page waits for), and each item alone.  Only reads: nothing is cleaned.  The items'
    /// sizes and file counts are printed too, so two builds can be seen to measure the same; they are this PC's own,
    /// so look through the result before sharing it.
    /// </summary>
    static class CleanupBench
    {
        public static bool Run(StringBuilder sb, int rounds)
        {
            rounds = Math.Max(1, rounds);
            var sw = new Stopwatch();
            double together = double.MaxValue;
            List<CleanupItem> items = null;
            for (int round = 0; round < rounds; round++)
            {
                items = CleanupCatalog.Build();
                sw.Restart();
                Task.WaitAll(items.Select(it => Task.Run(() => CleanupCatalog.Measure(it, null, CancellationToken.None))).ToArray());
                together = Math.Min(together, sw.Elapsed.TotalMilliseconds);
            }
            sb.AppendLine($"Measuring {items.Count:N0} items that could be cleaned, all at once as the Cleanup page does: {together:N0} ms (the best of {rounds}).");
            sb.AppendLine("Each alone (the best of " + rounds + "):");
            long bytes = 0, files = 0;
            foreach (var shown in items.OrderBy(i => i.Group, StringComparer.Ordinal).ThenBy(i => i.Title, StringComparer.Ordinal))
            {
                double best = double.MaxValue;
                CleanupItem it = null;
                for (int round = 0; round < rounds; round++)
                {
                    it = CleanupCatalog.Build().First(i => i.Id == shown.Id);
                    sw.Restart();
                    CleanupCatalog.Measure(it, null, CancellationToken.None);
                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                }
                if (it.Folders.Count == 0) continue;   // (taken from a scan, or a fixed estimate: nothing is walked)
                bytes += Math.Max(0, it.Bytes);
                files += it.Files;
                sb.AppendLine($"  {best,9:N1} ms  {it.Files,9:N0} files  {Format.Bytes(Math.Max(0, it.Bytes)),10}  {it.Title}");
            }
            sb.AppendLine($"In all {files:N0} files, {bytes:N0} bytes (files that change while this runs move the sums).");
            return true;
        }
    }
}
