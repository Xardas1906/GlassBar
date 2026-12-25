using System.Collections.Concurrent;
using System.ComponentModel;
using System.Data.OleDb;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassBar;

/// <summary>Ein Eintrag im Startfenster: Programm, Einstellung, Datei, Rechnung, Befehl oder Websuche.</summary>
internal sealed class StartItem : INotifyPropertyChanged
{
    public enum Kinds { App, Setting, File, Command }

    public required string Name { get; init; }
    /// <summary>Was geöffnet wird; zugleich die Kennung fürs Anheften und Zählen.</summary>
    public required string Path { get; init; }
    public Kinds Kind { get; init; }
    public string Sub { get; init; } = "";
    public string Keywords { get; init; } = "";
    /// <summary>Zeichen statt eines Symbols (Einstellungen, Befehle).</summary>
    public string? Glyph { get; init; }
    /// <summary>Quelle des Symbols, wenn nicht <see cref="Path"/> (Shell-Pfad oder Bilddatei).</summary>
    public string? IconSource { get; init; }
    /// <summary>Verknüpfung im Startmenü-Ordner (für „Als Administrator“ und „Dateispeicherort“).</summary>
    public string? Shortcut { get; init; }
    /// <summary>Eigene Aktion statt Öffnen (Rechner, Timer).</summary>
    public Action? Run { get; init; }
    /// <summary>Rückfrage, bevor <see cref="Run"/> ausgeführt wird (Neustart, Herunterfahren).</summary>
    public string? Confirm { get; init; }

    private ImageSource? _icon;
    private bool _asked;
    /// <summary>Symbol; wird beim ersten Abfragen im Hintergrund geladen.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (!_asked && Glyph == null) { _asked = true; StartApps.LoadIcon(this); }
            return _icon;
        }
        internal set { _icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Alle Programme (Windows „Alle Apps“) und Steam-Spiele ohne Startmenü-Eintrag; dazu zuletzt benutzte Dateien.</summary>
internal static class StartApps
{
    /// <summary>Programme, alphabetisch. Wird im Hintergrund erneuert.</summary>
    public static IReadOnlyList<StartItem> All { get; private set; } = Array.Empty<StartItem>();
    public static IReadOnlyList<StartItem> Recent { get; private set; } = Array.Empty<StartItem>();

    /// <summary>Liste hat sich geändert (kommt aus dem Hintergrund-Thread).</summary>
    public static event Action? Changed;

    private static readonly BlockingCollection<Action> Queue = new();
    private static Thread? _thread;
    private static DateTime _loadedAt;

    /// <summary>Shell-Objekte brauchen einen STA-Thread: einer für Liste und Symbole.</summary>
    private static void Post(Action job)
    {
        Queue.Add(job);
        lock (Queue)
        {
            if (_thread != null) return;
            _thread = new Thread(() =>
            {
                foreach (var j in Queue.GetConsumingEnumerable())
                    try { j(); } catch (Exception ex) { Log.Error("Startfenster", ex); }
            }) { IsBackground = true, Name = "GlassBar Start", Priority = ThreadPriority.BelowNormal };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    /// <summary>Liste erneuern, wenn sie älter als eine Minute ist.</summary>
    public static void Refresh()
    {
        if ((DateTime.UtcNow - _loadedAt).TotalSeconds < 60) return;
        _loadedAt = DateTime.UtcNow;
        Post(() =>
        {
            Recent = LoadRecent();
            var apps = LoadApps();
            // unverändert: vorhandene Einträge samt Symbolen behalten
            if (!apps.Select(a => a.Name + "|" + a.Path).SequenceEqual(All.Select(a => a.Name + "|" + a.Path)))
            {
                var old = All.GroupBy(a => a.Name + "|" + a.Path).ToDictionary(g => g.Key, g => g.First());
                All = apps.Select(a => old.GetValueOrDefault(a.Name + "|" + a.Path) ?? a).ToList();
            }
            Changed?.Invoke();
        });
    }

    internal static List<StartItem> LoadApps()
    {
        var shortcuts = Shortcuts();
        var list = new List<StartItem>();
        dynamic? shell = Type.GetTypeFromProgID("Shell.Application") is { } t ? Activator.CreateInstance(t) : null;
        if (shell?.NameSpace("shell:AppsFolder") is { } folder)
            foreach (dynamic i in folder.Items())
            {
                string name = i.Name, id = i.Path;
                if (string.IsNullOrWhiteSpace(name) || IsUninstaller(name)) continue;
                string shellPath = PackagedApps.PathFromAumid(id);
                string? lnk = shortcuts.GetValueOrDefault(name);
                // Paket-Apps über ihre Kennung; sonst die Verknüpfung (behält Argumente und Startordner)
                string path = PackagedApps.IsPackagedAumid(id) ? shellPath : lnk ?? (id.Contains("://") ? id : shellPath);
                list.Add(new StartItem { Name = name, Path = path, Keywords = KeywordsOf(id), IconSource = shellPath, Shortcut = PackagedApps.IsPackagedAumid(id) ? null : lnk });
            }

        var known = list.Select(x => StartSearch.Fold(x.Name)).ToHashSet();
        list.AddRange(SteamGames().Where(g => known.Add(StartSearch.Fold(g.Name))));
        return list.OrderBy(x => x.Name, StringComparer.Create(L.Culture, true)).ToList();
    }

    /// <summary>Suchwörter aus der Programmkennung: „Editor“ findet man so auch als „notepad“, die Eingabeaufforderung als „cmd“.</summary>
    internal static string KeywordsOf(string id)
    {
        if (id.Contains("://") || id.Contains("AutoGenerated")) return "";
        string name = id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetFileNameWithoutExtension(id) : id.Split('_', '!')[0];
        string joined = Regex.Replace(name, @"\b(Microsoft|Windows)(?=[.A-Z]|$)", "").Replace("Windows", "");
        return joined + " " + Regex.Replace(joined, @"(?<=[a-z])(?=[A-Z])", " ");
    }

    internal static bool IsUninstaller(string name) =>
        Regex.IsMatch(name, @"\b(uninstall|uninstaller|deinstallieren|deinstallation)\b|\bentfernen$", RegexOptions.IgnoreCase);

    private static Dictionary<string, string> Shortcuts()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var root in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu }.Select(Environment.GetFolderPath))
        {
            if (!Directory.Exists(root)) continue;
            foreach (var f in Directory.EnumerateFiles(root, "*.lnk", opt)) map.TryAdd(System.IO.Path.GetFileNameWithoutExtension(f), f);
        }
        return map;
    }

    // ---------- Steam ----------
    private static IEnumerable<StartItem> SteamGames()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string steam) yield break;
        steam = System.IO.Path.GetFullPath(steam);
        string vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        foreach (var lib in VdfValues(File.ReadAllText(vdf), "path").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string apps = System.IO.Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(acf); } catch { continue; }
                if (VdfValues(text, "appid").FirstOrDefault() is not { } id || VdfValues(text, "name").FirstOrDefault() is not { Length: > 0 } name) continue;
                // Laufzeitpakete und Werkzeuge sind keine Spiele
                if (id == "228980" || Regex.IsMatch(name, @"^(Proton |Steam Linux Runtime|Steamworks )")) continue;
                yield return new StartItem { Name = name, Path = "steam://rungameid/" + id, Sub = "Steam", IconSource = SteamIcon(steam, id) };
            }
        }
    }

    /// <summary>Alle Werte dieses Schlüssels aus einer Steam-Textdatei (VDF).</summary>
    internal static IEnumerable<string> VdfValues(string text, string key) =>
        Regex.Matches(text, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.Replace(@"\\", @"\").Replace("\\\"", "\""));

    private static string? SteamIcon(string steam, string id)
    {
        try
        {
            string dir = System.IO.Path.Combine(steam, "appcache", "librarycache", id);
            // das kleine Symbol heißt wie seine Prüfsumme (40 Zeichen)
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.jpg").FirstOrDefault(f => System.IO.Path.GetFileNameWithoutExtension(f).Length == 40) : null;
        }
        catch { return null; }
    }

    // ---------- Zuletzt benutzt ----------
    private static List<StartItem> LoadRecent()
    {
        var result = new List<StartItem>();
        try
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            foreach (var lnk in new DirectoryInfo(folder).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(30))
            {
                var (target, _) = Native.ResolveShortcut(lnk.FullName);
                // Netzlaufwerke auslassen: ein nicht erreichbares hielte alles auf
                if (target == lnk.FullName || target.StartsWith(@"\\") || !File.Exists(target)) continue;
                if (result.Any(r => r.Path.Equals(target, StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(FileItem(target));
                if (result.Count == 6) break;
            }
        }
        catch { }
        return result;
    }

    public static StartItem FileItem(string path) => new()
    {
        Name = System.IO.Path.GetFileName(path.TrimEnd('\\')), Path = path, Kind = StartItem.Kinds.File, Sub = System.IO.Path.GetDirectoryName(path) ?? "",
    };

    // ---------- Symbole ----------
    public static void LoadIcon(StartItem item) => Post(() =>
    {
        ImageSource? img = null;
        string src = item.IconSource ?? item.Path;
        if (src.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) && item.IconSource != null)
        {
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(src); b.EndInit(); b.Freeze();
            img = b;
        }
        else if (!src.Contains("://") || src.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) img = PackagedApps.Render(src, 64);
        if (img == null && item.Shortcut != null) img = PackagedApps.Render(item.Shortcut, 64);
        if (img != null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.Icon = img);
    });
}

/// <summary>Suche im Startfenster: Treffer bewerten, Rechnen, Befehle, Einstellungen und Dateien.</summary>
internal static class StartSearch
{
    /// <summary>Klein, ohne Akzente und Umlautpunkte: „Übersicht“ findet man auch mit „uber“.</summary>
    internal static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        s = string.Concat(s.EnumerateRunes()); // halbe Emojis ersetzen, daran scheitert Normalize
        foreach (char c in s.ToLowerInvariant().Replace("ß", "ss").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Trim();
    }

    private static string[] Words(string s) => Regex.Split(s, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();

    /// <summary>Wie gut passt der Name zur Eingabe? 0 = gar nicht.</summary>
    internal static int Score(string query, string name, string keywords = "")
    {
        string q = Fold(query), n = Fold(name);
        if (q.Length == 0) return 0;
        if (n == q) return 1000;
        if (n.StartsWith(q)) return 900 - Math.Min(n.Length, 60);
        var words = Words(n);
        var parts = Words(q);
        if (parts.Length > 0 && parts.All(p => words.Any(w => w.StartsWith(p)))) return 800 - Math.Min(n.Length, 60);
        if (q.Length >= 2 && string.Concat(words.Select(w => w[0])).StartsWith(q)) return 700;
        if (n.Contains(q)) return 600 - Math.Min(n.Length, 60);
        if (keywords.Length > 0 && parts.Length > 0)
        {
            var kw = Words(Fold(keywords)).Concat(words).ToArray();
            if (parts.All(p => kw.Any(w => w.StartsWith(p)))) return 500;
        }
        // ein Tippfehler im Wortanfang
        if (q.Length >= 4 && words.Any(w => OneTypo(q, w))) return 300;
        return 0;
    }

    /// <summary>Beginnt das Wort mit der Eingabe, wenn man einen Fehler verzeiht (falsch, zu viel, fehlt, vertauscht)?</summary>
    internal static bool OneTypo(string q, string word)
    {
        int i = 0;
        while (i < q.Length && i < word.Length && q[i] == word[i]) i++;
        if (i == q.Length) return true;
        if (i == 0) return false; // der erste Buchstabe muss stimmen
        string rq = q[i..], rw = word[Math.Min(i, word.Length)..];
        return (rw.Length > 0 && rw[1..].StartsWith(rq[1..]))             // falscher Buchstabe
            || rw.StartsWith(rq[1..])                                     // einer zu viel
            || (rw.Length > 0 && rw[1..].StartsWith(rq))                  // einer fehlt
            || (rq.Length > 1 && rw.Length > 1 && rq[0] == rw[1] && rq[1] == rw[0] && rw[2..].StartsWith(rq[2..])); // vertauscht
    }

    /// <summary>Passende Einträge, beste zuerst; oft Gestartetes rückt innerhalb ähnlicher Treffer nach vorn.</summary>
    internal static List<StartItem> Find(string query, IEnumerable<StartItem> items, int max, Func<StartItem, int>? uses = null) =>
        items.Select(i => (Item: i, Score: Score(query, i.Name, i.Keywords)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score + Math.Min(120, 25 * Math.Log2(1 + (uses?.Invoke(x.Item) ?? 0))))
            .ThenBy(x => x.Item.Name.Length)
            .Take(max).Select(x => x.Item).ToList();

    // ---------- Rechnen ----------
    /// <summary>Rechnung auswerten (null = keine). Punkt oder Komma, + - * / ^ %, Klammern, „15 % von 80“.</summary>
    internal static double? Calculate(string text)
    {
        string s = Regex.Replace(text.ToLowerInvariant(), @"(?<=[\d%)\s])\s*(von|of|x)\s*(?=[\d(\s])", "*")
            .Replace('×', '*').Replace('·', '*').Replace('÷', '/').Replace(':', '/').Replace('−', '-').Trim().TrimEnd('=');
        if (!Regex.IsMatch(s, @"^[\d\s.,+\-*/^%()]+$") || !Regex.IsMatch(s, @"\d\s*[+\-*/^%]")) return null;
        int i = 0;
        try
        {
            double v = Sum();
            Skip();
            return i == s.Length && double.IsFinite(v) ? v : null;
        }
        catch (FormatException) { return null; }

        void Skip() { while (i < s.Length && s[i] == ' ') i++; }
        bool Eat(char c) { Skip(); if (i < s.Length && s[i] == c) { i++; return true; } return false; }
        double Sum()
        {
            double v = Product();
            while (true)
                if (Eat('+')) v += Product();
                else if (Eat('-')) v -= Product();
                else return v;
        }
        double Product()
        {
            double v = Unary();
            while (true)
                if (Eat('*')) v *= Unary();
                else if (Eat('/')) v /= Unary();
                else return v;
        }
        double Unary() => Eat('-') ? -Unary() : Eat('+') ? Unary() : Power();
        double Power()
        {
            double v = Atom();
            while (Eat('%')) v /= 100;
            return Eat('^') ? Math.Pow(v, Unary()) : v;
        }
        double Atom()
        {
            if (Eat('(')) { double v = Sum(); if (!Eat(')')) throw new FormatException(); return v; }
            Skip();
            int a = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] is '.' or ',')) i++;
            return Number(s[a..i]);
        }
    }

    /// <summary>„1.234,5“, „1,234.5“, „3,5“ und „3.5“: das letzte Zeichen trennt die Nachkommastellen.</summary>
    private static double Number(string t)
    {
        int p = t.LastIndexOfAny(new[] { '.', ',' });
        if (p >= 0)
        {
            bool several = t.Count(c => c == t[p]) > 1; // 1.234.567: nur Tausenderpunkte
            string whole = t[..p].Replace(".", "").Replace(",", "");
            t = several ? whole + t[(p + 1)..] : whole + "." + t[(p + 1)..];
        }
        return double.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? v : throw new FormatException();
    }

    // ---------- Befehle ----------
    /// <summary>„timer 10“, „timer 1h 30m“, „timer 90s“ (ohne Einheit: Minuten).</summary>
    internal static TimeSpan? ParseTimer(string text)
    {
        var m = Regex.Match(text.Trim().ToLowerInvariant(), @"^timer\s+(?:(\d{1,2})\s*(?:h|std)\s*)?(?:(\d{1,4})\s*(?:m|min)?(?![\dhs])\s*)?(?:(\d{1,4})\s*(?:s|sek|sec))?$");
        if (!m.Success) return null;
        int V(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 0;
        var t = new TimeSpan(V(1), V(2), V(3));
        return t > TimeSpan.Zero && t < TimeSpan.FromDays(1) ? t : null;
    }

    private static readonly (string Key, string Name, string Url)[] Sites =
    {
        ("yt", "YouTube", "https://www.youtube.com/results?search_query="),
        ("gh", "GitHub", "https://github.com/search?q="),
        ("w", "Wikipedia", ""),
        ("maps", "Google Maps", "https://www.google.com/maps/search/"),
    };

    /// <summary>„yt lo-fi“, „gh rust“, „w Berlin“, „maps Köln“ -> Name und Adresse.</summary>
    internal static (string Site, string Term, string Url)? ParseSite(string text)
    {
        int sp = text.IndexOf(' ');
        if (sp < 1 || text[(sp + 1)..].Trim() is not { Length: > 0 } term) return null;
        var hit = Sites.FirstOrDefault(s => s.Key.Equals(text[..sp], StringComparison.OrdinalIgnoreCase));
        if (hit.Key == null) return null;
        string url = hit.Url.Length > 0 ? hit.Url : $"https://{(L.En ? "en" : "de")}.wikipedia.org/w/index.php?search=";
        return (hit.Name, term, url + Uri.EscapeDataString(term));
    }

    /// <summary>Eine Webadresse wie „github.com/glassbar“? Dann vollständig zurückgeben.</summary>
    internal static string? ParseUrl(string text)
    {
        string t = text.Trim();
        if (Regex.IsMatch(t, @"^https?://\S+$", RegexOptions.IgnoreCase)) return t;
        return Regex.IsMatch(t, @"^([\w-]+\.)+(com|de|org|net|io|dev|eu|at|ch|app|gg|tv|ai|info|me|co|uk|fr|nl|pl)(/\S*)?$", RegexOptions.IgnoreCase) ? "https://" + t : null;
    }

    public static string WebUrl(string text) => "https://www.google.com/search?q=" + Uri.EscapeDataString(text.Trim());

    // ---------- Windows-Einstellungen ----------
    private static List<StartItem>? _settings;

    public static IReadOnlyList<StartItem> Settings => _settings ??= new (string De, string En, string Uri, string Keys)[]
    {
        ("Bildschirm", "Display", "display", "auflösung skalierung monitor hdr resolution scaling"),
        ("Nachtmodus", "Night light", "nightlight", "blaulicht blue"),
        ("Sound", "Sound", "sound", "ton lautstärke audio mikrofon kopfhörer volume microphone"),
        ("Lautstärkemixer", "Volume mixer", "apps-volume", "ton audio mixer"),
        ("Benachrichtigungen", "Notifications", "notifications", "nicht stören do not disturb"),
        ("Netzbetrieb und Energiesparen", "Power", "powersleep", "strom standby akku ruhezustand battery sleep"),
        ("Speicher", "Storage", "storagesense", "festplatte platz laufwerk disk"),
        ("Multitasking", "Multitasking", "multitasking", "snap andocken desktops"),
        ("Zwischenablage", "Clipboard", "clipboard", "verlauf history"),
        ("Remotedesktop", "Remote Desktop", "remotedesktop", "rdp fernzugriff"),
        ("Systeminformationen", "About this PC", "about", "info pc name version"),
        ("Bluetooth und Geräte", "Bluetooth & devices", "bluetooth", "kopfhörer maus tastatur koppeln pair"),
        ("Drucker und Scanner", "Printers & scanners", "printers", "drucken print"),
        ("Maus", "Mouse", "mousetouchpad", "zeiger geschwindigkeit pointer"),
        ("Netzwerk und Internet", "Network & internet", "network", "lan ethernet ip dns"),
        ("WLAN", "Wi-Fi", "network-wifi", "wifi funk wireless"),
        ("VPN", "VPN", "network-vpn", ""),
        ("Proxy", "Proxy", "network-proxy", ""),
        ("Personalisierung", "Personalization", "personalization", "design hintergrund theme"),
        ("Farben", "Colors", "colors", "akzentfarbe dunkel hell dark light accent"),
        ("Hintergrundbild", "Background", "personalization-background", "wallpaper desktop"),
        ("Sperrbildschirm", "Lock screen", "lockscreen", ""),
        ("Installierte Apps", "Installed apps", "appsfeatures", "programme deinstallieren uninstall software"),
        ("Standard-Apps", "Default apps", "defaultapps", "browser öffnen mit"),
        ("Autostart-Apps", "Startup apps", "startupapps", "autostart startup"),
        ("Konten", "Accounts", "yourinfo", "benutzer profil user"),
        ("Anmeldeoptionen", "Sign-in options", "signinoptions", "passwort pin hello password"),
        ("Datum und Uhrzeit", "Date & time", "dateandtime", "zeitzone uhr clock"),
        ("Sprache und Region", "Language & region", "regionlanguage", "tastaturlayout keyboard"),
        ("Spielmodus", "Game Mode", "gaming-gamemode", "gaming xbox"),
        ("Barrierefreiheit", "Accessibility", "easeofaccess", "lupe vorlesen magnifier"),
        ("Datenschutz und Sicherheit", "Privacy & security", "privacy", "berechtigungen permissions"),
        ("Windows-Sicherheit", "Windows Security", "windowsdefender", "virus defender firewall"),
        ("Windows Update", "Windows Update", "windowsupdate", "aktualisieren updates"),
        ("Wiederherstellung", "Recovery", "recovery", "zurücksetzen reset"),
    }.Select(s => new StartItem
    {
        Name = L.En ? s.En : s.De, Path = "ms-settings:" + s.Uri, Kind = StartItem.Kinds.Setting, Glyph = "\uE713",
        Keywords = s.Keys + " " + (L.En ? s.De : s.En), Sub = L.T("Einstellung"),
    }).ToList();

    // ---------- Dateien (Windows-Suchindex) ----------
    /// <summary>Bedingung für den Suchindex; null, wenn nichts Suchbares übrig bleibt.</summary>
    internal static string? FileCondition(string query)
    {
        // nur Buchstaben und Ziffern übernehmen: so kann die Eingabe die Abfrage nicht verändern
        var words = Words(query);
        return words.Length == 0 || words.Sum(w => w.Length) < 3 ? null
            : "CONTAINS(System.FileName,'" + string.Join(" AND ", words.Select(w => $"\"{w}*\"")) + "')";
    }

    public static Task<List<StartItem>> FilesAsync(string query) => Task.Run(() =>
    {
        var result = new List<StartItem>();
        if (FileCondition(query) is not { } where) return result;
        try
        {
            using var c = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            c.Open();
            using var cmd = new OleDbCommand($"SELECT TOP 30 System.ItemUrl FROM SystemIndex WHERE SCOPE='file:' AND {where} ORDER BY System.DateModified DESC", c);
            using var r = cmd.ExecuteReader();
            while (r.Read() && result.Count < 6)
            {
                if (r[0] is not string url || !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) continue;
                string path = url[5..].TrimStart('/').Replace('/', '\\');
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !(File.Exists(path) || Directory.Exists(path))) continue;
                result.Add(StartApps.FileItem(path));
            }
        }
        catch (Exception ex) when (ex is OleDbException or InvalidOperationException) { } // Suchdienst aus: ohne Dateien
        return result;
    });
}
