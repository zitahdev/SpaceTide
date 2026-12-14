using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Spacetide.Core
{
    /// <summary>One local log per operation. Workers record only completed changes, including the part of a stopped job that ran.</summary>
    internal sealed class FileHistory : IDisposable
    {
        internal const string Deleted = "Deleted permanently", Recycled = "Recycled", Linked = "Hard-linked", Emptied = "Emptied Recycle Bin";
        readonly string _source;
        readonly Action<string> _reportError;
        readonly object _gate = new object();
        StreamWriter _writer;
        long _lastFlush;
        string _error;
        bool _heldBack;
        static string Folder => AppData.Sub("file-history");

        internal FileHistory(string source, Action<string> reportError = null)
        {
            _source = source;
            _reportError = reportError;
        }

        internal void Record(string action, string path, long size = -1, string other = "")
        {
            lock (_gate)
            {
                if (_error != null || _heldBack) return;
                try
                {
                    if (_writer == null)
                    {
                        // nothing of SpaceTide's own goes on a drive while its deleted files are looked for
                        // (AppData.HoldWrites): a run that starts then is left out of the history
                        if (AppData.WritesHeld) { _heldBack = true; return; }
                        Directory.CreateDirectory(Folder);
                        string name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".log";
                        _writer = new StreamWriter(new FileStream(Path.Combine(Folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                        _writer.WriteLine(_source);
                    }
                    _writer.WriteLine(action + "\t" + path + "\t" + size.ToString(CultureInfo.InvariantCulture) + "\t" + other);
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (now - _lastFlush >= System.Diagnostics.Stopwatch.Frequency / 2)
                    {
                        _writer.Flush();
                        _lastFlush = now;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { _error = ex.Message; }
            }
        }

        public void Dispose()
        {
            try { _writer?.Dispose(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { _error = ex.Message; }
            if (_error != null) _reportError?.Invoke(_error);
        }

        internal sealed class Entry
        {
            public string Source, Action, Path, Other;
            public DateTime When;
            public long Size;
            public bool OtherIsKeptCopy;
            public bool Removed => Action == Deleted || Action == Recycled || Action == Emptied;
        }

        // The existing move/rename logs also describe completed changes, including runs from earlier versions.
        internal static List<Entry> Read(string query, bool removedOnly, int skip, int take, CancellationToken ct, TextFilter filter = null)
        {
            var rows = new List<Entry>();
            filter ??= new TextFilter(query, false);
            if (filter.Problem != null) return rows;
            IEnumerable<string> Logs(string folder, string pattern) => Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, pattern) : Enumerable.Empty<string>();
            string organize = Organize.OrganizeRun.LogFolder;
            var runs = Logs(Folder, "*.log").Select(f => (File: f, Legacy: false));
            if (!removedOnly) runs = runs.Concat(Logs(organize, "*.log").Concat(Logs(organize, "*.undone")).Select(f => (f, true)));
            foreach (var run in runs.Select(r => (r.File, r.Legacy, When: File.GetCreationTime(r.File))).OrderByDescending(r => r.When))
            {
                ct.ThrowIfCancellationRequested();
                FileStream stream;
                try { stream = new FileStream(run.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
                catch (FileNotFoundException) { continue; } // renamed by Undo while this was open
                using var reader = new StreamReader(stream);
                string title = reader.ReadLine() ?? "";
                if (run.Legacy)
                {
                    title = title.StartsWith("# ") ? title.Substring(2) : "Move or rename";
                    if (run.File.EndsWith(".undone", StringComparison.OrdinalIgnoreCase)) title += " (undone)";
                }
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    ct.ThrowIfCancellationRequested();
                    var parts = line.Split('\t');
                    if (parts.Length < 4) continue;
                    string action = parts[0], path = parts[1], other = parts[3];
                    if (!long.TryParse(parts[run.Legacy ? 3 : 2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long size)) continue;
                    if (run.Legacy)
                    {
                        other = parts[2];
                        if (action == "kept") action = "Copied";
                        else if (action == "move" || action == "copy") action = "Moved or renamed";
                        else continue;
                    }
                    if (query.Length > 0 && !filter.Matches(path) && !filter.Matches(other) && !filter.Matches(title) && !filter.Matches(line))
                    {
                        if (filter.Problem != null) { rows.Clear(); return rows; }
                        continue;
                    }
                    var item = new Entry { Source = title, When = run.When, Action = action, Path = path, Other = other, Size = size,
                        OtherIsKeptCopy = !run.Legacy && title == "Duplicates" };
                    if (removedOnly && !item.Removed) continue;
                    if (skip > 0) { skip--; continue; }
                    rows.Add(item);
                    if (rows.Count >= take) return rows;
                }
            }
            return rows;
        }
    }
}
