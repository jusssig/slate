; Inno Setup script for Slate. Built by build-release.ps1 (needs Inno Setup 6).
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

[Setup]
AppId={{8F3C2A51-6B7E-4D3A-9C1F-5A2E7B9D4C10}
AppName=Slate
AppVersion={#AppVersion}
AppVerName=Slate {#AppVersion}
AppPublisher=Justin Graham
DefaultDirName={autopf}\Slate
DisableProgramGroupPage=yes
; Installs for the current user only, no admin prompt needed.
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Slate-Setup-{#AppVersion}
SetupIconFile=..\Assets\slate.ico
UninstallDisplayIcon={app}\Slate.exe
UninstallDisplayName=Slate
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Tasks]
Name: "associate"; Description: "Add Slate to ""Open with"" and Default apps"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Slate"; Filename: "{app}\Slate.exe"
Name: "{autodesktop}\Slate"; Filename: "{app}\Slate.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Slate.exe"; Parameters: "--register"; Tasks: associate; Flags: runhidden waituntilterminated
Filename: "{app}\Slate.exe"; Description: "Launch Slate"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Slate.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterSlate"
