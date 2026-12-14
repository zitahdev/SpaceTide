using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Spacetide.Core.Duplicates;

namespace Spacetide.Core.Recover
{
    /// <summary>How sure it is that a deleted file is there whole, best first.</summary>
    public enum Proof : byte
    {
        InRecord,   // certain: its bytes are inside the index record, which is still there
        RestorePoint,   // certain: Windows kept the file whole in a restore point (as it was when the point was made)
        EveryByte,  // its own check sums are right over all of it
        Structure,  // it begins, ends and adds up as its kind must
        NoCheck,    // data there, but nothing to tell for certain that it is still this file
        Partly,     // not the whole file - but part of it is still there, and that part can be saved
        Erased,     // nothing but zeros: the drive erased it
        Broken,     // nothing of it is left: something else is where it was
        NotRead,    // not put together at all (Outcome.What says why)
    }

    /// <summary>
    /// Putting a deleted file together again, and saying how far the result can be trusted.  A file is read from
    /// the clusters its record names (<see cref="DeletedStream"/>), every byte of it, and judged by what it holds:
    /// zeros throughout are an SSD that erased it; a kind of file that can vouch for itself is asked
    /// (<see cref="FileChecks"/>).  Only what passes is called complete.
    /// <para>A file that is not complete may still be there in part: some of its clusters are another file's now
    /// (those are not read - zeros stand in their place), or a stretch was written over or erased.  What is left of
    /// it is saved (<see cref="Salvage"/>) only when asked for, and never among the complete files: it goes into a
    /// folder of its own, with a note that says what is missing.</para>
    /// <para>Restoring writes the file to a folder on ANOTHER drive - never the drive it was deleted from, where
    /// every byte written may land on the very clusters being read - under a name that is free, reads the copy back,
    /// and keeps it only if it is worth keeping.  Nothing on the drive it was deleted from is changed.</para>
    /// </summary>
    public static class Recovery
    {
        internal readonly struct DamageRange
        {
            internal readonly long Start, End;   // original file offsets, end exclusive
            internal readonly bool Unavailable;
            internal DamageRange(long start, long end, bool unavailable) { Start = start; End = end; Unavailable = unavailable; }
            public override string ToString() => $"{(Unavailable ? "Unavailable" : "Reads as zero")} from byte {Start:N0} to {End - 1:N0} ({End - Start:N0} bytes)";
        }

        public sealed class Outcome
        {
            public Proof Proof;
            public string What = "";        // in plain words: what was found, or why not
            public long Bytes, Blank;       // Blank: clusters of it that hold nothing but zeros
            public ulong Hash;              // of the contents (xxHash64)
            public string Path;             // where it was restored to (null: not restored)
            public string Kind;             // what its contents were taken for ("jpeg", "zip" ...; null: no kind known)
            public long Taken;              // clusters of it that are another file's now: not read, zeros in their place
            internal long Unreadable;
            /// <summary><see cref="Proof.Partly"/>: what can be written anew from the parts that are whole, so that it
            /// opens as its kind; null: it can only be kept as it is, with the missing stretches blank.</summary>
            public Salvage.Left Left;
            /// <summary><see cref="Proof.Partly"/>: how much of it is there, in percent; -1: not known.</summary>
            public int Share = -1;
            internal FileChecks.Blanks Blanks;
            internal long[] Unavailable = Array.Empty<long>();
            internal long Written;

            // Merge the two observations in file order. Replacement zeros for unavailable bytes are
            // reported once. Bytes beyond the initialized length always read as zeros by design.
            internal IEnumerable<DamageRange> Ranges()
            {
                int b = 0, h = 0;
                long pos = 0;
                while (pos < Written)
                {
                    while (b < Blanks.Runs && Blanks.End(b) <= pos) b++;
                    while (h < Unavailable.Length && Unavailable[h + 1] <= pos) h += 2;
                    long blank = b < Blanks.Runs ? Blanks.Start(b) : long.MaxValue;
                    long hole = h < Unavailable.Length ? Unavailable[h] : long.MaxValue;
                    pos = Math.Max(pos, Math.Min(blank, hole));
                    if (pos >= Written) yield break;
                    bool unavailable = hole <= pos;
                    long end = unavailable ? Unavailable[h + 1] : Math.Min(Blanks.End(b), hole);
                    end = Math.Min(end, Written);
                    yield return new DamageRange(pos, end, unavailable);
                    pos = end;
                }
            }
            internal int AsItIs = -1;       // the same, of the file kept as it is
            /// <summary>The file as a restore point holds it, when one does and the drive itself no longer holds the
            /// file whole.  With <see cref="Proof.RestorePoint"/>, that copy is what is given back.</summary>
            public RestorePoints.Copy Copy;
            /// <summary><see cref="Proof.RestorePoint"/>: what the drive itself still holds of the file, in a few words.</summary>
            public string OnDrive = "";

            /// <summary>The same finding once more, for a second use of it (what a check found, said again of the copy that was restored).</summary>
            internal Outcome Same() => (Outcome)MemberwiseClone();

            /// <summary>Complete as far as that can be known.</summary>
            public bool Whole => Proof <= Proof.Structure;
            /// <summary>Worth giving back: complete, or data that cannot be told for certain to be this file.</summary>
            public bool Usable => Proof <= Proof.NoCheck;
        }

        /// <summary>The folders, inside the folder restored into, that keep apart what is not known to be complete.</summary>
        public const string NotCompleteFolder = "Not complete", NotCheckedFolder = "Cannot be checked";
        /// <summary>The folder for files taken from a restore point that are not known to be as they were when they
        /// were deleted: they are whole, but as they were on the day the point was made.</summary>
        public const string AsOfPointFolder = "As of the restore point";
        /// <summary>The note in <see cref="NotCompleteFolder"/> that says of each file there what is missing.</summary>
        public const string NoteName = "What is missing.txt";

        /// <summary>What a list says of each <see cref="Proof"/>.</summary>
        public static string Says(Proof p)
        {
            switch (p)
            {
                case Proof.InRecord: return "complete - inside the record itself";
                case Proof.RestorePoint: return "complete - kept in a restore point";
                case Proof.EveryByte: return "complete - every byte checked";
                case Proof.Structure: return "complete - by its structure";
                case Proof.NoCheck: return "maybe - cannot be checked";
                case Proof.Partly: return "in part - not complete";
                case Proof.Erased: return "erased - only zeros";
                case Proof.Broken: return "written over - nothing of it left";
                default: return "not read";
            }
        }

        /// <summary>Files up to this size are read from the drive once and judged from memory.</summary>
        const int InMemory = 64 << 20;

        static Outcome Not(string why) => new Outcome { Proof = Proof.NotRead, What = why };

        /// <summary>Why file <paramref name="i"/> is not even tried, or null: its record names clusters that are free
        /// (or holds the contents itself), and it is a plain file.  <paramref name="inPart"/>: a file that lost some
        /// of its clusters to another is tried too - it is read around them.</summary>
        public static string WhyNot(DeletedFiles d, int i, bool inPart = false)
        {
            if (d.Has(i, DeletedFiles.IsFolder)) return "a folder";
            if (d.Has(i, DeletedFiles.Compressed)) return "compressed by NTFS: this version does not put such files together";
            if (d.Has(i, DeletedFiles.Encrypted)) return "encrypted (EFS): what the drive holds of it cannot be read without its key";
            if (d.Has(i, DeletedFiles.Sparse)) return "a file with holes in it: this version does not put such files together";
            switch (d.Class[i])
            {
                case Verdict.InRecord: case Verdict.AllFree: case Verdict.Empty: return null;
                case Verdict.Superseded: return inPart && d.TakenLater[i] < d.ClustersHad[i] ? null : "a file deleted later had its space after it";
                case Verdict.PartlyReused: return inPart ? null : "some of its clusters are another file's now";
                case Verdict.AllReused: return "its clusters are another file's now";
                default: return "its record no longer says where its contents were";
            }
        }

        /// <summary>Reads the whole of file <paramref name="i"/> from the drive and says what is there.  Nothing is
        /// written.  <paramref name="inUse"/>: which clusters are another file's now - with it, a file that lost
        /// some of its space is read around them, and what is left of it is weighed.</summary>
        public static Outcome Examine(DeletedFiles d, int i, int clusterSize, ClusterRead read, ClusterBits inUse = null) =>
            ExamineDrive(d, i, clusterSize, read, inUse, CancellationToken.None);

        static Outcome ExamineDrive(DeletedFiles d, int i, int clusterSize, ClusterRead read, ClusterBits inUse, CancellationToken token)
        {
            // Several files may be examined at once (the page does).  Reading is done one file at a time all the same
            // - a hard disk asked for several at once goes back and forth between them - and what was read is then
            // weighed outside that turn: the weighing is what takes the time, and every processor can do one.
            // A resident file's complete contents already occupy one slice of the index buffer.
            // Judge those bytes directly, with the same checks and hash as a file read from disk.
            if (d.Data[i] == DeletedFiles.Resident && d.InlineStart[i] >= 0 && d.Size[i] >= 0 &&
                d.Size[i] <= d.InlineLength - (long)d.InlineStart[i] && WhyNot(d, i) == null)
            {
                using var resident = new MemoryStream(d.Inline, d.InlineStart[i], (int)d.Size[i], false, true);
                return Judge(null, resident, clusterSize, true);
            }
            MemoryStream whole;
            long taken, unreadable;
            long[] holes;
            lock (d.ReadTurn)
            {
                token.ThrowIfCancellationRequested();
                OtherReading(d, i, clusterSize, read, inUse);
                string why = WhyNot(d, i, inUse != null);
                if (why != null) return Not(why);
                try
                {
                    holes = Holes(d, i, inUse);
                    using (var source = new DeletedStream(d, i, clusterSize, read, holes, allowGaps: true))
                    {
                        // (a file too large to hold is weighed as it is read, and the others wait)
                        if (source.Length > InMemory)
                        {
                            var judged = Judge(d.PathOf(i, out _), source, clusterSize, d.Data[i] != DeletedFiles.Clusters, source.Taken, 0, token);
                            return Pieces(d, i, judged, source.Unavailable());
                        }
                        whole = ReadIntoMemory(source);
                        taken = source.Taken;
                        unreadable = source.Unreadable;
                        holes = source.Unavailable();
                    }
                }
                catch (IOException ex) { return Not(ex.Message); }
            }
            return Pieces(d, i, Judge(d.PathOf(i, out _), whole, clusterSize, d.Data[i] != DeletedFiles.Clusters, taken, unreadable, token), holes);
        }

        /// <summary>Says, of a file that was put together from pieces (<see cref="OtherReading"/>), that it was.</summary>
        static Outcome Pieces(DeletedFiles d, int i, Outcome o, long[] holes)
        {
            if (d.Has(i, DeletedFiles.InPieces) && o.What.Length > 0) o.What += "; it lay in pieces around another file's clusters, and is put together the way its own check proves";
            Locate(d, i, o, holes);
            return o;
        }

        static void Locate(DeletedFiles d, int i, Outcome o, long[] holes)
        {
            if (o.Proof != Proof.Partly) return;
            o.Written = Math.Min(d.Written[i], o.Bytes);
            o.Unavailable = ByteRanges(holes, o.Blanks.Cluster, o.Written);
        }

        /// <summary>
        /// FAT does not keep, of a deleted file, where it lay beyond its first cluster: one piece from there on is
        /// assumed.  Where that piece runs into clusters another file has, the other reading is as likely - the file
        /// lay in pieces around that file from the start, and its clusters are the free ones that follow its first.
        /// That is a guess, so it is tried and taken only when the file itself proves it: its own check sums come
        /// out over every byte that way, or - a JPEG, MP3 or AAC sound, a Matroska film - every block, frame or
        /// cluster of it follows the one before.  A kind that cannot vouch for itself is left as it was.
        /// </summary>
        static void OtherReading(DeletedFiles d, int i, int clusterSize, ClusterRead read, ClusterBits inUse)
        {
            if (inUse == null || !d.Has(i, DeletedFiles.OnePieceAssumed) || d.Has(i, DeletedFiles.ReadingTried) || d.Class[i] != Verdict.PartlyReused || d.RunCount[i] != 1) return;
            d.Flags[i] |= DeletedFiles.ReadingTried;
            long first = d.RunLcn[d.RunStart[i]], need = d.RunLen[d.RunStart[i]], got = 0;
            var from = new System.Collections.Generic.List<long>();
            var count = new System.Collections.Generic.List<long>();
            var win = new byte[1 << 13];
            long winFirst = 0, winCount = 0;
            for (long c = first; got < need && c < first + need * 8 + 4096; c++)
            {
                if (c < winFirst || c >= winFirst + winCount)
                {
                    winFirst = c & ~7L;
                    winCount = inUse(winFirst, win);
                    if (c >= winFirst + winCount) break;      // the end of the volume
                }
                if ((win[(c - winFirst) >> 3] >> (int)((c - winFirst) & 7) & 1) != 0) continue;
                if (from.Count > 0 && from[from.Count - 1] + count[count.Count - 1] == c) count[count.Count - 1]++;
                else { from.Add(c); count.Add(1); }
                got++;
            }
            if (got < need || from.Count < 2) return;
            int oldStart = d.RunStart[i], oldCount = d.RunCount[i], oldRuns = d.Runs;
            d.BeginRuns(i);
            for (int k = 0; k < from.Count; k++) d.AddRun(i, from[k], count[k]);
            Outcome o = null;
            try
            {
                using (var source = new DeletedStream(d, i, clusterSize, read))
                {
                    Stream s = source;
                    if (source.Length <= InMemory)
                    {
                        s = ReadIntoMemory(source);
                    }
                    o = Judge(d.PathOf(i, out _), s, clusterSize, false);
                }
            }
            catch (IOException) { }
            catch (OperationCanceledException)
            {
                // The guessed chain did not finish verification. Resume with the original
                // chain and allow the alternative to be tried again.
                d.Flags[i] &= unchecked((byte)~DeletedFiles.ReadingTried);
                throw;
            }
            finally
            {
                bool proven = o != null && (o.Proof == Proof.EveryByte ||
                    (o.Proof == Proof.Structure && (o.Kind == "frames" || o.Kind == "mkv" || (o.Kind == "jpeg" && o.What.Contains(FileChecks.Unpacked)))));
                if (proven)
                {
                    d.Class[i] = Verdict.AllFree;
                    d.InUseNow[i] = 0;
                    d.Flags[i] |= DeletedFiles.InPieces;
                }
                else
                {
                    d.RunStart[i] = oldStart;
                    d.RunCount[i] = oldCount;
                    d.Runs = oldRuns;
                }
            }
        }

        /// <summary>The clusters of file <paramref name="i"/> that are not its own any more (see
        /// <see cref="DeletedFiles.NotItsOwn"/>) - asked afresh, as a cluster that was free when the drive was
        /// searched may have been taken since.</summary>
        /// <summary>
        /// How a deleted file lies on its drive, for showing it: how long each of its pieces is, in bytes, and which
        /// stretches of it are not its own any more (pairs: from which byte, to which).  A file kept in its record
        /// is one piece.
        /// </summary>
        public static void LayOf(DeletedFiles d, int i, int clusterSize, ClusterBits inUse, out long[] pieces, out long[] gone)
        {
            long size = d.Size[i], left = size;
            gone = new long[0];
            if (d.Data[i] != DeletedFiles.Clusters || d.RunCount[i] == 0) { pieces = new[] { size }; return; }
            pieces = new long[d.RunCount[i]];
            for (int p = 0; p < pieces.Length; p++)
            {
                pieces[p] = Math.Max(0, Math.Min(left, d.RunLen[d.RunStart[i] + p] * clusterSize));
                left -= pieces[p];
            }
            var holes = Holes(d, i, inUse);
            gone = ByteRanges(holes, clusterSize, Math.Min(size, d.Written[i]));
        }

        static long[] ByteRanges(long[] holes, int clusterSize, long written)
        {
            int n = 0;
            while (holes != null && n < holes.Length && holes[n] * clusterSize < written) n += 2;
            if (n == 0) return Array.Empty<long>();
            var bytes = new long[n];
            for (int k = 0; k < n; k++) bytes[k] = Math.Min(written, holes[k] * clusterSize);
            return bytes;
        }

        static long[] Holes(DeletedFiles d, int i, ClusterBits inUse) =>
            inUse == null || d.Data[i] != DeletedFiles.Clusters ? null : d.NotItsOwn(i, inUse);

        /// <summary>
        /// What a file's contents are worth: read through once (how much of it is blank, and a hash of it), then asked
        /// to vouch for itself.  <paramref name="certain"/>: the contents came out of the record itself.
        /// <paramref name="taken"/>: how many of its clusters are another file's now (zeros stand in their place).
        /// A file that is not whole is gone through once more, to see how much of it could be saved.
        /// </summary>
        public static Outcome Judge(string name, Stream s, int clusterSize, bool certain, long taken = 0) =>
            Judge(name, s, clusterSize, certain, taken, 0);

        static Outcome Judge(string name, Stream s, int clusterSize, bool certain, long taken, long unreadable, CancellationToken token = default)
        {
            var o = new Outcome { Bytes = s.Length, Written = s.Length, Taken = taken };
            int block = (int)Math.Max(1, Math.Min(s.Length, Math.Max(clusterSize, 1 << 16) / clusterSize * clusterSize));
            // A recovery buffer or resident index slice can be checked in place. Other streams
            // still fill whole clusters so short reads cannot split a cluster's damage verdict.
            ArraySegment<byte> contents = default;
            bool buffered = s.GetType() == typeof(MemoryStream) && ((MemoryStream)s).TryGetBuffer(out contents);
            var buf = buffered ? contents.Array : new byte[block];
            var hash = new XxHash64();
            var blank = new FileChecks.Blanks(clusterSize);
            long clusters = 0, done = 0;
            s.Position = 0;
            while (true)
            {
                int n = buffered ? (int)Math.Min(block, contents.Count - done) : Fill(s, buf);
                if (n == 0) break;
                token.ThrowIfCancellationRequested();
                int offset = buffered ? contents.Offset + (int)done : 0;
                hash.Update(buf, offset, n);
                for (int at = 0; at < n; at += clusterSize, clusters++)
                {
                    if (DeletedFiles.AllZero(buf, offset + at, Math.Min(n - at, clusterSize)))
                        blank.Add(done + at);
                }
                done += n;
                if (buffered) s.Position = done;
            }
            o.Blank = blank.Total;
            o.Blanks = blank;
            o.Hash = hash.Digest();
            o.Unreadable = (s as DeletedStream)?.Unreadable ?? unreadable;
            long unavailable = taken + o.Unreadable;
            if (certain)
            {
                o.Proof = Proof.InRecord;
                o.What = o.Bytes == 0 ? "an empty file" : "its contents are inside the record itself";
                return o;
            }
            if (o.Blank == clusters)
            {
                if (o.Unreadable > 0)
                {
                    o.Proof = Proof.NotRead;
                    o.What = $"{o.Unreadable:N0} clusters could not be read and no original data was found elsewhere";
                    return o;
                }
                o.Proof = taken >= clusters ? Proof.Broken : Proof.Erased;
                o.What = taken >= clusters ? "its clusters are another file's now" : taken > 0 ? "part of its space is another file's now, and nothing but zeros in the rest" : "nothing but zeros where it was: the drive erased it";
                return o;
            }
            // (a kind that knows where it is packed tight is told which clusters are blank: zeros there are an erased stretch)
            var result = FileChecks.Check(name, s, out o.What, out o.Kind, blank);
            o.Proof = result == FileChecks.Result.EveryByte ? Proof.EveryByte : result == FileChecks.Result.Structure ? Proof.Structure
                    : result == FileChecks.Result.Broken ? Proof.Broken : Proof.NoCheck;
            if (result == FileChecks.Result.NoCheck)
                o.What = o.Blank > 0 ? $"data, but {o.Blank:N0} of its {clusters:N0} clusters are blank: erased, or zeros of its own"
                                     : "data in every cluster; a kind of file that has no check of its own";
            // Whole, as far as that can be known?  A file that lost clusters to another is not - unless its own
            // check sums come out over every byte, which says the zeros standing in for them are what it held.
            if (result != FileChecks.Result.Broken && (unavailable == 0 || result == FileChecks.Result.EveryByte)) return o;
            if (unavailable > 0) o.What = $"{unavailable:N0} of its {clusters:N0} clusters were unavailable" + (o.Unreadable > 0 ? $" ({o.Unreadable:N0} could not be read)" : " because their space was claimed") + (result == FileChecks.Result.Broken ? "; " + o.What : "");
            // Not whole.  What is left of it?  Written anew from its parts that are whole, where its kind allows -
            // else kept as it is, when it still begins as itself or it is known which of its clusters are gone.
            o.Left = Salvage.Try(name, s, blank, null);
            if (o.Left == null && o.Kind == null && unavailable == 0)
            {
                o.Proof = Proof.Broken;     // nothing in it says it is this file, and no part of it could be found
                return o;
            }
            if (taken > 0 || o.Blank > 0) o.AsItIs = (int)((clusters - o.Blank) * 100 / clusters);
            o.Share = o.Left != null ? o.Left.Share : o.AsItIs;
            o.Proof = Proof.Partly;
            return o;
        }

        static MemoryStream ReadIntoMemory(DeletedStream source)
        {
            var bytes = new byte[(int)source.Length];
            if (Fill(source, bytes) != bytes.Length) throw new EndOfStreamException();
            return new MemoryStream(bytes, 0, bytes.Length, false, true);
        }

        static int Fill(Stream s, byte[] b)
        {
            int got = 0, k;
            while (got < b.Length && (k = s.Read(b, got, b.Length - got)) > 0) got += k;
            return got;
        }

        // ------------------------------------------------------------------ restoring

        /// <summary>
        /// Writes file <paramref name="i"/> into <paramref name="folder"/>, which must be on another drive than the
        /// one it was deleted from: under the folders it was in as far as they are known, under a name that is free.
        /// The copy is read back and judged, and where it goes depends on what it is found to be - a complete file
        /// into the folder itself; one that cannot be checked into <see cref="NotCheckedFolder"/> there; one that is
        /// there only in part into <see cref="NotCompleteFolder"/>, and only when <paramref name="inPart"/> asks for
        /// such files (written anew from its parts that are whole where its kind allows, else as it is, and named in
        /// the note there).  Nothing is kept of a file that is erased or gone.  <see cref="Outcome.Path"/> says where it is.
        /// </summary>
        public static Outcome Restore(DeletedFiles d, int i, int clusterSize, ClusterRead read, string folder, bool inPart = false, ClusterBits inUse = null, Action<long> wrote = null,
                                      Outcome known = null)
        {
            OtherReading(d, i, clusterSize, read, inUse);
            string why = WhyNot(d, i, inUse != null);
            if (why != null) return Not(why);
            // A file that lost part of its space cannot be whole: unless what is left of it was asked for, it is
            // only read and weighed, and nothing is written.
            if (!inPart && WhyNot(d, i) != null) return Examine(d, i, clusterSize, read, inUse);
            string part = null, anew = null;
            try
            {
                string full = Path.GetFullPath(folder);
                if (string.Equals(VolumeInfo.GetVolumeRoot(full + "\\").TrimEnd('\\'), d.Root, StringComparison.OrdinalIgnoreCase) ||
                    VolumeInfo.IsShareOf(full, d.Root))   // the same drive through a network path back to this PC
                    return Not("choose a folder on another drive to avoid overwriting the deleted file");
                string name = d.PathOf(i, out _), target = Target(d, i, full);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                ulong hash;
                long bytes = 0, taken, unreadable;
                var holes = Holes(d, i, inUse);
                using (var source = new DeletedStream(d, i, clusterSize, read, holes, allowGaps: true))
                using (var copy = CreatePart(target, out part))
                {
                    var buf = new byte[1 << 20];
                    var x = new XxHash64();
                    for (int n; (n = source.Read(buf, 0, buf.Length)) > 0; bytes += n)
                    {
                        copy.Write(buf, 0, n);
                        x.Update(buf, 0, n);
                        wrote?.Invoke(bytes + n);
                    }
                    copy.Flush(true);
                    wrote?.Invoke(-1);       // (written: what follows is reading the copy back)
                    hash = x.Digest();
                    taken = source.Taken;
                    unreadable = source.Unreadable;
                    holes = source.Unavailable();
                }
                // The copy is read back: it must be what was read from the drive, and it is the copy that is judged.
                // Where the file was checked before (known) and what was read from the drive now is, byte for byte,
                // what was weighed then, the weighing is not done a second time - unpacking a picture or an archive
                // takes longer than writing it: the copy is read back, must be the same, and what was said stands.
                Outcome o = null;
                if (known != null && known.Path == null && known.Proof != Proof.RestorePoint && known.Proof != Proof.NotRead && known.Hash == hash && known.Bytes == bytes && known.Taken == taken && known.Unreadable == unreadable)
                {
                    var x = new XxHash64();
                    var buf = new byte[1 << 20];
                    using (var back = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                        for (int n; (n = back.Read(buf, 0, buf.Length)) > 0;) x.Update(buf, 0, n);
                    if (x.Digest() == hash) { o = known.Same(); Locate(d, i, o, holes); }
                }
                if (o == null)
                    using (var back = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                        o = Pieces(d, i, Judge(name, back, clusterSize, d.Data[i] != DeletedFiles.Clusters, taken, unreadable), holes);
                if (o.Hash != hash || o.Bytes != bytes)
                    return Not("what was written does not read back the same");
                if (!o.Usable && !(inPart && o.Proof == Proof.Partly))
                    return o;
                // only what was found complete goes into the folder itself
                if (!o.Whole)
                {
                    target = Target(d, i, Path.Combine(full, o.Proof == Proof.Partly ? NotCompleteFolder : NotCheckedFolder));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                }
                if (o.Left != null)
                {
                    // Written anew from the parts that are whole - and what was written must itself pass as a file
                    // of its kind, or the copy is kept as it is instead.
                    Salvage.Left left;
                    using (var from = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                    using (var to = CreatePart(target, out anew))
                    {
                        left = Salvage.Try(name, from, o.Blanks, to);
                        to.Flush(true);
                    }
                    FileChecks.Result passes = FileChecks.Result.Broken;
                    if (left != null)
                        using (var back = new FileStream(anew, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                            passes = FileChecks.Check(name, back, out _);
                    if (passes == FileChecks.Result.Structure || passes == FileChecks.Result.EveryByte)
                    {
                        File.Delete(part);
                        part = anew;
                        o.Left = left;
                        o.Share = left.Share;
                    }
                    else
                    {
                        File.Delete(anew);
                        o.Left = null;
                        o.Share = o.AsItIs;
                    }
                    anew = null;
                }
                target = Publish(part, target);
                part = null;
                SetTimes(target, d.Created[i], d.Modified[i]);
                o.Path = target;
                if (o.Proof == Proof.Partly) Note(Path.Combine(full, NotCompleteFolder), target, o);
                return o;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return Not(ex.Message);
            }
            finally
            {
                Remove(part);
                Remove(anew);
            }
        }

        // ------------------------------------------------------------------ restore points

        /// <summary>File <paramref name="i"/> as a restore point holds it; null when none does (or none are known).</summary>
        public static RestorePoints.Copy Kept(DeletedFiles d, int i, RestorePoints points)
        {
            if (points == null || points.Points.Count == 0 || d.Has(i, DeletedFiles.IsFolder)) return null;
            string path = d.PathOf(i, out int kind);
            lock (points) return points.Find(d.Reference(i), kind == DeletedFiles.PathLost ? null : path, d.Size[i], d.Modified[i]);     // (one asker at a time)
        }

        static string Day(long fileTime) => DateTime.FromFileTimeUtc(fileTime).ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>What is said of a file that a restore point gives back.</summary>
        static Outcome OfCopy(RestorePoints.Copy c, Outcome onDrive)
        {
            string what = c.AsDeleted
                ? $"The restore point from {Day(c.From.Made)} has a complete copy matching the deleted file's size and date"
                : $"The restore point from {Day(c.From.Made)} has an earlier version, last changed {Day(c.Modified)}";
            return new Outcome
            {
                Proof = Proof.RestorePoint, Copy = c, Bytes = c.Size, What = what + (c.SameFile ? "" : " - found by its place and name"),
                OnDrive = onDrive == null ? "" : onDrive.Proof == Proof.NotRead ? onDrive.What : Says(onDrive.Proof) + (onDrive.Share >= 0 ? $" ({onDrive.Share}%)" : ""),
            };
        }

        /// <summary>
        /// Which of the two is given back: what the drive itself still holds of a file (<paramref name="o"/>), or the
        /// copy a restore point holds (<paramref name="c"/>).  The drive's, when it is whole there - that is the
        /// file as it was deleted.  Else the restore point's when it is the file as it was deleted; an earlier state
        /// of the file only where the drive holds less than a "maybe".
        /// </summary>
        static Outcome Better(Outcome o, RestorePoints.Copy c)
        {
            if (c == null || o.Whole) return o;
            if (c.AsDeleted || o.Proof != Proof.NoCheck) return OfCopy(c, o);
            o.Copy = c;     // a maybe on the drive, an earlier state in a restore point: the drive's, and the other is said
            return o;
        }

        /// <summary>As <see cref="Examine(DeletedFiles, int, int, ClusterRead, ClusterBits)"/> - and where the drive
        /// itself no longer holds the file whole, the restore points are looked in for it.</summary>
        public static Outcome Examine(DeletedFiles d, int i, int clusterSize, ClusterRead read, ClusterBits inUse, RestorePoints points) =>
            Examine(d, i, clusterSize, read, inUse, points, CancellationToken.None);

        internal static Outcome Examine(DeletedFiles d, int i, int clusterSize, ClusterRead read, ClusterBits inUse, RestorePoints points, CancellationToken token)
        {
            var outcome = ExamineDrive(d, i, clusterSize, read, inUse, token);
            token.ThrowIfCancellationRequested();
            return outcome.Whole ? outcome : Better(outcome, Kept(d, i, points));
        }

        /// <summary>
        /// As <see cref="Restore(DeletedFiles, int, int, ClusterRead, string, bool, ClusterBits)"/> - and where the
        /// drive itself no longer holds the file whole, it is taken from a restore point that has it: into the
        /// folder itself when it is the file as it was deleted, else into <see cref="AsOfPointFolder"/>.
        /// </summary>
        public static Outcome Restore(DeletedFiles d, int i, int clusterSize, ClusterRead read, string folder, bool inPart, ClusterBits inUse, RestorePoints points, Action<long> wrote = null,
                                      Outcome known = null)
        {
            // what the drive holds first: a complete file is written, a maybe too (apart), anything less is only weighed
            var o = Restore(d, i, clusterSize, read, folder, false, inUse, wrote, known);
            if (o.Whole && o.Path != null) return o;
            var c = o.Proof == Proof.NotRead && o.What.StartsWith("the folder to restore into", StringComparison.Ordinal) ? null : Kept(d, i, points);
            if (c != null && (c.AsDeleted || o.Proof != Proof.NoCheck))
            {
                var kept = FromPoint(c, d.PathOf(i, out int kind), kind, d.Root, clusterSize, folder, o, wrote);
                if (kept.Path != null)
                {
                    Remove(o.Path);     // (the "maybe" written a moment ago: the restore point's copy is the certain one)
                    return kept;
                }
            }
            if (o.Path == null && inPart && o.Proof == Proof.Partly) o = Restore(d, i, clusterSize, read, folder, true, inUse, wrote, known);
            if (c != null && o.Proof != Proof.RestorePoint) o.Copy = c;
            return o;
        }

        /// <summary>
        /// A deleted file of which only Windows' record of changes still knows (deletion <paramref name="k"/> of the
        /// journal; see <see cref="DeleteJournal.Gone"/>): nothing on the drive says where its contents lay.  A
        /// restore point may still hold it, found by the number the record of changes gives.
        /// </summary>
        public static Outcome ExamineGone(DeletedFiles d, int k, RestorePoints points)
        {
            var c = KeptGone(d, k, points, out _, out _);
            return c != null ? OfCopy(c, null) : Not("only its name is left: its record on the drive is another file's now, and no restore point has it");
        }

        /// <summary>The same, restored from the restore point that has it (into <see cref="AsOfPointFolder"/>: when it
        /// was last changed before it was deleted is not known).</summary>
        public static Outcome RestoreGone(DeletedFiles d, int k, RestorePoints points, int clusterSize, string folder, Action<long> wrote = null)
        {
            var c = KeptGone(d, k, points, out string path, out int kind);
            return c != null ? FromPoint(c, path, kind, d.Root, clusterSize, folder, null, wrote) : Not("only its name is left: its record on the drive is another file's now, and no restore point has it");
        }

        /// <summary>Where the file of deletion <paramref name="k"/> was, as far as the records still say.</summary>
        public static string PathOfGone(DeletedFiles d, int k, out int kind)
        {
            var j = d.Journal;
            return d.PathIn(j.NameOf(k), (int)(j.Parent[k] & 0x0000FFFFFFFFFFFFL), (ushort)((ulong)j.Parent[k] >> 48), out kind);
        }

        static RestorePoints.Copy KeptGone(DeletedFiles d, int k, RestorePoints points, out string path, out int kind)
        {
            path = PathOfGone(d, k, out kind);
            if (points == null || points.Points.Count == 0) return null;
            lock (points) return points.Find(d.Journal.File[k], kind == DeletedFiles.PathLost ? null : path, -1, -1);
        }

        /// <summary>Copies a file out of a restore point into <paramref name="folder"/> (never onto the drive it is a
        /// point of), reads the copy back, and says what it is.</summary>
        static Outcome FromPoint(RestorePoints.Copy c, string path, int kind, string root, int clusterSize, string folder, Outcome onDrive, Action<long> wrote = null)
        {
            string part = null;
            try
            {
                string full = Path.GetFullPath(folder);
                if (string.Equals(VolumeInfo.GetVolumeRoot(full + "\\").TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase))
                    return Not("choose a folder on another drive to avoid overwriting the deleted file");
                // (found by its number, it may have had another name and place then: it goes where it was when it was deleted)
                string target = Target(path, kind, c.AsDeleted ? full : Path.Combine(full, AsOfPointFolder));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                var x = new XxHash64();
                long bytes = 0;
                using (var from = RestorePoints.Open(c))
                using (var copy = CreatePart(target, out part))
                {
                    var buf = new byte[1 << 20];
                    for (int n; (n = from.Read(buf, 0, buf.Length)) > 0; bytes += n)
                    {
                        copy.Write(buf, 0, n);
                        x.Update(buf, 0, n);
                        wrote?.Invoke(bytes + n);
                    }
                    copy.Flush(true);
                    wrote?.Invoke(-1);
                }
                Outcome judged;
                using (var back = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                    judged = Judge(path, back, clusterSize, false);
                if (judged.Hash != x.Digest() || judged.Bytes != bytes || bytes != c.Size)
                    return Not("what was written does not read back the same as the restore point gave it");
                target = Publish(part, target);
                part = null;
                SetTimes(target, c.Created, c.Modified);
                var o = OfCopy(c, onDrive);
                o.Path = target;
                o.Hash = judged.Hash;
                o.Kind = judged.Kind;
                // (what its own kind says of the copy: a file is given back as it was, whole or not at the time)
                if (judged.What.Length > 0) o.What += ". " + char.ToUpper(judged.What[0]) + judged.What.Substring(1);
                return o;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return Not(ex.Message);
            }
            finally { Remove(part); }
        }

        // ------------------------------------------------------------------ found in free space

        /// <summary>The folder for files found in a drive's free space: whole, but without the name and the folder they had.</summary>
        public const string FoundFolder = "Found in free space";

        /// <summary>Writes file <paramref name="k"/> of those found in free space into <paramref name="folder"/> (on
        /// another drive than <paramref name="root"/>, the one it was found on), under <see cref="FoundFolder"/>;
        /// the copy is read back and must pass the check of its kind again.</summary>
        public static Outcome RestoreFound(FreeSpace found, int k, string root, int clusterSize, string folder, Action<long> wrote = null)
        {
            string part = null;
            try
            {
                string full = Path.GetFullPath(folder);
                if (string.Equals(VolumeInfo.GetVolumeRoot(full + "\\").TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase))
                    return Not("choose a folder on another drive to avoid overwriting the file being recovered");
                string target = Target("?\\" + found.FileName(k), DeletedFiles.PathKnown, Path.Combine(full, FoundFolder));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                var x = new XxHash64();
                long bytes = 0;
                using (var from = found.Open(k))
                using (var copy = CreatePart(target, out part))
                {
                    var buf = new byte[1 << 20];
                    for (int n; (n = from.Read(buf, 0, buf.Length)) > 0; bytes += n)
                    {
                        copy.Write(buf, 0, n);
                        x.Update(buf, 0, n);
                        wrote?.Invoke(bytes + n);
                    }
                    copy.Flush(true);
                    wrote?.Invoke(-1);
                }
                Outcome o;
                using (var back = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                    o = Judge(found.NameOf(k), back, clusterSize, false);
                if (o.Hash != x.Digest() || o.Bytes != bytes || bytes != found.Bytes[k]) return Not("what was written does not read back the same");
                // (the drive is in use: what was there when it was searched may be another file's by now)
                if (!o.Whole) { o.Left = null; return o; }
                target = Publish(part, target);
                part = null;
                // the date it says it was made: a photo is shown where it belongs among the others, not on the day it
                // was found again
                SetTimes(target, 0, found.Made[k]);
                o.Path = target;
                return o;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return Not(ex.Message);
            }
            finally { Remove(part); }
        }

        /// <summary>What a file that is there only in part is, in a sentence or two - for a list, and for the note.</summary>
        public static string InPart(Outcome o) =>
            (o.Left != null ? "Rebuilt from the parts that could be read. " + Sentence(o.Left.What)
                            : "Missing parts were left blank. The file may only open partly, or may not open at all. " + Sentence(o.What)).Trim();

        static string Sentence(string what) => string.IsNullOrEmpty(what) ? "" : char.ToUpper(what[0]) + what.Substring(1) + ".";

        /// <summary>Adds a file to the note that says, of each file in <see cref="NotCompleteFolder"/>, what is missing.</summary>
        static void Note(string folder, string path, Outcome o)
        {
            string note = Path.Combine(folder, NoteName);
            try
            {
                if (!File.Exists(note))
                    File.WriteAllText(note, "These files were only partly recovered.\r\n" +
                                            "The notes below describe what could be saved from each file.\r\n");
                using (var text = File.AppendText(note))
                {
                    text.WriteLine();
                    text.WriteLine(path.Substring(folder.Length).TrimStart('\\'));
                    text.WriteLine("    " + InPart(o));
                    bool located = false;
                    foreach (var range in o.Ranges())
                    {
                        if (!located) text.WriteLine("    Original file offsets, starting at zero, both endpoints included. Zeros may be original.");
                        text.WriteLine("    " + range);
                        located = true;
                    }
                    if (!located) text.WriteLine("    The check could not locate the damage within the file.");
                    if (o.Blanks.UnmappedFrom < o.Written)
                        text.WriteLine($"    Further zero ranges from byte {o.Blanks.UnmappedFrom:N0} were counted without recording their positions.");
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Only a successfully created file belongs to this restore and may be cleaned up on failure.
        static FileStream CreatePart(string target, out string part)
        {
            string path = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N") + ".part");
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
            part = path;
            return stream;
        }

        static void Remove(string part)
        {
            try { if (part != null && File.Exists(part)) File.Delete(part); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Where a restored file goes: the folders it was in below <paramref name="folder"/>, each name made
        /// one Windows takes, and " (2)", " (3)" ... when the name is taken.</summary>
        static string Target(DeletedFiles d, int i, string folder) => Target(d.PathOf(i, out int kind), kind, folder);

        static string Target(string path, int kind, string folder)
        {
            string[] parts = path.Split('\\');     // "C:", folders, the name - or "?", the name
            string dir = kind == DeletedFiles.PathLost ? Path.Combine(folder, "(folder not known)") : folder;
            for (int k = 1; k < parts.Length - 1; k++) dir = Path.Combine(dir, Safe(parts[k]));
            return Available(dir, Safe(parts[parts.Length - 1]));
        }

        static string Available(string dir, string name)
        {
            string target = Path.Combine(dir, name);
            for (int n = 2; File.Exists(target) || Directory.Exists(target) || File.Exists(target + ".part"); n++)
                target = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + " (" + n + ")" + Path.GetExtension(name));
            return target;
        }

        static string Publish(string part, string target)
        {
            string candidate = target;
            while (true)
            {
                try { File.Move(part, candidate); return candidate; }
                catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
                {
                    candidate = Available(Path.GetDirectoryName(target), Path.GetFileName(target));
                }
            }
        }

        /// <summary>A name from a deleted record, as a name Windows takes: a record can hold characters and names it
        /// would refuse, and what is left of a damaged one can hold anything.</summary>
        internal static string Safe(string name)
        {
            var c = name.ToCharArray();
            for (int k = 0; k < c.Length; k++)
                if (c[k] < 32 || "<>:\"/\\|?*".IndexOf(c[k]) >= 0) c[k] = '_';
            string s = new string(c).TrimEnd(' ', '.');
            if (s.Length == 0) s = "_";
            string stem = s.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] >= '1' && stem[3] <= '9')) s = "_" + s;
            if (s.Length > 200)
            {
                string ext = Path.GetExtension(s);
                if (ext.Length > 20) ext = "";
                s = s.Substring(0, 200 - ext.Length) + ext;
            }
            return s;
        }

        static void SetTimes(string path, long created, long modified)
        {
            // the dates the file had; a record that holds nonsense there leaves the copy with today's
            try
            {
                if (modified > 0) File.SetLastWriteTimeUtc(path, DateTime.FromFileTimeUtc(modified));
                if (created > 0) File.SetCreationTimeUtc(path, DateTime.FromFileTimeUtc(created));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
