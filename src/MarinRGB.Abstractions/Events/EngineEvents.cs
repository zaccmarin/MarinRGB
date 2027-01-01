using MarinRGB.Abstractions.Models;

namespace MarinRGB.Abstractions.Events;

public interface IEngineEvent { }

public sealed record DeviceConnectedEvent(
    string DeviceId,
    string DisplayName,
    string BusPath,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public sealed record DeviceDisconnectedEvent(
    string DeviceId,
    string DisplayName,
    string Reason,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public sealed record DeviceFaultedEvent(
    string DeviceId,
    string BusPath,
    DeviceFailureKind FailureKind,
    string Reason,
    int ConsecutiveFailures,
    DateTimeOffset? NextRetryAtUtc,
    TimeSpan Cooldown,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public sealed record ProfileChangedEvent(
    string ProfileName,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public sealed record TelemetryUpdatedEvent(
    TelemetrySnapshot Snapshot) : IEngineEvent;

public sealed record SafetyTripEvent(
    string SourceId,
    string Reason,
    string ActionTaken,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public sealed record ModuleStateChangedEvent(
    string ModuleId,
    bool Enabled,
    bool RestartRequiredPending,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public sealed record DiagnosticLogEvent(
    DiagnosticSeverity Severity,
    string Source,
    string Message,
    DateTimeOffset TimestampUtc) : IEngineEvent;

public interface IEngineEventBus
{
    void Publish<TEvent>(TEvent evt) where TEvent : IEngineEvent;
    IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IEngineEvent;
}
