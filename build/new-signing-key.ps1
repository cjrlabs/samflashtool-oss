<#
.SYNOPSIS
  Creates the update signing key (once) or restores it from the backup on a new release machine.

.DESCRIPTION
  The app only installs updates whose feed (releases.<channel>.json) is signed with this key.
  - Private key: %APPDATA%\SamFlashTool-release\update-signing.key, encrypted with DPAPI for the
    current Windows user. Never commit it, never upload it.
  - Backup: update-signing-backup.pem next to it, encrypted with a password you choose. Keep a copy
    outside this PC (password manager, USB stick). Without key or backup no further updates can be
    published for installed apps.
  - Public key: build/update-signing.pub (commit it; the app embeds it at build time).

.EXAMPLE
  pwsh build/new-signing-key.ps1
  pwsh build/new-signing-key.ps1 -Restore D:\backup\update-signing-backup.pem
#>
[CmdletBinding()]
param(
    [string]$Restore
)

$ErrorActionPreference = 'Stop'
$keyDir = Join-Path $env:APPDATA 'SamFlashTool-release'
$keyFile = Join-Path $keyDir 'update-signing.key'
$backupFile = Join-Path $keyDir 'update-signing-backup.pem'
$pubFile = Join-Path $PSScriptRoot 'update-signing.pub'

if (Test-Path $keyFile) {
    throw "A signing key already exists ($keyFile). Replacing it would stop updates for every installed app, so this script never overwrites it."
}

function Read-Password([string]$prompt) {
    $secure = Read-Host -AsSecureString $prompt
    $plain = [System.Net.NetworkCredential]::new('', $secure).Password
    if ($plain.Length -lt 12) { throw 'Use at least 12 characters.' }
    return $plain
}

$ecdsa = [System.Security.Cryptography.ECDsa]::Create()
try {
    if ($Restore) {
        $password = Read-Password 'Backup password'
        $ecdsa.ImportFromEncryptedPem((Get-Content $Restore -Raw), $password)
    }
    else {
        $ecdsa.GenerateKey([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        $password = Read-Password 'Choose a backup password (min. 12 characters)'
        $again = Read-Password 'Repeat the backup password'
        if ($password -ne $again) { throw 'The passwords do not match.' }
    }

    New-Item -ItemType Directory -Force $keyDir | Out-Null
    $pkcs8 = $ecdsa.ExportPkcs8PrivateKey()
    $protected = [System.Security.Cryptography.ProtectedData]::Protect($pkcs8, $null, 'CurrentUser')
    [System.IO.File]::WriteAllBytes($keyFile, $protected)
    [Array]::Clear($pkcs8)

    if (-not $Restore) {
        $pbe = [System.Security.Cryptography.PbeParameters]::new(
            [System.Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,
            [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            600000)
        Set-Content -Path $backupFile -Value $ecdsa.ExportEncryptedPkcs8PrivateKeyPem($password, $pbe) -NoNewline
    }

    $public = [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo())
    if ($Restore -and (Test-Path $pubFile) -and ((Get-Content $pubFile -Raw).Trim() -ne $public)) {
        Remove-Item $keyFile
        throw "The backup does not belong to the public key in $pubFile."
    }
    Set-Content -Path $pubFile -Value $public -NoNewline
}
finally {
    $ecdsa.Dispose()
}

Write-Host "Private key (DPAPI):  $keyFile"
if (-not $Restore) {
    Write-Host "Backup (password):    $backupFile   <- copy this somewhere safe outside this PC"
}
Write-Host "Public key:           $pubFile   <- commit this file"
