using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Duplicates;

namespace Spacetide.Core
{
    [System.Security.SuppressUnmanagedCodeSecurity]
    internal static partial class FileErasure
    {
        internal enum Method { Recycle, Delete, Zero, Random, ThreePass, SevenPass, Gutmann }
        internal const int MaxPasses = 35;
        internal const int BlockSize = 1024 * 1024 - 1; // whole three-byte patterns across block boundaries
        internal static int FixedPasses(Method method) => method switch
        {
            Method.ThreePass => 3, Method.SevenPass => 7, Method.Gutmann => 35, _ => 0
        };

        const uint DeleteAccess = 0x10000, GenericWrite = 0x40000000;

        internal sealed class Target
        {
            internal Target(string path, RawFiles.BY_HANDLE_FILE_INFORMATION info)
            {
                Path = path;
                Volume = info.VolumeSerialNumber;
                Id = ((long)info.IndexHigh << 32) | info.IndexLow;
                Bytes = ((long)info.SizeHigh << 32) | info.SizeLow;
                Modified = info.LastWriteTime;
                Created = info.CreationTime;
                FileCount = 1;
            }

            public string Path { get; }
            internal Target(string path, FileTree folder, ScannedDelete.Stamp stamp)
                : this(path, stamp, folder.Size[folder.Root], folder.Files[folder.Root], folder.Dirs[folder.Root])
            {
                Folder = folder;
            }

            internal Target(string path, ScannedDelete.Stamp stamp, long bytes, int files, int subfolders)
            {
                Path = path;
                Stamp = stamp;
                Bytes = bytes;
                FileCount = files;
                SubfolderCount = subfolders;
                IsFolder = true;
            }

            public string Name => System.IO.Path.GetFileName(Path);
            public string Size => Format.Bytes(Bytes);
            public bool IsFolder { get; }
            public string Contents => !IsFolder ? "File" : $"{FileCount:N0} {(FileCount == 1 ? "file" : "files")}, " +
                $"{SubfolderCount:N0} {(SubfolderCount == 1 ? "subfolder" : "subfolders")}";
            internal bool NeedsFolderReview => IsFolder && Folder == null;
            internal readonly int FileCount, SubfolderCount;
            internal readonly FileTree Folder;
            internal readonly ScannedDelete.Stamp Stamp;
            internal readonly long Id, Bytes, Modified, Created;
            internal readonly uint Volume;
            internal bool Same(Target other) => Volume == other.Volume && Id == other.Id && Created == other.Created &&
                Bytes == other.Bytes && Modified == other.Modified;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte disposition, uint length);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte[] buffer, uint length);

        internal static void CheckLocalPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' ||
                path[2] != '\\' || path.IndexOf(':', 2) >= 0 || path != System.IO.Path.GetFullPath(path) ||
                Native.GetDriveTypeW(path.Substring(0, 3)) is not (2 or 3))
                throw new IOException("Choose a location on a local drive.");
        }

        static SafeFileHandle Open(string path, uint access, uint sharing, bool folder = false)
        {
            if (path?.Length == 3) throw new IOException("Choose a file on a local drive.");
            CheckLocalPath(path);
            var h = Native.CreateFileW(@"\\?\" + path, access | Native.FILE_READ_ATTRIBUTES, sharing, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT | (folder ? Native.FILE_FLAG_BACKUP_SEMANTICS : 0), IntPtr.Zero);
            if (h.IsInvalid) { int error = Marshal.GetLastWin32Error(); h.Dispose(); throw new Win32Exception(error); }
            return h;
        }

        static Target Inspect(string path, SafeFileHandle h, out RawFiles.BY_HANDLE_FILE_INFORMATION info)
        {
            if (!RawFiles.GetFileInformationByHandle(h, out info)) throw new Win32Exception();
            if ((info.Attributes & (Native.FILE_ATTRIBUTE_DIRECTORY | Native.FILE_ATTRIBUTE_REPARSE_POINT |
                Native.FILE_ATTRIBUTE_SYSTEM | Native.FILE_ATTRIBUTE_OFFLINE | Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS |
                Native.FILE_ATTRIBUTE_RECALL_ON_OPEN)) != 0)
                throw new IOException("Only ordinary local files can be added. Folders, links, system files and cloud placeholders are skipped.");
            CheckOriginalLocation(path, h, "file");
            string why = Safety.WhyKept(path, false);
            if (why != null) throw new IOException(why);
            if ((info.IndexHigh | info.IndexLow) == 0) throw new IOException("The drive could not identify this file.");
            return new Target(path, info);
        }

        static void CheckOriginalLocation(string path, SafeFileHandle h, string kind)
        {
            var final = new StringBuilder(Math.Max(512, path.Length + 8));
            uint length = Native.GetFinalPathNameByHandleW(h, final, (uint)final.Capacity, 0);
            if (length == 0 || length >= final.Capacity || !string.Equals(final.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"The {kind}'s location could not be verified. Choose the {kind} at its original location.");
        }

        internal static Target Review(string path)
        {
            using var h = Open(path, 0, Native.FILE_SHARE_ALL);
            return Inspect(path, h, out _);
        }

        internal static bool MatchesScan(Target target, FileTree tree, int node)
        {
            long id = tree.IdentityOf(node);
            return (id == 0 || id == target.Id) && (tree.Has(node, NodeFlags.LinkDuplicate) || target.Bytes == tree.Size[node]) &&
                (tree.Modified[node] == 0 || tree.Modified[node] == target.Modified);
        }

        // A second stream would be unlinked without ever passing through our writer. Inspect the open file,
        // including its default stream name. An unsupported/oversized answer fails closed.
        static void CheckStreams(SafeFileHandle h)
        {
            var data = new byte[512];
            if (!GetFileInformationByHandleEx(h, 7, data, (uint)data.Length) ||
                BitConverter.ToUInt32(data, 0) != 0 || BitConverter.ToUInt32(data, 4) != 14 ||
                Encoding.Unicode.GetString(data, 24, 14) != "::$DATA")
                throw new IOException("Overwriting requires a file with one verified data stream. Extra streams or unsupported storage were found.");
        }

        internal sealed class Writer : IDisposable
        {
            readonly Method _method;
            readonly bool _verify;
            readonly int _passes;
            readonly byte[] _buffer, _readBack;
            readonly RandomNumberGenerator _random;

            internal Writer(Method method, int passes, bool verify = false)
            {
                if (method < Method.Delete || method > Method.Gutmann || passes < 1 || passes > MaxPasses ||
                    (FixedPasses(method) != 0 && passes != FixedPasses(method)))
                    throw new ArgumentException("Invalid deletion method or pass count.");
                _method = method;
                _verify = method != Method.Delete && (verify || method == Method.ThreePass);
                _passes = passes;
                if (method != Method.Delete) _buffer = new byte[BlockSize];
                if (_verify) _readBack = new byte[BlockSize];
                if (method >= Method.Random) _random = RandomNumberGenerator.Create();
            }

            public void Dispose() => _random?.Dispose();

            void Verify(FileStream stream, byte[] expected, CancellationToken stop, Action<long> progress)
            {
                stream.Position = 0;
                using var actual = SHA256.Create();
                int n;
                while ((n = stream.Read(_readBack, 0, _readBack.Length)) > 0)
                {
                    WorkPause.Point(stop);
                    stop.ThrowIfCancellationRequested();
                    actual.TransformBlock(_readBack, 0, n, null, 0);
                    progress(stream.Position);
                }
                actual.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var digest = actual.Hash;
                for (int i = 0; i < expected.Length; i++)
                    if (expected[i] != digest[i]) throw new IOException("The final overwrite did not pass read-back verification.");
            }

            internal void Remove(Target target, CancellationToken stop, Action<int, long> progress = null)
                => Remove(target.Path, target, null, 0, stop, progress);

            internal void RemoveFromScan(FileTree tree, int node, string path, CancellationToken stop)
                => Remove(path, null, tree, node, stop, null);

            void Remove(string path, Target target, FileTree tree, int node, CancellationToken stop, Action<int, long> progress)
            {
                WorkPause.Point(stop);   // between files
                stop.ThrowIfCancellationRequested();
                using var h = Open(path, DeleteAccess | (_buffer != null ? GenericWrite : 0) | (_verify ? Native.GENERIC_READ : 0), 0);
                var current = Inspect(path, h, out var info);
                if (tree == null ? !target.Same(current) : !MatchesScan(current, tree, node))
                    throw new IOException("The file changed since review. Remove it from the list and add it again.");
                if ((info.Attributes & Native.FILE_ATTRIBUTE_READONLY) != 0) throw new IOException("This file is read-only.");
                FileStream stream = null;
                bool wrote = false;
                try
                {
                    if (_buffer != null)
                    {
                        if (info.Links != 1) throw new IOException("Another hard link shares this file's contents.");
                        if ((info.Attributes & (Native.FILE_ATTRIBUTE_COMPRESSED | Native.FILE_ATTRIBUTE_SPARSE_FILE | Native.FILE_ATTRIBUTE_ENCRYPTED)) != 0)
                            throw new IOException("Sparse, compressed and encrypted files cannot be overwritten reliably.");
                        CheckStreams(h);
                        stream = new FileStream(h, _verify ? FileAccess.ReadWrite : FileAccess.Write, 4096, false);
                        int[] patterns = OverwritePatterns.For(_method, _passes, _random);
                        using var expected = _verify ? SHA256.Create() : null;
                        for (int pass = 1; pass <= _passes; pass++)
                        {
                            stream.Position = 0;
                            int pattern = patterns[pass - 1];
                            if (pattern >= 0 && _method != Method.Zero) OverwritePatterns.Fill(_buffer, pattern, (int)Math.Min(_buffer.Length, current.Bytes));
                            for (long offset = 0; offset < current.Bytes;)
                            {
                                WorkPause.Point(stop);   // between blocks: a paused overwrite keeps the file open, and nobody else can open it
                                stop.ThrowIfCancellationRequested();
                                int n = (int)Math.Min(_buffer.Length, current.Bytes - offset);
                                if (pattern < 0) _random.GetBytes(_buffer, 0, n);
                                if (_verify && pass == _passes) expected.TransformBlock(_buffer, 0, n, null, 0);
                                wrote = true;
                                stream.Write(_buffer, 0, n);
                                offset += n;
                                progress?.Invoke(pass, offset);
                            }
                            stream.Flush(true);
                        }
                        if (_verify)
                        {
                            expected.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                            Verify(stream, expected.Hash, stop, offset => progress?.Invoke(_passes + 1, offset));
                        }
                    }
                    stop.ThrowIfCancellationRequested();
                    byte disposition = 1;
                    if (!SetFileInformationByHandle(h, 4, ref disposition, 1)) throw new Win32Exception();
                }
                catch (Exception ex) when (wrote)
                {
                    throw new IOException("Overwriting started. The file may be partly or fully overwritten and still at its path. " + ex.Message, ex);
                }
                finally { stream?.Dispose(); }
            }
        }
    }
}
