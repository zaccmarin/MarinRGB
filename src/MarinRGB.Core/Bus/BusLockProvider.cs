using System.Security.AccessControl;
using System.Security.Principal;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Bus;

public sealed class BusLockProvider : IBusLockProvider, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SemaphoreSlim> _localLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mutex> _globalMutexes = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _disposed;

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
        SemaphoreSlim sem;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_localLocks.TryGetValue(key, out sem!))
            {
                sem = new SemaphoreSlim(1, 1);
                _localLocks[key] = sem;
            }
        }

        bool acquired;
        try
        {
            acquired = sem.Wait(timeout);
        }
        catch (ObjectDisposedException)
        {
            throw new HidIoException(DeviceFailureKind.Disconnected, $"Bus lock provider was disposed while acquiring '{key}'.");
        }

        if (!acquired)
        {
            throw new HidIoException(DeviceFailureKind.IoTimeout, $"Timed out acquiring local bus lock '{key}'.");
        }

        return new SemaphoreLease(sem);
    }

    private IDisposable AcquireGlobal(string key, TimeSpan timeout)
    {
        Mutex mutex;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_globalMutexes.TryGetValue(key, out mutex!))
            {
                mutex = CreateNamedMutex(key);
                _globalMutexes[key] = mutex;
            }
        }

        bool acquired;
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

        var security = CreateCrossProcessMutexSecurity();
        try
        {
            return MutexAcl.Create(initiallyOwned: false, name: mutexName, createdNew: out _, mutexSecurity: security);
        }
        catch (UnauthorizedAccessException)
        {
            // Try opening an existing global mutex with synchronize/modify rights before falling back to Local\.
            if (Mutex.TryOpenExisting(mutexName, out var existing))
            {
                return existing;
            }

            var bareKey = StripNamespacePrefix(key);
            var localName = $@"Local\MarinRGB.{bareKey.Replace('\\', '_')}";
            return MutexAcl.Create(initiallyOwned: false, name: localName, createdNew: out _, mutexSecurity: security);
        }
    }

    private static MutexSecurity CreateCrossProcessMutexSecurity()
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            MutexRights.Synchronize | MutexRights.Modify,
            AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            MutexRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            MutexRights.FullControl,
            AccessControlType.Allow));
        return security;
    }

    private static string StripNamespacePrefix(string key)
    {
        if (key.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase)) return key[7..];
        if (key.StartsWith(@"Local\", StringComparison.OrdinalIgnoreCase)) return key[6..];
        return key;
    }

    public void Dispose()
    {
        List<SemaphoreSlim> locals;
        List<Mutex> globals;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            locals = _localLocks.Values.ToList();
            globals = _globalMutexes.Values.ToList();
            _localLocks.Clear();
            _globalMutexes.Clear();
        }

        foreach (var sem in locals)
        {
            try { sem.Dispose(); } catch { }
        }

        foreach (var mutex in globals)
        {
            try { mutex.Dispose(); } catch { }
        }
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
