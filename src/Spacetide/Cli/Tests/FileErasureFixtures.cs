using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;
using static Spacetide.Core.FileErasure;

namespace Spacetide.Cli
{
    internal static class FileErasureFixtures
    {
        internal static void Run(string root, Action<bool, string> check)
        {
            Directory.CreateDirectory(root);
            var contents = Enumerable.Repeat((byte)0x87, BlockSize + 17).ToArray();
            string Make(string name, byte[] bytes)
            {
                string path = Path.Combine(root, name);
                File.WriteAllBytes(path, bytes);
                return path;
            }
            bool Refused(Action action)
            {
                try { action(); return false; }
                catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is ArgumentException || ex is OperationCanceledException) { return true; }
            }
            foreach (var method in new[] { Method.Zero, Method.Random, Method.ThreePass, Method.SevenPass, Method.Gutmann })
            {
                int passes = FixedPasses(method);
                if (passes == 0) passes = 2;
                string path = Make(method.ToString(), contents);
                var target = Review(path);
                using var writer = new Writer(method, passes, true);
                var completed = new int[passes + 1];
                writer.Remove(target, default, (pass, offset) => { if (offset == contents.Length) completed[pass - 1]++; });
                check(!File.Exists(path) && completed.All(n => n == 1), $"{method} writes {passes} full passes, verifies the tail and deletes");
            }
            using var zero = new Writer(Method.Zero, 3);
            using var random = new Writer(Method.Random, 2);
            using var plain = new Writer(Method.Delete, 1);
            foreach (var writer in new[] { zero, random })
            {
                string path = Make("stopped", contents);
                using var stop = new CancellationTokenSource();
                bool stopped = Refused(() => writer.Remove(Review(path), stop.Token, (pass, n) => stop.Cancel()));
                var actual = File.ReadAllBytes(path);
                check(stopped && actual.Length == contents.Length && actual.Skip(BlockSize).All(b => b == 0x87) &&
                    (writer == zero ? actual.Take(BlockSize).All(b => b == 0) : actual.Take(1024).Distinct().Count() > 100),
                    "stopping a " + (writer == zero ? "zero" : "random") + " write keeps the path and untouched tail");
            }
            var empty = Review(Make("empty", Array.Empty<byte>()));
            zero.Remove(empty, default);
            check(!File.Exists(empty.Path), "zero-length file deletion");
            var stale = Review(Make("stale", contents));
            File.Move(stale.Path, stale.Path + ".old");
            Make("stale", contents);
            check(Refused(() => plain.Remove(stale, default)) && File.ReadAllBytes(stale.Path).SequenceEqual(contents),
                "a replacement at the reviewed path keeps its data");
            var changed = Review(stale.Path);
            File.AppendAllText(stale.Path, "changed");
            check(Refused(() => zero.Remove(changed, default)), "a changed file is refused before writing");
            var current = Review(stale.Path);
            using (var held = File.Open(stale.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                check(Refused(() => zero.Remove(current, default)), "an in-use file is refused");
            string alias = Make("alias", File.ReadAllBytes(current.Path));
            check(DuplicateFinder.ReplaceWithHardLink(current.Path, alias, out _) && Refused(() => zero.Remove(Review(alias), default)) &&
                File.Exists(alias) && File.Exists(current.Path), "overwriting one name of a hard-linked file is refused");
            string streamed = Make("streams", contents);
            using (var h = Native.CreateFileW(@"\\?\" + streamed + ":extra", 0x40000000, 0, IntPtr.Zero, 2, 0, IntPtr.Zero))
            using (var data = new FileStream(h, FileAccess.Write)) data.WriteByte(7);
            check(Refused(() => zero.Remove(Review(streamed), default)) && File.ReadAllBytes(streamed).SequenceEqual(contents),
                "a named data stream prevents overwriting before any bytes change");
            check(Refused(() => Review(root)) && Refused(() => new Writer(Method.Zero, 0)) && Refused(() => new Writer(Method.Gutmann, 3)),
                "folders, invalid pass counts and shortened presets are refused");
            var progress = new ScanProgress();
            using (var stop = new CancellationTokenSource())
            {
                stop.Cancel();
                check(Refused(() => ReviewFolder(root, progress: progress, stop: stop.Token)) && progress.Method == "",
                    "a stopped Delete review exits before reading the folder");
            }
            CheckFolderReview(root, progress, check);
            using var rng = RandomNumberGenerator.Create();
            int[] schedule = OverwritePatterns.For(Method.Gutmann, 35, rng);
            int[] center = schedule.Skip(4).Take(27).ToArray();
            check(schedule.Take(4).Concat(schedule.Skip(31)).All(p => p == -1) && center.Distinct().Count() == 22 &&
                center.Count(p => p == 0x924924) == 2 && center.Contains(0x6db6db), "Gutmann retains eight random passes and all 27 middle patterns");
            var pattern = new byte[19];
            OverwritePatterns.Fill(pattern, 0x924924, pattern.Length);
            check(pattern.Select((b, i) => b == new byte[] { 0x92, 0x49, 0x24 }[i % 3]).All(b => b) && BlockSize % 3 == 0,
                "three-byte patterns stay in phase across blocks and a short tail");
            var complex = new TextFilter(@"^(?<part>ab)\k<part>\.\d+$", true);
            check(complex.Matches("ABab.12") && !complex.Matches("ab.1") && new TextFilter("(", true).Problem != null &&
                new TextFilter("a.b", false).Matches("a.b") && !new TextFilter("a.b", false).Matches("axb"),
                "list regex supports captures, backreferences and invalid-pattern feedback while plain text stays literal");
            var slow = new TextFilter("^(a+)+$", true);
            check(!slow.Matches(new string('a', 2000) + "!") && slow.Problem != null && !slow.Matches("a"),
                "a timed-out list expression stops the whole filter");
        }

        static void CheckFolderReview(string root, ScanProgress progress, Action<bool, string> check)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "Review")).FullName;
            var child = Directory.CreateDirectory(Path.Combine(folder, "Nested"));
            File.WriteAllText(Path.Combine(child.FullName, "sample.txt"), "test");
            if (!Elevation.IsAdministrator)
            {
                // The temporary folder can inherit a noncanonical ACL that .NET cannot edit.
                var restricted = new DirectorySecurity();
                restricted.SetAccessRuleProtection(true, false);
                using var identity = WindowsIdentity.GetCurrent();
                restricted.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                    InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                var deny = new FileSystemAccessRule(identity.User, FileSystemRights.ListDirectory, AccessControlType.Deny);
                restricted.AddAccessRule(deny);
                child.SetAccessControl(restricted);
                try
                {
                    bool refused = false;
                    try { ReviewFolder(folder, progress: progress); }
                    catch (ScanException ex) { refused = ex.Message.Contains("could not be read in full"); }
                    check(refused && progress.Errors > 0 && progress.Phase == "Scanning folders",
                        "Delete refuses an incomplete folder before building its review");
                }
                finally
                {
                    restricted.RemoveAccessRuleSpecific(deny);
                    child.SetAccessControl(restricted);
                }
            }
            var target = ReviewFolder(folder, progress: progress);
            check(progress.Files == 1 && progress.Dirs == 1 && progress.Errors == 0 && target.FileCount == 1 && target.SubfolderCount == 1,
                "Delete reports the current folder counts and resets progress after an earlier review");
        }
    }
}
