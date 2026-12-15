using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core.Organize;

namespace Spacetide.Core.Rename
{
    public enum FileState : byte
    {
        /// <summary>The rules leave its name as it is.</summary>
        Unchanged,
        /// <summary>It gets the new name.</summary>
        Ready,
        /// <summary>The new name was taken, so " (2)" or the like was added; it gets that.</summary>
        Numbered,
        /// <summary>The new name is taken (by a file that stays, or by another file of the list), and no number was added.</summary>
        Taken,
        /// <summary>Files that would take each other's names in a ring.</summary>
        Ring,
        /// <summary>The new name is not one Windows allows, or a rule failed on this name.</summary>
        Invalid,
        /// <summary>In a protected place, or a hidden file Windows uses.</summary>
        Protected,
        /// <summary>Not in its folder any more.</summary>
        Gone,
        /// <summary>After a run: it has its new name.</summary>
        Renamed,
        /// <summary>After a run: it could not be renamed.</summary>
        Failed,
        /// <summary>Preview only. The file hasn't been opened for its embedded details yet.</summary>
        Pending,
    }

    /// <summary>
    /// What the rules would do to every file of a list, worked out before anything is done - and without touching the
    /// disk: which names are taken comes from the list itself (each folder was read once when its files were added).
    /// <list type="bullet">
    /// <item>The rules run over the files on all cores.</item>
    /// <item>Then, folder by folder, names that are taken are settled - a number is added, or the file is left out -
    /// and the order is worked out: a file whose new name is another file's present name goes after it.  A file that
    /// is left out keeps its name, so whoever wanted that name is settled again.</item>
    /// </list>
    /// Carrying it out is <see cref="RenameRun"/>.
    /// </summary>
    public sealed class RenamePlan
    {
        public RenameList List;
        /// <summary>What each file would be called; null when it stays as it is.</summary>
        public string[] NewName;
        public FileState[] State;
        /// <summary>Why not, where the state alone does not say (a name Windows refuses, a run that failed); else null.</summary>
        public string[] Note;
        /// <summary>For each folder, its files to rename in an order that works (null: none).</summary>
        public int[][] Order;
        /// <summary>A rule that cannot work as written: nothing is renamed until it is put right.</summary>
        public string Problem;
        public int ProblemRule = -1;
        /// <summary>The rules as the plan used them: the preview asks them where the parts of a new name came from.</summary>
        public RuleSet Rules;
        /// <summary>Some rule numbers the files, so the order of the list matters.</summary>
        public bool Numbers;
        /// <summary>No rule is switched on and filled in.</summary>
        public bool IsEmpty;
        public int Ready, Numbered, Unchanged, Taken, Invalid, Protected, Gone;
        public int DirectoriesShown, DirectoriesReady;
        /// <summary>Of <see cref="Invalid"/>: files that do not say what a rule asks of them (no date taken, no artist ...), or are only in the cloud.</summary>
        public int Unsaid;
        public int Pending, Sampled;
        public bool CanApply => Pending == 0 && Problem == null && Ready > 0;

        public static bool WillRename(FileState s) => s == FileState.Ready || s == FileState.Numbered;

        /// <summary>The rules make new strings, and making them is what limits the speed: measured, 8 threads are as
        /// fast as 32, and 2 half as fast.</summary>
        static readonly int Threads = Math.Min(8, Environment.ProcessorCount);

        // Build only the final string, even if thousands of files need the same suffix.
        // The original name has already passed BadName (at most 255 characters).
        static unsafe string NumberedName(string name, int dot, int number)
        {
            char* text = stackalloc char[name.Length + 13];
            int end = dot;
            text[end++] = ' ';
            text[end++] = '(';
            int start = end;
            do
            {
                text[end++] = (char)('0' + number % 10);
                number /= 10;
            } while (number != 0);
            for (int lo = start, hi = end - 1; lo < hi; lo++, hi--)
            {
                char c = text[lo];
                text[lo] = text[hi];
                text[hi] = c;
            }
            text[end++] = ')';
            for (int i = 0; i < dot; i++) text[i] = name[i];
            for (int i = dot; i < name.Length; i++) text[end++] = name[i];
            return new string(text, 0, end);
        }

#if TESTS
        /// <summary>The developer copy's benchmark: where the time of the last plan went.</summary>
        internal static string LastPhases = "";
#endif

        internal sealed class TagPreview
        {
            public int First, Read, Pending, Sampled;
            public int SampleSize, PageStart;
            // Null for samples and non-interactive plans. A rotating disk benefits at a smaller batch size.
            public int? PhotoCacheMinimum;
            public RuleSet Rules;
            public volatile int Total;
            public FileTags.Sources Sources;
            public Action<int> FirstRead;
            public Action<int, RuleSet.Example> Show;
        }

        public static RenamePlan Make(RenameList list, IList<Rule> rules, ClashMode clash, CancellationToken ct = default(CancellationToken), int[] included = null) =>
            Make(list, rules, clash, ct, included, null);

        internal static RenamePlan Make(RenameList list, IList<Rule> rules, ClashMode clash, CancellationToken ct, int[] included, TagPreview preview)
        {
            ct.ThrowIfCancellationRequested();
#if TESTS
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int gc0 = GC.CollectionCount(0), gc2 = GC.CollectionCount(2);
            double tRules = 0, tSettle = 0;
#endif
            int n = list.Count;
            var plan = new RenamePlan { List = list, NewName = new string[n], State = new FileState[n], Note = new string[n], Order = new int[list.Folders.Length][] };
            var set = plan.Rules = RuleSet.Compile(rules);
            plan.Problem = set.Problem;
            plan.ProblemRule = set.ProblemRule;
            plan.Numbers = set.Numbers || set.NumbersPerFolder;
            plan.IsEmpty = set.IsEmpty && set.Problem == null;

            // which files can be renamed at all, and each one's place in the numbering (those that cannot leave no gap)
            var state = plan.State;
            int[] place = null, placeInFolder = null, perFolder = null;
            if (plan.Numbers)
            {
                place = new int[n];
                placeInFolder = new int[n];
                perFolder = new int[list.Folders.Length];
            }
            int numbered = 0, visible = 0;
            for (int i = 0; i < n; i++)
            {
                if (included != null)
                {
                    if (visible == included.Length || included[visible] != i) { state[i] = FileState.Unchanged; continue; }
                    visible++;
                }
                var flags = list.Flags[i];
                if ((flags & FileFlags.Directory) != 0) plan.DirectoriesShown++;
                if ((flags & FileFlags.Gone) != 0) { state[i] = FileState.Gone; plan.Gone++; }
                else if ((flags & FileFlags.Protected) != 0 || list.Folders[list.Folder[i]].Why != null)
                {
                    state[i] = FileState.Protected;
                    plan.Protected++;
                }
                else
                {
                    state[i] = FileState.Ready;
                    if (place == null) continue;
                    place[i] = numbered++;
                    placeInFolder[i] = perFolder[list.Folder[i]]++;
                }
            }

            // The example can use the final numbering as soon as one file has been read.
            // Keep the editable plan private until every conflict has been checked.
            if (set.NeedsTags && set.Problem == null)
            {
                if (preview != null)
                {
                    preview.Sources = set.Sources;
                    preview.Rules = set;
                    preview.FirstRead = i =>
                    {
                        if (preview.Show == null) return;
                        var example = new RuleSet.Example(rules.Count);
                        plan.ShowSteps(i, included, example);
                        preview.Show(i, example);
                    };
                }
                list.ReadTags(ct, state, preview);
                plan.Pending = preview?.Pending ?? 0;
                plan.Sampled = preview?.Sampled ?? 0;
            }

            // the rules, on all cores
            if (set.Problem != null || set.IsEmpty)
            {
                for (int i = 0; i < n; i++)
                    if (state[i] == FileState.Ready) state[i] = FileState.Unchanged;
            }
            else
            {
                int timedOut = 0;
                void Range(int from, int to)
                {
                    for (int i = from; i < to; i++)
                    {
                        if (Volatile.Read(ref timedOut) != 0) break;
                        if ((i & 31) == 0) ct.ThrowIfCancellationRequested();
                        if (state[i] != FileState.Ready) continue;
                        int f = list.Folder[i];
                        string name = list.Name[i];
                        string made = set.Apply(name, list.Modified[i], list.Created[i], list.Tags[i], list.Folders[f].Name, place != null ? place[i] : 0, numbered,
                            placeInFolder != null ? placeInFolder[i] : 0, perFolder != null ? perFolder[f] : 0, out string error, list.IsDirectory(i), null, list.Size[i]);
                        if (made == null)
                        {
                            state[i] = FileState.Invalid;
                            plan.Note[i] = error;
                            if (error == RuleSet.PatternTimedOut) Interlocked.Exchange(ref timedOut, 1);
                        }
                        else if (ReferenceEquals(made, name) || string.Equals(made, name, StringComparison.Ordinal)) state[i] = FileState.Unchanged;
                        else
                        {
                            plan.NewName[i] = made;
                            string bad = Organizer.BadName(made);
                            if (bad == null) continue;
                            state[i] = FileState.Invalid;
                            plan.Note[i] = bad;
                        }
                    }
                }
                if (n < 4096) Range(0, n);
                else Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, n, 2048), new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads }, r => Range(r.Item1, r.Item2));
                ct.ThrowIfCancellationRequested();
                if (timedOut != 0)
                {
                    plan.Problem = "A regular expression took too long on a file name. Simplify the pattern and preview again.";
                    for (int i = 0; i < n; i++)
                    {
                        if (state[i] == FileState.Ready) state[i] = FileState.Unchanged;
                        plan.NewName[i] = null;
                    }
                    return plan;
                }
#if TESTS
                tRules = clock.Elapsed.TotalMilliseconds;
#endif

                // A sample can show how the rules work, but cannot resolve clashes or supply a run order.
                if (plan.Pending > 0) return plan;

                // the files of each folder, in the order of the list
                var first = new int[list.Folders.Length];
                var last = new int[list.Folders.Length];
                var next = new int[n];
                for (int f = 0; f < first.Length; f++) first[f] = -1;
                for (int i = 0; i < n; i++)
                {
                    int f = list.Folder[i];
                    next[i] = -1;
                    if (first[f] < 0) first[f] = i;
                    else next[last[f]] = i;
                    last[f] = i;
                }
                var waiter = new int[n];   // the file that waits for this one's name to be free (see Settle); each folder writes only its own files
                for (int i = 0; i < n; i++) waiter[i] = -1;
                var waits = new bool[n];
                int[] hashNow = list.Hashes(), hashNew = new int[n];
                if (first.Length < 8) for (int f = 0; f < first.Length; f++) plan.Settle(f, first[f], next, clash, waiter, waits, hashNow, hashNew);
                else Parallel.For(0, first.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads }, f => plan.Settle(f, first[f], next, clash, waiter, waits, hashNow, hashNew));
#if TESTS
                tSettle = clock.Elapsed.TotalMilliseconds - tRules;
#endif
            }

            for (int i = 0; i < state.Length; i++)
            {
                var s = state[i];
                if (WillRename(s) && list.IsDirectory(i)) plan.DirectoriesReady++;
                switch (s)
                {
                    case FileState.Ready: plan.Ready++; break;
                    case FileState.Numbered: plan.Ready++; plan.Numbered++; break;
                    case FileState.Unchanged: plan.Unchanged++; break;
                    case FileState.Taken: case FileState.Ring: plan.Taken++; break;
                    case FileState.Invalid:
                        plan.Invalid++;
                        if (Organizer.IsNotSaid(plan.Note[i])) plan.Unsaid++;
                        break;
                }
            }
            if (included != null) plan.Unchanged -= n - included.Length;
#if TESTS
            LastPhases = $"rules {tRules:N1} ms, names taken and order {tSettle:N1} ms, all {clock.Elapsed.TotalMilliseconds:N1} ms; collections {GC.CollectionCount(0) - gc0} young, {GC.CollectionCount(2) - gc2} full";
#endif
            return plan;
        }

        // Reuse the compiled plan and the file's cached details. Recover just this item's position when
        // numbering is in use, so the editor never has to keep the batch's numbering arrays alive.
        internal void ShowSteps(int index, int[] included, RuleSet.Example example)
        {
            int folder = List.Folder[index];
            int count = (included?.Length ?? List.Count) - Protected - Gone;
            int place = 0, inFolder = 0, folderCount = 0;
            if (Numbers)
            {
                int position = included == null ? index : Array.BinarySearch(included, index);
                if (!Rules.NumbersPerFolder && Protected + Gone == 0) place = position;
                else
                {
                    int end = Rules.NumbersPerFolder ? included?.Length ?? List.Count : position;
                    for (int j = 0; j < end; j++)
                    {
                        int i = included?[j] ?? j;
                        if (State[i] == FileState.Gone || State[i] == FileState.Protected) continue;
                        if (i < index) place++;
                        if (List.Folder[i] != folder) continue;
                        folderCount++;
                        if (i < index) inFolder++;
                    }
                }
            }
            Rules.Apply(List.Name[index], List.Modified[index], List.Created[index], List.Tags[index], List.Folders[folder].Name,
                place, count, inFolder, folderCount, out example.Error, List.IsDirectory(index), example, List.Size[index]);
        }

        /// <summary>
        /// One folder: names that are taken, then the order.  Folders do not affect each other (files stay in their
        /// own).  Every name is looked up by a hash it carries: the ones the files have now from the list, a new one
        /// from the one time it is gone through here.
        /// </summary>
        void Settle(int folder, int firstFile, int[] next, ClashMode clash, int[] waiter, bool[] waits, int[] hashNow, int[] hashNew)
        {
            var names = List.Name;
            int ready = 0;
            for (int i = firstFile; i >= 0; i = next[i])
                if (State[i] == FileState.Ready) ready++;
            if (ready == 0) return;
            // the names that are free once their files have moved, and the ones that stay taken: everything else in
            // the folder, and the files of the list that keep their names
            var leaving = new Dictionary<NameKey, int>(ready, NameKeys.Instance);
            HashSet<NameKey> staying = null;
            var others = List.Folders[folder].Others;
            for (int i = firstFile; i >= 0; i = next[i])
            {
                if (State[i] == FileState.Ready) leaving[new NameKey(names[i], hashNow[i])] = i;
                else if (State[i] != FileState.Gone) (staying ??= new HashSet<NameKey>(NameKeys.Instance)).Add(new NameKey(names[i], hashNow[i]));
            }
            bool Stays(NameKey name) => (others.Count > 0 && others.Contains(name)) || (staying != null && staying.Contains(name));

            var claimed = new Dictionary<NameKey, int>(ready, NameKeys.Instance);   // a new name, and the file that gets it
            Dictionary<NameKey, int> lastNumber = null;                             // a name that was taken, and the last number added to it
            var again = new Stack<int>();
            void Claim(int i)
            {
                var want = new NameKey(NewName[i]);
                hashNew[i] = want.Hash;
                if (!Stays(want) && !claimed.ContainsKey(want))
                {
                    claimed[want] = i;
                    return;
                }
                if (clash == ClashMode.AddNumber)
                {
                    int dot = List.IsDirectory(i) ? -1 : want.Name.LastIndexOf('.');
                    if (dot <= 0) dot = want.Name.Length;
                    // a thousand files given one name each go on from the number of the one before, not from (2) again
                    if (!(lastNumber ??= new Dictionary<NameKey, int>(NameKeys.Instance)).TryGetValue(want, out int from)) from = 1;
                    for (int k = from + 1; k - from < 1000000; k++)
                    {
                        // never a name another file is about to leave: a numbered name does not wait for anything
                        var numbered = new NameKey(NumberedName(want.Name, dot, k));
                        if (Stays(numbered) || claimed.ContainsKey(numbered) || leaving.ContainsKey(numbered)) continue;
                        if (Organizer.BadName(numbered.Name) != null) break;
                        NewName[i] = numbered.Name;
                        hashNew[i] = numbered.Hash;
                        State[i] = FileState.Numbered;
                        claimed[numbered] = i;
                        lastNumber[want] = k;
                        return;
                    }
                }
                // left out: it keeps its name, so the file that was to take that name cannot
                State[i] = FileState.Taken;
                var mine = new NameKey(names[i], hashNow[i]);
                leaving.Remove(mine);
                (staying ??= new HashSet<NameKey>(NameKeys.Instance)).Add(mine);
                if (claimed.TryGetValue(mine, out int other) && other != i)
                {
                    claimed.Remove(mine);
                    again.Push(other);
                }
            }
            for (int i = firstFile; i >= 0; i = next[i])
            {
                if (State[i] != FileState.Ready) continue;
                Claim(i);
                while (again.Count > 0) Claim(again.Pop());
            }

            // the order: a file whose new name is another file's present name goes after that file; each file has at
            // most one waiting for it (no name is given twice), so the files form chains - and rings, which cannot be done
            int left = 0;
            for (int i = firstFile; i >= 0; i = next[i])
            {
                if (!WillRename(State[i])) continue;
                left++;
                if (!leaving.TryGetValue(new NameKey(NewName[i], hashNew[i]), out int before) || before == i) continue;
                waiter[before] = i;
                waits[i] = true;
            }
            var order = new int[left];
            int done = 0;
            for (int head = firstFile; head >= 0; head = next[head])
            {
                if (!WillRename(State[head]) || waits[head]) continue;
                for (int i = head; i >= 0; i = waiter[i]) order[done++] = i;
            }
            if (done < left)
            {
                // what no chain reached waits for itself in the end
                var reached = new HashSet<int>();
                for (int k = 0; k < done; k++) reached.Add(order[k]);
                for (int i = firstFile; i >= 0; i = next[i])
                    if (WillRename(State[i]) && !reached.Contains(i)) State[i] = FileState.Ring;
                Array.Resize(ref order, done);
            }
            Order[folder] = done > 0 ? order : null;
        }
    }
}
