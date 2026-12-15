using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// A made-up NTFS index for testing the Fast scan and the Fast refresh without administrator rights.  A small
    /// model of a file system (files, folders, hard links, files spread over extension records, system files) is
    /// written out as real index records - headers, sector fix-ups, attributes, attribute lists - which the scanner
    /// reads from memory.  The model also says what a correct scan must list, and, for every change made to it, which
    /// file ids Windows' record of changes would name (the file and its folder; never an extension record).
    ///
    /// What it proves: that reading only the named records gives the same result as reading everything.  What it does
    /// not: that the records are read the way NTFS writes them - the same code wrote and reads them here.  That part
    /// is checked on a real drive by --verify-fast-refresh.
    /// </summary>
    sealed class SyntheticMft
    {
        internal const int Rec = 1024;
        const int Cluster = 4096, NamesInBase = 2, NamesPerExt = 3;
        const uint SI = 0x10, LIST = 0x20, NAME = 0x30, DATA = 0x80, INDEX = 0xA0;

        sealed class Name
        {
            public int Parent;
            public ushort ParentSeq;
            public string Text;
            public byte Space = 1;      // 1 = Win32, 2 = DOS (8.3), 3 = both
        }

        sealed class Node
        {
            public int No;
            public bool Dir;
            public readonly List<Name> Names = new List<Name>();
            public long Size, Alloc, Time, Stream, Index;   // Stream: a named stream; Index: a folder's own index
            public uint Attr;
            public bool DataOutside;                        // the data attribute sits in an extension record
            public bool NamesOut;                           // the base record holds no long name: all of them are in extension records
            public readonly List<int> Ext = new List<int>();
            public bool System;
        }

        readonly Random _rnd;
        readonly bool _bitmap;
        Node[] _slot = new Node[64];
        ushort[] _seq = new ushort[64];
        bool[] _used = new bool[64];        // record in use (a file, an extension record, or a reserved one)
        bool[] _everUsed = new bool[64];
        int _records = 24;
        readonly Stack<int> _free = new Stack<int>();
        long _clock = 131000000000000000;
        bool _reuse;                        // the record freed last is the next one handed out
        int _names;
        /// <summary>File ids Windows would have recorded since the last <see cref="TakeJournal"/>.</summary>
        readonly HashSet<long> _journal = new HashSet<long>();
        public int Windows, WinSxS, System32, Users, Extend, Stale, Journal, Big, Many;

        public SyntheticMft(int seed, bool bitmap)
        {
            _rnd = new Random(seed);
            _bitmap = bitmap;
            string[] sys = { "$MFT", "$MFTMirr", "$LogFile", "$Volume", "$AttrDef", ".", "$Bitmap", "$Boot", "$BadClus", "$Secure", "$UpCase", "$Extend" };
            for (int r = 0; r < 16; r++)
            {
                _used[r] = _everUsed[r] = true;
                _seq[r] = (ushort)(r == 0 ? 1 : r);
                if (r >= sys.Length) continue;          // 12-15: in use, without a name
                var n = new Node { No = r, Dir = r == 5 || r == 11, Time = ++_clock, System = true, Attr = 6, Alloc = r == 5 || r == 11 ? 0 : 4096 * (r + 1), Index = r == 5 ? 8192 : 0 };
                n.Size = n.Alloc;
                n.Names.Add(new Name { Parent = 5, ParentSeq = 5, Text = sys[r], Space = 3 });
                _slot[r] = n;
            }
            Extend = 11;
            Journal = Create(Extend, false, "$UsnJrnl", 1 << 20, journal: false);
            _slot[Journal].System = true;
            Create(Extend, false, "$ObjId", 0, journal: false);
            Windows = Create(5, true, "Windows");
            WinSxS = Create(Windows, true, "WinSxS");
            System32 = Create(Windows, true, "System32");
            int pkg = Create(WinSxS, true, "amd64_pkg_31bf3856ad364e35");
            int users = Users = Create(5, true, "Users");
            // component files: one name in WinSxS, one outside, either of them first
            for (int i = 0; i < 12; i++)
            {
                bool storeFirst = i % 2 == 0;
                int f = Create(storeFirst ? pkg : System32, false, storeFirst ? "comp" + i + ".store.dll" : "comp" + i + ".dll", 20000 + i * 4096);
                AddName(f, storeFirst ? System32 : pkg, storeFirst ? "comp" + i + ".dll" : "comp" + i + ".store.dll");
                if (i % 5 == 0) AddName(f, pkg, "comp" + i + ".copy.dll");
            }
            var dirs = new List<int> { users, 5 };
            for (int i = 0; i < 40; i++) dirs.Add(Create(dirs[_rnd.Next(dirs.Count)], true, null));
            for (int i = 0; i < 260; i++) Create(dirs[_rnd.Next(dirs.Count)], false, null, _rnd.Next(1, 500000));
            Big = Create(users, false, "disk.vhdx", 64L << 20);
            // a file with so many names that they need several extension records, and a list stored outside the record
            Many = Create(users, false, "links.bin", 300000);
            for (int i = 0; i < 8; i++) AddName(Many, dirs[_rnd.Next(dirs.Count)], "link" + i + ".bin");
            // Files whose base record holds no long name (only the 8.3 name, or none): every long name is in an
            // extension record, and which of them the file is counted at must not depend on the order of reading.
            for (int i = 0; i < 12; i++)
            {
                int home = i % 3 == 0 ? pkg : dirs[_rnd.Next(dirs.Count)];
                int f = Create(home, false, "spread" + i + ".dat", 30000 + i * 5000);
                var n = _slot[f];
                n.NamesOut = true;
                if (i % 2 == 0) n.Names.Add(new Name { Parent = home, ParentSeq = _seq[home], Text = "SPREAD~" + (i % 9 + 1) + ".DAT", Space = 2 });
                Fit(n);
                for (int k = 0; k < 1 + i % 6; k++) AddName(f, dirs[_rnd.Next(dirs.Count)], "spread" + i + "-" + k + ".dat");
            }
            // see MakeStale
            Stale = Create(users, false, "stale.tmp", 5000);
            _journal.Clear();
        }

        // ------------------------------------------------------------------ the model

        ulong Ref(int r) => (ulong)(uint)r | ((ulong)_seq[r] << 48);
        long Id(int r) => (long)Ref(r);
        void Note(int file, int folder) { _journal.Add(Id(file)); _journal.Add(Id(folder)); }

        public long[] TakeJournal()
        {
            var a = _journal.ToArray();
            _journal.Clear();
            return a;
        }

        int Take()
        {
            int r;
            if (_free.Count > 0 && (_reuse || _rnd.Next(4) != 0)) r = _free.Pop();
            else
            {
                r = _records++;
                if (_records > _slot.Length)
                {
                    Array.Resize(ref _slot, _slot.Length * 2);
                    Array.Resize(ref _seq, _slot.Length);
                    Array.Resize(ref _used, _slot.Length);
                    Array.Resize(ref _everUsed, _slot.Length);
                }
                _seq[r] = 1;
            }
            _used[r] = _everUsed[r] = true;
            return r;
        }

        void Release(int r)
        {
            _slot[r] = null;
            _used[r] = false;
            _seq[r]++;                  // the next use of the record is told apart from this one
            _free.Push(r);
        }

        /// <summary>Gives a file as many extension records as its names, data and stream need.</summary>
        void Fit(Node n)
        {
            int outside = n.NamesOut ? n.Names.Count(x => x.Space != 2) : Math.Max(0, n.Names.Count - NamesInBase);
            int need = (outside + NamesPerExt - 1) / NamesPerExt;
            if (need == 0 && (n.DataOutside || n.Stream > 0)) need = 1;
            while (n.Ext.Count < need) n.Ext.Add(Take());
            while (n.Ext.Count > need)
            {
                Release(n.Ext[n.Ext.Count - 1]);
                n.Ext.RemoveAt(n.Ext.Count - 1);
            }
        }

        /// <summary>Which record a name is written to: -1 = the base record, otherwise the number of the extension record in the file's list.</summary>
        static int SlotOf(Node n, int i)
        {
            if (!n.NamesOut) return i < NamesInBase ? -1 : (i - NamesInBase) / NamesPerExt;
            if (n.Names[i].Space == 2) return -1;
            int before = 0;
            for (int j = 0; j < i; j++)
                if (n.Names[j].Space != 2) before++;
            return before / NamesPerExt;
        }

        /// <summary>A file's names in the order a scan takes them: those in the base record, then those in the
        /// extension records by record number.</summary>
        static List<Name> Ordered(Node n) =>
            Enumerable.Range(0, n.Names.Count).Select(i => new { Name = n.Names[i], Slot = SlotOf(n, i), I = i })
                .OrderBy(t => t.Slot < 0 ? -1 : n.Ext[t.Slot]).ThenBy(t => t.I).Select(t => t.Name).ToList();

        // Now and then a name with letters beyond English: of Latin-1 (one byte a letter in the scan) and beyond it
        // (kept apart, two bytes a letter), so every step of the Fast scan meets both.
        string NewName(bool dir)
        {
            int k = ++_names;
            string letters = k % 13 == 0 ? " été" : k % 17 == 0 ? " 日本" : k % 19 == 0 ? " 😀" : "";
            return (dir ? "dir" : "file") + k + letters + (dir ? "" : new[] { ".txt", ".bin", ".log", "" }[_rnd.Next(4)]);
        }

        int Create(int parent, bool dir, string name, long size = 0, bool journal = true, int at = -1)
        {
            int r = at;
            if (r < 0) r = Take();
            else _used[r] = _everUsed[r] = true;
            var n = new Node { No = r, Dir = dir, Time = ++_clock, Size = size, Alloc = dir ? 0 : (size + 4095) / 4096 * 4096, Index = dir && _rnd.Next(3) == 0 ? 4096 : 0 };
            if (!dir && size <= 200 && size > 0) n.Alloc = 0;   // small enough to live inside the record
            n.Names.Add(new Name { Parent = parent, ParentSeq = _seq[parent], Text = name ?? NewName(dir) });
            if (!dir && name == null && _rnd.Next(12) == 0)
            {
                // a long name with its 8.3 twin: only the long one is listed
                n.Names[0].Text = "A long file name " + _names + ".txt";
                n.Names.Insert(1, new Name { Parent = parent, ParentSeq = _seq[parent], Text = "ALONGF~" + (_names % 9 + 1) + ".TXT", Space = 2 });
            }
            _slot[r] = n;
            Fit(n);
            _slot[parent].Time = ++_clock;
            if (journal) Note(r, parent);
            return r;
        }

        void AddName(int file, int folder, string text)
        {
            var n = _slot[file];
            n.Names.Add(new Name { Parent = folder, ParentSeq = _seq[folder], Text = text });
            Fit(n);
            _slot[folder].Time = ++_clock;
            Note(file, folder);
        }

        void Delete(int r)
        {
            var n = _slot[r];
            foreach (var name in n.Names)
            {
                Note(r, name.Parent);
                if (_slot[name.Parent] != null) _slot[name.Parent].Time = ++_clock;
            }
            foreach (int e in n.Ext) Release(e);
            Release(r);
        }

        IEnumerable<int> ChildrenOf(int dir) =>
            Enumerable.Range(0, _records).Where(r => _slot[r] != null && r != dir && _slot[r].Names.Any(x => x.Parent == dir && x.ParentSeq == _seq[dir]));

        void DeleteTree(int dir)
        {
            foreach (int c in ChildrenOf(dir).ToList())
            {
                if (_slot[c] == null) continue;
                if (_slot[c].Dir) DeleteTree(c);
                else if (_slot[c].Names.Count > 1 && _slot[c].Names.Any(x => x.Parent != dir))
                {
                    // a file with another name elsewhere only loses its names in this folder
                    _slot[c].Names.RemoveAll(x => x.Parent == dir);
                    Fit(_slot[c]);
                    Note(c, dir);
                }
                else Delete(c);
            }
            Delete(dir);
        }

        bool IsBelow(int r, int ancestor)
        {
            for (int guard = 0; guard < 200 && r != 5; guard++)
            {
                if (r == ancestor) return true;
                if (_slot[r] == null) return false;
                r = _slot[r].Names[0].Parent;
            }
            return ancestor == 5;
        }

        bool Plain(int r) => _slot[r] != null && !_slot[r].System && r != Windows && r != WinSxS && r != System32 && r != Users && r != Stale && r != Big && r != Many && r != 5;

        int Pick(bool dir)
        {
            for (int attempt = 0; attempt < 400; attempt++)
            {
                int r = _rnd.Next(16, _records);
                if (Plain(r) && _slot[r].Dir == dir && !IsBelow(r, WinSxS) && !IsBelow(r, Extend)) return r;
            }
            return -1;
        }

        /// <summary>One random change, as a program would make it.  Returns a short description.</summary>
        public string Change()
        {
            int kind = _rnd.Next(100);
            int dir = Pick(true), file = Pick(false);
            if (dir < 0) { Create(5, true, null); return "new folder"; }
            if (_rnd.Next(10) == 0)
            {
                var m = _slot[Many];
                if (m.Names.Count < 10)
                {
                    AddName(Many, dir, NewName(false));
                    return "name added to a file with many names";
                }
                var gone = m.Names[m.Names.Count - 1];
                m.Names.Remove(gone);
                Fit(m);
                _slot[gone.Parent].Time = ++_clock;
                Note(Many, gone.Parent);
                return "name removed from a file with many names";
            }
            if (file < 0) kind = 0;
            if (kind < 22) { Create(dir, false, null, _rnd.Next(1, 900000)); return "new file"; }
            if (kind < 36) { Create(_rnd.Next(3) == 0 ? 5 : dir, true, null); return "new folder"; }
            if (kind < 50) { Delete(file); return "file deleted"; }
            if (kind < 53) { DeleteTree(dir); return "folder deleted with everything in it"; }
            var n = _slot[file];
            if (kind < 63)
            {
                var first = n.Names[0];
                first.Text = NewName(false);
                if (n.Names.Count > 1 && n.Names[1].Space == 2) n.Names.RemoveAt(1);
                Fit(n);
                _slot[first.Parent].Time = ++_clock;
                Note(file, first.Parent);
                return "file renamed";
            }
            if (kind < 70)
            {
                // moved to another folder
                var first = n.Names[0];
                Note(file, first.Parent);
                _slot[first.Parent].Time = ++_clock;
                n.Names.RemoveAll(x => x.Space == 2);
                first.Parent = dir;
                first.ParentSeq = _seq[dir];
                Fit(n);
                _slot[dir].Time = ++_clock;
                Note(file, dir);
                return "file moved";
            }
            if (kind < 75)
            {
                int target = Pick(true);
                if (target >= 0 && target != dir && !IsBelow(target, dir))
                {
                    var first = _slot[dir].Names[0];
                    Note(dir, first.Parent);
                    _slot[first.Parent].Time = ++_clock;
                    first.Parent = target;
                    first.ParentSeq = _seq[target];
                    _slot[target].Time = ++_clock;
                    Note(dir, target);
                }
                return "folder moved with everything in it";
            }
            if (kind < 85)
            {
                n.Size += _rnd.Next(1, 2000000);
                n.Alloc = (n.Size + 4095) / 4096 * 4096;
                n.Time = ++_clock;
                if (_rnd.Next(3) == 0) n.DataOutside = !n.DataOutside;
                if (_rnd.Next(4) == 0) n.Stream = n.Stream == 0 ? 8192 : 0;
                Fit(n);
                Note(file, n.Names[0].Parent);
                return "file written";
            }
            if (kind < 94)
            {
                if (n.Names.Count < 10) AddName(file, dir, NewName(false));
                return "hard link added";
            }
            if (n.Names.Count(x => x.Space != 2) > 1)
            {
                var gone = n.Names.Last(x => x.Space != 2);
                n.Names.Remove(gone);
                Fit(n);
                _slot[gone.Parent].Time = ++_clock;
                Note(file, gone.Parent);
                return "hard link removed";
            }
            _slot[dir].Attr ^= 2;       // a folder hidden or shown
            Note(dir, _slot[dir].Names[0].Parent);
            return "folder attribute changed";
        }

        /// <summary>Changes Windows records nothing about: its own files, and a file some program keeps open.</summary>
        public void SilentChange()
        {
            var j = _slot[Journal];
            j.Size += 4096;
            j.Alloc = j.Size;
            j.Time = ++_clock;
            var b = _slot[Big];
            b.Size += 1 << 20;
            b.Alloc = b.Size;
            _slot[9].Size += 512;       // $Secure
        }

        /// <summary>
        /// Deletes a file (which Windows records) and lets another file take the freed record as an extension record,
        /// holding its data - without a word about that second file.  Reading the freed record again must not leave
        /// the second file half old, half new.
        /// </summary>
        public bool TakeOverSilently()
        {
            int gone = -1, other = -1;
            for (int attempt = 0; attempt < 400 && (gone < 0 || other < 0 || gone == other); attempt++)
            {
                int r = Pick(false);
                if (r < 0) continue;
                if (gone < 0 || gone == other) gone = r;
                else if (_slot[r].Ext.Count == 0 && _slot[r].Alloc > 0 && _slot[r].Names.Count == 1) other = r;
            }
            if (gone < 0 || other < 0 || gone == other) return false;
            Delete(gone);
            _reuse = true;
            _slot[other].DataOutside = true;
            Fit(_slot[other]);
            _reuse = false;
            return _slot[other].Ext.Count == 1 && _slot[other].Ext[0] == gone;
        }

        /// <summary>
        /// Points the test file's name at the NEXT use of a folder record: until the record is used again the file
        /// belongs nowhere (a scan lists it under "Orphaned files").
        /// </summary>
        public void MakeStale()
        {
            int victim = Create(Users, true, "soon-gone");
            var name = _slot[Stale].Names[0];
            name.Parent = victim;
            name.ParentSeq = (ushort)(_seq[victim] + 1);
            Note(Stale, victim);
        }

        /// <summary>
        /// Deletes that folder and uses its record for a new folder, without touching the test file: from then on the
        /// file belongs in the new folder, though nothing was recorded about the file itself.
        /// </summary>
        public int ReuseFolderOfStale()
        {
            int old = _slot[Stale].Names[0].Parent;
            DeleteTree(old);
            var others = _free.Where(r => r != old).Reverse().ToList();
            _free.Clear();
            foreach (int r in others) _free.Push(r);
            return Create(5, true, "reused", at: old);
        }

        // ------------------------------------------------------------------ what a correct scan lists

        public sealed class Entry
        {
            public bool Dir, Link;
            public long Size, Alloc;
        }

        bool Valid(Name x) => x.Parent >= 0 && x.Parent < _records && _slot[x.Parent] != null && _slot[x.Parent].Dir && _seq[x.Parent] == x.ParentSeq;

        string PathOf(int r, int depth = 0)
        {
            if (r == 5) return "X:";
            var n = _slot[r];
            if (n == null || depth > 100) return null;
            var first = First(n);
            if (!Valid(first)) return "X:\\<Orphaned files>\\" + first.Text;
            string p = PathOf(first.Parent, depth + 1);
            return p == null ? null : p + "\\" + first.Text;
        }

        bool InStore(int folder)
        {
            for (int guard = 0; guard < 200 && folder != 5 && _slot[folder] != null; guard++)
            {
                if (folder == WinSxS) return true;
                folder = _slot[folder].Names[0].Parent;
            }
            return false;
        }

        /// <summary>The name a file is counted at: its first, unless that is in WinSxS and another is not.</summary>
        Name First(Node n)
        {
            var real = Ordered(n).Where(x => x.Space != 2).ToList();
            if (real.Count == 0) return n.Names[0];
            if (real.Count > 1 && InStore(real[0].Parent))
            {
                var outside = real.Skip(1).FirstOrDefault(x => !InStore(x.Parent));
                if (outside != null) return outside;
            }
            return real[0];
        }

        public Dictionary<string, Entry> Expected()
        {
            var d = new Dictionary<string, Entry>(StringComparer.Ordinal);
            for (int r = 0; r < _records; r++)
            {
                var n = _slot[r];
                if (n == null || r == 5) continue;
                var first = First(n);
                string path = PathOf(r);
                if (path == null) continue;
                d[path] = new Entry { Dir = n.Dir, Size = n.Dir ? 0 : n.Size, Alloc = n.Dir ? n.Index : n.Alloc + n.Stream };
                foreach (var x in n.Names)
                {
                    if (x == first || x.Space == 2 || !Valid(x)) continue;
                    string folder = PathOf(x.Parent);
                    if (folder != null) d[folder + "\\" + x.Text] = new Entry { Link = true };
                }
            }
            return d;
        }

        /// <summary>Compares what a scan lists with what the model says; returns the first few differences ("" = none).</summary>
        public string Check(FileTree t)
        {
            var want = Expected();
            var problems = new List<string>();
            int seen = 0;
            long files = 0;
            foreach (int id in t.Descendants(t.Root))
            {
                if (t.Has(id, NodeFlags.Virtual)) continue;
                string path = t.GetPath(id);
                seen++;
                if (!want.TryGetValue(path, out var e)) { problems.Add("not expected: " + path); continue; }
                bool dir = t.IsDir(id), link = t.Has(id, NodeFlags.LinkDuplicate);
                if (dir != e.Dir || link != e.Link) problems.Add("kind differs: " + path);
                else if (!dir && (t.Size[id] != e.Size || t.Alloc[id] != e.Alloc)) problems.Add($"size differs: {path} {t.Size[id]}/{e.Size}, on disk {t.Alloc[id]}/{e.Alloc}");
                if (!dir) files++;
            }
            if (seen != want.Count)
                foreach (var kv in want)
                    if (t.FindByPath(kv.Key) < 0 && problems.Count < 8) problems.Add("missing: " + kv.Key);
            long alloc = want.Values.Sum(e => e.Alloc) + _slot[5].Index;
            if (t.Alloc[t.Root] != alloc) problems.Add($"total on disk {t.Alloc[t.Root]:N0}, expected {alloc:N0}");
            if (t.Files[t.Root] != files) problems.Add("file count");
            return string.Join("; ", problems.Take(6));
        }

        public int Records => _records;
        public int Folders => Enumerable.Range(0, _records).Count(r => _slot[r] != null && _slot[r].Dir);
        public int NamesOutFiles => Enumerable.Range(0, _records).Count(r => _slot[r] != null && _slot[r].NamesOut && _slot[r].Ext.Count > 1);
        public int MostNames => Enumerable.Range(0, _records).Where(r => _slot[r] != null).Max(r => _slot[r].Names.Count);
        /// <summary>Counted while writing images: files spread over several records, and those whose list lies outside the record.</summary>
        public int Spread, ListsOutside;
        public int Live => Enumerable.Range(0, _records).Count(r => _slot[r] != null);
        public int ExtensionRecords => Enumerable.Range(0, _records).Where(r => _slot[r] != null).Sum(r => _slot[r].Ext.Count);
        public string PathOfRecord(int r) => PathOf(r);

        // ------------------------------------------------------------------ written out as an index

        /// <summary>One made-up index record (also used by DriveReadFixtures).</summary>
        internal sealed class Writer
        {
            public readonly byte[] B = new byte[Rec];
            int _pos = 0x38;
            ushort _id;
            public readonly List<(uint Type, ushort Id)> Attrs = new List<(uint, ushort)>();

            public Writer(int no, ushort seq, ushort flags, ulong baseRef)
            {
                B[0] = (byte)'F'; B[1] = (byte)'I'; B[2] = (byte)'L'; B[3] = (byte)'E';
                Put(4, 0x30, 2);
                Put(6, Rec / 512 + 1, 2);
                Put(0x10, seq, 2);
                Put(0x12, 1, 2);
                Put(0x14, 0x38, 2);
                Put(0x16, flags, 2);
                Put(0x1C, Rec, 4);
                Put(0x20, (long)baseRef, 8);
                Put(0x2C, no, 4);
            }

            public void Put(int at, long v, int bytes)
            {
                for (int i = 0; i < bytes; i++) B[at + i] = (byte)(v >> (8 * i));
            }

            int Begin(uint type, int headerAndValue, string name)
            {
                int len = (headerAndValue + 7) & ~7;
                if (_pos + len + 8 > Rec) throw new InvalidOperationException("the test record is full");
                int a = _pos;
                Put(a, type, 4);
                Put(a + 4, len, 4);
                B[a + 9] = (byte)(name?.Length ?? 0);
                Put(a + 0x0E, _id, 2);
                Attrs.Add((type, _id++));
                _pos += len;
                return a;
            }

            public void Resident(uint type, byte[] value)
            {
                int a = Begin(type, 0x18 + value.Length, null);
                Put(a + 0x0A, 0x18, 2);
                Put(a + 0x10, value.Length, 4);
                Put(a + 0x14, 0x18, 2);
                Array.Copy(value, 0, B, a + 0x18, value.Length);
            }

            /// <summary>A value stored outside the record: sizes in the header, then where it lies.  <paramref name="written"/>:
            /// how far it was ever written (-1: all of it).</summary>
            public void Outside(uint type, long alloc, long size, string name = null, long lcn = 0, int clusters = 0, long written = -1)
            {
                int nameBytes = (name?.Length ?? 0) * 2;
                int runs = 0x40 + ((nameBytes + 7) & ~7);
                int a = Begin(type, runs + 8, name);
                B[a + 8] = 1;
                Put(a + 0x0A, 0x40, 2);
                Put(a + 0x18, Math.Max(0, clusters - 1), 8);
                Put(a + 0x20, runs, 2);
                Put(a + 0x28, alloc, 8);
                Put(a + 0x30, size, 8);
                Put(a + 0x38, written >= 0 ? written : size, 8);
                for (int i = 0; i < (name?.Length ?? 0); i++) Put(a + 0x40 + i * 2, name[i], 2);
                if (clusters > 0)
                {
                    B[a + runs] = 0x31;             // a run: 1 byte of length, 3 bytes of position
                    B[a + runs + 1] = (byte)clusters;
                    Put(a + runs + 2, lcn, 3);
                }
            }

            public byte[] Done()
            {
                Put(_pos, 0xFFFFFFFF, 4);
                Put(0x18, _pos + 8, 4);
                Put(0x28, _id, 2);
                // sector fix-ups: the last two bytes of each 512-byte sector are swapped for a check value
                Put(0x30, 0x0042, 2);
                for (int k = 1; k <= Rec / 512; k++)
                {
                    B[0x30 + 2 * k] = B[k * 512 - 2];
                    B[0x30 + 2 * k + 1] = B[k * 512 - 1];
                    B[k * 512 - 2] = 0x42;
                    B[k * 512 - 1] = 0x00;
                }
                return B;
            }
        }

        static byte[] Info(long time, uint attr)
        {
            var v = new byte[0x30];
            for (int k = 0; k < 4; k++)
                for (int i = 0; i < 8; i++) v[k * 8 + i] = (byte)(time >> (8 * i));
            for (int i = 0; i < 4; i++) v[0x20 + i] = (byte)(attr >> (8 * i));
            return v;
        }

        byte[] NameValue(Name x)
        {
            var v = new byte[0x42 + x.Text.Length * 2];
            ulong parent = (ulong)(uint)x.Parent | ((ulong)x.ParentSeq << 48);
            for (int i = 0; i < 8; i++) v[i] = (byte)(parent >> (8 * i));
            v[0x40] = (byte)x.Text.Length;
            v[0x41] = x.Space;
            Encoding.Unicode.GetBytes(x.Text, 0, x.Text.Length, v, 0x42);
            return v;
        }

        /// <summary>The index as it would lie on a drive: in two pieces, with long attribute lists stored after it.</summary>
        public MftImage Image()
        {
            int table = (_records * Rec + Cluster - 1) / Cluster;
            int firstPiece = Math.Max(1, table / 2), gap = 5;
            var lists = new List<byte[]>();
            long listLcn = 2 + table + gap + 1;
            var records = new byte[_records][];
            var bitmap = new byte[(_records + 7) / 8 + 1];

            for (int r = 0; r < _records; r++)
            {
                if (_used[r]) bitmap[r >> 3] |= (byte)(1 << (r & 7));
                var n = _slot[r];
                if (n == null)
                {
                    if (records[r] != null) continue;       // an extension record, written with its file
                    if (!_everUsed[r]) continue;
                    // free, or in use without a name: what is left of an earlier file must not be read as one
                    var w0 = new Writer(r, _seq[r], (ushort)(_used[r] ? 1 : 0), 0);
                    w0.Resident(SI, Info(1, 0));
                    if (!_used[r]) w0.Resident(NAME, NameValue(new Name { Parent = 5, ParentSeq = 5, Text = "ghost" + r }));
                    records[r] = w0.Done();
                    continue;
                }
                // the parts, and which record each goes to
                var ext = n.Ext.Select(e => new Writer(e, _seq[e], 1, Ref(r))).ToList();
                var entries = new List<(uint Type, int Record, ushort Id)>();
                var w = new Writer(r, _seq[r], (ushort)(n.Dir ? 3 : 1), 0);
                w.Resident(SI, Info(n.Time, n.Attr));
                int listAt = w.Attrs.Count;
                // room for the list is kept by writing it last and letting the scanner find it by type
                var baseParts = new List<Action>();
                for (int i = 0; i < n.Names.Count; i++)
                {
                    var x = n.Names[i];
                    int slot = SlotOf(n, i);
                    if (slot < 0) baseParts.Add(() => w.Resident(NAME, NameValue(x)));
                    else ext[slot].Resident(NAME, NameValue(x));
                }
                Action<Writer> data = t =>
                {
                    if (n.Dir) return;
                    if (n.Alloc == 0) t.Resident(DATA, new byte[n.Size]);
                    else t.Outside(DATA, n.Alloc, n.Size);
                };
                if (n.DataOutside && ext.Count > 0) data(ext[0]);
                else baseParts.Add(() => data(w));
                if (n.Stream > 0 && ext.Count > 0) ext[ext.Count - 1].Outside(DATA, n.Stream, n.Stream - 100, "s");
                if (n.Dir && n.Index > 0) baseParts.Add(() => w.Outside(INDEX, n.Index, n.Index, "$I30"));

                if (ext.Count > 0)
                {
                    Spread++;
                    // what the list will say: every attribute and the record holding it
                    int inBase = 1 + Enumerable.Range(0, n.Names.Count).Count(i => SlotOf(n, i) < 0) + (n.DataOutside || n.Dir ? 0 : 1) + (n.Dir && n.Index > 0 ? 1 : 0);
                    var list = new List<byte>();
                    void Line(uint type, int record)
                    {
                        var e = new byte[0x20];
                        for (int i = 0; i < 4; i++) e[i] = (byte)(type >> (8 * i));
                        e[4] = 0x20;
                        e[7] = 0x1A;
                        ulong seg = Ref(record);
                        for (int i = 0; i < 8; i++) e[0x10 + i] = (byte)(seg >> (8 * i));
                        list.AddRange(e);
                    }
                    for (int i = 0; i < inBase; i++) Line(i == 0 ? SI : NAME, r);
                    foreach (var x in ext)
                        foreach (var a in x.Attrs) Line(a.Type, (int)BitConverter.ToUInt32(x.B, 0x2C));
                    // a short list sits in the record; a long one outside it
                    if (list.Count <= 8 * 0x20) w.Resident(LIST, list.ToArray());
                    else
                    {
                        ListsOutside++;
                        w.Outside(LIST, Cluster, list.Count, null, listLcn + lists.Count, 1);
                        lists.Add(list.ToArray());
                    }
                }
                foreach (var part in baseParts) part();
                records[r] = w.Done();
                for (int i = 0; i < ext.Count; i++) records[n.Ext[i]] = ext[i].Done();
            }

            var bytes = new byte[(listLcn + lists.Count + 1) * Cluster];
            for (int r = 0; r < _records; r++)
            {
                if (records[r] == null) continue;
                long at = (long)r * Rec;
                long cluster = at / Cluster;
                long lcn = cluster < firstPiece ? 2 + cluster : 2 + gap + cluster;
                Array.Copy(records[r], 0, bytes, lcn * Cluster + at % Cluster, Rec);
            }
            for (int i = 0; i < lists.Count; i++) Array.Copy(lists[i], 0, bytes, (listLcn + i) * Cluster, lists[i].Length);
            var runs = table > firstPiece
                ? new[] { new long[] { 0, 2, firstPiece }, new long[] { firstPiece, 2 + gap + firstPiece, table - firstPiece } }
                : new[] { new long[] { 0, 2, table } };
            return new MftImage { Bytes = bytes, Records = _records, MftRuns = runs, Bitmap = _bitmap ? bitmap : null };
        }

        // ------------------------------------------------------------------ the test

        /// <summary>Runs the whole comparison; appends one line per finding and returns the number of failures.</summary>
        public static int Run(StringBuilder sb, Action<bool, string> check)
        {
            int failures = 0;
            void Ok(bool ok, string what)
            {
                check(ok, what);
                if (!ok) failures++;
            }

            var map = NtfsMftScanner.ReadTestBitmap(1, 0);
            Ok(map != null && map.Length == 1024 && map[0] == 3 && map[512] == 5,
                "separate allocation map extents are read in logical order");
            Ok(NtfsMftScanner.ReadTestBitmap(0) == null && NtfsMftScanner.ReadTestBitmap(1) == null &&
                NtfsMftScanner.ReadTestBitmap(0, 0) == null && NtfsMftScanner.ReadTestBitmap(0, 2) == null,
                "gapped, overlapping or incomplete allocation maps never hide records");

            var pool = new TreeBuilder(16, 4096, false);
            int estimates = 0;
            pool.EstimateNameCapacity = needed => { estimates++; return needed / 2; };
            var longNames = Enumerable.Range(0, 12).Select(i => new string((char)('A' + i), 3000)).ToArray();
            System.Threading.Tasks.Parallel.For(0, longNames.Length, i => pool.SetName(i, longNames[i]));
            Ok(estimates == 1 && Enumerable.Range(0, longNames.Length).All(i =>
                pool.NameOf(i) == longNames[i]),
                "concurrent name writers preserve every name when a first-scan estimate is too small");

            // Live-only regions may come from NTFS. Deleted records still come from the disk,
            // including a mixed block, an incomplete final block and failed record queries.
            var recovery = MftBench.Make(40_975, out _, deleted: true, denseStart: true);
            using (var disk = NtfsMftScanner.FindDeletedInImage(recovery, null, 0))
            {
                // Three full live chunks, plus the last 15 live records (no cluster padding).
                foreach (var (mismatch, slow, expected) in new[] { (-1, false, 24576 + 15), (9000, false, 16384 + 15), (-1, true, 0) })
                {
                    using var warm = NtfsMftScanner.FindDeletedInImage(recovery, null, 0, queryLive: true, previousRecord: mismatch, stallFirstTwo: slow);
                    var a = disk.Files;
                    var b = warm.Files;
                    Ok(warm.QueriedBytes == expected * recovery.RecordSize && disk.BytesRead == warm.BytesRead &&
                        a.Count > 0 && a.Count == b.Count && a.RecState.SequenceEqual(b.RecState) && a.RecSeq.SequenceEqual(b.RecSeq) &&
                        a.RecParent.SequenceEqual(b.RecParent) && a.RecParentSeq.SequenceEqual(b.RecParentSeq) &&
                        a.Inline.SequenceEqual(b.Inline) && Enumerable.Range(0, a.Count).All(i =>
                            a.Record[i] == b.Record[i] && a.PathOf(i, out _) == b.PathOf(i, out _) && a.Class[i] == b.Class[i]),
                        "undelete keeps every record, name, parent, status and byte with " +
                        (slow ? "two slow queries" : mismatch < 0 ? "warm live records" : "a live ordinal mismatch and disk fallback"));
                }
            }

            // An empty stretch within a read, then live records including one in the final partial cluster.
            // Scanning the record headers without the bitmap is an independent reference for the read plan.
            var sparse = MftBench.Make(16_391, out _, deleted: true);
            unsafe
            {
                var copy = new byte[sparse.RecordSize];
                Array.Copy(sparse.Bytes, 2 * sparse.ClusterSize, copy, 0, copy.Length);
                fixed (byte* rec = copy)
                {
                    Ok(NtfsMftScanner.NormalizeQueriedRecord(rec, copy.Length) &&
                       NtfsMftScanner.NormalizeQueriedRecord(rec, copy.Length), "NTFS record queries accept both stored and restored sector trailers");
                    copy[510] ^= 0x80;
                    Ok(!NtfsMftScanner.NormalizeQueriedRecord(rec, copy.Length), "NTFS record queries reject inconsistent sector trailers");
                    copy[4] = 0xFF;
                    copy[5] = 0xFF;
                    Ok(!NtfsMftScanner.NormalizeQueriedRecord(rec, copy.Length), "NTFS record queries reject an invalid update sequence array");
                }
            }
            var reference = new ScanProgress();
            var planned = NtfsMftScanner.ScanImage(sparse, progress: reference);
            bool SameProgress(ScanProgress p) => p.BytesRead == reference.BytesRead && p.BytesToRead == reference.BytesToRead &&
                p.Files == reference.Files && p.Dirs == reference.Dirs && p.Bytes == reference.Bytes;
            var progress = new ScanProgress();
            var queried = NtfsMftScanner.ScanQueriedImage(sparse, -1, out long supplied, progress);
            Ok(supplied > 0 && supplied == progress.BytesToRead && SameProgress(progress) &&
               Differences(queried, planned) == "",
               "a full NTFS record query rebuilds the same tree and refresh state across gaps and a partial last cluster");
            // NTFS may respond with the previous occupied record if an entry disappeared after the bitmap was read.
            progress = new ScanProgress();
            var mixed = NtfsMftScanner.ScanQueriedImage(sparse, 16, out supplied, progress);
            Ok(supplied > 0 && supplied < progress.BytesToRead && SameProgress(progress) && Differences(mixed, planned) == "",
               "an NTFS ordinal mismatch retries the whole chunk from disk and counts it only once");
            progress = new ScanProgress();
            var cold = NtfsMftScanner.ScanQueriedImage(sparse, -1, out supplied, progress, stallFirstTwo: true);
            Ok(supplied == 0 && SameProgress(progress) && Differences(cold, planned) == "",
               "two slow NTFS queries keep the rest of a full scan on the sequential reader");
            sparse.Bitmap = null;
            Ok(TreeDiff.Compare(planned, NtfsMftScanner.ScanImage(sparse)).Same,
               "Fast scan across long empty stretches and a partial last cluster matches reading the entire index");

            foreach (bool bitmap in new[] { true, false })
            {
                var lab = new SyntheticMft(bitmap ? 7 : 11, bitmap);
                string how = bitmap ? "" : " (index without its in-use map)";
                var img = lab.Image();
                var full = NtfsMftScanner.ScanImage(img);
                string wrong = lab.Check(full);
                Ok(wrong == "" && full.Mft != null, $"a made-up index of {lab.Records} records ({lab.Live} files and folders, {lab.ExtensionRecords} extension records) is listed as the model says{how}" + (wrong == "" ? "" : " - " + wrong));
                if (bitmap)
                {
                    Ok(full.FindByPath(@"X:\Windows\System32\comp0.dll") is int c0 && c0 >= 0 && !full.Has(c0, NodeFlags.LinkDuplicate) && full.Alloc[c0] > 0 &&
                       full.FindByPath(@"X:\Windows\WinSxS\amd64_pkg_31bf3856ad364e35\comp0.store.dll") is int c1 && c1 >= 0 && full.Has(c1, NodeFlags.LinkDuplicate),
                       "a component file is counted at its name outside WinSxS, whichever name comes first in the record");
                    Ok(full.FindByPath(@"X:\$Extend\$UsnJrnl") is int j && j >= 0 && full.Has(j, NodeFlags.Metadata), "NTFS' own files are marked as such");

                    // Several folders scanned together take what a Fast scan read of each drive - the whole drive, or a
                    // folder inside it - into one tree: index-shaped trees (empty records, orphans, NTFS' own files)
                    // must come through whole.
                    int sys = full.FindByPath(@"X:\Windows\System32");
                    var both = FileTree.Combine(new List<(FileTree Tree, int Node, string Path)> { (full, full.Root, @"X:\"), (full, sys, @"Y:\Copy of System32") },
                        @"X:\|Y:\Copy of System32", full.Metric, 30);
                    int Wrong(FileTree t, IEnumerable<int> ids) => ids.Count(i => t.FindByPath(t.GetPath(i)) != i);
                    int wrongFull = Wrong(full, full.Descendants(full.Root)), wrongSys = sys < 0 ? 0 : Wrong(full, full.Descendants(sys));
                    int wrongBoth = Wrong(both, both.Descendants(both.Root));
                    string st = both.CheckStructure();
                    Ok(sys >= 0 && st == "" && both.Parts.Length == 2 &&
                       both.Alloc[both.Root] == full.Alloc[full.Root] + full.Alloc[sys] && both.Files[both.Root] == full.Files[full.Root] + full.Files[sys] &&
                       wrongBoth == wrongFull + wrongSys && both.FindByPath(@"Y:\Copy of System32\comp0.dll") >= 0,
                       $"a drive and a folder of a made-up index make one sound tree (structure {(st == "" ? "sound" : st)}; paths that do not lead back: {wrongBoth} = {wrongFull} + {wrongSys} as in the index)");
                }

                if (bitmap)
                {
                    // Several readers at once, the index handed out in small pieces: which reader meets which record
                    // first changes from run to run, the listing must not.
                    NtfsMftScanner.ChunkBytesForTests = 8192;
                    int differing = 0;
                    string firstDiffering = "";
                    try
                    {
                        for (int i = 0; i < 8; i++)
                        {
                            string w = lab.Check(NtfsMftScanner.ScanImage(img, keepState: false));
                            if (w == "") continue;
                            differing++;
                            if (firstDiffering == "") firstDiffering = w;
                        }
                    }
                    finally { NtfsMftScanner.ChunkBytesForTests = 0; }
                    Ok(differing == 0, "read in small pieces by several readers at once, eight times over: the same listing every time" + (differing == 0 ? "" : $" - {differing} of 8 differ: {firstDiffering}"));
                }

                // nothing changed: the same scan comes back
                var same = NtfsMftScanner.RefreshImage(full, img, new long[0], out string why);
                Ok(ReferenceEquals(same, full), "a refresh with nothing changed keeps the scan as it is" + how + (same == null ? " - " + why : ""));

                // rounds of random changes; every refresh starts from the refresh before it
                var current = full;
                if (bitmap)
                {
                    var cache = Path.Combine(Path.GetTempPath(), "spacetide-mft-" + Guid.NewGuid().ToString("N") + ".scan");
                    try
                    {
                        full.Mft.SaveWithTree = true;
                        full.Mft.JournalId = 123;
                        // first as the format before names were one byte a letter, which a saved scan may still be in
                        ScanCache.SaveTwoBytesForTests = true;
                        try { ScanCache.SaveFile(full, cache); }
                        finally { ScanCache.SaveTwoBytesForTests = false; }
                        var older = ScanCache.Load(cache, 30);
                        var olderAgain = NtfsMftScanner.RefreshImage(older, img, new long[0], out string whyOlder);
                        Ok(older.Mft?.JournalId == 123 && ReferenceEquals(olderAgain, older) && lab.Check(older) == "" &&
                           older.WideNames.Length > 0 && older.Mft.WideLength == older.WideNames.Length,
                            "a Fast scan saved in the earlier format (two bytes a letter) opens with every name and verifies the unchanged image" +
                            (olderAgain == null ? " - " + whyOlder : ""));
                        ScanCache.SaveFile(full, cache);
                        current = ScanCache.Load(cache, 30);
                        var reopened = NtfsMftScanner.RefreshImage(current, img, new long[0], out why);
                        Ok(current.Mft?.JournalId == 123 && ReferenceEquals(reopened, current) && lab.Check(current) == "" && current.WideNames.Length > 0,
                            "a saved Fast scan verifies the unchanged image after reload, including hard links, extension records and names beyond Latin-1");
                        using (var f = new FileStream(cache, FileMode.Open, FileAccess.ReadWrite))
                        {
                            f.Position = f.Length - 16;
                            int b = f.ReadByte();
                            f.Position--;
                            f.WriteByte((byte)(b ^ 1));
                        }
                        bool rejected = false;
                        try { ScanCache.Load(cache, 30); } catch (InvalidDataException) { rejected = true; }
                        Ok(rejected, "a damaged saved baseline cannot be used to verify the drive");
                    }
                    finally { File.Delete(cache); }
                }
                lab.Spread = lab.ListsOutside = 0;
                int rounds = 30, bad = 0, changes = 0, read = 0, grew = 0, more = 0;
                string firstBad = "";
                var kinds = new HashSet<string>();
                for (int round = 1; round <= rounds; round++)
                {
                    int before = lab.Records;
                    int n = 1 + lab._rnd.Next(round % 5 == 0 ? 120 : 25);
                    for (int i = 0; i < n; i++) kinds.Add(lab.Change());
                    if (round % 3 == 0) lab.SilentChange();
                    changes += n;
                    if (lab.Records > before) grew++;
                    img = lab.Image();
                    var refreshed = NtfsMftScanner.RefreshImage(current, img, lab.TakeJournal(), out why);
                    var again = NtfsMftScanner.ScanImage(img);
                    string problem = refreshed == null ? "declined: " + why : Differences(refreshed, again);
                    if (problem == "" && (wrong = lab.Check(refreshed)) != "") problem = "not what the model says: " + wrong;
                    if (problem != "")
                    {
                        bad++;
                        if (firstBad == "") firstBad = $"round {round}: {problem}";
                        current = again;
                        continue;
                    }
                    read += refreshed.Mft.LastRead.Length;
                    if (refreshed.RefreshNote.Contains(" 0 extension and base records")) more--;
                    more++;
                    current = refreshed;
                }
                Ok(bad == 0, $"{rounds} refreshes in a row, {changes:N0} changes of {kinds.Count} kinds: each equals a full scan entry for entry{how}" +
                             (bad == 0 ? $" ({read / rounds:N0} of {lab.Records:N0} records read per refresh on average; the index grew {grew} times; {more} refreshes had to fetch extension or base records; " +
                                         $"per image about {lab.Spread / rounds} files spread over several records, {lab.ListsOutside / rounds} with the list outside the record; up to {lab.MostNames} names per file, {lab.NamesOutFiles} files with all long names spread over several extension records, {lab.Folders} folders at the end)" : " - " + firstBad));
                if (!bitmap) continue;

                // what the app removed itself, when the drive does not agree: the drive wins
                int pf = lab.Pick(false), pd = lab.Pick(true);
                int victim = pf < 0 ? -1 : current.FindByPath(lab.PathOfRecord(pf));
                int folder = pd < 0 ? -1 : current.FindByPath(lab.PathOfRecord(pd));
                if (victim >= 0 && folder >= 0)
                {
                    current.Remove(folder);
                    if (current.IsAlive(victim)) current.AdjustFile(victim, 0, 0);
                    var back = NtfsMftScanner.RefreshImage(current, img, new long[0], out why);
                    string problem = back == null ? "declined: " + why : ReferenceEquals(back, current) ? "nothing was read again" : Differences(back, NtfsMftScanner.ScanImage(img));
                    Ok(problem == "", "entries the app removed or changed itself are read from the index again" + (problem == "" ? "" : " - " + problem));
                    if (back != null) current = back;
                }
                else Ok(false, $"the test's own file was not found in the scan ({pf}: {(pf < 0 ? "" : lab.PathOfRecord(pf))} -> {victim}; {pd}: {(pd < 0 ? "" : lab.PathOfRecord(pd))} -> {folder})");

                // a record named as deleted that now belongs to another file
                bool took = lab.TakeOverSilently();
                img = lab.Image();
                var taken = NtfsMftScanner.RefreshImage(current, img, lab.TakeJournal(), out why);
                string takenProblem = !took ? "the test could not set this up" : taken == null ? "declined: " + why : Differences(taken, NtfsMftScanner.ScanImage(img));
                Ok(takenProblem == "", "a deleted file's record that another file took over as an extension record: that file is read whole, though nothing was recorded about it" +
                                       (takenProblem == "" ? "" : " - " + takenProblem));
                current = taken ?? NtfsMftScanner.ScanImage(img);

                // a name pointing at a later use of a folder record becomes valid without its own record changing
                lab.MakeStale();
                img = lab.Image();
                current = NtfsMftScanner.RefreshImage(current, img, lab.TakeJournal(), out why) ?? NtfsMftScanner.ScanImage(img);
                bool orphaned = current.FindByPath(@"X:\<Orphaned files>\stale.tmp") >= 0;
                int reused = lab.ReuseFolderOfStale();
                img = lab.Image();
                var after = NtfsMftScanner.RefreshImage(current, img, lab.TakeJournal(), out why);
                var afterFull = NtfsMftScanner.ScanImage(img);
                string staleProblem = reused < 0 ? "the record was not used again" : after == null ? "declined: " + why : Differences(after, afterFull);
                Ok(orphaned && staleProblem == "" && after.FindByPath(@"X:\reused\stale.tmp") >= 0,
                   "a file whose folder record is used again by a new folder moves there, though the file's own record never changed" + (staleProblem == "" ? "" : " - " + staleProblem));

                // refusals: anything that does not add up means a full scan
                var noState = NtfsMftScanner.ScanImage(img, keepState: false);
                Ok(NtfsMftScanner.RefreshImage(noState, img, new long[0], out why) == null && why != null, "a scan that kept nothing for refreshing is declined (" + why + ")");
                var shorter = lab.Image();
                shorter.Records -= 4;
                Ok(NtfsMftScanner.RefreshImage(afterFull, shorter, new long[0], out why) == null, "an index shorter than before is declined (" + why + ")");
                var torn = lab.Image();
                torn.Bytes[2 * Cluster + 5 * Rec + 510] ^= 0xFF;     // the root record's first sector check value
                Ok(NtfsMftScanner.RefreshImage(afterFull, torn, new long[0], out why) == null, "a record caught half-written is declined (" + why + ")");
                var old = NtfsMftScanner.ScanImage(img);
                old.FullScanAt = DateTime.Now.AddDays(-4);
                Ok(NtfsMftScanner.RefreshImage(old, img, new long[0], out why) == null, "after three days a full scan is due (" + why + ")");
            }
            return failures;
        }

        /// <summary>Entry-by-entry comparison of two scans of the same index ("" = identical).</summary>
        static string Differences(FileTree a, FileTree b)
        {
            var d = TreeDiff.Compare(a, b, 4);
            if (!d.Same) return $"{d.OnlyA} only in the refresh, {d.OnlyB} only in the full scan, {d.Different} different: " + string.Join(" | ", d.Samples);
            int ra = a.Root, rb = b.Root;
            if (a.Files[ra] != b.Files[rb] || a.Dirs[ra] != b.Dirs[rb] || a.Size[ra] != b.Size[rb] || a.Alloc[ra] != b.Alloc[rb] || a.HardLinkCount != b.HardLinkCount ||
                a.OrphanCount != b.OrphanCount || a.ReachableCount != b.ReachableCount)
                return $"totals differ: {a.Files[ra]}/{b.Files[rb]} files, {a.Dirs[ra]}/{b.Dirs[rb]} folders, {a.Alloc[ra]}/{b.Alloc[rb]} bytes, {a.ReachableCount}/{b.ReachableCount} entries";
            // NTFS' own files: the mark is not part of the general comparison
            foreach (int id in a.Descendants(a.Root))
            {
                int other = b.FindByPath(a.GetPath(id));
                if (other < 0 || a.Has(id, NodeFlags.Metadata) != b.Has(other, NodeFlags.Metadata)) return "system-file mark differs: " + a.GetPath(id);
            }
            // and what is kept for the next refresh
            var x = a.Mft;
            var y = b.Mft;
            if (x.Records != y.Records || x.DirRec.Length != y.DirRec.Length || x.Links.Length != y.Links.Length) return "kept state differs in size";
            var xp = x.RestoreParents(a);
            var yp = y.RestoreParents(b);
            for (int r = 0; r < x.Records; r++)
            {
                if (a.Has(r, NodeFlags.Exists) != b.Has(r, NodeFlags.Exists)) return "record " + r + " exists in one only";
                if (xp[r] != yp[r] || x.Seq[r] != y.Seq[r] || x.ParentSeq[r] != y.ParentSeq[r]) return "kept state differs at record " + r;
            }
            for (int i = 0; i < x.DirRec.Length; i++)
                if (x.DirRec[i] != y.DirRec[i] || x.DirSize[i] != y.DirSize[i] || x.DirAlloc[i] != y.DirAlloc[i] || x.DirTime[i] != y.DirTime[i]) return "kept folder figures differ at record " + x.DirRec[i];
            return "";
        }
    }
}
