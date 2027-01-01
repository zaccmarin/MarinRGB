using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MarinRGB.Core.SystemIntegration;

/// <summary>
/// Coordinates clean installer-triggered shutdown of a running MarinRGB tray instance
/// (avoiding Windows "Files in Use" prompts and ghost tray icons) and optional user-data cleanup on uninstall.
/// </summary>
public static class AppLifecycleSignals
{
    public const string LocalShutdownEventName = @"Local\MarinRGB.ShutdownEvent";

    public static IDisposable StartShutdownListener(Action onShutdownRequested, string? eventNameOverride = null)
    {
        var name = string.IsNullOrWhiteSpace(eventNameOverride) ? LocalShutdownEventName : eventNameOverride;
        var waitHandle = CreateShutdownEventHandle(name);
        var fired = 0;

        RegisteredWaitHandle? registration = null;
        registration = ThreadPool.RegisterWaitForSingleObject(
            waitHandle,
            (_, timedOut) =>
            {
                if (timedOut) return;
                if (Interlocked.Exchange(ref fired, 1) != 0) return;
                try { onShutdownRequested(); }
                catch { }
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: true);

        return new ListenerRegistration(registration, waitHandle);
    }

    public static bool SignalGracefulShutdown(TimeSpan? waitForExit = null, string? eventNameOverride = null, bool waitForProcessExit = true)
    {
        var name = string.IsNullOrWhiteSpace(eventNameOverride) ? LocalShutdownEventName : eventNameOverride;
        var signaled = false;

        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                    signaled = true;
                }
            }
        }
        catch { }

        if (waitForProcessExit)
        {
            var timeout = waitForExit ?? TimeSpan.FromSeconds(3);
            var deadline = DateTime.UtcNow + timeout;
            var currentPid = Environment.ProcessId;

            while (DateTime.UtcNow < deadline)
            {
                var all = Process.GetProcessesByName("MarinRGB.App");
                var anyAlive = false;
                foreach (var p in all)
                {
                    try
                    {
                        if (p.Id != currentPid)
                        {
                            anyAlive = true;
                        }
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
                if (!anyAlive) break;
                Thread.Sleep(120);
            }
        }

        return signaled;
    }

    /// <summary>
    /// Deletes MarinRGB profile and settings directories when explicitly opted in by the user on uninstall.
    /// </summary>
    public static void PurgeUserData(string? targetUserName = null, string? sharedDirOverride = null, string? userAppDataOverride = null)
    {
        var sharedDir = sharedDirOverride ?? Profiles.ProfileStore.SharedServiceDataDirectory;
        TryDeleteDirectory(sharedDir);

        if (!string.IsNullOrWhiteSpace(userAppDataOverride))
        {
            TryDeleteDirectory(userAppDataOverride);
            return;
        }

        // Current user's %AppData%\MarinRGB (works when impersonating user)
        var currentRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(currentRoaming))
        {
            TryDeleteDirectory(Path.Combine(currentRoaming, "MarinRGB"));
        }

        // When invoked from SYSTEM deferred custom action without an explicit AppData override,
        // resolve the user's profile folder cleanly (note: SpecialFolder.UserProfile under SYSTEM points to
        // C:\Windows\System32\config\systemprofile, so we derive the Users root from the system drive instead).
        if (!string.IsNullOrWhiteSpace(targetUserName))
        {
            var bareUser = targetUserName.Contains('\\')
                ? targetUserName.Split('\\')[^1]
                : targetUserName;
            bareUser = bareUser.Trim();

            if (!string.IsNullOrWhiteSpace(bareUser) &&
                !bareUser.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
            {
                var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
                var usersDir = Path.Combine(systemDrive, "Users");
                TryDeleteDirectory(Path.Combine(usersDir, bareUser, "AppData", "Roaming", "MarinRGB"));
            }
        }
    }

    private static EventWaitHandle CreateShutdownEventHandle(string name)
    {
        try
        {
            // Grant the current interactive user (including non-elevated tokens in the same session,
            // such as an unelevated MSI CloseRunningApp action) Modify + Synchronize access so an
            // elevated High Priority MarinRGB instance can always be shut down gracefully.
            var security = new EventWaitHandleSecurity();
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not null)
            {
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    identity.User,
                    EventWaitHandleRights.FullControl,
                    AccessControlType.Allow));
            }
            security.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));
            security.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));

            return EventWaitHandleAcl.Create(
                initialState: false,
                mode: EventResetMode.ManualReset,
                name: name,
                createdNew: out _,
                eventSecurity: security);
        }
        catch
        {
            return new EventWaitHandle(false, EventResetMode.ManualReset, name);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch { }
    }

    private sealed class ListenerRegistration(RegisteredWaitHandle registration, EventWaitHandle handle) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                using var done = new ManualResetEvent(false);
                if (registration.Unregister(done))
                {
                    done.WaitOne(TimeSpan.FromMilliseconds(500));
                }
            }
            catch { }
            try { handle.Dispose(); } catch { }
        }
    }
}
