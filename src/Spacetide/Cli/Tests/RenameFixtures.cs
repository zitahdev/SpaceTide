using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;
using Spacetide.UI;

namespace Spacetide.Cli
{
    /// <summary>
    /// The Rename page's engine: the rules on single names, plans on made-up folders (names taken, chains, rings,
    /// numbering, protected places), the list as it follows the disk, the letter-by-letter comparison - and then real
    /// renames and undos inside the test folder only, both through the open folder and the plain way.
    /// </summary>
    static class RenameFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- the Rename page --");
            Rules(check);
            Plans(check);
            var filtered = Some(@"C:\Example", new[] { "one.txt", "kept.txt", "two.txt" });
            var plan = RenamePlan.Make(filtered, new[] { new Rule(RuleKind.Name) { Text = "kept" } },
                ClashMode.Skip, included: new[] { 0, 2 });
            check(plan.Ready == 0 && plan.Taken == 2 && plan.State[1] == FileState.Unchanged,
                "filtered Rename keeps hidden names reserved and cannot rename hidden files");
            plan = RenamePlan.Make(filtered, new[] { new Rule(RuleKind.Number) }, ClashMode.Skip, included: new[] { 0, 2 });
            check(plan.Ready == 2 && plan.NewName[0] == "one 1.txt" && plan.NewName[1] == null && plan.NewName[2] == "two 2.txt",
                "filtered Rename numbering follows visible files without a gap");
            var number = new RuleSet.Example(1);
            plan.ShowSteps(2, new[] { 0, 2 }, number);
            check(number.After[0] == plan.NewName[2], "the editor example follows the numbering of the filtered batch");
            StepExamples(check);
            Lists(check);
            Differences(check);
            Directory.CreateDirectory(dir);
            PresetsAndProtection(dir, check);
            OnDisk(Path.Combine(dir, "disk"), check, plain: false);
            OnDisk(Path.Combine(dir, "plain"), check, plain: true);
            FoldersOnDisk(check);
        }

        static void PresetsAndProtection(string dir, Action<bool, string> check)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string game = Path.Combine(programs, @"Example\Game");
            var apps = new[] { (game + "\\", "Example") };
            string addons = Path.Combine(game, @"Interface\AddOns");
            var checkFolder = Safety.RenameFolderCheck(apps);
            check(checkFolder(programs) != null && checkFolder(game) != null &&
                checkFolder(Path.GetDirectoryName(game)) != null &&
                checkFolder(addons) == null && Safety.CannotRenameFile(Path.Combine(addons, "addon.txt")) == null &&
                Safety.CannotOrganize(Path.Combine(addons, "addon.txt"), apps) != null,
                "rename keeps installation roots and ancestors in place but permits add-ons without changing Move");
            check(Safety.CannotRenameFolder(desktop) != null && Safety.CannotRenameFolder(Path.Combine(desktop, "Example")) == null &&
                Safety.CannotRenameFile(Path.Combine(desktop, "notes.txt")) == null && Safety.CannotRenameFile(Path.Combine(Safety.WindowsDir, "sample.dll")) != null &&
                Safety.CannotRenameFile(@"C:\pagefile.sys") != null && Safety.CannotRenameFolder(@"C:\") != null,
                "Desktop contents may be renamed, the Desktop, Windows files, managed names and drive roots may not");
            var original = Wsl.Pretend;
            try
            {
                Wsl.Pretend = new List<WslDistro> { new WslDistro { Name = "Test", DiskFile = addons + @"\linux.vhdx" } };
                var list = RenameList.Empty.With(new[] { Folder(addons, "addon.txt", "linux.vhdx") }, true, Safety.CannotRenameFile);
                var plan = RenamePlan.Make(list, new[] { new Rule(RuleKind.Number) }, ClashMode.Skip);
                check(plan.Protected == 1 && plan.Ready == 1 && plan.State[Array.IndexOf(list.Name, "linux.vhdx")] == FileState.Protected,
                    "a registered disk in an eligible folder is protected individually");
            }
            finally { Wsl.Pretend = original; }

            var settings = new Settings();
            var rules = new[] {
                new Rule(RuleKind.Replace) { Text = @"^(\d+)[=|_]", With = " $1 — \r\n", MatchCase = true, Pattern = true, WholeName = true, KeepSpaces = true },
                new Rule(RuleKind.Number) { Start = 45, Digits = 4, PerFolder = true, AtEnd = true, With = " " },
                new Rule(RuleKind.Date) { Of = DateOf.Taken, On = false },
                new Rule(RuleKind.Extension) { Case = CaseMode.Keep, FromExtensions = "jpg; jpeg", Text = "png" },
                new Rule(RuleKind.Remove) { Count = 7 }
            };
            var preset = new RenamePreset("Photos_été = 1", rules);
            settings.RenamePresets.Add(preset.Name, preset);
            string file = Path.Combine(dir, "rename.ini");
            File.WriteAllLines(file, settings.Entries().Select(kv => kv.Key + "=" + kv.Value)
                .Concat(new[] { "RenamePreset.damaged=!", "RenamePreset.cut=" + preset.Value.Substring(0, 16) }));
            var read = Settings.Read(file);
            var saved = read.RenamePresets["PHOTOS_ÉTÉ = 1"];
            var copy = saved.CopyRules();
            check(saved.Value == preset.Value && read.RenamePresets.Count == 1 && copy.Length == 5 && copy[0].Text == rules[0].Text &&
                copy[0].With == rules[0].With && copy[0].MatchCase && copy[0].Pattern && copy[0].KeepSpaces && copy[0].WholeName &&
                copy[1].AtEnd && copy[1].PerFolder && copy[1].Start == 45 && copy[1].Digits == 4 && copy[1].With == " " &&
                !copy[2].On && copy[2].Of == DateOf.Taken && copy[3].Case == CaseMode.Keep && copy[3].FromExtensions == "jpg; jpeg" &&
                copy[4].Count == 7, "rename presets survive settings reload with order, spacing, switches and options intact beside damaged entries");
            copy[0].Text = "changed";
            check(saved.CopyRules()[0].Text == rules[0].Text, "editing an inserted rule leaves its preset unchanged");
        }

        static void StepExamples(Action<bool, string> check)
        {
            var list = ListOf(Folder(@"C:\One", "a.jpg", "b.jpg"), Folder(@"C:\Two", "c.jpg", "d.jpg", "e.jpg"));
            list.Flags[2] |= FileFlags.Protected;
            var included = new[] { 0, 2, 3, 4 };
            var rules = new[]
            {
                new Rule(RuleKind.Replace) { Text = "d", With = "report.v2" },
                new Rule(RuleKind.Tidy) { On = false },
                new Rule(RuleKind.Add),
                new Rule(RuleKind.Number),
                new Rule(RuleKind.Number) { AtEnd = false, PerFolder = true },
                new Rule(RuleKind.Extension) { Case = CaseMode.Upper },
                new Rule(RuleKind.Replace) { WholeName = true, Text = ".JPG", With = ".jpeg" },
            };
            var plan = RenamePlan.Make(list, rules, ClashMode.AddNumber, included: included);
            var example = new RuleSet.Example(rules.Length);
            plan.ShowSteps(3, included, example);
            check(example.FailedAt == -1 && example.After.SequenceEqual(new[] { "report.v2.jpg", null, null, "report.v2 2.jpg",
                "1 report.v2 2.jpg", "1 report.v2 2.JPG", "1 report.v2 2.jpeg" }) && example.After.Last() == plan.NewName[3],
                "rule steps preserve dots, skip disabled and empty rules and number eligible files across folders and within each");

            var missing = new RuleSet.Example(3);
            RuleSet.Compile(new[] { rules[0], new Rule(RuleKind.Date) { Of = DateOf.Taken }, rules[3] })
                .Apply("d.jpg", 0, 0, FileTags.None, "Two", 0, 1, 0, 1, out missing.Error, false, missing);
            check(missing.After[0] == "report.v2.jpg" && missing.FailedAt == 1 && missing.Error != null && missing.After[2] == null,
                "a missing date stops the example at the right rule");
        }

        static void FoldersOnDisk(Action<bool, string> check)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "SpaceTide-folder-rename-" + Guid.NewGuid().ToString("N"));
            string outer = Path.Combine(root, "draft.v1");
            string inner = Path.Combine(outer, "draft.inner");
            string file = Path.Combine(inner, "draft.txt");
            string hidden = Path.Combine(inner, "draft-keep.csv");
            string empty = Path.Combine(root, "draft.empty");
            Directory.CreateDirectory(inner);
            Directory.CreateDirectory(empty);
            try
            {
                File.WriteAllText(file, "selected");
                File.WriteAllText(hidden, "filtered out");
                var paths = new[] { outer, inner, file, hidden, empty };
                var payload = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths);
                var pasted = UI.Views.V.ClipboardPaths(payload, typing: true);
                check(pasted.SequenceEqual(paths), "rename: Explorer's file drop format passes through Ctrl+V even with a text field focused");

                var list = UI.Views.RenameView.Added(RenameList.Empty, pasted, Array.Empty<string>(), false, null, default,
                    allowDirectories: true);
                check(list.Count == 5 && list.IsDirectory(0) && list.IsDirectory(1) && !list.IsDirectory(2) &&
                    list.IsDirectory(4) && list.PathOf(4) == empty, "rename: one pasted batch shows file, folder and empty-folder rows");

                var extension = RenamePlan.Make(list, new[] { new Rule(RuleKind.Extension) { Case = CaseMode.Keep, Text = "bak" } }, ClashMode.Skip);
                check(extension.DirectoriesReady == 0 && extension.Ready == 2 && extension.NewName[2] == "draft.bak",
                    "rename: the extension rule applies to files and leaves dotted folder names alone");
                var example = new RuleSet.Example(1);
                extension.ShowSteps(0, null, example);
                check(example.After[0] == "draft.v1", "the preview steps also leave a dotted folder's extension alone");

                var rules = new[] { new Rule(RuleKind.Replace) { Text = "draft", With = "final" } };
                var plan = RenamePlan.Make(list, rules, ClashMode.Skip, included: new[] { 0, 1, 2, 4 });
                string log = RenameRun.Apply(plan, "Folder rename fixture", new OrganizeRun.Progress(), default);
                string newOuter = Path.Combine(root, "final.v1"), newInner = Path.Combine(newOuter, "final.inner");
                string newFile = Path.Combine(newInner, "final.txt"), stillHidden = Path.Combine(newInner, "draft-keep.csv");
                check(log != null && Directory.Exists(Path.Combine(root, "final.empty")) && !Directory.Exists(outer) &&
                    File.Exists(newFile) && File.Exists(stillHidden) && !File.Exists(Path.Combine(newInner, "final-keep.csv")),
                    "rename: nested file and folder renames run deepest first and respect the name filter");

                var after = list.Renamed(plan);
                check(after.PathOf(2) == newFile && after.PathOf(3) == stillHidden, "rename: applied rows follow the new folder locations");
                if (log != null)
                {
                    int undone = OrganizeRun.Undo(log, new OrganizeRun.Progress(), default, out var problems);
                    var refreshed = after.With(after.ReadCurrent(null, default), false, null);
                    check(undone == 4 && problems.Count == 0 && File.Exists(file) && File.Exists(hidden) && Directory.Exists(empty) &&
                        refreshed.PathOf(2) == file && refreshed.PathOf(3) == hidden && refreshed.Flags[2] == FileFlags.None,
                        "rename: Undo restores folder names before their descendants and refreshes the mixed queue");
                }

                string replaced = Path.Combine(root, "replaced"), original = Path.Combine(root, "original");
                Directory.CreateDirectory(replaced);
                var replacement = UI.Views.RenameView.Added(RenameList.Empty, new[] { replaced }, Array.Empty<string>(), false, null, default,
                    allowDirectories: true);
                var replacementPlan = RenamePlan.Make(replacement, new[] { new Rule(RuleKind.Add) { Text = "new-" } }, ClashMode.Skip);
                Directory.Move(replaced, original);
                Directory.CreateDirectory(replaced);
                check(RenameRun.Apply(replacementPlan, "Replaced folder fixture", new OrganizeRun.Progress(), default) == null &&
                    Directory.Exists(replaced) && Directory.Exists(original), "rename: a folder replaced after preview is left in place");
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        // ------------------------------------------------------------------ helpers

        static long Day(int y, int m, int d) => new DateTime(y, m, d, 12, 0, 0, DateTimeKind.Local).ToUniversalTime().ToFileTimeUtc();

        static FolderEntry E(string name, long size = 100, long modified = 0, uint attributes = 0x20) =>
            new FolderEntry { Name = name, Size = size, Modified = modified == 0 ? Day(2024, 7, 15) : modified, Attributes = attributes };

        /// <summary>A made-up folder: these are its files, all of them in the list.</summary>
        static FolderRead Folder(string path, params string[] files) => new FolderRead { Path = path, Entries = files.Select(f => E(f)).ToList() };

        static RenameList ListOf(params FolderRead[] folders) => RenameList.Empty.With(folders, addFiles: true, null);

        /// <summary>A list of some files of a folder that also holds others (which keep their names).</summary>
        static RenameList Some(string folder, string[] listed, params string[] others) =>
            RenameList.Empty.Plus(listed.Select(n => folder + "\\" + n), int.MaxValue, out _)
                      .With(new[] { new FolderRead { Path = folder, Entries = listed.Concat(others).Select(n => E(n)).ToList() } }, addFiles: false, null);

        static string One(string name, params Rule[] rules) =>
            RuleSet.Compile(rules).Apply(name, Day(2024, 7, 15), Day(2023, 12, 31), null, "Holiday", 4, 12, 1, 3, out _);

        static string Names(RenamePlan p) => string.Join(", ", Enumerable.Range(0, p.List.Count).Select(i => p.NewName[i] ?? "=" + p.List.Name[i]));

        // ------------------------------------------------------------------ rules

        static void Rules(Action<bool, string> check)
        {
            check(One("Copy of Report.docx", new Rule(RuleKind.Replace) { Text = "copy of " }) == "Report.docx",
                "rename: Replace finds text in any case and takes it out, the extension stays");
            check(One("Copy of Report.docx", new Rule(RuleKind.Replace) { Text = "copy of ", MatchCase = true }) == "Copy of Report.docx",
                "rename: ... or only with the same capitals, if asked");
            check(One("Report (1).docx", new Rule(RuleKind.Replace) { Text = "(1)" }) == "Report.docx", "rename: what a replacement leaves at the end (a space) is tidied");
            check(One("IMG_20240715_1432.jpg", new Rule(RuleKind.Replace) { Text = @"IMG_(\d{4})(\d\d)(\d\d)_", With = "$1-$2-$3 ", Pattern = true }) == "2024-07-15 1432.jpg",
                "rename: a pattern can reuse what it found ($1-$2-$3)");
            var broken = RuleSet.Compile(new[] { new Rule(RuleKind.Add) { Text = "x" }, new Rule(RuleKind.Replace) { Text = "[unclosed", Pattern = true } });
            check(broken.Problem != null && broken.ProblemRule == 1, "rename: a pattern that is not valid is a problem that names its rule, not an error");
            check(One("a.txt", new Rule(RuleKind.Add) { Text = "New " }) == "New a.txt" && One("a.txt", new Rule(RuleKind.Add) { Text = " old", AtEnd = true }) == "a old.txt",
                "rename: Add puts text before the name or after it (before the extension)");
            check(One("IMG_1234.jpg", new Rule(RuleKind.Remove) { Count = 4 }) == "1234.jpg" && One("IMG_1234.jpg", new Rule(RuleKind.Remove) { Count = 2, AtEnd = true }) == "IMG_12.jpg" &&
                  One("ab.jpg", new Rule(RuleKind.Remove) { Count = 9 }) == ".jpg",
                "rename: Remove takes characters from the start or the end of the name, never from the extension");
            check(One("a.txt", new Rule(RuleKind.Number)) == "a 05.txt", "rename: Number adds the file's number after the name, with digits enough for all 12 (" + One("a.txt", new Rule(RuleKind.Number)) + ")");
            check(One("a.txt", new Rule(RuleKind.Number) { AtEnd = false, With = "-", Start = 100, Digits = 5 }) == "00104-a.txt", "rename: ... or before it, from any start, with the digits asked for");
            check(One("a.txt", new Rule(RuleKind.Number) { PerFolder = true }) == "a 2.txt", "rename: ... or counted in each folder from the start (the 2nd of 3 here)");
            check(One("a.txt", new Rule(RuleKind.Date)) == "2024-07-15 a.txt" && One("a.txt", new Rule(RuleKind.Date) { Text = "yyyy/MM HH:mm", AtEnd = true, With = "_" }) == "a_2024-07 12-00.txt",
                "rename: Date adds the day the file was last changed; a format never brings in a \\ / or :");
            check(RuleSet.Compile(new[] { new Rule(RuleKind.Date) { Text = "%" } }).Problem != null, "rename: a date format that cannot be used is a problem, not an error");
            check(One("a.txt", new Rule(RuleKind.Date) { Of = DateOf.Made }) == "2023-12-31 a.txt", "rename: ... or the day the file was made");
            check(One("IMG_20240715_1432.jpg", new Rule(RuleKind.Replace) { Text = @"/^img_(\d+)_/", With = "$1 " }) == "20240715 1432.jpg" &&
                  One("a b.txt", new Rule(RuleKind.Replace) { Text = "/", With = "x" }) == "a b.txt",
                "rename: text to find written /between slashes/ is a regular expression without being ticked as one; a lone slash is just text no name has");
            check(One("a  b   c.txt", new Rule(RuleKind.Replace) { Text = "z" }) == "a  b   c.txt" && One("a  b_c.txt", new Rule(RuleKind.Replace) { Text = "_", With = "  " }) == "a b c.txt" &&
                  One("xaxbx.txt", new Rule(RuleKind.Replace) { Text = "X", With = "long " }) == "long along blong.txt" && One("aXbxc.txt", new Rule(RuleKind.Replace) { Text = "x", MatchCase = true }) == "aXbc.txt",
                "rename: a name Replace does not touch keeps its spaces as they are; one it does has them tidied; longer and shorter replacements both fit");
            check(ReferenceEquals(RuleSet.Compile(new[] { new Rule(RuleKind.Replace) { Text = "zzz" }, new Rule(RuleKind.Case) { Case = CaseMode.Lower }, new Rule(RuleKind.Extension) })
                      .Apply("already lower.jpg", 0, 0, null, "f", 0, 1, 0, 1, out _), "already lower.jpg"),
                "rename: a name the rules leave as it is costs no new string");
            check(!RuleSet.Compile(new[] { new Rule(RuleKind.Name) { Text = "{name} x" } }).Numbers && RuleSet.Compile(new[] { new Rule(RuleKind.Name) { Text = "{name} {n:3}" } }).Numbers,
                "rename: {name} is not taken for a number, {n:3} is");
            check(One("hello WORLD.TXT", new Rule(RuleKind.Case) { Case = CaseMode.Title }) == "Hello World.TXT" && One("hello WORLD.txt", new Rule(RuleKind.Case) { Case = CaseMode.Sentence }) == "Hello world.txt" &&
                  One("Hello.txt", new Rule(RuleKind.Case) { Case = CaseMode.Upper }) == "HELLO.txt",
                "rename: Case changes the letters of the name, not of the extension");
            check(One("a.JPG", new Rule(RuleKind.Extension)) == "a.jpg" && One("a.jpg", new Rule(RuleKind.Extension) { Case = CaseMode.Upper }) == "a.JPG" &&
                  One("a.jpeg", new Rule(RuleKind.Extension) { Case = CaseMode.Keep, Text = ".jpg" }) == "a.jpg" && One("a.jpeg", new Rule(RuleKind.Extension) { Case = CaseMode.Keep, Text = "" }) == "a.jpeg",
                "rename: Extension makes it lower or upper case, or another one; an empty new one changes nothing");
            var jpeg = new Rule(RuleKind.Extension) { Case = CaseMode.Keep, FromExtensions = ".jpeg; jpe", Text = "jpg" };
            check(One("a.JPEG", jpeg) == "a.jpg" && One("a.jpe", jpeg) == "a.jpg" && One("a.jpeg.bak", jpeg) == "a.jpeg.bak" &&
                  One("a.pjpeg", jpeg) == "a.pjpeg" && One("a.png", jpeg) == "a.png" && One("a", jpeg) == "a" && One(".jpeg", jpeg) == ".jpeg",
                "rename: Extension replaces only the listed extensions, matching the entire extension in any case");
            check(One("a.tmp", new Rule(RuleKind.Extension) { Case = CaseMode.Keep, Text = "jpeg" }, jpeg) == "a.jpg" &&
                  One("a.jpeg", jpeg, new Rule(RuleKind.Extension) { Case = CaseMode.Upper }) == "a.JPG",
                "rename: scoped extension replacement sees extensions from earlier rules and passes its result to later rules");
            check(RuleSet.Compile(new[] { new Rule(RuleKind.Extension) { Case = CaseMode.Keep, FromExtensions = ".;", Text = "jpg" } }).Problem != null &&
                  One("a", new Rule(RuleKind.Extension) { Case = CaseMode.Keep, Text = "jpg" }) == "a.jpg",
                "rename: a nonempty extension list must contain an extension, and a blank list still applies to every file");
            check(One("Copy of holiday_photos.v2 (1).zip", new Rule(RuleKind.Tidy)) == "holiday photos v2.zip" && One("Report - Copy (2).docx", new Rule(RuleKind.Tidy)) == "Report.docx",
                "rename: Tidy up - \"Copy of\", \" - Copy (2)\" and \" (1)\" go, dots and underscores become spaces (" + One("Copy of holiday_photos.v2 (1).zip", new Rule(RuleKind.Tidy)) + ")");
            check(One("IMG_7.JPG", new Rule(RuleKind.Name) { Text = "{date} {folder} {n} {ext}" }) == "2024-07-15 Holiday 05 JPG.JPG", "rename: New name fills in the placeholders the move dialog has");
            check(RuleSet.Compile(new[] { new Rule(RuleKind.Name) { Text = "{colour}" } }).Problem is string unknown && unknown.Contains("{artist}"), "rename: an unknown placeholder is a problem, and the message names those there are");
            // from the top, each on what the one before made of the name
            check(One("img_1.jpg", new Rule(RuleKind.Replace) { Text = "img_", With = "photo " }, new Rule(RuleKind.Case) { Case = CaseMode.Upper }, new Rule(RuleKind.Add) { Text = "x " }) == "x PHOTO 1.jpg" &&
                  One("img_1.jpg", new Rule(RuleKind.Add) { Text = "x " }, new Rule(RuleKind.Case) { Case = CaseMode.Upper }) == "X IMG_1.jpg",
                "rename: the rules run from the top, each on the result of the one before");
            check(One("a.txt", new Rule(RuleKind.Add) { Text = "x", On = false }, new Rule(RuleKind.Replace), new Rule(RuleKind.Add), new Rule(RuleKind.Remove) { Count = 0 }) == "a.txt" &&
                  RuleSet.Compile(new[] { new Rule(RuleKind.Replace), new Rule(RuleKind.Add) { Text = "x", On = false } }).IsEmpty,
                "rename: a rule switched off or not filled in does nothing");
            RegularExpressions(check);
            AdvancedExpressions(check);
        }

        // ------------------------------------------------------------------ regular expressions

        static Rule Rx(string find, string with, bool wholeName = false) => new Rule(RuleKind.Replace) { Text = find, With = with, Pattern = true, WholeName = wholeName };

        /// <summary>How the preview tells a name: [taken out or put in], &lt;group:text&gt; (x: the group is taken out), {the match}.</summary>
        static string Told(NamePart[] parts) => string.Concat(parts.Select(p =>
            p.Mark > 1 ? "<" + (p.Mark - 1) + (p.Changed ? "x" : "") + ":" + p.Text + ">" : p.Mark == 1 ? "{" + p.Text + "}" : p.Changed ? "[" + p.Text + "]" : p.Text));

        static void RegularExpressions(Action<bool, string> check)
        {
            check(One("holiday photo.jpg", Rx(@"^(\w+)", @"\U$1")) == "HOLIDAY photo.jpg" && One("JOHN SMITH.txt", Rx(@"^(\w+) (\w+)$", @"\u\L$2, \u\L$1")) == "Smith, John.txt" &&
                  One("my holiday.txt", Rx(@"(\w+)", @"\u$1")) == "My Holiday.txt" && One("ab.txt", Rx("(a)(b)", @"\U$1\E$2")) == "Ab.txt" && One("ABC.txt", Rx("(ABC)", @"\l$1")) == "aBC.txt",
                "rename: \\U and \\L put what follows in capitals or small letters until \\E, \\u and \\l the next letter only (JOHN SMITH to Smith, John)");
            check(One("IMG_2024.jpg", Rx(@"IMG_(?<year>\d{4})", "${year} photo")) == "2024 photo.jpg" && One("abc.txt", Rx("b", "($&)")) == "a(b)c.txt" &&
                  One("a.txt", Rx("(a)", "${1}0")) == "a0.txt" && One("a.txt", Rx("(a)", "$$1")) == "$1.txt" && One("ab.txt", Rx("a", "[$']")) == "[b]b.txt",
                "rename: the replacement reads as .NET reads it - a named group, the whole match ($&), ${1}0 for group 1 and a 0, $$ for a $ itself, the text after the match ($')");
            string Problem(string find, string with) => RuleSet.Compile(new[] { Rx(find, with) }).Problem;
            check(Problem("(a)", "$2")?.Contains("$2") == true && Problem("(a)", "$10")?.Contains("$10") == true && Problem("(a)", "${year}") != null && Problem("x", "$1") != null &&
                  Problem("(a)", "$1") == null && Problem("(?<year>a)", "${year}") == null && Problem("(a)", "$$2") == null && Problem("(a)", "$&$0") == null &&
                  RuleSet.Compile(new[] { new Rule(RuleKind.Replace) { Text = "a", With = "$2" } }).Problem == null && One("a.txt", new Rule(RuleKind.Replace) { Text = "a", With = "$2" }) == "$2.txt",
                "rename: a $2 the pattern has no group for is a problem that says so (\"" + Problem("(a)", "$2") + "\"), not \"$2\" in every name; plain text keeps its $");
            check(Problem("(abc", "x")?.Contains("( is never closed") == true, "rename: a pattern that cannot be used says why in plain words (\"" + Problem("(abc", "x") + "\")");
            // with the extension
            check(One("Report.JPEG", Rx(@"\.jpe?g$", ".jpg", wholeName: true)) == "Report.jpg" && One("Report.JPEG", Rx(@"\.jpe?g$", ".jpg")) == "Report.JPEG" &&
                  One("song.MP3", Rx(@"^(.+)\.(\w+)$", "$2 - $1", wholeName: true)) == "MP3 - song" && One("a.tar.gz", new Rule(RuleKind.Replace) { Text = ".tar.gz", With = ".tgz", WholeName = true }) == "a.tgz" &&
                  One("Report.JPEG", Rx(@"\.jpeg$", ".jpg", wholeName: true), new Rule(RuleKind.Case) { Case = CaseMode.Upper }) == "REPORT.jpg" &&
                  ReferenceEquals(RuleSet.Compile(new[] { Rx("zzz", "y", wholeName: true) }).Apply("x.txt", 0, 0, null, "f", 0, 1, 0, 1, out _), "x.txt"),
                "rename: with \"Include extension\" a pattern sees the whole name - its $ is the end of the extension, which it can change like the rest; the rules after it see the new parts; a name it leaves alone stays as it was");
            // the preview: each group in its colour, in the old name and where it went
            bool Explained(RuleSet set, string name, out string before, out string after)
            {
                string made = set.Apply(name, 0, 0, null, "f", 0, 1, 0, 1, out _);
                bool told = set.Explain(name, made, out var b, out var a);
                before = told ? Told(b) : "";
                after = told ? Told(a) : "";
                return told && string.Concat(b.Select(p => p.Text)) == name && string.Concat(a.Select(p => p.Text)) == made;
            }
            var swap = RuleSet.Compile(new[] { Rx("^(.+) - (.+)$", "$2 - $1") });
            var lisbon = RuleSet.Compile(new[] { Rx(@"^IMG_(\d{4})(\d\d)(\d\d)_", "$1-$2-$3 Lisbon ") });
            bool swapped = Explained(swap, "Artist - Title.mp3", out string b1, out string a1);
            bool dated = Explained(lisbon, "IMG_20241106_184212.jpg", out string b2, out string a2);
            check(swapped && b1 == "<1:Artist>[ - ]<2:Title>.mp3" && a1 == "<2:Title>[ - ]<1:Artist>.mp3" &&
                  dated && b2 == "[IMG_]<1:2024><2:11><3:06>[_]184212.jpg" && a2 == "<1:2024>[-]<2:11>[-]<3:06>[ Lisbon ]184212.jpg",
                "rename's preview tells where each part of a new name came from: each group in its color in both names, what the match takes out and what the replacement puts in (" + b2 + " to " + a2 + ")");
            check(Explained(RuleSet.Compile(new[] { Rx(@"^(IMG)_(\d+)", "$2") }), "IMG_123.jpg", out string b3, out string a3) && b3 == "<1x:IMG>[_]<2:123>.jpg" && a3 == "<2:123>.jpg" &&
                  Explained(RuleSet.Compile(new[] { Rx(@"^(\w+)", @"\U$1") }), "holiday photo.jpg", out _, out string a4) && a4 == "<1:HOLIDAY> photo.jpg" &&
                  Explained(RuleSet.Compile(new[] { Rx("b", "($&)") }), "abc.txt", out string b5, out string a5) && b5 == "a{b}c.txt" && a5 == "a[(]{b}[)]c.txt" &&
                  Explained(RuleSet.Compile(new[] { Rx("^IMG_", ""), new Rule(RuleKind.Extension) }), "IMG_1.JPG", out string b6, out string a6) && b6 == "[IMG_]1.[JPG]" && a6 == "1.[jpg]" &&
                  Explained(RuleSet.Compile(new[] { Rx(@"\.jpeg$", ".jpg", wholeName: true) }), "a.jpeg", out string b7, out string a7) && b7 == "a[.jpeg]" && a7 == "a[.jpg]",
                "... a group the replacement does not use is marked and taken out; letters it changes keep their group's color; the whole match ($&) has one too; an Extension rule beside it, or the extension searched too, are told as well");
            check(!RuleSet.Compile(new[] { Rx("a", "b"), new Rule(RuleKind.Add) { Text = "x" } }).Explain("a.txt", "xb.txt", out _, out _) &&
                  !RuleSet.Compile(new[] { new Rule(RuleKind.Replace) { Text = "a", With = "b" } }).Explain("a.txt", "b.txt", out _, out _) &&
                  !swap.Explain("Artist - Title.mp3", "Title - Artist (2).mp3", out _, out _) &&
                  !RuleSet.Compile(new[] { Rx("_", "  ") }).Explain("a_b.txt", "a b.txt", out _, out _),
                "... and where it cannot tell it - more rules, plain text, a number added because the name was taken, spaces tidied - the preview compares letter by letter instead");
        }

        static void AdvancedExpressions(Action<bool, string> check)
        {
            var cases = new[]
            {
                ("2026_Trip_RAW.jpg", @"^(?<year>\d{4})_(?<title>.+?)(?=_RAW\.jpg$)_RAW(?=\.jpg$)", "${title} - ${year}"),
                ("take-take-final.jpg", @"\b(?<word>\p{L}+)-\k<word>(?=-)", "${word}"),
                ("AB-ab.jpg", @"(?-i:(?<upper>[A-Z]+))-(?-i:[a-z]+)", "${upper}_matched"),
                ("draft 12.jpg", @"^(?<draft>draft )?(?<id>\d+)(?(draft)(?=\.jpg$)|_final)", "item-${id}"),
                ("A12xx.jpg", @"^(?>[A-Z]+)(?<D>\d)+(?=x)", "last-${D}"),
                ("AA BB.jpg", @"^(?<open>A)+ (?<-open>B)+(?(open)(?!))", "balanced"),
                ("AlphaBeta.JPG", @"(?<=[a-z])(?=[A-Z][a-z])", "  "),
                ("file.txt", @"(file)", "${01}-$01-$$"),
                ("a.txt", @"(?<1000000000>a)", "$1000000000-${01000000000}"),
                ("aa.txt", @"(?<2>a)(?<7>z)?", "[$+][$&]"),
                ("ab.txt", @"(?=(?<next>b))", "[$\u0060][$'][${next}][$_]"),
            };
            foreach (var (name, pattern, replacement) in cases)
            {
                var rule = Rx(pattern, replacement, wholeName: true);
                rule.KeepSpaces = true;
                var set = RuleSet.Compile(new[] { rule });
                string expected = System.Text.RegularExpressions.Regex.Replace(name, pattern, replacement,
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                string actual = set.Apply(name, 0, 0, null, "f", 0, 1, 0, 1, out var error);
                bool explained = set.Explain(name, actual, out var before, out var after);
                check(set.Problem == null && error == null && actual == expected && actual != name &&
                      explained && string.Concat(before.Select(p => p.Text)) == name && string.Concat(after.Select(p => p.Text)) == expected,
                    "rename: advanced regex and preview agree with .NET for " + pattern);
            }

            var bad = Rx("(x)", "$21474836470");
            var unclosed = Rx("(x)", "${name");
            check(RuleSet.Compile(new[] { bad }).Problem != null && RuleSet.Compile(new[] { unclosed }).Problem != null &&
                  One("x.txt", Rx("(x)", "$$\u007bname")) == "$\u007bname.txt",
                "rename: overflowing capture indices and incomplete references are flagged, with a literal escape available");
            var expanded = Rx("(?=x)", new string('y', 400));
            var expansion = RenamePlan.Make(ListOf(Folder(@"C:\D", "x.txt", new string('x', 240) + ".txt")), new[] { expanded }, ClashMode.Skip);
            check(expansion.Invalid == 2 && expansion.Note.Any(n => n != null && n.Contains("expands")) &&
                  expansion.Note.Any(n => n != null && n.Contains("255 characters")),
                "rename: Windows-length and excessive intermediate-expansion errors are reported separately");
            var nested = Rx("^((a|aa)+)+$", "matched");
            var names = ListOf(Folder(@"C:\D", "a.txt", new string('a', 110) + "!.txt"));
            var timeout = RenamePlan.Make(names, new[] { nested }, ClashMode.Skip);
            check(timeout.Problem?.Contains("too long") == true && !timeout.CanApply && timeout.Note.Contains(RuleSet.PatternTimedOut),
                "rename: a backtracking timeout blocks a partially previewed batch");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            bool stopped = false;
            try { RenamePlan.Make(names, new[] { nested }, ClashMode.Skip, cancelled.Token); }
            catch (OperationCanceledException) { stopped = true; }
            check(stopped, "rename: a cancelled preview stops before matching a slow pattern");
        }

        // ------------------------------------------------------------------ plans

        static void Plans(Action<bool, string> check)
        {
            var number = new[] { new Rule(RuleKind.Name) { Text = "Trip {n}" } };
            var twelve = ListOf(Folder(@"C:\D", Enumerable.Range(1, 12).Select(i => $"IMG_{i}.jpg").OrderBy(s => s, StringComparer.Ordinal).ToArray()));   // as NTFS lists them: 1, 10, 11, 12, 2 ...
            var p = RenamePlan.Make(twelve, number, ClashMode.AddNumber);
            check(p.Ready == 12 && p.NewName[0] == "Trip 01.jpg" && p.NewName[1] == "Trip 02.jpg" && p.NewName[11] == "Trip 12.jpg" && p.CanApply && p.Numbers,
                "rename: a folder's files join the list as File Explorer shows them (IMG_2 before IMG_10) and are numbered 01 to 12 in that order");

            p = RenamePlan.Make(Some(@"C:\D", new[] { "a.txt" }, "b.txt"), new[] { new Rule(RuleKind.Name) { Text = "b" } }, ClashMode.AddNumber);
            check(p.State[0] == FileState.Numbered && p.NewName[0] == "b (2).txt" && p.Ready == 1, "rename: a name taken by a file that is not in the list gets \" (2)\"");
            p = RenamePlan.Make(Some(@"C:\D", new[] { "a.txt" }, "b.txt"), new[] { new Rule(RuleKind.Name) { Text = "b" } }, ClashMode.Skip);
            check(p.State[0] == FileState.Taken && !p.CanApply, "rename: ... or the file is left out, if asked");
            p = RenamePlan.Make(Some(@"C:\D", new[] { "a.txt" }, "B.TXT", "b (2).txt"), new[] { new Rule(RuleKind.Name) { Text = "b" } }, ClashMode.AddNumber);
            check(p.NewName[0] == "b (3).txt", "rename: taken is taken in any case of the letters, and (2) being taken too, it is (3)");
            p = RenamePlan.Make(ListOf(Folder(@"C:\D", "one.txt", "two.txt", "three.txt")), new[] { new Rule(RuleKind.Name) { Text = "same" } }, ClashMode.AddNumber);
            check(Names(p) == "same.txt, same (2).txt, same (3).txt", "rename: files given the same name: the first gets it, the others (2), (3) (" + Names(p) + ")");
            p = RenamePlan.Make(ListOf(Folder(@"C:\D", "x.txt"), Folder(@"C:\E", "y.txt")), new[] { new Rule(RuleKind.Name) { Text = "same" } }, ClashMode.Skip);
            check(p.Ready == 2, "rename: the same name in two folders is no clash");

            p = RenamePlan.Make(ListOf(Folder(@"C:\D", "a.JPG")), new[] { new Rule(RuleKind.Extension) }, ClashMode.Skip);
            check(p.Ready == 1 && p.NewName[0] == "a.jpg", "rename: .JPG to .jpg is a rename of the same file, not a clash with itself");

            // a chain: 1 -> 2 while 2 -> 3: 2 has to go first
            var chain = ListOf(Folder(@"C:\D", "1.txt", "2.txt"));
            p = RenamePlan.Make(chain, new[] { new Rule(RuleKind.Replace) { Text = "2", With = "3" }, new Rule(RuleKind.Replace) { Text = "1", With = "2" } }, ClashMode.Skip);
            check(p.Ready == 2 && p.Order[0].SequenceEqual(new[] { 1, 0 }) && Names(p) == "2.txt, 3.txt", "rename: 1 -> 2 while 2 -> 3: 2 is renamed first, so 1 can take its name");
            // a ring: a <-> b
            var swap = new[] { new Rule(RuleKind.Replace) { Text = "a", With = "#" }, new Rule(RuleKind.Replace) { Text = "b", With = "a" }, new Rule(RuleKind.Replace) { Text = "#", With = "b" } };
            p = RenamePlan.Make(ListOf(Folder(@"C:\D", "a.txt", "b.txt", "c.txt")), swap.Concat(new[] { new Rule(RuleKind.Replace) { Text = "c", With = "d" } }).ToArray(), ClashMode.Skip);
            check(p.State[0] == FileState.Ring && p.State[1] == FileState.Ring && p.State[2] == FileState.Ready && p.Ready == 1 && p.Taken == 2,
                "rename: two files that would swap names are marked, not left waiting for ever; the others go ahead");
            // left out, so its own name stays taken: whoever wanted that name is settled again
            var cascade = Some(@"C:\D", new[] { "1.txt", "2.txt" }, "3.txt");
            var plusOne = new[] { new Rule(RuleKind.Replace) { Text = "2", With = "3" }, new Rule(RuleKind.Replace) { Text = "1", With = "2" } };
            p = RenamePlan.Make(cascade, plusOne, ClashMode.Skip);
            check(p.State[0] == FileState.Taken && p.State[1] == FileState.Taken && p.Ready == 0,
                "rename: a file left out keeps its name - so the file that was to take that name is left out too, not shown as fine");
            p = RenamePlan.Make(cascade, plusOne, ClashMode.AddNumber);
            check(Names(p) == "2.txt, 3 (2).txt" && p.Order[0].SequenceEqual(new[] { 1, 0 }), "rename: ... and with numbers added, both go: 2 becomes 3 (2), then 1 becomes 2 (" + Names(p) + ")");

            p = RenamePlan.Make(ListOf(Folder(@"C:\D", "x.txt", "y.txt")), new[] { new Rule(RuleKind.Replace) { Text = "x", With = "CON" }, new Rule(RuleKind.Replace) { Text = "y", With = "a<b" } }, ClashMode.AddNumber);
            check(p.State[0] == FileState.Invalid && p.State[1] == FileState.Invalid && p.Note[0] != null && p.Invalid == 2 && !p.CanApply, "rename: a name Windows refuses marks that file, with the reason");

            p = RenamePlan.Make(twelve, new[] { new Rule(RuleKind.Replace) { Text = "nothing like it" } }, ClashMode.AddNumber);
            check(p.Unchanged == 12 && !p.CanApply && p.Order[0] == null, "rename: files the rules do not change are left alone");
            p = RenamePlan.Make(twelve, new[] { new Rule(RuleKind.Replace) { Text = "(", Pattern = true }, new Rule(RuleKind.Add) { Text = "x" } }, ClashMode.AddNumber);
            check(p.Problem != null && p.ProblemRule == 0 && !p.CanApply && p.Unchanged == 12, "rename: a rule that cannot work stops the whole plan and says which rule");

            // what is never renamed: protected places, Windows' hidden files, files that are gone - and they leave no gap in the numbers
            var mixed = RenameList.Empty.Plus(new[] { @"C:\D\a.txt", @"C:\D\desktop.ini", @"C:\D\gone.txt", @"C:\D\b.txt", @"C:\Program Files\App\app.dll" }, int.MaxValue, out int added)
                .With(new[]
                {
                    new FolderRead { Path = @"C:\D", Entries = new List<FolderEntry> { E("a.txt"), E("desktop.ini", attributes: 0x26), E("b.txt") } },
                    new FolderRead { Path = @"C:\Program Files\App", Entries = new List<FolderEntry> { E("app.dll") }, Why = "inside Program Files" },
                }, addFiles: false, null);
            p = RenamePlan.Make(mixed, new[] { new Rule(RuleKind.Number) }, ClashMode.AddNumber);
            check(added == 5 && p.State[1] == FileState.Protected && p.State[2] == FileState.Gone && p.State[4] == FileState.Protected && p.NewName[0] == "a 1.txt" && p.NewName[3] == "b 2.txt" &&
                  p.Protected == 2 && p.Gone == 1,
                "rename: protected places, Windows' hidden files and files that are gone are left alone, and the numbers have no gap for them");

            var two = ListOf(Folder(@"C:\A", "x.jpg", "y.jpg", "z.jpg"), Folder(@"C:\B", "x.jpg"));
            p = RenamePlan.Make(two, new[] { new Rule(RuleKind.Name) { Text = "{folder}" }, new Rule(RuleKind.Number) { PerFolder = true } }, ClashMode.Skip);
            check(Names(p) == "A 1.jpg, A 2.jpg, A 3.jpg, B 1.jpg", "rename: numbered in each folder from the start, named after the folder (" + Names(p) + ")");

            // many files: the same answers from all cores as from one
            var many = ListOf(Enumerable.Range(0, 40).Select(f => Folder($@"C:\M\{f}", Enumerable.Range(0, 500).Select(i => $"IMG_{i:D4}.JPG").ToArray())).ToArray());
            var rules = new[] { new Rule(RuleKind.Replace) { Text = "img_", With = "Trip " }, new Rule(RuleKind.Number) { PerFolder = true }, new Rule(RuleKind.Extension) };
            p = RenamePlan.Make(many, rules, ClashMode.AddNumber);
            check(many.Count == 20000 && p.Ready == 20000 && p.NewName[0] == "Trip 0000 001.jpg" && p.NewName[19999] == "Trip 0499 500.jpg" && p.Order.All(o => o.Length == 500),
                "rename: 20,000 files in 40 folders, planned on all cores: every one ready, numbered per folder (" + p.NewName[19999] + ")");
        }

        // ------------------------------------------------------------------ the list

        static void Lists(Action<bool, string> check)
        {
            var list = RenameList.Empty.Plus(new[] { @"C:\D\a.txt", @"C:\D\A.TXT", @"C:\E\a.txt", "not a path", @"C:\D\b.txt" }, int.MaxValue, out int added);
            check(added == 3 && list.Count == 3 && list.Folders.Length == 2, "rename: a file is in the list once, whatever the case of its path; what is no path is not added");
            list = list.With(new[] { new FolderRead { Path = @"C:\D", Entries = new List<FolderEntry> { E("A.txt", 5), E("c.txt"), E("b.txt", 7), E("sub", attributes: 0x10) } } }, addFiles: false, null);
            check(list.Name[0] == "A.txt" && list.Size[0] == 5 && list.Size[2] == 7 && list.Folders[0].Others.SetEquals(new[] { "c.txt", "sub" }) && list.Flags[1] == FileFlags.None,
                "rename: reading a folder gives each file its size and spelling as on the disk, and the other names in it - folders too");
            var fewer = list.Without(new[] { 0 });
            check(fewer.Count == 2 && fewer.Folders.Single(f => f.Path == @"C:\D").Others.Contains("a.txt") && list.Folders[0].Others.Count == 2,
                "rename: a file taken off the list is still on the disk: its name stays taken (and the list before it is as it was)");
            check(list.Without(new[] { 0, 2 }).Folders.Length == 1, "rename: a folder with no file left in the list goes from it");
            var turned = list.InOrder(new[] { 2, 0, 1 });
            check(turned.Name[0] == "b.txt" && turned.Name[1] == "A.txt" && turned.PathOf(2) == @"C:\E\a.txt", "rename: the list in another order");
            list = list.With(new[] { new FolderRead { Path = @"C:\D", Entries = new List<FolderEntry> { E("b.txt", 9) } }, new FolderRead { Path = @"C:\E" } }, addFiles: false, null);
            check(list.Flags[0] == FileFlags.Gone && list.Flags[1] == FileFlags.Gone && list.Size[2] == 9 && list.Folders[1].Why != null,
                "rename: read again, a file that is gone is marked, and so are the files of a folder that is gone");
            var root = RenameList.Empty.With(new[] { new FolderRead { Path = @"C:\", Entries = new List<FolderEntry> { E("pagefile.sys"), E("notes.txt") } } }, addFiles: true, path => Safety.CannotOrganize(path));
            check(root.Flags[0] == FileFlags.None && root.Name[0] == "notes.txt" && root.Flags[1] == FileFlags.Protected,
                "rename: at the top of a drive, Windows' own files are protected, a file of yours is not");
            // after a run the list has the new names; were the run undone, reading the folder gives the old ones back
            var photos = ListOf(Folder(@"C:\P", "IMG_1.jpg", "IMG_2.jpg"));
            var plan = RenamePlan.Make(photos, new[] { new Rule(RuleKind.Replace) { Text = "IMG_", With = "Trip " } }, ClashMode.Skip);
            plan.State[0] = FileState.Renamed;
            plan.State[1] = FileState.Failed;
            var after = photos.Renamed(plan);
            check(after.Name[0] == "Trip 1.jpg" && after.Before[0] == "IMG_1.jpg" && after.Name[1] == "IMG_2.jpg" && after.Before[1] == null, "rename: after a run, the files renamed are listed under their new names");
            var undone = after.With(new[] { Folder(@"C:\P", "IMG_1.jpg", "IMG_2.jpg") }, addFiles: false, null);
            check(undone.Name[0] == "IMG_1.jpg" && undone.Before[0] == null && undone.Flags[0] == FileFlags.None && undone.Folders[0].Others.Count == 0,
                "rename: ... and after an undo, under their old ones again");

            // a whole tree's files join the list on all cores: the same list as one folder after another gives
            var tree = Enumerable.Range(0, 40).Select(f => new FolderRead
            {
                Path = f == 0 ? @"C:\" : $@"C:\T\{f}",
                Entries = Enumerable.Range(0, 500).Select(i =>
                    i == 7 ? E("sub", attributes: 0x10) : i == 9 ? E("desktop.ini", attributes: 0x26) : i == 11 && f == 0 ? E("pagefile.sys") :
                    E($"IMG_{i * 37 % 500:D4}.JPG", size: f * 1000 + i)).ToList(),
            }).ToArray();
            var some = RenameList.Empty.Plus(new[] { @"C:\T\3\IMG_0005.JPG", @"C:\T\3\sub", @"C:\T\5\gone.txt" }, int.MaxValue, out _, allowDirectories: true);
            var atOnce = some.With(tree, addFiles: true, path => Safety.CannotOrganize(path));
            var inTurn = some;
            foreach (var read in tree) inTurn = inTurn.With(new[] { read }, addFiles: true, path => Safety.CannotOrganize(path));
            bool SameRow(RenameList a, RenameList b, int i) => a.PathOf(i) == b.PathOf(i) && a.Size[i] == b.Size[i] && a.Modified[i] == b.Modified[i] &&
                a.Created[i] == b.Created[i] && a.FileId[i] == b.FileId[i] && a.Flags[i] == b.Flags[i];
            check(atOnce.Count == 3 + 39 * 499 + 498 && atOnce.Count == inTurn.Count && Enumerable.Range(0, atOnce.Count).All(i => SameRow(atOnce, inTurn, i)) &&
                  atOnce.Folders.Length == inTurn.Folders.Length &&
                  Enumerable.Range(0, atOnce.Folders.Length).All(f => atOnce.Folders[f].Path == inTurn.Folders[f].Path && atOnce.Folders[f].Why == inTurn.Folders[f].Why &&
                      atOnce.Folders[f].Others.Count == inTurn.Folders[f].Others.Count),
                "rename: 20,000 files of 40 folders added on all cores are the list one folder after another gives - every row, its size, times and marks, and every folder");
            int three = Array.FindIndex(atOnce.Folders, f => f.Path == @"C:\T\3"), top = Array.FindIndex(atOnce.Folders, f => f.Path == @"C:\");
            int Number(int j) => j + (j >= 259 ? 1 : 0) + (j >= 332 ? 1 : 0) + (j >= 405 ? 1 : 0);   // three of a folder's 500 names are other things
            check(atOnce.Flags[0] == FileFlags.None && atOnce.Size[0] == 3365 && (atOnce.Flags[1] & FileFlags.Directory) != 0 && (atOnce.Flags[2] & FileFlags.Gone) != 0 &&
                  atOnce.Folders[three].Others.Count == 0 && atOnce.Folders[top].Others.SetEquals(new[] { "sub" }) &&
                  Enumerable.Range(0, atOnce.Count).Count(i => (atOnce.Flags[i] & (FileFlags.Protected | FileFlags.Directory)) == FileFlags.Protected) == 41 &&
                  atOnce.Name[3] == "desktop.ini" && atOnce.Name[501] == "pagefile.sys" &&
                  Enumerable.Range(0, 497).All(j => atOnce.Folder[4 + j] == top && atOnce.Name[4 + j] == $"IMG_{Number(j):D4}.JPG"),
                "rename: ... with the rows the list had checked against the disk, the folders' other names kept, and each folder's files in File Explorer's order");
            var limited = some.With(tree, addFiles: true, path => Safety.CannotOrganize(path), max: 12000);
            check(limited.Count == 12000 && Enumerable.Range(0, 12000).All(i => SameRow(limited, atOnce, i)) &&
                  limited.Folders.Single(f => f.Path == @"C:\T\24").Others.Count == 1 + 499 - 22 && limited.Folders.Single(f => f.Path == @"C:\T\39").Others.Count == 500,
                "rename: ... and a limit cuts the same list short, the files left out staying names in their folders");
            Siblings(check);
            Handed(check);
            Sorting(check);
        }

        /// <summary>What folders just read give a list is added from the reads themselves
        /// (RenameList.With(FolderPicks)), where every picked entry used to join by its whole path. Both must be one
        /// list - every row in its place with all that is known of it, and every folder - and where the reads alone
        /// cannot say what System.IO.Path makes of a path, the long way is taken.</summary>
        static void Handed(Action<bool, string> check)
        {
            var none = CancellationToken.None;
            string top = @"C:\SpaceTide fixture, no such folder 5d1c";   // nothing here is on the disk: a folder nobody read is read as gone
            FolderEntry Dir(string name, uint more = 0) => E(name, 0, attributes: 0x10 | more);
            FolderEntry Id(FolderEntry e, long id) { e.FileId = id; e.Created = Day(2020, 1, 1) + id; return e; }
            FolderRead Read(string path, params FolderEntry[] entries) => new FolderRead { Path = path, Entries = entries.ToList() };
            FolderPicks Part(FolderRead read, bool all, params int[] entries) => new FolderPicks { Read = read, AllFiles = all, Entries = entries.Length > 0 ? entries : null };
            // the folders of a read in File Explorer's order: what the window picks when a folder's folders are asked for
            int[] Dirs(FolderRead read) => Enumerable.Range(0, read.Entries.Count).Where(k => read.Entries[k].IsFolder)
                .OrderBy(k => read.Entries[k].Name, Organizer.LogicalComparer.Instance).ToArray();
            // The way it was: every picked entry by its whole path, after the paths given as themselves; the folders
            // of the new rows checked against the reads held; then the files of the folders that give all of theirs.
            RenameList ByWholePaths(RenameList list, string[] own, FolderPicks[] parts, Func<string, string> protect)
            {
                var items = own.Concat(parts.Where(p => p.Entries != null && p.Read.Entries != null)
                    .SelectMany(p => p.Entries.Select(k => new RenameFolder { Path = p.Read.Path }.PathOf(p.Read.Entries[k].Name)))).ToList();
                var whole = parts.Where(p => p.AllFiles).Select(p => p.Read).ToList();
                var known = parts.Select(p => p.Read).ToList();
                if (items.Count > 0)
                {
                    int before = list.Count;
                    list = list.Plus(items, int.MaxValue, out _, allowDirectories: true);
                    if (list.Count > before) list.ReadAdded(before, protect, null, none, known, whole);
                }
                return whole.Count > 0 ? list.With(whole, true, protect) : list;
            }
            string Difference(RenameList a, RenameList b, ICollection<string> names)
            {
                if (a.Count != b.Count) return $"{a.Count} rows, {b.Count} by whole paths";
                if (a.Folders.Length != b.Folders.Length) return $"{a.Folders.Length} folders, {b.Folders.Length} by whole paths";
                for (int f = 0; f < a.Folders.Length; f++)
                {
                    var x = a.Folders[f];
                    var y = b.Folders[f];
                    if (x.Path != y.Path || x.Name != y.Name || x.Why != y.Why || x.Others.Count != y.Others.Count || names.Any(n => x.Others.Contains(n) != y.Others.Contains(n)))
                        return "folder " + x.Path;
                }
                for (int i = 0; i < a.Count; i++)
                    if (a.Name[i] != b.Name[i] || a.Folder[i] != b.Folder[i] || a.Size[i] != b.Size[i] || a.Modified[i] != b.Modified[i] || a.Created[i] != b.Created[i] ||
                        a.FileId[i] != b.FileId[i] || a.Flags[i] != b.Flags[i] || a.Before[i] != b.Before[i] || (a.Tags[i] == null) != (b.Tags[i] == null))
                        return $"row {i}: {a.Name[i]} {a.Flags[i]}, by whole paths {b.Name[i]} {b.Flags[i]}";
                return null;
            }
            int cases = 0;
            var wrong = new List<string>();
            RenameList last = null;
            // One case, both ways from the same start: how often the long way was taken for it. The list it starts
            // from must be as it was afterwards, whichever way was taken.
            int Case(string what, Func<RenameList> start, string[] own, FolderPicks[] parts, Func<string, string> protect = null)
            {
                cases++;
                var names = new HashSet<string>(parts.Where(p => p.Read.Entries != null).SelectMany(p => p.Read.Entries.Select(e => e.Name)));
                RenameList from = start(), now = null, was = null;
                string failedNow = null, failedWas = null;
                int before = RenameList.LongWay;
                try { now = UI.Views.RenameView.Added(from, own, parts, parts.Select(p => p.Read).ToList(), protect, none, null); }
                catch (Exception e) when (e is ArgumentException || e is PathTooLongException) { failedNow = e.GetType().Name; }
                int took = RenameList.LongWay - before;
                try { was = ByWholePaths(start(), own, parts, protect); }
                catch (Exception e) when (e is ArgumentException || e is PathTooLongException) { failedWas = e.GetType().Name; }
                string difference = failedNow != failedWas ? $"{failedNow ?? "a list"}, by whole paths {failedWas ?? "a list"}" : now == null ? null : Difference(now, was, names);
                difference ??= Difference(from, start(), names) is string changed ? "the list it started from changed, " + changed : null;
                if (difference != null) wrong.Add(what + " - " + difference);
                last = now;
                return took;
            }

            // a folder with files, folders of every kind, and folders below them
            var tree = Read(top + @"\T", E("b.txt", 5), Dir("sub10"), Id(E("a.txt", 3), 7), Dir("sub2"), Dir("Sub1"), Dir("hidden", 0x06), Dir("link", 0x400),
                Dir("cloud", 0x1000), Dir("system", 0x04), E("IMG10.jpg"), E("IMG2.jpg"), E("desktop.ini", attributes: 0x26));
            var sub1 = Read(top + @"\T\Sub1", E("x.txt"), Dir("deep"));
            var sub2 = Read(top + @"\T\sub2");
            var sub10 = Read(top + @"\T\sub10", E("y.txt"), E("z.txt"));
            var deep = Read(top + @"\T\Sub1\deep", E("w.txt"));
            FolderPicks[] Tree(bool all) => new[] { Part(tree, all, Dirs(tree)), Part(sub1, all, Dirs(sub1)), Part(deep, all), Part(sub2, all), Part(sub10, all) };
            string[] nothing = new string[0];
            int usual = 0, listedBefore = FolderListing.Listed;
            usual += Case("files and folders at every depth", () => RenameList.Empty, nothing, Tree(true));
            var everything = last;
            usual += Case("the folders at every depth", () => RenameList.Empty, nothing, Tree(false));
            var foldersOnly = last;
            int read = FolderListing.Listed - listedBefore;
            // the folders are numbered as their paths numbered them: those that give entries of their own first
            usual += Case("folders with no folder of their own handed over first", () => RenameList.Empty, nothing,
                new[] { Part(sub10, true), Part(deep, true), Part(tree, true, Dirs(tree)), Part(sub2, true), Part(sub1, true, Dirs(sub1)) });
            // the list has rows there already: a file, a folder, a file that is gone - checked, as the page keeps them
            RenameList Had() => RenameList.Empty.Plus(new[] { top + @"\T\a.txt", top + @"\T\Sub1", top + @"\T\missing.txt", top + @"\T\Sub1\x.txt" }, int.MaxValue, out _, allowDirectories: true)
                .With(new[] { tree, sub1 }, addFiles: false, null);
            usual += Case("into a list that has some of it", Had, nothing, Tree(true));
            usual += Case("its folders into a list that has some of them", Had, nothing, Tree(false));
            // ... under other capitals
            RenameList Lower() => RenameList.Empty.Plus(new[] { top.ToLowerInvariant() + @"\t\A.TXT", top.ToLowerInvariant() + @"\t\SUB2" }, int.MaxValue, out _, allowDirectories: true)
                .With(new[] { Read(top.ToLowerInvariant() + @"\t", tree.Entries.ToArray()) }, addFiles: false, null);
            usual += Case("into a list that spells the folder in other capitals", Lower, nothing, Tree(true));
            // items given as themselves beside what the folders give: a folder that its parent gives too, a file, an item of a folder nobody read
            usual += Case("with items given as themselves", () => RenameList.Empty, new[] { top + @"\T\sub2", top + @"\T\b.txt", top + @"\Elsewhere\item" }, Tree(false));
            usual += Case("with items given as themselves, and all files", Had, new[] { top + @"\T\sub2", top + @"\T", top + @"\T\Sub1\deep\w.txt" }, Tree(true));
            // a row that joined just now waits for its folder's read even when that folder gives nothing more
            usual += Case("a folder that gives only what was given as itself", () => RenameList.Empty, new[] { top + @"\T\sub2" }, new[] { Part(tree, false, 3) });
            var waited = last;
            // ... but a folder that gives nothing new is left as it is: by paths, only the folders of new rows were checked
            var earlier = Read(top + @"\T", Dir("sub2"), E("stale.txt"));
            RenameList Stale() => RenameList.Empty.Plus(new[] { top + @"\T\sub2", top + @"\T\stale.txt" }, int.MaxValue, out _, allowDirectories: true).With(new[] { earlier }, addFiles: false, null);
            usual += Case("a folder that gives nothing new", Stale, nothing, new[] { Part(tree, false, 3) });
            var untouched = last;
            usual += Case("a folder that gives its files, into a list with a file that has gone since", Stale, nothing, new[] { Part(tree, true, 3) });
            var refreshed = last;
            // a file replaced since the list was read: its row is marked gone, and no second row of that name joins
            var replaced = Read(top + @"\T", Id(E("a.txt", 3), 8), Dir("sub2"));
            usual += Case("a file replaced since the list was read", Had, nothing, new[] { Part(replaced, false, 0, 1) });
            // files one by one, picks in any order and twice, picks beside all files
            usual += Case("files one by one after the folders", () => RenameList.Empty, nothing, new[] { Part(tree, false, Dirs(tree).Concat(new[] { 2, 0, 10, 9 }).ToArray()) });
            usual += Case("an entry picked twice, out of order", () => RenameList.Empty, nothing, new[] { Part(tree, false, 3, 1, 3, 4, 1, 0, 0) });
            usual += Case("a file picked beside all files", Had, nothing, new[] { Part(tree, true, 0, 4) });
            // a folder that tells capitals apart holds one name twice
            var twins = Read(top + @"\W", Dir("a"), Dir("A"), E("f.txt"), E("F.TXT"), Dir("b"));
            usual += Case("names that differ only in capitals, both", () => RenameList.Empty, nothing, new[] { Part(twins, true, 0, 1, 4) });
            usual += Case("names that differ only in capitals, the second first", () => RenameList.Empty, nothing, new[] { Part(twins, false, 1, 0, 4) });
            usual += Case("names that differ only in capitals, one", () => RenameList.Empty, nothing, new[] { Part(twins, false, 0) });
            usual += Case("names that differ only in capitals, files", () => RenameList.Empty, nothing, new[] { Part(twins, false, 3, 2) });
            usual += Case("names that differ only in capitals, into a list that has one", () => RenameList.Empty.Plus(new[] { top + @"\W\A" }, int.MaxValue, out _, allowDirectories: true)
                .With(new[] { twins }, addFiles: false, null), nothing, new[] { Part(twins, true, 0, 1, 4) });
            // a run was undone outside the app: the row has its earlier name again, and that name is picked too
            var photos = ListOf(Folder(top + @"\P", "IMG_1.jpg", "IMG_2.jpg"));
            var plan = RenamePlan.Make(photos, new[] { new Rule(RuleKind.Replace) { Text = "IMG_", With = "Trip " } }, ClashMode.Skip);
            plan.State[0] = FileState.Renamed;
            plan.State[1] = FileState.Failed;
            var undoneOnDisk = Folder(top + @"\P", "IMG_1.jpg", "IMG_2.jpg", "IMG_3.jpg");
            usual += Case("a name a row had before a run that was undone", () => photos.Renamed(plan), nothing, new[] { Part(undoneOnDisk, false, 0, 2) });
            var undone = last;
            usual += Case("... with all files", () => photos.Renamed(plan), nothing, new[] { Part(undoneOnDisk, true, 0) });
            // the top of a drive: Windows' own files and folders are protected one by one
            var drive = Read(@"C:\", E("pagefile.sys"), E("notes.txt"), Dir("Windows"), Dir("My Stuff"), Dir("Program Files"));
            usual += Case("the top of a drive", () => RenameList.Empty, nothing, new[] { Part(drive, true, Dirs(drive)) }, path => Safety.CannotOrganize(path));
            var atTop = last;
            usual += Case("the top of a drive, its files one by one", () => RenameList.Empty, nothing, new[] { Part(drive, false, 0, 1, 3) }, path => Safety.CannotOrganize(path));
            // a folder that is not there, alone and with a row waiting for it
            var gone = new FolderRead { Path = top + @"\G" };
            usual += Case("a folder that is gone", () => RenameList.Empty, nothing, new[] { Part(gone, true), Part(tree, true, Dirs(tree)) });
            usual += Case("a folder that is gone, with an item in it given as itself", () => RenameList.Empty, new[] { top + @"\G\item" },
                new[] { new FolderPicks { Read = gone, Entries = new[] { 0 } }, Part(tree, false, Dirs(tree)) });
            // 20,000 entries of 40 folders: worked out on all cores
            var big = Enumerable.Range(0, 40).Select(f => Read(top + $@"\Big\{f}", Enumerable.Range(0, 500).Select(i =>
                i == 7 ? Dir("sub") : i == 8 ? Dir("Sub 2") : i == 9 ? E("desktop.ini", attributes: 0x26) : Id(E($"IMG_{i * 37 % 500:D4}.JPG", size: f * 1000 + i), f * 1000 + i + 1)).ToArray())).ToArray();
            RenameList Some() => RenameList.Empty.Plus(new[] { top + @"\Big\3\IMG_0005.JPG", top + @"\Big\3\sub", top + @"\Big\5\gone.txt" }, int.MaxValue, out _, allowDirectories: true)
                .With(new[] { big[3], big[5] }, addFiles: false, null);
            usual += Case("20,000 entries of 40 folders, all files and their folders", Some, new[] { top + @"\Big\4\Sub 2", top + @"\Big\39" }, big.Select(r => Part(r, true, 7, 8)).ToArray());
            var many = last;
            usual += Case("20,000 entries of 40 folders, their folders alone", Some, nothing, big.Select(r => Part(r, false, 8, 7)).ToArray());
            // many folders the list has already, each found again by a path in other capitals
            var wide = Enumerable.Range(0, 5000).Select(f => Read(top + $@"\Wide\Folder {f}", E("one.txt"), Dir("in"))).ToArray();
            RenameList Wide() => RenameList.Empty.With(wide.Select(r => Part(r, true)).ToArray(), 0, wide, null, null, none);
            usual += Case("5,000 folders found again under other capitals", Wide, nothing,
                wide.Select(r => Part(Read(r.Path.ToUpperInvariant(), E("one.txt"), E("two.txt"), Dir("in")), true, 2)).ToArray());
            var found = last;
            check(wrong.Count == 0 && cases >= 25,
                $"rename: what folders just read give is added from the reads themselves, and it is the list their whole paths gave - every row in its place with all that is known of it, every folder - in {cases} cases: into an empty list and one that has some of it, with items given as themselves, names twice in other capitals, a run undone, the top of a drive, a folder that is gone, 20,000 entries on all cores{(wrong.Count == 0 ? "" : " (" + string.Join("; ", wrong.Take(3)) + ")")}");
            int T(RenameList list, string name) => Enumerable.Range(0, list.Count).First(i => list.Name[i] == name && list.Folders[list.Folder[i]].Path == top + @"\T");
            check(everything != null && everything.Count == 8 + 5 + 1 + 1 + 2 && string.Join(",", Enumerable.Range(0, 9).Select(i => everything.Name[i])) == "cloud,hidden,link,Sub1,sub2,sub10,system,deep,a.txt" &&
                  string.Join(",", Enumerable.Range(9, 5).Select(i => everything.Name[i])) == "b.txt,desktop.ini,IMG2.jpg,IMG10.jpg,x.txt" && everything.FileId[8] == 7 &&
                  everything.Flags[T(everything, "Sub1")] == FileFlags.Directory && everything.Flags[T(everything, "hidden")] == (FileFlags.Directory | FileFlags.Protected) &&
                  everything.Flags[T(everything, "link")] == (FileFlags.Directory | FileFlags.Protected) && everything.Flags[T(everything, "system")] == (FileFlags.Directory | FileFlags.Protected) &&
                  everything.Flags[T(everything, "cloud")] == (FileFlags.Directory | FileFlags.Protected | FileFlags.CloudOnly) && everything.Flags[T(everything, "desktop.ini")] == FileFlags.Protected &&
                  everything.Folders.Length == 5 && everything.Folders[0].Path == top + @"\T" && everything.Folders[1].Path == top + @"\T\Sub1" && everything.Folders[0].Others.Count == 0 &&
                  foldersOnly != null && foldersOnly.Count == 8 && foldersOnly.Folders.Length == 2 && foldersOnly.Folders[0].Others.Count == 5 && read == 0,
                "rename: ... the folders of each read first, in the order handed over, then every folder's files in File Explorer's order; a hidden system folder, a link, a system folder and one only in the cloud are protected; and no folder is read again");
            check(waited != null && waited.Count == 1 && waited.Flags[0] == FileFlags.Directory && waited.Folders[0].Others.Count == 11 &&
                  untouched != null && untouched.Count == 2 && untouched.Flags[1] == FileFlags.None && untouched.Folders[0].Others.Count == 0 &&
                  refreshed != null && (refreshed.Flags[1] & FileFlags.Gone) != 0 && refreshed.Count == 2 + 5,
                "rename: ... a row that joined just now is checked with its folder's read; a folder that gives nothing new is left as it was; one that gives its files is brought up to date");
            check(undone != null && undone.Count == 4 && undone.Name[0] == "IMG_1.jpg" && undone.Before[0] == null && undone.Flags[0] == FileFlags.None &&
                  undone.Name[2] == "IMG_1.jpg" && undone.Flags[2] == (FileFlags.TypeFromDisk | FileFlags.Gone) && undone.Name[3] == "IMG_3.jpg" && undone.Flags[3] == FileFlags.None &&
                  atTop != null && string.Join(",", Enumerable.Range(0, atTop.Count).Select(i => atTop.Name[i] + ":" + (int)atTop.Flags[i])) == "My Stuff:16,Program Files:18,Windows:18,notes.txt:0,pagefile.sys:2" &&
                  many != null && many.Count == 3 + 2 + 80 - 2 + 40 * 498 - 1 &&
                  found != null && found.Folders.Length == 5000 && found.Count == 3 * 5000 && found.Folders[4999].Path == (top + @"\Wide\Folder 4999").ToUpperInvariant() &&
                  found.Name[4999] == "one.txt" && found.Name[5000] == "in" && found.Name[10000] == "two.txt",
                "rename: ... a name that a row took back is not found a second time; at the top of a drive Windows' own folders and files are protected; 40 folders give their rows on all cores; 5,000 folders are found again under other capitals");

            // where the reads alone cannot say what a path would give, each picked entry joins by its whole path
            int odd = 0, oddCases = cases;
            string Long(int length) => new string('n', length);
            var share = Read(@"\\server\share\dir", Dir("one"), E("f.txt"));
            odd += Case("a share", () => RenameList.Empty, nothing, new[] { Part(share, true, 0) });
            odd += Case("a name that ends in a dot", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\O", Dir("fine"), Dir("ends in a dot."), E("f.txt")), true, 0, 1) });
            odd += Case("a name that ends in a space", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\O", Dir("ends in a space "), E("f.txt")), false, 0) });
            odd += Case("a name with a character no name holds", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\O", Dir("a:b"), Dir("c")), false, 1, 0) });
            odd += Case("a name of 251 letters", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\O", Dir(Long(251)), E("f.txt")), true, 0) });
            odd += Case("a name of 300 letters", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\O", Dir(Long(300)), E("f.txt")), true, 0) });
            odd += Case("a folder whose path ends in a dot", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\dot.", Dir("in"), E("f.txt")), true, 0) });
            odd += Case("a folder written with a slash at its end", () => RenameList.Empty, nothing, new[] { Part(Read(top + @"\O\", Dir("in"), E("f.txt")), true, 0) });
            odd += Case("a path of 32,000 letters", () => RenameList.Empty, nothing,
                new[] { Part(Read(@"C:\" + string.Join(@"\", Enumerable.Repeat(Long(200), 159)) + @"\" + Long(20), Dir("abcdefghijklmnopqrstuvwxyz"), E("f.txt")), true, 0) });
            odd += Case("a folder handed over twice", Had, nothing, new[] { Part(tree, false, Dirs(tree)), Part(Read(top + @"\T", tree.Entries.ToArray()), true) });
            odd += Case("a folder handed over twice, in other capitals", () => RenameList.Empty, new[] { top + @"\T\sub2" },
                new[] { Part(tree, true, Dirs(tree)), Part(Read(top.ToUpperInvariant() + @"\T", tree.Entries.ToArray()), false, 0, 2) });
            odd += Case("a folder that had another path", Had, nothing, new[] { Part(new FolderRead { Path = top + @"\T2", PreviousPath = top + @"\T", Entries = tree.Entries }, true, Dirs(tree)) });
            check(wrong.Count == 0 && usual == 0 && odd == cases - oddCases && odd == 12,
                $"rename: ... a share, a name ending in a dot or a space or too long for .NET, a folder handed over twice: each picked entry joins by its whole path, and the list is the same again ({odd} of {cases - oddCases} the long way, {usual} of the others){(wrong.Count == 0 ? "" : " (" + string.Join("; ", wrong.Take(3)) + ")")}");
        }

        /// <summary>A path written the usual way is cut at its last backslash, and one written like the path before it
        /// is not even looked up (RenameList.Plus); reads handed to the list are found from the folders' side
        /// (RenameList.ReadAdded). Both must give what the long way gives: System.IO.Path asked about every path,
        /// and reads found whatever the capitals.</summary>
        static void Siblings(Action<bool, string> check)
        {
            // What System.IO.Path says of each path alone, put together as the list does: a folder once whatever its
            // capitals, under the spelling it came with first, and a name once in it. "!": .NET refuses the path.
            string LongWay(IEnumerable<string> all, bool directories)
            {
                var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rows = new StringBuilder();
                foreach (string original in all)
                {
                    string path = directories ? original.TrimEnd('\\', '/') : original, dir, name;
                    try
                    {
                        if (directories && (path.Length <= 2 || !Path.IsPathRooted(path))) continue;
                        dir = Path.GetDirectoryName(path);
                        name = Path.GetFileName(path);
                    }
                    catch (ArgumentException) { continue; }
                    catch (PathTooLongException) { return "!"; }
                    if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) continue;
                    if (!folders.TryGetValue(dir, out string first)) folders[dir] = first = dir;
                    if (have.Add(first + "|" + name)) rows.Append(first).Append('|').Append(name).Append('\n');
                }
                return rows.ToString();
            }
            string Listed(IEnumerable<string> all, bool directories)
            {
                RenameList list;
                try { list = RenameList.Empty.Plus(all, int.MaxValue, out _, directories); }
                catch (PathTooLongException) { return "!"; }
                var rows = new StringBuilder();
                for (int i = 0; i < list.Count; i++) rows.Append(list.Folders[list.Folder[i]].Path).Append('|').Append(list.Name[i]).Append('\n');
                return rows.ToString();
            }
            string Long(int length) => new string('n', length);
            // plain names, and names and paths System.IO.Path reads differently than they are written, in one folder and beside it
            string[] paths =
            {
                @"C:\D\a.txt", @"C:\D\b.txt", @"C:\D\.git", @"C:\D\..", @"C:\D\.", @"C:\D\c.txt", @"C:\D\end. ", @"C:\D\dot.", @"C:\D\ lead.txt",
                @"C:\D\con", @"C:\D\NUL.txt", @"C:\D\com1", @"C:\D\LPT2.log", @"C:\D\aux", @"C:\D\Prn.txt", @"C:\D\config.json", @"C:\D\nu",
                @"C:\D\d/e.txt", @"C:\D\f:g", @"C:\D\f?.txt", @"C:\D\q*", @"C:\D\i<j", "C:\\D\\k\tl", @"C:\D\sub\m.txt", @"C:\D\sub\n.txt", @"C:\D\o.txt",
                @"C:\D\\p.txt", @"C:\D\.\r.txt", @"C:\D\..\D\s.txt", @"C:\D\S.TXT", @"c:\d\t.txt", @"C:\u.txt", @"C:\v.txt", @"C:\D", @"C:\", @"C:", @"C:w.txt",
                @"C:\dot.\x.txt", @"C:\dot.\y.txt", @"C:\spaced \x.txt", @"C:\spaced \y.txt", @"C:\nul\x.txt", @"C:\nul\y.txt", @"C:\com1.old\x.txt", @"C:\a~1\x.txt",
                @"\\server\share\w.txt", @"\\server\share\x.txt", @"\\server\share", @"\\server\share\sub\y.txt", @"\\?\C:\D\long.txt", @"\\?\C:\D\longer.txt",
                "y.txt", @"D:z.txt", @"\rooted.txt", @"\rooted2.txt", @"  C:\D\spaces.txt", @"  C:\D\spaces2.txt", @"1:\D\a.txt", @"1:\D\b.txt", @"é:\D\a.txt",
                @"C:\D\a.txt", @"C:\D\", @"C:\D\sub\", @"C:\D\sub\\", @"C:/D/slash.txt", @"C:/D/slash2.txt", "", " ", "C:\\D\\zero\0.txt",
                @"C:\D\" + Long(250), @"C:\D\" + Long(250) + "b", @"C:\D\" + Long(250) + @"\in.txt", @"C:\D\" + Long(250) + @"\in2.txt",
                @"C:\" + string.Join(@"\", Enumerable.Repeat(Long(100), 5)) + @"\deep.txt", @"C:\" + string.Join(@"\", Enumerable.Repeat(Long(100), 5)) + @"\deep2.txt",
            };
            int cases = 0, different = 0;
            foreach (bool directories in new[] { false, true })
            {
                foreach (var order in new[] { paths, paths.Reverse().ToArray(), paths.OrderBy(p => p, StringComparer.Ordinal).ToArray(), paths.OrderBy(p => p.Length).ToArray() })
                {
                    cases++;
                    if (Listed(order, directories) != LongWay(order, directories)) different++;
                }
                // every path after a plain one of its folder, and after a plain one of another: the two shortcuts at their edges
                foreach (string path in paths)
                    foreach (var pair in new[] { new[] { @"C:\D\plain.txt", path }, new[] { @"C:\Other\plain.txt", path }, new[] { path, @"C:\D\plain.txt" }, new[] { path } })
                    {
                        cases++;
                        if (Listed(pair, directories) != LongWay(pair, directories)) different++;
                    }
                // names and paths around the lengths .NET refuses, alone and after a plain file of the same folder
                foreach (int length in new[] { 249, 250, 251, 254, 255, 256, 257, 300 })
                    foreach (string odd in new[] { @"C:\D\" + Long(length), @"C:\D\" + Long(length) + @"\in.txt", @"C:\" + Long(length), @"C:\" + Long(length) + @"\sub\in.txt" })
                        foreach (var pair in new[] { new[] { odd }, new[] { @"C:\D\plain.txt", odd }, new[] { odd, odd + "2" } })
                        {
                            cases++;
                            if (Listed(pair, directories) != LongWay(pair, directories)) different++;
                        }
                foreach (int length in new[] { 31990, 31999, 32000, 32760, 32766, 32767, 33000 })
                {
                    string deep = @"C:\" + string.Join(@"\", Enumerable.Repeat(Long(200), 170));
                    string odd = deep.Substring(0, length - 6) + @"\a.txt", next = odd.Substring(0, odd.Length - 5) + "b.txt";
                    cases++;
                    if (Listed(new[] { odd, next }, directories) != LongWay(new[] { odd, next }, directories)) different++;
                }
            }
            check(different == 0 && cases > 500 && LongWay(paths, false).Split('\n').Length > 40,
                $"rename: paths join the list as System.IO.Path reads each of them alone - plain ones, names with dots, spaces and device names, other drives and shares, too long ones - alone, in pairs and in any order ({cases} cases, {different} different)");
            int before = RenameList.WorkedOut;
            var many = RenameList.Empty.Plus(Enumerable.Range(0, 1000).Select(i => $@"C:\Photos\2024\IMG_{i:D4}.JPG").Concat(new[] { @"C:\Photos\2025\first.jpg", @"C:\Photos\2025\second.jpg", @"C:\top.txt" }),
                int.MaxValue, out int added);
            int usual = RenameList.WorkedOut - before;
            RenameList.Empty.Plus(new[] { @"C:\Photos\2024\ends in a dot.", @"C:\Photos\2024\ends in a dot too.", @"C:/Photos/2024/a.jpg", @"\\server\share\a.jpg", @"\\server\share\b.jpg" }, int.MaxValue, out _);
            check(added == 1003 && many.Folders.Length == 3 && many.PathOf(999) == @"C:\Photos\2024\IMG_0999.JPG" && many.PathOf(1001) == @"C:\Photos\2025\second.jpg" &&
                  many.PathOf(1002) == @"C:\top.txt" && many.Folders[2].Path == @"C:\" && usual == 0 && RenameList.WorkedOut - before == 4,
                "rename: paths written the usual way are cut where they stand, System.IO.Path is not asked; it is asked for every other one, once for the files of a share");

            // reads the dialog hands over: one spelled as the list spells it, one with other capitals, one that waits for With(), and a folder nobody read
            string gone = @"C:\SpaceTide fixture, no such folder 5d1c";
            var listed = RenameList.Empty.Plus(new[] { @"C:\K\Exact\a.txt", @"C:\K\other\b.txt", @"C:\K\Later\c.txt", gone + @"\d.txt" }, int.MaxValue, out _);
            var exact = new FolderRead { Path = @"C:\K\Exact", Entries = new List<FolderEntry> { E("a.txt", 11), E("more.txt") } };
            var capitals = new FolderRead { Path = @"C:\K\OTHER", Entries = new List<FolderEntry> { E("B.TXT", 22) } };
            var waits = new FolderRead { Path = @"C:\K\Later", Entries = new List<FolderEntry> { E("c.txt", 33) } };
            var sameLength = new FolderRead { Path = @"C:\K\Xther", Entries = new List<FolderEntry> { E("b.txt", 99) } };   // as long as a path sought, another folder
            listed.ReadAdded(0, null, null, CancellationToken.None, new[] { sameLength, exact, capitals, waits }, new[] { waits });
            check(listed.Size[0] == 11 && listed.Folders[0].Others.SetEquals(new[] { "more.txt" }) && listed.Name[1] == "B.TXT" && listed.Size[1] == 22 &&
                  listed.Size[2] != 33 && listed.Flags[2] == FileFlags.None && (listed.Flags[3] & FileFlags.Gone) != 0 && listed.Folders[3].Why != null,
                "rename: reads handed over are used for their folders whatever the capitals of their paths, the ones that wait are left for later, and a folder nobody read is read");
            var none = RenameList.Empty.Plus(new[] { @"C:\K\Later\c.txt" }, int.MaxValue, out _);
            none.ReadAdded(0, null, null, CancellationToken.None, new[] { waits }, new[] { waits });
            var filled = none.With(new[] { waits }, addFiles: true, null);
            check(none.Size[0] != 33 && filled.Count == 1 && filled.Size[0] == 33, "rename: ... and when every read waits, the list is left as it is until With() fills it");
        }

        /// <summary>Long lists are sorted on all cores (<see cref="ParallelSort"/>): the order must be exactly the one a
        /// single thread gives, for every size, number of threads and kind of order.</summary>
        static void Sorting(Action<bool, string> check)
        {
            var rnd = new Random(7);
            var names = new string[120_000];
            for (int i = 0; i < names.Length; i++)
                names[i] = (rnd.Next(4) == 0 ? "img_" : "IMG_") + rnd.Next(5000) + (rnd.Next(3) == 0 ? " (" + rnd.Next(20) + ")" : "") + ".jpg";
            var logical = Organizer.LogicalComparer.Instance;
            Comparison<int> byName = (a, b) =>
            {
                int c = logical.Compare(names[a], names[b]);
                return c != 0 ? c : a.CompareTo(b);
            };
            bool same = true;
            string where = "";
            foreach (int n in new[] { 0, 1, 2, 16383, 16384, 40_000, 120_000 })
                foreach (int threads in new[] { 1, 2, 3, 8, 32 })
                {
                    var one = Enumerable.Range(0, n).Reverse().ToArray();
                    var all = (int[])one.Clone();
                    Array.Sort(one, byName);
                    ParallelSort.Sort(all, byName, threads);
                    if (!one.SequenceEqual(all) && same)
                    {
                        same = false;
                        where = $" (not so: {n:N0} names, {threads} threads)";
                    }
                }
            check(same, "rename: a long list sorted on all cores is in exactly the order one thread gives (File Explorer's order of names)" + where);

            // many equal keys, sorted with the items beside them (Explore's order by name, the Organize dialog's columns):
            // exactly what LINQ's OrderBy and OrderByDescending give - equal names keep their order - short or long
            bool asLinq = true;
            where = "";
            foreach (int n in new[] { 0, 1, 900, 60_000 })
            {
                var keys = new string[n];
                for (int i = 0; i < n; i++) keys[i] = "f" + rnd.Next(50) + (rnd.Next(2) == 0 ? ".TXT" : ".txt");
                foreach (IComparer<string> by in new IComparer<string>[] { StringComparer.CurrentCultureIgnoreCase, logical })
                    foreach (bool descending in new[] { false, true })
                    {
                        var k1 = (string[])keys.Clone();
                        var i1 = Enumerable.Range(0, n).ToArray();
                        ParallelSort.Sort(k1, i1, descending ? Comparer<string>.Create((a, b) => by.Compare(b, a)) : by);
                        var linq = (descending ? Enumerable.Range(0, n).OrderByDescending(i => keys[i], by) : Enumerable.Range(0, n).OrderBy(i => keys[i], by)).ToArray();
                        bool ok = i1.SequenceEqual(linq) && Enumerable.Range(0, n).All(i => k1[i] == keys[i1[i]]);
                        if (!ok && asLinq)
                        {
                            asLinq = false;
                            where = $" (not so: {n:N0} names, {(by == logical ? "File Explorer's order" : "the language's order")}{(descending ? ", descending" : "")})";
                        }
                    }
            }
            check(asLinq, "rename: names sorted with their items (on all cores when many) come out as LINQ's OrderBy and OrderByDescending give them, each item with its name" + where);
        }

        // ------------------------------------------------------------------ what changed in a name

        static string Shown(NamePart[] parts) => string.Concat(parts.Select(p => p.Changed ? "[" + p.Text + "]" : p.Text));

        static void Differences(Action<bool, string> check)
        {
            NameDiff.Compare("IMG_1234.JPG", "Trip 1234.jpg", out var gone, out var added);
            check(Shown(gone) == "[IMG_]1234.[JPG]" && Shown(added) == "[Trip ]1234.[jpg]", "rename: the preview marks what goes and what comes: " + Shown(gone) + " -> " + Shown(added));
            NameDiff.Compare("report_final_v2.docx", "Report Final V2.docx", out gone, out added);
            check(Shown(gone) == "[r]eport[_f]inal[_v]2.docx" && Shown(added) == "[R]eport[ F]inal[ V]2.docx", "rename: ... letter by letter where only letters change: " + Shown(gone) + " -> " + Shown(added));
            NameDiff.Compare("IMG_20240715_1407.JPG", "Lisbon 003.jpg", out gone, out added);
            check(Shown(gone) == "[IMG_20240715_1407.JPG]" && Shown(added) == "[Lisbon 003.jpg]", "rename: ... and a stray letter two different names share is not picked out: " + Shown(gone) + " -> " + Shown(added));
            NameDiff.Compare("a.txt", "a.txt", out gone, out added);
            check(gone.Length == 1 && !gone[0].Changed && added.Length == 1 && !added[0].Changed, "rename: a name that stays has nothing marked");
            NameDiff.Compare("a.txt", "New a.txt", out gone, out added);
            check(Shown(gone) == "a.txt" && Shown(added) == "[New ]a.txt", "rename: text put in front marks only what is new");
            string longA = new string('a', 250), longB = new string('b', 250);
            NameDiff.Compare(longA, longB, out gone, out added);
            check(gone.Length == 1 && gone[0].Changed && added.Length == 1 && added[0].Changed, "rename: two long names with nothing in common are marked whole");
        }

        // ------------------------------------------------------------------ on disk (the test folder only)

        static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        static string Files(string dir) => string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));

        static RenameList Read(string folder, bool deep = false) =>
            RenameList.Empty.With(RenameList.ReadTree(folder, deep, null, int.MaxValue, out _, CancellationToken.None), addFiles: true, null);

        static void OnDisk(string dir, Action<bool, string> check, bool plain)
        {
            string how = plain ? "rename, the plain way: " : "rename: ";
            RenameRun.PlainOnlyForTests = plain;
            try
            {
                var progress = new OrganizeRun.Progress();
                // 1. three folders, read from the disk, renamed, undone
                for (int f = 0; f < 3; f++)
                    for (int i = 1; i <= 40; i++) Write(Path.Combine(dir, "trip", "day" + f, $"IMG_{i}.JPG"), new string('x', i));
                Write(Path.Combine(dir, "trip", "notes.txt"), "n");
                var list = Read(Path.Combine(dir, "trip"), deep: true);
                var listing = FolderListing.List(Path.Combine(dir, "trip", "day0"));
                check(list.Count == 121 && list.Folders.Length == 4 && listing.Count == 40 && listing.All(e => e.Size == new FileInfo(Path.Combine(dir, "trip", "day0", e.Name)).Length) &&
                      FolderListing.List(Path.Combine(dir, "no such folder")) == null,
                    how + "a folder and its sub folders are read from the disk - names and sizes as Windows has them; a folder that is not there reads as none");
                // the page reads a tree by depth, several folders at a time: the folders it gives, and their order, are those of one at a time
                string order = Path.Combine(dir, "order");
                foreach (string file in new[] { @"a2\1.txt", @"a10\2.txt", @"a10\inner\3.txt", @"a10\inner\deep\4.txt", @"b\5.txt", @"kept\6.txt", "top.txt" })
                    Write(Path.Combine(order, file), "x");
                Directory.CreateDirectory(Path.Combine(order, "empty"));
                var kept = new DirectoryInfo(Path.Combine(order, "kept"));
                kept.Attributes |= FileAttributes.Hidden | FileAttributes.System;
                string Shape(List<FolderRead> reads) => string.Join("|", reads.Select(r => r.Path.Substring(order.Length) + ":" + string.Join(",", r.Entries.Select(e => e.Name))));
                var byDepth = RenameList.ReadWhole(order, true, null, CancellationToken.None);
                // one depth with more folders than are put in order one after another (64): w2 before w10 there too
                string wide = Path.Combine(dir, "order", "many");
                for (int i = 1; i <= 70; i++) Write(Path.Combine(wide, "w" + i, "s" + (i % 3), i + ".txt"), "x");
                var wideByDepth = RenameList.ReadWhole(wide, true, null, CancellationToken.None);
                Directory.Delete(wide, true);
                check(Shape(byDepth) == Shape(RenameList.ReadTree(order, true, null, int.MaxValue, out _, CancellationToken.None)) &&
                      wideByDepth.Count == 141 && wideByDepth.Where((r, i) => i % 2 == 1).Select(r => r.Path.Substring(wide.Length)).SequenceEqual(Enumerable.Range(1, 70).Select(i => @"\w" + i)) &&
                      wideByDepth.Where((r, i) => i > 0 && i % 2 == 0).Select((r, i) => r.Path.Substring(wide.Length) + ":" + r.Entries.Single().Name)
                          .SequenceEqual(Enumerable.Range(1, 70).Select(i => @"\w" + i + @"\s" + (i % 3) + ":" + i + ".txt")) &&
                      byDepth.Select(r => r.Path.Substring(order.Length)).SequenceEqual(new[] { "", @"\a2", @"\a10", @"\a10\inner", @"\a10\inner\deep", @"\b", @"\empty" }) &&
                      Shape(RenameList.ReadWhole(order, false, null, CancellationToken.None)) == Shape(RenameList.ReadTree(order, false, null, int.MaxValue, out _, CancellationToken.None)) &&
                      RenameList.ReadWhole(Path.Combine(order, "no such folder"), true, null, CancellationToken.None).Count == 0,
                    how + "a tree read by depth, several folders at a time, is the tree read one folder at a time: a folder, then all below it, in File Explorer's order, Windows' hidden folders left out (" +
                    string.Join(" ", byDepth.Select(r => r.Path.Substring(order.Length))) + ")");
                kept.Attributes &= ~(FileAttributes.Hidden | FileAttributes.System);
                var rules = new[] { new Rule(RuleKind.Name) { Text = "{folder}" }, new Rule(RuleKind.Number) { PerFolder = true }, new Rule(RuleKind.Extension) };
                var plan = RenamePlan.Make(list, rules, ClashMode.AddNumber);
                string log = RenameRun.Apply(plan, "test rename", progress, CancellationToken.None);
                string day1 = Path.Combine(dir, "trip", "day1");
                check(log != null && plan.State.Count(s => s == FileState.Renamed) == 121 && File.Exists(Path.Combine(day1, "day1 07.jpg")) && File.ReadAllText(Path.Combine(day1, "day1 07.jpg")).Length == 7 &&
                      Directory.GetFiles(day1).Length == 40 && File.Exists(Path.Combine(dir, "trip", "trip 1.txt")),
                    how + "121 files in 4 folders renamed on disk, each folder numbered from 01, contents where they belong");
                list = list.Renamed(plan);
                var again = RenamePlan.Make(list.With(RenameList.Read(list.Folders.Select(f => f.Path).ToList(), null, CancellationToken.None), false, null), new[] { new Rule(RuleKind.Extension) }, ClashMode.Skip);
                check(again.Unchanged == 121 && again.Gone == 0, how + "read again after the run, every file is there under its new name");
                int back = OrganizeRun.Undo(log, progress, CancellationToken.None, out var problems);
                check(back == 121 && problems.Count == 0 && File.Exists(Path.Combine(day1, "IMG_7.JPG")) && Directory.GetFiles(day1).Length == 40 && File.Exists(Path.ChangeExtension(log, ".undone")),
                    how + "undo gives every file its old name back and marks the run undone");
                var undone = list.With(RenameList.Read(list.Folders.Select(f => f.Path).ToList(), null, CancellationToken.None), false, null);
                check(undone.Flags.All(f => f == FileFlags.None) && undone.Name.Contains("IMG_7.JPG") && !undone.Name.Any(n => n.StartsWith("day")), how + "... and the list follows: the old names again, nothing gone");

                // 2. a case-only rename, a chain, and a name with characters only Windows' own calls would mangle
                string odd = Path.Combine(dir, "odd");
                Write(Path.Combine(odd, "photo.JPG"), "p");
                Write(Path.Combine(odd, "1.txt"), "one");
                Write(Path.Combine(odd, "2.txt"), "two");
                // made years apart: where Windows keeps a name's creation date for 15 seconds after it is renamed away
                // ("tunnelling", which not every PC does), the next file of a chain takes that name at once
                File.SetCreationTimeUtc(Path.Combine(odd, "1.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                File.SetCreationTimeUtc(Path.Combine(odd, "2.txt"), new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                int Made(string name) => File.GetCreationTimeUtc(Path.Combine(odd, name)).Year;
                plan = RenamePlan.Make(Read(odd), new[] { new Rule(RuleKind.Extension), new Rule(RuleKind.Replace) { Text = "2", With = "3" }, new Rule(RuleKind.Replace) { Text = "1", With = "2" } }, ClashMode.Skip);
                log = RenameRun.Apply(plan, "test chain", progress, CancellationToken.None);
                check(Files(odd) == "2.txt,3.txt,photo.jpg" && File.ReadAllText(Path.Combine(odd, "2.txt")) == "one" && File.ReadAllText(Path.Combine(odd, "3.txt")) == "two",
                    how + ".JPG to .jpg on disk, and a chain in the right order - nothing overwritten (" + Files(odd) + ")");
                check(Made("2.txt") == 2020 && Made("3.txt") == 2021,
                    how + "each file of a chain keeps its own creation date, not the one of the name it took (" + Made("2.txt") + ", " + Made("3.txt") + ")");
                back = OrganizeRun.Undo(log, progress, CancellationToken.None, out problems);
                check(back == 3 && problems.Count == 0 && Files(odd) == "1.txt,2.txt,photo.JPG" && File.ReadAllText(Path.Combine(odd, "1.txt")) == "one", how + "... and undone, in the order that works backwards (" + Files(odd) + ")");
                check(Made("1.txt") == 2020 && Made("2.txt") == 2021, how + "... each with its own creation date still");

                // 3. what changed after the preview is left alone, with the reason
                string identical = Path.Combine(dir, "identity");
                string selected = Path.Combine(identical, "selected.txt");
                Write(selected, "one");
                void Replace(string file)
                {
                    var created = File.GetCreationTimeUtc(file);
                    var modified = File.GetLastWriteTimeUtc(file);
                    File.Move(file, file + ".original");
                    Write(file, "two");
                    File.SetCreationTimeUtc(file, created);
                    File.SetLastWriteTimeUtc(file, modified);
                }
                var prefix = new[] { new Rule(RuleKind.Add) { Text = "new " } };
                plan = RenamePlan.Make(Read(identical), prefix, ClashMode.Skip);
                if (VolumeInfo.ForPath(identical).IsNtfs) check(plan.List.FileId[0] != 0, how + "NTFS rename previews capture the file identity");
                if (plan.List.FileId[0] != 0)
                {
                    Replace(selected);
                    var reread = plan.List.With(RenameList.Read(new[] { identical }, null, default), false, null);
                    check((reread.Flags[0] & FileFlags.Gone) != 0 && reread.FileId[0] == plan.List.FileId[0],
                        how + "rereading a folder cannot adopt a different file at the selected name");
                    check(RenameRun.Apply(plan, "replacement", progress, CancellationToken.None) == null && File.ReadAllText(selected) == "two",
                        how + "a different file with identical size and timestamps survives apply");
                    File.Move(selected, selected + ".replacement");
                    File.Move(selected + ".original", selected);
                    var only = RenameList.Empty.Plus(new[] { selected }, 1, out _);
                    plan = RenamePlan.Make(only.With(RenameList.Read(new[] { identical }, null, default), false, null), prefix, ClashMode.Skip);
                    log = RenameRun.Apply(plan, "undo replacement", progress, CancellationToken.None);
                    string renamedPath = Path.Combine(identical, "new selected.txt");
                    Replace(renamedPath);
                    check(OrganizeRun.Undo(log, progress, default, out problems) == 0 && problems.Count == 1 &&
                        !File.Exists(selected) && File.ReadAllText(renamedPath) == "two", how + "undo preserves a same-metadata replacement");
                }
                string late = Path.Combine(dir, "late");
                foreach (string n in new[] { "taken", "grown", "gone", "open", "fine" }) Write(Path.Combine(late, n + ".txt"), n);
                plan = RenamePlan.Make(Read(late), new[] { new Rule(RuleKind.Add) { Text = "new " } }, ClashMode.Skip);
                Write(Path.Combine(late, "new taken.txt"), "someone else's");
                File.AppendAllText(Path.Combine(late, "grown.txt"), " - and longer now");
                File.Delete(Path.Combine(late, "gone.txt"));
                using (File.Open(Path.Combine(late, "open.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    log = RenameRun.Apply(plan, "test late", progress, CancellationToken.None);
                string Note(string name) => plan.Note[Array.IndexOf(plan.List.Name, name + ".txt")] ?? "";
                check(File.ReadAllText(Path.Combine(late, "new taken.txt")) == "someone else's" && File.Exists(Path.Combine(late, "taken.txt")) && Note("taken").Contains("has its new name"),
                    how + "a new name taken after the preview is never overwritten (" + Note("taken") + ")");
                check(File.Exists(Path.Combine(late, "grown.txt")) && Note("grown").Contains("changed") && Note("gone").Contains("no longer there") &&
                      File.Exists(Path.Combine(late, "open.txt")) && Note("open").Length > 0,
                    how + "a file that changed, went, or is held open by a program is left alone, each with its reason (" + Note("open") + ")");
                check(log != null && File.Exists(Path.Combine(late, "new fine.txt")) && plan.State.Count(s => s == FileState.Renamed) == 1 && plan.State.Count(s => s == FileState.Failed) == 4 &&
                      File.ReadAllLines(log).Count(l => l.StartsWith("move\t")) == 1,
                    how + "the rest goes ahead, and the log holds exactly what was done");
                // undo of a file that was changed since: it stays, and is named
                File.AppendAllText(Path.Combine(late, "new fine.txt"), "!");
                back = OrganizeRun.Undo(log, progress, CancellationToken.None, out problems);
                check(back == 0 && problems.Count == 1 && problems[0].Contains("changed since") && File.Exists(Path.Combine(late, "new fine.txt")) && File.Exists(log),
                    how + "undo leaves a file that was changed since where it is, says so, and keeps the run for another try");

                string exact = Path.Combine(dir, "exact");
                string original = Path.Combine(exact, "2026_Left_LEFT.txt");
                string stale = Path.Combine(exact, "2025_Other_OTHER.txt");
                Write(original, "1234");
                Write(stale, "5678");
                var regex = Rx(@"^(?<year>\d{4})_(?<title>[a-z]+)_\k<title>(?=\.txt$)", "${title}  ${year}", wholeName: true);
                regex.KeepSpaces = true;
                plan = RenamePlan.Make(Read(exact), new[] { regex }, ClashMode.Skip);
                File.WriteAllText(stale, "8765");
                File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-10));
                log = RenameRun.Apply(plan, "test exact regex", progress, CancellationToken.None);
                string renamed = Path.Combine(exact, "Left  2026.txt");
                check(log != null && File.ReadAllText(renamed) == "1234" && File.ReadAllText(stale) == "8765" &&
                      plan.State.Count(s => s == FileState.Failed) == 1,
                    how + "a named backreference renames real files with exact spaces and rejects a same-size edit");
                DateTime previous = File.GetLastWriteTimeUtc(renamed);
                File.SetLastWriteTimeUtc(renamed, DateTime.UtcNow.AddMinutes(-11));
                check(OrganizeRun.Undo(log, progress, CancellationToken.None, out problems) == 0 && problems.Count == 1 && File.Exists(renamed),
                    how + "undo refuses a same-size file whose timestamp changed");
                File.SetLastWriteTimeUtc(renamed, previous);
                check(OrganizeRun.Undo(log, progress, CancellationToken.None, out problems) == 1 && problems.Count == 0 && File.ReadAllText(original) == "1234",
                    how + "undo restores the exact regex rename after the conflict clears");
            }
            finally { RenameRun.PlainOnlyForTests = false; }
        }
    }
}
