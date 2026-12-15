using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security;
using Spacetide.Core.Recover;

namespace Spacetide.Core
{
    /// <summary>
    /// What a file says of itself, for the Rename page: when a photo was taken (its EXIF) or a film recorded, the
    /// camera, a song's artist, title, album and track, a document's title.  Read from the file's own first part (and
    /// its last, where a kind keeps its notes there) by the same reader that names the files Recover finds
    /// (<see cref="FoundMeta"/>); nothing else of the file is read, and nothing is written.
    /// </summary>
    [SuppressUnmanagedCodeSecurity]
    public sealed unsafe class FileTags
    {
        /// <summary>When a photo was taken or a film recorded (UTC file time); 0 when the file does not say.</summary>
        public long Taken;
        internal enum DateSource : byte { Original, Digitized, Video }
        internal DateSource TakenFrom;
        /// <summary>Fit to stand in a name (<see cref="FoundMeta.Clean"/>), or null when the file does not say.</summary>
        public string Camera, Artist, Title, Album;
        /// <summary>The track of a song; 0 when it does not say.</summary>
        public int Track;
        /// <summary>A file only in the cloud (OneDrive and the like) is not read: reading it would download it.</summary>
        public bool CloudOnly;

        // what Recover goes by as well: when software last changed a photo (EXIF), and when a song, a document or a PNG
        // says it was made - neither is when it was taken
        internal long Edited, Made;

        /// <summary>A file that says nothing, or is of a kind that has no such notes.</summary>
        public static readonly FileTags None = new FileTags();
        public static readonly FileTags InCloud = new FileTags { CloudOnly = true };

        static readonly long MinFileTime = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

        const int HeadBytes = 64 << 10;
        const int PhotoInitialRead = 4096;
        const int STATUS_END_OF_FILE = unchecked((int)0xC0000011);
        const uint FILE_NON_DIRECTORY_FILE = 0x00000040;

        [DllImport("ntdll.dll")]
        static extern int NtReadFile(IntPtr fileHandle, IntPtr ev, IntPtr apcRoutine, IntPtr apcContext,
            out Native.IO_STATUS_BLOCK io, byte* buffer, uint length, long* byteOffset, IntPtr key);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileSizeEx(IntPtr hFile, out long lpFileSize);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int LowerAscii(char c) => (uint)(c - 'A') <= ('Z' - 'A') ? (c | 32) : c;

        /// <summary>The reader's name for the kind of file, by its extension; null for a kind that keeps no such notes.
        /// (HEIC and Canon's CR3 photos are not read yet: they keep their EXIF in a structure of their own.)</summary>
        internal static string TypeOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            int dot = name.LastIndexOf('.');
            if (dot < 0) return null;
            int start = dot + 1, len = name.Length - start;
            if (len < 3 || len > 4) return null;
            int c0 = LowerAscii(name[start]);
            int c1 = LowerAscii(name[start + 1]);
            int c2 = LowerAscii(name[start + 2]);
            if (len == 3)
            {
                switch ((c0 << 16) | (c1 << 8) | c2)
                {
                    case ('j' << 16) | ('p' << 8) | 'g':
                    case ('j' << 16) | ('p' << 8) | 'e': return "jpg";
                    case ('t' << 16) | ('i' << 8) | 'f':
                    case ('p' << 16) | ('e' << 8) | 'f':
                    case ('s' << 16) | ('r' << 8) | 'w':
                    case ('n' << 16) | ('r' << 8) | 'w': return "tif";
                    case ('c' << 16) | ('r' << 8) | '2': return "cr2";
                    case ('n' << 16) | ('e' << 8) | 'f': return "nef";
                    case ('a' << 16) | ('r' << 8) | 'w': return "arw";
                    case ('d' << 16) | ('n' << 8) | 'g': return "dng";
                    case ('o' << 16) | ('r' << 8) | 'f': return "orf";
                    case ('r' << 16) | ('w' << 8) | '2': return "rw2";
                    case ('m' << 16) | ('p' << 8) | '3': return "mp3";
                    case ('o' << 16) | ('g' << 8) | 'g':
                    case ('o' << 16) | ('g' << 8) | 'a': return "ogg";
                    case ('m' << 16) | ('4' << 8) | 'a':
                    case ('m' << 16) | ('4' << 8) | 'b': return "m4a";
                    case ('m' << 16) | ('p' << 8) | '4': return "mp4";
                    case ('m' << 16) | ('4' << 8) | 'v': return "m4v";
                    case ('m' << 16) | ('o' << 8) | 'v': return "mov";
                    case ('3' << 16) | ('g' << 8) | 'p': return "3gp";
                    case ('p' << 16) | ('n' << 8) | 'g': return "png";
                    case ('p' << 16) | ('d' << 8) | 'f': return "pdf";
                    default: return null;
                }
            }
            int c3 = LowerAscii(name[start + 3]);
            switch ((c0 << 24) | (c1 << 16) | (c2 << 8) | c3)
            {
                case ('j' << 24) | ('p' << 16) | ('e' << 8) | 'g':
                case ('j' << 24) | ('f' << 16) | ('i' << 8) | 'f': return "jpg";
                case ('t' << 24) | ('i' << 16) | ('f' << 8) | 'f': return "tif";
                case ('f' << 24) | ('l' << 16) | ('a' << 8) | 'c': return "flac";
                case ('o' << 24) | ('p' << 16) | ('u' << 8) | 's': return "opus";
                default: return null;
            }
        }

        /// <summary>A file of this name may say something of itself (by its extension alone).</summary>
        public static bool MayHave(string name) => TypeOf(name) != null;

        [Flags]
        internal enum Sources : byte { None = 0, Photo = 1, Video = 2, Audio = 4, Document = 8, All = 15 }

        internal static Sources SourceOf(string name)
        {
            string type = TypeOf(name);
            if (type == null) return Sources.None;
            if (type == "jpg" || FoundMeta.IsTiff(type)) return Sources.Photo;
            if (FoundMeta.IsFilm(type)) return Sources.Video;
            return type == "pdf" || type == "png" ? Sources.Document : Sources.Audio;
        }

        static bool TryOpenFast(string path, bool needAttributes, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            int len = path.Length;
            // Fast NT open on canonical rooted drive paths avoids allocating \\?\ strings and SafeFileHandle/FileStream wrappers.
            if (len < 3 || path[1] != ':' || path[2] != '\\' || len >= 1020) return false;
            int total = len + 4;
            char* buf = stackalloc char[total];
            buf[0] = '\\'; buf[1] = '?'; buf[2] = '?'; buf[3] = '\\';
            fixed (char* src = path)
            {
                char prev = '\0';
                for (int i = 0; i < len; i++)
                {
                    char c = src[i];
                    if (c == '/' || (c == '.' && prev == '.')) return false;
                    buf[i + 4] = c;
                    prev = c;
                }
            }
            var us = new Native.UNICODE_STRING
            {
                Length = (ushort)(total * 2),
                MaximumLength = (ushort)(total * 2),
                Buffer = (IntPtr)buf
            };
            var oa = new Native.OBJECT_ATTRIBUTES
            {
                Length = sizeof(Native.OBJECT_ATTRIBUTES),
                ObjectName = (IntPtr)(&us),
                Attributes = Native.OBJ_CASE_INSENSITIVE
            };
            uint access = needAttributes
                ? (Native.FILE_READ_DATA | Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE)
                : (Native.FILE_READ_DATA | Native.SYNCHRONIZE);
            // Omit FILE_SEQUENTIAL_ONLY: we only read small headers/tails and do not want Cache Manager read-ahead on the rest of the file.
            return Native.NtOpenFile(out handle, access, ref oa, out _, Native.FILE_SHARE_ALL,
                Native.FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE) == 0;
        }

        static int ReadAt(IntPtr h, long offset, byte[] buf, int count)
        {
            int total = 0;
            fixed (byte* p = buf)
            {
                while (total < count)
                {
                    long pos = offset + total;
                    int status = NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io,
                        p + total, (uint)(count - total), &pos, IntPtr.Zero);
                    if (status < 0)
                    {
                        if (status == STATUS_END_OF_FILE) break;
                        break;
                    }
                    int got = (int)io.Information;
                    if (got <= 0) break;
                    total += got;
                }
            }
            return total;
        }

        static int ReadOnce(IntPtr h, byte[] buf, int offset, int count)
        {
            fixed (byte* p = buf)
            {
                int status = NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io,
                    p + offset, (uint)count, null, IntPtr.Zero);
                return status >= 0 ? (int)io.Information : 0;
            }
        }

        static FileTags ReadHandle(IntPtr h, string type, long size, out bool completePhoto)
        {
            completePhoto = false;
            byte[] head = FoundMeta.RentHeadBuffer();
            if (type == "jpg")
            {
                // Most JPEGs carry APP1 EXIF in the first 4 KB; read only 4 KB first and top up to 64 KB only if needed.
                int got = ReadOnce(h, head, 0, PhotoInitialRead);
                bool more = got == PhotoInitialRead && FoundMeta.JpegNeedsMore(head, got);
                if (more)
                    got += ReadOnce(h, head, got, HeadBytes - got);
                completePhoto = got > 0 && got == Math.Min(size, more ? HeadBytes : PhotoInitialRead);
                return FoundMeta.TagsFromHead(head, got, type);
            }
            if (FoundMeta.IsTiff(type))
            {
                // The directory tells us whether any relevant field needs more of the header.
                int got = ReadOnce(h, head, 0, PhotoInitialRead);
                var tags = new FileTags();
                if (!FoundMeta.Tiff(head, 0, got, tags) || got < PhotoInitialRead)
                {
                    completePhoto = got > 0 && got == Math.Min(size, PhotoInitialRead);
                    return tags;
                }
                got += ReadOnce(h, head, got, HeadBytes - got);
                completePhoto = got > 0 && got == Math.Min(size, HeadBytes);
                return FoundMeta.TagsFromHead(head, got, type);
            }
            if (type == "png" || type == "ogg" || type == "opus")
            {
                int got = ReadOnce(h, head, 0, HeadBytes);
                return FoundMeta.TagsFromHead(head, got, type);
            }
            if (type == "mp3")
            {
                int got = ReadOnce(h, head, 0, HeadBytes);
                var f = FoundMeta.TagsFromHead(head, got, type);
                if (f != null && string.IsNullOrWhiteSpace(f.Artist) && string.IsNullOrWhiteSpace(f.Title))
                {
                    if (GetFileSizeEx(h, out long n) && n >= 128)
                    {
                        byte[] tail = FoundMeta.RentTailBuffer();
                        int tgot = ReadAt(h, n - 128, tail, 128);
                        if (tgot == 128) FoundMeta.ReadId3v1(tail, f);
                    }
                }
                return f;
            }
            if (type == "pdf")
            {
                int got = ReadOnce(h, head, 0, HeadBytes);
                byte[] tail = null;
                int tailLen = 0;
                if (GetFileSizeEx(h, out long n) && n > got)
                {
                    tail = FoundMeta.RentTailBuffer();
                    long at = Math.Max(got, n - HeadBytes);
                    tailLen = ReadAt(h, at, tail, (int)Math.Min(HeadBytes, n - got));
                }
                return FoundMeta.TagsPdf(head, got, tail, tailLen);
            }
            // flac, mp4, mov, m4a, m4v, 3gp: read head first; fall back to FileStream only if the target block lies past 64 KB.
            int hgot = ReadOnce(h, head, 0, HeadBytes);
            if (FoundMeta.TryTagsFromHeadIfComplete(head, hgot, type, out var fast)) return fast;
            using (var safe = new Microsoft.Win32.SafeHandles.SafeFileHandle(h, ownsHandle: false))
            using (var s = new FileStream(safe, FileAccess.Read, 1))
                return FoundMeta.Tags(s, type);
        }

        /// <summary>
        /// What the file at <paramref name="path"/> says of itself.  Never throws: a file that cannot be opened or read,
        /// or whose notes make no sense, says nothing (<see cref="None"/>).
        /// </summary>
        public static FileTags Read(string path) => Read(path, -1, out _);

        internal static FileTags Read(string path, long size, out bool emptyPhoto)
        {
            emptyPhoto = false;
            bool completePhoto;
            string type = TypeOf(path);
            if (type == null) return None;
            FileTags f;
            bool needAttributes = type == "mp3" || type == "pdf" || type == "flac" || type == "mp4" || type == "mov" || type == "m4a" || type == "m4v" || type == "3gp";
            try
            {
                if (TryOpenFast(path, needAttributes, out IntPtr h))
                {
                    try { f = ReadHandle(h, type, size, out completePhoto); }
                    finally { Native.NtClose(h); }
                }
                else
                {
                    using (var safe = Native.CreateFileW(Organize.Organizer.Long(path), Native.FILE_READ_DATA | Native.FILE_READ_ATTRIBUTES,
                        Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
                    {
                        if (safe.IsInvalid) return None;
                        f = ReadHandle(safe.DangerousGetHandle(), type, size, out completePhoto);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return None;
            }
            if (f == null) return None;
            if (FoundMeta.IsFilm(type)) f.TakenFrom = DateSource.Video;
            f.Camera = FoundMeta.Clean(f.Camera);
            f.Artist = FoundMeta.Clean(f.Artist);
            f.Title = FoundMeta.Clean(f.Title);
            f.Album = FoundMeta.Clean(f.Album);
            // Record absence only after a complete read, before rejecting dates the clock may yet reach.
            emptyPhoto = completePhoto && f.Taken == 0 && f.Camera == null && f.Artist == null &&
                f.Title == null && f.Album == null && f.Track == 0;
            // a date the PC's clock could not have had: no date (as Recover has it)
            if (f.Taken != 0 && (f.Taken < MinFileTime || f.Taken > DateTime.UtcNow.ToFileTimeUtc() + 2 * TimeSpan.TicksPerDay)) f.Taken = 0;
            return f.Taken == 0 && f.Camera == null && f.Artist == null && f.Title == null && f.Album == null && f.Track == 0 ? None : f;
        }
    }
}
