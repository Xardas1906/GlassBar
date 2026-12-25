using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GlassBar.NativeStill;

/// <summary>
/// Genaues Warten bis zum nächsten Bild. Das normale Warten von Windows rechnet in Schritten von rund 16 ms: Von
/// eingestellten 60 Bildern kamen nur 45 bis 50 an, in ungleichen Abständen. Der hochauflösende Zeitgeber trifft auf
/// etwa eine halbe Millisekunde genau, ohne den Takt des ganzen Systems zu erhöhen.
/// </summary>
internal sealed class FrameTimer : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, in long due, int period, IntPtr routine, IntPtr arg, bool resume);

    private readonly EventWaitHandle? _timer;
    private readonly WaitHandle[] _both = new WaitHandle[2];

    public FrameTimer()
    {
        IntPtr h = CreateWaitableTimerEx(IntPtr.Zero, null, 0x2 /* HIGH_RESOLUTION */, 0x1F0003 /* TIMER_ALL_ACCESS */);
        if (h == IntPtr.Zero) return; // vor Windows 10 1803: normales Warten
        _timer = new AutoResetEvent(false);
        _timer.SafeWaitHandle.Dispose();
        _timer.SafeWaitHandle = new SafeWaitHandle(h, true);
    }

    /// <summary>So viele Sekunden warten – oder kürzer, wenn <paramref name="wake"/> ausgelöst wird.</summary>
    public void Wait(double seconds, WaitHandle wake)
    {
        long due = -(long)(seconds * 10_000_000); // negativ = ab jetzt, in 100 ns
        if (due >= 0) return;
        if (_timer == null || !SetWaitableTimer(_timer.SafeWaitHandle.DangerousGetHandle(), in due, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            wake.WaitOne((int)Math.Ceiling(seconds * 1000));
            return;
        }
        _both[0] = wake;
        _both[1] = _timer;
        WaitHandle.WaitAny(_both, 200); // Obergrenze nur zur Sicherheit
    }

    public void Dispose() => _timer?.Dispose();
}
