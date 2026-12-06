param(
    [Parameter(Mandatory = $true)]
    [string]$InstallerPath,
    [Parameter(Mandatory = $true)]
    [string]$OutputDirectory
)

$ErrorActionPreference = "Stop"

# Build-Release.ps1
# Automates compiling, zipping, and generating WinGet manifests for WinMemoryOpt

$scriptPath = $PSScriptRoot
if (-not $scriptPath) { $scriptPath = $PWD.Path }
$projectRoot = Split-Path -Parent $scriptPath

Write-Host "--- Starting Release Build Workflow ---" -ForegroundColor Cyan

# 1. Validate the candidate and require a fresh output directory
$csproj = Join-Path $projectRoot "src\WinMemoryOpt\WinMemoryOpt.csproj"
[xml]$xml = Get-Content $csproj
$version = $xml.Project.PropertyGroup.Version
if (-not $version -or $version -notmatch '^\d+\.\d+\.\d+$') { throw "Project version must be a three-part version." }

$installer = Get-Item -LiteralPath $InstallerPath -ErrorAction Stop
if ($installer.PSIsContainer -or $installer.Name -ne "WinMemoryOpt-Setup-$version.exe") {
    throw "Installer must be named WinMemoryOpt-Setup-$version.exe."
}
$candidateVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($installer.FullName)
$expectedVersion = [version]($version + ".0")
if ($candidateVersion.FileMajorPart -ne $expectedVersion.Major -or
    $candidateVersion.FileMinorPart -ne $expectedVersion.Minor -or
    $candidateVersion.FileBuildPart -ne $expectedVersion.Build -or
    $candidateVersion.FilePrivatePart -ne $expectedVersion.Revision) {
    throw "Candidate installer file version must match project version $expectedVersion."
}
$initialInstallerHash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256 -ErrorAction Stop).Hash
# Never delete or overwrite an existing release directory. The installer supplied
# by the caller is the candidate artifact; this script does not build that file.
$output = [System.IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    if (-not (Test-Path -LiteralPath $output -PathType Container)) { throw "OutputDirectory must be a directory." }
    if (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1) { throw "OutputDirectory must be empty." }
} else {
    New-Item -ItemType Directory -Path $output -ErrorAction Stop | Out-Null
}
$distDir = Join-Path $output "dist"
$manifestsDir = Join-Path $output "manifests\o\Optico\WinMemoryOpt\$version"
$zipFile = Join-Path $output "WinMemoryOpt.zip"

# 2. Compile directly into the fresh distribution directory so stale files from
# earlier builds cannot be included in the ZIP.
Write-Host "Compiling C# project..." -ForegroundColor Yellow
New-Item -ItemType Directory -Path $distDir -ErrorAction Stop | Out-Null
dotnet build $csproj -c Release --output $distDir

if ($LASTEXITCODE -ne 0) {
    Write-Error "Compilation failed. Aborting release build."
    exit 1
}

# Re-read the exact candidate after build; do not substitute a locally rebuilt file.
$installerHash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256 -ErrorAction Stop).Hash
if ($installerHash -ne $initialInstallerHash) { throw "Candidate installer changed during build." }

# 3. Compress the fresh distribution directory to ZIP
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
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.28.0.schema.json

PackageIdentifier: Optico.WinMemoryOpt
PackageVersion: $version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.28.0
"@
[System.IO.File]::WriteAllText((Join-Path $manifestsDir "Optico.WinMemoryOpt.yaml"), $versionYaml)

# 7.2 Locale English Manifest
$localeEnYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.28.0.schema.json

PackageIdentifier: Optico.WinMemoryOpt
PackageVersion: $version
PackageLocale: en-US
Publisher: Optico
PublisherUrl: https://github.com/chienhaoc/WinMemoryOpt
PublisherSupportUrl: https://github.com/chienhaoc/WinMemoryOpt/issues
Author: chchen
PackageName: WinMemoryOpt
PackageUrl: https://github.com/chienhaoc/WinMemoryOpt
License: Apache-2.0
LicenseUrl: https://github.com/chienhaoc/WinMemoryOpt/blob/HEAD/LICENSE
ShortDescription: A lightweight and smart background memory optimizer for Windows.
Tags:
- memory-optimizer
- performance
- system-tray
ReleaseNotesUrl: https://github.com/chienhaoc/WinMemoryOpt/releases/tag/v$version
ManifestType: defaultLocale
ManifestVersion: 1.28.0
"@
[System.IO.File]::WriteAllText((Join-Path $manifestsDir "Optico.WinMemoryOpt.locale.en-US.yaml"), $localeEnYaml)

# 7.3 Installer Manifest (contains the dynamic SHA256)
$releaseDate = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd")
$installerYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.28.0.schema.json

PackageIdentifier: Optico.WinMemoryOpt
PackageVersion: $version
InstallerType: nullsoft
Scope: machine
InstallModes:
- interactive
- silent
InstallerSwitches:
  Silent: /S
  SilentWithProgress: /S
UpgradeBehavior: install
ProductCode: WinMemoryOpt
ReleaseDate: $releaseDate
AppsAndFeaturesEntries:
- DisplayName: Windows Memory Optimizer
  ProductCode: WinMemoryOpt
InstallationMetadata:
  DefaultInstallLocation: '%ProgramFiles%\WinMemoryOpt'
Installers:
- Architecture: x64
  InstallerUrl: https://github.com/chienhaoc/WinMemoryOpt/releases/download/v$version/WinMemoryOpt-Setup-$version.exe
  InstallerSha256: $installerHash
ManifestType: installer
ManifestVersion: 1.28.0
"@
[System.IO.File]::WriteAllText((Join-Path $manifestsDir "Optico.WinMemoryOpt.installer.yaml"), $installerYaml)

$commit = (& git -C $projectRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-fA-F]{40}$') { throw "Cannot determine source commit." }
$dirty = [bool](& git -C $projectRoot status --porcelain --untracked-files=normal)
if ($LASTEXITCODE -ne 0) { throw "Cannot determine worktree status." }
$provenance = [ordered]@{
    SourceCommit = $commit
    WorktreeDirty = $dirty
    ProjectVersion = $version
    CandidateInstaller = $installer.Name
    CandidateFileVersion = $expectedVersion.ToString()
    CandidateSha256 = $installerHash
    Note = "Caller supplied installer; build origin and published download are not verified."
}
$provenance | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output "provenance.json") -Encoding UTF8
if ((Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash -ne $installerHash) { throw "Candidate installer changed during generation." }
Write-Host "Manifests generated successfully at $manifestsDir" -ForegroundColor Green
Write-Host "Build complete!" -ForegroundColor Green
