; Inno Setup 6 script for openPCManager (x64 & ARM64).
; Compile with:
;   ISCC.exe /DArch=x64 /DSourceDir=..\artifacts\installer-stage\win-x64 tools\installer.iss
;   ISCC.exe /DArch=arm64 /DSourceDir=..\artifacts\installer-stage\win-arm64 tools\installer.iss

#ifndef Arch
  #define Arch "x64"
#endif

#ifndef AppVersion
  #define AppVersion "0.1.0-beta.1"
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
AppName=openPCManager
AppVersion={#AppVersion}
AppPublisher=WebCasa
AppPublisherURL=https://github.com/web-casa/openPCManager
DefaultDirName={autopf}\openPCManager
DefaultGroupName=openPCManager
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=openPCManager-{#AppVersion}-win-{#Arch}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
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

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Dirs]
Name: "{commonappdata}\openPCManager"; Permissions: admins-full system-full users-readexec

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\openPCManager"; Filename: "{app}\openPCManager.exe"
Name: "{autodesktop}\openPCManager"; Filename: "{app}\openPCManager.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\openPCManager.exe"; Description: "{cm:LaunchProgram,openPCManager}"; Flags: nowait postinstall skipifsilent runasoriginaluser
