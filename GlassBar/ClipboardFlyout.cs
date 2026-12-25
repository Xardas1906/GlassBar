using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using WinClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;

namespace GlassBar;

/// <summary>
/// Zwischenablage-Verlauf über dem Dock (Win+V, wenn eingeschaltet). Die Einträge kommen aus dem Verlauf von Windows;
/// GlassBar speichert selbst nichts. Tippen sucht; Klick oder Eingabetaste fügt in das Programm ein, das vorher vorne war;
/// Ziehen gibt den Eintrag an ein anderes Programm weiter.
/// </summary>
internal sealed class ClipboardFlyout : FlyoutBase
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private readonly IntPtr _target;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll;
    private readonly Border _clear;
    private sealed record Entry(Border Row, ClipboardHistoryItem Item, string Search);
    private readonly List<Entry> _items = new();
    private List<Entry> _shown = new(); // passend zur Suche
    private readonly TextBox _box;
    private readonly Border _searchBox;
    private readonly TextBlock _nothing;
    private System.Drawing.Point _mouse = System.Windows.Forms.Cursor.Position;
    private (Entry Entry, Point At)? _press;
    private int _selected = -1;

    /// <param name="target">Fenster, in das eingefügt wird (war beim Öffnen vorne).</param>
    public ClipboardFlyout(IntPtr target)
    {
        _target = target;
        Title = "GlassBar Zwischenablage";
        Width = 380;
        SizeToContent = SizeToContent.Height;

        _clear = Link(L.T("Alle löschen"), () =>
        {
            WinClipboard.ClearHistory(); // in Windows angeheftete Einträge bleiben
            _ = LoadAsync();
        });
        _clear.Visibility = Visibility.Collapsed;
        var head = new DockPanel { Margin = new Thickness(14, 12, 10, 8) };
        DockPanel.SetDock(_clear, Dock.Right);
        head.Children.Add(_clear);
        head.Children.Add(new TextBlock { Text = L.T("Zwischenablage"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Get("Fg"), VerticalAlignment = VerticalAlignment.Center });
        _box = new TextBox { FontSize = 13, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center };
        _box.SetResourceReference(ForegroundProperty, "Fg");
        _box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Fg");
        System.Windows.Automation.AutomationProperties.SetName(_box, L.T("Suche"));
        var hint = StartFlyout.Label(L.T("Tippen zum Suchen"), 13, "FgDim"); hint.IsHitTestVisible = false; hint.Margin = new Thickness(3, 0, 0, 0);
        var glass = StartFlyout.Glyph("\uE721", 13); glass.Margin = new Thickness(10, 0, 8, 0);
        _searchBox = new Border { Height = 34, CornerRadius = new CornerRadius(8), Margin = new Thickness(12, 0, 12, 8), Child = new DockPanel { Children = { glass, new Grid { Children = { hint, _box } } } }, Visibility = Visibility.Collapsed };
        _searchBox.SetResourceReference(Border.BackgroundProperty, "Field");
        _searchBox.MouseLeftButtonDown += (_, _) => _box.Focus();
        _box.TextChanged += (_, _) => { hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; Filter(); };
        _nothing = new TextBlock { Text = L.T("Nichts gefunden."), Foreground = Theme.Get("FgSub"), Margin = new Thickness(8, 4, 8, 8) };
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 460, Content = _rows, Margin = new Thickness(6, 0, 6, 8), Focusable = false };
        Content = new StackPanel { Children = { head, _searchBox, _scroll } };

        PreviewKeyDown += OnKey;
        Loaded += (_, _) => { CleanTemp(); _ = LoadAsync(); };
        Activated += (_, _) => _box.Focus();
    }

    /// <summary>Nur zeigen, was zur Suche passt.</summary>
    private void Filter(int select = 0)
    {
        if (_selected >= 0 && _selected < _shown.Count) _shown[_selected].Row.Background = Brushes.Transparent;
        _selected = -1;
        _scroll.MinHeight = _box.Text.Length == 0 || _items.Count == 0 ? 0 : Math.Max(_scroll.MinHeight, _scroll.ActualHeight); // sonst hüpft das Suchfeld beim Tippen
        _mouse = System.Windows.Forms.Cursor.Position;
        foreach (var e in _items) e.Row.Visibility = Matches(_box.Text, e.Search) ? Visibility.Visible : Visibility.Collapsed;
        _shown = _items.Where(e => e.Row.Visibility == Visibility.Visible).ToList();
        _rows.Children.Remove(_nothing);
        if (_shown.Count > 0) Select(Math.Clamp(select, 0, _shown.Count - 1));
        else if (_items.Count > 0) _rows.Children.Add(_nothing);
    }

    /// <summary>Kommt jedes getippte Wort im Eintrag vor? Groß/klein und Akzente zählen nicht.</summary>
    internal static bool Matches(string query, string folded) =>
        StartSearch.Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).All(folded.Contains);

    private async Task LoadAsync()
    {
        try
        {
            var r = await WinClipboard.GetHistoryItemsAsync();
            // Gleich nach dem Öffnen ist das Fenster manchmal noch nicht aktiv; Windows gibt den Verlauf nur dem aktiven Programm
            for (int i = 0; i < 5 && r.Status == ClipboardHistoryItemsResultStatus.AccessDenied; i++)
            {
                await Task.Delay(100);
                r = await WinClipboard.GetHistoryItemsAsync();
            }
            _rows.Children.Clear();
            _items.Clear();
            _shown.Clear();
            _scroll.MinHeight = 0;
            _selected = -1;
            _searchBox.Visibility = Visibility.Collapsed;
            _clear.Visibility = Visibility.Collapsed;
            if (r.Status == ClipboardHistoryItemsResultStatus.ClipboardHistoryDisabled)
            {
                Message(L.T("Der Zwischenablage-Verlauf ist in Windows ausgeschaltet."));
                _rows.Children.Add(Link(L.T("Windows-Einstellungen öffnen"), () => { Native.Launch("ms-settings:clipboard"); SafeClose(); }));
                return;
            }
            if (r.Status != ClipboardHistoryItemsResultStatus.Success) { Message(L.T("Windows gibt den Verlauf gerade nicht heraus.")); return; }

            foreach (var item in r.Items)
                if (await BuildAsync(item) is { } b) AddRow(item, b.View, b.Search);
            if (_items.Count == 0) Message(L.T("Noch nichts kopiert."));
            else { _clear.Visibility = _searchBox.Visibility = Visibility.Visible; if (IsActive) _box.Focus(); Filter(); } // sonst holt es Activated nach
        }
        catch (Exception ex)
        {
            Log.Error("Zwischenablage-Verlauf", ex);
            _rows.Children.Clear();
            Message(L.T("Windows gibt den Verlauf gerade nicht heraus."));
        }
    }

    private void Message(string text) => _rows.Children.Add(new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Get("FgSub"), Margin = new Thickness(8, 4, 8, 8),
    });

    /// <summary>Darstellung eines Eintrags: Text, Bild oder Dateinamen (null = nichts Zeigbares).</summary>
    private static async Task<(FrameworkElement View, string Search)?> BuildAsync(ClipboardHistoryItem item)
    {
        try
        {
            var c = item.Content;
            if (c.Contains(StandardDataFormats.Text))
            {
                string text = await c.GetTextAsync();
                string kind = text.TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase) ? " link url" : "";
                return (Text(Shorten(text)), StartSearch.Fold((text.Length > 20000 ? text[..20000] : text) + kind));
            }
            if (c.Contains(StandardDataFormats.Bitmap))
            {
                using var ras = await (await c.GetBitmapAsync()).OpenReadAsync();
                using var ms = new MemoryStream();
                await ras.AsStreamForRead().CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelHeight = 180;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return (new Image { Source = bmp, MaxHeight = 90, MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Left }, StartSearch.Fold(L.T("Bild Foto Bildschirmfoto Screenshot")));
            }
            if (c.Contains(StandardDataFormats.StorageItems))
            {
                string names = string.Join("\n", (await c.GetStorageItemsAsync()).Select(f => f.Name));
                return (Text(Shorten(names)), StartSearch.Fold(names + " " + L.T("Datei Ordner")));
            }
        }
        catch { }
        return null;
    }

    private static TextBlock Text(string s) => new()
    {
        Text = s, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 54,
        FontSize = 13, Foreground = Theme.Get("Fg"), VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Für die Liste kürzen: Leerzeilen raus, höchstens drei Zeilen und 300 Zeichen.</summary>
    internal static string Shorten(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(3);
        string s = string.Join("\n", lines);
        return s.Length > 300 ? s[..300] + "…" : s;
    }

    private void AddRow(ClipboardHistoryItem item, FrameworkElement content, string search)
    {
        var delete = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Opacity = 0,
            VerticalAlignment = VerticalAlignment.Top, ToolTip = L.T("Löschen"),
            Child = new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = 10, Foreground = Theme.Get("Fg"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var dock = new DockPanel();
        DockPanel.SetDock(delete, Dock.Right);
        dock.Children.Add(delete);
        dock.Children.Add(content);
        var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 6, 8), Margin = new Thickness(0, 0, 0, 2), MinHeight = 42, Background = Brushes.Transparent, Child = dock };
        var entry = new Entry(row, item, search);
        row.MouseEnter += (_, _) => delete.Opacity = 1;
        row.MouseLeftButtonDown += (_, e) => _press = (entry, e.GetPosition(this));
        // Nur bei echter Bewegung auswählen: Beim Suchen rutschen Einträge unter die ruhende Maus
        row.MouseMove += (_, e) =>
        {
            var at = System.Windows.Forms.Cursor.Position;
            if (at == _mouse) return;
            _mouse = at;
            Select(_shown.IndexOf(entry), scroll: false);
            if (_press is not { } p || p.Entry != entry || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - p.At;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _press = null;
            _ = DragAsync(entry);
        };
        row.MouseLeave += (_, _) => delete.Opacity = 0;
        delete.MouseLeftButtonDown += (_, e) => e.Handled = true;
        delete.MouseLeftButtonUp += (_, e) => { e.Handled = true; Delete(entry); };
        row.MouseLeftButtonUp += (_, _) => { if (_press?.Entry != entry) return; _press = null; _ = PasteAsync(item); };
        _items.Add(entry);
        _rows.Children.Add(row);
    }

    private void Select(int index, bool scroll = true)
    {
        if (index < 0 || index >= _shown.Count) return;
        if (_selected >= 0 && _selected < _shown.Count) _shown[_selected].Row.Background = Brushes.Transparent;
        _selected = index;
        _shown[index].Row.Background = Theme.Get("Hover");
        if (scroll) _shown[index].Row.BringIntoView();
    }

    private void Delete(Entry entry)
    {
        if (!WinClipboard.DeleteItemFromHistory(entry.Item)) return;
        int i = _shown.IndexOf(entry);
        _items.Remove(entry);
        _rows.Children.Remove(entry.Row);
        Filter(i);
        if (_items.Count > 0) return;
        _clear.Visibility = _searchBox.Visibility = Visibility.Collapsed;
        Message(L.T("Noch nichts kopiert."));
    }

    // ---------- Ziehen in andere Programme ----------
    private async Task DragAsync(Entry entry)
    {
        entry.Row.CaptureMouse(); // Loslassen auch dann bemerken, wenn die Maus das Fenster schon verlassen hat
        DataObject? data = null;
        try { data = await DataAsync(entry.Item); }
        catch (Exception ex) { Log.Error("Aus dem Verlauf ziehen", ex); }
        bool held = Mouse.LeftButton == MouseButtonState.Pressed && entry.Row.IsMouseCaptured;
        entry.Row.ReleaseMouseCapture();
        if (data == null || !held) return;
        SuppressClose = true;
        var done = DragDropEffects.None;
        try { done = DragDrop.DoDragDrop(entry.Row, data, DragDropEffects.Copy); }
        catch (Exception ex) { Log.Error("Aus dem Verlauf ziehen", ex); }
        SuppressClose = false;
        if (done != DragDropEffects.None) SafeClose();
        else if (IsVisible && !IsActive) Activate(); // sonst schlösse es sich beim nächsten Klick daneben nicht
    }

    private static readonly string TempFolder = Path.Combine(Path.GetTempPath(), "GlassBar-Zwischenablage");

    /// <summary>Bilder gehen als Datei weiter, damit auch Chats und Ordner sie annehmen.</summary>
    private static async Task<DataObject?> DataAsync(ClipboardHistoryItem item)
    {
        var c = item.Content;
        if (c.Contains(StandardDataFormats.Text))
        {
            var d = new DataObject();
            d.SetText(await c.GetTextAsync(), TextDataFormat.UnicodeText);
            return d;
        }
        if (c.Contains(StandardDataFormats.Bitmap))
        {
            using var ras = await (await c.GetBitmapAsync()).OpenReadAsync();
            using var ms = new MemoryStream();
            await ras.AsStreamForRead().CopyToAsync(ms);
            string file = Path.Combine(TempFolder, L.F("Bild {0}.png", $"{item.Timestamp.LocalDateTime:yyyy-MM-dd HH-mm-ss}"));
            await Task.Run(() =>
            {
                ms.Position = 0;
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                Directory.CreateDirectory(TempFolder);
                using var fs = File.Create(file);
                png.Save(fs);
            });
            return new DataObject(DataFormats.FileDrop, new[] { file });
        }
        if (c.Contains(StandardDataFormats.StorageItems))
        {
            var paths = (await c.GetStorageItemsAsync()).Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToArray();
            return paths.Length == 0 ? null : new DataObject(DataFormats.FileDrop, paths);
        }
        return null;
    }

    /// <summary>Weitergegebene Bilder vom Vortag aufräumen (das Zielprogramm hat sie längst übernommen).</summary>
    private static void CleanTemp() => Task.Run(() =>
    {
        try
        {
            if (!Directory.Exists(TempFolder)) return;
            foreach (var f in Directory.GetFiles(TempFolder, "*.png"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f);
        }
        catch { } // wird beim nächsten Mal nachgeholt
    });

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: Select(Math.Min(_selected + 1, _shown.Count - 1)); break;
            case Key.Up: Select(Math.Max(_selected - 1, 0)); break;
            case Key.Enter when _selected >= 0: _ = PasteAsync(_shown[_selected].Item); break;
            // Steht die Schreibmarke mitten im Suchwort, löscht Entf dort
            case Key.Delete when _selected >= 0 && _box.SelectionLength == 0 && _box.CaretIndex == _box.Text.Length: Delete(_shown[_selected]); break;
            default: return;
        }
        e.Handled = true;
    }

    private bool _pasting;

    /// <summary>Eintrag in die Zwischenablage legen, zurück zum vorherigen Programm und dort Strg+V senden.</summary>
    private async Task PasteAsync(ClipboardHistoryItem item)
    {
        if (_pasting) return;
        _pasting = true;
        try
        {
            if (WinClipboard.SetHistoryItemAsContent(item) != SetHistoryItemAsContentStatus.Success) { _pasting = false; return; }
            if (_target != IntPtr.Zero) SetForegroundWindow(_target); // solange GlassBar vorne ist, darf es das
            SafeClose();
            if (_target == IntPtr.Zero) return;
            // erst wenn das Programm wirklich vorne ist und keine Zusatztaste mehr gedrückt wird; sonst bliebe
            // der Eintrag nur in der Zwischenablage, statt in einem falschen Fenster zu landen
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(40);
                bool modifier = new[] { 0x5B, 0x5C, 0x10, 0x11, 0x12 }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0);
                if (GetForegroundWindow() != _target || modifier) continue;
                WinKeyHook.Send(0x11, up: false);
                WinKeyHook.Send(0x56, up: false);
                WinKeyHook.Send(0x56, up: true);
                WinKeyHook.Send(0x11, up: true);
                return;
            }
        }
        catch (Exception ex) { Log.Error("Aus dem Verlauf einfügen", ex); }
    }

    private static Border Link(string text, Action action)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 10, 5), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontSize = 12, Foreground = Theme.Get("Fg") },
        };
        b.MouseEnter += (_, _) => b.Background = Theme.Get("Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => action();
        return b;
    }
}
