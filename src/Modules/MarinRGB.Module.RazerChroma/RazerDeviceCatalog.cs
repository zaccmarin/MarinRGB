namespace MarinRGB.Module.RazerChroma;

public readonly record struct RazerDeviceSpec(
    int ProductId,
    string DisplayName,
    string ZoneName,
    byte TransactionId,
    byte[]? LedIds = null)
{
    public static readonly byte[] DefaultLedIds = [RazerChromaProtocol.LedIdZero];
    public static readonly byte[] WheelAndLogoLedIds = [RazerChromaProtocol.LedIdScrollWheel, RazerChromaProtocol.LedIdLogo];
    public static readonly byte[] LogoAndBacklightLedIds = [RazerChromaProtocol.LedIdLogo, RazerChromaProtocol.LedIdBacklight];
    public static readonly byte[] WheelLogoBacklightLedIds = [RazerChromaProtocol.LedIdScrollWheel, RazerChromaProtocol.LedIdLogo, RazerChromaProtocol.LedIdBacklight];

    public byte[] EffectiveLedIds => LedIds is { Length: > 0 } ? LedIds : DefaultLedIds;
}

/// <summary>
/// Verified USB PID catalog for Razer Chroma Extended Matrix (0x0F) HID devices (VID 0x1532).
/// Transaction IDs match each product's firmware expectation (0x1F, 0x3F, 0x9F, or 0xFF).
/// </summary>
public static class RazerDeviceCatalog
{
    public static readonly IReadOnlyList<RazerDeviceSpec> All =
    [
        // Keyboards — BlackWidow
        new(0x0241, "Razer BlackWidow 2019", "Keyboard Backlight", 0x1F),
        new(0x0228, "Razer BlackWidow Elite", "Keyboard Backlight", 0x1F),
        new(0x024E, "Razer BlackWidow V3", "Keyboard Backlight", 0x3F),
        new(0x025A, "Razer BlackWidow V3 Pro (Wired)", "Keyboard Backlight", 0x3F),
        new(0x025B, "Razer BlackWidow V3 Pro (Bluetooth)", "Keyboard Backlight", 0x3F),
        new(0x025C, "Razer BlackWidow V3 Pro (Wireless)", "Keyboard Backlight", 0x3F),
        new(0x0A24, "Razer BlackWidow V3 TKL", "Keyboard Backlight", 0x3F),
        new(0x0258, "Razer BlackWidow V3 Mini (Wired)", "Keyboard Backlight", 0x1F),
        new(0x0271, "Razer BlackWidow V3 Mini (Wireless)", "Keyboard Backlight", 0x9F),
        new(0x0287, "Razer BlackWidow V4", "Keyboard Backlight", 0x1F),
        new(0x028D, "Razer BlackWidow V4 Pro", "Keyboard Backlight", 0x1F),
        new(0x02B3, "Razer BlackWidow V4 Pro 75% (Wired)", "Keyboard Backlight", 0x1F),
        new(0x02B4, "Razer BlackWidow V4 Pro 75% (Wireless)", "Keyboard Backlight", 0x1F),
        new(0x02A5, "Razer BlackWidow V4 75% (Wired)", "Keyboard Backlight", 0x1F),
        new(0x0293, "Razer BlackWidow V4 X", "Keyboard Backlight", 0x1F),
        new(0x02D7, "Razer BlackWidow V4 TKL (Wired)", "Keyboard Backlight", 0x1F),
        new(0x02D5, "Razer BlackWidow V4 TKL (Wireless)", "Keyboard Backlight", 0x9F),
        new(0x02D4, "Razer BlackWidow V4 Low Profile TKL (Wired)", "Keyboard Backlight", 0x1F),
        new(0x02D2, "Razer BlackWidow V4 Low Profile TKL (Wireless)", "Keyboard Backlight", 0x9F),

        // Keyboards — Huntsman, Ornata, Cynosa, DeathStalker
        new(0x0227, "Razer Huntsman", "Keyboard Backlight", 0x3F),
        new(0x0226, "Razer Huntsman Elite", "Keyboard Backlight", 0x3F),
        new(0x0243, "Razer Huntsman Tournament Edition", "Keyboard Backlight", 0x3F),
        new(0x0257, "Razer Huntsman Mini", "Keyboard Backlight", 0x3F),
        new(0x0282, "Razer Huntsman Mini Analog", "Keyboard Backlight", 0x1F),
        new(0x0266, "Razer Huntsman V2 Analog", "Keyboard Backlight", 0x3F),
        new(0x026B, "Razer Huntsman V2 TKL", "Keyboard Backlight", 0x3F),
        new(0x026C, "Razer Huntsman V2", "Keyboard Backlight", 0x3F),
        new(0x02A6, "Razer Huntsman V3 Pro", "Keyboard Backlight", 0x3F),
        new(0x02A7, "Razer Huntsman V3 Pro TKL", "Keyboard Backlight", 0x3F),
        new(0x02E4, "Razer Huntsman V3 HE Magnetic Mini", "Keyboard Backlight", 0x3F),
        new(0x021E, "Razer Ornata Chroma", "Keyboard Backlight", 0x3F),
        new(0x025D, "Razer Ornata Chroma V2", "Keyboard Backlight", 0x1F),
        new(0x028F, "Razer Ornata V3", "Keyboard Backlight", 0x1F),
        new(0x02A1, "Razer Ornata V3", "Keyboard Backlight", 0x1F),
        new(0x02A3, "Razer Ornata V3 TKL", "Keyboard Backlight", 0x1F),
        new(0x0294, "Razer Ornata V3 X", "Keyboard Backlight", 0x1F),
        new(0x02A2, "Razer Ornata V3 X", "Keyboard Backlight", 0x1F),
        new(0x022A, "Razer Cynosa Chroma", "Keyboard Backlight", 0x3F),
        new(0x023F, "Razer Cynosa Lite", "Keyboard Backlight", 0x3F),
        new(0x025E, "Razer Cynosa V2", "Keyboard Backlight", 0x1F),
        new(0x0295, "Razer DeathStalker V2", "Keyboard Backlight", 0x1F),
        new(0x0298, "Razer DeathStalker V2 Pro TKL (Wired)", "Keyboard Backlight", 0x1F),
        new(0x0296, "Razer DeathStalker V2 Pro TKL (Wireless)", "Keyboard Backlight", 0x9F),
        new(0x0290, "Razer DeathStalker V2 Pro (Wireless)", "Keyboard Backlight", 0x9F),
        new(0x0292, "Razer DeathStalker V2 Pro (Wired)", "Keyboard Backlight", 0x9F),

        // Keypads
        new(0x022B, "Razer Tartarus V2", "Keypad Backlight", 0x1F),
        new(0x0244, "Razer Tartarus Pro", "Keypad Backlight", 0x1F),

        // Mice — Basilisk, Cobra, DeathAdder, Mamba, Naga, Viper
        new(0x0064, "Razer Basilisk", "Mouse Lighting", 0x3F, RazerDeviceSpec.WheelAndLogoLedIds),
        new(0x0065, "Razer Basilisk Essential", "Mouse Lighting", 0x3F, [RazerChromaProtocol.LedIdLogo]),
        new(0x0085, "Razer Basilisk V2", "Mouse Lighting", 0x3F, RazerDeviceSpec.WheelAndLogoLedIds),
        new(0x0086, "Razer Basilisk Ultimate (Wired)", "Mouse Lighting", 0x1F),
        new(0x0088, "Razer Basilisk Ultimate (Wireless)", "Mouse Lighting", 0x1F),
        new(0x0099, "Razer Basilisk V3", "Mouse Lighting", 0x1F),
        new(0x00CB, "Razer Basilisk V3 35K", "Mouse Lighting", 0x1F),
        new(0x00AA, "Razer Basilisk V3 Pro (Wired)", "Mouse Lighting", 0x1F),
        new(0x00AB, "Razer Basilisk V3 Pro (Wireless)", "Mouse Lighting", 0x1F),
        new(0x00AC, "Razer Basilisk V3 Pro (Bluetooth)", "Mouse Lighting", 0x1F),
        new(0x00CC, "Razer Basilisk V3 Pro 35K (Wired)", "Mouse Lighting", 0x1F),
        new(0x00CD, "Razer Basilisk V3 Pro 35K (Wireless)", "Mouse Lighting", 0x1F),
        new(0x00D6, "Razer Basilisk V3 Pro 35K (Wired)", "Mouse Lighting", 0x1F),
        new(0x00D7, "Razer Basilisk V3 Pro 35K (Wireless)", "Mouse Lighting", 0x1F),
        new(0x00D8, "Razer Basilisk V3 Pro 35K (Bluetooth)", "Mouse Lighting", 0x1F),
        new(0x00B9, "Razer Basilisk V3 X HyperSpeed", "Mouse Lighting", 0x1F),
        new(0x00E2, "Razer Basilisk V4 Pro (Wired)", "Mouse Lighting", 0x1F),
        new(0x00E3, "Razer Basilisk V4 Pro (Wireless)", "Mouse Lighting", 0x1F),
        new(0x00A3, "Razer Cobra", "Mouse Lighting", 0x1F),
        new(0x00AF, "Razer Cobra Pro (Wired)", "Mouse Lighting", 0x1F),
        new(0x00B0, "Razer Cobra Pro (Wireless)", "Mouse Lighting", 0x1F),
        new(0x005C, "Razer DeathAdder Elite", "Mouse Lighting", 0x3F, RazerDeviceSpec.WheelAndLogoLedIds),
        new(0x0084, "Razer DeathAdder V2", "Mouse Lighting", 0x1F, RazerDeviceSpec.WheelAndLogoLedIds),
        new(0x008C, "Razer DeathAdder V2 Mini", "Mouse Lighting", 0x1F, [RazerChromaProtocol.LedIdLogo]),
        new(0x007C, "Razer DeathAdder V2 Pro (Wired)", "Mouse Lighting", 0x3F, [RazerChromaProtocol.LedIdLogo]),
        new(0x007D, "Razer DeathAdder V2 Pro (Wireless)", "Mouse Lighting", 0x3F, [RazerChromaProtocol.LedIdLogo]),
        new(0x006C, "Razer Mamba Elite", "Mouse Lighting", 0x1F),
        new(0x0073, "Razer Mamba Wireless (Wired)", "Mouse Lighting", 0x3F, RazerDeviceSpec.WheelAndLogoLedIds),
        new(0x0072, "Razer Mamba Wireless", "Mouse Lighting", 0x3F, RazerDeviceSpec.WheelAndLogoLedIds),
        new(0x0069, "Razer Mamba HyperFlux", "Mouse Lighting", 0x3F),
        new(0x0067, "Razer Naga Trinity", "Mouse Lighting", 0x3F, RazerDeviceSpec.WheelLogoBacklightLedIds),
        new(0x0093, "Razer Naga Classic", "Mouse Lighting", 0x1F),
        new(0x008D, "Razer Naga Left-Handed", "Mouse Lighting", 0x1F),
        new(0x008F, "Razer Naga Pro (Wired)", "Mouse Lighting", 0x1F),
        new(0x0090, "Razer Naga Pro (Wireless)", "Mouse Lighting", 0x1F),
        new(0x00A7, "Razer Naga V2 Pro (Wired)", "Mouse Lighting", 0x1F),
        new(0x00A8, "Razer Naga V2 Pro (Wireless)", "Mouse Lighting", 0x1F),
        new(0x00E7, "Razer Naga V3 Pro (Wired)", "Mouse Lighting", 0x1F),
        new(0x00E8, "Razer Naga V3 Pro (Wireless)", "Mouse Lighting", 0x1F),
        new(0x0078, "Razer Viper", "Mouse Lighting", 0x3F, [RazerChromaProtocol.LedIdLogo]),
        new(0x008A, "Razer Viper Mini", "Mouse Lighting", 0x3F, RazerDeviceSpec.LogoAndBacklightLedIds),
        new(0x0091, "Razer Viper 8KHz", "Mouse Lighting", 0x1F, [RazerChromaProtocol.LedIdLogo]),
        new(0x007A, "Razer Viper Ultimate (Wired)", "Mouse Lighting", 0x3F, [RazerChromaProtocol.LedIdLogo]),
        new(0x007B, "Razer Viper Ultimate (Wireless)", "Mouse Lighting", 0x3F, [RazerChromaProtocol.LedIdLogo]),

        // Mouse Mats, Docks, Stands & Speakers
        new(0x0068, "Razer Firefly HyperFlux", "Perimeter Light Strip", 0x3F),
        new(0x0C04, "Razer Firefly V2", "Perimeter Light Strip", 0x3F),
        new(0x0C08, "Razer Firefly V2 Pro", "Perimeter Light Strip", 0x1F),
        new(0x0C01, "Razer Goliathus Chroma", "Perimeter Light Strip", 0x3F),
        new(0x0C02, "Razer Goliathus Extended", "Perimeter Light Strip", 0x3F),
        new(0x0C06, "Razer Goliathus Chroma 3XL", "Perimeter Light Strip", 0x3F),
        new(0x0C05, "Razer Strider Chroma", "Perimeter Light Strip", 0x3F),
        new(0x0F08, "Razer Base Station Chroma", "Stand Base", 0x3F),
        new(0x0F20, "Razer Base Station V2 Chroma", "Stand Base", 0x1F),
        new(0x007E, "Razer Mouse Dock Chroma", "Dock Lighting", 0x3F),
        new(0x00A4, "Razer Mouse Dock Pro", "Dock Lighting", 0xFF),
        new(0x00F1, "Razer Mouse Dock V2 Pro", "Dock Lighting", 0xFF),
        new(0x0517, "Razer Nommo Chroma", "Speaker Lighting", 0x3F),
        new(0x0518, "Razer Nommo Pro", "Speaker Lighting", 0x3F)
    ];

    private static readonly Dictionary<int, RazerDeviceSpec> ByProductId =
        All.ToDictionary(d => d.ProductId);

    public static bool TryGet(int productId, out RazerDeviceSpec spec) =>
        ByProductId.TryGetValue(productId, out spec);
}
