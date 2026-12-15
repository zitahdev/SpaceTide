using System;
using System.Collections.Generic;
using System.Windows;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    internal struct ChartDisplay
    {
        internal bool? Labels, FreeSpace, OtherSpace, Legend;
        internal int Levels;   // zero uses the chart's default (adaptive for Icicle)
        internal ChartColoring? Coloring;

        internal static int MaxLevels(ChartKind kind) => kind switch
        {
            ChartKind.FolderMap => FolderMapChart.LevelCount,
            ChartKind.Sunburst => SunburstChart.LevelCount,
            ChartKind.Icicle => IcicleChart.LevelCount,
            ChartKind.Treemap => TreemapChart.DefaultDepth + 1,
            _ => 0,
        };
    }

    internal enum BarComparison { Both, Location, Parent }

    /// <summary>How the scan's threads share the processor with other programs: as any program does, or giving way to
    /// them (games and video stay smooth; a scan may take longer while they are busy).</summary>
    public enum ScanPriority { Normal, Low }

    /// <summary>The settings of Explore's filters and share bars, the treemap's light, and the scan's priority.</summary>
    public sealed partial class Settings
    {
        /// <summary>What Explore leaves out of its view of a scan (every other page sees all of it).</summary>
        internal readonly ItemFilter ExploreFilter = new ItemFilter();
        internal readonly TreemapLighting TreemapLight = new TreemapLighting();
        internal BarColoring Bars = BarColoring.Levels;
        internal string ExploreSort = "size";
        internal bool ExploreDescending = true;
        internal BarComparison CompareBars;
        internal int BoldFolderPercent;

        internal FontWeight FolderWeight(double fraction) =>
            BoldFolderPercent > 0 && fraction >= BoldFolderPercent / 100.0 ? FontWeights.Bold : FontWeights.Normal;
        internal bool ExploreChartVisible = true;
        internal readonly ChartDisplay[][] ChartDisplays = new ChartDisplay[Charts.MostPanels + 1][];
        internal readonly uint[] BarLevels = (uint[])ShareBars.DefaultLevels.Clone();
        public ScanPriority ScanPriority;

        internal ChartColoring ChartColoringFor(ChartKind kind)
        {
            var mode = Appearance(kind).Mode;
            if (mode == ColorMode.Type) return ChartColoring.FileTypes;
            if (mode == ColorMode.Age) return ChartColoring.Activity;
            if (kind == ChartKind.Treemap && TreemapExtensions) return ChartColoring.Extensions;
            if (kind == ChartKind.Sunburst)
            {
                if (SunburstColorGrouping == SunburstGrouping.Folders) return ChartColoring.Folders;
                if (SunburstColorGrouping == SunburstGrouping.Files) return ChartColoring.Files;
            }
            return ChartColoring.Items;
        }

        internal void SetChartColoring(ChartKind kind, ChartColoring coloring)
        {
            var mode = ChartAppearance.ModeFor(coloring);
            Appearance(kind).Mode = mode;
            if (mode != ColorMode.Folder) return;
            if (kind == ChartKind.Treemap) TreemapExtensions = coloring == ChartColoring.Extensions;
            if (kind == ChartKind.Sunburst)
                SunburstColorGrouping = coloring == ChartColoring.Folders ? SunburstGrouping.Folders :
                    coloring == ChartColoring.Files ? SunburstGrouping.Files : SunburstGrouping.Items;
        }

        void ReadExplore(Dictionary<string, string> map)
        {
            string Get(string key) => map.TryGetValue(key, out string value) ? value : null;
            ExploreFilter.Read(Get);
            TreemapLight.Read(Get);
            // Earlier versions omitted the accent setting but always saved the chart.
            Bars = Choice(map, "BarColoring", map.ContainsKey("Chart") ? BarColoring.Accent : BarColoring.Levels);
            ExploreSort = Get("ExploreSort") ?? "size";
            ExploreDescending = Bool(map, "ExploreDescending", true);
            CompareBars = Choice(map, "BarComparison", BarComparison.Both);
            int percent = Int(map, "BoldFolderPercent", 0);
            BoldFolderPercent = percent is 5 or 10 or 25 or 50 ? percent : 0;
            ExploreChartVisible = Bool(map, "ExploreChartVisible", true);
            Array.Copy(ShareBars.Read(Get("BarLevelColours")), BarLevels, ShareBars.LevelCount);
            ScanPriority = Choice(map, "ScanPriority", ScanPriority.Normal);
            for (int pane = 0; pane <= ExtraCharts.Length; pane++)
                foreach (var chart in Charts.All)
                {
                    string key = $"ChartPane.{pane}.{chart.Kind}.";
                    var options = new ChartDisplay
                    {
                        Labels = TryBool(key + "Labels"),
                        Levels = Math.Max(0, Math.Min(ChartDisplay.MaxLevels(chart.Kind), Int(map, key + "Levels", 0))),
                        FreeSpace = TryBool(key + "FreeSpace"),
                        OtherSpace = TryBool(key + "OtherSpace"),
                        Legend = TryBool(key + "Legend"),
                    };
                    if (Enum.TryParse(Get(key + "Coloring"), out ChartColoring coloring) && Enum.IsDefined(typeof(ChartColoring), coloring))
                        options.Coloring = coloring;
                    if (options.Labels.HasValue || options.Levels > 0 || options.Coloring.HasValue || options.FreeSpace.HasValue ||
                        options.OtherSpace.HasValue || options.Legend.HasValue)
                        (ChartDisplays[pane] ??= new ChartDisplay[Charts.All.Length])[(int)chart.Kind] = options;
                }

            bool? TryBool(string key) => bool.TryParse(Get(key), out bool value) ? value : (bool?)null;
        }

        void WriteExplore(Action<string, object> w)
        {
            ExploreFilter.Write(w);
            TreemapLight.Write(w);
            w("BarColoring", Bars);
            if (ExploreSort != "size") w("ExploreSort", ExploreSort);
            if (!ExploreDescending) w("ExploreDescending", false);
            if (CompareBars != BarComparison.Both) w("BarComparison", CompareBars);
            if (BoldFolderPercent != 0) w("BoldFolderPercent", BoldFolderPercent);
            if (!ExploreChartVisible) w("ExploreChartVisible", false);
            string levels = ShareBars.Save(BarLevels);
            if (levels != null) w("BarLevelColours", levels);
            if (ScanPriority != ScanPriority.Normal) w("ScanPriority", ScanPriority);
            for (int pane = 0; pane <= ExtraCharts.Length; pane++)
            {
                var displays = ChartDisplays[pane];
                if (displays == null) continue;
                foreach (var chart in Charts.All)
                {
                    var options = displays[(int)chart.Kind];
                    string key = $"ChartPane.{pane}.{chart.Kind}.";
                    if (options.Labels.HasValue) w(key + "Labels", options.Labels.Value);
                    if (options.Levels != 0) w(key + "Levels", options.Levels);
                    if (options.Coloring.HasValue) w(key + "Coloring", options.Coloring.Value);
                    if (options.FreeSpace.HasValue) w(key + "FreeSpace", options.FreeSpace.Value);
                    if (options.OtherSpace.HasValue) w(key + "OtherSpace", options.OtherSpace.Value);
                    if (options.Legend.HasValue) w(key + "Legend", options.Legend.Value);
                }
            }
        }
    }
}
