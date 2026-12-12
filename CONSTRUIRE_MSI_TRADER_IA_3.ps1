# Publie Trader IA 3 puis construit installateur_final\TraderIA3_3.0.0.msi (WiX Toolset 5 : dotnet tool install --global wix --version 5.0.2).
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
& (Join-Path $projectRoot 'PUBLIER_TRADER_IA_3.ps1')
$wix = Join-Path $env:USERPROFILE '.dotnet\tools\wix.exe'
if (-not (Test-Path $wix)) { throw "WiX introuvable : dotnet tool install --global wix --version 5.0.2" }
$output = Join-Path $projectRoot 'installateur_final'
New-Item -ItemType Directory -Path $output -Force | Out-Null
Push-Location (Join-Path $projectRoot 'installer')
try {
    # Pas de validation ICE à la construction (wix build ne la lance pas).
    & $wix build 'TraderIA3.wxs' -arch x64 -culture fr-FR -o (Join-Path $output 'TraderIA3_3.0.0.msi')
    if ($LASTEXITCODE -ne 0) { throw "Échec de WiX ($LASTEXITCODE)." }
}
finally { Pop-Location }
Get-ChildItem $output -Filter 'TraderIA3_*.msi'
