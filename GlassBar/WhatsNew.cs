using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassBar;

/// <summary>
/// „Was ist neu“: Nach einem Update zeigt GlassBar beim ersten Start einmal die Neuerungen seit der zuletzt
/// gesehenen Version (Config.LastSeenVersion). Bei einer Neuinstallation nicht. Jederzeit erneut über
/// Einstellungen › System › „Was ist neu?“.
/// </summary>
internal static class WhatsNew
{
    private sealed record Note(string Version, string[] De, string[] En);

    /// <summary>Neueste zuerst. Kurz halten: das, was man sonst nicht entdeckt.</summary>
    private static readonly Note[] Notes =
    {
        new("1.7.3",
            new[]
            {
                "Lautstärkeanzeige: Sie erscheint jetzt auf dem Bildschirm, auf dem die Maus ist.",
                "Dock: Der Hinweis über dem Lautstärkesymbol ist wieder lesbar, und League of Legends zeigt sein richtiges Symbol.",
            },
            new[]
            {
                "Volume display: it now appears on the screen the mouse is on.",
                "Dock: the tooltip of the volume icon is readable again, and League of Legends shows its proper icon.",
            }),
        new("1.7.2",
            new[]
            {
                "Startmenü von GlassBar: Angeheftetes lässt sich mit der Maus in die gewünschte Reihenfolge ziehen. Im Rechtsklick-Menü gibt es dazu „Ganz nach vorn“.",
            },
            new[]
            {
                "GlassBar's Start menu: drag pinned items into the order you want. The right-click menu also offers “Move to front”.",
            }),
        new("1.7.1",
            new[]
            {
                "Startmenü, Schnelleinstellungen, Kalender und alle übrigen Aufklapp-Fenster sehen jetzt aus wie das Dock: derselbe Glanz und dieselbe Glaskante, überall mit gleichem Abstand.",
            },
            new[]
            {
                "The Start menu, quick settings, calendar and all other flyouts now look like the dock: the same sheen and the same glass edge, with the same gap everywhere.",
            }),
        new("1.7.0",
            new[]
            {
                "Start-Knopf › „Startmenü und Suche von GlassBar“: Die Windows-Taste öffnet auf Wunsch ein eigenes Startfenster über dem Dock. Es findet Programme, Spiele, Einstellungen und Dateien, rechnet und versteht z. B. „timer 10“ oder „yt lo-fi“.",
                "Aufklapp-Fenster: auf Wunsch eigene Schnelleinstellungen mit WLAN, Bluetooth, Ton und Helligkeit (Win+A), Kalender mit Benachrichtigungen (Win+N), Projizieren (Win+P), Lautstärkeanzeige und Fensterwechsel mit Alt+Tab (1–9 springt, Entf schließt). Jedes lässt sich einzeln einschalten.",
                "Dock: Das Lautstärkesymbol zeigt Pegel und stumm, und ein farbiges Symbol meldet, wenn ein Programm Mikrofon oder Kamera benutzt.",
                "Musik im Dock: Klangwelle und Fortschritt mit Springen, lange Titel laufen einmal durch, und bei mehreren Playern wechselt ein Knopf zwischen ihnen.",
                "Wetter: Ein Klick zeigt die nächsten Stunden und Tage.",
                "Dock-Inhalt › „Auslastung des PCs“: Prozessor, Arbeitsspeicher, Laufwerke und Netzwerk neben der Uhr; ein Klick zeigt Verlauf und die größten Verbraucher.",
                "Aufklapp-Fenster › „Neue Meldungen über dem Dock“: Meldungen erscheinen auf Wunsch als Karte, Anmeldecodes kopierst du mit einem Klick.",
                "Kalender: Termine aus Google, Outlook und anderen Kalendern über ihre iCal-Adresse.",
                "Dock: Symbole federn beim Drücken und hüpfen, bis das Programm da ist. Passen nicht alle Programme hinein, kommt ein „Mehr“-Knopf.",
                "Aussehen › „Farben vom Hintergrund“: Glas und Akzentfarbe richten sich auf Wunsch nach dem Hintergrund.",
                "Spiele: In Vollbild-Programmen gehen Alt+Tab, Lautstärke und die übrigen Tasten direkt an Windows und das Spiel (Tastatur und Maus, abschaltbar).",
                "Rechtsklick auf ein Programm im Dock: „Als Administrator ausführen“ und „Task beenden“.",
                "Aus der Vorschau ziehen: Ein Fensterbild im Dock lässt sich auf einen anderen Bildschirm ziehen, das Fenster zieht mit um.",
                "Ausblenden › „Platz für das Dock freihalten“: Maximierte Fenster enden über dem Dock.",
                "Tastatur und Maus › Win+V zeigt auf Wunsch den Zwischenablage-Verlauf mit Suche über dem Dock, und neue Bildschirmfotos erscheinen dort kurz zum Öffnen, Kopieren oder Weiterziehen.",
                "Updates mit Rückweg: Startet eine neue Version nicht, bietet GlassBar an, zur vorherigen zurückzukehren (ab dem nächsten Update).",
                "Hintergrund flüssiger: Die eingestellte Bildrate wird jetzt wirklich erreicht – von 60 Bildern kamen bisher nur 45 bis 50 an.",
                "Weniger Arbeitsspeicher und nur noch halb so viele Threads: Alle Bildschirme teilen sich ein Grafikgerät. Ist der Hintergrund verdeckt, gibt GlassBar Speicher des Grafiktreibers frei.",
            },
            new[]
            {
                "Start button › “GlassBar's Start menu and search”: the Windows key can open its own Start window above the dock. It finds apps, games, settings and files, calculates and understands e.g. “timer 10” or “yt lo-fi”.",
                "Flyouts: optional quick settings with Wi-Fi, Bluetooth, sound and brightness (Win+A), calendar with notifications (Win+N), project menu (Win+P), volume display and Alt+Tab window switcher (1–9 jumps, Delete closes). Each has its own switch.",
                "Dock: the volume icon shows level and mute, and a coloured icon tells you when an app uses the microphone or camera.",
                "Music in the dock: sound wave and progress with seeking, long titles scroll through once, and with several players a button switches between them.",
                "Weather: a click shows the next hours and days.",
                "Dock content › “PC load”: processor, memory, drives and network next to the clock; a click shows the history and what uses the most.",
                "Flyouts › “New notifications above the dock”: notifications can appear as a card, and login codes are copied with one click.",
                "Calendar: events from Google, Outlook and other calendars via their iCal address.",
                "Dock: icons spring when pressed and bounce until the app has opened. If not all apps fit, a “More” button appears.",
                "Appearance › “Colors from the wallpaper”: glass and accent color can follow the wallpaper.",
                "Games: in full-screen apps Alt+Tab, volume and the other keys go straight to Windows and the game (Keyboard and mouse, can be turned off).",
                "Right-click an app in the dock: “Run as administrator” and “End task”.",
                "Drag out of the preview: drag a window picture from the dock to another monitor and the window moves there.",
                "Hiding › “Reserve space for the dock”: maximized windows end above the dock.",
                "Keyboard and mouse › Win+V can show a searchable clipboard history above the dock, and new screenshots appear there briefly to open, copy or drag on.",
                "Updates with a way back: if a new version does not start, GlassBar offers to return to the previous one (from the next update on).",
                "Smoother wallpaper: the chosen frame rate is now really reached – of 60 frames only 45 to 50 used to arrive.",
                "Less memory and only half as many threads: all monitors share one graphics device. While the wallpaper is covered, GlassBar frees memory of the graphics driver.",
            }),
        new("1.6.7",
            new[]
            {
                "NVIDIA-Symbol: Unter Dock-Inhalt › Infobereich holt ein neuer Schalter das Symbol „NVIDIA Einstellungen“ zu GlassBar (einmalige Einrichtung mit Administratorrechten).",
                "Fehlende Symbole von Diensten (z. B. NVIDIA) werden jetzt erkannt und nachgeholt, wo das Programm es zulässt.",
                "System › „Mit hoher Priorität starten“: GlassBar bekommt nach dem Hochfahren in den ersten zwei Minuten Vorrang.",
            },
            new[]
            {
                "NVIDIA icon: a new switch under Dock items › Notification area brings the “NVIDIA Settings” icon to GlassBar (one-time setup with administrator rights).",
                "Missing icons of services (e.g. NVIDIA) are now detected and fetched again where the app allows it.",
                "System › “Start with high priority”: GlassBar gets priority for the first two minutes after startup.",
            }),
        new("1.6.6",
            new[]
            {
                "Ausgeblendete Symbole: Rechtsklick auf Chrome, Claude, 1Password und andere Chromium-Programme lässt das Fenster jetzt offen, solange ihr Menü offen ist.",
            },
            new[]
            {
                "Hidden icons: right-clicking Chrome, Claude, 1Password and other Chromium apps now keeps the window open while their menu is open.",
            }),
        new("1.6.5",
            new[]
            {
                "Startmenü › „An Taskleiste anheften“ heftet jetzt auch im Dock an – und „Von Taskleiste lösen“ löst es dort wieder.",
                "Namen wie in der Windows-Taskleiste: Angeheftete Programme heißen beim Drüberfahren „Explorer“ oder „Google Chrome“ statt „explorer.exe“ oder „chrome.exe“.",
            },
            new[]
            {
                "Start › “Pin to taskbar” now also pins to the dock – and “Unpin from taskbar” unpins it there again.",
                "Names like in the Windows taskbar: pinned apps show “File Explorer” or “Google Chrome” on hover instead of “explorer.exe” or “chrome.exe”.",
            }),
        new("1.6.4",
            new[]
            {
                "Keine Abstürze anderer Programme mehr beim Fortschrittsbalken (z. B. NVIDIA Profile Inspector): Die Windows-Schnittstelle dafür ist jetzt immer erreichbar, solange GlassBar läuft, und geht beim Beenden an Windows zurück.",
            },
            new[]
            {
                "No more crashes of other apps when they use the taskbar progress bar (e.g. NVIDIA Profile Inspector): the Windows interface for it is now always reachable while GlassBar runs, and is handed back to Windows on exit.",
            }),
        new("1.6.3",
            new[]
            {
                "NoMachine zeigt sein Symbol: Programme, deren Fenster zu keiner .exe gehört (nxplayer.bin), bekommen das Symbol ihres Fensters bzw. der gleichnamigen .exe – und lassen sich richtig anheften.",
            },
            new[]
            {
                "NoMachine shows its icon: apps whose window doesn't belong to an .exe (nxplayer.bin) get the icon of their window or of the .exe next to it – and can be pinned properly.",
            }),
        new("1.6.2",
            new[]
            {
                "Steam lässt sich anheften: Programme, deren Fenster ein Hilfsprozess zeigt (Steam: steamwebhelper.exe), werden jetzt als das eigentliche Programm erkannt – Anheften, Starten und Symbol passen.",
            },
            new[]
            {
                "Steam can be pinned: apps whose window belongs to a helper process (Steam: steamwebhelper.exe) are now recognized as the actual app – pinning, launching and the icon are right.",
            }),
        new("1.6.1",
            new[]
            {
                "Liedtext in der Musikkarte: Mit „Liedtext anzeigen: Karte“ stehen die Zeilen jetzt wirklich in der Karte.",
                "Timing in den Einstellungen: Unter Musik lässt sich der Liedtext des laufenden Lieds früher oder später stellen.",
                "Uhr & Wecker: Knopf zum Anordnen von Uhr und Pillen. Die wirkungslose Einstellung zum Startmenü ist entfernt.",
            },
            new[]
            {
                "Lyrics in the music card: with “Show lyrics: Card” the lines now really appear in the card.",
                "Timing in settings: under Music you can shift the lyrics of the current song earlier or later.",
                "Clock & alarm: button to arrange the clock and pills. The Start menu setting that had no effect is gone.",
            }),
        new("1.6.0",
            new[]
            {
                "Einstellungen neu geordnet: „Still“ gibt es nicht mehr als eigene Seite. Uhr & Wecker, Musik und Wetter haben je einen Abschnitt – für Dock und Desktop zusammen.",
                "Schrift, Größe und Karten stehen unter Aussehen, Tropfen auf dem Glas unter Hintergrund.",
                "Neue Seite „Pillen“ für Trinken, Pomodoro, Training, Klangwelten und Gebet. Die Suche findet alles an der neuen Stelle.",
            },
            new[]
            {
                "Settings reorganized: “Still” is no longer a page of its own. Clock & alarm, music and weather each have one section – for the dock and the desktop together.",
                "Font, size and cards are under Appearance, drops on the glass under Wallpaper.",
                "New “Pills” page for drinking, Pomodoro, workout, soundscapes and prayer. Search finds everything in its new place.",
            }),
        new("1.5.2",
            new[]
            {
                "Alles zum Hintergrund an einer Stelle: Palette, Albumcover-Färbung, Körnung, Qualität und die Maus-Einstellungen stehen jetzt unter Einstellungen › Hintergrund.",
                "Natürliche Farben: Wetter, Teich und Sternenhimmel zeigen echte Himmels-, Wasser- und Nachtfarben (umschaltbar auf die Palette).",
                "Nur noch ein Tempo-Regler je Effekt (0–300 %); die Vorschaubilder zeigen immer die aktuellen Farben. Lavalampe scharf und ruhig.",
            },
            new[]
            {
                "Everything about the background in one place: palette, album-cover tint, grain, quality and the mouse settings are now under Settings › Background.",
                "Natural colors: weather, pond and starry sky show real sky, water and night colors (switchable to the palette).",
                "Just one speed slider per effect (0–300 %); previews always show the current colors. Lava lamp sharp and calm.",
            }),
        new("1.5.1",
            new[]
            {
                "Regen neu: dünne Tropfen in mehreren Tiefen, so dicht wie es draußen gerade regnet – und Tropfen auf der Scheibe.",
                "Wetter zum Ausprobieren: Einstellungen › Hintergrund › Wetter › „Wetter zeigen“ (Regen, Schnee, Nebel, Gewitter, Sternennacht).",
                "Natürlicher Nachthimmel mit Milchstraße und Mond, ruhigeres Funkeln, weniger Schnee, Lavalampe ohne Ruckeln.",
            },
            new[]
            {
                "New rain: thin drops in several layers, as heavy as it is raining outside – plus drops on the glass.",
                "Weather to try out: Settings › Background › Weather › “Show weather” (rain, snow, fog, thunderstorm, starry night).",
                "Natural night sky with the Milky Way and moon, calmer twinkling, less snow, lava lamp without stutter.",
            }),
        new("1.5.0",
            new[]
            {
                "Acht neue Hintergründe: Sternenhimmel, Seide, Lavalampe, Teich, Glühwürmchen, Höhenlinien, Musik-Wellen und Wetter.",
                "„Wetter“ zeigt das echte Wetter der Wetter-Pille: Wolken, Regen, Schnee, Nebel, Gewitter, nachts Sterne.",
                "„Musik-Wellen“ tanzen mit Bass, Mitten und Höhen der Musik, die gerade läuft.",
            },
            new[]
            {
                "Eight new backgrounds: starry sky, silk, lava lamp, pond, fireflies, contour lines, music waves and weather.",
                "“Weather” shows the real weather from the weather pill: clouds, rain, snow, fog, thunderstorms, stars at night.",
                "“Music waves” move with the bass, mids and highs of whatever is playing.",
            }),
        new("1.4.5",
            new[]
            {
                "Diese Übersicht erscheint jetzt nach jedem Update (wieder öffnen: Einstellungen › System).",
                "Mittelklick auf die Musik-Pille im Hintergrund schaltet das Musikprogramm stumm – wie schon im Dock.",
                "Die Einstellungssuche findet auch die neuen Hintergründe, Effekt-Regler und Knöpfe.",
            },
            new[]
            {
                "This overview now appears after every update (open again: Settings › System).",
                "Middle-click on the music pill on the wallpaper mutes the music app – like in the dock.",
                "Settings search now also finds the new backgrounds, effect sliders and buttons.",
            }),
        new("1.4.4",
            new[] { "Mittelklick auf die Musik-Pille im Dock: Musikprogramm stumm / wieder laut.", "Zugeklappte Musik-Pille im Hintergrund: der Ring zeigt kurz die Lautstärke." },
            new[] { "Middle-click on the music pill in the dock: mute / unmute the music app.", "Collapsed music pill on the wallpaper: its ring briefly shows the volume." }),
        new("1.4.1",
            new[] { "Mausrad über der Musik regelt die Lautstärke des Musikprogramms (z. B. Spotify) statt der Systemlautstärke.", "Pillen auch auf Nebenbildschirmen (Einstellungen › Mehrere Bildschirme)." },
            new[] { "Mouse wheel over the music changes the music app's volume (e.g. Spotify) instead of the system volume.", "Pills on secondary screens too (Settings › Multiple monitors)." }),
        new("1.4.0",
            new[]
            {
                "Hintergrund: Tempo und Stärke je Effekt, automatischer Wechsel nach Zeit oder Tageszeit, Vorschaubilder.",
                "Deckkraft getrennt für helles und dunkles Design, Windows-Akzentfarbe für Laufpunkte.",
                "Einstellungen exportieren/importieren, Infobereich-Symbole per Ziehen sortieren, schnellerer Start.",
            },
            new[]
            {
                "Wallpaper: speed and strength per effect, automatic change by interval or time of day, preview images.",
                "Separate opacity for light and dark design, Windows accent color for running dots.",
                "Export/import settings, drag to sort notification icons, faster startup.",
            }),
    };

    private static Version Parse(string? v) => Version.TryParse(v, out var r) ? r : new Version(0, 0);

    /// <summary>Beim Start: nach einem Update einmal zeigen. <paramref name="configExisted"/> = gab es schon Einstellungen?</summary>
    public static void ShowIfUpdated(bool configExisted)
    {
        string current = Updater.Current.ToString(3);
        string? last = App.Config.LastSeenVersion;
        if (last == current) return;
        App.Config.LastSeenVersion = current;
        App.Config.Save();
        if (!configExisted) return;                       // Neuinstallation: nichts zeigen
        // Update von einer Version ohne diese Übersicht: nur die Neuerungen der aktuellen Version

        var notes = last == null
            ? Notes.Where(n => n.Version == current).ToList()
            : Notes.Where(n => Parse(n.Version) > Parse(last) && Parse(n.Version) <= Parse(current)).ToList();
        if (notes.Count > 0) Show(notes);
    }

    /// <summary>Neuerungen der letzten Versionen zeigen (Einstellungen › System).</summary>
    public static void ShowRecent() => Show(Notes.Take(3).ToList());

    private static void Show(List<Note> notes)
    {
        var w = new Window
        {
            Title = L.T("Neu in GlassBar"), Width = 480, SizeToContent = SizeToContent.Height, MaxHeight = 640,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = true, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 13,
        };
        Native.KeepRounded(w, () => 8);
        var sub = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));

        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        body.Children.Add(new TextBlock
        {
            Text = L.F("Neu in GlassBar {0}", notes[0].Version), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12),
        });
        foreach (var n in notes)
        {
            if (notes.Count > 1)
                body.Children.Add(new TextBlock { Text = n.Version, Foreground = sub, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) });
            foreach (var line in L.En ? n.En : n.De)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var dot = new TextBlock { Text = "•", Foreground = sub, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
                body.Children.Add(row);
            }
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(MakeButton(L.T("Alle Änderungen"), false, () =>
        {
            Native.Launch("https://github.com/Xardas1906/GlassBar/releases");
            w.Close();
        }));
        buttons.Children.Add(MakeButton("OK", true, w.Close));
        body.Children.Add(buttons);

        w.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { w.DragMove(); } catch { } };
        w.KeyDown += (_, e) => { if (e.Key is Key.Escape or Key.Enter) w.Close(); };
        w.Show();
        w.Activate();
    }

    private static Border MakeButton(string text, bool primary, Action click)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand,
            Background = new SolidColorBrush(primary ? Color.FromArgb(0x66, 0x4C, 0xC2, 0xFF) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(primary ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = text, Foreground = Brushes.White },
        };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }
}
