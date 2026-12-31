using System.Drawing;

namespace GlassBar.Tests;

public class WindowsAndUpdateTests
{
    [Theory]
    [InlineData(true, false, 1, "Healthy")]
    [InlineData(false, false, 30, "Wait")]
    [InlineData(false, false, 50, "Failed")]   // gar nicht gestartet
    [InlineData(false, true, 100, "Wait")]
    [InlineData(false, true, 200, "Failed")]   // hängt
    public void UrteilÜberNeueVersion(bool healthy, bool running, int seconds, string expected) =>
        Assert.Equal(expected, UpdateGuard.Judge(healthy, running, TimeSpan.FromSeconds(seconds)).ToString());

    [Fact]
    public void KopieNimmtNurEigeneDateienUndStelltSieWiederHer()
    {
        var root = Directory.CreateTempSubdirectory("gb-guard").FullName;
        try
        {
            string old = Directory.CreateDirectory(Path.Combine(root, "alt")).FullName, now = Directory.CreateDirectory(Path.Combine(root, "neu")).FullName;
            foreach (var n in new[] { "GlassBar.exe", "GlassBar.dll", "GlassBar.deps.json", "fremd.exe", "urlaub.jpg", "ok.txt" }) File.WriteAllText(Path.Combine(old, n), "alt");
            File.WriteAllText(Path.Combine(now, "GlassBar.dll"), "neu");
            File.WriteAllText(Path.Combine(now, "urlaub.jpg"), "neu");
            UpdateGuard.Restore(old, now);
            Assert.Equal("alt", File.ReadAllText(Path.Combine(now, "GlassBar.dll")));
            Assert.Equal("neu", File.ReadAllText(Path.Combine(now, "urlaub.jpg")));
            Assert.False(File.Exists(Path.Combine(now, "fremd.exe")));
            Assert.False(File.Exists(Path.Combine(now, "ok.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void GezogenesFensterBleibtInDerArbeitsfläche()
    {
        var area = new Rectangle(987, -1080, 1920, 1040);
        Assert.Equal(new Rectangle(1500, -716, 800, 600), WindowDrag.Place(new Size(800, 600), new Point(1900, -700), area));
        var corner = WindowDrag.Place(new Size(800, 600), new Point(2900, -45), area);
        Assert.True(area.Contains(corner));
        Assert.Equal(area, WindowDrag.Place(new Size(4000, 3000), new Point(1500, -500), area)); // größer als der Bildschirm
    }

    [Fact]
    public void StreifenLiegtUntenAmBildschirm()
    {
        var r = ReservedSpace.Strip(new Rectangle(987, -1080, 1920, 1080), 70);
        Assert.Equal((987, -70, 2907, 0), (r.Left, r.Top, r.Right, r.Bottom));
    }

    [Fact]
    public void VerlaufseintragWirdGekürzt()
    {
        Assert.Equal("a\nb\nc", ClipboardFlyout.Shorten("  a\r\n\r\n b \n c\n d"));
        Assert.Equal(301, ClipboardFlyout.Shorten(new string('x', 5000)).Length);
    }

    [Theory]
    [InlineData("C:/Riot Games/League of Legends/LeagueClient.exe", @"C:\Riot Games\League of Legends\LeagueClient.exe")]
    [InlineData("\"C:\\Program Files (x86)\\Steam\\steam.exe\"", @"C:\Program Files (x86)\Steam\steam.exe")]
    [InlineData("\"C:\\a.exe\" --app-id=1", null)]
    [InlineData("a.exe", null)]
    [InlineData("C:/a.bat", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void StartbefehlEinesFensters(string? cmd, string? path) => Assert.Equal(path, JumpList.RelaunchPath(cmd));
}
