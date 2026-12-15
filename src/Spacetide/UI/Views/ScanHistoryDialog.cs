using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    internal partial class ScanHistoryDialog : UserControl
    {
        int _pageSize;
        const string Title = "Scan history";
        int _offset;
        readonly bool _scheduledOnly;

        ScanHistoryDialog(Window window, int pageSize, bool scheduledOnly)
        {
            _scheduledOnly = scheduledOnly;
            _pageSize = pageSize;
            InitializeComponent();
            Pages.Turn += async direction => await Load(_offset + direction * _pageSize);
            HeaderHost.Content = Dialogs.Header(window.Title, window.Close);
        }

        internal static async Task Toggle(Window owner, bool scheduledOnly = false)
        {
            string title = scheduledOnly ? Words.Get(ScanHistory.Scheduled) + " · " + Words.Get(Title) : Title;
            var open = owner.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.Title == title);
            if (open != null) { open.Close(); return; }

            int pageSize = Settings.Current.PageSize(PagedList.ScanHistory);
            var firstPage = ReadPage(0, pageSize, scheduledOnly);
            var window = Dialogs.NewWindow(owner, title);
            double scale = MainWindow.UiScale;
            var view = new ScanHistoryDialog(window, pageSize, scheduledOnly)
            {
                Width = Math.Min(760, SystemParameters.WorkArea.Width / scale - 80),
                Height = Math.Min(500, SystemParameters.WorkArea.Height / scale - 80),
            };
            var card = new Border { Style = V.StyleOf("Card"), Padding = new Thickness(20), Margin = new Thickness(16),
                LayoutTransform = new ScaleTransform(scale, scale), Child = view };
            window.Content = Dialogs.Shadowed(card);
            window.KeyDown += (s, e) => { if (e.Key == Key.Escape) window.Close(); };
            window.Show();
            await view.Load(0, firstPage);
        }

        static object Row(ScanHistory.Entry entry)
        {
            var (ink, background) = entry.Status switch
            {
                "Completed" => ("Success", "SuccessSoft"),
                "Running" => ("Accent", "AccentSoft"),
                "Stopped" or "Partial" or "Interrupted" => ("Warning", "WarningSoft"),
                "Failed" or "Unreadable" => ("DangerText", "DangerSoft"),
                _ => ("Text2", "Track"),
            };
            return new
            {
                Day = entry.Start == default ? "Date unavailable" : entry.Start.ToString("D"),
                Time = entry.Start == default ? "" : entry.Start.ToString("T"),
                Kind = entry.Kind == ScanHistory.Scheduled ? Words.Get(entry.Kind) : entry.Kind ?? "Scan",
                Target = ScanSet.Describe(entry.Target),
                Detail = entry.Detail ?? "",
                entry.Status,
                StatusInk = V.Res(ink),
                StatusBackground = V.Res(background),
                Duration = entry.Duration.HasValue ? Format.Duration(entry.Duration.Value) : "",
            };
        }

        static Task<List<ScanHistory.Entry>> ReadPage(int offset, int pageSize, bool scheduledOnly) => Task.Run(() => ScanHistory.Read(offset, pageSize + 1, scheduledOnly));

        async Task Load(int offset, Task<List<ScanHistory.Entry>> reading = null)
        {
            int size = Settings.Current.PageSize(PagedList.ScanHistory);
            if (size != _pageSize)
            {
                offset = _offset / size * size;
                _pageSize = size;
                reading = null;
            }
            using var indicator = Loading.Begin(this, Words.Get("Reading scan history"), report: false, delayBar: true);
            Footer.IsEnabled = false;
            try
            {
                var entries = await (reading ?? ReadPage(offset, size, _scheduledOnly));
                if (Window.GetWindow(this)?.IsVisible != true) return;
                var rows = entries.Take(size).Select(Row).ToArray();
                var view = new ListCollectionView(rows);
                view.GroupDescriptions.Add(new PropertyGroupDescription("Day"));
                Runs.ItemsSource = view;
                _offset = offset;
                bool paged = offset > 0 || entries.Count > size;
                Pages.Update(paged && rows.Length > 0 ? $"{offset + 1:N0}–{offset + rows.Length:N0}" : null, offset > 0, entries.Count > size);
                if (rows.Length == 0) Count.Text = "";
                else if (paged) Count.Text = Words.Get("Newest first");
                else Count.Text = rows.Length == 1 ? Words.Get("1 entry") : $"{rows.Length:N0} entries, newest first";
                Message.Text = offset == 0 ? Words.Get("No scans recorded yet.") : Words.Get("No older scans.");
                Message.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (rows.Length > 0) Runs.ScrollIntoView(rows[0]);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Runs.ItemsSource = null;
                Count.Text = "";
                Message.Text = "Could not read scan history. " + ex.Message;
                Message.Visibility = Visibility.Visible;
            }
            finally { Footer.IsEnabled = true; }
        }

        async void Refresh_Click(object sender, RoutedEventArgs e) => await Load(_offset);
    }
}
