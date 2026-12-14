using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// Is this the whole file?  A deleted file's clusters being free says only that nothing owns them now; what
    /// they hold has to be looked at.  Many kinds of file can vouch for themselves: a PNG picture and a ZIP archive
    /// (and so every .docx, .xlsx, .pptx, .jar ...) carry check sums of their contents; a JPEG, a PDF, an MP4 film
    /// or a WAV sound begin, end and add up in ways a file that was cut short or partly written over does not.  The
    /// kind is told from the contents themselves, not from the name.
    /// <para>What each answer is worth is said with it: "every byte" means the file's own check sums were worked out
    /// again over all of it; "structure" means it begins, ends and adds up as its kind must - a strong sign, not
    /// proof, as a stretch in the middle is not looked at byte by byte; "no check" means the kind has none.</para>
    /// </summary>
    public static partial class FileChecks
    {
        public enum Result : byte
        {
            NoCheck,    // a kind of file that cannot vouch for itself
            Structure,  // begins, ends and adds up as its kind must
            EveryByte,  // its own check sums are right over all of it
            Broken,     // not the whole file: cut short, or partly something else
            Unsure,     // adds up as its kind must, but something speaks against it (blank where its kind is packed tight ...)
        }

        /// <summary>
        /// Which clusters of a file hold nothing but zeros.  An SSD erases what is deleted a stretch at a time, so a
        /// file can add up as its kind must and still have holes.  Zeros are nothing unusual in a header, in padding
        /// or in sound that was never packed; in packed pictures, film and sound they do not happen - a kind that
        /// knows where its packed part lies asks how many blank clusters lie in it (<see cref="In"/>).
        /// </summary>
        public sealed class Blanks
        {
            public readonly int Cluster;
            long[] _runs = Array.Empty<long>();    // byte offsets, in pairs [start, end)
            public int Runs { get; private set; }
            public long UnmappedFrom { get; private set; } = long.MaxValue;
            public long Total;

            public Blanks(int cluster) { Cluster = cluster; }

            /// <summary>The cluster that begins at <paramref name="offset"/> is blank (told in rising order).</summary>
            public void Add(long offset)
            {
                Total++;
                if (UnmappedFrom != long.MaxValue) return;
                if (Runs > 0 && End(Runs - 1) == offset) { _runs[2 * Runs - 1] += Cluster; return; }
                if (Runs == 1 << 16) { UnmappedFrom = offset; return; }
                if (2 * Runs == _runs.Length) Array.Resize(ref _runs, Math.Max(8, _runs.Length * 2));
                _runs[2 * Runs] = offset;
                _runs[2 * Runs + 1] = offset + Cluster;
                Runs++;
            }

            public long Start(int run) => _runs[2 * run];
            public long End(int run) => _runs[2 * run + 1];

            int Reaching(long from)
            {
                int lo = 0, hi = Runs;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (End(mid) <= from) lo = mid + 1; else hi = mid;
                }
                return lo;
            }

            /// <summary>How many blank clusters lie wholly inside the stretch from <paramref name="from"/> to <paramref name="to"/>.</summary>
            public long In(long from, long to)
            {
                long n = 0;
                for (int r = Reaching(from); r < Runs && Start(r) < to; r++)
                {
                    long start = Start(r), first = Math.Max(0, from - start);
                    n += Math.Max(0, (Math.Min(to, End(r)) - start) / Cluster - (first + Cluster - 1) / Cluster);
                }
                return n;
            }

            /// <summary>Where the first blank cluster begins that reaches into the stretch from <paramref name="from"/>
            /// to <paramref name="to"/>; -1 when none does.</summary>
            public long First(long from, long to)
            {
                int r = Reaching(from);
                if (r == Runs || Start(r) >= to || to <= from) return -1;
                return Start(r) + Math.Max(0, from - Start(r)) / Cluster * Cluster;
            }
        }

        /// <summary>What a walk throws when it meets something that cannot be part of the file's kind.</summary>
        internal sealed class Malformed : Exception { }

        /// <summary>Looks at the whole of <paramref name="s"/> (a file named <paramref name="name"/>, which may be
        /// sought in) and says what it found, in <paramref name="what"/> in plain words.</summary>
        public static Result Check(string name, Stream s, out string what) => Check(name, s, out what, out _);

        /// <summary>The same, also saying which kind of file the contents were taken for ("jpeg", "zip" ...; null:
        /// none known).  <paramref name="blank"/>: its clusters that hold only zeros, when the caller has looked.</summary>
        public static Result Check(string name, Stream s, out string what, out string kind, Blanks blank = null)
        {
            long len = s.Length;
            what = "";
            kind = null;
            if (len == 0) return Result.NoCheck;
            var h = new byte[512];
            s.Position = 0;
            int n = ReadUpTo(s, h, h.Length);
            string ext = Extension(name).ToLowerInvariant();
            long from = 0;
            try
            {
                if (n >= 10 && At(h, n, 0, "ID3") && h[3] >= 2 && h[3] <= 4 && h[4] == 0 && (h[6] | h[7] | h[8] | h[9]) < 0x80)
                {
                    // a tag in front, as music programs write it (title, cover picture): the sound begins after it
                    from = 10 + (h[6] << 21 | h[7] << 14 | h[8] << 7 | h[9]) + ((h[5] & 0x10) != 0 ? 10 : 0);
                    if (from >= len) { what = "sound: the tag in front of it says it is longer than the file"; return Result.Broken; }
                    s.Position = from;
                    n = ReadUpTo(s, h, h.Length);
                }
                switch (kind = Kind(ext, h, n, from > 0))
                {
                    case "png": return Png(s, len, out what);
                    case "jpeg": return Jpeg(s, blank, out what);
                    case "gif": return Gif(s, out what);
                    case "zip": return Zip(s, len, out what);
                    case "pdf": return Pdf(s, len, out what);
                    case "bmff": return Boxes(s, len, blank, out what);
                    case "riff": return Riff(s, len, out what);
                    case "bmp": return Bmp(h, n, len, out what);
                    case "sqlite": return Sqlite(h, n, len, out what);
                    case "7z": return SevenZip(s, h, n, len, blank, out what);
                    case "ole": return Ole(h, n, len, out what);
                    case "frames": return Frames(s, len, from, SoundTypes.Contains(ext), out what);
                    case "flac": return Flac(s, len, from, out what);
                    case "ogg": return Ogg(s, len, out what);
                    case "iff": return Iff(s, len, h[0] == 'A' ? 4 : 0, out what);
                    case "midi": return Midi(s, h, n, len, out what);
                    case "mkv": return Matroska(s, len, blank, out what);
                    case "asf": return Asf(s, len, out what);
                    case "ts": return Ts(s, len, h, n, out what);
                    case "ps": return Ps(s, len, out what);
                    case "flv": return Flv(s, h, n, len, out what);
                    case "tiff": return Tiff(s, h, n, len, blank, out what);
                    case "ico": return Ico(s, h, n, len, out what);
                    case "psd": return Psd(s, h, n, len, out what);
                    case "gzip": return Gzip(s, len, out what);
                    case "rar": return Rar(s, h, n, len, blank, out what);
                    case "cab": return Cab(s, len, out what);
                    case "iso": return Iso(s, len, out what);
                    case "pe": return Pe(s, h, n, len, out what);
                    case "font": return Font(s, h, n, len, out what);
                    case "woff": return Woff(h, n, len, out what);
                }
            }
            catch (EndOfStreamException)
            {
                what = "ends in the middle of one of its parts";
                return Result.Broken;
            }
            catch (Malformed)
            {
                what = "something else where one of its parts should begin";
                return Result.Broken;
            }
            if (from > 0) return Result.NoCheck;
            // Windows keeps packed copies of its own files, and the differences between two versions of one, under the
            // files' own names (in WinSxS): they are what they should be, though not what their names say
            if (n >= 8 && h[0] == 'D' && h[1] == 'C' && h[3] == 1 && h[2] >= 'A' && h[2] <= 'Z') return Result.NoCheck;
            if (At(h, n, 4, "PA3") || At(h, n, 0, "PA3")) return Result.NoCheck;
            // nothing in the contents says what it is: does it at least begin as its name says it should?
            if (FileSignatures.Check(name, h, n) == FileSignatures.Differs)
            {
                // Not as its type begins - but files are saved under the wrong name every day (a web page as .xls,
                // RTF as .doc).  One that reads as text from start to end may be such a file, or another file's text.
                if (Text(s, h, n, out _) == Result.Structure)
                {
                    what = "does not begin as a file of its type does, but reads as text from start to end: text saved under this name, or another file's";
                    return Result.Unsure;
                }
                what = "does not begin as a file of its type does";
                if (!LooseTypes.Contains(ext)) return Result.Broken;
                what += ": another file's contents, or a file of another kind under this name";
                return Result.Unsure;
            }
            if (TextTypes.Contains(ext)) return Text(s, h, n, out what);
            return Result.NoCheck;
        }

        // ------------------------------------------------------------------ which kind

        internal static readonly HashSet<string> TextTypes = new HashSet<string>(
            ("txt csv tsv log json xml html htm md ini cfg conf yaml yml c h cpp hpp cs js ts jsx tsx py java css sql ps1 bat cmd sh tex srt vtt svg " +
             "rs go kt swift php rb pl lua toml props csproj sln xaml config gitignore rtf ass ssa sub lrc m3u m3u8 cue nfo vcf ics reg inf url").Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>Types whose name promises less than a picture's or a film's does: among the files of a PC that are
        /// there and whole, these are the ones found to hold something else than their name says - packed data
        /// named .gz, a program's own format named .ico or .cab, Windows' packed copies of its programs.  One of
        /// these that does not begin as its type does is a maybe, not a no.</summary>
        static readonly HashSet<string> LooseTypes = new HashSet<string>(
            "gz tgz ico cur exe dll sys ocx scr mui pyd node cab doc xls ppt msi msg lib class ttf otf db3".Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>Sound that is nothing but frames one after another, with no beginning of its own to go by.</summary>
        internal static readonly HashSet<string> SoundTypes = new HashSet<string>("mp3 mp2 mp1 mpga aac adts".Split(' '), StringComparer.OrdinalIgnoreCase);

        internal static string Extension(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot < 0 || dot < name.LastIndexOf('\\') ? "" : name.Substring(dot + 1);
        }

        internal static bool At(byte[] h, int n, int at, string text)
        {
            if (at + text.Length > n) return false;
            for (int i = 0; i < text.Length; i++)
                if (h[at + i] != (byte)text[i]) return false;
            return true;
        }

        internal static bool Begins(byte[] h, int n, byte[] with)
        {
            if (n < with.Length) return false;
            for (int i = 0; i < with.Length; i++)
                if (h[i] != with[i]) return false;
            return true;
        }

        /// <summary>The kind the contents themselves say they are.  <paramref name="tagged"/>: a music tag came
        /// first, and <paramref name="h"/> is what follows it.</summary>
        internal static string Kind(string ext, byte[] h, int n, bool tagged)
        {
            if (tagged) return At(h, n, 0, "fLaC") ? "flac" : "frames";
            if (At(h, n, 0, "\x89PNG\r\n\x1A\n")) return "png";
            if (At(h, n, 0, "\u00FF\u00D8\u00FF")) return "jpeg";
            if (At(h, n, 0, "GIF87a") || At(h, n, 0, "GIF89a")) return "gif";
            if (At(h, n, 0, "PK\x03\x04") || At(h, n, 0, "PK\x05\x06")) return "zip";
            if (At(h, n, 0, "%PDF-")) return "pdf";
            if (At(h, n, 4, "ftyp") || At(h, n, 4, "styp") || At(h, n, 4, "jP  ")) return "bmff";
            if (At(h, n, 0, "RIFF") && n >= 12) return "riff";
            if (At(h, n, 0, "SQLite format 3\0")) return "sqlite";
            if (At(h, n, 0, "7z\u00BC\u00AF'\u001C")) return "7z";
            if (At(h, n, 0, "\u00D0\u00CF\u0011\u00E0\u00A1\u00B1\u001A\u00E1")) return "ole";
            if (At(h, n, 0, "fLaC")) return "flac";
            if (At(h, n, 0, "OggS")) return "ogg";
            if (At(h, n, 0, "\u001AE\u00DF\u00A3")) return "mkv";
            if (Begins(h, n, AsfHeader)) return "asf";
            if (At(h, n, 0, "FLV\x01")) return "flv";
            if (At(h, n, 0, "\u0000\u0000\u0001\u00BA")) return "ps";
            if (At(h, n, 0, "FORM") && (At(h, n, 8, "AIF") || At(h, n, 8, "ILBM") || At(h, n, 8, "8SVX") || At(h, n, 8, "ANIM"))) return "iff";
            if (At(h, n, 0, "AT&TFORM") && At(h, n, 12, "DJV")) return "iff";
            if (At(h, n, 0, "MThd") && n >= 14 && BE32(h, 4) == 6) return "midi";
            if (At(h, n, 0, "II*\u0000") || At(h, n, 0, "MM\u0000*")) return "tiff";
            if (At(h, n, 0, "8BPS")) return "psd";
            if (At(h, n, 0, "\u001F\u008B\u0008")) return "gzip";
            if (At(h, n, 0, "Rar!\x1A\x07")) return "rar";
            if (At(h, n, 0, "MSCF")) return "cab";
            if (At(h, n, 0, "wOFF") || At(h, n, 0, "wOF2")) return "woff";
            if ((At(h, n, 0, "OTTO") && n >= 12 && BE16(h, 4) <= 512) || (At(h, n, 0, "ttcf") && n >= 12 && h[4] == 0)) return "font";
            if (At(h, n, 0, "MZ") && n >= 0x40)
            {
                long pe = LE32(h, 0x3C);
                if (pe + 4 <= n && At(h, n, (int)pe, "PE\0\0")) return "pe";
            }
            // kinds whose beginning is too short to go by on its own, or that have none: taken only with their name
            switch (ext)
            {
                case "bmp": case "dib":
                    if (At(h, n, 0, "BM")) return "bmp";
                    break;
                case "mov": case "qt": case "mp4": case "m4v": case "m4a":
                    if (At(h, n, 4, "moov") || At(h, n, 4, "mdat") || At(h, n, 4, "wide") || At(h, n, 4, "free") || At(h, n, 4, "skip") || At(h, n, 4, "pnot")) return "bmff";
                    break;
                case "mp3": case "mp2": case "mp1": case "mpga": case "aac": case "adts":
                    return "frames";
                case "ttf": case "otf": case "ttc": case "dfont":
                    if (At(h, n, 0, "\u0000\u0001\u0000\u0000") || At(h, n, 0, "true")) return "font";
                    break;
                case "ico": case "cur":
                    if (n >= 6 && h[0] == 0 && h[1] == 0 && (h[2] == 1 || h[2] == 2) && h[3] == 0) return "ico";
                    break;
                case "exe": case "dll":
                    // (Windows keeps the icons of installed programs in files named .exe; the first picture of an icon
                    // lies right behind its list)
                    if (n >= 22 && h[0] == 0 && h[1] == 0 && h[2] == 1 && h[3] == 0 && LE16(h, 4) > 0 && LE32(h, 18) == 6 + 16 * LE16(h, 4)) return "ico";
                    break;
                case "orf": case "rw2": case "raw":
                    if (At(h, n, 0, "IIR") || At(h, n, 0, "IIU\0") || At(h, n, 0, "MMOR")) return "tiff";
                    break;
                case "ts": case "m2ts": case "mts": case "m2t": case "tp": case "trp":
                    if (TsPacket(h, n, out _) > 0) return "ts";
                    break;
                case "iso":
                    return "iso";
            }
            return null;
        }

        // ------------------------------------------------------------------ reading

        internal static int ReadUpTo(Stream s, byte[] b, int n)
        {
            int got = 0, k;
            while (got < n && (k = s.Read(b, got, n - got)) > 0) got += k;
            return got;
        }

        internal static void Need(Stream s, byte[] b, int n)
        {
            if (ReadUpTo(s, b, n) < n) throw new EndOfStreamException();
        }

        internal static uint BE32(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);
        internal static int LE16(byte[] b, int at) => b[at] | b[at + 1] << 8;
        internal static uint LE32(byte[] b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);
        internal static long LE64(byte[] b, int at) => (long)(LE32(b, at) | (ulong)LE32(b, at + 4) << 32);

        static byte[] ReadBuffer(long length) => new byte[(int)Math.Min(64 * 1024, length)];

        /// <summary>A stream a byte at a time, without a call into it for each byte.</summary>
        sealed class Bytes
        {
            readonly Stream _s;
            readonly byte[] _b;
            int _at, _n;

            public Bytes(Stream s, long from) { _s = s; _b = ReadBuffer(s.Length); s.Position = from; }

            /// <summary>The next byte; past the end, the file is cut short.</summary>
            public int Next()
            {
                if (_at == _n)
                {
                    _n = _s.Read(_b, 0, _b.Length);
                    _at = 0;
                    if (_n <= 0) throw new EndOfStreamException();
                }
                return _b[_at++];
            }

            public void Skip(long n)
            {
                while (n > 0)
                {
                    if (_at == _n) { Next(); _at--; }
                    int k = (int)Math.Min(n, _n - _at);
                    _at += k;
                    n -= k;
                }
            }
        }

        internal static int BE16(byte[] b, int at) => b[at] << 8 | b[at + 1];
        internal static long BE64(byte[] b, int at) => (long)((ulong)BE32(b, at) << 32 | BE32(b, at + 4));

        /// <summary>
        /// A file read forward through one buffer, with its place known and settable: for kinds that are a chain of
        /// parts, each saying how long it is.  Going past the end is the file being cut short
        /// (<see cref="EndOfStreamException"/>).
        /// </summary>
        internal sealed class Reader
        {
            readonly Stream _s;
            readonly byte[] _b;
            long _start;        // the place in the file of _b[0]
            int _at, _n;
            public readonly long Length;

            public Reader(Stream s, long from) { _s = s; Length = s.Length; _b = ReadBuffer(Length); _start = from; }

            public long Position => _start + _at;

            // For a check that goes through the bytes itself (JpegScan takes the bytes of picture data straight from
            // here): what is held, the next byte's place in it, how far it is filled, and where in the file it begins.
            // Past End, Next() fetches more.
            internal byte[] Held => _b;
            internal int At { get => _at; set => _at = value; }
            internal int End => _n;
            internal long Start => _start;

            public void Seek(long to)
            {
                if (to >= _start && to <= _start + _n) _at = (int)(to - _start);
                else { _start = to; _at = _n = 0; }
            }

            public void Skip(long n) => Seek(Position + n);

            bool Fill()
            {
                _start += _n;
                _at = _n = 0;
                if (_start >= Length || _start < 0) return false;
                _s.Position = _start;
                // A short read can end just before a bad sector beyond the file being checked. Consume
                // what the stream supplied before asking for more.
                _n = _s.Read(_b, 0, (int)Math.Min(_b.Length, Length - _start));
                return _n > 0;
            }

            public int Next()
            {
                if (_at == _n && !Fill()) throw new EndOfStreamException();
                return _b[_at++];
            }

            public void Take(byte[] into, int at, int n)
            {
                while (n > 0)
                {
                    if (_at == _n && !Fill()) throw new EndOfStreamException();
                    int k = Math.Min(n, _n - _at);
                    Buffer.BlockCopy(_b, _at, into, at, k);
                    _at += k; at += k; n -= k;
                }
            }

            /// <summary>
            /// Moves on to the next byte that is <paramref name="x"/> or <paramref name="y"/>, without taking it - but not
            /// as far as <paramref name="stop"/>: true when one is there before it, false (at <paramref name="stop"/>, or
            /// at the end of the file) when none is.  A search that goes byte by byte for a mark passes over everything
            /// else this way, far quicker than a byte at a time.
            /// </summary>
            public bool SkipUntil(byte x, byte y, long stop)
            {
                while (Position < stop)
                {
                    if (_at == _n && !Fill()) return false;
                    int end = (int)Math.Min(_n, stop - _start);
                    int i = x == y ? Array.IndexOf(_b, x, _at, end - _at) : IndexOfEither(_b, x, y, _at, end);
                    if (i >= 0)
                    {
                        _at = i;
                        return true;
                    }
                    _at = end;
                }
                return false;
            }

            static int IndexOfEither(byte[] b, byte x, byte y, int from, int end)
            {
                for (int i = from; i < end; i++)
                    if (b[i] == x || b[i] == y) return i;
                return -1;
            }

            /// <summary>The next <paramref name="n"/> bytes without moving on; false when the file ends before.</summary>
            public bool Peek(byte[] into, int n)
            {
                long here = Position;
                if (Length - here < n) return false;
                Take(into, 0, n);
                Seek(here);
                return true;
            }
        }

        /// <summary>A stretch of a stream as a stream of its own (an entry of an archive, for unpacking).</summary>
        internal sealed class Part : Stream
        {
            readonly Stream _s;
            readonly long _end;
            long _pos;

            public Part(Stream s, long from, long length) { _s = s; _pos = from; _end = from + length; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_pos >= _end) return 0;
                _s.Position = _pos;
                int n = _s.Read(buffer, offset, (int)Math.Min(count, _end - _pos));
                _pos += n;
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>The check sum PNG and ZIP use (CRC-32).  Start with 0xFFFFFFFF; the sum is the result with every bit turned.
        /// (Eight bytes are taken at a step, each through a table of its own: the sum of a whole file is worked out
        /// again for every PNG, ZIP and GZIP that is checked, and a byte at a time was the slowest part of that.)</summary>
        public static unsafe uint Crc(uint crc, byte[] b, int at, int n)
        {
            if (n <= 0) return crc;
            fixed (byte* bp = b)
            fixed (uint* t = CrcTable)
            {
                byte* p = bp + at;
                byte* end = p + n;
                for (; p + 8 <= end; p += 8)
                {
                    uint lo = crc ^ *(uint*)p;
                    uint hi = *(uint*)(p + 4);
                    crc = t[1792 + (lo & 0xFF)] ^ t[1536 + ((lo >> 8) & 0xFF)] ^ t[1280 + ((lo >> 16) & 0xFF)] ^ t[1024 + (lo >> 24)] ^
                          t[768 + (hi & 0xFF)] ^ t[512 + ((hi >> 8) & 0xFF)] ^ t[256 + ((hi >> 16) & 0xFF)] ^ t[hi >> 24];
                }
                for (; p < end; p++) crc = t[(crc ^ *p) & 0xFF] ^ (crc >> 8);
            }
            return crc;
        }

        /// <summary>Eight tables of 256, one behind the other: the first is the sum's own, each further one what the
        /// one before gives a byte later.</summary>
        internal static readonly uint[] CrcTable = MakeCrcTable();

        static uint[] MakeCrcTable()
        {
            var t = new uint[8 * 256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            for (int k = 1; k < 8; k++)
                for (int i = 0; i < 256; i++) t[k * 256 + i] = t[(k - 1) * 256 + i] >> 8 ^ t[t[(k - 1) * 256 + i] & 0xFF];
            return t;
        }

        // ------------------------------------------------------------------ pictures

        /// <summary>PNG: a row of parts, each with its length, its name and a check sum of its contents, from the
        /// header part to the end part.</summary>
        static Result Png(Stream s, long len, out string what)
        {
            s.Position = 8;
            var head = new byte[8];
            var sum = new byte[4];
            var buf = ReadBuffer(len);
            for (bool first = true; ; first = false)
            {
                Need(s, head, 8);
                long size = BE32(head, 0);
                if (first && (size != 13 || !At(head, 8, 4, "IHDR"))) { what = "PNG picture: does not begin with its header part"; return Result.Broken; }
                if (size > len - s.Position - 4) { what = "PNG picture: a part runs past the end of the file"; return Result.Broken; }
                uint crc = Crc(0xFFFFFFFF, head, 4, 4);
                for (long left = size; left > 0;)
                {
                    int k = (int)Math.Min(left, buf.Length);
                    Need(s, buf, k);
                    crc = Crc(crc, buf, 0, k);
                    left -= k;
                }
                Need(s, sum, 4);
                if (BE32(sum, 0) != ~crc) { what = "PNG picture: the check sum of one of its parts is wrong"; return Result.Broken; }
                if (At(head, 8, 4, "IEND")) { what = "PNG picture: the check sum of every part is right"; return Result.EveryByte; }
            }
        }

        /// <summary>What is said of a JPEG whose picture data was taken apart block by block, and came out right.</summary>
        internal const string Unpacked = "blocks of the picture unpack";

        /// <summary>
        /// JPEG: parts that each begin with a mark and (but for the picture data itself) say their length, up to the
        /// end mark.  It has no check sums - but the picture data of the common kind (one pass, as cameras and phones
        /// write it) is taken apart block by block, as a viewer would (<see cref="JpegScan"/>): anything else in its
        /// place stops making sense within a few hundred bytes.  A progressive picture is only held against its marks.
        /// </summary>
        static Result Jpeg(Stream s, Blanks blank, out string what)
        {
            var j = new JpegScan(s);
            bool scan = false, unpacked = true;
            long data = 0;  // where the picture data begins
            while (j.Header())
            {
                if (!scan) data = j.Data;
                scan = true;
                if (j.Units == 0)
                {
                    j.Skip();
                    unpacked = false;
                    continue;
                }
                long done = j.Whole();
                if (done < j.Units)
                {
                    // (zeros unpack as flat blocks for as long as they last: an erased stretch is told by its being blank,
                    // and where unpacking gives up after it says nothing about where it lies)
                    long erased = blank == null ? 0 : blank.In(j.Data, s.Length);
                    what = erased > 0 ? $"JPEG picture: {erased:N0} clusters of its picture data are blank - erased"
                                      : $"JPEG picture: its picture data stops making sense {done * 100 / j.Units}% of the way through - written over from there";
                    return Result.Broken;
                }
            }
            what = j.Frame && scan ? "JPEG picture: every part in place, up to its end mark" : "JPEG picture: ends without any picture in it";
            if (!j.Frame || !scan) return Result.Broken;
            // Zeros in the picture data: a flat part of a picture packs to just that, so a blank cluster there is no
            // proof of anything.  Where every block was unpacked, the blocks are the answer - zeros in place of what
            // the picture held would not have come out to its size.  Where they were not (a progressive picture),
            // it is a maybe.  (In the notes a camera puts in front, zeros are nothing unusual at all.)
            if (unpacked)
            {
                what = $"JPEG picture: every part in place, and all {j.Blocks:N0} {Unpacked}";
                return Result.Structure;
            }
            long holes = blank == null ? 0 : blank.In(data, j.Position);
            if (holes == 0) return Result.Structure;
            what = $"JPEG picture: every part in place, but {holes:N0} clusters of its picture data are blank: erased, or a flat part of the picture";
            return Result.Unsure;
        }

        /// <summary>GIF: a header, then blocks - pictures and extensions, each made of small pieces that say their
        /// length - up to the end mark.  Every picture is unpacked as a viewer unpacks it (its dots are counted, not
        /// kept): the codes it is packed in must each be one that can stand there, and give at least as many dots
        /// as the picture has.  Other data in their place stops making sense within a few bytes.</summary>
        static Result Gif(Stream s, out string what)
        {
            var r = new Bytes(s, 6);
            r.Skip(4);
            int packed = r.Next();
            r.Skip(2);
            if ((packed & 0x80) != 0) r.Skip(3L << ((packed & 7) + 1));
            int pictures = 0;
            var stands = new ushort[4096];      // each new code adds one dot to a prior code, at most 4096 dots
            while (true)
            {
                int block = r.Next();
                if (block == 0x3B)
                {
                    what = pictures > 0 ? $"GIF picture: every block in place up to its end mark, and {(pictures == 1 ? "the picture unpacks" : "all " + pictures.ToString("N0") + " pictures unpack")}" : "GIF picture: ends without any picture in it";
                    return pictures > 0 ? Result.Structure : Result.Broken;
                }
                if (block == 0x21)
                {
                    r.Next();
                    for (int piece = r.Next(); piece != 0; piece = r.Next()) r.Skip(piece);
                    continue;
                }
                if (block != 0x2C) { what = "GIF picture: something else where one of its blocks should begin"; return Result.Broken; }
                r.Skip(4);
                long dots = r.Next() | r.Next() << 8;
                dots *= r.Next() | r.Next() << 8;
                packed = r.Next();
                if ((packed & 0x80) != 0) r.Skip(3L << ((packed & 7) + 1));
                pictures++;
                int least = r.Next();
                if (least < 1 || least > 11) { what = $"GIF picture: picture {pictures:N0} is not packed as a GIF packs"; return Result.Broken; }
                int clear = 1 << least, next = clear + 2, bits = least + 1, before = -1, have = 0;
                uint held = 0;
                long got = 0;
                bool over = false, wrong = false;
                for (int piece = r.Next(); piece != 0; piece = r.Next())
                    for (int i = 0; i < piece; i++)
                    {
                        int c = r.Next();
                        if (over) continue;
                        held |= (uint)c << have;
                        have += 8;
                        while (have >= bits && !over)
                        {
                            int code = (int)(held & ((1u << bits) - 1));
                            held >>= bits;
                            have -= bits;
                            if (code == clear) { next = clear + 2; bits = least + 1; before = -1; continue; }
                            if (code == clear + 1) { over = true; break; }
                            int was = before < 0 ? 0 : before < clear ? 1 : stands[before];
                            // (a code may be the very one that is being made: the one before it, and its first dot again)
                            if (code > next || (code == next && before < 0) || code >= 4096) { wrong = over = true; break; }
                            got += code < clear ? 1 : code < next ? stands[code] : was + 1;
                            if (before >= 0 && next < 4096)
                            {
                                stands[next++] = (ushort)(was + 1);
                                if (next == 1 << bits && bits < 12) bits++;
                            }
                            before = code;
                        }
                    }
                if (wrong) { what = $"GIF picture: the data of picture {pictures:N0} does not unpack - something else lies in it"; return Result.Broken; }
                if (got < dots) { what = $"GIF picture: picture {pictures:N0} unpacks to {got:N0} of its {dots:N0} dots - it is cut short"; return Result.Broken; }
            }
        }

        /// <summary>BMP: its header says how long the file is and where the picture begins.</summary>
        static Result Bmp(byte[] h, int n, long len, out string what)
        {
            long size = n >= 18 ? LE32(h, 2) : -1, pixels = n >= 18 ? LE32(h, 10) : -1, header = n >= 18 ? LE32(h, 14) : 0;
            bool ok = (size == len || size == 0) && pixels > 0 && pixels < len && (header == 12 || (header >= 16 && header <= 64) || header == 108 || header == 124);
            what = ok ? "BMP picture: as long as its header says" : "BMP picture: its header and its length do not agree";
            return ok ? Result.Structure : Result.Broken;
        }

        // ------------------------------------------------------------------ archives and documents

        /// <summary>
        /// ZIP, and everything that is a ZIP inside (.docx, .xlsx, .pptx, .jar, .apk, .epub ...): a list of contents at
        /// the end names every entry with where it lies, how long it is packed and unpacked, and a check sum of what
        /// it unpacks to.  Every entry is unpacked (in memory, a piece at a time, nothing kept) and its sum compared.
        /// </summary>
        static Result Zip(Stream s, long len, out string what)
        {
            int tail = (int)Math.Min(len, 65557);
            var t = new byte[tail];
            s.Position = len - tail;
            Need(s, t, tail);
            int e = -1;
            for (int i = tail - 22; i >= 0 && e < 0; i--)
                if (t[i] == 'P' && t[i + 1] == 'K' && t[i + 2] == 5 && t[i + 3] == 6 && i + 22 + LE16(t, i + 20) <= tail) e = i;
            if (e < 0) { what = "ZIP archive: the list of contents at its end is missing"; return Result.Broken; }
            long count = LE16(t, e + 10), listSize = LE32(t, e + 12), listAt = LE32(t, e + 16), endAt = len - tail + e;
            if (count == 0xFFFF || listSize == 0xFFFFFFFF || listAt == 0xFFFFFFFF)
            {
                // a large archive: the real figures are in a longer record before this one, which a pointer names
                var big = new byte[56];
                if (e < 20 || !(t[e - 20] == 'P' && t[e - 19] == 'K' && t[e - 18] == 6 && t[e - 17] == 7)) { what = "ZIP archive: the list of contents at its end is damaged"; return Result.Broken; }
                long bigAt = LE64(t, e - 12);
                if (bigAt < 0 || bigAt + 56 > len) { what = "ZIP archive: the list of contents at its end is damaged"; return Result.Broken; }
                s.Position = bigAt;
                Need(s, big, 56);
                if (!(big[0] == 'P' && big[1] == 'K' && big[2] == 6 && big[3] == 6)) { what = "ZIP archive: the list of contents at its end is damaged"; return Result.Broken; }
                count = LE64(big, 32);
                listSize = LE64(big, 40);
                listAt = LE64(big, 48);
                endAt = bigAt;
                // (a count past what eight bytes hold as a positive number would check nothing and pass)
                if (count < 0) { what = "ZIP archive: its list of contents is damaged"; return Result.Broken; }
            }
            if (listAt < 0 || listSize < 0 || listAt + listSize > endAt || listSize > 256L << 20) { what = "ZIP archive: its list of contents does not fit in the file"; return Result.Broken; }
            var list = new byte[listSize];
            s.Position = listAt;
            Need(s, list, (int)listSize);

            var local = new byte[30];
            var buf = new byte[64 * 1024];
            long unchecked_ = 0;
            int at = 0;
            for (long k = 0; k < count; k++)
            {
                if (at + 46 > list.Length || !(list[at] == 'P' && list[at + 1] == 'K' && list[at + 2] == 1 && list[at + 3] == 2)) { what = "ZIP archive: its list of contents is damaged"; return Result.Broken; }
                int flags = LE16(list, at + 8), method = LE16(list, at + 10), nameLen = LE16(list, at + 28), extraLen = LE16(list, at + 30), commentLen = LE16(list, at + 32);
                uint sum = LE32(list, at + 16);
                long packed = LE32(list, at + 20), unpacked = LE32(list, at + 24), where = LE32(list, at + 42);
                // figures too large for their four bytes are in an extra field, in this order
                for (int x = at + 46 + nameLen, end = Math.Min(list.Length, x + extraLen); x + 4 <= end;)
                {
                    int id = LE16(list, x), size = LE16(list, x + 2), v = x + 4;
                    if (id == 1)
                    {
                        if (unpacked == 0xFFFFFFFF && v + 8 <= end) { unpacked = LE64(list, v); v += 8; }
                        if (packed == 0xFFFFFFFF && v + 8 <= end) { packed = LE64(list, v); v += 8; }
                        if (where == 0xFFFFFFFF && v + 8 <= end) where = LE64(list, v);
                    }
                    x += 4 + size;
                }
                at += 46 + nameLen + extraLen + commentLen;
                if (where < 0 || where + 30 > listAt) { what = "ZIP archive: an entry is not where the list of contents says"; return Result.Broken; }
                s.Position = where;
                Need(s, local, 30);
                if (!(local[0] == 'P' && local[1] == 'K' && local[2] == 3 && local[3] == 4)) { what = "ZIP archive: an entry is not where the list of contents says"; return Result.Broken; }
                long data = where + 30 + LE16(local, 26) + LE16(local, 28);
                if (packed < 0 || data + packed > listAt) { what = "ZIP archive: an entry runs into the list of contents"; return Result.Broken; }
                if ((flags & 1) != 0 || (method != 0 && method != 8)) { unchecked_++; continue; }      // encrypted, or packed a way .NET does not unpack
                uint crc = 0xFFFFFFFF;
                long got = 0;
                try
                {
                    var part = new Part(s, data, packed);
                    using (var from = method == 8 ? (Stream)new DeflateStream(part, CompressionMode.Decompress) : part)
                        for (int n; got <= unpacked && (n = from.Read(buf, 0, buf.Length)) > 0; got += n) crc = Crc(crc, buf, 0, n);
                }
                catch (InvalidDataException) { what = "ZIP archive: one of its entries does not unpack"; return Result.Broken; }
                if (got != unpacked || ~crc != sum) { what = "ZIP archive: the check sum of one of its entries is wrong"; return Result.Broken; }
            }
            what = unchecked_ == 0 ? $"ZIP archive: all {count:N0} entries unpack to their check sums"
                                   : $"ZIP archive: {count - unchecked_:N0} entries unpack to their check sums; {unchecked_:N0} are encrypted or packed another way and only lie where they should";
            return unchecked_ == 0 ? Result.EveryByte : Result.Structure;
        }

        /// <summary>7-Zip: a header with a check sum of its own, which says where the index is and gives that one's check sum.</summary>
        static Result SevenZip(Stream s, byte[] h, int n, long len, Blanks blank, out string what)
        {
            what = "7-Zip archive: its header or index is damaged";
            if (n < 32 || ~Crc(0xFFFFFFFF, h, 12, 20) != LE32(h, 8)) return Result.Broken;
            long at = LE64(h, 12), size = LE64(h, 20);
            if (at < 0 || size < 0 || size > 256L << 20 || 32 + at + size > len) { what = "7-Zip archive: its index would lie past the end of the file"; return Result.Broken; }
            var index = new byte[size];
            s.Position = 32 + at;
            Need(s, index, (int)size);
            if (~Crc(0xFFFFFFFF, index, 0, (int)size) != LE32(h, 28)) return Result.Broken;
            what = "7-Zip archive: its index is where the header says, with the right check sum";
            long holes = blank == null ? 0 : blank.In(32, 32 + at);
            if (holes == 0) return Result.Structure;
            what = $"7-Zip archive: its index is right, but {holes:N0} clusters of its packed contents are blank: erased, or blank of their own";
            return Result.Unsure;
        }

        /// <summary>PDF: begins with its mark, ends with a pointer to its index of objects, and the index is there.</summary>
        static Result Pdf(Stream s, long len, out string what)
        {
            int tail = (int)Math.Min(len, 2048);
            var t = new byte[tail];
            s.Position = len - tail;
            Need(s, t, tail);
            string end = Encoding.ASCII.GetString(t);
            int eof = end.LastIndexOf("%EOF", StringComparison.Ordinal), pointer = eof < 0 ? -1 : end.LastIndexOf("startxref", eof, StringComparison.Ordinal);
            if (pointer < 0) { what = "PDF document: its end is missing"; return Result.Broken; }
            // (the end mark is "%%EOF"; a few programs write only one of its two signs)
            string number = end.Substring(pointer + 9, eof - pointer - 9).Trim().TrimEnd('%').Trim();
            if (!long.TryParse(number, out long at) || at <= 0 || at >= len) { what = "PDF document: its end does not point at its index"; return Result.Broken; }
            var x = new byte[32];
            s.Position = at;
            string index = Encoding.ASCII.GetString(x, 0, ReadUpTo(s, x, x.Length)).TrimStart();
            // the index is a table ("xref") or, in newer files, an object ("12 0 obj")
            bool ok = index.StartsWith("xref", StringComparison.Ordinal);
            if (!ok)
            {
                string[] w = index.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                ok = w.Length >= 3 && int.TryParse(w[0], out _) && int.TryParse(w[1], out _) && w[2].StartsWith("obj", StringComparison.Ordinal);
            }
            what = ok ? "PDF document: begins and ends as it must, and its index is where the end says" : "PDF document: its index is not where its end says";
            return ok ? Result.Structure : Result.Broken;
        }

        /// <summary>Old Office files (.doc, .xls, .ppt, .msi): made of sectors of one size, with a folder list in one of them.</summary>
        static Result Ole(byte[] h, int n, long len, out string what)
        {
            int shift = n >= 32 ? LE16(h, 30) : 0;
            long sector = shift == 9 || shift == 12 ? 1L << shift : 0;
            bool ok = sector > 0 && len >= 3 * sector && len % 512 == 0;
            what = ok ? "Office document (old format): a whole number of its sectors" : "Office document (old format): its length is not a whole number of its sectors";
            return ok ? Result.Structure : Result.Broken;
        }

        /// <summary>SQLite database: pages of one size, and the header says how many.</summary>
        static Result Sqlite(byte[] h, int n, long len, out string what)
        {
            what = "SQLite database: shorter than its header says, or not a whole number of its pages";
            if (n < 32) return Result.Broken;
            long page = h[16] << 8 | h[17];
            if (page == 1) page = 65536;
            if (page < 512 || (page & (page - 1)) != 0 || len % page != 0) return Result.Broken;
            // (the header's count of pages is only kept up by newer versions: it holds when the two counters of changes agree)
            long pages = n >= 96 && BE32(h, 24) == BE32(h, 92) ? BE32(h, 28) : 0;
            if (pages * page > len) return Result.Broken;       // (longer is nothing unusual: programs let the file grow in steps)
            what = "SQLite database: all the pages its header says, of the size it says";
            return Result.Structure;
        }

        // ------------------------------------------------------------------ film and sound

        /// <summary>MP4, MOV, M4A, 3GP, HEIC ...: boxes one after another, each saying its length and kind; together
        /// they must be exactly the file, and one of them is the index without which nothing plays.  The index says
        /// where every picture of a film lies: a spread of them is held against it (<see cref="Pictures"/>).</summary>
        static Result Boxes(Stream s, long len, Blanks blank, out string what)
        {
            const string Name = "film, sound or picture (MP4 family)";
            var r = new Reader(s, 0);
            var b = new byte[16];
            var tracks = new List<Track>();
            bool index = false;
            long holes = 0, film = 0, named = 0;
            for (long pos = 0; pos < len;)
            {
                r.Seek(pos);
                r.Take(b, 0, 8);
                long size = BE32(b, 0);
                int header = 8;
                if (size == 1)
                {
                    r.Take(b, 8, 8);
                    size = BE64(b, 8);
                    header = 16;
                }
                else if (size == 0) size = len - pos;
                if (!BoxKind(b) || size < header || size > len - pos) { what = Name + ": its parts do not add up to the file's length"; return Result.Broken; }
                bool list = At(b, 8, 4, "moov") || At(b, 8, 4, "moof");
                index |= list || At(b, 8, 4, "meta") || At(b, 8, 4, "jp2c");
                if (At(b, 8, 4, "mdat"))
                {
                    film += size - header;
                    if (blank != null) holes += blank.In(pos + header, pos + size);
                }
                // the index is lists within lists, down to the tables that say where every picture and piece of sound lies
                int wrong = list ? BoxTree(r, pos + header, pos + size, len, ref named, 0, tracks) : 0;
                if (wrong != 0) { what = Name + (wrong == 2 ? ": its index names film beyond the end of the file - it is cut short" : ": its index is damaged"); return Result.Broken; }
                pos += size;
            }
            if (!index) { what = Name + ": the index is missing, without which it does not play"; return Result.Broken; }
            if (film > 0 && named > film) { what = Name + ": its index names more film than the file holds"; return Result.Broken; }
            int looked = 0, off = 0;
            foreach (var t in tracks) Pictures(s, t, len, ref looked, ref off);
            if (off >= 2 || (off == 1 && looked <= 2))
            {
                what = $"{Name}: {off:N0} of the {looked:N0} pictures looked at do not lie where its index says - something else is in the film's place, or a piece of it is missing";
                return Result.Broken;
            }
            what = Name + ": its parts add up to the file's length, the index among them" + (looked > 0 ? $", and the {looked:N0} pictures looked at lie where it says" : "");
            if (holes == 0) return Result.Structure;
            what = $"{Name}: its parts add up, but {holes:N0} clusters of the film itself are blank: erased, or silence of its own";
            return Result.Unsure;
        }

        internal static bool BoxKind(byte[] b)
        {
            bool kind = true;
            for (int i = 4; i < 8; i++) kind &= (b[i] >= 0x20 && b[i] < 0x7F) || b[i] == 0xA9;
            return kind;
        }

        /// <summary>
        /// The boxes inside an MP4 index, from <paramref name="from"/> to <paramref name="end"/>: they must add up,
        /// the lists among them too.  Of the tables at the bottom two can be held against the file: the lengths of
        /// all samples (added to <paramref name="named"/>) and where each chunk of them lies (inside the file, and
        /// each further on than the one before).  0: all is well; 1: something in it is damaged; 2: it names a place
        /// beyond the end of the file.
        /// </summary>
        internal static int BoxTree(Reader r, long from, long end, long len, ref long named, int depth, List<Track> tracks = null)
        {
            var b = new byte[16];
            Track track = tracks != null && tracks.Count > 0 ? tracks[tracks.Count - 1] : null;
            for (long pos = from; pos < end;)
            {
                if (pos + 8 > end) return 1;
                r.Seek(pos);
                r.Take(b, 0, 8);
                long size = BE32(b, 0);
                int header = 8;
                if (size == 1 && pos + 16 <= end)
                {
                    r.Take(b, 8, 8);
                    size = BE64(b, 8);
                    header = 16;
                }
                else if (size == 0) size = end - pos;
                if (!BoxKind(b) || size < header || size > end - pos) return 1;
                long inside = size - header;
                if (At(b, 8, 4, "trak") || At(b, 8, 4, "mdia") || At(b, 8, 4, "minf") || At(b, 8, 4, "stbl") || At(b, 8, 4, "mvex") || At(b, 8, 4, "traf") || At(b, 8, 4, "edts"))
                {
                    // (the tables of one track stand together in one list: where they lie is kept, for the pictures to be looked up by)
                    if (tracks != null && At(b, 8, 4, "stbl")) tracks.Add(new Track());
                    int inner = depth > 8 ? 1 : BoxTree(r, pos + header, pos + size, len, ref named, depth + 1, tracks);
                    if (inner != 0) return inner;
                }
                else if (track != null && At(b, 8, 4, "stsd")) { track.Kind = pos + header; track.KindBytes = inside; }
                else if (track != null && At(b, 8, 4, "stsc")) { track.Groups = pos + header; track.GroupsBytes = inside; }
                else if (At(b, 8, 4, "stsz") && inside >= 12)
                {
                    if (track != null) { track.Sizes = pos + header; track.SizesBytes = inside; }
                    r.Take(b, 0, 12);
                    long each = BE32(b, 4), count = BE32(b, 8);
                    if (each != 0) named += each * count;
                    else
                    {
                        if (count * 4 > inside - 12) return 1;
                        for (long i = 0; i < count; i++)
                        {
                            r.Take(b, 0, 4);
                            named += BE32(b, 0);
                        }
                    }
                }
                else if ((At(b, 8, 4, "stco") || At(b, 8, 4, "co64")) && inside >= 8)
                {
                    int unit = b[4] == 'c' ? 8 : 4;
                    if (track != null) { track.Places = pos + header; track.PlacesBytes = inside; track.PlaceUnit = unit; }
                    r.Take(b, 0, 8);
                    long count = BE32(b, 4), before = -1;
                    if (count * unit > inside - 8) return 1;
                    for (long i = 0; i < count; i++)
                    {
                        r.Take(b, 0, unit);
                        long at = unit == 8 ? BE64(b, 0) : BE32(b, 0);
                        if (at >= len) return 2;
                        if (at <= before) return 1;
                        before = at;
                    }
                }
                pos += size;
            }
            return 0;
        }

        /// <summary>Where the tables of one track of a film lie in its index (0: it has none of that kind): what its
        /// samples are, how long each is, how many go into each chunk, and where each chunk begins.</summary>
        internal sealed class Track
        {
            public long Kind, KindBytes, Sizes, SizesBytes, Groups, GroupsBytes, Places, PlacesBytes;
            public int PlaceUnit;
        }

        /// <summary>
        /// Whether the pictures of a film lie where its index says.  Film packed as H.264 or H.265 - nearly all of
        /// it - is kept picture by picture, and each picture begins with the length of its first part: that length
        /// must fit in the picture, and the part must begin as such a part does.  The index says where every picture
        /// lies and how long it is; up to 300 of them, spread over the film, are looked at.  With another file's
        /// data in the film's place, or the film shifted behind a missing piece, hardly one of them fits.  (Sound
        /// has no such beginning to go by: a track of sound is not looked at.)
        /// </summary>
        static void Pictures(Stream s, Track t, long len, ref int looked, ref int wrong)
        {
            if (t.Kind == 0 || t.Sizes == 0 || t.Groups == 0 || t.Places == 0 || t.KindBytes < 16 + 86 || t.GroupsBytes < 20 || t.PlacesBytes < 8 + t.PlaceUnit) return;
            var b = new byte[32];
            s.Position = t.Kind;
            Need(s, b, 16);
            // (what the samples are: the first description stands for all)
            bool avc = At(b, 16, 12, "avc1") || At(b, 16, 12, "avc3"), hevc = At(b, 16, 12, "hvc1") || At(b, 16, 12, "hev1");
            if (!avc && !hevc) return;
            int lengthBytes = 4;
            // the box inside the description that says how many bytes the length of a part takes
            for (long at = t.Kind + 8 + 86, endOf = Math.Min(t.Kind + 8 + BE32(b, 8), t.Kind + t.KindBytes); at + 8 <= endOf;)
            {
                s.Position = at;
                Need(s, b, 8);
                long size = BE32(b, 0);
                if (size < 8 || at + size > endOf) break;
                if (At(b, 8, 4, avc ? "avcC" : "hvcC") && size >= 8 + (avc ? 5 : 22))
                {
                    Need(s, b, avc ? 5 : 22);
                    lengthBytes = (b[avc ? 4 : 21] & 3) + 1;
                    break;
                }
                at += size;
            }

            s.Position = t.Sizes;
            Need(s, b, 12);
            long each = BE32(b, 4), count = BE32(b, 8);
            if (count <= 0 || count > 4_000_000 || (each == 0 && count * 4 > t.SizesBytes - 12)) return;
            byte[] sizes = null;
            if (each == 0)
            {
                sizes = new byte[count * 4];
                Need(s, sizes, sizes.Length);
            }
            s.Position = t.Groups;
            Need(s, b, 8);
            long groups = BE32(b, 4);
            if (groups <= 0 || groups > 1_000_000 || groups * 12 > t.GroupsBytes - 8) return;
            var group = new byte[groups * 12];
            Need(s, group, group.Length);
            s.Position = t.Places;
            Need(s, b, 8);
            long chunks = BE32(b, 4);
            if (chunks <= 0 || chunks > 4_000_000 || chunks * t.PlaceUnit > t.PlacesBytes - 8) return;
            var places = new byte[chunks * t.PlaceUnit];
            Need(s, places, places.Length);

            long step = Math.Max(1, count / 300), sample = 0;
            var head = new byte[5];
            int g = 0;
            for (long chunk = 1; chunk <= chunks && sample < count; chunk++)
            {
                while (g + 1 < groups && BE32(group, (g + 1) * 12) <= chunk) g++;
                long inChunk = BE32(group, g * 12 + 4);
                long at = t.PlaceUnit == 8 ? BE64(places, (int)(chunk - 1) * 8) : BE32(places, (int)(chunk - 1) * 4);
                for (long k = 0; k < inChunk && sample < count; k++, sample++)
                {
                    long size = each != 0 ? each : BE32(sizes, (int)sample * 4);
                    if ((sample % step == 0 || sample == count - 1) && size > lengthBytes)
                    {
                        looked++;
                        bool fits = at >= 0 && at + size <= len;
                        if (fits)
                        {
                            s.Position = at;
                            Need(s, head, lengthBytes + 1);
                            long part = 0;
                            for (int i = 0; i < lengthBytes; i++) part = part << 8 | head[i];
                            fits = part > 0 && part <= size - lengthBytes && (head[lengthBytes] & 0x80) == 0;
                        }
                        if (!fits) wrong++;
                    }
                    at += size;
                }
            }
        }

        /// <summary>WAV, AVI, WEBP: one container that says its length, made of chunks that each say theirs.  In a
        /// film, the list that holds the frames is gone through too: every frame is such a chunk.</summary>
        static Result Riff(Stream s, long len, out string what)
        {
            var r = new Reader(s, 0);
            var b = new byte[12];
            // (a film of more than a gigabyte is several such containers in a row)
            for (long start = 0; ;)
            {
                r.Seek(start);
                r.Take(b, 0, 12);
                long size = LE32(b, 4), end = start + 8 + size;
                // a recording written as it came in does not say its length: then the file's own is all there is
                if (start == 0 && (size == 0 || size == 0xFFFFFFFF)) end = len;
                if (!RiffChunks(r, start + 12, end, start == 0 ? len : end, 0))
                {
                    what = end > len ? "sound, film or picture (RIFF): says it is longer than what is there" : "sound, film or picture (RIFF): its chunks do not add up";
                    return Result.Broken;
                }
                start = end + (end & 1);
                if (start + 12 > len) break;
                r.Seek(start);
                r.Take(b, 0, 4);
                if (!At(b, 4, 0, "RIFF")) break;
            }
            what = "sound, film or picture (RIFF): its chunks add up to the length it says";
            return Result.Structure;
        }

        /// <summary>The chunks from <paramref name="from"/> must end where the container says it ends - or, where a
        /// program wrote the container's length a little wrong (it happens), where the file itself ends.</summary>
        static bool RiffChunks(Reader r, long from, long end, long fileEnd, int depth)
        {
            var b = new byte[12];
            for (long p = from; ;)
            {
                if (p <= end + 1 && p + 8 > end) return true;
                if (p >= fileEnd - 1) return p <= fileEnd + 1;
                r.Seek(p);
                r.Take(b, 0, 8);
                long size = LE32(b, 4);
                if (size == 0xFFFFFFFF && At(b, 8, 0, "data")) return true;     // the samples of a recording that does not say its length: to the end
                long next = p + 8 + size + (size & 1);
                if (next > fileEnd + 1) return false;
                if (At(b, 8, 0, "LIST") && size >= 4 && depth < 4)
                {
                    r.Take(b, 8, 4);
                    if ((At(b, 12, 8, "movi") || At(b, 12, 8, "rec ")) && !RiffChunks(r, p + 12, p + 8 + size, p + 8 + size, depth + 1)) return false;
                }
                p = next;
            }
        }

        // ------------------------------------------------------------------ text

        /// <summary>Whether text is kept two bytes a letter (UTF-16), told by the mark such text begins with - or,
        /// where a program left the mark out, by every second byte of its beginning being zero.</summary>
        internal static bool WideText(byte[] h, int n, out bool littleEnd)
        {
            littleEnd = n >= 2 && h[0] == 0xFF && h[1] == 0xFE;
            if (littleEnd || (n >= 2 && h[0] == 0xFE && h[1] == 0xFF)) return true;
            int even = 0, odd = 0, pairs = Math.Min(n, 512) / 2;
            for (int i = 0; i < pairs; i++)
            {
                if (h[2 * i] == 0) even++;
                if (h[2 * i + 1] == 0) odd++;
            }
            if (pairs < 16) return false;
            littleEnd = odd * 10 > pairs * 6 && even * 10 < pairs;
            return littleEnd || (even * 10 > pairs * 6 && odd * 10 < pairs);
        }

        /// <summary>Whether these bytes read as text: nothing in them is a byte no text has.</summary>
        internal static bool IsText(byte[] b, int at, int n, bool wide, bool littleEnd, bool last)
        {
            for (int i = at; i + (wide ? 1 : 0) < at + n; i += wide ? 2 : 1)
            {
                int c = wide ? (littleEnd ? b[i] | b[i + 1] << 8 : b[i] << 8 | b[i + 1]) : b[i];
                if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r' || c == '\f' || (c == 0x1A && last && i >= at + n - 2)) continue;
                return false;
            }
            return n > 0;
        }

        /// <summary>
        /// Text has no beginning or end to go by, only this: nothing in it is a byte no text has.  It is gone through
        /// a cluster's worth at a time.  A text file partly written over by a picture or a program fails; one written
        /// over by other text does not.  And where nothing at all in it reads as text, it never was text to begin
        /// with as likely as not - programs keep data under names like .log every day - so that is a maybe, not a no.
        /// </summary>
        static Result Text(Stream s, byte[] h, int n, out string what)
        {
            bool wide = WideText(h, n, out bool littleEnd);
            long at = 0, len = s.Length, pieces = 0, other = 0;
            var buf = len <= h.Length ? h : ReadBuffer(len);
            s.Position = 0;
            for (int got; (got = ReadUpTo(s, buf, buf.Length)) > 0; at += got)
                for (int i = 0; i < got; i += 4096, pieces++)
                    if (!IsText(buf, i, Math.Min(4096, got - i), wide, littleEnd, at + i + 4096 >= len)) other++;
            if (other == 0)
            {
                what = "text: reads as text from start to end (no check sum to go by)";
                return Result.Structure;
            }
            if (other == pieces)
            {
                what = "its name says text, but nothing in it reads as text: data kept under such a name, or another file's contents";
                return Result.Unsure;
            }
            what = $"text: {other:N0} of its {pieces:N0} clusters hold something that is no text";
            return Result.Broken;
        }
    }
}
