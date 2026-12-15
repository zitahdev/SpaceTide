using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core.Rename;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
        internal void DragRulesToList(bool cancel, bool previewOnly = false)
        {
            var handles = Sections.Children.OfType<Thumb>().Where(t => !(t is GridSplitter)).ToArray();
            var rules = handles.Single(t => Equals(t.Tag, "Rename rules"));
            var list = handles.Single(t => Equals(t.Tag, "File list"));
            var delta = list.TranslatePoint(new Point(), rules);
            rules.RaiseEvent(new DragStartedEventArgs(10, 10));
            rules.RaiseEvent(new DragDeltaEventArgs(delta.X, delta.Y));
            if (!previewOnly) rules.RaiseEvent(new DragCompletedEventArgs(delta.X, delta.Y, cancel));
        }

        // --view rename --action "|rules-check" exercises the real list, editor and controls without touching disk.
        async Task CheckRuleEditor()
        {
            bool passed = true;
            void Check(bool condition, string what)
            {
                RenderReport.Add((condition ? "PASS " : "FAIL ") + what);
                passed &= condition;
            }
            async Task Layout()
            {
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            }
            void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            ListBoxItem Selected() => RuleList.ItemContainerGenerator.ContainerFromIndex(RuleList.SelectedIndex) as ListBoxItem;
            bool InView()
            {
                var row = Selected();
                if (row == null || !row.IsVisible) return false;
                double top = row.TranslatePoint(new Point(), RuleList).Y;
                return top >= -1 && top + row.ActualHeight <= RuleList.ActualHeight + 1;
            }

            await Layout();
            double ButtonsAt() => AddStep.TranslatePoint(new Point(), Page).Y;
            double empty = ButtonsAt();
            Check(!RuleDetails.IsVisible && ExampleName.Text.Length == 0 && FileTools.IsVisible, "file list first, no default rule or sample");
            var beside = StartHint.TranslatePoint(new Point(0, StartHint.ActualHeight / 2), Presets);
            Check(StartHint.IsVisible && Math.Abs(beside.X - Presets.ActualWidth - 12) < 2 &&
                Math.Abs(beside.Y - Presets.ActualHeight / 2) < 2, "the starting hint sits beside Presets");
            string Why(params Rule[] rules) => ExplainReads(RuleSet.Compile(rules));
            string date = Why(new Rule(RuleKind.Name) { Text = "{artist}", On = false }, new Rule(RuleKind.Name) { Text = "{taken:yyyy}" });
            string music = Why(new Rule(RuleKind.Name) { Text = "{artist} {album}" }, new Rule(RuleKind.Name) { Text = "{track}" });
            Check(date.Contains("Rule 2") && date.Contains("photo EXIF") && date.Contains("video headers") &&
                date.Contains("Windows date modified") && !date.Contains("artist") &&
                Why(new Rule(RuleKind.Name) { Text = "{{taken}} {date} {number}" }) == "" &&
                Why(new Rule(RuleKind.Date) { Of = DateOf.Taken }).Contains("date taken") &&
                music.Contains("Rules 1, 2") && music.Contains("artist, album, track number"),
                "read explanations name the active rules, fields and sources, ignoring escaped braces and Windows dates");
            var guideCheck = Dispatcher.BeginInvoke(new Action(() =>
            {
                var guide = _main.OwnedWindows.OfType<Window>().Single(w => w.Title == "Guide to rules and variables");
                var words = Descend(guide).OfType<TextBlock>().Select(t => t.Text).ToList();
                Check(words.Contains("{date modified}") && words.Contains("{date taken}") && words.Contains("{number}") &&
                    Kinds.All(k => words.Contains(k.Name)), "guide includes each rule and named date and numbering fields");
                guide.Close();
            }), DispatcherPriority.ApplicationIdle);
            Click(RuleGuide);
            await guideCheck;
            foreach (var button in new[] { AddStep, Presets })
            {
                Click(button);
                var open = button.ContextMenu;
                Click(button);
                await Layout();
                Check(!open.IsOpen && button.ContextMenu == open && button.ClickMode == ClickMode.Press, button.Content + " closes on the second press");
            }

            Rules.Clear();
            for (int i = 0; i < 200; i++)
                Rules.Add(new Rule(RuleKind.Replace) { Text = $"text-{i}", With = "test" });
            var last = new Rule(RuleKind.Add) { Text = "Trip " };
            Rules.Add(last);
            BuildRules(Rules.Count - 1, focus: true);
            RulesChanged();
            await Layout();
            Check(Math.Abs(ButtonsAt() - empty) < 2 && RuleList.ActualHeight <= 162 && EmptyPreview.IsVisible,
                "201 rules scroll inside the editor without moving Add a rule");
            int realized = Descend(RuleList).OfType<ListBoxItem>().Count();
            Check(realized > 0 && realized < 40 && InView() && !Later.IsEnabled && Earlier.IsEnabled,
                $"{realized} of {Rules.Count} rule rows created, last rule in view with correct move actions");
            var box = FirstBox(EditorFields);
            Check(box?.Text == "Trip " && box.IsKeyboardFocused, "new rule has editing focus");
            Click(Earlier);
            await Layout();
            Check(Rules[199] == last && RuleList.SelectedIndex == 199 && InView() && FirstBox(EditorFields) == box,
                "moving keeps the same rule and editor in view");
            Click(CopyRule);
            await Layout();
            var copy = Rules[200];
            Check(copy != last && copy.Text == last.Text && _editing == copy && InView(), "duplicate is selected directly after its source");
            FirstBox(EditorFields).Text = "Photo ";
            Check(last.Text == "Trip " && copy.Text == "Photo " && ((RuleItem)RuleList.SelectedItem).Explanation.Contains("Photo Trip "),
                "editing a copy preserves its source and shows the cumulative result");

            var toggle = Selected() == null ? null : Descend(Selected()).OfType<ToggleSwitch>().Single();
            if (toggle != null)
            {
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                Click(toggle);
            }
            Check(!copy.On && ((RuleItem)RuleList.SelectedItem).Explanation == "Off", "switch pauses a rule without losing its settings");
            MoveRule(0);
            await Layout();
            Check(InView() && !Earlier.IsEnabled && Later.IsEnabled && Rules[0] == copy &&
                Descend(Selected()).OfType<ToggleSwitch>().Single().IsChecked == false, "first rule remains off after scrolling and recycling");
            Click(RemoveRule);
            await Layout();
            Check(!Rules.Contains(copy) && _editing == Rules[0] && InView(), "removal selects the adjacent rule");
            var find = (SearchBox)FirstBox(EditorFields);
            find.RegexEnabled = true;
            find.Text = "[";
            SelectRule(200);
            await Layout();
            Check(FixRule.IsVisible && _shown.ProblemRule == 0 && !RenameBtn.IsEnabled, "invalid rule is identified even offscreen");
            Click(FixRule);
            await Layout();
            Check(InView() && _editing == Rules[0] && FirstBox(EditorFields).Text == "[", "fix link reveals and focuses the invalid rule");
            FirstBox(EditorFields).Text = "IMG_";
            Click(FoldRules);
            await Layout();
            Check(!RuleDetails.IsVisible && ClearRules.IsVisible && !FixRule.IsVisible, "folding keeps rule tools available");
            Check(!Sections.Children.OfType<GridSplitter>().Any(s => s.IsVisible), "folded rules use their natural height");
            Click(ClearRules);
            await Layout();
            Check(RuleList.Items.Count == 0 && !RuleDetails.IsVisible && !ClearRules.IsEnabled, "clear removes the editor and all rules");
            var preset = PresetMenu(Presets).Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>()).Single(m => Equals(m.Header, "Web friendly"));
            preset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Layout();
            Check(RuleList.Items.Count == 3 && RuleList.SelectedIndex == 0 && InView() && Rules[2].Kind == RuleKind.Extension,
                "a multi-rule preset opens on the first added rule");
            void Confirm(Window owner, string action)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var prompt = owner.OwnedWindows.OfType<Window>().Single(w => w.Title == action + "?");
                    Click(Descend(prompt).OfType<Button>().Single(b => Equals(b.Content, action)));
                }), DispatcherPriority.ApplicationIdle);
            }
            void Save(string name, bool one)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = _main.OwnedWindows.OfType<Window>().Single(w => w.Title == "Save rename preset");
                    var field = Descend(dialog).OfType<TextBox>().Single();
                    var save = Descend(dialog).OfType<Button>().Single(b => Equals(b.Content, "Save preset"));
                    Check(!save.IsEnabled, "a preset needs a name");
                    field.Text = name;
                    if (one) Descend(dialog).OfType<RadioButton>().Last().IsChecked = true;
                    if (Settings.Current.RenamePresets.ContainsKey(name)) Confirm(dialog, "Replace preset");
                    Click(save);
                }), DispatcherPriority.ApplicationIdle);
                Click(SaveRules);
            }
            if (Settings.Current.RenamePresets.Count != 0)
                throw new InvalidOperationException("The preset check needs empty test settings.");
            Save("Cleanup set", false);
            Save("One pattern", true);
            Click(ClearRules);
            var single = RuleMenu().Items.OfType<MenuItem>().Single(m => Equals(m.Header, "My rules"));
            single.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(Rules.Count == 1 && Rules[0].Pattern, "a custom rule is available from Add a rule");
            await Layout();
            Check(!Sections.Children.OfType<GridSplitter>().Any(s => s.IsVisible), "a single rule has no empty space to resize");
            var saved = PresetMenu(Presets).Items.OfType<MenuItem>().Single(m => Equals(m.Header, "My presets"));
            saved.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Cleanup set")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(Rules.Count == 4 && Rules[1] != Rules[0] && Rules[1].Text == Rules[0].Text && Rules[3].Kind == RuleKind.Extension,
                "a saved sequence appends independent copies in order");
            Save("CLEANUP SET", false);
            Check(Settings.Current.RenamePresets.Count == 2 && Settings.Current.RenamePresets["Cleanup set"].Count == 4,
                "confirming replacement updates one preset regardless of casing");
            var remove = PresetMenu(Presets).Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Delete preset…"));
            foreach (var entry in remove.Items.OfType<MenuItem>().Where(m => (string)m.Header is "CLEANUP SET" or "One pattern"))
            {
                Confirm(_main, "Delete preset");
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            Check(Settings.Current.RenamePresets.Count == 0 && Rules.Count == 4, "deleting saved presets keeps the active rules");
            Click(ClearRules);
            AppendRules(new[] { new Rule(RuleKind.Name) { Text = "{track} {artist} - {title}" },
                new Rule(RuleKind.Remove), new Rule(RuleKind.Replace) { Text = "_", With = " " } });
            SelectRule(2);
            await Layout();
            Check(FixRule.IsVisible && RuleProblem.Text.Contains("Missing track number") && RuleProblem.Text.Contains("skipped") &&
                ((RuleItem)RuleList.Items[2]).Explanation.Contains("rule 1"), "a missing tag explains why later rules did not run");
            Click(FixRule);
            await Layout();
            Check(_editing == Rules[0] && InView(), "fix jumps to the rule missing a tag");
            var variables = Descend(EditorFields).OfType<Button>().Single(b => Equals(b.Content, "Insert variable…"));
            Click(variables);
            var popup = variables.ContextMenu;
            Click(variables);
            Check(variables.ContextMenu == popup && !popup.IsOpen, "Insert variable closes on the second press");
            var template = FirstBox(EditorFields);
            template.Text = "{date} {n:3}";
            await Layout();
            Check(VariableGuide.IsVisible && VariableGuide.Text.Contains("Windows date modified") &&
                VariableGuide.Text.Contains("2024-07-15") && VariableGuide.Text.Contains("Number in list order") &&
                VariableGuide.Text.Contains("001"), "variable guide decodes the date source and actual formatted list number");
            template.Select(0, 6);
            Click(variables);
            var choices = variables.ContextMenu.Items.OfType<MenuItem>().ToList();
            var created = choices.Single(x => Equals(x.Header, "Windows date created"));
            var formats = choices.Single(x => Equals(x.Header, "Date, time and number formats"));
            Check(created.InputGestureText.Contains("{date created}") && created.InputGestureText.Contains("2024-07-16") &&
                formats.Items.OfType<MenuItem>().Any(m => m.InputGestureText.Contains("{date taken:yyyy-MM-dd HH.mm.ss}")),
                "picker shows sources and examples, including a ready-made date and time");
            variables.ContextMenu.IsOpen = false;
            created.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Layout();
            Check(template.Text == "{date created} {n:3}" && template.CaretIndex == 14 && VariableGuide.Text.Contains("Windows date created"),
                "choosing a variable replaces the selected field and explains the new source");
            template.Text = "{taken:yyyy-MM-dd HH.mm.ss}";
            await Layout();
            Check(VariableGuide.Text.Contains("EXIF date taken") && VariableGuide.Text.Contains("2024-07-15 14.32.07"),
                "the date taken example names EXIF and shows the time");
            async Task TypePrefix(string text, int caret = -1)
            {
                template.Focus();
                template.Text = text;
                template.Select(caret < 0 ? text.Length : caret, 0);
                await Layout();
            }
            void Press(Key key) => template.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(template), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await TypePrefix("Trip {dat");
            var matches = _suggestions.Choices;
            Check(_suggestions.Popup.IsOpen && matches.Items.Count == 4 &&
                (string)((ListBoxItem)matches.SelectedItem).Tag == "{date modified}", "typing a variable lists all date sources");
            Press(Key.Down);
            Press(Key.Enter);
            await Layout();
            Check(template.Text == "Trip {date created}" && template.IsKeyboardFocused && !_suggestions.Popup.IsOpen,
                "arrow and Enter complete the chosen variable in the editor");
            await TypePrefix("A {orig {number}", 7);
            Press(Key.Tab);
            Check(template.Text == "A {original name} {number}" && template.CaretIndex == 17,
                "Tab completes just the prefix and leaves the next variable intact");
            await TypePrefix("{date tak:yyyy} end", 9);
            Press(Key.Tab);
            Check(template.Text == "{date taken:yyyy} end", "editing a variable preserves its format and trailing words");
            await TypePrefix("{number:3");
            var match = (ListBoxItem)matches.Items[0];
            match.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = PreviewMouseLeftButtonDownEvent });
            Check(template.Text == "{number:3}", "a click inserts the suggested number format");
            await TypePrefix("{date taken:yyyyM");
            Press(Key.Enter);
            Check(template.Text == "{date taken:yyyyMMdd}", "date format suggestions work after a colon");
            await TypePrefix("{abc");
            Check(_suggestions.Popup.IsOpen && matches.Items.Count == 0, "unknown prefixes show help without a false match");
            Press(Key.Escape);
            Check(!_suggestions.Popup.IsOpen && template.Text == "{abc", "Escape leaves partial text alone");
            await TypePrefix("{{");
            Check(!_suggestions.Popup.IsOpen, "a literal brace does not open suggestions");
            FirstBox(EditorFields).Text = "{name}";
            await Layout();
            Check(!RuleWarning.IsVisible && ((RuleItem)RuleList.Items[2]).Explanation.Contains("MG "), "later rules run after correction");
            var alignment = Cli.TextAlignCheck.Find(this, "Rename rule sequence");
            Check(alignment.Count == 0, "rule and action alignment " + string.Join(", ", alignment));
            var divider = Sections.Children.OfType<GridSplitter>().Single();
            double start = divider.TranslatePoint(new Point(), Sections).Y;
            bool normal = _main.ArrangePage.IsVisible && divider.IsVisible && !Sections.Children.OfType<Thumb>().Any(t => t != divider);
            divider.RaiseEvent(new DragStartedEventArgs(0, 0));
            divider.RaiseEvent(new DragDeltaEventArgs(0, 44));
            await Layout();
            divider.RaiseEvent(new DragCompletedEventArgs(0, 44, false));
            double height = Sections.ChosenHeight(1);
            Check(normal && Math.Abs(divider.TranslatePoint(new Point(), Sections).Y - start - 44) <= 1 && height > 0,
                "the list divider resizes the rules outside Arrange layout");
            Click(_main.ArrangePage);
            await Layout();
            var handles = Sections.Children.OfType<Thumb>().Where(t => t != divider).ToArray();
            var rules = handles.Single(t => Equals(t.Tag, "Rename rules"));
            var list = handles.Single(t => Equals(t.Tag, "File list"));
            var current = RuleList.SelectedItem;
            DragRulesToList(true, previewOnly: true);
            await Layout();
            // The dragged preview passes above the other one. Identify the panels by their live contents, not paint order.
            Border[] Previews() => Descend(Sections).OfType<Border>().Where(b => b.IsVisible && b.Background is VisualBrush)
                .OrderByDescending(b => Grid.GetRow((FrameworkElement)((VisualBrush)b.Background).Visual))
                .Select(b => (Border)((Grid)b.Parent).Parent).ToArray();
            var frames = Previews();
            // The rules can be taller than the list in a short window. Each preview must keep the source's actual height.
            Check(frames.Length == 2 && Canvas.GetTop(frames[0]) == 0 &&
                Canvas.GetTop(frames[1]) == rules.ActualHeight + divider.ActualHeight &&
                frames[0].Height == rules.ActualHeight && frames[1].Height == list.ActualHeight &&
                _main.ArrangeHint.Text.Contains("swap") &&
                Descend(Sections).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == "↑  Up"),
                $"the upward guide previews both destinations at their exact heights (rules {rules.ActualHeight}, list {list.ActualHeight})");
            double Y(Border frame) => frame.TranslatePoint(new Point(frame.ActualWidth / 2, frame.ActualHeight / 2), Sections).Y;
            bool InTransit() => frames.Length == 2 && Y(frames[0]) > rules.ActualHeight / 2 + 1 &&
                Y(frames[0]) < rules.ActualHeight / 2 + list.ActualHeight + divider.ActualHeight - 1 &&
                Y(frames[1]) > list.ActualHeight / 2 + 1 && Y(frames[1]) < list.ActualHeight / 2 + rules.ActualHeight + divider.ActualHeight - 1;
            if (Settings.Current.Animations)
            {
                for (int i = 0; i < 30 && !InTransit(); i++) await Task.Delay(12);
                Check(InTransit() && frames.All(f => Descend(f).OfType<TextBlock>().Any()) &&
                    Panel.GetZIndex(frames[0]) > Panel.GetZIndex(frames[1]) && Grid.GetRow(rules) == 2 && Grid.GetRow(list) == 0,
                    "both full panels and their labels travel before release while the live controls stay in place");
                await Task.Delay(330);
                await Layout();
                Check(frames.Length == 2 && Math.Abs(Y(frames[0]) - rules.ActualHeight / 2) < 1 &&
                    Math.Abs(Y(frames[1]) - list.ActualHeight / 2 - rules.ActualHeight - divider.ActualHeight) < 1,
                    "the moving panels settle at the previewed positions while the drag is still held");
            }
            rules.RaiseEvent(new DragCompletedEventArgs(0, 0, true));
            Check(!Sections.Children.OfType<Canvas>().Any() && _main.ArrangeHint.Text == MainWindow.ArrangeInstructions,
                "canceling removes the drag preview and restores the instructions");
            Check(Grid.GetRow(rules) == 2 && divider.IsVisible, "canceling a drag leaves the rules below the list");
            bool animations = Settings.Current.Animations;
            try
            {
                Settings.Current.Animations = false;
                DragRulesToList(true, previewOnly: true);
                await Layout();
                var still = Previews();
                Check(still.Length == 2 && still.All(f => f.RenderTransform.Value.IsIdentity && !f.HasAnimatedProperties) &&
                    Canvas.GetTop(still[0]) == 0 && Canvas.GetTop(still[1]) == rules.ActualHeight + divider.ActualHeight,
                    "turning off animations shows both destinations immediately");
                rules.RaiseEvent(new DragCompletedEventArgs(0, 0, true));
            }
            finally { Settings.Current.Animations = animations; }
            DragRulesToList(false);
            await Layout();
            Check(Grid.GetRow(rules) == 0 && Grid.GetRow(list) == 2 && RuleList.SelectedItem == current &&
                Math.Abs(Sections.ChosenHeight(1) - height) < 1, "dragging rules above the list keeps their height and selection");
            var reopened = new RenameView(_main);
            Check(Math.Abs(reopened.Sections.ChosenHeight(1) - height) < 1 &&
                reopened.Sections.RowDefinitions[0].Height.IsAbsolute, "Rename reopens with the same order and sizes");
            reopened.Detach();
            Click(_main.ResetArrangement);
            Click(_main.FinishArrangement);
            await Layout();
            Check(Sections.ChosenHeight(1) == 0 && !rules.IsVisible && !_main.Arranging &&
                Math.Abs(divider.TranslatePoint(new Point(), Sections).Y - start) <= 1, "Reset layout restores automatic sizing and order");
            RenderReport.Add(passed ? "RENAME RULES PASSED" : "RENAME RULES FAILED");
        }
    }
}
