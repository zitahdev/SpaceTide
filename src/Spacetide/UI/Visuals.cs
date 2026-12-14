using System;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI
{
    /// <summary>Colour and icon helpers shared by the charts and lists.</summary>
    public static class Visuals
    {
        public static readonly DependencyProperty SquareTopRightCornerProperty = DependencyProperty.RegisterAttached(
            "SquareTopRightCorner", typeof(bool), typeof(Visuals), new PropertyMetadata(false));

        public static bool GetSquareTopRightCorner(DependencyObject element) => (bool)element.GetValue(SquareTopRightCornerProperty);
        public static void SetSquareTopRightCorner(DependencyObject element, bool value) => element.SetValue(SquareTopRightCornerProperty, value);

        public static Color FromArgb(uint argb) =>
            Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        public static uint PaletteColor(int index)
        {
            return PaletteColor(Theme.Branches, index);
        }

        static uint PaletteColor(uint[] colors, int index)
        {
            int slot = index % colors.Length;
            return colors[slot < 0 ? slot + colors.Length : slot];
        }

        /// <summary>Mixes a colour towards white (amount &gt; 0) or black (amount &lt; 0).</summary>
        public static uint Shade(uint argb, double amount)
        {
            double r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
            if (amount >= 0)
            {
                r += (255 - r) * amount;
                g += (255 - g) * amount;
                b += (255 - b) * amount;
            }
            else
            {
                r *= 1 + amount;
                g *= 1 + amount;
                b *= 1 + amount;
            }
            return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }

        public static uint Desaturate(uint argb, double amount)
        {
            double r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
            double l = 0.3 * r + 0.59 * g + 0.11 * b;
            r += (l - r) * amount;
            g += (l - g) * amount;
            b += (l - b) * amount;
            return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }

        /// <summary>Colour of a node for the given mode.  <paramref name="branch"/> is the index of its top-level ancestor.</summary>
        public static uint NodeColor(FileTree t, int id, ColorMode mode, int branch, int depth, long now, uint[] palette = null)
        {
            switch (mode)
            {
                case ColorMode.Type:
                {
                    int leaf = t.IsDir(id) ? t.LargestLeaf(id) : id;
                    var cat = FileTypes.Of(t, leaf);
                    if (cat == FileCategory.Folder) cat = FileCategory.Other;
                    uint c = ChartAppearance.CategoryColour(palette, cat);
                    return t.IsDir(id) ? Shade(c, -0.18) : c;
                }
                case ColorMode.Age:
                {
                    int age = FileTypes.AgeBucket(t.Modified[id], now);
                    uint c = palette == null ? FileTypes.AgeColor(age) : palette[age];
                    return t.IsDir(id) ? Shade(c, -0.15) : c;
                }
                default:
                {
                    uint c = PaletteColor(palette ?? Theme.Branches, branch);
                    // deeper rings get lighter; on the light theme less so, or they would fade into the white card
                    c = depth == 0 ? c : Theme.IsLight ? Shade(c, Math.Min(0.22, depth * 0.055)) : Shade(c, Math.Min(0.32, depth * 0.075));
                    if (!t.IsDir(id)) c = Desaturate(Shade(c, -0.12), 0.30);
                    return c;
                }
            }
        }

        static Brush Frozen(uint argb)
        {
            var b = new SolidColorBrush(FromArgb(argb));
            b.Freeze();
            return b;
        }

        // the theme's own brushes: kept by icons on pages and in lists, they change colour with the theme
        public static Brush FolderBrush => Theme.Live("FolderIcon");
        public static Brush FileBrush => Theme.Live("FileIcon");
        public static Brush MetaBrush => Theme.Live("MetaIcon");

        static readonly Brush[] CategoryBrushes = new Brush[(int)FileCategory.Folder + 1];
        public static Brush CategoryBrush(FileCategory c) => CategoryBrushes[(int)c] ??= Frozen(FileTypes.Color(c));

        public static Geometry Icon(string key) => (Geometry)Application.Current.TryFindResource(key) ?? Geometry.Empty;
    }
}
