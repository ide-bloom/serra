using System.Runtime.Versioning;
using System.Security.Principal;

namespace Serra.Policy;

/// <summary>Whether this process runs with an elevated (full administrator) token.</summary>
[SupportedOSPlatform("windows")]
public static class Elevation
{
    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
