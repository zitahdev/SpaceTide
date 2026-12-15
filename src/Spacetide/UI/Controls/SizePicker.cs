using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    /// <summary>A compact preset and custom size selector, with an optional comparison and range.</summary>
    public sealed class SizePicker : ContentControl
    {
        internal enum Comparison { AtLeast, MoreThan, AtMost, LessThan, Exactly, Between }

        internal const long Kilobyte = 1L << 10, Megabyte = 1L << 20;
        internal const string InvalidSize = "Enter a valid size. In a range, the first size must be no larger than the second.";
        const long Custom = -1;
        static readonly (string, long)[] Units = { ("Bytes", 1L), ("KB", Kilobyte), ("MB", Megabyte), ("GB", 1L << 30), ("TB", 1L << 40) };
        static readonly (string, Comparison)[] Comparisons =
        {
            ("At least", Comparison.AtLeast), ("More than", Comparison.MoreThan), ("At most", Comparison.AtMost),
            ("Less than", Comparison.LessThan), ("Exactly", Comparison.Exactly), ("Between", Comparison.Between)
        };

        readonly Picker _presets;
        readonly (string Label, long Value)[] _options;
        readonly bool _minimumOnly;
        long _preset;
        (Comparison Match, string Amount, long Unit, string End, long EndUnit) _custom = (Comparison.AtLeast, "1", Megabyte, "10", Megabyte);
        public event EventHandler Changed;

        public SizePicker() : this(minimumOnly: false) { }

        internal SizePicker(bool minimumOnly)
        {
            Focusable = false;
            _minimumOnly = minimumOnly;
            var key = Guid.NewGuid().ToString("N");
            _preset = minimumOnly ? Megabyte : 0;
            string Suffix(string label) => minimumOnly ? label : label + " or more";
            var fixedSizes = new[] { (Suffix("100 KB"), 100 * Kilobyte), (Suffix("1 MB"), Megabyte),
                (Suffix("10 MB"), 10 * Megabyte), (Suffix("100 MB"), 100 * Megabyte), ("Custom…", Custom) };
            _options = minimumOnly ? fixedSizes : new[] { ("Any size", 0L) }.Concat(fixedSizes).ToArray();
            _presets = Picker.Of(minimumOnly ? Words.Get("Smallest file") : Words.Get("Size"), key, _preset, preset =>
            {
                if (preset != Custom && preset != _preset) SelectPreset(preset);
            }, _options);
            _presets.KeepValueWidth(minimumOnly ? 66 : 112);
            _presets.Choices.Last().Click += (s, e) => EditCustom();
            Content = _presets;
        }

        static TextBox Amount(string text)
        {
            var box = new TextBox { MinWidth = 56, Height = 35, Margin = V.Space(right: 6), Text = text };
            static bool DigitsOnly(string entry) => entry.All(c => c >= '0' && c <= '9' || c == '.' || c == ',');
            box.PreviewTextInput += (s, e) => e.Handled = !DigitsOnly(e.Text);
            DataObject.AddPastingHandler(box, (s, e) =>
            {
                if (!(e.DataObject.GetData(DataFormats.UnicodeText) is string value) || !DigitsOnly(value.Trim())) e.CancelCommand();
            });
            return box;
        }

        void EditCustom()
        {
            string title = _minimumOnly ? Words.Get("Custom minimum size") : Words.Get("Custom size");
            var window = Dialogs.NewWindow(Window.GetWindow(this), title);
            var draft = _custom;
            string group = Guid.NewGuid().ToString("N");
            var body = new StackPanel { Width = 386 };
            body.Children.Add(Dialogs.Header(title, window.Close));

            var firstLabel = V.Text("", "Caption");
            var lastLabel = V.Text(Words.Get("Maximum size"), "Caption");
            var first = Amount(draft.Amount);
            var last = Amount(draft.End);
            var apply = V.Button(Words.Get("Apply size"), (s, e) => window.DialogResult = true, "Primary");
            apply.IsDefault = true;
            var problem = V.Text("", "Caption", brush: V.Res("DangerText"));
            problem.TextWrapping = TextWrapping.Wrap;
            problem.Margin = V.Space(top: 8);

            var firstUnit = Picker.Of("", group + "-unit", draft.Unit, unit => draft.Unit = unit, Units);
            var lastUnit = Picker.Of("", group + "-end", draft.EndUnit, unit => draft.EndUnit = unit, Units);
            var firstField = AmountField(firstLabel, first, firstUnit);
            var lastField = AmountField(lastLabel, last, lastUnit);
            AutomationProperties.SetName(last, lastLabel.Text);
            AutomationProperties.SetName(lastUnit, Words.Get("Maximum size unit"));

            if (!_minimumOnly)
            {
                var comparison = Picker.Of(Words.Get("Match"), group, draft.Match, value => { draft.Match = value; Update(); }, Comparisons);
                comparison.Margin = V.Space(bottom: 12);
                body.Children.Add(comparison);
            }
            var fields = new Grid();
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(lastField, 2);
            fields.Children.Add(firstField);
            fields.Children.Add(lastField);
            body.Children.Add(fields);
            body.Children.Add(problem);

            apply.HorizontalAlignment = HorizontalAlignment.Right;
            apply.Margin = V.Space(top: 8);
            body.Children.Add(apply);
            window.KeyDown += (s, e) => { if (e.Key == Key.Escape) window.Close(); };
            var card = new Border
            {
                Style = V.StyleOf("Card"), Padding = new Thickness(20), Margin = new Thickness(18),
                LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale), Child = body
            };
            window.Content = Dialogs.Shadowed(card);
            window.Loaded += (s, e) => { first.Focus(); first.SelectAll(); };
            first.TextChanged += (s, e) => { draft.Amount = first.Text; Update(); };
            last.TextChanged += (s, e) => { draft.End = last.Text; Update(); };
            foreach (var choice in firstUnit.Choices.Concat(lastUnit.Choices)) choice.Checked += (s, e) => Update();

            void Update()
            {
                bool between = draft.Match == Comparison.Between;
                string label = draft.Match switch
                {
                    Comparison.Exactly => Words.Get("Size"),
                    Comparison.AtMost or Comparison.LessThan => Words.Get("Maximum size"),
                    _ => Words.Get("Minimum size")
                };
                firstLabel.Text = label;
                AutomationProperties.SetName(first, label);
                AutomationProperties.SetName(firstUnit, label + " unit");
                lastField.Visibility = between ? Visibility.Visible : Visibility.Collapsed;
                Grid.SetColumnSpan(firstField, between ? 1 : 3);
                apply.IsEnabled = TryBounds(draft.Match, draft.Amount, draft.Unit, draft.End, draft.EndUnit, out _, out _);
                problem.Text = between ? Words.Get("Enter valid sizes with the minimum first.") : Words.Get("Enter a valid size.");
                problem.Visibility = apply.IsEnabled ? Visibility.Hidden : Visibility.Visible;
            }

            Update();
            if (Dialogs.ShowModal(window) == true)
            {
                _custom = draft;
                SelectPreset(Custom);
            }
            else ShowPreset();
        }

        static FrameworkElement AmountField(TextBlock label, TextBox amount, Picker unit)
        {
            label.Margin = V.Space(bottom: 6);
            DockPanel.SetDock(unit, Dock.Right);
            return new StackPanel { Children = { label, new DockPanel { Children = { unit, amount } } } };
        }

        void SelectPreset(long preset)
        {
            _preset = preset;
            ShowPreset();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        void ShowPreset()
        {
            _presets.Choices[Array.FindIndex(_options, option => option.Value == _preset)].IsChecked = true;
            if (_preset != Custom) { _presets.ToolTip = null; return; }
            string unit = Units.First(pair => pair.Item2 == _custom.Unit).Item1;
            string first = $"{_custom.Amount.Trim()} {unit}";
            string lastUnit = Units.First(pair => pair.Item2 == _custom.EndUnit).Item1;
            string last = $"{_custom.End.Trim()} {lastUnit}";
            string description = Comparisons[(int)_custom.Match].Item1 + " " + first;
            string summary = _custom.Match switch
            {
                Comparison.AtLeast => _minimumOnly ? first : "≥ " + first,
                Comparison.MoreThan => "> " + first,
                Comparison.AtMost => "≤ " + first,
                Comparison.LessThan => "< " + first,
                Comparison.Exactly => "= " + first,
                _ => unit == lastUnit ? $"{_custom.Amount.Trim()}–{last}" : $"{first}–{last}"
            };
            if (_custom.Match == Comparison.Between) description += " and " + last;
            _presets.ShowValue(summary, description);
            _presets.ToolTip = description;
        }

        internal bool TryRange(out long minimum, out long maximum)
        {
            if (_preset == Custom) return TryBounds(_custom.Match, _custom.Amount, _custom.Unit, _custom.End, _custom.EndUnit, out minimum, out maximum);
            minimum = _preset;
            maximum = long.MaxValue;
            return true;
        }

        internal string FilterLabel => _preset == 0 ? null : _preset == Custom
            ? _presets.ToolTip as string : _options.First(option => option.Value == _preset).Label;

        internal void ClearFilter()
        {
            if (!_minimumOnly && _preset != 0) SelectPreset(0);
        }

        internal static bool TryBounds(Comparison comparison, string amount, long unit, string end, long endUnit, out long minimum, out long maximum)
        {
            minimum = 0;
            maximum = long.MaxValue;
            if (!TryBytes(amount, unit, out decimal bytes)) return false;
            decimal low = 0, high = long.MaxValue;
            switch (comparison)
            {
                case Comparison.AtLeast: low = decimal.Ceiling(bytes); break;
                case Comparison.MoreThan: low = decimal.Floor(bytes) + 1; break;
                case Comparison.AtMost: high = decimal.Floor(bytes); break;
                case Comparison.LessThan: high = decimal.Ceiling(bytes) - 1; break;
                case Comparison.Exactly: low = decimal.Ceiling(bytes); high = decimal.Floor(bytes); break;
                case Comparison.Between:
                    if (!TryBytes(end, endUnit, out decimal last)) return false;
                    low = decimal.Ceiling(bytes);
                    high = decimal.Floor(last);
                    break;
            }
            if (low > high) return false;
            minimum = (long)low;
            maximum = (long)high;
            return true;
        }

        static bool TryBytes(string amount, long unit, out decimal bytes)
        {
            bytes = 0;
            if (!decimal.TryParse(amount.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
                || value > long.MaxValue / (decimal)unit) return false;
            bytes = value * unit;
            return bytes <= long.MaxValue;
        }

#if TESTS
        internal void SetPresetForTest(long value) => SelectPreset(value);

        internal void SetCustomForTest(Comparison comparison, string amount, string end = null)
        {
            _custom = (comparison, amount, 1L, end ?? _custom.End, 1L);
            SelectPreset(Custom);
        }
#endif
    }
}
