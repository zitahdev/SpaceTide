using System;
using System.Text.RegularExpressions;

namespace Spacetide.Core
{
    internal sealed class TextFilter
    {
        readonly string _text;
        readonly string[] _words;
        readonly Regex _regex;
        internal Regex Expression { get; }
        internal string Problem { get; private set; }
        internal const string TooSlow = "This pattern took too long. Try a simpler expression.";

        internal TextFilter(string text, bool regex, bool allWords = false, bool wildcards = false)
        {
            _text = (text ?? "").Trim();
            if (_text.Length == 0) return;
            bool isRegex = Patterns.Unwrap(ref _text) || regex;
            bool glob = !isRegex && wildcards && (_text.Contains("*") || _text.Contains("?"));
            if (glob)
            {
                _text = @"\A" + Regex.Escape(_text).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z";
            }
            if (isRegex || glob)
            {
                _regex = Patterns.Make(_text, false, Patterns.MatchMilliseconds, out string problem);
                if (isRegex) Expression = _regex;
                Problem = problem;
            }
            else if (allWords) _words = _text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        internal bool Matches(string value)
        {
            if (Problem != null) return false;
            value ??= "";
            if (_regex != null)
            {
                try { return _regex.IsMatch(value); }
                catch (RegexMatchTimeoutException) { Problem = TooSlow; return false; }
            }
            if (_words == null) return value.IndexOf(_text, StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (string word in _words)
                if (value.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }
    }
}
