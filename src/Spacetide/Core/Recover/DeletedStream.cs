using System;
using System.Collections.Generic;
using System.IO;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// A deleted file's contents, put together again from what its record says: the bytes kept inside the record, or
    /// its clusters in the order the record lists them, cut off at the file's length.  Past the point the file was
    /// ever written to it gives zeros, as the file itself did (the clusters set aside there hold something older).
    /// Reading is all it does; whether what it reads still IS the file is for <see cref="FileChecks"/> to say.
    /// <para>Clusters that are another file's now are not read at all: zeros stand where they were, and
    /// <see cref="Taken"/> says how many - so a file that lost part of its space can be had back in part, and nothing
    /// of the other file comes with it.</para>
    /// </summary>
    public sealed class DeletedStream : Stream
    {
        readonly DeletedFiles _d;
        readonly int _i, _cluster, _chunk;      // _chunk: clusters asked for at a time
        readonly ClusterRead _read;
        readonly long _length, _written;
        readonly long[] _before;                // per run: how many of the file's clusters lie before it (one more entry: all of them)
        readonly byte[] _buf;
        readonly long[] _holes;                 // pairs (from, to) in the file's own clusters: not its own any more
        readonly bool _allowGaps;
        List<long> _withReadErrors;             // includes the original holes, allocated only after a failed cluster
        internal long Unreadable { get; private set; }
        internal long[] Unavailable() => _withReadErrors?.ToArray() ?? _holes;
        long _bufAt = -1, _pos;
        int _bufBytes, _run;

        /// <summary>How many of its clusters are another file's now (zeros are given in their place).</summary>
        public long Taken { get; }

        /// <summary>The contents of file <paramref name="i"/>.  Throws <see cref="IOException"/> when the record
        /// does not say where they are, or not all of it.</summary>
        public DeletedStream(DeletedFiles d, int i, int clusterSize, ClusterRead read, long[] notItsOwn = null)
            : this(d, i, clusterSize, read, notItsOwn, false) { }

        internal DeletedStream(DeletedFiles d, int i, int clusterSize, ClusterRead read, long[] notItsOwn, bool allowGaps)
        {
            _holes = notItsOwn ?? Array.Empty<long>();
            _allowGaps = allowGaps;
            // (counted as far as the file was written: what was set aside beyond that was never its contents)
            long written = Math.Min(d.Written[i], d.Size[i]);
            long clusters = written > 0 ? (written - 1) / clusterSize + 1 : 0;
            for (int k = 0; k < _holes.Length; k += 2) Taken += Math.Max(0, Math.Min(_holes[k + 1], clusters) - Math.Min(_holes[k], clusters));
            _d = d;
            _i = i;
            _cluster = clusterSize;
            _read = read;
            _length = d.Size[i];
            _written = written;
            if (d.Data[i] == DeletedFiles.Resident)
            {
                if (d.InlineStart[i] < 0) throw new IOException("the contents kept inside its record were not read");
            }
            else if (d.Data[i] == DeletedFiles.Clusters)
            {
                int n = d.RunCount[i];
                _before = new long[n + 1];
                for (int k = 0; k < n; k++) _before[k + 1] = _before[k] + d.RunLen[d.RunStart[i] + k];
                if (_before[n] * clusterSize < _written) throw new IOException("its record names fewer clusters than its length needs");
                // A short file only needs room for its own initialized clusters.
                _chunk = (int)Math.Min(Math.Max(1, clusters), Math.Max(1, DeletedFiles.MaxRead / clusterSize));
                _buf = _written <= 0 ? Array.Empty<byte>() : new byte[(long)_chunk * clusterSize];
            }
            else if (_length > 0) throw new IOException("its record no longer says where its contents were");
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _pos; set => _pos = Math.Max(0, value); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _length || count <= 0) return 0;
            int n = (int)Math.Min(count, _length - _pos);
            if (_d.Data[_i] == DeletedFiles.Resident)
                Buffer.BlockCopy(_d.Inline, _d.InlineStart[_i] + (int)_pos, buffer, offset, n);
            else if (_pos >= _written)
                Array.Clear(buffer, offset, n);     // set aside but never written: zeros, as the file read
            else
            {
                long at = _pos / _cluster;
                IReadOnlyList<long> holes = _withReadErrors ?? (IReadOnlyList<long>)_holes;
                int h = NextHole(holes, at);
                if (h < holes.Count && holes[h] <= at)
                {
                    n = (int)Math.Min(n, Math.Min(_written, holes[h + 1] * _cluster) - _pos);
                    Array.Clear(buffer, offset, n);     // another file's now: not read
                    _pos += n;
                    return n;
                }
                if (_pos < _bufAt || _pos >= _bufAt + _bufBytes) Fill(h, h < holes.Count ? holes[h] : long.MaxValue);
                n = (int)Math.Min(Math.Min(n, _written - _pos), _bufAt + _bufBytes - _pos);
                Buffer.BlockCopy(_buf, (int)(_pos - _bufAt), buffer, offset, n);
            }
            _pos += n;
            return n;
        }

        /// <summary>Index of the first gap ending after the file's logical cluster.</summary>
        static int NextHole(IReadOnlyList<long> holes, long at)
        {
            int lo = 0, hi = holes.Count / 2;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (holes[2 * mid + 1] <= at) lo = mid + 1; else hi = mid;
            }
            return 2 * lo;
        }

        /// <summary>The clusters holding the present position into the buffer: as many as lie in one piece there, up to a read's worth.</summary>
        void Fill(int h, long nextHole)
        {
            long at = _pos / _cluster;      // which of the file's clusters
            if (at < _before[_run] || at >= _before[_run + 1])
            {
                int lo = 0, hi = _before.Length - 2;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (_before[mid] <= at) lo = mid; else hi = mid - 1;
                }
                _run = lo;
            }
            long remaining = (_written - 1) / _cluster + 1 - at;
            int clusters = (int)Math.Min(_chunk, Math.Min(_before[_run + 1] - at, remaining));
            // (never into a stretch that is another file's)
            clusters = (int)Math.Min(clusters, nextHole - at);
            long lcn = _d.RunLcn[_d.RunStart[_i] + _run] + (at - _before[_run]);
            clusters = DeletedFiles.ReadPrefix(_read, lcn, clusters, _buf, _allowGaps);
            if (clusters == 0)
            {
                if (_withReadErrors == null) _withReadErrors = new List<long>(_holes);
                var gaps = _withReadErrors;
                if (h > 0 && gaps[h - 1] == at) gaps[h - 1]++;
                else { gaps.Insert(h, at); gaps.Insert(h + 1, at + 1); h += 2; }
                if (nextHole == at + 1) { gaps[h - 1] = gaps[h + 1]; gaps.RemoveRange(h, 2); }
                Unreadable++;
                clusters = 1;
                Array.Clear(_buf, 0, _cluster);
            }
            _bufAt = at * _cluster;
            _bufBytes = clusters * _cluster;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _pos + offset : _length + offset;
            return _pos;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
