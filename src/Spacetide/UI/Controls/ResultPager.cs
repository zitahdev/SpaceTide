using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    public sealed class ResultPager : Grid
    {
        readonly Button _previous, _next;
        readonly TextBlock _range;
        internal event Action<int> Turn;

        public ResultPager()
        {
            Visibility = Visibility.Collapsed;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _previous = V.Button("Previous", (s, e) => Turn?.Invoke(-1));
            _next = V.Button("Next", (s, e) => Turn?.Invoke(1));
            _next.Margin = V.Space(left: 4);
            _range = V.Text("", "Caption");
            _range.Margin = V.Space(right: 10);
            _range.VerticalAlignment = VerticalAlignment.Center;
            _range.TextTrimming = TextTrimming.CharacterEllipsis;
            _range.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = _range });
            SetColumn(_previous, 1);
            SetColumn(_next, 2);
            Children.Add(_range);
            Children.Add(_previous);
            Children.Add(_next);
        }

        internal void Update(int offset, int size, int total)
        {
            Visibility = total > size ? Visibility.Visible : Visibility.Collapsed;
            int end = offset + Math.Min(size, total - offset);
            bool fromPrevious = _previous.IsKeyboardFocused, fromNext = _next.IsKeyboardFocused;
            _previous.IsEnabled = offset > 0;
            _next.IsEnabled = end < total;
            if (fromPrevious && !_previous.IsEnabled) _next.Focus();
            if (fromNext && !_next.IsEnabled) _previous.Focus();
            if (total > size) _range.Text = $"{offset + 1:N0}–{end:N0} of {total:N0}";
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
