# Publie Trader AI V2 multi AI puis construit installateur_final\TraderIA_Setup_<version>.exe (Inno Setup 6).
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
& (Join-Path $projectRoot 'PUBLIER_TRADER_IA.ps1')
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 introuvable (ISCC.exe)." }
& $iscc (Join-Path $projectRoot 'installer\TraderIA.iss')
if ($LASTEXITCODE -ne 0) { throw "Échec d'Inno Setup ($LASTEXITCODE)." }
Get-ChildItem (Join-Path $projectRoot 'installateur_final') -Filter 'TraderIA_Setup_*.exe'
