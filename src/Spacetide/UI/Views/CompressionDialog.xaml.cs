using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Mode = Spacetide.Core.FileCompression.Mode;

namespace Spacetide.UI.Views
{
    internal partial class CompressionDialog : UserControl
    {
        readonly Window _window;
        readonly FileTree _tree;
        readonly IList<int> _nodes;
        readonly MainWindow _main;
        readonly Func<bool> _sameScan;
        CancellationTokenSource _stop;
        FileCompression.Plan _plan;
        Mode _mode;
        bool _busy, _changed;

        internal static void Show(MainWindow main, FileTree tree, IList<int> nodes, Mode mode)
        {
            var dialog = new CompressionDialog(main, tree, nodes, mode);
            Dialogs.ShowModal(dialog._window);
            if (dialog._changed && !main.IsClosed) main.RefreshAfterFileChanges();
        }

        internal CompressionDialog(MainWindow main, FileTree tree, IList<int> nodes, Mode mode)
        {
            InitializeComponent();
            _tree = tree;
            _main = main;
            _sameScan = FileStorageMenu.ScanGuard(tree);
            _nodes = nodes;
            bool sparse = mode == Mode.Sparse;
            _window = Dialogs.NewWindow(main, sparse ? Words.Get("Sparsify files") : Words.Get("File compression"));
            Heading.Content = Dialogs.Header(_window.Title, CloseOrStop);
            double scale = MainWindow.UiScale;
            Width = Math.Min(536, Math.Max(310, Math.Min(main.ActualWidth, SystemParameters.WorkArea.Width) / scale - 88));
            MaxHeight = Math.Max(240, Math.Min(main.ActualHeight, SystemParameters.WorkArea.Height) / scale - 96);
            _window.Content = Dialogs.Shadowed(new Border { Style = V.StyleOf("Card"), Child = this,
                Padding = new Thickness(20), Margin = new Thickness(16), LayoutTransform = new ScaleTransform(scale, scale) });
            _window.KeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseOrStop(); } };
            _window.Closing += (s, e) => { if (_busy) { e.Cancel = true; CloseOrStop(); } };
            _window.Closed += (s, e) => _stop?.Cancel();

            bool folders = nodes.Any(tree.IsDir);
            Target.Text = nodes.Count == 1 ? tree.GetPath(nodes[0]) : $"{nodes.Count:N0} items selected";
            Target.ToolTip = string.Join(Environment.NewLine, nodes.Take(8).Select(tree.GetPath)) + (nodes.Count > 8 ? "\n…" : "");
            Scope.Text = folders ? Words.Get("Only files listed in this scan are included. Folder settings stay the same.") :
                Words.Get("Files stay in place and keep their names and contents.");
            Nested.Visibility = folders ? Visibility.Visible : Visibility.Collapsed;
            Nested.Click += (s, e) => _ = Review();
            if (sparse)
            {
                Symbol.Data = Visuals.Icon("IcDrive");
                Methods.Visibility = Visibility.Collapsed;
                Choose(mode);
            }
            else foreach (var choice in FileStorageMenu.Choices)
            {
                var line = new DockPanel();
                var badge = new Border { Style = V.StyleOf("Badge"), Margin = V.Space(left: 8),
                    Child = V.Text(choice.Method, "Caption", 12, V.Res("Accent"), FontWeights.SemiBold) };
                DockPanel.SetDock(badge, Dock.Right);
                line.Children.Add(badge);
                var text = new StackPanel();
                text.Children.Add(V.Text(choice.Title, "H3"));
                text.Children.Add(V.Text(choice.Use, "Sub"));
                line.Children.Add(text);
                var radio = new RadioButton { Content = line, Style = (Style)FindResource("Method") };
                AutomationProperties.SetName(radio, choice.Title + " " + choice.Method);
                AutomationProperties.SetHelpText(radio, choice.Use);
                radio.Checked += (s, e) => Choose(choice.Mode);
                Methods.Children.Add(radio);
                radio.IsChecked = choice.Mode == mode;
            }
            Loaded += async (s, e) => await Review();
        }

        void Choose(Mode mode)
        {
            _mode = mode;
            Apply.Content = mode == Mode.Remove ? Words.Get("Decompress") : mode == Mode.Sparse ? Words.Get("Sparsify") : Words.Get("Compress");
            Explanation.Text = mode switch
            {
                Mode.Sparse => Words.Get("SpaceTide reads each file and frees whole 64 KB blocks containing only zeros. The file keeps its full length. This helps with partially filled disk images and other files with large empty regions."),
                Mode.Remove => Words.Get("Windows will expand compressed files in place. Allow enough free space for their full size."),
                Mode.Ntfs => Words.Get("Windows compresses these files in place. Open and edit them as usual. Photos, video and archives often save little space."),
                _ => Words.Get("Windows expands a file when you edit it. Use this for files that rarely change. Choose Everyday files for documents you edit often.")
            };
            Limits.Text = "Local NTFS only. Close open files first. Protected, linked, encrypted and online-only files are skipped." +
                (mode == Mode.Remove ? "" : " Already compressed or sparse files are left alone.");
        }

        internal async Task Review()
        {
            _stop?.Cancel();
            using var stop = _stop = new CancellationTokenSource();
            Apply.IsEnabled = false;
            Count.Text = Words.Get("Counting files in the scan…");
            bool nested = Nested.IsChecked == true;
            try
            {
                var plan = await Task.Run(() => FileCompression.Review(_tree, _nodes, nested, stop.Token));
                if (stop.IsCancellationRequested) return;
                _plan = plan;
                Count.Text = plan.Files.Count == 0 ? Words.Get("No eligible files in this selection") :
                    Format.Count(plan.Files.Count) + (plan.Files.Count == 1 ? " file" : " files") + " (" + Format.Bytes(plan.Bytes) + ")";
                if (plan.Skipped > 0) Count.Text += $"\n{plan.Skipped:N0} skipped";
                Apply.IsEnabled = plan.Files.Count > 0;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!stop.IsCancellationRequested) Count.Text = ex.Message; }
            finally { if (_stop == stop) _stop = null; }
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => CloseOrStop();

        void CloseOrStop()
        {
            if (!_busy) { _window.Close(); return; }
            _stop.Cancel();
            Cancel.IsEnabled = false;
            Cancel.Content = Words.Get("Stopping…");
            Notes.Text = Words.Get("Waiting for Windows to finish the current operation. Completed changes will remain.");
        }

        async void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !Apply.IsEnabled || _plan == null) return;
            if (!_sameScan() || _plan.Version != _tree.Version)
            {
                Apply.IsEnabled = false;
                Count.Text = Words.Get("The scan changed. Select the items again.");
                return;
            }
            _busy = true;
            using var stop = _stop = new CancellationTokenSource();
            var result = new FileCompression.Result();
            Apply.Visibility = Options.Visibility = Visibility.Collapsed;
            Cancel.Content = Words.Get("Stop");
            Running.Visibility = Visibility.Visible;
            Progress.Maximum = _plan.Files.Count;
            bool singleRead = _mode == Mode.Sparse && _plan.Files.Count == 1;
            if (singleRead) Progress.Maximum = _plan.Bytes;
            Progress.IsIndeterminate = !singleRead && _plan.Files.Count == 1;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (s, a) =>
            {
                Current.Text = result.Current;
                if (singleRead)
                {
                    long read = Interlocked.Read(ref result.CheckedBytes);
                    Progress.Value = read;
                    Count.Text = $"{Format.Bytes(read)} of {Format.Bytes(_plan.Bytes)} checked";
                    return;
                }
                Progress.Value = result.Done;
                Count.Text = $"{result.Done:N0} of {_plan.Files.Count:N0} files";
            };
            try
            {
                using var turn = _main.ScheduleWork(_main.CurrentPage, _window.Title, stop.Token, resource: MainWindow.WorkResource.FileChanges);
                if (turn.Waiting) Status.Text = Words.Get("Waiting in the queue…");
                if (!await turn.Ready || stop.IsCancellationRequested) result.Stopped = true;
                else if (!_sameScan())
                {
                    result.Stopped = true;
                    result.Notes.Add("The scan changed. Select the items again.");
                }
                else
                {
                    Status.Text = _mode == Mode.Sparse ? Words.Get("Checking for blocks of zeros…") : _mode == Mode.Remove ? Words.Get("Decompressing…") : Words.Get("Compressing…");
                    timer.Start();
                    await Task.Run(() => FileCompression.Run(_plan, _mode, result, stop.Token));
                }
            }
            catch (Exception ex) { result.Failed++; result.Stopped = true; result.Notes.Insert(0, ex.Message); }
            finally
            {
                timer.Stop();
                _changed = result.Touched;
                _busy = false;
                _stop = null;
            }
            Status.Text = result.Stopped ? Words.Get("Stopped") : result.Failed > 0 ? Words.Get("Finished with errors") : Words.Get("Finished");
            if (result.Released != 0) Status.Text += result.Released > 0
                ? "   " + Format.Bytes(result.Released) + " freed" : "   " + Format.Bytes(-result.Released) + " added";
            Progress.Visibility = Visibility.Collapsed;
            Current.Text = $"{result.Changed:N0} changed, {result.Skipped + _plan.Skipped:N0} skipped, {result.Failed:N0} failed";
            Notes.Text = string.Join(Environment.NewLine, result.Notes);
            Count.Text = _changed ? Words.Get("Close to refresh the scan.") : Words.Get("No files changed.");
            Cancel.IsEnabled = true;
            Cancel.Content = Words.Get("Close");
            Cancel.Focus();
        }
    }
}
