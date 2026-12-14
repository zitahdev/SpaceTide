using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Spacetide.Core.Scanning;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// One search of a drive for deleted files (NTFS, FAT or exFAT; administrator rights), with the drive kept open
    /// afterwards so that the files it found can be read from it - to check them (<see cref="Recovery.Examine"/>) and
    /// to restore them (<see cref="Recovery.Restore"/>).  The drive is only ever read.  Dispose of it when done.
    /// </summary>
    public sealed class DeletedSearch : IDisposable
    {
        public DeletedFiles Files { get; private set; }
        public int ClusterSize { get; private set; }
        /// <summary>Whole clusters of the drive, one read at a time.</summary>
        public ClusterRead Read { get; private set; }
        /// <summary>Which clusters are another file's now: a file that lost some of its space is read around them.</summary>
        public ClusterBits InUse { get; private set; }
        /// <summary>The drive's clusters: the first there is, and the one after the last.</summary>
        public long FirstCluster { get; private set; }
        public long EndCluster { get; private set; }
        /// <summary>The restore points Windows keeps of the drive (NTFS; none on other drives): a deleted file that
        /// the drive itself no longer holds whole is looked for in them.</summary>
        public RestorePoints Points { get; internal set; } = new RestorePoints();
        public long Ms { get; private set; }
        /// <summary>NTFS: records that say they are free while the index's own map still counts them as in use - a
        /// file in the middle of being deleted, which Windows has not finished writing down.  They are left alone.</summary>
        public int InTwoMinds => _scan?.Disagree ?? 0;
        public int UnreadableIndexBlocks => _scan?.ReadErrors ?? 0;
        /// <summary>What was read to find them, in a few words.</summary>
        public string How { get; private set; }
        NtfsMftScanner.DeletedScan _scan;
        RawVolume _volume;

        DeletedSearch() { }

        /// <summary>Searches <paramref name="vol"/>; null with the reason when it cannot be searched.</summary>
        public static DeletedSearch Open(VolumeInfo vol, CancellationToken ct, out string why) => Open(vol, ct, out why, null);

        internal static DeletedSearch Open(VolumeInfo vol, CancellationToken ct, out string why, DeletedSearchProgress progress)
        {
            why = null;
            var sw = Stopwatch.StartNew();
            var s = new DeletedSearch { Bridge = vol.SeekPenalty == true ? 0 : 64 << 10, AtOnce = vol.SeekPenalty == false ? ReadsAtOnceSsd : ReadsAtOnce };
            try
            {
                if (vol.IsNtfs)
                {
                    s._scan = NtfsMftScanner.FindDeleted(vol, ct, 0, progress);
                    s.Files = s._scan.Files;
                    s.ClusterSize = s._scan.ClusterSize;
                    s.Read = s._scan.Read;
                    s.InUse = s._scan.Bits;
                    s.EndCluster = s._scan.TotalClusters;
                    s.How = $"{s._scan.Records:N0} index records read";
                    // when each was deleted, and the folders deleted with them, as far as Windows' record of changes still says
                    ct.ThrowIfCancellationRequested();
                    if (progress != null) { progress.PhasePercent = -1; progress.Read.Phase = "Reading history"; }
                    s.Files.Journal = DeleteJournal.Read(vol.Root, out _, ct, progress);
                    s.Files.Journal?.Join(s.Files, DateTime.UtcNow.ToFileTimeUtc());
                    ct.ThrowIfCancellationRequested();
                    if (progress != null) { progress.PhasePercent = -1; progress.Read.Phase = "Finding restore points"; }
                    s.Points = RestorePoints.Of(vol.Root);
                }
                else if (FatScanner.Supports(vol))
                {
                    s._volume = new RawVolume(vol.Letter);
                    var fat = FatDeleted.Read(s._volume.Read, vol.Root, ct, 0, out why, progress);
                    if (fat == null)
                    {
                        s.Dispose();
                        return null;
                    }
                    s.Files = fat.Files;
                    s.ClusterSize = fat.ClusterSize;
                    s.Read = fat.ReadClusters;
                    s.InUse = fat.Bits;
                    s.FirstCluster = 2;
                    s.EndCluster = fat.ClusterCount + 2;
                    s.How = $"{fat.LiveFolders + fat.DeletedFolders:N0} folders read" + (fat.Unread > 0 ? $", {fat.Unread:N0} could not be read" : "");
                }
                else
                {
                    why = vol.FileSystem + " keeps no record of a deleted file that can be found again";
                    return null;
                }
            }
            catch (Exception ex) when (ex is ScanException || ex is IOException)
            {
                s.Dispose();
                why = ex.Message;
                return null;
            }
            catch { s.Dispose(); throw; }
            s.Ms = sw.ElapsedMilliseconds;
            return s;
        }

#if TESTS   // the developer copy only: tests use it
        /// <summary>Tests: a search of a made-up drive held in memory.</summary>
        internal static DeletedSearch From(NtfsMftScanner.DeletedScan scan) =>
            new DeletedSearch { _scan = scan, Files = scan.Files, ClusterSize = scan.ClusterSize, Read = scan.Read, InUse = scan.Bits, EndCluster = scan.TotalClusters, How = "a made-up drive" };
#endif

        /// <summary>The files that could still be whole - a plain file whose record holds its contents, or names
        /// clusters that are all free - with the ones deleted or changed last first.  <paramref name="inPart"/>:
        /// and the files that lost some of their clusters to another file, of which a part may be left.
        /// <paramref name="all"/>: every deleted file the drive still names - nothing of some of them is left on the
        /// drive, but a restore point may hold them.</summary>
        public List<int> Candidates(bool inPart = false, bool all = false)
        {
            var d = Files;
            var list = new List<int>();
            long previous = long.MaxValue;
            bool sorted = true;
            for (int i = 0; i < d.Count; i++)
            {
                if (d.Class[i] == Verdict.Folder || (!all && Recovery.WhyNot(d, i, inPart && InUse != null) != null)) continue;
                list.Add(i);
                long when = d.DeletedOrModified(i);
                if (when > previous) sorted = false;
                previous = when;
            }
            if (sorted) return list;
            int NewestFirst(int x, int y)
            {
                int c = d.DeletedOrModified(y).CompareTo(d.DeletedOrModified(x));
                return c != 0 ? c : x.CompareTo(y);
            }
            if (list.Count < ParallelSort.Min) { list.Sort(NewestFirst); return list; }
            var order = list.ToArray();
            ParallelSort.Sort(order, NewestFirst);
            return new List<int>(order);
        }

        /// <summary>Reads the drive's free space and lists the files found whole in it (see <see cref="FreeSpace"/>).
        /// It takes as long as reading the free space takes; <paramref name="ct"/> stops it, and what was found
        /// until then is kept.</summary>
        public FreeSpace SearchFreeSpace(CancellationToken ct, Action<long, long, int> progress = null, long most = long.MaxValue, Action<long, long, string, int> found = null) =>
            FreeSpace.Search(ClusterSize, FirstCluster, EndCluster, InUse, Read, Files, ct, progress, most, found, Bridge, ReadersAhead(), Checkers, CheckerReaders());

        /// <summary>
        /// How many reads the search of free space keeps asked for at once on a hard disk (and on a drive that does not
        /// say what it is).  Measured on the test PC, a megabyte or less a read, past Windows' cache.  Holes 256 MB
        /// apart on a hard disk: 7.5 ms each one at a time, 5.7 two at once, 5.1 four at once, 4.8 eight at once - the
        /// disk takes them in the order that suits its platter.  One megabyte behind the other on that disk: 205 MB/s
        /// whether one at a time or four at once.
        /// </summary>
        public const int ReadsAtOnce = 4;

        /// <summary>
        /// ... and on an SSD.  An SSD's free space lies in small holes (158 KB on the test PC's), and a read that
        /// short is over before the drive is busy: the test PC's NVMe SSD went through 10 GB of free space in 5.5 s with
        /// four reads at once, 4.1 with 16, 3.5 with 32 and 3.4 with 64 (`--search-free-space --reads-at-once`), the
        /// same files found every time; its other NVMe SSD, read the same way from a file, levels off from 16 on
        /// (`--bench-free-space --from-file`).  Each read under way holds two megabytes, so not 64 for that last tenth
        /// of a second.
        /// </summary>
        public const int ReadsAtOnceSsd = 32;

        /// <summary>How many this drive gets: <see cref="ReadsAtOnceSsd"/> on an SSD, else <see cref="ReadsAtOnce"/>
        /// (and on the made-up drives of the tests).</summary>
        public int AtOnce { get; private set; } = ReadsAtOnce;

        ClusterRead[] _ahead;

        /// <summary>The way those readers go: the disk under the volume where the index was read from it, else the volume.</summary>
        public bool AheadOnDisk => _scan != null && _scan.Direct;

        /// <summary>The readers the search reads ahead with (an NTFS drive; a FAT or exFAT drive is read one at a
        /// time: null).  They are closed with the search.  <paramref name="count"/>: how many (0: <see cref="AtOnce"/>;
        /// the developer copy times other numbers).</summary>
        public ClusterRead[] ReadersAhead(int count = 0)
        {
            if (count <= 0) count = AtOnce;
            if ((_ahead == null || _ahead.Length != count) && _scan != null)
            {
                var more = new ClusterRead[count];
                for (int i = 0; i < more.Length; i++) more[i] = _scan.AnotherReader();
                _ahead = more;
            }
            return _ahead;
        }

        /// <summary>On how many threads the search follows the beginnings of files up: half the processors, eight at
        /// most - unpacking a picture or an archive is what takes the time where a drive is full of files.</summary>
        public static int Checkers => Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));

        ClusterRead[] _checking;

        /// <summary>A reader of its own for each of those threads (an NTFS drive; else null, and they read through
        /// <see cref="Read"/> one at a time).  Closed with the search.</summary>
        public ClusterRead[] CheckerReaders()
        {
            if (_checking == null && _scan != null)
            {
                var each = new ClusterRead[Checkers];
                for (int i = 0; i < each.Length; i++) each[i] = _scan.AnotherReader();
                _checking = each;
            }
            return _checking;
        }

        /// <summary>
        /// How long a run of clusters in use between two free ones may be for the search of free space to read it
        /// along (it is never looked at).  Measured on a hard disk whose free space lay in holes of 259 KB on
        /// average: 40,503 reads for 10 GB, 5.5 ms each where the reading itself takes one.  The rest is the head
        /// moving to the next hole and the platter turning to it (those holes lay 300 MB apart on average).  Reading on
        /// through the runs in use between holes was to save those waits; timed on that disk, it does not: one stretch
        /// after another, 394 s for the 10 GB reading along up to a megabyte against 241 s reading along nothing (each
        /// read 10.7 ms instead of 5.5 - a hard disk reads ahead of its own accord); four at once 222 s either way, and
        /// 235 and 319 s reading along up to 64 and 256 KB (docs/how-it-works.md).  So a hard disk reads along nothing
        /// (one cluster).  A drive without moving parts loses nothing by a new read either; there short runs are read
        /// along, as they cost it nothing.  Made-up drives (the tests) read along 256 KB, so that the reading along is
        /// tried.
        /// </summary>
        public int Bridge { get; private set; } = 256 << 10;

        /// <summary>The deleted files only Windows' record of changes still names (see <see cref="DeleteJournal.Gone"/>),
        /// newest first - listed only where there are restore points to look for them in.</summary>
        public List<int> Gone() => Files.Journal != null && Points.Points.Count > 0 ? Files.Journal.Gone() : new List<int>();

        public void Dispose()
        {
            Points?.Dispose();
            _scan?.Dispose();
            _volume?.Dispose();
        }
    }
}
