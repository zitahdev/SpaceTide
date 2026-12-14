using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Spacetide.Cli
{
    /// <summary>Renders the app logo into a multi-resolution .ico (PNG-compressed entries).  Dev tool: --make-icon &lt;file.ico&gt;</summary>
    static class IconMaker
    {
        public static void Make(string output)
        {
            var sizes = new[] { 16, 20, 24, 32, 40, 48, 256 };   // Windows draws the in-between sizes from the 256 px one
            var pngs = new List<byte[]>();
            foreach (int s in sizes) pngs.Add(Render(s));
            using (var fs = File.Create(output))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((ushort)0);
                w.Write((ushort)1);
                w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0);
                    w.Write((byte)0);
                    w.Write((ushort)1);
                    w.Write((ushort)32);
                    w.Write(pngs[i].Length);
                    w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }

        public static void MakePng(string output, int size) => File.WriteAllBytes(output, Render(size));

        static byte[] Render(int size)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                // SpaceTide's mark on the dark theme's tide gradient: aqua to sky, the mark in deep-sea ink
                var grad = new LinearGradientBrush(Color.FromRgb(0x5E, 0xEA, 0xD4), Color.FromRgb(0x38, 0xBD, 0xF8), new Point(0, 0), new Point(1, 1));
                double r = size * 0.24;
                double inset = size <= 24 ? 0 : size * 0.02;
                dc.DrawRoundedRectangle(grad, null, new Rect(inset, inset, size - 2 * inset, size - 2 * inset), r, r);
                var g = (Geometry)Application.Current.FindResource("IcLogo");
                double scale = size * (size <= 24 ? 0.78 : 0.68) / 21.0;
                var tg = new TransformGroup();
                tg.Children.Add(new TranslateTransform(-12, -12));
                tg.Children.Add(new ScaleTransform(scale, scale));
                tg.Children.Add(new TranslateTransform(size / 2.0, size / 2.0));
                dc.PushTransform(tg);
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x04, 0x22, 0x2C)), null, g);
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var straight = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);   // PNG keeps alpha unmultiplied
            var bgra = new byte[size * size * 4];
            straight.CopyPixels(bgra, size * 4, 0);
            return SmallPng(bgra, size, size);
        }

        // ------------------------------------------------------------------ PNG, packed small

        /// <summary>
        /// A PNG of 32-bit pixels, made as small as the format allows without changing a pixel: each row gets the
        /// filter that leaves the smallest numbers to pack, and the packing is the thorough one.  It is the icon in the
        /// program, so every byte here is a byte of the app (the encoder WPF has makes the 256 px image twice as big).
        /// </summary>
        static byte[] SmallPng(byte[] bgra, int width, int height)
        {
            int stride = width * 4;
            var rgba = new byte[bgra.Length];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                rgba[i] = bgra[i + 2];
                rgba[i + 1] = bgra[i + 1];
                rgba[i + 2] = bgra[i];
                rgba[i + 3] = bgra[i + 3];
            }
            var raw = new MemoryStream();
            var best = new byte[stride];
            var trial = new byte[stride];
            for (int y = 0; y < height; y++)
            {
                long bestCost = long.MaxValue;
                int bestFilter = 0;
                for (int f = 0; f < 5; f++)
                {
                    long cost = 0;
                    for (int x = 0; x < stride; x++)
                    {
                        int i = y * stride + x;
                        int a = x >= 4 ? rgba[i - 4] : 0, b = y > 0 ? rgba[i - stride] : 0, c = x >= 4 && y > 0 ? rgba[i - stride - 4] : 0;
                        int predicted = f == 0 ? 0 : f == 1 ? a : f == 2 ? b : f == 3 ? (a + b) / 2 : Paeth(a, b, c);
                        trial[x] = (byte)(rgba[i] - predicted);
                        int signed = (sbyte)trial[x];
                        cost += signed < 0 ? -signed : signed;   // (Math.Abs of sbyte -128 overflows)
                    }
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestFilter = f;
                        Buffer.BlockCopy(trial, 0, best, 0, stride);
                    }
                }
                raw.WriteByte((byte)bestFilter);
                raw.Write(best, 0, stride);
            }
            byte[] scanlines = raw.ToArray();
            var z = new MemoryStream();
            z.WriteByte(0x78);
            z.WriteByte(0xDA);
            using (var d = new DeflateStream(z, CompressionLevel.Optimal, leaveOpen: true)) d.Write(scanlines, 0, scanlines.Length);
            WriteBigEndian(z, Adler32(scanlines));

            var png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
            var header = new MemoryStream();
            WriteBigEndian(header, (uint)width);
            WriteBigEndian(header, (uint)height);
            header.Write(new byte[] { 8, 6, 0, 0, 0 }, 0, 5);   // 8 bits, RGBA, deflate, adaptive filters, no interlace
            Chunk(png, "IHDR", header.ToArray());
            Chunk(png, "IDAT", z.ToArray());
            Chunk(png, "IEND", new byte[0]);
            return png.ToArray();
        }

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        static void Chunk(Stream png, string type, byte[] data)
        {
            WriteBigEndian(png, (uint)data.Length);
            var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
            png.Write(typeBytes, 0, 4);
            png.Write(data, 0, data.Length);
            uint crc = Crc32(Crc32(0xFFFFFFFFu, typeBytes), data) ^ 0xFFFFFFFFu;
            WriteBigEndian(png, crc);
        }

        static void WriteBigEndian(Stream s, uint v)
        {
            s.WriteByte((byte)(v >> 24));
            s.WriteByte((byte)(v >> 16));
            s.WriteByte((byte)(v >> 8));
            s.WriteByte((byte)v);
        }

        static uint Adler32(byte[] data)
        {
            uint a = 1, b = 0;
            foreach (byte x in data)
            {
                a = (a + x) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }

        static uint Crc32(uint crc, byte[] data)
        {
            foreach (byte x in data)
            {
                crc ^= x;
                for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
            return crc;
        }
    }
}
