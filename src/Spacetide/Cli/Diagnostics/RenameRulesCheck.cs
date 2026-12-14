using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Spacetide.Core.Rename;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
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
            FirstBox(EditorFields).Text = "{name}";
            await Layout();
            Check(!RuleWarning.IsVisible && ((RuleItem)RuleList.Items[2]).Explanation.Contains("MG "), "later rules run after correction");
            var alignment = Cli.TextAlignCheck.Find(this, "Rename rule sequence");
            Check(alignment.Count == 0, "rule and action alignment " + string.Join(", ", alignment));
            RenderReport.Add(passed ? "RENAME RULES PASSED" : "RENAME RULES FAILED");
        }
    }
}
