using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Spacetide.Core
{
    /// <summary>
    /// Where the app keeps what it remembers: settings, the saved last scan of each drive, the growth history and
    /// the background helper's record.  Normally %LOCALAPPDATA%\SpaceTide.  A portable copy - the file portable.txt
    /// beside the program, as the portable zip has it - keeps it in a Data folder beside the program instead.  The
    /// environment variable SPACETIDE_DATA points it anywhere else and wins over both (a scratch folder in tests, so a
    /// test run can never touch the real settings and scans).
    /// </summary>
    public static class AppData
    {
        public const string PortableMarker = "portable.txt", PortableFolder = "Data";

        public static string Dir
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
                if (string.IsNullOrWhiteSpace(custom)) return Portable ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpaceTide");
                try { return Path.GetFullPath(custom.Trim()); }   // C:/a/b shown and used as C:
                catch { return custom.Trim(); }
            }
        }

        /// <summary>The Data folder of a portable copy, or null; looked for once, the first time it is asked.</summary>
        public static string Portable => portable.Value;
        static readonly Lazy<string> portable = new Lazy<string>(() => PortableDir(AppDomain.CurrentDomain.BaseDirectory));

        /// <summary>
        /// The Data folder beside a program in <paramref name="programFolder"/> that has portable.txt beside it, made
        /// if it is not there yet.  Null without portable.txt, and when the folder cannot be made there (a read-only
        /// drive or share): the data then goes to the usual place rather than nowhere.
        /// </summary>
        public static string PortableDir(string programFolder)
        {
            try
            {
                if (string.IsNullOrEmpty(programFolder) || !File.Exists(Path.Combine(programFolder, PortableMarker))) return null;
                string data = Path.Combine(Path.GetFullPath(programFolder), PortableFolder);
                Directory.CreateDirectory(data);
                return data;
            }
            catch { return null; }
        }

        public static string Sub(string name) => Path.Combine(Dir, name);

        // ------------------------------------------------------------------ while deleted files are looked for

        static readonly object holdLock = new object();
        static readonly List<WriteHold> holds = new List<WriteHold>();

        /// <summary>
        /// While SpaceTide looks for deleted files on a drive it writes nothing of its own there: a saved scan, a
        /// snapshot, the run history or the settings would go into the drive's free space, where the deleted files are.
        /// Recover holds the drives it searches from the search until the page lets go of it.  What would have been
        /// saved on a held drive is left unsaved (the next scan makes it again), and the settings are saved once the hold
        /// ends.  Another SpaceTide and the background follower see the hold through a named event, so telling them
        /// writes nothing to any drive either.
        /// </summary>
        public static IDisposable HoldWrites(IEnumerable<string> volumeRoots)
        {
            var hold = new WriteHold(volumeRoots.Select(RootOf).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            lock (holdLock) holds.Add(hold);
            return hold;
        }

        /// <summary>True while the drive holding the data folder is searched for deleted files, by this SpaceTide or another.</summary>
        public static bool WritesHeld => IsHeld(Dir);

        /// <summary>True while the drive holding <paramref name="path"/> is searched for deleted files, by this SpaceTide or another.</summary>
        public static bool IsHeld(string path)
        {
            string root = RootOf(path);
            if (root == null) return false;
            lock (holdLock)
                if (holds.Any(h => h.Roots.Contains(root, StringComparer.OrdinalIgnoreCase))) return true;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(EventName(root), out var held)) return false;
                held.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }   // held by a SpaceTide running as administrator
            catch { return false; }
        }

        /// <summary>True when the data folder is on the drive whose root is <paramref name="volumeRoot"/>.</summary>
        public static bool IsOnDrive(string volumeRoot)
        {
            string root = RootOf(volumeRoot);
            return root != null && string.Equals(root, RootOf(Dir), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Raised (on the thread that let go) when a hold of this SpaceTide ends; what waited may be saved now.</summary>
        public static event Action HoldEnded;

        static string RootOf(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return null;
                string root = VolumeInfo.GetVolumeRoot(Path.GetFullPath(path));
                return string.IsNullOrEmpty(root) ? null : root.TrimEnd('\\').ToUpperInvariant() + "\\";
            }
            catch { return null; }
        }

        /// <summary>The name of the event that says a drive is held: "Local\Spacetide.Recovering.C_" for C:\.</summary>
        internal static string EventName(string root) =>
            @"Local\Spacetide.Recovering." + new string(root.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

        sealed class WriteHold : IDisposable
        {
            internal readonly List<string> Roots;
            readonly List<EventWaitHandle> _events = new List<EventWaitHandle>();
            int _disposed;

            internal WriteHold(List<string> roots)
            {
                Roots = roots;
                foreach (string root in roots)
                    try { _events.Add(new EventWaitHandle(false, EventResetMode.ManualReset, EventName(root))); }
                    catch { }   // another SpaceTide already holds it, under an account this one cannot open: it stays held
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                lock (holdLock) holds.Remove(this);
                foreach (var e in _events) e.Dispose();
                try { HoldEnded?.Invoke(); } catch { }
            }
        }
    }
}
