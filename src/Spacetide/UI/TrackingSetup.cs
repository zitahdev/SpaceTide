using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.UI
{
    // Overview and Drive health offer the same per-volume setup.
    internal static class TrackingSetup
    {
        static readonly HashSet<char> Pending = new HashSet<char>();

        internal static bool IsPending(char letter) => Pending.Contains(letter);
        internal static int Revision { get; private set; }

        internal static bool Offered(VolumeInfo drive, bool useJournal) => drive.IsLocal && drive.IsNtfs &&
            (drive.JournalActive == false || (drive.JournalActive == true && !useJournal));

        // A confirmed attempt should be followed by a fresh reading, even if the drive disappeared during UAC.
        internal static async Task<bool> Run(MainWindow main, FrameworkElement page, VolumeInfo drive, Action started)
        {
            bool appNeedsSetup = !Settings.Current.JournalRefresh;
            if (IsPending(drive.Letter) || !Offered(drive, Settings.Current.JournalRefresh)) return false;
            bool driveNeedsSetup = drive.JournalActive == false;
            // Windows would make the record of changes in the drive's free space, where Recover is looking for deleted files
            if (driveNeedsSetup && AppData.IsHeld(drive.Root))
            {
                Dialogs.Info(main, "Recover is searching " + drive.Letter + ":",
                    Words.Get("Change tracking takes room in the drive's free space, where the deleted files are. Turn it on after you leave Recover."));
                return false;
            }
            if (!Dialogs.ConfirmTracking(main, drive.Letter, driveNeedsSetup, appNeedsSetup)) return false;
            Pending.Add(drive.Letter);
            try
            {
                started();
                if (driveNeedsSetup)
                {
                    using var loading = Loading.Begin(page, Words.Get("Setting up change tracking"));
                    int error = await Task.Run(() => UsnJournal.EnableTracking(drive.Letter, drive.JournalVolumeName));
                    if (error == UsnJournal.Cancelled) return true;
                    if (error != 0) throw new Win32Exception(error);
                }
                if (appNeedsSetup)
                {
                    Settings.Current.JournalRefresh = true;
                    Settings.Current.Save();
                }
                main.Toast($"Faster rescans enabled. Scan {drive.Letter}: once to start tracking changes in your results.");
            }
            catch (Exception ex) { Dialogs.Error(main, $"Couldn’t enable faster rescans on {drive.Letter}:", ex.Message); }
            finally { Pending.Remove(drive.Letter); Revision++; }
            return true;
        }
    }
}
