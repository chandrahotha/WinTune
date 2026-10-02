#define AppName "WinTune"
#define AppVersion "0.1.0"
#define AppPublisher "Digi Tracks"
#define AppExeName "WinTune.exe"
#define PublishDir "..\artifacts\publish\win-x64"

[Setup]
AppId={{1B363C53-15E2-4689-8236-620E0EF28736}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppCopyright=Copyright (c) 2026 Digi Tracks & chandrahotha
AppPublisherURL=https://github.com/chandrahotha/WinTune
AppSupportURL=https://github.com/chandrahotha/WinTune
AppUpdatesURL=https://github.com/chandrahotha/WinTune/releases
LicenseFile=..\LICENSE
DefaultDirName={localappdata}\Programs\WinTune
DefaultGroupName=WinTune
OutputBaseFilename=WinTune_v0.1.0_Setup_x64
OutputDir=output
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\WinTune.ico
WizardImageFile=..\assets\WinTune-Wizard.bmp
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExeName}

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\legal\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\WinTune"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\WinTune"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch WinTune"; Flags: nowait postinstall skipifsilent
