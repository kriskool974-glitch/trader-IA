# Cree (ou remplace) le raccourci « Trader AI V2 multi AI » sur le Bureau.
# A lancer une seule fois : clic droit sur ce fichier > « Executer avec PowerShell ».
$racine = Split-Path -Parent $MyInvocation.MyCommand.Path
$bureau = [Environment]::GetFolderPath('Desktop')
$raccourci = Join-Path $bureau 'Trader AI V2 multi AI.lnk'
$shell = New-Object -ComObject WScript.Shell
$lien = $shell.CreateShortcut($raccourci)
$lien.TargetPath = Join-Path $racine 'LANCER_TRADER_AI.bat'
$lien.WorkingDirectory = $racine
$lien.IconLocation = (Join-Path $racine 'src\Sentinelle24.App\TraderIA.ico') + ',0'
$lien.Description = 'Trader AI V2 multi AI (argent fictif)'
$lien.WindowStyle = 1
$lien.Save()
Write-Host "Raccourci cree sur le Bureau : $raccourci"
