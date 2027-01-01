# MarinRGB

A lightweight, native Windows suite for RGB lighting, PWM fan curves, and hardware telemetry — built with .NET 10 and WPF, with zero ads, zero telemetry, and no bloated vendor suites running in the background.

## Features

- **Direct USB HID RGB Control:** Talks directly to supported hardware without needing Armoury Crate, iCUE, G HUB, Synapse, or NGENUITY running.
- **Built-In Lighting Effects:** Static, Breathing, Temp-Reactive, Smooth Gradient, Rainbow, and Off — plus **Write All to ROM** for devices with onboard memory.
- **PWM Fan Curves & Telemetry:** Custom fan curves and live sensor readings powered by `LibreHardwareMonitorLib` and the HVCI-compatible **PawnIO** driver, with a 20% minimum duty safety floor and one-click **Restore Fans to BIOS Auto**.
- **Background Windows Service (`MarinRGBService`):** Keeps your lighting profiles and fan curves active at system boot and while the UI is closed.
- **Vendor Conflict Detector:** Identifies conflicting vendor RGB/fan background services and lets you stop them directly from the app.
- **System Tray Quick Controls:** Switch profiles, apply lighting presets, toggle RGB, write to ROM, or restore BIOS Auto right from the tray icon.

## Supported Hardware Modules

MarinRGB uses a modular plugin architecture (`src/Modules/`). Built-in modules currently include:

| Module | Hardware | Onboard Save |
| :--- | :--- | :--- |
| **ASUS Aura** | ASUS ROG STRIX Aura motherboard USB controller (`0B05:1939`) | Yes |
| **Corsair Node Pro** | Corsair Lighting Node Pro 2-channel ARGB controller (`1B1C:0C0B`) | Yes |
| **Logitech HID++** | Logitech PRO X TKL via LIGHTSPEED receiver (`046D:C547`) | Yes |
| **HyperX QuadCast** | HyperX QuadCast S (`0951:171F`) | Yes |
| **AMD Radeon LED** | Cooler Master AMD Radeon RX 6000 reference USB LED (`2516:014D`) | Yes |
| **Razer Chroma** | Razer Goliathus Extended Chroma (`1532:0C02`) | Software (re-applied at logon) |
| **LibreHardwareMonitor** | CPU/GPU/motherboard telemetry & NCT6798D PWM fan control (via PawnIO) | — |

## Requirements

- **OS:** 64-bit Windows 10 or Windows 11 (`win-x64`)
- **Runtime:** Bundled inside the `.msi` installer (no separate .NET runtime required)
- **Optional Driver:** [PawnIO](https://github.com/namazso/PawnIO.Setup) (Authenticode-signed, Windows 11 HVCI-compatible kernel driver for Ryzen temps and motherboard fan control; can be installed automatically during setup)

## Installation

1. Download the latest `MarinRGB-<version>-x64.msi` from [GitHub Releases](https://github.com/zaccmarin/MarinRGB/releases).
2. *(Optional)* Verify the SHA-256 checksum against `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\MarinRGB-1.0.8-x64.msi -Algorithm SHA256
   ```
3. Run the `.msi` installer.
   > **Windows SmartScreen note:** MarinRGB is an independent open-source project built via GitHub Actions without a paid code-signing certificate. If Windows Defender SmartScreen prompts *"Windows protected your PC"*, click **More info → Run anyway**, or inspect and build the code directly from source below.

## Building from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows x64.

```powershell
# Restore, build, and run all unit tests
dotnet test MarinRGB.sln -c Release

# Build the self-contained WiX v6 MSI installer + SHA-256 checksum
.\scripts\build-msi.ps1
```

The installer is output to `dist\MarinRGB-<version>-x64.msi`.

## Project Structure

- `src/MarinRGB.App` — WPF desktop application and system tray client
- `src/MarinRGB.Service` — Background Windows Service (`MarinRGBService`)
- `src/MarinRGB.Core` — Lighting pipeline, cooling engine, profiles, and Windows integration
- `src/MarinRGB.Abstractions` / `MarinRGB.Abstractions.Wpf` — Plugin contracts and shared models
- `src/MarinRGB.Infrastructure.Hid` — HidSharp USB HID transport layer
- `src/Modules/` — Modular device, effect, and telemetry plugins
- `installer/MarinRGB.Installer` — WiX v6 `.msi` installer project
- `tests/` — Core, architecture guard, and module protocol unit tests

## License

MarinRGB is licensed under the [MIT License](LICENSE).

Built with open-source libraries including [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0), [HidSharp](https://www.zer7.com/software/hidsharp) (Apache-2.0), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT), and [H.NotifyIcon.Wpf](https://github.com/HavenDV/H.NotifyIcon) (MIT).
