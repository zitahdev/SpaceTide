using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Cleanup;
using Spacetide.Core.Programs;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>Read-only looks at what a page of the app would show, and one Recycle Bin round trip.</summary>
    static class Inspect
    {
        /// <summary>--dev-folders: the project build folders the Cleanup page would list.</summary>
        public static void DevFolders(StringBuilder sb, string path)
        {
            var t = ScanReport.Scan(path, ScanMethod.Auto);
            var apps = InstalledApps.Load();
            apps.Attach(t);
            var exclusions = Core.Cleanup.DevFolders.DefaultExclusions();
            var sw = Stopwatch.StartNew();
            var found = Core.Cleanup.DevFolders.Find(t, t.Root, exclusions, apps.IsInstallFolder, 1L << 20);
            sw.Stop();
            sb.AppendLine($"Excluded roots: {exclusions.Count}; found {found.Count} folders ({Format.Bytes(found.Sum(f => f.Reclaimable))}) in {sw.ElapsedMilliseconds} ms");
            foreach (var f in found)
                sb.AppendLine($"{Format.Bytes(f.Reclaimable),10}  {f.Kind,-28} {Format.Age(f.LastChange),-14} {f.Path}");
        }

        /// <summary>--apps: how each installed app's folder was found; with a folder, how many match that scan.</summary>
        public static void Apps(StringBuilder sb, string path)
        {
            var sw = Stopwatch.StartNew();
            var apps = InstalledApps.Load();
            sw.Stop();
            var all = apps.All;
            sb.AppendLine($"{all.Count:N0} apps read and located in {sw.ElapsedMilliseconds:N0} ms");
            foreach (var g in all.GroupBy(a => a.IsStore ? "store: " + (a.DiskFolder.Length > 0 ? "found" : "not found") : a.FoundBy.Length > 0 ? a.FoundBy : "NOT FOUND").OrderBy(g => g.Key))
                sb.AppendLine($"  {g.Count(),4}  {g.Key}");
            if (path != null)
            {
                var t = ScanReport.Scan(path, ScanMethod.Auto);
                apps.Attach(t);
                sb.AppendLine($"In the scan of {t.RootPath}: {all.Count(a => a.Node >= 0):N0} apps matched to a folder");
            }
            foreach (var a in all.Where(a => !a.IsStore).OrderBy(a => a.FoundBy).ThenBy(a => a.Name))
                sb.AppendLine($"  {(a.FoundBy.Length > 0 ? a.FoundBy : "-"),-18} {a.Name,-58} {a.DiskFolder}");
        }

        /// <summary>--recycle: moves one file to the Recycle Bin and checks that it arrived there.</summary>
        public static bool Recycle(StringBuilder sb, string file)
        {
            ShellOps.QueryRecycleBin(null, out long b0, out long n0);
            bool ok = ShellOps.MoveToRecycleBin(new[] { Path.GetFullPath(file) }, IntPtr.Zero, out string err);
            ShellOps.QueryRecycleBin(null, out long b1, out long n1);
            sb.AppendLine($"MoveToRecycleBin returned {ok}{(err != null ? " (" + err + ")" : "")}; file still exists: {File.Exists(file)}");
            sb.AppendLine($"Recycle Bin before: {n0:N0} items / {b0:N0} bytes; after: {n1:N0} items / {b1:N0} bytes");
            return ok && !File.Exists(file) && n1 == n0 + 1;
        }
    }
}
