using System.Runtime.InteropServices;

namespace Serra.Launch;

/// <summary>Detects whether user-mode hardware shadow stacks (Intel CET / AMD shadow stacks) are available.</summary>
public static unsafe class ShadowStackSupport
{
    private const uint UserCetEnvironmentWin32Process = 0;

    /// <summary>
    /// Uses <c>IsUserCetAvailableInEnvironment</c> (Windows 11 and later), resolved dynamically so Serra still
    /// starts on builds without the export.
    /// </summary>
    public static bool Available
    {
        get
        {
            if (!NativeLibrary.TryLoad("kernel32.dll", out var module)
                || !NativeLibrary.TryGetExport(module, "IsUserCetAvailableInEnvironment", out var export))
            {
                return false;
            }

            var fn = (delegate* unmanaged[Stdcall]<uint, int>)export;
            return fn(UserCetEnvironmentWin32Process) != 0;
        }
    }
}
