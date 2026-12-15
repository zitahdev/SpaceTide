using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Interop;
using Spacetide.Core;
using Spacetide.Core.Drives;

namespace Spacetide.UI.Views
{
    public partial class HomeView
    {
        async Task EjectDrive(VolumeInfo drive)
        {
            if (_ejecting || drive.Eject == null) return;
            var affected = _drives.Where(v => drive.Eject.SameDevice(v.Eject)).ToList();
            string volumes = string.Join(", ", affected.Select(v => v.DisplayName));
            if (_main.ScanningDrives(affected))
            {
                Dialogs.Info(_main, Words.Get("Scan in progress"), "Finish or stop the scan on " + volumes + " before ejecting.");
                return;
            }
            bool media = drive.Eject.DeviceId == null;
            string effect = media ? "Windows will eject the media from its reader." : "Windows will disconnect the device and its volumes.";
            if (!Dialogs.Confirm(_main, "Eject " + drive.DisplayName + "?",
                "Finish any transfers and close open files. " + effect + "\n\n" + volumes, Words.Get("Eject"))) return;

            _ejecting = true;
            RefreshDriveCards();
            using var loading = Loading.Begin(this, "Ejecting " + drive.DisplayName);
            try
            {
                // A letter can belong to a different disk by the time the confirmation closes.
                string error = await Task.Run(() =>
                {
                    var current = VolumeInfo.GetAll().Find(v => v.Letter == drive.Letter);
                    if (current != null) DriveReader.FindEjectTargets(new List<VolumeInfo> { current });
                    if (!drive.Eject.Matches(current?.Eject)) return "The drive was disconnected or replaced.";
                    return current.Eject.DeviceId == null ? null : DriveReader.RequestDeviceEject(current.Eject.DeviceId);
                });
                if (error == null && media)
                    error = ShellOps.RequestMediaEject(drive, new WindowInteropHelper(_main).Handle);
                if (error != null) Dialogs.Error(_main, "Could not eject " + drive.DisplayName, error);
                else _main.Toast(media ? Words.Get("Eject requested. Wait for Windows to confirm you can remove the media.")
                    : "Safe to remove " + drive.DisplayName);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Dialogs.Error(_main, "Could not eject " + drive.DisplayName, ex.Message);
            }
            finally
            {
                _ejecting = false;
                DrivesChanged();
            }
        }
    }
}
