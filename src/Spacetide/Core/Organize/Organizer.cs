using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Spacetide.Core.Organize
{
    public enum CaseMode { Keep, Lower, Upper, Title, Sentence }
    public enum ClashMode { AddNumber, Skip }

    /// <summary>Where files go: a folder (or each file's own), sub folders made from a template, and whether the
    /// files' own folders are kept below the new place.</summary>
    public sealed class MoveRule
    {
        /// <summary>Empty: each file's own folder (sort a folder in place).</summary>
        public string Destination = "";
        /// <summary>Sub folders under it, from a template: "{kind}", "{date:yyyy}\{date:MM}", or "".</summary>
        public string Subfolders = "";
        /// <summary>Keep each file's folders below the files' common folder (archive to another drive).</summary>
        public bool KeepStructure;

        internal static string Pattern(string sort, string custom) => sort switch
        {
            "kind" => "{kind}",
            "year" => "{date:yyyy}",
            "month" => @"{date:yyyy}\{date:MM}",
            "custom" => custom,
            _ => ""
        };
    }

    /// <summary>A file to move, as the scan knows it.</summary>
    public sealed class Source
    {
        public string Path = "";
        public long Size;
        public long Created, FileId;
        public long Modified;            // FILETIME, UTC
        public FileCategory Kind;
        public bool CloudOnly, Reparse, HiddenSystem, Folder;
        public int Node = -1;            // in the scan (for the screen only: nothing is done by node)
        public string Name => System.IO.Path.GetFileName(Path);
        public string Dir => System.IO.Path.GetDirectoryName(Path) ?? "";

        /// <summary>A file of the scan, as the organize tools see it.</summary>
        internal static Source FromNode(FileTree t, int n) => new Source
        {
            Path = t.GetPath(n),
            Size = t.Size[n],
            Modified = t.Modified[n],
            FileId = t.IdentityOf(n),
            Kind = FileTypes.Of(t, n),
            CloudOnly = t.Has(n, NodeFlags.Offline),
            Reparse = t.Has(n, NodeFlags.Reparse),
            HiddenSystem = t.Has(n, NodeFlags.Hidden) && t.Has(n, NodeFlags.System),
            Folder = t.IsDir(n),
            Node = n,
        };
    }

    public enum StepStatus { Ready, Unchanged, Clash, Invalid, Protected, Skipped, Done, Failed }

    /// <summary>One file: where it is, where it would go, and whether it can.</summary>
    public sealed class Step
    {
        public Source From;
        public string To = "";
        public StepStatus Status;
        public string Note = "";
        /// <summary>Another drive: copied, compared, then removed from here.</summary>
        public bool CrossDrive;
        /// <summary>The name was taken: " (2)" or the like was added.</summary>
        public bool Numbered;
    }

    /// <summary>What a move would do, file by file, before anything is done.</summary>
    public sealed class Plan
    {
        public readonly List<Step> Steps = new List<Step>();
        /// <summary>The order to carry the steps out in: a file whose new name is another file's old one waits for that file to move.</summary>
        public readonly List<Step> Order = new List<Step>();
        /// <summary>Something that stops the whole plan (a template that cannot work, too little room on a drive); null when none.</summary>
        public string Problem;
        public int Count(StepStatus s) => Steps.Count(x => x.Status == s);
        public int Ready => Count(StepStatus.Ready);
        public long CrossDriveBytes => Steps.Where(x => x.Status == StepStatus.Ready && x.CrossDrive).Sum(x => x.From.Size);
        public bool CanApply => Problem == null && Ready > 0;
    }

    /// <summary>
    /// Plans moves: files into another folder or drive, or sorted into sub folders.  (New names are the Rename page's
    /// job, in Core\Rename; what it shares with this - which names Windows allows, the placeholders, letter case - is
    /// here.)  Nothing here touches the disk: what exists, which drive a path is on, how much room a drive has and
    /// which places are protected are asked through <see cref="World"/>, so the fixtures can check every case on
    /// made-up files (the app passes <see cref="World.Real"/>).  Carrying a plan out is <see cref="OrganizeRun"/>.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]
    public static class Organizer
    {
        /// <summary>The last moment a DateTime holds (the end of the year 9999), as a file's time.  A damaged time beyond
        /// it is no date, as one of zero is: converting it stopped the whole preview for every file.</summary>
        internal const long LastFileTime = 2650467743999999999;

        // A near-zero FILETIME can fall on 31 December 1600 in local time. Don't turn
        // Windows' epoch day into a new name. Keep the raw timestamps for identity checks.
        internal static bool HasFileDate(long time) => time >= TimeSpan.TicksPerDay && time <= LastFileTime;
        internal const string MissingModified = "Missing date modified";
        internal const string MissingCreated = "Missing date created";

        /// <summary>The questions a plan asks of the disk.</summary>
        public sealed class World
        {
            public Func<string, bool> Exists = p => false;
            public Func<string, string> DriveOf = p => System.IO.Path.GetPathRoot(p) ?? "";
            public Func<string, long> FreeBytes = d => long.MaxValue;
            /// <summary>Why a file may not be moved or renamed, or where it may not go (null: allowed).</summary>
            public Func<string, string> Protected = p => null;
            /// <summary>How many names the file has (hard links); moving one of several to another drive frees nothing.</summary>
            public Func<string, int> Links = p => 1;

            sealed class DirSnapshot
            {
                public int Hits;
                public volatile int State; // 0 = uncached, 1 = loaded, 2 = failed
                public Dictionary<string, Rename.FolderEntry> Exact;
                public HashSet<string> Folded;
            }

            /// <summary>The disk as it is, for one plan: the folders a plan's files are in and go to are asked about once
            /// each - whether they are there, and which drive they are on - and nothing is asked of a path in a folder
            /// that is not there (it is not there either).  When a folder is queried several times, one directory listing
            /// answers every existence and subfolder check inside it without per-file syscalls.</summary>
            public static World Real(Func<string, string> isProtected)
            {
                var there = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
                var roots = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
                var listings = new ConcurrentDictionary<string, DirSnapshot>(StringComparer.Ordinal);
                bool FolderThere(string dir) => there.GetOrAdd(dir, key => Directory.Exists(Long(key)));
                string RootOf(string at) => roots.GetOrAdd(at, key => VolumeInfo.GetVolumeRoot(key));
                // whether the folder a path is in is there (a drive's root is in none)
                bool InFolderThere(string path, out string up)
                {
                    up = System.IO.Path.GetDirectoryName(path);
                    return string.IsNullOrEmpty(up) || FolderThere(up);
                }
                DirSnapshot SnapshotFor(string dir)
                {
                    var snap = listings.GetOrAdd(dir, _ => new DirSnapshot());
                    if (snap.State != 0) return snap.State == 1 ? snap : null;
                    if (System.Threading.Interlocked.Increment(ref snap.Hits) < 4) return null;
                    lock (snap)
                    {
                        if (snap.State != 0) return snap.State == 1 ? snap : null;
                        string listDir = dir.Length == 2 && dir[1] == ':' ? dir + "\\" : dir;
                        var entries = Rename.FolderListing.List(listDir);
                        if (entries == null) { snap.State = 2; return null; }
                        var exact = new Dictionary<string, Rename.FolderEntry>(entries.Count, StringComparer.Ordinal);
                        var folded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < entries.Count; i++)
                        {
                            var e = entries[i];
                            exact[e.Name] = e;
                            folded.Add(e.Name);
                        }
                        snap.Exact = exact;
                        snap.Folded = folded;
                        snap.State = 1;
                        return snap;
                    }
                }
                bool ChildQuery(string path, string up, bool dirOnly, out bool result)
                {
                    result = false;
                    if (string.IsNullOrEmpty(up)) return false;
                    int slash = path.LastIndexOf('\\');
                    if (slash < 0 || slash == path.Length - 1) return false;
                    string name = path.Substring(slash + 1);
                    if (name == "." || name == "..") return false;
                    var snap = SnapshotFor(up);
                    if (snap == null) return false;
                    if (snap.Exact.TryGetValue(name, out var entry))
                    {
                        if (entry.IsLink) return false;
                        result = !dirOnly || entry.IsFolder;
                        return true;
                    }
                    // Ask Windows about alternate spellings and DOS aliases. A directory can be case-sensitive.
                    int dot = name.IndexOf('.');
                    bool couldBeShortName = dot < 0 ? name.Length <= 8 : dot <= 8 && name.Length - dot <= 4;
                    return !couldBeShortName && !snap.Folded.Contains(name);
                }
                return new World
                {
                    Exists = p =>
                    {
                        try
                        {
                            if (!InFolderThere(p, out string up)) return false;
                            if (ChildQuery(p, up, dirOnly: false, out bool exists)) return exists;
                            return There(Long(p));
                        }
                        catch { return false; }
                    },
                    // the drive (volume mount point) a path is on, existing or not: its nearest existing folder's.  The
                    // folders above a path are asked once a plan; the path itself each time (it is a file's, and may be a
                    // folder - a drive mounted in a folder is one)
                    DriveOf = path =>
                    {
                        string p = path;
                        try
                        {
                            bool first = true;
                            while (!string.IsNullOrEmpty(p))
                            {
                                bool isDir;
                                if (first)
                                {
                                    if (!InFolderThere(p, out string up)) isDir = false;
                                    else if (!ChildQuery(p, up, dirOnly: true, out isDir)) isDir = Directory.Exists(Long(p));
                                }
                                else isDir = FolderThere(p);
                                if (isDir) break;
                                p = System.IO.Path.GetDirectoryName(p);
                                first = false;
                            }
                            return RootOf(string.IsNullOrEmpty(p) ? path : p);
                        }
                        catch { return System.IO.Path.GetPathRoot(path) ?? ""; }
                    },
                    FreeBytes = d => Native.GetDiskFreeSpaceExW(d, out ulong avail, out _, out _) ? (long)Math.Min(avail, long.MaxValue) : -1,
                    Protected = isProtected,
                    Links = LinkCount,
                };
            }
        }

        public const int MaxName = 255;

        // ------------------------------------------------------------------ names

        /// <summary>A name split as people see it: "photo.JPG" is photo + .JPG; ".gitignore" is all name.</summary>
        public static void Split(string name, out string stem, out string ext)
        {
            int dot = name.LastIndexOf('.');
            if (dot <= 0) { stem = name; ext = ""; }
            else { stem = name.Substring(0, dot); ext = name.Substring(dot); }
        }

        /// <summary>Why a file or folder name cannot be used on Windows; null when it can.  Checked on the text itself:
        /// Windows' own path calls quietly drop a trailing dot or space instead of refusing it.</summary>
        public static string BadName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "the new name is empty";
            if (name.Length > MaxName) return "the new name is longer than 255 characters";
            // (the characters of Path.GetInvalidFileNameChars, looked for in one pass: a plan of 100,000 names asks this of each)
            foreach (char c in name)
                if (c < ' ' || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    return "the new name has a character Windows does not allow (\\ / : * ? \" < > |)";
            char last = name[name.Length - 1];
            if (last == '.' || last == ' ') return "the new name ends in a dot or a space";
            if (char.IsWhiteSpace(last) && name.Trim().Length == 0) return "the new name has no letters";
            int dot = name.IndexOf('.');
            int first = dot < 0 ? name.Length : dot;
            while (first > 0 && name[first - 1] == ' ') first--;
            if ((first == 3 || first == 4 || first == 6 || first == 7) && IsReservedName(name, first))
                return "the new name is one Windows keeps for itself (" + name + ")";
            return null;
        }

        static bool IsReservedName(string name, int len)
        {
            char c0 = (char)(name[0] | 32);
            if (c0 != 'c' && c0 != 'p' && c0 != 'a' && c0 != 'n' && c0 != 'l') return false;
            if (len == 3)
            {
                char c1 = (char)(name[1] | 32), c2 = (char)(name[2] | 32);
                return (c0 == 'c' && c1 == 'o' && c2 == 'n') ||
                       (c0 == 'p' && c1 == 'r' && c2 == 'n') ||
                       (c0 == 'a' && c1 == 'u' && c2 == 'x') ||
                       (c0 == 'n' && c1 == 'u' && c2 == 'l');
            }
            if (len == 4)
            {
                char c1 = (char)(name[1] | 32), c2 = (char)(name[2] | 32), c3 = name[3];
                bool num = (c3 >= '1' && c3 <= '9') || c3 == '\u00B9' || c3 == '\u00B2' || c3 == '\u00B3';
                return num && ((c0 == 'c' && c1 == 'o' && c2 == 'm') || (c0 == 'l' && c1 == 'p' && c2 == 't'));
            }
            if (c0 != 'c') return false;
            if (len == 6) return string.Compare(name, 0, "CONIN$", 0, 6, StringComparison.OrdinalIgnoreCase) == 0;
            return string.Compare(name, 0, "CONOUT$", 0, 7, StringComparison.OrdinalIgnoreCase) == 0;
        }

        // ------------------------------------------------------------------ templates

        /// <summary>A template filled in for one file.  Unknown placeholders are an error; {{ and }} are braces.
        /// What a placeholder gives never contains a folder separator (it would make a new folder by accident).</summary>
        public static string Expand(string template, Source s, int number, int digits, out string error)
        {
            Split(s.Name, out string stem, out string ext);
            return Expand(template, stem, ext, s.Modified, System.IO.Path.GetFileName(s.Dir.TrimEnd('\\')), s.Kind, number, digits, out error);
        }

        /// <summary>The same for a file given by its parts (the Rename page keeps no object per file): the name
        /// without its extension, the extension with its dot, when it was last changed, the name of its folder.</summary>
        public static string Expand(string template, string stem, string ext, long modified, string folder, FileCategory kind, int number, int digits, out string error) =>
            Expand(template, stem, ext, modified, folder, kind, number, digits, null, out error);

        static readonly string[] TagNames = { "taken", "camera", "artist", "title", "album", "track" };

        /// <summary>Why a file's own notes cannot fill in what a rule asks of them ("when it was taken", "its artist").</summary>
        internal static string NotSaid(FileTags tags, string what) =>
            tags != null && tags.CloudOnly ? CloudNote : "it does not say " + what;

        const string CloudNote = "it is only in the cloud: what it says of itself is not read, as that would download it";

        /// <summary>The reason is one <see cref="NotSaid"/> gives: the file does not say what a rule asks, or is only in the cloud.</summary>
        internal static bool IsNotSaid(string note) => note != null && (note.StartsWith("it does not say ", StringComparison.Ordinal) ||
            note == CloudNote || note == MissingModified || note == MissingCreated);

        /// <summary>Formats a local DateTime for common numeric formats directly into <paramref name="dst"/> with zero
        /// string allocations; returns -1 for any custom format that needs .NET's formatter.</summary>
        internal static int FormatDateFast(DateTime when, string format, char[] dst, int at)
        {
            bool withTime = format == "yyyy-MM-dd HH.mm.ss";
            if (string.IsNullOrEmpty(format) || format == "yyyy-MM-dd" || withTime)
            {
                WriteDigits(dst, at, when.Year, 4);
                dst[at + 4] = '-';
                WriteDigits(dst, at + 5, when.Month, 2);
                dst[at + 7] = '-';
                WriteDigits(dst, at + 8, when.Day, 2);
                if (!withTime) return 10;
                dst[at + 10] = ' ';
                WriteDigits(dst, at + 11, when.Hour, 2);
                dst[at + 13] = '.';
                WriteDigits(dst, at + 14, when.Minute, 2);
                dst[at + 16] = '.';
                WriteDigits(dst, at + 17, when.Second, 2);
                return 19;
            }
            if (format == "yyyy") { WriteDigits(dst, at, when.Year, 4); return 4; }
            if (format == "MM") { WriteDigits(dst, at, when.Month, 2); return 2; }
            if (format == "dd") { WriteDigits(dst, at, when.Day, 2); return 2; }
            if (format == "yyyy-MM")
            {
                WriteDigits(dst, at, when.Year, 4);
                dst[at + 4] = '-';
                WriteDigits(dst, at + 5, when.Month, 2);
                return 7;
            }
            if (format == "yyyyMMdd")
            {
                WriteDigits(dst, at, when.Year, 4);
                WriteDigits(dst, at + 4, when.Month, 2);
                WriteDigits(dst, at + 6, when.Day, 2);
                return 8;
            }
            return -1;
        }

        static void WriteDigits(char[] dst, int at, int value, int digits)
        {
            for (int i = digits - 1; i >= 0; i--)
            {
                dst[at + i] = (char)('0' + (value % 10));
                value /= 10;
            }
        }

        internal sealed class CompiledTemplate
        {
            internal enum PartKind : byte
            {
                Literal, Name, Original, Ext, Number, FolderNumber, Date, Created, Folder, Kind, Size,
                Taken, TakenOrModified, Camera, Artist, Title, Album, Track
            }
            internal struct Part
            {
                public PartKind Kind;
                public string Text; // literal text or date format
                public string Token; // spelling in the editor, including short forms in older presets
                public int Digits;  // explicit digits for Number/Track (0 = default)
            }

            readonly Part[] _parts;
            internal IReadOnlyList<Part> Parts => _parts;
            public readonly string CompileError;

            CompiledTemplate(Part[] parts, string error)
            {
                _parts = parts;
                CompileError = error;
            }

            public static CompiledTemplate Compile(string template, bool allowTags)
            {
                var parts = new List<Part>();
                var lit = new StringBuilder();
                void FlushLit()
                {
                    if (lit.Length == 0) return;
                    parts.Add(new Part { Kind = PartKind.Literal, Text = lit.ToString() });
                    lit.Clear();
                }
                for (int i = 0; i < template.Length; i++)
                {
                    char c = template[i];
                    if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { lit.Append('{'); i++; continue; }
                    if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { lit.Append('}'); i++; continue; }
                    if (c != '{') { lit.Append(c); continue; }
                    int end = template.IndexOf('}', i + 1);
                    if (end < 0) return new CompiledTemplate(null, "a { without its }");
                    FlushLit();
                    string token = template.Substring(i + 1, end - i - 1);
                    string arg = null;
                    int colon = token.IndexOf(':');
                    if (colon >= 0) { arg = token.Substring(colon + 1); token = token.Substring(0, colon); }
                    string key = token.Trim().ToLowerInvariant();
                    // Rename's picker spells out the fields. Existing templates keep their short names.
                    if (allowTags) key = key switch
                    {
                        "date modified" => "date", "date created" => "created", "date taken" => "taken",
                        "number" => "n", "file type" => "kind", "extension" => "ext",
                        "camera model" => "camera", "track number" => "track",
                        _ => key
                    };
                    if (!allowTags && Array.IndexOf(TagNames, key) >= 0)
                        return new CompiledTemplate(null, "{" + key + "} is for the Rename page, which reads what each file says of itself");
                    switch (key)
                    {
                        case "name": parts.Add(new Part { Kind = PartKind.Name }); break;
                        case "original name" when allowTags: parts.Add(new Part { Kind = PartKind.Original }); break;
                        case "size bytes" when allowTags: parts.Add(new Part { Kind = PartKind.Size }); break;
                        case "ext": parts.Add(new Part { Kind = PartKind.Ext }); break;
                        case "n":
                        case "folder number" when allowTags:
                            int d = 0;
                            if (arg != null && (!int.TryParse(arg, out d) || d < 1 || d > 9))
                                return new CompiledTemplate(null, "{" + token + ":...} takes a number of digits from 1 to 9");
                            parts.Add(new Part { Kind = key == "n" ? PartKind.Number : PartKind.FolderNumber, Digits = d });
                            break;
                        case "date":
                        case "created" when allowTags:
                        case "date taken or modified" when allowTags:
                        case "taken":
                            string fmt = string.IsNullOrEmpty(arg) ? "yyyy-MM-dd" : arg;
                            try { DateTime.MinValue.ToString(fmt, CultureInfo.InvariantCulture); }
                            catch (FormatException) { return new CompiledTemplate(null, "{" + token + ":...} has a date format .NET does not understand"); }
                            var date = key switch
                            {
                                "date" => PartKind.Date, "created" => PartKind.Created, "taken" => PartKind.Taken,
                                _ => PartKind.TakenOrModified
                            };
                            parts.Add(new Part { Kind = date, Text = fmt });
                            break;
                        case "folder": parts.Add(new Part { Kind = PartKind.Folder }); break;
                        case "kind": parts.Add(new Part { Kind = PartKind.Kind }); break;
                        case "camera": parts.Add(new Part { Kind = PartKind.Camera }); break;
                        case "artist": parts.Add(new Part { Kind = PartKind.Artist }); break;
                        case "title": parts.Add(new Part { Kind = PartKind.Title }); break;
                        case "album": parts.Add(new Part { Kind = PartKind.Album }); break;
                        case "track":
                            int td = 2;
                            if (arg != null && (!int.TryParse(arg, out td) || td < 1 || td > 9))
                                return new CompiledTemplate(null, "{" + token + ":...} takes a number of digits from 1 to 9");
                            parts.Add(new Part { Kind = PartKind.Track, Digits = td });
                            break;
                        default:
                            return new CompiledTemplate(null, allowTags ? "unknown variable {" + token + "}. Try {name}, {number}, {date modified}, {folder} or {artist}. See Insert variable for all choices" :
                                "{" + token + "} is not a placeholder (use {name} {n} {date} {folder} {kind} {ext})");
                    }
                    if (allowTags)
                    {
                        var part = parts[parts.Count - 1];
                        part.Token = token;
                        parts[parts.Count - 1] = part;
                    }
                    i = end;
                }
                FlushLit();
                return new CompiledTemplate(parts.ToArray(), null);
            }

            [ThreadStatic] static char[] _scratch;

            static void AppendSanitized(ref char[] buf, ref int len, string value)
            {
                if (string.IsNullOrEmpty(value)) return;
                if (len + value.Length > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + value.Length));
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    buf[len++] = (c == '\\' || c == '/' || c == ':') ? '-' : c;
                }
            }

            static void AppendSanitized(ref char[] buf, ref int len, char[] src, int srcStart, int srcLen)
            {
                if (srcLen <= 0) return;
                if (len + srcLen > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + srcLen));
                for (int i = 0; i < srcLen; i++)
                {
                    char c = src[srcStart + i];
                    buf[len++] = (c == '\\' || c == '/' || c == ':') ? '-' : c;
                }
            }

            static unsafe void AppendNumber(ref char[] buf, ref int len, int value, int digits)
            {
                char* tmp = stackalloc char[16];
                int n = 0;
                uint v = value < 0 ? (uint)(-value) : (uint)value;
                do { tmp[n++] = (char)('0' + (v % 10)); v /= 10; } while (v != 0);
                int pad = Math.Max(0, digits - n);
                int total = (value < 0 ? 1 : 0) + pad + n;
                if (len + total > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + total));
                if (value < 0) buf[len++] = '-';
                for (int i = 0; i < pad; i++) buf[len++] = '0';
                for (int i = n - 1; i >= 0; i--) buf[len++] = tmp[i];
            }

            // Rename can write straight into its other work buffer and keep applying rules.
            internal int Write(ref char[] buf, char[] stemBuf, int stemLen, string ext, long modified, string folder, FileCategory kind, int number, int digits, FileTags tags, out string error,
                long created = 0, Action<int, string> showPart = null, string original = null, int originalLength = 0,
                int folderNumber = 0, int folderDigits = 0, long size = -1)
            {
                if (CompileError != null) { error = CompileError; return 0; }
                error = null;
                int len = 0;
                for (int i = 0; i < _parts.Length; i++)
                {
                    var p = _parts[i];
                    int start = len;
                    switch (p.Kind)
                    {
                        case PartKind.Literal:
                            if (len + p.Text.Length > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + p.Text.Length));
                            p.Text.CopyTo(0, buf, len, p.Text.Length);
                            len += p.Text.Length;
                            break;
                        case PartKind.Name:
                            AppendSanitized(ref buf, ref len, stemBuf, 0, stemLen);
                            break;
                        case PartKind.Original:
                            if (len + originalLength > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + originalLength));
                            original.CopyTo(0, buf, len, originalLength);
                            len += originalLength;
                            break;
                        case PartKind.Size:
                            if (size < 0) { error = "it does not say its file size"; return 0; }
                            AppendSanitized(ref buf, ref len, size.ToString(CultureInfo.InvariantCulture));
                            break;
                        case PartKind.Ext:
                            if (!string.IsNullOrEmpty(ext))
                            {
                                int s = 0;
                                while (s < ext.Length && ext[s] == '.') s++;
                                if (s < ext.Length) AppendSanitized(ref buf, ref len, s == 0 ? ext : ext.Substring(s));
                            }
                            break;
                        case PartKind.Number:
                            AppendNumber(ref buf, ref len, number, p.Digits > 0 ? p.Digits : digits);
                            break;
                        case PartKind.FolderNumber:
                            AppendNumber(ref buf, ref len, folderNumber, p.Digits > 0 ? p.Digits : folderDigits);
                            break;
                        case PartKind.Date:
                        case PartKind.Created:
                        case PartKind.TakenOrModified:
                        case PartKind.Taken:
                        {
                            long time = p.Kind == PartKind.Created ? created : modified;
                            if (p.Kind == PartKind.Taken || p.Kind == PartKind.TakenOrModified)
                            {
                                if (tags.Taken != 0) time = tags.Taken;
                                else if (p.Kind == PartKind.Taken) { error = NotSaid(tags, "when it was taken"); return 0; }
                            }
                            if (tags != null && !HasFileDate(time))
                            {
                                error = p.Kind == PartKind.Created ? MissingCreated : MissingModified;
                                return 0;
                            }
                            var when = time > 0 && time <= LastFileTime ? DateTime.FromFileTimeUtc(time).ToLocalTime() : DateTime.MinValue;
                            if (len + 32 > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + 32));
                            int wrote = FormatDateFast(when, p.Text, buf, len);
                            if (wrote >= 0) len += wrote;
                            else AppendSanitized(ref buf, ref len, when.ToString(p.Text, CultureInfo.InvariantCulture));
                            break;
                        }
                        case PartKind.Folder:
                            AppendSanitized(ref buf, ref len, folder);
                            break;
                        case PartKind.Kind:
                            AppendSanitized(ref buf, ref len, FileTypes.ShortName(kind));
                            break;
                        case PartKind.Camera:
                            if (tags.Camera == null) { error = NotSaid(tags, "the camera it was taken with"); return 0; }
                            AppendSanitized(ref buf, ref len, tags.Camera);
                            break;
                        case PartKind.Artist:
                            if (tags.Artist == null) { error = NotSaid(tags, "its artist"); return 0; }
                            AppendSanitized(ref buf, ref len, tags.Artist);
                            break;
                        case PartKind.Title:
                            if (tags.Title == null) { error = NotSaid(tags, "its title"); return 0; }
                            AppendSanitized(ref buf, ref len, tags.Title);
                            break;
                        case PartKind.Album:
                            if (tags.Album == null) { error = NotSaid(tags, "its album"); return 0; }
                            AppendSanitized(ref buf, ref len, tags.Album);
                            break;
                        case PartKind.Track:
                            if (tags.Track == 0) { error = NotSaid(tags, "its track"); return 0; }
                            AppendNumber(ref buf, ref len, tags.Track, p.Digits);
                            break;
                    }
                    if (showPart != null && p.Kind != PartKind.Literal) showPart(i, new string(buf, start, len - start));
                }
                return len;
            }

            public string Expand(Source s, int number, int digits, out string error)
            {
                string name = s.Name;
                int dot = name.LastIndexOf('.');
                int stemLen = dot <= 0 ? name.Length : dot;
                var tmp = stemLen <= 256 ? (_stemScratch ?? (_stemScratch = new char[256])) : new char[stemLen];
                name.CopyTo(0, tmp, 0, stemLen);
                string ext = dot <= 0 ? "" : name.Substring(dot);
                string dir = s.Dir;
                int dEnd = dir.Length;
                while (dEnd > 0 && dir[dEnd - 1] == '\\') dEnd--;
                int dSlash = dEnd > 0 ? dir.LastIndexOf('\\', dEnd - 1) : -1;
                string folder = dEnd == 0 ? "" : dSlash < 0 ? dir.Substring(0, dEnd) : dir.Substring(dSlash + 1, dEnd - dSlash - 1);
                var buf = _scratch ?? (_scratch = new char[256]);
                int len = Write(ref buf, tmp, stemLen, ext, s.Modified, folder, s.Kind, number, digits, null, out error);
                if (buf.Length <= 4096) _scratch = buf;
                return error == null ? new string(buf, 0, len) : null;
            }

            [ThreadStatic] static char[] _stemScratch;
        }

        /// <summary>
        /// The same, and with what the file says of itself (<paramref name="tags"/>) for {taken} {camera} {artist}
        /// {title} {album} {track} - which only the Rename page reads; null elsewhere, where they are no placeholders.
        /// A file that does not say what the template asks gives an error, not a name with a gap in it.
        /// </summary>
        public static string Expand(string template, string stem, string ext, long modified, string folder, FileCategory kind, int number, int digits, FileTags tags, out string error)
        {
            error = null;
            var sb = new StringBuilder();
            for (int i = 0; i < template.Length; i++)
            {
                char c = template[i];
                if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { sb.Append('{'); i++; continue; }
                if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { sb.Append('}'); i++; continue; }
                if (c != '{') { sb.Append(c); continue; }
                int end = template.IndexOf('}', i + 1);
                if (end < 0) { error = "a { without its }"; return null; }
                string token = template.Substring(i + 1, end - i - 1);
                string arg = null;
                int colon = token.IndexOf(':');
                if (colon >= 0) { arg = token.Substring(colon + 1); token = token.Substring(0, colon); }
                string value;
                string key = token.Trim().ToLowerInvariant();
                if (tags == null && Array.IndexOf(TagNames, key) >= 0) { error = "{" + key + "} is for the Rename page, which reads what each file says of itself"; return null; }
                switch (key)
                {
                    case "name": value = stem; break;
                    case "ext": value = ext.TrimStart('.'); break;
                    case "n":
                        int d = digits;
                        if (arg != null && (!int.TryParse(arg, out d) || d < 1 || d > 9)) { error = "{n:...} takes a number of digits from 1 to 9"; return null; }
                        value = number.ToString(CultureInfo.InvariantCulture).PadLeft(d, '0');
                        break;
                    case "date":
                        var when = modified > 0 && modified <= LastFileTime ? DateTime.FromFileTimeUtc(modified).ToLocalTime() : DateTime.MinValue;
                        try { value = when.ToString(string.IsNullOrEmpty(arg) ? "yyyy-MM-dd" : arg, CultureInfo.InvariantCulture); }
                        catch (FormatException) { error = "{date:...} has a date format .NET does not understand"; return null; }
                        break;
                    case "folder": value = folder ?? ""; break;
                    case "kind": value = FileTypes.ShortName(kind); break;
                    case "taken":
                        if (tags.Taken == 0) { error = NotSaid(tags, "when it was taken"); return null; }
                        try { value = DateTime.FromFileTimeUtc(tags.Taken).ToLocalTime().ToString(string.IsNullOrEmpty(arg) ? "yyyy-MM-dd" : arg, CultureInfo.InvariantCulture); }
                        catch (FormatException) { error = "{taken:...} has a date format .NET does not understand"; return null; }
                        break;
                    case "camera": case "artist": case "title": case "album":
                        value = key == "camera" ? tags.Camera : key == "artist" ? tags.Artist : key == "title" ? tags.Title : tags.Album;
                        if (value == null) { error = NotSaid(tags, (key == "camera" ? "the camera it was taken with" : "its " + key)); return null; }
                        break;
                    case "track":
                        if (tags.Track == 0) { error = NotSaid(tags, "its track"); return null; }
                        int t = 2;
                        if (arg != null && (!int.TryParse(arg, out t) || t < 1 || t > 9)) { error = "{track:...} takes a number of digits from 1 to 9"; return null; }
                        value = tags.Track.ToString(CultureInfo.InvariantCulture).PadLeft(t, '0');
                        break;
                    default:
                        error = "{" + token + "} is not a placeholder (use {name} {n} {date} {folder} {kind} {ext}" + (tags != null ? " {taken} {camera} {artist} {title} {album} {track}" : "") + ")";
                        return null;
                }
                sb.Append(value.Replace('\\', '-').Replace('/', '-').Replace(':', '-'));
                i = end;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ plans

        /// <summary>The same names, in new folders: another folder (or drive), sub folders made from a template, or both.</summary>
        public static Plan Move(IList<Source> sources, MoveRule move, ClashMode clash, World world)
            => Move(sources, move, clash, world, 0, sources.Count,
                move.KeepStructure ? CommonFolder(sources.Select(s => s.Dir)) : null);

        // Subfolder numbering and the common parent belong to the whole queue, even when planned in groups.
        internal static Plan Move(IList<Source> sources, MoveRule move, ClashMode clash, World world,
            int offset, int total, string common)
        {
            var plan = new Plan();
            string dest = (move.Destination ?? "").Trim().Replace('/', '\\').TrimEnd('\\');
            if (!string.IsNullOrWhiteSpace(move.Destination) && dest.Length == 0)
            {
                plan.Problem = "Choose a whole folder path to put the files in, such as D:\\Archive.";
                return plan;
            }
            if (dest.Length == 2 && dest[1] == ':') dest += "\\";
            if (dest.Length > 0)
            {
                try
                {
                    bool drive = dest.Length >= 3 && ((dest[0] >= 'A' && dest[0] <= 'Z') || (dest[0] >= 'a' && dest[0] <= 'z')) && dest[1] == ':' && dest[2] == '\\';
                    bool share = dest.StartsWith(@"\\") && dest.Length > 2 && !dest.StartsWith(@"\\?\") && !dest.StartsWith(@"\\.\");
                    if (!drive && !share) throw new ArgumentException();
                    // Older Windows versions can turn a reserved final name into a device path
                    // during normalization. Validate the user's components while they still exist.
                    string root = drive ? dest.Substring(0, 3) : System.IO.Path.GetPathRoot(dest);
                    if (share && root.TrimEnd('\\').IndexOf('\\', 2) < 0) throw new ArgumentException();
                    if (dest.Length > root.Length && dest.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)
                        .Any(p => p != "." && p != ".." && BadName(p) != null))
                        throw new ArgumentException();
                    dest = System.IO.Path.GetFullPath(dest);
                    if (dest.StartsWith(@"\\.\") || dest.StartsWith(@"\\?\")) throw new ArgumentException();
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is System.IO.IOException)
                {
                    plan.Problem = "Choose a whole folder path to put the files in, such as D:\\Archive.";
                    return plan;
                }
                if (world.Protected(dest) is string why)
                {
                    plan.Problem = "Files cannot be put in " + dest + ": " + why;
                    return plan;
                }
            }
            // {n} in the folders to sort into: the file's place in the list, with digits enough for all
            int digits = Math.Max(1, total.ToString(CultureInfo.InvariantCulture).Length);
            string subTemplate = string.IsNullOrWhiteSpace(move.Subfolders) ? null : move.Subfolders.Trim().Replace('/', '\\').Trim('\\');
            var compiledSub = subTemplate != null ? CompiledTemplate.Compile(subTemplate, allowTags: false) : null;
            var protectedDirs = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Each file on its own: most of it is asking the disk where a file is and where it would go, so a long list
            // is gone through on all cores.  The steps keep the files' order, and a template's error is the first file's.
            var steps = new Step[sources.Count];
            var errors = new string[sources.Count];
            Each(sources.Count, i =>
            {
                var s = sources[i];
                var step = new Step { From = s };
                steps[i] = step;
                if (Refuse(step, world)) return;

                string sDir = s.Dir;
                string dir = dest.Length == 0 ? sDir : dest;
                if (move.KeepStructure && dest.Length > 0 && common != null)
                {
                    string rel = sDir.Length > common.Length ? sDir.Substring(common.Length).Trim('\\') : "";
                    if (rel.Length > 0) dir = System.IO.Path.Combine(dir, rel);
                }
                if (compiledSub != null)
                {
                    string sub = compiledSub.Expand(s, offset + i + 1, digits, out string error);
                    if (error != null)
                    {
                        errors[i] = error;
                        step.Status = StepStatus.Invalid;
                        step.Note = error;
                        return;
                    }
                    string badPart = null;
                    int segStart = 0;
                    for (int p = 0; p <= sub.Length; p++)
                    {
                        if (p == sub.Length || sub[p] == '\\')
                        {
                            badPart = BadName(sub.Substring(segStart, p - segStart));
                            if (badPart != null) break;
                            segStart = p + 1;
                        }
                    }
                    if (badPart != null) { step.Status = StepStatus.Invalid; step.Note = badPart.Replace("new name", "folder name"); return; }
                    if (sub.Length > 0) dir = System.IO.Path.Combine(dir, sub);
                }
                step.To = System.IO.Path.Combine(dir, s.Name);
                if (IgnoredPaths.Current.Hides(step.To)) { step.Status = StepStatus.Protected; step.Note = IgnoredPaths.Reason; return; }

                if (!string.Equals(dir, sDir, StringComparison.OrdinalIgnoreCase))
                {
                    if (protectedDirs.GetOrAdd(dir, world.Protected) is string no) { step.Status = StepStatus.Protected; step.Note = "where it would go: " + no; return; }
                    step.CrossDrive = !string.Equals(world.DriveOf(s.Path), world.DriveOf(step.To), StringComparison.OrdinalIgnoreCase);
                    if (step.CrossDrive)
                    {
                        if (s.CloudOnly) { step.Status = StepStatus.Skipped; step.Note = "only in the cloud: moving it to another drive would download it"; return; }
                        if (s.Reparse) { step.Status = StepStatus.Skipped; step.Note = "a link or a specially stored file: moved only within its own drive"; return; }
                        if (world.Links(s.Path) > 1) { step.Status = StepStatus.Skipped; step.Note = "the file has other names (hard links): moving one of them to another drive frees nothing"; return; }
                    }
                    else if (s.CloudOnly)
                    {
                        step.Status = StepStatus.Skipped;
                        step.Note = "only in the cloud: move it with OneDrive, or open it once first";
                        return;
                    }
                }
                step.Status = StepStatus.Ready;
            });
            plan.Steps.AddRange(steps);
            string firstError = errors.FirstOrDefault(e => e != null);
            if (firstError != null) plan.Problem = plan.Problem ?? "The folders to sort into: " + firstError + ".";
            Settle(plan, clash, world);
            // room on each drive the files go to (they arrive there before they leave here)
            foreach (var g in plan.Steps.Where(x => x.Status == StepStatus.Ready && x.CrossDrive).GroupBy(x => world.DriveOf(x.To), StringComparer.OrdinalIgnoreCase))
            {
                long need = g.Sum(x => x.From.Size), free = world.FreeBytes(g.Key);
                if (free >= 0 && need > free - (64L << 20))
                    plan.Problem = plan.Problem ?? $"{g.Key} has {Format.Bytes(Math.Max(0, free))} free; these files need {Format.Bytes(need)} there.";
            }
            return plan;
        }

        /// <summary>
        /// The sizes and dates of the files as they are on the disk now, not as at the scan: what is carried out is
        /// checked against these.  When several files live in one folder, listing the folder once replaces per-file
        /// stat calls; reparse points and lone files still ask Windows directly.
        /// </summary>
        public static void Refresh(IList<Source> sources)
        {
            if (sources.Count < 16)
            {
                for (int i = 0; i < sources.Count; i++) RefreshOne(sources[i]);
                return;
            }
            var byDir = new Dictionary<string, List<Source>>(StringComparer.Ordinal);
            for (int i = 0; i < sources.Count; i++)
            {
                var s = sources[i];
                string dir = s.Dir;
                if (!byDir.TryGetValue(dir, out var list)) byDir[dir] = list = new List<Source>(8);
                list.Add(s);
            }
            var groups = new List<KeyValuePair<string, List<Source>>>(byDir);
            Each(groups.Count, g =>
            {
                var kv = groups[g];
                var list = kv.Value;
                if (list.Count < 4 || string.IsNullOrEmpty(kv.Key))
                {
                    for (int i = 0; i < list.Count; i++) RefreshOne(list[i]);
                    return;
                }
                string listDir = kv.Key.Length == 2 && kv.Key[1] == ':' ? kv.Key + "\\" : kv.Key;
                var entries = Rename.FolderListing.List(listDir);
                if (entries == null)
                {
                    for (int i = 0; i < list.Count; i++) RefreshOne(list[i]);
                    return;
                }
                var map = new Dictionary<string, Rename.FolderEntry>(entries.Count, StringComparer.Ordinal);
                for (int i = 0; i < entries.Count; i++) map[entries[i].Name] = entries[i];
                for (int i = 0; i < list.Count; i++)
                {
                    var s = list[i];
                    if (!map.TryGetValue(s.Name, out var e)) { RefreshOne(s); continue; }
                    if (e.IsFolder) continue;
                    if (e.IsLink) { RefreshOne(s); continue; }
                    s.Size = e.Size;
                    s.Modified = e.Modified;
                }
            }, parallelAt: 2);
        }

        static void RefreshOne(Source s)
        {
            try
            {
                var fi = new FileInfo(Long(s.Path));
                if (!fi.Exists) return;
                s.Size = fi.Length;
                s.Modified = fi.LastWriteTimeUtc.ToFileTimeUtc();
            }
            catch { }
        }

        /// <summary>
        /// Each of 0 to count - 1: in turn for a short list, on all cores for a long one - the first alone first, so
        /// what the checks read once (such as WSL's distros) is read before the others start.  An error comes out as
        /// itself, as it would in turn.
        /// </summary>
        static void Each(int count, Action<int> one, int parallelAt = 256)
        {
            if (count < parallelAt)
            {
                for (int i = 0; i < count; i++) one(i);
                return;
            }
            one(0);
            try { System.Threading.Tasks.Parallel.For(1, count, one); }
            catch (AggregateException e) when (e.InnerExceptions.Count > 0)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
                throw;
            }
        }

        /// <summary>Files that are not moved at all, whatever the rule: protected places, Windows' own hidden files, folders.</summary>
        static bool Refuse(Step step, World world)
        {
            var s = step.From;
            if (s.Folder) { step.Status = StepStatus.Skipped; step.Note = "a folder: only files are moved here"; return true; }
            if (s.HiddenSystem) { step.Status = StepStatus.Protected; step.Note = "a hidden file Windows uses (such as desktop.ini)"; return true; }
            if (world.Protected(s.Path) is string why) { step.Status = StepStatus.Protected; step.Note = why; return true; }
            return false;
        }

        // ------------------------------------------------------------------ clashes and order

        /// <summary>
        /// Settles names that are taken - by a file already there or by another file of the plan - by adding " (2)"
        /// and so on, or by skipping; then works out the order: a file whose new name is another file's present name
        /// waits for that one to go first.  Files that would all have to wait for each other (names swapped in a ring)
        /// are clashes.
        /// </summary>
        static void Settle(Plan plan, ClashMode mode, World world)
        {
            var cmp = StringComparer.OrdinalIgnoreCase;
            foreach (var st in plan.Steps.Where(x => x.Status == StepStatus.Ready && string.Equals(x.To, x.From.Path, StringComparison.Ordinal)))
            {
                st.Status = StepStatus.Unchanged;
                st.Note = "";
            }
            var ready = plan.Steps.Where(x => x.Status == StepStatus.Ready).ToList();
            // the present names that will be free once their files have moved (so another file may take them)
            var leaving = new HashSet<string>(ready.Count, cmp);
            foreach (var st in ready)
                if (!leaving.Add(st.From.Path))
                {
                    st.Status = StepStatus.Skipped;
                    st.Note = "the same source path is already in the list";
                }
            if (leaving.Count != ready.Count) ready.RemoveAll(x => x.Status == StepStatus.Skipped);
            // every name that stays where it is - the files not changed, refused or failing - is taken
            var staying = new HashSet<string>(plan.Steps.Where(x => x.Status != StepStatus.Ready && !leaving.Contains(x.From.Path)).Select(x => x.From.Path), cmp);
            // whether each new name is there on the disk already - a question to the disk each - asked beforehand, on all
            // cores for a long list (a name leaving or staying is not asked: the answer would not count)
            var onDisk = new bool[ready.Count];
            Each(ready.Count, r =>
            {
                string to = ready[r].To;
                if (!staying.Contains(to) && !leaving.Contains(to)) onDisk[r] = world.Exists(to);
            });
            bool clear = false;
            if (ready.Count >= 2048)
            {
                // Most moves to a new tree have no collisions. The exact destinations and their
                // dependencies are already known when none is occupied or wanted twice.
                var destinations = new HashSet<string>(cmp);
                clear = true;
                for (int r = 0; r < ready.Count; r++)
                {
                    string to = ready[r].To;
                    if (onDisk[r] || staying.Contains(to) || !destinations.Add(to)) { clear = false; break; }
                }
            }
            if (!clear && mode == ClashMode.AddNumber && ready.Count >= 2048 && Environment.ProcessorCount > 1)
            {
                int lanes = Math.Min(64, Environment.ProcessorCount * 2);
                var first = new int[lanes];
                for (int lane = 0; lane < lanes; lane++) first[lane] = ready.Count;
                var next = new int[ready.Count];
                for (int r = ready.Count - 1; r >= 0; r--)
                {
                    int lane = NameLane(ready[r].To, lanes);
                    next[r] = first[lane];
                    first[lane] = r;
                }
                Each(lanes, lane =>
                {
                    if (first[lane] < ready.Count) ResolveNames(ready, onDisk, staying, leaving, mode, world, first[lane], next);
                }, parallelAt: 2);
            }
            else if (!clear) ResolveNames(ready, onDisk, staying, leaving, mode, world, 0, null);
            // a name taken twice in the plan cannot happen any more; now the order
            ready = plan.Steps.Where(x => x.Status == StepStatus.Ready).ToList();
            if (!ready.Any(st => leaving.Contains(st.To) && !cmp.Equals(st.To, st.From.Path)))
            {
                plan.Order.AddRange(ready);
                return;
            }
            var bySource = ready.ToDictionary(x => x.From.Path, cmp);
            var waitsFor = new Dictionary<Step, Step>();
            var ring = new HashSet<Step>();
            foreach (var st in ready)
            {
                if (bySource.TryGetValue(st.To, out var other))
                {
                    if (other != st) waitsFor[st] = other;
                }
                else if (leaving.Contains(st.To))
                {
                    st.Status = StepStatus.Clash;
                    st.Note = "the file with this name is staying in place";
                    ring.Add(st);
                }
            }
            var done = new HashSet<Step>();
            foreach (var st in ready)
            {
                var path = new List<Step>();
                var cur = st;
                var seen = new HashSet<Step>();
                while (cur != null && !done.Contains(cur) && !ring.Contains(cur))
                {
                    if (!seen.Add(cur))
                    {
                        // a ring: everything from cur on waits for itself
                        int at = path.IndexOf(cur);
                        foreach (var r in path.Skip(at)) ring.Add(r);
                        break;
                    }
                    path.Add(cur);
                    cur = waitsFor.TryGetValue(cur, out var next) ? next : null;
                }
                // the last one waits for nothing (or for a ring): it goes first
                for (int i = path.Count - 1; i >= 0; i--)
                {
                    var p = path[i];
                    if (ring.Contains(p) || done.Contains(p)) continue;
                    if (waitsFor.TryGetValue(p, out var w) && ring.Contains(w))
                    {
                        p.Note = w.Note.Length == 0 ? "" : "the file with this name is staying in place";
                        ring.Add(p);
                        continue;
                    }
                    plan.Order.Add(p);
                    done.Add(p);
                }
            }
            foreach (var r in ring)
            {
                r.Status = StepStatus.Clash;
                if (r.Note.Length == 0) r.Note = "these files would take each other's places: move them in two goes";
            }
        }

        static void ResolveNames(List<Step> ready, bool[] onDisk, HashSet<string> staying, HashSet<string> leaving,
            ClashMode mode, World world, int first, int[] next)
        {
            var cmp = StringComparer.OrdinalIgnoreCase;
            var taken = new HashSet<string>(cmp);
            var nextNumber = new Dictionary<string, int>(cmp);   // per name wanted: the first number not tried yet
            for (int r = first; r < ready.Count; r = next == null ? r + 1 : next[r])
            {
                var st = ready[r];
                bool caseOnly = cmp.Equals(st.To, st.From.Path);   // photo.JPG -> photo.jpg: the same file
                bool Free(string p) => !taken.Contains(p) && !staying.Contains(p) && (caseOnly && cmp.Equals(p, st.From.Path) || leaving.Contains(p) || !world.Exists(p));
                // (the name wanted is Free(st.To), with the disk's answer from above: a name the same but for letter case
                // is the file's own, and leaving)
                if (!taken.Contains(st.To) && !staying.Contains(st.To) && (leaving.Contains(st.To) || !onDisk[r])) { taken.Add(st.To); continue; }
                if (mode == ClashMode.Skip)
                {
                    st.Status = StepStatus.Clash;
                    st.Note = "the name is taken";
                    continue;
                }
                string dir = System.IO.Path.GetDirectoryName(st.To);
                Split(System.IO.Path.GetFileName(st.To), out string stem, out string ext);
                string found = null;
                // A number found taken stays taken for the rest of the plan (names are only ever taken here, never
                // freed), so the next file wanting this name goes on from where the last one stopped: 3,000 files
                // called cover.jpg going to one folder tried 4.5 million names from (2) up, each asked of the drive.
                if (!nextNumber.TryGetValue(st.To, out int k)) k = 2;
                for (; k < 10000 && found == null; k++)
                {
                    string candidate = System.IO.Path.Combine(dir, stem + " (" + k + ")" + ext);
                    if (!IgnoredPaths.Current.Hides(candidate) && Free(candidate) && !leaving.Contains(candidate)) found = candidate;
                }
                nextNumber[st.To] = k;
                if (found == null || BadName(System.IO.Path.GetFileName(found)) != null)
                {
                    st.Status = StepStatus.Clash;
                    st.Note = "the name is taken";
                    continue;
                }
                st.To = found;
                st.Numbered = true;
                taken.Add(found);
            }
        }

        // Adding a number changes only the part after the stem of a name. All paths that could
        // compete for the same numbered name must run in the same lane, including an input
        // already named "photo (2)" or "photo (2) (3)".
        static int NameLane(string path, int lanes)
        {
            string name = System.IO.Path.GetFileName(path);
            int end = name.LastIndexOf('.');
            if (end <= 0) end = name.Length;
            int suffix = name.IndexOf(" (", 0, end, StringComparison.Ordinal);
            if (suffix >= 0) end = suffix;
            string stem = end == name.Length ? name : name.Substring(0, end);
            return (StringComparer.OrdinalIgnoreCase.GetHashCode(stem) & int.MaxValue) % lanes;
        }

        // ------------------------------------------------------------------ the files of a folder

        /// <summary>
        /// The files of a folder, as they are now on disk (not as at the last scan): its own, or with those of its sub
        /// folders.  <paramref name="filter"/> works as on the Search page (words, or patterns such as *.jpg).  Folders
        /// that are links (junctions) are not gone into, and Windows' hidden system folders are left out.  At most
        /// <paramref name="max"/> files; <paramref name="more"/> says there were more.
        /// </summary>
        public static List<Source> FilesIn(string folder, bool subfolders, string filter, int max, out bool more, System.Threading.CancellationToken ct)
            => FilesIn(new[] { folder }, subfolders, filter, max, out more, ct);

        internal static List<Source> FilesIn(string[] folders, bool subfolders, string filter, int max, out bool more, System.Threading.CancellationToken ct)
            => FilesIn(folders, subfolders, new NameSearch.Query(filter), max, out more, ct);

        internal static List<Source> FilesIn(string[] folders, bool subfolders, NameSearch.Query q, int max, out bool more, System.Threading.CancellationToken ct)
        {
            more = false;
            var list = new List<Source>();
            var stack = new Stack<string>();
            if (subfolders && folders.Length > 1) folders = ScanSet.Parts(ScanSet.Canonical(folders));
            for (int i = folders.Length - 1; i >= 0; i--) stack.Push(folders[i].TrimEnd('\\'));
            const FileAttributes hiddenSystem = FileAttributes.Hidden | FileAttributes.System;
            const FileAttributes cloud = FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000;
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                if (IgnoredPaths.Current.Hides(dir)) continue;
                var entries = Rename.FolderListing.List(dir.Length == 2 && dir[1] == ':' ? dir + "\\" : dir);
                if (entries == null) continue;
                try
                {
                    foreach (var e in entries)
                    {
                        var a = (FileAttributes)e.Attributes;
                        string path = dir + "\\" + e.Name;
                        if (IgnoredPaths.Current.Hides(path)) continue;
                        if ((a & FileAttributes.Directory) != 0)
                        {
                            if (subfolders && (a & FileAttributes.ReparsePoint) == 0 && (a & hiddenSystem) != hiddenSystem) stack.Push(path);
                            continue;
                        }
                        // (with what the listing says of the file, for a filter that asks about its size, its date or its folder)
                        if (q.IsRegex)
                        {
                            if (q.Problem != null || (q.HasRegexSize && !q.SizeMatches(e.Size)) || !q.Regex.IsMatch(e.Name)) continue;
                        }
                        else if (!q.IsEmpty && !NameSearch.Matches(e.Name, q, e.Size, e.Modified, dir, folder: false)) continue;
                        if (list.Count >= max)
                        {
                            more = true;
                            return list;
                        }
                        list.Add(new Source
                        {
                            Path = path,
                            Size = e.Size,
                            Created = e.Created,
                            FileId = e.FileId,
                            Modified = e.Modified,
                            Kind = FileTypes.OfName(e.Name),
                            CloudOnly = (a & cloud) != 0,
                            Reparse = (a & FileAttributes.ReparsePoint) != 0,
                            HiddenSystem = (a & hiddenSystem) == hiddenSystem,
                        });
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            return list;
        }

        // ------------------------------------------------------------------ helpers

        public static string ApplyCase(string s, CaseMode mode)
        {
            switch (mode)
            {
                case CaseMode.Lower: return s.ToLower(CultureInfo.CurrentCulture);
                case CaseMode.Upper: return s.ToUpper(CultureInfo.CurrentCulture);
                case CaseMode.Title: return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower(CultureInfo.CurrentCulture));
                case CaseMode.Sentence: return s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s.Substring(1).ToLower(CultureInfo.CurrentCulture);
                default: return s;
            }
        }

        /// <summary>The deepest folder all of these are in (null when they are on different drives).</summary>
        public static string CommonFolder(IEnumerable<string> dirs)
        {
            string common = null;
            foreach (var d0 in dirs)
            {
                string d = d0.TrimEnd('\\');
                if (common == null) { common = d; continue; }
                while (common.Length > 0 && !Safety.IsUnder(d, common))
                {
                    int cut = common.LastIndexOf('\\');
                    common = cut <= 0 ? "" : common.Substring(0, cut);
                }
                if (common.Length == 0) return null;
            }
            return common;
        }

        internal static string Long(string p) => p.StartsWith(@"\\?\") ? p :
            p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);

        /// <summary>
        /// Whether a file or a folder of this name is there: one question to Windows, where File.Exists and then
        /// Directory.Exists are two (a plan asks it for every name it would give).  Only "there" and "not found" are
        /// taken from the one answer; anything else Windows says - a file it holds open itself, a name it cannot make
        /// sense of - is asked the way it was.
        /// </summary>
        static bool There(string longPath)
        {
            if (GetFileAttributesW(longPath) != 0xFFFFFFFF) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == 2 || error == 3) return false;   // ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND
            return File.Exists(longPath) || Directory.Exists(longPath);
        }

        static int LinkCount(string path)
        {
            using (var h = Native.CreateFileW(Long(path), Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, Native.FILE_SHARE_ALL, IntPtr.Zero,
                       Native.OPEN_EXISTING, Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
                return !h.IsInvalid && GetFileInformationByHandle(h, out var info) ? (int)info.Links : 1;
        }

        /// <summary>Names in File Explorer's order: IMG2 before IMG10.</summary>
        [System.Security.SuppressUnmanagedCodeSecurity]
        internal sealed class LogicalComparer : IComparer<string>
        {
            public static readonly LogicalComparer Instance = new LogicalComparer();
            [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
            static extern int StrCmpLogicalW(string a, string b);
            public int Compare(string a, string b) => StrCmpLogicalW(a ?? "", b ?? "");
        }
    }
}
