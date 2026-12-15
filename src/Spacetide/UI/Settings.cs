using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    public enum UiScaleMode { Auto, Compact, Normal, Large }
    public enum IconTheme { SpaceTide, Outline, Pixel }
    public enum SidebarColors { Neutral, Accent, Multicolor }
    internal enum FileDateStyle { Relative, Date, Time, Seconds }
    public enum TaskAnimation { Spinner, Chomper, Pulse, Still }
    public enum BarMotion { Automatic, Sweep, Blocks, Chomper, Still }

    /// <summary>What happens to the last scan when the app starts: brought up to date behind the page, brought up to
    /// date with the scan's own progress card (as F5), or shown as it was.</summary>
    public enum StartUpdate { Background, Visible, Off }

    /// <summary>The pictures the Explore page can show of a folder.  New ones go at the end: the settings keep the
    /// choice by name, and the page keeps its charts in this order.</summary>
    public enum TreeMeasure { Bytes, Files, Percentage }

    internal enum ChartPosition { Right, Bottom, Left, Top }

    public enum ChartKind { Sunburst, Treemap, Icicle, Bars, Bubbles, Flow, Squares, Scatter, Cloud, Timeline, Sizes, Kinds, FolderMap, Pie, Pie3D }

    /// <summary>What each chart is called, its icon, and what it is good for - one line, as the chart menu says it.</summary>
    public static class Charts
    {
        public sealed class Info
        {
            public ChartKind Kind;
            public string Icon = "";
            internal string Title, Description;
            public string Name => Words.Get(Title);
            public string About => Words.Get(Description);
        }

        static Info C(ChartKind kind, string name, string icon, string about) => new Info { Kind = kind, Title = name, Icon = icon, Description = about };

        /// <summary>In the order of <see cref="ChartKind"/>.</summary>
        public static readonly Info[] All =
        {
            C(ChartKind.Sunburst, "Sunburst", "IcPie", "One ring per folder level. Larger slices use more space."),
            C(ChartKind.Treemap, "Treemap", "IcTreemap", "Larger tiles show files that use more space."),
            C(ChartKind.Icicle, "Icicle", "IcIcicle", "Compare folder sizes in columns, one per level."),
            C(ChartKind.Bars, "Bars", "IcBars", "The largest items in order, with each bar showing its contents."),
            C(ChartKind.Bubbles, "Bubbles", "IcBubbles", "Each folder is a circle containing its files and subfolders."),
            C(ChartKind.Flow, "Flow", "IcFlow", "Bands connect folders to their contents. Wider bands use more space."),
            C(ChartKind.Squares, "Squares", "IcSquares", "Each square represents the same amount of space."),
            C(ChartKind.Scatter, "Scatter", "IcScatter", "Compare file size with the date last changed."),
            C(ChartKind.Cloud, "Name cloud", "IcCloud", "Larger names show items that use more space."),
            C(ChartKind.Timeline, "Timeline", "IcTimeline", "Space used by month or year of last change."),
            C(ChartKind.Sizes, "File sizes", "IcSizes", "Space used by files in each size range."),
            C(ChartKind.Kinds, "Kinds", "IcKinds", "Space used by each file type."),
            C(ChartKind.FolderMap, "Folder map", "IcFolderMap", "Nested folders by size, with a color for each level"),
            C(ChartKind.Pie, "Pie", "IcSlice", "Compare files and folders at one level by their share of space."),
            C(ChartKind.Pie3D, "3D pie", "IcPie3D", "See each item’s share of the folder as a slice of a raised pie."),
        };

        public static Info Of(ChartKind kind) => All[(int)kind];

        internal const int ShortcutCount = 4;
        /// <summary>How many charts Explore can add beside its own: four at once in all.</summary>
        internal const int MostPanels = 3;
        static readonly ChartKind[] DefaultOrder = new[] { ChartKind.Sunburst, ChartKind.Treemap, ChartKind.FolderMap, ChartKind.Bars }
            .Concat(All.Select(c => c.Kind)).Distinct().ToArray();

        internal static ChartKind[] ReadOrder(string saved)
        {
            if (string.IsNullOrEmpty(saved)) return (ChartKind[])DefaultOrder.Clone();
            var order = new List<ChartKind>();
            foreach (string token in saved.Split(','))
            {
                var chart = All.FirstOrDefault(c => string.Equals(c.Kind.ToString(), token.Trim(), StringComparison.OrdinalIgnoreCase));
                if (chart != null && !order.Contains(chart.Kind)) order.Add(chart.Kind);
            }
            return order.Concat(DefaultOrder).Distinct().ToArray();
        }

        /// <summary>The charts added beside Explore's own, as saved: known names only, in their order, at most MostPanels.</summary>
        internal static ChartKind[] ReadPanels(string saved)
        {
            var panels = new List<ChartKind>();
            foreach (string token in saved.Split(','))
            {
                var chart = All.FirstOrDefault(c => string.Equals(c.Kind.ToString(), token.Trim(), StringComparison.OrdinalIgnoreCase));
                if (chart != null && panels.Count < MostPanels) panels.Add(chart.Kind);
            }
            return panels.ToArray();
        }

        // The position is a gap in the order before removal. Adjacent gaps leave the chart in place.
        internal static bool Move(ChartKind[] order, ChartKind kind, int gap)
        {
            int from = Array.IndexOf(order, kind);
            if (from < 0 || gap < 0 || gap > order.Length) return false;
            int to = gap > from ? gap - 1 : gap;
            if (to == from) return false;
            if (from < to) Array.Copy(order, from + 1, order, from, to - from);
            else Array.Copy(order, to, order, to + 1, from - to);
            order[to] = kind;
            return true;
        }
    }

    /// <summary>
    /// User preferences, stored as a small key=value file in %LOCALAPPDATA%\SpaceTide\settings.ini.
    /// Test and screenshot modes never read or write it (<see cref="Disabled"/>).
    /// </summary>
    public sealed partial class Settings
    {
        public static Settings Current { get; private set; } = new Settings();
        public static bool Disabled;

        /// <summary>
        /// What this SpaceTide last read from the file or wrote to it, as it writes it.  Two copies can run at once (the
        /// tray copy and one Explorer's "Analyze with SpaceTide" started); each saves only what it changed itself and
        /// keeps what the other saved since, instead of the last one to save putting back everything it read at start.
        /// Null for settings not read from the file (Reset), which are saved whole.
        /// </summary>
        List<KeyValuePair<string, string>> _baseline;

        /// <summary>The file as this SpaceTide last read or wrote it: what is different there now another copy saved.</summary>
        Dictionary<string, string> _seenOnDisk;

        /// <summary>A save that waited while SpaceTide's data drive was searched for deleted files (AppData.HoldWrites).</summary>
        bool _savePending;

        static Settings() => AppData.HoldEnded += () =>
        {
            var current = Current;
            if (current._savePending && !AppData.WritesHeld) current.Save();
        };

#if TESTS   // the developer copy only: a test that saved through Current leaves it as a command finds it, read from no file
        internal void ForgetFile() { _baseline = null; _seenOnDisk = null; _savePending = false; }
#endif

        // ---- start-up
        public string DisplayLanguage = "";   // empty follows the Windows display language
        public bool ReopenLastScan = true;      // show the saved scan when the app starts
        public StartUpdate UpdateAtStart = StartUpdate.Off;   // F5 refreshes the saved results unless the user opts in
        public bool AlwaysAdmin;                // "Start as administrator": ask Windows for those rights at every start (off unless switched on)
        public bool HideAdminNotice;            // "Show reminder at startup" is off
        public bool FollowChanges;              // background follower keeps the change record going while the app is closed

        // ---- scanning
        public ScanMethod ScanWith = ScanMethod.Auto;
        internal IgnoredPaths Exclusions = IgnoredPaths.Empty;
        public int ScanThreads;                 // 0 = automatic
        public bool JournalRefresh = true;      // F5 lists only what changed
        public bool DuplicatesFromDrive = true; // Duplicates, as an administrator: read plain files straight from the drive (RawFiles)

        // ---- appearance
        // Simple view keeps just Overview, Explore, Search and Rename with compact chart controls.
        public bool Simple;
        public ThemeMode Theme = ThemeMode.Dark;    // dark unless the user picks another
        /// <summary>The look while the app is dark, and the look while it is light, by name (UI.Theme.Looks).  Empty:
        /// the first of each, which is the easiest to read.</summary>
        public string DarkTheme = "", LightTheme = "";
        public IconTheme Icons = IconTheme.SpaceTide;
        public SidebarColors SidebarIcons = SidebarColors.Neutral;
        public bool ThemeChosen;                    // the user picked the theme (earlier versions saved their default, Follow Windows)
        public bool ClassicLayout;
        internal bool WindowsTheme => Theme == ThemeMode.Classic || Theme == ThemeMode.ClassicDark;
        internal bool UseClassicLayout => ClassicLayout || WindowsTheme;
        public UiScaleMode UiScale = UiScaleMode.Auto;
        public double Zoom = 1.0;               // Ctrl and + / -: on top of UiScale, 0.7 to 1.6
        public bool ShowMemory = true;          // the memory SpaceTide uses, at the top right of the window
        public bool Animations = true;          // pages fade in and notifications slide into view
        public ChartKind Chart = ChartKind.Treemap;
        internal ChartKind[] ChartOrder = Charts.ReadOrder(null);
        internal ChartKind[] ExtraCharts = new ChartKind[0];   // the charts added beside Explore's own, in their order
        public bool ChartNames = true;          // names drawn on the charts
        internal SunburstGrouping SunburstColorGrouping;
        internal readonly ChartAppearance Treemap = new ChartAppearance();
        readonly ChartAppearance[] _appearances = new ChartAppearance[Charts.All.Length];
        internal ChartAppearance Appearance(ChartKind kind) => kind == ChartKind.Treemap ? Treemap :
            _appearances[(int)kind] ??= new ChartAppearance(kind, Treemap);

        internal readonly SortedDictionary<string, RenamePreset> RenamePresets = new SortedDictionary<string, RenamePreset>(StringComparer.OrdinalIgnoreCase);

        internal List<ChartKind> DeleteChartPreset(string name)
        {
            var changed = new List<ChartKind>();
            if (!Treemap.RemovePreset(name)) return changed;
            foreach (var chart in Charts.All)
            {
                var appearance = chart.Kind == ChartKind.Treemap ? Treemap : _appearances[(int)chart.Kind];
                if (appearance?.ResetDeletedPreset(name) == true) changed.Add(chart.Kind);
            }
            return changed;
        }

        internal bool TreemapExtensions = true;
        internal bool TreemapFreeSpace = true, TreemapOtherSpace, TreemapLegend = true;
        internal int FolderMapLevels = 7;
        internal bool FolderMapFreeSpace = true;
        internal int TreemapHeightPercent = 50;
        internal const ChartPosition DefaultChartPosition = ChartPosition.Bottom;
        internal ChartPosition ExploreChartPosition = DefaultChartPosition;
        internal bool ChartStacked => ExploreChartPosition == ChartPosition.Top || ExploreChartPosition == ChartPosition.Bottom;
        internal int ExploreTreeWidth = 55;
        /// <summary>The folder tree's columns in their order ("name,bar,size,..."); empty for the usual ones.</summary>
        internal string ExploreColumns = "";
        internal int LiveScanTreeWidth = 52;
        /// <summary>The list of pages and tools beside every page, in design units (the divider at its edge).</summary>
        internal int SidebarWidth = MainWindow.SidebarStandard;
        internal bool SidebarHidden;
        internal readonly Dictionary<string, int> DividerWidths = new Dictionary<string, int>();
        internal readonly Dictionary<string, string> SectionLayouts = new Dictionary<string, string>();
        public bool LogicalSize;
        public bool HideEmptyFolders;
        public bool TreeFreeSpace, TreeUnaccounted, TreeHardLinks;
        public bool ResolvePermissionAccounts = true;
        public TreeMeasure ExploreMeasure;
        public int DisplayUnit;
        public int DecimalPlaces = -1;
        internal FileDateStyle FileDates;

        // Only the Last change columns use this preference. Scan times, filters and exports keep their own formats.
        internal string LastChange(long fileTime)
        {
            if (FileDates == FileDateStyle.Relative) return Format.Age(fileTime);
            var date = Format.FromFileTime(fileTime);
            if (date == DateTime.MinValue) return "";
            string pattern = FileDates == FileDateStyle.Date ? "yyyy-MM-dd" :
                FileDates == FileDateStyle.Time ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd HH:mm:ss";
            return date.ToString(pattern, CultureInfo.CurrentCulture);
        }

        public bool DecimalUnits;               // GB = 1000^3 instead of 1024^3

        // ---- history (growth log)
        public bool KeepHistory = true;
        public int HistoryKeepDays;             // 0 = keep every scan for ever (the default)
        internal int UndoHistoryLimit;
        public bool HistoryThin;                // keep fewer of the older scans (one a day after a day, one a week after a month)
        public int HistoryMinFolderMB = 1;      // smallest folder recorded
        public int RecentDays = 30;
        readonly int[] _pageSizes = new int[PageSizes.Options.Length];

        internal int PageSize(PagedList list)
        {
            int value = _pageSizes[(int)list];
            return value == 0 ? PageSizes.Default(list) : value;
        }

        internal bool SetPageSize(PagedList list, int size)
        {
            if (size < 1 || size > PageSizes.Options[(int)list].Maximum) return false;
            _pageSizes[(int)list] = size;
            return true;
        }

        // ---- in the background (all off unless the user switches them on)
        public bool TrayMode;                   // closing the window leaves an icon in the notification area
        public bool OneJobAtATime;
        public TaskAnimation Animation = TaskAnimation.Spinner;
        public BarMotion ProgressStyle = BarMotion.Automatic;
        /// <summary>When scans are made by themselves: every so many hours, or daily, weekly or monthly at a time.</summary>
        public ScanSchedule Schedule = new ScanSchedule();
        /// <summary>When that was last chosen: a time of day set today is first due after now, and a drive never
        /// scanned waits for its first scheduled time instead of being scanned the minute the setting is made.</summary>
        public DateTime ScheduleSince;
        /// <summary>The scheduled scans are of every drive of this PC, not only of what was scanned last.</summary>
        public bool ScheduleAllDrives;
        // Selected drives are an exclusive scope. Keep both the letter and volume identity:
        // an unplugged disk's replacement must never be scanned under its old schedule.
        public bool ScheduleSelected;
        public readonly Dictionary<char, string> ScheduleVolumes = new Dictionary<char, string>();
        internal bool WatchesDrive(char letter)
        {
            return ScheduleVolumes.TryGetValue(letter, out string id) && !string.IsNullOrEmpty(id) &&
                string.Equals(id, VolumeInfo.VolumeName(letter), StringComparison.OrdinalIgnoreCase);
        }
        /// <summary>The schedule of earlier versions - every 1, 6 or 24 hours, 0 = never - as part of the one above.</summary>
        public int CheckEveryHours
        {
            get => Schedule.Kind == ScheduleKind.Every ? Schedule.Hours : 0;
            set => Schedule = value > 0 ? new ScanSchedule { Kind = ScheduleKind.Every, Hours = value } : new ScanSchedule();
        }
        internal int LowSpacePercent = 10;
        public int AlertGB = 5;                 // a notification when used space grows by this much between checks (0 = never)
        public bool StartInTray;                // start with Windows, in the notification area
        public bool TrayHintShown;              // the one-time "still running here" notification was shown
        public bool TrayAsked;                  // asked at the first close whether to close or wait in the notification area

        // ---- drives and folders scanned together (scan targets joined with '|'), the last one first
        public readonly List<string> ScanSets = new List<string>();
        const int MaxSets = 12;
        /// <summary>What was on screen last (a scan target): the scan the app opens with and always keeps up to date -
        /// not simply the newest saved scan, which a check of another scan in the background may have saved since.</summary>
        public string LastScan = "";

        // ---- searches made on the Search page, the last one first (offered again while the box is empty)
        public readonly List<string> RecentSearches = new List<string>();
        public bool RememberSearches = true;    // off: new searches are not kept (the ones kept stay until cleared)
        public const int MaxSearches = 12;

        // ---- lists: column widths the user set by dragging, per list ("apps" -> "version:120,installed:96")
        public readonly Dictionary<string, string> ColumnWidths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // ---- window
        public double WinLeft = double.NaN, WinTop = double.NaN, WinWidth = double.NaN, WinHeight = double.NaN;
        public bool WinMaximized;
        public int WinLayout;                   // 2 = saved by a version that starts at half the screen (older sizes are not restored)

        static string FilePath => Path.Combine(App.DataDir, "settings.ini");

        internal static IgnoredPaths ReadExclusions() => ReadExclusions(OnDisk());

        static IgnoredPaths ReadExclusions(Dictionary<string, string> map) =>
            map != null && map.TryGetValue("IgnoredPaths", out var paths) ? new IgnoredPaths(ScanSet.Parts(paths)) : IgnoredPaths.Empty;

        public static void Load()
        {
            if (Disabled)
            {
                Current.Simple = false;   // test and screenshot runs show every tool
                return;
            }
            Current = Read(FilePath);
            Current._baseline = Current.Entries();
            Current.Apply();
            Snapshots.ReadRetention = ReadRetention;
        }

        /// <summary>
        /// The history's retention as the file says now: another SpaceTide (the tray copy and a window, say) may have
        /// changed it since this one read it, and old scans are deleted by it.  This copy's own when the file cannot be read.
        /// </summary>
        static (int KeepDays, bool ThinOut) ReadRetention()
        {
            var current = Current;
            var map = OnDisk();
            if (map == null) return (current.HistoryKeepDays, current.HistoryThin);
            return (Math.Max(0, Int(map, "HistoryKeepDays", 0)), Bool(map, "HistoryThin", false));
        }

        /// <summary>The settings a file holds; the defaults where there is none yet, or it cannot be read.  A file that
        /// cannot be read (another SpaceTide saving it at that moment) is tried again; one that still cannot be read is
        /// copied to settings.ini.unreadable first, so the defaults saved later do not take the only copy.</summary>
        internal static Settings Read(string file)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return ReadOnce(file); }
                catch when (attempt < 3) { System.Threading.Thread.Sleep(150); }
                catch
                {
                    try { File.Copy(file, file + ".unreadable", true); } catch { }
                    return new Settings();
                }
            }
        }

        static Settings ReadOnce(string file)
        {
            var s = new Settings();
            {
                if (File.Exists(file))
                {
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in File.ReadAllLines(file))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                    s._seenOnDisk = new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
                    // Files written before said AlwaysAdmin=True, the default then, whether anybody chose it or not.  The
                    // switch has a new name, so that only a choice made in Settings asks for administrator rights at every start.
                    if (map.TryGetValue("DisplayLanguage", out var language)) s.DisplayLanguage = Words.Preference(language);
                    s.AlwaysAdmin = Bool(map, "StartAsAdmin", false);
                    s.HideAdminNotice = Bool(map, "HideAdminNotice", false);
                    s.ReopenLastScan = Bool(map, "ReopenLastScan", true);
                    // Older releases wrote Background (and RefreshOnStart=True) even when nobody chose it.
                    // Visible was always an explicit choice. Background now needs an opt-in from the updated app.
                    if (map.TryGetValue("UpdateAtStart", out var ua) && Enum.TryParse(ua, out StartUpdate mode) &&
                        (mode == StartUpdate.Visible || (mode == StartUpdate.Background && Bool(map, "StartupRefreshChosen", false))))
                        s.UpdateAtStart = mode;
                    s.FollowChanges = Bool(map, "FollowChanges", false);
                    if (map.TryGetValue("ScanWith", out var sw) && Enum.TryParse(sw, out ScanMethod sm)) s.ScanWith = sm;
                    s.Exclusions = ReadExclusions(map);
                    s.ScanThreads = Int(map, "ScanThreads", 0);
                    if (s.ScanThreads < 0 || s.ScanThreads > 64) s.ScanThreads = 0;
                    s.JournalRefresh = Bool(map, "JournalRefresh", true);
                    s.DuplicatesFromDrive = Bool(map, "DuplicatesFromDrive", true);
                    s.Simple = Bool(map, "Simple", false);   // settings from before the simple view: every tool, as it was
                    // a theme the user picked; what versions before this one saved by themselves (Follow Windows) becomes dark
                    s.ThemeChosen = Bool(map, "ThemeChosen", false);
                    if (s.ThemeChosen && map.TryGetValue("Theme", out var th) && Enum.TryParse(th, out ThemeMode tm)) s.Theme = tm;
                    s.DarkTheme = map.TryGetValue("DarkTheme", out var dark) ? dark : "";
                    s.LightTheme = map.TryGetValue("LightTheme", out var lightLook) ? lightLook : "";
                    s.Icons = Choice(map, "IconTheme", IconTheme.SpaceTide);
                    s.SidebarIcons = Choice(map, "SidebarIcons", SidebarColors.Neutral);
                    s.ClassicLayout = Bool(map, "ClassicLayout", false);
                    if (map.TryGetValue("UiScale", out var us) && Enum.TryParse(us, out UiScaleMode um)) s.UiScale = um;
                    if (map.TryGetValue("Zoom", out var zs) && double.TryParse(zs, NumberStyles.Float, CultureInfo.InvariantCulture, out double z)) s.Zoom = ClampZoom(z);
                    s.ShowMemory = Bool(map, "ShowMemory", true);
                    s.Animations = Bool(map, "Animations", true);
                    // "Treemap=True" is how versions with only two charts stored the choice
                    if (map.TryGetValue("Chart", out var ck) && Enum.TryParse(ck, out ChartKind kind) && Enum.IsDefined(typeof(ChartKind), kind)) s.Chart = kind;
                    else if (!Bool(map, "Treemap", true)) s.Chart = ChartKind.Sunburst;
                    s.ChartNames = Bool(map, "ChartNames", true);
                    if (map.TryGetValue("ChartOrder", out var order)) s.ChartOrder = Charts.ReadOrder(order);
                    if (map.TryGetValue("ExtraCharts", out var extra)) s.ExtraCharts = Charts.ReadPanels(extra);
                    s.Treemap.Theme = Choice(map, "TreemapTheme", ChartTheme.Prism);
                    s.TreemapExtensions = Bool(map, "TreemapExtensions", true);
                    // Older versions chose a position per chart family. Keep the layout the user last saw.
                    bool wasMap = s.Chart == ChartKind.Treemap || s.Chart == ChartKind.FolderMap;
                    bool wasBelow = wasMap ? Bool(map, "TreemapBelow", true) : Bool(map, "OtherChartsBelow", false);
                    s.ExploreChartPosition = Choice(map, "ExploreChartPosition", wasBelow ? ChartPosition.Bottom : ChartPosition.Right);
                    s.ExploreTreeWidth = Math.Max(1, Math.Min(99, Int(map, "ExploreTreeWidth", 55)));
                    if (map.TryGetValue("ExploreColumns", out var columns)) s.ExploreColumns = columns;
                    s.LiveScanTreeWidth = Math.Max(1, Math.Min(99, Int(map, "LiveScanTreeWidth", 52)));
                    s.SidebarWidth = MainWindow.ClampSidebar(Int(map, "SidebarWidth", MainWindow.SidebarStandard));
                    s.SidebarHidden = Bool(map, "SidebarHidden", false);
                    foreach (var entry in map)
                        if (entry.Key.StartsWith("PaneLayout.", StringComparison.Ordinal) && entry.Value.Length <= 512)
                            s.SectionLayouts[entry.Key.Substring("PaneLayout.".Length)] = entry.Value;
                    foreach (var section in DividerSizes.Sections)
                    {
                        int width = Int(map, "Divider." + section.Key, 0);
                        if (Array.Exists(DividerSizes.Sizes, size => size.Width == width)) s.DividerWidths[section.Key] = width;
                    }
                    s.FolderMapLevels = Math.Max(1, Math.Min(7, Int(map, "FolderMapLevels", 7)));
                    s.FolderMapFreeSpace = Bool(map, "FolderMapFreeSpace", true);
                    s.TreemapFreeSpace = Bool(map, "TreemapFreeSpace", true);
                    s.TreemapOtherSpace = Bool(map, "TreemapOtherSpace", false);
                    s.TreemapLegend = Bool(map, "TreemapLegend", true);
                    s.TreemapHeightPercent = Math.Max(1, Math.Min(99, Int(map, "TreemapHeightPercent", 50)));
                    s.Treemap.Gradient = Choice(map, "TreemapGradient", TileGradient.Glow);
                    s.Treemap.Strength = Choice(map, "TreemapStrength", GradientStrength.Strong);
                    if (map.TryGetValue("TreemapColours", out var colours)) s.Treemap.ReadColours(colours);
                    s.LogicalSize = Bool(map, "LogicalSize", false);
                    s.DecimalUnits = Bool(map, "DecimalUnits", false);
                    s.FileDates = Choice(map, "FileDates", FileDateStyle.Relative);
                    s.HideEmptyFolders = Bool(map, "HideEmptyFolders", false);
                    s.TreeFreeSpace = Bool(map, "TreeFreeSpace", false);
                    s.TreeUnaccounted = Bool(map, "TreeUnaccounted", false);
                    s.TreeHardLinks = Bool(map, "TreeHardLinks", false);
                    s.ResolvePermissionAccounts = Bool(map, "ResolvePermissionAccounts", true);
                    s.ExploreMeasure = (TreeMeasure)Math.Max(0, Math.Min(2, Int(map, "ExploreMeasure", 0)));
                    s.DisplayUnit = Math.Max(0, Math.Min(6, Int(map, "DisplayUnit", 0)));
                    s.DecimalPlaces = Math.Max(-1, Math.Min(3, Int(map, "DecimalPlaces", -1)));
                    if (map.TryGetValue("SunburstColorGrouping", out var grouping) &&
                        Enum.TryParse(grouping, out SunburstGrouping parsedGrouping) && Enum.IsDefined(typeof(SunburstGrouping), parsedGrouping))
                        s.SunburstColorGrouping = parsedGrouping;
                    s.KeepHistory = Bool(map, "KeepHistory", true);
                    // "HistoryDays" (365 by default) was the limit of versions that thinned the history out by themselves;
                    // it is not carried over: every scan is now kept unless the user sets a limit here.
                    s.HistoryKeepDays = Int(map, "HistoryKeepDays", 0);
                    if (s.HistoryKeepDays < 0) s.HistoryKeepDays = 0;
                    s.UndoHistoryLimit = Int(map, "UndoHistoryLimit", 0);
                    if (s.UndoHistoryLimit != 100 && s.UndoHistoryLimit != 1000 && s.UndoHistoryLimit != 10000) s.UndoHistoryLimit = 0;
                    s.HistoryThin = Bool(map, "HistoryThin", false);
                    s.HistoryMinFolderMB = Int(map, "HistoryMinFolderMB", 1);
                    if (s.HistoryMinFolderMB < 1 || s.HistoryMinFolderMB > 1024) s.HistoryMinFolderMB = 1;
                    s.TrayMode = Bool(map, "TrayMode", false);
                    s.CheckEveryHours = Int(map, "CheckEveryHours", 0);
                    if (s.CheckEveryHours != 1 && s.CheckEveryHours != 6 && s.CheckEveryHours != 24) s.CheckEveryHours = 0;
                    // the schedule of this version, where there is one (else the hours above, as earlier versions saved them)
                    if (map.TryGetValue("Schedule", out var schedule)) s.Schedule = ScanSchedule.Parse(schedule);
                    s.OneJobAtATime = Bool(map, "OneJobAtATime", false);
                    s.ProgressStyle = Choice(map, "ProgressStyle", BarMotion.Automatic);
                    if (map.TryGetValue("TaskAnimation", out var animation) && Enum.TryParse(animation, out TaskAnimation style) &&
                        Enum.IsDefined(typeof(TaskAnimation), style)) s.Animation = style;
                    s.ScheduleAllDrives = Bool(map, "ScheduleAllDrives", false);
                    s.ScheduleSelected = Bool(map, "ScheduleSelected", false);
                    for (char drive = 'A'; drive <= 'Z'; drive++)
                        if (map.TryGetValue("ScheduleVolume." + drive, out var id) && id.Length > 0)
                            s.ScheduleVolumes[drive] = id;
                    if (map.TryGetValue("ScheduleSince", out var since) && long.TryParse(since, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sinceTicks) &&
                        sinceTicks > 0 && sinceTicks < DateTime.MaxValue.Ticks) s.ScheduleSince = new DateTime(sinceTicks);
                    int low = Int(map, "LowSpacePercent", 10);
                    s.LowSpacePercent = low is 5 or 10 or 15 or 20 ? low : 10;
                    s.AlertGB = Int(map, "AlertGB", 5);
                    if (s.AlertGB < 0 || s.AlertGB > 10000) s.AlertGB = 5;
                    s.StartInTray = Bool(map, "StartInTray", false);
                    s.TrayHintShown = Bool(map, "TrayHintShown", false);
                    s.TrayAsked = Bool(map, "TrayAsked", false);
                    s.RecentDays = Int(map, "RecentDays", 30);
                    if (s.RecentDays < 1 || s.RecentDays > 3650) s.RecentDays = 30;
                    foreach (var option in PageSizes.Options)
                        s.SetPageSize(option.List, Int(map, "PageSize." + option.List, option.Default));
                    s.WinLeft = Dbl(map, "WinLeft");
                    s.WinTop = Dbl(map, "WinTop");
                    s.WinWidth = Dbl(map, "WinWidth");
                    s.WinHeight = Dbl(map, "WinHeight");
                    s.WinMaximized = Bool(map, "WinMaximized", false);
                    s.WinLayout = Int(map, "WinLayout", 0);
                    foreach (var kv in map)
                    {
                        if (kv.Key.StartsWith("Cols.", StringComparison.OrdinalIgnoreCase) && kv.Key.Length > 5) s.ColumnWidths[kv.Key.Substring(5)] = kv.Value;
                        else if (kv.Key.StartsWith(RenamePreset.Prefix, StringComparison.OrdinalIgnoreCase) &&
                            RenamePreset.Read(kv.Value) is RenamePreset rules && string.Equals(kv.Key, rules.Key, StringComparison.OrdinalIgnoreCase))
                            s.RenamePresets[rules.Name] = rules;
                        else if (kv.Key.StartsWith("TreemapPreset.", StringComparison.OrdinalIgnoreCase)) s.Treemap.ReadPreset(kv.Value);
                    }
                    if (map.TryGetValue("TreemapPreset", out var preset))
                    {
                        if (s.Treemap.Theme == ChartTheme.Custom && preset.Length != 0) s.Treemap.SelectPreset(preset);
                    }
                    else s.Treemap.ImportPreviousCustom();
                    if (s.Treemap.Theme == ChartTheme.Original) s.Treemap.Theme = ChartTheme.Prism;
                    // The old shared choice seeded every chart until each one could save its own.
                    var legacyColorMode = Choice(map, "ColorMode", ColorMode.Folder);
                    foreach (var chart in Charts.All)
                    {
                        string key = "Appearance." + chart.Kind + ".";
                        var appearance = s.Appearance(chart.Kind);
                        if (chart.Kind != ChartKind.FolderMap)
                            appearance.Mode = Choice(map, key + "ColorMode", legacyColorMode);
                        if (chart.Kind == ChartKind.Treemap || !map.ContainsKey(key + "Theme")) continue;
                        appearance.Theme = Choice(map, key + "Theme", ChartTheme.Original);
                        appearance.Detail = Math.Max(0, Math.Min(2, Int(map, key + "Detail", appearance.DefaultDetail)));
                        if (map.TryGetValue(key + "Colours", out var custom)) appearance.ReadColours(custom);
                        if (appearance.Theme == ChartTheme.Custom && map.TryGetValue(key + "Preset", out var name))
                            appearance.SelectPreset(name);
                    }
                    s.ReadExplore(map);
                    s.LastScan = map.TryGetValue("LastScan", out var last) ? last : "";
                    for (int i = 0; i < MaxSets; i++)
                        if (map.TryGetValue("Set." + i, out var set) && ScanSet.IsSet(set) && !s.ScanSets.Contains(set, StringComparer.OrdinalIgnoreCase)) s.ScanSets.Add(set);
                    for (int i = 0; i < MaxSearches; i++)
                        if (map.TryGetValue("Search." + i, out var q) && q.Length > 0 && !s.RecentSearches.Contains(q, StringComparer.OrdinalIgnoreCase)) s.RecentSearches.Add(q);
                    s.RememberSearches = Bool(map, "RememberSearches", true);
                }
            }
            return s;
        }

        // Settings can retain a section's controls until another page saves a preference.
        int _revision;
        internal int Revision => System.Threading.Volatile.Read(ref _revision);

        public void Save() => TrySave();

        internal bool TrySave()
        {
            System.Threading.Interlocked.Increment(ref _revision);
            Apply();
            if (Disabled) return true;
            // nothing of SpaceTide's own goes on a drive while its deleted files are looked for: saved when that ends
            if (AppData.WritesHeld) { _savePending = true; return true; }
            _savePending = false;
            try
            {
                var ours = Entries();
                var sb = new StringBuilder();
                var merged = _baseline == null ? ours : Merge(ours, _baseline, _seenOnDisk, OnDisk());
                foreach (var kv in merged)
                    sb.Append(kv.Key).Append('=').Append(kv.Value).AppendLine();
                // a whole new file, on the drive, then put in place of the old one in one step: a crash, a power cut or a
                // full disk while saving leaves the old settings, never a cut-short file
                string tmp = FilePath + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                Snapshots.ReplaceWith(tmp, FilePath);
                _baseline = ours;
                _seenOnDisk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in merged) _seenOnDisk[kv.Key] = kv.Value.Trim();
                return true;
            }
            catch { return false; }
        }

        /// <summary>The file as another SpaceTide may have saved it since; null when there is none or it cannot be read.</summary>
        static Dictionary<string, string> OnDisk()
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    if (!File.Exists(FilePath)) return null;
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                    return map;
                }
                catch when (attempt < 3) { System.Threading.Thread.Sleep(150); }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// What to write: this copy's value of everything it changed since <paramref name="baseline"/>, and for the rest
        /// what the file holds now (another copy may have changed it since <paramref name="seen"/>).  A key this copy does
        /// not write (a list made shorter, a size put back to its default, a name older versions used) goes, as it always
        /// did, unless another copy wrote it since.
        /// </summary>
        internal static List<KeyValuePair<string, string>> Merge(List<KeyValuePair<string, string>> ours,
            List<KeyValuePair<string, string>> baseline, Dictionary<string, string> seen, Dictionary<string, string> onDisk)
        {
            if (onDisk == null) return ours;
            var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in baseline) before[kv.Key] = kv.Value.Trim();
            var result = new List<KeyValuePair<string, string>>();
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in ours)
            {
                bool changedHere = !before.TryGetValue(kv.Key, out string was) || was != kv.Value.Trim();
                // taken out there since (a list made shorter by the other copy): stays out
                if (!changedHere && !onDisk.ContainsKey(kv.Key) && seen != null && seen.ContainsKey(kv.Key)) continue;
                string value = !changedHere && onDisk.TryGetValue(kv.Key, out string theirs) ? theirs : kv.Value;
                if (written.Add(kv.Key)) result.Add(new KeyValuePair<string, string>(kv.Key, value));
            }
            foreach (var kv in onDisk)
            {
                if (written.Contains(kv.Key)) continue;
                bool newThere = seen == null || !seen.TryGetValue(kv.Key, out string saw) || saw != kv.Value;
                if (newThere && written.Add(kv.Key)) result.Add(kv);
            }
            return result;
        }

        /// <summary>Every setting as it is written to the file, in order.</summary>
        internal List<KeyValuePair<string, string>> Entries()
        {
            var entries = new List<KeyValuePair<string, string>>();
            {
                void W(string k, object v) => entries.Add(new KeyValuePair<string, string>(k, Convert.ToString(v, CultureInfo.InvariantCulture)));
                W("DisplayLanguage", DisplayLanguage);
                W("StartAsAdmin", AlwaysAdmin);
                W("HideAdminNotice", HideAdminNotice);
                W("ReopenLastScan", ReopenLastScan);
                W("UpdateAtStart", UpdateAtStart);
                W("StartupRefreshChosen", UpdateAtStart != StartUpdate.Off);
                W("RefreshOnStart", UpdateAtStart != StartUpdate.Off);   // read by earlier versions
                W("FollowChanges", FollowChanges);
                W("ScanWith", ScanWith);
                W("ScanThreads", ScanThreads);
                if (Exclusions.Active) W("IgnoredPaths", string.Join("|", Exclusions.Paths));
                W("JournalRefresh", JournalRefresh);
                W("DuplicatesFromDrive", DuplicatesFromDrive);
                W("Simple", Simple);
                W("Theme", Theme);
                W("ThemeChosen", ThemeChosen);
                W("DarkTheme", DarkTheme);
                W("LightTheme", LightTheme);
                W("IconTheme", Icons);
                W("SidebarIcons", SidebarIcons);
                W("ClassicLayout", ClassicLayout);
                W("UiScale", UiScale);
                W("Zoom", Zoom.ToString("0.0", CultureInfo.InvariantCulture));
                W("ShowMemory", ShowMemory);
                W("Animations", Animations);
                W("Chart", Chart);
                W("ChartOrder", string.Join(",", ChartOrder));
                W("ExtraCharts", string.Join(",", ExtraCharts));
                W("SunburstColorGrouping", SunburstColorGrouping);
                W("ChartNames", ChartNames);
                foreach (var chart in Charts.All)
                {
                    var appearance = chart.Kind == ChartKind.Treemap ? Treemap : _appearances[(int)chart.Kind];
                    if (appearance == null) continue;
                    string key = "Appearance." + chart.Kind + ".";
                    if (appearance.Mode != ColorMode.Folder) W(key + "ColorMode", appearance.Mode);
                    if (chart.Kind == ChartKind.Treemap || (appearance.Theme == ChartTheme.Original && appearance.Detail == appearance.DefaultDetail)) continue;
                    W(key + "Theme", appearance.Theme);
                    W(key + "Detail", appearance.Detail);
                    W(key + "Colours", appearance.SavedColours);
                    W(key + "Preset", appearance.SelectedPreset);
                }
                W("TreemapTheme", Treemap.Theme);
                W("TreemapExtensions", TreemapExtensions);
                W("ExploreChartPosition", ExploreChartPosition);
                W("OtherChartsBelow", ChartStacked);
                W("ExploreTreeWidth", ExploreTreeWidth);
                if (ExploreColumns.Length > 0) W("ExploreColumns", ExploreColumns);
                W("LiveScanTreeWidth", LiveScanTreeWidth);
                W("SidebarWidth", SidebarWidth);
                W("SidebarHidden", SidebarHidden);
                foreach (var divider in DividerWidths) W("Divider." + divider.Key, divider.Value);
                foreach (var layout in SectionLayouts) W("PaneLayout." + layout.Key, layout.Value);
                W("FolderMapLevels", FolderMapLevels);
                W("FolderMapFreeSpace", FolderMapFreeSpace);
                W("TreemapBelow", ChartStacked);
                W("TreemapFreeSpace", TreemapFreeSpace);
                W("TreemapOtherSpace", TreemapOtherSpace);
                W("TreemapLegend", TreemapLegend);
                W("TreemapHeightPercent", TreemapHeightPercent);
                W("TreemapGradient", Treemap.Gradient);
                W("TreemapStrength", Treemap.Strength);
                W("TreemapColours", Treemap.SavedColours);
                W("TreemapPreset", Treemap.SelectedPreset);
                int presetIndex = 0;
                foreach (var preset in RenamePresets.Values) W(preset.Key, preset.Value);
                foreach (var preset in Treemap.SavedPresets) W("TreemapPreset." + presetIndex++, preset);
                W("LogicalSize", LogicalSize);
                W("DecimalUnits", DecimalUnits);
                W("HideEmptyFolders", HideEmptyFolders);
                W("TreeFreeSpace", TreeFreeSpace);
                W("TreeUnaccounted", TreeUnaccounted);
                W("TreeHardLinks", TreeHardLinks);
                W("ResolvePermissionAccounts", ResolvePermissionAccounts);
                W("ExploreMeasure", (int)ExploreMeasure);
                W("DisplayUnit", DisplayUnit);
                W("DecimalPlaces", DecimalPlaces);
                if (FileDates != FileDateStyle.Relative) W("FileDates", FileDates);
                W("KeepHistory", KeepHistory);
                W("HistoryKeepDays", HistoryKeepDays);
                W("UndoHistoryLimit", UndoHistoryLimit);
                W("HistoryThin", HistoryThin);
                W("HistoryMinFolderMB", HistoryMinFolderMB);
                W("TrayMode", TrayMode);
                W("CheckEveryHours", CheckEveryHours);   // read by earlier versions
                W("OneJobAtATime", OneJobAtATime);
                W("TaskAnimation", Animation);
                W("ProgressStyle", ProgressStyle);
                W("Schedule", Schedule);
                W("ScheduleAllDrives", ScheduleAllDrives);
                W("ScheduleSelected", ScheduleSelected);
                foreach (var drive in ScheduleVolumes) W("ScheduleVolume." + drive.Key, drive.Value);
                W("ScheduleSince", ScheduleSince.Ticks);
                W("AlertGB", AlertGB);
                if (LowSpacePercent != 10) W("LowSpacePercent", LowSpacePercent);
                W("StartInTray", StartInTray);
                W("TrayHintShown", TrayHintShown);
                W("TrayAsked", TrayAsked);
                W("RecentDays", RecentDays);
                foreach (var option in PageSizes.Options)
                    if (PageSize(option.List) != option.Default) W("PageSize." + option.List, PageSize(option.List));
                W("WinLeft", WinLeft);
                W("WinTop", WinTop);
                W("WinWidth", WinWidth);
                W("WinHeight", WinHeight);
                W("WinMaximized", WinMaximized);
                W("WinLayout", WinLayout);
                foreach (var kv in ColumnWidths) W("Cols." + kv.Key, kv.Value);
                for (int i = 0; i < ScanSets.Count && i < MaxSets; i++) W("Set." + i, ScanSets[i]);
                for (int i = 0; i < RecentSearches.Count && i < MaxSearches; i++) W("Search." + i, RecentSearches[i]);
                W("RememberSearches", RememberSearches);
                WriteExplore(W);
                W("LastScan", LastScan ?? "");
            }
            return entries;
        }

        /// <summary>Pushes the preferences that the core (which knows nothing about the UI) needs.</summary>
        public void Apply()
        {
            IgnoredPaths.Current = Exclusions;
            Format.DecimalUnits = DecimalUnits;
            Format.DisplayUnit = DisplayUnit;
            Format.DecimalPlaces = DecimalPlaces;
            UI.Theme.DarkName = DarkTheme;      // which colours: put in place by Theme.Apply, which whoever changes them calls
            UI.Theme.LightName = LightTheme;
            Snapshots.Enabled = KeepHistory && !Disabled;
            Snapshots.KeepDays = HistoryKeepDays;
            Snapshots.ThinOut = HistoryThin;
            Core.Organize.OrganizeRun.HistoryLimit = Disabled ? 0 : UndoHistoryLimit;
            // The level of detail is fixed (folders of 1 MB and more): snapshots taken at different levels cannot be
            // compared without showing folders as "new" that were merely too small to be recorded before.
            Snapshots.MinFolderBytes = 1L << 20;
        }

        /// <summary>Reset preferences while keeping saved locations, searches, palettes and the window position.</summary>
        public static void Reset()
        {
            var old = Current;
            Current = new Settings { LastScan = old.LastScan, WinLeft = old.WinLeft, WinTop = old.WinTop, WinWidth = old.WinWidth, WinHeight = old.WinHeight, WinMaximized = old.WinMaximized, WinLayout = old.WinLayout };
            Current.Exclusions = old.Exclusions;
            Current.ScanSets.AddRange(old.ScanSets);
            Current.RecentSearches.AddRange(old.RecentSearches);
            Current.Treemap.KeepPresetsFrom(old.Treemap);
            foreach (var preset in old.RenamePresets) Current.RenamePresets.Add(preset.Key, preset.Value);
            Current.Save();
            DividerSizes.Apply();
        }

        /// <summary>A set of drives and folders was scanned: it goes to the top of the list on the Overview page.</summary>
        public void RememberSet(string target)
        {
            if (!ScanSet.IsSet(target)) return;
            ScanSets.RemoveAll(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase));
            ScanSets.Insert(0, target);
            while (ScanSets.Count > MaxSets) ScanSets.RemoveAt(ScanSets.Count - 1);
            Save();
        }

        /// <summary>A scan is on screen: it is the one to open with next time (saved only when that changed).</summary>
        public void NoteShown(string target)
        {
            if (string.IsNullOrEmpty(target) || string.Equals(target, LastScan, StringComparison.OrdinalIgnoreCase)) return;
            LastScan = target;
            Save();
        }

        public void ForgetSet(string target)
        {
            if (ScanSets.RemoveAll(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase)) > 0) Save();
        }

        /// <summary>Scan options as the user set them.</summary>
        public ScanOptions ScanOptionsFor(string path, ScanMethod? method = null) => new ScanOptions
        {
            Path = path,
            HistoryName = "Drive or folder scan",
            // "always the fast index" needs administrator rights; without them the automatic choice applies
            Method = method ?? (ScanWith == ScanMethod.Mft && !Elevation.IsAdministrator ? ScanMethod.Auto : ScanWith),
            Threads = ScanThreads,
            Background = ScanPriority == ScanPriority.Low,
            Metric = LogicalSize ? SizeMetric.Logical : SizeMetric.OnDisk,
            RecentDays = RecentDays,
            KeepRefreshState = JournalRefresh,
        };

        /// <summary>
        /// The factor everything on screen is scaled by.  "Auto" makes the app a little smaller on screens with little
        /// room - a 1920x1080 display at Windows' usual 125% text size has only 1536x824 units to work with.
        /// </summary>
        public double ScaleFactor => SizeFactor * ClampZoom(Zoom);

        public static double ClampZoom(double z) => Math.Max(0.7, Math.Min(1.6, Math.Round(z * 10) / 10));

        double SizeFactor
        {
            get
            {
                switch (UiScale)
                {
                    case UiScaleMode.Compact: return 0.88;
                    case UiScaleMode.Normal: return 1.0;
                    case UiScaleMode.Large: return 1.15;
                    default:
                        var work = SystemParameters.WorkArea;
                        if (work.Height < 760 || work.Width < 1300) return 0.8;
                        if (work.Height < 900 || work.Width < 1560) return 0.88;
                        return 1.0;
                }
            }
        }

        static bool Bool(Dictionary<string, string> m, string k, bool def) => m.TryGetValue(k, out var v) && bool.TryParse(v, out bool b) ? b : def;

        static int Int(Dictionary<string, string> m, string k, int def) =>
            m.TryGetValue(k, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : def;

        static T Choice<T>(Dictionary<string, string> map, string key, T fallback) where T : struct, Enum =>
            map.TryGetValue(key, out string text) && Enum.TryParse(text, true, out T value) && Enum.IsDefined(typeof(T), value) ? value : fallback;

        static double Dbl(Dictionary<string, string> m, string k) =>
            m.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN;
    }
}
