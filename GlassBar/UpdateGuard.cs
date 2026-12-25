using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace GlassBar;

/// <summary>
/// Rückweg nach einem Update. Vor dem Update legt GlassBar eine Kopie der laufenden Version an und startet daraus
/// einen kleinen Aufpasser („GlassBar.exe --update-guard …“). Er läuft also mit dem alten, funktionierenden Stand.
/// Meldet sich die neue Version nach dem Start als gesund, geht er still. Tut sie das nicht, fragt er, ob die
/// vorherige Version zurück soll, kopiert sie zurück und startet sie.
/// </summary>
internal static class UpdateGuard
{
    internal enum Verdict { Wait, Healthy, Failed }

    /// <summary>Ordner der Kopie (bei eigenem Einstellungsordner, z. B. zum Testen, dort).</summary>
    internal static string Folder { get; } =
        Environment.GetEnvironmentVariable("GLASSBAR_DATA") is { Length: > 0 }
            ? Path.Combine(Config.Folder, "previous")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassBar", "previous");

    private static string OkFile => Path.Combine(Folder, "ok.txt");
    private static string SkipFile => Path.Combine(Config.Folder, "update-skip.txt");

    // ---------- vor dem Update (alte Version) ----------

    /// <summary>
    /// Dateien, die zu GlassBar gehören. Bewusst nicht der ganze Ordner: Die Zip-Version kann irgendwo entpackt sein,
    /// auch neben fremden Dateien.
    /// </summary>
    internal static IEnumerable<string> ProgramFiles(string folder) =>
        Directory.EnumerateFiles(folder).Where(f =>
        {
            string name = Path.GetFileName(f);
            return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                || name is "GlassBar.exe" or "GlassBar.deps.json" or "GlassBar.runtimeconfig.json";
        });

    /// <summary>Kopie der laufenden Version anlegen. false: ohne Rückweg aktualisieren (z. B. Platte voll).</summary>
    public static bool Backup()
    {
        try
        {
            KillFrom(Folder); // Aufpasser eines früheren, abgebrochenen Updates
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            Directory.CreateDirectory(Folder);
            foreach (var f in ProgramFiles(AppContext.BaseDirectory))
                File.Copy(f, Path.Combine(Folder, Path.GetFileName(f)));
            return File.Exists(Path.Combine(Folder, "GlassBar.exe"));
        }
        catch (Exception ex) { Log.Error("Update: Kopie der bisherigen Version", ex); return false; }
    }

    /// <summary>Aufpasser aus der Kopie starten (erst wenn das Setup bzw. Skript wirklich läuft).</summary>
    public static void Start(Version newVersion)
    {
        try
        {
            string target = AppContext.BaseDirectory.TrimEnd('\\');
            Process.Start(new ProcessStartInfo(Path.Combine(Folder, "GlassBar.exe"),
                $"--update-guard \"{target}\" {newVersion.ToString(3)}") { UseShellExecute = false, WorkingDirectory = Folder });
        }
        catch (Exception ex) { Log.Error("Update: Aufpasser starten", ex); }
    }

    // ---------- nach dem Update (neue Version) ----------

    /// <summary>Beim Start: Meldung vormerken, dass diese Version läuft; eine erledigte Kopie aufräumen.</summary>
    public static void OnStarted()
    {
        if (!Directory.Exists(Folder)) return;
        if (ReadVersion(OkFile) == Updater.Current)
        {
            // diese Version hat sich bei einem früheren Start schon bewährt
            Task.Run(() => { try { Directory.Delete(Folder, true); } catch { } });
            return;
        }
        var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(20) };
        t.Tick += (_, _) => { t.Stop(); ReportHealthy(); };
        t.Start();
    }

    /// <summary>Diese Version läuft (oder wurde geordnet beendet – auch dann ist sie nicht kaputt).</summary>
    public static void ReportHealthy()
    {
        try { if (Directory.Exists(Folder)) File.WriteAllText(OkFile, Updater.Current.ToString(3)); } catch { }
    }

    /// <summary>Wurde dieses Update zurückgenommen? Dann nicht von selbst wieder anbieten.</summary>
    public static bool IsSkipped(Version v) => ReadVersion(SkipFile) == v;

    private static Version? ReadVersion(string file)
    {
        try { return File.Exists(file) && Version.TryParse(File.ReadAllText(file).Trim(), out var v) ? v : null; }
        catch { return null; }
    }

    // ---------- im Aufpasser ----------

    /// <summary>
    /// Urteil über die neue Version: gesund gemeldet, noch warten oder gescheitert. Läuft sie gar nicht (mehr),
    /// genügen 45 Sekunden; läuft sie, ohne sich zu melden (hängt), drei Minuten.
    /// </summary>
    internal static Verdict Judge(bool healthy, bool running, TimeSpan sinceInstalled) =>
        healthy ? Verdict.Healthy
        : sinceInstalled > TimeSpan.FromMinutes(3) || (!running && sinceInstalled > TimeSpan.FromSeconds(45)) ? Verdict.Failed
        : Verdict.Wait;

    public static void Run(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--update-guard", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 2 >= args.Length || !Version.TryParse(args[i + 2], out var wanted)) return;
        string target = args[i + 1];
        string dll = Path.Combine(target, "GlassBar.dll");

        // 1) Warten, bis die neue Version da ist. Kommt sie nicht (Setup abgebrochen), gibt es nichts zu tun.
        var give = Stopwatch.StartNew();
        while (FileVersion(dll) != wanted)
        {
            if (give.Elapsed > TimeSpan.FromMinutes(15)) return;
            Thread.Sleep(1000);
        }

        // 2) Auf die Meldung der neuen Version warten
        var since = Stopwatch.StartNew();
        while (true)
        {
            var verdict = Judge(ReadVersion(OkFile) == wanted, RunningFrom(target).Count > 0, since.Elapsed);
            if (verdict == Verdict.Healthy) return;
            if (verdict == Verdict.Failed) break;
            Thread.Sleep(1000);
        }

        // 3) Fragen und zurückkopieren
        Log.Info($"Update auf {wanted}: Die neue Version hat sich nicht gemeldet.");
        var answer = MessageBox.Show(
            L.F("GlassBar {0} startet nach dem Update nicht richtig.", wanted.ToString(3)) + "\n\n" +
            L.F("Zur vorherigen Version {0} zurückkehren? Deine Einstellungen bleiben erhalten.", Updater.Current.ToString(3)),
            "GlassBar", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes, MessageBoxOptions.DefaultDesktopOnly);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            KillFrom(target);
            Watchdog.RestoreTaskbar(App.Config.TaskbarStateBeforeGlassBar ?? 0);
            Restore(Folder, target);
            File.WriteAllText(SkipFile, wanted.ToString(3));
            // über den Explorer: GlassBar läuft dann als normaler Nutzer
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.Combine(target, "GlassBar.exe")}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Update zurücknehmen", ex);
            MessageBox.Show(L.F("Die vorherige Version ließ sich nicht wiederherstellen: {0}", ex.Message),
                "GlassBar", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly);
        }
    }

    /// <summary>Kopie zurückspielen; unter C:\Program Files fragt Windows nach Administratorrechten.</summary>
    internal static void Restore(string source, string target)
    {
        if (Updater.CanWrite(target))
        {
            foreach (var f in ProgramFiles(source))
                for (int attempt = 0; ; attempt++)
                    try { File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true); break; }
                    catch (IOException) when (attempt < 20) { Thread.Sleep(250); }
        }
        else
        {
            using var p = Process.Start(new ProcessStartInfo("robocopy.exe",
                $"\"{source}\" \"{target}\" *.dll *.exe *.json /R:10 /W:1 /IS /IT /NFL /NDL /NJH /NJS /NP")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit();
            // robocopy: ab 8 ist etwas schiefgegangen
            if (p == null || p.ExitCode >= 8) throw new IOException($"robocopy {p?.ExitCode}");
        }
    }

    private static Version? FileVersion(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var v = FileVersionInfo.GetVersionInfo(file);
            return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
        }
        catch { return null; }
    }

    /// <summary>GlassBar-Prozesse, deren Programm in diesem Ordner liegt (nie der eigene).</summary>
    private static List<Process> RunningFrom(string folder)
    {
        var found = new List<Process>();
        foreach (var p in Process.GetProcessesByName("GlassBar"))
        {
            try
            {
                if (p.Id != Environment.ProcessId && p.MainModule?.FileName is { } exe
                    && string.Equals(Path.GetDirectoryName(exe), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { found.Add(p); continue; }
            }
            catch { }
            p.Dispose();
        }
        return found;
    }

    private static void KillFrom(string folder)
    {
        foreach (var p in RunningFrom(folder))
            using (p)
                try { p.Kill(); p.WaitForExit(5000); } catch { }
    }
}
