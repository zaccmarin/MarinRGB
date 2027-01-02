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
    public const string LocalActivateEventName = @"Local\MarinRGB.ActivateEvent";

    public static IDisposable StartShutdownListener(Action onShutdownRequested, string? eventNameOverride = null)
    {
        var name = string.IsNullOrWhiteSpace(eventNameOverride) ? LocalShutdownEventName : eventNameOverride;
        var waitHandle = CreateSessionEventHandle(name, EventResetMode.ManualReset);
        // Clear any stale signaled state if a previous instance or installer left the handle open briefly.
        try { waitHandle.Reset(); } catch { }

        var fired = 0;
        var registration = ThreadPool.RegisterWaitForSingleObject(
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

    public static IDisposable StartActivateListener(Action onActivateRequested, string? eventNameOverride = null)
    {
        var name = string.IsNullOrWhiteSpace(eventNameOverride) ? LocalActivateEventName : eventNameOverride;
        var waitHandle = CreateSessionEventHandle(name, EventResetMode.AutoReset);
        try { waitHandle.Reset(); } catch { }

        var registration = ThreadPool.RegisterWaitForSingleObject(
            waitHandle,
            (_, timedOut) =>
            {
                if (timedOut) return;
                try { onActivateRequested(); }
                catch { }
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);

        return new ListenerRegistration(registration, waitHandle);
    }

    public static bool SignalActivateExistingInstance(string? eventNameOverride = null)
    {
        var name = string.IsNullOrWhiteSpace(eventNameOverride) ? LocalActivateEventName : eventNameOverride;
        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                    return true;
                }
            }
        }
        catch { }

        return false;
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

        if (waitForProcessExit && signaled)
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

            if (IsSafeUserProfileSegment(bareUser))
            {
                var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
                var usersDir = Path.GetFullPath(Path.Combine(systemDrive, "Users"))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                var candidate = Path.GetFullPath(Path.Combine(usersDir, bareUser, "AppData", "Roaming", "MarinRGB"));
                if (candidate.StartsWith(usersDir, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteDirectory(candidate);
                }
            }
        }
    }

    internal static bool IsSafeUserProfileSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment) ||
            segment.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) ||
            segment is "." or ".." ||
            segment.Contains("..", StringComparison.Ordinal) ||
            segment.Contains('/') ||
            segment.Contains('\\') ||
            segment.Contains(':'))
        {
            return false;
        }

        var invalid = Path.GetInvalidFileNameChars();
        foreach (var ch in segment)
        {
            if (char.IsControl(ch) || Array.IndexOf(invalid, ch) >= 0)
            {
                return false;
            }
        }
        return true;
    }

    private static EventWaitHandle CreateSessionEventHandle(string name, EventResetMode mode)
    {
        try
        {
            // Grant the current interactive user (including non-elevated tokens in the same session,
            // such as an unelevated MSI CloseRunningApp action or second launch) Modify + Synchronize access so an
            // elevated High Priority MarinRGB instance can always be signaled gracefully.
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
                mode: mode,
                name: name,
                createdNew: out _,
                eventSecurity: security);
        }
        catch
        {
            return new EventWaitHandle(false, mode, name);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var attr = File.GetAttributes(path);
                if ((attr & FileAttributes.ReparsePoint) != 0)
                {
                    return;
                }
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
