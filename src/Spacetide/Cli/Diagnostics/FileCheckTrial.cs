using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.Cli
{
    /// <summary>
    /// --check-files &lt;folder&gt; - what the Recover page's checks say of files that are there and whole, and
    /// whether they notice damage.  Files are only read.
    /// <para>Every file under the folder (up to so many per extension) is judged exactly as a rebuilt deleted file
    /// is (<see cref="Recovery.Judge"/>).  A file that is there is whole, so every "not complete" is the check's
    /// mistake, and is listed.  With --damage, each file judged complete is then damaged in memory four ways - a
    /// cluster in the middle blanked, or filled with something else; the same at its end - and judged again: how
    /// often the damage is noticed is what "complete" is worth for that kind of file.  Of every damaged copy that
    /// is noticed, what is left is saved too (in memory), and what was saved is held against the same checks: it
    /// must pass as a whole file of its kind.</para>
    /// </summary>
    static class FileCheckTrial
    {
        const int Cluster = 4096;
        static readonly string[] Ways = { "middle blank", "middle other", "end blank", "end other" };

        sealed class Tally
        {
            public readonly Dictionary<string, int> Extensions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public long Files, Bytes, Tried, Ms;
            public readonly int[] By = new int[9];
            public readonly long[] Caught = new long[4];
            /// <summary>Of the damaged copies that were noticed: written anew from their parts that are whole (and how
            /// much of the file that was, added up); kept as they are; called gone; and written anew into something
            /// that does not pass as a file of its kind - which must not happen.</summary>
            public readonly long[] Anew = new long[4], Share = new long[4], AsItIs = new long[4], Gone = new long[4];
            public long Bad;
            public readonly List<string> BadExamples = new List<string>();
            /// <summary>Per thing said of a file that was not called complete: how many, and the first few.</summary>
            public readonly Dictionary<string, List<string>> Odd = new Dictionary<string, List<string>>();
            public readonly Dictionary<string, int> OddCount = new Dictionary<string, int>();
        }

        public static bool Run(StringBuilder sb, string folder, int perType, int maxMb, bool damage, bool each, string only)
        {
            var sw = Stopwatch.StartNew();
            var byExtension = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            long seen = 0, maxBytes = (long)maxMb << 20;
            var wanted = only == null ? null : new HashSet<string>(only.ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries));
            var todo = new Stack<string>();
            todo.Push(Path.GetFullPath(folder));
            while (todo.Count > 0)
            {
                string dir = todo.Pop();
                try
                {
                    foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((e.Attributes & FileAttributes.Directory) != 0) { todo.Push(e.FullName); continue; }
                        seen++;
                        string ext = e.Extension.Length > 1 && e.Extension.Length <= 12 ? e.Extension.Substring(1).ToLowerInvariant() : "(none)";
                        if (wanted != null && !wanted.Contains(ext)) continue;
                        if (!byExtension.TryGetValue(ext, out var list)) byExtension[ext] = list = new List<string>();
                        if (list.Count < perType && ((FileInfo)e).Length > 0 && ((FileInfo)e).Length <= maxBytes) list.Add(e.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException) { }
            }
            sb.AppendLine($"=== What the checks say of files that are there, under {folder} ===");
            sb.AppendLine($"{seen:N0} files of {byExtension.Count:N0} types; up to {perType:N0} of each type read (none over {maxMb:N0} MB). Files are only read.");

            var kinds = new SortedDictionary<string, Tally>(StringComparer.Ordinal);
            var rnd = new byte[Cluster];
            foreach (var pair in byExtension.OrderBy(p => p.Key, StringComparer.Ordinal))
                foreach (string path in pair.Value)
                {
                    Recovery.Outcome o;
                    byte[] all = null;
                    long began = sw.ElapsedMilliseconds;
                    try
                    {
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                        {
                            Stream s = fs;
                            if (fs.Length <= 64 << 20)
                            {
                                all = new byte[fs.Length];
                                int got = 0, k;
                                while (got < all.Length && (k = fs.Read(all, got, all.Length - got)) > 0) got += k;
                                if (got != all.Length) continue;        // it changed meanwhile
                                s = new MemoryStream(all);
                            }
                            o = Recovery.Judge(path, s, Cluster, false);
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                    string key = o.Kind ?? (o.Proof == Proof.Structure ? "text" : "(no check)");
                    // (a JPEG stored in several passes is held against its marks only: counted apart from those taken apart block by block)
                    if (key == "jpeg" && o.Whole && !o.What.Contains("unpack")) key = "jpeg, passes";
                    if (!kinds.TryGetValue(key, out var t)) kinds[key] = t = new Tally();
                    t.Extensions.TryGetValue(pair.Key, out int had);
                    t.Extensions[pair.Key] = had + 1;
                    t.Files++;
                    t.Bytes += o.Bytes;
                    t.Ms += sw.ElapsedMilliseconds - began;
                    t.By[(int)o.Proof]++;
                    if (each) sb.AppendLine($"  {Recovery.Says(o.Proof)} - {o.What}: {path}");
                    if (!o.Whole && (o.Kind != null || o.Proof == Proof.Broken))
                    {
                        // (numbers taken out, so that "frame 12" and "frame 9,301" are one line)
                        string said = Recovery.Says(o.Proof) + " - " + System.Text.RegularExpressions.Regex.Replace(o.What, "[0-9][0-9,]*", "N");
                        if (!t.Odd.TryGetValue(said, out var examples)) { t.Odd[said] = examples = new List<string>(); t.OddCount[said] = 0; }
                        t.OddCount[said]++;
                        if (examples.Count < 6) examples.Add($"{path} ({Format.Bytes(o.Bytes)})");
                    }
                    if (!damage || !o.Whole || all == null || all.Length < 4 * Cluster) continue;

                    // damaged four ways, each put right again before the next
                    t.Tried++;
                    long middle = all.Length / Cluster / 2 * (long)Cluster, last = (all.Length - 1) / Cluster * (long)Cluster;
                    if (all.Length - last < Cluster / 2) last -= Cluster;     // (a last cluster of a few bytes says little)
                    uint x = (uint)all.Length | 1;
                    for (int i = 0; i < rnd.Length; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; rnd[i] = (byte)(x >> 8); }
                    for (int way = 0; way < 4; way++)
                    {
                        long at = way < 2 ? middle : last;
                        int n = (int)Math.Min(way < 2 ? Cluster : all.Length - at, all.Length - at);
                        var keep = new byte[n];
                        Buffer.BlockCopy(all, (int)at, keep, 0, n);
                        for (int i = 0; i < n; i++) all[at + i] = way % 2 == 0 ? (byte)0 : rnd[i % Cluster];
                        var d = Recovery.Judge(path, new MemoryStream(all), Cluster, false);
                        if (!d.Whole)
                        {
                            t.Caught[way]++;
                            if (d.Proof == Proof.NoCheck) { }          // a maybe: nothing is said of what is left
                            else if (d.Proof != Proof.Partly) t.Gone[way]++;
                            else if (d.Left == null) t.AsItIs[way]++;
                            else
                            {
                                // what is left, written anew: it must pass as a whole file of its kind
                                var to = new MemoryStream();
                                var left = Salvage.Try(path, new MemoryStream(all), d.Blanks, to);
                                var passes = left == null ? FileChecks.Result.Broken : FileChecks.Check(path, new MemoryStream(to.ToArray()), out _);
                                if (passes == FileChecks.Result.Structure || passes == FileChecks.Result.EveryByte) { t.Anew[way]++; t.Share[way] += left.Share; }
                                else
                                {
                                    t.Bad++;
                                    if (t.BadExamples.Count < 6) t.BadExamples.Add($"{Ways[way]}: {path} ({Format.Bytes(o.Bytes)})");
                                }
                            }
                        }
                        Buffer.BlockCopy(keep, 0, all, (int)at, n);
                    }
                }

            sb.AppendLine();
            sb.AppendLine($"{"kind",-12} {"files",7} {"size",10}  {"every byte",10} {"structure",9} {"maybe",6} {"NOT",5}" + (damage ? $"   damage noticed: {string.Join(", ", Ways)} (of files tried)" : "") + "   types");
            foreach (var kv in kinds)
            {
                var t = kv.Value;
                string types = string.Join(" ", t.Extensions.OrderByDescending(e => e.Value).Take(8).Select(e => e.Key));
                string noticed = !damage ? "" : t.Tried == 0 ? "   -" : "   " + string.Join(", ", t.Caught.Select(c => $"{100.0 * c / t.Tried,3:0}%")) + $" of {t.Tried:N0}";
                sb.AppendLine($"{kv.Key,-12} {t.Files,7:N0} {Format.Bytes(t.Bytes),10}  {t.By[(int)Proof.EveryByte],10:N0} {t.By[(int)Proof.Structure],9:N0} {t.By[(int)Proof.NoCheck],6:N0} " +
                              $"{t.By[(int)Proof.Broken] + t.By[(int)Proof.Erased] + t.By[(int)Proof.Partly],5:N0}{noticed}   {types}");
            }
            sb.AppendLine();
            sb.AppendLine("How fast each kind is judged (reading from the disk included):");
            foreach (var kv in kinds.Where(k => k.Value.Bytes > 0))
                sb.AppendLine($"{kv.Key,-12} {Format.Bytes(kv.Value.Bytes),10} in {kv.Value.Ms,8:N0} ms  ({kv.Value.Bytes / 1048576.0 / Math.Max(1, kv.Value.Ms) * 1000,6:N0} MB/s)");
            if (damage)
            {
                sb.AppendLine();
                sb.AppendLine("What is left of the damaged copies that were noticed - written anew so that it opens (and how much of the file that is, on average), kept as it is, or called gone:");
                sb.AppendLine($"{"kind",-12} " + string.Join("  ", Ways.Select(w => $"{w,-26}")) + "  written anew but does NOT pass");
                long bad = 0;
                foreach (var kv in kinds.Where(k => k.Value.Tried > 0))
                {
                    var t = kv.Value;
                    string Cell(int w) => $"{t.Anew[w],5:N0} ({(t.Anew[w] == 0 ? 0 : t.Share[w] / t.Anew[w]),3}%) {t.AsItIs[w],5:N0} {t.Gone[w],5:N0}";
                    sb.AppendLine($"{kv.Key,-12} " + string.Join("  ", Enumerable.Range(0, 4).Select(w => $"{Cell(w),-26}")) + $"  {t.Bad:N0}");
                    foreach (string example in t.BadExamples) sb.AppendLine("        " + example);
                    bad += t.Bad;
                }
                sb.AppendLine(bad == 0 ? "Everything written anew passes as a whole file of its kind." : $"{bad:N0} WRITTEN ANEW DO NOT PASS as a file of their kind.");
            }
            sb.AppendLine();
            sb.AppendLine("Files that are there but were not called complete, by what was said of them (with up to 6 of each):");
            int odd = 0;
            foreach (var kv in kinds)
                foreach (var said in kv.Value.Odd)
                {
                    sb.AppendLine($"  [{kv.Key}] {kv.Value.OddCount[said.Key]:N0} x {said.Key}");
                    foreach (string example in said.Value) sb.AppendLine("        " + example);
                    odd++;
                }
            if (odd == 0) sb.AppendLine("  none");
            sb.AppendLine($"Done in {sw.Elapsed.TotalSeconds:0.0} s.");
            return true;
        }
    }
}
