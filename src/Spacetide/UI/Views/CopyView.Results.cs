using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    internal partial class CopyView
    {
        // An explicit Move is its own batch. Never silently move things that were waiting to be copied.
        internal bool OpenMove(FileTree tree, IList<int> nodes)
        {
            if (_adding || _stop != null) { _main.Toast(Words.Get("Wait for Copy / Move to finish before adding more.")); return false; }
            int version = tree.Version;
            if (Picked.Total > 0 && !Dialogs.Confirm(_main, Words.Get("Start a new move?"),
                $"Replace the {Picked.Total:N0} items on the Copy / Move list with these files? This only changes the list.",
                Words.Get("Replace list"), review: true)) return false;
            if (tree != AppState.I.Tree || tree.Version != version)
            {
                _main.Toast(Words.Get("The scan changed. Select the files again."));
                return false;
            }
            Picked.Results = null;
            _queue.Clear();
            Picked.ResetFilters();
            To.Clear();
            MoveMode.IsChecked = true;
            SortInto.Choices[0].IsChecked = true;
            InPlace.IsChecked = KeepFolders.IsChecked = false;
            MoveClash.Choices[1].IsChecked = true;
            Picked.Results = new ScanFiles(tree, nodes, _queue);
            Picked.Refresh();
            return true;
        }

        // The ranking belongs to the results page. Keep its integers, resolve paths only as rows come
        // into view or the move reads its next group. Negative keys refer to items added afterwards.
        sealed class ScanFiles : QueueList.IResults
        {
            internal readonly FileTree Tree;
            readonly int _version;
            readonly Dictionary<string, Item> _added;
            readonly Dictionary<int, Item> _visible = new Dictionary<int, Item>();
            List<int> _nodes;
            BitArray _included;

            internal ScanFiles(FileTree tree, IList<int> nodes, Dictionary<string, Item> added)
            {
                Tree = tree;
                _version = tree.Version;
                _nodes = nodes as List<int> ?? nodes.ToList();
                _added = added;
            }

            public int Count => _nodes.Count;
            internal bool Current => _version == Tree.Version;
            internal void Check()
            {
                if (_version != Tree.Version) throw new System.IO.IOException(Words.Get("The scan changed. Open the matching files again."));
            }

            internal bool ContainsPath(string path)
            {
                int node = Tree.FindByPath(path);
                if (node < 0) return false;
                if (_included == null)
                {
                    _included = new BitArray(Tree.Count);
                    foreach (int n in _nodes) _included[n] = true;
                }
                return node < _included.Length && _included[node];
            }

            internal void ExcludeIgnored()
            {
                var rules = IgnoredPaths.Current;
                if (!rules.Active) return;
                var filtered = rules.Apply(Tree);
                if (filtered == Tree) return;
                _nodes = _nodes.Where(n => filtered.Has(n, NodeFlags.Exists)).ToList();
                _included = null;
                _visible.Clear();
            }

            public void Remove(IList selected)
            {
                var removed = new BitArray(Tree.Count);
                foreach (Item item in selected)
                    if (item.Node < 0) _added.Remove(item.Path);
                    else removed[item.Node] = true;
                Remove(removed);
            }

            internal void Remove(BitArray removed)
            {
                var kept = new List<int>();
                foreach (int n in _nodes)
                    if (!removed[n]) kept.Add(n);
                _nodes = kept;
                _included = null;
                _visible.Clear();
            }

            internal Item Row(int node)
            {
                if (!_visible.TryGetValue(node, out var row))
                    _visible[node] = row = new Item(Tree.GetPath(node), false, Tree.Size[node]) { Node = node };
                return row;
            }

            public IList Filter(QueueFilters filters, HeaderSort sort, out int folders, out long bytes, out bool unknown)
            {
                var added = _added.Values.ToArray();
                IEnumerable<int> keys = added.Length == 0 ? _nodes : _nodes.Concat(Enumerable.Range(0, added.Length).Select(i => ~i));
                string Name(int n) => n < 0 ? added[~n].Name : Tree.GetName(n);
                long Size(int n) => n < 0 ? added[~n].Bytes : Tree.Size[n];
                var shown = filters.Apply(keys, sort, Name, Size);
                folders = 0;
                bytes = 0;
                unknown = false;
                foreach (int n in shown)
                {
                    if (n < 0 && added[~n].IsFolder) folders++;
                    long size = Size(n);
                    if (size < 0) unknown = true;
                    else bytes += size;
                }
                return new ScanRows(this, shown, added);
            }
        }

        sealed class ScanRows : IList
        {
            readonly ScanFiles _files;
            readonly List<int> _nodes;
            readonly Item[] _added;

            internal ScanRows(ScanFiles files, List<int> nodes, Item[] added)
            {
                _files = files;
                _nodes = nodes;
                _added = added;
            }

            public int Count => _nodes.Count;
            internal int Node(int index) => _nodes[index];
            public object this[int index]
            {
                get => Node(index) < 0 ? _added[~Node(index)] : _files.Row(Node(index));
                set => throw new NotSupportedException();
            }
            public int IndexOf(object value)
            {
                if (value is not Item item) return -1;
                if (item.Node >= 0) return _nodes.IndexOf(item.Node);
                int at = Array.IndexOf(_added, item);
                return at < 0 ? -1 : _nodes.IndexOf(~at);
            }
            public bool Contains(object value) => IndexOf(value) >= 0;
            public IEnumerator GetEnumerator()
            {
                for (int i = 0; i < Count; i++) yield return this[i];
            }
            public void CopyTo(Array array, int index)
            {
                for (int i = 0; i < Count; i++) array.SetValue(this[i], index + i);
            }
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
    }
}
