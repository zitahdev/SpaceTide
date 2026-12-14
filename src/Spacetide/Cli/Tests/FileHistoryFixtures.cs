using System;
using System.IO;
using System.Linq;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    internal static class FileHistoryFixtures
    {
        internal static void Run(string folder, Action<bool, string> check)
        {
            string previous = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(folder, "data"));
            try
            {
                string a = Directory.CreateDirectory(Path.Combine(folder, "installed")).FullName;
                string b = Directory.CreateDirectory(Path.Combine(folder, "other")).FullName;
                string original = Path.Combine(a, "library.dll"), copy = Path.Combine(b, "copy.bin"), alias = Path.Combine(b, "already-linked.bin");
                foreach (string path in new[] { original, copy, alias, Path.Combine(folder, "outside.bin") }) File.WriteAllText(path, "same");
                check(DuplicateFinder.ReplaceWithHardLink(original, alias, out _), "made two names of one file in separate selection roots");
                string target = ScanSet.Canonical(new[] { a, b, a });
                var tree = ScanEngine.Scan(new ScanOptions { Path = target, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);
                int[] scopes = ScanSet.Parts(target).Select(tree.FindByPath).ToArray();
                var folderOnly = FileTree.FolderFromScan(tree, tree.FindByPath(a), a);
                check(folderOnly.RootPath == a && !folderOnly.IsSet && folderOnly.FindByPath(original) >= 0 && folderOnly.FindByPath(copy) < 0 &&
                      folderOnly.Files[folderOnly.Root] == tree.Files[tree.FindByPath(a)], "a single folder selected from a larger index has its own paths, file totals and history root");
                var groups = DuplicateFinder.Find(tree, scopes, new DupOptions { MinSize = 1 }, new DupProgress(), CancellationToken.None);
                check(groups.Count == 1 && groups[0].Files.Count == 2 && groups[0].Wasted == 4 && groups[0].Files.Any(f => f.Path == copy),
                    "a search across two locations finds a cross-folder match and counts existing hard links once");
                var safety = new DuplicateSafety(new[] { b });
                check(safety.ProgramFile(tree, new DupFile { Path = original, Node = tree.FindByPath(original) }) &&
                      safety.ProgramFile(tree, new DupFile { Path = copy, Node = tree.FindByPath(copy) }),
                    "both a library and an ordinary data file under an installed app are flagged for individual review");

                check(!DuplicateFinder.VerifiedCopy(original, alias, 4, out _) && DuplicateFinder.VerifiedCopy(original, copy, 4, out _) &&
                      !DuplicateFinder.VerifiedCopy(original, copy, 5, out _), "verification rejects existing aliases and changed sizes");
                check(!FastDelete.DeleteFile(b, out _) && File.Exists(copy), "a stale duplicate path that now names a directory cannot delete its contents");
                string missing = Path.Combine(b, "absent");
                using (var log = new FileHistory("Duplicates"))
                {
                    var progress = new FastDelete.Progress { Removed = (path, bytes) => log.Record(FileHistory.Deleted, path, bytes, original) };
                    FastDelete.Delete(new[] { copy, missing }, progress, CancellationToken.None);
                    log.Record(FileHistory.Linked, alias, 4, original);
                }
                var records = FileHistory.Read("", false, 0, 100, CancellationToken.None);
                var removed = FileHistory.Read("COPY.BIN", true, 0, 100, CancellationToken.None);
                check(records.Count == 2 && removed.Count == 1 && removed[0].Other == original && removed[0].Path == copy && removed[0].Size == 4,
                    "history reopens, filters removed copies by path, records the keeper and omits a missing file");
                string legacy = Directory.CreateDirectory(Core.Organize.OrganizeRun.LogFolder).FullName;
                File.WriteAllLines(Path.Combine(legacy, "old.undone"), new[] { "# Rename", "move\tbefore\tafter\t12" });
                check(FileHistory.Read("before", false, 0, 10, CancellationToken.None).Any(e => e.Source.Contains("undone") && e.Other == "after") &&
                      FileHistory.Read("", false, 1, 1, CancellationToken.None).Count == 1, "earlier rename runs, undo status and history paging are readable");
            }
            finally { Environment.SetEnvironmentVariable("SPACETIDE_DATA", previous); }
        }
    }
}
