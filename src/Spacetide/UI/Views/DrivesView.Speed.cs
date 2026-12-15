using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.Core.Drives;

namespace Spacetide.UI.Views
{
    /// <summary>The speed test of a drive: started from its card, one drive at a time, and kept (SpeedHistory) so
    /// the next result can be set beside it.</summary>
    public sealed partial class DrivesView
    {
        CancellationTokenSource _test;      // the test running, if one
        int _testing = -1;                  // the drive it runs on
        TextBlock _testStep;
        Button _speedStop;

        /// <summary>The volume a test of the drive writes its file on: the one with the most room, if it has room.</summary>
        static DriveVolume TestVolume(DriveHealth d) =>
            d.Volumes.Where(v => v.Info.IsReady && SpeedTest.SizeFor(v.Info.FreeBytes) > 0).OrderByDescending(v => v.Info.FreeBytes).FirstOrDefault();

        FrameworkElement SpeedPanel(DriveHealth d, List<SpeedResult> tests)
        {
            var sp = new StackPanel();
            var vol = TestVolume(d);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (_testing == d.Number)
            {
                _testStep = V.Text(Words.Get("Starting..."), brush: V.Res("Text"));
                _testStep.VerticalAlignment = VerticalAlignment.Center;
                _speedStop = V.Button(_test.IsCancellationRequested ? Words.Get("Stopping…") : Words.Get("Stop"), (s, e) => _test?.Cancel(),
                    tests.Count > 0 ? "Quiet" : "Primary");
                _speedStop.MinWidth = _speedButtonWidth;
                _speedStop.IsEnabled = !_test.IsCancellationRequested;
                row.Children.Add(_speedStop);
                _testStep.Margin = V.Space(left: 12);
                row.Children.Add(_testStep);
            }
            else if (vol != null)
            {
                char l = vol.Info.Letter;
                long size = SpeedTest.SizeFor(vol.Info.FreeBytes);
                var go = V.Button(tests.Count > 0 ? Words.Get("Test again") : Words.Get("Test speed"), async (s, e) =>
                {
                    _speedButtonWidth = ((Button)s).ActualWidth;
                    // the test file goes into free space, where deleted files may still be waiting to be recovered
                    if (AppData.IsHeld(l + @":\"))
                    {
                        Dialogs.Info(Window.GetWindow(this), $"Recover is searching {l}:",
                            $"The test file would go into the free space where the deleted files are. Recover what you need and leave Recover first, then test {l}:.");
                        return;
                    }
                    if (!Dialogs.Confirm(Window.GetWindow(this), $"Test the speed of {l}:?",
                        $"SpaceTide writes a {Format.Bytes(size)} test file on {l}: for 15 to 30 seconds, then removes it.\n\n" +
                        $"The test file can overwrite deleted files on {l}: for good. If you want to recover anything from this drive, do that first.",
                        Words.Get("Test speed"), review: true)) return;
                    await TestSpeedAsync(d, l);
                }, tests.Count > 0 ? "Quiet" : "Primary", "IcBolt");
                go.IsEnabled = _test == null;
                go.ToolTip = _test != null ? Words.Get("Wait for the current drive speed test to finish.") : null;
                row.Children.Add(go);
                var note = V.Text($"Writes a {Format.Bytes(size)} test file on {l}: for 15 to 30 seconds, then removes it.", "Caption");
                note.VerticalAlignment = VerticalAlignment.Center;
                note.Margin = V.Space(left: 12);
                note.ToolTip = Words.Get("The test file could overwrite deleted data. Recover any files you need before testing this drive.");
                row.Children.Add(note);
            }
            else
                row.Children.Add(V.Text(d.Volumes.Count == 0 ? Words.Get("A drive letter is required for the speed test.") : Words.Get("Too little free space for a test file."), "Caption"));
            sp.Children.Add(row);
            if (tests.Count > 0) sp.Children.Add(Results(d, tests[0], tests.Skip(1).FirstOrDefault()));
            return sp;
        }

        double _speedButtonWidth;

        async Task TestSpeedAsync(DriveHealth d, char letter)
        {
            if (_test != null) return;
            using var loading = Loading.Begin(this, Words.Get("Testing drive speed"), report: false);
            using var cts = new CancellationTokenSource();
            _test = cts;
            _testing = d.Number;
            _again.IsEnabled = false;      // reading the drives meanwhile would slow the test down
            Rebuild();
            string detail = "Testing " + letter + ":";
            void Report() => _main.ShowToolActivity(this, "drives", detail, cts.Cancel, cts.IsCancellationRequested,
                noPause: "A speed test cannot pause: the drive would rest in the middle, and the result would not be its own speed.");
            using var turn = _main.ScheduleWork("drives", "Test drive speed on " + letter + ":", cts.Token, "drives");
            using var stopping = cts.Token.Register(() =>
            {
                if (_speedStop != null) { _speedStop.Content = Words.Get("Stopping…"); _speedStop.IsEnabled = false; }
                Report();
            });
            using var history = new ScanHistory.BackgroundRun(Words.Get("Drive speed test"), letter + @":\");
            try
            {
                if (!await turn.Ready) { await history.FinishAsync("Stopped", "Removed from queue."); return; }
                Report();
                var r = await Task.Run(() =>
                {
                    cts.Token.ThrowIfCancellationRequested();
                    long size = SpeedTest.SizeFor(VolumeInfo.Query(letter + @":\").FreeBytes);
                    if (size == 0) return new SpeedResult { Error = "Too little free space for a test file" };
                    return SpeedTest.Run(letter, size, 2.0, (i, what) =>
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_test != cts) return;
                            detail = $"{letter}:  {what} ({i + 1} of 7)";
                            Report();
                            if (_testStep != null) _testStep.Text = $"{what}...  ({i + 1} of 7)";
#if TESTS
                            _onStep?.Invoke(_testStep?.Text);
#endif
                        })), cts.Token);
                });
                r.DriveKey = d.Key;
                if (r.Error == null)
                {
                    await Task.Run(() => SpeedHistory.Add(r));
                    _history.Add(r);
                }
                await history.FinishAsync(cts.IsCancellationRequested ? "Stopped" : r.Error != null ? "Failed" : "Completed",
                    r.Error ?? $"Sequential read {r.SeqRead:N1} MB/s, write {r.SeqWrite:N1} MB/s.");
                if (r.Error != null && !cts.IsCancellationRequested) _main.Toast("Speed test of " + letter + ": not finished - " + r.Error);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { await history.FinishAsync("Stopped", "Speed test stopped."); }
            catch (Exception ex) { await history.FinishAsync("Failed", ex.Message); _main.Toast("Speed test failed. " + ex.Message); }
            finally
            {
                _main.ShowToolActivity(this, "drives", null);
                _test = null;
                _testing = -1;
                _testStep = null;
                _speedStop = null;
                _again.IsEnabled = !_reading;
                if (_drivesChanged && IsVisible) Read();
                else Rebuild();
            }
        }

        /// <summary>Every card again: the one tested shows its result, the others may test again.</summary>
        void Rebuild()
        {
            if (_drives == null) return;
            foreach (var d in _drives)
                if (_cardOf.TryGetValue(d.Number, out var card)) Fill(card, d);
        }

        static FrameworkElement Results(DriveHealth d, SpeedResult r, SpeedResult before)
        {
            var g = new Grid { Margin = V.Space(top: 12), HorizontalAlignment = HorizontalAlignment.Left };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            var rows = new (string Label, string Tip, double Read, double Write, bool Small)[]
            {
                ("", "", 0, 0, false),
                ("Large blocks", "1 MB at a time, 8 waiting, one after another - copying big files (SEQ1M Q8T1)", r.SeqRead, r.SeqWrite, false),
                ("Small blocks, 32 at a time", "4 KB anywhere in the file, 32 waiting - many small files at once (RND4K Q32T1)", r.Rnd32Read, r.Rnd32Write, true),
                ("Small blocks, one at a time", "4 KB anywhere in the file, one after another - starting a program, opening small files (RND4K Q1T1)", r.Rnd1Read, r.Rnd1Write, true),
            };
            for (int i = 0; i < rows.Length; i++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var x = rows[i];
                var label = i == 0 ? V.Text("", "Caption") : V.Text(x.Label);
                label.Margin = V.Space(0, 3, 28, 3);
                label.ToolTip = i == 0 ? null : x.Tip;
                Grid.SetRow(label, i);
                g.Children.Add(label);
                for (int c = 0; c < 2; c++)
                {
                    double v = c == 0 ? x.Read : x.Write;
                    var t = i == 0 ? V.Text(c == 0 ? Words.Get("Read") : Words.Get("Write"), "Label") : V.Text(Speed(v), weight: FontWeights.SemiBold);
                    t.Margin = V.Space(top: 3, bottom: 3);
                    t.HorizontalAlignment = HorizontalAlignment.Right;
                    if (i > 0 && x.Small) t.ToolTip = $"{SpeedResult.Iops(v):N0} blocks a second";
                    Grid.SetRow(t, i);
                    Grid.SetColumn(t, c + 1);
                    g.Children.Add(t);
                }
            }
            var sp = new StackPanel();
            sp.Children.Add(g);
            var notes = new List<string> { $"Tested {r.When:g} on {r.Letter}:" };
            if (before != null) notes.Add($"Previous test ({before.When:d}): {Speed(before.SeqRead)} and {Speed(before.SeqWrite)} for large blocks");
            string typical = d.IsNvme && d.LinkMBps > 0 ? $"Its connection carries up to about {d.LinkMBps:N0} MB/s"
                           : d.IsSata && d.Ssd == true ? "A SATA SSD reads up to about 550 MB/s"
                           : d.Ssd == false ? "A hard disk reads about 100 to 280 MB/s, fastest at its start" : null;
            if (typical != null) notes.Add(typical);
            var cap = V.Text(string.Join("\n", notes), "Caption");
            cap.TextWrapping = TextWrapping.Wrap;
            cap.TextTrimming = TextTrimming.None;
            cap.Margin = V.Space(top: 6);
            sp.Children.Add(cap);
            return sp;
        }

#if TESTS   // the developer copy only: the page's own speed test, run for a check
        Action<string> _onStep;
        internal static readonly List<string> RenderReport = new List<string>();

        /// <summary>--action "test|F": the page's own speed test of the drive F: is on, started the way its button
        /// starts it.  What each step showed and the result go to out.png.drives.txt, which ends with DRIVES PAGE
        /// TEST PASSED; the picture (after --delay) shows the card with its result.  --action "testing" (with the
        /// made-up drives): the first drive's card as it is halfway through a test, for the website - nothing is run.</summary>
        public void PrepareForRender(string action) => RenderSteps = RunSteps(action);

        internal Task RenderSteps { get; private set; } = Task.CompletedTask;

        async Task RunSteps(string action)
        {
            if (action == "testing")
            {
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while ((_drives == null || _reading) && wait.ElapsedMilliseconds < 15000) await Task.Delay(20);
                if (_drives == null || _drives.Count == 0) return;
                _test = new CancellationTokenSource();     // as a test does: one at a time, "Read again" waits
                _testing = _drives[0].Number;
                _again.IsEnabled = false;
                Rebuild();
                if (_testStep != null) _testStep.Text = "Reading small blocks, 32 at a time...  (4 of 7)";
                return;
            }
            if (action == null || !action.StartsWith("test|") || action.Length < 6) return;
            char letter = char.ToUpperInvariant(action[5]);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while ((_drives == null || _reading) && sw.ElapsedMilliseconds < 15000) await Task.Delay(20);
            var d = _drives?.FirstOrDefault(x => x.Volumes.Any(v => v.Info.Letter == letter));
            if (d == null) { RenderReport.Add("No drive has " + letter + ":" + Environment.NewLine + "DRIVES PAGE TEST FAILED"); return; }
            int steps = 0;
            _onStep = text => { steps++; RenderReport.Add($"{sw.Elapsed.TotalSeconds,5:0.0} s  {text}"); };
            int before = SpeedHistory.Of(d.Key, _history).Count;
            await TestSpeedAsync(d, letter);
            _onStep = null;
            var tests = SpeedHistory.Of(d.Key, _history);
            var r = tests.Count > before ? tests[0] : null;
            bool gone = !System.IO.File.Exists(SpeedTest.FileFor(letter));
            bool shown = _cardOf.TryGetValue(d.Number, out var card) && Has(card, "Large blocks") && Has(card, "Test again") && _test == null && _again.IsEnabled;
            RenderReport.Add(r == null ? "no result" : $"{sw.Elapsed.TotalSeconds,5:0.0} s  {letter}: {Cli.DriveReport.Speeds(r)}");
            RenderReport.Add($"steps shown: {steps} of 7; the result on the card, with \"Test again\": {shown}; the test file removed: {gone}");
            RenderReport.Add(r != null && steps == 7 && shown && gone ? "DRIVES PAGE TEST PASSED" : "DRIVES PAGE TEST FAILED");
        }

        static bool Has(DependencyObject root, string text)
        {
            if (root is TextBlock tb && tb.Text == text) return true;
            if (root is ContentControl cc && cc.Content is DependencyObject inner && Has(inner, text)) return true;
            if (root is Decorator dec && dec.Child != null && Has(dec.Child, text)) return true;
            if (root is Panel p) foreach (UIElement c in p.Children) if (Has(c, text)) return true;
            return false;
        }
#endif

        static string Speed(double mbps) => (mbps >= 100 ? mbps.ToString("N0") : mbps.ToString("N1")) + " MB/s";
    }
}
