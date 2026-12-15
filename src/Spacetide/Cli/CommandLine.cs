using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// What the program does without its window.  <c>SpaceTide.exe --name [arguments] [--out file]</c> runs the
    /// command of that name, prints its report (and writes it to the --out file) and exits with 0 when it passed.
    /// <c>SpaceTide.exe --help</c> lists them.  The app has the commands people use; the checks, benchmarks and tests
    /// are in the developer copy (<c>.\build.ps1 -Tests</c>, CommandLine.Developer.cs), which keeps the app small.
    /// </summary>
    public static partial class CommandLine
    {
        sealed class Command
        {
            public string Usage;
            public Func<Args, StringBuilder, bool> Run;
            public bool Bare;      // print only the result, with no header line, so it can be piped
            public bool Hidden;    // not in --help (a developer command this copy only points to)
        }

        /// <summary>True in the developer copy, which has every command.</summary>
        static bool DeveloperCopy = false;   // set by CommandLine.Developer.cs

        /// <summary>
        /// The release build recognizes these developer commands so it can explain how to run them.
        /// The fixtures check this list against the commands registered by the developer build.
        /// </summary>
        internal static readonly string[] DeveloperCommands =
        {
            "--selftest", "--verify-refresh", "--verify-fast-refresh", "--bench", "--compare", "--test-tree",
            "--fixtures", "--test-mft", "--history-check", "--test-background", "--test-tray", "--demo-history",
            "--bench-cache", "--bench-dupes", "--bench-dupe-open", "--check-drive-reads", "--check-fat",
            "--find-deleted", "--recover-deleted", "--put-back", "--verify-undelete", "--check-files",
            "--restore-points", "--search-free-space", "--free-space-trial", "--bench-open", "--bench-read",
            "--bench-delete", "--bench-rename", "--probe-id", "--dev-folders", "--apps", "--recycle", "--make-icon",
            "--bench-fat", "--bench-search", "--bench-mft", "--bench-organize", "--bench-cleanup", "--bench-permissions",
            "--bench-copy",
        };

        internal static readonly string[] DeveloperWindowModes =
        {
            "--render", "--render-all", "--scan-test", "--reopen-test", "--tray-test", "--offscreen"
        };

        // after the lists above: static fields are set up in the order they are written
        static readonly Dictionary<string, Command> Commands = MakeCommands();

        static Dictionary<string, Command> MakeCommands()
        {
            var commands = new Dictionary<string, Command>(StringComparer.OrdinalIgnoreCase)
            {
                ["--help"] = new Command { Usage = "show available commands", Run = Help, Bare = true },
                ["--largest"] = new Command
                {
                    Usage = "[folder] [--top 20] [--on-disk] [--skip-hidden]   list the largest files in a folder and its subfolders",
                    Run = Largest,
                    Bare = true
                },
                ["--find"] = new Command
                {
                    Usage = "\"<what>\" [folder] [--top 100] [--files | --folders] [--csv <file>]   " +
                            "search by name, pattern or filter (e.g. *.mp4, size:>1gb, date:7days or /regex/)",
                    Run = Find,
                    Bare = true
                },
                ["--export"] = new Command
                {
                    Usage = "<file.csv> [folder] [--files]   export folder sizes to CSV. Use --files to list files instead.",
                    Run = (args, report) => FindFiles.Export(report, args.Target(), args.Next("C:\\"), args.Has("--files"), args.Method),
                    Bare = true
                },
                ["--drives"] = new Command
                {
                    Usage = "[--wake]   show drive health, temperature, connection and advice " +
                            "(--wake includes sleeping drives)",
                    Run = (args, report) => DriveReport.Health(report, args.Has("--wake"))
                },
                ["--speed-test"] = new Command
                {
                    Usage = "<drive> [--mb 1024] [--seconds 2]   measure read and write speeds " +
                            "using a temporary test file",
                    Run = (args, report) => DriveReport.Speed(report, args.Target(""), args.Int("--mb", 1024), args.Int("--seconds", 2))
                },
            };
            AddDeveloperCommands(commands);
            if (!DeveloperCopy)
            {
                var developerOnly = new Command { Run = NotInThisCopy, Hidden = true };
                foreach (string name in DeveloperCommands) commands.Add(name, developerOnly);
                foreach (string name in DeveloperWindowModes) commands.Add(name, developerOnly);
            }
            return commands;
        }

        /// <summary>Adds the developer copy's commands (CommandLine.Developer.cs; nothing in the app).</summary>
        static partial void AddDeveloperCommands(Dictionary<string, Command> commands);

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>The commands of this copy (the fixtures compare them with <see cref="DeveloperCommands"/>).</summary>
        internal static IEnumerable<string> Names => Commands.Keys;
#endif

        /// <summary>
        /// The command first, wherever it was written: "--no-elevate --fixtures X" is "--fixtures X --no-elevate".
        /// What came before the command moves after it, so the command's own arguments (the folder right after it)
        /// stay where it reads them.  Without a command the arguments are the window's, as they are.
        /// </summary>
        internal static string[] CommandFirst(string[] args)
        {
            if (args == null || args.Length == 0 || Commands.ContainsKey(args[0])) return args ?? new string[0];
            int i = Array.FindIndex(args, x => Commands.ContainsKey(x));
            return i < 0 ? args : args.Skip(i).Concat(args.Take(i)).ToArray();
        }

        public static bool IsHeadless(string[] args)
        {
            args = CommandFirst(args);
            return args.Length > 0 && Commands.ContainsKey(args[0]);
        }

        public static int Run(string[] args)
        {
            args = CommandFirst(args);
            var a = new Args(args);
            var command = Commands[args[0]];
            var sb = new StringBuilder();
            bool ok;
            DirectoryScanner.NoRelativeOpens = a.Has("--no-relative");
            try
            {
                if (!command.Bare && !command.Hidden)
                    sb.AppendLine($"SpaceTide {typeof(CommandLine).Assembly.GetName().Version} - {OsVersion.FriendlyName}, " +
                                  $"{Environment.ProcessorCount} logical CPUs, {(Environment.Is64BitProcess ? "64" : "32")}-bit, " +
                                  $"administrator: {Elevation.IsAdministrator}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                if (args[0].ToLowerInvariant() is "--find" or "--export" or "--largest")
                    IgnoredPaths.Current = UI.Settings.ReadExclusions();
                ok = command.Run(a, sb);
            }
            catch (Exception ex)
            {
                sb.AppendLine("ERROR: " + ex);
                ok = false;
            }
            string text = sb.ToString();
            string outFile = a.Value("--out");
            if (!string.IsNullOrEmpty(outFile))
            {
                string written = WriteReport(outFile, text);
                if (written == null)
                {
                    text += $"NOTE: this report could not be written to {outFile}." + Environment.NewLine;
                    ok = false;
                }
                else if (!string.Equals(written, outFile, StringComparison.OrdinalIgnoreCase))
                    text += $"NOTE: {outFile} was in use, so this report was written to {written}." + Environment.NewLine;
            }
            // a window application has no console of its own: borrow the one it was started from
            if (Native.AttachConsole(-1))
            {
                try { Console.Out.Write(Environment.NewLine + text); Console.Out.Flush(); } catch { }
            }
            return ok ? 0 : 1;
        }

        /// <summary>
        /// Writes the report to the requested path. Concurrent runs may share that path, so retry briefly on
        /// I/O errors, then try a sibling file named with the process ID. Returns the actual path or null on failure.
        /// </summary>
        internal static string WriteReport(string outFile, string text)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.WriteAllText(outFile, text, Encoding.UTF8);
                    return outFile;
                }
                catch (IOException) { System.Threading.Thread.Sleep(200); }
                catch (Exception) { break; }
            }
            try
            {
                string other = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outFile)) ?? "",
                                            $"{Path.GetFileNameWithoutExtension(outFile)} ({System.Diagnostics.Process.GetCurrentProcess().Id}){Path.GetExtension(outFile)}");
                File.WriteAllText(other, text, Encoding.UTF8);
                return other;
            }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------ the commands

        static bool Help(Args a, StringBuilder sb)
        {
            sb.AppendLine("SpaceTide.exe [folder]   open the app and scan a folder or drive");
            foreach (var kv in Commands)
                if (!kv.Value.Hidden) sb.AppendLine($"SpaceTide.exe {kv.Key} {kv.Value.Usage}");
            sb.AppendLine("Add --out <file> to any command to keep its report.");
            if (!DeveloperCopy) sb.AppendLine(DeveloperCopyNote);
            return true;
        }

        static bool Largest(Args a, StringBuilder sb)
        {
            int top = a.Int("--top", 20);
            LargestFiles.Run(sb, a.Target("C:\\"), top > 0 ? Math.Min(top, 100_000) : 20, a.Has("--on-disk"), a.Has("--skip-hidden"), a.Method);
            return true;
        }

        static bool Find(Args a, StringBuilder sb)
        {
            var kind = a.Has("--files") ? NameSearch.Kind.Files : a.Has("--folders") ? NameSearch.Kind.Folders : NameSearch.Kind.All;
            return FindFiles.Find(sb, a.Target(), a.Next("C:\\"), a.Int("--top", 0), a.Value("--csv"), kind, a.Method);
        }

        const string DeveloperCopyNote =
            "For checks, benchmarks and screenshots, build the developer copy with" +
            @" .\build.ps1 -Tests and run src\Spacetide\bin\Tests\SpaceTide.exe.";

        static bool NotInThisCopy(Args a, StringBuilder sb)
        {
            sb.AppendLine(a.Name + " requires the developer build of SpaceTide.");
            sb.AppendLine(DeveloperCopyNote);
            return false;
        }

        // ------------------------------------------------------------------ arguments

        sealed class Args
        {
            readonly string[] _args;

            public Args(string[] args) { _args = args; }

            public string Name => _args[0];

            static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

            public bool Has(string name) => Array.Exists(_args, x => Is(x, name));

            public string Value(string name, string fallback = null)
            {
                for (int i = 0; i < _args.Length - 1; i++)
                    if (Is(_args[i], name)) return _args[i + 1];
                return fallback;
            }

            public int Int(string name, int fallback) => int.TryParse(Value(name), out int v) ? v : fallback;

            /// <summary>The argument right after the command, unless it is an option.</summary>
            public string Target(string fallback = null) => _args.Length > 1 && !_args[1].StartsWith("--") ? _args[1] : fallback;

            /// <summary>The one after that (--find "what" folder), unless either is an option.</summary>
            public string Next(string fallback = null) => _args.Length > 2 && !_args[1].StartsWith("--") && !_args[2].StartsWith("--") ? _args[2] : fallback;

#if TESTS   // the developer copy only: its commands use them
            public long Long(string name, long fallback) => long.TryParse(Value(name), out long v) ? v : fallback;

            public string Required(string what) => Target() ?? throw new ArgumentException($"{_args[0]} needs {what}.");

            /// <summary>The second argument after the command (for commands that take two folders).</summary>
            public string Second(string what) => Next() ?? throw new ArgumentException($"{_args[0]} needs {what}.");

            /// <summary>--drive C (default C), as a volume root.</summary>
            public string Drive => Value("--drive", "C").TrimEnd(':', '\\') + ":\\";
#endif

            public ScanMethod Method
            {
                get
                {
                    switch ((Value("--method") ?? "").ToLowerInvariant())
                    {
                        case "mft": return ScanMethod.Mft;
                        case "enum": case "enumerate": return ScanMethod.Enumerate;
                        default: return ScanMethod.Auto;
                    }
                }
            }
        }
    }
}
