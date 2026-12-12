using System.Diagnostics;
using System.IO;

namespace GlassBar;

/// <summary>
/// Holt das Symbol „NVIDIA Einstellungen“ in den Infobereich von GlassBar.
///
/// Es gehört dem NVIDIA-Anzeigedienst (NVDisplay.Container.exe). Der meldet sein Symbol nur einmal an – wenn er
/// startet, also bei der Windows-Anmeldung vor GlassBar –, und reagiert auf kein „TaskbarCreated“. Startet der Dienst
/// neu, während GlassBar läuft, landet das Symbol bei GlassBar. Dafür richtet GlassBar (auf Wunsch, mit einer
/// Windows-Abfrage) eine geplante Aufgabe ein, die als System genau diesen Dienst neu startet und die GlassBar ohne
/// Administratorrechte auslösen darf.
/// </summary>
public static class NvidiaTray
{
    public const string TaskName = "GlassBar NVIDIA-Symbol";
    public const string ServiceName = "NVDisplay.ContainerLocalSystem";
    public const string ProcessExe = "NVDisplay.Container.exe";

    /// <summary>Ist der NVIDIA-Anzeigedienst installiert (sonst braucht es die Einstellung nicht)?</summary>
    public static bool ServiceExists()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName);
            return k != null;
        }
        catch { return false; }
    }

    public static bool IsInstalled() => Schtasks($"/query /tn \"{TaskName}\"", elevated: false) == 0;

    /// <summary>Aufgabe anlegen (Windows fragt nach Administratorrechten). true = eingerichtet.</summary>
    public static bool Install()
    {
        string xml = Path.Combine(Path.GetTempPath(), "GlassBar-NVIDIA-Aufgabe.xml");
        try
        {
            File.WriteAllText(xml, TaskXml(), System.Text.Encoding.Unicode);
            int code = Schtasks($"/create /tn \"{TaskName}\" /xml \"{xml}\" /f", elevated: true);
            Log.Info($"NVIDIA-Symbol: Aufgabe einrichten -> {code}");
            return code == 0 && IsInstalled();
        }
        catch (Exception ex) { Log.Error("NVIDIA-Aufgabe einrichten", ex); return false; }
        finally { try { File.Delete(xml); } catch { } }
    }

    /// <summary>Aufgabe entfernen (Windows fragt nach Administratorrechten). true = entfernt.</summary>
    public static bool Uninstall()
    {
        int code = Schtasks($"/delete /tn \"{TaskName}\" /f", elevated: true);
        Log.Info($"NVIDIA-Symbol: Aufgabe entfernen -> {code}");
        return !IsInstalled();
    }

    /// <summary>Den Dienst über die Aufgabe neu starten (ohne Abfrage). true = gestartet.</summary>
    public static bool Run()
    {
        int code = Schtasks($"/run /tn \"{TaskName}\"", elevated: false);
        Log.Info($"NVIDIA-Symbol: Dienst neu starten -> {code}");
        return code == 0;
    }

    private static int Schtasks(string args, bool elevated)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            if (elevated) { psi.UseShellExecute = true; psi.Verb = "runas"; }
            else { psi.UseShellExecute = false; psi.RedirectStandardOutput = psi.RedirectStandardError = true; }
            using var p = Process.Start(psi);
            if (p == null) return -1;
            if (!p.WaitForExit(30000)) return -1;
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -2; } // Abfrage abgelehnt
        catch (Exception ex) { Log.Error("schtasks " + args, ex); return -1; }
    }

    /// <summary>
    /// Nur auf Anforderung, als System; angemeldete Benutzer dürfen sie lesen und ausführen (GRGX), nicht ändern.
    /// </summary>
    private static string TaskXml() => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Startet den NVIDIA-Anzeigedienst neu, damit sein Symbol im Infobereich von GlassBar erscheint. Wird von GlassBar bei Bedarf ausgelöst.</Description>
            <SecurityDescriptor>D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;AU)</SecurityDescriptor>
          </RegistrationInfo>
          <Principals>
            <Principal id="System">
              <UserId>S-1-5-18</UserId>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="System">
            <Exec>
              <Command>{Environment.SystemDirectory}\WindowsPowerShell\v1.0\powershell.exe</Command>
              <Arguments>-NoProfile -NonInteractive -WindowStyle Hidden -Command "Restart-Service -Name {ServiceName} -Force"</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;
}
