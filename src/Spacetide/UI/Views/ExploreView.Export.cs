using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        void Export_Click(object sender, RoutedEventArgs e) => ToggleMenu(ExportBtn, ExportMenu);

        ContextMenu ExportMenu()
        {
            var menu = new ContextMenu();
            AddExportItems(menu.Items);
            return menu;
        }

        void AddExportSubmenu(ItemCollection items)
        {
            items.Add(new Separator());
            var export = new MenuItem { Header = "Export current view" };
            AddExportItems(export.Items);
            items.Add(export);
        }

        void AddExportItems(ItemCollection items)
        {
            if (S.Tree == null || S.Folder < 0) return;
            void Images(ItemCollection choices, int pane)
            {
                Choice(choices, "Save PNG…", () => _ = SaveChart(pane, 1));
                Choice(choices, "Save high-resolution PNG (2×)…", () => _ = SaveChart(pane, 2));
                Choice(choices, "Copy chart image", () => _ = SaveChart(pane, 1, copy: true));
            }
            if (_panels.Count > 0 && _room != ChartRoom.Screen)
            {
                MenuHeading(items, "Chart image");
                for (int i = 0; i <= _panels.Count; i++)
                {
                    var info = Charts.Of(i == 0 ? _kind : _panels[i - 1].Kind);
                    var row = new MenuItem { Header = $"{i + 1}. {info.Name}", Icon = V.Icon(info.Icon, 15, Theme.Text2) };
                    Images(row.Items, i);
                    items.Add(row);
                }
            }
            else
            {
                MenuHeading(items, Charts.Of(VisibleChartKind).Name + " chart");
                Images(items, 0);
            }
            items.Add(new Separator());
            MenuHeading(items, "Folder data (CSV in bytes)");
            var empty = new MenuItem { Header = "Include empty folders", IsCheckable = true,
                IsChecked = !Settings.Current.HideEmptyFolders, StaysOpenOnClick = true };
            items.Add(empty);
            Choice(items, "Immediate contents…", () => _ = SaveReport(CsvScope.DirectChildren, empty.IsChecked));
            Choice(items, "Folder totals, all levels…", () => _ = SaveReport(CsvScope.Folders, empty.IsChecked));
            Choice(items, "Files and folders, all levels…", () => _ = SaveReport(CsvScope.FilesAndFolders, empty.IsChecked));
        }

        static string Destination(Window owner, string name, string extension)
        {
            var dialog = new SaveFileDialog
            {
                FileName = "SpaceTide " + Export.Safe(name) + " " + DateTime.Today.ToString("yyyy-MM-dd"),
                DefaultExt = "." + extension, Filter = extension == "png" ? "PNG image (*.png)|*.png" : "CSV file (*.csv)|*.csv",
                AddExtension = true, OverwritePrompt = true
            };
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        }

        // Write beside the destination so even a failed or interrupted export preserves an existing report.
        internal static void WriteExport(string destination, Action<string> write)
        {
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)), Path.GetRandomFileName());
            using (new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            bool written = false;
            try
            {
                write(temp);
                written = true;
                if (File.Exists(destination)) File.Replace(temp, destination, null);
                else File.Move(temp, destination);
            }
            finally
            {
                // A replace that fails after taking the old report away leaves the new one only under its temporary name:
                // put it in place rather than lose both
                if (written && File.Exists(temp) && !File.Exists(destination)) { try { File.Move(temp, destination); } catch { } }
                File.Delete(temp);
            }
        }

        async Task SaveReport(CsvScope scope, bool includeEmpty)
        {
            var tree = S.Tree;
            if (tree == null || S.Folder < 0) return;
            int folder = S.Folder;
            var owner = Owner;
            try
            {
                string path = Destination(owner, tree.GetName(folder) + " folder data", "csv");
                if (path == null) return;
                int version = tree.Version, count = 0;
                using var activity = Loading.Begin(this, "Exporting folder data");
                await Task.Run(() => WriteExport(path, temp =>
                {
                    count = Export.WriteReport(tree, folder, temp, scope, includeEmpty);
                    if (tree.Version != version) throw new IOException("The scan changed during export. Try again with the updated results.");
                }));
                (owner as MainWindow)?.Toast($"Saved {count:N0} rows to {Path.GetFileName(path)}");
            }
            catch (Exception ex) { Dialogs.Info(owner, "Could not export folder data", ex.Message); }
        }

        IFolderChart ExportChart(int pane) => pane == 0 ? VisibleChart : _panels[pane - 1].Chart;

        async Task SaveChart(int pane, int scale, bool copy = false)
        {
            var owner = Owner;
            if (S.Tree == null || S.Folder < 0) return;
            try
            {
                var image = ChartImage(scale, pane);
                if (copy)
                {
                    Clipboard.SetImage(image);
                    (owner as MainWindow)?.Toast("Chart image copied");
                    return;
                }
                string path = Destination(owner, Charts.Of(KindOf(ExportChart(pane))).Name + " " + S.Tree.GetName(S.Folder), "png");
                if (path == null) return;
                using var activity = Loading.Begin(this, "Saving chart image");
                await Task.Run(() => WriteExport(path, temp => WritePng(image, temp)));
                (owner as MainWindow)?.Toast($"Saved {image.PixelWidth:N0} × {image.PixelHeight:N0} chart to {Path.GetFileName(path)}");
            }
            catch (Exception ex) { Dialogs.Info(owner, "Could not export chart", ex.Message); }
        }

        internal static void WritePng(BitmapSource image, string file)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(file);
            encoder.Save(stream);
        }

        internal BitmapSource ChartImage(int scale, int pane = 0)
        {
            var source = ExportChart(pane);
            var chart = (FrameworkElement)source;
            chart.UpdateLayout();
            double w = chart.ActualWidth, h = chart.ActualHeight;
            if (w < 1 || h < 1) throw new InvalidOperationException("Open a chart before exporting it.");
            const double pad = 18, header = 58;
            // The footer describes the first pane only and may be wider than that pane in a grid.
            bool hasKey = pane == 0 && Legend.IsVisible && Legend.Children.Count > 0 && Legend.Children[0] is StackPanel;
            double legendHeight = hasKey ? Legend.ActualHeight : 0;
            double contentWidth = hasKey ? Math.Max(w, Legend.ActualWidth) : w;
            double width = contentWidth + 2 * pad, height = header + h + pad + (legendHeight > 0 ? legendHeight + 8 : 0);
            // Bound bitmap memory for unusually large desktops or UI scales.
            double zoom = Math.Min(scale, Math.Min(8192 / Math.Max(width, height), Math.Sqrt(24000000 / (width * height))));
            var result = new RenderTargetBitmap((int)Math.Ceiling(width * zoom), (int)Math.Ceiling(height * zoom),
                96 * zoom, 96 * zoom, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Theme.Live("Panel"), null, new Rect(0, 0, width, height));
                void TextLine(string text, double y, double fontSize, bool title)
                {
                    var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, title ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                    var line = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, fontSize,
                        title ? Theme.Text : Theme.Text2, zoom) { MaxTextWidth = contentWidth, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                    dc.DrawText(line, new Point(pad, y));
                }
                TextLine(Charts.Of(KindOf(source)).Name, 8, 18, true);
                TextLine(S.Tree.GetPath(S.Folder), 33, 12, false);
                void Paint(FrameworkElement element, Rect box)
                {
                    var brush = new VisualBrush(element) { Stretch = Stretch.Uniform };
                    dc.DrawRectangle(brush, null, box);
                }
                Paint(chart, new Rect(pad + (contentWidth - w) / 2, header, w, h));
                if (legendHeight > 0)
                    Paint(Legend, new Rect(pad + (contentWidth - Legend.ActualWidth) / 2, header + h + 8, Legend.ActualWidth, legendHeight));
            }
            result.Render(visual);
            result.Freeze();
            return result;
        }
    }
}
