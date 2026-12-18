<#
.SYNOPSIS
    Builds a SoundBar release: publishes the app, zips it and signs the zip for the self-updater.

.DESCRIPTION
    Makes two files in a folder on your Desktop:

        SoundBar-vX.Y.Z-windows-x64.zip   the app, with SoundBar.exe at the root of the zip
        SoundBar-vX.Y.Z-windows-x64.sig   base64 RSA/SHA-256 signature of the zip

    These are the names UpdateService.PickUpdateFiles looks for, and the .sig is checked against
    UpdateService.PublicKeyBase64 before any update installs. Upload both to the GitHub release
    tagged vX.Y.Z. This script never uploads, tags or commits anything.

.PARAMETER Version
    The version to release, like v4.6.0. Defaults to CurrentVersion in UpdateService.cs, and must match it.

.PARAMETER OutputDir
    Where the zip and sig go. Defaults to Desktop\SoundBar-release-vX.Y.Z.

.PARAMETER SkipBuild
    Zip and sign the last publish folder again without rebuilding.

.EXAMPLE
    .\scripts\make-release.ps1
    .\scripts\make-release.ps1 -Version v4.6.0
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$OutputDir,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$RepoRoot          = Split-Path -Parent $PSScriptRoot
$AppProject        = Join-Path $RepoRoot 'src\SoundBar\SoundBar.csproj'
$UpdateServicePath = Join-Path $RepoRoot 'src\SoundBar\Services\UpdateService.cs'
$SignerDir         = Join-Path $RepoRoot 'ReleaseTools\UpdateSigner'
# UpdateSigner reads private.key from the folder it runs in. If it's missing it quietly makes a NEW key,
# and every update signed with that would be rejected, so this script refuses to sign without it.
$KeyPath           = Join-Path $SignerDir 'private.key'
$Architecture      = 'x64'
$Rid               = "win-$Architecture"

function Step([string]$Message) { Write-Host ''; Write-Host "==> $Message" -ForegroundColor Cyan }
function Warn([string]$Message) { Write-Host "WARNING: $Message" -ForegroundColor Yellow }
function Fail([string]$Message) { Write-Host ''; Write-Host "ERROR: $Message" -ForegroundColor Red; exit 1 }
function Ask-YesNo([string]$Question) {
    $answer = Read-Host "$Question [y/N]"
    return $answer -match '^(y|yes)$'
}

# --- Version -------------------------------------------------------------------------------------
Step 'Checking the version'
if (-not (Test-Path $UpdateServicePath)) { Fail "Can't find $UpdateServicePath. Run this from the SoundBar repo's scripts folder." }
$source = Get-Content -Raw $UpdateServicePath

$match = [regex]::Match($source, 'CurrentVersion\s*=\s*"(v?\d+\.\d+\.\d+)"')
if (-not $match.Success) { Fail 'Could not find CurrentVersion in UpdateService.cs.' }
$codeVersion = $match.Groups[1].Value
if (-not $codeVersion.StartsWith('v')) { $codeVersion = "v$codeVersion" }

if ($Version) {
    if (-not $Version.StartsWith('v')) { $Version = "v$Version" }
    if ($Version -ne $codeVersion) {
        Fail "You asked for $Version, but UpdateService.cs says CurrentVersion = `"$codeVersion`". Bump it first: the app compares it with the GitHub tag to find updates."
    }
} else {
    $Version = $codeVersion
}
Write-Host "UpdateService.CurrentVersion = $Version"

try {
    $latest = Invoke-RestMethod -Uri 'https://api.github.com/repos/levon2805/SoundBar/releases/latest' -Headers @{ 'User-Agent' = 'SoundBar-release-script' } -TimeoutSec 15
    Write-Host "Latest release on GitHub   = $($latest.tag_name)"
    $new = [version]$Version.TrimStart('v'); $old = [version]$latest.tag_name.TrimStart('v', 'V')
    if ($new -le $old) { Warn "$Version is not newer than $($latest.tag_name). Users won't be offered it. Did you forget to bump CurrentVersion?" }
} catch {
    Warn "Couldn't reach GitHub to compare with the latest release ($($_.Exception.Message))."
}

# Read-only look at git, just to warn. Nothing is changed.
if (Get-Command git -ErrorAction SilentlyContinue) {
    try {
        $branch = (& git -C $RepoRoot rev-parse --abbrev-ref HEAD 2>$null)
        $dirty  = (& git -C $RepoRoot status --porcelain 2>$null)
        if ($branch) { Write-Host "Git branch                 = $branch" }
        if ($branch -and $branch -ne 'main') { Warn "You're on '$branch', not 'main'." }
        if ($dirty) { Warn 'There are uncommitted changes. They will be in this build.' }
    } catch { }
}

if (-not (Ask-YesNo "Build and sign SoundBar ${Version}?")) { Write-Host 'Stopped. Nothing was built.'; exit 0 }

# --- Signing key ---------------------------------------------------------------------------------
if (-not (Test-Path $KeyPath)) {
    Fail "No private.key in $SignerDir. Copy it over from your main PC or your backup first. Without it UpdateSigner would make a brand-new key, and SoundBar would reject every update signed with it."
}

# --- Paths ---------------------------------------------------------------------------------------
$BaseName = "SoundBar-$Version-windows-$Architecture"
if (-not $OutputDir) { $OutputDir = Join-Path ([Environment]::GetFolderPath('Desktop')) "SoundBar-release-$Version" }
$WorkDir    = Join-Path $env:TEMP "SoundBar-release\$Version"
$PublishDir = Join-Path $WorkDir 'publish'
$ZipPath    = Join-Path $OutputDir "$BaseName.zip"
$SigPath    = Join-Path $OutputDir "$BaseName.sig"
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# --- Build ---------------------------------------------------------------------------------------
function Find-MSBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $found = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        if ($found) { return $found }
    }
    return $null
}

if ($SkipBuild) {
    Step "Skipping the build, reusing $PublishDir"
    if (-not (Test-Path (Join-Path $PublishDir 'SoundBar.exe'))) { Fail "There's no earlier build in $PublishDir. Run without -SkipBuild." }
} else {
    Step "Publishing SoundBar (Release, $Rid, self-contained)"
    if (Test-Path $PublishDir) { Remove-Item -Recurse -Force $PublishDir }

    $buildArgs = @(
        $AppProject, '-restore', '-t:Publish', '-nologo', '-v:minimal',
        '-p:Configuration=Release', '-p:Platform=x64',
        "-p:RuntimeIdentifier=$Rid", '-p:SelfContained=true',
        "-p:PublishDir=$PublishDir"
    )

    # Visual Studio's MSBuild: plain 'dotnet' trips over the WinUI resource step (ExpandPriContent) on this project
    $msbuild = Find-MSBuild
    if ($msbuild) {
        Write-Host "Using $msbuild"
        & $msbuild @buildArgs
    } else {
        Warn "Visual Studio's MSBuild wasn't found, trying 'dotnet msbuild'. If it fails on ExpandPriContent, install Visual Studio with the Windows App SDK / WinUI workload."
        & dotnet msbuild @buildArgs
    }
    if ($LASTEXITCODE -ne 0) { Fail "The build failed (exit code $LASTEXITCODE)." }
}

# Never ship user data that might be sitting next to the exe, or debug symbols (.pdb) users don't need
foreach ($name in @('config.json', 'SoundBar.files')) {
    $p = Join-Path $PublishDir $name
    if (Test-Path $p) { Remove-Item -Force $p }
}
Get-ChildItem -Path $PublishDir -Filter '*.log' -File -ErrorAction SilentlyContinue | Remove-Item -Force
Get-ChildItem -Path $PublishDir -Filter '*.pdb' -File -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force
$bg = Join-Path $PublishDir 'Backgrounds'
if (Test-Path $bg) { Remove-Item -Recurse -Force $bg }

foreach ($required in @('SoundBar.exe', 'SoundBarTaskbar.exe')) {
    if (-not (Test-Path (Join-Path $PublishDir $required))) { Fail "$required is missing from the build output in $PublishDir." }
}
if (-not (Test-Path (Join-Path $PublishDir 'resources.pri'))) { Warn 'resources.pri is missing from the build output. WinUI needs it, so check the build before uploading.' }

# --- Zip -----------------------------------------------------------------------------------------
Step "Zipping to $ZipPath"
foreach ($p in @($ZipPath, $SigPath)) { if (Test-Path $p) { Remove-Item -Force $p } }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
# Files go at the root of the zip (no folder around them): winget's manifest points at SoundBar.exe there.
[System.IO.Compression.ZipFile]::CreateFromDirectory($PublishDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $fileCount = $archive.Entries.Count
    $hasExe = @($archive.Entries | Where-Object { $_.FullName -eq 'SoundBar.exe' }).Count -gt 0
} finally { $archive.Dispose() }
if (-not $hasExe) { Fail 'SoundBar.exe is not at the root of the zip.' }
$sizeMb = [math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
Write-Host "$fileCount files, $sizeMb MB"

# --- Sign ----------------------------------------------------------------------------------------
Step 'Signing with ReleaseTools\UpdateSigner'
$signStarted = Get-Date
$oldRollForward = $env:DOTNET_ROLL_FORWARD
# UpdateSigner targets net8.0; this lets it run on a newer .NET if 8 isn't installed
$env:DOTNET_ROLL_FORWARD = 'Major'
Push-Location $SignerDir
try {
    & dotnet run --configuration Release -- $ZipPath
    if ($LASTEXITCODE -ne 0) { Fail "UpdateSigner failed (exit code $LASTEXITCODE)." }
} finally {
    Pop-Location
    $env:DOTNET_ROLL_FORWARD = $oldRollForward
}
if (-not (Test-Path $SigPath) -or (Get-Item $SigPath).LastWriteTime -lt $signStarted.AddSeconds(-2)) {
    Fail "UpdateSigner didn't write $SigPath. Check its output above."
}

# --- Verify with the app's own public key --------------------------------------------------------
Step "Checking the signature against UpdateService.PublicKeyBase64"
$keyMatch = [regex]::Match($source, 'PublicKeyBase64\s*=\s*"([^"]+)"')
if (-not $keyMatch.Success) { Fail 'Could not find PublicKeyBase64 in UpdateService.cs.' }
$publicXml = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($keyMatch.Groups[1].Value))

$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$sha = [System.Security.Cryptography.SHA256]::Create()
try {
    $rsa.FromXmlString($publicXml)
    $stream = [IO.File]::OpenRead($ZipPath)
    try { $hash = $sha.ComputeHash($stream) } finally { $stream.Dispose() }
    $sigBytes = [Convert]::FromBase64String([IO.File]::ReadAllText($SigPath))
    $valid = $rsa.VerifyHash($hash, [System.Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'), $sigBytes)
} finally { $rsa.Dispose(); $sha.Dispose() }

if (-not $valid) {
    Fail 'The signature does NOT match the public key in UpdateService.cs. private.key is the wrong key. Do not upload this release.'
}
Write-Host 'Signature is valid: the app will accept this update.' -ForegroundColor Green

# --- Done ----------------------------------------------------------------------------------------
$sha256 = (Get-FileHash -Algorithm SHA256 $ZipPath).Hash
Write-Host ''
Write-Host "Release $Version is ready in $OutputDir" -ForegroundColor Green
Write-Host "  $BaseName.zip   SHA256 $sha256"
Write-Host "  $BaseName.sig"
Write-Host ''
Write-Host 'Next, by hand:'
Write-Host "  1. Create the GitHub release tagged $Version and upload BOTH files, keeping their names."
Write-Host '  2. Once it is published, run scripts\submit-winget.cmd to send it to winget.'

if (Ask-YesNo 'Open the folder?') { Start-Process explorer.exe $OutputDir }
