using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Spacetide.Core.Cleanup
{
    public sealed class DevFolder
    {
        public int Node;
        public string Path = "";
        public string Kind = "";
        public string RebuildHint = "";
        public long Reclaimable;   // on-disk bytes freed by deleting it (hard-linked files excluded)
        public long Total;
        public int Files;
        public long LastChange;    // newest modification anywhere in the project (the build folder's parent)
    }

    /// <summary>
    /// Finds re-creatable developer folders (node_modules, .NET bin/obj, Rust/Maven target, Python virtual
    /// environments and tool caches) in a scanned tree.  A folder only counts when its project marker is present
    /// (package.json, *.csproj, Cargo.toml, pyvenv.cfg, ...), only the outermost match is listed, and system,
    /// program, AppData and installed-app folders are never searched - apps ship their own node_modules there.
    /// </summary>
    public static class DevFolders
    {
        public static List<string> DefaultExclusions()
        {
            var list = new List<string>();
            void Add(string p)
            {
                if (!string.IsNullOrEmpty(p)) list.Add(p);
            }
            Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));       // also covers global npm
            Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));  // Programs, Packages, Temp
            // every user profile on the PC, not just the current one (an elevated admin account, other users)
            var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
            {
                profiles.Add(profile);
                try
                {
                    string usersRoot = System.IO.Path.GetDirectoryName(profile);
                    if (!string.IsNullOrEmpty(usersRoot))
                        foreach (var d in System.IO.Directory.GetDirectories(usersRoot)) profiles.Add(d);
                }
                catch { }
            }
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                    if (key != null)
                        foreach (var sid in key.GetSubKeyNames())
                            using (var k = key.OpenSubKey(sid))
                                if (k?.GetValue("ProfileImagePath") is string pi && pi.Length > 0) profiles.Add(Environment.ExpandEnvironmentVariables(pi));
            }
            catch { }
            foreach (var p in profiles)
            {
                Add(System.IO.Path.Combine(p, "AppData"));
                // editors, package managers and tool runtimes that keep their own installs in the profile
                foreach (var d in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf", ".nuget", ".cargo", ".rustup", ".m2", ".gradle", ".npm", ".pnpm-store", "scoop",
                                          ".cache", ".local", ".conda", "anaconda3", "miniconda3", ".pyenv", ".bun", ".deno", ".rye", ".julia", "go" })
                    Add(System.IO.Path.Combine(p, d));
            }
            return list;
        }

        // .NET projects only: a C++ project builds into Platform\Configuration folders by default, so a bin beside a
        // .vcxproj is often DLLs and other files kept there on purpose, which no build recreates
        static readonly string[] ProjectFiles = { ".csproj", ".vbproj", ".fsproj" };
        static readonly string[] GradleFiles = { "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts" };

        public static List<DevFolder> Find(FileTree t, int scope, IEnumerable<string> excludedPaths, Func<int, bool> isAppFolder, long minBytes, CancellationToken token = default)
        {
            var excluded = new HashSet<int>();
            foreach (var p in excludedPaths)
            {
                int n = t.FindByPath(p);
                if (n >= 0) excluded.Add(n);
            }
            var result = new List<DevFolder>();
            var stack = new Stack<int>();
            stack.Push(scope);
            while (stack.Count > 0)
            {
                WorkPause.Point(token);
                token.ThrowIfCancellationRequested();
                int v = stack.Pop();
                int s = t.ChildStart[v], c = t.ChildCount[v];
                for (int k = 0; k < c; k++)
                {
                    int ch = t.ChildList[s + k];
                    var f = t.Flags[ch];
                    if ((f & NodeFlags.Directory) == 0 || (f & (NodeFlags.Junction | NodeFlags.Virtual | NodeFlags.Metadata | NodeFlags.Deleted)) != 0) continue;
                    if (excluded.Contains(ch) || (isAppFolder != null && isAppFolder(ch))) continue;
                    string kind = Match(t, ch, out string hint);
                    if (kind == null)
                    {
                        if (!IsPackageStore(t, ch)) stack.Push(ch);
                        continue;
                    }
                    // "last change" is for the whole project (the folder holding the build folder): a project you edit
                    // daily can have a node_modules that has not changed in months
                    var df = new DevFolder { Node = ch, Kind = kind, RebuildHint = hint, Total = t.Alloc[ch], Files = t.Files[ch], LastChange = t.Modified[v] };
                    df.Reclaimable = Reclaimable(t, ch, token);
                    if (df.Reclaimable < minBytes) continue;
                    df.Path = t.GetPath(ch);
                    result.Add(df);
                }
            }
            result.Sort((a, b) => b.Reclaimable.CompareTo(a.Reclaimable));
            return result;
        }

        /// <summary>Space actually freed: files that also have a name elsewhere (hard links) free nothing.</summary>
        static long Reclaimable(FileTree t, int dir, CancellationToken token)
        {
            long total = t.Alloc[dir];
            int visited = 0;
            foreach (int d in t.Descendants(dir))
            {
                if ((visited++ & 1023) == 0)
                {
                    WorkPause.Point(token);
                    token.ThrowIfCancellationRequested();
                }
                if ((t.Flags[d] & NodeFlags.HardLink) != 0) total -= t.Alloc[d];
            }
            return Math.Max(0, total);
        }

        static bool NameIs(FileTree t, int n, string name) => string.Equals(t.GetName(n), name, StringComparison.OrdinalIgnoreCase);

        /// <summary>Package folders that are not a project's own (a global npm install, a tool's bundled Python):
        /// nothing below them is listed, because their owner would not recreate it.</summary>
        static bool IsPackageStore(FileTree t, int dir) =>
            NameIs(t, dir, "node_modules") || NameIs(t, dir, "site-packages") || NameIs(t, dir, "dist-packages");

        static bool HasFile(FileTree t, int dir, string name)
        {
            int n = t.FindChild(dir, name);
            return n >= 0 && !t.IsDir(n);
        }

        static bool HasFileEnding(FileTree t, int dir, string[] suffixes)
        {
            int s = t.ChildStart[dir], c = t.ChildCount[dir];
            for (int k = 0; k < c; k++)
            {
                int ch = t.ChildList[s + k];
                if (t.IsDir(ch)) continue;
                string name = t.GetName(ch);
                foreach (var suf in suffixes)
                    if (name.EndsWith(suf, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static string Match(FileTree t, int dir, out string hint)
        {
            hint = "";
            int parent = t.Parent[dir];
            if (parent < 0) return null;
            int len = t.NameLen[dir];
            if (len > 14 || len < 3) return null;
            string name = t.GetName(dir).ToLowerInvariant();
            switch (name)
            {
                case "node_modules":
                    if (!HasFile(t, parent, "package.json")) return null;
                    // an unpacked Electron app (...\resources\app\node_modules) is part of an installed program
                    int grand = t.Parent[parent];
                    if (grand >= 0 && NameIs(t, parent, "app") && NameIs(t, grand, "resources")) return null;
                    hint = "npm install / pnpm install / yarn";
                    return "Node.js packages";
                case "bin":
                case "obj":
                    if (!HasFileEnding(t, parent, ProjectFiles)) return null;
                    hint = "rebuilt by the next build";
                    return ".NET build output";
                case "target":
                    if (HasFile(t, parent, "Cargo.toml")) { hint = "cargo build"; return "Rust build output"; }
                    if (HasFile(t, parent, "pom.xml")) { hint = "mvn package"; return "Maven build output"; }
                    return null;
                case ".venv":
                case "venv":
                case "env":
                    if (!HasFile(t, dir, "pyvenv.cfg")) return null;
                    hint = "python -m venv + pip install";
                    return "Python virtual environment";
                case ".gradle":
                    foreach (var g in GradleFiles)
                        if (HasFile(t, parent, g)) { hint = "rebuilt by Gradle"; return "Gradle project cache"; }
                    return null;
                case ".next":
                case ".nuxt":
                case ".parcel-cache":
                case ".turbo":
                case ".svelte-kit":
                    if (!HasFile(t, parent, "package.json")) return null;
                    hint = "rebuilt by the next build";
                    return "JavaScript build cache";
                case ".pytest_cache":
                case ".mypy_cache":
                case ".ruff_cache":
                case ".tox":
                case "__pycache__":
                    hint = "recreated automatically";
                    return "Python tool cache";
                default:
                    return null;
            }
        }
    }
}
