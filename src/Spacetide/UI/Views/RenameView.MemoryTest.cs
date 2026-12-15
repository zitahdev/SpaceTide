#if TESTS
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
using Spacetide.Core.Rename;

namespace Spacetide.UI.Views
{
    public partial class RenameView
    {
        // Exercise the real page and Clear list button without ever executing a rename. Only counts and
        // process totals go in the report. The page is empty again before the renderer takes its picture.
        async Task CheckListMemory(string folder)
        {
            folder = Path.GetFullPath(folder);
            if (!Directory.Exists(folder)) throw new ArgumentException("Expected a folder to measure.");
            var clock = Stopwatch.StartNew();
            using var process = Process.GetCurrentProcess();
            void Report(string stage)
            {
                process.Refresh();
                const double mib = 1048576;
                RenderReport.Add($"{stage} {clock.ElapsedMilliseconds} ms, {_list.Count} rows, " +
                    $"{GC.GetTotalMemory(false) / mib:F1} MiB managed, {process.PrivateMemorySize64 / mib:F1} MiB private, " +
                    $"{process.WorkingSet64 / mib:F1} MiB resident, {process.PeakWorkingSet64 / mib:F1} MiB peak resident");
            }
            async Task Settle()
            {
                await _lastChange;
                while (_planning || _filtering || _changing > 0) await Task.Delay(20);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }

            await Settle();
            GC.GetTotalMemory(true);
            Report("Baseline");
            var protect = Protect();
            clock.Restart();
            Change((list, ct) =>
            {
                var reads = RenameList.ReadWhole(folder, true, protect.Files, ct);
                var parts = Cli.AddFolderBench.PickAll(reads, out _);
                return Added(list, Array.Empty<string>(), parts, reads, protect.Files, ct, protect.Folders);
            });
            await Settle();
            Report("Loaded");
            if (_list.Count == 0) throw new InvalidOperationException("No rows loaded.");
            var previous = new WeakReference(_list);
            var names = new WeakReference(_list.Name);
            clock.Restart();
            ClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Report("Cleared");
            if (_list.Count != 0) throw new InvalidOperationException("Clear left rows in Rename.");
            await Task.Delay(4000);
            Report("Idle");
            GC.GetTotalMemory(true);
            Report("Collected");
            RenderReport.Add($"Old list alive: {previous.IsAlive}, names alive: {names.IsAlive}");
        }
    }
}
#endif
