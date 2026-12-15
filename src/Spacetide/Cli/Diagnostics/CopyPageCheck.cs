using System;
using System.Collections.Generic;
using System.IO;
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
using Spacetide.Core.Organize;
using Spacetide.UI;
using Spacetide.UI.Views;

namespace Spacetide.Cli
{
    /// <summary>
    /// <c>--render x.png --view copy --action copy-check</c>: the Copy / Move page in the real window, on files made
    /// for the purpose - adding, copying, a taken name left and replaced (with its question), and a move.  Writes
    /// <c>x.png.copy.txt</c>, ending COPY PAGE PASSED or COPY PAGE FAILED.
    /// </summary>
    internal static class CopyPageCheck
    {
        static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found) yield return found;
                foreach (var nested in Children<T>(child)) yield return nested;
            }
        }

        internal static async Task Run(MainWindow main, string output)
        {
            var report = new List<string>();
            void Check(bool ok, string what) => report.Add((ok ? "PASS " : "FAIL ") + what);
            // The default temporary directory is under AppData, where Move is deliberately blocked.
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "spacetide-copy-page-" + Guid.NewGuid().ToString("N"));
            try
            {
                string from = Path.Combine(root, "from"), album = Path.Combine(from, "album"), to = Path.Combine(root, "to");
                Directory.CreateDirectory(Path.Combine(album, "inner"));
                for (int i = 0; i < 40; i++)
                    File.WriteAllBytes(Path.Combine(album, i % 2 == 0 ? "" : "inner", $"p{i}.bin"), Bytes(3000 + i * 977, i));
                string big = Path.Combine(from, "big.bin"), note = Path.Combine(from, "note.txt");
                File.WriteAllBytes(big, Bytes(5 << 20, 99));
                File.WriteAllText(note, "a note");

                main.ShowView("copy");
                var page = main.GetView<CopyView>("copy");
                await Idle(main);
                Check(Equals(main.NavCopy.Content, "Copy / Move") && page.EmptyPreview.IsVisible && !page.Go.IsVisible && !page.Files.IsVisible,
                    "the page opens with nothing listed and no action to press");
                var issues = TextAlignCheck.Find(page, "Copy / Move");
                Check(issues.Count == 0, "the empty page's text lines up");
                report.AddRange(issues);

                await page.AddPaths(new[] { album, big, note });
                await Idle(main);
                Check(page.Files.Items.Count == 3 && page.Go.IsVisible && !page.Go.IsEnabled && Equals(page.Go.Content, "Copy 3 items") &&
                      page.Status.Text.Contains("Choose where they go"),
                    "three added items are listed, and the action waits for a destination (" + page.Go.Content + "; " + page.Status.Text + ")");
                page.To.Text = to;
                Check(page.Go.IsEnabled && page.Verify.IsVisible && page.Verify.IsChecked == true, "with a destination the action can be pressed, and Verify is on");
                issues = TextAlignCheck.Find(page, "Copy / Move with items");
                Check(issues.Count == 0, "the page's text lines up with items listed");
                report.AddRange(issues);

                var filters = page.QueueTools;
                filters.Names.Text = "*.bin";
                filters.Sizes.SetPresetForTest(UI.Controls.SizePicker.Megabyte);
                Check(filters.IsVisible && page.Files.Items.Count == 1 && Equals(page.Go.Content, "Copy 1 file") &&
                    page.Status.Text.Contains("1 of 3 shown"), "name and size together limit the batch");
                filters.Names.Clear();
                Check(page.Files.Items.Count == 1, "a size filter excludes an unmeasured folder");
                filters.Sizes.ClearFilter();
                filters.Names.RegexEnabled = true;
                filters.Names.Text = "(";
                Check(!page.Go.IsEnabled && page.Files.Items.Count == 0 && page.Empty.Text == filters.Names.PatternProblem,
                    "an invalid pattern cannot start a copy");
                filters.Names.RegexEnabled = false;
                filters.Names.Text = "*.txt";
                string limited = Path.Combine(root, "limited");
                page.To.Text = limited;
                await Press(main, page);
                Check(Directory.GetFileSystemEntries(limited).Length == 1 && Same(note, Path.Combine(limited, "note.txt")) &&
                    page.Files.Items.Count == 0 && page.ClearList.IsVisible, "Copy includes only matching rows and keeps the rest queued");
                filters.Names.Clear();
                Check(page.Files.Items.Count == 2, "clearing the filters brings the other items back");
                await page.AddPaths(new[] { note });
                page.To.Text = to;
                await Press(main, page);
                Check(SameTree(album, Path.Combine(to, "album")) && Same(big, Path.Combine(to, "big.bin")) && File.ReadAllText(Path.Combine(to, "note.txt")) == "a note" &&
                      Directory.Exists(album) && File.Exists(big),
                    "Copy makes every file at the destination, in a folder that was not there, and the originals stay");
                Check(page.Files.Items.Count == 0 && page.EmptyPreview.IsVisible, "what was copied leaves the list");

                // a name that is taken: left, then - once the question is answered - replaced
                File.WriteAllText(Path.Combine(to, "note.txt"), "theirs");
                await page.AddPaths(new[] { note });
                await Press(main, page);
                Check(File.ReadAllText(Path.Combine(to, "note.txt")) == "theirs", "Skip it: a file that is already there is left as it is");
                await page.AddPaths(new[] { note });
                ((RadioButton)page.ClashPicker.Choices[1]).IsChecked = true;
                bool asked = false;
                string question = null;
                using (Answer(main, "Replace ", ok: false, dialog => { asked = true; question = Children<TextBlock>(dialog).Select(t => t.Text).FirstOrDefault(t => t.Contains("Recycle Bin")); }))
                    await Press(main, page);
                Check(asked && question != null && question.Contains("1 file") && File.ReadAllText(Path.Combine(to, "note.txt")) == "theirs" && page.Files.Items.Count == 1,
                    "Replace it: the question says how many files are replaced, and Cancel replaces nothing (" + question + ")");
                using (Answer(main, "Replace ", ok: true, null))
                    await Press(main, page);
                Check(File.ReadAllText(Path.Combine(to, "note.txt")) == "a note" && !Directory.EnumerateFiles(to, "*.spacetide-part").Any(),
                    "Replace it, confirmed: the copy takes the file's place");

                // a move
                ((RadioButton)page.ClashPicker.Choices[0]).IsChecked = true;
                page.MoveMode.IsChecked = true;
                await page.AddPaths(new[] { album, note });
                await Idle(main);
                Check(Equals(page.Go.Content, "Move 2 items") && page.RequiredVerify.IsVisible && !page.Verify.IsVisible,
                    "Move: the action says so, and Verify cannot be turned off (" + page.Go.Content + ")");
                string moved = Path.Combine(root, "moved");
                page.To.Text = moved;
                await Press(main, page);
                Check(!Directory.Exists(album) && !File.Exists(note) && SameTree(Path.Combine(to, "album"), Path.Combine(moved, "album")) &&
                      File.ReadAllText(Path.Combine(moved, "note.txt")) == "a note" && page.Files.Items.Count == 0,
                    "Move takes the items to the destination, and they leave where they were and the list");

                // something that is not there is said, and the rest is added
                bool told = false;
                using (Answer(main, "Some items were not added", ok: true, dialog => told = true))
                    await page.AddPaths(new[] { big, Path.Combine(from, "not there.txt") });
                Check(told && page.Files.Items.Count == 1, "an item that is not there is said, and the others are added");
                page.CopyMode.IsChecked = true;

                // the picker the page opens: the one Rename and Delete use, and what a deletion refuses can be copied
                string drive = Path.GetPathRoot(root), hint = null, seen = null;
                bool opened = false, offered = false;
                var click = new RoutedEventArgs(Button.ClickEvent);
                var picking = main.Dispatcher.InvokeAsync(async () =>
                {
                    Window dialog = null;
                    for (int i = 0; i < 150 && dialog == null; i++)
                    {
                        dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "Add items to Copy / Move");
                        if (dialog == null) await Task.Delay(20);
                    }
                    if (dialog == null) return;
                    opened = true;
                    try
                    {
                        hint = Children<TextBlock>(dialog).Select(t => t.Text).FirstOrDefault(t => t.Contains("until you"));
                        Children<TextBox>(dialog).Single(box => AutomationProperties.GetName(box) == "File and folder paths").Text = drive;
                        Children<Button>(dialog).Single(b => AutomationProperties.GetName(b) == "Add typed paths").RaiseEvent(click);
                        var add = Children<Button>(dialog).Single(b => ReferenceEquals(b.Style, V.StyleOf("Primary")));
                        for (int i = 0; i < 250 && !(Equals(add.Content, "Add 1 item") && add.IsEnabled); i++) await Task.Delay(20);
                        offered = Equals(add.Content, "Add 1 item") && add.IsEnabled;
                        if (!offered) seen = add.Content + " | " + string.Join(" | ", Children<TextBlock>(dialog).Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text));
                        if (offered) add.RaiseEvent(click);
                        for (int i = 0; i < 250 && dialog.IsVisible; i++) await Task.Delay(20);
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
                Children<Button>(page).Single(b => Equals(b.Content, "Add files or folders…")).RaiseEvent(click);
                await picking;
                for (int i = 0; i < 500 && page.Running; i++) await Task.Delay(20);
                await Idle(main);
                Check(opened && hint != null && hint.Contains("Nothing is copied or moved until you start it."),
                    "Add files or folders… opens the picker for Copy / Move, which says nothing is copied yet (" + hint + ")");
                var names = page.Files.Items.Cast<CopyView.Item>().Select(item => item.Path).ToList();
                Check(offered && names.Count == 2 && names.Contains(drive),
                    "a whole drive typed there, which Delete refuses, is offered and joins the list (" + string.Join(", ", names) + ")" + (seen == null ? "" : " - the picker showed: " + seen));
                page.ClearList.RaiseEvent(click);
                await Idle(main);
                Check(page.Files.Items.Count == 0 && page.EmptyPreview.IsVisible, "Clear list empties the page");

                // "Add to Copy / Move…" on a list of the open scan: the item comes with what the scan knows of it
                var tree = AppState.I.Tree;
                if (tree != null)
                {
                    int folder = tree.Children(tree.Root).First(n => tree.IsAlive(n) && tree.IsDir(n));
                    main.AddToCopy(tree, new[] { folder });
                    await Idle(main);
                    var listed = page.Files.Items.Cast<CopyView.Item>().SingleOrDefault(item => item.Path == tree.GetPath(folder));
                    Check(ReferenceEquals(main.GetView<CopyView>("copy"), page) && listed != null && listed.IsFolder && listed.Bytes == tree.Size[folder] &&
                          listed.Contents.EndsWith(tree.Dirs[folder] == 1 ? "subfolder" : "subfolders"),
                        "a folder of the open scan added from a list arrives with its size and counts (" + listed?.Size + ", " + listed?.Contents + ")");
                    page.ClearList.RaiseEvent(click);
                    await Idle(main);
                }
                else report.Add("NOTE no scan is open, so adding from a list was not tried (pass --demo or --scan)");

                await page.AddPaths(new[] { big, Path.Combine(moved, "note.txt") });
                filters.Names.Text = "big.bin";
                page.MoveMode.IsChecked = true;
                page.To.Text = limited;
                await Press(main, page);
                filters.Names.Clear();
                Check(!File.Exists(big) && File.Exists(Path.Combine(limited, "big.bin")) && File.Exists(Path.Combine(moved, "note.txt")) &&
                    page.Files.Items.Count == 1 && ((CopyView.Item)page.Files.Items[0]).Name == "note.txt",
                    "Move leaves a hidden file in place and on the list");

                // rows leave the list as they do on every page of this kind: Remove from list on a right-click, and Del
                var menu = page.Files.ContextMenu.Items.OfType<MenuItem>().ToList();
                Check(menu.Count == 4 && Equals(menu[3].Header, "Add to ignore list") && Equals(menu[0].Header, "Remove from list") && menu[0].InputGestureText == "Del" &&
                    Equals(menu[1].Header, "Copy path") && menu[1].InputGestureText == "Ctrl+C" &&
                    Equals(menu[2].Header, "Copy as") && menu[2].Items.OfType<MenuItem>().Select(i => i.Header)
                        .SequenceEqual(new object[] { "Quoted paths", "Names only", "Containing folders" }) &&
                    ((MenuItem)menu[2].Items[0]).InputGestureText == "Ctrl+Shift+C",
                    "a row offers Remove from list first, Copy path and all three formats with their keys, and Add to ignore list");
                page.Files.SelectedIndex = 0;
                page.Files.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(page.Files), 0, Key.Delete)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                await Idle(main);
                Check(page.Files.Items.Count == 0 && page.EmptyPreview.IsVisible && File.Exists(Path.Combine(moved, "note.txt")),
                    "Del takes the selected row off the list, and the file stays on the disk");

                var savedRules = Settings.Current.Exclusions;
                string ignore = Path.Combine(moved, "note.txt");
                await page.AddPaths(new[] { ignore });
                page.Files.SelectedIndex = 0;
                menu.Single(m => Equals(m.Header, "Add to ignore list")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Idle(main);
                Check(Settings.Current.Exclusions.Hides(ignore) && page.Files.Items.Count == 0 && File.Exists(ignore),
                    "the ignore command removes a queued file without touching it on disk");
                main.SetExclusions(savedRules);

                // The same file move and folder rules are available without opening the old organizer.
                string source = Path.Combine(root, "sort"), sorted = Path.Combine(root, "sorted");
                Directory.CreateDirectory(source);
                string photo = Path.Combine(source, "photo.jpg"), doc = Path.Combine(source, "note.txt");
                File.WriteAllText(photo, "photo");
                File.WriteAllText(doc, "note");
                var changed = new DateTime(2022, 6, 15, 12, 0, 0, DateTimeKind.Local);
                File.SetLastWriteTime(photo, changed);
                await page.AddPaths(new[] { photo, doc });
                page.SortInto.Choices[1].IsChecked = true;
                page.InPlace.IsChecked = true;
                Check(page.Sorting.IsVisible && !page.To.IsEnabled && !page.Browse.IsEnabled && page.Go.IsEnabled &&
                    page.MoveClash.IsVisible && !page.ClashPicker.IsVisible && Equals(page.Go.Content, "Review move…"),
                    "sorting in the current folders needs no destination and offers only safe name handling");
                bool preview = false;
                using (Answer(main, "Review move", false, w => preview = Children<ListBox>(w).Any(list => list.Items.Count == 2)))
                    await Press(main, page);
                Check(preview && File.Exists(photo) && File.Exists(doc) && page.Files.Items.Count == 2,
                    "the review lists both destinations and Cancel moves nothing");
                using (Answer(main, "Review move", true, null)) await Press(main, page);
                Check(File.Exists(Path.Combine(source, "Images", "photo.jpg")) && File.Exists(Path.Combine(source, "Documents", "note.txt")) &&
                    page.Files.Items.Count == 0, "Move groups files by kind in the current folder");
                page.InPlace.IsChecked = false;
                page.SortInto.Choices[3].IsChecked = true;
                page.KeepFolders.IsChecked = true;
                page.To.Text = sorted;
                await page.AddPaths(new[] { source });
                using (Answer(main, "Review move", true, null)) await Press(main, page);
                Check(File.Exists(Path.Combine(sorted, "Images", "2022", "06", "photo.jpg")) && Directory.Exists(source) &&
                    page.Files.Items.Count == 0, "Move can group a folder's files by year and month and keep relative folders");

                var builder = new TreeBuilder(70010, 1500000, false);
                int rootNode = builder.AddNode(-1, source, NodeFlags.Directory);
                var matches = new List<int>();
                for (int i = 0; i < 70000; i++)
                {
                    var flags = i == 0 || i == 69999 ? NodeFlags.None : NodeFlags.Hidden | NodeFlags.System;
                    int node = builder.AddNode(rootNode, $"entry{i:D5}.txt", flags);
                    builder.Size[node] = builder.Alloc[node] = i + 1;
                    matches.Add(node);
                }
                var scan = FileTree.Build(builder, rootNode, source);
                AppState.I.SetTree(scan);
                main.MoveFiles(scan, matches);
                await Idle(main);
                Check(page.Files.Items.Count == matches.Count && ((CopyView.Item)page.Files.Items[69999]).Name == "entry69999.txt" &&
                    page.To.Text.Length == 0 && page.MoveMode.IsChecked == true && page.SortInto.Choices[0].IsChecked == true,
                    "a move opens every match beyond 50,000 and does not reuse a prior destination or folder rule");
                filters.Names.Text = "entry69999";
                Check(page.Files.Items.Count == 1 && ((CopyView.Item)page.Files.Items[0]).Bytes == 70000,
                    "the queue filters even the last matching file");
                page.Files.SelectedIndex = 0;
                page.Files.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(page.Files), 0, Key.Delete)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                filters.Names.Clear();
                Check(page.Files.Items.Count == 69999 && matches.Count == 70000, "removing a queue item leaves the original results intact");
                page.ClearList.RaiseEvent(click);
                string real = Path.Combine(source, "entry00000.txt");
                File.WriteAllText(real, "entry");
                string last = Path.Combine(source, "entry69999.txt");
                File.WriteAllText(last, "last");
                main.MoveFiles(scan, matches);
                page.SortInto.Choices[4].IsChecked = true;
                page.Pattern.Text = @"Archive\{kind}\{n}";
                page.To.Text = sorted;
                string archive = Path.Combine(sorted, "Archive", "Documents");
                using (Answer(main, "Review move", true, null)) await Press(main, page);
                Check(File.Exists(Path.Combine(archive, "00001", "entry00000.txt")) && !File.Exists(real) &&
                    File.Exists(Path.Combine(archive, "70000", "entry69999.txt")) && !File.Exists(last) &&
                    page.Files.Items.Count == 69998,
                    "a custom pattern numbers across move groups and leaves protected files on the list");
                page.ClearList.RaiseEvent(click);
                AppState.I.SetTree(tree);
                page.CopyMode.IsChecked = true;

                // one look: Rename, Copy / Move and Delete have the same parts wherever they do the same thing
                var parts = new List<string>();
                foreach (string key in new[] { "rename", "copy", "delete" })
                {
                    main.ShowView(key);
                    await Idle(main);
                    var view = main.GetView<FrameworkElement>(key);
                    var add = Children<Button>(view).Where(b => Equals(b.Content, "Add files or folders…")).ToList();
                    var clear = Children<Button>(view).Where(b => Equals(b.Content, "Clear list")).ToList();
                    var filter = Children<UI.Controls.SearchBox>(view).Where(box => Equals(box.Tag, "Filter listed names")).ToList();
                    int hints = Children<TextBlock>(view).Count(t => t.Text == "Drop files or folders here, or paste with Ctrl+V.");
                    parts.Add(add.Count != 1 || clear.Count != 1 || filter.Count != 1 || hints != 1
                        ? $"{key} has {add.Count} Add, {clear.Count} Clear list, {filter.Count} filter, {hints} hint"
                        : $"{add[0].ToolTip} | {add[0].ActualHeight:0} | {filter[0].ToolTip} | {clear[0].ToolTip}");
                }
                Check(parts.Distinct().Count() == 1 && parts[0].Contains(" | "),
                    "Rename, Copy / Move and Delete have the same Add button, filter box, drop hint and Clear list (" + string.Join(" / ", parts.Distinct()) + ")");
                main.ShowView("copy");
                await Idle(main);
            }
            catch (Exception ex) { Check(false, "the check ran through (" + ex.GetType().Name + ": " + ex.Message + ")"); }
            finally
            {
                try { Directory.Delete(root, true); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            report.Add(report.Any(s => s.StartsWith("FAIL")) ? "COPY PAGE FAILED" : "COPY PAGE PASSED");
            File.WriteAllLines(output + ".copy.txt", report);
        }

        static async Task Idle(MainWindow main) => await main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        /// <summary>Presses the page's action and waits until the run it starts is over.</summary>
        static async Task Press(MainWindow main, CopyView page)
        {
            await Idle(main);
            page.Go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 3000 && page.Running; i++) await Task.Delay(20);
            await Idle(main);
        }

        /// <summary>Answers the message window whose title starts with <paramref name="title"/> when it opens.</summary>
        static IDisposable Answer(MainWindow main, string title, bool ok, Action<Window> seen)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            timer.Tick += (s, e) =>
            {
                var dialog = main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title.StartsWith(title));
                if (dialog == null) return;
                timer.Stop();
                seen?.Invoke(dialog);
                Children<Button>(dialog).Single(b => ok ? !b.IsCancel && b.Content is string : b.IsCancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
            return new Stopper(timer);
        }

        sealed class Stopper : IDisposable
        {
            readonly DispatcherTimer _timer;
            internal Stopper(DispatcherTimer timer) => _timer = timer;
            public void Dispose() => _timer.Stop();
        }

        static byte[] Bytes(int size, int seed)
        {
            var data = new byte[size];
            new Random(seed).NextBytes(data);
            return data;
        }

        static bool Same(string a, string b) => File.Exists(b) && OrganizeRun.SameContents(a, b, CancellationToken.None);

        static bool SameTree(string a, string b)
        {
            if (!Directory.Exists(b)) return false;
            var here = Directory.EnumerateFiles(a, "*", SearchOption.AllDirectories).Select(p => p.Substring(a.Length)).ToList();
            var there = Directory.EnumerateFiles(b, "*", SearchOption.AllDirectories).Select(p => p.Substring(b.Length)).ToList();
            return here.Count == there.Count && here.All(name => Same(a + name, b + name));
        }
    }
}
