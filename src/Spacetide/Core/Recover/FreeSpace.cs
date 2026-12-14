using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// Files found in a drive's free space.  A deleted file whose record is another file's by now has left no name
    /// and no list of its clusters - but its contents may still lie where they lay, in clusters nothing uses.  So
    /// every free cluster is read once, and where a file of a known kind begins on a cluster's first byte, the file
    /// itself is asked how long it is (its parts say so) and is then held against the same check as any rebuilt
    /// file (<see cref="FileChecks"/>).  Only what passes is listed: a file that begins, ends and adds up as its kind
    /// must, or whose check sums come out.  It has no name and no date - those were in the record.
    /// <para>The clusters after a file's first are taken to be the free ones that follow, in order: clusters that
    /// another file uses are skipped, which puts a file together again that was split around a file that is still
    /// there.  A file split around another deleted file does not come out whole that way - so what did not is read
    /// a second time, once the other files are known, with their clusters passed over as well (<see cref="Around"/>).
    /// A file split around data that is no file any more, or with its pieces out of order, is not found.  On an SSD
    /// that erases what is deleted, free space holds zeros and nothing is found.  Reading is all it does.</para>
    /// </summary>
    public sealed class FreeSpace
    {
        public int Count;
        public long[] Cluster = new long[64], Bytes = new long[64];
        public string[] Type = new string[64], What = new string[64];
        /// <summary>What each file says of itself (<see cref="FoundMeta"/>): what to call it beside its number (null:
        /// nothing), and when it was made - a photo taken, a film recorded (UTC file time; 0: not said).</summary>
        public string[] Title = new string[64];
        public long[] Made = new long[64];
        public Proof[] Proof = new Proof[64];
        /// <summary>In how many pieces each file lies: more than one when it was put together around clusters in
        /// use, or around other deleted files.</summary>
        public int[] Pieces = new int[64];
        /// <summary>Clusters read, clusters that are free in all, and how long it took.</summary>
        public long ClustersRead, ClustersFree, Ms;
        /// <summary>Where the time went: how many stretches of free clusters were read (each one read of the drive),
        /// how many beginnings of files were followed up, and how long that took (the first time round, and the second).</summary>
        public long Stretches, Beginnings, BeginningsMs, SecondMs;
        /// <summary>How long the search waited for the drive the first time round: for a stretch to be read before
        /// it could be looked at.  Near <see cref="Ms"/>, the drive is what it goes at; far below, the looking.</summary>
        public long WaitedMs;
        /// <summary>How long it waited for its checkers: for the beginnings in front to be followed up before it could
        /// take in what lay behind them (it runs no more than a few beginnings for each checker ahead of them).</summary>
        public long CheckersWaitedMs;
        /// <summary>How many stretches were asked for at once (0: one after another).</summary>
        public int AtOnce;
        /// <summary>On how many processors at once the beginnings of files were followed up.  (<see cref="BeginningsMs"/>
        /// is their time added up.)</summary>
        public int Checkers;
        /// <summary>How many clusters were read from the drive in all: the free ones, and those in use that were read
        /// along between them.</summary>
        public long ClustersSpanned;
        /// <summary>How many clusters of the drive the search went over in all, those in use between the free ones
        /// counted too: the stretch of the drive's surface that had to pass.</summary>
        public long Surface;
        /// <summary>Stopped before the end of the drive (asked to, or its limit reached).</summary>
        public bool Stopped;
        public long UnreadableClusters;

        readonly int _clusterSize;
        readonly long _first, _end;         // the drive's clusters
        readonly ClusterBits _inUse;
        readonly ClusterRead _read;
        readonly List<long> _bad = new List<long>();   // unreadable physical ranges [start, end), collected in scan order

        // Where each found file lies: its pieces, each a first cluster and how many.  Kept, so that a file is read
        // later exactly as it was found - whatever has been found, or has become of the clusters around it, since.
        int[] _pieceStart = new int[64];
        long[] _pieceLcn = new long[64], _pieceLen = new long[64];
        int _pieces;
        // Nothing in its middle can be another file's without its check noticing: its check sums come out, or
        // parts of it that lie behind its bulk were found exactly where they must be.
        bool[] _sure = new bool[64];
        // Listed, but it stops in the middle of something: sound whose frames end where no file's end is.  More of
        // it may lie elsewhere; it is read again the second time round.
        bool[] _open = new bool[64];
        // Told of each file as it is found (and again when more of it is found): where it begins, how long it is, its type, its pieces.
        Action<long, long, string, int> _tell;

        /// <summary>A stretch of the drive that is read in one go: where it begins, how many clusters it is and how
        /// many of them are free, which of them are in use (read along, never looked at) - and, once read, what
        /// they hold.</summary>
        sealed class Stretch
        {
            public long First;
            public int Span, Free;
            public bool[] Used;
            public bool HasSkipped;
            public List<long> Bad;
            public byte[] Buf;
            public bool Asked;                  // handed to one of the readers ahead
            public Exception Failed;            // what that reader ran into
            // 0 = pending, 1 = reader done without waking, 2 = main thread waiting, 3 = reader finished Set()
            public int DoneState;
            public int[] HitClusters;
            public string[] HitKinds;
            public int HitCount;
            public readonly ManualResetEventSlim Read = new ManualResetEventSlim();
            public long End => First + Span;

            public void AddHit(int clusterOffset, string kind)
            {
                if (HitClusters == null)
                {
                    HitClusters = new int[4];
                    HitKinds = new string[4];
                }
                else if (HitCount == HitClusters.Length)
                {
                    int n = HitCount * 2;
                    Array.Resize(ref HitClusters, n);
                    Array.Resize(ref HitKinds, n);
                }
                HitClusters[HitCount] = clusterOffset;
                HitKinds[HitCount] = kind;
                HitCount++;
            }
        }

        /// <summary>A place where a file may begin, followed up on one of the checkers while the drive is read on.
        /// What it comes to is taken in when everything in front of it has been: in the order it lies on the drive.</summary>
        sealed class Lead
        {
            public long Cluster;
            public string Kind;
            public Free Free;           // made where it was met, with what the stretch held of it
            public bool Whole, Sure;
            public long Length, Reach, Ms;
            public string Type, What;
            public Proof Proof;
            public Exception Failed;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
        }

        /// <summary>A stretch that was gone over, waiting for the leads met in it.</summary>
        sealed class Seen
        {
            public long End;
            public int Span, Free;
            public List<Lead> Leads;
        }

        /// <summary>
        /// Work handed out to several threads, each taking the next piece when it is free - as a BlockingCollection
        /// does, but every piece added wakes one of them only.  A BlockingCollection wakes all that wait when it
        /// holds more than one piece, and they fight over it: the search, which adds a stretch for every stretch it
        /// looks at, took 0.17 s for 10 GB of free space on a made-up drive with four readers, 3.4 s with 32 and 10 s
        /// with 64 (`--bench-free-space`); on the test PC's SSD 5.5 s with four and 24 s with 64.  Handed out so,
        /// 0.19-0.39, 0.36-0.58 and 0.34-0.36 s on the made-up drive, and on that SSD 3.3-3.4 s with 64.
        /// </summary>
        sealed class Handout<T> : IDisposable
        {
            readonly System.Collections.Concurrent.ConcurrentQueue<T> _queue = new System.Collections.Concurrent.ConcurrentQueue<T>();
            readonly Semaphore _asleep = new Semaphore(0, int.MaxValue);
            readonly int _takers;
            readonly int _maxSpinners;
            // Packed state: bits 0..31 = available items (+ completion sentinels),
            //               bits 32..47 = idle threads spinning in user mode,
            //               bits 48..63 = threads asleep on _asleep.
            // Keeping a few idle threads spinning lets fast reads hand off in nanoseconds without
            // hitting Windows' kernel semaphore, while slow reads (SSD/HDD) still wake all takers immediately.
            long _state;
            int _done;

            public Handout(int takers)
            {
                _takers = takers;
                _maxSpinners = Math.Min(takers, 4);
            }

            static long Pack(uint items, int spinners, int sleepers) =>
                (long)items | ((long)spinners << 32) | ((long)sleepers << 48);

            public void Add(T item)
            {
                _queue.Enqueue(item);
                Give();
            }

            void Give()
            {
                while (true)
                {
                    long s = Volatile.Read(ref _state);
                    uint items = (uint)s;
                    int spinners = (int)((s >> 32) & 0xFFFF);
                    int sleepers = (int)((s >> 48) & 0xFFFF);
                    bool wake = (uint)spinners <= items && sleepers > 0;
                    long next = Pack(items + 1, spinners, wake ? sleepers - 1 : sleepers);
                    if (Interlocked.CompareExchange(ref _state, next, s) == s)
                    {
                        if (wake) _asleep.Release();
                        return;
                    }
                }
            }

            /// <summary>No more is added: every taker stops once what there is has been taken.</summary>
            public void CompleteAdding()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                while (true)
                {
                    long s = Volatile.Read(ref _state);
                    uint items = (uint)s;
                    int spinners = (int)((s >> 32) & 0xFFFF);
                    int sleepers = (int)((s >> 48) & 0xFFFF);
                    long next = Pack(items + (uint)_takers, spinners, 0);
                    if (Interlocked.CompareExchange(ref _state, next, s) == s)
                    {
                        if (sleepers > 0) _asleep.Release(sleepers);
                        return;
                    }
                }
            }

            void Take()
            {
                while (true)
                {
                    long s = Volatile.Read(ref _state);
                    uint items = (uint)s;
                    int spinners = (int)((s >> 32) & 0xFFFF);
                    int sleepers = (int)((s >> 48) & 0xFFFF);
                    if (items > 0)
                    {
                        if (Interlocked.CompareExchange(ref _state, Pack(items - 1, spinners, sleepers), s) == s) return;
                        continue;
                    }
                    if (spinners < _maxSpinners)
                    {
                        if (Interlocked.CompareExchange(ref _state, Pack(0, spinners + 1, sleepers), s) != s) continue;
                        // Stay hot briefly so rapid handoffs avoid kernel sleep/wake cycles.
                        for (int k = 0; k < 256; k++)
                        {
                            long cur = Volatile.Read(ref _state);
                            uint curItems = (uint)cur;
                            if (curItems > 0)
                            {
                                int curSpin = (int)((cur >> 32) & 0xFFFF);
                                int curSleep = (int)((cur >> 48) & 0xFFFF);
                                if (Interlocked.CompareExchange(ref _state, Pack(curItems - 1, curSpin - 1, curSleep), cur) == cur) return;
                                continue;
                            }
                            Thread.SpinWait(8);
                        }
                        // Transition atomically from spinner to sleeper (or claim if an item just arrived).
                        while (true)
                        {
                            long cur = Volatile.Read(ref _state);
                            uint curItems = (uint)cur;
                            int curSpin = (int)((cur >> 32) & 0xFFFF);
                            int curSleep = (int)((cur >> 48) & 0xFFFF);
                            if (curItems > 0)
                            {
                                if (Interlocked.CompareExchange(ref _state, Pack(curItems - 1, curSpin - 1, curSleep), cur) == cur) return;
                                continue;
                            }
                            if (Interlocked.CompareExchange(ref _state, Pack(0, curSpin - 1, curSleep + 1), cur) == cur)
                            {
                                _asleep.WaitOne();
                                break;
                            }
                        }
                        continue;
                    }
                    if (Interlocked.CompareExchange(ref _state, Pack(0, spinners, sleepers + 1), s) == s)
                        _asleep.WaitOne();
                }
            }

            /// <summary>The pieces, one after another as this taker gets them, until there are no more.</summary>
            public IEnumerable<T> Taken()
            {
                while (true)
                {
                    Take();
                    if (!_queue.TryDequeue(out T item)) yield break;     // (a count with no piece: no more come)
                    yield return item;
                }
            }

            public void Dispose() => _asleep.Dispose();
        }

        FreeSpace(int clusterSize, long first, long end, ClusterBits inUse, ClusterRead read)
        {
            _clusterSize = clusterSize; _first = first; _end = end; _inUse = inUse; _read = read;
        }

        void Add(long cluster, long bytes, string type, Proof proof, string what, Free from, bool sure)
        {
            if (Count == Cluster.Length)
            {
                int n = Count * 2;
                Array.Resize(ref Cluster, n); Array.Resize(ref Bytes, n); Array.Resize(ref Type, n); Array.Resize(ref What, n); Array.Resize(ref Proof, n);
                Array.Resize(ref Title, n); Array.Resize(ref Made, n);
                Array.Resize(ref Pieces, n); Array.Resize(ref _pieceStart, n); Array.Resize(ref _sure, n); Array.Resize(ref _open, n);
            }
            Cluster[Count] = cluster;
            Set(Count++, bytes, type, proof, what, from, sure);
        }

        /// <summary>What file <paramref name="k"/> is, and where it lies (the pieces <paramref name="from"/> read it in).</summary>
        void Set(int k, long bytes, string type, Proof proof, string what, Free from, bool sure)
        {
            _pieceStart[k] = _pieces;
            Pieces[k] = from.Runs(bytes, ref _pieceLcn, ref _pieceLen, ref _pieces);
            Bytes[k] = bytes; Type[k] = type; Proof[k] = proof; _sure[k] = sure;
            Title[k] = from.Title; Made[k] = from.Made;
            _open[k] = !sure && (type == "mp3" || type == "aac");
            What[k] = Pieces[k] > 1 ? $"{what}; it lay in {Pieces[k]} pieces" : what;
            _tell?.Invoke(Cluster[k], bytes, type, Pieces[k]);
        }

        /// <summary>How long each of the pieces is that file <paramref name="k"/> lies in, in bytes.</summary>
        public long[] PieceBytes(int k)
        {
            var bytes = new long[Pieces[k]];
            long left = Bytes[k];
            for (int p = 0; p < bytes.Length; p++)
            {
                bytes[p] = Math.Min(left, _pieceLen[_pieceStart[k] + p] * _clusterSize);
                left -= bytes[p];
            }
            return bytes;
        }

        /// <summary>The name a found file goes by: it has none of its own.</summary>
        public string NameOf(int k) => $"Found {k + 1:0000}.{Type[k]}";

        /// <summary>
        /// The name a found file is listed and restored under: its number, and what it says of itself - when a photo
        /// was taken and with what, a film recorded, a song's artist and title, a document's title - so that "Found
        /// 0412 - 2024-07-15 18.02.11 iPhone 13.jpg" and "Found 0090 - Nina Simone - Feeling Good.mp3" can be told apart
        /// without opening each one.
        /// </summary>
        public string FileName(int k)
        {
            string date = Made[k] > 0 && (FoundMeta.IsPicture(Type[k]) || FoundMeta.IsFilm(Type[k]))
                ? DateTime.FromFileTimeUtc(Made[k]).ToLocalTime().ToString("yyyy-MM-dd HH.mm.ss") : null;
            string about = date != null && Title[k] != null ? date + " " + Title[k] : date ?? Title[k];
            return about == null ? NameOf(k) : $"Found {k + 1:0000} - {about}.{Type[k]}";
        }

        /// <summary>The contents of found file <paramref name="k"/>, read from the drive: from the clusters it was found in.</summary>
        public Stream Open(int k) => new Laid(this, k);

        // ------------------------------------------------------------------ the free clusters from one on, as a stream

        // First bit with the other value, bounded by the number of clusters the bitmap actually covers.
        static unsafe int RunEnd(byte[] map, int bit, int limit, bool used)
        {
            byte sameByte = used ? (byte)255 : (byte)0;
            ulong sameWord = used ? ulong.MaxValue : 0UL;
            fixed (byte* p = map)
            {
                if ((bit & 7) != 0 && bit < limit)
                {
                    int different = (p[bit >> 3] ^ sameByte) >> (bit & 7);
                    if (different != 0)
                    {
                        while ((different & 1) == 0) { bit++; different >>= 1; }
                        return Math.Min(bit, limit);
                    }
                    bit = (bit | 7) + 1;
                }
                while (bit + 64 <= limit && *(ulong*)(p + (bit >> 3)) == sameWord) bit += 64;
                while (bit < limit)
                {
                    int different = p[bit >> 3] ^ sameByte;
                    if (different != 0)
                    {
                        while ((different & 1) == 0) { bit++; different >>= 1; }
                        return Math.Min(bit, limit);
                    }
                    bit += 8;
                }
            }
            return limit;
        }

        /// <summary>The drive's free clusters from one of them on, one after another - the clusters in use between
        /// them left out.  Its length is all the free space from there to the end of the drive, as far as it has
        /// been looked at; reading past that looks further.</summary>
        sealed class Free : Stream
        {
            readonly FreeSpace _f;
            readonly List<long> _lcn = new List<long>(), _count = new List<long>(), _before = new List<long>();     // runs of free clusters
            readonly byte[] _map = new byte[1 << 13];
            byte[] _buf;                                // (made when it is first needed, as large as what it holds; see Have)
            readonly int _full;                         // how much is read at a time: 256 KB (one Free is made for every place a file may begin: not a megabyte each)
            long _next, _total, _pos, _bufAt = -1;      // _next: the first cluster not looked at yet
            int _bufBytes, _held;                       // _held: the next of the clusters spoken for that is not behind _next
            bool _done;
            readonly bool _around;                      // clusters that are spoken for are passed over too (the second time round)

            /// <summary>How far it was read: the place behind the last byte anyone took.</summary>
            public long Reached { get; private set; }

            /// <summary>What the file found here says of itself (<see cref="FoundMeta"/>), once it was found whole.</summary>
            public string Title;
            public long Made;

            /// <summary>What it is read through, when not the search's own reader: a checker's (each has one of its
            /// own, so that several can read at once).</summary>
            public ClusterRead Reader;

            /// <summary>The stream's first bytes, which were read already: so many clusters that are free and
            /// follow one another from its first.  Most beginnings come to nothing within them, and the drive is
            /// not asked a second time.  (They are kept in memory of their own size: many beginnings wait their turn
            /// with the checkers, and most are a picture of a few dozen KB.)</summary>
            public void Have(byte[] b, int at, int bytes)
            {
                _bufBytes = Math.Min(bytes, _full) / _f._clusterSize * _f._clusterSize;
                _buf = new byte[_bufBytes];
                Buffer.BlockCopy(b, at, _buf, 0, _bufBytes);
                _bufAt = 0;
            }

            /// <summary>Done with: what it read is let go (what it found out of where its clusters lie is kept).</summary>
            public void LetGo()
            {
                _buf = null;
                _bufAt = -1;
                _bufBytes = 0;
            }

            public Free(FreeSpace f, long cluster, bool around = false)
            {
                _f = f;
                _around = around;
                _held = around ? f.HeldBehind(cluster) : 0;
                _next = cluster;
                _full = Math.Max(1, (256 << 10) / f._clusterSize) * f._clusterSize;
            }

            /// <summary>Looks for more free clusters until there are at least <paramref name="clusters"/> in all (or the drive ends).</summary>
            void Reach(long clusters)
            {
                while (!_done && _total < clusters)
                {
                    if (_next >= _f._end) { _done = true; break; }
                    long first = _next & ~7L, got = _f._inUse(first, _map);
                    if (got <= _next - first) { _done = true; break; }
                    long until = Math.Min(first + got, _f._end), c = _next;
                    while (c < until)
                    {
                        int limit = (int)(until - first);
                        c = first + RunEnd(_map, (int)(c - first), limit, true);
                        if (c == until) break;
                        if (_around)
                        {
                            long past = _f.PastHeld(c, ref _held);
                            if (past > c) { c = past; continue; }
                            if (_held < _f._heldFrom.Count) limit = (int)(Math.Min(until, _f._heldFrom[_held]) - first);
                        }
                        long end = first + RunEnd(_map, (int)(c - first), limit, false);
                        int last = _lcn.Count - 1;
                        long length = end - c;
                        if (last >= 0 && _lcn[last] + _count[last] == c) _count[last] += length;
                        else { _lcn.Add(c); _count.Add(length); _before.Add(_total); }
                        _total += length;
                        c = end;
                    }
                    _next = Math.Max(until, c);
                }
            }

            public override long Length
            {
                get
                {
                    // (as far as is known: a reader that goes on finds more, or the end)
                    if (!_done && _total == 0) Reach(1);
                    return _done ? _total * _f._clusterSize : long.MaxValue / 2;
                }
            }

            public override long Position { get => _pos; set => _pos = Math.Max(0, value); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count <= 0) return 0;
                int cs = _f._clusterSize;
                if (_pos < _bufAt || _pos >= _bufAt + _bufBytes)
                {
                    long at = _pos / cs;        // which of the free clusters
                    Reach(at + 1);
                    if (at >= _total) return 0;
                    int lo = 0, hi = _lcn.Count - 1;
                    while (lo < hi)
                    {
                        int mid = (lo + hi + 1) / 2;
                        if (_before[mid] <= at) lo = mid; else hi = mid - 1;
                    }
                    if (_buf == null || _buf.Length < _full) _buf = new byte[_full];
                    int clusters = (int)Math.Min(_buf.Length / cs, _before[lo] + _count[lo] - at);
                    long lcn = _lcn[lo] + (at - _before[lo]);
                    clusters = DeletedFiles.ReadPrefix(Reader ?? _f._read, lcn, clusters, _buf);
                    _bufAt = at * cs;
                    _bufBytes = clusters * cs;
                }
                int n = (int)Math.Min(count, _bufAt + _bufBytes - _pos);
                Buffer.BlockCopy(_buf, (int)(_pos - _bufAt), buffer, offset, n);
                _pos += n;
                if (_pos > Reached) Reached = _pos;
                return n;
            }

            /// <summary>The pieces the first <paramref name="bytes"/> of the stream lie in, added to the lists; how many they are.</summary>
            public int Runs(long bytes, ref long[] lcn, ref long[] len, ref int n)
            {
                long clusters = (bytes + _f._clusterSize - 1) / _f._clusterSize;
                Reach(clusters);
                int added = 0;
                for (int i = 0; i < _lcn.Count && _before[i] < clusters; i++, added++)
                {
                    if (n == lcn.Length)
                    {
                        Array.Resize(ref lcn, n * 2);
                        Array.Resize(ref len, n * 2);
                    }
                    lcn[n] = _lcn[i];
                    len[n++] = Math.Min(_count[i], clusters - _before[i]);
                }
                return added;
            }

            public bool MeetsBad(long bytes)
            {
                if (_f._bad.Count == 0) return false;
                long clusters = (bytes + _f._clusterSize - 1) / _f._clusterSize;
                Reach(clusters);
                for (int i = 0; i < _lcn.Count && _before[i] < clusters; i++)
                    if (_f.HasBad(_lcn[i], Math.Min(_count[i], clusters - _before[i]))) return true;
                return false;
            }

            /// <summary>The cluster of the drive that holds byte <paramref name="at"/> of the stream, or the one after its last.</summary>
            public long ClusterAt(long at)
            {
                long c = at / _f._clusterSize;
                Reach(c + 1);
                if (c >= _total) return _f._end;
                int lo = 0, hi = _lcn.Count - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (_before[mid] <= c) lo = mid; else hi = mid - 1;
                }
                return _lcn[lo] + (c - _before[lo]);
            }

            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _pos + offset : Length + offset;
                return _pos;
            }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>A found file, read from the pieces it was found in.</summary>
        sealed class Laid : Stream
        {
            readonly FreeSpace _f;
            readonly int _first, _n;            // its pieces
            readonly long _length;
            readonly long[] _before;            // the file's clusters in front of each piece
            readonly byte[] _buf;
            long _pos, _bufAt = -1;
            int _bufBytes;

            public Laid(FreeSpace f, int k)
            {
                _f = f;
                _first = f._pieceStart[k];
                _n = f.Pieces[k];
                _length = f.Bytes[k];
                _before = new long[Math.Max(1, _n)];
                for (int i = 1; i < _n; i++) _before[i] = _before[i - 1] + f._pieceLen[_first + i - 1];
                _buf = new byte[Math.Max(1, DeletedFiles.MaxRead / f._clusterSize) * (long)f._clusterSize];      // (a megabyte at a time: a file is restored as fast as the drive reads)
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count <= 0 || _pos >= _length || _n == 0) return 0;
                int cs = _f._clusterSize;
                if (_pos < _bufAt || _pos >= _bufAt + _bufBytes)
                {
                    long at = _pos / cs;        // which of the file's clusters
                    int lo = 0, hi = _n - 1;
                    while (lo < hi)
                    {
                        int mid = (lo + hi + 1) / 2;
                        if (_before[mid] <= at) lo = mid; else hi = mid - 1;
                    }
                    long left = _before[lo] + _f._pieceLen[_first + lo] - at;
                    if (left <= 0) return 0;
                    int clusters = (int)Math.Min(_buf.Length / cs, left);
                    long lcn = _f._pieceLcn[_first + lo] + (at - _before[lo]);
                    clusters = DeletedFiles.ReadPrefix(_f._read, lcn, clusters, _buf);
                    _bufAt = at * cs;
                    _bufBytes = clusters * cs;
                }
                int n = (int)Math.Min(Math.Min(count, _length - _pos), _bufAt + _bufBytes - _pos);
                Buffer.BlockCopy(_buf, (int)(_pos - _bufAt), buffer, offset, n);
                _pos += n;
                return n;
            }

            public override long Length => _length;
            public override long Position { get => _pos; set => _pos = Math.Max(0, value); }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _pos + offset : _length + offset;
                return _pos;
            }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>So many bytes of a stream (from its beginning, or from <c>from</c> on), as a stream that can be sought in.</summary>
        sealed class Slice : Stream
        {
            readonly Stream _s;
            readonly long _length, _from;
            long _pos;

            public Slice(Stream s, long length, long from = 0) { _s = s; _length = length; _from = from; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_pos >= _length) return 0;
                _s.Position = _from + _pos;
                int n = _s.Read(buffer, offset, (int)Math.Min(count, _length - _pos));
                _pos += n;
                return n;
            }

            public override long Length => _length;
            public override long Position { get => _pos; set => _pos = Math.Max(0, value); }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _pos + offset : _length + offset;
                return _pos;
            }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // ------------------------------------------------------------------ the search

        /// <summary>
        /// Reads the free clusters of a drive - <paramref name="first"/> to <paramref name="end"/>, of which
        /// <paramref name="inUse"/> says which are another file's - and lists the files found whole in them.
        /// <paramref name="known"/>: the deleted files the drive's own records still name; a file that begins where
        /// one of them did is theirs, and is not listed twice.  <paramref name="progress"/>: clusters gone through,
        /// of how many, and files found so far.  <paramref name="most"/>: stop after reading so many bytes.
        /// <paramref name="tell"/>: told of each file as it is found - its first cluster, its length, its type, its pieces.
        /// <paramref name="bridgeBytes"/>: how long a run of clusters in use between two free ones is read along with
        /// them rather than passed over (see <see cref="DeletedSearch.Bridge"/>).
        /// </summary>
        /// <param name="ahead">Further readers of the same drive, each able to read while the others do.  With
        /// them the stretches to come are asked for before the one at hand has been looked at, as many at once as
        /// there are readers; what comes back is looked at in the order it lies on the drive, so the search finds
        /// what it finds without them.  Without: one stretch after another through <paramref name="read"/>.</param>
        /// <param name="checkers">On how many threads the beginnings of files are followed up (0: half the processors,
        /// eight at most).</param>
        /// <param name="checkerReads">Readers of the drive for the checkers, each able to read while the others do (one
        /// each, or shared round).  Without: they read through <paramref name="read"/>, one at a time.</param>
        public static FreeSpace Search(int clusterSize, long first, long end, ClusterBits inUse, ClusterRead read, DeletedFiles known, CancellationToken ct,
                                       Action<long, long, int> progress = null, long most = long.MaxValue, Action<long, long, string, int> tell = null, int bridgeBytes = 256 << 10,
                                       ClusterRead[] ahead = null, int checkers = 0, ClusterRead[] checkerReads = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var f = new FreeSpace(clusterSize, first, end, inUse, read) { _tell = tell };
            var theirs = new HashSet<long>();
            if (known != null)
                for (int i = 0; i < known.Count; i++)
                    if (known.RunCount[i] > 0 && (known.Class[i] == Verdict.AllFree || known.Class[i] == Verdict.PartlyReused)) theirs.Add(known.RunLcn[known.RunStart[i]]);

            int chunk = Math.Max(1, DeletedFiles.MaxRead / clusterSize), bridge = Math.Max(1, bridgeBytes / clusterSize);
            int bufLength = chunk * clusterSize;
            byte[] piece = null;
            var map = new byte[1 << 16];
            long skipTo = 0;        // clusters before this one belong to a file already found
            // what began as a file and did not come out whole: its first cluster and how far it was read, and its kind
            var failed = new List<long>();
            var kinds = new List<string>();
            var listed = new List<int>();       // ... and which file it was listed as all the same (-1: none)

            // The stretches of the drive to read, one after another: from a free cluster on, up to a megabyte, and the
            // short runs of clusters in use between free ones are read along with them.  A drive reads on faster than
            // it begins anew - a hard disk moves its head and waits for its platter for every new read, and free space
            // that lies in small holes between files went through at an eighth of its speed.  Of what is read, only
            // the free clusters are looked at.
            long walked = first;                // how far along the drive the stretches have been laid out
            var spare = new Stack<Stretch>();   // (a megabyte each: used again)
            long planC = first, planAt = 0, planUntil = 0;
            bool planDone = false;
            Stretch NextStretch()
            {
                while (!planDone)
                {
                    if (planC >= planUntil)
                    {
                        if (planC >= end) { planDone = true; return null; }
                        ct.ThrowIfCancellationRequested();
                        planAt = planC & ~7L;
                        long got = inUse(planAt, map);
                        if (got <= 0 || planAt + got <= planC) { planDone = true; return null; }
                        planUntil = Math.Min(planAt + got, end);
                    }
                    int start = (int)(planC - planAt), limit = (int)(planUntil - planAt);
                    if ((map[start >> 3] & (1 << (start & 7))) != 0)
                    {
                        walked = planC = planAt + RunEnd(map, start, limit, true);
                        continue;
                    }
                    var s = spare.Count > 0 ? spare.Pop() : new Stretch { Buf = new byte[bufLength], Used = new bool[chunk] };
                    if (s.HasSkipped) Array.Clear(s.Used, 0, s.Span);
                    s.HasSkipped = false;
                    s.Bad?.Clear();
                    limit = Math.Min(limit, start + chunk);
                    int run = RunEnd(map, start, limit, false), n = run - start;
                    while (run < limit)
                    {
                        int next = RunEnd(map, run, limit, true);
                        if (next == limit || next - run > bridge) break;
                        s.HasSkipped = true;
                        for (int k = run; k < next; k++) s.Used[k - start] = true;
                        run = RunEnd(map, next, limit, false);
                        n += run - next;
                    }
                    s.First = planC;
                    s.Span = run - start;
                    s.Free = n;
                    s.Asked = false;
                    s.Failed = null;
                    s.HitCount = 0;
                    s.DoneState = 0;
                    walked = planC = planAt + run;
                    return s;
                }
                return null;
            }

            // A stretch is read through one reader, whose scratch memory is its own (null: made only if it is needed).
            void Fill(Stretch s, ClusterRead from, ref byte[] scratch)
            {
                if (from(s.First, s.Span, s.Buf)) return;
                // Retry only the free runs. Bisect a failed run until intact neighbours are read and the bad
                // cluster is isolated. Its bytes must never be passed to a checker as part of a file.
                if (scratch == null) scratch = new byte[bufLength];
                var buffer = scratch;
                void Retry(int k, int count)
                {
                    ct.ThrowIfCancellationRequested();
                    if (from(s.First + k, count, buffer))
                        Buffer.BlockCopy(buffer, 0, s.Buf, k * clusterSize, count * clusterSize);
                    else if (count > 1)
                    {
                        int half = count / 2;
                        Retry(k, half);
                        Retry(k + half, count - half);
                    }
                    else
                    {
                        s.Used[k] = true;
                        s.HasSkipped = true;
                        if (s.Bad == null) s.Bad = new List<long>();
                        s.Bad.Add(s.First + k);
                        Interlocked.Increment(ref f.UnreadableClusters);
                    }
                }
                for (int k = 0; k < s.Span;)
                {
                    int len = 0;
                    while (k + len < s.Span && !s.Used[k + len]) len++;
                    if (len > 0) Retry(k, len);
                    k += Math.Max(1, len);
                }
            }

            // What a stretch holds is looked at: every free cluster that begins as a file does is a lead, and leads
            // are followed up on the checkers - unpacking a picture or an archive takes longer than reading it, and a
            // drive full of files went at the pace of that.  What they come to is taken in in the order the leads lie
            // on the drive, by the rules the search had when it followed them up one after another: a lead inside a
            // file found in front of it is passed over, and so is a stretch that lies wholly inside one.  So what is
            // found, and what is counted, does not depend on which checker was quicker.
            var pending = new Queue<Seen>();
            int open = 0;                       // leads not taken in yet
            long readAhead = 0, mostAhead = Math.Max(1, (1L << 30) / clusterSize);     // clusters read and not taken in yet, and how many may be
            int checking = checkers > 0 ? checkers : Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
            var leads = new Handout<Lead>(checking);
            bool checkersStarted = false;
            var checkerThreads = new Thread[checking];
            var quit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            void StartCheckers()
            {
                checkersStarted = true;
                for (int i = 0; i < checking; i++)
                {
                    var mine = checkerReads != null && checkerReads.Length > 0 ? checkerReads[i % checkerReads.Length] : null;
                    checkerThreads[i] = new Thread(() =>
                    {
                        var clock = new System.Diagnostics.Stopwatch();
                        foreach (var lead in leads.Taken())
                        {
                            clock.Restart();
                            try
                            {
                                lead.Free.Reader = mine;
                                if (quit.IsCancellationRequested) lead.Failed = new OperationCanceledException();
                                else lead.Whole = f.Follow(lead.Free, lead.Kind, quit.Token, out lead.Length, out lead.Type, out lead.Proof, out lead.What, out lead.Sure, out lead.Reach);
                            }
                            catch (Exception ex) { lead.Failed = ex; }
                            lead.Free.LetGo();
                            lead.Ms = clock.ElapsedMilliseconds;
                            lead.Done.Set();    // (always: the search waits for it)
                        }
                    }) { IsBackground = true, Name = "Free space checker" };
                    checkerThreads[i].Start();
                }
            }
            void RecordBad(Stretch s)
            {
                if (s.Bad == null) return;
                foreach (long c in s.Bad)
                {
                    int n = f._bad.Count;
                    if (n > 0 && f._bad[n - 1] == c) f._bad[n - 1]++;
                    else { f._bad.Add(c); f._bad.Add(c + 1); }
                }
            }
            void Look(Stretch s, Seen seen)
            {
                RecordBad(s);
                int hits = s.HitCount;
                if (hits == 0) return;
                var hitClusters = s.HitClusters;
                var hitKinds = s.HitKinds;
                for (int h = 0; h < hits; h++)
                {
                    int k = hitClusters[h];
                    long cluster = s.First + k;
                    // (skipTo is as far as the files taken in so far reach: files are only added, so what is passed
                    // over here would be passed over in any case; the rest is decided when it is taken in)
                    if (cluster < skipTo) continue;
                    // what follows it in this stretch, as far as the clusters are free, is handed on with it
                    int have = 1;
                    while (k + have < s.Span && !s.Used[k + have]) have++;
                    if (!checkersStarted) StartCheckers();
                    var lead = new Lead { Cluster = cluster, Kind = hitKinds[h], Free = new Free(f, cluster) };
                    lead.Free.Have(s.Buf, k * clusterSize, have * clusterSize);
                    (seen.Leads ?? (seen.Leads = new List<Lead>(4))).Add(lead);
                    open++;
                    leads.Add(lead);
                }
            }

            // The stretches gone over are taken in from the first: each when its leads have been followed up.  With
            // wait, the first one is waited for (and with all, every one).
            long checkersWaited = 0;            // (Stopwatch ticks)
            void TakeIn(bool wait, bool all)
            {
                while (pending.Count > 0 && !f.Stopped)
                {
                    // (stopped: nothing more is taken in, though more may have been read and followed up already -
                    // the search runs up to a gigabyte ahead of what it has taken in)
                    ct.ThrowIfCancellationRequested();
                    var seen = pending.Peek();
                    var seenLeads = seen.Leads;
                    if (seenLeads != null)
                        foreach (var lead in seenLeads)
                            if (!lead.Done.IsSet)
                            {
                                if (!wait) return;
                                long waitFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                                lead.Done.Wait(ct);
                                checkersWaited += System.Diagnostics.Stopwatch.GetTimestamp() - waitFrom;
                            }
                    pending.Dequeue();
                    if (seenLeads != null) open -= seenLeads.Count;
                    readAhead -= seen.Span;
                    wait = all;
                    f.ClustersFree += seen.Free;
                    if (seen.End > skipTo)
                    {
                        f.ClustersRead += seen.Free;
                        f.Stretches++;
                        f.ClustersSpanned += seen.Span;
                        if (seenLeads != null)
                        foreach (var lead in seenLeads)
                        {
                            if (lead.Cluster < skipTo) continue;
                            if (lead.Failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(lead.Failed).Throw();
                            f.Beginnings++;
                            f.BeginningsMs += lead.Ms;
                            bool found = f.Took(lead.Cluster, lead.Whole, lead.Free, lead.Length, lead.Type, lead.Proof, lead.What, lead.Sure, out long after);
                            if (found) skipTo = Math.Max(skipTo, after);
                            if ((!found || f._open[f.Count - 1]) && kinds.Count < MostFailed)
                            {
                                failed.Add(lead.Cluster);
                                failed.Add(lead.Reach);
                                kinds.Add(lead.Kind);
                                listed.Add(found ? f.Count - 1 : -1);
                            }
                        }
                        if (f.ClustersRead * clusterSize >= most) f.Stopped = true;
                    }
                    f.Surface = seen.End - first;
                    progress?.Invoke(seen.End - first, end - first, f.Count);
                }
            }

            try
            {
                // Readers ahead: each takes the next stretch that has been asked for and reads it, so that as many
                // reads are under way at once as there are readers.  A hard disk asked for several holes at once
                // fetches them in the order that suits its platter instead of waiting for each in turn; an SSD
                // answers them together.  (Measured: docs/how-it-works.md.)
                int atOnce = f.AtOnce = ahead == null ? 0 : ahead.Length;
                f.Checkers = checking;
                var asked = atOnce > 0 ? new Handout<Stretch>(atOnce) : null;
                var readers = new Thread[atOnce];
                try
                {
                    for (int i = 0; i < atOnce; i++)
                    {
                        var reader = ahead[i];
                        byte[] scratch = null;
                        readers[i] = new Thread(() =>
                        {
                            foreach (var s in asked.Taken())
                            {
                                try
                                {
                                    if (quit.IsCancellationRequested) s.Failed = new OperationCanceledException();
                                    else
                                    {
                                        Fill(s, reader, ref scratch);
                                        // Scan cluster headers right here while s.Buf is still hot in this core's cache.
                                        ScanStretch(s, clusterSize, theirs);
                                    }
                                }
                                catch (Exception ex) { s.Failed = ex; }
                                if (Interlocked.Exchange(ref s.DoneState, 1) == 2)
                                {
                                    s.Read.Set();
                                    Volatile.Write(ref s.DoneState, 3);
                                }
                            }
                        }) { IsBackground = true, Name = "Free space reader" };
                        readers[i].Start();
                    }

                    var under = new Queue<Stretch>();       // laid out and not yet looked at: the one at hand, and those asked for ahead
                    long waited = 0;                        // (Stopwatch ticks)
                    var pause = WorkPause.Current;          // (looked up once: a stretch is often only a few clusters)
                    for (bool more = true; !f.Stopped;)
                    {
                        pause?.Wait(ct);        // (what the readers were asked ahead still comes in)
                        while (more && under.Count <= atOnce)
                        {
                            var next = NextStretch();
                            if (next == null) { more = false; break; }
                            // (what lies inside a file already found is not read - and will not be: files are only added)
                            if (atOnce > 0 && next.End > skipTo)
                            {
                                next.Asked = true;
                                asked.Add(next);
                            }
                            under.Enqueue(next);
                        }
                        if (under.Count == 0) break;
                        var s = under.Dequeue();
                        if (s.End > skipTo)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!s.Asked)
                            {
                                long waitFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                                Fill(s, read, ref piece);
                                waited += System.Diagnostics.Stopwatch.GetTimestamp() - waitFrom;
                                ScanStretch(s, clusterSize, theirs);
                            }
                            else
                            {
                                if (Volatile.Read(ref s.DoneState) != 1)
                                {
                                    long waitFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                                    if (Interlocked.CompareExchange(ref s.DoneState, 2, 0) == 0)
                                    {
                                        s.Read.Wait(ct);
                                        while (Volatile.Read(ref s.DoneState) != 3) Thread.SpinWait(1);
                                        s.Read.Reset();
                                    }
                                    waited += System.Diagnostics.Stopwatch.GetTimestamp() - waitFrom;
                                }
                                if (s.Failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(s.Failed).Throw();
                            }
                            if (pending.Count == 0 && s.HitCount == 0)
                            {
                                RecordBad(s);
                                f.ClustersFree += s.Free;
                                f.ClustersRead += s.Free;
                                f.Stretches++;
                                f.ClustersSpanned += s.Span;
                                if (f.ClustersRead * clusterSize >= most) f.Stopped = true;
                                f.Surface = s.End - first;
                                progress?.Invoke(s.End - first, end - first, f.Count);
                                spare.Push(s);
                                continue;
                            }
                            var seen = new Seen { End = s.End, Span = s.Span, Free = s.Free };
                            Look(s, seen);
                            pending.Enqueue(seen);
                            readAhead += seen.Span;
                        }
                        else if (pending.Count == 0)
                        {
                            f.ClustersFree += s.Free;
                            f.Surface = s.End - first;
                            progress?.Invoke(s.End - first, end - first, f.Count);
                            int stDone = Volatile.Read(ref s.DoneState);
                            if (!s.Asked || stDone == 1 || stDone == 3) spare.Push(s);
                            continue;
                        }
                        else
                        {
                            var seen = new Seen { End = s.End, Span = s.Span, Free = s.Free };
                            pending.Enqueue(seen);
                            readAhead += seen.Span;
                        }
                        // How far the search runs ahead of what it has taken in: LeadsAhead leads for every checker, and
                        // a gigabyte read.  Whatever lies inside a file in front is read and followed up for nothing - a
                        // film, an archive - so not further; but one slow follow-up must not hold the others up either.
                        TakeIn(open > LeadsAhead * checking || readAhead > mostAhead, false);
                        int doneState = Volatile.Read(ref s.DoneState);
                        if (!s.Asked || doneState == 1 || doneState == 3) spare.Push(s);       // (one a reader still has is left to it)
                    }
                    f.WaitedMs = waited * 1000 / System.Diagnostics.Stopwatch.Frequency;
                    TakeIn(true, true);
                    f.CheckersWaitedMs = checkersWaited * 1000 / System.Diagnostics.Stopwatch.Frequency;
                    if (!f.Stopped) f.Surface = walked - first;
                }
                finally
                {
                    // the readers and the checkers are done before the search is: nothing reads the drive behind its back
                    quit.Cancel();
                    asked?.CompleteAdding();
                    if (checkersStarted) leads.CompleteAdding();
                    foreach (var t in readers) t?.Join();
                    if (checkersStarted) foreach (var t in checkerThreads) t?.Join();
                    asked?.Dispose();
                    leads.Dispose();
                    quit.Dispose();
                }
                long second = sw.ElapsedMilliseconds;
                if (!f.Stopped) f.Around(failed, kinds, listed, known, ct, () => progress?.Invoke(end - first, end - first, f.Count));
                f.SecondMs = sw.ElapsedMilliseconds - second;
                if (walked < end) f.Stopped = true; // the allocation map ended early
            }
            catch (OperationCanceledException) { f.Stopped = true; }
            f.InOrder();
            f.Ms = sw.ElapsedMilliseconds;
            return f;
        }

        /// <summary>
        /// How many beginnings of files the search keeps under way for each checker before it waits for the first of
        /// them.  With 4 the search of the test PC's SSD waited 1.6 of its 3.4 s for its checkers, which had 3.3 s of
        /// work between eight of them: where a follow-up is slow - a film or an archive read a long way - the
        /// beginnings behind it, quickly done, held the search up too.  With 32: 2.8 and 2.9 s where it took 3.5 and
        /// 3.4, waiting 1.0 and 1.1 s for the checkers, the same files found.  (Each waits with no more of the drive
        /// than it was met with, and lets go of what it read once followed up.)
        /// </summary>
        const int LeadsAhead = 32;

        /// <summary>No more beginnings that did not come out whole are kept than this (16 bytes and a word each).</summary>
        const int MostFailed = 4 << 20;

        // ------------------------------------------------------------------ the second time round

        // The clusters that are spoken for - the pieces of the files found (those nothing else can lie inside of),
        // and of the deleted files the index still names - in order, none overlapping.
        readonly List<long> _heldFrom = new List<long>(), _heldTo = new List<long>();

        /// <summary>The first cluster from <paramref name="c"/> on that is not spoken for (<paramref name="c"/> itself
        /// when it is not).  <paramref name="hint"/>: where the caller, who asks for ever later clusters, got to.</summary>
        long PastHeld(long c, ref int hint)
        {
            while (hint < _heldTo.Count && _heldTo[hint] <= c) hint++;
            return hint < _heldFrom.Count && _heldFrom[hint] <= c ? _heldTo[hint] : c;
        }

        /// <summary>The first stretch spoken for that ends behind <paramref name="cluster"/>.</summary>
        int HeldBehind(long cluster)
        {
            int lo = 0, hi = _heldFrom.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_heldTo[mid] <= cluster) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        void Hold(long from, long to)
        {
            int at = HeldBehind(from - 1), i = at;
            for (; i < _heldFrom.Count && _heldFrom[i] <= to; i++)
            {
                from = Math.Min(from, _heldFrom[i]);
                to = Math.Max(to, _heldTo[i]);
            }
            _heldFrom.RemoveRange(at, i - at);
            _heldTo.RemoveRange(at, i - at);
            _heldFrom.Insert(at, from);
            _heldTo.Insert(at, to);
        }

        /// <summary>Lists the clusters spoken for: by the files found from <paramref name="first"/> to before
        /// <paramref name="end"/> (not those still to be read again), and - with <paramref name="known"/> - by the
        /// deleted files the index still names.</summary>
        void HoldAll(int first, int end, DeletedFiles known)
        {
            var from = new List<long>();
            var to = new List<long>();
            for (int k = first; k < end; k++)
                if (!_open[k] && !FileMeetsBad(k))
                    for (int p = _pieceStart[k]; p < _pieceStart[k] + Pieces[k]; p++) { from.Add(_pieceLcn[p]); to.Add(_pieceLcn[p] + _pieceLen[p]); }
            if (known != null)
                for (int i = 0; i < known.Count; i++)
                    if (known.Class[i] == Verdict.AllFree || known.Class[i] == Verdict.PartlyReused)
                        for (int r = known.RunStart[i]; r < known.RunStart[i] + known.RunCount[i]; r++) { from.Add(known.RunLcn[r]); to.Add(known.RunLcn[r] + known.RunLen[r]); }
            var a = from.ToArray();
            var b = to.ToArray();
            Array.Sort(a, b);
            _heldFrom.Clear();
            _heldTo.Clear();
            for (int i = 0; i < a.Length; i++)
            {
                int last = _heldFrom.Count - 1;
                if (last >= 0 && a[i] <= _heldTo[last]) _heldTo[last] = Math.Max(_heldTo[last], b[i]);
                else { _heldFrom.Add(a[i]); _heldTo.Add(b[i]); }
            }
        }

        /// <summary>
        /// The second time round.  A file that lay in pieces around another deleted file did not come out whole the
        /// first time: where its first piece ends, the other file's clusters follow.  Now that the other files are
        /// known - found the first time, or still named by the index - each beginning that came to nothing is read
        /// again with their clusters passed over, as clusters in use are.  What then adds up where it did not before
        /// is the file: its parts are found exactly where they must be only when the right clusters were passed over.
        /// (Not so a JPEG stored in several passes, whose data is not unpacked here: behind its first piece any
        /// other picture's end would do.  It is listed only when it could be unpacked.)
        /// <para>And sound kept as WAV, or a picture as WebP or HEIC, says its length in front and has nothing
        /// behind its bulk: it was listed the first time whatever lay in its middle.  Where another file was found
        /// beginning inside it, it lay around that file, and is read again with that file passed over.  (Only a
        /// file that was found counts for that: what the index says of a deleted file's clusters may be long out of
        /// date, and these kinds cannot tell.  And only these kinds: a film or a camera's raw file is as unsure of
        /// its middle, but keeps whole pictures of its own in it - passing one of those over would spoil a file
        /// that lay in one piece.)</para>
        /// </summary>
        void Around(List<long> failed, List<string> kinds, List<int> listed, DeletedFiles known, CancellationToken ct, Action found)
        {
            // (from the last to the first: one that lies inside another is put right before the outer one is read around it)
            for (int n = Count, k = n - 1; k >= 0; k--)
            {
                if (_sure[k] || (Type[k] != "wav" && Type[k] != "webp" && Type[k] != "heic" && Type[k] != "avif")) continue;
                long behind = _pieceLcn[_pieceStart[k] + Pieces[k] - 1] + _pieceLen[_pieceStart[k] + Pieces[k] - 1];
                int inside = k + 1;
                while (inside < n && Cluster[inside] < behind) inside++;
                if (inside == k + 1) continue;
                HoldAll(k + 1, inside, null);
                if (_heldFrom.Count == 0) continue;
                ct.ThrowIfCancellationRequested();
                if (Read(Cluster[k], KindOf(Type[k]), ct, true, out var free, out long length, out string type, out var proof, out string what, out bool sure, out _))
                    Set(k, length, type, proof, what, free, sure);
            }

            if (kinds.Count == 0) return;
            HoldAll(0, Count, known);
            // The first round: every beginning in whose reach something spoken for begins.  Each further round: those
            // in whose reach a file begins that the round before put together.
            List<long> fresh = null;
            for (int round = 0; round < 4 && _heldFrom.Count > 0; round++)
            {
                var now = new List<long>();
                for (int i = 0; i < kinds.Count; i++)
                {
                    if (kinds[i] == null) continue;
                    long cluster = failed[2 * i], reach = failed[2 * i + 1];
                    int h = HeldBehind(cluster);
                    if (h < _heldFrom.Count && _heldFrom[h] <= cluster) { kinds[i] = null; continue; }     // it lies inside a file that is found: part of that one
                    if (fresh == null)
                    {
                        if (h >= _heldFrom.Count || _heldFrom[h] > reach) continue;
                    }
                    else
                    {
                        int lo = 0, hi = fresh.Count;
                        while (lo < hi)
                        {
                            int mid = (lo + hi) / 2;
                            if (fresh[mid] <= cluster) lo = mid + 1; else hi = mid;
                        }
                        if (lo >= fresh.Count || fresh[lo] > reach) continue;
                    }
                    ct.ThrowIfCancellationRequested();
                    if (Read(cluster, kinds[i], ct, true, out var free, out long length, out string type, out var proof, out string what, out bool sure, out long reached) &&
                        (sure || kinds[i] != "jpeg") && (listed[i] < 0 || length > Bytes[listed[i]]))
                    {
                        // (what was listed as far as it went is the same file: now more of it, or all)
                        int k = listed[i] >= 0 ? listed[i] : Count;
                        if (listed[i] >= 0) Set(k, length, type, proof, what, free, sure);
                        else Add(cluster, length, type, proof, what, free, sure);
                        kinds[i] = null;
                        for (int p = _pieceStart[k]; p < _pieceStart[k] + Pieces[k]; p++)
                        {
                            Hold(_pieceLcn[p], _pieceLcn[p] + _pieceLen[p]);
                            now.Add(_pieceLcn[p]);
                        }
                        found?.Invoke();
                    }
                    else failed[2 * i + 1] = Math.Max(reach, reached);
                }
                if (now.Count == 0) break;
                now.Sort();
                fresh = now;
            }
        }

        /// <summary>The kind a file of this type was looked for as (see <see cref="Begins"/>).</summary>
        static string KindOf(string type) =>
            type == "wav" || type == "avi" || type == "webp" ? "riff" : type == "jpg" ? "jpeg" : type == "gz" ? "gzip" : type == "mp3" || type == "aac" ? "frames" :
            type == "webm" ? "mkv" : type == "opus" ? "ogg" : type == "docx" || type == "xlsx" || type == "pptx" || type == "apk" || type == "jar" || type == "epub" ? "zip" :
            type == "mp4" || type == "mov" || type == "m4a" || type == "heic" || type == "avif" || type == "3gp" || type == "cr3" ? "bmff" :
            type == "tif" || type == "cr2" || type == "dng" || type == "nef" || type == "arw" ? "tiff" : type == "wmv" || type == "wma" ? "asf" : type;

        bool HasBad(long first, long count)
        {
            int lo = 0, hi = _bad.Count / 2;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_bad[2 * mid + 1] <= first) lo = mid + 1; else hi = mid;
            }
            return 2 * lo < _bad.Count && _bad[2 * lo] < first + count;
        }

        bool FileMeetsBad(int k)
        {
            if (_bad.Count == 0) return false;
            for (int p = _pieceStart[k]; p < _pieceStart[k] + Pieces[k]; p++)
                if (HasBad(_pieceLcn[p], _pieceLen[p])) return true;
            return false;
        }

        /// <summary>The files in drive order. A later read can reveal an error inside a file checked by structure.</summary>
        void InOrder()
        {
            bool sorted = true;
            for (int k = 1; k < Count && sorted; k++) sorted = Cluster[k - 1] <= Cluster[k];
            if (sorted && _bad.Count == 0) return;
            var keys = new long[Count];
            var order = new int[Count];
            int kept = 0;
            for (int k = 0; k < Count; k++)
                if (!FileMeetsBad(k)) { keys[kept] = Cluster[k]; order[kept++] = k; }
            if (sorted && kept == Count) return;
            Count = kept;
            if (!sorted) Array.Sort(keys, order, 0, Count);
            T[] By<T>(T[] old)
            {
                var now = new T[old.Length];
                for (int k = 0; k < Count; k++) now[k] = old[order[k]];
                return now;
            }
            Cluster = By(Cluster); Bytes = By(Bytes); Type = By(Type); What = By(What); Proof = By(Proof); Pieces = By(Pieces); _pieceStart = By(_pieceStart); _sure = By(_sure); _open = By(_open);
            Title = By(Title); Made = By(Made);
        }

        /// <summary>Scans every free cluster of a stretch with one array pin, skipping erased/zeroed clusters in one load.</summary>
        static unsafe void ScanStretch(Stretch s, int clusterSize, HashSet<long> theirs)
        {
            s.HitCount = 0;
            int span = s.Span;
            if (span <= 0 || clusterSize < 64) return;
            bool hasSkipped = s.HasSkipped;
            bool[] used = s.Used;
            bool checkTheirs = theirs.Count > 0;
            long first = s.First;
            fixed (byte* bufPtr = s.Buf)
            {
                byte* p = bufPtr;
                if (!hasSkipped)
                {
                    for (int k = 0; k < span; k++, p += clusterSize)
                    {
                        if (*(ulong*)p == 0) continue;
                        string kind = BeginsPtr(p);
                        if (kind == null) continue;
                        if (checkTheirs && theirs.Contains(first + k)) continue;
                        if (kind == "frames" && k > 0 && RunsOn(s.Buf, k * clusterSize)) continue;
                        s.AddHit(k, kind);
                    }
                }
                else
                {
                    for (int k = 0; k < span; k++, p += clusterSize)
                    {
                        if (used[k] || *(ulong*)p == 0) continue;
                        string kind = BeginsPtr(p);
                        if (kind == null) continue;
                        if (checkTheirs && theirs.Contains(first + k)) continue;
                        if (kind == "frames" && k > 0 && !used[k - 1] && RunsOn(s.Buf, k * clusterSize)) continue;
                        s.AddHit(k, kind);
                    }
                }
            }
        }

        /// <summary>The kind of file that may begin with these bytes (at least 64 bytes available, first 8 non-zero); null: none looked for.</summary>
        static unsafe string BeginsPtr(byte* p)
        {
            switch (p[0])
            {
                case 0x00:
                    return p[4] == 'f' && p[5] == 't' && p[6] == 'y' && p[7] == 'p' && p[1] == 0 && p[2] == 0 && p[3] >= 8 ? "bmff" : null;
                case 0xFF:
                {
                    byte b1 = p[1], b2 = p[2];
                    return b1 == 0xD8 && b2 == 0xFF ? "jpeg"
                         : (b1 & 0xE0) == 0xE0 && (b1 & 0x18) != 0x08 && (b1 & 0x06) != 0 && (b2 & 0xF0) != 0xF0 && (b2 & 0xF0) != 0 && (b2 & 0x0C) != 0x0C ? "frames"
                         : (b1 & 0xF6) == 0xF0 && ((b2 >> 2) & 15) < 13 ? "frames" : null;
                }
                case 0x89:
                    return p[1] == 'P' && p[2] == 'N' && p[3] == 'G' && p[4] == 13 && p[5] == 10 && p[6] == 26 && p[7] == 10 ? "png" : null;
                case (byte)'G':
                    return p[1] == 'I' && p[2] == 'F' && p[3] == '8' && (p[4] == '7' || p[4] == '9') && p[5] == 'a' ? "gif" : null;
                case (byte)'P':
                    return p[1] == 'K' && ((p[2] == 3 && p[3] == 4) || (p[2] == 5 && p[3] == 6 && *(ulong*)(p + 4) == 0 && *(ulong*)(p + 12) == 0)) ? "zip" : null;
                case (byte)'%':
                    return p[1] == 'P' && p[2] == 'D' && p[3] == 'F' && p[4] == '-' ? "pdf" : null;
                case (byte)'R':
                    return p[1] == 'I' && p[2] == 'F' && p[3] == 'F' ? "riff" : null;
                case (byte)'f':
                    return p[1] == 'L' && p[2] == 'a' && p[3] == 'C' ? "flac" : null;
                case (byte)'O':
                    return p[1] == 'g' && p[2] == 'g' && p[3] == 'S' && p[4] == 0 && (p[5] & 2) != 0 ? "ogg" : null;
                case (byte)'I':
                    return p[1] == 'D' && p[2] == '3' && p[3] >= 2 && p[3] <= 4 ? "frames" : p[1] == 'I' && p[2] == 0x2A && p[3] == 0 ? "tiff" : null;
                case (byte)'M':
                    return p[1] == 'M' && p[2] == 0 && p[3] == 0x2A ? "tiff" : null;
                case 0x30:
                    return p[1] == 0x26 && p[2] == 0xB2 && p[3] == 0x75 && p[4] == 0x8E && p[5] == 0x66 && p[6] == 0xCF && p[7] == 0x11 ? "asf" : null;
                case 0x1A:
                    return p[1] == 0x45 && p[2] == 0xDF && p[3] == 0xA3 ? "mkv" : null;
                case 0x37:
                    return p[1] == 0x7A && p[2] == 0xBC && p[3] == 0xAF && p[4] == 0x27 && p[5] == 0x1C ? "7z" : null;
                case 0x1F:
                    return p[1] == 0x8B && p[2] == 8 ? "gzip" : null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Whether the sound that begins at <paramref name="at"/> - on a cluster's first byte - runs on from the
        /// cluster before it: frames of the same make there that follow one another exactly up to that byte.  Then
        /// it is the middle of a longer piece of sound, where a frame happens to begin with the cluster, and no
        /// file's beginning.  (Frames are a few hundred bytes long: about one cluster in a few hundred begins so.)
        /// </summary>
        static bool RunsOn(byte[] b, int at)
        {
            var h = new byte[6];
            Array.Copy(b, at, h, 0, 6);
            bool aac = (h[1] & 0xF6) == 0xF0;
            if ((aac ? AacFrame(h, out int key) : MpegFrame(h, out key)) <= 0) return false;      // (it begins with a tag: a file's beginning)
            for (int from = Math.Max(0, at - 3000); from < at - 12; from++)
            {
                if (b[from] != 0xFF) continue;
                int p = from, frames = 0;
                while (p + 6 <= at)
                {
                    Array.Copy(b, p, h, 0, 6);
                    int size = aac ? AacFrame(h, out int k) : MpegFrame(h, out k);
                    if (size <= 0 || k != key) break;
                    p += size;
                    frames++;
                }
                if (p == at && frames >= 2) return true;
            }
            return false;
        }

        /// <summary>The most a file of each kind is taken to be: a file that says it is longer is not believed.</summary>
        static long Most(string kind) =>
            kind == "jpeg" || kind == "gif" ? 256L << 20 : kind == "png" || kind == "pdf" || kind == "frames" ? 1L << 30 : kind == "flac" || kind == "ogg" || kind == "riff" || kind == "tiff" ? 4L << 30 : 64L << 30;

        /// <summary>
        /// Whether a whole file of this kind begins at <paramref name="cluster"/>, and lists it when one does.
        /// <paramref name="after"/>: the first cluster behind it, when nothing inside it need be looked at
        /// (else <paramref name="cluster"/>).  <paramref name="reach"/>: the last cluster that was read for it.
        /// </summary>
        bool Try(long cluster, string kind, CancellationToken ct, bool around, out long after, out long reach, byte[] have = null, int haveAt = 0, int haveBytes = 0)
        {
            bool whole = Read(cluster, kind, ct, around, out var free, out long length, out string type, out var proof, out string what, out bool sure, out reach, have, haveAt, haveBytes);
            return Took(cluster, whole, free, length, type, proof, what, sure, out after);
        }

        /// <summary>What was read at <paramref name="cluster"/>, taken in: listed when it came out whole.
        /// <paramref name="after"/> as for <see cref="Try"/>.</summary>
        bool Took(long cluster, bool whole, Free free, long length, string type, Proof proof, string what, bool sure, out long after)
        {
            after = cluster;
            if (!whole || free.MeetsBad(length)) return false;
            Add(cluster, length, type, proof, what, free, sure);
            // (sound that stops in the middle of something: the cluster it stops in is looked at again - another file may begin there)
            if (sure) after = free.ClusterAt(length - 1) + 1;
            else if (_open[Count - 1]) after = free.ClusterAt(length - 1);
            return true;
        }

        /// <summary>
        /// Reads what begins at <paramref name="cluster"/> as a file of this kind: its own parts say how long it is,
        /// and what they add up to must pass its kind's check.  <paramref name="around"/>: with the clusters that
        /// are spoken for passed over.  <paramref name="sure"/>: nothing in its middle can be another file's
        /// without that having been noticed.
        /// </summary>
        bool Read(long cluster, string kind, CancellationToken ct, bool around, out Free free, out long length, out string type, out Proof proof, out string what, out bool sure, out long reach,
                  byte[] have = null, int haveAt = 0, int haveBytes = 0)
        {
            free = new Free(this, cluster, around);
            if (have != null) free.Have(have, haveAt, haveBytes);
            return Follow(free, kind, ct, out length, out type, out proof, out what, out sure, out reach) && !free.MeetsBad(length);
        }

        /// <summary>The reading and the judging of <see cref="Read"/>, from the free clusters at hand on.  It changes
        /// nothing of the search's own: on the first time round several of these run at once (but for
        /// <paramref name="free"/>, which is the caller's).</summary>
        bool Follow(Free free, string kind, CancellationToken ct, out long length, out string type, out Proof proof, out string what, out bool sure, out long reach)
        {
            length = 0; type = kind; proof = Recover.Proof.NotRead; what = null; sure = false;
            bool whole = false;
            try
            {
                length = Ends.Of(kind, new Slice(free, Math.Min(Most(kind), free.Length)), _clusterSize, out type, out bool held, out long blocks);
                if (length > 0 && free.ClusterAt(length - 1) == _end) length = 0;
                if (length > 0 && kind == "jpeg" && held)
                {
                    // (a JPEG of one pass: finding its end was unpacking every block of it up to its end mark, which is
                    // all its check does - done twice, that was most of the time a drive full of pictures took)
                    whole = true;
                    proof = Recover.Proof.Structure;
                    what = $"JPEG picture: every part in place, and all {blocks:N0} {Unpacked}";
                    sure = true;
                }
                else if (length > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = Check("found." + type, new Slice(free, length), out what, out _);
                    whole = result == Result.Structure || result == Result.EveryByte;
                    proof = result == Result.EveryByte ? Recover.Proof.EveryByte : Recover.Proof.Structure;
                    sure = result == Result.EveryByte || held;
                }
            }
            catch (IOException) { }
            catch (Malformed) { }
            reach = free.ClusterAt(Math.Max(0, free.Reached - 1));
            // What it says of itself, read here - on the thread that found it, from what is mostly in hand already - and
            // after how far it was read is noted: reading for this changes nothing of the search.
            if (whole)
            {
                FoundMeta.Of(new Slice(free, length), type, out string title, out long made);
                free.Title = title;
                free.Made = made;
            }
            return whole;
        }

        // ------------------------------------------------------------------ how long a file is, by its own parts

        internal static class Ends
        {
            /// <summary>The length of the file of this kind that begins the stream, by what its parts say; 0 when
            /// they do not add up to a file.  <paramref name="type"/>: the type its name would have had.
            /// <paramref name="held"/>: its end is held in place - every part was gone through, or a part behind its
            /// bulk was found exactly where it must be; false for a file that says its length in front and has
            /// nothing behind its bulk to bear that out.</summary>
            public static long Of(string kind, Stream s, int cluster, out string type, out bool held, out long blocks)
            {
                type = kind;
                held = true;
                blocks = 0;     // (of a JPEG: how many blocks of picture were unpacked on the way to its end)
                try
                {
                    switch (kind)
                    {
                        case "png": return Png(s);
                        case "jpeg": type = "jpg"; return Jpeg(s, out held, out blocks);
                        case "gif": return Gif(s);
                        case "bmff": return Boxes(s, out type, out held);
                        case "riff": return Riff(s, out type, out held);
                        case "tiff": return Tiff(s, out type, out held);
                        case "asf": return Asf(s, out type, out held);
                        case "zip": return Zip(s, out type);
                        case "pdf": return Pdf(s, cluster);
                        case "7z": return SevenZip(s);
                        case "gzip": type = "gz"; return Gzip(s);
                        case "flac": return Flac(s);
                        case "ogg": return Ogg(s, out type);
                        case "mkv": return Matroska(s, out type);
                        case "frames": return Frames(s, out type, out held);
                    }
                }
                catch (EndOfStreamException) { }
                catch (Malformed) { }
                return 0;
            }

            /// <summary>The <paramref name="n"/> bytes at <paramref name="at"/>, when there are so many: the free space
            /// may end where a file does, and looking past a file's end for "more of it" must not count against it.</summary>
            static bool Have(Reader r, long at, byte[] into, int n)
            {
                try
                {
                    r.Seek(at);
                    r.Take(into, 0, n);
                    return true;
                }
                catch (EndOfStreamException) { return false; }
            }

            static long Png(Stream s)
            {
                var r = new Reader(s, 8);
                var b = new byte[8];
                while (true)
                {
                    r.Take(b, 0, 8);
                    for (int i = 4; i < 8; i++)
                        if (!((b[i] >= 'A' && b[i] <= 'Z') || (b[i] >= 'a' && b[i] <= 'z'))) return 0;
                    r.Skip((long)BE32(b, 0) + 4);
                    if (b[4] == 'I' && b[5] == 'E' && b[6] == 'N' && b[7] == 'D') return r.Position;
                }
            }

            /// <summary>JPEG: to its end mark - and on through every further picture that begins right behind it (a
            /// phone keeps a second, smaller picture there that says how bright each part is; a camera with two
            /// lenses, the other view).</summary>
            static long Jpeg(Stream s, out bool unpacked, out long blocks)
            {
                long end = 0;
                blocks = 0;
                var b = new byte[3];
                unpacked = true;        // (a picture stored in several passes is not unpacked: its data is passed over to the next mark)
                while (true)
                {
                    long length = 0;
                    try
                    {
                        var j = new JpegScan(new Slice(s, s.Length - end, end));
                        bool whole = true;
                        while (whole && j.Header())
                        {
                            if (j.Units == 0) { j.Skip(); unpacked = false; }
                            else whole = j.Whole() == j.Units;
                        }
                        if (whole && j.Frame)
                        {
                            length = j.Position;
                            blocks += j.Blocks;
                        }
                    }
                    catch (EndOfStreamException) { }
                    catch (Malformed) { }
                    if (length == 0) return end;
                    end += length;
                    s.Position = end;
                    if (ReadUpTo(s, b, 3) < 3 || b[0] != 0xFF || b[1] != 0xD8 || b[2] != 0xFF) return end;
                }
            }

            static long Gif(Stream s)
            {
                var r = new Reader(s, 10);
                int packed = r.Next();
                r.Skip(2);
                if ((packed & 0x80) != 0) r.Skip(3L << ((packed & 7) + 1));
                while (true)
                {
                    int block = r.Next();
                    if (block == 0x3B) return r.Position;
                    if (block == 0x2C)
                    {
                        r.Skip(8);
                        packed = r.Next();
                        if ((packed & 0x80) != 0) r.Skip(3L << ((packed & 7) + 1));
                        r.Next();
                    }
                    else if (block == 0x21) r.Next();
                    else return 0;
                    for (int piece = r.Next(); piece != 0; piece = r.Next()) r.Skip(piece);
                }
            }

            static readonly HashSet<string> TopBoxes = new HashSet<string>("ftyp moov mdat free skip wide uuid meta moof mfra sidx styp pnot pdin ssix prft emsg".Split(' '));

            /// <summary>MP4, MOV, HEIC: boxes of the kinds such a file has at its top, one after another, until
            /// something else follows - and the index and the film among them.</summary>
            static long Boxes(Stream s, out string type, out bool held)
            {
                held = false;
                var r = new Reader(s, 0);
                var b = new byte[16];
                r.Take(b, 0, 12);
                string brand = System.Text.Encoding.ASCII.GetString(b, 8, 4);
                type = brand == "qt  " ? "mov" : brand.StartsWith("M4A") ? "m4a" : brand == "heic" || brand == "heix" || brand == "mif1" || brand == "msf1" ? "heic" : brand.StartsWith("avi") ? "avif" :
                       brand.StartsWith("3g") ? "3gp" : brand == "crx " ? "cr3" : "mp4";
                long pos = 0, moovAt = 0, moovEnd = 0, largest = -1, most = 0, last = -1, items = 0;
                bool index = false, film = false;
                var after = new byte[8];
                while (Have(r, pos, b, 8))
                {
                    long size = BE32(b, 0);
                    int header = 8;
                    bool known = TopBoxes.Contains(System.Text.Encoding.ASCII.GetString(b, 4, 4));
                    if (size == 1 && known)
                    {
                        if (!Have(r, pos, b, 16)) break;
                        size = BE64(b, 8);
                        header = 16;
                    }
                    // A box of a kind of the maker's own (phones write some) is taken when a box of a known kind follows it.
                    if (!known && (!BoxKind(b) || size < 8 || size > 1 << 30 || !Have(r, pos + size, after, 8) || !TopBoxes.Contains(System.Text.Encoding.ASCII.GetString(after, 4, 4)))) break;
                    if (size == 0 && b[4] == 'm' && b[5] == 'd' && moovEnd > 0)
                    {
                        // The film itself, "to the end of the file" - which only the record knew.  But the index in
                        // front of it lists every picture and piece of sound with its length: together they are the film.
                        long named = 0;
                        if (BoxTree(r, moovAt, moovEnd, long.MaxValue, ref named, 0) != 0 || named <= 0) return 0;
                        return pos + 8 + named;
                    }
                    if (size < header || size > s.Length - pos) return 0;
                    if (b[4] == 'm' && b[5] == 'o' && b[6] == 'o' && b[7] == 'v') { moovAt = pos + header; moovEnd = pos + size; }
                    if (b[4] == 'm' && b[5] == 'e' && b[6] == 't' && b[7] == 'a' && size >= header + 12 && (type == "heic" || type == "avif"))
                    {
                        long named = ItemsEnd(r, pos + header + 4, pos + size);
                        if (named < 0) return 0;        // (the list itself does not add up: something else lies in it)
                        items = Math.Max(items, named);
                    }
                    index |= b[4] == 'm' && (b[5] == 'o' || b[5] == 'e');
                    film |= b[4] == 'm' && b[5] == 'd';
                    if (size > most) { most = size; largest = pos; }
                    last = pos;
                    pos += size;
                }
                // (a picture's list names where its parts lie: with one of them beyond the boxes, not all of the file is here)
                if (items > pos) return 0;
                // (a box found behind the largest one - the index behind the film - lies exactly where the boxes say)
                held = last != largest;
                return index && (film || type == "heic" || type == "avif") ? pos : 0;
            }

            /// <summary>Where the last of the parts ends that a picture's list (the boxes from <paramref name="from"/>
            /// to <paramref name="end"/>, in HEIC and AVIF) says lie in the file; 0 when it names none, -1 when the
            /// boxes of the list do not add up.</summary>
            static long ItemsEnd(Reader r, long from, long end)
            {
                var b = new byte[8];
                long named = 0;
                for (long pos = from; pos < end;)
                {
                    if (pos + 8 > end || !Have(r, pos, b, 8)) return -1;
                    long size = BE32(b, 0);
                    if (size < 8 || size > end - pos || !BoxKind(b)) return -1;
                    if (b[4] == 'i' && b[5] == 'l' && b[6] == 'o' && b[7] == 'c')
                    {
                        long Number(int bytes)
                        {
                            long v = 0;
                            for (int k = 0; k < bytes; k++) v = v << 8 | (uint)r.Next();
                            return v;
                        }
                        r.Seek(pos + 8);
                        int version = r.Next();
                        r.Skip(3);
                        int sizes = r.Next(), more = r.Next();
                        int offsetSize = sizes >> 4, lengthSize = sizes & 15, baseSize = more >> 4, indexSize = version > 0 ? more & 15 : 0;
                        long count = Number(version < 2 ? 2 : 4), last = 0;
                        for (long i = 0; i < count && r.Position < pos + size; i++)
                        {
                            Number(version < 2 ? 2 : 4);
                            long method = version > 0 ? Number(2) & 15 : 0;
                            Number(2);
                            long start = Number(baseSize), extents = Number(2);
                            // (extents of no width read nothing, and all end where the first does: 65,535 of them
                            // for each of 65,535 items would be gone through for nothing)
                            if (indexSize + offsetSize + lengthSize == 0) extents = Math.Min(extents, 1);
                            for (long e = 0; e < extents && r.Position < pos + size; e++)
                            {
                                Number(indexSize);
                                long offset = Number(offsetSize), length = Number(lengthSize);
                                if (method == 0) last = Math.Max(last, start + offset + length);       // (0: a place in the file itself)
                            }
                        }
                        named = last;
                    }
                    pos += size;
                }
                return named;
            }

            static long Riff(Stream s, out string type, out bool held)
            {
                held = false;
                var b = new byte[12];
                s.Position = 0;
                Need(s, b, 12);
                type = At(b, 12, 8, "WAVE") ? "wav" : At(b, 12, 8, "AVI ") ? "avi" : At(b, 12, 8, "WEBP") ? "webp" : null;
                long size = LE32(b, 4);
                if (type == null || size < 12 || size + 8 > s.Length) return 0;
                // Its parts, one behind the other.  A part found behind the largest one - a film's index behind the
                // film - lies exactly where the parts say, and so holds the end in place; sound that ends with its
                // sound has nothing of the kind.
                var r = new Reader(s, 12);
                long end = size + 8, pos = 12, largest = -1, most = -1, last = -1;
                bool clean = false;
                while (pos + 8 <= end && Have(r, pos, b, 8))
                {
                    bool name = true;
                    for (int i = 0; i < 4; i++) name &= b[i] >= 0x20 && b[i] < 0x7F;
                    long n = LE32(b, 4);
                    if (!name || pos + 8 + n > end) break;
                    if (n > most) { most = n; largest = pos; }
                    last = pos;
                    pos += 8 + n + (n & 1);
                    clean = pos >= end;
                }
                held = clean && last != largest;
                return end;
            }

            /// <summary>
            /// TIFF, and the raw files of cameras that are built on it (.cr2, .nef, .arw, .dng ...): lists of fields
            /// that name where everything else lies - values kept apart, the strips or tiles of each picture in
            /// it, further lists.  The file ends where the last of what they name does.  Its end is held in place
            /// when a list lies behind the picture itself (as programs write it; a camera puts the lists in front).
            /// </summary>
            static long Tiff(Stream s, out string type, out bool held)
            {
                type = "tif";
                held = false;
                var h = new byte[12];
                s.Position = 0;
                Need(s, h, 12);
                bool big = h[0] == 'M';
                int U16(byte[] b, int at) => big ? BE16(b, at) : LE16(b, at);
                long U32(byte[] b, int at) => big ? BE32(b, at) : LE32(b, at);
                if (h[8] == 'C' && h[9] == 'R' && h[10] == 2) type = "cr2";
                long len = s.Length, end = 8, bulk = 0, bulkAt = 0, lastList = 0, named = 0;
                bool tooMany = false;
                // (all the lists name at most 16 million places and lengths, as in FileChecks.Tiff)
                long[] Values(int kind, long count, long at)
                {
                    int unit = TiffUnit(kind);
                    if ((unit != 2 && unit != 4) || count <= 0 || count > 1 << 20 || at + count * unit > len) return null;
                    if ((named += count) > 1 << 24) { tooMany = true; return null; }
                    var raw = new byte[count * unit];
                    s.Position = at;
                    Need(s, raw, raw.Length);
                    var v = new long[count];
                    for (int i = 0; i < count; i++) v[i] = unit == 2 ? U16(raw, i * 2) : U32(raw, i * 4);
                    return v;
                }
                var todo = new Queue<long>();
                var seen = new HashSet<long>();
                todo.Enqueue(U32(h, 4));
                var two = new byte[2];
                var maker = new byte[5];
                bool further = false, sony = false, nikon = false;
                while (todo.Count > 0 && seen.Count < 4096)
                {
                    long list = todo.Dequeue();
                    if (list == 0 || !seen.Add(list)) continue;
                    if (list < 8 || list + 2 > len) return 0;
                    s.Position = list;
                    Need(s, two, 2);
                    int fields = U16(two, 0);
                    if (fields == 0 || fields > 4096 || list + 6 + 12L * fields > len) return 0;
                    var table = new byte[12 * fields + 4];
                    Need(s, table, table.Length);
                    lastList = Math.Max(lastList, list);
                    end = Math.Max(end, list + 2 + table.Length);
                    long[][] places = new long[3][], sizes = new long[3][];
                    for (int i = 0; i < fields; i++)
                    {
                        int e = i * 12, tag = U16(table, e), kind = U16(table, e + 2), unit = TiffUnit(kind);
                        long count = U32(table, e + 4), bytes = count * unit;
                        long at = bytes <= 4 ? list + 2 + e + 8 : U32(table, e + 8);
                        if (unit > 0 && bytes > 4)
                        {
                            if (at < 8 || at + bytes > len) return 0;
                            end = Math.Max(end, at + bytes);
                        }
                        switch (tag)
                        {
                            case 0x10F:
                                if (unit == 1 && count >= 5)
                                {
                                    s.Position = at;
                                    Need(s, maker, 5);
                                    nikon |= At(maker, 5, 0, "NIKON");
                                    sony |= At(maker, 5, 0, "SONY");
                                }
                                break;
                            case 0xC612: type = "dng"; break;
                            case 0x111: places[0] = Values(kind, count, at); break;
                            case 0x117: sizes[0] = Values(kind, count, at); break;
                            case 0x144: places[1] = Values(kind, count, at); break;
                            case 0x145: sizes[1] = Values(kind, count, at); break;
                            case 0x201: places[2] = Values(kind, count, at); break;
                            case 0x202: sizes[2] = Values(kind, count, at); break;
                            case 0x14A: case 0x8769: case 0x8825:
                                further |= tag == 0x14A;
                                foreach (long next in Values(kind, count, at) ?? new long[0]) if (todo.Count < 4096) todo.Enqueue(next);
                                break;
                        }
                        if (tooMany) return 0;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        if (places[k] == null && sizes[k] == null) continue;
                        // (parts named without their lengths, as some old programs wrote them: where the file ends cannot be said)
                        if (places[k] == null || sizes[k] == null || places[k].Length != sizes[k].Length) return 0;
                        for (int i = 0; i < places[k].Length; i++)
                        {
                            if (places[k][i] < 8 || sizes[k][i] < 0 || places[k][i] + sizes[k][i] > len) return 0;
                            end = Math.Max(end, places[k][i] + sizes[k][i]);
                            if (sizes[k][i] > bulk) { bulk = sizes[k][i]; bulkAt = places[k][i]; }
                        }
                    }
                    todo.Enqueue(U32(table, 12 * fields));
                }
                if (bulk == 0) return 0;        // (lists that name no picture: a camera's notes inside another file begin so, too)
                // (a camera's raw file is a TIFF with further lists for the picture itself; who made it says which kind)
                if (type == "tif" && further) type = nikon ? "nef" : sony ? "arw" : type;
                held = lastList > bulkAt;
                return end;
            }

            static readonly byte[] AsfFile = { 0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11, 0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65 };
            static readonly byte[] AsfStream = { 0x91, 0x07, 0xDC, 0xB7, 0xB7, 0xA9, 0xCF, 0x11, 0x8E, 0xE6, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65 };
            static readonly byte[] AsfVideo = { 0xC0, 0xEF, 0x19, 0xBC, 0x4D, 0x5B, 0xCF, 0x11, 0xA8, 0xFD, 0x00, 0x80, 0x5F, 0x5C, 0x44, 0x2B };

            static bool Same(byte[] b, int at, byte[] mark)
            {
                for (int i = 0; i < mark.Length; i++)
                    if (b[at + i] != mark[i]) return false;
                return true;
            }

            /// <summary>Windows Media (.wmv, .wma): its header says how long the file is - unless it was written as
            /// it was broadcast.  An index behind the film holds the end in place.</summary>
            static long Asf(Stream s, out string type, out bool held)
            {
                type = "wma";
                held = false;
                var r = new Reader(s, 0);
                var b = new byte[104];
                r.Take(b, 0, 30);
                long header = LE64(b, 16), length = 0;
                if (header < 30 || header > 1 << 24) return 0;
                for (long p = 30; p + 24 <= header;)
                {
                    r.Seek(p);
                    r.Take(b, 0, 24);
                    long size = LE64(b, 16);
                    if (size < 24 || p + size > header) return 0;
                    if (Same(b, 0, AsfFile) && size >= 104)
                    {
                        r.Take(b, 24, 80);
                        if ((b[88] & 1) == 0) length = LE64(b, 40);
                    }
                    else if (Same(b, 0, AsfStream) && size >= 40)
                    {
                        r.Take(b, 24, 16);
                        if (Same(b, 24, AsfVideo)) type = "wmv";
                    }
                    p += size;
                }
                if (length < header + 50 || length > s.Length) return 0;
                r.Seek(header);
                r.Take(b, 0, 24);
                long film = LE64(b, 16);
                held = film >= 50 && header + film < length;
                return length;
            }

            /// <summary>ZIP: every entry by its own header, then the list of contents, then its end record.  Where an
            /// entry does not say how long it is and unpacking cannot tell either, or something else lies between the
            /// entries and the list (the signature of an Android program), the end record is looked for instead: it
            /// says where the list is, and the list must end exactly where the record begins.</summary>
            static long Zip(Stream s, out string type)
            {
                type = "zip";
                var none = new Blanks(4096);
                var b = new byte[56];
                var name = new byte[256];
                long pos = 0;
                int entries = 0;
                while (true)
                {
                    s.Position = pos;
                    if (ReadUpTo(s, b, 30) < 22 || b[0] != 'P' || b[1] != 'K') return entries > 0 ? ZipEnd(s, pos) : 0;
                    if (b[2] == 3 && b[3] == 4)
                    {
                        int nameLen = LE16(b, 26);
                        long packed = LE32(b, 18);
                        if (entries++ < 64 && nameLen <= name.Length && ReadUpTo(s, name, nameLen) == nameLen) type = Named(type, System.Text.Encoding.UTF8.GetString(name, 0, nameLen));
                        if ((LE16(b, 6) & 8) == 0 && packed != 0xFFFFFFFF) { pos += 30 + nameLen + LE16(b, 28) + packed; continue; }
                        // its figures come behind it (or are too large for its header): unpacking it says where it ends
                        var e = Salvage.EntryAt(s, pos, s.Length, null, none);
                        if (e == null) return ZipEnd(s, pos);
                        pos = e.End;
                    }
                    else if (b[2] == 1 && b[3] == 2)
                    {
                        s.Position = pos;
                        Need(s, b, 46);
                        pos += 46 + LE16(b, 28) + LE16(b, 30) + LE16(b, 32);
                    }
                    else if (b[2] == 6 && b[3] == 6)
                    {
                        long record = LE64(b, 4);
                        if (record < 0) return 0;       // (a length that leads back: followed, it never ends)
                        pos += 12 + record;
                    }
                    else if (b[2] == 6 && b[3] == 7) pos += 20;
                    else if (b[2] == 5 && b[3] == 6) return entries > 0 || (pos == 0 && LE64(b, 4) == 0 && LE64(b, 12) == 0) ? pos + 22 + LE16(b, 20) : 0;
                    else return entries > 0 ? ZipEnd(s, pos) : 0;
                }
            }

            /// <summary>The end of the archive that begins the stream, by its end record: the first one from
            /// <paramref name="from"/> on (within 256 MB) whose list of contents ends exactly where the record begins.</summary>
            static long ZipEnd(Stream s, long from)
            {
                var r = new Reader(s, from);
                var e = new byte[18];
                var z = new byte[56];
                long limit = Math.Min(s.Length, from + (256L << 20));
                long sign = from;
                for (int a = 0, b = 0; r.Position < limit;)
                {
                    // (in the middle of neither sign, every byte but a "P" leaves both as they are: passed over at once -
                    // as far as the 64 MB below would let it go on, and no further)
                    if (a == 0 && b == 0 && !r.SkipUntil((byte)'P', (byte)'P', Math.Min(limit, sign + (64L << 20) + 1))) return 0;
                    int c = r.Next();
                    // (an entry's header or a line of the list of contents: the archive goes on.  With neither for
                    // 64 MB its end is not here, and reading on for it would be reading the free space twice.)
                    b = c == 'P' ? 1 : b == 1 && c == 'K' ? 2 : b == 2 && (c == 1 || c == 3) ? c + 2 : b == 3 && c == 2 ? 9 : b == 5 && c == 4 ? 9 : 0;
                    if (b == 9) sign = r.Position;
                    else if (r.Position - sign > 64 << 20) return 0;
                    a = c == 'P' ? 1 : a == 1 && c == 'K' ? 2 : a == 2 && c == 5 ? 3 : a == 3 && c == 6 ? 4 : 0;
                    if (a != 4) continue;
                    a = 0;
                    long here = r.Position, record = here - 4, listEnd = record;
                    if (!r.Peek(e, 18)) return 0;
                    long size = LE32(e, 8), at = LE32(e, 12);
                    if (size == 0xFFFFFFFF || at == 0xFFFFFFFF)
                    {
                        // a large archive: the real figures are in a record before this one, which a pointer names
                        if (record < 76) continue;
                        r.Seek(record - 20);
                        r.Take(z, 0, 20);
                        long big = LE64(z, 8);
                        bool pointer = z[0] == 'P' && z[1] == 'K' && z[2] == 6 && z[3] == 7 && big >= 0 && big + 56 <= record;
                        if (pointer)
                        {
                            r.Seek(big);
                            r.Take(z, 0, 56);
                        }
                        r.Seek(here);
                        if (!pointer || !(z[0] == 'P' && z[1] == 'K' && z[2] == 6 && z[3] == 6)) continue;
                        size = LE64(z, 40);
                        at = LE64(z, 48);
                        listEnd = big;
                    }
                    if (at <= 0 || size <= 0 || at + size != listEnd) continue;
                    r.Seek(at);
                    r.Take(z, 0, 4);
                    r.Seek(here);
                    if (z[0] == 'P' && z[1] == 'K' && z[2] == 1 && z[3] == 2) return record + 22 + LE16(e, 16);
                }
                return 0;
            }

            /// <summary>What an archive is, by what is in it: an Office document, a book, a program for Java or Android.</summary>
            static string Named(string type, string entry) =>
                type != "zip" ? type : entry.StartsWith("word/") ? "docx" : entry.StartsWith("xl/") ? "xlsx" : entry.StartsWith("ppt/") ? "pptx" :
                entry == "AndroidManifest.xml" ? "apk" : entry.StartsWith("META-INF/MANIFEST") ? "jar" : entry.StartsWith("OEBPS/") || entry.EndsWith(".opf") ? "epub" : "zip";

            /// <summary>PDF: it ends with "%%EOF" - but so does every earlier state of a document that was saved more
            /// than once.  The last end mark is taken at which the document checks out, before something else begins.</summary>
            static long Pdf(Stream s, int cluster)
            {
                var r = new Reader(s, 5);
                long best = 0, sign = 0;
                int a = 0, o = 0;
                var head = new byte[8];
                try { Search(); }
                catch (EndOfStreamException) { }        // the free space ends: what was found until there stands
                return best;

                void Search()
                {
                while (r.Position < s.Length)
                {
                    // Where another file begins on a cluster's first byte, this one is over.  (A picture or an archive
                    // may be kept inside a document as it is - so those count only once an end was found.  Another
                    // document's beginning counts at once: what has no end before it has its end elsewhere.)
                    if (r.Position % cluster == 0 && r.Peek(head, 8) &&
                        (At(head, 8, 0, "%PDF-") || (best > 0 && (At(head, 8, 0, "PK\x03\x04") || At(head, 8, 0, "\x89PNG") || (head[0] == 0xFF && head[1] == 0xD8))))) break;
                    if (a == 0 && o == 0)
                    {
                        // In the middle of neither sign, every byte but a "%" or an "e" leaves both as they are: passed over
                        // at once, up to the next cluster's first byte (which is looked at above).  Only the 64 MB without
                        // "endobj" counts on; the byte that would end it ends it here.
                        long from = r.Position, next = Math.Min(s.Length, (from / cluster + 1) * cluster), giveUp = best == 0 ? sign + (64L << 20) : long.MaxValue;
                        bool mark = r.SkipUntil((byte)'%', (byte)'e', next);
                        if (giveUp >= from && giveUp < r.Position) break;     // (one of the bytes passed over was the one)
                        if (!mark) continue;
                    }
                    int c = r.Next();
                    // ("endobj" closes every part of a document: with none for 64 MB and no end found, this is no
                    // document any more, and reading on for its end would be reading the free space twice)
                    o = c == 'e' ? 1 : o == 1 && c == 'n' ? 2 : o == 2 && c == 'd' ? 3 : o == 3 && c == 'o' ? 4 : o == 4 && c == 'b' ? 5 : o == 5 && c == 'j' ? 6 : 0;
                    if (o == 6) sign = r.Position;
                    else if (best == 0 && r.Position - sign > 64 << 20) break;
                    // ("%%EOF"; a few programs write only one of its two signs)
                    a = c == '%' ? 2 : a == 2 && c == 'E' ? 3 : a == 3 && c == 'O' ? 4 : a == 4 && c == 'F' ? 5 : 0;
                    if (a != 5) continue;
                    a = 0;
                    long end = r.Position;
                    if (r.Peek(head, 2)) end += head[0] == '\r' && head[1] == '\n' ? 2 : head[0] == '\r' || head[0] == '\n' ? 1 : 0;
                    long here = r.Position;
                    // A document that was saved again has a further end mark, which points at a further index behind
                    // the end before it.  One that points back into what is already a whole document is another
                    // document's end - its last piece, lying behind this one.
                    if ((best == 0 || PointsBehind(r, here, best)) && Check("found.pdf", new Slice(s, end), out _) == Result.Structure) best = end;
                    r.Seek(here);
                    if (best > 0 && r.Position - best > 64 << 20) break;        // (nothing more of it for 64 MB: it was the last)
                }
                }
            }

            /// <summary>Whether the end mark that ends at <paramref name="mark"/> points ("startxref") at a place behind <paramref name="behind"/>.</summary>
            static bool PointsBehind(Reader r, long mark, long behind)
            {
                var b = new byte[64];
                if (mark < 64 || !Have(r, mark - 64, b, 64)) return false;
                string text = System.Text.Encoding.ASCII.GetString(b);
                int at = text.LastIndexOf("startxref", StringComparison.Ordinal);
                if (at < 0) return false;
                long n = 0;
                int digits = 0;
                for (int i = at + 9; i < text.Length && (digits == 0 || char.IsDigit(text[i])); i++)
                    if (char.IsDigit(text[i])) { n = n * 10 + (text[i] - '0'); digits++; }
                    else if (!char.IsWhiteSpace(text[i])) return false;
                return digits > 0 && n >= behind;
            }

            static long SevenZip(Stream s)
            {
                var h = new byte[32];
                s.Position = 0;
                Need(s, h, 32);
                if (~Crc(0xFFFFFFFF, h, 12, 20) != LE32(h, 8)) return 0;
                long at = LE64(h, 12), size = LE64(h, 20);
                return at < 0 || size < 0 || (size == 0 && at != 0) || at > s.Length - 32 || size > s.Length - 32 - at ? 0 : 32 + at + size;
            }

            static long Gzip(Stream s)
            {
                var r = new Reader(s, 0);
                var h = new byte[10];
                r.Take(h, 0, 10);
                int flags = h[3];
                if ((flags & 0xE0) != 0) return 0;
                if ((flags & 4) != 0) r.Skip(r.Next() | r.Next() << 8);
                if ((flags & 8) != 0) while (r.Next() != 0) { }
                if ((flags & 16) != 0) while (r.Next() != 0) { }
                if ((flags & 2) != 0) r.Skip(2);
                long data = r.Position;
                if (!Inflate.Run(() => r.Position < s.Length ? r.Next() : -1, (o, at, n) => { }, out long used, out _)) return 0;
                return data + used + 8 <= s.Length ? data + used + 8 : 0;
            }

            /// <summary>FLAC: the blocks at its beginning, then frames for as long as each is followed by the next.
            /// (The last frame has none after it: where it ends is found by going through it, as a player does.)</summary>
            static long Flac(Stream s)
            {
                var r = new Reader(s, 4);
                var b = new byte[16];
                var next = new byte[16];
                int streamBits = 0;
                for (bool last = false, first = true; !last; first = false)
                {
                    r.Take(b, 0, 4);
                    if ((b[0] & 0x7F) == 127) return 0;
                    last = (b[0] & 0x80) != 0;
                    long size = b[1] << 16 | b[2] << 8 | b[3];
                    if (first && (b[0] & 0x7F) == 0 && size == 34)
                    {
                        // (the description of the sound: among it, how many bits a sample has)
                        r.Take(next, 0, 14);
                        streamBits = ((next[12] & 1) << 4 | next[13] >> 4) + 1;
                        size -= 14;
                    }
                    r.Skip(size);
                }
                long pos = r.Position, frames = 0, number = -1;
                int strategy = -1;
                while (Have(r, pos, b, 16))
                {
                    int header = FlacHeader(b, 16, out long now);
                    if (header == 0 || (strategy >= 0 && (b[1] != strategy || ((strategy & 1) != 0 ? now <= number : now != number + 1)))) break;
                    r.Seek(pos);
                    int crc = 0;
                    long p = pos, end = 0;
                    try
                    {
                        while (p - pos < 8 << 20)
                        {
                            crc = (crc << 8 ^ Crc16Table[crc >> 8 ^ r.Next()]) & 0xFFFF;
                            p++;
                            if (crc != 0 || p < pos + header + 2) continue;
                            long here = r.Position;
                            bool follows = Have(r, here, next, 16) && FlacHeader(next, 16, out long then) > 0 && next[1] == b[1] && ((b[1] & 1) != 0 ? then > now : then == now + 1);
                            r.Seek(here);
                            if (follows) { end = p; break; }
                        }
                    }
                    catch (EndOfStreamException) { }
                    strategy = b[1];
                    number = now;
                    if (end == 0)
                    {
                        // no frame follows this one: it is the last, when it is a whole frame at all
                        long whole = 0;
                        try { whole = FlacFrameEnd(r, pos, header, b, streamBits); }
                        catch (EndOfStreamException) { }
                        if (whole > 0) { pos = whole; frames++; }
                        break;
                    }
                    frames++;
                    pos = end;
                }
                return frames >= 4 ? pos : 0;
            }

            /// <summary>Ogg: pages with the right check sum, from the first of a stream to the page that says it is the last.</summary>
            static long Ogg(Stream s, out string type)
            {
                type = "ogg";
                var r = new Reader(s, 0);
                var page = new byte[27 + 255 + 255 * 255];
                long pos = 0;
                bool ended = false;
                for (long pages = 0; Have(r, pos, page, 27); pages++)
                {
                    if (!At(page, 27, 0, "OggS") || page[4] != 0) break;
                    int pieces = page[26], size = 27 + pieces;
                    if (!Have(r, pos, page, size)) break;
                    for (int i = 0; i < pieces; i++) size += page[27 + i];
                    if (!Have(r, pos, page, size)) break;
                    uint sum = LE32(page, 22), crc = 0;
                    bool last = (page[5] & 4) != 0;
                    page[22] = page[23] = page[24] = page[25] = 0;
                    for (int i = 0; i < size; i++) crc = crc << 8 ^ OggTable[crc >> 24 ^ page[i]];
                    if (crc != sum) break;
                    if (pages == 0 && size >= 27 + pieces + 8 && At(page, size, 27 + pieces, "OpusHead")) type = "opus";
                    pos += size;
                    ended = last;
                }
                return ended ? pos : 0;
            }

            static long Matroska(Stream s, out string type)
            {
                var r = new Reader(s, 0);
                var head = new byte[64];
                EbmlNumber(r, true);
                long size = EbmlNumber(r, false);
                if (size < 0 || size > 4096) { type = "mkv"; return 0; }
                long from = r.Position;
                r.Take(head, 0, (int)Math.Min(64, size));
                type = System.Text.Encoding.ASCII.GetString(head, 0, (int)Math.Min(64, size)).Contains("webm") ? "webm" : "mkv";
                r.Seek(from + size);
                if (EbmlNumber(r, true) != 0x18538067) return 0;
                size = EbmlNumber(r, false);
                return size <= 0 || r.Position + size > s.Length ? 0 : r.Position + size;        // (a film that does not say its length: only its record knew where it ends)
            }

            /// <summary>MP3 and AAC: the tag in front, when there is one, then frames for as long as they follow one another.</summary>
            static long Frames(Stream s, out string type, out bool held)
            {
                type = "mp3";
                held = false;
                var r = new Reader(s, 0);
                var b = new byte[10];
                r.Take(b, 0, 10);
                long pos = 0;
                bool tagged = b[0] == 'I';
                if (tagged)
                {
                    if ((b[6] | b[7] | b[8] | b[9]) >= 0x80) return 0;
                    pos = 10 + (b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9]) + ((b[5] & 0x10) != 0 ? 10 : 0);
                }
                int key = -1;
                bool aac = false;
                long frames = 0;
                while (Have(r, pos, b, 6))
                {
                    if (frames == 0) aac = b[0] == 0xFF && (b[1] & 0xF6) == 0xF0;
                    int size = aac ? AacFrame(b, out int k) : MpegFrame(b, out k);
                    if (size <= 0 || (key >= 0 && k != key)) break;
                    key = k;
                    frames++;
                    pos += size;
                }
                if (aac) type = "aac";
                // (without a tag in front, two bytes are all that says "sound begins here": many frames in a row must bear it out)
                if (frames < (tagged ? 8 : 64)) return 0;
                // what music programs put behind the sound (title, lyrics, cover): up to three tags, in this order
                var tag = new byte[512];
                long sound = pos;
                if (Have(r, pos, tag, 32) && At(tag, 32, 0, "APETAGEX")) pos += 32 + LE32(tag, 12);
                if (Have(r, pos, tag, 11) && At(tag, 11, 0, "LYRICSBEGIN"))
                {
                    long mark = -1;
                    r.Seek(pos);
                    try
                    {
                        for (int a = 0; r.Position - pos < 1 << 20 && mark < 0;)
                        {
                            int c = r.Next();
                            a = c == "LYRICS"[a < 6 ? a : 0] && a < 6 ? a + 1 : c == 'L' ? 1 : a == 6 && (c == '2' || c == 'E') ? 7 : a == 7 && (c == '0' || c == 'N') ? 8 : a == 8 && (c == '0' || c == 'D') ? 9 : 0;
                            if (a == 9 && r.Position - pos > 11) mark = r.Position;
                        }
                    }
                    catch (EndOfStreamException) { }
                    if (mark > 0) pos = mark;
                }
                if (Have(r, pos, tag, 128) && tag[0] == 'T' && tag[1] == 'A' && tag[2] == 'G') pos += 128;
                // Is that where a file ends?  Behind a tag, yes.  Otherwise what is left of the sector the last frame
                // ends in must be blank, as it is behind the end of a file - where the frames stop in the middle of
                // something else, the sound goes on somewhere: its next piece lies elsewhere on the drive.
                int rest = (int)(-pos & 511);
                held = pos > sound || rest == 0 || !Have(r, pos, tag, rest);
                for (int i = 0; i < rest && !held; i++)
                {
                    if (tag[i] != 0) break;
                    held = i == rest - 1;
                }
                return pos;
            }
        }
    }
}
