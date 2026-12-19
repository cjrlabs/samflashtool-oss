<#
.SYNOPSIS
  Builds a release: Native AOT publish, Velopack packages (+ delta), signed feed.

.DESCRIPTION
  Output: artifacts/releases/stable/. Upload the files the script lists as assets of a GitHub release in
  cjrlabs/SamFlashTool-OSS (by hand). The app reads releases/latest/download/, i.e. the newest release that is
  not a pre-release.

  A version with a pre-release tag (1.1.0-beta.1) is a beta: publish it as a GitHub pre-release, then
  installed apps never see it. There is only one Velopack channel ("stable").

  Needs the signing key (build/new-signing-key.ps1) and Visual Studio "Desktop development with C++".

.EXAMPLE
  pwsh build/release.ps1 -Version 1.1.0 -ReleaseNotes notes.md
  pwsh build/release.ps1 -Version 1.2.0-beta.1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$')]
    [string]$Version,

    [string]$ReleaseNotes,

    # Where the previous release comes from (for the delta package). Same URL as AppLinks.LatestReleaseDownload.
    # Other values: the last cjrlabs.com release (https://cjrlabs.com/download/sft/) for the move to GitHub,
    # or a local test server.
    [string]$FeedUrl = 'https://github.com/cjrlabs/SamFlashTool-OSS/releases/latest/download/',

    # Only for local tests: keeps test packages out of artifacts/releases (the folder the real release uploads from).
    [string]$OutDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$Channel = 'stable'
$isBeta = $Version.Contains('-')
$packId = 'SamFlashTool.App'
$publishDir = Join-Path $root 'artifacts/publish'
$outDir = if ($OutDir) { [System.IO.Path]::GetFullPath($OutDir) } else { Join-Path $root "artifacts/releases/$Channel" }
$keyFile = Join-Path $env:APPDATA 'SamFlashTool-release/update-signing.key'
$pubFile = Join-Path $PSScriptRoot 'update-signing.pub'

function Invoke-Checked([scriptblock]$command, [string]$what) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

# --- Preconditions -----------------------------------------------------------------------------
if (-not (Test-Path $keyFile)) { throw "No signing key. Run build/new-signing-key.ps1 first." }
if (-not (Test-Path $pubFile)) { throw "build/update-signing.pub is missing; the app would ship without update checks." }

$ecdsa = [System.Security.Cryptography.ECDsa]::Create()
$pkcs8 = [System.Security.Cryptography.ProtectedData]::Unprotect([System.IO.File]::ReadAllBytes($keyFile), $null, 'CurrentUser')
$ecdsa.ImportPkcs8PrivateKey($pkcs8, [ref]$null)
[Array]::Clear($pkcs8)
$publicFromKey = [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo())
if ($publicFromKey -ne (Get-Content $pubFile -Raw).Trim()) {
    throw 'The signing key does not match build/update-signing.pub.'
}

$dirty = git -C $root status --porcelain
if ($dirty) { Write-Warning 'The working tree has uncommitted changes; the release will contain them.' }

# --- Build -------------------------------------------------------------------------------------
$installer = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer'
if ((Test-Path $installer) -and ($env:PATH -notlike "*$installer*")) { $env:PATH = "$installer;$env:PATH" }

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
Invoke-Checked { dotnet publish (Join-Path $root 'src/SamLoader.Gui') -c Release -r win-x64 -o $publishDir "/p:Version=$Version" } 'dotnet publish'

# --- Package -----------------------------------------------------------------------------------
New-Item -ItemType Directory -Force $outDir | Out-Null

# The previous release is needed to build a delta package. The very first release has none.
Invoke-Checked { dotnet vpk download http --url $FeedUrl --channel $Channel -o $outDir --allowEmptyChannel } 'vpk download'
$started = Get-Date

# --runtime: without it vpk assumes x86 for the setup and package metadata.
$packArgs = @('pack', '-u', $packId, '-v', $Version, '-p', $publishDir, '-e', 'SamFlashTool.exe', '--runtime', 'win-x64',
    '--packTitle', 'SamFlashTool', '--packAuthors', 'CJR Labs', '--channel', $Channel, '-o', $outDir)
# Until there is an app icon, Velopack uses its default one.
$icon = Join-Path $root 'src/SamLoader.Gui/Assets/app.ico'
if (Test-Path $icon) { $packArgs += @('--icon', $icon) }
if ($ReleaseNotes) { $packArgs += @('--releaseNotes', (Resolve-Path $ReleaseNotes)) }
Invoke-Checked { dotnet vpk @packArgs } 'vpk pack'

# --- Sign the feed -----------------------------------------------------------------------------
$feed = Join-Path $outDir "releases.$Channel.json"
$bytes = [System.IO.File]::ReadAllBytes($feed)
$signature = $ecdsa.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
    [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
Set-Content -Path "$feed.sig" -Value ([Convert]::ToBase64String($signature)) -NoNewline

# Same check the app does, with the public key the app embeds.
$verify = [System.Security.Cryptography.ECDsa]::Create()
$verify.ImportSubjectPublicKeyInfo([Convert]::FromBase64String((Get-Content $pubFile -Raw).Trim()), [ref]$null)
if (-not $verify.VerifyData($bytes, $signature, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)) {
    throw 'Signature self-check failed.'
}
$verify.Dispose()
$ecdsa.Dispose()

# --- What to upload ----------------------------------------------------------------------------
# Only what this run made: the app reads releases/latest/download/, so a GitHub release must hold the
# full package, the delta to the previous version, Setup, Portable and the signed feed.
$files = Get-ChildItem $outDir -File | Where-Object { $_.LastWriteTime -ge $started } | Sort-Object Name
$missing = @("releases.$Channel.json", "releases.$Channel.json.sig") | Where-Object { $_ -notin $files.Name }
if ($missing) { throw "Not written by this run: $($missing -join ', ')" }
Write-Host ''
Write-Host "Release $Version is ready in $outDir" -ForegroundColor Green
Write-Host 'Before uploading: check the Setup and the exe on VirusTotal.'
Write-Host ''
Write-Host 'GitHub (cjrlabs/SamFlashTool-OSS -> Releases -> Draft a new release):'
Write-Host "  Tag $Version (no 'v'), release notes from the notes file, and as assets exactly these files:"
$files | ForEach-Object { Write-Host ("     {0}  ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB)) }
if ($isBeta) {
    Write-Host '  Tick "Set as a pre-release". Otherwise every installed app updates to this beta.' -ForegroundColor Yellow
} else {
    Write-Host '  Leave "Set as a pre-release" unticked and keep "Set as the latest release" ticked.'
}
Write-Host '  Publish only after all assets have finished uploading.'
if ($FeedUrl -like '*cjrlabs.com*') {
    Write-Host ''
    Write-Host "Bridge release: also upload to $FeedUrl via FTP, packages and Setup first," -ForegroundColor Yellow
    Write-Host "  releases.$Channel.json and releases.$Channel.json.sig last." -ForegroundColor Yellow
}
