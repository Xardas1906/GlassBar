using System.IO;
using System.Windows.Threading;

namespace GlassBar;

/// <summary>
/// Übernimmt, was man über Windows an die Taskleiste anheftet (Startmenü › „An Taskleiste anheften“), ins Dock.
/// Windows legt dafür eine Verknüpfung in „…\Quick Launch\User Pinned\TaskBar“ ab und löscht sie beim Lösen wieder.
/// Neue Verknüpfungen werden angeheftet, gelöschte im Dock gelöst. Was beim ersten Start schon dort lag, wird nur
/// gemerkt (das Dock hat seine eigene Auswahl).
/// </summary>
public static class WindowsPins
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    private static FileSystemWatcher? _watcher;
    private static TaskbarModel? _model;
    private static Dispatcher? _ui;
    private static DispatcherTimer? _debounce;

    public static void Start(TaskbarModel model)
    {
        if (_watcher != null) return;
        _model = model;
        _ui = Dispatcher.CurrentDispatcher;
        try
        {
            if (!Directory.Exists(Folder)) return;
            // Erster Start: was schon da ist, nur merken
            if (App.Config.WindowsPinsSeen == null)
            {
                App.Config.WindowsPinsSeen = Current().ToList();
                App.Config.Save();
            }
            else Sync(); // während GlassBar aus war angeheftet oder gelöst

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _debounce.Tick += (_, _) => { _debounce.Stop(); Sync(); };
            _watcher = new FileSystemWatcher(Folder, "*.lnk") { NotifyFilter = NotifyFilters.FileName };
            FileSystemEventHandler changed = (_, _) => _ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (s, e) => changed(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { Log.Error("Windows-Taskleisten-Pins beobachten", ex); }
    }

    public static void Stop()
    {
        _watcher?.Dispose();
        _watcher = null;
        _debounce?.Stop();
    }

    private static IEnumerable<string> Current() =>
        Directory.EnumerateFiles(Folder, "*.lnk").Select(Path.GetFileName).OfType<string>();

    /// <summary>Neue Verknüpfungen anheften, verschwundene lösen.</summary>
    private static void Sync()
    {
        if (_model == null) return;
        try
        {
            var now = Current().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var seen = (App.Config.WindowsPinsSeen ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in now.Except(seen))
            {
                Log.Info($"Über Windows angeheftet: {name} – kommt ins Dock.");
                _model.AddPin(Path.Combine(Folder, name));
            }
            foreach (var name in seen.Except(now))
            {
                Log.Info($"Über Windows gelöst: {name} – wird auch im Dock gelöst.");
                _model.UnpinCopyOf(name);
            }
            if (!now.SetEquals(seen))
            {
                App.Config.WindowsPinsSeen = now.OrderBy(n => n).ToList();
                App.Config.Save();
            }
        }
        catch (Exception ex) { Log.Error("Windows-Taskleisten-Pins übernehmen", ex); }
    }
}
