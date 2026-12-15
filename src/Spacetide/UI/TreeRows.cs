using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI
{
    /// <summary>One visible row of the flattened, virtualized folder tree.</summary>
    public sealed class TreeRow : INotifyPropertyChanged
    {
        public int Node { get; set; }
        public int Depth;
        /// <summary>The depth, for the share bar's colour (a binding needs a property).</summary>
        public int Level => Depth;
        internal int Position, ExpandedChildren;
        bool _expanded;

        public bool IsExpanded
        {
            get => _expanded;
            set { _expanded = value; Raise(nameof(IsExpanded)); Raise(nameof(ChevronAngle)); }
        }

        public bool HasChildren { get; private set; }
        internal void HideChevron() { HasChildren = false; Raise(nameof(ChevronVisibility)); }
        public bool CanOpen { get; private set; }
        public string Name { get; private set; } = "";
        internal void RefreshWeight() => Raise(nameof(NameWeight));
        public FontWeight NameWeight => CanOpen && !Waiting ? Settings.Current.FolderWeight(TotalFraction) : FontWeights.Normal;
        public Controls.ItemSymbol Icon => _symbol ?? Controls.ItemSymbol.For(_tree, Node, Name);
        Controls.ItemSymbol _symbol;
        internal bool IsDetail => Node < 0;
        internal int ShortcutTarget { get; private set; } = -1;
        public Thickness Indent => new Thickness(Depth * 16, 0, 0, 0);
        public double ChevronAngle => _expanded ? 90 : 0;
        // Reserve the same indentation and arrow space for folders with no children.
        public Visibility ChevronVisibility => HasChildren ? Visibility.Visible : Visibility.Hidden;
        public string SizeText { get; private set; } = "";
        public string PercentText { get; private set; } = "";
        public string TotalPercent => SizeText == "" || ShortcutTarget >= 0 ? "" : SizeText == "—" ? "—" : TotalFraction.ToString("0.00%");
        public string PercentTip => SizeText == "" || SizeText == "—" || ShortcutTarget >= 0 ? null :
            (Depth == 0 ? "" : Fraction.ToString("0.00%") + " of parent, ") + TotalPercent + " of this location";
        public double Fraction { get; private set; }
        public double TotalFraction { get; private set; }
        public string FilesText { get; private set; } = "";
        public string ModifiedText { get; private set; } = "";
        public string RecentText { get; private set; } = "";
        public string AppName { get; private set; } = "";

        // The columns a user may add are worked out when a cell of theirs asks (a column left out asks nothing).
        FileTree _tree;
        Core.Programs.InstalledApp _app;
        bool Waiting => SizeText == "—";
        public string DiskText => Waiting ? "—" : IsDetail && CanOpen ? "" : Format.Bytes(_diskBytes);
        long _diskBytes;
        public string LogicalText => _tree == null ? "" : Waiting ? "—" : Format.Bytes(_tree.Size[Node]);
        public string FoldersText => _tree != null && _tree.IsDir(Node) ? _tree.Dirs[Node].ToString("N0") : "";
        public string TypeText => _tree == null || _tree.IsDir(Node) ? "" : FileTypes.Name(FileTypes.Of(_tree, Node)).Split(',')[0];
        public string AppTip
        {
            get
            {
                if (_app == null) return null;
                var bits = new List<string> { "Installed app: " + _app.Name };
                if (_app.Publisher.Length > 0) bits.Add(_app.Publisher);
                if (_app.Launcher.Length > 0) bits.Add("installed with " + _app.Launcher);
                if (_app.Version.Length > 0) bits.Add("v" + _app.Version);
                if (_app.InstallDate.HasValue) bits.Add("installed " + _app.InstallDate.Value.ToString("yyyy-MM-dd"));
                if (_app.MatchedBy == "folder name") bits.Add("matched by folder name");
                return string.Join(", ", bits);
            }
        }
        public string ScanStatus { get; private set; }
        internal void UpdateScanStatus(string status)
        {
            if (ScanStatus == status) return;
            ScanStatus = status;
            Raise(nameof(ScanStatus));
            Raise(nameof(AccessibleName));
        }
        public string AccessibleName => ScanStatus == null ? Name : Name + ", " + ScanStatus;
        public override string ToString() => AccessibleName;
        public Visibility AppVisibility => AppName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Brush NameBrush { get; private set; }
        public string Tip { get; private set; }
        bool _checkedProtection;
        string _deleteRestriction;
        public string ProtectionReason
        {
            get
            {
                if (!_checkedProtection)
                {
                    _checkedProtection = true;
                    if (_tree != null && !_tree.Has(Node, NodeFlags.Virtual) && !Safety.CanDelete(_tree, Node, out string reason))
                        _deleteRestriction = "SpaceTide can't delete this item.\n" + reason;
                }
                return _deleteRestriction;
            }
        }

        // the theme's shared brushes, which change colour with it: rows made before a theme switch follow it
        static Brush Normal => Theme.Live("Text");
        static Brush Dim => Theme.Live("Text2");

        public void Refresh(FileTree t, int scope = -1) => Refresh(t, scope, null);

        internal void Refresh(FileTree t, int scope, TreeDetails details)
        {
            if (IsDetail)
            {
                RefreshDetail(t, scope, details);
                Raise("");
                return;
            }
            ScanStatus = null;
            _checkedProtection = false;
            _deleteRestriction = null;
            int id = Node;
            bool dir = t.IsDir(id);
            CanOpen = dir;
            var f = t.Flags[id];
            Name = t.IsSet && id == t.Root ? Controls.LocationButton.Label(t.Target) : t.GetName(id);
            bool waiting = false;
            if (t.LiveSession != null && (t.IsSet ? t.Parent[id] == t.Root : id == t.Root))
            {
                var part = t.LiveSession.For(t.IsSet ? Name : t.RootPath);
                if (part != null)
                {
                    ScanStatus = part.Status;
                    waiting = part.Ready == null && part.Previous == null && t.ChildCount[id] == 0;
                }
            }
            HasChildren = dir && (t.ChildCount[id] > 0 || details?.HasDetails(id) == true);
            if (dir && !HasChildren && t.LiveSession != null && !t.Has(id, NodeFlags.Junction | NodeFlags.Denied) && !(id == t.Root && t.IsSet))
            {
                string path = t.GetPath(id);
                var part = t.LiveSession.For(path);
                HasChildren = part != null && !part.Unavailable && part.Ready == null && !part.Listings.Complete.Contains(path);
            }
            long m = details?.Bytes(id) ?? t.MetricOf(id);
            _diskBytes = t.Metric == SizeMetric.OnDisk ? m : t.Alloc[id];
            int parent = Depth == 0 ? -1 : t.Parent[id];
            var measure = Settings.Current.ExploreMeasure;
            long files = dir ? t.Files[id] : 1;
            long total = parent < 0 ? 0 : measure == TreeMeasure.Files ? t.Files[parent] : details?.Bytes(parent) ?? t.MetricOf(parent);
            double frac = parent < 0 ? 1 : total == 0 ? 0 : (measure == TreeMeasure.Files ? files : m) / (double)total;
            SizeText = waiting ? "—" : measure == TreeMeasure.Files ? Format.Count(files) :
                measure == TreeMeasure.Percentage ? Format.Percent(frac) : Format.Bytes(m);
            PercentText = waiting ? "—" : parent >= 0 ? frac.ToString("0.00%") : "";
            Fraction = Math.Max(0, Math.Min(1, frac));
            int root = scope >= 0 ? scope : t.Root;
            long scopeTotal = measure == TreeMeasure.Files ? t.Files[root] : details?.Bytes(root) ?? t.MetricOf(root);
            TotalFraction = id == root ? 1 : scopeTotal > 0 ? Math.Min(1, (measure == TreeMeasure.Files ? files : m) / (double)scopeTotal) : 0;
            FilesText = dir ? t.Files[id].ToString("N0") : "";
            ModifiedText = Settings.Current.LastChange(t.Modified[id]);
            RecentText = t.Recent[id] > 0 ? Format.Bytes(t.Recent[id]) : "";
            _tree = t;
            _app = AppState.I.Apps.ForNode(id);
            AppName = _app != null ? _app.Name : "";
            NameBrush = (f & (NodeFlags.Metadata | NodeFlags.LinkDuplicate | NodeFlags.Junction)) != 0 ? Dim : Normal;
            _symbol = Settings.Current.TreeHardLinks && (f & (NodeFlags.HardLink | NodeFlags.LinkDuplicate)) != 0
                ? (f & NodeFlags.LinkDuplicate) != 0 ? Controls.ItemSymbol.SharedName : Controls.ItemSymbol.HardLink : null;

            // what the item details said of it, now on the name: a line for each thing worth knowing
            string tip = null;
            void Note(string line) => tip = tip == null ? line : tip + Environment.NewLine + line;
            if ((f & NodeFlags.Metadata) != 0) Note(Words.Get("NTFS file-system metadata (managed by Windows)."));
            else if ((f & NodeFlags.Junction) != 0) Note(Words.Get("Junction / symbolic link - its target is counted where it really lives."));
            else if ((f & NodeFlags.Denied) != 0) Note(Words.Get("Could not be read without administrator rights - size may be incomplete."));
            else if ((f & NodeFlags.LinkDuplicate) != 0) Note(Words.Get("Hard link - this file's space is counted at its other location."));
            else if ((f & NodeFlags.Offline) != 0) Note(Words.Get("Cloud file - not stored on this PC."));
            else if ((f & NodeFlags.HardLink) != 0) Note(Words.Get("This file has more than one name (hard links). Its space is counted once, here."));
            if (dir && t.Size[id] > t.Alloc[id] * 2 && t.Size[id] - t.Alloc[id] > (1L << 30))
                Note(Words.Get("Cloud-only or compressed files here use much less space on disk than their size."));
            string drive = DriveNote(t, id);
            if (drive != null) Note(drive);
            if (_diskBytes != t.Alloc[id])
                Note("The tree includes " + Format.Bytes(t.Alloc[id]) + " of scanned files plus the drive space shown in Tree options.");
            var apps = AppState.I.Apps;
            var owner = _app == null && apps.AttachedTo(t) ? apps.Containing(id) : null;
            if (owner != null) Note("Part of the installed app " + owner.Name + ".");
            Tip = tip;
            Raise("");
        }

        void RefreshDetail(FileTree t, int scope, TreeDetails details)
        {
            var entry = details.Get(Node);
            if (entry == null)
            {
                int source = ShortcutTarget = ~Node;
                bool shared = t.Has(source, NodeFlags.LinkDuplicate);
                Name = t.GetName(source) + "   ·   " + t.GetPath(t.Parent[source]);
                NameBrush = shared ? Dim : Normal;
                _symbol = shared ? Controls.ItemSymbol.SharedName : Controls.ItemSymbol.HardLink;
                _diskBytes = t.Alloc[source];
                SizeText = Settings.Current.ExploreMeasure != TreeMeasure.Bytes ? "" : shared ? "Shared" : Format.Bytes(t.MetricOf(source));
                Tip = t.GetPath(source) + Environment.NewLine + (shared ? "Space counted at another name." : "Space counted here.") +
                    " Double-click to show this name in its folder.";
                return;
            }
            Name = entry.Name;
            if (entry.Type == TreeDetails.Kind.Links)
            {
                CanOpen = HasChildren = true;
                NameBrush = Theme.Live("Accent");
                _symbol = Controls.ItemSymbol.HardLink;
                int names = details.LinkNames(Node).Length;
                FilesText = Format.Count(names);
                Tip = FilesText + (names == 1 ? " name" : " names") + " for hard-linked files. The folders already include their space. Expand to browse the paths.";
                return;
            }
            bool free = entry.Type == TreeDetails.Kind.Free;
            NameBrush = Theme.Live(free ? "Success" : "Warning");
            _symbol = free ? Controls.ItemSymbol.FreeSpace : Controls.ItemSymbol.Unaccounted;
            _diskBytes = entry.Bytes;
            Fraction = entry.Bytes / (double)details.Bytes(entry.Parent);
            TotalFraction = entry.Bytes / (double)details.Bytes(scope);
            PercentText = Fraction.ToString("0.00%");
            SizeText = Settings.Current.ExploreMeasure == TreeMeasure.Percentage ? Format.Percent(Fraction) : Format.Bytes(entry.Bytes);
            Tip = free ? Words.Get("Space available on this drive at scan time.") :
                Words.Get("Used space outside the scanned files, such as restore points, protected files and file system reserves.");
        }

        /// <summary>For a drive, or the scanned folder: its share of the drive, the drive's free space, and the space in
        /// use that no scanned file accounts for (restore points, other users' files, the file system's reserve).</summary>
        static string DriveNote(FileTree t, int id)
        {
            var capacity = t.Capacity(id);
            long total = capacity.Total > 0 ? capacity.Total : id == t.Root && !t.IsSet ? t.VolumeTotalBytes : 0;
            if (total <= 0) return null;
            string note = Format.Percent(t.Alloc[id] / (double)total) + " of the drive.";
            if (capacity.Total <= 0) return note;
            long unknown = capacity.Total - capacity.Free - t.Alloc[id];
            note += " " + Format.Bytes(capacity.Free) + " free.";
            if (t.LiveSession != null)
            {
                if (unknown > 0) note += " " + Format.Bytes(unknown) + " of the used space is still being accounted for.";
            }
            else if (unknown > (256L << 20))
                note += " " + Format.Bytes(unknown) + " is in use outside the scanned files: restore points, other users' files or the file system's reserve.";
            return note;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Maintains the flattened list of rows for expand / collapse.</summary>
    public sealed class TreeRowList
    {
        internal TreeRowCollection Rows { get; }
        public TreeRowList() { Rows = new TreeRowCollection(MakeRow); }
        internal bool Bulk { get; private set; }
        int _revision;
        int? _pendingDepth;
        internal int? LiveDepth { get; private set; }
        readonly Dictionary<string, bool> _liveFolds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        internal void CancelDepth() { _revision++; _pendingDepth = null; }
        FileTree _t;
        internal FileTree Tree => _t;
        TreeDetails _details;
        internal bool HasDetails => _details != null;
        internal TreeDetails SortDetails { get; private set; }
        int _version;
        internal int Root { get; private set; } = -1;
        readonly Dictionary<int, TreeRow> _locationRows = new Dictionary<int, TreeRow>();

        internal void UpdateScanStates()
        {
            var scan = _t?.LiveSession;
            if (scan == null) return;
            foreach (var row in _locationRows.Values)
                row.UpdateScanStatus(scan.For(_t.IsSet ? row.Name : _t.RootPath)?.Status);
        }

        /// <summary>
        /// Puts a folder's children in the order the user chose by clicking a column header (sorting the array in
        /// place); null keeps the scan's own order, largest first.  Each folder is sorted once, when it is opened.
        /// </summary>
        public Action<FileTree, int[]> Order;
        readonly Dictionary<int, (int SourceCount, int[] Children)> _sorted = new Dictionary<int, (int, int[])>();

        /// <summary>The scan's own order (null), or the sorted or filtered copy for this folder.</summary>
        int[] SortedCopy(int parent, TreeDetails details, bool cache)
        {
            if (parent < 0)
            {
                if (cache && _sorted.TryGetValue(parent, out var group)) return group.Children;
                var names = (int[])details.LinkNames(parent).Clone();
                if (Order != null) Order(_t, names);
                else ParallelSort.Sort(names, (a, b) => _t.MetricOf(b).CompareTo(_t.MetricOf(a)));
                for (int i = 0; i < names.Length; i++) names[i] = ~names[i];
                if (cache) _sorted[parent] = (names.Length, names);
                return names;
            }
            bool extra = details?.NeedsOrder(parent) == true;
            if (Order == null && !Settings.Current.HideEmptyFolders && !extra) return null;
            int count = _t.ChildCount[parent];
            if (cache && _sorted.TryGetValue(parent, out var sorted) && sorted.SourceCount == count) return sorted.Children;
            var a = new int[count];
            _t.ChildList.CopyTo(_t.ChildStart[parent], a, 0, a.Length);
            if (Settings.Current.HideEmptyFolders) a = Array.FindAll(a, Visible);
            if (extra) a = details.Include(parent, a, Order == null);
            if (extra && Order != null)
            {
                SortDetails = details;
                try { Order(_t, a); }
                finally { SortDetails = null; }
            }
            else Order?.Invoke(_t, a);
            if (cache) _sorted[parent] = (count, a);
            return a;
        }

        // A directory with no entries is empty. An unreadable, linked or still-scanning directory has unknown contents.
        bool Visible(int id) => !IsKnownEmpty(_t, id);

        internal static bool IsKnownEmpty(FileTree tree, int id) => tree.IsDir(id) && tree.ChildCount[id] == 0 && tree.LiveSession == null &&
            !tree.Has(id, NodeFlags.Denied | NodeFlags.Junction | NodeFlags.Offline) && !(tree.IsSet && tree.Parent[id] == tree.Root);

        // Drawing a collapsed folder only needs to know whether one child can be shown. Sorting belongs to Expand.
        void UpdateChevron(TreeRow row)
        {
            if (!row.HasChildren || row.IsDetail || !Settings.Current.HideEmptyFolders || _details?.HasDetails(row.Node) == true || _t.ChildCount[row.Node] == 0) return;
            int start = _t.ChildStart[row.Node], end = start + _t.ChildCount[row.Node];
            for (int i = start; i < end; i++)
                if (Visible(_t.ChildList[i])) return;
            row.HideChevron();
        }

        public void Reset(FileTree t, int rootNode = -1)
        {
            // Live snapshots renumber nodes. Keep a chosen depth and the few folds changed by hand by path.
            bool sameScope = _t?.LiveSession != null && t != null && _t != t &&
                (t.LiveSession == _t.LiveSession || (t.LiveSession == null && t.Target == _t.Target)) &&
                Root >= 0 && rootNode >= 0 && string.Equals(_t.GetPath(Root), t.GetPath(rootNode), StringComparison.OrdinalIgnoreCase);
            if (!sameScope || _pendingDepth.HasValue) _liveFolds.Clear();
            LiveDepth = sameScope ? _pendingDepth ?? LiveDepth : null;
            CancelDepth();
            var expanded = new List<string>();
            if (!Bulk && _t?.LiveSession != null && t != null && t != _t && (t.LiveSession == _t.LiveSession || t.Target == _t.Target))
                foreach (var entry in Rows.Entries)
                {
                    var row = entry.Row;
                    if (row?.IsExpanded != true) continue;
                    if (!row.IsDetail && row.Node != Root) expanded.Add(_t.GetPath(row.Node));
                }
            Bulk = false;
            bool keepRootFolded = _t?.LiveSession != null && t?.Target == _t.Target && Rows.Count > 0 &&
                Root >= 0 && _t.ChildCount[Root] > 0 && !Rows[0].IsExpanded && rootNode >= 0 &&
                string.Equals(_t.GetPath(Root), t.GetPath(rootNode), StringComparison.OrdinalIgnoreCase);
            _locationRows.Clear();
            _otherFolds = null;
            _t = t;
            _details = TreeDetails.Create(t, _details);
            _version = t?.Version ?? -1;
            Root = rootNode >= 0 ? rootNode : t?.Root ?? -1;
            _sorted.Clear();
            Rows.Clear();
            if (t == null) return;
            var root = MakeRow(Root, 0);
            Rows.Add(root);
            if (!keepRootFolded) Expand(root);
            foreach (var saved in expanded)
            {
                int node = t.FindByPath(saved);
                if (node >= 0 && Reveal(node) is TreeRow row) Expand(row);
            }
        }

        HashSet<int> _otherFolds;   // the folders open in this scan, also in the parts not listed now
        int _otherFoldsVersion;

        /// <summary>
        /// Lists another part of the same scan (Explore's list follows the drive the chart is in).  What was open stays
        /// open: in the part listed now, and in the part left, for when it is listed again.
        /// </summary>
        internal void Reroot(int rootNode)
        {
            if (_t == null) return;
            bool current = _version == _t.Version;
            var folds = _otherFolds != null && _otherFoldsVersion == _t.Version ? _otherFolds : new HashSet<int>();
            foreach (var entry in Rows.Entries)
                if (entry.Row?.IsExpanded ?? entry.Expanded) folds.Add(entry.Node);
                else if (folds.Count > 0 && (entry.Node < 0 || _t.IsDir(entry.Node))) folds.Remove(entry.Node);
            // the folders already put in order (a sorted column, empty folders hidden) need not be sorted again
            var sorted = current ? new List<KeyValuePair<int, (int, int[])>>(_sorted) : null;
            Reset(_t, rootNode);
            if (sorted != null) foreach (var pair in sorted) _sorted[pair.Key] = pair.Value;
            _otherFolds = folds;
            _otherFoldsVersion = _t.Version;
            OpenAgain(Rows[0], folds);
        }

        TreeRow MakeRow(int node, int depth)
        {
            var r = new TreeRow { Node = node, Depth = depth };
            r.Refresh(_t, Root, _details);
            if (r.ScanStatus != null)
                _locationRows[node] = r;
            UpdateChevron(r);
            return r;
        }

        public void Toggle(TreeRow row)
        {
            CancelDepth();
            if (row.IsExpanded) Collapse(row);
            else Expand(row);
            if (LiveDepth.HasValue && _t.LiveSession != null)
                _liveFolds[_t.GetPath(row.Node)] = row.IsExpanded;
        }

        public void Expand(TreeRow row)
        {
            if (_t == null || row.IsExpanded || !row.HasChildren) return;
            var sorted = SortedCopy(row.Node, _details, cache: true);
            int count = sorted?.Length ?? _t.ChildCount[row.Node];
            if (count == 0)
            {
                if (row.IsDetail) row.HideChevron();
                return;
            }
            row.ExpandedChildren = count;
            row.IsExpanded = true;
            int at = Rows.IndexOf(row) + 1, depth = row.Depth + 1;
            if (sorted != null) Rows.InsertChildren(at, sorted, 0, count, depth);
            else Rows.InsertChildren(at, _t.ChildList, _t.ChildStart[row.Node], count, depth);
        }

        public void Collapse(TreeRow row)
        {
            if (!row.IsExpanded) return;
            row.IsExpanded = false;
            int i = Rows.IndexOf(row) + 1;
            Rows.RemoveChildren(i, row.Depth, row.ExpandedChildren);
        }

        public TreeRow Find(int node)
        {
            if (node < 0) return null;
            int i = Rows.IndexOfNode(node);
            return i >= 0 ? Rows[i] : null;
        }

        /// <summary>Expands the ancestors of a node so its row exists; returns the row.</summary>
        public TreeRow Reveal(int node)
        {
            if (_t == null || node < 0 || (node != Root && Settings.Current.HideEmptyFolders && !Visible(node))) return null;
            var existing = Find(node);
            if (existing != null) return existing;
            var chain = new List<int>();
            for (int v = node; v >= 0; v = _t.Parent[v])
            {
                chain.Add(v);
                if (v == Root) break;
            }
            if (chain[chain.Count - 1] != Root) return null;
            chain.Reverse();
            TreeRow row = null;
            for (int i = 0; i < chain.Count; i++)
            {
                row = Find(chain[i]);
                if (row == null) return null;
                if (i < chain.Count - 1) Expand(row);
            }
            return row;
        }

        public void RefreshAll()
        {
            if (_t == null) return;
            if (_version != _t.Version) { Rebuild(); return; }
            for (int i = 0; i < Rows.Count; i++)
            {
                var row = Rows.Entries[i].Row;
                if (row == null) continue;
                row.Refresh(_t, Root, _details);
                UpdateChevron(row);
            }
        }

        /// <summary>Re-reads child order (after a metric switch) while keeping expansion state.</summary>
        public void Rebuild()
        {
            if (_t == null) return;
            _details = TreeDetails.Create(_t, _details);
            _version = _t.Version;
            var expanded = new HashSet<int>();
            foreach (var entry in Rows.Entries)
                if (entry.Row?.IsExpanded ?? entry.Expanded) expanded.Add(entry.Node);
            _sorted.Clear();
            Rows.Clear();
            var root = MakeRow(Root, 0);
            Rows.Add(root);
            if (expanded.Contains(Root)) OpenAgain(root, expanded);
        }

        void OpenAgain(TreeRow root, HashSet<int> expanded)
        {
            // A restored expansion can be thousands of folders deep.
            var pending = new Stack<TreeRow>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var row = pending.Pop();
                Expand(row);
                int i = Rows.IndexOf(row) + 1;
                while (i < Rows.Count && Rows.Entries[i].Depth == row.Depth + 1)
                {
                    if (expanded.Contains(Rows.Entries[i].Node)) pending.Push(Rows[i]);
                    i++;
                }
            }
        }

        // A single compact index supports scrolling straight to the last entry, even when one folder has millions.
        // Build it in slices. The previous list stays usable until the complete replacement is ready.
        internal async Task<bool> SetDepth(int? levels, Action<int> progress, Action beforeReplace, bool restoreLive = false)
        {
            int request = ++_revision;
            if (_t == null) return false;
            int version = _t.Version;
            _pendingDepth = restoreLive ? null : levels;
            Dictionary<int, bool> folds = null;
            if (restoreLive && _liveFolds.Count > 0)
            {
                folds = new Dictionary<int, bool>();
                foreach (var pair in _liveFolds)
                {
                    int id = _t.FindByPath(pair.Key);
                    if (id >= 0) folds[id] = pair.Value;
                }
            }
            var expanded = new HashSet<int>();
            if (!levels.HasValue)
                foreach (var entry in Rows.Entries)
                    if (entry.Row?.IsExpanded ?? entry.Expanded) expanded.Add(entry.Node);
            var result = new List<TreeRowCollection.Entry>();
            // The old rows can still be realized while the replacement yields to input.
            var details = TreeDetails.Create(_t, _details);
            var parents = new Stack<(int Start, int Count, int Next, int[] Order)>();
            int node = Root;
            var slice = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                int depth = parents.Count;
                bool hasChildren = node < 0 ? details.IsGroup(node) : _t.ChildCount[node] > 0 || depth <= 1 && details?.HasDetails(node) == true;
                bool open = hasChildren && (folds != null && folds.TryGetValue(node, out bool manual)
                    ? manual : levels.HasValue ? depth < levels.Value : expanded.Contains(node));
                if (open)
                {
                    var order = SortedCopy(node, details, cache: false);
                    int count = order?.Length ?? _t.ChildCount[node];
                    if (count != 0) parents.Push((order == null ? _t.ChildStart[node] : 0, count, 0, order));
                    else open = false;
                }
                result.Add(new TreeRowCollection.Entry { Node = node, Depth = depth, Expanded = open });
                if ((result.Count & 511) == 0 && (result.Count == 8192 || slice.ElapsedMilliseconds >= 8))
                {
                    progress(result.Count);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (request != _revision || version != _t.Version) return false;
                    slice.Restart();
                }
                while (parents.Count > 0 && parents.Peek().Next == parents.Peek().Count) parents.Pop();
                if (parents.Count == 0) break;
                var parent = parents.Pop();
                node = parent.Order == null ? _t.ChildList[parent.Start + parent.Next] : parent.Order[parent.Next];
                parent.Next++;
                parents.Push(parent);
            }
            // WPF otherwise searches the entire new list for the old selection, creating every row.
            beforeReplace();
            _pendingDepth = null;
            if (_t.LiveSession == null || (levels.HasValue && !restoreLive)) _liveFolds.Clear();
            LiveDepth = _t.LiveSession == null ? null : levels ?? LiveDepth;
            Bulk = true;
            _version = version;
            _sorted.Clear();
            _details = details;
            Rows.Replace(result);
            return true;
        }

    }
}
