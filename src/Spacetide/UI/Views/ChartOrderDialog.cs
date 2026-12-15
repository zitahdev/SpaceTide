using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Spacetide.UI.Views
{
    static class ChartOrderDialog
    {
        public static ChartKind[] Choose(Window owner, ChartKind[] current, ChartKind selected)
        {
            var order = (ChartKind[])current.Clone();
            var window = Dialogs.NewWindow(owner, Words.Get("Arrange chart shortcuts"));
            double scale = MainWindow.UiScale;
            var body = new StackPanel { Width = Math.Min(364, SystemParameters.WorkArea.Width / scale - 76) };
            body.Children.Add(Dialogs.Header(window.Title, () => window.Close()));
            var hint = V.Text(Words.Get("Drag charts into order. The first four appear on the toolbar."), "Sub");
            hint.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(hint);

            var list = new ListBox { MaxHeight = Math.Max(96, SystemParameters.WorkArea.Height / scale - 248),
                Margin = V.Space(top: 12, bottom: 8) };
            AutomationProperties.SetName(list, Words.Get("Chart order"));
            body.Children.Add(list);
            var drag = new ChartOrderDrag(list, Orientation.Vertical, Move);
            for (int i = 0; i < order.Length; i++)
            {
                var row = new ListBoxItem();
                list.Items.Add(row);
                drag.Attach(row, i);
            }

            void Refresh(ChartKind focus)
            {
                for (int i = 0; i < order.Length; i++)
                {
                    var info = Charts.Of(order[i]);
                    var row = (ListBoxItem)list.Items[i];
                    var line = new DockPanel { Margin = V.Space(6, 4, 6, 4) };
                    bool shortcut = i < Charts.ShortcutCount;
                    if (shortcut)
                    {
                        var caption = V.Text(Words.Get("Toolbar"), "Caption");
                        DockPanel.SetDock(caption, Dock.Right);
                        line.Children.Add(caption);
                    }
                    var icon = V.Icon(info.Icon, 15, V.Res(shortcut ? "Accent" : "Text2"));
                    icon.Margin = V.Space(right: 10);
                    line.Children.Add(icon);
                    line.Children.Add(V.Text(info.Name));
                    row.Content = line;
                    row.Margin = new Thickness(0, i == Charts.ShortcutCount ? 6 : 0, 0, 0);
                    AutomationProperties.SetName(row, $"{i + 1}. {info.Name}" + (shortcut ? ", toolbar shortcut" : ""));
                }
                list.SelectedIndex = Array.IndexOf(order, focus);
                list.ScrollIntoView(list.SelectedItem);
            }

            void Move(int from, int gap)
            {
                if (from < 0) return;
                var kind = order[from];
                if (Charts.Move(order, kind, gap)) Refresh(kind);
            }

            var actions = new DockPanel();
            var moves = new StackPanel { Orientation = Orientation.Horizontal };
            var up = V.Button(Words.Get("Move up"), (s, e) => Move(list.SelectedIndex, list.SelectedIndex - 1));
            var down = V.Button(Words.Get("Move down"), (s, e) => Move(list.SelectedIndex, list.SelectedIndex + 2));
            up.Margin = V.Space(right: 6);
            moves.Children.Add(up);
            moves.Children.Add(down);
            var reset = V.Button(Words.Get("Reset order"), (s, e) => { order = Charts.ReadOrder(null); Refresh(selected); });
            DockPanel.SetDock(reset, Dock.Right);
            actions.Children.Add(reset);
            actions.Children.Add(moves);
            body.Children.Add(actions);
            list.SelectionChanged += (s, e) =>
            {
                up.IsEnabled = list.SelectedIndex > 0;
                down.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < order.Length - 1;
            };
            list.PreviewKeyDown += (s, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Alt || (e.SystemKey != Key.Up && e.SystemKey != Key.Down)) return;
                Move(list.SelectedIndex, list.SelectedIndex + (e.SystemKey == Key.Up ? -1 : 2));
                ((ListBoxItem)list.SelectedItem)?.Focus();
                e.Handled = true;
            };
            up.ToolTip = Words.Get("Move the selected chart up (Alt+Up)");
            down.ToolTip = Words.Get("Move the selected chart down (Alt+Down)");
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = V.Space(top: 18) };
            footer.Children.Add(new Button { Content = Words.Get("Cancel"), IsCancel = true, Margin = V.Space(right: 8) });
            var save = V.Button(Words.Get("Save"), (s, e) => window.DialogResult = true, "Primary");
            save.IsDefault = true;
            footer.Children.Add(save);
            body.Children.Add(footer);
            window.Content = Dialogs.Shadowed(new LayoutBorder(14) { Child = body, Background = V.Res("CardBg"), BorderBrush = V.Res("BorderBrush"),
                BorderThickness = new Thickness(1), Padding = new Thickness(20),
                Margin = new Thickness(16), LayoutTransform = new ScaleTransform(scale, scale) });
            Refresh(selected);
            window.Loaded += (s, e) => ((ListBoxItem)list.SelectedItem)?.Focus();
            return Dialogs.ShowModal(window) == true ? order : null;
        }
    }
}
