#if TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Spacetide.Core;

namespace Spacetide.UI
{
    internal partial class TransferWindow
    {
        // A developer-only isolated window. No Explorer settings are changed.
        internal static async void Test(string[] args)
        {
            int index = Array.IndexOf(args, "--transfer-test");
            if (index < 0 || index + 1 >= args.Length) { Application.Current.Shutdown(1); return; }
            string output = Path.GetFullPath(args[index + 1]);
            // Windows normally places TEMP under AppData, where moving files is deliberately blocked.
            // Use a fresh child of the caller's test directory for a real move between ordinary folders.
            string work = Path.Combine(output, "SpaceTide-transfer-" + Guid.NewGuid().ToString("N"));
            string key = @"Software\SpaceTide-TransferTest-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(output);
            var file = Path.Combine(output, "transfer-test.txt");
            int code = 1;
            void Check(bool ok, string test)
            {
                if (!ok) throw new InvalidOperationException(test);
                File.AppendAllText(file, "PASS  " + test + Environment.NewLine);
            }
            File.WriteAllText(file, "");
            try
            {
                const string sample = @"C:\Photos\Lisbon 2026";
                Check(ShellIntegration.TransferRequest(new[] { ShellIntegration.CopyArg, sample }, out bool move, out string path) &&
                    !move && path == sample, "Paths with spaces are kept");
                Check(ShellIntegration.TransferRequest(new[] { ShellIntegration.MoveArg, sample }, out move, out path) &&
                    move && path == sample, "Move is a separate option");
                foreach (string invalid in new[] { @"C:", @"D:\", "notes", @"\\server\share", @"\\.\PhysicalDrive0" })
                    Check(ShellIntegration.TransferRequest(new[] { ShellIntegration.CopyArg, invalid }, out _, out path) &&
                        path == null, "Reject missing, relative, root or device paths");
                Check(ShellIntegration.TransferRequest(new[] { ShellIntegration.MoveArg, sample, @"D:\Music" }, out _, out path) &&
                    path == null, "Never accept a destination from the caller");
                using (var test = Registry.CurrentUser.CreateSubKey(key))
                {
                    ShellIntegration.WriteTransfers(test, "", true);
                    foreach (string verb in test.GetSubKeyNames())
                    {
                        using var entry = test.OpenSubKey(verb);
                        using var command = entry.OpenSubKey("command");
                        string arg = verb.EndsWith(".Move", StringComparison.Ordinal) ? ShellIntegration.MoveArg : ShellIntegration.CopyArg;
                        Check(entry.GetValue("NeverDefault") != null && entry.GetValue("NoWorkingDirectory") != null &&
                            (string)entry.GetValue("MultiSelectModel") == "Single" &&
                            (string)command.GetValue("") == "\"" + System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName + "\" " + arg + " \"%1\"",
                            "One quoted file or folder per " + verb + " invocation");
                    }
                    Check(test.SubKeyCount == 2, "Both context commands registered");
                    ShellIntegration.WriteTransfers(test, "", false);
                    Check(test.SubKeyCount == 0, "Removing shortcuts leaves no test entries");
                }

                TransferWindow Open(string source, bool moving)
                {
                    var window = new TransferWindow(source, moving) { ShowActivated = false };
                    window.Show();
                    return window;
                }

                async Task Picture(TransferWindow window, string name)
                {
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    var frame = window.Frame;
                    var bmp = new RenderTargetBitmap((int)Math.Ceiling(frame.ActualWidth * 1.5),
                        (int)Math.Ceiling(frame.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                    bmp.Render(frame);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var stream = File.Create(Path.Combine(output, name + ".png"));
                    encoder.Save(stream);
                }

                var movePreview = Open(sample, true);
                movePreview.Destination.Text = @"E:\Photo archive";
                await Picture(movePreview, "move");
                movePreview.Close();

                var preview = Open(sample, false);
                preview.Destination.Text = @"E:\Photo archive";
                Check(preview.Verify.IsChecked == true && preview.Verify.IsEnabled, "Verification starts on for copies");
                await Picture(preview, "choose");
                preview.BeginProgress(preview.Destination.Text);
                preview.Pause.Visibility = Visibility.Visible;
                preview.Display("Copying", 0.64, "1,536 of 2,400 files · 15.4 GB of 24 GB", "412 MB/s", "about 21 s left");
                await Picture(preview, "copying");
                preview.TogglePause(null, null);
                Check(preview._pause.Paused, "Pause");
                await Picture(preview, "paused");
                preview.TogglePause(null, null);
                Check(!preview._pause.Paused, "Resume");
                preview.Close();

                Directory.CreateDirectory(work);
                string source = Path.Combine(work, "Photo folder");
                string target = Path.Combine(work, "Archive");
                Directory.CreateDirectory(source);
                Directory.CreateDirectory(target);
                string photo = Path.Combine(source, "notes.txt");
                string destination = Path.Combine(target, "Photo folder", "notes.txt");
                File.WriteAllText(photo, "fixture data");
                var copy = Open(source, false);
                copy.Destination.Text = target;
                await copy.Transfer();
                Check(copy._finished && File.ReadAllText(destination) == File.ReadAllText(photo), "Verified folder copy");
                copy.Close();

                File.WriteAllText(photo, "new data");
                var clash = Open(source, false);
                clash.Verify.IsChecked = false;
                clash.Destination.Text = target;
                await clash.Transfer();
                Check(clash._finished && File.ReadAllText(destination) == "fixture data" && clash.Report.Text.Contains("already there"),
                    "Skip collisions and report them");
                clash.Close();

                var movingFile = Open(photo, true);
                Check(movingFile.Verify.IsChecked == true && !movingFile.Verify.IsEnabled, "Move verification cannot be disabled");
                movingFile.Destination.Text = target;
                await movingFile.Transfer();
                Check(movingFile._finished && !File.Exists(photo) && File.ReadAllText(Path.Combine(target, "notes.txt")) == "new data", "Move file");
                movingFile.Close();

                var canceled = Open(source, false);
                canceled.Destination.Text = Path.Combine(work, "Stopped");
                Task running = canceled.Transfer();
                canceled.Close();
                await running;
                Check(canceled._finished && canceled.Headline.Text == "Stopped" && !Directory.Exists(canceled.Destination.Text),
                    "Close cancels preflight without changing files");
                canceled.Close();

                var retry = Open(source, false);
                retry.Destination.Text = Path.Combine(source, "inside");
                await retry.Transfer();
                Check(!retry._finished && retry.Problem.IsVisible && retry.Choices.IsVisible, "Recursive target rejected with retry");
                retry.Close();
                File.AppendAllText(file, "TRANSFER TEST PASSED\n");
                code = 0;
            }
            catch (Exception ex) { File.AppendAllText(file, ex.ToString()); }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(key, false);
                if (Directory.Exists(work)) Directory.Delete(work, true);
                Application.Current.Shutdown(code);
            }
        }
    }
}
#endif
