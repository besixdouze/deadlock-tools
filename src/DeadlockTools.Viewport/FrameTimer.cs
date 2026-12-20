using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeadlockTools.Viewport;

/// <summary>
/// A waitable timer with sub-millisecond resolution. Ordinary waits round up to the 15.6 ms system tick, which
/// holds a 60 fps loop near 37 fps.
/// </summary>
internal sealed partial class FrameTimer : WaitHandle
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;

    public FrameTimer()
    {
        var handle = CreateWaitableTimerEx(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
        if (handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Windows could not create a high-resolution timer.");
        }

        SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }

    /// <summary>Signals the timer once, <paramref name="delay"/> from now.</summary>
    public void Start(TimeSpan delay)
    {
        // A negative due time is relative, in 100 ns units.
        var due = -Math.Max(1, delay.Ticks);
        if (!SetWaitableTimer(SafeWaitHandle.DangerousGetHandle(), ref due, 0, 0, 0, false))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Windows could not set the frame timer.");
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerEx(nint attributes, string? name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint completion, nint argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);
}
