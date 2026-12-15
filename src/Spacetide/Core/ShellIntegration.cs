using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Spacetide.Core
{
    /// <summary>
    /// Opt-in Explorer commands under the user's own HKCU\Software\Classes.
    /// Scanning and transfers have separate switches and only remove their own verbs.
    /// </summary>
    public static class ShellIntegration
    {
        const string Verb = "Spacetide";
        static readonly string[] Targets = { @"Software\Classes\Directory\shell\", @"Software\Classes\Drive\shell\", @"Software\Classes\Directory\Background\shell\" };

        // Explorer launches a separate, unelevated transfer window. It supplies only the source.
        internal const string TransferRoot = @"Software\Classes\AllFilesystemObjects\shell\";
        internal const string CopyArg = "--explorer-copy", MoveArg = "--explorer-move";
        static readonly string[] Transfers = { "SpaceTide.Copy", "SpaceTide.Move" };

        internal static bool TransferRequest(string[] args, out bool move, out string source)
        {
            source = null;
            move = args.Length > 0 && args[0].Equals(MoveArg, StringComparison.OrdinalIgnoreCase);
            if (!move && (args.Length == 0 || !args[0].Equals(CopyArg, StringComparison.OrdinalIgnoreCase))) return false;
            // An invalid invocation must not fall through to a scan or parse a destination supplied by a caller.
            if (args.Length == 2 && AbsolutePath(args[1]))
            {
                try
                {
                    string path = Path.GetFullPath(args[1]).TrimEnd('\\');
                    if (path.Length > 2 && path.Length > Path.GetPathRoot(path).TrimEnd('\\').Length) source = path;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException) { }
            }
            return true;
        }

        internal static bool AbsolutePath(string path) =>
            !string.IsNullOrWhiteSpace(path) && path.IndexOfAny(new[] { '"', '\0' }) < 0 &&
            ((path.Length >= 3 && path[1] == ':' && char.IsLetter(path[0]) && (path[2] == '\\' || path[2] == '/')) ||
             (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal) &&
              !path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.IndexOf('\\', 2) > 2));

        static string TransferCommand(bool move) => "\"" + ExePath + "\" " + (move ? MoveArg : CopyArg) + " \"%1\"";

        internal static bool TransfersEnabled
        {
            get
            {
                try
                {
                    foreach (string key in Transfers)
                    {
                        using var cmd = Registry.CurrentUser.OpenSubKey(TransferRoot + key + @"\command");
                        if (!string.Equals(cmd?.GetValue("") as string, TransferCommand(key == Transfers[1]), StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    return true;
                }
                catch { return false; }
            }
        }

        internal static string SetTransfers(bool on)
        {
            try
            {
                WriteTransfers(Registry.CurrentUser, TransferRoot, on);
                return null;
            }
            catch (Exception ex) { return "Could not change File Explorer’s menu. " + ex.Message; }
        }

        internal static void WriteTransfers(RegistryKey parent, string root, bool on)
        {
            for (int i = 0; i < Transfers.Length; i++)
            {
                string path = root + Transfers[i];
                if (!on) { parent.DeleteSubKeyTree(path, false); continue; }
                using var verb = parent.CreateSubKey(path);
                verb.SetValue("", (i == 0 ? "Copy" : "Move") + " with SpaceTide…");
                verb.SetValue("Icon", "\"" + ExePath + "\",0");
                // A static verb receives one path. Never silently transfer only the first item of a selection.
                verb.SetValue("MultiSelectModel", "Single");
                verb.SetValue("NeverDefault", "");
                verb.SetValue("NoWorkingDirectory", "");
                using var command = verb.CreateSubKey("command");
                command.SetValue("", TransferCommand(i == 1));
            }
        }

        static string ExePath
        {
            get { using var self = Process.GetCurrentProcess(); return self.MainModule?.FileName ?? ""; }
        }

        static string Command => "\"" + ExePath + "\" \"%V\"";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(Targets[0] + Verb + @"\command"))
                        return k?.GetValue("") is string;
                }
                catch { return false; }
            }
        }

        /// <summary>Adds or removes the menu entries; returns a problem to show, or null.</summary>
        public static string SetEnabled(bool on)
        {
            try
            {
                foreach (string t in Targets)
                {
                    if (on)
                    {
                        using (var k = Registry.CurrentUser.CreateSubKey(t + Verb))
                        {
                            k.SetValue("", "Analyze with SpaceTide");
                            k.SetValue("Icon", "\"" + ExePath + "\",0");
                        }
                        using (var c = Registry.CurrentUser.CreateSubKey(t + Verb + @"\command")) c.SetValue("", Command);
                    }
                    else Registry.CurrentUser.DeleteSubKeyTree(t + Verb, false);
                }
                return null;
            }
            catch (Exception ex) { return "Could not change File Explorer's menu: " + ex.Message; }
        }

        /// <summary>When the entries exist but point at an exe that moved, points them at this one.</summary>
        public static void RepairIfMoved()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Targets[0] + Verb + @"\command"))
                    if (k?.GetValue("") is string cmd && !string.Equals(cmd, Command, StringComparison.OrdinalIgnoreCase)) SetEnabled(true);
            }
            catch { }
        }

        /// <summary>
        /// The folder a menu entry passed.  Explorer passes a drive as "D:\" in quotes, which Windows' own rules
        /// read back as D:" - this turns that into D:\ again.
        /// </summary>
        public static string NormalizeArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return arg;
            arg = arg.Trim().TrimEnd('"');
            if (arg.Length == 2 && arg[1] == ':') arg += "\\";
            return arg;
        }
    }
}
