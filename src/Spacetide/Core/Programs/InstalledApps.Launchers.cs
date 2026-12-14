using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Spacetide.Core.Programs
{
    /// <summary>
    /// Battle.net and Epic keep installation details in their own catalogs. Combine them with Windows' uninstall
    /// entries so each game gets its folder and the correct action in its launcher.
    /// </summary>
    public sealed partial class InstalledApps
    {
        static void ReadLauncherGames(List<InstalledApp> list)
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string battleNet = LauncherExe("battlenet");
            if (battleNet.Length == 0)
            {
                var client = list.FirstOrDefault(a => a.UninstallString.IndexOf("--uid=battle.net", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    a.InstallLocation.Length > 0);
                if (client != null)
                {
                    string exe = Path.Combine(client.InstallLocation, "Battle.net.exe");
                    if (File.Exists(exe)) battleNet = "\"" + exe + "\"";
                }
            }
            AddBattleNetGames(list, Path.Combine(data, @"Battle.net\Agent\product.db"), battleNet);
            AddEpicGames(list, EpicGames(Path.Combine(data, @"Epic\EpicGamesLauncher\Data\Manifests"), LauncherExe("com.epicgames.launcher")));
        }

        static void AddEpicGames(List<InstalledApp> list, List<InstalledApp> games)
        {
            if (games.Count == 0) return;
            var byFolder = list.ToLookup(a => a.InstallLocation, StringComparer.OrdinalIgnoreCase);
            foreach (var game in games)
            {
                var installed = byFolder[game.InstallLocation];
                var app = installed.FirstOrDefault(a => a.Name.Equals(game.Name, StringComparison.OrdinalIgnoreCase)) ??
                    installed.FirstOrDefault(a => a.UninstallString.IndexOf("EpicGamesLauncher.exe", StringComparison.OrdinalIgnoreCase) >= 0) ??
                    byFolder[""].FirstOrDefault(a => a.Name.Equals(game.Name, StringComparison.OrdinalIgnoreCase));
                if (app == null) { list.Add(game); continue; }
                if (app.InstallLocation.Length == 0)
                {
                    app.InstallLocation = game.InstallLocation;
                    app.CandidateFolders.Insert(0, game.InstallLocation);
                }
                if (game.EstimatedBytes > 0) app.EstimatedBytes = game.EstimatedBytes;
                // Some games register a dedicated uninstaller. Keep it; only replace a bare launcher handoff.
                if (app.IsMsi || app.IsStore) continue;
                SplitCommand(app.UninstallString, out string exe, out string args);
                if (app.UninstallString.Length > 0 && !app.UninstallString.Equals(EpicLibrary, StringComparison.OrdinalIgnoreCase) &&
                    !(args.Length == 0 && IsExe(exe, "EpicGamesLauncher.exe"))) continue;
                app.Launcher = game.Launcher;
                app.UninstallInLauncher = true;
                app.UninstallString = game.UninstallString;
            }
        }

        /// <summary>
        /// Whether an app is a game: one a game launcher installed (Battle.net, Epic), or one that lives where game stores
        /// put their games or uninstalls through one (Steam, Ubisoft Connect, GOG, EA, the Xbox app, Riot).  The
        /// launchers themselves are apps: Steam's own entry has its own uninstaller and lives in Steam, not steamapps.
        /// </summary>
        internal static bool LooksLikeGame(InstalledApp a)
        {
            if (a.Launcher.Length > 0) return true;
            string un = a.UninstallString, at = a.InstallLocation.Length > 0 ? a.InstallLocation : a.DiskFolder;
            bool Has(string s, string part) => s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
            return Has(un, "steam://uninstall/") || Has(at, @"\steamapps\common\")
                || Has(un, "uplay://uninstall/") || Has(at, @"\Ubisoft Game Launcher\games\")
                || Has(at, @"\GOG Games\") || a.Publisher.Equals("GOG.com", StringComparison.OrdinalIgnoreCase)
                || Has(at, @"\EA Games\")
                || Has(at, @"\XboxGames\")
                || (Has(un, "RiotClientServices.exe") && Has(un, "--uninstall-product"));
        }

        /// <summary>The apps of <paramref name="before"/> that are not in <paramref name="after"/>: uninstalled since
        /// (by name too, so an update that registers itself anew is not taken for an uninstall).</summary>
        public static List<InstalledApp> Gone(InstalledApps before, InstalledApps after)
        {
            var keys = new HashSet<string>(after.All.Select(a => a.Key), StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(after.All.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
            return before.All.Where(a => !keys.Contains(a.Key) && (a.LauncherId.Length > 0 || !names.Contains(a.Name))).ToList();
        }

        static InstalledApp Game(string name, string folder, string launcher)
        {
            var game = new InstalledApp { Name = name, InstallLocation = folder, Launcher = launcher, Source = launcher };
            game.CandidateFolders.Add(folder);
            return game;
        }

        // ------------------------------------------------------------------ Battle.net

        /// <summary>
        /// The games in Battle.net's product list (C:\ProgramData\Battle.net\Agent\product.db, protocol buffers): each
        /// installed product has an id (1), a code (2) and settings (3) whose first field is its folder.  The list also
        /// holds Battle.net itself and its helpers. Editions can share a data directory. Settings field 13 names
        /// the subfolder of that particular edition. Merge by installation ID, which Blizzard also puts in Windows.
        /// </summary>
        internal static void AddBattleNetGames(List<InstalledApp> list, string productDb, string launcher)
        {
            var byId = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in list)
            {
                if (app.UninstallString.IndexOf("Blizzard Uninstaller.exe", StringComparison.OrdinalIgnoreCase) < 0) continue;
                SplitCommand(app.UninstallString, out string exe, out string args);
                if (!IsExe(exe, "Blizzard Uninstaller.exe")) continue;
                var match = Regex.Match(args, @"(?:^|\s)--uid=""?([A-Za-z0-9_.-]+)""?(?=\s|$)", RegexOptions.IgnoreCase);
                string uid = match.Groups[1].Value;
                if (!IsGameId(uid)) continue;
                SetBattleNetAction(app, launcher, uid);
                byId[uid] = app;
            }
            byte[] db;
            try
            {
                if (!File.Exists(productDb)) return;
                db = File.ReadAllBytes(productDb);
            }
            catch { return; }
            // Editions share the installation marker and the launcher icon in their parent folder.
            var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in ProtoFields(new ArraySegment<byte>(db)))
            {
                if (entry.Key != 1) continue;
                try
                {
                    var product = ProtoFields(entry.Value);
                    string uid = ProtoText(product, 1), code = ProtoText(product, 2);
                    var settings = product.FirstOrDefault(f => f.Key == 3);
                    if (settings.Value.Array == null) continue;
                    var paths = ProtoFields(settings.Value);
                    string folder = CleanPath(ProtoText(paths, 1));
                    if (folder.Length < 4 || code == "agent" || code == "bna" || !IsGameId(uid)) continue;
                    if (!roots.TryGetValue(folder, out string icon))
                    {
                        if (!File.Exists(Path.Combine(folder, ".build.info"))) continue;
                        roots.Add(folder, null);
                    }
                    string leaf = ProtoText(paths, 13);
                    if (leaf.Length > 0 && (leaf.EndsWith(".", StringComparison.Ordinal) || leaf.EndsWith(" ", StringComparison.Ordinal) || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) continue;
                    string edition = leaf.Length == 0 ? "" : Path.Combine(folder, leaf);
                    if (byId.TryGetValue(uid, out var registered))
                    {
                        if (registered.InstallLocation.Length == 0)
                        {
                            registered.InstallLocation = folder;
                            registered.CandidateFolders.Insert(0, folder);
                        }
                        if (folder.Equals(registered.InstallLocation, StringComparison.OrdinalIgnoreCase)) registered.EditionFolder = edition;
                        continue;
                    }
                    if (edition.Length > 0 && !Directory.Exists(edition)) continue;
                    // The agent can retain a product record and settings after an uninstall. Older lists omit state.
                    var state = product.FirstOrDefault(f => f.Key == 4).Value;
                    var baseState = ProtoFields(state).FirstOrDefault(f => f.Key == 1).Value;
                    bool installed = true;
                    ProtoFields(baseState, (field, value) => { if (field == 1) installed = value != 0; });
                    if (!installed) continue;
                    string name = Path.GetFileName(folder);
                    if (leaf.Length > 0) name += " (" + System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(leaf.Trim('_').Replace('_', ' ')) + ")";
                    var game = Game(name, folder, "Battle.net");
                    game.EditionFolder = edition;
                    game.DisplayIcon = icon ?? (roots[folder] = TopProgram(folder));
                    SetBattleNetAction(game, launcher, uid);
                    list.Add(game);
                    byId.Add(uid, game);
                }
                catch { }
            }
        }

        static bool IsGameId(string uid) => Regex.IsMatch(uid, @"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z") &&
            !uid.Equals("battle.net", StringComparison.OrdinalIgnoreCase) && !uid.Equals("agent", StringComparison.OrdinalIgnoreCase) &&
            !uid.Equals("bna", StringComparison.OrdinalIgnoreCase);

        static bool IsExe(string path, string name) => path.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase);

        static void SetBattleNetAction(InstalledApp app, string launcher, string uid)
        {
            app.Launcher = "Battle.net";
            app.LauncherId = uid;
            app.UninstallInLauncher = true;
            app.UninstallString = launcher.Length == 0 ? "" : launcher + " --game=" + uid;
        }

        /// <summary>The program at the top of a game's folder, for its icon ("World of Warcraft Launcher.exe").</summary>
        static string TopProgram(string folder)
        {
            string[] programs;
            try { programs = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly); }
            catch { return ""; }
            string name = Path.GetFileName(folder);
            return programs.FirstOrDefault(p => Path.GetFileName(p).StartsWith(name, StringComparison.OrdinalIgnoreCase)) ?? programs.FirstOrDefault() ?? "";
        }

        /// <summary>The length-delimited fields (text and nested messages) of a protocol-buffers message, by field
        /// number; numbers are skipped.  Enough to read the product list without Blizzard's schema files.</summary>
        static List<KeyValuePair<int, ArraySegment<byte>>> ProtoFields(ArraySegment<byte> message, Action<int, ulong> number = null)
        {
            var fields = new List<KeyValuePair<int, ArraySegment<byte>>>();
            byte[] b = message.Array;
            int i = message.Offset, end = message.Offset + message.Count;
            while (i < end)
            {
                ulong key = Varint(b, ref i, end);
                switch ((int)(key & 7))
                {
                    case 0:
                        ulong value = Varint(b, ref i, end);
                        number?.Invoke((int)(key >> 3), value);
                        break;
                    case 1: i += 8; break;
                    case 5: i += 4; break;
                    case 2:
                        ulong length = Varint(b, ref i, end);
                        if (length > (ulong)(end - i)) return fields;   // cut off: keep what was read
                        fields.Add(new KeyValuePair<int, ArraySegment<byte>>((int)(key >> 3), new ArraySegment<byte>(b, i, (int)length)));
                        i += (int)length;
                        break;
                    default: return fields;   // groups, which this list does not use
                }
            }
            return fields;
        }

        static ulong Varint(byte[] b, ref int i, int end)
        {
            ulong value = 0;
            for (int shift = 0; i < end && shift < 64; shift += 7)
            {
                byte x = b[i++];
                value |= (ulong)(x & 0x7F) << shift;
                if (x < 0x80) return value;
            }
            i = end;   // cut off: nothing more to read
            return value;
        }

        static string ProtoText(List<KeyValuePair<int, ArraySegment<byte>>> fields, int number)
        {
            foreach (var f in fields)
                if (f.Key == number) return Encoding.UTF8.GetString(f.Value.Array, f.Value.Offset, f.Value.Count);
            return "";
        }

        // ------------------------------------------------------------------ Epic Games Launcher

        const string EpicLibrary = "com.epicgames.launcher://store/library";

        static string EpicLibraryLink(string manifest)
        {
            string catalog = JsonText(manifest, "CatalogNamespace"), item = JsonText(manifest, "CatalogItemId");
            if (string.IsNullOrWhiteSpace(catalog) || string.IsNullOrWhiteSpace(item)) return EpicLibrary;
            // Epic applies the catalog filter on the Recently Purchased library route.
            return EpicLibrary + "?sort=PurchaseDate&sandboxId=" + Uri.EscapeDataString(catalog) +
                "&catalogItemId=" + Uri.EscapeDataString(item);
        }

        /// <summary>
        /// The games in the Epic Games Launcher's manifests (C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests, one
        /// small JSON file per install). Finished add-ons in the same folder contribute to the base game's estimate.
        /// Epic's Library has Uninstall in the game's menu.
        /// </summary>
        static List<InstalledApp> EpicGames(string manifests, string launcher)
        {
            var games = new List<InstalledApp>();
            var installs = new Dictionary<string, (string Id, InstalledApp Game)>(StringComparer.OrdinalIgnoreCase);
            var addOns = new Dictionary<string, (string Folder, string Parent, long Size)>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> files;
            string pending = Path.Combine(manifests, "Pending");
            try
            {
                files = Directory.GetFiles(manifests, "*.item");
                if (Directory.Exists(pending)) files = files.Concat(Directory.GetFiles(pending, "*.item"));
            }
            catch { return games; }
            foreach (string file in files)
            {
                try
                {
                    string json = File.ReadAllText(file);
                    string name = JsonText(json, "DisplayName"), folder = CleanPath(JsonText(json, "InstallLocation"));
                    string appName = JsonText(json, "AppName"), mainGame = JsonText(json, "MainGameAppName");
                    if (name.Length == 0 || folder.Length < 4 || !Directory.Exists(folder)) continue;
                    bool updating = Path.GetDirectoryName(file) == pending || Regex.IsMatch(json, "\"bIsIncompleteInstall\"\\s*:\\s*true");
                    // Epic moves the .item into Pending while patching an installed game. A previous completed
                    // manifest sits directly in .egstore; a fresh download has only the pending manifest.
                    if (updating && !File.Exists(Path.Combine(folder, ".egstore", Path.GetFileNameWithoutExtension(file) + ".manifest"))) continue;
                    var size = Regex.Match(json, "\"InstallSize\"\\s*:\\s*(\\d+)");
                    long.TryParse(size.Groups[1].Value, out long bytes);
                    if (updating) bytes = 0;   // the incoming version's size is not the installed size
                    if (mainGame.Length > 0 && !mainGame.Equals(appName, StringComparison.OrdinalIgnoreCase))
                    {
                        string key = folder + "|" + appName;
                        if (appName.Length > 0 && !addOns.ContainsKey(key)) addOns.Add(key, (folder, mainGame, bytes));
                        continue;
                    }
                    if (installs.ContainsKey(folder)) continue;
                    var game = Game(name, folder, "Epic Games Launcher");
                    game.UninstallString = launcher.Length == 0 ? "" : EpicLibraryLink(json);
                    game.UninstallInLauncher = true;
                    game.EstimatedBytes = bytes;
                    string program = JsonText(json, "LaunchExecutable");
                    if (program.Length > 0 && File.Exists(Path.Combine(folder, program))) game.DisplayIcon = Path.Combine(folder, program);
                    games.Add(game);
                    installs.Add(folder, (appName, game));
                }
                catch { }
            }
            foreach (var addon in addOns.Values)
            {
                if (!installs.TryGetValue(addon.Folder, out var parent) || !parent.Id.Equals(addon.Parent, StringComparison.OrdinalIgnoreCase)) continue;
                long basis = parent.Game.EstimatedBytes;
                parent.Game.EstimatedBytes = basis > 0 && addon.Size > 0 && addon.Size <= long.MaxValue - basis ? basis + addon.Size : 0;
            }
            return games;
        }

        /// <summary>A text value from a JSON file, by key (the keys read here are not used again deeper down).</summary>
        static string JsonText(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return "";
            try { return Regex.Unescape(m.Groups[1].Value); }
            catch { return m.Groups[1].Value; }
        }

        /// <summary>The executable registered for the launcher's links, quoted for a command line.</summary>
        static string LauncherExe(string scheme)
        {
            try
            {
                using (var k = Registry.ClassesRoot.OpenSubKey(scheme + @"\shell\open\command"))
                {
                    SplitCommand(k?.GetValue(null) as string ?? "", out string exe, out _);
                    return exe.Length > 0 && File.Exists(exe) ? "\"" + exe + "\"" : "";
                }
            }
            catch { return ""; }
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        internal static List<InstalledApp> EpicGamesForTest(string manifests, string launcher) => EpicGames(manifests, launcher);
        internal static void AddEpicGamesForTest(List<InstalledApp> list, List<InstalledApp> games) => AddEpicGames(list, games);
        internal static bool LooksLikeGameForTest(InstalledApp a) => LooksLikeGame(a);
#endif
    }
}
