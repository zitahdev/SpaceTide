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
    /// Linux distros of WSL, without one: the paths Windows shows them under, what the registry says about a distro,
    /// what must be left alone, and the list a distro gives of its files - written out here by hand, with everything
    /// in it that a real one has had (mounts, links, files with several names, odd names, a broken line).
    /// <para>What this proves is the reading.  That a real distro answers the way these lists are written is checked
    /// by scanning one (--bench \\wsl.localhost\name).</para>
    /// </summary>
    static class WslFixtures
    {
        public static void Run(StringBuilder sb, Action<bool, string> check)
        {
            sb.AppendLine("-- Linux distros (WSL): paths, records, and a distro's own list of its files (made up) --");
            Paths(check);
            Records(check);
            LeftAlone(check);
            Whole(check);
            Folder(check);
            ByFind(check);
            Broken(check);
            NeverByItself(check);
        }

        static void Paths(Action<bool, string> check)
        {
            bool a = Wsl.TryParse(@"\\wsl.localhost\Ubuntu-24.04", out string d1, out string p1);
            bool b = Wsl.TryParse(@"\\wsl$\Ubuntu\home\sam\My Files", out string d2, out string p2);
            bool c = Wsl.TryParse(@"\\?\UNC\wsl.localhost\Debian\var\log\", out string d3, out string p3);
            check(a && d1 == "Ubuntu-24.04" && p1 == "/" && b && d2 == "Ubuntu" && p2 == "/home/sam/My Files" && c && d3 == "Debian" && p3 == "/var/log",
                $"a distro's path in Windows is taken apart into the distro and the Linux path ({d1} {p1}; {d2} {p2}; {d3} {p3})");
            check(!Wsl.IsBridgePath(@"\\server\share\x") && !Wsl.IsBridgePath(@"C:\Users") && !Wsl.IsBridgePath(@"\\wsl.localhost\") && !Wsl.IsBridgePath(null) &&
                  !Wsl.IsBridgePath(@"\\wsl.localhost\bad name\x") && !Wsl.IsBridgePath("\\\\wsl.localhost\\a\"b"),
                "a network share, a drive, and a distro name that is not one are not taken for a distro");
            // a colon, a question mark and a backslash in Linux names arrive moved into the private range, and go back
            string odd = "\\\\wsl.localhost\\Ubuntu\\tmp\\10" + Wsl.ForWindows(':') + "30 what" + Wsl.ForWindows('?') + Wsl.ForWindows('\\') + "x";
            check(Wsl.TryParse(odd, out _, out string p4) && p4 == "/tmp/10:30 what?\\x" && Wsl.ForWindows('a') == 'a' && Wsl.ForWindows(':') == '\uF03A',
                "characters a Windows name may not have (: ? \\) are carried the way Windows shows them and put back for Linux (" + p4 + ")");
            check(Wsl.Touches(@"C:\|\\wsl.localhost\Ubuntu\home") && !Wsl.Touches(@"C:\|D:\Projects") && Wsl.Touches(@"\\wsl$\Ubuntu"),
                "a scan of several places reaches into a distro when one of them is in one");
            check(WslScanner.Script("/home/it's mine").Contains("find '/home/it'\\''s mine' -xdev") && !WslScanner.Script("/").Contains("\r"),
                "the folder is handed to the distro's shell in quotes that a quote in its name cannot end");
            check(Format.ScanName(WslScanner.Method) == "Linux scan" && Format.ScanName("NTFS MFT") == "Fast scan" && Format.ScanName("Directory enumeration") == "Standard scan",
                "a distro's scan is called a Linux scan - neither a Fast scan nor a standard one");
            check(ScanEngine.WhyNotFast(@"\\wsl.localhost\NoSuchDistro", ScanMethod.Auto) == null && ScanEngine.WhyNotFast(@"\\wsl.localhost\NoSuchDistro", ScanMethod.Enumerate) == null,
                "nothing is called slow about a distro's scan, with Fast scan on or off (and asking does not go near the distro)");
        }

        static void Records(Action<bool, string> check)
        {
            var two = Wsl.FromRecord("Ubuntu", @"\\?\C:\Users\Sam\AppData\Local\wsl\{1f2e}", null, 2, 1);
            var named = Wsl.FromRecord("docker-desktop", @"C:\Users\Sam\AppData\Local\Docker\wsl\main\", "disk.vhdx", 2, 1);
            var one = Wsl.FromRecord("Legacy", @"C:\Users\Sam\AppData\Local\Packages\Old\LocalState", null, 1, 1);
            check(two != null && two.Version == 2 && two.DiskFile == @"C:\Users\Sam\AppData\Local\wsl\{1f2e}\ext4.vhdx" && two.Folder == "" &&
                  named != null && named.DiskFile == @"C:\Users\Sam\AppData\Local\Docker\wsl\main\disk.vhdx" &&
                  one != null && one.Version == 1 && one.Folder == @"C:\Users\Sam\AppData\Local\Packages\Old\LocalState\rootfs" && one.DiskFile == "",
                "a distro's record gives its disk file (WSL 2: ext4.vhdx unless it names another) or its folder (WSL 1)");
            check(Wsl.FromRecord("Ubuntu", @"C:\x", null, 2, 3) == null && Wsl.FromRecord("", @"C:\x", null, 2, 1) == null &&
                  Wsl.FromRecord("Ubuntu", "", null, 2, 1) == null && Wsl.FromRecord("has space", @"C:\x", null, 2, 1) == null,
                "a distro that is half installed, or a record without a name or a place, is not shown");
            check(two.Root.EndsWith(@"\Ubuntu", StringComparison.Ordinal) && Wsl.IsBridgePath(two.Root),
                "a distro's card scans the path Windows shows it under (" + two.Root + ")");
        }

        static void LeftAlone(Action<bool, string> check)
        {
            var distros = new List<WslDistro>
            {
                Wsl.FromRecord("Ubuntu", @"C:\Users\Sam\AppData\Local\wsl\u", null, 2, 1),
                Wsl.FromRecord("Legacy", @"C:\Users\Sam\AppData\Local\Packages\Old\LocalState", null, 1, 1),
            };
            string inside = Wsl.WhyLeftAlone(@"\\wsl.localhost\Ubuntu\home\sam\notes.txt", distros);
            string disk = Wsl.WhyLeftAlone(@"C:\Users\Sam\AppData\Local\wsl\u\ext4.vhdx", distros);
            string v1 = Wsl.WhyLeftAlone(@"C:\Users\Sam\AppData\Local\Packages\Old\LocalState\rootfs\etc\passwd", distros);
            check(inside != null && inside.Contains("Ubuntu") && disk != null && disk.Contains("wsl --unregister Ubuntu") && v1 != null && v1.Contains("Legacy"),
                "nothing inside a distro may be deleted from here, nor the disk file that is the distro, nor a WSL 1 distro's files");
            check(Wsl.WhyLeftAlone(@"C:\Users\Sam\AppData\Local\wsl\u\notes.txt", distros) == null && Wsl.WhyLeftAlone(@"C:\Users\Sam\Documents\ext4.vhdx", distros) == null &&
                  Wsl.WhyLeftAlone(@"\\server\share\ext4.vhdx", distros) == null && Wsl.WhyLeftAlone(@"C:\Users\Sam\AppData\Local\Packages\Old\LocalState\other.txt", distros) == null,
                "a file beside a distro's disk, a disk file that is no distro's, and a network share are not held back by this");
            string organize = Safety.CannotOrganize(@"\\wsl.localhost\Ubuntu\home\sam\IMG_1.JPG");
            check(organize != null && organize.Contains("Ubuntu"), "the rename and move tools leave a distro's files alone (" + organize + ")");

            // Docker Desktop's second disk, which WSL has no record of: beside its distro's own, also where both were moved to
            var docker = Wsl.FromRecord("docker-desktop", @"\\?\C:\Users\Sam\AppData\Local\Docker\wsl\main", "ext4.vhdx", 2, 1);
            var moved = Wsl.FromRecord("docker-desktop", @"D:\Docker\DockerDesktopWSL\main\", null, 2, 1);
            check(docker.DataDisk == @"C:\Users\Sam\AppData\Local\Docker\wsl\disk\docker_data.vhdx" && moved.DataDisk == @"D:\Docker\DockerDesktopWSL\disk\docker_data.vhdx" &&
                  distros[0].DataDisk == "" && distros[1].DataDisk == "" && Wsl.FromRecord("docker-desktop", @"C:\Old\LocalState", null, 1, 1).DataDisk == "",
                "Docker Desktop's distro names the disk its images are on, beside its own; no other distro has one (" + docker.DataDisk + ")");
            distros.Add(docker);
            string data = Wsl.WhyLeftAlone(@"C:\Users\Sam\AppData\Local\Docker\wsl\disk\docker_data.vhdx", distros);
            check(data != null && data.Contains("Docker") && Wsl.WhyLeftAlone(@"c:\users\sam\appdata\local\docker\wsl\disk\DOCKER_DATA.VHDX", distros) != null &&
                  Wsl.WhyLeftAlone(@"C:\Users\Sam\AppData\Local\Docker\wsl\disk\other.vhdx", distros) == null && Wsl.WhyLeftAlone(@"C:\Backup\docker_data.vhdx", distros) == null,
                "the disk Docker keeps its images on may not be deleted either; a file beside it, or one of its name elsewhere, may");

            // a folder that holds any of these goes with it: as protected as what it holds
            string[] holders =
            {
                @"C:\Users\Sam\AppData\Local\wsl\u", @"C:\Users\Sam\AppData\Local\wsl", @"c:\users\sam\appdata\local\WSL\", @"C:\Users",
                @"C:\Users\Sam\AppData\Local\Packages\Old\LocalState", @"C:\Users\Sam\AppData\Local\Packages\Old",
                @"C:\Users\Sam\AppData\Local\Docker\wsl\main", @"C:\Users\Sam\AppData\Local\Docker\wsl\disk", @"C:\Users\Sam\AppData\Local\Docker\wsl", @"C:\Users\Sam\AppData\Local\Docker",
            };
            string[] free =
            {
                @"C:\Users\Sam\AppData\Local\wsl\u2", @"C:\Users\Sam\AppData\Local\wsl\u\logs", @"C:\Users\Sam\AppData\Local\ws", @"D:\Users\Sam\AppData\Local\wsl",
                @"C:\Users\Sam\Documents", @"C:\Users\Sam\AppData\Local\Docker\log", @"C:\Users\Sam\AppData\Local\Docker\wsl\disk2", @"\\server\Users", "",
                // what is itself the disk, or inside the distro, holds nothing: that is said by the check above
                @"C:\Users\Sam\AppData\Local\wsl\u\ext4.vhdx", @"C:\Users\Sam\AppData\Local\Packages\Old\LocalState\rootfs",
            };
            var notHeld = holders.Where(f => Wsl.WhyHolderLeftAlone(f, distros) == null).ToList();
            var held = free.Where(f => Wsl.WhyHolderLeftAlone(f, distros) != null).ToList();
            string ubuntu = Wsl.WhyHolderLeftAlone(holders[0], distros), dockers = Wsl.WhyHolderLeftAlone(holders[7], distros);
            check(notHeld.Count == 0 && ubuntu.Contains("Ubuntu") && dockers.Contains("Docker Desktop"),
                "a folder with a distro's disk, a WSL 1 distro or Docker's disk anywhere inside may not be deleted" + (notHeld.Count == 0 ? "" : ": allowed " + string.Join(", ", notHeld)));
            check(held.Count == 0, "a folder beside one of them, inside one, of a longer or shorter name, or on another drive is not held back by this" + (held.Count == 0 ? "" : ": held " + string.Join(", ", held)));

            // a distro's folder moved to another drive and linked back: the record names the link, a scan of the other
            // drive finds the disk under the path that drive has it (asked of the drive; made up here)
            var linked = Wsl.FromRecord("Moved", @"C:\Users\Sam\AppData\Local\wsl\m", null, 2, 1);
            linked.RealDiskFile = @"D:\Moved\wsl\m\ext4.vhdx";
            var linkedOne = Wsl.FromRecord("MovedOne", @"C:\Users\Sam\AppData\Local\Packages\One\LocalState", null, 1, 1);
            linkedOne.RealFolder = @"E:\One\LocalState\rootfs";
            docker.RealDataDisk = @"D:\Moved\Docker\wsl\disk\docker_data.vhdx";
            distros.Add(linked);
            distros.Add(linkedOne);
            string[] kept =
            {
                @"D:\Moved\wsl\m\ext4.vhdx", @"C:\Users\Sam\AppData\Local\wsl\m\ext4.vhdx", @"E:\One\LocalState\rootfs\etc\passwd", @"E:\One\LocalState\rootfs",
                @"D:\Moved\Docker\wsl\disk\docker_data.vhdx",
            };
            string[] keptFolders = { @"D:\Moved\wsl\m", @"D:\Moved\wsl", @"D:\Moved", @"E:\One\LocalState", @"E:\One", @"D:\Moved\Docker\wsl\disk", @"D:\Moved\Docker" };
            check(kept.All(p => Wsl.WhyLeftAlone(p, distros) != null) && keptFolders.All(p => Wsl.WhyHolderLeftAlone(p, distros) != null) &&
                  Wsl.WhyLeftAlone(@"D:\Moved\wsl\m\notes.txt", distros) == null && Wsl.WhyLeftAlone(@"E:\One\LocalState\other.txt", distros) == null &&
                  Wsl.WhyHolderLeftAlone(@"D:\Moved\wsl\m2", distros) == null && Wsl.WhyHolderLeftAlone(@"D:\Other", distros) == null && Wsl.WhyHolderLeftAlone(@"E:\One\LocalState\rootfs\etc", distros) == null,
                "a distro moved to another drive and linked back is known under both paths: its disk, its files, Docker's disk, and the folders they are in");
        }

        const string Mounts =
            "m /dev/sdc ext4 /\n" +
            "m rootfs rootfs /init\n" +
            "m proc proc /proc\n" +
            "m C:\\134 9p /mnt/c\n" +
            "m /dev/sdc ext4 /srv/again\n" +
            "m /dev/sde ext4 /mnt/data\n" +
            "m /dev/sde ext4 /var/lib/docker/also\\040here\n" +
            "m /dev/loop3 squashfs /snap/core/1\n";

        static FileTree Read(string listing, string path, out WslScanner.Listing list, out int links)
        {
            Wsl.TryParse(path, out _, out string linux);
            list = new WslScanner.Listing(path, linux, new ScanProgress());
            list.Read(new MemoryStream(Encoding.UTF8.GetBytes(listing)), CancellationToken.None);
            return WslScanner.Build(list, path, SizeMetric.OnDisk, 30, out links);
        }

        /// <summary>A whole distro: its own files, what is mounted into it, links, a file with two names, odd names.</summary>
        static void Whole(Action<bool, string> check)
        {
            const string root = @"\\wsl.localhost\Ubuntu";
            string listing = Mounts +
                "41ed 4096 8 1700000000 2 20 /\n" +
                "41ed 4096 8 1700000100 11 3 /home\n" +
                "41ed 4096 8 1700000200 12 4 /home/sam\n" +
                "81a4 5000 16 1700000300 13 1 /home/sam/notes one.txt\n" +
                "81a4 10 8 -86400 14 1 /home/sam/10:30 r\u00E9sum\u00E9.txt\n" +          // a colon, letters beyond ASCII, a time before 1970
                "81a4 1048576 2048 1700000400 20 2 /home/sam/big.bin\n" +                  // one file ...
                "a1ff 7 0 1700000500 15 1 /home/sam/link\n" +                              // a link: its target's name is all it has
                "41ed 4096 8 1700000600 16 2 /home/sam/projects\n" +
                "81a4 1073741824 8 1700000700 17 1 /home/sam/projects/sparse.img\n" +     // a gigabyte long, 4 KB on the disk
                "41ed 4096 8 1700000800 30 2 /opt\n" +
                "81a4 1048576 2048 1700000400 20 2 /opt/big-again.bin\n" +                 // ... with a second name here
                "81a4 2843648 5560 1700000900 1 1 /init\n" +                                // mounted: from another file system
                "4168 0 0 1700001000 1 9 /proc\n" +
                "41ff 4096 8 1700001100 1 1 /mnt\n" +
                "41ff 4096 8 1700001200 1 1 /mnt/c\n" +
                "41ed 4096 8 1700001300 2 5 /mnt/data\n" +
                "41ed 4096 8 1700001400 40 2 /srv\n" +
                "41ed 4096 8 1700000000 2 20 /srv/again\n" +                                // this same disk, mounted a second time:
                "41ed 4096 8 1700000100 11 3 /srv/again/home\n" +                           // find goes in, and everything in there
                "81a4 5000 16 1700000300 13 1 /srv/again/home/notes one.txt\n" +           // has been counted already
                "41ed 4096 8 1700001500 41 2 /srv/real\n" +
                "81a4 100 8 1700001600 42 1 /srv/real/kept.txt\n" +
                "end 0\n";
            var t = Read(listing, root, out var list, out int links);
            int At(string path) => t.FindByPath(root + path);
            int notes = At(@"\home\sam\notes one.txt"), odd = At("\\home\\sam\\10\uF03A30 r\u00E9sum\u00E9.txt"), big = At(@"\home\sam\big.bin"), again = At(@"\opt\big-again.bin");
            int link = At(@"\home\sam\link"), sparse = At(@"\home\sam\projects\sparse.img"), init = At(@"\init"), c = At(@"\mnt\c"), data = At(@"\mnt\data"), proc = At(@"\proc");
            int bind = At(@"\srv\again"), kept = At(@"\srv\real\kept.txt");

            check(list.Ended && list.Skipped == 0 && list.FileSystem == "ext4" && t.FileSystem == "ext4" && t.ScanMethod == WslScanner.Method,
                $"a distro's list is read to its end, and says which file system it is ({list.FileSystem}; {list.Entries} entries, {list.Skipped} left out)");
            check(notes >= 0 && t.Size[notes] == 5000 && t.Alloc[notes] == 16 * 512 && !t.IsDir(notes) && At(@"\home\sam") >= 0 && t.IsDir(At(@"\home\sam")) &&
                  t.Modified[notes] == DateTime.SpecifyKind(new DateTime(1970, 1, 1), DateTimeKind.Utc).AddSeconds(1700000300).ToFileTimeUtc(),
                "a file has its length, the room it takes (blocks of 512 bytes) and its time; folders hold what is in them");
            check(odd >= 0 && t.Size[odd] == 10 && t.Modified[odd] == 0,
                "a name with a colon and letters beyond English is kept as Windows shows it; a time before 1970 is no time");
            check(link >= 0 && !t.IsDir(link) && (t.Flags[link] & NodeFlags.Reparse) != 0 && t.Alloc[link] == 0 &&
                  sparse >= 0 && t.Size[sparse] == 1L << 30 && t.Alloc[sparse] == 4096 && (t.Flags[sparse] & NodeFlags.Sparse) != 0,
                "a link is a link (not followed), and a file with holes takes the room it really takes");
            long bigTotal = (big >= 0 ? t.Alloc[big] : 0) + (again >= 0 ? t.Alloc[again] : 0);
            check(big >= 0 && again >= 0 && links == 1 && bigTotal == 2048 * 512 && t.HardLinkDuplicateBytes == 2048 * 512,
                $"a file with two names is counted once ({Format.Bytes(bigTotal)} for both names together)");
            check(init >= 0 && t.Alloc[init] == 0 && t.Size[init] == 0 && (t.Flags[init] & NodeFlags.Reparse) != 0 &&
                  c >= 0 && (t.Flags[c] & NodeFlags.Junction) != 0 && proc >= 0 && (t.Flags[proc] & NodeFlags.Junction) != 0 && data >= 0 && (t.Flags[data] & NodeFlags.Junction) != 0,
                "what is mounted into the distro - a Windows drive, /proc, another disk, the file /init - is named, takes no room, and is not gone into");
            check(bind >= 0 && (t.Flags[bind] & NodeFlags.Junction) != 0 && t.ChildCount[bind] == 0 && At(@"\srv\again\home") < 0 && kept >= 0 && t.Alloc[kept] == 4096,
                "the same disk mounted a second time is not counted a second time, and what comes after it in the list is read as before");
            long expected = 16 * 512 + 8 * 512 + 2048 * 512 + 0 + 4096 + 4096;   // notes, the odd name, big (once), the link, sparse, kept
            // eight names: those six, the second name of big, and /init (named, though it takes no room here)
            check(t.Alloc[t.Root] == expected && t.Files[t.Root] == 8,
                $"the distro adds up to its own files only: {Format.Bytes(t.Alloc[t.Root])} in {t.Files[t.Root]} names (expected {Format.Bytes(expected)} in 8)");
            check(list.OtherDisks.Count == 1 && list.OtherDisks[0] == "/mnt/data",
                "another disk mounted in the distro is reported once, where it is mounted first - not this disk again, not a snap's image (" + string.Join(", ", list.OtherDisks) + ")");
        }

        /// <summary>A folder of a distro on a disk of its own, as Docker's is; and a list that names a file before its folder.</summary>
        static void Folder(Action<bool, string> check)
        {
            const string root = @"\\wsl.localhost\docker-desktop\mnt\data";
            string listing = Mounts +
                "41ed 4096 8 1700009000 2 4 /mnt/data\n" +                         // the folder's own line: changed after all that is in it
                "41ed 4096 8 1700000100 11 3 /mnt/data/images\n" +
                "81a4 300 8 1700000200 12 1 /mnt/data/images/layer.tar\n" +
                "81a4 700 8 1700000300 13 1 /mnt/data/volumes/db/store.bin\n" +   // its folders were never named
                "81a4 50 8 1700000400 14 1 /mnt/data/volumes/db/log\n" +
                "81a4 20 8 1700000500 15 1 /mnt/data/top.txt\n" +
                "end 1\n";                                                         // find met an error on the way: the list is whole all the same
            var t = Read(listing, root, out var list, out _);
            int layer = t.FindByPath(root + @"\images\layer.tar"), store = t.FindByPath(root + @"\volumes\db\store.bin"), log = t.FindByPath(root + @"\volumes\db\log");
            int db = t.FindByPath(root + @"\volumes\db"), top = t.FindByPath(root + @"\top.txt");
            check(list.Ended && list.FileSystem == "ext4" && layer >= 0 && top >= 0 && t.Parent[top] == t.Root && t.Files[t.Root] == 4 && t.Alloc[t.Root] == 4 * 4096 &&
                  // (a folder's time in a tree is the newest of its own and of what is in it: here its own)
                  t.Modified[t.Root] == DateTime.SpecifyKind(new DateTime(1970, 1, 1), DateTimeKind.Utc).AddSeconds(1700009000).ToFileTimeUtc(),
                $"a folder inside a distro is scanned on its own, on the file system it is on, and its own line gives its time ({t.Files[t.Root]} files, {Format.Bytes(t.Alloc[t.Root])})");
            check(store >= 0 && log >= 0 && db >= 0 && t.IsDir(db) && t.Parent[store] == db && t.Parent[log] == db && t.ChildCount[db] == 2,
                "a file whose folders the list never named still lands in them (each folder made once)");
            check(list.OtherDisks.Count == 0, "other disks are only reported by a scan of the whole distro");
        }

        /// <summary>The lines GNU find writes itself (copied from findutils 4.9.0): the kind as a letter, the time with its fraction.</summary>
        static void ByFind(Action<bool, string> check)
        {
            const string root = @"\\wsl.localhost\Ubuntu";
            string listing = "m /dev/sdc ext4 /\n" +
                "td 4096 8 1796064103.4460795300 2 20 /\n" +
                "td 4096 8 1796064103.4460795300 1176093 1 /etc\n" +
                "tf 878 8 1782265564.0000000000 180132 1 /etc/passwd\n" +
                "tl 12 0 1796064103.4459609340 1176106 1 /etc/mtab\n" +
                "td 0 0 1796064103.5488820690 3 4 /dev\n" +
                "tc 0 0 1796064103.5488820690 5 1 /dev/null\n" +
                "end 0\n";
            var t = Read(listing, root, out var list, out _);
            int passwd = t.FindByPath(root + @"\etc\passwd"), mtab = t.FindByPath(root + @"\etc\mtab"), nul = t.FindByPath(root + @"\dev\null"), etc = t.FindByPath(root + @"\etc");
            check(list.Ended && list.Skipped == 0 && passwd >= 0 && t.Size[passwd] == 878 && t.Alloc[passwd] == 4096 && etc >= 0 && t.IsDir(etc) &&
                  t.Modified[passwd] == DateTime.SpecifyKind(new DateTime(1970, 1, 1), DateTimeKind.Utc).AddSeconds(1782265564).ToFileTimeUtc() &&
                  mtab >= 0 && !t.IsDir(mtab) && (t.Flags[mtab] & NodeFlags.Reparse) != 0 && nul >= 0 && !t.IsDir(nul) && t.Alloc[nul] == 0 && t.Files[t.Root] == 3,
                $"the lines find writes by itself (GNU's -printf) are read the same: a file, a folder, a link, a device ({t.Files[t.Root]} files, {list.Skipped} left out)");
            string script = WslScanner.Script("/");
            check(script.Contains("-printf 't%y %s %b %T@ %i %n %p\\n'") && script.Contains("-exec stat -c '%f %s %b %Y %i %h %n' {} +") && script.Contains("-xdev") && script.EndsWith("echo \"end $?\"\n", StringComparison.Ordinal),
                "the distro is asked for the quick list where its find can write one, for the plain one where it cannot, and both stay on one file system");
        }

        static void Broken(Action<bool, string> check)
        {
            const string root = @"\\wsl.localhost\Ubuntu";
            string head = "m /dev/sdc ext4 /\n41ed 4096 8 1700000000 2 20 /\n81a4 5 8 1700000100 3 1 /a.txt\n";
            // a name with a line break in it: its second half is no line of the list
            var broken = Read(head + "81a4 9 8 1700000200 4 1 /two\nlines.txt\n81a4 7 8 1700000300 5 1 /b.txt\nend 0\n", root, out var list, out _);
            check(list.Ended && list.Skipped == 1 && broken.FindByPath(root + @"\b.txt") >= 0 && broken.Files[broken.Root] == 3,
                $"a line that is not one of the list's is left out and counted; the rest is read ({list.Skipped} left out, {broken.Files[broken.Root]} files)");
            // the list stops: no "end"
            Read(head, root, out var cut, out _);
            check(!cut.Ended && cut.Entries == 2, "a list without its last line is known to have stopped part of the way");
            // wsl.exe's own complaint where the list should be
            Read("There is no distribution with the supplied name.\n", root, out var none, out _);
            check(!none.Ended && none.Entries == 0 && none.FirstSkipped.StartsWith("There is no distribution", StringComparison.Ordinal),
                "what WSL says when there is no such distro is kept, to be shown as the reason");
        }

        /// <summary>Nothing scans a distro by itself: not the checks, not a schedule of all drives.</summary>
        static void NeverByItself(Action<bool, string> check)
        {
            const string root = @"\\wsl.localhost\SpaceTide-Test-Distro";
            var oldSets = Settings.Current.ScanSets.ToList();
            var oldSchedule = Settings.Current.Schedule;
            string oldLast = Settings.Current.LastScan;
            try
            {
                ScanCache.DeleteAll();
                var t = Read("m /dev/sdc ext4 /\n41ed 4096 8 1700000000 2 20 /\n81a4 5 8 1700000100 3 1 /a.txt\nend 0\n", root, out _, out _);
                t.RequestedPath = root;
                t.VolumeRoot = Wsl.BridgeRoot + "SpaceTide-Test-Distro\\";
                t.ScannedAt = DateTime.Now.AddDays(-3);
                ScanCache.Save(t);
                string set = ScanSet.Canonical(new[] { Path.GetTempPath(), root });
                Settings.Current.ScanSets.Clear();
                Settings.Current.ScanSets.Add(set);
                Settings.Current.LastScan = root;
                Settings.Current.CheckEveryHours = 1;
                var saved = ScanCache.List();
                var watched = BackgroundTasks.Watched();
                check(saved.Count == 1 && Wsl.Touches(saved[0].Target) && Wsl.Touches(set) && watched.Count == 0 && BackgroundTasks.DueNow(DateTime.Now.AddDays(1)).Count == 0,
                    $"a saved scan of a distro, three days old and the last one on screen, is never brought up to date by a check ({saved.Count} saved, {watched.Count} watched)");
                var reopened = ScanCache.Load(saved[0].File, 30);
                check(reopened.ScanMethod == WslScanner.Method && Format.ScanName(reopened.ScanMethod) != "Fast scan" && (reopened.FileId == null || reopened.JournalId == 0),
                    "opened again from its saved copy it is still a Linux scan: not one the app scans again at start");
            }
            finally
            {
                Settings.Current.ScanSets.Clear();
                Settings.Current.ScanSets.AddRange(oldSets);
                Settings.Current.Schedule = oldSchedule;
                Settings.Current.LastScan = oldLast;
                ScanCache.DeleteAll();
            }
        }
    }
}
