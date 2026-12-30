; The installer for people without the .NET SDK. The release workflow builds it; see README.md, "Making a release".
; It installs to the same place as install.ps1, so either one updates the other, and the Copilot key helper finds it.
; Needs /DVersion=1.2.3 /DArch=x64|arm64 /DFiles=<folder with the published launcher>
; /DKey=<folder that copilot-key.ps1 -Release wrote to>
#ifndef Name
  #define Name "N1XLaunch Dev"
#endif
#define Id StringChange(Name, " ", "")
; Tests change these, and Name, to stay away from an installed helper and from the administrator prompt.
#ifndef KeyPackage
  #define KeyPackage "N1XLaunchDev"
#endif
#ifndef KeyVerb
  #define KeyVerb "runas"
#endif
#define ReadLine(str File) Local[0] = FileOpen(File), Local[1] = FileRead(Local[0]), FileClose(Local[0]), Local[1]
#define Dir "{localappdata}\Programs\" + Id
#define NumericVersion Pos("-", Version) > 0 ? Copy(Version, 1, Pos("-", Version) - 1) : Version

[Setup]
AppId={#Id}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher=RevoltOfTheAtoms
AppPublisherURL=https://github.com/RevoltOfTheAtoms/N1XLAUNCH
VersionInfoVersion={#NumericVersion}
; x64os rather than x64compatible: ARM64 PCs should get the ARM64 installer.
#if Arch == "x64"
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#else
ArchitecturesAllowed={#Arch}
ArchitecturesInstallIn64BitMode={#Arch}
#endif
PrivilegesRequired=lowest
DefaultDirName={#Dir}
DisableDirPage=yes
DisableProgramGroupPage=yes
; Every update would ask for administrator approval again if it remembered the Copilot key box.
UsePreviousTasks=no
; The [Code] section closes the launcher.
CloseApplications=no
UninstallDisplayIcon={app}\N1XLaunch.exe
SetupIconFile=..\src\app.ico
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename={#Id}-{#Version}-{#Arch}-setup

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Key}\N1XLaunchKey.msix"; Flags: dontcopy

[Icons]
Name: "{userprograms}\{#Name}"; Filename: "{app}\N1XLaunch.exe"; WorkingDir: "{app}"
Name: "{userprograms}\Uninstall {#Name}"; Filename: "{uninstallexe}"

[Tasks]
; Only asked the first time. An update keeps the choice made with the switch in the launcher.
Name: signin; Description: "Open when I sign in"; Check: IsNew
Name: copilotkey; Description: "Set up the Copilot key (asks for administrator approval, to trust the helper's certificate)"; Flags: unchecked

[Run]
Filename: "{app}\N1XLaunch.exe"; Parameters: "--signin on"; Tasks: signin; Flags: runhidden
Filename: "{app}\N1XLaunch.exe"; Description: "Open {#Name}"; Flags: nowait postinstall skipifsilent
Filename: "ms-settings:personalization-textinput-copilot-hardwarekey"; Description: "Choose {#Name} for the Copilot key in Settings"; Check: KeyReady; Flags: shellexec nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\N1XLaunch.exe"; Parameters: "--signin off"; Flags: runhidden; RunOnceId: "signin"

[UninstallDelete]
; install.ps1 adds files that the installer does not know.
Type: files; Name: "{app}\N1XLaunch.*"
Type: filesandordirs; Name: "{app}\uninstall"

[Code]
var New, KeyDone: Boolean;

function InitializeSetup: Boolean;
begin
  New := not FileExists(ExpandConstant('{#Dir}\N1XLaunch.exe'));
  Result := True;
end;

function IsNew: Boolean;
begin
  Result := New;
end;

function KeyReady: Boolean;
begin
  Result := KeyDone;
end;

function PowerShell: String;
begin
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

{ The whole command, with the certificate in it, is part of this installer. A file could be swapped by another
  program while Windows asks for approval. }
function AsAdministrator(Encoded: String; var Code: Integer): Boolean;
begin
  Result := ShellExec('{#KeyVerb}', PowerShell, '-NoProfile -NonInteractive -EncodedCommand ' + Encoded, '', SW_HIDE, ewWaitUntilTerminated, Code)
    and (Code = 0);
end;

{ Ends with the Windows error code when the command fails. }
function AsUser(Command: String; var Code: Integer): Boolean;
begin
  Result := Exec(PowerShell, '-NoProfile -NonInteractive -Command "$ErrorActionPreference = ''Stop''; try { ' + Command +
    ' } catch { $e = $_.Exception.GetBaseException().HResult; if ($e -eq 0) { $e = 1 }; exit $e }"', '', SW_HIDE, ewWaitUntilTerminated, Code)
    and (Code = 0);
end;

function Quoted(Path: String): String;
begin
  StringChangeEx(Path, '''', '''''', True);
  Result := '''' + Path + '''';
end;

procedure InstallKey;
var Code: Integer;
begin
  ExtractTemporaryFile('N1XLaunchKey.msix');
  KeyDone := AsAdministrator('{#ReadLine(Key + "\trust.txt")}', Code) and
    AsUser('Get-AppxPackage {#KeyPackage} | Remove-AppxPackage; Add-AppxPackage -Path ' + Quoted(ExpandConstant('{tmp}\N1XLaunchKey.msix')), Code);
  if not KeyDone then
  begin
    Log(Format('Copilot key helper failed: %d', [Code]));
    SuppressibleMsgBox('The Copilot key was not set up: ' + SysErrorMessage(Code) + #13#10#13#10 +
      'The launcher itself is installed. Run this installer again to retry.', mbError, MB_OK, IDOK);
  end;
end;

{ Also asks for approval, but only when the certificate is there. }
procedure RemoveKey;
var Code: Integer;
begin
  AsUser('Get-AppxPackage {#KeyPackage} | Remove-AppxPackage', Code);
  AsUser('if (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Subject -eq ''CN={#KeyPackage}'') { exit 10 }', Code);
  if Code = 10 then AsAdministrator('{#ReadLine(Key + "\untrust.txt")}', Code);
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if (Step = ssPostInstall) and WizardIsTaskSelected('copilotkey') then InstallKey;
end;

{ Only the installed copy, not one that runs from another folder. Tools it started keep running. }
procedure CloseLauncher;
var Code: Integer; Path: String;
begin
  Path := ExpandConstant('{app}\N1XLaunch.exe');
  if not FileExists(Path) then exit;
  AsUser('Get-Process N1XLaunch -ErrorAction SilentlyContinue | Where-Object Path -eq ' + Quoted(Path) +
    ' | ForEach-Object { Stop-Process $_ -Force; $_.WaitForExit(5000) }', Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseLauncher;
  Result := '';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then
  begin
    CloseLauncher;
    RemoveKey;
  end;
end;
