[CmdletBinding()]
param(
    [switch]$FrameworkDependent,
    [string]$Version,
    [switch]$Sign,
    [string]$CertThumbprint,
    [string]$PfxPath,
    [string]$PfxPassword,
    [string]$TimestampUrl = "http://timestamp.digicert.com",
    [switch]$SkipTimestamp,
    [string]$SignToolPath,
    [switch]$RequireTrustedSignature
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root "dist\stage"
$outDir = Join-Path $root "dist"

function Resolve-SignTool {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path $ExplicitPath)) {
            throw "Specified SignToolPath does not exist: $ExplicitPath"
        }
        return (Resolve-Path $ExplicitPath).Path
    }

    $inPath = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($inPath) {
        return $inPath.Source
    }

    $kits = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object {
            $verFolder = Split-Path (Split-Path $_.DirectoryName -Parent) -Leaf
            try { [version]$verFolder } catch { [version]"0.0.0.0" }
        } -Descending

    if ($kits -and $kits.Count -gt 0) {
        return $kits[0].FullName
    }

    throw "signtool.exe was not found. Install the Windows 10/11 SDK or pass -SignToolPath."
}

function Invoke-CodeSign {
    param(
        [string]$ToolPath,
        [string[]]$FilePaths,
        [string]$Description = "MarinRGB"
    )

    if (-not $FilePaths -or $FilePaths.Count -eq 0) {
        return
    }

    $effectivePfxPassword = if (-not [string]::IsNullOrWhiteSpace($PfxPassword)) {
        $PfxPassword
    } else {
        $env:MARINRGB_PFX_PASSWORD
    }

    $baseArgs = @(
        "sign",
        "/fd", "SHA256",
        "/d", $Description,
        "/du", "https://github.com/zaccmarin/MarinRGB"
    )

    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        if (-not (Test-Path $PfxPath)) {
            throw "PFX certificate file not found: $PfxPath"
        }
        $baseArgs += @("/f", (Resolve-Path $PfxPath).Path)
        if (-not [string]::IsNullOrWhiteSpace($effectivePfxPassword)) {
            $baseArgs += @("/p", $effectivePfxPassword)
        }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($CertThumbprint)) {
        $cleanThumb = ($CertThumbprint -replace '\s+', '').ToUpperInvariant()
        $baseArgs += @("/sha1", $cleanThumb)
    }
    else {
        # Auto-select the best matching code signing cert from the certificate store
        $baseArgs += @("/a")
    }

    $timestampServers = if ($SkipTimestamp) {
        @($null)
    } else {
        @($TimestampUrl, "http://timestamp.sectigo.com") | Select-Object -Unique
    }

    $signed = $false
    $lastError = ""
    foreach ($tsa in $timestampServers) {
        $signArgs = @($baseArgs)
        if ($tsa) {
            $signArgs += @("/tr", $tsa, "/td", "SHA256")
        }
        $signArgs += $FilePaths

        & $ToolPath @signArgs
        if ($LASTEXITCODE -eq 0) {
            $signed = $true
            break
        }
        $lastError = "signtool exited with code $LASTEXITCODE (TSA: $(if ($tsa) { $tsa } else { 'none' }))"
        if ($tsa) {
            Write-Warning "Signing attempt with timestamp server '$tsa' failed. Trying fallback if available..."
        }
    }

    if (-not $signed) {
        throw "Authenticode signing failed: $lastError"
    }
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$propsXml = Get-Content (Join-Path $root "Directory.Build.props") -Raw
    $Version = $propsXml.Project.PropertyGroup.VersionPrefix
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not read <VersionPrefix> from Directory.Build.props."
    }
}

$resolvedSignTool = $null
if ($Sign) {
    $resolvedSignTool = Resolve-SignTool -ExplicitPath $SignToolPath
}

Write-Host "=== MarinRGB MSI Build Pipeline (v$Version) ===" -ForegroundColor Cyan
Write-Host "Root:     $root"
Write-Host "Stage:    $stage"
Write-Host "Version:  $Version"
Write-Host "Signing:  $(if ($Sign) { "ENABLED ($resolvedSignTool)" } else { "DISABLED (unsigned build)" })"

if (Test-Path $stage) {
    Remove-Item $stage -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "`n[1/5] Publishing MarinRGB.App (win-x64, self-contained=$selfContained)..."
dotnet publish (Join-Path $root "src\MarinRGB.App\MarinRGB.App.csproj") `
    -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=false `
    "-p:VersionPrefix=$Version" `
    -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to publish MarinRGB.App" }

Write-Host "`n[2/5] Publishing MarinRGB.Service into unified stage (shared runtime & modules)..."
dotnet publish (Join-Path $root "src\MarinRGB.Service\MarinRGB.Service.csproj") `
    -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=false `
    "-p:VersionPrefix=$Version" `
    -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to publish MarinRGB.Service" }

if ($Sign) {
    Write-Host "`n[3/5] Signing first-party MarinRGB binaries before packaging MSI..."
    $firstPartyBinaries = Get-ChildItem -Path $stage -File |
        Where-Object {
            ($_.Name -like "MarinRGB*.exe") -or ($_.Name -like "MarinRGB*.dll")
        } |
        Sort-Object Name |
        Select-Object -ExpandProperty FullName

    if (-not $firstPartyBinaries -or $firstPartyBinaries.Count -eq 0) {
        throw "No MarinRGB executables or DLLs found in $stage to sign."
    }

    Write-Host "Signing $($firstPartyBinaries.Count) first-party PE files..."
    Invoke-CodeSign -ToolPath $resolvedSignTool -FilePaths $firstPartyBinaries -Description "MarinRGB v$Version"
}
else {
    Write-Host "`n[3/5] Skipping inner binary signing (-Sign not specified)."
}

Write-Host "`n[4/5] Building WiX v6 MSI Installer (v$Version)..."
$wixProj = Join-Path $root "installer\MarinRGB.Installer\MarinRGB.Installer.wixproj"
dotnet build $wixProj -c Release "-p:StageDir=$stage" "-p:MarinRgbVersion=$Version" --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to build WiX MSI installer" }

$builtMsi = Join-Path $root "installer\MarinRGB.Installer\bin\Release\MarinRGB-$Version-x64.msi"
if (-not (Test-Path $builtMsi)) {
    $builtMsi = (Get-ChildItem (Join-Path $root "installer\MarinRGB.Installer\bin\Release") -Filter "*.msi" -Recurse | Select-Object -First 1)?.FullName
}
if (-not $builtMsi -or -not (Test-Path $builtMsi)) {
    throw "MSI build completed but no .msi file was found in installer output."
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$finalMsi = Join-Path $outDir "MarinRGB-$Version-x64.msi"
Copy-Item $builtMsi $finalMsi -Force

if ($Sign) {
    Write-Host "`n[5/5] Signing MSI installer and verifying signatures..."
    Invoke-CodeSign -ToolPath $resolvedSignTool -FilePaths @($finalMsi) -Description "MarinRGB v$Version Installer"

    $verifyScript = Join-Path $PSScriptRoot "verify-release.ps1"
    if (Test-Path $verifyScript) {
        $verifyParams = @{
            MsiPath  = $finalMsi
            StageDir = $stage
        }
        if ($RequireTrustedSignature) {
            $verifyParams.RequireTrusted = $true
        }
        & $verifyScript @verifyParams
    }
}
else {
    Write-Host "`n[5/5] Skipping MSI signing (-Sign not specified)."
}

# Always write a SHA-256 checksum file alongside the final MSI
$hash = (Get-FileHash -Path $finalMsi -Algorithm SHA256).Hash.ToLowerInvariant()
$msiFileName = Split-Path -Leaf $finalMsi
$checksumPath = "$finalMsi.sha256"
Set-Content -Path $checksumPath -Value "$hash  $msiFileName" -Encoding Ascii -NoNewline

$sizeMb = [Math]::Round((Get-Item $finalMsi).Length / 1MB, 2)
Write-Host "`nSUCCESS: Built $finalMsi ($sizeMb MB)" -ForegroundColor Green
Write-Host "SHA-256: $hash ($checksumPath)" -ForegroundColor DarkGray
