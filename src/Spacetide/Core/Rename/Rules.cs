using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Spacetide.Core.Organize;
using PartKind = Spacetide.Core.Organize.Organizer.CompiledTemplate.PartKind;

namespace Spacetide.Core.Rename
{
    public enum RuleKind { Replace, Add, Remove, Number, Date, Case, Extension, Tidy, Name }

    /// <summary>Which day the Date rule writes: when the file was last changed, when it was made (on this disk), or
    /// when the photo or film in it was taken, as the file itself says.</summary>
    public enum DateOf { Changed, Made, Taken }

    /// <summary>
    /// One step of a rename: the rules of the Rename page are carried out from the top, each
    /// on what the one before it made of the name.  All but <see cref="RuleKind.Extension"/> work on the name
    /// without its extension, which stays.
    /// </summary>
    public sealed class Rule
    {
        public RuleKind Kind;
        public bool On = true;
        /// <summary>Replace: what to find.  Add: the text.  Date: its format.  Extension: the new one.  Name: the template.</summary>
        public string Text = "";
        /// <summary>Extension replacement: match these extensions. Blank matches every file.</summary>
        public string FromExtensions = "";
        /// <summary>Replace: what it becomes.  Number and Date: what stands between it and the name.</summary>
        public string With = "";
        /// <summary>Replace: capitals must match / the text to find is a regular expression (one written /between
        /// slashes/ is anyway: a name cannot hold a slash, so nothing else can be meant).</summary>
        public bool MatchCase, Pattern;
        public bool KeepSpaces;
        /// <summary>Replace: the name is searched with its extension (photo.jpeg, not only photo), so that a pattern's
        /// $ is the very end of the name and the extension can be changed with the rest.</summary>
        public bool WholeName;
        /// <summary>Add, Number, Date: after the name instead of before it.  Remove: from the end.</summary>
        public bool AtEnd;
        /// <summary>Remove: how many characters.</summary>
        public int Count = 1;
        /// <summary>Number: the first number, and how many digits (0: as many as the last number needs).</summary>
        public int Start = 1, Digits;
        /// <summary>Number: each folder's files are numbered from the start.</summary>
        public bool PerFolder;
        /// <summary>Date: which day - last changed, made, or taken (what the file says of itself).</summary>
        public DateOf Of;
        /// <summary>Case: the letters of the name.  Extension: of the extension (Keep: it becomes <see cref="Text"/>).</summary>
        public CaseMode Case;

        public Rule(RuleKind kind)
        {
            Kind = kind;
            switch (kind)
            {
                case RuleKind.Number: With = " "; AtEnd = true; break;
                case RuleKind.Date: Text = "yyyy-MM-dd"; With = " "; break;
                case RuleKind.Case: Case = CaseMode.Lower; break;
                case RuleKind.Extension: Case = CaseMode.Lower; break;
                case RuleKind.Name: Text = "{name}"; break;
            }
        }

        /// <summary>The rule as it is now, for a plan worked out on another thread while this one is edited further.</summary>
        public Rule Copy() => (Rule)MemberwiseClone();
    }

    /// <summary>
    /// The rules that are switched on and filled in, made ready once - patterns compiled, formats tried - and then
    /// applied to any number of names, from several threads at once.
    /// <para>What limits a plan of many files is the strings it makes, so a name is worked on in a buffer the thread
    /// keeps (<see cref="Work"/>): text found, put in, taken out and numbered there, and one string made at the end -
    /// none at all for a name the rules leave as it is.  Only what .NET does in strings alone (regular expressions,
    /// title case, date formats, the placeholders) goes through a string on the way.</para>
    /// </summary>
    public sealed class RuleSet
    {
        sealed class Step
        {
            public int Index;        // position before omitting empty and switched-off rules
            public Rule R;
            public string Find;      // Replace: the text to find (a regular expression without its slashes)
            public Regex Regex;
            public Replacement Into; // Replace, with a regular expression: what each match becomes
            public string Ext;       // Extension: the new one with its dot, or null
            public string[] FromExtensions;
            public bool NeedsKind;   // Name: the template asks for {kind}
            public bool NeedsExtension;
            public string DateFmt;   // Date: resolved format string
            public Organizer.CompiledTemplate Template; // Name: pre-parsed template
        }

        readonly List<Step> _steps = new List<Step>();

        /// <summary>A rule that cannot work as written (a pattern or format that is not valid), in words; null when all can.</summary>
        public string Problem { get; private set; }
        /// <summary>Which rule that is, by its place in the list given.</summary>
        public int ProblemRule { get; private set; } = -1;
        /// <summary>Some rule numbers the files: all of them in one series, or each folder's from the start.</summary>
        public bool Numbers { get; private set; }
        public bool NumbersPerFolder { get; private set; }
        /// <summary>No rule would change anything.</summary>
        public bool IsEmpty => _steps.Count == 0;
        /// <summary>A rule asks what the files say of themselves (<see cref="FileTags"/>): when a photo was taken, a song's artist ...</summary>
        public bool NeedsTags => Sources != FileTags.Sources.None;
        internal FileTags.Sources Sources { get; private set; }

        // Explain reads from the compiled rules so disabled steps and escaped braces never appear.
        internal IEnumerable<(int Rule, PartKind Field)> EmbeddedFields()
        {
            foreach (var step in _steps)
            {
                if (step.R.Kind == RuleKind.Date && step.R.Of == DateOf.Taken)
                    yield return (step.Index + 1, PartKind.Taken);
                if (step.Template == null) continue;
                foreach (var part in step.Template.Parts)
                    if (part.Kind >= PartKind.Taken) yield return (step.Index + 1, part.Kind);
            }
        }

        /// <summary>The same, of rules not made ready yet: one that is switched on asks.</summary>
        public static bool WantsTags(IEnumerable<Rule> rules)
        {
            foreach (var r in rules)
                if (r.On && (r.Kind == RuleKind.Date && r.Of == DateOf.Taken || r.Kind == RuleKind.Name && TagPlaceholder.IsMatch(r.Text ?? ""))) return true;
            return false;
        }

        static readonly Regex TidyPattern = new Regex(@"^copy of |\s+-\s+copy(\s*\(\d+\))?$|\s*\(\d+\)$|[._]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal const string PatternTimedOut = "the pattern took too long on this name";
        /// <summary>The placeholders a file's own notes fill in.</summary>
        internal static readonly Regex TagPlaceholder = new Regex(@"\{\s*(taken|date taken( or modified)?|camera( model)?|artist|title|album|track( number)?)\s*[:}]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static RuleSet Compile(IList<Rule> rules)
        {
            var set = new RuleSet();
            for (int i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                if (!r.On) continue;
                var step = new Step { R = r, Index = i };
                string problem = null;
                switch (r.Kind)
                {
                    case RuleKind.Replace:
                        string find = r.Text ?? "";
                        bool pattern = Patterns.Unwrap(ref find) || r.Pattern;
                        if (find.Length == 0) continue;
                        step.Find = find;
                        if (pattern)
                        {
                            step.Regex = Patterns.Make(find, r.MatchCase, Patterns.MatchMilliseconds, out string why);
                            if (why != null) problem = "The pattern to find cannot be used. " + why;
                            else step.Into = Replacement.Read(step.Regex, r.With, out problem);
                        }
                        break;
                    case RuleKind.Add:
                        if (string.IsNullOrEmpty(r.Text)) continue;
                        break;
                    case RuleKind.Remove:
                        if (r.Count <= 0) continue;
                        break;
                    case RuleKind.Number:
                        if (r.PerFolder) set.NumbersPerFolder = true;
                        else set.Numbers = true;
                        break;
                    case RuleKind.Date:
                        step.DateFmt = DateFormat(r);
                        try { DateTime.Now.ToString(step.DateFmt, CultureInfo.InvariantCulture); }
                        catch (FormatException) { problem = "The date format is not one .NET understands (try yyyy-MM-dd)."; }
                        if (r.Of == DateOf.Taken) set.Sources |= FileTags.Sources.Photo | FileTags.Sources.Video;
                        break;
                    case RuleKind.Case:
                        if (r.Case == CaseMode.Keep) continue;
                        break;
                    case RuleKind.Extension:
                        if (r.Case == CaseMode.Keep)
                        {
                            string ext = (r.Text ?? "").Trim().TrimStart('.');
                            if (ext.Length == 0) continue;
                            step.Ext = "." + ext;
                            if (!string.IsNullOrWhiteSpace(r.FromExtensions))
                            {
                                var sources = new List<string>();
                                foreach (string entry in ItemFilter.Split(r.FromExtensions))
                                {
                                    string source = entry.TrimStart('.');
                                    if (source.Length > 0) sources.Add("." + source);
                                }
                                if (sources.Count == 0) problem = "Enter the extensions to replace, such as jpeg; jpe, or leave From blank.";
                                else step.FromExtensions = sources.ToArray();
                            }
                        }
                        break;
                    case RuleKind.Name:
                        if (string.IsNullOrWhiteSpace(r.Text)) continue;
                        step.Template = Organizer.CompiledTemplate.Compile(r.Text, allowTags: true);
                        if (step.Template.CompileError != null) problem = "The new name: " + step.Template.CompileError + ".";
                        else foreach (var part in step.Template.Parts)
                        {
                            switch (part.Kind)
                            {
                                case PartKind.Kind: step.NeedsKind = true; break;
                                case PartKind.Ext: step.NeedsExtension = true; break;
                                case PartKind.Number: set.Numbers = true; break;
                                case PartKind.FolderNumber: set.NumbersPerFolder = true; break;
                                case PartKind.TakenOrModified:
                                case PartKind.Taken: set.Sources |= FileTags.Sources.Photo | FileTags.Sources.Video; break;
                                case PartKind.Camera: set.Sources |= FileTags.Sources.Photo; break;
                                case PartKind.Title:
                                    set.Sources |= FileTags.Sources.Document;
                                    goto case PartKind.Artist;
                                case PartKind.Artist: case PartKind.Track: case PartKind.Album:
                                    set.Sources |= FileTags.Sources.Audio | FileTags.Sources.Video;
                                    break;
                            }
                        }
                        break;
                }
                if (problem != null)
                {
                    if (set.Problem == null)
                    {
                        set.Problem = problem;
                        set.ProblemRule = i;
                    }
                    continue;
                }
                set._steps.Add(step);
            }
            return set;
        }

        static string DateFormat(Rule r) => string.IsNullOrWhiteSpace(r.Text) ? "yyyy-MM-dd" : r.Text;

        static bool MatchesExtension(string[] sources, string name, int dot, string ext)
        {
            string text = ext ?? name;
            int start = ext == null ? dot : 0;
            int length = text.Length - start;
            foreach (string source in sources)
                if (length == source.Length && string.Compare(text, start, source, 0, length, StringComparison.OrdinalIgnoreCase) == 0)
                    return true;
            return false;
        }

        static int DigitsFor(int start, int count)
        {
            int digits = 1;
            for (long last = (long)start + Math.Max(0, count - 1); last >= 10; last /= 10) digits++;
            return digits;
        }

        // ------------------------------------------------------------------ one name

        /// <summary>The name being worked on (without its extension), in a buffer that is the thread's own.</summary>
        sealed class Work
        {
            public char[] Text = new char[512];
            public char[] Other = new char[512];   // where a replacement is put together, then swapped in
            public int Length;

            public void Room(int length)
            {
                if (length <= Text.Length) return;
                Array.Resize(ref Text, Math.Max(length, Text.Length * 2));
            }

            public void Set(string s)
            {
                Room(s.Length);
                s.CopyTo(0, Text, 0, s.Length);
                Length = s.Length;
            }

            public char[] DateBuf = new char[32];

            /// <summary>Text put before what is there, or after it.</summary>
            public void Put(string s, bool atEnd)
            {
                if (s.Length == 0) return;
                Room(Length + s.Length);
                if (!atEnd) Array.Copy(Text, 0, Text, s.Length, Length);
                s.CopyTo(0, Text, atEnd ? Length : 0, s.Length);
                Length += s.Length;
            }

            public void Put(char[] s, int count, bool atEnd)
            {
                if (count == 0) return;
                Room(Length + count);
                if (!atEnd) Array.Copy(Text, 0, Text, count, Length);
                Array.Copy(s, 0, Text, atEnd ? Length : 0, count);
                Length += count;
            }

            public override string ToString() => new string(Text, 0, Length);

            RuleSet _rules;    // the rules this thread worked for last, and its own copy of each of their patterns
            Regex[] _own;
            Regex _tidy;

            /// <summary>
            /// The thread's own copy of a step's regular expression.  One shared by the threads of a plan is allowed,
            /// and several times as slow: it keeps what a match needs to work with for one caller at a time, and
            /// every other thread makes that anew for each name (as Search found: docs/how-it-works.md).
            /// </summary>
            public Regex Own(RuleSet rules, int step)
            {
                if (!ReferenceEquals(_rules, rules))
                {
                    _rules = rules;
                    _own = new Regex[rules._steps.Count];
                }
                var shared = rules._steps[step].Regex;
                return _own[step] ?? (_own[step] = new Regex(shared.ToString(), shared.Options, shared.MatchTimeout));
            }

            /// <summary>The same for Tidy up's pattern.</summary>
            public Regex Tidy => _tidy ?? (_tidy = new Regex(TidyPattern.ToString(), TidyPattern.Options));
        }

        [ThreadStatic] static Work _work;

        /// <summary>
        /// The new name of one file.  <paramref name="n"/> is its place among the files that are numbered (0 for the
        /// first) and <paramref name="count"/> how many there are; the same within its own folder.
        /// <paramref name="tags"/>: what the file says of itself, where a rule asks (<see cref="NeedsTags"/>).  Null,
        /// with the reason, when a rule fails on this name - a file that does not say what a rule asks of it among them.
        /// A name the rules leave as it is comes back as the very string given.
        /// </summary>
        public string Apply(string name, long modified, long created, FileTags tags, string folder, int n, int count, int nInFolder, int countInFolder, out string error,
            bool directory = false) =>
            Apply(name, modified, created, tags, folder, n, count, nInFolder, countInFolder, out error, directory, null);

        // Only the one example in the editor needs intermediate names. Splitting a string into name and
        // extension again between rules would misread a dot added to the stem, or a dot in a folder name.
        internal sealed class Example
        {
            public readonly string[] After;
            public readonly Dictionary<int, string[]> Values = new Dictionary<int, string[]>();
            public int FailedAt = -1;
            public string Error;

            public Example(int count) => After = new string[count];

            public Action<int, string> Capture(int step, int count)
            {
                var values = Values[step] = new string[count];
                return (part, value) => values[part] = value;
            }
        }

        internal string Apply(string name, long modified, long created, FileTags tags, string folder, int n, int count, int nInFolder, int countInFolder, out string error,
            bool directory, Example example, long size = -1)
        {
            error = null;
            var w = _work ??= new Work();
            // "photo.JPG" is photo + .JPG; ".gitignore" is all name (as Organizer.Split has it)
            int dot = directory ? name.Length : name.LastIndexOf('.');
            if (dot <= 0) dot = name.Length;
            w.Room(dot);
            name.CopyTo(0, w.Text, 0, dot);
            w.Length = dot;
            string ext = null;   // the extension with its dot, once a rule needed or changed it; until then it is the name's own
            bool touched = false;
            for (int k = 0; k < _steps.Count; k++)
            {
                var s = _steps[k];
                var r = s.R;
                if (example != null) example.FailedAt = s.Index;
                switch (r.Kind)
                {
                    case RuleKind.Replace:
                        // with its extension: the name as it is at this point, parted again at its last dot afterwards
                        int stem = w.Length;
                        bool splitExtension = r.WholeName && !directory;
                        if (splitExtension) w.Put(ext ?? name.Substring(dot), true);
                        bool replaced;
                        if (s.Regex != null)
                        {
                            string before = w.ToString(), after;
                            try { after = s.Into.Apply(w.Own(this, k), before); }
                            catch (RegexMatchTimeoutException) { error = PatternTimedOut; return null; }
                            if (after == null) { error = "the replacement expands this name too far"; return null; }
                            replaced = !ReferenceEquals(after, before) && after != before;
                            if (replaced) w.Set(after);
                        }
                        else replaced = Replace(w, s.Find, r.With ?? "", r.MatchCase);
                        if (splitExtension)
                        {
                            if (!replaced) w.Length = stem;
                            else
                            {
                                // "photo.jpeg" is photo + .jpeg again; ".gitignore", or no dot at all, is all name
                                int last = -1;
                                for (int i = w.Length - 1; i > 0 && last < 0; i--)
                                    if (w.Text[i] == '.') last = i;
                                ext = last > 0 ? new string(w.Text, last, w.Length - last) : "";
                                if (last > 0) w.Length = last;
                            }
                        }
                        // what a replacement leaves - "Copy of Report (1)" made " Report " - is tidied: no doubled spaces, none at the ends
                        if (replaced)
                        {
                            if (!r.KeepSpaces) Squeeze(w);
                            touched = true;
                        }
                        break;
                    case RuleKind.Add:
                        w.Put(r.Text, r.AtEnd);
                        touched = true;
                        break;
                    case RuleKind.Remove:
                        int cut = Math.Min(r.Count, w.Length);
                        if (!r.AtEnd) Array.Copy(w.Text, cut, w.Text, 0, w.Length - cut);
                        w.Length -= cut;
                        touched |= cut > 0;
                        break;
                    case RuleKind.Number:
                        int digits = r.Digits > 0 ? Math.Min(r.Digits, 9) : DigitsFor(r.Start, r.PerFolder ? countInFolder : count);
                        PutNumber(w, (long)r.Start + (r.PerFolder ? nInFolder : n), digits, r.With ?? "", r.AtEnd);
                        touched = true;
                        break;
                    case RuleKind.Date:
                        long time = r.Of == DateOf.Made ? created : modified;
                        if (r.Of == DateOf.Taken)
                        {
                            time = tags?.Taken ?? 0;
                            if (time == 0)
                            {
                                error = Organizer.NotSaid(tags, "when it was taken");
                                return null;
                            }
                        }
                        if (!Organizer.HasFileDate(time))
                        {
                            error = r.Of == DateOf.Made ? Organizer.MissingCreated : Organizer.MissingModified;
                            return null;
                        }
                        var when = DateTime.FromFileTimeUtc(time).ToLocalTime();
                        int wrote = Organizer.FormatDateFast(when, s.DateFmt, w.DateBuf, 0);
                        if (wrote >= 0)
                        {
                            if (r.AtEnd)
                            {
                                w.Put(r.With ?? "", true);
                                w.Put(w.DateBuf, wrote, true);
                            }
                            else
                            {
                                w.Put(r.With ?? "", false);
                                w.Put(w.DateBuf, wrote, false);
                            }
                        }
                        else
                        {
                            // as the placeholders do: a date never makes a folder (\ /) or a drive (:) by accident
                            string date = when.ToString(s.DateFmt, CultureInfo.InvariantCulture).Replace('\\', '-').Replace('/', '-').Replace(':', '-');
                            if (r.AtEnd)
                            {
                                w.Put(r.With ?? "", true);
                                w.Put(date, true);
                            }
                            else
                            {
                                w.Put(r.With ?? "", false);
                                w.Put(date, false);
                            }
                        }
                        touched = true;
                        break;
                    case RuleKind.Case:
                        if (r.Case == CaseMode.Lower || r.Case == CaseMode.Upper)
                        {
                            // letter by letter where it lies, as string.ToLower and ToUpper do
                            var letters = CultureInfo.CurrentCulture.TextInfo;
                            for (int i = 0; i < w.Length; i++)
                            {
                                char c = w.Text[i], to = r.Case == CaseMode.Lower ? letters.ToLower(c) : letters.ToUpper(c);
                                if (to == c) continue;
                                w.Text[i] = to;
                                touched = true;
                            }
                        }
                        else
                        {
                            string before = w.ToString(), after = Organizer.ApplyCase(before, r.Case);
                            if (after != before)
                            {
                                w.Set(after);
                                touched = true;
                            }
                        }
                        break;
                    case RuleKind.Extension:
                        if (directory) break;
                        if (s.Ext != null)
                        {
                            if (s.FromExtensions == null || MatchesExtension(s.FromExtensions, name, dot, ext)) ext = s.Ext;
                        }
                        else
                        {
                            // (most are in the case asked for already: no new string then)
                            string current = ext ?? name;
                            bool upper = r.Case == CaseMode.Upper;
                            for (int i = ext == null ? dot : 0; i < current.Length; i++)
                            {
                                char c = current[i];
                                if ((upper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)) == c) continue;
                                string now = ext ?? name.Substring(dot);
                                ext = upper ? now.ToUpperInvariant() : now.ToLowerInvariant();
                                break;
                            }
                        }
                        break;
                    case RuleKind.Tidy:
                        string untidy = w.ToString(), tidy = w.Tidy.Replace(untidy, " ");
                        w.Set(tidy);
                        Squeeze(w);
                        touched |= w.Length != untidy.Length || !ReferenceEquals(tidy, untidy);
                        break;
                    case RuleKind.Name:
                        w.Length = s.Template.Write(ref w.Other, w.Text, w.Length, ext ?? (s.NeedsExtension && dot < name.Length ? name.Substring(dot) : ""), modified, folder,
                            s.NeedsKind && !directory ? FileTypes.OfName(name) : FileCategory.Other, 1 + n, DigitsFor(1, count), tags ?? FileTags.None, out error,
                            created, example?.Capture(s.Index, s.Template.Parts.Count), name, dot,
                            1 + nInFolder, NumbersPerFolder ? DigitsFor(1, countInFolder) : 0, directory ? -1 : size);
                        if (error != null) return null;
                        (w.Text, w.Other) = (w.Other, w.Text);
                        touched = true;
                        break;
                }
                if (example != null)
                {
                    // A sample can grow exponentially under repeated {name}{name} templates.
                    if (w.Length > Replacement.MaxResult) { error = "Too long to preview"; return null; }
                    example.After[s.Index] = w.ToString() + (ext ?? name.Substring(dot));
                }
            }
            if (example != null) example.FailedAt = -1;
            // untouched: the name itself, not a copy of it
            if (!touched && ext == null) return name;
            int extLength = ext != null ? ext.Length : name.Length - dot;
            w.Room(w.Length + extLength);
            if (ext != null) ext.CopyTo(0, w.Text, w.Length, extLength);
            else name.CopyTo(dot, w.Text, w.Length, extLength);
            return new string(w.Text, 0, w.Length + extLength);
        }

        /// <summary>
        /// Where each part of a new name came from, when a regular expression's Replace made it alone (an Extension
        /// rule beside it may change the extension): the old name with what each group of the pattern found and what a
        /// match takes out, the new one with the groups again where they went and the replacement's own text.  False
        /// when it is not that simple - more rules, or a name made different again afterwards (a number added because
        /// the name was taken, spaces tidied) - and the preview compares the two names letter by letter instead.
        /// </summary>
        public bool Explain(string name, string newName, out NamePart[] before, out NamePart[] after)
        {
            before = after = null;
            if (newName == null) return false;
            Step only = null;
            bool extension = false;
            foreach (var s in _steps)
            {
                if (s.R.Kind == RuleKind.Extension)
                {
                    extension = true;
                    continue;
                }
                if (only != null || s.Regex == null) return false;
                only = s;
            }
            if (only == null || only.R.WholeName && extension) return false;
            int dot = name.LastIndexOf('.');
            if (dot <= 0) dot = name.Length;
            var b = new List<NamePart>();
            var a = new List<NamePart>();
            string made;
            try { made = only.Into.Explain(only.Regex, only.R.WholeName ? name : name.Substring(0, dot), b, a); }
            catch (RegexMatchTimeoutException) { return false; }
            if (made == null || !newName.StartsWith(made, StringComparison.Ordinal)) return false;
            string oldExt = only.R.WholeName ? "" : name.Substring(dot), newExt = newName.Substring(made.Length);
            if (newExt != oldExt && !(extension && newExt.Length > 0 && newExt[0] == '.')) return false;
            if (newExt != oldExt)
            {
                NameDiff.Compare(oldExt, newExt, out var gone, out var added);
                b.AddRange(gone);
                a.AddRange(added);
            }
            else if (oldExt.Length > 0)
            {
                b.Add(new NamePart { Text = oldExt });
                a.Add(new NamePart { Text = newExt });
            }
            before = b.ToArray();
            after = a.ToArray();
            return true;
        }

        /// <summary>Every place the text is found gets the other text; false when it is found nowhere (and nothing changed).</summary>
        static bool Replace(Work w, string find, string with, bool matchCase)
        {
            int m = find.Length, at = IndexOf(w.Text, 0, w.Length, find, matchCase);
            if (at < 0) return false;
            int most = w.Length + (with.Length > m ? (w.Length / m + 1) * (with.Length - m) : 0);
            if (w.Other.Length < most) w.Other = new char[Math.Max(most, w.Other.Length * 2)];
            int from = 0, to = 0;
            while (at >= 0)
            {
                Array.Copy(w.Text, from, w.Other, to, at - from);
                to += at - from;
                with.CopyTo(0, w.Other, to, with.Length);
                to += with.Length;
                from = at + m;
                at = IndexOf(w.Text, from, w.Length, find, matchCase);
            }
            Array.Copy(w.Text, from, w.Other, to, w.Length - from);
            to += w.Length - from;
            var filled = w.Other;
            w.Other = w.Text;
            w.Text = filled;
            w.Length = to;
            return true;
        }

        /// <summary>Where the text starts in a stretch of characters, in any case unless asked otherwise (as
        /// string.IndexOf with OrdinalIgnoreCase finds it); -1 when it does not.</summary>
        static int IndexOf(char[] s, int from, int end, string find, bool matchCase)
        {
            int m = find.Length;
            char first = matchCase ? find[0] : NameComparer.Fold(find[0]);
            for (int i = from; i + m <= end; i++)
            {
                if ((matchCase ? s[i] : NameComparer.Fold(s[i])) != first) continue;
                int j = 1;
                if (matchCase)
                    while (j < m && s[i + j] == find[j]) j++;
                else
                    while (j < m && (s[i + j] == find[j] || NameComparer.Fold(s[i + j]) == NameComparer.Fold(find[j]))) j++;
                if (j == m) return i;
            }
            return -1;
        }

        /// <summary>A number with its leading zeros, and what stands between it and the name, before or after the name.</summary>
        static void PutNumber(Work w, long number, int digits, string between, bool atEnd)
        {
            int length = 1;
            for (long v = number; v >= 10; v /= 10) length++;
            if (length < digits) length = digits;
            int added = length + between.Length;
            w.Room(w.Length + added);
            if (!atEnd) Array.Copy(w.Text, 0, w.Text, added, w.Length);
            int at = atEnd ? w.Length + between.Length : 0;
            for (int k = length - 1; k >= 0; k--)
            {
                w.Text[at + k] = (char)('0' + number % 10);
                number /= 10;
            }
            between.CopyTo(0, w.Text, atEnd ? w.Length : length, between.Length);
            w.Length += added;
        }

        /// <summary>Two or more spaces in a row become one, and none stay at the ends.</summary>
        static void Squeeze(Work w)
        {
            int to = 0;
            bool space = true;   // drops the spaces at the start
            for (int i = 0; i < w.Length; i++)
            {
                char c = w.Text[i];
                if (!char.IsWhiteSpace(c))
                {
                    w.Text[to++] = c;
                    space = false;
                }
                else if (!space)
                {
                    w.Text[to++] = c;   // one alone stays what it is; with more after it, it is a plain space
                    space = true;
                }
                else if (to > 0) w.Text[to - 1] = ' ';
            }
            if (to > 0 && char.IsWhiteSpace(w.Text[to - 1])) to--;
            w.Length = to;
        }
    }
}
