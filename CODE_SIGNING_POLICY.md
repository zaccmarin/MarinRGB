# Code Signing Policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

This document describes how official Windows release builds of **MarinRGB** published on [GitHub Releases](https://github.com/zaccmarin/MarinRGB/releases) are built, signed, and verified.

## Status

- **Target Publisher:** Official Windows releases are configured for Authenticode signing via **SignPath Foundation** (`SignPath Foundation` will appear as the verified publisher in Windows Explorer Digital Signatures and UAC prompts once enrollment is active).
- **Pre-Enrollment:** While the repository is preparing for public open-source release and SignPath Foundation approval, releases are marked as unsigned drafts or signed only with local development certificates for internal testing (never distributed as official public releases).

## Scope of Signed Artifacts

### Included in Official Release Signing
- The Windows Installer package: `MarinRGB-<version>-x64.msi`
- First-party MarinRGB executables inside the installer:
  - `MarinRGB.App.exe`
  - `MarinRGB.Service.exe`
- First-party MarinRGB assemblies inside the installer:
  - `MarinRGB.Abstractions.dll`
  - `MarinRGB.Abstractions.Wpf.dll`
  - `MarinRGB.App.dll`
  - `MarinRGB.Core.dll`
  - `MarinRGB.Infrastructure.Hid.dll`
  - `MarinRGB.Service.dll`
  - `MarinRGB.Module.*.dll`

### Excluded
- Pull request artifacts, branch builds, forks, and developer local builds are never signed with the production release certificate.
- Third-party runtime and NuGet binaries (such as the .NET runtime, `HidSharp`, `LibreHardwareMonitorLib`, and `H.NotifyIcon.Wpf`) retain their original upstream signatures or remain unsigned as shipped by their upstream packages.
- The optional **PawnIO** kernel driver is not bundled inside the MSI; if opted into by the user during installation, MarinRGB downloads the official upstream `PawnIO_setup.exe` over HTTPS and verifies its trusted Authenticode signature with Windows `WinVerifyTrust` before executing it.

## Build and Signing Provenance

- **Trusted Build Environment:** All official signed release artifacts are compiled, tested, and packaged exclusively on GitHub-hosted `windows-latest` runners via [.github/workflows/release.yml](.github/workflows/release.yml) from version tags (`v*.*.*`) in this repository. No official production binary is built or signed locally on a developer machine.
- **Key Protection:** The production signing private key is generated and stored exclusively inside SignPath's Hardware Security Module (HSM). Project maintainers have no access to the private key.
- **Release Approval:** Production signing requests are submitted via `signpath/github-action-submit-signing-request` and require explicit approval by a designated Signing Approver in SignPath before the signed artifact is released.
- **Integrity Verification:** Every GitHub Release includes a `SHA256SUMS.txt` checksum file alongside the signed `.msi`.

## Team Roles & Responsibilities

All accounts with repository write access or SignPath signing privileges have Multi-Factor Authentication (MFA) enforced.

| Role | Responsibilities | Maintainers |
| :--- | :--- | :--- |
| **Committers / Authors** | Author code, review changes, and publish version tags (`v*.*.*`). | `@zaccmarin` |
| **Reviewers** | Review pull requests and release changes prior to tagging. | `@zaccmarin` |
| **Signing Approvers** | Verify CI build provenance and approve production signing requests in SignPath. | `@zaccmarin` |

## Privacy

MarinRGB is a local desktop application with zero telemetry or user data collection. During automated releases, only public repository build metadata (commit SHA, GitHub Actions run provenance, and artifact hashes) is transmitted to SignPath.io for signing.

## Reporting Security or Integrity Issues

If you discover a security vulnerability, signature verification failure, or unexpected antivirus alert on an official release artifact, please report it via [GitHub Issues](https://github.com/zaccmarin/MarinRGB/issues).
