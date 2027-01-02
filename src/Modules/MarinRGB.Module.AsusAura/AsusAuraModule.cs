using System.Text;
using System.Text.RegularExpressions;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace MarinRGB.Module.AsusAura;

public sealed class AsusAuraModule : IAppModule
{
    public const string Id = "asus-aura";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new AsusAuraPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class AsusAuraPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => AsusAuraModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => d.VendorId == AsusAuraProtocol.VendorId && AsusAuraProtocol.TryGetProduct(d.ProductId, out _))
            .GroupBy(d => (d.ProductId, Key: GetPhysicalDeviceKey(d)));

        var devices = new List<IRgbDevice>();
        var pidCounts = new Dictionary<int, int>();
        foreach (var group in grouped)
        {
            var chosen = group
                .Where(d => d.MaxOutputReportLength >= AsusAuraProtocol.ReportLength)
                .OrderByDescending(d => d.DevicePath.Contains("MI_02", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (chosen is not null && AsusAuraProtocol.TryGetProduct(group.Key.ProductId, out var spec))
            {
                var idx = pidCounts.GetValueOrDefault(group.Key.ProductId, 0);
                pidCounts[group.Key.ProductId] = idx + 1;
                devices.Add(new AsusAuraDevice(enumerator, chosen, manifest, spec, idx));
            }
        }

        return devices;
    }

    private static string GetPhysicalDeviceKey(IHidDeviceDescriptor d)
    {
        var normalized = Regex.Replace(d.DevicePath ?? string.Empty, @"&mi_[0-9a-f]{2}.*$", string.Empty, RegexOptions.IgnoreCase);
        return Regex.Replace(normalized, @"&col[0-9a-f]{2}.*$", string.Empty, RegexOptions.IgnoreCase);
    }
}

public sealed class AsusAuraDevice : HidRgbDeviceBase
{
    private readonly AsusAuraProductSpec _spec;
    private readonly string _displayName;
    private readonly string _deviceId;
    private volatile int _argbLedCount = 30;
    private volatile int _fixedLedCount = 6;
    private volatile int _argbHeaderCount = 2;
    private bool _directModeInitialized;

    public AsusAuraDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest)
        : this(enumerator, descriptor, manifest, ResolveSpec(descriptor.ProductId), 0)
    {
    }

    public AsusAuraDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        AsusAuraProductSpec spec,
        int instanceIndex = 0)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        var suffix = instanceIndex > 0 ? $"-{instanceIndex + 1}" : string.Empty;
        _deviceId = $"asus-aura-0b05-{descriptor.ProductId:x4}{suffix}";
        _displayName = ResolveDisplayName(descriptor, spec);
    }

    private static AsusAuraProductSpec ResolveSpec(int productId) =>
        AsusAuraProtocol.TryGetProduct(productId, out var spec)
            ? spec
            : new AsusAuraProductSpec(productId, "ASUS Aura USB Controller", true);

    private static string ResolveDisplayName(IHidDeviceDescriptor descriptor, AsusAuraProductSpec spec)
    {
        if (spec.IsMotherboard)
        {
            var boardName = TryReadMotherboardName();
            if (!string.IsNullOrWhiteSpace(boardName))
            {
                return boardName.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase)
                    ? boardName
                    : $"ASUS {boardName}";
            }
        }

        if (!string.IsNullOrWhiteSpace(descriptor.ProductName) &&
            !descriptor.ProductName.Equals("AURA LED Controller", StringComparison.OrdinalIgnoreCase))
        {
            return descriptor.ProductName.Trim();
        }

        return spec.DefaultName;
    }

    private static string? TryReadMotherboardName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var mfg = key?.GetValue("BaseBoardManufacturer") as string;
            var product = key?.GetValue("BaseBoardProduct") as string;
            if (!string.IsNullOrWhiteSpace(product) &&
                (string.IsNullOrWhiteSpace(mfg) || mfg.Contains("ASUS", StringComparison.OrdinalIgnoreCase)))
            {
                return product.Trim();
            }
        }
        catch { }

        return null;
    }

    public override string DeviceId => _deviceId;
    public override string ModuleId => AsusAuraModule.Id;
    public override string DisplayName => _displayName;
    public override string Vendor => "ASUS";
    public override DeviceCategory Category => DeviceCategory.Controller;

    public string? FirmwareVersion { get; private set; }
    public int DetectedFixedLedCount => _fixedLedCount;
    public int DetectedArgbHeaderCount => _argbHeaderCount;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        MaxFrameRateHz = 30,
        DeviceCategory = DeviceCategory.Controller,
        DeviceRoleNote = _spec.IsMotherboard
            ? $"ASUS Aura Motherboard · 0B05:{Descriptor.ProductId:X4}"
            : $"{_spec.DefaultName} · 0B05:{Descriptor.ProductId:X4}",
        HardwareSaveNote = "Commits Static hardware effect to Aura controller."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones()
    {
        var headerCount = Math.Max(1, _argbHeaderCount);
        var zones = new List<RgbZoneInfo>(1 + headerCount);

        if (_spec.IsMotherboard)
        {
            zones.Add(new("onboard", "Motherboard / 12V RGB", Math.Max(1, _fixedLedCount), false));
        }

        for (var i = 1; i <= headerCount; i++)
        {
            zones.Add(new RgbZoneInfo($"argb{i}", $"5V ARGB Header {i}", _argbLedCount, true));
        }

        return zones;
    }

    protected override IReadOnlyList<ModuleControlDescriptor> BuildControlDescriptors() =>
    [
        new("argb_led_count", "5V ARGB Header LEDs", "Headers", ControlKind.Slider, "LEDs", 0, 120, 1, DefaultValue: _argbLedCount.ToString())
    ];

    protected override void OnConnected(IHidDeviceStream stream)
    {
        _directModeInitialized = false;
        QueryFirmware(stream);
        QueryConfigTable(stream);
    }

    protected override void OnDisconnecting()
    {
        _directModeInitialized = false;
    }

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        if (!_directModeInitialized)
        {
            var totalEffectChannels = Math.Max(3, _argbHeaderCount + 1);
            for (byte ch = 0; ch < totalEffectChannels; ch++)
            {
                stream.Write(AsusAuraProtocol.BuildSetEffectMode(ch, AsusAuraProtocol.EffectDirect));
            }
            _directModeInitialized = true;
        }

        if (_spec.IsMotherboard)
        {
            var fixedColor = frame.Colors[0];
            WriteUniformDirectChannel(stream, AsusAuraProtocol.FixedDirectChannel, Math.Max(1, _fixedLedCount), fixedColor);
        }

        var headerCount = Math.Clamp(_argbHeaderCount, 1, 4);
        var colorOffset = _spec.IsMotherboard ? 1 : 0;
        for (var h = 0; h < headerCount; h++)
        {
            var colorIdx = Math.Min(h + colorOffset, frame.Colors.Length - 1);
            WriteUniformDirectChannel(stream, (byte)h, _argbLedCount, frame.Colors[colorIdx]);
        }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        var stream = Stream;
        if (stream is null)
        {
            statusMessage = "ASUS Aura controller is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);
        var mode = scaled == RgbColor.Black ? AsusAuraProtocol.EffectOff : AsusAuraProtocol.EffectStatic;
        var headerCount = Math.Clamp(_argbHeaderCount, 1, 4);
        var totalEffectChannels = Math.Max(3, headerCount + 1);
        var fixedLeds = (byte)Math.Clamp(_fixedLedCount, 6, 19);
        var argbLeds = (byte)Math.Clamp(_argbLedCount, 1, 19);

        for (byte ch = 0; ch < totalEffectChannels; ch++)
        {
            var chLeds = (_spec.IsMotherboard && ch == 0) ? fixedLeds : argbLeds;
            stream.Write(AsusAuraProtocol.BuildSetEffectMode(ch, mode));
            stream.Write(AsusAuraProtocol.BuildSetEffectColor(ch, scaled, chLeds));
        }
        stream.Write(AsusAuraProtocol.BuildCommit());
        _directModeInitialized = false;

        statusMessage = $"Saved {scaled.ToHex()} static hardware fallback across {totalEffectChannels} Aura channels.";
        return true;
    }

    public override void UpdateModuleSetting(string key, string value)
    {
        if (string.Equals(key, "argb_led_count", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(value, out var count))
        {
            var clamped = Math.Clamp(count, 0, 120);
            if (_argbLedCount != clamped)
            {
                _argbLedCount = clamped;
                InvalidateZones();
                InvalidateControlDescriptors();
            }
        }
    }

    private static void WriteUniformDirectChannel(IHidDeviceStream stream, byte channel, int ledCount, RgbColor color)
    {
        if (ledCount <= 0) return;

        Span<byte> packet = stackalloc byte[AsusAuraProtocol.ReportLength];
        var remaining = ledCount;
        byte offset = 0;
        while (remaining > 0)
        {
            var chunk = Math.Min(remaining, AsusAuraProtocol.MaxLedsPerPacket);
            var isLast = remaining - chunk <= 0;
            AsusAuraProtocol.WriteUniformDirectColorPacket(packet, channel, offset, chunk, color, apply: isLast);
            stream.Write(packet);
            offset += (byte)chunk;
            remaining -= chunk;
        }
    }

    private void QueryFirmware(IHidDeviceStream stream)
    {
        try
        {
            stream.Write(AsusAuraProtocol.BuildFirmwareQuery());
            Span<byte> resp = stackalloc byte[AsusAuraProtocol.ReportLength];
            var read = stream.Read(resp, TimeSpan.FromMilliseconds(200));
            if (read >= 18 && resp[0] == AsusAuraProtocol.CmdPrefix && resp[1] == 0x02)
            {
                FirmwareVersion = Encoding.ASCII.GetString(resp.Slice(2, Math.Min(16, read - 2))).TrimEnd('\0', ' ');
            }
        }
        catch { }
    }

    private void QueryConfigTable(IHidDeviceStream stream)
    {
        try
        {
            stream.Write(AsusAuraProtocol.BuildConfigQuery());
            Span<byte> resp = stackalloc byte[AsusAuraProtocol.ReportLength];
            var read = stream.Read(resp, TimeSpan.FromMilliseconds(250));
            if (read >= 34 && resp[0] == AsusAuraProtocol.CmdPrefix && resp[1] == 0x30)
            {
                var argbHeaders = Math.Min((int)resp[4 + 0x02], 4);
                var fixedLeds = resp[4 + 0x1B];
                var changed = false;
                if (argbHeaders is > 0 and <= 4 && _argbHeaderCount != argbHeaders)
                {
                    _argbHeaderCount = argbHeaders;
                    changed = true;
                }
                if (fixedLeds is > 0 and <= 20 && _fixedLedCount != fixedLeds)
                {
                    _fixedLedCount = fixedLeds;
                    changed = true;
                }
                if (changed) InvalidateZones();
            }
        }
        catch { }
    }
}
