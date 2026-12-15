using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    // The rows of the list and their check boxes. A check box marks the row for the items to add; the selection
    // is only where the keyboard is, so opening folders and turning pages keeps every mark.
    internal sealed partial class FindFilesDialog
    {
        internal readonly struct Pick
        {
            internal readonly FileTree Tree;
            internal readonly int Node, Version;
            internal readonly string Path;

            internal Pick(FileTree tree, int node, int version)
            {
                Tree = tree;
                Node = node;
                Version = version;
                Path = tree.GetPath(node);
            }

            internal bool Current => Tree.Version == Version && Tree.IsAlive(Node);
        }

        sealed class Row : INotifyPropertyChanged
        {
            readonly FindFilesDialog _owner;
            readonly DiskItem _disk;
            readonly bool _withLocation;
            bool _marked;
            internal readonly Pick Item;   // its Tree is null for a row read from the disk
            internal readonly string Restriction;

            internal bool Scanned => Item.Tree != null;
            public string Path => Scanned ? Item.Path : _disk.Path;
            public string Name => Scanned ? Item.Tree.GetName(Item.Node) : _disk.Name;
            public bool IsFolder => Scanned ? Item.Tree.IsDir(Item.Node) : _disk.Folder;
            internal bool IsDrive => Scanned ? ScanSet.IsDriveRoot(Item.Path) : _disk.Drive;
            public string Size => Scanned ? Format.Bytes(Item.Tree.Size[Item.Node]) :
                _disk.Bytes < 0 ? "" : Format.Bytes(_disk.Bytes) + (_disk.Drive ? " free" : "");
            public ItemSymbol Icon => Scanned ? ItemSymbol.For(Item.Tree, Item.Node, Item.Path) : ItemSymbol.ForPath(_disk.Path, _disk.Folder);
            public string ProtectionReason { get; }
            public string MarkName => "Add " + Name;
            public bool CanMark { get; private set; }
            public string Note { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;

            /// <summary>Among search results, the folder the item is in. In an open folder, what each subfolder holds.</summary>
            public string Where
            {
                get
                {
                    if (!Scanned) return "";
                    var tree = Item.Tree;
                    if (_withLocation)
                    {
                        // Below the open folder the part of the path they all share is left out.
                        string parent = tree.GetPath(tree.Parent[Item.Node]), at = _owner._at;
                        if (at == null) return parent;
                        if (SamePath(parent, at)) return "This folder";
                        string prefix = at.TrimEnd('\\') + "\\";
                        return parent.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? parent.Substring(prefix.Length) : parent;
                    }
                    if (!tree.IsDir(Item.Node)) return "";
                    return Counted(tree.Files[Item.Node], "file", "files") + ", " + Counted(tree.Dirs[Item.Node], "folder", "folders");
                }
            }

            public string WhereTip => Scanned && _withLocation ? Item.Tree.GetPath(Item.Tree.Parent[Item.Node]) : Where;

            /// <summary>Set by the row's check box.</summary>
            public bool Marked
            {
                get => _marked;
                set => _owner.MarkFrom(this, value);
            }

            internal Row(FindFilesDialog owner, Pick item, string restriction, bool withLocation)
            {
                _owner = owner;
                Item = item;
                _withLocation = withLocation;
                Restriction = restriction;
                ProtectionReason = Reason(owner._rename, IsDrive, restriction);
            }

            internal Row(FindFilesDialog owner, DiskItem item, string restriction)
            {
                _owner = owner;
                _disk = item;
                Restriction = restriction;
                ProtectionReason = Reason(owner._rename, item.Drive, restriction);
            }

            internal void Update(bool marked, bool canMark, string note)
            {
                _marked = marked;
                CanMark = canMark;
                Note = note;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
            }
        }

        static string Reason(bool rename, bool drive, string restriction) => restriction == null ? null :
            (!rename ? "SpaceTide can't delete this item.\n" : drive ? "SpaceTide can't rename this drive.\n" :
                "SpaceTide can't rename this folder.\n") + restriction;

        static string Counted(long count, string one, string many) => count == 1 ? "1 " + one : $"{count:N0} {many}";

        readonly CheckBox _markAll = new CheckBox { Focusable = false, VerticalAlignment = VerticalAlignment.Center, ToolTip = Words.Get("Mark every item on this page") };
        GridViewColumn _where;
        bool _allMarked;

        Row NewRow(Pick item)
        {
            string restriction = null;
            if (_copy) restriction = null;   // a copy takes nothing away
            else if (!_rename) Safety.CanDelete(item.Tree, item.Node, item.Path, out restriction);
            else if (item.Tree.IsDir(item.Node)) restriction = RenameView.FolderRestriction(item.Tree, item.Node, item.Path, _renameFolderRestriction);
            return new Row(this, item, restriction, _searching);
        }

        // Without a scan only the path can be judged here. Rename and Delete check each item again when it is added.
        Row NewRow(DiskItem item) => new Row(this, item, DiskRestriction(item.Path, item.Folder));

        string DiskRestriction(string path, bool folder) => !folder || _copy ? null : _rename ? _renameFolderRestriction(path) :
            ScanSet.IsDriveRoot(path) ? "A whole drive can't be deleted. Open it to choose the items inside." : IgnoredPaths.Current.Block(path, true);

        void SetRows(List<Row> rows)
        {
            _files.ItemsSource = rows;
            UpdateRows();
        }

        // What among the items to add brings this row in with it, or null: a folder above it, or search results
        // taken whole. member: the row is itself one of those results.
        Entry Covering(Row row, out bool member)
        {
            member = false;
            int depth = 0;
            if (row.Scanned && ReferenceEquals(row.Item.Tree, _tree))
            {
                if (_byNode.Count == 0 && _batches.Count == 0) return null;
                var tree = _tree;
                foreach (var batch in _batches)
                    if (batch.Holds(row.Item.Node))
                    {
                        member = true;
                        return batch;
                    }
                for (int n = tree.Parent[row.Item.Node]; n >= 0; n = n == tree.Root ? -1 : tree.Parent[n])
                {
                    depth++;
                    if (tree.Has(n, NodeFlags.Junction)) return null;   // nothing is taken through a linked folder
                    if (_byNode.TryGetValue(n, out var entry) && Covers(entry, row.IsFolder, depth)) return entry;
                    foreach (var batch in _batches)
                        if (batch.HasFolders && batch.Holds(n) && Covers(batch, row.IsFolder, depth)) return batch;
                }
                return null;
            }
            if (_folderEntries == 0) return null;
            for (string parent = ParentOf(row.Path); parent != null; parent = ParentOf(parent))
            {
                depth++;
                if (_byPath.TryGetValue(parent, out var entry) && entry.IsFolder && Covers(entry, row.IsFolder, depth)) return entry;
            }
            return null;
        }

        bool Covers(Entry folder, bool isFolder, int depth) => !_rename ? folder.Blocked == null && !folder.Listed :
            (isFolder ? _rule.HasFlag(FolderUse.Folders) : _rule.HasFlag(FolderUse.Files)) && (depth == 1 || _rule.HasFlag(FolderUse.Deep));

        // Covered: the row is not among the items to add itself, but a folder there brings it in.
        (bool Marked, bool CanMark, string Note, bool Covered) StateOf(Row row)
        {
            string path = row.Path;
            bool listed = _already.Contains(path);
            bool own = _byPath.ContainsKey(path);
            if (!_rename)
            {
                if (own) return (true, true, null, false);
                if (listed) return (false, false, "Already in list", false);
                var folder = Covering(row, out bool found);
                if (folder != null && !found) return (true, false, "Included with " + folder.Name, true);
                if (row.Restriction != null) return (false, false, row.IsDrive ? "Open to choose items" : "Protected", false);
                // One of the search results taken whole: it can be left out of them.
                return found ? (!_excluded.Contains(path), true, null, true) : (false, true, null, false);
            }
            bool contentsOnly = row.IsFolder && (listed || row.Restriction != null);
            if (own) return (true, true, contentsOnly ? "Contents only" : null, false);
            var by = Covering(row, out bool member);
            if (member)
            {
                if (listed && !row.IsFolder) return (false, false, "Already in list", false);
                return (!_excluded.Contains(path), true, contentsOnly ? "Contents only" : null, true);
            }
            if (contentsOnly || listed) by = null;
            if (by != null)
            {
                bool skipped = _excluded.Contains(path);
                return (!skipped, true, (skipped ? "Skipped from " : "Included with ") + by.Name, true);
            }
            if (listed) return (false, row.IsFolder, "Already in list", false);
            return (false, true, contentsOnly ? "Contents only" : null, false);
        }

        void UpdateRows()
        {
            if (_compact) return;   // the prompt for dropped items has no list to find in
            int marked = 0, markable = 0;
            foreach (Row row in _files.Items)
            {
                var (on, can, note, _) = StateOf(row);
                row.Update(on, can, note);
                if (!can) continue;
                markable++;
                if (on) marked++;
            }
            _allMarked = markable > 0 && marked == markable;
            _markAll.IsEnabled = markable > 0;
            _markAll.IsChecked = _allMarked ? true : marked == 0 ? false : (bool?)null;
            if (_hereRow == null)
            {
                _addHere.Visibility = Visibility.Collapsed;
                return;
            }
            var here = StateOf(_hereRow);
            _hereRow.Update(here.Marked, here.CanMark, here.Note);
            _addHere.Visibility = Visibility.Visible;
            _addHere.IsChecked = here.Marked;
            _addHere.IsEnabled = here.CanMark;
            _addHere.ToolTip = _hereRow.ProtectionReason ?? here.Note ?? (_rename
                ? "Add the open folder. Then choose whether its name, its files or its folders are renamed."
                : "Add the open folder with everything inside it.");
        }

        // From a row's own check box or the Space key: when that row is one of several selected, they all follow.
        void MarkFrom(Row row, bool mark)
        {
            if (_files.SelectedItems.Count > 1 && _files.SelectedItems.Contains(row)) Mark(_files.SelectedItems.Cast<Row>().ToArray(), mark);
            else Mark(new[] { row }, mark);
        }

        void Mark(IReadOnlyList<Row> rows, bool mark)
        {
            foreach (var row in rows)
            {
                var state = StateOf(row);
                if (!state.CanMark || state.Marked == mark) continue;
                string path = row.Path;
                if (_byPath.ContainsKey(path)) Remove(path);
                else if (!state.Covered) Add(row);
                else if (mark) _excluded.Remove(path);
                else _excluded.Add(path);   // it comes in with a folder: leave this one out
            }
            BasketChanged();
        }

        GridColumns BuildColumns()
        {
            _files.ItemContainerStyle = new Style(typeof(ListViewItem), (Style)Application.Current.FindResource(typeof(ListViewItem)))
            {
                Setters = { new Setter(FrameworkElement.HeightProperty, 32d) }
            };
            _files.PreviewKeyDown += ListKey;
            _files.MouseDoubleClick += ListDoubleClick;
            AutomationProperties.SetName(_files, Words.Get("Files and folders"));
            AutomationProperties.SetName(_markAll, Words.Get("Mark every item on this page"));
            _markAll.Click += (s, e) => Mark(_files.Items.Cast<Row>().ToArray(), !_allMarked);
            var grid = new GridView { AllowsColumnReorder = false };
            FrameworkElementFactory Label(string property, bool once = true, string style = null, string tip = null)
            {
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new Binding(property) { Mode = once ? BindingMode.OneTime : BindingMode.OneWay });
                text.SetBinding(FrameworkElement.ToolTipProperty, tip != null ? new Binding(tip) { Mode = BindingMode.OneTime }
                    : new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self });
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                if (style != null) text.SetResourceReference(FrameworkElement.StyleProperty, style);
                return text;
            }
            GridViewColumn Column(object title, double width, FrameworkElementFactory cell)
            {
                var column = new GridViewColumn { Header = title, Width = width, CellTemplate = new DataTemplate { VisualTree = cell } };
                grid.Columns.Add(column);
                return column;
            }

            var box = new FrameworkElementFactory(typeof(CheckBox));
            box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Row.Marked)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            box.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(Row.CanMark)));
            box.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(Row.MarkName)) { Mode = BindingMode.OneTime });
            box.SetValue(UIElement.FocusableProperty, false);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            Column(_markAll, 38, box);

            var icon = new FrameworkElementFactory(typeof(ItemIcon));
            icon.SetBinding(ItemIcon.SymbolProperty, new Binding(nameof(Row.Icon)) { Mode = BindingMode.OneTime });
            icon.SetBinding(ItemIcon.ProtectionReasonProperty, new Binding(nameof(Row.ProtectionReason)) { Mode = BindingMode.OneTime });
            icon.SetValue(FrameworkElement.MarginProperty, V.Space(right: 4));
            icon.SetValue(DockPanel.DockProperty, Dock.Left);
            var chevron = new FrameworkElementFactory(typeof(Path));
            chevron.SetValue(Path.DataProperty, Visuals.Icon("IcChevronRight"));
            chevron.SetValue(FrameworkElement.WidthProperty, 12d);
            chevron.SetValue(FrameworkElement.HeightProperty, 12d);
            chevron.SetValue(Shape.StretchProperty, System.Windows.Media.Stretch.Uniform);
            chevron.SetResourceReference(Shape.FillProperty, "Text2");
            var open = new FrameworkElementFactory(typeof(Button));
            open.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            open.SetValue(FrameworkElement.WidthProperty, 26d);
            open.SetValue(FrameworkElement.HeightProperty, 26d);
            open.SetValue(UIElement.FocusableProperty, false);
            open.SetValue(FrameworkElement.ToolTipProperty, "Open folder");
            open.SetValue(DockPanel.DockProperty, Dock.Right);
            open.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(Row.Name)) { Mode = BindingMode.OneTime, StringFormat = "Open {0}" });
            open.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Row.IsFolder)) { Mode = BindingMode.OneTime, Converter = new BooleanToVisibilityConverter() });
            open.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OpenRow_Click));
            open.AppendChild(chevron);
            var name = new FrameworkElementFactory(typeof(DockPanel));
            name.AppendChild(icon);
            name.AppendChild(open);
            name.AppendChild(Label(nameof(Row.Name)));

            var title = Column(Words.Get("Name"), 250, name);
            var size = Column("Size", 96, Label(nameof(Row.Size)));
            _where = Column("Contains", 170, Label(nameof(Row.Where), tip: nameof(Row.WhereTip)));
            var status = Column("Status", 130, Label(nameof(Row.Note), once: false, style: "Caption"));
            _files.View = grid;
            return new GridColumns(_files, "file-picker")
                .Add(title, "name", min: 150).Add(size, "size", min: 68).Add(_where, "folder", min: 110).Add(status, "status", min: 100);
        }
    }
}
