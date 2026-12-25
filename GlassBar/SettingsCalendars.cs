using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassBar;

/// <summary>Abonnierte Kalender in den Einstellungen: Liste, hinzufügen, entfernen.</summary>
public partial class SettingsWindow
{
    private static readonly string[] CalendarColors = ["#4CC2FF", "#6CCB5F", "#F5A623", "#E4739C", "#B18CFF", "#3CC9B0"];
    private bool _addingCalendar;

    private void BuildCalendarList()
    {
        CalendarList.Children.Clear();
        foreach (var c in App.Config.Calendars)
        {
            var remove = new Button { Style = (Style)FindResource("Button"), Content = L.T("Entfernen"), Margin = new Thickness(8, 0, -8, 0) };
            remove.Click += (_, _) => { App.Config.Calendars.Remove(c); CalendarsChanged(); };
            DockPanel.SetDock(remove, Dock.Right);
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = CalendarFlyout.Paint(c.Color), Margin = new Thickness(2, 0, 10, 0) };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis } } };
            if (CalendarStore.ErrorOf(c.Url) is { } error) text.Children.Add(new TextBlock { Text = error, FontSize = 12, Foreground = (Brush)FindResource("Sub") });
            CalendarList.Children.Add(new DockPanel { MinHeight = 40, Children = { remove, dot, text } });
        }
    }

    private void CalendarsChanged()
    {
        App.Config.Save();
        CalendarStore.Update();
        BuildCalendarList();
    }

    private void CalendarUrl_TextChanged(object sender, TextChangedEventArgs e)
    {
        CalendarHint.Visibility = CalendarBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CalendarStatus.Visibility = Visibility.Collapsed;
    }

    private void CalendarUrl_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) AddCalendar(); }
    private void AddCalendar_Click(object sender, RoutedEventArgs e) => AddCalendar();

    private async void AddCalendar()
    {
        if (_addingCalendar || CalendarBox.Text.Trim().Length == 0) return;
        void Say(string text) { CalendarStatus.Text = text; CalendarStatus.Visibility = Visibility.Visible; }
        if (CalendarStore.Address(CalendarBox.Text) is not { } url) { Say(L.T("Das ist keine Web-Adresse. Sie beginnt mit https:// oder webcal://.")); return; }
        if (App.Config.Calendars.Any(c => c.Url == url)) { Say(L.T("Diesen Kalender hast du schon.")); return; }
        _addingCalendar = true;
        Say(L.T("Wird geladen …"));
        try
        {
            var (calendar, error) = await CalendarStore.FetchAsync(url);
            if (calendar == null) { Say(error!); return; }
            var used = App.Config.Calendars.Select(c => c.Color).ToList();
            App.Config.Calendars.Add(new CalendarFeed
            {
                Url = url,
                Name = calendar.Name.Length > 0 ? calendar.Name : new Uri(url).Host,
                Color = CalendarColors.FirstOrDefault(c => !used.Contains(c)) ?? CalendarColors[used.Count % CalendarColors.Length],
            });
            CalendarBox.Text = "";
            CalendarsChanged();
        }
        finally { _addingCalendar = false; }
    }
}
