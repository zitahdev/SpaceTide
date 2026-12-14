using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Spacetide.Core.Rename
{
    public sealed partial class RenameList
    {
        RenameFolder[] RebaseFolders(RenamePlan done)
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Count; i++)
                if (IsDirectory(i) && done.State[i] == FileState.Renamed)
                    names[PathOf(i)] = done.NewName[i];
            if (names.Count == 0) return Folders;

            var paths = new FolderPaths((path, parent) => names.TryGetValue(path, out string name) ? name : null);
            var result = new RenameFolder[Folders.Length];
            for (int i = 0; i < result.Length; i++)
            {
                var folder = Folders[i];
                string actual = paths.Resolve(folder.Path);
                result[i] = actual == folder.Path ? folder :
                    new RenameFolder { Path = actual, Name = Path.GetFileName(actual), Others = folder.Others, Why = folder.Why };
            }
            return result;
        }

        /// <summary>Refreshes paths after Undo, including when only part of a directory rename was undone.</summary>
        internal List<FolderRead> ReadCurrent(Func<string, string> protect, CancellationToken ct)
        {
            Dictionary<string, int> moved = null;
            for (int i = 0; i < Count; i++)
                if (Before[i] != null && IsDirectory(i))
                    (moved ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase))[PathOf(i)] = i;
            if (moved == null) return Read(Folders.Select(f => f.Path).ToList(), protect, ct);

            var listed = new Dictionary<string, List<FolderEntry>>(StringComparer.OrdinalIgnoreCase);
            List<FolderEntry> Entries(string path)
            {
                ct.ThrowIfCancellationRequested();
                if (!listed.TryGetValue(path, out var entries)) listed[path] = entries = FolderListing.List(path);
                return entries;
            }
            var paths = new FolderPaths((path, parent) =>
            {
                if (!moved.TryGetValue(path, out int i) || Entries(parent) is not List<FolderEntry> entries) return null;
                foreach (var entry in entries)
                    if (entry.IsFolder && !entry.IsLink &&
                        (FileId[i] != 0 ? FileId[i] == entry.FileId : Created[i] != 0 && Created[i] == entry.Created) &&
                        (NameComparer.Instance.Equals(entry.Name, Name[i]) || NameComparer.Instance.Equals(entry.Name, Before[i])))
                        return entry.Name;
                return null;
            });
            var reads = new List<FolderRead>(Folders.Length);
            foreach (var folder in Folders)
            {
                string path = paths.Resolve(folder.Path);
                reads.Add(new FolderRead { Path = path, PreviousPath = folder.Path, Entries = Entries(path),
                    Why = protect?.Invoke(new RenameFolder { Path = path }.PathOf("x")) });
            }
            return reads;
        }

        sealed class FolderPaths
        {
            readonly Func<string, string, string> _newName;
            readonly Dictionary<string, string> _paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Stack<string> _pending = new Stack<string>();

            internal FolderPaths(Func<string, string, string> newName) { _newName = newName; }

            internal string Resolve(string path)
            {
                string at = path, parent;
                while (!_paths.TryGetValue(at, out parent))
                {
                    string next = Path.GetDirectoryName(at);
                    if (string.IsNullOrEmpty(next)) { parent = at; break; }
                    _pending.Push(at);
                    at = next;
                }
                while (_pending.Count != 0)
                {
                    at = _pending.Pop();
                    string name = _newName(at, parent) ?? Path.GetFileName(at);
                    parent = _paths[at] = parent.EndsWith("\\", StringComparison.Ordinal) ? parent + name : parent + "\\" + name;
                }
                return parent;
            }
        }
    }
}
