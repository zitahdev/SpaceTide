using System;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    public enum ScanMethod { Auto, Mft, Enumerate }

    public sealed class ScanOptions
    {
        public string Path = "C:\\";
        public ScanMethod Method = ScanMethod.Auto;
        public int Threads;                 // 0 = automatic
        public SizeMetric Metric = SizeMetric.OnDisk;
        public int RecentDays = 30;
        /// <summary>Fast scans: keep what a later refresh needs to read only the changed records.</summary>
        public bool KeepRefreshState = true;
        /// <summary>A scan nobody waits for (bringing a shown scan up to date): its threads give way to the window's.</summary>
        public bool Background;
        internal FileTree PreviousSet;
        internal bool UseSavedDriveIndex; // a requested update may use a saved baseline; a forced full scan always reads the drive
        internal string HistoryName;
        internal System.Collections.Generic.Dictionary<string, FileTree> PreviousDrives;
        internal bool LimitToFolder; // snapshot comparisons and cleanup must use exactly the folder selected
        internal bool RequireCompleteListing; // private Delete review cannot proceed with a partial directory listing
    }

    /// <summary>Live counters updated by scanner threads (read by the UI on a timer).</summary>
    public sealed class ScanProgress
    {
        internal volatile LiveRecords Records;
        internal volatile Func<SizeMetric, int, System.Collections.Generic.IDictionary<string, FileTree>, FileTree> FatIndex;
        internal LiveScan Live;
        public long Files;
        public long Dirs;
        public long Bytes;
        public long BytesRead;          // MFT: bytes of the MFT read so far
        public long BytesToRead;        // MFT: total MFT bytes in use
        public int Errors;
        public volatile string Phase = "Starting";
        public volatile string CurrentPath = "";
        public volatile string Method = "";
        /// <summary>Several drives at once: which are still being read, and how far each has got (empty otherwise).</summary>
        public volatile string Drives = "";
        /// <summary>Priority of the scanner's worker threads (set from <see cref="ScanOptions.Background"/>).</summary>
        public System.Threading.ThreadPriority WorkerPriority = System.Threading.ThreadPriority.Normal;
        public readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        /// <summary>The Pause button of the scan this reports on; null where nobody can pause it.  The drives of a
        /// scan of several share one.</summary>
        public WorkPause Pause;
        long _finishedTicks = -1;
        TimeSpan _heldAtStart;

        /// <summary>Waits while the scan is paused.  Called between folders and between reads, never with a folder
        /// open or a lock held; returns at once when the scan is not paused or is being stopped.</summary>
        internal void WaitWhilePaused(CancellationToken ct) => Pause?.Wait(ct);

        internal void RestartClock()
        {
            _heldAtStart = Pause?.Held ?? TimeSpan.Zero;
            Clock.Restart();
        }

        /// <summary>The time since the clock started, without the time the scan was paused.</summary>
        TimeSpan Running => Pause?.Without(Clock.Elapsed, _heldAtStart) ?? Clock.Elapsed;
        internal void FinishDrive() => Interlocked.Exchange(ref _finishedTicks, Running.Ticks);
        internal TimeSpan DriveElapsed
        {
            get
            {
                long ticks = Interlocked.Read(ref _finishedTicks);
                return ticks >= 0 ? TimeSpan.FromTicks(ticks) : Running;
            }
        }

        public double Fraction
        {
            get
            {
                long total = Interlocked.Read(ref BytesToRead);
                if (total <= 0) return -1;
                return Math.Min(1.0, Interlocked.Read(ref BytesRead) / (double)total);
            }
        }
    }

    public class ScanException : Exception
    {
        public ScanException(string message, Exception inner = null) : base(message, inner) { }
    }

    internal sealed class ScanUnavailableException : ScanException
    {
        internal ScanUnavailableException(string message) : base(message) { }

        internal static ScanUnavailableException ForPath(string path) =>
            new ScanUnavailableException("SpaceTide could not read the original location at " + path + ". Check that its drive is connected.");
    }
}
