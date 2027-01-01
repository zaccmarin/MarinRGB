using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Profiles;

public static class LocalPresetLibrary
{
    public static IReadOnlyList<LightingPreset> BuiltInPresets { get; } =
    [
        new(
            Id: "obsidian-gold",
            Name: "Obsidian Gold",
            Description: "Signature muted gold matching the MarinRGB studio shell.",
            Mode: LightingMode.Static,
            PrimaryColorHex: "#D4A73A",
            SecondaryColorHex: "#8B6B22",
            Brightness: 0.90,
            SpeedHz: 0.35),
        new(
            Id: "neon-shift",
            Name: "Neon Shift",
            Description: "Smooth electric violet-to-cyan drift across your setup.",
            Mode: LightingMode.SmoothGradient,
            PrimaryColorHex: "#A855F7",
            SecondaryColorHex: "#38BDF8",
            Brightness: 0.90,
            SpeedHz: 0.25),
        new(
            Id: "rainbow-flow",
            Name: "Rainbow Flow",
            Description: "Vibrant continuous spectrum rotation across all zones.",
            Mode: LightingMode.Rainbow,
            PrimaryColorHex: "#F43F5E",
            SecondaryColorHex: "#38BDF8",
            Brightness: 0.85,
            SpeedHz: 0.25),
        new(
            Id: "arctic-cyan",
            Name: "Arctic Cyan",
            Description: "Crisp glacial blue static glow for clean dark builds.",
            Mode: LightingMode.Static,
            PrimaryColorHex: "#38BDF8",
            SecondaryColorHex: "#0284C7",
            Brightness: 0.85,
            SpeedHz: 0.40),
        new(
            Id: "thermal-reactive",
            Name: "Thermal Reactive",
            Description: "Shifts live from cyan (35°C) through gold to coral (85°C).",
            Mode: LightingMode.TempReactive,
            PrimaryColorHex: "#D4A73A",
            SecondaryColorHex: "#F87171",
            Brightness: 0.90,
            SpeedHz: 0.50,
            CoolColorHex: "#38BDF8",
            WarmColorHex: "#D4A73A",
            HotColorHex: "#F87171"),
        new(
            Id: "sunset-pulse",
            Name: "Sunset Pulse",
            Description: "Warm tangerine breathing pulse for evening gaming.",
            Mode: LightingMode.Breathing,
            PrimaryColorHex: "#F97316",
            SecondaryColorHex: "#7C2D12",
            Brightness: 0.85,
            SpeedHz: 0.25),
        new(
            Id: "emerald-studio",
            Name: "Emerald Studio",
            Description: "Calm mint-emerald illumination with low glare.",
            Mode: LightingMode.Static,
            PrimaryColorHex: "#34D399",
            SecondaryColorHex: "#059669",
            Brightness: 0.75,
            SpeedHz: 0.30),
        new(
            Id: "stealth-off",
            Name: "Stealth Off",
            Description: "All LEDs turned off for zero distraction.",
            Mode: LightingMode.Off,
            PrimaryColorHex: "#000000",
            SecondaryColorHex: "#000000",
            Brightness: 0.0,
            SpeedHz: 0.0)
    ];
}
