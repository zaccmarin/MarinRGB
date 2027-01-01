<#
.SYNOPSIS
    Verifies Authenticode digital signatures and SHA-256 checksums for a MarinRGB release MSI
    and (optionally) staged or installed first-party MarinRGB binaries.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$MsiPath,

    [string]$StageDir,

    [switch]$RequireTrusted
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $MsiPath)) {
    throw "MSI file not found: $MsiPath"
}

$resolvedMsi = (Resolve-Path $MsiPath).Path
$msiName = Split-Path -Leaf $resolvedMsi
$failures = New-Object System.Collections.Generic.List[string]

function Test-FileSignature {
    param([string]$FilePath)

    $sig = Get-AuthenticodeSignature -FilePath $FilePath
    $name = Split-Path -Leaf $FilePath
    $hasCert = $null -ne $sig.SignerCertificate
    $subject = if ($hasCert) { $sig.SignerCertificate.Subject } else { "<none>" }
    $tsa = if ($sig.TimeStamperCertificate) { $sig.TimeStamperCertificate.Subject } else { "<none>" }

    $color = switch ($sig.Status) {
        'Valid' { 'Green' }
        'UnknownError' { if ($hasCert -and -not $RequireTrusted) { 'Yellow' } else { 'Red' } }
        default { 'Red' }
    }

    Write-Host ("  [{0,-13}] {1}" -f $sig.Status, $name) -ForegroundColor $color
    Write-Host ("                  Signer:    {0}" -f $subject) -ForegroundColor DarkGray
    Write-Host ("                  Timestamp: {0}" -f $tsa) -ForegroundColor DarkGray

    if (-not $hasCert -or $sig.Status -eq 'NotSigned') {
        $failures.Add("$name is NOT signed.")
        return
    }

    if ($sig.Status -eq 'HashMismatch') {
        $failures.Add("$name has a corrupted signature (HashMismatch).")
        return
    }

    if ($RequireTrusted -and $sig.Status -ne 'Valid') {
        $failures.Add("$name signature is not trusted (Status=$($sig.Status): $($sig.StatusMessage)).")
    }
}

Write-Host "=== MarinRGB Release Verification ===" -ForegroundColor Cyan

# 1. Verify checksum if .sha256 sidecar exists
$checksumFile = "$resolvedMsi.sha256"
if (Test-Path $checksumFile) {
    $expectedLine = (Get-Content $checksumFile -Raw).Trim()
    $expectedHash = ($expectedLine -split '\s+')[0].ToLowerInvariant()
    $actualHash = (Get-FileHash -Path $resolvedMsi -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expectedHash -ne $actualHash) {
        $failures.Add("SHA-256 mismatch for $msiName (expected $expectedHash, got $actualHash).")
        Write-Host "  [CHECKSUM FAIL] $msiName" -ForegroundColor Red
    }
    else {
        Write-Host "  [CHECKSUM OK  ] $msiName ($actualHash)" -ForegroundColor Green
    }
}

# 2. Verify MSI signature
Write-Host "`nMSI Package Signature:" -ForegroundColor Cyan
Test-FileSignature -FilePath $resolvedMsi

# 3. Optionally verify first-party staged/installed binaries
if (-not [string]::IsNullOrWhiteSpace($StageDir)) {
    if (-not (Test-Path $StageDir)) {
        throw "StageDir not found: $StageDir"
    }

    $peFiles = Get-ChildItem -Path $StageDir -File |
        Where-Object { ($_.Name -like "MarinRGB*.exe") -or ($_.Name -like "MarinRGB*.dll") } |
        Sort-Object Name

    if (-not $peFiles -or $peFiles.Count -eq 0) {
        $failures.Add("No MarinRGB*.exe or MarinRGB*.dll files found in $StageDir.")
    }
    else {
        Write-Host "`nFirst-Party Binary Signatures ($($peFiles.Count) files):" -ForegroundColor Cyan
        foreach ($f in $peFiles) {
            Test-FileSignature -FilePath $f.FullName
        }
    }
}

if ($failures.Count -gt 0) {
    Write-Host "`nVerification FAILED:" -ForegroundColor Red
    foreach ($msg in $failures) {
        Write-Host "  - $msg" -ForegroundColor Red
    }
    exit 1
}

if (-not $RequireTrusted) {
    Write-Host "`nSignature structure verified (note: pass -RequireTrusted to enforce publicly trusted CA chain)." -ForegroundColor Yellow
}
else {
    Write-Host "`nAll signatures verified against trusted Windows root store!" -ForegroundColor Green
}
