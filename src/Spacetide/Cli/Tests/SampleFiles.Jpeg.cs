using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Spacetide.Cli
{
    // A JPEG written here from scratch, the way a camera writes one (one pass), with what Windows' own encoder does
    // not offer: restart marks, and colour kept at full or at half size.  Windows' decoder is what reads it back in
    // the tests - so neither the writing nor the reading is done by the code that is being tested.
    static partial class SampleFiles
    {
        sealed class JpegBits
        {
            public readonly MemoryStream To = new MemoryStream();
            int _acc, _bits;

            public void Put(int value, int bits)
            {
                _acc = _acc << bits | (value & ((1 << bits) - 1));
                _bits += bits;
                while (_bits >= 8)
                {
                    byte b = (byte)(_acc >> (_bits - 8));
                    _bits -= 8;
                    To.WriteByte(b);
                    if (b == 0xFF) To.WriteByte(0);
                }
                _acc &= (1 << _bits) - 1;
            }

            public void Align()
            {
                if (_bits > 0) Put((1 << (8 - _bits)) - 1, 8 - _bits);
            }
        }

        /// <summary>The order in which the 64 numbers of a block are written: by diagonals, from the top left.</summary>
        static int[] ZigZag()
        {
            var order = new int[64];
            int x = 0, y = 0;
            for (int i = 0; i < 64; i++)
            {
                order[i] = y * 8 + x;
                if (((x + y) & 1) == 0)
                {
                    if (x == 7) y++; else if (y == 0) x++; else { x++; y--; }
                }
                else
                {
                    if (y == 7) x++; else if (x == 0) y++; else { x--; y++; }
                }
            }
            return order;
        }

        /// <summary>
        /// A colour picture of soft waves with a little grain, as a JPEG.  <paramref name="restart"/>: a restart mark
        /// after every so many units (0: none).  <paramref name="half"/>: colour at half size, as cameras keep it (a
        /// unit is then 16 by 16 pixels), else at full size (8 by 8).  <paramref name="uneven"/>: the grain grows
        /// from top to bottom, so that the lower part of the picture takes several times the bytes of the upper.
        /// <para>Two ways to write a picture that is NOT right, for the check to find: <paramref name="spoil"/> -
        /// in this unit, a block is given more than its 64 numbers (and nothing else is wrong with the file);
        /// <paramref name="extra"/> - so many more units are written than the picture holds.</para>
        /// <paramref name="flatFrom"/>: from this row down the picture is flat grey, which packs to zeros.
        /// </summary>
        public static byte[] Jpeg(int seed, int width = 160, int height = 120, int restart = 0, bool half = true, bool uneven = false, int spoil = -1, int extra = 0, int flatFrom = int.MaxValue)
        {
            const int Q = 6;
            int f = half ? 2 : 1, unit = 8 * f, across = (width + unit - 1) / unit, down = (height + unit - 1) / unit;
            var rnd = new Random(seed);
            var grain = new byte[across * unit * down * unit];
            rnd.NextBytes(grain);
            // what the picture is at a pixel, for each of its three parts (brightness, and two of colour)
            double Value(int part, int x, int y) =>
                y >= flatFrom ? 128 :       // (from this row down the picture is one flat grey: it packs to nothing but zeros)
                part == 0 ? 128 + 70 * Math.Sin(x / 17.0 + seed) * Math.Cos(y / 13.0) + (uneven ? (grain[y * across * unit + x] % 61 - 30) * y / (down * unit) : grain[y * across * unit + x] % 13 - 6)
              : part == 1 ? 128 + 60 * Math.Sin(y / 23.0 + seed) : 128 + 60 * Math.Cos(x / 29.0 + seed);

            var ms = new MemoryStream();
            void Seg(int mark, params byte[] b) { ms.WriteByte(0xFF); ms.WriteByte((byte)mark); Big16(ms, b.Length + 2); ms.Write(b, 0, b.Length); }
            Put(ms, 0xFF, 0xD8);
            Seg(0xE0, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0);
            var q = new byte[65];
            for (int i = 1; i < 65; i++) q[i] = Q;
            Seg(0xDB, q);
            Seg(0xC0, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, (byte)(f << 4 | f), 0, 2, 0x11, 0, 3, 0x11, 0);
            // two tables, the plainest there can be: twelve codes of four bits for the first number of a block, and
            // one code of eight bits for every "so many zeros, then a number of so many bits"
            var ac = new List<byte> { 0x00, 0xF0 };
            for (int run = 0; run < 16; run++)
                for (int size = 1; size <= 10; size++) ac.Add((byte)(run << 4 | size));
            var t = new List<byte> { 0x00, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            for (int i = 0; i < 12; i++) t.Add((byte)i);
            t.Add(0x10);
            for (int l = 1; l <= 16; l++) t.Add((byte)(l == 8 ? ac.Count : 0));
            t.AddRange(ac);
            Seg(0xC4, t.ToArray());
            if (restart > 0) Seg(0xDD, (byte)(restart >> 8), (byte)restart);
            Seg(0xDA, 3, 1, 0x00, 2, 0x00, 3, 0x00, 0, 63, 0);

            var zig = ZigZag();
            var cos = new double[8, 8];
            for (int x = 0; x < 8; x++)
                for (int u = 0; u < 8; u++) cos[x, u] = Math.Cos((2 * x + 1) * u * Math.PI / 16);
            var bits = new JpegBits();
            var pred = new int[3];
            var block = new double[64];
            var coef = new int[64];
            bool spoilt = false;
            void Block(int part, int bx, int by)       // the block whose top left pixel (of this part) is bx, by
            {
                int step = part == 0 ? 1 : f;
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++) block[y * 8 + x] = Value(part, Math.Min((bx + x) * step, across * unit - 1), Math.Min((by + y) * step, down * unit - 1)) - 128;
                for (int v = 0; v < 8; v++)
                    for (int u = 0; u < 8; u++)
                    {
                        double sum = 0;
                        for (int y = 0; y < 8; y++)
                            for (int x = 0; x < 8; x++) sum += block[y * 8 + x] * cos[x, u] * cos[y, v];
                        sum *= 0.25 * (u == 0 ? Math.Sqrt(0.5) : 1) * (v == 0 ? Math.Sqrt(0.5) : 1);
                        coef[v * 8 + u] = (int)Math.Round(sum / Q);
                    }
                void Number(int value, int size) => bits.Put(value >= 0 ? value : value + (1 << size) - 1, size);
                int Size(int value) { int n = 0; for (int a = Math.Abs(value); a > 0; a >>= 1) n++; return n; }
                int diff = coef[0] - pred[part], s = Size(diff);
                pred[part] = coef[0];
                bits.Put(s, 4);
                if (s > 0) Number(diff, s);
                if (spoilt)
                {
                    // four times "fifteen zeros, then a number": 64 numbers after the first one, where 63 fit - and no end mark of the block
                    for (int k = 0; k < 4; k++) { bits.Put(2 + 15 * 10, 8); bits.Put(1, 1); }
                    spoilt = false;
                    return;
                }
                int zeros = 0;
                for (int k = 1; k < 64; k++)
                {
                    int c = coef[zig[k]];
                    if (c == 0) { zeros++; continue; }
                    for (; zeros > 15; zeros -= 16) bits.Put(1, 8);                     // sixteen zeros
                    int size = Size(c);
                    bits.Put(2 + zeros * 10 + size - 1, 8);
                    Number(c, size);
                    zeros = 0;
                }
                if (zeros > 0) bits.Put(0, 8);                                           // the rest of the block is zeros
            }
            for (int u = 0, marks = 0; u < across * down + extra; u++)
            {
                if (restart > 0 && u > 0 && u % restart == 0)
                {
                    bits.Align();
                    Put(bits.To, 0xFF, (byte)(0xD0 + (marks++ & 7)));
                    Array.Clear(pred, 0, 3);
                }
                int ux = u % across, uy = Math.Min(u / across, down - 1);
                spoilt = u == spoil;
                for (int by = 0; by < f; by++)
                    for (int bx = 0; bx < f; bx++) Block(0, (ux * f + bx) * 8, (uy * f + by) * 8);
                Block(1, ux * 8, uy * 8);
                Block(2, ux * 8, uy * 8);
            }
            bits.Align();
            bits.To.WriteTo(ms);
            Put(ms, 0xFF, 0xD9);
            return ms.ToArray();
        }

        /// <summary>The pixels of a picture as Windows' own decoder reads it (blue, green, red for each, row after
        /// row); null when it does not take the file for a picture.</summary>
        public static byte[] Pixels(byte[] file, out int width, out int height)
        {
            width = height = 0;
            try
            {
                using (var ms = new MemoryStream(file))
                using (var bmp = new Bitmap(ms))
                {
                    width = bmp.Width;
                    height = bmp.Height;
                    var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    var all = new byte[width * height * 3];
                    for (int y = 0; y < height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, all, y * width * 3, width * 3);
                    bmp.UnlockBits(data);
                    return all;
                }
            }
            catch (ArgumentException) { return null; }
            catch (ExternalException) { return null; }
        }
    }
}
