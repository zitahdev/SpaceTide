using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// What opens on pointing at the title bar's memory figure (<see cref="MemoryReadout"/>): what the figure is, the
    /// last five minutes of it as a graph, and the other figures of the same reading.  Made the first time it opens and
    /// filled in only while it is open, by the readout's reading once a second, so nobody pays for it who never looks.
    /// </summary>
    /// <remarks>Calls into Windows go without .NET Framework's permission check (see <see cref="Native"/>).</remarks>
    [System.Security.SuppressUnmanagedCodeSecurity]
    internal sealed class MemoryCard : StackPanel
    {
        readonly MemoryHistory _history;
        readonly TextBlock _about, _now, _share, _highest, _workingSet, _setAside, _objects;
        readonly UIElement[] _setAsideRow;
        readonly MemoryGraph _graph;
        bool? _privateWorkingSet;

        public MemoryCard(MemoryHistory history)
        {
            _history = history;
            Width = 300;
            Margin = new Thickness(2, 4, 2, 4);
            Children.Add(Text(Words.Get("Memory SpaceTide is using"), 13, "Text", semi: true));
            Children.Add(_about = Text("", 11.5, "Muted"));
            _about.Margin = new Thickness(0, 2, 0, 0);

            var now = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            now.Children.Add(_now = Text("", 22, "Text", semi: true));
            now.Children.Add(_share = Text("", 12, "Text2"));
            _share.VerticalAlignment = VerticalAlignment.Bottom;
            _share.Margin = new Thickness(10, 0, 0, 5);
            Children.Add(now);

            Children.Add(_graph = new MemoryGraph(history) { Height = 92, Margin = new Thickness(0, 6, 0, 0) });
            AutomationProperties.SetName(_graph, Words.Get("Memory SpaceTide used in the last 5 minutes"));

            var rows = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            rows.ColumnDefinitions.Add(new ColumnDefinition());
            rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _highest = Row(rows, Words.Get("Highest in the last 5 minutes"));
            _workingSet = Row(rows, Words.Get("With the Windows files it shares"));
            _setAside = Row(rows, Words.Get("Set aside for it (Commit size)"));
            _setAsideRow = new UIElement[] { rows.Children[rows.Children.Count - 2], _setAside };
            _objects = Row(rows, Words.Get("Held in .NET objects"));
            Children.Add(rows);

            var footer = Text(Words.Get("Read once a second while the window shows. Turn off “Memory use” in Settings, under Appearance, to hide it."), 11.5, "Muted");
            footer.Margin = new Thickness(0, 10, 0, 0);
            Children.Add(footer);
        }

        internal MemoryGraph Graph => _graph;

        static TextBlock Text(string text, double size, string brush, bool semi = false)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            if (semi) t.FontWeight = FontWeights.SemiBold;
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        static TextBlock Row(Grid rows, string label)
        {
            int row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition());
            var name = Text(label, 12, "Text2");
            name.Margin = new Thickness(0, row == 0 ? 0 : 4, 12, 0);
            var value = Text("", 12, "Text", semi: true);
            value.Margin = new Thickness(0, row == 0 ? 0 : 4, 0, 0);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            rows.Children.Add(name);
            rows.Children.Add(value);
            return value;
        }

        /// <summary>The figures of <paramref name="usage"/>, the newest reading, and the graph drawn again.</summary>
        public void Show(MemoryReadout.Usage usage)
        {
            if (_privateWorkingSet != usage.PrivateWorkingSet)
            {
                _privateWorkingSet = usage.PrivateWorkingSet;
                _about.Text = usage.PrivateWorkingSet
                    ? Words.Get("Its own memory in RAM, counted the way Task Manager’s Memory column counts it.")
                    : Words.Get("The memory Windows has set aside for it (Task Manager’s Commit size). This version of Windows does not count a program’s own memory in RAM.");
                // on older Windows the figure is the memory set aside: it would say the same twice
                foreach (var e in _setAsideRow) e.Visibility = usage.PrivateWorkingSet ? Visibility.Visible : Visibility.Collapsed;
            }
            Set(_now, Format.Bytes(usage.Own));
            long ram = Installed();
            Set(_share, ram > 0 ? Format.Percent(usage.Own / (double)ram) + " of this PC’s " + Format.Bytes(ram) : "");
            Set(_highest, Format.Bytes(Math.Max(usage.Own, _history.Highest(Stopwatch.GetTimestamp() - MemoryHistory.Span))));
            Set(_workingSet, Format.Bytes(usage.WorkingSet));
            Set(_setAside, Format.Bytes(usage.SetAside));
            Set(_objects, Format.Bytes(GC.GetTotalMemory(false)));
            _graph.InvalidateVisual();
        }

        static void Set(TextBlock t, string text)
        {
            if (t.Text != text) t.Text = text;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus   // MEMORYSTATUSEX
        {
            public int Length, Load;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        static long _installed = -1;

        /// <summary>The PC's memory Windows can use, read once; 0 if Windows does not say.</summary>
        static long Installed()
        {
            if (_installed < 0)
            {
                var s = new MemoryStatus { Length = Marshal.SizeOf(typeof(MemoryStatus)) };
                _installed = GlobalMemoryStatusEx(ref s) ? (long)s.TotalPhys : 0;
            }
            return _installed;
        }
    }

    /// <summary>
    /// The card's graph: the last five minutes of the figure, in the look of Changes' tide chart (a line over fading
    /// water), from zero up to a round size above the highest.  Time the figure was not read - the window minimized or
    /// in the notification area - is left empty rather than drawn across.  Drawn in one pass straight from
    /// <see cref="MemoryHistory"/>'s arrays.
    /// </summary>
    internal sealed class MemoryGraph : FrameworkElement
    {
        static readonly Typeface Face = new Typeface("Segoe UI");
        static readonly double[] Steps = { 1, 1.5, 2, 3, 4, 5, 6, 8, 10 };
        /// <summary>Readings further apart than this were not taken in between: the line stops and starts again.</summary>
        static readonly long Gap = 5 * Stopwatch.Frequency;
        readonly MemoryHistory _history;

        public MemoryGraph(MemoryHistory history) => _history = history;

        /// <summary>The size at the top of the scale when it was last drawn; 0 before.</summary>
        internal long Top { get; private set; }

        /// <summary>The stretches of line it last drew: one more for each time the figure was not read in between.</summary>
        internal int Stretches { get; private set; }

        /// <summary>How many times it has been drawn.</summary>
        internal int Drawn { get; private set; }

        FormattedText Txt(string s) =>
            new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 10.5, Theme.Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        /// <summary>A round size a little above <paramref name="most"/> ("150 MB", "2.00 GB"), in the units sizes show in.</summary>
        internal static long Round(long most)
        {
            if (most <= 0) return 0;
            double unit = Format.DecimalUnits ? 1e6 : 1 << 20, amount = most * 1.15 / unit;
            if (amount >= 1000)
            {
                unit *= Format.DecimalUnits ? 1000 : 1024;
                amount = most * 1.15 / unit;
            }
            double power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, amount))));
            foreach (double step in Steps)
                if (step * power >= amount) return (long)(step * power * unit);
            return (long)(10 * power * unit);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            var plot = new Rect(0, 16, w, Math.Max(10, h - 16 - 18));   // room above for the scale, below for the times
            int n = _history.Count;
            long end = n > 0 ? _history.At(n - 1) : 0, start = end - MemoryHistory.Span;
            long top = Round(_history.Highest(start));
            Top = top;
            Stretches = 0;
            Drawn++;

            var grid = new Pen(Theme.Line, 1);
            grid.Freeze();
            double yTop = Math.Round(plot.Top) + 0.5, yBase = Math.Round(plot.Bottom) - 0.5;
            dc.DrawLine(grid, new Point(0, yTop), new Point(w, yTop));
            dc.DrawLine(grid, new Point(0, yBase), new Point(w, yBase));
            if (top > 0)
            {
                var scale = Txt(Format.Bytes(top));
                dc.DrawText(scale, new Point(0, yTop - scale.Height - 1));
            }
            var ago = Txt("5 minutes ago");
            dc.DrawText(ago, new Point(0, plot.Bottom + 3));
            var now = Txt("now");
            dc.DrawText(now, new Point(w - now.Width, plot.Bottom + 3));
            if (n == 0 || top <= 0) return;

            double X(long t) => plot.Right - plot.Width * (end - t) / MemoryHistory.Span;
            double Y(long bytes) => plot.Bottom - plot.Height * Math.Min(1, bytes / (double)top);

            // the line and the water under it, a figure for each stretch read without a break
            var line = new StreamGeometry();
            var area = new StreamGeometry();
            var last = new Point();
            using (var g = line.Open())
            using (var a = area.Open())
            {
                long before = long.MinValue;
                for (int i = 0; i < n; i++)
                {
                    long t = _history.At(i);
                    if (t < start) continue;
                    var p = new Point(X(t), Y(_history.Bytes(i)));
                    if (Stretches == 0 || t - before > Gap)
                    {
                        if (Stretches > 0) a.LineTo(new Point(last.X, plot.Bottom), false, false);
                        g.BeginFigure(p, false, false);
                        a.BeginFigure(new Point(p.X, plot.Bottom), true, true);
                        a.LineTo(p, false, false);
                        Stretches++;
                    }
                    else
                    {
                        g.LineTo(p, true, true);
                        a.LineTo(p, false, false);
                    }
                    last = p;
                    before = t;
                }
                if (Stretches > 0) a.LineTo(new Point(last.X, plot.Bottom), false, false);
            }
            line.Freeze();
            area.Freeze();
            var c = Theme.AccentColor;
            var water = new LinearGradientBrush(Color.FromArgb(Theme.IsLight ? (byte)70 : (byte)90, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
            water.Freeze();
            dc.DrawGeometry(water, null, area);
            var pen = new Pen(Theme.Accent, 2) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, line);
            // now: a ring on the newest reading
            var ring = new Pen(Theme.Accent, 1.5);
            ring.Freeze();
            dc.DrawEllipse(Theme.Elevated, ring, last, 3.5, 3.5);
        }
    }
}
