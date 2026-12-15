using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        static Border SampleBox(string name, UIElement content)
        {
            var box = new LayoutBorder(8)
            {
                Background = V.Res("SegmentHostBg"), Padding = new Thickness(14, 10, 14, 10),
                Margin = V.Space(top: 8, bottom: 4), Child = content
            };
            AutomationProperties.SetName(box, name);
            return box;
        }

        static FrameworkElement FolderSample(out Action update)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            void Cell(FrameworkElement child, int row, int column)
            {
                child.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(child, row);
                Grid.SetColumn(child, column);
                grid.Children.Add(child);
            }
            void Number(string text, int row, int column)
            {
                var label = V.Text(text, row == 0 ? "Caption" : "Sub");
                label.HorizontalAlignment = HorizontalAlignment.Right;
                label.Margin = V.Space(left: 16);
                Cell(label, row, column);
            }

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(V.Text(Words.Get("Example folders"), "Caption"), 0, 0);
            Number(Words.Get("Of parent"), 0, 2);
            Number(Words.Get("Of location"), 0, 3);
            var folders = new[] { ("Media", 1.0), ("Photos", 0.42), ("Trips", 0.21), ("Summer", 0.07) };
            var names = new TextBlock[folders.Length];
            var bars = new FolderShareBar[folders.Length];
            for (int i = 0; i < folders.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
                var (name, share) = folders[i];
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(left: i * 14) };
                line.Children.Add(V.Icon(i < folders.Length - 1 ? "IcFolderOpen" : "IcFolder", 14, Visuals.FolderBrush));
                names[i] = V.Text(name);
                names[i].Margin = V.Space(left: 7);
                names[i].VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(names[i]);
                Cell(line, i + 1, 0);
                double parent = i == 0 ? 1 : share / folders[i - 1].Item2;
                bars[i] = new FolderShareBar
                {
                    CompareFolders = true, Depth = i, Fraction = parent, TotalFraction = share,
                    Height = 16, Margin = V.Space(left: 20, right: 6)
                };
                Cell(bars[i], i + 1, 1);
                Number(i == 0 ? "—" : Format.Percent(parent), i + 1, 2);
                Number(Format.Percent(share), i + 1, 3);
            }
            update = () =>
            {
                for (int i = 0; i < names.Length; i++)
                {
                    names[i].FontWeight = S.FolderWeight(bars[i].TotalFraction);
                    bars[i].InvalidateVisual();
                }
            };
            update();
            return SampleBox("Folder list preview", grid);
        }

        static FrameworkElement FileSample(out Action update)
        {
            var row = new UniformGrid { Rows = 1 };
            TextBlock Column(TextBlock label)
            {
                var column = new StackPanel { Margin = V.Space(right: 6) };
                column.Children.Add(label);
                var value = V.Text("", "H3", size: 13);
                value.TextWrapping = TextWrapping.Wrap;
                value.Margin = V.Space(top: 3);
                column.Children.Add(value);
                row.Children.Add(column);
                return value;
            }
            Column(V.Text(Words.Get("Example file"), "Caption")).Text = "Project.bin";
            var measure = V.Text("", "Caption");
            var size = Column(measure);
            var date = Column(V.Text(Words.Get("Last change"), "Caption"));
            long changed = DateTime.Today.AddDays(-4).Add(new TimeSpan(14, 35, 20)).ToFileTimeUtc();
            update = () =>
            {
                long bytes = S.LogicalSize ? 4_523_260_928L : 1_325_379_584L;
                measure.Text = S.LogicalSize ? Words.Get("Logical size") : Words.Get("Size on disk");
                size.Text = Format.Bytes(bytes);
                size.ToolTip = Format.Count(bytes) + " bytes";
                date.Text = S.LastChange(changed);
            };
            update();
            return SampleBox("File list preview", row);
        }

        // A static clock face per preview, drawn once. No timers or live controls.
        sealed class ScanDial : FrameworkElement
        {
            readonly DateTime _at;
            readonly Brush _ink;
            public ScanDial(DateTime at, Brush ink)
            {
                _at = at;
                _ink = ink;
                Width = Height = 34;
                FlowDirection = FlowDirection.LeftToRight;
            }
            protected override void OnRender(DrawingContext dc)
            {
                var center = new Point(17, 17);
                Point At(double turns, double radius) => center + new Vector(Math.Sin(turns * 2 * Math.PI) * radius,
                    -Math.Cos(turns * 2 * Math.PI) * radius);
                var hand = new Pen(_ink, 2) { EndLineCap = PenLineCap.Round };
                dc.PushOpacity(0.13);
                dc.DrawEllipse(_ink, null, center, 17, 17);
                dc.Pop();
                var tick = new Pen(_ink, 1.2);
                for (int i = 0; i < 12; i++)
                    dc.DrawLine(tick, At(i / 12.0, i % 3 == 0 ? 12 : 14), At(i / 12.0, 15));
                dc.DrawLine(hand, center, At(_at.TimeOfDay.TotalHours / 12, 6.5));
                dc.DrawLine(hand, center, At(_at.Minute / 60.0, 10));
                dc.DrawEllipse(_ink, null, center, 2, 2);
            }
        }

        static FrameworkElement ScheduleSample(ScanSchedule schedule)
        {
            var panel = new StackPanel();
            DateTime now = DateTime.Now;
            DateTime[] Following(DateTime next)
            {
                var second = schedule.NextDue(next, next).Value;
                return new[] { next, second, schedule.NextDue(second, second).Value };
            }
            var first = schedule.NextDue(now, now);
            if (!first.HasValue) return null;
            var times = Following(first.Value);
            // Calendar schedules share a time. Intervals run on each location's own clock.
            if (schedule.Kind == ScheduleKind.Every && !Settings.Disabled)
            {
                var locations = BackgroundTasks.Watched().Select(i => (i.Target, Due: BackgroundTasks.NextCheck(i, now)))
                    .Where(item => item.Due.HasValue).OrderBy(item => item.Due).ToList();
                if (locations.Count == 0) return null;
                times = locations.SelectMany(item => Following(item.Due.Value)).Distinct().OrderBy(time => time).Take(3).ToArray();
                foreach (var location in locations)
                {
                    var next = V.Text(ScanSet.Label(location.Target) + "   ·   " + location.Due.Value.ToString("g"), "Sub");
                    next.TextWrapping = TextWrapping.Wrap;
                    next.Margin = V.Space(top: 5);
                    panel.Children.Add(next);
                }
            }
            var row = new UniformGrid { Rows = 1 };
            for (int i = 0; i < times.Length; i++)
            {
                var after = times[i];
                var ink = i == 0 ? V.Res("Accent2") : V.Res("Text2");
                var cell = new DockPanel { Margin = V.Space(top: 4, bottom: 4, right: 6) };
                var clock = new ScanDial(after, ink);
                clock.Margin = V.Space(right: 10);
                cell.Children.Add(clock);
                var column = new StackPanel();
                var time = V.Text(schedule.Kind == ScheduleKind.Every ? after.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : schedule.Time, size: 22, brush: ink, weight: FontWeights.SemiBold);
                var day = V.Text(after.ToString("ddd, MMM d"), "Caption");
                day.TextWrapping = TextWrapping.Wrap;
                column.Children.Add(time);
                column.Children.Add(day);
                cell.Children.Add(column);
                row.Children.Add(cell);
            }
            panel.Children.Insert(0, row);
            return SampleBox("Next three scheduled times", panel);
        }
    }
}
