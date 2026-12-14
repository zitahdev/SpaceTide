using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using static Spacetide.Core.Copy.CopyNative;

namespace Spacetide.Core.Copy
{
    internal sealed unsafe partial class CopyRun
    {
        delegate uint CopyProgressRoutine(long total, long done, long streamSize, long streamDone, uint stream, uint reason,
            IntPtr source, IntPtr destination, IntPtr data);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CopyFileExW(string existing, string newName, CopyProgressRoutine progress, IntPtr data, ref int cancel, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool MoveFileExW(string existing, string newName, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetFileAttributesW(string path, uint attributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeleteFileW(string path);

        /// <summary>
        /// A file stored in a way of its own - a link, encrypted, compressed, sparse, in the cloud, with extended
        /// attributes, or going into a folder that compresses or encrypts - is copied by Windows itself, which knows
        /// how each is kept, and then compared with its original, data and what is stored beside it.  Rare, so it
        /// may take a little longer a file.
        /// </summary>
        void CopySpecial(Worker w, int d, CopyPlan.Part part, int i)
        {
            string name = part.Name(i);
            string final = NameThere(part, i) ?? name;
            string from = Organize.Organizer.Long(CopyPlan.Join(_plan.From[d], name));
            string to = Organize.Organizer.Long(CopyPlan.Join(_plan.To[d], final)), write = to;
            long size = part.Size[i], before = w.Bytes;
            bool replace = false;
            if (GetFileAttributesW(to) != uint.MaxValue)
            {
                var clash = _plan.Clash;
                if (clash == CopyClash.ReplaceOlder)
                {
                    long there;
                    try { there = File.GetLastWriteTimeUtc(to).ToFileTimeUtc(); } catch (Exception) { there = long.MaxValue; }
                    clash = there < part.Modified[i] ? CopyClash.Replace : CopyClash.Skip;
                }
                if (clash == CopyClash.Skip) { part.Result[i] = CopyPlan.Skipped; w.Skipped++; w.Bytes += size; return; }
                if (clash == CopyClash.Replace)
                {
                    write = Organize.Organizer.Long(CopyPlan.Join(_plan.To[d], TempName()));
                    replace = true;
                }
                else
                {
                    Organize.Organizer.Split(final, out string stem, out string ext);
                    for (int n = 2; GetFileAttributesW(write) != uint.MaxValue; n++)
                        write = Organize.Organizer.Long(CopyPlan.Join(_plan.To[d], stem + " (" + n + ")" + ext));
                }
            }

            const uint FailIfExists = 1, ProgressContinue = 0, ProgressCancel = 1;
            CopyProgressRoutine progress = (total, done, streamSize, streamDone, stream, reason, s, t, data) =>
            {
                w.Bytes = before + Math.Min(done, size);
                _o.Pause?.Wait(_ct);
                return _ct.IsCancellationRequested ? ProgressCancel : ProgressContinue;
            };
            int cancel = 0;
            string why = null;
            bool made = false;
            try
            {
                if (!CopyFileExW(from, write, progress, IntPtr.Zero, ref cancel, FailIfExists))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (_ct.IsCancellationRequested) { why = Stopped; made = true; return; }
                    why = "It could not be copied: " + new Win32Exception(error).Message;
                    made = error != 80 && error != 183;      // (not "it exists": then the file there is not ours)
                    return;
                }
                made = true;
                GC.KeepAlive(progress);
                if (_verify)
                {
                    if (!Organize.OrganizeRun.SameContents(from, write, _ct, false, true, out string lost))
                    {
                        why = lost != null ? "The drive it goes to cannot keep what is stored beside it (" + StreamName(lost) + ")." : NotTheSame;
                        return;
                    }
                    w.Checked += size;
                }
                // Windows' copy carries the date a file was changed, and makes the date it was created anew
                if (Create(IntPtr.Zero, NtPath(write), FILE_WRITE_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                        FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_REPARSE_POINT, 0, 0, out IntPtr h) == 0)
                {
                    if (SetBasic(h, part.Created[i], part.Modified[i], 0) != 0) w.DatesLeft++;
                    if (_o.Move) Flush(h, dataOnly: false);
                    Native.NtClose(h);
                }
                else w.DatesLeft++;
                const uint ReplaceExisting = 1;
                if (replace && !MoveFileExW(write, to, ReplaceExisting))
                {
                    why = "It could not replace the file that is there: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return;
                }
                if ((part.Attributes[i] & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0) w.LinksCopied++;
                part.Result[i] = CopyPlan.Copied;
                w.Files++;
                w.Written += size;
                w.Bytes = before + size;
                why = "";
            }
            catch (OperationCanceledException) { why = Stopped; }
            catch (Exception ex) when (ex is IOException || ex is Win32Exception || ex is UnauthorizedAccessException) { why = ex.Message; }
            finally
            {
                if (why != "")
                {
                    if (made)
                    {
                        // a read-only file's copy is read-only too
                        uint attributes = GetFileAttributesW(write);
                        if (attributes != uint.MaxValue && (attributes & Native.FILE_ATTRIBUTE_READONLY) != 0)
                            SetFileAttributesW(write, attributes & ~Native.FILE_ATTRIBUTE_READONLY);
                        DeleteFileW(write);
                    }
                    w.Bytes = before + size;
                    if (why != Stopped) Fail(w, d, part, i, why ?? "It was not copied.");
                }
            }
        }
    }
}
