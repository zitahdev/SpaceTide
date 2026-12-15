using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.Core.Cleanup;
using FilePreview = Spacetide.Core.Cleanup.CleanupRunner.FilePreview;

namespace Spacetide.UI.Views
{
    internal static class CleanupPreviewDialog
    {
        sealed class FolderRow : INotifyPropertyChanged
        {
            internal readonly FilePreview.Entry Entry;
            bool _partial;
            internal FolderRow(FilePreview.Entry entry, bool partial) { Entry = entry; _partial = partial; }
            public string Name => _partial ? Entry.Name + " (partly selected)" : Entry.Name;
            public string Contents => Entry.Contents;
            public bool IsFolder => true;
            public event PropertyChangedEventHandler PropertyChanged;
            internal void ClearPartial()
            {
                if (!_partial) return;
                _partial = false;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        static FilePreview.Entry EntryOf(object row) => row is FolderRow folder ? folder.Entry : (FilePreview.Entry)row;

        sealed class SizeCell : Decorator
        {
            internal static readonly DependencyProperty FolderBytesProperty = DependencyProperty.RegisterAttached(
                "FolderBytes", typeof(long), typeof(SizeCell), new FrameworkPropertyMetadata(0L,
                    FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
            const double BarWidth = 70;

            public SizeCell()
            {
                var label = new TextBlock { Margin = new Thickness(BarWidth + 8, 0, 0, 0) };
                Child = label;
                ClipToBounds = true;
                ToolTip = Words.Get("Share of the eligible space in this folder");
                DataContextChanged += (s, e) =>
                {
                    label.Text = e.NewValue is FilePreview.Entry || e.NewValue is FolderRow ? EntryOf(e.NewValue).Size : "";
                    InvalidateVisual();
                };
            }

            protected override void OnRender(DrawingContext dc)
            {
                double top = (ActualHeight - 7) / 2;
                LayoutMetrics.DrawBox(dc, V.Res("Track"), new Rect(0, top, BarWidth, 7), 3.5);
                long total = (long)GetValue(FolderBytesProperty);
                if (total > 0 && DataContext is FilePreview.Entry entry && entry.Bytes > 0)
                {
                    double width = Math.Max(2, BarWidth * entry.Bytes / total);
                    LayoutMetrics.DrawBox(dc, ShareBars.Fill(0), new Rect(0, top, width, 7), 3.5);
                }
            }
        }

        internal static FilePreview.FolderSelection Show(Window owner, CleanupItem item)
        {
            using var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            // The disk can start answering while WPF builds and lays out the dialog.
            Task<(FilePreview, FilePreview.Entry[])> Read() => Task.Run(() =>
            {
                var snapshot = new FilePreview(item, token);
                return (snapshot, snapshot.Children(snapshot.Root));
            }, token);
            var firstRead = Read();
            var window = Dialogs.NewWindow(owner, Words.Get("Preview files by size"));
            var stack = new StackPanel();
            stack.Children.Add(Dialogs.Header(item.Title, window.Close));
            var hint = V.Text($"Use Ctrl+click or Shift+click to select folders. Open a folder to choose or exclude individual subfolders. " +
                $"Only files created and last changed at least {item.MinAge.TotalHours:0.##} hours ago qualify. The folders themselves are kept.", "Sub");
            hint.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(hint);
            var location = V.Text(item.Folders[0], weight: FontWeights.SemiBold);
            location.TextWrapping = TextWrapping.Wrap;
            location.Margin = V.Space(top: 12, bottom: 3);
            stack.Children.Add(location);
            var status = V.Text("", "Caption");
            stack.Children.Add(status);

            double scale = MainWindow.UiScale;
            double width = Math.Min(760, SystemParameters.WorkArea.Width / scale - 48);
            var view = new GridView();
            FilePreview.FolderSelection selection = null, confirmed = null;
            var nameColumn = new GridViewColumn { Header = Words.Get("File or folder"), Width = 284, DisplayMemberBinding = new Binding("Name") };
            var sizeColumn = new GridViewColumn { Header = Words.Get("Eligible size"), Width = 156, CellTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(SizeCell)) } };
            var contentsColumn = new GridViewColumn { Header = Words.Get("Contents"), Width = 110, DisplayMemberBinding = new Binding("Contents") };
            var browse = new FrameworkElementFactory(typeof(Button));
            browse.SetValue(ContentControl.ContentProperty, "Open");
            browse.SetValue(FrameworkElement.ToolTipProperty, "View this folder’s contents");
            var browseStyle = new Style(typeof(Button), V.StyleOf("LinkButton"));
            browseStyle.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
            browseStyle.Triggers.Add(new DataTrigger
            {
                Binding = new Binding("IsFolder"), Value = true,
                Setters = { new Setter(UIElement.VisibilityProperty, Visibility.Visible) }
            });
            var browseColumn = new GridViewColumn { Width = 56, CellTemplate = new DataTemplate { VisualTree = browse } };
            foreach (var column in new[] { nameColumn, sizeColumn, contentsColumn, browseColumn }) view.Columns.Add(column);
            var list = new FileSelectionList { View = view, Visibility = Visibility.Collapsed };
            var columns = new GridColumns(list, "cleanup-preview")
                .Add(nameColumn, "name", min: 120).Add(sizeColumn, "size").Add(contentsColumn, "contents").Add(browseColumn, "open", min: 56);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            var results = new Grid { Margin = V.Space(top: 8, bottom: 8),
                Height = Math.Min(340, Math.Max(100, SystemParameters.WorkArea.Height / scale - 410)) };
            results.Children.Add(list);
            var bar = Loading.BarFor(window);
            var waiting = new StackPanel { Width = 220, VerticalAlignment = VerticalAlignment.Center };
            waiting.SetBinding(UIElement.VisibilityProperty, new Binding("Visibility") { Source = bar });
            var reading = V.Text(Words.Get("Measuring eligible files…"), weight: FontWeights.SemiBold);
            reading.HorizontalAlignment = HorizontalAlignment.Center;
            reading.Margin = V.Space(bottom: 10);
            waiting.Children.Add(reading);
            waiting.Children.Add(bar);
            results.Children.Add(waiting);
            stack.Children.Add(results);
            var buttons = new WrapPanel();
            stack.Children.Add(buttons);
            FilePreview preview = null;
            var trail = new Stack<FilePreview.Entry>();
            var up = new Button { Content = Words.Get("Up one level") };
            var reveal = V.Button(Words.Get("Show in File Explorer"), (s, e) =>
            {
                if (list.SelectedItems.Count == 1) ShellOps.ShowInExplorer(EntryOf(list.SelectedItem).Path);
            });
            IEnumerable<string> Paths() => list.SelectedItems.Cast<object>().Select(row => EntryOf(row).Path);
            var copy = V.Button(Words.Get("Copy path"), (s, e) => Actions.CopyPath(PathCopy.Format(Paths(), PathCopy.Form.Full), window));
            foreach (var button in new[] { up, reveal, copy })
            {
                button.Margin = V.Space(right: 8);
                button.IsEnabled = false;
                buttons.Children.Add(button);
            }
            bool canClean = !item.NeedsAdmin || Elevation.IsAdministrator;
            var footer = new DockPanel { Margin = V.Space(top: 14) };
            var summary = V.Text(canClean ? Words.Get("No folders selected") : Words.Get("Restart SpaceTide as administrator to clean Windows Temp."), "Caption");
            summary.VerticalAlignment = VerticalAlignment.Center;
            string FileCount(int count) => count == 1 ? "1 file" : $"{count:N0} files";
            var review = V.Button(canClean ? Words.Get("Review selection…") : Words.Get("Restart as administrator…"), (s, e) =>
            {
                if (!canClean)
                {
                    window.Close();
                    (owner as MainWindow)?.RequestElevation();
                    return;
                }
                if (selection == null || selection.Files == 0) return;
                if (item.Blocked) { Dialogs.Info(window, "Close " + item.BlockingName + " first", item.Description); return; }
                string paths = string.Join("\n", selection.Rules.Select(r => (r.Include ? "Include    " : "Exclude    ") + r.Folder.Path));
                if (!Dialogs.Confirm(window, Words.Get("Clean the selected folders?"),
                    $"Permanently delete up to {FileCount(selection.Files)} from this preview ({Format.Bytes(selection.Bytes)})? " +
                    "These files bypass the Recycle Bin. Newer or locked files stay in place.\n\n" + paths,
                    Words.Get("Delete permanently"), danger: true, review: true)) return;
                confirmed = selection;
                window.Close();
            }, "Primary");
            review.IsEnabled = !canClean && owner is MainWindow;
            if (canClean) review.Visibility = Visibility.Hidden;
            DockPanel.SetDock(review, Dock.Right);
            footer.Children.Add(review);
            footer.Children.Add(summary);
            stack.Children.Add(footer);

            bool syncing = false;
            PathCopy.Attach<object>(list, row => EntryOf(row).Path, ignored: () =>
            {
                trail.Clear();
                firstRead = Read();
                _ = Display(null);
            });
            up.Click += async (s, e) =>
            {
                trail.Pop();
                await Display(trail.Peek());
            };
            async void EnterFolder(object row)
            {
                if (Loading.GetPending(window) != 0 || !(row is FolderRow folder)) return;
                trail.Push(folder.Entry);
                await Display(folder.Entry);
            }
            browse.SetValue(FrameworkElement.StyleProperty, browseStyle);
            browse.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) => EnterFolder(((Button)s).DataContext)));
            void UpdateSummary()
            {
                if (!canClean || selection == null) return;
                int count = selection.Files;
                summary.Text = count == 0 ? Words.Get("No folders selected") : $"{FileCount(count)} selected ({Format.Bytes(selection.Bytes)})";
                review.IsEnabled = count > 0;
                ListSelection.ShowActions(review, count > 0);
            }
            list.SelectionChanged += (s, e) =>
            {
                reveal.IsEnabled = list.SelectedItems.Count == 1;
                copy.IsEnabled = list.SelectedItems.Count > 0;
                copy.Content = list.SelectedItems.Count > 1 ? Words.Get("Copy paths") : Words.Get("Copy path");
                if (syncing || !canClean || selection == null) return;
                var added = e.AddedItems.OfType<FolderRow>();
                var removed = e.RemovedItems.OfType<FolderRow>();
                selection.SetSiblings(trail.Peek(), removed.Select(row => (row.Entry, false))
                    .Concat(added.Select(row => (row.Entry, true))));
                foreach (var row in added) row.ClearPartial();
                foreach (var row in removed) row.ClearPartial();
                UpdateSummary();
            };
            list.MouseDoubleClick += (s, e) =>
            {
                if (ListSelection.ItemAt(list, e) is ListViewItem row) EnterFolder(row.Content);
            };
            list.KeyDown += (s, e) => { if (e.Key == Key.Enter && list.SelectedItems.Count == 1) { EnterFolder(list.SelectedItem); e.Handled = true; } };
            window.KeyDown += (s, e) => { if (e.Key == Key.Escape) window.Close(); };
            window.Content = Dialogs.Shadowed(new Border
            {
                Style = V.StyleOf("Card"), Background = V.Res("CardBg"), Width = width, Padding = new Thickness(20),
                Margin = new Thickness(16), LayoutTransform = new ScaleTransform(scale, scale), Child = stack,
            });
            window.Closed += (s, e) => { columns.Detach(); cancel.Cancel(); };
            // A quick read can populate the first layout of the dialog.
            if (firstRead.IsCompleted) _ = Display(null);
            else window.Loaded += FirstFolder;
            async void FirstFolder(object sender, RoutedEventArgs e)
            {
                window.Loaded -= FirstFolder;
                await Display(null);
            }

            async Task Display(FilePreview.Entry? folder)
            {
                using var loading = Loading.Begin(window, Words.Get("Listing files"));
                up.IsEnabled = false;
                list.Visibility = Visibility.Collapsed;
                syncing = true;
                list.ItemsSource = null;
                if (folder.HasValue)
                {
                    location.Text = folder.Value.Path;
                    status.Text = "";
                    reading.Text = Words.Get("Loading folder contents…");
                }
                try
                {
                    FilePreview.Entry[] rows;
                    if (folder.HasValue)
                        rows = await Task.Run(() => preview.Children(folder.Value), token);
                    else
                    {
                        (preview, rows) = await firstRead;
                        firstRead = null;
                    }
                    if (token.IsCancellationRequested) return;
                    if (!folder.HasValue)
                    {
                        selection = new FilePreview.FolderSelection(preview);
                        trail.Push(preview.Root);
                    }
                    var current = trail.Peek();
                    location.Text = current.Path;
                    list.SetValue(SizeCell.FolderBytesProperty, current.Bytes);
                    var items = new object[rows.Length];
                    var selected = new List<FolderRow>();
                    var states = selection.ChildStates(current, out bool inherited);
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var entry = rows[i];
                        if (!entry.IsFolder) { items[i] = entry; continue; }
                        bool? state = canClean ? (states.TryGetValue(entry.Path, out var child) ? child : inherited) : false;
                        var row = new FolderRow(entry, state == null);
                        items[i] = row;
                        if (state != false) selected.Add(row);
                    }
                    list.ItemsSource = items;
                    list.ReplaceSelection(selected);
                    UpdateSummary();
                    if (folder.HasValue && rows.Length > 0) list.ScrollIntoView(list.Items[0]);
                    status.Text = rows.Length == 0 ? Words.Get("No eligible files found here.") : $"{Format.Bytes(current.Bytes)} in {current.Contents}";
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { status.Text = "Could not preview this folder. " + ex.Message; }
                finally
                {
                    syncing = false;
                    list.Visibility = Visibility.Visible;
                    up.IsEnabled = trail.Count > 1;
                }
            }
            Dialogs.ShowModal(window);
            return confirmed;
        }
    }
}
