using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// "MEMORY 84.3 MB" in the title bar: what SpaceTide itself uses, counted the way Task Manager's Memory column counts
    /// it (the private working set - the program's own memory in RAM, not the Windows files every program shares).  It
    /// is read once a second, Task Manager's own pace, and only while it can be seen: not while the window is minimized,
    /// in the notification area or on the whole screen, nor when Settings turns it off (Appearance, Memory use).
    /// Hovering or clicking opens <see cref="MemoryCard"/>: what the figure is, the last five minutes as a graph, and the
    /// other figures of the same reading.  The card is made the first time it opens; until then a reading is the call to
    /// Windows, its text when that changed, and two numbers written into <see cref="MemoryHistory"/>.
    /// </summary>
    /// <remarks>Calls into Windows go without .NET Framework's permission check (see <see cref="Native"/>).</remarks>
    [System.Security.SuppressUnmanagedCodeSecurity]
    public sealed class MemoryReadout : StackPanel
    {
        readonly DispatcherTimer _timer;
        readonly TextBlock _value;
        readonly MemoryHistory _history = new MemoryHistory();
        Window _window;
        string _shown;
        MemoryCard _card;
        Popup _popup;
        DispatcherTimer _hover;
        bool _pinned;

        public MemoryReadout()
        {
            Background = Brushes.Transparent;   // the space between the two lines takes the mouse too
            Cursor = Cursors.Hand;
            var caption = new TextBlock { Text = Words.Get("Memory").ToUpperInvariant(), FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Right };
            caption.SetResourceReference(StyleProperty, "Label");
            _value = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 0) };
            _value.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            Children.Add(caption);
            Children.Add(_value);

            // below input and drawing, so a reading never holds up either
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Show(false);
            IsVisibleChanged += (s, e) => Watch();

            MouseEnter += (s, e) =>
            {
                if (!_timer.IsEnabled || _pinned) return;
                if (_hover == null)
                {
                    _hover = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(ToolTipService.GetInitialShowDelay(this)) };
                    _hover.Tick += (sender, args) => OpenCard();
                }
                _hover.Start();
            };
            MouseLeave += (s, e) =>
            {
                if (!_pinned) CloseCard();
            };
            MouseLeftButtonUp += (s, e) =>
            {
                if (!_timer.IsEnabled || _pinned) return;
                _pinned = true;
                _window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(DismissOnClick), true);
                (PresentationSource.FromVisual(_window) as HwndSource)?.AddHook(DismissOnCaptionClick);
                OpenCard();
                e.Handled = true;
            };
        }

        void OpenCard()
        {
            _hover?.Stop();
            if (_popup?.IsOpen == true) return;
            if (_popup == null)
            {
                _card = new MemoryCard(_history);
                var frame = new Border { Child = _card };
                frame.SetResourceReference(StyleProperty, "ToolTipFrame");
                _popup = new Popup
                {
                    Child = frame, PlacementTarget = this, Placement = PlacementMode.Custom,
                    CustomPopupPlacementCallback = UnderRightEdge, AllowsTransparency = true
                };
                _popup.SetResourceReference(Popup.PopupAnimationProperty, SystemParameters.ToolTipPopupAnimationKey);
            }
            Show(true);   // use a fresh reading for the card's first frame
            _popup.IsOpen = true;
        }

        void CloseCard()
        {
            _hover?.Stop();
            if (_pinned)
            {
                _pinned = false;
                _window.RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(DismissOnClick));
                (PresentationSource.FromVisual(_window) as HwndSource)?.RemoveHook(DismissOnCaptionClick);
            }
            if (_popup != null) _popup.IsOpen = false;
        }

        // Leave capture with the window so the same click can dismiss the card and press another control.
        void DismissOnClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is Visual source &&
                (source == this || IsAncestorOf(source) || source == _popup.Child || _popup.Child.IsAncestorOf(source))) return;
            CloseCard();
        }

        IntPtr DismissOnCaptionClick(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int left = 0xA1, right = 0xA4, middle = 0xA7, extra = 0xAB; // WM_NC*BUTTONDOWN
            if (message == left || message == right || message == middle || message == extra) CloseCard();
            return IntPtr.Zero;
        }

        /// <summary>The value as it shows, "84.3 MB"; empty before the first reading.</summary>
        public string Value => _value.Text;

        /// <summary>The card, made the first time it opens.</summary>
        internal MemoryCard Card => _card;

        internal Popup CardPopup => _popup;

        internal MemoryHistory History => _history;

        // to a screen reader one text, "Memory 84.3 MB", as it was before the two lines; made only when one asks
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        sealed class Peer : FrameworkElementAutomationPeer
        {
            public Peer(MemoryReadout owner) : base(owner) { }
            protected override string GetNameCore() => "Memory " + ((MemoryReadout)Owner).Value;
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
            protected override string GetClassNameCore() => nameof(MemoryReadout);
            protected override List<AutomationPeer> GetChildrenCore() => null;
        }

        // right-aligned under the figure, a little below it
        static CustomPopupPlacement[] UnderRightEdge(Size popup, Size target, Point offset) =>
            new[] { new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height + 8), PopupPrimaryAxis.Horizontal) };

        void Watch()
        {
            if (_window == null && (_window = Window.GetWindow(this)) != null)
            {
                _window.StateChanged += (s, e) => Watch();
                _window.Deactivated += (s, e) => CloseCard();
            }
            bool on = IsVisible && _window?.WindowState != WindowState.Minimized;
            if (on == _timer.IsEnabled) return;
            _timer.IsEnabled = on;
            if (!on) CloseCard();
            // the first figure once the window is drawn, not in the way of its opening
            if (on) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Show(false)));
        }

        void Show(bool opening)
        {
            if (!_timer.IsEnabled) return;
            var usage = ReadUsage();
            if (usage.Own <= 0) return;
            _history.Add(Stopwatch.GetTimestamp(), usage.Own);
            string text = Format.Bytes(usage.Own);
            if (text != _shown)
            {
                _shown = text;
                _value.Text = text;
            }
            if (opening || _popup?.IsOpen == true) _card.Show(usage);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Counters   // PROCESS_MEMORY_COUNTERS_EX2
        {
            public int Size, PageFaults;
            public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool,
                Pagefile, PeakPagefile, Private, PrivateWorkingSet;
            public ulong SharedCommit;
        }

        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
        static extern bool GetProcessMemoryInfo(IntPtr process, ref Counters counters, int size);

        /// <summary>The sizes to ask Windows for: with the private working set, and the one older Windows knows.</summary>
        internal static readonly int WithPrivateWorkingSet = Marshal.SizeOf(typeof(Counters)),
            WithoutPrivateWorkingSet = (int)Marshal.OffsetOf(typeof(Counters), nameof(Counters.PrivateWorkingSet));
        static bool _noPrivateWorkingSet;

        /// <summary>One reading, every figure of it from the same call into Windows.</summary>
        internal struct Usage
        {
            /// <summary>The figure in the title bar: the private working set, or the private bytes where Windows does
            /// not count that (<see cref="PrivateWorkingSet"/> false).</summary>
            public long Own;
            /// <summary>All of SpaceTide's memory in RAM, the Windows files it shares with other programs included.</summary>
            public long WorkingSet;
            /// <summary>The memory Windows has set aside for it: private bytes, Task Manager's Commit size.</summary>
            public long SetAside;
            public bool PrivateWorkingSet;
        }

        /// <summary>
        /// The memory this program uses, in bytes: its private working set (<paramref name="privateWorkingSet"/>), or
        /// where Windows does not count that for a program - before Windows 10 22H2 with its September 2023 update - the
        /// memory set aside for it (private bytes, Task Manager's Commit size).  0 if Windows gives neither.
        /// </summary>
        public static long Read(out bool privateWorkingSet)
        {
            var usage = ReadUsage();
            privateWorkingSet = usage.PrivateWorkingSet;
            return usage.Own;
        }

        /// <summary>Every figure of one reading (see <see cref="Read(out bool)"/>); all 0 if Windows gives none.</summary>
        internal static Usage ReadUsage()
        {
            var c = new Counters();
            if (!_noPrivateWorkingSet)
            {
                if (GetProcessMemoryInfo(new IntPtr(-1), ref c, WithPrivateWorkingSet) && c.PrivateWorkingSet != UIntPtr.Zero)   // -1: this process
                    return new Usage
                    {
                        Own = (long)c.PrivateWorkingSet.ToUInt64(), WorkingSet = (long)c.WorkingSet.ToUInt64(),
                        SetAside = (long)c.Private.ToUInt64(), PrivateWorkingSet = true
                    };
                _noPrivateWorkingSet = true;
                c = new Counters();
            }
            if (!GetProcessMemoryInfo(new IntPtr(-1), ref c, WithoutPrivateWorkingSet)) return default;
            return new Usage { Own = (long)c.Private.ToUInt64(), WorkingSet = (long)c.WorkingSet.ToUInt64(), SetAside = (long)c.Private.ToUInt64() };
        }

        /// <summary>The private working set if <paramref name="size"/> asks for it, else the private bytes; 0 if Windows
        /// does not give it.</summary>
        internal static long Read(int size)
        {
            var c = new Counters();
            if (!GetProcessMemoryInfo(new IntPtr(-1), ref c, size)) return 0;
            return (long)(size >= WithPrivateWorkingSet ? c.PrivateWorkingSet : c.Private).ToUInt64();
        }
    }

    /// <summary>
    /// The last five minutes of the title bar's figure, oldest first, for the graph on <see cref="MemoryCard"/>: two
    /// arrays written in turn, so keeping it costs a reading nothing but the two numbers.  A reading less than half a
    /// second after the one before (the card opening just after a tick) takes that one's place rather than crowd out
    /// an older one.
    /// </summary>
    internal sealed class MemoryHistory
    {
        /// <summary>How many readings it keeps: five minutes at one a second.</summary>
        public const int Length = 300;
        /// <summary>The time the graph shows, in <see cref="Stopwatch"/> ticks.</summary>
        public static readonly long Span = 300 * Stopwatch.Frequency;
        readonly long[] _at = new long[Length], _bytes = new long[Length];
        int _next, _count;

        public int Count => _count;

        /// <summary>A reading taken at <paramref name="at"/> (<see cref="Stopwatch.GetTimestamp"/>).</summary>
        public void Add(long at, long bytes)
        {
            if (_count > 0 && at - _at[Slot(_count - 1)] < Stopwatch.Frequency / 2)
            {
                int last = Slot(_count - 1);
                _at[last] = at;
                _bytes[last] = bytes;
                return;
            }
            _at[_next] = at;
            _bytes[_next] = bytes;
            _next = (_next + 1) % Length;
            if (_count < Length) _count++;
        }

        int Slot(int i) => (_next - _count + i + Length) % Length;

        /// <summary>When reading <paramref name="i"/> was taken: 0 is the oldest kept, <see cref="Count"/> - 1 the newest.</summary>
        public long At(int i) => _at[Slot(i)];

        public long Bytes(int i) => _bytes[Slot(i)];

        /// <summary>The highest reading taken at <paramref name="since"/> or later; 0 if there is none.</summary>
        public long Highest(long since)
        {
            long most = 0;
            for (int i = _count - 1; i >= 0 && At(i) >= since; i--) most = Math.Max(most, Bytes(i));
            return most;
        }
    }
}
