using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    internal static class FileHistoryDialog
    {
        const string Title = "Action log";

        internal static Button Link(Window owner)
        {
            var link = V.Button(Title, (s, e) => Show(owner), "LinkButton");
            link.ToolTip = Words.Get("File changes made by SpaceTide on this PC");
            link.VerticalAlignment = VerticalAlignment.Center;
            link.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, SystemParameters.FocusVisualStyleKey);
            return link;
        }

        internal static void Show(Window owner) => Dialogs.ShowModal(Create(owner));

        internal static Window Create(Window owner)
        {
            var window = Dialogs.NewWindow(owner, Title);
            var panel = new DockPanel { Width = Math.Min(800, SystemParameters.WorkArea.Width - 100), Height = Math.Min(520, SystemParameters.WorkArea.Height - 100) };
            void Dock(UIElement child, Dock side)
            {
                DockPanel.SetDock(child, side);
                panel.Children.Add(child);
            }
            Dock(Dialogs.Header(Title, window.Close), System.Windows.Controls.Dock.Top);
            Dock(V.Text(Words.Get("File changes made by SpaceTide on this PC, newest first."), "Sub"), System.Windows.Controls.Dock.Top);
            var filters = new DockPanel { Margin = V.Space(top: 10, bottom: 8) };
            var removed = new ToggleSwitch { Content = Words.Get("Removed only"), VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 12) };
            DockPanel.SetDock(removed, System.Windows.Controls.Dock.Right);
            filters.Children.Add(removed);
            var find = new SearchBox { Tag = Words.Get("Filter by name or path") };
            filters.Children.Add(find);
            Dock(filters, System.Windows.Controls.Dock.Top);
            Dock(Loading.BarFor(window), System.Windows.Controls.Dock.Top);
            var footer = new DockPanel { Margin = V.Space(top: 8), Visibility = Visibility.Hidden };
            var pages = new ResultPager();
            DockPanel.SetDock(pages, System.Windows.Controls.Dock.Right);
            footer.Children.Add(pages);
            var status = V.Text("", "Caption");
            status.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(status);
            Dock(footer, System.Windows.Controls.Dock.Bottom);
            var list = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var menu = new ContextMenu();
            list.ContextMenu = menu;
            list.ContextMenuOpening += (s, e) =>
            {
                if (!(e.OriginalSource is DependencyObject hit) ||
                    !(ItemsControl.ContainerFromElement(list, hit) is ListBoxItem item) ||
                    !(item.Content is StackPanel row) || !(row.Tag is FileHistory.Entry entry) || entry.Action == FileHistory.Emptied)
                {
                    e.Handled = true;
                    return;
                }
                item.IsSelected = true;
                item.Focus();
                menu.Items.Clear();
                void AddCopy(string label, string path)
                {
                    var copy = new MenuItem { Header = label, Icon = V.Icon("IcCopy", 14, V.Res("Text2")) };
                    copy.Click += (sender, args) => Actions.CopyPath(path, window);
                    menu.Items.Add(copy);
                }
                bool hasOther = !string.IsNullOrEmpty(entry.Other);
                AddCopy(hasOther ? Words.Get("Copy original path") : Words.Get("Copy path"), entry.Path);
                if (hasOther) AddCopy(entry.OtherIsKeptCopy ? Words.Get("Copy kept file path") : Words.Get("Copy destination path"), entry.Other);
                PathCopy.AddIgnore(menu, () => new[] { entry.Path }, title: hasOther ? Words.Get("Add original path to ignore list") : Words.Get("Add to ignore list"));
                if (hasOther) PathCopy.AddIgnore(menu, () => new[] { entry.Other },
                    title: entry.OtherIsKeptCopy ? Words.Get("Add kept file to ignore list") : Words.Get("Add destination to ignore list"));
            };
            var message = V.Text("", "Sub");
            message.HorizontalAlignment = HorizontalAlignment.Center;
            message.VerticalAlignment = VerticalAlignment.Center;
            message.TextAlignment = TextAlignment.Center;
            message.IsHitTestVisible = false;
            panel.Children.Add(new Grid { Children = { list, message } });
            window.Content = Dialogs.Shadowed(new Border { Style = V.StyleOf("Card"), Padding = new Thickness(20), Margin = new Thickness(16), Child = panel });
            int start = 0;
            int page = Settings.Current.PageSize(PagedList.FileHistory);
            CancellationTokenSource pending = null;
            var pace = new TypingPace(180);
            async Task Load(bool reset, bool typing = false)
            {
                using var loading = Loading.Begin(window, Words.Get("Reading file history"));
                pending?.Cancel();
                using var current = new CancellationTokenSource();
                pending = current;
                if (reset) start = 0;
                string query = find.Text.Trim();
                var filter = find.ReadFilter();
                bool only = removed.IsChecked == true;
                pages.IsEnabled = false;
                var progressText = footer.Visibility == Visibility.Visible ? status : message;
                progressText.Text = Words.Get("Loading file changes…");
                try
                {
                    if (filter.Problem != null)
                    {
                        list.Items.Clear();
                        footer.Visibility = Visibility.Hidden;
                        message.Text = filter.Problem;
                        return;
                    }
                    if (typing) await pace.Pause(current.Token);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var rows = await Task.Run(() => FileHistory.Read(query, only, start, page + 1, current.Token, filter), current.Token);
                    pace.Took(clock.ElapsedMilliseconds, finished: !current.IsCancellationRequested);
                    if (current.IsCancellationRequested) return;
                    list.Items.Clear();
                    int count = Math.Min(page, rows.Count);
                    foreach (var entry in rows.GetRange(0, count))
                    {
                        var row = new StackPanel { Margin = V.Space(5, 4, 5, 4), Tag = entry };
                        row.Children.Add(V.Text(entry.Action + " (" + entry.Source + "), " + entry.When.ToString("g") +
                            (entry.Size >= 0 ? ", " + Format.Bytes(entry.Size) : ""), "Caption"));
                        void PathLine(string label, string path)
                        {
                            var line = V.Text(label + path);
                            line.ToolTip = path;
                            line.TextWrapping = TextWrapping.Wrap;
                            row.Children.Add(line);
                        }
                        bool hasOther = !string.IsNullOrEmpty(entry.Other);
                        string otherLabel = entry.OtherIsKeptCopy ? "Kept copy" : "Destination";
                        PathLine(hasOther ? "Original: " : "", entry.Path);
                        if (hasOther) PathLine(otherLabel + ": ", entry.Other);
                        list.Items.Add(row);
                    }
                    pages.Update(count > 0 ? $"Showing {start + 1:N0}–{start + count:N0}" : null, start > 0, rows.Count > page);
                    pages.IsEnabled = true;
                    status.Text = "";
                    footer.Visibility = count > 0 || start > 0 ? Visibility.Visible : Visibility.Hidden;
                    if (count > 0)
                    {
                        message.Text = "";
                        list.ScrollIntoView(list.Items[0]);
                    }
                    else
                    {
                        message.Text = filter.Problem != null ? filter.Problem : query.Length > 0 || only ? Words.Get("No file changes match these filters.")
                            : "No changes yet.\nFiles you move, rename, or remove with SpaceTide will appear here.";
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    list.Items.Clear();
                    message.Text = "Could not read the file change log. " + ex.Message;
                    footer.Visibility = Visibility.Hidden;
                }
                finally { if (pending == current) pending = null; }
            }
            panel.Loaded += async (s, e) => await Load(true);
            window.Closed += (s, e) => pending?.Cancel();
            window.KeyDown += (s, e) => { if (e.Key == Key.Escape && !e.Handled) window.Close(); };
            find.FilterChanged += async (s, e) => await Load(true, true);
            removed.Checked += async (s, e) => await Load(true);
            removed.Unchecked += async (s, e) => await Load(true);
            pages.Turn += async direction => { start += direction * page; await Load(false); };
            return window;
        }
    }
}
