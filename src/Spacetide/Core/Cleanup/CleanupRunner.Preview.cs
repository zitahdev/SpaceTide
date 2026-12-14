using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Spacetide.Core.Cleanup
{
    public static partial class CleanupRunner
    {
        /// <summary>A read-only snapshot of the files that passed the cleanup walk. A folder is a contiguous
        /// range of paths in ordinal order. Its byte total comes from two offsets, including when navigating back.</summary>
        internal sealed partial class FilePreview
        {
            internal readonly struct Entry
            {
                internal Entry(string path, long bytes, int first, int end, bool folder)
                {
                    Path = path;
                    Bytes = bytes;
                    First = first;
                    End = end;
                    IsFolder = folder;
                }

                public string Path { get; }
                public long Bytes { get; }
                internal int First { get; }
                internal int End { get; }
                public bool IsFolder { get; }
                public string Name => System.IO.Path.GetFileName(Path);
                public string Size => Format.Bytes(Bytes);
                public string Contents => IsFolder ? End - First == 1 ? "1 file" : $"{End - First:N0} files" : "File";
            }

            readonly List<Candidate> _files = new List<Candidate>();
            readonly int[] _order;
            readonly long[] _offsets;
            readonly long _cutoff;
            internal Entry Root { get; }

            internal FilePreview(CleanupItem item, CancellationToken ct)
            {
                string folder = Path.GetFullPath(item.Folders[0]).TrimEnd('\\');
                var result = new Result();
                _cutoff = (DateTime.UtcNow - item.MinAge).ToFileTimeUtc();
                Collect(folder, item.FilePattern, _cutoff,
                    item.ExcludeDirs, result, ct, _files, null);
                if (result.Failed > 0) throw new IOException(result.Errors[0]);
                int n = _files.Count;
                _order = new int[n];
                string[] paths = new string[n];
                for (int i = 0; i < n; i++) { _order[i] = i; paths[i] = _files[i].Path; }
                ParallelSort.Sort(_order, (a, b) => string.CompareOrdinal(paths[a], paths[b]));
                ct.ThrowIfCancellationRequested();
                _offsets = new long[_order.Length + 1];
                for (int i = 0; i < _order.Length; i++) _offsets[i + 1] = _offsets[i] + _files[_order[i]].Size;
                Root = new Entry(folder, _offsets[_order.Length], 0, _order.Length, true);
            }

            internal Entry[] Children(Entry folder)
            {
                var rows = new List<Entry>();
                for (int i = folder.First; i < folder.End;)
                {
                    string path = _files[_order[i]].Path;
                    int slash = path.IndexOf('\\', folder.Path.Length + 1);
                    int end = i + 1;
                    if (slash >= 0)
                    {
                        string prefix = path.Substring(0, slash + 1);
                        path = path.Substring(0, slash);
                        // Jump over a whole subtree without visiting every file it contains.
                        int hi = folder.End;
                        while (end < hi)
                        {
                            int mid = end + (hi - end) / 2;
                            if (_files[_order[mid]].Path.StartsWith(prefix, StringComparison.Ordinal)) end = mid + 1;
                            else hi = mid;
                        }
                    }
                    rows.Add(new Entry(path, _offsets[end] - _offsets[i], i, end, slash >= 0));
                    i = end;
                }
                var indices = new int[rows.Count];
                for (int i = 0; i < indices.Length; i++) indices[i] = i;
                ParallelSort.Sort(indices, (a, b) =>
                {
                    int bySize = rows[b].Bytes.CompareTo(rows[a].Bytes);
                    return bySize != 0 ? bySize : a.CompareTo(b);
                });
                var ordered = new Entry[indices.Length];
                for (int i = 0; i < indices.Length; i++) ordered[i] = rows[indices[i]];
                return ordered;
            }
        }
    }
}
