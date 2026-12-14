using System;
using System.IO;
using System.Threading;
using static Spacetide.Core.Copy.CopyNative;

namespace Spacetide.Core.Copy
{
    /// <summary>
    /// Moving.  Within one drive nothing is copied: a file or a whole folder changes places by one new entry in the
    /// drive's index, however much it holds.  To another drive a move is a copy that is always read back, and an
    /// original is removed only once its copy is whole, read back and - by one wait for the drive, after everything -
    /// safely on it.  So whatever happens on the way (a full drive, a pulled cable, the power going), each file is
    /// still complete in at least one of the two places.
    /// </summary>
    internal sealed unsafe partial class CopyRun
    {
        const uint MoveOptions = FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_REPARSE_POINT | FILE_OPEN_FOR_BACKUP_INTENT;

        /// <summary>The folders that go whole: nothing of their name is where they go, on the same drive.</summary>
        void MoveWhole(CopyResult result)
        {
            for (int d = 0; d < _plan.Folders; d++)
            {
                if ((_plan.FolderFlags[d] & CopyPlan.FolderWhole) == 0) continue;
                if (_ct.IsCancellationRequested) { _made[d] = 3; continue; }
                int parent = _plan.Parent[d];
                string into = parent >= 0 ? _plan.To[parent] : _plan.Target, why = null;
                if (parent >= 0 && !EnsureFolder(parent)) why = _plan.Problem[parent];
                IntPtr folder = IntPtr.Zero, there = IntPtr.Zero;
                int status = 0;
                if (why == null && (status = OpenFolder(into, out there)) == 0 &&
                    (status = Create(IntPtr.Zero, NtPath(_plan.From[d]), DELETE | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                        FILE_DIRECTORY_FILE | MoveOptions, 0, 0, out folder)) == 0)
                    status = MoveTo(folder, there, Path.GetFileName(_plan.To[d]), replace: false);
                Close(ref folder);
                Close(ref there);
                if (why == null && status != 0)
                    why = status == STATUS_OBJECT_NAME_COLLISION ? "A folder or file of its name is there now" : Message(status);
                if (why == null) { _made[d] = 2; result.FoldersMoved++; }
                else
                {
                    _made[d] = 3;
                    _plan.Problem[d] = why;
                    result.Failed++;
                    Problem(_plan.From[d], "This folder could not be moved: " + why + ". It is where it was.");
                }
            }
        }

        /// <summary>One file to another folder of its drive: its data stays where it is.</summary>
        void MoveOne(Worker w, int d, CopyPlan.Part part, int i, char* names, IntPtr sourceFolder, IntPtr targetFolder)
        {
            char* name = names + part.NameAt[i];
            int chars = part.NameLength[i];
            long size = part.Size[i];
            w.Bytes += size;
            int status = Create(sourceFolder, name, chars, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                MoveOptions, 0, 0, out IntPtr file);
            if (status != 0) { Fail(w, d, part, i, "It could not be opened: " + Message(status)); return; }
            try
            {
                string final = NameThere(part, i) ?? new string(name, 0, chars);
                // (the plan saw a file of this name there, and it gives way)
                bool known = (part.Flags[i] & CopyPlan.There) != 0 && _plan.Clash != CopyClash.KeepBoth;
                status = MoveTo(file, targetFolder, final, replace: known);
                if (status == STATUS_OBJECT_NAME_COLLISION)
                {
                    var clash = _plan.Clash;
                    if (clash == CopyClash.ReplaceOlder) clash = Older(targetFolder, final, part.Modified[i]) ? CopyClash.Replace : CopyClash.Skip;
                    if (clash == CopyClash.Skip) { part.Result[i] = CopyPlan.Skipped; w.Skipped++; return; }
                    if (clash == CopyClash.Replace) status = MoveTo(file, targetFolder, final, replace: true);
                    else
                    {
                        Organize.Organizer.Split(final, out string stem, out string ext);
                        for (int n = 2; status == STATUS_OBJECT_NAME_COLLISION; n++)
                            status = MoveTo(file, targetFolder, stem + " (" + n + ")" + ext, replace: false);
                    }
                }
                if (status != 0) { Fail(w, d, part, i, "It could not be moved: " + Message(status) + ". It is where it was."); return; }
                part.Result[i] = CopyPlan.Moved;
                w.Moved++;
                w.Written += size;
            }
            finally { Close(ref file); }
        }

        // ------------------------------------------------------------------ to another drive: the originals

        /// <summary>
        /// Removes the originals of the files that were copied, once what was written is safely on the drive, and
        /// then the folders they were in, where nothing is left in them.  A file that was left out, could not be
        /// copied or has changed since stays, and so does its folder.  Also after Stop: what was copied by then is
        /// moved, the rest is where it was.
        /// </summary>
        void RemoveOriginals(CopyResult result)
        {
            if (Sum(w => w.Files) > 0)
            {
                string why = Barrier();
                if (why != null)
                {
                    // the drive did not confirm it holds the copies: every original stays
                    long kept = Sum(w => w.Files);
                    _workers[0].Kept += kept;
                    Problem(_plan.Target, "The drive did not confirm that the copies are safely on it (" + why +
                                          "). All " + kept.ToString("N0") + " originals were kept.");
                    return;
                }
                lock (_next) { _folder = 0; _at = 0; }
                Each(w =>
                {
                    while (Next(out int folder, out int first, out int count)) RemoveBatch(w, folder, first, count);
                    w.Folder = -1;
                });
            }
            // a folder is added to the plan after the one it is in: backwards, the innermost go first
            for (int d = _plan.Folders - 1; d >= 0; d--)
            {
                byte flags = _plan.FolderFlags[d];
                if ((flags & (CopyPlan.FolderLoose | CopyPlan.FolderWhole)) != 0 || Volatile.Read(ref _made[d]) != 2) continue;
                if (Create(IntPtr.Zero, NtPath(_plan.From[d]), DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                        FILE_DIRECTORY_FILE | MoveOptions, 0, 0, out IntPtr folder) != 0) continue;
                // (Windows refuses while anything is in it)
                if (Unlink(folder, _plan.FolderAttributes[d]) == 0) result.FoldersRemoved++;
                Native.NtClose(folder);
            }
        }

        void RemoveBatch(Worker w, int d, int first, int count)
        {
            var part = _plan.Parts[_plan.PartOf[d]];
            bool any = false;
            for (int i = first; i < first + count && !any; i++) any = part.Result[i] == CopyPlan.Copied;
            if (!any) return;
            w.Folder = d;
            int opened = OpenFolder(_plan.From[d], out IntPtr source);
            try
            {
                fixed (char* names = part.Names)
                    for (int i = first; i < first + count; i++)
                    {
                        if (part.Result[i] != CopyPlan.Copied) continue;
                        string why = opened != 0 ? Message(opened) : RemoveOne(source, names + part.NameAt[i], part.NameLength[i], part.Size[i], part.Modified[i]);
                        if (why == null) { part.Result[i] = CopyPlan.Moved; w.Removed++; continue; }
                        w.Kept++;
                        Problem(_plan.PathOf(d, part, i), "It was copied, and the original was kept: " + why);
                    }
            }
            finally { Close(ref source); }
        }

        /// <summary>Removes one original if it is still the file that was copied.  Returns null, or why it stays.</summary>
        static string RemoveOne(IntPtr folder, char* name, int chars, long size, long modified)
        {
            // (no one may be writing it: FILE_SHARE_WRITE is not granted)
            int status = Create(folder, name, chars, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_READ | Native.FILE_SHARE_DELETE,
                FILE_OPEN, FILE_NON_DIRECTORY_FILE | MoveOptions, 0, 0, out IntPtr file);
            if (status != 0) return Message(status) + ".";
            try
            {
                if (!Query(file, out OpenInfo info)) return "it could not be looked at.";
                if (info.Size != size || info.Modified != modified) return "it has changed since.";
                status = Unlink(file, info.Attributes);
                return status == 0 ? null : Message(status) + ".";
            }
            finally { Native.NtClose(file); }
        }

        /// <summary>
        /// One wait for the drive after everything is written.  A small file is made where the copies went and sent
        /// to the drive: a drive with a journal (NTFS, ReFS) writes its journal in order, so everything made before
        /// that file is safe once it is, and the drive itself is told to put what it still holds in memory onto the
        /// disk.  (A drive without a journal had each file sent as it was written.)  Where the run could open the
        /// drive itself, the whole drive is sent instead.  Returns null, or what failed.
        /// </summary>
        string Barrier()
        {
            if (_volume != IntPtr.Zero)
            {
                // the whole drive: every file's data, also of the small ones that live in its index
                int all = NtFlushBuffersFile(_volume, out _);
                return all == 0 ? null : Message(all);
            }
            int status = Create(IntPtr.Zero, NtPath(CopyPlan.Join(_plan.Target, TempName())), FILE_WRITE_DATA | DELETE | SYNCHRONIZE, 0,
                FILE_CREATE, FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE, Native.FILE_ATTRIBUTE_HIDDEN, 0, out IntPtr file);
            if (status != 0) return Message(status);
            try
            {
                byte mark = 1;
                long at = 0;
                status = NtWriteFile(file, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, &mark, 1, &at, IntPtr.Zero);
                if (status == 0) status = NtFlushBuffersFile(file, out _);
                return status == 0 ? null : Message(status);
            }
            finally
            {
                Unlink(file, 0);
                Native.NtClose(file);
            }
        }
    }
}
