using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core;
using Spacetide.Core.Copy;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-copy: the Copy / Move page's engine timed on files made for the purpose, beside the ways Windows
    /// itself copies - its copy call one file at a time and sixteen at once, Explorer's copy (without its window)
    /// and robocopy.  Before each run the files to copy are put out of Windows' memory, so each reads them from the
    /// drive, and after each the copy is counted.
    /// </summary>
    [System.Security.SuppressUnmanagedCodeSecurity]
    static class CopyBench
    {
        internal sealed class Options
        {
            public int Files = 20000, Bytes = 50, Folders = 20, LargeMb, LargeCount = 1, Threads, LargeAtOnce = -1, Repeat = 1, DirectFrom;
            public bool Mix, Keep, Check, Warm, Times, Probe, Flushes;
            public string To, Only, Also;
            public int Settle = 3;
        }

        public static bool Run(StringBuilder sb, string root, Options o)
        {
            root = Path.GetFullPath(root);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidOperationException("The folder must be empty or not exist: " + root);
            string to = o.To == null ? Path.Combine(root, "to") : Path.GetFullPath(o.To);
            if (o.To != null && Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any())
                throw new InvalidOperationException("The folder must be empty or not exist: " + to);
            string source = Path.Combine(root, "from");
            var watch = Stopwatch.StartNew();
            long bytes = Make(source, o);
            long files = o.Files + (o.LargeMb > 0 ? o.LargeCount : 0);
            var drive = VolumeInfo.ForPath(root);
            var driveTo = VolumeInfo.ForPath(to);
            sb.AppendLine($"Copying {files:N0} files ({Format.Bytes(bytes)}) in {Math.Max(1, Math.Min(o.Folders, o.Files)):N0} folders, made in {watch.Elapsed.TotalSeconds:N1} s");
            sb.AppendLine($"  from {source}  ({drive.Model}, {drive.BusType}, {drive.FileSystem})");
            sb.AppendLine($"  to   {to}  ({driveTo.Model}, {driveTo.BusType}, {driveTo.FileSystem})");
            sb.AppendLine(o.Warm ? "  the files are in Windows' memory before each run" : "  the files are put out of Windows' memory before each run");
            sb.AppendLine();
            if (o.Probe)
            {
                Probe(sb, source, Path.Combine(to, "probe"), o);
                if (!o.Keep) { Remove(root); if (o.To != null) Remove(to); }
                return true;
            }

            var ways = new List<(string Key, string Name, Func<string, string> Copy)>
            {
                ("spacetide", "SpaceTide, each copy read back from the drive", target => Ours(source, target, o, verify: true, move: false, cached: false)),
                ("noverify", "SpaceTide, not read back", target => Ours(source, target, o, verify: false, move: false, cached: false)),
                ("cached", "SpaceTide through Windows' cache, read back", target => Ours(source, target, o, verify: true, move: false, cached: true)),
                ("windows", "Windows' copy call, one file at a time", target => Windows(source, target, 1)),
                ("windows16", "Windows' copy call, 16 files at once", target => Windows(source, target, 16)),
                ("explorer", "Explorer's copy, without its window", target => Explorer(source, target)),
                ("robocopy", "robocopy /E /MT:16", target => Robocopy(source, target, "/MT:16")),
                ("robocopy1", "robocopy /E", target => Robocopy(source, target, "")),
            };
            // other copy programs on this PC, each a line "name | program | arguments with {from} and {to}"
            if (o.Also != null)
                foreach (string line in File.ReadAllLines(o.Also))
                {
                    var parts = line.Split('|');
                    if (parts.Length < 3 || line.TrimStart().StartsWith("#")) continue;
                    string program = parts[1].Trim(), arguments = string.Join("|", parts.Skip(2)).Trim();
                    // "!name": a program that cannot start on a desktop that is not shown runs on this one, its
                    // window small and not taking the keyboard
                    string name = parts[0].Trim();
                    bool shown = name.StartsWith("!");
                    ways.Add(("also", name.TrimStart('!'), target => Other(program, arguments, source, target, files, bytes, shown)));
                }
            var only = o.Only?.Split(',').Select(k => k.Trim().ToLowerInvariant()).ToList();
            bool ok = true;
            sb.AppendLine("                                                        time     files/s      MB/s");
            foreach (var (key, name, copy) in ways)
            {
                if (only != null ? !only.Contains(key) : key == "cached" || key == "robocopy1") continue;
                for (int run = 0; run < Math.Max(1, o.Repeat); run++)
                {
                    string target = Path.Combine(to, key);
                    if (!o.Warm) Chill(source);
                    watch.Restart();
                    string note;
                    try { note = copy(target); }
                    catch (Exception ex) { note = "FAILED: " + ex.Message; ok = false; }
                    double seconds = watch.Elapsed.TotalSeconds;
                    var (count, size) = Count(target);
                    bool whole = count == files && size == bytes;
                    if (whole && o.Check && !SameTree(source, target)) { whole = false; note = "THE COPY DIFFERS. " + note; }
                    ok &= whole;
                    sb.AppendLine($"  {name,-48} {seconds,8:N2} s {files / seconds,10:N0} {bytes / 1048576.0 / seconds,9:N1}" +
                                  (whole ? "" : $"   NOT WHOLE: {count:N0} files, {Format.Bytes(size)}") + (note != null ? "   " + note : ""));
                    if (!o.Keep) Remove(target);
                    // what Windows still holds of the run before is written out before the next one is timed
                    Thread.Sleep(o.Settle * 1000);
                }
            }

            // moving: within the drive nothing is copied; to another drive it is a copy that is read back
            if (only == null || only.Contains("move"))
            {
                sb.AppendLine();
                string again = Path.Combine(root, "again");
                watch.Restart();
                string note = Ours(source, again, o, verify: true, move: true, cached: false);
                double seconds = watch.Elapsed.TotalSeconds;
                var (count, size) = Count(Path.Combine(again, "from"));
                bool whole = count == files && size == bytes && !Directory.Exists(source);
                ok &= whole;
                sb.AppendLine($"  {"SpaceTide, moved within the drive",-48} {seconds,8:N2} s" + (whole ? "" : "   NOT WHOLE") + "   " + note);
                if (!string.Equals(VolumeInfo.GetVolumeRoot(root), VolumeInfo.GetVolumeRoot(to), StringComparison.OrdinalIgnoreCase))
                {
                    string moved = Path.Combine(to, "moved");
                    Chill(Path.Combine(again, "from"));
                    watch.Restart();
                    note = Ours(Path.Combine(again, "from"), moved, o, verify: true, move: true, cached: false);
                    seconds = watch.Elapsed.TotalSeconds;
                    (count, size) = Count(Path.Combine(moved, "from"));
                    whole = count == files && size == bytes && !Directory.Exists(Path.Combine(again, "from"));
                    ok &= whole;
                    sb.AppendLine($"  {"SpaceTide, moved to the other drive",-48} {seconds,8:N2} s {files / seconds,10:N0} {bytes / 1048576.0 / seconds,9:N1}" +
                                  (whole ? "" : "   NOT WHOLE") + "   " + note);
                    if (!o.Keep) Remove(moved);
                }
            }
            if (!o.Keep)
            {
                Remove(root);
                if (o.To != null) Remove(to);
            }
            sb.AppendLine();
            sb.AppendLine(ok ? "Every copy holds every file." : "A COPY IS NOT WHOLE.");
            return ok;
        }

        // ------------------------------------------------------------------ the files

        static long Make(string source, Options o)
        {
            int folders = Math.Max(1, Math.Min(o.Folders, Math.Max(1, o.Files)));
            long total = 0;
            Parallel.For(0, folders, new ParallelOptions { MaxDegreeOfParallelism = 16 }, f =>
            {
                string dir = Path.Combine(source, "folder " + f.ToString("D4"));
                Directory.CreateDirectory(dir);
                var data = new byte[o.Mix ? 8 << 20 : Math.Max(o.Bytes, 1)];
                ulong x = 0x9E3779B97F4A7C15UL * (ulong)(f + 1);
                long sum = 0;
                for (int i = f; i < o.Files; i += folders)
                {
                    int size = o.Mix ? MixSize(ref x) : o.Bytes;
                    for (int k = 0; k < size; k += 8)
                    {
                        x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                        for (int b = 0; b < 8 && k + b < size; b++) data[k + b] = (byte)(x >> (b * 8));
                    }
                    using (var file = new FileStream(Path.Combine(dir, "file " + i.ToString("D7") + ".dat"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
                        file.Write(data, 0, size);
                    sum += size;
                }
                Interlocked.Add(ref total, sum);
            });
            if (o.LargeMb > 0)
            {
                Directory.CreateDirectory(source);
                var data = new byte[4 << 20];
                ulong x = 0x2545F4914F6CDD1DUL;
                for (int n = 0; n < o.LargeCount; n++)
                    using (var file = new FileStream(Path.Combine(source, "large " + n + ".bin"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                        for (int mb = 0; mb < o.LargeMb; mb += 4)
                        {
                            for (int k = 0; k < data.Length; k += 8)
                            {
                                x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                                for (int b = 0; b < 8; b++) data[k + b] = (byte)(x >> (b * 8));
                            }
                            int take = (int)Math.Min(data.Length, (long)(o.LargeMb - mb) << 20);
                            file.Write(data, 0, take);
                            total += take;
                        }
            }
            return total;
        }

        /// <summary>Sizes as a folder of documents, pictures and a few videos has them: half under 4 KB, most of the
        /// rest under 1 MB, one in twenty up to 8 MB.</summary>
        static int MixSize(ref ulong x)
        {
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;
            uint pick = (uint)(x >> 32) % 100, r = (uint)x;
            if (pick < 50) return (int)(r % 4096);
            if (pick < 80) return 4096 + (int)(r % (60 * 1024));
            if (pick < 95) return 65536 + (int)(r % (960 * 1024));
            return (1 << 20) + (int)(r % (7 << 20));
        }

        static (long Files, long Bytes) Count(string folder)
        {
            if (!Directory.Exists(folder)) return (0, 0);
            long files = 0, bytes = 0;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                files++;
                bytes += file.Length;
            }
            return (files, bytes);
        }

        static bool SameTree(string a, string b)
        {
            bool same = true;
            Parallel.ForEach(Directory.EnumerateFiles(a, "*", SearchOption.AllDirectories), new ParallelOptions { MaxDegreeOfParallelism = 8 }, file =>
            {
                string other = b + file.Substring(a.Length);
                // (Explorer and robocopy copy the folder into the one named)
                if (!File.Exists(other)) other = Path.Combine(b, Path.GetFileName(a)) + file.Substring(a.Length);
                if (!File.Exists(other) || !Core.Organize.OrganizeRun.SameContents(file, other, CancellationToken.None)) same = false;
            });
            return same;
        }

        static void Remove(string folder)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                Parallel.ForEach(Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length),
                    new ParallelOptions { MaxDegreeOfParallelism = 16 }, dir =>
                    {
                        foreach (string file in Directory.GetFiles(dir)) { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); }
                    });
                Directory.Delete(folder, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        /// <summary>Puts a folder's files out of Windows' memory, so the next one to read them reads the drive: Windows
        /// drops what it holds of a file when the file is opened past its cache.</summary>
        static void Chill(string folder)
        {
            const uint GenericRead = 0x80000000, OpenExisting = 3, NoBuffering = 0x20000000;
            Parallel.ForEach(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories), new ParallelOptions { MaxDegreeOfParallelism = 16 }, file =>
            {
                using var h = CreateFileW(@"\\?\" + file, GenericRead, 7, IntPtr.Zero, OpenExisting, NoBuffering, IntPtr.Zero);
            });
        }

        // ------------------------------------------------------------------ what a file costs

        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern unsafe int memcmp(byte* a, byte* b, UIntPtr count);

        /// <summary>The steps a copy of a small file is made of, each timed alone on every file: what Windows, the
        /// drive's file system and whatever watches files on this PC (an antivirus) charge for each.</summary>
        static unsafe void Probe(StringBuilder sb, string source, string target, Options o)
        {
            int threads = o.Threads > 0 ? o.Threads : 16;
            string[] folders = Directory.GetDirectories(source);
            var names = folders.Select(f => Directory.GetFiles(f).Select(Path.GetFileName).ToArray()).ToArray();
            long files = names.Sum(n => (long)n.Length);
            sb.AppendLine($"What each step costs, {threads} folders at once:                 time     files/s   microseconds a file on its thread");
            const uint read = CopyNative.FILE_READ_DATA | CopyNative.FILE_READ_ATTRIBUTES | CopyNative.SYNCHRONIZE;
            const uint write = CopyNative.FILE_WRITE_DATA | CopyNative.FILE_READ_DATA | CopyNative.FILE_WRITE_ATTRIBUTES | CopyNative.FILE_READ_ATTRIBUTES | CopyNative.DELETE | CopyNative.SYNCHRONIZE;
            const uint plain = CopyNative.FILE_SYNCHRONOUS_IO_NONALERT | CopyNative.FILE_NON_DIRECTORY_FILE;

            void Step(string what, bool toTarget, string sub, Action<IntPtr, string, IntPtr> each)
            {
                long ticks = 0;
                var watch = Stopwatch.StartNew();
                Parallel.For(0, folders.Length, new ParallelOptions { MaxDegreeOfParallelism = threads }, f =>
                {
                    string there = Path.Combine(target, sub ?? "x", Path.GetFileName(folders[f]));
                    if (toTarget) Directory.CreateDirectory(there);
                    if (CopyNative.OpenFolder(toTarget ? there : folders[f], out IntPtr folder) != 0) return;
                    IntPtr buffer = Marshal.AllocHGlobal(8192 + 4096);
                    IntPtr aligned = (IntPtr)(((long)buffer + 4095) & ~4095L);
                    long start = Stopwatch.GetTimestamp();
                    foreach (string name in names[f]) each(folder, name, aligned);
                    Interlocked.Add(ref ticks, Stopwatch.GetTimestamp() - start);
                    Marshal.FreeHGlobal(buffer);
                    Core.Native.NtClose(folder);
                });
                double seconds = watch.Elapsed.TotalSeconds;
                sb.AppendLine($"  {what,-58} {seconds,6:N2} s {files / seconds,10:N0} {ticks * 1e6 / Stopwatch.Frequency / files,8:N0}");
            }

            void OpenClose(IntPtr folder, string name, IntPtr buffer)
            {
                if (CopyNative.Create(folder, name, read, 1, CopyNative.FILE_OPEN, plain, 0, 0, out IntPtr h) == 0) Core.Native.NtClose(h);
            }
            void OpenReadClose(IntPtr folder, string name, IntPtr buffer)
            {
                if (CopyNative.Create(folder, name, read, 1, CopyNative.FILE_OPEN, plain, 0, 0, out IntPtr h) != 0) return;
                long at = 0;
                CopyNative.NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, (byte*)buffer, 8192, &at, IntPtr.Zero);
                Core.Native.NtClose(h);
            }
            int firstAnswer = 1;
            Action<IntPtr, string, IntPtr> Make(int bytes, bool direct, bool dates, bool readBack, int flush) => (folder, name, buffer) =>
            {
                if (CopyNative.Create(folder, name, write, 1, CopyNative.FILE_CREATE, plain | (direct ? CopyNative.FILE_NO_INTERMEDIATE_BUFFERING : 0),
                        0x20, direct ? bytes : 0, out IntPtr h) != 0) return;
                long at = 0;
                if (bytes > 0) CopyNative.NtWriteFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, (byte*)buffer, (uint)bytes, &at, IntPtr.Zero);
                at = 0;
                if (readBack) CopyNative.NtReadFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, (byte*)buffer + 4096, (uint)bytes, &at, IntPtr.Zero);
                if (flush >= 0)
                {
                    int answer = flush == 0 ? CopyNative.NtFlushBuffersFile(h, out _) : CopyRun.NtFlushBuffersFileEx(h, (uint)flush, null, 0, out _);
                    if (answer != 0) Interlocked.CompareExchange(ref firstAnswer, answer, 1);
                }
                if (dates) CopyNative.SetBasic(h, 131000000000000000, 131000000000000000, 0);
                Core.Native.NtClose(h);
            };
            void Delete(IntPtr folder, string name, IntPtr buffer)
            {
                if (CopyNative.Create(folder, name, CopyNative.DELETE | CopyNative.SYNCHRONIZE, 7, CopyNative.FILE_OPEN, plain, 0, 0, out IntPtr h) != 0) return;
                CopyNative.Unlink(h, 0);
                Core.Native.NtClose(h);
            }

            // what checking costs the processor: one thread, pieces of 4 MB as a large file is copied in
            {
                const int piece = 4 << 20, rounds = 256;
                byte* a = (byte*)Core.Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)piece, 0x3000, 4), b = (byte*)Core.Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)piece, 0x3000, 4);
                for (int k = 0; k < piece; k++) a[k] = b[k] = (byte)(k * 31 + (k >> 8));
                double gb = (double)piece * rounds / (1 << 30);
                var watch = Stopwatch.StartNew();
                ulong sum = 0;
                for (int r = 0; r < rounds; r++) sum ^= Core.Duplicates.XxHash64.Hash(a, piece);
                double hash = watch.Elapsed.TotalSeconds;
                watch.Restart();
                bool same = true;
                for (int r = 0; r < rounds; r++) same &= CopyNative.Same(a, b, piece);
                double compare = watch.Elapsed.TotalSeconds;
                watch.Restart();
                for (int r = 0; r < rounds; r++) same &= memcmp(a, b, (UIntPtr)piece) == 0;
                double c = watch.Elapsed.TotalSeconds;
                watch.Restart();
                for (int r = 0; r < rounds; r++) Buffer.MemoryCopy(a, b, piece, piece);
                double copy = watch.Elapsed.TotalSeconds;
                sb.AppendLine($"One thread, pieces of 4 MB: checksum {gb / hash:N1} GB/s, compare (Windows) {gb / compare:N1} GB/s, compare (C runtime) {gb / c:N1} GB/s, copy in memory {gb / copy:N1} GB/s  ({same}, {sum & 0xFF})");
                Core.Native.VirtualFree((IntPtr)a, UIntPtr.Zero, 0x8000);
                Core.Native.VirtualFree((IntPtr)b, UIntPtr.Zero, 0x8000);
                sb.AppendLine();
            }
            Chill(source);
            Step("open a file and close it (not in Windows' memory)", false, null, OpenClose);
            Step("open a file and close it (again)", false, null, OpenClose);
            Chill(source);
            Step("open, read, close (not in Windows' memory)", false, null, OpenReadClose);
            Step("open, read, close (again)", false, null, OpenReadClose);
            Step("make an empty file and close it", true, "a", Make(0, false, false, false, -1));
            Step("make, write 50 bytes through the cache, close", true, "b", Make(50, false, false, false, -1));
            Step("make, write 50 bytes, set its dates, close", true, "c", Make(50, false, true, false, -1));
            Step("make, write 4 KB through the cache, close", true, "d", Make(4096, false, false, false, -1));
            Step("make, write 4 KB past the cache, close", true, "e", Make(4096, true, false, false, -1));
            Step("make, write 4 KB past the cache, read it back, close", true, "f", Make(4096, true, false, true, -1));
            if (o.Flushes)
            {
                Step("make, write 50 bytes, flush (data only), close", true, "g", Make(50, false, false, false, 1));
                sb.AppendLine("      answered 0x" + firstAnswer.ToString("X8")); firstAnswer = 1;
                Step("make, write 50 bytes, flush (no wait for the drive), close", true, "h", Make(50, false, false, false, 2));
                sb.AppendLine("      answered 0x" + firstAnswer.ToString("X8")); firstAnswer = 1;
                Step("make, write 50 bytes, flush, close", true, "i", Make(50, false, false, false, 0));
                sb.AppendLine("      answered 0x" + firstAnswer.ToString("X8")); firstAnswer = 1;
                Step("make, write 4 KB through the cache, flush (data only), close", true, "j", Make(4096, false, false, false, 1));
                sb.AppendLine("      answered 0x" + firstAnswer.ToString("X8")); firstAnswer = 1;
            }
            Step("remove a file", true, "a", Delete);
            sb.AppendLine();
        }

        // ------------------------------------------------------------------ the ways to copy

        static string Ours(string source, string target, Options o, bool verify, bool move, bool cached)
        {
            var watch = Stopwatch.StartNew();
            var plan = CopyPlan.Make(new[] { source }, target, CopyClash.Skip, Math.Min(Environment.ProcessorCount, 16), CancellationToken.None, null, move);
            double listed = watch.Elapsed.TotalSeconds;
            var result = CopyRun.Run(plan, new CopyOptions { Verify = verify, Move = move, Threads = o.Threads, LargeAtOnce = o.LargeAtOnce, Cached = cached, DirectFrom = o.DirectFrom }, CancellationToken.None);
            string note = $"listed in {listed:N2} s, copied in {result.Copying.TotalSeconds:N2} s, finished in {result.Finishing.TotalSeconds:N2} s; " +
                          $"{result.Workers} at once" + (result.LargeAtOnce > 0 ? $" and {result.LargeAtOnce} large" : "") + $"; {result.How}";
            if (result.Verified) note += $"; {Format.Bytes(result.Checked)} read back";
            if (o.Times && result.Spent != null) note += "; " + result.Spent;
            if (move) note += $"; {result.FoldersMoved:N0} folders and {result.Moved:N0} files moved in place, {result.Removed:N0} originals removed";
            if (result.Failed > 0 || result.ErrorCount > 0)
                throw new IOException($"{result.Failed:N0} failed: " + string.Join(" | ", result.Errors.Take(3)).Replace("\n", ": "));
            return note;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CopyFileExW(string existing, string newName, IntPtr progress, IntPtr data, IntPtr cancel, uint flags);

        static string Windows(string source, string target, int atOnce)
        {
            foreach (string dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(target + dir.Substring(source.Length));
            Directory.CreateDirectory(target);
            int failed = 0;
            Parallel.ForEach(Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories), new ParallelOptions { MaxDegreeOfParallelism = atOnce }, file =>
            {
                if (!CopyFileExW(@"\\?\" + file, @"\\?\" + target + file.Substring(source.Length), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1))
                    Interlocked.Increment(ref failed);
            });
            return failed > 0 ? failed.ToString("N0") + " failed" : null;
        }

        static string Robocopy(string source, string target, string more)
        {
            var start = new ProcessStartInfo("robocopy.exe", $"\"{source}\" \"{target}\" /E {more} /NFL /NDL /NJH /NJS /NP /R:0 /W:0")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            };
            using var process = Process.Start(start);
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode >= 8 ? "robocopy answered " + process.ExitCode : null;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int Size;
            public string Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
            public short Show, Reserved2;
            public IntPtr Reserved3, Input, Output, Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);

        [DllImport("user32.dll")]
        static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processSecurity, IntPtr threadSecurity, bool inherit,
            uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION information);

        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        /// <summary>
        /// Another copy program, started with its own command line on a desktop of its own that is never shown: its
        /// window takes nothing from whoever is at the PC.  Timed until the copy holds every file, in case the
        /// program hands the work to another of its processes and ends.
        /// </summary>
        static string Other(string program, string arguments, string source, string target, long files, long bytes, bool shown)
        {
            if (!File.Exists(program)) return "FAILED: not found: " + program;
            Directory.CreateDirectory(target);
            var line = new StringBuilder("\"" + program + "\" " + arguments.Replace("{from}", source).Replace("{to}", target));
            IntPtr desktop = shown ? IntPtr.Zero : CreateDesktopW("SpaceTideCopyBench", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
            if (desktop == IntPtr.Zero && !shown) return "FAILED: no desktop for it";
            try
            {
                const int UseShowWindow = 1;
                const short MinimizedNotActive = 7;
                var startup = shown ? new STARTUPINFO { Flags = UseShowWindow, Show = MinimizedNotActive } : new STARTUPINFO { Desktop = "SpaceTideCopyBench" };
                startup.Size = Marshal.SizeOf(startup);
                if (!CreateProcessW(null, line, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref startup, out var started))
                    return "FAILED: " + new System.ComponentModel.Win32Exception().Message;
                bool ended = WaitForSingleObject(started.Process, 30 * 60 * 1000) == 0;
                CloseHandle(started.Thread);
                CloseHandle(started.Process);
                if (!ended) return "FAILED: still running after 30 minutes";
                var last = Count(target);
                for (int quiet = 0; (last.Files != files || last.Bytes != bytes) && quiet < 20;)
                {
                    Thread.Sleep(100);
                    var now = Count(target);
                    quiet = now == last ? quiet + 1 : 0;
                    last = now;
                }
                return null;
            }
            finally { if (desktop != IntPtr.Zero) CloseDesktop(desktop); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr Window;
            public uint Function;
            [MarshalAs(UnmanagedType.LPWStr)] public string From;
            [MarshalAs(UnmanagedType.LPWStr)] public string To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
            public IntPtr NameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string Title;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperationW(ref SHFILEOPSTRUCT operation);

        /// <summary>The copy Explorer makes, asked for without its window and its questions.</summary>
        static string Explorer(string source, string target)
        {
            const uint Copy = 2;
            const ushort Silent = 0x4, NoConfirmation = 0x10, NoConfirmFolder = 0x200, NoErrorWindow = 0x400;
            int answer = -1;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var thread = new Thread(() =>
            {
                var operation = new SHFILEOPSTRUCT
                {
                    Function = Copy, From = source + "\0\0", To = target + "\0\0",
                    Flags = Silent | NoConfirmation | NoConfirmFolder | NoErrorWindow,
                };
                answer = SHFileOperationW(ref operation);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return answer != 0 ? "Explorer answered " + answer : null;
        }
    }
}
