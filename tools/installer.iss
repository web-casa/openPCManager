; Inno Setup 6 script for OpenPCManager (x64 & ARM64).
; Compile with:
;   ISCC.exe /DArch=x64 /DSourceDir=..\artifacts\installer-stage\win-x64 tools\installer.iss
;   ISCC.exe /DArch=arm64 /DSourceDir=..\artifacts\installer-stage\win-arm64 tools\installer.iss

#ifndef Arch
  #define Arch "x64"
#endif

#ifndef AppVersion
  #define AppVersion "0.6.0"
#endif

#ifndef VariantSuffix
  #define VariantSuffix ""
#endif

#ifndef SourceDir
  #if Arch == "arm64"
    #define SourceDir "..\artifacts\installer-stage\win-arm64"
  #else
    #define SourceDir "..\artifacts\installer-stage\win-x64"
  #endif
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts\installers"
#endif

[Setup]
AppId={{8F5E3F0A-5E42-4D1B-9A39-9B0C1E2D7A41}
AppName=OpenPCManager
AppVersion={#AppVersion}
AppPublisher=WebCasa
AppPublisherURL=https://web.casa
AppSupportURL=https://openpcmanager.com
AppUpdatesURL=https://openpcmanager.com
DefaultDirName={autopf}\openPCManager
DefaultGroupName=OpenPCManager
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=openPCManager-{#AppVersion}-win-{#Arch}{#VariantSuffix}-setup
VersionInfoVersion={#AppVersion}
CloseApplications=yes
RestartApplications=no
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
MinVersion=10.0.19041
UninstallDisplayIcon={app}\openPCManager.exe
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Dirs]
Name: "{commonappdata}\openPCManager"; Permissions: admins-full system-full users-readexec

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\OpenPCManager"; Filename: "{app}\openPCManager.exe"
Name: "{autodesktop}\OpenPCManager"; Filename: "{app}\openPCManager.exe"; Tasks: desktopicon

[Run]
Filename: "{sys}\icacls.exe"; Parameters: """{commonappdata}\openPCManager"" /inheritance:r /grant:r ""*S-1-5-32-544:(OI)(CI)F"" ""*S-1-5-18:(OI)(CI)F"" ""*S-1-5-32-545:(OI)(CI)RX"""; Flags: runhidden waituntilterminated
Filename: "{app}\openPCManager.exe"; Description: "{cm:LaunchProgram,OpenPCManager}"; Flags: nowait postinstall skipifsilent runasoriginaluser
