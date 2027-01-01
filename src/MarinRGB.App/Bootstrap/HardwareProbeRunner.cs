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
            var targetIds = new (int Vid, int Pid, string Label)[]
            {
                (0x0B05, 0x1939, "ASUS ROG STRIX B550-F Aura (+ ARGB Headers)"),
                (0x1B1C, 0x0C0B, "Corsair Lighting Node Pro"),
                (0x046D, 0xC547, "Logitech LIGHTSPEED Receiver (PRO X TKL)"),
                (0x0951, 0x171F, "HyperX QuadCast S (RGB HID)"),
                (0x0951, 0x171D, "HyperX QuadCast S (Audio - Filtered)"),
                (0x1532, 0x0C02, "Razer Goliathus Extended Chroma"),
                (0x2516, 0x014D, "AMD Radeon RX 6950 XT USB LED (Cooler Master)"),
                (0x1532, 0x00C1, "Razer Viper V3 Pro (No RGB - Ignored)")
            };

            sb.AppendLine("-- USB HID Endpoints --");
            foreach (var (vid, pid, label) in targetIds)
            {
                var found = hidEnum.Enumerate(vid, pid);
                sb.AppendLine($"  {vid:X4}:{pid:X4} ({label}): {found.Count} HID interface(s)");
                foreach (var d in found)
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
