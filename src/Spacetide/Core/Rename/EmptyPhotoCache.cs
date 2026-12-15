using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Spacetide.Core.Rename
{
    /// <summary>
    /// Only for a requested full preview. Each entry is 128 bits of SHA-256 over a file's
    /// identity and revision from the folder listing. No file names, locations or tags.
    /// Change the version if the photo reader learns to find more fields.
    /// </summary>
    internal sealed class EmptyPhotoCache
    {
        const int Limit = 65536;
        internal const string FileName = "rename-empty-photos-v1.bin";
        readonly HashSet<(ulong, ulong)> _known = new HashSet<(ulong, ulong)>();
        readonly (ulong, ulong)[] _keys;
        readonly bool[] _empty;

        public EmptyPhotoCache(int count)
        {
            _keys = new (ulong, ulong)[count];
            _empty = new bool[count];
        }

        // Compact both arrays in the same order. Cached misses do not occupy workers,
        // affect numbering or count as pending reads.
        public void Filter(RenameList list, List<int> todo, CancellationToken ct)
        {
            try
            {
                using var file = File.OpenRead(AppData.Sub(FileName));
                if (file.Length <= Limit * 16 && file.Length % 16 == 0)
                {
                    var reader = new BinaryReader(file);
                    for (long left = file.Length / 16; left > 0; left--)
                        _known.Add((reader.ReadUInt64(), reader.ReadUInt64()));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }

            var drives = new uint?[26];
            var fields = new long[7];
            var bytes = new byte[fields.Length * sizeof(long)];
            using var sha = SHA256.Create();
            int keep = 0;
            for (int at = 0; at < todo.Count; at++)
            {
                if ((at & 1023) == 0) ct.ThrowIfCancellationRequested();
                int i = todo[at];
                if (list.FileId[i] != 0 && list.Changed[i] > 0 && list.Created[i] > 0 && list.Modified[i] > 0 &&
                    list.Size[i] > 0 && FileTags.SourceOf(list.Name[i]) == FileTags.Sources.Photo &&
                    (fields[0] = Volume(list.Folders[list.Folder[i]].Path, drives)) != 0)
                {
                    fields[1] = list.FileId[i];
                    fields[2] = list.Size[i];
                    fields[3] = list.Created[i];
                    fields[4] = list.Modified[i];
                    fields[5] = list.Changed[i];
                    fields[6] = FileTags.TypeOf(list.Name[i]) == "jpg" ? 1 : 2;
                    Buffer.BlockCopy(fields, 0, bytes, 0, bytes.Length);
                    byte[] hash = sha.ComputeHash(bytes);
                    var key = (BitConverter.ToUInt64(hash, 0), BitConverter.ToUInt64(hash, 8));
                    if (_known.Contains(key))
                    {
                        list.Tags[i] = FileTags.None;
                        continue;
                    }
                    _keys[keep] = key;
                }
                todo[keep++] = i;
            }
            todo.RemoveRange(keep, todo.Count - keep);
        }

        static uint Volume(string path, uint?[] drives)
        {
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\') return 0;
            int drive = char.ToUpperInvariant(path[0]) - 'A';
            if ((uint)drive >= drives.Length) return 0;
            if (drives[drive] is uint known) return known;
            string root = path.Substring(0, 3);
            var fs = new StringBuilder(32);
            uint result = Native.GetDriveTypeW(root) == 3 &&
                Native.GetVolumeInformationW(root, null, 0, out uint serial, out _, out _, fs, fs.Capacity) &&
                fs.ToString() == "NTFS" ? serial : 0;
            drives[drive] = result;
            return result;
        }

        public void Remember(int position) => _empty[position] = true;

        public void Save()
        {
            int before = _known.Count;
            for (int i = 0; i < _empty.Length; i++)
                if (_empty[i] && _keys[i] != default) _known.Add(_keys[i]);
            if (_known.Count == before || AppData.WritesHeld) return;
            string path = AppData.Sub(FileName);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(AppData.Dir);
                using (var writer = new BinaryWriter(File.Open(temp, FileMode.CreateNew, FileAccess.Write)))
                {
                    int skip = _known.Count - Limit;
                    foreach (var (a, b) in _known)
                    {
                        if (skip-- > 0) continue;
                        writer.Write(a);
                        writer.Write(b);
                    }
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }
}
