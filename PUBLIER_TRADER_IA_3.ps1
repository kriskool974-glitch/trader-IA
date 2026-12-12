# Publie Trader IA 3 (deuxième appli, nouvelle interface ; Release, runtime .NET 8 Desktop requis) dans publication\TraderIA3.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$buildAppData = Join-Path $projectRoot '.build-appdata'
$packageCache = Join-Path $projectRoot '.nuget-packages'
$publication = Join-Path $projectRoot 'publication\TraderIA3'

New-Item -ItemType Directory -Path (Join-Path $buildAppData 'NuGet') -Force | Out-Null
New-Item -ItemType Directory -Path $packageCache -Force | Out-Null
if (Test-Path $publication) { Remove-Item -LiteralPath $publication -Recurse -Force }
New-Item -ItemType Directory -Path $publication -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'NuGet.Config') `
    -Destination (Join-Path $buildAppData 'NuGet\NuGet.Config') -Force
$env:APPDATA = $buildAppData
$env:NUGET_PACKAGES = $packageCache

dotnet restore (Join-Path $projectRoot 'GoldenEye24.sln') --configfile (Join-Path $projectRoot 'NuGet.Config')
if ($LASTEXITCODE -ne 0) { throw "Échec de la restauration (.NET $LASTEXITCODE)." }
dotnet publish (Join-Path $projectRoot 'src\TraderIA3.App\TraderIA3.App.csproj') `
    --configuration Release --self-contained false --output $publication --no-restore `
    -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "Échec de la publication (.NET $LASTEXITCODE)." }
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $publication 'LISEZ-MOI.md') -Force
Write-Host "Trader IA 3 publié dans $publication"
