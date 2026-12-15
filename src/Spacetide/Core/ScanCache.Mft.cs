using System;
using System.IO;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Scanning;

namespace Spacetide.Core
{
    public static unsafe partial class ScanCache
    {
        // Optional appendix after the existing drive timings. Earlier readers stop at the timings trailer.
        const ulong MftTrailer = 0x3154464D4353;   // SCMFT1 (legacy full int[Records] parent + long[dirs])
        const ulong MftTrailerV2 = 0x3254464D4353; // SCMFT2 (compact ParentDiff + CompactLongs dir sizes)

        static bool CanSaveMft(FileTree t) => t.Mft?.SaveWithTree == true && t.Mft.JournalId != 0 &&
            t.Touched == null && !t.IsSet && string.Equals(t.RootPath, t.VolumeRoot, StringComparison.OrdinalIgnoreCase);

        static string DriveBaseline(string root) => Path.ChangeExtension(FileFor(root), ".drive");

        // A standalone scan and a scan of several drives can each have the latest baseline.
        // Looking at the footer avoids unpacking large old-format caches merely to discover they lack one.
        internal static FileTree LoadDriveBaseline(string root, SizeMetric metric, int recentDays)
        {
            string single, group;
            try
            {
                single = FileFor(root);
                group = Path.ChangeExtension(single, ".drive");
                if (File.GetLastWriteTimeUtc(group) > File.GetLastWriteTimeUtc(single))
                    (single, group) = (group, single);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            foreach (string path in new[] { single, group })
            {
                if (!File.Exists(path)) continue;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    using (var r = new BinaryReader(fs))
                    {
                        if (fs.Length < 16) continue;
                        fs.Position = fs.Length - 8;
                        ulong trailer = r.ReadUInt64();
                        if (trailer != MftTrailer && trailer != MftTrailerV2) continue;
                    }
                    var t = LoadIndex(path, recentDays);
                    if (NtfsMftScanner.WhyNotRefreshable(t) != null ||
                        !string.Equals(t.RootPath, root, StringComparison.OrdinalIgnoreCase)) continue;
                    if (t.Metric != metric) t.SortChildren(metric);
                    return t;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                    e is InvalidDataException || e is ArgumentException || e is FormatException ||
                    e is OverflowException || e is AggregateException) { }
            }
            return null;
        }

        static ulong Checksum(Stream s, long length)
        {
            var hash = new XxHash64();
            var buffer = new byte[256 << 10];
            s.Position = 0;
            while (length > 0)
            {
                int n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                if (n == 0) throw new EndOfStreamException();
                hash.Update(buffer, 0, n);
                length -= n;
            }
            return hash.Digest();
        }

        /// <param name="starts">Where each entry's name and then each of <paramref name="m"/>'s further names (Links,
        /// then Exchanged) is in the names as saved (<see cref="ShareNames"/>), of which there are
        /// <paramref name="namesLength"/> of one byte and <paramref name="wideLength"/> of two (-1: the tests' copy of
        /// the format before, which has no such length).</param>
        static void WriteMft(BinaryWriter w, FileTree t, MftState m, int* starts, int entries, int namesLength, int wideLength)
        {
            bool v2 = wideLength >= 0;
            ulong trailer = v2 ? MftTrailerV2 : MftTrailer;
            w.Write(trailer);
            w.Write(m.Records);
            w.Write(m.RecSize);
            w.Write(m.ClusterSize);
            w.Write(m.Serial);
            w.Write(m.JournalId);
            w.Write(m.JournalUsn);
            w.Write(m.OverlapUsn);
            w.Write(m.Gap);
            w.Write(namesLength);
            if (v2) w.Write(wideLength);
            w.Write(m.LinkNodes);
            w.Write(m.DirRec.Length);
            if (v2)
            {
                w.Write(m.ParentDiffRec.Length);
                w.Write(m.DirSize.HiCount);
                w.Write(m.DirAlloc.HiCount);
            }
            WriteLinks(w, m.Links, starts, entries);
            WriteLinks(w, m.Exchanged, starts, entries + m.Links.Length);
            if (v2) MftBlocksV2(w.BaseStream, m, writing: true);
            else
            {
                int dirs = m.DirRec.Length;
                using (var rawParent = new NativeScratch<int>(m.Records))
                using (var rawDirSize = new NativeScratch<long>(dirs))
                using (var rawDirAlloc = new NativeScratch<long>(dirs))
                {
                    m.CopyParentsTo(t, rawParent.Ptr, m.Records);
                    m.DirSize.CopyTo(rawDirSize.Ptr, dirs);
                    m.DirAlloc.CopyTo(rawDirAlloc.Ptr, dirs);
                    MftBlocksLegacy(w.BaseStream, m, rawParent.Ptr, rawDirSize.Ptr, rawDirAlloc.Ptr, writing: true);
                }
            }
            w.Flush();
            // Bind the journal cursor and refresh arrays to the exact tree that supplied their offsets.
            w.Write(Checksum(w.BaseStream, w.BaseStream.Position));
            w.Write(trailer);
        }

        /// <param name="namesLength">How many letters the scan's names have.</param>
        /// <param name="twoBytes">A scan saved before names were one byte a letter (SCCACHE6): without the length of the
        /// two-byte pool, and its names are not yet converted.</param>
        static MftState ReadMft(BinaryReader r, FileTree t, int namesLength, bool twoBytes)
        {
            var fs = r.BaseStream;
            long start = fs.Position;
            if (fs.Length - start < 16) return null;
            ulong tag = r.ReadUInt64();
            if (tag != MftTrailer && tag != MftTrailerV2) return null;
            bool v2 = tag == MftTrailerV2;
            fs.Position = fs.Length - 16;
            ulong expected = r.ReadUInt64();
            if (r.ReadUInt64() != tag || Checksum(fs, fs.Length - 16) != expected)
                throw new InvalidDataException("The saved drive index is incomplete or damaged.");
            fs.Position = start + 8;
            var m = new MftState
            {
                Records = r.ReadInt32(), RecSize = r.ReadInt32(), ClusterSize = r.ReadInt64(), Serial = r.ReadInt64(),
                JournalId = r.ReadUInt64(), JournalUsn = r.ReadInt64(), OverlapUsn = r.ReadInt64(), Gap = r.ReadInt64(),
                NamesLength = r.ReadInt32(), WideLength = twoBytes ? 0 : r.ReadInt32(), LinkNodes = r.ReadInt32(), SaveWithTree = true
            };
            int dirs = r.ReadInt32(), n = m.Records;
            if (n <= 5 || n > t.Count || m.RecSize < 512 || m.RecSize > 65536 || m.ClusterSize < 512 ||
                m.NamesLength < 0 || m.NamesLength > namesLength || m.WideLength < 0 || m.WideLength > t.WideNames.Length || dirs < 0 || dirs > n ||
                m.LinkNodes < 0 || m.LinkNodes > t.Count - n || m.JournalId == 0 ||
                m.OverlapUsn < 0 || m.OverlapUsn > m.JournalUsn)
                throw new InvalidDataException("Invalid saved NTFS geometry or journal position.");
            int diffCount = 0, dirSizeHiCount = 0, dirAllocHiCount = 0;
            if (v2)
            {
                diffCount = r.ReadInt32();
                dirSizeHiCount = r.ReadInt32();
                dirAllocHiCount = r.ReadInt32();
                if (diffCount < 0 || diffCount > n || dirSizeHiCount < 0 || dirSizeHiCount > dirs || dirAllocHiCount < 0 || dirAllocHiCount > dirs)
                    throw new InvalidDataException("Invalid saved NTFS compact counts.");
            }
            using (var linksTmp = ReadLinks(r, m, t.Count))
            using (var exTmp = ReadLinks(r, m, linksTmp.Length))
            {
                var layout = new NativeArenaLayout();
                long offSeq = layout.Reserve<ushort>(n);
                long offParentSeq = layout.Reserve<ushort>(n);
                long offDirRec = layout.Reserve<int>(dirs);
                long offDirSize = layout.Reserve<uint>(dirs);
                long offDirAlloc = layout.Reserve<uint>(dirs);
                long offDirTime = layout.Reserve<long>(dirs);
                long offDiffRec = v2 ? layout.Reserve<int>(diffCount) : -1;
                long offDiffVal = v2 ? layout.Reserve<int>(diffCount) : -1;
                long offLinks = layout.Reserve<NtfsMftScanner.Link>(linksTmp.Length);
                long offEx = layout.Reserve<NtfsMftScanner.Link>(exTmp.Length);
                var arena = layout.Allocate(preferFileBacked: true);
                m._arena = arena;
                m.Seq = arena.Slice<ushort>(offSeq, n);
                m.ParentSeq = arena.Slice<ushort>(offParentSeq, n);
                m.DirRec = arena.Slice<int>(offDirRec, dirs);
                m.DirTime = arena.Slice<long>(offDirTime, dirs);
                m.Links = arena.Slice<NtfsMftScanner.Link>(offLinks, linksTmp.Length);
                m.Exchanged = arena.Slice<NtfsMftScanner.Link>(offEx, exTmp.Length);
                if (linksTmp.Length > 0) NativeArray<NtfsMftScanner.Link>.CopyMemory(linksTmp.Ptr, m.Links.Ptr, (long)linksTmp.Length * sizeof(NtfsMftScanner.Link));
                if (exTmp.Length > 0) NativeArray<NtfsMftScanner.Link>.CopyMemory(exTmp.Ptr, m.Exchanged.Ptr, (long)exTmp.Length * sizeof(NtfsMftScanner.Link));

                var dsLo = arena.Slice<uint>(offDirSize, dirs);
                var daLo = arena.Slice<uint>(offDirAlloc, dirs);
                if (v2)
                {
                    m.ParentDiffRec = diffCount == 0 ? NativeArray<int>.Empty : arena.Slice<int>(offDiffRec, diffCount);
                    m.ParentDiffVal = diffCount == 0 ? NativeArray<int>.Empty : arena.Slice<int>(offDiffVal, diffCount);
                    var dsHi = dirSizeHiCount > 0 ? new long[dirSizeHiCount] : null;
                    var daHi = dirAllocHiCount > 0 ? new long[dirAllocHiCount] : null;
                    m.DirSize = CompactLongs.FromRaw(dsLo, dsHi);
                    m.DirAlloc = CompactLongs.FromRaw(daLo, daHi);
                    MftBlocksV2(fs, m, writing: false);
                    if (fs.Position != fs.Length - 16) throw new InvalidDataException("Invalid saved NTFS block lengths.");
                    CompactLongs.ValidateRaw(dsLo, dsHi);
                    CompactLongs.ValidateRaw(daLo, daHi);
                    int* pdr = m.ParentDiffRec.Ptr;
                    for (int i = 0; i < diffCount; i++)
                        if ((uint)pdr[i] >= (uint)n || (i > 0 && pdr[i - 1] >= pdr[i]))
                            throw new InvalidDataException("Invalid saved NTFS parent diff record.");
                }
                else
                {
                    using (var rawParent = new NativeScratch<int>(n))
                    using (var rawDirSize = new NativeScratch<long>(dirs))
                    using (var rawDirAlloc = new NativeScratch<long>(dirs))
                    {
                        MftBlocksLegacy(fs, m, rawParent.Ptr, rawDirSize.Ptr, rawDirAlloc.Ptr, writing: false);
                        if (fs.Position != fs.Length - 16) throw new InvalidDataException("Invalid saved NTFS block lengths.");
                        m.SealParents(rawParent.Ptr, t.Parent);
                        m.DirSize = CompactLongs.From(rawDirSize.Ptr, dirs, dsLo);
                        m.DirAlloc = CompactLongs.From(rawDirAlloc.Ptr, dirs, daLo);
                    }
                }
                int* dr = m.DirRec.Ptr;
                for (int i = 0; i < dirs; i++)
                    if ((uint)dr[i] >= n || (i > 0 && dr[i - 1] >= dr[i]))
                        throw new InvalidDataException("Invalid saved NTFS folder record.");
                m.TrimWorkingSet();
                return m;
            }
        }

        static void MftBlocksV2(Stream fs, MftState m, bool writing)
        {
            using (var blocks = new BlockSet())
            {
                void Add(void* p, long size)
                {
                    if (writing) blocks.Add(p, size);
                    else blocks.Read(fs, p, size);
                }
                int dirs = m.DirRec.Length, diffs = m.ParentDiffRec.Length;
                fixed (long* dsHi = m.DirSize.Hi, daHi = m.DirAlloc.Hi)
                {
                    Add(m.Seq.Ptr, 2L * m.Records);
                    Add(m.ParentSeq.Ptr, 2L * m.Records);
                    Add(m.DirRec.Ptr, 4L * dirs);
                    Add(m.DirSize.Lo, 4L * dirs);
                    if (m.DirSize.HiCount > 0) Add(dsHi, 8L * m.DirSize.HiCount);
                    Add(m.DirAlloc.Lo, 4L * dirs);
                    if (m.DirAlloc.HiCount > 0) Add(daHi, 8L * m.DirAlloc.HiCount);
                    Add(m.DirTime.Ptr, 8L * dirs);
                    if (diffs > 0)
                    {
                        Add(m.ParentDiffRec.Ptr, 4L * diffs);
                        Add(m.ParentDiffVal.Ptr, 4L * diffs);
                    }
                    if (writing) blocks.WriteAll(fs, null);
                    else blocks.UnpackAll();
                }
            }
        }

        static void MftBlocksLegacy(Stream fs, MftState m, int* rawParent, long* rawDirSize, long* rawDirAlloc, bool writing)
        {
            using (var blocks = new BlockSet())
            {
                void Add(void* p, long size)
                {
                    if (writing) blocks.Add(p, size);
                    else blocks.Read(fs, p, size);
                }
                Add(rawParent, 4L * m.Records);
                Add(m.Seq.Ptr, 2L * m.Records);
                Add(m.ParentSeq.Ptr, 2L * m.Records);
                Add(m.DirRec.Ptr, 4L * m.DirRec.Length);
                Add(rawDirSize, 8L * m.DirRec.Length);
                Add(rawDirAlloc, 8L * m.DirRec.Length);
                Add(m.DirTime.Ptr, 8L * m.DirRec.Length);
                if (writing) blocks.WriteAll(fs, null);
                else blocks.UnpackAll();
            }
        }

        static void WriteLinks(BinaryWriter w, NativeArray<NtfsMftScanner.Link> links, int* starts, int first)
        {
            int len = links.Length;
            w.Write(len);
            NtfsMftScanner.Link* lp = links.Ptr;
            for (int i = 0; i < len; i++)
            {
                var link = lp[i];
                w.Write(link.Record);
                w.Write(starts[first + i]);
                w.Write(link.ParentRef);
                w.Write(link.Len);
            }
        }

        static NativeScratch<NtfsMftScanner.Link> ReadLinks(BinaryReader r, MftState m, int limit)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > limit || 18L * count > r.BaseStream.Length - r.BaseStream.Position)
                throw new InvalidDataException("Invalid NTFS name count.");
            var links = new NativeScratch<NtfsMftScanner.Link>(count);
            try
            {
                NtfsMftScanner.Link* lp = links.Ptr;
                for (int i = 0; i < count; i++)
                {
                    var link = new NtfsMftScanner.Link
                    {
                        Record = r.ReadInt32(), Start = r.ReadInt32(), ParentRef = r.ReadUInt64(), Len = r.ReadUInt16()
                    };
                    if ((uint)link.Record >= m.Records || (link.Start >= 0 ? link.Start > m.NamesLength - link.Len : ~link.Start > m.WideLength - link.Len))
                        throw new InvalidDataException("Invalid saved NTFS name.");
                    lp[i] = link;
                }
                return links;
            }
            catch
            {
                links.Dispose();
                throw;
            }
        }
    }
}
