using System.Runtime.InteropServices;
using System.Text;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.App.Bootstrap;

public static class HardwareProbeRunner
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    public static int RunProbe(bool testConnect = false)
    {
        var attached = AttachConsole(AttachParentProcess);
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== MarinRGB Hardware Probe ===");
            sb.AppendLine($"Time (UTC): {DateTimeOffset.UtcNow:O}");
            sb.AppendLine($"TestConnect: {testConnect}");
            sb.AppendLine();

            using var result = new DisposableScope(ModuleBootstrapper.Build());
            var comp = result.Composition;

            sb.AppendLine($"-- Modules ({comp.LoadRecords.Count}) --");
            foreach (var rec in comp.LoadRecords)
            {
                sb.AppendLine($"  [{rec.Status,-22}] {rec.ModuleId,-24} v{rec.Version} ({rec.LifecycleMode}) - {rec.Reason}");
            }
            sb.AppendLine();

            var hidEnum = comp.Services.GetRequiredService<IHidDeviceEnumerator>();
            var knownVendors = new Dictionary<int, string>
            {
                [0x0B05] = "ASUS",
                [0x048D] = "Gigabyte / ITE",
                [0x0414] = "Gigabyte",
                [0x26CE] = "ASRock",
                [0x1B1C] = "Corsair",
                [0x046D] = "Logitech",
                [0x0951] = "HyperX (Kingston)",
                [0x03F0] = "HyperX (HP)",
                [0x1532] = "Razer",
                [0x2516] = "AMD / Cooler Master"
            };

            sb.AppendLine("-- USB HID Endpoints (Supported Vendors) --");
            var vendorGroups = hidEnum.EnumerateAll()
                .Where(d => knownVendors.ContainsKey(d.VendorId))
                .GroupBy(d => (d.VendorId, d.ProductId))
                .OrderBy(g => g.Key.VendorId)
                .ThenBy(g => g.Key.ProductId);

            foreach (var group in vendorGroups)
            {
                var vendorName = knownVendors[group.Key.VendorId];
                var prodName = group.Select(d => d.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "HID Device";
                var items = group.ToList();
                sb.AppendLine($"  {group.Key.VendorId:X4}:{group.Key.ProductId:X4} ({vendorName} - {prodName}): {items.Count} HID interface(s)");
                foreach (var d in items)
                {
                    sb.AppendLine($"    In={d.MaxInputReportLength}B Out={d.MaxOutputReportLength}B Feat={d.MaxFeatureReportLength}B  {d.DevicePath}");
                }
            }
            sb.AppendLine();

            sb.AppendLine("-- Discovered RGB Module Devices --");
            foreach (var plugin in comp.DevicePlugins)
            {
                var devs = plugin.DiscoverDevices();
                foreach (var d in devs)
                {
                    using (d)
                    {
                        var ka = d.Capabilities.KeepAliveIntervalMs is { } ms ? $"{ms}ms" : "none";
                        sb.AppendLine($"  [{d.Category,-10}] {d.DisplayName} ({d.DeviceId}) | ROMSave={d.Capabilities.SupportsHardwareSave} | KeepAlive={ka} | {d.Capabilities.DeviceRoleNote}");

                        if (testConnect)
                        {
                            try
                            {
                                d.Connect();
                                d.ApplyFrame(RenderFrame.Uniform(1, DateTimeOffset.UtcNow, RgbColor.Gold, Math.Max(1, d.Zones.Count)));
                                sb.AppendLine("      [OK] Connect + ApplyFrame(#D4A73A) succeeded.");
                            }
                            catch (Exception ex)
                            {
                                sb.AppendLine($"      [FAIL] {ex.GetType().Name}: {ex.Message}");
                            }
                            finally
                            {
                                try { d.Disconnect(); } catch { }
                            }
                        }
                    }
                }
            }
            sb.AppendLine();

            var pawn = comp.PawnIoChecker.Check();
            sb.AppendLine("-- PawnIO Driver --");
            sb.AppendLine($"  State: {pawn.State} - {pawn.Summary}");
            sb.AppendLine();

            sb.AppendLine("-- Conflicting Services --");
            foreach (var svc in comp.ConflictDetector.Scan().Where(s => s.IsInstalled))
            {
                sb.AppendLine($"  [{(svc.IsRunning ? "RUNNING" : "STOPPED"),-7}] {svc.ServiceName} - {svc.DisplayName}");
            }

            Console.WriteLine(sb.ToString());
            return 0;
        }
        finally
        {
            if (attached)
            {
                FreeConsole();
            }
        }
    }

    private sealed class DisposableScope(CompositionResult comp) : IDisposable
    {
        public CompositionResult Composition { get; } = comp;
        public void Dispose()
        {
            Composition.CoolingEngine.Dispose();
            Composition.LightingPipeline.Dispose();
            Composition.Services.Dispose();
        }
    }
}
