using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Recover;
using Spacetide.Core.Scanning;
using NtfsLab = Spacetide.Cli.RecoverFixtures.NtfsLab;

namespace Spacetide.Cli
{
    /// <summary>
    /// Restoring deleted files, without administrator rights: real files (pictures by Windows' own encoders, a ZIP
    /// by .NET's packaging, a PDF, a film, a sound, a database, text) are put on made-up NTFS, FAT32 and exFAT
    /// volumes, deleted the way each file system deletes, found again, rebuilt, written to the test folder and
    /// compared byte for byte with what was put there.  What the program says of each file without knowing the
    /// original - complete, erased, not complete - must be true; so must what it says of files that were cut short,
    /// partly blanked or written over.  Also: nothing is written to the drive a file came from, nothing is
    /// overwritten, and an item of the Recycle Bin goes back where it was.
    /// <para>That Windows leaves deleted files the way these volumes are made up is what --verify-undelete checks on
    /// a real drive.</para>
    /// </summary>
    static class RestoreFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- deleted files: rebuilt, judged and restored (real files on made-up volumes) --");
            Directory.CreateDirectory(dir);
            Checks(check);
            DamageRanges(check);
            OverlappingRuns(check);
            UnreadableNamedFile(Path.Combine(dir, "read errors"), check);
            Ntfs(Path.Combine(dir, "ntfs"), check);
            Fat(Path.Combine(dir, "fat32"), check, exfat: false);
            Fat(Path.Combine(dir, "exfat"), check, exfat: true);
            InPieces(Path.Combine(dir, "pieces"), check);
            Points(sb, Path.Combine(dir, "points"), check);
            InFreeSpace(Path.Combine(dir, "found"), check);
            UnreadableFreeCluster(check);
            FoundNames(check);
            AroundDeletedFiles(check);
            Bin(Path.Combine(dir, "bin"), check);
        }

        /// <summary>A JPEG with the notes a camera puts in front of the picture (EXIF): its make, model and when it was taken.</summary>
        internal static byte[] WithExif(byte[] jpeg, string make, string model, string taken)
        {
            // TIFF, little-endian: the first list (make, model, where the EXIF list is), the EXIF list (when taken), the texts
            var t = new MemoryStream();
            void U16(int v) { t.WriteByte((byte)v); t.WriteByte((byte)(v >> 8)); }
            void U32(long v) { for (int k = 0; k < 4; k++) t.WriteByte((byte)(v >> (8 * k))); }
            byte[] mk = Encoding.ASCII.GetBytes(make + "\0"), md = Encoding.ASCII.GetBytes(model + "\0"), tk = Encoding.ASCII.GetBytes(taken + "\0");
            const int first = 8, exif = first + 2 + 3 * 12 + 4, texts = exif + 2 + 12 + 4;
            t.Write(new byte[] { (byte)'I', (byte)'I', 42, 0 }, 0, 4); U32(first);
            U16(3);
            U16(0x010F); U16(2); U32(mk.Length); U32(texts);
            U16(0x0110); U16(2); U32(md.Length); U32(texts + mk.Length);
            U16(0x8769); U16(4); U32(1); U32(exif);
            U32(0);
            U16(1);
            U16(0x9003); U16(2); U32(tk.Length); U32(texts + mk.Length + md.Length);
            U32(0);
            t.Write(mk, 0, mk.Length); t.Write(md, 0, md.Length); t.Write(tk, 0, tk.Length);
            var tiff = t.ToArray();
            int len = 2 + 6 + tiff.Length;
            var app1 = new byte[] { 0xFF, 0xE1, (byte)(len >> 8), (byte)len, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 }.Concat(tiff);
            return jpeg.Take(2).Concat(app1).Concat(jpeg.Skip(2)).ToArray();
        }

        /// <summary>What files found in free space say of themselves (FoundMeta), kind by kind, on made-up files.</summary>
        static void FoundNames(Action<bool, string> check)
        {
            string title;
            long when;
            var said = new List<string>();
            void Of(string type, byte[] b) { FoundMeta.Of(new MemoryStream(b), type, out title, out when); }
            long Local(int y, int mo, int d, int h, int mi, int s) => new DateTime(y, mo, d, h, mi, s, DateTimeKind.Local).ToFileTimeUtc();
            long Utc(int y, int mo, int d, int h, int mi, int s) => new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc).ToFileTimeUtc();
            void Expect(string what, string t, long w) { if (title != t || when != w) said.Add($"{what}: \"{title}\" {when}, not \"{t}\" {w}"); }

            Of("jpg", WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 140), "Canon", "Canon EOS 5D", "2019:04:03 10:20:30"));
            Expect("JPEG", "Canon EOS 5D", Local(2019, 4, 3, 10, 20, 30));
            Of("jpg", WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 141), "Apple", "iPhone 13", "2022:12:24 20:15:00"));
            Expect("JPEG of a phone", "iPhone 13", Local(2022, 12, 24, 20, 15, 0));
            Of("jpg", WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 142), "NIKON CORPORATION", "D750", "0000:00:00 00:00:00"));
            Expect("JPEG with an empty date", "NIKON CORPORATION D750", 0);

            // ID3 version 2.3: a Latin-1 title, an artist in UTF-16 with its mark
            var id3 = new MemoryStream();
            void Frame(string id, byte[] data) { id3.Write(Encoding.ASCII.GetBytes(id), 0, 4); id3.Write(new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, (byte)0, (byte)0 }, 0, 6); id3.Write(data, 0, data.Length); }
            Frame("TIT2", new byte[] { 0 }.Concat(Encoding.GetEncoding(28591).GetBytes("Café au lait")).ToArray());
            Frame("TPE1", new byte[] { 1, 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("Nina Simone")).ToArray());
            var frames = id3.ToArray();
            var tag = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, (byte)(frames.Length >> 7), (byte)(frames.Length & 0x7F) }.Concat(frames).Concat(SampleFiles.Mp3(143)).ToArray();
            Of("mp3", tag);
            Expect("MP3, ID3 2.3", "Nina Simone - Café au lait", 0);
            // the old tag at the end only
            var v1 = new byte[128];
            Encoding.ASCII.GetBytes("TAG").CopyTo(v1, 0);
            Encoding.ASCII.GetBytes("Blue in Green").CopyTo(v1, 3);
            Encoding.ASCII.GetBytes("Miles Davis").CopyTo(v1, 33);
            var plain = SampleFiles.Mp3(144);
            Of("mp3", plain.Take(plain.Length - 128).Concat(v1).ToArray());
            Expect("MP3, ID3 1", "Miles Davis - Blue in Green", 0);

            // FLAC: STREAMINFO, then the comments, the last block
            var c = new MemoryStream();
            void I32(int v) { for (int k = 0; k < 4; k++) c.WriteByte((byte)(v >> (8 * k))); }
            void Comment(string s) { var b = Encoding.UTF8.GetBytes(s); I32(b.Length); c.Write(b, 0, b.Length); }
            I32(3); c.Write(Encoding.ASCII.GetBytes("abc"), 0, 3); I32(3);
            Comment("ARTIST=Björk"); Comment("DATE=1997"); Comment("TITLE=Jóga");
            var comments = c.ToArray();
            var flac = new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C', 0, 0, 0, 34 }.Concat(new byte[34])
                .Concat(new byte[] { 0x84, (byte)(comments.Length >> 16), (byte)(comments.Length >> 8), (byte)comments.Length }).Concat(comments).ToArray();
            Of("flac", flac);
            Expect("FLAC", "Björk - Jóga", 0);

            // PNG: a title in its text, and its time (UTC)
            var png = SampleFiles.Picture(ImageFormat.Png, 145);
            byte[] Chunk(string type, byte[] data)
            {
                var all = new byte[12 + data.Length];
                all[0] = (byte)(data.Length >> 24); all[1] = (byte)(data.Length >> 16); all[2] = (byte)(data.Length >> 8); all[3] = (byte)data.Length;
                Encoding.ASCII.GetBytes(type).CopyTo(all, 4);
                data.CopyTo(all, 8);
                uint crc = ~FileChecks.Crc(0xFFFFFFFF, all, 4, 4 + data.Length);
                all[8 + data.Length] = (byte)(crc >> 24); all[9 + data.Length] = (byte)(crc >> 16); all[10 + data.Length] = (byte)(crc >> 8); all[11 + data.Length] = (byte)crc;
                return all;
            }
            var extra = Chunk("tEXt", Encoding.ASCII.GetBytes("Title\0Holiday map")).Concat(Chunk("tIME", new byte[] { 0x07, 0xE5, 3, 4, 5, 6, 7 })).ToArray();
            Of("png", png.Take(33).Concat(extra).Concat(png.Skip(33)).ToArray());
            Expect("PNG", "Holiday map", Utc(2021, 3, 4, 5, 6, 7));

            // PDF: a literal title with escapes, and the creation date with its offset from UTC
            var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Title (Annual report \\(final\\)) /CreationDate (D:20200102030405+01'00') >> endobj\n%%EOF\n");
            Of("pdf", pdf);
            Expect("PDF", "Annual report (final)", Utc(2020, 1, 2, 2, 4, 5));
            // ... and a title in UTF-16, written out in hex
            var hexTitle = string.Concat(new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("Zoë")).Select(x => x.ToString("X2")));
            Of("pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n<< /Title <" + hexTitle + "> >>\n%%EOF\n"));
            Expect("PDF, UTF-16", "Zoë", 0);

            // MP4: when the film was recorded (seconds from 1904, UTC), with the movie box behind the film
            var film = SampleFiles.Mp4(146, 20_000);
            long secs = (long)(new DateTime(2022, 5, 6, 7, 8, 9, DateTimeKind.Utc) - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            byte[] Box(string type, byte[] body) => new[] { (byte)((body.Length + 8) >> 24), (byte)((body.Length + 8) >> 16), (byte)((body.Length + 8) >> 8), (byte)(body.Length + 8) }
                .Concat(Encoding.ASCII.GetBytes(type)).Concat(body).ToArray();
            var mvhd = new byte[100];
            mvhd[4] = (byte)(secs >> 24); mvhd[5] = (byte)(secs >> 16); mvhd[6] = (byte)(secs >> 8); mvhd[7] = (byte)secs;
            var mp4 = Box("ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isom")).Concat(Box("mdat", new byte[5000])).Concat(Box("moov", Box("mvhd", mvhd))).ToArray();
            Of("mp4", mp4);
            Expect("MP4", null, Utc(2022, 5, 6, 7, 8, 9));

            // nothing of the kind, or not of it at all: nothing said, and nothing thrown
            Of("jpg", SampleFiles.Picture(ImageFormat.Jpeg, 147));
            Expect("JPEG without notes", null, 0);
            foreach (string type in new[] { "jpg", "mp3", "flac", "ogg", "png", "pdf", "mp4", "tif" })
            {
                Of(type, SampleFiles.Random(148, 70_000));
                Expect(type + " of random bytes", null, 0);
            }
            Of("mp3", new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F, (byte)'T', (byte)'I', (byte)'T', (byte)'2', 0x7F, 0xFF, 0xFF, 0xFF });
            Expect("ID3 that says it is longer than it is", null, 0);
            check(said.Count == 0 && FoundMeta.Clean("a/b:c  d?") == "a b c d" && FoundMeta.Clean(" . ") == null && FoundMeta.Clean(new string('x', 80)).Length == 60,
                  "free space: what a found file says of itself is read kind by kind - a photo's camera and when it was taken (EXIF), a song's artist and title (ID3 2 and 1, FLAC), a picture's title and time (PNG), " +
                  "a document's title and date (PDF, in Latin-1 or UTF-16), when a film was recorded (MP4) - and nothing from bytes that say nothing, without ever failing" + (said.Count == 0 ? "" : " - " + string.Join("; ", said)));
        }

        static ulong Hash(byte[] b)
        {
            var x = new XxHash64();
            x.Update(b, 0, b.Length);
            return x.Digest();
        }

        static bool SameFile(string path, byte[] bytes) => path != null && File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes);

        // ------------------------------------------------------------------ is it the whole file?

        static List<(string Name, byte[] Bytes, Proof Expect)> Samples(int seed) => new List<(string, byte[], Proof)>
        {
            ("picture.png", SampleFiles.Picture(ImageFormat.Png, seed), Proof.EveryByte),
            ("photo.jpg", SampleFiles.Picture(ImageFormat.Jpeg, seed + 1), Proof.Structure),
            ("drawing.gif", SampleFiles.Picture(ImageFormat.Gif, seed + 2), Proof.Structure),
            ("scan.bmp", SampleFiles.Picture(ImageFormat.Bmp, seed + 3), Proof.Structure),
            ("report.docx", SampleFiles.Zip(seed + 4, 3, 12_000), Proof.EveryByte),
            ("paper.pdf", SampleFiles.Pdf(seed + 5), Proof.Structure),
            ("clip.mp4", SampleFiles.Mp4(seed + 6, 60_000), Proof.Structure),
            ("sound.wav", SampleFiles.Wav(seed + 7), Proof.Structure),
            ("data.sqlite", SampleFiles.Sqlite(seed + 8), Proof.Structure),
            ("notes.txt", SampleFiles.Text(seed + 9, 20_000), Proof.Structure),
            ("blob.bin", SampleFiles.Random(seed + 10, 30_000), Proof.NoCheck),
        };

        static Proof Judge(string name, byte[] bytes) => Recovery.Judge(name, new MemoryStream(bytes), 4096, false).Proof;

        static void Checks(Action<bool, string> check)
        {
            var samples = Samples(11);
            string Wrong(Func<(string Name, byte[] Bytes, Proof Expect), (Proof Got, Proof Want)> f) =>
                string.Join("; ", samples.Select(s => (s.Name, R: f(s))).Where(x => x.R.Got != x.R.Want).Select(x => $"{x.Name} is {x.R.Got}, not {x.R.Want}"));

            string wrong = Wrong(s => (Judge(s.Name, s.Bytes), s.Expect));
            check(wrong == "", "whole files are known for whole: a PNG and a ZIP (as .docx) by their own check sums over every byte; JPEG, GIF, BMP, PDF, MP4, WAV, SQLite and text " +
                               "by how they begin, end and add up; plain data cannot be checked and is said so" + (wrong == "" ? "" : " - " + wrong));

            // cut short at 60%: every kind that has an end to miss says so (text and plain data have none) - and as each
            // still begins as itself, it is called "in part", not gone
            wrong = Wrong(s =>
            {
                var cut = new byte[s.Bytes.Length * 6 / 10];
                Buffer.BlockCopy(s.Bytes, 0, cut, 0, cut.Length);
                return (Judge(s.Name, cut), s.Name == "notes.txt" || s.Name == "blob.bin" ? s.Expect : Proof.Partly);
            });
            check(wrong == "", "a file cut short is not called complete: nine kinds notice their end is missing and are called \"in part\" (text and plain data have no end to miss)" + (wrong == "" ? "" : " - " + wrong));

            // one cluster in the middle blanked, as an SSD erases part of a file
            var blind = new HashSet<string> { "scan.bmp", "paper.pdf", "sound.wav", "data.sqlite", "blob.bin" };
            wrong = Wrong(s =>
            {
                var holed = (byte[])s.Bytes.Clone();
                Array.Clear(holed, holed.Length / 2 / 4096 * 4096, 4096);
                return (Judge(s.Name, holed), s.Name == "clip.mp4" ? Proof.NoCheck : blind.Contains(s.Name) ? s.Expect : Proof.Partly);
            });
            check(wrong == "", "a blank cluster in the middle: found in a PNG and a ZIP by their check sums, in a JPEG, a GIF and text by what they are made of (each is \"in part\" then); in an MP4 film it makes a maybe " +
                               "(film is packed tight, but silence is zeros too) - and it is NOT found in a BMP, PDF, WAV or SQLite file, where zeros are nothing unusual and no check sum says otherwise " +
                               "(which is why those are called complete \"by structure\", not for certain)" + (wrong == "" ? "" : " - " + wrong));

            // the first cluster written over by something else: nothing says any more that this is the file - except in
            // an archive and in text, whose parts further on can be told without the beginning
            var findable = new HashSet<string> { "report.docx", "notes.txt" };
            wrong = Wrong(s =>
            {
                var over = (byte[])s.Bytes.Clone();
                SampleFiles.Random(99, 4096).CopyTo(over, 0);
                return (Judge(s.Name, over), s.Name == "blob.bin" ? Proof.NoCheck : findable.Contains(s.Name) ? Proof.Partly : Proof.Broken);
            });
            check(wrong == "", "a file whose beginning was written over by something else is not called complete, whatever its kind: it is called gone - or, an archive and text, \"in part\", " +
                               "as their parts further on can be found without the beginning" + (wrong == "" ? "" : " - " + wrong));

            wrong = Wrong(s => (Judge(s.Name, new byte[s.Bytes.Length]), Proof.Erased));
            check(wrong == "", "nothing but zeros is called erased, whatever the file's name" + (wrong == "" ? "" : " - " + wrong));

            // a picture stored in several passes (as cameras' and the web's "progressive" pictures are): parts, picture
            // data, a table, more picture data, the end mark
            var passes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xC2, 0x00, 0x04, 1, 2, 0xFF, 0xDA, 0x00, 0x03, 9 };
            passes.AddRange(SampleFiles.Random(71, 6000).Select(x => x == 0xFF ? (byte)0xFE : x));
            passes.AddRange(new byte[] { 0xFF, 0xC4, 0x00, 0x14, 0x00, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 5 });      // a table with one code in it
            int firstPass = passes.Count;
            passes.AddRange(new byte[] { 0xFF, 0xDA, 0x00, 0x03, 9 });
            passes.AddRange(SampleFiles.Random(72, 6000).Select(x => x == 0xFF ? (byte)0xFE : x));
            passes.AddRange(new byte[] { 0xFF, 0xD9 });
            check(Judge("passes.jpg", passes.ToArray()) == Proof.Structure && Judge("passes.jpg", passes.Take(firstPass).ToArray()) == Proof.Partly && Judge("passes.jpg", passes.Take(firstPass - 5).ToArray()) == Proof.Partly,
                  "a JPEG stored in several passes is whole only with its end mark: cut after the first pass it is not called complete, but there in part");

            check(Recovery.Safe("a<b>:c?.txt") == "a_b__c_.txt" && Recovery.Safe("CON.txt") == "_CON.txt" && Recovery.Safe("lpt1") == "_lpt1" && Recovery.Safe("trailing. ") == "trailing" &&
                  Recovery.Safe("") == "_" && Recovery.Safe(new string('x', 300) + ".jpg").Length == 200 && Recovery.Safe(new string('x', 300) + ".jpg").EndsWith(".jpg"),
                  "a name out of a deleted record is made one Windows takes before a file is written under it");
        }

        // ------------------------------------------------------------------ NTFS

        /// <summary>
        /// A made-up NTFS drive with thirteen deleted files, searched: seven that are there (whole by check sum, whole by
        /// structure, inside its record, in two pieces, with space never written, with its folder gone), one erased, one
        /// written over, one whose clusters are another file's, one compressed - and two that are there in part: an
        /// archive with a cluster erased, and text with a cluster that is another file's now.
        /// <paramref name="original"/>: what each held.  The Recover page is tried on the same drive (--view recover
        /// --action "lab|folder").
        /// </summary>
        internal static NtfsMftScanner.DeletedScan SampleDrive(out Dictionary<string, byte[]> original)
        {
            const int cs = NtfsLab.Cluster;
            var lab = new NtfsLab(1024);
            ulong root = NtfsLab.Ref(5, 5), docs = NtfsLab.Ref(16, 3);
            for (int r = 0; r < 16; r++) lab.End(lab.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
            lab.End(lab.Begin(16, 3, true, true, root, "Docs"));

            var files = new Dictionary<string, byte[]>();
            int next = 40, record = 18;
            int Put(string name, byte[] bytes, ulong parent)
            {
                int clusters = (bytes.Length + cs - 1) / cs, lcn = next;
                Array.Copy(bytes, 0, lab.Volume, lcn * cs, bytes.Length);
                lab.File(record++, 2, false, parent, name, lcn, clusters, bytes.Length);
                files[name] = bytes;
                next += clusters + 3;
                return lcn;
            }
            Put("picture.png", SampleFiles.Picture(ImageFormat.Png, 31), docs);
            Put("photo.jpg", SampleFiles.Picture(ImageFormat.Jpeg, 32), docs);
            Put("report.docx", SampleFiles.Zip(33, 3, 12_000), docs);
            Put("lost and found.txt", SampleFiles.Text(34, 9000), NtfsLab.Ref(30, 2));     // its folder's record is gone
            var film = SampleFiles.Mp4(35, 60_000);
            lab.Blank(Put("clip.mp4", film, docs), (film.Length + cs - 1) / cs);             // the drive erased it
            var old = SampleFiles.Picture(ImageFormat.Png, 36);
            int oldAt = Put("old.png", old, docs);
            SampleFiles.Random(98, cs).CopyTo(lab.Volume, oldAt * cs);                       // a file that is gone too wrote over its beginning
            var taken = SampleFiles.Picture(ImageFormat.Jpeg, 37);
            lab.Use(Put("taken.jpg", taken, docs), (taken.Length + cs - 1) / cs);            // its clusters are another file's now
            var torn = SampleFiles.Zip(47, 3, 12_000);
            lab.Blank(Put("torn.docx", torn, docs) + torn.Length / cs / 2, 1);               // the drive erased one cluster in its middle
            var shared = SampleFiles.Text(48, 3 * cs - 100);
            int sharedAt = Put("shared.txt", shared, docs);
            OtherFiles.CopyTo(lab.Volume, (sharedAt + 1) * cs);                              // its middle cluster is another file's now,
            lab.Use(sharedAt + 1, 1);                                                        // and holds what that file wrote there

            // contents inside the record
            var tinyBytes = SampleFiles.Text(38, 300);
            var tiny = lab.Begin(record++, 2, false, false, docs, "tiny.txt");
            tiny.Resident(0x80, tinyBytes);
            lab.End(tiny);
            files["tiny.txt"] = tinyBytes;

            // a file in two pieces, 23 clusters apart
            var pdf = SampleFiles.Pdf(39);
            int n = (pdf.Length + cs - 1) / cs, first = 3, a = next, b = a + 23;
            Array.Copy(pdf, 0, lab.Volume, a * cs, first * cs);
            Array.Copy(pdf, first * cs, lab.Volume, b * cs, pdf.Length - first * cs);
            var two = lab.Begin(record++, 2, false, false, docs, "two pieces.pdf");
            two.Outside(0x80, (long)n * cs, pdf.Length, null, a, first);
            NtfsLab.Runs(two, 0, n - 1, 0x21, (byte)first, (byte)a, (byte)(a >> 8), 0x11, (byte)(n - first), 23);
            lab.End(two);
            files["two pieces.pdf"] = pdf;
            next = b + n;

            // space set aside for a file but written only as far as 5,000 bytes: past that it read as zeros, whatever its clusters hold
            var noise = SampleFiles.Random(40, 3 * cs);
            Array.Copy(noise, 0, lab.Volume, next * cs, noise.Length);
            var padded = lab.Begin(record++, 2, false, false, docs, "padded.bin");
            padded.Outside(0x80, 3 * cs, 3 * cs - 50, null, next, 3, written: 5000);
            lab.End(padded);
            var paddedBytes = new byte[3 * cs - 50];
            Array.Copy(noise, paddedBytes, 5000);
            files["padded.bin"] = paddedBytes;
            next += 6;

            var packed = lab.Begin(record++, 2, false, false, docs, "packed.log");
            packed.Outside(0x80, 2 * cs, 7000, null, next, 2);
            NtfsLab.AttributeFlags(packed, 1);                                               // compressed by NTFS
            lab.End(packed);

            // a picture that no record names any more: only a search of the free space finds it
            var orphan = SampleFiles.Picture(ImageFormat.Png, 49, 120, 90);
            Array.Copy(orphan, 0, lab.Volume, 900 * cs, orphan.Length);

            original = new Dictionary<string, byte[]>(files) { ["(no record)"] = orphan };
            return NtfsMftScanner.FindDeletedInImage(lab.Image(), lab.ClustersInUse, 0);
        }

        /// <summary>What the other file wrote into the cluster it took from "shared.txt": never to be found in what is restored.</summary>
        internal static readonly byte[] OtherFiles = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("ANOTHER FILE'S OWN LINES - NOT TO BE READ.\r\n", 4096 / 44 + 1))).Take(4096).ToArray();

        static void Ntfs(string dir, Action<bool, string> check)
        {
            const int cs = NtfsLab.Cluster;
            using (var scan = SampleDrive(out var original))
            {
                var d = scan.Files;
                var at = new Dictionary<string, int>();
                for (int i = 0; i < d.Count; i++) at[d.NameOf(i)] = i;
                var want = new Dictionary<string, Proof>
                {
                    ["picture.png"] = Proof.EveryByte, ["photo.jpg"] = Proof.Structure, ["report.docx"] = Proof.EveryByte, ["lost and found.txt"] = Proof.Structure,
                    ["tiny.txt"] = Proof.InRecord, ["two pieces.pdf"] = Proof.Structure, ["padded.bin"] = Proof.NoCheck,
                    ["clip.mp4"] = Proof.Erased, ["old.png"] = Proof.Broken, ["taken.jpg"] = Proof.NotRead, ["packed.log"] = Proof.NotRead,
                    ["torn.docx"] = Proof.Partly, ["shared.txt"] = Proof.NotRead,
                };
                var missing = want.Keys.Where(k => !at.ContainsKey(k)).ToList();
                check(missing.Count == 0 && d.Count == want.Count, "NTFS: the thirteen deleted files are found" + (missing.Count == 0 ? "" : " - missing " + string.Join(", ", missing)));
                if (missing.Count > 0) return;

                // read from the drive and judged, nothing written
                var seen = want.Keys.ToDictionary(k => k, k => Recovery.Examine(d, at[k], cs, scan.Read));
                var wrong = want.Where(kv => seen[kv.Key].Proof != kv.Value).Select(kv => $"{kv.Key} is {seen[kv.Key].Proof} ({seen[kv.Key].What}), not {kv.Value}").ToList();
                check(wrong.Count == 0, "NTFS: each is judged for what it is - whole by check sum, whole by structure, inside its record, data that cannot be checked, erased, " +
                                        "written over, another file's clusters, compressed, there in part" + (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong)));
                var whole = want.Where(kv => kv.Value <= Proof.NoCheck).Select(kv => kv.Key).ToList();
                var differ = whole.Where(k => seen[k].Bytes != original[k].Length || seen[k].Hash != Hash(original[k])).ToList();
                check(differ.Count == 0, $"NTFS: the {whole.Count} that are there are rebuilt byte for byte - from one piece, from two pieces, from inside the record, and with zeros where a file was never written" +
                                         (differ.Count == 0 ? "" : " - differ: " + string.Join(", ", differ)));

                // several at once, as the page checks them: each says what it said when it was examined alone
                var atOnce = new System.Collections.Concurrent.ConcurrentBag<KeyValuePair<string, Recovery.Outcome>>();
                System.Threading.Tasks.Parallel.ForEach(Enumerable.Repeat(want.Keys, 4).SelectMany(k => k).ToList(), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 },
                                                         k => atOnce.Add(new KeyValuePair<string, Recovery.Outcome>(k, Recovery.Examine(d, at[k], cs, scan.Read))));
                var unlike = atOnce.Where(kv => kv.Value.Proof != seen[kv.Key].Proof || kv.Value.Hash != seen[kv.Key].Hash || kv.Value.Bytes != seen[kv.Key].Bytes || kv.Value.What != seen[kv.Key].What)
                                   .Select(kv => kv.Key).Distinct().ToList();
                check(unlike.Count == 0 && atOnce.Count == 4 * want.Count,
                      "NTFS: examined several at once - the drive read one file at a time, what was read weighed on several processors - every file is judged as it is when examined alone" +
                      (unlike.Count == 0 ? "" : " - unlike: " + string.Join(", ", unlike)));

                // Restored with what the check found handed along: the file is not weighed a second time - the copy is
                // read back, is the same, and what was said stands.  A finding that is not of these bytes is not believed.
                string handedTo = Path.Combine(dir, "handed");
                var handed = Recovery.Restore(d, at["picture.png"], cs, scan.Read, handedTo, false, null, null, seen["picture.png"]);
                var notIts = Recovery.Restore(d, at["report.docx"], cs, scan.Read, handedTo, false, null, null, seen["picture.png"]);
                check(handed.Path != null && SameFile(handed.Path, original["picture.png"]) && handed.Proof == Proof.EveryByte && handed.What == seen["picture.png"].What && seen["picture.png"].Path == null &&
                      notIts.Path != null && SameFile(notIts.Path, original["report.docx"]) && notIts.What == seen["report.docx"].What && notIts.Hash == seen["report.docx"].Hash,
                      "NTFS: restored with the finding of its check handed along, a file is written and read back as ever and said to be what the check found; handed the finding of another file, " +
                      $"it is weighed afresh ({handed.Proof}; {notIts.What})");
                if (Directory.Exists(handedTo)) Directory.Delete(handedTo, true);

                // written to another drive (here: the test folder; the made-up volume is "X:")
                var restored = want.Keys.ToDictionary(k => k, k => Recovery.Restore(d, at[k], cs, scan.Read, dir));
                var bad = whole.Where(k => !SameFile(restored[k].Path, original[k])).ToList();
                bool places = restored["picture.png"].Path == Path.Combine(dir, "Docs", "picture.png") &&
                              restored["lost and found.txt"].Path == Path.Combine(dir, "(folder not known)", "lost and found.txt") &&
                              restored["padded.bin"].Path == Path.Combine(dir, Recovery.NotCheckedFolder, "Docs", "padded.bin");
                bool times = File.GetLastWriteTimeUtc(restored["picture.png"].Path).ToFileTimeUtc() == d.Modified[at["picture.png"]];
                check(bad.Count == 0 && places && times, $"NTFS: restored, the {whole.Count} files hold the bytes they had, lie under the folders they were in (or under \"folder not known\"; the one that cannot be checked under \"{Recovery.NotCheckedFolder}\", apart from the complete ones), and have their dates back" +
                                                         (bad.Count == 0 ? "" : " - not the same: " + string.Join(", ", bad)) + (places ? "" : " - not where expected: " + restored["picture.png"].Path));
                var gone = want.Where(kv => kv.Value > Proof.NoCheck).Select(kv => kv.Key).ToList();
                var left = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                check(gone.All(k => restored[k].Path == null) && left.Length == whole.Count && !left.Any(f => f.EndsWith(".part")),
                      $"NTFS: of the {gone.Count} that are erased, written over, there only in part or not readable nothing is written unless asked for - no empty or half file is left behind ({left.Length} files in the folder)");

                // A file that lost a cluster to another file is read around it, when the map of clusters in use is given.
                var around = Recovery.Examine(d, at["shared.txt"], cs, scan.Read, scan.Bits);
                check(around.Proof == Proof.Partly && around.Taken == 1 && around.Left != null && around.Share == 66 && seen["torn.docx"].Left != null && seen["torn.docx"].Left.Kept == seen["torn.docx"].Left.Of - 1,
                      $"NTFS: a file with a cluster that is another file's now is read around it and called \"in part\" ({around.Share}%: {around.What}); so is the archive with a cluster erased ({seen["torn.docx"].What})");

                // Asked for, what is left of them is written - into a folder of its own, never among the complete files.
                string apart = Path.Combine(dir, Recovery.NotCompleteFolder);
                var part1 = Recovery.Restore(d, at["torn.docx"], cs, scan.Read, dir, inPart: true, inUse: scan.Bits);
                var part2 = Recovery.Restore(d, at["shared.txt"], cs, scan.Read, dir, inPart: true, inUse: scan.Bits);
                var none = Recovery.Restore(d, at["old.png"], cs, scan.Read, dir, inPart: true, inUse: scan.Bits);
                bool apartOk = part1.Path == Path.Combine(apart, "Docs", "torn.docx") && part2.Path == Path.Combine(apart, "Docs", "shared.txt") && none.Path == null && none.Proof == Proof.Broken;
                var archive = apartOk ? File.ReadAllBytes(part1.Path) : new byte[0];
                var text = apartOk ? File.ReadAllBytes(part2.Path) : new byte[0];
                var was = original["shared.txt"];
                bool archiveOk = apartOk && part1.Proof == Proof.Partly && Judge("torn.docx", archive) == Proof.EveryByte && part1.Left != null && part1.Left.Kept == part1.Left.Of - 1;
                bool textOk = apartOk && part2.Proof == Proof.Partly && text.Take(cs).SequenceEqual(was.Take(cs)) && text.Skip(text.Length - (was.Length - 2 * cs)).SequenceEqual(was.Skip(2 * cs)) &&
                              Encoding.ASCII.GetString(text).Contains("bytes of this file are gone") && !Encoding.ASCII.GetString(text).Contains("ANOTHER FILE");
                string note = File.Exists(Path.Combine(apart, Recovery.NoteName)) ? File.ReadAllText(Path.Combine(apart, Recovery.NoteName)) : "";
                var inApart = Directory.Exists(apart) ? Directory.GetFiles(apart, "*", SearchOption.AllDirectories) : new string[0];
                check(apartOk && archiveOk && textOk && note.Contains("Docs\\torn.docx") && note.Contains("Docs\\shared.txt") && inApart.Length == 3 &&
                      Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == whole.Count + 3 && !Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Any(f => f.EndsWith(".part")),
                      $"NTFS: asked for, what is left of the two is written into \"{Recovery.NotCompleteFolder}\", apart from the complete files, with a note that says what is missing of each: the archive anew from " +
                      "its entries that are whole (it unpacks to its check sums), the text with a line where a cluster is gone - and nothing of the file that took that cluster. Of the one written over, nothing is written" +
                      (apartOk ? "" : $" - not where expected: {part1.Path}, {part2.Path}, {none.Path} ({part1.What}; {part2.What})") + (archiveOk ? "" : " - the archive is not right") + (textOk ? "" : " - the text is not right"));
                var again = Recovery.Restore(d, at["picture.png"], cs, scan.Read, dir);
                check(again.Path == Path.Combine(dir, "Docs", "picture (2).png") && SameFile(again.Path, original["picture.png"]) && SameFile(restored["picture.png"].Path, original["picture.png"]),
                      "NTFS: restoring never overwrites - a second copy gets \" (2)\"");

                string race = Path.Combine(dir, "simultaneous"), other = Path.Combine(race, "Docs", "picture.png");
                var second = Recovery.Restore(d, at["picture.png"], cs, scan.Read, race, wrote: n =>
                {
                    if (n == -1) File.WriteAllText(other, "first copy");
                });
                check(second.Path == Path.Combine(race, "Docs", "picture (2).png") && SameFile(second.Path, original["picture.png"]) &&
                      File.ReadAllText(other) == "first copy", "a name taken during restore keeps both completed files");
                string salvageTo = Path.Combine(dir, "salvage collision");
                string otherPart = Path.Combine(salvageTo, Recovery.NotCompleteFolder, "Docs", "torn.docx.anew.part");
                Directory.CreateDirectory(Path.GetDirectoryName(otherPart));
                File.WriteAllText(otherPart, "keep me");
                var salvaged = Recovery.Restore(d, at["torn.docx"], cs, scan.Read, salvageTo, true, scan.Bits);
                check(salvaged.Path != null && File.ReadAllText(otherPart) == "keep me",
                      "salvaging a file leaves another restore's temporary file alone");

                // never onto the drive the file was deleted from
                int before = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
                d.Root = Path.GetPathRoot(Path.GetFullPath(dir)).TrimEnd('\\');
                var refused = Recovery.Restore(d, at["picture.png"], cs, scan.Read, dir);
                d.Root = "X:";
                check(refused.Proof == Proof.NotRead && refused.Path == null && Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == before,
                      "restoring into a folder on the drive the file was deleted from is refused, and nothing is written (" + refused.What + ")");
            }
        }

        // ------------------------------------------------------------------ FAT32 and exFAT

        static void Fat(string dir, Action<bool, string> check, bool exfat)
        {
            string what = exfat ? "exFAT" : "FAT32";
            int cs = exfat ? 4096 : 512;
            var t = RecoverFixtures.T0;
            var bytes = new Dictionary<string, byte[]>
            {
                ["holiday picture.png"] = SampleFiles.Picture(ImageFormat.Png, 41), ["letter to anna.docx"] = SampleFiles.Zip(42, 3, 12_000),
                ["notes for later.txt"] = SampleFiles.Text(43, 3000), ["inside photo.jpg"] = SampleFiles.Picture(ImageFormat.Jpeg, 44),
                ["set aside.bin"] = SampleFiles.Random(45, 3 * cs - 50),
                // larger than is read from the drive at once (1 MB): read on from the middle of its one piece
                ["a long film.mp4"] = SampleFiles.Mp4(46, 1_500_000),
            };
            var item = bytes.ToDictionary(kv => kv.Key, kv => FatImages.File(kv.Key, kv.Value.Length, t));
            var blank = FatImages.File("never written.bin", 2000, t);
            var trip = FatImages.Folder(exfat ? "+Trip" : "Trip", t, item["inside photo.jpg"]);
            var root = FatImages.Folder("", t, item["holiday picture.png"], item["letter to anna.docx"], item["notes for later.txt"], item["set aside.bin"], item["a long film.mp4"], blank,
                                        FatImages.File("stays here.txt", 500, t), trip);
            byte[] img;
            Action<FatImages.Item> delete;
            Func<FatImages.Item, long> where;
            if (exfat)
            {
                var lab = new RecoverFixtures.ExLab(FatImages.ExFat(root, 3, fragment: false, damage: false), root);
                img = lab.Img;
                delete = i => lab.Delete(i);
                where = i => lab.Offset(i.First);
                // exFAT keeps how far a file was written apart from its length: this one only 1,000 bytes
                long set = lab.Find(item["set aside.bin"]);
                BitConverter.GetBytes(1000L).CopyTo(img, set + 32 + 8);
                lab.Checksum(set);
            }
            else
            {
                var lab = new RecoverFixtures.FatLab(FatImages.Fat(32, root, fragment: false), 32);
                img = lab.Img;
                delete = lab.Delete;
                where = i => lab.ClusterOffset(i.First);
            }
            foreach (var kv in bytes) Array.Copy(kv.Value, 0, img, where(item[kv.Key]), kv.Value.Length);
            if (exfat)
            {
                var written = new byte[bytes["set aside.bin"].Length];
                Array.Copy(bytes["set aside.bin"], written, 1000);
                bytes["set aside.bin"] = written;
            }
            foreach (var file in item.Values.Where(x => x != item["inside photo.jpg"])) delete(file);
            delete(blank);
            delete(item["inside photo.jpg"]);
            delete(trip);

            var res = RecoverFixtures.ReadFat(img, out string why);
            check(res != null, $"{what}: the volume with deleted files is read" + (res == null ? " - " + why : ""));
            if (res == null) return;
            var d = res.Files;
            var at = new Dictionary<string, int>();
            for (int i = 0; i < d.Count; i++)
                if (d.Class[i] != Verdict.Folder && d.Size[i] > 0) at[d.NameOf(i)] = i;
            var want = new Dictionary<string, Proof>
            {
                ["holiday picture.png"] = Proof.EveryByte, ["letter to anna.docx"] = Proof.EveryByte, ["notes for later.txt"] = Proof.Structure,
                ["inside photo.jpg"] = Proof.Structure, ["set aside.bin"] = Proof.NoCheck, ["a long film.mp4"] = Proof.Structure, ["never written.bin"] = Proof.Erased,
            };
            var missing = want.Keys.Where(k => !at.ContainsKey(k)).ToList();
            check(missing.Count == 0 && at.Count == want.Count, $"{what}: the seven deleted files are found, the one still there is not" + (missing.Count == 0 ? $" ({at.Count})" : " - missing " + string.Join(", ", missing)));
            if (missing.Count > 0) return;
            var restored = want.Keys.ToDictionary(k => k, k => Recovery.Restore(d, at[k], res.ClusterSize, res.ReadClusters, dir));
            var wrong = want.Where(kv => restored[kv.Key].Proof != kv.Value).Select(kv => $"{kv.Key} is {restored[kv.Key].Proof} ({restored[kv.Key].What}), not {kv.Value}").ToList();
            var bad = bytes.Keys.Where(k => !SameFile(restored[k].Path, bytes[k])).ToList();
            check(wrong.Count == 0 && bad.Count == 0 && restored["never written.bin"].Path == null && restored["inside photo.jpg"].Path == Path.Combine(dir, "Trip", "inside photo.jpg"),
                  $"{what}: six files are restored byte for byte - one of 1.5 MB, one out of a deleted folder, to a folder of that name{(exfat ? "; one with zeros past where it was ever written" : "")} - each judged for what it is, " +
                  "and of the one that is blank nothing is written" + (wrong.Count + bad.Count == 0 ? "" : " - " + string.Join("; ", wrong.Concat(bad.Select(k => k + " differs")))));
        }

        // ------------------------------------------------------------------ FAT: a file that lay in pieces

        /// <summary>
        /// A deleted file of a FAT volume, as its record leaves it: a first cluster, a length, and "one piece" assumed.
        /// Three of them, each with the same three clusters in its middle in use by another file now:
        /// one that really lay in pieces around that file (an archive, which can prove it); one that lay in one piece
        /// and lost those clusters (the same archive); and a sound that lay in pieces but has nothing to prove it with.
        /// </summary>
        static void InPieces(string dir, Action<bool, string> check)
        {
            const int cs = 4096, head = 2, gap = 3;
            var archive = SampleFiles.Zip(81, 4, 20_000);
            var sound = SampleFiles.Wav(82, 50_000);
            int n = (archive.Length + cs - 1) / cs, m = (sound.Length + cs - 1) / cs;
            int a = 10, b = a + n + gap + 10, c = b + n + gap + 10;
            var volume = new byte[(c + m + gap + 10) * cs];
            var used = new byte[volume.Length / cs / 8 + 1];
            void Lay(byte[] bytes, int first, bool pieces)
            {
                Array.Copy(bytes, 0, volume, first * cs, pieces ? head * cs : bytes.Length);
                if (pieces) Array.Copy(bytes, head * cs, volume, (first + head + gap) * cs, bytes.Length - head * cs);
                for (int k = first + head; k < first + head + gap; k++)
                {
                    OtherFiles.CopyTo(volume, k * cs);
                    used[k >> 3] |= (byte)(1 << (k & 7));
                }
            }
            Lay(archive, a, true);
            Lay(archive, b, false);
            Lay(sound, c, true);
            var d = new DeletedFiles { Root = "X:", Folders = new List<string> { "X:" }, FolderDeleted = new List<bool> { false } };
            int Entry(string name, byte[] bytes, int first)
            {
                int clusters = (bytes.Length + cs - 1) / cs;
                int i = d.Add(d.Count, 0, 0, d.StoreName(name), name.Length, bytes.Length, (long)clusters * cs, RecoverFixtures.T0.ToFileTimeUtc(), RecoverFixtures.T0.ToFileTimeUtc(), d.Count,
                              DeletedFiles.OnePieceAssumed, DeletedFiles.Clusters);
                d.BeginRuns(i);
                d.AddRun(i, first, clusters);
                return i;
            }
            int split = Entry("in pieces.docx", archive, a), torn = Entry("one piece.docx", archive, b), tune = Entry("in pieces.wav", sound, c);
            ClusterBits bits = (first, into) =>
            {
                long from = first >> 3;
                if (from >= used.Length) return 0;
                int k = (int)Math.Min(into.Length, used.Length - from);
                Buffer.BlockCopy(used, (int)from, into, 0, k);
                return Math.Min(k * 8L, volume.Length / cs - first);
            };
            ClusterRead read = (cluster, count, into) =>
            {
                if (cluster < 0 || (cluster + count) * cs > volume.Length) return false;
                Buffer.BlockCopy(volume, (int)cluster * cs, into, 0, count * cs);
                return true;
            };
            d.Classify(bits);
            bool before = d.Class[split] == Verdict.PartlyReused && d.Class[torn] == Verdict.PartlyReused && d.Class[tune] == Verdict.PartlyReused;
            int firstRun = d.RunStart[split], runCount = d.RunCount[split], savedRuns = d.Runs;
            bool interrupted = false;
            try { Recovery.Examine(d, split, cs, (cluster, count, buffer) => throw new OperationCanceledException(), bits); }
            catch (OperationCanceledException) { interrupted = true; }
            check(interrupted && d.RunStart[split] == firstRun && d.RunCount[split] == runCount && d.Runs == savedRuns &&
                  !d.Has(split, DeletedFiles.ReadingTried), "Stopping a FAT fragment check restores the original chain for the next attempt.");
            var o1 = Recovery.Restore(d, split, cs, read, dir, inPart: true, inUse: bits);
            var o2 = Recovery.Restore(d, torn, cs, read, dir, inPart: true, inUse: bits);
            var o3 = Recovery.Restore(d, tune, cs, read, dir, inPart: true, inUse: bits);
            string apart = Path.Combine(dir, Recovery.NotCompleteFolder);
            bool others = new[] { o1, o2, o3 }.Any(o => o.Path != null && Encoding.ASCII.GetString(File.ReadAllBytes(o.Path)).Contains("ANOTHER FILE"));
            check(before && o1.Proof == Proof.EveryByte && SameFile(o1.Path, archive) && o1.Path == Path.Combine(dir, "in pieces.docx") && o1.What.Contains("in pieces"),
                  "FAT: a file that runs into another file's clusters is read the other way too - its first cluster, then the free ones that follow - and where its own check sums come out over every byte " +
                  $"that way, that is how it lay: restored whole, byte for byte, among the complete files ({o1.Proof}: {o1.What})");
            check(o2.Proof == Proof.Partly && o2.Left != null && o2.Path == Path.Combine(apart, "one piece.docx") && Judge("one piece.docx", o2.Path == null ? new byte[0] : File.ReadAllBytes(o2.Path)) == Proof.EveryByte,
                  $"FAT: the same file in one piece, with those clusters lost to the other file: the other way of reading it proves nothing, so it is not taken - the file is read around them, and is there in part ({o2.Share}%)");
            check(o3.Proof == Proof.Partly && o3.Left == null && o3.Path == Path.Combine(apart, "in pieces.wav") && !others,
                  "FAT: a sound that lay in pieces has nothing to prove it with (it adds up either way): it is not put together on a guess, but kept as it is, in part - and nothing of the other file is in any of the three");
        }

        // ------------------------------------------------------------------ files found in free space

        /// <summary>
        /// A made-up drive whose free space holds files that have no record any more - one of each kind looked for,
        /// one of them split around clusters another file uses, two lying back to back - and what must not be taken
        /// for a file: a picture cut short, a picture with a byte changed, and a file the index still names (that
        /// one is listed by its record, not found a second time).  Each is found with its exact length, byte for byte.
        /// </summary>
        static void InFreeSpace(string dir, Action<bool, string> check)
        {
            const int cs = NtfsLab.Cluster;
            var lab = new NtfsLab(4096);
            ulong root = NtfsLab.Ref(5, 5);
            for (int r = 0; r < 16; r++) lab.End(lab.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
            var put = new List<(string Type, byte[] Bytes, int Cluster, Proof Proof)>();
            int next = 40;
            // lays a file into free clusters; with a gap, its first clusters, then clusters another file uses, then the rest
            void Lay(string type, byte[] bytes, Proof proof = Proof.Structure, int apart = 2, int head = 0, int gap = 0)
            {
                int at = next, n = (bytes.Length + cs - 1) / cs;
                Array.Copy(bytes, 0, lab.Volume, at * cs, gap == 0 ? bytes.Length : head * cs);
                if (gap > 0)
                {
                    lab.Use(at + head, gap);
                    Array.Copy(bytes, head * cs, lab.Volume, (at + head + gap) * cs, bytes.Length - head * cs);
                }
                if (type != null) put.Add((type, bytes, at, proof));
                next = at + n + gap + apart;
            }
            Lay("png", SampleFiles.Picture(ImageFormat.Png, 101), Proof.EveryByte);
            Lay("jpg", SampleFiles.Picture(ImageFormat.Jpeg, 102, 400, 300), head: 5, gap: 3);        // split around three clusters of a file that is still there
            Lay("zip", SampleFiles.Zip(103, 3, 9000), Proof.EveryByte);
            var emptyZip = new byte[27];                    // no entries, five bytes of comment
            emptyZip[0] = 80; emptyZip[1] = 75; emptyZip[2] = 5; emptyZip[3] = 6; emptyZip[20] = 5;
            Encoding.ASCII.GetBytes("hello").CopyTo(emptyZip, 22);
            Lay("zip", (byte[])emptyZip.Clone(), Proof.EveryByte);
            emptyZip[8] = 1;                               // an end record referring to an entry elsewhere
            Lay(null, emptyZip);
            var emptySeven = new byte[32];
            new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }.CopyTo(emptySeven, 0);
            BitConverter.GetBytes(~FileChecks.Crc(uint.MaxValue, emptySeven, 12, 20)).CopyTo(emptySeven, 8);
            Lay("7z", (byte[])emptySeven.Clone());
            emptySeven[8] ^= 1;
            Lay(null, emptySeven);
            var emptyGz = new byte[20];                     // final fixed-Huffman block with just an end symbol
            new byte[] { 0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 3, 3, 0 }.CopyTo(emptyGz, 0);
            Lay("gz", (byte[])emptyGz.Clone(), Proof.EveryByte);
            emptyGz[12] = 1;
            Lay(null, emptyGz);
            Lay("pdf", SampleFiles.Pdf(104), apart: 0);                                                // the next file begins right behind it
            Lay("png", SampleFiles.Picture(ImageFormat.Png, 105), Proof.EveryByte);
            Lay("mp3", SampleFiles.Mp3(106));
            Lay("flac", SampleFiles.Flac(107), Proof.EveryByte);
            Lay("ogg", SampleFiles.Ogg(108), Proof.EveryByte);
            Lay("gz", SampleFiles.Gzip(109), Proof.EveryByte);
            Lay("wav", SampleFiles.Wav(110));
            Lay("mp4", SampleFiles.Mp4(111, 60_000));
            Lay("gif", SampleFiles.Picture(ImageFormat.Gif, 112));
            Lay("mkv", SampleFiles.Mkv(113));
            Lay("jpg", SampleFiles.Jpeg(114, 320, 240, restart: 5));
            // TIFF as a program writes it and as a camera does (its lists in front, the picture last), and Windows Media with and without pictures
            Lay("tif", SampleFiles.Picture(ImageFormat.Tiff, 124, 160, 120));
            Lay("tif", SampleFiles.Tiff(125, 20_000, 20_000));
            Lay("wmv", SampleFiles.Asf(126, 30, 1000, film: true));
            Lay("wma", SampleFiles.Asf(127, 30));
            // a camera's raw file is a TIFF with a further list for the picture itself: who made it, or a mark of its own, says which kind
            byte[] Raw(int seed, string maker, bool ownMark = false, bool canon = false)
            {
                var ms = new MemoryStream();
                void L16(int v) { ms.WriteByte((byte)v); ms.WriteByte((byte)(v >> 8)); }
                void L32(long v) { L16((int)v); L16((int)(v >> 16)); }
                void Field(int tag, int type, long count, long value) { L16(tag); L16(type); L32(count); L32(value); }
                int fields = ownMark ? 3 : 2, list = 16, text = list + 2 + 12 * fields + 4, further = text + 8, strip = further + 2 + 2 * 12 + 4;
                ms.Write(new byte[] { 0x49, 0x49, 0x2A, 0 }, 0, 4); L32(list);
                ms.Write(canon ? new byte[] { (byte)'C', (byte)'R', 2, 0, 0, 0, 0, 0 } : new byte[8], 0, 8);
                L16(fields);
                Field(0x10F, 2, 8, text);
                Field(0x14A, 4, 1, further);
                if (ownMark) Field(0xC612, 1, 4, 0x00000401);
                L32(0);
                ms.Write(Encoding.ASCII.GetBytes((maker + "\0\0\0\0\0\0\0\0").Substring(0, 8)), 0, 8);
                L16(2);
                Field(0x111, 4, 1, strip);
                Field(0x117, 4, 1, 30_000);
                L32(0);
                var picture = SampleFiles.Random(seed, 30_000);
                ms.Write(picture, 0, picture.Length);
                return ms.ToArray();
            }
            // (the notes a camera puts into a picture are lists of the same make, with no picture of their own: no file)
            Lay(null, new byte[] { 0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x0F, 0x01, 2, 0, 4, 0, 0, 0, (byte)'A', (byte)'b', (byte)'c', 0, 0, 0, 0, 0 });
            // (a TIFF that names a small picture with its length and the large one without: where it ends cannot be said, and it is not listed short)
            var noLengths = new byte[] { 0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, 3, 0, 0x11, 0x01, 4, 0, 1, 0, 0, 0, 0x90, 0x01, 0, 0, 0x01, 0x02, 4, 0, 1, 0, 0, 0, 200, 0, 0, 0, 0x02, 0x02, 4, 0, 1, 0, 0, 0, 100, 0, 0, 0, 0, 0, 0, 0 };
            Lay(null, noLengths.Concat(SampleFiles.Random(132, 5000 - noLengths.Length)).ToArray());
            Lay("nef", Raw(128, "NIKON CO"));
            Lay("arw", Raw(129, "SONY"));
            Lay("dng", Raw(130, "Maker", ownMark: true));
            Lay("cr2", Raw(131, "Canon", canon: true));
            var film = SampleFiles.Mp4(119, 40_000);
            int ftyp = film[3];                                                                        // (the first box, and how long it says it is)
            var withOwn = film.Take(ftyp).Concat(new byte[] { 0, 0, 0, 16, (byte)'b', (byte)'e', (byte)'a', (byte)'m', 1, 2, 3, 4, 5, 6, 7, 8 }).Concat(film.Skip(ftyp)).ToArray();
            Lay("mp4", withOwn);                                                                       // a box of the maker's own between the known ones
            // sound with two tags behind it, as music programs leave it; and a film whose last part says "to the end of
            // the file" - its index says how much film there is
            var song = SampleFiles.Mp3(120);
            var ape = new byte[32 + 200];
            Encoding.ASCII.GetBytes("APETAGEX").CopyTo(ape, 0);
            ape[8] = 0xD0; ape[9] = 0x07; ape[12] = 200;
            SampleFiles.Random(121, 200).CopyTo(ape, 32);
            Lay("mp3", song.Take(song.Length - 128).Concat(ape).Concat(song.Skip(song.Length - 128)).ToArray());
            Lay("mp4", FileKindFixtures.Mp4WithTables(122, out _, out _, toTheEnd: true));
            // An archive that holds another archive as it is, beginning on a cluster's first byte, and does not say in
            // front how long that entry is: its end is found by its end record (not the inner archive's, which comes
            // first), and the inner archive is part of it - not a second file.
            var inner = SampleFiles.ZipStreamed(123, 2, true, out _);
            uint innerSum = ~FileChecks.Crc(0xFFFFFFFF, inner, 0, inner.Length);
            var outer = new MemoryStream();
            void Le(Stream to, long v, int bytes) { for (int k = 0; k < bytes; k++) to.WriteByte((byte)(v >> (8 * k))); }
            var entryName = Encoding.ASCII.GetBytes("inner.zip");
            int pad = cs - 30 - entryName.Length;
            outer.Write(new byte[] { (byte)'P', (byte)'K', 3, 4, 20, 0, 8, 0, 0, 0, 0, 0, 0x21, 0x58 }, 0, 14);
            Le(outer, 0, 12); Le(outer, entryName.Length, 2); Le(outer, pad, 2);
            outer.Write(entryName, 0, entryName.Length);
            outer.Write(new byte[pad], 0, pad);
            outer.Write(inner, 0, inner.Length);
            outer.Write(new byte[] { (byte)'P', (byte)'K', 7, 8 }, 0, 4); Le(outer, innerSum, 4); Le(outer, inner.Length, 4); Le(outer, inner.Length, 4);
            long listAt = outer.Position;
            outer.Write(new byte[] { (byte)'P', (byte)'K', 1, 2, 20, 0, 20, 0, 8, 0, 0, 0, 0, 0, 0x21, 0x58 }, 0, 16);
            Le(outer, innerSum, 4); Le(outer, inner.Length, 4); Le(outer, inner.Length, 4); Le(outer, entryName.Length, 2); Le(outer, 0, 12); Le(outer, 0, 4);
            outer.Write(entryName, 0, entryName.Length);
            long listSize = outer.Position - listAt;
            outer.Write(new byte[] { (byte)'P', (byte)'K', 5, 6, 0, 0, 0, 0, 1, 0, 1, 0 }, 0, 12); Le(outer, listSize, 4); Le(outer, listAt, 4); Le(outer, 0, 2);
            Lay("zip", outer.ToArray(), Proof.EveryByte);
            var dated = WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 124, 300, 200), "Google", "Pixel 7", "2023:07:15 18:02:11");
            Lay("jpg", dated);                                                                         // a photo with its camera's notes
            var whole = SampleFiles.Picture(ImageFormat.Jpeg, 115, 400, 300);
            Lay(null, whole.Take(whole.Length * 6 / 10).ToArray());                                    // cut short: no file
            var changed = SampleFiles.Picture(ImageFormat.Png, 116);
            changed[changed.Length / 2] ^= 0x40;
            Lay(null, changed);                                                                        // a byte changed: its check sum says no
            var named = SampleFiles.Picture(ImageFormat.Png, 117);
            int namedAt = next;
            Lay(null, named);
            next = 3600;
            Lay("gif", SampleFiles.Picture(ImageFormat.Gif, 118));                                     // far from the others, near the end of the drive
            lab.File(18, 2, false, root, "still named.png", namedAt, (named.Length + cs - 1) / cs, named.Length);   // the index still names this one

            using (var scan = NtfsMftScanner.FindDeletedInImage(lab.Image(), lab.ClustersInUse, 0))
            {
                var search = DeletedSearch.From(scan);
                var found = search.SearchFreeSpace(System.Threading.CancellationToken.None);

                // That search kept several stretches of the drive asked for at once.  Reading one after another it must
                // find and count the same; and with readers that are slow, several reads are seen under way at once,
                // each stretch read through one of them and not through the search's own reader.
                // (the search's own reads on its own thread: what its checkers read to follow beginnings up is not counted -
                // how much of that there is depends on which of them is quicker)
                int ownReads = 0, now = 0, together = 0, aheadReads = 0, me = System.Threading.Thread.CurrentThread.ManagedThreadId;
                ClusterRead own = (c, n, into) =>
                {
                    if (System.Threading.Thread.CurrentThread.ManagedThreadId == me) ownReads++;
                    return search.Read(c, n, into);
                };
                var oneByOne = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, own, search.Files, System.Threading.CancellationToken.None, null, long.MaxValue, null, search.Bridge);
                int readsAlone = ownReads;
                ownReads = 0;
                var counting = new object();
                var slow = Enumerable.Range(0, 3).Select(_ => scan.AnotherReader()).Select(lane => (ClusterRead)((c, n, into) =>
                {
                    int mine = System.Threading.Interlocked.Increment(ref now);
                    lock (counting)
                    {
                        together = Math.Max(together, mine);
                        aheadReads++;
                    }
                    System.Threading.Thread.Sleep(2);
                    bool ok = lane(c, n, into);
                    System.Threading.Interlocked.Decrement(ref now);
                    return ok;
                })).ToArray();
                var three = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, own, search.Files, System.Threading.CancellationToken.None, null, long.MaxValue, null, search.Bridge, slow);
                // (and with more readers than there are stretches, most of them never handed one: each is let go at the end)
                var many = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, search.Read, search.Files, System.Threading.CancellationToken.None, null, long.MaxValue, null, search.Bridge,
                                            Enumerable.Range(0, 64).Select(_ => scan.AnotherReader()).ToArray());
                check(found.AtOnce == DeletedSearch.ReadsAtOnce && oneByOne.AtOnce == 0 && three.AtOnce == 3 && many.AtOnce == 64 && found.Count > 5 && found.Stretches >= 8 &&
                      SearchSaid(oneByOne) == SearchSaid(found) && SearchSaid(three) == SearchSaid(found) && SearchSaid(many) == SearchSaid(found) &&
                      together >= 2 && together <= 3 && aheadReads >= three.Stretches && readsAlone - ownReads >= three.Stretches,
                      $"free space: with several stretches of the drive asked for at once the search finds and counts what it does reading one after another ({found.Count} files, {found.Stretches} stretches; " +
                      $"with three slow readers {together} reads were under way at once, {aheadReads} through them and {readsAlone - ownReads} fewer through the search's own)");
                var wrong = new List<string>();
                for (int k = 0; k < Math.Min(found.Count, put.Count); k++)
                {
                    byte[] read;
                    using (var stream = found.Open(k))
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        read = ms.ToArray();
                    }
                    if (found.Cluster[k] != put[k].Cluster || found.Type[k] != put[k].Type || found.Bytes[k] != put[k].Bytes.Length || found.Proof[k] != put[k].Proof || !read.SequenceEqual(put[k].Bytes))
                        wrong.Add($"{k + 1}: a {found.Type[k]} of {found.Bytes[k]:N0} bytes at cluster {found.Cluster[k]} ({found.Proof[k]}), where a {put[k].Type} of {put[k].Bytes.Length:N0} bytes lies at {put[k].Cluster}");
                }
                // what each found file says of itself was noted while searching, and goes with it wherever the files are put
                // in order at the end (some are found the second time round): read again on its own, it says the same
                var unlike = new List<int>();
                for (int k = 0; k < found.Count; k++)
                {
                    string t;
                    long m;
                    using (var again = found.Open(k)) FoundMeta.Of(again, found.Type[k], out t, out m);
                    if (t != found.Title[k] || m != found.Made[k]) unlike.Add(k);
                }
                check(unlike.Count == 0 && Enumerable.Range(0, found.Count).Any(k => found.Pieces[k] > 1),
                      "free space: what each file found says of itself goes with it when the files are put in the order they lie (some are found the second time round)" +
                      (unlike.Count == 0 ? "" : " - not so for " + string.Join(", ", unlike.Select(k => found.NameOf(k)))));
                check(found.Count == put.Count && wrong.Count == 0 && scan.Files.Count == 1 && !found.Stopped,
                      $"free space: the {put.Count} files that lie in it without a record are found, each with its kind, its exact length and its bytes - pictures, an archive, a document with another file right behind it, " +
                      "sound, film; one of them split around clusters that another file uses. A picture cut short, a picture with one byte changed and a file the index still names are not among them" +
                      (found.Count == put.Count ? "" : $" - {found.Count} found: {string.Join(", ", Enumerable.Range(0, found.Count).Select(k => found.Type[k] + "@" + found.Cluster[k]))}") + (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong)));

                int photo = Enumerable.Range(0, found.Count).FirstOrDefault(k => found.Type[k] == "jpg");
                var back = found.Count > 1 ? Recovery.RestoreFound(found, photo, "X:", cs, dir) : null;
                var refused = found.Count > 1 ? Recovery.RestoreFound(found, photo, Path.GetPathRoot(Path.GetFullPath(dir)).TrimEnd('\\'), cs, dir) : null;
                check(back != null && back.Proof == Proof.Structure && back.Path == Path.Combine(dir, Recovery.FoundFolder, found.NameOf(photo)) && SameFile(back.Path, put[photo].Bytes) &&
                      found.NameOf(photo) == "Found 0002.jpg" && refused.Path == null && refused.Proof == Proof.NotRead && Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == 1,
                      $"free space: a file found there is restored byte for byte into \"{Recovery.FoundFolder}\", under a name of its own (\"Found 0002.jpg\": the one it had is gone with its record) - and not onto the drive it was found on");

                // what a found file says of itself names it, and dates it
                CancelRestore(Path.Combine(dir, "cancelled"), (folder, stop) => Recovery.RestoreFound(found, photo, "X:", cs, folder, stop), check);
                long takenAt = new DateTime(2023, 7, 15, 18, 2, 11, DateTimeKind.Local).ToFileTimeUtc();
                int photoDated = Enumerable.Range(0, found.Count).FirstOrDefault(k => found.Type[k] == "jpg" && found.Made[k] != 0);
                string datedName = found.FileName(photoDated);
                var datedBack = found.Made[photoDated] == takenAt ? Recovery.RestoreFound(found, photoDated, "X:", cs, Path.Combine(dir, "named")) : null;
                check(datedBack?.Path != null && datedName == $"Found {photoDated + 1:0000} - 2023-07-15 18.02.11 Google Pixel 7.jpg" && Path.GetFileName(datedBack.Path) == datedName &&
                      SameFile(datedBack.Path, dated) && File.GetLastWriteTimeUtc(datedBack.Path).ToFileTimeUtc() == takenAt &&
                      Enumerable.Range(0, found.Count).Count(k => found.Made[k] != 0) == 1 && found.FileName(photo) == found.NameOf(photo),
                      $"free space: a photo found there goes by when it was taken and with what - its camera's notes (EXIF) say so: \"{datedName}\" - and is restored dated that day; a file that says nothing keeps its plain name");

                // The free space may end where a file does: with every cluster behind the file another file's, it is found
                // all the same - looking past its end for "more of it" finds nothing, and that is no fault of the file's.
                var lastOnes = new List<string>();
                foreach (var one in put.GroupBy(x => x.Type).Select(g => g.First()))
                {
                    var small = new NtfsLab(512);
                    for (int r = 0; r < 16; r++) small.End(small.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
                    int n = (one.Bytes.Length + cs - 1) / cs;
                    if (40 + n > 512) continue;
                    Array.Copy(one.Bytes, 0, small.Volume, 40 * cs, one.Bytes.Length);
                    small.Use(40 + n, 512 - 40 - n);
                    small.Use(32, 8);
                    using (var only = NtfsMftScanner.FindDeletedInImage(small.Image(), small.ClustersInUse, 0))
                    {
                        var got = DeletedSearch.From(only).SearchFreeSpace(System.Threading.CancellationToken.None);
                        if (got.Count != 1 || got.Bytes[0] != one.Bytes.Length || got.Type[0] != one.Type) lastOnes.Add($"{one.Type}: {(got.Count == 0 ? "not found" : got.Bytes[0].ToString("N0") + " bytes, not " + one.Bytes.Length.ToString("N0"))}");
                    }
                }
                check(lastOnes.Count == 0, "free space: a file that is the last thing in the free space - every cluster behind it another file's - is found with its exact length too, whatever its kind" +
                                           (lastOnes.Count == 0 ? "" : " - " + string.Join("; ", lastOnes)));

                // stopped after a megabyte: what was found until then is kept, and it is said that it stopped
                var part = search.SearchFreeSpace(System.Threading.CancellationToken.None, null, 1 << 20);
                var partAlone = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, search.Read, search.Files, System.Threading.CancellationToken.None, null, 1 << 20, null, search.Bridge);
                check(SearchSaid(partAlone) == SearchSaid(part) && part.Surface > 0 && part.Surface < search.EndCluster,
                      "free space: stopped after so many bytes, the search has got as far along the drive, and found as much, with several stretches asked for at once as reading one after another");

                // The beginnings of files are followed up on several threads, and what they come to is taken in in the order
                // they lie on the drive: one checker or eight, the same is found and counted - stopped part of the way too.
                var oneChecker = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, search.Read, search.Files, System.Threading.CancellationToken.None,
                                                  null, long.MaxValue, null, search.Bridge, null, 1);
                var eight = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, search.Read, search.Files, System.Threading.CancellationToken.None,
                                             null, long.MaxValue, null, search.Bridge, null, 8);
                var partOne = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, search.Read, search.Files, System.Threading.CancellationToken.None,
                                               null, 1 << 20, null, search.Bridge, null, 1);
                var partEight = FreeSpace.Search(search.ClusterSize, search.FirstCluster, search.EndCluster, search.InUse, search.Read, search.Files, System.Threading.CancellationToken.None,
                                                 null, 1 << 20, null, search.Bridge, null, 8);
                check(oneChecker.Checkers == 1 && eight.Checkers == 8 && found.Checkers >= 1 && SearchSaid(oneChecker) == SearchSaid(found) && SearchSaid(eight) == SearchSaid(found) &&
                      SearchSaid(partOne) == SearchSaid(partEight) && partEight.Stopped,
                      $"free space: the beginnings of files followed up on one thread or on eight, what is found and counted is the same - also when the search stops part of the way ({found.Checkers} by default here)");
                var stop = new System.Threading.CancellationTokenSource();
                int calls = 0;
                var halted = search.SearchFreeSpace(stop.Token, (done, of, n) => { if (++calls == 2) stop.Cancel(); });
                check(part.Stopped && part.Count > 0 && part.Count < put.Count && halted.Stopped && halted.Count < put.Count,
                      $"free space: a search that is stopped - after so many bytes, or by hand - keeps what it found until then ({part.Count} and {halted.Count} of {put.Count}) and says that it did not finish");

                // What the check on a real drive (--verify-undelete --free-space) holds the search to: of the files it
                // writes there, those of a kind that says how long it is must be found when they lie in free space whole.
                var writes = new[]
                {
                    new { Name = "picture.png", Bytes = SampleFiles.Picture(System.Drawing.Imaging.ImageFormat.Png, 3), Finds = true },
                    new { Name = "photo.jpg", Bytes = SampleFiles.Picture(System.Drawing.Imaging.ImageFormat.Jpeg, 4, 800, 600), Finds = true },
                    new { Name = "archive.zip", Bytes = SampleFiles.Zip(5), Finds = true },
                    new { Name = "document.pdf", Bytes = SampleFiles.Pdf(6), Finds = true },
                    new { Name = "film.mp4", Bytes = SampleFiles.Mp4(7, 2_000_000), Finds = true },
                    new { Name = "song.mp3", Bytes = SampleFiles.Mp3(11), Finds = true },
                    new { Name = "album.flac", Bytes = SampleFiles.Flac(12), Finds = true },
                    new { Name = "podcast.ogg", Bytes = SampleFiles.Ogg(13), Finds = true },
                    new { Name = "series.mkv", Bytes = SampleFiles.Mkv(14, 20), Finds = true },
                    new { Name = "backup.gz", Bytes = SampleFiles.Gzip(17), Finds = true },
                    new { Name = "clip.wmv", Bytes = SampleFiles.Asf(15), Finds = true },
                    new { Name = "scan.tif", Bytes = SampleFiles.Picture(System.Drawing.Imaging.ImageFormat.Tiff, 16, 400, 300), Finds = true },
                    new { Name = "note.txt", Bytes = SampleFiles.Text(2, 6000), Finds = false },
                    new { Name = "data.bin", Bytes = SampleFiles.Random(8, 3_000_000), Finds = false },
                    new { Name = "letters.ttf", Bytes = SampleFiles.Font(18), Finds = false },
                };
                var otherwise = writes.Where(w => UndeleteCheck.Findable(w.Bytes, 4096) != w.Finds).Select(w => w.Name).ToList();
                check(otherwise.Count == 0, "free space: of the files the check on a real drive writes, the search finds each of the twelve kinds that say how long they are when it lies there whole and in one piece - " +
                                            "pictures, an archive, a document, films, music - and does not look for text, plain data or a font" +
                                            (otherwise.Count == 0 ? "" : " - otherwise: " + string.Join(", ", otherwise)));
            }

            // That check knows where its files lay, and accounts for each that did not come back by its record.  Its
            // accounting is tried here, on a made-up drive that holds one file of each case.
            var drive = new NtfsLab(2048);
            for (int r = 0; r < 16; r++) drive.End(drive.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
            UndeleteCheck.Made At(string name, byte[] original, int cluster, byte[] onDrive, bool lies = true)
            {
                if (onDrive != null) Array.Copy(onDrive, 0, drive.Volume, cluster * cs, onDrive.Length);
                return new UndeleteCheck.Made
                {
                    Name = name, Length = original.Length, Hash = UndeleteCheck.Hash(original), Bytes = original,
                    Lcn = lies ? new long[] { cluster } : null, Clusters = lies ? new long[] { (original.Length + cs - 1) / cs } : null,
                };
            }
            var picture = SampleFiles.Picture(ImageFormat.Png, 131);
            var sound = SampleFiles.Wav(132);
            var half = (byte[])sound.Clone();
            SampleFiles.Random(133, half.Length / 2).CopyTo(half, half.Length - half.Length / 2);
            var lost = new List<UndeleteCheck.Made>
            {
                At("picture.png", picture, 100, picture),                                                    // still there, and of a kind the search finds
                At("note.txt", SampleFiles.Text(134, 6000), 200, SampleFiles.Text(134, 6000)),               // still there, of a kind it does not look for
                At("erased.png", SampleFiles.Picture(ImageFormat.Png, 135), 300, null),                      // zeros where it lay
                At("taken.png", SampleFiles.Picture(ImageFormat.Png, 136), 400, null),                       // its clusters are another file's
                At("tiny.txt", SampleFiles.Text(137, 300), 0, null, lies: false),                            // it lay in its record
                At("over.zip", SampleFiles.Zip(138), 500, SampleFiles.Random(139, 20_000)),                  // written over, by a file that is deleted too
                At("listed.jpg", SampleFiles.Picture(ImageFormat.Jpeg, 140, 200, 150), 600, SampleFiles.Picture(ImageFormat.Jpeg, 140, 200, 150)),   // still there: found, whether or not a record still names it
                At("sound.wav", sound, 700, half),                                                           // its second half written over: what lies there adds up, and is not the sound
                At("replaced.png", SampleFiles.Picture(ImageFormat.Png, 141), 900, SampleFiles.Picture(ImageFormat.Png, 142)),  // a whole picture lies there, and it is another one: written there since
                At("claimed.bin", SampleFiles.Picture(ImageFormat.Png, 143).Take(5000).ToArray(), 1000, SampleFiles.Picture(ImageFormat.Png, 143)),   // its bytes lie there, and the search lists more than it: what a fault of the search would look like
            };
            drive.Blank(300, (int)lost[2].Clusters[0]);        // (a made-up drive holds something in every cluster unless it is blanked)
            drive.Use(400, (int)lost[3].Clusters[0]);
            string checkTo = Path.Combine(dir, "check");
            using (var scan = NtfsMftScanner.FindDeletedInImage(drive.Image(), drive.ClustersInUse, 0))
            {
                var said = new StringBuilder();
                var lay = UndeleteCheck.InFreeSpace(said, DeletedSearch.From(scan), lost, checkTo);
                string text = said.ToString();
                string Line(string name) => text.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith(name)) ?? "";
                string restored = Path.Combine(checkTo, Recovery.FoundFolder, "Found 0001.png");
                bool counts = lay.Found == 2 && lay.StillThere == 1 && lay.NotSame == 1 && lay.NotKnown == 0 && lay.Wrong == 1;
                bool lines = Line("picture.png").Contains("THE SAME BYTES") && Line("note.txt").Contains("not of a kind the search knows") && Line("erased.png").Contains("nothing but zeros") &&
                             Line("taken.png").Contains("another file's now") && Line("tiny.txt").Contains("lay in its record") && Line("over.zip").Contains("no longer all there") &&
                             Line("listed.jpg").Contains("THE SAME BYTES") && Line("sound.wav").Contains("not the file as it was") && Line("replaced.png").Contains("another file lies there now") && Line("claimed.bin").Contains("WHICH IT IS NOT");
                check(counts && lines && File.Exists(restored) && SameFile(restored, picture),
                      "free space: the check on a real drive accounts for every file that did not come back by its record - found where it lay, the same bytes, and written out; still there, but of a kind the search " +
                      "does not look for; erased; another file's; so small that it lay in its record; written over. A sound whose second half is other data is found, and said not to be the file as " +
                      "it was; a whole picture that is not the one that lay there is another file, written there since; a file whose own bytes lie there while the search lists something else counts as a wrong answer" +
                      (counts ? "" : $" - {lay.Found} found, {lay.StillThere} still there, {lay.NotSame} not the same, {lay.NotKnown} not known, {lay.Wrong} wrong") + (lines ? "" : " - said:\n" + text));
            }
        }

        /// <summary>
        /// Files that lie in free space in pieces, around other deleted files.  The first time round such a file
        /// does not come out whole; the second time, the files found meanwhile - and those the index still names -
        /// are passed over, and it does.
        /// </summary>
        static void AroundDeletedFiles(Action<bool, string> check)
        {
            const int cs = NtfsLab.Cluster;
            var lab = new NtfsLab(4096);
            ulong root = NtfsLab.Ref(5, 5);
            for (int r = 0; r < 16; r++) lab.End(lab.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
            int Clusters(byte[] b) => (b.Length + cs - 1) / cs;
            // the whole file at a cluster; or its first clusters there, and (Rest) what follows them somewhere else
            int Put(int at, byte[] bytes, int head = int.MaxValue)
            {
                int n = Math.Min(head, Clusters(bytes));
                Array.Copy(bytes, 0, lab.Volume, at * cs, Math.Min(bytes.Length, n * cs));
                return at + n;
            }
            int Rest(int at, byte[] bytes, int head)
            {
                Array.Copy(bytes, head * cs, lab.Volume, at * cs, bytes.Length - head * cs);
                return at + Clusters(bytes) - head;
            }
            var expect = new List<(int Cluster, string Type, byte[] Bytes, int Pieces)>();

            // a picture in two pieces around another picture
            var pngA = SampleFiles.Picture(ImageFormat.Png, 201);
            var jpgB = WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 202, 400, 300), "SONY", "ILCE-7M3", "2018:08:09 10:11:12");   // (a photo with its camera's notes: found the first time, it moves when pngA is put in front of it)
            int at = Put(100, pngA, 3);
            expect.Add((100, "png", pngA, 2));
            expect.Add((at, "jpg", jpgB, 1));
            Rest(Put(at, jpgB), pngA, 3);

            // ... around a deleted file the index still names (of a kind the search does not look for)
            var pngC = SampleFiles.Picture(ImageFormat.Png, 203);
            var known = SampleFiles.Random(204, 5 * cs - 700);
            at = Put(300, pngC, 2);
            expect.Add((300, "png", pngC, 2));
            lab.File(18, 2, false, root, "still named.bin", at, 5, known.Length);
            Rest(Put(at, known), pngC, 2);

            // ... and an archive around a picture that itself lies around a picture: one comes out only after the other
            var zipD = SampleFiles.Zip(205, 3, 9000);
            var pngE = SampleFiles.Picture(ImageFormat.Png, 206);
            var jpgF = SampleFiles.Jpeg(207, 320, 240, restart: 5);
            at = Put(600, zipD, 2);
            expect.Add((600, "zip", zipD, 2));
            expect.Add((at, "png", pngE, 2));
            at = Put(at, pngE, 3);
            expect.Add((at, "jpg", jpgF, 1));
            at = Rest(Put(at, jpgF), pngE, 3);
            Rest(at, zipD, 2);

            // sound that says its length in front and nothing behind: listed the first time whatever lies in its
            // middle - and read again around the picture that was found inside it
            var wavG = SampleFiles.Wav(208);
            var pngH = SampleFiles.Picture(ImageFormat.Png, 209);
            at = Put(1000, wavG, 4);
            expect.Add((1000, "wav", wavG, 2));
            expect.Add((at, "png", pngH, 1));
            Rest(Put(at, pngH), wavG, 4);

            // ... but not around what the index says of a file deleted long ago: such sound cannot tell, and stays as it lies
            var wavI = SampleFiles.Wav(210);
            Put(1400, wavI);
            expect.Add((1400, "wav", wavI, 1));
            lab.File(19, 2, false, root, "long ago.bin", 1403, 3, 3 * cs - 50);

            // a picture cut short, with a whole file behind it: passing that file over makes no picture of it
            var pngJ = SampleFiles.Picture(ImageFormat.Png, 211);
            var gifK = SampleFiles.Picture(ImageFormat.Gif, 212);
            at = Put(1800, pngJ, 3);
            expect.Add((at, "gif", gifK, 1));
            Put(at, gifK);

            // a picture in two pieces around data that is no file any more: not found
            var pngL = SampleFiles.Picture(ImageFormat.Png, 213);
            Rest(Put(2200, pngL, 3) + 4, pngL, 3);

            // Kinds that are a chain of small parts, with the next file right behind the first piece.  Sound whose
            // frames stop there is not over (nothing ends in the middle of a sector with other data behind it): it
            // goes on behind the other sound.  FLAC counts its samples in front, and has too few.  A GIF's picture
            // does not unpack with another picture's beginning in it.  A document has no end before the next
            // document begins.
            var mp3M = SampleFiles.Mp3(214, 400);
            var mp3N = SampleFiles.Mp3(215);
            at = Put(2400, mp3M, 3);
            expect.Add((2400, "mp3", mp3M, 2));
            expect.Add((at, "mp3", mp3N, 1));
            Rest(Put(at, mp3N), mp3M, 3);

            var flacO = SampleFiles.Flac(216);
            var pngP = SampleFiles.Picture(ImageFormat.Png, 217, 120, 90);
            at = Put(2600, flacO, 3);
            expect.Add((2600, "flac", flacO, 2));
            expect.Add((at, "png", pngP, 1));
            Rest(Put(at, pngP), flacO, 3);

            var gifQ = SampleFiles.Picture(ImageFormat.Gif, 218, 400, 300);
            var gifR = SampleFiles.Picture(ImageFormat.Gif, 219);
            at = Put(2800, gifQ, 3);
            expect.Add((2800, "gif", gifQ, 2));
            expect.Add((at, "gif", gifR, 1));
            Rest(Put(at, gifR), gifQ, 3);

            // (this one has its index in front, as documents made for the web have: begin and end alone would pass with anything in between)
            var pdfS = Encoding.ASCII.GetBytes("%PDF-1.4\nxref\n0 1\n0000000000 65535 f \n" + string.Concat(Enumerable.Range(0, 1500).Select(i => $"{i + 1} 0 obj\n<< /Sample {i * 7919 % 9973} >>\nendobj\n")) + "startxref\n9\n%%EOF\n");
            var pdfT = SampleFiles.Pdf(221);
            at = Put(3000, pdfS, 3);
            expect.Add((3000, "pdf", pdfS, 2));
            expect.Add((at, "pdf", pdfT, 1));
            Rest(Put(at, pdfT), pdfS, 3);

            // a picture as WebP says its length in front and nothing behind, like the sound above: read again around the picture found in it
            var vp8 = SampleFiles.Random(222, 40_000);
            var webpU = Encoding.ASCII.GetBytes("RIFF").Concat(BitConverter.GetBytes(4 + 8 + vp8.Length)).Concat(Encoding.ASCII.GetBytes("WEBPVP8 ")).Concat(BitConverter.GetBytes(vp8.Length)).Concat(vp8).ToArray();
            var pngV = SampleFiles.Picture(ImageFormat.Png, 223, 120, 90);
            at = Put(3300, webpU, 3);
            expect.Add((3300, "webp", webpU, 2));
            expect.Add((at, "png", pngV, 1));
            Rest(Put(at, pngV), webpU, 3);

            // A picture as phones keep it (HEIC): boxes, the middle one a list that says where the picture's parts
            // lie - here longer than the first piece.  The boxes that are there add up, but the list names parts
            // beyond them: not all of it is there.  The second time round it is.
            byte[] Heic(int seed)
            {
                var ms = new MemoryStream();
                void B32(long v) { for (int k = 3; k >= 0; k--) ms.WriteByte((byte)(v >> (8 * k))); }
                void Name(string n) => ms.Write(Encoding.ASCII.GetBytes(n), 0, 4);
                var picture = SampleFiles.Random(seed, 40_000);
                const int free = 14_000, list = 30, meta = 12 + list + free;
                B32(24); Name("ftyp"); Name("heic"); B32(0); Name("mif1"); Name("heic");
                B32(meta); Name("meta"); B32(0);
                B32(list); Name("iloc"); B32(0); ms.WriteByte(0x44); ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(1);
                ms.WriteByte(0); ms.WriteByte(1); ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(1); B32(24 + meta + 8); B32(picture.Length);
                B32(free); Name("free"); ms.Write(new byte[free - 8], 0, free - 8);
                B32(8 + picture.Length); Name("mdat"); ms.Write(picture, 0, picture.Length);
                return ms.ToArray();
            }
            var heicX = Heic(226);
            var pngY = SampleFiles.Picture(ImageFormat.Png, 227, 120, 90);
            at = Put(3400, heicX, 3);
            expect.Add((3400, "heic", heicX, 2));
            expect.Add((at, "png", pngY, 1));
            Rest(Put(at, pngY), heicX, 3);

            // A JPEG stored in several passes is not unpacked here, only held against its marks.  Behind its first
            // piece, the last piece of any other such picture would bring it to an end mark: that is no proof, and
            // it is not put together.  (The pictures: ones of one pass, marked as of several.)
            byte[] InPasses(int seed)
            {
                var j = SampleFiles.Jpeg(seed, 400, 300);
                for (int i = 0; i + 1 < j.Length; i++)
                    if (j[i] == 0xFF && j[i + 1] == 0xC0) { j[i + 1] = 0xC2; break; }
                return j;
            }
            var passesA = InPasses(228);
            var passesB = InPasses(229);
            var pngZ = SampleFiles.Picture(ImageFormat.Png, 230, 120, 90);
            at = Put(3700, passesA, 3);
            expect.Add((at, "png", pngZ, 1));
            Rest(Put(at, pngZ), passesB, 3);

            // the middle of a longer piece of sound, where a frame happens to begin with a cluster: no file's beginning
            var mp3Long = SampleFiles.Mp3(231, 400);
            int boundary = 0;
            var six = new byte[6];
            // (a tag stands in front of its frames)
            for (int p = mp3Long[0] == 'I' ? 10 + (mp3Long[6] << 21 | mp3Long[7] << 14 | mp3Long[8] << 7 | mp3Long[9]) : 0; p + 6 < mp3Long.Length && boundary == 0;)
            {
                Array.Copy(mp3Long, p, six, 0, 6);
                int size = FileChecks.MpegFrame(six, out _);
                if (size <= 0) break;
                if (p >= 3 * cs) boundary = p;
                p += size;
            }
            if (boundary > 0) Array.Copy(mp3Long, boundary - 2 * cs, lab.Volume, 3800 * cs, mp3Long.Length - (boundary - 2 * cs));
            // ... but where the cluster before is another file's, it is not looked at: what begins behind it with a frame is a file's beginning
            var mp3Behind = mp3Long.Skip(boundary).ToArray();
            if (boundary > 0)
            {
                Array.Copy(mp3Long, boundary - cs, lab.Volume, 3950 * cs, cs);
                lab.Use(3950);
                Put(3951, mp3Behind);
                expect.Add((3951, "mp3", mp3Behind, 1));
            }

            // ... and of a HEIC of which only the first piece is there, nothing is listed: the boxes in it add up, but its list names parts beyond them
            Put(3900, Heic(232), 3);

            // A film with its index in front says its length in front too, and the first time round nothing behind
            // its bulk would bear that out.  But its index says where every picture of it lies: with another file's
            // data in its middle they do not lie there.  So it is not listed as it lies, and the second time round
            // it comes out whole.
            var filmV = FileKindFixtures.Mp4WithTables(233, out _, out _, toTheEnd: true, pictures: true);
            var pngW = SampleFiles.Picture(ImageFormat.Png, 234, 120, 90);
            at = Put(4000, filmV, 3);
            expect.Add((4000, "mp4", filmV, 2));
            expect.Add((at, "png", pngW, 1));
            Rest(Put(at, pngW), filmV, 3);

            // a document whose end mark has one sign, as a few programs write it
            var pdfW = SampleFiles.Pdf(224);
            int mark = Enumerable.Range(0, pdfW.Length - 5).Last(i => pdfW[i] == '%' && pdfW[i + 1] == '%' && pdfW[i + 2] == 'E' && pdfW[i + 3] == 'O' && pdfW[i + 4] == 'F');
            pdfW = pdfW.Take(mark).Concat(pdfW.Skip(mark + 1)).ToArray();
            Put(3500, pdfW);
            expect.Insert(expect.FindIndex(e => e.Cluster > 3500), (3500, "pdf", pdfW, 1));

            using (var scan = NtfsMftScanner.FindDeletedInImage(lab.Image(), lab.ClustersInUse, 0))
            {
                var found = DeletedSearch.From(scan).SearchFreeSpace(System.Threading.CancellationToken.None);
                var alone = DeletedSearch.From(scan);
                var oneByOne = FreeSpace.Search(alone.ClusterSize, alone.FirstCluster, alone.EndCluster, alone.InUse, alone.Read, alone.Files, System.Threading.CancellationToken.None, null, long.MaxValue, null, alone.Bridge);
                check(found.AtOnce == DeletedSearch.ReadsAtOnce && oneByOne.AtOnce == 0 && SearchSaid(oneByOne) == SearchSaid(found),
                      "free space: files in pieces are put together the same, piece for piece, whether the stretches of the drive are asked for several at once or read one after another");
                byte[] Bytes(int k)
                {
                    using (var stream = found.Open(k))
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
                var wrong = new List<string>();
                for (int k = 0; k < Math.Min(found.Count, expect.Count); k++)
                    if (found.Cluster[k] != expect[k].Cluster || found.Type[k] != expect[k].Type || found.Bytes[k] != expect[k].Bytes.Length || found.Pieces[k] != expect[k].Pieces || !Bytes(k).SequenceEqual(expect[k].Bytes))
                        wrong.Add($"{k + 1}: a {found.Type[k]} of {found.Bytes[k]:N0} bytes at cluster {found.Cluster[k]} in {found.Pieces[k]} piece(s), where a {expect[k].Type} of {expect[k].Bytes.Length:N0} bytes lies at {expect[k].Cluster} in {expect[k].Pieces}");
                bool said = found.Count > 0 && found.What[0].Contains("it lay in 2 pieces") && found.NameOf(0) == "Found 0001.png" && boundary > 0;
                // what a file says of itself goes with it when the files are put in the order they lie: the photo found the
                // first time round is the second file once the picture around it was put together
                var unlike = new List<string>();
                for (int k = 0; k < found.Count; k++)
                {
                    string t;
                    long m;
                    using (var again = found.Open(k)) FoundMeta.Of(again, found.Type[k], out t, out m);
                    if (t != found.Title[k] || m != found.Made[k]) unlike.Add(found.NameOf(k));
                }
                check(unlike.Count == 0 && found.Count > 1 && found.FileName(1) == "Found 0002 - 2018-08-09 10.11.12 SONY ILCE-7M3.jpg",
                      $"free space: what each file found says of itself goes with it when the files are put in the order they lie - the photo found the first time round is \"{(found.Count > 1 ? found.FileName(1) : "")}\" " +
                      "once the picture around it, put together the second time round, comes in front of it" + (unlike.Count == 0 ? "" : " - not so for " + string.Join(", ", unlike)));
                check(found.Count == expect.Count && wrong.Count == 0 && said,
                      $"free space: files that lie in pieces around other deleted files are put together the second time round, byte for byte - a picture around a picture that was found, a picture around a file the index still " +
                      "names, an archive around a picture that itself lies around a picture - and are listed in the order they lie on the drive, each with the pieces it lay in. Sound that says its length in front and " +
                      "nothing behind is read again around the picture found inside it, but not around what the index says of a file deleted long ago. A picture cut short does not become one by passing the next file " +
                      "over; a picture in pieces around data that is no file is not found. Sound, a GIF and a document with the next file right behind their first piece do not end there, and are put together " +
                      "around it; so are a WebP and a HEIC picture. A JPEG of several passes is not put together with the end of another, and the middle of a song is not taken for a song" +
                      (found.Count == expect.Count ? "" : $" - {found.Count} found: {string.Join(", ", Enumerable.Range(0, found.Count).Select(k => found.Type[k] + "@" + found.Cluster[k]))}") + (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong)));

                // What the checks themselves say of such files: a GIF with other data in its picture does not unpack, and
                // a FLAC that stops at the end of a frame, before its sound is over, is cut short - whatever its check sums say.
                var spoilt = (byte[])gifQ.Clone();
                SampleFiles.Random(225, 600).CopyTo(spoilt, spoilt.Length / 2);
                int frame = 0, cut = 0;
                for (int i = 42; i + 4 < flacO.Length && frame <= 100; i++)
                    if (flacO[i] == 0xFF && flacO[i + 1] == 0xF8 && flacO[i + 2] == 0x69 && flacO[i + 3] == 0x08 && frame++ == 100) cut = i;
                // (four dots, packed by hand: a code for something that was not made yet stands behind them - and the same picture without it)
                byte[] Tiny(byte last) => new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 2, 0, 2, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255, 0x2C, 0, 0, 0, 0, 2, 0, 2, 0, 0, 2, 3, 0x04, 0x00, last, 0, 0x3B };
                var tinySaid = FileChecks.Check("a.gif", new MemoryStream(Tiny(0x5B)), out string tinyWhy);
                bool tiny = tinySaid == FileChecks.Result.Broken && tinyWhy.Contains("does not unpack") && FileChecks.Check("a.gif", new MemoryStream(Tiny(0x05)), out _) == FileChecks.Result.Structure;
                // a JPEG whose table names three codes one bit long - damage does this: a verdict, where it was an error
                // that ended the search of a whole drive
                var manyCodes = new byte[26];
                new byte[] { 0xFF, 0xD8, 0xFF, 0xC4, 0x00, 0x16, 0x00, 0x03 }.CopyTo(manyCodes, 0);
                manyCodes[23] = 1; manyCodes[24] = 2; manyCodes[25] = 3;
                try { tiny &= FileChecks.Check("a.jpg", new MemoryStream(manyCodes), out _) == FileChecks.Result.Broken; }
                catch (IndexOutOfRangeException) { tiny = false; }
                // a film whose pictures do not lie where its index says: two clusters of something else in its middle
                var filmOk = FileKindFixtures.Mp4WithTables(235, out _, out _, pictures: true);
                var filmOff = (byte[])filmOk.Clone();
                SampleFiles.Random(236, 8192).CopyTo(filmOff, 20_000);
                var filmSaid = FileChecks.Check("a.mp4", new MemoryStream(filmOff), out string filmWhy);
                // (and one with four pictures of differing sizes to a chunk: each lies behind the one before it)
                bool films = FileChecks.Check("a.mp4", new MemoryStream(FileKindFixtures.Mp4WithTables(237, out _, out _, pictures: true, perChunk: 4)), out string four) == FileChecks.Result.Structure &&
                             four.Contains("the 40 pictures looked at lie where it says") &&
                             FileChecks.Check("a.mp4", new MemoryStream(filmOk), out string filmFine) == FileChecks.Result.Structure && filmFine.Contains("pictures looked at lie where it says") &&
                             filmSaid == FileChecks.Result.Broken && filmWhy.Contains("do not lie where its index says");
                // the check sum of PNG and ZIP, taken eight bytes at a step, is the sum taken a byte at a time - whatever the length and wherever it begins
                var summed = SampleFiles.Random(238, 70_000);
                uint Slow(int from, int n)
                {
                    uint c = 0xFFFFFFFF;
                    for (int i = from; i < from + n; i++)
                    {
                        c ^= summed[i];
                        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    }
                    return c;
                }
                bool sums = Enumerable.Range(0, 40).All(n => Enumerable.Range(0, 9).All(from => FileChecks.Crc(0xFFFFFFFF, summed, from, n) == Slow(from, n))) &&
                            FileChecks.Crc(0xFFFFFFFF, summed, 3, 69_990) == Slow(3, 69_990) &&
                            FileChecks.Crc(FileChecks.Crc(0xFFFFFFFF, summed, 0, 1001), summed, 1001, 2002) == Slow(0, 3003);
                var gifSaid = FileChecks.Check("a.gif", new MemoryStream(spoilt), out string gifWhy);
                var flacSaid = FileChecks.Check("a.flac", new MemoryStream(flacO.Take(cut).ToArray()), out string flacWhy);
                check(sums && films && tiny && gifSaid == FileChecks.Result.Broken && (gifWhy.Contains("does not unpack") || gifWhy.Contains("cut short")) && cut > 0 && flacSaid == FileChecks.Result.Broken && flacWhy.Contains("cut short") &&
                      FileChecks.Check("a.gif", new MemoryStream(gifQ), out _) == FileChecks.Result.Structure && FileChecks.Check("a.flac", new MemoryStream(flacO), out _) == FileChecks.Result.EveryByte,
                      $"the checks: a GIF is unpacked as a viewer unpacks it, and other data in its picture is noticed (a code that cannot stand there, or the picture over before it has its dots); a FLAC that ends with a whole frame but has fewer than it says in front is cut short; a film's pictures are looked up by its index, and something else in their place is noticed; the check sum taken eight bytes at a step is the same sum " +
                      $"({gifSaid}: {gifWhy}; {tinySaid}: {tinyWhy}; {flacSaid}: {flacWhy}; {filmSaid}: {filmWhy})");

                // A found file is read from the clusters it was found in - also when the clusters around it are another file's by then.
                int around = Enumerable.Range(0, found.Count).FirstOrDefault(k => found.Cluster[k] == 600);
                var before = found.Count > around ? Bytes(around) : new byte[0];
                lab.Use(98, 2);
                lab.Use(601, 1);        // (one of its own clusters, and two in front of it, are counted as in use now)
                var after = found.Count > around ? Bytes(around) : new byte[1];
                check(before.SequenceEqual(zipD) && after.SequenceEqual(zipD),
                      "free space: a file that was put together from pieces is read again from those very pieces when it is restored, whatever has become of the clusters around it meanwhile");
            }

            // Free space that lies in small holes between files: the drive is read in long stretches all the same -
            // the clusters in use between the holes are read along, and never looked at.  Here every eighth cluster
            // is another file's, one of them a whole picture's beginning; a picture lies in the free ones around them.
            var holed = new NtfsLab(512);
            for (int r = 0; r < 16; r++) holed.End(holed.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
            var around8 = SampleFiles.Picture(ImageFormat.Png, 240);
            var theirs = SampleFiles.Picture(ImageFormat.Png, 241, 16, 12);        // (small enough to lie in that one cluster whole)
            int laid = 0, piecesLaid = 0;
            for (int c = 64; c < 448; c++)
            {
                if (c % 8 == 0)
                {
                    holed.Use(c);
                    if (c == 200) Array.Copy(theirs, 0, holed.Volume, c * cs, Math.Min(theirs.Length, cs));      // (a file that is still there lies here, behind the picture in the holes)
                    continue;
                }
                if (laid >= around8.Length) continue;
                if (c % 8 == 1 || laid == 0) piecesLaid++;
                Array.Copy(around8, laid, holed.Volume, c * cs, Math.Min(cs, around8.Length - laid));
                laid += cs;
            }
            ClusterRead still;
            using (var scan = NtfsMftScanner.FindDeletedInImage(holed.Image(), holed.ClustersInUse, 0))
            {
                var told = new List<string>();
                var found = DeletedSearch.From(scan).SearchFreeSpace(System.Threading.CancellationToken.None, null, long.MaxValue, (cluster, bytes, type, pieces) => told.Add($"{type}@{cluster}:{bytes}:{pieces}"));
                byte[] read;
                using (var stream = found.Count == 1 ? found.Open(0) : new MemoryStream())
                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    read = ms.ToArray();
                }
                check(found.Count == 1 && found.Cluster[0] == 65 && found.Pieces[0] == piecesLaid && piecesLaid > 2 && read.SequenceEqual(around8) && found.Stretches <= 4 && found.ClustersSpanned > found.ClustersRead &&
                      told.Count == 1 && told[0] == $"png@65:{around8.Length}:{piecesLaid}" && found.PieceBytes(0).Sum() == around8.Length && found.PieceBytes(0).Length == piecesLaid,
                      $"free space: where it lies in small holes between files, the drive is still read in long stretches ({found.Stretches} reads for {piecesLaid + 40} holes) - the picture that lies in the holes is put " +
                      "together byte for byte from its pieces, the picture that begins in a cluster in use is not looked at, and whoever listens is told of the file as it is found, with its pieces" +
                      (found.Count == 1 ? $" ({found.Pieces[0]} pieces, told: {string.Join(", ", told)})" : $" - {found.Count} found"));

                // ... and where one of the clusters in use cannot be read, the free ones around it are read by themselves
                ClusterRead faulty = (c, n, into) => (c > 96 || 96 >= c + n) && scan.Read(c, n, into);
                var past = FreeSpace.Search(cs, 0, scan.TotalClusters, scan.Bits, faulty, null, System.Threading.CancellationToken.None);
                var faultyToo = Enumerable.Range(0, 2).Select(_ => scan.AnotherReader()).Select(lane => (ClusterRead)((c, n, into) => (c > 96 || 96 >= c + n) && lane(c, n, into))).ToArray();
                var pastAhead = FreeSpace.Search(cs, 0, scan.TotalClusters, scan.Bits, faulty, null, System.Threading.CancellationToken.None, null, long.MaxValue, null, 256 << 10, faultyToo);
                check(past.Count == 1 && past.Cluster[0] == 65 && past.Bytes[0] == around8.Length && pastAhead.AtOnce == 2 && SearchSaid(pastAhead) == SearchSaid(past),
                      "free space: a cluster of another file that cannot be read does not cost the free clusters read along with it - each run of them is then read by itself, by the readers ahead as by the search's own" +
                      (past.Count == 1 ? "" : $" - {past.Count} found"));
                still = scan.AnotherReader();
                check(still(65, 1, new byte[cs]), "free space: a further reader of a drive reads it while the drive is open");
            }
            check(!still(65, 1, new byte[cs]), "free space: a further reader of a drive is closed with it, and reads nothing after");

            // A document of more than 64 MB, with parts ("endobj") all through it: the search for its end goes on as long
            // as parts come, and finds it - passing over the bytes between the marks it looks for, never over a mark.
            // The stretches that lie wholly inside it once it is found are not counted as read.  And where following a
            // beginning up runs into an error that is no reading error, the search says so, as it always did.
            var bigDoc = new MemoryStream();
            void Text(string t) { var b = Encoding.ASCII.GetBytes(t); bigDoc.Write(b, 0, b.Length); }
            Text("%PDF-1.4\n");
            var filler = new byte[1 << 20];
            for (int i = 0; i < filler.Length; i++) filler[i] = (byte)('a' + i * 7 % 4);        // (no mark of any kind in it)
            for (int o = 1; o <= 70; o++)
            {
                Text($"{o} 0 obj\n<< /Length {filler.Length} >>\nstream\n");
                bigDoc.Write(filler, 0, filler.Length);
                Text("\nendstream\nendobj\n");
            }
            long xrefAt = bigDoc.Length;
            Text("xref\n0 1\n0000000000 65535 f \ntrailer\n<< /Size 1 >>\nstartxref\n" + xrefAt + "\n%%EOF\n");
            var big = bigDoc.ToArray();
            int bigClusters = (big.Length + cs - 1) / cs;
            var wide = new NtfsLab(64 + bigClusters + 64);
            for (int r = 0; r < 16; r++) wide.End(wide.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r == 5 ? "." : null));
            Array.Copy(big, 0, wide.Volume, 64 * cs, big.Length);
            Array.Clear(wide.Volume, 64 * cs + big.Length, bigClusters * cs - big.Length);
            using (var scan = NtfsMftScanner.FindDeletedInImage(wide.Image(), wide.ClustersInUse, 0))
            {
                var gotBig = FreeSpace.Search(cs, 0, scan.TotalClusters, scan.Bits, scan.Read, null, System.Threading.CancellationToken.None);
                long insideClusters = (big.Length - 2 * DeletedFiles.MaxRead) / cs;
                check(gotBig.Count == 1 && gotBig.Cluster[0] == 64 && gotBig.Bytes[0] == big.Length && gotBig.Type[0] == "pdf" && gotBig.ClustersRead < gotBig.ClustersFree - insideClusters,
                      $"free space: a document of {big.Length / 1048576} MB with parts all through it is found whole, and what lies inside it once found is not read again " +
                      $"({gotBig.Count} found{(gotBig.Count > 0 ? ", " + gotBig.Bytes[0].ToString("N0") + " bytes" : "")}; {gotBig.ClustersRead:N0} of {gotBig.ClustersFree:N0} free clusters read)");
                ClusterRead boom = (c, n, into) => throw new InvalidOperationException("made to fail");
                string said = "nothing";
                try
                {
                    FreeSpace.Search(cs, 0, scan.TotalClusters, scan.Bits, scan.Read, null, System.Threading.CancellationToken.None, null, long.MaxValue, null, 256 << 10, null, 2, new[] { boom });
                }
                catch (InvalidOperationException ex) { said = ex.Message; }
                check(said == "made to fail", $"free space: an error that is no reading error, met while a beginning is followed up on another thread, ends the search as it did on its own ({said})");
            }
        }

        static void CancelRestore(string folder, Action<string, Action<long>> restore, Action<bool, string> check)
        {
            bool cancelled = false;
            try { restore(folder, _ => throw new OperationCanceledException()); }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(),
                  "stopping a restore after writing begins leaves no partial or completed file");
        }

        static void UnreadableNamedFile(string dir, Action<bool, string> check)
        {
            const int cs = 4096;
            var d = new DeletedFiles { Root = "X:", Folders = new List<string> { "X:" }, FolderDeleted = new List<bool> { false } };
            var bytes = SampleFiles.Random(813, 12 * cs);
            const string name = "sample.bin";
            int i = d.Add(42, 0, 0, d.StoreName(name), name.Length, bytes.Length, bytes.Length, 0, 0, 1, 0, DeletedFiles.Clusters);
            d.BeginRuns(i);
            d.AddRun(i, 0, 12);
            d.Class[i] = Verdict.AllFree;
            d.Written[i] = bytes.Length - 73;
            ClusterRead read = (c, n, into) =>
            {
                if ((c < 5 && 2 < c + n) || (c <= 11 && 11 < c + n)) return false;
                Buffer.BlockCopy(bytes, (int)c * cs, into, 0, n * cs);
                return true;
            };
            var seen = Recovery.Examine(d, i, cs, read);
            var got = Recovery.Restore(d, i, cs, read, dir, true, known: seen);
            Array.Clear(bytes, 2 * cs, 3 * cs);
            Array.Clear(bytes, 11 * cs, cs);
            var note = Path.Combine(dir, Recovery.NotCompleteFolder, Recovery.NoteName);
            var ranges = seen.Ranges().ToArray();
            check(seen.Proof == Proof.Partly && seen.Unreadable == 4 && ranges.Length == 2 && ranges.All(r => r.Unavailable) &&
                  ranges[0].Start == 2 * cs && ranges[0].End == 5 * cs && ranges[1].Start == 11 * cs && ranges[1].End == d.Written[i] &&
                  got.Path != null && SameFile(got.Path, bytes) && File.ReadAllText(note).Contains(ranges[1].ToString()),
                  "named-file salvage: three unreadable clusters in the middle and one at the end leave all other original bytes intact. The file map and saved note stop at its last initialized byte");
        }

        static void OverlappingRuns(Action<bool, string> check)
        {
            var d = new DeletedFiles();
            int File(long time, long start, long length)
            {
                int file = d.Add(d.Count, -1, 0, 0, 0, length, length, 0, 0, time, 0, DeletedFiles.Clusters);
                d.BeginRuns(file);
                d.AddRun(file, start, length);
                return file;
            }
            int target = File(10, 100000, 8);
            d.AddRun(target, 120, 4);
            File(20, 0, 1000);
            for (int k = 0; k < 200; k++) File(1, 2 * k, 1);
            int peer = File(10, 100002, 2);
            bool changed = false;
            long Map(long start, byte[] bytes)
            {
                Array.Clear(bytes, 0, bytes.Length);
                long bit = 100000 - start;
                if (changed && bit >= 0 && bit < bytes.Length * 8L) bytes[bit >> 3] |= (byte)(1 << (int)(bit & 7));
                return bytes.Length * 8L;
            }
            d.Classify(Map);
            bool original = d.NotItsOwn(target, Map).SequenceEqual(new long[] { 2, 4, 8, 12 });
            int saved = d.Runs;
            d.AddRun(peer, 100006, 1);
            changed = true;
            bool appended = d.NotItsOwn(target, Map).SequenceEqual(new long[] { 0, 1, 2, 4, 6, 7, 8, 12 });
            d.Runs = saved;
            d.RunCount[peer]--;
            check(original && appended && d.NotItsOwn(target, Map).SequenceEqual(new long[] { 0, 1, 2, 4, 8, 12 }),
                "ownership lookup follows long and tied extents, fresh allocation bits, and tentative runs rolled back");

            changed = false;
            d = new DeletedFiles();
            target = File(1, 0, 100);
            peer = File(2, 200, 8);
            d.Classify(Map);
            d.AddRun(peer, 10, 1);
            check(d.NotItsOwn(target, Map).SequenceEqual(new long[] { 10, 11 }),
                "an added extent can supersede a file that originally had no overlaps");
            d.BeginRuns(peer);
            d.AddRun(peer, 30, 1);
            check(d.NotItsOwn(target, Map).SequenceEqual(new long[] { 30, 31 }),
                "a replacement layout excludes only the peer's current extents");

            d = new DeletedFiles();
            target = File(1, 0, 100);
            for (int k = 0; k < 65; k++) File(0, 1, 200);
            File(2, 10, 1);
            d.Classify(Map);
            check(d.NotItsOwn(target, Map).SequenceEqual(new long[] { 10, 11 }),
                "crowded extents still exclude later-owned bytes when a file is examined");
        }

        static void DamageRanges(Action<bool, string> check)
        {
            const int cs = 4096;
            var blank = new FileChecks.Blanks(cs);
            for (int i = 0; i < 70_000; i++) blank.Add((long)i * cs);
            blank.Add(70_002L * cs);
            var o = new Recovery.Outcome { Blanks = blank, Written = 70_002L * cs + 17, Unavailable = new[] { 2L * cs, 5L * cs } };
            var ranges = o.Ranges().ToArray();
            check(blank.Runs == 2 && blank.In(1, 70_000L * cs - 1) == 69_998 && blank.First(69_999L * cs + 1, 70_000L * cs) == 69_999L * cs &&
                  ranges.Length == 4 && !ranges[0].Unavailable && ranges[0].Start == 0 && ranges[0].End == 2L * cs &&
                  ranges[1].Unavailable && ranges[1].Start == 2L * cs && ranges[1].End == 5L * cs &&
                  !ranges[2].Unavailable && ranges[2].Start == 5L * cs && ranges[2].End == 70_000L * cs &&
                  !ranges[3].Unavailable && ranges[3].Start == 70_002L * cs && ranges[3].End == o.Written,
                  "partial-file map: a 70,000-cluster blank run keeps its exact offsets, unavailable bytes take precedence, and the last range stops at the initialized byte");
            var scattered = new FileChecks.Blanks(cs);
            for (int i = 0; i <= 65_536; i++) scattered.Add(2L * cs * i);
            check(scattered.Runs == 65_536 && scattered.Total == 65_537 && scattered.UnmappedFrom == 2L * cs * 65_536,
                  "partial-file map: the exact first omitted offset is recorded if separate zero ranges exceed the position limit");
        }

        static void UnreadableFreeCluster(Action<bool, string> check)
        {
            const int cs = 4096, clusters = 256, bad = 124;
            var volume = new byte[clusters * cs];
            var first = SampleFiles.Picture(ImageFormat.Png, 501, 325, 325);
            var torn = SampleFiles.Picture(ImageFormat.Png, 502, 120, 120);
            var last = SampleFiles.Picture(ImageFormat.Png, 503, 120, 120);
            first.CopyTo(volume, 4 * cs);
            torn.CopyTo(volume, (bad - 2) * cs);
            last.CopyTo(volume, 160 * cs);
            ClusterRead read = (c, n, into) =>
            {
                if (c <= bad && bad < c + n) return false;
                Buffer.BlockCopy(volume, (int)c * cs, into, 0, n * cs);
                return true;
            };
            ClusterBits bits = (c, into) => Math.Min(into.Length * 8L, clusters - c); // all clusters are free
            foreach (var lanes in new[] { null, new[] { read, read } })
            {
                var f = FreeSpace.Search(cs, 0, clusters, bits, read, null, System.Threading.CancellationToken.None, ahead: lanes);
                bool same = f.Count == 2 && f.Cluster[0] == 4 && f.Cluster[1] == 160;
                for (int k = 0; same && k < f.Count; k++)
                    using (var from = f.Open(k))
                    using (var copy = new MemoryStream())
                    {
                        from.CopyTo(copy);
                        same = copy.ToArray().SequenceEqual(k == 0 ? first : last);
                    }
                check(same && !f.Stopped && f.UnreadableClusters == 1 && first.Length > 256 << 10 && first.Length < (bad - 6) * cs && torn.Length > 2 * cs,
                      $"free space: both intact PNGs around one unreadable free cluster come back byte for byte. The PNG crossing it is excluded ({f.Count} found, {f.AtOnce} readers ahead)");
            }
            var partial = FreeSpace.Search(cs, 0, clusters, (c, buf) => Math.Max(0, 144 - c), read, null, System.Threading.CancellationToken.None);
            check(partial.Stopped && partial.Surface == 144 && partial.Count == 1 && partial.Cluster[0] == 4,
                  "free space: a short allocation bitmap keeps the intact file in the readable prefix and reports the early stop");
            const int badWav = 330, bigger = 512;
            var sound = new byte[bigger * cs];
            SampleFiles.Wav(504, (badWav + 10) * cs).CopyTo(sound, 0);
            last.CopyTo(sound, 370 * cs);
            bool ReadSound(long c, int n, byte[] into)
            {
                if (c <= badWav && badWav < c + n) return false;
                Buffer.BlockCopy(sound, (int)c * cs, into, 0, n * cs);
                return true;
            }
            var checkedSound = FreeSpace.Search(cs, 0, bigger, (c, buf) => bigger - c, ReadSound, null, System.Threading.CancellationToken.None);
            check(checkedSound.Count == 1 && checkedSound.Cluster[0] == 370 && checkedSound.UnreadableClusters == 1,
                  "free space: a WAV whose headers pass but whose samples cross an unreadable cluster in the next stretch is excluded. The following PNG is kept");
        }

        /// <summary>What a search of free space found and counted, as one text: two searches of one drive that must
        /// agree are held against each other by it.</summary>
        static string SearchSaid(FreeSpace f) =>
            string.Join("|", Enumerable.Range(0, f.Count).Select(k => $"{f.Type[k]}@{f.Cluster[k]}:{f.Bytes[k]}:{f.Proof[k]}:{f.Pieces[k]}:{f.What[k]}")) +
            $" # {f.ClustersRead},{f.ClustersFree},{f.Stretches},{f.Beginnings},{f.Surface},{f.Stopped},{f.ClustersSpanned}";

        // ------------------------------------------------------------------ restore points

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4)]
        struct FileInfoByHandle
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out FileInfoByHandle info);

        /// <summary>Writes a file into a folder that stands in for a restore point, with the date it is to have.</summary>
        internal static string PutInPoint(string point, string relative, byte[] bytes, long modified)
        {
            string path = Path.Combine(point, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, DateTime.FromFileTimeUtc(modified));
            return path;
        }

        /// <summary>
        /// Restore points, with folders standing in for them: of the made-up NTFS drive "X:", what was at
        /// X:\Docs\name lies at &lt;folder&gt;\Docs\name.  A file the drive no longer holds whole is taken from the
        /// newest point that has it - and is called "as it was deleted" only with the size and date the record gives;
        /// a file that is whole on the drive is taken from the drive; a file of which only the record of changes
        /// still knows is found in a point too.  By its number, a file is found on the test folder's own drive.
        /// </summary>
        static void Points(StringBuilder sb, string dir, Action<bool, string> check)
        {
            const int cs = NtfsLab.Cluster;
            const long day = 864_000_000_000L;
            string to = Path.Combine(dir, "to"), newer = Path.Combine(dir, "point 2"), older = Path.Combine(dir, "point 1");
            using (var scan = SampleDrive(out var original))
            using (var points = new RestorePoints())
            {
                var d = scan.Files;
                var at = new Dictionary<string, int>();
                for (int i = 0; i < d.Count; i++) at[d.NameOf(i)] = i;
                long T(string name) => d.Modified[at[name]];
                var earlier = SampleFiles.Mp4(91, 30_000);
                PutInPoint(newer, @"Docs\taken.jpg", original["taken.jpg"], T("taken.jpg"));                   // as it was when it was deleted
                PutInPoint(older, @"Docs\taken.jpg", SampleFiles.Random(92, 5000), T("taken.jpg") - 30 * day); // an older state: not the one to take
                PutInPoint(newer, @"Docs\clip.mp4", earlier, T("clip.mp4") - 10 * day);                        // an earlier state of the film the drive erased
                PutInPoint(older, @"Docs\old.png", original["old.png"], T("old.png"));                         // only the older point has it
                PutInPoint(newer, @"Docs\picture.png", SampleFiles.Random(93, 400), T("picture.png") - day);   // whole on the drive: the drive's is the one
                PutInPoint(newer, @"Docs\padded.bin", SampleFiles.Random(94, 700), T("padded.bin") - day);     // a maybe on the drive, an earlier state here
                var now = DateTime.FromFileTimeUtc(T("picture.png"));
                points.Add(older, now.AddDays(20));
                points.Add(newer, now.AddDays(40));

                var seen = at.Keys.ToDictionary(k => k, k => Recovery.Examine(d, at[k], cs, scan.Read, scan.Bits, points));
                bool taken = seen["taken.jpg"].Proof == Proof.RestorePoint && seen["taken.jpg"].Copy.AsDeleted && seen["taken.jpg"].Copy.From.Root == newer && seen["taken.jpg"].Bytes == original["taken.jpg"].Length;
                bool film = seen["clip.mp4"].Proof == Proof.RestorePoint && !seen["clip.mp4"].Copy.AsDeleted && seen["clip.mp4"].OnDrive.Contains("erased");
                bool old = seen["old.png"].Proof == Proof.RestorePoint && seen["old.png"].Copy.AsDeleted && seen["old.png"].Copy.From.Root == older;
                bool drive = seen["picture.png"].Proof == Proof.EveryByte && seen["picture.png"].Copy == null && seen["padded.bin"].Proof == Proof.NoCheck && seen["padded.bin"].Copy != null && !seen["padded.bin"].Copy.AsDeleted;
                bool none = seen["packed.log"].Proof == Proof.NotRead && seen["torn.docx"].Proof == Proof.Partly;
                check(taken && film && old && drive && none,
                      "restore points: a file whose clusters are another file's now is found whole in the newest point that has it, and is \"as it was deleted\" there (the same size and date); a film the drive erased is found " +
                      "as it was ten days before - and said to be that; a file written over is found in the older point, the only one that has it; a file that is whole on the drive is the drive's; a \"maybe\" on the drive " +
                      "stays one, and the earlier state in the point is mentioned; what no point has stays as it was" +
                      $" ({seen["taken.jpg"].Proof}, {seen["clip.mp4"].Proof}, {seen["old.png"].Proof}, {seen["picture.png"].Proof}, {seen["padded.bin"].Proof}, {seen["packed.log"].Proof}, {seen["torn.docx"].Proof})");

                var back = new[] { "taken.jpg", "clip.mp4", "old.png", "picture.png", "padded.bin", "packed.log" }.ToDictionary(k => k, k => Recovery.Restore(d, at[k], cs, scan.Read, to, false, scan.Bits, points));
                CancelRestore(Path.Combine(dir, "cancelled"), (folder, stop) => Recovery.Restore(d, at["taken.jpg"], cs, scan.Read, folder, false, scan.Bits, points, stop), check);
                string apart = Path.Combine(to, Recovery.AsOfPointFolder);
                bool places = back["taken.jpg"].Path == Path.Combine(to, "Docs", "taken.jpg") && back["clip.mp4"].Path == Path.Combine(apart, "Docs", "clip.mp4") &&
                              back["old.png"].Path == Path.Combine(to, "Docs", "old.png") && back["picture.png"].Path == Path.Combine(to, "Docs", "picture.png") &&
                              back["padded.bin"].Path == Path.Combine(to, Recovery.NotCheckedFolder, "Docs", "padded.bin") && back["packed.log"].Path == null;
                bool bytes = places && SameFile(back["taken.jpg"].Path, original["taken.jpg"]) && SameFile(back["clip.mp4"].Path, earlier) && SameFile(back["old.png"].Path, original["old.png"]) &&
                             SameFile(back["picture.png"].Path, original["picture.png"]) && SameFile(back["padded.bin"].Path, original["padded.bin"]);
                bool dates = places && File.GetLastWriteTimeUtc(back["taken.jpg"].Path).ToFileTimeUtc() == T("taken.jpg") && File.GetLastWriteTimeUtc(back["clip.mp4"].Path).ToFileTimeUtc() == T("clip.mp4") - 10 * day;
                var written = Directory.Exists(to) ? Directory.GetFiles(to, "*", SearchOption.AllDirectories) : new string[0];
                check(places && bytes && dates && written.Length == 5 && !written.Any(f => f.EndsWith(".part")),
                      $"restore points: restored, the file as it was deleted goes among the complete files, byte for byte and with its date; the earlier state of the film goes into \"{Recovery.AsOfPointFolder}\", apart, " +
                      "with the date it had then; the file that is whole on the drive and the \"maybe\" come from the drive as before; of the file no point has, nothing is written" +
                      (places ? "" : " - not where expected: " + string.Join(", ", back.Select(kv => kv.Key + " -> " + (kv.Value.Path ?? "nothing") + " (" + kv.Value.What + ")"))));

                // a file of which only Windows' record of changes still knows: its record on the drive is another file's
                var lost = SampleFiles.Zip(95, 2, 3000);
                PutInPoint(newer, @"Docs\gone.docx", lost, T("picture.png") - 3 * day);
                long docs = (long)NtfsLab.Ref(16, 3), when = T("picture.png") + day;
                var j = new DeleteJournal();
                j.Add((long)NtfsLab.Ref(700, 4), docs, when, false, "gone.docx");
                j.Add((long)NtfsLab.Ref(700, 4), docs, when, false, "gone.docx");                               // (a deletion is written down more than once)
                j.Add((long)NtfsLab.Ref(701, 2), (long)NtfsLab.Ref(30, 2), when + 1, false, "nowhere.txt");     // no point has it, and its folder is not known
                j.Add(d.Reference(at["picture.png"]), docs, when + 2, false, "picture.png");                    // its record is still there: not "gone"
                j.Add((long)NtfsLab.Ref(702, 1), docs, when + 3, true, "A folder");
                d.Journal = j;
                j.Join(d, when + day);
                var gone = j.Gone();
                var o1 = gone.Count == 2 ? Recovery.ExamineGone(d, gone[1], points) : null;
                var o2 = gone.Count == 2 ? Recovery.ExamineGone(d, gone[0], points) : null;
                var r1 = gone.Count == 2 ? Recovery.RestoreGone(d, gone[1], points, cs, to) : null;
                var r2 = gone.Count == 2 ? Recovery.RestoreGone(d, gone[0], points, cs, to) : null;
                check(gone.Count == 2 && j.NameOf(gone[0]) == "nowhere.txt" && j.NameOf(gone[1]) == "gone.docx" && Recovery.PathOfGone(d, gone[1], out _) == @"X:\Docs\gone.docx" &&
                      o1.Proof == Proof.RestorePoint && !o1.Copy.AsDeleted && o1.Bytes == lost.Length && o2.Proof == Proof.NotRead &&
                      r1.Path == Path.Combine(apart, "Docs", "gone.docx") && SameFile(r1.Path, lost) && r2.Path == null,
                      "restore points: a deleted file whose record on the drive is another file's - only Windows' record of changes still names it, once, with the folder it was in - is found in a restore point and " +
                      $"restored from it (into \"{Recovery.AsOfPointFolder}\": what was changed in it before it was deleted is not known); one that no point has is said to be a name only; a file whose record is still there " +
                      "is not among them, nor is a folder" + (gone.Count == 2 ? $" ({o1.Proof}, {o2.Proof}: {o2.What})" : $" - {gone.Count} listed"));
                d.Journal = null;

                // by its number in the index: on the drive the test folder is on, with a folder of it standing in for the point
                string held = PutInPoint(Path.Combine(dir, "point 3"), @"Docs\its name then.txt", SampleFiles.Text(96, 2000), T("picture.png"));
                string outside = PutInPoint(Path.Combine(dir, "elsewhere"), "another.txt", SampleFiles.Text(97, 500), T("picture.png"));
                long Number(string path)
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        return GetFileInformationByHandle(fs.SafeFileHandle, out var info) ? (long)((ulong)info.IndexHigh << 32 | info.IndexLow) : 0;
                }
                long number = Number(held), other = Number(outside);
                using (var third = new RestorePoints())
                {
                    third.Add(Path.Combine(dir, "point 3"), now);
                    var byNumber = third.Find(number, @"X:\Docs\the name it had when it was deleted.txt", 2000, 0);
                    if (number == 0 || other == 0 || byNumber == null)
                        sb.AppendLine("SKIP  restore points: a file found by its number in the index (the drive the test folder is on gives files no numbers that can be opened: not NTFS)");
                    else
                    {
                        string read;
                        using (var stream = RestorePoints.Open(byNumber))
                        using (var reader = new StreamReader(stream)) read = reader.ReadToEnd();
                        check(byNumber.SameFile && byNumber.Path.Equals(held, StringComparison.OrdinalIgnoreCase) && byNumber.Size == new FileInfo(held).Length && read == File.ReadAllText(held) &&
                              third.Find(other, null, -1, -1) == null && third.Find(number ^ (1L << 48), null, -1, -1) == null,
                              "restore points: a file is found by its number in the index, whatever it was called at the time - and it is the very file; a number that belongs to a file outside the point, or to another use of the " +
                              "same record, finds nothing");
                    }
                }

                var when1 = RestorePoints.WmiTime("20241126101530.123456+060");
                var when2 = RestorePoints.WmiTime("20240229235959.000000-300");
                var asked = Spacetide.Core.Elevation.IsAdministrator ? null : RestorePoints.Of(Path.GetPathRoot(Path.GetFullPath(dir)));
                check(when1 == new DateTime(2024, 11, 26, 9, 15, 30, DateTimeKind.Utc) && when2 == new DateTime(2024, 3, 1, 4, 59, 59, DateTimeKind.Utc) && (asked == null || (asked.Points.Count == 0 && asked.Why != null)),
                      "restore points: the time Windows gives for one is read with the hours it is ahead of or behind UTC; and asked without administrator rights, there are none and the reason is said" +
                      (asked == null ? " (not asked: this run has administrator rights)" : " (" + asked.Why + ")"));
            }
        }

        // ------------------------------------------------------------------ the Recycle Bin

        static void Bin(string dir, Action<bool, string> check)
        {
            string bin = Path.Combine(dir, "bin"), home = Path.Combine(dir, "home");
            Directory.CreateDirectory(bin);
            Directory.CreateDirectory(home);
            var when = DateTime.UtcNow;
            var letter = SampleFiles.Text(51, 4000);
            void Note(string six, long size, string original) => File.WriteAllBytes(Path.Combine(bin, "$I" + six), RecoverFixtures.BinNote(2, size, when, original));

            string letterWas = Path.Combine(home, "Documents", "letter.txt");                // its folder is gone too
            Note("AAAAAA.txt", letter.Length, letterWas);
            File.WriteAllBytes(Path.Combine(bin, "$RAAAAAA.txt"), letter);
            string albumWas = Path.Combine(home, "Album");
            Note("BBBBBB", 123, albumWas);
            Directory.CreateDirectory(Path.Combine(bin, "$RBBBBBB", "2024"));
            File.WriteAllBytes(Path.Combine(bin, "$RBBBBBB", "2024", "photo.jpg"), letter);
            string takenWas = Path.Combine(home, "taken.txt");
            Note("CCCCCC.txt", 10, takenWas);
            File.WriteAllBytes(Path.Combine(bin, "$RCCCCCC.txt"), new byte[10]);
            File.WriteAllBytes(takenWas, new byte[3]);                                        // a file of that name is there now
            Note("DDDDDD.txt", 10, Path.Combine(home, "gone.txt"));                          // its contents are no longer in the bin

            var items = RecycleBinList.ReadFolder(bin).Items.ToDictionary(i => i.Original, StringComparer.OrdinalIgnoreCase);
            bool a = RecycleBinList.PutBack(items[letterWas], out string whyA);
            bool b = RecycleBinList.PutBack(items[albumWas], out string whyB);
            bool c = RecycleBinList.PutBack(items[takenWas], out string whyC);
            bool e = RecycleBinList.PutBack(items[Path.Combine(home, "gone.txt")], out string whyE);
            check(a && whyA == null && SameFile(letterWas, letter) && !File.Exists(Path.Combine(bin, "$IAAAAAA.txt")) && !File.Exists(Path.Combine(bin, "$RAAAAAA.txt")),
                  "Recycle Bin: a file is put back where it was with the bytes it had - its folder made again - and is gone from the bin" + (a ? "" : " - " + whyA));
            check(b && whyB == null && SameFile(Path.Combine(albumWas, "2024", "photo.jpg"), letter) && !Directory.Exists(Path.Combine(bin, "$RBBBBBB")),
                  "Recycle Bin: a folder is put back with everything in it" + (b ? "" : " - " + whyB));
            check(!c && File.ReadAllBytes(takenWas).Length == 3 && File.Exists(Path.Combine(bin, "$RCCCCCC.txt")) && File.Exists(Path.Combine(bin, "$ICCCCCC.txt")),
                  "Recycle Bin: nothing is overwritten - where a file of that name is there now, the item stays in the bin (" + whyC + ")");
            check(!e && !File.Exists(Path.Combine(home, "gone.txt")), "Recycle Bin: an item whose contents are gone is not put back as an empty file (" + whyE + ")");
        }
    }
}
