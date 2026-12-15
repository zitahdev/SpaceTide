using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI;

namespace Spacetide.Cli
{
    /// <summary>
    /// Scans of several folders at once: one tree with the folders below an invisible top, paths that go both ways,
    /// a saved copy that opens again, and a growth history that never mixes different sets of folders.
    /// Runs inside the snapshot tests (their scratch data folder).
    /// </summary>
    static class ScanSetFixtures
    {
        static void Write(string path, int bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[bytes]);
        }

        static FileTree Scan(string target) =>
            ScanEngine.Scan(new ScanOptions { Path = target, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);

        static void CopyAcrossSlices(Action<bool, string> check)
        {
            // The last folders in this width land on opposite sides of a parallel copy boundary.
            const int width = 65537;
            var builder = new TreeBuilder(2 * width + 1, width * 16, false);
            int root = builder.AddNode(-1, @"X:\", NodeFlags.Directory);
            for (int i = 0; i < width; i++)
            {
                int folder = builder.AddNode(root, "d" + i, NodeFlags.Directory);
                int file = builder.AddNode(folder, "f" + i, NodeFlags.None);
                builder.Alloc[file] = width - i;
            }
            var source = FileTree.Build(builder, root, @"X:\");
            var copy = FileTree.FolderFromScan(source, root, @"X:\selected");
            bool same = copy.Files[copy.Root] == width && copy.Dirs[copy.Root] == width;
            for (int i = 0; i < width && same; i++)
            {
                int folder = copy.ChildList[copy.ChildStart[copy.Root] + i];
                int file = copy.ChildList[copy.ChildStart[folder]];
                same = copy.Parent[folder] == copy.Root && copy.Parent[file] == folder && copy.ChildCount[folder] == 1 &&
                    copy.NameEquals(folder, "d" + i) && copy.NameEquals(file, "f" + i) && copy.Alloc[file] == width - i;
            }
            check(same, "copying a wide tree keeps every folder's name, child, parent and size across worker slices");

            // The next worker starts exactly at the end of the root's children. Only the
            // last nonempty folder in the queue has another generation to copy.
            var flat = new TreeBuilder(65540, 1 << 20, false);
            int top = flat.AddNode(-1, @"X:\", NodeFlags.Directory);
            int sub = flat.AddNode(top, "sub", NodeFlags.Directory);
            flat.AddNode(top, "empty", NodeFlags.Directory);
            for (int i = 0; i < 65533; i++) flat.AddNode(top, "f" + i, NodeFlags.None);
            int leaf = flat.AddNode(sub, "界.txt", NodeFlags.None);
            flat.Alloc[leaf] = 8192;
            var edge = FileTree.FolderFromScan(FileTree.Build(flat, top, @"X:\"), top, @"X:\selected");
            int last = edge.FindByPath(@"X:\selected\sub\界.txt");
            check(edge.Count == 65537 && last == 65536 && edge.Alloc[last] == 8192 &&
                edge.Files[edge.Root] == 65534 && edge.Dirs[edge.Root] == 2 && edge.NameEquals(edge.Parent[last], "sub"),
                "a copy slice starting at the next folder skips empty siblings and preserves a wide name");
        }

        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            CopyAcrossSlices(check);
            string longName = new string('界', 5000);
            var paths = new FileTree
            {
                Root = 0, RootPath = "Selection", Parts = new[] { @"C:\" },
                Parent = NativeArray<int>.FromManaged(new[] { -1, 0, 1, 2, 3 }, false),
                Names = NativeArray<byte>.FromManaged(System.Text.Encoding.ASCII.GetBytes(@"C:\"), false),
                WideNames = NativeArray<char>.FromManaged(longName.ToCharArray(), false),
                NameStart = NativeArray<int>.FromManaged(new[] { 0, 0, 3, ~0, 3 }, false), NameLen = CompactLengths.From(new ushort[] { 0, 3, 0, (ushort)longName.Length, 0 }, 5)
            };
            check(paths.GetPath(4) == @"C:\" + longName + @"\" && paths.GetPath(1) == @"C:\",
                "long and empty path components preserve separators across a multi-location root");
            sb.AppendLine("-- several folders scanned together --");
            string a = Path.Combine(dir, "Alpha"), b = Path.Combine(dir, "Beta"), c = Path.Combine(dir, "Gamma");
            Write(Path.Combine(a, @"one\x.bin"), 1_200_000);
            Write(Path.Combine(a, @"two\y.bin"), 2_400_000);
            Write(Path.Combine(a, "loose.bin"), 5_000);
            Write(Path.Combine(b, @"one\z.bin"), 1_300_000);      // a folder of the same name as one in Alpha
            Write(Path.Combine(b, @"deep\er\w.bin"), 1_100_000);
            Write(Path.Combine(c, "c.bin"), 1_500_000);

            // ---- what a set is
            string ab = ScanSet.Canonical(new[] { b + "\\", a.ToUpperInvariant(), a, Path.Combine(a, "one") });
            check(ScanSet.IsSet(ab) && ScanSet.Parts(ab).Length == 2 && string.Equals(ab, ScanSet.Canonical(new[] { a, b }), StringComparison.OrdinalIgnoreCase) &&
                  ScanSet.FileKey(ab) == ScanSet.FileKey(ScanSet.Canonical(new[] { b, a })),
                "a set is the same whatever the order, case and trailing \\, and a folder inside another one is dropped");
            check(ScanSet.Canonical(new[] { a, Path.Combine(a, "two") }) == a, "a folder with one inside it is just that folder (a plain scan, not a set)");
            check(ScanSet.Canonical(@"T:\Media-old|T:\media\Photos\Trip|T:\Media|T:\MEDIA|U:\One|U:\|\\server\share\pics|\\server\share") ==
                  @"T:\Media|T:\Media-old|U:\|\\server\share", "only actual ancestors absorb paths, including drive roots and network shares");
            var siblings = Enumerable.Range(0, 1500).Select(i => $@"T:\Samples\Folder {i:D4}").ToArray();
            check(ScanSet.Canonical(siblings.Reverse().Concat(siblings.Select(p => p + @"\Sub"))) == string.Join("|", siblings),
                "a large selection keeps every sibling once and drops only its children");
            check(ScanSet.ParsePaths("\"T:\\A;B\"; T:\\C\r\n\"U:\\D E\"").SequenceEqual(new[] { @"T:\A;B", @"T:\C", @"U:\D E" }),
                "pasting quoted paths keeps semicolons inside a name");
            check(ScanSet.Label(@"C:\|D:\") == "C: and D:" && ScanSet.Label(@"C:\|D:\|E:\|F:\") == "4 drives" && ScanSet.Label(@"C:\|D:\Work\src|E:\src") == @"C:, D:\Work\src and E:\src",
                $"names of sets ({ScanSet.Label(@"C:\|D:\Work\src|E:\src")})");

            // ---- one tree of both
            var ta = Scan(a);
            var tb = Scan(b);
            var t = Scan(ab);
            check(t.IsSet && t.Parts.Length == 2 && t.MissingParts.Length == 0 && t.Target == ab, $"a scan of the set is one tree of {t.Parts.Length} folders");
            check(t.Files[t.Root] == ta.Files[ta.Root] + tb.Files[tb.Root] && t.Alloc[t.Root] == ta.Alloc[ta.Root] + tb.Alloc[tb.Root] &&
                  t.Dirs[t.Root] == ta.Dirs[ta.Root] + tb.Dirs[tb.Root] + 2,
                $"its totals are the two folders' totals ({t.Files[t.Root]} files, {t.Alloc[t.Root]:N0} B)");
            string structure = t.CheckStructure();
            check(structure == "", "its child lists and traversal are sound" + (structure == "" ? "" : " (" + structure + ")"));
            var reverse = FileTree.Combine(new List<(FileTree Tree, int Node, string Path)> { (tb, tb.Root, b), (ta, ta.Root, a) }, ab, t.Metric, 30);
            check(reverse.Children(reverse.Root).First() == reverse.FindByPath(a) && reverse.CheckStructure() == "",
                "the larger part is shown first even when its entry comes second in the traversal");
            int bad = 0, nodes = 0;
            for (int i = 0; i < t.Count; i++)
            {
                if (i == t.Root || !t.Has(i, NodeFlags.Exists)) continue;
                nodes++;
                if (t.FindByPath(t.GetPath(i)) != i) bad++;
            }
            check(bad == 0 && nodes == t.Count - 1, $"every entry's path leads back to it ({nodes} entries, {bad} wrong)");
            int one = t.FindByPath(Path.Combine(b, "one"));
            check(one >= 0 && t.GetPath(one).Equals(Path.Combine(b, "one"), StringComparison.OrdinalIgnoreCase) && t.Parent[t.Parent[one]] == t.Root,
                "a folder name both folders have is found in the right one");
            check(t.FindByPath(dir) < 0 && t.FindByPath(Path.Combine(dir, "Alphabet")) < 0, "paths outside the set are not in it");

            // what a Fast scan gives: one tree of the whole drive, the set's folders inside it
            var whole = Scan(dir);
            var fromWhole = FileTree.Combine(new List<(FileTree Tree, int Node, string Path)> { (whole, whole.FindByPath(a), a), (whole, whole.FindByPath(b), b) }, ab, t.Metric, 30);
            check(fromWhole.CheckStructure() == "" && fromWhole.Count == t.Count && fromWhole.Alloc[fromWhole.Root] == t.Alloc[t.Root] &&
                  fromWhole.Files[fromWhole.Root] == t.Files[t.Root] && fromWhole.FindByPath(Path.Combine(b, @"deep\er")) >= 0 && fromWhole.FindByPath(c) < 0,
                "the same folders taken out of one larger scan make the same tree (and nothing else of it)");

            // ---- the saved copy
            ScanCache.Save(t);
            var info = ScanCache.Find(ab);
            var back = info == null ? null : ScanCache.Load(info.File, 30);
            check(t.DriveTimes?.Length == 1 && t.DriveTimes[0].Drive == VolumeInfo.GetVolumeRoot(a) &&
                  t.DriveTimes[0].Elapsed > TimeSpan.Zero && t.DriveTimes[0].Elapsed <= t.Elapsed &&
                  back?.DriveTimes != null && back.DriveTimes.SequenceEqual(t.DriveTimes),
                "two folders on one drive share one elapsed time, preserved exactly when reopened");
            check(info != null && info.IsSet && back != null && back.IsSet && back.Target == ab && back.Parts.SequenceEqual(t.Parts) &&
                  back.Count == t.Count && back.FindByPath(Path.Combine(b, @"deep\er")) == t.FindByPath(Path.Combine(b, @"deep\er")),
                "the set is saved and opens again as the same set");
            int drive = t.FindByPath(a);
            t.DriveSpace = new Dictionary<int, (long, long)> { [drive] = (100L << 30, 60L << 30) };
            t.DriveTimes = null; // the earlier cache ended after the drive capacities
            ScanCache.Save(t);
            var withSpace = ScanCache.Load(info.File, 30);
            check(withSpace.DriveTimes == null, "an older scan opens without inventing per-drive times");
            check(withSpace.Capacity(drive) == (100L << 30, 60L << 30) && withSpace.Capacity(t.Root).Total == 0 &&
                  back.Capacity(drive).Total == 0 && withSpace.Alloc[t.Root] == back.Alloc[t.Root],
                "a saved treemap retains each drive's free space without changing file totals; older scans still open");

            // ten long folders: names of files and folders for it must stay short
            var many = new List<string>();
            for (int k = 0; k < 10; k++)
            {
                string f = Path.Combine(dir, "many", $"a folder with a fairly long name number {k:00}", "and another level below it");
                Write(Path.Combine(f, "f.bin"), 1_100_000);
                many.Add(f);
            }
            string ten = ScanSet.Canonical(many);
            var tt = Scan(ten);
            ScanCache.Save(tt);
            var tenInfo = ScanCache.Find(ten);
            string tenSnap = Snapshots.Save(tt);
            check(ten.Length > 600 && tt.Parts.Length == 10 && tenInfo != null && ScanCache.Load(tenInfo.File, 30).Parts.Length == 10 &&
                  tenSnap != null && Snapshots.List(ten).Count == 1,
                $"a set of ten long folders ({ten.Length} characters) is saved, opens again and has its history");

            // ---- the history: only exactly the same folders are compared
            var t0 = new DateTime(2026, 3, 1, 9, 0, 0);
            t.ScannedAt = t0;
            Snapshots.Save(t);
            ta.ScannedAt = t0.AddMinutes(1);
            Snapshots.Save(ta);
            string ac = ScanSet.Canonical(new[] { a, c });
            var tac = Scan(ac);
            tac.ScannedAt = t0.AddMinutes(2);
            Snapshots.Save(tac);
            Write(Path.Combine(b, @"deep\er\new\grew.bin"), 3_000_000);
            var t2 = Scan(ab);
            t2.ScannedAt = t0.AddMinutes(3);
            Snapshots.Save(t2);
            int setAB = Snapshots.List(ab).Count, setAC = Snapshots.List(ac).Count, alone = Snapshots.List(a).Count, beta = Snapshots.List(b).Count;
            check(setAB == 2 && setAC == 1, $"each set has a history of its own ({setAB} scans of the one, {setAC} of the other)");
            check(alone == 4 && beta == 2, $"each folder keeps its own history too, from the sets it is in and its own scans ({alone} of Alpha, {beta} of Beta)");

            // what changed: the folder that grew, never the invisible top
            var first = Snapshots.Load(Snapshots.List(ab).OrderBy(s => s.Taken).First().File);
            var changes = Snapshots.Compare(t2, first, 1L << 20);
            string grew = Path.Combine(b, @"deep\er\new");
            check(changes.Count == 1 && changes[0].Path.Equals(grew, StringComparison.OrdinalIgnoreCase) && changes[0].Node == t2.FindByPath(grew),
                "growth of a set points at the folder that grew (" + string.Join(", ", changes.Select(x => "'" + x.Path + "' " + x.Delta)) + ")");
            var later = Snapshots.Load(Snapshots.List(ab).OrderBy(s => s.Taken).Last().File);
            var between = Snapshots.Compare(first, later, 1L << 20);
            check(between.Count == 1 && between[0].Path.Equals(grew, StringComparison.OrdinalIgnoreCase) && between.All(x => x.Path.Length > 0),
                "...and between two scans of the set the same, with no row for the top (" + string.Join(", ", between.Select(x => "'" + x.Path + "'")) + ")");

            // ---- a folder that is not there: scanned without it, and not a point of the set's history
            string gone = Path.Combine(dir, "NotThere");
            string withGone = ScanSet.Canonical(new[] { a, gone });
            var live = new LiveScan(withGone);
            var tg = ScanEngine.Scan(new ScanOptions { Path = withGone, Method = ScanMethod.Enumerate },
                new ScanProgress { Live = live }, CancellationToken.None);
            check(live.For(withGone) == null && live.For(a).Ready != null && live.For(gone).Unavailable && live.For(gone).Ready == null,
                "the available location is ready and the missing one is unavailable in the live scan");
            tg.ScannedAt = t0.AddMinutes(4);
            int alphaBefore = Snapshots.List(a).Count;
            string saved = Snapshots.Save(tg);
            check(tg.IsSet && tg.Parts.Length == 1 && tg.MissingParts.Length == 1 && tg.MissingParts[0] == gone && tg.Target == withGone,
                "a folder that is not there is left out of the scan and named");
            check(saved == null && Snapshots.List(withGone).Count == 0 && Snapshots.List(a).Count == alphaBefore + 1,
                "such a scan is not a point of the set's history (the folders that were there still get theirs)");
            bool threw = false;
            try { Scan(ScanSet.Canonical(new[] { gone, gone + "2" })); }
            catch (ScanException) { threw = true; }
            check(threw, "a set none of whose folders is there is an error, not an empty scan");

            // F5 can finish twice in the same second. Keep both readings and compare their actual contents.
            var quick = t0.AddMinutes(5);
            string beforeQuick = Snapshots.Save(ta, quick, true);
            string afterQuick = Snapshots.SavePart(whole, whole.FindByPath(a), a, quick.AddMilliseconds(20));
            var quickPoints = Snapshots.List(a).Take(2).ToArray();
            check(beforeQuick != afterQuick && quickPoints[0].File == afterQuick && quickPoints[1].File == beforeQuick &&
                Snapshots.Load(afterQuick).Info.Files == ta.Files[ta.Root] && Snapshots.Load(beforeQuick).Info.Files == ta.Files[ta.Root],
                "two checks of one folder in the same second each keep a readable history point, newest first");

            // ---- scheduled checks: the last scan and every set on Overview, each on its own clock
            var oldSets = Settings.Current.ScanSets.ToList();
            var oldSchedule = Settings.Current.Schedule;
            var oldSince = Settings.Current.ScheduleSince;
            bool oldSelected = Settings.Current.ScheduleSelected;
            var oldVolumes = Settings.Current.ScheduleVolumes.ToArray();
            string oldLast = Settings.Current.LastScan;
            var oldWith = Settings.Current.ScanWith;
            bool oldEnabled = Snapshots.Enabled;
            try
            {
                ScanCache.DeleteAll();
                Settings.Current.ScanSets.Clear();
                Settings.Current.ScanSets.Add(ab);
                Settings.Current.ScheduleSelected = false;
                Settings.Current.ScheduleVolumes.Clear();
                Settings.Current.CheckEveryHours = 1;
                Settings.Current.LastScan = "";
                Snapshots.Enabled = true;
                var stale = Scan(ab);
                stale.ScannedAt = DateTime.Now.AddHours(-3);
                ScanCache.Save(stale);
                Snapshots.Save(stale);
                var recent = Scan(c);   // the last scan, made just now: not due
                ScanCache.Save(recent);
                var watched = BackgroundTasks.Watched();
                var due = BackgroundTasks.DueNow(DateTime.Now);
                check(watched.Count == 2 && string.Equals(watched[0].Target, c, StringComparison.OrdinalIgnoreCase) && watched.Any(i => i.Target == ab) &&
                      due.Count == 1 && due[0].Target == ab,
                    $"checks watch the last scan and the set on Overview; only the set is due ({watched.Count} watched, {due.Count} due)");
                Settings.Current.ScanSets.Clear();
                check(BackgroundTasks.Watched().Count == 1, "a set taken off Overview is not watched any more");
                Settings.Current.ScanSets.Add(ab);

                int historyBefore = Snapshots.List(ab).Count;
                var r = BackgroundTasks.CheckWithoutWindow(due[0], CancellationToken.None, lowPriority: false, scheduled: true);
                var run = ScanHistory.Read(0, 1, scheduledOnly: true).Single();
                check(run.Target == ab && run.Kind == ScanHistory.Scheduled && run.Status == "Completed" && run.Duration.HasValue,
                    "an automatic check is visible in scheduled history with a duration and outcome");
                var checkedInfo = ScanCache.Find(ab);
                check(r != null && r.IsSet && !r.Incomplete && r.UsedBefore == stale.Alloc[stale.Root] && checkedInfo.ScannedAt > stale.ScannedAt &&
                      Snapshots.List(ab).Count == historyBefore + 1 && BackgroundTasks.DueNow(DateTime.Now).Count == 0,
                    $"the due set is scanned again without the window, saved and added to its history ({r?.How}; nothing is due afterwards)");

                // the set was just saved, so it is the newest saved scan now - the scan last on screen stays the one
                // the app opens with and keeps up to date
                Settings.Current.LastScan = c;
                var afterCheck = BackgroundTasks.Watched();
                check(afterCheck.Count == 2 && string.Equals(afterCheck[0].Target, c, StringComparison.OrdinalIgnoreCase) && afterCheck[1].Target == ab &&
                      string.Equals(BackgroundTasks.LastSaved().Target, c, StringComparison.OrdinalIgnoreCase),
                    "a check that saved the set does not make it the scan the app opens with (the one last on screen stays)");

                var stop = new CancellationTokenSource();
                stop.Cancel();
                var stopped = BackgroundTasks.CheckWithoutWindow(checkedInfo, stop.Token, lowPriority: false, scheduled: true);
                check(ScanHistory.Read(0, 1, scheduledOnly: true).Single().Status == "Stopped" &&
                    ScanHistory.Read(1, 1, scheduledOnly: true).Single().Start == run.Start,
                    "stopped scheduled scans are recorded and paging includes the previous check");
                check(stopped == null && ScanCache.Find(ab).ScannedAt == checkedInfo.ScannedAt && Snapshots.List(ab).Count == historyBefore + 1,
                    "a check that gives way to the user saves nothing (it is done at the next turn)");

                // ---- a schedule of all drives, daily at a time: every drive of this PC is watched as well; one never
                // scanned (all of them, in this scratch data folder) waits for its first scheduled time, and so does
                // everything else - a time of day chosen now is first due after now
                Settings.Current.Schedule = new ScanSchedule { Kind = ScheduleKind.Daily, Minute = 2 * 60 };
                Settings.Current.ScheduleAllDrives = true;
                Settings.Current.ScheduleSince = DateTime.Now;
                var drives = ScanSet.LocalDrives();
                var withDrives = BackgroundTasks.Watched();
                var never = withDrives.Where(i => string.IsNullOrEmpty(i.File)).ToList();
                int dueAtOnce = BackgroundTasks.DueNow(DateTime.Now).Count, dueLater = BackgroundTasks.DueNow(DateTime.Now.AddDays(2)).Count;
                Settings.Current.ScheduleAllDrives = false;
                check(drives.Count > 0 && never.Count == drives.Count && drives.All(d => never.Any(i => !i.IsSet && string.Equals(i.Target, d.Root, StringComparison.OrdinalIgnoreCase))) &&
                      withDrives.Count == 2 + drives.Count && dueAtOnce == 0 && dueLater == withDrives.Count && BackgroundTasks.Watched().Count == 2,
                    $"a daily schedule of all drives watches this PC's {drives.Count} drives too; nothing is due the minute it is set, everything two days on ({dueAtOnce} and {dueLater} of {withDrives.Count})");
                Settings.Current.ScheduleSelected = true;
                check(BackgroundTasks.Watched().Count == 0, "an empty selection never scans the last folder");
                var disk = drives.First(d => VolumeInfo.VolumeName(d.Letter) != null);
                Settings.Current.ScheduleVolumes[disk.Letter] = "different-volume";
                check(BackgroundTasks.Watched().Count == 0, "a replacement drive with the same letter is skipped");
                Settings.Current.ScheduleVolumes[disk.Letter] = VolumeInfo.VolumeName(disk.Letter);
                var selected = BackgroundTasks.Watched();
                check(selected.Count == 1 && selected[0].Target == disk.Root &&
                    BackgroundTasks.DueNow(DateTime.Now).Count == 0 && BackgroundTasks.DueNow(DateTime.Now.AddDays(2)).Count == 1,
                    "only the selected drive is checked, on its own clock");
                string selectionFile = Path.Combine(dir, "scheduled.ini");
                File.WriteAllLines(selectionFile, Settings.Current.Entries().Select(k => k.Key + "=" + k.Value));
                var read = Settings.Read(selectionFile);
                check(read.ScheduleSelected && read.ScheduleVolumes.Count == 1 && read.WatchesDrive(disk.Letter),
                    "the selected volume identity and exclusive schedule survive a restart");
                Settings.Current.ScheduleVolumes.Clear();
                Settings.Current.ScheduleSelected = false;
                // what such a drive gets when its time comes: a first scan, saved and in the history, and no
                // notification about growth (there is nothing to compare it with) - shown here on a folder, with Fast
                // scan off: a folder stands in for a drive only in a standard scan.  As administrator (GitHub runs the
                // tests so) the scan of a folder is a Fast scan of its whole drive, saved as that drive's and not as
                // the folder's - which is where this looks for it.
                Settings.Current.ScanWith = ScanMethod.Enumerate;
                int firstBefore = Snapshots.List(a).Count;
                var firstScan =BackgroundTasks.CheckWithoutWindow(new ScanCache.Info { RootPath = a }, CancellationToken.None, lowPriority: false);
                check(ScanCache.Find(a) != null && firstScan != null && firstScan.Incomplete && firstScan.UsedNow > 0 && Snapshots.List(a).Count == firstBefore + 1,
                    $"what was never scanned is {firstScan?.How} when its time comes: saved, added to the history, and no growth is reported from it " +
                    $"(saved {ScanCache.Find(a) != null}, history {firstBefore} -> {Snapshots.List(a).Count}, incomplete {firstScan?.Incomplete}, used {firstScan?.UsedNow})");
                var unchanged = BackgroundTasks.CheckWithoutWindow(ScanCache.Find(a), CancellationToken.None,
                    lowPriority: false, scheduled: true);
                var recorded = Snapshots.List(a).OrderByDescending(s => s.Taken).Take(2).ToArray();
                check(unchanged != null && recorded.Length == 2 && recorded[0].Taken > recorded[1].Taken &&
                    recorded[0].TotalAlloc == recorded[1].TotalAlloc && recorded[0].Files == recorded[1].Files,
                    "an unchanged automatic scan adds a second point without inventing a change");
                DriveDisconnectFixtures.Run(dir, check);
            }
            finally
            {
                Settings.Current.ScanSets.Clear();
                Settings.Current.ScanSets.AddRange(oldSets);
                Settings.Current.Schedule = oldSchedule;
                Settings.Current.ScheduleAllDrives = false;
                Settings.Current.ScheduleSince = oldSince;
                Settings.Current.ScheduleSelected = oldSelected;
                Settings.Current.ScheduleVolumes.Clear();
                foreach (var pair in oldVolumes) Settings.Current.ScheduleVolumes.Add(pair.Key, pair.Value);
                Settings.Current.LastScan = oldLast;
                Settings.Current.ScanWith = oldWith;
                Snapshots.Enabled = oldEnabled;
            }

            ScanCache.DeleteAll();
            Snapshots.DeleteAll();   // the tests after these count what is in the history
        }
    }
}
