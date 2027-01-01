using System.IO.Pipes;
using System.ServiceProcess;
using System.Text;

namespace MarinRGB.Core.SystemIntegration;

public enum BackgroundServiceState
{
    NotInstalled,
    Stopped,
    Running
}

public sealed record BackgroundServiceStatus(BackgroundServiceState State, string Summary);

/// <summary>
/// Manages status checks and clean Named Pipe PAUSE/RESUME/RELOAD handoff with MarinRGBService
/// (visible in services.msc as "MarinRGB Hardware Service").
/// </summary>
public sealed class ServiceControlClient
{
    public const string ServiceName = "MarinRGBService";
    public const string ServiceDisplayName = "MarinRGB Hardware Service";
    public const string PipeName = "MarinRGB.ServiceControl";

    public BackgroundServiceStatus GetStatus()
    {
        if (!WindowsServiceHelper.TryGetStatus(ServiceName, out var status))
        {
            return new BackgroundServiceStatus(
                BackgroundServiceState.NotInstalled,
                "Not installed. Install via MarinRGB MSI installer to register in services.msc.");
        }

        return status == ServiceControllerStatus.Running
            ? new BackgroundServiceStatus(BackgroundServiceState.Running, "Running (applies RGB & fan curves at boot and when UI is closed).")
            : new BackgroundServiceStatus(BackgroundServiceState.Stopped, $"Installed ({status}). Start from Diagnostics or services.msc.");
    }

    public bool TrySendCommand(string command, out string response, int timeoutMs = 400, string? pipeName = null)
    {
        response = string.Empty;
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect(timeoutMs);

            using var cts = new CancellationTokenSource(Math.Max(timeoutMs, 1000));
            using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);

            writer.WriteLineAsync(command.Trim().ToUpperInvariant().AsMemory(), cts.Token).GetAwaiter().GetResult();
            response = reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult() ?? "OK";
            return true;
        }
        catch (Exception ex)
        {
            response = ex.Message;
            return false;
        }
    }

    public bool TryStartService(out string message) =>
        WindowsServiceHelper.TryStart(ServiceName, ServiceDisplayName, TimeSpan.FromSeconds(10), out message);

    public bool TryStopService(out string message) =>
        WindowsServiceHelper.TryStop(ServiceName, ServiceDisplayName, TimeSpan.FromSeconds(10), out message);
}
