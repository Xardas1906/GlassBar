using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlassBar;

/// <summary>
/// Wetter von Open-Meteo (kostenlos, ohne Konto) – dieselbe Quelle wie im Hintergrund „Still“.
/// Die Stadt kommt aus den GlassBar-Einstellungen oder, wenn dort leer, aus Wallpaper Engine.
/// </summary>
public class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public string Place { get; private set; } = "";
    public double Temperature { get; private set; }
    public double FeelsLike { get; private set; }
    public double High { get; private set; }
    public double Low { get; private set; }
    public int RainChance { get; private set; }
    public int Code { get; private set; }
    public bool IsDay { get; private set; } = true;
    /// <summary>Niederschlag gerade in mm (je Stunde), −1 = unbekannt.</summary>
    public double Precipitation { get; private set; } = -1;
    public bool HasData { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public string? Error { get; private set; }

    public double Wind { get; private set; }
    public int Humidity { get; private set; }

    /// <summary>Vorhersage für eine Stunde (Ortszeit der Stadt).</summary>
    public readonly record struct Hour(DateTime Time, double Temperature, int Code, bool IsDay, int Rain);
    /// <summary>Vorhersage für einen Tag.</summary>
    public readonly record struct Day(DateTime Date, double High, double Low, int Code, int Rain);
    private List<Hour> _hours = new();
    private List<Day> _days = new();
    private TimeSpan _offset; // Zeitzone der Stadt

    /// <summary>Die nächsten Stunden ab der laufenden.</summary>
    public List<Hour> NextHours(DateTime utcNow, int count) => _hours.Where(h => h.Time > utcNow + _offset - TimeSpan.FromHours(1)).Take(count).ToList();
    /// <summary>Heute und die folgenden Tage.</summary>
    public List<Day> NextDays(DateTime utcNow) => _days.Where(d => d.Date >= (utcNow + _offset).Date).ToList();

    private string? _geoFor;
    private double _lat, _lon;

    /// <summary>Stadt aus den Eigenschaften des Hintergrunds „Still“ in Wallpaper Engine.</summary>
    public static string WallpaperCity()
    {
        try
        {
            var cfg = @"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\config.json";
            if (!File.Exists(cfg)) return "";
            var m = Regex.Match(File.ReadAllText(cfg), "\"prayerplace\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "";
        }
        catch { return ""; }
    }

    public static string EffectiveCity() =>
        !string.IsNullOrWhiteSpace(App.Config.WeatherCity) ? App.Config.WeatherCity.Trim() : WallpaperCity();

    public async Task<bool> RefreshAsync()
    {
        var city = EffectiveCity();
        if (string.IsNullOrWhiteSpace(city)) { Error = L.T("Keine Stadt festgelegt"); HasData = false; return false; }
        try
        {
            if (_geoFor != city)
            {
                if (!TryParseCoords(city, out _lat, out _lon))
                {
                    var geo = await Http.GetStringAsync(
                        $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language={(L.En ? "en" : "de")}&format=json");
                    using var gd = JsonDocument.Parse(geo);
                    if (!gd.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0)
                    { Error = L.F("„{0}“ nicht gefunden", city); HasData = false; return false; }
                    var r = res[0];
                    _lat = r.GetProperty("latitude").GetDouble();
                    _lon = r.GetProperty("longitude").GetDouble();
                    Place = r.GetProperty("name").GetString() ?? city;
                }
                else Place = city;
                _geoFor = city;
            }

            var inv = CultureInfo.InvariantCulture;
            var url = $"https://api.open-meteo.com/v1/forecast?latitude={_lat.ToString(inv)}&longitude={_lon.ToString(inv)}" +
                      "&current=temperature_2m,apparent_temperature,weather_code,is_day,precipitation,wind_speed_10m,relative_humidity_2m" +
                      "&hourly=temperature_2m,weather_code,is_day,precipitation_probability" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=7";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            Parse(doc.RootElement);
            UpdatedAt = DateTime.Now;
            HasData = true; Error = null;
            return true;
        }
        catch (Exception ex)
        {
            Error = L.T("Wetterdienst nicht erreichbar");
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
    }

    /// <summary>Antwort von Open-Meteo übernehmen. Einzelne Werte können fehlen (null).</summary>
    internal void Parse(JsonElement root)
    {
        static double Num(JsonElement e, double none = 0) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : none;
        static JsonElement[] List(JsonElement e, string name) => e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToArray() : [];
        static DateTime Time(JsonElement e) => DateTime.Parse(e.GetString()!, CultureInfo.InvariantCulture);
        static double At(JsonElement[] a, int i, double none = 0) => i < a.Length ? Num(a[i], none) : none;
        static bool Has(JsonElement[] a, int i) => i < a.Length && a[i].ValueKind == JsonValueKind.Number;

        // Erst alles lesen, dann übernehmen: Eine unvollständige Antwort lässt die alten Werte stehen
        var cur = root.GetProperty("current");
        var daily = root.GetProperty("daily");
        var (dt, dc, dh, dl, dr) = (List(daily, "time"), List(daily, "weather_code"), List(daily, "temperature_2m_max"), List(daily, "temperature_2m_min"), List(daily, "precipitation_probability_max"));
        var days = new List<Day>();
        for (int i = 0; i < dt.Length; i++)
            if (Has(dh, i) && Has(dl, i)) days.Add(new(Time(dt[i]), At(dh, i), At(dl, i), (int)At(dc, i, -1), (int)At(dr, i)));
        var hours = new List<Hour>();
        if (root.TryGetProperty("hourly", out var hourly))
        {
            var (ht, hv, hc, hd, hr) = (List(hourly, "time"), List(hourly, "temperature_2m"), List(hourly, "weather_code"), List(hourly, "is_day"), List(hourly, "precipitation_probability"));
            for (int i = 0; i < ht.Length; i++)
                if (Has(hv, i)) hours.Add(new(Time(ht[i]), At(hv, i), (int)At(hc, i, -1), At(hd, i, 1) == 1, (int)At(hr, i)));
        }
        var (temp, code) = (cur.GetProperty("temperature_2m").GetDouble(), cur.GetProperty("weather_code").GetInt32());

        Temperature = temp;
        Code = code;
        FeelsLike = cur.TryGetProperty("apparent_temperature", out var f) ? Num(f, temp) : temp;
        IsDay = !cur.TryGetProperty("is_day", out var d) || Num(d, 1) == 1;
        Precipitation = cur.TryGetProperty("precipitation", out var pr) ? Num(pr, -1) : -1;
        Wind = cur.TryGetProperty("wind_speed_10m", out var w) ? Num(w) : 0;
        Humidity = cur.TryGetProperty("relative_humidity_2m", out var hu) ? (int)Num(hu) : 0;
        _offset = root.TryGetProperty("utc_offset_seconds", out var o) ? TimeSpan.FromSeconds(Num(o)) : TimeSpan.Zero;
        _days = days;
        _hours = hours;
        High = days.Count > 0 ? days[0].High : temp;
        Low = days.Count > 0 ? days[0].Low : temp;
        RainChance = days.Count > 0 ? days[0].Rain : 0;
    }

    private static bool TryParseCoords(string s, out double lat, out double lon)
    {
        lat = lon = 0;
        var parts = s.Split(',');
        return parts.Length == 2 &&
               double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
               double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lon);
    }

    /// <summary>WMO-Wettercode → deutsche Beschreibung.</summary>
    public string Description => DescriptionFor(Code);
    public static string DescriptionFor(int code) => L.T(code switch
    {
        0 => "Klar",
        1 => "Überwiegend klar",
        2 => "Teilweise bewölkt",
        3 => "Bewölkt",
        45 or 48 => "Nebel",
        51 or 53 or 55 => "Nieselregen",
        56 or 57 => "Gefrierender Nieselregen",
        61 => "Leichter Regen",
        63 => "Regen",
        65 => "Starker Regen",
        66 or 67 => "Gefrierender Regen",
        71 => "Leichter Schneefall",
        73 => "Schneefall",
        75 => "Starker Schneefall",
        77 => "Schneegriesel",
        80 or 81 => "Schauer",
        82 => "Starke Schauer",
        85 or 86 => "Schneeschauer",
        95 => "Gewitter",
        96 or 99 => "Gewitter mit Hagel",
        _ => "Wetter",
    });

    /// <summary>Symbol (Segoe UI Symbol).</summary>
    public string Symbol => SymbolFor(Code, IsDay);
    public static string SymbolFor(int code, bool day) => code switch
    {
        0 or 1 => day ? "\u2600" : "\u263E",   // ☀ / ☾
        2 => day ? "\u26C5" : "\u2601",        // ⛅ / ☁
        3 => "\u2601",                           // ☁
        45 or 48 => "\u2248",                    // ≈
        >= 51 and <= 67 or 80 or 81 or 82 => "\u2602", // ☂
        >= 71 and <= 77 or 85 or 86 => "\u2744",  // ❄
        >= 95 => "\u26A1",                       // ⚡
        _ => "\u2601",
    };
}
