# MarinRGB

Modular native Windows RGB lighting, PWM fan curve, and hardware telemetry suite — with a lightweight background Windows Service and zero ads or bloat.

## Features

- **Native RGB Lighting Control:** Modular HID/device plugins for ASUS Aura, Corsair Node Pro, Logitech HID++, HyperX QuadCast, Razer Chroma, and AMD Radeon LEDs, plus built-in effects.
- **Cooling & Telemetry:** Custom PWM fan curves and hardware temperature/sensor monitoring powered by LibreHardwareMonitor.
- **Background Windows Service (`MarinRGBService`):** Applies your lighting profiles and fan curves at system boot and while the UI is closed.
- **Version-Aware Windows Installer (`.msi`):** Supports clean fresh installs, upgrades preserving profiles, repair/uninstall, optional High Priority UAC-free startup, and optional Authenticode-verified PawnIO driver installation.

## System Requirements

- **OS:** 64-bit Windows 10 or Windows 11 (`win-x64`)
- **Runtime:** Bundled (self-contained .NET 10 installer — no separate .NET installation required)
- **Optional Driver:** [PawnIO](https://github.com/namazso/PawnIO.Setup) (HVCI-compatible signed kernel driver, recommended for Ryzen CPU temperatures and motherboard fan control)

## Installation & Verification

Download the latest `MarinRGB-<version>-x64.msi` and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/zaccmarin/MarinRGB/releases).

Verify the checksum and digital signature in PowerShell before installing:

```powershell
Get-FileHash .\MarinRGB-1.0.8-x64.msi -Algorithm SHA256
Get-AuthenticodeSignature .\MarinRGB-1.0.8-x64.msi | Format-List Status, SignerCertificate, TimeStamperCertificate
```

## Building from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows x64.

```powershell
# Restore, build, and run all unit tests
dotnet test MarinRGB.sln -c Release

# Build the WiX v6 MSI installer + SHA-256 checksum
.\scripts\build-msi.ps1
```

The installer is output to `dist\MarinRGB-<version>-x64.msi`.

### Local Test Signing (Development Only)

To test the Authenticode signing pipeline locally before production CI signing:

```powershell
# 1. Create a temporary self-signed development certificate in your user store
.\scripts\new-test-cert.ps1

# 2. Build and sign binaries + MSI using that test cert thumbprint
.\scripts\build-msi.ps1 -Sign -CertThumbprint "<THUMBPRINT>"

# 3. Verify all signatures and SHA-256 checksum
.\scripts\verify-release.ps1 -MsiPath ".\dist\MarinRGB-1.0.8-x64.msi" -StageDir ".\dist\stage"
```

> **Note:** Self-signed certificates are strictly for local pipeline testing and will still display "Unknown Publisher" on other machines. Official public releases are signed via GitHub Actions and SignPath Foundation.

## Code Signing

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

See [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md) for full details on signed artifacts, build provenance, and team roles.

## License

MarinRGB is licensed under the [MIT License](LICENSE).

Third-party open-source libraries used include:
- [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0)
- [HidSharp](https://www.zer7.com/software/hidsharp) (Apache-2.0)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT)
- [H.NotifyIcon.Wpf](https://github.com/HavenDV/H.NotifyIcon) (MIT)
