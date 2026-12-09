; AgentBar for Windows: per-user installer (Inno Setup 6.3 or later).
;
; Compiled by build.ps1 after the portable zip, from the same publish folder:
;
;   ISCC.exe /DArch=x64 /DAppVersion=0.1.0 /DSourceDir=..\publish /O..\publish installer\AgentBar.iss
;
; -> publish\AgentBar-Setup-x64.exe (or -arm64). It installs exactly what the zip holds
; (AgentBar.exe, hooks\, mods\, CHANGELOG.md) into %LOCALAPPDATA%\Programs\AgentBar,
; per user and without elevation, so the in-app updater can copy a new release over it
; the same way it does over an unzipped copy.

#ifndef Arch
  #define Arch "x64"
#endif
#if Arch != "x64" && Arch != "arm64"
  #error Arch must be x64 or arm64
#endif
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

#define AppName "AgentBar"
#define AppExe "AgentBar.exe"
; The same key and value name as the app's own Start at login setting (Stores\Autostart.cs):
; the setting reads it as on, and the two never write two entries.
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
; Fixed for every version and both architectures: an install of one replaces the other.
AppId={{6F0B7C1E-3A52-4D8E-9C41-2B7E5A9D0F63}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Michal Strnadel
AppPublisherURL=https://github.com/michalstrnadel/AgentBar-Windows
AppSupportURL=https://github.com/michalstrnadel/AgentBar-Windows/issues
AppUpdatesURL=https://github.com/michalstrnadel/AgentBar-Windows/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoProductTextVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableReadyPage=yes
OutputBaseFilename=AgentBar-Setup-{#Arch}
SetupIconFile=AgentBar.ico
UninstallDisplayIcon={uninstallexe}
UninstallDisplayName={#AppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.18362
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; AgentBar is stopped in PrepareToInstall; the Restart Manager is only the fallback.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startatlogin"; Description: "Start AgentBar when I sign in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\hooks\*"; DestDir: "{app}\hooks"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\mods\*"; DestDir: "{app}\mods"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; The exe carries no icon of its own; the uninstaller carries SetupIconFile's.
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{uninstallexe}"; Tasks: desktopicon

[Registry]
; Written as the app writes it: the quoted path of the exe.
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"""; Tasks: startatlogin

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; A silent upgrade (winget) stopped a running AgentBar: start it again, without a window.
Filename: "{app}\{#AppExe}"; Parameters: "--background"; Flags: nowait; Check: RestartAfterSilentInstall

[UninstallDelete]
; The in-app updater may have added files the installer never listed.
Type: filesandordirs; Name: "{app}\hooks"
Type: filesandordirs; Name: "{app}\mods"
Type: dirifempty; Name: "{app}"

[Code]
var
  WasRunning: Boolean;

function AgentBarRunning(): Boolean;
var
  Code: Integer;
begin
  { find exits 0 when tasklist listed the image. }
  Result := Exec(ExpandConstant('{cmd}'),
    '/d /c tasklist /FI "IMAGENAME eq {#AppExe}" /NH 2>nul | find /I "{#AppExe}" >nul',
    '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

{ Stops this user's AgentBar. The lid watcher (AgentBar.exe --agentbar-lid-watch) is
  spared: it puts the lid-close action back by itself once the app is gone and then
  exits, and killing it would leave a laptop that stays up with the lid closed. It is
  forced only if it is still there after 20 seconds. }
procedure StopAgentBar();
var
  Code, I: Integer;
begin
  if not AgentBarRunning() then exit;
  WasRunning := True;
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' +
    'Get-CimInstance Win32_Process -Filter ''Name=''''{#AppExe}'''''' | ' +
    'Where-Object { $_.CommandLine -notlike ''*--agentbar-lid-watch*'' } | ' +
    'ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 40 do
  begin
    if not AgentBarRunning() then exit;
    Sleep(500);
  end;
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopAgentBar();
  Result := '';
end;

function RestartAfterSilentInstall(): Boolean;
begin
  Result := WasRunning and WizardSilent();
end;

function InitializeUninstall(): Boolean;
begin
  Result := SuppressibleMsgBox(
    'Before you uninstall, turn each agent off in AgentBar''s Settings > Agents. ' +
    'That removes AgentBar''s hooks from the agents'' own config files; the uninstaller ' +
    'does not edit them.' + #13#10#13#10 + 'Uninstall AgentBar now?',
    mbConfirmation, MB_YESNO, IDYES) = IDYES;
  if Result then StopAgentBar();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep <> usPostUninstall then exit;
  { What the app registered for itself: Start at login, the agentbar:// link handler,
    the notification identity. }
  RegDeleteValue(HKCU, '{#RunKey}', '{#AppName}');
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\agentbar');
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\AppUserModelId\{#AppName}');

  Data := ExpandConstant('{%USERPROFILE}\.agentbar');
  if DirExists(Data) and (SuppressibleMsgBox(
      'Also delete your AgentBar data in ' + Data + '?' + #13#10#13#10 +
      'It holds your settings, rules, the decision ledger and history, and the hook ' +
      'scripts the agents run. Keep it if you plan to install AgentBar again, or if ' +
      'any agent still has AgentBar''s hooks wired.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    DelTree(Data, True, True, True);
end;
