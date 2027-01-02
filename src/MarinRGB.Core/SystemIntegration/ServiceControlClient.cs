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
        var result = Task.Run(() => TrySendCommandAsync(command, timeoutMs, pipeName, CancellationToken.None))
            .GetAwaiter().GetResult();
        response = result.Response;
        return result.Success;
    }

    public async Task<(bool Success, string Response)> TrySendCommandAsync(
        string command,
        int timeoutMs = 400,
        string? pipeName = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var client = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(Math.Max(50, timeoutMs));
            await client.ConnectAsync(connectCts.Token).ConfigureAwait(false);

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ioCts.CancelAfter(Math.Max(timeoutMs, 1000));
            using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);

            await writer.WriteLineAsync(command.Trim().ToUpperInvariant().AsMemory(), ioCts.Token).ConfigureAwait(false);
            var response = await reader.ReadLineAsync(ioCts.Token).ConfigureAwait(false) ?? "OK";
            return (true, response);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public bool TryStartService(out string message) =>
        WindowsServiceHelper.TryStart(ServiceName, ServiceDisplayName, TimeSpan.FromSeconds(10), out message);

    public bool TryStopService(out string message) =>
        WindowsServiceHelper.TryStop(ServiceName, ServiceDisplayName, TimeSpan.FromSeconds(10), out message);
}
