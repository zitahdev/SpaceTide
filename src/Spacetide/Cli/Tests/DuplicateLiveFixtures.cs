using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    static class DuplicateLiveFixtures
    {
        public static void Run(string dir, Action<bool, string> check)
        {
            Directory.CreateDirectory(dir);
            long large = DuplicateFinder.MiddleProbeSize;
            foreach (string name in new[] { "quick-a", "quick-b", "quick-c", "large-a", "large-b", "different-middle", "different-elsewhere" })
            {
                using var file = File.Create(Path.Combine(dir, name));
                file.SetLength(name.StartsWith("quick") ? 128 << 10 : large);
                if (!name.StartsWith("different")) continue;
                file.Position = name == "different-middle" ? large / 2 : large / 4;
                file.WriteByte(1);
            }
            var tree = ScanEngine.Scan(new ScanOptions { Path = dir, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);
            var p = new DupProgress();
            bool paths = true, largeStarted = false;
            int quickReads = 0, quickMatches = 0, newQuickSets = 0;
            var full = new List<string>();
            var opt = new DupOptions { MinSize = 1, Threads = 1, ProbeThreads = 1 };
            opt.ReadForTests = (file, whole) =>
            {
                paths &= p.CurrentFile == file;
                if (file.Size == large) largeStarted = true;
                if (!whole) return;
                if (file.Size < large) quickReads++;
                full.Add(Path.GetFileName(file.Path));
            };
            opt.MatchFound = (first, copy, newSet) =>
            {
                if (first.Size == large) return;
                quickMatches++;
                if (newSet) newQuickSets++;
                check(!largeStarted && quickReads == quickMatches + 1,
                    "a fully checked copy appears immediately, before the large files and any remaining copies");
            };
            var groups = DuplicateFinder.Find(tree, tree.Root, opt, p, CancellationToken.None);
            check(paths && p.CurrentFile == null && quickMatches == 2 && newQuickSets == 1,
                "the active path follows each reader and a third copy joins its existing live set");
            check(groups.Count == 2 && groups[0].Size == large && groups[0].Files.Count == 2 && groups[1].Files.Count == 3 &&
                !full.Contains("different-middle") && full.Contains("different-elsewhere") && p.Fraction == 1 && p.Done == 7,
                "a different midpoint saves a full read and files matching all three samples still need a whole-file match");

            using var stop = new CancellationTokenSource();
            int delivered = 0;
            opt.ReadForTests = null;
            opt.MatchFound = (first, copy, newSet) => { delivered++; stop.Cancel(); };
            bool stopped = false;
            try { DuplicateFinder.Find(tree, tree.Root, opt, p, stop.Token); }
            catch (OperationCanceledException) { stopped = true; }
            check(stopped && delivered == 1 && p.CurrentFile == null && p.Done < p.Candidates,
                "canceling inside a batch retains the first confirmed pair and clears active readers");
        }
    }
}
