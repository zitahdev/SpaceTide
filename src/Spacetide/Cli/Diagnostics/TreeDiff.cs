using System;
using System.Collections.Generic;
using System.Text;
using Spacetide.Core;

namespace Spacetide.Cli
{
    /// <summary>Compares two scans of the same root entry by entry (by path), for verifying one scanner against another.</summary>
    static class TreeDiff
    {
        public sealed class Result
        {
            public long Compared, OnlyA, OnlyB, Different;
            public long OnlyABytes, OnlyBBytes;
            /// <summary>Different files by kind, with the bytes involved; folders whose flags or newest-change time differ.</summary>
            public long OnDiskDiffers, OnDiskBytes, LogicalOnly, LogicalBytes, DateOrFlagsOnly, FoldersDiffer;
            /// <summary>Paths (in A) of the files that differ, for a closer look by the caller.</summary>
            public readonly List<int> DifferentFilesA = new List<int>();
            public readonly List<string> Samples = new List<string>();
            public bool Same => OnlyA == 0 && OnlyB == 0 && Different == 0;
        }

        const NodeFlags Compared = NodeFlags.Directory | NodeFlags.Hidden | NodeFlags.System | NodeFlags.ReadOnly | NodeFlags.Compressed |
                                   NodeFlags.Sparse | NodeFlags.Reparse | NodeFlags.Offline | NodeFlags.Encrypted | NodeFlags.HardLink |
                                   NodeFlags.LinkDuplicate | NodeFlags.Denied | NodeFlags.Junction;

        /// <param name="skipChildrenA">Optional, per node of A: folders whose direct children are not compared.</param>
        /// <param name="ignoreTimeA">Optional, per node of A: folders whose newest-change time is not compared.</param>
        public static Result Compare(FileTree a, FileTree b, int maxSamples = 40, bool[] skipChildrenA = null, bool[] ignoreTimeA = null)
        {
            var r = new Result();
            var stack = new Stack<(int A, int B)>();
            stack.Push((a.Root, b.Root));
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            void Sample(string s) { if (r.Samples.Count < maxSamples) r.Samples.Add(s); }
            while (stack.Count > 0)
            {
                var (da, db) = stack.Pop();
                // An excused folder: its own entries may differ, but sub folders present in both are still compared below.
                bool excused = skipChildrenA != null && skipChildrenA[da];
                names.Clear();
                foreach (int cb in b.Children(db)) names[b.GetName(cb)] = cb;
                foreach (int ca in a.Children(da))
                {
                    string name = a.GetName(ca);
                    if (excused)
                    {
                        if (names.TryGetValue(name, out int eb) && a.IsDir(ca) && b.IsDir(eb)) stack.Push((ca, eb));
                        continue;
                    }
                    if (!names.TryGetValue(name, out int cb))
                    {
                        long n = a.IsDir(ca) ? 1L + a.Files[ca] + a.Dirs[ca] : 1;
                        r.OnlyA += n;
                        r.OnlyABytes += a.Alloc[ca];
                        Sample($"only in A: {a.GetPath(ca)}{(a.IsDir(ca) ? $"\\ ({a.Files[ca]:N0} files, {Format.Bytes(a.Alloc[ca])})" : $" ({Format.Bytes(a.Alloc[ca])})")}");
                        continue;
                    }
                    names.Remove(name);
                    r.Compared++;
                    var fa = a.Flags[ca] & Compared;
                    var fb = b.Flags[cb] & Compared;
                    if (a.IsDir(ca) && b.IsDir(cb))
                    {
                        if (fa != fb || ((ignoreTimeA == null || !ignoreTimeA[ca]) && a.Modified[ca] != b.Modified[cb]))
                        {
                            r.Different++;
                            r.FoldersDiffer++;
                            Sample($"folder differs: {a.GetPath(ca)}  flags {fa} / {fb}, newest change {Format.Date(a.Modified[ca])} / {Format.Date(b.Modified[cb])}");
                        }
                        stack.Push((ca, cb));
                    }
                    else if (fa != fb || a.Size[ca] != b.Size[cb] || a.Alloc[ca] != b.Alloc[cb] || a.Modified[ca] != b.Modified[cb])
                    {
                        r.Different++;
                        r.DifferentFilesA.Add(ca);
                        if (a.Alloc[ca] != b.Alloc[cb]) { r.OnDiskDiffers++; r.OnDiskBytes += Math.Abs(a.Alloc[ca] - b.Alloc[cb]); }
                        else if (a.Size[ca] != b.Size[cb]) { r.LogicalOnly++; r.LogicalBytes += Math.Abs(a.Size[ca] - b.Size[cb]); }
                        else r.DateOrFlagsOnly++;
                        Sample($"differs: {a.GetPath(ca)}  size {a.Size[ca]:N0} / {b.Size[cb]:N0}, on disk {a.Alloc[ca]:N0} / {b.Alloc[cb]:N0}, " +
                               $"modified {Format.Date(a.Modified[ca])} / {Format.Date(b.Modified[cb])}, flags {fa} / {fb}");
                    }
                }
                if (excused) continue;
                foreach (var kv in names)
                {
                    int cb = kv.Value;
                    long n = b.IsDir(cb) ? 1L + b.Files[cb] + b.Dirs[cb] : 1;
                    r.OnlyB += n;
                    r.OnlyBBytes += b.Alloc[cb];
                    Sample($"only in B: {b.GetPath(cb)}{(b.IsDir(cb) ? $"\\ ({b.Files[cb]:N0} files, {Format.Bytes(b.Alloc[cb])})" : $" ({Format.Bytes(b.Alloc[cb])})")}");
                }
            }
            return r;
        }

        public static void Print(StringBuilder sb, Result r, string labelA, string labelB)
        {
            sb.AppendLine($"Compared {r.Compared:N0} entries present in both.  Only in {labelA}: {r.OnlyA:N0} ({Format.Bytes(r.OnlyABytes)}).  " +
                          $"Only in {labelB}: {r.OnlyB:N0} ({Format.Bytes(r.OnlyBBytes)}).  Different: {r.Different:N0}.");
            foreach (var s in r.Samples) sb.AppendLine("  " + s);
        }
    }
}
