@echo off
rem Trader AI V2 multi AI : met a jour, compile puis ouvre l'appli (argent fictif, trading reel verrouille).
rem Le lanceur se copie d'abord dans le dossier temporaire : la mise a jour peut alors le remplacer sans le perturber.
if /I not "%~1"=="--copie" (
  copy /y "%~f0" "%TEMP%\lancer_trader_ai.bat" >nul
  "%TEMP%\lancer_trader_ai.bat" --copie "%~dp0"
  exit /b
)
set "PROJET=%~2"
cd /d "%PROJET%"
title Trader AI V2 multi AI - lancement
echo.
echo  Trader AI V2 multi AI
echo  ---------------------
tasklist /FI "IMAGENAME eq TraderIA.exe" 2>nul | find /I "TraderIA.exe" >nul
if not errorlevel 1 (
  echo  L'appli est deja ouverte : elle va etre fermee pour installer la mise a jour.
  echo  Appuie sur une touche pour continuer, ou ferme cette fenetre pour annuler.
  pause >nul
  taskkill /IM TraderIA.exe >nul 2>&1
  timeout /t 3 /nobreak >nul
  taskkill /F /IM TraderIA.exe >nul 2>&1
)
echo  1/3 Mise a jour depuis GitHub (si Internet est disponible)...
git fetch origin claude/v2-multi-ia
if errorlevel 1 goto noupdate
git checkout claude/v2-multi-ia
if errorlevel 1 goto noupdate
git merge --ff-only FETCH_HEAD
if errorlevel 1 goto noupdate
goto build
:noupdate
echo.
echo  (mise a jour impossible : on lance la version deja presente)
echo  Si ca se repete, envoie une capture de cette fenetre a Claude.
pause
:build
for /f %%v in ('git log -1 --format^=%%h') do echo  Version du code : %%v
echo  2/3 Preparation de l'appli...
dotnet build src\Sentinelle24.App\Sentinelle24.App.csproj -c Release -nologo -v q
if errorlevel 1 (
  echo.
  echo  La preparation a echoue. Copie le message ci-dessus et envoie-le a Claude.
  pause
  exit /b 1
)
echo  3/3 Ouverture...
start "" "%PROJET%src\Sentinelle24.App\bin\Release\net8.0-windows\TraderIA.exe"
exit /b 0
