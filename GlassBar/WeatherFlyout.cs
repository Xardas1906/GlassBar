using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static GlassBar.StartFlyout;

namespace GlassBar;

/// <summary>Klick auf das Wetter: jetzt, die nächsten Stunden und die nächsten Tage.</summary>
internal sealed class WeatherFlyout : FlyoutBase
{
    private const int Hours = 8;
    private static readonly FontFamily Symbols = new("Segoe UI Symbol");
    private readonly WeatherService _w;
    private readonly Func<Task> _refresh;
    private readonly StackPanel _root = new() { Width = 344, Margin = new Thickness(18, 14, 18, 16) };
    private bool _loading;

    public WeatherFlyout(WeatherService weather, Func<Task> refresh)
    {
        Title = "GlassBar Wetter";
        _w = weather;
        _refresh = refresh;
        Content = _root;
        Build();
        if (!_w.HasData || DateTime.Now - _w.UpdatedAt > TimeSpan.FromMinutes(10)) Loaded += (_, _) => Reload();
    }

    private async void Reload()
    {
        if (_loading) return;
        _loading = true;
        try { await _refresh(); } finally { _loading = false; }
        if (IsLoaded) Build();
    }

    private static TextBlock Symbol(string text, double size)
    {
        var t = Label(text, size, "Fg");
        t.FontFamily = Symbols; t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    private static string Degrees(double v) => $"{Math.Round(v):0}°".Replace("-0°", "0°");

    private void Build()
    {
        _root.Children.Clear();

        var again = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = Glyph("\uE72C", 13), ToolTip = L.T("Aktualisieren") };
        System.Windows.Automation.AutomationProperties.SetName(again, L.T("Aktualisieren"));
        again.MouseEnter += (_, _) => again.Background = Theme.Get("Hover");
        again.MouseLeave += (_, _) => again.Background = Brushes.Transparent;
        again.MouseLeftButtonUp += (_, _) => Reload();
        DockPanel.SetDock(again, Dock.Right);
        var place = Label(_w.HasData ? _w.Place : L.T("Wetter"), 14, "Fg"); place.FontWeight = FontWeights.SemiBold;
        _root.Children.Add(new DockPanel { Children = { again, place } });

        if (!_w.HasData)
        {
            bool city = string.IsNullOrWhiteSpace(WeatherService.EffectiveCity());
            var why = Label(_w.Error ?? L.T("Wird geladen …"), 13, "FgSub"); why.TextWrapping = TextWrapping.Wrap; why.Margin = new Thickness(0, 10, 0, 6);
            if (city || _w.Error != null)
            {
                why.Text += ". " + L.T("Hier klicken, um die Stadt zu ändern.");
                why.Background = Brushes.Transparent;
                why.MouseLeftButtonUp += (_, _) => { SafeClose(); SettingsWindow.ShowSingle("SecWeather"); };
            }
            _root.Children.Add(why);
            return;
        }

        // Jetzt
        var big = Symbol(_w.Symbol, 40); big.Width = 62;
        var temp = Label(Degrees(_w.Temperature), 38, "Fg"); temp.Margin = new Thickness(8, 0, 16, 0);
        var facts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
        {
            Label(_w.Description, 14, "Fg"),
            Label(L.F("Gefühlt {0}° · H {1}° · T {2}°", Degrees(_w.FeelsLike).TrimEnd('°'), Degrees(_w.High).TrimEnd('°'), Degrees(_w.Low).TrimEnd('°')), 12, "FgSub"),
            Label(L.F("Wind {0} km/h · Luftfeuchte {1} %", Math.Round(_w.Wind), _w.Humidity), 12, "FgSub"),
        } };
        _root.Children.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 10), Children = { big, temp, facts } });

        // Nächste Stunden
        var hours = _w.NextHours(DateTime.UtcNow, Hours);
        if (hours.Count > 0)
        {
            Line();
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 8) };
            foreach (var h in hours)
            {
                var s = Symbol(WeatherService.SymbolFor(h.Code, h.IsDay), 17); s.Margin = new Thickness(0, 5, 0, 5); s.ToolTip = WeatherService.DescriptionFor(h.Code);
                TextBlock Mid(string text, double size, string brush) { var t = Label(text, size, brush); t.HorizontalAlignment = HorizontalAlignment.Center; return t; }
                row.Children.Add(new StackPanel { Children =
                {
                    Mid(L.En ? h.Time.ToString("h tt", L.Culture) : h.Time.ToString("HH"), 11, "FgSub"), s,
                    Mid(Degrees(h.Temperature), 13, "Fg"), Mid(h.Rain >= 10 ? $"{h.Rain} %" : " ", 10.5, "FgSub"),
                } });
            }
            _root.Children.Add(row);
        }

        // Nächste Tage: die Balken zeigen, wo der Tag im Bereich der ganzen Woche liegt
        var days = _w.NextDays(DateTime.UtcNow);
        if (days.Count > 0)
        {
            Line();
            double min = days.Min(d => d.Low), span = Math.Max(1, days.Max(d => d.High) - min);
            var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            const double bar = 96;
            for (int i = 0; i < days.Count; i++)
            {
                var d = days[i];
                var name = Label(i == 0 ? L.T("Heute") : d.Date.ToString("dddd", L.Culture), 13, "Fg"); name.Width = 88;
                var s = Symbol(WeatherService.SymbolFor(d.Code, true), 16); s.Width = 28;
                var rain = Label(d.Rain >= 10 ? $"{d.Rain} %" : "", 11, "FgSub"); rain.Width = 40;
                var low = Label(Degrees(d.Low), 13, "FgSub"); low.Width = 32; low.TextAlignment = TextAlignment.Right;
                var high = Label(Degrees(d.High), 13, "Fg"); high.Width = 32; high.TextAlignment = TextAlignment.Right;
                var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness((d.Low - min) / span * bar, 0, 0, 0), Width = Math.Max(4, (d.High - d.Low) / span * bar) };
                fill.SetResourceReference(Border.BackgroundProperty, "Accent");
                var track = new Border { Height = 4, Width = bar, CornerRadius = new CornerRadius(2) };
                track.SetResourceReference(Border.BackgroundProperty, "Hover");
                var line = new StackPanel { Orientation = Orientation.Horizontal, Height = 30, ToolTip = WeatherService.DescriptionFor(d.Code), Background = Brushes.Transparent, Children =
                    { name, s, rain, low, new Grid { Width = bar, Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Children = { track, fill } }, high } };
                System.Windows.Automation.AutomationProperties.SetName(line, $"{name.Text}: {WeatherService.DescriptionFor(d.Code)}, {low.Text} – {high.Text}");
                list.Children.Add(line);
            }
            _root.Children.Add(list);
        }

        var foot = Label((_w.Error != null ? _w.Error + " · " : "") + L.F("Stand {0} · Open-Meteo", _w.UpdatedAt.ToString("t", L.Culture)), 11, "FgDim");
        foot.Margin = new Thickness(0, 10, 0, 0);
        _root.Children.Add(foot);
    }

    private void Line()
    {
        var l = new Border { Height = 1 };
        l.SetResourceReference(Border.BackgroundProperty, "Hover");
        _root.Children.Add(l);
    }
}
