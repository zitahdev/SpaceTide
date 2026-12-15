using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// The list of picked files and folders, one for every page that does something with such a list (Copy / Move,
    /// Delete): Add, the name and size filters, the rows and their order, taking rows off, the count and Clear list,
    /// dropping and Ctrl+V.  The page keeps what is picked and says what a row is; what a person sees and does in
    /// the list is all here, so that the pages cannot come apart.
    /// </summary>
    internal partial class QueueList : UserControl
    {
        HeaderSort _sort;
        // A long list of scan results can supply its own virtual rows without building a dictionary of paths.
        internal interface IResults
        {
            int Count { get; }
            IList Filter(QueueFilters filters, HeaderSort sort, out int folders, out long bytes, out bool unknown);
            void Remove(IList selected);
        }
        internal IResults Results { get; set; }
        internal IList BatchRows => Files.SelectedItems.Count > 0 ? Files.SelectedItems : _shown;

        Func<IList> _rows = () => Array.Empty<object>();   // the page's items through the filters, in the list's order
        Func<int> _total = () => 0, _selectedFolders = () => 0;
        Action _removeSelected = () => { }, _clear = () => { };
        Func<bool> _canAdd = () => false;
        IList _shown = Array.Empty<object>();
        int _folders;
        long _knownBytes;
        bool _unknownSize, _restoring, _locked;
        string _note;

        public QueueList()
        {
            InitializeComponent();
            ToolList.RemoveOnDel(Files, TakeOff);
        }

        /// <summary>What the empty list asks for, such as "Add items to copy or move".</summary>
        public string EmptyTitle { get => EmptyHeading.Text; set => EmptyHeading.Text = value; }

        /// <summary>Add files or folders… was pressed: the page opens the picker in its own way.</summary>
        internal event Action AddRequested;
        /// <summary>Files and folders dropped on the page, or pasted there.</summary>
        internal event Action<string[]> PathsGiven;
        /// <summary>The rows, the filters or the selection changed: the page's action follows.</summary>
        internal event Action Changed;

        /// <param name="page">The page: what is dropped anywhere on it is taken.</param>
        /// <param name="columns">The name the list's column widths are kept under.</param>
        /// <param name="queue">What is picked, by path.  The page adds to it and calls <see cref="Refresh"/>, as it
        /// does once it is ready to be told of the list (<see cref="Changed"/>).</param>
        /// <param name="canAdd">False while the page works on the list: nothing can be dropped on it then.</param>
        internal void Init<T>(FrameworkElement page, string columns, Dictionary<string, T> queue, Func<T, string> path,
            Func<T, string> name, Func<T, long> bytes, Func<T, bool> folder, Func<bool> canAdd)
        {
            new GridColumns(Files, columns).Add(NameColumn, "name").Add(PathColumn, "path").Add(SizeColumn, "size")
                .Add(ContentsColumn, "contents");
            _sort = new HeaderSort(Files, (key, descending) => Sorted())
                .Column(NameColumn, "name", false).Column(SizeColumn, "size", true);
            _rows = () =>
            {
                var rules = IgnoredPaths.Current;
                if (rules.Active)
                    foreach (string key in queue.Keys.Where(rules.Hides).ToList()) queue.Remove(key);
                if (Results != null) return Results.Filter(QueueTools, _sort, out _folders, out _knownBytes, out _unknownSize);
                var rows = QueueTools.Apply(queue.Values, _sort, name, bytes);
                _folders = 0;
                _knownBytes = 0;
                _unknownSize = false;
                foreach (var row in rows)
                {
                    if (folder(row)) _folders++;
                    long size = bytes(row);
                    // (a folder no scan holds has no size until the page reads it)
                    if (size < 0) _unknownSize = true;
                    else _knownBytes += size;
                }
                return rows;
            };
            PathCopy.Attach(Files, path, TakeOff);
            _total = () => queue.Count + (Results?.Count ?? 0);
            _selectedFolders = () =>
            {
                int folders = 0;
                foreach (T row in Files.SelectedItems) if (folder(row)) folders++;
                return folders;
            };
            _removeSelected = () =>
            {
                if (Results != null) Results.Remove(Files.SelectedItems);
                else foreach (T row in Files.SelectedItems) queue.Remove(path(row));
                if (Results?.Count == 0) Results = null;
            };
            _clear = () => { Results = null; queue.Clear(); };
            _canAdd = canAdd;
            QueueTools.Changed += Refresh;
            page.AllowDrop = true;
            page.DragOver += (s, e) =>
            {
                e.Effects = _canAdd() && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            page.Drop += (s, e) =>
            {
                e.Handled = true;
                if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) PathsGiven?.Invoke(paths);
            };
        }

        internal void ResetFilters()
        {
            _sort.Set(null, false);
            QueueTools.Names.Clear();
            QueueTools.Sizes.ClearFilter();
        }

        internal QueueFilters Filters => QueueTools;
        internal int Total => _total();
        /// <summary>How many rows an action takes: those selected, or with none selected all that are shown.</summary>
        internal int BatchCount => Files.SelectedItems.Count > 0 ? Files.SelectedItems.Count : _shown.Count;
        internal int BatchFolders => Files.SelectedItems.Count > 0 ? _selectedFolders() : _folders;
        /// <summary>What the action button calls them: "3 files", "2 folders", "5 items".</summary>
        internal string BatchLabel => BatchCount == 0 ? "items" : ToolList.Items(BatchCount, BatchFolders);
        internal IEnumerable<T> Batch<T>() => BatchRows.Cast<T>();

        /// <summary>While the page works on the rows, nothing in the list can be changed.</summary>
        internal bool Locked
        {
            get => _locked;
            set
            {
                _locked = value;
                ListTools.IsEnabled = Files.IsEnabled = !value;
                ClearList.IsEnabled = !value && _total() > 0;
            }
        }

        /// <summary>Something the page adds to the count line, such as what is still to choose.</summary>
        internal string Note
        {
            set
            {
                if (_note == value) return;
                _note = value;
                if (!_locked) ShowCount();
            }
        }

        /// <summary>Shows the page's items again, after it added or took some.</summary>
        internal void Refresh()
        {
            _shown = _rows();
            Files.ItemsSource = _shown;
            bool any = _total() > 0;
            Files.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            EmptyPreview.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            Empty.Text = QueueTools.Problem ?? "No listed items match these filters.";
            Empty.Visibility = any && _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Tell();
        }

        /// <summary>Ctrl+V adds the files and folders copied in File Explorer, or the paths copied as text.</summary>
        internal bool OnKey(Key key, ModifierKeys mods, bool typing)
        {
            if (key != Key.V || mods != ModifierKeys.Control) return false;
            var paths = V.ClipboardPaths(typing);
            if (paths == null) return false;
            PathsGiven?.Invoke(paths);
            return true;
        }

        void Sorted()
        {
            // the rows are made anew in their new order: those selected stay selected
            var selected = Files.SelectedItems.Cast<object>().ToArray();
            _restoring = true;
            try
            {
                Refresh();
                foreach (var row in selected) Files.SelectedItems.Add(row);
            }
            finally { _restoring = false; }
            Tell();
        }

        void Tell()
        {
            if (_restoring || _locked) return;
            ClearList.IsEnabled = _total() > 0;
            ShowCount();
            Changed?.Invoke();
        }

        void ShowCount()
        {
            int total = _total(), selected = Files.SelectedItems.Count;
            Status.Text = total == 0 ? "" :
                $"{_shown.Count:N0} of {total:N0} shown" +
                (_knownBytes > 0 ? ", " + Format.Bytes(_knownBytes) + (_unknownSize ? " and more" : "") : "") +
                (selected > 0 ? $", {selected:N0} selected" : _shown.Count > 0 ? ", all shown items included" : "") +
                (string.IsNullOrEmpty(_note) ? "" : ". " + _note);
            Status.Visibility = Status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void TakeOff()
        {
            if (!Files.IsEnabled || Files.SelectedItems.Count == 0) return;
            _removeSelected();
            Refresh();
        }

        void Add_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke();

        void ClearList_Click(object sender, RoutedEventArgs e)
        {
            _clear();
            Refresh();
        }

        void Selection_Changed(object sender, SelectionChangedEventArgs e) => Tell();
    }
}
