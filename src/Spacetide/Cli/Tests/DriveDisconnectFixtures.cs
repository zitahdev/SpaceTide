using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI;

namespace Spacetide.Cli
{
    static class DriveDisconnectFixtures
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DefineDosDeviceW(uint flags, string device, string target);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint QueryDosDeviceW(string device, StringBuilder target, int capacity);

        // A private test mapping. Removal matches its exact target, and never ejects any hardware.
        const uint Map = 1 | 8, RemoveExact = Map | 2 | 4;

        public static void Run(string scratch, Action<bool, string> check)
        {
            string letter = null;
            var buffer = new StringBuilder(32768);
            for (char c = 'Z'; c >= 'D'; c--)
                if (QueryDosDeviceW(c + ":", buffer, buffer.Capacity) == 0 && Marshal.GetLastWin32Error() == 2)
                { letter = c + ":"; break; }
            if (letter == null) throw new IOException("The drive-disconnect fixture needs a free drive letter.");
            string original = Path.Combine(scratch, "media"), replacement = Path.Combine(scratch, "other-media");
            string peer = Directory.CreateDirectory(Path.Combine(scratch, "untouched")).FullName;
            File.WriteAllText(Path.Combine(peer, "kept.txt"), "peer");
            foreach (string media in new[] { original, replacement })
            {
                string sub = Directory.CreateDirectory(Path.Combine(media, "selected", "child")).FullName;
                File.WriteAllText(Path.Combine(sub, "sample.txt"), media == original ? "original" : "other");
            }
            string devicePath(string path) => @"\??\" + Core.Duplicates.RawFiles.LongPath(path).Substring(4);
            string first = devicePath(original), other = devicePath(replacement), path = letter + @"\selected";
            string set = ScanSet.Canonical(new[] { path, peer });
            void Attach()
            {
                if (!DefineDosDeviceW(Map, letter, first)) throw new Win32Exception();
            }
            int triggered = 0, error = 0;
            ScanProgress Disconnect(string target, bool swap = false)
            {
                triggered = error = 0;
                var live = new LiveScan(target);
                live.ListedForTest = (listed, _) =>
                {
                    if (listed != path || Interlocked.Exchange(ref triggered, 1) != 0) return;
                    if (!DefineDosDeviceW(RemoveExact, letter, first) || (swap && !DefineDosDeviceW(Map, letter, other)))
                        error = Marshal.GetLastWin32Error();
                };
                return new ScanProgress { Live = live };
            }
            FileTree Manual(string target, ScanProgress progress) => ScanEngine.Scan(
                new ScanOptions { Path = target, Method = ScanMethod.Enumerate, Threads = 1 }, progress, CancellationToken.None);
            BackgroundTasks.CheckResult Scheduled(ScanCache.Info info, ScanProgress progress = null) =>
                BackgroundTasks.CheckWithoutWindow(info, CancellationToken.None, lowPriority: false, progress);
            try
            {
                Attach();
                var deviceError = new LiveScan(path);
                deviceError.DirectoryStatusForTest = (node, status) => node == 0 ? status : unchecked((int)0xC000009D);
                bool stopped = false;
                try { Manual(path, new ScanProgress { Live = deviceError }); }
                catch (ScanUnavailableException) { stopped = true; }
                using (var exclusive = Native.CreateFileW(Path.Combine(path, "child"), Native.FILE_READ_DATA, 0, IntPtr.Zero,
                    Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                    check(stopped && deviceError.For(path).Unavailable && deviceError.For(path).Listing == null && !exclusive.IsInvalid,
                        "a device-disconnected read stops the scan workers and releases the directory handles even if the drive letter still resolves");
                var single = Manual(path, new ScanProgress());
                single.JournalId = 0; // exercise a scheduled full read even when the host has a journal
                ScanCache.Save(single);
                Snapshots.Save(single);
                var complete = Manual(set, new ScanProgress());
                ScanCache.Save(complete);
                Snapshots.Save(complete);
                var one = ScanCache.Find(path);
                var group = ScanCache.Find(set);
                byte[] saved = File.ReadAllBytes(one.File), savedGroup = File.ReadAllBytes(group.File);
                int points = Snapshots.List(path).Count, groupPoints = Snapshots.List(set).Count, peerPoints = Snapshots.List(peer).Count;

                var interrupted = Disconnect(path);
                var result = Scheduled(one, interrupted);
                check(triggered == 1 && error == 0 && result == null && interrupted.Live.For(path).Ready == null &&
                    File.ReadAllBytes(one.File).SequenceEqual(saved) && Snapshots.List(path).Count == points &&
                    ScanHistory.Read(0, 50).Any(e => e.Target == path && e.Status == "Unavailable"),
                    "disconnecting during a scheduled read records Unavailable and preserves the last complete scan and growth history");
                check(Scheduled(one) == null, "a scheduled check can run again with the drive still absent");

                Attach();
                var partial = Disconnect(set);
                var checkedSet = Scheduled(group, partial);
                check(triggered == 1 && error == 0 && checkedSet?.Incomplete == true && partial.Live.For(path).Unavailable &&
                    partial.Live.For(path).Ready == null && partial.Live.For(peer).Ready != null &&
                    Snapshots.List(peer).Count == peerPoints + 1 && Snapshots.List(path).Count == points &&
                    Snapshots.List(set).Count == groupPoints && File.ReadAllBytes(group.File).SequenceEqual(savedGroup),
                    "a scheduled group finishes its other drive and suppresses growth alerts while preserving its complete saved group");

                Attach();
                bool rejected = false;
                var swapped = Disconnect(path, swap: true);
                try { Manual(path, swapped); }
                catch (ScanUnavailableException) { rejected = true; }
                check(triggered == 1 && error == 0 && Directory.Exists(path) && rejected && swapped.Live.For(path).Ready == null,
                    "reassigning the same drive letter during a foreground scan rejects the mixed result even when its path still exists");
                if (!DefineDosDeviceW(RemoveExact, letter, other)) throw new Win32Exception();
                Attach();
                var resumed = Scheduled(group);
                check(resumed?.Incomplete == false && Snapshots.List(set).Count == groupPoints + 1 &&
                    ScanCache.Load(group.File, 30).MissingParts.Length == 0 && Scheduled(one) != null,
                    "the next scheduled scans succeed after reconnecting and record a complete group again");
            }
            finally
            {
                DefineDosDeviceW(RemoveExact, letter, first);
                DefineDosDeviceW(RemoveExact, letter, other);
            }
        }
    }
}
