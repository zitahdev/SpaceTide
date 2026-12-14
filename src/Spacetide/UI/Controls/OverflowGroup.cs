using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Spacetide.UI.Controls
{
    /// <summary>One row of related controls, or one menu when their full widths no longer fit.</summary>
    [ContentProperty(nameof(Items))]
    public sealed class OverflowGroup : Panel
    {
        readonly StackPanel _row = new StackPanel { Orientation = Orientation.Horizontal };
        internal readonly Button More = new Button { Visibility = Visibility.Collapsed };
        public UIElementCollection Items => _row.Children;
        public string Label { get => (string)More.Content; set => More.Content = value; }
        public string MenuTip { get => (string)More.ToolTip; set => More.ToolTip = value; }
        public double ReserveWidth { get; set; }
        internal Action<ItemCollection> FillMenu;

        public OverflowGroup()
        {
            VerticalAlignment = VerticalAlignment.Center;
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
            More.SetResourceReference(Button.ContentTemplateProperty, "DropdownLabel");
            More.SetResourceReference(MinHeightProperty, "FieldHeight");
            More.Click += Open;
            Children.Add(_row);
            Children.Add(More);
        }

        protected override Size MeasureOverride(Size available)
        {
            // Hidden still measures, including when the choices, text or theme change while compact.
            _row.Measure(new Size(double.PositiveInfinity, available.Height));
            bool compact = _row.DesiredSize.Width + ReserveWidth > available.Width;
            if (compact != (More.Visibility == Visibility.Visible))
            {
                bool focused = IsKeyboardFocusWithin;
                _row.Visibility = compact ? Visibility.Hidden : Visibility.Visible;
                More.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
                if (!compact && More.ContextMenu?.IsOpen == true) More.ContextMenu.IsOpen = false;
                if (focused) Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsVisible || IsKeyboardFocusWithin) return;
                    if (More.IsVisible) More.Focus();
                    else _row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                }), DispatcherPriority.Input);
            }
            if (!compact) return _row.DesiredSize;
            More.Measure(available);
            return More.DesiredSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (More.Visibility == Visibility.Visible) More.Arrange(new Rect(More.DesiredSize));
            else _row.Arrange(new Rect(finalSize));
            return finalSize;
        }

        void Open(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = More, Placement = PlacementMode.Bottom };
            if (FillMenu != null) FillMenu(menu.Items);
            else
            {
                // Rebuild from the live radio groups. The same Checked handlers apply either way.
                foreach (Picker picker in Items)
                {
                    if (picker.Visibility != Visibility.Visible) continue;
                    var group = new MenuItem { Header = picker.Caption, IsEnabled = picker.IsEnabled, ToolTip = picker.ToolTip };
                    foreach (var choice in picker.Choices)
                    {
                        if (choice.Visibility != Visibility.Visible) continue;
                        var item = new MenuItem { Header = choice.Content, IsEnabled = choice.IsEnabled,
                            IsCheckable = true, IsChecked = choice.IsChecked == true, ToolTip = choice.ToolTip };
                        item.Click += (s, args) => choice.IsChecked = true;
                        group.Items.Add(item);
                        if (item.IsChecked) group.Header = $"{picker.Caption} ({choice.Content})";
                    }
                    menu.Items.Add(group);
                }
            }
            More.ContextMenu = menu;
            menu.Closed += (s, args) => { if (More.ContextMenu == menu) More.ContextMenu = null; };
            ButtonMenu.Open(menu);
        }
    }
}
