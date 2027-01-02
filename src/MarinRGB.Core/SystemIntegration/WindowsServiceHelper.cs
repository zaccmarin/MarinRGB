using System.ServiceProcess;

namespace MarinRGB.Core.SystemIntegration;

/// <summary>
/// Shared Windows Service Control Manager (SCM) start/stop/query helper used by
/// ConflictDetector and ServiceControlClient.
/// </summary>
internal static class WindowsServiceHelper
{
    public static bool TryGetStatus(string serviceName, out ServiceControllerStatus status)
    {
        try
        {
            using var svc = new ServiceController(serviceName);
            status = svc.Status;
            return true;
        }
        catch
        {
            status = default;
            return false;
        }
    }

    public static bool TryStart(string serviceName, string displayLabel, TimeSpan timeout, out string message)
    {
        try
        {
            using var svc = new ServiceController(serviceName);
            if (svc.Status == ServiceControllerStatus.Running)
            {
                message = $"{displayLabel} is already running.";
                return true;
            }
            if (svc.Status != ServiceControllerStatus.StartPending)
            {
                svc.Start();
            }
            svc.WaitForStatus(ServiceControllerStatus.Running, timeout);
            message = $"Started {displayLabel}.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Could not start {serviceName} (run as Administrator): {ex.Message}";
            return false;
        }
    }

    public static bool TryStop(string serviceName, string displayLabel, TimeSpan timeout, out string message)
    {
        try
        {
            using var svc = new ServiceController(serviceName);
            if (svc.Status == ServiceControllerStatus.Stopped)
            {
                message = $"{displayLabel} is already stopped.";
                return true;
            }
            if (svc.Status != ServiceControllerStatus.StopPending)
            {
                svc.Stop();
            }
            svc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            message = $"Stopped {displayLabel}.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Could not stop {serviceName} (run as Administrator): {ex.Message}";
            return false;
        }
    }
}
