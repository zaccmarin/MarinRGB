using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace MarinRGB.Module.ASRockPolychrome;

public sealed class ASRockPolychromeModule : IAppModule
{
    public const string Id = "asrock-polychrome";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new ASRockPolychromePlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class ASRockPolychromePlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => ASRockPolychromeModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => d.VendorId == ASRockPolychromeProtocol.VendorId && ASRockPolychromeProtocol.TryGetProduct(d.ProductId, out _))
            .GroupBy(d => d.ProductId);

        var devices = new List<IRgbDevice>();
        foreach (var group in grouped)
        {
            var chosen = group
                .OrderByDescending(d => d.MaxOutputReportLength >= ASRockPolychromeProtocol.ReportLength)
                .FirstOrDefault(d => d.MaxOutputReportLength >= ASRockPolychromeProtocol.ReportLength)
                ?? group.FirstOrDefault();

            if (chosen is not null && ASRockPolychromeProtocol.TryGetProduct(group.Key, out var spec))
            {
                devices.Add(new ASRockPolychromeDevice(enumerator, chosen, manifest, spec));
            }
        }

        return devices;
    }
}

public sealed class ASRockPolychromeDevice : HidRgbDeviceBase
{
    private readonly ASRockProductSpec _spec;
    private readonly string _deviceId;
    private readonly string _displayName;
    private byte[] _activeZoneIndices = [0, 1, 2, 3, 4, 5];
    private byte _rgSwapMask;

    public ASRockPolychromeDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        ASRockProductSpec spec)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        _deviceId = $"asrock-polychrome-26ce-{descriptor.ProductId:x4}";
        _displayName = ResolveDisplayName(spec);
        if (!spec.IsMotherboard)
        {
            _activeZoneIndices = [2]; // Addressable header zone for DeskMini strip
        }
    }

    private static string ResolveDisplayName(ASRockProductSpec spec)
    {
        if (spec.IsMotherboard)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                var mfg = key?.GetValue("BaseBoardManufacturer") as string;
                var product = key?.GetValue("BaseBoardProduct") as string;
                if (!string.IsNullOrWhiteSpace(product) &&
                    !string.IsNullOrWhiteSpace(mfg) &&
                    mfg.Contains("ASRock", StringComparison.OrdinalIgnoreCase))
                {
                    return product.StartsWith("ASRock", StringComparison.OrdinalIgnoreCase)
                        ? product.Trim()
                        : $"ASRock {product.Trim()}";
                }
            }
            catch { }
        }

        return spec.DefaultName;
    }

    public override string DeviceId => _deviceId;
    public override string ModuleId => ASRockPolychromeModule.Id;
    public override string DisplayName => _displayName;
    public override string Vendor => "ASRock";
    public override DeviceCategory Category => DeviceCategory.Controller;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Controller,
        DeviceRoleNote = $"Polychrome USB · 26CE:{Descriptor.ProductId:X4}",
        HardwareSaveNote = "Commits current static colors to onboard controller memory."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones()
    {
        var list = new List<RgbZoneInfo>(_activeZoneIndices.Length);
        foreach (var z in _activeZoneIndices)
        {
            var label = z < ASRockPolychromeProtocol.ZoneNames.Length
                ? ASRockPolychromeProtocol.ZoneNames[z]
                : $"Zone {z + 1}";
            var isArgb = z is 2 or 3 or 7;
            list.Add(new RgbZoneInfo($"zone{z}", label, 1, isArgb));
        }
        return list;
    }

    protected override void OnConnected(IHidDeviceStream stream)
    {
        if (!_spec.IsMotherboard) return;
        ReadControllerConfig(stream);
    }

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> pkt = stackalloc byte[ASRockPolychromeProtocol.ReportLength];
        Span<byte> drain = stackalloc byte[ASRockPolychromeProtocol.ReportLength];

        for (var i = 0; i < _activeZoneIndices.Length; i++)
        {
            var zoneId = _activeZoneIndices[i];
            var color = frame.Colors[Math.Min(i, frame.Colors.Length - 1)];
            var rgSwap = ((_rgSwapMask >> zoneId) & 1) != 0;
            ASRockPolychromeProtocol.WriteZonePacket(pkt, zoneId, color, rgSwap);
            stream.Write(pkt);
            try { stream.Read(drain, TimeSpan.FromMilliseconds(50)); } catch { }
        }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = "ASRock Polychrome controller is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);
        Span<byte> pkt = stackalloc byte[ASRockPolychromeProtocol.ReportLength];
        Span<byte> drain = stackalloc byte[ASRockPolychromeProtocol.ReportLength];

        foreach (var zoneId in _activeZoneIndices)
        {
            var rgSwap = ((_rgSwapMask >> zoneId) & 1) != 0;
            ASRockPolychromeProtocol.WriteZonePacket(pkt, zoneId, scaled, rgSwap);
            Stream.Write(pkt);
            try { Stream.Read(drain, TimeSpan.FromMilliseconds(50)); } catch { }
        }

        Stream.Write(ASRockPolychromeProtocol.BuildCommitPacket());
        try { Stream.Read(drain, TimeSpan.FromMilliseconds(100)); } catch { }

        statusMessage = $"Committed {scaled.ToHex()} static fallback to {_displayName}.";
        return true;
    }

    private void ReadControllerConfig(IHidDeviceStream stream)
    {
        try
        {
            Span<byte> resp = stackalloc byte[ASRockPolychromeProtocol.ReportLength];

            // Read per-zone LED availability table (0x1E = zone not present on board).
            stream.Write(ASRockPolychromeProtocol.BuildReadHeaderPacket(ASRockPolychromeProtocol.ConfigLedCount));
            var read = stream.Read(resp, TimeSpan.FromMilliseconds(200));
            if (read >= 12)
            {
                var present = new List<byte>(ASRockPolychromeProtocol.MaxZones);
                for (byte z = 0; z < ASRockPolychromeProtocol.MaxZones; z++)
                {
                    var ledCount = resp[4 + z];
                    if (ledCount != ASRockPolychromeProtocol.ZoneUnavailableMarker && ledCount > 0)
                    {
                        present.Add(z);
                    }
                }

                if (present.Count > 0)
                {
                    _activeZoneIndices = present.ToArray();
                    InvalidateZones();
                }
            }

            // Read per-zone R/G swap bitmask.
            stream.Write(ASRockPolychromeProtocol.BuildReadHeaderPacket(ASRockPolychromeProtocol.ConfigRgSwap));
            read = stream.Read(resp, TimeSpan.FromMilliseconds(200));
            if (read >= 5)
            {
                _rgSwapMask = resp[4];
            }
        }
        catch { }
    }
}
