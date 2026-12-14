using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Spacetide.Cli
{
    // Sound, film, archives, fonts and more, laid out by hand as their formats ask (the contents are noise: a check
    // goes by the layout and the check sums).  The check sums here are worked out bit by bit, not with the tables
    // the checks themselves use.  --check-files tries the same checks on real files of each kind.
    static partial class SampleFiles
    {
        static void Big16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        static void Little16(Stream s, int v) { s.WriteByte((byte)v); s.WriteByte((byte)(v >> 8)); }
        static void Little64(Stream s, long v) { Little32(s, v); Little32(s, v >> 32); }
        static void Put(Stream s, params byte[] b) => s.Write(b, 0, b.Length);
        static void PutNoise(Stream s, int seed, int n) => Put(s, Noise(seed, n));

        /// <summary>A check sum worked out a bit at a time: <paramref name="bits"/> wide, highest bit first.</summary>
        static uint Sum(byte[] b, int at, int n, int bits, uint poly)
        {
            uint crc = 0, top = 1u << (bits - 1), mask = bits == 32 ? 0xFFFFFFFF : (1u << bits) - 1;
            for (int i = at; i < at + n; i++)
            {
                crc ^= (uint)b[i] << (bits - 8);
                for (int k = 0; k < 8; k++) crc = ((crc & top) != 0 ? (crc << 1) ^ poly : crc << 1) & mask;
            }
            return crc;
        }

        /// <summary>The check sum of ZIP, PNG and RAR (lowest bit first), a bit at a time.</summary>
        static uint Sum32(byte[] b, int at, int n)
        {
            uint crc = 0xFFFFFFFF;
            for (int i = at; i < at + n; i++)
            {
                crc ^= b[i];
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
            return ~crc;
        }

        /// <summary>A ZIP archive as a program writes one that cannot go back in its output: each entry's check sum
        /// and lengths come after its data, and nothing in front of the data says how long it is.  With
        /// <paramref name="list"/> false the list of contents at the end is left off.  Every second entry is text.</summary>
        public static byte[] ZipStreamed(int seed, int entries, bool list, out List<byte[]> contents)
        {
            var ms = new MemoryStream();
            var central = new MemoryStream();
            contents = new List<byte[]>();
            for (int k = 0; k < entries; k++)
            {
                var name = Encoding.ASCII.GetBytes("entry" + k + (k % 2 == 0 ? ".txt" : ".bin"));
                var bytes = k % 2 == 0 ? Text(seed + k, 9000) : Noise(seed + k, 6000);
                contents.Add(bytes);
                var packed = new MemoryStream();
                using (var z = new DeflateStream(packed, CompressionLevel.Optimal, true)) z.Write(bytes, 0, bytes.Length);
                long at = ms.Position;
                uint sum = Sum32(bytes, 0, bytes.Length);
                Put(ms, (byte)'P', (byte)'K', 3, 4, 20, 0, 8, 0, 8, 0, 0, 0, 0x21, 0x58); Little32(ms, 0); Little32(ms, 0); Little32(ms, 0);
                Little16(ms, name.Length); Little16(ms, 0); Put(ms, name);
                packed.WriteTo(ms);
                Put(ms, (byte)'P', (byte)'K', 7, 8); Little32(ms, sum); Little32(ms, packed.Length); Little32(ms, bytes.Length);
                Put(central, (byte)'P', (byte)'K', 1, 2, 20, 0, 20, 0, 8, 0, 8, 0, 0, 0, 0x21, 0x58); Little32(central, sum); Little32(central, packed.Length); Little32(central, bytes.Length);
                Little16(central, name.Length); Little16(central, 0); Little16(central, 0); Little16(central, 0); Little16(central, 0); Little32(central, 0); Little32(central, at); Put(central, name);
            }
            if (list)
            {
                long listAt = ms.Position;
                central.WriteTo(ms);
                Put(ms, (byte)'P', (byte)'K', 5, 6, 0, 0, 0, 0); Little16(ms, entries); Little16(ms, entries); Little32(ms, central.Length); Little32(ms, listAt); Little16(ms, 0);
            }
            return ms.ToArray();
        }

        /// <summary>A PNG picture of noise whose rows are not packed at all (the packing format allows that: "stored"
        /// blocks) - so whatever is written over a stretch of it comes out of unpacking as rows, not as an error.</summary>
        public static byte[] PngStored(int seed, int width, int height)
        {
            int row = 1 + width * 3;
            var rows = Noise(seed, row * height);
            for (int y = 0; y < height; y++) rows[y * row] = 0;         // each row begins with how it is filtered: not at all
            var data = new MemoryStream();
            Put(data, 0x78, 0x01);
            for (int at = 0; at < rows.Length; at += 65535)
            {
                int n = Math.Min(65535, rows.Length - at);
                Put(data, (byte)(at + n == rows.Length ? 1 : 0)); Little16(data, n); Little16(data, ~n & 0xFFFF);
                data.Write(rows, at, n);
            }
            uint a = 1, b = 0;
            foreach (byte x in rows) { a = (a + x) % 65521; b = (b + a) % 65521; }
            Big32(data, b << 16 | a);
            var ms = new MemoryStream();
            Put(ms, 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10);
            void Chunk(string name, byte[] body)
            {
                var all = Encoding.ASCII.GetBytes(name).Concat(body).ToArray();
                Big32(ms, body.Length); ms.Write(all, 0, all.Length); Big32(ms, Sum32(all, 0, all.Length));
            }
            var head = new MemoryStream();
            Big32(head, width); Big32(head, height); Put(head, 8, 2, 0, 0, 0);
            Chunk("IHDR", head.ToArray());
            Chunk("IDAT", data.ToArray());
            Chunk("IEND", new byte[0]);
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ sound

        /// <summary>MP3: a tag in front (with the padding such tags end in), frames of 128 kbit/s, a tag at the end.</summary>
        public static byte[] Mp3(int seed, int frames = 120)
        {
            var ms = new MemoryStream();
            Ascii(ms, "ID3"); Put(ms, 3, 0, 0, 0, 0, 0x40, 0);         // 8,192 bytes of tag
            PutNoise(ms, seed, 2000); Put(ms, new byte[6192]);
            for (int f = 0; f < frames; f++)
            {
                int pad = f % 3 == 0 ? 1 : 0;
                Put(ms, 0xFF, 0xFB, (byte)(0x90 | pad << 1), 0x64);
                PutNoise(ms, seed + f + 1, 413 + pad);
            }
            Ascii(ms, "TAG"); PutNoise(ms, seed, 125);
            return ms.ToArray();
        }

        /// <summary>AAC as it is kept in a file of its own: frames that each say their length.</summary>
        public static byte[] Aac(int seed, int frames = 150)
        {
            var ms = new MemoryStream();
            for (int f = 0; f < frames; f++)
            {
                int size = 280 + f % 60;
                Put(ms, 0xFF, 0xF1, 0x50, (byte)(0x80 | size >> 11), (byte)(size >> 3), (byte)((size & 7) << 5 | 0x1F), 0xFC);
                PutNoise(ms, seed + f, size - 7);
            }
            return ms.ToArray();
        }

        /// <summary>FLAC: the description of the sound, then frames, each with a numbered header (which has a check
        /// sum of its own) and a check sum of the whole frame at its end.  The frames are real ones - one channel,
        /// 256 samples of 16 bits each, kept as they are ("verbatim") - so that a player's way through a frame ends
        /// where the frame does.</summary>
        public static byte[] Flac(int seed, int frames = 150)
        {
            var ms = new MemoryStream();
            Ascii(ms, "fLaC"); Put(ms, 0x80, 0, 0, 34);
            Put(ms, 0x01, 0, 0x01, 0, 0, 0, 0, 0, 0, 0, 0x0A, 0xC4, 0x40, 0xF0); Big32(ms, frames * 256); PutNoise(ms, seed, 16);
            for (int f = 0; f < frames; f++)
            {
                var frame = new MemoryStream();
                Put(frame, 0xFF, 0xF8, 0x69, 0x08);
                if (f < 128) frame.WriteByte((byte)f); else Put(frame, (byte)(0xC0 | f >> 6), (byte)(0x80 | f & 0x3F));
                frame.WriteByte(255);       // 256 samples in the frame
                var head = frame.ToArray();
                frame.WriteByte((byte)Sum(head, 0, head.Length, 8, 0x07));
                frame.WriteByte(0x02);      // the channel's samples follow as they are
                PutNoise(frame, seed + f, 512);
                var all = frame.ToArray();
                ms.Write(all, 0, all.Length);
                Big16(ms, (int)Sum(all, 0, all.Length, 16, 0x8005));
            }
            return ms.ToArray();
        }

        /// <summary>Ogg: pages that each carry a check sum of all of the page.</summary>
        public static byte[] Ogg(int seed, int pages = 60)
        {
            var ms = new MemoryStream();
            for (int p = 0; p < pages; p++)
            {
                var page = new MemoryStream();
                Ascii(page, "OggS"); Put(page, 0, (byte)(p == 0 ? 2 : p == pages - 1 ? 4 : 0));
                Little64(page, p * 960L); Little32(page, 0x1234); Little32(page, p); Little32(page, 0);
                int last = 100 + p % 100;
                Put(page, 5, 255, 255, 255, 255, (byte)last);
                PutNoise(page, seed + p, 4 * 255 + last);
                var b = page.ToArray();
                uint sum = Sum(b, 0, b.Length, 32, 0x04C11DB7);
                b[22] = (byte)sum; b[23] = (byte)(sum >> 8); b[24] = (byte)(sum >> 16); b[25] = (byte)(sum >> 24);
                ms.Write(b, 0, b.Length);
            }
            return ms.ToArray();
        }

        /// <summary>AIFF: one container, a chunk that describes the sound, a chunk of samples.</summary>
        public static byte[] Aiff(int seed, int sampleBytes = 60_000)
        {
            var ms = new MemoryStream();
            Ascii(ms, "FORM"); Big32(ms, 4 + 8 + 18 + 8 + sampleBytes); Ascii(ms, "AIFF");
            Ascii(ms, "COMM"); Big32(ms, 18); PutNoise(ms, seed, 18);
            Ascii(ms, "SSND"); Big32(ms, sampleBytes); PutNoise(ms, seed + 1, sampleBytes);
            return ms.ToArray();
        }

        /// <summary>MIDI: a header that says how many tracks follow, and the tracks.</summary>
        public static byte[] Midi(int seed, int tracks = 3)
        {
            var ms = new MemoryStream();
            Ascii(ms, "MThd"); Big32(ms, 6); Big16(ms, 1); Big16(ms, tracks); Big16(ms, 96);
            for (int t = 0; t < tracks; t++)
            {
                Ascii(ms, "MTrk"); Big32(ms, 7000); PutNoise(ms, seed + t, 7000);
            }
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ film

        /// <summary>A number as Matroska writes lengths: the first bits say how many bytes it has.</summary>
        static void Ebml(Stream s, long v, int bytes)
        {
            for (int k = bytes - 1; k >= 0; k--) s.WriteByte((byte)((byte)(v >> (8 * k)) | (k == bytes - 1 ? 0x80 >> (bytes - 1) : 0)));
        }

        /// <summary>Matroska: a header, then the film - a description and clusters, each a row of blocks.</summary>
        public static byte[] Mkv(int seed, int clusters = 6, bool sizes = true, bool tracks = false)
        {
            var film = new MemoryStream();
            if (tracks) { Put(film, 0x11, 0x4D, 0x9B, 0x74); Ebml(film, 30, 1); PutNoise(film, seed + 5, 30); }       // the list of where things are
            Put(film, 0x15, 0x49, 0xA9, 0x66); Ebml(film, 40, 1); PutNoise(film, seed, 40);
            if (tracks) { Put(film, 0x16, 0x54, 0xAE, 0x6B); Ebml(film, 60, 1); PutNoise(film, seed + 6, 60); }       // the tracks
            for (int c = 0; c < clusters; c++)
            {
                var cluster = new MemoryStream();
                Put(cluster, 0xE7, 0x81, (byte)c);
                for (int b = 0; b < 12; b++)
                {
                    int size = 600 + (b * 37 + c * 11) % 300;
                    cluster.WriteByte(0xA3); Ebml(cluster, size, 2); PutNoise(cluster, seed + c * 100 + b, size);
                }
                Put(film, 0x1F, 0x43, 0xB6, 0x75);
                if (sizes) Ebml(film, cluster.Length, 4); else Put(film, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);    // "not known": as a recording is written
                cluster.WriteTo(film);
            }
            var ms = new MemoryStream();
            Put(ms, 0x1A, 0x45, 0xDF, 0xA3); Ebml(ms, 11, 1); Put(ms, 0x42, 0x82, 0x88); Ascii(ms, "matroska");
            Put(ms, 0x18, 0x53, 0x80, 0x67);
            if (sizes) Ebml(ms, film.Length, 8); else Put(ms, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);
            film.WriteTo(ms);
            return ms.ToArray();
        }

        static readonly byte[] AsfEnd = { 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C };

        /// <summary>Windows Media: a header that names the packet size (and, with <paramref name="film"/>, a
        /// stream of pictures), the packets, an index.</summary>
        public static byte[] Asf(int seed, int packets = 80, int packet = 1000, bool film = false)
        {
            var ms = new MemoryStream();
            Put(ms, 0x30, 0x26, 0xB2, 0x75); Put(ms, AsfEnd); Little64(ms, 30 + 104 + (film ? 78 : 0)); Little32(ms, film ? 2 : 1); Put(ms, 1, 2);
            Put(ms, 0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11, 0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65); Little64(ms, 104);
            PutNoise(ms, seed, 16); Little64(ms, 0); Little64(ms, 0); Little64(ms, packets); Little64(ms, 0); Little64(ms, 0); Little64(ms, 0);
            Little32(ms, 2); Little32(ms, packet); Little32(ms, packet); Little32(ms, 128000);
            if (film)
            {
                // what one of its streams is: pictures
                Put(ms, 0x91, 0x07, 0xDC, 0xB7, 0xB7, 0xA9, 0xCF, 0x11, 0x8E, 0xE6, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65); Little64(ms, 78);
                Put(ms, 0xC0, 0xEF, 0x19, 0xBC, 0x4D, 0x5B, 0xCF, 0x11, 0xA8, 0xFD, 0x00, 0x80, 0x5F, 0x5C, 0x44, 0x2B);
                Put(ms, new byte[38]);
            }
            Put(ms, 0x36, 0x26, 0xB2, 0x75); Put(ms, AsfEnd); Little64(ms, 50 + (long)packets * packet); PutNoise(ms, seed, 16); Little64(ms, packets); Put(ms, 1, 1);
            for (int p = 0; p < packets; p++)
            {
                Put(ms, 0x82, 0, 0); PutNoise(ms, seed + p, packet - 3);
            }
            Put(ms, 0x90, 0x08, 0x00, 0x33, 0xB1, 0xE5, 0xCF, 0x11, 0x89, 0xF4, 0x00, 0xA0, 0xC9, 0x03, 0x49, 0xCB); Little64(ms, 24 + 600); PutNoise(ms, seed, 600);
            var file = ms.ToArray();
            for (int i = 0; i < 8; i++) file[30 + 40 + i] = (byte)((long)file.Length >> (8 * i));       // (the header's "this file is so long")
            return file;
        }

        /// <summary>An MPEG transport stream: packets of 188 bytes.</summary>
        public static byte[] Ts(int seed, int packets = 400)
        {
            var b = Noise(seed, packets * 188);
            for (int p = 0; p < packets; p++) b[p * 188] = 0x47;
            return b;
        }

        /// <summary>An MPEG program stream: packs, each with a packet of film in it, and the end mark.</summary>
        public static byte[] Mpg(int seed, int packs = 60)
        {
            var ms = new MemoryStream();
            for (int p = 0; p < packs; p++)
            {
                Put(ms, 0, 0, 1, 0xBA, 0x44, 0, 4, 0, 4, 1, 1, 0x89, 0xC3, 0xF8);
                Put(ms, 0, 0, 1, 0xE0); Big16(ms, 1000); PutNoise(ms, seed + p, 1000);
            }
            Put(ms, 0, 0, 1, 0xB9);
            return ms.ToArray();
        }

        /// <summary>Flash video: a header and tags of picture and sound.</summary>
        public static byte[] Flv(int seed, int tags = 90)
        {
            var ms = new MemoryStream();
            Ascii(ms, "FLV"); Put(ms, 1, 5, 0, 0, 0, 9, 0, 0, 0, 0);
            for (int t = 0; t < tags; t++)
            {
                int size = 700 + t % 200;
                Put(ms, (byte)(t % 3 == 0 ? 8 : 9), 0, (byte)(size >> 8), (byte)size, 0, 0, (byte)t, 0, 0, 0, 0);
                PutNoise(ms, seed + t, size);
                Big32(ms, 11 + size);
            }
            return ms.ToArray();
        }

        /// <summary>An AVI film: a header list, the list of frames - each a chunk that says its length - and an index.</summary>
        public static byte[] Avi(int seed, int frames = 60)
        {
            var movi = new MemoryStream();
            Ascii(movi, "movi");
            for (int f = 0; f < frames; f++)
            {
                int size = 600 + (f * 53) % 300 & ~1;
                Ascii(movi, f % 4 == 3 ? "01wb" : "00dc"); Little32(movi, size); PutNoise(movi, seed + f, size);
            }
            var ms = new MemoryStream();
            Ascii(ms, "RIFF"); Little32(ms, 4 + 8 + 4 + 200 + 8 + movi.Length + 8 + 320); Ascii(ms, "AVI ");
            Ascii(ms, "LIST"); Little32(ms, 4 + 200); Ascii(ms, "hdrl"); PutNoise(ms, seed, 200);
            Ascii(ms, "LIST"); Little32(ms, movi.Length); movi.WriteTo(ms);
            Ascii(ms, "idx1"); Little32(ms, 320); PutNoise(ms, seed + 1, 320);
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ pictures

        /// <summary>A TIFF with one strip of <paramref name="stripBytes"/> bytes, which its list says is
        /// <paramref name="saidBytes"/> long.</summary>
        public static byte[] Tiff(int seed, int stripBytes, int saidBytes)
        {
            var ms = new MemoryStream();
            Put(ms, 0x49, 0x49, 0x2A, 0); Little32(ms, 8);
            Little16(ms, 4);
            void Field(int tag, int type, int value) { Little16(ms, tag); Little16(ms, type); Little32(ms, 1); Little32(ms, value); }
            Field(0x100, 4, 64); Field(0x101, 4, 64); Field(0x111, 4, 8 + 2 + 4 * 12 + 4); Field(0x117, 4, saidBytes);
            Little32(ms, 0);
            PutNoise(ms, seed, stripBytes);
            return ms.ToArray();
        }

        /// <summary>An icon with one picture (a PNG, as large icons are).</summary>
        public static byte[] Ico(int seed)
        {
            var picture = Picture(System.Drawing.Imaging.ImageFormat.Png, seed, 96, 96);
            var ms = new MemoryStream();
            Put(ms, 0, 0, 1, 0, 1, 0, 96, 96, 0, 0, 1, 0, 32, 0); Little32(ms, picture.Length); Little32(ms, 22);
            Put(ms, picture);
            return ms.ToArray();
        }

        /// <summary>Photoshop: a header, three empty sections, the picture unpacked.</summary>
        public static byte[] Psd(int seed, int width = 120, int height = 90)
        {
            var ms = new MemoryStream();
            Ascii(ms, "8BPS"); Big16(ms, 1); Put(ms, new byte[6]); Big16(ms, 3); Big32(ms, height); Big32(ms, width); Big16(ms, 8); Big16(ms, 3);
            Big32(ms, 0); Big32(ms, 0); Big32(ms, 0); Big16(ms, 0);
            PutNoise(ms, seed, 3 * width * height);
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ archives

        /// <summary>GZIP, packed by .NET.</summary>
        public static byte[] Gzip(int seed, int bytes = 80_000)
        {
            var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionMode.Compress, true))
            {
                var half = Noise(seed, bytes / 2);
                gz.Write(half, 0, half.Length);
                var text = Text(seed, bytes / 2);
                gz.Write(text, 0, text.Length);
            }
            return ms.ToArray();
        }

        static void RarNumber(Stream s, long v)
        {
            for (; v >= 0x80; v >>= 7) s.WriteByte((byte)(v | 0x80));
            s.WriteByte((byte)v);
        }

        /// <summary>RAR (version 5): the archive's header, a file with its packed contents behind it, the end block -
        /// each block with a check sum of its header.</summary>
        public static byte[] Rar(int seed, int dataBytes = 50_000)
        {
            var ms = new MemoryStream();
            Ascii(ms, "Rar!"); Put(ms, 0x1A, 0x07, 0x01, 0x00);
            void Block(int type, int data, int fill)
            {
                var head = new MemoryStream();
                RarNumber(head, type); RarNumber(head, data > 0 ? 2 : 0);
                if (data > 0) RarNumber(head, data);
                PutNoise(head, seed + type, fill);
                var sized = new MemoryStream();
                RarNumber(sized, head.Length);
                head.WriteTo(sized);
                var b = sized.ToArray();
                Little32(ms, Sum32(b, 0, b.Length));
                Put(ms, b);
                if (data > 0) PutNoise(ms, seed + 7, data);
            }
            Block(1, 0, 6);
            Block(2, dataBytes, 40);
            Block(5, 0, 1);
            return ms.ToArray();
        }

        /// <summary>RAR as versions before 5 wrote it.</summary>
        public static byte[] RarOld(int seed, int dataBytes = 50_000)
        {
            var ms = new MemoryStream();
            Ascii(ms, "Rar!"); Put(ms, 0x1A, 0x07, 0x00);
            void Block(byte type, int flags, byte[] rest)
            {
                var b = new byte[7 + rest.Length];
                b[2] = type; b[3] = (byte)flags; b[4] = (byte)(flags >> 8); b[5] = (byte)b.Length; b[6] = (byte)(b.Length >> 8);
                rest.CopyTo(b, 7);
                uint sum = Sum32(b, 2, b.Length - 2);
                b[0] = (byte)sum; b[1] = (byte)(sum >> 8);
                Put(ms, b);
            }
            Block(0x73, 0, new byte[6]);
            var file = new MemoryStream();
            Little32(file, dataBytes); Little32(file, dataBytes); Put(file, 2); PutNoise(file, seed, 4); Little32(file, 0x5A21_0000); Put(file, 29, 0x30); Little16(file, 8); Little32(file, 0x20);
            Ascii(file, "file.bin");
            Block(0x74, 0x8000, file.ToArray());
            PutNoise(ms, seed + 1, dataBytes);
            Block(0x7B, 0x4000, new byte[0]);
            return ms.ToArray();
        }

        static uint CabSum(byte[] b, int at, int n, uint seed)
        {
            uint sum = seed;
            int i = at;
            for (; i + 4 <= at + n; i += 4) sum ^= (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);
            int left = at + n - i;
            if (left == 3) sum ^= (uint)(b[i] << 16 | b[i + 1] << 8 | b[i + 2]);
            if (left == 2) sum ^= (uint)(b[i] << 8 | b[i + 1]);
            if (left == 1) sum ^= b[i];
            return sum;
        }

        /// <summary>A Windows cabinet with one file, stored unpacked in blocks that each carry a check sum.</summary>
        public static byte[] Cab(int seed, int blocks = 4, int blockBytes = 9001)
        {
            var name = Encoding.ASCII.GetBytes("file.bin\0");
            int files = 36 + 8, data = files + 16 + name.Length, total = data + blocks * (8 + blockBytes);
            var ms = new MemoryStream();
            Ascii(ms, "MSCF"); Little32(ms, 0); Little32(ms, total); Little32(ms, 0); Little32(ms, files); Little32(ms, 0);
            Put(ms, 3, 1); Little16(ms, 1); Little16(ms, 1); Little16(ms, 0); Little16(ms, 0x1234); Little16(ms, 0);
            Little32(ms, data); Little16(ms, blocks); Little16(ms, 0);
            Little32(ms, blocks * blockBytes); Little32(ms, 0); Little16(ms, 0); Little16(ms, 0x5A21); Little16(ms, 0); Little16(ms, 0x20); Put(ms, name);
            for (int k = 0; k < blocks; k++)
            {
                var block = new byte[8 + blockBytes];
                block[4] = block[6] = (byte)blockBytes; block[5] = block[7] = (byte)(blockBytes >> 8);
                Noise(seed + k, blockBytes).CopyTo(block, 8);
                uint sum = CabSum(block, 4, 4, CabSum(block, 8, blockBytes, 0));
                block[0] = (byte)sum; block[1] = (byte)(sum >> 8); block[2] = (byte)(sum >> 16); block[3] = (byte)(sum >> 24);
                Put(ms, block);
            }
            return ms.ToArray();
        }

        /// <summary>A disc image: 32 KB before the description of the disc, which says how many blocks it has.</summary>
        public static byte[] Iso(int seed, int blocks = 40)
        {
            var b = Noise(seed, blocks * 2048);
            Array.Clear(b, 0x8000, 2048);
            b[0x8000] = 1; Encoding.ASCII.GetBytes("CD001").CopyTo(b, 0x8001); b[0x8006] = 1;
            b[0x8000 + 80] = (byte)blocks; b[0x8000 + 87] = (byte)blocks;
            b[0x8000 + 129] = 8; b[0x8000 + 130] = 8;
            return b;
        }

        // ------------------------------------------------------------------ fonts

        /// <summary>A font: a list of tables, each with a check sum of its contents.</summary>
        public static byte[] Font(int seed)
        {
            string[] tags = { "cmap", "glyf", "head" };
            int[] sizes = { 1001, 30_002, 54 };
            var ms = new MemoryStream();
            Put(ms, 0, 1, 0, 0); Big16(ms, tags.Length); Big16(ms, 32); Big16(ms, 1); Big16(ms, 16);
            int at = 12 + 16 * tags.Length;
            var tables = new List<byte[]>();
            for (int t = 0; t < tags.Length; t++)
            {
                var table = new byte[(sizes[t] + 3) & ~3];
                Noise(seed + t, sizes[t]).CopyTo(table, 0);
                uint sum = 0;
                for (int i = 0; i < table.Length; i += 4)
                    if (!(tags[t] == "head" && i == 8)) sum += (uint)(table[i] << 24 | table[i + 1] << 16 | table[i + 2] << 8 | table[i + 3]);
                Ascii(ms, tags[t]); Big32(ms, sum); Big32(ms, at); Big32(ms, sizes[t]);
                tables.Add(table);
                at += table.Length;
            }
            foreach (var table in tables) Put(ms, table);
            return ms.ToArray();
        }
    }
}
