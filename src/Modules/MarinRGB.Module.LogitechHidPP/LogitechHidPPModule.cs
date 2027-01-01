using System.Diagnostics;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.LogitechHidPP;

public sealed class LogitechHidPPModule : IAppModule
{
    public const string Id = "logitech-hidpp";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new LogitechHidPPPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class LogitechHidPPPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => LogitechHidPPModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var matches = enumerator.Enumerate(LogitechHidPPProtocol.VendorId, LogitechHidPPProtocol.ProductId);
        // Pick the HID++ 2.0 long-report interface (20 bytes, MI_02&COL02).
        var chosen = matches
            .OrderByDescending(d => d.MaxOutputReportLength == LogitechHidPPProtocol.LongReportLength)
            .ThenByDescending(d => d.DevicePath.Contains("MI_02", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.MaxOutputReportLength >= LogitechHidPPProtocol.LongReportLength)
            .FirstOrDefault(d => d.MaxOutputReportLength >= LogitechHidPPProtocol.LongReportLength);

        if (chosen is null)
        {
            return Array.Empty<IRgbDevice>();
        }

        return [new LogitechProXTklDevice(enumerator, chosen, manifest)];
    }
}

public sealed class LogitechProXTklDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    private static readonly byte[] ProbeSlots = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF];

    private byte _deviceIndex = 0x01;
    private byte _rgbFeatureIndex;
    private ushort _rgbFeaturePage;
    private byte _perKeyFeatureIndex;
    private bool _swControlEnabled;

    public override string DeviceId => "logitech-proxtkl-046d-c547";
    public override string ModuleId => LogitechHidPPModule.Id;
    public override string DisplayName => "PRO X TKL";
    public override string Vendor => "Logitech";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        MaxFrameRateHz = 15,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = "LIGHTSPEED Wireless Dongle · 046D:C547 (stop LampArray if overridden)",
        HardwareSaveNote = "Commits static RGB effect to onboard memory slot."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("primary", "Keyboard Keys", 1, false),
        new("logo", "Logo / Accent", 1, false)
    ];

    protected override void OnConnected(IHidDeviceStream stream)
    {
        _swControlEnabled = false;
        ProbeReceiverSlots(stream);
    }

    protected override void OnDisconnecting()
    {
        _swControlEnabled = false;
    }

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        if (_rgbFeatureIndex == 0 && _perKeyFeatureIndex == 0)
        {
            ProbeReceiverSlots(stream);
            if (_rgbFeatureIndex == 0 && _perKeyFeatureIndex == 0)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, "PRO X TKL asleep or G HUB / LampArray holds HID++ RGB feature.");
            }
        }

        if (!_swControlEnabled && _rgbFeatureIndex != 0)
        {
            ClaimSwControl(stream, true);
            _swControlEnabled = true;
        }

        var c0 = frame.Colors[0];
        var c1 = frame.Colors.Length > 1 ? frame.Colors[1] : c0;

        Span<byte> pkt = stackalloc byte[LogitechHidPPProtocol.LongReportLength];

        if (_rgbFeatureIndex != 0)
        {
            // Per OpenRGB RGBController_LogitechHIDPP20: 0x8071 requires persist=true to commit live updates;
            // 0x8070 supports ephemeral persist=false live writes.
            var persist = _rgbFeaturePage != LogitechHidPPProtocol.FeatureRgbEffects;
            LogitechHidPPProtocol.WriteSetZoneStatic(pkt, _deviceIndex, _rgbFeatureIndex, _rgbFeaturePage, 0x00, c0, persistToOnboard: persist);
            WriteWithAck(stream, pkt);
            LogitechHidPPProtocol.WriteSetZoneStatic(pkt, _deviceIndex, _rgbFeatureIndex, _rgbFeaturePage, 0x01, c1, persistToOnboard: persist);
            WriteWithAck(stream, pkt);
        }
        else if (_perKeyFeatureIndex != 0)
        {
            LogitechHidPPProtocol.WritePerKeyRange(pkt, _deviceIndex, _perKeyFeatureIndex, 0x01, 0xFF, c0);
            stream.Write(pkt);
            LogitechHidPPProtocol.WritePerKeyFrameEnd(pkt, _deviceIndex, _perKeyFeatureIndex);
            stream.Write(pkt);
        }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = "Logitech LIGHTSPEED receiver is not connected.";
            return false;
        }

        if (_rgbFeatureIndex == 0)
        {
            ProbeReceiverSlots(Stream);
            if (_rgbFeatureIndex == 0)
            {
                Thread.Sleep(60);
                ProbeReceiverSlots(Stream);
            }
        }
        if (_rgbFeatureIndex == 0)
        {
            statusMessage = "Could not resolve HID++ RGB feature (wake keyboard or pause LampArray/G HUB in Diagnostics).";
            return false;
        }

        var scaled = staticColor.Scale(brightness);

        // Ensure 0x8071 RGB Effects control is active before writing persisted zone effects,
        // and pace writes with HID++ ACK reads so LIGHTSPEED wireless never drops packets.
        ClaimSwControl(Stream, true);
        Span<byte> pkt = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
        LogitechHidPPProtocol.WriteSetZoneStatic(pkt, _deviceIndex, _rgbFeatureIndex, _rgbFeaturePage, 0x00, scaled, persistToOnboard: true);
        WriteWithAck(Stream, pkt);
        LogitechHidPPProtocol.WriteSetZoneStatic(pkt, _deviceIndex, _rgbFeatureIndex, _rgbFeaturePage, 0x01, scaled, persistToOnboard: true);
        WriteWithAck(Stream, pkt);

        if (_rgbFeaturePage == LogitechHidPPProtocol.FeatureRgbEffects)
        {
            // Legacy 0x8070 requires releasing SW control to display onboard firmware playback.
            ClaimSwControl(Stream, false);
            _swControlEnabled = false;
        }
        else
        {
            // On 0x8071 (PRO X TKL), persist=true already commits the static color to flash.
            // Releasing to mode=0x01/flags=0x00 reverts the keyboard back to its 0x8100 onboard/G-HUB profile!
            _swControlEnabled = true;
        }

        statusMessage = $"Saved {scaled.ToHex()} static preset to PRO X TKL onboard memory (slot {_deviceIndex}).";
        return true;
    }

    private void ClaimSwControl(IHidDeviceStream stream, bool enable)
    {
        if (_rgbFeatureIndex == 0) return;

        if (_rgbFeaturePage == LogitechHidPPProtocol.FeatureRgbEffects)
        {
            WriteWithAck(stream, LogitechHidPPProtocol.BuildSetSwControl8070(_deviceIndex, _rgbFeatureIndex, enable));
        }
        else
        {
            // Keep flags=0x06 on 0x8071 so the firmware zone effect engine stays active while applying SetZoneStatic.
            WriteWithAck(stream, LogitechHidPPProtocol.BuildSetSwControl8071(_deviceIndex, _rgbFeatureIndex, enable ? (byte)0x03 : (byte)0x01, enable ? (byte)0x06 : (byte)0x00));
            if (enable)
            {
                WriteWithAck(stream, LogitechHidPPProtocol.BuildSetRgbPowerMode(_deviceIndex, _rgbFeatureIndex, 0x01));
            }
        }
    }

    private void WriteWithAck(IHidDeviceStream stream, ReadOnlySpan<byte> packet)
    {
        stream.Write(packet);

        // Wait briefly for the matching HID++ 2.0 ACK (draining unsolicited events) using monotonic timing
        // so back-to-back wireless LIGHTSPEED packets are never dropped or reordered.
        try
        {
            Span<byte> resp = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            var startTicks = Stopwatch.GetTimestamp();
            var budget = TimeSpan.FromMilliseconds(120);
            var stepCap = TimeSpan.FromMilliseconds(40);

            while (true)
            {
                var remaining = budget - Stopwatch.GetElapsedTime(startTicks);
                if (remaining <= TimeSpan.Zero) break;

                var timeout = remaining > stepCap ? stepCap : remaining;
                var read = stream.Read(resp, timeout);
                if (read <= 0) break;

                if (read >= 4 &&
                    resp[0] == LogitechHidPPProtocol.ReportIdLong &&
                    resp[1] == _deviceIndex &&
                    (resp[2] == packet[2] || resp[2] == 0xFF) &&
                    (resp[3] & 0x0F) == LogitechHidPPProtocol.SoftwareId)
                {
                    return;
                }
            }
        }
        catch { }
    }

    private void ProbeReceiverSlots(IHidDeviceStream stream)
    {
        _rgbFeatureIndex = 0;
        _perKeyFeatureIndex = 0;
        _rgbFeaturePage = 0;

        foreach (var slot in ProbeSlots)
        {
            var idx8071 = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeatureRgbEffectsV2);
            if (idx8071 > 0)
            {
                _deviceIndex = slot;
                _rgbFeatureIndex = idx8071;
                _rgbFeaturePage = LogitechHidPPProtocol.FeatureRgbEffectsV2;
                _perKeyFeatureIndex = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeaturePerKeyV2);
                return;
            }

            var idx8070 = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeatureRgbEffects);
            if (idx8070 > 0)
            {
                _deviceIndex = slot;
                _rgbFeatureIndex = idx8070;
                _rgbFeaturePage = LogitechHidPPProtocol.FeatureRgbEffects;
                return;
            }

            var idx8081 = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeaturePerKeyV2);
            if (idx8081 > 0)
            {
                _deviceIndex = slot;
                _perKeyFeatureIndex = idx8081;
                return;
            }
        }
    }

    private static byte QueryFeatureIndex(IHidDeviceStream stream, byte slot, ushort featureId)
    {
        try
        {
            Span<byte> req = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            Span<byte> resp = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            LogitechHidPPProtocol.WriteGetFeatureIndex(req, slot, featureId);
            stream.Write(req);

            var startTicks = Stopwatch.GetTimestamp();
            var budget = TimeSpan.FromMilliseconds(180);
            var stepCap = TimeSpan.FromMilliseconds(50);

            while (true)
            {
                var remaining = budget - Stopwatch.GetElapsedTime(startTicks);
                if (remaining <= TimeSpan.Zero) break;

                var timeout = remaining > stepCap ? stepCap : remaining;
                var read = stream.Read(resp, timeout);
                if (read <= 0) break;

                if (read >= 5 &&
                    resp[0] == LogitechHidPPProtocol.ReportIdLong &&
                    resp[1] == slot &&
                    resp[2] == 0x00 &&
                    (resp[3] & 0x0F) == LogitechHidPPProtocol.SoftwareId)
                {
                    return resp[4];
                }
            }
        }
        catch { }
        return 0;
    }
}
