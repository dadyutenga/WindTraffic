; WindTraffic — Inno Setup script (BIG LITE CODE)
; Build: compile after `scripts\publish.ps1` has produced publish\win-x64\
; Requires Inno Setup 6: https://jrsoftware.org/isinfo.php

#define MyAppName "WindTraffic"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "BIG LITE CODE"
#define MyAppURL "https://dadyprojects.tech"
#define MyAppExeName "WindTraffic.exe"
#define PublishDir "..\publish\win-x64"

[Setup]
AppId={{A7C3E1F0-4B2D-4E9A-9C1B-8D5E6F0A1B2C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppPublisher}\{#MyAppName}
DefaultGroupName={#MyAppPublisher}\{#MyAppName}
DisableProgramGroupPage=yes
LicenseFile=
OutputDir=..\dist
OutputBaseFilename=WindTraffic-Setup-v{#MyAppVersion}
SetupIconFile=
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Native Windows network monitoring — domain and process level traffic
VersionInfoProductName={#MyAppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
; Include any sidecar files produced by publish if present
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec

[Code]
procedure InitializeWizard;
begin
  { Info page about Npcap — Option B: prompt, don't bundle }
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpReady then
  begin
    WizardForm.ReadyMemo.Lines.Add('');
    WizardForm.ReadyMemo.Lines.Add('IMPORTANT — Npcap required:');
    WizardForm.ReadyMemo.Lines.Add('WindTraffic needs the Npcap packet-capture driver.');
    WizardForm.ReadyMemo.Lines.Add('If Npcap is not installed, the app will guide you on first run.');
    WizardForm.ReadyMemo.Lines.Add('Download: https://npcap.com/#download');
    WizardForm.ReadyMemo.Lines.Add('');
    WizardForm.ReadyMemo.Lines.Add('Administrator rights are required to capture packets.');
  end;
end;
