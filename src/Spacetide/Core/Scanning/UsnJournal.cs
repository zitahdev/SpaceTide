using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Read-only access to an NTFS volume's change journal.  Windows lets every user read it in "unprivileged" form:
    /// file names are withheld, but each record still carries the id of the folder in which something changed - which is
    /// all a refresh needs to know which folders to list again. Scanning only ever reads the journal.
    ///
    /// One property of the journal shapes everything built on it: while a program keeps a file open, Windows records
    /// each kind of change only ONCE, and nothing more until the file is closed.  A log that grows for hours produces
    /// one record.  So besides "folders with changes" this class tracks the files that have a recorded change and no
    /// close yet (<see cref="Changes.OpenFiles"/>); their folders have to be looked at on every refresh.
    /// </summary>
    public static unsafe partial class UsnJournal
    {
        const uint FSCTL_QUERY_USN_JOURNAL = 0x000900f4;
        const uint FSCTL_READ_USN_JOURNAL = 0x000900bb;
        const uint FSCTL_READ_UNPRIVILEGED_USN_JOURNAL = 0x000903ab;
        const int ERROR_JOURNAL_ENTRY_DELETED = 1181;
        const int ERROR_JOURNAL_NOT_ACTIVE = 1179;
        const uint USN_REASON_CLOSE = 0x80000000;
        const string WrappedMessage = "the change journal no longer reaches back to the last scan";

        [StructLayout(LayoutKind.Sequential)]
        struct USN_JOURNAL_DATA
        {
            public ulong UsnJournalID;
            public long FirstUsn, NextUsn, LowestValidUsn, MaxUsn;
            public ulong MaximumSize, AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct READ_USN_JOURNAL_DATA_V0
        {
            public long StartUsn;
            public uint ReasonMask, ReturnOnlyOnClose;
            public ulong Timeout, BytesToWaitFor, UsnJournalID;
        }

        public struct Position
        {
            public ulong JournalId;
            public long Usn;       // where the next record will be written
            public long FirstUsn;  // oldest record still in the journal
            public bool IsValid => JournalId != 0;
        }

        static Microsoft.Win32.SafeHandles.SafeFileHandle OpenVolume(string volumeRoot)
        {
            if (!VolumeInfo.IsLetterRoot(volumeRoot)) return null;   // a drive mounted in a folder: \\.\C: is another drive
            var h = Native.CreateFileW(@"\\.\" + volumeRoot.Substring(0, 2), Native.FILE_TRAVERSE | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            return h.IsInvalid ? null : h;
        }

        /// <summary>The journal's identity and current end, or an invalid position when the volume has no journal.</summary>
        public static Position Query(string volumeRoot) => Query(volumeRoot, out _, out _);

        // Only ERROR_JOURNAL_NOT_ACTIVE means off. Access denied or a disconnected drive is unknown.
        internal static Position Query(string volumeRoot, out bool? active, out long targetBytes)
        {
            active = null;
            targetBytes = 0;
            try
            {
                using (var h = OpenVolume(volumeRoot))
                {
                    if (h == null) return default(Position);
                    USN_JOURNAL_DATA d;
                    if (!Native.DeviceIoControl(h, FSCTL_QUERY_USN_JOURNAL, null, 0, &d, (uint)sizeof(USN_JOURNAL_DATA), out uint read, IntPtr.Zero))
                    {
                        if (Marshal.GetLastWin32Error() == ERROR_JOURNAL_NOT_ACTIVE) active = false;
                        return default(Position);
                    }
                    if (read < sizeof(USN_JOURNAL_DATA)) return default(Position);
                    active = d.UsnJournalID != 0 ? true : (bool?)null;
                    if (active == true && d.MaximumSize <= long.MaxValue) targetBytes = (long)d.MaximumSize;
                    return new Position { JournalId = d.UsnJournalID, Usn = d.NextUsn, FirstUsn = d.FirstUsn };
                }
            }
            catch { return default(Position); }
        }

        public sealed class Changes
        {
            public readonly HashSet<long> Parents = new HashSet<long>(); // ids of folders in which an entry changed
            /// <summary>File id -> folder id of files with a recorded change whose handle has not been closed yet.
            /// Further changes to them are NOT recorded until the close, so their folders must be listed every time.</summary>
            public Dictionary<long, long> OpenFiles = new Dictionary<long, long>();
            public long Records;
            public long StartUsn;         // where reading started
            public Position End;          // journal position taken before reading (save this with the refreshed scan)
            public long OldestTime, NewestTime;
            /// <summary>Ids of the entries themselves that changed (only when asked for).</summary>
            public HashSet<long> Files;
            /// <summary>Position of the first record written at or after the "recent" time that was asked for
            /// (the journal's end when there is none).</summary>
            public long RecentUsn;
        }

        /// <summary>Test hook: pretend the journal has already dropped everything before this position.</summary>
        internal static long TestFloorUsn = 0;          // set by the developer copy's tests only

        /// <summary>
        /// Everything the journal still holds, read at the start of a full scan: the position to refresh from later and
        /// the files that are being written right now.  Returns null when the volume has no usable journal.
        /// </summary>
        public static Changes History(string volumeRoot, Dictionary<long, long> lastUsnByFolder = null, long recentAfter = 0)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var pos = Query(volumeRoot);
                if (!pos.IsValid) return null;
                lastUsnByFolder?.Clear();
                var c = ReadSince(volumeRoot, pos.JournalId, Math.Max(pos.FirstUsn, TestFloorUsn), null, out string why, lastUsnByFolder, recentAfter);
                if (c != null) return c;
                if (why != WrappedMessage) return null; // the oldest records were dropped while reading: try again
            }
            return null;
        }

        /// <summary>
        /// Collects the folders that had changes since <paramref name="since"/>, and updates the set of files that are
        /// open with unrecorded-until-close changes (starting from <paramref name="openBefore"/>).  Returns null (with a
        /// reason) whenever the journal cannot vouch for the whole period: it was recreated, has wrapped past the start
        /// point, or cannot be read.  The caller must then do a full scan.
        /// </summary>
        /// <param name="lastUsnByFolder">Optional: receives, per changed folder, the position of its latest change.</param>
        /// <param name="recentAfter">Optional: a time (UTC file time); <see cref="Changes.RecentUsn"/> is where the records since then begin.</param>
        /// <param name="collectFiles">Also collect the ids of the changed entries themselves (<see cref="Changes.Files"/>).</param>
        public static Changes ReadSince(string volumeRoot, ulong journalId, long since, Dictionary<long, long> openBefore, out string whyNot,
            Dictionary<long, long> lastUsnByFolder = null, long recentAfter = 0, bool collectFiles = false)
        {
            whyNot = null;
            try
            {
                using (var h = OpenVolume(volumeRoot))
                {
                    if (h == null) { whyNot = "the volume could not be opened"; return null; }
                    USN_JOURNAL_DATA d;
                    if (!Native.DeviceIoControl(h, FSCTL_QUERY_USN_JOURNAL, null, 0, &d, (uint)sizeof(USN_JOURNAL_DATA), out uint headerBytes, IntPtr.Zero))
                    {
                        whyNot = "the drive has no change journal";
                        return null;
                    }
                    if (headerBytes < sizeof(USN_JOURNAL_DATA)) { whyNot = "the change journal returned an incomplete header"; return null; }
                    if (d.UsnJournalID != journalId) { whyNot = "the change journal was recreated since the last scan"; return null; }
                    if (since < d.FirstUsn || since < TestFloorUsn) { whyNot = WrappedMessage; return null; }
                    if (since > d.NextUsn) { whyNot = "the change journal position is not valid"; return null; }
                    var c = new Changes { StartUsn = since, End = new Position { JournalId = d.UsnJournalID, Usn = d.NextUsn, FirstUsn = d.FirstUsn }, RecentUsn = d.NextUsn };
                    if (collectFiles) c.Files = new HashSet<long>();
                    bool recentFound = recentAfter == 0;
                    if (openBefore != null) c.OpenFiles = new Dictionary<long, long>(openBefore);
                    var open = c.OpenFiles;
                    if (since == d.NextUsn) return c;

                    const int OutLen = 2 << 20;
                    IntPtr buffer = Marshal.AllocHGlobal(OutLen);
                    try
                    {
                        var input = new READ_USN_JOURNAL_DATA_V0 { StartUsn = since, ReasonMask = 0xFFFFFFFF, UsnJournalID = journalId };
                        uint code = FSCTL_READ_UNPRIVILEGED_USN_JOURNAL;
                        while (input.StartUsn < d.NextUsn)
                        {
                            if (!Native.DeviceIoControl(h, code, &input, (uint)sizeof(READ_USN_JOURNAL_DATA_V0), (void*)buffer, OutLen, out uint got, IntPtr.Zero))
                            {
                                int err = Marshal.GetLastWin32Error();
                                if (err == ERROR_JOURNAL_ENTRY_DELETED) { whyNot = WrappedMessage; return null; }
                                if (code == FSCTL_READ_UNPRIVILEGED_USN_JOURNAL && c.Records == 0)
                                {
                                    code = FSCTL_READ_USN_JOURNAL; // Windows 7, or an administrator: the classic call
                                    continue;
                                }
                                whyNot = "the change journal could not be read (error " + err + ")";
                                return null;
                            }
                            if (got < 8) { whyNot = "the change journal returned an incomplete block"; return null; }
                            byte* p = (byte*)buffer;
                            long next = *(long*)p;
                            uint ofs = 8;
                            while (ofs + 60 <= got)
                            {
                                uint len = *(uint*)(p + ofs);
                                if (len < 60 || len > got - ofs) { whyNot = "the change journal returned an incomplete record"; return null; }
                                if (*(ushort*)(p + ofs + 4) != 2) { whyNot = "the change journal uses a record format this version does not read"; return null; }
                                long usn = *(long*)(p + ofs + 24);
                                if (usn < d.NextUsn)
                                {
                                    long file = *(long*)(p + ofs + 8);
                                    long parent = *(long*)(p + ofs + 16);
                                    if (parent == 0) { whyNot = "the change journal did not say where a change happened"; return null; }
                                    uint reason = *(uint*)(p + ofs + 40);
                                    c.Parents.Add(parent);
                                    if (lastUsnByFolder != null) lastUsnByFolder[parent] = usn;
                                    if ((*(uint*)(p + ofs + 52) & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                                    {
                                        c.Parents.Add(file); // a folder whose own attributes / permissions changed is looked at again as well
                                        if (lastUsnByFolder != null) lastUsnByFolder[file] = usn;
                                    }
                                    else if ((reason & USN_REASON_CLOSE) != 0) open.Remove(file);
                                    else open[file] = parent;
                                    long ts = *(long*)(p + ofs + 32);
                                    c.Files?.Add(file);
                                    if (!recentFound && ts >= recentAfter)
                                    {
                                        recentFound = true;
                                        c.RecentUsn = usn;
                                    }
                                    if (c.OldestTime == 0) c.OldestTime = ts;
                                    c.NewestTime = ts;
                                    c.Records++;
                                }
                                ofs += len;
                            }
                            if (ofs != got || next <= input.StartUsn)
                            {
                                whyNot = "the change journal did not cover the saved scan through the requested position";
                                return null;
                            }
                            input.StartUsn = next;
                        }
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                    return c;
                }
            }
            catch (Exception ex)
            {
                whyNot = "the change journal could not be read (" + ex.Message + ")";
                return null;
            }
        }
    }
}
