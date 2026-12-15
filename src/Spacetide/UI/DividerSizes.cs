using System.Windows;

namespace Spacetide.UI
{
    internal static class DividerSizes
    {
        internal static readonly (string Key, string Label)[] Sections =
        {
            ("default", Words.Get("All sections")), ("explore", Words.Get("Explore")), ("files", Words.Get("Largest files")), ("search", Words.Get("Search")),
            ("apps", Words.Get("Apps & games")), ("recover", Words.Get("Recover")), ("rename", Words.Get("Rename")), ("live-scan", Words.Get("Live scan")),
            ("types", Words.Get("File types")), ("dupes", Words.Get("Duplicates")), ("delete", Words.Get("Delete")), ("copy", Words.Get("Copy / Move")),
            ("home", Words.Get("Overview")), ("changes", Words.Get("Changes")), ("clean", Words.Get("Cleanup")), ("drives", Words.Get("Drive health")),
            ("settings", Words.Get("Settings")), ("about", Words.Get("About")), ("recent-changes", Words.Get("Recently written data")),
            ("cleanup-preview", Words.Get("Cleanup preview")), ("organize", Words.Get("Move and sort files")), ("file-picker", Words.Get("Add files or folders"))
        };

        internal static readonly (int Width, string Label)[] Sizes = { (10, Words.Get("Standard")), (16, Words.Get("Wide")), (24, Words.Get("Extra wide")) };

        internal static void Apply()
        {
            var resources = Application.Current?.Resources;
            if (resources == null) return;
            var widths = Settings.Current.DividerWidths;
            double standard = widths.TryGetValue("default", out int value) ? value : Sizes[0].Width;
            foreach (var section in Sections)
            {
                double width = widths.TryGetValue(section.Key, out value) ? value : standard;
                resources["Divider." + section.Key] = width;
                // Leave four more pixels on each side of a horizontal card grip. The entire gap is draggable.
                if (section.Key == "recover" || section.Key == "rename")
                    resources["SectionGap." + section.Key] = width + 8;
            }
        }
    }
}
