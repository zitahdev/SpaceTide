#if TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    public partial class RecoverView
    {
        async Task<bool> CheckDates(VolumeInfo volume, string folder, List<string> report)
        {
            var previous = _sources;
            int pageSize = MaxRows;
            using var search = DeletedSearch.From(Spacetide.Cli.RestoreFixtures.SampleDrive(out _));
            var source = new RecoverySource(volume, new[] { volume.Root }) { Search = search };
            var files = search.Files;
            var day = new DateTime(2024, 3, 10, 0, 0, 0, DateTimeKind.Local);
            long first = day.ToFileTimeUtc(), after = day.AddDays(1).ToFileTimeUtc();
            int FileNamed(string name) => Enumerable.Range(0, files.Count).Single(i => files.NameOf(i) == name);
            for (int i = 0; i < files.Count; i++) { files.Modified[i] = 0; files.DeletedAt[i] = 0; }
            // A recorded deletion wins even when a file carried a modification date in the future.
            files.DeletedAt[FileNamed("tiny.txt")] = first;
            files.Modified[FileNamed("tiny.txt")] = after;
            files.Modified[FileNamed("picture.png")] = after - 1;
            files.Modified[FileNamed("report.docx")] = after;
            files.Journal = new DeleteJournal();
            files.Journal.Add(701, 5, day.AddHours(11).AddMinutes(31).ToFileTimeUtc() - 1, false, "journal.txt");
            source.Collect(CancellationToken.None);
            source.Gone = files.Journal.Gone();
            source.Free = search.SearchFreeSpace(CancellationToken.None);
            source.Free.Made[0] = first + 2;
            source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\bin.txt", Present = true, RecycledAt = first });
            source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\unknown.txt", Present = true });
            _sources = new[] { source };
            void Pick(string label) => DateFilter.PickForTest(label);
            try
            {
                ShowDeleted.IsChecked = true;
                Pick("Custom range");
                DateFrom.SelectedDate = DateThrough.SelectedDate = day;
                UpdateLayout();
                var calendarButton = (Button)DateFrom.Template.FindName("PART_Button", DateFrom);
                calendarButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var popup = (Popup)DateFrom.Template.FindName("PART_Popup", DateFrom);
                bool calendar = DateFrom.IsDropDownOpen && popup.IsOpen && popup.Child is Calendar;
                if (!calendar) report.Add($"Calendar button: DatePicker open {DateFrom.IsDropDownOpen}, popup open {popup.IsOpen}, child {popup.Child?.GetType().Name}.");
                DateFrom.IsDropDownOpen = false;
                bool custom = WhenColumn.ActualWidth > 0 &&
                              _shown.Select(r => r.Name).SequenceEqual(new[] { "picture.png", "journal.txt", "tiny.txt", source.Free.FileName(0) }) &&
                              _shown[0].WhenText.StartsWith("changed ") && _shown[2].WhenText.StartsWith("deleted ") &&
                              _shown[3].WhenText.StartsWith("taken ");
                await _main.Capture(Path.Combine(folder, "date-range.png"));
                void SetTimes(string from, string through)
                {
                    TimeFrom.Text = from;
                    TimeThrough.Text = through;
                    _searchDelay.Stop();
                    Rebuild();
                }
                SetTimes("11:30", "11:30");
                bool minute = _shown.Single().Name == "journal.txt";
                SetTimes("11:31", "11:31");
                minute &= _shown.Count == 0 && !DateError.IsVisible;
                SetTimes("25:90", "");
                minute &= _shown.Count == 0 && DateError.IsVisible;
                SetTimes("", "");
                MaxRows = 2;
                Rebuild();
                var columns = ((GridView)List.View).Columns;
                WhenColumn.Width += 12;
                var widths = columns.Select(column => column.Width).ToArray();
                Pages.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool pages = _pageStarts.Count == 1 && _shown.Count == 2 && !Pages.Next.IsEnabled &&
                    columns.Select(column => column.Width).SequenceEqual(widths);
                StateWhole.IsChecked = true;
                pages &= _pageStarts.Count == 0 && _shown.Single().Found == 0;
                StateAll.IsChecked = true;
                Search.Text = "tiny";
                _searchDelay.Stop();
                Rebuild();
                bool combined = _shown.Single().Name == "tiny.txt";
                Search.Text = "";
                _searchDelay.Stop();
                ShowBin.IsChecked = true;
                bool bin = _shown.Single().Name == "bin.txt";
                DateFrom.SelectedDate = day.AddDays(1);
                bin &= _shown.Count == 0 && DateError.IsVisible;
                DateFrom.SelectedDate = null;
                bin &= _shown.Single().Name == "bin.txt";
                Pick("Unknown date");
                bin &= _shown.Single().Name == "unknown.txt";
                ShowDeleted.IsChecked = true;
                bool unknown = _shown.Count > 0 && _shown.All(r => r.When == 0 && r.WhenText == "Unknown");
                Pick("Last hour");
                ShowBin.IsChecked = true;
                source.Bin.Items.Clear();
                source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\bin.txt", Present = true, RecycledAt = DateTime.UtcNow.AddMinutes(-10).ToFileTimeUtc() });
                source.Bin.Items.Add(new RecycleBinList.Item { Original = @"X:\older.txt", Present = true, RecycledAt = DateTime.UtcNow.AddMinutes(-65).ToFileTimeUtc() });
                Rebuild();
                bool hour = _shown.Single().Name == "bin.txt";
                var clear = ActiveFilters.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Content, "Clear filters"));
                clear?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                bool removed = clear != null && DateAny.IsChecked == true && ActiveFilters.Visibility == Visibility.Collapsed &&
                    _shown.Select(r => r.Name).SequenceEqual(new[] { "bin.txt", "older.txt" });
                report.Add($"Date filters: calendar opens {calendar}; local day boundaries, deletion, modification, journal and picture dates {custom}; exact minute and invalid time {minute}; paging {pages}; name and state filters {combined}; Recycle Bin, open and reversed ranges {bin}; unknown dates {unknown}; last hour {hour}.");
                report.Add($"Clear filters restores both Recycle Bin results {removed}.");
                return calendar && custom && minute && pages && combined && bin && unknown && hour && removed;
            }
            finally
            {
                MaxRows = pageSize;
                _sources = previous;
                Pick("Any time");
                ShowDeleted.IsChecked = true;
                Rebuild();
            }
        }
    }
}
#endif
