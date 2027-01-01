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
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => HyperXQuadCastProtocol.TryGetProduct(d.VendorId, d.ProductId, out _))
            .GroupBy(d => (d.VendorId, d.ProductId));

        var devices = new List<IRgbDevice>();
        foreach (var group in grouped)
        {
            if (!HyperXQuadCastProtocol.TryGetProduct(group.Key.VendorId, group.Key.ProductId, out var spec))
            {
                continue;
            }

            var chosen = SelectBestInterface(group, spec);
            if (chosen is null) continue;

            IRgbDevice dev = spec.Family switch
            {
                HyperXDeviceFamily.Microphone => new HyperXQuadCastDevice(enumerator, chosen, manifest, spec),
                HyperXDeviceFamily.AlloyKeyboard => new HyperXAlloyKeyboardDevice(enumerator, chosen, manifest, spec),
                HyperXDeviceFamily.PulsefireSurge => new HyperXPulsefireMouseDevice(enumerator, chosen, manifest, spec),
                HyperXDeviceFamily.PulsefireFpsCore => new HyperXPulsefireMouseDevice(enumerator, chosen, manifest, spec),
                HyperXDeviceFamily.PulsefireHaste => new HyperXPulsefireMouseDevice(enumerator, chosen, manifest, spec),
                _ => new HyperXQuadCastDevice(enumerator, chosen, manifest, spec)
            };

            devices.Add(dev);
        }

        return devices;
    }

    private static IHidDeviceDescriptor? SelectBestInterface(IEnumerable<IHidDeviceDescriptor> group, HyperXProductSpec spec)
    {
        var requiredLen = spec.Family is HyperXDeviceFamily.PulsefireSurge or HyperXDeviceFamily.PulsefireFpsCore
            ? HyperXQuadCastProtocol.LegacyMouseReportLength
            : HyperXQuadCastProtocol.ReportLength;

        var preferredInterface = spec.Family switch
        {
            HyperXDeviceFamily.Microphone => "MI_00",
            HyperXDeviceFamily.AlloyKeyboard => "MI_03",
            HyperXDeviceFamily.PulsefireSurge => "MI_01",
            HyperXDeviceFamily.PulsefireFpsCore => "MI_01",
            HyperXDeviceFamily.PulsefireHaste => "MI_03",
            _ => "MI_00"
        };

        return group
            .OrderByDescending(d => d.MaxFeatureReportLength >= requiredLen)
            .ThenByDescending(d => d.DevicePath.Contains(preferredInterface, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.DevicePath.Contains("MI_00", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(d => d.MaxFeatureReportLength >= requiredLen)
            ?? group.FirstOrDefault();
    }
}

public sealed class HyperXQuadCastDevice : HidRgbDeviceBase
{
    private readonly HyperXProductSpec _spec;
    private readonly string _deviceId;

    public HyperXQuadCastDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest)
        : this(enumerator, descriptor, manifest, ResolveSpec(descriptor))
    {
    }

    public HyperXQuadCastDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        HyperXProductSpec spec)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        _deviceId = descriptor.VendorId == HyperXQuadCastProtocol.VendorId &&
                    descriptor.ProductId == HyperXQuadCastProtocol.RgbProductId
            ? "hyperx-quadcast-s-0951-171f"
            : $"hyperx-mic-{descriptor.VendorId:x4}-{descriptor.ProductId:x4}";
    }

    private static HyperXProductSpec ResolveSpec(IHidDeviceDescriptor d) =>
        HyperXQuadCastProtocol.TryGetProduct(d.VendorId, d.ProductId, out var spec)
            ? spec
            : new HyperXProductSpec(d.VendorId, d.ProductId, "HyperX QuadCast S", HyperXDeviceFamily.Microphone);

    public override string DeviceId => _deviceId;
    public override string ModuleId => HyperXQuadCastModule.Id;
    public override string DisplayName => _spec.DisplayName;
    public override string Vendor => "HyperX";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        KeepAliveIntervalMs = 120,
        MaxFrameRateHz = 12,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = $"HyperX Microphone RGB · {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}",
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
            statusMessage = $"{_spec.DisplayName} is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);

        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegSaveStart, 1, 0));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildDirectColorPacket(scaled, scaled));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegPostSave, 0, 0));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegSaveCommit, 1, 0));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildEotPacket(1));
        SendFeaturePause(Stream, HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegPostSave, 0, 0));
        SendDirectSequence(Stream, scaled, scaled);

        statusMessage = $"Saved {scaled.ToHex()} static preset to {_spec.DisplayName} onboard memory.";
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

public sealed class HyperXAlloyKeyboardDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest,
    HyperXProductSpec spec) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    public override string DeviceId => $"hyperx-kb-{Descriptor.VendorId:x4}-{Descriptor.ProductId:x4}";
    public override string ModuleId => HyperXQuadCastModule.Id;
    public override string DisplayName => spec.DisplayName;
    public override string Vendor => "HyperX";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = false,
        KeepAliveIntervalMs = 50,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = $"HyperX Keyboard Direct RGB · {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}",
        HardwareSaveNote = "Direct software mode; re-applied automatically by MarinRGB."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("keys", "Keyboard Backlight", 1, false)
    ];

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        var color = frame.Colors[0];
        Span<byte> buf = stackalloc byte[HyperXQuadCastProtocol.ReportLength];

        HyperXQuadCastProtocol.WriteKeyboardDirectInitPacket(buf, spec.KeyboardInitByte9);
        stream.SetFeature(buf);

        var packetCount = Math.Max(1, spec.KeyboardPacketCount);
        HyperXQuadCastProtocol.WriteKeyboardUniformColorPacket(buf, color, 16);
        for (var i = 0; i < packetCount; i++)
        {
            stream.SetFeature(buf);
        }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = $"Direct software mode only on {spec.DisplayName}; re-applied automatically by MarinRGB.";
        return false;
    }
}

public sealed class HyperXPulsefireMouseDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest,
    HyperXProductSpec spec) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    public override string DeviceId => $"hyperx-mouse-{Descriptor.VendorId:x4}-{Descriptor.ProductId:x4}";
    public override string ModuleId => HyperXQuadCastModule.Id;
    public override string DisplayName => spec.DisplayName;
    public override string Vendor => "HyperX";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = false,
        KeepAliveIntervalMs = spec.Family == HyperXDeviceFamily.PulsefireHaste ? 250 : 500,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = $"HyperX Mouse RGB · {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}",
        HardwareSaveNote = "Direct software mode; re-applied automatically by MarinRGB."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
        spec.Family == HyperXDeviceFamily.PulsefireSurge
            ? [new("ring", "360° Light Ring", 32, true), new("logo", "Logo", 1, false)]
            : [new("primary", "Mouse RGB", 1, false)];

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        var c0 = frame.Colors[0];
        var c1 = frame.Colors.Length > 1 ? frame.Colors[1] : c0;

        switch (spec.Family)
        {
            case HyperXDeviceFamily.PulsefireSurge:
            {
                Span<byte> buf = stackalloc byte[HyperXQuadCastProtocol.LegacyMouseReportLength];
                HyperXQuadCastProtocol.WritePulsefireSurgePacket(buf, c0, c1);
                stream.SetFeature(buf);
                break;
            }
            case HyperXDeviceFamily.PulsefireFpsCore:
            {
                Span<byte> buf = stackalloc byte[HyperXQuadCastProtocol.LegacyMouseReportLength];
                HyperXQuadCastProtocol.WritePulsefireFpsCorePacket(buf, c0);
                stream.SetFeature(buf);
                break;
            }
            case HyperXDeviceFamily.PulsefireHaste:
            {
                Span<byte> buf = stackalloc byte[HyperXQuadCastProtocol.ReportLength];
                HyperXQuadCastProtocol.WritePulsefireHasteSetupPacket(buf);
                stream.SetFeature(buf);
                HyperXQuadCastProtocol.WritePulsefireHasteColorPacket(buf, c0);
                stream.SetFeature(buf);
                break;
            }
        }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = $"Direct software mode only on {spec.DisplayName}; re-applied automatically by MarinRGB.";
        return false;
    }
}
