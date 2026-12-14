using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace Spacetide.Core
{
    /// <summary>
    /// "Analyze with SpaceTide" in File Explorer's right-click menu of folders, drives and folder backgrounds.
    /// Opt-in (Settings); it writes three keys under the user's own HKCU\Software\Classes and nothing else, and
    /// switching it off removes them again.
    /// </summary>
    public static class ShellIntegration
    {
        const string Verb = "Spacetide";
        static readonly string[] Targets = { @"Software\Classes\Directory\shell\", @"Software\Classes\Drive\shell\", @"Software\Classes\Directory\Background\shell\" };

        static string ExePath => Process.GetCurrentProcess().MainModule?.FileName ?? "";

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
