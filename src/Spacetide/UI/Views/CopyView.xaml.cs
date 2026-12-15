using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.Core;
using Spacetide.Core.Copy;

namespace Spacetide.UI.Views
{
    /// <summary>The Copy / Move page: the files and folders picked, where they go, and the run
    /// (<c>CopyView.Run.cs</c>).  The work itself is <see cref="CopyPlan"/> and <see cref="CopyRun"/>.</summary>
    internal partial class CopyView : UserControl, IDetachable
    {
        /// <summary>A picked file or folder.  A file's size is read when it is added; a folder's comes from a scan
        /// that holds it, and is otherwise counted when the run starts, with everything else - so that nothing is
        /// listed twice.</summary>
        internal sealed class Item
        {
            internal int Node = -1;
            public string Path { get; }
            public string Name { get; }
            public bool IsFolder { get; }
            public long Bytes { get; }
            public string Size => Bytes < 0 ? "Unknown" : Format.Bytes(Bytes);
            public string Contents { get; }

            internal Item(string path, bool folder, long bytes, long files = -1, long folders = -1)
            {
                Path = path;
                Name = path.Length <= 3 ? path : System.IO.Path.GetFileName(path);
                IsFolder = folder;
                Bytes = bytes;
                Contents = !folder ? "File" : files < 0 ? "Folder" : ToolList.Count(files, "file", "files") + ", " + ToolList.Count(folders, "subfolder", "subfolders");
            }
        }

        static readonly string[] Explained =
        {
            Words.Get("A file that is already there stays as it is, and is not copied."),
            Words.Get("A file that is already there is replaced, once its copy is whole and checked."),
            Words.Get("A file that is already there is replaced if the one copied was changed more recently."),
            Words.Get("Nothing is replaced: a copy whose name is taken gets a number after it."),
        };
        static readonly string MoveExplained = " " + Words.Get("Within one drive nothing is copied. To another drive, an original is removed only after its copy has been read back.");

        readonly MainWindow _main;
        readonly Dictionary<string, Item> _queue = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        CancellationTokenSource _stop;
        bool _adding;

        bool Moving => MoveMode.IsChecked == true;
        CopyClash Clash => (CopyClash)ClashPicker.Choices.IndexOf(ClashPicker.Choices.First(c => c.IsChecked == true));

        internal CopyView(MainWindow main)
        {
            InitializeComponent();
            _main = main;
            // the list is the one Delete has: what is picked is kept here, what is seen and done in it is there
            Picked.Init(this, "copy", _queue, item => item.Path, item => item.Name, item => item.Bytes, item => item.IsFolder,
                () => !_adding && _stop == null);
            Picked.Filters.Sizes.ToolTip = Words.Get("Only items with a known size can match a size filter. Choose Any size to include unmeasured folders.");
            Picked.AddRequested += () => Add_Click(null, null);
            Picked.PathsGiven += paths => { _ = AddPaths(paths); };
            Picked.Changed += UpdateBar;
            // One line of help for each choice.  Those not shown still take their room, so the page never shifts.
            for (int move = 0; move < 2; move++)
                foreach (string text in Explained)
                    Descriptions.Children.Add(new TextBlock
                    {
                        Text = text + (move == 1 ? MoveExplained : ""), Style = V.StyleOf("Sub"), TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Top
                    });
            foreach (var choice in ClashPicker.Choices) choice.Checked += (s, e) => UpdateBar();
            foreach (var choice in SortInto.Choices) choice.Checked += (s, e) =>
            {
                if (SortBy == "none") InPlace.IsChecked = false;
                UpdateBar();
            };
            InPlace.Checked += (s, e) =>
            {
                if (SortBy == "none") SortInto.Choices[1].IsChecked = true;
                UpdateBar();
            };
            InPlace.Unchecked += (s, e) => UpdateBar();
            KeepFolders.Checked += (s, e) => UpdateBar();
            KeepFolders.Unchecked += (s, e) => UpdateBar();
            Pattern.TextChanged += (s, e) => UpdateBar();
            CopyMode.Checked += (s, e) => UpdateBar();
            MoveMode.Checked += (s, e) => UpdateBar();
            To.TextChanged += (s, e) => UpdateBar();
            Picked.Refresh();
        }

        internal void ExclusionsChanged()
        {
            if (_stop != null) return;
            if (Picked.Results is ScanFiles files)
            {
                files.ExcludeIgnored();
                if (files.Count == 0) Picked.Results = null;
            }
            Picked.Refresh();
        }

        public void Detach() => _stop?.Cancel();

#if TESTS
        internal bool Running => _stop != null || _adding;
        // (the checks look at the list through the page)
        internal ListView Files => Picked.Files;
        internal Button ClearList => Picked.ClearList;
        internal TextBlock Status => Picked.Status;
        internal TextBlock Empty => Picked.Empty;
        internal StackPanel EmptyPreview => Picked.EmptyPreview;
        internal Controls.QueueFilters QueueTools => Picked.Filters;

        internal void PreviewFiles()
        {
            foreach (var item in new[]
            {
                new Item(@"D:\Photos\2024", true, 48_211_734_528, 12_408, 96),
                new Item(@"D:\Photos\2025", true, 31_905_292_288, 8_117, 61),
                new Item(@"D:\Projects\Website", true, 612_368_384, 48_933, 5_204),
                new Item(@"D:\Documents\Taxes 2025.pdf", false, 2_411_724),
                new Item(@"D:\Documents\Lease.docx", false, 84_480),
                new Item(@"D:\Videos\Lisbon.mp4", false, 4_812_046_336),
            })
                _queue[item.Path] = item;
            To.Text = @"E:\Backup";
            Picked.Refresh();
        }
#endif

        string SortBy => (string)SortInto.Choices.First(c => c.IsChecked == true).Tag;
        bool Here => Moving && InPlace.IsChecked == true;
        bool ReviewMove => Moving && (Picked.Results != null || SortBy != "none" || KeepFolders.IsChecked == true);

        void UpdateBar()
        {
            if (_main == null || _stop != null) return;
            int count = Picked.BatchCount;
            bool move = Moving;
            Verify.Visibility = move ? Visibility.Hidden : Visibility.Visible;
            RequiredVerify.Visibility = move ? Visibility.Visible : Visibility.Hidden;
            int shown = (move ? Explained.Length : 0) + (int)Clash;
            for (int i = 0; i < Descriptions.Children.Count; i++)
                Descriptions.Children[i].Visibility = i == shown ? Visibility.Visible : Visibility.Hidden;
            bool review = ReviewMove;
            Sorting.Visibility = move ? Visibility.Visible : Visibility.Collapsed;
            Pattern.Visibility = SortBy == "custom" ? Visibility.Visible : Visibility.Collapsed;
            To.IsEnabled = ToLabel.IsEnabled = Browse.IsEnabled = KeepFolders.IsEnabled = !Here;
            Descriptions.Visibility = ClashPicker.Visibility = review ? Visibility.Collapsed : Visibility.Visible;
            MoveHint.Visibility = MoveClash.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            MoveHint.Text = Picked.BatchFolders > 0
                ? Words.Get("Review files inside the listed folders and their subfolders. The folders themselves stay in place.")
                : Words.Get("Review destinations before moving. Protected files stay in place. Undo is available in Settings.");
            string missing = !Here && string.IsNullOrWhiteSpace(To.Text) ? Words.Get("Choose where they go.") :
                move && SortBy == "custom" && string.IsNullOrWhiteSpace(Pattern.Text) ? Words.Get("Enter a subfolder pattern.") : null;
            Go.Content = review ? Words.Get("Review move…") : (move ? "Move " : "Copy ") + Picked.BatchLabel;
            Go.IsEnabled = count > 0 && missing == null;
            ListSelection.ShowActions(Go, count > 0);
            Picked.Note = count > 0 ? missing : null;
        }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            string folder = FolderPicker.Pick(_main, Words.Get("Choose where the items go"));
            if (folder != null) To.Text = folder;
        }

        internal void DefaultAction(bool typing)
        {
            if (_adding || _stop != null) return;
            if (Go.IsEnabled && Go.IsVisible) Go_Click(null, null);
            else if (!typing && Picked.Total == 0) Add_Click(null, null);
        }

        // ------------------------------------------------------------------ adding

        internal string SearchLocation { get; private set; }

        async void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_adding || _stop != null) return;
            var choice = ScanSetDialog.AddItems(_main, SearchLocation, _queue.Keys, deleting: false, copying: true);
            if (!choice.Show()) return;
            var added = choice.Search.Result;
            if (choice.Search.Source.Length > 0) SearchLocation = choice.Search.Source;
            // what a scan holds brings its size and counts along; any other path is looked at on the disk
            foreach (var part in added.Scanned)
                foreach (int node in part.Nodes)
                    if (part.Tree.Version == part.Version && part.Tree.IsAlive(node)) Add(Scanned(part.Tree, node, part.Tree.GetPath(node)));
            Picked.Refresh();
            if (added.Items.Length > 0) await AddPaths(added.Items);
        }

        /// <summary>What Explore or Search has selected.</summary>
        internal void AddSelection(FileTree tree, IEnumerable<int> nodes)
        {
            if (_adding || _stop != null) { _main.Toast(Words.Get("Wait for the copy to finish before adding more.")); return; }
            foreach (int n in nodes)
                if ((uint)n < (uint)tree.Count) Add(Scanned(tree, n, tree.GetPath(n)));
            Picked.Refresh();
        }

        static Item Scanned(FileTree tree, int n, string path) =>
            tree.IsDir(n) ? new Item(path, true, tree.Size[n], tree.Files[n], tree.Dirs[n]) : new Item(path, false, tree.Size[n]);

        void Add(Item item)
        {
            if (string.IsNullOrEmpty(item.Path)) return;
            if (Picked.Results is ScanFiles files && files.ContainsPath(item.Path)) return;
            _queue[item.Path] = item;
        }

        internal bool OnKey(Key key, ModifierKeys mods, bool typing) => Picked.OnKey(key, mods, typing);

        /// <summary>Files and folders by path: dropped, pasted or browsed to.  A folder a scan holds gets its size
        /// from there; no folder is read here.</summary>
        internal async Task AddPaths(string[] paths)
        {
            if (_adding || _stop != null) { _main.Toast(Words.Get("Wait for the copy to finish before adding more.")); return; }
            _adding = true;
            try
            {
                using var loading = Loading.Begin(this, Words.Get("Checking items to add"), delayBar: true);
                var found = await Task.Run(() =>
                {
                    var items = new List<(string Path, bool Folder, long Bytes)>();
                    var missing = new List<string>();
                    foreach (string given in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        try
                        {
                            string path = System.IO.Path.GetFullPath(given);
                            if (path.Length > 3) path = path.TrimEnd('\\');
                            var info = new FileInfo(Core.Organize.Organizer.Long(path));
                            // (a link to a folder goes as the one item it is, as from Windows' own copy)
                            if ((int)info.Attributes == -1) throw new FileNotFoundException("It is not there.");
                            bool folder = (info.Attributes & FileAttributes.Directory) != 0 && (info.Attributes & FileAttributes.ReparsePoint) == 0;
                            items.Add((path, folder, folder || (info.Attributes & FileAttributes.Directory) != 0 ? -1 : info.Length));
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                        {
                            if (missing.Count < 5) missing.Add(given + "\n" + ex.Message);
                            else if (missing.Count == 5) missing.Add("…");
                        }
                    }
                    return (items, missing);
                });
                if (_main.IsClosed) return;
                foreach (var (path, folder, bytes) in found.items)
                {
                    if (folder)
                    {
                        var tree = ToolFileSource.FindIndexed(path, null, out int[] roots);
                        if (tree != null && roots.Length == 1 && string.Equals(tree.GetPath(roots[0]), path, StringComparison.OrdinalIgnoreCase))
                        {
                            Add(Scanned(tree, roots[0], path));
                            continue;
                        }
                    }
                    Add(new Item(path, folder, bytes));
                }
                if (found.missing.Count > 0) Dialogs.Info(_main, Words.Get("Some items were not added"), string.Join("\n\n", found.missing));
            }
            finally
            {
                _adding = false;
                Picked.Refresh();
            }
        }
    }
}
