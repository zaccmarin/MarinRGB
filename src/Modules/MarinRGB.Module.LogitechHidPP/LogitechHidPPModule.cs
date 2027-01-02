using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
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

internal readonly record struct ProbedLogitechSlot(
    byte DeviceIndex,
    byte RgbFeatureIndex,
    ushort RgbFeaturePage,
    byte PerKeyFeatureIndex,
    string? DeviceName,
    int ZoneCount);

internal sealed class SharedLogitechReceiverStream(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor)
{
    private readonly object _gate = new();
    private IHidDeviceStream? _inner;
    private int _refCount;

    public IHidDeviceStream AcquireLease()
    {
        lock (_gate)
        {
            _inner ??= enumerator.Open(descriptor);
            _refCount++;
            return new Lease(this, descriptor);
        }
    }

    private void ReleaseLease()
    {
        lock (_gate)
        {
            if (_refCount > 0) _refCount--;
            if (_refCount == 0 && _inner is not null)
            {
                try { _inner.Dispose(); } catch { }
                _inner = null;
            }
        }
    }

    private IHidDeviceStream RequireInnerLocked()
    {
        if (_inner is null)
        {
            throw new HidIoException(DeviceFailureKind.Disconnected, $"Logitech receiver {descriptor.ProductId:X4} stream is closed.");
        }
        return _inner;
    }

    private sealed class Lease(SharedLogitechReceiverStream owner, IHidDeviceDescriptor descriptor) : IHidDeviceStream
    {
        private int _disposed;
        public IHidDeviceDescriptor Descriptor => descriptor;

        public void Write(ReadOnlySpan<byte> report)
        {
            lock (owner._gate)
            {
                owner.RequireInnerLocked().Write(report);
            }
        }

        public int Read(Span<byte> buffer, TimeSpan timeout)
        {
            lock (owner._gate)
            {
                return owner.RequireInnerLocked().Read(buffer, timeout);
            }
        }

        public void SetFeature(ReadOnlySpan<byte> report)
        {
            lock (owner._gate)
            {
                owner.RequireInnerLocked().SetFeature(report);
            }
        }

        public void GetFeature(Span<byte> report)
        {
            lock (owner._gate)
            {
                owner.RequireInnerLocked().GetFeature(report);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseLease();
            }
        }
    }
}

internal sealed class SharedStreamEnumeratorAdapter(
    IHidDeviceEnumerator inner,
    SharedLogitechReceiverStream shared) : IHidDeviceEnumerator
{
    public IReadOnlyList<IHidDeviceDescriptor> Enumerate(int vendorId, int productId) => inner.Enumerate(vendorId, productId);
    public IReadOnlyList<IHidDeviceDescriptor> EnumerateAll() => inner.EnumerateAll();
    public IHidDeviceStream Open(IHidDeviceDescriptor descriptor) => shared.AcquireLease();
}

public sealed class LogitechHidPPPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    private const int HidPPUsagePage = 0xFF00;
    private static readonly byte[] ReceiverSlots = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF];
    private static readonly byte[] WiredSlots = [0xFF, 0x01];

    public string ModuleId => LogitechHidPPModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var candidates = all
            .Where(d =>
                d.VendorId == LogitechHidPPProtocol.VendorId &&
                !LogitechHidPPProtocol.ExcludedOfficeReceiverPids.Contains(d.ProductId) &&
                d.MaxOutputReportLength >= LogitechHidPPProtocol.LongReportLength &&
                IsEligibleHidPPInterface(d))
            .GroupBy(d => GetPhysicalDeviceKey(d));

        var devices = new List<IRgbDevice>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pidCounts = new Dictionary<int, int>();

        foreach (var group in candidates)
        {
            var chosen = group
                .OrderByDescending(d => d.UsagePage == HidPPUsagePage)
                .ThenByDescending(d => d.MaxOutputReportLength == LogitechHidPPProtocol.LongReportLength && d.MaxInputReportLength == LogitechHidPPProtocol.LongReportLength)
                .ThenByDescending(d => d.MaxOutputReportLength == LogitechHidPPProtocol.LongReportLength)
                .ThenByDescending(d => d.DevicePath.Contains("MI_02", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => d.DevicePath.Contains("MI_01", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (chosen is null) continue;

            var instanceIndex = pidCounts.GetValueOrDefault(chosen.ProductId, 0);
            pidCounts[chosen.ProductId] = instanceIndex + 1;

            var isReceiver = LogitechHidPPProtocol.LightspeedReceiverPids.Contains(chosen.ProductId);
            var isKnownWired = LogitechHidPPProtocol.KnownProductNames.ContainsKey(chosen.ProductId);
            var slotsToProbe = isReceiver ? ReceiverSlots : WiredSlots;

            var probed = TryProbeDevice(chosen, slotsToProbe);
            if (probed.Count > 0)
            {
                // Share a single ref-counted HidStream across all logical slots on the same physical receiver
                // so slot 1 ACKs never pile up in slot 2's unread OS HID buffer.
                IHidDeviceEnumerator deviceEnum = probed.Count > 1
                    ? new SharedStreamEnumeratorAdapter(enumerator, new SharedLogitechReceiverStream(enumerator, chosen))
                    : enumerator;

                foreach (var slot in probed)
                {
                    var dev = new LogitechHidPPDevice(
                        deviceEnum,
                        chosen,
                        manifest,
                        slot.DeviceIndex,
                        slot.DeviceName,
                        slot.ZoneCount,
                        slot.RgbFeatureIndex,
                        slot.RgbFeaturePage,
                        slot.PerKeyFeatureIndex,
                        instanceIndex);
                    if (seenIds.Add(dev.DeviceId))
                    {
                        devices.Add(dev);
                    }
                }
            }
            else if (isReceiver || isKnownWired)
            {
                // Wireless device may currently be asleep or in a unit-test stub without an open stream.
                byte defaultSlot = isReceiver ? (byte)0x01 : (byte)0xFF;
                var dev = new LogitechHidPPDevice(enumerator, chosen, manifest, defaultSlot, instanceIndex: instanceIndex);
                if (seenIds.Add(dev.DeviceId))
                {
                    devices.Add(dev);
                }
            }
        }

        return devices;
    }

    private static bool IsEligibleHidPPInterface(IHidDeviceDescriptor d)
    {
        // Prefer vendor HID++ collection (UsagePage 0xFF00); never probe unknown Logitech devices (webcams/wheels)
        // that expose a non-HID++ usage page. Allow UsagePage == 0 (when descriptor didn't report usage) only for known gaming PIDs.
        if (d.UsagePage == HidPPUsagePage) return true;
        if (d.UsagePage != 0) return false;
        return LogitechHidPPProtocol.LightspeedReceiverPids.Contains(d.ProductId) ||
               LogitechHidPPProtocol.KnownProductNames.ContainsKey(d.ProductId);
    }

    private List<ProbedLogitechSlot> TryProbeDevice(IHidDeviceDescriptor descriptor, byte[] slots)
    {
        var results = new List<ProbedLogitechSlot>();
        try
        {
            using var stream = enumerator.Open(descriptor);
            foreach (var slot in slots)
            {
                var found = LogitechHidPPDevice.ProbeSingleSlot(stream, slot);
                if (found is not null)
                {
                    results.Add(found.Value);
                    // Direct wired USB devices only occupy one logical slot.
                    if (slot == 0xFF && !LogitechHidPPProtocol.LightspeedReceiverPids.Contains(descriptor.ProductId))
                    {
                        break;
                    }
                }
            }
        }
        catch
        {
            // Device busy, asleep, or stub enumerator without OpenFactory.
        }
        return results;
    }

    private static string GetPhysicalDeviceKey(IHidDeviceDescriptor d)
    {
        // Strip Windows HID interface/collection suffix (&mi_02&col02...) so multiple collections on one physical USB device collapse together.
        var normalized = Regex.Replace(d.DevicePath ?? string.Empty, @"&mi_[0-9a-f]{2}.*$", string.Empty, RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"&col[0-9a-f]{2}.*$", string.Empty, RegexOptions.IgnoreCase);
        return $"{d.ProductId:X4}|{normalized}";
    }
}

public class LogitechHidPPDevice : HidRgbDeviceBase
{
    private static readonly byte[] FallbackProbeSlots = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF];

    private readonly string _deviceId;
    private readonly bool _pinToSlot;
    private string _displayName;
    private int _zoneCount;
    private byte _deviceIndex;
    private byte _rgbFeatureIndex;
    private ushort _rgbFeaturePage;
    private byte _perKeyFeatureIndex;
    private bool _swControlEnabled;

    public LogitechHidPPDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        byte deviceIndex = 0x01,
        string? discoveredName = null,
        int zoneCount = 2,
        byte rgbFeatureIndex = 0,
        ushort rgbFeaturePage = 0,
        byte perKeyFeatureIndex = 0,
        int instanceIndex = 0)
        : base(enumerator, descriptor, manifest)
    {
        _deviceIndex = deviceIndex;
        _pinToSlot = rgbFeatureIndex != 0 || perKeyFeatureIndex != 0;
        _rgbFeatureIndex = rgbFeatureIndex;
        _rgbFeaturePage = rgbFeaturePage;
        _perKeyFeatureIndex = perKeyFeatureIndex;
        _zoneCount = Math.Clamp(zoneCount, 1, 8);
        _displayName = ResolveInitialName(descriptor, discoveredName);
        _deviceId = BuildDeviceId(descriptor.ProductId, deviceIndex, instanceIndex);
    }

    private static string BuildDeviceId(int productId, byte slot, int instanceIndex = 0)
    {
        var suffix = instanceIndex > 0 ? $"-{instanceIndex + 1}" : string.Empty;
        // Preserve existing profile ID for 046D:C547 slot 1.
        if (productId == LogitechHidPPProtocol.ProductId && slot == 0x01 && instanceIndex == 0)
        {
            return "logitech-proxtkl-046d-c547";
        }
        return $"logitech-046d-{productId:x4}-s{slot:x2}{suffix}";
    }

    private static string ResolveInitialName(IHidDeviceDescriptor descriptor, string? discoveredName)
    {
        if (!string.IsNullOrWhiteSpace(discoveredName))
        {
            return discoveredName.Trim();
        }
        if (LogitechHidPPProtocol.KnownProductNames.TryGetValue(descriptor.ProductId, out var known))
        {
            return known;
        }
        if (!string.IsNullOrWhiteSpace(descriptor.ProductName) &&
            !descriptor.ProductName.Equals("USB Receiver", StringComparison.OrdinalIgnoreCase))
        {
            return descriptor.ProductName.Trim();
        }
        return $"Logitech G ({descriptor.ProductId:X4})";
    }

    public override string DeviceId => _deviceId;
    public override string ModuleId => LogitechHidPPModule.Id;
    public override string DisplayName => _displayName;
    public override string Vendor => "Logitech";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = _rgbFeatureIndex != 0 || _perKeyFeatureIndex == 0,
        MaxFrameRateHz = 15,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = $"HID++ 2.0 · 046D:{Descriptor.ProductId:X4} (slot 0x{_deviceIndex:X2})",
        HardwareSaveNote = _rgbFeatureIndex == 0 && _perKeyFeatureIndex != 0
            ? "Per-key streaming device (0x8081) does not expose onboard zone ROM save."
            : "Commits static RGB effect to onboard memory."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones()
    {
        if (_zoneCount <= 1)
        {
            return [new("primary", "Primary RGB", 1, false)];
        }
        if (_zoneCount == 2)
        {
            return
            [
                new("primary", "Primary Zone", 1, false),
                new("secondary", "Logo / Accent", 1, false)
            ];
        }

        var zones = new List<RgbZoneInfo>(_zoneCount);
        for (var i = 0; i < _zoneCount; i++)
        {
            zones.Add(new RgbZoneInfo($"zone{i}", $"Zone {i + 1}", 1, false));
        }
        return zones;
    }

    protected override void OnConnected(IHidDeviceStream stream)
    {
        _swControlEnabled = false;
        RefreshFeatures(stream);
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
            RefreshFeatures(stream);
            if (_rgbFeatureIndex == 0 && _perKeyFeatureIndex == 0)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"{_displayName} is asleep or G HUB / LampArray holds HID++ RGB feature.");
            }
        }

        if (!_swControlEnabled && _rgbFeatureIndex != 0)
        {
            // Active SW mode (flags=0x05) keeps live updates volatile in RAM, avoiding onboard flash wear on 0x8071.
            ClaimSwControl(stream, enable: true, forHardwareCommit: false);
            _swControlEnabled = true;
        }

        Span<byte> pkt = stackalloc byte[LogitechHidPPProtocol.LongReportLength];

        // On 0x8071 keyboards that also expose 0x8081 PerKey v2, prefer volatile 0x8081 streaming for uniform live frames
        // so animated effects never touch onboard non-volatile memory.
        var isUniform = true;
        for (var i = 1; i < frame.Colors.Length; i++)
        {
            if (frame.Colors[i] != frame.Colors[0]) { isUniform = false; break; }
        }

        if (_perKeyFeatureIndex != 0 && (_rgbFeatureIndex == 0 || (_rgbFeaturePage == LogitechHidPPProtocol.FeatureRgbEffectsV2 && isUniform)))
        {
            LogitechHidPPProtocol.WritePerKeyRange(pkt, _deviceIndex, _perKeyFeatureIndex, 0x01, 0xFF, frame.Colors[0]);
            stream.Write(pkt);
            LogitechHidPPProtocol.WritePerKeyFrameEnd(pkt, _deviceIndex, _perKeyFeatureIndex);
            stream.Write(pkt);
        }
        else if (_rgbFeatureIndex != 0)
        {
            // Always use volatile persistToOnboard=false for live streaming; reserve persistent flash writes for TrySaveHardwareFallback.
            for (byte z = 0; z < _zoneCount; z++)
            {
                var c = frame.Colors[Math.Min(z, frame.Colors.Length - 1)];
                LogitechHidPPProtocol.WriteSetZoneStatic(pkt, _deviceIndex, _rgbFeatureIndex, _rgbFeaturePage, z, c, persistToOnboard: false);
                WriteWithAck(stream, pkt);
            }
        }
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        var stream = Stream;
        if (stream is null)
        {
            statusMessage = $"{_displayName} is not connected.";
            return false;
        }

        if (_rgbFeatureIndex == 0)
        {
            RefreshFeatures(stream);
            if (_rgbFeatureIndex == 0)
            {
                Thread.Sleep(60);
                RefreshFeatures(stream);
            }
        }
        if (_rgbFeatureIndex == 0)
        {
            statusMessage = "Could not resolve HID++ RGB feature (wake device or pause LampArray/G HUB in Diagnostics).";
            return false;
        }

        var scaled = staticColor.Scale(brightness);

        ClaimSwControl(stream, enable: true, forHardwareCommit: true);
        Span<byte> pkt = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
        for (byte z = 0; z < _zoneCount; z++)
        {
            LogitechHidPPProtocol.WriteSetZoneStatic(pkt, _deviceIndex, _rgbFeatureIndex, _rgbFeaturePage, z, scaled, persistToOnboard: true);
            WriteWithAck(stream, pkt);
        }

        if (_rgbFeaturePage == LogitechHidPPProtocol.FeatureRgbEffects)
        {
            ClaimSwControl(stream, enable: false, forHardwareCommit: false);
            _swControlEnabled = false;
        }
        else
        {
            _swControlEnabled = true;
        }

        statusMessage = $"Saved {scaled.ToHex()} static preset to {_displayName} onboard memory.";
        return true;
    }

    private void ClaimSwControl(IHidDeviceStream stream, bool enable, bool forHardwareCommit = false)
    {
        if (_rgbFeatureIndex == 0) return;

        if (_rgbFeaturePage == LogitechHidPPProtocol.FeatureRgbEffects)
        {
            WriteWithAck(stream, LogitechHidPPProtocol.BuildSetSwControl8070(_deviceIndex, _rgbFeatureIndex, enable));
        }
        else
        {
            var flags = enable ? (forHardwareCommit ? (byte)0x06 : (byte)0x05) : (byte)0x00;
            WriteWithAck(stream, LogitechHidPPProtocol.BuildSetSwControl8071(_deviceIndex, _rgbFeatureIndex, enable ? (byte)0x03 : (byte)0x01, flags));
            if (enable)
            {
                WriteWithAck(stream, LogitechHidPPProtocol.BuildSetRgbPowerMode(_deviceIndex, _rgbFeatureIndex, 0x01));
            }
        }
    }

    private void WriteWithAck(IHidDeviceStream stream, ReadOnlySpan<byte> packet)
    {
        stream.Write(packet);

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

                if (MatchesHidPPResponse(resp, read, _deviceIndex, packet[2], packet[3], out _))
                {
                    return;
                }
            }
        }
        catch { }
    }

    private void RefreshFeatures(IHidDeviceStream stream)
    {
        var slots = _pinToSlot ? [_deviceIndex] : FallbackProbeSlots;

        // Try current device index first before scanning fallback slots.
        var direct = ProbeSingleSlot(stream, _deviceIndex);
        if (direct is not null)
        {
            ApplyProbedSlot(direct.Value);
            return;
        }

        if (_pinToSlot) return;

        foreach (var slot in slots)
        {
            if (slot == _deviceIndex) continue;
            var probed = ProbeSingleSlot(stream, slot);
            if (probed is not null)
            {
                ApplyProbedSlot(probed.Value);
                return;
            }
        }
    }

    private void ApplyProbedSlot(ProbedLogitechSlot slot)
    {
        var capChanged = _deviceIndex != slot.DeviceIndex ||
                         (_rgbFeatureIndex == 0) != (slot.RgbFeatureIndex == 0) ||
                         (_perKeyFeatureIndex == 0) != (slot.PerKeyFeatureIndex == 0);
        _deviceIndex = slot.DeviceIndex;
        _rgbFeatureIndex = slot.RgbFeatureIndex;
        _rgbFeaturePage = slot.RgbFeaturePage;
        _perKeyFeatureIndex = slot.PerKeyFeatureIndex;

        if (capChanged)
        {
            InvalidateCapabilities();
        }

        if (!string.IsNullOrWhiteSpace(slot.DeviceName))
        {
            _displayName = slot.DeviceName;
        }

        var clampedZones = Math.Clamp(slot.ZoneCount, 1, 8);
        if (clampedZones != _zoneCount)
        {
            _zoneCount = clampedZones;
            InvalidateZones();
        }
    }

    internal static ProbedLogitechSlot? ProbeSingleSlot(IHidDeviceStream stream, byte slot)
    {
        byte rgbIdx = 0;
        ushort rgbPage = 0;
        byte perKeyIdx = 0;

        var idx8071 = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeatureRgbEffectsV2);
        if (idx8071 > 0)
        {
            rgbIdx = idx8071;
            rgbPage = LogitechHidPPProtocol.FeatureRgbEffectsV2;
            perKeyIdx = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeaturePerKeyV2);
        }
        else
        {
            var idx8070 = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeatureRgbEffects);
            if (idx8070 > 0)
            {
                rgbIdx = idx8070;
                rgbPage = LogitechHidPPProtocol.FeatureRgbEffects;
            }
            else
            {
                var idx8081 = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeaturePerKeyV2);
                if (idx8081 > 0)
                {
                    perKeyIdx = idx8081;
                }
            }
        }

        if (rgbIdx == 0 && perKeyIdx == 0)
        {
            return null;
        }

        var name = TryQueryDeviceName(stream, slot);
        var zoneCount = rgbIdx > 0 ? QueryZoneCount(stream, slot, rgbIdx) : 1;
        return new ProbedLogitechSlot(slot, rgbIdx, rgbPage, perKeyIdx, name, zoneCount);
    }

    private static string? TryQueryDeviceName(IHidDeviceStream stream, byte slot)
    {
        try
        {
            var nameFeatureIdx = QueryFeatureIndex(stream, slot, LogitechHidPPProtocol.FeatureDeviceName);
            if (nameFeatureIdx == 0) return null;

            Span<byte> req = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            Span<byte> resp = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            LogitechHidPPProtocol.WriteGetNameLength(req, slot, nameFeatureIdx);
            if (!TryExchange(stream, slot, nameFeatureIdx, req, resp, 120)) return null;

            var length = resp[4];
            if (length == 0 || length > 64) return null;

            var sb = new StringBuilder(length);
            for (byte offset = 0; offset < length; offset += 16)
            {
                LogitechHidPPProtocol.WriteGetNameChunk(req, slot, nameFeatureIdx, offset);
                if (!TryExchange(stream, slot, nameFeatureIdx, req, resp, 120)) break;

                var chunkLen = Math.Min(16, length - offset);
                for (var i = 0; i < chunkLen; i++)
                {
                    var b = resp[4 + i];
                    if (b == 0) break;
                    if (b >= 0x20 && b < 0x7F) sb.Append((char)b);
                }
            }

            var result = sb.ToString().Trim();
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
        catch
        {
            return null;
        }
    }

    private static int QueryZoneCount(IHidDeviceStream stream, byte slot, byte rgbFeatureIndex)
    {
        try
        {
            Span<byte> req = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            Span<byte> resp = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            LogitechHidPPProtocol.WriteGetRgbZoneCount(req, slot, rgbFeatureIndex);
            if (TryExchange(stream, slot, rgbFeatureIndex, req, resp, 120) && resp[4] is > 0 and <= 8)
            {
                return resp[4];
            }
        }
        catch { }

        return 2;
    }

    private static byte QueryFeatureIndex(IHidDeviceStream stream, byte slot, ushort featureId)
    {
        try
        {
            Span<byte> req = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            Span<byte> resp = stackalloc byte[LogitechHidPPProtocol.LongReportLength];
            LogitechHidPPProtocol.WriteGetFeatureIndex(req, slot, featureId);
            if (TryExchange(stream, slot, 0x00, req, resp, 150))
            {
                return resp[4];
            }
        }
        catch { }
        return 0;
    }

    private static bool TryExchange(
        IHidDeviceStream stream,
        byte slot,
        byte expectedFeatureIndex,
        ReadOnlySpan<byte> req,
        Span<byte> resp,
        int budgetMs)
    {
        stream.Write(req);

        var startTicks = Stopwatch.GetTimestamp();
        var budget = TimeSpan.FromMilliseconds(budgetMs);
        var stepCap = TimeSpan.FromMilliseconds(45);

        while (true)
        {
            var remaining = budget - Stopwatch.GetElapsedTime(startTicks);
            if (remaining <= TimeSpan.Zero) return false;

            var timeout = remaining > stepCap ? stepCap : remaining;
            var read = stream.Read(resp, timeout);
            if (read <= 0) return false;

            if (MatchesHidPPResponse(resp, read, slot, expectedFeatureIndex, req[3], out var isError))
            {
                return !isError;
            }
        }
    }

    internal static bool MatchesHidPPResponse(
        ReadOnlySpan<byte> resp,
        int read,
        byte slot,
        byte expectedFeatureIndex,
        byte expectedFnAndSwId,
        out bool isError)
    {
        isError = false;
        if (read < 5) return false;
        if (resp[0] != LogitechHidPPProtocol.ReportIdLong && resp[0] != LogitechHidPPProtocol.ReportIdShort)
        {
            return false;
        }
        if (resp[1] != slot) return false;

        // HID++ 1.0 error packet (0x8F) — commonly returned in 7-byte short reports for absent/asleep receiver slots.
        if (resp[2] == 0x8F)
        {
            isError = true;
            return true;
        }

        // HID++ 2.0 error packet: [2]=0xFF, [3]=echoed featureIndex, [4]=echoed (fn|swId), [5]=errorCode
        if (resp[2] == 0xFF)
        {
            if (resp[3] == expectedFeatureIndex && resp[4] == expectedFnAndSwId)
            {
                isError = true;
                return true;
            }
            return false;
        }

        // Standard HID++ 2.0 reply: exact featureIndex + functionId + softwareId match.
        return resp[2] == expectedFeatureIndex && resp[3] == expectedFnAndSwId;
    }
}

/// <summary>
/// Compatibility alias for existing tests and callers targeting Logitech LIGHTSPEED receivers.
/// </summary>
public sealed class LogitechProXTklDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest) : LogitechHidPPDevice(enumerator, descriptor, manifest, deviceIndex: 0x01, discoveredName: "PRO X TKL", zoneCount: 2);
