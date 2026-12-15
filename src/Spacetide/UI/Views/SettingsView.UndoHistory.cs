using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core.Organize;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        StackPanel _runs;
        ResultPager _runPager;
        CancellationTokenSource _loadingRuns;
        List<string> _runFiles;
        int _runPage;

        StackPanel CreateUndoHistory()
        {
            var panel = new StackPanel();
            var warning = V.Text(Words.Get("Permanent deletion cannot be undone."), "Sub", brush: V.Res("Warning"), weight: FontWeights.SemiBold);
            warning.TextWrapping = TextWrapping.Wrap;
            warning.Margin = V.Space(bottom: 4);
            panel.Children.Add(warning);
            var help = V.Text(Words.Get("Undo restores names and locations when SpaceTide can verify the items. Restore recycled items from the Recycle Bin."), "Caption");
            help.TextWrapping = TextWrapping.Wrap;
            help.Margin = V.Space(bottom: 4);
            panel.Children.Add(help);
            _runPager = new ResultPager { Margin = V.Space(top: 4, bottom: 4) };
            _runPager.Turn += direction => { _runPage += direction; ShowRuns(false); };
            panel.Children.Add(_runPager);
            panel.Children.Add(_runs = new StackPanel());
            return panel;
        }

        void ForgetRuns()
        {
            _loadingRuns?.Cancel();
            _loadingRuns = null;
            _runFiles = null;
            _runs = null;
            _runPager = null;
        }

        async void ShowRuns(bool refresh = true)
        {
            if (_runs == null) return;
            _loadingRuns?.Cancel();
            using var pending = new CancellationTokenSource();
            _loadingRuns = pending;
            _runPager.IsEnabled = false;
            // Keep the page from scrolling up while the old rows are replaced by a loading message.
            _runs.MinHeight = refresh ? 0 : _runs.ActualHeight;
            _runs.Children.Clear();
            _runs.Children.Add(V.Text(Words.Get("Loading history…"), "Caption"));
            using var indicator = Loading.Begin(this, Words.Get("Reading undo history"), delayBar: true);
            var cached = refresh ? null : _runFiles;
            int page = _runPage, size = S.PageSize(PagedList.UndoHistory);
            try
            {
                var (files, start, runs) = await Task.Run(() =>
                {
                    var names = cached ?? OrganizeRun.HistoryFiles();
                    int maxPage = Math.Max(0, names.Count - 1) / size;
                    int from = Math.Min(Math.Max(0, page), maxPage) * size;
                    var rows = new List<OrganizeRun.Run>(Math.Min(size, names.Count - from));
                    for (int i = from; i < Math.Min(from + size, names.Count); i++)
                    {
                        pending.Token.ThrowIfCancellationRequested();
                        rows.Add(OrganizeRun.ReadHistoryRun(names[i], pending.Token));
                    }
                    return (names, from, rows);
                });
                if (_loadingRuns != pending) return;
                _runFiles = files;
                _runPage = start / size;
                _runPager.IsEnabled = true;
                string range = files.Count > size ? $"{start + 1:N0}–{start + runs.Count:N0} of {files.Count:N0} runs"
                    : files.Count > 0 ? CountItems(files.Count, "run") : null;
                _runPager.Update(range, start > 0, start + runs.Count < files.Count);
                _runs.Children.Clear();
                if (runs.Count == 0) _runs.Children.Add(V.Text(Words.Get("No renames or moves recorded yet."), "Caption"));
                foreach (var run in runs) _runs.Children.Add(UndoHistoryRow(run));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (_loadingRuns != pending) return;
                _runPager.Visibility = Visibility.Collapsed;
                _runs.Children.Clear();
                _runs.Children.Add(V.Text(Words.Get("SpaceTide could not read the rename and move history."), "Caption"));
            }
            finally
            {
                if (_loadingRuns == pending)
                {
                    _runs.MinHeight = 0;
                    _loadingRuns = null;
                }
            }
        }

        static string CountItems(int count, string kind) => $"{count:N0} {kind}" + (count == 1 ? "" : "s");

        FrameworkElement UndoHistoryRow(OrganizeRun.Run run)
        {
            var row = new Grid { Margin = V.Space(top: 4, bottom: 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = V.Text(run.Title, weight: FontWeights.SemiBold);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(title);
            var details = run.Files > 0 ? CountItems(run.Files, "file") : "";
            if (run.Folders > 0) details += (details.Length > 0 ? ", " : "") + CountItems(run.Folders, "folder");
            if (run.Unavailable) details = Words.Get("Undo record unavailable");
            else if (details.Length == 0) details = Words.Get("Folder cleanup");
            if (run.Undone) details += " (undone)";
            else if (run.Restored > 0) details += $" ({run.Restored:N0} restored)";
            var cap = V.Text(run.When == default ? details : $"{run.When:MMM d, yyyy HH:mm}, {details}", "Caption");
            cap.Margin = V.Space(top: 2);
            text.Children.Add(cap);
            row.Children.Add(text);
            if (!run.Undone && !run.Unavailable)
            {
                var undo = V.Button(run.Restored > 0 ? Words.Get("Retry undo") : Words.Get("Undo"), async (o, e) =>
                {
                    if (o is Button button)
                    {
                        button.IsEnabled = false;
                        try { await UndoRun(run); }
                        finally { button.IsEnabled = true; }
                    }
                }, "Quiet");
                undo.VerticalAlignment = VerticalAlignment.Center;
                undo.Margin = V.Space(left: 12);
                undo.ToolTip = Words.Get("Restore the original names and locations of verified items.");
                Grid.SetColumn(undo, 1);
                row.Children.Add(undo);
            }
            return row;
        }

        async void SetUndoHistoryLimit(int limit)
        {
            int before = S.UndoHistoryLimit;
            if (limit != 0 && (before == 0 || limit < before) &&
                !Dialogs.Confirm(Window.GetWindow(this), Words.Get("Keep fewer rename and move runs?"),
                    $"Keep the newest {limit:N0} runs. SpaceTide will remove older records, and you will lose Undo for those runs. Files and folders stay where they are.", Words.Get("Keep fewer runs"), danger: true))
            {
                _ = Dispatcher.BeginInvoke(new Action(Build));
                return;
            }
            S.UndoHistoryLimit = limit;
            S.Apply();
            using var indicator = Loading.Begin(this, Words.Get("Updating undo history"), delayBar: true);
            if (!await Task.Run(() => OrganizeRun.TrimHistory()))
                _main.Toast(Words.Get("Some older undo records could not be removed yet"));
            ShowRuns();
        }

        async Task UndoRun(OrganizeRun.Run run)
        {
            var owner = Window.GetWindow(this);
            using var turn = _main.ScheduleWork("settings", "Undo " + run.Title, resource: MainWindow.WorkResource.FileChanges);
            if (!await turn.Ready) return;
            if (!Dialogs.Confirm(owner, "Undo " + run.Title + "?",
                    Words.Get("Restore the original names and locations? SpaceTide reports items it skips when they changed, moved again or their original name is taken."), Words.Get("Undo"))) return;
            using var busy = _main.ShowBusy("settings", Words.Get("Putting items back..."));
            var progress = new OrganizeRun.Progress();
            List<string> problems = null;
            int back = 0;
            int total = run.Files + run.Folders - run.Restored;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (s, e) =>
            {
                int done = Volatile.Read(ref progress.Done) + Volatile.Read(ref progress.Failed);
                busy.Update("Putting items back…", total > 0 ? done / (double)total : -1, progress.Current);
            };
            timer.Start();
            try { back = await Task.Run(() => OrganizeRun.Undo(run.File, progress, CancellationToken.None, out problems)); }
            catch (Exception ex) { problems = new List<string> { ex.Message }; }
            finally { timer.Stop(); }
            busy.Dispose();
            ShowRuns();
            if (problems != null && problems.Count > 0)
                Dialogs.Info(owner, $"Put {CountItems(back, "item")} back. Some entries need attention.",
                    string.Join(Environment.NewLine, problems.Take(12)) + (problems.Count > 12 ? Environment.NewLine + "..." : ""));
            else _main.Toast(back > 0 ? $"Put {CountItems(back, "item")} back" : Words.Get("Undo completed"));
            if (back > 0) _main.RefreshAfterFileChanges();
        }
    }
}
