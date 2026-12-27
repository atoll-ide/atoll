using System;
using System.Runtime.InteropServices;

namespace Atoll.App;

/// <summary>
/// Processors with fast and efficient cores: a start on the efficient ones takes twice as long. Until the window is
/// open, Windows is told that this process is not background work; after that it decides by itself again.
/// </summary>
internal static class StartupSpeed
{
    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 1;

    public static void Ask() => Set(ExecutionSpeed);

    public static void LeaveToSystem() => Set(0);

    private static void Set(uint control)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299))
        {
            return;
        }

        var state = new PowerThrottling { Version = 1, ControlMask = control, StateMask = 0 };
        SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottling>()); // a hint: failing changes nothing
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(IntPtr process, int kind, ref PowerThrottling state, int size);
}
