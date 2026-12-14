#if TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        async Task<bool> CheckTaskAnimations(string scratch, ToolActivity queued)
        {
            var shortcut = WorkMode.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Task animation…"));
            shortcut.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var settings = GetView("settings");
            using var read = Loading.Begin(settings, "Reading settings", report: false);
            var style = (Style)FindResource("TaskIndicator");
            Control Indicator(DependencyObject parent) => Find<Control>(parent, c => c.Style == style && c.IsVisible);
            double Frame(Control icon, TaskAnimation choice)
            {
                switch (choice)
                {
                    case TaskAnimation.Spinner:
                        return ((RotateTransform)Find<RingGauge>(icon, r => true).RenderTransform).Angle;
                    case TaskAnimation.Chomper:
                        return ((RotateTransform)Find<System.Windows.Shapes.Path>(icon, p => p.RenderTransform is RotateTransform).RenderTransform).Angle;
                    case TaskAnimation.Pulse:
                        return Find<Ellipse>(icon, dot => dot.Name == "First").Opacity;
                    default:
                        return Find<Ellipse>(icon, dot => true).HasAnimatedProperties ? 1 : 0;
                }
            }
            bool ok = true;
            string ini = Path.Combine(App.DataDir, "settings.ini");
            foreach (TaskAnimation choice in Enum.GetValues(typeof(TaskAnimation)))
            {
                Find<RadioButton>(settings, b => b.IsVisible && Equals(b.Content, choice.ToString())).IsChecked = true;
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                var running = ToolActivities.Children.OfType<ToolActivity>().Where(r => !r.Queued).Select(Indicator).ToArray();
                var icons = running.Concat(new[] { Indicator(settings), Indicator(NavDupes) }).ToArray();
                if (running.Length < 2 || icons.Any(i => i == null || Loading.GetAnimation(i) != choice)) return false;
                var frames = icons.Select(i => Frame(i, choice)).ToArray();
                await Task.Delay(145);
                ok &= icons.Select((i, n) => choice == TaskAnimation.Still ? Frame(i, choice) == 0 && frames[n] == 0 :
                    Math.Abs(Frame(i, choice) - frames[n]) > 0.001).All(matches => matches);
                ok &= Indicator(queued) == null && Indicator(NavExplore) == null && AutomationProperties.GetItemStatus(NavExplore) == "1 queued";
                ok &= PageLoadingBar.IsVisible && (choice == TaskAnimation.Still
                    ? (PageLoadingBar.Template.FindName("Unknown", PageLoadingBar) as Border)?.IsVisible == true
                    : (PageLoadingBar.Template.FindName("SweepOffset", PageLoadingBar) as TranslateTransform)?.HasAnimatedProperties == true);
                if (choice != TaskAnimation.Spinner) ok &= Settings.Read(ini).Animation == choice;
                if (choice == TaskAnimation.Chomper) await Capture(Path.Combine(scratch, "task-animation.png"));
            }
            Find<RadioButton>(settings, b => Equals(b.Content, "Spinner")).IsChecked = true;
            var moving = Find<RadioButton>(settings, b => Equals(b.Content, "Moving chomper"));
            moving.IsChecked = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            var runner = PageLoadingBar.Template.FindName("Runner", PageLoadingBar) as ProgressRunner;
            if (!(runner?.Child.RenderTransform is TransformGroup group) || !runner.Travel) return false;
            double x = group.Value.OffsetX;
            await Task.Delay(180);
            ok &= Math.Abs(group.Value.OffsetX - x) > 1 && Settings.Read(ini).ProgressStyle == BarMotion.Chomper;
            await Capture(Path.Combine(scratch, "progress-motion.png"));
            Find<RadioButton>(settings, b => Equals(b.Content, "Blocks")).IsChecked = true;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            ok &= PageLoadingBar.OpacityMask != null && Loading.GetMotion(PageLoadingBar) == BarMotion.Blocks;
            Settings.Current.ProgressStyle = BarMotion.Automatic;
            ApplyTaskAnimation();
            Settings.Current.Save();
            var eta = new ProgressEstimate();
            ok &= eta.Sample(0, 0) == "" && eta.Sample(0.2, 2) == "about 8 s left" &&
                  eta.Sample(0.2, 7) == "" && eta.Sample(0.4, 8, true) == "" &&
                  eta.Sample(0.5, 9) == "" && eta.Sample(0.7, 11, phase: "Next") == "" &&
                  eta.Sample(0.1, 12) == "" && eta.Sample(1, 15) == "";
            string legacy = Path.Combine(scratch, "old-settings.ini");
            File.WriteAllText(legacy, "OneJobAtATime=True");
            ok &= Settings.Read(legacy).Animation == TaskAnimation.Spinner;
            File.AppendAllText(legacy, Environment.NewLine + "TaskAnimation=99");
            return ok && Settings.Read(legacy).Animation == TaskAnimation.Spinner && Settings.Read(ini).Animation == TaskAnimation.Spinner;
        }

        async Task<bool> CheckPaneQueue(string scratch, string files, DuplicatesView dupes)
        {
            var results = new List<string>();
            bool ok = true;
            void Check(string name, bool passed) { results.Add((passed ? "PASS  " : "FAIL  ") + name); ok &= passed; }
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WorkSlot Waiting(string page) => _slots.Single(s => s.Waiting && s.Page == page);
            Button ActionButton(ToolActivity row, string name) => Find<Button>(row, b => b.Content as string == name);
            bool Badge(RadioButton nav, string status)
            {
                nav.ApplyTemplate();
                var badge = (Border)nav.Template.FindName("ActivityBadge", nav);
                return badge.IsVisible && AutomationProperties.GetItemStatus(nav) == status;
            }

            var previousMode = _oneAtATime;
            var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                DismissScanError_Click(this, null);
                ShowView("dupes");
                dupes.SetLocations(files);
                UpdateLayout();
                var idleContent = dupes.FindBtn.Content;
                double width = dupes.FindBtn.ActualWidth;
                SetWorkMode(true);
                using (var blocker = ScheduleWork("about", "Hold duplicate search in queue"))
                {
                    var queued = dupes.RunSearchForTest();
                    UpdateLayout();
                    var runningWidth = dupes.FindBtn.ActualWidth;
                    Check($"Queued search shows Stop at the start button ({width:F2} to {runningWidth:F2} wide)",
                        dupes.FindBtn.IsEnabled && Equals(dupes.FindBtn.Content, "Stop") &&
                        runningWidth == width && dupes.StageText.Text == "Queued");
                    Click(dupes.FindBtn);
                    Check("Stopping the queued search acknowledges the click", !dupes.FindBtn.IsEnabled && Equals(dupes.FindBtn.Content, "Stopping…"));
                    await queued;
                    Check("The search button returns to Find duplicates after a queued stop",
                        dupes.FindBtn.Content == idleContent && dupes.FindBtn.IsEnabled && !_slots.Any(s => s.Page == "dupes"));
                }
                var apps = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dupes.WaitForTest = token => apps.Task;
                var preparing = dupes.RunSearchForTest();
                Click(dupes.FindBtn);
                bool prompt = await Task.WhenAny(preparing, Task.Delay(3000)) == preparing;
                apps.TrySetResult(true);
                await preparing;
                Check("Stop returns control while the installed-app list is still loading", prompt &&
                    dupes.FindBtn.Content == idleContent && dupes.FindBtn.IsEnabled);
                SetWorkMode(previousMode);
                dupes.WaitForTest = token => held.Task;
                var search = dupes.RunSearchForTest();
                dupes.WaitForTest = null;
                ShowView("about");
                SetWorkMode(true);
                string next = Directory.CreateDirectory(Path.Combine(scratch, "next scan")).FullName;
                string extra = Directory.CreateDirectory(Path.Combine(scratch, "extra scan")).FullName;
                var scan = StartRequestedScan(next, ScanMethod.Enumerate);
                var added = StartRequestedScan(extra, ScanMethod.Enumerate);
                using var removed = ScheduleWork("rename", "Rename files");
                using var read = Loading.Begin(GetView("about"), "Reading file details");
                ShowView("settings");
                await Task.Delay(350);
                UpdateLayout();
                var first = Waiting("explore");
                var second = Waiting("home");
                Check("Running and queued footer labels align with their actions",
                    Cli.TextAlignCheck.Find(ToolActivities, "footer").Count == 0);
                Check("Running and queued badges are visible on the section names", Badge(NavDupes, "1 running") &&
                    Badge(NavExplore, "1 queued") && Badge(NavHome, "1 queued") && Badge(NavAbout, "1 running"));
                Check("FIFO positions and controls appear before any queued scan reads a file",
                    ScanFooter.Visibility == Visibility.Collapsed && !scan.IsCompleted && !added.IsCompleted &&
                    Find<TextBlock>(first.Row, t => t.Text.StartsWith("Queued #1")) != null &&
                    Find<TextBlock>(second.Row, t => t.Text.StartsWith("Queued #2")) != null);
                await Capture(Path.Combine(scratch, "queue.png"));
                Check("Selecting each animation changes both running jobs and the preview, keeps queued clocks still, and saves the choice",
                    await CheckTaskAnimations(scratch, first.Row));
                Click(ActivityButton);
                Check("Collapsing the footer preserves the counts and navigation badges", !ToolDetailsHost.IsVisible && ActivityButton.IsVisible && Badge(NavHome, "1 queued"));
                Click(ActivityButton);
                Click(ActionButton(removed.Row, "Remove"));
                Check("Remove skips only the selected job", !await removed.Ready && first.Waiting && second.Waiting);
                Click(ActionButton(second.Row, "Start now"));
                Check("Start now overlaps a separate drive scan with the held duplicate search", !second.Waiting && !search.IsCompleted && first.Waiting);
                await added;
                Check("Independent scan keeps the current pane and produces a browsable result",
                    _current == "settings" && AppState.I.Trees.Values.Any(t => t.FindByPath(extra) >= 0) && first.Waiting);
                SetWorkMode(false);
                Check("Switching to parallel tasks starts waiting work while another job continues", !first.Waiting && !search.IsCompleted);
                await scan;
                Check("A queued foreground scan finishing after navigation keeps the current pane",
                    _current == "settings" && AppState.I.Trees.Values.Any(t => t.FindByPath(next) >= 0));
                held.TrySetResult(true);
                await search;
                read.Dispose();
                Check("Completed scans and page reads clear their section counts", Loading.GetPending(NavDupes) == 0 &&
                    Loading.GetPending(NavExplore) == 0 && Loading.GetPending(NavAbout) == 0);
                SetWorkMode(true);
                using var head = ScheduleWork("about", "First");
                using var middle = ScheduleWork("about", "Second");
                using var tail = ScheduleWork("about", "Third");
                head.Dispose();
                Check("Only the first waiting job starts when the previous job finishes", await middle.Ready && tail.Waiting);
                middle.Dispose();
                Check("The final queued job starts automatically", await tail.Ready);

                tail.Dispose();
                SetWorkMode(false);
                using var edit = ScheduleWork("rename", "Rename files", resource: WorkResource.FileChanges);
                using var undo = ScheduleWork("settings", "Undo move", resource: WorkResource.FileChanges);
                Check("File changes wait for the preceding writer even in parallel mode", undo.Waiting && !ActionButton(undo.Row, "Start now").IsEnabled);
                edit.Dispose();
                Check("The waiting writer starts as soon as the first writer ends", await undo.Ready);
                undo.Dispose();

                using var holdDrive = new ManualResetEventSlim();
                var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Settings.Current.KeepHistory = true;
                Settings.Current.Apply();
                _holdHistoryPartForTest = (t, n, path, taken) =>
                {
                    if (path != next) return;
                    entered.TrySetResult(true);
                    holdDrive.Wait(TimeSpan.FromSeconds(10));
                };
                var foreground = StartScanAsync(ScanSet.Canonical(new[] { next, extra }), forceFull: true);
                _holdHistoryPartForTest = null;
                try
                {
                    bool started = await Task.WhenAny(entered.Task, Task.Delay(5000)) == entered.Task;
                    ShowView("about");
                    string parallel = Directory.CreateDirectory(Path.Combine(scratch, "parallel scan")).FullName;
                    await StartRequestedScan(parallel, ScanMethod.Enumerate);
                    Check("Two drive scans run together and finishing the second keeps the first alive",
                        started && !foreground.IsCompleted && !_scanCts.IsCancellationRequested && _current == "about" &&
                        AppState.I.Trees.Values.Any(t => t.FindByPath(parallel) >= 0));
                }
                finally { holdDrive.Set(); await foreground; }

                int a = 0, b = 0;
                var leftPause = new WorkPause();
                const string cannot = "This check cannot pause.";
                using var left = ShowBusy("dupes", "Verifying duplicates", () => a++, pause: leftPause);
                using var right = ShowBusy("about", "Checking files", () => b++, noPause: cannot);
                ShowView("dupes");
                right.Update(null, 0.5, "5 of 10 files");
                Check("Returning to a pane brings back its own progress card", BusyOverlay.Content == left && left.BusyDetail.Text.Length == 0);
                ShowView("settings");
                var rightRow = ToolActivities.Children.OfType<ToolActivity>().Single(r => r.Page == "about" && !r.Queued);
                var leftRow = ToolActivities.Children.OfType<ToolActivity>().Single(r => r.Page == "dupes" && !r.Queued);
                var stopLeft = ActionButton(leftRow, "Stop");
                var stopRight = ActionButton(rightRow, "Stop");
                var progress = new ScanProgress();
                BeginCheckFooter(AppState.I.Tree, progress, () => { });
                UpdateLayout();
                Rect Bounds(FrameworkElement element) =>
                    element.TransformToAncestor(RootBorder).TransformBounds(new Rect(element.RenderSize));
                Rect pauseAt = Bounds(PauseScan), stopAt = Bounds(StopScan);
                Check("Stop buttons sit before their task labels, in one column, with room between rows",
                    stopAt.Right <= pauseAt.Left && pauseAt.Right < Bounds(ScanTitle).Left &&
                    Bounds(stopLeft).Right < Bounds(ActionButton(leftRow, NavDupes.Content.ToString())).Left &&
                    Bounds(stopRight).Right < Bounds(ActionButton(rightRow, NavAbout.Content.ToString())).Left &&
                    Bounds(stopLeft).Left == stopAt.Left && Bounds(stopRight).Left == stopAt.Left &&
                    Bounds(stopLeft).Top - stopAt.Bottom >= 12 &&
                    Bounds(stopRight).Top - Bounds(stopLeft).Bottom >= 12);
                // every running job has Pause next to Stop, as the card does; the names start in one column
                var pauseLeft = Find<ToggleButton>(leftRow, t => true);
                var pauseRight = Find<ToggleButton>(rightRow, t => true);
                var nameLeft = ActionButton(leftRow, NavDupes.Content.ToString());
                var nameRight = ActionButton(rightRow, NavAbout.Content.ToString());
                double titleAt = Bounds(ScanTitle).Left;
                Check("Every running job in the footer has Pause beside Stop, in the card's column, and the names start where the card's title does",
                    pauseLeft != null && pauseRight != null && pauseLeft.IsVisible && pauseRight.IsVisible &&
                    Bounds(pauseLeft).Left == pauseAt.Left && Bounds(pauseRight).Left == pauseAt.Left &&
                    Math.Abs(Bounds(nameLeft).Left - titleAt) < 0.5 && Math.Abs(Bounds(nameRight).Left - titleAt) < 0.5);
                Check("A job that cannot pause shows its Pause greyed, saying why",
                    !pauseRight.IsEnabled && Equals(pauseRight.ToolTip, cannot) && ToolTipService.GetShowOnDisabled(pauseRight));
                ContentControl PausedBadgeOf(DependencyObject row) => Find<ContentControl>(row, c => c.Style == V.StyleOf("PausedBadge"));
                Rect stopLeftAt = Bounds(stopLeft), nameLeftAt = Bounds(nameLeft);
                pauseLeft.IsChecked = true;
                UpdateLayout();
                Check("Pausing a footer job holds it, says Paused by its name and on its card, and moves nothing",
                    leftPause.Paused && PausedBadgeOf(leftRow).IsVisible && left.BusyPausedBadge.Visibility == Visibility.Visible &&
                    Equals(pauseLeft.Content, "Resume " + NavDupes.Content) && Equals(left.BusyPause.Content, "Resume") &&
                    Bounds(stopLeft) == stopLeftAt && Bounds(nameLeft) == nameLeftAt && Bounds(pauseLeft).Left == pauseAt.Left);
                bool NavMark(string name) => (NavDupes.Template.FindName(name, NavDupes) as FrameworkElement)?.IsVisible == true;
                Check("A paused-only section keeps its count and shows a pause mark without a spinner",
                    Badge(NavDupes, "1 paused") && NavMark("PauseMark") && !NavMark("WorkRing") &&
                    ActivityTotal.Text == "2 running, 1 paused");
                var secondPause = new WorkPause();
                var secondRow = StartActivity("dupes", "Checking another folder", () => { }, secondPause);
                var queuedDupe = AddActivity("dupes", queued: true);
                RefreshActivityCounts();
                Check("Several tasks in a section keep independent states, including a queued task",
                    Badge(NavDupes, "1 running, 1 paused, 1 queued") && NavMark("PauseMark") && NavMark("WorkRing") &&
                    Loading.GetPending(NavDupes) == 3 && ActivityTotal.Text == "3 running, 1 paused, 1 queued");
                await Capture(Path.Combine(scratch, "mixed-section.png"));
                secondPause.Set(true);
                Check("The spinner disappears when the last running task in a section pauses",
                    Badge(NavDupes, "2 paused, 1 queued") && NavMark("PauseMark") && !NavMark("WorkRing"));
                RemoveActivity(secondRow);
                RemoveActivity(queuedDupe);
                await Capture(Path.Combine(scratch, "footer-paused.png"));
                ShowView("dupes");
                await Capture(Path.Combine(scratch, "card-paused.png"));
                ShowView("settings");
                UpdateLayout();
                left.BusyPause.IsChecked = false;
                UpdateLayout();
                Check("Resume on the card carries the job on and clears its row",
                    !leftPause.Paused && !PausedBadgeOf(leftRow).IsVisible && pauseLeft.IsChecked == false);
                await Capture(Path.Combine(scratch, "running-tasks.png"));
                // what the card says, and pausing, never move its buttons
                string title = ScanTitle.Text;
                bool steady = true;
                foreach (string said in new[] { "C:", new string('x', 300), title })
                {
                    ScanTitle.Text = said;
                    PauseScan.IsChecked = !PauseScan.IsChecked;
                    UpdateScanProgress();
                    UpdateLayout();
                    steady &= Bounds(PauseScan) == pauseAt && Bounds(StopScan) == stopAt;
                }
                Check("Pause holds the check and Resume carries it on; neither, nor a short or long title, moves the buttons",
                    steady && progress.Pause.Paused && ScanPausedBadge.IsVisible && ScanPausedMark.IsVisible && !ScanSpinner.IsVisible &&
                    LiveNotice.Text.StartsWith("Paused.") && Equals(PauseScan.Content, "Resume the check"));
                await Capture(Path.Combine(scratch, "running-tasks-paused.png"));
                PauseScan.IsChecked = false;
                Check("Resume carries the check on", !progress.Pause.Paused && Equals(PauseScan.Content, "Pause the check") &&
                    !ScanPausedBadge.IsVisible && !LiveNotice.Text.StartsWith("Paused"));
                EndCheckFooter(progress);
                Click(stopRight);
                left.Dispose();
                ShowView("about");
                Check("Stop and completion in different panes leave the other card intact", a == 0 && b == 1 &&
                    BusyOverlay.Content == right && right.Stopping && right.BusyDetail.Text == "5 of 10 files");
                right.Dispose();
                Check("Returning to idle restores pane input", ViewHost.IsEnabled && BusyOverlay.Visibility == Visibility.Collapsed);
                string organize = Directory.CreateDirectory(Path.Combine(scratch, "organize")).FullName;
                string original = Path.Combine(organize, "notes.txt");
                File.WriteAllText(original, "sample file");
                ShowView("explore");
                using var writer = ScheduleWork("rename", "Renaming", resource: WorkResource.FileChanges);
                _ = Dispatcher.BeginInvoke(new Action(() => OrganizeDialog.ShowFolder(this, organize)));
                Button apply = null;
                Window dialog = null;
                for (int i = 0; i < 150 && apply == null; i++)
                {
                    await Task.Delay(30);
                    dialog = OwnedWindows.OfType<Window>().FirstOrDefault(w => w.Title == "Move and sort files");
                    if (dialog != null) apply = Find<Button>(dialog, b => b.IsEnabled && b.Content is string label && label.StartsWith("Sort 1 file"));
                }
                if (apply == null) dialog?.Close();
                else
                {
                    Click(apply);
                    Click(Find<Button>(dialog, b => b.Content as string == "Continue in background"));
                }
                Check("A queued move releases the dialog and leaves the original file in place", apply != null && !dialog.IsVisible && File.Exists(original));
                ShowView("settings");
                writer.Dispose();
                for (int i = 0; i < 150 && _slots.Any(s => s.Resource == WorkResource.FileChanges); i++) await Task.Delay(30);
                Check("The background move completes in its chosen folder while browsing another pane",
                    _current == "settings" && !File.Exists(original) && Directory.EnumerateFiles(organize, "notes.txt", SearchOption.AllDirectories)
                        .Any(file => File.ReadAllText(file) == "sample file"));

            }
            finally { held.TrySetResult(true); dupes.WaitForTest = null; SetWorkMode(previousMode); }
            File.WriteAllLines(Path.Combine(scratch, "queue-checks.txt"), results);
            return ok;
        }
    }
}
#endif
