using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Spacetide.Core.Duplicates;
using Microsoft.Win32.SafeHandles;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Cleanup
{
    public static partial class CleanupRunner
    {
        internal sealed partial class FilePreview
        {
            internal sealed class FolderSelection
            {
                readonly FilePreview _preview;
                readonly List<(Entry Folder, bool Include)> _rules = new List<(Entry, bool)>();

                internal FolderSelection(FilePreview preview) { _preview = preview; }

                internal int Files => _rules.Sum(r => (r.Folder.End - r.Folder.First) * (r.Include ? 1 : -1));
                internal long Bytes => _rules.Sum(r => r.Include ? r.Folder.Bytes : -r.Folder.Bytes);
                internal IEnumerable<(Entry Folder, bool Include)> Rules => _rules.OrderBy(r => r.Folder.Path, StringComparer.Ordinal);

                static bool Below(string path, string parent) => path.Length > parent.Length &&
                    path[parent.Length] == '\\' && path.StartsWith(parent, StringComparison.Ordinal);

                // Each rule overrides its nearest parent. The empty list leaves every file unchecked.
                bool Included(string path)
                {
                    int longest = -1;
                    bool include = false;
                    foreach (var rule in _rules)
                    {
                        string parent = rule.Folder.Path;
                        if (parent.Length > longest && (parent == path || Below(path, parent)))
                        {
                            longest = parent.Length;
                            include = rule.Include;
                        }
                    }
                    return include;
                }

                static string DirectChild(string parent, string path)
                {
                    int end = path.IndexOf('\\', parent.Length + 1);
                    return end < 0 ? path : path.Substring(0, end);
                }

                internal Dictionary<string, bool?> ChildStates(Entry parent, out bool inherited)
                {
                    inherited = Included(parent.Path);
                    var states = new Dictionary<string, bool?>(StringComparer.Ordinal);
                    foreach (var rule in _rules)
                    {
                        if (!Below(rule.Folder.Path, parent.Path)) continue;
                        var child = DirectChild(parent.Path, rule.Folder.Path);
                        if (child != rule.Folder.Path) states[child] = null;
                        else if (!states.ContainsKey(child)) states.Add(child, rule.Include);
                    }
                    return states;
                }

                internal void SetSiblings(Entry parent, IEnumerable<(Entry Folder, bool Include)> changes)
                {
                    var edited = new Dictionary<string, (Entry Folder, bool Include)>(StringComparer.Ordinal);
                    foreach (var change in changes)
                    {
                        var folder = change.Folder;
                        if (CanSet(folder) && Below(folder.Path, parent.Path) && DirectChild(parent.Path, folder.Path) == folder.Path)
                            edited[folder.Path] = change;
                    }
                    if (edited.Count == 0) return;
                    bool inherited = Included(parent.Path);
                    _rules.RemoveAll(rule => Below(rule.Folder.Path, parent.Path) &&
                        edited.ContainsKey(DirectChild(parent.Path, rule.Folder.Path)));
                    foreach (var change in edited.Values)
                        if (change.Include != inherited) _rules.Add(change);
                }

                // Bind the scope in the confirmation to this snapshot's actual paths.
                bool CanSet(Entry folder) => folder.IsFolder && Below(folder.Path, _preview.Root.Path) && folder.First >= 0 &&
                    folder.End > folder.First && folder.End <= _preview._order.Length &&
                    Below(_preview._files[_preview._order[folder.First]].Path, folder.Path) &&
                    Below(_preview._files[_preview._order[folder.End - 1]].Path, folder.Path);

                // Included ranges contribute +1 and excluded ranges -1. At a shared boundary the changes
                // are added together, even when a parent and its only child cover the very same files.
                internal Result Clean(CancellationToken ct, Progress progress)
                {
                    var result = new Result();
                    if (Files == 0) return result;
                    var edges = new SortedDictionary<int, int>();
                    void Edge(int at, int change) { edges.TryGetValue(at, out int old); edges[at] = old + change; }
                    foreach (var rule in _rules)
                    {
                        int change = rule.Include ? 1 : -1;
                        Edge(rule.Folder.First, change);
                        Edge(rule.Folder.End, -change);
                    }

                    using var drive = Anchor(_preview.Root.Path, out int rootLength);
                    if (drive.IsInvalid) { result.Failed = Files; return result; }
                    var options = new ParallelOptions { MaxDegreeOfParallelism = FastDelete.DefaultThreads(_preview.Root.Path), CancellationToken = ct };
                    int depth = 0, first = 0;
                    IntPtr anchor = drive.DangerousGetHandle();
                    foreach (var edge in edges)
                    {
                        if (depth > 0)
                            Parallel.For(first, edge.Key, options, i =>
                            {
                                WorkPause.Point(ct);
                                if (ct.IsCancellationRequested) return;
                                var file = _preview._files[_preview._order[i]];
                                if (RemovePreviewedFile(anchor, rootLength, file, _preview._cutoff))
                                {
                                    Interlocked.Increment(ref result.Files);
                                    Interlocked.Add(ref result.Bytes, file.Size);
                                    Interlocked.Increment(ref progress.Files);
                                    Interlocked.Add(ref progress.Bytes, file.Size);
                                    progress.Current = file.Path;
                                    progress.Removed?.Invoke(file.Path, file.Size);
                                }
                                else Interlocked.Increment(ref result.Failed);
                                Interlocked.Add(ref progress.Handled, file.Size);
                            });
                        depth += edge.Value;
                        first = edge.Key;
                    }
                    return result;
                }
            }
        }

        static SafeFileHandle Anchor(string path, out int rootLength)
        {
            string root = Path.GetPathRoot(path).TrimEnd('\\') + "\\";
            rootLength = root.Length;
            return Native.CreateFileW(Long(root), Native.FILE_TRAVERSE, Native.FILE_SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        }

        // Open the previewed name without following a substituted junction. Check and remove through the
        // same handle, which denies writers and renames. A failed check never falls back to path deletion.
        static unsafe bool RemovePreviewedFile(IntPtr drive, int rootLength, Candidate file, long cutoff, bool directory = false)
        {
            if (IgnoredPaths.Current.Block(file.Path, directory) != null) return false;
            int chars = file.Path.Length - rootLength;
            if (chars <= 0 || chars > ushort.MaxValue / 2) return false;
            IntPtr handle;
            fixed (char* path = file.Path)
            {
                var name = new Native.UNICODE_STRING { Length = (ushort)(chars * 2), MaximumLength = (ushort)(chars * 2), Buffer = (IntPtr)(path + rootLength) };
                var oa = new Native.OBJECT_ATTRIBUTES { Length = sizeof(Native.OBJECT_ATTRIBUTES), RootDirectory = drive,
                    ObjectName = (IntPtr)(&name), Attributes = 0x1000 /* OBJ_DONT_REPARSE */ };
                if (Native.NtOpenFile(out handle, 0x10000 /* DELETE */ | Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE,
                    ref oa, out _, Native.FILE_SHARE_READ, Native.FILE_SYNCHRONOUS_IO_NONALERT | Native.FILE_OPEN_REPARSE_POINT | (directory ? 1u : 0x40u)) != 0) return false;
            }
            using var held = new SafeFileHandle(handle, true);
            if (!RawFiles.GetFileInformationByHandle(held, out var info) ||
                (info.Attributes & (ATTR_REPARSE | ATTR_RECALL)) != 0 || file.Created != info.CreationTime ||
                (file.FileId != 0 && file.FileId != (((long)info.IndexHigh << 32) | info.IndexLow))) return false;
            // Removing our own children updates a directory's last-write time. Windows only unlinks it if empty.
            if (!directory && (file.Modified != info.LastWriteTime || Math.Max(info.CreationTime, info.LastWriteTime) > cutoff ||
                file.Size != (((long)info.SizeHigh << 32) | info.SizeLow))) return false;
            return ScannedDelete.Unlink(held, (FileAttributes)info.Attributes, out _);
        }
    }
}
