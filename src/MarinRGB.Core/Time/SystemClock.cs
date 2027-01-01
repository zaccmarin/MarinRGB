using System.Diagnostics;
using MarinRGB.Abstractions.Contracts;

namespace MarinRGB.Core.Time;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public long MonotonicTicks => Stopwatch.GetTimestamp();
    public Task Delay(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);
}
