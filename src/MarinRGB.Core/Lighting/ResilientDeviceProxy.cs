using System.Threading.Channels;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Lighting;

public sealed record DeviceHealthSnapshot(
    string DeviceId,
    bool IsConnected,
    bool IsMuted,
    bool IsFaulted,
    DeviceFailureKind FailureKind,
    string? FaultReason,
    int ConsecutiveFailures,
    DateTimeOffset? NextRetryAtUtc,
    RgbColor LastPreviewColor,
    DateTimeOffset? LastWriteUtc);

/// <summary>
/// Fault-isolated per-device worker wrapping an IRgbDevice:
/// - Bounded single-slot DropOldest channel carrying strictly immutable RenderFrame payloads.
/// - Per-device MinWriteIntervalMs pacing &amp; OS/process bus lock enforcement.
/// - Coalesced per-device keep-alive heartbeat that never wakes the global LightingPipeline.
/// - Circuit breaker with exponential backoff (1s -> 2s -> 5s -> 15s -> 30s) to prevent reconnect storms.
/// </summary>
public sealed class ResilientDeviceProxy : IDisposable
{
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30)
    ];

    private readonly IRgbDevice _device;
    private readonly IBusLockProvider _busLocks;
    private readonly IClock _clock;
    private readonly IEngineEventBus _eventBus;
    private readonly Channel<RenderFrame> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly Task? _workerTask;
    private readonly object _stateGate = new();
    private readonly object _ioGate = new();

    private RenderFrame? _lastFrame;
    private DateTimeOffset _lastWriteUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? _nextRetryAtUtc;
    private int _consecutiveFailures;
    private bool _muted;
    private bool _faulted;
    private DeviceFailureKind _failureKind = DeviceFailureKind.None;
    private string? _faultReason;
    private volatile bool _disposed;

    public IRgbDevice Device => _device;
    public string DeviceId => _device.DeviceId;
    public string ModuleId => _device.ModuleId;
    public bool IsMuted { get { lock (_stateGate) return _muted; } }
    public bool IsFaulted { get { lock (_stateGate) return _faulted; } }
    public bool IsConnected => _device.IsConnected;

    public ResilientDeviceProxy(
        IRgbDevice device,
        IBusLockProvider busLocks,
        IClock clock,
        IEngineEventBus eventBus,
        bool autoStartWorker = true)
    {
        _device = device;
        _busLocks = busLocks;
        _clock = clock;
        _eventBus = eventBus;

        _channel = Channel.CreateBounded<RenderFrame>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        if (autoStartWorker)
        {
            _workerTask = Task.Run(() => WorkerLoopAsync(_cts.Token));
        }
    }

    public void EnqueueFrame(RenderFrame frame)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _lastFrame = frame;
            if (_muted) return;
        }
        _channel.Writer.TryWrite(frame);
        SignalWake();
    }

    public void SetMuted(bool muted)
    {
        lock (_stateGate)
        {
            _muted = muted;
            if (muted)
            {
                _faulted = false;
                _faultReason = null;
                _failureKind = DeviceFailureKind.None;
                _nextRetryAtUtc = null;
            }
        }

        if (muted)
        {
            SafeDisconnect("Muted by user/feature flag");
        }
        else
        {
            ResetBackoffAndWake();
        }
    }

    public void RetryNow() => ResetBackoffAndWake();

    public bool TrySaveHardwareFallback(RgbColor color, double brightness, out string statusMessage)
    {
        if (IsMuted)
        {
            statusMessage = "Device is disabled.";
            return false;
        }

        if (!_device.Capabilities.SupportsHardwareSave)
        {
            statusMessage = string.IsNullOrWhiteSpace(_device.Capabilities.HardwareSaveNote)
                ? "Not supported by hardware."
                : _device.Capabilities.HardwareSaveNote;
            return false;
        }

        lock (_ioGate)
        {
            if (IsMuted || _disposed)
            {
                statusMessage = "Device is disabled.";
                return false;
            }

            try
            {
                using var _ = AcquireLock();
                EnsureConnected();
                var ok = _device.TrySaveHardwareFallback(color, brightness, out statusMessage);
                if (ok)
                {
                    RecordSuccess(updateLastWrite: false);
                }
                return ok;
            }
            catch (Exception ex)
            {
                RecordFailure(ex, disconnectDevice: !IsLockTimeout(ex));
                statusMessage = ex.Message;
                return false;
            }
        }
    }

    public void UpdateModuleSetting(string key, string value)
    {
        if (_disposed) return;
        lock (_ioGate)
        {
            if (_disposed) return;
            try
            {
                using var _ = AcquireLock();
                _device.UpdateModuleSetting(key, value);
            }
            catch (Exception ex)
            {
                RecordFailure(ex, disconnectDevice: !IsLockTimeout(ex));
            }
        }
    }

    public bool ExecuteAction(string actionKey, out string statusMessage)
    {
        if (IsMuted || _disposed)
        {
            statusMessage = "Device is disabled.";
            return false;
        }

        lock (_ioGate)
        {
            if (IsMuted || _disposed)
            {
                statusMessage = "Device is disabled.";
                return false;
            }

            try
            {
                using var _ = AcquireLock();
                EnsureConnected();
                return _device.ExecuteAction(actionKey, out statusMessage);
            }
            catch (Exception ex)
            {
                RecordFailure(ex, disconnectDevice: !IsLockTimeout(ex));
                statusMessage = ex.Message;
                return false;
            }
        }
    }

    public DeviceHealthSnapshot GetHealth()
    {
        lock (_stateGate)
        {
            var preview = _lastFrame is { IsEmpty: false } f ? f.Colors[0] : RgbColor.Black;
            return new DeviceHealthSnapshot(
                _device.DeviceId,
                _device.IsConnected,
                _muted,
                _faulted,
                _failureKind,
                _faultReason,
                _consecutiveFailures,
                _nextRetryAtUtc,
                preview,
                _lastWriteUtc == DateTimeOffset.MinValue ? null : _lastWriteUtc);
        }
    }

    /// <summary>
    /// Deterministic single-step helper useful for both production loop and unit tests with FakeClock.
    /// </summary>
    public bool TryProcessPendingOrHeartbeat()
    {
        if (_disposed) return false;

        DateTimeOffset lastWriteUtc;
        RenderFrame? cachedFrame;
        var retryDue = false;
        var now = _clock.UtcNow;

        lock (_stateGate)
        {
            if (_muted) return false;

            if (_nextRetryAtUtc is { } retryAt)
            {
                if (now < retryAt)
                {
                    return false;
                }
                retryDue = true;
            }

            lastWriteUtc = _lastWriteUtc;
            cachedFrame = _lastFrame;
        }

        RenderFrame? frameToSend = null;

        // Peek before popping so write-budget deferral never re-enqueues a stale frame over a newer producer frame.
        if (_channel.Reader.TryPeek(out _))
        {
            var minInterval = TimeSpan.FromMilliseconds(Math.Max(0, _device.SafetyLimits.MinWriteIntervalMs));
            if (lastWriteUtc != DateTimeOffset.MinValue && (now - lastWriteUtc) < minInterval)
            {
                return false;
            }

            if (_channel.Reader.TryRead(out var latest))
            {
                frameToSend = latest;
            }
        }
        else if (retryDue)
        {
            // Backoff expired: replay last cached frame to attempt recovery on non-keepalive devices too.
            if (cachedFrame is { IsEmpty: false } cached)
            {
                frameToSend = cached;
            }
            else
            {
                lock (_stateGate)
                {
                    if (_nextRetryAtUtc is { } currentRetry && now >= currentRetry)
                    {
                        _nextRetryAtUtc = null;
                    }
                }
            }
        }
        else if (_device.Capabilities.KeepAliveIntervalMs is > 0 && cachedFrame is { IsEmpty: false } cached)
        {
            var elapsed = now - lastWriteUtc;
            if (elapsed >= TimeSpan.FromMilliseconds(_device.Capabilities.KeepAliveIntervalMs.Value))
            {
                frameToSend = cached;
            }
        }

        if (frameToSend is not { } frame)
        {
            return false;
        }

        lock (_ioGate)
        {
            if (_disposed || IsMuted) return false;

            try
            {
                using var _ = AcquireLock();
                EnsureConnected();
                _device.ApplyFrame(frame);
                RecordSuccess(updateLastWrite: true);
                return true;
            }
            catch (Exception ex)
            {
                RecordFailure(ex, disconnectDevice: !IsLockTimeout(ex));
                return false;
            }
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TryProcessPendingOrHeartbeat();

                var wait = ComputeNextWait();
                if (wait is { } timeout)
                {
                    if (timeout > TimeSpan.Zero)
                    {
                        await _wakeSignal.WaitAsync(timeout, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    // Truly idle: park completely until new frame or retry signal arrives (0% CPU).
                    await _wakeSignal.WaitAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Never let the device worker loop terminate unexpectedly, and avoid tight spin.
                try
                {
                    await _clock.Delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private TimeSpan? ComputeNextWait()
    {
        lock (_stateGate)
        {
            if (_muted) return null;

            if (_nextRetryAtUtc is { } retryAt)
            {
                var remaining = retryAt - _clock.UtcNow;
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(50);
            }

            if (_channel.Reader.Count > 0)
            {
                var minInterval = TimeSpan.FromMilliseconds(Math.Max(4, _device.SafetyLimits.MinWriteIntervalMs));
                var elapsed = _clock.UtcNow - _lastWriteUtc;
                var remain = minInterval - elapsed;
                return remain > TimeSpan.Zero ? remain : TimeSpan.FromMilliseconds(4);
            }

            if (_device.Capabilities.KeepAliveIntervalMs is > 0 && _lastFrame is { IsEmpty: false })
            {
                var interval = TimeSpan.FromMilliseconds(_device.Capabilities.KeepAliveIntervalMs.Value);
                var elapsed = _clock.UtcNow - _lastWriteUtc;
                var remain = interval - elapsed;
                return remain > TimeSpan.Zero ? remain : TimeSpan.FromMilliseconds(10);
            }

            return null;
        }
    }

    private IDisposable AcquireLock()
    {
        var lockKey = _device.SafetyLimits.BusLockScope == BusLockScope.GlobalNamedMutex
            ? (_device.SafetyLimits.GlobalMutexName ?? _device.BusPath)
            : _device.BusPath;
        return _busLocks.Acquire(_device.SafetyLimits.BusLockScope, lockKey, TimeSpan.FromMilliseconds(250));
    }

    private void EnsureConnected()
    {
        if (!_device.IsConnected)
        {
            _device.Connect();
            _eventBus.Publish(new DeviceConnectedEvent(_device.DeviceId, _device.DisplayName, _device.BusPath, _clock.UtcNow));
        }
    }

    private void RecordSuccess(bool updateLastWrite)
    {
        var recovered = false;
        var now = _clock.UtcNow;
        lock (_stateGate)
        {
            if (updateLastWrite)
            {
                _lastWriteUtc = now;
            }
            recovered = _faulted || _consecutiveFailures > 0;
            _consecutiveFailures = 0;
            _faulted = false;
            _failureKind = DeviceFailureKind.None;
            _faultReason = null;
            _nextRetryAtUtc = null;
        }

        if (recovered)
        {
            _eventBus.Publish(new DiagnosticLogEvent(DiagnosticSeverity.Info, _device.DeviceId, "Device online and healthy.", now));
        }
    }

    private static bool IsLockTimeout(Exception ex) =>
        ex is HidIoException hid &&
        hid.FailureKind == DeviceFailureKind.IoTimeout &&
        hid.Message.Contains("acquiring", StringComparison.OrdinalIgnoreCase);

    private void RecordFailure(Exception ex, bool disconnectDevice = true)
    {
        var kind = ex is HidIoException hidEx ? hidEx.FailureKind : DeviceFailureKind.Unknown;
        int failures;
        TimeSpan cooldown;
        DateTimeOffset nextRetry;
        var tripped = false;

        lock (_stateGate)
        {
            _consecutiveFailures++;
            failures = _consecutiveFailures;
            var idx = Math.Min(failures - 1, BackoffSchedule.Length - 1);
            cooldown = BackoffSchedule[idx];
            nextRetry = _clock.UtcNow + cooldown;
            _nextRetryAtUtc = nextRetry;
            _failureKind = kind;
            _faultReason = ex.Message;

            if (failures >= Math.Max(1, _device.SafetyLimits.MaxConsecutiveErrorsBeforeTrip) || kind == DeviceFailureKind.Disconnected || kind == DeviceFailureKind.AccessDenied)
            {
                _faulted = true;
                tripped = true;
            }
        }

        if (disconnectDevice)
        {
            SafeDisconnect(ex.Message);
        }

        _eventBus.Publish(new DeviceFaultedEvent(
            _device.DeviceId,
            _device.BusPath,
            kind,
            ex.Message,
            failures,
            nextRetry,
            cooldown,
            _clock.UtcNow));

        if (tripped)
        {
            _eventBus.Publish(new SafetyTripEvent(
                _device.DeviceId,
                $"Fault isolated ({kind}): {ex.Message}",
                $"Paused writes; next retry in {cooldown.TotalSeconds:0}s",
                _clock.UtcNow));
        }
    }

    private void SafeDisconnect(string reason)
    {
        lock (_ioGate)
        {
            try
            {
                if (_device.IsConnected)
                {
                    _device.Disconnect();
                    _eventBus.Publish(new DeviceDisconnectedEvent(_device.DeviceId, _device.DisplayName, reason, _clock.UtcNow));
                }
            }
            catch { }
        }
    }

    private void ResetBackoffAndWake()
    {
        RenderFrame? cached;
        lock (_stateGate)
        {
            _consecutiveFailures = 0;
            _nextRetryAtUtc = null;
            cached = _lastFrame;
        }
        if (cached is { IsEmpty: false } f)
        {
            _channel.Writer.TryWrite(f);
        }
        SignalWake();
    }

    private void SignalWake()
    {
        if (_disposed) return;
        try { _wakeSignal.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _channel.Writer.TryComplete();
        if (_workerTask is not null)
        {
            try { _workerTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
        }
        SafeDisconnect("Application shutdown");
        try { _device.Dispose(); } catch { }
        _cts.Dispose();
        _wakeSignal.Dispose();
    }
}
