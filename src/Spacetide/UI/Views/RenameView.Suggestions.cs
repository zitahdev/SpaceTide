using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.UI.Controls;
using PartKind = Spacetide.Core.Organize.Organizer.CompiledTemplate.PartKind;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
        VariableSuggestions _suggestions;

        // Keep input and undo in the text box. The popup never takes keyboard focus.
        sealed class VariableSuggestions
        {
            readonly TextBox _box;
            readonly Popup _popup;
            readonly ListBox _list = new ListBox { Focusable = false, MaxHeight = 220 };
            readonly TextBlock _hint = V.Text("", "Caption");
            Window _owner;
            int _start, _end;
            bool _queued;
#if TESTS
            internal Popup Popup => _popup;
            internal ListBox Choices => _list;
#endif

            public VariableSuggestions(TextBox box)
            {
                _box = box;
                ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
                AutomationProperties.SetName(_list, Words.Get("Matching rename variables"));
                _hint.Margin = V.Space(8, 6, 8, 3);
                var card = new Border { Style = V.StyleOf("Card"), Padding = new Thickness(5), Width = 522,
                    Child = new StackPanel { Children = { _list, _hint } } };
                card.SetResourceReference(Border.BackgroundProperty, "Elevated");
                _popup = new MenuPopup { PlacementTarget = box, AllowsTransparency = true,
                    StaysOpen = true, Focusable = false, Child = new Border { Padding = new Thickness(0, ButtonMenu.Gap, 0, ButtonMenu.Gap), Child = card } };
                box.TextChanged += (s, e) => Schedule();
                box.SelectionChanged += (s, e) => Schedule();
                box.PreviewKeyDown += (s, e) =>
                {
                    if (Keyboard.Modifiers == ModifierKeys.None && Handle(e.Key)) e.Handled = true;
                };
                box.LostKeyboardFocus += (s, e) => Close();
                box.IsVisibleChanged += (s, e) => { if (!box.IsVisible) Close(); };
                box.Unloaded += (s, e) => Close();
            }

            void Schedule()
            {
                if (_queued || !_box.IsKeyboardFocused) return;
                _queued = true;
                _box.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_queued) return;
                    _queued = false;
                    Refresh();
                }), DispatcherPriority.Input);
            }

            void Dismiss(object sender, EventArgs e) => Close();

            public void Close()
            {
                _queued = false;
                _popup.IsOpen = false;
                if (_owner == null) return;
                _owner.Deactivated -= Dismiss;
                _owner.LocationChanged -= Dismiss;
                _owner.SizeChanged -= Dismiss;
                _owner = null;
            }

            // An escaped {{ is literal, and the caret may be in the middle of a saved template.
            void Refresh()
            {
                string text = _box.Text;
                int caret = _box.CaretIndex;
                int open = -1;
                if (_box.IsKeyboardFocused && _box.IsVisible && _box.SelectionLength == 0)
                    for (int i = 0; i < caret; i++)
                    {
                        if (text[i] == '}') open = -1;
                        else if (text[i] == '{')
                        {
                            if (i + 1 < caret && text[i + 1] == '{') i++;
                            else open = i;
                        }
                    }
                if (open < 0) { Close(); return; }

                _start = open;
                _end = caret;
                int next = text.IndexOfAny(new[] { '{', '}' }, caret);
                if (next >= 0 && text[next] == '}') _end = next + 1;
                string query = text.Substring(open + 1, caret - open - 1).TrimStart();
                int colon = query.IndexOf(':');
                _list.Items.Clear();
                if (colon >= 0)
                {
                    string key = query.Substring(0, colon).TrimEnd();
                    string prefix = query.Substring(colon + 1);
                    switch (key.ToLowerInvariant())
                    {
                        case "date": case "created": case "taken": case "date modified": case "date created":
                        case "date taken": case "date taken or modified":
                            foreach (var (format, value) in DateFormats)
                                if (format.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Add(key + ":" + format, "", value);
                            break;
                        case "n": case "number": case "folder number": case "track": case "track number":
                            for (int i = 1; i <= 9; i++)
                                if (i.ToString().StartsWith(prefix, StringComparison.Ordinal)) Add(key + ":" + i, "Minimum digits", "1".PadLeft(i, '0'));
                            break;
                    }
                }
                else
                {
                    // Prefer token prefixes, then matches like "taken" within "date taken".
                    for (int pass = 0; pass <= 1; pass++)
                        foreach (PartKind kind in Enum.GetValues(typeof(PartKind)))
                        {
                            if (kind == PartKind.Literal) continue;
                            var (key, label, example) = Variable(kind);
                            bool prefix = key.StartsWith(query, StringComparison.OrdinalIgnoreCase);
                            if (prefix != (pass == 0)) continue;
                            if (!prefix && key.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                                label.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            string format = "";
                            if (_end > caret && kind is PartKind.Date or PartKind.Created or PartKind.Taken or PartKind.TakenOrModified or
                                PartKind.Number or PartKind.FolderNumber or PartKind.Track)
                            {
                                int suffix = text.IndexOf(':', caret, _end - caret);
                                if (suffix >= 0) format = text.Substring(suffix, _end - suffix - 1);
                            }
                            Add(key + format, label, example);
                        }
                }
                bool any = _list.Items.Count > 0;
                _hint.Text = any ? Words.Get("↑ ↓  Select      Tab or Enter  Insert      Esc  Close") :
                    colon < 0 ? Words.Get("No matching variable. Try name, number or date.") : "No matching preset. You can finish your own format with }.";
                _list.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                if (any) _list.SelectedIndex = 0;
                if (_owner == null && Window.GetWindow(_box) is Window owner)
                {
                    _owner = owner;
                    owner.Deactivated += Dismiss;
                    owner.LocationChanged += Dismiss;
                    owner.SizeChanged += Dismiss;
                }
                _popup.IsOpen = true;
                if (any) _list.ScrollIntoView(_list.SelectedItem);
            }

            void Add(string key, string label, string value)
            {
                string token = "{" + key + "}";
                var sample = V.Text(value, brush: V.Res("Accent2"));
                DockPanel.SetDock(sample, Dock.Right);
                var name = V.Text(token, weight: FontWeights.SemiBold);
                name.Margin = V.Space(right: 12);
                var description = V.Text(label, "Caption");
                description.Margin = V.Space(right: 8);
                var item = new ListBoxItem { Tag = token, Focusable = false, ToolTip = label.Length > 0 ? label : token,
                    Content = new DockPanel { Margin = V.Space(6, 4, 6, 4), Children = { sample, name, description } } };
                AutomationProperties.SetName(item, token + " " + label + " " + value);
                item.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; Insert(token); };
                _list.Items.Add(item);
            }

            public bool Handle(Key key)
            {
                if (!_box.IsKeyboardFocused || (!_popup.IsOpen && !_queued)) return false;
                if (key == Key.Escape) { Close(); return true; }
                if (key != Key.Tab && key != Key.Enter && key != Key.Up && key != Key.Down) return false;
                if (_queued) { _queued = false; Refresh(); }
                if (!_popup.IsOpen) return false;
                if (_list.Items.Count == 0) return key == Key.Enter;
                if (key == Key.Enter || key == Key.Tab) Insert((string)((ListBoxItem)_list.SelectedItem).Tag);
                else
                {
                    int count = _list.Items.Count;
                    _list.SelectedIndex = (_list.SelectedIndex + (key == Key.Down ? 1 : count - 1)) % count;
                    _list.ScrollIntoView(_list.SelectedItem);
                }
                return true;
            }

            void Insert(string token)
            {
                Close();
                _box.Select(_start, _end - _start);
                _box.SelectedText = token;
                _box.Select(_start + token.Length, 0);
            }
        }
    }
}
