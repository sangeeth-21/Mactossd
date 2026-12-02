; Inno Setup script for PhotoBridge (built by GitHub Actions).
; Per-user install: no administrator rights needed.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\dist\app"
#endif

[Setup]
AppId={{8E6C3A0B-6E57-4C5E-9F7B-2B7D1F0C4A11}
AppName=PhotoBridge
AppVersion={#AppVersion}
AppVerName=PhotoBridge {#AppVersion}
AppPublisher=PhotoBridge
DefaultDirName={autopf}\PhotoBridge
DefaultGroupName=PhotoBridge
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputBaseFilename=PhotoBridge-Setup-{#AppVersion}
SetupIconFile=..\src\PhotoBridge.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\PhotoBridge.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\PhotoBridge"; Filename: "{app}\PhotoBridge.exe"
Name: "{autodesktop}\PhotoBridge"; Filename: "{app}\PhotoBridge.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\PhotoBridge.exe"; Description: "Launch PhotoBridge"; Flags: nowait postinstall skipifsilent
