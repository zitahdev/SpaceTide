using System;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        FrameworkElement TrayChoice() => Row("Keep running in the system tray",
            "Keep tasks running after the window closes and enable disk space alerts. Reopen from the icon by the clock.",
            Toggle(S.TrayMode, v =>
            {
                S.TrayMode = v;
                S.TrayAsked = true;   // chosen here: the first close does not ask
                if (!v) S.StartInTray = false;
                BackgroundTasks.Apply();
                Dispatcher.BeginInvoke(new Action(Build));   // the rows that depend on it
            }));

        FrameworkElement SignInChoice() => Row("Start in the tray at sign-in",
            "Open SpaceTide with Windows using standard permissions. Scheduled scans can run before you open the window.",
            Toggle(S.StartInTray, v =>
            {
                S.StartInTray = v;
                if (v && !S.TrayMode)
                {
                    S.TrayMode = S.TrayAsked = true;
                    Dispatcher.BeginInvoke(new Action(Build));
                }
                BackgroundTasks.Apply();
            }));

        /// <summary>General: what happens at startup, work in the background and the notification area, File
        /// Explorer's shortcut, and putting every preference back as it was at first.</summary>
        void AddGeneral(Panel page)
        {
            var languages = new (string Label, string Code)[Words.Languages.Length + 1];
            languages[0] = (Words.Get("Use Windows display language"), "");
            Array.Copy(Words.Languages, 0, languages, 1, Words.Languages.Length);
            page.Children.Add(Section("IcCog", "Language",
                Row("Display language", "Restart SpaceTide to use the new language.",
                    Picker.Of("", "settings-language", S.DisplayLanguage, code =>
                    {
                        S.DisplayLanguage = code;
                        S.Save();
                    }, languages))));

            page.Children.Add(Section("IcPlay", "Startup and File Explorer",
                Row("Save and reopen scans", "Keep results on this PC and open the last scan at startup.",
                    Toggle(S.ReopenLastScan, v =>
                    {
                        S.ReopenLastScan = v;
                        Dispatcher.BeginInvoke(new Action(Build));
                    })),
                !S.ReopenLastScan ? null : Row("Refresh on startup",
                    "Check the last scan for changes when SpaceTide opens. Press F5 to refresh at any time.",
                    Toggle(S.UpdateAtStart != StartUpdate.Off, v =>
                    {
                        S.UpdateAtStart = v ? StartUpdate.Background : StartUpdate.Off;
                        Dispatcher.BeginInvoke(new Action(Build));
                    })),
                !S.ReopenLastScan || S.UpdateAtStart == StartUpdate.Off ? null : Row("Show startup scan progress",
                    "Show progress during startup refresh. Turn this off to browse saved results while they update.",
                    Toggle(S.UpdateAtStart == StartUpdate.Visible, v => S.UpdateAtStart = v ? StartUpdate.Visible : StartUpdate.Background)),
                Row("Start as administrator", "Ask Windows for permission at every launch, so Fast scan is ready without a restart.",
                    Toggle(S.AlwaysAdmin, v => S.AlwaysAdmin = v)),
                Row("Fast scan reminder", "If Fast scan is unavailable at startup, offer to restart as administrator or enable it.",
                    Toggle(!S.HideAdminNotice, v => { S.HideAdminNotice = !v; _main.RefreshStartupReminder(); })),
                Row("File Explorer shortcut", "Add a scan command to the right-click menu for folders and drives in your Windows account.",
                    Toggle(_shellShortcut = ShellIntegration.IsEnabled, v =>
                    {
                        string problem = ShellIntegration.SetEnabled(v);
                        if (problem != null) { _main.Toast(problem); Dispatcher.BeginInvoke(new Action(Build)); }
                    })),
                Row("Copy and move in File Explorer", "Add Copy with SpaceTide and Move with SpaceTide for one file or folder. On Windows 11, choose Show more options.",
                    Toggle(_transferShortcuts = ShellIntegration.TransfersEnabled, v =>
                    {
                        string problem = ShellIntegration.SetTransfers(v);
                        if (problem != null) { _main.Toast(problem); Dispatcher.BeginInvoke(new Action(Build)); }
                    }))));

            page.Children.Add(Section("IcClock", "Background work",
                Row("Task scheduling", "Run independent tasks together or one at a time. File changes always run one at a time.",
                    Choice("workmode", S.OneJobAtATime, v =>
                    {
                        S.OneJobAtATime = v;
                        _main.ApplyWorkMode();
                    }, (Words.Get("Parallel tasks"), false), (Words.Get("Queued tasks"), true))),
                TrayChoice(),
                !S.TrayMode ? null : SignInChoice(),
                !S.TrayMode ? null : Row("Disk space alerts",
                    "Warn about low space only, or also when used space grows by this much between checks.",
                    Choice("alert", S.AlertGB, v => S.AlertGB = v, (Words.Get("Low space only"), 0), ("1 GB", 1), ("5 GB", 5), ("20 GB", 20))),
                !S.TrayMode ? null : Row("Low space warning",
                    "Warn when a drive drops below this much free space. The warning only repeats after space recovers.",
                    Choice("low-space", S.LowSpacePercent, v => S.LowSpacePercent = v,
                        ("5%", 5), ("10%", 10), ("15%", 15), ("20%", 20)))));

            var reset = V.Button(Words.Get("Restore defaults"), (s, e) => RestoreDefaults());
            page.Children.Add(Section("IcUndo", "Reset",
                Row("Restore default settings", "Keep the ignore list, saved locations, results, history, searches, chart presets and the File Explorer shortcut.", reset)));
        }

        void RestoreDefaults()
        {
            if (!Dialogs.Confirm(Window.GetWindow(this), Words.Get("Restore default settings?"), Words.Get("Reset app preferences, including the theme, scan schedule and run mode. The ignore list, saved locations, results, search history, chart presets and the File Explorer shortcut are kept."), Words.Get("Restore defaults"))) return;
            if (S.FollowChanges)
            {
                string problem = JournalFollower.SetEnabled(false);
                if (problem != null) { _main.Toast(problem); return; }
            }
            var explore = _main.GetView<ExploreView>("explore");
            explore.SetHideEmptyFolders(false);   // the folder list made again, with them
            bool wasClassic = S.UseClassicLayout;
            Settings.Reset();
            IconThemes.Apply(S.Icons);
            _main.ApplySidebarColors();
            _main.RefreshStartupReminder();
            _main.ApplyTaskAnimation();
            BackgroundTasks.Apply();
            _main.ApplyWorkMode();
            bool recolor = Theme.Apply(S.Theme);
            if (wasClassic) _main.ApplyLayout(redraw: !recolor);
            if (recolor) _main.Recolor();
            _main.ApplyMemoryUse();
            _main.ApplyScale();
            _main.SetSidebarWidth(S.SidebarWidth);
            _main.ApplySimple();
            AppState.I.SetMetric(SizeMetric.OnDisk);
            explore.ResetDisplay();   // the treemap's light too
            ShareBars.Repaint(explore);
            ExploreScope.I.FiltersChanged();
            AppState.I.NotifyDataChanged();
            Build();
            _main.Toast(Words.Get("Settings restored to their defaults"));
        }
    }
}
