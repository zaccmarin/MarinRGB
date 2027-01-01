<#
.SYNOPSIS
    Creates a temporary self-signed Authenticode code-signing certificate in Cert:\CurrentUser\My
    strictly for local build/signing pipeline verification.

.NOTES
    NEVER distribute binaries signed with a self-signed certificate as public releases.
    Public releases are signed via GitHub Actions + SignPath Foundation.
#>
[CmdletBinding()]
param(
    [string]$Subject = "CN=MarinRGB Local Dev Test",
    [int]$ValidDays = 365
)

$ErrorActionPreference = 'Stop'

Write-Warning "This creates a SELF-SIGNED development certificate for local testing only. Other PCs will still show 'Unknown Publisher'."

$cert = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -NotAfter (Get-Date).AddDays($ValidDays)

Write-Host "`nCreated local test code-signing certificate:" -ForegroundColor Green
Write-Host "  Subject:    $($cert.Subject)"
Write-Host "  Thumbprint: $($cert.Thumbprint)"
Write-Host "  Expires:    $($cert.NotAfter)"
Write-Host "`nTest signing locally with:" -ForegroundColor Cyan
Write-Host "  .\scripts\build-msi.ps1 -Sign -CertThumbprint $($cert.Thumbprint)"
Write-Host "`nRemove this test certificate when done:" -ForegroundColor DarkGray
Write-Host "  Remove-Item Cert:\CurrentUser\My\$($cert.Thumbprint)"

return $cert
