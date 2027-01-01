using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using MarinRGB.Abstractions.Contracts;

namespace MarinRGB.Core.SystemIntegration;

public enum PawnIoState
{
    Missing,
    InstalledStopped,
    Running
}

public sealed record PawnIoStatus(PawnIoState State, string Summary);

public sealed class PawnIoChecker
{
    public const string OfficialDownloadUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MarinRGB-Installer/1.0");
        return client;
    }

    public PawnIoStatus Check()
    {
        if (WindowsServiceHelper.TryGetStatus("PawnIO", out var status))
        {
            return status == ServiceControllerStatus.Running
                ? new PawnIoStatus(PawnIoState.Running, "PawnIO kernel driver is running (HVCI compatible).")
                : new PawnIoStatus(PawnIoState.InstalledStopped, $"PawnIO is installed ({status}). Start service or reboot.");
        }

        var sysPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "PawnIO.sys");
        if (File.Exists(sysPath))
        {
            return new PawnIoStatus(PawnIoState.InstalledStopped, "PawnIO.sys found but service is not active.");
        }

        return new PawnIoStatus(PawnIoState.Missing, "PawnIO driver is not installed. Required for CPU temps & motherboard PWM fan control under Windows 11 HVCI.");
    }

    public bool TryLaunchWingetInstall(out string message)
    {
        try
        {
            var psi = new ProcessStartInfo("winget", "install --id namazso.PawnIO -e --accept-source-agreements --accept-package-agreements")
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            message = "Launched PawnIO installer via winget. Re-check status after it finishes.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Could not launch winget installer: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Silently installs or starts PawnIO (used by the MSI installer custom action).
    /// Verifies Authenticode signature before executing. Skips immediately if PawnIO is already running. Never throws.
    /// </summary>
    public bool TryInstallSilent(out string message)
    {
        var status = Check();
        if (status.State == PawnIoState.Running)
        {
            message = "PawnIO is already installed and running.";
            return true;
        }

        if (status.State == PawnIoState.InstalledStopped)
        {
            if (WindowsServiceHelper.TryStart("PawnIO", "PawnIO", TimeSpan.FromSeconds(10), out _))
            {
                message = "Started existing PawnIO service.";
                return true;
            }
        }

        var tempInstaller = Path.Combine(Path.GetTempPath(), $"PawnIO_setup_{Guid.NewGuid():N}.exe");
        try
        {
            using var resp = SharedHttpClient.GetAsync(OfficialDownloadUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            resp.EnsureSuccessStatusCode();
            var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            if (bytes.Length < 50_000 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
            {
                message = "Downloaded PawnIO payload did not validate as a Windows executable.";
                return false;
            }

            File.WriteAllBytes(tempInstaller, bytes);

            if (!VerifyAuthenticodeSignature(tempInstaller, out var sigError))
            {
                message = $"Refused to execute PawnIO installer: {sigError}";
                return false;
            }

            var elevated = ProcessPrivilege.IsProcessElevated();
            var psi = new ProcessStartInfo(tempInstaller, "-install -silent")
            {
                UseShellExecute = !elevated,
                CreateNoWindow = elevated,
                Verb = elevated ? string.Empty : "runas"
            };
            using var p = Process.Start(psi);
            if (p is null)
            {
                message = "Could not start PawnIO_setup.exe.";
                return false;
            }

            if (!p.WaitForExit(90_000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                message = "PawnIO installer timed out after 90 seconds.";
                return false;
            }

            if (p.ExitCode == 0 || p.ExitCode == 3010)
            {
                message = p.ExitCode == 3010
                    ? "PawnIO installed (reboot may be required)."
                    : "PawnIO installed successfully.";
                return true;
            }

            message = $"PawnIO installer exited with code {p.ExitCode}.";
            return false;
        }
        catch (Exception ex)
        {
            message = $"PawnIO silent install failed: {ex.Message}";
            return false;
        }
        finally
        {
            try { if (File.Exists(tempInstaller)) File.Delete(tempInstaller); } catch { }
        }
    }

    /// <summary>
    /// Verifies that a Windows executable carries a valid, trusted Authenticode signature using WinVerifyTrust.
    /// </summary>
    public static bool VerifyAuthenticodeSignature(string filePath, out string detail)
    {
        if (!File.Exists(filePath))
        {
            detail = "File does not exist.";
            return false;
        }

        var actionGuid = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
        var fileInfoPtr = IntPtr.Zero;

        try
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePathPtr,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE (verifies full chain & digest without stalling offline)
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 1,       // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00000100 // WTD_SAFER_FLAG
            };

            var status = WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref data);

            // Release WinVerifyTrust state handle.
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref data);

            if (status == 0)
            {
                detail = "Valid trusted Authenticode signature.";
                return true;
            }

            detail = $"Authenticode verification failed (WinVerifyTrust 0x{status:X8}).";
            return false;
        }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
