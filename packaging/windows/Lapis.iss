; Lapis launcher installer (Inno Setup 6). Build it with packaging/windows/build-installer.ps1, which publishes the
; launcher and passes the defines below; by hand:
;   ISCC.exe /DAppVersion=0.2.0 /DNumericVersion=0.2.0.0 /DSourceDir=<publish folder> /DOutputDir=<folder> Lapis.iss
;
; Upgrades in place: the AppId never changes, so every later installer replaces this one's files and keeps its single
; Installed Apps entry and install folder. Per user by default ({autopf} is %LocalAppData%\Programs without admin
; rights), so updates run with no UAC prompt; /ALLUSERS (or the dialog) installs for everyone instead.
;
; Data isolation: this installer only ever writes into {app}. The launcher's data folder (%LocalAppData%\Lapis:
; records.db, lapis.db, LANCommander.db, SaveBackups\, settings, logs), stock LANCommander's %LocalAppData%\LANCommander,
; LANCOMMANDER_DATA_DIR and game folders are never written, never removed on upgrade and never removed on uninstall.
; Neither can be chosen as the install folder.
;
; Lapis's updater (Lapis.Launcher/Custom/Updates/) runs it with
;   /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /RESTARTAPPLICATIONS /relaunch=1
; and exits; /relaunch=1 starts the updated launcher when setup is done.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef NumericVersion
  #define NumericVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<the launcher's win-x64 publish folder>
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\installer"
#endif
#ifndef OutputName
  #define OutputName "Lapis-Setup-" + AppVersion + "-win-x64"
#endif

#define AppName "Lapis"
#define AppExeName "Lapis.Launcher.exe"
; LapisBrand.AppUserModelId, so the Start menu shortcut groups with the running launcher and its notifications
#define AppUserModelId "Lapis.Launcher"
#define RepositoryUrl "https://github.com/omgitsyasir/Lapis"

[Setup]
; Never change this: it's how Windows knows a new installer is an upgrade of this app
AppId={{A7B31D91-6391-4C93-99CA-C71C41256DC3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#RepositoryUrl}
AppSupportURL={#RepositoryUrl}/issues
AppUpdatesURL={#RepositoryUrl}/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductVersion={#NumericVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup

DefaultDirName={autopf}\{#AppName}
DisableDirPage=auto
UsePreviousAppDir=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableReadyPage=yes

PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; Close running launchers (Restart Manager) before replacing files, and start them again afterwards
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=yes

OutputDir={#OutputDir}
OutputBaseFilename={#OutputName}
SetupIconFile=..\..\Lapis.Launcher\Custom\Assets\lapis.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; The bundled binaries (Interposer, packaging worker) are the installer's own, so an upgrade leaves no stale ones.
; Only this folder: nothing else under {app} is deleted, and nothing outside it.
Type: filesandordirs; Name: "{app}\Data\Libraries"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; AppUserModelID: "{#AppUserModelId}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; AppUserModelID: "{#AppUserModelId}"; Tasks: desktopicon

[Registry]
; lapis:// links (lapis://game/{id}, /play, /join) open this install. HKA is HKCU for the per-user default and HKLM for
; /ALLUSERS; the launcher re-registers the same keys itself on startup, so a moved install heals. Removed on uninstall.
Root: HKA; Subkey: "Software\Classes\lapis"; ValueType: string; ValueData: "URL:Lapis"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\lapis"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\lapis\DefaultIcon"; ValueType: string; ValueData: """{app}\{#AppExeName}"",0"
Root: HKA; Subkey: "Software\Classes\lapis\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExeName}"" ""%1"""

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; The updater's silent upgrade: start the new launcher (the old one exited before setup replaced it)
Filename: "{app}\{#AppExeName}"; Flags: nowait; Check: ShouldRelaunch

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

function NormalizeDir(const Dir: String): String;
begin
  Result := Lowercase(AddBackslash(ExpandFileName(Dir)));
end;

{ True when Dir is, or is inside, Lapis's or stock LANCommander's data folder (or LANCOMMANDER_DATA_DIR) }
function IsDataFolder(const Dir: String): Boolean;
var
  Target, Candidate: String;
  Candidates: TArrayOfString;
  I: Integer;
begin
  Result := False;
  Target := NormalizeDir(Dir);

  SetArrayLength(Candidates, 3);
  Candidates[0] := ExpandConstant('{localappdata}\Lapis');
  Candidates[1] := ExpandConstant('{localappdata}\LANCommander');
  Candidates[2] := GetEnv('LANCOMMANDER_DATA_DIR');

  for I := 0 to GetArrayLength(Candidates) - 1 do
  begin
    if Candidates[I] <> '' then
    begin
      Candidate := NormalizeDir(Candidates[I]);
      if Pos(Candidate, Target) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function DataFolderMessage: String;
begin
  Result := 'Lapis can''t be installed into a launcher data folder (' + ExpandConstant('{localappdata}') +
    '\Lapis or \LANCommander), where your game records, saves and settings live. Choose another folder.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and IsDataFolder(WizardDirValue) then
  begin
    MsgBox(DataFolderMessage, mbError, MB_OK);
    Result := False;
  end;
end;

{ Also covers /DIR= on a silent install, where the folder page never shows }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if IsDataFolder(ExpandConstant('{app}')) then
    Result := DataFolderMessage;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { Only the program is removed. Say where the player's data stays, unless uninstalling silently. }
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    MsgBox('Lapis was removed. Your game records, save backups, settings and games were kept:' + #13#10 + #13#10 +
      ExpandConstant('{localappdata}') + '\Lapis' + #13#10 + #13#10 +
      'Delete that folder yourself if you no longer want them. Installing Lapis again picks them up.',
      mbInformation, MB_OK);
end;
