using System;
using System.Diagnostics;
using System.Threading;

namespace Spacetide.Core
{
    /// <summary>
    /// The Pause button of one running task (a scan, a check, a move, a search...): holds the task where it is, to be
    /// carried on later.  Its workers wait at their next stop between files, folders or reads (<see cref="Wait"/>),
    /// never with a lock held, and what they had already asked of the drive finishes first.  The time it is held is
    /// <see cref="Held"/>, which the task leaves out of its times and rates.
    /// </summary>
    public sealed class WorkPause
    {
        readonly ManualResetEventSlim _running = new ManualResetEventSlim(true);
        readonly Stopwatch _held = new Stopwatch();

        // The Pause of the task the code on this thread works for.  A tool sets it where its work starts (Run), and it
        // goes along with that work to every thread the work starts (Parallel.For, Task.Run, new Thread): so the
        // engines a tool uses wait at their stops (Point) without being handed the Pause through every call.  Scans
        // are handed theirs (ScanProgress.Pause).
        static readonly AsyncLocal<WorkPause> _current = new AsyncLocal<WorkPause>();

        /// <summary>Runs <paramref name="work"/>, on this thread, as the work of the task <paramref name="pause"/>
        /// pauses (null: of none).</summary>
        internal static T Run<T>(WorkPause pause, Func<T> work)
        {
            var before = _current.Value;
            _current.Value = pause;
            try { return work(); }
            finally { _current.Value = before; }
        }

        internal static void Run(WorkPause pause, Action work) => Run(pause, () => { work(); return 0; });

        /// <summary>
        /// A stop between files, folders or items of whatever task this code works for: waits there while that task is
        /// paused.  Called only where nothing is locked; returns when the task is resumed or stopped, so a check of
        /// <paramref name="ct"/> comes right after it.
        /// </summary>
        internal static void Point(CancellationToken ct) => _current.Value?.Wait(ct);

        /// <summary>The Pause of the task this code works for (null: none), for a loop too tight to look it up at every
        /// stop: it calls <see cref="Wait"/> on it instead of <see cref="Point"/>.</summary>
        internal static WorkPause Current => _current.Value;

        /// <summary>Raised on the thread that pauses or resumes, after the change.</summary>
        public event Action Changed;

        public bool Paused => !_running.IsSet;

        /// <summary>All the time the task has been paused so far.</summary>
        public TimeSpan Held { get { lock (_held) return _held.Elapsed; } }

        public void Set(bool paused)
        {
            lock (_held)
            {
                if (paused == Paused) return;
                if (paused)
                {
                    _held.Start();
                    _running.Reset();
                }
                else
                {
                    _running.Set();
                    _held.Stop();
                }
            }
            Changed?.Invoke();
        }

        /// <summary>Waits while the task is paused; returns at once when it is not, or when it is being stopped (the
        /// caller sees the stop at its own check).</summary>
        internal void Wait(CancellationToken ct)
        {
            if (_running.IsSet) return;
            try { _running.Wait(ct); }
            catch (OperationCanceledException) { }
        }

        /// <summary><paramref name="clock"/>'s time without the time paused since <paramref name="heldAtStart"/> (the
        /// two clocks are read a moment apart, so it never comes out below nothing).</summary>
        internal TimeSpan Without(TimeSpan clock, TimeSpan heldAtStart = default)
        {
            var t = clock - (Held - heldAtStart);
            return t > TimeSpan.Zero ? t : TimeSpan.Zero;
        }
    }
}
