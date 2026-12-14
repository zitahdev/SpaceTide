using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// The duplicate search's direct drive reads (RawFiles), without administrator rights:
    /// <list type="bullet">
    /// <item>where a file's bytes lie, worked out from made-up runs;</item>
    /// <item>reads from a made-up drive image;</item>
    /// <item>real files mapped and sorted out (old, new, compressed, changed);</item>
    /// <item>whole searches with a reader that stands in for the volume - a correct one, and one that is wrong and
    /// must be caught by the trial.</item>
    /// </list>
    /// As an administrator, also a search that reads the real drive.
    /// </summary>
    static unsafe class DriveReadFixtures
    {
        static RawFiles.Run R(long vcn, long next, long lcn) => new RawFiles.Run { Vcn = vcn, NextVcn = next, Lcn = lcn };

        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- duplicates read straight from the drive --");
            Plans(check);
            Image(check);
            Records(check);
            Directory.CreateDirectory(dir);
            RealFiles(Path.Combine(dir, "map"), check);
            Searches(sb, Path.Combine(dir, "search"), check);
        }

        // ------------------------------------------------------------------ where the bytes are

        static void Plans(Action<bool, string> check)
        {
            var one = new List<RawFiles.Run> { R(0, 10, 100) };
            var p = RawFiles.Plan(one, 4096, 512, 0, 16384);
            check(p != null && p.Count == 1 && p[0].VolumeOffset == 409600 && p[0].Length == 16384 && p[0].Skip == 0 && p[0].Take == 16384,
                "drive reads: the first 16 KB of a file in one piece are one read at its first cluster");

            p = RawFiles.Plan(one, 4096, 512, 40000 - 16384, 16384);
            check(p != null && p.Count == 1 && p[0].VolumeOffset == 433152 && p[0].Skip == 64 && p[0].Take == 16384 && p[0].Length == 16896,
                "drive reads: the last 16 KB, which start mid-sector, are read from the sector before, whole sectors");

            var multi = new List<RawFiles.Run> { R(0, 2, 100), R(2, 5, 50), R(5, 8, -1) };
            p = RawFiles.Plan(multi, 4096, 512, 4000, 6000);
            check(p != null && p.Count == 2 && p[0].VolumeOffset == 413184 && p[0].Skip == 416 && p[0].Take == 4192 && p[0].Length == 4608 &&
                  p[1].VolumeOffset == 204800 && p[1].Skip == 0 && p[1].Take == 1808 && p[1].Length == 2048,
                "drive reads: a range across two pieces of a file is two reads, each in its own piece");
            check(RawFiles.Plan(multi, 4096, 512, 5 * 4096, 10) == null, "drive reads: a range where the file has no clusters (sparse, compressed) is not read");
            check(RawFiles.Plan(multi, 4096, 512, 8 * 4096, 1) == null, "drive reads: a range past where the file's clusters are known is not read");
            check(RawFiles.Plan(new List<RawFiles.Run> { R(0, 2, 100), R(3, 5, 7) }, 4096, 512, 2 * 4096, 1) == null,
                "drive reads: a gap between the pieces is not read");

            p = RawFiles.Plan(new List<RawFiles.Run> { R(0, 1000, 10) }, 4096, 512, 100, 3 << 20, 1 << 20);
            check(p != null && p.All(x => x.Length <= 1 << 20 && x.Length % 512 == 0) && p.Sum(x => (long)x.Take) == 3 << 20 && p[0].Skip == 100,
                "drive reads: a long range is read in parts no larger than the largest read");

            p = RawFiles.Plan(new List<RawFiles.Run> { R(0, 4, 1000) }, 65536, 4096, 70000, 16384);
            check(p != null && p.Count == 1 && p[0].Length % 4096 == 0 && p[0].Skip < 4096 && p[0].Take == 16384 &&
                  p[0].VolumeOffset + p[0].Length <= (1000 + 4) * 65536L,
                "drive reads: with 64 KB clusters and 4 KB sectors only the sectors needed are read");
        }

        static void Image(Action<bool, string> check)
        {
            const int cs = 4096, sec = 512;
            var image = new byte[256 * cs];
            new Random(3).NextBytes(image);
            var runs = new List<RawFiles.Run> { R(0, 7, 200), R(7, 8, 3), R(8, 30, 100), R(30, 40, 10) };
            long size = 40L * cs - 1234;
            var file = new byte[size];
            foreach (var r in runs)
            {
                long n = Math.Min((r.NextVcn - r.Vcn) * cs, size - r.Vcn * cs);
                Array.Copy(image, r.Lcn * cs, file, r.Vcn * cs, n);
            }
            bool outside = false;
            RawFiles.VolumeRead read = (o, dst, len) =>
            {
                bool inFile = runs.Any(r => o >= r.Lcn * cs && o + len <= r.NextVcn * cs - r.Vcn * cs + r.Lcn * cs);
                if (o % sec != 0 || len % sec != 0 || !inFile) outside = true;
                if (o < 0 || o + len > image.Length) return false;
                Marshal.Copy(image, (int)o, (IntPtr)dst, len);
                return true;
            };
            IntPtr mem = Marshal.AllocHGlobal(RawFiles.MaxRead);
            try
            {
                byte* scratch = (byte*)mem;
                var ends = new byte[2 * 16384];
                var head = RawFiles.Plan(runs, cs, sec, 0, 16384);
                var tail = RawFiles.Plan(runs, cs, sec, size - 16384, 16384);
                bool ok = head != null && tail != null &&
                          RawFiles.Fill(head, read, scratch, ends, 0, null, CancellationToken.None) &&
                          RawFiles.Fill(tail, read, scratch, ends, 16384, null, CancellationToken.None);
                check(ok && ends.Take(16384).SequenceEqual(file.Take(16384)) && ends.Skip(16384).SequenceEqual(file.Skip((int)size - 16384)),
                    "drive reads: the first and last 16 KB of a file in four pieces, read from a drive image, are the file's");

                var want = new XxHash64();
                want.Update(file, 0, file.Length);
                ulong expected = want.Digest();
                foreach (int max in new[] { 8192, RawFiles.MaxRead })
                {
                    var x = new XxHash64();
                    var all = RawFiles.Plan(runs, cs, sec, 0, size, max);
                    ok = all != null && RawFiles.Fill(all, read, scratch, null, 0, x, CancellationToken.None);
                    check(ok && x.Digest() == expected, $"drive reads: the whole file, read in parts of up to {Format.Bytes(max)}, hashes as the file does");
                }
                check(!outside, "drive reads: every read is whole sectors inside the file's own clusters");
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        // ------------------------------------------------------------------ how far a file was written, from its record

        static void Records(Action<bool, string> check)
        {
            const ushort seq = 7;
            const int no = 1234;
            long frn = ((long)seq << 48) | no;
            byte[] Make(Action<SyntheticMft.Writer> fill, ushort flags = 1, ushort sq = seq, ulong baseRef = 0)
            {
                var w = new SyntheticMft.Writer(no, sq, flags, baseRef);
                fill(w);
                return w.Done();
            }
            string Sizes(byte[] rec, out long end, out long written, out bool stored)
            {
                fixed (byte* p = rec) return RawFiles.RecordSizes(p, rec.Length, frn, out end, out written, out stored);
            }
            var info = new byte[0x48];

            var full = Make(w => { w.Resident(0x10, info); w.Outside(0x80, 3_002_368, 3_000_000, lcn: 100, clusters: 16); });
            string why = Sizes((byte[])full.Clone(), out long e, out long wr, out bool stored);
            check(why == null && e == 3_000_000 && wr == 3_000_000 && stored, $"drive reads: a record as stored on the drive gives the file's end and how far it was written ({why ?? e + "/" + wr})");

            // handed out with its sectors already fixed up: the same sizes
            var fixedUp = (byte[])full.Clone();
            ushort usa = (ushort)(fixedUp[4] | fixedUp[5] << 8);
            for (int k = 1; k <= SyntheticMft.Rec / 512; k++)
            {
                fixedUp[k * 512 - 2] = fixedUp[usa + 2 * k];
                fixedUp[k * 512 - 1] = fixedUp[usa + 2 * k + 1];
            }
            why = Sizes(fixedUp, out e, out wr, out stored);
            check(why == null && e == 3_000_000 && wr == 3_000_000 && !stored, "drive reads: a record handed out already fixed up gives the same sizes");

            // a cache file as found on a real PC: 264 KB set aside, 11 KB of it written
            why = Sizes(Make(w => { w.Resident(0x10, info); w.Outside(0x80, 270_336, 270_336, lcn: 50, clusters: 66, written: 11_742); }), out e, out wr, out _);
            check(why == null && e == 270_336 && wr == 11_742, "drive reads: a file whose end was set aside but never written says so in its record");

            why = Sizes(Make(w => w.Resident(0x80, new byte[300])), out e, out wr, out _);
            check(why == null && e == 300 && wr == 300, "drive reads: data kept inside the record counts as written");
            check(Sizes(Make(w => w.Outside(0x80, 8192, 5000, lcn: 9, clusters: 2), sq: 8), out _, out _, out _) == "its record is another file's",
                "drive reads: a record whose sequence number is not the file's (the record was reused) is not used");
            check(Sizes(Make(w => w.Outside(0x80, 8192, 5000, lcn: 9, clusters: 2), flags: 3), out _, out _, out _) == "its record is another file's",
                "drive reads: a folder's record is not used");
            check(Sizes(Make(w => w.Outside(0x80, 8192, 5000, lcn: 9, clusters: 2), baseRef: 99), out _, out _, out _) == "its record is another file's",
                "drive reads: an extension record is not used as the file's own");
            check(Sizes(Make(w => w.Outside(0x80, 8192, 5000, "Zone.Identifier", 9, 2)), out _, out _, out _) == "its record has no data",
                "drive reads: a named stream is not taken for the file's data");
            check(Sizes(Make(w => { w.Resident(0x10, info); w.Resident(0x20, new byte[0x20]); }), out _, out _, out _) == "its sizes are not in its own record",
                "drive reads: with its data listed in another record, the file is read the normal way");
        }

        // ------------------------------------------------------------------ real files (no administrator rights needed)

        static void MakeOld(string path)
        {
            var old = DateTime.UtcNow.AddDays(-2);
            File.SetCreationTimeUtc(path, old);
            File.SetLastWriteTimeUtc(path, old);
        }

        static void Write(string path, byte[] data)
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);   // on the drive, not only in memory: the direct reads below (as an administrator) read the drive
            }
        }

        static void RealFiles(string dir, Action<bool, string> check)
        {
            Directory.CreateDirectory(dir);
            var vol = VolumeInfo.ForPath(dir);
            if (!vol.IsNtfs || !vol.IsLocal)
            {
                check(true, "drive reads: real files skipped - " + dir + " is not on a local NTFS drive");
                return;
            }
            Native.GetVolumeInformationW(vol.Root, null, 0, out uint serial, out _, out _, null, 0);
            long cs = vol.ClusterSize;
            long now = DateTime.UtcNow.ToFileTimeUtc();
            var data = new byte[3_000_000];
            new Random(9).NextBytes(data);
            string f = Path.Combine(dir, "mapped.bin");
            Write(f, data);

            string why = RawFiles.Examine(f, data.Length, true, 16384, serial, cs, now, out var map);
            map?.Dispose();
            check(why == "made or changed in the last " + RawFiles.RecentMinutes + " minutes", "drive reads: a file just made is read the normal way (" + why + ")");

            MakeOld(f);
            why = RawFiles.Examine(f, data.Length, true, 16384, serial, cs, now, out map);
            using (map)
            {
                long clusters = (data.Length + cs - 1) / cs;
                bool covered = map != null && map.Head.Count > 0 && map.Head[0].Vcn == 0 && map.Head.Last().NextVcn >= clusters &&
                               map.Head.All(r => r.Lcn >= 0) && map.Head.Zip(map.Head.Skip(1), (x, y) => x.NextVcn == y.Vcn).All(b => b);
                check(why == null && covered, $"drive reads: a plain older file is mapped, every cluster ({clusters:N0} in {map?.Head.Count ?? 0} pieces)" + (why != null ? ": " + why : ""));
                if (map != null)
                {
                    long mid = clusters / 2;
                    var runs = new List<RawFiles.Run>();
                    bool ok = RawFiles.GetRuns(map.Handle, mid, mid + 1, runs);
                    check(ok && runs.Count > 0 && runs[0].Vcn <= mid && mid < runs[0].NextVcn,
                        "drive reads: asked from the middle of a file, Windows answers from the start of the piece that holds it, and that is used");
                }
            }
            why = RawFiles.Examine(f, data.Length, false, 16384, serial, cs, now, out map);
            using (map)
            {
                long tailVcn = (data.Length - 16384) / cs;
                check(why == null && map.Head[0].Vcn == 0 && map.Tail.Count > 0 && map.Tail[0].Vcn <= tailVcn && tailVcn < map.Tail[0].NextVcn,
                    "drive reads: for the ends, where the first and the last 16 KB lie");
            }
            why = RawFiles.Examine(f, data.Length + 1, false, 16384, serial, cs, now, out map);
            map?.Dispose();
            check(why == "changed since the scan", "drive reads: a file whose size changed since the scan is read the normal way");
            why = RawFiles.Examine(f, data.Length, false, 16384, serial ^ 1, cs, now, out map);
            map?.Dispose();
            check(why == "on another drive", "drive reads: a file on another volume than the drive's letter (a mounted folder) is read the normal way");

            string c = Path.Combine(dir, "compressed.bin");
            Write(c, data);
            bool compressed = Compress(c);
            MakeOld(c);
            if (compressed)
            {
                why = RawFiles.Examine(c, data.Length, false, 16384, serial, cs, now, out map);
                map?.Dispose();
                check(why == "compressed, sparse, encrypted or a link", "drive reads: an NTFS-compressed file is read the normal way (" + why + ")");
            }
            else check(true, "drive reads: compression check skipped - this drive would not compress a file");

            // a file in many pieces (a sparse file: 64 KB written every MB, holes between), asked one piece at a time, so
            // that Windows answers "more data" and the rest is asked for where the last answer ended
            string sp = Path.Combine(dir, "pieces.bin");
            using (var fs = new FileStream(sp, FileMode.Create, FileAccess.ReadWrite))
            {
                const uint FSCTL_SET_SPARSE = 0x900C4;
                Native.DeviceIoControl(fs.SafeFileHandle, FSCTL_SET_SPARSE, null, 0, null, 0, out _, IntPtr.Zero);
                var chunk = new byte[65536];
                new Random(4).NextBytes(chunk);
                for (int i = 0; i < 8; i++)
                {
                    fs.Seek(i * (1L << 20), SeekOrigin.Begin);
                    fs.Write(chunk, 0, chunk.Length);
                }
                fs.SetLength(8L << 20);
                fs.Flush(true);
            }
            using (var h = Native.CreateFileW(@"\\?\" + sp, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero,
                       Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                long n = (8L << 20) / cs;
                var many = new List<RawFiles.Run>();
                var one = new List<RawFiles.Run>();
                bool a = RawFiles.GetRuns(h, 0, n, many), b = RawFiles.GetRuns(h, 0, n, one, capacity: 1);
                check(a && b && many.Count >= 8 && many.SequenceEqual(one) && many.Any(r => r.Lcn < 0),
                    $"drive reads: a file in {many.Count} pieces is mapped the same asked all at once or one piece at a time");
                check(RawFiles.Plan(many, cs, (int)vol.SectorSize, 0, 65536) != null && RawFiles.Plan(many, cs, (int)vol.SectorSize, 65536, 1) == null,
                    "drive reads: in a sparse file the written part could be read straight from the drive, a hole not");
            }
        }

        static bool Compress(string path)
        {
            const uint FSCTL_SET_COMPRESSION = 0x9C040;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            {
                short format = 1;   // COMPRESSION_FORMAT_DEFAULT
                return Native.DeviceIoControl(fs.SafeFileHandle, FSCTL_SET_COMPRESSION, &format, 2, null, 0, out _, IntPtr.Zero);
            }
        }

        // ------------------------------------------------------------------ whole searches

        /// <summary>Stands in for the volume: reads the file the normal way at the offset the volume offset stands for.</summary>
        static RawFiles.VolumeRead Loopback(RawFiles.FileMap map, string path) => (o, dst, len) =>
        {
            long cs = map.Cluster;
            if (o % 512 != 0 || len % 512 != 0) return false;
            foreach (var r in map.Head.Concat(map.Tail))
            {
                long start = r.Lcn * cs, end = start + (r.NextVcn - r.Vcn) * cs;
                if (r.Lcn < 0 || o < start || o + len > end) continue;
                var tmp = new byte[len];
                using (var fs = new FileStream(@"\\?\" + path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(r.Vcn * cs + (o - start), SeekOrigin.Begin);
                    int got = 0, n;
                    while (got < len && (n = fs.Read(tmp, got, len - got)) > 0) got += n;   // past the end: zeros, as the rest of a cluster
                }
                Marshal.Copy(tmp, 0, (IntPtr)dst, len);
                return true;
            }
            return false;
        };

        /// <summary>A reader that is wrong (it reads zeros): the trial must catch it.</summary>
        static RawFiles.VolumeRead Zeros(RawFiles.FileMap map, string path) => (o, dst, len) =>
        {
            for (int i = 0; i < len; i++) dst[i] = 0;
            return true;
        };

        static string Sets(List<DuplicateGroup> groups) =>
            string.Join(" | ", groups.Select(g => string.Join(",", g.Files.Select(f => Path.GetFileName(f.Path)).OrderBy(n => n))).OrderBy(s => s));

        static void Searches(StringBuilder sb, string dir, Action<bool, string> check)
        {
            Directory.CreateDirectory(dir);
            var rnd = new Random(11);
            byte[] Bytes(int n) { var b = new byte[n]; rnd.NextBytes(b); return b; }
            var x = Bytes(600_000);
            foreach (var name in new[] { "x1.bin", "x2.bin", "x3.bin" }) Write(Path.Combine(dir, name), x);
            var mid = (byte[])x.Clone();
            mid[300_000] ^= 1;      // the ends match, the middle does not
            Write(Path.Combine(dir, "y-middle.bin"), mid);
            var last = (byte[])x.Clone();
            last[last.Length - 1] ^= 1;
            Write(Path.Combine(dir, "y-last.bin"), last);
            var z = Bytes(2_100_000);
            Write(Path.Combine(dir, "z1.bin"), z);
            Write(Path.Combine(dir, "z2.bin"), z);
            Write(Path.Combine(dir, "z3.bin"), Bytes(2_100_000));
            var w = Bytes(300_001);
            Write(Path.Combine(dir, "w1.bin"), w);
            Write(Path.Combine(dir, "w2.bin"), w);
            foreach (var f in Directory.GetFiles(dir)) MakeOld(f);

            var tree = ScanEngine.Scan(new ScanOptions { Path = dir, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);
            int scope = tree.FindByPath(dir);
            string normal = Sets(DuplicateFinder.Find(tree, scope, new DupOptions { MinSize = 100_000, ReadFromDrive = false }, new DupProgress(), CancellationToken.None));
            check(normal == "w1.bin,w2.bin | x1.bin,x2.bin,x3.bin | z1.bin,z2.bin", "drive reads: the files read the normal way make three sets (" + normal + ")");

            var loop = RawFiles.ForTests(Loopback);
            var p = new DupProgress();
            string direct = Sets(DuplicateFinder.Find(tree, scope, new DupOptions { MinSize = 100_000, RawForTests = loop }, p, CancellationToken.None));
            check(direct == normal, "drive reads: read straight from the (stand-in) drive, the same sets (" + direct + ")");
            // the ends of all 10 files, then the whole of the 8 whose ends match: all of them straight from the drive
            check(loop.RawReads == 18 && loop.Differed == 0, $"drive reads: every file was read straight from the drive, ends and whole ({loop.RawReads} reads; {loop.Summary()})");
            check(p.Summary.Contains("straight from the drive: 18 reads"), "drive reads: the search's summary says how its files were read");

            // Fail after one piece of a full read. The normal reader must hash the whole file and count the prefix once.
            bool retry = false, failed = false;
            var partial = RawFiles.ForTests((map, path) =>
            {
                var read = Loopback(map, path);
                int pieces = 0;
                return (offset, buffer, length) =>
                {
                    if (retry && ++pieces == 2) { failed = true; return false; }
                    return read(offset, buffer, length);
                };
            });
            var retryProgress = new DupProgress();
            var retryOptions = new DupOptions { MinSize = 100_000, RawForTests = partial, ProbeThreads = 1, Threads = 1,
                ReadForTests = (file, whole) => retry = whole && Path.GetFileName(file.Path) == "z1.bin" };
            string retried = Sets(DuplicateFinder.Find(tree, scope, retryOptions, retryProgress, CancellationToken.None));
            check(failed && retried == normal && retryProgress.BytesHashed == p.BytesHashed && retryProgress.Fraction == 1,
                  "drive reads: a partial direct read retried by path counts the checked bytes once and finds the same copies");

            var bad = RawFiles.ForTests(Zeros);
            string caught = Sets(DuplicateFinder.Find(tree, scope, new DupOptions { MinSize = 100_000, RawForTests = bad }, new DupProgress(), CancellationToken.None));
            check(caught == normal && bad.Differed > 0, $"drive reads: a drive that reads wrongly is caught on trial, and the sets are still right ({bad.Differed} differed; {caught})");

            if (!Elevation.IsAdministrator)
            {
                sb.AppendLine("SKIP  drive reads: the real drive (needs administrator rights; --check-drive-reads checks it at length)");
                return;
            }
            var real = RawFiles.ForSearch();
            var rp = new DupProgress();
            string onDrive = Sets(DuplicateFinder.Find(tree, scope, new DupOptions { MinSize = 100_000, RawForTests = real }, rp, CancellationToken.None));
            check(onDrive == normal && real.Differed == 0 && real.RawReads > 0,
                $"drive reads: read straight from the real drive, the same sets ({onDrive}; {real.Summary()})");
        }
    }
}
