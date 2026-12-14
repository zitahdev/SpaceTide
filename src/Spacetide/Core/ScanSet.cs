using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Spacetide.Core
{
    /// <summary>
    /// A scan of several drives and folders at once.  It is written as one string - the folders, each in its usual
    /// form ("C:\", "D:\Projects"), sorted and joined with '|' (a character no path can contain) - and that string is
    /// what the scan is: two scans are of the same thing, and so comparable in the growth history, only when their
    /// strings are equal.  A single folder is never a set; its string is just its path, as before.
    /// </summary>
    public static class ScanSet
    {
        public const char Separator = '|';

        public static bool IsSet(string target) => !string.IsNullOrEmpty(target) && target.IndexOf(Separator) >= 0;

        /// <summary>The folders of a target (one for a plain path).</summary>
        public static string[] Parts(string target)
        {
            if (string.IsNullOrEmpty(target)) return new string[0];
            return target.Split(new[] { Separator }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
        }

        /// <summary>
        /// Paths as people type or paste them: separated by ; | or new lines, in quotes or not, %VARIABLES% expanded, a
        /// drive written "D:" made "D:\".  Whether they exist is the caller's to check.
        /// </summary>
        public static List<string> ParsePaths(string text)
        {
            var paths = new List<string>();
            if (string.IsNullOrEmpty(text)) return paths;
            int start = 0;
            bool quoted = false;
            for (int i = 0; i <= text.Length; i++)
            {
                char c = i == text.Length ? Separator : text[i];
                if (c == '"') quoted = !quoted;
                // A semicolon can be part of a file name copied with Explorer's Copy as path.
                if (c != Separator && c != '\n' && c != '\r' && (c != ';' || quoted)) continue;
                string p = text.Substring(start, i - start).Trim().Trim('"').Trim();
                start = i + 1;
                quoted = false;
                if (p.IndexOf('%') >= 0) p = Environment.ExpandEnvironmentVariables(p);
                if (p.Length == 0) continue;
                if (p.Length == 2 && p[1] == ':') p += "\\";
                paths.Add(p);
            }
            return paths;
        }

        public static string Canonical(IEnumerable<string> folders)
        {
            var list = new List<string>();
            foreach (string f in folders)
            {
                if (string.IsNullOrWhiteSpace(f)) continue;
                try { list.Add(Scanning.ScanEngine.NormalizePath(f)); }
                catch { continue; }
            }
            SortRoots(list);
            return string.Join(Separator.ToString(), list);
        }

        /// <summary>Collapse normalized paths to the sorted scan roots. Check just the actual ancestors,
        /// even when names like "Photos-old" sort between "Photos" and "Photos\Trips".</summary>
        internal static void SortRoots(List<string> paths, Dictionary<string, string> included = null)
        {
            if (paths.Count < 2) return;
            var byPath = new Dictionary<string, string>(paths.Count, StringComparer.OrdinalIgnoreCase);
            int count = 0;
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i], key = path.EndsWith("\\", StringComparison.Ordinal) ? path.TrimEnd('\\') : path;
                if (byPath.ContainsKey(key)) continue;
                byPath.Add(key, path);
                paths[count++] = path;
            }
            int roots = 0;
            for (int i = 0; i < count; i++)
            {
                string path = paths[i];
                string parent = null;
                for (int slash = path.IndexOf('\\', 2); slash >= 0 && slash < path.Length - 1; slash = path.IndexOf('\\', slash + 1))
                    if (byPath.TryGetValue(path.Substring(0, slash), out parent)) break;
                if (parent == null) paths[roots++] = path;
                else if (included != null) included[path] = parent;
            }
            paths.RemoveRange(roots, paths.Count - roots);
            paths.Sort(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The target with its folders in their one written form (see <see cref="Canonical"/>).</summary>
        public static string Canonical(string target) => Canonical(Parts(target));

        /// <summary>True when <paramref name="inner"/> is <paramref name="outer"/> or inside it.</summary>
        public static bool Contains(string outer, string inner)
        {
            string o = outer.TrimEnd('\\'), i = inner.TrimEnd('\\');
            return string.Equals(o, i, StringComparison.OrdinalIgnoreCase) || i.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Every local drive that is ready (fixed and removable; not network or optical drives).</summary>
        public static List<VolumeInfo> LocalDrives() =>
            VolumeInfo.GetAll(localOnly: true).Where(v => v.IsReady && v.Letter != '\0' && v.IsLocal).OrderBy(v => v.Letter).ToList();

        internal static bool IsDriveRoot(string p) => (p.Length == 2 || p.Length == 3 && p[2] == '\\') && p[1] == ':';

        /// <summary>A folder's short name: "C:" for a drive, else its own name.</summary>
        public static string ShortName(string path)
        {
            string t = (path ?? "").TrimEnd('\\');
            if (IsDriveRoot(t)) return t;
            int cut = t.LastIndexOf('\\');
            return cut < 0 ? t : t.Substring(cut + 1);
        }

        /// <summary>
        /// A name for the scan: the folder itself for one folder; "C:, D: and E:" or "Projects and Photos" for up to three;
        /// "5 drives", "8 folders" or "4 drives and folders" beyond that.
        /// </summary>
        public static string Label(string target)
        {
            var parts = Parts(target);
            if (parts.Length <= 1) return parts.Length == 1 ? parts[0] : "";
            if (parts.Length <= 3)
            {
                var names = parts.Select(ShortName).ToList();
                // two folders of the same name ("D:\Work\src", "E:\src"): their whole paths say which is which
                if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() < names.Count) names = parts.Select(p => p.TrimEnd('\\')).ToList();
                return names.Count == 2 ? names[0] + " and " + names[1] : names[0] + ", " + names[1] + " and " + names[2];
            }
            int drives = parts.Count(IsDriveRoot);
            return drives == parts.Length ? parts.Length + " drives"
                 : drives == 0 ? parts.Length + " folders"
                 : parts.Length + " drives and folders";
        }

        /// <summary>Every folder of the set on one line ("C:\, D:\Projects").</summary>
        public static string Describe(string target) => string.Join(", ", Parts(target));

        /// <summary>
        /// A file or folder name for the target's saved scan and history.  A plain path keeps its readable form
        /// ("C__Users_me"); a set - which may name ten long paths - gets a short name from a hash of its string.
        /// </summary>
        public static string FileKey(string target)
        {
            if (IsSet(target))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(target.ToUpperInvariant());
                return "set_" + Duplicates.XxHash64.Hash(bytes, 0, bytes.Length).ToString("x16");
            }
            var sb = new StringBuilder();
            foreach (char c in (target ?? "").TrimEnd('\\')) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.ToString();
        }
    }
}
