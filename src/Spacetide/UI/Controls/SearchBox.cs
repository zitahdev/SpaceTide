using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// The text box that filters a list: a magnifier, the hint (its Tag) while it is empty, and a cross that empties it
    /// again - as Esc does.  It looks like the segmented filters next to it (Theme.xaml).
    /// </summary>
    public sealed class SearchBox : TextBox
    {
        public static readonly DependencyProperty RegexEnabledProperty = DependencyProperty.Register(
            nameof(RegexEnabled), typeof(bool), typeof(SearchBox), new PropertyMetadata(false,
                (box, e) => ((SearchBox)box).Changed()));
        public bool RegexEnabled
        {
            get => (bool)GetValue(RegexEnabledProperty);
            set => SetValue(RegexEnabledProperty, value);
        }

        /// <summary>Whether the box offers its regular expression switch; a list searched by plain words leaves it out.</summary>
        public bool OffersRegex { get; set; } = true;

        public static readonly DependencyProperty ShowSearchToolsProperty = DependencyProperty.Register(
            nameof(ShowSearchTools), typeof(bool), typeof(SearchBox), new PropertyMetadata(true));
        public bool ShowSearchTools
        {
            get => (bool)GetValue(ShowSearchToolsProperty);
            set => SetValue(ShowSearchToolsProperty, value);
        }

        public string RegexToolTip { get; set; }

        internal enum PatternInput { Filter, List, Replacement }
        internal PatternInput Input { get; set; }
        NameSearch.Query _expression;
        internal string PatternProblem { get; private set; }
        internal string PatternNotice { get; private set; }
        Path _alert;

        // Validate before the typing delay. Keep only expressions, since a normal query can
        // contain relative dates or build a large path cache for one search.
        internal NameSearch.Query ReadQuery()
        {
            if (_expression != null) return _expression;
            var query = new NameSearch.Query(Text, RegexEnabled);
            if (query.IsRegex)
            {
                _expression = query;
                Inspect(query.Regex, query.Problem);
            }
            return query;
        }

        internal bool InvalidQuery => (RegexEnabled || Text.TrimEnd().EndsWith("/", StringComparison.Ordinal)) &&
            ReadQuery() is { IsRegex: true, Problem: not null };

        internal TextFilter ReadFilter(bool allWords = false, bool wildcards = false)
        {
            var filter = new TextFilter(Text, RegexEnabled, allWords, wildcards);
            Inspect(filter.Expression, filter.Problem);
            return filter;
        }

        void Inspect(Regex expression, string problem)
        {
            if (problem != null) PatternProblem = problem;
            else if (expression != null && PatternNotice == null)
            {
                try
                {
                    if (expression.IsMatch(""))
                        PatternNotice = "This expression matches empty text, so unrelated names may match.";
                }
                catch (RegexMatchTimeoutException) { PatternNotice = TextFilter.TooSlow; }
            }
            if (PatternProblem != null || PatternNotice != null) ShowNotice();
        }

        void ShowNotice()
        {
            string message = PatternProblem ?? PatternNotice;
            AutomationProperties.SetHelpText(this, message ?? "");
            if (_alert == null) return;
            _alert.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
            _alert.ToolTip = message;
            _alert.SetResourceReference(Shape.FillProperty, PatternProblem == null ? "Warning" : "DangerBrush");
        }

        public event EventHandler FilterChanged;
        void Changed()
        {
            _expression = null;
            if (PatternProblem != null || PatternNotice != null)
            {
                PatternProblem = PatternNotice = null;
                ShowNotice();
            }
            // Explore accepts a list of patterns. Rename matches the exact text, including spaces.
            if (Input == PatternInput.List && RegexEnabled)
            {
                foreach (var pattern in ItemFilter.Split(Text))
                {
                    Inspect(Patterns.Make(pattern, false, Patterns.MatchMilliseconds, out var problem), problem);
                    if (problem != null) break;
                }
            }
            else if (Input == PatternInput.Replacement)
            {
                string pattern = Text;
                if (pattern.Length > 0 && (Patterns.Unwrap(ref pattern) || RegexEnabled))
                    Inspect(Patterns.Make(pattern, false, Patterns.MatchMilliseconds, out var problem), problem);
            }
            FilterChanged?.Invoke(this, EventArgs.Empty);
        }
        protected override void OnTextChanged(TextChangedEventArgs e)
        {
            base.OnTextChanged(e);
            Changed();
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _alert = GetTemplateChild("PART_PatternAlert") as Path;
            ShowNotice();
            if (GetTemplateChild("PART_Clear") is ButtonBase clear)
                clear.Click += (s, e) =>
                {
                    Clear();
                    Focus();
                };
            // A click on the regular expression switch changes how the text is read, not where you type: the text keeps
            // the keyboard (and its caret).  Space on the switch, reached with Tab, leaves the keyboard on the switch.
            if (GetTemplateChild("PART_Regex") is ButtonBase regex)
            {
                if (!OffersRegex) regex.Visibility = Visibility.Collapsed;
                if (RegexToolTip != null) regex.ToolTip = RegexToolTip;
                regex.Click += (s, e) =>
                {
                    if (!(InputManager.Current.MostRecentInputDevice is KeyboardDevice)) Focus();
                };
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (ShowSearchTools && e.Key == Key.Escape && Text.Length > 0)
            {
                Clear();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
