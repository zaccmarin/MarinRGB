using System.IO;
using MarinRGB.Core.SystemIntegration;

namespace MarinRGB.App.Bootstrap;

/// <summary>
/// Handles headless CLI &amp; MSI installer custom-action flags cleanly outside App.OnStartup.
/// </summary>
public static class AppCliDispatcher
{
    public static bool TryExecuteHeadlessCommand(string[] args, out int exitCode)
    {
        exitCode = 0;

        if (HasFlag(args, "--probe"))
        {
            exitCode = HardwareProbeRunner.RunProbe(HasFlag(args, "--test-connect"));
            return true;
        }

        if (HasFlag(args, "--register-high-priority"))
        {
            var targetUser = GetOptionValue(args, "--user");
            var noAutoStart = HasFlag(args, "--no-autostart");
            var exe = ResolveAppExePath();
            var ok = new StartupManager().SetHighPriority(true, exe, alsoEnableAutoStart: !noAutoStart, out _, targetUser);
            exitCode = ok ? 0 : 1;
            return true;
        }

        if (HasFlag(args, "--unregister-high-priority"))
        {
            var exe = ResolveAppExePath();
            new StartupManager().SetHighPriority(false, exe, false, out _);
            exitCode = 0;
            return true;
        }

        if (HasFlag(args, "--install-pawnio"))
        {
            new PawnIoChecker().TryInstallSilent(out _);
            exitCode = 0;
            return true;
        }

        if (HasFlag(args, "--close-running"))
        {
            AppLifecycleSignals.SignalGracefulShutdown(TimeSpan.FromSeconds(3));
            exitCode = 0;
            return true;
        }

        if (HasFlag(args, "--purge-user-data"))
        {
            var targetUser = GetOptionValue(args, "--user");
            var userAppData = GetOptionValue(args, "--user-appdata");
            AppLifecycleSignals.PurgeUserData(targetUser, userAppDataOverride: userAppData);
            exitCode = 0;
            return true;
        }

        return false;
    }

    public static bool HasFlag(string[] args, string flag)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static string? GetOptionValue(string[] args, string optionName)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static string ResolveAppExePath() =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MarinRGB.App.exe");
}
