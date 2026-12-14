using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    /// <summary>The name and size filters for lists of picked items in Copy / Move and Delete.</summary>
    public sealed class QueueFilters : Grid
    {
        internal readonly SearchBox Names = new SearchBox { Style = V.StyleOf("ListedNames") };
        internal readonly SizePicker Sizes = new SizePicker { Margin = V.Space(left: 8) };
        internal event Action Changed;
        internal string Problem { get; private set; }

        public QueueFilters()
        {
            Margin = V.Space(left: 12);
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SetColumn(Sizes, 1);
            Children.Add(Names);
            Children.Add(Sizes);
            Names.FilterChanged += (s, e) => Changed?.Invoke();
            Sizes.Changed += (s, e) => Changed?.Invoke();
        }

        internal List<T> Apply<T>(Dictionary<string, T> queue, HeaderSort sort, Func<T, string> name, Func<T, long> bytes)
        {
            var filter = Names.ReadFilter(allWords: true, wildcards: true);
            Problem = Sizes.TryRange(out long min, out long max) ? filter.Problem : SizePicker.InvalidSize;
            if (Problem != null) return new List<T>();

            bool byName = !string.IsNullOrWhiteSpace(Names.Text), bySize = Sizes.FilterLabel != null;
            List<T> rows;
            if (!byName && !bySize) rows = queue.Values.ToList();
            else
            {
                rows = new List<T>();
                foreach (var item in queue.Values)
                {
                    // A folder without a measured size (-1) stays listed until a size is requested.
                    if (bySize)
                    {
                        long length = bytes(item);
                        if (length < min || length > max) continue;
                    }
                    if (!byName || filter.Matches(name(item))) rows.Add(item);
                    if (filter.Problem == null) continue;
                    Problem = filter.Problem;
                    return new List<T>();
                }
            }
            if (sort.Key == null || rows.Count < 2) return rows;
            var order = Enumerable.Range(0, rows.Count).ToArray();
            bool size = sort.Key == "size", descending = sort.Descending;
            ParallelSort.Sort(order, (a, b) =>
            {
                int cmp = size ? bytes(rows[a]).CompareTo(bytes(rows[b])) :
                    Core.Organize.Organizer.LogicalComparer.Instance.Compare(name(rows[a]), name(rows[b]));
                return cmp == 0 ? a.CompareTo(b) : descending ? -cmp : cmp;
            });
            return order.Select(i => rows[i]).ToList();
        }
    }
}
