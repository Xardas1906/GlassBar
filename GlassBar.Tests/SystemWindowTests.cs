using System.Xml.Linq;

namespace GlassBar.Tests;

public class SystemWindowTests
{
    [Theory]
    [InlineData(0, 3, 7, 1, 1)]    // nur eine Zeile: seitlich
    [InlineData(0, 3, 7, -1, 2)]
    [InlineData(1, 10, 4, 1, 5)]   // gleiche Spalte darunter
    [InlineData(5, 10, 4, -1, 1)]
    [InlineData(1, 10, 4, -1, 1)]  // oben bleibt oben
    [InlineData(7, 10, 4, 1, 9)]   // letzte Zeile kürzer: ihr letztes Fenster
    [InlineData(8, 10, 4, 1, 8)]   // unten bleibt unten
    public void FensterwechselZeilen(int index, int count, int perRow, int dir, int expected) =>
        Assert.Equal(expected, SwitcherFlyout.RowStep(index, count, perRow, dir));

    [Theory]
    [InlineData("", true)]
    [InlineData("uber TEST", true)]
    [InlineData("test xyz", false)]
    public void ZwischenablageSuche(string query, bool expected) =>
        Assert.Equal(expected, ClipboardFlyout.Matches(query, StartSearch.Fold("Ein Test über etwas")));

    [Fact]
    public void MikrofonInBenutzung()
    {
        var boot = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
        long start = boot.AddHours(1).ToFileTimeUtc();
        Assert.True(PrivacyWatch.InUse(start, 0L, boot));
        Assert.False(PrivacyWatch.InUse(start, start + 1, boot));
        Assert.False(PrivacyWatch.InUse(0L, 0L, boot));
        Assert.False(PrivacyWatch.InUse(null, null, boot));
        Assert.False(PrivacyWatch.InUse(boot.AddHours(-1).ToFileTimeUtc(), 0L, boot)); // Rest eines Absturzes
    }

    [Fact]
    public void FensterNachBenutzung()
    {
        IntPtr top = 1, a = 2, b = 3, min = 4;
        // „top“ ist immer im Vordergrund, zuletzt benutzt wurden a und b
        var order = WindowList.Order(new() { top, a, b, min }, new() { a, min, b }, a, w => w == min);
        Assert.Equal(new[] { a, b, top, min }, order);
    }

    [Fact]
    public void TastenwiederholungÜberZeitüberlauf()
    {
        Assert.True(WinKeyHook.IsRepeat(1000, 1500));
        Assert.False(WinKeyHook.IsRepeat(1000, 5000));
        Assert.True(WinKeyHook.IsRepeat(uint.MaxValue - 10, 20));
    }

    [Fact]
    public void AusschaltenNurMitRückfrage()
    {
        var ask = StartActions.All.Where(a => a.Confirm != null).Select(a => a.Glyph).ToArray();
        Assert.Equal(new[] { "\uE777", "\uE7E8", "\uF3B1" }, ask);
    }

    [Fact]
    public void SucheVerträgtHalbeEmojis() => Assert.StartsWith("text", StartSearch.Fold("Text \uD83D"));

    [Theory]
    [InlineData(0.8f, true, "\uE74F")]
    [InlineData(0f, false, "\uE74F")]
    [InlineData(0.2f, false, "\uE993")]
    [InlineData(0.5f, false, "\uE994")]
    [InlineData(0.9f, false, "\uE767")]
    public void LautstärkeSymbol(float volume, bool muted, string glyph) => Assert.Equal(glyph, SoundWatch.Glyph(volume, muted));

    [Fact]
    public void ExplorerWirdNieBeendet()
    {
        Assert.True(TaskEnd.Protected("explorer"));
        Assert.True(TaskEnd.Protected("applicationframehost"));
        Assert.True(TaskEnd.Protected(null));
        Assert.False(TaskEnd.Protected("notepad"));
        Assert.Empty(TaskEnd.Processes(new[] { IntPtr.Zero }));
    }

    [Theory]
    [InlineData(2026, 12, DayOfWeek.Monday, "2026-11-30")]
    [InlineData(2026, 6, DayOfWeek.Monday, "2026-06-01")]
    [InlineData(2026, 11, DayOfWeek.Sunday, "2026-11-01")]
    [InlineData(2026, 2, DayOfWeek.Monday, "2026-01-26")]
    public void KalenderBeginntAmWochenanfang(int y, int m, DayOfWeek start, string expected) =>
        Assert.Equal(DateTime.Parse(expected), CalendarFlyout.FirstCell(new DateTime(y, m, 1), start));

    [Fact]
    public void WlanProfilMitSonderzeichen()
    {
        var x = XDocument.Parse(Wlan.ProfileXml("Café & <Gäste>", 7, 4, "a<b>&\"c'1"));
        string V(string n) => x.Descendants().First(e => e.Name.LocalName == n).Value;
        Assert.Equal("Café & <Gäste>", V("name"));
        Assert.Equal("a<b>&\"c'1", V("keyMaterial"));
        Assert.Equal("WPA2PSK", V("authentication"));
        Assert.Equal(Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes("Café & <Gäste>")), V("hex"));
    }

    [Theory]
    [InlineData(1, "open", "none")]
    [InlineData(9, "WPA3SAE", "AES")]
    [InlineData(10, "OWE", "AES")]
    public void WlanVerschlüsselung(int auth, string a, string e)
    {
        string xml = Wlan.ProfileXml("x", auth, 4, null);
        Assert.Contains($"<authentication>{a}</authentication><encryption>{e}</encryption>", xml);
        Assert.DoesNotContain("sharedKey", xml);
    }

    [Theory]
    [InlineData(7, true, false, true, false)]   // WPA2, neu: Kennwort
    [InlineData(7, true, true, false, false)]   // gespeichert
    [InlineData(6, true, false, false, true)]   // Firmennetz
    [InlineData(1, false, false, false, false)] // offen
    public void WasEinNetzBraucht(int auth, bool secured, bool known, bool password, bool windows)
    {
        var n = new Wlan.Network("x", "", 50, secured, auth, 4, false, known);
        Assert.Equal((password, windows), (n.NeedsPassword, n.NeedsWindows));
    }
}
