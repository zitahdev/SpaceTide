using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Spacetide.Core.Organize
{
    public static partial class OrganizeRun
    {
        internal static volatile int HistoryLimit;   // 0 keeps every run
        static readonly object RetentionLock = new object();

        public sealed class Run
        {
            public string File = "", Title = "";
            public DateTime When;
            public int Files, Folders, Restored;
            public bool Undone, Unavailable;
        }

        static bool IsUndoRecord(string line) => line.StartsWith("move\t", StringComparison.Ordinal) ||
            line.StartsWith("copy\t", StringComparison.Ordinal) || line.StartsWith("kept\t", StringComparison.Ordinal);

        /// <summary>List filenames once. Only the logs on the selected page need to be opened.</summary>
        internal static List<string> HistoryFiles()
        {
            var files = new List<string>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(LogFolder))
                {
                    if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".undone", StringComparison.OrdinalIgnoreCase))
                        files.Add(file);
                }
            }
            catch (DirectoryNotFoundException) { }
            files.Sort(StringComparer.Ordinal);
            files.Reverse();
            return files;
        }

        internal static Run ReadHistoryRun(string file, CancellationToken ct = default)
        {
            var run = new Run { File = file, Title = Path.GetFileNameWithoutExtension(file) };
            run.Undone = file.EndsWith(".undone", StringComparison.OrdinalIgnoreCase);
            bool dated = run.Title.Length >= 23 && DateTime.TryParseExact(run.Title.Substring(0, 23),
                "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture, DateTimeStyles.None, out run.When);
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!dated) run.When = File.GetCreationTime(file);
                using var reader = new StreamReader(stream);
                string title = reader.ReadLine();
                if (title != null && title.StartsWith("# ", StringComparison.Ordinal)) run.Title = title.Substring(2);
                bool hasFoldersToClean = false;
                HashSet<int> restored = null;
                for (int i = 1; ; i++)
                {
                    if ((i & 255) == 1) ct.ThrowIfCancellationRequested();
                    string line = reader.ReadLine();
                    if (line == null) break;
                    if (IsUndoRecord(line))
                    {
                        if (line.EndsWith(Rename.RenameRun.DirectoryMarker, StringComparison.Ordinal)) run.Folders++;
                        else run.Files++;
                    }
                    else if (line.StartsWith("folder\t", StringComparison.Ordinal)) hasFoldersToClean = true;
                    else if (!run.Undone && line.StartsWith("undid\t", StringComparison.Ordinal) &&
                        int.TryParse(line.Substring(6), out int at) && at >= 0 && at < i)
                        (restored ??= new HashSet<int>()).Add(at);
                }
                run.Restored = Math.Min(run.Files + run.Folders, restored?.Count ?? 0);
                run.Unavailable = run.Files + run.Folders == 0 && !hasFoldersToClean;
            }
            catch (IOException) { run.Unavailable = true; }
            catch (UnauthorizedAccessException) { run.Unavailable = true; }
            return run;
        }

        /// <summary>The runs kept, the latest first.</summary>
        public static List<Run> History(int max = 10)
        {
            var runs = new List<Run>();
            try
            {
                var files = HistoryFiles();
                for (int i = 0; i < Math.Min(max, files.Count); i++) runs.Add(ReadHistoryRun(files[i]));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return runs;
        }

        internal static bool TrimHistory()
        {
            if (HistoryLimit == 0) return true;
            lock (RetentionLock)
            {
                int keep = HistoryLimit;
                if (keep == 0) return true;
                if (AppData.WritesHeld) return false;
                bool complete = true;
                try
                {
                    var files = HistoryFiles();
                    files.RemoveAll(file => !IsManagedHistoryName(Path.GetFileNameWithoutExtension(file)));
                    for (int i = files.Count - 1; i >= keep; i--)
                    {
                        string file = files[i];
                        // An exclusive handle keeps Apply or Undo from opening the old journal while it is being removed.
                        using var log = Native.CreateFileW(Organizer.Long(file), DeleteAccess | Native.FILE_READ_ATTRIBUTES, 0,
                            IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                        if (log.IsInvalid || !Organizer.GetFileInformationByHandle(log, out var info) ||
                            (info.Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
                            !ScannedDelete.Unlink(log, (FileAttributes)info.Attributes, out _)) complete = false;
                    }
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                return complete;
            }
        }

        static bool IsManagedHistoryName(string name) => name.Length == 56 && name[23] == '-' &&
            DateTime.TryParseExact(name.Substring(0, 23), "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
            Guid.TryParseExact(name.Substring(24), "N", out _);

        static void RecordFolder(StreamWriter log, string path)
        {
            using var folder = Native.CreateFileW(Organizer.Long(path), Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (!folder.IsInvalid && Organizer.GetFileInformationByHandle(folder, out var info) &&
                (info.Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) == 0)
                log.WriteLine($"folder\t{path}\t{info.VolumeSerialNumber}\t{((long)info.IndexHigh << 32) | info.IndexLow}\t{info.CreationTime}");
        }

        static void RemoveCreatedFolder(string record)
        {
            string[] parts = record.Split(JournalSeparator);
            // Older records only name a path. An empty replacement folder could have that same name.
            if (parts.Length != 5 || !uint.TryParse(parts[2], out uint volume) ||
                !long.TryParse(parts[3], out long id) || id == 0 || !long.TryParse(parts[4], out long created) || created <= 0) return;
            using var folder = Native.CreateFileW(Organizer.Long(parts[1]), DeleteAccess | Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (!folder.IsInvalid && Organizer.GetFileInformationByHandle(folder, out var info) &&
                (info.Attributes & (Native.FILE_ATTRIBUTE_DIRECTORY | Native.FILE_ATTRIBUTE_REPARSE_POINT)) == Native.FILE_ATTRIBUTE_DIRECTORY &&
                info.VolumeSerialNumber == volume && (((long)info.IndexHigh << 32) | info.IndexLow) == id && info.CreationTime == created)
                ScannedDelete.Unlink(folder, (FileAttributes)info.Attributes, out _);   // Windows only removes an empty folder
        }
    }
}
