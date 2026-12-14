using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Keeps the record of changed folders going for longer than Windows does.
    ///
    /// Windows' change journal has a fixed size (32 MB by default).  On a quiet PC that is days of history; while
    /// something creates and deletes files by the hundred thousand it can be under an hour - and once the journal has
    /// moved past the position a saved scan was made at, that scan can no longer be refreshed, only rescanned.
    ///
    /// The follower is a tiny background process (started with Windows when the user switches it on).  Every few
    /// seconds it reads what is new in the journal and remembers, per drive with a saved scan, WHICH folders changed -
    /// a few bytes per folder.  When the app starts, a refresh takes the folders from this record for the stretch the
    /// journal has already forgotten and from the live journal for the rest.  It needs no administrator rights, reads
    /// nothing but the journal, and writes one small file per drive.
    /// </summary>
    public static class JournalFollower
    {
        const string MutexName = @"Local\Spacetide.Follower";
        const string StopEventName = @"Local\Spacetide.Follower.Stop";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "SpacetideFollower";
        const string Magic = "SCFOLLOW1";
        const int MaxFolders = 3_000_000;

        public sealed class State
        {
            public string VolumeRoot = "";
            public ulong JournalId;
            public long StartUsn;   // everything from here on is covered
            public long EndUsn;     // up to here
            public Dictionary<long, long> Folders = new Dictionary<long, long>();   // folder id -> position of its latest change
            public Dictionary<long, long> OpenFiles = new Dictionary<long, long>(); // files with a change and no close yet
        }

        /// <summary>Test hook: keep the record somewhere else than the user's data folder.</summary>
        internal static string DirOverride = null;      // set by the developer copy's tests only

        // only created when something is written: a refresh that merely looks for a record must leave no trace
        static string Dir => DirOverride ?? AppData.Sub("follow");

        static string FileFor(string volumeRoot) => Path.Combine(Dir, char.ToUpperInvariant(volumeRoot[0]) + ".follow");

        // ------------------------------------------------------------------ state file

        public static void Save(State s)
        {
            // nothing of SpaceTide's own goes on a drive while its deleted files are looked for (AppData.HoldWrites):
            // the record stays in memory and is saved on a later round
            if (DirOverride == null && AppData.WritesHeld) return;
            Directory.CreateDirectory(Dir);
            string file = FileFor(s.VolumeRoot), tmp = file + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = new BinaryWriter(fs, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(s.VolumeRoot);
                w.Write(s.JournalId);
                w.Write(s.StartUsn);
                w.Write(s.EndUsn);
                w.Write(s.Folders.Count);
                foreach (var kv in s.Folders) { w.Write(kv.Key); w.Write(kv.Value); }
                w.Write(s.OpenFiles.Count);
                foreach (var kv in s.OpenFiles) { w.Write(kv.Key); w.Write(kv.Value); }
                w.Write(Magic);
            }
            if (File.Exists(file)) File.Replace(tmp, file, null);
            else File.Move(tmp, file);
        }

        public static State Load(string volumeRoot)
        {
            try
            {
                string file = FileFor(volumeRoot);
                if (!File.Exists(file)) return null;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (r.ReadString() != Magic) return null;
                    var s = new State { VolumeRoot = r.ReadString(), JournalId = r.ReadUInt64(), StartUsn = r.ReadInt64(), EndUsn = r.ReadInt64() };
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxFolders) return null;
                    s.Folders = new Dictionary<long, long>(n);
                    for (int i = 0; i < n; i++) { long k = r.ReadInt64(); s.Folders[k] = r.ReadInt64(); }
                    n = r.ReadInt32();
                    if (n < 0 || n > MaxFolders) return null;
                    for (int i = 0; i < n; i++) { long k = r.ReadInt64(); s.OpenFiles[k] = r.ReadInt64(); }
                    return r.ReadString() == Magic ? s : null; // an incomplete file counts as no record
                }
            }
            catch { return null; }
        }

        public static void Delete(string volumeRoot)
        {
            try { File.Delete(FileFor(volumeRoot)); } catch { }
        }

        /// <summary>How many listings of the saved scans in a row a followed drive must be missing from before its record goes.</summary>
        internal const int ListingsBeforeForgetting = 3;

        /// <summary>
        /// The followed drives whose record can go now: missing from <see cref="ListingsBeforeForgetting"/> listings of the
        /// saved scans in a row.  One listing can miss a saved scan that is being written at that moment, or the whole
        /// folder; the record of such a drive stays, since its next refresh needs it.  <paramref name="missing"/> counts
        /// the listings each drive has been missing from so far, from one call to the next.
        /// </summary>
        internal static List<string> Forgotten(IEnumerable<string> followed, ICollection<string> listed, Dictionary<string, int> missing)
        {
            var gone = new List<string>();
            foreach (string volume in followed)
            {
                if (listed.Contains(volume)) { missing.Remove(volume); continue; }
                int times = (missing.TryGetValue(volume, out int before) ? before : 0) + 1;
                if (times < ListingsBeforeForgetting) missing[volume] = times;
                else { missing.Remove(volume); gone.Add(volume); }
            }
            return gone;
        }

        // ------------------------------------------------------------------ following

        /// <summary>
        /// Folds everything the journal has recorded since the last step into the record.  With no record yet, or when
        /// the journal has moved on further than the record reaches (the follower was not running for a while), the
        /// record starts again from what the journal still holds - and says so through <paramref name="restarted"/>.
        /// Returns null when the drive has no usable journal.
        /// </summary>
        public static State Step(State s, string volumeRoot, out bool restarted)
        {
            restarted = false;
            if (s != null && s.Folders.Count <= MaxFolders)
            {
                var c = UsnJournal.ReadSince(volumeRoot, s.JournalId, s.EndUsn, s.OpenFiles, out _, s.Folders);
                if (c != null)
                {
                    s.EndUsn = c.End.Usn;
                    s.OpenFiles = c.OpenFiles;
                    return s;
                }
            }
            restarted = true;
            var folders = new Dictionary<long, long>();
            var h = UsnJournal.History(volumeRoot, folders);
            if (h == null) return null;
            return new State { VolumeRoot = volumeRoot, JournalId = h.End.JournalId, StartUsn = h.StartUsn, EndUsn = h.End.Usn, Folders = folders, OpenFiles = h.OpenFiles };
        }

        /// <summary>Forgets changes from before <paramref name="usn"/> (every saved scan of the drive is newer than that).</summary>
        public static void Prune(State s, long usn)
        {
            if (usn <= s.StartUsn) return;
            foreach (long k in s.Folders.Where(kv => kv.Value < usn).Select(kv => kv.Key).ToList()) s.Folders.Remove(k);
            s.StartUsn = Math.Min(usn, s.EndUsn);
        }

        /// <summary>
        /// For a refresh whose saved scan is older than the journal reaches: the changed folders since
        /// <paramref name="since"/>, taken from the record up to where it ends and from the live journal after that.
        /// Null (with a reason) when the record does not cover the whole stretch without a gap.
        /// </summary>
        public static UsnJournal.Changes Bridge(string volumeRoot, ulong journalId, long since, out string whyNot)
        {
            whyNot = "the change journal no longer reaches back to the last scan, and no background record covers the gap";
            if (string.IsNullOrEmpty(volumeRoot)) return null;
            var s = Load(volumeRoot);
            if (s == null || s.JournalId != journalId || since < s.StartUsn || since > s.EndUsn) return null;
            var live = UsnJournal.ReadSince(volumeRoot, journalId, s.EndUsn, s.OpenFiles, out string why);
            if (live == null)
            {
                whyNot = "the background record of changes has a gap (" + why + ")";
                return null;
            }
            foreach (var kv in s.Folders)
                if (kv.Value >= since) live.Parents.Add(kv.Key);
            live.StartUsn = since;
            whyNot = null;
            return live;
        }

        // ------------------------------------------------------------------ the background process

        public static bool IsRunning
        {
            get
            {
                try
                {
                    if (!Mutex.TryOpenExisting(MutexName, out Mutex m)) return false;
                    m.Dispose();
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>--follow: runs until asked to stop (or until the user signs out).  Returns the process exit code.</summary>
        public static int Run(int intervalSeconds = 20, int maxCycles = int.MaxValue)
        {
            using (var mutex = new Mutex(true, MutexName, out bool first))
            {
                if (!first) return 0; // already running
                using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName))
                {
                    try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    var states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
                    var lastSave = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                    var missing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    List<ScanCache.Info> saved = null;
                    for (int cycle = 0; cycle < maxCycles; cycle++)
                    {
                        try
                        {
                            bool listedNow = saved == null || cycle % 6 == 0;
                            if (listedNow) saved = ScanCache.List(); // which drives have a saved scan (headers only)
                            var volumes = saved.Where(i => i.JournalId != 0 && i.VolumeRoot.Length >= 2).GroupBy(i => i.VolumeRoot, StringComparer.OrdinalIgnoreCase).ToList();
                            foreach (var g in volumes)
                            {
                                string vol = g.Key;
                                if (!states.TryGetValue(vol, out State s)) s = Load(vol);
                                s = Step(s, vol, out bool restarted);
                                if (s == null) { states.Remove(vol); continue; }
                                states[vol] = s;
                                // nothing older than the oldest saved scan of this drive is ever asked for
                                var positions = g.Where(i => i.JournalId == s.JournalId).Select(i => i.JournalUsn).ToList();
                                if (positions.Count > 0) Prune(s, positions.Min());
                                if (restarted || !lastSave.TryGetValue(vol, out DateTime at) || (DateTime.UtcNow - at).TotalSeconds >= 120)
                                {
                                    Save(s);
                                    lastSave[vol] = DateTime.UtcNow;
                                }
                            }
                            // a drive whose saved scans are gone: its record goes too, once a few listings in a row agree
                            if (listedNow)
                                foreach (string gone in Forgotten(states.Keys.ToList(), new HashSet<string>(volumes.Select(v => v.Key), StringComparer.OrdinalIgnoreCase), missing))
                                {
                                    states.Remove(gone);
                                    Delete(gone);
                                }
                        }
                        catch { /* a drive that went away, a file in use: try again next time */ }
                        if (stop.WaitOne(TimeSpan.FromSeconds(intervalSeconds))) break;
                    }
                    foreach (var s in states.Values)
                        try { Save(s); } catch { }
                }
                return 0;
            }
        }

        /// <summary>
        /// Switches the follower on or off for this user: registers (or removes) its start with Windows, and starts or
        /// stops it now.  Returns a message when something did not work, otherwise null.
        /// </summary>
        public static string SetEnabled(bool on)
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (key == null) return "Could not register the background helper with Windows.";
                    if (on) key.SetValue(RunValue, "\"" + exe + "\" --follow");
                    else key.DeleteValue(RunValue, false);
                }
                if (on)
                {
                    if (!IsRunning) Process.Start(new ProcessStartInfo(exe, "--follow") { UseShellExecute = false, CreateNoWindow = true });
                }
                else if (EventWaitHandle.TryOpenExisting(StopEventName, out EventWaitHandle stop))
                {
                    stop.Set();
                    stop.Dispose();
                }
                return null;
            }
            catch (Exception ex)
            {
                return "The background helper could not be " + (on ? "started" : "stopped") + ": " + ex.Message;
            }
        }
    }
}
