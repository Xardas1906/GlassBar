using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GlassBar;

/// <summary>
/// Neue Bildschirmfotos kurz über dem Dock zeigen (Einstellung „Bildschirmfotos über dem Dock zeigen“).
/// Beobachtet wird der Windows-Ordner „Bildschirmfotos“; dort landen Win+Druck und das Snipping Tool.
/// </summary>
internal static class Screenshots
{
    private static FileSystemWatcher? _watcher;
    private static string? _last;

    /// <summary>An- oder ausschalten, passend zur Einstellung.</summary>
    public static void Update()
    {
        if (!App.Config.ShowScreenshots) { Stop(); return; }
        if (_watcher != null) return;
        try
        {
            string folder = ScreenshotFolder();
            if (!Directory.Exists(folder)) { Log.Info("Bildschirmfotos: Ordner nicht gefunden."); return; }
            _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
            _watcher.Created += (_, e) => OnFile(e.FullPath);
            _watcher.Renamed += (_, e) => OnFile(e.FullPath);
        }
        catch (Exception ex) { Log.Error("Bildschirmfotos beobachten", ex); }
    }

    public static void Stop()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>Ordner „Bildschirmfotos“ (folgt einer Verschiebung, z. B. nach OneDrive).</summary>
    private static string ScreenshotFolder()
    {
        var id = new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F"); // FOLDERID_Screenshots
        int hr = SHGetKnownFolderPath(ref id, 0x8000 /* DONT_VERIFY */, IntPtr.Zero, out var p);
        try
        {
            if (hr == 0 && System.Runtime.InteropServices.Marshal.PtrToStringUni(p) is { Length: > 0 } s) return s;
        }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
    }

    internal static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    private static async void OnFile(string path)
    {
        try
        {
            if (!IsImage(path) || path == _last) return;
            _last = path;
            BitmapSource? img = null;
            for (int i = 0; i < 20 && img == null; i++) // das Bild wird noch geschrieben
            {
                await Task.Delay(150);
                img = Load(path, 320);
            }
            if (img == null) return;
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                var at = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).DeviceName;
                (App.Instance.Docks.FirstOrDefault(d => d.ScreenName == at) ?? App.Instance.Bar)?.ShowScreenshot(path, img);
            });
        }
        catch (Exception ex) { Log.Error("Bildschirmfoto zeigen", ex); }
    }

    /// <summary>Bild laden, ohne die Datei zu sperren (width 0 = volle Größe); null, wenn noch nicht lesbar.</summary>
    internal static BitmapSource? Load(string path, int width)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (fs.Length == 0) return null;
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0) b.DecodePixelWidth = width;
            b.StreamSource = fs;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }
}

/// <summary>Karte mit einem neuen Bildschirmfoto: Klick öffnet, Ziehen gibt die Datei weiter, dazu drei Knöpfe.</summary>
internal sealed class ScreenshotFlyout : FlyoutBase
{
    private readonly DispatcherTimer _away = new() { Interval = TimeSpan.FromSeconds(7) };
    private Point? _press;

    public ScreenshotFlyout(string path, BitmapSource image)
    {
        Title = "GlassBar Bildschirmfoto";
        SuppressClose = true; // eigene Zeit statt „Maus weg = zu“

        var picture = new Border
        {
            CornerRadius = new CornerRadius(6), Width = 240, Height = Math.Clamp(240.0 * image.PixelHeight / image.PixelWidth, 60, 180),
            Background = new ImageBrush(image) { Stretch = Stretch.Uniform }, Cursor = Cursors.Hand, ToolTip = L.T("Klicken zum Öffnen, ziehen zum Weitergeben"),
        };
        picture.MouseLeftButtonDown += (_, e) => _press = e.GetPosition(this);
        picture.MouseMove += (_, e) =>
        {
            if (_press is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - start;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _press = null;
            _away.Stop();
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            if (DragDrop.DoDragDrop(picture, data, DragDropEffects.Copy) != DragDropEffects.None) SafeClose();
            else _away.Start();
        };
        picture.MouseLeftButtonUp += (_, _) => { if (_press == null) return; _press = null; Do(() => Native.Launch(path)); };

        var buttons = new UniformGrid3(
            Button("\uE8C8", L.T("Kopieren"), () => { if (Screenshots.Load(path, 0) is { } full) System.Windows.Clipboard.SetImage(full); }),
            Button("\uE838", L.T("Im Ordner zeigen"), () => Native.Launch("explorer.exe", $"/select,\"{path}\"")),
            Button("\uE74D", L.T("In den Papierkorb"), () => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin)));
        Content = new StackPanel { Margin = new Thickness(10), Children = { picture, buttons } };

        MouseEnter += (_, _) => _away.Stop();
        MouseLeave += (_, _) => { _away.Interval = TimeSpan.FromSeconds(3); _away.Start(); };
        _away.Tick += (_, _) => { _away.Stop(); SafeClose(); };
        Loaded += (_, _) => _away.Start();
        Closed += (_, _) => _away.Stop();
    }

    private void Do(Action action)
    {
        try { action(); } catch (Exception ex) { Log.Error("Bildschirmfoto", ex); }
        SafeClose();
    }

    private Border Button(string glyph, string tip, Action action)
    {
        var b = new Border
        {
            Height = 32, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, ToolTip = tip,
            Child = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14, Foreground = Theme.Get("Fg"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.MouseEnter += (_, _) => b.Background = Theme.Get("Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => Do(action);
        return b;
    }

    /// <summary>Drei gleich breite Knöpfe nebeneinander.</summary>
    private sealed class UniformGrid3 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid3(params UIElement[] items) { Rows = 1; Margin = new Thickness(0, 8, 0, 0); foreach (var i in items) Children.Add(i); }
    }
}
