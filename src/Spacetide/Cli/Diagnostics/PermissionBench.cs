using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    internal static class PermissionBench
    {
        internal static bool Run(StringBuilder output, string path, int repeat)
        {
            path = Path.GetFullPath(path);
            var tree = ScanReport.Scan(path, ScanMethod.Enumerate);
            var nodes = new[] { tree.FindByPath(path) };
            if (nodes[0] < 0) throw new IOException("Folder missing from scan");
            for (int run = 0; run < Math.Max(1, repeat); run++)
            {
                var watch = Stopwatch.StartNew();
                var report = PermissionReport.Read(tree, nodes, PermissionReport.Scope.Everything, false, new PermissionReport.Progress(), default);
                double read = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                var named = report.WithAccountNames(default);
                double names = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                var all = named.Find(new PermissionReport.Filter(), default);
                var own = named.Find(new PermissionReport.Filter { Origin = PermissionReport.Source.Explicit }, default);
                output.AppendLine($"Run {run + 1}: {all.Rows.Count:N0} items, {all.Summaries.Count:N0} distinct permission sets or errors, " +
                    $"{own.Rows.Count:N0} with explicit rules. Read {read:F2} ms, names {names:F2} ms, both filters {watch.Elapsed.TotalMilliseconds:F2} ms.");
                if (all.Rows.Count != report.Items.Length) return false;
            }
            return true;
        }
    }
}
