using System;

namespace Spacetide.Core
{
    public enum FileCategory : byte
    {
        Other = 0,
        Video,
        Audio,
        Images,
        Documents,
        Archives,
        Apps,
        Code,
        Data,
        System,
        Folder,
    }

    /// <summary>Maps file extensions to broad categories without allocating (extensions are packed into a ulong key).</summary>
    public static class FileTypes
    {
        static readonly ulong[] Keys;
        static readonly FileCategory[] Categories;
        static readonly int HashShift;

        // The extensions too long for a key (over 9 characters: safetensors, msixbundle, regtrans-ms).  Looked for only in
        // a name with no dot among its last ten characters, so a name the table answers costs nothing more.
        static string[] LongExtensions = new string[0];
        static FileCategory[] LongCategories = new FileCategory[0];

        // Their place in the File types table: a key no packed one equals (one of 9 characters has bit 63 set too, but
        // then its first character, 32 or more, in the seven bits below it).
        const ulong LongKey = 0x8000000000000002;

        public static readonly FileCategory[] All =
        {
            FileCategory.Video, FileCategory.Audio, FileCategory.Images, FileCategory.Documents, FileCategory.Archives,
            FileCategory.Apps, FileCategory.Code, FileCategory.Data, FileCategory.System, FileCategory.Other,
        };

        static FileTypes()
        {
            // "ts" is deliberately treated as TypeScript (Code): far more common than MPEG transport streams on most PCs.
            var groups = new (FileCategory Category, string Extensions)[]
            {
                (FileCategory.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg m2ts mts vob 3gp ogv divx rm rmvb f4v asf mxf braw r3d prproj"),
                (FileCategory.Audio, "mp3 wav flac aac ogg oga m4a wma aiff aif alac opus mid midi ape dsf dff caf amr ac3 dts mka"),
                (FileCategory.Images, "jpg jpeg png gif bmp tif tiff webp heic heif raw cr2 cr3 nef arw dng orf rw2 raf psd psb ai svg ico icns tga exr hdr dds kra xcf avif jxl"),
                (FileCategory.Documents, "pdf doc docx xls xlsx ppt pptx odt ods odp rtf txt md epub mobi azw azw3 djvu pages numbers key one onepkg pst ost msg eml csv tex xps oxps vsdx pub"),
                (FileCategory.Archives, "zip rar 7z tar gz tgz bz2 xz zst lz lzma cab iso img vhd vhdx vmdk vdi qcow2 dmg wim esd swm jar war apk xapk appx appxbundle msix msixbundle nupkg whl gem crx deb rpm"),
                (FileCategory.Apps, "exe dll msi msp msu sys drv ocx cpl scr com bat cmd ps1 vbs efi mui winmd node pyd so dylib lib a appref-ms lnk url"),
                (FileCategory.Code, "cs c cpp cc h hpp hxx java kt py pyc pyo js mjs cjs ts tsx jsx go rs rb php swift m mm scala lua pl r dart vue svelte html htm css scss sass less json jsonl xml yaml yml toml ini cfg sln csproj vcxproj props targets gradle cmake mk sql sh map pdb obj o ilk ipynb lock wasm class xaml baml resx resources"),
                (FileCategory.Data, "db sqlite sqlite3 mdb accdb dbf ldf mdf ndf frm ibd bak dat bin pak pck vpk ucas utoc bundle assets resource unity3d sav blob idx edb jfm vmem vmsn vmss avhdx nvram parquet h5 hdf5 npy npz pt pth onnx safetensors ckpt gguf tflite pb mat sab"),
                (FileCategory.System, "log tmp temp etl evtx dmp mdmp hdmp cache old swp chk ttf otf woff woff2 fon cat manifest mum inf pnf regtrans-ms blf dmpx cab_ etl_ thumbcache"),
            };
            // One empty slot ends a lookup. Size from the catalog so future extensions fit too.
            int entries = groups.Length;
            foreach (var group in groups)
                foreach (char c in group.Extensions)
                    if (c == ' ') entries++;
            int capacity = 2, shift = 31;
            while (capacity < entries + entries / 2) { capacity *= 2; shift--; }
            Keys = new ulong[capacity];
            Categories = new FileCategory[capacity];
            HashShift = shift;
            foreach (var group in groups) Add(group.Category, group.Extensions);
        }

        static void Add(FileCategory c, string exts)
        {
            for (int start = 0; start < exts.Length;)
            {
                int end = exts.IndexOf(' ', start);
                if (end < 0) end = exts.Length;
                ulong key = Pack(exts, start, end - start);
                if (end - start > 9)
                {
                    Array.Resize(ref LongExtensions, LongExtensions.Length + 1);
                    Array.Resize(ref LongCategories, LongCategories.Length + 1);
                    LongExtensions[LongExtensions.Length - 1] = exts.Substring(start, end - start);
                    LongCategories[LongCategories.Length - 1] = c;
                }
                start = end + 1;
                if (key == 0) continue;
                int slot = Slot(key);
                if (Keys[slot] != 0) continue;
                Keys[slot] = key;
                Categories[slot] = c;
            }
        }

        static int Slot(ulong key)
        {
            uint hash = unchecked((uint)(key ^ (key >> 32)) * 2654435761u);
            int slot = (int)(hash >> HashShift);
            var keys = Keys;
            while (keys[slot] != 0 && keys[slot] != key)
                slot = (slot + 1) & (keys.Length - 1);
            return slot;
        }

        static ulong Pack(string name, int start, int length)
        {
            if (length == 0 || length > 9) return 0;
            ulong k = (ulong)length;
            for (int i = start; i < start + length; i++)
            {
                char lc = name[i];
                if (lc >= 'A' && lc <= 'Z') lc = (char)(lc + 32);
                else if (lc > 127) lc = char.ToLowerInvariant(lc);
                if (lc > 127) return 0;
                k = (k << 7) | lc;
            }
            return k;
        }

        /// <summary>Category of a tree node, computed from the name chars in place.</summary>
        public static FileCategory Of(FileTree t, int id) => Of(t, id, out _);

        // The File types table groups by the same extension it classifies (0 = other, 1 = none).
        internal static FileCategory Of(FileTree t, int id, out ulong extension)
        {
            extension = 1;
            if (t.IsDir(id)) return FileCategory.Folder;
            int start = t.NameStart[id], len = t.NameLen[id];
            return start >= 0 ? Of(new ByteLetters(t.Names), start, len, out extension)
                : Of(new CharLetters(t.WideNames), ~start, len, out extension);
        }

        internal static FileCategory OfFile(NativeArray<byte> names, NativeArray<char> wide, int start, int len)
            => start >= 0 ? Of(new ByteLetters(names), start, len, out _) : Of(new CharLetters(wide), ~start, len, out _);

        static FileCategory Of<T>(T names, int start, int len, out ulong extension) where T : struct, ILetters
        {
            extension = 1;
            int dot = -1;
            for (int i = len - 1; i > 0 && i >= len - 10; i--)
                if (names[start + i] == '.') { dot = i; break; }
            if (dot < 0 && len > 11) return Long(names, start, len, ref extension);
            if (dot < 0 || dot == len - 1) return FileCategory.Other;
            int el = len - dot - 1;
            ulong k = (ulong)el;
            for (int i = dot + 1; i < len; i++)
            {
                char c = names[start + i];
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                else if (c > 127)
                {
                    extension = 0;
                    return FileCategory.Other;
                }
                k = (k << 7) | c;
            }
            extension = k + 2;
            // Windows' memory files are system data, not programs, despite the .sys extension.
            if (k == Sys && len == 12 && dot == 8 && (Starts(names, start, "pagefile") || Starts(names, start, "hiberfil") || Starts(names, start, "swapfile")))
                return FileCategory.System;
            return Categories[Slot(k)];
        }

        /// <summary>A name with no dot among its last ten characters: one of the long extensions, or none.</summary>
        static FileCategory Long<T>(T names, int start, int len, ref ulong extension) where T : struct, ILetters
        {
            var longer = LongExtensions;
            for (int e = 0; e < longer.Length; e++)
            {
                string x = longer[e];
                int dot = len - x.Length - 1;
                if (dot <= 0 || names[start + dot] != '.') continue;
                int i = 0;
                for (; i < x.Length; i++)
                {
                    char c = names[start + dot + 1 + i];
                    if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                    if (c != x[i]) break;
                }
                if (i < x.Length) continue;
                extension = LongKey + (ulong)e;
                return LongCategories[e];
            }
            return FileCategory.Other;
        }

        /// <summary>Category of a file by its name alone (files not in the scan, such as a folder listed to be organized).</summary>
        public static FileCategory OfName(string name)
        {
            if (string.IsNullOrEmpty(name)) return FileCategory.Other;
            int dot = name.LastIndexOf('.', name.Length - 1, Math.Min(name.Length, 10));
            if (dot < 0 && name.Length > 11)
            {
                for (int e = 0; e < LongExtensions.Length; e++)
                {
                    string x = LongExtensions[e];
                    int at = name.Length - x.Length - 1;
                    if (at > 0 && name[at] == '.' && string.Compare(name, at + 1, x, 0, x.Length, StringComparison.OrdinalIgnoreCase) == 0)
                        return LongCategories[e];
                }
                return FileCategory.Other;
            }
            if (dot <= 0 || dot == name.Length - 1) return FileCategory.Other;
            ulong key = Pack(name, dot + 1, name.Length - dot - 1);
            if (dot == 8 && name.Length == 12 && key == Sys)
            {
                if (string.Equals(name, "pagefile.sys", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "hiberfil.sys", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "swapfile.sys", StringComparison.OrdinalIgnoreCase)) return FileCategory.System;
            }
            return Categories[Slot(key)];
        }

        static readonly ulong Sys = Pack("sys", 0, 3);

        static bool Starts<T>(T names, int start, string s) where T : struct, ILetters
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = names[start + i];
                if ((uint)(c - 'A') <= 25) c = (char)(c + 32);
                else if (c > 127) c = char.ToLowerInvariant(c);
                if (c != s[i]) return false;
            }
            return true;
        }

        /// <summary>The category in one word, as the filters and tables show it ("Archives", "Programs", "Data").</summary>
        public static string ShortName(FileCategory c) => c switch
        {
            FileCategory.Archives => "Archives",
            FileCategory.Apps => "Programs",
            FileCategory.Code => "Code",
            FileCategory.Data => "Data",
            FileCategory.System => "System",
            _ => Name(c)
        };

        /// <summary>The category in full, as the File types legend explains it.</summary>
        public static string Name(FileCategory c)
        {
            switch (c)
            {
                case FileCategory.Video: return "Video";
                case FileCategory.Audio: return "Audio";
                case FileCategory.Images: return "Images";
                case FileCategory.Documents: return "Documents";
                case FileCategory.Archives: return "Archives & disk images";
                case FileCategory.Apps: return "Programs & libraries";
                case FileCategory.Code: return "Code & development";
                case FileCategory.Data: return "Data, databases & game assets";
                case FileCategory.System: return "System, logs & temporary";
                case FileCategory.Folder: return "Folder";
                default: return "Other";
            }
        }

        /// <summary>ARGB color per category (tuned for the dark theme).</summary>
        public static uint Color(FileCategory c)
        {
            switch (c)
            {
                case FileCategory.Video: return 0xFFFF5C8A;
                case FileCategory.Audio: return 0xFFFF9F43;
                case FileCategory.Images: return 0xFF2ED573;
                case FileCategory.Documents: return 0xFF3E9BFF;
                case FileCategory.Archives: return 0xFFA66CFF;
                case FileCategory.Apps: return 0xFF18D2C5;
                case FileCategory.Code: return 0xFFFFD24A;
                case FileCategory.Data: return 0xFFF368E0;
                case FileCategory.System: return 0xFF8496B0;
                case FileCategory.Folder: return 0xFF4A5470;
                default: return 0xFF5F6A85;
            }
        }

        // ---- age buckets (for "activity" colouring) ----

        public static readonly string[] AgeBucketNames = { "Today", "This week", "This month", "Last 3 months", "This year", "1-3 years", "Older" };
        // hot to cold: red for today through to violet for older than three years.  Old is a colour too, not grey: a
        // folder of old files is the usual case deep down, and a chart of grey looked broken.
        static readonly uint[] AgeColors = { 0xFFFF4D6D, 0xFFFF8C42, 0xFFFFC94A, 0xFF9BE15D, 0xFF33C6FF, 0xFF5B7CFA, 0xFF9A7BE8 };

        public static int AgeBucket(long fileTime, long nowFileTime)
        {
            if (fileTime <= 0) return 6;
            double days = (nowFileTime - fileTime) / 864000000000.0;
            if (days < 1) return 0;
            if (days < 7) return 1;
            if (days < 31) return 2;
            if (days < 92) return 3;
            if (days < 366) return 4;
            if (days < 1096) return 5;
            return 6;
        }

        public static uint AgeColor(int bucket) => AgeColors[Math.Max(0, Math.Min(6, bucket))];
    }
}
