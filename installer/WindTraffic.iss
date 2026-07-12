; WindTraffic — Inno Setup script (BIG LITE CODE)
; Build: scripts\publish.ps1 -Installer  (after fetch-npcap.ps1 for bundling)
; Requires Inno Setup 6: https://jrsoftware.org/isinfo.php
;
; Npcap: ships third_party\npcap\npcap-installer.exe when present and runs it
; if the driver is missing. Free Npcap has no silent install (interactive UI).
; Public redistribution of free Npcap requires OEM rights — see third_party\npcap\README.md

#define MyAppName "WindTraffic"
#define MyAppVersion "1.0.1"
#define MyAppPublisher "BIG LITE CODE"
#define MyAppURL "https://dadyprojects.tech"
#define MyAppExeName "WindTraffic.exe"
#define PublishDir "..\publish\win-x64"
#define NpcapInstaller "..\third_party\npcap\npcap-installer.exe"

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
Name: "installnpcap"; Description: "Install Npcap packet-capture driver (required if not already installed)"; GroupDescription: "Dependencies:"; Flags: checkedonce

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"
; Bundle Npcap when the file exists (run scripts\fetch-npcap.ps1 or drop OEM installer)
#if FileExists(NpcapInstaller)
Source: "{#NpcapInstaller}"; DestDir: "{app}\Dependencies"; DestName: "npcap-installer.exe"; Flags: ignoreversion
#endif

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Install Npcap after files are copied if task selected and driver not already present
#if FileExists(NpcapInstaller)
Filename: "{app}\Dependencies\npcap-installer.exe"; StatusMsg: "Installing Npcap (required for packet capture)…"; \
  Tasks: installnpcap; Check: NeedNpcap; Flags: waituntilterminated skipifdoesntexist
#endif
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec

[Code]
function NpcapAlreadyInstalled: Boolean;
begin
  { Npcap driver service / install marker }
  Result := RegKeyExists(HKLM, 'SOFTWARE\Npcap') or
            RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\npcap') or
            FileExists(ExpandConstant('{sys}\Npcap\wpcap.dll')) or
            FileExists(ExpandConstant('{sys}\Npcap\Packet.dll'));
end;

function NeedNpcap: Boolean;
begin
  Result := not NpcapAlreadyInstalled;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpReady then
  begin
    WizardForm.ReadyMemo.Lines.Add('');
    WizardForm.ReadyMemo.Lines.Add('Npcap packet-capture driver:');
    if NpcapAlreadyInstalled then
      WizardForm.ReadyMemo.Lines.Add('  Detected on this PC — will not reinstall.')
    else
    begin
#if FileExists(NpcapInstaller)
      WizardForm.ReadyMemo.Lines.Add('  Bundled installer will run if you left the Npcap task checked.');
      WizardForm.ReadyMemo.Lines.Add('  Complete the Npcap wizard (interactive; free edition has no silent mode).');
#else
      WizardForm.ReadyMemo.Lines.Add('  Not bundled in this build. WindTraffic will offer download on first run.');
      WizardForm.ReadyMemo.Lines.Add('  Or install from https://npcap.com/#download');
#endif
    end;
    WizardForm.ReadyMemo.Lines.Add('');
    WizardForm.ReadyMemo.Lines.Add('Administrator rights are required to capture packets.');
  end;
end;
