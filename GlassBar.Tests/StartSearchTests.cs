namespace GlassBar.Tests;

public class StartSearchTests
{
    [Theory]
    [InlineData("2+3*4", 14)]
    [InlineData("(1,5 + 2.5) * 2", 8)]
    [InlineData("-2^2", -4)]
    [InlineData("2^3^2", 512)]
    [InlineData("15 % von 80", 12)]
    [InlineData("3x4", 12)]
    [InlineData("1.234,50 + 1", 1235.5)]
    [InlineData("1.234.567 + 0", 1234567)]
    [InlineData("10 / 4 =", 2.5)]
    public void Rechnet(string text, double expected) => Assert.Equal(expected, StartSearch.Calculate(text)!.Value, 9);

    [Theory]
    [InlineData("42")]
    [InlineData("7-zip")]
    [InlineData("1/0")]
    [InlineData("2+")]
    [InlineData("(2+3")]
    [InlineData("chrome")]
    public void KeineRechnung(string text) => Assert.Null(StartSearch.Calculate(text));

    [Theory]
    [InlineData("timer 10", 600)]
    [InlineData("timer 90s", 90)]
    [InlineData("timer 5 min", 300)]
    [InlineData("timer 1h 30m", 5400)]
    [InlineData("Timer 1 h 30", 5400)]
    [InlineData("timer", null)]
    [InlineData("timer 0", null)]
    [InlineData("timer abc", null)]
    public void Timer(string text, int? seconds) => Assert.Equal(seconds, (int?)StartSearch.ParseTimer(text)?.TotalSeconds);

    [Theory]
    [InlineData("chr", "Google Chrome")]
    [InlineData("vsc", "Visual Studio Code")]
    [InlineData("studio vis", "Visual Studio Code")]
    [InlineData("spotfy", "Spotify")]
    [InlineData("chorme", "Google Chrome")]
    [InlineData("uber", "Übersicht")]
    public void Findet(string q, string name) => Assert.True(StartSearch.Score(q, name) > 0);

    [Fact]
    public void ReihenfolgeUndNichtTreffer()
    {
        StartItem App(string n) => new() { Name = n, Path = n };
        var apps = new[] { App("Adobe Paint Tool"), App("Paint"), App("Spotify"), App("Paint 3D") };
        Assert.Equal(new[] { "Paint", "Paint 3D", "Adobe Paint Tool" }, StartSearch.Find("paint", apps, 5).Select(a => a.Name));
        Assert.Empty(StartSearch.Find("xyz", apps, 5));
        // oft benutzt gewinnt unter ähnlich guten Treffern
        Assert.Equal("Paint 3D", StartSearch.Find("pai", apps, 5, i => i.Name == "Paint 3D" ? 20 : 0)[0].Name);
    }

    [Fact]
    public void DateiabfrageLässtSichNichtVerändern()
    {
        Assert.Equal("CONTAINS(System.FileName,'\"rechnung*\" AND \"2026*\"')", StartSearch.FileCondition("rechnung 2026"));
        Assert.DoesNotContain("'')", StartSearch.FileCondition("abc') OR 1=1 --")!);
        Assert.Null(StartSearch.FileCondition("a'"));
    }

    [Fact]
    public void AdressenUndSeiten()
    {
        Assert.Equal("https://github.com/glassbar", StartSearch.ParseUrl("github.com/glassbar"));
        Assert.Null(StartSearch.ParseUrl("notiz.txt"));
        Assert.Equal("https://www.youtube.com/results?search_query=lo-fi%20beats", StartSearch.ParseSite("yt lo-fi beats")!.Value.Url);
        Assert.Null(StartSearch.ParseSite("yt "));
    }

    [Theory]
    [InlineData("notepad", "Editor", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App")]
    [InlineData("calc", "Rechner", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")]
    [InlineData("cmd", "Eingabeaufforderung", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe")]
    public void FindetÜberDieKennung(string q, string name, string id) => Assert.True(StartSearch.Score(q, name, StartApps.KeywordsOf(id)) > 0);

    [Fact]
    public void SteamDateiLesen() =>
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\Spiele" },
            StartApps.VdfValues("\"0\" { \"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\" } \"1\" { \"path\" \"D:\\\\Spiele\" }", "path"));

    // 8 Kacheln zu 100 × 88 in 6 Spalten: zwei in der zweiten Zeile
    [Theory]
    [InlineData(50, 40, 0)]
    [InlineData(250, 40, 2)]
    [InlineData(150, 130, 7)]
    [InlineData(550, 130, 7)]   // leerer Platz: der letzte
    [InlineData(-30, -200, 0)]
    [InlineData(900, 20, 5)]
    [InlineData(50, 2000, 6)]
    public void PlatzUnterDerMaus(double x, double y, int slot) => Assert.Equal(slot, StartPins.Slot(x, y, 6, 100, 88, 8));

    [Theory]
    [InlineData(0, 2, "bcad")]
    [InlineData(3, 0, "dabc")]
    [InlineData(1, 1, "abcd")]
    [InlineData(0, 3, "bcda")]
    public void AngeheftetesVerschieben(int from, int to, string expected)
    {
        var l = "abcd".ToList();
        StartPins.Move(l, from, to);
        Assert.Equal(expected, string.Concat(l));
    }

    [Fact]
    public void JederPlatzLiegtUnterSeinerMitte()
    {
        for (int i = 0; i < 8; i++)
        {
            var p = StartPins.Place(i, 6, 100, 88);
            Assert.Equal(i, StartPins.Slot(p.X + 50, p.Y + 44, 6, 100, 88, 8));
        }
    }
}
