using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    public partial class RecoverView
    {
        struct RecoveryCursor { internal int File, Gone, Carved; }

        long _fromTime = long.MinValue, _throughTime = long.MaxValue;
        bool InDateRange(long time) => time >= _fromTime && time <= _throughTime;

        void CustomDate_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_ready) Rebuild();
        }

        void ShowActiveFilters()
        {
            string q = Search.Text.Trim();
            var date = DateFilter.Choices.FirstOrDefault(choice => choice.IsChecked == true && choice.Tag != null);
            var state = ShowBin.IsChecked == true ? null
                : StateFilter.Choices.FirstOrDefault(choice => choice.IsChecked == true && choice != StateAll);
            ActiveFilters.Show(ClearFilters,
                (date?.Content as string, () => DateAny.IsChecked = true, null),
                (state?.Content as string, () => StateAll.IsChecked = true, null),
                (_resultDrive == null ? null : "Drive: " + _resultDrive, () => ChooseResultDrive(null), null),
                (q.Length == 0 ? null : "Search: " + q, () => Search.Text = "", null));
        }

        void ClearFilters()
        {
            _ready = false;
            try
            {
                DateAny.IsChecked = true;
                StateAll.IsChecked = true;
                ChooseResultDrive(null);
                Search.Text = "";
                _searchDelay.Stop();
            }
            finally { _ready = true; }
            Rebuild();
        }

        // Keep the same time window as the user moves between pages or new checks arrive.
        void ReadDateFilter()
        {
            string period = DateFilter.Choices.FirstOrDefault(choice => choice.IsChecked == true)?.Tag as string;
            bool custom = period == "custom";
            CustomDates.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            _fromTime = long.MinValue;
            _throughTime = long.MaxValue;
            string error = null;
            if (custom)
            {
                TimeFrom.IsEnabled = DateFrom.SelectedDate.HasValue;
                TimeThrough.IsEnabled = DateThrough.SelectedDate.HasValue;
                error = ReadBound(DateFrom.SelectedDate, TimeFrom.Text, false, out _fromTime)
                    ?? ReadBound(DateThrough.SelectedDate, TimeThrough.Text, true, out _throughTime);
                if (error == null && DateFrom.SelectedDate.HasValue && DateThrough.SelectedDate.HasValue &&
                    _fromTime > _throughTime) error = "The end must be on or after the start.";
                _fromTime = Math.Max(1, _fromTime);
                if (error != null) { _fromTime = 1; _throughTime = 0; }
            }
            else if (period == "unknown") _throughTime = 0;
            else if (period != null)
            {
                bool calendarDay = period == "today" || period == "yesterday";
                var now = calendarDay ? DateTime.Now : DateTime.UtcNow;
                NameSearch.DateRange(period, now, out _fromTime, out _throughTime);
                if (!calendarDay) _throughTime = now.ToFileTimeUtc();
            }
            DateError.Text = error;
            DateError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
        }

        static string ReadBound(DateTime? day, string clock, bool through, out long fileTime)
        {
            fileTime = through ? long.MaxValue : 1;
            if (!day.HasValue) return null;
            var at = DateTime.SpecifyKind(day.Value.Date, DateTimeKind.Unspecified);
            long unit = TimeSpan.TicksPerDay;
            if (!string.IsNullOrWhiteSpace(clock))
            {
                if (!DateTime.TryParseExact(clock.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var time))
                    return "Enter a 24-hour time such as 14:30.";
                at += time.TimeOfDay;
                if (TimeZoneInfo.Local.IsInvalidTime(at)) return "That time is skipped by the local clock. Choose another time.";
                unit = TimeSpan.TicksPerMinute;
            }
            // The local end of the day also covers days when the clocks change.
            if (through) at = at.AddTicks(unit - 1);
            fileTime = at.ToUniversalTime().Ticks - DateTime.FromFileTimeUtc(0).Ticks;
            return null;
        }

        // Keep just the next match from each drive. Page boundaries remember a position in each source.
        void AddDeletedPage(List<RecoverRow> rows, Func<string, bool> filter)
        {
            // A restrictive state filter can visit millions of records for one page.
            // Read the WPF controls once, before walking their states.
            var allowed = new bool[(int)RecoverState.FoundRecord + 1];
            for (int state = 0; state < allowed.Length; state++) allowed[state] = Wanted((RecoverState)state);
            int n = _sources.Length;
            var starts = _pageStarts.Count == 0 ? new RecoveryCursor[n] : (RecoveryCursor[])_pageStarts.Peek().Clone();
            var positions = (RecoveryCursor[])starts.Clone();
            var heads = new RecoverRow[n];
            for (int i = 0; i < n; i++)
            {
                if (_sources[i].Search == null) starts[i].File = -1;
                if (starts[i].File < 0 || !OnResultDrive(_sources[i])) continue;
                if (_throughTime != long.MaxValue)
                    positions[i].File = FirstWithinEndDate(_sources[i], positions[i].File);
                heads[i] = NextRow(_sources[i], ref positions[i], filter, allowed);
            }
            while (true)
            {
                int best = -1;
                for (int i = 0; i < n; i++)
                {
                    var row = heads[i];
                    if (row == null) continue;
                    if (best < 0 || (row.Found < 0 && (heads[best].Found >= 0 || row.When > heads[best].When))) best = i;
                }
                if (best < 0) break;
                if (rows.Count == MaxRows) { _nextPage = starts; break; }
                rows.Add(heads[best]);
                starts[best] = positions[best];
                heads[best] = NextRow(_sources[best], ref positions[best], filter, allowed);
            }
            UpdatePageButtons(_pageStarts.Count, _nextPage != null);
        }

        void UpdatePageButtons(int page, bool next)
        {
            Pages.Update(page > 0 || next ? $"Page {page + 1:N0}" : null, page > 0, next);
        }

        // A range far in the past can start millions of records into the newest-first list.
        int FirstWithinEndDate(RecoverySource source, int from)
        {
            var records = source.Candidates;
            var files = source.Search.Files;
            int end = records.Count;
            while (from < end)
            {
                int middle = from + (end - from) / 2;
                if (files.DeletedOrModified(records[middle]) > _throughTime) from = middle + 1;
                else end = middle;
            }
            return from;
        }

        RecoverRow NextRow(RecoverySource source, ref RecoveryCursor pos, Func<string, bool> filter, bool[] allowed)
        {
            if (source.Search == null) return null;
            var d = source.Search.Files;
            var j = d.Journal;
            var candidates = source.Candidates;
            var goneRecords = source.Gone;
            var free = source.Free;
            while (pos.File < candidates.Count || pos.Gone < goneRecords.Count)
            {
                long whenA = pos.File < candidates.Count ? d.DeletedOrModified(candidates[pos.File]) : long.MinValue;
                if (pos.Gone < goneRecords.Count && (pos.File == candidates.Count || j.Time[goneRecords[pos.Gone]] > whenA))
                {
                    // a file of which only Windows' record of changes still knows: its name, where it was, when it went
                    int k = goneRecords[pos.Gone++];
                    if (!InDateRange(j.Time[k])) continue;
                    var seen = source.ListedOutcome(-2 - k);
                    var was = source.Restored.Contains(-2 - k) ? RecoverState.Restored : seen == null ? RecoverState.NotChecked : GoneState(seen);
                    if (!allowed[(int)was] || (filter != null && !filter(j.NameOf(k)))) continue;

                    var gone = RowOf(j.NameOf(k), seen != null && seen.Proof == Proof.RestorePoint ? seen.Bytes : -1, j.Time[k], null, null, null);
                    gone.Deletion = k;
                    gone.Set(was, seen != null ? TipOf(seen) : Words.Get("The drive reused this file's record. SpaceTide can still check restore points for a copy."), -1, seen != null ? AsOf(seen) : null);
                    gone.Source = source;
                    if (IgnoredPaths.Current.Active && IgnoredPaths.Current.Hides(gone.OriginalPath())) continue;
                    return gone;
                }
                int i = candidates[pos.File++];
                // Candidates are newest first. An older tail cannot supply another match.
                if (whenA < _fromTime) { pos.File = candidates.Count; continue; }
                var o = source.ListedOutcome(i);
                var state = source.Restored.Contains(i) ? (o != null && o.Proof == Proof.Partly ? RecoverState.SavedInPart : RecoverState.Restored) : o != null ? StateOf(o) : RecoverState.NotChecked;
                if (!allowed[(int)state]) continue;
                string name = System.IO.Path.GetFileName(d.OriginalByRecord.TryGetValue(d.Record[i], out string original) ? original : d.NameOf(i));
                if (filter != null && !filter(name)) continue;
                var row = RowOf(name, d.Size[i], whenA, null, null, null);
                row.File = i;
                row.Set(state, state != RecoverState.NotChecked ? (o != null ? TipOf(o) : null)
                             : Recovery.WhyNot(d, i) == null ? Words.Get("The file's space is free. A check will show what can be recovered.")
                             : Recovery.WhyNot(d, i, true) == null ? Words.Get("Another file uses part of its space. Reading the rest will show how much is left.")
                             : "The drive itself no longer holds it (" + Recovery.WhyNot(d, i, true) + "). A check looks for a copy in restore points.", o != null ? o.Share : -1, o != null ? AsOf(o) : null);
                row.Source = source;
                if (IgnoredPaths.Current.Active && IgnoredPaths.Current.Hides(row.OriginalPath())) continue;
                return row;
            }
            // what the search of the free space found: whole files, with no name, folder or date of their own
            while (free != null && pos.Carved < free.Count)
            {
                int k = pos.Carved++;
                if (!InDateRange(free.Made[k])) continue;
                var state = source.Restored.Contains(int.MinValue + k) ? RecoverState.Restored : free.Proof[k] == Proof.EveryByte ? RecoverState.Whole : RecoverState.WholeByStructure;
                string name = free.FileName(k);
                if (!allowed[(int)state] || (filter != null && !filter(name))) continue;

                // its name and folder went with its record; what it says of itself is what there is to go by
                long made = free.Made[k];
                string made1 = FoundMeta.IsPicture(free.Type[k]) ? "taken" : FoundMeta.IsFilm(free.Type[k]) ? "recorded" : "made";
                var row = RowOf(name, free.Bytes[k], made, made > 0 ? made1 + " " + Format.Age(made) : "Unknown",
                                (made > 0 ? char.ToUpper(made1[0]) + made1.Substring(1) + " " + DeletedFiles.Day(made, true) + ", by what the file itself says. " : "") +
                                "The deletion date is unknown.",
                                source.Volume.Root + " (found in free space)");
                row.Found = k;
                row.Set(state, "Found in free space and read in full. " +
                               (free.Proof[k] == Proof.EveryByte ? "Checksums passed for all its contents. " : "Its structure looks valid. If the file was fragmented, some contents may belong to another file. ") +
                               char.ToUpper(free.What[k][0]) + free.What[k].Substring(1) + ".");
                row.Source = source;
                return row;
            }
            return null;
        }
    }
}
