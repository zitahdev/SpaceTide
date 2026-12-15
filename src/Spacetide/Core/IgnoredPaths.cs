using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Spacetide.Core.Scanning;

namespace Spacetide.Core
{
    // Publish the whole list at once. A worker holding a list never sees it change under it.
    internal sealed class IgnoredPaths
    {
        internal static readonly IgnoredPaths Empty = new IgnoredPaths(Array.Empty<string>());
        internal static volatile IgnoredPaths Current = Empty;
        internal const string Reason = "This path is on the ignore list in Settings.";
        internal const string ContainsIgnored = "This folder contains an ignored path. Select individual items inside it.";

        internal readonly string[] Paths;
        readonly HashSet<string> _exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly string[] _prefixes;

        internal IgnoredPaths(IEnumerable<string> paths)
        {
            var list = new List<string>();
            foreach (string input in paths)
            {
                string path = Normalize(input);
                if (path == null || !_exact.Add(path.TrimEnd('\\'))) continue;
                list.Add(path);
                for (int i = path.LastIndexOf('\\'); i > 1; i = path.LastIndexOf('\\', i - 1))
                    if (!_parents.Add(path.Substring(0, i))) break;
            }
            Paths = list.ToArray();
            // Keep nested entries in Settings, even when a parent currently covers them.
            ScanSet.SortRoots(list);
            _prefixes = list.Select(p => p.TrimEnd('\\') + "\\").ToArray();
            Array.Sort(_prefixes, StringComparer.OrdinalIgnoreCase);
        }

        static string Plain(string path) =>
            path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path.Substring(8) :
            path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;

        static readonly char[] Invalid = Path.GetInvalidFileNameChars().Where(c => c != '\\' && c != ':').ToArray();

        internal static string Normalize(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string p = Plain(input.Trim().Trim('"').Replace('/', '\\'));
            bool drive = p.Length >= 3 && (uint)((p[0] | 32) - 'a') <= 25 && p[1] == ':' && p[2] == '\\';
            if (!drive && !p.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            if (p.IndexOfAny(Invalid) >= 0 ||
                p.IndexOf(':', drive ? 2 : 0) >= 0) return null;
            try
            {
                string full = ScanEngine.NormalizePath(p);
                if (!drive && full.TrimEnd('\\').IndexOf('\\', 2) < 3) return null;
                return drive && full.Length == 3 ? full : full.TrimEnd('\\');
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException) { return null; }
        }

        internal bool Active => Paths.Length != 0;

        internal bool Hides(string path)
        {
            if (!Active || string.IsNullOrEmpty(path)) return false;
            path = Plain(path).Replace('/', '\\');
            if (_exact.Contains(path.TrimEnd('\\'))) return true;
            // Prefixes end in a separator and do not overlap. Only the nearest preceding one can match.
            int i = Array.BinarySearch(_prefixes, path, StringComparer.OrdinalIgnoreCase);
            return i >= 0 || ~i > 0 && path.StartsWith(_prefixes[~i - 1], StringComparison.OrdinalIgnoreCase);
        }

        internal bool Below(string folder) => Active && !string.IsNullOrEmpty(folder) &&
            _parents.Contains(Plain(folder).Replace('/', '\\').TrimEnd('\\'));

        internal string Block(string path, bool folder) =>
            Hides(path) ? Reason : folder && Below(path) ? ContainsIgnored : null;

        // Resolve the rules through the scan's child indexes. Don't construct a path for every file.
        internal FileTree Apply(FileTree tree)
        {
            if (tree == null || tree.AppliedIgnores == this || !Active && tree.AppliedIgnores == null) return tree;
            var scan = tree.FullIndex;
            if (scan.Metric != tree.Metric) scan.SortChildren(tree.Metric);
            if (scan.RecentDays != tree.RecentDays) scan.ComputeRecent(tree.RecentDays);
            if (!Active || !scan.IsSet && !Below(scan.RootPath) && !Hides(scan.RootPath)) return scan;
            bool[] hide = null;
            void Hide(int id)
            {
                if (id >= 0 && id != scan.Root) (hide ??= new bool[scan.Count])[id] = true;
            }
            if (scan.IsSet || Hides(scan.RootPath))
            {
                int start = scan.ChildStart[scan.Root], end = start + scan.ChildCount[scan.Root];
                for (int i = start; i < end; i++)
                {
                    int child = scan.ChildList[i];
                    if (!scan.IsSet || Hides(scan.GetPath(child))) Hide(child);
                }
            }
            foreach (string path in Paths) Hide(scan.FindByPath(path));
            if (hide == null) return scan;
            return scan.WithoutIgnored(hide, this);
        }
    }
}
