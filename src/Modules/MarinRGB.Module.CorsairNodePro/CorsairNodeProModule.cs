using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.CorsairNodePro;

public sealed class CorsairNodeProModule : IAppModule
{
    public const string Id = "corsair-node-pro";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new CorsairNodeProPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class CorsairNodeProPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => CorsairNodeProModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => d.VendorId == CorsairNodeProProtocol.VendorId && CorsairNodeProProtocol.TryGetProduct(d.ProductId, out _))
            .GroupBy(d => d.ProductId);

        var devices = new List<IRgbDevice>();
        foreach (var group in grouped)
        {
            var chosen = group
                .OrderByDescending(d => d.MaxOutputReportLength >= CorsairNodeProProtocol.ReportLength)
                .FirstOrDefault(d => d.MaxOutputReportLength >= CorsairNodeProProtocol.ReportLength)
                ?? group.FirstOrDefault();

            if (chosen is not null && CorsairNodeProProtocol.TryGetProduct(group.Key, out var spec))
            {
                devices.Add(new CorsairNodeProDevice(enumerator, chosen, manifest, spec));
            }
        }

        return devices;
    }
}

public sealed class CorsairNodeProDevice : HidRgbDeviceBase
{
    private static readonly IReadOnlyList<ModuleControlOption> PresetOptions =
    [
        new("ll_1", "1x LL Fan (16 LEDs)"),
        new("ll_3", "3x LL Fans (48 LEDs)"),
        new("ql_3", "3x QL Fans (96 LED max)"),
        new("sp_3", "3x SP/ML Pro (24 LEDs)"),
        new("strip_2", "2x LED Strips (20 LEDs)"),
        new("strip_4", "4x LED Strips (40 LEDs)"),
        new("custom", "Custom LED Count")
    ];

    private readonly CorsairControllerSpec _spec;
    private readonly string _deviceId;
    private int _ch1Leds = 48;
    private int _ch2Leds = 20;
    private string _ch1Preset = "ll_3";
    private string _ch2Preset = "strip_2";
    private bool _swModeInitialized;

    public CorsairNodeProDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest)
        : this(enumerator, descriptor, manifest, ResolveSpec(descriptor.ProductId))
    {
    }

    public CorsairNodeProDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        CorsairControllerSpec spec)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        _deviceId = descriptor.ProductId == CorsairNodeProProtocol.ProductId
            ? "corsair-node-pro-1b1c-0c0b"
            : $"corsair-1b1c-{descriptor.ProductId:x4}";
    }

    private static CorsairControllerSpec ResolveSpec(int productId) =>
        CorsairNodeProProtocol.TryGetProduct(productId, out var spec)
            ? spec
            : new CorsairControllerSpec(productId, "Corsair Lighting Controller", 2);

    public override string DeviceId => _deviceId;
    public override string ModuleId => CorsairNodeProModule.Id;
    public override string DisplayName => _spec.DisplayName;
    public override string Vendor => "Corsair";
    public override DeviceCategory Category => DeviceCategory.Controller;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        KeepAliveIntervalMs = 5000,
        MaxFrameRateHz = 30,
        DeviceCategory = DeviceCategory.Controller,
        DeviceRoleNote = $"{_spec.ChannelCount}-Channel ARGB Controller · 1B1C:{Descriptor.ProductId:X4}",
        HardwareSaveNote = "Writes Hardware Static effect for boot playback."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
        _spec.ChannelCount == 1
            ? [new("ch1", "Channel 1", _ch1Leds, true)]
            : [new("ch1", "Channel 1", _ch1Leds, true), new("ch2", "Channel 2", _ch2Leds, true)];

    protected override IReadOnlyList<ModuleControlDescriptor> BuildControlDescriptors()
    {
        var list = new List<ModuleControlDescriptor>
        {
            new("ch1_preset", "Channel 1 Preset", "Channel 1", ControlKind.Select, Options: PresetOptions, DefaultValue: _ch1Preset),
            new("ch1_leds", "Channel 1 LEDs", "Channel 1", ControlKind.Slider, "LEDs", 0, 96, 1, DefaultValue: _ch1Leds.ToString()),
            new("ch1_identify", "Identify Channel 1", "Channel 1", ControlKind.ActionButton, ActionHint: "Pulses white across configured LEDs")
        };

        if (_spec.ChannelCount >= 2)
        {
            list.Add(new("ch2_preset", "Channel 2 Preset", "Channel 2", ControlKind.Select, Options: PresetOptions, DefaultValue: _ch2Preset));
            list.Add(new("ch2_leds", "Channel 2 LEDs", "Channel 2", ControlKind.Slider, "LEDs", 0, 96, 1, DefaultValue: _ch2Leds.ToString()));
            list.Add(new("ch2_identify", "Identify Channel 2", "Channel 2", ControlKind.ActionButton, ActionHint: "Pulses white across configured LEDs"));
        }

        return list;
    }

    protected override void OnConnected(IHidDeviceStream stream) => _swModeInitialized = false;
    protected override void OnDisconnecting() => _swModeInitialized = false;

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        if (!_swModeInitialized)
        {
            stream.Write(CorsairNodeProProtocol.BuildReset(0));
            stream.Write(CorsairNodeProProtocol.BuildPortMode(0, CorsairNodeProProtocol.PortModeSoftwarePlayback));
            if (_spec.ChannelCount >= 2)
            {
                stream.Write(CorsairNodeProProtocol.BuildReset(1));
                stream.Write(CorsairNodeProProtocol.BuildPortMode(1, CorsairNodeProProtocol.PortModeSoftwarePlayback));
            }
            _swModeInitialized = true;
        }

        var ch1Color = frame.Colors[0];
        WriteUniformChannel(stream, 0, _ch1Leds, ch1Color);

        if (_spec.ChannelCount >= 2)
        {
            var ch2Color = frame.Colors.Length > 1 ? frame.Colors[1] : ch1Color;
            WriteUniformChannel(stream, 1, _ch2Leds, ch2Color);
        }

        stream.Write(CorsairNodeProProtocol.CommitPacketSpan);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = $"{_spec.DisplayName} is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);

        SaveChannelHardware(Stream, 0, _ch1Leds, scaled);
        if (_spec.ChannelCount >= 2)
        {
            SaveChannelHardware(Stream, 1, _ch2Leds, scaled);
        }
        Stream.Write(CorsairNodeProProtocol.CommitPacketSpan);
        _swModeInitialized = false;

        statusMessage = _spec.ChannelCount >= 2
            ? $"Saved {scaled.ToHex()} hardware playback to {_spec.DisplayName} (Ch1={_ch1Leds}, Ch2={_ch2Leds} LEDs)."
            : $"Saved {scaled.ToHex()} hardware playback to {_spec.DisplayName} ({_ch1Leds} LEDs).";
        return true;
    }

    public override void UpdateModuleSetting(string key, string value)
    {
        var changed = false;
        switch (key.ToLowerInvariant())
        {
            case "ch1_preset":
                _ch1Preset = value;
                if (TryPresetCount(value, out var c1))
                {
                    _ch1Leds = c1;
                    changed = true;
                }
                break;
            case "ch1_leds":
                if (int.TryParse(value, out var n1))
                {
                    _ch1Leds = Math.Clamp(n1, 0, 96);
                    if (!TryPresetCount(_ch1Preset, out var expected1) || expected1 != _ch1Leds)
                    {
                        _ch1Preset = "custom";
                    }
                    changed = true;
                }
                break;
            case "ch2_preset":
                _ch2Preset = value;
                if (TryPresetCount(value, out var c2))
                {
                    _ch2Leds = c2;
                    changed = true;
                }
                break;
            case "ch2_leds":
                if (int.TryParse(value, out var n2))
                {
                    _ch2Leds = Math.Clamp(n2, 0, 96);
                    if (!TryPresetCount(_ch2Preset, out var expected2) || expected2 != _ch2Leds)
                    {
                        _ch2Preset = "custom";
                    }
                    changed = true;
                }
                break;
        }

        if (changed)
        {
            InvalidateZones();
            InvalidateControlDescriptors();
        }
    }

    public override bool ExecuteAction(string actionKey, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = "Controller is not connected.";
            return false;
        }

        if (string.Equals(actionKey, "ch1_identify", StringComparison.OrdinalIgnoreCase))
        {
            IdentifyChannel(Stream, 0, _ch1Leds);
            statusMessage = $"Identified Channel 1 ({_ch1Leds} LEDs).";
            return true;
        }

        if (_spec.ChannelCount >= 2 && string.Equals(actionKey, "ch2_identify", StringComparison.OrdinalIgnoreCase))
        {
            IdentifyChannel(Stream, 1, _ch2Leds);
            statusMessage = $"Identified Channel 2 ({_ch2Leds} LEDs).";
            return true;
        }

        statusMessage = $"Unknown action '{actionKey}'.";
        return false;
    }

    private void IdentifyChannel(IHidDeviceStream stream, byte channel, int ledCount)
    {
        stream.Write(CorsairNodeProProtocol.BuildReset(channel));
        stream.Write(CorsairNodeProProtocol.BuildPortMode(channel, CorsairNodeProProtocol.PortModeSoftwarePlayback));
        WriteUniformChannel(stream, channel, ledCount, RgbColor.White);
        stream.Write(CorsairNodeProProtocol.CommitPacketSpan);
        _swModeInitialized = true;
    }

    private static void SaveChannelHardware(IHidDeviceStream stream, byte channel, int ledCount, RgbColor color)
    {
        stream.Write(CorsairNodeProProtocol.BuildReset(channel));
        stream.Write(CorsairNodeProProtocol.BuildClear(channel));
        stream.Write(CorsairNodeProProtocol.BuildPortMode(channel, CorsairNodeProProtocol.PortModeHardwarePlayback));
        if (ledCount > 0)
        {
            stream.Write(CorsairNodeProProtocol.BuildHardwareStaticGroup(channel, (byte)Math.Min(ledCount, 96), color));
        }
    }

    private static void WriteUniformChannel(IHidDeviceStream stream, byte channel, int ledCount, RgbColor color)
    {
        if (ledCount <= 0) return;

        Span<byte> packet = stackalloc byte[CorsairNodeProProtocol.ReportLength];
        for (var offset = 0; offset < ledCount; offset += CorsairNodeProProtocol.MaxColorsPerChunk)
        {
            var chunk = Math.Min(CorsairNodeProProtocol.MaxColorsPerChunk, ledCount - offset);
            CorsairNodeProProtocol.WriteUniformColorChannelChunk(packet, channel, (byte)offset, 0, color.R, chunk);
            stream.Write(packet);
            CorsairNodeProProtocol.WriteUniformColorChannelChunk(packet, channel, (byte)offset, 1, color.G, chunk);
            stream.Write(packet);
            CorsairNodeProProtocol.WriteUniformColorChannelChunk(packet, channel, (byte)offset, 2, color.B, chunk);
            stream.Write(packet);
        }
    }

    private static bool TryPresetCount(string preset, out int count)
    {
        count = preset switch
        {
            "ll_1" => 16,
            "ll_3" => 48,
            "ql_3" => 96,
            "sp_3" => 24,
            "strip_2" => 20,
            "strip_4" => 40,
            _ => -1
        };
        return count >= 0;
    }
}
