#if TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Programs;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        internal static bool DrawsShield(ItemIcon icon) =>
            VisualTreeHelper.GetDrawing(icon)?.Children.OfType<GeometryDrawing>().Any(d =>
                d.Geometry == Visuals.Icon("ItemShield") && d.Brush != null && d.Geometry.Bounds.IntersectsWith(icon.Symbol.Shape.Bounds)) == true;

        async Task CheckExploreIcons(ExploreView page, Action<bool, string> check, string output)
        {
            const string target = @"T:\|U:\|V:\|X:\|Y:\";
            var parts = ScanSet.Parts(target);
            var b = new TreeBuilder(32, 512, false);
            int root = b.AddNode(-1, ScanSet.Label(target), NodeFlags.Directory | NodeFlags.Virtual);
            var drives = parts.Select(path => b.AddNode(root, path, NodeFlags.Directory)).ToArray();
            void Add(int parent, string name, int size, NodeFlags flags = NodeFlags.None)
            {
                int node = b.AddNode(parent, name, flags);
                b.Size[node] = b.Alloc[node] = size * 1024L;
            }
            for (int i = 1; i < drives.Length; i++) Add(drives[i], "notes.txt", 5 - i);
            int drive = drives[0];
            Add(b.AddNode(drive, "Pictures", NodeFlags.Directory), "photo.png", 50);
            Add(b.AddNode(drive, "Recovery", NodeFlags.Directory), "backup.wim", 45);
            int size = 40;
            foreach (string file in new[] { "Clip.mp4", "Song.flac", "Photo.JPG", "Notes.pdf", "Backup.zip", "Setup.exe",
                "Main.cs", "Index.db", "pagefile.sys", "Readme", "Draft.txt" }) Add(drive, file, size--);
            Add(drive, "Shortcut", 0, NodeFlags.Directory | NodeFlags.Junction);
            Add(drive, "Unreadable", 0, NodeFlags.Directory | NodeFlags.Denied);
            var tree = FileTree.Build(b, root, ScanSet.Label(target));
            tree.Parts = parts;
            tree.RequestedPath = target;
            AppState.I.SetTree(tree);
            await Capture(Path.ChangeExtension(output, ".drives.png"), page.TreeList);
            var rows = page.TreeList.Items.Cast<TreeRow>().ToArray();
            check(rows.Length == 6 && rows[0].Icon.Shape == Visuals.Icon("ItemLocations") && rows[0].ProtectionReason == null &&
                rows.Skip(1).All(r => r.Icon.Shape == Visuals.Icon("ItemDrive") && r.ProtectionReason != null),
                "A combined scan has a computer icon and its five drives have protected disk icons.");
            AppState.I.Navigate(drive);
            await Capture(Path.ChangeExtension(output, ".icons.png"), page.TreeList);
            var items = page.TreeList.Items.Cast<TreeRow>().ToDictionary(r => r.Name);
            var files = items.Values.Where(r => !r.CanOpen).ToArray();
            check(files.All(r => !r.Icon.Shape.IsEmpty() && r.Icon.Fill != null) &&
                files.Select(r => r.Icon.Shape).Distinct().Count() == FileTypes.All.Length &&
                items["Notes.pdf"].Icon == items["Draft.txt"].Icon && items["Readme"].Icon.Shape == Visuals.Icon("ItemOther"),
                "Every file kind has a distinct symbol, shared across extensions, with a plain page for unknown types.");
            check(items["Pictures"].Icon == items["Recovery"].Icon && items["Pictures"].ProtectionReason == null &&
                items["Recovery"].ProtectionReason != null && items["Shortcut"].Icon.Shape == Visuals.Icon("ItemLink") &&
                items["Unreadable"].Icon.Shape == Visuals.Icon("ItemAlert"),
                "Protection leaves the folder symbol intact and link and unreadable markers remain distinct.");
        }

        /// <summary>
        /// Explore's columns: chosen from the Columns menu, remembered with their order, kept in view once chosen, an
        /// installed app in its own column beside its folder, a column that would repeat the measure left out.  And what
        /// the item details used to say that no column shows: on the rows' names and in their menus.
        /// </summary>
        async Task CheckExploreColumnChoice(ExploreView page, Action<bool, string> check, string output)
        {
            await CheckExploreIcons(page, check, output);
            var s = Settings.Current;
            var state = AppState.I;
            var apps = state.Apps;
            double width = Width;
            var b = new TreeBuilder(16, 256, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int big = b.AddNode(root, "Big", NodeFlags.Directory);
            int tool = b.AddNode(root, "Tool", NodeFlags.Directory);
            void AddFile(int parent, string name, long size, long alloc)
            {
                int id = b.AddNode(parent, name, NodeFlags.None);
                b.Size[id] = size;
                b.Alloc[id] = alloc;
            }
            AddFile(big, "big.bin", 5L << 30, 6L << 30);
            AddFile(tool, "tool.exe", 1L << 30, 1L << 30);
            AddFile(b.AddNode(tool, "Data", NodeFlags.Directory), "data.db", 200L << 20, 210L << 20);
            AddFile(root, "pagefile.sys", 4096, 4096);
            AddFile(root, "notes.txt", 10L << 20, 10L << 20);
            AddFile(b.AddNode(root, "Cloud", NodeFlags.Directory), "film.mp4", 3L << 30, 4096);   // only its name on this PC
            var t = FileTree.Build(b, root, @"T:\");
            // a drive of 20 GB, half of it free: what the files take leaves some 2.8 GB that no scanned file accounts for
            t.VolumeRoot = @"T:\";
            t.VolumeTotalBytes = 20L << 30;
            t.VolumeFreeBytes = 10L << 30;
            state.SetTree(t);
            // no uninstaller registered: it cannot be uninstalled from here
            state.SetAppsForTest(InstalledApps.ForTest(new InstalledApp
            {
                Name = "Tool Suite", Publisher = "Example Ltd", Version = "2.1", InstallLocation = @"T:\Tool", DiskFolder = @"T:\Tool", FoundBy = "install location",
                InstallDate = new DateTime(2025, 3, 4),
            }));
            var measureChoice = new[] { page.MetricSize, page.MetricDisk, page.MetricFiles, page.MetricPercent }.First(r => r.IsChecked == true);
            page.MetricDisk.IsChecked = true;
            page.ResetColumns();
            Width = 2300;   // room for every column in the picture
            async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            await Settle();

            var list = page.TreeList;
            var cols = ((GridView)list.View).Columns;
            bool Has(GridViewColumn c) => cols.Contains(c);
            check(Has(page.NameColumn) && cols.All(c => !Equals(c.Header, "Protected")) && Has(page.BarColumn) &&
                Has(page.SizeColumn) && Has(page.PercentColumn) && Has(page.FilesColumn) && Has(page.ChangedColumn) && Has(page.AppColumn) && !Has(page.DiskColumn) && Has(page.LogicalColumn) && Has(page.FoldersColumn) &&
                Has(page.TypeColumn) && cols.IndexOf(page.LogicalColumn) == cols.IndexOf(page.SizeColumn) + 1, "The tree starts with its usual columns, and Installed app where the location has an app.");

            TreeRow Row(string path) => list.Items.OfType<TreeRow>().First(r => r.Node == t.FindByPath(path));
            double Left(GridViewColumn column) =>
                Find<GridViewColumnHeader>(list, h => h.Column == column).TranslatePoint(new Point(0, 0), list).X;
            ItemIcon Icon(string path) => Find<ItemIcon>((ListViewItem)list.ItemContainerGenerator.ContainerFromItem(Row(path)),
                p => p.IsVisible);
            bool ShieldOnIcon(string path, string key, string why)
            {
                var icon = Icon(path);
                var item = Row(path);
                var row = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(item);
                var name = Find<TextBlock>(row, x => x.Text == item.Name);
                double left = icon?.TranslatePoint(new Point(), list).X ?? -1;
                return icon != null && name != null && left >= Left(page.NameColumn) &&
                    left + icon.ActualWidth <= name.TranslatePoint(new Point(), list).X &&
                    left + icon.ActualWidth <= Left(page.NameColumn) + page.NameColumn.ActualWidth &&
                    icon.Symbol.Shape == Visuals.Icon(key) && DrawsShield(icon) && AutomationProperties.GetName(icon) == "Protected" &&
                    icon.ToolTip is string reason && reason.Contains("can't delete") && reason.Contains(why) &&
                    icon.ProtectionReason == reason && AutomationProperties.GetHelpText(icon) == reason;
            }
            var notes = Icon(@"T:\notes.txt");
            check(ShieldOnIcon(@"T:\", "ItemDrive", "scanned root") && ShieldOnIcon(@"T:\pagefile.sys", "ItemSystem", "managed by Windows") &&
                notes?.Symbol.Shape == Visuals.Icon("ItemDocuments") && notes.ToolTip == null && notes.ProtectionReason == null &&
                AutomationProperties.GetName(notes) == "" && !DrawsShield(notes) && Icon(@"T:\Big")?.Symbol.Shape == Visuals.Icon("ItemFolder"),
                "Drive, folder and file icons are distinct. Only restricted icons have a shield explaining why deletion is blocked.");
            var toolItem = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(Row(@"T:\Tool"));
            var badge = Find<TextBlock>(toolItem, x => x.Text == "Tool Suite");
            double at = badge.TranslatePoint(new Point(0, 0), list).X;
            check(at >= Left(page.AppColumn) - 0.5 && Left(page.AppColumn) >= Left(page.NameColumn) + page.NameColumn.ActualWidth - 0.5 &&
                Equals(((FrameworkElement)badge.Parent).ToolTip, "Installed app: Tool Suite, Example Ltd, v2.1, installed 2025-03-04"),
                "An installed app is named in its own column, not over the folder's name, with its publisher, version and install date on hover.");

            List<MenuItem> Menu() => page.ColumnsMenu().Items.OfType<MenuItem>().ToList();
            MenuItem Item(string header) => Menu().SingleOrDefault(i => Equals(i.Header, header));
            void Toggle(string header) => Item(header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var measure = Item("On disk (what the tree measures)");
            check(measure != null && !measure.IsEnabled && measure.IsChecked && Item("On disk") == null && Item("Size")?.IsChecked == true &&
                Item("Protected") == null &&
                Item("Folders")?.IsChecked == true && Item("Type")?.IsChecked == true && Item("Installed app")?.IsChecked == true &&
                Item("Reset columns") != null && Menu().All(i => i.StaysOpenOnClick || Equals(i.Header, "Reset columns")),
                "The Columns menu lists every figure once, the measure as always shown, and stays open for several changes.");

            s.ExploreColumns = "name,protection,bar,size,totalPercent,ofFolder,files,changed,recent,app";
            Toggle("Folders");
            Toggle("Type");
            Toggle("% of folder");
            await Settle();
            const string chosen = "name,bar,size,totalPercent,files,folders,changed,recent,type,app";
            check(s.ExploreColumns == chosen && Has(page.FoldersColumn) && Has(page.TypeColumn) && !Has(page.ParentShareColumn) &&
                cols.IndexOf(page.FoldersColumn) == cols.IndexOf(page.FilesColumn) + 1 && cols.IndexOf(page.TypeColumn) == cols.IndexOf(page.RecentColumn) + 1,
                "A column turned on takes its usual place, one turned off leaves, and the choice is saved: " + s.ExploreColumns);
            string type = FileTypes.Name(FileTypes.Of(t, t.FindByPath(@"T:\notes.txt"))).Split(',')[0];
            toolItem = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(Row(@"T:\Tool"));
            check(list.Items.OfType<TreeRow>().First(r => r.Node == t.Root).FoldersText == t.Dirs[t.Root].ToString("N0") && Row(@"T:\notes.txt").TypeText == type && type.Length > 0 &&
                Row(@"T:\Tool").TypeText == "" && Find<TextBlock>(toolItem, x => x.Text == t.Dirs[tool].ToString("N0")) != null,
                "Folders counts a folder's folders and Type names a file's kind.");

            // what only the item details said: a row's name tells it on hover, and its menu offers what the details' buttons did
            string driveTip = Row(@"T:\").Tip ?? "";
            long unaccounted = (10L << 30) - t.Alloc[t.Root];
            check(driveTip.StartsWith(Format.Percent(t.Alloc[t.Root] / (double)(20L << 30)) + " of the drive. " + Format.Bytes(10L << 30) + " free. ") &&
                driveTip.Contains(Format.Bytes(unaccounted) + " is in use outside the scanned files"),
                "The drive's name tells its share of the drive, the free space and the space no scanned file accounts for: " + driveTip);
            check((Row(@"T:\Cloud").Tip ?? "").Contains("Cloud-only or compressed") && Row(@"T:\Big").Tip == null,
                "A folder far larger than the space it takes says why; one that is not says nothing.");
            var inApp = new TreeRow { Node = t.FindByPath(@"T:\Tool\Data"), Depth = 2 };
            inApp.Refresh(t);
            check(inApp.Tip == "Part of the installed app Tool Suite." && Row(@"T:\Tool").Tip == null,
                "A folder inside an installed app's folder names the app; the app's own folder has it in its column.");
            var toolMenu = page.TreemapMenu(tool, new Point());
            var uninstall = toolMenu.Items.OfType<MenuItem>().SingleOrDefault(i => Equals(i.Header, "Uninstall Tool Suite..."));
            check(uninstall != null && !uninstall.IsEnabled && uninstall.ToolTip is string why && why.Length > 0 && ToolTipService.GetShowOnDisabled(uninstall) &&
                !toolMenu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Item details")) &&
                new[] { "Open in Explorer", "Copy path", "Largest files in this folder", "Kinds of files in this folder", "Find duplicates in this folder", "Move to Recycle Bin" }
                    .All(name => toolMenu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, name))),
                "A folder's menu has every action the item details had, and Uninstall greyed out with the reason where it cannot run.");
            await Capture(Path.ChangeExtension(output, ".column-choice.png"), page.ListCard);

            page.MetricFiles.IsChecked = true;
            await Settle();
            check(Item("On disk")?.IsChecked == false && Item("File count (what the tree measures)") != null, "Measured by file count, On disk can be added.");
            Toggle("On disk");
            await Settle();
            bool shown = Has(page.DiskColumn) && Row(@"T:\Big").DiskText == Format.Bytes(6L << 30);
            page.MetricDisk.IsChecked = true;
            await Settle();
            check(shown && !Has(page.DiskColumn) && s.ExploreColumns.Split(',').Contains("disk") && Item("On disk") == null,
                "On disk shows while the tree counts files and steps aside, still chosen, while the measure shows the same.");

            cols.Move(cols.IndexOf(page.FilesColumn), 1);
            await Settle();
            check(s.ExploreColumns.StartsWith("name,files,bar,size,disk,") && cols.IndexOf(page.FilesColumn) == 1,
                "A header dragged to a new place is remembered there, with the columns out of view for now: " + s.ExploreColumns);

            Find<GridViewColumnHeader>(list, h => h.Column == page.AppColumn).RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
            await Settle();
            bool appsFirst = s.ExploreSort == "app" && !s.ExploreDescending && list.Items.Count > 1 && ((TreeRow)list.Items[1]).Node == tool;
            Find<GridViewColumnHeader>(list, h => h.Column == page.SizeColumn).RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
            await Settle();
            check(appsFirst && s.ExploreSort == "size" && s.ExploreDescending && ((TreeRow)list.Items[1]).Node == big, "A click on Installed app puts the app folders first; the measure puts the largest first again.");

            var wideWidths = cols.Select(c => c.ActualWidth).ToArray();
            Width = 1040;
            await Settle();
            check(cols.All(c => c.ActualWidth > 0) && cols.Select(c => c.ActualWidth).SequenceEqual(wideWidths) &&
                Find<ScrollViewer>(list, _ => true).ScrollableWidth > 0,
                "Chosen columns keep the same widths in a narrow window and can be reached by scrolling sideways.");

            check(Has(page.AppColumn) && cols.IndexOf(page.AppColumn) == cols.Count - 1, "Installed app is at the end while the location has an app.");
            state.SetAppsForTest(InstalledApps.ForTest());
            await Settle();
            check(!Has(page.AppColumn) && Item("Installed app")?.ToolTip != null, "Without an app here, Installed app takes no room and says when it shows.");

            page.ResetColumns();
            await Settle();
            check(s.ExploreColumns == "" && Has(page.FoldersColumn) && Has(page.TypeColumn) && Has(page.LogicalColumn) && Has(page.ParentShareColumn) &&
                cols.IndexOf(page.FilesColumn) > cols.IndexOf(page.SizeColumn) && ColumnFit.Load("explore").Count == 0,
                "Reset columns brings back the usual columns, in their order, at their own widths.");
            state.SetAppsForTest(apps);
            measureChoice.IsChecked = true;
            Width = width;
            await Settle();
        }
    }
}
#endif
