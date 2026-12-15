using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Spacetide.Core;
using Spacetide.Core.Drives;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class HomeView : UserControl, IActivatable, IDetachable, IThemeAware
    {
        Action _unwatch;

        /// <summary>Stops listening to the scan (the page is being replaced).</summary>
        public void Detach() => _unwatch?.Invoke();

        /// <summary>The usage bar and the cards take the palette of the new theme.</summary>
        public void ThemeChanged() => Refresh();

        readonly MainWindow _main;
        List<VolumeInfo> _drives = new List<VolumeInfo>();

        public HomeView(MainWindow main)
        {
            _main = main;
            InitializeComponent();
            BuildTiles();
            _unwatch = AppState.I.Watch(onTree: () => { if (IsVisible) BuildUsage(); }, onData: () => { if (IsVisible) BuildUsage(); });
        }

        public void Activated()
        {
            Refresh();
            // The constructor shows Overview while startup decides whether to reopen saved results.
            if (_main.IsLoaded) LoadDrives();
        }

        public void Refresh()
        {
            RefreshDriveCards();
            BuildSets();
            BuildUsage();
        }

        // ------------------------------------------------------------------ several drives and folders together

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>Screenshots: made-up drives instead of this PC's (the pictures of a PC with several drives).</summary>
        internal static List<VolumeInfo> FakeDrives;
        /// <summary>Screenshots: made-up Linux distros instead of this PC's.</summary>
        internal static List<WslDistro> FakeDistros;

        internal void ReloadDrives() => LoadDrives();
#endif

        void ScanAll_Click(object sender, RoutedEventArgs e)
        {
            string all = ScanSet.Canonical(AllLocal().Select(d => d.Root));
            if (all.Length > 0) _main.StartScan(all);
        }

        /// <summary>The drives "all drives" means: this PC's own (not network drives), with something in them (not an
        /// empty card reader).</summary>
        List<VolumeInfo> AllLocal() => _drives.Where(d => d.Letter != '\0' && d.IsLocal && d.IsReady).OrderBy(d => d.Letter).ToList();

        /// <summary>One card per set of drives and folders scanned together, the last one first.</summary>
        void BuildSets()
        {
            SetCards.Children.Clear();
            var sets = Settings.Current.ScanSets;
            SetsSection.Visibility = sets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (sets.Count == 0) return;
            List<ScanCache.Info> saved;
            try { saved = ScanCache.List().Where(i => i.IsSet).ToList(); }
            catch { saved = new List<ScanCache.Info>(); }
            foreach (string s in sets) SetCards.Children.Add(SetCard(s, saved.FirstOrDefault(i => string.Equals(i.Target, s, StringComparison.OrdinalIgnoreCase))));
        }

        static Border LocationCard(FrameworkElement details, Button scan, Button open, string status, bool wrapStatus = false, string statusTip = null, Button eject = null)
        {
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = wrapStatus ? "Status" : null });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (eject != null) layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumnSpan(details, layout.ColumnDefinitions.Count);
            layout.Children.Add(details);

            var primary = open ?? scan;
            primary.Style = V.StyleOf("Primary");
            primary.Margin = V.Space(top: 14);
            Grid.SetRow(primary, 1);
            layout.Children.Add(primary);
            if (open != null)
            {
                scan.Margin = V.Space(left: 8, top: 14);
                Grid.SetRow(scan, 1);
                Grid.SetColumn(scan, 1);
                layout.Children.Add(scan);
            }
            if (eject != null)
            {
                eject.Margin = V.Space(left: 8, top: 14);
                Grid.SetRow(eject, 1);
                Grid.SetColumn(eject, 2);
                layout.Children.Add(eject);
            }

            var caption = V.Text(status, "Caption");
            caption.Margin = V.Space(top: 10);
            caption.VerticalAlignment = VerticalAlignment.Top;
            caption.TextWrapping = wrapStatus ? TextWrapping.Wrap : TextWrapping.NoWrap;
            caption.ToolTip = statusTip ?? status;
            Grid.SetRow(caption, 2);
            Grid.SetColumnSpan(caption, layout.ColumnDefinitions.Count);
            layout.Children.Add(caption);
            return new Border { Style = V.StyleOf("Card"), Child = layout };
        }

        FrameworkElement SetCard(string target, ScanCache.Info info)
        {
            var parts = ScanSet.Parts(target);
            AppState.I.Trees.TryGetValue(target, out var tree);
            var outer = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = new LayoutBorder(9) { Width = 34, Height = 34, Background = Theme.Live("AccentSoft"), VerticalAlignment = VerticalAlignment.Top };
            ic.Child = V.Icon("IcFiles", 16, V.Res("AccentHover"));
            head.Children.Add(ic);
            var title = new StackPanel { Margin = V.Space(left: 12), VerticalAlignment = VerticalAlignment.Center };
            int drives = parts.Count(p => p.TrimEnd('\\').Length == 2);
            int folders = parts.Length - drives;
            var letters = parts.Select(p => p.Substring(0, Math.Min(2, p.Length)).ToUpperInvariant()).Distinct().ToList();
            string name = drives == parts.Length && drives > 3 ? string.Join(", ", letters) : ScanSet.Label(target);
            title.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("H3"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = string.Join("\n", parts) });
            title.Children.Add(new TextBlock
            {
                // a name that already says how many ("6 folders"): say where they are instead
                Text = parts.Length > 3 && drives < parts.Length ? "on " + (letters.Count == 1 ? letters[0] : letters.Count + " drives")
                     : folders == 0 ? drives + " drives" : drives == 0 ? folders + " folders"
                     : (drives == 1 ? "1 drive" : drives + " drives") + ", " + (folders == 1 ? "1 folder" : folders + " folders"),
                Style = (Style)FindResource("Caption"),
                Margin = V.Space(top: 2),
            });
            Grid.SetColumn(title, 1);
            head.Children.Add(title);
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            var edit = new Button { Style = (Style)FindResource("Quiet"), Content = Words.Get("Edit"), ToolTip = Words.Get("Edit this group. The new group starts its own scan history."), VerticalAlignment = VerticalAlignment.Top };
            edit.Click += async (s, e) =>
            {
                string changed = await ScanSetDialog.AskAsync(Window.GetWindow(this), target);
                if (!string.IsNullOrEmpty(changed)) _main.StartScan(changed);
            };
            tools.Children.Add(edit);
            var remove = new Button { Style = (Style)FindResource("IconButton"), ToolTip = Words.Get("Remove this group from Overview. Its scan history is kept."), Content = V.Icon("IcClose", 11, V.Res("Text2")), Margin = V.Space(left: 2) };
            remove.Click += (s, e) =>
            {
                Settings.Current.ForgetSet(target);
                BuildSets();
            };
            tools.Children.Add(remove);
            Grid.SetColumn(tools, 2);
            head.Children.Add(tools);
            outer.Children.Add(head);

            // the drives and folders, a few of them by name
            var list = new StackPanel { Margin = V.Space(top: 12) };
            const int Shown = 4;
            foreach (string p in parts.Take(parts.Length > Shown ? Shown - 1 : Shown))
            {
                var row = new DockPanel { Margin = V.Space(top: 2, bottom: 2) };
                bool drive = p.TrimEnd('\\').Length == 2;
                row.Children.Add(V.Icon(drive ? "IcDrive" : "IcFolder", 13, drive ? V.Res("Text2") : Visuals.FolderBrush));
                var pt = V.Text(p, brush: V.Res("Text2"));
                pt.Margin = V.Space(left: 8);
                pt.ToolTip = p;
                row.Children.Add(pt);
                list.Children.Add(row);
            }
            if (parts.Length > Shown)
            {
                var more = V.Text($"and {parts.Length - (Shown - 1)} more", "Caption");
                more.Margin = V.Space(left: 21, top: 2);
                more.ToolTip = string.Join("\n", parts.Skip(Shown - 1));
                list.Children.Add(more);
            }
            outer.Children.Add(list);

            bool canOpen = tree != null || info != null;
            var scan = new Button { Content = canOpen ? Words.Get("Scan again") : Words.Get("Scan") };
            scan.Click += (s, e) => _main.StartScan(target);
            Button open = null;
            if (canOpen)
            {
                open = new Button { Content = Words.Get("Open results") };
                open.Click += async (s, e) =>
                {
                    if (tree != null)
                    {
                        if (AppState.I.Tree != tree) AppState.I.SetTree(tree);
                        _main.ShowSavedExplore(tree.Root);
                    }
                    else await _main.OpenSavedScan(info);
                };
            }

            DateTime? when = tree?.ScannedAt ?? info?.ScannedAt;
            long bytes = tree != null ? tree.Alloc[tree.Root] : 0;
            string status = when == null ? Words.Get("No saved results")
                : $"Scanned {Format.Age(when.Value.ToUniversalTime().ToFileTimeUtc())}" + (bytes > 0 ? $" ({Format.Bytes(bytes)})" : "") +
                  (tree != null && tree.MissingParts.Length > 0 ? $", {tree.MissingParts.Length} missing" : "");
            return LocationCard(outer, scan, open, status);
        }

        /// <summary>
        /// The scan at a glance: one bar divided into the largest folders, in the colours the Explore chart uses.
        /// Clicking a folder opens it in Explore.
        /// </summary>
        void BuildUsage()
        {
            var t = AppState.I.Tree;
            int scope = AppState.I.Folder;
            ExportScan.Visibility = t != null && t.LiveSession == null ? Visibility.Visible : Visibility.Collapsed;
            bool results = t != null && scope >= 0 && t.MetricOf(scope) > 0;
            Hero.SetResourceReference(Border.PaddingProperty, results ? "SummaryPadding" : "HeroPadding");
            HeroTitle.FontSize = results ? 21 : 26;
            if (!results)
            {
                UsageCard.Visibility = Visibility.Collapsed;
                HeroSub.Text = MainWindow.FastScanOn
                    ? Words.Get("Choose drives or folders to scan, or open a drive below.")
                    : Words.Get("Choose folders and drives to scan together. Select Enable Fast scan on a drive below to scan large drives faster.");
                return;
            }
            UsageCard.Visibility = Visibility.Visible;
            HeroSub.Text = Words.Get("Press F5 to refresh your last scan.");
            long total = t.MetricOf(scope);
            UsageTitle.Text = Words.Get("What is using") + " " + LocationButton.Label(AppState.I.FolderTarget);
            UsageTotal.Text = $"{Format.Bytes(total)} {Words.Get("in")} {t.Files[scope]:N0} {Words.Get("files")}";
            const int Shown = 6;
            int start = t.ChildStart[scope], count = t.ChildCount[scope];
            long shownBytes = 0;
            var parts = new List<(string Name, long Bytes, Brush Fill, Action Click)>();
            for (int k = 0; k < count && parts.Count < Shown; k++)
            {
                int c = t.ChildList[start + k];
                long b = t.MetricOf(c);
                if (b < total / 100) break; // slivers under 1% go into "everything else"
                var fill = new SolidColorBrush(Visuals.FromArgb(Visuals.PaletteColor(k)));
                fill.Freeze();
                parts.Add((t.GetName(c), b, fill, () => Actions.ShowInExplore(c)));
                shownBytes += b;
            }
            if (total - shownBytes > 0) parts.Add((Words.Get("Everything else"), total - shownBytes, V.Res("Muted"), null));
            V.Composition(UsageBar, UsageLegend, parts);
            for (int i = 0; i < parts.Count && parts[i].Click != null; i++)
            {
                int node = t.ChildList[start + i];
                if (t.Has(node, NodeFlags.Metadata)) continue;
                var menu = new ContextMenu();
                PathCopy.AddIgnore(menu, () => new[] { t.GetPath(node) });
                ((FrameworkElement)UsageBar.Children[i]).ContextMenu = menu;
                ((FrameworkElement)UsageLegend.Children[i]).ContextMenu = menu;
            }
        }

        async void ExportScan_Click(object sender, RoutedEventArgs e) => await ExploreView.SaveScan(_main);

        void OpenExplore_Click(object sender, RoutedEventArgs e) => _main.ShowView("explore");

        Task _driveLoad;
        bool _readAgain, _ejecting;

        internal void DrivesChanged()
        {
            if (_driveLoad != null && !_driveLoad.IsCompleted) _readAgain = true;
            else LoadDrives();
        }

        internal void LoadInitialDrives()
        {
            if (_driveLoad == null) LoadDrives();
        }

#if TESTS
        internal bool StartedDriveDiscovery => _driveLoad != null;
#endif

        void LoadDrives()
        {
            if (_driveLoad == null || _driveLoad.IsCompleted) _driveLoad = ReadDrives();
        }

        async Task ReadDrives()
        {
            using var loading = Loading.Begin(this, Words.Get("Reading available drives"));
            List<WslDistro> distros = null;
            var found = await Task.Run(() =>
            {
                distros = Wsl.Distros();   // from the registry: no distro is started by listing them
                var drives = VolumeInfo.GetAll();
                DriveReader.FindEjectTargets(drives);
                foreach (var drive in drives.Where(d => d.IsLocal && d.IsNtfs))
                    drive.ReadChangeJournal();
                return drives;
            });
#if TESTS
            found = FakeDrives ?? found;   // screenshots: made-up drives (also when set while this PC's were read)
            distros = FakeDistros ?? (FakeDrives != null ? new List<WslDistro>() : distros);
#endif
            _drives = found;
            _distros = distros ?? new List<WslDistro>();
            var local = AllLocal();
            LocationButton.NoteLocalDrives(local);
            ScanAllButton.Visibility = local.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ScanAllButton.ToolTip = "Scan all ready local drives together (" + string.Join(", ", local.Select(d => d.Letter + ":")) + ")";
            RefreshDriveCards();
            if (_readAgain)
            {
                _readAgain = false;
                _ = Dispatcher.BeginInvoke(new Action(LoadDrives));
            }
        }

        internal void RefreshDriveCards()
        {
            DriveCards.Children.Clear();
            foreach (var v in _drives) DriveCards.Children.Add(Card(v));
            LinuxCards.Children.Clear();
            // the simple view is the drives; a distro's disk file still shows in the scan of its drive
            bool linux = _distros.Count > 0 && !Settings.Current.Simple;
            if (linux)
                foreach (var d in _distros) LinuxCards.Children.Add(LinuxCard(d));
            LinuxSection.Visibility = linux ? Visibility.Visible : Visibility.Collapsed;
            TilesSection.Visibility = Settings.Current.Simple ? Visibility.Collapsed : Visibility.Visible;
        }

        List<WslDistro> _distros = new List<WslDistro>();

        /// <summary>
        /// A Linux distro of WSL: what it takes on the Windows drive - known without starting it - and a way to look
        /// inside, which does start it and says so.  Nothing else in the app starts a distro.
        /// </summary>
        FrameworkElement LinuxCard(WslDistro d)
        {
            var outer = new StackPanel();
            bool one = d.Version == 1;
            string disk = one ? d.Folder : d.DiskFile;
            string drive = disk.Length >= 2 && disk[1] == ':' ? disk.Substring(0, 2).ToUpperInvariant() : "";

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            var ic = new LayoutBorder(9) { Width = 34, Height = 34, Background = Theme.Live("AccentSoft"), VerticalAlignment = VerticalAlignment.Top };
            ic.Child = V.Icon("IcTerminal", 16, V.Res("AccentHover"));
            head.Children.Add(ic);
            var title = new StackPanel { Margin = V.Space(left: 12), VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = d.Name, Style = (Style)FindResource("H3"), TextTrimming = TextTrimming.CharacterEllipsis });
            var kind = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(top: 5) };
            var badge = new Border { Style = (Style)FindResource("Badge"), ToolTip = one ? Words.Get("WSL 1: Linux files kept as ordinary files in a folder of the Windows drive") : Words.Get("WSL 2: a Linux file system inside one disk file on the Windows drive") };
            badge.Child = new TextBlock { Text = one ? Words.Get("WSL 1") : "ext4", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Live("AccentHover") };
            kind.Children.Add(badge);
            kind.Children.Add(new TextBlock
            {
                Text = (one ? "a folder" : "one disk file") + (drive.Length > 0 ? " on " + drive : ""),
                Style = (Style)FindResource("Caption"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = V.Space(left: 8),
                ToolTip = disk,
            });
            title.Children.Add(kind);
            Grid.SetColumn(title, 1);
            head.Children.Add(title);
            outer.Children.Add(head);

            // what it takes on the Windows drive: the one figure that needs nothing started
            FileTree tree = null;
            if (!one) AppState.I.Trees.TryGetValue(d.Root + "\\", out tree);
            if (!one)
            {
                outer.Children.Add(new TextBlock
                {
                    Text = d.DiskFileBytes >= 0 ? Format.Bytes(d.DiskFileBytes) + (drive.Length > 0 ? " on " + drive : "") : Words.Get("Its disk file is not there"),
                    Margin = V.Space(top: 12),
                    ToolTip = d.DiskFileBytes >= 0 ? disk + "\nThe file grows as Linux fills it, and does not get smaller by itself when files are deleted there." : disk,
                });
                // after a look inside: how much of that the files in it account for
                bool whole = tree != null && string.Equals(tree.RootPath.TrimEnd('\\'), d.Root, StringComparison.OrdinalIgnoreCase);
                long used = whole ? tree.VolumeTotalBytes - tree.VolumeFreeBytes : 0;
                outer.Children.Add(new TextBlock
                {
                    Text = used > 0 ? Format.Bytes(used) + " used inside" : Words.Get("the size of its disk file"),
                    Foreground = Theme.Live("Text2"),
                    Margin = V.Space(top: 2),
                    ToolTip = used > 0 && d.DiskFileBytes > used ? Words.Get("Linux freed this space, but its disk file has not shrunk.") : null,
                });
            }

            string target = one ? d.Folder : d.Root;
            var look = new Button { Content = tree != null ? Words.Get("Scan again") : Words.Get("Scan") };
            look.Click += (s, e) => _main.StartScan(target);
            Button open = null;
            if (tree != null)
            {
                open = new Button { Content = Words.Get("Open results") };
                open.Click += (s, e) =>
                {
                    if (AppState.I.Tree != tree) AppState.I.SetTree(tree);
                    _main.ShowView("explore");
                };
            }

            // other disks the last look found mounted in it (Docker's images, "wsl --mount"): each a look of its own
            if (!one)
                foreach (string mounted in Core.Scanning.WslScanner.OtherDisks(d.Name))
                {
                    string at = d.Root + mounted.Replace('/', '\\');
                    var row = new Grid { Margin = V.Space(top: 8) };
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var where = V.Text(mounted, brush: V.Res("Text2"));
                    where.VerticalAlignment = VerticalAlignment.Center;
                    where.ToolTip = "Another disk, mounted in " + d.Name + " at " + mounted + ". It is not part of a look inside the distro itself.";
                    row.Children.Add(where);
                    var into = new Button { Style = (Style)FindResource("Quiet"), Content = Words.Get("Scan"), ToolTip = "Scan " + at };
                    into.Click += (s, e) => _main.StartScan(at);
                    Grid.SetColumn(into, 1);
                    row.Children.Add(into);
                    outer.Children.Add(row);
                }

            string status = tree != null ? $"Scanned {Words.Age(tree.ScannedAt.ToUniversalTime().ToFileTimeUtc())}, {tree.Files[tree.Root]:N0} {Words.Get("files")}" +
                (string.Equals(tree.RootPath.TrimEnd('\\'), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "" : " in " + ExploreView.ShortName(tree.RootPath))
                : one ? Words.Get("SpaceTide reads this Linux distribution from its folder on the Windows drive.")
                : "Looking inside starts " + d.Name + " if it is not running. SpaceTide only reads.";
            return LocationCard(outer, look, open, status, wrapStatus: true, statusTip: tree?.RootPath);
        }

        async void SetUpTracking(VolumeInfo drive)
        {
            if (!await TrackingSetup.Run(_main, this, drive, RefreshDriveCards)) return;
            await _driveLoad;
            LoadDrives();
        }

        FrameworkElement Card(VolumeInfo v)
        {
            double used = v.TotalBytes > 0 ? v.UsedBytes / (double)v.TotalBytes : 0;
            bool low = v.TotalBytes > 0 && v.FreeBytes < v.TotalBytes * 0.1;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var ringHost = new Grid { Width = 86, Height = 86 };
            // the gauge writes the figure itself: each part of it in the colour that reads where the water stands
            ringHost.Children.Add(new TideGauge { Value = used, Low = low, Figure = ((int)Math.Round(used * 100)) + "%", Caption = Words.Get("used") });
            Grid.SetRowSpan(ringHost, 2);
            grid.Children.Add(ringHost);

            var info = new StackPanel { Margin = V.Space(left: 16, top: 2) };
            info.Children.Add(new TextBlock { Text = v.DisplayName, Style = (Style)FindResource("H3"), TextTrimming = TextTrimming.CharacterEllipsis });
            // the file system as a badge - seen at a glance, not read out of a grey line - then the kind of device
            var kind = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(top: 5) };
            if (!string.IsNullOrEmpty(v.FileSystemName))
            {
                var fs = new Border { Style = (Style)FindResource("Badge"), ToolTip = Words.Get("This drive's file system") };
                fs.Child = new TextBlock { Text = v.FileSystemName, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Live("AccentHover") };
                kind.Children.Add(fs);
            }
            // with TRIM said where it is on: such a drive erases what is deleted, which is what decides whether a
            // deleted file can ever be brought back
            bool? erases = Core.Recover.TrimStatus.ErasesDeleted(v, Core.Recover.TrimStatus.WindowsSendsTrim(string.Equals(v.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase)));
            bool trimOff = erases == false && v.Trim == true;   // an SSD that takes the command, with Windows set not to send it
            kind.Children.Add(new TextBlock
            {
                Text = v.DeviceDescription + (erases == true ? " (TRIM on)" : trimOff ? " (TRIM off)" : ""),
                Style = (Style)FindResource("Caption"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(kind.Children.Count > 0 ? 8 : 0, 0, 0, 0),
                ToolTip = erases == true ? Words.Get("TRIM is on. This SSD can erase permanently deleted files before recovery software can read them.")
                        : trimOff ? Words.Get("This SSD supports TRIM, but Windows has it turned off. Deleted data may remain until its space is reused.")
                        : null,
            });
            info.Children.Add(kind);
            // and how a scan will read it: Fast scan, or the standard one, which is slow - said before the scan, with the reason
            bool asAdministrator = false;
#if TESTS
            asAdministrator = FakeDrives != null;   // the made-up drives as most people see them: started as administrator
#endif
            string whySlow = ScanEngine.WhyNotFast(v, Settings.Current.ScanOptionsFor(v.Root).Method, asAdministrator);
            var modeInk = Theme.Live(whySlow == null ? "Success" : "Warning");
            var mode = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = V.Space(top: 6),
                ToolTip = whySlow == null ? Words.Get("Fast scan reads the drive's file index.")
                                          : "A scan reads this drive the standard way, folder by folder, which takes much longer: " + whySlow,
            };
            mode.Children.Add(new Path { Data = Visuals.Icon(whySlow == null ? "IcBolt" : "IcClock"), Width = 11, Height = 11, Stretch = Stretch.Uniform, Fill = modeInk, VerticalAlignment = VerticalAlignment.Center });
            mode.Children.Add(new TextBlock { Text = whySlow == null ? Words.Get("Fast scan") : Words.Get("Standard scan"), FontSize = 11.5, Foreground = modeInk, Margin = V.Space(left: 5) });
            info.Children.Add(mode);
            if (whySlow != null && ScanEngine.CanFastScanIfElevated(v))
            {
                bool needsAdministrator = !asAdministrator && !Elevation.IsAdministrator;
                var enable = new Button { Content = needsAdministrator ? Words.Get("Enable Fast scan…") : Words.Get("Enable Fast scan"), Style = (Style)FindResource("ScanSetupLink") };
                enable.Click += (s, e) => _main.EnableFastScan();
                enable.ToolTip = needsAdministrator ? Words.Get("Restart as administrator to scan the drive’s file index directly.")
                                                     : Words.Get("Use the drive’s file index for faster full scans.");
                info.Children.Add(enable);
            }
            if (v.IsLocal && v.IsNtfs)
            {
                if (TrackingSetup.Offered(v, Settings.Current.JournalRefresh))
                {
                    var setup = new Button { Content = Words.Get("Enable faster rescans…"), Style = (Style)FindResource("ScanSetupLink") };
                    setup.Click += (s, e) => SetUpTracking(v);
                    setup.IsEnabled = !TrackingSetup.IsPending(v.Letter);
                    setup.ToolTip = v.JournalActive == false ? Words.Get("File change tracking is off on this drive. See how it speeds up your next scan.")
                                                             : Words.Get("Windows tracks changes on this drive. Turn on faster rescans in SpaceTide to use them.");
                    System.Windows.Automation.AutomationProperties.SetName(setup, $"Enable faster rescans on {v.Letter}:");
                    info.Children.Add(setup);
                }
                else info.Children.Add(new TextBlock
                {
                    Text = v.JournalActive == true ? Words.Get("Faster rescans enabled") : Words.Get("Change tracking unavailable"),
                    Margin = V.Space(top: 2),
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)FindResource("Caption"),
                    Foreground = Theme.Live("Text2"),
                    ToolTip = v.JournalActive == true
                        ? Words.Get("After a full scan, SpaceTide can check the Windows change journal when you refresh the results.")
                        : Words.Get("Windows could not report whether it tracks changes on this drive."),
                });
            }
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);
            var capacity = new StackPanel { Margin = V.Space(left: 16, top: 10) };
            capacity.Children.Add(new TextBlock { Text = $"{Format.Bytes(v.UsedBytes)} {Words.Get("of")} {Format.Bytes(v.TotalBytes)}" });
            capacity.Children.Add(new TextBlock
            {
                Text = Format.Bytes(v.FreeBytes) + " " + Words.Get("free"),
                Foreground = Theme.Live(low ? "DangerBrush" : "Text2"),
                FontWeight = low ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = V.Space(top: 2),
            });
            Grid.SetRow(capacity, 1);
            Grid.SetColumn(capacity, 1);
            grid.Children.Add(capacity);

            // one main action per card: scan a drive that has no results yet, open the results of one that has
            bool scanned = AppState.I.Trees.TryGetValue(v.Root, out var tree);
            var combined = AppState.I.Trees.Values.Where(t => t.IsSet && t.Parts.Contains(v.Root, StringComparer.OrdinalIgnoreCase))
                                      .OrderByDescending(t => t.ScannedAt).FirstOrDefault();
            if (combined != null && (tree == null || combined.ScannedAt >= tree.ScannedAt)) { tree = combined; scanned = true; }
            int driveNode = tree?.FindByPath(v.Root) ?? -1;
            var live = _main.ActiveScan?.For(v.Root);
            // the drive's last scan may have been one folder on it: then the button scans the drive, and says so
            bool wholeDrive = driveNode >= 0;
            var scan = new Button { Content = wholeDrive ? Words.Get("Scan again") : Words.Get("Scan") + " " + (v.Letter != '\0' ? v.Letter + ":" : "drive") };
            scan.Click += async (s, e) =>
            {
                if (live?.Ready != null) await _main.OpenLocations("explore", v.Root);
                else if (live != null) _main.BrowseLocation(v.Root);
                else _main.StartScan(v.Root);
            };
            Button open = null;
            if (live != null)
            {
                scan.Content = live.Ready != null ? Words.Get("Open results") : Words.Get("Browse scan");
                scan.IsEnabled = !live.Unavailable;
            }
            else if (scanned)
            {
                open = new Button { Content = Words.Get("Open results") };
                open.Click += (s, e) =>
                {
                    if (AppState.I.Tree != tree) AppState.I.SetTree(tree);
                    _main.ShowSavedExplore(driveNode >= 0 ? driveNode : tree.Root);
                };
            }
            string status = live?.Status ?? (tree == null ? Words.Get("Ready to scan")
                : (wholeDrive ? Words.Get("Ready, scanned") + " " : Words.Get("Last scan here") + ": " + tree.RootPath + ", ") +
                  $"{Words.Age(tree.ScannedAt.ToUniversalTime().ToFileTimeUtc())}, {tree.Files[wholeDrive ? driveNode : tree.Root]:N0} {Words.Get("files")}");
            Button eject = null;
            if (v.Eject != null)
            {
                eject = new Button { Content = Words.Get("Eject…"), IsEnabled = !_ejecting, ToolTip = "Safely eject " + v.DisplayName };
                System.Windows.Automation.AutomationProperties.SetName(eject, "Eject " + v.DisplayName);
                eject.Click += async (s, e) => await EjectDrive(v);
            }
            return LocationCard(grid, scan, open, status, eject: eject);
        }

        void BuildTiles()
        {
            Tile("IcPie", Words.Get("Explore"), Words.Get("See which folders use the most space."), "explore");
            Tile("IcSearch", Words.Get("Search"), Words.Get("Find files and folders by name (Ctrl+F)."), "search");
            Tile("IcHistory", Words.Get("See what changed"), Words.Get("Compare with earlier scans."), "changes");
            Tile("IcApps", Words.Get("Apps & games"), Words.Get("Compare installed apps by size."), "apps");
            Tile("IcBroom", Words.Get("Free up space"), Words.Get("Caches, temp files and build folders."), "clean");
        }

        void Tile(string icon, string title, string text, string view)
        {
            var b = new Button { Margin = V.Space(right: 14), Padding = V.Space(18, 16, 18, 16), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Background = Theme.Live("CardBg") };
            var sp = new StackPanel();
            var ic = new LayoutBorder(9) { Width = 34, Height = 34, Background = Theme.Live("AccentSoft"), HorizontalAlignment = HorizontalAlignment.Left };
            ic.Child = new Path { Data = Visuals.Icon(icon), Width = 16, Height = 16, Stretch = Stretch.Uniform, Fill = Theme.Live("AccentHover") };
            sp.Children.Add(ic);
            // five tiles share the row: in a narrow window a title takes a second line rather than being cut off
            sp.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("H3"), Margin = V.Space(top: 12), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None });
            sp.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Sub"), FontSize = 12.5, Margin = V.Space(top: 4) });
            b.Content = sp;
            b.Click += (s, e) => _main.ShowView(view);
            Tiles.Children.Add(b);
        }

        /// <summary>One place for what to scan: a folder, several from any drives, drives - picked, or typed.</summary>
        async void ScanFolder_Click(object sender, RoutedEventArgs e)
        {
            string target = await ScanSetDialog.AskAsync(Window.GetWindow(this), AppState.I.FolderTarget);
            if (!string.IsNullOrEmpty(target)) _main.StartScan(target);
        }
    }
}
