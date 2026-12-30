; The installer for people without the .NET SDK. The release workflow builds it; see README.md, "Making a release".
; It installs to the same place as install.ps1, so either one updates the other, and the Copilot key helper finds it.
; Needs /DVersion=1.2.3 /DArch=x64|arm64 /DFiles=<folder with the published launcher>
#ifndef Name
  #define Name "N1XLaunch"
#endif
#define Dir "{localappdata}\Programs\" + Name
#define NumericVersion Pos("-", Version) > 0 ? Copy(Version, 1, Pos("-", Version) - 1) : Version

[Setup]
AppId={#Name}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher=retr0gr4d3
AppPublisherURL=https://github.com/retr0gr4d3/N1XLAUNCH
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
; The [Code] section closes the launcher.
CloseApplications=no
UninstallDisplayIcon={app}\N1XLaunch.exe
SetupIconFile=..\src\app.ico
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename={#Name}-{#Version}-{#Arch}-setup

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#Name}"; Filename: "{app}\N1XLaunch.exe"; WorkingDir: "{app}"

[Tasks]
; Only asked the first time. An update keeps the choice made with the switch in the launcher.
Name: signin; Description: "Open when I sign in"; Check: IsNew

[Run]
Filename: "{app}\N1XLaunch.exe"; Parameters: "--signin on"; Tasks: signin; Flags: runhidden
Filename: "{app}\N1XLaunch.exe"; Description: "Open {#Name}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\N1XLaunch.exe"; Parameters: "--signin off"; Flags: runhidden; RunOnceId: "signin"

[Code]
var New: Boolean;

function InitializeSetup: Boolean;
begin
  New := not FileExists(ExpandConstant('{#Dir}\N1XLaunch.exe'));
  Result := True;
end;

function IsNew: Boolean;
begin
  Result := New;
end;

{ Only the installed copy, not one that runs from another folder. Tools it started keep running. }
procedure CloseLauncher;
var Code: Integer; Path: String;
begin
  Path := ExpandConstant('{app}\N1XLaunch.exe');
  if not FileExists(Path) then exit;
  StringChangeEx(Path, '''', '''''', True);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "Get-Process N1XLaunch -ErrorAction SilentlyContinue | Where-Object Path -eq ''' + Path +
    ''' | ForEach-Object { Stop-Process $_ -Force; $_.WaitForExit(5000) }"', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseLauncher;
  Result := '';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then CloseLauncher;
end;
