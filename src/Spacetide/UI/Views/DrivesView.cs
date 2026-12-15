using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.Core.Drives;
using Spacetide.Core.Recover;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Drive health: each physical drive as a card - what it reports about its health, its temperature, its wear and
    /// how it is connected, what would help it (each with the page or Windows tool that does it), and a speed test.
    /// Read when the page is first opened, in the background (DriveReader); a hard disk at rest is left resting.
    /// </summary>
    public sealed partial class DrivesView : UserControl, IActivatable, IDetachable
#if TESTS
        , IRenderPrep   // (the developer copy's check of the page's own speed test)
#endif
    {
        readonly MainWindow _main;
        readonly StackPanel _cards = new StackPanel();
        readonly TextBlock _status;
        string _readSummary;
        internal LocationFilter Locations { get; } = new LocationFilter(drivesOnly: true);
        HashSet<string> _volumeRoots;
        readonly Button _again;
        List<DriveHealth> _drives;
        readonly Dictionary<int, Border> _cardOf = new Dictionary<int, Border>();
        List<SpeedResult> _history = new List<SpeedResult>();
        bool? _windowsSendsTrim;
        bool _reading;
        bool _drivesChanged;
        int _trackingRevision;
        bool _useJournal;

#if TESTS   // the developer copy only: screenshots show made-up drives, never this PC's
        internal static List<DriveHealth> Fake;
        internal static List<SpeedResult> FakeTests;
        public bool IsReady => _drives != null && !_reading;
#endif

        public DrivesView(MainWindow main)
        {
            _main = main;
            var page = new StackPanel();
            var titles = new StackPanel();
            titles.Children.Add(V.Text(Words.Get("Drive health"), "H1"));
            var detail = new DockPanel { Margin = V.Space(top: 4) };
            detail.Children.Add(V.Text(Words.Get("Check drive health, temperature and speed."), "Sub"));
            _status = V.Text("", "Sub");
            _status.Margin = V.Space(left: 14);
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextWrapping = TextWrapping.NoWrap;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _status });
            detail.Children.Add(_status);
            titles.Children.Add(detail);
            page.Children.Add(titles);
            _again = V.Button(Words.Get("Refresh readings"), (s, e) => Read(), "Quiet", "IcRefresh");
            _again.VerticalAlignment = VerticalAlignment.Center;
            _again.ToolTip = Words.Get("Refresh health, temperature and free space for each drive");
            var tools = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            Locations.Changed += (s, e) =>
            {
                _volumeRoots = Locations.Paths.Length == 0 ? null : new HashSet<string>(Locations.Paths, StringComparer.OrdinalIgnoreCase);
                if (_drives != null) Build();
            };
            var optimize = V.Button(Words.Get("Open Optimize Drives"), (s, e) => OpenOptimizeDrives(), "Quiet");
            optimize.ToolTip = Words.Get("Choose a drive in Windows to optimize it or change its schedule.");
            optimize.Margin = V.Space(right: 8);
            var showDrives = V.Text(Words.Get("Show drives"), "Caption");
            showDrives.VerticalAlignment = VerticalAlignment.Center;
            tools.Children.Add(showDrives);
            Locations.Margin = V.Space(left: 6, right: 12);
            tools.Children.Add(Locations);
            tools.Children.Add(optimize);
            tools.Children.Add(_again);
            var sections = SectionGrid.Create("drives", "Drive filters|Drive health", 0, tools, _cards);
            sections.Margin = V.Space(top: 8);
            page.Children.Add(sections);
            Content = V.Page(page, V.WidePage);
        }

        public void Activated()
        {
            if (_reading || _test != null) return;
            if (_drives == null || _drivesChanged || _trackingRevision != TrackingSetup.Revision) Read();
            else if (_useJournal != Settings.Current.JournalRefresh) Build();
        }

        /// <summary>The page is let go of (the window went to the notification area): a speed test stops, and its
        /// file is removed.</summary>
        public void Detach() => _test?.Cancel();

        internal void DrivesChanged()
        {
            _drivesChanged = true;
            if (IsVisible && !_reading && _test == null) Read();
        }

        async void Read()
        {
            if (_reading) return;
            using var loading = Loading.Begin(this, Words.Get("Reading drive health"), report: false);
            using var stop = new System.Threading.CancellationTokenSource();
            var pause = new WorkPause();
            using var turn = _main.ScheduleWork("drives", Words.Get("Read drive health"), stop.Token, "health");
            void Report() => _main.ShowToolActivity(this, "drives", "Reading drive health", stop.Cancel, stop.IsCancellationRequested, operation: "health",
                pause: pause);
            using var stopping = stop.Token.Register(Report);
            _reading = true;
            _drivesChanged = false;
            _trackingRevision = TrackingSetup.Revision;
            using var button = new Controls.RunningButton(_again, stop, Words.Get("Stop"));
            _status.Text = turn.Waiting ? Words.Get("Drive health check queued") : Words.Get("Reading the drives...");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            List<DriveHealth> found;
            List<SpeedResult> history;
            using var historyRun = new ScanHistory.BackgroundRun(Words.Get("Read drive health"), "Local drives");
            try
            {
                if (!await turn.Ready) throw new OperationCanceledException();
                Report();
                _status.Text = Words.Get("Reading the drives...");
                (found, history, _windowsSendsTrim) = await Task.Run(() => WorkPause.Run(pause, () =>
                    (DriveReader.ReadAll(token: stop.Token), SpeedHistory.Load(), TrimStatus.WindowsSendsTrim())));
            }
            catch (OperationCanceledException)
            {
                await historyRun.FinishAsync("Stopped", "Drive health read stopped.");
                _reading = false;
                _again.IsEnabled = true;
                _status.Text = Words.Get("Drive health read stopped.");
                return;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                await historyRun.FinishAsync("Failed", ex.Message);
                App.WriteCrash("drive health", ex);
                found = new List<DriveHealth>();
                history = new List<SpeedResult>();
            }
            finally { _main.ShowToolActivity(this, "drives", null, operation: "health"); }
#if TESTS
            if (Fake != null) { found = Fake; history = FakeTests ?? new List<SpeedResult>(); _windowsSendsTrim = true; }
#endif
            await historyRun.FinishAsync("Completed", $"{found.Count:N0} drives read.");
            _drives = found;
            _history = history;
            _readSummary = found.Count == 0 ? "Windows did not report any readable drives."
                         : $"Read {found.Count} drive{(found.Count == 1 ? "" : "s")} in {sw.ElapsedMilliseconds:N0} ms at {DateTime.Now:t}";
            Build();
            _again.IsEnabled = _test == null;
            _reading = false;
            if (_trackingRevision != TrackingSetup.Revision || _drivesChanged && IsVisible) _ = Dispatcher.BeginInvoke(new Action(Read));
        }

        void Build()
        {
            _useJournal = Settings.Current.JournalRefresh;
            _cards.Children.Clear();
            _cardOf.Clear();
            foreach (var d in _drives)
            {
                if (_volumeRoots != null && !d.Volumes.Any(v => _volumeRoots.Contains(v.Info.Root))) continue;
                var card = new Border { Style = V.StyleOf("Card"), Margin = V.Space(top: _cards.Children.Count == 0 ? 0 : 16) };
                _cardOf[d.Number] = card;
                Fill(card, d);
                _cards.Children.Add(card);
            }
            _status.Text = _volumeRoots == null ? _readSummary : $"Showing {_cardOf.Count} of {_drives.Count} physical drives";
            if (_volumeRoots != null && _cards.Children.Count == 0)
                _cards.Children.Add(V.Text(Words.Get("No physical drive matches the selected locations."), "Sub"));
        }

        /// <summary>The drive's card, made anew in place (after a speed test, or reading a resting drive).</summary>
        void Fill(Border card, DriveHealth d)
        {
            var sp = new StackPanel();
            sp.Children.Add(Header(d));
            if (d.Asleep) sp.Children.Add(Resting(d));
            else if (!d.HasHealth)
            {
                var none = V.Text(Words.Get("Health readings are unavailable. This is common for USB drives, memory cards and drives connected through RAID."), "Sub");
                none.Margin = V.Space(top: 12);
                sp.Children.Add(none);
            }
            var figures = Figures(d);
            if (figures.Children.Count > 0) sp.Children.Add(figures);

            var tests = SpeedHistory.Of(d.Key, _history);
            var advice = DriveAdvice.For(d, tests.FirstOrDefault(), tests.Skip(1).FirstOrDefault(), _windowsSendsTrim);
            sp.Children.Add(Section("WHAT WOULD HELP"));
            if (advice.Count == 0)
                sp.Children.Add(Line("IcCheck", V.Res("Success"), d.HasHealth ? Words.Get("No health issues reported.") : Words.Get("No suggestions from the readings available for this drive.")));
            foreach (var a in advice) sp.Children.Add(AdviceRow(a));
            foreach (var v in d.Volumes)
            {
                if (d.Asleep || !TrackingSetup.Offered(v.Info, Settings.Current.JournalRefresh)) continue;
                var setup = V.Button($"Enable faster rescans on {v.Info.Letter}:…", async (s, e) =>
                {
                    bool attempted = await TrackingSetup.Run(_main, this, v.Info, () => { _cards.IsEnabled = false; _again.IsEnabled = false; });
                    if (!attempted) return;
                    _cards.IsEnabled = true;
                    Read();
                }, "Quiet");
                setup.HorizontalAlignment = HorizontalAlignment.Left;
                setup.IsEnabled = _test == null;
                setup.ToolTip = Words.Get("After one full scan, SpaceTide can use the NTFS change journal to check only what changed.");
                sp.Children.Add(setup);
            }

            sp.Children.Add(Section("SPEED"));
            sp.Children.Add(SpeedPanel(d, tests));
            var readings = Readings(d);
            if (readings != null) sp.Children.Add(V.Fold("drive-readings-" + d.Key, Words.Get("All readings"), Words.Get("Fewer readings"), false, readings));
            card.Child = sp;
        }

        FrameworkElement Header(DriveHealth d)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = new LayoutBorder(10) { Width = 40, Height = 40, Background = V.Res("AccentSoft"), VerticalAlignment = VerticalAlignment.Top };
            ic.Child = V.Icon("IcDrive", 18, V.Res("AccentHover"));
            g.Children.Add(ic);
            var t = new StackPanel { Margin = V.Space(left: 14, right: 12, bottom: 2), VerticalAlignment = VerticalAlignment.Center };
            var name = V.Text(d.Model.Length > 0 ? d.Model : "Drive " + d.Number, "H3");
            name.ToolTip = d.Firmware.Length > 0 ? "Firmware " + d.Firmware : null;
            t.Children.Add(name);
            var parts = new List<string> { d.Kind };
            if (d.Bytes > 0) parts.Add(DriveHealth.MakerBytes(d.Bytes));
            parts.AddRange(d.Volumes.Select(v => v.Info.DisplayName));
            var line = V.Text(string.Join(", ", parts), "Caption");
            line.Margin = V.Space(top: 4);
            t.Children.Add(line);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            var (bg, fg) = d.Verdict switch
            {
                HealthVerdict.Good => (V.Res("SuccessSoft"), V.Res("Success")),
                HealthVerdict.Watch => (V.Res("WarningSoft"), V.Res("Warning")),
                HealthVerdict.Bad => (V.Res("DangerSoft"), V.Res("DangerText")),
                _ => (V.Res("Track"), V.Res("Text2")),
            };
            var chip = V.Chip(d.VerdictText, bg, fg);
            chip.ToolTip = d.Reasons.Count > 0 ? d.ReasonText : d.Verdict == HealthVerdict.Good ? Words.Get("The drive reports no health issues.") : null;
            ((TextBlock)chip.Child).FontSize = 12;
            Grid.SetColumn(chip, 2);
            g.Children.Add(chip);
            if (d.Reasons.Count == 0) return g;
            var outer = new StackPanel();
            outer.Children.Add(g);
            var why = V.Text(d.ReasonText, "Sub", brush: d.Verdict == HealthVerdict.Bad ? V.Res("DangerText") : V.Res("Warning"));
            why.TextTrimming = TextTrimming.None;
            why.Margin = V.Space(left: 54, top: 10);
            outer.Children.Add(why);
            return outer;
        }

        FrameworkElement Resting(DriveHealth d)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(top: 12) };
            var t = V.Text(Words.Get("This drive is asleep."), "Sub");
            t.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(t);
            var wake = V.Button(Words.Get("Wake drive"), null, "Quiet");
            wake.Margin = V.Space(left: 12);
            wake.ToolTip = Words.Get("Wake this drive to read its health. This can take a few seconds.");
            wake.Click += async (s, e) =>
            {
                using var loading = Loading.Begin(this, Words.Get("Waking the drive"));
                wake.IsEnabled = false;
                var fresh = await Task.Run(() => DriveReader.ReadOne(d, wake: true));
                int i = _drives.IndexOf(d);
                if (i >= 0) _drives[i] = fresh;
                if (_cardOf.TryGetValue(d.Number, out var card)) Fill(card, fresh);
            };
            row.Children.Add(wake);
            return row;
        }

        /// <summary>The four or five figures that say most, as tiles: temperature, wear (an SSD's life used, a hard
        /// disk's damaged sectors), time powered on, data written, connection.</summary>
        Panel Figures(DriveHealth d)
        {
            // the figures share the card's width, none narrower than its text and none wider than reads well
            var w = new FillPanel { MinItemWidth = 150, MaxItemWidth = 280, Gap = 10, ShareRow = true, FitContent = true, Margin = V.Space(top: 14, bottom: 10) };
            if (d.TempC is int t)
            {
                var ink = d.TempCritC is int c && t >= c ? V.Res("DangerText") : t >= d.WarnAt ? V.Res("Warning") : null;
                Tile(w, $"{t} °C", Words.Get("Temperature"), ink, $"It warns at {d.WarnAt} °C" + (d.TempCritC is int cc ? $" and is in danger at {cc} °C" : "") +
                     " - above that it slows itself down to cool off");
            }
            if (d.LifeUsedPercent is int used)
                Tile(w, used + "%", Words.Get("Life used"), used >= 90 ? V.Res("Warning") : null,
                     Words.Get("Percentage of the drive's rated write life used. It can still work past 100%."));
            else if (d.Ssd == false && (d.Reallocated != null || d.Pending != null || d.Uncorrectable != null))
            {
                long bad = (d.Reallocated ?? 0) + (d.Pending ?? 0) + (d.Uncorrectable ?? 0);
                Tile(w, bad.ToString("N0"), Words.Get("Damaged sectors"), bad > 0 ? V.Res("Warning") : null,
                     Words.Get("Disk sectors that were replaced or are hard to read."));
            }
            if (d.PowerOnHours is long h) Tile(w, DriveHealth.Hours(h), Words.Get("Powered on"), null, $"{h:N0} hours in all" + (d.PowerCycles is long pc ? $", started {pc:N0} times" : ""));
            if (d.BytesWritten is long wr) Tile(w, DriveHealth.MakerBytes(wr), Words.Get("Total written"), null, d.BytesRead is long rd ? DriveHealth.MakerBytes(rd) + " read in total" : null);
            if (d.Link.Length > 0) Tile(w, d.Link, Words.Get("Connection"), d.LinkSlower ? V.Res("Warning") : null,
                d.LinkSlower ? "It can do " + d.LinkMax : d.LinkMBps > 0 ? $"Carries up to about {d.LinkMBps:N0} MB/s" : null);
            return w;
        }

        static void Tile(Panel host, string value, string label, Brush ink, string tip)
        {
            var b = new LayoutBorder(10) { Background = V.Res("Elevated"), Padding = V.Space(14, 10, 14, 10), ToolTip = tip };
            var sp = new StackPanel();
            sp.Children.Add(V.Text(value, size: 19, weight: FontWeights.SemiBold, brush: ink));
            var l = V.Text(label, "Caption");
            l.Margin = V.Space(top: 2);
            sp.Children.Add(l);
            b.Child = sp;
            host.Children.Add(b);
        }

        static TextBlock Section(string title)
        {
            var t = V.Text(title, "Label");
            t.Margin = V.Space(top: 14, bottom: 8);
            return t;
        }

        static FrameworkElement Line(string icon, Brush ink, string text)
        {
            var g = new Grid { Margin = V.Space(bottom: 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            const double line = 19;
            var ic = V.Icon(icon, 14, ink);
            ic.VerticalAlignment = VerticalAlignment.Top;
            // level with the middle of the first line: a Path drawn Stretch="Uniform" puts its shape at the top of its box,
            // so a wide one (the tick) is placed by the height it draws, not by its box - it rode 2 px high
            var shape = ic.Data.Bounds;
            double drawn = shape.IsEmpty || shape.Width <= 0 ? 14 : 14 * Math.Min(1, shape.Height / shape.Width);
            ic.Margin = new Thickness(0, (line - drawn) / 2, 10, 0);
            g.Children.Add(ic);
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = line };
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            return g;
        }

        FrameworkElement AdviceRow(Advice a)
        {
            var (icon, ink) = a.Level switch
            {
                AdviceLevel.Urgent => ("IcAlert", V.Res("DangerText")),
                AdviceLevel.Watch => ("IcAlert", V.Res("Warning")),
                _ => ("IcSparkle", V.Res("AccentHover")),
            };
            var row = (Grid)Line(icon, ink, a.Text);
            string label = a.Action switch
            {
                AdviceAction.Backup => Words.Get("Backup settings"),
                AdviceAction.Cleanup => Words.Get("Free up space"),
                AdviceAction.LargestFiles => Words.Get("Largest files"),
                AdviceAction.Optimize => Words.Get("Optimize Drives"),
                AdviceAction.DeviceManager => Words.Get("Device Manager"),
                _ => null,
            };
            if (label == null) return row;
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var b = V.Button(label, (s, e) => Act(a), "Quiet");
            b.Margin = V.Space(left: 14);
            b.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(b, 2);
            row.Children.Add(b);
            return row;
        }

        void Act(Advice a)
        {
            switch (a.Action)
            {
                case AdviceAction.Backup: ShellOps.OpenWithShell("ms-settings:backup"); break;
                case AdviceAction.Cleanup: _main.ShowView("clean"); break;
                case AdviceAction.LargestFiles: _main.ShowView("files"); break;
                case AdviceAction.Optimize: OpenOptimizeDrives(); break;
                case AdviceAction.DeviceManager: ShellOps.OpenWithShell("devmgmt.msc"); break;
            }
        }

        void OpenOptimizeDrives()
        {
            string path = System.IO.Path.Combine(Environment.SystemDirectory, "dfrgui.exe");
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // UAC cancelled
            catch (System.ComponentModel.Win32Exception ex) { Dialogs.Error(_main, Words.Get("Couldn’t open Optimize Drives"), ex.Message); }
        }

        /// <summary>Every reading, for those who want them all - under a fold, in two columns.</summary>
        FrameworkElement Readings(DriveHealth d)
        {
            var rows = new List<(string, string)>();
            void Add(string k, string v) { if (!string.IsNullOrEmpty(v)) rows.Add((k, v)); }
            Add("Model", d.Model);
            Add("Firmware", d.Firmware);
            Add("Connection", d.Link + (d.LinkSlower ? " (it can do " + d.LinkMax + ")" : ""));
            if (d.TempC is int t) Add("Temperature", $"{t} °C");
            Add("Warning temperature", d.TempWarnC is int wt ? wt + " °C" : null);
            Add("Critical temperature", d.TempCritC is int ct ? ct + " °C" : null);
            Add("Time above warning temperature", d.MinutesOverWarning is long mw ? DriveHealth.HeatDuration(mw) : null);
            Add("Time above critical temperature", d.MinutesOverCritical is long mc ? DriveHealth.HeatDuration(mc) : null);
            Add("Life used", d.LifeUsedPercent is int u ? u + "%" : null);
            Add("Spare room left", d.SparePercent is int s ? $"{s}% (it warns below {d.SpareThresholdPercent}%)" : null);
            Add("Powered on", d.PowerOnHours is long h ? $"{h:N0} hours" : null);
            Add("Times started", d.PowerCycles?.ToString("N0"));
            Add("Power lost without warning", d.UnsafeShutdowns?.ToString("N0"));
            Add("Total written", d.BytesWritten is long w ? DriveHealth.MakerBytes(w) : null);
            Add("Total read", d.BytesRead is long r ? DriveHealth.MakerBytes(r) : null);
            Add("Data errors", d.MediaErrors?.ToString("N0"));
            Add("Error log entries", d.ErrorLogEntries?.ToString("N0"));
            Add("Replaced sectors", d.Reallocated?.ToString("N0"));
            Add("Sectors waiting to be replaced", d.Pending?.ToString("N0"));
            Add("Unreadable sectors", d.Uncorrectable?.ToString("N0"));
            Add("Cable errors", d.CrcErrors?.ToString("N0"));
            Add("Drive expects to fail", d.FailurePredicted is bool fp ? (fp ? "Yes" : "No") : null);
            Add("Write caching", d.WriteCache is bool wc ? (wc ? "On" : "Off") + (d.FlushOff == true ? " (Windows' flushing of it is turned off)" : "") : null);
            if (d.Trim == true || d.Ssd == true)
                Add("Device TRIM", d.DeviceTrim);
            if (d.Ssd == true && d.Volumes.Any(v => v.Info.IsNtfs))
                Add("Windows TRIM setting (NTFS)", _windowsSendsTrim == true ? "On" : _windowsSendsTrim == false ? "Off" : "Unknown");
            foreach (var v in d.Volumes)
            {
                var info = v.Info;
                string prefix = info.Letter + ": ";
                Add(prefix + "file system", info.FileSystemName);
                if (info.TotalBytes > 0) Add(prefix + "free space", $"{Format.Bytes(info.FreeBytes)} of {Format.Bytes(info.TotalBytes)}");
                if (info.ClusterSize > 0) Add(prefix + "allocation unit", $"{info.ClusterSize:N0} bytes");
                if (info.SectorSize > 0) Add(prefix + "logical sector", $"{info.SectorSize:N0} bytes");
                if (info.IsNtfs) Add(prefix + "file change tracking", v.ChangeTracking);
                Add(prefix + "last optimized by Windows", v.Optimized is DateTime o ? o.ToString("d") + (v.FragmentedPercent is int f ? $" ({f}% fragmented at last run)" : "") : "Unknown");
            }
            if (d.Attributes != null)
                Add("SMART attributes", string.Join("  ", d.Attributes.Select(a => $"{a.Id}: {a.Current}/{a.Worst} raw {a.Raw}")));
            if (rows.Count == 0) return null;

            var g = new Grid { Margin = V.Space(bottom: 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < rows.Count; i++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = V.Text(rows[i].Item1, "Caption");
                k.Margin = V.Space(0, 3, 24, 3);
                Grid.SetRow(k, i);
                g.Children.Add(k);
                var v = new TextBlock { Text = rows[i].Item2, TextWrapping = TextWrapping.Wrap, Margin = V.Space(top: 2, bottom: 2) };
                Grid.SetRow(v, i);
                Grid.SetColumn(v, 1);
                g.Children.Add(v);
            }
            return g;
        }
    }
}
