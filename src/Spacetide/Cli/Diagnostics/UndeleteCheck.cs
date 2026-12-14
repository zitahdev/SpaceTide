using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Recover;

namespace Spacetide.Cli
{
    /// <summary>
    /// --verify-undelete &lt;a new or empty folder on the drive to test&gt; - undelete from start to finish on a real
    /// drive, with files of its own.  It touches nothing but that folder (and, for step 1, one file of its own in the
    /// Recycle Bin, which it takes out again):
    /// <list type="number">
    /// <item>Recycle Bin (no administrator rights): a picture is recycled the way the app recycles, found in the bin
    /// by the bin's own notes, put back, and compared with what was written.</item>
    /// <item>Deleted for good (administrator): eighteen files of the kinds people lose - text, pictures, archives, a
    /// PDF, films, music, a font, plain data, two of them in a folder that is deleted with them - are written, their bytes noted, and
    /// deleted.  The drive is then searched as --recover-deleted searches it, each file is rebuilt from what its
    /// record says, and the result is compared with what was written, byte for byte.  What the program says of each
    /// file without knowing the original ("complete", "erased" ...) must agree with that.  With --free-space, Windows
    /// is asked where it puts each file before it is deleted; the stretch of the drive they lay in is then searched
    /// as "Search free space" searches all of it, and every file that did not come back by its record is accounted
    /// for: found there byte for byte, erased, another file's by now - or still there, and not found.</item>
    /// </list>
    /// On a hard disk, a USB stick or a card every file should come back.  On an SSD the drive may erase them within
    /// seconds: the check then passes when it says so rather than calling an erased file complete.
    /// </summary>
    static class UndeleteCheck
    {
        internal sealed class Made
        {
            public string Name, Path;
            public long Length;
            public ulong Hash;
            public Proof Expect;
            public byte[] Bytes;
            /// <summary>Where Windows put it, asked while it was there: its pieces, each a first cluster and how many
            /// (null: it has no clusters of its own - so small that it lies in its record).</summary>
            public long[] Lcn, Clusters;
        }

        internal static ulong Hash(byte[] b)
        {
            var x = new XxHash64();
            x.Update(b, 0, b.Length);
            return x.Digest();
        }

        static ulong HashOf(Stream s)
        {
            var x = new XxHash64();
            var buf = new byte[1 << 16];
            using (s)
                for (int n; (n = s.Read(buf, 0, buf.Length)) > 0;) x.Update(buf, 0, n);
            return x.Digest();
        }

        /// <summary>Whether the search of free space finds this file at all when it lies there whole and in one piece:
        /// tried in memory, on a made-up drive that holds nothing else.  (It finds the kinds that say how long they are.)</summary>
        internal static bool Findable(byte[] bytes, int clusterSize)
        {
            long clusters = (bytes.Length + clusterSize - 1) / clusterSize, end = 16 + clusters + 16;
            ClusterRead read = (cluster, count, into) =>
            {
                for (int k = 0; k < count; k++)
                {
                    long c = cluster + k, from = (c - 16) * clusterSize;
                    bool its = c >= 16 && c < 16 + clusters;
                    for (int i = 0; i < clusterSize; i++)
                        into[k * clusterSize + i] = !its ? (byte)(0x60 + (c + i) % 23) : from + i < bytes.Length ? bytes[from + i] : (byte)0;
                }
                return true;
            };
            ClusterBits bits = (first, into) =>
            {
                if (first >= end) return 0;
                Array.Clear(into, 0, into.Length);
                return Math.Min(into.Length * 8L, end - first);
            };
            var f = FreeSpace.Search(clusterSize, 0, end, bits, read, null, CancellationToken.None);
            return f.Count > 0 && f.Cluster[0] == 16 && f.Bytes[0] == bytes.Length;
        }

        /// <summary>What became of the files that were looked for where they had lain, by name: found in free space
        /// with the same bytes; still there whole, and not found; found as a file that adds up and is not the one
        /// that lay there; where it lay not known.  Wrong: answers that are faults of the program.</summary>
        internal sealed class WhereTheyLay
        {
            public readonly HashSet<string> FoundNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase), StillThereNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                                            NotSameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase), NotKnownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public int Wrong;
            public int Found => FoundNames.Count;
            public int StillThere => StillThereNames.Count;
            public int NotSame => NotSameNames.Count;
            public int NotKnown => NotKnownNames.Count;
        }

        /// <summary>
        /// The free space where the check's files lay.  A file whose record is another file's by now has left no
        /// name and no list of its clusters - but the check asked Windows where each file was put while it was
        /// there.  So it knows what the search of free space has to find, and can say what became of every other
        /// file.  Each file is looked for, also one whose record is still there (the page leaves those to the list
        /// of deleted files; here the search itself is on trial).  Wrong: answers that are faults of the program,
        /// whatever the drive did.
        /// </summary>
        internal static WhereTheyLay InFreeSpace(StringBuilder sb, DeletedSearch found, List<Made> missing, string restoreTo)
        {
            var res = new WhereTheyLay();
            var d = found.Files;
            int cs = found.ClusterSize;
            var bit = new byte[8];
            bool IsFree(long c) => found.InUse(c & ~7L, bit) > (c & 7) && (bit[0] >> (int)(c & 7) & 1) == 0;
            // (Windows counts the clusters of a FAT drive from where its files begin; the search counts as the drive's own table does)
            long First(Made m, int piece) => m.Lcn[piece] + found.FirstCluster;

            // the stretches of the drive they lay in, with 16 MB to either side: searched as the page searches all of it
            long pad = Math.Max(1, (16L << 20) / cs);
            var from = new List<long>();
            var until = new List<long>();
            foreach (var m in missing.Where(m => m.Lcn != null).OrderBy(m => Enumerable.Range(0, m.Lcn.Length).Min(k => First(m, k))))
            {
                long lo = Math.Max(found.FirstCluster, Enumerable.Range(0, m.Lcn.Length).Min(k => First(m, k)) - pad);
                long hi = Math.Min(found.EndCluster, Enumerable.Range(0, m.Lcn.Length).Max(k => First(m, k) + m.Clusters[k]) + pad);
                if (from.Count > 0 && lo <= until[until.Count - 1]) until[until.Count - 1] = Math.Max(until[until.Count - 1], hi);
                else { from.Add(lo); until.Add(hi); }
            }
            var searched = new List<FreeSpace>();
            for (int k = 0; k < from.Count; k++)
                searched.Add(FreeSpace.Search(cs, from[k], until[k], found.InUse, found.Read, null, CancellationToken.None, null, long.MaxValue, null, found.Bridge, found.ReadersAhead(),
                                              DeletedSearch.Checkers, found.CheckerReaders()));
            sb.AppendLine();
            sb.AppendLine($"  The free space where the {missing.Count} files lay" +
                          (from.Count > 0 ? $" - {from.Count} stretch(es) of the drive with 16 MB to either side, {Format.Bytes(searched.Sum(f => f.ClustersRead) * cs)} of free space read in " +
                                            $"{searched.Sum(f => f.Ms) / 1000.0:0.0} s, {searched.Sum(f => f.Count):N0} whole files found in it (these and others):" : ":"));

            foreach (var m in missing)
            {
                string line;
                if (m.Lcn == null)
                {
                    if (m.Length >= 1024) res.NotKnownNames.Add(m.Name);
                    line = m.Length < 1024 ? "nothing to look for: so small that it lay in its record, and that is another file's" : "WINDOWS DID NOT SAY WHERE IT LAY: not looked for";
                }
                else
                {
                    long clusters = m.Clusters.Sum(), inUse = 0;
                    for (int k = 0; k < m.Lcn.Length; k++)
                        for (long c = First(m, k); c < First(m, k) + m.Clusters[k]; c++)
                            if (!IsFree(c)) inUse++;
                    // what lies there now (clusters that are another file's are not read)
                    bool itsOwn = false, zeros = true, readOk = inUse == 0;
                    if (inUse == 0)
                    {
                        var x = new XxHash64();
                        int most = Math.Max(1, DeletedFiles.MaxRead / cs);      // clusters in one read
                        var buf = new byte[(long)most * cs];
                        long left = m.Length;
                        for (int k = 0; k < m.Lcn.Length && readOk; k++)
                            for (long c = First(m, k), end = c + m.Clusters[k]; c < end && left > 0 && readOk;)
                            {
                                int n = (int)Math.Min(most, end - c), take = (int)Math.Min(left, (long)n * cs);
                                readOk = found.Read(c, n, buf);
                                x.Update(buf, 0, take);
                                for (int i = 0; i < take && zeros; i++) zeros = buf[i] == 0;
                                left -= take;
                                c += n;
                            }
                        itsOwn = readOk && left == 0 && x.Digest() == m.Hash;
                    }
                    string holds = inUse > 0 ? $"{inUse:N0} of its {clusters:N0} clusters are another file's now"
                                 : !readOk ? "where it lay could not be read"
                                 : itsOwn ? "its bytes still lie where it lay"
                                 : zeros ? "where it lay there is nothing but zeros - the drive erased it"
                                 : "where it lay, its bytes are no longer all there - erased in part, or written over by a file that is deleted too";
                    bool onePiece = m.Lcn.Length == 1;
                    FreeSpace hitIn = null;
                    int hit = -1;
                    foreach (var f in searched)
                        for (int k = 0; k < f.Count && hit < 0; k++)
                            if (f.Cluster[k] == First(m, 0)) { hitIn = f; hit = k; }
                    if (hit >= 0)
                    {
                        bool same, written = true;
                        try { same = hitIn.Bytes[hit] == m.Length && HashOf(hitIn.Open(hit)) == m.Hash; }
                        catch (IOException) { same = false; }
                        if (same && restoreTo != null)
                        {
                            // and written out, as the page writes a found file: into a folder of its own
                            var r = Recovery.RestoreFound(hitIn, hit, d.Root, cs, restoreTo);
                            written = r.Path != null && r.Path.StartsWith(Path.Combine(restoreTo, Recovery.FoundFolder) + "\\", StringComparison.OrdinalIgnoreCase) &&
                                      new FileInfo(r.Path).Length == m.Length && Hash(File.ReadAllBytes(r.Path)) == m.Hash;
                        }
                        string said = $"\"{Recovery.Says(hitIn.Proof[hit])}\"";
                        if (same && written) { res.FoundNames.Add(m.Name); line = $"FOUND IN FREE SPACE: THE SAME BYTES - as {hitIn.NameOf(hit)}, said: {said}"; }
                        else if (same) { res.Wrong++; line = "FOUND IN FREE SPACE, BUT NOT WRITTEN RIGHT"; }
                        else if (itsOwn && onePiece)
                        {
                            res.Wrong++;
                            line = $"FOUND IN FREE SPACE AS A FILE OF {hitIn.Bytes[hit]:N0} BYTES, SAID: {said} - WHICH IT IS NOT: its own {m.Length:N0} bytes still lie there, in one piece";
                        }
                        else
                        {
                            // What lies there now is not this file any more.  A file with check sums of its own that is
                            // found there is simply another file, written there since and deleted too (two of these
                            // checks run at once restore onto each other's drives).  One without check sums is said to be
                            // whole and may be this file's beginning with something else behind it: its kind cannot tell.
                            if (hitIn.Proof[hit] != Proof.EveryByte) res.NotSameNames.Add(m.Name);
                            line = hitIn.Proof[hit] == Proof.EveryByte ? $"not in free space any more: another file lies there now, a .{hitIn.Type[hit]} of {hitIn.Bytes[hit]:N0} bytes with its check sums right"
                                                                       : $"FOUND IN FREE SPACE AS A FILE OF {hitIn.Bytes[hit]:N0} BYTES, said: {said} - but it is not the file as it was: {holds}";
                        }
                    }
                    else if (itsOwn && onePiece && Findable(m.Bytes, cs)) { res.Wrong++; line = "ITS BYTES LIE IN FREE SPACE IN ONE PIECE, AND THE SEARCH DID NOT FIND IT"; }
                    else if (itsOwn)
                    {
                        res.StillThereNames.Add(m.Name);
                        line = "STILL LIES IN FREE SPACE, and the search does not find it: " +
                               (onePiece ? "it is not of a kind the search knows" : $"it lies in {m.Lcn.Length} pieces, which the search did not put together");
                    }
                    else line = "not in free space any more: " + holds;
                }
                sb.AppendLine($"    {m.Name,-48} {line}");
            }
            sb.AppendLine();
            return res;
        }

        public static bool Run(StringBuilder sb, string folder, int waitSeconds, string to, bool restorePoint = false, bool freeSpace = false)
        {
            string dir = Path.GetFullPath(folder);
            var vol = VolumeInfo.ForPath(dir);
            bool? erases = TrimStatus.ErasesDeleted(vol, TrimStatus.WindowsSendsTrim());
            sb.AppendLine($"=== Undelete, start to finish, on {vol.Root} - {vol.FileSystem}, {vol.DeviceDescription}{(vol.Model.Length > 0 ? " (" + vol.Model + ")" : "")} ===");
            sb.AppendLine(erases == true ? "This drive is an SSD with TRIM on: it may erase what is deleted for good within seconds. Step 2 then shows what it left."
                        : erases == false ? "This drive keeps what is deleted until the space is used again: step 2 should bring every file back."
                        : "Whether this drive erases what is deleted is not known.");
            bool existed = Directory.Exists(dir);
            if (existed && Directory.EnumerateFileSystemEntries(dir).Any())
            {
                sb.AppendLine("It needs a new or empty folder: it makes its test files there and deletes them again, and touches nothing else.");
                return false;
            }
            Directory.CreateDirectory(dir);
            string tag = "st-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-";
            bool ok;
            try
            {
                ok = Bin(sb, vol, dir, tag);
                if (!Elevation.IsAdministrator)
                {
                    sb.AppendLine();
                    sb.AppendLine("-- 2. Deleted for good --");
                    sb.AppendLine("NOT RUN: finding files that were deleted for good means reading the drive itself, which needs administrator rights.");
                    sb.AppendLine("RESULT: only the Recycle Bin was checked. Run this from an administrator window for the rest.");
                    return ok;
                }
                ok &= Raw(sb, vol, dir, tag, erases, waitSeconds, to, restorePoint, freeSpace);
            }
            finally
            {
                // whatever went wrong on the way: none of the test's own files is left behind
                try
                {
                    // (the folder can be gone already: a second run in the same folder that finished first has removed it)
                    if (Directory.Exists(dir))
                    {
                        foreach (string f in Directory.EnumerateFiles(dir, tag + "*", SearchOption.AllDirectories)) File.Delete(f);
                        foreach (string f in Directory.EnumerateDirectories(dir, tag + "*")) Directory.Delete(f);
                        if (!existed && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { sb.AppendLine("Could not tidy up " + dir + ": " + ex.Message); }
            }
            return ok;
        }

        // ------------------------------------------------------------------ 1. the Recycle Bin

        static bool Bin(StringBuilder sb, VolumeInfo vol, string dir, string tag)
        {
            sb.AppendLine();
            sb.AppendLine("-- 1. Recycle Bin: a picture recycled as the app recycles, found in the bin, put back, compared --");
            if (vol.Kind != DriveKind.Fixed)
            {
                sb.AppendLine("SKIPPED: Windows keeps no Recycle Bin on this kind of drive - what is deleted on it is deleted at once.");
                return true;
            }
            string path = Path.Combine(dir, tag + "recycled.png");
            byte[] bytes = SampleFiles.Picture(ImageFormat.Png, 1);
            File.WriteAllBytes(path, bytes);
            bool recycled = ShellOps.MoveToRecycleBin(new[] { path }, IntPtr.Zero, out string error);
            if (!recycled || File.Exists(path))
            {
                sb.AppendLine("FAIL: the picture was not recycled" + (error != null ? " (" + error + ")" : "") + ".");
                return false;
            }
            var mine = RecycleBinList.ForDrive(vol.Root).Items.Where(i => string.Equals(i.Original, path, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => i.RecycledAt).ToList();
            if (mine.Count == 0)
            {
                sb.AppendLine("FAIL: the picture is not in the bin - Windows deleted it for good (the bin may be switched off for this drive).");
                return false;
            }
            var item = mine[0];
            bool listed = item.Present && !item.IsFolder && item.Size == bytes.Length;
            bool back = RecycleBinList.PutBack(item, out string why);
            bool same = back && File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes);
            bool noteGone = !File.Exists(item.Note);
            bool second = !RecycleBinList.PutBack(item, out string whyNot);     // nothing is left in the bin to put back
            bool ok = listed && same && noteGone && second;
            sb.AppendLine($"  recycled, then listed from the bin's own note: {(listed ? "its old place, its size and that its contents are there" : "NOT as it was recycled")} " +
                          $"(recycled {DeletedFiles.Day(item.RecycledAt, true)}, {Format.Bytes(item.Size)})");
            sb.AppendLine($"  put back: {(back ? "yes" : "NO - " + why)}; the same {bytes.Length:N0} bytes as written: {(same ? "yes" : "NO")}; gone from the bin: {(noteGone ? "yes" : "NO")}; " +
                          $"a second try is refused: {(second ? "yes (" + whyNot + ")" : "NO")}");
            sb.AppendLine(ok ? "PASS: an item of the Recycle Bin is put back exactly as it was." : "FAIL: see the lines above.");
            if (File.Exists(path)) File.Delete(path);

            string page = Path.Combine(dir, tag + "page.html");
            string companion = Path.Combine(dir, tag + "page_files");
            Directory.CreateDirectory(companion);
            string image = Path.Combine(companion, tag + "image.png");
            File.WriteAllBytes(image, bytes);
            const string html = "<html><body>Recycle Bin test</body></html>";
            File.WriteAllText(page, html);
            bool checkedPage = false;
            ShellRecycle.Run(new[] { page }, IntPtr.Zero, null, selected => { checkedPage = selected == page; return false; });
            bool refused = checkedPage && File.Exists(page) && File.ReadAllText(page) == html;
            bool moved = false;
            string shellError = ShellRecycle.Run(new[] { page }, IntPtr.Zero, (selected, inBin) => moved = selected == page && inBin);
            var pageInBin = RecycleBinList.ForDrive(vol.Root).Items.FirstOrDefault(i => string.Equals(i.Original, page, StringComparison.OrdinalIgnoreCase));
            bool onlyPage = moved && !File.Exists(page) && File.Exists(image) && File.ReadAllBytes(image).SequenceEqual(bytes);
            bool restored = pageInBin.Present && RecycleBinList.PutBack(pageInBin, out _) && File.ReadAllText(page) == html;
            sb.AppendLine((refused ? "PASS" : "FAIL") + ": a declined pre-delete check leaves the selected HTML file intact.");
            sb.AppendLine((onlyPage && restored ? "PASS" : "FAIL") + ": recycling the HTML file leaves its companion folder intact and the page restores exactly. " + shellError);
            return ok && refused && onlyPage && restored;
        }

        // ------------------------------------------------------------------ 2. deleted for good

        static bool Raw(StringBuilder sb, VolumeInfo vol, string dir, string tag, bool? erases, int waitSeconds, string to, bool restorePoint, bool freeSpace)
        {
            string point = null;
            try { return Raw(sb, vol, dir, tag, erases, waitSeconds, to, restorePoint, freeSpace, ref point); }
            finally
            {
                // the restore point this check had Windows make is removed again, whatever happened on the way
                if (point != null) sb.AppendLine(RestorePoints.Remove(point, out string notRemoved) ? "  (the restore point made for this check is removed again)"
                    : $"  THE RESTORE POINT MADE FOR THIS CHECK COULD NOT BE REMOVED ({notRemoved}): it is {point} - \"vssadmin delete shadows /shadow={point}\" removes it.");
            }
        }

        static bool Raw(StringBuilder sb, VolumeInfo vol, string dir, string tag, bool? erases, int waitSeconds, string to, bool restorePoint, bool freeSpace, ref string point)
        {
            sb.AppendLine();
            sb.AppendLine("-- 2. Deleted for good: eighteen files written, deleted, found again on the drive, rebuilt and compared --");
            if (to != null)
            {
                to = Path.GetFullPath(to);
                if (string.Equals(VolumeInfo.GetVolumeRoot(to + "\\"), vol.Root, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"NOT RUN: --to {to} is on {vol.Root} itself; restoring writes only to another drive.");
                    return false;
                }
            }
            string sub = Path.Combine(dir, tag + "folder");
            Directory.CreateDirectory(sub);
            var made = new List<Made>();
            void Make(string where, string name, byte[] bytes, Proof expect)
            {
                string path = Path.Combine(where, tag + name);
                var m = new Made { Name = tag + name, Path = path, Length = bytes.Length, Hash = Hash(bytes), Expect = expect, Bytes = bytes };
                using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);     // on the drive, not only in memory: what is deleted next must have been there
                    // Where Windows put it, asked while it is there: once it is deleted only its record says so, and
                    // that record may be another file's by the time it is looked for.
                    var runs = new List<RawFiles.Run>();
                    if (freeSpace && RawFiles.GetRuns(fs.SafeFileHandle, 0, long.MaxValue, runs) && runs.Count > 0 && runs.All(r => r.Lcn >= 0))
                    {
                        m.Lcn = runs.Select(r => r.Lcn).ToArray();
                        m.Clusters = runs.Select(r => r.NextVcn - r.Vcn).ToArray();
                    }
                }
                made.Add(m);
            }
            Make(dir, "tiny.txt", SampleFiles.Text(1, 300), Proof.Structure);
            Make(dir, "note.txt", SampleFiles.Text(2, 6000), Proof.Structure);
            Make(dir, "picture.png", SampleFiles.Picture(ImageFormat.Png, 3), Proof.EveryByte);
            Make(dir, "photo.jpg", SampleFiles.Picture(ImageFormat.Jpeg, 4, 800, 600), Proof.Structure);
            Make(dir, "archive.zip", SampleFiles.Zip(5), Proof.EveryByte);
            Make(dir, "document.pdf", SampleFiles.Pdf(6), Proof.Structure);
            Make(dir, "film.mp4", SampleFiles.Mp4(7, 2_000_000), Proof.Structure);
            Make(dir, "data.bin", SampleFiles.Random(8, 3_000_000), Proof.NoCheck);
            Make(dir, "song.mp3", SampleFiles.Mp3(11), Proof.Structure);
            Make(dir, "album.flac", SampleFiles.Flac(12), Proof.EveryByte);
            Make(dir, "podcast.ogg", SampleFiles.Ogg(13), Proof.EveryByte);
            Make(dir, "series.mkv", SampleFiles.Mkv(14, 20), Proof.Structure);
            Make(dir, "clip.wmv", SampleFiles.Asf(15), Proof.Structure);
            Make(dir, "scan.tif", SampleFiles.Picture(ImageFormat.Tiff, 16, 400, 300), Proof.Structure);
            Make(dir, "backup.gz", SampleFiles.Gzip(17), Proof.EveryByte);
            Make(dir, "letters.ttf", SampleFiles.Font(18), Proof.EveryByte);
            Make(sub, "inner.png", SampleFiles.Picture(ImageFormat.Png, 9), Proof.EveryByte);
            Make(sub, "ünïcode name with spaces.txt", SampleFiles.Text(10, 5000), Proof.Structure);
            if (restorePoint)
            {
                // between the writing and the deleting: the point holds the files as they are deleted
                point = RestorePoints.Make(vol.Root, out string notMade);
                sb.AppendLine(point != null ? $"  a restore point of {vol.Root} was made by Windows, with the files in it ({point})"
                                            : $"  Windows did not make a restore point of {vol.Root} ({notMade}): the check goes on without one");
            }
            foreach (var m in made) File.Delete(m.Path);
            Directory.Delete(sub);
            sb.AppendLine($"  written and deleted: {made.Count} files, {Format.Bytes(made.Sum(m => m.Length))}, two of them in a folder deleted with them");

            // Windows writes a deleted file's record to the drive a little later: searched again until all are there
            var sw = Stopwatch.StartNew();
            DeletedSearch found = null;
            var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int searches = 0;
            long searchMs = 0;
            try
            {
                while (true)
                {
                    Thread.Sleep(3000);
                    found?.Dispose();
                    found = DeletedSearch.Open(vol, CancellationToken.None, out string why);
                    if (found == null)
                    {
                        sb.AppendLine("FAIL: the drive could not be searched: " + why + ".");
                        return false;
                    }
                    searches++;
                    searchMs = found.Ms;
                    at.Clear();
                    var files = found.Files;
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (files.NameLen[i] <= tag.Length || files.Class[i] == Verdict.Folder) continue;
                        string name = files.NameOf(i);
                        if (name.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) at[name] = i;
                    }
                    if (made.All(m => at.ContainsKey(m.Name)) || sw.Elapsed.TotalSeconds > waitSeconds) break;
                }
                var d = found.Files;
                sb.AppendLine($"  found again: {made.Count(m => at.ContainsKey(m.Name))} of {made.Count}, {sw.Elapsed.TotalSeconds:0} s after deleting, in {searches} search(es) of {searchMs:N0} ms ({found.How})");
                if (d.Journal != null)
                    sb.AppendLine($"  Windows' record of changes: {d.Journal.Count:N0} deletions still in it, {d.Journal.Named:N0} of them folders it names (a folder whose own record is gone is found through these)");

                int rebuilt = 0, erased = 0, lost = 0, wrong = 0, noFolder = 0, partly = 0, fromPoint = 0;
                var back = new HashSet<string>(StringComparer.OrdinalIgnoreCase);      // the files that came back byte for byte
                var byRecord = new HashSet<string>(StringComparer.OrdinalIgnoreCase);  // ... and those of them the drive's own records gave back
                if (found.InTwoMinds > 0)
                    sb.AppendLine($"  {found.InTwoMinds:N0} records of the index say they are free while the index's own map still counts them as in use: files Windows has not finished deleting on the drive. They are left alone.");
                sb.AppendLine(found.Points.Points.Count > 0 ? $"  restore points of this drive: {found.Points.Points.Count:N0}, the newest from {DeletedFiles.Day(found.Points.Points[0].Made, true)}" : $"  restore points of this drive: none ({found.Points.Why})");
                string restoreTo = to == null ? null : Path.Combine(to, tag + "restored");
                bool toExisted = to != null && Directory.Exists(to);
                var gone = found.Gone();
                // A file the drive itself did not give back whole: is it in a restore point, byte for byte?  (i: its place in the search's list; -1: its record is gone.)
                string InPoint(Made m, int i)
                {
                    if (found.Points.Points.Count == 0) return "";
                    int k = i >= 0 ? -1 : gone.FindIndex(x => string.Equals(d.Journal.NameOf(x), m.Name, StringComparison.OrdinalIgnoreCase));
                    if (i < 0 && k < 0) return "";
                    var seen = i >= 0 ? Recovery.Examine(d, i, found.ClusterSize, found.Read, found.InUse, found.Points) : Recovery.ExamineGone(d, gone[k], found.Points);
                    if (seen.Proof != Proof.RestorePoint) return "\n      not in a restore point either";
                    ulong hash;
                    long bytes = 0;
                    try
                    {
                        var x = new XxHash64();
                        var buf = new byte[1 << 16];
                        using (var copy = RestorePoints.Open(seen.Copy))
                            for (int n; (n = copy.Read(buf, 0, buf.Length)) > 0; bytes += n) x.Update(buf, 0, n);
                        hash = x.Digest();
                    }
                    catch (IOException ex) { wrong++; return "\n      IN A RESTORE POINT, BUT NOT READ: " + ex.Message; }
                    bool same = bytes == m.Length && hash == m.Hash, written = true;
                    if (same && restoreTo != null)
                    {
                        var r = i >= 0 ? Recovery.Restore(d, i, found.ClusterSize, found.Read, restoreTo, false, found.InUse, found.Points) : Recovery.RestoreGone(d, gone[k], found.Points, found.ClusterSize, restoreTo);
                        written = r.Path != null && new FileInfo(r.Path).Length == m.Length && Hash(File.ReadAllBytes(r.Path)) == m.Hash &&
                                  r.Path.StartsWith(Path.Combine(restoreTo, Recovery.AsOfPointFolder) + "\\", StringComparison.OrdinalIgnoreCase) != seen.Copy.AsDeleted;
                    }
                    if (same && written) { fromPoint++; back.Add(m.Name); } else wrong++;
                    return "\n      " + (same && written ? "FROM THE RESTORE POINT: THE SAME BYTES" : same ? "FROM THE RESTORE POINT, BUT NOT WRITTEN RIGHT" : "IN A RESTORE POINT, BUT NOT THE SAME BYTES") +
                           $" - found by {(seen.Copy.SameFile ? "its number in the index" : "the place it had")}, {(seen.Copy.AsDeleted ? "with the size and date it had when deleted" : "as it was when the point was made")}";
                }
                // Why a file was not found: what Windows' record of changes and the index say of its record now.
                string Why(Made m)
                {
                    var j = d.Journal;
                    if (j == null || d.RecSeq == null) return "";
                    for (int k = j.Count - 1; k >= 0; k--)
                    {
                        if (j.IsFolder[k] || j.NameLen[k] != m.Name.Length || !string.Equals(j.NameOf(k), m.Name, StringComparison.OrdinalIgnoreCase)) continue;
                        long record = j.File[k] & 0x0000FFFFFFFFFFFFL;
                        int was = (ushort)((ulong)j.File[k] >> 48);
                        if (record >= d.RecSeq.Length) return $" Its record was number {record:N0}, beyond what the search read.";
                        int now = d.RecSeq[record];
                        byte state = d.RecState[record];
                        return $" Its record was number {record:N0}, use {was}: " +
                               (state == DeletedFiles.RecLive && now == was ? "on the drive it still stands as a file in use - Windows has not written the deleting to the drive yet."
                              : now == was + 1 && state == DeletedFiles.RecUnknown ? "it says it is free, but the index's own map still counts it as in use - Windows has not finished writing the deleting to the drive."
                              : now == was + 1 && state == DeletedFiles.RecDeleted ? "IT IS THERE AND FREE, AND WAS NOT LISTED."
                              : $"it is another file's now (use {now}, {(state == DeletedFiles.RecLive || state == DeletedFiles.RecLiveFolder ? "in use" : "freed again")}): a file made since took it.");
                    }
                    return " Windows' record of changes does not name its deleting.";
                }
                foreach (var m in made)
                {
                    if (!at.TryGetValue(m.Name, out int i))
                    {
                        lost++;
                        string why = Why(m);
                        if (why.Contains("AND WAS NOT LISTED")) wrong++;
                        sb.AppendLine($"  NOT FOUND         {m.Name}: its record is not on the drive.{why}{InPoint(m, -1)}");
                        continue;
                    }
                    // (read around clusters that are another file's by now, as the page reads it)
                    var o = Recovery.Examine(d, i, found.ClusterSize, found.Read, found.InUse);
                    bool same = o.Proof != Proof.NotRead && o.Bytes == m.Length && o.Hash == m.Hash;
                    string where = d.PathOf(i, out int pathKind);
                    bool place = string.Equals(where, m.Path, StringComparison.OrdinalIgnoreCase);
                    // Saying that the folder is no longer known is not a wrong answer; naming another one is.
                    bool placeNotKnown = !place && pathKind == DeletedFiles.PathLost;
                    string line;
                    if (same && (o.Proof == Proof.InRecord || o.Proof == m.Expect) && (place || placeNotKnown))
                    {
                        rebuilt++;
                        back.Add(m.Name);
                        byRecord.Add(m.Name);
                        if (placeNotKnown) noFolder++;
                        line = place ? "SAME BYTES        " : "SAME, FOLDER LOST ";
                        if (restoreTo != null)
                        {
                            // and written out, as --recover-deleted --to writes it
                            var r = Recovery.Restore(d, i, found.ClusterSize, found.Read, restoreTo, false, found.InUse);
                            bool written = r.Path != null && new FileInfo(r.Path).Length == m.Length && Hash(File.ReadAllBytes(r.Path)) == m.Hash;
                            if (!written) { wrong++; line = "NOT WRITTEN RIGHT "; }
                        }
                    }
                    else if (same)
                    {
                        wrong++;
                        line = place ? "WRONGLY JUDGED    " : "WRONG PLACE       ";
                    }
                    else if (o.Whole)
                    {
                        wrong++;
                        line = "CALLED COMPLETE, BUT DIFFERENT ";
                    }
                    else if (o.Proof == Proof.Erased)
                    {
                        erased++;
                        line = "ERASED            ";
                    }
                    else if (o.Proof == Proof.Partly)
                    {
                        // Not whole, and said so.  What is left of it must go into the folder for such files, never
                        // among the complete ones - and what is written anew must pass as a file of its kind.
                        partly++;
                        line = "IN PART           ";
                        if (restoreTo != null)
                        {
                            var r = Recovery.Restore(d, i, found.ClusterSize, found.Read, restoreTo, true, found.InUse);
                            bool apart = r.Path != null && r.Path.StartsWith(Path.Combine(restoreTo, Recovery.NotCompleteFolder) + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(r.Path);
                            bool passes = apart && (r.Left == null || FileChecks.Check(m.Name, new MemoryStream(File.ReadAllBytes(r.Path)), out _) != FileChecks.Result.Broken);
                            if (r.Proof == Proof.Partly && !(apart && passes)) { wrong++; line = "IN PART, NOT WRITTEN RIGHT "; }
                        }
                    }
                    else
                    {
                        lost++;
                        line = "NOT WHOLE         ";
                    }
                    sb.AppendLine($"  {line}{m.Name,-48} {Format.Bytes(m.Length),9}  said: {Recovery.Says(o.Proof)} - {(o.Proof == Proof.Partly ? (o.Share >= 0 ? o.Share + "% of it. " : "") + Recovery.InPart(o) : o.What)}{(place ? "" : "  [placed at " + where + "]")}" +
                                  (line.StartsWith("SAME") ? "" : InPoint(m, i)));
                }
                // the free space where the files lay that did not come back (see InFreeSpace)
                // Every file is looked for in the free space where it lay - also one that its record or a restore
                // point has given back: what the search of free space finds on this drive is to be seen either way.
                var notByRecord = made.Where(m => !byRecord.Contains(m.Name)).ToList();
                var lay = freeSpace ? InFreeSpace(sb, found, made, restoreTo) : new WhereTheyLay();
                wrong += lay.Wrong;
                // (for the result, a file counts once: here, those that came back no other way)
                int fromFree = lay.FoundNames.Count(n => !back.Contains(n)), stillThere = lay.StillThereNames.Count(n => !back.Contains(n)),
                    notSame = lay.NotSameNames.Count(n => !back.Contains(n)), notKnown = lay.NotKnownNames.Count(n => !back.Contains(n));
                if (restoreTo != null && Directory.Exists(restoreTo)) Directory.Delete(restoreTo, true);     // the test's own copies
                if (to != null && !toExisted && Directory.Exists(to) && !Directory.EnumerateFileSystemEntries(to).Any()) Directory.Delete(to);

                sb.AppendLine($"  {rebuilt} rebuilt byte for byte{(to != null ? " and written to the other drive" : "")}; {erased} erased by the drive; " +
                              $"{partly} there in part{(to != null && partly > 0 ? " (what is left of them written apart from the complete files)" : "")}; {lost} not found or written over; {wrong} wrong answers");
                if (found.Points.Points.Count > 0)
                    sb.AppendLine($"  {fromPoint} of the {made.Count - rebuilt} the drive itself did not give back whole were taken from a restore point, byte for byte");
                if (freeSpace)
                    sb.AppendLine($"  {lay.Found} of the {made.Count} were found in free space, byte for byte{(to != null && lay.Found > 0 ? " and written to the other drive" : "")} - without their names ({lay.FoundNames.Count(n => !byRecord.Contains(n))} of the {notByRecord.Count} that their records did not give back)" +
                                  (lay.StillThere > 0 ? $"; {lay.StillThere} still lie there whole, and the search does not find them" : "") +
                                  (lay.NotSame > 0 ? $"; {lay.NotSame} were found there as files that add up and are not the files as they were" : ""));
                if (noFolder > 0)
                    sb.AppendLine($"  {noFolder} of the rebuilt files came back without the folder they were in: its record is another file's now and Windows' record of changes no longer names it. The program said so.");
                if (wrong > 0)
                {
                    sb.AppendLine("RESULT: FAIL - the program gave a wrong answer (see the lines above). That is a fault in it, whatever the drive did.");
                    return false;
                }
                if (rebuilt < made.Count && rebuilt + fromPoint == made.Count)
                {
                    sb.AppendLine($"RESULT: PASS - every file came back byte for byte: {rebuilt} from the drive itself, {fromPoint} from the restore point, which holds what the drive has erased or given to other files.");
                    return true;
                }
                if (rebuilt < made.Count && rebuilt + fromPoint + fromFree == made.Count)
                {
                    sb.AppendLine($"RESULT: PASS - every file came back byte for byte: {rebuilt} by its record on the drive, {fromPoint} from the restore point, {fromFree} from free space (those without their names).");
                    return true;
                }
                if (rebuilt == made.Count)
                {
                    sb.AppendLine("RESULT: PASS - every file deleted for good was found again, rebuilt byte for byte, and judged for what it is.");
                    return true;
                }
                if (erases == true && rebuilt + erased + lost + partly == made.Count && rebuilt + erased + partly > 0)
                {
                    sb.AppendLine($"RESULT: PASS for an SSD - {rebuilt} of {made.Count} came back whole; the drive erased or reused the rest within seconds, and the program said so for each instead of calling it complete.");
                    return true;
                }
                if (freeSpace)
                {
                    // every file that did not come back was looked for where it had lain
                    string count = $"{rebuilt + fromPoint + fromFree} of {made.Count} came back byte for byte ({rebuilt} by their records, {fromPoint} from a restore point, {fromFree} from free space)";
                    if (stillThere == 0 && notSame == 0 && notKnown == 0 && rebuilt + fromPoint + fromFree > 0)
                    {
                        sb.AppendLine($"RESULT: PASS for a drive in use - {count}. Each of the others was looked for where it had lain, and the drive no longer holds it whole: see the lines above.");
                        return true;
                    }
                    sb.AppendLine($"RESULT: NOT ALL CAME BACK, AND NO WRONG ANSWER - {count}." +
                                  (stillThere > 0 ? $" {stillThere} still lie on the drive whole and are not found: their records are another file's by now, and the search of free space finds only the kinds that say how long they are, in one piece." : "") +
                                  (notSame > 0 ? $" {notSame} were found in free space as files that begin, end and add up, and are not the files as they were: a kind without check sums cannot tell." : "") +
                                  (notKnown > 0 ? $" Of {notKnown}, Windows did not say where they lay." : ""));
                    return false;
                }
                sb.AppendLine("RESULT: NOT ALL CAME BACK - on a drive that keeps what is deleted, every file should. If other programs were writing to it meanwhile, " +
                              "their files may have taken the records or the space; run it again on a quiet drive.");
                return false;
            }
            finally { found?.Dispose(); }
        }
    }
}
