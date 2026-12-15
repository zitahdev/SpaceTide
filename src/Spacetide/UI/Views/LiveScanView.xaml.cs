using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.UI.Views
{
    // The preview owns its node IDs. Only the finished scan can become the application's tree.
    public partial class LiveScanView : UserControl
    {
        readonly LiveScan _scan;
        readonly CancellationToken _stop;
        readonly Stack<string> _back = new Stack<string>();
        CancellationTokenSource _read;
        FileTree _tree;
        int _revision;
        DateTime _nextRead;
        bool _reading, _ready, _listedOnce;
        string[] _locationStatus;
        internal string Folder { get; private set; }
        internal bool CanGoUp => Folder != null && Folder != _scan.Target;
        internal bool CanGoBack => _back.Count > 0;
        internal bool InitialFolder { get; private set; } = true;
        internal string SelectedPath => Entries.SelectedItem is Row r ? _tree.GetPath(r.Node) : Folder;

        internal LiveScanView(LiveScan scan, CancellationToken stop)
        {
            InitializeComponent();
            PathCopy.Attach<Row>(Entries, row => _tree?.GetPath(row.Node), ignored: Reload);
            Map.NodeContextMenu += (node, point) =>
            {
                if (node < 0 || _tree == null || node == _tree.Root || _tree.Has(node, NodeFlags.Metadata)) return;
                string path = _tree.GetPath(node);
                var menu = new ContextMenu { PlacementTarget = Map };
                PathCopy.AddIgnore(menu, () => new[] { path }, Reload);
                menu.IsOpen = true;
            };
            _scan = scan;
            _stop = stop;
            Map.NodeClicked += OpenNode;
            new GridColumns(Entries, "live-scan")
                .Add(NameColumn, "name", min: 100)
                .Add(SizeColumn, "size").Add(StatusColumn, "status");
            Map.Mode = Settings.Current.Treemap.Mode;
            Map.ShowNames = Settings.Current.ChartNames;
        }

        internal ColumnDefinition ListPane => Sections.ColumnFor(0);

        internal void Open(string path, bool remember = true)
        {
            if (path == null || (path != _scan.Target && _scan.For(path) == null)) return;
            if (string.Equals(Folder, path, StringComparison.OrdinalIgnoreCase)) return;
            if (Folder != null) InitialFolder = false;
            if (remember && Folder != null) _back.Push(Folder);
            Folder = path;
            ScanLocations.SetTarget(path);
            Reload();
        }

        void Reload()
        {
            _read?.Cancel();
            _revision = 0;
            _listedOnce = _ready = false;
            _nextRead = DateTime.MinValue;
            _tree = null;
            _locationStatus = null;
            UseResults.Visibility = Visibility.Hidden;
            Entries.ItemsSource = null;
            Map.SetData(null, -1);
            (Window.GetWindow(this) as MainWindow)?.UpdateNavigation();
            State.Text = Words.Get("Reading folder…");
            Tick();
        }

        internal void GoUp()
        {
            if (Folder == _scan.Target) return;
            var part = _scan.For(Folder);
            Open(part != null && string.Equals(part.Path, Folder, StringComparison.OrdinalIgnoreCase)
                ? _scan.Target : Path.GetDirectoryName(Folder));
        }

        internal void Back() { if (_back.Count > 0) Open(_back.Pop(), false); }

        internal async void Tick()
        {
            if (_reading || _stop.IsCancellationRequested || !IsVisible || _ready || Folder == null || DateTime.UtcNow < _nextRead) return;
            _reading = true;
            string path = Folder;
            using var read = _read = CancellationTokenSource.CreateLinkedTokenSource(_stop);
            int revision = _revision, node = 0;
            bool ready = false, listed = _listedOnce;
            bool[] complete = null;
            string[] locationStatus = null;
            try
            {
                var part = _scan.For(path);
                FileTree tree = await Task.Run(() =>
                {
                    if (path == _scan.Target && _scan.Parts.Length > 1) return Locations(out complete, out locationStatus);
                    if (part == null || part.Unavailable) return null;
                    var finished = IgnoredPaths.Current.Apply(part.Ready);
                    if (finished != null)
                    {
                        node = finished.FindByPath(path);
                        ready = node >= 0;
                        return ready ? finished : null;
                    }
                    var source = part.Listing;
                    FileTree preview;
                    if (source != null) preview = source.Browse(path, ref revision, out complete);
                    else
                    {
                        string method = part.Progress?.Method;
                        bool queued = part.Progress == null && part.Volume != null;
                        if (listed || (!queued && string.IsNullOrEmpty(method)) || method == "Directory enumeration") return null;
                        preview = DirectoryScanner.BrowseOne(path, read.Token);
                        listed = true;
                    }
                    if (preview != null && part.Volume != null)
                    {
                        preview.VolumeRoot = part.Volume.Root;
                        preview.VolumeTotalBytes = part.Volume.TotalBytes;
                        preview.VolumeFreeBytes = part.Volume.FreeBytes;
                    }
                    preview = IgnoredPaths.Current.Apply(preview);
                    if (preview != null) OrderPreview(preview, complete);
                    return preview;
                }, read.Token);
                if (read.IsCancellationRequested) return;
                _revision = revision;
                _listedOnce = listed;
                if (part?.Unavailable == true || (part?.Ready != null && tree == null && node < 0))
                {
                    _tree = null;
                    Entries.ItemsSource = null;
                    Map.SetData(null, -1);
                    State.Text = Words.Get("Folder unavailable");
                    return;
                }
                if (tree == null) return;
                string selected = Entries.SelectedItem is Row ? SelectedPath : null;
                _locationStatus = locationStatus;
                Present(tree, node, ready, complete, selected);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!read.IsCancellationRequested) { State.Text = Words.Get("Could not read this folder"); State.ToolTip = ex.Message; }
            }
            finally
            {
                _reading = false;
                _read = null;
                if (path == Folder) _nextRead = DateTime.UtcNow.AddMilliseconds(_tree == null ? 75 : 900);
                else Tick();
            }
        }

        void Present(FileTree tree, int node, bool ready, bool[] complete, string selected)
        {
            _tree = tree;
            _ready = ready;
            UseResults.Visibility = ready ? Visibility.Visible : Visibility.Hidden;
            Map.Scanning = !ready;
            Map.SetData(tree, node);
            State.Text = (tree.Flags[node] & NodeFlags.Denied) != 0 ? Words.Get("Could not read the whole folder")
                : ready ? Words.Get("Ready") : _scan.For(Folder)?.Status == "Paused" ? Words.Get("Paused")
                : tree.IsSet ? Words.Get("Scan locations") : complete != null ? Words.Get("Sizes so far") : Words.Get("Waiting for folder totals");
            SizeColumn.Header = tree.Metric == SizeMetric.Logical ? Words.Get("Logical") : Words.Get("On disk");
            var rows = new FolderRows(tree, node, ready, complete, _locationStatus);
            Entries.ItemsSource = rows;
            if (selected != null)
            {
                int index = rows.IndexOfNode(tree.FindByPath(selected));
                if (index >= 0) Entries.SelectedIndex = index;
            }
        }

        FileTree Locations(out bool[] complete, out string[] status)
        {
            var b = new TreeBuilder(_scan.Parts.Length + 1, 4096, false);
            complete = new bool[_scan.Parts.Length + 1];
            status = new string[complete.Length];
            int root = b.AddNode(-1, ScanSet.Label(_scan.Target), NodeFlags.Directory);
            var capacities = new Dictionary<int, (long, long)>();
            foreach (var p in _scan.Parts)
            {
                if (IgnoredPaths.Current.Hides(p.Path)) continue;
                int id = b.AddNode(root, p.Path, NodeFlags.Directory);
                var done = IgnoredPaths.Current.Apply(p.Ready);
                var volume = p.Volume;
                bool whole = DirectoryScanner.IsVolumeRoot(p.Path, volume);
                var progress = p.Progress;
                int node = done?.FindByPath(p.Path) ?? -1;
                complete[id] = node >= 0;
                status[id] = p.Status;
                if (complete[id]) b.Alloc[id] = done.Alloc[node];
                else if (!p.Unavailable && progress != null)
                {
                    long start = Interlocked.Read(ref p.EnumerationStartBytes);
                    if (start >= 0 || whole) b.Alloc[id] = Math.Max(0, Interlocked.Read(ref progress.Bytes) - Math.Max(0, start));
                }
                if (whole && volume.TotalBytes > 0) capacities.Add(id, (volume.TotalBytes, volume.FreeBytes));
            }
            var tree = FileTree.Build(b, root, ScanSet.Label(_scan.Target), SizeMetric.OnDisk, 30);
            tree.Parts = _scan.Parts.Select(p => p.Path).ToArray();
            tree.RequestedPath = _scan.Target;
            tree.DriveSpace = capacities;
            OrderPreview(tree, complete);
            return tree;
        }

        static bool HasSize(FileTree tree, int n, bool[] complete) =>
            tree.Alloc[n] > 0 || ((tree.Flags[n] & NodeFlags.Denied) == 0 && (!tree.IsDir(n) || complete?[n] == true));

        // The shallow tree is already largest first. Keep equal sizes in listing order as other folders grow,
        // and put entries whose size is still unknown after measured zero-byte entries.
        static void OrderPreview(FileTree tree, bool[] complete)
        {
            var list = tree.ChildList;
            int end = tree.ChildCount[tree.Root];
            Dictionary<long, int> nextSlot = null;
            for (int start = 0; start < end;)
            {
                long bytes = tree.Alloc[list[start]];
                int next = start + 1;
                while (next < end && tree.Alloc[list[next]] == bytes) next++;
                if (next - start > 1)
                {
                    nextSlot ??= new Dictionary<long, int>();
                    nextSlot[bytes] = start;
                    if (bytes == 0)
                    {
                        int unknown = start;
                        for (int i = start; i < next; i++)
                            if (HasSize(tree, list[i], complete)) unknown++;
                        nextSlot[-1] = unknown;
                    }
                }
                start = next;
            }
            if (nextSlot == null) return;
            // In a one-level preview the root is 0 and its children have consecutive IDs in listing order.
            for (int id = 1; id <= end; id++)
            {
                long key = HasSize(tree, id, complete) ? tree.Alloc[id] : -1;
                if (!nextSlot.TryGetValue(key, out int slot)) continue;
                list[slot] = id;
                nextSlot[key] = slot + 1;
            }
        }

        sealed class Row
        {
            public int Node, Position;
            public string Name { get; set; }
            public string Size { get; set; }
            public string Status { get; set; }
            public bool CanOpen { get; set; }
            public Controls.ItemSymbol Icon { get; set; }
        }

        // Each published listing has its own index. Reading a row formats only the entry WPF requested.
        sealed class FolderRows : IList
        {
            readonly FileTree _tree;
            readonly int _start;
            readonly bool _ready;
            readonly bool[] _complete;
            readonly string[] _status;
            readonly Dictionary<int, Row> _rows = new Dictionary<int, Row>();

            internal FolderRows(FileTree tree, int folder, bool ready, bool[] complete, string[] status)
            {
                _tree = tree;
                _start = tree.ChildStart[folder];
                _ready = ready;
                _complete = complete;
                _status = status;
                Count = tree.ChildCount[folder];
            }

            internal int IndexOfNode(int node)
            {
                if (node < 0) return -1;
                var list = _tree.ChildList;
                for (int i = 0; i < Count; i++)
                    if (list[_start + i] == node) return i;
                return -1;
            }

            Row MakeRow(int index)
            {
                int n = _tree.ChildList[_start + index];
                bool dir = _tree.IsDir(n);
                bool link = _tree.Has(n, NodeFlags.Junction);
                bool denied = _tree.Has(n, NodeFlags.Denied);
                bool known = _ready || HasSize(_tree, n, _complete);
                string status = _status?[n] ?? (denied ? "Unreadable" : link ? "Link" : !dir || _ready ? "" :
                    _complete?[n] == true ? "Counted" : known ? "Counting" : "Waiting");
                string name = _tree.GetName(n);
                return new Row { Node = n, Position = index, Name = name, Icon = Controls.ItemSymbol.For(_tree, n, name),
                    CanOpen = dir && !link && status != "Unavailable", Status = status,
                    Size = known && !(denied && _tree.Alloc[n] == 0) ? Format.Bytes(_tree.MetricOf(n)) : "—" };
            }

            public int Count { get; }
            public object this[int index]
            {
                get
                {
                    if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                    if (!_rows.TryGetValue(index, out var row)) _rows[index] = row = MakeRow(index);
                    return row;
                }
                set => throw new NotSupportedException();
            }
            public int IndexOf(object value) => value is Row r && _rows.TryGetValue(r.Position, out var current) && current == r ? r.Position : -1;
            public bool Contains(object value) => IndexOf(value) >= 0;
            public IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
            public void CopyTo(Array array, int index) { for (int i = 0; i < Count; i++) array.SetValue(this[i], index + i); }
            public bool IsFixedSize => true;
            public bool IsReadOnly => true;
            public bool IsSynchronized => false;
            public object SyncRoot => this;
            public int Add(object value) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
            public void Insert(int index, object value) => throw new NotSupportedException();
            public void Remove(object value) => throw new NotSupportedException();
            public void RemoveAt(int index) => throw new NotSupportedException();
        }

        void OpenNode(int n)
        {
            if (_tree == null || n < 0) return;
            if (!_tree.IsDir(n))
            {
                if (!_tree.Has(n, NodeFlags.Virtual)) ShellOps.Open(_tree.GetPath(n));
                return;
            }
            if ((_tree.Flags[n] & NodeFlags.Junction) != 0 || _locationStatus?[n] == "Unavailable") return;
            Open(_tree.GetPath(n));
        }

        void Open_Click(object sender, MouseButtonEventArgs e)
        {
            if (ListSelection.ItemAt(Entries, e)?.Content is Row row)
                OpenNode(row.Node);
        }
#if TESTS
        internal void ShowSample(FileTree sample, bool enumerating)
        {
            // The scan pictures use the demo drive, with only part of each folder accounted for so far.
            string path = sample.RootPath;
            var b = new TreeBuilder(32, 4096, false);
            int root = b.AddNode(-1, path, NodeFlags.Directory);
            foreach (int child in sample.Children(sample.Root))
            {
                int n = b.AddNode(root, sample.GetName(child), sample.Flags[child]);
                b.Alloc[n] = !sample.IsDir(child) ? sample.Alloc[child] : enumerating ? sample.Alloc[child] / 3 : 0;
            }
            var preview = FileTree.Build(b, root, path, SizeMetric.OnDisk, 30);
            preview.VolumeRoot = sample.VolumeRoot;
            preview.VolumeTotalBytes = sample.VolumeTotalBytes;
            preview.VolumeFreeBytes = sample.VolumeFreeBytes;
            Folder = path;
            ScanLocations.SetTarget(path);
            (Window.GetWindow(this) as MainWindow)?.UpdateNavigation();
            var complete = enumerating ? new bool[preview.Count] : null;
            OrderPreview(preview, complete);
            Present(preview, root, false, complete, null);
        }

        internal bool OpenListedFolderForTest()
        {
            var row = Entries.Items.OfType<Row>().FirstOrDefault(r => _tree.IsDir(r.Node) &&
                (_tree.Flags[r.Node] & (NodeFlags.Junction | NodeFlags.Denied | NodeFlags.Hidden | NodeFlags.System)) == 0);
            if (row == null) return false;
            Entries.SelectedItem = row;
            OpenNode(row.Node);
            return true;
        }
        internal bool HasListingForTest => _tree != null;
#endif
        void List_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Entries.SelectedItem is Row row) { OpenNode(row.Node); e.Handled = true; }
        }
        void Selected_Changed(object sender, SelectionChangedEventArgs e) => Map.SetHighlight(Entries.SelectedItem is Row r ? r.Node : -1);
        void Locations_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ChooseLocations("explore", Folder);

        async void UseResults_Click(object sender, RoutedEventArgs e)
        {
            UseResults.IsEnabled = false;
            try { if (Window.GetWindow(this) is MainWindow main) await main.OpenLocations("explore", Folder); }
            finally { UseResults.IsEnabled = true; }
        }
    }
}
