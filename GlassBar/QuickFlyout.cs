using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.Radios;
using static GlassBar.StartFlyout;

namespace GlassBar;

/// <summary>
/// Eigene Schnelleinstellungen über dem Dock (Einstellung „Schnelleinstellungen von GlassBar“): WLAN, Bluetooth, Ton und Energie
/// und mehr als Kacheln wie im Windows-Original, darunter die Regler. Unterseiten zum Verbinden und Auswählen.
/// </summary>
internal sealed class QuickFlyout : FlyoutBase
{
    private readonly StackPanel _main = new();
    private readonly Border _host = new() { Padding = new Thickness(24, 24, 24, 8), Width = 360 };
    private readonly Tile _wifi, _bluetooth, _flight, _power, _hotspot, _dark;
    private readonly Bar _brightness, _volume;
    private readonly List<UIElement> _pages = new();
    private readonly StackPanel _dots = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -20, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IntPtr _monitor;
    private bool _hasWifi = true, _busy, _open = true;
    private int _tick, _page;

    /// <param name="project">Öffnet das Projizieren-Menü.</param>
    public QuickFlyout(IntPtr monitor, Action project)
    {
        _monitor = monitor;
        Title = "GlassBar Quick";
        _wifi = new Tile("\uE701", L.T("WLAN"), ToggleWifi, () => { if (_hasWifi) WifiPage(); else Open("ms-settings:network"); });
        _bluetooth = new Tile("\uE702", L.T("Bluetooth"), () => Switch(RadioKind.Bluetooth, _bluetooth!), BluetoothPage);
        _flight = new Tile("\uE709", L.T("Flugzeugmodus"), ToggleFlight);
        _power = new Tile("\uEC4A", L.T("Energie"), PowerPage, PowerPage);
        _hotspot = new Tile("\uE88A", L.T("Mobiler Hotspot"), ToggleHotspot, () => Open("ms-settings:network-mobilehotspot"));
        _dark = new Tile("\uE771", L.T("Dunkles Design"), () => { WindowsTheme.Dark = !WindowsTheme.Dark; ReadDark(); });
        AddPage(_wifi, _bluetooth, _flight, _power,
            new Tile("\uE708", L.T("Nachtmodus"), () => Open("ms-settings:nightlight")),
            new Tile("\uE776", L.T("Barrierefreiheit"), () => Open("ms-settings:easeofaccess")),
            new Tile("\uEC15", L.T("Übertragen"), () => { Leave(); Native.WinKey('K'); }), // Windows lässt nur sein eigenes Fenster drahtlos verbinden
            new Tile("\uEBC6", L.T("Projizieren"), () => { Leave(); project(); }),
            _hotspot);
        AddPage(_dark,
            new Tile("\uE722", L.T("Bildschirmfoto"), () => Open("ms-screenclip:")),
            new Tile("\uEF3C", L.T("Farbe aufnehmen"), () => { Leave(); PickColor(); }),
            new Tile("\uE916", L.T("Fokus 25 Minuten"), () => { Leave(); StartTimer.Start(TimeSpan.FromMinutes(25)); }),
            new Tile("\uEA8F", L.T("Meldungen"), () => Open("ms-settings:notifications")));
        var tiles = new Grid { Background = Brushes.Transparent, Children = { _pages[0], _pages[1], _dots } };
        tiles.MouseWheel += (_, e) => { e.Handled = true; ShowPage(e.Delta < 0 ? 1 : 0); };
        ShowPage(0);

        _brightness = new Bar("\uE706", L.T("Helligkeit"), v => Throttle("b", () => Brightness.Set(_monitor, v, App.Config.QuickMonitorBrightness)));
        _volume = new Bar("\uE767", L.T("Lautstärke"), v => Throttle("v", () => Sound.SetMaster((float)v)), () => { Sound.ToggleMute(); ReadVolume(); }, SoundPage);
        _brightness.Root.Visibility = Visibility.Collapsed; // erst zeigen, wenn der Bildschirm geantwortet hat

        _main.Children.Add(tiles);
        _main.Children.Add(_brightness.Root);
        _main.Children.Add(_volume.Root);
        _main.Children.Add(Footer());

        _host.Child = _main;
        Content = _host;
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) => { _open = false; _timer.Stop(); };
        ReadVolume(); ReadDark(); ReadPower();
        ReadRadios();
        ReadHotspot();
        ReadBrightness();
        _timer.Start();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SuppressClose) { ModernMenu.CloseAll(); e.Handled = true; return; }
        if (e.Key == Key.Escape && _host.Child != _main) { Back(); e.Handled = true; return; }
        if (e.Key is Key.PageDown or Key.PageUp && _host.Child == _main) { ShowPage(e.Key == Key.PageDown ? 1 : 0); e.Handled = true; return; }
        base.OnPreviewKeyDown(e);
    }

    // ---------- Zustand lesen ----------
    private void Tick()
    {
        if (_host.Child != _main) return;
        ReadVolume();
        if (++_tick % 3 == 0) ReadRadios();
    }

    private void ReadVolume()
    {
        var v = Sound.Master;
        _volume.Root.Visibility = v == null ? Visibility.Collapsed : Visibility.Visible;
        bool muted = v?.Muted == true;
        _volume.Set(v?.Volume ?? 0, muted ? "\uE74F" : "\uE767");
    }

    private void ReadDark() => _dark.Set(WindowsTheme.Dark);

    private void ReadPower()
    {
        try { _power.Set(false, PowerModes.All().FirstOrDefault(m => m.Active)?.Name ?? ""); }
        catch (Exception ex) { Log.Error("Energiemodus lesen", ex); }
    }

    private async void ReadRadios()
    {
        if (_busy) return;
        var wifi = await Radios.GetAsync(RadioKind.WiFi);
        var bt = await Radios.GetAsync(RadioKind.Bluetooth);
        var (ssid, cable) = await Task.Run(() => (Radios.Connection(true), Radios.Connection(false)));
        if (!_open || _busy) return;

        _hasWifi = wifi != null;
        _flight.Set((wifi != null || bt != null) && wifi?.State != RadioState.On && bt?.State != RadioState.On);
        if (wifi == null) _wifi.Set(cable != null, cable != null ? L.T("Netzwerk") : L.T("Nicht verbunden"), "\uE839");
        else _wifi.Set(wifi.State == RadioState.On, wifi.State == RadioState.On ? ssid ?? L.T("Nicht verbunden") : null);

        if (bt?.State != RadioState.On) { _bluetooth.Set(false); return; }
        var devices = await Radios.PairedAsync();
        if (!_open || _busy) return;
        var connected = devices.Where(d => d.Connected).ToList();
        _bluetooth.Set(true, connected.Count == 0 ? null : connected.Count == 1 ? connected[0].Name : L.F("{0} Geräte", connected.Count));
    }

    private async void ReadBrightness()
    {
        var b = await Task.Run(() => Brightness.Get(_monitor, App.Config.QuickMonitorBrightness));
        if (b is not { } v || !_open) return;
        _brightness.Set(v);
        _brightness.Root.Visibility = Visibility.Visible;
    }

    // ---------- Schalten ----------
    private void ToggleWifi() { if (_hasWifi) Switch(RadioKind.WiFi, _wifi); else Open("ms-settings:network"); }

    private async void Switch(RadioKind kind, Tile tile)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var r = await Radios.GetAsync(kind);
            if (r == null) return;
            bool on = r.State != RadioState.On;
            tile.Set(on);
            if (await Radios.SetAsync(kind, on)) await Task.Delay(500);
        }
        finally { _busy = false; }
        ReadRadios();
    }

    // Was vor dem Flugzeugmodus an war (Windows gibt seinen eigenen Schalter nicht frei, darum die Funkgeräte einzeln)
    private static readonly HashSet<RadioKind> BeforeFlight = new();

    private async void ToggleFlight()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var kinds = new[] { RadioKind.WiFi, RadioKind.Bluetooth };
            var on = new List<RadioKind>();
            foreach (var k in kinds) if ((await Radios.GetAsync(k))?.State == RadioState.On) on.Add(k);
            _flight.Set(on.Count > 0);
            if (on.Count > 0)
            {
                BeforeFlight.Clear();
                foreach (var k in on) { BeforeFlight.Add(k); await Radios.SetAsync(k, false); }
            }
            else foreach (var k in BeforeFlight.Count > 0 ? BeforeFlight.ToArray() : kinds) await Radios.SetAsync(k, true);
            await Task.Delay(500);
        }
        finally { _busy = false; }
        ReadRadios();
    }

    private async void ReadHotspot()
    {
        bool on = await Task.Run(() => Radios.HotspotOn);
        if (_open) _hotspot.Set(on);
    }

    private async void ToggleHotspot()
    {
        _hotspot.Set(!_hotspot.On);
        // Ohne Internetverbindung oder WLAN geht es nicht: dort sagt die Windows-Seite, was fehlt
        if (!await Radios.ToggleHotspotAsync()) { if (_open) Open("ms-settings:network-mobilehotspot"); return; }
        ReadHotspot();
    }

    private void AddPage(params Tile[] tiles)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Rows = 3, Margin = new Thickness(-6, 0, -6, 0) };
        foreach (var t in tiles) g.Children.Add(t.Root);
        int page = _pages.Count;
        _pages.Add(g);
        var dot = new Border { Width = 16, Height = 14, Background = Brushes.Transparent, ToolTip = L.F("Seite {0}", page + 1),
            Child = new System.Windows.Shapes.Ellipse { Width = 5, Height = 5 } };
        dot.MouseLeftButtonUp += (_, _) => ShowPage(page);
        _dots.Children.Add(dot);
    }

    private void ShowPage(int page)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Hidden; // versteckt behält den Platz: das Fenster springt nicht
            var e = (System.Windows.Shapes.Ellipse)((Border)_dots.Children[i]).Child;
            e.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, i == page ? "Fg" : "FgDim");
        }
    }

    private readonly Dictionary<string, Action> _pending = new();
    /// <summary>Beim Ziehen nur den jeweils letzten Wert setzen – Monitore brauchen für jeden etwa 50 ms.</summary>
    private void Throttle(string key, Action set)
    {
        lock (_pending)
        {
            bool running = _pending.ContainsKey(key);
            _pending[key] = set;
            if (running) return;
        }
        Task.Run(() =>
        {
            Action? last = null;
            while (true)
            {
                Action next;
                lock (_pending)
                {
                    next = _pending[key];
                    if (next == last) { _pending.Remove(key); return; }
                }
                try { next(); } catch (Exception ex) { Log.Error("Schnelleinstellungen", ex); }
                last = next;
            }
        });
    }

    private void Leave() => SafeClose();
    private void Open(string uri) { Leave(); Native.Launch(uri); }

    internal static void PickColor()
    {
        // kurz warten, bis das Fenster wirklich weg ist – sonst wäre es mit auf dem Bild
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            ColorPicker.Start(hex =>
            {
                try { Clipboard.SetText(hex); } catch (Exception ex) { Log.Error("Farbe kopieren", ex); return; }
                App.Instance.Bar?.ShowNotice(L.F("{0} kopiert", hex), 4);
            });
        };
        t.Start();
    }

    // ---------- Unterseiten ----------
    private void Back()
    {
        _page++;
        _host.Child = _main;
        ReadVolume(); ReadPower(); ReadRadios();
        Focus();
    }

    /// <summary>Leere Unterseite mit Zurück-Knopf und Überschrift; gibt die Fläche für den Inhalt zurück.</summary>
    private StackPanel Page(string title, string? settings, out int page)
    {
        page = ++_page;
        var list = new StackPanel();
        var back = IconButton("\uE72B", L.T("Zurück"), Back);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { back } };
        if (settings != null)
        {
            var more = IconButton("\uE713", L.T("Windows-Einstellungen"), () => Open(settings));
            DockPanel.SetDock(more, Dock.Right);
            head.Children.Add(more);
        }
        var t = Label(title, 15, "Fg"); t.FontWeight = FontWeights.SemiBold; t.Margin = new Thickness(8, 0, 0, 0);
        head.Children.Add(t);
        _host.Child = new StackPanel { Children = { head, new ScrollViewer { MaxHeight = 380, MinHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Content = list } } };
        return list;
    }

    private bool Shown(int page) => _open && page == _page;

    private static void Message(Panel list, string text)
    {
        var t = Label(text, 13, "FgSub"); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(10, 8, 10, 8);
        list.Children.Add(t);
    }

    private static Border Row(string glyph, string name, string sub, bool active, Action? click)
    {
        var g = Glyph(glyph, 16); g.Width = 24; g.TextAlignment = TextAlignment.Center; g.Margin = new Thickness(8, 0, 12, 0);
        if (active) g.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Label(name, 13, "Fg") } };
        if (sub.Length > 0) text.Children.Add(Label(sub, 11, "FgSub"));
        var b = Clickable(new DockPanel { Children = { g, text } }, name, click ?? (() => { }));
        b.Height = 46;
        return b;
    }

    private async void WifiPage()
    {
        var list = Page(L.T("WLAN"), "ms-settings:network-wifi", out int page);
        Message(list, L.T("Netze werden gesucht …"));
        _ = Task.Run(Wlan.Scan);
        // Erst die bekannten Netze zeigen, dann das Ergebnis der Suche nachreichen
        foreach (int wait in new[] { 0, 3500 })
        {
            await Task.Delay(wait);
            var radio = await Radios.GetAsync(RadioKind.WiFi);
            var (nets, problem) = await Task.Run(Wlan.List);
            if (!Shown(page)) return;
            // gerade wird ein Kennwort eingetippt: nicht umbauen
            if (list.Children.OfType<Border>().Any(b => b.Tag is "entry")) return;
            list.Children.Clear();
            if (radio?.State != RadioState.On) { Message(list, L.T("WLAN ist ausgeschaltet.")); return; }
            if (problem == Wlan.Problem.LocationOff)
            {
                Message(list, L.T("Windows zeigt die Netze nur Programmen, die den Standort abfragen dürfen."));
                list.Children.Add(Row("\uE819", L.T("Standort-Einstellungen öffnen"), "", false, () => Open("ms-settings:privacy-location")));
                return;
            }
            if (nets.Count == 0) Message(list, wait == 0 ? L.T("Netze werden gesucht …") : L.T("Keine Netze gefunden."));
            foreach (var n in nets) list.Children.Add(WifiRow(list, n, page));
        }
    }

    internal static string SignalGlyph(int quality) => quality switch { >= 75 => "\uE701", >= 50 => "\uE874", >= 25 => "\uE873", _ => "\uE872" };

    private Border WifiRow(StackPanel list, Wlan.Network n, int page)
    {
        string sub = n.Connected ? L.T("Verbunden – Klick trennt") : n.Known ? L.T("Gespeichert") : n.Secured ? L.T("Gesichert") : L.T("Offen");
        Border row = null!;
        row = Row(SignalGlyph(n.Signal), n.Ssid, sub, n.Connected, async () =>
        {
            if (n.Connected) { await Task.Run(Wlan.Disconnect); await Task.Delay(700); if (Shown(page)) WifiPage(); return; }
            if (n.NeedsWindows) { Open("ms-settings:network-wifi"); return; }
            foreach (var old in list.Children.OfType<Border>().Where(b => b.Tag is "entry").ToList()) list.Children.Remove(old);
            if (n.NeedsPassword) list.Children.Insert(list.Children.IndexOf(row) + 1, PasswordEntry(list, n, page));
            else Join(list, n, null, page);
        });
        return row;
    }

    private Border PasswordEntry(StackPanel list, Wlan.Network n, int page)
    {
        var box = new PasswordBox { FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(ForegroundProperty, "Fg");
        box.SetResourceReference(PasswordBox.CaretBrushProperty, "Fg");
        System.Windows.Automation.AutomationProperties.SetName(box, L.T("Kennwort"));
        void Go() { if (box.Password.Length >= 8) Join(list, n, box.Password, page); }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(); } };
        var ok = IconButton("\uE72A", L.T("Verbinden"), Go);
        DockPanel.SetDock(ok, Dock.Right);
        var hint = Label(L.T("Kennwort"), 13, "FgDim"); hint.IsHitTestVisible = false; hint.Margin = new Thickness(13, 0, 0, 0);
        box.PasswordChanged += (_, _) => hint.Visibility = box.Password.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        var b = new Border { Tag = "entry", Height = 40, CornerRadius = new CornerRadius(8), Margin = new Thickness(8, 2, 8, 6), Child = new DockPanel { Children = { ok, new Grid { Children = { hint, box } } } } };
        b.SetResourceReference(Border.BackgroundProperty, "Field");
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => box.Focus());
        return b;
    }

    private async void Join(StackPanel list, Wlan.Network n, string? password, int page)
    {
        list.Children.Clear();
        Message(list, L.F("Verbindung mit „{0}“ …", n.Ssid));
        bool ok = await Task.Run(() => Wlan.Connect(n, password));
        if (!Shown(page)) return;
        if (ok) { Back(); return; }
        list.Children.Clear();
        Message(list, password == null ? L.F("„{0}“ ließ sich nicht verbinden.", n.Ssid) : L.F("„{0}“ ließ sich nicht verbinden. Stimmt das Kennwort?", n.Ssid));
        list.Children.Add(Row("\uE72C", L.T("Zurück zu den Netzen"), "", false, WifiPage));
    }

    private async void BluetoothPage()
    {
        var list = Page(L.T("Bluetooth"), "ms-settings:bluetooth", out int page);
        var radio = await Radios.GetAsync(RadioKind.Bluetooth);
        if (!Shown(page)) return;
        if (radio?.State != RadioState.On) { Message(list, radio == null ? L.T("Dieser PC hat kein Bluetooth.") : L.T("Bluetooth ist ausgeschaltet.")); return; }
        var devices = await Radios.PairedAsync();
        var audio = await Task.Run(Radios.AudioContainers);
        if (!Shown(page)) return;
        if (devices.Count == 0) Message(list, L.T("Noch keine Geräte gekoppelt."));
        foreach (var d in devices)
        {
            bool can = d.Container != Guid.Empty && audio.Contains(d.Container);
            string state = d.Connected ? L.T("Verbunden") : L.T("Nicht verbunden");
            list.Children.Add(Row(can ? "\uE7F6" : "\uE702", d.Name, can ? state + " – " + (d.Connected ? L.T("Klick trennt") : L.T("Klick verbindet")) : state, d.Connected, !can ? null : async () =>
            {
                if (!Shown(page)) return;
                list.Children.Clear();
                Message(list, d.Connected ? L.F("„{0}“ wird getrennt …", d.Name) : L.F("Verbindung mit „{0}“ …", d.Name));
                await Task.Run(() => Radios.ConnectAudio(d.Container, !d.Connected));
                for (int i = 0; i < 12 && Shown(page); i++)
                {
                    await Task.Delay(700);
                    if ((await Radios.PairedAsync()).FirstOrDefault(x => x.Name == d.Name)?.Connected != d.Connected) break;
                }
                if (Shown(page)) BluetoothPage();
            }));
        }
        list.Children.Add(Row("\uE710", L.T("Gerät hinzufügen"), "", false, () => Open("ms-settings:bluetooth")));
    }

    private async void SoundPage()
    {
        var list = Page(L.T("Ton"), "ms-settings:sound", out int page);
        var (outputs, apps) = await Task.Run(() => (Sound.Outputs(), Sound.Apps()));
        if (!Shown(page)) return;
        list.Children.Add(Section(L.T("Ausgabe")));
        if (outputs.Count == 0) Message(list, L.T("Kein Ausgabegerät"));
        foreach (var o in outputs)
            list.Children.Add(Row(o.Default ? "\uE73E" : "\uE7F5", o.Name, "", o.Default, async () =>
            {
                await Task.Run(() => { try { Sound.SetOutput(o.Id); } catch (Exception ex) { Log.Error("Ausgabegerät wechseln", ex); } });
                if (Shown(page)) SoundPage();
            }));
        if (apps.Count == 0) return;
        list.Children.Add(Section(L.T("Programme")));
        foreach (var a in apps)
        {
            var name = Label(a.Name, 12, "Fg"); name.Margin = new Thickness(6, 4, 0, 0);
            list.Children.Add(name);
            // Symbol schaltet stumm, der Regler wieder laut
            bool muted = a.Muted;
            double level = a.Volume;
            Bar bar = null!;
            bar = new Bar("\uE767", a.Name,
                v => { level = v; muted = false; bar.Set(v, SoundWatch.Glyph((float)v, false)); Throttle("a" + a.Name, () => Sound.SetApp(a, (float)v)); },
                () => { muted = !muted; bar.Set(level, SoundWatch.Glyph((float)level, muted)); bool m = muted; Throttle("a" + a.Name, () => Sound.MuteApp(a, m)); }, wheel: false); // das Mausrad blättert hier in der Liste
            bar.Set(level, SoundWatch.Glyph(a.Volume, muted));
            list.Children.Add(bar.Root);
        }
    }

    private void PowerPage()
    {
        var list = Page(L.T("Energie"), "ms-settings:powersleep", out _);
        foreach (var m in PowerModes.All())
            list.Children.Add(Row(m.Active ? "\uE73E" : "\uEC4A", m.Name, "", m.Active, () => { PowerModes.Set(m); PowerPage(); }));
    }

    // ---------- Fußzeile ----------
    private UIElement Footer()
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            IconButton("\uE713", L.T("Windows-Einstellungen"), () => Open("ms-settings:")),
        } };
        DockPanel.SetDock(right, Dock.Right);
        var p = System.Windows.Forms.SystemInformation.PowerStatus;
        string battery = "";
        if (!p.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) && p.BatteryLifePercent <= 1)
        {
            battery = $"{Math.Round(p.BatteryLifePercent * 100)} %";
            if (p.BatteryLifeRemaining > 0) battery += L.F(" · noch {0}", $"{p.BatteryLifeRemaining / 3600}:{p.BatteryLifeRemaining / 60 % 60:00} h");
        }
        var left = Label(battery, 12, "FgSub"); left.Margin = new Thickness(6, 0, 0, 0);
        // Trennlinie über die ganze Breite wie im Original
        var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(-24, 12, -24, 0), Padding = new Thickness(18, 6, 18, 0), Child = new DockPanel { Height = 40, Children = { right, left } } };
        bar.SetResourceReference(Border.BorderBrushProperty, "Field");
        return bar;
    }

    // ---------- Bausteine ----------
    private static TextBlock Section(string text)
    {
        var t = Label(text, 12, "FgSub"); t.FontWeight = FontWeights.SemiBold; t.Margin = new Thickness(6, 6, 0, 4);
        return t;
    }

    /// <summary>Fläche, die sich mit Maus und Tastatur (Tab, Eingabe, Leertaste) bedienen lässt.</summary>
    private static Border Clickable(UIElement content, string name, Action click)
    {
        var b = new Border { CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = content, Focusable = true };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.MouseEnter += (_, _) => b.Background = Theme.Get("Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        OnClick(b, click);
        return b;
    }

    private static void OnClick(FrameworkElement b, Action click)
    {
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        b.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space && e.OriginalSource == b) { e.Handled = true; click(); } };
    }

    private static Border IconButton(string glyph, string name, Action click)
    {
        var b = Clickable(Glyph(glyph, 16), name, click);
        b.Width = b.Height = 40; b.ToolTip = name;
        return b;
    }

    /// <summary>
    /// Kachel wie im Windows-Original: Knopf mit Symbol, Beschriftung darunter, eingeschaltet in Akzentfarbe.
    /// Mit Unterseite ist der Knopf geteilt – links schalten, rechts der Pfeil.
    /// </summary>
    private sealed class Tile
    {
        public readonly StackPanel Root;
        public bool On { get; private set; }
        private readonly Border _button;
        private readonly TextBlock _icon, _label;
        private readonly TextBlock? _arrow;
        private readonly Border? _split;
        private readonly string _glyph, _title;

        public Tile(string glyph, string title, Action toggle, Action? open = null)
        {
            _glyph = glyph; _title = title;
            _icon = Glyph(glyph, 16);
            var grid = new Grid();
            var left = Part(_icon, title, toggle, open == null ? new CornerRadius(6) : new CornerRadius(6, 0, 0, 6));
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(left);
            if (open != null)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                _arrow = Glyph("\uE76C", 11);
                var right = Part(_arrow, L.F("{0}: mehr", title), open, new CornerRadius(0, 6, 6, 0));
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
                _split = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false };
                grid.Children.Add(_split);
            }
            _button = new Border { Height = 48, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = grid };
            _button.SetResourceReference(Border.BorderBrushProperty, "Field");
            _label = Label(title, 12, "Fg");
            _label.TextAlignment = TextAlignment.Center; _label.TextWrapping = TextWrapping.Wrap; _label.Height = 34; _label.Margin = new Thickness(0, 6, 0, 0);
            Root = new StackPanel { Margin = new Thickness(6, 0, 6, 4), Children = { _button, _label } };
            Set(false);
        }

        private Border Part(TextBlock content, string name, Action click, CornerRadius corners)
        {
            var b = new Border { Background = Brushes.Transparent, CornerRadius = corners, Child = content, Focusable = true, ToolTip = name };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            b.MouseEnter += (_, _) => b.Background = Theme.Get("Hover");
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            OnClick(b, click);
            return b;
        }

        /// <param name="label">Beschriftung statt des Namens, z. B. das verbundene Netz.</param>
        public void Set(bool on, string? label = null, string? glyph = null)
        {
            On = on;
            _label.Text = string.IsNullOrEmpty(label) ? _title : label;
            _icon.Text = glyph ?? _glyph;
            _button.SetResourceReference(Border.BackgroundProperty, on ? "Accent" : "Field");
            foreach (var t in new[] { _icon, _arrow })
                if (t == null) continue;
                else if (on) t.Foreground = Brushes.Black;
                else t.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            if (_split == null) return;
            if (on) _split.Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)); else _split.SetResourceReference(Border.BackgroundProperty, "Field");
        }
    }

    /// <summary>Regler wie im Original: Symbol, schmale Linie mit rundem Griff, optional ein Pfeil zur Unterseite. Ziehen, Mausrad oder Pfeiltasten.</summary>
    private sealed class Bar
    {
        private const double Knob = 20;
        public readonly DockPanel Root;
        private readonly Grid _track;
        private readonly Border _fill, _knob;
        private readonly TextBlock _icon;
        private readonly Action<double> _set;
        private double _value;

        public Bar(string glyph, string name, Action<double> set, Action? icon = null, Action? open = null, bool wheel = true)
        {
            _set = set;
            var button = Clickable(_icon = Glyph(glyph, 16), icon == null ? name : L.F("{0}: stumm", name), icon ?? (() => { }));
            button.Width = button.Height = 36; button.Margin = new Thickness(-8, 0, 8, 0);
            if (icon == null) { button.IsHitTestVisible = false; button.Focusable = false; }

            var line = new Border { Height = 4, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center };
            line.SetResourceReference(Border.BackgroundProperty, "FgDim");
            _fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            _fill.SetResourceReference(Border.BackgroundProperty, "Accent");
            var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Border.BackgroundProperty, "Accent");
            _knob = new Border { Width = Knob, Height = Knob, CornerRadius = new CornerRadius(Knob / 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x45)), Child = dot };
            _track = new Grid { Height = 36, Background = Brushes.Transparent, Focusable = true, Children = { line, _fill, _knob } };
            System.Windows.Automation.AutomationProperties.SetName(_track, name);

            Root = new DockPanel { Margin = new Thickness(0, 4, 0, 4), Children = { button } };
            if (open != null)
            {
                var more = Clickable(Glyph("\uE76C", 11), L.F("{0}: mehr", name), open);
                more.Width = more.Height = 36; more.Margin = new Thickness(8, 0, -8, 0); more.ToolTip = L.T("Ausgabegerät und Programme");
                DockPanel.SetDock(more, Dock.Right);
                Root.Children.Add(more);
            }
            Root.Children.Add(_track);

            void Drag(MouseEventArgs e) => Change((e.GetPosition(_track).X - Knob / 2) / Math.Max(1, _track.ActualWidth - Knob));
            _track.SizeChanged += (_, _) => Draw();
            _track.MouseLeftButtonDown += (_, e) => { _track.CaptureMouse(); Drag(e); };
            _track.MouseMove += (_, e) => { if (_track.IsMouseCaptured) Drag(e); };
            _track.MouseLeftButtonUp += (_, _) => _track.ReleaseMouseCapture();
            if (wheel) Root.MouseWheel += (_, e) => { e.Handled = true; Change(_value + Math.Sign(e.Delta) * 0.02); };
            _track.KeyDown += (_, e) =>
            {
                double step = e.Key switch { Key.Right or Key.Up => 0.02, Key.Left or Key.Down => -0.02, _ => 0 };
                if (step == 0) return;
                e.Handled = true;
                Change(_value + step);
            };
        }

        private void Change(double v) { _value = Math.Clamp(Math.Round(v, 2), 0, 1); Draw(); _set(_value); }

        /// <summary>Wert von außen anzeigen (nicht, während gezogen wird).</summary>
        public void Set(double v, string? glyph = null)
        {
            if (glyph != null) _icon.Text = glyph;
            if (!_track.IsMouseCaptured) _value = v;
            Draw();
        }

        private void Draw()
        {
            double x = Math.Max(0, _track.ActualWidth - Knob) * _value;
            _fill.Width = x + Knob / 2;
            _knob.Margin = new Thickness(x, 0, 0, 0);
            _track.ToolTip = $"{Math.Round(_value * 100)} %";
        }
    }
}
