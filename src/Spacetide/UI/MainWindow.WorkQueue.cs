using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Spacetide.UI.Controls;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        // Admission and release both happen on the dispatcher. Reserve a place before resuming
        // its worker so two completions in the same dispatcher turn cannot both start the next job.
        readonly List<WorkSlot> _slots = new List<WorkSlot>();
        bool _oneAtATime;

        // One scan publishes into the live browser. Confirmed file changes also share a lane
        // so a second tool cannot rename or delete a file while the first tool verifies it.
        internal enum WorkResource { Independent, LiveBrowser, FileChanges }

        internal sealed class WorkSlot : IDisposable
        {
            readonly MainWindow _window;
            internal readonly string Page, Title, Key;
            internal readonly WorkResource Resource;
            internal bool Waiting = true;
            internal ToolActivity Row;
            readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Task<bool> Ready => _ready.Task;
            internal CancellationTokenRegistration Cancellation;

            internal WorkSlot(MainWindow window, string page, string title, string key, WorkResource resource)
            { _window = window; Page = page; Title = title; Key = key; Resource = resource; }

            internal void Admit()
            {
                if (!Waiting) return;
                Waiting = false;
                ClearRow();
                _ready.TrySetResult(true);
            }

            void ClearRow()
            {
                if (Row == null) return;
                _window.ToolActivities.Children.Remove(Row);
                Row = null;
            }

            internal void Remove() { if (Waiting) Dispose(); }

            public void Dispose()
            {
                if (!_window._slots.Remove(this)) return;
                Waiting = false;
                Cancellation.Dispose();
                ClearRow();
                _ready.TrySetResult(false);
                _window.DispatchQueue();
            }
        }

        internal WorkSlot ScheduleWork(string page, string title, CancellationToken token = default, string operation = null, WorkResource resource = WorkResource.Independent)
        {
            var slot = new WorkSlot(this, page, title, operation ?? page, resource);
            _slots.Add(slot);
            if (token.IsCancellationRequested || IsClosed) { slot.Remove(); return slot; }
            // Even a pane's own Stop button must wake a job waiting for its turn.
            if (token.CanBeCanceled)
                slot.Cancellation = token.Register(() =>
                {
                    if (Dispatcher.CheckAccess()) slot.Remove();
                    else Dispatcher.BeginInvoke(new Action(slot.Remove));
                });
            DispatchQueue();
            return slot;
        }

        void DispatchQueue()
        {
            int running = _slots.Count(s => !s.Waiting);
            int position = 0;
            foreach (var slot in _slots)
            {
                if (!slot.Waiting) continue;
                bool available = ResourceAvailable(slot);
                if (!IsClosed && available && (!_oneAtATime || (running == 0 && position == 0)))
                {
                    slot.Admit();
                    running++;
                }
                else
                {
                    slot.Row ??= AddActivity(slot.Page, queued: true);
                    slot.Row.Waiting(slot.Title, ++position, () =>
                    {
                        if (!slot.Waiting || !ResourceAvailable(slot)) return;
                        slot.Admit();
                        DispatchQueue();
                    }, slot.Remove, available ? null : slot.Resource == WorkResource.FileChanges
                        ? Words.Get("Waiting for the current file changes to finish") : Words.Get("Waiting for the current scan to finish"));
                }
            }
            RefreshActivityCounts();
        }

        bool ResourceAvailable(WorkSlot slot) => slot.Resource == WorkResource.Independent ||
            !_slots.Any(other => !other.Waiting && other.Resource == slot.Resource);

        internal void ApplyWorkMode() => SetWorkMode(Settings.Current.OneJobAtATime);

        void SetWorkMode(bool serial)
        {
            _oneAtATime = serial;
            WorkMode.Header = serial ? QueuedTasks.Header : ParallelTasks.Header;
            QueuedTasks.IsChecked = serial;
            ParallelTasks.IsChecked = !serial;
            DispatchQueue();
        }

        void WorkModeChosen(object sender, RoutedEventArgs e)
        {
            Settings.Current.OneJobAtATime = sender == QueuedTasks;
            Settings.Current.Save();
            ApplyWorkMode();
            if (ViewHost.Content is Views.SettingsView settings) settings.Refresh();
        }
    }
}
