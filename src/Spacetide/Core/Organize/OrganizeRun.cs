using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Organize
{
    /// <summary>
    /// Carries out a plan, exactly as previewed, and writes down every step as it is done so that it can be undone.
    /// <list type="bullet">
    /// <item>Before each step, the file is checked again: still there, the same size, its new name still free.  If
    /// anything changed since the preview, the step is skipped; no name is made up that the preview did not show.</item>
    /// <item>On the same drive a file is renamed in place (MoveFileEx, never replacing anything).</item>
    /// <item>To another drive it is copied under a temporary name (CopyFileEx), compared byte for byte, given its
    /// final name, written to the log, and only then removed from where it was.</item>
    /// </list>
    /// The log is a text file per run in the data folder (organize\); <see cref="Undo"/> puts the files back.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]   // calls into Windows without a per-call permission check: see Native
    public static partial class OrganizeRun
    {
        public sealed class Progress
        {
            public int Done, Failed;
            public long Bytes;                       // copied so far (moves to another drive)
            public volatile string Current = "";
        }

        /// <summary>Tests: copy, compare and remove even on the same drive (the path a move to another drive takes).</summary>
        internal static bool ForceCopyForTests = false;
#if TESTS
        internal static Action AfterCopyForTests, BeforeCopyRecordForTests;
#endif

        public static string LogFolder => Path.Combine(AppData.Dir, "organize");

        /// <summary>Rename and Organize share a history. Two runs can start on the same clock tick, even in separate processes.</summary>
        internal static string NewLogFile(DateTime started) => Path.Combine(LogFolder,
            started.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".log");

        /// <summary>Carries the plan out; returns the log file written (null when nothing was done).</summary>
        public static string Apply(Plan plan, string title, Progress progress, CancellationToken ct)
        {
            if (plan.Problem != null || plan.Order.Count == 0 || ct.IsCancellationRequested) return null;
            return ApplySteps(plan.Order, title, progress, ct);
        }

        // A large result set can feed the next checked group into the same undo journal.
        internal static string ApplySteps(IEnumerable<Step> steps, string title, Progress progress, CancellationToken ct)
        {
            Directory.CreateDirectory(LogFolder);
            string file = NewLogFile(DateTime.Now);
            int written = 0;
            using var staging = new CopyStaging();
            using (var log = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                                              new UTF8Encoding(false)) { AutoFlush = true })
            {
                log.WriteLine("# " + title.Replace('\n', ' '));
                foreach (var st in steps)
                {
                    WorkPause.Point(ct);   // between files: the log is written up to here
                    if (ct.IsCancellationRequested) break;
                    if (st.Status != StepStatus.Ready) continue;
                    progress.Current = st.From.Path;
                    try
                    {
                        bool copy = st.CrossDrive || ForceCopyForTests;
                        string why = Check(st, copy);
                        if (why != null)
                        {
                            Fail(st, why, progress);
                            continue;
                        }
                        void PrepareFolders()
                        {
                            foreach (var d in MakeFolders(Path.GetDirectoryName(st.To)))
                            {
                                RecordFolder(log, d);
                                written++;
                            }
                        }
                        if (!copy)
                        {
                            PrepareFolders();
                            var outcome = Rename.RenameRun.Plain(st.From.Path, st.To, st.From.Size, st.From.Modified, st.From.Created, st.From.FileId,
                                out int err, out var moved);
                            if (outcome == Rename.RenameRun.Outcome.Done)
                            {
                                log.WriteLine(Line("move", st, moved.LastWriteTime, moved.CreationTime, ((long)moved.IndexHigh << 32) | moved.IndexLow));
                                written++;
                                Succeed(st, progress);
                                continue;
                            }
                            if (err != ERROR_NOT_SAME_DEVICE)
                            {
                                Fail(st, Rename.RenameRun.Why(outcome, err), progress);
                                continue;
                            }
                            // A mount point or subst drive can cross volumes even when the preview expected a rename.
                        }
                        string kept = CopyAcross(st, progress, staging, ct, copy ? (Action)PrepareFolders : null, info =>
                        {
                            log.WriteLine(Line("copy", st, info.LastWriteTime, info.CreationTime, ((long)info.IndexHigh << 32) | info.IndexLow));
                            written++;
                        }, out string error);
                        if (error != null)
                        {
                            Fail(st, error, progress);
                            continue;
                        }
                        if (kept != null)
                        {
                            log.WriteLine("retained");
                            st.Note = kept;
                        }
                        Succeed(st, progress);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { Fail(st, ex.Message, progress); }
                }
            }
            if (written == 0)
            {
                try { File.Delete(file); } catch { }
                return null;
            }
            TrimHistory();
            return file;
        }

        /// <summary>Why a step can no longer be done as previewed (null: it can).</summary>
        static string Check(Step st, bool copy)
        {
            var rules = IgnoredPaths.Current;
            if (rules.Hides(st.From.Path) || rules.Hides(st.To)) return IgnoredPaths.Reason;
            if (!copy)
            {
                var fi = new FileInfo(Organizer.Long(st.From.Path));
                if (!fi.Exists) return "it is no longer there";
                const FileAttributes systemFile = FileAttributes.Hidden | FileAttributes.System;
                if ((fi.Attributes & systemFile) == systemFile) return "it is now a hidden system file";
                if ((fi.Attributes & (FileAttributes.Offline | (FileAttributes)Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)) != 0)
                    return "it is now available only in the cloud";
                if (fi.Length != st.From.Size) return "it changed since the preview (its size is different)";
                if (st.From.Modified > 0 && fi.LastWriteTimeUtc.ToFileTimeUtc() != st.From.Modified)
                    return "it changed since the preview (its last write time is different)";
            }
            bool sameFile = string.Equals(st.From.Path, st.To, StringComparison.OrdinalIgnoreCase);
            if (!sameFile && (File.Exists(Organizer.Long(st.To)) || Directory.Exists(Organizer.Long(st.To)))) return "something now has its new name";
            return null;
        }

        static void Succeed(Step st, Progress p)
        {
            st.Status = StepStatus.Done;
            Interlocked.Increment(ref p.Done);
        }

        static void Fail(Step st, string why, Progress p)
        {
            st.Status = StepStatus.Failed;
            st.Note = why;
            Interlocked.Increment(ref p.Failed);
        }

        static string Line(string kind, Step st, long modified, long created, long fileId) =>
            kind + "\t" + st.From.Path + "\t" + st.To + "\t" + st.From.Size + "\t" + modified + "\t" + created + "\t" + fileId;

        /// <summary>Makes the folders a path needs; returns the ones made, outermost first (undo removes them if left empty).</summary>
        static IEnumerable<string> MakeFolders(string dir)
        {
            var missing = new Stack<string>();
            for (string d = dir; !string.IsNullOrEmpty(d) && !Directory.Exists(Organizer.Long(d)); d = Path.GetDirectoryName(d)) missing.Push(d);
            while (missing.Count > 0)
            {
                string d = missing.Pop();
                string path = Organizer.Long(d);
                if (CreateDirectoryW(path, IntPtr.Zero)) yield return d;
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 183 || !Directory.Exists(path)) throw new Win32Exception(error);
                }
            }
        }

        internal static string Message(int err) => new Win32Exception(err).Message.TrimEnd('.');

        /// <summary>
        /// Puts the files of a run back, the last first.  A file is only moved back when it is still where the run put
        /// it, still the same size, and nothing has taken its old place.  A file copied to another drive is copied back
        /// and compared the same way.  Folders the run made are removed if they are empty.
        /// </summary>
        public static int Undo(string file, Progress progress, CancellationToken ct, out List<string> problems)
        {
            if (ct.IsCancellationRequested) { problems = new List<string>(); return 0; }
            if (file.EndsWith(".undone", StringComparison.OrdinalIgnoreCase)) { problems = new List<string>(); return 0; }
            using var journal = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            var lines = new List<string>();
            using (var reader = new StreamReader(journal, Encoding.UTF8, true, 4096, leaveOpen: true))
                for (string line; (line = reader.ReadLine()) != null;) lines.Add(line);
            var restored = new byte[lines.Count];   // 1: a prior undo, 2: restored this time
            for (int i = 1; i < lines.Count; i++)
            {
                if (lines[i] == "retained" && lines[i - 1].StartsWith("copy\t", StringComparison.Ordinal))
                    lines[i - 1] = "kept" + lines[i - 1].Substring(4);
                else if (lines[i].StartsWith("undid\t", StringComparison.Ordinal) &&
                         int.TryParse(lines[i].Substring(6), out int at) && at >= 0 && at < i)
                    restored[at] = 1;
            }
            var folders = new List<string>();
            var all = new List<string>();
            int back = 0;
            // A run of the Rename page - every line a file renamed within its folder - in more than one folder: what
            // was done in one folder does not depend on another, so up to four folders are put back at once, each
            // folder's lines the last first (as the run renamed them: four folders at a time).  Anything else, as
            // ever: line by line, the last first.
            var byFolder = RenamedByFolder(lines, restored);
            if (byFolder != null && byFolder.Count > 1)
                Parallel.ForEach(byFolder, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, mine =>
                {
                    var found = new List<string>();
                    int put = UndoLines(lines, mine.Value, restored, progress, ct, found, folders, mine.Key);
                    lock (all)
                    {
                        all.AddRange(found);
                        back += put;
                    }
                });
            else if (byFolder != null && byFolder.Count == 1)
            {
                var only = byFolder.First();
                back = UndoLines(lines, only.Value, restored, progress, ct, all, folders, only.Key);
            }
            else back = UndoLines(lines, Enumerable.Range(0, lines.Count).Reverse(), restored, progress, ct, all, folders);
            problems = all;
            // Folder records are in reverse order, so children are handled before their parents.
            foreach (var record in folders) RemoveCreatedFolder(record);
            bool complete = problems.Count == 0 && !ct.IsCancellationRequested;
            if (complete && MoveFileExW(Organizer.Long(file), Organizer.Long(Path.ChangeExtension(file, ".undone")), 0))
            {
                journal.Dispose();
                TrimHistory();
                return back;
            }
            // Record completed rows before releasing the journal so a retry only touches the work left.
            if (back > 0)
            {
                journal.Seek(0, SeekOrigin.End);
                using var writer = new StreamWriter(journal, new UTF8Encoding(false), 4096, leaveOpen: true);
                for (int i = 0; i < restored.Length; i++)
                    if (restored[i] == 2) writer.WriteLine("undid\t" + i.ToString(CultureInfo.InvariantCulture));
            }
            journal.Dispose();
            if (complete)
            {
                try { System.IO.File.Move(file, Path.ChangeExtension(file, ".undone")); } catch { }
            }
            TrimHistory();
            return back;
        }

        /// <summary>The lines of a log folder by folder, each folder's the last first - when every line is a file
        /// renamed within its folder; null when the log holds anything else (a move, a copy, a folder made).</summary>
        static Dictionary<string, List<int>> RenamedByFolder(List<string> lines, byte[] restored)
        {
            var groups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string line = lines[i];
                if (restored[i] != 0 || line.Length == 0 || line[0] == '#' || line.StartsWith("undid\t", StringComparison.Ordinal)) continue;
                const int From = 5;    // after "move\t"
                if (!line.StartsWith("move\t", StringComparison.Ordinal) ||
                    line.EndsWith(Rename.RenameRun.DirectoryMarker, StringComparison.Ordinal)) return null;
                int fromEnd = line.IndexOf('\t', From);
                if (fromEnd <= From) return null;
                int to = fromEnd + 1, toEnd = line.IndexOf('\t', to);
                if (toEnd <= to) return null;
                int fromSlash = line.LastIndexOf('\\', fromEnd - 1, fromEnd - From);
                int toSlash = line.LastIndexOf('\\', toEnd - 1, toEnd - to);
                int length = toSlash - to;
                if (length <= 0 || fromSlash - From != length ||
                    string.Compare(line, From, line, to, length, StringComparison.OrdinalIgnoreCase) != 0) return null;
                string dir = line.Substring(to, length == 2 && line[to + 1] == ':' ? 3 : length);
                if (!groups.TryGetValue(dir, out var group)) groups[dir] = group = new List<int>();
                group.Add(i);
            }
            return groups;
        }

        static readonly char[] JournalSeparator = { '\t' };

        /// <summary>Puts back what these lines of a log say was done, in the order given; returns how many files.</summary>
        static int UndoLines(List<string> lines, IEnumerable<int> indexes, byte[] restored, Progress progress,
            CancellationToken ct, List<string> problems, List<string> folders, string sameFolder = null)
        {
            int back = 0;
            using var folder = new Rename.RenameRun.OpenFolder();   // the folder being renamed in (see below), kept open from line to line
            using var staging = new CopyStaging();
            HashSet<string> blockedFolders = null;
            foreach (int index in indexes)
            {
                WorkPause.Point(ct);
                if (ct.IsCancellationRequested) break;
                if (restored[index] != 0) continue;
                string line = lines[index];
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split(JournalSeparator);
                if (parts[0] == "undid" || parts[0] == "retained") continue;
                if (parts[0] == "folder" && parts.Length >= 2) { folders.Add(line); continue; }
                if (parts.Length < 4 || !(parts[0] == "move" || parts[0] == "copy" || parts[0] == "kept"))
                {
                    problems.Add("The undo record at line " + (index + 1) + " could not be read.");
                    continue;
                }
                string from = parts[1], to = parts[2];
                bool directory = parts[0] == "move" && parts.Length > 7 && parts[7] == "directory";
                if (blockedFolders != null && blockedFolders.Any(path => Safety.Holds(path, to)))
                {
                    problems.Add(to + ": its containing folder still needs to be restored");
                    continue;
                }
                if (!long.TryParse(parts[3], out long size) || size < 0)
                {
                    problems.Add(to + ": the undo record has an invalid file size");
                    continue;
                }
                long modified = 0, created = 0, fileId = 0;
                if (parts.Length > 4 && (!long.TryParse(parts[4], out modified) || modified < 0) ||
                    parts.Length > 5 && (!long.TryParse(parts[5], out created) || created < 0) ||
                    parts.Length > 6 && !long.TryParse(parts[6], out fileId))
                {
                    problems.Add(to + ": invalid file identity in the undo record");
                    continue;
                }
                if (fileId == 0 && (created == 0 || !directory && modified == 0))
                {
                    problems.Add(to + ": the undo record cannot verify which item belongs here");
                    continue;
                }
                progress.Current = to;
                // A file renamed within its folder (every line of a Rename page run) gets its name back the way it was
                // given: through the open folder, where one call opens the file by name, compares its size, and
                // renames it without replacing anything - the checks below, with nothing able to change in between.
                string dir = sameFolder;
                if (parts[0] == "move" && dir == null)
                {
                    string candidate = Path.GetDirectoryName(to);
                    if (string.Equals(candidate, Path.GetDirectoryName(from), StringComparison.OrdinalIgnoreCase)) dir = candidate;
                }
                if (directory && dir == null)
                {
                    problems.Add(to + ": a folder rename must stay in its original location");
                    continue;
                }
                if (dir != null)
                {
                    int why = 0;
                    var outcome = directory ? Rename.RenameRun.Outcome.NotThisWay :
                        folder.Rename(dir, Path.GetFileName(to), Path.GetFileName(from), size, modified, created, fileId, out why);
                    if (outcome == Rename.RenameRun.Outcome.NotThisWay)
                        outcome = Rename.RenameRun.Plain(to, from, size, modified, created, fileId, out why, directory);
                    if (outcome == Rename.RenameRun.Outcome.Done)
                    {
                        back++;
                        restored[index] = 2;
                        Interlocked.Increment(ref progress.Done);
                        continue;
                    }
                    problems.Add(outcome == Rename.RenameRun.Outcome.Gone ? to + ": no longer there"
                                   : outcome == Rename.RenameRun.Outcome.Changed ? to + ": changed since or was replaced"
                                   : outcome == Rename.RenameRun.Outcome.Taken ? from + ": something has its old name now"
                                   : to + ": " + Rename.RenameRun.Why(outcome, why));
                    if (directory) (blockedFolders ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(from);
                    continue;
                }
                var now = new FileInfo(Organizer.Long(to));
                if (!now.Exists) { problems.Add(to + ": no longer there"); continue; }
                if (now.Length != size || modified > 0 && now.LastWriteTimeUtc.ToFileTimeUtc() != modified ||
                    created > 0 && now.CreationTimeUtc.ToFileTimeUtc() != created)
                {
                    problems.Add(to + ": changed since or was replaced");
                    continue;
                }
                if (parts[0] == "kept")
                {
                    // the original never left: the copy goes, if it is still the same
                    try
                    {
                        using var keep = new FileStream(Organizer.Long(from), FileMode.Open, FileAccess.Read, FileShare.Read);
                        string copyName = Organizer.Long(to);
                        using var copy = Native.CreateFileW(copyName, DeleteAccess | Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ,
                            IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                        if (copy.IsInvalid || !Organizer.GetFileInformationByHandle(copy, out var info))
                            problems.Add(to + ": the copy could not be held for undo");
                        else if ((fileId != 0 && fileId != (((long)info.IndexHigh << 32) | info.IndexLow)) ||
                                 size != (((long)info.SizeHigh << 32) | info.SizeLow) ||
                                 modified > 0 && info.LastWriteTime != modified || created > 0 && info.CreationTime != created ||
                                 (info.Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
                                 // (a copy on a FAT drive lacks the download mark it was made without)
                                 !SameContents(Organizer.Long(from), copyName, ct, false, true, out _) || !SameContents(copyName, Organizer.Long(from), ct, streamsOnly: true))
                            problems.Add(to + ": the copy and the original are no longer the same - both kept");
                        else if (ScannedDelete.Unlink(copy, (FileAttributes)info.Attributes, out string error))
                        {
                            back++;
                            restored[index] = 2;
                            Interlocked.Increment(ref progress.Done);
                        }
                        else problems.Add(to + ": " + error);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { problems.Add(to + ": " + ex.Message); }
                    continue;
                }
                bool sameFile = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
                if (!sameFile && (System.IO.File.Exists(Organizer.Long(from)) || Directory.Exists(Organizer.Long(from)))) { problems.Add(from + ": something has its old name now"); continue; }
                try
                {
                    foreach (var _ in MakeFolders(Path.GetDirectoryName(from))) { }
                    if (parts[0] == "move")
                    {
                        var outcome = Rename.RenameRun.Plain(to, from, size, modified, created, fileId, out int err);
                        if (outcome == Rename.RenameRun.Outcome.Done)
                        {
                            back++;
                            restored[index] = 2;
                            Interlocked.Increment(ref progress.Done);
                            continue;
                        }
                        if (err != ERROR_NOT_SAME_DEVICE)
                        {
                            problems.Add(to + ": " + Rename.RenameRun.Why(outcome, err));
                            continue;
                        }
                    }
                    var step = new Step { From = new Source { Path = to, Size = size, FileId = fileId, Created = created, Modified = modified }, To = from, CrossDrive = true };
                    string kept = CopyAcross(step, progress, staging, ct, null, null, out string error);
                    if (error != null) problems.Add(to + ": " + error);
                    else
                    {
                        if (kept != null) problems.Add(to + ": " + kept);
                        back++;
                        restored[index] = 2;
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { problems.Add(to + ": " + ex.Message); }
                Interlocked.Increment(ref progress.Done);
            }
            return back;
        }

        // ------------------------------------------------------------------ Windows

        const int ERROR_NOT_SAME_DEVICE = 17;
        const uint DeleteAccess = 0x00010000;
        const uint COPY_FILE_FAIL_IF_EXISTS = 1;
        const uint PROGRESS_CONTINUE = 0, PROGRESS_CANCEL = 1;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CreateDirectoryW(string path, IntPtr security);


        delegate uint CopyProgressRoutine(long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
            uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool MoveFileExW(string existing, string newName, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CopyFileExW(string existing, string newName, CopyProgressRoutine progress, IntPtr data, ref int cancel, uint flags);
    }
}
