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
        var matches = enumerator.Enumerate(RazerChromaProtocol.VendorId, RazerChromaProtocol.GoliathusExtendedProductId);
        var chosen = matches
            .OrderByDescending(d => d.MaxFeatureReportLength >= RazerChromaProtocol.ReportSize)
            .ThenByDescending(d => d.DevicePath.Contains("MI_00", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(d => d.MaxFeatureReportLength >= RazerChromaProtocol.ReportSize)
            ?? matches.FirstOrDefault();

        if (chosen is null)
        {
            return Array.Empty<IRgbDevice>();
        }

        return [new RazerGoliathusDevice(enumerator, chosen, manifest)];
    }
}

public sealed class RazerGoliathusDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    private bool _brightnessInitialized;

    public override string DeviceId => "razer-goliathus-1532-0c02";
    public override string ModuleId => RazerChromaModule.Id;
    public override string DisplayName => "Razer Goliathus Extended";
    public override string Vendor => "Razer";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = false,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = "Software-Only · Re-applied at Logon",
        HardwareSaveNote = "Not supported by hardware (no onboard lighting memory)."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("strip", "Perimeter Light Strip", 1, false)
    ];

    protected override void OnConnected(IHidDeviceStream stream) => _brightnessInitialized = false;
    protected override void OnDisconnecting() => _brightnessInitialized = false;

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> buf = stackalloc byte[RazerChromaProtocol.ReportSize + 1];
        var maxFeatLen = stream.Descriptor.MaxFeatureReportLength;

        if (!_brightnessInitialized)
        {
            var brightLen = RazerChromaProtocol.WriteBrightnessReportForStream(buf, 255, maxFeatLen);
            stream.SetFeature(buf[..brightLen]);
            Thread.Sleep(5);
            _brightnessInitialized = true;
        }

        var color = frame.Colors[0];
        var reportLen = RazerChromaProtocol.WriteStaticColorReportForStream(buf, color, maxFeatLen);
        stream.SetFeature(buf[..reportLen]);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = "Not supported by hardware (Razer Goliathus Extended has no onboard lighting memory; re-applied automatically at Windows logon).";
        return false;
    }
}
