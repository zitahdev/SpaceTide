using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// What a file found in free space says of itself, for want of the name and the dates its record had: when a
    /// photo was taken and with what (its EXIF), what a song is (its tags), when a film was recorded (its header), what
    /// a document is called and when it was made (its properties).  Read from the file's own parts - mostly its first
    /// stretch, which the search holds already - and used only to name the file and to date it: nothing said here
    /// makes a file whole or not, and a file that says nothing keeps its plain "Found 0001" name.
    /// <para>The Rename page reads the same parts of files on the disk, kept apart (<see cref="Tags"/>): when a photo
    /// was taken and with what camera, a song's artist, title, album and track (<see cref="FileTags"/>).</para>
    /// </summary>
    static class FoundMeta
    {
        // What is read: the first 64 KB (reused per thread so reading thousands of files does not trigger GC pauses),
        // and the last 64 KB where a kind keeps its notes at the end.
        const int Head = 64 << 10, Tail = 64 << 10;

        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        static readonly long MinFileTime = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
        static readonly DateTime Movie1904 = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        [ThreadStatic] static byte[] _streamHead;
        [ThreadStatic] static byte[] _streamTail;
        // Local EXIF timestamp cache (keyed to the minute, where DST offsets never change mid-minute).
        [ThreadStatic] static long _cachedMinKey;
        [ThreadStatic] static long _cachedMinFt;

        // Shared per-thread scratch buffers for FileTags and FoundMeta so ThreadPool workers do not hold two 64 KB pairs.
        internal static byte[] RentHeadBuffer() => _streamHead ?? (_streamHead = new byte[Head]);
        internal static byte[] RentTailBuffer() => _streamTail ?? (_streamTail = new byte[Tail]);

        /// <summary>The kinds a date is the date a picture was taken.</summary>
        public static bool IsPicture(string type) =>
            type == "jpg" || type == "tif" || type == "cr2" || type == "nef" || type == "arw" || type == "dng" || type == "orf" || type == "rw2" ||
            type == "heic" || type == "avif" || type == "png" || type == "webp";

        /// <summary>The kinds a date is when the film was recorded.</summary>
        public static bool IsFilm(string type) => type == "mp4" || type == "mov" || type == "m4v" || type == "3gp";

        /// <summary>
        /// <paramref name="title"/>: what to call the file beside its number (a song's "artist - title", a document's
        /// title, the camera a photo was taken with), or null.  <paramref name="when"/>: when it was made (UTC file
        /// time), or 0.  Never throws: a file found in free space is no more than what its bytes say.
        /// </summary>
        public static void Of(Stream s, string type, out string title, out long when)
        {
            title = null;
            when = 0;
            var f = Tags(s, type);
            if (f != null)
            {
                // a photo is called by its camera, a picture or a document by its title, a song by its artist and title
                title = type == "jpg" || IsTiff(type) ? f.Camera : type == "png" || type == "pdf" ? f.Title : Song(f.Artist, f.Title);
                // when it was taken, else when it was last edited (EXIF), else when it says it was made
                when = f.Taken != 0 ? f.Taken : f.Edited != 0 ? f.Edited : f.Made;
            }
            title = Clean(title);
            // a date the PC's clock could not have had: no date
            if (when != 0 && (when < MinFileTime || when > DateTime.UtcNow.ToFileTimeUtc() + 2 * TimeSpan.TicksPerDay)) when = 0;
        }

        internal static bool IsTiff(string type) => type == "tif" || type == "cr2" || type == "nef" || type == "arw" || type == "dng" || type == "orf" || type == "rw2";

        internal static bool JpegNeedsMore(byte[] b, int len)
        {
            int p = 2;
            while (p + 4 <= len && b[p] == 0xFF)
            {
                int m = b[p + 1];
                if (m == 0xFF) { p++; continue; }
                if (m == 0xDA || m == 0xD9) return false;
                int segLen = (b[p + 2] << 8) | b[p + 3];
                if (segLen < 2) return false;
                if (m == 0xE1 && segLen >= 14)
                {
                    if (p + 10 > len) return true;
                    if (b[p + 4] == 'E' && b[p + 5] == 'x' && b[p + 6] == 'i' && b[p + 7] == 'f' && b[p + 8] == 0 && b[p + 9] == 0)
                        return p + 2 + segLen > len;
                }
                p += 2 + segLen;
            }
            return p >= len - 3 && p < Head;
        }

        internal static FileTags TagsFromHead(byte[] head, int headLen, string type)
        {
            var f = new FileTags();
            try
            {
                switch (type)
                {
                    case "jpg": Jpeg(head, headLen, f); break;
                    case "tif": case "cr2": case "nef": case "arw": case "dng": case "orf": case "rw2": Tiff(head, 0, headLen, f); break;
                    case "mp3": Id3(head, headLen, f); break;
                    case "ogg": case "opus": Ogg(head, headLen, f); break;
                    case "png": Png(head, headLen, f); break;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
            return f;
        }

        internal static void ReadId3v1(byte[] b, FileTags f) => Id3v1(b, 128, f);

        internal static FileTags TagsPdf(byte[] head, int headLen, byte[] tail, int tailLen)
        {
            var f = new FileTags();
            try { Pdf(head, headLen, tail, tailLen, f); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
            return f;
        }

        internal static bool TryTagsFromHeadIfComplete(byte[] head, int headLen, string type, out FileTags result)
        {
            result = null;
            try
            {
                if (type == "flac")
                {
                    if (headLen < 4) { result = new FileTags(); return true; }
                    if (head[0] != 'f' || head[1] != 'L' || head[2] != 'a' || head[3] != 'C') { result = new FileTags(); return true; }
                    int p = 4;
                    var f = new FileTags();
                    for (int blocks = 0; blocks < 64; blocks++)
                    {
                        if (p + 4 > headLen) return false;
                        int btype = head[p] & 0x7F;
                        int blen = (head[p + 1] << 16) | (head[p + 2] << 8) | head[p + 3];
                        if (btype == 4)
                        {
                            int want = Math.Min(blen, Head);
                            if (headLen == Head && p + 4 + want > headLen) return false;
                            Comments(head, p + 4, Math.Min(headLen, p + 4 + want), f);
                            result = f;
                            return true;
                        }
                        if ((head[p] & 0x80) != 0) { result = f; return true; }
                        long next = (long)p + 4 + blen;
                        if (next > headLen) return headLen < Head && (result = f) != null;
                        p = (int)next;
                    }
                    result = f;
                    return true;
                }
                if (type == "mp4" || type == "mov" || type == "m4a" || type == "m4v" || type == "3gp")
                {
                    long p = 0;
                    var f = new FileTags();
                    for (int boxes = 0; boxes < 64; boxes++)
                    {
                        if (p + 8 > headLen) { if (headLen < Head) { result = f; return true; } return false; }
                        int ip = (int)p;
                        long size = (uint)(head[ip] << 24 | head[ip + 1] << 16 | head[ip + 2] << 8 | head[ip + 3]);
                        int hdr = 8;
                        if (size == 1)
                        {
                            if (p + 16 > headLen) { if (headLen < Head) { result = f; return true; } return false; }
                            size = (long)(((ulong)(uint)(head[ip + 8] << 24 | head[ip + 9] << 16 | head[ip + 10] << 8 | head[ip + 11]) << 32) |
                                          (uint)(head[ip + 12] << 24 | head[ip + 13] << 16 | head[ip + 14] << 8 | head[ip + 15]));
                            hdr = 16;
                        }
                        else if (size == 0)
                        {
                            if (headLen == Head) return false;
                            size = headLen - p;
                        }
                        if (size < hdr) { result = f; return true; }
                        if (p + size > headLen) { if (headLen < Head) { result = f; return true; } return false; }
                        if (head[ip + 4] == 'm' && head[ip + 5] == 'o' && head[ip + 6] == 'o' && head[ip + 7] == 'v')
                        {
                            Movie(head, ip + hdr, (int)(p + size), f);
                            if (IsFilm(type)) f.Taken = f.Made;
                            result = f;
                            return true;
                        }
                        p += size;
                    }
                    result = f;
                    return true;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                result = null;
                return true;
            }
            return false;
        }

        /// <summary>
        /// What a file of the kind <paramref name="type"/> says of itself, each part apart and as it stands in the file
        /// (not yet made fit for a name: <see cref="Clean"/>).  Null where its bytes made no sense to the reading
        /// (anything may be in them); a file that simply says nothing gives empty tags.
        /// </summary>
        internal static FileTags Tags(Stream s, string type)
        {
            var f = new FileTags();
            try
            {
                long n = s.Length;
                byte[] head = _streamHead ?? (_streamHead = new byte[Head]);
                int headLen = 0;
                if (type != "flac" && type != "mp4" && type != "mov" && type != "m4a" && type != "m4v" && type != "3gp")
                    headLen = ReadInto(s, 0, head, (int)Math.Min(n, Head));
                switch (type)
                {
                    case "jpg": Jpeg(head, headLen, f); break;
                    case "tif": case "cr2": case "nef": case "arw": case "dng": case "orf": case "rw2": Tiff(head, 0, headLen, f); break;
                    case "mp3":
                        Id3(head, headLen, f);
                        if (Song(f.Artist, f.Title) == null && n >= 128)
                        {
                            byte[] tail = _streamTail ?? (_streamTail = new byte[Tail]);
                            int tlen = ReadInto(s, n - 128, tail, 128);
                            Id3v1(tail, tlen, f);
                        }
                        break;
                    case "flac": Flac(s, n, f); break;
                    case "ogg": case "opus": Ogg(head, headLen, f); break;
                    case "png": Png(head, headLen, f); break;
                    case "mp4": case "mov": case "m4a": case "m4v": case "3gp": Boxes(s, n, f); break;
                    case "pdf":
                        byte[] tailPdf = null;
                        int tailPdfLen = 0;
                        if (n > headLen)
                        {
                            tailPdf = _streamTail ?? (_streamTail = new byte[Tail]);
                            tailPdfLen = ReadInto(s, Math.Max(headLen, n - Tail), tailPdf, (int)Math.Min(Tail, n - headLen));
                        }
                        Pdf(head, headLen, tailPdf, tailPdfLen, f);
                        break;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))     // (bytes from free space: anything may be in them)
            {
                return null;
            }
            if (IsFilm(type)) f.Taken = f.Made;     // a film says when it was recorded; a song's or a document's date is not when it was taken
            return f;
        }

        static int ReadInto(Stream s, long at, byte[] buf, int n)
        {
            if (n <= 0) return 0;
            s.Position = at;
            int got = 0;
            while (got < n)
            {
                int k = s.Read(buf, got, n - got);
                if (k <= 0) break;
                got += k;
            }
            return got;
        }

        static byte[] Read(Stream s, long at, int n)
        {
            var b = new byte[Math.Max(0, n)];
            int got = ReadInto(s, at, b, b.Length);
            if (got < b.Length) Array.Resize(ref b, got);
            return b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsBadCleanChar(char c) =>
            c < ' ' || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|' ||
            (c != ' ' && (char.IsWhiteSpace(c) || char.IsSurrogate(c) || c == '\uFFFD'));

        /// <summary>Something that can stand in a file name: no characters Windows refuses, no more than 60, or null.</summary>
        internal static string Clean(string s)
        {
            if (s == null || s.Length == 0) return null;
            // Fast path: most camera models and clean tags need no modification at all.
            if (s.Length <= 60 && s[0] != ' ' && s[s.Length - 1] != ' ' && s[s.Length - 1] != '.')
            {
                bool prevSpace = false, clean = true;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c == ' ')
                    {
                        if (prevSpace) { clean = false; break; }
                        prevSpace = true;
                        continue;
                    }
                    prevSpace = false;
                    if (IsBadCleanChar(c)) { clean = false; break; }
                }
                if (clean) return s;
            }
            var sb = new StringBuilder(Math.Min(s.Length, 64));
            bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ' ' || IsBadCleanChar(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            string t = sb.ToString();
            if (t.Length > 60) t = t.Substring(0, 60);
            t = t.Trim().TrimEnd('.', ' ');
            return t.Length == 0 ? null : t;
        }

        // ------------------------------------------------------------------ pictures: EXIF

        static void Jpeg(byte[] b, int blen, FileTags f)
        {
            int p = 2;
            while (p + 4 <= blen && b[p] == 0xFF)
            {
                int m = b[p + 1];
                if (m == 0xFF) { p++; continue; }
                if (m == 0xDA || m == 0xD9) break;      // the picture itself: the notes are all in front of it
                int len = b[p + 2] << 8 | b[p + 3];
                if (len < 2) break;
                if (m == 0xE1 && len >= 14 && p + 10 <= blen && b[p + 4] == 'E' && b[p + 5] == 'x' && b[p + 6] == 'i' && b[p + 7] == 'f' && b[p + 8] == 0 && b[p + 9] == 0)
                {
                    Tiff(b, p + 10, Math.Min(blen, p + 2 + len), f);
                    return;
                }
                p += 2 + len;
            }
        }

        /// <summary>The TIFF structure of EXIF (and of TIFF and the raw files of cameras built on it) at
        /// <paramref name="at"/>: the camera, and when the picture was taken.</summary>
        internal static bool Tiff(byte[] b, int at, int end, FileTags f)
        {
            if (end - at < 8) return false;
            bool le = b[at] == 'I' && b[at + 1] == 'I', be = b[at] == 'M' && b[at + 1] == 'M';
            if (!le && !be) return false;
            // Rename starts with a short read. Only ask for more if it could complete a field we use.
            bool more = false;
            bool Fits(long limit)
            {
                if (limit <= end) return true;
                if (limit <= Head) more = true;
                return false;
            }
            uint U16(int i) => le ? (uint)(b[i] | b[i + 1] << 8) : (uint)(b[i] << 8 | b[i + 1]);
            uint U32(int i) => le ? (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24) : (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
            string model = null, make = null;
            long? taken = null, digitized = null, changed = null;
            uint exif = 0;
            void Ifd(uint ofs, bool first)
            {
                if (ofs < 8 || !Fits(at + ofs + 2)) return;
                int p = at + (int)ofs, count = (int)U16(p);
                for (int i = 0; i < count && i < 512; i++)
                {
                    int e = p + 2 + 12 * i;
                    if (!Fits(e + 12)) return;
                    uint tag = U16(e);
                    if (tag == 0x8769 && first) { exif = U32(e + 8); continue; }
                    // Filter by wanted tag before decoding any ASCII string.
                    bool wantModel = tag == 0x0110 && first;
                    bool wantMake = tag == 0x010F && first;
                    bool wantChanged = tag == 0x0132 && first;
                    bool wantTaken = tag == 0x9003;
                    bool wantDigitized = tag == 0x9004;
                    if (!wantModel && !wantMake && !wantChanged && !wantTaken && !wantDigitized) continue;
                    uint type = U16(e + 2), cnt = U32(e + 4);
                    if (type != 2 || cnt == 0 || cnt > 256) continue;       // (text: ASCII)
                    long offset = cnt <= 4 ? e + 8 : at + U32(e + 8);
                    if (!Fits(offset + cnt)) continue;
                    int from = (int)offset;
                    int trimmed = (int)cnt;
                    while (trimmed > 0 && (b[from + trimmed - 1] == 0 || b[from + trimmed - 1] == ' ')) trimmed--;
                    if (wantTaken) taken = ExifTime(b, from, trimmed);
                    else if (wantDigitized) digitized = ExifTime(b, from, trimmed);
                    else if (wantChanged) changed = ExifTime(b, from, trimmed);
                    else if (wantModel) model = trimmed == 0 ? "" : Encoding.ASCII.GetString(b, from, trimmed);
                    else make = trimmed == 0 ? "" : Encoding.ASCII.GetString(b, from, trimmed);
                }
            }
            Ifd(U32(at + 4), true);
            if (exif != 0) Ifd(exif, false);
            // taken: when the picture was taken, else when it was turned into a file; edited: when software last changed it
            f.Taken = taken ?? digitized ?? 0;
            if (taken == null && digitized != null) f.TakenFrom = FileTags.DateSource.Digitized;
            f.Edited = changed ?? 0;
            // the camera: its model names its maker as a rule ("Canon EOS 5D", "iPhone 13"); where it does not, both
            if (!string.IsNullOrWhiteSpace(model))
            {
                bool includeMake = !string.IsNullOrWhiteSpace(make) && !model.StartsWith("iPhone", StringComparison.Ordinal);
                if (includeMake)
                {
                    int sp = make.IndexOf(' ');
                    int wordLen = sp < 0 ? make.Length : sp;
                    if (wordLen == 0 || (model.Length >= wordLen && string.Compare(model, 0, make, 0, wordLen, StringComparison.OrdinalIgnoreCase) == 0))
                        includeMake = false;
                }
                f.Camera = includeMake ? make.Trim() + " " + model : model;
            }
            return more;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TwoDigits(byte[] b, int at, out int v)
        {
            uint d0 = (uint)(b[at] - '0'), d1 = (uint)(b[at + 1] - '0');
            if (d0 <= 9 && d1 <= 9) { v = (int)(d0 * 10 + d1); return true; }
            v = 0;
            return false;
        }

        /// <summary>"2024:05:01 12:34:56", the time of the place it was taken in - taken as this PC's.</summary>
        static long? ExifTime(byte[] b, int from, int len)
        {
            if (len < 19) return null;
            uint y0 = (uint)(b[from] - '0'), y1 = (uint)(b[from + 1] - '0'), y2 = (uint)(b[from + 2] - '0'), y3 = (uint)(b[from + 3] - '0');
            if (y0 <= 9 && y1 <= 9 && y2 <= 9 && y3 <= 9 &&
                TwoDigits(b, from + 5, out int mo) && TwoDigits(b, from + 8, out int d) &&
                TwoDigits(b, from + 11, out int h) && TwoDigits(b, from + 14, out int mi) && TwoDigits(b, from + 17, out int se))
                return Local((int)(y0 * 1000 + y1 * 100 + y2 * 10 + y3), mo, d, h, mi, se);
            return ExifTime(Encoding.ASCII.GetString(b, from, len));
        }

        static long? ExifTime(string s)
        {
            if (s == null || s.Length < 19) return null;
            if (!int.TryParse(s.Substring(0, 4), out int y) || !int.TryParse(s.Substring(5, 2), out int mo) || !int.TryParse(s.Substring(8, 2), out int d) ||
                !int.TryParse(s.Substring(11, 2), out int h) || !int.TryParse(s.Substring(14, 2), out int mi) || !int.TryParse(s.Substring(17, 2), out int se)) return null;
            return Local(y, mo, d, h, mi, se);
        }

        static long? Local(int y, int mo, int d, int h, int mi, int se)
        {
            if (y < 1980 || y > 9999 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo) || h < 0 || h > 23 || mi < 0 || mi > 59 || se < 0 || se > 59) return null;
            long minKey = (((((long)y * 16 + mo) * 32 + d) * 32 + h) * 64 + mi) | 1L << 62;
            if (minKey == _cachedMinKey)
                return _cachedMinFt + se * TimeSpan.TicksPerSecond;
            long baseFt = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Local).ToFileTimeUtc();
            _cachedMinKey = minKey;
            _cachedMinFt = baseFt;
            return baseFt + se * TimeSpan.TicksPerSecond;
        }

        // ------------------------------------------------------------------ sound: tags

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint Tag4(byte[] b, int p) => (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);

        /// <summary>An ID3 tag of version 2 in front of MP3 sound: its title, artist, album and track.</summary>
        static void Id3(byte[] b, int blen, FileTags f)
        {
            if (blen < 10 || b[0] != 'I' || b[1] != 'D' || b[2] != '3') return;
            int ver = b[3], flags = b[5];
            if (ver < 2 || ver > 4 || (flags & 0x80) != 0) return;     // (unsynchronised tags are rare: left alone)
            int size = b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9];
            int end = Math.Min(blen, 10 + size), p = 10;
            if ((flags & 0x40) != 0 && ver >= 3 && p + 4 <= end)
                p += ver == 4 ? (b[p] << 21 | b[p + 1] << 14 | b[p + 2] << 7 | b[p + 3]) : 4 + (b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);
            int head = ver == 2 ? 6 : 10;
            while (p + head <= end && b[p] != 0)
            {
                int len = ver == 2 ? b[p + 3] << 16 | b[p + 4] << 8 | b[p + 5]
                        : ver == 4 ? b[p + 4] << 21 | b[p + 5] << 14 | b[p + 6] << 7 | b[p + 7]
                        : b[p + 4] << 24 | b[p + 5] << 16 | b[p + 6] << 8 | b[p + 7];
                if (len <= 0 || len > end - p - head) break;
                if (ver == 2)
                {
                    int id3 = (b[p] << 16) | (b[p + 1] << 8) | b[p + 2];
                    if (id3 == (('T' << 16) | ('T' << 8) | '2')) f.Title = Id3Text(b, p + head, len);
                    else if (id3 == (('T' << 16) | ('P' << 8) | '1')) f.Artist = Id3Text(b, p + head, len);
                    else if (id3 == (('T' << 16) | ('A' << 8) | 'L')) f.Album = Id3Text(b, p + head, len);
                    else if (id3 == (('T' << 16) | ('R' << 8) | 'K')) f.Track = TrackOf(Id3Text(b, p + head, len));
                }
                else
                {
                    uint id4 = Tag4(b, p);
                    if (id4 == (('T' << 24) | ('I' << 16) | ('T' << 8) | '2')) f.Title = Id3Text(b, p + head, len);
                    else if (id4 == (('T' << 24) | ('P' << 16) | ('E' << 8) | '1')) f.Artist = Id3Text(b, p + head, len);
                    else if (id4 == (('T' << 24) | ('A' << 16) | ('L' << 8) | 'B')) f.Album = Id3Text(b, p + head, len);
                    else if (id4 == (('T' << 24) | ('R' << 16) | ('C' << 8) | 'K')) f.Track = TrackOf(Id3Text(b, p + head, len));
                }
                p += head + len;
            }
        }

        /// <summary>A track as tags write it - "3", "03", "3/12" - as a number; 0 when it is none.</summary>
        internal static int TrackOf(string s)
        {
            if (s == null) return 0;
            int n = 0, i = 0;
            while (i < s.Length && s[i] == ' ') i++;
            for (; i < s.Length && s[i] >= '0' && s[i] <= '9' && n < 10000; i++) n = n * 10 + (s[i] - '0');
            return n < 10000 ? n : 0;
        }

        static string Id3Text(byte[] b, int at, int len)
        {
            if (len < 2) return null;
            int enc = b[at], q = at + 1, l = len - 1;
            string s;
            if (enc == 0) s = Latin1.GetString(b, q, l);
            else if (enc == 3) s = Encoding.UTF8.GetString(b, q, l);
            else if (enc == 2) s = Encoding.BigEndianUnicode.GetString(b, q, l & ~1);
            else if (enc != 1) return null;
            else if (l >= 2 && b[q] == 0xFE && b[q + 1] == 0xFF) s = Encoding.BigEndianUnicode.GetString(b, q + 2, (l - 2) & ~1);
            else if (l >= 2 && b[q] == 0xFF && b[q + 1] == 0xFE) s = Encoding.Unicode.GetString(b, q + 2, (l - 2) & ~1);
            else s = Encoding.Unicode.GetString(b, q, l & ~1);
            if (s == null) return null;
            int zero = s.IndexOf('\0');     // (several values are kept apart by zeros: the first)
            return zero >= 0 ? s.Substring(0, zero) : s;
        }

        /// <summary>The old tag of version 1: the last 128 bytes.</summary>
        static void Id3v1(byte[] b, int blen, FileTags f)
        {
            if (blen < 128 || b[0] != 'T' || b[1] != 'A' || b[2] != 'G') return;
            f.Artist = Id3v1Field(b, 33, 30);
            f.Title = Id3v1Field(b, 3, 30);
            f.Album = Id3v1Field(b, 63, 30);
            if (b[125] == 0 && b[126] != 0) f.Track = b[126];      // (version 1.1: the comment's last two bytes are a zero and the track)
        }

        static string Id3v1Field(byte[] b, int at, int maxLen)
        {
            int len = 0;
            while (len < maxLen && b[at + len] != 0) len++;
            while (len > 0 && b[at + len - 1] == ' ') len--;
            int start = 0;
            while (start < len && b[at + start] == ' ') start++;
            return len == start ? "" : Latin1.GetString(b, at + start, len - start);
        }

        static string Song(string artist, string name)
        {
            artist = string.IsNullOrWhiteSpace(artist) ? null : artist.Trim();
            name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            return artist != null && name != null ? artist + " - " + name : name ?? artist;
        }

        /// <summary>FLAC: the block of Vorbis comments among the blocks in front of the sound - gone to by the blocks'
        /// lengths, as a cover picture of a megabyte may come first.</summary>
        static void Flac(Stream s, long n, FileTags f)
        {
            var h = new byte[4];
            s.Position = 0;
            if (ReadFull(s, h, 4) < 4 || h[0] != 'f' || h[1] != 'L' || h[2] != 'a' || h[3] != 'C') return;
            long p = 4;
            for (int blocks = 0; blocks < 64 && p + 4 <= n; blocks++)
            {
                s.Position = p;
                if (ReadFull(s, h, 4) < 4) return;
                int type = h[0] & 0x7F, len = h[1] << 16 | h[2] << 8 | h[3];
                if (type == 4)
                {
                    byte[] buf = _streamHead ?? (_streamHead = new byte[Head]);
                    int got = ReadInto(s, p + 4, buf, (int)Math.Min(len, Math.Min(Head, n - p - 4)));
                    Comments(buf, 0, got, f);
                    return;
                }
                if ((h[0] & 0x80) != 0) return;
                p += 4 + len;
            }
        }

        /// <summary>Ogg (Vorbis or Opus): the comments packet, the second, while it lies in the page it begins in.</summary>
        static void Ogg(byte[] b, int blen, FileTags f)
        {
            int at = Find(b, blen, "\x03vorbis", 0), skip = 7;
            if (at < 0) { at = Find(b, blen, "OpusTags", 0); skip = 8; }
            if (at < 0) return;
            int next = Find(b, blen, "OggS", at);     // (a packet that goes on into the next page has that page's header in it)
            Comments(b, at + skip, next > 0 ? next : blen, f);
        }

        /// <summary>Vorbis comments: a vendor, then "KEY=value" pairs, each with its length (little-endian).</summary>
        static void Comments(byte[] b, int p, int end, FileTags f)
        {
            int I32(int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24;
            if (p + 4 > end) return;
            int vendor = I32(p);
            if (vendor < 0 || vendor > end - p - 8) return;
            p += 4 + vendor;
            int count = I32(p);
            p += 4;
            string name = null, artist = null, album = null, track = null;
            for (int i = 0; i < count && i < 256 && p + 4 <= end; i++)
            {
                int len = I32(p);
                if (len < 0 || len > end - p - 4) break;
                string c = Encoding.UTF8.GetString(b, p + 4, len);
                int eq = c.IndexOf('=');
                if (eq > 0)
                {
                    if (eq == 5 && name == null && string.Compare(c, 0, "TITLE", 0, 5, StringComparison.OrdinalIgnoreCase) == 0) name = c.Substring(6);
                    else if (eq == 6 && artist == null && string.Compare(c, 0, "ARTIST", 0, 6, StringComparison.OrdinalIgnoreCase) == 0) artist = c.Substring(7);
                    else if (eq == 5 && album == null && string.Compare(c, 0, "ALBUM", 0, 5, StringComparison.OrdinalIgnoreCase) == 0) album = c.Substring(6);
                    else if (eq == 11 && track == null && string.Compare(c, 0, "TRACKNUMBER", 0, 11, StringComparison.OrdinalIgnoreCase) == 0) track = c.Substring(12);
                }
                p += 4 + len;
            }
            f.Title = name;
            f.Artist = artist;
            f.Album = album;
            f.Track = TrackOf(track);
        }

        // ------------------------------------------------------------------ PNG, films, documents

        /// <summary>PNG: its time (tIME, UTC) and a title in its text parts, as far as the first stretch holds them.</summary>
        static void Png(byte[] b, int blen, FileTags f)
        {
            int p = 8;
            while (p + 12 <= blen)
            {
                int len = b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3];
                if (len < 0 || len > blen - p - 12) break;
                uint type = Tag4(b, p + 4);
                int d = p + 8;
                if (type == (('t' << 24) | ('I' << 16) | ('M' << 8) | 'E') && len == 7)
                {
                    int y = b[d] << 8 | b[d + 1];
                    if (y >= 1980 && b[d + 2] >= 1 && b[d + 2] <= 12 && b[d + 3] >= 1 && b[d + 3] <= DateTime.DaysInMonth(Math.Min(y, 9999), b[d + 2]) && b[d + 4] < 24 && b[d + 5] < 60 && b[d + 6] < 61)
                        f.Made = new DateTime(y, b[d + 2], b[d + 3], b[d + 4], b[d + 5], Math.Min((int)b[d + 6], 59), DateTimeKind.Utc).ToFileTimeUtc();
                }
                else if ((type == (('t' << 24) | ('E' << 16) | ('X' << 8) | 't') || type == (('i' << 24) | ('T' << 16) | ('X' << 8) | 't')) &&
                         len > 6 && b[d] == 'T' && b[d + 1] == 'i' && b[d + 2] == 't' && b[d + 3] == 'l' && b[d + 4] == 'e' && b[d + 5] == 0)
                {
                    if (type == (('t' << 24) | ('E' << 16) | ('X' << 8) | 't')) f.Title = Latin1.GetString(b, d + 6, len - 6);
                    else
                    {
                        // keyword, a zero, compressed or not, the method, a language and a translated keyword (each ending
                        // in a zero), then the text - plain UTF-8 when not compressed
                        int q = d + 6;
                        if (q + 2 <= d + len && b[q] == 0)
                        {
                            q += 2;
                            for (int z = 0; z < 2 && q < d + len; q++) if (b[q] == 0) z++;
                            if (q <= d + len) f.Title = Encoding.UTF8.GetString(b, q, d + len - q);
                        }
                    }
                }
                else if (type == (('I' << 24) | ('E' << 16) | ('N' << 8) | 'D')) break;
                p += 12 + len;
            }
        }

        /// <summary>
        /// MP4, QuickTime and their kin: when the film was recorded (the creation time in its movie header, UTC, counted
        /// from 1904), and for sound a title and artist where its tags say them.  The movie box is often behind the film
        /// itself: the boxes in front of it are passed over by their lengths, and it is read up to 2 MB.
        /// </summary>
        static void Boxes(Stream s, long n, FileTags f)
        {
            long p = 0;
            var h = new byte[16];
            for (int boxes = 0; boxes < 64 && p + 8 <= n; boxes++)
            {
                s.Position = p;
                if (ReadFull(s, h, 16) < 8) return;
                long size = (uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]);
                int head = 8;
                if (size == 1) { size = (long)(((ulong)(uint)(h[8] << 24 | h[9] << 16 | h[10] << 8 | h[11]) << 32) | (uint)(h[12] << 24 | h[13] << 16 | h[14] << 8 | h[15])); head = 16; }
                else if (size == 0) size = n - p;
                if (size < head || p + size > n) return;
                if (h[4] == 'm' && h[5] == 'o' && h[6] == 'o' && h[7] == 'v')
                {
                    var moov = Read(s, p + head, (int)Math.Min(size - head, 2 << 20));
                    Movie(moov, 0, moov.Length, f);
                    return;
                }
                p += size;
            }
        }

        static void Movie(byte[] b, int p, int end, FileTags f)
        {
            string name = null, artist = null, album = null;
            int track = 0;
            long made = 0;
            void Walk(int from, int to, int depth)
            {
                for (int q = from; q + 8 <= to && depth < 6;)
                {
                    long size = (uint)(b[q] << 24 | b[q + 1] << 16 | b[q + 2] << 8 | b[q + 3]);
                    if (size < 8 || q + size > to) return;
                    uint type = Tag4(b, q + 4);
                    int body = q + 8, stop = q + (int)size;
                    if (type == (('m' << 24) | ('v' << 16) | ('h' << 8) | 'd') && body + 16 <= stop && made == 0)
                    {
                        ulong secs = b[body] == 1 ? (ulong)(uint)(b[body + 4] << 24 | b[body + 5] << 16 | b[body + 6] << 8 | b[body + 7]) << 32 | (uint)(b[body + 8] << 24 | b[body + 9] << 16 | b[body + 10] << 8 | b[body + 11])
                                                  : (uint)(b[body + 4] << 24 | b[body + 5] << 16 | b[body + 6] << 8 | b[body + 7]);
                        if (secs > 0 && secs < 6_000_000_000UL)
                            made = Movie1904.AddSeconds(secs).ToFileTimeUtc();
                    }
                    else if (type == (('u' << 24) | ('d' << 16) | ('t' << 8) | 'a') || type == (('i' << 24) | ('l' << 16) | ('s' << 8) | 't')) Walk(body, stop, depth + 1);
                    else if (type == (('m' << 24) | ('e' << 16) | ('t' << 8) | 'a')) Walk(body + 4, stop, depth + 1);      // (a full box: four bytes of version and flags first)
                    else if ((type == ((0xA9u << 24) | ('n' << 16) | ('a' << 8) | 'm') ||
                              type == ((0xA9u << 24) | ('A' << 16) | ('R' << 8) | 'T') ||
                              type == ((0xA9u << 24) | ('a' << 16) | ('l' << 8) | 'b') ||
                              type == (('t' << 24) | ('r' << 16) | ('k' << 8) | 'n')) &&
                             body + 16 <= stop && b[body + 4] == 'd' && b[body + 5] == 'a' && b[body + 6] == 't' && b[body + 7] == 'a')
                    {
                        int dlen = (int)(uint)(b[body] << 24 | b[body + 1] << 16 | b[body + 2] << 8 | b[body + 3]);
                        if (dlen >= 16 && body + dlen <= stop)
                        {
                            // (a track is no text: two bytes of nothing, the track, the number of tracks)
                            if (type == (('t' << 24) | ('r' << 16) | ('k' << 8) | 'n')) { if (dlen >= 20) track = b[body + 18] << 8 | b[body + 19]; }
                            else
                            {
                                string text = Encoding.UTF8.GetString(b, body + 16, dlen - 16);
                                if (type == ((0xA9u << 24) | ('n' << 16) | ('a' << 8) | 'm')) name = text;
                                else if (type == ((0xA9u << 24) | ('A' << 16) | ('R' << 8) | 'T')) artist = text;
                                else album = text;
                            }
                        }
                    }
                    q = stop;
                }
            }
            Walk(p, end, 0);
            f.Title = name;
            f.Artist = artist;
            f.Album = album;
            f.Track = track;
            f.Made = made;
        }

        static readonly Regex PdfTitle = new Regex(@"/Title\s*(\((?:\\.|[^\\)])*\)|<[0-9A-Fa-f\s]*>)", RegexOptions.CultureInvariant);
        static readonly Regex PdfDate = new Regex(@"/CreationDate\s*\(D:(\d{4})(\d{2})(\d{2})(\d{2})?(\d{2})?(\d{2})?\s*([Zz+\-])?\s*(\d{2})?'?(\d{2})?", RegexOptions.CultureInvariant);
        static readonly Regex XmpTitle = new Regex(@"<dc:title>\s*<rdf:Alt>\s*<rdf:li[^>]*>([^<]{1,200})</rdf:li>", RegexOptions.CultureInvariant);
        static readonly Regex XmpDate = new Regex(@"<xmp:CreateDate>(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):?(\d{2})?", RegexOptions.CultureInvariant);

        /// <summary>PDF: the title and the creation date in its information (or its XMP notes), in its first stretch or
        /// its last 64 KB - not where they are packed into a stream of objects.</summary>
        static void Pdf(byte[] head, int headLen, byte[] tail, int tailLen, FileTags f)
        {
            string title = null;
            long when = 0;
            void Scan(byte[] part, int partLen)
            {
                if (part == null || partLen <= 0 || (title != null && when != 0)) return;
                string text = Latin1.GetString(part, 0, partLen);
                if (title == null)
                {
                    var t = PdfTitle.Match(text);
                    if (t.Success) title = PdfString(t.Groups[1].Value);
                    else
                    {
                        var x = XmpTitle.Match(text);
                        if (x.Success) title = Encoding.UTF8.GetString(Latin1.GetBytes(x.Groups[1].Value));
                    }
                }
                if (when == 0)
                {
                    var d = PdfDate.Match(text);
                    if (d.Success)
                    {
                        int G(int i, int fallback) => d.Groups[i].Success && d.Groups[i].Value.Length > 0 ? int.Parse(d.Groups[i].Value) : fallback;
                        if (d.Groups[7].Success && d.Groups[7].Value.Length > 0 && G(1, 0) >= 1980 && G(2, 0) is int mo && mo >= 1 && mo <= 12 && G(3, 0) is int day && day >= 1 && day <= DateTime.DaysInMonth(G(1, 0), mo))
                        {
                            // a time with its offset from UTC
                            var at = new DateTime(G(1, 0), mo, day, Math.Min(G(4, 0), 23), Math.Min(G(5, 0), 59), Math.Min(G(6, 0), 59), DateTimeKind.Utc);
                            int sign = d.Groups[7].Value == "-" ? -1 : d.Groups[7].Value == "+" ? 1 : 0;
                            at = at.AddMinutes(-sign * (G(8, 0) * 60 + G(9, 0)));
                            when = at.ToFileTimeUtc();
                        }
                        else when = Local(G(1, 0), G(2, 0), G(3, 0), G(4, 0), G(5, 0), G(6, 0)) ?? 0;
                    }
                    else
                    {
                        var x = XmpDate.Match(text);
                        if (x.Success) when = Local(int.Parse(x.Groups[1].Value), int.Parse(x.Groups[2].Value), int.Parse(x.Groups[3].Value), int.Parse(x.Groups[4].Value),
                                                    int.Parse(x.Groups[5].Value), x.Groups[6].Success && x.Groups[6].Value.Length > 0 ? int.Parse(x.Groups[6].Value) : 0) ?? 0;
                    }
                }
            }
            Scan(tail, tailLen);
            Scan(head, headLen);
            f.Title = title;
            f.Made = when;
        }

        /// <summary>A PDF string - (literal, with its escapes) or &lt;hex&gt; - as text: UTF-16 where it begins with its mark,
        /// else the PDF's own encoding, which is Latin-1 for the letters people use.</summary>
        static string PdfString(string s)
        {
            var bytes = new System.Collections.Generic.List<byte>();
            if (s.StartsWith("<"))
            {
                string hex = Regex.Replace(s.Substring(1, s.Length - 2), @"\s", "");
                if (hex.Length % 2 == 1) hex += "0";
                for (int i = 0; i + 1 < hex.Length; i += 2) bytes.Add(Convert.ToByte(hex.Substring(i, 2), 16));
            }
            else
            {
                for (int i = 1; i < s.Length - 1; i++)
                {
                    char c = s[i];
                    if (c != '\\' || i + 1 >= s.Length - 1) { bytes.Add((byte)c); continue; }
                    char e = s[++i];
                    if (e >= '0' && e <= '7')
                    {
                        int v = e - '0';
                        for (int k = 0; k < 2 && i + 1 < s.Length - 1 && s[i + 1] >= '0' && s[i + 1] <= '7'; k++) v = v * 8 + (s[++i] - '0');
                        bytes.Add((byte)v);
                    }
                    else bytes.Add((byte)(e == 'n' ? '\n' : e == 'r' ? '\r' : e == 't' ? '\t' : e == 'b' ? '\b' : e == 'f' ? '\f' : e));
                }
            }
            var b = bytes.ToArray();
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, (b.Length - 2) & ~1);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            return Latin1.GetString(b);
        }

        static int ReadFull(Stream s, byte[] b, int n)
        {
            int got = 0;
            while (got < n)
            {
                int k = s.Read(b, got, n - got);
                if (k <= 0) break;
                got += k;
            }
            return got;
        }

        static int Find(byte[] b, int blen, string what, int from)
        {
            for (int i = Math.Max(0, from); i + what.Length <= blen; i++)
            {
                int k = 0;
                while (k < what.Length && b[i + k] == what[k]) k++;
                if (k == what.Length) return i;
            }
            return -1;
        }
    }
}
