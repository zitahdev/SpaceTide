using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Spacetide.UI.Controls
{
    // Keep the start button under the pointer and focused while its job is running or queued.
    // Its ordinary click handler already guards against starting the same job twice.
    internal sealed class RunningButton : IDisposable
    {
        readonly Button _button;
        readonly object _content, _tip;
        readonly double _width;
        readonly Action _stop;
        readonly CancellationTokenRegistration _registration;
        bool _disposed;

        internal RunningButton(Button button, CancellationTokenSource source, string label, Action stop = null)
        {
            _button = button;
            _content = button.Content;
            _tip = button.ToolTip;
            _width = button.Width;
            _stop = stop ?? source.Cancel;
            if (button.ActualWidth > 0) button.Width = button.ActualWidth;
            button.Content = button.ToolTip = label;
            button.IsEnabled = true;
            button.Click += Click;
            _registration = source.Token.Register(() =>
            {
                if (button.Dispatcher.CheckAccess()) Stopping();
                else button.Dispatcher.BeginInvoke(new Action(Stopping));
            });
        }

        void Click(object sender, RoutedEventArgs e) => _stop();

        void Stopping()
        {
            if (_disposed) return;
            _button.IsEnabled = false;
            _button.Content = Words.Get("Stopping…");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _registration.Dispose();
            _button.Click -= Click;
            _button.Content = _content;
            _button.ToolTip = _tip;
            _button.Width = _width;
            // The pane owns eligibility when the job finishes (the location can have changed).
        }
    }
}
