using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
        // Rows describe the whole sequence even when only one rule's fields are open.
        sealed class RuleItem : INotifyPropertyChanged
        {
            public int Number { get; }
            public Rule Rule { get; private set; }
            public bool Enabled => Rule.On;
            public string Kind => Array.Find(Kinds, k => k.Kind == Rule.Kind).Name;
            public string SwitchName => $"Enable {Kind} rule {Number}";
            public string Description => Describe(Rule);
            string _templateText;
            Organizer.CompiledTemplate _template;
            public Organizer.CompiledTemplate Template
            {
                get
                {
                    string text = Rule.Text ?? "";
                    if (_templateText != text)
                    {
                        _templateText = text;
                        _template = Organizer.CompiledTemplate.Compile(text, true);
                    }
                    return _template;
                }
            }
            public bool Problem { get; private set; }
            public string Explanation => _after == null ? _tip : $"{_before}\n→ {_after}";
            public Visibility Arrow => _after != null ? Visibility.Visible : Visibility.Collapsed;
            string _before, _after, _status, _tip;

            public RuleItem(int number, Rule rule)
            {
                Number = number;
                Rule = rule;
            }

            public event PropertyChangedEventHandler PropertyChanged;
            public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
            public void RefreshDescription() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));

            public void SetRule(Rule rule)
            {
                if (Rule == rule) return;
                Rule = rule;
                Refresh();
            }

            public void Show(string before, string after, string status, string tip, bool problem)
            {
                if (before == _before && after == _after && _status == status && tip == _tip && Problem == problem) return;
                _before = before;
                _after = after;
                _status = status;
                _tip = tip;
                Problem = problem;
                Refresh();
            }

            // WPF requests the diff only for visible steps, as in the file preview.
            public NameLine Result
            {
                get
                {
                    if (_after == null)
                        return new NameLine { Parts = Array.Empty<NamePart>(), Note = _status, NoteBrush = V.Res(Problem ? "DangerText" : "Muted") };
                    NameDiff.Compare(_before, _after, out _, out var added);
                    return new NameLine { Parts = added, KeepInView = true, Text = V.Res("Text") };
                }
            }

            string Describe(Rule r)
            {
                string Quote(string text) => text == " " ? "a space" : $"“{text}”";
                string position = r.AtEnd ? "after" : "before";
                string Separator() => r.With == " " ? "" : string.IsNullOrEmpty(r.With) ? ", no separator" : $", separated by {Quote(r.With)}";
                switch (r.Kind)
                {
                    case RuleKind.Replace:
                        if (string.IsNullOrEmpty(r.Text)) return "Enter text to find";
                        string find = (r.Pattern || Slashed(r.Text) ? "Pattern " : "") + Quote(r.Text);
                        return (string.IsNullOrEmpty(r.With) ? "Remove " + find : find + " → " + Quote(r.With)) +
                            (r.MatchCase ? ", match case" : "") + (r.WholeName ? ", include extension" : "") + (r.KeepSpaces ? ", keep spaces" : "");
                    case RuleKind.Add:
                        return string.IsNullOrEmpty(r.Text) ? "Enter text to add" : $"{Quote(r.Text)} {position} the name";
                    case RuleKind.Remove:
                        return $"{(r.AtEnd ? "Last" : "First")} {r.Count} {(r.Count == 1 ? "character" : "characters")}";
                    case RuleKind.Number:
                        return $"Start at {r.Start} {position} the name" + (r.Digits > 0 ? $", {r.Digits} {(r.Digits == 1 ? "digit" : "digits")}" : "") +
                            (r.PerFolder ? ", restart per folder" : "") + Separator();
                    case RuleKind.Date:
                        string date = r.Of == DateOf.Taken ? "Date taken" : r.Of == DateOf.Made ? "Created" : "Last changed";
                        return $"{date} {position} the name ({(string.IsNullOrWhiteSpace(r.Text) ? "yyyy-MM-dd" : r.Text)})" + Separator();
                    case RuleKind.Extension when r.Case == CaseMode.Keep:
                        string from = string.IsNullOrWhiteSpace(r.FromExtensions) ? "Any extension" : r.FromExtensions;
                        string to = r.Text.Trim().TrimStart('.');
                        return to.Length == 0 ? "Enter a new extension" : $"{from} → .{to}";
                    case RuleKind.Extension:
                    case RuleKind.Case:
                        return r.Case == CaseMode.Upper ? "UPPER CASE" : r.Case == CaseMode.Title ? "Title Case" :
                            r.Case == CaseMode.Sentence ? "Sentence case" : "lower case";
                    case RuleKind.Tidy:
                        return "Clean up spaces, dots, underscores and copy markers";
                    default:
                        return string.IsNullOrWhiteSpace(r.Text) ? "Enter a name or insert a variable" : DescribeTemplate(this);
                }
            }
        }

        int _exampleVersion, _problemRule = -1;

        void ResetExample()
        {
            foreach (RuleItem item in RuleList.Items)
                item.Show(null, null, item.Enabled ? "…" : "Off", null, false);
            ShowVariables(null, null);
        }

        static string RuleError(string reason) => reason switch
        {
            "it does not say its track" => Words.Get("Missing track number"),
            "it does not say its file size" => Words.Get("File size unavailable"),
            "it does not say its title" => Words.Get("Missing title"),
            "it does not say its album" => Words.Get("Missing album"),
            "it does not say its artist" => Words.Get("Missing artist"),
            "it does not say when it was taken" => Words.Get("Missing date taken"),
            "it does not say the camera it was taken with" => Words.Get("Missing camera model"),
            _ => reason
        };

        void ShowRuleProblem(int index, string error, bool specific)
        {
            _problemRule = index;
            RuleWarning.Visibility = index >= 0 ? Visibility.Visible : Visibility.Collapsed;
            SizeRules();
            if (index < 0) return;
            FixRule.Content = $"Fix rule {index + 1}";
            FixRule.ToolTip = Words.Get("Select this rule to edit it or turn it off.");
            string action = specific ? Words.Get("Later rules are skipped for this item. Edit or turn off this rule.")
                                     : Words.Get("Preview paused. Edit or turn off this rule to continue.");
            RuleProblem.Text = specific ? RuleError(error).TrimEnd('.') + ". " + action : action + " " + error;
            RuleProblem.ToolTip = RuleProblem.Text;
        }

        void Example_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_running || _planning || _filtering || _shown == null) return;
            if (List.SelectedItem is Row row && _shown.State[row.Index] == FileState.Pending) Replan();
            else ShowExample();
        }

        // A mixed folder often starts with an unrelated file. Prefer a change on this page until
        // the user picks an item, without altering file selection or constructing any preview rows.
        int ExampleIndex(RenamePlan plan)
        {
            if (List.SelectedItem is Row row) return row.Index;
            int end = _pageOffset + _rows.Count;
            for (int position = _pageOffset; position < end; position++)
            {
                int i = _included?[position] ?? position;
                if (RenamePlan.WillRename(plan.State[i]) || plan.State[i] == FileState.Renamed) return i;
            }
            return _included?[_pageOffset] ?? _pageOffset;
        }

        async void ShowExample()
        {
            int version = ++_exampleVersion;
            var plan = _shown;
            int problem = plan?.ProblemRule ?? -1;
            int count = Rules.Count;
            bool sample = _list.Count == 0;
            int index = -1;
            string name = null, reason = null;
            FileTags tags = null;
            RuleSet.Example example = null;
            if (count == 0) reason = "";
            else if (plan?.Problem != null) reason = plan.Problem;
            else if (sample) name = "IMG_20240715_143207.JPG";
            else if (MatchCount == 0) reason = Words.Get("No matching items");
            else if (plan == null) reason = Words.Get("Preparing preview…");
            else
            {
                index = ExampleIndex(plan);
                name = plan.List.Name[index];
                tags = plan.List.Tags[index];
                if (plan.State[index] == FileState.Protected) reason = Words.Get("Protected item");
                else if (plan.State[index] == FileState.Gone) reason = Words.Get("Item no longer available");
            }

            if (reason == null && plan != null)
            {
                example = new RuleSet.Example(count);
                if (sample)
                {
                    long time = new DateTime(2024, 7, 15, 14, 32, 7).ToFileTime();
                    tags = new FileTags { Taken = time, Camera = "Camera" };
                    plan.Rules.Apply(name, time, time, tags, "Photos",
                        0, 1, 0, 1, out example.Error, false, example, 245760);
                }
                else if (plan.Numbers && MatchCount > 4000)
                {
                    var included = _included;
                    await Task.Run(() => plan.ShowSteps(index, included, example));
                    if (version != _exampleVersion) return;
                }
                else plan.ShowSteps(index, _included, example);
            }
            DisplayExample(name, tags, example, reason, problem, sample);
        }

        void DisplayExample(string name, FileTags tags, RuleSet.Example example, string reason, int problem, bool sample)
        {
            int failed = example?.FailedAt ?? -1;
            ShowRuleProblem(problem >= 0 ? problem : failed, problem >= 0 ? reason : example?.Error, failed >= 0);
            ShowVariables(example, tags);
            ExampleLabel.Text = reason != null ? "" : sample ? Words.Get("Sample") : Words.Get("Example");
            ExampleName.Text = problem >= 0 ? Words.Get("Preview paused") : reason ?? name;
            ExampleName.ToolTip = reason ?? $"{name}\nEach step uses the previous result. Select an item above to follow its name before conflicts are resolved.";
            string before = name;
            for (int i = 0; i < Rules.Count; i++)
            {
                var item = (RuleItem)RuleList.Items[i];
                string after = example?.After[i];
                string status = !item.Enabled ? Words.Get("Off") : i == problem ? Words.Get("Check this rule") :
                    i > _problemRule && _problemRule >= 0 ? $"Skipped until rule {_problemRule + 1} is fixed or off" :
                    reason != null ? "—" : failed == i ? RuleError(example.Error) :
                    after == null ? Words.Get("Not set") : after == before ? Words.Get("No change") : after.Length == 0 ? Words.Get("Empty name") : null;
                string tip = i == problem ? reason : status == "No change" ? before : status;
                item.Show(before, status == null ? after : null, status, tip, i == problem || example?.FailedAt == i);
                if (after != null) before = after;
            }
        }
    }
}
