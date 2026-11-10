# Builds DriveLens and packs it into dist\DriveLens-Setup-<version>.exe.
#
#   .\build.ps1                      full build + installer
#   .\build.ps1 -SkipInstaller       just the self-contained app folder
#   .\build.ps1 -BuildDir C:\Temp\dl keep intermediate files somewhere else (handy when the
#                                    source lives on a network share)
#
# Needs the .NET 10 SDK, and Inno Setup 6 for the installer step.
param(
    [string]$BuildDir = (Join-Path $PSScriptRoot 'artifacts'),
    [string]$OutDir = (Join-Path $PSScriptRoot 'dist'),
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'

$props = [xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props'))
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
Write-Host "Building DriveLens $version"

$project = Join-Path $PSScriptRoot 'src\DriveLens\DriveLens.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false `
    --artifacts-path $BuildDir -nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$publish = Join-Path $BuildDir 'publish\DriveLens\release_win-x64'
if (-not (Test-Path (Join-Path $publish 'DriveLens.exe'))) { throw "Published app not found in $publish" }
Write-Host "App folder: $publish"
if ($SkipInstaller) { return }

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -First 1),
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isdl.php' }

New-Item -ItemType Directory -Force $OutDir | Out-Null
& $iscc "/DAppVersion=$version" "/DPublishDir=$publish" "/DOutputDir=$OutDir" /Qp (Join-Path $PSScriptRoot 'installer\DriveLens.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }

$setup = Join-Path $OutDir "DriveLens-Setup-$version.exe"
Write-Host ("Installer: {0} ({1:N1} MB)" -f $setup, ((Get-Item $setup).Length / 1MB))
