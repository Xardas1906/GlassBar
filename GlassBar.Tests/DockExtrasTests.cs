using System.Numerics;
using System.Text.Json;

namespace GlassBar.Tests;

public class DockExtrasTests
{
    [Theory]
    [InlineData(10, 46, 460, 10)]  // passt genau: kein „Mehr“-Knopf
    [InlineData(10, 46, 459, 8)]   // ein Platz geht an den Knopf
    [InlineData(20, 46, 500, 9)]
    [InlineData(5, 46, 10, 1)]     // kaum Platz: eins bleibt immer
    [InlineData(0, 46, 500, 0)]
    public void WieVielePassen(int count, double slot, double room, int fit) => Assert.Equal(fit, TaskbarWindow.Fit(count, slot, room));

    [Theory]
    [InlineData(1f, 0f, 0f)]
    [InlineData(0f, 0f, 1f)]
    [InlineData(0.05f, 0.05f, 0.2f)]
    [InlineData(0.5f, 0.5f, 0.5f)]
    public void FarbenBleibenLesbar(float r, float g, float b)
    {
        var a = GlassColors.AccentOf(new Vector3(r, g, b));
        var glass = GlassColors.GlassOf(new Vector3(r, g, b));
        double L(System.Windows.Media.Color c) => GlassColors.Luminance(new Vector3(c.R / 255f, c.G / 255f, c.B / 255f));
        Assert.True(L(a) > 0.28, $"Akzent zu dunkel: {a}");
        Assert.True((1.05) / (L(glass) + 0.05) > 7, $"Glas zu hell für weiße Schrift: {glass}");
    }

    private const string Json = """
        {"utc_offset_seconds":7200,
         "current":{"temperature_2m":12.4,"apparent_temperature":10,"weather_code":61,"is_day":1,"precipitation":0.4,"wind_speed_10m":14.2,"relative_humidity_2m":81},
         "hourly":{"time":["2026-06-01T21:00","2026-06-01T22:00","2026-06-01T23:00","2026-06-02T00:00"],"temperature_2m":[14,13,null,11],"weather_code":[3,61,61,0],"is_day":[1,0,0,0],"precipitation_probability":[10,60,null,0]},
         "daily":{"time":["2026-06-01","2026-06-02","2026-06-03"],"weather_code":[61,3,null],"temperature_2m_max":[18.5,20,null],"temperature_2m_min":[9,10,null],"precipitation_probability_max":[70,null,null]}}
        """;

    [Fact]
    public void VorhersageInOrtszeit()
    {
        var w = new WeatherService();
        using var doc = JsonDocument.Parse(Json);
        w.Parse(doc.RootElement);
        Assert.Equal((12.4, 18.5, 9.0, 70, 81), (w.Temperature, w.High, w.Low, w.RainChance, w.Humidity));
        // 20:30 UTC = 22:30 in der Stadt: die laufende Stunde zählt mit, die ohne Wert fehlt
        Assert.Equal(new[] { 22, 0 }, w.NextHours(new DateTime(2026, 6, 1, 20, 30, 0), 8).Select(h => h.Time.Hour));
        Assert.Equal(2, w.NextDays(new DateTime(2026, 6, 1, 20, 30, 0)).Count);
        // 22:30 UTC: in der Stadt ist schon der nächste Tag
        Assert.Equal(2, w.NextDays(new DateTime(2026, 6, 1, 22, 30, 0)).Single().Date.Day);
    }

    [Fact]
    public void UnvollständigeAntwortLässtAlteWerteStehen()
    {
        var w = new WeatherService();
        using (var doc = JsonDocument.Parse(Json)) w.Parse(doc.RootElement);
        using var bad = JsonDocument.Parse("""{"current":{"temperature_2m":5},"daily":{}}""");
        Assert.ThrowsAny<Exception>(() => w.Parse(bad.RootElement));
        Assert.Equal(12.4, w.Temperature);
    }
}
