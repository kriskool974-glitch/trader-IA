#define MyAppName "Sentinelle24 Assistant crypto"
#define MyAppVersion "11.5.2"
#define MyAppPublisher "Christophe B."
#define MyAppExeName "Sentinelle24.exe"

[Setup]
AppId={{9B8691A1-5C65-47DB-AC61-2A9F2136C103}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion=11.5.2.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Installation de Sentinelle24 V11.5.2 Assistant crypto sécurisé
DefaultDirName={localappdata}\Programs\Sentinelle24\Assistant
DefaultGroupName=Sentinelle24 Assistant
DisableProgramGroupPage=yes
OutputDir=..\installateur_final
OutputBaseFilename=Sentinelle24_V11_5_2_Assistant_Setup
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
AppMutex=Local\Sentinelle24_Assistant_Secure,Local\Sentinelle24_V11_3_Assistant_Secure

[Files]
Source: "..\publication\Sentinelle24\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Sentinelle24 Assistant"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\Sentinelle24 Assistant"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; Flags: unchecked

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Lancer Sentinelle24"; Flags: nowait postinstall skipifsilent
