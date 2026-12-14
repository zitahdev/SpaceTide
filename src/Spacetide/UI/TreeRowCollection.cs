using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using Spacetide.Core;
using System.ComponentModel;

namespace Spacetide.UI
{
    // Expansion stores node IDs and depths. The list asks for rows as they scroll into view.
    internal sealed class TreeRowCollection : IList, IReadOnlyList<TreeRow>, INotifyCollectionChanged, INotifyPropertyChanged
    {
        internal struct Entry
        {
            public int Node, Depth;
            public bool Expanded;
            public TreeRow Row;
        }

        List<Entry> _entries = new List<Entry>();
        readonly Func<int, int, TreeRow> _make;
        internal TreeRowCollection(Func<int, int, TreeRow> make) { _make = make; }
        public int Count => _entries.Count;
        internal IReadOnlyList<Entry> Entries => _entries;
        public TreeRow this[int index]
        {
            get
            {
                var entry = _entries[index];
                if (entry.Row == null)
                {
                    entry.Row = _make(entry.Node, entry.Depth);
                    if (entry.Expanded) entry.Row.IsExpanded = true;
                    _entries[index] = entry;
                }
                entry.Row.Position = index;
                return entry.Row;
            }
        }

        internal int IndexOfNode(int node)
        {
            for (int i = 0; i < Count; i++) if (_entries[i].Node == node) return i;
            return -1;
        }

        public int IndexOf(TreeRow row)
        {
            if (row == null) return -1;
            int pos = row.Position;
            if (pos < Count && _entries[pos].Row == row) return pos;
            pos = IndexOfNode(row.Node);
            if (pos < 0 || _entries[pos].Row != row) return -1;
            row.Position = pos;
            return pos;
        }

        public void Add(TreeRow row)
        {
            row.Position = Count;
            _entries.Add(new Entry { Node = row.Node, Depth = row.Depth, Row = row });
            Changed(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, row, row.Position));
        }

        internal void InsertChildren(int at, int[] children, int start, int count, int depth)
        {
            // Append directly when this folder is last. When inserting between siblings shift the tail once.
            if (at == Count)
            {
                if (Count + count > _entries.Capacity)
                    _entries.Capacity = Math.Max(Count + count, Math.Max(4, _entries.Capacity * 2));
                for (int i = start; i < start + count; i++)
                    _entries.Add(new Entry { Node = children[i], Depth = depth });
            }
            else
            {
                var entries = new Entry[count];
                for (int i = 0; i < count; i++)
                    entries[i] = new Entry { Node = children[start + i], Depth = depth };
                _entries.InsertRange(at, entries);
            }
            if (count == 1) Changed(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, this[at], at));
            else Reset();
        }

        internal void InsertChildren(int at, NativeArray<int> children, int start, int count, int depth)
        {
            if (at == Count)
            {
                if (Count + count > _entries.Capacity)
                    _entries.Capacity = Math.Max(Count + count, Math.Max(4, _entries.Capacity * 2));
                for (int i = start; i < start + count; i++)
                    _entries.Add(new Entry { Node = children[i], Depth = depth });
            }
            else
            {
                var entries = new Entry[count];
                for (int i = 0; i < count; i++)
                    entries[i] = new Entry { Node = children[start + i], Depth = depth };
                _entries.InsertRange(at, entries);
            }
            if (count == 1) Changed(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, this[at], at));
            else Reset();
        }

        internal void RemoveChildren(int at, int parentDepth, int directChildren)
        {
            // An open folder spans at least its immediate children, even with nested folders open.
            int end = at + directChildren;
            while (end < Count && _entries[end].Depth > parentDepth) end++;
            int count = end - at;
            if (count == 0) return;
            var change = count == 1 ? new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, this[at], at) :
                new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset);
            _entries.RemoveRange(at, count);
            Changed(change);
        }

        public void Clear() { _entries.Clear(); Reset(); }
        internal void Replace(List<Entry> entries) { _entries = entries; Reset(); }
        void Reset() => Changed(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        void Changed(NotifyCollectionChangedEventArgs args)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            CollectionChanged?.Invoke(this, args);
        }
        public event NotifyCollectionChangedEventHandler CollectionChanged;
        public event PropertyChangedEventHandler PropertyChanged;
        public IEnumerator<TreeRow> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        bool IList.IsReadOnly => true;
        bool IList.IsFixedSize => false;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        object IList.this[int i] { get => this[i]; set => throw new NotSupportedException(); }
        int IList.IndexOf(object row) => IndexOf(row as TreeRow);
        bool IList.Contains(object row) => IndexOf(row as TreeRow) >= 0;
        void ICollection.CopyTo(Array dest, int at) { foreach (var row in this) dest.SetValue(row, at++); }
        int IList.Add(object row) => throw new NotSupportedException();
        void IList.Insert(int at, object row) => throw new NotSupportedException();
        void IList.Remove(object row) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        void IList.RemoveAt(int at) => throw new NotSupportedException();
    }
}
