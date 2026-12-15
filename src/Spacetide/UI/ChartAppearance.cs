using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    internal enum ChartTheme { Prism, Lagoon, Ember, Custom, Original, Classic }
    internal enum ChartColoring { Items, FileTypes, Activity, Extensions, Folders, Files }
    internal enum TileGradient { Glow, Cushion, Flat }
    internal enum GradientStrength { Soft, Medium, Strong }

    internal sealed class ChartAppearance
    {
        static readonly uint[] Prism = {
            0xFF00D8E8, 0xFFFF197F, 0xFFFFAE0A, 0xFF883EFF, 0xFF13DE68, 0xFF128EFF,
            0xFFFB5737, 0xFFC5EC25, 0xFFED15F5, 0xFF738BAA, 0xFFFFD939, 0xFF77748F };
        static readonly uint[] Lagoon = {
            0xFF00CFB5, 0xFF347BFF, 0xFF99E847, 0xFF675BEB, 0xFF20C9FF, 0xFF00AA73,
            0xFF94D6FF, 0xFF1888AD, 0xFF60E2A0, 0xFF4077B6, 0xFFCBEB8B, 0xFF4E9CBB };
        static readonly uint[] Ember = {
            0xFFFF6235, 0xFFFFC025, 0xFFDB397E, 0xFFB958FC, 0xFFFF9461, 0xFFE14C37,
            0xFFFFDE72, 0xFF9F45B1, 0xFFF17B9A, 0xFFFF9228, 0xFFD86B48, 0xFFBD4171 };
        // Eleven ranked extension colors and a neutral slot for files without an extension.
        static readonly uint[] Classic = {
            0xFF6565FF, 0xFFFF6565, 0xFF65FF65, 0xFFE5E500, 0xFF00E5E5, 0xFFE500E5,
            0xFFFFC10A, 0xFF2C9EFF, 0xFFFF2C9E, 0xFF9EFF2C, 0xFFC10AFF, 0xFF999999 };
        internal const uint ClassicFree = 0xFF656565, ClassicOther = 0xFFFFFF99;

        readonly ChartKind _kind;
        public ChartAppearance()
        {
            _kind = ChartKind.Treemap;
            _presets = new SortedDictionary<string, uint[]>(StringComparer.OrdinalIgnoreCase);
        }

        public ChartAppearance(ChartKind kind, ChartAppearance library)
        {
            _kind = kind;
            Detail = DefaultDetail;
            _presets = library._presets;
            Theme = ChartTheme.Original;
        }

        internal int DefaultDetail => _kind is ChartKind.Pie or ChartKind.Pie3D ? 0 : 1;
        public int Detail = 1;
        public ColorMode Mode;
        public ChartTheme Theme;
        public TileGradient Gradient;
        public GradientStrength Strength = GradientStrength.Strong;
        uint[] _custom;
        readonly SortedDictionary<string, uint[]> _presets;
        public IEnumerable<string> PresetNames => _presets.Keys;
        public string SelectedPreset { get; private set; }
        public const int PresetNameLimit = 60;
        public uint[] Colours => Theme switch
        {
            ChartTheme.Original => OriginalColours(),
            ChartTheme.Lagoon => Lagoon,
            ChartTheme.Ember => Ember,
            ChartTheme.Classic => Classic,
            ChartTheme.Custom when _custom != null => _custom,
            _ => Prism,
        };

        public uint[] EditorColours => _kind == ChartKind.Treemap && Theme == ChartTheme.Prism &&
            Mode == ColorMode.Age ? PrismAge : Colours;

        static readonly uint[] PrismAge = AgeColours((uint[])Prism.Clone());
        static uint[] AgeColours(uint[] colors)
        {
            for (int i = 0; i < FileTypes.AgeBucketNames.Length; i++) colors[i] = FileTypes.AgeColor(i);
            return colors;
        }
        public uint AgeColour(int bucket) => Theme == ChartTheme.Prism && _kind == ChartKind.Treemap ?
            FileTypes.AgeColor(bucket) : Colours[bucket];

        // Indexed by FileCategory. The first palette keeps the established file-type hues in the chart key.
        static readonly int[] FileSlots = { 11, 1, 2, 4, 5, 3, 0, 10, 8, 9, 11 };
        public uint TypeColour(FileCategory category) => Colours[FileSlots[(int)category]];

        // Only the editor needs a twelve-slot snapshot of the native colors. Renderers keep their
        // original color mapping while Original is selected, including changes of app theme.
        uint[] OriginalColours()
        {
            var colors = (uint[])UI.Theme.Branches.Clone();
            if (_kind == ChartKind.FolderMap)
                for (int i = 0; i < FolderMapChart.LevelCount; i++) colors[i] = FolderMapChart.LevelColor(i);
            else if (Mode == ColorMode.Type)
                foreach (var category in FileTypes.All) colors[FileSlots[(int)category]] = FileTypes.Color(category);
            else if (Mode == ColorMode.Age) return AgeColours(colors);
            return colors;
        }

        public uint[] RenderPalette => Theme == ChartTheme.Original ? null : Colours;
        public static uint CategoryColour(uint[] palette, FileCategory category) =>
            palette == null ? FileTypes.Color(category) : palette[FileSlots[(int)category]];

        public static string SlotName(int slot)
        {
            int category = Array.IndexOf(FileSlots, slot);
            return "Palette color " + (slot + 1) + (category < 0 ? "" : " / " + FileTypes.ShortName((FileCategory)category));
        }

        public void SelectTheme(ChartTheme value)
        {
            if (value == ChartTheme.Custom && Theme != ChartTheme.Custom) _custom = (uint[])EditorColours.Clone();
            Theme = value;
            SelectedPreset = null;
        }

        public void SetColour(int slot, uint argb)
        {
            if (Theme != ChartTheme.Custom || _custom == null) _custom = (uint[])EditorColours.Clone();
            _custom[slot] = argb;
            Theme = ChartTheme.Custom;
            SelectedPreset = null;
        }

        internal static ColorMode ModeFor(ChartColoring coloring) => coloring == ChartColoring.FileTypes ? ColorMode.Type :
            coloring == ChartColoring.Activity ? ColorMode.Age : ColorMode.Folder;

        internal void ApplyTo(IFolderChart chart, ChartDisplay display = default)
        {
            chart.Mode = display.Coloring is ChartColoring coloring ? ModeFor(coloring) : Mode;
            if (display.Labels is bool labels) chart.ShowNames = labels;
            if (chart is SunburstChart rings)
            {
                rings.Palette = RenderPalette;
                bool pie = _kind is ChartKind.Pie or ChartKind.Pie3D;
                rings.Raised = _kind == ChartKind.Pie3D;
                rings.PieOpening = pie ? Detail == 0 ? 0 : Detail == 1 ? 0.32 : 0.6 : (double?)null;
                rings.MaxDepth = pie ? 1 : display.Levels > 0 ? display.Levels : Detail == 0 ? 3 : Detail == 2 ? SunburstChart.LevelCount : 5;
                rings.GroupingOverride = pie ? SunburstGrouping.Items : display.Coloring switch
                {
                    ChartColoring.Folders => SunburstGrouping.Folders,
                    ChartColoring.Files => SunburstGrouping.Files,
                    null => (SunburstGrouping?)null,
                    _ => SunburstGrouping.Items,
                };
            }
            else if (chart is TreemapChart map)
            {
                map.MaxDepth = display.Levels > 0 ? display.Levels - 1 : TreemapChart.DefaultDepth;
                map.ExtensionsOverride = display.Coloring.HasValue ? display.Coloring == ChartColoring.Extensions : (bool?)null;
                map.FreeSpaceOverride = display.FreeSpace;
                map.OtherSpaceOverride = display.OtherSpace;
            }
            else if (chart is CellChart cells)
            {
                cells.Palette = RenderPalette;
                cells.Detail = Detail;
                if (cells is IcicleChart icicle) icicle.LevelsOverride = display.Levels;
                if (cells is FolderMapChart folders)
                {
                    folders.LevelsOverride = display.Levels;
                    folders.FreeSpaceOverride = display.FreeSpace;
                    folders.ClassicSpace = Theme == ChartTheme.Classic;
                }
            }
            chart.Refresh();
        }

        static bool ValidPresetName(string name) =>
            name.Length > 0 && name.Length <= PresetNameLimit && !name.Any(char.IsControl);

        public string SavePreset(string name)
        {
            name = name.Trim();
            if (!ValidPresetName(name)) return $"Enter a preset name of 1 to {PresetNameLimit} characters.";
            if (_presets.ContainsKey(name)) return "A preset with that name already exists.";
            _presets.Add(name, (uint[])EditorColours.Clone());
            SelectPreset(name);
            return null;
        }

        public void SelectPreset(string name)
        {
            if (!_presets.TryGetValue(name, out var colours)) return;
            _custom = (uint[])colours.Clone();
            Theme = ChartTheme.Custom;
            SelectedPreset = name;
        }

        internal bool RemovePreset(string name) => _presets.Remove(name);

        internal bool ResetDeletedPreset(string name)
        {
            if (!string.Equals(SelectedPreset, name, StringComparison.OrdinalIgnoreCase)) return false;
            _custom = null;
            SelectTheme(_kind == ChartKind.Treemap ? ChartTheme.Prism : ChartTheme.Original);
            return true;
        }

        public void ImportPreviousCustom()
        {
            // Older versions kept one edited palette even when a built-in theme was selected.
            if (_presets.Count == 0 && _custom != null && !_custom.SequenceEqual(Prism) && !_custom.SequenceEqual(Lagoon) && !_custom.SequenceEqual(Ember))
                _presets.Add("Previous Custom", (uint[])_custom.Clone());
        }

        public void KeepPresetsFrom(ChartAppearance old)
        {
            foreach (var preset in old._presets) _presets.Add(preset.Key, preset.Value);
        }

        public IEnumerable<string> SavedPresets => _presets.Select(p => FormatColours(p.Value) + "|" + p.Key);

        public void ReadPreset(string text)
        {
            int separator = text.IndexOf('|');
            if (separator < 0) return;
            string name = text.Substring(separator + 1).Trim();
            if (!ValidPresetName(name) || _presets.ContainsKey(name)) return;
            var colours = ParseColours(text.Substring(0, separator));
            if (colours != null) _presets.Add(name, colours);
        }

        static string FormatColours(uint[] colours) =>
            string.Join(",", colours.Select(c => (c & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture)));

        public string SavedColours => _custom == null ? "" : FormatColours(_custom);
        public void ReadColours(string text) => _custom = ParseColours(text);

        static uint[] ParseColours(string text)
        {
            var parts = text.Split(',');
            if (parts.Length != Prism.Length) return null;
            var colours = new uint[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length != 6 || !uint.TryParse(parts[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb)) return null;
                colours[i] = 0xFF000000 | rgb;
            }
            return colours;
        }
    }
}
