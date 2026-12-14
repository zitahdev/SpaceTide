using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// Permanent deletion of large folder trees, done in parallel.
    ///
    /// Folders are processed level by level: every folder of a level is listed and emptied of files by several
    /// threads at once (one system call per file), then the folders themselves are removed deepest-first.
    /// Junctions, symbolic links and mount points are removed as links - what they point to is never touched -
    /// and read-only files are handled.  Progress is reported while it runs and it can be cancelled.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static class FastDelete
    {
        public sealed class Progress
        {
            public long Files, Bytes, Dirs;
            public int Errors;
            internal Action<string, long> Removed;
        }

        public sealed class Result
        {
            public long Files, Bytes, Dirs;
            public int Errors;
            public bool RootRemoved;
            public bool Cancelled;
            public readonly List<string> ErrorSamples = new List<string>();

            internal void Error(string msg)
            {
                Interlocked.Increment(ref Errors);
                lock (ErrorSamples)
                    if (ErrorSamples.Count < 12) ErrorSamples.Add(msg);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public long ftCreationTime, ftLastAccessTime, ftLastWriteTime;
            public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATA data, int searchOp, IntPtr filter, int flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATA data);

        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFileW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool RemoveDirectoryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetFileAttributesW(string path, uint attributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);

        const uint INVALID = 0xFFFFFFFF, ATTR_READONLY = 0x1, ATTR_DIRECTORY = 0x10, ATTR_REPARSE = 0x400, ATTR_NORMAL = 0x80;
        const int ERROR_ACCESS_DENIED = 5, ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3;

        static string Long(string p) => p.StartsWith(@"\\?\") ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;

        static string Win32Message(int code) => new System.ComponentModel.Win32Exception(code).Message;

        public static int DefaultThreads(string path)
        {
            try
            {
                var v = VolumeInfo.ForPath(path);
                if (v.SeekPenalty == true) return 2;
                if (v.Kind == DriveKind.Network) return 8;
            }
            catch { }
            return Math.Max(2, Math.Min(Environment.ProcessorCount, 8));
        }

        /// <summary>Deletes a file or folder tree permanently.</summary>
        public static Result Delete(string path, int threads, Progress progress, CancellationToken ct)
        {
            var r = new Result();
            if (ct.IsCancellationRequested) { r.Cancelled = true; return r; }
            progress = progress ?? new Progress();
            path = path.TrimEnd('\\');
            uint attr = GetFileAttributesW(Long(path));
            if (attr == INVALID)
            {
                int err = Marshal.GetLastWin32Error();
                r.RootRemoved = err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND;
                if (!r.RootRemoved) r.Error(path + ": " + Win32Message(err));
                return r;
            }
            if ((attr & ATTR_DIRECTORY) == 0)
            {
                long size = 0;
                try { size = new System.IO.FileInfo(Long(path)).Length; } catch { }
                if (DeleteOneFile(path, attr, r, progress, size))
                {
                    r.Files = 1;
                    r.Bytes = size;
                    r.RootRemoved = true;
                    Interlocked.Increment(ref progress.Files);   // the progress is of all that was deleted, a single file too
                    Interlocked.Add(ref progress.Bytes, size);
                }
                return r;
            }
            if ((attr & ATTR_REPARSE) != 0)
            {
                // the root itself is a link: remove the link only
                r.RootRemoved = RemoveDirectoryW(Long(path));
                if (r.RootRemoved) progress.Removed?.Invoke(path, -1);
                else r.Error(path + ": " + Win32Message(Marshal.GetLastWin32Error()));
                return r;
            }

            var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads), CancellationToken = ct };
            var levels = new List<List<string>> { new List<string> { path } };
            try
            {
                // Phase 1: empty every folder of its files, one level at a time.
                var level = levels[0];
                while (level.Count > 0)
                {
                    var next = new ConcurrentBag<string>();
                    Parallel.ForEach(level, opts, dir => EmptyFolder(dir, next, r, progress, ct));
                    level = next.ToList();
                    if (level.Count > 0) levels.Add(level);
                }
                // Phase 2: remove the (now empty) folders, deepest level first.
                for (int i = levels.Count - 1; i >= 1; i--)
                    Parallel.ForEach(levels[i], opts, dir =>
                    {
                        WorkPause.Point(ct);
                        if (!ct.IsCancellationRequested) RemoveFolder(dir, r, progress);
                    });
            }
            catch (OperationCanceledException)
            {
                r.Cancelled = true;
            }
            if (!r.Cancelled) r.RootRemoved = RemoveFolder(path, r, progress);
            r.Files = Interlocked.Read(ref progress.Files);
            r.Bytes = Interlocked.Read(ref progress.Bytes);
            r.Dirs = Interlocked.Read(ref progress.Dirs);
            return r;
        }

        /// <summary>
        /// Deletes several files and folder trees permanently as one job: one progress, one result (its counts are the
        /// progress's, so give it one of its own).  Something that is already gone counts as done.  Stopping it leaves
        /// what was not reached yet where it is.
        /// The items of a drive are deleted on as many threads at once as one folder's files are (a folder tree on its
        /// own threads as well): a list of single files - what Search or Duplicates hands over - went one file after
        /// the other before, three calls into Windows each.
        /// </summary>
        public static Result Delete(IList<string> paths, Progress progress, CancellationToken ct)
        {
            var all = new Result { RootRemoved = true };
            progress = progress ?? new Progress();
            // the drives in the order they come first, each with its items in their order
            var drives = new List<List<string>>();
            var byDrive = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string drive = System.IO.Path.GetPathRoot(path) ?? "";
                if (!byDrive.TryGetValue(drive, out var list)) drives.Add(byDrive[drive] = list = new List<string>());
                list.Add(path);
            }
            int removedAll = 1;
            foreach (var list in drives)
            {
                if (ct.IsCancellationRequested) all.Cancelled = true;
                if (all.Cancelled) break;
                int n = DefaultThreads(list[0]);       // asked once for each drive, not for each file
                try
                {
                    Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = n, CancellationToken = ct }, (path, state) =>
                    {
                        var r = Delete(path, n, progress, ct);
                        if (!r.RootRemoved) Interlocked.Exchange(ref removedAll, 0);
                        foreach (string sample in r.ErrorSamples) all.Error(sample);
                        Interlocked.Add(ref all.Errors, r.Errors - r.ErrorSamples.Count);
                        if (r.Cancelled)
                        {
                            all.Cancelled = true;
                            state.Stop();
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    all.Cancelled = true;
                }
            }
            all.RootRemoved = removedAll == 1;
            if (all.Cancelled) all.RootRemoved = false;
            all.Files = Interlocked.Read(ref progress.Files);
            all.Bytes = Interlocked.Read(ref progress.Bytes);
            all.Dirs = Interlocked.Read(ref progress.Dirs);
            return all;
        }

        static void EmptyFolder(string dir, ConcurrentBag<string> subdirs, Result r, Progress p, CancellationToken ct)
        {
            IntPtr h = FindFirstFileExW(Long(dir) + @"\*", 1 /* basic */, out var fd, 0, IntPtr.Zero, 2 /* large fetch */);
            if (h == new IntPtr(-1))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_FILE_NOT_FOUND && err != ERROR_PATH_NOT_FOUND) r.Error(dir + ": " + Win32Message(err));
                return;
            }
            try
            {
                do
                {
                    WorkPause.Point(ct);
                    ct.ThrowIfCancellationRequested();
                    string name = fd.cFileName;
                    if (name == "." || name == "..") continue;
                    string full = dir + "\\" + name;
                    if ((fd.dwFileAttributes & ATTR_DIRECTORY) != 0)
                    {
                        if ((fd.dwFileAttributes & ATTR_REPARSE) != 0)
                        {
                            // junction / symbolic link / mount point: delete the link, never what it points to
                            if (RemoveDirectoryW(Long(full))) { Interlocked.Increment(ref p.Dirs); p.Removed?.Invoke(full, -1); }
                            else r.Error(full + ": " + Win32Message(Marshal.GetLastWin32Error()));
                        }
                        else subdirs.Add(full);
                        continue;
                    }
                    long size = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                    if (DeleteOneFile(full, fd.dwFileAttributes, r, p, size))
                    {
                        Interlocked.Increment(ref p.Files);
                        Interlocked.Add(ref p.Bytes, size);
                    }
                    else Interlocked.Increment(ref p.Errors);
                } while (FindNextFileW(h, out fd));
            }
            finally { FindClose(h); }
        }

        // Duplicates only removes files. A stale filename must never turn into a recursive folder deletion.
        internal static bool DeleteFile(string path, out string error)
        {
            string lp = Long(path);
            uint attr = GetFileAttributesW(lp);
            error = null;
            if (attr == INVALID) { error = Win32Message(Marshal.GetLastWin32Error()); return false; }
            if ((attr & ATTR_DIRECTORY) != 0) { error = "now a folder"; return false; }
            if ((attr & ATTR_READONLY) != 0) SetFileAttributesW(lp, attr & ~ATTR_READONLY);
            if (DeleteFileW(lp)) return true;
            error = Win32Message(Marshal.GetLastWin32Error());
            return false;
        }

        static bool DeleteOneFile(string path, uint attributes, Result r, Progress p, long size)
        {
            string lp = Long(path);
            if ((attributes & ATTR_READONLY) != 0) SetFileAttributesW(lp, ATTR_NORMAL);
            if (DeleteFileW(lp)) { p.Removed?.Invoke(path, size); return true; }
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND) return true; // already gone
            if (err == ERROR_ACCESS_DENIED && SetFileAttributesW(lp, ATTR_NORMAL) && DeleteFileW(lp)) { p.Removed?.Invoke(path, size); return true; }
            r.Error(path + ": " + Win32Message(err));
            return false;
        }

        static bool RemoveFolder(string dir, Result r, Progress p)
        {
            string lp = Long(dir);
            if (RemoveDirectoryW(lp))
            {
                Interlocked.Increment(ref p.Dirs);
                p.Removed?.Invoke(dir, -1);
                return true;
            }
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND) return true;
            if (err == ERROR_ACCESS_DENIED)
            {
                uint a = GetFileAttributesW(lp);
                if (a != INVALID && (a & ATTR_READONLY) != 0 && SetFileAttributesW(lp, a & ~ATTR_READONLY & 0xFFFF) && RemoveDirectoryW(lp))
                {
                    Interlocked.Increment(ref p.Dirs);
                    p.Removed?.Invoke(dir, -1);
                    return true;
                }
            }
            r.Error(dir + ": " + Win32Message(err));
            return false;
        }
    }
}
