using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Organize;

namespace Spacetide.Core
{
    // File browsers display a snapshot. Only names in that snapshot are eligible, even inside a selected folder.
    internal static class ScannedDelete
    {
        internal readonly struct Stamp
        {
            readonly long _id, _created, _modified, _size;
            readonly uint _volume;

            internal Stamp(RawFiles.BY_HANDLE_FILE_INFORMATION info)
            {
                _id = ((long)info.IndexHigh << 32) | info.IndexLow;
                _volume = info.VolumeSerialNumber;
                _created = info.CreationTime;
                _modified = info.LastWriteTime;
                _size = ((long)info.SizeHigh << 32) | info.SizeLow;
            }

            bool SameObject(Stamp other) => _id == other._id && _volume == other._volume && _created == other._created;

            internal bool IdentifiesSameObject(Stamp other) => _id != 0 && SameObject(other);

            internal bool Matches(Stamp other) => SameObject(other) && _modified == other._modified && _size == other._size;
        }

        const uint DeleteAccess = 0x10000;
        const string Changed = "The item changed since the scan. Refresh and select it again.";

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref uint info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out long attributesAndTag, uint size);

        [DllImport("ntdll.dll")]
        static extern int RtlNtStatusToDosError(int status);

        static unsafe SafeFileHandle OpenChild(SafeFileHandle parent, string leaf)
        {
            if (leaf.Length == 0 || leaf.Length > ushort.MaxValue / 2 || leaf == "." || leaf == ".." ||
                leaf.IndexOf('\\') >= 0 || leaf.IndexOf('/') >= 0 || leaf.IndexOf(':') >= 0) throw new IOException(Changed);
            fixed (char* p = leaf)
            {
                var name = new Native.UNICODE_STRING { Length = (ushort)(leaf.Length * 2), MaximumLength = (ushort)(leaf.Length * 2), Buffer = (IntPtr)p };
                var oa = new Native.OBJECT_ATTRIBUTES { Length = sizeof(Native.OBJECT_ATTRIBUTES), RootDirectory = parent.DangerousGetHandle(), ObjectName = (IntPtr)(&name) };
                int status = Native.NtOpenFile(out IntPtr h, DeleteAccess | Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE,
                    ref oa, out _, Native.FILE_SHARE_READ, Native.FILE_SYNCHRONOUS_IO_NONALERT | Native.FILE_OPEN_REPARSE_POINT | Native.FILE_OPEN_FOR_BACKUP_INTENT);
                if (status != 0) throw new Win32Exception(RtlNtStatusToDosError(status));
                return new SafeFileHandle(h, true);
            }
        }

        static SafeFileHandle Open(FileTree tree, int node, string path, bool remove, SafeFileHandle parent, string leaf,
            out RawFiles.BY_HANDLE_FILE_INFORMATION info, bool listDirectory = false, bool exactLocation = false)
        {
            var flags = tree.Flags[node];
            if ((flags & (NodeFlags.Exists | NodeFlags.Deleted | NodeFlags.Virtual | NodeFlags.Metadata)) != NodeFlags.Exists)
                throw new IOException(Changed);
            var h = parent != null ? OpenChild(parent, leaf) : Native.CreateFileW(Organizer.Long(path), Native.FILE_READ_ATTRIBUTES | (remove ? DeleteAccess : 0) | (listDirectory ? 1u : 0),
                remove || listDirectory ? Native.FILE_SHARE_READ : Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_OPEN_REPARSE_POINT | Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            try
            {
                if (h.IsInvalid || !RawFiles.GetFileInformationByHandle(h, out info)) throw new Win32Exception();
                bool dir = tree.IsDir(node);
                long expectedId = tree.IdentityOf(node);
                long id = ((long)info.IndexHigh << 32) | info.IndexLow;
                // Windows shows programs no reparse point on a file it stores in its own way (a OneDrive file, one it
                // compressed itself), and a Fast scan reads it from the drive all the same: asking for the two to be
                // equal refused every such file as changed.  A change is a link the scan did not have, or a junction
                // the scan had where there is none now.
                bool link = (info.Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                if (dir != ((info.Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) ||
                    (link ? !tree.Has(node, NodeFlags.Reparse) : tree.Has(node, NodeFlags.Junction)) ||
                    (expectedId != 0 && expectedId != id) ||
                    (!dir && (tree.Modified[node] != 0 && tree.Modified[node] != info.LastWriteTime ||
                        !tree.Has(node, NodeFlags.LinkDuplicate) && tree.Size[node] != (((long)info.SizeHigh << 32) | info.SizeLow))))
                    throw new IOException(Changed);

                if (dir && link && !tree.Has(node, NodeFlags.Junction) &&
                    (!GetFileInformationByHandleEx(h, 9, out long tag, 8) || ((tag >> 32) & 0x20000000) != 0))
                    throw new IOException(Changed);
                if (parent == null) CheckLocation(tree, node, path, h, exactLocation);
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        internal static void CheckLocation(FileTree tree, int node, string path, SafeFileHandle h, bool exactLocation = false)
        {
            // A junction inserted above the selected name must not redirect an old scan. A scan started
            // through a junction legitimately uses the resolved scan root. Check the same open handle.
            string expected = exactLocation ? path : Safety.RealOf(tree, node, path) ?? path;
            var final = new StringBuilder(Math.Max(512, expected.Length + 16));
            uint n = Native.GetFinalPathNameByHandleW(h, final, (uint)final.Capacity, 0);
            if (n == 0 || n >= final.Capacity ||
                (!string.Equals(final.ToString(), Organizer.Long(expected), StringComparison.OrdinalIgnoreCase) &&
                    (exactLocation || !Safety.IsOnMappedDrive(expected, final.ToString()))))
                throw new IOException("The item's location changed or could not be verified.");
            string reason = Safety.WhyKept(expected, tree.IsDir(node));
            if (reason != null) throw new IOException(reason);
        }

        internal static bool Unlink(SafeFileHandle file, FileAttributes attributes, out string error)
        {
            bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
            uint disposition = readOnly ? 0x11u : 1u;
            if (SetFileInformationByHandle(file, readOnly ? 21 : 4, ref disposition, readOnly ? 4u : 1u))
            { error = null; return true; }
            error = ShellRecycle.Failure(new Win32Exception());
            return false;
        }

        internal static Stamp Review(FileTree tree, int node, string path, bool exactLocation = false)
        {
            if (!Safety.CanDelete(tree, node, path, out string reason)) throw new IOException(reason);
            using var handle = Open(tree, node, path, false, null, null, out var info, exactLocation: exactLocation);
            return new Stamp(info);
        }

        internal static Stamp ReviewFolderRoot(FileTree tree, string path)
        {
            if (tree.IsSet || !tree.IsDir(tree.Root) || ScanSet.IsDriveRoot(path) || tree.RootPath != path)
                throw new IOException("Choose a folder on a local drive.");
            using var handle = Open(tree, tree.Root, path, false, null, null, out var info, exactLocation: true);
            return new Stamp(info);
        }

        // The Shell recycles a folder as a unit. Check its entire current membership immediately before
        // handing it over, including names that arrived in subfolders after the top folder was reviewed.
        internal static void CheckRecycleContents(FileTree tree, int node, string path, CancellationToken stop = default, bool exactLocation = false)
        {
            if (!tree.IsDir(node) || tree.Has(node, NodeFlags.Junction)) return;
            var pending = new Stack<(int Node, string Path)>();
            var children = new Dictionary<string, int>(StringComparer.Ordinal);
            pending.Push((node, path));
            while (pending.Count != 0)
            {
                WorkPause.Point(stop);
                stop.ThrowIfCancellationRequested();
                var folder = pending.Pop();
                using var h = Open(tree, folder.Node, folder.Path, false, null, null, out _, listDirectory: true, exactLocation: exactLocation);
                var entries = Rename.FolderListing.List(h.DangerousGetHandle());
                if (entries == null) throw new IOException("Could not verify the contents of " + folder.Path);
                children.Clear();
                foreach (int child in tree.Children(folder.Node))
                    if (tree.Parent[child] == folder.Node && tree.IsAlive(child) && !tree.Has(child, NodeFlags.Virtual))
                        children.Add(tree.GetName(child), child);
                if (entries.Count != children.Count) throw new IOException(Changed);
                foreach (var entry in entries)
                {
                    if (!children.TryGetValue(entry.Name, out int child) || tree.IsDir(child) != entry.IsFolder ||
                        (entry.IsLink ? !tree.Has(child, NodeFlags.Reparse) : tree.Has(child, NodeFlags.Junction)) ||   // (as in Open)
                        tree.Has(child, NodeFlags.Metadata)) throw new IOException(Changed);
                    long expectedId = tree.IdentityOf(child);
                    if ((expectedId != 0 && entry.FileId != expectedId) || (!entry.IsFolder &&
                        ((tree.Modified[child] != 0 && tree.Modified[child] != entry.Modified) ||
                         (!tree.Has(child, NodeFlags.LinkDuplicate) && tree.Size[child] != entry.Size)))) throw new IOException(Changed);
                    if (entry.IsFolder && !tree.Has(child, NodeFlags.Junction))
                        pending.Push((child, Path.Combine(folder.Path, entry.Name)));
                }
            }
        }

        sealed class Folder
        {
            internal readonly int Node, End;
            internal int Next;
            internal readonly string Path;
            internal readonly SafeFileHandle Handle;
            internal readonly RawFiles.BY_HANDLE_FILE_INFORMATION Info;

            internal Folder(FileTree tree, int node, string path, SafeFileHandle handle, RawFiles.BY_HANDLE_FILE_INFORMATION info)
            {
                Node = node;
                Next = tree.ChildStart[node];
                End = Next + tree.ChildCount[node];
                Path = path;
                Handle = handle;
                Info = info;
            }
        }

        internal static FastDelete.Result Remove(FileTree tree, int node, string path, Stamp reviewed,
            FastDelete.Progress progress, CancellationToken stop, int threads, bool exactLocation = false, Action<int, string> eraseFile = null)
        {
            var result = new FastDelete.Result();
            bool Finish(SafeFileHandle handle, string name, RawFiles.BY_HANDLE_FILE_INFORMATION info)
            {
                WorkPause.Point(stop);   // (paused, the folders above stay open: nothing else can move them meanwhile)
                stop.ThrowIfCancellationRequested();
                if (!Unlink(handle, (FileAttributes)info.Attributes, out string error))
                { result.Error(name + ": " + error); return false; }
                long bytes = (info.Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0 ? -1 : ((long)info.SizeHigh << 32) | info.SizeLow;
                if (bytes < 0) Interlocked.Increment(ref progress.Dirs);
                else
                {
                    Interlocked.Increment(ref progress.Files);
                    Interlocked.Add(ref progress.Bytes, bytes);
                }
                progress.Removed?.Invoke(name, bytes);
                return true;
            }

            // Keep each ancestor open while working below it. An explicit stack also handles deeply nested folders.
            void Branch(int child, SafeFileHandle parent, string parentPath)
            {
                Stack<Folder> pending = null;
                try
                {
                    while (true)
                    {
                        WorkPause.Point(stop);
                        stop.ThrowIfCancellationRequested();
                        string leaf = tree.GetName(child);
                        string name = parentPath.TrimEnd('\\') + "\\" + leaf;
                        SafeFileHandle handle = null;
                        try
                        {
                            if (eraseFile != null && !tree.IsDir(child))
                            {
                                eraseFile(child, name);
                                Interlocked.Increment(ref progress.Files);
                                Interlocked.Add(ref progress.Bytes, tree.Size[child]);
                                progress.Removed?.Invoke(name, tree.Size[child]);
                            }
                            else
                            {
                                handle = Open(tree, child, name, true, parent, leaf, out var info);
                                if (tree.IsDir(child) && !tree.Has(child, NodeFlags.Junction) && tree.ChildCount[child] > 0)
                                {
                                    (pending ??= new Stack<Folder>()).Push(new Folder(tree, child, name, handle, info));
                                    handle = null; // the stack owns this directory until its children finish
                                }
                                else Finish(handle, name, info);
                            }
                        }
                        catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException ||
                            ex is System.Security.Cryptography.CryptographicException)
                        { result.Error(name + ": " + ShellRecycle.Failure(ex)); }
                        finally { handle?.Dispose(); }

                        while (true)
                        {
                            if (pending == null || pending.Count == 0) return;
                            var folder = pending.Peek();
                            if (folder.Next < folder.End)
                            {
                                child = tree.ChildList[folder.Next++];
                                if (tree.Parent[child] != folder.Node) continue;
                                parent = folder.Handle;
                                parentPath = folder.Path;
                                break;
                            }
                            Finish(folder.Handle, folder.Path, folder.Info);
                            pending.Pop().Handle.Dispose();
                        }
                    }
                }
                finally { if (pending != null) foreach (var folder in pending) folder.Handle.Dispose(); }
            }

            try
            {
                stop.ThrowIfCancellationRequested();
                using var file = Open(tree, node, path, true, null, null, out var info, exactLocation: exactLocation);
                if (!reviewed.Matches(new Stamp(info))) throw new IOException(Changed);
                if (tree.IsDir(node) && !tree.Has(node, NodeFlags.Junction))
                {
                    int first = tree.ChildStart[node], count = tree.ChildCount[node];
                    void Child(int i)
                    {
                        int child = tree.ChildList[first + i];
                        if (tree.Parent[child] == node) Branch(child, file, path);
                    }
                    if (threads > 1 && count > 1)
                        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = stop }, Child);
                    else for (int i = 0; i < count; i++) Child(i);
                }
                result.RootRemoved = Finish(file, path, info);
            }
            catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException)
            { result.Error(path + ": " + ShellRecycle.Failure(ex)); }
            catch (OperationCanceledException) { result.Cancelled = true; }
            return result;
        }
    }
}
