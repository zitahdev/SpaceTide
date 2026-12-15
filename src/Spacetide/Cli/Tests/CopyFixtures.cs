using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Copy;
using Spacetide.Core.Organize;

namespace Spacetide.Cli
{
    /// <summary>The Copy / Move page's engine on real files: every size class, every choice for a taken name, a drive
    /// that gives back other bytes than it was sent, Stop, and moves - within the drive and as to another one.</summary>
    internal static unsafe class CopyFixtures
    {
        const int Mid = 3 * (1 << 20) + 5, Large = 33 * (1 << 20) + 7;

        internal static void Run(string root, Action<bool, string> check)
        {
            Directory.CreateDirectory(root);
            try { Tests(root, check); }
            finally
            {
                CopyRun.AfterWriteForTests = null;
                CopyPlan.OtherDriveForTests = false;
            }
        }

        static void Tests(string root, Action<bool, string> check)
        {
            string from = Path.Combine(root, "from"), tree = Path.Combine(from, "tree");
            var old = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);

            // ---- a tree with every kind of file
            int[] sizes = { 0, 1, 100, 511, 512, 513, 4095, 4096, 4097, 65536, 70001, (1 << 20) - 1, 1 << 20, (1 << 20) + 1, Mid, Large };
            foreach (int size in sizes) Write(Path.Combine(tree, "sizes", size + ".bin"), size, size + 1);
            Write(Path.Combine(tree, "Größe und 日本語", "naïve – ✓.txt"), 2000, 7);
            Directory.CreateDirectory(Path.Combine(tree, "empty", "inner"));
            string deep = Path.Combine(tree, string.Join("\\", Enumerable.Repeat("a folder with a rather long name " + new string('x', 30), 5)));
            Write(Path.Combine(deep, "deep.txt"), 5000, 9);
            string marked = Path.Combine(tree, "marked.txt"), dated = Path.Combine(tree, "dated.txt"), streamed = Path.Combine(tree, "streamed.txt");
            Write(marked, 300, 11);
            Write(dated, 9000, 12);
            Write(streamed, 6000, 13);
            SetStream(streamed, "notes", new string('n', 5000));
            SetStream(marked, "notes", "beside a read-only file");
            SetStream(streamed, "Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.SetCreationTimeUtc(dated, old);
            File.SetLastWriteTimeUtc(dated, old.AddDays(40));
            File.SetAttributes(marked, FileAttributes.ReadOnly | FileAttributes.Hidden);
            Directory.SetLastWriteTimeUtc(Path.Combine(tree, "empty"), old);
            long files = Directory.EnumerateFiles(Long(tree), "*", SearchOption.AllDirectories).LongCount();
            long bytes = Directory.EnumerateFiles(Long(tree), "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

            // ---- copy, each copy read back
            string to = Path.Combine(root, "to");
            var result = Copy(new[] { tree }, to, CopyClash.Skip);
            string copy = Path.Combine(to, "tree");
            check(result.Failed == 0 && result.Files == files && result.Bytes == bytes && result.Verified && !result.Stopped,
                $"copy: {files} files of every size are copied ({result.Files}, {result.Failed} failed: {First(result)})");
            check(SameTree(tree, copy, out string differs), "copy: every copy holds the same data, dates, attributes and named streams (" + differs + ")");
            check(result.Checked >= bytes - 1000, $"copy: what was written is read back and compared ({result.Checked:N0} of {bytes:N0} bytes)");
            check(Directory.Exists(Path.Combine(copy, "empty", "inner")) && Directory.GetLastWriteTimeUtc(Path.Combine(copy, "empty")) == old,
                "copy: folders with nothing in them are made, and a new folder gets its original's date");
            check(ReadStream(Path.Combine(copy, "streamed.txt"), "notes") == new string('n', 5000) && ReadStream(Path.Combine(copy, "streamed.txt"), "Zone.Identifier").Contains("ZoneId=3"),
                "copy: data stored beside a file goes with it");
            check(ReadStream(Path.Combine(copy, "marked.txt"), "notes") == "beside a read-only file", "copy: also beside a read-only file");
            bool ntfs = VolumeInfo.ForPath(root).IsNtfs;
            check(!ntfs || Allocated(Path.Combine(copy, "sizes", "100.bin")) % 4096 != 0 || Allocated(Path.Combine(copy, "sizes", "100.bin")) == 0,
                "copy: a file of 100 bytes still lives in the drive's index, taking no cluster");
            check(!Directory.EnumerateFiles(Long(to), "*" + CopyRun.PartEnding, SearchOption.AllDirectories).Any(), "copy: no unfinished file is left");

            // ---- the other ways through: not read back, and all through Windows' cache
            string plain = Path.Combine(root, "plain"), cached = Path.Combine(root, "cached");
            result = Copy(new[] { tree }, plain, CopyClash.Skip, verify: false);
            check(result.Failed == 0 && !result.Verified && result.Checked == 0 && SameTree(tree, Path.Combine(plain, "tree"), out differs),
                "copy: without reading back, the copies are the same (" + differs + ")");
            result = Copy(new[] { tree }, cached, CopyClash.Skip, options: new CopyOptions { Cached = true });
            check(result.Failed == 0 && result.Checked >= bytes - 1000 && SameTree(tree, Path.Combine(cached, "tree"), out differs),
                "copy: through Windows' cache, the copies are sent to the drive, read back from it and the same (" + differs + ")");
            result = Copy(new[] { tree }, Path.Combine(root, "one"), CopyClash.Skip, options: new CopyOptions { Threads = 1, LargeAtOnce = 0 });
            check(result.Failed == 0 && SameTree(tree, Path.Combine(root, "one", "tree"), out differs), "copy: on one thread, large files too (" + differs + ")");

            // ---- a name that is taken
            string theirs = Path.Combine(copy, "dated.txt"), theirLarge = Path.Combine(copy, "sizes", Large + ".bin");
            File.WriteAllText(theirs, "theirs");
            File.SetLastWriteTimeUtc(theirs, old.AddDays(50));                  // newer than ours
            File.WriteAllText(theirLarge, "their large one");
            File.SetLastWriteTimeUtc(theirLarge, old);                           // older than ours
            File.SetAttributes(Path.Combine(copy, "marked.txt"), FileAttributes.ReadOnly);
            var plan = CopyPlan.Make(new[] { tree }, to, CopyClash.Skip, 4, CancellationToken.None);
            check(plan.Kept == files && plan.Files == 0 && plan.Replaced == 0, $"taken names: the plan knows every file is there already ({plan.Kept} of {files})");
            result = CopyRun.Run(plan, new CopyOptions(), CancellationToken.None);
            check(result.Skipped == files && result.Files == 0 && File.ReadAllText(theirs) == "theirs", "taken names, skip: nothing is written");
            plan = CopyPlan.Make(new[] { tree }, to, CopyClash.ReplaceOlder, 4, CancellationToken.None);
            check(plan.Replaced == 1 && plan.Files == 1, $"taken names, replace older: the plan counts the one older file ({plan.Replaced} of {plan.Files})");
            result = CopyRun.Run(plan, new CopyOptions(), CancellationToken.None);
            check(result.Files == 1 && File.ReadAllText(theirs) == "theirs" && new FileInfo(theirLarge).Length == Large && Same(Path.Combine(tree, "sizes", Large + ".bin"), theirLarge),
                "taken names, replace older: the older file is replaced, the newer one stays");
            plan = CopyPlan.Make(new[] { tree }, to, CopyClash.Replace, 4, CancellationToken.None);
            check(plan.Replaced == files, $"taken names, replace: the plan counts every file it replaces ({plan.Replaced})");
            result = CopyRun.Run(plan, new CopyOptions(), CancellationToken.None);
            check(result.Failed == 0 && result.Files == files && SameTree(tree, copy, out differs) &&
                  !Directory.EnumerateFiles(Long(to), "*" + CopyRun.PartEnding, SearchOption.AllDirectories).Any(),
                "taken names, replace: every file is replaced, a read-only one too (" + differs + First(result) + ")");
            string both = Path.Combine(root, "both");
            Write(Path.Combine(both, "a.txt"), 10, 1);
            Write(Path.Combine(from, "a.txt"), 777, 2);
            Write(Path.Combine(from, "b.bin"), Large, 3);
            File.Copy(Path.Combine(from, "a.txt"), Path.Combine(both, "b.bin"));
            result = Copy(new[] { Path.Combine(from, "a.txt"), Path.Combine(from, "b.bin") }, both, CopyClash.KeepBoth);
            check(result.Files == 2 && new FileInfo(Path.Combine(both, "a.txt")).Length == 10 && Same(Path.Combine(from, "a.txt"), Path.Combine(both, "a (2).txt")) &&
                  new FileInfo(Path.Combine(both, "b.bin")).Length == 777 && Same(Path.Combine(from, "b.bin"), Path.Combine(both, "b (2).bin")),
                "taken names, keep both: the copy gets a number, the file that was there stays");

            DestinationChanges(root, Path.Combine(from, "b.bin"), check);
            if (ntfs) StreamMoves(root, check);

            // ---- two picked items of one name; files picked on their own
            Write(Path.Combine(from, "x", "same.txt"), 50, 4);
            Write(Path.Combine(from, "y", "same.txt"), 60, 5);
            Write(Path.Combine(from, "x", "dup", "1.txt"), 70, 6);
            Write(Path.Combine(from, "y", "dup", "2.txt"), 80, 7);
            string picked = Path.Combine(root, "picked");
            result = Copy(new[] { Path.Combine(from, "x", "same.txt"), Path.Combine(from, "y", "same.txt"), Path.Combine(from, "x", "dup"), Path.Combine(from, "y", "dup") }, picked, CopyClash.Replace);
            check(result.Failed == 0 && new FileInfo(Path.Combine(picked, "same.txt")).Length == 50 && new FileInfo(Path.Combine(picked, "same (2).txt")).Length == 60 &&
                  File.Exists(Path.Combine(picked, "dup", "1.txt")) && File.Exists(Path.Combine(picked, "dup (2)", "2.txt")),
                "two picked items of one name: the second gets a number, whatever the choice for taken names");

            // ---- what cannot be done at all
            check(Throws(() => CopyPlan.Make(new[] { tree }, Path.Combine(tree, "sizes", "inside"), CopyClash.Skip, 2, CancellationToken.None)),
                "a destination inside a folder being copied is refused");
            check(Throws(() => CopyPlan.Make(new[] { tree }, from, CopyClash.Skip, 2, CancellationToken.None)), "copying a folder onto itself is refused");
            check(Throws(() => CopyPlan.Make(new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows) }, picked, CopyClash.Skip, 2, CancellationToken.None, null, move: true)),
                "moving the Windows folder is refused before anything is read");

            // ---- a drive that gives back other bytes than it was sent
            foreach (var (what, name, when) in new (string, string, Func<long, int, bool>)[]
            {
                ("a file in the index", "100.bin", (at, length) => length == 100),
                ("a small file", "70001.bin", (at, length) => at == 0 && length == 73728),
                ("a file of several blocks", Mid + ".bin", (at, length) => at == 3 << 20 && length == 4096),
                ("a large file", Large + ".bin", (at, length) => at == 8 << 20 && length == 4 << 20),
            })
            {
                string bad = Path.Combine(root, "bad " + name);
                int hits = 0;
                Corrupt((at, length) => when(at, length) && Interlocked.Increment(ref hits) == 1);
                result = Copy(new[] { Path.Combine(tree, "sizes") }, bad, CopyClash.Skip);
                CopyRun.AfterWriteForTests = null;
                check(hits >= 1 && result.Failed == 1 && result.Files == sizes.Length - 1 && !File.Exists(Path.Combine(bad, "sizes", name)) &&
                      result.Errors.Count == 1 && result.Errors[0].Contains(name) && result.Errors[0].Contains("did not read back") &&
                      !Directory.EnumerateFiles(bad, "*" + CopyRun.PartEnding, SearchOption.AllDirectories).Any(),
                    $"read back: {what} that comes back changed is noticed, reported and removed, and the others are copied ({result.Failed} failed, {result.Files} copied)");
            }

            // ---- a file another program holds
            string held = Path.Combine(root, "held");
            using (new FileStream(Path.Combine(tree, "sizes", "4096.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                result = Copy(new[] { Path.Combine(tree, "sizes") }, held, CopyClash.Skip);
            check(result.Failed == 1 && result.Files == sizes.Length - 1 && !File.Exists(Path.Combine(held, "sizes", "4096.bin")),
                "a file another program holds is reported, and the rest is copied");

            // ---- Stop
            string stopped = Path.Combine(root, "stopped");
            using (var stop = new CancellationTokenSource())
            {
                int writes = 0;
                CopyRun.AfterWriteForTests = (file, at, length) => { if (Interlocked.Increment(ref writes) == 6) stop.Cancel(); };
                plan = CopyPlan.Make(new[] { Path.Combine(tree, "sizes") }, stopped, CopyClash.Skip, 2, CancellationToken.None);
                result = CopyRun.Run(plan, new CopyOptions { Threads = 2 }, stop.Token);
                CopyRun.AfterWriteForTests = null;
            }
            bool whole = Directory.EnumerateFiles(stopped, "*", SearchOption.AllDirectories).All(f => Same(Path.Combine(tree, "sizes", Path.GetFileName(f)), f));
            check(result.Stopped && result.Files < sizes.Length && result.Failed == 0 && whole,
                $"stop: the run ends, and every file there is a whole copy - nothing half written ({result.Files} copied)");

            // ---- move within the drive: nothing is copied
            string work = Path.Combine(root, "work"), moved = Path.Combine(root, "moved");
            Copy(new[] { tree }, work, CopyClash.Skip);
            string mine = Path.Combine(work, "tree");
            result = Move(new[] { mine }, moved, CopyClash.Skip);
            check(result.FoldersMoved == 1 && result.Failed == 0 && result.Checked == 0 && !Directory.Exists(mine) && SameTree(tree, Path.Combine(moved, "tree"), out differs),
                "move within a drive: a folder with nothing of its name in the way goes whole, in one step (" + differs + ")");
            // into a folder that is there: file by file, a taken name as chosen
            Copy(new[] { Path.Combine(tree, "sizes") }, work, CopyClash.Skip);
            string into = Path.Combine(root, "into");
            Write(Path.Combine(into, "sizes", "100.bin"), 5, 1);
            Write(Path.Combine(into, "sizes", "other.bin"), 5, 1);
            result = Move(new[] { Path.Combine(work, "sizes") }, into, CopyClash.Skip);
            check(result.Moved == sizes.Length - 1 && result.Skipped == 1 && result.Failed == 0 && File.Exists(Path.Combine(work, "sizes", "100.bin")) &&
                  new FileInfo(Path.Combine(into, "sizes", "100.bin")).Length == 5 && Directory.GetFiles(Path.Combine(work, "sizes")).Length == 1 &&
                  Same(Path.Combine(tree, "sizes", Mid + ".bin"), Path.Combine(into, "sizes", Mid + ".bin")),
                $"move within a drive, into a folder that is there: files change folders, and one whose name is taken stays where it is ({result.Moved} moved, {result.Skipped} left)");
            result = Move(new[] { Path.Combine(work, "sizes") }, into, CopyClash.Replace);
            check(result.Moved == 1 && result.Failed == 0 && !Directory.Exists(Path.Combine(work, "sizes")) && new FileInfo(Path.Combine(into, "sizes", "100.bin")).Length == 100 &&
                  File.Exists(Path.Combine(into, "sizes", "other.bin")),
                "move within a drive, replace: the file takes the place of the one there, and its emptied folder is removed");

            // ---- move as to another drive: copied, read back, and only then removed
            CopyPlan.OtherDriveForTests = true;
            Copy(new[] { tree }, work, CopyClash.Skip);
            string far = Path.Combine(root, "far");
            result = Move(new[] { mine }, far, CopyClash.Skip);
            check(result.Failed == 0 && result.Files == files && result.Removed == files && result.Kept == 0 && result.Checked >= bytes - 1000 &&
                  !Directory.Exists(mine) && SameTree(tree, Path.Combine(far, "tree"), out differs),
                $"move to another drive: every file is copied, read back and then removed, read-only ones and the folders too ({result.Removed} of {files}; {differs}{First(result)})");

            // one copy comes back changed: its original stays
            Copy(new[] { Path.Combine(tree, "sizes") }, work, CopyClash.Skip);
            string far2 = Path.Combine(root, "far2");
            int once = 0;
            Corrupt((at, length) => at == 0 && length == 73728 && Interlocked.Increment(ref once) == 1);
            result = Move(new[] { Path.Combine(work, "sizes") }, far2, CopyClash.Skip);
            CopyRun.AfterWriteForTests = null;
            check(result.Failed == 1 && result.Removed == sizes.Length - 1 && Same(Path.Combine(tree, "sizes", "70001.bin"), Path.Combine(work, "sizes", "70001.bin")) &&
                  Directory.GetFiles(Path.Combine(work, "sizes")).Length == 1 && !File.Exists(Path.Combine(far2, "sizes", "70001.bin")),
                "move to another drive: a file whose copy fails keeps its original, in its folder, and the others are moved");
            Directory.Delete(Path.Combine(work, "sizes"), true);

            // an original a program still holds: copied, and kept
            Copy(new[] { Path.Combine(tree, "sizes") }, work, CopyClash.Skip);
            string far3 = Path.Combine(root, "far3");
            using (new FileStream(Path.Combine(work, "sizes", "4097.bin"), FileMode.Open, FileAccess.Read, FileShare.Read))
                result = Move(new[] { Path.Combine(work, "sizes") }, far3, CopyClash.Skip);
            check(result.Kept == 1 && result.Removed == sizes.Length - 1 && File.Exists(Path.Combine(work, "sizes", "4097.bin")) &&
                  Same(Path.Combine(tree, "sizes", "4097.bin"), Path.Combine(far3, "sizes", "4097.bin")),
                "move to another drive: an original a program holds open is kept, with its copy made, and said so");
            Directory.Delete(Path.Combine(work, "sizes"), true);

            // stopped half-way: each file is whole in one of the two places
            Copy(new[] { Path.Combine(tree, "sizes") }, work, CopyClash.Skip);
            string far4 = Path.Combine(root, "far4");
            using (var stop = new CancellationTokenSource())
            {
                int writes = 0;
                CopyRun.AfterWriteForTests = (file, at, length) => { if (Interlocked.Increment(ref writes) == 6) stop.Cancel(); };
                plan = CopyPlan.Make(new[] { Path.Combine(work, "sizes") }, far4, CopyClash.Skip, 2, CancellationToken.None, null, move: true);
                result = CopyRun.Run(plan, new CopyOptions { Move = true, Threads = 2 }, stop.Token);
                CopyRun.AfterWriteForTests = null;
            }
            int here = 0, there = 0, neither = 0, twice = 0;
            foreach (int size in sizes)
            {
                string original = Path.Combine(tree, "sizes", size + ".bin"), a = Path.Combine(work, "sizes", size + ".bin"), b = Path.Combine(far4, "sizes", size + ".bin");
                bool inA = File.Exists(a) && Same(original, a), inB = File.Exists(b) && Same(original, b);
                if (inA && inB) twice++; else if (inA) here++; else if (inB) there++; else neither++;
            }
            check(result.Stopped && neither == 0 && twice == 0 && there == result.Removed && here > 0 && there > 0,
                $"move to another drive, stopped half-way: every file is whole in exactly one place ({there} moved, {here} where they were, {neither} lost)");
            CopyPlan.OtherDriveForTests = false;
        }

        static void StreamMoves(string root, Action<bool, string> check)
        {
            string target = Path.Combine(root, "streams");
            string file = Path.Combine(root, "many.txt");
            Write(file, 52, 11);
            // Enough names to exceed the initial 64 KiB listing.
            string prefix = new string('a', 190);
            for (int i = 0; i < 170; i++) SetStream(file, prefix + i, "part " + i);
            var result = Copy(new[] { file }, target, CopyClash.Skip);
            string there = Path.Combine(target, "many.txt");
            bool complete = result.Files == 1;
            try
            {
                for (int i = 0; i < 170 && complete; i++)
                    complete = ReadStream(there, prefix + i) == "part " + i;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException) { complete = false; }
            check(complete, "copy keeps named data even when its listing exceeds 64 KiB" + First(result));

            string notes = Path.Combine(root, "notes.txt"), download = Path.Combine(root, "download.txt");
            Write(notes, 100, 3);
            Write(download, 100, 4);
            SetStream(notes, "notes", "keep");
            SetStream(download, "Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            CopyPlan.OtherDriveForTests = true;
            try
            {
                var plan = CopyPlan.Make(new[] { notes, download }, target, CopyClash.Skip, 2, CancellationToken.None, move: true);
                result = CopyRun.Run(plan, new CopyOptions { Move = true, NoDestinationStreams = true }, CancellationToken.None);
                check(result.Failed == 1 && result.Removed == 1 && File.Exists(notes) && ReadStream(notes, "notes") == "keep" &&
                    !File.Exists(Path.Combine(target, "notes.txt")) && !File.Exists(download) && File.Exists(Path.Combine(target, "download.txt")),
                    "moving to a drive without streams preserves files with named data and still moves downloads");

                string sparse = Path.Combine(root, "sparse.bin"), copy = Path.Combine(target, "sparse.bin");
                Write(sparse, 8192, 6);
                using (var stream = File.OpenWrite(sparse))
                {
                    const uint SetSparse = 0x900C4;
                    check(Native.DeviceIoControl(stream.SafeFileHandle, SetSparse, null, 0, null, 0, out _, IntPtr.Zero),
                        "the test file is sparse so Windows handles the copy");
                }
                File.SetAttributes(sparse, FileAttributes.ReadOnly);
                result = Move(new[] { sparse }, target, CopyClash.Skip);
                check(result.Removed == 1 && !File.Exists(sparse) && File.Exists(copy) &&
                    (File.GetAttributes(copy) & FileAttributes.ReadOnly) != 0 && new FileInfo(copy).Length == 8192,
                    "a read-only sparse file can be moved across drives and stays read-only" + First(result));
            }
            finally { CopyPlan.OtherDriveForTests = false; }
        }

        static void DestinationChanges(string root, string large, Action<bool, string> check)
        {
            string target = Path.Combine(root, "changes"), source = Path.Combine(root, "source");
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(source);
            check(Throws(() => CopyPlan.Make(new[] { large }, @"\archive", CopyClash.Skip, 1, CancellationToken.None)) &&
                Throws(() => CopyPlan.Make(new[] { large }, root.Substring(0, 2) + "archive", CopyClash.Skip, 1, CancellationToken.None)),
                "a partial destination cannot silently use the current drive or working folder");
            string blocked = Path.Combine(root, "blocked");
            var pending = CopyPlan.Make(new[] { large }, blocked, CopyClash.Skip, 1, CancellationToken.None);
            using (AppData.HoldWrites(new[] { root }))
                check(Throws(() => CopyRun.Run(pending, new CopyOptions(), CancellationToken.None)) && !Directory.Exists(blocked),
                    "a drive claimed by Recover after planning receives no destination folder or files");
            bool canceled = false;
            try { CopyRun.Run(pending, new CopyOptions(), new CancellationToken(true)); }
            catch (OperationCanceledException) { canceled = true; }
            check(canceled && !Directory.Exists(blocked), "Stop after planning leaves the destination untouched");
            var before = IgnoredPaths.Current;
            try
            {
                IgnoredPaths.Current = new IgnoredPaths(new[] { large });
                check(Throws(() => CopyRun.Run(pending, new CopyOptions(), CancellationToken.None)) && !Directory.Exists(blocked),
                    "a change to the ignore list invalidates an outstanding transfer plan");
            }
            finally { IgnoredPaths.Current = before; }
            string unfinished = Path.Combine(target, Path.GetFileName(large) + CopyRun.PartEnding);
            File.WriteAllText(unfinished, "keep");
            var result = Copy(new[] { large }, target, CopyClash.Skip, options: new CopyOptions { LargeAtOnce = 1 });
            check(result.Files == 1 && Same(large, Path.Combine(target, Path.GetFileName(large))) &&
                File.Exists(unfinished) && File.ReadAllText(unfinished) == "keep",
                "a large copy leaves an existing file with the unfinished suffix intact");

            string existing = Path.Combine(target, Path.GetFileName(large));
            DateTime modified = File.GetLastWriteTimeUtc(large);
            File.SetLastWriteTimeUtc(existing, modified.AddDays(-1));
            CopyRun.AfterWriteForTests = (file, at, length) =>
            {
                if (at != 0) return;
                File.WriteAllText(existing, "changed during copy");
                File.SetLastWriteTimeUtc(existing, modified.AddDays(1));
            };
            try { result = Copy(new[] { large }, target, CopyClash.ReplaceOlder, options: new CopyOptions { LargeAtOnce = 1 }); }
            finally { CopyRun.AfterWriteForTests = null; }
            check(result.Skipped == 1 && result.Files == 0 && result.Failed == 0 && File.ReadAllText(existing) == "changed during copy" &&
                Directory.EnumerateFiles(target, "*" + CopyRun.PartEnding).SequenceEqual(new[] { unfinished }),
                "a large replacement leaves a newer edit made during the copy and removes its own temporary file");

            CopyPlan.OtherDriveForTests = true;
            try
            {
                string small = Path.Combine(source, "small.bin");
                Write(small, 16384, 5);
                var movePlan = CopyPlan.Make(new[] { large, small }, target, CopyClash.Replace, 2, CancellationToken.None, move: true);
                result = CopyRun.Run(movePlan, new CopyOptions { Move = true, Cached = true, LargeAtOnce = 1, FailFlush = true }, CancellationToken.None);
                check(result.Failed == 2 && result.Removed == 0 && File.Exists(small) && File.Exists(large) &&
                    !File.Exists(Path.Combine(target, "small.bin")) && File.ReadAllText(existing) == "changed during copy",
                    "failed writes from the cache keep both originals and leave a previous destination intact");
            }
            finally { CopyPlan.OtherDriveForTests = false; }

            string empty = Directory.CreateDirectory(Path.Combine(source, "empty")).FullName;
            File.WriteAllText(Path.Combine(target, "empty"), "keep");
            result = Copy(new[] { empty }, target, CopyClash.Skip);
            check(result.Failed == 1 && result.ErrorCount == 1 && File.ReadAllText(Path.Combine(target, "empty")) == "keep",
                "an empty folder blocked by a file counts as a failure and explains why");

            foreach (bool move in new[] { false, true })
            {
                string action = move ? "move" : "copy";
                string file = Path.Combine(source, action), there = Path.Combine(target, action);
                File.WriteAllText(file, "original");
                var plan = CopyPlan.Make(new[] { file }, target, CopyClash.Replace, 1, CancellationToken.None, move: move);
                File.WriteAllText(there, "appeared");
                result = CopyRun.Run(plan, new CopyOptions { Move = move }, CancellationToken.None);
                check(plan.Replaced == 0 && result.Skipped == 1 && File.Exists(file) && File.ReadAllText(there) == "appeared",
                    action + " leaves a file that appeared after the replacement count was confirmed");
                File.WriteAllText(file, "original");
                DateTime when = File.GetLastWriteTimeUtc(file);
                File.SetLastWriteTimeUtc(there, when.AddDays(-1));
                plan = CopyPlan.Make(new[] { file }, target, CopyClash.ReplaceOlder, 1, CancellationToken.None, move: move);
                File.WriteAllText(there, "updated");
                File.SetLastWriteTimeUtc(there, when.AddDays(1));
                result = CopyRun.Run(plan, new CopyOptions { Move = move }, CancellationToken.None);
                check(plan.Replaced == 1 && result.Skipped == 1 && File.Exists(file) && File.ReadAllText(there) == "updated",
                    action + " checks Replace older again after review");
            }
        }

        // ------------------------------------------------------------------ helpers

        static CopyResult Copy(string[] sources, string target, CopyClash clash, bool verify = true, CopyOptions options = null)
        {
            var plan = CopyPlan.Make(sources, target, clash, 4, CancellationToken.None);
            options ??= new CopyOptions();
            options.Verify = verify;
            return CopyRun.Run(plan, options, CancellationToken.None);
        }

        static CopyResult Move(string[] sources, string target, CopyClash clash)
        {
            var plan = CopyPlan.Make(sources, target, clash, 4, CancellationToken.None, null, move: true);
            return CopyRun.Run(plan, new CopyOptions { Move = true }, CancellationToken.None);
        }

        static string First(CopyResult result) => result.Errors.Count == 0 ? "" : " " + result.Errors[0].Replace("\n", ": ");

        static string Long(string path) => Organizer.Long(path);

        static void Write(string path, int size, int seed)
        {
            Directory.CreateDirectory(Long(Path.GetDirectoryName(path)));
            var data = new byte[size];
            ulong x = 0x9E3779B97F4A7C15UL * (ulong)(seed + 1);
            for (int i = 0; i < size; i++)
            {
                if ((i & 7) == 0) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; }
                data[i] = (byte)(x >> ((i & 7) * 8));
            }
            File.WriteAllBytes(Long(path), data);
        }

        static FileStream OpenStream(string file, string stream, uint access, uint disposition) => new FileStream(
            Native.CreateFileW(Long(file) + ":" + stream, access, Native.FILE_SHARE_ALL, IntPtr.Zero, disposition, 0, IntPtr.Zero),
            access == 0x40000000 ? FileAccess.Write : FileAccess.Read);

        static void SetStream(string file, string stream, string text)
        {
            using var writer = new StreamWriter(OpenStream(file, stream, 0x40000000, 2), new System.Text.UTF8Encoding(false));
            writer.Write(text);
        }

        static string ReadStream(string file, string stream)
        {
            using var reader = new StreamReader(OpenStream(file, stream, 0x80000000, Native.OPEN_EXISTING));
            return reader.ReadToEnd();
        }

        static bool Same(string a, string b) => OrganizeRun.SameContents(Long(a), Long(b), CancellationToken.None);

        static bool Throws(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }

        static long Allocated(string path)
        {
            if (CopyNative.Create(IntPtr.Zero, CopyNative.NtPath(path), CopyNative.FILE_READ_ATTRIBUTES | CopyNative.SYNCHRONIZE, 7, CopyNative.FILE_OPEN,
                    CopyNative.FILE_SYNCHRONOUS_IO_NONALERT, 0, 0, out IntPtr file) != 0) return -1;
            CopyNative.Query(file, out var info);
            Native.NtClose(file);
            return info.Allocated;
        }

        /// <summary>Makes the copy's drive give back other bytes for one block: junk is written over it right after
        /// the block itself, before it is read back.</summary>
        static void Corrupt(Func<long, int, bool> when)
        {
            CopyRun.AfterWriteForTests = (file, at, length) =>
            {
                if (!when(at, length)) return;
                IntPtr junk = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)4096, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                for (int i = 0; i < 4096; i++) ((byte*)junk)[i] = 0xEE;
                long pos = at;
                CopyNative.NtWriteFile(file, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, (byte*)junk, (uint)Math.Min(length, 4096), &pos, IntPtr.Zero);
                Native.VirtualFree(junk, UIntPtr.Zero, Native.MEM_RELEASE);
            };
        }

        /// <summary>Whether every file and folder under <paramref name="a"/> is under <paramref name="b"/> with the
        /// same data, named streams, dates and attributes, and nothing else is.</summary>
        static bool SameTree(string a, string b, out string differs)
        {
            differs = "";
            // (not Archive: a copy is a new file to a backup, and gets it as from Windows' own copy)
            const FileAttributes kept = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
            var here = Directory.EnumerateFileSystemEntries(Long(a), "*", SearchOption.AllDirectories).Select(p => p.Substring(Long(a).Length)).ToList();
            var there = new HashSet<string>(Directory.EnumerateFileSystemEntries(Long(b), "*", SearchOption.AllDirectories).Select(p => p.Substring(Long(b).Length)),
                StringComparer.OrdinalIgnoreCase);
            if (here.Count != there.Count) { differs = here.Count + " entries against " + there.Count; return false; }
            foreach (string name in here)
            {
                string x = Long(a) + name, y = Long(b) + name;
                if (!there.Contains(name)) { differs = "missing " + name; return false; }
                if (Directory.Exists(x)) { if (!Directory.Exists(y)) { differs = "no folder " + name; return false; } continue; }
                var fx = new FileInfo(x);
                var fy = new FileInfo(y);
                if (!fy.Exists || fx.Length != fy.Length || !OrganizeRun.SameContents(x, y, CancellationToken.None)) { differs = "data of " + name; return false; }
                if (fx.LastWriteTimeUtc != fy.LastWriteTimeUtc || fx.CreationTimeUtc != fy.CreationTimeUtc) { differs = "dates of " + name; return false; }
                if ((fx.Attributes & kept) != (fy.Attributes & kept)) { differs = "attributes of " + name; return false; }
            }
            return true;
        }
    }
}
