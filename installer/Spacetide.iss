; SpaceTide's installer, for Inno Setup 6 (https://jrsoftware.org/isinfo.php). build.ps1 -Package compiles it:
;
;   ISCC.exe /DSourceExe=<SpaceTide.exe> [/DAppVersion=1.2.0] [/DOutputDir=<folder>] [/DOutputName=<name>] Spacetide.iss
;
; Defines, all optional but SourceExe:
;   SourceExe    the program to install (src\Spacetide\bin\Release\SpaceTide.exe)
;   AppVersion   its version; by default the exe's own ProductVersion
;   AppName      the name people see: the Start menu, Apps & Features, the wizard. Default "SpaceTide"
;   OutputDir    where the installer goes; default dist\ of this checkout
;   OutputName   its file name without .exe; default SpaceTide-<version>-setup
;
; It installs for every user of the PC into Program Files\SpaceTide, asking for administrator rights once: the
; program, its license, a Start menu shortcut, a desktop shortcut if asked for, and an uninstaller that Apps & Features
; lists. Settings and scans stay where the app keeps them, each user's own (%LOCALAPPDATA%\SpaceTide), so an update or
; an uninstall leaves them alone. Paths are worked out from this file's own folder, so another script may #include it.
;
; Why Program Files: SpaceTide asks for administrator rights itself (Fast scan reads the drive directly). In a folder
; of the user's own, anything running as that user could replace SpaceTide.exe and be given those rights by the
; prompt the user is used to approving. Only administrators can change Program Files.

#ifndef SourceExe
  #error Name the program to install: /DSourceExe=<path to SpaceTide.exe>
#endif
#if !FileExists(SourceExe)
  #error The program to install is not there: SourceExe
#endif
#ifndef AppVersion
  #define AppVersion GetStringFileInfo(SourceExe, PRODUCT_VERSION)
#endif
#ifndef AppName
  #define AppName "SpaceTide"
#endif
; this checkout: the folder above this file's own (__DIR__ when it is included, SourcePath when it is compiled itself)
#if __DIR__ == ""
  #define Root RemoveBackslash(SourcePath) + "\.."
#else
  #define Root __DIR__ + "\.."
#endif
#ifndef OutputDir
  #define OutputDir Root + "\dist"
#endif
#ifndef OutputName
  #define OutputName "SpaceTide-" + AppVersion + "-setup"
#endif
; One id for every install of the app, whatever its name or version, so a new installer updates the one there in
; place - one entry in Apps & Features - instead of putting a second copy beside it. Never change it.
#define AppId "{{3AEE565C-8EE6-4325-B6E8-6DBB9F450150}"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Zitah LLC
AppPublisherURL=https://www.spacetide.app
AppSupportURL=https://www.spacetide.app
AppUpdatesURL=https://www.spacetide.app
AppCopyright=Copyright (c) 2026 Zitah LLC. FSL-1.1-MIT License.
VersionInfoVersion={#GetVersionNumbersString(SourceExe)}
VersionInfoProductName={#AppName}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
; for every user, in the folder only administrators can change: the 64-bit Program Files on 64-bit Windows
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={autopf}\SpaceTide
DisableProgramGroupPage=yes
LicenseFile={#Root}\LICENSE.md
SetupIconFile={#Root}\src\Spacetide\Assets\app.ico
UninstallDisplayIcon={app}\SpaceTide.exe
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename={#OutputName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; a copy that is running is asked to close before its file is replaced, and is not started again unasked
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "SpaceTide.exe"; Flags: ignoreversion
Source: "{#Root}\LICENSE.md"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#Root}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\SpaceTide.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\SpaceTide.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SpaceTide.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeSetup: Boolean;
var
  Entry, Installed, Uninstaller: String;
  ErrorCode: Integer;
begin
  Result := True;
  if WizardSilent then Exit;

  Entry := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#AppId}') + '_is1';
  if not RegQueryStringValue(HKA, Entry, 'DisplayName', Installed) then Exit;
  if CompareText(Installed, '{#AppName}') <> 0 then Exit;
  if not RegQueryStringValue(HKA, Entry, 'UninstallString', Uninstaller) then Exit;
  Uninstaller := RemoveQuotes(Uninstaller);
  if not FileExists(Uninstaller) then Exit;

  case TaskDialogMsgBox('{#AppName} is already installed',
    'You can reinstall it or remove it. Your settings and saved scans stay on this PC.',
    mbConfirmation, MB_YESNOCANCEL, ['&Reinstall', '&Uninstall'], 0) of
    IDYES: Result := True;
    IDNO:
      begin
        Result := False;
        if not Exec(Uninstaller, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode) then
          MsgBox('Setup could not start the uninstaller. ' + SysErrorMessage(ErrorCode), mbError, MB_OK);
      end;
    else Result := False;
  end;
end;

// The shortcuts' name is kept with the install. An install over one made under another name (an earlier name of
// the app, say) removes the old shortcuts, so the Start menu and the desktop are left with this one's only.
procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'ShortcutName', '{#AppName}');
end;

// Installers before this one put the app in the signed-in user's own folders (%LOCALAPPDATA%\Programs\SpaceTide).
// Such a copy is uninstalled first, quietly, so one copy is left - in Program Files - with one entry in Apps & Features
// and one set of shortcuts. Its settings and scans stay: they were never in its folder.
procedure RemoveUserCopy;
var
  Uninstaller: String;
  ErrorCode: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#AppId}') + '_is1',
    'UninstallString', Uninstaller) then Exit;
  Uninstaller := RemoveQuotes(Uninstaller);
  if not FileExists(Uninstaller) then Exit;
  Log('Removing the copy installed for this user alone: ' + Uninstaller);
  if not Exec(Uninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ErrorCode) then
    Log('It could not be started: ' + SysErrorMessage(ErrorCode))
  else if ErrorCode <> 0 then
    Log('It ended with code ' + IntToStr(ErrorCode));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Old: String;
begin
  if CurStep <> ssInstall then Exit;
  RemoveUserCopy;
  Old := GetPreviousData('ShortcutName', '');
  if (Old = '') or (CompareText(Old, '{#AppName}') = 0) or (Pos('\', Old) > 0) or (Pos('/', Old) > 0) or (Pos(':', Old) > 0) then Exit;
  DeleteFile(ExpandConstant('{autoprograms}\') + Old + '.lnk');
  DeleteFile(ExpandConstant('{autodesktop}\') + Old + '.lnk');
end;

// What the app itself may have added to the user's registry, from its Settings: the start with Windows, the
// background helper's start, and "Analyze with SpaceTide" in File Explorer's menu. They go with the uninstall when
// they start this copy, and are left alone when they start another one, such as a portable copy elsewhere.
function StartsThisCopy(Command: String): Boolean;
begin
  Result := Pos(Lowercase(ExpandConstant('{app}\SpaceTide.exe')), Lowercase(Command)) > 0;
end;

procedure RemoveStart(Name: String);
var
  Command: String;
begin
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', Name, Command) and StartsThisCopy(Command) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', Name);
end;

procedure RemoveMenu(Key: String);
var
  Command: String;
begin
  if RegQueryStringValue(HKCU, Key + '\command', '', Command) and StartsThisCopy(Command) then
    RegDeleteKeyIncludingSubkeys(HKCU, Key);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then Exit;
  RemoveStart('Spacetide');
  RemoveStart('SpacetideFollower');
  RemoveMenu('Software\Classes\AllFilesystemObjects\shell\SpaceTide.Copy');
  RemoveMenu('Software\Classes\AllFilesystemObjects\shell\SpaceTide.Move');
  RemoveMenu('Software\Classes\Directory\shell\Spacetide');
  RemoveMenu('Software\Classes\Drive\shell\Spacetide');
  RemoveMenu('Software\Classes\Directory\Background\shell\Spacetide');
end;
