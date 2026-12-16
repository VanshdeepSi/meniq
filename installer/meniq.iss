; meniq Windows Installer (Inno Setup 6)
; Per-user zero-UAC installation into %LOCALAPPDATA%\Programs\meniq

#ifndef AppVersion
  #define AppVersion "1.2.0"
#endif

#define AppName "meniq"
#define AppPublisher "Vanshdeep Singh"
#define AppURL "https://github.com/VanshdeepSi/meniq"
#define AppExeName "meniq.exe"
#define RepoRoot ".."

[Setup]
AppId={{8F9B3A1D-2C44-4E88-9F12-7A88C12E5B10}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/releases
AppUpdatesURL={#AppURL}/releases
DefaultDirName={localappdata}\Programs\meniq
DefaultGroupName=meniq
DisableDirPage=auto
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#RepoRoot}\dist
OutputBaseFilename=meniq-Setup-x64
SetupIconFile={#RepoRoot}\assets\brand\meniq.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName=meniq {#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
CloseApplicationsFilter={#AppExeName}
RestartApplications=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Launch meniq automatically when signing in to Windows"; GroupDescription: "Startup:"

[Files]
Source: "{#RepoRoot}\publish\win-x64\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\meniq"; Filename: "{app}\{#AppExeName}"
Name: "{group}\Uninstall meniq"; Filename: "{uninstallexe}"
Name: "{autodesktop}\meniq"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "meniq"; ValueData: """{app}\{#AppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\Classes\meniq"; ValueType: string; ValueData: "URL:meniq Protocol"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\meniq"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\meniq\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExeName}"" --uri ""%1"""

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch meniq"; Flags: nowait postinstall skipifsilent
