using System.Text.RegularExpressions;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.RazerChroma;

public sealed class RazerChromaModule : IAppModule
{
    public const string Id = "razer-chroma";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new RazerChromaPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class RazerChromaPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => RazerChromaModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => d.VendorId == RazerChromaProtocol.VendorId && RazerDeviceCatalog.TryGet(d.ProductId, out _))
            .GroupBy(d => (d.ProductId, Key: GetPhysicalDeviceKey(d)));

        var devices = new List<IRgbDevice>();
        var pidCounts = new Dictionary<int, int>();
        foreach (var group in grouped)
        {
            var chosen = group
                .Where(d => d.MaxFeatureReportLength >= RazerChromaProtocol.ReportSize)
                .OrderByDescending(d => d.DevicePath.Contains("MI_00", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (chosen is not null && RazerDeviceCatalog.TryGet(group.Key.ProductId, out var spec))
            {
                var idx = pidCounts.GetValueOrDefault(group.Key.ProductId, 0);
                pidCounts[group.Key.ProductId] = idx + 1;
                devices.Add(new RazerChromaDevice(enumerator, chosen, manifest, spec, idx));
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

public class RazerChromaDevice : HidRgbDeviceBase
{
    private readonly RazerDeviceSpec _spec;
    private readonly string _deviceId;
    private bool _brightnessInitialized;

    public RazerChromaDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        RazerDeviceSpec spec,
        int instanceIndex = 0)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        var suffix = instanceIndex > 0 ? $"-{instanceIndex + 1}" : string.Empty;
        _deviceId = descriptor.ProductId == RazerChromaProtocol.GoliathusExtendedProductId && instanceIndex == 0
            ? "razer-goliathus-1532-0c02"
            : $"razer-1532-{descriptor.ProductId:x4}{suffix}";
    }

    public override string DeviceId => _deviceId;
    public override string ModuleId => RazerChromaModule.Id;
    public override string DisplayName => _spec.DisplayName;
    public override string Vendor => "Razer";
    public override DeviceCategory Category => DeviceCategory.Peripheral;
    public byte TransactionId => _spec.TransactionId;
    public byte[] LedIds => _spec.EffectiveLedIds;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = false,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = $"Razer Chroma · 1532:{Descriptor.ProductId:X4} (tx 0x{_spec.TransactionId:X2})",
        HardwareSaveNote = "Software-controlled; re-applied automatically by MarinRGB at logon."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones()
    {
        var leds = _spec.EffectiveLedIds;
        if (leds.Length <= 1)
        {
            return [new("primary", _spec.ZoneName, 1, false)];
        }

        var zones = new List<RgbZoneInfo>(leds.Length);
        foreach (var ledId in leds)
        {
            var (id, name) = ledId switch
            {
                RazerChromaProtocol.LedIdScrollWheel => ("scroll", "Scroll Wheel"),
                RazerChromaProtocol.LedIdLogo => ("logo", "Logo"),
                RazerChromaProtocol.LedIdBacklight => ("backlight", "Underglow / Backlight"),
                _ => ($"led{ledId:x2}", _spec.ZoneName)
            };
            zones.Add(new RgbZoneInfo(id, name, 1, false));
        }
        return zones;
    }

    protected override void OnConnected(IHidDeviceStream stream) => _brightnessInitialized = false;
    protected override void OnDisconnecting() => _brightnessInitialized = false;

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> buf = stackalloc byte[RazerChromaProtocol.ReportSize + 1];
        Span<byte> reply = stackalloc byte[RazerChromaProtocol.ReportSize + 1];
        var maxFeatLen = stream.Descriptor.MaxFeatureReportLength;
        var leds = _spec.EffectiveLedIds;

        if (!_brightnessInitialized)
        {
            foreach (var ledId in leds)
            {
                var brightLen = RazerChromaProtocol.WriteBrightnessReportForStream(buf, 255, maxFeatLen, _spec.TransactionId, ledId);
                SendAndAck(stream, buf[..brightLen], reply[..brightLen]);
            }
            _brightnessInitialized = true;
        }

        for (var i = 0; i < leds.Length; i++)
        {
            var color = frame.Colors[Math.Min(i, frame.Colors.Length - 1)];
            var reportLen = RazerChromaProtocol.WriteStaticColorReportForStream(buf, color, maxFeatLen, _spec.TransactionId, leds[i]);
            SendAndAck(stream, buf[..reportLen], reply[..reportLen]);
        }
    }

    private static void SendAndAck(IHidDeviceStream stream, ReadOnlySpan<byte> request, Span<byte> reply)
    {
        stream.SetFeature(request);
        Thread.Sleep(2);
        try
        {
            reply.Clear();
            stream.GetFeature(reply);
        }
        catch { }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = $"Not supported by hardware ({_spec.DisplayName} is software-controlled and re-applied automatically by MarinRGB).";
        return false;
    }
}

/// <summary>
/// Compatibility alias for existing tests targeting Razer Goliathus Extended Chroma (1532:0C02).
/// </summary>
public sealed class RazerGoliathusDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest)
    : RazerChromaDevice(
        enumerator,
        descriptor,
        manifest,
        new RazerDeviceSpec(RazerChromaProtocol.GoliathusExtendedProductId, "Razer Goliathus Extended", "Perimeter Light Strip", RazerChromaProtocol.DefaultTransactionId));
