@echo off
rem Trader AI V2 multi AI : met a jour, compile puis ouvre l'appli (argent fictif, trading reel verrouille).
cd /d "%~dp0"
title Trader AI V2 multi AI - lancement
echo.
echo  Trader AI V2 multi AI
echo  ---------------------
echo  1/3 Mise a jour depuis GitHub (si Internet est disponible)...
git pull --ff-only origin claude/v2-multi-ia
if errorlevel 1 echo  (mise a jour impossible : on lance la version deja presente)
echo  2/3 Preparation de l'appli...
dotnet build src\Sentinelle24.App\Sentinelle24.App.csproj -c Release -nologo -v q
if errorlevel 1 (
  echo.
  echo  La preparation a echoue. Copie le message ci-dessus et envoie-le a Claude.
  pause
  exit /b 1
)
echo  3/3 Ouverture...
start "" "%~dp0src\Sentinelle24.App\bin\Release\net8.0-windows\TraderIA.exe"
exit /b 0
