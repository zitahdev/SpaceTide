using System;
using System.Globalization;
using System.Windows.Media;

namespace Spacetide.UI
{
    /// <summary>
    /// How the treemap's tiles are lit and outlined: where the light comes from, how bright the tiles are, how high each
    /// cushion rises and how much flatter each deeper level is, the lines between tiles and the selected tile's outline.
    /// The defaults draw the treemap exactly as it was drawn before these could be set.
    /// </summary>
    internal sealed class TreemapLighting
    {
        // Glow's highlight sits low on the left of each cushion; Cushion's light comes from the top left. Each keeps
        // its own, in the units of a tile's slope: a pad position of one end to the other covers Range of them.
        public const double GlowX = -0.85, GlowY = 0.55, CushionX = -1, CushionY = -1;
        public const double GlowRange = 2.5, CushionRange = 4;
        public const int DefaultBrightness = 100, DefaultHeight = 55, DefaultFalloff = 72;
        public const int MinBrightness = 50, MaxBrightness = 150, MinFalloff = 30, MaxFalloff = 100;

        public double GlowLightX = GlowX, GlowLightY = GlowY, CushionLightX = CushionX, CushionLightY = CushionY;
        /// <summary>Percent: 100 draws the gradient as it is, less darkens every tile, more lightens it.</summary>
        public int Brightness = DefaultBrightness;
        /// <summary>Hundredths of a tile's side: how high a top-level cushion rises.</summary>
        public int Height = DefaultHeight;
        /// <summary>Percent: each level of folders has cushions this high compared with its parent's.</summary>
        public int Falloff = DefaultFalloff;
        public bool Grid;
        /// <summary>0: the card the chart sits on, as the gaps of flat tiles have always been.</summary>
        public uint GridColour;
        /// <summary>0: the theme's accent.</summary>
        public uint SelectionColour;

        public bool IsDefault =>
            GlowLightX == GlowX && GlowLightY == GlowY && CushionLightX == CushionX && CushionLightY == CushionY &&
            Brightness == DefaultBrightness && Height == DefaultHeight && Falloff == DefaultFalloff && !Grid && GridColour == 0 && SelectionColour == 0;

        public void Reset()
        {
            GlowLightX = GlowX; GlowLightY = GlowY; CushionLightX = CushionX; CushionLightY = CushionY;
            Brightness = DefaultBrightness; Height = DefaultHeight; Falloff = DefaultFalloff;
            Grid = false; GridColour = 0; SelectionColour = 0;
        }

        /// <summary>Added to every tile's shade: -0.5 at the darkest, +0.5 at the brightest.</summary>
        public double BrightnessShade => (Brightness - DefaultBrightness) / 100.0;
        public double RidgeHeight => Height / 100.0;
        public double RidgeFalloff => Falloff / 100.0;

        /// <summary>The light of a gradient as a position on the pad, each axis from -1 to 1.</summary>
        public (double X, double Y) Pad(TileGradient gradient) => gradient == TileGradient.Glow
            ? (GlowLightX / GlowRange, GlowLightY / GlowRange) : (CushionLightX / CushionRange, CushionLightY / CushionRange);

        public void SetPad(TileGradient gradient, double x, double y)
        {
            x = Math.Max(-1, Math.Min(1, x));
            y = Math.Max(-1, Math.Min(1, y));
            if (gradient == TileGradient.Glow) { GlowLightX = Math.Round(x * GlowRange, 3); GlowLightY = Math.Round(y * GlowRange, 3); }
            else { CushionLightX = Math.Round(x * CushionRange, 3); CushionLightY = Math.Round(y * CushionRange, 3); }
        }

        public void ResetLight(TileGradient gradient)
        {
            if (gradient == TileGradient.Glow) { GlowLightX = GlowX; GlowLightY = GlowY; }
            else { CushionLightX = CushionX; CushionLightY = CushionY; }
        }

        Pen _selectPen;
        uint _selectPenColour;
        /// <summary>The outline of the selected tile: the theme's own unless a colour was chosen.</summary>
        public Pen SelectPen
        {
            get
            {
                if (SelectionColour == 0) return Theme.SelectPen;
                if (_selectPen == null || _selectPenColour != SelectionColour)
                {
                    var pen = new Pen(new SolidColorBrush(Visuals.FromArgb(SelectionColour)), 2);
                    pen.Freeze();
                    _selectPen = pen;
                    _selectPenColour = SelectionColour;
                }
                return _selectPen;
            }
        }

        // ---- settings.ini: written only where they differ from the defaults

        static string Point(double x, double y) =>
            x.ToString("0.###", CultureInfo.InvariantCulture) + "," + y.ToString("0.###", CultureInfo.InvariantCulture);

        static bool ReadPoint(string text, double range, ref double x, ref double y)
        {
            var parts = (text ?? "").Split(',');
            if (parts.Length != 2 ||
                !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) ||
                double.IsNaN(a) || double.IsNaN(b)) return false;
            x = Math.Max(-range, Math.Min(range, a));
            y = Math.Max(-range, Math.Min(range, b));
            return true;
        }

        internal void Write(Action<string, object> w)
        {
            if (GlowLightX != GlowX || GlowLightY != GlowY) w("TreemapGlowLight", Point(GlowLightX, GlowLightY));
            if (CushionLightX != CushionX || CushionLightY != CushionY) w("TreemapCushionLight", Point(CushionLightX, CushionLightY));
            if (Brightness != DefaultBrightness) w("TreemapBrightness", Brightness);
            if (Height != DefaultHeight) w("TreemapCushionHeight", Height);
            if (Falloff != DefaultFalloff) w("TreemapCushionFalloff", Falloff);
            if (Grid) w("TreemapGrid", Grid);
            if (GridColour != 0) w("TreemapGridColour", (GridColour & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture));
            if (SelectionColour != 0) w("TreemapSelectionColour", (SelectionColour & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture));
        }

        internal void Read(Func<string, string> get)
        {
            ReadPoint(get("TreemapGlowLight"), GlowRange, ref GlowLightX, ref GlowLightY);
            ReadPoint(get("TreemapCushionLight"), CushionRange, ref CushionLightX, ref CushionLightY);
            Brightness = Clamp(get("TreemapBrightness"), MinBrightness, MaxBrightness, DefaultBrightness);
            Height = Clamp(get("TreemapCushionHeight"), 0, 100, DefaultHeight);
            Falloff = Clamp(get("TreemapCushionFalloff"), MinFalloff, MaxFalloff, DefaultFalloff);
            Grid = bool.TryParse(get("TreemapGrid"), out bool grid) && grid;
            GridColour = Colour(get("TreemapGridColour"));
            SelectionColour = Colour(get("TreemapSelectionColour"));
        }

        static int Clamp(string text, int min, int max, int fallback) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Max(min, Math.Min(max, v)) : fallback;

        internal static uint Colour(string text) =>
            text != null && text.Length == 6 && uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb)
                ? 0xFF000000 | rgb : 0;
    }
}
