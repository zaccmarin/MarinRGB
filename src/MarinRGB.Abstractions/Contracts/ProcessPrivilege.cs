using System.Security.Principal;

namespace MarinRGB.Abstractions.Contracts;

/// <summary>
/// Shared Windows elevation check used across Core, App, Service, and hardware modules.
/// </summary>
public static class ProcessPrivilege
{
    public static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
