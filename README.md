# MarinRGB

Windows app for controlling RGB lighting, PWM fan curves, and hardware sensors without installing vendor software like Armoury Crate, iCUE, G HUB, Synapse, or NGENUITY.

Written in C# (.NET 10 / WPF) with a background Windows service (`MarinRGBService`) so lighting profiles and fan curves apply at boot and keep running after you close the window.

## Supported Hardware

### Motherboards (RGB & ARGB headers)
- **ASUS Aura USB:** ROG, TUF, Prime, and ProArt boards using Aura USB controllers (`0B05:18F3`, `1939`, `19AF`, `1AA6`, `1BED`), Aura Addressable controllers, and ROG Aura Terminal
- **Gigabyte / AORUS RGB Fusion 2.0:** IT8297, IT8950, IT5702, IT5711, and USB A100 controllers
- **ASRock Polychrome USB:** Polychrome USB motherboards (`26CE:01A2`) and DeskMini ARGB strips

### Peripherals & Controllers
- **Logitech G (HID++ 2.0):** Wired and LIGHTSPEED wireless mice, keyboards, headsets, and POWERPLAY mats. Features, device names, and zone counts are probed dynamically over HID++ 2.0 (`0x8070` / `0x8071` / `0x8081`).
- **Razer Chroma:** 100+ Extended Matrix USB devices across BlackWidow, Huntsman, Ornata, Cynosa, DeathStalker, DeathAdder, Viper, Basilisk, Cobra, Mamba, Naga, Tartarus, Firefly, Goliathus, Strider, Base Station, Mouse Dock, and Nommo lines.
- **HyperX:** QuadCast S (Kingston and HP revisions), DuoCast, Alloy Origins / Origins 60 / Origins 65 / Alloy Elite 2, and Pulsefire Surge / FPS Pro / Core / Haste.
- **Corsair:** Lighting Node Pro, Commander Pro, Lighting Node Core, LS100, LT100, Obsidian 1000D, and SPEC-OMEGA RGB.
- **AMD Radeon:** RX 6000 reference USB shroud LED (`2516:014D`).

### Cooling & Sensors
- CPU, GPU, and motherboard temperature telemetry plus PWM fan curves via [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) and [PawnIO](https://github.com/namazso/PawnIO.Setup) (Windows 11 HVCI compatible).
- Works across Intel and AMD CPUs, AMD/NVIDIA/Intel GPUs, and standard motherboard Super I/O fan controllers.

## Features

- Direct USB HID control with Static, Breathing, Temp-Reactive, Smooth Gradient, Rainbow, and Off modes
- Per-device and per-zone color overrides, plus onboard memory saving on hardware that supports it
- Custom PWM fan curves with hysteresis, ramp rate limits, safety floors, and one-click restore to BIOS Auto
- Background Windows service for boot-time lighting and cooling without keeping the UI open
- Conflict detector for stopping competing vendor services (Armoury Crate, iCUE, G HUB, LampArray, Razer, SignalRGB)
- System tray menu for profile/preset switching and quick controls

## Download & Install

Grab `MarinRGB-<version>-x64.msi` from [Releases](https://github.com/zaccmarin/MarinRGB/releases) (64-bit Windows 10/11, .NET 10 runtime bundled).

Because releases are not code-signed, Windows SmartScreen will usually prompt on first run. Click **More info -> Run anyway**, or verify the file hash against `SHA256SUMS.txt`:

```powershell
Get-FileHash .\MarinRGB-1.0.8-x64.msi -Algorithm SHA256
```

## Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows x64.

```powershell
dotnet test MarinRGB.sln -c Release
.\scripts\build-msi.ps1
```

`build-msi.ps1` outputs `dist\MarinRGB-<version>-x64.msi` and a `.sha256` file.

## Adding Hardware

Drivers live under `src/Modules/` and implement `IRgbDevicePlugin`. Run `MarinRGB.App.exe --probe` from a terminal to dump connected USB HID VID/PIDs and report sizes when testing new hardware or filing a device request.

## License

MIT ([LICENSE](LICENSE)).

Third-party libraries: [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0), [HidSharp](https://www.zer7.com/software/hidsharp) (Apache-2.0), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT), [H.NotifyIcon.Wpf](https://github.com/HavenDV/H.NotifyIcon) (MIT).
