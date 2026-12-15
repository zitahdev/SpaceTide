using System;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Rename;
using PartKind = Spacetide.Core.Organize.Organizer.CompiledTemplate.PartKind;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
        static (string Token, string Label, string Example) Variable(PartKind kind) => kind switch
        {
            PartKind.Name => ("name", "Name without extension", "IMG_1234"),
            PartKind.Original => ("original name", "Name before any rules", "IMG_1234"),
            PartKind.Ext => ("extension", "Extension without dot", "JPG"),
            PartKind.Number => ("number", "Number in list order", "01"),
            PartKind.FolderNumber => ("folder number", "Number starting over in each folder", "01"),
            PartKind.Folder => ("folder", "Containing folder", "Holiday"),
            PartKind.Kind => ("file type", "File type group", "Images"),
            PartKind.Size => ("size bytes", "File size in bytes", "245760"),
            PartKind.Date => ("date modified", "Windows date modified", "2024-07-15"),
            PartKind.Created => ("date created", "Windows date created", "2024-07-16"),
            PartKind.Taken => ("date taken", "Photo EXIF or video creation date", "2024-07-12"),
            PartKind.TakenOrModified => ("date taken or modified", "Prefer date taken, else use modified", "2024-07-15"),
            PartKind.Camera => ("camera model", "Camera model", "Canon EOS 5D"),
            PartKind.Track => ("track number", "Track number", "03"),
            PartKind.Artist => ("artist", "Artist", "Ella Fitzgerald"),
            PartKind.Title => ("title", "Song or document title", "Blue Skies"),
            PartKind.Album => ("album", "Album", "Songbook"),
            _ => default
        };

        static string DescribeTemplate(RuleItem item)
        {
            var parts = item.Template.Parts;
            if (parts == null) return item.Rule.Text;
            var description = new StringBuilder();
            foreach (var part in parts)
                if (part.Kind == PartKind.Literal) description.Append(part.Text);
                else description.Append('[').Append(Variable(part.Kind).Label).Append(']');
            return description.ToString();
        }

        static string TakenSource(FileTags tags) => tags == null || tags.Taken == 0
            ? "Photo EXIF date taken or digitized, or video creation date"
            : tags.TakenFrom switch
            {
                FileTags.DateSource.Digitized => "EXIF date digitized (may be the scan date)",
                FileTags.DateSource.Video => "Video creation date",
                _ => "EXIF date taken (original)"
            };

        static string ExplainReads(RuleSet rules)
        {
            var fields = rules.EmbeddedFields().Distinct().ToArray();
            if (fields.Length == 0) return "";
            var numbers = fields.Select(x => x.Rule).Distinct().ToArray();
            string who = numbers.Length == 1 ? $"Rule {numbers[0]} needs " :
                numbers.Length <= 4 ? "Rules " + string.Join(", ", numbers) + " need " : $"{numbers.Length} rules need ";
            var keys = fields.Select(x => x.Field).Distinct().ToArray();
            if (keys.All(k => k is PartKind.Taken or PartKind.TakenOrModified))
                return who + "the date taken from photo EXIF or video headers. " +
                    (keys.Contains(PartKind.TakenOrModified) ? "Date taken or modified uses the Windows date if this is missing."
                        : "Windows date modified is available without opening files.");
            if (keys.Length == 1 && keys[0] == PartKind.Camera)
                return who + "the camera model stored in the photo’s EXIF data.";
            string names = string.Join(", ", keys.Select(k => Variable(k).Token));
            return who + "tags stored inside files (" + names + "). Windows doesn’t include these in the folder listing.";
        }

        void RuleGuide_Click(object sender, RoutedEventArgs e)
        {
            const string title = "Guide to rules and variables";
            var window = Dialogs.NewWindow(_main, title);
            var body = new StackPanel { Margin = V.Space(right: 14) };
            void Line(string text, bool heading = false)
            {
                var block = V.Text(text, heading ? "H3" : "Sub");
                block.Margin = V.Space(top: heading ? 16 : 5);
                body.Children.Add(block);
            }
            void Row(string label, string description, string example = null)
            {
                var row = new DockPanel { Margin = V.Space(top: 6) };
                var field = V.Text(label);
                field.Width = 170;
                row.Children.Add(field);
                if (example != null)
                {
                    var value = V.Text(example, brush: V.Res("Accent2"));
                    value.Width = 114;
                    DockPanel.SetDock(value, Dock.Right);
                    row.Children.Add(value);
                }
                row.Children.Add(V.Text(description, "Sub"));
                body.Children.Add(row);
            }
            Line(Words.Get("Start with Presets for a common task, or choose + Add a rule. A rule makes one change to every matching name. Select a file to follow it through the rules from top to bottom."));
            Line(Words.Get("For example, replace IMG with Trip, then add a number. Switch a rule off to compare, or use the arrows to change the order."));
            Line("IMG.jpg   →   Trip.jpg   →   Trip 01.jpg");
            Line(Words.Get("Build a new name"), true);
            Line("Choose New name, then Insert variable or type { to see suggestions. Use the arrow keys and Tab or Enter to insert one. Escape closes the list. Type spaces or words between variables. The extension stays.");
            Line("Trip {date modified} {number:3}   →   Trip 2024-07-15 001.jpg");
            Line(Words.Get("Which date should I use?"), true);
            Row("{date modified}", Words.Get("Windows last change time. Shown in the Last change column."));
            Row("{date created}", Words.Get("When Windows created this copy. Copying can change the date."));
            Row("{date taken}", Words.Get("Photo EXIF original date, then date digitized, or video creation time. A scan can record the scanning date."));
            Row("{date taken or modified}", Words.Get("Use the recorded date when available. Otherwise use Windows date modified. Check the source below the editor."));
            Line(Words.Get("Windows dates come from the folder listing. Date taken can take longer because SpaceTide opens each relevant file. It checks up to the first 64 KB of a photo or looks for the creation date in a video header."));
            Line(Words.Get("Rules that need details inside files automatically sample up to eight files and the selected file. Select a file to see its example."));
            Line(Words.Get("Choose Preview all names to check the remaining files and name conflicts. Rename stays disabled until the check finishes. Items missing a required value keep their names."));
            Line(Words.Get("Full previews can skip unchanged photos without usable tags on local NTFS drives. SpaceTide saves only fingerprints of those files, without names, paths or photo contents."));
            Line(Words.Get("Other variables"), true);
            foreach (PartKind kind in Enum.GetValues(typeof(PartKind)))
            {
                if (kind is PartKind.Literal or PartKind.Date or PartKind.Created or PartKind.Taken or PartKind.TakenOrModified) continue;
                var (key, label, example) = Variable(kind);
                Row("{" + key + "}", label, example);
            }
            Line(Words.Get("What each rule does"), true);
            foreach (var (_, name, tip) in Kinds) Row(name, tip);
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Min(540, Math.Max(180, SystemParameters.WorkArea.Height / MainWindow.UiScale - 200)) };
            var close = V.Button(Words.Get("Close"), (s, args) => window.Close());
            close.IsCancel = true;
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Margin = V.Space(top: 14);
            var card = new Border { Style = V.StyleOf("Card"), Width = 620, Margin = new Thickness(18), Padding = new Thickness(20),
                LayoutTransform = new System.Windows.Media.ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
                Child = new StackPanel { Children = { Dialogs.Header(title, window.Close), scroll, close } } };
            window.Content = Dialogs.Shadowed(card);
            Dialogs.ShowModal(window);
        }

        RuleSet.Example _example;
        FileTags _exampleTags;

        void ShowVariables(RuleSet.Example example, FileTags tags)
        {
            _example = example;
            _exampleTags = tags;
            UpdateGuide();
        }

        void UpdateGuide()
        {
            bool date = _editing?.Kind == RuleKind.Date;
            VariableGuide.Visibility = date || _editing?.Kind == RuleKind.Name ? Visibility.Visible : Visibility.Collapsed;
            if (VariableGuide.Visibility != Visibility.Visible) return;
            var runs = VariableGuide.Inlines;
            runs.Clear();
            if (date)
            {
                runs.Add(_editing.Of == DateOf.Taken ? TakenSource(_exampleTags) + ". Items without this date keep their names." :
                    _editing.Of == DateOf.Made ? "Windows date created on this drive. Copying a file can change this date." :
                    "Windows date modified, shown in the Last change column.");
            }
            else
            {
                var parts = ((RuleItem)RuleList.SelectedItem).Template.Parts;
                string[] values = null;
                _example?.Values.TryGetValue(RuleList.SelectedIndex, out values);
                bool embedded = false;
                if (parts != null)
                    for (int i = 0; i < parts.Count; i++)
                    {
                        var kind = parts[i].Kind;
                        if (kind == PartKind.Literal) continue;
                        string label = Variable(kind).Label;
                        if (kind == PartKind.Taken) label = TakenSource(_exampleTags);
                        if (kind == PartKind.TakenOrModified && values?.Length == parts.Count && values[i] != null)
                            label = _exampleTags?.Taken > 0 ? TakenSource(_exampleTags) : Words.Get("Windows date modified (no date taken)");
                        embedded |= kind >= PartKind.Taken && kind != PartKind.TakenOrModified;
                        runs.Add(new Run("{" + parts[i].Token + "}") { Foreground = V.Res("Accent2") });
                        runs.Add("  " + label);
                        if (values?.Length == parts.Count && values[i] != null)
                            runs.Add(new Run(" → " + values[i]) { Foreground = V.Res("Text") });
                        runs.Add("       ");
                    }
                if (parts == null) runs.Add("Choose a suggestion or type } to finish a variable.");
                else if (embedded) runs.Add("Missing required details leave the name unchanged.");
                else if (runs.Count == 0) runs.Add("For example, Trip {number} gives Trip 01, Trip 02…");
            }
            VariableGuide.ToolTip = VariableGuide.Text;
        }

        static readonly (string Format, string Example)[] DateFormats = {
            ("yyyy-MM-dd HH.mm.ss", "2024-07-12 14.32.07"), ("yyyyMMdd", "20240712"),
            ("yyyy-MM", "2024-07"), ("yyyy", "2024"), ("HH.mm.ss", "14.32.07")
        };

        static Button VariablePicker(TextBox template)
        {
            var button = new Button
            {
                Content = Words.Get("Insert variable…"), ClickMode = ClickMode.Press, Height = RowHeight, FontSize = 12.5,
                Padding = V.Space(left: 8, right: 8, bottom: 2),
                ToolTip = Words.Get("Pick a value for each item. Insert at the cursor or replace the selected text.")
            };
            button.Click += (s, e) => ButtonMenu.Toggle(button, () =>
            {
                int start = template.SelectionStart, length = template.SelectionLength;
                var menu = new ContextMenu();
                void Heading(string text) => menu.Items.Add(new MenuItem { Header = text, Style = (Style)button.FindResource("MenuHeading") });
                void Add(ItemsControl parent, PartKind kind, string format = null, string example = null)
                {
                    var (key, label, sample) = Variable(kind);
                    string token = "{" + key + (format == null ? "" : ":" + format) + "}";
                    var item = new MenuItem { Header = label, InputGestureText = token + "  →  " + (example ?? sample) };
                    AutomationProperties.SetName(item, label + ", " + item.InputGestureText);
                    item.Click += (sender, args) =>
                    {
                        template.Select(start, length);
                        template.SelectedText = token;
                        template.Select(start + token.Length, 0);
                        template.Dispatcher.BeginInvoke(new Action(() => template.Focus()), DispatcherPriority.Input);
                    };
                    parent.Items.Add(item);
                }
                Heading(Words.Get("Insert at the cursor or replace selected text"));
                Add(menu, PartKind.Name);
                Add(menu, PartKind.Original);
                Add(menu, PartKind.Number);
                Add(menu, PartKind.FolderNumber);
                Add(menu, PartKind.Folder);
                Add(menu, PartKind.Kind);
                Add(menu, PartKind.Ext);
                Add(menu, PartKind.Size);
                Heading(Words.Get("Windows dates from the file or folder"));
                Add(menu, PartKind.Date);
                Add(menu, PartKind.Created);
                Heading(Words.Get("Reads inside files once. Items missing a value keep their names."));
                Add(menu, PartKind.Taken);
                Add(menu, PartKind.TakenOrModified);
                Add(menu, PartKind.Camera);
                var music = new MenuItem { Header = Words.Get("Music and document tags") };
                foreach (var kind in new[] { PartKind.Track, PartKind.Artist, PartKind.Title, PartKind.Album }) Add(music, kind);
                menu.Items.Add(music);
                menu.Items.Add(new Separator());
                var formats = new MenuItem { Header = Words.Get("Date, time and number formats") };
                foreach (var kind in new[] { PartKind.Date, PartKind.Created, PartKind.Taken, PartKind.TakenOrModified })
                    foreach (var (format, example) in DateFormats) Add(formats, kind, format, example);
                Add(formats, PartKind.Number, "3", "001");
                Add(formats, PartKind.FolderNumber, "3", "001");
                Add(formats, PartKind.Track, "3", "003");
                menu.Items.Add(formats);
                return menu;
            });
            return button;
        }
    }
}
