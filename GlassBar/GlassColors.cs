using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using GlassBar.NativeStill;

namespace GlassBar;

/// <summary>
/// „Farben vom Hintergrund“: Tönung des Glases und Akzentfarbe aus dem, was hinter dem Dock liegt – der Palette des
/// GlassBar-Hintergrunds (samt Albumfarben) oder dem Windows-Hintergrundbild. Theme nimmt die Werte, wenn sie da sind.
/// </summary>
internal static class GlassColors
{
    public static Color? Glass { get; private set; }
    public static Color? Accent { get; private set; }

    private static DispatcherTimer? _timer;
    private static string? _imageKey;
    private static Vector3[]? _imageColors;
    private static bool _reading;

    /// <summary>An- oder ausschalten, passend zur Einstellung (nach jedem Übernehmen der Einstellungen).</summary>
    public static void Update()
    {
        if (!App.Config.WallpaperColors)
        {
            _timer?.Stop();
            _timer = null;
            _imageKey = null;
            _imageColors = null;
            if (Glass != null || Accent != null) Set(null, null);
            return;
        }
        if (_timer == null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += (_, _) => Look();
            _timer.Start();
        }
        Look();
    }

    public static void Stop() { _timer?.Stop(); _timer = null; }

    private static void Look()
    {
        try
        {
            string mode = StillRenderer.BackgroundMode;
            if (App.Config.ShowWallpaper && mode != "Image")
            {
                if (App.Instance.Bar?.NativePalette is not { } pal) return; // Hintergrund startet noch
                var set = EffectColors.For(mode, pal);
                Use(set.C0, EffectColors.UsesNatural(App.Config, mode) ? set.C0 : pal.Accent);
                return;
            }
            if (_reading) return;
            _reading = true;
            var ui = Dispatcher.CurrentDispatcher;
            string? known = _imageKey;
            // Alles im Hintergrund: Liegt das Bild auf einem schlafenden Netzlaufwerk, dauert schon die Frage danach Sekunden
            Task.Run(() =>
            {
                string key = known ?? "";
                Vector3[]? found = null;
                try
                {
                    string path = ImagePath();
                    key = path.Length == 0 ? "" : path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
                    if (key != known && key.Length > 0) found = ReadImage(path);
                }
                catch (Exception ex) { Log.Error("Farben aus dem Hintergrundbild", ex); }
                ui.BeginInvoke(() =>
                {
                    _reading = false;
                    if (!App.Config.WallpaperColors || App.Config.ShowWallpaper && StillRenderer.BackgroundMode != "Image") return; // inzwischen umgestellt
                    if (key != known) { _imageKey = key; _imageColors = found; }
                    FromImage();
                });
            });
        }
        catch (Exception ex) { Log.Error("Farben vom Hintergrund", ex); }
    }

    // Graues oder fehlendes Bild: die eingestellten Farben
    private static void FromImage() { if (_imageColors is { Length: > 0 } c) Use(c[0], c[0]); else if (Glass != null) Set(null, null); }

    private static void Use(Vector3 main, Vector3 accent)
    {
        var (g, a) = (GlassOf(main), AccentOf(accent));
        // Die Palette gleitet langsam: erst ab einem sichtbaren Unterschied neu einfärben
        if (Glass is { } og && Accent is { } oa && Near(g, og) && Near(a, oa)) return;
        Set(g, a);
    }

    private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 9;

    private static void Set(Color? glass, Color? accent)
    {
        Glass = glass;
        Accent = accent;
        Theme.Apply();
        foreach (var d in App.Instance.Docks) d.ApplyGlass();
    }

    /// <summary>Dunkle, ruhige Tönung im Farbton des Hintergrunds (im hellen Design hellt Theme sie auf).</summary>
    internal static Color GlassOf(Vector3 c)
    {
        var (h, s, _) = StillPalette.Rgb2Hsl(c);
        return ToColor(StillPalette.Hsl2Rgb(h, Math.Min(s, 0.55f), 0.16f));
    }

    /// <summary>Leuchtender Akzent im selben Farbton, hell genug für schwarze Schrift darauf.</summary>
    internal static Color AccentOf(Vector3 c)
    {
        var (h, s, _) = StillPalette.Rgb2Hsl(c);
        s = s < 0.08f ? s : Math.Clamp(s, 0.45f, 0.9f);
        float l = 0.66f;
        var rgb = StillPalette.Hsl2Rgb(h, s, l);
        while (Luminance(rgb) < 0.3 && l < 0.95f) rgb = StillPalette.Hsl2Rgb(h, s, l += 0.02f);
        return ToColor(rgb);
    }

    internal static double Luminance(Vector3 c)
    {
        static double Lin(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * Lin(c.X) + 0.7152 * Lin(c.Y) + 0.0722 * Lin(c.Z);
    }

    private static Color ToColor(Vector3 c)
    {
        static byte B(float v) => (byte)Math.Clamp(MathF.Round(v * 255), 0, 255);
        return Color.FromRgb(B(c.X), B(c.Y), B(c.Z));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint action, uint param, System.Text.StringBuilder buf, uint winIni);

    private static string ImagePath()
    {
        var sb = new System.Text.StringBuilder(520);
        SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0);
        string path = sb.ToString();
        if (path.Length > 0 && File.Exists(path)) return path;
        // Einfarbiger Desktop: Windows lässt das letzte Bild liegen, zu sehen ist es nicht mehr
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers"))
            if (path.Length == 0 && k?.GetValue("BackgroundType") is 1) return "";
        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(path) ? path : "";
    }

    private static Vector3[]? ReadImage(string path)
    {
        var img = new System.Windows.Media.Imaging.BitmapImage();
        img.BeginInit();
        img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        img.DecodePixelWidth = 96;
        img.UriSource = new Uri(path);
        img.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache; // gleicher Pfad, neues Bild
        img.EndInit();
        var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        var px = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return StillPalette.ExtractColors(px, bgra.PixelWidth, bgra.PixelHeight);
    }
}
