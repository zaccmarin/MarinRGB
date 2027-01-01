using System.Collections.Concurrent;
using System.Collections.Immutable;
using MarinRGB.Abstractions.Events;

namespace MarinRGB.Core.Events;

/// <summary>
/// Lock-free, zero-allocation-on-publish typed event bus using copy-on-write ImmutableArray snapshots.
/// </summary>
public sealed class EngineEventBus : IEngineEventBus
{
    private readonly ConcurrentDictionary<Type, ImmutableArray<Delegate>> _handlers = new();

    public void Publish<TEvent>(TEvent evt) where TEvent : IEngineEvent
    {
        if (!_handlers.TryGetValue(typeof(TEvent), out var snapshot) || snapshot.IsDefaultOrEmpty)
        {
            return;
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            try
            {
                ((Action<TEvent>)snapshot[i])(evt);
            }
            catch
            {
                // Fault isolation: one misbehaving subscriber must never crash the bus or other listeners.
            }
        }
    }

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IEngineEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        var eventType = typeof(TEvent);

        _handlers.AddOrUpdate(
            eventType,
            static (_, h) => ImmutableArray.Create<Delegate>(h),
            static (_, existing, h) => existing.IsDefault ? ImmutableArray.Create<Delegate>(h) : existing.Add(h),
            handler);

        return new Subscription(() =>
        {
            _handlers.AddOrUpdate(
                eventType,
                static (_, _) => ImmutableArray<Delegate>.Empty,
                static (_, existing, h) => existing.IsDefaultOrEmpty ? existing : existing.Remove(h),
                handler);
        });
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
