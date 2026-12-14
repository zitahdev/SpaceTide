using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Spacetide.Core;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-open: single-threaded cost of the individual system calls a folder scan is made of (open by full path,
    /// open relative to the parent, open by file id, listing, close) on a sample of real folders.  Read-only.
    /// </summary>
    static unsafe class OpenBench
    {
        static string Nt(string path) => @"\??\" + path;

        static IntPtr OpenPath(string path, uint extra = 0)
        {
            string nt = Nt(path);
            fixed (char* p = nt)
            {
                var us = new Native.UNICODE_STRING { Length = (ushort)(nt.Length * 2), MaximumLength = (ushort)(nt.Length * 2), Buffer = (IntPtr)p };
                var oa = new Native.OBJECT_ATTRIBUTES { Length = sizeof(Native.OBJECT_ATTRIBUTES), ObjectName = (IntPtr)(&us), Attributes = Native.OBJ_CASE_INSENSITIVE };
                return Native.NtOpenFile(out IntPtr h, Native.FILE_LIST_DIRECTORY | Native.SYNCHRONIZE, ref oa, out _, Native.FILE_SHARE_ALL,
                    Native.FILE_DIRECTORY_FILE | Native.FILE_SYNCHRONOUS_IO_NONALERT | Native.FILE_OPEN_FOR_BACKUP_INTENT | extra) == 0 ? h : IntPtr.Zero;
            }
        }

        static List<(string Name, uint Attr, long Id)> List(IntPtr h, IntPtr buffer)
        {
            var list = new List<(string, uint, long)>();
            byte restart = 1;
            while (true)
            {
                int st = Native.NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, (void*)buffer, 256 * 1024,
                    Native.FileIdFullDirectoryInformation, 0, IntPtr.Zero, restart);
                restart = 0;
                if (st != 0) break;
                byte* p = (byte*)buffer;
                while (true)
                {
                    uint next = *(uint*)p;
                    string name = new string((char*)(p + 80), 0, (int)(*(uint*)(p + 60) / 2));
                    if (name != "." && name != "..") list.Add((name, *(uint*)(p + 56), *(long*)(p + 72)));
                    if (next == 0) break;
                    p += next;
                }
            }
            return list;
        }

        /// <summary>--probe-id: for each sub folder of one folder, compare what opening it by name and by file id gives.</summary>
        public static void Probe(StringBuilder sb, string dir)
        {
            var buffer = Marshal.AllocHGlobal(256 * 1024);
            IntPtr h = OpenPath(dir);
            sb.AppendLine($"{dir}: handle {(h != IntPtr.Zero ? "ok" : "FAILED")}, own id {Native.FileIdOf(h):X}");
            foreach (var e in List(h, buffer))
            {
                if ((e.Attr & Native.FILE_ATTRIBUTE_DIRECTORY) == 0) continue;
                string line = $"  {e.Name,-28} attr {e.Attr:X5} listed id {e.Id:X16}";
                int st1;
                IntPtr byName;
                fixed (char* p = e.Name) st1 = Native.OpenDirectory(h, p, e.Name.Length, out byName);
                if (st1 == 0) { line += $" | by name: id {Native.FileIdOf(byName):X16}, {List(byName, buffer).Count} entries"; Native.NtClose(byName); }
                else line += $" | by name: status {st1:X8}";
                int st2 = Native.OpenDirectoryById(h, e.Id, out IntPtr byId);
                if (st2 == 0) { line += $" | by id: id {Native.FileIdOf(byId):X16}, {List(byId, buffer).Count} entries"; Native.NtClose(byId); }
                else line += $" | by id: status {st2:X8}";
                int st3 = Native.OpenDirectoryById(h, e.Id, out IntPtr byId2, Native.FILE_OPEN_REPARSE_POINT);
                if (st3 == 0) { line += $" | by id+reparse: id {Native.FileIdOf(byId2):X16}, {List(byId2, buffer).Count} entries"; Native.NtClose(byId2); }
                else line += $" | by id+reparse: status {st3:X8}";
                sb.AppendLine(line);
            }
            Native.NtClose(h);
            Marshal.FreeHGlobal(buffer);
        }

        public static bool Run(StringBuilder sb, FileTree t, int max)
        {
            if (max < 1) { sb.AppendLine("--sample must be at least 1."); return false; }
            // sample folders evenly over the tree
            var dirs = new List<int>();
            for (int i = 0; i < t.Count; i++)
                if (i != t.Root && t.IsDir(i) && t.IsAlive(i) && !t.Has(i, NodeFlags.Denied | NodeFlags.Junction | NodeFlags.Virtual | NodeFlags.Metadata)) dirs.Add(i);
            if (dirs.Count == 0) { sb.AppendLine("No eligible subfolders to measure."); return false; }
            int step = Math.Max(1, dirs.Count / max);
            var paths = new List<string>();
            var parents = new List<string>();
            var names = new List<string>();
            for (int i = 0; i < dirs.Count && paths.Count < max; i += step)
            {
                paths.Add(t.GetPath(dirs[i]));
                parents.Add(t.GetPath(t.Parent[dirs[i]]));
                names.Add(t.GetName(dirs[i]));
            }
            int n = paths.Count;
            sb.AppendLine($"Sample: {n:N0} of {dirs.Count:N0} folders under {t.RootPath}, single thread");
            IntPtr root = OpenPath(t.VolumeRoot.Length > 0 ? t.VolumeRoot : t.RootPath);
            var ids = new long[n];
            var buffer = Marshal.AllocHGlobal(256 * 1024);
            var sw = new Stopwatch();

            for (int round = 0; round < 3; round++)
            {
                // A: full path
                int okA = 0;
                sw.Restart();
                for (int i = 0; i < n; i++)
                {
                    IntPtr h = OpenPath(paths[i]);
                    if (h != IntPtr.Zero) { okA++; Native.NtClose(h); }
                }
                double a = sw.Elapsed.TotalMilliseconds * 1000 / n;

                // ids + B: relative to the (already open) parent
                double b = 0, c = 0, cReparse = 0, list = 0, close = 0, listFirst = 0;
                long calls = 0, entries = 0;
                int okB = 0, okC = 0;
                const int Batch = 1000;
                var ph = new IntPtr[Batch];
                for (int s = 0; s < n; s += Batch)
                {
                    int m = Math.Min(Batch, n - s);
                    for (int i = 0; i < m; i++) ph[i] = OpenPath(parents[s + i]);
                    sw.Restart();
                    for (int i = 0; i < m; i++)
                    {
                        if (ph[i] == IntPtr.Zero) continue;
                        string name = names[s + i];
                        fixed (char* p = name)
                            if (Native.OpenDirectory(ph[i], p, name.Length, out IntPtr h) == 0)
                            {
                                okB++;
                                if (round == 0) ids[s + i] = Native.FileIdOf(h);
                                Native.NtClose(h);
                            }
                    }
                    b += sw.Elapsed.TotalMilliseconds;
                    for (int i = 0; i < m; i++) if (ph[i] != IntPtr.Zero) Native.NtClose(ph[i]);
                }
                b = b * 1000 / n;

                // C: by file id
                sw.Restart();
                for (int i = 0; i < n; i++)
                    if (ids[i] != 0 && Native.OpenDirectoryById(root, ids[i], out IntPtr h) == 0) { okC++; Native.NtClose(h); }
                c = sw.Elapsed.TotalMilliseconds * 1000 / n;
                sw.Restart();
                for (int i = 0; i < n; i++)
                    if (ids[i] != 0 && Native.OpenDirectoryById(root, ids[i], out IntPtr h, Native.FILE_OPEN_REPARSE_POINT) == 0) Native.NtClose(h);
                cReparse = sw.Elapsed.TotalMilliseconds * 1000 / n;

                // D: listing and close on already open handles
                for (int s = 0; s < n; s += Batch)
                {
                    int m = Math.Min(Batch, n - s);
                    for (int i = 0; i < m; i++) ph[i] = OpenPath(paths[s + i]);
                    sw.Restart();
                    for (int i = 0; i < m; i++)
                    {
                        if (ph[i] == IntPtr.Zero) continue;
                        byte restart = 1;
                        while (true)
                        {
                            int st = Native.NtQueryDirectoryFile(ph[i], IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io,
                                (void*)buffer, 256 * 1024, Native.FileIdFullDirectoryInformation, 0, IntPtr.Zero, restart);
                            calls++;
                            if (restart == 1) listFirst += 0;
                            restart = 0;
                            if (st != 0) break;
                            byte* p = (byte*)buffer;
                            while (true) { entries++; uint next = *(uint*)p; if (next == 0) break; p += next; }
                        }
                    }
                    list += sw.Elapsed.TotalMilliseconds;
                    sw.Restart();
                    for (int i = 0; i < m; i++) if (ph[i] != IntPtr.Zero) Native.NtClose(ph[i]);
                    close += sw.Elapsed.TotalMilliseconds;
                }
                list = list * 1000 / n;
                close = close * 1000 / n;
                sb.AppendLine($"Round {round + 1}: open+close by full path {a:0.0} us ({okA:N0} ok) | relative to parent {b:0.0} us ({okB:N0}) | by file id {c:0.0} us ({okC:N0}) | " +
                              $"by id + open-reparse {cReparse:0.0} us | list {list:0.0} us ({calls / (double)n:0.00} calls, {entries / (double)n:0.0} entries per folder) | close alone {close:0.0} us");
            }
            Marshal.FreeHGlobal(buffer);
            if (root != IntPtr.Zero) Native.NtClose(root);
            return true;
        }
    }
}
