using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Duplicates;

namespace Spacetide.Core.Organize
{
    public static partial class OrganizeRun
    {
        sealed class CopyStaging : IDisposable
        {
            string _parent, _folder;

            internal string For(string destination)
            {
                string parent = Path.GetDirectoryName(destination);
                if (!string.Equals(parent, _parent, StringComparison.Ordinal))
                {
                    Dispose();
                    string folder = Path.Combine(parent, ".spacetide-" + Guid.NewGuid().ToString("N") + ".spacetide-part");
                    if (!CreateDirectoryW(Organizer.Long(folder), IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    _parent = parent;
                    _folder = folder;
                }
                return Path.Combine(_folder, Guid.NewGuid().ToString("N"));
            }

            public void Dispose()
            {
                if (_folder == null) return;
                try { Directory.Delete(Organizer.Long(_folder)); } catch { }
                _parent = _folder = null;
            }
        }

        /// <summary>Copies to a temporary name next to the target, compares, renames, then removes the original.  Returns
        /// null when all of that worked, or a note when the copy is in place but the original could not be removed.</summary>
        static string CopyAcross(Step st, Progress progress, CopyStaging staging, CancellationToken ct,
            Action prepareFolders, Action<Organizer.BY_HANDLE_FILE_INFORMATION> record, out string error)
        {
            error = null;
            ct.ThrowIfCancellationRequested();
            string source = Organizer.Long(st.From.Path);
            // Keep writers and other moves out until the verified copy has a name and an undo record.
            using var original = Native.CreateFileW(source, DeleteAccess | Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (original.IsInvalid || !Organizer.GetFileInformationByHandle(original, out var info))
            {
                error = "the original could not be held for the move: " + Message(Marshal.GetLastWin32Error());
                return null;
            }
            const uint special = Native.FILE_ATTRIBUTE_REPARSE_POINT | Native.FILE_ATTRIBUTE_OFFLINE |
                Native.FILE_ATTRIBUTE_RECALL_ON_OPEN | Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;
            if (info.Links > 1 || (info.Attributes & special) != 0)
            {
                error = "a link or specially stored file cannot be moved to another drive";
                return null;
            }
            const uint systemFile = Native.FILE_ATTRIBUTE_HIDDEN | Native.FILE_ATTRIBUTE_SYSTEM;
            if ((info.Attributes & systemFile) == systemFile)
            {
                error = "it is now a hidden system file";
                return null;
            }
            long size = ((long)info.SizeHigh << 32) | info.SizeLow;
            if (size != st.From.Size || st.From.FileId != 0 && st.From.FileId != (((long)info.IndexHigh << 32) | info.IndexLow) ||
                st.From.Created > 0 && st.From.Created != info.CreationTime || st.From.Modified > 0 && info.LastWriteTime != st.From.Modified)
            {
                error = "the original changed since the preview";
                return null;
            }
            prepareFolders?.Invoke();
            string tmp = staging.For(st.To);
            string tempPath = Organizer.Long(tmp);
            long before = progress.Bytes;
            long stagedId = 0;
            CopyProgressRoutine onProgress = (total, done, sTotal, sDone, stream, reason, src, dst, data) =>
            {
                if (stagedId == 0) stagedId = Native.FileIdOf(dst);
                Interlocked.Exchange(ref progress.Bytes, before + done);
                WorkPause.Point(ct);   // Windows asks after each piece it copied: a paused copy waits here, half done
                return ct.IsCancellationRequested ? PROGRESS_CANCEL : PROGRESS_CONTINUE;
            };
            int cancel = 0;
            bool published = false;
            try
            {
                if (!CopyFileExW(source, tempPath, onProgress, IntPtr.Zero, ref cancel, COPY_FILE_FAIL_IF_EXISTS))
                {
                    int err = Marshal.GetLastWin32Error();
                    ct.ThrowIfCancellationRequested();
                    error = "it could not be copied: " + Message(err);
                    return null;
                }
#if TESTS
                AfterCopyForTests?.Invoke();
#endif
                // On the drive, not only in Windows' file cache, before the original goes: a crash, a power cut or a
                // pulled USB drive must not leave a cut-short copy as the only one. A read-only file's copy is read-only
                // too and cannot be opened to write, so the flag is lifted while it is flushed.
                const uint GenericWrite = 0x40000000, Settable = 0x3127, Normal = 0x80;
                uint attributes = GetFileAttributesW(tempPath);
                bool readOnly = attributes != uint.MaxValue && (attributes & Native.FILE_ATTRIBUTE_READONLY) != 0;
                uint writable = attributes & Settable & ~Native.FILE_ATTRIBUTE_READONLY;
                if (readOnly && !SetFileAttributesW(tempPath, writable == 0 ? Normal : writable))
                {
                    error = "the copy could not be opened to write it through to the drive (" + Message(Marshal.GetLastWin32Error()) + ") - the original is untouched";
                    return null;
                }
                bool flushed;
                int flushError = 0;
                using (var written = Native.CreateFileW(tempPath, GenericWrite, Native.FILE_SHARE_READ,
                    IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
                {
                    flushed = !written.IsInvalid && FlushFileBuffers(written);
                    if (!flushed) flushError = Marshal.GetLastWin32Error();
                }
                if (readOnly && !SetFileAttributesW(tempPath, attributes & Settable))
                {
                    error = "the copy could not be made read-only again (" + Message(Marshal.GetLastWin32Error()) + ") - the original is untouched";
                    return null;
                }
                if (!flushed)
                {
                    error = "the copy could not be written through to the drive (" + Message(flushError) + ") - the original is untouched";
                    return null;
                }
                const uint WriteAttributes = 0x100;
                using var copy = Native.CreateFileW(tempPath, DeleteAccess | WriteAttributes | Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ,
                    IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                string lost = null;
                if (copy.IsInvalid || !Organizer.GetFileInformationByHandle(copy, out var copied) ||
                    (stagedId != 0 && stagedId != (((long)copied.IndexHigh << 32) | copied.IndexLow)) ||
                    (copied.Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 || !SameContents(source, tempPath, ct, false, true, out lost))
                {
                    error = lost != null
                        ? "the drive it goes to cannot keep the data stored beside it (" + StreamName(lost) + ") - the original is untouched"
                        : "the copy did not read back the same - the original is untouched";
                    return null;
                }
                // CopyFileEx carries the last write time, but creates a new creation time on NTFS.
                if (!SetFileTime(copy, ref info.CreationTime, IntPtr.Zero, ref info.LastWriteTime) ||
                    !Organizer.GetFileInformationByHandle(copy, out copied))
                {
                    error = "the copy's timestamps could not be preserved: " + Message(Marshal.GetLastWin32Error());
                    return null;
                }
                ct.ThrowIfCancellationRequested();
                if (!Rename.RenameRun.RenameHandle(copy, st.To))
                {
                    error = "the copy could not be given its name: " + Message(Marshal.GetLastWin32Error());
                    return null;
                }
                // a name another file just left can hand its creation time to the next file that takes it (see
                // RenameRun.KeepCreated): the copy gets the original's again, the one its undo record holds
                if (Organizer.GetFileInformationByHandle(copy, out var named) && named.CreationTime != copied.CreationTime)
                    SetFileTime(copy, ref info.CreationTime, IntPtr.Zero, ref info.LastWriteTime);
                published = true;
#if TESTS
                BeforeCopyRecordForTests?.Invoke();
#endif
                record?.Invoke(copied);
                if (ScannedDelete.Unlink(original, (FileAttributes)info.Attributes, out string reason)) return null;
                return "copied, but the original could not be removed (" + reason + ") - both are there";
            }
            finally
            {
                if (!published && stagedId != 0) RemoveStagedFile(tempPath, stagedId);
            }
        }

        static void RemoveStagedFile(string path, long fileId)
        {
            using var h = Native.CreateFileW(path, DeleteAccess | Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (!h.IsInvalid && Organizer.GetFileInformationByHandle(h, out var info) &&
                fileId == (((long)info.IndexHigh << 32) | info.IndexLow))
                ScannedDelete.Unlink(h, (FileAttributes)info.Attributes, out _);
        }

        const int ErrorHandleEof = 38, ErrorInvalidParameter = 87;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetFileTime(SafeFileHandle handle, ref long creation, IntPtr accessed, ref long written);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FlushFileBuffers(SafeFileHandle handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetFileAttributesW(string path, uint attributes);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FindStreamData
        {
            public long Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
            public string Name;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstStreamW(string file, int level, out FindStreamData data, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FindNextStreamW(IntPtr handle, out FindStreamData data);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FindClose(IntPtr handle);

        internal static bool SameContents(string source, string copy, CancellationToken ct, bool streamsOnly = false) =>
            SameContents(source, copy, ct, streamsOnly, false, out _);

        /// <summary>
        /// The copy holds what the source does: its data, and every stream of data stored beside it.
        /// <para><paramref name="dropMarks"/>: a copy on a drive that keeps nothing beside a file's data (FAT32, exFAT)
        /// may lack Windows' marks of a download - "it came from the internet" (Zone.Identifier) and Edge's SmartScreen
        /// note - as a copy Windows itself makes there does; every browser download has one.  Any other stream such a
        /// copy lacks is data of the file's own: <paramref name="lost"/> names it, and the copy does not count.</para>
        /// </summary>
        internal static bool SameContents(string source, string copy, CancellationToken ct, bool streamsOnly, bool dropMarks, out string lost)
        {
            lost = null;
            ct.ThrowIfCancellationRequested();
            if (!streamsOnly && !DuplicateFinder.FilesEqual(source, copy, ct)) return false;
            IntPtr streams = FindFirstStreamW(source, 0, out var data, 0);
            if (streams == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ErrorHandleEof || error == ErrorInvalidParameter) return true;
                throw new Win32Exception(error);
            }
            try
            {
                DuplicateFinder.CopyVerifier verifier = null;
                do
                {
                    if (data.Name == "::$DATA") continue;
                    ct.ThrowIfCancellationRequested();
                    using var a = ReadStream(source + data.Name);
                    using var b = ReadStream(copy + data.Name);
                    if (b == null && a != null && dropMarks && !HoldsStreams(copy))
                    {
                        if (DownloadMark(data.Name)) continue;
                        lost = data.Name;
                        return false;
                    }
                    if (a == null || b == null || !(verifier ??= new DuplicateFinder.CopyVerifier()).EqualContents(a, b, ct)) return false;
                }
                while (FindNextStreamW(streams, out data));
                int error = Marshal.GetLastWin32Error();
                if (error != ErrorHandleEof) throw new Win32Exception(error);
                return true;
            }
            finally { FindClose(streams); }
        }

        /// <summary>The marks Windows and Edge put beside a downloaded file (":Zone.Identifier:$DATA" as streams are listed).</summary>
        static bool DownloadMark(string stream) =>
            string.Equals(stream, ":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(stream, ":SmartScreen:$DATA", StringComparison.OrdinalIgnoreCase);

        /// <summary>"notes" for ":notes:$DATA".</summary>
        static string StreamName(string stream)
        {
            string name = stream.TrimStart(':');
            int end = name.IndexOf(':');
            return end < 0 ? name : name.Substring(0, end);
        }

#if TESTS
        /// <summary>Tests: whether the drive of a path keeps streams beside a file (no FAT drive needed).</summary>
        internal static Func<string, bool> HoldsStreamsForTests;
#endif

        /// <summary>False for a drive that keeps nothing beside a file's data (FAT32, exFAT: its flags lack
        /// FILE_NAMED_STREAMS).  True when that cannot be told, so the copy is held to every stream.  Asked only when a
        /// copy lacks a stream its source has.</summary>
        static bool HoldsStreams(string path)
        {
#if TESTS
            if (HoldsStreamsForTests != null) return HoldsStreamsForTests(path);
#endif
            const uint FILE_NAMED_STREAMS = 0x00040000;
            var root = new System.Text.StringBuilder(1024);
            if (!Native.GetVolumePathNameW(path, root, root.Capacity)) return true;
            return !Native.GetVolumeInformationW(root.ToString(), null, 0, out _, out _, out uint flags, null, 0) || (flags & FILE_NAMED_STREAMS) != 0;
        }

        static FileStream ReadStream(string path)
        {
            const uint GenericRead = 0x80000000;
            var handle = Native.CreateFileW(path, GenericRead, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (!handle.IsInvalid) return new FileStream(handle, FileAccess.Read, 1);
            handle.Dispose();
            return null;
        }
    }
}
