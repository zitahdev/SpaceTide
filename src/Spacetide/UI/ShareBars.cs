using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    /// <summary>How the bars that show an item's share of the space are coloured: in the theme's accent, or by how deep
    /// the item is in the folder tree, a colour for each level (as other disk viewers do).</summary>
    public enum BarColoring { Accent, Levels }

    /// <summary>
    /// The fills of the share bars: Explore's folder tree (each row by its level), Apps &amp; games and the Cleanup
    /// preview (both by the first level).  The part of a bar that is the share of the parent folder is the same colour,
    /// fainter.
    /// </summary>
    internal static class ShareBars
    {
        public const int LevelCount = 8;

        // The first eight colours of the charts' Prism palette: the levels look like the rest of the app.
        internal static readonly uint[] DefaultLevels =
            { 0xFF00D8E8, 0xFFFF197F, 0xFFFFAE0A, 0xFF883EFF, 0xFF13DE68, 0xFF128EFF, 0xFFFB5737, 0xFFC5EC25 };

        static readonly Brush[] ClassicLevels = new uint[]
            { 0xFF6463AD, 0xFFA35D60, 0xFF528F54, 0xFF448996, 0xFFA48144, 0xFF83649E, 0xFF4A739C, 0xFF658453 }
            .Select(color => Frozen(Visuals.FromArgb(color))).ToArray();

        static uint[] _madeFrom;
        static Brush[] _fills, _shares;

        public static BarColoring Coloring => Settings.Current.Bars;

        /// <summary>The colour of each level as it is now: the defaults, or the ones the user picked.</summary>
        public static uint[] Levels => Settings.Current.BarLevels;
        public static string LevelName(int level) => "Level " + (level + 1) + (level == 0 ? " (the top row)" : level == LevelCount - 1 ? " and deeper" : "");

        public static void SetLevel(int level, uint argb)
        {
            if (level >= 0 && level < LevelCount) Levels[level] = 0xFF000000 | argb;
        }

        public static void ResetLevels() => Array.Copy(DefaultLevels, Levels, LevelCount);

        /// <summary>The bar's own share: of the location (Explore), of the largest app, of the folder.</summary>
        public static Brush Fill(int depth)
        {
            if (Coloring == BarColoring.Accent)
                return Settings.Current.WindowsTheme ? ClassicLevels[Level(depth)] : Theme.Live("AccentGradientH");
            Make();
            return _fills[Level(depth)];
        }

        /// <summary>The part that is the share of the parent folder, under the fill.</summary>
        public static Brush Share(int depth)
        {
            if (Coloring == BarColoring.Accent) return Theme.Live("SelectionBg");
            Make();
            return _shares[Level(depth)];
        }

        /// <summary>How the bars are coloured now, as one string: a page compares it to see whether to draw them again.</summary>
        public static string Key => Coloring == BarColoring.Accent ? "" : string.Join(",", Levels);

        static int Level(int depth) => Math.Max(0, Math.Min(LevelCount - 1, depth));

        static void Make()
        {
            var levels = Levels;
            if (_fills != null && _madeFrom != null && _madeFrom.SequenceEqual(levels)) return;
            var fills = new Brush[LevelCount];
            var shares = new Brush[LevelCount];
            for (int i = 0; i < LevelCount; i++)
            {
                var colour = Visuals.FromArgb(levels[i]);
                fills[i] = Frozen(colour);
                shares[i] = Frozen(Color.FromArgb(0x55, colour.R, colour.G, colour.B));
            }
            _madeFrom = (uint[])levels.Clone();
            _fills = fills;
            _shares = shares;
        }

        static Brush Frozen(Color colour)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            return brush;
        }

        /// <summary>Draws again the bars that are on screen under <paramref name="root"/> (their colours changed).</summary>
        public static void Repaint(DependencyObject root)
        {
            if (root == null) return;
            if (root is FolderShareBar bar) { bar.InvalidateVisual(); return; }
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++) Repaint(VisualTreeHelper.GetChild(root, i));
        }

        // ---- settings.ini

        internal static string Save(uint[] levels) => levels.SequenceEqual(DefaultLevels) ? null :
            string.Join(",", levels.Select(c => (c & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture)));

        internal static uint[] Read(string text)
        {
            var levels = (uint[])DefaultLevels.Clone();
            var parts = (text ?? "").Split(',');
            if (parts.Length != LevelCount) return levels;
            for (int i = 0; i < LevelCount; i++)
            {
                uint colour = TreemapLighting.Colour(parts[i]);
                if (colour == 0) return (uint[])DefaultLevels.Clone();
                levels[i] = colour;
            }
            return levels;
        }
    }
}
