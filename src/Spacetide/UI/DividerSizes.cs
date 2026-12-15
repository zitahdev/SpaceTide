using System.Windows;

namespace Spacetide.UI
{
    internal static class DividerSizes
    {
        internal static readonly (string Key, string Label)[] Sections =
        {
            ("default", "All sections"), ("explore", "Explore"), ("files", "Largest files"), ("search", "Search"),
            ("apps", "Apps & games"), ("recover", "Recover"), ("rename", "Rename"), ("live-scan", "Live scan"),
            ("types", "File types"), ("dupes", "Duplicates"), ("delete", "Delete"), ("copy", "Copy / Move"),
            ("home", "Overview"), ("changes", "Changes"), ("clean", "Cleanup"), ("drives", "Drive health"),
            ("settings", "Settings"), ("about", "About"), ("recent-changes", "Recently written data"),
            ("cleanup-preview", "Cleanup preview"), ("organize", "Move and sort files"), ("file-picker", "Add files or folders")
        };

        internal static readonly (int Width, string Label)[] Sizes = { (10, "Standard"), (16, "Wide"), (24, "Extra wide") };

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
