#if TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        /// <summary>
        /// --render-all: the title bar's memory figure and the card that opens on hover or click. The card shows
        /// the figure the title bar shows, keeps itself up to date while it is open and does
        /// nothing once closed; its graph leaves a gap where nothing was read.  Times a reading, the card's making, its
        /// opening and an update while it is open; pictures of the figure and of the card in a dark and a light theme;
        /// memory-card.txt, which must end with MEMORY CARD PASSED.
        /// </summary>
        async Task CheckMemoryCard(string dir)
        {
            async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            const long mb = 1 << 20;
            var lines = new List<string>();
            bool passed = true;
            void Note(bool ok, string what)
            {
                lines.Add((ok ? "ok     " : "WRONG  ") + what);
                passed &= ok;
            }
            var readout = MemoryUse;
            void PointAt(bool over) => readout.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = over ? MouseEnterEvent : MouseLeaveEvent
            });
            void ClickMemory() => InputManager.Current.ProcessInput(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseUpEvent,
                Source = readout
            });
            bool Press(UIElement element)
            {
                var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = Mouse.PreviewMouseDownEvent
                };
                element.RaiseEvent(press);
                return !press.Handled;
            }
            ShowView("home");
            await Task.Delay(2200);   // two readings
            await Idle();
            int before = readout.History.Count;
            Note(readout.IsVisible && readout.Value.EndsWith("B", StringComparison.Ordinal) && before > 0 && readout.Card == null,
                 $"the title bar shows MEMORY {readout.Value}; no card made before it is pointed at");
            await Capture(Path.Combine(dir, "memory-figure.png"), (FrameworkElement)readout.Parent);

            // a reading as the timer takes it while the card is closed: the call into Windows, the history and the text
            var history = new MemoryHistory();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 10000; i++)
            {
                var u = MemoryReadout.ReadUsage();
                history.Add(Stopwatch.GetTimestamp(), u.Own);
                Format.Bytes(u.Own);
            }
            double reading = sw.Elapsed.TotalMilliseconds / 10;   // microseconds
            // and making the figure, as the window does at start (its card is not made then)
            sw.Restart();
            for (int i = 0; i < 100; i++) GC.KeepAlive(new MemoryReadout());
            double making = sw.Elapsed.TotalMilliseconds * 10;   // microseconds

            // what any tooltip costs the first time one opens (a window of its own for it, its template): paid here by a
            // plain one, as the title bar's buttons have, so what follows is the card's own part
            var plain = new ToolTip { Content = "Minimize", PlacementTarget = (UIElement)readout.Parent };
            sw.Restart();
            plain.IsOpen = true;
            plain.UpdateLayout();
            double firstTip = sw.Elapsed.TotalMilliseconds;
            await Idle();
            plain.IsOpen = false;
            await Idle();
            sw.Restart();
            plain.IsOpen = true;
            plain.UpdateLayout();
            double plainAgain = sw.Elapsed.TotalMilliseconds;
            await Idle();
            plain.IsOpen = false;
            await Idle();

            // A click during the hover delay opens the card immediately.
            UpdateLayout();   // nothing else waiting to be laid out in what is timed
            PointAt(true);
            Note(readout.Card == null, "hover waits before opening the card");
            sw.Restart();
            ClickMemory();
            var card = readout.Card;
            var popup = readout.CardPopup;
            popup?.Child.UpdateLayout();
            double firstClick = sw.Elapsed.TotalMilliseconds;
            await Idle();
            bool shown = card != null && popup?.IsOpen == true && popup.Child.IsAncestorOf(card) && card.ActualWidth > 0;
            var texts = shown ? Descendants<TextBlock>(card).Select(t => t.Text).ToList() : new List<string>();
            Note(readout.Cursor == Cursors.Hand && shown && texts.Contains("Memory SpaceTide is using") && texts.Contains(readout.Value) && texts.Any(t => t.Contains("Task Manager")) && card.Graph.Drawn > 0,
                 $"a click makes and opens the card with the figure ({readout.Value}) and its graph in {firstClick:N2} ms " +
                 $"(the first tooltip of all took {firstTip:N2} ms to open, and {plainAgain:N2} ms the second time)");
            if (!shown)
            {
                File.WriteAllLines(Path.Combine(dir, "memory-card.txt"), lines.Concat(new[] { "MEMORY CARD FAILED" }));
                return;
            }
            PointAt(false);
            Note(popup.IsOpen, "the click-opened card stays open when the pointer leaves");
            Press(card);
            Note(popup.IsOpen, "clicking inside the card leaves it open");

            // up to date while open: a new reading each second, the graph drawn again
            int drawn = card.Graph.Drawn, count = readout.History.Count;
            await Task.Delay(2600);
            await Idle();
            texts = Descendants<TextBlock>(card).Select(t => t.Text).ToList();
            Note(card.Graph.Drawn >= drawn + 2 && readout.History.Count >= count + 2 && texts.Contains(readout.Value),
                 $"while open it follows each reading: drawn {card.Graph.Drawn - drawn} more times, {readout.History.Count - count} more readings, still showing {readout.Value}");

            // an update while open, as a reading makes it: the figures, then the graph drawn again
            var usage = MemoryReadout.ReadUsage();
            sw.Restart();
            for (int i = 0; i < 200; i++)
            {
                card.Show(usage);
                card.UpdateLayout();
            }
            double update = sw.Elapsed.TotalMilliseconds / 200;
            Note(card.Graph.Drawn >= drawn + 200, $"an update while open takes {update:N3} ms, its graph drawn again each time");

            // pictures: the window's top right corner with the card where it opens, dark and light
            bool wasLight = Theme.IsLight;
            foreach (bool light in new[] { false, true })
            {
                Theme.Apply(light ? ThemeMode.Light : ThemeMode.Dark);
                Recolor();
                await Task.Delay(300);
                card.Show(MemoryReadout.ReadUsage());
                await Idle();
                SaveCardPicture(readout, Path.Combine(dir, "memory-card-" + (light ? "light" : "dark") + ".png"));
            }
            Theme.Apply(wasLight ? ThemeMode.Light : ThemeMode.Dark);
            Recolor();

            // closed, it does nothing more: the figure goes on, the card is not drawn
            bool passesThrough = Press(RootBorder);
            Note(!popup.IsOpen && passesThrough, "clicking elsewhere closes the card and lets the click reach its target");
            await Idle();
            drawn = card.Graph.Drawn;
            count = readout.History.Count;
            await Task.Delay(2200);
            await Idle();
            Note(!popup.IsOpen && card.Graph.Drawn == drawn && readout.History.Count >= count + 1,
                 $"closed, the card is left alone ({card.Graph.Drawn - drawn} draws) while the figure goes on ({readout.History.Count - count} readings)");

            int hoverDelay = ToolTipService.GetInitialShowDelay(readout) + 200;
            PointAt(true);
            PointAt(false);
            await Task.Delay(hoverDelay);
            await Idle();
            Note(!popup.IsOpen, "leaving before the hover delay cancels opening");

            PointAt(true);
            await Task.Delay(hoverDelay);
            await Idle();
            Note(ReferenceEquals(readout.Card, card) && popup.IsOpen, "hovering opens the same card automatically");
            PointAt(false);
            Note(!popup.IsOpen, "the hover-opened card closes when the pointer leaves");
            await Idle();

            sw.Restart();
            ClickMemory();
            double clicked = sw.Elapsed.TotalMilliseconds;
            Note(popup.IsOpen && ReferenceEquals(readout.Card, card), $"a click reopens the same card in {clicked:N2} ms");
            Press(RootBorder);
            await Idle();

            PointAt(true);
            await Task.Delay(hoverDelay);
            await Idle();
            bool wasHovering = popup.IsOpen;
            Press(readout);
            ClickMemory();
            PointAt(false);
            Note(wasHovering && popup.IsOpen, "clicking Memory while the card is open from hover keeps it open");
            // HTNOWHERE lets the window receive a non-client click without starting a caption drag.
            SendMessage(new WindowInteropHelper(this).Handle, 0x00A1 /* WM_NCLBUTTONDOWN */, IntPtr.Zero, IntPtr.Zero);
            Note(!popup.IsOpen, "a click in the non-client area of the window also closes the card");
            await Idle();

            // the graph across a time nothing was read: a minute, two minutes minimized, two minutes
            var gapped = new MemoryHistory();
            long second = Stopwatch.Frequency, now = Stopwatch.GetTimestamp();
            for (int i = 0; i < 60; i++) gapped.Add(now - 299 * second + i * second, (80 + i / 3) * mb);
            for (int i = 0; i < 120; i++) gapped.Add(now - 119 * second + i * second, (110 + i % 20) * mb);
            var graph = new MemoryGraph(gapped);
            graph.Measure(new Size(300, 92));
            graph.Arrange(new Rect(0, 0, 300, 92));
            var picture = new DrawingVisual();
            using (var dc = picture.RenderOpen())
            {
                dc.DrawRectangle(Theme.Elevated, null, new Rect(0, 0, 316, 108));
                dc.DrawRectangle(new VisualBrush(graph), null, new Rect(8, 8, 300, 92));
            }
            SavePicture(picture, 316, 108, 1, 1, Path.Combine(dir, "memory-graph-gap.png"));
            Note(graph.Stretches == 2 && graph.Top > 129 * mb && graph.Top <= 2 * 129 * mb,
                 $"the graph stops where nothing was read and starts again: {graph.Stretches} stretches; its scale ends at {Format.Bytes(graph.Top)} for a highest of 129 MB");

            lines.Insert(0, $"a reading while the card is closed: {reading:N2} microseconds (the call into Windows, the history, the text); " +
                            $"making the figure: {making:N1} microseconds");
            File.WriteAllLines(Path.Combine(dir, "memory-card.txt"), lines.Concat(new[] { passed ? "MEMORY CARD PASSED" : "MEMORY CARD FAILED" }));
        }

        /// <summary>The window's top right corner with the memory card drawn where it opens, right-aligned under the figure.</summary>
        void SaveCardPicture(MemoryReadout readout, string file)
        {
            var root = RootBorder;
            var frame = (FrameworkElement)readout.CardPopup.Child;
            var dpi = VisualTreeHelper.GetDpi(root);
            var at = readout.TransformToAncestor(root).Transform(new Point(readout.ActualWidth - frame.ActualWidth, readout.ActualHeight + 8));
            double w = Math.Min(root.ActualWidth, frame.ActualWidth + 260), h = Math.Min(root.ActualHeight, at.Y + frame.ActualHeight + 24);
            double left = root.ActualWidth - w;
            var picture = new DrawingVisual();
            using (var dc = picture.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(root)
                {
                    Viewbox = new Rect(left, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top
                }, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(frame) { Stretch = Stretch.None }, null, new Rect(at.X - left, at.Y, frame.ActualWidth, frame.ActualHeight));
            }
            SavePicture(picture, w, h, dpi.DpiScaleX, dpi.DpiScaleY, file);
        }

        static void SavePicture(Visual picture, double w, double h, double scaleX, double scaleY, string file)
        {
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * scaleX), (int)Math.Ceiling(h * scaleY), 96 * scaleX, 96 * scaleY, PixelFormats.Pbgra32);
            rtb.Render(picture);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(file)) enc.Save(fs);
        }
    }
}
#endif
