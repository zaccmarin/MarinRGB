using System.ServiceProcess;

namespace MarinRGB.Core.SystemIntegration;

public sealed record ConflictingServiceInfo(
    string ServiceName,
    string DisplayName,
    string Impact,
    bool IsInstalled,
    bool IsRunning);

public sealed class ConflictDetector
{
    private static readonly (string Name, string Display, string Impact)[] KnownConflicts =
    [
        ("SignalRgb.Service", "SignalRGB Service", "Competes for all USB RGB HID endpoints and fans"),
        ("ArmouryCrateService", "Armoury Crate Service", "Competes for ASUS Aura USB lighting"),
        ("LightingService", "ASUS Aura LightingService", "Legacy ASUS Aura background RGB service"),
        ("AsusFanControlService", "ASUS Fan Control Service", "Competes for motherboard fan headers"),
        ("CorsairService", "Corsair iCUE Service", "Competes for Corsair USB lighting controllers"),
        ("LGHUBUpdaterService", "Logitech G HUB Service", "May re-claim Logitech HID++ device lighting"),
        ("logi_lamparray_service", "Logitech LampArray Service", "Windows Dynamic Lighting override for Logitech G devices"),
        ("Razer Game Manager Service 3", "Razer Game Manager", "May interfere with Razer Chroma HID control"),
        ("Razer Chroma SDK Service", "Razer Chroma SDK Service", "Competes for Razer Chroma USB lighting")
    ];

    public IReadOnlyList<ConflictingServiceInfo> Scan()
    {
        var results = new List<ConflictingServiceInfo>(KnownConflicts.Length);
        foreach (var (name, display, impact) in KnownConflicts)
        {
            var installed = WindowsServiceHelper.TryGetStatus(name, out var status);
            results.Add(new ConflictingServiceInfo(name, display, impact, installed, installed && status == ServiceControllerStatus.Running));
        }
        return results;
    }

    public bool TryStopService(string serviceName, out string message) =>
        WindowsServiceHelper.TryStop(serviceName, serviceName, TimeSpan.FromSeconds(8), out message);

    public bool TryStartService(string serviceName, out string message) =>
        WindowsServiceHelper.TryStart(serviceName, serviceName, TimeSpan.FromSeconds(8), out message);
}
