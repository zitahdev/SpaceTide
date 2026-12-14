using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core.Recover;

namespace Spacetide.Cli
{
    /// <summary>
    /// The checks of whether a file is whole, kind by kind: sound, film, pictures, archives, programs and fonts.
    /// Each kind is tried whole, with its beginning written over, cut short, with other data in its middle and with
    /// its last cluster blank - and what is said of it must be what each kind can truly tell.  Most samples are laid
    /// out by hand (SampleFiles.More.cs); a program and a font of Windows itself are tried where they are there.
    /// What the checks say of real files of every kind is measured with --check-files.
    /// </summary>
    static class FileKindFixtures
    {
        sealed class Kind
        {
            public string Name;
            public byte[] Bytes;
            public Proof Whole;
            /// <summary>Whether the kind notices other data in a cluster in its middle, and a blank last cluster.</summary>
            public bool Tight;
            /// <summary>A recording that may stop anywhere: nothing in it says where it should end.</summary>
            public bool Endless;
        }

        static Recovery.Outcome Judge(string name, byte[] bytes) => Recovery.Judge(name, new MemoryStream(bytes), 4096, false);

        public static void Run(StringBuilder sb, Action<bool, string> check, Action<string> skip)
        {
            sb.AppendLine("-- is it the whole file? sound, film, pictures, archives, programs, fonts --");
            var kinds = new List<Kind>();
            void Add(string name, byte[] bytes, Proof whole, bool tight, bool endless = false) => kinds.Add(new Kind { Name = name, Bytes = bytes, Whole = whole, Tight = tight, Endless = endless });
            Add("song.mp3", SampleFiles.Mp3(1), Proof.Structure, true, true);
            Add("voice.aac", SampleFiles.Aac(2), Proof.Structure, true, true);
            Add("album.flac", SampleFiles.Flac(3), Proof.EveryByte, true);
            Add("podcast.ogg", SampleFiles.Ogg(4), Proof.EveryByte, true);
            Add("film.mkv", SampleFiles.Mkv(5), Proof.Structure, true);
            Add("recorded.webm", SampleFiles.Mkv(6, sizes: false), Proof.Structure, true);
            Add("clip.wmv", SampleFiles.Asf(7), Proof.Structure, true);
            Add("broadcast.ts", SampleFiles.Ts(8), Proof.Structure, true, true);
            Add("camcorder.mpg", SampleFiles.Mpg(9), Proof.Structure, true, true);
            Add("old.flv", SampleFiles.Flv(10), Proof.Structure, true, true);
            Add("backup.gz", SampleFiles.Gzip(11), Proof.EveryByte, true);
            Add("setup.cab", SampleFiles.Cab(12), Proof.EveryByte, true);
            Add("letters.ttf", SampleFiles.Font(13), Proof.EveryByte, true);
            Add("photos.rar", SampleFiles.Rar(14), Proof.Structure, false);
            Add("older.rar", SampleFiles.RarOld(15), Proof.Structure, false);
            Add("scan.tif", SampleFiles.Picture(ImageFormat.Tiff, 16), Proof.Structure, false);
            Add("app.ico", SampleFiles.Ico(17), Proof.Structure, false);
            Add("poster.psd", SampleFiles.Psd(18), Proof.Structure, false);
            Add("take.aiff", SampleFiles.Aiff(19), Proof.Structure, false);
            Add("tune.mid", SampleFiles.Midi(20), Proof.Structure, false);
            Add("disc.iso", SampleFiles.Iso(21), Proof.Structure, false);

            string Wrong(Func<Kind, bool> ok, Func<Kind, string> said) => string.Join("; ", kinds.Where(k => !ok(k)).Select(k => k.Name + " " + said(k)));
            string Said(Recovery.Outcome o) => "is " + o.Proof + " (" + o.What + ")";

            string wrong = Wrong(k => Judge(k.Name, k.Bytes).Proof == k.Whole, k => Said(Judge(k.Name, k.Bytes)));
            check(wrong == "", $"whole files of {kinds.Count} more kinds are known for whole: FLAC, Ogg, GZIP, a cabinet and a font by their own check sums; MP3, AAC, Matroska (also one recorded without its lengths), " +
                               "Windows Media, both MPEG streams, Flash video, RAR (old and new), TIFF, an icon, Photoshop, AIFF, MIDI and a disc image by how they add up" + (wrong == "" ? "" : " - " + wrong));

            byte[] Changed(Kind k, Action<byte[]> change)
            {
                var b = (byte[])k.Bytes.Clone();
                change(b);
                return b;
            }
            var other = SampleFiles.Random(99, 4096);

            wrong = Wrong(k => Judge(k.Name, Changed(k, b => other.CopyTo(b, 0))).Whole == (k.Name == "disc.iso"), k => "is " + (k.Name == "disc.iso" ? "not" : "still") + " called complete");
            check(wrong == "", "none of them is called complete when its beginning was written over by something else - but for a disc image, whose first 32 KB are free for anything and say nothing" +
                               (wrong == "" ? "" : " - " + wrong));

            wrong = Wrong(k => Judge(k.Name, k.Bytes.Take(k.Bytes.Length * 6 / 10).ToArray()).Whole == k.Endless, k => Said(Judge(k.Name, k.Bytes.Take(k.Bytes.Length * 6 / 10).ToArray())));
            check(wrong == "", "cut short at 60%, none is called complete - but for MP3, AAC, the MPEG streams and Flash video, which are recordings that may stop anywhere " +
                               "(a rebuilt file always has its full length: what these must notice is other data or blanks, below)" + (wrong == "" ? "" : " - " + wrong));

            // other data where a cluster in the middle was, as when another file had the space meanwhile
            int Middle(byte[] b) => b.Length / 2 / 4096 * 4096;
            wrong = Wrong(k => Judge(k.Name, Changed(k, b => other.CopyTo(b, Middle(b)))).Whole != k.Tight, k => k.Tight ? "does not notice" : "notices, which it was not thought to");
            check(wrong == "", "another file's data in a cluster in the middle is noticed by the kinds made of small parts or with check sums - MP3, AAC, FLAC, Ogg, Matroska, Windows Media, the MPEG streams, " +
                               "Flash video, GZIP, a cabinet, a font - and not by RAR (its packed files are not unpacked), TIFF, an icon, Photoshop, AIFF, MIDI or a disc image" + (wrong == "" ? "" : " - " + wrong));

            // the last cluster blank, as an SSD leaves a file it erased in part
            wrong = Wrong(k => !k.Tight || !Judge(k.Name, Changed(k, b => Array.Clear(b, (b.Length - 1) / 4096 * 4096 - 4096, b.Length - ((b.Length - 1) / 4096 * 4096 - 4096)))).Whole, k => "does not notice");
            check(wrong == "", "a blank stretch at the end is noticed by every one of those kinds" + (wrong == "" ? "" : " - " + wrong));

            // one bit changed: only a check sum notices that
            string[] summed = { "album.flac", "podcast.ogg", "backup.gz", "setup.cab", "letters.ttf" };
            wrong = Wrong(k => !summed.Contains(k.Name) || !Judge(k.Name, Changed(k, b => b[b.Length / 4] ^= 0x04)).Whole, k => "does not notice");
            string wrongHead = Wrong(k => !k.Name.EndsWith(".rar") || !Judge(k.Name, Changed(k, b => b[20] ^= 0x04)).Whole, k => "does not notice");
            check(wrong == "" && wrongHead == "", "one changed bit is noticed where a check sum covers it: anywhere in FLAC, Ogg, GZIP, a cabinet's blocks and a font's tables, and in the block headers of a RAR archive" +
                                                  (wrong + wrongHead == "" ? "" : " - " + wrong + " " + wrongHead));

            // zeros that are a file's own: the padding of a music tag, the notes a camera puts in front of a picture
            var mp3 = SampleFiles.Mp3(31);
            var jpeg = SampleFiles.Picture(ImageFormat.Jpeg, 32, 400, 300);
            var noted = new byte[jpeg.Length + 4 + 9000];
            noted[0] = 0xFF; noted[1] = 0xD8; noted[2] = 0xFF; noted[3] = 0xE1; noted[4] = 9002 >> 8; noted[5] = 9002 & 0xFF;
            Buffer.BlockCopy(jpeg, 2, noted, 4 + 9002, jpeg.Length - 2);
            var holed = (byte[])jpeg.Clone();
            Array.Clear(holed, jpeg.Length / 2 / 4096 * 4096, 4096);
            var a = Judge("song.mp3", mp3);
            var n1 = Judge("camera.jpg", noted);
            var n2 = Judge("holed.jpg", holed);
            check(a.Proof == Proof.Structure && a.Blank > 0 && n1.Proof == Proof.Structure && n1.Blank > 0 && n2.Proof == Proof.Partly && n2.Left != null && n2.Left.What.Contains("the rest is gray"),
                  $"blank clusters that are a file's own are not held against it - the padding of a music tag ({a.Blank} blank), the notes a camera puts in front of a picture ({n1.Blank} blank) - " +
                  "while one in the picture itself means it was erased there: the picture is there in part, down to the blank" + $" ({a.Proof}, {n1.Proof}, {n2.Proof}: {n2.Left?.What})");

            // a film with a real index: the tables in it must agree with the file
            var film = Mp4WithTables(40, out int sizesAt, out int placesAt);
            var m1 = Judge("phone.mp4", film);
            var m2 = Judge("phone.mp4", Bytes(film, b => b[sizesAt] = 0x7F));
            var m3 = Judge("phone.mp4", Bytes(film, b => { b[placesAt + 4 * 39] = 0x7F; }));       // the last chunk: beyond the end, and still after the one before
            var blankFilm = Bytes(film, b => Array.Clear(b, 8192, 4096));
            var m4 = Judge("phone.mp4", blankFilm);
            check(m1.Proof == Proof.Structure && m2.Proof == Proof.Partly && m3.Proof == Proof.Partly && m2.Left == null && m4.Proof == Proof.NoCheck,
                  "an MP4 film's index is gone through down to its tables: one that names more film than the file holds, or a place outside it, is not complete (it is there in part, and can only be kept as it is); " +
                  $"a blank cluster in the film itself makes it a maybe ({m1.Proof}, {m2.Proof}: {m2.What}, {m3.Proof}, {m4.Proof}: {m4.What})");

            // a TIFF whose list names more picture than the file holds; a font with a signature behind its tables;
            // an SQLite file with fewer pages than its header says, and one with more (it grows in steps); an AVI
            // film with another file's data among its frames
            var t1 = Judge("scan.tif", SampleFiles.Tiff(60, 9000, 9000));
            var t2 = Judge("scan.tif", SampleFiles.Tiff(60, 9000, 9500));
            var plain = SampleFiles.Font(61);
            var signed = plain.Concat(SampleFiles.Random(62, 5000)).ToArray();
            var f3 = Judge("signed.ttf", signed);
            var f4 = Judge("signed.ttf", plain.Concat(SampleFiles.Random(62, 100)).ToArray());
            var pages = SampleFiles.Sqlite(63, 12);
            var q1 = Judge("short.sqlite", pages.Take(10 * 4096).ToArray());
            var q2 = Judge("grown.sqlite", pages.Concat(SampleFiles.Random(64, 3 * 4096)).ToArray());
            var avi = SampleFiles.Avi(65);
            var a1 = Judge("holiday.avi", avi);
            var a2 = Judge("holiday.avi", Bytes(avi, b => other.CopyTo(b, b.Length / 2 / 4096 * 4096)));
            check(t1.Proof == Proof.Structure && t2.Proof == Proof.Partly && f3.Proof == Proof.Structure && f4.Proof == Proof.EveryByte &&
                  q1.Proof == Proof.Partly && q2.Proof == Proof.Structure && a1.Proof == Proof.Structure && a2.Proof == Proof.Partly,
                  "a TIFF whose list names more picture than there is is not complete; a font with a signature behind its tables is not called checked over every byte (a few bytes more are); " +
                  "an SQLite file with fewer pages than its header says is not complete, one with more is (such files grow in steps); an AVI film's frames are gone through one by one; " +
                  "the three that are not complete are called \"in part\", as each still begins as itself " +
                  $"({t1.Proof}, {t2.Proof}, {f3.Proof}, {f4.Proof}, {q1.Proof}, {q2.Proof}, {a1.Proof}, {a2.Proof}: {a2.What})");

            // saved under another type's name
            var page = Encoding.UTF8.GetBytes("<html><body><table>" + string.Concat(Enumerable.Repeat("<tr><td>12</td><td>ab</td></tr>\r\n", 400)) + "</table></body></html>");
            var x1 = Judge("export.xls", page);
            var x2 = Judge("export.xls", SampleFiles.Random(50, 20_000));
            var x3 = Judge("renamed.dat", SampleFiles.Picture(ImageFormat.Png, 51));
            var x4 = Judge("holiday.jpg", SampleFiles.Random(52, 20_000));
            check(x1.Proof == Proof.NoCheck && x2.Proof == Proof.NoCheck && x3.Proof == Proof.EveryByte && x4.Proof == Proof.Broken,
                  "a name is believed as far as it can be: a web page saved as .xls is a maybe (it reads as text from start to end), and so is other data under that name " +
                  "(such names hold other things every day); a .jpg that does not begin as a JPEG is not complete; a PNG under any name is checked as a PNG " +
                  $"({x1.Proof}, {x2.Proof}, {x3.Proof}, {x4.Proof})");

            // under a text's name: data that never was text (programs keep such under .log every day) is a maybe, not
            // gone; text kept two bytes a letter without the mark such text begins with is text all the same
            var lines = string.Concat(Enumerable.Repeat("a line of the log, with a number: 12345\r\n", 400));
            var l1 = Judge("setup.log", SampleFiles.Random(53, 20_000));
            var l2 = Judge("setup.log", Encoding.Unicode.GetBytes(lines));
            var l3 = Judge("setup.log", Encoding.BigEndianUnicode.GetBytes(lines));
            check(l1.Proof == Proof.NoCheck && l1.What.Contains("nothing in it reads as text") && l2.Proof == Proof.Structure && l3.Proof == Proof.Structure,
                  $"a file named as text in which nothing reads as text is a maybe - data kept under such a name, or another file's - not \"written over\"; text of two bytes a letter is known for text without its mark, " +
                  $"either way round ({l1.Proof}, {l2.Proof}, {l3.Proof})");

            // text that only looks like the beginning of something else
            var looks = new[] { "FORMAT: the values follow\r\n", "GNU public notes\r\n", "ID3 is the name of a tag\r\n", "OTTO was here\r\n", "MZ is how programs begin\r\n" };
            wrong = string.Join("; ", looks.Where(t => Judge("notes.txt", Encoding.ASCII.GetBytes(t + string.Concat(Enumerable.Repeat("more words in a line\r\n", 300)))).Proof != Proof.Structure).Select(t => t.Trim()));
            check(wrong == "", "text that begins with the letters another kind of file begins with is still read as text" + (wrong == "" ? "" : " - " + wrong));

            // programs and fonts of Windows itself
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System), fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string dll = Path.Combine(system, "kernel32.dll"), ttf = new[] { "arial.ttf", "segoeui.ttf", "tahoma.ttf" }.Select(f => Path.Combine(fonts, f)).FirstOrDefault(File.Exists);
            if (!File.Exists(dll) || ttf == null) skip("a program and a font of Windows itself: kernel32.dll or the font is not there");
            else
            {
                var program = File.ReadAllBytes(dll);
                var font = File.ReadAllBytes(ttf);
                var p1 = Judge("kernel32.dll", program);
                var p2 = Judge("kernel32.dll", Bytes(program, b => b[b.Length / 2] ^= 0x10));
                var f1 = Judge(Path.GetFileName(ttf), font);
                var f2 = Judge(Path.GetFileName(ttf), Bytes(font, b => b[b.Length / 2] ^= 0x10));
                check(p1.Proof == Proof.EveryByte && !p2.Whole && f1.Proof == Proof.EveryByte && !f2.Whole,
                      $"a program and a font of Windows itself ({program.Length:N0} and {font.Length:N0} bytes) are whole by their own check sums over every byte, and one changed bit in the middle of either is noticed " +
                      $"({p1.Proof}, {p2.Proof}, {f1.Proof}, {f2.Proof})");
            }
            var own = File.ReadAllBytes(typeof(FileKindFixtures).Assembly.Location);
            var o1 = Judge("SpaceTide.exe", own);
            var o2 = Judge("SpaceTide.exe", own.Take(own.Length * 6 / 10).ToArray());
            check(o1.Whole && o2.Proof == Proof.Partly && o2.Left == null, $"this program's own file is whole ({o1.What}), and cut short it is not ({o2.Proof}: a part of it, kept as it is)");

            Lists(check);
        }

        static void Be16(byte[] b, int at, int v) { b[at] = (byte)(v >> 8); b[at + 1] = (byte)v; }
        static void Be32(byte[] b, int at, long v) { for (int k = 0; k < 4; k++) b[at + k] = (byte)(v >> (24 - 8 * k)); }
        static void Le16(byte[] b, int at, int v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }
        static void Le32(byte[] b, int at, long v) { for (int k = 0; k < 4; k++) b[at + k] = (byte)(v >> (8 * k)); }

        /// <summary>
        /// Lists inside a file that name the same parts again and again, or more parts than any file has: each is told
        /// for what it is at once - not gone through billions of times, nor passed as checked.
        /// </summary>
        static void Lists(Action<bool, string> check)
        {
            FileChecks.Result Says(string name, byte[] b, out string what) => FileChecks.Check(name, new MemoryStream(b), out what);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            // a cabinet whose 4,096 folders each name the same 65,535 blocks (268 million blocks to read)
            const int Folders = 4096, Blocks = 65535;
            int data = 36 + 8 * Folders;
            var cab = new byte[data + 8 * Blocks];
            Encoding.ASCII.GetBytes("MSCF").CopyTo(cab, 0);
            Le32(cab, 8, cab.Length); cab[24] = 3; cab[25] = 1; Le16(cab, 26, Folders);
            for (int f = 0; f < Folders; f++) { Le32(cab, 36 + 8 * f, data); Le16(cab, 40 + 8 * f, Blocks); }
            var c = Says("setup.cab", cab, out string cabSaid);
            long cabMs = clock.ElapsedMilliseconds;

            // a font whose two tables overlap, each with its right check sum (their sums together cover more bytes
            // than the file has: it was called checked over every byte)
            var font = new byte[44 + 100];
            font[1] = 1; Be16(font, 4, 2);
            SampleFiles.Random(70, 100).CopyTo(font, 44);
            void Table(int k, string tag, int at, int n)
            {
                uint sum = 0;
                for (int i = at; i < at + n; i += 4) sum += (uint)(font[i] << 24 | font[i + 1] << 16 | font[i + 2] << 8 | font[i + 3]);
                Encoding.ASCII.GetBytes(tag).CopyTo(font, 12 + 16 * k); Be32(font, 16 + 16 * k, sum); Be32(font, 20 + 16 * k, at); Be32(font, 24 + 16 * k, n);
            }
            Table(0, "cmap", 44, 100);
            Table(1, "glyf", 48, 96);
            var f1 = Says("letters.ttf", font, out string fontSaid);

            // a TIFF whose lists name 17 million further lists (a million in each of 17 fields), besides its one strip
            const int Fields = 19, Many = 1 << 20;
            int values = 8 + 2 + 12 * Fields + 4, strip = values + 4 * Many;
            var tiff = new byte[strip + 1000];
            tiff[0] = tiff[1] = (byte)'I'; tiff[2] = 0x2A; Le32(tiff, 4, 8); Le16(tiff, 8, Fields);
            void Field(int k, int tag, long count, long value) { int at = 10 + 12 * k; Le16(tiff, at, tag); Le16(tiff, at + 2, 4); Le32(tiff, at + 4, count); Le32(tiff, at + 8, value); }
            Field(0, 0x111, 1, strip);
            Field(1, 0x117, 1, 1000);
            for (int k = 2; k < Fields; k++) Field(k, 0x14A, Many, values);
            SampleFiles.Random(71, 1000).CopyTo(tiff, strip);
            clock.Restart();
            var t1 = Says("scan.tif", tiff, out string tiffSaid);
            long tiffEnd = FreeSpace.Ends.Of("tiff", new MemoryStream(tiff), 4096, out _, out _, out _);
            long tiffMs = clock.ElapsedMilliseconds;

            // a ZIP archive whose count of entries, in its large-archive record, is past what eight bytes hold as a
            // positive number: nothing was gone through, and it was called checked over every byte
            var zip = new byte[30 + 56 + 20 + 22];
            zip[0] = (byte)'P'; zip[1] = (byte)'K'; zip[2] = 3; zip[3] = 4;
            zip[30] = (byte)'P'; zip[31] = (byte)'K'; zip[32] = 6; zip[33] = 6;
            for (int i = 0; i < 8; i++) zip[30 + 32 + i] = 0xFF;
            Le32(zip, 30 + 48, 30);
            zip[86] = (byte)'P'; zip[87] = (byte)'K'; zip[88] = 6; zip[89] = 7; Le32(zip, 86 + 8, 30); Le32(zip, 86 + 16, 1);
            zip[106] = (byte)'P'; zip[107] = (byte)'K'; zip[108] = 5; zip[109] = 6;
            for (int i = 8; i < 20; i++) zip[106 + i] = 0xFF;
            var z1 = Says("photos.zip", zip, out string zipSaid);

            // a HEIC picture whose list of parts has 65,535 items of 65,535 parts each, all of no width (4 billion to go through)
            const int Items = 65535;
            int iloc = 8 + 4 + 4 + 8 * Items, meta = 8 + 4 + iloc;
            var heic = new byte[16 + meta];
            Be32(heic, 0, 16); Encoding.ASCII.GetBytes("ftypheic").CopyTo(heic, 4);
            Be32(heic, 16, meta); Encoding.ASCII.GetBytes("meta").CopyTo(heic, 20);
            Be32(heic, 28, iloc); Encoding.ASCII.GetBytes("iloc").CopyTo(heic, 32); heic[36] = 1; Be16(heic, 42, Items);
            for (int i = 0; i < Items; i++) { Be16(heic, 44 + 8 * i, i + 1); Be16(heic, 44 + 8 * i + 6, 65535); }
            clock.Restart();
            long heicEnd = FreeSpace.Ends.Of("bmff", new MemoryStream(heic), 4096, out string heicType, out _, out _);
            long heicMs = clock.ElapsedMilliseconds;

            check(c == FileChecks.Result.Broken && cabSaid.Contains("more than once") && cabMs < 2000 &&
                  f1 == FileChecks.Result.Structure && fontSaid.Contains("overlap") &&
                  t1 == FileChecks.Result.Broken && tiffSaid.Contains("more parts") && tiffEnd == 0 && tiffMs < 2000 &&
                  z1 == FileChecks.Result.Broken &&
                  heicType == "heic" && heicEnd == heic.Length && heicMs < 2000,
                  "lists that name the same parts again and again, or more than any file has, are told at once: a cabinet whose folders share their blocks is damaged " +
                  $"({cabMs:N0} ms), a font with overlapping tables is not called checked over every byte, a TIFF that names 17 million lists is damaged and not taken " +
                  $"for a file in free space ({tiffMs:N0} ms), a ZIP with a count of entries below zero is damaged, a HEIC picture with 4 billion empty parts is gone through in {heicMs:N0} ms " +
                  $"({c}: {cabSaid}; {f1}: {fontSaid}; {t1}: {tiffSaid}; {z1}: {zipSaid})");
        }

        static byte[] Bytes(byte[] from, Action<byte[]> change)
        {
            var b = (byte[])from.Clone();
            change(b);
            return b;
        }

        /// <summary>An MP4 film as a phone writes it: the film first, then an index with one track whose tables say
        /// how long each sample is and where each chunk lies.  Where the first sample's length and the first chunk's
        /// place are written is given back, for the test to change.</summary>
        /// <summary>An MP4 film with an index that names every sample.  <paramref name="toTheEnd"/>: the index first, and
        /// the film after it in a box that says "to the end of the file" instead of its length (as some recorders write it).</summary>
        internal static byte[] Mp4WithTables(int seed, out int sizesAt, out int placesAt, bool toTheEnd = false, bool pictures = false, int perChunk = 1)
        {
            const int Samples = 40, Each = 1500;
            // (several samples to a chunk: then every other one is shorter, as the pictures of a film differ in size)
            int Size(int i) => perChunk > 1 && i % 2 == 1 ? Each - 500 : Each;
            int chunks = Samples / perChunk;
            var starts = new int[Samples + 1];
            for (int i = 0; i < Samples; i++) starts[i + 1] = starts[i] + Size(i);
            var ms = new MemoryStream();
            void Big(long v) { for (int k = 3; k >= 0; k--) ms.WriteByte((byte)(v >> (8 * k))); }
            void Tag(string t) { var b = Encoding.ASCII.GetBytes(t); ms.Write(b, 0, b.Length); }
            // (with pictures: the index also says what the samples are - H.264 - and how many go into a chunk, and every sample begins as such a picture does)
            int kind = pictures ? 8 + 8 + 8 + 78 + 15 : 0, groups = pictures ? 8 + 8 + 12 : 0;
            int sizes = 8 + 12 + 4 * Samples, places = 8 + 8 + 4 * chunks, table = 8 + kind + groups + sizes + places, index = 8 + 8 + 8 + 8 + table;
            var data = SampleFiles.Random(seed, starts[Samples]);
            for (int i = 0; pictures && i < Samples; i++)
            {
                int at = starts[i], part = Size(i) - 4;
                data[at] = (byte)(part >> 24); data[at + 1] = (byte)(part >> 16); data[at + 2] = (byte)(part >> 8); data[at + 3] = (byte)part;
                data[at + 4] = 0x65;
            }
            Big(16); Tag("ftypisom"); Big(0x200);
            int film = toTheEnd ? 16 + index : 16;
            if (!toTheEnd)
            {
                Big(8 + starts[Samples]); Tag("mdat");
                ms.Write(data, 0, data.Length);
            }
            Big(index); Tag("moov");
            Big(8 + 8 + 8 + table); Tag("trak");
            Big(8 + 8 + table); Tag("mdia");
            Big(8 + table); Tag("minf");
            Big(table); Tag("stbl");
            if (pictures)
            {
                Big(kind); Tag("stsd"); Big(0); Big(1);
                Big(8 + 78 + 15); Tag("avc1"); ms.Write(new byte[78], 0, 78);
                Big(15); Tag("avcC"); ms.Write(new byte[] { 1, 0x64, 0, 0x1F, 0xFF, 0xE0, 0 }, 0, 7);
                Big(groups); Tag("stsc"); Big(0); Big(1); Big(1); Big(perChunk); Big(1);
            }
            Big(sizes); Tag("stsz"); Big(0); Big(0); Big(Samples);
            sizesAt = (int)ms.Position;
            for (int i = 0; i < Samples; i++) Big(Size(i));
            Big(places); Tag("stco"); Big(0); Big(chunks);
            placesAt = (int)ms.Position;
            for (int c = 0; c < chunks; c++) Big(film + 8 + starts[c * perChunk]);
            if (toTheEnd)
            {
                Big(0); Tag("mdat");
                ms.Write(data, 0, data.Length);
            }
            return ms.ToArray();
        }
    }
}
