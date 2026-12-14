using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Duplicates
{
    public static partial class DuplicateFinder
    {
        static void ReadPass(List<DupFile> work, HashMode mode, Stage stats, Reader[] pool, DupOptions opt, ProbeLimits limits, RawFiles raw,
            DupProgress progress, CancellationToken ct, Matches matches)
        {
            ct.ThrowIfCancellationRequested();
            if (work.Count == 0) return;
            stats.Clock.Start();
            int readers = Math.Min(work.Count, Math.Max(1, mode == HashMode.Full ? opt.Threads : opt.ProbeThreads));
            var active = new DupFile[readers];
            progress.Reading = active;
            progress.Stage = mode == HashMode.Full ? "Comparing full contents"
                : mode == HashMode.Middle ? "Checking the middle of large files" : "Checking file starts and ends";
            long before = Interlocked.Read(ref progress.BytesHashed);
            long planned = 0;
            int next = -1;
            Parallel.For(0, readers, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = readers }, slot =>
            {
                var reader = pool[slot] ??= new Reader { Raw = raw?.Rent() };
                int bufferSize = (mode == HashMode.Full ? 1 << 20 : limits.Whole) + 4096;
                if (reader.Buf == null || reader.Buf.Length < bufferSize) reader.Buf = new byte[bufferSize];
                long expected = 0;
                try
                {
                    int index;
                    while ((index = Interlocked.Increment(ref next)) < work.Count)
                    {
                        WorkPause.Point(ct);   // between files
                        ct.ThrowIfCancellationRequested();
                        var file = work[index];
                        Volatile.Write(ref active[slot], file);
                        var hashMode = mode == HashMode.Ends && file.Size > 2L * Probe && file.Size <= limits.Whole ? HashMode.Full : mode;
                        opt.ReadForTests?.Invoke(file, hashMode == HashMode.Full);
                        expected += hashMode == HashMode.Full ? file.Size : mode == HashMode.Middle ? Probe : Math.Min(file.Size, 2L * Probe);
                        bool complete = hashMode == HashMode.Full || file.Size <= 2L * Probe;
                        if (TryHash(file, file.Size, hashMode, reader, raw, progress, ct, out ulong hash))
                        {
                            if (complete) matches.Add(file, hash);
                            else file.Sample = hash;
                            if (mode == HashMode.Ends) Interlocked.Increment(ref progress.Sampled);
                        }
                        else file.Error = "unreadable";
                        if (complete) Interlocked.Increment(ref progress.Done);
                    }
                }
                finally
                {
                    Volatile.Write(ref active[slot], null);
                    Interlocked.Add(ref planned, expected);
                }
            });
            long read = Interlocked.Read(ref progress.BytesHashed) - before;
            // A changed or unreadable file may have finished short. Its unread bytes are no longer pending.
            Interlocked.Add(ref progress.BytesSkipped, planned - read);
            stats.Bytes += read;
            stats.Clock.Stop();
            stats.Files += work.Count;
        }

        static void KeepMatches(List<DupFile> work, HashMode mode, ProbeLimits limits, DupProgress progress, List<DupFile> full, List<DupFile> middle)
        {
            // If the optional middle read failed for any file, compare its entire original bucket in full.
            // Its unknown sample could match any of the other files.
            var retry = mode == HashMode.Middle ? new HashSet<int>(work.Where(f => f.Error != null).Select(f => f.Bucket)) : null;
            Dictionary<int, int> peers = null;
            var firstBySample = new Dictionary<(int, ulong), DupFile>();
            foreach (var file in work)
            {
                if (file.Size <= limits.Whole) continue;
                int parent = file.Bucket;
                file.Bucket = -1;
                if (mode == HashMode.Ends && file.Error != null) continue;
                var key = (parent, retry?.Contains(parent) == true ? 0UL : file.Sample);
                if (firstBySample.TryGetValue(key, out var first))
                {
                    file.Bucket = first.Bucket = first.Node;
                    if (mode == HashMode.Ends && file.Size >= limits.Middle && file.Size < MiddleProbeSize)
                    {
                        peers ??= new Dictionary<int, int>();
                        peers.TryGetValue(first.Node, out int prior);
                        peers[first.Node] = prior + 1;
                    }
                }
                else firstBySample.Add(key, file);
            }
            // Filtering in read order keeps the next pass in physical order without another sort.
            int done = 0;
            long skipped = 0;
            foreach (var file in work)
            {
                if (file.Size <= limits.Whole) continue;
                bool needsMiddle = mode == HashMode.Ends && file.Size >= limits.Middle;
                if (file.Bucket < 0)
                {
                    done++;
                    skipped += file.Size + (needsMiddle ? Probe : 0);
                }
                else
                {
                    file.Error = null;
                    if (needsMiddle && file.Size < MiddleProbeSize && peers[file.Bucket] < 7)
                    {
                        needsMiddle = false;
                        skipped += Probe;
                    }
                    (needsMiddle ? middle : full).Add(file);
                }
            }
            Interlocked.Add(ref progress.Done, done);
            Interlocked.Add(ref progress.BytesSkipped, skipped);
        }

        // A size and its matching samples identify the bucket. Only hashes of whole files reach this table.
        sealed class Matches
        {
            readonly Dictionary<(int, ulong), DupFile> _first = new Dictionary<(int, ulong), DupFile>();
            readonly Dictionary<DupFile, DuplicateGroup> _sets = new Dictionary<DupFile, DuplicateGroup>();
            readonly Dictionary<DupFile, HashSet<(uint, ulong)>> _identities;
            readonly Action<DupFile, DupFile, bool> _found;

            public Matches(bool checkLinks, Action<DupFile, DupFile, bool> found)
            {
                if (checkLinks) _identities = new Dictionary<DupFile, HashSet<(uint, ulong)>>();
                _found = found;
            }

            public void Add(DupFile file, ulong hash)
            {
                var key = (file.Bucket, hash);
                DupFile first;
                bool needFirst;
                lock (_first)
                {
                    if (!_first.TryGetValue(key, out first)) { _first.Add(key, file); return; }
                    if (_identities == null) { Append(first, file, hash); return; }
                    needFirst = !_identities.ContainsKey(first);
                }
                // Separate scan roots can contain two names for one file. Open the paths outside the
                // result lock, so readers can check different files concurrently.
                var firstId = needFirst ? RawFiles.Identity(first.Path) : null;
                var fileId = RawFiles.Identity(file.Path);
                lock (_first)
                {
                    if (!_identities.TryGetValue(first, out var ids))
                    {
                        _identities[first] = ids = new HashSet<(uint, ulong)>();
                        if (firstId.HasValue) ids.Add(firstId.Value);
                    }
                    if (fileId.HasValue && !ids.Add(fileId.Value)) return;
                    Append(first, file, hash);
                }
            }

            void Append(DupFile first, DupFile file, ulong hash)
            {
                if (!_sets.TryGetValue(first, out var group))
                {
                    _sets[first] = group = new DuplicateGroup { Size = file.Size, Hash = file.Size <= 2L * Probe ? 0 : hash };
                    group.Files.Add(first);
                }
                group.Files.Add(file);
                _found?.Invoke(first, file, group.Files.Count == 2);
            }

            public List<DuplicateGroup> Finish()
            {
                var sets = _sets.Values.ToList();
                foreach (var group in sets) group.Files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
                sets.Sort((a, b) => b.Wasted.CompareTo(a.Wasted));
                return sets;
            }
        }
    }
}
