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
ChangesAssociations=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "id"; MessagesFile: "Indonesian.isl"

[Messages]
en.FinishedLabel=Setup has finished installing [name] on your computer. The application may be launched by selecting the installed shortcuts.%n%nYour configuration and log files are stored in %LOCALAPPDATA%\TsundereRoute and are preserved if you uninstall later.
id.FinishedLabel=Pemasangan [name] di komputer Anda telah selesai. Aplikasi dapat dijalankan melalui pintasan yang terpasang.%n%nFile konfigurasi dan log Anda disimpan di %LOCALAPPDATA%\TsundereRoute dan tetap dipertahankan saat pencopotan.
en.UninstalledAll=%1 was successfully removed from your computer.%n%nYour configuration and log files in %LOCALAPPDATA%\TsundereRoute were left in place.
id.UninstalledAll=%1 berhasil dihapus dari komputer Anda.%n%nFile konfigurasi dan log Anda di %LOCALAPPDATA%\TsundereRoute tetap disimpan.

[CustomMessages]
en.AutostartTask=Start TsundereRoute when I sign in
id.AutostartTask=Jalankan TsundereRoute saat saya masuk

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#DistAppDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "TsundereRoute.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Parameters: "-show-ui"; IconFilename: "{app}\TsundereRoute.ico"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Parameters: "-show-ui"; IconFilename: "{app}\TsundereRoute.ico"; Tasks: desktopicon

[Registry]
Root: HKLM; Subkey: "Software\Classes\tsundereroute"; ValueType: string; ValueName: ""; ValueData: "URL:TsundereRoute Protocol"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\tsundereroute"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\tsundereroute\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" -action ""%1"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#AppExeName}"; Parameters: "-autostart on"; Tasks: autostart; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExeName}"; Parameters: "-show-ui"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#AppExeName}"; Parameters: "-autostart off"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveAutostart"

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
  ResultCode: Integer;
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

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  StopRunningInstances(WizardDirValue);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopRunningInstances(ExpandConstant('{app}'));
end;
