using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Organize;

namespace Spacetide.Cli
{
    /// <summary>
    /// Moving and sorting many files (Organize): the plan on made-up files - names Windows allows, placeholders, names
    /// that are taken, protected places, other drives - and then real moves and undos inside the test folder only.
    /// (New names are the Rename page's: RenameFixtures.)
    /// </summary>
    static class OrganizeFixtures
    {
        static Source S(string path, long size = 100, int daysAgo = 10, FileCategory kind = FileCategory.Documents) => new Source
        {
            Path = path,
            Size = size,
            Modified = DateTime.UtcNow.AddDays(-daysAgo).ToFileTimeUtc(),
            Kind = kind,
        };

        static Organizer.World Fake(params string[] existing)
        {
            var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            return new Organizer.World { Exists = p => set.Contains(p), DriveOf = p => p.Substring(0, 3) };
        }

        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- moving and sorting many files --");
            Names(check);
            Placeholders(check);
            MovePlans(check);
            ManyOfOneName(check);
            LargeCollisionFamilies(check);
            Places(check);
            DateTime started = DateTime.Now;
            string firstLog = OrganizeRun.NewLogFile(started);
            string secondLog = OrganizeRun.NewLogFile(started);
            check(!string.Equals(firstLog, secondLog, StringComparison.OrdinalIgnoreCase),
                "organize: runs started on the same clock tick have independent undo logs");
            Directory.CreateDirectory(dir);
            OnDisk(Path.Combine(dir, "disk"), check);
            MoveFailures(Path.Combine(dir, "safety"), check);
            UndoHistory(Path.Combine(dir, "history-data"), check);
        }

        static void Names(Action<bool, string> check)
        {
            Organizer.Split("photo.JPG", out string a, out string b);
            Organizer.Split(".gitignore", out string c, out string d);
            check(a == "photo" && b == ".JPG" && c == ".gitignore" && d == "", "organize: a name splits into name and extension; .gitignore is all name");
            check(Organizer.BadName("ok name.txt") == null, "organize: an ordinary name is allowed");
            check(Organizer.BadName("a<b.txt") != null && Organizer.BadName("dir\\x.txt") != null, "organize: names with characters Windows refuses (< \\ and the like) are not used");
            var refused = new HashSet<char>(Path.GetInvalidFileNameChars());
            check(Enumerable.Range(0, 0x3000).All(c => (Organizer.BadName("a" + (char)c + "b") != null) == refused.Contains((char)c)) && refused.Count == 41,
                "organize: ... exactly the 41 characters Windows lists as not allowed in a name, no other");
            check(Organizer.BadName("\u00A0") != null && Organizer.BadName("a\u00A0") == null && Organizer.BadName("...") != null && Organizer.BadName(".a") == null,
                "organize: a name of nothing but spaces or dots is not used");
            check(Organizer.BadName("name.") != null && Organizer.BadName("name ") != null, "organize: a name ending in a dot or a space is not used (Windows would quietly drop it)");
            check(Organizer.BadName("CON.txt") != null && Organizer.BadName("lpt1") != null && Organizer.BadName("console.txt") == null,
                "organize: names Windows keeps for itself (CON, LPT1...) are not used, longer ones are");
            check(Organizer.BadName(new string('x', 256)) != null && Organizer.BadName("") != null, "organize: an empty or over-long name is not used");
        }

        static void Placeholders(Action<bool, string> check)
        {
            var s = S(@"C:\Pics\Holiday\IMG_1234.JPG", kind: FileCategory.Images);
            s.Modified = new DateTime(2024, 7, 15, 12, 0, 0, DateTimeKind.Local).ToUniversalTime().ToFileTimeUtc();
            string r = Organizer.Expand("{date} {folder} {n} {name} {ext} {kind}", s, 7, 3, out string err);
            check(err == null && r == "2024-07-15 Holiday 007 IMG_1234 JPG Images", "organize: {date} {folder} {n} {name} {ext} {kind} fill in (" + (r ?? err) + ")");
            r = Organizer.Expand("{date:yyyy}-{date:MM} {n:2}", s, 3, 5, out err);
            check(err == null && r == "2024-07 03", "organize: {date:yyyy} and {n:2} take a format (" + (r ?? err) + ")");
            r = Organizer.Expand("{{n}} {name}", s, 1, 1, out err);
            check(err == null && r == "{n} IMG_1234", "organize: {{ and }} are braces");
            Organizer.Expand("{title}", s, 1, 1, out err);
            check(err != null && err.Contains("{title}"), "organize: an unknown placeholder is an error that names it");
            Organizer.Expand("{name", s, 1, 1, out err);
            check(err != null, "organize: a { without its } is an error");
            r = Organizer.Expand("{date:HH:mm}", s, 1, 1, out err);
            check(err == null && !r.Contains(":") && !r.Contains("\\"), "organize: what a placeholder gives never holds a : or \\ (" + r + ")");
        }

        static void ManyOfOneName(Action<bool, string> check)
        {
            // 3,000 files of one name into one folder that has one of that name already: numbered in turn, each number
            // tried once - asking the drive about (2), (3)... again for every file was 4.5 million questions
            var w = Fake(@"D:\Covers\cover.jpg");
            int asked = 0;
            var exists = w.Exists;
            w.Exists = p => { System.Threading.Interlocked.Increment(ref asked); return exists(p); };   // (asked on all cores)
            var files = Enumerable.Range(0, 3000).Select(i => S($@"C:\Music\Album {i}\cover.jpg")).ToArray();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var p = Organizer.Move(files, new MoveRule { Destination = @"D:\Covers" }, ClashMode.AddNumber, w);
            sw.Stop();
            bool inTurn = p.Ready == 3000;
            for (int i = 0; i < p.Steps.Count && inTurn; i++) inTurn = p.Steps[i].To == $@"D:\Covers\cover ({i + 2}).jpg";
            check(inTurn && asked < 4 * 3000, $"organize: 3,000 files of one name into one folder are numbered (2) to (3001) in turn, the drive asked {asked:N0} times ({sw.ElapsedMilliseconds:N0} ms)");
        }

        static void MovePlans(Action<bool, string> check)
        {
            var w = Fake(@"C:\Dl\Images");
            var files = new[] { S(@"C:\Dl\a.jpg", kind: FileCategory.Images), S(@"C:\Dl\b.pdf", kind: FileCategory.Documents), S(@"C:\Dl\c.zip", kind: FileCategory.Archives) };
            var p = Organizer.Move(files, new MoveRule { Subfolders = "{kind}" }, ClashMode.AddNumber, w);
            check(p.Ready == 3 && p.Steps[0].To == @"C:\Dl\Images\a.jpg" && p.Steps[1].To == @"C:\Dl\Documents\b.pdf" && p.Steps[2].To == @"C:\Dl\Archives\c.zip" && !p.Steps[0].CrossDrive,
                "organize: sorting a folder by kind puts each file in Images, Documents, Archives... beside it");

            p = Organizer.Move(files, new MoveRule { Destination = @"C:\Sorted", Subfolders = "{date:yyyy}\\{date:MM}" }, ClashMode.AddNumber, w);
            string y = DateTime.Now.AddDays(-10).ToString("yyyy"), m = DateTime.Now.AddDays(-10).ToString("MM");
            check(p.Steps[0].To == $@"C:\Sorted\{y}\{m}\a.jpg", "organize: {date:yyyy}\\{date:MM} makes year and month folders (" + p.Steps[0].To + ")");

            var tree = new[] { S(@"C:\Proj\a\1.mov", 5000), S(@"C:\Proj\b\c\2.mov", 7000) };
            var drives = Fake();
            drives.FreeBytes = d => d == @"D:\" ? 1L << 30 : long.MaxValue;
            p = Organizer.Move(tree, new MoveRule { Destination = @"D:\Archive", KeepStructure = true }, ClashMode.AddNumber, drives);
            check(p.Ready == 2 && p.Steps[0].To == @"D:\Archive\a\1.mov" && p.Steps[1].To == @"D:\Archive\b\c\2.mov" && p.Steps.All(s => s.CrossDrive) && p.CrossDriveBytes == 12000,
                "organize: to another drive, keeping their folders below the folder they share (" + p.Steps[1].To + ")");

            drives.FreeBytes = d => 10_000;
            p = Organizer.Move(tree, new MoveRule { Destination = @"D:\Archive" }, ClashMode.AddNumber, drives);
            check(p.Problem != null && p.Problem.Contains("free") && !p.CanApply, "organize: not enough room on the other drive stops the plan, before anything is copied");

            drives.FreeBytes = d => long.MaxValue;
            var cloud = S(@"C:\OneDrive\x.mov");
            cloud.CloudOnly = true;
            var linked = S(@"C:\Proj\linked.mov");
            drives.Links = path => path.EndsWith("linked.mov") ? 2 : 1;
            p = Organizer.Move(new[] { cloud, linked }, new MoveRule { Destination = @"D:\Archive" }, ClashMode.AddNumber, drives);
            check(p.Steps[0].Status == StepStatus.Skipped && p.Steps[1].Status == StepStatus.Skipped,
                "organize: cloud-only files and files with other names (hard links) are not moved to another drive");
            p = Organizer.Move(new[] { cloud }, new MoveRule { Destination = @"C:\Elsewhere" }, ClashMode.AddNumber, drives);
            check(p.Steps[0].Status == StepStatus.Skipped, "organize: a cloud-only file is not moved out of its folder (OneDrive would download it)");

            var guarded = Fake();
            guarded.Protected = path => path.StartsWith(@"C:\Windows") ? "inside the Windows folder" : null;
            p = Organizer.Move(files, new MoveRule { Destination = @"C:\Windows\Temp" }, ClashMode.AddNumber, guarded);
            check(p.Problem != null && !p.CanApply, "organize: nothing is moved into a protected place");

            p = Organizer.Move(files, new MoveRule { Destination = @"C:\Dl" }, ClashMode.AddNumber, w);
            check(p.Count(StepStatus.Unchanged) == 3 && !p.CanApply, "organize: files already in the folder chosen are left alone");

            // the names stay: one that is taken where the file goes gets a number, or the file is left out
            var same = new[] { S(@"C:\A\f.txt"), S(@"C:\B\f.txt"), S(@"C:\B\g.txt") };
            var previous = IgnoredPaths.Current;
            try
            {
                IgnoredPaths.Current = new IgnoredPaths(new[] { @"C:\Dest\f (2).txt" });
                p = Organizer.Move(same, new MoveRule { Destination = @"C:\Dest" }, ClashMode.AddNumber, Fake());
                check(p.Ready == 3 && p.Steps[1].To == @"C:\Dest\f (3).txt",
                    "organize: the preview skips an ignored numbered name");
            }
            finally { IgnoredPaths.Current = previous; }
            p = Organizer.Move(same, new MoveRule { Destination = @"C:\Dest" }, ClashMode.AddNumber, Fake(@"C:\Dest\g.txt"));
            check(p.Ready == 3 && p.Steps[0].To == @"C:\Dest\f.txt" && p.Steps[1].To == @"C:\Dest\f (2).txt" && p.Steps[1].Numbered && p.Steps[2].To == @"C:\Dest\g (2).txt",
                "organize: a name taken where the files go - by a file already there, or by another of the files - gets \" (2)\" (" + p.Steps[1].To + ", " + p.Steps[2].To + ")");
            p = Organizer.Move(same, new MoveRule { Destination = @"C:\Dest" }, ClashMode.Skip, Fake(@"C:\Dest\g.txt"));
            check(p.Ready == 1 && p.Steps[1].Status == StepStatus.Clash && p.Steps[2].Status == StepStatus.Clash, "organize: ... or those files are left out, if asked");
            p = Organizer.Move(same, new MoveRule(), ClashMode.AddNumber, drives);
            check(p.Count(StepStatus.Unchanged) == 3 && !p.CanApply, "organize: with no folder chosen and no sorting, nothing changes");
            p = Organizer.Move(same, new MoveRule { Subfolders = "{n:3}" }, ClashMode.AddNumber, Fake());
            check(p.Steps[0].To == @"C:\A\001\f.txt" && p.Steps[2].To == @"C:\B\003\g.txt", "organize: {n} in the folders to sort into is the file's place in the list (" + p.Steps[2].To + ")");

            // what is never moved: Windows' hidden files, protected places, folders
            var hidden = S(@"C:\D\desktop.ini");
            hidden.HiddenSystem = true;
            var folder = S(@"C:\D\Sub");
            folder.Folder = true;
            guarded.Protected = path => path.StartsWith(@"C:\Program Files") ? "inside Program Files" : null;
            p = Organizer.Move(new[] { hidden, S(@"C:\Program Files\App\app.dll"), folder, S(@"C:\D\ok.txt") }, new MoveRule { Destination = @"C:\Sorted" }, ClashMode.AddNumber, guarded);
            check(p.Steps[0].Status == StepStatus.Protected && p.Steps[1].Status == StepStatus.Protected && p.Steps[2].Status == StepStatus.Skipped && p.Steps[3].Status == StepStatus.Ready,
                "organize: Windows' hidden files, protected places and folders are left alone, the rest goes ahead");
        }

        static void LargeCollisionFamilies(Action<bool, string> check)
        {
            Source InYear(string path, int year)
            {
                var source = S(path);
                source.Modified = new DateTime(year, 7, 15, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
                return source;
            }
            var files = new List<Source>
            {
                InYear(@"C:\a\photo.jpg", 2024), InYear(@"C:\z\unrelated.txt", 2024),
                InYear(@"C:\b\PHOTO (2).jpg", 2024), InYear(@"C:\c\photo (2) (2).jpg", 2024),
                InYear(@"C:\d\photo.jpg", 2025), InYear(@"C:\e\photo.jpg", 2025), InYear(@"C:\f\photo.jpg", 2024),
                InYear(@"C:\in\handoff.txt", 2024), InYear(@"C:\Archive\2024\handoff.txt", 2025)
            };
            var rule = new MoveRule { Destination = @"C:\Archive", Subfolders = "{date:yyyy}" };
            var disk = Fake(@"C:\Archive\2024\photo.jpg", @"C:\Archive\2024\photo (3).jpg", @"C:\Archive\2024\handoff.txt");
            var serial = Organizer.Move(files, rule, ClashMode.AddNumber, disk);
            int leading = files.Count;
            for (int i = 0; i < 2200; i++) files.Add(InYear(@"C:\other\item" + i + ".txt", 2024));
            var large = Organizer.Move(files, rule, ClashMode.AddNumber, disk);

            check(large.Ready == files.Count && serial.Steps.Select((st, i) =>
                large.Steps[i].To == st.To && large.Steps[i].Numbered == st.Numbered && large.Steps[i].Status == st.Status).All(same => same) &&
                large.Steps[3].To == @"C:\Archive\2024\photo (2) (2) (2).jpg" &&
                large.Steps[4].To == @"C:\Archive\2025\photo.jpg" && large.Steps[5].To == @"C:\Archive\2025\photo (2).jpg" &&
                large.Steps[6].To == @"C:\Archive\2024\photo (4).jpg",
                "organize: large previews assign nested and case-equivalent numbered names in input order, independently in each destination");
            check(large.Order.Select(st => st.From).SequenceEqual(serial.Order.Select(st => st.From).Concat(files.Skip(leading))) &&
                large.Order.FindIndex(st => st.From == files[8]) < large.Order.FindIndex(st => st.From == files[7]),
                "organize: a large preview moves an occupied source name out first and preserves the order of unrelated moves");
        }


        static void Places(Action<bool, string> check)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var apps = new[] { (@"D:\Games\Skyreach", "Skyreach") };
            check(Safety.CannotOrganize(Path.Combine(win, "x.dll")) != null && Safety.CannotOrganize(Path.Combine(pf, @"App\a.dll")) != null &&
                  Safety.CannotOrganize(Path.Combine(local, @"Chrome\x")) != null,
                "organize: nothing under Windows, Program Files or AppData is renamed or moved");
            check(Safety.CannotOrganize(Path.Combine(downloads, "setup.exe")) == null && Safety.CannotOrganize(downloads) == null,
                "organize: Downloads, and what is in it, can be organized");
            check(Safety.CannotOrganize(@"D:\Games\Skyreach\Content\x.pak", apps) != null && Safety.CannotOrganize(@"D:\Games\Other\x.pak", apps) == null,
                "organize: nothing inside an installed game's or app's folder is touched");
            check(Safety.CannotOrganize(@"C:\$Recycle.Bin\S-1\x") != null, "organize: places Windows manages at the top of a drive are left alone");
            // "a path is a folder or inside it", worked out on the text in place, says what the plain way says
            bool Plain(string path, string folder)
            {
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
                folder = folder.TrimEnd('\\');
                return path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
            }
            var paths = new[] { "", @"C:\", @"C:\Games", @"c:\games", @"C:\Games\", @"C:\Games\x.pak", @"C:\GamesX", @"C:\Game", @"C:\Games\Ünïcode\a",
                                @"\\server\share\a", @"\a", "x" };
            var folders = new[] { null, "", @"\", @"\\", @"C:\", @"C:", @"C:\Games", @"C:\Games\", @"C:\Games\\", @"c:\GAMES", @"C:\Games\ÜNÏCODE",
                                  @"\\server\share", @"C:\Games\x.pak", "x" };
            int differ = 0;
            foreach (var p in paths)
                foreach (var f in folders)
                    if (Safety.IsUnder(p, f) != Plain(p, f)) differ++;
            check(differ == 0, $"organize: whether a path is a folder or in it is told as before for {paths.Length * folders.Length} pairs (trailing \\, letter case, a longer name with the same start) - {differ} differ");
        }

        // ------------------------------------------------------------------ on disk (the test folder only)

        static void Write(string path, string text, int daysAgo = 30)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            File.SetLastWriteTime(path, DateTime.Now.AddDays(-daysAgo));
        }

        static Source Of(string path, FileCategory kind = FileCategory.Documents)
        {
            var fi = new FileInfo(path);
            return new Source { Path = path, Size = fi.Length, Modified = fi.LastWriteTimeUtc.ToFileTimeUtc(), Kind = kind };
        }

        static Organizer.World Real() => Organizer.World.Real(p => null);

        static void MoveFailures(string dir, Action<bool, string> check)
        {
            var progress = new OrganizeRun.Progress();
            string a = Path.Combine(dir, "a.txt"), b = Path.Combine(dir, "b.txt"), target = Path.Combine(dir, "target");
            string aMoved = Path.Combine(target, "a.txt"), bMoved = Path.Combine(target, "b.txt");
            var rule = new MoveRule { Destination = target };
            Write(a, "alpha");
            Write(b, "bravo");
            var duplicate = Organizer.Move(new[] { Of(a), Of(a), Of(b) }, rule, ClashMode.AddNumber, Real());
            check(duplicate.Ready == 2 && duplicate.Count(StepStatus.Skipped) == 1,
                "organize: repeating a source in a move plan leaves only one step for it");
            var blocked = Organizer.Move(new[] { Of(a) }, rule, ClashMode.Skip, Real());
            blocked.Problem = "preview refused";
            check(OrganizeRun.Apply(blocked, "blocked", progress, CancellationToken.None) == null &&
                  File.Exists(a) && !Directory.Exists(target), "organize: even direct Apply calls respect a blocked plan");
            var invalid = new[] { @"D:relative", @"\relative", @"\\.\C:\file", @"\\server", @"D:\folder\CONIN$.txt",
                                  @"D:\folder\NUL.txt", @"D:\folder\invalid.\child" };
            foreach (string dest in invalid)
                check(!Organizer.Move(new[] { Of(a) }, new MoveRule { Destination = dest }, ClashMode.Skip, Real()).CanApply,
                    "organize: refuse invalid destination " + dest);
            foreach (string name in new[] { "COM¹.log", "LPT³", "AUX .log", "CONOUT$" })
                check(Organizer.BadName(name) != null, "organize: refuse reserved Windows name " + name);
            var protectedMove = Real();
            protectedMove.Protected = p => p.StartsWith(@"C:\Private", StringComparison.OrdinalIgnoreCase) ? "protected" : null;
            check(!Organizer.Move(new[] { Of(a) }, new MoveRule { Destination = @"C:/Temp/../Private" }, ClashMode.Skip, protectedMove).CanApply,
                "organize: protection checks see the normalized destination");
            var dependent = Organizer.Move(new[] { S(@"C:\A\file.txt"), S(@"C:\A\Box\file.txt") },
                new MoveRule { Subfolders = "Box" }, ClashMode.Skip, Fake(@"C:\A\Box\Box\file.txt"));
            check(dependent.Order.Count == 0 && dependent.Count(StepStatus.Clash) == 2,
                "organize: a skipped move also blocks the move that needed its name");
            var plan = Organizer.Move(new[] { Of(a), Of(b) }, rule, ClashMode.Skip, Real());
            File.WriteAllText(a, "ALPHA");
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(-15));
            string log = OrganizeRun.Apply(plan, "same size edit", progress, CancellationToken.None);
            check(File.ReadAllText(a) == "ALPHA" && !File.Exists(aMoved) && File.ReadAllText(bMoved) == "bravo" &&
                plan.Steps[0].Status == StepStatus.Failed && log != null, "organize: a same-size edit invalidates only the affected move");
            OrganizeRun.Undo(log, progress, CancellationToken.None, out _);

            plan = Organizer.Move(new[] { Of(a), Of(b) }, rule, ClashMode.Skip, Real());
            log = OrganizeRun.Apply(plan, "partial undo", progress, CancellationToken.None);
            Write(b, "someone else's");
            int first = OrganizeRun.Undo(log, progress, CancellationToken.None, out var problems);
            var pending = OrganizeRun.ReadHistoryRun(log);
            bool partial = first == 1 && problems.Count == 1 && File.ReadAllText(a) == "ALPHA" &&
                File.ReadAllText(b) == "someone else's" && File.ReadAllText(bMoved) == "bravo" &&
                !pending.Undone && pending.Restored == 1 && pending.Files == 2;
            File.Delete(b);
            int last = OrganizeRun.Undo(log, progress, CancellationToken.None, out problems);
            check(partial && last == 1 && problems.Count == 0 && File.ReadAllText(b) == "bravo" &&
                !Directory.Exists(target) && File.Exists(Path.ChangeExtension(log, ".undone")),
                "organize: undo retries only the conflicted file and preserves both files until the conflict clears");

            Directory.CreateDirectory(target);
            string existingPart = aMoved + ".spacetide-part";
            Write(existingPart, "an unrelated file");
            OrganizeRun.ForceCopyForTests = true;
            try
            {
                using var cancel = new CancellationTokenSource();
                OrganizeRun.AfterCopyForTests = cancel.Cancel;
                plan = Organizer.Move(new[] { Of(a) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "cancel copy verification", progress, cancel.Token);
                check(log == null && File.ReadAllText(a) == "ALPHA" && !File.Exists(aMoved) &&
                    !Directory.EnumerateDirectories(target).Any() && File.ReadAllText(existingPart) == "an unrelated file",
                    "organize: cancelling between copy and verification leaves the source and cleans only its own staging");
                OrganizeRun.AfterCopyForTests = null;

                bool sourceLocked = false;
                OrganizeRun.AfterCopyForTests = () =>
                {
                    try { using var writer = File.Open(a, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); }
                    catch (IOException) { sourceLocked = true; }
                    Write(aMoved, "arrived before publish");
                };
                plan = Organizer.Move(new[] { Of(a) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "late copy collision", progress, CancellationToken.None);
                check(log == null && sourceLocked && File.ReadAllText(a) == "ALPHA" &&
                    File.ReadAllText(aMoved) == "arrived before publish" && !Directory.EnumerateDirectories(target).Any(),
                    "organize: locks out source writers and preserves a destination created during a cross-drive copy");
                File.Delete(aMoved);
                OrganizeRun.AfterCopyForTests = null;

                SetStream(a, "metadata");
                var created = new DateTime(2010, 10, 9, 12, 0, 0, DateTimeKind.Utc);
                File.SetCreationTimeUtc(a, created);
                File.SetAttributes(a, File.GetAttributes(a) | FileAttributes.ReadOnly);
                plan = Organizer.Move(new[] { Of(a) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "read-only copy and stream", progress, CancellationToken.None);
                bool moved = log != null && !File.Exists(a) && File.ReadAllText(aMoved) == "ALPHA" &&
                    ReadStream(aMoved) == "metadata" && File.GetCreationTimeUtc(aMoved) == created &&
                    (File.GetAttributes(aMoved) & FileAttributes.ReadOnly) != 0;
                if (moved)
                {
                    DateTime writeTime = File.GetLastWriteTimeUtc(aMoved);
                    void ChangeWriteTime(DateTime time)
                    {
                        var attributes = File.GetAttributes(aMoved);
                        File.SetAttributes(aMoved, attributes & ~FileAttributes.ReadOnly);
                        File.SetLastWriteTimeUtc(aMoved, time);
                        File.SetAttributes(aMoved, attributes);
                    }
                    ChangeWriteTime(writeTime.AddDays(-1));
                    check(OrganizeRun.Undo(log, progress, CancellationToken.None, out problems) == 0 &&
                        problems.Count == 1 && problems[0].Contains("changed") && File.Exists(aMoved),
                        "organize: undo detects a same-size change to a previously copied file");
                    ChangeWriteTime(writeTime);
                }
                int restored = moved ? OrganizeRun.Undo(log, progress, CancellationToken.None, out problems) : 0;
                check(moved && restored == 1 && problems.Count == 0 && ReadStream(a) == "metadata" && !File.Exists(aMoved) &&
                    File.GetCreationTimeUtc(a) == created && File.ReadAllText(existingPart) == "an unrelated file",
                    "organize: copy and undo preserve alternate data streams, timestamps, read-only attributes and pre-existing files");

                OrganizeRun.BeforeCopyRecordForTests = () => throw new IOException("simulated undo log write failure");
                plan = Organizer.Move(new[] { Of(b) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "failed copy journal", progress, CancellationToken.None);
                check(log == null && plan.Steps[0].Status == StepStatus.Failed && File.ReadAllText(b) == "bravo" &&
                    File.ReadAllText(bMoved) == "bravo", "organize: a failed undo record leaves the source and verified copy intact");
                OrganizeRun.BeforeCopyRecordForTests = null;

                // To a drive that keeps nothing beside a file (FAT32, exFAT), as Windows copies there: the staged
                // copy loses its streams, and the drive is said to keep none.  A download's mark may stay behind;
                // any other stream is the file's own data, and the move is refused.
                void Strip(string stream) => OrganizeRun.AfterCopyForTests = () =>
                {
                    foreach (string part in Directory.EnumerateDirectories(target, "*.spacetide-part"))
                        foreach (string staged in Directory.EnumerateFiles(part)) DeleteFileW(Organizer.Long(staged) + ":" + stream);
                };
                string delta = Path.Combine(dir, "d.txt"), deltaMoved = Path.Combine(target, "d.txt");
                Write(delta, "delta");
                SetStream(delta, "[ZoneTransfer]\r\nZoneId=3\r\n", "Zone.Identifier");
                Strip("Zone.Identifier");
                OrganizeRun.HoldsStreamsForTests = p => true;
                plan = Organizer.Move(new[] { Of(delta) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "mark lost on NTFS", progress, CancellationToken.None);
                check(log == null && plan.Steps[0].Status == StepStatus.Failed && File.Exists(delta) && !File.Exists(deltaMoved),
                    "organize: on a drive that keeps streams, a copy without the download mark does not count");
                OrganizeRun.HoldsStreamsForTests = p => false;
                plan = Organizer.Move(new[] { Of(delta) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "download to FAT", progress, CancellationToken.None);
                check(log != null && plan.Steps[0].Status == StepStatus.Done && !File.Exists(delta) && File.ReadAllText(deltaMoved) == "delta",
                    "organize: a downloaded file moves to a FAT or exFAT drive without its download mark, as Windows moves it");
                string echo = Path.Combine(dir, "e.txt"), echoMoved = Path.Combine(target, "e.txt");
                Write(echo, "echo");
                SetStream(echo, "the file's own notes", "notes");
                Strip("notes");
                plan = Organizer.Move(new[] { Of(echo) }, rule, ClashMode.Skip, Real());
                log = OrganizeRun.Apply(plan, "notes to FAT", progress, CancellationToken.None);
                check(log == null && plan.Steps[0].Status == StepStatus.Failed && plan.Steps[0].Note?.Contains("cannot keep the data stored beside it (notes)") == true &&
                      ReadStream(echo, "notes") == "the file's own notes" && !File.Exists(echoMoved) && !Directory.EnumerateDirectories(target, "*.spacetide-part").Any(),
                    "organize: a stream of the file's own that the drive cannot keep refuses the move, says which, and leaves the original: " + plan.Steps[0].Note);
            }
            finally
            {
                OrganizeRun.ForceCopyForTests = false;
                OrganizeRun.AfterCopyForTests = OrganizeRun.BeforeCopyRecordForTests = null;
                OrganizeRun.HoldsStreamsForTests = null;
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFileW(string path);

        static FileStream OpenStream(string file, uint access, uint disposition, string stream = "fixture") => new FileStream(
            Native.CreateFileW(Organizer.Long(file) + ":" + stream, access, Native.FILE_SHARE_ALL, IntPtr.Zero, disposition, 0, IntPtr.Zero),
            access == 0x40000000 ? FileAccess.Write : FileAccess.Read);

        static void SetStream(string file, string text, string stream = "fixture")
        {
            using var writer = new StreamWriter(OpenStream(file, 0x40000000, 2, stream), new UTF8Encoding(false));
            writer.Write(text);
        }

        static string ReadStream(string file, string stream = "fixture")
        {
            using var reader = new StreamReader(OpenStream(file, 0x80000000, Native.OPEN_EXISTING, stream));
            return reader.ReadToEnd();
        }

        static void OnDisk(string dir, Action<bool, string> check)
        {
            var progress = new OrganizeRun.Progress();
            // 1. sort by kind into new folders, then undo (the folders go again)
            string log;
            List<string> problems;
            string dl = Path.Combine(dir, "dl");
            Write(Path.Combine(dl, "pic.jpg"), "jpg");
            Write(Path.Combine(dl, "doc.pdf"), "pdf");
            var srcs = new[] { Of(Path.Combine(dl, "pic.jpg"), FileCategory.Images), Of(Path.Combine(dl, "doc.pdf"), FileCategory.Documents) };
            var plan = Organizer.Move(srcs, new MoveRule { Subfolders = "{kind}" }, ClashMode.AddNumber, Real());
            log = OrganizeRun.Apply(plan, "test sort", progress, CancellationToken.None);
            check(File.Exists(Path.Combine(dl, "Images", "pic.jpg")) && File.Exists(Path.Combine(dl, "Documents", "doc.pdf")) && !File.Exists(Path.Combine(dl, "pic.jpg")),
                "organize: sorted on disk into Images and Documents folders made for them");
            OrganizeRun.Undo(log, progress, CancellationToken.None, out problems);
            check(problems.Count == 0 && File.Exists(Path.Combine(dl, "pic.jpg")) && !Directory.Exists(Path.Combine(dl, "Images")) && !Directory.Exists(Path.Combine(dl, "Documents")),
                "organize: undo moves them back and removes the folders it made, now empty");

            string original = Path.Combine(dl, "doc.pdf"), destination = Path.Combine(dl, "Documents", "doc.pdf");
            var source = Of(original);
            source.Created = source.FileId = 0;   // as with a scan that did not record these fields
            plan = Organizer.Move(new[] { source }, new MoveRule { Subfolders = "Documents" }, ClashMode.Skip, Real());
            log = OrganizeRun.Apply(plan, "replaced item and folder", progress, CancellationToken.None);
            string folder = Path.GetDirectoryName(destination), oldFolder = folder + ".old";
            Directory.Move(folder, oldFolder);
            string moved = Path.Combine(oldFolder, "doc.pdf");
            Write(destination, "new");
            File.SetCreationTimeUtc(destination, File.GetCreationTimeUtc(moved));
            File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(moved));
            if (VolumeInfo.ForPath(dl).IsNtfs)
                check(OrganizeRun.Undo(log, progress, default, out problems) == 0 && problems.Count == 1 &&
                    !File.Exists(original) && File.ReadAllText(destination) == "new", "organize: undo preserves a replacement with the same size and timestamps");
            File.Delete(destination);
            File.Move(moved, destination);
            check(OrganizeRun.Undo(log, progress, default, out problems) == 1 && problems.Count == 0 &&
                File.ReadAllText(original) == "pdf" && Directory.Exists(folder), "organize: undo keeps an empty replacement folder at the original destination");

            plan = Organizer.Move(new[] { Of(original) }, new MoveRule { Subfolders = "Documents" }, ClashMode.Skip, Real());
            log = OrganizeRun.Apply(plan, "deleted after move", progress, CancellationToken.None);
            File.Delete(destination);
            check(OrganizeRun.Undo(log, progress, default, out problems) == 0 && problems.Count == 1 &&
                problems[0].Contains("no longer there") && !File.Exists(original), "organize: undo reports a file deleted after the move");

            // 2. what a move to another drive does - copy, compare, rename, remove - forced on this drive; and back
            string from = Path.Combine(dir, "far", "src", "movie.mkv");
            var data = new byte[3_000_000];
            new Random(2).NextBytes(data);
            Directory.CreateDirectory(Path.GetDirectoryName(from));
            File.WriteAllBytes(from, data);
            var when = DateTime.Now.AddDays(-400);
            File.SetLastWriteTime(from, when);
            plan = Organizer.Move(new[] { Of(from, FileCategory.Video) }, new MoveRule { Destination = Path.Combine(dir, "far", "dst") }, ClashMode.AddNumber, Real());
            OrganizeRun.ForceCopyForTests = true;
            try
            {
                log = OrganizeRun.Apply(plan, "test copy", progress, CancellationToken.None);
                string to = Path.Combine(dir, "far", "dst", "movie.mkv");
                check(!File.Exists(from) && File.Exists(to) && File.ReadAllBytes(to).SequenceEqual(data) &&
                      Math.Abs((File.GetLastWriteTime(to) - when).TotalSeconds) < 2 && !Directory.EnumerateFiles(Path.GetDirectoryName(to), "*.spacetide-part").Any(),
                    "organize: the copy path - copied, compared, named, the original removed; same bytes and date, no temporary file left");
                OrganizeRun.Undo(log, progress, CancellationToken.None, out problems);
                check(problems.Count == 0 && File.Exists(from) && !File.Exists(to) && File.ReadAllBytes(from).SequenceEqual(data),
                    "organize: undo of a copy to another drive copies it back the same way");
            }
            finally { OrganizeRun.ForceCopyForTests = false; }

            // 3. changed after the preview: skipped, not guessed
            string late = Path.Combine(dir, "late"), kept = Path.Combine(late, "kept");
            string c = Path.Combine(late, "c.txt");
            Write(c, "small");
            plan = Organizer.Move(new[] { Of(c) }, new MoveRule { Destination = kept }, ClashMode.AddNumber, Real());
            File.AppendAllText(c, " - and longer now");
            log = OrganizeRun.Apply(plan, "test late", progress, CancellationToken.None);
            check(log == null && File.Exists(c) && plan.Steps[0].Status == StepStatus.Failed && plan.Steps[0].Note.Contains("changed"),
                "organize: a file that changed after the preview is skipped, with the reason (" + plan.Steps[0].Note + ")");
            string taken = Path.Combine(late, "d.txt"), fine = Path.Combine(late, "e.txt");
            Write(taken, "d");
            Write(fine, "e");
            plan = Organizer.Move(new[] { Of(taken), Of(fine) }, new MoveRule { Destination = kept }, ClashMode.AddNumber, Real());
            Write(Path.Combine(kept, "d.txt"), "someone else's");
            log = OrganizeRun.Apply(plan, "test taken", progress, CancellationToken.None);
            check(File.ReadAllText(Path.Combine(kept, "d.txt")) == "someone else's" && File.Exists(taken) && plan.Steps[0].Status == StepStatus.Failed &&
                  log != null && File.Exists(Path.Combine(kept, "e.txt")) && plan.Steps[1].Status == StepStatus.Done,
                "organize: a name taken where a file goes after the preview is never overwritten; the other file is moved");

            // 4. a folder's files, as they are on disk: its own or with its sub folders, by name, never Windows' hidden folders
            string fold = Path.Combine(dir, "folder");
            Write(Path.Combine(fold, "a.jpg"), "a");
            Write(Path.Combine(fold, "b.txt"), "b");
            Write(Path.Combine(fold, "sub", "c.JPG"), "c");
            Write(Path.Combine(fold, "hid", "d.jpg"), "d");
            File.SetAttributes(Path.Combine(fold, "hid"), FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);
            string Names(List<Source> l) => string.Join(",", l.Select(x => x.Path.Substring(fold.Length + 1)).OrderBy(x => x));
            var own = Organizer.FilesIn(fold, false, "", 100, out bool more, CancellationToken.None);
            check(Names(own) == "a.jpg,b.txt" && !more && own.First(x => x.Name == "a.jpg").Kind == FileCategory.Images,
                "organize: a folder's own files, with their kinds (" + Names(own) + ")");
            var deep = Organizer.FilesIn(fold, true, "", 100, out more, CancellationToken.None);
            check(Names(deep) == @"a.jpg,b.txt,sub\c.JPG", "organize: with its sub folders, but not into a hidden system folder (" + Names(deep) + ")");
            var jpgs = Organizer.FilesIn(fold, true, "*.jpg", 100, out more, CancellationToken.None);
            check(Names(jpgs) == @"a.jpg,sub\c.JPG", "organize: only the files a filter such as *.jpg picks (" + Names(jpgs) + ")");
            var one = Organizer.FilesIn(fold, true, "", 1, out more, CancellationToken.None);
            check(one.Count == 1 && more, "organize: at most as many files as asked, and it says there were more");

            string[] locations = { fold, Path.Combine(fold, "sub") };
            var across = Organizer.FilesIn(locations, false, "*.jpg", 100, out more, CancellationToken.None);
            check(!more && Names(across) == @"a.jpg,sub\c.JPG", "organize: shallow selection includes both picked folders");
            var recursive = Organizer.FilesIn(locations, true, "*.jpg", 100, out more, CancellationToken.None);
            check(!more && Names(recursive) == @"a.jpg,sub\c.JPG", "organize: recursive selection lists an overlapping subfolder only once");
            var capped = Organizer.FilesIn(locations, false, "*.jpg", 1, out more, CancellationToken.None);
            check(capped.Count == 1 && more, "organize: one result limit applies across all picked locations");

            var runs = OrganizeRun.History();
            check(runs.Count >= 3 && runs.Any(r => r.Undone) && runs.Any(r => !r.Undone && r.Files > 0), $"organize: the runs are listed for undo, the undone ones marked ({runs.Count} runs)");
        }

        static void UndoHistory(string dir, Action<bool, string> check)
        {
            string savedData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            int savedLimit = OrganizeRun.HistoryLimit;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", dir);
            try
            {
                Directory.CreateDirectory(OrganizeRun.LogFolder);
                var started = new DateTime(2026, 1, 1);
                string Add(int minute, bool undone = false)
                {
                    string file = OrganizeRun.NewLogFile(started.AddMinutes(minute));
                    if (undone) file = Path.ChangeExtension(file, ".undone");
                    File.WriteAllText(file, $"# Run {minute}\r\nmove\told\tnew\t3\t1\t1\t1\r\n");
                    return file;
                }
                string oldest = Add(0), legacy = Path.Combine(OrganizeRun.LogFolder, "legacy.log");
                File.WriteAllText(legacy, "# Legacy\r\n");
                for (int i = 1; i < 107; i++) Add(i, undone: (i % 2) == 0);
                var files = OrganizeRun.HistoryFiles();
                var older = OrganizeRun.ReadHistoryRun(files[11]);
                check(files.Count == 108 && older.Title == "Run 96" && older.Undone && files.Contains(oldest),
                    "undo history: more than 100 runs are indexed newest first across active and undone records");
                OrganizeRun.HistoryLimit = 100;
                using (File.Open(oldest, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    check(!OrganizeRun.TrimHistory() && File.Exists(oldest) && OrganizeRun.ReadHistoryRun(oldest).Unavailable,
                        "undo history: an open log survives retention and an unreadable row is reported individually");
                check(OrganizeRun.TrimHistory() && !File.Exists(oldest) && File.Exists(legacy) && OrganizeRun.HistoryFiles().Count == 101,
                    "undo history: retention keeps the newest 100 runs and preserves other files");

                string original = Path.Combine(dir, "original.txt"), replacement = Path.Combine(dir, "replacement.txt");
                File.WriteAllText(replacement, "new");
                string unverified = OrganizeRun.NewLogFile(started.AddDays(1));
                File.WriteAllText(unverified, $"# Old run\r\nmove\t{original}\t{replacement}\t3\r\n");
                check(OrganizeRun.Undo(unverified, new OrganizeRun.Progress(), default, out var problems) == 0 &&
                    problems.Count == 1 && !File.Exists(original) && File.ReadAllText(replacement) == "new",
                    "undo history: a size-only record cannot move an unverified file");
            }
            finally
            {
                OrganizeRun.HistoryLimit = savedLimit;
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", savedData);
            }
        }
    }
}
