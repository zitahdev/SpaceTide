using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    // Each run owns its file, including when two copies of SpaceTide scan at the same time.
    internal sealed class ScanHistory : IDisposable
    {
        static string Folder => AppData.Sub("ScanHistory");
        static readonly object ImportLock = new object();
        static string _initialized;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        BinaryWriter _writer;

        // Pane jobs can start while their history opens or imports older scans. A single worker owns the
        // writer from open to close. Awaiting FinishAsync makes the result readable as soon as the job ends.
        internal sealed class BackgroundRun : IDisposable
        {
            readonly TaskCompletionSource<(string Status, string Detail)> _result =
                new TaskCompletionSource<(string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            readonly Task _written;

            internal BackgroundRun(string kind, string target)
            {
                _written = Task.Run(async () =>
                {
                    using var run = new ScanHistory(kind, target);
                    var result = await _result.Task.ConfigureAwait(false);
                    if (result.Status != null) run.Finish(result.Status, result.Detail);
                });
            }

            internal Task FinishAsync(string status, string detail)
            {
                _result.TrySetResult((status, detail));
                return _written;
            }

            public void Dispose() => _result.TrySetResult(default);
        }

        internal const string Scheduled = "Scheduled scans";

        internal ScanHistory(string kind, string target)
        {
            if (App.Unattended && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SPACETIDE_DATA"))) return;
            // nothing of SpaceTide's own goes on a drive while its deleted files are looked for (AppData.HoldWrites)
            if (AppData.WritesHeld) return;
            try
            {
                IncludeSavedScans();
                var start = DateTime.UtcNow;
                string name = start.ToString("yyyyMMddHHmmssfffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") +
                    (kind == Scheduled ? "-scheduled.run" : ".run");
                _writer = new BinaryWriter(new FileStream(Path.Combine(Folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
                _writer.Write(start.Ticks);
                _writer.Write(kind);
                _writer.Write(target ?? "");
                _writer.Flush();
            }
            catch (Exception ex) when (StorageError(ex)) { App.WriteCrash("start scan history", ex); Dispose(); }
        }

        static bool StorageError(Exception ex) => ex is IOException || ex is UnauthorizedAccessException;

        // Earlier versions kept one result per target. Preserve its recorded time before another scan replaces it.
        static void IncludeSavedScans()
        {
            string folder = Folder;
            lock (ImportLock)
            {
                if (folder == _initialized) return;
                Directory.CreateDirectory(folder);
                string marker = Path.Combine(folder, "saved-scans-imported");
                if (!File.Exists(marker))
                {
                    if (Directory.Exists(AppData.Sub("cache")))
                        foreach (var info in ScanCache.List(removeObsolete: false)) ImportSaved(folder, info);
                    using (File.Open(marker, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite)) { }
                }
                _initialized = folder;
            }
        }

        static void ImportSaved(string folder, ScanCache.Info info)
        {
            var stamp = info.ScannedAt.ToUniversalTime();
            string file = Path.Combine(folder, stamp.ToString("yyyyMMddHHmmssfffffff", CultureInfo.InvariantCulture) +
                "-saved-" + Path.GetFileNameWithoutExtension(info.File) + ".run");
            if (File.Exists(file)) return;
            string staging = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var writer = new BinaryWriter(File.Create(staging)))
                {
                    writer.Write(stamp.Ticks);
                    writer.Write("Earlier saved scan");
                    writer.Write(info.Target);
                    writer.Write(info.Elapsed.Ticks);
                    writer.Write("Saved result");
                    writer.Write(Format.ScanName(info.Method) + ". Last saved result for this location.");
                }
                try { File.Move(staging, file); }
                catch (IOException) when (File.Exists(file)) { } // another instance imported it
            }
            finally { File.Delete(staging); }
        }

        internal void Finish(string status, string detail)
        {
            if (_writer == null) return;
            try
            {
                _writer.Write(_clock.Elapsed.Ticks);
                _writer.Write(status);
                _writer.Write(detail ?? "");
            }
            catch (Exception ex) when (StorageError(ex)) { App.WriteCrash("finish scan history", ex); }
            finally { Dispose(); }
        }

        public void Dispose()
        {
            try { _writer?.Dispose(); }
            catch (Exception ex) when (StorageError(ex)) { App.WriteCrash("save scan history", ex); }
            _writer = null;
        }

        internal static string Summary(FileTree tree)
        {
            var text = new StringBuilder(Format.ScanName(tree.ScanMethod)).Append(". ")
                .AppendFormat("{0:N0} files, {1:N0} folders, {2} on disk", tree.Files[tree.Root], tree.Dirs[tree.Root], Format.Bytes(tree.Alloc[tree.Root]));
            if (tree.DeniedCount > 0) text.AppendFormat(", {0:N0} unreadable", tree.DeniedCount);
            if (tree.MissingParts.Length > 0) text.AppendLine().Append("Unavailable: ").Append(string.Join(", ", tree.MissingParts));
            if (tree.DriveTimes != null)
                foreach (var drive in tree.DriveTimes) text.AppendLine().Append(drive.Drive).Append("  ").Append(Format.Duration(drive.Elapsed));
            foreach (string note in tree.Notes)
                if (note.Contains("checked against the change journal") || note.Contains(" read in full: ")) text.AppendLine().Append(note);
            return text.ToString();
        }

        internal sealed class Entry
        {
            public DateTime Start;
            public TimeSpan? Duration;
            public string Kind, Target, Status, Detail;
        }

        internal static List<Entry> Read(int skip, int take, bool scheduledOnly = false)
        {
            var rows = new List<Entry>();
            IncludeSavedScans();
            foreach (string path in Directory.EnumerateFiles(Folder, scheduledOnly ? "*-scheduled.run" : "*.run").OrderByDescending(s => s, StringComparer.Ordinal).Skip(skip).Take(take))
            {
                bool running = false;
                FileStream Open()
                {
                    try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
                    catch (IOException) { running = true; return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
                }
                using var stream = Open();
                using var reader = new BinaryReader(stream);
                var entry = new Entry();
                try
                {
                    entry.Start = new DateTime(reader.ReadInt64(), DateTimeKind.Utc).ToLocalTime();
                    entry.Kind = reader.ReadString();
                    entry.Target = reader.ReadString();
                    var duration = TimeSpan.FromTicks(reader.ReadInt64());
                    string status = reader.ReadString();
                    entry.Detail = reader.ReadString();
                    entry.Duration = duration;
                    entry.Status = status;
                }
                catch (EndOfStreamException)
                {
                    entry.Status = running ? "Running" : "Interrupted";
                }
                catch (Exception ex) when (ex is IOException || ex is FormatException || ex is ArgumentOutOfRangeException)
                { entry.Status = "Unreadable"; entry.Detail = "This history record is damaged."; }
                rows.Add(entry);
            }
            return rows;
        }
    }
}
