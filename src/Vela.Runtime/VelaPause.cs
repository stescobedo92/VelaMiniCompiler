using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vela.Runtime;

/// <summary>
/// Waits for the same short time, once and again. <see cref="Thread.Sleep(int)"/> cannot wait for less than a millisecond, and
/// on Windows it can take 16, because it ends with a tick of the system clock. There this is a timer of the system.
/// </summary>
internal sealed partial class VelaPause : WaitHandle
{
    // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION.
    private const uint HighResolution = 0x2;

    // SYNCHRONIZE and TIMER_MODIFY_STATE.
    private const uint WaitAndSet = 0x0010_0002;

    private readonly double _milliseconds;

    internal VelaPause(double milliseconds)
    {
        _milliseconds = milliseconds;
        if (OperatingSystem.IsWindows())
        {
            SafeWaitHandle = CreateTimer(0, 0, HighResolution, WaitAndSet);
        }
    }

    /// <summary>Whether a short pause is short. Windows has the timer for it since the version 1803.</summary>
    internal bool IsPrecise => !OperatingSystem.IsWindows() || !SafeWaitHandle.IsInvalid;

    internal void Wait()
    {
        if (OperatingSystem.IsWindows())
        {
            // A negative time counts from now, in units of 100 nanoseconds.
            if (IsPrecise && SetTimer(SafeWaitHandle, (long)(_milliseconds * -TimeSpan.TicksPerMillisecond), 0, 0, 0, 0))
            {
                WaitOne();
                return;
            }
        }
        else if (_milliseconds < 1)
        {
            // A signal can end it before, which does no harm.
            _ = Sleep((uint)(_milliseconds * 1000));
            return;
        }

        Thread.Sleep((int)Math.Ceiling(_milliseconds));
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeWaitHandle CreateTimer(nint attributes, nint name, uint flags, uint access);

    [LibraryImport("kernel32.dll", EntryPoint = "SetWaitableTimer")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetTimer(SafeWaitHandle timer, in long time, int period, nint routine, nint argument, int resume);

    [LibraryImport("libc", EntryPoint = "usleep")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Sleep(uint microseconds);
}
