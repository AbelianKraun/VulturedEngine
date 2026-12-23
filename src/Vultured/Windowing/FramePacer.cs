using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Holds the main loop to a number of frames per second.</summary>
internal sealed partial class FramePacer : IDisposable
{
    private long _due;
    private bool _fineTimer;

    /// <summary>Waits until the next frame is due. A <paramref name="cap"/> of 0 never waits.</summary>
    public void Wait(int cap)
    {
        UseFineTimer(cap > 0);
        if (cap <= 0)
        {
            _due = 0;
            return;
        }
        var period = Stopwatch.Frequency / cap;
        _due = Due(_due, Stopwatch.GetTimestamp(), period);
        for (long left; (left = _due - Stopwatch.GetTimestamp()) > 0;)
        {
            // Sleep(1) can last 2 ms, so the last stretch spins.
            if (left > Stopwatch.Frequency / 400) Thread.Sleep(1);
            else Thread.SpinWait(20);
        }
        _due += period;
    }

    /// <summary>When the frame starts: at its <paramref name="due"/> time, or now when it is late by more than a frame, so a slow frame is not made up for.</summary>
    internal static long Due(long due, long now, long period) => now - due > period ? now : due;

    public void Dispose() => UseFineTimer(false);

    // Windows wakes sleeping threads every 15.6 ms unless the process asks for better.
    private void UseFineTimer(bool on)
    {
        if (on == _fineTimer || !OperatingSystem.IsWindows()) return;
        _fineTimer = on;
        _ = on ? TimeBeginPeriod(1) : TimeEndPeriod(1);
    }

    [LibraryImport("winmm", EntryPoint = "timeBeginPeriod")]
    private static partial uint TimeBeginPeriod(uint milliseconds);

    [LibraryImport("winmm", EntryPoint = "timeEndPeriod")]
    private static partial uint TimeEndPeriod(uint milliseconds);
}
