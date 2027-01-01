using System.Collections.Concurrent;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Bus;

public sealed class BusLockProvider : IBusLockProvider, IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _localLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Mutex> _globalMutexes = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public IDisposable Acquire(BusLockScope scope, string lockKey, TimeSpan timeout)
    {
        return scope switch
        {
            BusLockScope.None => NoopLease.Instance,
            BusLockScope.ProcessLocal => AcquireLocal(lockKey, timeout),
            BusLockScope.GlobalNamedMutex => AcquireGlobal(lockKey, timeout),
            _ => NoopLease.Instance
        };
    }

    private IDisposable AcquireLocal(string key, TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sem = _localLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        if (!sem.Wait(timeout))
        {
            throw new HidIoException(DeviceFailureKind.IoTimeout, $"Timed out acquiring local bus lock '{key}'.");
        }
        return new SemaphoreLease(sem);
    }

    private IDisposable AcquireGlobal(string key, TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var mutex = _globalMutexes.GetOrAdd(key, CreateNamedMutex);

        var acquired = false;
        try
        {
            acquired = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // Previous process exited while holding the bus mutex; ownership is now ours.
            acquired = true;
        }
        catch (ObjectDisposedException)
        {
            throw new HidIoException(DeviceFailureKind.Disconnected, $"Bus lock provider was disposed while acquiring '{key}'.");
        }

        if (!acquired)
        {
            throw new HidIoException(DeviceFailureKind.IoTimeout, $"Timed out acquiring global OS bus mutex '{key}'.");
        }

        return new MutexLease(mutex);
    }

    private static Mutex CreateNamedMutex(string key)
    {
        var mutexName = key.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith(@"Local\", StringComparison.OrdinalIgnoreCase)
            ? key
            : $@"Global\MarinRGB.{key.Replace('\\', '_')}";

        try
        {
            return new Mutex(false, mutexName);
        }
        catch (UnauthorizedAccessException)
        {
            // Fallback to Local namespace if not running elevated, stripping any leading Global\ prefix.
            var bareKey = key.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase)
                ? key[7..]
                : key;
            return new Mutex(false, $@"Local\MarinRGB.{bareKey.Replace('\\', '_')}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var sem in _localLocks.Values)
        {
            try { sem.Dispose(); } catch { }
        }
        _localLocks.Clear();

        foreach (var mutex in _globalMutexes.Values)
        {
            try { mutex.Dispose(); } catch { }
        }
        _globalMutexes.Clear();
    }

    private sealed class NoopLease : IDisposable
    {
        public static readonly NoopLease Instance = new();
        public void Dispose() { }
    }

    private sealed class SemaphoreLease(SemaphoreSlim sem) : IDisposable
    {
        private SemaphoreSlim? _sem = sem;
        public void Dispose()
        {
            var s = Interlocked.Exchange(ref _sem, null);
            if (s is null) return;
            try { s.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private sealed class MutexLease(Mutex mutex) : IDisposable
    {
        private Mutex? _mutex = mutex;
        public void Dispose()
        {
            var m = Interlocked.Exchange(ref _mutex, null);
            if (m is null) return;
            try { m.ReleaseMutex(); }
            catch (ApplicationException) { }
            catch (ObjectDisposedException) { }
        }
    }
}
