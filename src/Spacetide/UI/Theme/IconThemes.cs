using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Spacetide.UI
{
    /// <summary>Shared vector shapes for navigation, tools and the file lists. The logo, status marks,
    /// protection shields and window controls keep their familiar shapes in every style.</summary>
    internal static class IconThemes
    {
        sealed class Symbol
        {
            readonly string _outline, _pixel;
            Geometry _original, _lineArt, _blocks;
            GeometryGroup _live;
            // Keep the first owner of the live shape independent of any view, as Theme.Live does for brushes.
            GeometryDrawing _holder;

            internal Symbol(string outline, string pixel) { _outline = outline; _pixel = pixel; }

            internal Geometry Get(string key, IconTheme theme)
            {
                _original ??= (Geometry)Application.Current.FindResource(key);
                if (theme == IconTheme.SpaceTide) return _original;
                bool tool = key.StartsWith("Ic", System.StringComparison.Ordinal);
                return theme == IconTheme.Outline ? _lineArt ??= Draw(_outline, true, tool) : _blocks ??= Draw(_pixel, false, tool);
            }

            internal Geometry Live(string key)
            {
                if (_live == null)
                {
                    _live = new GeometryGroup();
                    _holder = new GeometryDrawing(null, null, _live);
                    Update(Get(key, _theme));
                }
                return _live;
            }

            internal void Update(Geometry shape)
            {
                if (_live == null) return;
                _live.FillRule = shape is PathGeometry path ? path.FillRule :
                    shape is StreamGeometry stream ? stream.FillRule : FillRule.EvenOdd;
                if (_live.Children.Count == 0) _live.Children.Add(shape);
                else _live.Children[0] = shape;
            }
        }

        static IconTheme _theme;
        static ResourceDictionary _current;

        // Draw once at the 16-unit size of a file symbol. Tool icons use a 24-unit canvas.
        static Geometry Draw(string data, bool outline, bool tool)
        {
            Geometry shape = Geometry.Parse(data);
            if (outline)
                shape = shape.GetWidenedPathGeometry(new Pen(Brushes.Black, 1.45)
                {
                    LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
                });
            if (tool)
            {
                if (shape.IsFrozen) shape = shape.Clone();
                shape.Transform = new ScaleTransform(1.5, 1.5);
            }
            shape.Freeze();
            return shape;
        }

        internal static Geometry Sample(IconTheme theme, string key) => Symbols[key].Get(key, theme);

        // Code-built controls and cached ItemSymbols keep a single reference across switches.
        internal static Geometry Live(string key) => Symbols.TryGetValue(key, out var symbol) ? symbol.Live(key)
            : (Geometry)Application.Current.TryFindResource(key) ?? Geometry.Empty;

        internal static void Apply(IconTheme theme)
        {
            if (_theme == theme) return;
            var replacements = new ResourceDictionary();
            foreach (var entry in Symbols)
            {
                var shape = entry.Value.Get(entry.Key, theme);
                replacements[entry.Key] = shape;
                entry.Value.Update(shape);
            }
            _theme = theme;
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            if (_current == null) dictionaries.Add(replacements);
            else dictionaries[dictionaries.IndexOf(_current)] = replacements;
            _current = replacements;
        }

        const string Folder = "M1 13V3Q1 2 2 2H6L8 4H14Q15 4 15 5V13Q15 14 14 14H2Q1 14 1 13Z M1 6H15";
        const string PixelFolder = "M0 2H6V3H7V4H15V5H16V13H15V14H1V13H0Z M2 6H14V7H2Z";
        const string Document = "M3 1H9L13 5V15H3Z M9 1V5H13";
        const string PixelDocument = "M2 0H10V2H12V4H14V16H2Z M9 2H8V6H12V5H11V4H10V3H9Z";
        const string Drive = "M1 9L3 3H13L15 9V13H1Z M1 9H15 M11 11H12";
        const string PixelDrive = "M2 2H14V5H15V8H16V14H0V8H1V5H2Z M1 8H15V9H1Z M10 11H14V12H10Z";

        // Each pair describes a stroked outline and a solid stepped silhouette.
        static readonly Dictionary<string, Symbol> Symbols = new Dictionary<string, Symbol>
        {
            ["IcHome"] = new Symbol("M1 7L8 1L15 7 M3 5.5V14H6.5V10H9.5V14H13V5.5",
                "M0 7H2V5H4V3H6V1H10V3H12V5H14V7H16V9H14V15H10V10H6V15H2V9H0Z"),
            ["IcPie"] = new Symbol("M6.5 1.5A6.8 6.8 0 1 0 14.5 9.5H6.5Z M9.5 1.5A6 6 0 0 1 14.5 6.5H9.5Z",
                "M7 0V16H5V15H3V14H2V13H1V11H0V5H1V3H2V2H3V1H5V0Z M9 0H11V1H13V2H14V3H15V5H16V7H9Z M9 9H16V11H15V13H14V14H13V15H11V16H9Z"),
            ["IcSearch"] = new Symbol("M11.5 6.5A5 5 0 1 1 1.5 6.5A5 5 0 1 1 11.5 6.5 M10 10L14.5 14.5",
                "M3 0H9V1H11V3H12V9H11V10H13V12H15V13H16V16H13V15H12V13H10V11H9V12H3V11H1V9H0V3H1V1H3Z M4 2H8V3H9V4H10V8H9V9H8V10H4V9H3V8H2V4H3V3H4Z"),
            ["IcFile"] = new Symbol(Document, PixelDocument),
            ["IcTreemap"] = new Symbol("M1 2H15V14H1Z M7 2V14 M7 8H15 M11 8V14",
                "M0 1H6V15H0Z M8 1H16V7H8Z M8 9H11V15H8Z M13 9H16V15H13Z"),
            ["IcHistory"] = new Symbol("M1.5 6A6.5 6.5 0 1 1 2.5 11 M1 2.5V6H4.5 M8 4.5V8L11 10",
                "M0 1H2V3H3V2H5V1H11V2H13V3H14V5H15V11H14V13H13V14H11V15H5V14H3V12H5V13H11V12H12V11H13V5H12V4H11V3H5V4H4V5H6V7H0Z M7 5H9V8H11V10H7Z"),
            ["IcLabel"] = new Symbol("M1.5 2H8L15 9L9 15L1.5 7.5Z M5 5H5.5",
                "M1 1H9V3H11V5H13V7H15V11H13V13H11V15H7V13H5V11H3V9H1Z M3 3H6V6H3Z"),
            ["IcCopy"] = new Symbol("M5 5H14V15H5Z M2 11V1H11",
                "M0 0H11V2H2V12H0Z M4 4H15V16H4Z M6 6H13V14H6Z"),
            ["IcTrash"] = new Symbol("M2 4H14 M6 4V1.5H10V4 M3.5 4L4.5 14.5H11.5L12.5 4 M6.6 7V11 M9.4 7V11",
                "M1 2H5V0H11V2H15V4H1Z M2 5H14V14H13V16H3V14H2Z M5 7H7V13H5Z M9 7H11V13H9Z"),
            ["IcFiles"] = new Symbol("M5 1H11L14 4V12H5Z M11 1V4H14 M2 4V15H11",
                "M4 0H12V2H14V4H16V12H4Z M10 2V6H14V5H13V4H12V2Z M0 4H2V14H12V16H0Z"),
            ["IcBroom"] = new Symbol("M14.5 1L9 6.5 M7.5 5L11 8.5L8.5 15Q2.5 13.5 1 7.5Z M5 6L10 11 M4.5 12L6 10.5",
                "M13 0H16V3H14V5H12V7H10V9H8V7H6V5H9V4H11V2H13Z M0 7H5V9H7V11H10V15H6V14H4V13H2V11H1V9H0Z"),
            ["IcUndo"] = new Symbol("M5.5 2L1.5 6L5.5 10 M2 6H9Q15 6 15 13",
                "M6 1H8V5H12V6H14V8H15V10H16V15H14V12H13V11H11V10H8V14H6V12H4V10H2V9H0V6H2V5H4V3H6Z"),
            ["IcApps"] = new Symbol("M1.5 1.5H6V6H1.5Z M10 1.5H14.5V6H10Z M1.5 10H6V14.5H1.5Z M10 10H14.5V14.5H10Z",
                "M1 1H7V7H1Z M9 1H15V7H9Z M1 9H7V15H1Z M9 9H15V15H9Z"),
            ["IcPulse"] = new Symbol("M1 8H4L6.5 2L9.5 14L12 8H15",
                "M0 7H3V4H4V1H7V5H8V9H9V12H10V8H11V6H16V9H13V12H12V15H8V13H7V10H6V7H5V10H0Z"),
            ["IcCog"] = new Symbol("M6 1H10L10.5 3L12 4L14 4L15 7L13.5 8.5L14.5 11L12 13L10 12.5L9 15H6L5 12.5L3 13L1 10L2.5 8L1 6L3 3L5 3.5Z M10.5 8A2.5 2.5 0 1 1 5.5 8A2.5 2.5 0 1 1 10.5 8",
                "M6 0H10V2H12V1H14V2H15V4H14V6H16V10H14V12H15V14H14V15H12V14H10V16H6V14H4V15H2V14H1V12H2V10H0V6H2V4H1V2H2V1H4V2H6Z M6 5H10V6H11V10H10V11H6V10H5V6H6Z"),
            ["IcInfo"] = new Symbol("M15 8A7 7 0 1 1 1 8A7 7 0 1 1 15 8 M8 4.5V4.7 M7 7.5H8V11.5 M6.5 11.5H9.5",
                "M4 0H12V1H14V2H15V4H16V12H15V14H14V15H12V16H4V15H2V14H1V12H0V4H1V2H2V1H4Z M7 3H9V5H7Z M6 7H9V11H10V13H6V11H7V9H6Z"),
            ["IcFolder"] = new Symbol(Folder, PixelFolder),
            ["IcFolderOpen"] = new Symbol("M1 13V3H6L8 5H13V6 M1 13L3 7H15L13 13Z",
                "M0 2H6V3H7V4H14V6H2V10H3V7H16V10H15V12H14V14H0Z"),
            ["IcFolderPlus"] = new Symbol("M1 13V3H6L8 5H15V13Z M6 9H10 M8 7V11",
                "M0 2H6V3H7V4H16V14H0Z M7 6H9V8H11V10H9V12H7V10H5V8H7Z"),
            ["IcDrive"] = new Symbol(Drive, PixelDrive),
            ["IcClock"] = new Symbol("M15 8A7 7 0 1 1 1 8A7 7 0 1 1 15 8 M8 4V8L11 10",
                "M4 0H12V1H14V2H15V4H16V12H15V14H14V15H12V16H4V15H2V14H1V12H0V4H1V2H2V1H4Z M7 3H9V8H12V10H7Z"),
            ["IcCalendar"] = new Symbol("M2 3H14V14H2Z M2 6H14 M5 1V4 M11 1V4 M5 9H6 M9 9H10 M5 11.5H6",
                "M1 2H3V0H5V2H11V0H13V2H15V15H1Z M3 6H13V13H3Z M5 8H7V11H5Z M9 8H11V11H9Z"),
            ["IcSparkle"] = new Symbol("M8 1Q8.5 7.5 15 8Q8.5 8.5 8 15Q7.5 8.5 1 8Q7.5 7.5 8 1Z",
                "M7 0H9V4H10V6H12V7H16V9H12V10H10V12H9V16H7V12H6V10H4V9H0V7H4V6H6V4H7Z"),
            ["IcBolt"] = new Symbol("M10 1L2 9H7L6 15L14 7H9Z",
                "M7 0H12V2H11V4H10V6H14V8H12V10H10V12H8V14H6V16H4V13H5V10H2V8H3V6H4V4H5V2H7Z"),
            ["IcSizes"] = new Symbol("M1 14H15 M2 11V9H6V6H10V2H14V11 M6 9V11 M10 6V11",
                "M0 14H16V16H0Z M1 9H5V12H1Z M6 5H10V12H6Z M11 1H15V12H11Z"),
            ["IcExpand"] = new Symbol("M1.5 6V1.5H6 M10 1.5H14.5V6 M14.5 10V14.5H10 M6 14.5H1.5V10",
                "M0 0H6V2H2V6H0Z M10 0H16V6H14V2H10Z M0 10H2V14H6V16H0Z M14 10H16V16H10V14H14Z"),
            ["IcDownload"] = new Symbol("M8 1V10 M4 6L8 10L12 6 M2 10V14H14V10",
                "M6 0H10V6H13V8H11V10H9V12H7V10H5V8H3V6H6Z M1 11H3V14H13V11H15V16H1Z"),
            ["IcRefresh"] = new Symbol("M14 7A6 6 0 1 0 13.5 11 M10 7H14V3",
                "M5 1H11V2H13V3H14V1H16V7H10V5H12V4H10V3H5V4H4V5H3V11H4V12H5V13H11V12H12V10H15V12H14V13H13V14H11V15H5V14H3V13H2V11H1V5H2V3H3V2H5Z"),
            ["IcAddChart"] = new Symbol("M1 2H9V14H1Z M12.5 5.5V10.5 M10 8H15",
                "M0 1H9V15H0Z M2 3H7V13H2Z M12 5H14V7H16V9H14V11H12V9H10V7H12Z"),
            ["IcTerminal"] = new Symbol("M1 2H15V14H1Z M4 5L7 8L4 11 M9 11H12",
                "M0 1H16V15H0Z M2 4H4V6H6V7H7V9H6V10H4V12H2V10H3V9H4V7H3V6H2Z M9 10H14V12H9Z"),
            ["IcOpenExternal"] = new Symbol("M7 3H2V14H13V9 M9 1H15V7 M7 9L15 1",
                "M0 2H7V4H2V14H12V9H14V16H0Z M9 0H16V7H14V4H13V6H11V8H9V10H6V7H8V5H10V3H12V2H9Z"),
            ["IcPlay"] = new Symbol("M3 1.5L14 8L3 14.5Z",
                "M2 1H5V3H8V5H11V7H14V9H11V11H8V13H5V15H2Z"),
            ["IcCode"] = new Symbol("M5 3L1 8L5 13 M11 3L15 8L11 13",
                "M4 2H6V5H4V7H2V9H4V11H6V14H4V12H2V10H0V6H2V4H4Z M10 2H12V4H14V6H16V10H14V12H12V14H10V11H12V9H14V7H12V5H10Z"),
            ["IcStar"] = new Symbol("M8 1L10 5.5L15 6L11 9.5L12.5 14.5L8 12L3.5 14.5L5 9.5L1 6L6 5.5Z",
                "M7 0H9V3H10V5H16V7H14V9H12V12H13V15H10V14H9V13H7V14H6V15H3V12H4V9H2V7H0V5H6V3H7Z"),
            ["IcIcicle"] = new Symbol("M1 2H5V14H1Z M8 2V8 M8 11V14 M11 2V5 M11 8V10 M14 2V7",
                "M0 1H4V15H0Z M5 1H9V10H5Z M5 11H9V15H5Z M10 1H13V6H10Z M10 7H13V10H10Z M14 1H16V5H14Z"),
            ["IcBars"] = new Symbol("M1 2H15V5H1Z M1 9H11 M1 13H7",
                "M0 1H16V5H0Z M0 6H11V10H0Z M0 11H6V15H0Z"),
            ["IcBubbles"] = new Symbol("M9 5A4 4 0 1 1 1 5A4 4 0 1 1 9 5 M15 10A3 3 0 1 1 9 10A3 3 0 1 1 15 10 M7 13A2 2 0 1 1 3 13A2 2 0 1 1 7 13",
                "M2 1H7V3H9V7H7V9H2V7H0V3H2Z M11 7H15V8H16V12H15V13H11V12H10V8H11Z M4 11H7V12H8V14H7V15H4V14H3V12H4Z"),
            ["IcFlow"] = new Symbol("M1 2V14 M15 2V6 M15 10V14 M4 4H12 M4 10Q8 10 12 13 M4 7L12 5",
                "M0 1H3V15H0Z M4 2H12V5H8V6H4Z M4 8H8V9H10V10H12V14H9V13H7V12H4Z M13 1H16V6H13Z M13 9H16V15H13Z"),
            ["IcSquares"] = new Symbol("M1 1H15V15H1Z M5.5 1V15 M10.5 1V15 M1 5.5H15 M1 10.5H15",
                "M0 0H4V4H0Z M6 0H10V4H6Z M12 0H16V4H12Z M0 6H4V10H0Z M6 6H10V10H6Z M12 6H16V10H12Z M0 12H4V16H0Z M6 12H10V16H6Z"),
            ["IcScatter"] = new Symbol("M1 1V15H15 M9 5A2 2 0 1 1 5 5A2 2 0 1 1 9 5 M14 10A1.5 1.5 0 1 1 11 10A1.5 1.5 0 1 1 14 10 M6 11H6.5 M13 3H13.5",
                "M0 0H2V14H16V16H0Z M5 3H9V7H5Z M11 8H15V12H11Z M5 10H7V12H5Z M12 2H14V4H12Z"),
            ["IcCloud"] = new Symbol("M3 3H8 M11 3H13 M1 6.5H15V9.5H1Z M2 13H5 M8 13H14",
                "M2 2H9V5H2Z M10 2H14V5H10Z M0 6H16V10H0Z M1 11H6V14H1Z M7 11H15V14H7Z"),
            ["IcTimeline"] = new Symbol("M1 14H15 M2 11V9 M6 11V6 M10 11V8 M14 11V2",
                "M0 14H16V16H0Z M0 9H3V12H0Z M4 5H7V12H4Z M8 7H11V12H8Z M12 1H15V12H12Z"),
            ["IcKinds"] = new Symbol("M2 1H7V15H2Z M2 6H7 M2 10H7 M10 6H14V15H10Z M10 10H14",
                "M1 0H7V4H1Z M1 6H7V10H1Z M1 12H7V16H1Z M9 5H15V9H9Z M9 11H15V16H9Z"),
            ["IcFolderMap"] = new Symbol("M1 2H15V14H1Z M4 5H12V11H4Z M8 5V11",
                "M0 1H16V15H0Z M2 3H14V13H2Z M3 5H13V12H3Z M5 7H8V10H5Z M9 7H11V10H9Z"),
            ["IcPie3D"] = new Symbol("M7 2A7 4 0 1 0 15 7H7Z M10 1V5H15A6 4 0 0 0 10 1Z M1 6V10A7 4 0 0 0 15 10V7",
                "M7 2V7H15V8H13V9H3V8H1V7H0V5H1V4H3V3H5V2Z M9 1H12V2H14V3H15V4H16V5H9Z M0 9H1V10H3V11H13V10H15V9H16V12H14V13H12V14H4V13H2V12H0Z"),
            ["IcSlice"] = new Symbol("M7 1.5A6.5 6.5 0 1 0 14.5 9H7Z M10 1V6H15A6 6 0 0 0 10 1Z",
                "M7 1V9H15V11H14V13H12V14H10V15H5V14H3V13H2V11H1V5H2V3H4V2H5V1Z M9 0H12V1H14V3H15V5H16V7H9Z"),
            ["ItemLocations"] = new Symbol("M1 2H15V11H1Z M8 11V14 M5 14H11",
                "M0 1H16V12H0Z M2 3H14V10H2Z M6 12H10V14H12V15H4V14H6Z"),
            ["ItemDrive"] = new Symbol(Drive, PixelDrive),
            ["ItemFolder"] = new Symbol(Folder, PixelFolder),
            ["ItemOther"] = new Symbol(Document, PixelDocument),
            ["ItemDocuments"] = new Symbol(Document + " M6 8H10 M6 11H10", PixelDocument + " M4 8H12V9H4Z M4 11H10V12H4Z"),
            ["ItemImages"] = new Symbol("M1 2H15V14H1Z M1 12L5.5 7.5L9 11L11.5 8.5L15 12 M10 5.5H10.5",
                "M0 1H16V15H0Z M2 3H14V10H12V8H10V10H8V8H6V6H4V8H2Z M10 4H12V6H10Z"),
            ["ItemVideo"] = new Symbol("M1 2H15V14H1Z M6 5L11 8L6 11Z",
                "M0 2H16V14H0Z M5 4H7V5H9V6H11V7H12V9H11V10H9V11H7V12H5Z"),
            ["ItemAudio"] = new Symbol("M6 12A2.3 2.3 0 1 1 1.4 12A2.3 2.3 0 1 1 6 12V3L14 1.5V10.5A2.3 2.3 0 1 1 9.4 10.5A2.3 2.3 0 1 1 14 10.5",
                "M5 3H10V2H15V13H14V14H10V13H9V10H10V9H13V6H7V14H6V15H2V14H1V11H2V10H5Z"),
            ["ItemArchives"] = new Symbol("M1 2H15V5H1Z M2.5 5V14H13.5V5 M6 8H10",
                "M0 1H16V4H0Z M1 5H15V15H1Z M5 7H11V9H5Z"),
            ["ItemApps"] = new Symbol("M1 2H15V14H1Z M1 6H15 M4 4H4.2",
                "M0 1H16V15H0Z M2 6H14V13H2Z M2 3H4V4H2Z M6 3H8V4H6Z"),
            ["ItemCode"] = new Symbol("M4 4L1 8L4 12 M12 4L15 8L12 12 M9.5 2L6.5 14",
                "M3 3H5V6H3V10H5V13H3V11H1V10H0V6H1V5H3Z M11 3H13V5H15V6H16V10H15V11H13V13H11V10H13V6H11Z M8 1H10V8H8V15H6V8H8Z"),
            ["ItemData"] = new Symbol("M2 4A6 2.5 0 1 1 14 4A6 2.5 0 1 1 2 4V12A6 2.5 0 0 0 14 12V4 M2 8A6 2.5 0 0 0 14 8",
                "M4 1H12V2H14V14H12V15H4V14H2V2H4Z M3 5H13V6H3Z M3 10H13V11H3Z"),
            ["ItemSystem"] = new Symbol("M3 3H13V13H3Z M6 6H10V10H6Z M6 1V3 M10 1V3 M6 13V15 M10 13V15 M1 6H3 M1 10H3 M13 6H15 M13 10H15",
                "M2 2H5V0H7V2H9V0H11V2H14V5H16V7H14V9H16V11H14V14H11V16H9V14H7V16H5V14H2V11H0V9H2V7H0V5H2Z M5 5H11V11H5Z"),
            ["ItemLink"] = new Symbol("M6 5H4A3 3 0 1 0 4 11H6 M10 5H12A3 3 0 1 1 12 11H10 M5 8H11",
                "M2 3H6V5H2V11H6V13H2V11H0V5H2Z M10 3H14V5H16V11H14V13H10V11H14V5H10Z M4 7H12V9H4Z")
        };
    }
}
