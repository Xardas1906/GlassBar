using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GlassBar.NativeStill;

/// <summary>
/// Das Grafikgerät des Hintergrunds – eines für alle Bildschirme. Früher hatte jeder Bildschirm sein eigenes; der
/// Grafiktreiber belegte dafür jeweils rund 100 MB Arbeitsspeicher und Dutzende Hilfsthreads (gemessen mit NVIDIA).
///
/// Der Gerätekontext verträgt nur einen Thread zur Zeit: Wer zeichnet, Größen ändert, auf- oder abbaut, hält
/// <see cref="Gate"/>. Ein Bild kostet unter einer Millisekunde, die Bildschirme stören sich dabei nicht.
/// </summary>
internal sealed class SharedGpu
{
    /// <summary>Sperre für alles, was Gerät oder Kontext benutzt.</summary>
    public static readonly object Gate = new();

    private static SharedGpu? _current;
    private int _users, _awake;

    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public ID2D1Factory1 Factory { get; }
    public ID2D1Device D2D { get; }

    private SharedGpu()
    {
        // Ohne eigene Threads des Treibers: Für die paar Zeichenaufrufe je Bild kosten sie mehr, als sie bringen
        D3D11.D3D11CreateDevice(null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.PreventInternalThreadingOptimizations,
            new[] { Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0, Vortice.Direct3D.FeatureLevel.Level_10_0 },
            out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        Device = device!;
        Context = context!;
        // Freigaben kommen auch aus anderen Threads (Oberfläche, Speicherbereinigung)
        using (var mt = Device.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        Factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.MultiThreaded);
        using var dxgi = Device.QueryInterface<IDXGIDevice>();
        D2D = Factory.CreateDevice(dxgi);
    }

    /// <summary>Gerät holen (unter <see cref="Gate"/>); beim ersten Mal oder nach einem Treiber-Neustart entsteht ein neues.</summary>
    public static SharedGpu Acquire()
    {
        if (_current == null || _current.Device.DeviceRemovedReason.Failure) _current = new SharedGpu();
        _current._users++;
        _current._awake++;
        return _current;
    }

    /// <summary>Gerät zurückgeben (unter <see cref="Gate"/>); der Letzte räumt es weg. awake = war nicht schlafend gemeldet.</summary>
    public void Release(bool awake)
    {
        if (awake) _awake--;
        if (--_users > 0) return;
        if (_current == this) _current = null;
        D2D.Dispose();
        Factory.Dispose();
        Context.ClearState();
        Context.Flush();
        Context.Dispose();
        Device.Dispose();
    }

    /// <summary>
    /// Ein Bildschirm schläft (verdeckt) oder wacht auf (unter <see cref="Gate"/>). Schlafen alle, gibt der Treiber
    /// seine Zwischenspeicher frei; er legt sie beim nächsten Bild wieder an.
    /// </summary>
    public void SetAwake(bool awake)
    {
        _awake += awake ? 1 : -1;
        if (_awake > 0) return;
        try
        {
            D2D.ClearResources(0);
            Context.ClearState();
            Context.Flush();
            using var dxgi = Device.QueryInterface<IDXGIDevice3>();
            dxgi.Trim();
        }
        catch { } // nur eine Bitte an den Treiber
    }
}
