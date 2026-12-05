using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GlassBar;

/// <summary>
/// Hält die Windows-Schnittstelle ITaskbarList (Fortschritt und Symbole auf Taskleisten-Knöpfen) für alle Programme
/// funktionsfähig, solange GlassBar läuft.
///
/// Windows sucht für ITaskbarList::HrInit das vorderste Fenster „Shell_TrayWnd“ und dort die Eigenschaft
/// „TaskbandHWND“ (das Fenster, das die Nachrichten bekommt). ManagedShell setzt sie auf unser Taskleisten-Fenster
/// und entfernt sie vom Explorer-Fenster. Rutscht das Explorer-Fenster kurz nach vorne, findet ein Programm dort keine
/// Eigenschaft mehr und bekommt E_NOTIMPL – Programme ohne Fehlerbehandlung stürzen dann ab (z. B. NVIDIA Profile
/// Inspector). Darum steht die Eigenschaft hier auf beiden Fenstern und zeigt auf unser Fenster; beim Beenden bekommt
/// der Explorer seine eigene zurück.
/// </summary>
public static class TaskbarListFix
{
    private const string Prop = "TaskbandHWND";
    private static DispatcherTimer? _timer;

    public static void Start()
    {
        if (_timer != null) return;
        Apply();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Apply();
        _timer.Start();
    }

    /// <summary>Eigenschaft am Explorer-Fenster auf unser Fenster setzen (falls sie dort fehlt oder abweicht).</summary>
    private static void Apply()
    {
        try
        {
            IntPtr ours = Tray(own: true);
            if (ours == IntPtr.Zero) return;
            IntPtr hook = GetProp(ours, Prop);
            if (hook == IntPtr.Zero || !IsWindow(hook)) return;
            for (IntPtr h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero;)
                if (h != ours && GetProp(h, Prop) != hook) SetProp(h, Prop, hook);
        }
        catch { }
    }

    /// <summary>
    /// Beim Beenden (auch vom Wächter nach einem Absturz): dem Explorer seine eigene Eigenschaft zurückgeben – sein
    /// Fenster „MSTaskSwWClass“ –, damit ITaskbarList ohne GlassBar wieder bei ihm ankommt.
    /// </summary>
    public static void Restore()
    {
        try
        {
            _timer?.Stop();
            _timer = null;
            IntPtr explorer = Tray(own: false);
            if (explorer == IntPtr.Zero) return;
            IntPtr rebar = FindWindowEx(explorer, IntPtr.Zero, "ReBarWindow32", null);
            IntPtr band = rebar == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null);
            if (band != IntPtr.Zero) SetProp(explorer, Prop, band);
            else RemoveProp(explorer, Prop);
        }
        catch { }
    }

    /// <summary>Unser Taskleisten-Fenster (own) bzw. das eines anderen Prozesses (Explorer).</summary>
    private static IntPtr Tray(bool own)
    {
        for (IntPtr h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero;)
        {
            GetWindowThreadProcessId(h, out uint pid);
            if ((pid == Environment.ProcessId) == own) return h;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
}
