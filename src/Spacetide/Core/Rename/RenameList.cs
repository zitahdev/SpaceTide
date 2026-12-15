using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Rename
{
    [Flags]
    public enum FileFlags : byte
    {
        None = 0,
        /// <summary>Not in its folder any more.</summary>
        Gone = 1,
        /// <summary>In a place, or of a kind (a hidden file Windows uses), that is never renamed.</summary>
        Protected = 2,
        /// <summary>Only in the cloud: what it says of itself is not read, as reading it would download it.</summary>
        CloudOnly = 4,
        /// <summary>The size and last write time still belong to the scan that supplied this row.</summary>
        FromScan = 8,
        /// <summary>The folder itself was selected as a rename target.</summary>
        Directory = 16,
        /// <summary>The submitted path may be a file or folder. Its type is settled by the initial listing.</summary>
        TypeFromDisk = 32,
    }

    /// <summary>One folder with files to rename in it, as it was last read from the disk.</summary>
    public sealed class RenameFolder
    {
        /// <summary>The whole path, as <see cref="System.IO.Path.GetDirectoryName(string)"/> gives it ("C:\Photos"; a drive is "C:\").</summary>
        public string Path = "";
        /// <summary>Its own name, for {folder}.</summary>
        public string Name = "";
        /// <summary>What else is in it - every file and folder that is not in the list - in any case: these names are taken.</summary>
        public NameSet Others = NameSet.None;
        /// <summary>Why nothing in it is renamed (a protected place, or it cannot be read); null when its files can be.</summary>
        public string Why;

        public string PathOf(string name) => Path.EndsWith("\\") ? Path + name : Path + "\\" + name;
    }

    /// <summary>A folder as just read from the disk, to bring a list up to date with (<see cref="RenameList.Read"/>).</summary>
    public sealed class FolderRead
    {
        public string Path = "";
        internal string PreviousPath;
        /// <summary>Null: not there, or it may not be read.</summary>
        public List<FolderEntry> Entries;
        /// <summary>Why nothing in it may be renamed (a protected place); null when its files may be.</summary>
        public string Why;
    }

    /// <summary>
    /// What a folder, as it was just read, gives a list: every file in it, and those of its entries that join as
    /// rows of their own - the folders in it, or files picked one by one - named by their place in the read, so no
    /// path is put together for a row and taken apart again
    /// (<see cref="RenameList.With(IList{FolderPicks}, int, IList{FolderRead}, Func{string, string}, Func{string, string}, CancellationToken)"/>).
    /// </summary>
    public struct FolderPicks
    {
        public FolderRead Read;
        /// <summary>Every file of the folder is added.</summary>
        public bool AllFiles;
        /// <summary>Which of the read's <see cref="FolderRead.Entries"/> join as rows of their own, first to last; null: none.</summary>
        public int[] Entries;
    }

    /// <summary>
    /// The files of the Rename page: one set of arrays, a file per index, no object per file - so a few hundred
    /// thousand cost little, and the rules can run over them on all cores.  A list never changes once made: adding,
    /// removing, sorting and reading the disk again each give a new one, so a preview being worked out on another
    /// thread always sees one consistent list.
    /// </summary>
    public sealed partial class RenameList
    {
        public static readonly RenameList Empty = new RenameList(0);

        public readonly int Count;
        /// <summary>The name with its extension, as it is on the disk now.</summary>
        public readonly string[] Name;
        /// <summary>The folder it is in: an index into <see cref="Folders"/>.</summary>
        public readonly int[] Folder;
        public readonly long[] Size, Modified, Created, FileId;
        // NTFS change time also advances when an editor restores the last-write time.
        // Zero for links, which can point to different content without changing themselves.
        internal readonly long[] Changed;
        public readonly FileFlags[] Flags;
        /// <summary>The name it had before the last run renamed it (null: it was not): were that run undone, this is its name again.</summary>
        public readonly string[] Before;
        /// <summary>
        /// What each file says of itself (<see cref="FileTags"/>), read the first time a rule asks for it
        /// (<see cref="ReadTags"/>) - null until then.  The one part of a list that is filled in after it is made: each
        /// entry once, from nothing to the file's tags, so a plan on another thread sees an entry either read or not.
        /// A list made from this one keeps what was read of a file whose size and last change are the same.
        /// </summary>
        public readonly FileTags[] Tags;
        public RenameFolder[] Folders = new RenameFolder[0];

        RenameList(int count)
        {
            Count = count;
            Name = new string[count];
            Folder = new int[count];
            Size = new long[count];
            Modified = new long[count];
            Created = new long[count];
            FileId = new long[count];
            Changed = new long[count];
            Flags = new FileFlags[count];
            Before = new string[count];
            Tags = new FileTags[count];
        }

        public string PathOf(int i) => Folders[Folder[i]].PathOf(Name[i]);
        public bool IsDirectory(int i) => (Flags[i] & FileFlags.Directory) != 0;

        int[] _hashes;

        /// <summary>The hash of every name as it compares (in any case), worked out once for the list: every plan made
        /// of it - one per key pressed in a rule - looks the names up by these.</summary>
        internal int[] Hashes()
        {
            var hashes = _hashes;
            if (hashes != null) return hashes;
            hashes = new int[Count];
            var names = Name;
            if (Count < 20000)
                for (int i = 0; i < hashes.Length; i++) hashes[i] = NameComparer.Hash(names[i]);
            else Parallel.For(0, Count, i => hashes[i] = NameComparer.Hash(names[i]));
            return _hashes = hashes;   // (made twice at worst, by two plans at once: the same either way)
        }

        void CopyTo(int from, RenameList to, int at)
        {
            to.Name[at] = Name[from];
            to.Folder[at] = Folder[from];
            to.Size[at] = Size[from];
            to.Modified[at] = Modified[from];
            to.Created[at] = Created[from];
            to.FileId[at] = FileId[from];
            to.Changed[at] = Changed[from];
            to.Flags[at] = Flags[from];
            to.Before[at] = Before[from];
            to.Tags[at] = Tags[from];
        }

        // ------------------------------------------------------------------ what the files say of themselves

        /// <summary>How many files still have to be read for what they say of themselves (files that are gone are not).</summary>
        public int TagsToRead()
        {
            int n = 0;
            for (int i = 0; i < Count; i++)
                if (Tags[i] == null && (Flags[i] & (FileFlags.Gone | FileFlags.Directory)) == 0) n++;
            return n;
        }

        /// <summary>
        /// Reads what every file not read yet says of itself, several at a time.  A file of a kind that keeps no such
        /// notes is not opened, and one only in the cloud is not read (it would be downloaded).  <paramref name="done"/>
        /// is told how many have been read, now and then, from the threads that read them.
        /// </summary>
        public void ReadTags(CancellationToken ct = default(CancellationToken), Action<int> done = null) =>
            ReadTags(ct, null, null, done);

        internal void ReadTags(CancellationToken ct, FileState[] state, RenamePlan.TagPreview preview, Action<int> done = null)
        {
            var todo = new List<int>();
            // A full tag read primes all supported types. A live preview can leave unrelated
            // types unread until a rule asks for them. Never cache those as missing.
            var sources = preview?.Sources ?? FileTags.Sources.All;
            int sample = preview?.SampleSize ?? 0;
            for (int i = 0; i < Count; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                if ((Tags[i] != null && sample == 0 && i != preview?.First) || (state != null && state[i] != FileState.Ready) ||
                    (Flags[i] & (FileFlags.Gone | FileFlags.Directory)) != 0) continue;
                if ((Flags[i] & FileFlags.CloudOnly) != 0) Tags[i] = FileTags.InCloud;
                else
                {
                    var source = FileTags.SourceOf(Name[i]);
                    if (source == FileTags.Sources.None) Tags[i] = FileTags.None;
                    else if ((sources & source) != 0)
                    {
                        // Count cached entries too. Editing a template must not open another
                        // batch on every keystroke. A click can request one other example.
                        bool inSample = sample > 0 && i >= preview.PageStart;
                        if (inSample) sample--;
                        if (inSample || (preview?.SampleSize > 0 && i == preview.First)) preview.Sampled++;
                        if (Tags[i] != null) continue;
                        if (preview?.SampleSize > 0 && !inSample && i != preview.First)
                        {
                            state[i] = FileState.Pending;
                            preview.Pending++;
                        }
                        else todo.Add(i);
                    }
                }
            }
            bool photoBatch = preview != null && (sources & FileTags.Sources.Photo) != 0;
            bool rotating = photoBatch && todo.Count >= 512 && OnOneHardDisk(todo);
            EmptyPhotoCache cache = null;
            // On SSDs the cost of opening and hashing a cache exceeds a few hundred short reads.
            if (photoBatch && preview.PhotoCacheMinimum is int minimum && (rotating || todo.Count >= minimum))
            {
                cache = new EmptyPhotoCache(todo.Count);
                cache.Filter(this, todo, ct);
            }
            if (todo.Count == 0)
            {
                if (done != null) done(0);
                return;
            }
            int start = 0;
            if (preview != null)
            {
                start = todo.BinarySearch(preview.First);
                if (start < 0) start = ~start;
                if (start == todo.Count) start = 0;
                preview.Total = todo.Count;
            }
            // Take adjacent files together, starting at the page in view. Static partitions
            // would send a spinning disk to widely separated folders for every group of reads.
            int next = -1, read = 0;
            void Worker(int worker)
            {
                int position;
                while ((position = Interlocked.Increment(ref next)) < todo.Count)
                {
                    ct.ThrowIfCancellationRequested();
                    int at = position + start;
                    if (at >= todo.Count) at -= todo.Count;
                    int i = todo[at];
                    Tags[i] = FileTags.Read(PathOf(i), Size[i], out bool empty);
                    if (empty) cache?.Remember(at);
                    if (preview != null)
                    {
                        Interlocked.Increment(ref preview.Read);
                        if (position == 0) preview.FirstRead(i);
                    }
                    if (done != null)
                    {
                        int now = Interlocked.Increment(ref read);
                        if ((now & 63) == 0) done(now);
                    }
                }
            }
            int workers = Math.Min(todo.Count, Math.Min(8, Environment.ProcessorCount));
            // A hard disk can reorder a queue of short header reads to catch sectors as they pass.
            // Keep the list order and the smaller pool for samples, mixed drives, shares and SSDs.
            if (rotating && todo.Count >= 256 && sources == (FileTags.Sources.Photo | FileTags.Sources.Video))
                workers = 32;
            if (workers == 1) Worker(0);
            else Parallel.For(0, workers, new ParallelOptions { CancellationToken = ct }, Worker);
            cache?.Save();
            done?.Invoke(read);
        }

        bool OnOneHardDisk(List<int> files)
        {
            string first = Folders[Folder[files[0]]].Path;
            if (first.Length < 3 || first[1] != ':' || first[2] != '\\') return false;
            string root = first.Substring(0, 3);
            if (Native.GetDriveTypeW(root) != 3) return false;
            foreach (int i in files)
                if (!Folders[Folder[i]].Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            return VolumeInfo.Query(root).SeekPenalty == true;
        }

        // ------------------------------------------------------------------ reading the disk

        /// <summary>
        /// Lists these folders, several at a time: what is in each, and whether its files may be renamed at all
        /// (<paramref name="isProtected"/> answers for a file's whole path; null when it may). Only rules using
        /// embedded details need to open individual files for the preview.
        /// </summary>
        public static List<FolderRead> Read(IList<string> folders, Func<string, string> isProtected, CancellationToken ct)
        {
            var reads = new FolderRead[folders.Count];
            void One(int i)
            {
                ct.ThrowIfCancellationRequested();
                reads[i] = new FolderRead { Path = folders[i], Entries = FolderListing.List(folders[i]), Why = isProtected?.Invoke(new RenameFolder { Path = folders[i] }.PathOf("x")) };
            }
            if (folders.Count < 4)
                for (int i = 0; i < folders.Count; i++) One(i);
            else Parallel.For(0, folders.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct }, One);
            return reads.ToList();
        }

        /// <summary>
        /// A folder's files as they are on the disk, with those of its sub folders if asked: every folder read, to be
        /// added with <see cref="With(IList{FolderRead}, bool, Func{string, string}, int)"/>.  Folders that are links
        /// are not gone into, and Windows' hidden system folders are left out.  Stops once <paramref name="max"/>
        /// files are found (<paramref name="more"/> then says so).
        /// </summary>
        public static List<FolderRead> ReadTree(string folder, bool subfolders, Func<string, string> isProtected, int max, out bool more, CancellationToken ct)
        {
            more = false;
            var reads = new List<FolderRead>();
            var todo = new Stack<string>();
            todo.Push(folder.Length > 3 ? folder.TrimEnd('\\') : folder);
            int files = 0;
            while (todo.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (files >= max)
                {
                    more = true;
                    break;
                }
                var r = Read(new[] { todo.Pop() }, isProtected, ct)[0];
                if (r.Entries == null) continue;
                reads.Add(r);
                var at = new RenameFolder { Path = r.Path };
                var below = new List<string>();
                foreach (var e in r.Entries)
                {
                    if (!e.IsFolder) files++;
                    else if (subfolders && !e.IsLink && !e.IsHiddenSystem) below.Add(e.Name);
                }
                // the folder's own files first, then its sub folders in File Explorer's order
                below.Sort(Organize.Organizer.LogicalComparer.Instance);
                for (int k = below.Count - 1; k >= 0; k--) todo.Push(at.PathOf(below[k]));
            }
            return reads;
        }

        /// <summary>
        /// A folder with everything below it, as <see cref="ReadTree"/> gives it with no limit, for a tree of any
        /// size: the folders of one depth are listed several at a time.  The result is in the same order - a folder,
        /// then each of its sub folders with all below it, in File Explorer's order - so files join the list as they
        /// did.  <paramref name="found"/> hears how many entries each depth held, as it is read.
        /// </summary>
        public static List<FolderRead> ReadWhole(string folder, bool subfolders, Func<string, string> isProtected, CancellationToken ct, Action<int> found = null)
        {
            var reads = new List<FolderRead>();
            var firstBelow = new List<int>();   // where each folder's sub folders are in the list, and how many
            var countBelow = new List<int>();
            var level = new List<string> { folder.Length > 3 ? folder.TrimEnd('\\') : folder };
            var logical = Organize.Organizer.LogicalComparer.Instance;
            while (level.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var batch = Read(level, isProtected, ct);
                int nextStart = reads.Count + batch.Count, entries = 0;
                // Each folder's sub folders, in File Explorer's order, as whole paths: worked out on all cores, as the
                // order of a wide folder's names is the slow part of what is left once the disk has answered.
                var below = subfolders ? new string[batch.Count][] : null;
                void Below(int i)
                {
                    var r = batch[i];
                    if (r.Entries == null) return;
                    List<string> names = null;
                    foreach (var e in r.Entries)
                        if (e.IsFolder && !e.IsLink && !e.IsHiddenSystem) (names ??= new List<string>()).Add(e.Name);
                    if (names == null) return;
                    if (names.Count > 1) names.Sort(logical);
                    var at = new RenameFolder { Path = r.Path };
                    var paths = new string[names.Count];
                    for (int k = 0; k < paths.Length; k++) paths[k] = at.PathOf(names[k]);
                    var rules = IgnoredPaths.Current;
                    below[i] = rules.Below(r.Path) ? Array.FindAll(paths, path => !rules.Hides(path)) : paths;
                }
                if (below != null)
                {
                    if (batch.Count < 64)
                        for (int i = 0; i < batch.Count; i++) Below(i);
                    else Parallel.For(0, batch.Count, new ParallelOptions { CancellationToken = ct }, Below);
                }
                var next = new List<string>();
                for (int i = 0; i < batch.Count; i++)
                {
                    var r = batch[i];
                    reads.Add(r);
                    firstBelow.Add(nextStart + next.Count);
                    if (r.Entries != null) entries += r.Entries.Count;
                    var paths = below?[i];
                    if (paths != null) next.AddRange(paths);
                    countBelow.Add(paths?.Length ?? 0);
                }
                found?.Invoke(entries);
                level = next;
            }
            var ordered = new List<FolderRead>(reads.Count);
            var todo = new Stack<int>();
            todo.Push(0);
            while (todo.Count > 0)
            {
                int i = todo.Pop();
                if (reads[i].Entries != null) ordered.Add(reads[i]);
                for (int k = countBelow[i] - 1; k >= 0; k--) todo.Push(firstBelow[i] + k);
            }
            return ordered;
        }

        // ------------------------------------------------------------------ new lists from this one

#if TESTS
        /// <summary>How many paths were handed to .NET to say which folder they are in: a fixture counts that a
        /// path written the usual way is not.</summary>
        internal static int WorkedOut;
#endif

        static readonly char[] Slashes = { '\\', '/' };

        /// <summary>
        /// This list with files added by their paths (those already in it are not added twice) - at most
        /// <paramref name="max"/> files in all.  The folders of the new files still have to be read:
        /// <see cref="With(IList{FolderRead}, bool, Func{string, string}, int)"/>.
        /// </summary>
        public RenameList Plus(IEnumerable<string> paths, int max, out int added, bool allowDirectories = false)
        {
            var folderIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var folders = new List<RenameFolder>(Folders);
            for (int f = 0; f < Folders.Length; f++) folderIndex[Folders[f].Path] = f;
            var have = new HashSet<(int, string)>(new InFolder());
            for (int i = 0; i < Count; i++) have.Add((Folder[i], Name[i]));
            var names = new List<string>();
            var into = new List<int>();
            // Which folder a path is in, and its name there, is what System.IO.Path says. Asking it is the slow part
            // of this loop, and for a path written the usual way the answer is the path cut at its last backslash
            // (PlainPath). The files of one folder come one after another, so a path written like the one before it
            // up to that backslash is in the same folder, and is not even looked up.
            string lastPath = null;
            int lastCut = -1, lastFolder = -1;
            foreach (string original in paths)
            {
                if (Count + names.Count >= max) break;
                string path = allowDirectories ? original.TrimEnd(Slashes) : original;
                string name;
                int f, cut = path == null ? -1 : path.LastIndexOf('\\');
                if (cut >= 2 && cut == lastCut && string.CompareOrdinal(path, 0, lastPath, 0, cut) == 0 && PlainName(path, cut + 1))
                {
                    name = path.Substring(cut + 1);
                    f = lastFolder;
                }
                else
                {
                    string dir;
                    bool plain = cut >= 2 && PlainPath(path);
                    if (plain)
                    {
                        dir = path.Substring(0, cut == 2 ? 3 : cut);   // a drive's own folder is "C:\"
                        name = path.Substring(cut + 1);
                    }
                    else
                    {
#if TESTS
                        System.Threading.Interlocked.Increment(ref WorkedOut);
#endif
                        try
                        {
                            if (allowDirectories && (path.Length <= 2 || !System.IO.Path.IsPathRooted(path))) continue;
                            dir = System.IO.Path.GetDirectoryName(path);
                            name = System.IO.Path.GetFileName(path);
                        }
                        catch (ArgumentException) { continue; }
                        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) continue;
                    }
                    if (!folderIndex.TryGetValue(dir, out f))
                    {
                        f = folders.Count;
                        folderIndex[dir] = f;
                        folders.Add(new RenameFolder { Path = dir, Name = System.IO.Path.GetFileName(dir.TrimEnd('\\')) });
                    }
                    if (plain || (cut >= 2 && PlainName(path, cut + 1)))
                    {
                        lastPath = path;
                        lastCut = cut;
                        lastFolder = f;
                    }
                    else lastPath = null;
                }
                if (!have.Add((f, name))) continue;
                names.Add(name);
                into.Add(f);
            }
            added = names.Count;
            if (added == 0) return this;
            var list = new RenameList(Count + added) { Folders = folders.ToArray() };
            for (int i = 0; i < Count; i++) CopyTo(i, list, i);
            for (int k = 0; k < added; k++)
            {
                list.Name[Count + k] = names[k];
                list.Folder[Count + k] = into[k];
                if (allowDirectories) list.Flags[Count + k] |= FileFlags.TypeFromDisk;
            }
            return list;
        }

        // A character that divides a path, or that a name may not hold.
        static bool NotInAName(char c) => c < ' ' || c == '/' || c == ':' || c == '"' || c == '<' || c == '>' || c == '|' || c == '*' || c == '?';

        /// <summary>
        /// Whether the name from <paramref name="start"/> to the end of the path is written the usual way, so that
        /// System.IO.Path gives the path's folder as the text before the name, whatever the name: no character that
        /// divides a path or that a name may not hold, no dot or space at its end, and not so long that .NET
        /// refuses the path. Anything else is left to System.IO.Path.
        /// </summary>
        static bool PlainName(string path, int start)
        {
            int end = path.Length, length = end - start;
            if (length <= 0 || length > 250 || end >= 32000) return false;
            char last = path[end - 1];
            if (last == '.' || last == ' ') return false;
            for (int i = start; i < end; i++)
                if (NotInAName(path[i])) return false;
            return true;
        }

        /// <summary>
        /// Whether a whole path is written the usual way: a drive letter, a colon, and names as
        /// <see cref="PlainName"/> wants them with one backslash before each ("C:\Photos\2024\IMG_1.jpg"). Its folder
        /// is then the text before its last backslash and its name the text after it, which is what System.IO.Path
        /// says too - a fixture holds the two against each other.
        /// </summary>
        static bool PlainPath(string path)
        {
            int end = path.Length;
            if (end < 4 || end >= 32000 || path[1] != ':' || path[2] != '\\') return false;
            int drive = path[0] | 0x20;   // an ASCII letter in lower case
            if (drive < 'a' || drive > 'z') return false;
            int start = 3;
            for (int i = 3; ; i++)
            {
                if (i < end && path[i] != '\\')
                {
                    if (NotInAName(path[i])) return false;
                    continue;
                }
                int length = i - start;
                if (length == 0 || length > 250) return false;
                char last = path[i - 1];
                if (last == '.' || last == ' ') return false;
                if (i == end) return true;
                start = i + 1;
            }
        }

        /// <summary>Whether a folder's path is written the usual way - a drive ("C:\"), or what <see cref="PlainPath"/>
        /// takes: a name written the usual way put after it is then a path that System.IO.Path cuts back into the two.</summary>
        static bool PlainFolder(string path) =>
            path.Length == 3 ? path[1] == ':' && path[2] == '\\' && (uint)((path[0] | 0x20) - 'a') <= 25 : PlainPath(path);

        /// <summary>Add scan entries in their selection order, resolving each parent path once.</summary>
        internal RenameList AddScanned(FileTree tree, IList<int> nodes, Func<string, string> protect, Func<string, string> protectDirectory,
            CancellationToken ct)
        {
            int version = tree.Version;
            var folders = new List<RenameFolder>(Folders);
            var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var byParent = new Dictionary<int, int>();
            var incoming = Enumerable.Repeat<List<int>>(null, Folders.Length).ToList();
            var names = new string[nodes.Count];
            var folderIds = new int[nodes.Count];
            for (int f = 0; f < Folders.Length; f++) byPath[Folders[f].Path] = f;
            int FolderIndex(string path)
            {
                if (!byPath.TryGetValue(path, out int f))
                {
                    byPath[path] = f = folders.Count;
                    folders.Add(new RenameFolder { Path = path, Name = System.IO.Path.GetFileName(path.TrimEnd('\\')) });
                    incoming.Add(null);
                }
                return f;
            }
            int candidates = 0, lastParent = -1, lastFolder = -1;
            for (int i = 0; i < nodes.Count; i++)
            {
                if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                int node = nodes[i];
                if ((uint)node >= (uint)tree.Count || tree.Has(node, NodeFlags.Deleted | NodeFlags.Virtual | NodeFlags.Metadata)) continue;
                int parent = tree.Parent[node], folder;
                if (node == tree.Root || parent < 0 || tree.Has(parent, NodeFlags.Virtual))
                {
                    if (!tree.IsAlive(node)) continue;
                    string path = tree.GetPath(node);
                    string directory = System.IO.Path.GetDirectoryName(path);
                    string name = System.IO.Path.GetFileName(path);
                    if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(name)) continue;
                    names[i] = name;
                    folder = FolderIndex(directory);
                }
                else
                {
                    if (lastParent != parent)
                    {
                        lastParent = parent;
                        if (!byParent.TryGetValue(parent, out lastFolder))
                            byParent[parent] = lastFolder = tree.IsAlive(parent) ? FolderIndex(tree.GetPath(parent)) : -1;
                    }
                    folder = lastFolder;
                    if (folder < 0) continue;
                }
                folderIds[i] = folder;
                (incoming[folder] ??= new List<int>()).Add(i);
                candidates++;
            }

            if (candidates == 0) return this;
            var have = new HashSet<string>[folders.Count];
            for (int i = 0; i < Count; i++)
                if (incoming[Folder[i]] != null)
                    (have[Folder[i]] ??= new HashSet<string>(NameComparer.Instance)).Add(Name[i]);
            int added = 0;
            void NamesInFolder(int f)
            {
                if (incoming[f] is not List<int> items) return;
                var seen = have[f] ?? new HashSet<string>(NameComparer.Instance);
                int take = 0;
                foreach (int i in items)
                {
                    string name = names[i] ?? tree.GetName(nodes[i]);
                    if (seen.Add(name)) { names[i] = name; take++; }
                    else names[i] = null;
                }
                Interlocked.Add(ref added, take);
            }
            var options = new ParallelOptions { CancellationToken = ct };
            var list = this;
            void Prepare()
            {
                if (candidates < 16000)
                    for (int f = 0; f < incoming.Count; f++) NamesInFolder(f);
                else Parallel.For(0, incoming.Count, options, NamesInFolder);
                if (added == 0) return;
                list = new RenameList(Count + added) { Folders = folders.ToArray() };
                for (int i = 0; i < Count; i++) CopyTo(i, list, i);
                void CopyScanned(int from, int to)
                {
                    int node = nodes[from];
                    list.Name[to] = names[from];
                    list.Folder[to] = folderIds[from];
                    list.Flags[to] = FileFlags.FromScan | (tree.IsDir(node) ? FileFlags.Directory : FileFlags.None);
                    list.FileId[to] = tree.IdentityOf(node);
                    list.Modified[to] = tree.Modified[node];
                    list.Size[to] = tree.Has(node, NodeFlags.LinkDuplicate) ? -1 : tree.Size[node];
                }
                if (added == nodes.Count && added >= 16000)
                    Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, nodes.Count, 8192), options, range =>
                    {
                        for (int i = range.Item1; i < range.Item2; i++) CopyScanned(i, Count + i);
                    });
                else
                {
                    int at = Count;
                    for (int i = 0; i < nodes.Count; i++)
                        if (names[i] != null) CopyScanned(i, at++);
                }
            }

            List<FolderRead> reads = null;
            if (Count == 0 && candidates >= 16000 && folders.Count >= 4)
            {
                // On a large first import the directories are already known. Read the disk while the scan entries
                // are decoded, then check the resulting list against what is on disk before showing a plan.
                var paths = folders.Select(f => f.Path).ToList();
                Parallel.Invoke(options, Prepare, () => reads = Read(paths, protect, ct));
            }
            else
            {
                Prepare();
            }
            if (version != tree.Version) throw new System.IO.IOException("The scan changed. Select those items again.");
            if (list.Count > Count)
            {
                if (reads != null) list.ReadFolders(reads, false, protect, int.MaxValue, protectDirectory, reuseArrays: true);
                else list.ReadAdded(Count, protect, protectDirectory, ct);
            }
            return list;
        }

        // Only used on a new list that has not been published to the preview.
        // known: folders read a moment ago (to count what a dropped folder holds). They are not read again.
        // later: those of them whose files With() adds right after this. It checks their rows too, so they wait for it.
        internal void ReadAdded(int before, Func<string, string> protect, Func<string, string> protectDirectory, CancellationToken ct,
            IList<FolderRead> known = null, IList<FolderRead> later = null)
        {
            var touched = new HashSet<int>();
            for (int i = before; i < Count; i++) touched.Add(Folder[i]);
            var reads = known == null || known.Count == 0
                ? Read(touched.Select(f => Folders[f].Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), protect, ct)
                : Held(touched, known, later, protect, ct);
            if (reads.Count == 0) return;   // nothing to bring up to date here: what waits is checked by the With() that follows
            ReadFolders(reads, false, protect, int.MaxValue, protectDirectory, reuseArrays: true);
        }

        // The reads to check these folders' rows against, from the ones held: none for a folder whose read waits for
        // With(), and a read from the disk for a folder nobody read.
        // The folders to check are fewer than the reads held - a deep folder's reads are all held, and only those
        // with rows of their own are checked - so it is the folders that are indexed, and each read is looked up
        // once, by its exact spelling. A read nearly always spells its folder as the list does; only for folders not
        // found that way are the reads looked through again whatever the capitals, those with a path as long.
        List<FolderRead> Held(HashSet<int> touched, IList<FolderRead> known, IList<FolderRead> later, Func<string, string> protect, CancellationToken ct)
        {
            var paths = new List<string>(touched.Count);
            var at = new Dictionary<string, int>(touched.Count, StringComparer.Ordinal);
            foreach (int f in touched)
            {
                at[Folders[f].Path] = paths.Count;
                paths.Add(Folders[f].Path);
            }
            var found = new FolderRead[paths.Count];
            var waits = new bool[paths.Count];
            int open = paths.Count;   // folders with no read yet
            if (later != null)
                for (int r = 0; r < later.Count && open > 0; r++)
                    if (at.TryGetValue(later[r].Path, out int p) && !waits[p])
                    {
                        waits[p] = true;
                        open--;
                    }
            for (int r = 0; r < known.Count && open > 0; r++)
                if (at.TryGetValue(known[r].Path, out int p) && !waits[p] && found[p] == null)
                {
                    found[p] = known[r];
                    open--;
                }
            if (open > 0)
            {
                var others = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var lengths = new HashSet<int>();
                for (int p = 0; p < paths.Count; p++)
                    if (!waits[p] && found[p] == null)
                    {
                        others[paths[p]] = p;
                        lengths.Add(paths[p].Length);
                    }
                if (later != null)
                    foreach (var read in later)
                        if (lengths.Contains(read.Path.Length) && others.TryGetValue(read.Path, out int p)) waits[p] = true;
                foreach (var read in known)
                    if (lengths.Contains(read.Path.Length) && others.TryGetValue(read.Path, out int p) && found[p] == null) found[p] = read;
            }
            var reads = new List<FolderRead>();
            List<string> unread = null;
            for (int p = 0; p < paths.Count; p++)
                if (waits[p]) continue;
                else if (found[p] != null) reads.Add(found[p]);
                else (unread ??= new List<string>()).Add(paths[p]);
            if (unread != null) reads.AddRange(Read(unread, protect, ct));
            return reads;
        }

        sealed class InFolder : IEqualityComparer<(int Folder, string Name)>
        {
            public bool Equals((int Folder, string Name) a, (int Folder, string Name) b) => a.Folder == b.Folder && NameComparer.Instance.Equals(a.Name, b.Name);
            public int GetHashCode((int Folder, string Name) x) => NameComparer.Instance.GetHashCode(x.Name) * 31 + x.Folder;
        }

        /// <summary>
        /// This list brought up to date with what was just read from the disk: sizes and dates as they are now, the
        /// other names in each folder, files that are gone marked so - and a file that has its earlier name again (a
        /// run was undone) listed under it.  With <paramref name="addFiles"/>, every file of the folders read that is
        /// not in the list yet is added (a folder was chosen), up to <paramref name="max"/> in all.
        /// </summary>
        public RenameList With(IList<FolderRead> reads, bool addFiles, Func<string, string> isProtected, int max = int.MaxValue,
            Func<string, string> protectDirectory = null) => ReadFolders(reads, addFiles, isProtected, max, protectDirectory, reuseArrays: false);

#if TESTS
        /// <summary>How often what folders gave was added by whole paths after all: a fixture counts that the usual
        /// folder is not, and that an odd one is.</summary>
        internal static int LongWay;
#endif

        /// <summary>
        /// This list with what folders just read give it: the entries picked from them as rows of their own, in the
        /// order handed over, then every file of the folders that give all of theirs.  It is the list their whole
        /// paths give (<see cref="Plus"/>, then the folders read) - the rows, their order and the folders - made
        /// from the reads themselves: a row's folder is its read's, and its name is the entry's.
        /// <paramref name="fresh"/> is the first row that joined just now, on a list not shown yet: such rows are
        /// checked with their folder here.  <paramref name="known"/> holds every folder read, for the long way.
        /// </summary>
        internal RenameList With(IList<FolderPicks> parts, int fresh, IList<FolderRead> known, Func<string, string> isProtected,
            Func<string, string> protectDirectory, CancellationToken ct)
        {
            if (parts.Count == 0) return this;
            var reads = new FolderRead[parts.Count];
            for (int k = 0; k < reads.Length; k++) reads[k] = parts[k].Read;
            return ReadFolders(reads, true, isProtected, int.MaxValue, protectDirectory, reuseArrays: false, parts, fresh)
                ?? ByPaths(parts, fresh, known, isProtected, protectDirectory, ct);
        }

        /// <summary>
        /// The long way to the same list, which was the only way: every picked entry joins by its whole path, the
        /// folders touched are checked against the reads held, and the files are added.  Taken where the short way
        /// cannot say what System.IO.Path would make of a path (a share, a name ending in a dot), and for a folder
        /// handed over twice.
        /// </summary>
        internal RenameList ByPaths(IList<FolderPicks> parts, int fresh, IList<FolderRead> known, Func<string, string> isProtected,
            Func<string, string> protectDirectory, CancellationToken ct)
        {
#if TESTS
            Interlocked.Increment(ref LongWay);
#endif
            var paths = new List<string>();
            var whole = new List<FolderRead>();
            foreach (var part in parts)
            {
                if (part.AllFiles) whole.Add(part.Read);
                if (part.Entries == null || part.Read.Entries == null) continue;
                var at = new RenameFolder { Path = part.Read.Path };
                foreach (int k in part.Entries) paths.Add(at.PathOf(part.Read.Entries[k].Name));
            }
            var list = paths.Count > 0 ? Plus(paths, int.MaxValue, out _, allowDirectories: true) : this;
            if (list.Count > fresh) list.ReadAdded(fresh, isProtected, protectDirectory, ct, known, whole);
            return whole.Count > 0 ? list.With(whole, true, isProtected, protectDirectory: protectDirectory) : list;
        }

        /// <summary>
        /// The entries picked from a read that join the list, as their paths would have: not one whose name the list
        /// has in that folder already (<paramref name="mine"/>: its rows there), and each name once.  Null: one of
        /// them has a path only System.IO.Path can cut.  <paramref name="twice"/>: the entries by their names, where
        /// the folder holds a name twice.
        /// </summary>
        static int[] Picked(FolderRead r, int[] picks, List<int> mine, string[] name, Dictionary<string, int> twice)
        {
            if (!PlainFolder(r.Path)) return null;
            HashSet<string> have = null;
            if (mine != null)
            {
                have = new HashSet<string>(NameComparer.Instance);
                foreach (int i in mine) have.Add(name[i]);
            }
            var given = new bool[r.Entries.Count];
            var rows = new int[picks.Length];
            int taken = 0;
            foreach (int pick in picks)
            {
                string own = (uint)pick < (uint)r.Entries.Count ? r.Entries[pick].Name : null;
                if (own == null || !PlainName(own, 0) || r.Path.Length + own.Length >= 31999) return null;
                if (have != null && have.Contains(own)) continue;
                int k = twice != null ? twice[own] : pick;
                if (given[k]) continue;
                given[k] = true;
                rows[taken++] = pick;
            }
            if (taken < rows.Length) Array.Resize(ref rows, taken);
            return rows;
        }

        /// <summary>
        /// ... and each is then checked as a row of its name is, after the rows the list had: it is the entry of that
        /// name, unless a row before it took that entry - then it is not found again (its place, complemented).
        /// </summary>
        static void Found(FolderRead r, int[] rows, Dictionary<string, int> twice, bool[] listed)
        {
            for (int n = 0; n < rows.Length; n++)
            {
                int k = twice != null ? twice[r.Entries[rows[n]].Name] : rows[n];
                if (listed[k]) rows[n] = ~rows[n];
                else
                {
                    listed[k] = true;
                    rows[n] = k;
                }
            }
        }

        // parts (one per read, With(FolderPicks)): what each read gives, newFrom the first row that joined just
        // now. Null comes back when that cannot be added from the reads alone, and nothing of this list has
        // changed then.
        RenameList ReadFolders(IList<FolderRead> reads, bool addFiles, Func<string, string> isProtected, int max,
            Func<string, string> protectDirectory, bool reuseArrays, IList<FolderPicks> parts = null, int newFrom = 0)
        {
            var folders = new List<RenameFolder>(Folders);
            var folderIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int f = 0; f < folders.Count; f++) folderIndex[folders[f].Path] = f;
            // Which folder of the list each read is. One the list does not have yet becomes a new folder when its
            // files are added, and is left out (-1) when they are not.
            var place = new int[reads.Count];
            long incoming = 0;
            // (The folders that give entries of their own come first: their paths joined the list before any
            // folder's files did, and the folders are numbered in that order still.)
            for (int pass = parts == null ? 1 : 0; pass < 2; pass++)
                for (int k = 0; k < reads.Count; k++)
                {
                    var r = reads[k];
                    bool gives = parts != null && r.Entries != null && parts[k].Entries != null && parts[k].Entries.Length > 0;
                    if (parts != null && gives != (pass == 0)) continue;
                    if (r.PreviousPath != null && parts != null) return null;
                    if (!folderIndex.TryGetValue(r.PreviousPath ?? r.Path, out int f))
                    {
                        if (r.Entries == null || !(parts == null ? addFiles : gives || parts[k].AllFiles)) f = -1;
                        else
                        {
                            f = folders.Count;
                            folderIndex[r.Path] = f;
                            folders.Add(null);
                        }
                    }
                    place[k] = f;
                    if (r.Entries != null) incoming += r.Entries.Count;
                }
            // the files of the list, folder by folder
            var first = new List<int>[Folders.Length];
            for (int i = 0; i < Count; i++)
                (first[Folder[i]] ??= new List<int>()).Add(i);
            var name = reuseArrays ? Name : (string[])Name.Clone();
            var size = reuseArrays ? Size : (long[])Size.Clone();
            var modified = reuseArrays ? Modified : (long[])Modified.Clone();
            var created = reuseArrays ? Created : (long[])Created.Clone();
            var changed = reuseArrays ? Changed : (long[])Changed.Clone();
            var ids = reuseArrays ? FileId : (long[])FileId.Clone();
            var flags = reuseArrays ? Flags : (FileFlags[])Flags.Clone();
            var before = reuseArrays ? Before : (string[])Before.Clone();
            var tags = reuseArrays ? Tags : (FileTags[])Tags.Clone();
            var destinations = folders.ToArray();
            // The files each read adds, by their place in what it read, in the order they join the list.
            var adds = addFiles ? new int[reads.Count][] : null;
            // The picked entries each read adds as rows of their own, in the order they join (~k: a row not found again).
            var ones = parts != null ? new int[reads.Count][] : null;
            bool odd = false;   // a path only System.IO.Path can cut: left to the long way
            int left = Math.Max(0, max - Count);   // how many more files the list may take
            // An import supplies one read per touched folder, with disjoint rows and no changes to the folder map.
            // A tree whose files are added is the same once no folder comes twice and no limit can cut it short:
            // its folders are then worked out apart, on all cores.
            bool Apart()
            {
                var seen = new HashSet<int>();
                foreach (int f in place)
                    if (f >= 0 && !seen.Add(f)) return false;
                return true;
            }
            bool apart = parts != null && Apart();
            if (parts != null && !apart) return null;   // a folder handed over twice gives its rows by their paths
            bool together = reads.Count >= 4 && (reuseArrays ? Count >= 16000 : addFiles && incoming >= 16000 && incoming <= left && (apart || Apart()));
            // What a row is marked with as the disk has it: a folder, one that may not be renamed, one only in the cloud.
            bool CheckNames(string path) => System.IO.Path.GetPathRoot(path) == path || isProtected != null && Wsl.ContainsDisk(path);
            FileFlags Marks(FolderEntry e, RenameFolder folder, bool checkNames)
            {
                var marks = e.IsFolder ? FileFlags.Directory : FileFlags.None;
                bool blocked = (e.Attributes & Native.FILE_ATTRIBUTE_SYSTEM) != 0;
                if (e.IsFolder)
                    blocked |= e.IsLink || e.IsCloudOnly ||
                        (protectDirectory ?? Safety.CannotRenameFolder)(folder.PathOf(e.Name)) != null;
                else if (checkNames) blocked |= isProtected?.Invoke(folder.PathOf(e.Name)) != null;
                if (blocked) marks |= FileFlags.Protected;
                if (e.IsCloudOnly) marks |= FileFlags.CloudOnly;
                return marks;
            }
            void VerifyFolder(int at)
            {
                var r = reads[at];
                int f = place[at];
                if (f < 0) return;
                var folder = new RenameFolder
                {
                    Path = r.Path, Name = System.IO.Path.GetFileName(r.Path.TrimEnd('\\')),
                    Why = r.Entries == null ? "its folder is not there, or may not be read" : r.Why,
                };
                var mine = f < first.Length ? first[f] : null;
                // What a read gives: all its files, entries of its own - and a check of the rows that joined just
                // now by their paths and waited for it. A read with none of the three leaves its folder as it is:
                // by their paths, only the folders of new rows were checked.
                bool files = addFiles && (parts == null || parts[at].AllFiles);
                var picks = parts != null && r.Entries != null ? parts[at].Entries : null;
                bool awaited = parts == null || files || (mine != null && mine[mine.Count - 1] >= newFrom);
                if (!awaited && (picks == null || picks.Length == 0)) return;
                if (r.Entries == null)
                {
                    destinations[f] = folder;
                    if (mine != null) foreach (int i in mine) flags[i] |= FileFlags.Gone;
                    return;
                }
                bool twins = false;
                var byName = new Dictionary<string, int>(r.Entries.Count, NameComparer.Instance);
                for (int k = 0; k < r.Entries.Count; k++)
                {
                    if (byName.ContainsKey(r.Entries[k].Name))
                    {
                        folder.Why = "this folder has names that differ only in letter case";
                        twins = true;
                    }
                    byName[r.Entries[k].Name] = k;
                }
                int[] rows = null;
                if (picks != null && picks.Length > 0)
                {
                    rows = Picked(r, picks, mine, name, twins ? byName : null);
                    if (rows == null)
                    {
                        odd = true;
                        return;
                    }
                    if (rows.Length == 0 && !awaited) return;
                }
                destinations[f] = folder;
                var listed = new bool[r.Entries.Count];
                bool checkNames = CheckNames(r.Path);
                bool Same(int i, FolderEntry entry)
                {
                    // A reread must not adopt another object that took a selected name.
                    bool directory = (flags[i] & FileFlags.Directory) != 0;
                    return ((flags[i] & FileFlags.TypeFromDisk) != 0 || entry.IsFolder == directory) &&
                        (ids[i] != 0 ? ids[i] == entry.FileId : created[i] == 0 || created[i] == entry.Created) &&
                        (directory || ids[i] != 0 || (flags[i] & FileFlags.FromScan) == 0 || modified[i] == 0 ||
                         (modified[i] == entry.Modified && (size[i] < 0 || size[i] == entry.Size)));
                }
                void Take(int i, int k)
                {
                    var e = r.Entries[k];
                    listed[k] = true;
                    // what it says of itself is read again once it has changed
                    if (ids[i] != e.FileId || size[i] != e.Size || modified[i] != e.Modified || changed[i] != e.Changed ||
                        e.IsLink || e.IsCloudOnly != ((flags[i] & FileFlags.CloudOnly) != 0)) tags[i] = null;
                    name[i] = e.Name;   // as the disk spells it
                    size[i] = e.Size;
                    modified[i] = e.Modified;
                    created[i] = e.Created;
                    changed[i] = e.IsLink ? 0 : e.Changed;
                    ids[i] = e.FileId;
                    flags[i] = Marks(e, folder, checkNames);
                }
                if (mine != null)
                    foreach (int i in mine)
                    {
                        if (byName.TryGetValue(name[i], out int k) && !listed[k] && Same(i, r.Entries[k])) Take(i, k);
                        else if (before[i] != null && byName.TryGetValue(before[i], out k) && !listed[k] && Same(i, r.Entries[k]))
                        {
                            Take(i, k);   // it has its earlier name again
                            before[i] = null;
                        }
                        else flags[i] |= FileFlags.Gone;
                    }
                if (rows != null)
                {
                    Found(r, rows, twins ? byName : null, listed);
                    ones[at] = rows;
                }
                if (files)
                {
                    // the folder's files join the list in File Explorer's order (IMG2 before IMG10): numbers follow the list
                    var fresh = new List<int>();
                    for (int k = 0; k < r.Entries.Count; k++)
                        if (!listed[k] && !r.Entries[k].IsFolder) fresh.Add(k);
                    // (camera files - IMG_0001, IMG_0002 ... - come from the disk in that order already: one pass sees it)
                    var logical = Organize.Organizer.LogicalComparer.Instance;
                    bool sorted = true;
                    for (int k = 1; k < fresh.Count && sorted; k++) sorted = logical.Compare(r.Entries[fresh[k - 1]].Name, r.Entries[fresh[k]].Name) <= 0;
                    int[] inOrder = fresh.ToArray();
                    if (!sorted)
                        ParallelSort.Sort(inOrder, (a, b) =>   // a folder of 100,000 on all cores
                        {
                            int c = logical.Compare(r.Entries[a].Name, r.Entries[b].Name);
                            return c != 0 ? c : a.CompareTo(b);
                        });
                    if (!together)
                    {
                        // a limit is met one folder after another
                        if (inOrder.Length > left) Array.Resize(ref inOrder, left);
                        left -= inOrder.Length;
                    }
                    foreach (int k in inOrder) listed[k] = true;
                    adds[at] = inOrder;
                }
                NameSet others = null;
                for (int k = 0; k < r.Entries.Count; k++)
                    if (!listed[k]) (others ??= new NameSet(r.Entries.Count)).Add(r.Entries[k].Name);
                folder.Others = others ?? NameSet.None;
            }
            if (together) Parallel.For(0, reads.Count, VerifyFolder);
            else for (int k = 0; k < reads.Count; k++) VerifyFolder(k);
            if (odd) return null;
            if (reuseArrays)
            {
                Folders = destinations;
                return this;
            }
            // The picked entries of every read come first, then the files of every read: as their paths joined
            // the list before any folder's files did.
            int picked = 0;
            var startOnes = ones != null ? new int[reads.Count] : null;
            if (ones != null)
                for (int k = 0; k < reads.Count; k++)
                {
                    startOnes[k] = Count + picked;
                    if (ones[k] != null) picked += ones[k].Length;
                }
            int added = 0;
            var start = new int[reads.Count];   // where each read's files begin in the new list
            for (int k = 0; k < reads.Count; k++)
            {
                start[k] = Count + picked + added;
                if (adds?[k] != null) added += adds[k].Length;
            }
            var list = new RenameList(Count + picked + added) { Folders = destinations };
            Array.Copy(name, list.Name, Count);
            Array.Copy(Folder, list.Folder, Count);
            Array.Copy(size, list.Size, Count);
            Array.Copy(modified, list.Modified, Count);
            Array.Copy(created, list.Created, Count);
            Array.Copy(changed, list.Changed, Count);
            Array.Copy(ids, list.FileId, Count);
            Array.Copy(flags, list.Flags, Count);
            Array.Copy(before, list.Before, Count);
            Array.Copy(tags, list.Tags, Count);
            void AddOnes(int at)
            {
                var from = reads[at].Entries;
                int into = place[at], row = startOnes[at];
                var here = destinations[into];
                bool checkNames = CheckNames(here.Path);
                foreach (int k in ones[at])
                {
                    list.Folder[row] = into;
                    if (k < 0)
                    {
                        // as a row that joined by its path and was not found: its name, and nothing else known of it
                        list.Name[row] = from[~k].Name;
                        list.Flags[row++] = FileFlags.TypeFromDisk | FileFlags.Gone;
                        continue;
                    }
                    var e = from[k];
                    list.Name[row] = e.Name;
                    list.Size[row] = e.Size;
                    list.Modified[row] = e.Modified;
                    list.Created[row] = e.Created;
                    list.Changed[row] = e.IsLink ? 0 : e.Changed;
                    list.FileId[row] = e.FileId;
                    list.Flags[row++] = Marks(e, here, checkNames);
                }
            }
            void AddFiles(int at)
            {
                if (ones?[at] != null && ones[at].Length > 0) AddOnes(at);
                if (adds[at] == null || adds[at].Length == 0) return;
                var entries = reads[at].Entries;
                int f = place[at], i = start[at];
                var folder = destinations[f];
                bool checkNames = CheckNames(folder.Path);
                foreach (int k in adds[at])
                {
                    var e = entries[k];
                    list.Name[i] = e.Name;
                    list.Folder[i] = f;
                    list.Size[i] = e.Size;
                    list.Modified[i] = e.Modified;
                    list.Created[i] = e.Created;
                    list.Changed[i] = e.IsLink ? 0 : e.Changed;
                    list.FileId[i] = e.FileId;
                    list.Flags[i] = Marks(e, folder, checkNames);
                    i++;
                }
            }
            if (adds != null)
            {
                if (together) Parallel.For(0, reads.Count, AddFiles);
                else for (int k = 0; k < reads.Count; k++) AddFiles(k);
            }
            return list;
        }

        /// <summary>This list in another order: <paramref name="order"/> names the files, first to last (numbers follow it).</summary>
        public RenameList InOrder(int[] order)
        {
            var list = new RenameList(order.Length) { Folders = Folders };
            for (int k = 0; k < order.Length; k++) CopyTo(order[k], list, k);
            return list;
        }

        /// <summary>
        /// This list without some of its files (taken off the list, not off the disk).  Their names stay taken in
        /// their folders; folders left without a file go too.
        /// </summary>
        public RenameList Without(ICollection<int> files)
        {
            if (files.Count == 0) return this;
            var gone = new bool[Count];
            foreach (int i in files) gone[i] = true;
            var others = new Dictionary<int, NameSet>();
            var keep = new List<int>(Count);
            for (int i = 0; i < Count; i++)
            {
                if (!gone[i])
                {
                    keep.Add(i);
                    continue;
                }
                if ((Flags[i] & FileFlags.Gone) != 0) continue;
                if (!others.TryGetValue(Folder[i], out var set)) others[Folder[i]] = set = Folders[Folder[i]].Others.Copy();
                set.Add(Name[i]);
            }
            // folders that still have files, renumbered
            var map = new int[Folders.Length];
            for (int f = 0; f < map.Length; f++) map[f] = -1;
            var folders = new List<RenameFolder>();
            foreach (int i in keep)
            {
                int f = Folder[i];
                if (map[f] >= 0) continue;
                map[f] = folders.Count;
                var old = Folders[f];
                folders.Add(others.TryGetValue(f, out var set) ? new RenameFolder { Path = old.Path, Name = old.Name, Why = old.Why, Others = set } : old);
            }
            var list = new RenameList(keep.Count) { Folders = folders.ToArray() };
            for (int k = 0; k < keep.Count; k++)
            {
                CopyTo(keep[k], list, k);
                list.Folder[k] = map[Folder[keep[k]]];
            }
            return list;
        }

        /// <summary>This list after a run: the files it renamed under their new names, each remembering the one before.</summary>
        public RenameList Renamed(RenamePlan done)
        {
            var list = new RenameList(Count) { Folders = Folders };
            for (int i = 0; i < Count; i++)
            {
                CopyTo(i, list, i);
                list.Before[i] = null;
                if (done.State[i] != FileState.Renamed) continue;
                list.Before[i] = Name[i];
                list.Name[i] = done.NewName[i];
            }
            if (done.DirectoriesReady > 0) list.Folders = RebaseFolders(done);
            return list;
        }
    }
}
