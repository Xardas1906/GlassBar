using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassBar;

/// <summary>
/// Ein Fenster aus der Vorschau herausziehen: Ein kleines Live-Bild hängt an der Maus, beim Loslassen kommt das
/// Fenster auf den Bildschirm darunter. Maximierte Fenster sind dort wieder maximiert.
/// </summary>
internal sealed class WindowDrag : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int Length, Flags, ShowCmd, MinX, MinY, MaxX, MaxY; public Native.RECT Normal; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);

    private readonly IntPtr _source;
    private readonly Window _ghost;
    private IntPtr _ghostHandle, _thumb;

    public WindowDrag(IntPtr source)
    {
        _source = source;
        _ghost = new Window
        {
            Title = "GlassBar Ziehen", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = 224, Height = 140, Left = -30000, Top = -30000, IsHitTestVisible = false,
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)),
        };
        _ghost.SourceInitialized += (_, _) =>
        {
            _ghostHandle = new WindowInteropHelper(_ghost).Handle;
            // durchlässig für die Maus: sonst läge beim Loslassen immer das Vorschaubild selbst darunter
            Native.AddExStyle(_ghostHandle, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | 0x20 /* TRANSPARENT */ | 0x80000 /* LAYERED */);
            SetLayeredWindowAttributes(_ghostHandle, 0, 230, 2 /* LWA_ALPHA */);
            Native.SetCorners(_ghostHandle, true);
        };
        _ghost.Show();
        ShowThumbnail();
        Move();
    }

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

    private void ShowThumbnail()
    {
        if (Native.DwmRegisterThumbnail(_ghostHandle, _source, out _thumb) != 0) { _thumb = IntPtr.Zero; return; }
        if (Native.DwmQueryThumbnailSourceSize(_thumb, out var src) != 0 || src.X <= 0 || src.Y <= 0) return;
        double k = VisualTreeHelper.GetDpi(_ghost).DpiScaleX;
        double scale = Math.Min(224 * k / src.X, 180 * k / src.Y);
        int w = Math.Max(40, (int)(src.X * scale)), h = Math.Max(30, (int)(src.Y * scale));
        _ghost.Width = w / k; _ghost.Height = h / k; // Bild füllt das kleine Fenster genau
        var props = new Native.DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY,
            rcDestination = new Native.RECT { Left = 0, Top = 0, Right = w, Bottom = h }, fVisible = true, opacity = 255,
        };
        Native.DwmUpdateThumbnailProperties(_thumb, ref props);
    }

    /// <summary>Vorschaubild an die Maus setzen.</summary>
    public void Move()
    {
        var p = System.Windows.Forms.Cursor.Position;
        SetWindowPos(_ghostHandle, new IntPtr(-1), p.X + 12, p.Y + 12, 0, 0, 0x0001 | 0x0010 /* NOSIZE, NOACTIVATE */);
    }

    /// <summary>Loslassen. false: über Dock oder Vorschau losgelassen – dann passiert nichts.</summary>
    public bool Drop()
    {
        var c = System.Windows.Forms.Cursor.Position;
        var pt = new POINT { X = c.X, Y = c.Y };
        var under = GetAncestor(WindowFromPoint(pt), 2 /* GA_ROOT */);
        if (under != IntPtr.Zero && HwndSource.FromHwnd(under)?.RootVisual is FlyoutBase or TaskbarWindow) return false;
        return MoveTo(_source, c);
    }

    /// <summary>Fenster auf den Bildschirm unter diesem Punkt bringen.</summary>
    internal static bool MoveTo(IntPtr window, System.Drawing.Point c)
    {
        var pt = new POINT { X = c.X, Y = c.Y };

        var wp = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(window, ref wp)) return false;
        bool maximized = wp.ShowCmd == 3 || (wp.ShowCmd == 2 && (wp.Flags & 2 /* RESTORETOMAXIMIZED */) != 0);
        // schon maximiert auf diesem Bildschirm: nur nach vorne holen
        if (wp.ShowCmd == 3 && MonitorFromWindow(window, 2) == MonitorFromPoint(pt, 2)) return true;

        var screen = System.Windows.Forms.Screen.FromPoint(c);
        var r = Place(new System.Drawing.Size(wp.Normal.Right - wp.Normal.Left, wp.Normal.Bottom - wp.Normal.Top), c, screen.WorkingArea);
        // WINDOWPLACEMENT rechnet ab der Arbeitsfläche des Hauptbildschirms
        var main = System.Windows.Forms.Screen.PrimaryScreen!;
        r.Offset(main.Bounds.X - main.WorkingArea.X, main.Bounds.Y - main.WorkingArea.Y);
        wp.Normal = new Native.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
        wp.ShowCmd = 4;  // SHOWNOACTIVATE: erst normal auf den neuen Bildschirm …
        wp.Flags = 4;    // ASYNCWINDOWPLACEMENT: nicht auf hängende Programme warten
        if (!SetWindowPlacement(window, ref wp)) return false;
        if (maximized) ShowWindowAsync(window, 3); // … dann dort maximieren
        return true;
    }

    /// <summary>Platz auf dem Zielbildschirm: Titelleiste unter der Maus, ganz in der Arbeitsfläche.</summary>
    internal static System.Drawing.Rectangle Place(System.Drawing.Size size, System.Drawing.Point cursor, System.Drawing.Rectangle area)
    {
        int w = Math.Min(size.Width, area.Width), h = Math.Min(size.Height, area.Height);
        int x = Math.Clamp(cursor.X - w / 2, area.Left, area.Right - w);
        int y = Math.Clamp(cursor.Y - 16, area.Top, area.Bottom - h);
        return new System.Drawing.Rectangle(x, y, w, h);
    }

    public void Dispose()
    {
        if (_thumb != IntPtr.Zero) Native.DwmUnregisterThumbnail(_thumb);
        _thumb = IntPtr.Zero;
        _ghost.Close();
    }
}
