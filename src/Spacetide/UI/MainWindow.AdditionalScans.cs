using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        readonly Dictionary<string, CancellationTokenSource> _additionalScans =
            new Dictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);

        internal bool ScanningDrives(List<VolumeInfo> drives)
        {
            bool OnDrive(string target) => ScanSet.Parts(target).Any(p => drives.Any(v => ScanSet.Contains(v.Root, p)));
            return AppState.I.IsScanning && OnDrive(_scanPath) || _refreshing && OnDrive(_quietTree?.Target ?? AppState.I.Tree?.Target)
                || _additionalScans.Keys.Any(OnDrive);
        }

        // Starting another scan from Overview keeps the first scan browsable. The location picker
        // still changes the scan being browsed. Each additional job owns its progress and results.
        async Task StartRequestedScan(string path, ScanMethod method = ScanMethod.Auto, string folder = null, string selection = null)
        {
            string target = ScanSet.Canonical(path);
            if (string.Equals(ActiveScan?.Target, target, StringComparison.OrdinalIgnoreCase) && _scanCts != null)
            {
                BrowseScan_Click(this, null);
                return;
            }
            if (_additionalScans.ContainsKey(target) || _slots.Any(s => s.Resource == WorkResource.LiveBrowser &&
                string.Equals(s.Key, target, StringComparison.OrdinalIgnoreCase)))
            {
                Toast(Words.Get("This scan is already in the activity list"));
                return;
            }
            if (!_slots.Any(s => s.Resource == WorkResource.LiveBrowser))
            {
                await StartScanAsync(path, method, folder, selection);
                return;
            }

            using var stop = new CancellationTokenSource();
            _additionalScans.Add(target, stop);
            string label = ScanSet.Label(target);
            using var turn = ScheduleWork("home", "Scan " + label, stop.Token, target);
            try
            {
                if (!await turn.Ready || stop.IsCancellationRequested || IsClosed) return;
                var options = Settings.Current.ScanOptionsFor(target, method == ScanMethod.Auto ? (ScanMethod?)null : method);
                options.LimitToFolder = true;
                options.UseSavedDriveIndex = method == ScanMethod.Auto && Settings.Current.ReopenLastScan;
                var progress = new ScanProgress { Live = CreateLiveScan(target, trackFolders: false), Pause = new WorkPause() };
                var row = AddActivity("home", target);
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
                void Stop() { stop.Cancel(); Report(); }
                void Report()
                {
                    double fraction = progress.Fraction;
                    string percent = fraction < 0 ? "" : $" ({fraction:P0})";
                    row.Update($"Scanning {label}{percent}  {progress.Phase}  {Interlocked.Read(ref progress.Files):N0} files",
                        Stop, stop.IsCancellationRequested, fraction, pause: progress.Pause);
                }
                timer.Tick += (s, e) => Report();
                Report();
                RefreshActivityCounts();
                timer.Start();
                try
                {
                    var tree = await Task.Run(() => ScanEngine.Scan(options, progress, stop.Token));
                    if (IsClosed || stop.IsCancellationRequested) return;
                    // Keep results from separate folders on the same volume independently browsable.
                    AppState.I.Trees[tree.Target] = tree;
                    QueueScanHistory(tree, progress.Live);
                    RememberScan(tree);
                    if (tree.IsSet) Settings.Current.RememberSet(tree.Target);
                    RefreshOverview();
                    Toast("Scan ready for " + label);
                }
                finally { timer.Stop(); RemoveActivity(row); }
            }
            catch (OperationCanceledException) { if (!IsClosed) Toast("Scan stopped for " + label); }
            catch (Exception ex) { if (!IsClosed) Dialogs.Error(this, "Could not scan " + label, ex.Message); }
            finally { _additionalScans.Remove(target); }
        }
    }
}
