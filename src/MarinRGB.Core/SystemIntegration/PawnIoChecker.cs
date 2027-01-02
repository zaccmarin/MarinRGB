using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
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
    private const long MaxInstallerBytes = 25 * 1024 * 1024; // 25 MB safety cap

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MarinRGB-Installer/1.1");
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
            using var _ = Process.Start(psi);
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
    /// Silently installs or starts PawnIO (used by the MSI installer custom action or elevated app).
    /// Downloads inside an admin-only directory (eliminating %TEMP% UAC TOCTOU) and verifies Authenticode +
    /// revocation chain before executing. Never throws.
    /// </summary>
    public bool TryInstallSilent(out string message, string? expectedSha256 = null)
    {
        var result = TryInstallSilentAsync(expectedSha256, CancellationToken.None).GetAwaiter().GetResult();
        message = result.Message;
        return result.Success;
    }

    public async Task<(bool Success, string Message)> TryInstallSilentAsync(
        string? expectedSha256 = null,
        CancellationToken cancellationToken = default)
    {
        var status = Check();
        if (status.State == PawnIoState.Running)
        {
            return (true, "PawnIO is already installed and running.");
        }

        if (status.State == PawnIoState.InstalledStopped)
        {
            if (WindowsServiceHelper.TryStart("PawnIO", "PawnIO", TimeSpan.FromSeconds(10), out _))
            {
                return (true, "Started existing PawnIO service.");
            }
        }

        // Never stage an installer in user-writable %TEMP% and then elevate it across UAC (TOCTOU LPE).
        // When not elevated, re-invoke MarinRGB itself elevated (--install-pawnio) so download + verify + exec
        // all happen inside an Administrators/SYSTEM-only directory.
        if (!ProcessPrivilege.IsProcessElevated())
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                try
                {
                    var elevatePsi = new ProcessStartInfo(exePath, "--install-pawnio")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using var ep = Process.Start(elevatePsi);
                    if (ep is null)
                    {
                        return (false, "Could not start elevated PawnIO installer helper.");
                    }
                    if (!ep.WaitForExit(120_000))
                    {
                        return (false, "Elevated PawnIO installer timed out.");
                    }
                    return Check().State == PawnIoState.Running || ep.ExitCode == 0
                        ? (true, "PawnIO installed successfully.")
                        : (false, $"Elevated PawnIO install exited with code {ep.ExitCode}.");
                }
                catch (Exception ex)
                {
                    return (false, $"Elevation for PawnIO install failed: {ex.Message}");
                }
            }

            return (false, "Administrator privileges are required to install PawnIO safely.");
        }

        string? privateDir = null;
        string? tempInstaller = null;
        try
        {
            privateDir = CreateAdminOnlyStagingDirectory();
            tempInstaller = Path.Combine(privateDir, $"PawnIO_setup_{Guid.NewGuid():N}.exe");

            using var resp = await SharedHttpClient.GetAsync(
                OfficialDownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            if (resp.Content.Headers.ContentLength is > MaxInstallerBytes)
            {
                return (false, "Downloaded PawnIO payload exceeded maximum expected size.");
            }

            await using (var remote = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var local = new FileStream(tempInstaller, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxInstallerBytes)
                    {
                        return (false, "Downloaded PawnIO payload exceeded maximum expected size.");
                    }
                    await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                if (total < 50_000)
                {
                    return (false, "Downloaded PawnIO payload was unexpectedly small.");
                }
            }

            // Validate MZ PE header and optional pinned SHA-256 hash.
            var header = new byte[2];
            using (var fs = File.OpenRead(tempInstaller))
            {
                if (fs.Read(header, 0, 2) < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                {
                    return (false, "Downloaded PawnIO payload did not validate as a Windows executable.");
                }
            }

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                using var fs = File.OpenRead(tempInstaller);
                var actualHash = Convert.ToHexString(SHA256.HashData(fs));
                if (!string.Equals(actualHash, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Downloaded PawnIO payload SHA-256 hash mismatch.");
                }
            }

            if (!VerifyAuthenticodeSignature(tempInstaller, out var sigError))
            {
                return (false, $"Refused to execute PawnIO installer: {sigError}");
            }

            var psi = new ProcessStartInfo(tempInstaller, "-install -silent")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null)
            {
                return (false, "Could not start PawnIO_setup.exe.");
            }

            if (!p.WaitForExit(90_000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (false, "PawnIO installer timed out after 90 seconds.");
            }

            if (p.ExitCode == 0 || p.ExitCode == 3010)
            {
                return (true, p.ExitCode == 3010
                    ? "PawnIO installed (reboot may be required)."
                    : "PawnIO installed successfully.");
            }

            return (false, $"PawnIO installer exited with code {p.ExitCode}.");
        }
        catch (Exception ex)
        {
            return (false, $"PawnIO silent install failed: {ex.Message}");
        }
        finally
        {
            try { if (tempInstaller is not null && File.Exists(tempInstaller)) File.Delete(tempInstaller); } catch { }
            try { if (privateDir is not null && Directory.Exists(privateDir)) Directory.Delete(privateDir, recursive: true); } catch { }
        }
    }

    private static string CreateAdminOnlyStagingDirectory()
    {
        var baseRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Temp");
        var dir = Path.Combine(baseRoot, $"MarinRGB-PawnIO-{Guid.NewGuid():N}");

        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        sec.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        var info = Directory.CreateDirectory(dir);
        info.SetAccessControl(sec);
        return dir;
    }

    /// <summary>
    /// Verifies that a Windows executable carries a valid, trusted, non-revoked Authenticode signature
    /// using WinVerifyTrust, with optional expected certificate thumbprint enforcement.
    /// </summary>
    public static bool VerifyAuthenticodeSignature(string filePath, out string detail, string? expectedThumbprint = null)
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
                fdwRevocationChecks = 1, // WTD_REVOKE_WHOLECHAIN
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 1,       // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00000140 // WTD_SAFER_FLAG | WTD_REVOCATION_CHECK_CHAIN
            };

            var status = WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref data);

            // Release WinVerifyTrust state handle.
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref data);

            if (status != 0)
            {
                detail = $"Authenticode verification failed (WinVerifyTrust 0x{status:X8}).";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(expectedThumbprint))
            {
                try
                {
                    using var cert = X509CertificateLoader.LoadCertificateFromFile(filePath);
                    if (!string.Equals(cert.Thumbprint, expectedThumbprint.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        detail = $"Authenticode signer thumbprint mismatch (got {cert.Thumbprint}).";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    detail = $"Could not inspect Authenticode signer certificate: {ex.Message}";
                    return false;
                }
            }

            detail = "Valid trusted Authenticode signature.";
            return true;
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
