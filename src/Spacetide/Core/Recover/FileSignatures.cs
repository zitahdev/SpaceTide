using System;
using System.Collections.Generic;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// How files of well-known types begin.  A deleted file's clusters being free says nothing about what is in them
    /// now; a .jpg whose first cluster begins as a JPEG does is very likely still that picture, one that begins as
    /// something else is not.  Types without a fixed beginning (text, most data files) cannot be checked this way.
    /// </summary>
    public static class FileSignatures
    {
        public const int NotKnown = 0, Matches = 1, Differs = 2;

        struct Sig
        {
            public int At;
            public string Bytes;   // one character per byte, shared with the content checks
        }

        static readonly Dictionary<string, List<Sig>> ByExtension = Make();

        static Dictionary<string, List<Sig>> Make()
        {
            var d = new Dictionary<string, List<Sig>>(StringComparer.OrdinalIgnoreCase);
            void Add(string extensions, int at, string bytes)
            {
                foreach (string e in extensions.Split(' '))
                {
                    if (!d.TryGetValue(e, out var list)) d[e] = list = new List<Sig>(1);
                    list.Add(new Sig { At = at, Bytes = bytes });
                }
            }

            Add("jpg jpeg jfif", 0, "\u00FF\u00D8\u00FF");
            Add("png", 0, "\u0089PNG\u000D\u000A\u001A\u000A");
            Add("gif", 0, "GIF8");
            Add("bmp", 0, "BM");
            Add("webp wav avi", 0, "RIFF");
            Add("wav avi", 0, "RIFX");         // the same with its numbers the other way round (rare)
            Add("wav", 0, "RF64");             // a sound of more than 4 GB
            Add("tif tiff cr2 nef arw dng", 0, "II*\u0000");
            Add("tif tiff nef", 0, "MM\u0000*");
            Add("mp4 m4v m4a mov 3gp heic heif avif cr3", 4, "ftyp");
            Add("mov", 4, "moov");
            Add("mov", 4, "mdat");
            Add("mov", 4, "wide");
            Add("mov", 4, "free");
            Add("pdf", 0, "%PDF");
            Add("zip docx xlsx pptx jar apk odt ods odp epub nupkg vsix xpi whl", 0, "PK\u0003\u0004");
            Add("zip", 0, "PK\u0005\u0006");
            Add("doc xls ppt msi msg", 0, "\u00D0\u00CF\u0011\u00E0\u00A1\u00B1\u001A\u00E1");
            Add("7z", 0, "7z\u00BC\u00AF'\u001C");
            Add("rar", 0, "Rar!");
            Add("gz tgz", 0, "\u001F\u008B");
            Add("xz", 0, "\u00FD7zXZ\u0000");
            Add("bz2", 0, "BZh");
            Add("zst", 0, "(\u00B5/\u00FD");
            Add("exe dll sys ocx scr mui pyd node", 0, "MZ");
            Add("mp3", 0, "ID3");
            Add("mp3", 0, "\u00FF\u00FB");
            Add("mp3", 0, "\u00FF\u00F3");
            Add("mp3", 0, "\u00FF\u00F2");
            Add("flac", 0, "fLaC");
            Add("ogg opus", 0, "OggS");
            Add("mkv webm", 0, "\u001AE\u00DF\u00A3");
            Add("sqlite db3", 0, "SQLite format 3");
            Add("psd", 0, "8BPS");
            Add("lnk", 0, "L\u0000\u0000\u0000\u0001\u0014\u0002\u0000");
            Add("cab", 0, "MSCF");
            Add("cab", 0, "ISc(");     // InstallShield's cabinets, as drivers and older installers come in
            Add("class", 0, "\u00CA\u00FE\u00BA\u00BE");
            Add("rtf", 0, "{\\rtf");
            Add("wasm", 0, "\u0000asm");
            Add("ttf", 0, "\u0000\u0001\u0000\u0000");
            Add("otf", 0, "OTTO");
            Add("woff", 0, "wOFF");
            Add("woff2", 0, "wOF2");
            Add("ico", 0, "\u0000\u0000\u0001\u0000");
            Add("pdb", 0, "Microsoft C/C++ MSF 7.00");
            Add("lib", 0, "!<arch>");
            Add("evtx", 0, "ElfFile");
            return d;
        }

        /// <summary>Whether <paramref name="first"/> (the file's first <paramref name="length"/> bytes) begins as a
        /// file named <paramref name="name"/> should: <see cref="Matches"/>, <see cref="Differs"/>, or
        /// <see cref="NotKnown"/> for a type with no fixed beginning.</summary>
        public static int Check(string name, byte[] first, int length)
        {
            int dot = name.LastIndexOf('.');
            if (dot < 0 || dot < name.LastIndexOf('\\')) return NotKnown;
            if (!ByExtension.TryGetValue(name.Substring(dot + 1), out var list)) return NotKnown;
            foreach (var s in list)
                if (FileChecks.At(first, length, s.At, s.Bytes)) return Matches;
            return Differs;
        }
    }
}
