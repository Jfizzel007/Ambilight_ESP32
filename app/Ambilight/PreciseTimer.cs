using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ambilight;

/// <summary>Wartet auf etwa eine Millisekunde genau. Die normalen Wartefunktionen von Windows sind mit rund 16 ms zu grob.</summary>
sealed partial class PreciseTimer : WaitHandle
{
    const uint HighResolution = 2, AllAccess = 0x1F0003;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static partial SafeWaitHandle CreateWaitableTimerEx(IntPtr security, IntPtr name, uint flags, uint access);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, IntPtr routine, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    public PreciseTimer()
    {
        SafeWaitHandle = CreateWaitableTimerEx(IntPtr.Zero, IntPtr.Zero, HighResolution, AllAccess);
        if (SafeWaitHandle.IsInvalid) throw new Win32Exception();
    }

    public void Wait(TimeSpan time)
    {
        // Negativ bedeutet: ab jetzt gerechnet, in Schritten von 100 ns wie bei TimeSpan.
        if (time > TimeSpan.Zero && SetWaitableTimer(SafeWaitHandle, -time.Ticks, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitOne();
    }
}