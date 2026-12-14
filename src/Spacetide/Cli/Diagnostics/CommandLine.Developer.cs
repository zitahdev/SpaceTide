using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// The developer copy's commands: checks of the scanners on this PC, benchmarks, tools and the automated tests.
    /// Only the copy <c>.\build.ps1 -Tests</c> builds (bin\Tests) has this file; the app leaves it out to stay small
    /// and names these commands only to say where they are (<see cref="DeveloperCommands"/>).
    /// </summary>
    public static partial class CommandLine
    {
        static partial void AddDeveloperCommands(Dictionary<string, Command> c)
        {
            DeveloperCopy = true;

            // checks of the scanners, on this PC
            c["--selftest"] = new Command { Usage = "[--drive C]   (administrator) Fast scan vs. standard scan vs. the drive's used space", Run = SelfTestCommand };
            c["--verify-refresh"] = new Command { Usage = "<folder> [--wait 0] [--rounds 1]   refresh vs. full standard scan, entry by entry", Run = VerifyRefresh };
            c["--verify-fast-refresh"] = new Command { Usage = "[--drive C] [--wait 2] [--rounds 4] [--dry <folder>]   (administrator) Fast refresh vs. full Fast scan", Run = VerifyFastRefresh };
            c["--bench"] = new Command { Usage = "[folder] [--method auto|mft|enum] [--threads N] [--repeat 1] [--raw-mft]   time a scan. --raw-mft skips NTFS record queries", Run = Bench };
            c["--bench-permissions"] = new Command { Usage = "<folder> [--repeat 5]   time live permission reads, account lookup and report filters",
                Run = (a, sb) => PermissionBench.Run(sb, a.Required("a folder"), a.Int("--repeat", 5)) };
            c["--compare"] = new Command { Usage = "[folder]   scanner totals vs. a plain FindFirstFileEx walk", Run = Compare };
            c["--test-tree"] = new Command { Usage = "<folder> [--method auto|mft|enum]   a scan's folder tree vs. the same worked out one entry at a time", Run = TestTree };

            // tests (no administrator rights needed; they touch only the folder they are given)
            c["--fixtures"] = new Command { Usage = "<empty folder>   all tests: cleanup, duplicates, deletes, refresh, made-up index, ...", Run = RunFixtures };
            c["--test-mft"] = new Command { Usage = "Fast scan and Fast refresh on a made-up index (no files are touched)", Run = TestMft };
            c["--history-check"] = new Command { Usage = "<folder of SCSNAP1 .snap files> <empty folder>   legacy scan history re-saved in the current format and read back (sizes, times)", Run = HistoryCheckCommand };
            c["--test-background"] = new Command { Usage = "<folder>   a saved scan of the folder, brought up to date twice the way the app does it with its window closed (time, memory; into SPACETIDE_DATA)", Run = (a, sb) => BackgroundChecks.Check(sb, a.Required("a folder")) };
            c["--test-tray"] = new Command { Usage = "the notification-area icon, added and removed again", Run = (a, sb) => BackgroundChecks.Tray(sb) };
            c["--demo-history"] = new Command { Usage = "<folder> [--weeks 8] [--scans 26] [--drop GB]   example scan history for screenshots (into SPACETIDE_DATA)", Run = DemoHistoryCommand };

            // developer tools
            c["--bench-cache"] = new Command { Usage = "<folder> [--delete-after]   save and reload a scan, compare every entry", Run = BenchCache };
            c["--bench-dupes"] = new Command { Usage = "<folder> [--min 1048576] [--with-system] [--drive-reads] [--threads N]   a duplicate search, with where its time went (--drive-reads: as an administrator, read straight from the drive; --threads: so many readers for whole files, to compare)", Run = BenchDupes };
            c["--check-fat"] = new Command { Usage = "<drive> [--fresh]   (administrator) Fast scan of a FAT or exFAT drive vs. the standard scan: the same entries? how much faster? (--fresh makes and removes one small file to see whether a new file is read)", Run = (a, sb) => FatCheck.Run(sb, a.Required("a drive, such as E:"), a.Has("--fresh")) };
            c["--find-deleted"] = new Command { Usage = "<drive|all> [--sample 200]   a trial, read-only: what is in the Recycle Bin, when things were deleted, and (administrator) which deleted files the drive's own records still name, whether their clusters are free, and what a sample of them holds", Run = (a, sb) => FindDeleted.Run(sb, a.Required("a drive, such as C:, or all"), a.Int("--sample", 200)) };
            c["--recover-deleted"] = new Command { Usage = "<drive> [--name \"*.jpg\"] [--max 200] [--to <folder on another drive>] [--in-part]   (administrator) the deleted files that can be given back whole: each is read from the drive in full and judged by what it holds; with --to, those that pass are written there and read back. --in-part: also the files that are no longer whole - what is left of each, into a folder of its own (\"Not complete\")", Run = (a, sb) => RecoverDeleted.Run(sb, a.Required("a drive, such as D:"), a.Value("--name"), a.Int("--max", 200), a.Value("--to"), a.Has("--in-part")) };
            c["--put-back"] = new Command { Usage = "<where it was>   one item of your Recycle Bin moved back to where it came from", Run = (a, sb) => RecoverDeleted.PutBack(sb, a.Required("the path the item had")) };
            c["--verify-undelete"] = new Command { Usage = "<new or empty folder> [--wait 60] [--to <folder on another drive>] [--restore-point] [--free-space]   undelete from start to finish with files of its own: recycled and put back; (administrator) written, deleted for good, found again, rebuilt and compared byte for byte. --restore-point: Windows is asked to make a restore point of the drive after the files are written and before they are deleted, the files the drive no longer holds are taken from it, and the point is removed again (it takes space on the drive while it is there; where the space set aside for restore points is full, Windows drops the oldest to make room). --free-space: where the files lay is searched as \"Search free space\" searches a whole drive, and each file that did not come back by its record is accounted for - found there byte for byte, erased, another file's, or still there and not found", Run = (a, sb) => UndeleteCheck.Run(sb, a.Required("a new or empty folder on the drive to test"), a.Int("--wait", 60), a.Value("--to"), a.Has("--restore-point"), a.Has("--free-space")) };
            c["--search-free-space"] = new Command { Usage = "<drive> [--max-gb 0] [--to <folder on another drive>] [--one-at-a-time] [--reads-at-once N] [--bridge-kb N] [--checkers N]   (administrator) every free cluster of the drive read for files that lie there whole, with no record left; with --to, written there; --one-at-a-time: one stretch read after another, --reads-at-once: so many stretches asked for at once, --bridge-kb: runs of clusters in use of up to N KB between free ones read along; --checkers: on so many threads the beginnings of files are followed up - to compare ways of reading. Reads only", Run = (a, sb) => FreeSpaceCheck.Search(sb, a.Required("a drive, such as D:"), a.Int("--max-gb", 0), a.Value("--to"), a.Has("--one-at-a-time"), a.Int("--bridge-kb", -1), a.Int("--checkers", 0), a.Int("--reads-at-once", 0)) };
            c["--free-space-trial"] = new Command { Usage = "<folder> [--per-type 20] [--max-mb 64] [--checkers N]   how well the search of free space finds real files: files that are there are laid out in memory as the free space of a made-up drive, and each must be found with its exact length and bytes; files are only read", Run = (a, sb) => FreeSpaceCheck.Trial(sb, a.Required("a folder"), a.Int("--per-type", 20), a.Int("--max-mb", 64), a.Int("--checkers", 0)) };
            c["--restore-points"] = new Command { Usage = "<drive> [--max 2000]   (administrator) the restore points Windows keeps of a drive, and how many of the drive's deleted files they still hold; reads only", Run = (a, sb) => RestorePointsCheck.Run(sb, a.Required("a drive, such as C:"), a.Int("--max", 2000)) };
            c["--check-files"] = new Command { Usage = "<folder> [--per-type 40] [--max-mb 2048] [--damage] [--list] [--only mp3,flac,...]   what the Recover page's checks say of files that are there and whole (each \"not complete\" is a mistake of the check), and with --damage how often they notice a cluster blanked or written over; files are only read", Run = (a, sb) => FileCheckTrial.Run(sb, a.Required("a folder"), a.Int("--per-type", 40), a.Int("--max-mb", 2048), a.Has("--damage"), a.Has("--list"), a.Value("--only")) };
            c["--check-drive-reads"] = new Command { Usage = "<folder> [--sample 2000] [--also \"file|file\"]   (administrator) the duplicate search's direct drive reads vs. normal reads: the same bytes? how much faster?", Run = (a, sb) => DriveReadCheck.Run(sb, a.Required("a folder"), a.Int("--sample", 2000), a.Value("--also")) };
            c["--bench-dupe-open"] = new Command { Usage = "<folder> [--sample 4000]   a duplicate search's first look at a file: read both ends vs. only ask where its data lies", Run = (a, sb) => DupeOpenBench.Run(sb, a.Required("a folder"), a.Int("--sample", 4000)) };
            c["--bench-open"] = new Command { Usage = "<folder> [--sample 30000]   cost of the Windows calls a scan is made of", Run = BenchOpen };
            c["--bench-read"] = new Command { Usage = "<folder> [--mb 3072]   the drive's read speed, read the way Fast scan reads", Run = BenchRead };
            c["--bench-delete"] = new Command { Usage = "<empty folder> [--files 20000]   parallel vs. one-at-a-time delete", Run = BenchDelete };
            c["--bench-rename"] = new Command { Usage = "<empty folder> [--files 20000] [--folders 1]   the Rename page's engine timed: reading the folders, planning, renaming and undoing (through the folder and the plain way)", Run = (a, sb) => RenameBench.Run(sb, a.Required("an empty folder"), a.Int("--files", 20000), a.Int("--folders", 1)) };
            c["--bench-add-folder"] = new Command { Usage = "<folder> [--repeat 3]   a folder added to Rename with its files and folders at every depth: read again on Add as before, against filled from the read that counted it; time, memory held and memory after; only reads", Run = (a, sb) => AddFolderBench.Run(sb, a.Required("a folder"), a.Int("--repeat", 3)) };
            c["--bench-cleanup"] = new Command { Usage = "[--repeat 3]   how long the Cleanup page takes to measure what this PC could clean: every item at once as the page does, and each alone; only reads", Run = (a, sb) => CleanupBench.Run(sb, a.Int("--repeat", 3)) };
            c["--bench-organize"] = new Command { Usage = "<empty folder> [--files 20000] [--folders 20]   the \"Move and sort files\" plan worked out for files made for the purpose, with the dialog's checks: what each change in the dialog costs", Run = (a, sb) => OrganizeBench.Run(sb, a.Required("an empty folder"), a.Int("--files", 20000), a.Int("--folders", 20)) };
            c["--bench-copy"] = new Command { Usage = "<empty folder> [--to <empty folder on another drive>] [--files 20000] [--bytes 50] [--mix] [--folders 20] [--large-mb 0] [--large-count 1] [--only spacetide,noverify,cached,windows,windows16,explorer,robocopy,robocopy1,move] [--threads N] [--large-at-once N] [--repeat 1] [--warm] [--check] [--times] [--probe] [--also <file>] [--settle 3] [--keep]   the Copy / Move page's engine timed on files made for the purpose, beside Windows' copy call, Explorer's copy (without its window) and robocopy; --mix: sizes as a folder of documents and pictures has them; --warm: the files stay in Windows' memory; --check: each copy compared with the files it was made from; --times: where a small file's time goes; --probe: instead, what each step of a small file's copy costs on this PC; --also: other copy programs to time too, a line each in a text file: name | program | its arguments with {from} and {to} (each runs on a desktop that is not shown); --settle: seconds to wait between runs", Run = (a, sb) => CopyBench.Run(sb, a.Required("an empty folder"), new CopyBench.Options { To = a.Value("--to"), Files = a.Int("--files", 20000), Bytes = a.Int("--bytes", 50), Mix = a.Has("--mix"), Folders = a.Int("--folders", 20), LargeMb = a.Int("--large-mb", 0), LargeCount = a.Int("--large-count", 1), Only = a.Value("--only"), Threads = a.Int("--threads", 0), LargeAtOnce = a.Int("--large-at-once", -1), Repeat = a.Int("--repeat", 1), Warm = a.Has("--warm"), Check = a.Has("--check"), Keep = a.Has("--keep"), Times = a.Has("--times"), Probe = a.Has("--probe"), Flushes = a.Has("--flushes"), DirectFrom = a.Int("--direct-from", 0), Also = a.Value("--also"), Settle = a.Int("--settle", 3) }) };
            c["--bench-fat"] = new Command { Usage = "[--folders 20000] [--files 300000]   a Fast scan of large made-up exFAT and FAT32 volumes in memory: reads, bytes, the scan's own time, and worked-out device times", Run = (a, sb) => FatBench.Run(sb, a.Int("--folders", 20000), a.Int("--files", 300000)) };
            c["--bench-free-space"] = new Command { Usage = "[--gb 10] [--reads-at-once 32] [--from-file <file>]   the search of free space timed on a made-up drive whose free space lies as on an SSD (holes of 40 clusters, 4% free): its own time with so many stretches asked for at once (as on an SSD; 0: one after another); its reads cost nothing (zeros), or with --from-file are reads of that file past Windows' cache (a file of a few GB on the drive to time, not zeros). The file is only read", Run = (a, sb) => FreeSpaceCheck.Bench(sb, a.Int("--gb", 10), a.Int("--reads-at-once", Core.Recover.DeletedSearch.ReadsAtOnceSsd), a.Value("--from-file")) };
            c["--bench-mft"] = new Command { Usage = "[--records 2000000] [--repeat 3] [--file <folder>] [--readers N] [--deleted] [--sparse]   a Fast scan of a large made-up NTFS index in memory: the scan's own work after the drive is read, step by step; --file: also written to a file in that folder and read from there as a drive is read (that drive's time, no administrator rights needed), each scan compared with the one from memory; --readers: as many readers as a PC with fewer processors uses; --deleted: groups of deleted records, also timed and checked by undelete. --sparse leaves small islands of live records throughout the index", Run = (a, sb) => MftBench.Run(sb, a.Int("--records", 2000000), a.Int("--repeat", 3), a.Value("--file"), a.Int("--readers", 0), a.Has("--deleted"), a.Has("--sparse")) };
            c["--bench-search"] = new Command { Usage = "[--names 3000000]   Search timed on made-up names: words, patterns and regular expressions, on all cores", Run = (a, sb) => SearchBench.Run(sb, a.Int("--names", 3000000)) };
            c["--probe-id"] = new Command { Usage = "<folder>   how a folder opens by name and by file id", Run = ProbeId };
            c["--dev-folders"] = new Command { Usage = "[folder]   the project build folders the Cleanup page would list", Run = DevFolders };
            c["--apps"] = new Command { Usage = "[folder]   how each installed app's folder was found", Run = Apps };
            c["--recycle"] = new Command { Usage = "<file>   move one file to the Recycle Bin and check it arrived", Run = Recycle };
            c["--make-icon"] = new Command { Usage = "<file.ico>   draw the app icon (and a 256 px PNG next to it)", Run = MakeIcon };
        }

        static bool SelfTestCommand(Args a, StringBuilder sb) => SelfTest.Run(sb, a.Drive);

        static bool VerifyRefresh(Args a, StringBuilder sb) =>
            RefreshCheck.Run(sb, a.Required("a folder"), a.Int("--wait", 0), a.Int("--rounds", 1));

        static bool VerifyFastRefresh(Args a, StringBuilder sb) =>
            FastRefreshCheck.Run(sb, a.Drive, a.Int("--wait", 2), a.Int("--rounds", 4), a.Value("--dry"));

        static bool Bench(Args a, StringBuilder sb)
        {
            int repeat = a.Int("--repeat", 1);
            bool raw = a.Has("--raw-mft");
            if (raw && a.Method == ScanMethod.Enumerate)
                throw new ArgumentException("--raw-mft requires an NTFS Fast scan.");
            if (raw) sb.AppendLine("NTFS record queries disabled. Check the scan method and read route below.");
            try
            {
                NtfsMftScanner.RawMftBenchmark = raw;
                for (int i = 0; i < repeat; i++)
                    Benchmarks.Scan(sb, a.Target("C:\\"), raw ? ScanMethod.Mft : a.Method, a.Int("--threads", 0), i + 1);
                return true;
            }
            finally { NtfsMftScanner.RawMftBenchmark = false; }
        }

        static bool Compare(Args a, StringBuilder sb) =>
            Benchmarks.Compare(sb, a.Target(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

        static bool TestTree(Args a, StringBuilder sb)
        {
            var t = ScanReport.Scan(a.Required("a folder"), a.Method);
            string wrong = t.CheckStructure();
            sb.AppendLine($"{t.Count:N0} entries, {t.ReachableCount:N0} reachable: " +
                          (wrong == "" ? "children and traversal are the same as worked out one entry at a time -> PASS" : "FAIL - " + wrong));
            foreach (var note in t.Notes.Where(n => n.StartsWith("Phases"))) sb.AppendLine(note);
            return wrong == "";
        }

        static bool RunFixtures(Args a, StringBuilder sb) => Fixtures.Run(sb, a.Required("an empty folder for the test files"));

        static bool TestMft(Args a, StringBuilder sb) =>
            SyntheticMft.Run(sb, (passed, what) => sb.AppendLine((passed ? "PASS  " : "FAIL  ") + what)) == 0;

        static bool HistoryCheckCommand(Args a, StringBuilder sb) =>
            HistoryCheck.Run(sb, a.Required("a folder of SCSNAP1 .snap files"), a.Second("an empty scratch folder as its second argument"));

        static bool DemoHistoryCommand(Args a, StringBuilder sb) =>
            DemoHistory.Run(sb, a.Required("a folder"), a.Int("--weeks", 8), a.Int("--scans", 26), a.Long("--drop", 0));

        static bool BenchCache(Args a, StringBuilder sb) => Benchmarks.SavedScan(sb, a.Required("a folder"), a.Has("--delete-after"));

        static bool BenchDupes(Args a, StringBuilder sb) =>
            Benchmarks.Duplicates(sb, a.Required("a folder"), a.Long("--min", 1L << 20), a.Has("--with-system"), a.Has("--drive-reads"), a.Int("--threads", 0));

        static bool BenchOpen(Args a, StringBuilder sb) =>
            OpenBench.Run(sb, ScanReport.Scan(a.Required("a folder"), ScanMethod.Enumerate), a.Int("--sample", 30000));

        static bool BenchRead(Args a, StringBuilder sb)
        {
            ReadBench.Run(sb, ScanReport.Scan(a.Required("a folder"), ScanMethod.Enumerate), a.Long("--mb", 3072));
            return true;
        }

        static bool BenchDelete(Args a, StringBuilder sb)
        {
            Fixtures.BenchDelete(sb, a.Required("an empty folder"), a.Int("--files", 20000));
            return true;
        }

        static bool ProbeId(Args a, StringBuilder sb)
        {
            OpenBench.Probe(sb, a.Required("a folder"));
            return true;
        }

        static bool DevFolders(Args a, StringBuilder sb)
        {
            Inspect.DevFolders(sb, a.Target("C:\\"));
            return true;
        }

        static bool Apps(Args a, StringBuilder sb)
        {
            Inspect.Apps(sb, a.Target());
            return true;
        }

        static bool Recycle(Args a, StringBuilder sb) => Inspect.Recycle(sb, a.Required("a file"));

        static bool MakeIcon(Args a, StringBuilder sb)
        {
            string file = a.Required("an .ico file name");
            IconMaker.Make(file);
            IconMaker.MakePng(Path.ChangeExtension(file, ".png"), 256);
            sb.AppendLine("Icon written to " + file);
            return true;
        }
    }
}
