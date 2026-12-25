using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.ShellFolders;
using ManagedShell.WindowsTasks;

namespace GlassBar;

/// <summary>Ein angeheftetes Element (Programm, Verknüpfung, Datei oder Ordner).</summary>
public class PinnedItem
{
    public string Path { get; }
    public string Target { get; }
    public ShellItem Item { get; }
    public bool IsFolder { get; }

    /// <summary>Schlüssel, über den laufende Fenster dem Element zugeordnet werden.</summary>
    public string Key { get; }

    /// <summary>AppUserModelID, wenn das Element eine App aus dem Microsoft Store ist.</summary>
    public string? Aumid { get; }

    public PinnedItem(string path)
    {
        Path = path;
        Item = new ShellItem(path);

        // shell:AppsFolder\<AUMID> ist kein Dateipfad: nicht als Datei oder Verknüpfung behandeln
        if (PackagedApps.AumidFromPath(path) is { } aumid)
        {
            Aumid = aumid;
            Target = path;
            Key = PackagedApps.KeyFor(aumid);
            return;
        }

        var (target, args) = Native.ResolveShortcut(path);
        Target = target;
        IsFolder = Directory.Exists(Target);
        // Verknüpfungen auf Paketordner veralten mit jedem Update: auch ohne eingetragene AUMID über die App starten
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            Aumid = PackagedApps.ShortcutAumid(path) ?? PackagedApps.PackageExeAumid(target, PackagedApps.AumidForFamily);

        if (IsFolder)
            Key = "folder:" + Target.ToLowerInvariant();
        else if (Aumid != null)
            Key = PackagedApps.KeyFor(Aumid);
        else if (Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // Squirrel-Apps (Discord, Teams …) starten über Update.exe --processStart X.exe
            var m = System.Text.RegularExpressions.Regex.Match(args, @"--processStart\s+""?([^""\s]+\.exe)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Key = (m.Success ? m.Groups[1].Value : System.IO.Path.GetFileName(Target)).ToLowerInvariant();
        }
        else
            Key = "pin:" + path.ToLowerInvariant();
    }
}

/// <summary>Ein Knopf in der Leiste: angeheftete App und/oder ihre laufenden Fenster.</summary>
public class AppButton : INotifyPropertyChanged
{
    public string Key { get; }
    public PinnedItem? Pin { get; private set; }
    public ObservableCollection<ApplicationWindow> Windows { get; } = new();

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;

    public AppButton(string key) => Key = key;

    public bool IsPinned => Pin != null;
    public bool IsFolder => Pin?.IsFolder == true;
    public bool IsRunning => Windows.Count > 0;
    public bool IsActive => Windows.Any(w => w.State == ApplicationWindow.WindowState.Active);
    public bool IsFlashing => Windows.Any(w => w.State == ApplicationWindow.WindowState.Flashing);
    public int WindowCount => Windows.Count;

    private bool _launching;
    /// <summary>Gerade gestartet, das Fenster fehlt noch: Das Symbol hüpft.</summary>
    public bool IsLaunching
    {
        get => _launching;
        set { if (_launching == value) return; _launching = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLaunching))); }
    }

    // ---------- Fortschritt und Badge (ITaskbarList3, z. B. Downloads im Browser, ungelesene Nachrichten) ----------
    // Werte von ManagedShell: ProgressState wie TBPFLAG (0 keiner, 1 unbestimmt, 2 normal, 4 Fehler, 8 Pause),
    // ProgressValue 0–65535 wie bei der Windows-Taskleiste.
    private ApplicationWindow? ProgressWindow => Windows.FirstOrDefault(w => (int)w.ProgressState != 0);
    private int ProgressFlag => ProgressWindow is { } w ? (int)w.ProgressState : 0;

    public bool HasProgress => ProgressFlag != 0;
    public bool IsIndeterminate => ProgressFlag == 1;
    public bool IsProgressError => ProgressFlag == 4;
    public bool IsProgressPaused => ProgressFlag == 8;

    /// <summary>Fortschritt 0–1 (unbestimmt: ganz gefüllt, die Vorlage lässt ihn dann pulsieren).</summary>
    public double ProgressFraction =>
        IsIndeterminate ? 1 : Math.Clamp((ProgressWindow?.ProgressValue ?? 0) / 65535.0, 0, 1);

    /// <summary>Kleines Symbol unten rechts (z. B. Anzahl ungelesener Nachrichten), wie es das Programm setzt.</summary>
    public ImageSource? OverlayIcon => Windows.Select(w => w.OverlayIcon).FirstOrDefault(i => i != null);
    public bool HasOverlay => OverlayIcon != null;

    // 48-px-Icons (statt 32 px), damit sie im Dock und beim Vergrößern scharf bleiben
    private ShellItem? _exeItem;
    private ShellItem? ExeItem
    {
        get
        {
            if (_exeItem == null && Pin == null && ProgramOf(Windows.FirstOrDefault(w => !w.IsUWP)) is { Length: > 0 } exe && File.Exists(exe))
            {
                _exeItem = new ShellItem(exe);
                _exeItem.PropertyChanged += OnPinItemChanged;
            }
            return _exeItem;
        }
    }

    public ImageSource? Icon
    {
        get
        {
            var windowIcon = Windows.FirstOrDefault()?.Icon;
            if (PackagedAumid is { } aumid)
            {
                // Programmdatei mit echten Symbolen oder „Alle Apps“, dann Fenstersymbol, zuletzt das allgemeine Symbol
                var icon = PackagedIcon(aumid, out bool pending) ?? windowIcon;
                return icon ?? (pending ? null : Pin?.Item.ExtraLargeIcon ?? ExeItem?.ExtraLargeIcon);
            }

            // Programme ohne eigene Symbole: Windows liefert nur einen Platzhalter, das Fenster hat meist das echte
            string? exe = Pin == null ? ProgramOf(Windows.FirstOrDefault(w => !w.IsUWP))
                : Pin.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Pin.Path : null;
            if (windowIcon != null && !string.IsNullOrEmpty(exe) && PackagedApps.HasIconResources(exe) == false) return windowIcon;
            // Prozess ist keine .exe (z. B. .bin): Windows zeigt dafür nur das Symbol des Dateityps -> Fenstersymbol
            if (windowIcon != null && Pin == null && exe != null && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return windowIcon;
            return Pin?.Item.ExtraLargeIcon ?? ExeItem?.ExtraLargeIcon ?? windowIcon;
        }
    }

    private ImageSource? _packagedIcon;
    private string? _packagedIconOf;

    private ImageSource? PackagedIcon(string aumid, out bool pending)
    {
        string? exe = Windows.FirstOrDefault(w => !w.IsUWP)?.WinFileName;
        var icon = PackagedApps.GetIcon(aumid, string.IsNullOrEmpty(exe) ? null : exe, OnPackagedIconLoaded, out pending);
        if (icon != null) { _packagedIcon = icon; _packagedIconOf = aumid; }
        // Startet die App gerade, bleibt das bisherige Symbol stehen, bis das neue geladen ist
        return icon ?? (_packagedIconOf == aumid ? _packagedIcon : null);
    }

    private void OnPackagedIconLoaded() => _ui.BeginInvoke(Refresh);

    public string Title =>
        PackagedApps.Find(PackagedAumid)?.DisplayName
        ?? PinTitle
        ?? (ProgramOf(Windows.FirstOrDefault(w => !w.IsUWP)) is { Length: > 0 } exe ? ExeTitle(exe) : null)
        ?? Windows.FirstOrDefault()?.WinFileDescription ?? Windows.FirstOrDefault()?.Title ?? "";

    /// <summary>Name eines angehefteten Elements: bei Programmdateien wie in der Windows-Taskleiste, sonst der Anzeigename.</summary>
    private string? PinTitle =>
        Pin == null ? null
        : Pin.Aumid == null && Pin.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? ExeTitle(Pin.Path)
        : Pin.Item.DisplayName;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ExeTitles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Name eines Programms wie in der Windows-Taskleiste (statt „explorer.exe“): der Explorer heißt wie unter
    /// „Alle Apps“, andere Programme nach ihrer Dateibeschreibung (z. B. „Google Chrome“), sonst der Dateiname ohne .exe.
    /// </summary>
    internal static string ExeTitle(string exe) => ExeTitles.GetOrAdd(exe, static e =>
    {
        try
        {
            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.Equals(e, System.IO.Path.Combine(windir, "explorer.exe"), StringComparison.OrdinalIgnoreCase)
                && new ShellItem(@"shell:AppsFolder\Microsoft.Windows.Explorer").DisplayName is { Length: > 0 } explorer
                && !explorer.Contains('\\'))
                return explorer;
        }
        catch { }
        try
        {
            if (System.Diagnostics.FileVersionInfo.GetVersionInfo(e).FileDescription?.Trim() is { Length: > 0 } d) return d;
        }
        catch { }
        return System.IO.Path.GetFileNameWithoutExtension(e);
    });

    public string? ExecutablePath =>
        Pin?.Target is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !PackagedApps.IsShellPath(t) ? t
        : ProgramOf(Windows.FirstOrDefault(w => !w.IsUWP));

    /// <summary>AUMID, wenn dieser Knopf eine App aus dem Microsoft Store ist (angeheftet oder laufend).</summary>
    public string? PackagedAumid =>
        Pin != null ? Pin.Aumid : Windows.Select(PackagedOf).FirstOrDefault(p => p != null)?.Aumid;

    /// <summary>Was beim Anheften gespeichert wird.</summary>
    public string? PinPath => PackagedAumid is { } aumid ? PackagedApps.PathFromAumid(aumid) : ExecutablePath;

    /// <summary>Was zum Starten geöffnet wird.</summary>
    public string? LaunchPath => PackagedAumid is { } aumid ? PackagedApps.PathFromAumid(aumid) : Pin?.Path ?? ExecutablePath;

    internal void SetPin(PinnedItem? pin)
    {
        if (Pin == pin) return;
        if (Pin != null) Pin.Item.PropertyChanged -= OnPinItemChanged;
        Pin = pin;
        if (Pin != null) Pin.Item.PropertyChanged += OnPinItemChanged;
    }

    private void OnPinItemChanged(object? s, PropertyChangedEventArgs e) => Refresh();

    internal void SetWindows(IReadOnlyList<ApplicationWindow> wins)
    {
        if (!Windows.SequenceEqual(wins))
        {
            for (int i = Windows.Count - 1; i >= 0; i--)
                if (!wins.Contains(Windows[i])) Windows.RemoveAt(i);
            foreach (var w in wins)
                if (!Windows.Contains(w)) Windows.Add(w);
        }
        Refresh();
    }

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Paket-App des Fensters: bei ApplicationFrameHost steht sie am Fenster, sonst am Prozess.</summary>
    internal static PackagedWindow? PackagedOf(ApplicationWindow w)
    {
        if (!w.IsUWP) return PackagedApps.ForWindow(w.Handle, w.WinFileName);
        string? aumid = w.AppUserModelID;
        return PackagedApps.FamilyFromAumid(aumid) is { } family ? new PackagedWindow(aumid!, family, true) : null;
    }

    /// <summary>
    /// Die Programmdatei, zu der ein Fenster gehört: meist die des Fensters, bei Programmen mit Hilfsprozess (Steam:
    /// Fenster von steamwebhelper.exe) die, mit der Windows es neu startet.
    /// </summary>
    internal static string? ProgramOf(ApplicationWindow? w) =>
        w == null || w.IsUWP ? null : JumpList.WindowRelaunchExe(w.Handle, w.WinFileName) ?? SiblingExe(w.WinFileName) ?? w.WinFileName;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Siblings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Fenster eines Prozesses, der keine .exe ist (NoMachine: nxplayer.bin, gestartet über nxplayer.exe): die
    /// gleichnamige .exe daneben ist das eigentliche Programm – zum Anheften, Starten und für das Symbol.
    /// </summary>
    private static string? SiblingExe(string? file) =>
        string.IsNullOrEmpty(file) || file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? null
        : Siblings.GetOrAdd(file, static f =>
        {
            try { var exe = System.IO.Path.ChangeExtension(f, ".exe"); return File.Exists(exe) ? exe : null; }
            catch { return null; }
        });

    public static string KeyOf(ApplicationWindow w)
    {
        if (PackagedOf(w) is { } packaged) return PackagedApps.KeyFor(packaged.Aumid);
        if (!w.IsUWP && !string.IsNullOrEmpty(ProgramOf(w)))
            return System.IO.Path.GetFileName(ProgramOf(w)).ToLowerInvariant();
        return PackagedApps.WindowKey(w.AppUserModelID, w.Handle);
    }
}

/// <summary>Führt angeheftete Elemente und laufende Fenster zu Knöpfen zusammen – wie bei Windows.</summary>
public class TaskbarModel
{
    private static readonly string PinnedFolder = System.IO.Path.Combine(Config.Folder, "Pinned");

    private readonly ICollectionView _view;
    private readonly Dictionary<string, AppButton> _byKey = new();
    private readonly List<string> _runOrder = new();
    private readonly HashSet<ApplicationWindow> _hooked = new();
    private bool _pending;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher; // UI-Thread (Ereignisse kommen teils aus Hintergrund-Threads)

    public ObservableCollection<PinnedItem> Pins { get; } = new();
    public ObservableCollection<AppButton> Buttons { get; } = new();

    /// <summary>Angeheftete Elemente wurden in einem Dock geändert -> alle anderen übernehmen das.</summary>
    private static event Action<TaskbarModel>? PinsChanged;

    // Nur Fenster auf diesem Bildschirm zeigen (null = alle)
    private string? _screenFilter;
    private readonly DispatcherTimer _screenWatch = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private string _screenSignature = "";

    /// <summary>Gerätename des Bildschirms, dessen Fenster gezeigt werden (null = alle Fenster).</summary>
    public string? ScreenFilter
    {
        get => _screenFilter;
        set
        {
            if (_screenFilter == value) return;
            _screenFilter = value;
            if (value != null) _screenWatch.Start(); else _screenWatch.Stop();
            Recompute();
        }
    }

    public TaskbarModel(ShellManager shell)
    {
        LoadPins();

        _view = shell.Tasks.GroupedWindows;
        ((INotifyCollectionChanged)_view).CollectionChanged += (_, _) => Schedule();
        PinsChanged += OnPinsChangedElsewhere;
        // Fenster, die auf einen anderen Bildschirm gezogen werden, wechseln ins dortige Dock
        _screenWatch.Tick += (_, _) =>
        {
            var sig = string.Join("|", _hooked.Select(w => w.Handle + "@" + ScreenOf.Name(w.Handle)));
            if (sig != _screenSignature) Schedule();
        };
        Recompute();
    }

    /// <summary>Dock wird geschlossen.</summary>
    public void Detach()
    {
        PinsChanged -= OnPinsChangedElsewhere;
        _screenWatch.Stop();
    }

    private void LoadPins()
    {
        var paths = App.Config.Pinned.Where(PackagedApps.Exists).ToList();
        // vorhandene Einträge behalten (Symbole müssen nicht neu geladen werden)
        var keep = Pins.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        Pins.Clear();
        foreach (var p in paths)
            Pins.Add(keep.TryGetValue(p, out var old) ? old : new PinnedItem(p));
    }

    private void OnPinsChangedElsewhere(TaskbarModel source)
    {
        if (source == this) return;
        LoadPins();
        Recompute();
    }

    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, Recompute);
    }

    private void OnWindowChanged(object? sender, PropertyChangedEventArgs e) => Schedule();

    private void Recompute()
    {
        _pending = false;
        var wins = _view.Cast<object>().OfType<ApplicationWindow>().ToList();

        foreach (var w in wins)
            if (_hooked.Add(w)) w.PropertyChanged += OnWindowChanged;
        foreach (var w in _hooked.Where(w => !wins.Contains(w)).ToList())
        {
            w.PropertyChanged -= OnWindowChanged;
            _hooked.Remove(w);
        }

        // Nur die Fenster auf dem Bildschirm dieses Docks
        if (_screenFilter != null)
        {
            var screens = wins.ToDictionary(w => w, w => ScreenOf.Name(w.Handle));
            _screenSignature = string.Join("|", wins.Select(w => w.Handle + "@" + screens[w]));
            wins = wins.Where(w => string.Equals(screens[w], _screenFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var keysOfPins = Pins.Select(p => p.Key).ToHashSet();
        var groups = new Dictionary<string, List<ApplicationWindow>>();
        foreach (var w in wins)
        {
            var k = GroupKey(w, keysOfPins);
            if (!groups.TryGetValue(k, out var list)) groups[k] = list = new();
            list.Add(w);
            if (!_runOrder.Contains(k)) _runOrder.Add(k);
        }
        _runOrder.RemoveAll(k => !groups.ContainsKey(k));

        var desired = new List<AppButton>();
        var pinKeys = new HashSet<string>();
        foreach (var pin in Pins)
        {
            if (!pinKeys.Add(pin.Key)) continue;
            var b = Get(pin.Key);
            b.SetPin(pin);
            b.SetWindows(groups.TryGetValue(pin.Key, out var l) ? l : new());
            desired.Add(b);
        }
        foreach (var k in _runOrder)
        {
            if (pinKeys.Contains(k)) continue;
            var b = Get(k);
            b.SetPin(null);
            b.SetWindows(groups[k]);
            desired.Add(b);
        }

        foreach (var k in _byKey.Keys.Except(desired.Select(d => d.Key)).ToList())
            _byKey.Remove(k);

        for (int i = 0; i < desired.Count; i++)
        {
            if (i < Buttons.Count && Buttons[i] == desired[i]) continue;
            int idx = Buttons.IndexOf(desired[i]);
            if (idx >= 0) Buttons.Move(idx, i);
            else Buttons.Insert(i, desired[i]);
        }
        while (Buttons.Count > desired.Count) Buttons.RemoveAt(Buttons.Count - 1);

    }

    /// <summary>Unter welchem Knopf ein Fenster erscheint – möglichst dem der angehefteten App.</summary>
    private string GroupKey(ApplicationWindow w, HashSet<string> keysOfPins)
    {
        string key = AppButton.KeyOf(w);
        if (keysOfPins.Contains(key) || AppButton.PackagedOf(w) is not { } packaged) return key;

        // Der Prozess nennt keine sichtbare App des Pakets (Spotify: Starter ≠ Fenster-Prozess) -> über die Paketfamilie.
        // Nennt er eine andere sichtbare App, bleibt sie ein eigener Knopf.
        if (!packaged.Exact && packaged.Family != null
            && Pins.FirstOrDefault(p => string.Equals(PackagedApps.FamilyFromAumid(p.Aumid), packaged.Family, StringComparison.OrdinalIgnoreCase)) is { } pin)
            return pin.Key;

        // Pin auf die Programmdatei (z. B. Startalias oder nicht umstellbar)
        if (!w.IsUWP && !string.IsNullOrEmpty(AppButton.ProgramOf(w)))
        {
            string exeKey = System.IO.Path.GetFileName(AppButton.ProgramOf(w)).ToLowerInvariant();
            if (keysOfPins.Contains(exeKey)) return exeKey;
        }
        return key;
    }

    private AppButton Get(string key)
    {
        if (!_byKey.TryGetValue(key, out var b)) _byKey[key] = b = new AppButton(key);
        return b;
    }

    // ---------- Anheften ----------

    public void AddPin(string path, int index = -1)
    {
        // Store-Apps immer als shell:AppsFolder\<AUMID>, egal woher der Pfad kommt
        path = PackagedApps.Normalize(path);

        // Verknüpfungen werden kopiert, damit sie weiter funktionieren, wenn du sie vom Desktop löschst.
        if (!PackagedApps.IsShellPath(path)
            && (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            && !path.StartsWith(PinnedFolder, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(PinnedFolder);
            string name = System.IO.Path.GetFileNameWithoutExtension(path), ext = System.IO.Path.GetExtension(path);
            string dest = System.IO.Path.Combine(PinnedFolder, name + ext);
            if (File.Exists(dest) && Pins.Any(p => Same(p.Path, dest))) return;
            for (int i = 2; File.Exists(dest); i++) dest = System.IO.Path.Combine(PinnedFolder, $"{name} ({i}){ext}");
            File.Copy(path, dest);
            path = dest;
        }

        if (Pins.Any(p => Same(p.Path, path))) return;
        var item = new PinnedItem(path);
        if (Pins.Any(p => p.Key == item.Key)) return; // gleiche App schon angeheftet
        if (index < 0 || index > Pins.Count) Pins.Add(item); else Pins.Insert(index, item);
        Save();
    }

    /// <summary>Angeheftete Kopie einer Verknüpfung (gleicher Dateiname im Pinned-Ordner) lösen, falls vorhanden.</summary>
    public void UnpinCopyOf(string lnkFileName)
    {
        string copy = System.IO.Path.Combine(PinnedFolder, lnkFileName);
        if (Pins.FirstOrDefault(p => string.Equals(p.Path, copy, StringComparison.OrdinalIgnoreCase)) is { } pin) Unpin(pin);
    }

    public void Unpin(PinnedItem item)
    {
        Pins.Remove(item);
        Save();
        if (item.Path.StartsWith(PinnedFolder, StringComparison.OrdinalIgnoreCase))
            try { File.Delete(item.Path); } catch { }
    }

    public void MovePin(PinnedItem item, int index)
    {
        int from = Pins.IndexOf(item);
        if (from < 0) return;
        index = Math.Clamp(index, 0, Pins.Count - 1);
        if (from != index) { Pins.Move(from, index); Save(); }
    }

    private void Save()
    {
        App.Config.Pinned = Pins.Select(p => p.Path).ToList();
        App.Config.Save();
        Recompute();
        PinsChanged?.Invoke(this);
    }

    private static bool Same(string a, string b) =>
        PackagedApps.IsShellPath(a) || PackagedApps.IsShellPath(b)
            ? string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            : string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Auf welchem Bildschirm ein Fenster liegt (Gerätename wie „\\.\DISPLAY1“).</summary>
internal static class ScreenOf
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int L, T, R, B; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int Length, Flags, ShowCmd; public POINT Min, Max; public RECT Normal; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int Size; public RECT Monitor, Work; public int Flags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX mi);

    private static readonly Dictionary<IntPtr, string> Names = new();

    public static string Name(IntPtr hwnd)
    {
        IntPtr mon;
        if (IsIconic(hwnd))
        {
            // Minimiert: dort, wo das Fenster wieder erscheint
            var p = new WINDOWPLACEMENT { Length = System.Runtime.InteropServices.Marshal.SizeOf<WINDOWPLACEMENT>() };
            GetWindowPlacement(hwnd, ref p);
            mon = MonitorFromRect(ref p.Normal, 2 /* NEAREST */);
        }
        else mon = MonitorFromWindow(hwnd, 2 /* NEAREST */);
        if (Names.TryGetValue(mon, out var n)) return n;
        var mi = new MONITORINFOEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEX>() };
        n = GetMonitorInfo(mon, ref mi) ? mi.Device : "";
        if (Names.Count > 32) Names.Clear();
        return Names[mon] = n;
    }
}

/// <summary>Ein Eintrag im Ordner-Fenster.</summary>
public record FolderEntry(ShellItem Item, ShellFolder Parent);
