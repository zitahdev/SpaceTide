using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core.Organize;

namespace Spacetide.Core.Rename
{
    /// <summary>
    /// Carries a <see cref="RenamePlan"/> out, as fast as Windows renames (measurements: docs/how-it-works.md).
    /// <list type="bullet">
    /// <item>Each folder is opened once; its files are then opened by their names alone, relative to it, and renamed
    /// in place - no path is walked down from the drive for every file.</item>
    /// <item>What was checked with separate questions before - still there? the same size? the new name still free? -
    /// is answered by the rename itself: opening the file fails when it is gone, its size is read from the open
    /// file, and Windows refuses a name that is taken (nothing is ever replaced).  Nothing can change between the
    /// check and the rename.</item>
    /// <item>Folders do not wait for each other: up to four are worked on at once.  (Several threads in one folder
    /// gain nothing: Windows changes a folder one rename at a time.)</item>
    /// <item>Every file renamed is written to the run's log right away, in the format of
    /// <see cref="OrganizeRun"/>, whose Undo puts the names back.</item>
    /// </list>
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static unsafe class RenameRun
    {
        internal const string DirectoryMarker = "\tdirectory";
        public enum Outcome { Done, Gone, Changed, Taken, InUse, Refused, NotThisWay }

        /// <summary>Tests: every rename the plain way (MoveFileEx), as on a file system that does not rename through a folder.</summary>
        internal static bool PlainOnlyForTests = false;

        /// <summary>Renames the files of the plan; returns the log written (null when nothing was renamed).  Each
        /// file's state becomes Renamed or Failed (with the reason in its note).</summary>
        public static string Apply(RenamePlan plan, string title, OrganizeRun.Progress progress, CancellationToken ct)
        {
            if (!plan.CanApply || ct.IsCancellationRequested) return null;
            var list = plan.List;
            var folders = new List<int>();
            for (int f = 0; f < plan.Order.Length; f++)
                if (plan.Order[f] != null) folders.Add(f);
            if (folders.Count == 0) return null;
            Directory.CreateDirectory(OrganizeRun.LogFolder);
            string file = OrganizeRun.NewLogFile(DateTime.Now);
            int written = 0;
            var utf8 = new UTF8Encoding(false);
            // no buffer of its own: a line reaches Windows as soon as its file is renamed, as OrganizeRun's do
            using (var log = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1))
            {
                var head = utf8.GetBytes("# " + title.Replace('\n', ' ') + "\r\n");
                log.Write(head, 0, head.Length);
                void InOneFolder(int f)
                {
                    var folder = list.Folders[f];
                    using var open = new OpenFolder();
                    foreach (int i in plan.Order[f])
                    {
                        WorkPause.Point(ct);   // between files
                        if (ct.IsCancellationRequested) return;
                        if (!RenamePlan.WillRename(plan.State[i])) continue;
                        string from = folder.PathOf(list.Name[i]), to = folder.PathOf(plan.NewName[i]);
                        progress.Current = from;
                        bool directory = list.IsDirectory(i);
                        var rules = IgnoredPaths.Current;
                        if (rules.Active && (rules.Block(from, directory) ?? rules.Block(to, directory)) is string reason)
                        {
                            plan.State[i] = FileState.Failed;
                            plan.Note[i] = reason;
                            Interlocked.Increment(ref progress.Failed);
                            continue;
                        }
                        long size = directory ? 0 : list.Size[i];
                        long modified = list.Modified[i], created = list.Created[i], fileId = list.FileId[i];
                        int error = 0;
                        var outcome = directory ? Outcome.NotThisWay :
                            open.Rename(folder.Path, list.Name[i], plan.NewName[i], size, modified, created, fileId, out error);
                        if (outcome == Outcome.NotThisWay) outcome = Plain(from, to, size, modified, created, fileId, out error, directory);
                        if (outcome == Outcome.Done)
                        {
                            var line = utf8.GetBytes("move\t" + from + "\t" + to + "\t" + size + "\t" + modified + "\t" + created + "\t" + fileId +
                                (directory ? DirectoryMarker : "") + "\r\n");
                            lock (log)
                            {
                                log.Write(line, 0, line.Length);
                                written++;
                            }
                            plan.State[i] = FileState.Renamed;
                            Interlocked.Increment(ref progress.Done);
                        }
                        else
                        {
                            plan.State[i] = FileState.Failed;
                            plan.Note[i] = Why(outcome, error);
                            Interlocked.Increment(ref progress.Failed);
                        }
                    }
                }
                var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
                if (folders.Count == 1) InOneFolder(folders[0]);
                else if (plan.DirectoriesReady == 0) Parallel.ForEach(folders, parallel, InOneFolder);
                else
                {
                    // Undo reads the journal backwards. Finish descendants before moving their containing directories.
                    foreach (var level in folders.GroupBy(f => list.Folders[f].Path.TrimEnd('\\').Count(c => c == '\\')).OrderByDescending(g => g.Key))
                    {
                        if (ct.IsCancellationRequested) break;
                        Parallel.ForEach(level, parallel, InOneFolder);
                    }
                }
            }
            if (written == 0)
            {
                try { File.Delete(file); } catch { }
                return null;
            }
            OrganizeRun.TrimHistory();
            return file;
        }

        /// <summary>Why a file was not renamed, in the words the preview uses.</summary>
        public static string Why(Outcome outcome, int win32Error)
        {
            switch (outcome)
            {
                case Outcome.Gone: return "it is no longer there";
                case Outcome.Changed: return "it changed since the preview or was replaced";
                case Outcome.Taken: return "something now has its new name";
                case Outcome.InUse: return "another program has it open";
                default: return OrganizeRun.Message(win32Error);
            }
        }

        /// <summary>
        /// The folders being renamed in, kept open from one file to the next.  A run works on one folder per thread;
        /// its log, read backwards by Undo, has the lines of up to four folders in turns - so the last few stay open
        /// rather than one being opened again for every line.
        /// </summary>
        internal sealed class OpenFolder : IDisposable
        {
            const int Most = 8;
            readonly Dictionary<string, IntPtr> _open = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
            readonly Queue<string> _oldest = new Queue<string>();

            /// <summary><see cref="InFolder"/> in <paramref name="folder"/>; <see cref="Outcome.NotThisWay"/> also when the folder cannot be opened.</summary>
            public Outcome Rename(string folder, string name, string newName, long size, long modified, long created, long fileId, out int win32Error)
            {
                win32Error = 0;
                if (!_open.TryGetValue(folder, out IntPtr handle))
                {
                    if (_oldest.Count >= Most)
                    {
                        string gone = _oldest.Dequeue();
                        if (_open[gone] != IntPtr.Zero) Native.NtClose(_open[gone]);
                        _open.Remove(gone);
                    }
                    handle = PlainOnlyForTests ? IntPtr.Zero : FolderListing.Open(folder);
                    _open[folder] = handle;
                    _oldest.Enqueue(folder);
                }
                if (handle == IntPtr.Zero) return Outcome.NotThisWay;
                var outcome = InFolder(handle, name, newName, size, modified, created, fileId, out win32Error);
                if (outcome == Outcome.NotThisWay)
                {
                    // this file system does not rename like that: the rest of the folder goes the plain way at once
                    Native.NtClose(handle);
                    _open[folder] = IntPtr.Zero;
                }
                return outcome;
            }

            public void Dispose()
            {
                foreach (var handle in _open.Values)
                    if (handle != IntPtr.Zero) Native.NtClose(handle);
                _open.Clear();
                _oldest.Clear();
            }
        }

        // ------------------------------------------------------------------ one file

        const uint DELETE = 0x00010000, FILE_NON_DIRECTORY_FILE = 0x40, FILE_WRITE_ATTRIBUTES = 0x100;
        const int FileNetworkOpenInformation = 34, FileRenameInformation = 10, FileBasicInformation = 4, FileBasicInfo = 0;
        const int STATUS_ACCESS_DENIED = unchecked((int)0xC0000022);
        const int STATUS_OBJECT_NAME_NOT_FOUND = unchecked((int)0xC0000034), STATUS_OBJECT_PATH_NOT_FOUND = unchecked((int)0xC000003A),
                  STATUS_OBJECT_NAME_COLLISION = unchecked((int)0xC0000035), STATUS_SHARING_VIOLATION = unchecked((int)0xC0000043),
                  STATUS_DELETE_PENDING = unchecked((int)0xC0000056), STATUS_FILE_IS_A_DIRECTORY = unchecked((int)0xC00000BA),
                  STATUS_INVALID_DEVICE_REQUEST = unchecked((int)0xC0000010), STATUS_NOT_IMPLEMENTED = unchecked((int)0xC0000002),
                  STATUS_NOT_SAME_DEVICE = unchecked((int)0xC00000D4);

        [DllImport("ntdll.dll")]
        static extern int NtSetInformationFile(IntPtr file, out Native.IO_STATUS_BLOCK io, void* info, uint length, int infoClass);

        [DllImport("ntdll.dll")]
        static extern int RtlNtStatusToDosError(int status);

        /// <summary>
        /// One file of an open folder gets a new name in that folder: opened by its name, its size compared with
        /// <paramref name="size"/> (below 0: any), renamed without replacing anything, closed.
        /// <see cref="Outcome.NotThisWay"/> when this file system does not rename like that (then: <see cref="Plain"/>).
        /// </summary>
        internal static Outcome InFolder(IntPtr folder, string name, string newName, long size, long modified, long created, long fileId, out int win32Error)
        {
            win32Error = 0;
            IntPtr h = IntPtr.Zero;
            int status = 0;
            // opened to set its times as well, to keep its creation time (KeepCreated); where that is not allowed, to
            // rename it alone
            bool keep = true;
            foreach (uint access in new[] { DELETE | Native.SYNCHRONIZE | Native.FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES, DELETE | Native.SYNCHRONIZE | Native.FILE_READ_ATTRIBUTES })
            {
                fixed (char* p = name)
                {
                    var us = new Native.UNICODE_STRING { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2), Buffer = (IntPtr)p };
                    var oa = new Native.OBJECT_ATTRIBUTES { Length = sizeof(Native.OBJECT_ATTRIBUTES), RootDirectory = folder, ObjectName = (IntPtr)(&us), Attributes = Native.OBJ_CASE_INSENSITIVE };
                    // a link is renamed itself (not what it points to), a cloud-only file is not downloaded
                    status = Native.NtOpenFile(out h, access, ref oa, out _, Native.FILE_SHARE_READ,
                        Native.FILE_SYNCHRONOUS_IO_NONALERT | Native.FILE_OPEN_FOR_BACKUP_INTENT | Native.FILE_OPEN_REPARSE_POINT | FILE_NON_DIRECTORY_FILE);
                }
                if (status != STATUS_ACCESS_DENIED || !keep) break;
                keep = false;
            }
            if (status != 0) return Of(status, out win32Error);
            try
            {
                long* info = stackalloc long[7];   // creation/access/write/change times, allocation, file size and attributes
                status = Native.NtQueryInformationFile(h, out _, info, 56, FileNetworkOpenInformation);
                if (size >= 0)
                {
                    if (status != 0) return Of(status, out win32Error);
                    if (fileId != 0 && Native.FileIdOf(h) != fileId || info[5] != size || modified > 0 && info[2] != modified || created > 0 && info[0] != created) return Outcome.Changed;
                }
                long createdBefore = status == 0 ? info[0] : 0;
                // FILE_RENAME_INFORMATION: replace (no), a folder to move to (none: it stays), then the name alone
                int nameAt = IntPtr.Size == 8 ? 20 : 12, bytes = newName.Length * 2;
                byte* rename = stackalloc byte[nameAt + bytes];
                for (int k = 0; k < nameAt; k++) rename[k] = 0;
                *(int*)(rename + nameAt - 4) = bytes;
                fixed (char* to = newName) Buffer.MemoryCopy(to, rename + nameAt, bytes, bytes);
                status = NtSetInformationFile(h, out _, rename, (uint)(nameAt + bytes), FileRenameInformation);
                if (status != 0) return Of(status, out win32Error);
                // only where the new name brought another file's date with it: otherwise the file is left untouched
                if (keep && createdBefore > 0 && Native.NtQueryInformationFile(h, out _, info, 56, FileNetworkOpenInformation) == 0 && info[0] != createdBefore)
                {
                    long* basic = stackalloc long[5];
                    KeepCreated(basic, createdBefore);
                    NtSetInformationFile(h, out _, basic, 40, FileBasicInformation);
                }
                return Outcome.Done;
            }
            finally { Native.NtClose(h); }
        }

        /// <summary>
        /// Fills FILE_BASIC_INFORMATION to put back a renamed file's own creation time and leave the rest as it is (a
        /// time of 0 and attributes of 0 change nothing).  Windows keeps the creation time of a name that was just
        /// renamed away or deleted for 15 seconds, and gives it to the next file that takes that name ("tunnelling"):
        /// in a chain of renames (2 to 3, then 1 to 2) the files would swap creation dates, and Undo, which knows each
        /// file by its creation time too, would take them for other files and leave them where they are.
        /// </summary>
        internal static void KeepCreated(long* basic, long created)
        {
            for (int k = 0; k < 5; k++) basic[k] = 0;
            basic[0] = created;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, int kind, void* buffer, uint size);

        static Outcome Of(int status, out int win32Error)
        {
            win32Error = 0;
            switch (status)
            {
                case STATUS_OBJECT_NAME_NOT_FOUND: case STATUS_OBJECT_PATH_NOT_FOUND: case STATUS_DELETE_PENDING: case STATUS_FILE_IS_A_DIRECTORY: return Outcome.Gone;
                case STATUS_OBJECT_NAME_COLLISION: return Outcome.Taken;
                case STATUS_SHARING_VIOLATION: return Outcome.InUse;
                case Native.STATUS_NOT_SUPPORTED: case Native.STATUS_INVALID_PARAMETER: case Native.STATUS_INVALID_INFO_CLASS:
                case STATUS_INVALID_DEVICE_REQUEST: case STATUS_NOT_IMPLEMENTED: case STATUS_NOT_SAME_DEVICE: return Outcome.NotThisWay;
                default:
                    win32Error = RtlNtStatusToDosError(status);
                    return Outcome.Refused;
            }
        }

        internal static bool RenameHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, string to)
        {
            string target = Organizer.Long(to);
            int nameAt = IntPtr.Size == 8 ? 20 : 12;
            var buffer = new byte[nameAt + target.Length * 2 + 2];
            fixed (byte* rename = buffer)
            fixed (char* name = target)
            {
                *(int*)(rename + nameAt - 4) = target.Length * 2;
                Buffer.MemoryCopy(name, rename + nameAt, target.Length * 2, target.Length * 2);
                return SetFileInformationByHandle(handle, 3, rename, (uint)buffer.Length);
            }
        }

        /// <summary>Open by full path and rename the verified handle, without replacement.</summary>
        internal static Outcome Plain(string from, string to, long size, long modified, long created, long fileId, out int win32Error,
            bool directory = false) => Plain(from, to, size, modified, created, fileId, out win32Error, out _, directory);

        internal static Outcome Plain(string from, string to, long size, long modified, long created, long fileId, out int win32Error,
            out Organizer.BY_HANDLE_FILE_INFORMATION moved, bool directory = false)
        {
            win32Error = 0;
            moved = default;
            // opened to set its times as well, to keep its creation time (KeepCreated); where that is not allowed, to rename it alone
            bool keep = true;
            string original = Organizer.Long(from);
            uint flags = Native.FILE_FLAG_OPEN_REPARSE_POINT | (directory ? Native.FILE_FLAG_BACKUP_SEMANTICS : 0);
            var handle = Native.CreateFileW(original, DELETE | Native.FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES, Native.FILE_SHARE_READ,
                IntPtr.Zero, Native.OPEN_EXISTING, flags, IntPtr.Zero);
            if (handle.IsInvalid && Marshal.GetLastWin32Error() == 5)
            {
                handle.Dispose();
                keep = false;
                handle = Native.CreateFileW(original, DELETE | Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ,
                    IntPtr.Zero, Native.OPEN_EXISTING, flags, IntPtr.Zero);
            }
            using var opened = handle;
            if (!handle.IsInvalid)
            {
                if (!Organizer.GetFileInformationByHandle(handle, out var info))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return Outcome.Refused;
                }
                if (directory != ((info.Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) ||
                    fileId != 0 && fileId != (((long)info.IndexHigh << 32) | info.IndexLow) ||
                    created > 0 && created != info.CreationTime ||
                    !directory && (size >= 0 && size != (((long)info.SizeHigh << 32) | info.SizeLow) || modified > 0 && modified != info.LastWriteTime))
                    return Outcome.Changed;
                if (directory)
                {
                    if (fileId == 0 && created == 0) return Outcome.Changed;
                    if ((info.Attributes & (Native.FILE_ATTRIBUTE_REPARSE_POINT | Native.FILE_ATTRIBUTE_OFFLINE |
                        Native.FILE_ATTRIBUTE_SYSTEM | Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | Native.FILE_ATTRIBUTE_RECALL_ON_OPEN)) != 0)
                        return Outcome.Changed;
                    var final = new StringBuilder(Math.Max(512, original.Length + 16));
                    uint n = Native.GetFinalPathNameByHandleW(handle, final, (uint)final.Capacity, 0);
                    if (n == 0 || n >= final.Capacity || !string.Equals(original, final.ToString(), StringComparison.OrdinalIgnoreCase))
                        return Outcome.Changed;
                    if (Safety.CannotRenameFolder(from) != null || Safety.CannotRenameFolder(to) != null)
                    { win32Error = 5; return Outcome.Refused; }
                }
                if (RenameHandle(handle, to))
                {
                    moved = info;
                    // only where the new name brought another file's date with it: otherwise the file is left untouched
                    if (Organizer.GetFileInformationByHandle(handle, out var renamed))
                    {
                        moved = renamed;
                        if (keep && info.CreationTime > 0 && renamed.CreationTime != info.CreationTime)
                        {
                            long* basic = stackalloc long[5];
                            KeepCreated(basic, info.CreationTime);
                            if (SetFileInformationByHandle(handle, FileBasicInfo, basic, 40)) moved.CreationTime = info.CreationTime;
                        }
                    }
                    return Outcome.Done;
                }
            }
            win32Error = Marshal.GetLastWin32Error();
            switch (win32Error)
            {
                case 2: case 3: return Outcome.Gone;        // file or path not found
                case 80: case 183: return Outcome.Taken;    // file exists, already exists
                case 32: return Outcome.InUse;              // sharing violation
                default: return Outcome.Refused;
            }
        }
    }
}
