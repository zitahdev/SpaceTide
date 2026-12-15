using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Threading.Tasks;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        // --demo --view <page> --render out.png --section-check. Use real splitters with disposable settings.
        async Task CheckSections(FrameworkElement page, string output)
        {
            var report = new List<string>();
            Task Draw() => Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle).Task;
            void Check(bool ok, string message) => report.Add((ok ? "PASS " : "FAIL ") + message);
            var grid = Descendants<SectionGrid>(page).FirstOrDefault(g => g.IsVisible);
            Check(grid != null, "Page exposes a section layout.");
            if (grid != null)
            {
                GridSplitter[] Dividers() => grid.Children.OfType<GridSplitter>().Where(s => s.IsVisible).ToArray();
                void Verify(string step)
                {
                    var parts = grid.Children.OfType<FrameworkElement>().Where(p => p.IsVisible && !(p is Thumb || p is Canvas)).ToArray();
                    bool splitExpected = grid.Columns || page is RenameView rename && rename.RuleDetails.IsVisible && rename.RuleList.Items.Count > 1 ||
                        page is RecoverView drives && drives.ScanTable.IsVisible && drives.DriveProgress.RowDefinitions.Count > 1;
                    if (splitExpected && page is RecoverView details)
                    {
                        var row = grid.RowDefinitions[Grid.GetRow(details.SearchTools)];
                        splitExpected = row.MaxHeight > row.MinHeight + 1;
                    }
                    int expected = splitExpected ? 1 : 0;
                    bool fits = parts.Length > 0 && Dividers().Length == expected;
                    if (grid.Section == "settings")
                    {
                        var nav = (ScrollViewer)parts.Single(p => Grid.GetColumn(p) == grid.ColumnDefinitions.IndexOf(grid.ColumnFor(0)));
                        var labels = (FrameworkElement)nav.Content;
                        var divider = grid.ColumnDivider;
                        fits &= grid.ColumnFor(1).ActualWidth >= grid.ActualWidth / 2 &&
                            Math.Abs(divider.TranslatePoint(new Point(), grid).Y - labels.Margin.Top) <= 1 &&
                            Math.Abs(divider.ActualHeight - Math.Min(labels.ActualHeight, nav.ActualHeight - labels.Margin.Top)) <= 1;
                    }
                    if (!grid.Columns)
                        foreach (var split in Dividers())
                        {
                            var line = (Border)split.Template.FindName("Grip", split);
                            double above = line.TranslatePoint(new Point(), split).Y;
                            double below = split.ActualHeight - above - line.ActualHeight;
                            fits &= Math.Min(above, below) >= 6 && Math.Abs(above - below) <= 1;
                        }
                    foreach (var part in parts)
                    {
                        var box = new Rect(part.TranslatePoint(new Point(), grid), part.RenderSize);
                        fits &= box.Top >= -1 && box.Left >= -1 && box.Bottom <= grid.ActualHeight + 1 && box.Right <= grid.ActualWidth + 1;
                        if (grid.Columns) continue;
                        if (grid.FillIndex < 0)
                        {
                            fits &= grid.RowDefinitions[Grid.GetRow(part)].Height.IsAuto && !(part is ScrollViewer);
                            continue;
                        }
                        if (!(part is ScrollViewer scroll) || !(scroll.Content is FrameworkElement body)) continue;
                        double needed = body.DesiredSize.Height;
                        if (needed > 0) fits &= scroll.ActualHeight <= Math.Ceiling(needed) + 1;
                        if (grid.FillIndex >= 0 && grid.ResizeIndex < 0 || page is RecoverView r && (scroll != r.SearchTools || !r.ScanTable.IsVisible))
                            fits &= grid.RowDefinitions[Grid.GetRow(scroll)].Height.IsAuto;
                    }
                    if (!grid.Columns && grid.FillIndex >= 0)
                    {
                        var list = parts.Single(p => !(p is ScrollViewer));
                        fits &= list.ActualHeight >= Math.Min(96, grid.ActualHeight / 2) - 1;
                    }
                    if (page is RecoverView recover)
                    {
                        fits &= recover.Locations.TranslatePoint(new Point(0, recover.Locations.ActualHeight), recover.SearchTools).Y <= recover.SearchTools.ActualHeight + 1;
                        if (!recover.ScanPanel.IsVisible && !recover.Notice.IsVisible)
                            fits &= Math.Abs(recover.LocationCard.ActualHeight - recover.SearchTools.ActualHeight) <= 1;
                    }
                    Check(fits, $"{grid.Section} {step}, {Dividers().Length} dividers, sizes " +
                        string.Join(", ", parts.Select(p => Math.Round(grid.Columns ? p.ActualWidth : p.ActualHeight))));
                }
                async Task Resize(params int[] moves)
                {
                    foreach (var split in Dividers())
                    {
                        foreach (int distance in moves.Length == 0 ? new[] { 800, -800 } : moves)
                        {
                            int x = grid.Columns ? distance : 0, y = grid.Columns ? 0 : distance;
                            split.RaiseEvent(new DragStartedEventArgs(0, 0));
                            split.RaiseEvent(new DragDeltaEventArgs(x, y));
                            await Draw();
                            split.RaiseEvent(new DragCompletedEventArgs(x, y, false));
                            await Draw();
                            Verify($"after dragging {distance}");
                        }
                    }
                }
                Verify("opened");
                await Resize();
                if (page is RecoverView recovery && recovery.FilterArea.IsVisible)
                {
                    recovery.ScanPanel.Visibility = Visibility.Visible;
                    recovery.ScanTable.Visibility = Visibility.Visible;
                    for (int i = 0; i < 8; i++)
                    {
                        int row = recovery.DriveProgress.RowDefinitions.Count;
                        recovery.DriveProgress.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
                        var label = new TextBlock { Text = "Drive " + (i + 1) };
                        Grid.SetRow(label, row);
                        recovery.DriveProgress.Children.Add(label);
                    }
                    await Draw();
                    Check(Dividers().Length == 1, "Expanded drive details share one divider with the results.");
                    await Resize();
                    double small = recovery.SearchTools.ActualHeight;
                    await Resize(800);
                    Check(recovery.SearchTools.ActualHeight > small && recovery.DriveScroll.ActualHeight > 25,
                        "Dragging down reveals more drives.");
                    recovery.DamagePanel.Visibility = Visibility.Visible;
                    recovery.CustomDates.Visibility = Visibility.Visible;
                    await Draw();
                    Verify("filters and damage summary open");
                    await Resize();
                    recovery.DamagePanel.Visibility = Visibility.Collapsed;
                    recovery.FilterArea.Visibility = Visibility.Collapsed;
                    await Draw();
                    Check(Dividers().Length == 1, "Hiding filters and damage map leaves one working divider.");
                    await Resize();
                }
                SetArranging(true);
                await Draw();
                var grips = grid.Children.OfType<SectionHandle>().Where(g => g.IsVisible).OrderBy(Grid.GetRow).ThenBy(Grid.GetColumn).ToArray();
                if (grips.Length >= 2)
                {
                    var start = new Point(6, 6);
                    var target = grips[1].TranslatePoint(start, ViewHost);
                    bool below = target.Y >= ViewHost.ActualHeight;
                    if (below) target.Y = ViewHost.ActualHeight - 3;
                    var delta = ViewHost.TranslatePoint(target, grips[0]) - start;
                    grips[0].RaiseEvent(new DragStartedEventArgs(start.X, start.Y));
                    grips[0].RaiseEvent(new DragDeltaEventArgs(delta.X, delta.Y));
                    Check(ArrangeHint.Text.Contains("swap"), below ? "The bottom edge previews a swap with the next card below the window."
                        : "Dragging onto the second section previews a swap.");
                    grips[0].RaiseEvent(new DragCompletedEventArgs(delta.X, delta.Y, false));
                    await Draw();
                    Check(Grid.GetRow(grips[1]) == 0 && Grid.GetColumn(grips[1]) == 0, "Dragging the first section swaps it with the second.");
                    Verify("reordered");
                    if (page is RecoverView moved && moved.ScanTable.IsVisible)
                    {
                        await Resize();
                        Check(moved.SearchTools.ActualHeight > 64, "Drive details can expand below the file list.");
                        moved.ScanTable.Visibility = Visibility.Collapsed;
                        await Draw();
                        Check(Dividers().Length == 0, "Collapsing drive details removes the divider.");
                        Verify("collapsed");
                    }
                }
                ResetArrangement.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                SetArranging(false);
                await Draw();
                Verify("reset");
            }
            report.Add(report.Any(line => line.StartsWith("FAIL")) ? "SECTION LAYOUT FAILED" : "SECTION LAYOUT PASSED");
            File.WriteAllLines(output + ".sections.txt", report);
        }
    }
}
