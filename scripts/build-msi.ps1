[CmdletBinding()]
param(
    [switch]$FrameworkDependent,
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root "dist\stage"
$outDir = Join-Path $root "dist"

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$propsXml = Get-Content (Join-Path $root "Directory.Build.props") -Raw
    $Version = $propsXml.Project.PropertyGroup.VersionPrefix
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not read <VersionPrefix> from Directory.Build.props."
    }
}

Write-Host "=== MarinRGB MSI Build Pipeline (v$Version) ===" -ForegroundColor Cyan
Write-Host "Root:    $root"
Write-Host "Stage:   $stage"
Write-Host "Version: $Version"

if (Test-Path $stage) {
    Remove-Item $stage -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "`n[1/3] Publishing MarinRGB.App (win-x64, self-contained=$selfContained)..."
dotnet publish (Join-Path $root "src\MarinRGB.App\MarinRGB.App.csproj") `
    -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=false `
    "-p:VersionPrefix=$Version" `
    -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to publish MarinRGB.App" }

Write-Host "`n[2/3] Publishing MarinRGB.Service into unified stage (shared runtime & modules)..."
dotnet publish (Join-Path $root "src\MarinRGB.Service\MarinRGB.Service.csproj") `
    -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=false `
    "-p:VersionPrefix=$Version" `
    -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to publish MarinRGB.Service" }

Write-Host "`n[3/3] Building WiX v6 MSI Installer (v$Version)..."
$wixOutDir = Join-Path $root "installer\MarinRGB.Installer\bin\Release"
if (Test-Path $wixOutDir) {
    Remove-Item $wixOutDir -Recurse -Force
}
$wixProj = Join-Path $root "installer\MarinRGB.Installer\MarinRGB.Installer.wixproj"
dotnet build $wixProj -c Release "-p:StageDir=$stage" "-p:MarinRgbVersion=$Version" --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to build WiX MSI installer" }

$builtMsi = Join-Path $wixOutDir "MarinRGB-$Version-x64.msi"
if (-not (Test-Path $builtMsi)) {
    $builtMsi = (Get-ChildItem $wixOutDir -Filter "*.msi" -Recurse | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1)?.FullName
}
if (-not $builtMsi -or -not (Test-Path $builtMsi)) {
    throw "MSI build completed but no .msi file was found in installer output."
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$finalMsi = Join-Path $outDir "MarinRGB-$Version-x64.msi"
Copy-Item $builtMsi $finalMsi -Force

$hash = (Get-FileHash -Path $finalMsi -Algorithm SHA256).Hash.ToLowerInvariant()
$msiFileName = Split-Path -Leaf $finalMsi
$checksumPath = "$finalMsi.sha256"
Set-Content -Path $checksumPath -Value "$hash  $msiFileName" -Encoding Ascii -NoNewline

$sizeMb = [Math]::Round((Get-Item $finalMsi).Length / 1MB, 2)
Write-Host "`nSUCCESS: Built $finalMsi ($sizeMb MB)" -ForegroundColor Green
Write-Host "SHA-256: $hash ($checksumPath)" -ForegroundColor DarkGray
