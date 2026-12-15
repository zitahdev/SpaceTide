using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// The same picker opens a scan, sets the scope of a tool or adds items directly to a work list.
    /// The caller owns the selection. Closing the dialog discards all drafts.
    /// </summary>
    enum LocationUse { Scan, Compare, Browse, Filter, Drives, Add, Recover, Organize, FindFiles, Delete, Copy }

    sealed partial class ScanSetDialog
    {
        readonly Window _w;
        readonly LocationUse _use;
        readonly Func<string, bool> _canOpen;
        readonly List<string> _chosen = new List<string>();
        readonly HashSet<string> _invalidSaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _included = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<string> _selection;
        string _target, _invalidPath;
        bool _changingDraft;
        readonly List<VolumeInfo> _drives;
        readonly UniformGrid _driveRow;
        readonly StackPanel _custom;
        readonly Border _modes;
        readonly RadioButton _individual, _pc;
        readonly TextBlock _pcDrives;
        readonly SelectionArea _area;
        bool _initialMode = true;
        bool _checking, _closed, _readingDrives;
        string _driveError;
        readonly TextBlock _driveNote;
        readonly Button _clear;
        CancellationTokenSource _validation;
        readonly TextBlock _summary, _detail;
        readonly TextBox _typed;
        readonly TextBlock _typedNote;
        readonly Button _scan;
        string _result;
        /// <summary>The card (also what the screenshot mode draws).</summary>
        public readonly Border Card;
        readonly FrameworkElement _shell;   // the card with its shadow behind it

        /// <summary>Asks; returns what to scan (a set, or one folder), or null when cancelled.</summary>
        static readonly HashSet<Window> Opening = new HashSet<Window>();

        public static async Task<string> AskAsync(Window owner, string initial = null, LocationUse use = LocationUse.Scan, Func<string, bool> canOpen = null) =>
            (await ShowAsync(owner, initial, use, canOpen))?._result;

        internal static async Task<(string Target, List<VolumeInfo> Drives)> AskRecoveryAsync(Window owner, string initial)
        {
            var dialog = await ShowAsync(owner, initial, LocationUse.Recover, null);
            return (dialog?._result, dialog?._drives);
        }

        static async Task<ScanSetDialog> ShowAsync(Window owner, string initial, LocationUse use, Func<string, bool> canOpen)
        {
            owner ??= Application.Current.MainWindow;
            if (!owner.IsVisible || !Opening.Add(owner)) return null;
            var main = owner as MainWindow;
            var page = main?.ViewHost.Content;
            try
            {
                // Give fast drives a chance to populate the first layout. A slow device must not
                // hold up the folder field, Browse or the close button.
                var read = Task.Run(ScanSet.LocalDrives);
                if (!read.IsCompleted) await Task.WhenAny(read, Task.Delay(50));
                if (!owner.IsVisible || main?.ViewHost.Content != page) return null;
                var dialog = new ScanSetDialog(owner, initial, new List<VolumeInfo>(), use, canOpen, read: read);
                Dialogs.ShowModal(dialog._w);
                return dialog;
            }
            finally { Opening.Remove(owner); }
        }

        async Task LoadDrives(Task<List<VolumeInfo>> read)
        {
            _readingDrives = true;
            if (!read.IsCompleted) Rebuild();
            try
            {
                var drives = await read;
                if (!_closed) _drives.AddRange(drives);
            }
            catch (Exception ex)
            {
                _driveError = "Could not read the drives. " + ex.Message;
            }
            _readingDrives = false;
            if (!_closed) Rebuild();
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        internal static string Ask(Window owner, string initial, LocationUse use, List<VolumeInfo> drives,
            Func<string, bool> canOpen = null, Task<List<VolumeInfo>> read = null)
        {
            var dialog = new ScanSetDialog(owner, initial, drives, use, canOpen, read: read);
            Dialogs.ShowModal(dialog._w);
            return dialog._result;
        }

        /// <summary>Screenshots: the card as it would open, without a window.</summary>
        internal static FrameworkElement ForRender(string initial, List<VolumeInfo> drives, LocationUse use = LocationUse.Scan)
        {
            var d = new ScanSetDialog(null, initial, drives, use, initialFolder: use is LocationUse.Add or LocationUse.Delete ? initial : null);
            d._w.Content = null;   // the card goes on the page instead of in its own window
            d._shell.LayoutTransform = Transform.Identity; // the page already applies the UI scale
            return d._shell;
        }
#endif

        ScanSetDialog(Window owner, string initial, List<VolumeInfo> drives, LocationUse use = LocationUse.Scan, Func<string, bool> canOpen = null,
            string initialFolder = null, bool includeSubfolders = false, Task<List<VolumeInfo>> read = null, IEnumerable<string> listed = null,
            IList<(string Path, bool Folder)> dropped = null, FindFilesDialog.FolderUse dropRule = FindFilesDialog.FolderUse.Self)
        {
            _canOpen = canOpen;
            _use = use;
            _drives = drives;
            foreach (string path in ScanSet.Parts(initial))
            {
                try { _chosen.Add(Core.Scanning.ScanEngine.NormalizePath(path)); }
                catch
                {
                    // Keep a bad saved path removable, but never pass it to a cached scan.
                    _invalidSaved.Add(path);
                    _chosen.Add(path);
                }
            }
            owner = owner ?? Application.Current?.MainWindow;
            var (title, help) = use switch
            {
                LocationUse.Scan => (Words.Get("Choose what to scan"), "Choose the drives and folders to include in one scan."),
                LocationUse.Compare => (Words.Get("Choose locations for Duplicates"), "Compare files across the selected drives and folders. Overlapping folders count once."),
                LocationUse.Browse => (Words.Get("Choose locations"), "Open existing results or scan a new location for this view."),
                LocationUse.Drives => (Words.Get("Show drives"), "Select a volume to see the physical drive it belongs to."),
                LocationUse.Filter => (Words.Get("Choose locations"), "Show items from the selected drives and folders."),
                LocationUse.FindFiles => (Words.Get("Choose search locations"), "Select drives or folders to search. You’ll choose which results to add."),
                LocationUse.Organize => (Words.Get("Choose source locations"), "Choose the folders or drives whose files you want to move or sort."),
                LocationUse.Recover => (Words.Get("Choose locations for Recover"), "Choose local folders to match original paths, or a whole drive to include free space."),
                LocationUse.Delete => (Words.Get("Add items to Delete"), null),
                LocationUse.Copy => (Words.Get("Add items to Copy / Move"), null),
                _ => (Words.Get("Add items to Rename"), null),
            };
            _w = Dialogs.NewWindow(owner, title);

            double width = SystemParameters.WorkArea.Width, height = SystemParameters.WorkArea.Height;
            if (owner != null && owner.IsVisible)
            {
                width = Math.Min(width, owner.ActualWidth);
                height = Math.Min(height, owner.ActualHeight);
            }
            var panel = new DockPanel
            {
                Width = Math.Min(IsAdding && dropped == null ? 1100 : 600, Math.Max(240, (width - 36) / MainWindow.UiScale - 50)),
                MaxHeight = Math.Max(220, (height - 36) / MainWindow.UiScale - 42),
            };
            var heading = new StackPanel();
            DockPanel.SetDock(heading, Dock.Top);
            panel.Children.Add(heading);
            var header = Dialogs.Header(title, () => _w.Close());
            header.Margin = new Thickness(0);
            heading.Children.Add(header);
            Card = new LayoutBorder(14)
            {
                Background = V.Res("CardBg"),
                BorderBrush = V.Res("BorderBrush"),
                BorderThickness = new Thickness(1),
                Padding = V.Space(24, 20, 24, 20),
                Margin = new Thickness(18),
                LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
                Child = panel,
            };
            _shell = Dialogs.Shadowed(Card);
            _w.Content = _shell;
            _w.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == Card) Dialogs.MoveCard(_w, e); };
            _w.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) _w.Close();
                else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control &&
                         _typed?.IsVisible == true && _typed.IsEnabled && !_typed.IsKeyboardFocused)
                {
                    e.Handled = true;
                    _typed.Focus();
                    _typed.Paste();
                }
            };
            _w.Closed += (s, e) => { _closed = true; _validation?.Cancel(); };

            if (IsAdding)
            {
                BuildAddPicker(panel, initialFolder, includeSubfolders, listed, dropped, dropRule);
                return;
            }

            var body = new StackPanel();
            _area = new SelectionArea();
            _area.Controls.Content = body;
            _custom = new StackPanel();
            _individual = new RadioButton { IsChecked = true };
            _pc = new RadioButton();
            _pcDrives = V.Text("", "Sub");
            var intro = V.Text(help, "Sub");
            intro.TextWrapping = TextWrapping.Wrap;
            intro.TextTrimming = TextTrimming.None;
            intro.Margin = V.Space(top: 4);
            heading.Children.Add(intro);
            heading.Children.Add(Loading.BarFor(_w));
            var modes = new UniformGrid { Columns = 2 };
            _modes = ModeBar(modes);
            body.Children.Add(_modes);
            foreach (var mode in new[] { _individual, _pc })
            {
                mode.Style = V.StyleOf("Segment");
                mode.Content = mode == _pc ? Words.Get("This PC") : use == LocationUse.Drives ? Words.Get("Selected drives") : Words.Get("Drives and folders");
                mode.GroupName = "LocationScope";
                mode.Checked += (s, e) => { _initialMode = false; ShowSelection(); };
                modes.Children.Add(mode);
            }
            _pc.ToolTip = Words.Get("Include every ready local drive");
            _pcDrives.Margin = V.Space(top: 14, bottom: 4);
            _pcDrives.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(_pcDrives);
            body.Children.Add(_custom);

            _custom.Children.Add(Section("Drives"));
            _driveNote = V.Text("", "Caption");
            _driveNote.TextWrapping = TextWrapping.Wrap;
            _custom.Children.Add(_driveNote);
            _driveRow = new UniformGrid { Columns = 2 };
            _driveRow.Margin = new Thickness(-4, 0, -4, -6);
            _custom.Children.Add(_driveRow);
            if (use != LocationUse.Drives) _custom.Children.Add(Section("Folders"));
            var typedRow = new DockPanel();
            var browse = V.Button(Words.Get("Browse…"), (s, e) => BrowsePaths(), null, "IcFolderOpen");
            browse.Margin = V.Space(left: 8);
            browse.ToolTip = Words.Get("Hold Ctrl to select multiple items.");
            DockPanel.SetDock(browse, Dock.Right);
            typedRow.Children.Add(browse);
            _typed = new TextBox
            {
                VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 34, Padding = V.Space(left: 8, right: 8),
                AcceptsReturn = true, MaxLines = 3, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _typed.ToolTip = Words.Get("Separate paths with semicolons or new lines (Shift+Enter). Put quotes around paths containing a semicolon.");
            _typed.PreviewKeyDown += async (s, e) =>
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                await Apply();
            };
            AutomationProperties.SetName(_typed, Words.Get("Folder paths"));
            typedRow.Children.Add(new Grid { Children = { _typed, TypedHint() } });
            if (use != LocationUse.Drives) _custom.Children.Add(typedRow);
            _typedNote = V.Text("", "Caption");
            _typedNote.TextWrapping = TextWrapping.Wrap;
            _typedNote.Foreground = V.Res("Warning");
            _typedNote.Visibility = Visibility.Collapsed;
            _typedNote.Margin = V.Space(top: 8);
            AutomationProperties.SetLiveSetting(_typedNote, AutomationLiveSetting.Assertive);
            var bottom = new StackPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            panel.Children.Add(bottom);
            bottom.Children.Add(_typedNote);
            KeyboardNavigation.SetTabIndex(_area, 0);
            KeyboardNavigation.SetTabNavigation(_area, KeyboardNavigationMode.Local);
            KeyboardNavigation.SetTabIndex(bottom, 1);
            KeyboardNavigation.SetTabNavigation(bottom, KeyboardNavigationMode.Local);
            panel.Children.Add(_area);

            var footer = new DockPanel();
            _scan = new Button { MinWidth = 110, MinHeight = 32, IsDefault = true, Style = V.StyleOf("Primary"), VerticalAlignment = VerticalAlignment.Center };
            _scan.Click += async (s, e) => await Apply();
            DockPanel.SetDock(_scan, Dock.Right);
            footer.Children.Add(_scan);
            _clear = V.Button(Words.Get("Clear"), (s, e) => ClearSelection(), "LinkButton");
            _clear.VerticalAlignment = VerticalAlignment.Center;
            _clear.Margin = V.Space(left: 12);
            _clear.ToolTip = Words.Get("Clear the current selection");
            AutomationProperties.SetName(_clear, Words.Get("Clear selection"));
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(right: 12) };
            var selection = new DockPanel();
            _summary = V.Text("", size: 13, weight: FontWeights.SemiBold);
            _summary.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
            selection.HorizontalAlignment = HorizontalAlignment.Left;
            DockPanel.SetDock(_clear, Dock.Right);
            selection.Children.Add(_clear);
            selection.Children.Add(_summary);
            info.Children.Add(selection);
            _detail = V.Text("", "Caption");
            _detail.Margin = V.Space(top: 3);
            _detail.TextWrapping = TextWrapping.Wrap;
            info.Children.Add(_detail);
            footer.Children.Add(info);
            bottom.Children.Add(new Border { Margin = V.Space(top: 16), Padding = V.Space(top: 14),
                BorderThickness = V.Space(top: 1), BorderBrush = V.Res("BorderBrush"), Child = footer });
            _typed.TextChanged += (s, e) =>
            {
                if (_changingDraft) return;
                _initialMode = false;
                ShowSelection();
            };

            if (read == null) Rebuild();
            else _ = LoadDrives(read);
        }

        static Border ModeBar(UniformGrid choices) =>
            new Border { Style = V.StyleOf("SegmentHost"), Margin = V.Space(top: 16), Child = choices };

        static TextBlock Section(string text)
        {
            var t = V.Text(text.ToUpperInvariant(), "Label");
            t.Margin = V.Space(top: 16, bottom: 8);
            return t;
        }

        bool IsChosen(string path) => _chosen.Contains(path, StringComparer.OrdinalIgnoreCase);

        /// <summary>A grey hint in the empty path field.</summary>
        FrameworkElement TypedHint()
        {
            var hint = V.Text(Words.Get("Type or paste folder paths separated by semicolons"), "Caption");
            hint.Margin = V.Space(left: 10);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.IsHitTestVisible = false;
            _typed.TextChanged += (s, e) => hint.Visibility = _typed.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            return hint;
        }

        bool WholePc => _drives.Count > 1 && _pc.IsChecked == true;

        void SetDraftText(string text)
        {
            _changingDraft = true;
            _typed.Text = text;
            _changingDraft = false;
        }

        void ClearSelection()
        {
            _initialMode = false;
            _chosen.Clear();
            _individual.IsChecked = true;
            SetDraftText("");
            Rebuild();
            if (_use != LocationUse.Drives) _typed.Focus();
        }

        List<string> ReadSelection()
        {
            _invalidPath = null;
            _selection = WholePc ? _drives.Select(d => d.Root).ToList() : new List<string>(_chosen);
            if (!WholePc && _invalidSaved.Count > 0)
            {
                _invalidPath = _selection.Find(_invalidSaved.Contains);
                _selection.RemoveAll(_invalidSaved.Contains);
            }
            if (!WholePc && _typed.Text.Length != 0)
            {
                var seen = new HashSet<string>(_selection, StringComparer.OrdinalIgnoreCase);
                foreach (string path in ScanSet.ParsePaths(_typed.Text))
                {
                    string full;
                    try { full = Core.Scanning.ScanEngine.NormalizePath(path); }
                    catch { _invalidPath ??= path; continue; }
                    if (seen.Add(full)) _selection.Add(full);
                }
            }
            bool hadOverlap = _included.Count > 0;
            _included.Clear();
            var roots = _selection;
            if (_use != LocationUse.Organize && _selection.Count > 1)
            {
                roots = new List<string>(_selection);
                ScanSet.SortRoots(roots, _included);
            }
            if (_folders != null && (hadOverlap || _included.Count > 0))
                foreach (var folder in _folders) folder.RefreshIncludedIn();
            _target = string.Join("|", roots);
            return roots;
        }

        void ShowError(string message)
        {
            _typedNote.Text = message;
            _typedNote.ToolTip = message;
            _typedNote.MaxHeight = 54;
            _typedNote.Visibility = Visibility.Visible;
        }

        async Task Apply()
        {
            if (_checking || !_scan.IsEnabled) return;
            var paths = _selection;
            string target = _target;
            if (_invalidPath != null)
            {
                ShowError("Couldn't open " + _invalidPath + ". Check the path and try again.");
                return;
            }
            _checking = true;
            _area.IsEnabled = _clear.IsEnabled = _scan.IsEnabled = false;
            using var validation = _validation = new CancellationTokenSource();
            using var loading = Loading.Begin(_w, Words.Get("Checking selected locations"), delayBar: _use == LocationUse.Browse);
            try
            {
                // Validate the actual selection, including paths restored from a previous scan.
                // Browse can still open an indexed location on a drive that has since disconnected.
                if (_canOpen?.Invoke(target) != true)
                {
                    string missing = await Task.Run(() =>
                    {
                        var errors = new List<string>();
                        foreach (string path in paths)
                        {
                            if (validation.IsCancellationRequested) break;
                            if (!SafeExists(path)) errors.Add(path);
                        }
                        return string.Join(", ", errors);
                    });
                    if (_closed) return;
                    if (missing.Length != 0)
                    {
                        ShowError("Couldn't open " + missing + ". Check the path or remove it from your selection.");
                        return;
                    }
                }
                _result = target;
                _w.Close();
            }
            finally
            {
                _checking = false;
                _validation = null;
                _area.IsEnabled = _clear.IsEnabled = _scan.IsEnabled = true;
            }
        }

        void Rebuild()
        {
            if (_drives.Count > 0) Controls.LocationButton.NoteLocalDrives(_drives);
            if (_use == LocationUse.Drives && !_readingDrives)
                _chosen.RemoveAll(p => !_drives.Any(d => string.Equals(d.Root, p, StringComparison.OrdinalIgnoreCase)));
            if (_initialMode && _drives.Count > 0)
            {
                _initialMode = false;
                if (_drives.Count > 1 && _chosen.Count == _drives.Count && _drives.All(d => IsChosen(d.Root)))
                {
                    _pc.IsChecked = true;
                    _chosen.Clear();
                }
            }
            _modes.Visibility = _drives.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _driveNote.Visibility = _drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _driveNote.Text = _readingDrives ? Words.Get("Looking for local drives…") : _driveError ?? "No local drives are ready.";
            _pcDrives.Text = "All local drives (" + string.Join(", ", _drives.Select(d => d.Letter + ":")) + ")";
            _driveRow.Children.Clear();
            _driveRow.Columns = _drives.Count == 1 ? 1 : _drives.Count == 3 || _drives.Count > 4 ? 3 : 2;
            foreach (var d in _drives)
            {
                var title = d.Letter + ":  " + d.DisplayLabel;
                var lines = new StackPanel();
                lines.Children.Add(V.Text(title, weight: FontWeights.SemiBold));
                string fs = string.IsNullOrEmpty(d.FileSystemName) ? "" : d.FileSystemName + " · ";
                string space = Format.Bytes(d.FreeBytes) + " free";
                lines.Children.Add(V.Text(fs + space, "Caption"));
                var choice = new CheckBox
                {
                    Style = V.StyleOf("LocationDrive"), Content = lines, IsChecked = IsChosen(d.Root),
                    ToolTip = title + "\n" + fs + Format.Bytes(d.UsedBytes) + " used of " + Format.Bytes(d.TotalBytes) + "\n" + space,
                };
                AutomationProperties.SetName(choice, title);
                AutomationProperties.SetHelpText(choice, (string)choice.ToolTip);
                choice.Click += (s, e) =>
                {
                    if (choice.IsChecked == true) _chosen.Add(d.Root);
                    else _chosen.RemoveAll(p => string.Equals(p, d.Root, StringComparison.OrdinalIgnoreCase));
                    ShowSelection();
                };
                _driveRow.Children.Add(choice);
            }
            RefreshFolders();
        }

        void ShowSelection()
        {
            bool pc = WholePc;
            _custom.Visibility = pc ? Visibility.Collapsed : Visibility.Visible;
            _pcDrives.Visibility = pc ? Visibility.Visible : Visibility.Collapsed;
            if (_folderList != null) _folderList.Visibility = !pc && _folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _typedNote.Visibility = Visibility.Collapsed;
            var parts = ReadSelection();
            int n = parts.Count;
            bool hasSelection = n > 0 || _invalidPath != null;
            _clear.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            _scan.IsEnabled = hasSelection && !_checking && (_use is not (LocationUse.Recover or LocationUse.Drives) || _drives.Count > 0);
            _scan.Content = _use switch
            {
                LocationUse.Scan => pc ? Words.Get("Scan This PC") : Words.Get("Start scan"),
                LocationUse.Browse => n > 0 && _canOpen?.Invoke(_target) == false ? Words.Get("Scan and open") : Words.Get("Open locations"),
                LocationUse.Drives or LocationUse.Filter => Words.Get("Apply filter"),
                _ => Words.Get("Use locations"),
            };
            _summary.Text = _invalidPath != null ? Words.Get("Check the path") : n == 0 ? Words.Get("No locations selected")
                : pc ? $"This PC ({n} drives)" : SelectionCount(_selection);
            _summary.ToolTip = _invalidPath ?? (n > 0 ? string.Join(", ", _selection) : null);
            _detail.Text = _included.Count == 1 ? Words.Get("Another location already includes one folder.")
                : _included.Count > 1 ? $"{_included.Count:N0} folders are already included elsewhere."
                : _use == LocationUse.Scan && n > 1 ? Words.Get("Changes shows history for the group and each location.")
                : _use == LocationUse.Compare && n > 1 ? Words.Get("Hard links work within a single volume.") : "";
            // Keep the same line height when the second drive adds the hard-link note.
            bool blank = _detail.Text.Length == 0;
            if (blank && _use == LocationUse.Compare) _detail.Text = " ";
            _detail.Visibility = !blank ? Visibility.Visible : _use == LocationUse.Compare ? Visibility.Hidden : Visibility.Collapsed;
        }

        static string SelectionCount(List<string> parts)
        {
            int drives = parts.Count(ScanSet.IsDriveRoot);
            int folders = parts.Count - drives;
            string driveCount = drives == 1 ? "1 drive" : Format.Count(drives) + " drives";
            string folderCount = folders == 1 ? "1 folder" : Format.Count(folders) + " folders";
            return (drives == 0 ? folderCount : folders == 0 ? driveCount : driveCount + " and " + folderCount) + " selected";
        }

        bool SafeExists(string path)
        {
            try { return System.IO.Directory.Exists(path); } catch { return false; }
        }
    }
}
