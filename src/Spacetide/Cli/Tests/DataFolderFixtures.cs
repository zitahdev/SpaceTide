using System;
using System.IO;
using System.Text;
using Spacetide.Core;

namespace Spacetide.Cli
{
    /// <summary>
    /// Where the app keeps its settings and scans (AppData): a portable copy - portable.txt beside the program - in a
    /// Data folder beside it, the usual place when that folder cannot be made, and SPACETIDE_DATA over both.
    /// </summary>
    static class DataFolderFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- where the data is kept --");
            string plain = Path.Combine(dir, "plain"), portable = Path.Combine(dir, "portable"), stuck = Path.Combine(dir, "stuck");
            foreach (string d in new[] { plain, portable, stuck }) Directory.CreateDirectory(d);

            check(AppData.PortableDir(plain) == null && !Directory.Exists(Path.Combine(plain, "Data")),
                  "a copy without portable.txt keeps its data in the usual place, and makes no Data folder beside it");

            File.WriteAllText(Path.Combine(portable, "portable.txt"), "portable");
            string data = AppData.PortableDir(portable);
            check(data == Path.Combine(portable, "Data") && Directory.Exists(data),
                  "a copy with portable.txt beside it keeps its data in a Data folder beside it, made the first time");
            File.WriteAllText(Path.Combine(data, "settings.ini"), "kept");
            check(AppData.PortableDir(portable + @"\") == data && File.ReadAllText(Path.Combine(data, "settings.ini")) == "kept",
                  "the next start finds the same Data folder, and what is in it is left as it was");

            // Where the folder cannot be made, Windows refuses it: a file of that name stands in for a read-only drive
            File.WriteAllText(Path.Combine(stuck, "portable.txt"), "portable");
            File.WriteAllText(Path.Combine(stuck, "Data"), "");
            check(AppData.PortableDir(stuck) == null, "a portable copy whose Data folder cannot be made keeps its data in the usual place instead of failing");

            string old = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            try
            {
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(dir, "named"));
                check(AppData.Dir == Path.Combine(dir, "named"), "SPACETIDE_DATA names the data folder, portable copy or not");
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", null);
                string usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpaceTide");
                check(AppData.Dir == (AppData.Portable ?? usual), "without it, the data folder is the portable copy's Data folder or the usual one");
            }
            finally { Environment.SetEnvironmentVariable("SPACETIDE_DATA", old); }
        }
    }
}
