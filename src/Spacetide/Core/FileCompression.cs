using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Duplicates;

namespace Spacetide.Core
{
    // Work only on files present in the reviewed snapshot. A new file in a selected folder
    // must never be pulled into a batch by a wildcard or a second directory walk.
    [System.Security.SuppressUnmanagedCodeSecurity]
    internal static unsafe class FileCompression
    {
        internal enum Mode { Ntfs, Xpress4K, Xpress8K, Xpress16K, Lzx, Remove, Sparse }

        internal sealed class Plan
        {
            internal readonly FileTree Tree;
            internal readonly int Version;
            internal readonly List<int> Files = new List<int>();
            internal long Bytes;
            internal int Skipped;
            internal Plan(FileTree tree) { Tree = tree; Version = tree.Version; }
        }

        const NodeFlags Excluded = NodeFlags.Metadata | NodeFlags.Virtual | NodeFlags.Junction | NodeFlags.Deleted |
            NodeFlags.System | NodeFlags.Encrypted | NodeFlags.Offline | NodeFlags.ReadOnly | NodeFlags.HardLink | NodeFlags.LinkDuplicate;

        internal static string Restriction(FileTree tree, int node)
        {
            if (tree.LiveSession != null) return "Wait for the scan to finish.";
            if ((uint)node >= (uint)tree.Count || !tree.IsAlive(node) || tree.Has(node, NodeFlags.Virtual | NodeFlags.Metadata))
                return "Select an item in the current scan.";
            string path = tree.GetPath(node);
            if (path.Length <= 3 || path[1] != ':' || path[2] != '\\') return "Choose files or a folder on a local NTFS drive.";
            if (tree.Has(node, NodeFlags.Junction | NodeFlags.Offline)) return "Links and online-only items are skipped.";
            if (!tree.IsDir(node) && tree.Has(node, Excluded)) return "Protected, read-only, encrypted and hard-linked files are skipped.";
            return Safety.CannotRenameFile(path);
        }

        internal static Plan Review(FileTree tree, IList<int> selected, bool recurse, CancellationToken token)
        {
            var plan = new Plan(tree);
            var roots = new HashSet<int>();
            foreach (int node in selected)
            {
                token.ThrowIfCancellationRequested();
                if (Restriction(tree, node) is string why)
                {
                    if (selected.Count == 1) throw new IOException(why);
                    plan.Skipped++;
                }
                else roots.Add(node);
            }
            var pending = new Stack<int>();
            foreach (int node in roots)
            {
                token.ThrowIfCancellationRequested();
                bool covered = false;
                if (roots.Count > 1 && node != tree.Root)
                    for (int p = tree.Parent[node]; p >= 0; p = tree.Parent[p])
                    {
                        if (roots.Contains(p) && (recurse || !tree.IsDir(node) && p == tree.Parent[node])) { covered = true; break; }
                        if (p == tree.Root || !recurse) break;
                    }
                if (!covered) pending.Push(node);
            }
            void Add(int id)
            {
                if (tree.Has(id, Excluded) || tree.Size[id] == 0) { plan.Skipped++; return; }
                plan.Files.Add(id);
                plan.Bytes += tree.Size[id];
            }
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                int n = pending.Pop();
                if (!tree.IsDir(n)) { Add(n); continue; }
                foreach (int child in tree.Children(n))
                {
                    token.ThrowIfCancellationRequested();
                    if (!tree.IsDir(child)) Add(child);
                    else if (recurse && !tree.Has(child, NodeFlags.Virtual | NodeFlags.Junction | NodeFlags.Offline | NodeFlags.System))
                        pending.Push(child);
                }
            }
            return plan;
        }

        internal sealed class Result
        {
            internal volatile int Done;
            internal int Changed, Skipped, Failed;
            internal long CheckedBytes;
            internal long Released;
            internal bool Stopped, Touched;
            internal volatile string Current;
            internal readonly List<string> Notes = new List<string>();

            internal void Note(string path, string text)
            {
                if (Notes.Count < 20) Notes.Add(path + "   " + text);
            }
        }

        // Use a single sequential stream for sparse reads. Windows does the compression on the file handle.
        internal static void Run(Plan plan, Mode mode, Result result, CancellationToken token)
        {
            var tree = plan.Tree;
            byte[] buffer = null;
            foreach (int node in plan.Files)
            {
                if (token.IsCancellationRequested) { result.Stopped = true; break; }
                if (tree.Version != plan.Version)
                {
                    result.Stopped = true;
                    result.Notes.Insert(0, "The scan changed. Select the items again.");
                    break;
                }
                string path = tree.GetPath(node);
                result.Current = path;
                try
                {
                    string skip = Apply(tree, node, path, mode, result, ref buffer, token);
                    if (skip == null) result.Changed++;
                    else { result.Skipped++; result.Note(path, skip); }
                }
                catch (OperationCanceledException) { result.Stopped = true; break; }
                catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException ||
                    ex is ArgumentException || ex is NotSupportedException || ex is COMException)
                {
                    result.Failed++;
                    result.Note(path, ex.Message);
                }
                result.Done++;
            }
        }

        const uint SetCompression = 0x9C040, GetBacking = 0x90310, RemoveBacking = 0x90314;
        const uint SetSparse = 0x900C4, SetZeroData = 0x980C8;
        const uint UnsafeAttributes = Native.FILE_ATTRIBUTE_DIRECTORY | Native.FILE_ATTRIBUTE_SYSTEM | Native.FILE_ATTRIBUTE_OFFLINE |
            Native.FILE_ATTRIBUTE_ENCRYPTED | Native.FILE_ATTRIBUTE_READONLY | Native.FILE_ATTRIBUTE_RECALL_ON_OPEN |
            Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeInformationByHandleW(SafeFileHandle h, IntPtr label, uint length, IntPtr serial,
            IntPtr maxName, IntPtr flags, StringBuilder fileSystem, uint capacity);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, void* data, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeFileHandle ReOpenFile(SafeFileHandle handle, uint access, uint share, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFilePointerEx(SafeFileHandle handle, long position, IntPtr result, int origin);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wofutil.dll", ExactSpelling = true)]
        static extern int WofSetFileDataLocation(SafeFileHandle h, uint provider, uint* info, uint length);

        static void Control(SafeFileHandle file, uint code, void* input = null, uint size = 0)
        {
            if (!Native.DeviceIoControl(file, code, input, size, null, 0, out _, IntPtr.Zero)) throw new Win32Exception();
        }

        static long Allocation(SafeFileHandle h)
        {
            long* info = stackalloc long[3];
            if (!GetFileInformationByHandleEx(h, 1, info, 24)) throw new Win32Exception();
            return info[0];
        }

        static bool FileBacked(SafeFileHandle h)
        {
            uint* info = stackalloc uint[16];
            if (Native.DeviceIoControl(h, GetBacking, null, 0, info, 64, out uint returned, IntPtr.Zero))
            {
                if (returned < 8 || info[1] != 2) throw new IOException("This file is managed by another storage provider.");
                return true;
            }
            int error = Marshal.GetLastWin32Error();
            if (error == 342) return false; // ERROR_OBJECT_NOT_EXTERNALLY_BACKED
            throw new Win32Exception(error);
        }

        static string Apply(FileTree tree, int node, string path, Mode mode, Result result, ref byte[] buffer, CancellationToken token)
        {
            FileErasure.CheckLocalPath(path);
            if (Safety.CannotRenameFile(path) is string why) return why;
            // Merely asking for data-write access expands a WOF file. Pin the name with an attributes-only
            // handle and identify the provider first. ReOpenFile then addresses exactly that file, exclusively.
            using var pin = Native.CreateFileW(RawFiles.LongPath(path), Native.FILE_READ_ATTRIBUTES,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (pin.IsInvalid || !RawFiles.GetFileInformationByHandle(pin, out var info)) throw new Win32Exception();
            long id = ((long)info.IndexHigh << 32) | info.IndexLow;
            long expected = tree.Source.IdentityOf(node);
            long length = ((long)info.SizeHigh << 32) | info.SizeLow;
            if (id == 0 || expected != 0 && id != expected || length != tree.Size[node] ||
                tree.Modified[node] == 0 || tree.Modified[node] != info.LastWriteTime)
                throw new IOException("File changed since the scan. Refresh and try again.");
            if (info.Links != 1 || (info.Attributes & UnsafeAttributes) != 0) return "Protected, linked or unavailable file.";
            ScannedDelete.CheckLocation(tree, node, path, pin, exactLocation: true);
            var fs = new StringBuilder(32);
            if (!GetVolumeInformationByHandleW(pin, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, fs, 32)) throw new Win32Exception();
            if (!string.Equals(fs.ToString(), "NTFS", StringComparison.OrdinalIgnoreCase)) return "Requires NTFS.";
            bool wof = FileBacked(pin);
            if ((info.Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 && !wof) return "Reparse point.";
            bool ntfs = (info.Attributes & Native.FILE_ATTRIBUTE_COMPRESSED) != 0;
            if (mode == Mode.Remove && !wof && !ntfs) return "Already uncompressed.";
            if (mode != Mode.Remove && (wof || ntfs)) return "Already compressed. Remove compression before changing methods.";
            if (mode != Mode.Remove && (info.Attributes & Native.FILE_ATTRIBUTE_SPARSE_FILE) != 0) return "Already sparse.";
            const uint WriteAttributes = 0x100;
            using var h = ReOpenFile(pin, Native.GENERIC_READ | (wof ? WriteAttributes : Native.GENERIC_WRITE), 0,
                Native.FILE_FLAG_OPEN_REPARSE_POINT | Native.FILE_FLAG_SEQUENTIAL_SCAN);
            if (h.IsInvalid || !RawFiles.GetFileInformationByHandle(h, out var current)) throw new Win32Exception();
            if (!new ScannedDelete.Stamp(info).Matches(new ScannedDelete.Stamp(current)) ||
                current.Links != 1 || current.Attributes != info.Attributes || wof != FileBacked(h))
                throw new IOException("The file changed during review.");
            long before = Allocation(h);
            token.ThrowIfCancellationRequested();
            if (mode == Mode.Sparse)
            {
                if (!Sparsify(h, length, result, ref buffer, token)) return "No full 64 KB blocks of zeros.";
            }
            else if (mode == Mode.Remove && wof)
                Control(h, RemoveBacking);
            else if (mode == Mode.Ntfs || mode == Mode.Remove)
            {
                ushort format = (ushort)(mode == Mode.Ntfs ? 2 : 0);
                Control(h, SetCompression, &format, 2);
            }
            else
            {
                uint* settings = stackalloc uint[2];
                settings[0] = mode switch { Mode.Xpress4K => 0u, Mode.Lzx => 1u, Mode.Xpress8K => 2u, Mode.Xpress16K => 3u,
                    _ => throw new ArgumentOutOfRangeException(nameof(mode)) };
                settings[1] = 0;
                int hr = WofSetFileDataLocation(h, 2, settings, 8);
                if (hr == unchecked((int)0x80070158)) return "Compression would not save space.";
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            }
            result.Touched = true;
            h.Dispose();
            result.Released += before - Allocation(pin);
            return null;
        }

        // Only whole, aligned 64 KiB blocks read as zeros through the exclusive handle may be deallocated.
        // Leave the sparse attribute alone if no such range exists, and never touch a partial final block.
        static bool Sparsify(SafeFileHandle h, long length, Result result, ref byte[] buffer, CancellationToken token)
        {
            const int block = 64 * 1024;
            buffer ??= new byte[1024 * 1024];
            bool sparse = false;
            long* range = stackalloc long[2];
            fixed (byte* data = buffer)
            {
                for (long at = 0; at <= length - block;)
                {
                    token.ThrowIfCancellationRequested();
                    int size = (int)Math.Min(buffer.Length, (length - at) / block * block);
                    if (!SetFilePointerEx(h, at, IntPtr.Zero, 0)) throw new Win32Exception();
                    if (!Native.ReadFile(h, data, (uint)size, out uint read, null)) throw new Win32Exception();
                    if (read != size) throw new IOException("Incomplete read. Stopped checking this file.");
                    for (int start = 0; start < size;)
                    {
                        int end = start;
                        while (end < size && Empty((ulong*)(data + end), block / 8)) end += block;
                        if (end > start)
                        {
                            if (!sparse) { Control(h, SetSparse); sparse = result.Touched = true; }
                            range[0] = at + start;
                            range[1] = at + end;
                            Control(h, SetZeroData, range, 16);
                        }
                        start = end + block;
                    }
                    at += size;
                    Interlocked.Add(ref result.CheckedBytes, size);
                }
            }
            return sparse;
        }

        static bool Empty(ulong* p, int words)
        {
            for (int i = 0; i < words; i += 4)
                if ((p[i] | p[i + 1] | p[i + 2] | p[i + 3]) != 0) return false;
            return true;
        }
    }
}
