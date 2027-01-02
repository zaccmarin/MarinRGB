using System.Text.RegularExpressions;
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
            .GroupBy(d => (d.ProductId, Key: GetPhysicalDeviceKey(d)));

        var devices = new List<IRgbDevice>();
        var pidCounts = new Dictionary<int, int>();
        foreach (var group in grouped)
        {
            var chosen = group
                .FirstOrDefault(d => d.MaxOutputReportLength >= CorsairNodeProProtocol.ReportLength);

            if (chosen is not null && CorsairNodeProProtocol.TryGetProduct(group.Key.ProductId, out var spec))
            {
                var idx = pidCounts.GetValueOrDefault(group.Key.ProductId, 0);
                pidCounts[group.Key.ProductId] = idx + 1;
                devices.Add(new CorsairNodeProDevice(enumerator, chosen, manifest, spec, idx));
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
    private volatile int _ch1Leds = 48;
    private volatile int _ch2Leds = 20;
    private volatile string _ch1Preset = "ll_3";
    private volatile string _ch2Preset = "strip_2";
    private int _swModeInitializedMask;

    public CorsairNodeProDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest)
        : this(enumerator, descriptor, manifest, ResolveSpec(descriptor.ProductId), 0)
    {
    }

    public CorsairNodeProDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        CorsairControllerSpec spec,
        int instanceIndex = 0)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        var suffix = instanceIndex > 0 ? $"-{instanceIndex + 1}" : string.Empty;
        _deviceId = descriptor.ProductId == CorsairNodeProProtocol.ProductId && instanceIndex == 0
            ? "corsair-node-pro-1b1c-0c0b"
            : $"corsair-1b1c-{descriptor.ProductId:x4}{suffix}";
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
        HardwareSaveNote = "Writes Hardware Static effect to controller flash for boot playback."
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

    protected override void OnConnected(IHidDeviceStream stream) => _swModeInitializedMask = 0;
    protected override void OnDisconnecting() => _swModeInitializedMask = 0;

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        EnsureChannelSoftwareMode(stream, 0);
        if (_spec.ChannelCount >= 2)
        {
            EnsureChannelSoftwareMode(stream, 1);
        }

        var ch1Color = frame.Colors[0];
        WriteUniformChannel(stream, 0, _ch1Leds, ch1Color);

        if (_spec.ChannelCount >= 2)
        {
            var ch2Color = frame.Colors.Length > 1 ? frame.Colors[1] : ch1Color;
            WriteUniformChannel(stream, 1, _ch2Leds, ch2Color);
        }

        WriteAndDrain(stream, CorsairNodeProProtocol.CommitPacketSpan);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        var stream = Stream;
        if (stream is null)
        {
            statusMessage = $"{_spec.DisplayName} is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);

        SaveChannelHardware(stream, 0, _ch1Leds, scaled);
        if (_spec.ChannelCount >= 2)
        {
            SaveChannelHardware(stream, 1, _ch2Leds, scaled);
        }
        WriteAndDrain(stream, CorsairNodeProProtocol.CommitPacketSpan);
        _swModeInitializedMask = 0;

        statusMessage = _spec.ChannelCount >= 2
            ? $"Saved {scaled.ToHex()} hardware playback to {_spec.DisplayName} flash (Ch1={_ch1Leds}, Ch2={_ch2Leds} LEDs)."
            : $"Saved {scaled.ToHex()} hardware playback to {_spec.DisplayName} flash ({_ch1Leds} LEDs).";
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
        var stream = Stream;
        if (stream is null)
        {
            statusMessage = "Controller is not connected.";
            return false;
        }

        if (string.Equals(actionKey, "ch1_identify", StringComparison.OrdinalIgnoreCase))
        {
            IdentifyChannel(stream, 0, _ch1Leds);
            statusMessage = $"Identified Channel 1 ({_ch1Leds} LEDs).";
            return true;
        }

        if (_spec.ChannelCount >= 2 && string.Equals(actionKey, "ch2_identify", StringComparison.OrdinalIgnoreCase))
        {
            IdentifyChannel(stream, 1, _ch2Leds);
            statusMessage = $"Identified Channel 2 ({_ch2Leds} LEDs).";
            return true;
        }

        statusMessage = $"Unknown action '{actionKey}'.";
        return false;
    }

    private void EnsureChannelSoftwareMode(IHidDeviceStream stream, byte channel)
    {
        var bit = 1 << channel;
        if ((_swModeInitializedMask & bit) != 0) return;

        WriteAndDrain(stream, CorsairNodeProProtocol.BuildReset(channel));
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildPortMode(channel, CorsairNodeProProtocol.PortModeSoftwarePlayback));
        _swModeInitializedMask |= bit;
    }

    private void IdentifyChannel(IHidDeviceStream stream, byte channel, int ledCount)
    {
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildReset(channel));
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildPortMode(channel, CorsairNodeProProtocol.PortModeSoftwarePlayback));
        _swModeInitializedMask |= 1 << channel;
        WriteUniformChannel(stream, channel, ledCount, RgbColor.White);
        WriteAndDrain(stream, CorsairNodeProProtocol.CommitPacketSpan);
    }

    private static void SaveChannelHardware(IHidDeviceStream stream, byte channel, int ledCount, RgbColor color)
    {
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildReset(channel));
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildClear(channel));
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildPortMode(channel, CorsairNodeProProtocol.PortModeHardwarePlayback));
        if (ledCount > 0)
        {
            WriteAndDrain(stream, CorsairNodeProProtocol.BuildHardwareStaticGroup(channel, (byte)Math.Min(ledCount, 96), color));
        }
        WriteAndDrain(stream, CorsairNodeProProtocol.BuildSave(channel));
    }

    private static void WriteUniformChannel(IHidDeviceStream stream, byte channel, int ledCount, RgbColor color)
    {
        if (ledCount <= 0) return;

        Span<byte> packet = stackalloc byte[CorsairNodeProProtocol.ReportLength];
        for (var offset = 0; offset < ledCount; offset += CorsairNodeProProtocol.MaxColorsPerChunk)
        {
            var chunk = Math.Min(CorsairNodeProProtocol.MaxColorsPerChunk, ledCount - offset);
            CorsairNodeProProtocol.WriteUniformColorChannelChunk(packet, channel, (byte)offset, 0, color.R, chunk);
            WriteAndDrain(stream, packet);
            CorsairNodeProProtocol.WriteUniformColorChannelChunk(packet, channel, (byte)offset, 1, color.G, chunk);
            WriteAndDrain(stream, packet);
            CorsairNodeProProtocol.WriteUniformColorChannelChunk(packet, channel, (byte)offset, 2, color.B, chunk);
            WriteAndDrain(stream, packet);
        }
    }

    private static void WriteAndDrain(IHidDeviceStream stream, ReadOnlySpan<byte> packet)
    {
        stream.Write(packet);
        try
        {
            Span<byte> resp = stackalloc byte[17];
            stream.Read(resp, TimeSpan.FromMilliseconds(50));
        }
        catch { }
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
