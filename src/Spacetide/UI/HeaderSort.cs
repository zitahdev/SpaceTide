using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace Spacetide.UI
{
    /// <summary>
    /// Click a list's column header to sort by it, click it again to reverse; the header in use carries an arrow.
    /// The page does the sorting itself (it knows its rows); this only keeps track of which column and which way.
    /// </summary>
    public sealed class HeaderSort
    {
        const string Down = "  ▼", Up = "  ▲";
        readonly Action<string, bool> _apply;
        readonly Dictionary<GridViewColumn, (string Key, bool DescendingFirst)> _columns = new Dictionary<GridViewColumn, (string, bool)>();

        /// <summary>The column sorted by; null while the page's own order applies.</summary>
        public string Key { get; private set; }
        public bool Descending { get; private set; }

        /// <param name="apply">Called with the column's key and the direction after each click.</param>
        public HeaderSort(ListView list, Action<string, bool> apply)
        {
            _apply = apply;
            list.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnClick));
        }

        /// <param name="descendingFirst">Sizes, counts and dates start with the largest or newest; names start with A.</param>
        public HeaderSort Column(GridViewColumn column, string key, bool descendingFirst)
        {
            _columns[column] = (key, descendingFirst);
            return this;
        }

        internal bool IsSortedBy(GridViewColumn column) => _columns.TryGetValue(column, out var c) && c.Key == Key;

        internal bool HasKey(string key)
        {
            foreach (var c in _columns.Values)
                if (c.Key == key) return true;
            return false;
        }

        /// <summary>Sets the order without a click (a page's own sort switch, or the order it starts in).</summary>
        public void Set(string key, bool descending)
        {
            Key = key;
            Descending = descending;
            UpdateHeaders();
        }

        void OnClick(object sender, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is GridViewColumnHeader h) || h.Column == null || !_columns.TryGetValue(h.Column, out var c)) return;
            if (Key == c.Key) Descending = !Descending;
            else
            {
                Key = c.Key;
                Descending = c.DescendingFirst;
            }
            UpdateHeaders();
            _apply(Key, Descending);
            e.Handled = true;
        }

        /// <summary>Puts the arrow on the header in use (also after the page renamed a header).</summary>
        public void UpdateHeaders()
        {
            foreach (var kv in _columns)
            {
                string title = Title(kv.Key);
                kv.Key.Header = kv.Value.Key == Key && title.Length > 0 ? title + (Descending ? Down : Up) : title;
            }
        }

        /// <summary>A column's header without the arrow.</summary>
        public static string Title(GridViewColumn column) => (column.Header as string ?? "").Replace(Down, "").Replace(Up, "");
    }
}
