; Installateur Windows de Trader AI V2 multi AI (exécutable et dossiers inchangés : TraderIA) (Inno Setup 6).
; Construit par CONSTRUIRE_INSTALLATEUR_TRADER_IA.ps1 après PUBLIER_TRADER_IA.ps1.
#define MyAppName "Trader AI V2 multi AI"
#ifndef MyAppVersion
  #define MyAppVersion "2.10.0"
#endif
#define MyAppPublisher "Christophe B."
#define MyAppExeName "TraderIA.exe"

[Setup]
AppId={{606642C0-5A40-4F04-AAAB-8F331ECD970D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion=2.10.0.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Trader AI V2 multi AI — conseil multi-IA, crypto, actions, ETF, matières premières, agents IA (argent fictif)
DefaultDirName={localappdata}\Programs\TraderIA
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\installateur_final
OutputBaseFilename=TraderIA_Setup_{#MyAppVersion}
SetupIconFile=..\src\Sentinelle24.App\TraderIA.ico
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
UninstallDisplayName={#MyAppName}
AppMutex=Local\TraderIA_Assistant_Secure

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci Trader AI V2 sur le Bureau"; Flags: checkedonce

[Files]
Source: "..\publication\TraderIA\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autoprograms}\Désinstaller {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Lancer Trader AI V2"; Flags: nowait postinstall skipifsilent

[Code]
// Trader IA a besoin du runtime .NET 8 Desktop (Windows Desktop Runtime x64).
function HasDesktopRuntime8(): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not HasDesktopRuntime8() then
  begin
    if MsgBox('Trader AI V2 a besoin de « .NET 8 Desktop Runtime » (gratuit, Microsoft).' + #13#10 +
              'Il n''est pas installé sur ce PC. Ouvrir la page de téléchargement Microsoft ?',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/8.0', '', '', SW_SHOW, ewNoWait, ErrorCode);
    Result := False;
  end;
end;
