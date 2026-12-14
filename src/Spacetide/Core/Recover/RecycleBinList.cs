using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// What is in the Recycle Bin of one drive, read from the bin's own files - no administrator rights needed for
    /// one's own.  Windows keeps each recycled item as a pair in a hidden folder of the drive it came from
    /// (<c>X:\$Recycle.Bin\&lt;the user's id&gt;</c>): "$R" and six characters is the item itself, moved there
    /// whole; "$I" and the same six characters is a note of where it came from, how large it was and when it was
    /// recycled.  An item whose "$R" is present can be put back exactly as it was.  Nothing is changed here.
    /// </summary>
    public static class RecycleBinList
    {
        public struct Item
        {
            public string Note;         // the "$I" file
            public string Original;     // where the item was
            public long Size;           // bytes (a folder: everything in it)
            public long RecycledAt;     // FILETIME, UTC
            public bool Present;        // its "$R" is there: it can be put back
            public bool IsFolder;
        }

        public sealed class Result
        {
            public string Folder;       // null: this drive has no bin folder for this user
            public readonly List<Item> Items = new List<Item>();
            public int Unreadable;      // notes that could not be read or made no sense
            public long Ms;
        }

        /// <summary>The current user's Recycle Bin on the drive <paramref name="root"/> ("C:\").</summary>
        public static Result ForDrive(string root)
        {
            string bin = Path.Combine(root, "$Recycle.Bin");
            string sid = null;
            try { sid = WindowsIdentity.GetCurrent().User?.Value; } catch { }
            // NTFS: a folder per user.  FAT and exFAT know no users: the pairs lie in the bin folder itself.
            string own = sid == null ? null : Path.Combine(bin, sid);
            if (own != null && Directory.Exists(own)) return ReadFolder(own);
            if (Directory.Exists(bin) && !VolumeInfo.ForPath(root).IsNtfs) return ReadFolder(bin);
            return new Result();
        }

        public static Result ReadFolder(string folder)
        {
            var sw = Stopwatch.StartNew();
            var res = new Result { Folder = folder };
            var buffer = new byte[2048];
            IEnumerable<string> notes;
            try { notes = Directory.EnumerateFiles(folder, "$I*"); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { res.Ms = sw.ElapsedMilliseconds; return res; }
            foreach (string note in notes)
            {
                try
                {
                    int n;
                    using (var fs = new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        n = fs.Read(buffer, 0, buffer.Length);
                    if (!Parse(buffer, n, out string original, out long size, out long at)) { res.Unreadable++; continue; }
                    string data = Path.Combine(folder, "$R" + Path.GetFileName(note).Substring(2));
                    bool isFile = File.Exists(data), isFolder = !isFile && Directory.Exists(data);
                    res.Items.Add(new Item { Note = note, Original = original, Size = size, RecycledAt = at, Present = isFile || isFolder, IsFolder = isFolder });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { res.Unreadable++; }
            }
            res.Ms = sw.ElapsedMilliseconds;
            return res;
        }

        /// <summary>
        /// Puts an item of the bin back where it came from, as Explorer's "Restore" does: the item is moved back
        /// under its old name (a rename on its own drive, whatever its size) and its note removed.  Nothing is
        /// overwritten: when there is a file or folder of that name now, it says so and leaves the bin as it is.
        /// The folder the item was in is made again if it is gone.
        /// </summary>
        public static bool PutBack(Item item, out string why)
        {
            why = null;
            string folder = Path.GetDirectoryName(item.Note);
            string data = Path.Combine(folder, "$R" + Path.GetFileName(item.Note).Substring(2));
            if (!item.Present || !(File.Exists(data) || Directory.Exists(data))) { why = "its contents are no longer in the bin"; return false; }
            if (!string.Equals(Path.GetPathRoot(item.Original), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase)) { why = "it came from another drive than the bin it is in"; return false; }
            if (File.Exists(item.Original) || Directory.Exists(item.Original)) { why = "there is a file or folder of its name there now"; return false; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Original));
                if (Directory.Exists(data)) Directory.Move(data, item.Original);
                else File.Move(data, item.Original);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                why = ex.Message;
                return false;
            }
            // the item is back; a note left behind would only show an item whose contents are gone
            try { File.Delete(item.Note); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { why = "it is back, but its note in the bin could not be removed (" + ex.Message + ")"; }
            return true;
        }

        /// <summary>
        /// One "$I" note.  Two layouts exist: Windows Vista to 8.1 (a 1, the size, the time, then room for 260
        /// characters) and Windows 10 and later (a 2, the size, the time, the number of characters, then the path).
        /// </summary>
        public static bool Parse(byte[] b, int n, out string original, out long size, out long recycledAt)
        {
            original = null;
            size = recycledAt = 0;
            if (n < 28) return false;
            long version = BitConverter.ToInt64(b, 0);
            int at, chars;
            if (version == 2)
            {
                at = 28;
                chars = BitConverter.ToInt32(b, 24);
                if (chars <= 0 || at + (long)chars * 2 > n) return false;
            }
            else if (version == 1)
            {
                at = 24;
                chars = Math.Min(260, (n - at) / 2);
            }
            else return false;
            int len = 0;
            while (len < chars && (b[at + len * 2] != 0 || b[at + len * 2 + 1] != 0)) len++;
            if (len < 3) return false;
            original = Encoding.Unicode.GetString(b, at, len * 2);
            size = BitConverter.ToInt64(b, 8);
            recycledAt = BitConverter.ToInt64(b, 16);
            return size >= 0 && original[1] == ':';
        }
    }
}
