; ==============================================================
;  AssetHub - Installer
;  Build with build.bat (publishes the exe first, then this).
;  Silent update from AssetHub: /SILENT /CLOSEAPPLICATIONS
;    -> closes AssetHub, installs, reopens AssetHub automatically
;  Scheduled task "AssetHub\AutoScan" is created on every install/update,
;  removed on uninstall.
;  Scheduled task "AssetHub\Agent" (check-in with JTKMS every hour): same.
; ==============================================================

#define AppName "AssetHub"
#define AppExe "AssetHub.exe"
#define AgentExe "AssetHubAgent.exe"
#define ProjectDir "C:\dev\AssetHub"
#define AppExePath ProjectDir + "\publish\" + AppExe

; Read version from the published exe (comes from <Version> in AssetHub.csproj)
#if !FileExists(AppExePath)
  #error "publish\AssetHub.exe not found - run dotnet publish first"
#endif
#define VerMajor
#define VerMinor
#define VerRev
#define VerBuild
#expr GetVersionComponents(AppExePath, VerMajor, VerMinor, VerRev, VerBuild)
#define AppVersion Str(VerMajor) + "." + Str(VerMinor) + "." + Str(VerRev)

[Setup]
; NEVER change AppId - it is how Windows knows a new version is an upgrade
AppId={{5A5D672C-23DC-464F-8317-8BA9C4613CF1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Jati Tinggi ICT
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\AssetHub
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir={#ProjectDir}\installer
OutputBaseFilename=AssetHub_Setup_{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile={#ProjectDir}\AssetHub.ico

; Close AssetHub if it is still running, so files can be replaced
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Files]
Source: "{#AppExePath}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ProjectDir}\schedule_task.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ProjectDir}\publish\agent\{#AgentExe}"; DestDir: "{app}"; Flags: ignoreversion restartreplace
Source: "{#ProjectDir}\agent_task.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Always create / refresh the automatic scan task (install + every update)
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\schedule_task.ps1"" -ExePath ""{app}\{#AppExe}"""; Flags: runhidden waituntilterminated; StatusMsg: "Creating automatic scan schedule..."

; Always create / refresh the agent task (JTKMS check-in every hour)
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\agent_task.ps1"" -ExePath ""{app}\{#AgentExe}"""; Flags: runhidden waituntilterminated; StatusMsg: "Creating JTKMS check-in schedule..."

; A) Silent update (started by AssetHub "Check for Updates") -> always reopen AssetHub
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser skipifnotsilent

; B) Normal install (user double-clicks setup) -> "Open AssetHub now" checkbox on the last page
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName} now"; Flags: nowait postinstall runasoriginaluser skipifsilent

[UninstallRun]
; Remove the scheduled task when uninstalling
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\schedule_task.ps1"" -Remove"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveAutoScan"
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\agent_task.ps1"" -Remove"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveAgent"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AgentExe}"; Flags: runhidden waituntilterminated; RunOnceId: "StopAgent"

[Code]
// The agent may be running at this moment: stop it so its file can be replaced
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AgentExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
