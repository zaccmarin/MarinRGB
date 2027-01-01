using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.HyperXQuadCast;

public sealed class HyperXQuadCastModule : IAppModule
{
    public const string Id = "hyperx-quadcast";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new HyperXQuadCastPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class HyperXQuadCastPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => HyperXQuadCastModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        // Only query the RGB HID PID (0x171F), never the audio PID (0x171D).
        var matches = enumerator.Enumerate(HyperXQuadCastProtocol.VendorId, HyperXQuadCastProtocol.RgbProductId);
        var chosen = matches
            .OrderByDescending(d => d.MaxFeatureReportLength >= HyperXQuadCastProtocol.ReportLength)
            .ThenByDescending(d => d.DevicePath.Contains("MI_00", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(d => d.MaxFeatureReportLength >= HyperXQuadCastProtocol.ReportLength)
            ?? matches.FirstOrDefault();

        if (chosen is null)
        {
            return Array.Empty<IRgbDevice>();
        }

        return [new HyperXQuadCastDevice(enumerator, chosen, manifest)];
    }
}

public sealed class HyperXQuadCastDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    public override string DeviceId => "hyperx-quadcast-s-0951-171f";
    public override string ModuleId => HyperXQuadCastModule.Id;
    public override string DisplayName => "HyperX QuadCast S";
    public override string Vendor => "HyperX";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        KeepAliveIntervalMs = 120,
        MaxFrameRateHz = 12,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = "RGB HID Feature · Audio PID 171D Filtered",
        HardwareSaveNote = "Commits static 2-zone color preset to microphone onboard memory."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("upper", "Upper Zone", 1, false),
        new("lower", "Lower Zone", 1, false)
    ];

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        var upper = frame.Colors[0];
        var lower = frame.Colors.Length > 1 ? frame.Colors[1] : upper;
        SendDirectSequence(stream, upper, lower);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = "HyperX QuadCast S is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);

        // OpenRGB HyperXMicrophoneController::SaveColors transaction
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegSaveStart, 1, 0));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildDirectColorPacket(scaled, scaled));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegPostSave, 0, 0));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegSaveCommit, 1, 0));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildEotPacket(1));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegPostSave, 0, 0));
        SendDirectSequence(Stream, scaled, scaled);

        statusMessage = $"Saved {scaled.ToHex()} static preset to QuadCast S onboard memory.";
        return true;
    }

    private static void SendDirectSequence(IHidDeviceStream stream, RgbColor upper, RgbColor lower)
    {
        Span<byte> buf = stackalloc byte[HyperXQuadCastProtocol.ReportLength];
        HyperXQuadCastProtocol.WriteDirectColorPacket(buf, upper, lower);
        SendFeaturePause(stream, buf);
        HyperXQuadCastProtocol.WriteRegisterPacket(buf, HyperXQuadCastProtocol.RegApplyDirect, 0, 1);
        SendFeaturePause(stream, buf);
    }

    private static void SendFeaturePause(IHidDeviceStream stream, ReadOnlySpan<byte> packet)
    {
        stream.SetFeature(packet);
        Thread.Sleep(15);
    }
}
