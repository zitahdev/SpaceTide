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
    /// <summary>
    /// What keeps SpaceTide from losing files or its own data: nothing of its own is written on a drive whose deleted
    /// files are being looked for, two copies running at once keep each other's settings, the Recycle Bin is never
    /// handed a name Windows would read as another file's, a drive mounted in a folder is never read as the drive it is
    /// mounted on, and the background follower keeps its record through a listing that missed a saved scan.
    /// </summary>
    static class DataSafetyFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- data safety --");
            Directory.CreateDirectory(dir);
            RecycleNames(dir, check);
            LetterRoots(check);
            SameDriveOtherName(sb, check);
            EveryProfileKept(check);
            SettingsOfTwoCopies(check);
            FollowerRecords(check);
            WritesHeldWhileRecovering(dir, check);
        }

        static void RecycleNames(string dir, Action<bool, string> check)
        {
            check(ShellRecycle.NormalizesAway(@"C:\Notes\letter.") && ShellRecycle.NormalizesAway(@"C:\Notes\letter ") &&
                  ShellRecycle.NormalizesAway(@"\\?\C:\Old \letter.txt") && ShellRecycle.NormalizesAway(@"\\server\share\x.\y.txt"),
                  "a name ending in a dot or a space, anywhere in the path, is one the shell would read as another");
            check(!ShellRecycle.NormalizesAway(@"C:\Notes\letter.txt") && !ShellRecycle.NormalizesAway(@"C:\Notes\.git\config") &&
                  !ShellRecycle.NormalizesAway(@"C:\") && !ShellRecycle.NormalizesAway(@"\\?\C:\Notes\a b.txt"),
                  "ordinary names, dot-folders and the root of a drive are handed to the shell as they are");

            // "notes." beside "notes": recycling the first must never take the second
            string folder = Path.Combine(dir, "recycle-names");
            Directory.CreateDirectory(folder);
            string plain = Path.Combine(folder, "notes"), dotted = @"\\?\" + plain + ".";
            File.WriteAllText(plain, "keep me");
            File.WriteAllText(dotted, "the one asked for");
            string error = ShellRecycle.Run(new[] { dotted }, IntPtr.Zero, null);
            check(error != null && error.Contains("ends in a dot or a space") && File.Exists(plain) && File.ReadAllText(plain) == "keep me" && File.Exists(dotted),
                  "a name ending in a dot is not sent to the Recycle Bin, and the file it would be read as stays where it is");
            try { File.Delete(dotted); } catch { }
        }

        static void LetterRoots(Action<bool, string> check)
        {
            check(VolumeInfo.IsLetterRoot(@"C:\") && VolumeInfo.IsLetterRoot("d:") && VolumeInfo.IsLetterRoot(@"Z:\"),
                  "the root of a drive with a letter is opened by that letter");
            check(!VolumeInfo.IsLetterRoot(@"C:\Mount\Data\") && !VolumeInfo.IsLetterRoot(@"\\server\share\") && !VolumeInfo.IsLetterRoot("") &&
                  !VolumeInfo.IsLetterRoot(null) && !VolumeInfo.IsLetterRoot(@"1:\"),
                  "a drive mounted in a folder, a share or nothing has no letter of its own");
            var mounted = VolumeInfo.Query(@"C:\Mount\Data\");
            check(mounted.Letter == '\0' && !ScanEngine.CanUseMftIfElevated(mounted) && !UsnJournal.Query(@"C:\Mount\Data\").IsValid &&
                  Core.Recover.DeleteJournal.Read(@"C:\Mount\Data\", out string why) == null && why == "not a drive with a letter",
                  "a drive mounted in a folder is never scanned, followed or searched through the drive it is mounted on");
        }

        static void SameDriveOtherName(StringBuilder sb, Action<bool, string> check)
        {
            string windows = Safety.WindowsDir, drive = Path.GetPathRoot(windows);
            check(!VolumeInfo.IsShareOf(windows, drive) && !VolumeInfo.IsShareOf(Path.Combine(windows, "no such folder"), drive),
                  "a folder on a local drive is told from the drive it is on by its path, not its serial number (a cloned drive has the same one)");
            string share = @"\\localhost\" + drive[0] + @"$\";
            bool reachable = false;
            try { reachable = Directory.Exists(share); } catch { }
            if (reachable)
                check(VolumeInfo.IsShareOf(Path.Combine(share, "Recovered"), drive),
                      "a network path back to this PC's own drive (" + share + ") is that drive: recovered files are not saved there");
            else sb.AppendLine("SKIP  recover: " + share + " cannot be opened here (administrative shares off, or no rights), so a network path back to the drive is not tried");
        }

        static void EveryProfileKept(Action<bool, string> check)
        {
            var profiles = Safety.Profiles();
            string mine = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            check(profiles.Contains(mine, StringComparer.OrdinalIgnoreCase) &&
                  profiles.All(p => Safety.Protected.Contains(p) && Safety.Protected.Contains(Path.Combine(p, "Documents"))),
                  "every account's profile and its Documents are kept, not only those of the account SpaceTide runs as (" + profiles.Count + " profiles)");
        }

        static void SettingsOfTwoCopies(Action<bool, string> check)
        {
            List<KeyValuePair<string, string>> L(params string[] pairs) =>
                pairs.Select(p => new KeyValuePair<string, string>(p.Substring(0, p.IndexOf('=')), p.Substring(p.IndexOf('=') + 1))).ToList();
            Dictionary<string, string> D(params string[] pairs) =>
                L(pairs).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            string Of(List<KeyValuePair<string, string>> list, string key) => list.Where(kv => kv.Key == key).Select(kv => kv.Value).FirstOrDefault();

            // both copies read Chart=Bars, Theme=Dark, Set.0=C:\; the tray copy then saved Theme=Light and a second location
            var baseline = L("Chart=Bars", "Theme=Dark", @"Set.0=C:\");
            var seen = D("Chart=Bars", "Theme=Dark", @"Set.0=C:\");
            var disk = D("Chart=Bars", "Theme=Light", @"Set.0=C:\", @"Set.1=D:\");
            // this copy changed only the chart
            var merged = UI.Settings.Merge(L("Chart=Treemap", "Theme=Dark", @"Set.0=C:\"), baseline, seen, disk);
            check(Of(merged, "Chart") == "Treemap" && Of(merged, "Theme") == "Light" && Of(merged, "Set.1") == @"D:\",
                  "two copies running at once: each saves what it changed and keeps what the other saved since");

            // the other copy took the second location out; this copy, which did not touch it, leaves it out
            var shorter = UI.Settings.Merge(L("Chart=Bars", "Theme=Dark", @"Set.0=C:\", @"Set.1=D:\"), L("Chart=Bars", "Theme=Dark", @"Set.0=C:\", @"Set.1=D:\"),
                D("Chart=Bars", "Theme=Dark", @"Set.0=C:\", @"Set.1=D:\"), D("Chart=Bars", "Theme=Dark", @"Set.0=C:\"));
            check(Of(shorter, "Set.1") == null && Of(shorter, "Set.0") == @"C:\", "a location the other copy removed is not put back");

            // this copy took a location out itself; the file still holds it as both saw it
            var removedHere = UI.Settings.Merge(L(@"Set.0=C:\"), L(@"Set.0=C:\", @"Set.1=D:\"), D(@"Set.0=C:\", @"Set.1=D:\"), D(@"Set.0=C:\", @"Set.1=D:\"));
            check(Of(removedHere, "Set.1") == null, "a location this copy removed stays removed");

            check(UI.Settings.Merge(L("Chart=Treemap"), baseline, seen, null).Count == 1, "with no file to merge with, the settings are saved as they are");
        }

        static void FollowerRecords(Action<bool, string> check)
        {
            var missing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var followed = new[] { @"C:\", @"D:\" };
            var both = new HashSet<string>(followed, StringComparer.OrdinalIgnoreCase);
            var onlyC = new HashSet<string>(new[] { @"C:\" }, StringComparer.OrdinalIgnoreCase);
            var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool kept = JournalFollower.Forgotten(followed, onlyC, missing).Count == 0 && JournalFollower.Forgotten(followed, none, missing).Count == 0;
            check(kept, "a drive missing from one or two listings of the saved scans keeps its record (a scan being written, a folder busy)");
            var gone = JournalFollower.Forgotten(followed, none, missing);
            check(gone.Count == 1 && gone[0] == @"D:\", "the record goes once three listings in a row miss its drive");
            missing.Clear();
            JournalFollower.Forgotten(followed, none, missing);
            JournalFollower.Forgotten(followed, none, missing);
            JournalFollower.Forgotten(followed, both, missing);
            check(JournalFollower.Forgotten(followed, none, missing).Count == 0 && JournalFollower.Forgotten(followed, none, missing).Count == 0,
                  "a drive back in a listing starts the count again");
        }

        static void WritesHeldWhileRecovering(string dir, Action<bool, string> check)
        {
            string data = Path.Combine(dir, "data"), scanned = Path.Combine(dir, "scanned");
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(scanned);
            File.WriteAllText(Path.Combine(scanned, "a.txt"), "some text");
            string oldData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            var settings = UI.Settings.Current;
            bool wasSimple = settings.Simple;
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", data);
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(data));
                check(!AppData.WritesHeld, "SpaceTide saves its own data normally while no drive is searched for deleted files");
                var tree = ScanEngine.Scan(new ScanOptions { Path = scanned, Method = ScanMethod.Enumerate, Threads = 1 }, new ScanProgress(), CancellationToken.None);
                string settingsFile = Path.Combine(data, "settings.ini");
                bool ended = false;
                Action onEnded = () => ended = true;
                AppData.HoldEnded += onEnded;
                try
                {
                    using (AppData.HoldWrites(new[] { root }))
                    {
                        check(AppData.WritesHeld && AppData.IsOnDrive(root), "while the data folder's drive is searched for deleted files, writes there are held");
                        ScanCache.Save(tree);
                        string snapshot = Snapshots.Save(tree);
                        using (new ScanHistory("Scan", scanned)) { }
                        settings.Simple = !wasSimple;
                        settings.Save();
                        check(ScanCache.Find(scanned) == null && snapshot == null && Snapshots.List(scanned).Count == 0 && !File.Exists(settingsFile) &&
                              !Directory.Exists(Path.Combine(data, "ScanHistory")),
                              "nothing of SpaceTide's own (saved scan, snapshot, run history, settings) is written on a drive being searched");
                    }
                    check(ended && !AppData.WritesHeld, "the hold ends when Recover lets go of the drive");
                    check(File.Exists(settingsFile) && UI.Settings.Read(settingsFile).Simple == !wasSimple,
                          "settings changed while the drive was held are saved as soon as the hold ends");
                    ScanCache.Save(tree);
                    check(ScanCache.Find(scanned) != null, "once the hold ends, the scan is saved again as usual");
                }
                finally { AppData.HoldEnded -= onEnded; }

                // another SpaceTide's hold, seen through its named event alone
                string name = AppData.EventName(root.TrimEnd('\\').ToUpperInvariant() + "\\");
                using (new EventWaitHandle(false, EventResetMode.ManualReset, name))
                    check(AppData.WritesHeld && AppData.IsHeld(Path.Combine(data, "anything")), "a hold by another SpaceTide on this drive is seen here too");
                check(!AppData.WritesHeld, "and is gone when that SpaceTide lets go");
            }
            finally
            {
                settings.Simple = wasSimple;
                settings.ForgetFile();
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", oldData);
            }
        }
    }
}
