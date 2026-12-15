using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    public sealed partial class TreemapChart
    {
        // Distance from the light in surface-normal space. Siblings share their parents' ridges, so a highlight
        // can cross many files. Only the slope changes at their shared edge.
        static readonly byte[] Glow = MakeGlow();

        static byte[] MakeGlow()
        {
            var field = new byte[16384];
            for (int i = 0; i < field.Length; i++)
            {
                double distance = i / 64.0, highlight = 1 + 2.8 * distance;
                field[i] = (byte)(42 + 130 / (1 + 0.33 * distance) + 83 / (highlight * highlight));
            }
            return field;
        }

        static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;

#if TESTS
        internal int[] TilePixels()
        {
            var pixels = new int[_bmp.PixelWidth * _bmp.PixelHeight];
            _bmp.CopyPixels(pixels, _bmp.PixelWidth * 4, 0);
            return pixels;
        }
#endif

        static double Strength(GradientStrength strength) =>
            strength == GradientStrength.Soft ? 0.35 : strength == GradientStrength.Medium ? 0.65 : 1;

        static int[] GlowRamp(uint colour, double strength, double brightness)
        {
            var ramp = new int[256];
            for (int i = 0; i < ramp.Length; i++)
                ramp[i] = (int)Visuals.Shade(colour, Math.Max(-1, Math.Min(1, (i - 162) * strength / (i < 162 ? 217 : 118) + brightness)));
            return ramp;
        }

        // The editable colour chips in Settings use the same lighting as the full-sized tiles.
        internal static unsafe BitmapSource Swatch(uint colour, ChartAppearance appearance)
        {
            const int w = 40, h = 32;
            var pixels = new int[w * h];
            double strength = Strength(appearance.Strength);
            var light = Settings.Current.TreemapLight;
            fixed (int* buf = pixels)
            {
                if (appearance.Gradient == TileGradient.Flat) FillRect(buf, w, 0, 0, w, h, (int)Visuals.Shade(colour, light.BrightnessShade));
                else
                {
                    var tile = new Rc { Color = colour };
                    AddRidge(0, w, light.RidgeHeight, ref tile.S1x, ref tile.S2x);
                    AddRidge(0, h, light.RidgeHeight, ref tile.S1y, ref tile.S2y);
                    if (appearance.Gradient == TileGradient.Glow)
                        DrawGlow(buf, w, 0, 0, w, h, tile, 1, 1, GlowRamp(colour, strength, light.BrightnessShade), light.GlowLightX, light.GlowLightY);
                    else DrawCushion(buf, w, 0, 0, w, h, tile, 1, 1, strength, light);
                }
            }
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>Below this many pixels a treemap is painted on the window's thread; starting threads would cost more.</summary>
        const int PaintAlone = 65536;
        /// <summary>The fewest rows a core is given to paint.</summary>
        const int BandRows = 32;

        struct PaintTile
        {
            public int Index, X0, Y0, X1, Y1;
            public int Ramp;
        }

        /// <summary>What every band of rows paints with: worked out once, then only read.</summary>
        sealed class PaintJob
        {
            public IntPtr Buffer;
            public int Stride, Width, Height, Background;
            public double Sx, Sy, Strength, Brightness;
            public bool Flat, ShowNames;
            public TreemapLighting Light;
            public NativeScratch<PaintTile> Tiles;
            public List<int[]> Ramps;
            public int TileCount;
            public uint[] Labels;                   // the colour under each name, read once its tile is painted
            public bool[] Labelled;
        }

        /// <summary>
        /// Every tile is shaded pixel by pixel, which on one core took 30 to 50 ms for a chart of a few hundred
        /// thousand pixels, at every folder the chart is given. Each core paints a band of rows of its own, every tile in
        /// the same order as before but only the rows of its band, so each pixel - a tile's edge shared with the next
        /// included - and the colour read under each name come out exactly as they did.
        /// </summary>
        void Rasterize()
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            int pw = Math.Max(1, (int)Math.Round(ActualWidth * sx)), ph = Math.Max(1, (int)Math.Round(ActualHeight * sy));
            var appearance = Settings.Current.Treemap;
            var light = Settings.Current.TreemapLight;
            bool gaps = appearance.Gradient == TileGradient.Flat || light.Grid;
            bool glow = appearance.Gradient == TileGradient.Glow;
            double strength = Strength(appearance.Strength), brightness = light.BrightnessShade;
            var ramps = glow ? new Dictionary<uint, int>() : null;
            var palette = glow ? new List<int[]> { null } : null;
            // Pre-compute scaled integer pixel bounds and glow ramps once instead of repeating per band thread.
            // Painting finishes before returning. Return its largest temporary array immediately.
            using var storage = new NativeScratch<PaintTile>(_rects.Count, preferFileBacked: true);
            var tiles = storage;
            int tileCount = 0;
            for (int i = 0; i < _rects.Count; i++)
            {
                var rc = _rects[i];
                int x0 = Clamp((int)Math.Round(rc.X * sx), 0, pw), x1 = Clamp((int)Math.Round((rc.X + rc.W) * sx), 0, pw);
                int y0 = Clamp((int)Math.Round(rc.Y * sy), 0, ph), y1 = Clamp((int)Math.Round((rc.Y + rc.H) * sy), 0, ph);
                if (x1 <= x0 || y1 <= y0) continue;
                if (!rc.Leaf)
                {
                    if (rc.After == i + 1)
                        tiles[tileCount++] = new PaintTile { Index = i, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1 };
                    continue;
                }
                if (gaps)
                {
                    if (x1 - x0 >= 3) x1--;
                    if (y1 - y0 >= 3) y1--;
                }
                int ramp = 0;
                if (ramps != null && !rc.Unshaded)
                {
                    if (!ramps.TryGetValue(rc.Color, out ramp))
                    {
                        ramps[rc.Color] = ramp = palette.Count;
                        palette.Add(GlowRamp(rc.Color, strength, brightness));
                    }
                }
                tiles[tileCount++] = new PaintTile { Index = i, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Ramp = ramp };
            }
            var job = new PaintJob
            {
                Width = pw, Height = ph, Sx = sx, Sy = sy, Light = light,
                Strength = strength, Brightness = brightness,
                Flat = appearance.Gradient == TileGradient.Flat,
                ShowNames = ShowNames,
                Background = (int)(light.Grid && light.GridColour != 0 ? light.GridColour : Background),
                Tiles = tiles, Ramps = palette,
                TileCount = tileCount,
                Labels = new uint[_rects.Count],
                Labelled = new bool[_rects.Count],
            };
            // Locking a bitmap waits until the window's render thread has taken the last picture painted into it, a frame
            // or more (40 ms a folder, measured offscreen). Two take turns: the one on show is left to the render thread
            // and the other, given to it a picture earlier, is painted; only when both are still held is one made.
            bool Free(WriteableBitmap bitmap) => bitmap != null && bitmap.PixelWidth == pw && bitmap.PixelHeight == ph &&
                                                 bitmap.TryLock(new Duration(TimeSpan.Zero));
            if (!Free(_bmp))
            {
                (_bmp, _spare) = (_spare, _bmp);
                if (!Free(_bmp))
                {
                    _bmp = new WriteableBitmap(pw, ph, 96 * sx, 96 * sy, PixelFormats.Bgr32, null);
                    _bmp.Lock();
                }
            }
            try
            {
                job.Buffer = _bmp.BackBuffer;
                job.Stride = _bmp.BackBufferStride / 4;
                int bands = (long)pw * ph < PaintAlone ? 1 : Math.Max(1, Math.Min(Environment.ProcessorCount, ph / BandRows));
                if (bands == 1) PaintRows(job, 0, ph);
                else System.Threading.Tasks.Parallel.For(0, bands, band =>
                    PaintRows(job, (int)((long)ph * band / bands), (int)((long)ph * (band + 1) / bands)));
                _bmp.AddDirtyRect(new Int32Rect(0, 0, pw, ph));
            }
            finally { _bmp.Unlock(); }
            for (int i = 0; i < job.Labelled.Length; i++)
            {
                if (!job.Labelled[i]) continue;
                var rc = _rects[i];
                rc.LabelBackground = job.Labels[i];
                _rects[i] = rc;
            }
        }

        /// <summary>The rows from <paramref name="top"/> to <paramref name="bottom"/>, every tile in its turn.</summary>
        unsafe void PaintRows(PaintJob job, int top, int bottom)
        {
            int* buf = (int*)job.Buffer;
            int stride = job.Stride, pw = job.Width;
            double sx = job.Sx, sy = job.Sy;
            var light = job.Light;
            var tiles = job.Tiles;
            int tileCount = job.TileCount;
            FillRect(buf, stride, 0, top, pw, bottom, job.Background);
            for (int t = 0; t < tileCount; t++)
            {
                var tile = tiles[t];
                int y0 = tile.Y0, y1 = tile.Y1;
                if (y1 <= top || y0 >= bottom) continue;
                int i = tile.Index, x0 = tile.X0, x1 = tile.X1;
                var rc = _rects[i];
                int from = y0 > top ? y0 : top, to = y1 < bottom ? y1 : bottom;
                if (!rc.Leaf)
                {
                    FillRect(buf, stride, x0, from, x1, to, (int)rc.Color);
                    continue;
                }
                if (from < to)
                {
                    if (rc.Unshaded)
                        FillRect(buf, stride, x0, from, x1, to, (int)rc.Color);
                    else if (job.Flat)
                        FillRect(buf, stride, x0, from, x1, to, (int)(job.Brightness == 0 ? rc.Color : Visuals.Shade(rc.Color, job.Brightness)));
                    else if (tile.Ramp != 0)
                        DrawGlow(buf, stride, x0, from, x1, to, rc, sx, sy, job.Ramps[tile.Ramp], light.GlowLightX, light.GlowLightY);
                    else DrawCushion(buf, stride, x0, from, x1, to, rc, sx, sy, job.Strength, light);
                }
                if (job.ShowNames && rc.W > 40 && rc.H > 17)
                {
                    int middle = (y0 + y1) / 2;
                    if (middle >= top && middle < bottom)
                    {
                        job.Labels[i] = (uint)buf[(long)middle * stride + (x0 + x1) / 2];
                        job.Labelled[i] = true;
                    }
                }
            }
        }

        static unsafe void FillRect(int* buf, int stride, int x0, int y0, int x1, int y1, int color)
        {
            for (int y = y0; y < y1; y++)
            {
                int* row = buf + (long)y * stride;
                for (int x = x0; x < x1; x++) row[x] = color;
            }
        }

        // The highlight is brightest where a tile's slope is (lightX, lightY).
        static unsafe void DrawGlow(int* buf, int stride, int x0, int y0, int x1, int y1, Rc rc, double sx, double sy, int[] ramp,
            double lightX, double lightY)
        {
            double step = -2 * rc.S2x / sx, start = step * (x0 + 0.5) - rc.S1x - lightX;
            int maxIdx = Glow.Length - 1;
            fixed (byte* glow = Glow)
            fixed (int* rmp = ramp)
            for (int y = y0; y < y1; y++)
            {
                double dy = -2 * rc.S2y * (y + 0.5) / sy - rc.S1y - lightY;
                double rowDistance = dy * dy, dx = start;
                int* row = buf + (long)y * stride;
                for (int x = x0; x < x1; x++, dx += step)
                {
                    int idx = (int)((dx * dx + rowDistance) * 64);
                    if (idx > maxIdx) idx = maxIdx;
                    row[x] = rmp[glow[idx]];
                }
            }
        }

        // Diffuse light from (lightX, lightY, 9) on the tile's surface, over a fixed share of ambient light.
        static unsafe void DrawCushion(int* buf, int stride, int x0, int y0, int x1, int y1, Rc rc, double sx, double sy, double strength,
            TreemapLighting light)
        {
            double step = -2 * rc.S2x / sx, start = step * (x0 + 0.5) - rc.S1x;
            double cr = (rc.Color >> 16) & 255, cg = (rc.Color >> 8) & 255, cb = rc.Color & 255;
            double lx = light.CushionLightX, ly = light.CushionLightY, brightness = light.BrightnessShade;
            double diffuse = 0.89 / Math.Sqrt(lx * lx + ly * ly + 81);
            for (int y = y0; y < y1; y++)
            {
                double ny = -2 * rc.S2y * (y + 0.5) / sy - rc.S1y;
                double z = 9 + ly * ny, norm = ny * ny + 1, nx = start;
                int* row = buf + (long)y * stride;
                for (int x = x0; x < x1; x++, nx += step)
                {
                    double shade = strength * (-0.61 + Math.Max(0, diffuse * (z + lx * nx) / Math.Sqrt(nx * nx + norm))) + brightness;
                    if (shade < -1) shade = -1;
                    double r = cr + (shade < 0 ? cr : 255 - cr) * shade;
                    double g = cg + (shade < 0 ? cg : 255 - cg) * shade;
                    double b = cb + (shade < 0 ? cb : 255 - cb) * shade;
                    row[x] = ((int)r << 16) | ((int)g << 8) | (int)b;
                }
            }
        }
    }
}
