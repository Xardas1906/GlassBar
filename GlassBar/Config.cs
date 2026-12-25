using System.Text.Json;

namespace GlassBar;

public class Config
{
    /// <summary>
    /// %AppData%\GlassBar – oder der Ordner aus der Umgebungsvariablen GLASSBAR_DATA
    /// (für die Tests, damit sie nie die echten Einstellungen anfassen).
    /// </summary>
    public static string Folder { get; } =
        Environment.GetEnvironmentVariable("GLASSBAR_DATA") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassBar");
    private static string FilePath => Path.Combine(Folder, "config.json");

    // ---------- Inhalte (werden nicht im Einstellungsfenster geändert) ----------
    public List<string> Pinned { get; set; } = new();
    public string[]? PinnedTrayIcons { get; set; }
    /// <summary>
    /// Zustand der Windows-Taskleiste vor GlassBar (ABM_GETSTATE: 1 = automatisch ausblenden, 2 = immer oben),
    /// solange GlassBar sie versteckt; nach sauberem Beenden wieder leer. Steht hier noch ein Wert, endete GlassBar
    /// zuletzt unsauber, und die Taskleiste steht noch auf „automatisch ausblenden“ von GlassBar.
    /// </summary>
    public int? TaskbarStateBeforeGlassBar { get; set; }
    /// <summary>Schon einmal gefragt, ob „automatisch ausblenden“ der Windows-Taskleiste gewollt ist (siehe App.AskAboutAutoHide).</summary>
    public bool TaskbarAutoHideAsked { get; set; }
    /// <summary>Zuletzt gestartete Version – für „Was ist neu“ nach einem Update (siehe WhatsNew).</summary>
    public string? LastSeenVersion { get; set; }
    /// <summary>Windows-Auswahl „immer in der Taskleiste“ wurde einmal übernommen (siehe TrayRescue).</summary>
    public bool TrayPromotedImported { get; set; }
    /// <summary>
    /// Verknüpfungen im Windows-Ordner der Taskleisten-Pins, die GlassBar schon kennt (siehe WindowsPins). Nur neue
    /// werden ins Dock übernommen – was man im Dock gelöst hat, kommt so nicht zurück. null = noch nie angesehen.
    /// </summary>
    public List<string>? WindowsPinsSeen { get; set; }
    /// <summary>NVIDIA-Symbol holen: geplante Aufgabe ist eingerichtet und darf ausgelöst werden (siehe NvidiaTray).</summary>
    public bool NvidiaTrayFix { get; set; }
    /// <summary>
    /// Mit erhöhter Priorität starten: Autostart-Aufgabe „höher als normal“ und GlassBar selbst in den ersten
    /// zwei Minuten ebenso – nach dem Hochfahren kämpfen viele Programme um CPU und Festplatte.
    /// </summary>
    public bool FastStart { get; set; }

    /// <summary>Gruppen je Ordner ("&lt;desktop&gt;" oder Ordnerpfad).</summary>
    public Dictionary<string, List<FolderGroup>> FolderGroups { get; set; } = new();

    /// <summary>Ordner, in denen der Abschnitt „Weitere“ zugeklappt ist.</summary>
    public List<string> CollapsedRest { get; set; } = new();

    // ---------- Aussehen ----------
    /// <summary>Tönung des Dock-Glases (#RRGGBB).</summary>
    public string TintColor { get; set; } = "#181818";
    /// <summary>Deckkraft der Tönung im Dock, 0–100 % (dunkles Design; hell siehe DockOpacityLight).</summary>
    public double DockOpacity { get; set; } = 19;
    /// <summary>Deckkraft der Aufklapp-Fenster (Desktop, Vorschau), 0–100 % (dunkles Design).</summary>
    public double FlyoutOpacity { get; set; } = 19;
    /// <summary>Deckkraft der Kontextmenüs, 0–100 % (dunkles Design).</summary>
    public double MenuOpacity { get; set; } = 50;
    /// <summary>Dasselbe für das helle Design; null = noch nie eingestellt, dann wie im dunklen.</summary>
    public double? DockOpacityLight { get; set; }
    public double? FlyoutOpacityLight { get; set; }
    public double? MenuOpacityLight { get; set; }

    // Deckkraft für das gerade aktive Design (die Regler in den Einstellungen und alle Fenster nutzen diese)
    [System.Text.Json.Serialization.JsonIgnore]
    public double DockOpacityNow { get => GlassBar.Theme.IsLight ? DockOpacityLight ?? DockOpacity : DockOpacity; set { if (GlassBar.Theme.IsLight) DockOpacityLight = value; else DockOpacity = value; } }
    [System.Text.Json.Serialization.JsonIgnore]
    public double FlyoutOpacityNow { get => GlassBar.Theme.IsLight ? FlyoutOpacityLight ?? FlyoutOpacity : FlyoutOpacity; set { if (GlassBar.Theme.IsLight) FlyoutOpacityLight = value; else FlyoutOpacity = value; } }
    [System.Text.Json.Serialization.JsonIgnore]
    public double MenuOpacityNow { get => GlassBar.Theme.IsLight ? MenuOpacityLight ?? MenuOpacity : MenuOpacity; set { if (GlassBar.Theme.IsLight) MenuOpacityLight = value; else MenuOpacity = value; } }
    /// <summary>Icon-Größe im Dock in Pixeln.</summary>
    public double IconSize { get; set; } = 30;
    /// <summary>Abstand des Docks zum unteren Bildschirmrand.</summary>
    public double BottomMargin { get; set; } = 8;

    // ---------- Ausblenden ----------
    /// <summary>"Covered" = wenn ein Fenster darüber liegt, "FullScreen" = nur bei Vollbild, "Never" = nie.</summary>
    public string AutoHideMode { get; set; } = "Covered";
    public bool RevealAtEdge { get; set; } = true;
    /// <summary>Platz für das Dock freihalten: maximierte Fenster enden darüber (siehe ReservedSpace).</summary>
    public bool ReserveSpace { get; set; }
    /// <summary>Sprache der Oberfläche: "Auto" (wie Windows), "de" oder "en".</summary>
    public string Language { get; set; } = "Auto";
    /// <summary>Auch über Vollbild-Programmen (Spiele, Videos) am unteren Rand einblenden.</summary>
    public bool RevealOverFullScreen { get; set; }
    /// <summary>Bildschirme (Gerätename), auf denen das Dock fixiert ist und sich nicht ausblendet.</summary>
    public List<string> FixedScreens { get; set; } = new();
    /// <summary>Glaseffekt (Unschärfe) im Einstellungsfenster; aus = schlichter, leichter für schwache Grafikkarten.</summary>
    public bool SettingsGlass { get; set; } = true;
    /// <summary>Dock ausgeblendet: 1. Druck auf die Windows-Taste zeigt nur das Dock, 2. Druck das Startmenü.</summary>
    public bool WinKeyShowsDockFirst { get; set; } = true;
    /// <summary>Windows-Taste: zuerst Docks zeigen, wenn irgendein Dock ausgeblendet ist (sonst nur, wenn das Hauptdock ausgeblendet ist).</summary>
    public bool WinKeyAllDocks { get; set; } = true;
    /// <summary>Dock fährt beim Aus- und Einblenden nach unten aus dem Bild bzw. wieder herein.</summary>
    public bool SlideAnimation { get; set; } = true;
    /// <summary>Auf jedem Bildschirm ein Dock (sonst nur auf dem Hauptbildschirm).</summary>
    public bool DockOnAllScreens { get; set; } = true;
    /// <summary>Laufende Programme nur im Dock des Bildschirms, auf dem ihr Fenster offen ist.</summary>
    public bool AppsOnOwnScreen { get; set; } = true;
    /// <summary>Dauer der Animation beim Hereinfahren (ms); Rausfahren ist etwas schneller.</summary>
    public double SlideDurationMs { get; set; } = 280;
    /// <summary>Abstand von Desktop-Fenster, Vorschau usw. zum Dock (px).</summary>
    public double FlyoutGap { get; set; } = 10;

    // ---------- Elemente im Dock ----------
    public bool ShowStartButton { get; set; } = true;
    public bool ShowSearchButton { get; set; } = true;
    public bool ShowTaskViewButton { get; set; } = true;
    public bool ShowDesktopButton { get; set; } = true;
    /// <summary>Schmaler Knopf ganz rechts: alle Fenster minimieren / Desktop anzeigen (Win+D).</summary>
    public bool ShowPeekButton { get; set; } = true;
    /// <summary>Symbol des Desktop-Stapels: "Folder" (Windows-Ordner), ein Symbolname (Monitor, Folder2, Stack, Home, Star, Heart, Grid) oder "Custom".</summary>
    public string DesktopIcon { get; set; } = "Folder";
    /// <summary>Kachelfarbe für die Symbole des Desktop-Stapels (#RRGGBB, "Accent" oder "Glass").</summary>
    public string DesktopTileColor { get; set; } = "#3B82F6";
    /// <summary>Eigenes Bild für den Desktop-Stapel (Kopie in %AppData%\GlassBar).</summary>
    public string DesktopIconPath { get; set; } = "";
    /// <summary>Windows-Symbol für den Desktop-Stapel ("Datei,Index"), wenn DesktopIcon = "Sys".</summary>
    public string DesktopIconSource { get; set; } = "";
    public bool ShowTray { get; set; } = true;
    public bool ShowQuickSettings { get; set; } = true;
    /// <summary>Symbol neben dem Netzwerk, solange ein Programm Mikrofon oder Kamera benutzt.</summary>
    public bool ShowMicCamera { get; set; } = true;
    /// <summary>Auslastung des PCs im Dock, und welche Werte.</summary>
    public bool ShowSystemLoad { get; set; }
    public bool LoadCpu { get; set; } = true;
    public bool LoadMemory { get; set; } = true;
    public bool LoadDisk { get; set; } = true;
    public bool LoadNetwork { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowDate { get; set; } = true;
    public bool ShowSeconds { get; set; }
    public bool ShowRunningDots { get; set; } = true;
    /// <summary>Laufpunkte und Fortschrittsbalken in der Windows-Akzentfarbe statt weiß/grün.</summary>
    public bool UseAccentColor { get; set; }
    /// <summary>Tönung des Glases und Akzentfarbe aus dem Hintergrund statt aus TintColor.</summary>
    public bool WallpaperColors { get; set; }
    /// <summary>Dock-Symbole federn beim Drücken und hüpfen, bis das Programm da ist.</summary>
    public bool IconAnimations { get; set; } = true;
    /// <summary>In Vollbild-Programmen fängt GlassBar keine Tasten ab.</summary>
    public bool FreeKeysInFullScreen { get; set; } = true;
    /// <summary>Fortschritt des Titels im Dock, Klick springt.</summary>
    public bool MusicProgress { get; set; } = true;
    /// <summary>Kleine Klangwelle neben dem Titel.</summary>
    public bool MusicWave { get; set; } = true;
    /// <summary>Was gerade läuft (Cover, Titel, Tasten) im Dock.</summary>
    public bool ShowMusic { get; set; } = true;
    public bool ShowWeather { get; set; } = true;
    /// <summary>Stadt fürs Wetter; leer = aus dem Hintergrund „Still“ (Wallpaper Engine).</summary>
    public string WeatherCity { get; set; } = "";

    // ---------- Hintergrund ----------
    /// <summary>GlassBar zeigt den Hintergrund „Still“ selbst an (statt Wallpaper Engine).</summary>
    public bool ShowWallpaper { get; set; }
    /// <summary>Heutige Aufgaben im Hintergrund (mehrere mit ; trennen).</summary>
    public string WallpaperTasks { get; set; } = "";
    /// <summary>Wo die Musik erscheint: "Dock", "Wallpaper" oder "Both" (leer = wie früher InfoPlacement).</summary>
    public string MusicPlacement { get; set; } = "";
    /// <summary>Wo das Wetter erscheint: "Dock", "Wallpaper" oder "Both" (leer = wie früher InfoPlacement).</summary>
    public string WeatherPlacement { get; set; } = "";
    /// <summary>Alte gemeinsame Einstellung für Musik und Wetter; nur noch zum Übernehmen gelesen.</summary>
    public string InfoPlacement { get; set; } = "Dock";
    /// <summary>Bilder pro Sekunde des Hintergrunds (weniger = weniger Last).</summary>
    public double WallpaperFps { get; set; } = 30;
    /// <summary>Start-Knopf: "Tile" (blaue Kachel), "Glass" (Glas-Kachel), "Logo" (nur das Logo) oder "Custom" (eigenes Bild).</summary>
    public string StartIcon { get; set; } = "Tile";
    /// <summary>Eigenes Bild für den Start-Knopf (Kopie in %AppData%\GlassBar).</summary>
    public string StartIconPath { get; set; } = "";
    /// <summary>Farbe der Kachel: "Blue" (Verlauf wie Windows), "Accent" (Windows-Akzentfarbe) oder #RRGGBB.</summary>
    public string StartTileColor { get; set; } = "Blue";
    /// <summary>Logo: "Windows" (vier Quadrate), "Colorful" (bunt), "Outline" (Umriss), "Rounded" (abgerundet).</summary>
    public string StartLogoStyle { get; set; } = "Windows";
    /// <summary>Farbe des Logos: "White", "Black", "Accent" oder #RRGGBB.</summary>
    public string StartLogoColor { get; set; } = "White";
    /// <summary>Nativer Hintergrund auf Nebenbildschirmen: "Off", "Light" (nur Licht) oder "Clock" (Licht mit Uhr und Datum).</summary>
    public string WallpaperSecondary { get; set; } = "Clock";
    /// <summary>Pillen (Musik, Gebetszeiten, Wetter) auch auf den Nebenbildschirmen zeigen.</summary>
    public bool WallpaperSecondaryPills { get; set; }
    /// <summary>Was hinter Uhr und Pillen liegt: "Light" (Lichtfeld), "Image" (Windows-Hintergrundbild) oder "Solid" (einfarbig).</summary>
    /// <summary>Tempo und Stärke je Hintergrundeffekt in Prozent (100 = normal); fehlt ein Effekt, gilt 100.</summary>
    public Dictionary<string, double> EffectSpeed { get; set; } = new();
    public Dictionary<string, double> EffectIntensity { get; set; } = new();
    public static double Percent(Dictionary<string, double>? d, string effect, double min = 25, double max = 200) =>
        d != null && d.TryGetValue(effect, out var v) ? Math.Clamp(v, min, max) : 100;
    /// <summary>Tempo eines Effekts in Prozent (0 = steht still, bis 300 %).</summary>
    public double SpeedOf(string effect) => Percent(EffectSpeed, effect, 0, 300);
    /// <summary>Stärke eines Effekts in Prozent (25–200 %).</summary>
    public double IntensityOf(string effect) => Percent(EffectIntensity, effect);

    /// <summary>Farben je Effekt: "Palette" oder "Natural" (natürliche Farben, siehe EffectColors). Fehlt ein Effekt, gilt dessen Standard.</summary>
    public Dictionary<string, string> EffectColorSource { get; set; } = new();
    /// <summary>Altes Still-Tempo („Tempo des Hintergrundlichts“) schon in das Tempo je Effekt übernommen?</summary>
    public bool MotionMigrated { get; set; }
    /// <summary>Automatischer Wechsel der Effekte: "Off", "Interval" (alle WallpaperRotationMinutes reihum) oder "TimeOfDay".</summary>
    public string WallpaperRotation { get; set; } = "Off";
    public int WallpaperRotationMinutes { get; set; } = 30;
    /// <summary>Wann der Effekt zuletzt gewählt wurde – ab da läuft der Wechsel „nach Zeit“ reihum.</summary>
    public DateTime? WallpaperRotationSince { get; set; }
    public string WallpaperField { get; set; } = "Light"; // oder ein anderer Schlüssel aus Shaders.Effects, "Image", "Solid"
    /// <summary>Effekt auf den Nebenbildschirmen: "Same" (wie Hauptbildschirm, auch beim Wechsel) oder ein eigener.</summary>
    public string WallpaperSecondaryField { get; set; } = "Same";
    /// <summary>Hintergrund „Wetter“: "" = echtes Wetter, sonst feste Vorführung ("Rain", "Snow", "Fog", "Storm", "ClearNight"); "Real" = echtes Wetter.</summary>
    public string WeatherEffectPreview { get; set; } = "Real";

    // ---------- Aufklapp-Fenster ----------
    public bool HoverOpensFolders { get; set; } = true;
    public bool WindowPreviews { get; set; } = true;
    public double HoverDelayMs { get; set; } = 400;

    // ---------- Design ----------
    /// <summary>Dock, Aufklapp-Fenster und Menüs: "Dark", "Light" oder "Auto" (wie die Windows-Taskleiste).</summary>
    public string Theme { get; set; } = "Dark";

    // ---------- Tastatur und Maus ----------
    /// <summary>Win+1…9 öffnet das Programm an dieser Stelle im Dock (Umschalt: neue Instanz).</summary>
    public bool WinNumberKeys { get; set; } = true;
    /// <summary>Eigenes Startfenster statt des Windows-Startmenüs (Windows-Taste, Start- und Suchknopf).</summary>
    public bool OwnStartMenu { get; set; }
    /// <summary>Im Startfenster angeheftet; null = noch nie geändert, dann wie im Dock.</summary>
    public List<string>? StartPins { get; set; }
    /// <summary>Wie oft ein Programm aus dem Startfenster geöffnet wurde (ordnet die Suche).</summary>
    public Dictionary<string, int> StartUsage { get; set; } = new();
    /// <summary>Laufender Timer aus der Suche (Ende in UTC); übersteht so einen Neustart.</summary>
    public DateTime? TimerEnd { get; set; }
    public TimeSpan TimerLength { get; set; }
    /// <summary>Win+V zeigt den Zwischenablage-Verlauf von GlassBar statt des Windows-Fensters.</summary>
    public bool ClipboardHistory { get; set; }
    /// <summary>Win+A und Klick auf Netzwerk/Lautstärke: Schnelleinstellungen von GlassBar.</summary>
    public bool OwnQuickSettings { get; set; }
    /// <summary>In den Schnelleinstellungen auch die Helligkeit externer Monitore regeln.</summary>
    public bool QuickMonitorBrightness { get; set; }
    /// <summary>Win+N und Klick auf die Uhr: Benachrichtigungen und Kalender von GlassBar.</summary>
    public bool OwnCalendar { get; set; }
    /// <summary>Abonnierte Kalender (.ics) im Kalender von GlassBar.</summary>
    public List<CalendarFeed> Calendars { get; set; } = new();
    /// <summary>Neue Windows-Meldungen als Karte über dem Dock: Off, Codes (nur Anmeldecodes) oder All.</summary>
    public string NotificationCards { get; set; } = "Off";
    /// <summary>Win+P: Projizieren-Menü von GlassBar.</summary>
    public bool OwnProjection { get; set; }
    /// <summary>Lautstärketasten zeigen die Anzeige von GlassBar statt der von Windows.</summary>
    public bool OwnVolumeDisplay { get; set; }
    /// <summary>Alt+Tab zeigt den Fensterwechsel von GlassBar.</summary>
    public bool OwnSwitcher { get; set; }
    /// <summary>Neue Bildschirmfotos kurz über dem Dock zeigen.</summary>
    public bool ShowScreenshots { get; set; }
    /// <summary>Mausrad über Musik/Schnelleinstellungen = Lautstärke, über einem Programm = zwischen seinen Fenstern wechseln.</summary>
    public bool WheelActions { get; set; } = true;

    // ---------- System ----------
    /// <summary>Einmal am Tag leise nach Updates suchen; ein neues Update erscheint im Rechtsklick-Menü des Docks.</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>ARGB-Wert aus Farbe und Deckkraft.</summary>
    public uint Tint(double opacityPercent)
    {
        uint rgb = 0x181818;
        try { rgb = Convert.ToUInt32(TintColor.TrimStart('#'), 16) & 0xFFFFFF; } catch { }
        uint a = (uint)Math.Clamp(Math.Round(opacityPercent / 100 * 255), 0, 255);
        return (a << 24) | rgb;
    }

    /// <summary>Alle Einstellungen auf Standard, Inhalte (angeheftet, Gruppen) bleiben.</summary>
    public void ResetAppearanceAndBehavior()
    {
        var d = new Config();
        foreach (var p in typeof(Config).GetProperties())
            if (p.CanWrite && !Attribute.IsDefined(p, typeof(System.Text.Json.Serialization.JsonIgnoreAttribute)) && p.Name is not (nameof(Pinned) or nameof(PinnedTrayIcons) or nameof(TrayPromotedImported) or nameof(WindowsPinsSeen) or nameof(NvidiaTrayFix) or nameof(FastStart) or nameof(TaskbarStateBeforeGlassBar) or nameof(TaskbarAutoHideAsked) or nameof(LastSeenVersion) or nameof(MotionMigrated) or nameof(FolderGroups) or nameof(StartPins) or nameof(StartUsage) or nameof(TimerEnd) or nameof(TimerLength) or nameof(CollapsedRest) or nameof(WallpaperTasks) or nameof(WeatherCity) or nameof(Calendars)))
                p.SetValue(this, p.GetValue(d));
        Normalize();
    }

    /// <summary>Fehlende neue Werte aus alten Einstellungen übernehmen.</summary>
    private void Normalize()
    {
        Calendars = Calendars?.Where(c => c?.Url is { Length: > 0 }).ToList() ?? new();
        if (string.IsNullOrEmpty(MusicPlacement)) MusicPlacement = string.IsNullOrEmpty(InfoPlacement) ? "Dock" : InfoPlacement;
        if (string.IsNullOrEmpty(WeatherPlacement)) WeatherPlacement = string.IsNullOrEmpty(InfoPlacement) ? "Dock" : InfoPlacement;
    }

    public static Config Load()
    {
        // kaputte Datei -> Sicherung (.bak); fehlt beides -> Standardwerte
        var c = SafeFile.Read(FilePath, json => JsonSerializer.Deserialize<Config>(json)) ?? new Config();
        c.Normalize();
        return c;
    }

    public void Save()
    {
        try { SafeFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { Log.Error("Einstellungen speichern", ex); }
    }
}

public class FolderGroup
{
    public string Name { get; set; } = "";
    public bool Collapsed { get; set; }
    public List<string> Items { get; set; } = new();
}
