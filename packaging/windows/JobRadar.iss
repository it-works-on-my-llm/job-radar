; Job Radar installer for Inno Setup 6. The release workflow compiles it for each Windows
; architecture:
;   ISCC /DAppVersion=X.Y.Z /DArch=x64|arm64 /DPublishDir=<published app>
;        /DNoticesFile=<THIRD-PARTY-NOTICES.txt> JobRadar.iss
; It installs for the current user only, without admin rights.

#ifndef AppVersion
  #error Pass the version with /DAppVersion=X.Y.Z.
#endif
#ifndef PublishDir
  #error Pass the published app folder with /DPublishDir=<folder>.
#endif
#ifndef NoticesFile
  #error Pass the generated notices with /DNoticesFile=<THIRD-PARTY-NOTICES.txt>.
#endif
#ifndef Arch
  #error Pass the architecture with /DArch=x64 or /DArch=arm64.
#endif
#if Arch == "x64"
  #define AllowedArchitectures "x64compatible"
  #define Rid "win-x64"
#elif Arch == "arm64"
  #define AllowedArchitectures "arm64"
  #define Rid "win-arm64"
#else
  #error Arch must be x64 or arm64.
#endif

[Setup]
; AppId was generated once for Job Radar and must never change: Windows uses it to find an
; installed copy to upgrade or uninstall.
AppId={{51ED3674-568A-460B-A44B-170390DF8087}
AppName=Job Radar
AppVersion={#AppVersion}
AppVerName=Job Radar {#AppVersion}
AppPublisher=it-works-on-my-llm
AppPublisherURL=https://github.com/it-works-on-my-llm/job-radar
AppSupportURL=https://github.com/it-works-on-my-llm/job-radar/issues
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Job Radar
VersionInfoDescription=Job Radar Setup
; .NET 10 needs Windows 10 or later.
MinVersion=10.0
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\JobRadar
DisableDirPage=yes
DisableProgramGroupPage=yes
WizardStyle=modern
SetupIconFile=..\icons\jobradar.ico
UninstallDisplayIcon={app}\JobRadar.App.exe
UninstallDisplayName=Job Radar
ArchitecturesAllowed={#AllowedArchitectures}
ArchitecturesInstallIn64BitMode={#AllowedArchitectures}
Compression=lzma2
SolidCompression=yes
OutputBaseFilename=JobRadar-{#AppVersion}-{#Rid}-setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.dbg"; Flags: ignoreversion recursesubdirs
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#NoticesFile}"; DestDir: "{app}"; Flags: ignoreversion

; Job Radar runs only while it's open: no Run or RunOnce keys, no Startup folder entry,
; no scheduled tasks and no services.
[Icons]
Name: "{autoprograms}\Job Radar"; Filename: "{app}\JobRadar.App.exe"; AppUserModelID: "JobRadar.JobRadar"
Name: "{autodesktop}\Job Radar"; Filename: "{app}\JobRadar.App.exe"; AppUserModelID: "JobRadar.JobRadar"; Tasks: desktopicon

[Code]
// The app keeps its data (postings, settings, backups) in %LOCALAPPDATA%\JobRadar, outside the
// install folder, so uninstalling keeps it unless the user asks otherwise. An interactive
// uninstall asks, with No as the default; a silent uninstall never asks and keeps the data.
// Yes deletes that one folder and nothing else.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
  begin
    DataDir := ExpandConstant('{localappdata}\JobRadar');
    if DirExists(DataDir) then
      if MsgBox('Also delete your Job Radar data (postings, settings, backups)?' + #13#10#13#10 + DataDir,
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
