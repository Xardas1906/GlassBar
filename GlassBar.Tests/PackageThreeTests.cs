using System.IO.Compression;

namespace GlassBar.Tests;

public class LoginCodeTests
{
    [Theory]
    [InlineData("Dein Bestätigungscode lautet 482913.", "482913")]
    [InlineData("Ihr Code: 482 913", "482913")]
    [InlineData("482913 ist dein Anmeldecode für Beispiel", "482913")]
    [InlineData("G-123456 is your Google verification code.", "123456")]
    [InlineData("Your verification code is 7F3K9Q", "7F3K9Q")]
    [InlineData("mTAN 004711 für die Überweisung über 250,00 EUR", "004711")]
    [InlineData("Beispielbank\nTAN: 123-456, gültig 5 Minuten", "123456")]
    [InlineData("Your login code: 2024", "2024")] // direkt am Wort: kein Jahr
    [InlineData("Einmalpasswort 88442211. Gib es nicht weiter.", "88442211")]
    [InlineData("Use code 5521 to sign in", "5521")]
    [InlineData("Your verification code for the account ending in 4821 is 739214", "739214")]
    [InlineData("Dein Code für die Karte mit den Endziffern 1234 lautet 567890", "567890")]
    [InlineData("Ihre TAN für Auftrag 48213377 lautet 567890", "567890")]
    [InlineData("Dein Code für dein Konto: 482913", "482913")]
    [InlineData("Dein Code:482913", "482913")]
    [InlineData("TAN:123456", "123456")]
    [InlineData("Dein Verifikationscode lautet 482913", "482913")]
    [InlineData("Freischaltcode: 482913", "482913")]
    [InlineData("pushTAN: 482913", "482913")]
    [InlineData("Enter this code to sign in to your account: 552187", "552187")]
    public void Gefunden(string text, string code) => Assert.Equal(code, LoginCode.Find(text.Split('\n')));

    [Theory]
    [InlineData("Treffen um 14:30, Raum 1234")]
    [InlineData("Dein Paket 123456789 ist unterwegs")]
    [InlineData("Gutscheincode SOMMER24 bis morgen")]
    [InlineData("Mit dem Rabattcode 123456 sparen")]
    [InlineData("Claude Code: 1234 Zeilen geändert")]
    [InlineData("Build failed, exit code 1234")]
    [InlineData("Code der Firma geprüft: Rechnung über 1234 €")]
    [InlineData("Postal code 10115")]
    [InlineData("Use code SAVE20 at checkout for 20% off")]
    [InlineData("Mit dem Code SOMMER24 sparst du heute 20 %")]
    [InlineData("Ticket 48213: Code prüfen")]
    [InlineData("Code review requested for 48213")]
    [InlineData("Fehlercode 0x80070490")]
    [InlineData("Der Code wurde geändert. Das neue Programm erscheint im Frühjahr, vermutlich 2027")]
    [InlineData("Anruf von +49 30 123456, Code angefordert")]
    [InlineData("")]
    public void KeinCode(string text) => Assert.Null(LoginCode.Find([text]));

    [Fact]
    public void NurNeueMeldungen()
    {
        var now = DateTimeOffset.Now;
        var all = new[] { (1u, now.AddSeconds(-5)), (2u, now.AddSeconds(-1)), (3u, now.AddHours(-2)) };
        Assert.Equal([2u], NotificationWatch.Fresh(all, [1u], now));
    }
}

public class SystemLoadTests
{
    [Fact]
    public void Rechnen()
    {
        Assert.Equal(25, SystemLoad.Busy(75, 100));
        Assert.Equal(0, SystemLoad.Busy(0, 0));
        Assert.Equal(500, SystemLoad.PerSecond(1000, 2000, 2000));
        Assert.Equal(0, SystemLoad.PerSecond(-1, 2000, 2000));  // erste Messung
        Assert.Equal(0, SystemLoad.PerSecond(5000, 100, 2000)); // Zähler neu begonnen
        L.Init("de");
        Assert.Equal("1,5 GB", SystemLoad.Size(1.5 * (1 << 30)));
        Assert.Equal("16 GB", SystemLoad.Size(16.0 * (1 << 30)));
        Assert.Equal("1,0 MB", SystemLoad.Size(1000 * 1024));
        Assert.Equal("0 KB/s", SystemLoad.Speed(200));
    }

    [Fact]
    public void MisstDiesenPc()
    {
        using var got = new ManualResetEventSlim();
        LoadSample? s = null;
        int n = 0;
        Action<LoadSample> l = x => { if (++n < 2) return; s = x; got.Set(); };
        SystemLoad.Add(l, details: true);
        try { Assert.True(got.Wait(15000)); } finally { SystemLoad.Remove(l, details: true); }
        Assert.InRange(s!.Cpu, 0, 100);
        Assert.InRange(s.Memory, 1, 100);
        Assert.InRange(s.Disk, 0, 100);
        Assert.Contains(s.Drives, d => d.Name == "C:" && d.Total > d.Free && d.Free > 0);
        Assert.NotEmpty(s.Programs);
        Assert.All(s.Programs, p => { Assert.NotEmpty(p.Name); Assert.InRange(p.Cpu, 0, 100); Assert.True(p.Memory >= 0); }); // 0: Windows verrät ihn nicht (vmmem)
        Assert.Null(SystemLoad.Last);
    }
}

public class CalendarTests
{
    private static string Wrap(string body) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:Arbeit\\, privat\r\n" + body.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\nEND:VCALENDAR\r\n";
    private static string Event(string body) => "BEGIN:VEVENT\nUID:a\nSUMMARY:T\n" + body + "\nEND:VEVENT";
    private static DateTime D(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    private static List<CalendarEntry> Read(string body, string from, string to) => Ics.Parse(Wrap(body)).Between(D(from), D(to), "#fff").OrderBy(e => e.Start).ToList();
    private static string Days(string rule, string start, string to) =>
        string.Join(" ", Recurrence.Parse(rule)!.From(D(start), D(to), t => t).Select(d => d.ToString("MM-dd")));

    [Theory]
    [InlineData("FREQ=DAILY;COUNT=3", "2026-01-30", "2027-01-01", "01-30 01-31 02-01")]
    [InlineData("FREQ=DAILY;INTERVAL=10;UNTIL=20260125", "2026-01-05", "2027-01-01", "01-05 01-15 01-25")]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,WE;COUNT=5", "2026-01-07", "2027-01-01", "01-07 01-12 01-14 01-19 01-21")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,SU;WKST=MO;COUNT=4", "1997-08-05", "1998-01-01", "08-05 08-10 08-19 08-24")] // Beispiele aus RFC 5545
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,SU;WKST=SU;COUNT=4", "1997-08-05", "1998-01-01", "08-05 08-17 08-19 08-31")]
    [InlineData("FREQ=MONTHLY;BYDAY=1FR;COUNT=3", "1997-09-05", "1998-01-01", "09-05 10-03 11-07")]
    [InlineData("FREQ=MONTHLY;BYDAY=-2MO;COUNT=3", "1997-09-22", "1998-01-01", "09-22 10-20 11-17")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=3", "2026-01-31", "2027-01-01", "01-31 02-28 03-31")]
    [InlineData("FREQ=MONTHLY;COUNT=3", "2026-01-31", "2027-01-01", "01-31 03-31 05-31")]
    [InlineData("FREQ=MONTHLY;BYDAY=FR;BYMONTHDAY=13", "1998-02-13", "1998-12-31", "02-13 03-13 11-13")]
    [InlineData("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3", "2026-01-30", "2027-01-01", "01-30 02-27 03-31")]
    [InlineData("FREQ=YEARLY;COUNT=2", "2024-02-29", "2035-01-01", "02-29 02-29")]
    [InlineData("FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU;COUNT=2", "2026-03-29", "2035-01-01", "03-29 03-28")]
    [InlineData("FREQ=YEARLY;BYDAY=20MO;COUNT=3", "1997-05-19", "2005-01-01", "05-19 05-18 05-17")]
    [InlineData("FREQ=YEARLY;INTERVAL=2147483647", "2026-01-01", "2030-01-01", "01-01")]
    public void Wiederholung(string rule, string start, string to, string days) => Assert.Equal(days, Days(rule, start, to));

    [Theory]
    [InlineData("FREQ=HOURLY")]
    [InlineData("FREQ=YEARLY;BYWEEKNO=20")]
    [InlineData("INTERVAL=2")]
    [InlineData("FREQ=DAILY;INTERVAL=0")]
    public void UnbekannteRegel(string rule) => Assert.Null(Recurrence.Parse(rule));

    [Fact]
    public void ZeitenUndText()
    {
        var c = Read("BEGIN:VEVENT\nUID:1\nSUMMARY:Lang\n er Titel\\, mit Komma\nLOCATION;LANGUAGE=\"de:x\":Raum 1\\nBerlin\nDTSTART:20260710T080000Z\nDTEND:20260710T093000Z\n"
            + "BEGIN:VALARM\nSUMMARY:Falsch\nDURATION:PT5M\nEND:VALARM\nEND:VEVENT", "2026-07-01", "2026-08-01");
        var e = Assert.Single(c);
        Assert.Equal("Langer Titel, mit Komma", e.Title);
        Assert.Equal("Raum 1 Berlin", e.Place);
        Assert.Equal(new DateTime(2026, 7, 10, 8, 0, 0, DateTimeKind.Utc).ToLocalTime(), e.Start);
        Assert.Equal(TimeSpan.FromMinutes(90), e.End - e.Start);
        Assert.Equal("Arbeit, privat", Ics.Parse(Wrap("")).Name);
    }

    [Fact]
    public void GanztaegigUeberMehrereTage()
    {
        const string body = "DTSTART;VALUE=DATE:20260710\nDTEND;VALUE=DATE:20260713";
        Assert.Single(Read(Event(body), "2026-07-12", "2026-07-13"));
        Assert.Empty(Read(Event(body), "2026-07-13", "2026-07-14")); // DTEND zählt nicht mehr dazu
        Assert.True(Assert.Single(Read(Event("DTSTART;VALUE=DATE:20260710"), "2026-07-10", "2026-07-11")).AllDay);
    }

    [Fact]
    public void ZoneBleibtUeberDieZeitumstellung()
    {
        // 9 Uhr in New York, vor und nach der dortigen Umstellung (8. März 2026)
        var c = Read(Event("DTSTART;TZID=America/New_York:20260302T090000\nDURATION:PT1H\nRRULE:FREQ=WEEKLY;COUNT=2"), "2026-03-01", "2026-04-01");
        Assert.Equal(new[] { new DateTime(2026, 3, 2, 14, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 9, 13, 0, 0, DateTimeKind.Utc) }, c.Select(e => e.Start.ToUniversalTime()));
    }

    [Fact]
    public void AusnahmenUndVerschobeneTermine()
    {
        const string series = "BEGIN:VEVENT\nUID:s\nSUMMARY:Serie\nDTSTART;TZID=Europe/Berlin:20260601T100000\nDTEND;TZID=Europe/Berlin:20260601T110000\nRRULE:FREQ=DAILY;COUNT=5\nEXDATE;TZID=Europe/Berlin:20260602T100000\nEND:VEVENT\n"
            + "BEGIN:VEVENT\nUID:s\nSUMMARY:Verschoben\nRECURRENCE-ID:20260603T080000Z\nDTSTART;TZID=Europe/Berlin:20260603T150000\nDTEND;TZID=Europe/Berlin:20260603T160000\nEND:VEVENT\n"
            + "BEGIN:VEVENT\nUID:s\nSTATUS:CANCELLED\nRECURRENCE-ID;TZID=Europe/Berlin:20260604T100000\nDTSTART;TZID=Europe/Berlin:20260604T100000\nEND:VEVENT";
        Assert.Equal("Serie Verschoben Serie", string.Join(" ", Read(series, "2026-06-01", "2026-07-01").Select(e => e.Title)));
    }

    [Fact]
    public void EigeneZeitzone()
    {
        const string zone = "BEGIN:VTIMEZONE\nTZID:Customized Time Zone\nBEGIN:STANDARD\nDTSTART:16010101T030000\nTZOFFSETFROM:-0400\nTZOFFSETTO:-0500\nEND:STANDARD\nBEGIN:DAYLIGHT\nDTSTART:16010101T020000\nTZOFFSETFROM:-0500\nTZOFFSETTO:-0400\nEND:DAYLIGHT\nEND:VTIMEZONE\n";
        var e = Assert.Single(Read(zone + Event("DTSTART;TZID=Customized Time Zone:20260115T090000"), "2026-01-01", "2026-02-01"));
        Assert.Equal(new DateTime(2026, 1, 15, 14, 0, 0, DateTimeKind.Utc), e.Start.ToUniversalTime());
        e = Assert.Single(Read(zone + Event("DTSTART;TZID=Customized Time Zone:20260715T090000"), "2026-07-01", "2026-08-01"));
        Assert.Equal(new DateTime(2026, 7, 15, 13, 0, 0, DateTimeKind.Utc), e.Start.ToUniversalTime());
    }

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20200301\nRRULE:FREQ=YEARLY;UNTIL=99991231", 1)]
    [InlineData("DTSTART;VALUE=DATE:00010101\nRRULE:FREQ=WEEKLY;WKST=SU", null)]
    [InlineData("DTSTART:20260301T100000Z\nDURATION:P9999999D", null)]
    [InlineData("DTSTART:99991231T235959Z\nDURATION:P2D", 0)]
    [InlineData("DTSTART:20260301T100000Z\nRRULE:FREQ=MONTHLY;BYMONTH=2;BYMONTHDAY=31;COUNT=5", 1)]
    public void UnsinnigeAngabenStoerenNicht(string body, int? count)
    {
        var c = Read(Event(body) + "\n" + Event("DTSTART;VALUE=DATE:20260301").Replace("UID:a", "UID:b"), "2026-02-28", "2026-03-02");
        Assert.Contains(c, e => e.AllDay && e.Start == D("2026-03-01"));
        if (count is { } n) Assert.Equal(n + 1, c.Count);
    }

    [Theory]
    [InlineData("FREQ=DAILY;INTERVAL=3", "2001-01-01")]
    [InlineData("FREQ=WEEKLY;INTERVAL=3;BYDAY=MO,FR;WKST=SU", "2001-01-01")]
    [InlineData("FREQ=MONTHLY;INTERVAL=5;BYDAY=2TU", "2001-01-09")]
    [InlineData("FREQ=YEARLY;INTERVAL=5;BYMONTH=6;BYMONTHDAY=3", "2001-06-03")]
    public void VorspulenAendertNichts(string rule, string start)
    {
        var (from, to) = (D("2026-01-01"), D("2028-01-01"));
        var r = Recurrence.Parse(rule)!;
        var all = r.From(D(start), to, t => t).Where(d => d >= from).ToList();
        Assert.NotEmpty(all);
        Assert.Equal(all, r.From(D(start), to, t => t, from).Where(d => d >= from));
    }

    [Fact]
    public void GrosserKalenderIstSchnell()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 3000; i++)
            sb.Append($"BEGIN:VEVENT\nUID:{i}\nSUMMARY:T{i}\nDTSTART;TZID=Europe/Berlin:2012010{i % 9 + 1}T090000\nDURATION:PT1H\nRRULE:FREQ=WEEKLY{(i % 3 == 0 ? ";UNTIL=20140101T000000Z" : "")}\nEXDATE;TZID=Europe/Berlin:20260706T090000\nEND:VEVENT\n");
        var c = Ics.Parse(Wrap(sb.ToString().TrimEnd()));
        c.Between(D("2026-06-29"), D("2026-08-10"), "");
        var w = System.Diagnostics.Stopwatch.StartNew();
        Assert.NotEmpty(c.Between(D("2026-06-29"), D("2026-08-10"), ""));
        Assert.True(w.ElapsedMilliseconds < 400, $"{w.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData("webcal://example.org/a.ics", "https://example.org/a.ics")]
    [InlineData(" https://example.org/a.ics ", "https://example.org/a.ics")]
    [InlineData("example.org", null)]
    [InlineData("file:///C:/a.ics", null)]
    [InlineData("javascript:alert(1)", null)]
    public void Adresse(string text, string? url) => Assert.Equal(url, CalendarStore.Address(text));

    [Fact]
    public void KeinKalender() => Assert.Throws<FormatException>(() => Ics.Parse("<html></html>"));
}

[Collection("Datenordner")]
public class CalendarExportTests
{
    [Fact]
    public void AdressenNichtImExport()
    {
        Directory.CreateDirectory(Config.Folder);
        new Config { DockOpacity = 33, Calendars = { new CalendarFeed { Url = "https://example.org/geheim.ics", Name = "A" } } }.Save();
        string file = Path.Combine(Path.GetTempPath(), $"gb-test-{Guid.NewGuid():N}.glassbar");
        try
        {
            SettingsTransfer.Export(file);
            using (var zip = ZipFile.OpenRead(file))
            using (var r = new StreamReader(zip.GetEntry("config.json")!.Open()))
                Assert.DoesNotContain("geheim", r.ReadToEnd());
            Assert.Null(SettingsTransfer.Prepare(file));
            SettingsTransfer.ApplyPending();
            Assert.Equal("https://example.org/geheim.ics", Assert.Single(Config.Load().Calendars).Url); // die eigenen bleiben
        }
        finally { File.Delete(file); }
    }
}
