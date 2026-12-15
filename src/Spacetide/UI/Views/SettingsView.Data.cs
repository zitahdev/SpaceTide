using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        TextBlock _historyUse, _savedUse;
        Button _deleteSaved, _deleteHistory;
        StackPanel _drives, _storage;
        Grid _storageBar;
        WrapPanel _storageLegend;
        TextBlock _storageTotal;

        /// <summary>History and data: the snapshots the Changes page compares, and everything else SpaceTide keeps on
        /// this PC, each with the way to clear it.</summary>
        void AddData(Panel page)
        {
            if (!_searched)
            {
                _storage = new StackPanel { Margin = V.Space(top: 18) };
                _storage.Children.Add(_storageTotal = V.Text("", "H3"));
                _storage.Children.Add(_storageBar = new Grid { Height = 12, Margin = V.Space(top: 10, bottom: 8) });
                _storage.Children.Add(_storageLegend = new WrapPanel());
                page.Children.Add(_storage);
            }

            // ---------------------------------------------------------------- history
            _historyUse = V.Text("", "Caption");
            _historyUse.VerticalAlignment = VerticalAlignment.Center;
            _deleteHistory = V.Button(Words.Get("Delete history"), (s, e) =>
            {
                if (!Dialogs.Confirm(Window.GetWindow(this), Words.Get("Delete the whole scan history?"),
                        $"Permanently delete all snapshots ({_historyUse.Text}) from Changes? You can record new snapshots with your next scan.", Words.Get("Delete history"), danger: true)) return;
                Snapshots.DeleteAll();
                Build();
                _main.Toast(Words.Get("Scan history deleted"));
            }, "QuietDanger");
            _drives = new StackPanel();
            page.Children.Add(Section("IcHistory", "Scan history",
                Row("Record every scan", "Save a snapshot of folder sizes after each scan so you can compare them on the Changes page.",
                    Toggle(S.KeepHistory, v => S.KeepHistory = v)),
                Row("History on this PC", null, Pair(_historyUse, _deleteHistory)),
                More("history", "Retention and recorded locations", S.HistoryThin || S.HistoryKeepDays != 0,
                Row("Older snapshots", "Keep every scan, or keep all scans for 24 hours, then one per day for a month and one per week after that.",
                    Choice("thin", S.HistoryThin, v =>
                    {
                        if (v && !Dialogs.Confirm(Window.GetWindow(this), Words.Get("Keep fewer of the older scans?"),
                                Words.Get("After the first day, only one snapshot per day will remain. After the first month, only one per week will remain. This permanently deletes the others."), Words.Get("Keep fewer snapshots"), danger: true))
                        {
                            Dispatcher.BeginInvoke(new Action(Build));
                            return;
                        }
                        S.HistoryThin = v;
                        S.Apply();
                        if (v) Snapshots.ApplyRetention();
                        UpdateUsage();
                    }, (Words.Get("Every scan"), false), (Words.Get("Fewer older scans"), true))),
                Row("Delete snapshots older than", "A shorter limit takes effect immediately. Future scans clear snapshots past that age.",
                    Choice("keep", S.HistoryKeepDays, v =>
                    {
                        int before = S.HistoryKeepDays;
                        bool shorter = v != 0 && (before == 0 || v < before);
                        // a shorter period deletes scans: ask first, and put the choice back if the answer is no
                        if (shorter && !Dialogs.Confirm(Window.GetWindow(this), Words.Get("Delete older scans?"),
                                Words.Get("Scans older than the new limit are deleted now. This cannot be undone."), Words.Get("Delete them"), danger: true))
                        {
                            Dispatcher.BeginInvoke(new Action(Build));
                            return;
                        }
                        S.HistoryKeepDays = v;
                        S.Apply();
                        if (shorter) Snapshots.ApplyRetention();
                        UpdateUsage();
                    }, (Words.Get("Never"), 0), (Words.Get("1 year"), 365), (Words.Get("3 months"), 92), (Words.Get("1 month"), 31))),
                Wide("Recorded drives and folders", _drives))));

            // ---------------------------------------------------------------- storage
            _savedUse = V.Text("", "Caption");
            _savedUse.VerticalAlignment = VerticalAlignment.Center;
            var deleteSaved = _deleteSaved = V.Button(Words.Get("Delete saved scans"), (s, e) =>
            {
                long bytes = ScanCache.TotalBytes();
                if (bytes == 0 || !Dialogs.Confirm(Window.GetWindow(this), Words.Get("Delete all saved scans?"),
                        $"Remove {Format.Bytes(bytes)} of saved scan results from this PC? You'll need to scan these locations again to reopen their results. Your snapshots on the Changes page are kept.", Words.Get("Delete saved scans"), danger: true)) return;
                ScanCache.DeleteAll();
                UpdateUsage();
                _main.Toast(_deleteSaved.IsEnabled ? Words.Get("Some saved scans could not be deleted") : Words.Get("Saved scans deleted"));
            });
            var openData = V.Button(Words.Get("Open folder"), (s, e) => ShellOps.OpenFolder(App.DataDir));
            // the searches the Search page offers again while its box is empty
            int searches = Settings.Current.RecentSearches.Count;
            var searchCount = V.Text(searches == 0 ? Words.Get("None") : searches == 1 ? Words.Get("1 search") : searches + " searches", "Caption");
            searchCount.VerticalAlignment = VerticalAlignment.Center;
            Button clearSearches = null;
            clearSearches = V.Button(Words.Get("Clear searches"), (s, e) =>
            {
                if (!Dialogs.Confirm(Window.GetWindow(this), Words.Get("Clear recent searches?"), $"Remove {searchCount.Text} from the suggestions on the Search page?", Words.Get("Clear searches"), danger: true)) return;
                RecentSearches.Clear();
                searchCount.Text = Words.Get("None");
                clearSearches.IsEnabled = false;
                _main.Toast(Words.Get("Recent searches cleared"));
            });
            clearSearches.IsEnabled = searches > 0;
            // the Drive health page's speed tests, kept so a drive's next test can be set beside them
            int tests = Core.Drives.SpeedHistory.Load().Count;
            var testCount = V.Text(tests == 0 ? Words.Get("None") : tests == 1 ? Words.Get("1 test") : tests + " tests", "Caption");
            testCount.VerticalAlignment = VerticalAlignment.Center;
            Button clearTests = null;
            clearTests = V.Button(Words.Get("Clear results"), (s, e) =>
            {
                if (!Dialogs.Confirm(Window.GetWindow(this), Words.Get("Clear speed test results?"), $"Remove the results of {testCount.Text} from Drive health?", Words.Get("Clear results"), danger: true)) return;
                Core.Drives.SpeedHistory.Clear();
                testCount.Text = Words.Get("None");
                clearTests.IsEnabled = false;
                _main.Toast(Words.Get("Speed tests cleared"));
            });
            clearTests.IsEnabled = tests > 0;
            page.Children.Add(Section("IcDrive", "Stored on this PC",
                Row("Saved scan results", "Reopen the latest results for each location without scanning again.",
                    Pair(_savedUse, deleteSaved)),
                Row("Remember recent searches", "Offer your last searches again on the Search page. Turn this off to stop keeping new ones.",
                    Toggle(S.RememberSearches, v => S.RememberSearches = v)),
                Row("Recent searches", "Search suggests these terms when its search box is empty.",
                    Pair(searchCount, clearSearches)),
                Row("Speed test results", "Drive health uses past results to compare a drive's speed over time.",
                    Pair(testCount, clearTests)),
                Row("Data folder", App.DataDir, openData)));

            page.Children.Add(Section("IcUndo", "Undo history",
                Row("Keep rename and move history", "Older runs lose Undo when this limit is reached.",
                    Choice("undo-history", S.UndoHistoryLimit, SetUndoHistoryLimit,
                        (Words.Get("All runs"), 0), ("100", 100), ("1,000", 1000), ("10,000", 10000))),
                Wide("Rename and move history", CreateUndoHistory())));
        }

        /// <summary>The page is made again: what the last one showed of the history is not updated any more.</summary>
        void ForgetUsage()
        {
            _historyUse = _savedUse = null;
            ForgetRuns();
            _drives = _storage = null;
            _storageBar = null;
            _storageLegend = null;
            _storageTotal = null;
            _deleteSaved = _deleteHistory = null;
        }

        void UpdateUsage()
        {
            if (_historyUse == null) return;
            long history = Snapshots.TotalBytes(out int count);
            _historyUse.Text = count == 0 ? Words.Get("Nothing recorded yet") : $"{Format.Bytes(history)} in {count:N0} scans";
            _deleteHistory.IsEnabled = count > 0;
            _drives.Children.Clear();
            foreach (var d in Snapshots.Drives())
            {
                var g = new Grid { Margin = V.Space(top: 4, bottom: 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bool set = ScanSet.IsSet(d.RootPath);
                g.Children.Add(V.Icon(set ? "IcFiles" : d.RootPath.Length <= 3 ? "IcDrive" : "IcFolder", 15, set ? V.Res("Accent") : d.RootPath.Length <= 3 ? V.Res("Text2") : Visuals.FolderBrush));
                var text = new StackPanel { Margin = V.Space(left: 12, right: 12), VerticalAlignment = VerticalAlignment.Center };
                var name = V.Text(set ? ScanSet.Label(d.RootPath) + " (together)" : d.RootPath, weight: FontWeights.SemiBold);
                if (set) name.ToolTip = string.Join(Environment.NewLine, ScanSet.Parts(d.RootPath));
                text.Children.Add(name);
                var cap = V.Text($"{d.Count:N0} scans from {d.First:MMM d, yyyy} to {d.Last:MMM d, yyyy} ({Format.Bytes(d.Bytes)})", "Caption");
                cap.Margin = V.Space(top: 2);
                text.Children.Add(cap);
                Grid.SetColumn(text, 1);
                g.Children.Add(text);
                string root = d.RootPath;
                string shown = set ? ScanSet.Label(d.RootPath) + " together" : root;
                int n = d.Count;
                var del = V.Button(Words.Get("Delete"), (o, e) =>
                {
                    if (!Dialogs.Confirm(Window.GetWindow(this), "Delete the history of " + shown + "?",
                            $"Permanently delete {n:N0} recorded snapshots for {shown}?" + (set ? " Each location keeps its individual history." : "") +
                            " You can still reopen the latest saved scan.", Words.Get("Delete"), danger: true)) return;
                    Snapshots.DeleteDrive(root);
                    UpdateUsage();
                    _main.Toast("History of " + shown + " deleted");
                }, "QuietDanger");
                del.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(del, 2);
                g.Children.Add(del);
                _drives.Children.Add(g);
            }
            if (_drives.Children.Count == 0) _drives.Children.Add(V.Text(Words.Get("No snapshots recorded yet."), "Caption"));
            ShowRuns();
            long saved = ScanCache.TotalBytes();
            _savedUse.Text = saved == 0 ? Words.Get("None") : Format.Bytes(saved);
            if (_deleteSaved != null) _deleteSaved.IsEnabled = saved > 0;
            if (_storage == null) return;
            Show(_storage, history + saved > 0);
            _storageTotal.Text = "Scan storage on this PC (" + Format.Bytes(history + saved) + ")";
            var parts = new List<(string Name, long Bytes, Brush Fill, Action Click)>();
            if (saved > 0) parts.Add(("Saved results", saved, V.Res("Accent"), null));
            if (history > 0) parts.Add(("Snapshots", history, Visuals.FolderBrush, null));
            V.Composition(_storageBar, _storageLegend, parts);
        }

    }
}
