using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using MarinRGB.Abstractions.Contracts;

namespace MarinRGB.Core.SystemIntegration;

/// <summary>
/// Manages Wallpaper Engine-style "High Priority" elevated Windows Task Scheduler tasks:
/// - MarinRGB_HighPriority: on-demand elevated task (RunLevel=HighestAvailable) so standard users can launch MarinRGB
///   elevated with ZERO UAC prompts after granting permission once.
/// - MarinRGB AutoStart: elevated AtLogOn task launching MarinRGB --minimized cleanly at logon.
/// </summary>
public sealed class StartupManager
{
    public const string AutoStartTaskName = "MarinRGB AutoStart";
    public const string HighPriorityLaunchTaskName = "MarinRGB_HighPriority";

    public bool IsEnabled() => TaskExists(AutoStartTaskName);

    public bool IsHighPriorityEnabled() => TaskExists(HighPriorityLaunchTaskName);

    public static bool IsProcessElevated() => ProcessPrivilege.IsProcessElevated();

    public bool SetEnabled(bool enabled, string exePath, out string message)
    {
        try
        {
            var args = enabled
                ? $"/Create /TN \"{AutoStartTaskName}\" /TR \"\\\"{exePath}\\\" --minimized --elevated-task\" /SC ONLOGON /RL HIGHEST /F"
                : $"/Delete /TN \"{AutoStartTaskName}\" /F";

            return RunSchtasks(args, elevatedIfNeeded: !IsProcessElevated(), out message,
                enabled ? "Auto-start at Windows logon enabled (elevated, minimized)." : "Auto-start at Windows logon removed.");
        }
        catch (Exception ex)
        {
            message = $"Could not update startup task: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Registers (or removes) both the on-demand elevated launcher task (MarinRGB_HighPriority)
    /// and elevated logon startup task using a single UAC prompt when not already elevated,
    /// or directly when already elevated (e.g. during MSI setup).
    /// </summary>
    public bool SetHighPriority(bool enabled, string exePath, bool alsoEnableAutoStart, out string message, string? targetUser = null)
    {
        try
        {
            if (enabled)
            {
                var resolvedUser = ResolveTargetUser(targetUser);
                var launchXmlPath = Path.Combine(Path.GetTempPath(), $"marinrgb-hp-{Guid.NewGuid():N}.xml");
                var autoStartXmlPath = Path.Combine(Path.GetTempPath(), $"marinrgb-auto-{Guid.NewGuid():N}.xml");

                File.WriteAllText(launchXmlPath, BuildTaskXml(
                    description: "Launches MarinRGB elevated without repeating UAC prompts.",
                    userId: resolvedUser,
                    exePath: exePath,
                    arguments: "--elevated-task",
                    includeLogonTrigger: false), Encoding.Unicode);

                if (alsoEnableAutoStart)
                {
                    File.WriteAllText(autoStartXmlPath, BuildTaskXml(
                        description: "Starts MarinRGB elevated and minimized at Windows logon.",
                        userId: resolvedUser,
                        exePath: exePath,
                        arguments: "--minimized --elevated-task",
                        includeLogonTrigger: true), Encoding.Unicode);
                }

                try
                {
                    bool ok;
                    string err;
                    if (IsProcessElevated())
                    {
                        ok = RunSchtasks($"/Create /TN \"{HighPriorityLaunchTaskName}\" /XML \"{launchXmlPath}\" /F", false, out err, "OK");
                        if (ok && alsoEnableAutoStart)
                        {
                            RunSchtasks($"/Create /TN \"{AutoStartTaskName}\" /XML \"{autoStartXmlPath}\" /F", false, out _, "OK");
                        }
                    }
                    else
                    {
                        // Single-quoted paths inside PowerShell script encoded as UTF-16LE Base64 (-EncodedCommand)
                        // eliminate shell injection and quoting issues with special characters in usernames/paths.
                        static string PsLiteral(string s) => "'" + s.Replace("'", "''") + "'";
                        var psCmd = alsoEnableAutoStart
                            ? $"& schtasks /Create /TN {PsLiteral(HighPriorityLaunchTaskName)} /XML {PsLiteral(launchXmlPath)} /F; " +
                              $"& schtasks /Create /TN {PsLiteral(AutoStartTaskName)} /XML {PsLiteral(autoStartXmlPath)} /F"
                            : $"& schtasks /Create /TN {PsLiteral(HighPriorityLaunchTaskName)} /XML {PsLiteral(launchXmlPath)} /F";

                        ok = RunElevatedPowerShell(psCmd, out err);
                    }

                    if (ok && IsHighPriorityEnabled())
                    {
                        message = "High Priority enabled. MarinRGB will now launch with full hardware & fan control without asking for UAC.";
                        return true;
                    }
                    message = string.IsNullOrWhiteSpace(err) ? "High Priority setup was cancelled or failed." : err;
                    return false;
                }
                finally
                {
                    try { File.Delete(launchXmlPath); } catch { }
                    try { if (File.Exists(autoStartXmlPath)) File.Delete(autoStartXmlPath); } catch { }
                }
            }
            else
            {
                if (IsProcessElevated())
                {
                    RunSchtasks($"/Delete /TN \"{HighPriorityLaunchTaskName}\" /F", false, out _, "OK");
                    RunSchtasks($"/Delete /TN \"{AutoStartTaskName}\" /F", false, out _, "OK");
                    message = "Removed High Priority tasks.";
                    return true;
                }

                var psCmd = $"& schtasks /Delete /TN '{HighPriorityLaunchTaskName}' /F 2>$null; " +
                            $"& schtasks /Delete /TN '{AutoStartTaskName}' /F 2>$null; exit 0";
                var ok = RunElevatedPowerShell(psCmd, out var err);
                message = ok ? "Removed High Priority tasks." : err;
                return ok;
            }
        }
        catch (Exception ex)
        {
            message = $"Could not configure High Priority: {ex.Message}";
            return false;
        }
    }

    private static string ResolveTargetUser(string? targetUser)
    {
        if (!string.IsNullOrWhiteSpace(targetUser))
        {
            var cleaned = targetUser.Trim().TrimStart('\\');
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                return cleaned;
            }
        }

        try
        {
            using var id = WindowsIdentity.GetCurrent();
            if (!string.IsNullOrWhiteSpace(id.Name) &&
                !id.Name.Equals(@"NT AUTHORITY\SYSTEM", StringComparison.OrdinalIgnoreCase))
            {
                return id.Name;
            }
        }
        catch { }

        return string.Empty;
    }

    private static string BuildTaskXml(string description, string userId, string exePath, string arguments, bool includeLogonTrigger)
    {
        var escapedExe = SecurityElement.Escape(exePath);
        var escapedArgs = SecurityElement.Escape(arguments);
        var escapedDesc = SecurityElement.Escape(description);

        string principalXml;
        string triggerXml;
        if (!string.IsNullOrWhiteSpace(userId))
        {
            var escapedUser = SecurityElement.Escape(userId);
            principalXml = $"""
                <Principal id="Author">
                  <UserId>{escapedUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
                """;
            triggerXml = includeLogonTrigger
                ? $"""
                    <Triggers>
                      <LogonTrigger>
                        <Enabled>true</Enabled>
                        <UserId>{escapedUser}</UserId>
                      </LogonTrigger>
                    </Triggers>
                    """
                : "<Triggers />";
        }
        else
        {
            principalXml = """
                <Principal id="Author">
                  <GroupId>S-1-5-32-545</GroupId>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
                """;
            triggerXml = includeLogonTrigger
                ? """
                    <Triggers>
                      <LogonTrigger>
                        <Enabled>true</Enabled>
                      </LogonTrigger>
                    </Triggers>
                    """
                : "<Triggers />";
        }

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>MarinRGB</Author>
                <Description>{escapedDesc}</Description>
              </RegistrationInfo>
              {triggerXml}
              <Principals>
                {principalXml}
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escapedExe}</Command>
                  <Arguments>{escapedArgs}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>
    /// Triggers the pre-registered elevated Task Scheduler task from a standard-user process with zero UAC prompt.
    /// When <paramref name="expectedExePath"/> is supplied, skips the trampoline if the task points to a different binary path.
    /// </summary>
    public bool TryLaunchViaHighPriorityTask(string? expectedExePath = null)
    {
        if (!IsHighPriorityEnabled()) return false;
        if (!string.IsNullOrWhiteSpace(expectedExePath) && !TaskTargetsExecutable(HighPriorityLaunchTaskName, expectedExePath))
        {
            return false;
        }

        var (exited, exitCode, _, _) = RunCapturedProcess("schtasks", $"/Run /TN \"{HighPriorityLaunchTaskName}\"", timeoutMs: 3000);
        return exited && exitCode == 0;
    }

    private static bool TaskTargetsExecutable(string taskName, string expectedExePath)
    {
        var (exited, exitCode, xml, _) = RunCapturedProcess("schtasks", $"/Query /TN \"{taskName}\" /XML", timeoutMs: 2500);
        if (!exited || exitCode != 0 || string.IsNullOrWhiteSpace(xml)) return false;

        try
        {
            const string openTag = "<Command>";
            const string closeTag = "</Command>";
            var start = xml.IndexOf(openTag, StringComparison.OrdinalIgnoreCase);
            var end = xml.IndexOf(closeTag, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start) return false;

            var cmd = xml.Substring(start + openTag.Length, end - (start + openTag.Length)).Trim().Trim('"');
            return string.Equals(Path.GetFullPath(cmd), Path.GetFullPath(expectedExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TaskExists(string taskName)
    {
        var (exited, exitCode, _, _) = RunCapturedProcess("schtasks", $"/Query /TN \"{taskName}\"", timeoutMs: 2500);
        return exited && exitCode == 0;
    }

    private static bool RunSchtasks(string args, bool elevatedIfNeeded, out string message, string okMsg)
    {
        if (!elevatedIfNeeded)
        {
            var (exited, exitCode, _, stderr) = RunCapturedProcess("schtasks", args, timeoutMs: 5000);
            if (!exited)
            {
                message = "schtasks timed out.";
                return false;
            }
            if (exitCode == 0)
            {
                message = okMsg;
                return true;
            }
            message = $"schtasks failed (exit {exitCode}): {stderr.Trim()}";
            return false;
        }

        var psi = new ProcessStartInfo("schtasks", args)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        using var p = Process.Start(psi);
        if (p is null)
        {
            message = "Could not start schtasks.";
            return false;
        }
        if (!p.WaitForExit(10_000))
        {
            message = "Elevated schtasks timed out.";
            return false;
        }
        if (p.ExitCode == 0)
        {
            message = okMsg;
            return true;
        }
        message = $"schtasks failed (exit {p.ExitCode}).";
        return false;
    }

    /// <summary>
    /// Runs a child process while concurrently draining both stdout and stderr to prevent pipe buffer deadlocks,
    /// and safely handles timeout without reading ExitCode on a still-running process.
    /// </summary>
    private static (bool Exited, int ExitCode, string StdOut, string StdErr) RunCapturedProcess(
        string fileName,
        string arguments,
        int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var p = Process.Start(psi);
            if (p is null)
            {
                return (false, -1, string.Empty, "Could not start process.");
            }

            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();

            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (false, -1, string.Empty, "Process timed out.");
            }

            // Wait briefly for async stream drains to finish after process exit.
            Task.WaitAll([stdoutTask, stderrTask], TimeSpan.FromMilliseconds(500));
            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            var stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            return (true, p.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (false, -1, string.Empty, ex.Message);
        }
    }

    private static bool RunElevatedPowerShell(string script, out string error)
    {
        error = string.Empty;
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p is null)
            {
                error = "Could not start elevated helper.";
                return false;
            }
            if (!p.WaitForExit(15_000))
            {
                error = "Elevated helper timed out.";
                return false;
            }
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
