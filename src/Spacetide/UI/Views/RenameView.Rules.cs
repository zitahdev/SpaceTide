using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    // Rule order and the editor shared by all the steps.
    public partial class RenameView
    {
        static readonly (RuleKind Kind, string Name, string Tip)[] Kinds =
        {
            (RuleKind.Replace, "Replace", "Find text or a pattern and replace or remove it"),
            (RuleKind.Add, "Add text", "Put text before or after the name"),
            (RuleKind.Remove, "Remove", "Remove characters from the start or end of each name"),
            (RuleKind.Number, "Number", "Number items in list order or restart in each folder"),
            (RuleKind.Date, "Date", "Add the date an item was changed, created or taken"),
            (RuleKind.Case, "Letter case", "lower case, UPPER CASE, Title Case or Sentence case"),
            (RuleKind.Extension, "Extension", "Change the case of file extensions or replace an extension"),
            (RuleKind.Tidy, "Tidy up", "Clean up dots, underscores, spaces and copy markers"),
            (RuleKind.Name, "New name", "Use a custom template with text, numbers, dates and file details"),
        };

        const double RowHeight = 35;
        static int _segments;
        static readonly HashSet<Rule> OptionsOpen = new HashSet<Rule>();
        Rule _editing;
        Action<double> _fitFields;
        bool _folded;

        // Keep the virtualized list in place while inserting or moving a rule. Only the selected rule
        // needs controls, and moving it shouldn't discard the caret, selection or an unfinished edit.
        void BuildRules(int select = 0, bool focus = false)
        {
            while (RuleList.Items.Count > Rules.Count) RuleList.Items.RemoveAt(RuleList.Items.Count - 1);
            for (int i = 0; i < Rules.Count; i++)
            {
                if (i == RuleList.Items.Count) RuleList.Items.Add(new RuleItem(i + 1, Rules[i]));
                else ((RuleItem)RuleList.Items[i]).SetRule(Rules[i]);
            }
            ClearRules.IsEnabled = Rules.Count != 0;
            ClearRules.Visibility = SaveRules.Visibility = RuleBadge.Visibility = Rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            FoldRules.Visibility = Rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            SetFolded(false);
            SelectRule(Math.Min(select, Rules.Count - 1), focus);
            RefreshRuleCount();
        }

        void SelectRule(int index, bool focus = false)
        {
            RuleList.SelectedIndex = index;
            EditSelected();
            if (index < 0) return;
            RevealRule();
            if (focus) FocusRules();
        }

        // The editor can wrap when the rule changes. Wait for the list to have its new viewport.
        void RevealRule() => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_folded && RuleList.SelectedItem != null) RuleList.ScrollIntoView(RuleList.SelectedItem);
        }), DispatcherPriority.Loaded);

        void RuleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (RuleList.SelectedIndex < 0 && e.RemovedItems.Count > 0 && RuleList.Items.Contains(e.RemovedItems[0]))
                RuleList.SelectedItem = e.RemovedItems[0];
            else EditSelected();
        }

        void EditSelected()
        {
            int index = RuleList.SelectedIndex;
            if (index < 0 || index >= Rules.Count)
            {
                _editing = null;
                _fitFields = null;
                EditorFields.Children.Clear();
                return;
            }
            var item = (RuleItem)RuleList.SelectedItem;
            Earlier.IsEnabled = index > 0;
            Later.IsEnabled = index < Rules.Count - 1;
            Editing.Text = $"Rule {item.Number}";
            Editing.ToolTip = $"Editing rule {item.Number} ({item.Kind})";
            if (_editing == item.Rule) return;
            _editing = item.Rule;
            _fitFields = null;
            EditorFields.Children.Clear();
            EditorScroll.ScrollToTop();
            Fill(EditorFields, _editing);
            _fitFields?.Invoke(EditorScroll.ActualWidth);
        }

        void AddStep_Click(object sender, RoutedEventArgs e) => ButtonMenu.Toggle(AddStep, RuleMenu, PlacementMode.Top);

        ContextMenu RuleMenu()
        {
            var menu = new ContextMenu();
            foreach (var (kind, name, tip) in Kinds)
            {
                var item = new MenuItem { Header = name, InputGestureText = tip };
                item.Click += (s, args) =>
                {
                    Rules.Add(new Rule(kind));
                    BuildRules(Rules.Count - 1, focus: true);
                    RulesChanged();
                };
                menu.Items.Add(item);
            }
            AddSavedRules(menu, singleOnly: true);
            return menu;
        }

        void Presets_Click(object sender, RoutedEventArgs e) => ButtonMenu.Toggle(Presets, () => PresetMenu(Presets), PlacementMode.Top);

        void ClearRules_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            Rules.Clear();
            OptionsOpen.Clear();
            BuildRules();
            RulesChanged();
        }

        void RuleSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleSwitch toggle || toggle.DataContext is not RuleItem item) return;
            item.Rule.On = toggle.IsChecked == true;
            item.Refresh();
            RefreshRuleCount();
            RulesChanged();
        }

        void RefreshRuleCount()
        {
            int on = Rules.Count(r => r.On);
            RuleCount.Text = Rules.Count == 0 ? "No rules" : on != Rules.Count ? $"{on} of {Rules.Count} on" :
                on == 1 ? "1 rule on" : $"{on} rules on";
        }

        void FoldRules_Click(object sender, RoutedEventArgs e)
        {
            SetFolded(!_folded);
            if (!_folded) RevealRule();
        }

        void SetFolded(bool folded)
        {
            _folded = folded;
            RuleDetails.Visibility = !folded && Rules.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FoldIcon.Data = Visuals.Icon(folded ? "IcChevronDown" : "IcChevronUp");
            string label = folded ? "Show rule details" : "Hide rule details";
            FoldRules.ToolTip = label;
            AutomationProperties.SetName(FoldRules, label);
        }

        void FixRule_Click(object sender, RoutedEventArgs e)
        {
            int index = _problemRule;
            if (index >= 0 && index < Rules.Count)
            {
                SetFolded(false);
                SelectRule(index, focus: true);
            }
        }

        void Earlier_Click(object sender, RoutedEventArgs e) =>
            MoveRule(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 0 : RuleList.SelectedIndex - 1);

        void Later_Click(object sender, RoutedEventArgs e) =>
            MoveRule(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Rules.Count - 1 : RuleList.SelectedIndex + 1);

        void MoveRule(int to)
        {
            int from = RuleList.SelectedIndex;
            if (from < 0 || to < 0 || to >= Rules.Count || from == to) return;
            var rule = Rules[from];
            Rules.RemoveAt(from);
            Rules.Insert(to, rule);
            BuildRules(to);
            RulesChanged();
        }

        void RuleCard_KeyDown(object sender, KeyEventArgs e)
        {
            if (_running || _folded || Keyboard.Modifiers != ModifierKeys.Alt) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key != Key.Up && key != Key.Down) return;
            MoveRule(RuleList.SelectedIndex + (key == Key.Up ? -1 : 1));
            e.Handled = true;
        }

        void CopyRule_Click(object sender, RoutedEventArgs e)
        {
            int index = RuleList.SelectedIndex;
            if (index < 0) return;
            Rules.Insert(index + 1, Rules[index].Copy());
            BuildRules(index + 1, focus: true);
            RulesChanged();
        }

        void RemoveRule_Click(object sender, RoutedEventArgs e)
        {
            int index = RuleList.SelectedIndex;
            if (index < 0) return;
            OptionsOpen.Remove(Rules[index]);
            Rules.RemoveAt(index);
            BuildRules(index);
            RulesChanged();
        }

        /// <summary>The settings of one rule, in a line (which wraps in a narrow window).</summary>
        void Fill(WrapPanel row, Rule r)
        {
            // Additional settings stay under Options. Its label shows how many are in use while it is closed.
            var options = new List<FrameworkElement>();
            bool optional = false;
            Func<int> inUse = () => 0;
            Action showOptions = null;
            T Put<T>(T element) where T : FrameworkElement
            {
                element.VerticalAlignment = VerticalAlignment.Center;
                element.Margin = V.Space(0, 1, 8, 1);
                if (optional) options.Add(element);
                row.Children.Add(element);
                return element;
            }
            TextBox Editor(string text, double width, string hint, Action<string> set, string tip = null)
            {
                var b = new TextBox { Text = text ?? "", Width = width, MinHeight = RowHeight, Padding = V.Space(left: 8, right: 8), Tag = hint, ToolTip = tip };
                b.TextChanged += (s, e) =>
                {
                    set(b.Text);
                    RulesChanged();
                };
                return b;
            }
            TextBox Box(string text, double width, string hint, Action<string> set, string tip = null) => Put(Editor(text, width, hint, set, tip));
            // Wrap a caption and its field together so a line break can't separate them.
            void Field(string text, TextBox box)
            {
                var caption = V.Text(text, "Sub");
                caption.VerticalAlignment = VerticalAlignment.Center;
                caption.Margin = V.Space(right: 8);
                AutomationProperties.SetLabeledBy(box, caption);
                Put(new StackPanel { Orientation = Orientation.Horizontal, Children = { caption, box } });
            }
            void Number(string label, int value, string hint, int fallback, int most, Action<int> set, string tip = null) =>
                Field(label, Editor(value == fallback && hint.Length > 0 ? "" : value.ToString(), 58, hint,
                    t => set(int.TryParse(t.Trim(), out int n) && n >= 0 && n <= most ? n : fallback), tip));
            void Tick(string label, bool value, Action<bool> set, string tip)
            {
                var c = new CheckBox { Content = label, IsChecked = value, ToolTip = tip };
                c.Click += (s, e) =>
                {
                    set(c.IsChecked == true);
                    RulesChanged();
                };
                Put(c);
            }
            void Choice<T>(T current, Action<T> set, params (string Label, T Value)[] options) =>
                Put(V.Segments("rename-rule-" + ++_segments, current, v =>
                {
                    set(v);
                    RulesChanged();
                }, options));

            switch (r.Kind)
            {
                case RuleKind.Replace:
                    var find = new SearchBox
                    {
                        Input = SearchBox.PatternInput.Replacement, Text = r.Text ?? "", Width = 190, Tag = "Find", ShowSearchTools = false, RegexEnabled = r.Pattern,
                        RegexToolTip = "Match a regular expression. Parentheses capture groups. The preview highlights each group. " +
                                  "Use $1 or $2 for numbered groups, ${name} for a named group, and $& for the whole match. " +
                                  "Use \\U or \\L to change case until \\E, or \\u and \\l for just the next letter. " +
                                  "For example, ^(?<year>\\d{4})_(?<title>.+)$ with ${title} - ${year} changes 2026_Trip to Trip - 2026. " +
                                  ".NET patterns support lookarounds, backreferences and inline options such as (?-i:...). " +
                                  "You can also type /pattern/ to use a regular expression.",
                    };
                    AutomationProperties.SetName(find, "Find text or pattern");
                    find.FilterChanged += (s, e) =>
                    {
                        bool textChanged = r.Text != find.Text;
                        r.Text = find.Text;
                        r.Pattern = find.RegexEnabled;
                        if (textChanged && Slashed(r.Text)) showOptions?.Invoke();
                        RulesChanged();
                    };
                    Put(find);
                    var replacement = Editor(r.With, 180, "Leave blank to remove", t => r.With = t);
                    AutomationProperties.SetName(replacement, "Replacement text");
                    Field("with", replacement);
                    // Share spare width between the pattern and replacement, leaving room for Options.
                    _fitFields = width => find.Width = replacement.Width = Math.Max(165, Math.Min(380, Math.Floor((width - 200) / 2)));
                    optional = true;
                    inUse = () => (r.MatchCase ? 1 : 0) + (r.WholeName ? 1 : 0) + (r.KeepSpaces ? 1 : 0);
                    Tick("Match case", r.MatchCase, v => r.MatchCase = v, "Find the text only with the same capitals");
                    Tick("Include extension", r.WholeName, v => r.WholeName = v, "Include the extension when matching. For photo.jpeg, $ then matches the end of .jpeg.");
                    Tick("Keep spaces", r.KeepSpaces, v => r.KeepSpaces = v, "Keep the spaces the replacement leaves, including repeated spaces. Windows file names still cannot end in a space.");
                    break;
                case RuleKind.Add:
                    var addText = Box(r.Text, 240, "Text to add", t => r.Text = t);
                    _fitFields = width => addText.Width = Math.Max(200, Math.Min(460, width - 225));
                    Choice(r.AtEnd, v => r.AtEnd = v, ("Before name", false), ("After name", true));
                    break;
                case RuleKind.Remove:
                    Choice(r.AtEnd, v => r.AtEnd = v, ("From start", false), ("From end", true));
                    Number("Characters", r.Count, "", 0, 255, v => r.Count = v);
                    break;
                case RuleKind.Number:
                    Choice(r.AtEnd, v => r.AtEnd = v, ("Before name", false), ("After name", true));
                    Number("Start at", r.Start, "", 1, 9999999, v => r.Start = v);
                    optional = true;
                    inUse = () => (r.Digits != 0 ? 1 : 0) + (r.With != " " ? 1 : 0) + (r.PerFolder ? 1 : 0);
                    Number("Digits", r.Digits, "auto", 0, 9, v => r.Digits = v, "Enter 3 for 001. Leave blank to match the width of the last number.");
                    Field("Separator", Editor(r.With, 46, "", t => r.With = t, "Text between the number and the name, such as a space or a dash."));
                    Tick("Per folder", r.PerFolder, v => r.PerFolder = v, "Restart numbering in each folder");
                    break;
                case RuleKind.Date:
                    Choice(r.AtEnd, v => r.AtEnd = v, ("Before name", false), ("After name", true));
                    optional = true;
                    inUse = () => (r.Of != DateOf.Changed ? 1 : 0) + (r.Text != "yyyy-MM-dd" ? 1 : 0) + (r.With != " " ? 1 : 0);
                    Choice(r.Of, v => r.Of = v, ("Last changed", DateOf.Changed), ("Created", DateOf.Made), ("Taken", DateOf.Taken));
                    Field("Format", Editor(r.Text, 130, "yyyy-MM-dd", t => r.Text = t, "yyyy-MM-dd gives 2024-07-15. yyyyMMdd HH.mm.ss gives 20240715 14.32.07. " +
                        "Taken uses the date recorded in a photo or video. Files without that date keep their names."));
                    Field("Separator", Editor(r.With, 46, "", t => r.With = t, "Text between the date and the name."));
                    break;
                case RuleKind.Case:
                    Choice(r.Case, v => r.Case = v, ("lower case", CaseMode.Lower), ("UPPER CASE", CaseMode.Upper), ("Title Case", CaseMode.Title), ("Sentence case", CaseMode.Sentence));
                    break;
                case RuleKind.Extension:
                    var source = Editor(r.FromExtensions, 155, "Any extension", t => r.FromExtensions = t,
                        "Enter extensions such as jpeg; jpe, with or without leading dots. Leave blank to change every file, including files without an extension.");
                    var target = Editor(r.Text, 120, "e.g. jpg", t => r.Text = t,
                        "The new extension. This changes the filename only. It does not convert the file's contents.");
                    AutomationProperties.SetName(source, "Extensions to replace");
                    AutomationProperties.SetName(target, "New extension");
                    var from = V.Text("From", "Sub");
                    var to = V.Text("to", "Sub");
                    foreach (var label in new[] { from, to })
                    {
                        label.VerticalAlignment = VerticalAlignment.Center;
                        label.Margin = V.Space(right: 8);
                    }
                    source.Margin = V.Space(right: 8);
                    var fields = new StackPanel { Orientation = Orientation.Horizontal, Children = { from, source, to, target },
                        Visibility = r.Case == CaseMode.Keep ? Visibility.Visible : Visibility.Collapsed };
                    Choice(r.Case, v =>
                    {
                        r.Case = v;
                        fields.Visibility = v == CaseMode.Keep ? Visibility.Visible : Visibility.Collapsed;
                    }, ("Lowercase", CaseMode.Lower), ("Uppercase", CaseMode.Upper), ("Replace extension", CaseMode.Keep));
                    Put(fields);
                    break;
                case RuleKind.Tidy:
                    Put(V.Text("Replace dots and underscores with spaces. Remove copy markers such as \"Copy of\" and \" (2)\".", "Sub"));
                    break;
                case RuleKind.Name:
                    var template = Box(r.Text, 280, "{name}", t => r.Text = t, "The new name without the extension, which stays");
                    _fitFields = width => template.Width = Math.Max(240, Math.Min(600, width - 155));
                    template.CaretIndex = template.Text.Length;
                    Put(VariablePicker(template));
                    break;
            }
            if (options.Count > 0)
            {
                bool open = OptionsOpen.Contains(r);
                var chevron = V.Icon("IcChevronRight", 10, V.Res("Accent2"));
                var label = new TextBlock { Margin = V.Space(left: 6), VerticalAlignment = VerticalAlignment.Center };
                var optionsButton = new Button
                {
                    Name = "RuleOptions", FontSize = 12.5, Height = RowHeight, VerticalAlignment = VerticalAlignment.Center,
                    Margin = V.Space(0, 1, 8, 1), Padding = V.Space(left: 8, right: 8, bottom: 2),
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { chevron, label } },
                };
                void Show(bool on)
                {
                    open = on;
                    foreach (var option in options) option.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                    chevron.Data = Visuals.Icon(on ? "IcChevronDown" : "IcChevronRight");
                    // When options are folded away, keep their active count visible on the button.
                    int used = on ? 0 : inUse();
                    label.Text = on ? "Fewer options" : used > 0 ? $"Options ({used} in use)" : "Options";
                    AutomationProperties.SetName(optionsButton, label.Text);
                    optionsButton.ToolTip = on ? "Fold these away again" : r.Kind == RuleKind.Replace ? "Match case, include the extension or keep spaces"
                                 : r.Kind == RuleKind.Number ? "Set the number of digits, separator and numbering per folder"
                                 : "Choose the date source, format and separator";
                    if (on) OptionsOpen.Add(r);
                    else OptionsOpen.Remove(r);
                }
                Show(open);
                optionsButton.Click += (s, e) => Show(!open);
                showOptions = () => { if (!open) Show(true); };
                row.Children.Add(optionsButton);
            }
        }

        static Button VariablePicker(TextBox template)
        {
            var button = new Button
            {
                Content = "Insert variable…", ClickMode = ClickMode.Press, Height = RowHeight, FontSize = 12.5,
                Padding = V.Space(left: 8, right: 8, bottom: 2),
                ToolTip = "Insert a file detail at the cursor in the new name.",
            };
            button.Click += (s, e) => ButtonMenu.Toggle(button, () =>
            {
                int start = template.SelectionStart, length = template.SelectionLength;
                var menu = new ContextMenu();
                void Entries(ItemsControl parent, params (string Label, string Token, string Tip)[] entries)
                {
                    foreach (var (label, token, tip) in entries)
                    {
                        var item = new MenuItem { Header = label, InputGestureText = token, ToolTip = tip };
                        item.Click += (sender, args) =>
                        {
                            template.Select(start, length);
                            template.SelectedText = token;
                            template.Select(start + token.Length, 0);
                            template.Dispatcher.BeginInvoke(new Action(() => template.Focus()), DispatcherPriority.Input);
                        };
                        parent.Items.Add(item);
                    }
                }
                Entries(menu,
                    ("Current name", "{name}", "The name at this point in the rules, without the extension."),
                    ("Number in list", "{n}", "For example, use {n:3} for 001."),
                    ("Date last changed", "{date}", "For example, use {date:yyyy-MM} for 2024-07."),
                    ("Folder name", "{folder}", "The name of the folder containing the file."),
                    ("File kind", "{kind}", "For example, Images, Video or Documents."));
                menu.Items.Add(new Separator());
                var media = new MenuItem { Header = "Photos and videos" };
                Entries(media,
                    ("Date taken", "{taken}", "The recorded date. Use {taken:yyyy-MM-dd HH.mm.ss} to include the time."),
                    ("Camera", "{camera}", "The camera model recorded in the photo."));
                menu.Items.Add(media);
                var tags = new MenuItem { Header = "Music and document tags" };
                Entries(tags,
                    ("Track number", "{track}", "The song's track number. Use {track:3} for 003."),
                    ("Artist", "{artist}", "The song's artist."),
                    ("Title", "{title}", "The title recorded in the file."),
                    ("Album", "{album}", "The song's album."));
                menu.Items.Add(tags);
                return menu;
            }, PlacementMode.Top);
            return button;
        }

        static bool Slashed(string text) => text?.Length > 2 && text[0] == '/' && text[text.Length - 1] == '/';
    }
}
