using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using static GlassBar.StartFlyout;

namespace GlassBar;

/// <summary>Sperren, Energie sparen, Herunterfahren, Neu starten, Abmelden.</summary>
internal static class Session
{
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    public static void Lock() => LockWorkStation();
    public static void Sleep() => System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
    public static void Shutdown(string args) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true });

    public static List<MenuEntry> PowerEntries(Action close)
    {
        void Shutdown(string args) { close(); Session.Shutdown(args); }
        return new()
        {
            new(L.T("Energie sparen"), "\uE708", () => { close(); Sleep(); }),
            new(L.T("Herunterfahren"), "\uE7E8", () => Shutdown("/s /t 0")),
            new(L.T("Neu starten"), "\uE777", () => Shutdown("/r /t 0")),
            MenuEntry.Separator,
            new(L.T("Abmelden"), "\uF3B1", () => Shutdown("/l")),
        };
    }
}

/// <summary>Win+P: auf welchen Bildschirmen das Bild erscheint.</summary>
internal static class Projection
{
    public enum Mode { Internal = 1, Clone = 2, Extend = 4, External = 8 }

    public static Mode? Current()
    {
        const int databaseCurrent = 4;
        if (GetDisplayConfigBufferSizes(databaseCurrent, out int paths, out int modes) != 0) return null;
        // DISPLAYCONFIG_PATH_INFO = 72, DISPLAYCONFIG_MODE_INFO = 64 Byte
        IntPtr p = Marshal.AllocHGlobal(Math.Max(1, paths) * 72), m = Marshal.AllocHGlobal(Math.Max(1, modes) * 64);
        try { return QueryDisplayConfig(databaseCurrent, ref paths, p, ref modes, m, out int id) == 0 && Enum.IsDefined((Mode)id) ? (Mode)id : null; }
        finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
    }

    /// <summary>0 = hat geklappt, sonst Windows-Fehlernummer (z. B. nur ein Bildschirm angeschlossen).</summary>
    public static int Set(Mode mode) => SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x80 /* SDC_APPLY */ | (int)mode);

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(int flags, out int paths, out int modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(int flags, ref int paths, IntPtr path, ref int modes, IntPtr mode, out int topology);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(int paths, IntPtr path, int modes, IntPtr mode, int flags);
}

internal sealed class ProjectionFlyout : FlyoutBase
{
    private readonly List<(Border Row, Projection.Mode Mode)> _rows = new();
    private int _selected;

    public ProjectionFlyout()
    {
        Title = "GlassBar Projektion";
        var list = new StackPanel { Width = 320, Margin = new Thickness(12) };
        var head = Label(L.T("Projizieren"), 15, "Fg"); head.FontWeight = FontWeights.SemiBold; head.Margin = new Thickness(10, 4, 0, 8);
        list.Children.Add(head);
        var now = Projection.Current();
        foreach (var (mode, glyph, name) in new[]
        {
            (Projection.Mode.Internal, "\uE7F8", L.T("Nur PC-Bildschirm")), (Projection.Mode.Clone, "\uE8C8", L.T("Duplizieren")),
            (Projection.Mode.Extend, "\uE740", L.T("Erweitern")), (Projection.Mode.External, "\uE7F4", L.T("Nur zweiter Bildschirm")),
        })
        {
            var g = Glyph(glyph, 18); g.Width = 28; g.Margin = new Thickness(10, 0, 14, 0); g.TextAlignment = TextAlignment.Center;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Label(name, 14, "Fg") } };
            if (mode == now) { text.Children.Add(Label(L.T("Aktiv"), 11, "FgSub")); g.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); }
            var row = new Border { Height = 52, CornerRadius = new CornerRadius(8), Child = new DockPanel { Children = { g, text } }, Background = Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetName(row, name);
            int index = _rows.Count;
            row.MouseEnter += (_, _) => Select(index);
            row.MouseLeftButtonUp += (_, _) => Apply(mode);
            _rows.Add((row, mode));
            list.Children.Add(row);
        }
        var cast = Label(L.T("Drahtlose Anzeige verbinden"), 13, "FgSub"); cast.Margin = new Thickness(10, 10, 0, 6);
        cast.MouseLeftButtonUp += (_, _) => { SafeClose(); Native.WinKey('K'); };
        list.Children.Add(cast);
        Content = list;
        Select(Math.Max(0, _rows.FindIndex(r => r.Mode == now)));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) Step(1);
            else if (e.Key == Key.Up) Step(-1);
            else if (e.Key == Key.Enter) Apply(_rows[_selected].Mode);
            else return;
            e.Handled = true;
        };
    }

    /// <summary>Weiteres Win+P: zum nächsten Eintrag, wie bei Windows. Übernommen wird erst mit der Eingabetaste.</summary>
    public void Step(int dir) => Select((_selected + dir + _rows.Count) % _rows.Count);

    private void Select(int index)
    {
        _selected = index;
        for (int i = 0; i < _rows.Count; i++) _rows[i].Row.Background = i == index ? Theme.Get("Hover") : Brushes.Transparent;
    }

    private void Apply(Projection.Mode mode)
    {
        SafeClose();
        Task.Run(() =>
        {
            int hr = Projection.Set(mode);
            if (hr != 0) Application.Current?.Dispatcher.BeginInvoke(() => App.Instance.Bar?.ShowNotice(L.T("Das geht mit den angeschlossenen Bildschirmen nicht."), 5));
        });
    }
}

/// <summary>Win+N bzw. Klick auf die Uhr: Benachrichtigungen und Kalender.</summary>
internal sealed class CalendarFlyout : FlyoutBase
{
    private readonly StackPanel _list = new();
    private readonly System.Windows.Controls.Primitives.UniformGrid _days = new() { Columns = 7 };
    private readonly TextBlock _month, _clear;
    private readonly StackPanel _agenda = new();
    private readonly bool _feeds = CalendarStore.Any;
    private DateTime _day = DateTime.Today;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private DateTime _shown = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private string _last = "?";
    private bool _reading;

    public CalendarFlyout(double maxHeight)
    {
        Title = "GlassBar Kalender";
        var root = new StackPanel { Width = 352, Margin = new Thickness(16) };

        _clear = Label(L.T("Alle löschen"), 12, "FgSub"); _clear.Padding = new Thickness(6, 4, 6, 4); _clear.Background = Brushes.Transparent; _clear.Visibility = Visibility.Hidden;
        _clear.MouseLeftButtonUp += (_, _) => ClearAll();
        DockPanel.SetDock(_clear, Dock.Right);
        var title = Label(L.T("Benachrichtigungen"), 14, "Fg"); title.FontWeight = FontWeights.SemiBold; title.Margin = new Thickness(6, 0, 0, 0);
        root.Children.Add(new DockPanel { Height = 28, Children = { _clear, title } });
        root.Children.Add(new ScrollViewer { MaxHeight = Math.Clamp(maxHeight - (_feeds ? 550 : 400), 120, 380), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Content = _list, Margin = new Thickness(0, 6, 0, 10) });

        var line = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 10) };
        line.SetResourceReference(Border.BackgroundProperty, "Hover");
        root.Children.Add(line);

        _month = Label("", 14, "Fg"); _month.FontWeight = FontWeights.SemiBold; _month.Margin = new Thickness(6, 0, 0, 0); _month.Background = Brushes.Transparent; _month.ToolTip = L.T("Zu heute");
        _month.MouseLeftButtonUp += (_, _) => { _day = DateTime.Today; _shown = new(DateTime.Today.Year, DateTime.Today.Month, 1); Draw(); };
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Children = { Arrow("\uE76B", -1, L.T("Voriger Monat")), Arrow("\uE76C", 1, L.T("Nächster Monat")) } };
        DockPanel.SetDock(nav, Dock.Right);
        var calendar = new StackPanel { Background = Brushes.Transparent, Children = { new DockPanel { Children = { nav, _month } }, _days } };
        calendar.MouseWheel += (_, e) => Move(e.Delta > 0 ? -1 : 1);
        root.Children.Add(calendar);
        if (_feeds)
        {
            var split = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8) };
            split.SetResourceReference(Border.BackgroundProperty, "Hover");
            root.Children.Add(split);
            // Feste Höhe: sonst springt der Kalender beim Wechsel des Tages unter der Maus weg
            root.Children.Add(new ScrollViewer { Height = 132, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Content = _agenda });
            CalendarStore.Changed += Draw;
            Closed += (_, _) => CalendarStore.Changed -= Draw;
            CalendarStore.Refresh(TimeSpan.FromMinutes(5));
        }
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.PageUp) Move(-1); else if (e.Key is Key.Right or Key.PageDown) Move(1); else return;
            e.Handled = true;
        };
        Draw();
        _timer.Tick += (_, _) => Read();
        Closed += (_, _) => _timer.Stop();
        Loaded += (_, _) => { Read(); _timer.Start(); };
    }

    private Border Arrow(string glyph, int dir, string name)
    {
        var b = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = Glyph(glyph, 12), ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.MouseEnter += (_, _) => b.Background = Theme.Get("Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => Move(dir);
        return b;
    }

    private void Move(int months)
    {
        if (_shown.Year is < 1902 or > 2098) return;
        _shown = _shown.AddMonths(months);
        Draw();
    }

    /// <summary>Erster Tag im Raster (immer 6 Wochen), je nach Wochenanfang der Sprache.</summary>
    internal static DateTime FirstCell(DateTime month, DayOfWeek weekStart) =>
        month.AddDays(-(((int)month.DayOfWeek - (int)weekStart + 7) % 7));

    private void Draw()
    {
        _month.Text = _shown.ToString("MMMM yyyy", L.Culture);
        _days.Children.Clear();
        var first = FirstCell(_shown, L.Culture.DateTimeFormat.FirstDayOfWeek);
        for (int i = 0; i < 7; i++)
        {
            var t = Label(L.Culture.DateTimeFormat.GetAbbreviatedDayName(first.AddDays(i).DayOfWeek), 11, "FgSub");
            t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 6, 0, 6);
            _days.Children.Add(t);
        }
        var events = CalendarStore.Between(first, first.AddDays(42));
        for (int i = 0; i < 42; i++)
        {
            var d = first.AddDays(i);
            bool today = d == DateTime.Today;
            var t = Label(d.Day.ToString(), 13, d.Month == _shown.Month ? "Fg" : "FgDim"); t.HorizontalAlignment = HorizontalAlignment.Center;
            if (today) { t.Foreground = Brushes.Black; t.FontWeight = FontWeights.SemiBold; }
            var b = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Child = t };
            if (today) b.SetResourceReference(Border.BackgroundProperty, "Accent");
            if (_feeds) Mark(b, d, today, events.Where(e => e.Touches(d, d.AddDays(1))).ToList());
            _days.Children.Add(b);
        }
        if (_feeds) DrawAgenda();
    }

    /// <summary>Punkte in den Farben der Kalender, Rahmen um den gewählten Tag, Klick wählt.</summary>
    private void Mark(Border cell, DateTime day, bool today, List<CalendarEntry> events)
    {
        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
        foreach (string color in events.Select(e => e.Color).Distinct().Take(3))
            dots.Children.Add(new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 0, 1, 0), Background = today ? Brushes.Black : Paint(color) });
        var number = cell.Child;
        cell.Child = null;
        cell.Child = new Grid { Children = { number, dots } };
        cell.BorderThickness = new Thickness(1.5);
        if (day == _day) cell.SetResourceReference(Border.BorderBrushProperty, today ? "Fg" : "Accent");
        if (!today) cell.Background = Brushes.Transparent; // auch neben der Zahl anklickbar
        cell.MouseLeftButtonUp += (_, _) => { _day = day; Draw(); };
        System.Windows.Automation.AutomationProperties.SetName(cell, day.ToString("D", L.Culture) + (events.Count > 0 ? ", " + L.F("{0} Termine", events.Count) : ""));
    }

    internal static Brush Paint(string color)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); }
        catch (FormatException) { return Theme.Get("Accent"); }
    }

    private void DrawAgenda()
    {
        _agenda.Children.Clear();
        var day = CalendarStore.Between(_day, _day.AddDays(1));
        Head(DayName(_day));
        foreach (var e in day) _agenda.Children.Add(Row(e, _day));
        if (day.Count > 0) return;
        var none = Label(L.T("Keine Termine"), 13, "FgSub"); none.Margin = new Thickness(6, 2, 0, 4);
        _agenda.Children.Add(none);
        if (_day != DateTime.Today) return;
        // Heute frei: zeigen, was als Nächstes kommt
        var next = CalendarStore.Between(_day.AddDays(1), _day.AddDays(60)).Where(e => e.Start > _day).Take(3).ToList();
        foreach (var group in next.GroupBy(e => e.Start.Date))
        {
            Head(DayName(group.Key));
            foreach (var e in group) _agenda.Children.Add(Row(e, group.Key));
        }
    }

    private static string DayName(DateTime d) =>
        d == DateTime.Today ? L.T("Heute") : d == DateTime.Today.AddDays(1) ? L.T("Morgen") : d.ToString(L.En ? "dddd, MMMM d" : "dddd, d. MMMM", L.Culture);

    private void Head(string text)
    {
        var t = Label(text, 12, "FgSub"); t.Margin = new Thickness(6, _agenda.Children.Count == 0 ? 0 : 6, 0, 4);
        _agenda.Children.Add(t);
    }

    private static DockPanel Row(CalendarEntry e, DateTime day)
    {
        // Mehrtägige Termine: an den Tagen dazwischen ganztägig
        bool all = e.AllDay || e.Start <= day && e.End >= day.AddDays(1);
        string time = all ? L.T("Ganztägig") : e.Start >= day ? e.Start.ToString("t", L.Culture) : L.F("bis {0}", e.End.ToString("t", L.Culture));
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Paint(e.Color), Margin = new Thickness(6, 1, 8, 1) };
        var when = Label(time, 12, "FgSub"); when.Width = 66; when.VerticalAlignment = VerticalAlignment.Top; when.Margin = new Thickness(0, 1, 0, 0);
        var what = new StackPanel { Children = { Label(e.Title.Length > 0 ? e.Title : L.T("Ohne Titel"), 13, "Fg") } };
        if (e.Place.Length > 0) what.Children.Add(Label(e.Place, 11, "FgSub"));
        string span = e.AllDay ? "" : $"\n{e.Start.ToString("g", L.Culture)} – {e.End.ToString(e.End.Date == e.Start.Date ? "t" : "g", L.Culture)}";
        return new DockPanel { Margin = new Thickness(0, 0, 0, 6), Background = Brushes.Transparent, ToolTip = e.Title + span + (e.Place.Length > 0 ? "\n" + e.Place : ""), Children = { bar, when, what } };
    }

    private async void Read()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var l = UserNotificationListener.Current;
            var access = l.GetAccessStatus();
            if (access == UserNotificationListenerAccessStatus.Unspecified) access = await l.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                if (_last == "denied") return;
                _last = "denied";
                _list.Children.Clear();
                Message(L.T("Windows erlaubt GlassBar keinen Zugriff auf die Benachrichtigungen."), () => { SafeClose(); Native.Launch("ms-settings:privacy-notifications"); });
                return;
            }
            var all = (await l.GetNotificationsAsync(NotificationKinds.Toast)).OrderByDescending(n => n.CreationTime).Take(40).ToList();
            string state = string.Join(",", all.Select(n => n.Id)) + DateTime.Now.ToString("HHmm");
            if (state == _last) return; // nichts Neues: nicht unter der Maus umbauen
            _last = state;
            _list.Children.Clear();
            _clear.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            if (all.Count == 0) Message(L.T("Keine neuen Benachrichtigungen"), null);
            foreach (var n in all) if (Card(n) is { } c) _list.Children.Add(c);
        }
        catch (Exception ex)
        {
            if (_last == "error") return;
            _last = "error";
            Log.Error("Benachrichtigungen lesen", ex);
            _list.Children.Clear();
            Message(L.T("Die Benachrichtigungen lassen sich gerade nicht lesen."), null);
        }
        finally { _reading = false; }
    }

    private void Message(string text, Action? click)
    {
        var t = Label(text, 13, "FgSub"); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(6, 14, 6, 14); t.Background = Brushes.Transparent;
        if (click != null) { t.Text += " " + L.T("Hier klicken, um es zu ändern."); t.MouseLeftButtonUp += (_, _) => click(); }
        _list.Children.Add(t);
    }

    internal static string Ago(TimeSpan t) =>
        t.TotalMinutes < 1 ? L.T("gerade eben") : t.TotalMinutes < 60 ? L.F("vor {0} Min.", (int)t.TotalMinutes)
        : t.TotalHours < 24 ? L.F("vor {0} Std.", (int)t.TotalHours) : L.F("vor {0} T.", (int)t.TotalDays);

    private Border? Card(UserNotification n)
    {
        if (ToastText.Read(n) is not { } toast) return null;
        var (app, lines) = (toast.App, toast.Lines);

        var x = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = Glyph("\uE711", 10), ToolTip = L.T("Löschen"), VerticalAlignment = VerticalAlignment.Top };
        x.MouseEnter += (_, _) => x.Background = Theme.Get("Pressed");
        x.MouseLeave += (_, _) => x.Background = Brushes.Transparent;
        x.MouseLeftButtonUp += (_, e) => { e.Handled = true; Remove(n.Id); };
        DockPanel.SetDock(x, Dock.Right);

        var text = new StackPanel { Children = { Label(app.Length > 0 ? $"{app} · {Ago(DateTimeOffset.Now - n.CreationTime)}" : Ago(DateTimeOffset.Now - n.CreationTime), 11, "FgSub") } };
        for (int i = 0; i < lines.Count; i++)
        {
            var t = Label(lines[i], 13, i == 0 ? "Fg" : "FgSub");
            if (i == 0) t.FontWeight = FontWeights.SemiBold;
            t.TextWrapping = TextWrapping.Wrap; t.MaxHeight = i == 0 ? 36 : 54; t.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(t);
        }
        if (toast.Code != null) text.Children.Add(LoginCode.Button(toast.Code, () => { }));
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 6, 10), Margin = new Thickness(0, 0, 0, 6), Child = new DockPanel { Children = { x, text } } };
        card.SetResourceReference(Border.BackgroundProperty, "Field");
        System.Windows.Automation.AutomationProperties.SetName(card, string.Join(", ", lines.Prepend(app)));
        if (toast.CanOpen) card.MouseLeftButtonUp += (_, _) => { SafeClose(); toast.Open(); };
        return card;
    }

    /// <summary>
    /// Alle einzeln löschen: ClearNotifications gibt es nur für Store-Apps, bei GlassBar meldet Windows „Element nicht gefunden“ (0x80070490).
    /// </summary>
    private async void ClearAll()
    {
        try
        {
            var l = UserNotificationListener.Current;
            int failed = 0;
            Exception? why = null;
            foreach (var n in await l.GetNotificationsAsync(NotificationKinds.Toast))
                try { l.RemoveNotification(n.Id); } catch (Exception ex) { failed++; why = ex; }
            if (why != null) Log.Error($"Benachrichtigungen löschen ({failed} übrig)", why);
        }
        catch (Exception ex) { Log.Error("Benachrichtigungen löschen", ex); }
        Read();
    }

    private void Remove(uint id)
    {
        try { UserNotificationListener.Current.RemoveNotification(id); } catch (Exception ex) { Log.Error("Benachrichtigung löschen", ex); }
        Read();
    }
}

/// <summary>Lautstärkeanzeige über dem Dock statt der von Windows. Nimmt keinen Fokus und keine Klicks an.</summary>
internal sealed class VolumeFlyout : FlyoutBase
{
    private const double BarWidth = 180;
    private readonly TextBlock _icon = Glyph("\uE767", 16), _text = Label("", 13, "Fg");
    private readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DispatcherTimer _away = new() { Interval = TimeSpan.FromSeconds(1.6) };

    public VolumeFlyout()
    {
        Title = "GlassBar Lautstärke";
        KeepAlive = true;
        SuppressClose = true;
        IsHitTestVisible = false;
        _fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        var track = new Border { Width = BarWidth, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Child = _fill };
        track.SetResourceReference(Border.BackgroundProperty, "Hover");
        _icon.Width = 20; _text.Width = 40; _text.TextAlignment = TextAlignment.Right;
        Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 14, 18, 14), Children = { _icon, track, _text } };
        SourceInitialized += (_, _) => Native.AddExStyle(Handle, Native.WS_EX_NOACTIVATE);
        _away.Tick += (_, _) => { _away.Stop(); SafeClose(); };
    }

    public void Update(float volume, bool muted)
    {
        _icon.Text = SoundWatch.Glyph(volume, muted);
        _text.Text = muted ? L.T("Stumm") : $"{Math.Round(volume * 100)} %";
        _fill.Width = BarWidth * (muted ? 0 : volume);
        _away.Stop();
        _away.Start();
    }
}

/// <summary>
/// Alt+Tab: offene Fenster als Vorschaukarten. Das Fenster bekommt nie den Fokus – die Tasten kommen vom Tastatur-Hook,
/// gewechselt wird beim Loslassen von Alt. Pfeile wählen, 1–9 springt direkt, Entf schließt das Fenster.
/// </summary>
internal sealed class SwitcherFlyout : FlyoutBase
{
    private const double CardWidth = 208, CardHeight = 164;
    private readonly List<(IntPtr Window, Border Card, Border Host, FrameworkElement Fallback, TextBlock Number)> _cards = new();
    private readonly WrapPanel _panel;
    private readonly int _perRow;
    private readonly List<IntPtr> _thumbs = new();
    private readonly Action<IntPtr> _activate;
    private readonly Action _empty;
    private readonly Dictionary<IntPtr, DateTime> _closing = new();
    private readonly DispatcherTimer _closeWatch = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private int _selected;

    public IntPtr Selected => _cards.Count == 0 ? IntPtr.Zero : _cards[_selected].Window;

    /// <param name="empty">Das letzte Fenster wurde geschlossen.</param>
    public SwitcherFlyout(List<IntPtr> windows, Rect screen, Action<IntPtr> activate, Action empty)
    {
        _empty = empty;
        _activate = activate;
        Title = "GlassBar Fensterwechsel";
        SuppressClose = true;
        int perRow = Math.Max(1, (int)((screen.Width * 0.86 - 24) / (CardWidth + 8)));
        int rows = Math.Max(1, (int)((screen.Height * 0.86 - 24) / (CardHeight + 8)));
        _perRow = perRow;
        var panel = _panel = new WrapPanel { MaxWidth = perRow * (CardWidth + 8), Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center };
        var buttons = App.Instance.Docks.SelectMany(d => d.Model.Buttons).ToList();
        foreach (var w in windows.Take(perRow * rows))
        {
            var icon = buttons.FirstOrDefault(b => b.Windows.Any(x => x.Handle == w))?.Icon;
            var small = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(2, 0, 8, 0) };
            var title = Label(WindowList.Title(w), 12, "Fg");
            var number = Label("", 12, "FgDim"); number.Margin = new Thickness(6, 0, 2, 0);
            DockPanel.SetDock(number, Dock.Right);
            var head = new DockPanel { Height = 26, Children = { small, number, title } };
            var fallback = new Image { Source = icon, Width = 40, Height = 40 };
            var host = new Border { Child = fallback, Margin = new Thickness(0, 4, 0, 0) };
            DockPanel.SetDock(head, Dock.Top);
            var card = new Border { Width = CardWidth, Height = CardHeight, Margin = new Thickness(4), Padding = new Thickness(8, 6, 8, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Child = new DockPanel { Children = { head, host } } };
            System.Windows.Automation.AutomationProperties.SetName(card, title.Text);
            card.MouseLeftButtonUp += (_, _) => _activate(w);
            _cards.Add((w, card, host, fallback, number));
            panel.Children.Add(card);
        }
        Content = panel;
        SourceInitialized += (_, _) => Native.AddExStyle(Handle, Native.WS_EX_NOACTIVATE);
        SizeChanged += (_, _) => { BottomCenter = new Point(screen.Left + screen.Width / 2, screen.Top + (screen.Height + ActualHeight) / 2); Reposition(); };
        ContentRendered += (_, _) => ShowThumbs();
        Closed += (_, _) => { _closeWatch.Stop(); DropThumbs(); };
        _closeWatch.Tick += (_, _) => WatchClosing();
        Number();
        if (_cards.Count > 0) Select(0);
    }

    public void Step(int dir) { if (_cards.Count > 0) Select((_selected + dir + _cards.Count) % _cards.Count); }

    /// <summary>Zeile darüber (-1) bzw. darunter (1).</summary>
    public void Row(int dir) { if (_cards.Count > 0) Select(RowStep(_selected, _cards.Count, _perRow, dir)); }

    /// <summary>Gleiche Spalte in der Nachbarzeile; ist die letzte Zeile kürzer, ihr letztes Fenster. Bei nur einer Zeile seitlich.</summary>
    internal static int RowStep(int index, int count, int perRow, int dir)
    {
        if (count <= perRow) return (index + dir + count) % count;
        int target = index + dir * perRow;
        if (target < 0) return index;
        if (target < count) return target;
        return index / perRow < (count - 1) / perRow ? count - 1 : index;
    }

    /// <summary>Fenster 1–9 auswählen; false = so viele gibt es nicht.</summary>
    public bool SelectNumber(int number)
    {
        if (number < 1 || number > _cards.Count) return false;
        Select(number - 1);
        return true;
    }

    private void Number()
    {
        for (int i = 0; i < _cards.Count; i++) _cards[i].Number.Text = i < 9 ? (i + 1).ToString() : "";
    }

    /// <summary>Gewähltes Fenster schließen. Fragt das Programm erst nach dem Speichern, bleibt die Karte stehen.</summary>
    public void CloseSelected()
    {
        if (_cards.Count == 0) return;
        WindowList.Close(Selected);
        _closing[Selected] = DateTime.UtcNow.AddSeconds(4);
        _closeWatch.Start();
    }

    private void WatchClosing()
    {
        bool removed = false;
        foreach (var (window, until) in _closing.ToList())
        {
            bool gone = !WindowList.IsWindowVisible(window);
            if (gone || DateTime.UtcNow > until) _closing.Remove(window);
            int i = gone ? _cards.FindIndex(c => c.Window == window) : -1;
            if (i < 0) continue;
            _panel.Children.Remove(_cards[i].Card);
            _cards.RemoveAt(i);
            if (_selected > i || _selected == _cards.Count) _selected = Math.Max(0, _selected - 1);
            removed = true;
        }
        if (_closing.Count == 0) _closeWatch.Stop();
        if (!removed) return;
        if (_cards.Count == 0) { _empty(); return; }
        Number();
        Select(_selected);
        DropThumbs();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (IsVisible) { DropThumbs(); ShowThumbs(); } });
    }

    private void DropThumbs()
    {
        foreach (var t in _thumbs) Native.DwmUnregisterThumbnail(t);
        _thumbs.Clear();
    }

    private void Select(int index)
    {
        var old = _cards[_selected].Card;
        old.BorderBrush = Brushes.Transparent; old.Background = Brushes.Transparent;
        _selected = index;
        _cards[index].Card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        _cards[index].Card.Background = Theme.Get("Hover");
    }

    private void ShowThumbs()
    {
        if (PresentationSource.FromVisual(this) is not { CompositionTarget: { } ct }) return;
        foreach (var (window, _, host, fallback, _) in _cards)
        {
            if (Native.DwmRegisterThumbnail(Handle, window, out var thumb) != 0) continue;
            _thumbs.Add(thumb);
            if (Native.DwmQueryThumbnailSourceSize(thumb, out var src) != 0 || src.X <= 0 || src.Y <= 0) continue;
            var r = Rect.Transform(host.TransformToAncestor(this).TransformBounds(new Rect(host.RenderSize)), ct.TransformToDevice);
            double scale = Math.Min(1, Math.Min(r.Width / src.X, r.Height / src.Y)), w = src.X * scale, h = src.Y * scale;
            int left = (int)(r.Left + (r.Width - w) / 2), top = (int)(r.Top + (r.Height - h) / 2);
            var props = new Native.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY,
                rcDestination = new Native.RECT { Left = left, Top = top, Right = left + (int)w, Bottom = top + (int)h }, fVisible = true, opacity = 255,
            };
            if (Native.DwmUpdateThumbnailProperties(thumb, ref props) == 0 && !WindowList.IsIconic(window)) fallback.Visibility = Visibility.Hidden;
        }
    }
}

/// <summary>Fenster, die in Alt+Tab gehören, zuletzt benutztes zuerst.</summary>
internal static class WindowList
{
    public static List<IntPtr> All()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (Belongs(h)) list.Add(h); return true; }, IntPtr.Zero); // von oben nach unten = zuletzt benutzt zuerst
        return list;
    }

    private static readonly List<IntPtr> Recent = new(); // zuletzt benutzt zuerst, nur UI-Thread

    /// <summary>Ein Fenster kam nach vorn.</summary>
    public static void Used(IntPtr h)
    {
        h = GetAncestor(h, 3 /* GA_ROOTOWNER */); // Dialog -> sein Hauptfenster
        if (h == IntPtr.Zero) return;
        Recent.Remove(h);
        Recent.Insert(0, h);
        if (Recent.Count > 100) Recent.RemoveAt(100);
    }

    /// <summary>Alle Fenster, zuletzt benutztes zuerst. „Immer im Vordergrund“ liegt oben, wurde aber nicht unbedingt zuletzt benutzt.</summary>
    public static List<IntPtr> ByUse(IntPtr foreground) => Order(All(), Recent, GetAncestor(foreground, 3), IsIconic);

    internal static List<IntPtr> Order(List<IntPtr> windows, List<IntPtr> recent, IntPtr foreground, Func<IntPtr, bool> minimized) => windows
        .OrderBy(w => w == foreground ? 0 : minimized(w) ? 2 : 1) // Minimiertes ans Ende wie bei Windows
        .ThenBy(w => recent.IndexOf(w) is var i and >= 0 ? i : int.MaxValue).ToList();

    private static bool Belongs(IntPtr h)
    {
        if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return false;
        long ex = GetWindowLongPtr(h, -20).ToInt64();
        bool app = (ex & 0x40000 /* APPWINDOW */) != 0;
        if (!app && ((ex & 0x80 /* TOOLWINDOW */) != 0 || (ex & 0x08000000 /* NOACTIVATE */) != 0)) return false;
        // Dialoge gehören zu ihrem Hauptfenster, solange das sichtbar ist
        var owner = GetWindow(h, 4 /* GW_OWNER */);
        if (!app && owner != IntPtr.Zero && IsWindowVisible(owner)) return false;
        if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return false; // andere Desktops, schlafende Apps
        var cls = new StringBuilder(64);
        GetClassName(h, cls, cls.Capacity);
        return cls.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow");
    }

    public static string Title(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Wie der Klick auf das X.</summary>
    public static void Close(IntPtr h) => PostMessage(h, 0x0112 /* WM_SYSCOMMAND */, (IntPtr)0xF060 /* SC_CLOSE */, IntPtr.Zero);

    public static void Restore(IntPtr h) { if (IsIconic(h)) ShowWindowAsync(h, 9 /* SW_RESTORE */); }

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, int flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
