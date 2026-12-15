using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    public sealed class ResultPager : Grid
    {
        internal readonly Button Previous, Next;
        internal readonly TextBlock Range;
        internal event Action<int> Turn;

        public ResultPager()
        {
            Visibility = Visibility.Collapsed;
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Center;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Previous = V.Button(Words.Get("Previous"), (s, e) => Turn?.Invoke(-1));
            Next = V.Button(Words.Get("Next"), (s, e) => Turn?.Invoke(1));
            Previous.Margin = V.Space(left: 10);
            Next.Margin = V.Space(left: 4);
            Range = V.Text("", "Caption");
            Range.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(Previous, 1);
            SetColumn(Next, 2);
            Children.Add(Range);
            Children.Add(Previous);
            Children.Add(Next);
        }

        internal int Update(int offset, int size, int total)
        {
            int end = offset + Math.Min(size, total - offset);
            Update(total > size ? $"{offset + 1:N0}–{end:N0} of {total:N0}" : null, offset > 0, end < total);
            return end;
        }

        // History and recovery can tell whether another page exists without reading every record.
        internal void Update(string label, bool previous, bool next)
        {
            // A short history can keep its count without showing two disabled buttons.
            bool paged = previous || next;
            Visibility = paged || !string.IsNullOrEmpty(label) ? Visibility.Visible : Visibility.Collapsed;
            if (paged != (Previous.Visibility == Visibility.Visible))
                Previous.Visibility = Next.Visibility = paged ? Visibility.Visible : Visibility.Collapsed;
            bool fromPrevious = Previous.IsKeyboardFocused, fromNext = Next.IsKeyboardFocused;
            Previous.IsEnabled = previous;
            Next.IsEnabled = next;
            if (fromPrevious && !previous && next) Next.Focus();
            if (fromNext && !next && previous) Previous.Focus();
            Range.ToolTip = Range.Text = label ?? "";
        }

        // The bounded first search can choose a different order for ties. Keep its rows
        // when the full ordering arrives so paging never repeats or drops a tied result.
        internal static void KeepFirst(List<int> first, List<int> all)
        {
            var shown = new HashSet<int>(first);
            all.RemoveAll(shown.Contains);
            all.InsertRange(0, first);
        }
    }
}
