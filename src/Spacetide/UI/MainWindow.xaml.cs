using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow : Window
    {
        readonly Dictionary<string, FrameworkElement> _views = new Dictionary<string, FrameworkElement>();
        readonly string[] _args;
        readonly string _startupScan;

        /// <summary>Switches of the window that take no value: a folder to scan may come after them.</summary>
        static readonly string[] PlainSwitches = { "--no-elevate", "--tray" };
        CancellationTokenSource _scanCts;
        ScanProgress _progress;
        readonly DispatcherTimer _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        readonly DispatcherTimer _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        bool _navSuppress;
        string _current = "";
        readonly LocationButton _browseLocation = new LocationButton();

        public MainWindow(string[] args) : this(args, args == null ? null : ScanArgument(args)) { }

        internal MainWindow(string[] args, string scan)
        {
            InitializeComponent();
            SourceInitialized += (s, e) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(this)).AddHook(DriveNotification);
            _browseLocation.Click += (s, e) => ChooseLocations(_current, AppState.I.FolderTarget, sharedFolder: true);
            AppState.I.FolderChanged += BrowseFolderChanged;
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl))
                .AddValueChanged(ViewHost, ViewLocationChanged);
            _args = args ?? new string[0];
            _startupScan = scan;
            RootGrid.SizeChanged += (s, e) => { if (e.WidthChanged) FitSidebarRoom(); };
            ApplyScale(initial: true);
            bool timingTest = false;
            PrepareTestWindow(ref timingTest);         // screenshot and timing modes (developer copy only)
            RefreshStartupReminder();
            if (!Settings.Disabled && !Settings.Current.HideAdminNotice && !FastScanOn)
            {
                AdminNotice.Visibility = Visibility.Visible;
                UpdateAdminNotice();
            }
            if (!Settings.Disabled && !timingTest) RestorePlacement();
            Closing += (s, e) =>
            {
                // The first close asks: close, or wait in the notification area?  The answer is kept (Settings changes it).
                if (!timingTest && !Settings.Disabled && !BackgroundTasks.Exiting && !Settings.Current.TrayAsked && !Settings.Current.TrayMode)
                {
                    int choice = Dialogs.Choose(this, Words.Get("Keep SpaceTide running in the system tray?"),
                        "Keep scans and other work running when you close the window. Click the icon by the clock to return." +
                        Environment.NewLine + Environment.NewLine + "SpaceTide remembers this choice. You can change it in Settings under Background work.",
                        new[] { Words.Get("Keep in tray"), Words.Get("Exit SpaceTide"), Words.Get("Cancel") }, -1, 0);
                    if (choice < 0)
                    {
                        e.Cancel = true;        // Cancel or Esc: the window stays
                        return;
                    }
                    Settings.Current.TrayAsked = true;
                    Settings.Current.TrayMode = choice == 0;
                    Settings.Current.Save();
                    BackgroundTasks.Apply();
                }
                // with the notification-area icon on, closing only hides the window (Exit is in the icon's menu)
                if (BackgroundTasks.KeepsRunning && !BackgroundTasks.Exiting && (!timingTest || Arg("--tray-test") != null))
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                LeaveChartRoom();   // the size to remember is the window's own, not the screen's
                if (!timingTest) SavePlacement();
                SaveHistoryNow();
                SaveScanOnExit();
            };
            PreviewKeyDown += OnShortcut;
            ScanEngine.DeferTidyUp = true;      // memory is tidied up after the results are on screen (TidyUpLater)
            Deactivated += (s, e) => TidyUpNow();
            StateChanged += (s, e) =>
            {
                UpdateMaxState();
                if (WindowState != WindowState.Minimized) _beforeMinimize = WindowState;
                if (WindowState == WindowState.Minimized && IsVisible && BackgroundTasks.KeepsRunning) HideToTray();
            };
            Loaded += OnLoaded;
            Closed += (s, e) =>
            {
                IsClosed = true;
                CloseActivityList();
                AppState.I.FolderChanged -= BrowseFolderChanged;
                if (Opening?.FirstLayout == null) Opening?.Stop.Cancel();
                _scanCts?.Cancel();
                _progress?.Pause?.Set(false);   // a check carries on without the window, as it did before it was paused
                foreach (var row in ToolActivities.Children.OfType<Controls.ToolActivity>()) row.Release();   // and so does other work
                System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl))
                    .RemoveValueChanged(ViewHost, ViewLocationChanged);
            };
            _scanTimer.Tick += (s, e) => UpdateScanProgress();
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                if (!Settings.Current.Animations)
                {
                    ToastHost.BeginAnimation(OpacityProperty, null);
                    ToastHost.Visibility = Visibility.Collapsed;
                    return;
                }
                // fade out rather than vanish; a toast that arrived in the meantime keeps the card on screen
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
                fade.Completed += (s2, e2) => { if (!_toastTimer.IsEnabled) ToastHost.Visibility = Visibility.Collapsed; };
                ToastHost.BeginAnimation(OpacityProperty, fade);
            };
            Theme.Changed += Recolor;   // Windows switched between light and dark while the app follows it
            AppState.I.TreeChanged += UpdateStatus;
            AppState.I.DataChanged += UpdateStatus;
            if (string.IsNullOrEmpty(_startupScan) || Settings.Disabled) AppState.I.LoadAppsAsync();
            else Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(AppState.I.LoadAppsAsync));
            ApplyMemoryUse();
            ShowAccessStatus(Elevation.IsAdministrator);
            UpdateStatus();
            ApplySimple();
            ApplySidebarColors();
            ApplyWorkMode();
            ApplyTaskAnimation();
            // A requested or saved scan goes straight to Explore. Overview discovers drives when opened.
            if (StartupPreload.IsPending || (!Settings.Disabled && !string.IsNullOrEmpty(_startupScan))) _current = "home";
            else ShowView("home");
        }

        // The screenshot and timing modes (MainWindow.TestModes.cs) are only in the developer copy that
        // build.ps1 -Tests makes; in the app the calls to these compile to nothing.
        partial void PrepareTestWindow(ref bool timingTest);
        partial void RunTestMode(string scan, ref Task<bool> handled);

        IntPtr DriveNotification(IntPtr hwnd, int message, IntPtr change, IntPtr data, ref bool handled)
        {
            // Top-level windows receive volume arrivals and removals. Several partitions can arrive together.
            if (message == 0x219 && (change.ToInt64() == 0x8000 || change.ToInt64() == 0x8004) &&
                data != IntPtr.Zero && System.Runtime.InteropServices.Marshal.ReadInt32(data, 4) == 2 && !_driveUpdateQueued)
            {
                _driveUpdateQueued = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _driveUpdateQueued = false;
                    if (IsClosed) return;
                    if (ViewHost.Content is HomeView home && home.IsVisible) home.DrivesChanged();
                    if (_views.TryGetValue("drives", out var page)) ((DrivesView)page).DrivesChanged();
                }));
            }
            return IntPtr.Zero;
        }

        bool _driveUpdateQueued;

        string Arg(string name) => Arg(_args, name);

        static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Length ? args[i + 1] : "";
            return null;
        }

        internal static string ScanArgument(string[] args)
        {
            string scan = Arg(args, "--scan");
            if (scan != null) return scan;
            // a folder on its own: started from File Explorer's "Analyze with SpaceTide" (or a shortcut) - after any
            // switches that take no value, so "--no-elevate D:\Photos" scans it too
            int first = 0;
            while (first < args.Length && Array.Exists(PlainSwitches, s => string.Equals(s, args[first], StringComparison.OrdinalIgnoreCase))) first++;
            string folderArg = first < args.Length && !args[first].StartsWith("--") ? ShellIntegration.NormalizeArg(args[first]) : null;
            return Directory.Exists(folderArg) ? folderArg : null;
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            string scan = _startupScan;
            Task<bool> testMode = null;
            RunTestMode(scan, ref testMode);
            if (testMode != null && await testMode) return;
            if (Arg("--recover-locations") is string locations && locations.Length > 0)
            {
                GetView<RecoverView>("recover").InitialLocations = ScanSet.Canonical(locations);
                ShowView("recover");
            }
            else if (!string.IsNullOrEmpty(scan))
            {
                if (Opening == null) StartScan(scan);
                else
                {
                    var opening = Opening;
                    Opening = null;
                    opening.FirstLayout ??= opening.Scan.Status == TaskStatus.RanToCompletion
                        ? ShowFinishedScan(opening) : StartScanAsync(scan, opening: opening);
                }
                if (ViewHost.Content == null && !IsClosed) ShowView("home");
            }
            else if (!Settings.Disabled && Settings.Current.ReopenLastScan)
                await OpenLastScanAtStartup();
            else GetView<HomeView>("home").LoadInitialDrives();
            StartWarmUp();   // (a saved scan started it once it was drawn)
            // the background helper the user switched on: make sure it is running and registered for this copy of the app
            if (!Settings.Disabled && Settings.Current.FollowChanges && !JournalFollower.IsRunning)
                await Task.Run(() => JournalFollower.SetEnabled(true));
        }

        // ------------------------------------------------------------------ keyboard shortcuts

        void OnShortcut(object sender, System.Windows.Input.KeyEventArgs e)
        {
            var mods = System.Windows.Input.Keyboard.Modifiers;
            bool typing = System.Windows.Input.Keyboard.FocusedElement is TextBox;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            var s = AppState.I;
            if (BusyOverlay.IsVisible && !(key == System.Windows.Input.Key.F && mods == System.Windows.Input.ModifierKeys.Control)) return;
            if (Arranging)
            {
                if (key == System.Windows.Input.Key.Escape)
                {
                    if (System.Windows.Input.Mouse.Captured is System.Windows.Controls.Primitives.Thumb thumb && thumb.IsDragging)
                        thumb.CancelDrag();
                    else SetArranging(false);
                    e.Handled = true;
                }
                return;
            }
            if (key == System.Windows.Input.Key.Enter && mods == 0 && ViewHost.Content is RenameView or DeleteFilesView or CopyView or DuplicatesView &&
                (e.IsRepeat || System.Windows.Input.Keyboard.FocusedElement is not
                    (System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.Selector or MenuItem or TextBox { AcceptsReturn: true })))
            {
                e.Handled = true;
                if (e.IsRepeat) return;
                switch (ViewHost.Content)
                {
                    case RenameView rename: rename.DefaultAction(typing); break;
                    case DeleteFilesView delete: delete.DefaultAction(typing); break;
                    case CopyView copy: copy.DefaultAction(typing); break;
                    case DuplicatesView duplicates: duplicates.DefaultAction(); break;
                }
            }
            else if (key == System.Windows.Input.Key.F5 && PageLocation.Content != null && (mods == 0 || mods == System.Windows.Input.ModifierKeys.Control) && (s.Tree != null || s.IsScanning))
            {
                Rescan(full: mods != 0); // F5 refreshes what changed; Ctrl+F5 scans everything again
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.Back && mods == 0 && !typing && UpBtn.IsEnabled)
            {
                NavigateUp();
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.Left && mods == System.Windows.Input.ModifierKeys.Alt && BackBtn.IsEnabled)
            {
                NavigateBack();
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.B && mods == System.Windows.Input.ModifierKeys.Control && _chartRoom == ChartRoom.Page)
            {
                if (!e.IsRepeat) ToggleSidebar();
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.F && mods == System.Windows.Input.ModifierKeys.Control &&
                     _current == "settings" && GetView<SettingsView>("settings").FocusSearch())
            {
                e.Handled = true;   // the settings' own search first; a second Ctrl+F goes on to Search
            }
            else if (key == System.Windows.Input.Key.F && mods == System.Windows.Input.ModifierKeys.Control)
            {
                ShowView("search");   // every file and folder by name
                GetView<SearchView>("search")?.FocusQuery();
                e.Handled = true;
            }
            else if (mods == System.Windows.Input.ModifierKeys.Control && (key == System.Windows.Input.Key.OemPlus || key == System.Windows.Input.Key.Add))
            {
                ChangeZoom(+0.1);
                e.Handled = true;
            }
            else if (mods == System.Windows.Input.ModifierKeys.Control && (key == System.Windows.Input.Key.OemMinus || key == System.Windows.Input.Key.Subtract))
            {
                ChangeZoom(-0.1);
                e.Handled = true;
            }
            else if (mods == System.Windows.Input.ModifierKeys.Control && (key == System.Windows.Input.Key.D0 || key == System.Windows.Input.Key.NumPad0))
            {
                ChangeZoom(0);
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.Escape && mods == 0 && ViewHost.Content is ExploreView escapeView && escapeView.LeaveEnlarged())
            {
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.F11 && mods == 0 && ViewHost.Content is ExploreView fullView && s.Tree != null &&
                     Settings.Current.ExploreChartVisible)
            {
                fullView.ToggleFullScreen();
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.C && (mods == 0 || mods == System.Windows.Input.ModifierKeys.Shift) && !typing && ViewHost.Content is ExploreView chartView && s.Tree != null &&
                     Settings.Current.ExploreChartVisible && !Settings.Current.Simple)
            {
                chartView.NextChart(mods == 0 ? 1 : -1);
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.N && mods == 0 && !typing && ViewHost.Content is ExploreView namesView &&
                     Settings.Current.ExploreChartVisible)
            {
                namesView.ToggleNames();
                e.Handled = true;
            }
            else if (_current == "rename" && GetView<RenameView>("rename")?.OnKey(key, mods, typing) == true)
            {
                e.Handled = true;   // Ctrl+V: files copied in File Explorer; Ctrl+Enter: rename
            }
            else if (ViewHost.Content is DeleteFilesView deletion && deletion.OnKey(key, mods, typing))
            {
                e.Handled = true;
            }
            else if (ViewHost.Content is CopyView copying && copying.OnKey(key, mods, typing))
            {
                e.Handled = true;   // Ctrl+V: files copied in File Explorer
            }
        }

        // ------------------------------------------------------------------ navigation

        readonly Dictionary<string, RadioButton> _navMap = new Dictionary<string, RadioButton>();

        void EnsureNavMap()
        {
            if (_navMap.Count > 0) return;
            _navMap["home"] = NavHome;
            _navMap["explore"] = NavExplore;
            _navMap["search"] = NavSearch;
            _navMap["rename"] = NavRename;
            _navMap["files"] = NavFiles;
            _navMap["types"] = NavTypes;
            _navMap["apps"] = NavApps;
            _navMap["dupes"] = NavDupes;
            _navMap["delete"] = NavDelete;
            _navMap["copy"] = NavCopy;
            _navMap["clean"] = NavClean;
            _navMap["recover"] = NavRecover;
            _navMap["changes"] = NavChanges;
            _navMap["drives"] = NavDrives;
            _navMap["about"] = NavAbout;
            _navMap["settings"] = NavSettings;
        }

        internal void ApplySidebarColors()
        {
            // Use the palette's contrast-adjusted inks, including when Windows changes the theme.
            foreach (var entry in _navMap)
            {
                if (Settings.Current.SidebarIcons == SidebarColors.Neutral)
                {
                    entry.Value.ClearValue(Control.BackgroundProperty);
                    continue;
                }
                string ink = Settings.Current.SidebarIcons == SidebarColors.Accent ? "AccentHover" : entry.Key switch
                {
                    "home" or "rename" or "about" => "ItemInkDocuments",
                    "explore" or "copy" or "drives" => "ItemInkCode",
                    "search" or "clean" => "ItemInkArchives",
                    "files" or "dupes" => "ItemInkAudio",
                    "types" or "apps" => "ItemInkImages",
                    "changes" or "recover" => "ItemInkData",
                    "delete" => "ItemInkVideo",
                    _ => "ItemInkSystem"
                };
                entry.Value.SetResourceReference(Control.BackgroundProperty, ink);
            }
        }

        void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (_navSuppress || ViewHost == null) return; // fires during InitializeComponent for IsChecked="True"
            EnsureNavMap();
            foreach (var kv in _navMap)
                if (ReferenceEquals(kv.Value, sender)) { ShowView(kv.Key); break; }
        }

        // ------------------------------------------------------------------ the simple view

        /// <summary>The tools of the simple view, which are what the app is for: seeing what fills the disk, finding
        /// any file, and giving files new names.</summary>
        static readonly string[] MainTools = { "home", "explore", "search", "rename", "settings", "about" };

        /// <summary>Tools opened another way while the list is short (Ctrl+F, a button on a page): each stays in the
        /// list from then on, so the page on screen is never one the list does not name.</summary>
        readonly HashSet<string> _opened = new HashSet<string>();

        /// <summary>
        /// Shows the short list of tools or all of them, as the settings say (<see cref="Settings.Simple"/>), and has
        /// the pages that leave things out in the simple view follow.  Nothing is switched off by it: every tool is
        /// one click on "More tools" away, and whatever a page links to still opens.
        /// </summary>
        public void ApplySimple()
        {
            EnsureNavMap();
            bool simple = Settings.Current.Simple;
            foreach (var kv in _navMap)
                kv.Value.Visibility = !simple || Loading.GetPending(kv.Value) > 0 || kv.Key == _current || _opened.Contains(kv.Key) || Array.IndexOf(MainTools, kv.Key) >= 0 ? Visibility.Visible : Visibility.Collapsed;
            NavMore.Content = simple ? Words.Get("More tools") : Words.Get("Fewer tools");
            NavMore.Tag = FindResource(simple ? "IcChevronDown" : "IcChevronUp");
            NavMore.ToolTip = simple ? Words.Get("Show all tools and Explore chart controls")
                                     : Words.Get("Show only the main tools: Overview, Explore, Search and Rename");
            if (_views.TryGetValue("explore", out var explore)) (explore as ExploreView)?.ApplySimple();
            if (_views.TryGetValue("home", out var home)) (home as HomeView)?.Refresh();
        }

        /// <summary>"More tools" / "Fewer tools" was chosen - by a click, a key, or a screen reader selecting it (which
        /// marks it without clicking: hence Checked, not Click).</summary>
        void More_Checked(object sender, RoutedEventArgs e)
        {
            NavMore.IsChecked = false;   // a switch, not a page: it never stays marked
            Settings.Current.Simple = !Settings.Current.Simple;
            Settings.Current.Save();
            _opened.Clear();
            ApplySimple();
        }

        // In a short window the list scrolls. Show the selection after the sidebar has been laid out.
        void RevealNavItem(RadioButton item) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (item.IsVisible) item.BringIntoView(); }));

        public void ShowView(string key) => ShowView(key, rememberPane: true);

        void ShowView(string key, bool rememberPane)
        {
            EnsureNavMap();
            if (_navMap.TryGetValue(key, out var rb) && rb.Visibility != Visibility.Visible)
            {
                _opened.Add(key);   // a tool the short list leaves out, opened another way: it joins the list
                rb.Visibility = Visibility.Visible;
            }
            if (rb != null && rb.IsChecked != true)
            {
                _navSuppress = true;
                rb.IsChecked = true;
                _navSuppress = false;
            }
            if (rb != null) RevealNavItem(rb);
            // another page opens while Explore's chart has the whole window: the window is itself again
            if (key != "explore" && _chartRoom != ChartRoom.Page && _views.TryGetValue("explore", out var chartPage)) (chartPage as ExploreView)?.LeaveFull();
            var view = GetView(key);
            if (!ReferenceEquals(ViewHost.Content, view))
            {
                if (Arranging) SetArranging(false);
                ViewHost.Content = view;
                if (Settings.Current.Animations)
                {
                    view.Opacity = 0;
                    // brief: the page can be read and used at once, the fade only softens the change
                    view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(80)));
                }
                else
                {
                    view.BeginAnimation(OpacityProperty, null);   // a fade still under way ends at once
                    view.Opacity = 1;   // a page faded in before keeps 0 under its finished fade
                }
            }
            string left = _current;
            if (rememberPane && left != key && left.Length > 0) RememberPane(left);
            _current = key;
            ShowCurrentCard();
            if (left != key || key == "explore") UpdateStatus();
            (view as IActivatable)?.Activated();
            UpdateNavigation();
            // files renamed on the Rename page: the scan follows once the page is left, so the others show the new names
            if (left == "rename" && key != "rename" && _views.TryGetValue("rename", out var rename)) (rename as RenameView)?.Left();
        }

        // Keep the page's real picker (including its actions, accessible label and enabled state) in one place.
        void ViewLocationChanged(object sender, EventArgs e)
        {
            var view = ViewHost.Content;
            FrameworkElement picker = view switch
            {
                ExploreView page => page.Locations,
                LiveScanView page => page.ScanLocations,
                SearchView page => page.Locations,
                LargestFilesView page => page.Locations,
                FileTypesView page => page.LocationControl,
                GrowthView page => page.Locations,
                HomeView => _browseLocation,
                _ => null
            };
            if (picker?.Parent is Panel panel) panel.Children.Remove(picker);
            if (picker != null)
            {
                picker.Margin = new Thickness(0);
                Grid.SetColumnSpan(PageLocation, view is ExploreView ? 1 : 2);
                if (picker is LocationButton button) button.UseInHeader(besideTrail: view is ExploreView);
            }
            PageLocation.Content = picker;
            PlaceExplorePath();
            ScopeBand.Visibility = picker == null ? Visibility.Collapsed : Visibility.Visible;
            BrowseFolderChanged();
        }

        void BrowseFolderChanged()
        {
            UpdateBrowseLocation();
            if (ViewHost.Content is GrowthView growth) growth.UpdateLocation();
            UpdateNavigation();
        }

        void UpdateBrowseLocation()
        {
            if (PageLocation.Content == _browseLocation) _browseLocation.SetTarget(AppState.I.FolderTarget);
        }

        void ChangeLocation_Click(object sender, RoutedEventArgs e)
        {
            if (PageLocation.Content is Button button && button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        void PlaceExplorePath()
        {
            var view = ViewHost.Content;
            PaneHeader.Visibility = _chartRoom == ChartRoom.Page && PageLocation.Content != null
                ? Visibility.Visible : Visibility.Collapsed;
            ScopeTrail.Content = null;
            if (NavTools.Parent is Panel old) old.Children.Remove(NavTools);
            if (_chartRoom == ChartRoom.Page) LocationNav.Content = NavTools;
            if (!(view is ExploreView explore)) return;
            if (_chartRoom != ChartRoom.Page)
            {
                LocationNav.Content = null;
                explore.ControlsLeft.Children.Insert(0, NavTools);
            }
            var crumbs = explore.CrumbScroll;
            if (_chartRoom != ChartRoom.Page)
            {
                if (crumbs.Parent == null) explore.Toolbar.Children.Add(crumbs);
            }
            else
            {
                if (crumbs.Parent is Panel panel) panel.Children.Remove(crumbs);
                ScopeTrail.Content = crumbs;
            }
        }

        async void ScanHistory_Click(object sender, RoutedEventArgs e) => await ScanHistoryDialog.Toggle(this);

        void ActionLog_Click(object sender, RoutedEventArgs e) => FileHistoryDialog.Show(this);

        internal async void ReviewDeletion(FileTree tree, IList<int> nodes)
        {
            if (!ReferenceEquals(tree, AppState.I.Tree)) { Toast(Words.Get("The scan changed. Select the files again.")); return; }
            ShowView("delete");
            await GetView<DeleteFilesView>("delete").AddSelection(tree, nodes);
        }

        /// <summary>Opens Copy / Move with these items of the open scan added to its list.</summary>
        internal void AddToCopy(FileTree tree, IList<int> nodes)
        {
            if (!ReferenceEquals(tree, AppState.I.Tree)) { Toast(Words.Get("The scan changed. Select the files again.")); return; }
            ShowView("copy");
            GetView<CopyView>("copy").AddSelection(tree, nodes);
        }

        internal void MoveFiles(FileTree tree, IList<int> nodes)
        {
            tree = tree?.Source;
            if (tree == null || tree != AppState.I.Tree) { Toast(Words.Get("The scan changed. Select the files again.")); return; }
            if (nodes.Count > 0 && GetView<CopyView>("copy").OpenMove(tree, nodes)) ShowView("copy");
        }

        /// <summary>Opens the Rename page on these files added to the preview from Search, Largest files or Explore.</summary>
        public void RenameFiles(IList<string> files)
        {
            ShowView("rename");
            GetView<RenameView>("rename")?.Take(files);
        }

        public void RenameFiles(FileTree tree, IList<int> files)
        {
            tree = tree?.Source;   // from Explore's filtered view: the same entries in the scan
            if (tree == null || tree != AppState.I.Tree) return;
            ShowView("rename");
            GetView<RenameView>("rename")?.Take(tree, files);
        }

        /// <summary>Opens the Rename page on the files of a folder.</summary>
        public void RenameFolder(string folder)
        {
            ShowView("rename");
            GetView<RenameView>("rename")?.TakeFolder(folder);
        }

        public T GetView<T>(string key) where T : FrameworkElement => GetView(key) as T;

        /// <summary>
        /// Builds every page again (after the theme changed: pages built in code took a copy of the old colours).
        /// What the pages show - the scan, the folder, the selection - lives in AppState and stays.
        /// </summary>
        /// <summary>
        /// The theme changed: every page takes the new colours where it is.  Nothing is built again, so no page loses
        /// its place, its scroll position or what it was showing.  The shared brushes change colour by themselves
        /// (Theme.Apply); the charts, which draw themselves, draw again; pages that picked palette colours of their own
        /// pick them again (IThemeAware).
        /// </summary>
        public void Recolor()
        {
            Redraw(this);
            foreach (var v in _views.Values)
            {
                if (v.Parent == null) Redraw(v);   // the pages not on screen (the one on screen was drawn again above)
                (v as IThemeAware)?.ThemeChanged();
            }
            UpdateStatus();
        }

        /// <summary>Every chart and other self-drawn control below <paramref name="root"/> draws again.</summary>
        static void Redraw(DependencyObject root)
        {
            if (root is IFolderChart chart) chart.Refresh();   // laid out again: its colours come from the palette
            else if (root is FrameworkElement fe && fe.GetType().Namespace == typeof(IFolderChart).Namespace) fe.InvalidateVisual();
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++) Redraw(VisualTreeHelper.GetChild(root, i));
        }

        /// <summary>Makes every page anew (the window went to the notification area and lets go of them).</summary>
        public void RebuildViews()
        {
            string current = string.IsNullOrEmpty(_current) ? "home" : _current;
            foreach (var v in _views.Values)
            {
                Loading.Observe(v, null);
                (v as IDetachable)?.Detach();
            }
            _views.Clear();
            ViewHost.Content = null;
            ShowView(current);
            UpdateStatus();
        }

        FrameworkElement GetView(string key)
        {
            if (_views.TryGetValue(key, out var v)) return v;
            switch (key)
            {
                case "home": v = new HomeView(this); break;
                case "explore":
                    var ex = new ExploreView();
                    ex.FindDuplicatesRequested += node => ShowDuplicatesFor(node);
                    ex.LargestFilesRequested += node => ShowLargestFilesIn(node);
                    ex.FileTypesRequested += node => ShowFileTypesIn(node);
                    v = ex;
                    break;
                default: v = ViewFactory.Create(key, this); break;
            }
            _views[key] = v;
            Loading.Observe(v, (load, started) => PageLoadChanged(key, load, started));
            return v;
        }

        /// <summary>Opens the File types page on one folder: "what kinds of files fill this?".</summary>
        public void ShowFileTypesIn(int node)
        {
            (GetView("types") as IFolderTarget)?.SetFolder(node);
            ShowView("types");
        }

        /// <summary>Opens the Largest files page on one folder: the quick way to "what is big in here?".</summary>
        public void ShowLargestFilesIn(int node)
        {
            ShowView("files");
            (GetView("files") as IFolderTarget)?.SetFolder(node);
        }

        public void ShowDuplicatesFor(int node)
        {
            ShowView("dupes");
            (GetView("dupes") as IFolderTarget)?.SetFolder(node);
        }
    }
}
