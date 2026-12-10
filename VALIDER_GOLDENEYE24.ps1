$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$buildAppData = Join-Path $projectRoot '.build-appdata'
$packageCache = Join-Path $projectRoot '.nuget-packages'

New-Item -ItemType Directory -Path (Join-Path $buildAppData 'NuGet') -Force | Out-Null
New-Item -ItemType Directory -Path $packageCache -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'NuGet.Config') `
    -Destination (Join-Path $buildAppData 'NuGet\NuGet.Config') -Force

$env:APPDATA = $buildAppData
$env:NUGET_PACKAGES = $packageCache

dotnet restore (Join-Path $projectRoot 'GoldenEye24.sln') `
    --configfile (Join-Path $projectRoot 'NuGet.Config')
if ($LASTEXITCODE -ne 0) { throw "Échec de la restauration (.NET $LASTEXITCODE)." }
dotnet build (Join-Path $projectRoot 'GoldenEye24.sln') `
    --configuration Release --no-restore
if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation (.NET $LASTEXITCODE)." }
dotnet run --project (Join-Path $projectRoot 'src\Sentinelle24.SelfTest\Sentinelle24.SelfTest.csproj') `
    --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw "Échec des autotests (.NET $LASTEXITCODE)." }
