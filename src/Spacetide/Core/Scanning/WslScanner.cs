using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Reads a Linux distro of the Windows Subsystem for Linux by asking the distro itself.  One small command in it -
    /// find, with stat for every entry - writes the list of all files of the one file system the folder is on, and
    /// that list is read here.
    /// <para>
    /// Why not through \\wsl.localhost, folder by folder, like any other place?  Because that view has everything
    /// mounted into the distro in it as well: every Windows drive (under /mnt), the drivers of this PC, /proc, /sys.
    /// A scan through it counts the Windows drives a second time and does not end for minutes.  Linux knows which
    /// folders are its own disk (find -xdev stays on one file system), has the real space every file takes, and
    /// lists some thousand files a millisecond.
    /// </para>
    /// The command only reads.  It runs as root, as a Fast scan runs as administrator, so that no folder is left out;
    /// a distro that does not allow that is listed as its own user.
    /// </summary>
    public static class WslScanner
    {
        public const string Method = "WSL: listed inside Linux";

        /// <summary>What <see cref="Format.ScanName"/> calls such a scan.</summary>
        public const string Name = "Linux scan";

        public static FileTree Scan(string path, ScanProgress progress, CancellationToken ct, SizeMetric metric, int recentDays)
        {
            if (!Wsl.TryParse(path, out string distro, out string linuxPath))
                throw new ScanException("Not a folder inside a Linux distro: " + path);
            var sw = Stopwatch.StartNew();
            progress.Method = Method;
            progress.Phase = "Asking " + distro + " for its list of files (this starts it if it is not running)";
            string rootPath = path.TrimEnd('\\');

            Listing list = null;
            string asUser = null;
            try
            {
                foreach (bool root in new[] { true, false })
                {
                    ct.ThrowIfCancellationRequested();
                    list?.Builder?.Dispose();
                    list = Run(distro, linuxPath, rootPath, root, progress, ct);
                    if (list.Ended || list.Entries > 0) break;
                    // nothing at all came back: a distro that has no root to run as, perhaps - then as its own user
                    if (root) asUser = "It could not be listed as root (" + FirstLine(list.Errors) + "), so it was listed as the distro's own user: folders that user may not open are missing.";
                }
                ct.ThrowIfCancellationRequested();
                if (!list.Ended && list.Entries == 0)
                    throw new ScanException(distro + " did not give a list of its files" + (list.Errors.Length > 0 ? ": " + FirstLine(list.Errors) : ".") +
                                            " (Is the distro installed, and does it have the commands find and stat?)");
                if (!list.Ended)
                    throw new ScanException("The list from " + distro + " stopped part of the way (" + list.Entries.ToString("N0") + " entries" +
                                            (list.Errors.Length > 0 ? "; " + FirstLine(list.Errors) : "") + "). Scan it again.");
                if (list.Entries == 0)   // the list is whole and empty: not even the folder itself is in it
                    throw new ScanException("There is no folder " + linuxPath + " in " + distro + (list.Errors.Length > 0 ? " (" + FirstLine(list.Errors) + ")." : "."));

                progress.Phase = "Building tree";
                long listMs = sw.ElapsedMilliseconds;
                var tree = Build(list, rootPath, metric, recentDays, out int links);
                sw.Stop();
                tree.Elapsed = sw.Elapsed;
                tree.VolumeRoot = Wsl.BridgeRoot + distro + "\\";
                // the distro runs now, so Windows can ask it how large the disk of this folder is and how much of it is free
                try
                {
                    if (Native.GetDiskFreeSpaceExW(rootPath + "\\", out _, out ulong total, out ulong free))
                    {
                        tree.VolumeTotalBytes = (long)total;
                        tree.VolumeFreeBytes = (long)free;
                    }
                }
                catch { }
                if (linuxPath == "/")
                {
                    lock (Others) Others[distro] = list.OtherDisks.ToArray();
                    foreach (string disk in list.OtherDisks)
                        tree.Notes.Add("Another disk is mounted in " + distro + " at " + disk + ". It is not part of this scan: scan " + Wsl.BridgeRoot + distro + disk.Replace('/', '\\') + " to look inside it.");
                }
                tree.Notes.Add($"Listed inside {distro} by its own find, {(asUser == null ? "as root" : "as its own user")}: {list.Entries:N0} entries in {listMs:N0} ms; hard links and tree {sw.ElapsedMilliseconds - listMs:N0} ms");
                if (asUser != null) tree.Notes.Add(asUser);
                if (list.Skipped > 0) tree.Notes.Add($"{list.Skipped:N0} lines of the list could not be read (a name with a line break in it, most likely) and were left out.");
                if (list.Errors.Length > 0) tree.Notes.Add("First error: " + FirstLine(list.Errors));
                if (links > 0) tree.Notes.Add($"{links:N0} hard-linked files counted once.");
                progress.Phase = "Done";
                return tree;
            }
            finally { list?.Builder?.Dispose(); }
        }

        /// <summary>The tree of a list that has been read: a file with several names counted once, folders added up.
        /// (The tests make it from lists they write themselves.)</summary>
        internal static FileTree Build(Listing list, string rootPath, SizeMetric metric, int recentDays, out int links)
        {
            links = DirectoryScanner.DedupeHardLinks(list.Builder, list.Root, rootPath, out long dupBytes);
            var tree = FileTree.Build(list.Builder, list.Root, rootPath, metric, recentDays);
            tree.HardLinkDuplicateBytes = dupBytes;
            tree.ScanMethod = Method;
            tree.ScanThreads = 1;
            tree.FileSystem = list.FileSystem;
            return tree;
        }

        static readonly Dictionary<string, string[]> Others = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The other disks the last scan of a whole distro found mounted in it, as Linux paths ("/mnt/data"); empty
        /// before such a scan.  Docker Desktop keeps its images and containers on one, and "wsl --mount" adds more:
        /// each is a file system of its own, so a scan of the distro stops at its door, and the window offers a look
        /// inside each.  (Known only from a scan: which disks are mounted is not written down anywhere on the
        /// Windows side.)
        /// </summary>
        public static string[] OtherDisks(string distro)
        {
            lock (Others) return Others.TryGetValue(distro ?? "", out var found) ? found : new string[0];
        }

        static string FirstLine(string text)
        {
            string t = (text ?? "").Trim();
            int cut = t.IndexOfAny(new[] { '\r', '\n' });
            if (cut >= 0) t = t.Substring(0, cut);
            return t.Length > 200 ? t.Substring(0, 200) + "..." : t.Length == 0 ? "no message" : t;
        }

        internal static FileTree BrowseOne(string path, CancellationToken token)
        {
            if (!Wsl.TryParse(path, out string distro, out string linuxPath)) throw new ScanException("Unknown Linux folder.");
            var progress = new ScanProgress();
            Listing list = null;
            try
            {
                list = Run(distro, linuxPath, path, true, progress, token, shallow: true);
                token.ThrowIfCancellationRequested();
                if (!list.Ended && list.Entries == 0)
                {
                    list.Builder.Dispose();
                    list = Run(distro, linuxPath, path, false, progress, token, shallow: true);
                }
                token.ThrowIfCancellationRequested();
                if (!list.Ended || list.Entries == 0) list.Builder.Flags[list.Root] |= NodeFlags.Denied;
                return FileTree.Build(list.Builder, list.Root, path, SizeMetric.OnDisk, 30);
            }
            finally { list?.Builder?.Dispose(); }
        }

        /// <summary>
        /// What is given to the distro's shell: the mounts (which folder is which file system), then one line for every
        /// file and folder under <paramref name="linuxPath"/> on its own file system, then "end".  Where find can
        /// write the line itself (GNU's -printf: Ubuntu, Debian, Fedora...) it does - 1.7 times as fast as the other
        /// way, measured on 180,000 files; where it cannot (BusyBox: Alpine, Docker Desktop's distro), stat writes it,
        /// which every system has.  The two kinds of line differ in their first field and in the time's fraction.
        /// </summary>
        internal static string Script(string linuxPath, bool shallow = false)
        {
            string folder = "'" + linuxPath.Replace("'", "'\\''") + "'";
            if (shallow) folder += " -maxdepth 1";
            return "LC_ALL=C\nexport LC_ALL\n" +
                   "while read dev mp type rest; do echo \"m $dev $type $mp\"; done < /proc/mounts\n" +
                   "if find / -maxdepth 0 -printf '' 2>/dev/null; then\n" +
                   "find " + folder + " -xdev -printf 't%y %s %b %T@ %i %n %p\\n'\n" +
                   "else\n" +
                   "find " + folder + " -xdev -exec stat -c '%f %s %b %Y %i %h %n' {} +\n" +
                   "fi\n" +
                   "echo \"end $?\"\n";
        }

        static Listing Run(string distro, string linuxPath, string rootPath, bool asRoot, ScanProgress progress, CancellationToken ct, bool shallow = false)
        {
            // System32 is another folder for a 32-bit program on 64-bit Windows; wsl.exe is only in the real one
            string system = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative") : Environment.SystemDirectory;
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(system, "wsl.exe"),
                Arguments = "-d " + distro + (asRoot ? " -u root" : "") + " --exec sh",   // the name is letters, digits, . - _ only (Wsl.IsName)
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true,
            };
            psi.EnvironmentVariables["WSL_UTF8"] = "1";   // wsl.exe's own messages as UTF-8 too (its older versions write UTF-16 regardless)
            var list = new Listing(rootPath, linuxPath, progress, shallow);
            var errors = new StringBuilder();
            Process proc;
            try { proc = Process.Start(psi); }
            catch (Exception ex) { throw new ScanException("WSL could not be started (" + ex.Message + "). Is the Windows Subsystem for Linux installed?", ex); }
            using (proc)
            using (ct.Register(() => { try { if (!proc.HasExited) proc.Kill(); } catch { } }))
            {
                proc.ErrorDataReceived += (s, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;
                    Interlocked.Increment(ref progress.Errors);
                    lock (errors) if (errors.Length < 2000) errors.AppendLine(e.Data.Replace("\0", ""));   // wsl.exe's own messages come as UTF-16
                };
                proc.BeginErrorReadLine();
                byte[] script = new UTF8Encoding(false).GetBytes(Script(linuxPath, shallow));
                try
                {
                    proc.StandardInput.BaseStream.Write(script, 0, script.Length);
                    proc.StandardInput.Close();
                }
                catch (IOException) { }   // it ended before it read its orders: what it said is in the errors
                if (progress.Live?.TrackFolders == true)
                    progress.Records = new LiveRecords(list.Builder, list.Root, rootPath);
                try { list.Read(proc.StandardOutput.BaseStream, ct); }
                catch (IOException) { }   // the pipe went away (stopped): told apart below by "end" missing
                finally { progress.Records?.Close(); progress.Records = null; }
                proc.WaitForExit();
            }
            lock (errors) list.Errors = errors.ToString();
            // wsl.exe says what is wrong with the distro itself ("there is no distribution with that name") where the list should be
            if (list.Entries == 0 && list.Errors.Length == 0) list.Errors = list.FirstSkipped;
            return list;
        }

        /// <summary>The list as it is read: every line becomes an entry of the tree at once, nothing is kept as text.</summary>
        internal sealed class Listing
        {
            public readonly TreeBuilder Builder;
            public readonly int Root;
            public bool Ended;
            public int Entries, Skipped;
            public string Errors = "";
            /// <summary>The first line that was not one of the list's, as text.</summary>
            public string FirstSkipped = "";
            /// <summary>The file system the scanned folder is on, as Linux names it ("ext4").</summary>
            public string FileSystem = "";

            readonly ScanProgress _p;
            readonly string _rootPath;
            readonly byte[] _linuxRoot;      // the scanned folder as the list writes it, without a slash at its end ("" for /)
            readonly string _linuxRootText;
            readonly List<(string Device, string Type, string At)> _mounts = new List<(string Device, string Type, string At)>();
            /// <summary>A scan of the whole distro: other disks mounted in it (Docker keeps its images on one, and
            /// "wsl --mount" adds more) - the folder each is at.  They are not part of this scan.</summary>
            public readonly List<string> OtherDisks = new List<string>();
            // what is mounted under the scanned folder from another file system (a Windows drive, /proc, the file
            // /init): the list names each without going in, and none of them takes room on this disk
            readonly List<byte[]> _mountPoints = new List<byte[]>();

            // the folders the list is inside of at the moment, the scanned one first: each with how long its path is
            // (the list goes folder by folder, so the folder of a line is the last one named or one of those above it)
            readonly List<(int Id, int PathLen)> _open = new List<(int Id, int PathLen)>();
            byte[] _openPath = new byte[8192];
            byte[] _skip = new byte[1024];
            int _skipLen = -1;               // a mounted folder whose contents are being passed over (-1: none)
            char[] _name = new char[1024];
            long _files, _dirs, _bytes;

            public Listing(string rootPath, string linuxPath, ScanProgress progress, bool shallow = false)
            {
                Builder = new TreeBuilder(shallow ? 128 : 1 << 16, shallow ? 4096 : 1 << 21, trackFileIds: true);
                _rootPath = rootPath;
                _p = progress;
                _linuxRootText = linuxPath.Length > 1 ? linuxPath.TrimEnd('/') : "";
                _linuxRoot = Encoding.UTF8.GetBytes(_linuxRootText);
                Root = Builder.AddNode(-1, rootPath, NodeFlags.Directory);
                _open.Add((Root, 0));
            }

            public void Read(Stream s, CancellationToken ct)
            {
                byte[] buf = new byte[256 * 1024];
                int have = 0;
                while (true)
                {
                    // not reading the list holds the distro's own listing too, once the pipe between them is full
                    _p.WaitWhilePaused(ct);
                    if (have == buf.Length) Array.Resize(ref buf, buf.Length * 2);   // one line longer than the buffer
                    int n = s.Read(buf, have, buf.Length - have);
                    if (n <= 0) break;
                    ct.ThrowIfCancellationRequested();
                    have += n;
                    int start = 0;
                    while (true)
                    {
                        int nl = Array.IndexOf(buf, (byte)'\n', start, have - start);
                        if (nl < 0) break;
                        Line(buf, start, nl);
                        start = nl + 1;
                    }
                    if (start > 0)
                    {
                        Buffer.BlockCopy(buf, start, buf, 0, have - start);
                        have -= start;
                    }
                    Report();
                }
                if (have > 0) Line(buf, 0, have);
                Report();
            }

            int _published;
            void Report()
            {
                if (_p.Records != null)
                {
                    int count = Builder.Count;
                    _p.Records.Publish(_published, count - _published);
                    _published = count;
                }
                Interlocked.Add(ref _p.Files, Interlocked.Exchange(ref _files, 0));
                Interlocked.Add(ref _p.Dirs, Interlocked.Exchange(ref _dirs, 0));
                Interlocked.Add(ref _p.Bytes, Interlocked.Exchange(ref _bytes, 0));
            }

            /// <summary>One line of the list, buf[from..to).</summary>
            void Line(byte[] buf, int from, int to)
            {
                if (to > from && buf[to - 1] == '\r') to--;
                if (to - from < 2) return;
                if (Entries == 0 && buf[from] == 'm' && buf[from + 1] == ' ')
                {
                    // "m /dev/sdd ext4 /": a mount - the device, the file system, the folder
                    string[] m = Encoding.UTF8.GetString(buf, from + 2, to - from - 2).Split(new[] { ' ' }, 3);
                    if (m.Length == 3) _mounts.Add((m[0], m[1], Unescape(m[2])));
                    return;
                }
                if (to - from >= 4 && buf[from] == 'e' && buf[from + 1] == 'n' && buf[from + 2] == 'd' && buf[from + 3] == ' ')
                {
                    Ended = true;
                    return;
                }
                // "81a4 1234 8 1769548773 371 1 /usr/bin/x": mode (hex), size, 512-byte blocks, modified (seconds), inode, names, path
                // - or, written by find itself, "tf 1234 8 1769548773.5000000000 371 1 /usr/bin/x": the kind as a letter
                int i = from;
                long mode = 0;
                int digits = 0;
                if (buf[from] == 't' && buf[from + 1] != ' ' && to - from > 2 && buf[from + 2] == ' ')
                {
                    byte kind = buf[from + 1];
                    mode = kind == 'd' ? 0x4000 : kind == 'f' ? 0x8000 : kind == 'l' ? 0xA000 : 0x1000;   // anything else: a device, a pipe, a socket
                    i = from + 2;
                    digits = 1;
                }
                for (; i < to && buf[i] != ' '; i++, digits++)
                {
                    int c = buf[i], v = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                    if (v < 0 || digits >= 8) { Skip(buf, from, to); return; }
                    mode = mode * 16 + v;
                }
                if (digits == 0 || !Number(buf, ref i, to, out long size) || !Number(buf, ref i, to, out long blocks) || !Number(buf, ref i, to, out long seconds) ||
                    !Number(buf, ref i, to, out long inode) || !Number(buf, ref i, to, out long names) || i >= to || buf[i] != ' ')
                {
                    Skip(buf, from, to);
                    return;
                }
                i++;   // the path: the rest of the line
                // inside the scanned folder?  (the rest of a name that had a line break in it is not, and is left out)
                int r = _linuxRoot.Length;
                if (to - i < r + 1 || buf[i + r] != '/' || !Same(buf, i, _linuxRoot, r))
                {
                    if (to - i == r && Same(buf, i, _linuxRoot, r) && r > 0) RootEntry(seconds);   // the folder itself
                    else Skip(buf, from, to);
                    return;
                }
                int rel = i + r + 1, relLen = to - rel;   // its path under the scanned folder, without a slash in front
                if (relLen == 0) { RootEntry(seconds); return; }   // "/" itself

                if (Entries == 0) FoundFirst();
                // inside a folder that is mounted: find goes in when it is this same disk mounted a second time (a
                // bind mount), and everything in there has been counted where it really is
                if (_skipLen >= 0)
                {
                    if (relLen > _skipLen && buf[rel + _skipLen] == '/' && Same(buf, rel, _skip, _skipLen)) return;
                    _skipLen = -1;
                }
                // which of the open folders is it in?
                int top = _open.Count - 1;
                while (top > 0)
                {
                    int len = _open[top].PathLen;
                    if (relLen > len && buf[rel + len] == '/' && Same(buf, rel, _openPath, len)) break;
                    top--;
                }
                if (top < _open.Count - 1) _open.RemoveRange(top + 1, _open.Count - top - 1);
                int at = _open[top].PathLen == 0 ? 0 : _open[top].PathLen + 1;   // where its own name starts
                // a folder the list did not name on the way (it should not happen): made here, so nothing is lost
                for (int slash; (slash = Array.IndexOf(buf, (byte)'/', rel + at, relLen - at)) >= 0; at = slash - rel + 1)
                    Open(Add(_open[_open.Count - 1].Id, buf, rel + at, slash - rel - at, NodeFlags.Directory, 0, 0, 0, 0), buf, rel, slash - rel);

                int type = (int)(mode & 0xF000);
                bool dir = type == 0x4000, file = type == 0x8000, link = type == 0xA000;
                bool mounted = IsMountPoint(buf, i, to - i);
                long alloc = (file || link) && !mounted ? blocks * 512 : 0;
                long bytes = (file || link) && !mounted ? size : 0;
                NodeFlags f = dir ? NodeFlags.Directory : 0;
                if (link || mounted) f |= NodeFlags.Reparse;
                if (dir && mounted) f |= NodeFlags.Junction;   // shown as a link that is not followed, which is what it is here
                if (file && alloc + 4095 < bytes) f |= NodeFlags.Sparse;   // holes: it takes less room than it is long
                int id = Add(_open[_open.Count - 1].Id, buf, rel + at, relLen - at, f, bytes, alloc, seconds, file && names > 1 ? inode : 0);
                if (dir)
                {
                    if (mounted)
                    {
                        if (relLen > _skip.Length) Array.Resize(ref _skip, Math.Max(relLen, _skip.Length * 2));
                        Buffer.BlockCopy(buf, rel, _skip, 0, relLen);
                        _skipLen = relLen;
                    }
                    else Open(id, buf, rel, relLen);
                    _dirs++;
                    if ((Entries & 2047) == 0) _p.CurrentPath = _rootPath + "\\" + Encoding.UTF8.GetString(buf, rel, relLen).Replace('/', '\\');
                }
                else
                {
                    _files++;
                    _bytes += alloc;
                }
            }

            void Skip(byte[] buf, int from, int to)
            {
                if (Skipped++ == 0) FirstSkipped = Encoding.UTF8.GetString(buf, from, Math.Min(to - from, 400)).Replace("\0", "").Trim();
            }

            static bool Number(byte[] buf, ref int i, int to, out long value)
            {
                value = 0;
                if (i >= to || buf[i] != ' ') return false;
                bool minus = ++i < to && buf[i] == '-';   // a time before 1970
                if (minus) i++;
                int start = i;
                for (; i < to && buf[i] >= '0' && buf[i] <= '9'; i++) value = value * 10 + (buf[i] - '0');
                if (minus) value = -value;
                bool ok = i > start && i - start <= 18;
                // find writes a time with its fraction of a second: whole seconds are what the tree keeps
                if (ok && i < to && buf[i] == '.')
                    for (i++; i < to && buf[i] >= '0' && buf[i] <= '9'; i++) { }
                return ok;
            }

            static bool Same(byte[] a, int aFrom, byte[] b, int len)
            {
                for (int k = 0; k < len; k++)
                    if (a[aFrom + k] != b[k]) return false;
                return true;
            }

            void RootEntry(long seconds)
            {
                if (Entries == 0) FoundFirst();
                Builder.Modified[Root] = FileTime(seconds);
            }

            /// <summary>The first entry: the mounts are all known now - which file system this is, and which folders
            /// under the scanned one belong to another.</summary>
            void FoundFirst()
            {
                Entries++;   // the scanned folder itself
                _p.CurrentPath = _rootPath;
                _p.Phase = "Scanning folders";
                string here = _linuxRootText.Length == 0 ? "/" : _linuxRootText;
                int best = -1;
                string device = "";
                foreach (var (dev, type, mp) in _mounts)
                {
                    bool holds = mp == "/" || here == mp || here.StartsWith(mp + "/", StringComparison.Ordinal);
                    if (holds && mp.Length >= best) { best = mp.Length; FileSystem = type; device = dev; }   // the last mount on a folder is the one in force
                    bool under = mp != here && (here == "/" ? mp.Length > 1 : mp.StartsWith(here + "/", StringComparison.Ordinal));
                    if (under) _mountPoints.Add(Encoding.UTF8.GetBytes(mp));
                }
                if (here != "/") return;
                // other disks: a real device with a file system of files on it, each once (where it is mounted first
                // with the shortest path - Docker mounts its disk in a dozen places)
                var at = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (dev, type, mp) in _mounts)
                {
                    if (dev == device || !dev.StartsWith("/dev/", StringComparison.Ordinal) || Array.IndexOf(DiskFileSystems, type) < 0) continue;
                    if (!at.TryGetValue(dev, out string have) || mp.Length < have.Length) at[dev] = mp;
                }
                OtherDisks.AddRange(at.Values);
                OtherDisks.Sort(StringComparer.Ordinal);
            }

            static readonly string[] DiskFileSystems = { "ext4", "ext3", "ext2", "xfs", "btrfs", "f2fs" };

            bool IsMountPoint(byte[] buf, int from, int len)
            {
                foreach (byte[] mp in _mountPoints)
                    if (mp.Length == len && Same(buf, from, mp, len)) return true;
                return false;
            }

            /// <summary>A path as /proc/mounts writes it: a space, tab, line break or backslash in it is \040, \011, \012, \134.</summary>
            static string Unescape(string s)
            {
                if (s.IndexOf('\\') < 0) return s;
                var sb = new StringBuilder(s.Length);
                for (int k = 0; k < s.Length; k++)
                {
                    if (s[k] == '\\' && k + 3 < s.Length && s[k + 1] >= '0' && s[k + 1] <= '3' && s[k + 2] >= '0' && s[k + 2] <= '7' && s[k + 3] >= '0' && s[k + 3] <= '7')
                    {
                        sb.Append((char)((s[k + 1] - '0') * 64 + (s[k + 2] - '0') * 8 + (s[k + 3] - '0')));
                        k += 3;
                    }
                    else sb.Append(s[k]);
                }
                return sb.ToString();
            }

            static long FileTime(long unixSeconds) => unixSeconds <= 0 ? 0 : (unixSeconds + 11644473600L) * 10000000L;

            void Open(int id, byte[] buf, int rel, int len)
            {
                if (len > _openPath.Length) Array.Resize(ref _openPath, Math.Max(len, _openPath.Length * 2));
                Buffer.BlockCopy(buf, rel, _openPath, 0, len);
                _open.Add((id, len));
            }

            int Add(int parent, byte[] buf, int from, int len, NodeFlags flags, long size, long alloc, long seconds, long inode)
            {
                if (len > _name.Length) Array.Resize(ref _name, Math.Max(len, _name.Length * 2));
                int chars = Encoding.UTF8.GetChars(buf, from, len, _name, 0);
                if (chars > ushort.MaxValue) chars = ushort.MaxValue;
                int letters = 0;
                for (int k = 0; k < chars; k++) letters |= _name[k] = Wsl.ForWindows(_name[k]);
                bool narrow = letters < 0x100;
                var b = Builder;
                int id = b.ReserveNodes(1);
                int nameAt = narrow ? b.ReserveNames(chars) : b.ReserveWide(chars);
                b.BeginWrite();
                try
                {
                    if (!narrow) b.CopyWideFrom(_name, 0, nameAt, chars);
                    else
                    {
                        var names = b.Names;
                        for (int k = 0; k < chars; k++) names[nameAt + k] = (byte)_name[k];
                    }
                    b.Parent[id] = parent;
                    b.NameStart[id] = narrow ? nameAt : ~nameAt;
                    b.NameLen[id] = (ushort)chars;
                    b.Size[id] = size;
                    b.Alloc[id] = alloc;
                    b.Modified[id] = FileTime(seconds);
                    b.Flags[id] = flags | NodeFlags.Exists;
                    b.FileId[id] = inode;
                }
                finally { b.EndWrite(); }
                Entries++;
                return id;
            }
        }
    }
}
