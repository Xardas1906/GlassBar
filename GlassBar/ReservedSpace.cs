using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace GlassBar;

/// <summary>
/// Hält am unteren Rand eines Bildschirms Platz für das Dock frei (Einstellung „Platz für das Dock freihalten“):
/// Maximierte Fenster enden dann darüber, wie bei der Windows-Taskleiste. Windows nennt das „AppBar“.
/// Angemeldet ist ein eigenes, unsichtbares Fenster – das Dock selbst bewegt sich ja beim Ausblenden.
/// </summary>
internal sealed class ReservedSpace : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage, uEdge;
        public Native.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);

    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABE_BOTTOM = 3;
    private static readonly uint Callback = RegisterWindowMessage("GlassBar_AppBar");
    private static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _window;
    private System.Drawing.Rectangle _screen;
    private int _height;
    private bool _registered;

    public ReservedSpace()
    {
        _window = new HwndSource(new HwndSourceParameters("GlassBar Platzhalter")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) /* WS_POPUP, unsichtbar */,
            ExtendedWindowStyle = 0x80 | 0x08000000 /* TOOLWINDOW, NOACTIVATE */,
        });
        _window.AddHook(Hook);
    }

    /// <summary>Streifen dieser Höhe (Pixel) am unteren Rand dieses Bildschirms freihalten.</summary>
    public void Set(System.Drawing.Rectangle screen, int height)
    {
        if (_registered && screen == _screen && height == _height) return;
        _screen = screen;
        _height = height;
        Apply();
    }

    private void Apply()
    {
        var d = Data();
        if (!_registered)
        {
            d.uCallbackMessage = Callback;
            _registered = SHAppBarMessage(ABM_NEW, ref d) != UIntPtr.Zero;
            if (!_registered) { Log.Info("Platz für das Dock: Windows hat die Anmeldung abgelehnt."); return; }
        }
        d.uEdge = ABE_BOTTOM;
        d.rc = Strip(_screen, _height);
        SHAppBarMessage(ABM_QUERYPOS, ref d);
        d.rc.Top = d.rc.Bottom - _height;
        SHAppBarMessage(ABM_SETPOS, ref d);
    }

    /// <summary>Der freigehaltene Streifen in Bildschirm-Pixeln.</summary>
    internal static Native.RECT Strip(System.Drawing.Rectangle screen, int height) =>
        new() { Left = screen.Left, Right = screen.Right, Top = screen.Bottom - height, Bottom = screen.Bottom };

    private APPBARDATA Data() => new() { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _window.Handle };

    private void Remove()
    {
        if (!_registered) return;
        _registered = false;
        var d = Data();
        SHAppBarMessage(ABM_REMOVE, ref d);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Explorer neu gestartet: er kennt die Anmeldung nicht mehr
        if ((uint)msg == TaskbarCreated && _registered)
            _window.Dispatcher.BeginInvoke(() => { if (_registered) { Remove(); Apply(); } });
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Remove();
        _window.Dispose();
    }
}
