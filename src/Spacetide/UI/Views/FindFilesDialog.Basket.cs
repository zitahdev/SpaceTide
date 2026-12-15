using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Rename;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    // The items to add: what was ticked, typed, pasted or dropped, shown before anything is added. Delete takes a
    // folder with everything inside it. Rename renames each item on its own, so a rule says what a folder
    // stands for: its own name, the files inside, the folders inside, or any of these together. One rule holds
    // for every folder, and any folder can be given its own.
    internal sealed partial class FindFilesDialog
    {
        [Flags]
        internal enum FolderUse { None = 0, Self = 1, Files = 2, Folders = 4, Deep = 8 }

        /// <summary>What Add hands to Rename or Delete.</summary>
        internal sealed class AddResult
        {
            /// <summary>Items of a scan, in the order they were added, each once.</summary>
            internal readonly List<(FileTree Tree, int Version, List<int> Nodes)> Scanned = new List<(FileTree, int, List<int>)>();
            /// <summary>Paths no scan in use holds: files, and folders added as themselves.</summary>
            internal string[] Items = new string[0];
            /// <summary>Delete: which of <see cref="Items"/> are folders.</summary>
            internal string[] Folders = new string[0];
            /// <summary>Rename: what each folder outside a scan gives from inside it, as the disk gave it when it was
            /// counted - every file, and the entries that join one by one, named by their place in the read. Rename
            /// adds from these: no path is put together for a row, and those folders are not read again.</summary>
            internal List<FolderPicks> Parts = new List<FolderPicks>();
            /// <summary>Rename: every folder read for the count. What <see cref="Items"/> names inside them is
            /// checked against these.</summary>
            internal List<FolderRead> Known = new List<FolderRead>();
            /// <summary>How many entries <see cref="Known"/> holds.</summary>
            internal long Held;
            /// <summary>Rename: a folder's contents were asked for, and whether at every depth.</summary>
            internal bool UsesContents, Deep;

            /// <summary>Lets go of what was read from the disk, once the list holds it.</summary>
            internal void Release()
            {
                bool large = Held >= LargeRead;
                Parts = new List<FolderPicks>();
                Known = new List<FolderRead>();
                Items = new string[0];
                Held = 0;
                if (large) GiveBack();
            }
        }

        /// <summary>Rename: a typed, pasted or dropped folder that a scan the app holds knows to have this many
        /// entries below it, or this many folders, is counted from that scan while the items to add are put together,
        /// and listed from the disk once Add is chosen. A smaller one is listed at once: that takes a moment, and the
        /// count is then what is there now, however old the scan.</summary>
        internal const int ScanCountEntries = 20_000, ScanCountFolders = 256;

        /// <summary>A read this large is given back to Windows as soon as it is let go: a folder of a million
        /// files takes well over 100 MB while it is counted and added, and none of it afterwards.</summary>
        internal const int LargeRead = 100_000;

        internal static Task GiveBack() => Task.Run(() =>
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        });

        // What a folder outside a scan holds, as the disk gave it: the folder first, then (Deep) every folder
        // below it, in the order their files join the list.
        sealed class DiskFolder
        {
            internal List<FolderRead> Reads;
            internal bool Deep;
            internal long Entries;
        }

        sealed class Entry : INotifyPropertyChanged
        {
            internal readonly Pick Scan;       // its Tree is null for a path no scan in use holds
            internal readonly string Blocked;  // why the item itself can't be renamed or deleted
            internal readonly bool Listed;
            internal readonly int[] Nodes;     // every match of a search, taken as one item; null for a single item
            internal readonly string Where;
            internal readonly bool HasFolders; // some of those matches are folders
            readonly BitArray _has;
            internal readonly object Gate = new object();
            internal DiskFolder Disk;          // a folder listed from the disk, once its contents were asked for
            internal bool Borrowed;            // found in a scan the app holds for another location, not picked from the list
            internal FolderUse? Own { get; private set; }   // Rename: what this folder adds, when not what the others add
            /// <summary>Rename: a folder, which can be given a choice of its own.</summary>
            public bool CanChoose { get; }
            public bool HasChoice => Own != null;
            public string Path { get; }
            public bool IsFolder { get; }
            public string Name { get; }
            public string Label { get; }
            // Measure the two parts on one line, giving the leaf priority when the path is long.
            int Split => Nodes == null ? Label.LastIndexOf('\\') : -1;
            public string Location => Split > 0 ? Label.Substring(0, Split) : "";
            public string Leaf => Split > 0 ? Label.Substring(Split) : Label;
            public ItemSymbol Icon { get; }
            public string ProtectionReason { get; }
            public string Detail { get; private set; }
            public bool Warn { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;

            internal Entry(FindFilesDialog owner, string path, bool folder, Pick scan, string blocked)
            {
                Path = path;
                IsFolder = folder;
                Scan = scan;
                Blocked = blocked;
                Listed = owner._already.Contains(path);
                Name = ScanSet.ShortName(path);
                Label = path;
                Icon = scan.Tree != null ? ItemSymbol.For(scan.Tree, scan.Node, path) : ItemSymbol.ForPath(path, folder);
                ProtectionReason = Reason(owner._rename, ScanSet.IsDriveRoot(path), blocked);
                CanChoose = owner._rename && folder;
            }

            /// <summary>Every match of a search as one item to add: no row and no object is made for each of them.</summary>
            internal Entry(FileTree tree, int version, int[] nodes, bool folders, string key, string name, string where)
            {
                Scan = new Pick(tree, tree.Root, version);
                Nodes = nodes;
                HasFolders = folders;
                _has = new BitArray(tree.Count);
                foreach (int node in nodes) _has[node] = true;
                Path = key;   // not a path: no file or folder can have this name
                Name = name;
                Where = where;
                Label = name + " (" + where + ")";
                Icon = ItemSymbol.Results;
            }

            /// <summary>Whether this entry of the scan is one of the matches.</summary>
            internal bool Holds(int node) => _has != null && node < _has.Length && _has[node];

            /// <summary>Gives the folder a choice of its own, or (null) the one the others have.</summary>
            internal void Choose(FolderUse? own)
            {
                if (own == Own) return;
                Own = own;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
            }

            internal void Describe(string detail, bool warn)
            {
                if (detail == Detail && warn == Warn) return;
                Detail = detail;
                Warn = warn;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
            }
        }

        sealed class Tally
        {
            internal readonly AddResult Result = new AddResult();
            internal readonly Dictionary<Entry, (string Detail, bool Warn)> Details = new Dictionary<Entry, (string, bool)>();
            internal int Known;   // items counted
            internal bool FromScan;   // Rename: a large folder was counted from its scan, and is read once Add is chosen
        }

        sealed class TreeSet
        {
            internal List<int> Nodes;
            internal BitArray Taken, Listed;
            internal HashSet<int> Skip;
        }

        static Style _basketStyle;
        static Style BasketStyle => _basketStyle ??=
            (Style)Application.LoadComponent(new Uri("/SpaceTide;component/UI/Views/AddBasket.xaml", UriKind.Relative));

        readonly ObservableCollection<Entry> _entries = new ObservableCollection<Entry>();
        readonly Dictionary<string, Entry> _byPath = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, Entry> _byNode = new Dictionary<int, Entry>();   // the folders among them, in the scan in use
        readonly List<Entry> _batches = new List<Entry>();                         // the search results among them, of the scan in use
        readonly HashSet<string> _excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<FileTree, (int Version, BitArray Nodes)> _listedNodes = new Dictionary<FileTree, (int, BitArray)>();
        readonly CancellationTokenSource _checking = new CancellationTokenSource();
        readonly TextBlock _basketTitle = V.Text(Words.Get("Items to add"), weight: FontWeights.SemiBold);
        readonly TextBlock _dropHint = V.Text("", "Sub");
        readonly TextBlock _problem = V.Text("", "Caption");
        readonly TextBlock _summary = V.Text("", "Caption");
        readonly TextBlock _ruleNote = V.Text("", "Caption");
        readonly TextBlock _ruleHeading = V.Text(Words.Get("From each folder, add"), weight: FontWeights.SemiBold);
        readonly TextBox _paths = new TextBox { AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 34,
            MaxLines = 3, Padding = V.Space(8, 0, 8, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ToolTip = Words.Get("Separate paths with semicolons or new lines (Shift+Enter). Put quotes around paths containing a semicolon.") };
        readonly StackPanel _ruleBox = new StackPanel { Margin = V.Space(top: 10), Visibility = Visibility.Collapsed };
        Button _clear, _takePaths, _add;
        CheckBox _deepBox, _firstRule;
        FolderUse _rule = FolderUse.Self;
        Tally _tally = new Tally();
        CancellationTokenSource _counting;
        int _folderEntries;
        bool _busy;

        internal AddResult Result { get; private set; }

        /// <summary>What is added from each folder, as it was last chosen here.</summary>
        internal FolderUse Rule => _rule;

#if TESTS
        /// <summary>What Add would take from the scan in use, or took.</summary>
        internal int[] Selected => (Result ?? _tally.Result).Scanned.Where(part => ReferenceEquals(part.Tree, _tree)).SelectMany(part => part.Nodes).ToArray();
        /// <summary>Entries read from the disk and still held for the items to add.</summary>
        internal long HeldFromDisk => _entries.Sum(entry => entry.Disk?.Entries ?? 0);
#endif

        FrameworkElement BuildBasket(FolderUse rule)
        {
            _rule = rule;
            var top = new DockPanel { MinHeight = 28, Margin = V.Space(bottom: 8) };
            _clear = V.Button(Words.Get("Clear"), (s, e) => ClearBasket(), "LinkButton");
            _clear.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_clear, Dock.Right);
            top.Children.Add(_clear);
            _basketTitle.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetLiveSetting(_basketTitle, AutomationLiveSetting.Polite);
            top.Children.Add(_basketTitle);
            DockPanel.SetDock(top, Dock.Top);

            var typed = new DockPanel { Margin = V.Space(bottom: 8) };
            _takePaths = V.Button(Words.Get("Add"), (s, e) => TakeTyped());
            _takePaths.Margin = V.Space(left: 6);
            _takePaths.ToolTip = Words.Get("Put the typed paths among the items to add.");
            AutomationProperties.SetName(_takePaths, Words.Get("Add typed paths"));
            DockPanel.SetDock(_takePaths, Dock.Right);
            typed.Children.Add(_takePaths);
            AutomationProperties.SetName(_paths, Words.Get("File and folder paths"));
            var placeholder = V.Text(Words.Get("Type or paste paths"), "Caption");
            placeholder.Margin = V.Space(10, 0, 2, 0);
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            placeholder.IsHitTestVisible = false;
            _paths.TextChanged += (s, e) =>
            {
                placeholder.Visibility = _paths.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Problem(null);
                UpdateAdd();
            };
            _paths.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !_takePaths.IsEnabled) return;
                e.Handled = true;
                TakeTyped();
            };
            typed.Children.Add(new Grid { Children = { _paths, placeholder } });
            DockPanel.SetDock(typed, Dock.Top);

            _problem.Visibility = Visibility.Collapsed;
            _problem.Margin = V.Space(bottom: 8);
            _problem.TextWrapping = TextWrapping.Wrap;
            _problem.TextTrimming = TextTrimming.None;
            _problem.MaxHeight = 54;
            _problem.Foreground = V.Res("Warning");
            AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
            DockPanel.SetDock(_problem, Dock.Top);

            _ruleNote.TextWrapping = TextWrapping.Wrap;
            _ruleNote.TextTrimming = TextTrimming.None;
            if (_rename)
            {
                _ruleHeading.Margin = V.Space(bottom: 6);
                _ruleBox.Children.Add(_ruleHeading);
                var choices = new UniformGrid { Columns = 2, Margin = V.Space(bottom: 6) };
                foreach (var (label, flag, tip) in Choices)
                {
                    var box = RuleBox(label, flag, tip);
                    if (flag == FolderUse.Self) _firstRule = box;
                    if (flag == FolderUse.Deep) _deepBox = box;
                    choices.Children.Add(box);
                }
                _ruleBox.Children.Add(choices);
                _ruleNote.Text = RuleNote;
            }
            else _ruleNote.Text = Words.Get("A folder is added with everything inside it.");
            _ruleBox.Children.Add(_ruleNote);

            var chosen = new ItemsControl { Style = BasketStyle, ItemsSource = _entries };
            chosen.ContextMenu = new ContextMenu();
            chosen.ContextMenuOpening += (s, e) =>
            {
                if (_busy || !(e.OriginalSource is FrameworkElement { DataContext: Entry entry }) || entry.Nodes != null)
                { e.Handled = true; return; }
                var menu = new ContextMenu();
                PathCopy.AddIgnore(menu, () => new[] { entry.Path }, ExclusionsChanged);
                chosen.ContextMenu = menu;
            };
            chosen.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if (!(e.OriginalSource is Button { DataContext: Entry entry } pressed)) return;
                if (Equals(pressed.Tag, "choose"))
                {
                    ChooseFor(entry, pressed);
                    return;
                }
                Remove(entry.Path);
                Problem(null);
                BasketChanged();
            }));
            _dropHint.TextWrapping = TextWrapping.Wrap;
            _dropHint.TextTrimming = TextTrimming.None;
            _dropHint.TextAlignment = TextAlignment.Center;
            _dropHint.HorizontalAlignment = HorizontalAlignment.Center;
            _dropHint.VerticalAlignment = VerticalAlignment.Center;
            _dropHint.Margin = V.Space(16, 0, 16, 0);
            _dropHint.IsHitTestVisible = false;
            var tray = new Grid { Children = { chosen, _dropHint } };
            if (_compact)
            {
                // Dropped on the page: the question comes first, then what it applies to.
                _dropHint.Text = Words.Get("Drop files and folders here.");
                _ruleBox.Margin = V.Space(bottom: 14);
                tray.MinHeight = 76;
                DockPanel.SetDock(_ruleBox, Dock.Top);
                return new DockPanel { Children = { _ruleBox, top, _problem, tray } };
            }
            _dropHint.Text = "Tick items in the list, or drop files and folders here.\n\n" +
                (_rename ? "Nothing changes until you rename in the preview." : _copy ? "Nothing is copied or moved until you start it." :
                    "Nothing is deleted until you confirm in Delete.");
            DockPanel.SetDock(_ruleBox, Dock.Bottom);
            return new DockPanel { Children = { top, typed, _problem, _ruleBox, tray } };
        }

        const string RuleNote = "Renaming a folder changes only the folder’s own name. To rename what is in it, tick Files inside or Folders inside.";

        static readonly (string Label, FolderUse Flag, string Tip)[] Choices =
        {
            ("The folder itself", FolderUse.Self, "Rename the folder. What is inside keeps its names."),
            ("Files inside", FolderUse.Files, "Rename the files directly in the folder."),
            ("Folders inside", FolderUse.Folders, "Rename the folders directly in the folder."),
            ("Include subfolders", FolderUse.Deep, "Also take what is inside at every depth."),
        };

        // One folder's own choice, on its row: the same four answers, for that folder alone.
        Button _dismissedChoice;

        void ChooseFor(Entry entry, Button at)
        {
            if (at.ContextMenu?.IsOpen == true)
            {
                at.ContextMenu.IsOpen = false;
                return;
            }
            if (_dismissedChoice == at) return;
            var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom };
            AutomationProperties.SetName(menu, "What to add from " + entry.Name);
            var boxes = new List<MenuItem>();
            var same = new MenuItem { Header = Words.Get("Same as the other folders"), IsEnabled = entry.HasChoice,
                ToolTip = Words.Get("Follow the choice below the items to add.") };
            foreach (var (label, flag, tip) in Choices)
            {
                var box = new MenuItem { Header = label, IsCheckable = true, IsChecked = (entry.Own ?? _rule).HasFlag(flag), StaysOpenOnClick = true, ToolTip = tip };
                box.Click += (s, e) =>
                {
                    var use = entry.Own ?? _rule;
                    entry.Choose(box.IsChecked ? use | flag : use & ~flag);
                    same.IsEnabled = true;
                    boxes[3].IsEnabled = ((entry.Own ?? _rule) & (FolderUse.Files | FolderUse.Folders)) != 0;
                    BasketChanged();
                };
                boxes.Add(box);
                menu.Items.Add(box);
            }
            boxes[3].IsEnabled = ((entry.Own ?? _rule) & (FolderUse.Files | FolderUse.Folders)) != 0;
            menu.Items.Add(new Separator());
            same.Click += (s, e) =>
            {
                entry.Choose(null);
                BasketChanged();
            };
            menu.Items.Add(same);
            // WPF closes the menu before it sends the same press to the button: that press must not open it again.
            menu.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent, new MouseButtonEventHandler((s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left || !new Rect(at.RenderSize).Contains(e.GetPosition(at))) return;
                _dismissedChoice = at;
                _window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_dismissedChoice == at) _dismissedChoice = null;
                }), DispatcherPriority.Background);
            }), true);
            menu.Closed += (s, e) => at.ContextMenu = null;
            at.ContextMenu = menu;
            ButtonMenu.Open(menu);
        }

        CheckBox RuleBox(string label, FolderUse flag, string tip)
        {
            var box = new CheckBox { Content = label, IsChecked = _rule.HasFlag(flag), ToolTip = tip, Margin = V.Space(bottom: 4) };
            box.Click += (s, e) =>
            {
                _rule = box.IsChecked == true ? _rule | flag : _rule & ~flag;
                BasketChanged();
            };
            return box;
        }

        FrameworkElement BuildFooter()
        {
            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition());
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (!_compact)
            {
                // What the list is read from, and the way to read it again, stay out of the way below it.
                _scanTime.Visibility = Visibility.Collapsed;
                _scanTime.VerticalAlignment = VerticalAlignment.Center;
                _scanTime.SetBinding(ToolTipService.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _scanTime });
                _notice.Visibility = Visibility.Collapsed;
                _notice.VerticalAlignment = VerticalAlignment.Center;
                _notice.Margin = V.Space(right: 10);
                _notice.SetBinding(ToolTipService.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _notice });
                _scan.VerticalAlignment = VerticalAlignment.Center;
                _scan.Margin = V.Space(left: 10);
                DockPanel.SetDock(_scan, Dock.Right);
                DockPanel.SetDock(_notice, Dock.Left);
                footer.Children.Add(new DockPanel { MaxWidth = 560, Margin = V.Space(right: 16), Children = { _scan, _notice, _scanTime } });
            }
            _summary.VerticalAlignment = VerticalAlignment.Center;
            _summary.HorizontalAlignment = _compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _summary.Margin = V.Space(right: 12);
            _summary.SetBinding(ToolTipService.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _summary });
            AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
            Grid.SetColumn(_summary, 1);
            footer.Children.Add(_summary);
            _add = V.Button(Words.Get("Add items"), (s, e) => Accept(), "Primary");
            _add.IsEnabled = false;
            _add.IsDefault = _compact;   // in the picker, Enter belongs to the search and the path box
            _add.MinWidth = 150;
            _add.MinHeight = 32;
            Grid.SetColumn(_add, 2);
            footer.Children.Add(_add);
            return new Border { Margin = V.Space(top: 12), Padding = V.Space(top: 12), BorderThickness = V.Space(top: 1),
                BorderBrush = V.Res("BorderBrush"), Child = footer };
        }

        // ------------------------------------------------------------------ what is in it

        Entry EntryFor(string path, bool folder)
        {
            foreach (var tree in HeldScans(folder))
            {
                int node = tree.FindByPath(path);
                if (node < 0 || !tree.IsAlive(node) || tree.IsDir(node) != folder) continue;
                var row = NewRow(new Pick(tree, node, tree.Version));
                return new Entry(this, row.Path, folder, row.Item, row.Restriction) { Borrowed = !ReferenceEquals(tree, _tree) };
            }
            return new Entry(this, path, folder, default, DiskRestriction(path, folder));
        }

        // The scans an item may be found in: the one in use, then - for a folder added to Rename - those the app
        // holds for other locations, newest first: Explore's, and what a tool scanned. So a folder that is typed,
        // pasted or dropped is known without the disk being read: whether it may be renamed, and how much a large
        // one holds. Nobody picked it from a dated list, so what joins Rename from inside it is always what the
        // disk holds when it is added (Count). Delete reviews a path no scan in use holds on the disk itself, and
        // a file is always checked there. A scan still being made is left alone.
        IEnumerable<FileTree> HeldScans(bool folder)
        {
            if (_tree != null) yield return _tree;
            if (!_rename || !folder) yield break;
            var state = AppState.I;
            var others = new List<FileTree>();
            if (state.Tree != null) others.Add(state.Tree);
            foreach (var tree in state.Trees.Values)
                if (!others.Contains(tree)) others.Add(tree);
            others.Sort((a, b) => b.ScannedAt.CompareTo(a.ScannedAt));
            foreach (var tree in others)
                if (!ReferenceEquals(tree, _tree) && tree.LiveSession == null) yield return tree;
        }

        void Add(Row row) => Put(new Entry(this, row.Path, row.IsFolder, row.Item, row.Restriction));

        void ExclusionsChanged()
        {
            var rules = IgnoredPaths.Current;
            // Filtered scans preserve node numbers. Keep unrelated matches and recalculate
            // folder restrictions, including folders that now contain an ignored item.
            var previous = _tree;
            _tree = rules.Apply(previous);
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                if (rules.Hides(entry.Path)) { Remove(entry.Path); continue; }
                Entry fresh;
                if (entry.Nodes != null)
                {
                    var tree = entry.Scan.Tree == previous ? _tree : rules.Apply(entry.Scan.Tree);
                    if (tree == entry.Scan.Tree) continue;
                    var nodes = entry.Nodes.Where(tree.IsAlive).ToArray();
                    if (nodes.Length == 0) { Remove(entry.Path); continue; }
                    fresh = new Entry(tree, tree.Version, nodes, nodes.Any(tree.IsDir), entry.Path,
                        Counted(nodes.Length, "matching item", "matching items"), entry.Where);
                }
                else
                {
                    fresh = EntryFor(entry.Path, entry.IsFolder);
                    fresh.Choose(entry.Own);
                }
                _entries[i] = _byPath[entry.Path] = fresh;
            }
            BasketChanged();
            if (!_compact) Load(Source);
        }

        void Put(Entry entry)
        {
            if (IgnoredPaths.Current.Hides(entry.Path)) { Problem(IgnoredPaths.Reason); return; }
            Remove(entry.Path);
            _byPath[entry.Path] = entry;
            _entries.Add(entry);
        }

        void Remove(string path)
        {
            if (!_byPath.TryGetValue(path, out var entry)) return;
            _byPath.Remove(path);
            _entries.Remove(entry);
        }

        void ClearBasket()
        {
            _entries.Clear();
            _byPath.Clear();
            _excluded.Clear();
            _paths.Clear();
            Problem(null);
            BasketChanged();
        }

        // After a scan is read or read again, each item is found in it by its path. One the scan does not hold
        // stays as a path, and is checked on the disk when it is added.
        // outdated: the scan this one replaces, when the location was read again.
        void Rebind(FileTree outdated)
        {
            bool dropped = false;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                if (entry.Nodes != null)
                {
                    // Search results name entries of one scan, so they go when that scan is replaced.
                    if (entry.Scan.Current && !ReferenceEquals(entry.Scan.Tree, outdated)) continue;
                    _byPath.Remove(entry.Path);
                    _entries.RemoveAt(i);
                    dropped = true;
                    continue;
                }
                if (entry.Scan.Tree != null && entry.Scan.Current && !ReferenceEquals(entry.Scan.Tree, _tree) &&
                    !ReferenceEquals(entry.Scan.Tree, outdated) && _tree.FindByPath(entry.Path) < 0) continue;
                var fresh = EntryFor(entry.Path, entry.IsFolder);
                fresh.Choose(entry.Own);
                _byPath[fresh.Path] = fresh;
                _entries[i] = fresh;
            }
            if (dropped) Problem(Words.Get("The location was scanned again. Search again to add those results."));
            BasketChanged();
        }

        void BasketChanged()
        {
            _byNode.Clear();
            _batches.Clear();
            _folderEntries = 0;
            foreach (var entry in _entries)
            {
                if (entry.Nodes != null)
                {
                    if (entry.HasFolders) _folderEntries++;
                    if (ReferenceEquals(entry.Scan.Tree, _tree) && entry.Scan.Current) _batches.Add(entry);
                    continue;
                }
                if (!entry.IsFolder) continue;
                _folderEntries++;
                if (_tree == null) continue;
                int node = ReferenceEquals(entry.Scan.Tree, _tree) && entry.Scan.Current ? entry.Scan.Node : NodeAt(entry.Path);
                if (node >= 0) _byNode[node] = entry;
            }
            // An item left out of a folder is remembered only while that folder still brings it in.
            if (_excluded.Count > 0)
                _excluded.RemoveWhere(path =>
                {
                    for (string parent = ParentOf(path); parent != null; parent = ParentOf(parent))
                        if (_byPath.TryGetValue(parent, out var folder) && folder.IsFolder) return false;
                    if (_batches.Count == 0) return true;
                    // Or search results do: the item is one of them, or is below a folder that is.
                    for (int node = _tree.FindByPath(path); node >= 0; node = node == _tree.Root ? -1 : _tree.Parent[node])
                        foreach (var batch in _batches)
                            if (batch.Holds(node)) return false;
                    return true;
                });
            _clear.Visibility = _compact || _entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _dropHint.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _ruleBox.Visibility = _folderEntries > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_deepBox != null) _deepBox.IsEnabled = (_rule & (FolderUse.Files | FolderUse.Folders)) != 0;
            if (_rename)
            {
                int folders = 0, own = 0;
                foreach (var entry in _entries)
                {
                    if (!entry.CanChoose) continue;
                    folders++;
                    if (entry.HasChoice) own++;
                }
                _ruleHeading.Text = own == 0 ? Words.Get("From each folder, add") : Words.Get("From the other folders, add");
                // With one folder the boxes are its choice. With more, each can have its own.
                _ruleNote.Text = folders > 1 ? RuleNote + " To choose differently for one folder, use the arrow beside it." : RuleNote;
            }
            UpdateRows();
            Recount();
        }

        // ------------------------------------------------------------------ paths typed, pasted or dropped

        void WindowKey(object sender, KeyEventArgs e)
        {
            if (_busy || !Body.IsVisible) return;
            if (e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                e.Handled = true;
                GoUp();
                return;
            }
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
            // Copied files and folders are taken wherever the keyboard is. Text goes to the box being typed in,
            // or to the path box when none is.
            string[] paths = V.ClipboardPaths(typing: true);
            if (paths != null)
            {
                e.Handled = true;
                TakePaths(paths);
            }
            else if (!_compact && !(Keyboard.FocusedElement is TextBoxBase))
            {
                e.Handled = true;
                _paths.Focus();
                _paths.Paste();
            }
        }

        void DragItems(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = _busy ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        }

        void DropItems(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths)) return;
            e.Handled = true;
            TakePaths(paths);
        }

        void TakeTyped() => TakePaths(ScanSet.ParsePaths(_paths.Text), typed: true);

        void Problem(string text)
        {
            _problem.Text = text ?? "";
            _problem.ToolTip = text;
            _problem.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        void Busy(bool busy)
        {
            _busy = busy;
            Body.IsEnabled = !busy;
            UpdateAdd();
        }

        static (string Path, bool Folder) Inspect(string path)
        {
            try
            {
                string full = ScanEngine.NormalizePath(path);
                return (full, (File.GetAttributes(full) & FileAttributes.Directory) != 0);
            }
            catch (Exception ex) { throw new IOException("Couldn’t open " + path + ". Check the path and try again.", ex); }
        }

        async void TakePaths(IEnumerable<string> paths, bool typed = false)
        {
            if (_busy) return;
            Busy(true);
            try
            {
                var token = _checking.Token;
                using var loading = Loading.Begin(_window, Words.Get("Checking paths"), report: false, delayBar: true);
                var found = await Task.Run(() => paths.Select(path =>
                {
                    token.ThrowIfCancellationRequested();
                    return Inspect(path);
                }).ToArray(), token);
                if (_closed) return;
                if (found.Length == 0) { Problem(Words.Get("Enter a file or folder path.")); return; }
                foreach (var (path, folder) in found) Put(EntryFor(path, folder));
                if (typed) _paths.Clear();
                Problem(null);
                BasketChanged();
            }
            catch (Exception ex) { if (!_closed) Problem(ex.Message); }
            finally { Busy(false); }
        }

        // ------------------------------------------------------------------ what Add will take

        static IEnumerable<int> FolderItems(FileTree tree, int folder, int version, bool files, bool folders, bool deep, CancellationToken token)
        {
            var pending = new Stack<int>();
            if (!tree.Has(folder, NodeFlags.Junction)) pending.Push(folder);
            while (pending.Count > 0)
            {
                int root = pending.Pop();
                foreach (int node in tree.Children(root))
                {
                    token.ThrowIfCancellationRequested();
                    if (tree.Version != version) yield break;
                    if (!tree.IsAlive(node) || tree.Has(node, NodeFlags.Virtual | NodeFlags.Metadata)) continue;
                    bool isFolder = tree.IsDir(node);
                    if (isFolder ? folders : files) yield return node;
                    if (deep && isFolder && !tree.Has(node, NodeFlags.Junction)) pending.Push(node);
                }
            }
        }

        // Only folders need their paths built to be checked, and many are checked on all cores.
        HashSet<int> BlockedFolders(FileTree tree, List<int> folders, CancellationToken token)
        {
            var blocked = new bool[folders.Count];
            void Check(int i)
            {
                token.ThrowIfCancellationRequested();
                int node = folders[i];
                blocked[i] = RenameView.FolderRestriction(tree, node, tree.GetPath(node), _renameFolderRestriction) != null;
            }
            if (folders.Count < 256)
                for (int i = 0; i < folders.Count; i++) Check(i);
            else Parallel.For(0, folders.Count, new ParallelOptions { CancellationToken = token }, Check);
            HashSet<int> found = null;
            for (int i = 0; i < folders.Count; i++)
                if (blocked[i]) (found ??= new HashSet<int>()).Add(folders[i]);
            return found;
        }

        // The tool's own list, as entries of this scan: looked up once per scan, not once per item of a folder.
        BitArray ListedNodes(FileTree tree, CancellationToken token)
        {
            if (_already.Count == 0) return null;
            lock (_listedNodes)
                if (_listedNodes.TryGetValue(tree, out var known) && known.Version == tree.Version) return known.Nodes;
            int version = tree.Version;
            var nodes = new BitArray(tree.Count);
            foreach (string path in _already)
            {
                token.ThrowIfCancellationRequested();
                int node = tree.FindByPath(path);
                if (node >= 0) nodes[node] = true;
            }
            lock (_listedNodes) _listedNodes[tree] = (version, nodes);
            return nodes;
        }

        // Which entries of a scan SpaceTide will not delete. Each needs its path, so many are checked on all cores.
        static bool[] Kept(FileTree tree, int[] nodes, CancellationToken token)
        {
            var kept = new bool[nodes.Length];
            void Check(int i)
            {
                token.ThrowIfCancellationRequested();
                kept[i] = !Safety.CanDelete(tree, nodes[i], out _);
            }
            if (nodes.Length < 256)
                for (int i = 0; i < nodes.Length; i++) Check(i);
            else Parallel.For(0, nodes.Length, new ParallelOptions { CancellationToken = token }, Check);
            return kept;
        }

        // The line under search results taken whole.
        static (string Detail, bool Warn) Batch(int added, int existing, int skipped, int kept, string why)
        {
            string text = added == 0 ? Words.Get("Nothing to add") : "Adds " + Counted(added, "item", "items");
            if (existing > 0) text += $", {existing:N0} already in list";
            if (skipped > 0) text += $", {skipped:N0} skipped";
            if (kept > 0) text += $", {kept:N0} {why}";
            return (text, added == 0);
        }

        // What a folder outside a scan holds: listed from the disk once and kept while the folder waits among
        // the items to add. Asked for again, with or without its subfolders, it is not read again.
        List<FolderRead> DiskReads(Entry entry, bool deep, CancellationToken token, Action<int> found)
        {
            lock (entry.Gate)
            {
                var held = entry.Disk;
                if (held != null && (held.Deep || !deep)) return held.Reads;
                var reads = RenameList.ReadWhole(entry.Path, deep, _renameFileProtection, token, found);
                long size = 0;
                foreach (var read in reads) size += read.Entries.Count;
                entry.Disk = new DiskFolder { Reads = reads, Deep = deep, Entries = size };
                return reads;
            }
        }

        // exact: Add was chosen. A folder that was counted from a scan held for another location is listed from the
        // disk now, like the smaller ones were at once.
        Tally Count(Entry[] entries, FolderUse rule, string[] excluded, CancellationToken token, Action<int> found = null, bool exact = false)
        {
            var tally = new Tally();
            var result = tally.Result;
            var items = new List<string>();
            var folderPaths = new List<string>();
            var sets = new Dictionary<FileTree, TreeSet>();
            // Folders outside a scan (Rename): the paths taken one by one, the folders already read, the items
            // left out, and the folders whose files are taken one by one because some are left out or already taken.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var readPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skip = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
            var singles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var filesFrom = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // folders whose files were given
            var foldersFrom = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // folders whose folders were given
            var ownIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);         // folders holding an item given as itself
            var onDisk = new List<(Entry Entry, bool WantSelf, bool Own, bool Files, bool Dirs, bool Deep)>();
            var order = new List<int>();
            var few = new string[12];
            // An item given as itself, so that the folder it is in does not give it a second time.
            void Itself(string path)
            {
                seen.Add(path);
                if (ParentOf(path) is string parent) ownIn.Add(parent.Length > 3 ? parent.TrimEnd('\\') : parent);
            }
            // Whether two of the entries picked are one name to Windows: a folder that tells capitals apart can hold both.
            bool Twins(List<FolderEntry> entriesHere)
            {
                int n = order.Count;
                if (n > few.Length)
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (int k in order)
                        if (!names.Add(entriesHere[k].Name)) return true;
                    return false;
                }
                for (int a = 0; a < n; a++)
                {
                    string name = few[a] = entriesHere[order[a]].Name;
                    for (int b = 0; b < a; b++)
                        if (few[b].Length == name.Length && string.Equals(few[b], name, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            var logical = Core.Organize.Organizer.LogicalComparer.Instance;
            foreach (string path in excluded)
                if (ParentOf(path) is string parent) singles.Add(parent.Length > 3 ? parent.TrimEnd('\\') : parent);
            foreach (var entry in entries)
                if (entry.Nodes == null && !entry.IsFolder && ParentOf(entry.Path) is string parent)
                    singles.Add(parent.Length > 3 ? parent.TrimEnd('\\') : parent);
            // What a folder adds: its own choice, or the one for all.
            (bool Self, bool Files, bool Dirs, bool Deep) Use(Entry entry)
            {
                var use = entry.Own ?? rule;
                bool f = use.HasFlag(FolderUse.Files), d = use.HasFlag(FolderUse.Folders);
                return (use.HasFlag(FolderUse.Self), f, d, use.HasFlag(FolderUse.Deep) && (f || d));
            }

            TreeSet SetFor(Pick pick, bool expanding)
            {
                if (!sets.TryGetValue(pick.Tree, out var set))
                {
                    sets[pick.Tree] = set = new TreeSet { Nodes = new List<int>(), Taken = new BitArray(pick.Tree.Count) };
                    result.Scanned.Add((pick.Tree, pick.Version, set.Nodes));
                }
                if (expanding && set.Skip == null)
                {
                    set.Listed = ListedNodes(pick.Tree, token);
                    set.Skip = new HashSet<int>();
                    foreach (string path in excluded)
                    {
                        int node = pick.Tree.FindByPath(path);
                        if (node >= 0) set.Skip.Add(node);
                    }
                }
                return set;
            }

            // What a scanned folder gives from inside it, by its rule. above: how much of it another item gave already.
            int Inside(TreeSet set, FileTree tree, int version, int folder, bool files, bool dirs, bool deep, ref int existing, ref int skipped, ref int above)
            {
                var found = new List<int>();
                var check = dirs ? new List<int>() : null;
                foreach (int inner in FolderItems(tree, folder, version, files, dirs, deep, token))
                {
                    if (set.Taken[inner]) { above++; continue; }
                    if (set.Listed != null && set.Listed[inner]) existing++;
                    else if (set.Skip.Contains(inner)) skipped++;
                    else
                    {
                        found.Add(inner);
                        if (check != null && tree.IsDir(inner)) check.Add(inner);
                    }
                }
                var blocked = check == null || check.Count == 0 ? null : BlockedFolders(tree, check, token);
                int inside = 0;
                foreach (int inner in found)
                {
                    if (blocked != null && blocked.Contains(inner)) continue;
                    set.Taken[inner] = true;
                    set.Nodes.Add(inner);
                    inside++;
                }
                return inside;
            }

            // What a folder outside a scan gives from inside it, by its rule. The folder is listed from the disk
            // here, once: that read is counted now and handed to Rename, which adds from it and reads nothing again.
            // above: how many of its folders another item gave already.
            int InsideDisk(Entry entry, bool files, bool dirs, bool deep, ref int existing, ref int skipped, ref int above)
            {
                var rules = IgnoredPaths.Current;
                var reads = DiskReads(entry, deep, token, found);
                int take = deep ? reads.Count : Math.Min(1, reads.Count), inside = 0;
                for (int r = 0; r < take; r++)
                {
                    token.ThrowIfCancellationRequested();
                    var read = reads[r];
                    if (rules.Hides(read.Path)) continue;
                    // A folder gives its files once and its folders once, whichever items ask for them.
                    bool takeFiles = files && filesFrom.Add(read.Path), takeDirs = dirs && foldersFrom.Add(read.Path);
                    if (!takeFiles && !takeDirs)
                    {
                        above++;
                        continue;
                    }
                    if (readPaths.Add(read.Path))
                    {
                        result.Known.Add(read);
                        result.Held += read.Entries.Count;
                    }
                    var at = new RenameFolder { Path = read.Path };
                    bool single = singles.Contains(read.Path) || rules.Below(read.Path);
                    bool listed = _already.Count > 0 && _alreadyIn.Value.Contains(read.Path);   // only then is a path built per file
                    var entriesHere = read.Entries;
                    order.Clear();
                    for (int k = 0; k < entriesHere.Count; k++)
                    {
                        bool folder = entriesHere[k].IsFolder;
                        if (folder ? !takeDirs : !takeFiles) continue;
                        if (folder || single) order.Add(k);
                        // A file of a folder taken whole is only counted: its path is built just to see whether
                        // the list has it already.
                        else if (listed && _already.Contains(at.PathOf(entriesHere[k].Name))) existing++;
                        else inside++;
                    }
                    // What is added one by one joins the list as File Explorer shows it: folders first, IMG2 before IMG10.
                    if (order.Count > 1)
                        order.Sort((a, b) => entriesHere[a].IsFolder != entriesHere[b].IsFolder ? (entriesHere[a].IsFolder ? -1 : 1)
                            : logical.Compare(entriesHere[a].Name, entriesHere[b].Name));
                    // They are handed over by their place in the read, not as paths. A path is put together for
                    // each only where it may be in the list already or an item given as itself, where the folder
                    // holds one name twice - and everywhere once anything was left out.
                    int picked = order.Count;
                    if (picked > 0 && (listed || single || skip.Count > 0 || ownIn.Contains(read.Path) || Twins(entriesHere)))
                    {
                        picked = 0;
                        for (int n = 0; n < order.Count; n++)
                        {
                            string path = at.PathOf(entriesHere[order[n]].Name);
                            if (listed && _already.Contains(path)) existing++;
                            else if (skip.Contains(path) || rules.Block(path, entriesHere[order[n]].IsFolder) != null) skipped++;
                            else if (seen.Add(path)) order[picked++] = order[n];
                        }
                        order.RemoveRange(picked, order.Count - picked);
                    }
                    inside += picked;
                    bool whole = takeFiles && !single;
                    if (whole || picked > 0)
                        result.Parts.Add(new FolderPicks { Read = read, AllFiles = whole, Entries = picked > 0 ? order.ToArray() : null });
                }
                return inside;
            }

            if (!_rename)
            {
                var whole = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                    if (entry.Nodes == null && entry.IsFolder && entry.Blocked == null && !entry.Listed) whole[entry.Path.TrimEnd('\\')] = entry;
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Nodes != null) continue;
                    Entry above = null;
                    if (whole.Count > 0)
                        for (string parent = ParentOf(entry.Path); parent != null && above == null; parent = ParentOf(parent))
                            whole.TryGetValue(parent.TrimEnd('\\'), out above);
                    if (above != null) tally.Details[entry] = ("Included with " + above.Name, false);
                    else if (entry.Blocked != null) tally.Details[entry] = (entry.Blocked, true);
                    else if (entry.Listed) tally.Details[entry] = (Words.Get("Already in list"), true);
                    else
                    {
                        tally.Known++;
                        if (entry.Scan.Tree != null && entry.Scan.Current)
                        {
                            var tree = entry.Scan.Tree;
                            int node = entry.Scan.Node;
                            var set = SetFor(entry.Scan, false);
                            set.Taken[node] = true;
                            set.Nodes.Add(node);
                            tally.Details[entry] = (entry.IsFolder
                                ? "With everything inside: " + Counted(tree.Files[node], "file", "files") + ", " + Counted(tree.Dirs[node], "folder", "folders")
                                : Format.Bytes(tree.Size[node]), false);
                        }
                        else
                        {
                            items.Add(entry.Path);
                            if (entry.IsFolder) folderPaths.Add(entry.Path);
                            tally.Details[entry] = (entry.IsFolder ? Words.Get("With everything inside") : null, false);
                        }
                    }
                }
                // Search results come after the single items: one already taken, or below a folder that is taken
                // whole, is not taken twice.
                foreach (var entry in entries)
                {
                    if (entry.Nodes == null) continue;
                    var tree = entry.Scan.Tree;
                    var nodes = entry.Nodes;
                    var set = SetFor(entry.Scan, true);
                    var kept = _copy ? new bool[nodes.Length] : Kept(tree, nodes, token);
                    var take = new bool[nodes.Length];
                    var wholeFolders = new BitArray(tree.Count);
                    foreach (int node in set.Nodes)
                        if (tree.IsDir(node)) wholeFolders[node] = true;
                    int added = 0, existing = 0, skipped = 0, cannot = 0;
                    for (int i = 0; i < nodes.Length; i++)
                    {
                        int node = nodes[i];
                        if (!tree.IsAlive(node) || set.Taken[node]) continue;
                        if (set.Skip.Contains(node)) skipped++;
                        else if (set.Listed != null && set.Listed[node]) existing++;
                        else if (kept[i]) cannot++;
                        else
                        {
                            take[i] = true;
                            if (tree.IsDir(node)) wholeFolders[node] = true;
                        }
                    }
                    for (int i = 0; i < nodes.Length; i++)
                    {
                        if (!take[i]) continue;
                        token.ThrowIfCancellationRequested();
                        int node = nodes[i];
                        bool covered = false;
                        for (int n = tree.Parent[node]; n >= 0 && !covered; n = n == tree.Root ? -1 : tree.Parent[n]) covered = wholeFolders[n];
                        if (covered) continue;
                        set.Taken[node] = true;
                        set.Nodes.Add(node);
                        added++;
                    }
                    tally.Known += added;
                    tally.Details[entry] = Batch(added, existing, skipped, cannot, "protected");
                }
                result.Items = items.ToArray();
                result.Folders = folderPaths.ToArray();
                return tally;
            }

            var batches = new List<Entry>();
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Nodes != null)
                {
                    batches.Add(entry);
                    continue;
                }
                var use = Use(entry);
                bool contents = entry.IsFolder && (use.Files || use.Dirs), wantSelf = !entry.IsFolder || use.Self;
                bool own = wantSelf && entry.Blocked == null && !entry.Listed;
                int inside = 0, existing = 0, skipped = 0, above = 0;
                bool scanned = entry.Scan.Tree != null && entry.Scan.Current;
                // An item ticked in the list is taken from the scan the list shows. A folder that was typed, pasted
                // or dropped is only known to a scan held for another location: what it holds is listed from the
                // disk, so it is what is there now, however old that scan. Only one too large to list in a moment
                // is counted from the scan first.
                bool fromScan = scanned && entry.Borrowed && contents && !exact && use.Deep && !(entry.Disk is { Deep: true }) &&
                    (entry.Scan.Tree.Dirs[entry.Scan.Node] >= ScanCountFolders ||
                     entry.Scan.Tree.Files[entry.Scan.Node] + entry.Scan.Tree.Dirs[entry.Scan.Node] >= ScanCountEntries);
                if (scanned && (!entry.Borrowed || !contents || fromScan))
                {
                    var set = SetFor(entry.Scan, contents);
                    int node = entry.Scan.Node;
                    if (own && !set.Taken[node])
                    {
                        set.Taken[node] = true;
                        set.Nodes.Add(node);
                        Itself(entry.Path);   // a folder read from the disk does not give it a second time
                    }
                    else if (own)
                    {
                        // An earlier folder already brought it in.
                        tally.Details[entry] = (Words.Get("Included with a folder above"), false);
                        if (!contents) continue;
                        own = false;
                    }
                    if (contents)
                    {
                        inside = Inside(set, entry.Scan.Tree, entry.Scan.Version, node, use.Files, use.Dirs, use.Deep, ref existing, ref skipped, ref above);
                        tally.FromScan |= fromScan;
                    }
                }
                else
                {
                    if (own)
                    {
                        Itself(entry.Path);
                        items.Add(entry.Path);
                    }
                    if (contents)
                    {
                        // Its contents are read after the loop, a folder before the folders inside it.
                        tally.Known += own ? 1 : 0;
                        if (!entry.HasChoice) result.UsesContents = true;
                        onDisk.Add((entry, wantSelf, own, use.Files, use.Dirs, use.Deep));
                        continue;
                    }
                }
                tally.Known += (own ? 1 : 0) + inside;
                if (contents && !entry.HasChoice) result.UsesContents = true;
                var line = Describe(entry, wantSelf, own, use.Files, use.Dirs, contents, inside, existing, skipped, above);
                if (fromScan && !line.Warn) line.Detail += ", scanned " + Format.Age(entry.Scan.Tree.ScannedAt.ToUniversalTime().ToFileTimeUtc());
                tally.Details[entry] = line;
            }
            // A folder is read before the folders inside it, so what both would give is counted with the one above.
            if (onDisk.Count > 1 && onDisk.Any(item => item.Deep))
                onDisk.Sort((a, b) => string.Compare(a.Entry.Path.TrimEnd('\\'), b.Entry.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            foreach (var (entry, wantSelf, own, files, dirs, deep) in onDisk)
            {
                int existing = 0, skipped = 0, above = 0;
                int inside = InsideDisk(entry, files, dirs, deep, ref existing, ref skipped, ref above);
                tally.Known += inside;
                tally.Details[entry] = Describe(entry, wantSelf, own, files, dirs, true, inside, existing, skipped, above);
            }
            // Search results come last. Each match is added as a ticked row would be, and each folder among them
            // gives what the rule says. What a folder read from the disk gave already is not taken a second time.
            bool given = filesFrom.Count > 0 || foldersFrom.Count > 0;
            foreach (var entry in batches)
            {
                token.ThrowIfCancellationRequested();
                var tree = entry.Scan.Tree;
                var set = SetFor(entry.Scan, true);
                var (self, files, dirs, deep) = Use(entry);
                bool expand = entry.HasFolders && (files || dirs);
                HashSet<int> blocked = null;
                if (entry.HasFolders && self)
                {
                    var folders = new List<int>();
                    foreach (int node in entry.Nodes)
                        if (tree.IsDir(node)) folders.Add(node);
                    blocked = BlockedFolders(tree, folders, token);
                }
                int added = 0, listed = 0, left = 0, cannot = 0, above = 0, lastParent = -2;
                bool filesGiven = false, foldersGiven = false;
                foreach (int node in entry.Nodes)
                {
                    if (!tree.IsAlive(node)) continue;
                    if (set.Skip.Contains(node)) { left++; continue; }
                    bool dir = tree.IsDir(node);
                    if (given && tree.Parent[node] != lastParent)
                    {
                        lastParent = tree.Parent[node];
                        string at = lastParent < 0 || tree.Has(lastParent, NodeFlags.Virtual) ? null : tree.GetPath(lastParent);
                        if (at != null && at.Length > 3) at = at.TrimEnd('\\');
                        filesGiven = at != null && filesFrom.Contains(at);
                        foldersGiven = at != null && foldersFrom.Contains(at);
                    }
                    if (dir ? foldersGiven : filesGiven) above++;
                    else if (!dir || self)
                    {
                        if (set.Listed != null && set.Listed[node]) listed++;
                        else if (blocked != null && blocked.Contains(node)) cannot++;
                        else if (!set.Taken[node])
                        {
                            set.Taken[node] = true;
                            set.Nodes.Add(node);
                            added++;
                        }
                    }
                    if (dir && expand) added += Inside(set, tree, entry.Scan.Version, node, files, dirs, deep, ref listed, ref left, ref above);
                }
                tally.Known += added;
                if (expand) result.UsesContents = true;
                tally.Details[entry] = Batch(added, listed, left, cannot, "can’t be renamed");
            }
            result.Items = items.ToArray();
            // What the page remembers for next time is the choice for all, not one folder's own.
            result.Deep = rule.HasFlag(FolderUse.Deep) && (rule & (FolderUse.Files | FolderUse.Folders)) != 0;
            return tally;
        }

        // The line under a Rename item: what it adds, in words.
        static (string Detail, bool Warn) Describe(Entry entry, bool wantSelf, bool own, bool files, bool dirs, bool contents,
            int inside, int existing, int skipped, int above)
        {
            if (!entry.IsFolder) return entry.Listed ? ("Already in list", true) : (null, false);
            string counted = !contents ? null :
                files && dirs ? Counted(inside, "item", "items") + " inside" :
                files ? Counted(inside, "file", "files") + " inside" : Counted(inside, "folder", "folders") + " inside";
            if (existing > 0) counted += $", {existing:N0} already in list";
            if (skipped > 0) counted += $", {skipped:N0} skipped";
            bool some = inside > 0;
            if (own) return (some ? "Folder name and " + char.ToLowerInvariant(counted[0]) + counted.Substring(1) :
                contents && above > 0 && existing == 0 && skipped == 0 ? "Folder name. What is inside is already among the items to add." :
                contents ? "Folder name. " + counted : "Folder name", false);
            string whyNot = !wantSelf ? null : entry.Listed ? Words.Get("Already in list") :
                ScanSet.IsDriveRoot(entry.Path) ? Words.Get("A drive can’t be renamed") : Words.Get("This folder can’t be renamed");
            if (some) return (whyNot == null ? counted : counted + ". " + whyNot + ".", false);
            // Another item to add gave everything this folder would: nothing is wrong, and nothing comes twice.
            if (contents && above > 0 && existing == 0 && skipped == 0) return ((whyNot == null ? "" : whyNot + ". ") + "What is inside is already among the items to add.", false);
            if (contents) return ((whyNot == null ? "" : whyNot + ". ") + (existing > 0 && skipped == 0 ? "Everything inside is already in the list." : "Nothing inside to add."), true);
            if (!wantSelf) return (entry.HasChoice ? "Nothing is chosen for this folder." : "Choose below what to add from this folder.", true);
            return (entry.Listed ? "Already in list. Tick Files inside or Folders inside to add what is in it."
                : whyNot + ". Tick Files inside or Folders inside to add what is in it.", true);
        }

        async void Recount()
        {
            _counting?.Cancel();
            if (_entries.Count == 0)
            {
                // Nothing to count, as when the dialog opens.
                _counting = null;
                _tally = new Tally();
                UpdateAdd();
                return;
            }
            using var work = _counting = new CancellationTokenSource();
            var entries = _entries.ToArray();
            var rule = _rule;
            var excluded = _excluded.ToArray();
            // Reading a folder's contents out of a scan can cover millions of entries: not on the window's thread.
            // So can listing a folder from the disk.
            bool heavy = entries.Any(entry => entry.Nodes != null) ||
                _rename && entries.Any(entry => entry.IsFolder && ((entry.Own ?? rule) & (FolderUse.Files | FolderUse.Folders)) != 0);
            UpdateAdd();
            DispatcherTimer watch = null;
            try
            {
                Tally tally;
                if (!heavy) tally = Count(entries, rule, excluded, work.Token);
                else
                {
                    long read = 0;
                    watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    watch.Tick += (s, e) =>
                    {
                        long now = Interlocked.Read(ref read);
                        if (_counting == work && now > 0) _summary.Text = $"Reading folders… {now:N0} items so far";
                    };
                    watch.Start();
                    using var loading = Loading.Begin(_window, Words.Get("Counting folder contents"), report: false, delayBar: true);
                    tally = await Task.Run(() => Count(entries, rule, excluded, work.Token, found => Interlocked.Add(ref read, found)), work.Token);
                }
                if (_closed || work.IsCancellationRequested) return;
                _tally = tally;
                foreach (var entry in entries)
                    if (tally.Details.TryGetValue(entry, out var line)) entry.Describe(line.Detail, line.Warn);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!_closed && !work.IsCancellationRequested) Problem(ex.Message); }
            finally
            {
                watch?.Stop();
                if (_counting == work)
                {
                    _counting = null;
                    UpdateAdd();
                }
            }
        }

        void UpdateAdd()
        {
            if (_add == null) return;
            int count = _tally.Known;
            bool counting = _counting != null, draft = !string.IsNullOrWhiteSpace(_paths.Text);
            bool any = count > 0;
            if (_takePaths != null)
            {
                // The button shows only while there is something typed for it to take.
                _takePaths.IsEnabled = draft && !_busy;
                _takePaths.Visibility = draft ? Visibility.Visible : Visibility.Collapsed;
            }
            _add.IsEnabled = any && !counting && !draft && !_busy && _loading == null;
            _add.Content = _busy ? Words.Get("Checking…") : counting ? Words.Get("Counting…") : !any ? Words.Get("Add items") : count == 1 ? Words.Get("Add 1 item") : $"Add {count:N0} items";
            string where = _rename ? Words.Get("the Rename preview") : _copy ? Words.Get("the Copy / Move list") : Words.Get("the Delete list");
            _summary.Text = counting ? Words.Get("Counting the items to add…") :
                draft ? Words.Get("Choose Add next to the typed paths to put them among the items to add.") :
                _entries.Count == 0 ? "" :
                !any ? Words.Get("Nothing to add yet. Check the notes under the items to add.") :
                // a large folder was counted from a scan: Add lists it from the disk, so the number may differ a little
                (_tally.FromScan ? $"About {count:N0} items" : count == 1 ? "1 item" : $"{count:N0} items") + " will be added to " + where + ".";
        }

        async void Accept()
        {
            if (_busy || _loading != null || _counting != null || _tally.Known == 0) return;
            // A scan that changed since an item was ticked no longer vouches for it. Show what holds now first.
            bool stale = false;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                if (entry.Scan.Tree == null || entry.Scan.Current) continue;
                stale = true;
                if (entry.Nodes != null)
                {
                    _byPath.Remove(entry.Path);
                    _entries.RemoveAt(i);
                    continue;
                }
                var fresh = EntryFor(entry.Path, entry.IsFolder);
                fresh.Choose(entry.Own);
                _byPath[fresh.Path] = fresh;
                _entries[i] = fresh;
            }
            if (stale)
            {
                BasketChanged();
                Problem(Words.Get("A scan changed. Check the items to add, then choose Add again."));
                return;
            }
            var tally = _tally;
            var outside = _entries.Where(entry => entry.Scan.Tree == null).Select(entry => (entry.Path, entry.IsFolder)).ToArray();
            Busy(true);
            try
            {
                var token = _checking.Token;
                using var loading = Loading.Begin(_window, Words.Get("Checking items to add"), report: false, delayBar: true);
                if (outside.Length > 0)
                    await Task.Run(() =>
                    {
                        foreach (var (path, folder) in outside)
                        {
                            token.ThrowIfCancellationRequested();
                            if (Inspect(path).Folder != folder) throw new IOException("An item changed. Select it again. " + path);
                        }
                    }, token);
                if (_closed) return;
                if (tally.FromScan)
                {
                    // The count came from a scan. What joins the list is what the folders hold now: read here, once.
                    var entries = _entries.ToArray();
                    var rule = _rule;
                    var excluded = _excluded.ToArray();
                    long read = 0;
                    var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    watch.Tick += (s, e) =>
                    {
                        long now = Interlocked.Read(ref read);
                        if (!_closed && now > 0) _summary.Text = $"Reading folders… {now:N0} items so far";
                    };
                    watch.Start();
                    try { tally = await Task.Run(() => Count(entries, rule, excluded, token, found => Interlocked.Add(ref read, found), exact: true), token); }
                    finally { watch.Stop(); }
                    if (_closed) return;
                    _tally = tally;
                    foreach (var entry in entries)
                        if (tally.Details.TryGetValue(entry, out var line)) entry.Describe(line.Detail, line.Warn);
                    if (tally.Known == 0)
                    {
                        Problem(Words.Get("These folders hold nothing to add now."));
                        return;
                    }
                }
                Result = tally.Result;
                _window.DialogResult = true;
            }
            catch (Exception ex) { if (!_closed) Problem(ex.Message); }
            finally { Busy(false); }
        }
    }
}
