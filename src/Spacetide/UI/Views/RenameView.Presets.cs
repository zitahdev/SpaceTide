using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Spacetide.Core;
using System.Windows.Controls;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
        ContextMenu PresetMenu(Button owner)
        {
            var menu = new ContextMenu { PlacementTarget = owner };
            void Section(string heading, params (string Name, string Example, Func<Rule[]> Make)[] presets)
            {
                var section = new MenuItem { Header = heading };
                foreach (var (name, example, make) in presets)
                {
                    var item = new MenuItem { Header = name, InputGestureText = example };
                    item.Click += (s, e) => AppendRules(make());
                    section.Items.Add(item);
                }
                menu.Items.Add(section);
            }

            AddSavedRules(menu, singleOnly: false);
            Section("Dates and numbering",
                ("Date modified and number", "2024-07-15 01", () => NameRule("{date modified} {number}")),
                ("Date modified before name", "2024-07-15 Holiday", () => new[] { new Rule(RuleKind.Date) }),
                ("Date and time modified", "2024-07-15 14.32.07", () => NameRule("{date modified:yyyy-MM-dd HH.mm.ss}")),
                ("Date modified after name", "Holiday 2024-07-15", () => new[] { new Rule(RuleKind.Date) { AtEnd = true } }),
                ("Date created and number", "2024-07-16 01", () => NameRule("{date created} {number}")),
                ("Name and number", "Report 1, Report 2", () => new[] { new Rule(RuleKind.Number) }),
                ("Number in front", "1 Song, 2 Song", () => new[] { new Rule(RuleKind.Number) { AtEnd = false } }),
                ("Three-digit prefix", "001 - Report", () => new[] { new Rule(RuleKind.Number) { AtEnd = false, Digits = 3, With = " - " } }),
                ("Folder and number", "Holiday 01, Holiday 02", () => new[] { new Rule(RuleKind.Name) { Text = "{folder}" }, new Rule(RuleKind.Number) { PerFolder = true } }));
            Section("Photos and videos",
                ("Photos by date taken", "2024-07-15 14.32.07", () => NameRule("{date taken:yyyy-MM-dd HH.mm.ss}")),
                ("Date taken and number", "2024-07-15 01", () => NameRule("{date taken} {number}")),
                ("Date taken or modified and number", "2024-07-15 01", () => NameRule("{date taken or modified} {number}")),
                ("Date taken before name", "2024-07-15 IMG_1234", () => new[] { new Rule(RuleKind.Date) { Of = DateOf.Taken } }),
                ("Date taken and camera", "2024-07-15 Canon EOS 5D", () => NameRule("{date taken} {camera model}")),
                ("Format a camera date in the name", "IMG_20240715_143207 → 2024-07-15 14.32.07", () => new[]
                {
                    Pattern(@"^(?:IMG|VID)_(\d{4})(\d{2})(\d{2})_(\d{2})(\d{2})(\d{2})$", "$1-$2-$3 $4.$5.$6")
                }));
            Section("Music tags",
                ("Songs by their tags", "03 Artist - Title", () => NameRule("{track number} {artist} - {title}")),
                ("Artist and title", "Artist - Title", () => NameRule("{artist} - {title}")),
                ("Album, track and title", "Album - 03 - Title", () => NameRule("{album} - {track number} - {title}")));
            Section("Name cleanup",
                ("Tidy up names", "Copy of my_file (2) → my file", () => new[] { new Rule(RuleKind.Tidy) }),
                ("Underscores to spaces", "my_file → my file", () => new[] { new Rule(RuleKind.Replace) { Text = "_", With = " " } }),
                ("Spaces to hyphens", "my file → my-file", () => new[] { Pattern(@"\s+", "-") }),
                ("Remove copy markers", "Copy of Report (2) → Report", () => new[] { Pattern(@"^copy of |\s*\(\d+\)$", "") }),
                ("Web friendly", "holiday-photos-v2.jpg", () => new[]
                {
                    Pattern(@"[\s._]+", "-"), new Rule(RuleKind.Case) { Case = CaseMode.Lower }, new Rule(RuleKind.Extension),
                }));
            Section("Extensions",
                ("Lowercase extensions", ".PDF → .pdf", () => new[] { new Rule(RuleKind.Extension) }),
                ("Uppercase extensions", ".pdf → .PDF", () => new[] { new Rule(RuleKind.Extension) { Case = CaseMode.Upper } }),
                ("Use .jpg for JPEG files", ".jpeg or .jpe → .jpg", () => Extensions("jpeg; jpe", "jpg")),
                ("Use .tif for TIFF files", ".tiff → .tif", () => Extensions("tiff", "tif")),
                ("Use .html for .htm files", ".htm → .html", () => Extensions("htm", "html")));

            return menu;
        }

        void AppendRules(Rule[] rules)
        {
            // Never discard a partially edited or paused rule when appending a preset.
            int first = Rules.Count;
            Rules.AddRange(rules);
            BuildRules(first);
            RulesChanged();
        }

        void AddSavedRules(ContextMenu menu, bool singleOnly)
        {
            var saved = new MenuItem { Header = singleOnly ? Words.Get("My rules") : Words.Get("My presets") };
            var remove = new MenuItem { Header = Words.Get("Delete preset…") };
            foreach (var preset in Settings.Current.RenamePresets.Values)
            {
                if (singleOnly && preset.Count != 1) continue;
                string label = preset.Name.Replace("_", "__");
                var item = new MenuItem { Header = label, InputGestureText = preset.Count == 1 ? "1 rule" : $"{preset.Count} rules" };
                item.Click += (s, e) => AppendRules(preset.CopyRules());
                saved.Items.Add(item);
                if (singleOnly) continue;
                var delete = new MenuItem { Header = label };
                delete.Click += (s, e) =>
                {
                    if (!Dialogs.Confirm(_main, Words.Get("Delete preset?"), $"Delete “{preset.Name}”? The current rules and files will stay as they are.",
                        Words.Get("Delete preset"), danger: true, review: true)) return;
                    if (!ChangePreset(preset.Name, null)) Dialogs.Info(_main, Words.Get("Could not delete preset"), SaveError);
                };
                remove.Items.Add(delete);
            }
            if (!saved.HasItems) return;
            if (singleOnly) menu.Items.Add(new Separator());
            menu.Items.Add(saved);
            if (!singleOnly)
            {
                menu.Items.Add(remove);
                menu.Items.Add(new Separator());
            }
        }

        const string SaveError = "SpaceTide could not save your settings. Check the data folder and try again.";

        static bool ChangePreset(string name, RenamePreset preset)
        {
            var settings = Settings.Current;
            var saved = settings.RenamePresets;
            saved.TryGetValue(name, out var previous);
            if (preset == null) saved.Remove(name);
            else saved[name] = preset;
            if (settings.TrySave()) return true;
            if (previous == null) saved.Remove(name);
            else saved[name] = previous;
            return false;
        }

        void SaveRules_Click(object sender, RoutedEventArgs e)
        {
            if (_running || _editing == null) return;
            const string title = "Save rename preset";
            var window = Dialogs.NewWindow(_main, title);
            var name = new TextBox { MaxLength = RenamePreset.NameLimit, MinHeight = 35, VerticalContentAlignment = VerticalAlignment.Center };
            var label = V.Text(Words.Get("Preset name"));
            label.Margin = V.Space(bottom: 5);
            AutomationProperties.SetLabeledBy(name, label);
            var all = new RadioButton { Content = $"All {Rules.Count} rules in order", IsChecked = true, Margin = V.Space(top: 12) };
            var selected = new RadioButton { Content = $"Only rule {RuleList.SelectedIndex + 1} ({((RuleItem)RuleList.SelectedItem).Kind})", Margin = V.Space(top: 8) };
            if (Rules.Count == 1) all.Visibility = selected.Visibility = Visibility.Collapsed;
            var cancel = V.Button(Words.Get("Cancel"), (s, args) => window.DialogResult = false);
            cancel.IsCancel = true;
            var save = V.Button(Words.Get("Save preset"), (s, args) =>
            {
                string key = name.Text.Trim();
                var rules = selected.IsChecked == true ? new[] { _editing.Copy() } : Rules.Select(rule => rule.Copy()).ToArray();
                // Check even paused rules, but keep their original switches in the saved copy.
                var active = rules.Select(r => { var copy = r.Copy(); copy.On = true; return copy; }).ToArray();
                var set = RuleSet.Compile(active);
                if (set.Problem != null || set.IsEmpty)
                {
                    Dialogs.Info(window, Words.Get("Check the rules"), set.Problem ?? "Fill in a rule before saving it.");
                    return;
                }
                if (Settings.Current.RenamePresets.TryGetValue(key, out var old) &&
                    !Dialogs.Confirm(window, Words.Get("Replace preset?"), $"Replace the saved rules in “{old.Name}”?", Words.Get("Replace preset"), review: true)) return;
                if (!ChangePreset(key, new RenamePreset(key, rules))) { Dialogs.Info(window, Words.Get("Could not save preset"), SaveError); return; }
                window.DialogResult = true;
            }, "Primary");
            save.IsDefault = true;
            save.IsEnabled = false;
            name.TextChanged += (s, args) => save.IsEnabled = RenamePreset.ValidName(name.Text.Trim());
            cancel.Margin = V.Space(right: 10);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = V.Space(top: 16), Children = { cancel, save } };
            var card = new Border { Style = V.StyleOf("Card"), Width = 380, Margin = new Thickness(18), Padding = new Thickness(20),
                LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
                Child = new StackPanel { Children = { Dialogs.Header(title, window.Close), label, name, all, selected, buttons } } };
            window.Content = Dialogs.Shadowed(card);
            window.Loaded += (s, args) => name.Focus();
            if (Dialogs.ShowModal(window) == true)
                _main.Toast(AppData.WritesHeld ? Words.Get("The preset will be saved when recovery releases the drive.") : Words.Get("Preset saved in My presets."));
        }

        static Rule[] NameRule(string template) => new[] { new Rule(RuleKind.Name) { Text = template } };

        static Rule Pattern(string find, string replacement) => new Rule(RuleKind.Replace) { Text = find, With = replacement, Pattern = true };

        static Rule[] Extensions(string from, string to) => new[] { new Rule(RuleKind.Extension) { Case = CaseMode.Keep, FromExtensions = from, Text = to } };
    }
}
