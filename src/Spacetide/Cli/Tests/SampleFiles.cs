using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Packaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Spacetide.Cli
{
    /// <summary>
    /// Real files of the kinds people lose, made in memory for the tests of restoring deleted files: the pictures
    /// by Windows' own encoders (GDI+), the ZIP archive by .NET's packaging - so that the checks of whether a file is
    /// whole (Core\Recover\FileChecks) are tried on files they did not write themselves - and a PDF, an MP4 film, a
    /// WAV sound, a SQLite database and plain text laid out by hand as their formats ask.  Each is different for
    /// each seed, and none has a cluster of zeros in it (a blank cluster is how an erased one is told).
    /// </summary>
    static partial class SampleFiles
    {
        static byte[] Noise(int seed, int n)
        {
            var b = new byte[n];
            new Random(seed).NextBytes(b);
            for (int i = 0; i < n; i++)
                if (b[i] == 0) b[i] = 1;
            return b;
        }

        /// <summary>A picture of noise (so it packs badly and the file has some size), saved as <paramref name="format"/>.</summary>
        public static byte[] Picture(ImageFormat format, int seed, int width = 200, int height = 150)
        {
            using (var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                var pixels = Noise(seed, data.Stride * height);
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
                bmp.UnlockBits(data);
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, format);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>A ZIP archive as Office files are: several entries, packed.</summary>
        public static byte[] Zip(int seed, int entries = 4, int entryBytes = 40_000)
        {
            var ms = new MemoryStream();
            using (var package = Package.Open(ms, FileMode.Create))
                for (int k = 0; k < entries; k++)
                {
                    var part = package.CreatePart(new Uri("/part" + k + (k % 2 == 0 ? ".xml" : ".bin"), UriKind.Relative), "application/octet-stream", CompressionOption.Normal);
                    var bytes = k % 2 == 0 ? Text(seed + k, entryBytes) : Noise(seed + k, entryBytes);
                    using (var s = part.GetStream()) s.Write(bytes, 0, bytes.Length);
                }
            return ms.ToArray();
        }

        /// <summary>Lines of words, in UTF-8, with letters beyond ASCII among them.</summary>
        public static byte[] Text(int seed, int bytes)
        {
            string[] words = { "disk", "space", "over", "time", "folder", "scan", "größer", "naïve", "résumé", "file", "tide", "the", "a", "of" };
            var rnd = new Random(seed);
            var sb = new StringBuilder(bytes + 64);
            while (sb.Length < bytes)
            {
                for (int w = 0, n = 6 + rnd.Next(8); w < n; w++) sb.Append(words[rnd.Next(words.Length)]).Append(w + 1 < n ? " " : "");
                sb.Append("\r\n");
            }
            var all = Encoding.UTF8.GetBytes(sb.ToString());
            // cut to length on a line's end, so that no letter is cut in half
            int end = Math.Min(all.Length, bytes);
            while (end > 2 && all[end - 1] != '\n') end--;
            var cut = new byte[end];
            Buffer.BlockCopy(all, 0, cut, 0, end);
            return cut;
        }

        public static byte[] Random(int seed, int bytes) => Noise(seed, bytes);

        /// <summary>A one-page PDF: four objects, the table that says where each begins, and the pointer to that table at the end.</summary>
        public static byte[] Pdf(int seed, int contentBytes = 30_000)
        {
            var ms = new MemoryStream();
            var at = new List<long>();
            void Line(string s) { var b = Encoding.ASCII.GetBytes(s + "\n"); ms.Write(b, 0, b.Length); }
            Line("%PDF-1.4");
            at.Add(ms.Position); Line("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj");
            at.Add(ms.Position); Line("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj");
            at.Add(ms.Position); Line("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>\nendobj");
            at.Add(ms.Position); Line("4 0 obj\n<< /Length " + contentBytes + " >>\nstream");
            var content = Noise(seed, contentBytes);
            ms.Write(content, 0, content.Length);
            Line("\nendstream\nendobj");
            long table = ms.Position;
            Line("xref\n0 5\n0000000000 65535 f ");
            foreach (long a in at) Line(a.ToString("0000000000") + " 00000 n ");
            Line("trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n" + table + "\n%%EOF");
            return ms.ToArray();
        }

        static void Big32(Stream s, long v) { for (int k = 3; k >= 0; k--) s.WriteByte((byte)(v >> (8 * k))); }
        static void Little32(Stream s, long v) { for (int k = 0; k < 4; k++) s.WriteByte((byte)(v >> (8 * k))); }
        static void Ascii(Stream s, string t) { var b = Encoding.ASCII.GetBytes(t); s.Write(b, 0, b.Length); }

        /// <summary>An MP4 film's boxes: what kind it is, its index, and its data.</summary>
        public static byte[] Mp4(int seed, int dataBytes = 200_000)
        {
            var ms = new MemoryStream();
            Big32(ms, 24); Ascii(ms, "ftypisom"); Big32(ms, 0x200); Ascii(ms, "isommp41");
            var index = Noise(seed, 300);
            Big32(ms, 8 + 8 + index.Length); Ascii(ms, "moov"); Big32(ms, 8 + index.Length); Ascii(ms, "mvhd"); ms.Write(index, 0, index.Length);
            var data = Noise(seed + 1, dataBytes);
            Big32(ms, 8 + data.Length); Ascii(ms, "mdat"); ms.Write(data, 0, data.Length);
            return ms.ToArray();
        }

        /// <summary>A WAV sound: the container, the format chunk, the samples.</summary>
        public static byte[] Wav(int seed, int sampleBytes = 60_000)
        {
            var ms = new MemoryStream();
            var samples = Noise(seed, sampleBytes & ~1);
            Ascii(ms, "RIFF"); Little32(ms, 4 + 8 + 16 + 8 + samples.Length); Ascii(ms, "WAVE");
            Ascii(ms, "fmt "); Little32(ms, 16);
            ms.Write(new byte[] { 1, 0, 1, 0, 0x44, 0xAC, 0, 0, 0x88, 0x58, 1, 0, 2, 0, 16, 0 }, 0, 16);   // PCM, mono, 44.1 kHz, 16 bits
            Ascii(ms, "data"); Little32(ms, samples.Length); ms.Write(samples, 0, samples.Length);
            return ms.ToArray();
        }

        /// <summary>A SQLite database's header and pages (the pages hold noise: only the layout is what a check goes by).</summary>
        public static byte[] Sqlite(int seed, int pages = 12)
        {
            const int Page = 4096;
            var b = Noise(seed, pages * Page);
            Array.Clear(b, 0, 100);
            Encoding.ASCII.GetBytes("SQLite format 3\0").CopyTo(b, 0);
            b[16] = Page >> 8; b[17] = 0;
            b[18] = b[19] = 1;
            b[21] = 64; b[22] = 32; b[23] = 32;
            b[27] = 1;                                      // changed once ...
            b[28] = (byte)(pages >> 24); b[29] = (byte)(pages >> 16); b[30] = (byte)(pages >> 8); b[31] = (byte)pages;
            b[95] = 1;                                      // ... and the number of pages is as of that change
            return b;
        }
    }
}
