using System.Globalization;

namespace Serra.Core.Platform;

/// <summary>Classifies process exit statuses. Mitigation failures usually surface as NTSTATUS error codes.</summary>
public static class ExitCodes
{
    /// <summary>Exit code Serra uses when it terminates a process tree itself (after a timeout or at the end of a GUI workload).</summary>
    public const uint TerminatedBySerra = 0x5E77A;

    private static readonly Dictionary<uint, string> Known = new()
    {
        [0xC0000005] = "STATUS_ACCESS_VIOLATION",
        [0xC0000022] = "STATUS_ACCESS_DENIED",
        [0xC000001D] = "STATUS_ILLEGAL_INSTRUCTION",
        [0xC0000135] = "STATUS_DLL_NOT_FOUND",
        [0xC0000139] = "STATUS_ENTRYPOINT_NOT_FOUND",
        [0xC0000142] = "STATUS_DLL_INIT_FAILED",
        [0xC000013A] = "STATUS_CONTROL_C_EXIT",
        [0xC00000FD] = "STATUS_STACK_OVERFLOW",
        [0xC0000374] = "STATUS_HEAP_CORRUPTION",
        [0xC0000409] = "STATUS_STACK_BUFFER_OVERRUN (fail fast)",
        [0xC0000417] = "STATUS_INVALID_CRUNTIME_PARAMETER",
        [0xC0000428] = "STATUS_INVALID_IMAGE_HASH",
        [0xC0000602] = "STATUS_FAIL_FAST_EXCEPTION",
        [0xC0000008] = "STATUS_INVALID_HANDLE",
        [0xC0000604] = "STATUS_IMAGE_CERT_REVOKED",
        [0xC000070A] = "STATUS_THREAD_NOT_IN_PROCESS",
        [0xC0000710] = "STATUS_CHILD_PROCESS_BLOCKED",
        [0x80000003] = "STATUS_BREAKPOINT",
        [TerminatedBySerra] = "terminated by Serra",
    };

    /// <summary>True for NTSTATUS error and breakpoint statuses, which indicate the process died abnormally.</summary>
    public static bool IsCrash(uint code) =>
        (code & 0xC0000000) == 0xC0000000 && code != 0xC000013A || code == 0x80000003;

    public static string Describe(uint code)
    {
        var hex = string.Create(CultureInfo.InvariantCulture, $"0x{code:X8}");
        if (Known.TryGetValue(code, out var name))
        {
            return $"{hex} {name}";
        }

        return code < 0x10000 ? code.ToString(CultureInfo.InvariantCulture) : hex;
    }
}
