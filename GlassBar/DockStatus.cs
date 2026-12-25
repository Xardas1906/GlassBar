using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace GlassBar;

/// <summary>Meldet jede Änderung der Gesamtlautstärke, auch durch andere Programme und beim Wechsel des Ausgabegeräts.</summary>
internal static class SoundWatch
{
    private static readonly object Gate = new();
    private static MMDeviceEnumerator? _enumerator;
    private static MMDeviceNotificationClient? _client; // Referenz halten, sonst enden die Meldungen
    private static MMDevice? _device;

    /// <summary>Lautstärke und stumm; null = kein Ausgabegerät.</summary>
    public static (float Volume, bool Muted)? State { get; private set; }

    /// <summary>Kommt aus einem Hintergrund-Thread.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        lock (Gate)
        {
            if (_enumerator != null) return;
            _enumerator = new MMDeviceEnumerator();
        }
        Task.Run(() =>
        {
            try
            {
                _client = _enumerator.CreateNotificationClient(false);
                // Nicht in der Meldung selbst neu verbinden: Windows wartet solange auf die Antwort
                _client.DefaultDeviceChanged += (_, _) => Task.Run(Connect);
            }
            catch (Exception ex) { Log.Error("Ausgabegerät beobachten", ex); }
            Connect();
        });
    }

    private static void Connect()
    {
        lock (Gate)
        {
            try
            {
                if (_device != null)
                {
                    _device.AudioEndpointVolume.OnVolumeNotification -= OnVolume;
                    _device.Dispose();
                }
            }
            catch { } // das alte Gerät ist schon weg
            _device = null;
            try
            {
                _device = _enumerator!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var v = _device.AudioEndpointVolume;
                v.OnVolumeNotification += OnVolume;
                State = (v.MasterVolumeLevelScalar, v.Mute);
            }
            catch { State = null; } // kein Ausgabegerät
        }
        Changed?.Invoke();
    }

    private static void OnVolume(AudioVolumeNotificationData d)
    {
        State = (d.MasterVolume, d.Muted);
        Changed?.Invoke();
    }

    /// <summary>Symbol zur Lautstärke wie in Windows: durchgestrichen, leise, mittel, laut.</summary>
    internal static string Glyph(float volume, bool muted) =>
        muted || volume <= 0 ? "\uE74F" : volume < 0.34 ? "\uE993" : volume < 0.67 ? "\uE994" : "\uE767";
}

/// <summary>
/// Welche Programme gerade Mikrofon oder Kamera benutzen. Windows führt darüber selbst Buch (Einstellungen › Datenschutz);
/// GlassBar liest nur mit und wartet auf Änderungen.
/// </summary>
internal static class PrivacyWatch
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    private static Thread? _thread;

    public static IReadOnlyList<string> Microphone { get; private set; } = Array.Empty<string>();
    public static IReadOnlyList<string> Camera { get; private set; } = Array.Empty<string>();

    /// <summary>Kommt aus einem Hintergrund-Thread.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Watch) { IsBackground = true, Name = "GlassBar Mikrofon und Kamera" };
        _thread.Start();
    }

    private static void Watch()
    {
        try
        {
            using var mic = Registry.CurrentUser.OpenSubKey(Store + "microphone");
            using var cam = Registry.CurrentUser.OpenSubKey(Store + "webcam");
            if (mic == null || cam == null) return;
            var keys = new[] { mic, cam };
            using var micChanged = new AutoResetEvent(false);
            using var camChanged = new AutoResetEvent(false);
            var events = new[] { micChanged, camChanged };
            for (int i = 0; i < 2; i++) Listen(keys[i], events[i]);
            while (true)
            {
                var (m, c) = (Users(mic), Users(cam));
                if (!m.SequenceEqual(Microphone) || !c.SequenceEqual(Camera))
                {
                    Microphone = m; Camera = c;
                    Changed?.Invoke();
                }
                // Stürzt ein Programm ab, trägt Windows das Ende nicht immer ein: dann ab und zu selbst nachsehen
                int hit = WaitHandle.WaitAny(events, m.Count + c.Count > 0 ? 15000 : Timeout.Infinite);
                if (hit == WaitHandle.WaitTimeout) continue;
                Thread.Sleep(150); // Windows schreibt mehrere Werte nacheinander
                Listen(keys[hit], events[hit]); // eine Anmeldung gilt nur für eine Änderung
            }
        }
        catch (Exception ex) { Log.Error("Mikrofon und Kamera beobachten", ex); }
    }

    private static void Listen(RegistryKey key, AutoResetEvent changed) =>
        RegNotifyChangeKeyValue(key.Handle, true, 0x1 | 0x4 /* Unterschlüssel, Werte */, changed.SafeWaitHandle, true);

    private static List<string> Users(RegistryKey store)
    {
        var list = new List<string>();
        var boot = DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64);
        void Read(RegistryKey parent, bool desktop)
        {
            foreach (string name in parent.GetSubKeyNames())
            {
                if (name == "NonPackaged") continue;
                using var k = parent.OpenSubKey(name);
                if (k == null || !InUse(k.GetValue("LastUsedTimeStart"), k.GetValue("LastUsedTimeStop"), boot)) continue;
                if (!desktop) { list.Add(name.Split('_')[0].Split('.')[^1]); continue; }
                string exe = name.Replace('#', '\\');
                if (!exe.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && IsRunning(exe)) list.Add(AppButton.ExeTitle(exe));
            }
        }
        Read(store, desktop: false);
        using (var np = store.OpenSubKey("NonPackaged")) if (np != null) Read(np, desktop: true);
        return list.Distinct().Order().ToList();
    }

    /// <summary>Beginn eingetragen, Ende noch nicht = wird gerade benutzt. Einträge von vor dem Hochfahren sind Reste eines Absturzes.</summary>
    internal static bool InUse(object? start, object? stop, DateTime boot) =>
        start is long s and > 0 && stop is long and 0 && DateTime.FromFileTimeUtc(s) > boot;

    private static bool IsRunning(string exe) => TaskEnd.Running(exe).Count > 0;

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, bool subtree, uint filter, Microsoft.Win32.SafeHandles.SafeWaitHandle evt, bool async);
}

/// <summary>„Task beenden“ für die Fenster eines Programms im Dock.</summary>
internal static class TaskEnd
{
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);

    /// <summary>Prozesse zu den Fenstern – ohne GlassBar, den Explorer (= Desktop) und den gemeinsamen Rahmen der Store-Apps.</summary>
    public static List<uint> Processes(IEnumerable<IntPtr> windows)
    {
        var pids = new List<uint>();
        foreach (var w in windows)
        {
            GetWindowThreadProcessId(w, out uint pid);
            // Fenster eines Hilfsprogramms (Steam): erst das Programm selbst, sonst startet es den Helfer gleich neu
            if (JumpList.WindowRelaunchExe(w, FileOf(pid)) is { Length: > 0 } main && !Protected(Path.GetFileNameWithoutExtension(main).ToLowerInvariant()))
                foreach (uint p in Running(main)) if (p != Environment.ProcessId && !pids.Contains(p)) pids.Add(p);
            if (Name(pid) == "applicationframehost")
            {
                // Die App selbst steckt im Fenster darin; ruht sie gerade, ist es nicht da
                var core = FindWindowEx(w, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                pid = 0;
                if (core != IntPtr.Zero) GetWindowThreadProcessId(core, out pid);
            }
            if (pid != 0 && pid != Environment.ProcessId && !Protected(Name(pid)) && !pids.Contains(pid)) pids.Add(pid);
        }
        return pids;
    }

    /// <summary>Laufende Prozesse genau dieser Programmdatei.</summary>
    public static List<uint> Running(string exe)
    {
        var list = new List<uint>();
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (p)
                try { if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) list.Add((uint)p.Id); }
                catch { } // beendet oder als Administrator gestartet
        return list;
    }

    internal static bool Protected(string? name) => name is null or "explorer" or "applicationframehost" or "dwm" or "csrss" or "winlogon";

    private static string? FileOf(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.MainModule?.FileName; }
        catch { return null; } // beendet oder als Administrator gestartet
    }

    private static string? Name(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName.ToLowerInvariant(); }
        catch { return null; }
    }

    /// <summary>false = Windows hat es verweigert (Programm läuft als Administrator).</summary>
    public static bool Kill(IEnumerable<uint> pids)
    {
        bool ok = true;
        foreach (uint pid in pids)
            try
            {
                // Nur den Prozess selbst: Aus Steam oder einem Launcher gestartete Spiele sollen weiterlaufen
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                p.Kill();
            }
            catch (ArgumentException) { } // schon beendet
            catch (InvalidOperationException) { }
            catch (Exception ex) { ok = false; Log.Error("Task beenden", ex); }
        return ok;
    }
}
