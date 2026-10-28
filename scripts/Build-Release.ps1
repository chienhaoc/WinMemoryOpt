param(
    [Parameter(Mandatory = $true)]
    [string]$InstallerPath
)

# Build-Release.ps1
# Automates compiling, zipping, and generating WinGet manifests for WinMemoryOpt

$scriptPath = $PSScriptRoot
if (-not $scriptPath) { $scriptPath = $PWD.Path }
$projectRoot = Split-Path -Parent $scriptPath

Write-Host "--- Starting Release Build Workflow ---" -ForegroundColor Cyan

# 1. Clean previous build directories
$csproj = Join-Path $projectRoot "src\WinMemoryOpt\WinMemoryOpt.csproj"
[xml]$xml = Get-Content $csproj
$version = $xml.Project.PropertyGroup.Version
if (-not $version) { $version = "1.2.2" }

$installer = Get-Item -LiteralPath $InstallerPath -ErrorAction Stop
if ($installer.PSIsContainer -or $installer.Name -ne "WinMemoryOpt-Setup-$version.exe") {
    throw "Installer must be named WinMemoryOpt-Setup-$version.exe."
}
$installerHash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash

$distDir = Join-Path $projectRoot "dist"
$manifestsDir = Join-Path $projectRoot "manifests\o\Optico\WinMemoryOpt\$version"
$zipFile = Join-Path $projectRoot "WinMemoryOpt.zip"

if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
if (Test-Path $manifestsDir) { Remove-Item $manifestsDir -Recurse -Force }
if (Test-Path $zipFile) { Remove-Item $zipFile -Force }

# 2. Compile C# executable
Write-Host "Compiling C# project..." -ForegroundColor Yellow
dotnet build $csproj -c Release

if ($LASTEXITCODE -ne 0) {
    Write-Error "Compilation failed. Aborting release build."
    exit 1
}

# 3. Assemble distribution package
Write-Host "Assembling distribution directory..." -ForegroundColor Yellow
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

$binDir = Join-Path $projectRoot "src\WinMemoryOpt\bin\Release\net48"
Copy-Item (Join-Path $binDir "*") -Destination $distDir -Recurse

# 4. Compress to ZIP
Write-Host "Creating ZIP archive..." -ForegroundColor Yellow
Compress-Archive -Path "$distDir\*" -DestinationPath $zipFile -Force

if (-not (Test-Path $zipFile)) {
    Write-Error "ZIP creation failed."
    exit 1
}
Write-Host "ZIP created successfully: $zipFile" -ForegroundColor Green

# 5. Report the hash of the installer referenced by the manifest
Write-Host "Installer SHA256: $installerHash" -ForegroundColor Green

# 6. Create Winget manifests directory
New-Item -ItemType Directory -Path $manifestsDir -Force | Out-Null

# 7. Generate Manifest Files
Write-Host "Generating WinGet Manifests..." -ForegroundColor Yellow

# 7.1 Version Manifest
$versionYaml = @"
PackageIdentifier: Optico.WinMemoryOpt
PackageVersion: $version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.5.0
"@
[System.IO.File]::WriteAllText((Join-Path $manifestsDir "Optico.WinMemoryOpt.yaml"), $versionYaml)

# 7.2 Locale English Manifest
$localeEnYaml = @"
PackageIdentifier: Optico.WinMemoryOpt
PackageVersion: $version
PackageLocale: en-US
Publisher: Optico
PublisherUrl: https://github.com/chienhaoc/WinMemoryOpt
Author: chchen
PackageName: WinMemoryOpt
PackageUrl: https://github.com/chienhaoc/WinMemoryOpt
License: Apache-2.0
ShortDescription: A lightweight and smart background memory optimizer for Windows.
ManifestType: defaultLocale
ManifestVersion: 1.5.0
"@
[System.IO.File]::WriteAllText((Join-Path $manifestsDir "Optico.WinMemoryOpt.locale.en-US.yaml"), $localeEnYaml)

# 7.3 Installer Manifest (contains the dynamic SHA256)
$installerYaml = @"
PackageIdentifier: Optico.WinMemoryOpt
PackageVersion: $version
InstallerType: nullsoft
InstallModes:
  - interactive
  - silent
InstallerSwitches:
  Silent: /S
  SilentWithProgress: /S
UpgradeBehavior: install
Installers:
  - Architecture: x64
    InstallerUrl: https://github.com/chienhaoc/WinMemoryOpt/releases/download/v$version/WinMemoryOpt-Setup-$version.exe
    InstallerSha256: $installerHash
ManifestType: installer
ManifestVersion: 1.5.0
"@
[System.IO.File]::WriteAllText((Join-Path $manifestsDir "Optico.WinMemoryOpt.installer.yaml"), $installerYaml)

Write-Host "Manifests generated successfully at $manifestsDir" -ForegroundColor Green
Write-Host "Build complete!" -ForegroundColor Green
