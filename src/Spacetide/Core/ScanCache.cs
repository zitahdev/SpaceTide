using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// Keeps the last full scan of each drive / folder on disk so the app can show it the moment it starts.
    /// The tree's arrays are written as they are (no per-node serialisation), in compressed blocks that are unpacked on
    /// all cores straight into one file-backed <see cref="NativeArena"/> with zero Large Object Heap allocations - a
    /// multi-million-entry scan loads in well under a second and trims back to near-zero private working set. Stored in
    /// %LOCALAPPDATA%\SpaceTide\cache, one file per scanned root, replaced atomically.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]
    public static unsafe partial class ScanCache
    {
        const string Magic = "SCCACHE8";
        /// <summary>Earlier one-byte-name format with sparse per-node arrays: still opened and upgraded on next save.</summary>
        const string LegacyOneByteMagic = "SCCACHE7";
        /// <summary>The format before names were kept one byte a letter: still opened (<see cref="FromTwoByteNames"/>).</summary>
        const string TwoByteMagic = "SCCACHE6";

        /// <summary>Whether a saved scan's format mark is one this version replaced ("SCCACHE" with a lower number).</summary>
        static bool IsOlderFormat(string magic) =>
            magic.StartsWith("SCCACHE", StringComparison.Ordinal) &&
            (!int.TryParse(magic.Substring(7), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int version) ||
             version < int.Parse(Magic.Substring(7), System.Globalization.CultureInfo.InvariantCulture));

        public sealed class Info
        {
            public string File = "";
            public string RootPath = "";
            public string RequestedPath = "";
            public string VolumeRoot = "";
            public DateTime ScannedAt;
            internal TimeSpan Elapsed;
            internal string Method;
            public long Bytes;
            internal long UsedBytes;
            public ulong JournalId;   // change-journal position the saved scan can be refreshed from (0 = none)
            public long JournalUsn;
            /// <summary>A scan of several drives and folders (<see cref="ScanSet"/>).</summary>
            public bool IsSet => ScanSet.IsSet(RequestedPath);
            /// <summary>What the scan is of (see <see cref="FileTree.Target"/>).</summary>
            public string Target => IsSet ? RequestedPath : RootPath;
        }

        public static string Dir
        {
            get
            {
                string d = AppData.Sub("cache");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        static string FileFor(string target) => Path.Combine(Dir, ScanSet.FileKey(target) + ".scan");

        /// <summary>The saved scan of exactly this drive, folder or set of them, or null.</summary>
        public static Info Find(string target) =>
            List().FirstOrDefault(i => string.Equals(i.Target.TrimEnd('\\'), (target ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

        internal static FileTree LoadComplete(string target, SizeMetric metric, int recentDays)
        {
            try
            {
                string file = FileFor(target);
                if (!File.Exists(file)) return null;
                var tree = Load(file, recentDays);
                if (tree.MissingParts.Length != 0 || !string.Equals(tree.Target, target, StringComparison.OrdinalIgnoreCase)) return null;
                if (tree.Metric != metric) tree.SortChildren(metric);
                return tree;
            }
            catch (Exception ex) when (UnreadableCache(ex)) { return null; }
            catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(UnreadableCache)) { return null; }
        }

        static bool UnreadableCache(Exception error) =>
            error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
            error is ArgumentException || error is FormatException || error is OverflowException;

        // ------------------------------------------------------------------ raw array I/O

        // Every array is stored as a run of independently compressed 2 MB blocks. That makes the file about a third of
        // the raw size, and because the blocks are packed and unpacked on all cores at once, opening a saved scan
        // takes about as long as reading the uncompressed arrays did.
        const int BlockBytes = 2 << 20;
        // 64 KB stays below the 85 KB LOH threshold and is recycled across all blocks of a save/load.
        const int CopyBytes = 1 << 16;

        static void WriteInt(Stream s, int v)
        {
            s.WriteByte((byte)v);
            s.WriteByte((byte)(v >> 8));
            s.WriteByte((byte)(v >> 16));
            s.WriteByte((byte)(v >> 24));
        }

        static int ReadInt(Stream s)
        {
            int a = s.ReadByte(), b = s.ReadByte(), c = s.ReadByte(), d = s.ReadByte();
            if ((a | b | c | d) < 0) throw new EndOfStreamException("The cached scan is truncated.");
            return a | (b << 8) | (c << 16) | (d << 24);
        }

        static void ReadExact(Stream s, byte[] buffer, int count)
        {
            int got = 0;
            while (got < count)
            {
                int r = s.Read(buffer, got, count - got);
                if (r <= 0) throw new EndOfStreamException("The cached scan is truncated.");
                got += r;
            }
        }

        static void ReadExactNative(Stream s, byte* dst, int count, byte[] scratch)
        {
            int got = 0;
            fixed (byte* sp = scratch)
            while (got < count)
            {
                int r = s.Read(scratch, 0, Math.Min(scratch.Length, count - got));
                if (r <= 0) throw new EndOfStreamException("The cached scan is truncated.");
                Buffer.MemoryCopy(sp, dst + got, count - got, r);
                got += r;
            }
        }

        // A previously opened or saved index can supply its compressed blocks after an edit.
        // Keep only offsets, lengths and a few sample bytes from the last index. Matching samples
        // merely identify candidates: the decoded bytes must match the new array completely.
        sealed class SavedBlock
        {
            public long Offset;
            public int Raw, Packed;
            public ulong Sample;
        }

        sealed class SavedIndex
        {
            public string File, Target;
            public readonly List<SavedBlock[]> Arrays = new List<SavedBlock[]>();
        }
        static volatile SavedIndex _previous;

        static ulong Sample(byte* p, int length)
        {
            if (length < 8) return (uint)length;
            ulong sample = 0;
            for (int part = 0; part < 8; part++)
                sample = unchecked(sample * 397) ^ *(ulong*)(p + (length - 8) * part / 7);
            return sample;
        }
        [DllImport("msvcrt.dll", EntryPoint = "memcmp", CallingConvention = CallingConvention.Cdecl)]
        static extern int CompareBytes(byte* a, byte* b, UIntPtr count);

        sealed class PackWorker : IDisposable
        {
            public readonly byte[] Scratch = new byte[CopyBytes];
            public readonly FileStream Previous;
            public PackWorker(string previous)
            {
                if (previous == null) return;
                try { Previous = new FileStream(previous, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.RandomAccess); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            public void Dispose() => Previous?.Dispose();
        }

        static bool TryReuse(FileStream previous, SavedBlock known, byte* src, int len, ulong sample, byte[] scratch, out byte[] result)
        {
            result = null;
            if (known == null || known.Raw != len || known.Sample != sample) return false;
            try
            {
                var encoded = new byte[known.Packed];
                previous.Position = known.Offset;
                ReadExact(previous, encoded, encoded.Length);
                using (var z = new DeflateStream(new MemoryStream(encoded), CompressionMode.Decompress))
                fixed (byte* cmp = scratch)
                {
                    int at = 0;
                    while (at < len)
                    {
                        int n = z.Read(scratch, 0, Math.Min(scratch.Length, len - at));
                        if (n <= 0 || CompareBytes(src + at, cmp, (UIntPtr)n) != 0) return false;
                        at += n;
                    }
                    if (z.ReadByte() != -1) return false;
                }
                result = encoded;
                return true;
            }
            catch (IOException) { return false; }
            catch (InvalidDataException) { return false; }
        }

        /// <summary>
        /// Workers read compressed blocks directly from the same read-only view. Only the header reader moves
        /// the stream position. If a view is unavailable, stage a bounded batch of blocks from the file instead.
        /// </summary>
        sealed class BlockSet : IDisposable
        {
            readonly List<long> _src = new List<long>();
            readonly List<long> _bytes = new List<long>();
            readonly List<UnpackItem> _ready = new List<UnpackItem>();
            byte[] _readScratch;
            int _largestRaw;
            const int MaxPackedSize = BlockBytes + (1 << 16);

            struct UnpackItem
            {
                public MemoryMappedViewStream View;
                public byte[] SmallPacked;
                public NativeScratch<byte> Packed;
                public long DestPtr;
                public SavedBlock Entry;
            }

            public readonly SavedIndex Index = new SavedIndex();

            public void Dispose() => ReleaseBatch();

            void ReleaseBatch()
            {
                foreach (var block in _ready) block.Packed.Dispose();
                _ready.Clear();
            }

            public void Add(void* array, long bytes)
            {
                _src.Add((long)array);
                _bytes.Add(bytes);
            }

            public void WriteAll(Stream s, SavedIndex old, FileTree mapped = null)
            {
                // flatten to blocks
                var blockArray = new List<int>();
                var blockOfs = new List<long>();
                for (int a = 0; a < _src.Count; a++)
                    for (long ofs = 0; ofs < _bytes[a]; ofs += BlockBytes)
                    {
                        blockArray.Add(a);
                        blockOfs.Add(ofs);
                    }
                foreach (long length in _bytes) Index.Arrays.Add(new SavedBlock[(int)((length + BlockBytes - 1) / BlockBytes)]);
                int n = blockArray.Count;
                // Compare one representative per sample. Workers never wait for its compression;
                // the output pass resolves references. Process large saves in bounded waves so
                // peak compressed MemoryStream buffers stay small instead of scaling with drive size.
                var bySample = n > 1 && _bytes.Any(length => length >= BlockBytes) ? new ConcurrentDictionary<ulong, int>() : null;
                var sameAs = bySample == null ? null : new int[n];
                var writtenPos = new long[n];
                var writtenLen = new int[n];
                int waveSize = Math.Max(16, Math.Min(32, Environment.ProcessorCount * 2));
                // Small scans finish in one wave. Bound simultaneous deflaters and the
                // first allocation per column without limiting throughput on entire drives.
                bool smallSave = n <= waveSize;
                var compression = new ParallelOptions { MaxDegreeOfParallelism = smallSave ? 4 : -1 };
                int waveStart = 0, waveEnd = 0;
                var waveStreams = new MemoryStream[waveSize];
                var packed = new MemoryStream[waveSize];
                byte[] copyBuf = null;

                void CompressWave(int from, int to)
                {
                    int lenWave = to - from;
                    Array.Clear(packed, 0, lenWave);
                    Parallel.For(from, to, compression, () => new PackWorker(old?.File), (k, loop, worker) =>
                    {
                        var previous = worker.Previous;
                        var buffer = worker.Scratch;
                        int a = blockArray[k];
                        long ofs = blockOfs[k];
                        int len = (int)Math.Min(BlockBytes, _bytes[a] - ofs);
                        long src = _src[a] + ofs;
                        int blockNumber = (int)(ofs / BlockBytes);
                        SavedBlock known = previous != null && a < old.Arrays.Count && blockNumber < old.Arrays[a].Length ? old.Arrays[a][blockNumber] : null;
                        var entry = Index.Arrays[a][blockNumber] = new SavedBlock { Sample = Sample((byte*)src, len), Raw = len };
                        if (len == BlockBytes && bySample != null)
                        {
                            int representative = bySample.GetOrAdd(entry.Sample, k);
                            if (representative != k)
                            {
                                long other = _src[blockArray[representative]] + blockOfs[representative];
                                if (CompareBytes((byte*)src, (byte*)other, (UIntPtr)len) == 0)
                                {
                                    sameAs[k] = representative;
                                    return worker;
                                }
                            }
                        }
                        int slot = k - from;
                        if (known != null && TryReuse(previous, known, (byte*)src, len, entry.Sample, buffer, out var same))
                        {
                            packed[slot] = new MemoryStream(same, writable: false);
                            return worker;
                        }
                        byte* data = (byte*)src;
                        bool repeats = len >= CopyBytes && *(ulong*)data == *(ulong*)(data + 16) &&
                            *(ulong*)(data + 8) == *(ulong*)(data + 24) &&
                            CompareBytes(data, data + 16, (UIntPtr)(len - 16)) == 0;
                        var output = waveStreams[slot];
                        if (output == null)
                        {
                            int initial = repeats ? 16384 : len / 3 + 4096;
                            waveStreams[slot] = output = new MemoryStream(smallSave ? Math.Min(CopyBytes, initial) : initial);
                        }
                        else output.SetLength(0);
                        packed[slot] = output;
                        using (var z = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
                        fixed (byte* dst = buffer)
                        {
                            for (int at = 0; at < len; at += buffer.Length)
                            {
                                int part = Math.Min(buffer.Length, len - at);
                                Buffer.MemoryCopy(data + at, dst, buffer.Length, part);
                                z.Write(buffer, 0, part);
                            }
                        }
                        return worker;
                    }, worker => worker.Dispose());
                    waveStart = from;
                    waveEnd = to;
                }

                int block = 0;
                for (int a = 0; a < _src.Count; a++)
                {
                    int blocks = (int)((_bytes[a] + BlockBytes - 1) / BlockBytes);
                    WriteInt(s, blocks);
                    for (int k = 0; k < blocks; k++, block++)
                    {
                        if (block >= waveEnd)
                        {
                            if (block != 0) mapped?.TrimWorkingSet();
                            CompressWave(block, Math.Min(n, block + waveSize));
                        }
                        var entry = Index.Arrays[a][k];
                        var payload = packed[block - waveStart];
                        if (payload != null)
                        {
                            entry.Packed = (int)payload.Length;
                            WriteInt(s, entry.Raw);
                            WriteInt(s, entry.Packed);
                            entry.Offset = s.Position;
                            writtenPos[block] = entry.Offset;
                            writtenLen[block] = entry.Packed;
                            payload.WriteTo(s);
                        }
                        else
                        {
                            int rep = sameAs[block];
                            if (rep >= waveStart && rep < waveEnd && packed[rep - waveStart] != null)
                            {
                                var repStream = packed[rep - waveStart];
                                entry.Packed = (int)repStream.Length;
                                WriteInt(s, entry.Raw);
                                WriteInt(s, entry.Packed);
                                entry.Offset = s.Position;
                                writtenPos[block] = entry.Offset;
                                writtenLen[block] = entry.Packed;
                                repStream.WriteTo(s);
                            }
                            else
                            {
                                int repBytes = writtenLen[rep];
                                if (copyBuf == null || copyBuf.Length < repBytes) copyBuf = new byte[repBytes];
                                long writeAt = s.Position;
                                s.Position = writtenPos[rep];
                                ReadExact(s, copyBuf, repBytes);
                                s.Position = writeAt;
                                entry.Packed = repBytes;
                                WriteInt(s, entry.Raw);
                                WriteInt(s, entry.Packed);
                                entry.Offset = s.Position;
                                writtenPos[block] = entry.Offset;
                                writtenLen[block] = entry.Packed;
                                s.Write(copyBuf, 0, repBytes);
                            }
                        }
                    }
                }
            }

            /// <summary>Reads the packed blocks of one array. Destination remains valid through <see cref="UnpackAll"/>.</summary>
            public void Read(Stream s, void* array, long bytes)
            {
                int blocks = ReadInt(s);
                if (blocks != (int)((bytes + BlockBytes - 1) / BlockBytes)) throw new InvalidDataException("The cached scan is damaged.");
                var stored = new SavedBlock[blocks];
                Index.Arrays.Add(stored);
                long dst = (long)array;
                for (int k = 0; k < blocks; k++)
                {
                    long ofs = (long)k * BlockBytes;
                    int raw = ReadInt(s);
                    int len = ReadInt(s);
                    if (raw != (int)Math.Min(BlockBytes, bytes - ofs) || len <= 0 || len > MaxPackedSize)
                        throw new InvalidDataException("The cached scan is damaged.");
                    if (len > s.Length - s.Position) throw new EndOfStreamException("The cached scan is truncated.");
                    var entry = stored[k] = new SavedBlock { Offset = s.Position, Packed = len, Raw = raw };
                    var item = new UnpackItem { View = s as MemoryMappedViewStream, DestPtr = dst + ofs, Entry = entry };
                    if (item.View != null)
                    {
                        s.Position += len;
                        _ready.Add(item);
                    }
                    else if (len <= CopyBytes)
                    {
                        item.SmallPacked = new byte[len];
                        ReadExact(s, item.SmallPacked, len);
                        _ready.Add(item);
                    }
                    else
                    {
                        item.Packed = new NativeScratch<byte>(len);
                        _ready.Add(item);
                        ReadExactNative(s, item.Packed.Ptr, len, _readScratch ??= new byte[CopyBytes]);
                    }
                    if (raw > _largestRaw) _largestRaw = raw;
                    if (item.View == null && _ready.Count >= 16) UnpackAll();
                }
            }

            static void UnpackOne(UnpackItem block, byte[] buffer)
            {
                int want = block.Entry.Raw, got = 0;
                using (Stream input = block.View != null
                    ? new UnmanagedMemoryStream(block.View.SafeMemoryMappedViewHandle, block.Entry.Offset, block.Entry.Packed)
                    : block.SmallPacked != null ? new MemoryStream(block.SmallPacked, writable: false)
                    : new UnmanagedMemoryStream(block.Packed.Ptr, block.Entry.Packed))
                using (var z = new DeflateStream(input, CompressionMode.Decompress))
                {
                    fixed (byte* src = buffer)
                    while (got < want)
                    {
                        int read = z.Read(buffer, 0, Math.Min(buffer.Length, want - got));
                        if (read <= 0) throw new InvalidDataException("The cached scan is damaged.");
                        Buffer.MemoryCopy(src, (byte*)block.DestPtr + got, want - got, read);
                        got += read;
                    }
                }
                block.Entry.Sample = Sample((byte*)block.DestPtr, want);
            }

            public void UnpackAll()
            {
                int copy = Math.Min(CopyBytes, _largestRaw);
                try
                {
                    Parallel.For(0, _ready.Count, () => new byte[copy], (k, loop, buffer) =>
                    {
                        UnpackOne(_ready[k], buffer);
                        return buffer;
                    }, buffer => { });
                }
                catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e => e is InvalidDataException))
                {
                    throw new InvalidDataException("The cached scan is damaged.", ex);
                }
                ReleaseBatch();
            }
        }

        // ------------------------------------------------------------------ save / load

        public static void TrySave(FileTree t)
        {
            try { Save(t); } catch { }
        }

        public static void Save(FileTree t)
        {
            // nothing of SpaceTide's own goes on a drive while its deleted files are looked for (AppData.HoldWrites)
            if (t.LiveSession != null || AppData.WritesHeld) return;
            t = t.FullIndex;
            SaveFile(t, FileFor(t.Target));
            // Only persist a component's full namespace if the user selected that whole drive.
            if (t.RefreshDrives != null && t.Version == t.RefreshDrivesVersion)
                foreach (var path in t.Parts)
                    if (t.RefreshDrives.TryGetValue(path, out var drive) && CanSaveMft(drive))
                        SaveFile(drive, DriveBaseline(path), rememberBlocks: false);
        }

        internal static void SaveFile(FileTree t, string file, bool rememberBlocks = true)
        {
            // Keep the last complete set when a drive is missing. A first partial scan can still be reopened.
            bool firstOnly = t.MissingParts.Length > 0;
            if (firstOnly && File.Exists(file)) return;
            // A save that never finished (the PC went off, the app was ended) left its staging file, as large as a scan.
            // One being written cannot be deleted, and the ten minutes leave another copy's save alone besides.
            foreach (var old in Staging())
                if ((DateTime.UtcNow - old.LastWriteTimeUtc).TotalMinutes > 10)
                    try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            SavedIndex freshlyWritten;
            try
            {
                freshlyWritten = WriteCache(tmp, t);
                if (!firstOnly && File.Exists(file)) File.Replace(tmp, file, null);
                else
                {
                    try { File.Move(tmp, file); }
                    catch (IOException) when (File.Exists(file))
                    {
                        if (firstOnly) return;
                        File.Replace(tmp, file, null);
                    }
                }
            }
            finally
            {
                // A failed save cannot leave this writer's staging file behind.
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            freshlyWritten.File = file;
            freshlyWritten.Target = t.Target;
            if (rememberBlocks) _previous = freshlyWritten;
        }

        static SavedIndex WriteCache(string tmp, FileTree t)
        {
            SavedIndex freshlyWritten;
            int n = t.Count;
            var state = CanSaveMft(t) ? t.Mft : null;
            int version = t.Version;
            long journal = state?.JournalUsn ?? 0;
            var openFiles = t.OpenFiles;
            // Each different name is written once; a Fast scan's further names (hard links) go into the same letters.
            int[] extraStart = null;
            ushort[] extraLen = null;
            if (state != null)
            {
                int links = state.Links.Length, exchanged = state.Exchanged.Length;
                extraStart = new int[links + exchanged];
                extraLen = new ushort[links + exchanged];
                var lp = state.Links.Ptr;
                var ep = state.Exchanged.Ptr;
                for (int i = 0; i < links; i++) { extraStart[i] = lp[i].Start; extraLen[i] = lp[i].Len; }
                for (int i = 0; i < exchanged; i++) { extraStart[links + i] = ep[i].Start; extraLen[links + i] = ep[i].Len; }
            }
            bool mapped = t.Count >= 2_000_000 && t.Parent.Owner != t._arena && t.Parent.Owner?.FileBacked == true;
            if (mapped) t.TrimWorkingSet();
            using (var shared = ShareNames(t.Names, t.WideNames, t.NameStart, t.NameLen, n, extraStart, extraLen))
            {
                if (mapped) t.TrimWorkingSet();
                int names = shared.Names.Length, wide = shared.Wide.Length;
                string magic = Magic;
                char[] twoBytes = null;
#if TESTS
                if (SaveTwoBytesForTests)
                {
                    twoBytes = AsTwoBytes(shared.Names.Ptr, shared.Names.Length, shared.Wide.Ptr, shared.Wide.Length, shared.Starts.Ptr, shared.Starts.Length);
                    magic = TwoByteMagic;
                    names = twoBytes.Length;
                }
#endif
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.SequentialScan))
                {
                    var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
                    w.Write(magic);
                    w.Write(t.RootPath);
                    w.Write(t.RequestedPath ?? "");
                    w.Write(t.VolumeRoot ?? "");
                    w.Write(t.FileSystem ?? "");
                    w.Write(t.ScanMethod ?? "");
                    w.Write(t.ScannedAt.ToBinary());
                    w.Write(t.Elapsed.Ticks);
                    w.Write(t.VolumeTotalBytes);
                    w.Write(t.VolumeFreeBytes);
                    w.Write(t.Root);
                    w.Write(n);
                    w.Write(names);
                    w.Write(t.ChildListLength);
                    w.Write((int)t.Metric);
                    w.Write(t.DeniedCount);
                    w.Write(t.OrphanCount);
                    w.Write(t.HardLinkCount);
                    w.Write(t.ScanThreads);
                    w.Write(t.HardLinkDuplicateBytes);
                    w.Write(t.Notes.Count);
                    foreach (var note in t.Notes) w.Write(note);
                    w.Write(t.JournalId);
                    w.Write(t.JournalUsn);
                    w.Write(t.FullScanAt.ToBinary());
                    w.Write(t.RefreshCount);
                    w.Write(t.RefreshNote ?? "");
                    w.Write(t.GapAtFullScan);
                    w.Write(openFiles.Count);
                    foreach (var kv in openFiles) { w.Write(kv.Key); w.Write(kv.Value); }
                    w.Write(t.FileId != null);
                    if (twoBytes == null)
                    {
                        w.Write(wide);
                        w.Write(t.DirCount);
                        w.Write(t.Size.HiCount);
                        w.Write(t.Alloc.HiCount);
                        bool hasJunc = t.Flags.JunctionBuf != null;
                        w.Write(hasJunc);
                        var lenOv = t.NameLen.Overflow;
                        w.Write(lenOv?.Count ?? 0);
                        if (lenOv != null) foreach (var kv in lenOv) { w.Write(kv.Key); w.Write(kv.Value); }
                        var idOv = t.FileId?.Overflow;
                        w.Write(idOv?.Count ?? 0);
                        if (idOv != null) foreach (var kv in idOv) { w.Write(kv.Key); w.Write(kv.Value); }
                    }
                    w.Flush();
                    if (twoBytes != null)
                    {
                        // Legacy SCCACHE6 writer used only by backward-compatibility tests (SaveTwoBytesForTests).
                        using (var rawSize = new NativeScratch<long>(n))
                        using (var rawAlloc = new NativeScratch<long>(n))
                        using (var rawFlags = new NativeScratch<NodeFlags>(n))
                        using (var rawLen = new NativeScratch<ushort>(n))
                        using (var rawFiles = new NativeScratch<int>(n))
                        using (var rawDirs = new NativeScratch<int>(n))
                        using (var rawChildStart = new NativeScratch<int>(n))
                        using (var rawChildCount = new NativeScratch<int>(n))
                        using (var rawFileId = t.FileId != null ? new NativeScratch<long>(n) : default)
                        using (var set = new BlockSet())
                        {
                            t.Size.CopyTo(rawSize.Ptr, n);
                            t.Alloc.CopyTo(rawAlloc.Ptr, n);
                            t.Flags.CopyTo(rawFlags.Ptr, n);
                            t.NameLen.CopyTo(rawLen.Ptr, n);
                            for (int i = 0; i < n; i++)
                            {
                                int ds = t._dirIndex.SlotOf(i);
                                if (ds < 0) continue;
                                rawFiles.Ptr[i] = t._dirFiles[ds];
                                rawDirs.Ptr[i] = t._dirDirs[ds];
                                rawChildStart.Ptr[i] = t._dirChildStart[ds];
                                rawChildCount.Ptr[i] = t._dirChildCount[ds];
                            }
                            if (t.FileId != null) t.FileId.CopyTo(rawFileId.Ptr, n);
                            fixed (char* twoByteChars = twoBytes)
                            {
                                set.Add(t.Parent.Ptr, 4L * n);
                                set.Add(rawSize.Ptr, 8L * n);
                                set.Add(rawAlloc.Ptr, 8L * n);
                                set.Add(t.Modified.Ptr, 8L * n);
                                set.Add(rawFlags.Ptr, 4L * n);
                                set.Add(shared.Starts.Ptr, 4L * n);
                                set.Add(rawLen.Ptr, 2L * n);
                                set.Add(rawFiles.Ptr, 4L * n);
                                set.Add(rawDirs.Ptr, 4L * n);
                                set.Add(rawChildStart.Ptr, 4L * n);
                                set.Add(rawChildCount.Ptr, 4L * n);
                                set.Add(t.ChildList.Ptr, 4L * t.ChildListLength);
                                set.Add(twoByteChars, 2L * names);
                                if (t.FileId != null) set.Add(rawFileId.Ptr, 8L * n);
                                set.WriteAll(fs, null);
                                freshlyWritten = set.Index;
                            }
                        }
                    }
                    else
                    {
                        int dirCount = t.DirCount;
                        int sizeHiCount = t.Size.HiCount, allocHiCount = t.Alloc.HiCount;
                        var junc = t.Flags.JunctionBuf;
                        fixed (long* sizeHi = t.Size.Hi, allocHi = t.Alloc.Hi)
                        using (var set = new BlockSet())
                        {
                            set.Add(t.Parent.Ptr, 4L * n);
                            set.Add(t.Size.Lo, 4L * n);
                            if (sizeHiCount > 0) set.Add(sizeHi, 8L * sizeHiCount);
                            set.Add(t.Alloc.Lo, 4L * n);
                            if (allocHiCount > 0) set.Add(allocHi, 8L * allocHiCount);
                            set.Add(t.Modified.Ptr, 8L * n);
                            set.Add(t.Flags.Lo, 2L * n);
                            if (junc != null) set.Add(junc.Ptr, 4L * junc.Length);
                            set.Add(shared.Starts.Ptr, 4L * n);
                            set.Add(t.NameLen.Lo, n);
                            set.Add(t._dirFiles.Ptr, 4L * dirCount);
                            set.Add(t._dirDirs.Ptr, 4L * dirCount);
                            set.Add(t._dirChildStart.Ptr, 4L * dirCount);
                            set.Add(t._dirChildCount.Ptr, 4L * dirCount);
                            set.Add(t.ChildList.Ptr, 4L * t.ChildListLength);
                            set.Add(shared.Names.Ptr, names);
                            set.Add(shared.Wide.Ptr, 2L * wide);
                            if (t.FileId != null)
                            {
                                set.Add(t.FileId.Lo, 4L * n);
                                set.Add(t.FileId.Seq, 2L * n);
                            }
                            var old = _previous;
                            set.WriteAll(fs, old != null && string.Equals(t.Target, old.Target, StringComparison.OrdinalIgnoreCase) ? old : null, mapped ? t : null);
                            freshlyWritten = set.Index;
                        }
                    }
                    w.Write(magic); // trailer: detects truncated files
                    if (t.DriveSpace != null || t.DriveTimes != null || state != null)
                    {
                        w.Write(t.DriveSpace?.Count ?? 0);
                        if (t.DriveSpace != null)
                            foreach (var drive in t.DriveSpace)
                            {
                                w.Write(drive.Key);
                                w.Write(drive.Value.Total);
                                w.Write(drive.Value.Free);
                            }
                        w.Write(magic);
                    }
                    if (t.DriveTimes != null || state != null)
                    {
                        w.Write(t.DriveTimes?.Length ?? 0);
                        if (t.DriveTimes != null)
                            foreach (var drive in t.DriveTimes)
                            {
                                w.Write(drive.Drive);
                                w.Write(drive.Elapsed.Ticks);
                            }
                        w.Write(magic);
                    }
                    // A scan changed while its lists were being copied is not one to keep, whatever made it: the save after
                    // the change writes it whole.
                    if (version != t.Version) throw new IOException("The scan changed while it was being saved.");
                    if (state != null)
                    {
                        WriteMft(w, t, state, shared.Starts.Ptr, n, names, twoBytes == null ? wide : -1);
                        if (version != t.Version || t.Touched != null || journal != state.JournalUsn || openFiles != t.OpenFiles)
                            throw new IOException("The scan changed while it was being saved.");
                    }
                }
            }
            return freshlyWritten;
        }

#if TESTS
        internal static bool StreamForTests;
#endif
        static Stream OpenCache(FileStream file)
        {
#if TESTS
            if (StreamForTests) return file;
#endif
            long length = file.Length;
            if (length <= CopyBytes || (IntPtr.Size == 4 && length > int.MaxValue)) return file;
            try
            {
                // Map the handle we opened. A concurrent save can atomically replace the path at any point.
                using var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read,
                    HandleInheritability.None, leaveOpen: true);
                return map.CreateViewStream(0, length, MemoryMappedFileAccess.Read);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is OutOfMemoryException)
            {
                file.Position = 0;
                return file;
            }
        }

        public static FileTree Load(string file, int recentDays) => IgnoredPaths.Current.Apply(LoadIndex(file, recentDays));

        static FileTree LoadIndex(string file, int recentDays)
        {
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, CopyBytes, FileOptions.SequentialScan))
            using (var fs = OpenCache(input))
            {
                SavedIndex freshlyRead;
                var r = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
                string magic = r.ReadString();
                bool twoBytes = magic == TwoByteMagic;
                bool legacyOneByte = magic == LegacyOneByteMagic;
                bool legacy = twoBytes || legacyOneByte;
                if (magic != Magic && !legacy) throw new InvalidDataException("Not a SpaceTide scan cache.");
                var t = new FileTree
                {
                    RootPath = r.ReadString(),
                    RequestedPath = r.ReadString(),
                    VolumeRoot = r.ReadString(),
                    FileSystem = r.ReadString(),
                    ScanMethod = r.ReadString(),
                };
                t.ScannedAt = DateTime.FromBinary(r.ReadInt64());
                t.Elapsed = TimeSpan.FromTicks(r.ReadInt64());
                t.VolumeTotalBytes = r.ReadInt64();
                t.VolumeFreeBytes = r.ReadInt64();
                t.Root = r.ReadInt32();
                int n = r.ReadInt32();
                int names = r.ReadInt32();
                int childLen = r.ReadInt32();
                var metric = (SizeMetric)r.ReadInt32();
                t.DeniedCount = r.ReadInt32();
                t.OrphanCount = r.ReadInt32();
                t.HardLinkCount = r.ReadInt32();
                t.ScanThreads = r.ReadInt32();
                t.HardLinkDuplicateBytes = r.ReadInt64();
                int notes = r.ReadInt32();
                for (int i = 0; i < notes; i++) t.Notes.Add(r.ReadString());
                t.JournalId = r.ReadUInt64();
                t.JournalUsn = r.ReadInt64();
                t.FullScanAt = DateTime.FromBinary(r.ReadInt64());
                t.RefreshCount = r.ReadInt32();
                t.RefreshNote = r.ReadString();
                t.GapAtFullScan = r.ReadInt64();
                int open = r.ReadInt32();
                if (open < 0 || open > 50_000_000) throw new InvalidDataException("The cached scan is damaged.");
                for (int i = 0; i < open; i++) { long fileId = r.ReadInt64(); t.OpenFiles[fileId] = r.ReadInt64(); }
                bool hasIds = r.ReadBoolean();
                int wide = twoBytes ? 0 : r.ReadInt32();
                if (n <= 0 || n > 200_000_000 || t.Root < 0 || t.Root >= n || childLen < 0 || childLen > n || names < 0 ||
                    wide < 0 || wide > 0x3FFFFFDF || (twoBytes && names > 0x3FFFFFDF))
                    throw new InvalidDataException("The cached scan is damaged.");
                t.Count = n;
                t.ChildListLength = childLen;

                if (!legacy)
                {
                    int dirCount = r.ReadInt32();
                    int sizeHiCount = r.ReadInt32();
                    int allocHiCount = r.ReadInt32();
                    bool hasJunc = r.ReadBoolean();
                    if (dirCount < 0 || dirCount > n || sizeHiCount < 0 || sizeHiCount > n || allocHiCount < 0 || allocHiCount > n)
                        throw new InvalidDataException("The cached scan is damaged.");
                    int lenOvCount = r.ReadInt32();
                    if (lenOvCount < 0 || lenOvCount > n) throw new InvalidDataException("The cached scan is damaged.");
                    Dictionary<int, ushort> lenOv = lenOvCount > 0 ? new Dictionary<int, ushort>(lenOvCount) : null;
                    for (int i = 0; i < lenOvCount; i++)
                    {
                        int idx = r.ReadInt32();
                        ushort lv = r.ReadUInt16();
                        if ((uint)idx >= (uint)n) throw new InvalidDataException("The cached scan is damaged.");
                        lenOv[idx] = lv;
                    }
                    int idOvCount = r.ReadInt32();
                    if (idOvCount < 0 || idOvCount > n || (!hasIds && idOvCount > 0)) throw new InvalidDataException("The cached scan is damaged.");
                    Dictionary<int, long> idOv = idOvCount > 0 ? new Dictionary<int, long>(idOvCount) : null;
                    for (int i = 0; i < idOvCount; i++)
                    {
                        int idx = r.ReadInt32();
                        long iv = r.ReadInt64();
                        if ((uint)idx >= (uint)n) throw new InvalidDataException("The cached scan is damaged.");
                        idOv[idx] = iv;
                    }

                    // Pack every column of the loaded FileTree into ONE file-backed NativeArena with zero LOH arrays.
                    int numChunks = (n + 63) >> 6;
                    int juncWords = hasJunc ? ((n + 31) >> 5) : 0;
                    int childCap = Math.Max(1, childLen);
                    int dirOrderCap = Math.Max(1, dirCount);
                    var layout = new NativeArenaLayout();
                    long offFlags = layout.Reserve<ushort>(n);
                    long offJunc = layout.Reserve<uint>(juncWords);
                    long offDirChunks = layout.Reserve<DirIndex.Chunk>(numChunks);
                    long offParent = layout.Reserve<int>(n);
                    long offNameStart = layout.Reserve<int>(n);
                    long offNameLen = layout.Reserve<byte>(n);
                    long offNames = layout.Reserve<byte>(names);
                    long offWide = layout.Reserve<char>(wide);
                    long offChildList = layout.Reserve<int>(childCap);
                    long offDirChildStart = layout.Reserve<int>(dirCount);
                    long offDirChildCount = layout.Reserve<int>(dirCount);
                    long offDirFiles = layout.Reserve<int>(dirCount);
                    long offDirDirs = layout.Reserve<int>(dirCount);
                    long offDirOrder = layout.Reserve<int>(dirOrderCap);
                    long offSize = layout.Reserve<uint>(n);
                    long offAlloc = layout.Reserve<uint>(n);
                    long offDirRecent = layout.Reserve<uint>(dirCount);
                    long offMod = layout.Reserve<long>(n);
                    long offFileIdLo = hasIds ? layout.Reserve<uint>(n) : -1;
                    long offFileIdSeq = hasIds ? layout.Reserve<ushort>(n) : -1;

                    var arena = layout.Allocate(preferFileBacked: true);
                    t._arena = arena;
                    var flagsLo = arena.Slice<ushort>(offFlags, n);
                    var junc = juncWords > 0 ? arena.Slice<uint>(offJunc, juncWords) : null;
                    var dirChunks = arena.Slice<DirIndex.Chunk>(offDirChunks, numChunks);
                    t.Parent = arena.Slice<int>(offParent, n);
                    t.NameStart = arena.Slice<int>(offNameStart, n);
                    var nameLenLo = arena.Slice<byte>(offNameLen, n);
                    t.Names = arena.Slice<byte>(offNames, names);
                    t.WideNames = wide == 0 ? FileTree.NoWideNames : arena.Slice<char>(offWide, wide);
                    t.ChildList = arena.Slice<int>(offChildList, childCap);
                    var dirChildStart = arena.Slice<int>(offDirChildStart, dirCount);
                    var dirChildCount = arena.Slice<int>(offDirChildCount, dirCount);
                    var dirFiles = arena.Slice<int>(offDirFiles, dirCount);
                    var dirDirs = arena.Slice<int>(offDirDirs, dirCount);
                    var dirOrder = arena.Slice<int>(offDirOrder, dirOrderCap);
                    var sizeLo = arena.Slice<uint>(offSize, n);
                    var allocLo = arena.Slice<uint>(offAlloc, n);
                    var dirRecent = CompactLongs.FromRaw(arena.Slice<uint>(offDirRecent, dirCount), null);
                    t.Modified = arena.Slice<long>(offMod, n);
                    var idLo = hasIds ? arena.Slice<uint>(offFileIdLo, n) : null;
                    var idSeq = hasIds ? arena.Slice<ushort>(offFileIdSeq, n) : null;
                    var sizeHi = sizeHiCount > 0 ? new long[sizeHiCount] : null;
                    var allocHi = allocHiCount > 0 ? new long[allocHiCount] : null;

                    fixed (long* sizeHiP = sizeHi, allocHiP = allocHi)
                    using (var set = new BlockSet())
                    {
                        set.Read(fs, t.Parent.Ptr, 4L * n);
                        set.Read(fs, sizeLo.Ptr, 4L * n);
                        if (sizeHiCount > 0) set.Read(fs, sizeHiP, 8L * sizeHiCount);
                        set.Read(fs, allocLo.Ptr, 4L * n);
                        if (allocHiCount > 0) set.Read(fs, allocHiP, 8L * allocHiCount);
                        set.Read(fs, t.Modified.Ptr, 8L * n);
                        set.Read(fs, flagsLo.Ptr, 2L * n);
                        if (junc != null) set.Read(fs, junc.Ptr, 4L * junc.Length);
                        set.Read(fs, t.NameStart.Ptr, 4L * n);
                        set.Read(fs, nameLenLo.Ptr, n);
                        set.Read(fs, dirFiles.Ptr, 4L * dirCount);
                        set.Read(fs, dirDirs.Ptr, 4L * dirCount);
                        set.Read(fs, dirChildStart.Ptr, 4L * dirCount);
                        set.Read(fs, dirChildCount.Ptr, 4L * dirCount);
                        set.Read(fs, t.ChildList.Ptr, 4L * childLen);
                        set.Read(fs, t.Names.Ptr, names);
                        set.Read(fs, t.WideNames.Ptr, 2L * wide);
                        if (hasIds)
                        {
                            set.Read(fs, idLo.Ptr, 4L * n);
                            set.Read(fs, idSeq.Ptr, 2L * n);
                        }
                        ReadTrailers(r, fs, magic, t, n);
                        set.UnpackAll();
                        freshlyRead = set.Index;
                    }
                    // Validate compact overflow tags and build DirIndex in parallel so loading stays within ~1 ms overhead.
                    DirIndex dirIndex = null;
                    void ValidateNameLens()
                    {
                        byte* nl = nameLenLo.Ptr;
                        if (lenOv == null)
                        {
                            for (int i = 0; i < n; i++)
                                if (nl[i] == 255) throw new InvalidDataException("Invalid cached name length.");
                        }
                        else
                        {
                            for (int i = 0; i < n; i++)
                                if (nl[i] == 255 && !lenOv.ContainsKey(i)) throw new InvalidDataException("Invalid cached name length.");
                        }
                    }
                    if (n < 65536)
                    {
                        CompactLongs.ValidateRaw(sizeLo, sizeHi);
                        CompactLongs.ValidateRaw(allocLo, allocHi);
                        ValidateNameLens();
                        dirIndex = DirIndex.Build(flagsLo, n, dirChunks);
                    }
                    else
                    {
                        try
                        {
                            Parallel.Invoke(
                                () => CompactLongs.ValidateRaw(sizeLo, sizeHi),
                                () => CompactLongs.ValidateRaw(allocLo, allocHi),
                                ValidateNameLens,
                                () => dirIndex = DirIndex.Build(flagsLo, n, dirChunks));
                        }
                        catch (AggregateException ex)
                        {
                            foreach (var inner in ex.Flatten().InnerExceptions)
                                if (inner is InvalidDataException) throw inner;
                            throw;
                        }
                    }
                    if (dirIndex.DirCount != dirCount) throw new InvalidDataException("Invalid cached directory count.");
                    t.Size = CompactLongs.FromRaw(sizeLo, sizeHi);
                    t.Alloc = CompactLongs.FromRaw(allocLo, allocHi);
                    t.Flags = CompactFlags.FromRaw(flagsLo, junc);
                    t.NameLen = CompactLengths.FromRaw(nameLenLo, lenOv);
                    if (hasIds) t.FileId = CompactFileIds.FromRaw(idLo, idSeq, idOv);
                    t.AttachDirMaps(dirIndex, dirFiles, dirDirs, dirChildStart, dirChildCount, dirRecent);
                    t.SetPreallocatedDirOrder(dirOrder);
                    if (fs.Position < fs.Length) t.Mft = ReadMft(r, t, names, twoBytes: false);
                }
                else
                {
                    // Legacy SCCACHE6 / SCCACHE7: unpack into NativeScratch buffers, compact into one file-backed NativeArena,
                    // dispose all scratch buffers immediately, and mark for background upgrade.
                    bool large = n >= 500_000;
                    using (var rawParent = new NativeScratch<int>(n, preferFileBacked: large))
                    using (var rawSize = new NativeScratch<long>(n, preferFileBacked: large))
                    using (var rawAlloc = new NativeScratch<long>(n, preferFileBacked: large))
                    using (var rawMod = new NativeScratch<long>(n, preferFileBacked: large))
                    using (var rawFlags = new NativeScratch<NodeFlags>(n, preferFileBacked: large))
                    using (var rawNameStart = new NativeScratch<int>(n, preferFileBacked: large))
                    using (var rawNameLen = new NativeScratch<ushort>(n, preferFileBacked: large))
                    using (var rawFiles = new NativeScratch<int>(n, preferFileBacked: large))
                    using (var rawDirs = new NativeScratch<int>(n, preferFileBacked: large))
                    using (var rawChildStart = new NativeScratch<int>(n, preferFileBacked: large))
                    using (var rawChildCount = new NativeScratch<int>(n, preferFileBacked: large))
                    using (var rawChildList = new NativeScratch<int>(Math.Max(1, childLen), preferFileBacked: large))
                    using (var rawNames = twoBytes ? default : new NativeScratch<byte>(names, preferFileBacked: large))
                    using (var rawWide = twoBytes ? default : new NativeScratch<char>(wide))
                    using (var twoByteNames = twoBytes ? new NativeScratch<char>(names, preferFileBacked: large) : default)
                    using (var rawFileId = hasIds ? new NativeScratch<long>(n, preferFileBacked: large) : default)
                    {
                        using (var set = new BlockSet())
                        {
                            set.Read(fs, rawParent.Ptr, 4L * n);
                            set.Read(fs, rawSize.Ptr, 8L * n);
                            set.Read(fs, rawAlloc.Ptr, 8L * n);
                            set.Read(fs, rawMod.Ptr, 8L * n);
                            set.Read(fs, rawFlags.Ptr, 4L * n);
                            set.Read(fs, rawNameStart.Ptr, 4L * n);
                            set.Read(fs, rawNameLen.Ptr, 2L * n);
                            set.Read(fs, rawFiles.Ptr, 4L * n);
                            set.Read(fs, rawDirs.Ptr, 4L * n);
                            set.Read(fs, rawChildStart.Ptr, 4L * n);
                            set.Read(fs, rawChildCount.Ptr, 4L * n);
                            set.Read(fs, rawChildList.Ptr, 4L * childLen);
                            if (twoBytes) set.Read(fs, twoByteNames.Ptr, 2L * names);
                            else
                            {
                                set.Read(fs, rawNames.Ptr, names);
                                set.Read(fs, rawWide.Ptr, 2L * wide);
                            }
                            if (hasIds) set.Read(fs, rawFileId.Ptr, 8L * n);
                            ReadTrailers(r, fs, magic, t, n);
                            set.UnpackAll();
                            freshlyRead = set.Index;
                        }

                        int dirCount = 0;
                        bool hasJunc = false;
                        NodeFlags* flPtr = rawFlags.Ptr;
                        for (int i = 0; i < n; i++)
                        {
                            NodeFlags f = flPtr[i];
                            if ((f & NodeFlags.Directory) != 0) dirCount++;
                            if ((f & NodeFlags.Junction) != 0) hasJunc = true;
                        }
                        int numChunks = (n + 63) >> 6;
                        int juncWords = hasJunc ? ((n + 31) >> 5) : 0;
                        int childCap = Math.Max(1, childLen);
                        int dirOrderCap = Math.Max(1, dirCount);
                        var layout = new NativeArenaLayout();
                        long offFlags = layout.Reserve<ushort>(n);
                        long offJunc = layout.Reserve<uint>(juncWords);
                        long offDirChunks = layout.Reserve<DirIndex.Chunk>(numChunks);
                        long offParent = layout.Reserve<int>(n);
                        long offNameStart = layout.Reserve<int>(n);
                        long offNameLen = layout.Reserve<byte>(n);
                        long offNames = layout.Reserve<byte>(names);
                        long offWide = twoBytes ? -1 : layout.Reserve<char>(wide);
                        long offChildList = layout.Reserve<int>(childCap);
                        long offDirChildStart = layout.Reserve<int>(dirCount);
                        long offDirChildCount = layout.Reserve<int>(dirCount);
                        long offDirFiles = layout.Reserve<int>(dirCount);
                        long offDirDirs = layout.Reserve<int>(dirCount);
                        long offDirOrder = layout.Reserve<int>(dirOrderCap);
                        long offSize = layout.Reserve<uint>(n);
                        long offAlloc = layout.Reserve<uint>(n);
                        long offDirRecent = layout.Reserve<uint>(dirCount);
                        long offMod = layout.Reserve<long>(n);
                        long offFileIdLo = hasIds ? layout.Reserve<uint>(n) : -1;
                        long offFileIdSeq = hasIds ? layout.Reserve<ushort>(n) : -1;

                        var arena = layout.Allocate(preferFileBacked: true);
                        t._arena = arena;
                        var flagsLo = arena.Slice<ushort>(offFlags, n);
                        var junc = juncWords > 0 ? arena.Slice<uint>(offJunc, juncWords) : null;
                        var dirChunks = arena.Slice<DirIndex.Chunk>(offDirChunks, numChunks);
                        t.Parent = arena.Slice<int>(offParent, n);
                        t.NameStart = arena.Slice<int>(offNameStart, n);
                        var nameLenLo = arena.Slice<byte>(offNameLen, n);
                        var namesBuf = arena.Slice<byte>(offNames, names);
                        t.Names = namesBuf;
                        t.WideNames = twoBytes || wide == 0 ? FileTree.NoWideNames : arena.Slice<char>(offWide, wide);
                        t.ChildList = arena.Slice<int>(offChildList, childCap);
                        var dirChildStart = arena.Slice<int>(offDirChildStart, dirCount);
                        var dirChildCount = arena.Slice<int>(offDirChildCount, dirCount);
                        var dirFiles = arena.Slice<int>(offDirFiles, dirCount);
                        var dirDirs = arena.Slice<int>(offDirDirs, dirCount);
                        var dirOrder = arena.Slice<int>(offDirOrder, dirOrderCap);
                        var sizeLo = arena.Slice<uint>(offSize, n);
                        var allocLo = arena.Slice<uint>(offAlloc, n);
                        var dirRecent = CompactLongs.FromRaw(arena.Slice<uint>(offDirRecent, dirCount), null);
                        t.Modified = arena.Slice<long>(offMod, n);
                        var idLo = hasIds ? arena.Slice<uint>(offFileIdLo, n) : null;
                        var idSeq = hasIds ? arena.Slice<ushort>(offFileIdSeq, n) : null;

                        t.Flags = CompactFlags.FromAndIndex(rawFlags.Ptr, n, flagsLo, junc, dirChunks, out var dirIndex);
                        NativeArray<int>.CopyMemory(rawParent.Ptr, t.Parent.Ptr, 4L * n);
                        NativeArray<long>.CopyMemory(rawMod.Ptr, t.Modified.Ptr, 8L * n);
                        NativeArray<int>.CopyMemory(rawNameStart.Ptr, t.NameStart.Ptr, 4L * n);
                        if (childLen > 0) NativeArray<int>.CopyMemory(rawChildList.Ptr, t.ChildList.Ptr, 4L * childLen);
                        if (!twoBytes)
                        {
                            if (names > 0) NativeArray<byte>.CopyMemory(rawNames.Ptr, t.Names.Ptr, names);
                            if (wide > 0) NativeArray<char>.CopyMemory(rawWide.Ptr, t.WideNames.Ptr, 2L * wide);
                        }
                        int* df = dirFiles.Ptr, dd = dirDirs.Ptr, dcs = dirChildStart.Ptr, dcc = dirChildCount.Ptr;
                        int* rf = rawFiles.Ptr, rd = rawDirs.Ptr, rcs = rawChildStart.Ptr, rcc = rawChildCount.Ptr;
                        for (int i = 0; i < n; i++)
                        {
                            int ds = dirIndex.SlotOf(i);
                            if (ds < 0) continue;
                            df[ds] = rf[i];
                            dd[ds] = rd[i];
                            dcs[ds] = rcs[i];
                            dcc[ds] = rcc[i];
                        }
                        t.Size = CompactLongs.From(rawSize.Ptr, n, sizeLo);
                        t.Alloc = CompactLongs.From(rawAlloc.Ptr, n, allocLo);
                        t.NameLen = CompactLengths.From(rawNameLen.Ptr, n, nameLenLo);
                        if (hasIds) t.FileId = CompactFileIds.From(rawFileId.Ptr, n, idLo, idSeq);
                        t.AttachDirMaps(dirIndex, dirFiles, dirDirs, dirChildStart, dirChildCount, dirRecent);
                        t.SetPreallocatedDirOrder(dirOrder);
                        t.SavedInOlderFormat = true;
                        if (fs.Position < fs.Length) t.Mft = ReadMft(r, t, names, twoBytes);
                        if (twoBytes) FromTwoByteNames(t, twoByteNames.Ptr, names, namesBuf);
                    }
                }
                t.InitAfterLoad(metric, recentDays);
                if (ScanSet.IsSet(t.RequestedPath))
                {
                    // a set: its folders are the entries below the top, each named by its whole path
                    t.Parts = new string[t.ChildCount[t.Root]];
                    for (int k = 0; k < t.Parts.Length; k++) t.Parts[k] = t.GetName(t.ChildList[t.ChildStart[t.Root] + k]);
                    Array.Sort(t.Parts, StringComparer.OrdinalIgnoreCase);   // in the order of the set, as after a scan
                    t.MissingParts = ScanSet.Parts(t.RequestedPath).Where(p => !t.Parts.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
                }
                t.FromCache = true;
                t.TrimWorkingSet();
                freshlyRead.File = file;
                freshlyRead.Target = t.Target;
                if (!legacy) _previous = freshlyRead;
                return t;
            }
        }

        static void ReadTrailers(BinaryReader r, Stream fs, string magic, FileTree t, int n)
        {
            if (r.ReadString() != magic) throw new InvalidDataException("The cached scan is incomplete.");
            if (fs.Position < fs.Length)
            {
                int drives = r.ReadInt32();
                if (drives < 0 || drives > n) throw new InvalidDataException("Invalid drive count.");
                t.DriveSpace = new Dictionary<int, (long, long)>();
                for (int i = 0; i < drives; i++)
                {
                    int node = r.ReadInt32();
                    long total = r.ReadInt64(), free = r.ReadInt64();
                    if (node < 0 || node >= n || free < 0 || total < free) throw new InvalidDataException("Invalid drive capacity.");
                    t.DriveSpace.Add(node, (total, free));
                }
                if (r.ReadString() != magic) throw new InvalidDataException("The cached scan is incomplete.");
            }
            if (fs.Position < fs.Length)
            {
                int count = r.ReadInt32();
                if (count < 0 || count > ScanSet.Parts(t.RequestedPath).Length) throw new InvalidDataException("Invalid drive timing count.");
                t.DriveTimes = new (string, TimeSpan)[count];
                for (int i = 0; i < count; i++)
                {
                    string drive = r.ReadString();
                    long ticks = r.ReadInt64();
                    if (ticks < 0) throw new InvalidDataException("Invalid drive duration.");
                    t.DriveTimes[i] = (drive, TimeSpan.FromTicks(ticks));
                }
                if (r.ReadString() != magic) throw new InvalidDataException("The cached scan is incomplete.");
            }
        }

        public static List<Info> List() => List(removeObsolete: true);

        internal static List<Info> List(bool removeObsolete)
        {
            var list = new List<Info>();
            try
            {
                foreach (var f in new DirectoryInfo(Dir).GetFiles("*.scan"))
                {
                    try
                    {
                        using (var fs = f.OpenRead())
                        {
                            var r = new BinaryReader(fs, Encoding.UTF8);
                            string magic = r.ReadString();
                            if (magic != Magic && magic != LegacyOneByteMagic && magic != TwoByteMagic)
                            {
                                // a saved scan from an earlier version of the format: it cannot be opened, so do not keep it.
                                // One from a newer SpaceTide (a newer copy beside this one) stays for that copy.
                                if (removeObsolete && IsOlderFormat(magic)) { fs.Dispose(); try { f.Delete(); } catch { } }
                                continue;
                            }
                            var info = new Info { File = f.FullName, RootPath = r.ReadString(), Bytes = f.Length };
                            info.RequestedPath = r.ReadString();
                            info.VolumeRoot = r.ReadString();
                            r.ReadString(); info.Method = r.ReadString();
                            info.ScannedAt = DateTime.FromBinary(r.ReadInt64());
                            // the rest of the fixed header, up to the change-journal position (see Save)
                            info.Elapsed = TimeSpan.FromTicks(r.ReadInt64());
                            info.UsedBytes = r.ReadInt64() - r.ReadInt64();                                  // volume total, volume free
                            for (int i = 0; i < 9; i++) r.ReadInt32();                                       // root .. scan threads
                            r.ReadInt64();                                                                   // hard-link duplicate bytes
                            int notes = r.ReadInt32();
                            for (int i = 0; i < notes && i < 1000; i++) r.ReadString();
                            info.JournalId = r.ReadUInt64();
                            info.JournalUsn = r.ReadInt64();
                            list.Add(info);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return list.OrderByDescending(i => i.ScannedAt).ToList();
        }

        static FileInfo[] DriveBaselines()
        {
            try { return new DirectoryInfo(Dir).GetFiles("?_.drive"); }
            catch (IOException) { return Array.Empty<FileInfo>(); }
            catch (UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
        }

        /// <summary>The staging files of saves: one under way, or what a save that never finished left behind.</summary>
        static FileInfo[] Staging()
        {
            try { return new DirectoryInfo(Dir).GetFiles("*.tmp"); }
            catch (IOException) { return Array.Empty<FileInfo>(); }
            catch (UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
        }

        public static long TotalBytes() => List().Sum(i => i.Bytes) + DriveBaselines().Sum(f => f.Length) + Staging().Sum(f => f.Length);

        public static void DeleteAll()
        {
            foreach (var i in List())
                try { File.Delete(i.File); } catch { }
            foreach (var file in DriveBaselines())
                try { file.Delete(); } catch { }
            foreach (var file in Staging())
                try { file.Delete(); } catch { }
        }
    }
}
