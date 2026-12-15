using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Spacetide.Core;
using Spacetide.Core.Programs;

namespace Spacetide.UI.Views
{
    public sealed class AppRow : INotifyPropertyChanged
    {
        public InstalledApp App { get; set; }
        public string Name => App.Name;
        public string Publisher => App.Publisher.Length > 0 ? App.Publisher + (App.IsStore ? " (Microsoft Store)" : "") : App.Source;
        public string Version => App.Version;
        public string Installed => App.InstallDate?.ToString("yyyy-MM-dd") ?? "";
        public string Folder => App.Folder.Length > 0 ? App.Folder : App.OwnFolder;
        public bool HasFolder => App.Node >= 0 || App.DiskFolder.Length > 0;
        public string FolderTip => App.Node >= 0 ? "Show this app's folder in Explore"
            : App.DiskFolder.Length > 0 ? "Open this app’s folder in File Explorer"
            : "Windows has no install location for this app.";
        public bool CanUninstall => App.CanUninstall;
        public string UninstallTip => !App.CanUninstall ? App.WhyNotUninstall : App.UninstallInLauncher ? App.HowUninstalled : null;
        public long Bytes { get; set; }
        long _combinedBytes = -1;
        public bool Measured { get; set; }
        public string SizeText => Measured && App.SharesFolder ? "Shared" : Measured || Bytes > 0 ? Format.Bytes(Bytes) : "-";
        // Measured sizes are the normal case and need no label; only the exceptions say what they are.
        public string SizeNote => Measured && App.EditionFolder.Length > 0 ? Words.Get("edition only") :
            Bytes <= 0 || (Measured && App.MatchedBy != "folder name") ? "" : Measured ? Words.Get("by name") : "estimate";
        public Visibility NoteVisibility => SizeNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string SizeTip => Measured && App.SharesFolder ? Format.Bytes(_combinedBytes) + " in a folder used by multiple apps. Counted once in the total."
            : Measured && App.EditionFolder.Length > 0 ? "Files in this edition's folder. Other game data is stored outside it." +
                (_combinedBytes >= 0 ? " The whole installation uses " + Format.Bytes(_combinedBytes) + "." : "")
            : !Measured && Bytes <= 0 ? Words.Get("No size is known for this app.")
            : !Measured ? Words.Get("Size reported by the installer. Scan the drive to measure it.")
            : App.MatchedBy == "folder name" ? Words.Get("Estimated from a folder with a matching name.")
            : Words.Get("Space used by the app's folder in this scan.");
        public Brush SizeBrush => Measured ? Theme.Live("Text") : Theme.Live("Text2");
        public double Proportion { get; set; }
        public Brush BarBrush => Measured ? ShareBars.Fill(0) : Theme.Live("Muted");

        internal static List<AppRow> Measure(InstalledApps apps, FileTree tree, out long total)
        {
            var rows = new List<AppRow>(apps.All.Count);
            var folders = new HashSet<int>();
            foreach (var app in apps.All)
            {
                var row = new AppRow { App = app, Bytes = app.EstimatedBytes };
                rows.Add(row);
                int node = app.Node;
                if (tree == null || node < 0 || node >= tree.Count || !tree.IsAlive(node)) continue;
                row.Measured = true;
                row.Bytes = app.SharesFolder ? 0 : tree.Alloc[node];
                node = app.InstallationNode(tree);
                if (node != app.Node || app.SharesFolder) row._combinedBytes = tree.Alloc[node];
                folders.Add(node);
            }
            bool CountedByParent(int node)
            {
                while (node != tree.Root)
                {
                    node = tree.Parent[node];
                    if (folders.Contains(node)) return true;
                }
                return false;
            }
            total = 0;
            foreach (int node in folders)
                if (!CountedByParent(node)) total += tree.Alloc[node];
            return rows;
        }

        ImageSource _icon;
        public ImageSource Icon
        {
            get => _icon;
            set
            {
                _icon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvatarVisibility)));
            }
        }

        // Many apps register no icon.  Instead of a grey placeholder they get their initial on a colour that is always
        // the same for the same name, so the list still reads as a list of different things.
        public string Initial
        {
            get
            {
                foreach (char c in App.Name)
                    if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
                return "?";
            }
        }
        public Visibility AvatarVisibility => _icon == null ? Visibility.Visible : Visibility.Collapsed;
        public Brush AvatarBrush
        {
            get
            {
                int h = 17;
                foreach (char c in App.Name) h = unchecked(h * 31 + c);
                var b = new SolidColorBrush(Visuals.FromArgb(Visuals.Shade(Visuals.PaletteColor(Math.Abs(h % 997)), -0.28)));
                b.Freeze();
                return b;
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>The initial's tile takes the palette of the new theme.</summary>
        public void Recolor() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvatarBrush)));

        /// <summary>The share bars took other colours (Settings).</summary>
        public void Rebar() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BarBrush)));
    }

    public partial class AppsView : UserControl, IActivatable, IDetachable, IThemeAware
    {
        Action _unwatch;

        /// <summary>Stops listening to the scan (the page is being replaced).</summary>
        public void ThemeChanged()
        {
            foreach (var r in _all) r.Recolor();
        }

        public void Detach()
        {
            _measure?.Cancel();
            _unwatch?.Invoke();
            _columns?.Detach();
        }

        readonly MainWindow _main;
        List<AppRow> _all = new List<AppRow>();
        readonly HeaderSort _sort;
        int _version = -1, _format;
        string _bars = ShareBars.Key;
        string _inventorySummary = "";
        FileTree _tree, _measuredTree;
#if TESTS
        internal FileTree MeasuredSourceForTest => _measuredTree;
#endif
        CancellationTokenSource _measure;
        InstalledApps _apps;
        readonly GridColumns _columns;

        public AppsView(MainWindow main)
        {
            _main = main;
            InitializeComponent();
            PathCopy.Attach<AppRow>(List, row => row.App.Node >= 0 ? _tree?.GetPath(row.App.Node) : row.App.DiskFolder);
            _columns = new GridColumns(List, "apps")
                .Add(AppColumn, "app", min: 190)
                .Add(BarColumn, "bar")
                .Add(SizeColumn, "size", min: 78, max: 120, texts: () => _all.Select(r => r.SizeText), semiBold: true)
                .Add(VersionColumn, "version", min: 70, max: 150, texts: () => _all.Select(r => r.Version))
                .Add(InstalledColumn, "installed", min: 80, max: 120, texts: () => _all.Select(r => r.Installed))
                .Add(LocationColumn, "location", min: 140, max: 380, texts: () => _all.Select(r => r.Folder))
                .Add(ActionsColumn, "actions");
            _sort = new HeaderSort(List, (key, descending) => ApplyFilter())
                .Column(AppColumn, "app", descendingFirst: false)
                .Column(BarColumn, "share", descendingFirst: true)
                .Column(SizeColumn, "size", descendingFirst: true)
                .Column(VersionColumn, "version", descendingFirst: true)
                .Column(InstalledColumn, "installed", descendingFirst: true)
                .Column(LocationColumn, "location", descendingFirst: false);
            _sort.Set("size", true);
            _unwatch = AppState.I.Watch(onTree: () => { if (IsVisible) Rebuild(); }, onData: () => { if (IsVisible) Rebuild(); }, onApps: () => { if (IsVisible) Rebuild(); });
        }

        public void Activated()
        {
            string bars = ShareBars.Key;
            if (bars != _bars)
            {
                _bars = bars;
                foreach (var r in _all) r.Rebar();
            }
            _measuredTree = IgnoredPaths.Current.Apply(_measuredTree);
            var t = _measuredTree ?? AppState.I.Tree;
            if (_format != Format.SizeFormatKey || _apps != AppState.I.Apps || t != _tree || (t != null && t.Version != _version)) Rebuild();
        }

        async void Rebuild()
        {
            _measuredTree = IgnoredPaths.Current.Apply(_measuredTree);
            var t = _measuredTree ?? AppState.I.Tree;
            _tree = t;
            _version = t?.Version ?? -1;
            _format = Format.SizeFormatKey;
            _apps = AppState.I.Apps;
            if (_apps.All.Count == 0)
            {
                _all.Clear();
                List.ItemsSource = null;
                var reading = AppState.I.AppsLoading;
                if (reading != null && !reading.IsCompleted)
                {
                    using var loading = Loading.Begin(this, Words.Get("Reading installed apps and games"));
                    Subtitle.Text = Words.Get("Reading the list of apps and games...");
                    await reading;
                    if (_apps.All.Count > 0 || reading != AppState.I.AppsLoading) return;
                }
                Subtitle.Text = Words.Get("No installed apps found.");
                return;
            }
            var inventory = t == AppState.I.Tree ? _apps : _apps.ForMeasurement(t);
            _all = AppRow.Measure(inventory, t, out long measured);
            if (IgnoredPaths.Current.Active) _all.RemoveAll(r => IgnoredPaths.Current.Hides(r.App.DiskFolder));
            int matched = _all.Count(r => r.Measured);
            int games = _all.Count(r => r.App.IsGame);
            string counted = games > 0 ? $"{_all.Count - games:N0} apps and {games:N0} games" : $"{_all.Count:N0} apps";
            _inventorySummary = t == null || matched == 0
                ? counted + " on this Windows installation. Scan the drive to measure sizes on disk."
                : counted + $". Measured {Format.Bytes(measured)} across {matched:N0} on {t.RootPath}";
            // bars compare every app with the largest one
            long largest = _all.Count == 0 ? 1 : Math.Max(1, _all.Max(r => r.Bytes));
            foreach (var r in _all) r.Proportion = r.Bytes / (double)largest;
            ApplyFilter();
            _columns.ContentChanged();
            LoadIcons(_all);
        }

        bool _syncing;

        void SortHeader_Loaded(object sender, RoutedEventArgs e)
        {
            var header = (GridViewColumnHeader)sender;
            if (header.Role != GridViewColumnHeaderRole.Normal || header.Column == null || header.Column == ActionsColumn) return;
            // WPF creates these headers from right to left.
            header.TabIndex = ((GridView)List.View).Columns.IndexOf(header.Column);
            header.Focusable = true;
        }

        void SortHeader_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Space or Key.Enter) || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) ((GridViewColumnHeader)sender).RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
        }

        void Filter_Changed(object sender, EventArgs e) => ApplyFilter();

        void Locations_Changed(object sender, EventArgs e)
        {
            MeasureLocations.Visibility = Locations.Paths.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
        }

        async void MeasureLocations_Click(object sender, RoutedEventArgs e)
        {
            string source = Locations.Target;
            if (source == null || _measure != null) return;
            using var stop = _measure = new CancellationTokenSource();
            using var button = new Controls.RunningButton(MeasureLocations, stop, Words.Get("Stop"));
            using var loading = Loading.Begin(this, Words.Get("Measuring installed apps"));
            using var turn = _main.ScheduleWork("apps", Words.Get("Measure install locations"), stop.Token);
            Locations.IsEnabled = false;
            try
            {
                if (!await turn.Ready) return;
                var tree = await ToolFileSource.Read(source, stop.Token);
                if (!stop.IsCancellationRequested) { _measuredTree = tree; Rebuild(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _main.Toast("Could not measure install locations. " + ex.Message); }
            finally { _measure = null; Locations.IsEnabled = MeasureLocations.IsEnabled = true; }
        }

        void ApplyFilter()
        {
            if (_sort == null || _syncing) return;
            string q = Search.Text.Trim();
            string kind = KindApps.IsChecked == true ? "Apps" : KindGames.IsChecked == true ? "Games"
                : KindStore.IsChecked == true ? "Apps from the Microsoft Store" : null;
            var paths = Locations.Paths;
            ActiveFilters.Show(ClearFilters,
                (kind, () => KindAll.IsChecked = true, null),
                (paths.Length == 0 ? null : paths.Length == 1 ? "Location: " + paths[0] : $"{paths.Length} locations",
                    () => Locations.SetTarget(null), string.Join(", ", paths)),
                (q.Length == 0 ? null : "Search: " + q, () => Search.Text = "", null));
            IEnumerable<AppRow> rows = _all;
            if (Locations.Paths.Length > 0) rows = rows.Where(r => Locations.Paths.Any(p =>
                (!string.IsNullOrEmpty(r.Folder) && ScanSet.Contains(p, r.Folder)) ||
                (!string.IsNullOrEmpty(r.App.DiskFolder) && ScanSet.Contains(p, r.App.DiskFolder))));
            if (KindApps.IsChecked == true) rows = rows.Where(r => !r.App.IsGame && !r.App.IsStore);
            else if (KindGames.IsChecked == true) rows = rows.Where(r => r.App.IsGame);
            else if (KindStore.IsChecked == true) rows = rows.Where(r => r.App.IsStore && !r.App.IsGame);
            var filter = Search.ReadFilter();
            if (q.Length > 0) rows = rows.Where(r => filter.Matches(r.Name) || filter.Matches(r.App.Publisher));
            bool d = _sort.Descending;
            switch (_sort.Key)
            {
                case "app": rows = d ? rows.OrderByDescending(r => r.Name, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase); break;
                case "version": rows = d ? rows.OrderByDescending(r => VersionKey(r.Version)) : rows.OrderBy(r => VersionKey(r.Version)); break;
                case "installed": rows = d ? rows.OrderByDescending(r => r.App.InstallDate ?? DateTime.MinValue) : rows.OrderBy(r => r.App.InstallDate ?? DateTime.MaxValue); break;
                case "location": rows = d ? rows.OrderByDescending(r => r.Folder, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(r => r.Folder, StringComparer.CurrentCultureIgnoreCase); break;
                default: rows = d ? rows.OrderByDescending(r => r.Bytes) : rows.OrderBy(r => r.Bytes); break;
            }
            var visible = rows.ToList();
            if (filter.Problem != null) visible.Clear();
            List.ItemsSource = visible;
            Subtitle.Text = filter.Problem ?? (Locations.Paths.Length == 0 ? _inventorySummary : $"{visible.Count:N0} matching installations");
        }

        void ClearFilters()
        {
            _syncing = true;
            try
            {
                KindAll.IsChecked = true;
                Locations.SetTarget(null);
                Search.Text = "";
            }
            finally { _syncing = false; }
            ApplyFilter();
        }

        /// <summary>Versions in number order (10.2 after 9.8), padded so they compare as text.</summary>
        static string VersionKey(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            var sb = new System.Text.StringBuilder();
            foreach (var part in v.Split('.', '-', ' '))
                sb.Append(int.TryParse(part, out int n) ? n.ToString("D10") : part).Append('.');
            return sb.ToString();
        }

        // ------------------------------------------------------------------ icons

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static readonly Dictionary<string, ImageSource> IconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        async void LoadIcons(List<AppRow> rows)
        {
            using var loading = Loading.Begin(this, Words.Get("Loading app icons"));
            var work = rows.Where(r => r.Icon == null && !string.IsNullOrEmpty(r.App.DisplayIcon)).ToList();
            foreach (var r in work)
            {
                string spec = r.App.DisplayIcon;
                if (IconCache.TryGetValue(spec, out var cached))
                {
                    r.Icon = cached;
                    continue;
                }
                var img = await Task.Run(() => LoadIcon(spec));
                IconCache[spec] = img;
                r.Icon = img;
            }
        }

        static ImageSource LoadIcon(string spec)
        {
            try
            {
                string s = Environment.ExpandEnvironmentVariables(spec.Trim());
                int index = 0;
                string path = s.Trim('"');
                int comma = s.LastIndexOf(',');
                if (comma > 2 && int.TryParse(s.Substring(comma + 1).Trim(), out int idx))
                {
                    index = idx;
                    path = s.Substring(0, comma).Trim().Trim('"');
                }
                if (!File.Exists(path)) return null;
                var large = new IntPtr[1];
                if (ExtractIconEx(path, index, large, null, 1) == 0 || large[0] == IntPtr.Zero) return null;
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                finally { DestroyIcon(large[0]); }
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ actions

        static AppRow RowOf(object sender) => (sender as FrameworkElement)?.DataContext as AppRow;

        void Folder_Click(object sender, RoutedEventArgs e)
        {
            var r = RowOf(sender);
            if (r == null) return;
            if (r.App.Node >= 0 && _tree != null) ShowFolder(r);
            else if (r.App.DiskFolder.Length > 0) ShellOps.OpenFolder(r.App.OwnFolder);
        }

        void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ListSelection.ItemAt(List, e)?.Content is AppRow r && r.App.Node >= 0 && _tree != null) ShowFolder(r);
        }

        void ShowFolder(AppRow row)
        {
            if (_tree != AppState.I.Tree) AppState.I.SetTree(_tree);
            Actions.ShowInExplore(row.App.Node);
        }

        void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            var r = RowOf(sender);
            if (r == null) return;
            var app = r.App;
            string size = r.Bytes > 0 && app.EditionFolder.Length == 0 && !app.SharesFolder ? $" It uses about {Format.Bytes(r.Bytes)}." : "";
            if (!app.UninstallInLauncher && !Dialogs.Confirm(Window.GetWindow(this), "Uninstall " + app.Name + "?",
                    app.HowUninstalled + size + "\n\nSpaceTide updates the charts after the uninstall finishes.",
                    Words.Get("Uninstall"), danger: true, review: app.IsStore))
                return;
            string err = InstalledApps.Uninstall(app);
            if (err != null) Dialogs.Error(Window.GetWindow(this), Words.Get("Could not uninstall"), err);
            else
            {
                _main.Toast(app.UninstallInLauncher ? app.HowUninstalled
                                                    : "Started the uninstaller for " + app.Name + " - SpaceTide will update when it finishes");
                UninstallWatcher.Watch(app);
            }
        }

        void OpenSettings_Click(object sender, RoutedEventArgs e) => InstalledApps.OpenAppsSettings();
    }
}
