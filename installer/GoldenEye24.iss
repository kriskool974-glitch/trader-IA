#define MyAppName "GoldenEye24"
#define MyAppVersion "1.0.0-alpha.1"
#define MyAppPublisher "Christophe B."
#define MyAppExeName "GoldenEye24.exe"

[Setup]
AppId={{2D442E92-1D7A-4A3C-99F0-6E502BA02824}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion=1.0.0.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=GoldenEye24 — Assistant intelligent d'analyse et de simulation crypto
DefaultDirName={localappdata}\Programs\GoldenEye24
DefaultGroupName=GoldenEye24
DisableProgramGroupPage=yes
OutputDir=..\installateur_final
OutputBaseFilename=GoldenEye24_v1_Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupLogging=yes
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
AppMutex=Local\GoldenEye24_Assistant_Secure,Local\Sentinelle24_Assistant_Secure

[Files]
Source: "..\publication\GoldenEye24\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\GoldenEye24"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\GoldenEye24"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; Flags: unchecked

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Lancer GoldenEye24"; Flags: nowait postinstall skipifsilent
