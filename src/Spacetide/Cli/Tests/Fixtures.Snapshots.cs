using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    static partial class Fixtures
    {
        /// <summary>
        /// Growth history: the comparison points at the folder that grew; chains of keyframes and deltas read back exactly,
        /// through deletes, retention, old-format files, concurrent saves and damage.  Everything is written to a scratch
        /// data folder, never the user's history.
        /// </summary>
        static void SnapshotFixture(StringBuilder sb, string dir)
        {
            sb.AppendLine("-- snapshots / growth --");
            string oldData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            int oldKeep = Snapshots.KeepDays;
            bool oldThin = Snapshots.ThinOut;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(dir, "appdata"));
            Snapshots.KeepDays = 0;
            Snapshots.ThinOut = false;
            Snapshots.ClearCaches();
            try
            {
                GrowthFixture(sb, Path.Combine(dir, "tree"));
                HistoryChainFixture(sb);
                HistoryRetentionFixture(sb);
                HistoryOldFormatFixture(sb);
                HistoryConcurrencyFixture(sb);
                HistoryDamageFixture(sb);
                CompareScansFixture(sb);
                CompareSavedFilesFixture(sb);
                ScanSetFixtures.Run(sb, Path.Combine(dir, "sets"), (ok, what) => Check(sb, ok, what));
                CacheBlocksFixture(sb, Path.Combine(dir, "cache-blocks"));
                SharedNamesFixture(sb, Path.Combine(dir, "shared-names"));
                NameStoreFixtures.Run(sb, Path.Combine(dir, "name-store"), (ok, what) => Check(sb, ok, what));
                var rnd = new Random(2);
                for (int k = 0; k < 3; k++) Snapshots.Save(Scan(@"T:\Last" + k, new DateTime(2026, 7, 1), MakeTree(@"T:\Last" + k, rnd, 50)));
                var drives = Snapshots.Drives();
                long total = Snapshots.TotalBytes(out int count);
                Check(sb, drives.Count == 3 && count == 3 && drives.All(d => d.Count == 1 && d.Bytes > 0) && total >= drives.Sum(d => d.Bytes),
                    $"Drives() and TotalBytes agree ({drives.Count} roots, {count} scans, {total:N0} B; deleted histories leave no folder behind)");
                Snapshots.DeleteAll();
                Snapshots.TotalBytes(out count);
                Check(sb, count == 0 && Snapshots.Drives().Count == 0 && !Directory.EnumerateFileSystemEntries(Path.Combine(dir, "appdata", "snapshots")).Any(), "DeleteAll leaves nothing");
            }
            finally
            {
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", oldData);
                Snapshots.KeepDays = oldKeep;
                Snapshots.ThinOut = oldThin;
                Snapshots.ClearCaches();
            }

            // The thinning rules: hourly for a day, daily for a month, weekly after that, nothing past the limit.
            var now = new DateTime(2026, 6, 15, 12, 0, 0);
            var all = new List<KeyValuePair<string, DateTime>>();
            for (int minutes = 0; minutes < 600 * 24 * 60; minutes += minutes < 2 * 24 * 60 ? 10 : 6 * 60) // every 10 minutes for two days, then four a day for 600 days
                all.Add(new KeyValuePair<string, DateTime>("s" + minutes, now.AddMinutes(-minutes)));
            var drop = new HashSet<string>(Snapshots.ToDelete(all, now, 365));
            var kept = all.Where(k => !drop.Contains(k.Key)).ToList();
            int lastDay = kept.Count(k => (now - k.Value).TotalDays < 1), lastMonth = kept.Count(k => (now - k.Value).TotalDays >= 1 && (now - k.Value).TotalDays < 31);
            int older = kept.Count(k => (now - k.Value).TotalDays >= 31);
            Check(sb, kept[0].Key == "s0" && lastDay >= 23 && lastDay <= 25 && lastMonth >= 29 && lastMonth <= 31 && older >= 46 && older <= 53 &&
                      kept.All(k => (now - k.Value).TotalDays <= 365),
                $"thinning rule: {all.Count:N0} snapshots become {kept.Count} ({lastDay} for the last day, {lastMonth} for the last month, {older} weekly, none older than a year)");
            Check(sb, Snapshots.ToDelete(all, now, 0).Count < drop.Count, "with no age limit the weekly snapshots are kept for good");
            Check(sb, Snapshots.ToDelete(all, now, 0, thinOut: false).Count == 0, "without thinning and age limit nothing is deleted");
        }

        static void CacheBlocksFixture(StringBuilder sb, string target)
        {
            var builder = new TreeBuilder(513, 4096, false);
            int root = builder.AddNode(-1, "root", NodeFlags.Directory);
            builder.Modified[root] = DateTime.UtcNow.ToFileTimeUtc();
            for (int i = 0; i < 512; i++) builder.AddNode(root, "file" + i, NodeFlags.None);
            var tree = FileTree.Build(builder, root, target);
            ScanCache.Save(tree);
            string file = ScanCache.Find(target).File;
            tree = ScanCache.Load(file, 30);

            // This timestamp falls between the samples in an otherwise unchanged block.
            tree.Modified[13] = tree.Modified[root] - 1;
            ScanCache.Save(tree);
            var reopened = ScanCache.Load(file, 30);
            Check(sb, reopened.Modified.ToManagedArray().SequenceEqual(tree.Modified.ToManagedArray()), "a timestamp change between cache block samples survives a save");

            // Invalidate the compressed payloads after loading, keeping all block offsets and lengths in range.
            var damaged = Enumerable.Repeat((byte)7, checked((int)new FileInfo(file).Length)).ToArray();
            File.WriteAllBytes(file, damaged);
            ScanCache.Save(tree);
            reopened = ScanCache.Load(file, 30);
            Check(sb, reopened.Modified.ToManagedArray().SequenceEqual(tree.Modified.ToManagedArray()) && reopened.Names.ToManagedArray().SequenceEqual(tree.Names.ToManagedArray()) &&
                  reopened.ChildList.ToManagedArray().SequenceEqual(tree.ChildList.ToManagedArray()), "a damaged previous cache is rebuilt from the in-memory scan");

            int first = reopened.ChildStart[root];
            reopened.ChildList[first + 1] = reopened.ChildList[first];
            ScanCache.Save(reopened);
            bool rejected = false;
            try { ScanCache.Load(file, 30); } catch (InvalidDataException) { rejected = true; }
            Check(sb, rejected, "a saved scan with a repeated child is rejected");

            builder = new TreeBuilder(1, 8, false);
            root = builder.AddNode(-1, "file", NodeFlags.None);
            builder.Modified[root] = DateTime.UtcNow.ToFileTimeUtc();
            builder.Alloc[root] = 4096;
            ScanCache.Save(FileTree.Build(builder, root, target));
            tree = ScanCache.Load(file, 30);
            Check(sb, tree.Recent[root] == 4096, "a recent file at the root keeps its allocated size on reopen");

            // Two identical full blocks and a near-match with the same samples, followed by a short block.  A save
            // keeps only letters that are some entry's name, so 100 entries' names cover them all, end to end; their
            // ends do not fall on the block edges, so the copies are not the same names.
            const int charsPerBlock = 2 << 20;   // one byte a letter
            builder = new TreeBuilder(100, 1024, false);
            root = builder.AddNode(-1, "root", NodeFlags.Directory);
            for (int i = 1; i < 100; i++) builder.AddNode(root, "file" + i, NodeFlags.None);
            tree = FileTree.Build(builder, root, target);
            tree.Names = NativeArray<byte>.Allocate(3 * charsPerBlock + 37, preferFileBacked: false);
            int span = tree.Names.Length / 100;   // a name is at most 65,535 letters
            for (int i = 0; i < 100; i++)
            {
                tree.NameStart[i] = i * span;
                tree.NameLen[i] = (ushort)(i < 99 ? span : tree.Names.Length - 99 * span);
            }
            var random = new Random(1729);
            for (int i = 0; i < charsPerBlock; i++) tree.Names[i] = (byte)random.Next(256);
            tree.Names.CopyTo(0, tree.Names, charsPerBlock, charsPerBlock);
            tree.Names.CopyTo(0, tree.Names, 2 * charsPerBlock, charsPerBlock);
            tree.Names[2 * charsPerBlock + 531]++;
            ScanCache.Save(tree);
            reopened = ScanCache.Load(file, 30);
            Check(sb, reopened.Names.ToManagedArray().SequenceEqual(tree.Names.ToManagedArray()), "identical, nearly identical and partial cache blocks reopen byte for byte");
            tree.Names[charsPerBlock + 733]++;
            ScanCache.Save(tree);
            Check(sb, ScanCache.Load(file, 30).Names.ToManagedArray().SequenceEqual(tree.Names.ToManagedArray()), "editing one of two identical cache blocks preserves both");
        }

        /// <summary>A saved scan writes each different name once (ScanCache.ShareNames): every entry reopens with its own
        /// name, the repeats point at the first, and further names (a Fast scan's hard links) find theirs.</summary>
        static void SharedNamesFixture(StringBuilder sb, string target)
        {
            // Few entries (one thread) and many (all of them, in groups), names from a small set of words with
            // repeats, an empty name, one name that is the start of another, and letters Windows allows in names.
            foreach (int count in new[] { 9, 200_000 })
            {
                var words = new[] { "index.js", "package.json", "LICENSE", "README.md", "", "a", "ab", "abc", "été", "日本", "😀.png" };
                var random = new Random(count);
                var builder = new TreeBuilder(count, 16, false);
                int root = builder.AddNode(-1, "root", NodeFlags.Directory);
                var folders = new List<int> { root };
                var expected = new List<string> { "root" };
                for (int i = 1; i < count; i++)
                {
                    string name = random.Next(5) == 0 ? "unique" + i : words[random.Next(words.Length)];
                    bool folder = random.Next(10) == 0;
                    int id = builder.AddNode(folders[random.Next(folders.Count)], name, folder ? NodeFlags.Directory : NodeFlags.None);
                    if (folder) folders.Add(id);
                    expected.Add(name);
                }
                var tree = FileTree.Build(builder, root, target + count);
                // one byte a letter, each different name once; a name with a letter beyond U+00FF is kept apart, whole
                long letters = expected.Where(s => Letters.Narrow(s)).Distinct(StringComparer.Ordinal).Sum(s => (long)s.Length);
                long wideLetters = expected.Where(s => !Letters.Narrow(s)).Sum(s => (long)s.Length);
                ScanCache.Save(tree);
                string file = ScanCache.Find(target + count).File;
                var reopened = ScanCache.Load(file, 30);
                if (count == 200_000)
                {
                    FileTree streamed;
                    ScanCache.StreamForTests = true;
                    try { streamed = ScanCache.Load(file, 30); }
                    finally { ScanCache.StreamForTests = false; }
                    Check(sb, streamed.Count == reopened.Count && Enumerable.Range(0, count).All(i =>
                        streamed.Parent[i] == reopened.Parent[i] && streamed.GetName(i) == expected[i] &&
                        streamed.ChildCount[i] == reopened.ChildCount[i]), "the buffered cache reader matches the mapped scan");

                    string truncated = file + ".partial";
                    bool rejected = false;
                    try
                    {
                        File.Copy(file, truncated);
                        using (var cut = File.OpenWrite(truncated)) cut.SetLength(cut.Length / 2);
                        try { ScanCache.Load(truncated, 30); }
                        catch (Exception e) when (e is EndOfStreamException || e is InvalidDataException) { rejected = true; }
                    }
                    finally { File.Delete(truncated); }
                    Check(sb, rejected, "a saved scan cut short inside a compressed block is rejected");
                }
                bool same = reopened.Count == tree.Count;
                for (int i = 0; same && i < tree.Count; i++) same = reopened.GetName(i) == expected[i];
                var firstAt = new Dictionary<string, int>(StringComparer.Ordinal);
                bool pointed = true, inOrder = true;
                int lastNew = -1;
                for (int i = 0; i < reopened.Count; i++)
                {
                    if (!Letters.Narrow(expected[i]))
                    {
                        pointed &= reopened.NameStart[i] < 0;
                        continue;
                    }
                    if (firstAt.TryGetValue(expected[i], out int at)) pointed &= reopened.NameStart[i] == at;
                    else
                    {
                        firstAt[expected[i]] = reopened.NameStart[i];
                        inOrder &= reopened.NameStart[i] > lastNew || expected[i].Length == 0;
                        if (expected[i].Length > 0) lastNew = reopened.NameStart[i];
                    }
                }
                Check(sb, same && pointed && inOrder && reopened.Names.Length == letters && reopened.WideNames.Length == wideLetters,
                    $"a saved scan of {count:N0} entries writes each name once: {reopened.Names.Length:N0} letters for {tree.Names.Length:N0} " +
                    $"(and {reopened.WideNames.Length:N0} of names beyond Latin-1), every entry reopens with its own name");
            }

            // Further names in the same letters: a hard link with the name of an entry, and one no entry has.
            // A name beyond Latin-1, of an entry and of a further name, is copied whole to the two-byte letters.
            var names = System.Text.Encoding.ASCII.GetBytes("LICENSElink.txtindex.jsLICENSE");
            var wide = "日本😀".ToCharArray();
            var starts = new[] { 0, 15, 23, ~0 };
            var lengths = CompactLengths.From(new ushort[] { 7, 8, 7, 2 }, 4);
            var shared = ScanCache.ShareNames(names, wide, starts, lengths, 4, new[] { 7, 23, ~2 }, new ushort[] { 8, 7, 2 }, out int[] newStarts, out char[] sharedWide);
            string At(int i, int len) => Letters.Text(shared, sharedWide, newStarts[i], len);
            string all = Letters.Text(shared, 0, shared.Length);
            Check(sb, all == "LICENSEindex.jslink.txt" && At(0, 7) == "LICENSE" && At(1, 8) == "index.js" && newStarts[2] == newStarts[0] &&
                      At(3, 2) == "日本" && At(4, 8) == "link.txt" && newStarts[5] == newStarts[0] && At(6, 2) == "😀" &&
                      new string(sharedWide) == "日本😀",
                $"further names find their letters among the entries' names, or are added after them ({all}, {new string(sharedWide)})");

            // A damaged saved scan whose name runs past its letters: the save stops instead of reading past their end.
            bool refused = false;
            try { ScanCache.ShareNames(names, wide, new[] { 0, names.Length - 3 }, CompactLengths.From(new ushort[] { 7, 7 }, 2), 2, null, null, out _, out _); }
            catch (AggregateException e) when (e.InnerException is InvalidDataException) { refused = true; }
            catch (InvalidDataException) { refused = true; }
            bool wideRefused = false;
            try { ScanCache.ShareNames(names, wide, new[] { 0, ~2 }, CompactLengths.From(new ushort[] { 7, 3 }, 2), 2, null, null, out _, out _); }
            catch (AggregateException e) when (e.InnerException is InvalidDataException) { wideRefused = true; }
            catch (InvalidDataException) { wideRefused = true; }
            Check(sb, refused && wideRefused, "a name that runs past the scan's letters stops the save instead of being read past their end");
        }

        /// <summary>After adding data to one sub folder, the comparison must point at that folder, not its parents.</summary>
        static void GrowthFixture(StringBuilder sb, string dir)
        {
            Write(Path.Combine(dir, @"a\a.bin"), 1_500_000, 0);
            Write(Path.Combine(dir, @"b\b.bin"), 1_500_000, 0);
            var t1 = ScanDir(dir);
            string file = Snapshots.Save(t1);
            Check(sb, File.Exists(file), "snapshot written");
            var listed = Snapshots.List(t1.RootPath);
            Check(sb, listed.Any(s => s.File == file), "snapshot listed for the folder");
            Thread.Sleep(1100); // the snapshot file name has one-second resolution
            Write(Path.Combine(dir, @"a\deep\new.bin"), 3_000_000, 0);
            var t2 = ScanDir(dir);
            var data = Snapshots.Load(file);
            Check(sb, data.ByPath.Count >= 3, $"snapshot loads ({data.ByPath.Count} folders)");
            var changes = Snapshots.Compare(t2, data, 1L << 20);
            string expected = Path.Combine(dir, @"a\deep");
            Check(sb, changes.Count == 1 && string.Equals(changes[0].Path, expected, StringComparison.OrdinalIgnoreCase),
                "growth points at a\\deep only (" + string.Join(", ", changes.Select(c => c.Path.Substring(dir.Length) + " " + c.Delta)) + ")");
            Check(sb, changes.Count == 1 && changes[0].IsNew && changes[0].Delta >= 3_000_000, "the new folder is flagged NEW with its growth");
            string file2 = Snapshots.Save(t2);
            var between = Snapshots.Compare(data, Snapshots.Load(file2), 1L << 20);
            Check(sb, between.Count == 1 && string.Equals(between[0].Path, expected, StringComparison.OrdinalIgnoreCase) && between[0].Node == -1 && between[0].IsNew,
                "scan vs scan: growth points at a\\deep only (" + string.Join(", ", between.Select(c => c.Path.Substring(dir.Length) + " " + c.Delta)) + ")");
            int n = Snapshots.Delete(Snapshots.List(t1.RootPath));
            Check(sb, n == 2 && !File.Exists(file) && !File.Exists(file2) && Snapshots.List(t1.RootPath).Count == 0, "both scans deleted from the history again");
        }

        // ------------------------------------------------------------------ made-up histories

        static readonly string[] OddNames = { "Ünïcödé ✓ 日本語", "lone \uD800 surrogate", "pair \uD83D\uDE00 emoji", "dots. and spaces ", "x" };

        /// <summary>A made-up folder tree under <paramref name="root"/> (every parent present), with odd names and a path over 260 characters.</summary>
        static Dictionary<string, Snapshots.Entry> MakeTree(string root, Random rnd, int n)
        {
            var map = new Dictionary<string, Snapshots.Entry>(StringComparer.OrdinalIgnoreCase) { [root] = RandomEntry(rnd) };
            var paths = new List<string> { root };
            string deep = root;
            for (int i = 0; i < 12; i++)
            {
                deep += "\\level " + i + " with a fairly long folder name";
                map[deep] = RandomEntry(rnd);
                paths.Add(deep);
            }
            for (int i = 0; map.Count < n; i++)
            {
                string parent = paths[rnd.Next(Math.Min(paths.Count, 20 + i / 4))];
                string name = i < OddNames.Length ? OddNames[i] : "f" + i;
                string p = parent + "\\" + name;
                if (map.ContainsKey(p)) continue;
                map[p] = RandomEntry(rnd);
                paths.Add(p);
            }
            return map;
        }

        static Snapshots.Entry RandomEntry(Random rnd)
        {
            long a = 4096L * rnd.Next(256, 2_000_000);
            return new Snapshots.Entry { Alloc = a, Size = a - rnd.Next(0, 4096), Files = rnd.Next(0, 5000) };
        }

        static void Mutate(Dictionary<string, Snapshots.Entry> map, Random rnd, int changes, int adds, int removes, int step)
        {
            var keys = map.Keys.ToList();
            for (int k = 0; k < changes; k++)
            {
                string key = keys[rnd.Next(keys.Count)];
                var e = map[key];
                long a = Math.Max(0, e.Alloc + 4096L * rnd.Next(-100, 300));
                map[key] = new Snapshots.Entry { Alloc = a, Size = Math.Max(0, a - rnd.Next(0, 4096)), Files = Math.Max(0, e.Files + rnd.Next(-5, 20)) };
            }
            for (int k = 0; k < adds; k++) map[keys[rnd.Next(keys.Count)] + "\\added " + step + "-" + k] = RandomEntry(rnd);
            for (int k = 0; k < removes; k++) map.Remove(keys[1 + rnd.Next(keys.Count - 1)]);
        }

        static Snapshots.Data Scan(string root, DateTime taken, Dictionary<string, Snapshots.Entry> map)
        {
            var d = new Snapshots.Data
            {
                Info = new Snapshots.Info { RootPath = root, Taken = taken, UsedBytes = 7L << 40, TotalAlloc = map[root.TrimEnd('\\')].Alloc, Files = map[root.TrimEnd('\\')].Files },
            };
            foreach (var kv in map) d.ByPath.Add(kv.Key, new Snapshots.Entry { Alloc = kv.Value.Alloc, Size = kv.Value.Size, Files = kv.Value.Files });
            return d;
        }

        /// <summary>Every scan of the root loads (with no cached state, and again from the cache) exactly as saved.</summary>
        static bool AllLoad(string root, Dictionary<string, Snapshots.Data> saved, out string problem)
        {
            problem = null;
            var listed = Snapshots.List(root);
            if (listed.Count != saved.Count)
            {
                problem = $"{listed.Count} scans listed, {saved.Count} expected";
                return false;
            }
            foreach (var info in listed)
            {
                if (!saved.TryGetValue(Path.GetFileName(info.File), out var want))
                {
                    problem = "unexpected " + Path.GetFileName(info.File);
                    return false;
                }
                for (int pass = 0; pass < 2; pass++)
                {
                    if (pass == 0) Snapshots.ClearCaches(statesOnly: true);
                    string diff;
                    try { diff = HistoryCheck.Diff(want, Snapshots.Load(info)); }
                    catch (Exception ex) { diff = ex.Message; }
                    if (diff != null)
                    {
                        problem = Path.GetFileName(info.File) + (pass == 0 ? "" : " (cached)") + ": " + diff;
                        return false;
                    }
                }
                if (info.Folders != want.ByPath.Count || info.Bytes != new FileInfo(info.File).Length)
                {
                    problem = Path.GetFileName(info.File) + ": folder count or file size not reported";
                    return false;
                }
            }
            return true;
        }

        static string ChainShape(string root) =>
            string.Join(" ", Snapshots.List(root).AsEnumerable().Reverse().Select(i => (i.IsKeyframe ? "K" : "d") + i.Bytes));

        static string NameOf(DateTime taken) => taken.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".snap";

        /// <summary>A chain of keyframes and deltas, then deleting the first, a delta others build on, a keyframe in the middle, the last, and by age.</summary>
        static void HistoryChainFixture(StringBuilder sb)
        {
            const string R = @"T:\Chain";
            var rnd = new Random(11);
            var map = MakeTree(R, rnd, 3000);
            var t0 = new DateTime(2026, 3, 1, 8, 0, 0);
            var saved = new Dictionary<string, Snapshots.Data>(StringComparer.OrdinalIgnoreCase);
            for (int step = 0; step < 14; step++)
            {
                if (step == 5)
                    foreach (var k in map.Keys.ToList()) map[k] = RandomEntry(rnd); // everything changed: a keyframe
                else if (step == 8)
                {
                    // a folder renamed only in case: the history must keep the new spelling
                    string lower = map.Keys.First(k => k.EndsWith("\\f20"));
                    var e = map[lower];
                    map.Remove(lower);
                    map[lower.Substring(0, lower.Length - 3) + "\\F20"] = e;
                }
                else if (step > 0) Mutate(map, rnd, 60, 10, 10, step);
                var d = Scan(R + "\\", t0.AddHours(step), map);
                saved[Path.GetFileName(Snapshots.Save(d))] = d;
            }
            var list = Snapshots.List(R);
            int keys = list.Count(i => i.IsKeyframe), deltas = list.Count(i => !i.IsKeyframe);
            Check(sb, list.Count == 14 && keys >= 2 && deltas >= 10 && list.Last().IsKeyframe && list.First(i => i.File.EndsWith(NameOf(t0.AddHours(5)))).IsKeyframe,
                $"14 scans saved as {keys} keyframes and {deltas} deltas (the first and the all-changed one are keyframes)");
            Check(sb, AllLoad(R, saved, out string why), "every scan of the chain loads exactly as saved (odd names, long paths, a case-only rename)" + (why == null ? "" : " - " + why));
            Check(sb, list.Where(i => !i.IsKeyframe).All(i => i.Bytes * 4 < list.Last().Bytes), "deltas are a fraction of a keyframe (" + ChainShape(R) + ")");

            void Remove(string what, Func<List<Snapshots.Info>, Snapshots.Info> pick)
            {
                var l = Snapshots.List(R);
                l.Reverse();
                var victim = pick(l);
                if (victim == null)
                {
                    Check(sb, false, "no " + what + " to delete");
                    return;
                }
                int n = Snapshots.Delete(new[] { victim });
                saved.Remove(Path.GetFileName(victim.File));
                bool ok = AllLoad(R, saved, out string problem);
                Check(sb, n == 1 && !File.Exists(victim.File) && ok, $"deleting {what}: the others still load exactly ({ChainShape(R)})" + (problem == null ? "" : " - " + problem));
            }
            Remove("the first scan (a keyframe others build on)", l => l[0]);
            Remove("a delta another delta builds on", l => l.FirstOrDefault(i => !i.IsKeyframe && l.Any(j => !j.IsKeyframe && j.Base == Path.GetFileName(i.File))));
            Remove("a keyframe in the middle", l => l.Skip(1).FirstOrDefault(i => i.IsKeyframe));
            Remove("the last scan", l => l[l.Count - 1]);

            // two neighbouring scans at once, then everything before a date
            var now = Snapshots.List(R);
            now.Reverse();
            var pair = now.Skip(1).Take(2).ToList();
            int two = Snapshots.Delete(pair);
            foreach (var i in pair) saved.Remove(Path.GetFileName(i.File));
            Check(sb, two == 2 && AllLoad(R, saved, out why), $"deleting two neighbouring scans at once: the others still load exactly ({ChainShape(R)})" + (why == null ? "" : " - " + why));
            var cutoff = t0.AddHours(9.5);
            int old = Snapshots.DeleteOlderThan(R, cutoff);
            foreach (var k in saved.Where(kv => kv.Value.Info.Taken < cutoff).Select(kv => kv.Key).ToList()) saved.Remove(k);
            Check(sb, old > 0 && AllLoad(R, saved, out why), $"DeleteOlderThan removed {old}; the rest still load exactly ({ChainShape(R)})" + (why == null ? "" : " - " + why));
            int left = saved.Count;
            Check(sb, Snapshots.DeleteDrive(R) == left && Snapshots.List(R).Count == 0 && !Directory.Exists(Snapshots.DirFor(R)), "DeleteDrive removes the drive's history and its folder");
        }

        /// <summary>Retention: by default everything is kept; KeepDays removes old scans, ThinOut thins them; what is left loads exactly.</summary>
        static void HistoryRetentionFixture(StringBuilder sb)
        {
            var now = new DateTime(2026, 6, 15, 12, 0, 0);
            const string K = @"T:\Keep";
            var rnd = new Random(5);
            var map = MakeTree(K, rnd, 800);
            var saved = new Dictionary<string, Snapshots.Data>(StringComparer.OrdinalIgnoreCase);
            for (int k = 20; k >= 0; k--)
            {
                Mutate(map, rnd, 20, 3, 3, k);
                var d = Scan(K, now.AddDays(-2 * k).AddMinutes(-k), map);
                saved[Path.GetFileName(Snapshots.Save(d))] = d;
            }
            Check(sb, Snapshots.ApplyRetention(K, now) == 0 && Snapshots.List(K).Count == 21, "by default (no age limit, no thinning) every scan is kept");
            var tooOld = saved.Where(kv => (now - kv.Value.Info.Taken).TotalDays > 10).Select(kv => kv.Key).ToList();
            Snapshots.KeepDays = 10;
            int gone = Snapshots.ApplyRetention(K, now);
            Snapshots.KeepDays = 0;
            foreach (var k in tooOld) saved.Remove(k);
            string why = null;
            Check(sb, gone == tooOld.Count && gone > 10 && AllLoad(K, saved, out why),
                $"KeepDays = 10 removed {gone} of 21 scans; the {saved.Count} left load exactly ({ChainShape(K)})" + (why == null ? "" : " - " + why));

            const string T = @"T:\Thin";
            map = MakeTree(T, rnd, 300);
            saved.Clear();
            var newestFirst = new List<KeyValuePair<string, DateTime>>();
            for (int h = 96; h >= 0; h -= 2)
            {
                Mutate(map, rnd, 10, 1, 1, h);
                var d = Scan(T, now.AddHours(-h), map);
                string name = Path.GetFileName(Snapshots.Save(d));
                saved[name] = d;
                newestFirst.Insert(0, new KeyValuePair<string, DateTime>(name, d.Info.Taken));
            }
            var expectGone = Snapshots.ToDelete(newestFirst, now, 0, thinOut: true);
            Snapshots.ThinOut = true;
            int thinned = Snapshots.ApplyRetention(T, now);
            Snapshots.ThinOut = false;
            foreach (var k in expectGone) saved.Remove(k);
            Check(sb, thinned == expectGone.Count && thinned > 10 && AllLoad(T, saved, out why),
                $"ThinOut removed {thinned} of {newestFirst.Count} scans as the rules say; the {saved.Count} left load exactly ({ChainShape(T)})" + (why == null ? "" : " - " + why));
            Snapshots.DeleteDrive(K);
            Snapshots.DeleteDrive(T);

            // what the app does: retention applied by each save (with the real clock)
            const string A = @"T:\Auto";
            map = MakeTree(A, rnd, 400);
            saved.Clear();
            var wall = DateTime.Now;
            Snapshots.KeepDays = 10;
            try
            {
                foreach (var at in new[] { wall.AddDays(-30), wall.AddDays(-20), wall.AddHours(-1), wall })
                {
                    Mutate(map, rnd, 10, 1, 1, at.Day);
                    var d = Scan(A, at, map);
                    saved[Path.GetFileName(Snapshots.Save(d))] = d;
                }
            }
            finally { Snapshots.KeepDays = 0; }
            foreach (var k in saved.Where(kv => (wall - kv.Value.Info.Taken).TotalDays > 10).Select(kv => kv.Key).ToList()) saved.Remove(k);
            Check(sb, saved.Count == 2 && AllLoad(A, saved, out why), $"KeepDays applied by each save: the 2 recent scans are left and load exactly ({ChainShape(A)})" + (why == null ? "" : " - " + why));
            Snapshots.DeleteDrive(A);
        }

        /// <summary>SCSNAP1 files: read as keyframes, a new scan builds on one, deleting it re-encodes the new one.</summary>
        static void HistoryOldFormatFixture(StringBuilder sb)
        {
            const string R = @"T:\Old";
            var rnd = new Random(3);
            var map = MakeTree(R, rnd, 600);
            var t0 = new DateTime(2026, 2, 1, 10, 0, 0);
            var v1 = Scan(R, t0, map);
            string dir = Snapshots.DirFor(R);
            Directory.CreateDirectory(dir);
            string v1File = Path.Combine(dir, NameOf(t0));
            WriteV1(v1File, v1);
            Mutate(map, rnd, 15, 2, 0, 1);
            var v2 = Scan(R, t0.AddDays(1), map);
            string v2File = Snapshots.Save(v2);
            // what the old format holds (it stored names as UTF-8, so the lone surrogate became U+FFFD), and the new scan exactly
            var saved = new Dictionary<string, Snapshots.Data>(StringComparer.OrdinalIgnoreCase)
            {
                [Path.GetFileName(v1File)] = HistoryCheck.ReadV1Reference(v1File),
                [Path.GetFileName(v2File)] = v2,
            };
            var l = Snapshots.List(R);
            Check(sb, l.Count == 2 && !l[0].IsKeyframe && l[0].Base == Path.GetFileName(v1File) && l[1].IsKeyframe,
                "an SCSNAP1 file is listed as a keyframe and the next scan is saved as a delta on it");
            Check(sb, AllLoad(R, saved, out string why), "the old file and the delta on it load exactly" + (why == null ? "" : " - " + why));
            Snapshots.Delete(new[] { l[1] });
            saved.Remove(Path.GetFileName(v1File));
            l = Snapshots.List(R);
            Check(sb, l.Count == 1 && l[0].IsKeyframe && !File.Exists(v1File) && AllLoad(R, saved, out why),
                "deleting the old file re-encodes the scan on it as a keyframe, which still loads exactly" + (why == null ? "" : " - " + why));
            Snapshots.DeleteDrive(R);
        }

        /// <summary>The previous format, written the way the app used to (only for the compatibility test).</summary>
        static void WriteV1(string file, Snapshots.Data d)
        {
            string root = d.Info.RootPath.TrimEnd('\\');
            var paths = d.ByPath.Keys.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal).ToList();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (var fs = File.Create(file))
            using (var z = new System.IO.Compression.DeflateStream(fs, System.IO.Compression.CompressionLevel.Optimal))
            using (var w = new BinaryWriter(z, Encoding.UTF8))
            {
                w.Write("SCSNAP1");
                w.Write(d.Info.RootPath);
                w.Write(d.Info.Taken.ToBinary());
                w.Write(d.Info.UsedBytes);
                w.Write(d.Info.TotalAlloc);
                w.Write(d.Info.Files);
                w.Write(paths.Count);
                foreach (string p in paths)
                {
                    int cut = p.LastIndexOf('\\');
                    bool isRoot = string.Equals(p, root, StringComparison.OrdinalIgnoreCase);
                    w.Write(isRoot ? -1 : index[p.Substring(0, cut)]);
                    w.Write(isRoot ? "" : p.Substring(cut + 1));
                    var e = d.ByPath[p];
                    w.Write(e.Alloc);
                    w.Write(e.Size);
                    w.Write(e.Files);
                    index[p] = index.Count;
                }
            }
        }

        /// <summary>Two threads saving to the same history at once while a third lists and loads: nothing is lost or damaged.</summary>
        static void HistoryConcurrencyFixture(StringBuilder sb)
        {
            const string R = @"T:\Race";
            var t0 = new DateTime(2026, 4, 1, 0, 0, 0);
            var saved = new System.Collections.Concurrent.ConcurrentDictionary<string, Snapshots.Data>(StringComparer.OrdinalIgnoreCase);
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            int done = 0, reads = 0;
            Thread Saver(int seed) => new Thread(() =>
            {
                try
                {
                    var rnd = new Random(seed + 100);
                    var map = MakeTree(R, new Random(1), 2000); // the same start, then different changes
                    for (int k = 0; k < 6; k++)
                    {
                        Mutate(map, rnd, 40, 5, 5, k * 2 + seed);
                        var d = Scan(R, t0.AddHours(k * 2 + seed), map);
                        saved[Path.GetFileName(Snapshots.Save(d))] = d;
                    }
                }
                catch (Exception ex) { errors.Enqueue("save: " + ex.Message); }
            });
            var reader = new Thread(() =>
            {
                while (Volatile.Read(ref done) == 0)
                {
                    try
                    {
                        var l = Snapshots.List(R);
                        if (l.Count > 0)
                        {
                            Snapshots.Load(l[0]);
                            reads++;
                        }
                    }
                    catch (Exception ex) { errors.Enqueue("read: " + ex.Message); }
                }
            });
            var a = Saver(0);
            var b = Saver(1);
            reader.Start();
            a.Start();
            b.Start();
            a.Join();
            b.Join();
            Volatile.Write(ref done, 1);
            reader.Join();
            bool ok = AllLoad(R, new Dictionary<string, Snapshots.Data>(saved, StringComparer.OrdinalIgnoreCase), out string why);
            Check(sb, errors.IsEmpty && saved.Count == 12 && ok,
                $"two threads saving 12 scans at once (and {reads} reads meanwhile): all load exactly ({ChainShape(R)})" +
                (errors.IsEmpty ? "" : " - " + errors.First()) + (why == null ? "" : " - " + why));
            Snapshots.DeleteDrive(R);
        }

        /// <summary>A damaged file is reported, never read as wrong numbers.</summary>
        static void HistoryDamageFixture(StringBuilder sb)
        {
            const string R = @"T:\Damage";
            var rnd = new Random(9);
            var map = MakeTree(R, rnd, 1500);
            var t0 = new DateTime(2026, 5, 1, 0, 0, 0);
            for (int k = 0; k < 3; k++)
            {
                if (k > 0) Mutate(map, rnd, 30, 3, 3, k);
                Snapshots.Save(Scan(R, t0.AddHours(k), map));
            }
            var l = Snapshots.List(R);
            var key = l.Last();
            byte[] bytes = File.ReadAllBytes(key.File);
            for (int i = bytes.Length / 2; i < bytes.Length / 2 + 16; i++) bytes[i] ^= 0x5A;
            File.WriteAllBytes(key.File, bytes);
            Snapshots.ClearCaches(statesOnly: true);
            int failed = 0;
            foreach (var i in l)
            {
                try { Snapshots.Load(i); }
                catch (InvalidDataException) { failed++; }
            }
            Check(sb, l.Count == 3 && !l[0].IsKeyframe && failed == 3, $"a damaged keyframe is reported for it and the {l.Count - 1} deltas on it ({failed} of {l.Count} refused)");
            Snapshots.DeleteDrive(R);
        }

        static void CompareSavedFilesFixture(StringBuilder sb)
        {
            const string root = @"T:\SavedComparison";
            const long mb = 1L << 20;
            var taken = new DateTime(2026, 5, 1);
            string dir = Snapshots.DirFor(root);
            Directory.CreateDirectory(dir);
            var legacy = new Snapshots.Data { Info = new Snapshots.Info { RootPath = root, Taken = taken } };
            legacy.ByPath[root] = new Snapshots.Entry { Alloc = 8 * mb };
            legacy.ByPath[root + @"\case"] = new Snapshots.Entry { Alloc = 5 * mb };
            string oldFile = Path.Combine(dir, NameOf(taken));
            WriteV1(oldFile, legacy);

            string SavePoint(int step)
            {
                var b = new TreeBuilder(32, 256, false);
                int top = b.AddNode(-1, root, NodeFlags.Directory);
                // A case-sensitive directory can have two siblings that compare as one Growth path.
                foreach (string name in new[] { "Case", "case", step == 1 ? "old" : "new", "match" })
                {
                    int folder = b.AddNode(top, name, NodeFlags.Directory);
                    int file = b.AddNode(folder, "file", NodeFlags.None);
                    b.Alloc[file] = b.Size[file] = (name == "Case" ? 40 : name == "case" ? 8 + step : 4 + step) * mb;
                }
                var tree = FileTree.Build(b, top, root);
                tree.ScannedAt = taken.AddHours(step);
                return Snapshots.Save(tree);
            }

            string[] files = { oldFile, SavePoint(1), SavePoint(2) };
            bool exact = true;
            foreach (string from in files)
                foreach (string to in files)
                    foreach (long min in new[] { 0L, mb, 5 * mb })
                    {
                        var a = Snapshots.Load(from);
                        var b = Snapshots.Load(to);
                        var want = Snapshots.Compare(a, b, min);
                        var got = Snapshots.CompareSaved(from, to, min, out var earlier, out var later);
                        exact &= earlier.File == a.Info.File && earlier.TotalAlloc == a.Info.TotalAlloc &&
                            later.File == b.Info.File && later.UsedBytes == b.Info.UsedBytes && earlier.Taken == a.Info.Taken &&
                            later.Taken == b.Info.Taken && want.Select(c => (c.Path, c.Node, c.Then, c.Now))
                                .SequenceEqual(got.Select(c => (c.Path, c.Node, c.Then, c.Now)));
                    }
            Check(sb, exact, "saved-file comparisons match the ordered rows and scan dates in both directions across legacy and current histories");
            Snapshots.ClearCaches();
            string missing = Path.Combine(dir, "20990101-010101.snap");
            bool BeforeOrAfterMissing(string from, string to)
            {
                try { Snapshots.CompareSaved(from, to, mb, out _, out _); return false; }
                catch (InvalidDataException) { return true; }
            }
            Check(sb, BeforeOrAfterMissing(missing, files[1]) && BeforeOrAfterMissing(files[1], missing),
                "a missing file at either end of a saved comparison is reported");
            Snapshots.DeleteDrive(root);
        }

        /// <summary>Scan against scan: the folder that grew is reported, not its parents; a vanished folder shows as gone.</summary>
        static void CompareScansFixture(StringBuilder sb)
        {
            const long MB = 1L << 20;
            Snapshots.Data D(params (string p, long mb)[] e)
            {
                var d = new Snapshots.Data { Info = new Snapshots.Info { RootPath = @"T:\" } };
                foreach (var (p, mb) in e) d.ByPath[p] = new Snapshots.Entry { Alloc = mb * MB, Size = mb * MB };
                return d;
            }
            var then = D(("T:", 200), (@"T:\a", 100), (@"T:\a\deep", 10), (@"T:\b", 60), (@"T:\b\old", 50));
            var now = D(("T:", 450), (@"T:\a", 400), (@"T:\a\deep", 310), (@"T:\b", 10));
            var c = Snapshots.Compare(then, now, 32 * MB);
            Check(sb, c.Count == 2 && c[0].Path == @"T:\a\deep" && c[0].Delta == 300 * MB && c[0].Node == -1 && c[1].Path == @"T:\b\old" && c[1].IsGone,
                "scan vs scan: growth at T:\\a\\deep, T:\\b\\old gone; parents explained (" + string.Join(", ", c.Select(x => x.Path + " " + x.Delta / MB)) + ")");

            const string R = @"T:\CompareChanges";
            string first = R + @"\first", second = R + @"\second";
            var prior = D((first, 50), (second, 20));
            prior.Info.RootPath = R;
            prior.Info.Taken = new DateTime(2026, 4, 3);
            prior = Snapshots.Load(Snapshots.Save(prior));
            prior.ByPath[second] = prior.ByPath[first]; // both public keys now share one loaded entry
            var newer = D((second.ToUpperInvariant(), 62), (first, 62));
            c = Snapshots.Compare(prior, newer, 12 * MB);
            Check(sb, c.Count == 2 && c[0].Path == second.ToUpperInvariant() && c[1].Path == first &&
                  c.All(x => x.Then == 50 * MB && x.Delta == 12 * MB),
                "shared saved entries keep both paths, their current case, and the order of equal changes");
            Snapshots.DeleteDrive(R);

            var empty = new Snapshots.Data();
            var threshold = D((R, 10), (first, 8));
            Check(sb, Snapshots.Compare(empty, threshold, 10 * MB).Count == 0 &&
                      Snapshots.Compare(threshold, empty, 10 * MB).Count == 0,
                "a child at exactly 80% explains growth and shrinkage even below the reporting minimum");
            threshold.ByPath[first].Alloc--;
            c = Snapshots.Compare(empty, threshold, 10 * MB);
            Check(sb, c.Count == 1 && c[0].Path == R && c[0].Delta == 10 * MB,
                "a child one byte below 80% leaves its parent reportable at the exact minimum");
        }
    }
}
