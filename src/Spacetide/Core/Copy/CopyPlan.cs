using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using static Spacetide.Core.Copy.CopyNative;

namespace Spacetide.Core.Copy
{
    /// <summary>What happens to a file whose name is taken where it goes.</summary>
    internal enum CopyClash { Skip, Replace, ReplaceOlder, KeepBoth }

    /// <summary>
    /// Everything one run copies, read from the drive before anything is written: the folders (a folder always after
    /// the one it is in) and their files, in arrays - a run of a million files makes no object per file.  The folders
    /// are listed on several threads, each into arrays of its own (<see cref="Part"/>); a folder's files lie together
    /// in one of them, in the order the drive listed them.  Where a folder is already at the destination, that one is
    /// listed too, so the plan knows which names are taken before it asks anyone to confirm.
    /// </summary>
    internal sealed unsafe class CopyPlan
    {
        // ---- what a file's flags say ----
        /// <summary>Stored in a way of its own (a link, encrypted, compressed, sparse, in the cloud, with extended
        /// attributes): Windows' own copy carries it, and the copy is compared afterwards.</summary>
        internal const byte Special = 1;
        /// <summary>Its name was taken at the destination when the plan was made.</summary>
        internal const byte There = 2;
        /// <summary>Left where it is, as the choice for taken names says.</summary>
        internal const byte Leave = 4;
        /// <summary>Goes under another name (<see cref="NewNames"/>): two of the picked items share a name.</summary>
        internal const byte Renamed = 8;

        // ---- what became of a file ----
        internal const byte Pending = 0, Copied = 1, Skipped = 2, Failed = 3, Moved = 4;

        /// <summary>The files one listing thread found.</summary>
        internal sealed class Part
        {
            internal char[] Names = new char[1 << 14];
            internal int NameChars, Count;
            internal int[] NameAt = new int[256];
            internal ushort[] NameLength = new ushort[256];
            internal long[] Size = new long[256], Created = new long[256], Modified = new long[256];
            internal uint[] Attributes = new uint[256];
            internal byte[] Flags = new byte[256], Result = new byte[256];

            internal int Add(char* name, int chars, long size, long created, long modified, uint attributes, byte flags)
            {
                if (Count == Size.Length)
                {
                    int n = Count * 2;
                    Array.Resize(ref NameAt, n); Array.Resize(ref NameLength, n); Array.Resize(ref Size, n);
                    Array.Resize(ref Created, n); Array.Resize(ref Modified, n); Array.Resize(ref Attributes, n);
                    Array.Resize(ref Flags, n); Array.Resize(ref Result, n);
                }
                if (NameChars + chars > Names.Length) Array.Resize(ref Names, Math.Max(Names.Length * 2, NameChars + chars));
                fixed (char* to = &Names[NameChars]) Buffer.MemoryCopy(name, to, chars * 2, chars * 2);
                int i = Count++;
                NameAt[i] = NameChars;
                NameLength[i] = (ushort)chars;
                NameChars += chars;
                Size[i] = size; Created[i] = created; Modified[i] = modified; Attributes[i] = attributes; Flags[i] = flags;
                return i;
            }

            internal string Name(int i) => new string(Names, NameAt[i], NameLength[i]);
        }

        // ---- folders ----
        internal int Folders;
        internal string[] From = new string[64], To = new string[64], Problem = new string[64];
        internal int[] Parent = new int[64], Root = new int[64], PartOf = new int[64], First = new int[64], Count = new int[64];
        internal long[] FolderCreated = new long[64], FolderModified = new long[64];
        internal uint[] FolderAttributes = new uint[64];
        /// <summary>1: the folder was at the destination when planned.  2: it holds only the files picked from it, and
        /// those go straight into the destination (the folder itself is not copied).  4: a move within one drive -
        /// what is in it changes folders, and no data is copied.  8: such a folder with no folder of its name where it
        /// goes: it is moved whole, in one step, and what is in it is not even listed.</summary>
        internal byte[] FolderFlags = new byte[64];
        internal const byte FolderThere = 1, FolderLoose = 2, FolderSame = 4, FolderWhole = 8;

        internal Part[] Parts;
        /// <summary>The names of files that go under another name, by part and index.</summary>
        internal Dictionary<long, string> NewNames;

        // ---- totals ----
        internal long Files, Bytes;                 // to be written, or moved file by file
        internal long Room;                         // what the copies take on the drive they go to
        internal long WholeFolders;                 // folders moved in one step each
        internal long Kept, KeptBytes;              // left as the choice for taken names says
        internal long Replaced, ReplacedBytes;      // files at the destination this run replaces, and what they hold
        internal long LinksLeft;                    // links to other folders, which are not followed
        internal readonly List<string> Unread = new List<string>();   // folders and picked items that could not be read
        internal int UnreadCount;
        internal string Target;
        internal readonly IgnoredPaths Rules = IgnoredPaths.Current;
        internal CopyClash Clash;
        internal bool Move;

        internal static long Key(int part, int index) => ((long)part << 32) | (uint)index;

        int AddFolder(string from, string to, int parent, long created, long modified, uint attributes, byte flags)
        {
            lock (this)
            {
                if (Folders == From.Length)
                {
                    int n = Folders * 2;
                    Array.Resize(ref From, n); Array.Resize(ref To, n); Array.Resize(ref Problem, n); Array.Resize(ref Parent, n);
                    Array.Resize(ref Root, n); Array.Resize(ref PartOf, n); Array.Resize(ref First, n); Array.Resize(ref Count, n);
                    Array.Resize(ref FolderCreated, n); Array.Resize(ref FolderModified, n);
                    Array.Resize(ref FolderAttributes, n); Array.Resize(ref FolderFlags, n);
                }
                int d = Folders++;
                From[d] = from; To[d] = to; Parent[d] = parent; Root[d] = parent < 0 ? d : Root[parent];
                FolderCreated[d] = created; FolderModified[d] = modified;
                FolderAttributes[d] = attributes; FolderFlags[d] = flags;
                return d;
            }
        }

        void Missed(string path, string why)
        {
            lock (Unread)
            {
                UnreadCount++;
                if (Unread.Count < 50) Unread.Add(path + "\n" + why);
            }
        }

#if TESTS
        /// <summary>A move is done as one to another drive is - copied, read back, then removed - on one drive.</summary>
        internal static bool OtherDriveForTests;
#endif

        /// <summary>
        /// Reads what the picked files and folders hold and what is in their way at <paramref name="target"/>.
        /// Throws <see cref="IOException"/> with words for the user when the run cannot be done at all.
        /// </summary>
        internal static CopyPlan Make(IList<string> sources, string target, CopyClash clash, int threads, CancellationToken ct,
            Action<long, long> progress = null, bool move = false)
        {
            // GetFullPath alone resolves "\folder" or "D:folder" against the working directory.
            target = IgnoredPaths.Normalize(target) ?? throw new IOException("Choose a whole folder path for the destination.");
            var plan = new CopyPlan { Target = target, Clash = clash, Move = move };
            var ignored = plan.Rules;
            if (ignored.Hides(target)) throw new IOException(IgnoredPaths.Reason);
            string targetDrive = move ? VolumeInfo.GetVolumeRoot(target) : null;
            bool SameDrive(string path) =>
#if TESTS
                !OtherDriveForTests &&
#endif
                move && string.Equals(VolumeInfo.GetVolumeRoot(path), targetDrive, StringComparison.OrdinalIgnoreCase);
            var looseBy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // names this run gives out in the destination
            var looseNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // a picked file -> its new name
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new List<int>();
            foreach (string picked in sources)
            {
                ct.ThrowIfCancellationRequested();
                string path = Trim(Path.GetFullPath(picked));
                if (!seen.Add(path)) continue;
                if (ignored.Hides(path)) continue;
                FileAttributes attributes;
                try { attributes = File.GetAttributes(Organize.Organizer.Long(path)); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { plan.Missed(path, ex.Message); continue; }
                bool link = (attributes & FileAttributes.ReparsePoint) != 0;
                if (move)
                {
                    // a move takes the original away: never from where Windows or a program needs it
                    string why = WhyNotMoved(path, (attributes & FileAttributes.Directory) != 0);
                    if (why != null) throw new IOException("This is not moved. " + why + "\n" + path);
                }
                if ((attributes & FileAttributes.Directory) != 0 && !link)
                {
                    if (Safety.IsUnder(target, path))
                        throw new IOException("The destination is inside a folder being copied:\n" + path);
                    string name = path.Length <= 3 ? path.Substring(0, 1) : Path.GetFileName(path);
                    string to = Join(target, Free(name, taken));
                    if (ignored.Hides(to)) { plan.Missed(path, IgnoredPaths.Reason); continue; }
                    if (string.Equals(to, path, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("This folder is already there. Choose another destination:\n" + path);
                    var info = new DirectoryInfo(Organize.Organizer.Long(path));
                    roots.Add(plan.AddFolder(path, to, -1, info.CreationTimeUtc.ToFileTimeUtc(), info.LastWriteTimeUtc.ToFileTimeUtc(),
                        (uint)attributes, SameDrive(path) ? FolderSame : (byte)0));
                }
                else
                {
                    // a link to a folder is copied as Windows copies it, as one item: it goes with the files
                    string folder = Path.GetDirectoryName(path);
                    if (folder == null) { plan.Missed(path, "It has no folder."); continue; }
                    if (string.Equals(Trim(folder), target, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("This file is already there. Choose another destination:\n" + path);
                    if (!looseBy.TryGetValue(folder, out var list)) looseBy[folder] = list = new List<string>();
                    string name = Path.GetFileName(path), free = Free(name, taken);
                    if (free != name) looseNames[path] = free;
                    list.Add(name);
                }
            }
            foreach (var group in looseBy)
            {
                int d = plan.AddFolder(Trim(group.Key), target, -1, 0, 0, 0, (byte)(FolderLoose | (SameDrive(group.Key) ? FolderSame : 0)));
                roots.Add(d);
            }

            // listing: each thread takes a folder, lists it, and hands out the folders it found in it
            int workers = Math.Max(1, Math.Min(threads, 64));
            var parts = new Part[workers];
            var queue = new Queue<int>(roots);
            int busy = 0;
            long files = 0, bytes = 0;
            Exception failure = null;
            var threadsRun = new Thread[workers];
            for (int w = 0; w < workers; w++)
            {
                int me = w;
                parts[me] = new Part();
                threadsRun[w] = new Thread(() =>
                {
                    byte* buffer = (byte*)System.Runtime.InteropServices.Marshal.AllocHGlobal(ListBuffer);
                    try
                    {
                        for (;;)
                        {
                            int d;
                            lock (queue)
                            {
                                while (queue.Count == 0 && busy > 0 && failure == null) Monitor.Wait(queue);
                                if (queue.Count == 0 || failure != null) { Monitor.PulseAll(queue); return; }
                                d = queue.Dequeue();
                                busy++;
                            }
                            try
                            {
                                ct.ThrowIfCancellationRequested();
                                List<string> names = null;
                                if ((plan.FolderFlags[d] & FolderLoose) != 0) lock (plan) names = looseBy[plan.From[d]];
                                plan.List(d, me, parts[me], buffer, names, looseNames, queue, ref files, ref bytes);
                                progress?.Invoke(Interlocked.Read(ref files), Interlocked.Read(ref bytes));
                            }
                            catch (Exception ex) { lock (queue) failure ??= ex; }
                            finally { lock (queue) { busy--; Monitor.PulseAll(queue); } }
                        }
                    }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)buffer); }
                }) { IsBackground = true, Name = "Copy plan" };
                threadsRun[w].Start();
            }
            foreach (var t in threadsRun) t.Join();
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            plan.Parts = parts;
            plan.Total();
            return plan;
        }

        static string WhyNotMoved(string path, bool folder)
        {
            if (IgnoredPaths.Current.Block(path, folder) is string ignored) return ignored;
            string why = Safety.CannotOrganize(path);
            if (why != null) return "It is " + why + ".";
            return Safety.WhyKept(path, folder) == null ? null
                : "Windows or a program needs it where it is" + (folder ? ", or something in it." : ".");
        }

        const int ListBuffer = 256 * 1024;

        static string Trim(string path) => path.Length > 3 ? path.TrimEnd('\\') : path;

        /// <summary>A name no other picked item of this run has: "name (2).ext" for the second of two.</summary>
        static string Free(string name, HashSet<string> taken)
        {
            if (taken.Add(name)) return name;
            Organize.Organizer.Split(name, out string stem, out string ext);
            for (int n = 2; ; n++)
            {
                string next = stem + " (" + n + ")" + ext;
                if (taken.Add(next)) return next;
            }
        }

        /// <summary>Lists one folder: its files into <paramref name="part"/>, its folders into the plan and the queue.
        /// A folder already at the destination is listed first, for the names that are taken.</summary>
        void List(int d, int partIndex, Part part, byte* buffer, List<string> only, Dictionary<string, string> newNames,
            Queue<int> queue, ref long files, ref long bytes)
        {
            string from, to;
            int parent;
            bool loose, same;
            lock (this)
            {
                from = From[d]; to = To[d]; parent = Parent[d];
                loose = (FolderFlags[d] & FolderLoose) != 0; same = (FolderFlags[d] & FolderSame) != 0;
            }
            Dictionary<string, (long Modified, long Size)> there = null;
            bool parentThere;
            lock (this) parentThere = parent < 0 || (FolderFlags[parent] & FolderThere) != 0;
            if (parentThere && OpenFolder(to, out IntPtr target) == 0)
            {
                lock (this) FolderFlags[d] |= FolderThere;
                there = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    Each(target, to, buffer, null, (name, chars, size, created, modified, attributes, tag) =>
                    {
                        if ((attributes & Native.FILE_ATTRIBUTE_DIRECTORY) == 0) there[new string(name, 0, chars)] = (modified, size);
                    });
                }
                finally { Native.NtClose(target); }
            }
            else if (same && !loose && !Rules.Below(to) && !Rules.Below(from))
            {
                // nothing of its name is where it goes: the whole folder changes places in one step
                lock (this) { FolderFlags[d] |= FolderWhole; PartOf[d] = partIndex; First[d] = part.Count; Count[d] = 0; }
                Interlocked.Increment(ref WholeFolders);
                return;
            }

            var rules = Rules;
            bool checkFrom = rules.Below(from), checkTo = rules.Below(to);
            int first = part.Count;
            long foundFiles = 0, foundBytes = 0;
            int status = OpenFolder(from, out IntPtr source);
            if (status != 0)
            {
                lock (this) Problem[d] = Message(status);
                Missed(from, Message(status));
            }
            else
            {
                try
                {
                    void Take(char* name, int chars, long size, long created, long modified, uint attributes, uint tag)
                    {
                        if (checkFrom || checkTo)
                        {
                            string leaf = new string(name, 0, chars);
                            string path = Join(from, leaf);
                            if (checkFrom && rules.Hides(path)) return;
                            if (checkTo && rules.Hides(Join(to, loose && newNames.TryGetValue(path, out string given) ? given : leaf)))
                            {
                                Missed(path, IgnoredPaths.Reason);
                                return;
                            }
                        }
                        bool link = (attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 &&
                                    (tag & Native.IO_REPARSE_TAG_NAME_SURROGATE_BIT) != 0;
                        if ((attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                        {
                            if (loose) { Missed(Join(from, new string(name, 0, chars)), "A link to a folder is not copied."); return; }
                            if (link) { Interlocked.Increment(ref LinksLeft); return; }   // leads elsewhere: not followed
                            string child = new string(name, 0, chars);
                            int sub = AddFolder(Join(from, child), Join(to, child), d, created, modified, attributes, same ? FolderSame : (byte)0);
                            lock (queue) { queue.Enqueue(sub); Monitor.Pulse(queue); }
                            return;
                        }
                        const uint ownWay = Native.FILE_ATTRIBUTE_REPARSE_POINT | Native.FILE_ATTRIBUTE_ENCRYPTED |
                            Native.FILE_ATTRIBUTE_COMPRESSED | Native.FILE_ATTRIBUTE_SPARSE_FILE | Native.FILE_ATTRIBUTE_OFFLINE |
                            Native.FILE_ATTRIBUTE_RECALL_ON_OPEN | Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;
                        // (tag: the size of a file's extended attributes where it is no link)
                        byte flags = (attributes & ownWay) != 0 || tag != 0 ? Special : (byte)0;
                        string renamed = null;
                        if (loose && newNames.Count > 0) newNames.TryGetValue(Join(from, new string(name, 0, chars)), out renamed);
                        if (renamed != null) flags |= Renamed;
                        if (there != null && there.TryGetValue(renamed ?? new string(name, 0, chars), out var taken))
                        {
                            flags |= There;
                            bool leave = Clash == CopyClash.Skip || Clash == CopyClash.ReplaceOlder && taken.Modified >= modified;
                            if (leave) flags |= Leave;
                            else if (Clash != CopyClash.KeepBoth)
                            {
                                Interlocked.Increment(ref Replaced);
                                Interlocked.Add(ref ReplacedBytes, taken.Size);
                            }
                        }
                        int i = part.Add(name, chars, size, created, modified, attributes, flags);
                        if (renamed != null)
                            lock (this) (NewNames ??= new Dictionary<long, string>())[Key(partIndex, i)] = renamed;
                        foundFiles++;
                        foundBytes += size;
                    }
                    if (only == null) Each(source, from, buffer, null, Take);
                    else
                        foreach (string name in only)
                            if (!Each(source, from, buffer, name, Take)) Missed(Join(from, name), "It is no longer there.");
                }
                finally { Native.NtClose(source); }
            }
            lock (this) { PartOf[d] = partIndex; First[d] = first; Count[d] = part.Count - first; }
            Interlocked.Add(ref files, foundFiles);
            Interlocked.Add(ref bytes, foundBytes);
        }

        delegate void Entry(char* name, int chars, long size, long created, long modified, uint attributes, uint tag);

        /// <summary>Every entry of an open folder, or the one of the name <paramref name="only"/>.  False when nothing
        /// was listed.</summary>
        static bool Each(IntPtr folder, string path, byte* buffer, string only, Entry entry)
        {
            bool any = false, first = true;
            fixed (char* pattern = only)
            {
                var text = new Native.UNICODE_STRING
                {
                    Length = (ushort)((only?.Length ?? 0) * 2), MaximumLength = (ushort)((only?.Length ?? 0) * 2), Buffer = (IntPtr)pattern
                };
                for (;;)
                {
                    int status = Native.NtQueryDirectoryFile(folder, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, buffer, ListBuffer,
                        Native.FileFullDirectoryInformation, 0, only == null ? IntPtr.Zero : (IntPtr)(&text), (byte)(first ? 1 : 0));
                    first = false;
                    if (status == Native.STATUS_NO_MORE_FILES || status == Native.STATUS_NO_SUCH_FILE) return any;
                    if (status != 0) throw new IOException("This folder could not be listed: " + Message(status) + "\n" + path);
                    if ((long)io.Information == 0) return any;
                    for (byte* e = buffer; ;)
                    {
                        uint next = *(uint*)e;
                        int chars = *(int*)(e + 60) / 2;
                        char* name = (char*)(e + 68);
                        if (!(chars == 1 && name[0] == '.') && !(chars == 2 && name[0] == '.' && name[1] == '.'))
                        {
                            any = true;
                            entry(name, chars, *(long*)(e + 40), *(long*)(e + 8), *(long*)(e + 24), *(uint*)(e + 56), *(uint*)(e + 64));
                        }
                        if (next == 0) break;
                        e += next;
                    }
                    if (only != null) return any;
                }
            }
        }

        /// <summary>Sums up what will be written and what is left, once the listing is done.</summary>
        void Total()
        {
            Files = Bytes = Kept = KeptBytes = Room = 0;
            for (int d = 0; d < Folders; d++)
            {
                var part = Parts[PartOf[d]];
                bool same = (FolderFlags[d] & FolderSame) != 0;
                for (int i = First[d], end = First[d] + Count[d]; i < end; i++)
                {
                    if ((part.Flags[i] & Leave) != 0) { Kept++; KeptBytes += part.Size[i]; continue; }
                    Files++;
                    Bytes += part.Size[i];
                    if (!same) Room += (part.Size[i] + 4095) & ~4095L;      // (a file takes whole clusters)
                }
            }
        }

        internal string PathOf(int folder, Part part, int i) => Join(From[folder], part.Name(i));

        /// <summary>A name in a folder ("C:\" already ends in its \).</summary>
        internal static string Join(string folder, string name) =>
            folder.Length > 0 && folder[folder.Length - 1] == '\\' ? folder + name : folder + "\\" + name;
    }
}
