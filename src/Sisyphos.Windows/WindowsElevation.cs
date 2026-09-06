using System.Runtime.InteropServices;

using Sisyphos.Core.Launch;

namespace Sisyphos.Windows;

/// <summary>
/// Reads elevation off a token instead of inferring it.
/// </summary>
/// <remarks>
/// ⚠️ Inferring is exactly what produces the failure this is here to prevent. A child inherits the
/// token, so elevation could be assumed — and then a non-elevated SISYPHOS opens both chairs
/// perfectly, and discovers only when it tries to speak that UIPI will not let it send input to
/// them. Two live windows that quietly cannot hear the tool is a worse state than a launch that
/// refused, because it looks like the loop is running.
/// </remarks>
public sealed partial class WindowsElevation : IElevationService
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevation = 20;

    public bool IsElevated => IsElevatedProcess((uint)Environment.ProcessId) == true;

    public bool? IsElevatedProcess(uint pid)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == 0)
        {
            return null;
        }

        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
            {
                return null;
            }

            try
            {
                return GetTokenInformation(token, TokenElevation, out var elevated, sizeof(uint), out _)
                    ? elevated != 0
                    : null;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        nint token, int infoClass, out uint info, uint length, out uint returned);
}
