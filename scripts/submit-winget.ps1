<#
.SYNOPSIS
    Sends a published SoundBar release to winget (microsoft/winget-pkgs) with wingetcreate.

.DESCRIPTION
    1. Asks you to sync your winget-pkgs fork with microsoft/winget-pkgs first.
    2. Checks the GitHub release exists and has the zip and sig.
    3. Writes the updated manifest to a folder on your Desktop and shows it.
    4. Only after you say yes, submits it (this opens a public pull request on microsoft/winget-pkgs).

    Run it after make-release, once the GitHub release is published.

.PARAMETER Version
    The version to submit, like v4.6.0. Defaults to CurrentVersion in UpdateService.cs.

.PARAMETER NoSubmit
    Only write the manifest, don't submit it.

.EXAMPLE
    .\scripts\submit-winget.ps1
    .\scripts\submit-winget.ps1 -Version v4.6.0 -NoSubmit
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$NoSubmit,
    [string]$PackageId = 'levon2805.SoundBar',
    [string]$ForkOwner = 'levon2805'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$RepoRoot          = Split-Path -Parent $PSScriptRoot
$UpdateServicePath = Join-Path $RepoRoot 'src\SoundBar\Services\UpdateService.cs'
$GitHubRepo        = 'levon2805/SoundBar'
$Architecture      = 'x64'

function Step([string]$Message) { Write-Host ''; Write-Host "==> $Message" -ForegroundColor Cyan }
function Warn([string]$Message) { Write-Host "WARNING: $Message" -ForegroundColor Yellow }
function Fail([string]$Message) { Write-Host ''; Write-Host "ERROR: $Message" -ForegroundColor Red; exit 1 }
function Ask-YesNo([string]$Question) {
    $answer = Read-Host "$Question [y/N]"
    return $answer -match '^(y|yes)$'
}

# --- Version -------------------------------------------------------------------------------------
if (-not $Version) {
    if (-not (Test-Path $UpdateServicePath)) { Fail "Can't find $UpdateServicePath. Pass -Version v1.2.3 instead." }
    $match = [regex]::Match((Get-Content -Raw $UpdateServicePath), 'CurrentVersion\s*=\s*"(v?\d+\.\d+\.\d+)"')
    if (-not $match.Success) { Fail 'Could not find CurrentVersion in UpdateService.cs. Pass -Version v1.2.3 instead.' }
    $Version = $match.Groups[1].Value
}
if (-not $Version.StartsWith('v')) { $Version = "v$Version" }
$WingetVersion = $Version.TrimStart('v')            # winget versions have no "v": 4.6.0
$ZipName       = "SoundBar-$Version-windows-$Architecture.zip"
$SigName       = "SoundBar-$Version-windows-$Architecture.sig"
$ZipUrl        = "https://github.com/$GitHubRepo/releases/download/$Version/$ZipName"
$NotesUrl      = "https://github.com/$GitHubRepo/releases/tag/$Version"

Write-Host "Package: $PackageId"
Write-Host "Version: $WingetVersion  (GitHub tag $Version)"

# --- wingetcreate ---------------------------------------------------------------------------------
if (-not (Get-Command wingetcreate -ErrorAction SilentlyContinue)) {
    Fail "wingetcreate isn't installed. Install it with:  winget install Microsoft.WingetCreate  then open a new terminal. The first time, run  wingetcreate token -s  to sign in to GitHub."
}

# --- Fork sync -----------------------------------------------------------------------------------
Step 'Sync your winget-pkgs fork first'
$forkUrl = "https://github.com/$ForkOwner/winget-pkgs"
Write-Host "Your fork: $forkUrl"
Write-Host "On that page click 'Sync fork', then 'Update branch', so it matches microsoft/winget-pkgs."
Write-Host "(winget-pkgs' main branch is called 'master'.)"
if (Ask-YesNo 'Open your fork in the browser now?') { Start-Process $forkUrl }
if (-not (Ask-YesNo "Is your fork synced with microsoft/winget-pkgs master?")) {
    Write-Host 'OK, sync it and run this again. Nothing was submitted.'
    exit 0
}

# --- GitHub release ------------------------------------------------------------------------------
Step "Checking the GitHub release $Version"
try {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$GitHubRepo/releases/tags/$Version" -Headers @{ 'User-Agent' = 'SoundBar-winget-script' } -TimeoutSec 20
} catch {
    Fail "There's no published GitHub release tagged $Version yet (or GitHub can't be reached). Publish it first, with $ZipName and $SigName."
}
if ($release.draft) { Fail "The $Version release is still a draft. Publish it first." }
if ($release.prerelease) { Warn "The $Version release is marked as a pre-release." }
$assetNames = @($release.assets | ForEach-Object { $_.name })
foreach ($needed in @($ZipName, $SigName)) {
    if ($assetNames -notcontains $needed) { Fail "The release has no $needed. It has: $($assetNames -join ', ')" }
}
$releaseDate = ([datetime]$release.published_at).ToString('yyyy-MM-dd')
Write-Host "Found $ZipName and $SigName, published $releaseDate."

# --- Make the manifest ---------------------------------------------------------------------------
$OutDir = Join-Path ([Environment]::GetFolderPath('Desktop')) "SoundBar-winget-$Version"
if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

Step 'Writing the updated manifest (downloads the zip to work out its hash)'
& wingetcreate update $PackageId --version $WingetVersion --urls $ZipUrl --release-notes-url $NotesUrl --release-date $releaseDate --out $OutDir
if ($LASTEXITCODE -ne 0) { Fail "wingetcreate update failed (exit code $LASTEXITCODE)." }

$installer = Get-ChildItem -Path $OutDir -Recurse -Filter "$PackageId.installer.yaml" | Select-Object -First 1
if (-not $installer) { Fail "wingetcreate didn't write a manifest into $OutDir." }
$ManifestDir = $installer.DirectoryName

Write-Host ''
Get-ChildItem -Path $ManifestDir -Filter '*.yaml' | ForEach-Object {
    Write-Host "----- $($_.Name) -----" -ForegroundColor DarkGray
    Get-Content $_.FullName | Write-Host
}
Write-Host ''
Write-Host "Manifest saved in $ManifestDir"

$installerText = Get-Content -Raw $installer.FullName
if ($installerText -notmatch [regex]::Escape($ZipUrl)) { Warn "The installer manifest doesn't point at $ZipUrl. Check it before submitting." }
if ($installerText -notmatch 'RelativeFilePath:\s*SoundBar\.exe') { Warn "The manifest no longer points at SoundBar.exe inside the zip. Check it before submitting." }

if ($NoSubmit) { Write-Host 'Not submitted (-NoSubmit).'; exit 0 }

# --- Submit --------------------------------------------------------------------------------------
Step 'Submit'
Write-Host 'This opens a public pull request on microsoft/winget-pkgs from your fork.'
if (-not (Ask-YesNo "Submit $PackageId $WingetVersion to winget now?")) {
    Write-Host "Not submitted. To send it later:  wingetcreate submit --prtitle `"New version: $PackageId version $WingetVersion`" `"$ManifestDir`""
    exit 0
}

& wingetcreate submit --prtitle "New version: $PackageId version $WingetVersion" $ManifestDir
if ($LASTEXITCODE -ne 0) { Fail "wingetcreate submit failed (exit code $LASTEXITCODE). If it's a sign-in problem, run  wingetcreate token -s  and try again." }

Write-Host ''
Write-Host 'Submitted. The pull request should open in your browser; winget bots validate it, usually within a day.' -ForegroundColor Green
