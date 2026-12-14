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
    /// What is left of a damaged file, saved in a form that opens (Core\Recover\Salvage): files of each kind are
    /// damaged the ways a deleted file is - a cluster erased, a stretch written over by something else, the end or
    /// the beginning gone - and what is saved of each must (1) pass as a whole file of its kind, (2) hold exactly the
    /// parts that were not touched, no more and no fewer, and (3) hold nothing that was not in the file.  Pictures
    /// are read back by Windows' own decoder and compared pixel by pixel with the picture as it was.
    /// </summary>
    static class SalvageFixtures
    {
        const int Cs = 4096;

        public static void Run(StringBuilder sb, Action<bool, string> check)
        {
            sb.AppendLine("-- what is left of a damaged file, saved so that it opens --");
            Zip(check);
            Png(check);
            Jpeg(check);
            Sound(check);
            Film(check);
            Text(check);
            Untrue(check);
        }

        /// <summary>
        /// Pictures whose header says far more than the file can hold: nothing is saved, at once - not petabytes of blank
        /// rows after two real ones, nor a gigabyte of places for restart stretches that cannot be there.
        /// </summary>
        static void Untrue(Action<bool, string> check)
        {
            // a PNG of 32,768 x 67 million dots, 16 bits for each of four colours, of which two rows are there
            const int Wide = 32768, High = 1 << 26;
            var rows = new byte[2 * (1 + Wide * 8)];
            var packed = new MemoryStream();
            packed.WriteByte(0x78); packed.WriteByte(0x9C);
            using (var z = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(rows, 0, rows.Length);
            uint adler = (uint)(rows.Length % 65521) << 16 | 1;        // (of zeros only)
            for (int k = 24; k >= 0; k -= 8) packed.WriteByte((byte)(adler >> k));
            var png = new MemoryStream();
            png.Write(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }, 0, 8);
            void Chunk(string name, byte[] body)
            {
                var all = Encoding.ASCII.GetBytes(name).Concat(body).ToArray();
                uint sum = ~FileChecks.Crc(0xFFFFFFFF, all, 0, all.Length);
                for (int k = 24; k >= 0; k -= 8) png.WriteByte((byte)(body.Length >> k));
                png.Write(all, 0, all.Length);
                for (int k = 24; k >= 0; k -= 8) png.WriteByte((byte)(sum >> k));
            }
            Chunk("IHDR", new byte[] { 0, 0, Wide >> 8, 0, High >> 24, 0, 0, 0, 16, 6, 0, 0, 0 });
            Chunk("IDAT", packed.ToArray());
            Chunk("IEND", new byte[0]);

            // a JPEG with a restart mark behind every block that says it is 65,535 x 65,535 dots (16.7 million stretches)
            var jpeg = SampleFiles.Jpeg(90, 320, 240, restart: 1, half: true);
            int sof = Find(jpeg, new byte[] { 0xFF, 0xC0 });
            for (int i = 5; i < 9; i++) jpeg[sof + i] = 0xFF;

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var p = Save("huge.png", png.ToArray(), out var pngLeft);
            long pngMs = clock.ElapsedMilliseconds;
            clock.Restart();
            var j = Save("huge.jpg", jpeg, out var jpegLeft);
            long jpegMs = clock.ElapsedMilliseconds;
            check(sof > 0 && p == null && pngLeft == null && pngMs < 2000 && j == null && jpegLeft == null && jpegMs < 2000,
                  $"a PNG whose header says 32,768 x 67 million dots with two rows there, and a JPEG of 65,535 x 65,535 dots with a restart mark behind every block, save nothing - " +
                  $"told in {pngMs:N0} and {jpegMs:N0} ms");
        }

        static FileChecks.Blanks Blanks(byte[] b)
        {
            var blank = new FileChecks.Blanks(Cs);
            for (int at = 0; at < b.Length; at += Cs)
            {
                int end = Math.Min(b.Length, at + Cs), k = at;
                while (k < end && b[k] == 0) k++;
                if (k == end) blank.Add(at);
            }
            return blank;
        }

        /// <summary>What is saved of the damaged file <paramref name="bytes"/>; null: nothing.  Asked without
        /// writing, it must say the same as when it writes.</summary>
        static byte[] Save(string name, byte[] bytes, out Salvage.Left left)
        {
            var to = new MemoryStream();
            left = Salvage.Try(name, new MemoryStream(bytes), Blanks(bytes), to);
            var told = Salvage.Try(name, new MemoryStream(bytes), Blanks(bytes), null);
            if ((left == null) != (told == null) || (left != null && (left.Kept != told.Kept || left.Of != told.Of || left.Share != told.Share || left.What != told.What)))
                throw new InvalidOperationException(name + ": what is told without writing differs from what is written");
            return left == null ? null : to.ToArray();
        }

        static FileChecks.Result Passes(string name, byte[] b) => b == null ? FileChecks.Result.Broken : FileChecks.Check(name, new MemoryStream(b), out _);

        static byte[] Blanked(byte[] b, int at, int n)
        {
            var c = (byte[])b.Clone();
            Array.Clear(c, at, n);
            return c;
        }

        static byte[] Over(byte[] b, int at, int n, int seed)
        {
            var c = (byte[])b.Clone();
            SampleFiles.Random(seed, n).CopyTo(c, at);
            return c;
        }

        static byte[] Cut(byte[] b, int length) => b.Take(length).ToArray();

        static int Find(byte[] b, byte[] what, int from = 0)
        {
            for (int i = from; i + what.Length <= b.Length; i++)
            {
                int k = 0;
                while (k < what.Length && b[i + k] == what[k]) k++;
                if (k == what.Length) return i;
            }
            return -1;
        }

        static List<int> All(byte[] b, params byte[] mark)
        {
            var at = new List<int>();
            for (int i = Find(b, mark); i >= 0; i = Find(b, mark, i + 1)) at.Add(i);
            return at;
        }

        static byte[] Part(byte[] b, int from, int to) => b.Skip(from).Take(to - from).ToArray();

        // ------------------------------------------------------------------ ZIP

        static void Zip(Action<bool, string> check)
        {
            byte[] local = { (byte)'P', (byte)'K', 3, 4 }, listed = { (byte)'P', (byte)'K', 1, 2 };
            var zip = SampleFiles.Zip(61, 5, 9000);
            var entries = All(zip, local);
            int list = Find(zip, listed);
            var ends = entries.Skip(1).Concat(new[] { list }).ToList();
            int Touched(int from, int to) => Enumerable.Range(0, entries.Count).Count(k => entries[k] < to && ends[k] > from);
            bool Has(byte[] saved, int k) => Find(saved, Part(zip, entries[k], ends[k])) >= 0;

            // a cluster in the middle erased
            int mid = zip.Length / 2 / Cs * Cs;
            var saved = Save("report.docx", Blanked(zip, mid, Cs), out var left);
            int lost = Touched(mid, mid + Cs);
            var kept = Enumerable.Range(0, entries.Count).Where(k => !(entries[k] < mid + Cs && ends[k] > mid)).ToList();
            check(left != null && Passes("report.docx", saved) == FileChecks.Result.EveryByte && left.Kept == entries.Count - lost && left.Of == entries.Count && lost > 0 &&
                  kept.All(k => Has(saved, k)) && All(saved, listed).Count == left.Kept,
                  $"ZIP with a cluster erased: the {entries.Count - lost} entries it did not touch are written out as an archive that unpacks to its check sums, the {lost} it touched are left out" +
                  (left == null ? " - nothing saved" : $" ({left.What})"));

            // the end gone, and the list of contents with it
            saved = Save("report.docx", Cut(zip, list), out left);
            check(left != null && Passes("report.docx", saved) == FileChecks.Result.EveryByte && left.Kept == entries.Count && left.Of == 0 && Enumerable.Range(0, entries.Count).All(k => Has(saved, k)),
                  "ZIP whose end is gone, and the list of contents with it: every entry is found by its own header and proven by its check sum, and a new list is written" + (left == null ? " - nothing saved" : $" ({left.What})"));

            // the beginning written over by something else
            saved = Save("report.docx", Over(zip, 0, Cs, 5), out left);
            lost = Touched(0, Cs);
            check(left != null && Passes("report.docx", saved) == FileChecks.Result.EveryByte && left.Kept == entries.Count - lost && lost > 0,
                  $"ZIP whose beginning was written over: found by its name, and the {entries.Count - lost} entries behind the damage are saved" + (left == null ? " - nothing saved" : ""));

            // entries that do not say their length in front, and no list: where each ends is found by unpacking it
            var streamed = SampleFiles.ZipStreamed(62, 4, false, out var contents);
            saved = Save("stream.zip", streamed, out left);
            check(left != null && Passes("stream.zip", saved) == FileChecks.Result.EveryByte && left.Kept == 4,
                  "ZIP written as a stream (no entry says its length in front) with its list gone: each entry's end is found by unpacking it, and all four are saved" + (left == null ? " - nothing saved" : ""));
            var withList = SampleFiles.ZipStreamed(62, 4, true, out contents);
            var second = All(withList, local)[1];
            saved = Save("stream.zip", Over(withList, second + 40, 200, 6), out left);
            check(left != null && Passes("stream.zip", saved) == FileChecks.Result.EveryByte && left.Kept == 3 && left.Of == 4 && Find(saved, Encoding.ASCII.GetBytes("entry1.bin")) < 0,
                  "the same with its list, and one entry damaged: three of four are saved, and the damaged one is not in the new list");
            saved = Save("stream.zip", Over(Cut(withList, Find(withList, listed)), second + 40, 200, 6), out left);
            check(left != null && Passes("stream.zip", saved) == FileChecks.Result.EveryByte && left.Kept == 3,
                  "and with the list gone as well: the damaged entry does not unpack, so it is left out; the three others are saved");
            // an entry that unpacks, but not to the check sum written behind it: one bit of that sum changed
            var third = All(streamed, (byte)'P', (byte)'K', 7, 8)[2];
            var wrongSum = (byte[])streamed.Clone();
            wrongSum[third + 5] ^= 0x10;
            saved = Save("stream.zip", wrongSum, out left);
            check(left != null && Passes("stream.zip", saved) == FileChecks.Result.EveryByte && left.Kept == 3 && Find(saved, Encoding.ASCII.GetBytes("entry2.txt")) < 0,
                  "and an entry that unpacks, but not to the check sum behind it, is left out as well: only what is proven is kept");

            check(Save("noise.zip", SampleFiles.Random(63, 40_000), out left) == null && Recovery.Judge("noise.zip", new MemoryStream(SampleFiles.Random(63, 40_000)), Cs, false).Proof == Proof.Broken,
                  "data that is no archive at all, named .zip: nothing is saved of it, and it is called gone - not \"in part\"");
        }

        // ------------------------------------------------------------------ PNG

        /// <summary>How many rows from the top are the same in both pictures.</summary>
        static int SameRows(byte[] a, byte[] b, int width)
        {
            int rows = 0;
            for (int at = 0; at + width * 3 <= Math.Min(a.Length, b.Length); at += width * 3, rows++)
                for (int i = 0; i < width * 3; i++)
                    if (a[at + i] != b[at + i]) return rows;
            return rows;
        }

        static void Png(Action<bool, string> check)
        {
            var png = SampleFiles.Picture(ImageFormat.Png, 64, 240, 180);
            var was = SampleFiles.Pixels(png, out int width, out int height);
            string Tried(string how, byte[] damaged, bool allRows)
            {
                var saved = Save("picture.png", damaged, out var left);
                if (left == null) return how + ": nothing saved";
                var now = SampleFiles.Pixels(saved, out int w, out int h);
                if (Passes("picture.png", saved) != FileChecks.Result.EveryByte) return how + ": what is saved does not pass as a PNG";
                if (now == null || w != width || h != height) return how + ": Windows does not read what is saved as a picture of the same size";
                int same = SameRows(was, now, width);
                if (same < left.Kept) return $"{how}: {left.Kept} rows are said to be kept, but only the first {same} are the picture's";
                if (allRows != (left.Kept == height) || left.Kept == 0) return $"{how}: {left.Kept} of {height} rows kept";
                for (int i = (int)left.Kept * width * 3; i < now.Length; i++)
                    if (now[i] != 0) return how + ": something in the rows that are gone";
                return null;
            }
            var wrong = new[]
            {
                Tried("cut short at 60%", Cut(png, png.Length * 6 / 10), false),
                Tried("a cluster in the middle erased", Blanked(png, png.Length / 2 / Cs * Cs, Cs), false),
                Tried("a cluster in the middle written over", Over(png, png.Length / 2 / Cs * Cs, Cs, 7), false),
                Tried("only its end mark gone", Cut(png, png.Length - 6), true),
            }.Where(x => x != null).ToList();
            check(wrong.Count == 0, "PNG - cut short, a cluster erased, a cluster written over, only the end mark gone: what is saved is a PNG Windows reads, its rows down to the damage are " +
                                    "the picture's own pixel for pixel, and the rows after are blank" + (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong)));
            check(Save("picture.png", Over(png, 0, Cs, 8), out _) == null, "PNG whose beginning was written over: nothing is saved (what the picture's size and colors were is gone with it)");

            // Rows that are not packed: what was written over them comes out of unpacking as rows, not as an error. A row
            // begins with a number from 0 to 4, and one that does not is the damage; the row before it, which the
            // damage began in, goes too.
            var stored = SampleFiles.PngStored(77, 200, 150);
            var storedWas = SampleFiles.Pixels(stored, out _, out _);
            const int rowsAt = 8 + 25 + 8 + 2 + 5, rowBytes = 601;
            int clean = (5 * Cs - rowsAt) / rowBytes;          // rows that end in front of the cluster written over
            var storedSaved = Save("picture.png", Over(stored, 5 * Cs, Cs, 20), out var storedLeft);
            var storedNow = storedSaved == null ? null : SampleFiles.Pixels(storedSaved, out _, out _);
            check(storedWas != null && storedNow != null && storedLeft.Kept == clean && SameRows(storedWas, storedNow, 200) == clean && Passes("picture.png", storedSaved) == FileChecks.Result.EveryByte,
                  $"PNG with rows that are not packed, a cluster written over: the damage does not stop the unpacking, so it is told by the first row that does not begin as a row does - " +
                  $"the {clean} rows in front of the cluster are kept, and not the one the damage began in" + (storedLeft == null ? " - nothing saved" : $" ({storedLeft.Kept} kept)"));
        }

        // ------------------------------------------------------------------ JPEG

        /// <summary>
        /// Holds a saved JPEG against the picture as it was, unit by unit (<paramref name="unit"/> pixels square): a
        /// unit that is kept must be the picture's own pixel for pixel, one that is gone must be plain grey.  The
        /// inside of each unit is what is compared - a quarter of it in from every edge, as a decoder blends colour
        /// across the edge between two units.  Returns what is wrong, or null; counts the units held against each.
        /// </summary>
        static string Units(byte[] was, byte[] now, int width, int height, int unit, Func<int, bool> kept, out int same, out int grey)
        {
            int across = (width + unit - 1) / unit, down = (height + unit - 1) / unit;
            same = grey = 0;
            for (int u = 0; u < across * down; u++)
            {
                int ux = u % across, uy = u / across, edge = unit / 4;
                bool all = kept(u), none = !all;
                for (int y = uy * unit + edge; y < Math.Min(height, (uy + 1) * unit - edge); y++)
                    for (int x = ux * unit + edge; x < Math.Min(width, (ux + 1) * unit - edge); x++)
                        for (int c = 0; c < 3; c++)
                        {
                            int i = (y * width + x) * 3 + c;
                            if (all && now[i] != was[i]) return $"unit {u} is kept, but is not the picture's own at ({x},{y})";
                            if (none && Math.Abs(now[i] - 128) > 2) return $"unit {u} is gone, but is not gray at ({x},{y}): {now[i]}";
                        }
                if (all) same++; else grey++;
            }
            return null;
        }

        static void Jpeg(Action<bool, string> check)
        {
            // the pictures written here are what the decoder says they are, and the check goes through every block of them
            var plain = SampleFiles.Jpeg(65, 320, 240, restart: 0, half: true);
            var marked = SampleFiles.Jpeg(66, 320, 240, restart: 7, half: true);
            var full = SampleFiles.Jpeg(67, 240, 200, restart: 11, half: false);
            var samples = new[] { plain, marked, full };
            var looks = samples.Select(j => SampleFiles.Pixels(j, out _, out _)).ToList();
            var said = samples.Select(j => { var r = FileChecks.Check("photo.jpg", new MemoryStream(j), out string what); return (r, what); }).ToList();
            check(looks.All(p => p != null) && said.All(x => x.r == FileChecks.Result.Structure && x.what.Contains("blocks of the picture unpack")),
                  "JPEG: pictures written here from scratch - with and without restart marks, color at half and at full size - are read by Windows' decoder, and the check goes through every block of them (" + said[0].what + ")");
            var gdi = SampleFiles.Picture(ImageFormat.Jpeg, 68, 400, 300);
            FileChecks.Check("photo.jpg", new MemoryStream(gdi), out string gdiSaid);
            check(gdiSaid.Contains("blocks of the picture unpack"), "JPEG: so it does with a picture written by Windows' own encoder (" + gdiSaid + ")");

            // the check notices what it could not before: a stretch in the middle written over by something else
            int noticed = 0, tried = 0;
            foreach (var j in new[] { plain, marked, full, gdi })
                for (int at = Cs; at + Cs < j.Length - 2; at += Cs, tried++)
                    if (FileChecks.Check("photo.jpg", new MemoryStream(Over(j, at, Cs, 100 + tried)), out _) == FileChecks.Result.Broken) noticed++;
            check(tried >= 20 && noticed == tried, $"JPEG: a cluster written over by something else is noticed wherever it lies in the picture data ({noticed} of {tried} places in four pictures)");

            // two files in which every code is a code of the tables and every length adds up - and still not a picture
            var tooMany = SampleFiles.Jpeg(65, 320, 240, spoil: 150);
            var tooMuch = SampleFiles.Jpeg(65, 320, 240, extra: 1);
            var said1 = FileChecks.Check("photo.jpg", new MemoryStream(tooMany), out string why1);
            var said2 = FileChecks.Check("photo.jpg", new MemoryStream(tooMuch), out string why2);
            check(said1 == FileChecks.Result.Broken && said2 == FileChecks.Result.Broken && why1.Contains("50%") && why2.Contains("99%"),
                  $"JPEG: a block with more than its 64 numbers, half-way down the picture, is found there ({why1}); and picture data that goes on where the picture is full is not taken for a whole picture ({why2})");

            // A picture with a large flat part: it packs to whole clusters of zeros, which are the picture's own. They
            // are not held against it - and a cluster erased further up in the same picture still is.
            var flat = SampleFiles.Jpeg(79, 640, 480, flatFrom: 96);
            var flatWas = SampleFiles.Pixels(flat, out _, out _);
            var whole = Recovery.Judge("poster.jpg", new MemoryStream(flat), Cs, false);
            var holed = Recovery.Judge("poster.jpg", new MemoryStream(Blanked(flat, Cs, Cs)), Cs, false);
            check(flatWas != null && whole.Proof == Proof.Structure && whole.Blank > 0 && holed.Proof == Proof.Partly && holed.Left != null,
                  $"JPEG with a large flat part: its {whole.Blank} blank clusters are the picture's own, and it is complete - every block unpacks, and the picture comes out to its size ({whole.What}); " +
                  $"with a cluster erased further up, it is not ({holed.Proof}: {holed.Left?.What})");
            // only the end mark gone: the picture itself is all there
            var ended = Save("photo.jpg", Cut(plain, plain.Length - 2), out var all);
            var endedNow = ended == null ? null : SampleFiles.Pixels(ended, out _, out _);
            check(all != null && all.Kept == 300 && all.Share == 100 && endedNow != null && endedNow.SequenceEqual(looks[0]) && Passes("photo.jpg", ended) == FileChecks.Result.Structure,
                  "JPEG that lost only its end mark: every block of the picture is there, and it is written out whole - the same picture, pixel for pixel");

            // no restart marks: kept down to the damage, grey after
            string wrong = null;
            int sameUnits = 0, greyUnits = 0;
            foreach (bool erased in new[] { false, true })
            {
                int at = plain.Length / 2 / Cs * Cs;
                var damaged = erased ? Blanked(plain, at, Cs) : Over(plain, at, Cs, 9);
                var saved = Save("photo.jpg", damaged, out var left);
                var now = saved == null ? null : SampleFiles.Pixels(saved, out _, out _);
                if (left == null || now == null || Passes("photo.jpg", saved) != FileChecks.Result.Structure) { wrong = "nothing saved, or not a picture"; break; }
                wrong = Units(looks[0], now, 320, 240, 16, u => u < left.Kept, out int same, out int grey);
                if (wrong == null && (left.Kept < 20 || left.Kept > 280 || left.Of != 300 || same != left.Kept || same + grey != 300)) wrong = $"{left.Kept} of {left.Of} units kept";
                // (it must not have stopped early: the last unit kept ends within one cluster of the damage)
                if (wrong == null && Find(saved, Part(plain, at - 600, at - 300)) < 0) wrong = "it stopped long before the damage";
                if (wrong != null) break;
                sameUnits += same; greyUnits += grey;
            }
            check(wrong == null && sameUnits > 40 && greyUnits > 40,
                  $"JPEG without restart marks, a cluster in the middle written over or erased: what is saved is a JPEG Windows reads - its units down to the damage are the picture's own pixel for pixel " +
                  $"({sameUnits} held against it), the rest is plain gray ({greyUnits})" + (wrong == null ? "" : " - " + wrong));

            // restart marks: what follows the hole is kept too, in its own place
            wrong = RestartCase(marked, looks[1], 320, 240, 16, 7, new[] { marked.Length / 2 / Cs * Cs }, false, out int after1);
            check(wrong == null && after1 > 20, $"JPEG with restart marks, a cluster in the middle gone: the stretches before AND after the hole are kept, each in its own place - {after1} units after the hole are the picture's own pixel for pixel; the hole is gray" +
                                                (wrong == null ? "" : " - " + wrong));
            wrong = RestartCase(marked, looks[1], 320, 240, 16, 7, new[] { marked.Length / 4 / Cs * Cs, marked.Length * 3 / 4 / Cs * Cs }, false, out int after2);
            check(wrong == null && after2 > 20, $"JPEG with restart marks and two holes: the stretch between the holes is placed by the number its restart mark carries ({after2} units after the first hole are the picture's own)" +
                                                (wrong == null ? "" : " - " + wrong));
            var uneven = SampleFiles.Jpeg(78, 320, 240, restart: 3, half: true, uneven: true);
            var unevenWas = SampleFiles.Pixels(uneven, out _, out _);
            wrong = unevenWas == null ? "not a picture" : RestartCase(uneven, unevenWas, 320, 240, 16, 3, new[] { uneven.Length * 3 / 10 / Cs * Cs, uneven.Length * 6 / 10 / Cs * Cs }, false, out int after4);
            check(wrong == null, "the same in a picture whose lower part takes several times the bytes of its upper part: where the stretch between the holes lies in the file says little about its place in the picture - " +
                                 "it is placed by the share of the hole on each side of it and by its mark's number, and is the picture's own pixel for pixel there" + (wrong == null ? "" : " - " + wrong));
            wrong = RestartCase(marked, looks[1], 320, 240, 16, 7, new[] { marked.Length * 6 / 10 / Cs * Cs }, true, out _);
            check(wrong == null, "JPEG with restart marks whose end is gone: kept down to there, the rest gray" + (wrong == null ? "" : " - " + wrong));
            wrong = RestartCase(full, looks[2], 240, 200, 8, 11, new[] { full.Length / 2 / Cs * Cs }, false, out int after3);
            check(wrong == null && after3 > 20, $"the same with color at full size (units of 8 by 8 pixels): {after3} units after the hole are the picture's own" + (wrong == null ? "" : " - " + wrong));

            check(Save("photo.jpg", Over(plain, 0, Cs, 10), out _) == null, "JPEG whose beginning was written over: nothing is saved (its tables are gone with it)");
        }

        /// <summary>A JPEG with restart marks, damaged at <paramref name="holes"/> (a cluster each; or cut off at the
        /// first of them): which stretches lie clear of the damage is worked out here from the file itself, and what
        /// is saved must keep exactly those.  <paramref name="after"/>: units after the first hole found to be the picture's own.</summary>
        static string RestartCase(byte[] jpeg, byte[] was, int width, int height, int unit, int each, int[] holes, bool cut, out int after)
        {
            after = 0;
            var damaged = jpeg;
            foreach (int at in holes) damaged = cut ? Cut(damaged, Math.Min(damaged.Length, at)) : Blanked(damaged, at, Cs);
            var saved = Save("photo.jpg", damaged, out var left);
            if (left == null) return "nothing saved";
            var now = SampleFiles.Pixels(saved, out _, out _);
            if (now == null || Passes("photo.jpg", saved) != FileChecks.Result.Structure) return "what is saved is not a JPEG that passes";
            // where each stretch lies in the file: from the start of the picture data, cut at the restart marks
            int data = Find(jpeg, new byte[] { 0xFF, 0xDA }) + 14;
            var starts = new List<int> { data };
            for (int i = data; i + 1 < jpeg.Length; i++)
                if (jpeg[i] == 0xFF && jpeg[i + 1] >= 0xD0 && jpeg[i + 1] <= 0xD7) starts.Add(i + 2);
            int units = ((width + unit - 1) / unit) * ((height + unit - 1) / unit), count = (units + each - 1) / each;
            if (starts.Count != count) return $"the sample has {starts.Count} stretches, not {count}";
            bool Clear(int k)
            {
                int from = starts[k], to = k + 1 < count ? starts[k + 1] : jpeg.Length;
                if (cut) return to <= holes[0];
                return !holes.Any(h => from < h + Cs && to > h);
            }
            int whole = Enumerable.Range(0, count).Count(Clear);
            if (left.Kept != whole || left.Of != count) return $"{left.Kept} of {left.Of} stretches kept, where {whole} of {count} lie clear of the damage";
            string wrong = Units(was, now, width, height, unit, u => Clear(u / each), out _, out int grey);
            if (wrong != null) return wrong;
            if (grey == 0) return "no unit of the hole was held against gray";
            int firstGone = Enumerable.Range(0, count).First(k => !Clear(k));
            after = Enumerable.Range(0, units).Count(u => u / each > firstGone && Clear(u / each));
            return null;
        }

        // ------------------------------------------------------------------ sound

        static void Sound(Action<bool, string> check)
        {
            // MP3: 120 frames behind a tag; a stretch in the middle written over
            var mp3 = SampleFiles.Mp3(69);
            var frames = new List<int>();
            for (int at = 8202, f = 0; f < 120; f++) { frames.Add(at); at += 417 + (f % 3 == 0 ? 1 : 0); }
            int a = frames[50] + 100, b = frames[57] + 30;
            var saved = Save("song.mp3", Over(mp3, a, b - a, 11), out var left);
            check(left != null && Passes("song.mp3", saved) == FileChecks.Result.Structure && left.Kept == 120 - 8 && Find(saved, Part(mp3, frames[58], frames[60])) >= 0 &&
                  Find(saved, Part(mp3, frames[49], frames[50])) >= 0 && Find(saved, Part(mp3, frames[50], frames[50] + 90)) < 0,
                  "MP3 with a stretch written over from the middle of one frame to the beginning of another: the eight frames it touched are left out, the 112 around them saved" +
                  (left == null ? " - nothing saved" : $" ({left.What})"));
            saved = Save("song.mp3", Over(mp3, frames[50], b - frames[50], 11), out left);
            // (the frame before the damage goes too: nothing whole follows it to say that it ends where it should)
            check(left != null && Passes("song.mp3", saved) == FileChecks.Result.Structure && left.Kept == 120 - 8 - 1 && Find(saved, Part(mp3, frames[49], frames[50])) < 0,
                  "MP3 with a stretch written over from a frame's very beginning: the frame before it is left out as well, as nothing vouches for its end any more (111 of 120 saved)" + (left == null ? " - nothing saved" : $" ({left.Kept})"));
            saved = Save("song.mp3", Over(mp3, 0, 8202 + 3 * 418, 12), out left);
            check(left != null && Passes("song.mp3", saved) == FileChecks.Result.Structure && left.Kept >= 116 && left.Kept <= 117,
                  "MP3 whose beginning was written over, tag and all: the sound is found where three frames first follow one another, and saved from there" + (left == null ? " - nothing saved" : ""));
            var aac = SampleFiles.Aac(70);
            saved = Save("song.aac", Blanked(aac, aac.Length / 2 / Cs * Cs, Cs), out left);
            check(left != null && Passes("song.aac", saved) == FileChecks.Result.Structure && left.Kept > 120 && left.Kept < 150, "AAC with a cluster erased: the frames around it are saved" + (left == null ? " - nothing saved" : $" ({left.Kept} of 150)"));

            // FLAC: every frame proven by its check sum; numbered anew
            var flac = SampleFiles.Flac(71);
            int mid = flac.Length / 2 / Cs * Cs;
            saved = Save("album.flac", Blanked(flac, mid, Cs), out left);
            var sync = All(flac, 0xFF, 0xF8, 0x69, 0x08);
            int touched = Enumerable.Range(0, sync.Count).Count(k => sync[k] < mid + Cs && (k + 1 < sync.Count ? sync[k + 1] : flac.Length) > mid);
            // (a frame's end is vouched for by the header of the next: where the hole begins inside that header, the frame before it goes too)
            int firstTouched = Enumerable.Range(0, sync.Count).First(k => (k + 1 < sync.Count ? sync[k + 1] : flac.Length) > mid);
            int expect = 150 - touched - (mid < sync[firstTouched] + 7 ? 1 : 0);
            // (how many samples the sound has is said at the beginning: 256 a frame)
            long samples = saved == null ? 0 : (long)(saved[21] & 15) << 32 | (uint)(saved[22] << 24 | saved[23] << 16 | saved[24] << 8 | saved[25]);
            // (the number each frame carries, as it stands in the file: one byte up to 127, two beyond)
            var numbers = saved == null ? new List<int>() : All(saved, 0xFF, 0xF8, 0x69, 0x08).Select(at => saved[at + 4] < 0x80 ? saved[at + 4] : (saved[at + 4] & 0x1F) << 6 | saved[at + 5] & 0x3F).ToList();
            check(sync.Count == 150 && touched >= 5 && left != null && Passes("album.flac", saved) == FileChecks.Result.EveryByte && left.Kept == expect && samples == expect * 256L &&
                  numbers.SequenceEqual(Enumerable.Range(0, expect)),
                  $"FLAC with a cluster erased: {expect} of 150 frames are saved, each proven by its own check sum, numbered anew so that they follow one another, with the count of samples at the beginning set to what is there now - and what is saved passes the check of every frame" +
                  (left == null ? " - nothing saved" : $" ({left.Kept})"));
            saved = Save("album.flac", Over(flac, 0, Cs, 13), out left);
            check(left != null && Passes("album.flac", saved) == FileChecks.Result.EveryByte && left.What.Contains("made anew") && saved[20] == flac[20] && (saved[21] & 0xF0) == (flac[21] & 0xF0) && saved[18] == flac[18] && saved[19] == flac[19],
                  "FLAC whose beginning was written over: its description is made anew from what the frames say of themselves - the same speed, channels and fineness as the one that was lost" + (left == null ? " - nothing saved" : ""));

            // Ogg: pages proven by their check sums
            var ogg = SampleFiles.Ogg(72);
            mid = ogg.Length / 2 / Cs * Cs;
            var pages = All(ogg, (byte)'O', (byte)'g', (byte)'g', (byte)'S');
            touched = Enumerable.Range(0, pages.Count).Count(k => pages[k] < mid + Cs && (k + 1 < pages.Count ? pages[k + 1] : ogg.Length) > mid);
            saved = Save("podcast.ogg", Over(ogg, mid, Cs, 14), out left);
            check(pages.Count == 60 && left != null && Passes("podcast.ogg", saved) == FileChecks.Result.EveryByte && left.Kept == 60 - touched,
                  $"Ogg with a cluster written over: the {60 - touched} pages it did not touch are saved, each proven by its check sum" + (left == null ? " - nothing saved" : ""));
            check(Save("podcast.ogg", Over(ogg, 0, 600, 15), out _) == null, "Ogg whose first page is damaged: nothing is saved (how the sound is packed is said there, and nowhere else)");
        }

        // ------------------------------------------------------------------ film

        static void Film(Action<bool, string> check)
        {
            string wrong = null;
            foreach (bool sizes in new[] { true, false })
            {
                var mkv = SampleFiles.Mkv(73, 12, sizes, tracks: true);
                var clusters = All(mkv, 0x1F, 0x43, 0xB6, 0x75);
                int mid = mkv.Length / 2 / Cs * Cs;
                int touched = Enumerable.Range(0, clusters.Count).Count(k => clusters[k] < mid + Cs && (k + 1 < clusters.Count ? clusters[k + 1] : mkv.Length) > mid);
                var saved = Save("series.mkv", Over(mkv, mid, Cs, 16), out var left);
                // (a cluster that does not say its length ends where the next begins: were the damage to begin on that very
                // spot, it would run into it and go too)
                int expect = 12 - touched - (!sizes && clusters.Contains(mid) ? 1 : 0);
                if (left == null || Passes("series.mkv", saved) != FileChecks.Result.Structure || left.Kept != expect) wrong = $"lengths {(sizes ? "said" : "not said")}: {left?.Kept} of 12 kept, not {expect}";
                // the list of places at the beginning is empty space now, of the same length
                else if (Find(saved, new byte[] { 0x11, 0x4D, 0x9B, 0x74 }) >= 0 || saved[28] != 0xEC || mkv[28] != 0x11) wrong = "the list of places is still there";
                else if (!clusters.Where((c, k) => !(c < mid + Cs && (k + 1 < clusters.Count ? clusters[k + 1] : mkv.Length) > mid) && k < clusters.Count - 1 && (sizes || clusters[k + 1] < mid || c > mid + Cs))
                                  .All(c => Find(saved, Part(mkv, c, c + 600)) >= 0)) wrong = "a cluster that was not touched is missing";
                if (wrong != null) break;
            }
            check(wrong == null, "Matroska with a cluster of the drive written over: the clusters of film it did not touch are saved as a film that adds up, with the list of places to jump to left empty " +
                                 "(whether the clusters say their length or not)" + (wrong == null ? "" : " - " + wrong));

            var ts = SampleFiles.Ts(74, 400);
            var holed = Blanked(ts, 30_000, 3000);
            var kept = Save("recording.ts", holed, out var packets);
            int gone = Enumerable.Range(0, 400).Count(p => p * 188 >= 30_000 && p * 188 < 33_000);
            check(packets != null && Passes("recording.ts", kept) == FileChecks.Result.Structure && packets.Kept == 400 - gone,
                  $"MPEG transport stream with a stretch erased: the {400 - gone} packets that begin as they must are saved" + (packets == null ? " - nothing saved" : $" ({packets.Kept})"));
            // written over by something else instead: the mark turns up here and there in it by chance, and must not be taken for a packet's
            var noisy = Over(ts, 30_000, 3000, 19);
            int chance = Enumerable.Range(30_000, 3000).Count(i => noisy[i] == 0x47), inPlace = Enumerable.Range(0, 400).Count(p => noisy[p * 188] == 0x47);
            kept = Save("recording.ts", noisy, out packets);
            check(chance > 3 && inPlace == 400 - gone && packets != null && Passes("recording.ts", kept) == FileChecks.Result.Structure && packets.Kept == 400 - gone,
                  $"MPEG transport stream with a stretch written over: the mark turns up {chance} times in it by chance, never where a packet begins - no packet is made of it, and the {400 - gone} real ones are saved" +
                  (packets == null ? " - nothing saved" : $" ({packets.Kept}, {inPlace} in place)"));
        }

        // ------------------------------------------------------------------ text

        static void Text(Action<bool, string> check)
        {
            // A kind that cannot tell zeros from its own contents: called complete with a blank cluster in it - but not
            // when that cluster is known to be another file's now.
            var wav = Blanked(SampleFiles.Wav(76), 2 * Cs, Cs);
            var unknown = Recovery.Judge("sound.wav", new MemoryStream(wav), Cs, false);
            var known = Recovery.Judge("sound.wav", new MemoryStream(wav), Cs, false, taken: 1);
            int clusters = (wav.Length + Cs - 1) / Cs;
            check(unknown.Proof == Proof.Structure && known.Proof == Proof.Partly && known.Left == null && known.Share == (clusters - 1) * 100 / clusters,
                  $"a WAV sound with a blank cluster adds up all the same (silence is zeros too) - but read around a cluster that is another file's now, it is not called complete: in part, {known.Share}% of it, kept as it is");

            var text = SampleFiles.Text(75, 20_000);
            var saved = Save("notes.txt", Blanked(text, 2 * Cs, Cs), out var left);
            string now = saved == null ? "" : Encoding.UTF8.GetString(saved);
            check(left != null && Passes("notes.txt", saved) == FileChecks.Result.Structure && left.Kept == 4 && left.Of == 5 &&
                  Find(saved, Part(text, 0, 2 * Cs)) == 0 && Find(saved, Part(text, 3 * Cs, text.Length)) == saved.Length - (text.Length - 3 * Cs) && now.Contains("[... 4,096 bytes of this file are gone ...]"),
                  "text with a cluster erased: the rest is saved as it was, and a line says where 4,096 bytes are gone - the one thing written that the file never held");
            saved = Save("notes.txt", Over(text, Cs, Cs, 17), out left);
            check(left != null && left.Kept == 4 && Find(saved, SampleFiles.Random(17, Cs).Take(64).ToArray()) < 0, "text with a cluster written over by something that is no text: that cluster is left out, not passed off as the file's");
        }
    }
}
