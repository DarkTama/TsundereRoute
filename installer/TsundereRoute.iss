#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#ifndef NumericVersion
  #define NumericVersion "1.0.0.0"
#endif

#ifndef DistAppDir
  #define DistAppDir "..\dist\app"
#endif

#define AppName "TsundereRoute"
#define AppPublisher "DarkTama"
#define AppExeName "TsundereRoute.exe"
#define UIExeName "TsundereRoute.UI.exe"
#define TrayExeName "TsundereRoute.Tray.exe"
#define TrayAumid "TsundereRoute.Tray"

[Setup]
AppId={{8E6D4B7A-3C29-4F92-9A51-7D2F5E1C8A4B}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
SetupIconFile=TsundereRoute.ico
WizardImageFile=wizard-large-164.bmp,wizard-large-205.bmp,wizard-large-246.bmp,wizard-large-287.bmp,wizard-large-328.bmp,wizard-large-369.bmp,wizard-large-410.bmp,wizard-large-492.bmp
WizardSmallImageFile=wizard-small-55.bmp,wizard-small-110.bmp
UninstallDisplayIcon={app}\TsundereRoute.ico
UninstallDisplayName={#AppName}
Compression=lzma2/normal
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=TsundereRoute-Setup-{#AppVersion}
VersionInfoVersion={#NumericVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Installer
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#NumericVersion}
VersionInfoTextVersion={#AppVersion}
; The backend runs as a LocalSystem service, so it must stay in a folder that
; standard users cannot write to.
DisableDirPage=yes
UsePreviousAppDir=no
; The HKCU entry below only cleans up what earlier releases wrote.
UsedUserAreasWarning=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "privacy-en.txt"
Name: "id"; MessagesFile: "Indonesian.isl"; InfoBeforeFile: "privacy-id.txt"

[Messages]
en.FinishedLabel=Setup has finished installing [name] on your computer. The application may be launched by selecting the installed shortcuts.
id.FinishedLabel=Pemasangan [name] di komputer Anda telah selesai. Aplikasi dapat dijalankan melalui pintasan yang terpasang.
en.UninstalledAll=%1 was successfully removed from your computer.%n%nSettings in %LOCALAPPDATA%\TsundereRoute and logs in %ProgramData%\TsundereRoute were left in place.
id.UninstalledAll=%1 berhasil dihapus dari komputer Anda.%n%nPengaturan di %LOCALAPPDATA%\TsundereRoute dan log di %ProgramData%\TsundereRoute tetap disimpan.

[CustomMessages]
en.AutostartTask=Start TsundereRoute when I sign in
id.AutostartTask=Jalankan TsundereRoute saat saya masuk
en.ServiceFailed=The TsundereRoute Windows service could not be installed or started. Failover will not work until it runs. See %ProgramData%\TsundereRoute\logs.
id.ServiceFailed=Layanan Windows TsundereRoute gagal dipasang atau dijalankan. Failover tidak akan bekerja sampai layanannya berjalan. Lihat %ProgramData%\TsundereRoute\logs.

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#DistAppDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "TsundereRoute.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; The shortcuts start the tray (it opens the UI) and carry its AppUserModelID: Windows only shows
; toasts from an unpackaged app whose ID is on a Start Menu shortcut. Name and icon brand the toasts.
Name: "{group}\{#AppName}"; Filename: "{app}\tray\{#TrayExeName}"; Parameters: "--show"; IconFilename: "{app}\TsundereRoute.ico"; AppUserModelID: "{#TrayAumid}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\tray\{#TrayExeName}"; Parameters: "--show"; IconFilename: "{app}\TsundereRoute.ico"; Tasks: desktopicon; AppUserModelID: "{#TrayAumid}"

[Registry]
; Releases before the Windows service registered a tsundereroute:// handler.
Root: HKLM; Subkey: "Software\Classes\tsundereroute"; Flags: deletekey
Root: HKCU; Subkey: "Software\Classes\tsundereroute"; Flags: deletekey

[Run]
Filename: "{app}\tray\{#TrayExeName}"; Parameters: "--autostart register"; Tasks: autostart; Flags: runasoriginaluser runhidden waituntilterminated
Filename: "{app}\ui\{#UIExeName}"; Parameters: "--show"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; The in-app updater installs silently; bring the tray back (it restores the widget), not elevated.
Filename: "{app}\tray\{#TrayExeName}"; Parameters: "--tray"; Flags: nowait runasoriginaluser; Check: WizardSilent

[Code]
function IsProcessRunning(const ImageName: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  if Exec(
    ExpandConstant('{cmd}'),
    '/C tasklist /FI "IMAGENAME eq ' + ImageName + '" /NH | find /I "' + ImageName + '" >nul',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode
  ) then
    Result := (ResultCode = 0);
end;

procedure StopRunningInstances(const AppDir: String);
var
  BackendExe: String;
  TrayExe: String;
  ResultCode: Integer;
  Waited: Integer;
begin
  BackendExe := AddBackslash(AppDir) + '{#AppExeName}';

  if IsProcessRunning('{#AppExeName}') then
  begin
    if FileExists(BackendExe) then
      Exec(BackendExe, '-quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

    if IsProcessRunning('{#AppExeName}') then
    begin
      Exec('taskkill.exe', '/IM {#AppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(1500);
    end;

    if IsProcessRunning('{#AppExeName}') then
    begin
      Exec('taskkill.exe', '/F /IM {#AppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(500);
    end;
  end;

  // The tray goes first: it keeps the UI available, so it must not start one again.
  // "--quit" is the graceful way (it also closes the UI); then the usual escalation.
  TrayExe := AddBackslash(AppDir) + 'tray\{#TrayExeName}';
  if IsProcessRunning('{#TrayExeName}') then
  begin
    if FileExists(TrayExe) then
    begin
      Exec(TrayExe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      for Waited := 1 to 20 do
      begin
        if not IsProcessRunning('{#TrayExeName}') then
          Break;
        Sleep(500);
      end;
    end;

    if IsProcessRunning('{#TrayExeName}') then
    begin
      Exec('taskkill.exe', '/IM {#TrayExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(1000);
    end;

    if IsProcessRunning('{#TrayExeName}') then
    begin
      Exec('taskkill.exe', '/F /IM {#TrayExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(500);
    end;
  end;

  if IsProcessRunning('{#UIExeName}') then
  begin
    Exec('taskkill.exe', '/IM {#UIExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1000);

    if IsProcessRunning('{#UIExeName}') then
    begin
      Exec('taskkill.exe', '/F /IM {#UIExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(500);
    end;
  end;
end;

function RunQuiet(const FileName, Params: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // Both fail harmlessly when there is nothing to stop or remove.
  RunQuiet(ExpandConstant('{sys}\net.exe'), 'stop {#AppName}');
  RunQuiet(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN {#AppName} /F');
  StopRunningInstances(WizardDirValue);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  BackendExe: String;
begin
  if CurStep <> ssPostInstall then
    Exit;

  BackendExe := ExpandConstant('{app}\{#AppExeName}');
  if not (RunQuiet(BackendExe, '-service install') and RunQuiet(BackendExe, '-service start')) then
    SuppressibleMsgBox(CustomMessage('ServiceFailed'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then
    Exit;

  RunQuiet(ExpandConstant('{app}\{#AppExeName}'), '-service uninstall');
  StopRunningInstances(ExpandConstant('{app}'));
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', '{#AppName}');
end;
