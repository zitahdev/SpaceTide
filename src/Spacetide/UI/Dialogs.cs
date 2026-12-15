using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Spacetide.UI
{
    /// <summary>Theme-matching message boxes.</summary>
    public static class Dialogs
    {
        /// <summary>
        /// A dialog card with its shadow, for a window of its own.  The shadow is drawn by a plain border behind the
        /// card, never by the card: WPF draws everything under an effect into a bitmap first, and the text in it came
        /// out blurred.  The card's margin (room for the shadow) and interface size move to the pair.
        /// </summary>
        internal static FrameworkElement Shadowed(Border card)
        {
            var shadow = new Border
            {
                IsHitTestVisible = false,
                Background = card.Background,
                CornerRadius = card.CornerRadius,
                Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black },
            };
            // a see-through window draws text in grey shades only, unless what is under the text is known to be opaque
            // (the card is): then Windows' sharper ClearType text comes back
            RenderOptions.SetClearTypeHint(card, ClearTypeHint.Enabled);
            var pair = new Grid { Margin = card.Margin, LayoutTransform = card.LayoutTransform };
            card.Margin = new Thickness(0);
            card.LayoutTransform = null;
            pair.Children.Add(shadow);
            pair.Children.Add(card);
            return pair;
        }

        /// <summary>A borderless window for a dialog card, with the main window's text settings: text on whole pixels,
        /// drawn the way Windows draws it (a window of its own does not inherit them).</summary>
        internal static Window NewWindow(Window owner, string title)
        {
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
                Title = title,
                UseLayoutRounding = true,
                WindowStartupLocation = owner != null && owner.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            if (owner != null && owner.IsVisible) w.Owner = owner;
            return w;
        }

        internal static bool? ShowModal(Window window)
        {
            if (window.Owner is Window owner && window.Content is FrameworkElement card)
            {
                window.Content = null;
                window.Content = new ModalBackdrop(window, owner, card);
            }
            return window.ShowDialog();
        }

        // The backdrop and card share the modal window so the click never goes to its disabled owner.
        sealed class ModalBackdrop : Grid
        {
            readonly Border _card;
            readonly TranslateTransform _offset = new TranslateTransform();
            Point _dragStart;
            Vector _startOffset;

            internal ModalBackdrop(Window window, Window owner, FrameworkElement card)
            {
                var fill = new FrameworkElementFactory(typeof(Border));
                fill.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
                var shade = new Button
                {
                    Name = "DialogBackdrop", Background = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Focusable = false, IsTabStop = false,
                    Template = new ControlTemplate(typeof(Button)) { VisualTree = fill },
                };
                AutomationProperties.SetName(shade, Words.Get("Dismiss dialog"));
                shade.SetBinding(WidthProperty, new Binding(nameof(ActualWidth)) { Source = owner });
                shade.SetBinding(HeightProperty, new Binding(nameof(ActualHeight)) { Source = owner });
                shade.Click += (s, e) => window.Close();
                Children.Add(shade);
                _card = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Child = card, RenderTransform = _offset,
                };
                Children.Add(_card);

                var origin = owner.PointToScreen(new Point());
                var dpi = VisualTreeHelper.GetDpi(owner);
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = origin.X / dpi.DpiScaleX;
                window.Top = origin.Y / dpi.DpiScaleY;

                // Use screen pixels after layout so the shade stays over the owner even on another monitor or
                // when the card is wider than the owner. WPF's CenterOwner can move it to the work-area edge.
                void AlignWithOwner()
                {
                    if (!IsLoaded || !owner.IsVisible) return;
                    var difference = owner.PointToScreen(new Point()) - shade.PointToScreen(new Point());
                    if (Math.Abs(difference.X) < 0.5 && Math.Abs(difference.Y) < 0.5) return;
                    var position = window.PointToScreen(new Point()) + difference;
                    const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
                    SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, (int)Math.Round(position.X),
                        (int)Math.Round(position.Y), 0, 0, noSize | noZOrder | noActivate);
                }
                void OwnerMoved(object sender, EventArgs e) => AlignWithOwner();
                Loaded += (s, e) => AlignWithOwner();
                SizeChanged += (s, e) => AlignWithOwner();
                shade.SizeChanged += (s, e) => AlignWithOwner();
                owner.LocationChanged += OwnerMoved;
                window.Closed += (s, e) => owner.LocationChanged -= OwnerMoved;
            }

            [DllImport("user32.dll")]
            static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

            internal bool BeginDrag(MouseButtonEventArgs e)
            {
                _dragStart = e.GetPosition(this);
                _startOffset = new Vector(_offset.X, _offset.Y);
                return CaptureMouse();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!IsMouseCaptured) return;
                Vector offset = _startOffset + (e.GetPosition(this) - _dragStart);
                static double Within(double offset, double space)
                {
                    double limit = Math.Max(0, space / 2);
                    return Math.Max(-limit, Math.Min(limit, offset));
                }
                _offset.X = Within(offset.X, ActualWidth - _card.ActualWidth);
                _offset.Y = Within(offset.Y, ActualHeight - _card.ActualHeight);
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                base.OnMouseLeftButtonUp(e);
                if (IsMouseCaptured) ReleaseMouseCapture();
            }
        }

        internal static void MoveCard(Window window, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (window?.Content is ModalBackdrop backdrop) e.Handled = backdrop.BeginDrag(e);
            else try { window?.DragMove(); } catch (InvalidOperationException) { }
        }

        /// <summary>
        /// A dialog's title with the x that closes it at the top right - the same on every dialog.  The buttons at the
        /// bottom are then only answers (Recycle / Cancel) or what the dialog does (Scan, Rename 12 files), never a
        /// second way to close.  The title row also moves the window when dragged.
        /// </summary>
        internal static FrameworkElement Header(string title, Action close, bool error = false)
        {
            var g = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = new TextBlock
            {
                Text = title,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "Text");
            g.Children.Add(t);
            var icon = new System.Windows.Shapes.Path { Data = Visuals.Icon("IcClose"), Width = 11, Height = 11, Stretch = Stretch.Uniform };
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Text2");
            var x = new Button
            {
                Content = icon,
                Width = 30,
                Height = 30,
                Padding = new Thickness(9),
                ToolTip = Words.Get("Close (Esc)"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, -10, 0),
                Focusable = false,
            };
            x.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            x.Click += (s, e) => close();
            Grid.SetColumn(x, 1);
            g.Children.Add(x);
            g.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is not System.Windows.Shapes.Path) MoveCard(Window.GetWindow(g), e);
            };
            return g;
        }

        public static bool Confirm(Window owner, string title, string message, string okText, bool danger = false, string cancelText = "Cancel", bool review = false, string[] paths = null, Func<int, string> pathAt = null)
            => Show(owner, title, message, okText, cancelText, danger, review: review, paths: paths, pathAt: pathAt) == true;

        public static void Info(Window owner, string title, string message, bool review = false) => Show(owner, title, message, "OK", null, false, review: review);

        internal static bool ConfirmTracking(Window owner, char letter, bool driveNeedsSetup, bool appNeedsSetup)
        {
            bool confirmed = false;
            ShowModal(TrackingWindow(owner, letter, driveNeedsSetup, appNeedsSetup, r => confirmed = r == true));
            return confirmed;
        }

        static Window TrackingWindow(Window owner, char letter, bool driveNeedsSetup, bool appNeedsSetup, Action<bool?> answer)
        {
            string title = driveNeedsSetup ? $"Faster rescans for {letter}:" : Words.Get("Enable faster rescans in SpaceTide?");
            string message = driveNeedsSetup
                ? "Let Windows track file changes on this drive. After one full scan, SpaceTide can check just the changes.\n\n" +
                  $"The record uses about {Core.Scanning.UsnJournal.TargetMiB} MB. It can use less on small drives or temporarily grow larger.\n\n" +
                  "In a five-drive test, a repeat check took 3 seconds instead of 30. Times vary by drive and by how much changed."
                : Words.Get("Windows already tracks file changes on this drive. Let SpaceTide use that record when you scan again? This applies to every drive that supports it.");
            if (driveNeedsSetup && appNeedsSetup) message += "\n\nThis also turns on faster rescans in SpaceTide for all supported drives.";
            if (driveNeedsSetup && !Core.Elevation.IsAdministrator) message += "\n\nWindows will ask for administrator approval.";
            return MessageWindow(owner, title, message, driveNeedsSetup ? $"Turn on for {letter}:" : "Enable faster rescans", "Cancel", false, false, answer);
        }

        /// <summary>Several choices; returns the chosen index, or -1 when closed / cancelled.  The last button is
        /// treated as "Cancel"; <paramref name="dangerIndex"/> gets the warning style.</summary>
        public static int Choose(Window owner, string title, string message, string[] buttons, int dangerIndex = -1, int primaryIndex = 0,
            Task dismissWhen = null)
        {
            owner = owner ?? Application.Current?.MainWindow;
            var w = NewWindow(owner, title);
            var card = new LayoutBorder(14)
            {
                Background = (Brush)Application.Current.FindResource("CardBg"),
                BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 20, 24, 20),
                Margin = new Thickness(18),
                MaxWidth = 600,
                LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale), // same interface size as the main window
            };
            var stack = new StackPanel();
            int result = -1;
            stack.Children.Add(Header(title, () => { result = -1; w.Close(); }));
            stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("Text2"), FontSize = 13, LineHeight = 19 });
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            for (int i = 0; i < buttons.Length; i++)
            {
                int index = i;
                var b = new Button { Content = buttons[i], MinWidth = 90, Margin = new Thickness(i == 0 ? 0 : 10, 0, 0, 0) };
                if (i == dangerIndex) b.Style = (Style)Application.Current.FindResource("Danger");
                else if (i == primaryIndex) b.Style = (Style)Application.Current.FindResource("Primary");
                if (i == buttons.Length - 1)
                {
                    b.IsCancel = true;
                    if (i == primaryIndex) { b.IsDefault = true; w.Loaded += (s, e) => b.Focus(); }
                }
                b.Click += (s, e) => { result = index == buttons.Length - 1 ? -1 : index; w.Close(); };
                row.Children.Add(b);
            }
            stack.Children.Add(row);
            card.Child = stack;
            w.Content = Shadowed(card);
            w.MouseLeftButtonDown += (s, e) => MoveCard(w, e);
            if (dismissWhen?.IsCompleted == true) return -1;
            if (dismissWhen != null)
            {
                var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                w.Closed += (s, e) => closed.TrySetResult(true);
                w.Loaded += async (s, e) =>
                {
                    await Task.WhenAny(dismissWhen, closed.Task);
                    if (w.IsVisible) w.Close();
                };
            }
            ShowModal(w);
            return dismissWhen?.IsCompleted == true ? -1 : result;
        }

        public static void Error(Window owner, string title, string message) => Show(owner, title, message, "OK", null, true, isError: true);

        static bool? Show(Window owner, string title, string message, string okText, string cancelText, bool danger, bool isError = false, bool review = false, string[] paths = null, Func<int, string> pathAt = null)
        {
            owner = owner ?? Application.Current?.MainWindow;
            bool? result = null;
            var w = MessageWindow(owner, title, message, okText, cancelText, danger, isError, r => result = r, review, paths, pathAt);
            ShowModal(w);
            return result;
        }

        /// <summary>The message box, ready to show: <paramref name="answer"/> gets true (OK), false (Cancel, the x or Esc).</summary>
        static Window MessageWindow(Window owner, string title, string message, string okText, string cancelText, bool danger, bool isError, Action<bool?> answer, bool review = false, string[] paths = null, Func<int, string> pathAt = null)
        {
            var w = NewWindow(owner, title);
            var card = new LayoutBorder(14)
            {
                Background = (Brush)Application.Current.FindResource("CardBg"),
                BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 20, 24, 20),
                Margin = new Thickness(18),
                MaxWidth = 560,
                LayoutTransform = new ScaleTransform(MainWindow.UiScale, MainWindow.UiScale),
            };
            var stack = new StackPanel();
            stack.Children.Add(Header(title, () => { answer(false); w.Close(); }, isError));
            var body = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.FindResource("Text2"),
                FontSize = 13,
                LineHeight = 19,
            };
            stack.Children.Add(review ? new ScrollViewer
            {
                Content = body,
                MaxHeight = Math.Min(400, Math.Max(120, SystemParameters.WorkArea.Height / MainWindow.UiScale - 180)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            } : (FrameworkElement)body);
            if (paths != null)
            {
                var list = new ListBox { ItemsSource = paths, MaxHeight = Math.Min(200, SystemParameters.WorkArea.Height / MainWindow.UiScale / 4),
                    Margin = new Thickness(0, 10, 0, 0) };
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
                // An exclusion invalidates the batch being reviewed. Return to the updated list.
                Views.PathCopy.Attach<string>(list, path => pathAt == null ? path : pathAt(list.SelectedIndex),
                    ignored: () => { answer(false); w.Close(); });
                stack.Children.Add(list);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            if (cancelText != null)
            {
                var cancel = new Button { Content = Words.Get(cancelText), MinWidth = 90, Margin = new Thickness(0, 0, 10, 0), IsCancel = true, IsDefault = review };
                cancel.Click += (s, e) => { answer(false); w.Close(); };
                buttons.Children.Add(cancel);
                if (review) w.Loaded += (s, e) => cancel.Focus();
            }
            var ok = new Button
            {
                Content = okText,
                MinWidth = 90,
                IsDefault = !review || cancelText == null,
                Style = (Style)Application.Current.FindResource(danger && !isError ? "Danger" : "Primary"),
            };
            ok.Click += (s, e) => { answer(true); w.Close(); };
            buttons.Children.Add(ok);
            stack.Children.Add(buttons);
            card.Child = stack;
            w.Content = Shadowed(card);
            w.MouseLeftButtonDown += (s, e) => MoveCard(w, e);
            w.KeyDown += (s, e) => { if (e.Key == Key.Escape) { answer(false); w.Close(); } };
            return w;
        }

#if TESTS   // the developer copy only: screenshots use it
        /// <summary>Screenshots: the message boxes as they open - "confirm" (a red answer and Cancel; with
        /// "--dialog-target delete" the one for deleting for good on an SSD that erases what is deleted), "info",
        /// "error" - without a window.</summary>
        internal static FrameworkElement ForRender(string kind)
        {
            Window w;
            string[] args = Environment.GetCommandLineArgs();
            int target = Array.IndexOf(args, "--dialog-target");
            if (kind == "confirm" && target >= 0 && target + 1 < args.Length && args[target + 1] == "delete")
                w = MessageWindow(null, "Delete permanently?", "\"D:\\Videos\\2023\\VID_20231106_212632.mp4\" (4.05 GB) will be deleted permanently. This cannot be undone.\n\n" + Core.Recover.TrimStatus.ErasedSentence, "Delete permanently", "Cancel", true, false, r => { });
            else if (kind == "tracking")
                w = TrackingWindow(null, 'D', true, false, r => { });
            else if (kind == "error")
                w = MessageWindow(null, "Some items were not moved", "The process cannot access the file because it is being used by another process.\n\nRescan to refresh the sizes.", "OK", null, true, true, r => { });
            else if (kind == "info")
                w = MessageWindow(null, "Too many files at once", "That finds 61,204 files - more than 50,000 at a time. Add a few letters to narrow it down, or select the ones you want.", "OK", null, false, false, r => { });
            else
                w = MessageWindow(null, "Move to Recycle Bin?", "\"VID_20231106_212632.mp4\" (4.05 GB) will be moved to the Recycle Bin.\n\nThe space is freed when you empty the Recycle Bin.", "Move to Recycle Bin", "Cancel", true, false, r => { });
            var shell = (FrameworkElement)w.Content;
            w.Content = null;
            return shell;
        }
#endif
    }
}
