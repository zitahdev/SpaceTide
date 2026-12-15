using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Spacetide.Core.Organize;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        async Task CheckUndoHistoryPaging(string output)
        {
            const int total = 1031, size = 100;
            string savedData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            string scratch = Path.Combine(Path.GetTempPath(), "spacetide-undo-history-" + Guid.NewGuid().ToString("N"));
            var settings = Settings.Current;
            bool disabled = Settings.Disabled;
            int before = settings.PageSize(PagedList.UndoHistory);
            int limit = settings.UndoHistoryLimit;
            var report = new List<string>();
            bool ok = true;
            void Check(bool pass, string detail) { ok &= pass; report.Add((pass ? "PASS " : "FAIL ") + detail); }
            try
            {
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", scratch);
                Settings.Disabled = false;
                Directory.CreateDirectory(OrganizeRun.LogFolder);
                var started = new DateTime(2026, 1, 1);
                for (int i = 1; i <= total; i++)
                {
                    string file = OrganizeRun.NewLogFile(started.AddMinutes(i));
                    if (i == 1) file = Path.ChangeExtension(file, ".undone");
                    File.WriteAllText(file, $"# History test {i}\r\nmove\told\tnew\t3\t1\t1\t1\r\n");
                }

                var view = GetView<SettingsView>("settings");
                view.ShowCategory("sizes");
                UpdateLayout();
                var box = Find<TextBox>(view, field => AutomationProperties.GetLabeledBy(field) is TextBlock label && label.Text == "Rename and move history");
                box.Text = size.ToString();
                box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, null)
                {
                    RoutedEvent = Keyboard.LostKeyboardFocusEvent
                });
                var persisted = Settings.Read(Path.Combine(scratch, "settings.ini"));
                Check(persisted.PageSize(PagedList.UndoHistory) == size, "Rename and move history saves its own page size.");

                view.ShowCategory("data");
                UpdateLayout();
                var warning = Find<TextBlock>(view, text => text.Text == "Permanent deletion cannot be undone.");
                Check(warning?.IsVisible == true && warning.FontWeight == FontWeights.SemiBold,
                    "Permanent deletion has a standalone warning in rename and move history.");
                var previous = Find<Button>(view, b => Equals(b.Content, "Previous"));
                var next = Find<Button>(view, b => Equals(b.Content, "Next"));
                string[] Rows() => Descendants<TextBlock>(view).Where(t => t.Text.StartsWith("History test ", StringComparison.Ordinal)).Select(t => t.Text).ToArray();
                async Task WaitForRows()
                {
                    for (int wait = 0; wait < 120 && Rows().Length == 0; wait++) await Task.Delay(25);
                }
                await WaitForRows();
                UpdateLayout();
                var pager = (Controls.ResultPager)next.Parent;
                var panel = (StackPanel)pager.Parent;
                double Right(FrameworkElement part) => part.TranslatePoint(new Point(part.ActualWidth, 0), panel).X;
                double left = previous.TranslatePoint(new Point(), panel).X;
                Check(Right(pager.Range) < left && Right(previous) < next.TranslatePoint(new Point(), panel).X &&
                    Math.Abs(Right(next) - panel.ActualWidth) <= 1 &&
                    pager.TranslatePoint(new Point(0, pager.ActualHeight), panel).Y <= panel.Children[panel.Children.Count - 1].TranslatePoint(new Point(), panel).Y,
                    "Undo history places the range and both buttons at the top right above the runs.");
                Check(!previous.IsEnabled && next.IsEnabled && Rows().Length == size && Rows().FirstOrDefault() == "History test 1031",
                    "The first page starts with the newest run and disables Previous.");
                var seen = new HashSet<string>(Rows());
                bool anchored = true;
                for (int page = 1; page <= (total - 1) / size; page++)
                {
                    if (!next.IsEnabled) break;
                    next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitForRows();
                    UpdateLayout();
                    anchored &= Math.Abs(previous.TranslatePoint(new Point(), panel).X - left) <= 1 && Math.Abs(Right(next) - panel.ActualWidth) <= 1;
                    foreach (string row in Rows()) seen.Add(row);
                }
                Check(anchored, "Undo history keeps Previous and Next in place through the partial last page.");
                Check(previous.IsEnabled && !next.IsEnabled && Rows().Length == 31 && Rows().LastOrDefault() == "History test 1" && seen.Count == total &&
                    Descendants<Button>(view).Count(b => Equals(b.Content, "Undo")) == 30,
                    "All 1,031 runs are reachable once. The last page disables Next and the completed run has no Undo button.");
                previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForRows();
                Check(next.IsEnabled && Rows().LastOrDefault() == "History test 32", "Previous replaces the last page with the preceding runs.");

                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "Keep fewer rename and move runs?");
                    Descendants<Button>(dialog).Single(b => Equals(b.Content, "Keep fewer runs")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }), DispatcherPriority.ApplicationIdle);
                Find<RadioButton>(view, b => b.GroupName == "settings-undo-history" && Equals(b.Content, "1,000")).IsChecked = true;
                bool Trimmed() => Descendants<TextBlock>(view).Any(t => t.Text.EndsWith("of 1,000 runs", StringComparison.Ordinal));
                for (int wait = 0; wait < 120 && !Trimmed(); wait++) await Task.Delay(25);
                var retained = Settings.Read(Path.Combine(scratch, "settings.ini"));
                Check(Trimmed() && !next.IsEnabled && OrganizeRun.HistoryFiles().Count == 1000 && retained.UndoHistoryLimit == 1000,
                    "Confirming a smaller limit saves it, removes the 31 oldest records and refreshes the page controls.");
            }
            catch (Exception ex) { Check(false, ex.ToString()); }
            finally
            {
                settings.SetPageSize(PagedList.UndoHistory, before);
                settings.UndoHistoryLimit = limit;
                Settings.Disabled = disabled;
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", savedData);
                settings.Apply();
            }
            report.Add(ok ? "UNDO HISTORY PASSED" : "UNDO HISTORY FAILED");
            File.WriteAllLines(output + ".history.txt", report);
        }
    }
}
