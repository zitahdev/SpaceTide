using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI;

namespace Spacetide.Cli
{
    /// <summary>
    /// Names are kept one byte a letter, and the few with a letter beyond U+00FF (Latin-1) apart, two bytes a letter
    /// (<see cref="FileTree.Names"/>).  Real files with names of both kinds, side by side in one folder: everything that
    /// reads names must find each one whole - the scan, paths, search, the name order, filters, types, the CSV, and a
    /// saved scan in this format and in the one before.
    /// </summary>
    static class NameStoreFixtures
    {
        internal static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- names one byte a letter --");
            var files = new[]
            {
                "plain.txt", "été.TXT", "naïve Ü.doc", "日本.png", "😀 smile.jpg", "Ω.dat", "IMG10.jpg", "IMG2.jpg",
                "x, y é.txt", "a, b 日本.txt", @"Ωmega folder\inside.txt", @"Ωmega folder\日本 inner.log", @"café\crème.txt",
            };
            foreach (string f in files)
            {
                string path = Path.Combine(dir, f);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, f);
            }
            var t = ScanEngine.Scan(new ScanOptions { Path = dir, Method = ScanMethod.Enumerate }, new ScanProgress(), CancellationToken.None);
            Verify(t, "a standard scan");

            // a saved scan, in this format and in the one before (two bytes a letter), opens with every name
            string oldData = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(dir + "-data"));
            try
            {
                ScanCache.Save(t);
                var info = ScanCache.Find(t.Target);
                var reopened = info == null ? null : ScanCache.Load(info.File, 30);
                check(reopened != null && reopened.WideNames.Length > 0 && reopened.Count == t.Count && !reopened.SavedInOlderFormat,
                    "a saved scan with names of both kinds reopens");
                if (reopened != null) Verify(reopened, "a reopened scan");
                ScanCache.SaveTwoBytesForTests = true;
                try { ScanCache.Save(t); }
                finally { ScanCache.SaveTwoBytesForTests = false; }
                info = ScanCache.Find(t.Target);
                var older = info == null ? null : ScanCache.Load(info.File, 30);
                check(older != null && older.WideNames.Length > 0 && older.Count == t.Count && ScanCache.List().Any(i => i.File == info.File) &&
                      older.SavedInOlderFormat, "a scan saved in the earlier format (two bytes a letter) is listed, opens and is to be saved again");
                if (older != null) Verify(older, "a scan saved in the earlier format");
            }
            finally { Environment.SetEnvironmentVariable("SPACETIDE_DATA", oldData); }

            void Verify(FileTree tree, string what)
            {
                // where each name is kept, and every path both ways
                bool pools = true, paths = true;
                long wideLetters = 0;
                foreach (string f in files.Concat(new[] { "Ωmega folder", "café" }))
                {
                    string path = Path.Combine(dir, f);
                    int id = tree.FindByPath(path);
                    string name = Path.GetFileName(f);
                    paths &= id >= 0 && tree.GetPath(id) == path && tree.GetName(id) == name && tree.NameEquals(id, name.ToUpperInvariant());
                    if (id < 0) continue;
                    bool wide = !Letters.Narrow(name);
                    pools &= (tree.NameStart[id] < 0) == wide;
                    if (wide) wideLetters += name.Length;
                }
                check(paths, what + ": every name of either kind gives its path, and its path finds it, in any case of the letters");
                check(pools && tree.WideNames.Length >= wideLetters,
                    what + $": names beyond Latin-1 are kept apart ({tree.WideNames.Length} letters), the others one byte a letter");

                // search: words, patterns and regular expressions, in any case, in either kind of name
                string Found(string query) => string.Join("|", NameSearch.Find(tree, new NameSearch.Query(query), NameSearch.Kind.All, 100, out _)
                    .Select(tree.GetName).OrderBy(s => s, StringComparer.Ordinal));
                var searches = new[]
                {
                    ("日本", "a, b 日本.txt|日本 inner.log|日本.png"), ("ÉTÉ", "été.TXT"), ("ü", "naïve Ü.doc"), ("ω", "Ω.dat|Ωmega folder"),
                    ("*.png", "日本.png"), ("/^日/", "日本 inner.log|日本.png"), ("/é/", "café|x, y é.txt|été.TXT"), ("😀", "😀 smile.jpg"),
                    ("crÈme ext:txt", "crème.txt"),
                };
                var wrong = searches.Where(s => Found(s.Item1) != s.Item2).Select(s => $"{s.Item1}: {Found(s.Item1)}").ToList();
                check(wrong.Count == 0, what + ": search finds names of either kind by word, pattern, regular expression and filter" +
                    (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong)));

                // the name order: digits by their value, capitals or not, across both kinds
                int top = tree.FindByPath(dir);
                var children = tree.Children(top).ToList();
                var byName = children.ToList();
                byName.Sort((a, b) => NameSearch.CompareNames(tree, a, b));
                var expected = children.Select(tree.GetName).ToList();
                expected.Sort((a, b) => NameSearch.CompareNames(a.ToCharArray(), 0, a.Length, b.ToCharArray(), 0, b.Length));
                check(byName.Select(tree.GetName).SequenceEqual(expected) &&
                      byName.Select(tree.GetName).ToList().IndexOf("IMG2.jpg") < byName.Select(tree.GetName).ToList().IndexOf("IMG10.jpg"),
                    what + ": names of both kinds sort as their strings do (IMG2 before IMG10)");

                // types, extensions and the filters of Explore
                int png = tree.FindByPath(Path.Combine(dir, "日本.png")), jpg = tree.FindByPath(Path.Combine(dir, "😀 smile.jpg"));
                int omega = tree.FindByPath(Path.Combine(dir, "Ωmega folder"));
                check(FileTypes.Of(tree, png) == FileCategory.Images && FileTypes.Of(tree, jpg) == FileCategory.Images &&
                      tree.GetExtension(png) == "png" && tree.GetExtension(tree.FindByPath(Path.Combine(dir, "été.TXT"))) == "txt" &&
                      ItemFilter.Matcher.For("*.PNG", false).Matches(tree, png) && ItemFilter.Matcher.For("ω*", false).Matches(tree, omega) &&
                      !ItemFilter.Matcher.For("*.jpg", false).Matches(tree, png),
                    what + ": types, extensions and Explore's filters read names of either kind");

                // the CSV: every path, as it is, quoted where it must be
                string csv = Path.Combine(dir + "-data", "names.csv");
                Directory.CreateDirectory(Path.GetDirectoryName(csv));
                Export.WriteReport(tree, tree.Root, csv, CsvScope.FilesAndFolders);
                var lines = File.ReadAllLines(csv, Encoding.UTF8);
                bool all = files.All(f =>
                {
                    string path = Path.Combine(dir, f);
                    return lines.Any(l => l.StartsWith(path.Contains(",") ? "\"" + path + "\"," : path + ",", StringComparison.Ordinal));
                });
                check(all, what + ": the CSV holds every path whole, names of either kind");
            }
        }
    }
}
