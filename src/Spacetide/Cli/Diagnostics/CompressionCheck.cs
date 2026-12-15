using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Spacetide.Core;
using Mode = Spacetide.Core.FileCompression.Mode;

namespace Spacetide.UI.Views
{
    internal partial class CompressionDialog
    {
        internal static async Task Check(MainWindow main, string output)
        {
            var report = new List<string>();
            void Test(bool pass, string message)
            {
                report.Add((pass ? "PASS " : "FAIL ") + message);
                File.WriteAllLines(output + ".storage.txt", report);
            }
            void Picture(FrameworkElement surface, string name)
            {
                var dpi = VisualTreeHelper.GetDpi(surface);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth * dpi.DpiScaleX),
                    (int)Math.Ceiling(surface.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var fs = File.Create(output + "." + name + ".png");
                png.Save(fs);
            }
            var b = new TreeBuilder(16, 1024, false);
            int root = b.AddNode(-1, @"T:\", NodeFlags.Directory);
            int folder = b.AddNode(root, "Design projects", NodeFlags.Directory);
            int sub = b.AddNode(folder, "Drafts", NodeFlags.Directory);
            int file = b.AddNode(folder, "Drawing.psd", NodeFlags.None);
            int nested = b.AddNode(sub, "Design.psd", NodeFlags.None);
            b.Alloc[file] = b.Size[file] = 150L << 20;
            b.Alloc[nested] = b.Size[nested] = 350L << 20;
            var tree = FileTree.Build(b, root, @"T:\");
            AppState.I.SetTree(tree);
            var menu = new ContextMenu { Style = (Style)main.FindResource("ExploreCommands") };
            FileStorageMenu.Add(menu, main, tree, new[] { folder });
            Test(menu.Items.Count == 3 && ((MenuItem)menu.Items[0]).Items.OfType<MenuItem>().Count() == 6,
                "Compression presets, sparse files and the Windows menu on a real tree entry");
            async Task Open(ContextMenu parent, MenuItem item)
            {
                parent.PlacementTarget = main;
                parent.IsOpen = true;
                await main.Dispatcher.InvokeAsync(parent.UpdateLayout, DispatcherPriority.ApplicationIdle);
                item.IsSubmenuOpen = true;
                await Task.Delay(200);
                await main.Dispatcher.InvokeAsync(parent.UpdateLayout, DispatcherPriority.ApplicationIdle);
            }
            var compress = (MenuItem)menu.Items[0];
            await Open(menu, compress);
            var presets = compress.Items.OfType<MenuItem>().ToArray();
            Test(presets.All(row => row.IsVisible && row.ActualHeight > 0), "All presets appear in the compact submenu");
            if (PresentationSource.FromVisual(presets[0])?.RootVisual is FrameworkElement popup) Picture(popup, "presets");
            menu.IsOpen = false;
            var many = new ContextMenu();
            FileStorageMenu.Add(many, main, tree, new[] { file, nested });
            Test(many.Items.Count == 3 && ((MenuItem)many.Items[2]).HasItems, "Shell commands split mixed selections by folder");
            var folders = (MenuItem)many.Items[2];
            await Open(many, folders);
            Test(folders.Items.Count == 2 && folders.Items.OfType<MenuItem>().All(row => row.IsVisible),
                "Both containing folders are available in the Windows menu");
            many.IsOpen = false;
            foreach (Mode mode in new[] { Mode.Xpress8K, Mode.Sparse })
            {
                var view = new CompressionDialog(main, tree, new[] { folder }, mode);
                view._window.Show();
                try
                {
                    await view.Review();
                    await main.Dispatcher.InvokeAsync(view._window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Test(view.Apply.IsEnabled && view._mode == mode && view._plan?.Files.Count == 2 &&
                        view._plan.Bytes == 500L << 20, mode + " offers a review with both files and correct size");
                    Picture(view._window, mode == Mode.Sparse ? "sparse" : "compression");
                    view.Nested.IsChecked = false;
                    await view.Review();
                    Test(view._plan.Files.SequenceEqual(new[] { file }), mode + " can leave nested files out");
                    if (mode != Mode.Sparse)
                    {
                        foreach (RadioButton option in view.Methods.Children) option.IsChecked = true;
                        Test(view._mode == Mode.Remove && Equals(view.Apply.Content, "Decompress"), "Every preset leads to its corresponding action");
                    }
                }
                finally { view._window.Close(); }
            }
        }
    }
}
