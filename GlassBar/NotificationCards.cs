using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using static GlassBar.StartFlyout;

namespace GlassBar;

/// <summary>Anmeldecode in einer Meldung finden („Dein Code lautet 482 913“). Alles bleibt auf diesem PC.</summary>
internal static class LoginCode
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // Wörter, die einen Code ankündigen. Im Deutschen steht „code“ am Ende zusammengesetzter Wörter.
    private static readonly Regex Hint = new(
        @"\b(?:(?:verification|security|log-?in|sign-?in|access|authentication|confirmation|activation|passcode)[- ]codes?|(?<bare>codes?)|(?:bestätigungs|sicherheits|anmelde|login|zugangs|zugriffs|verifizierungs|verifikations|registrierungs|identifikations|authentifizierungs|authentisierungs|aktivierungs|freischalt|freigabe|einmal|zahlen|sms|prüf|pin)-?(?:codes?|pin|kennwort|passwort)|passcode|otp|(?:push|photo|chip|mobile|sms|qr|[mi])?-?tan|pin|2fa|one[- ]time (?:password|passcode|pin))\b", Options);

    // „Code“, der keiner ist
    private static readonly Regex Decoy = new(
        @"\b(?:(?:visual studio|vs|claude|source|zip|postal|area|country|promo|promotion|discount|coupon|voucher|gift|error|exit|status|qr|bar|dress|t3)[- ]?codes?|(?:gutschein|rabatt|aktions|geschenk|fehler|status|quell|qr-?|bar|länder|strich|farb|exit)-?codes?|code[- ]?(?:reviews?|freeze|base|coverage|owners?|changes?|quality))\b", Options);

    // Werbung: „Mit dem Code SOMMER24 sparst du 20 %“
    private static readonly Regex Offer = new(@"\bspar(?:e|en|st|t)\b|rabatt|gutschein|einlös|discount|checkout|voucher|coupon|\boff\b|\d ?%|\bsale\b", Options);

    // 123456 · 123 456 · 123-456 · G-123456 · 7F3K9Q
    private static readonly Regex Candidate = new(
        @"(?<![\w.,/+#€$£-])(?<!\d:)(?<!\d[)]?[ \u00A0])(?:[A-Z]{1,3}-(?<c>\d{4,8})|(?<c>\d{3,4}[ \u00A0-]\d{3,4})|(?<c>\d{4,8})|(?<c>(?=[A-Z]*\d)(?=\d*[A-Z])[A-Z0-9]{5,8}))(?![\w/%€$£]|[.,:-]\d|[ \u00A0](?:€|EUR|USD|\$|£|Uhr|km|kg|MB|GB|Punkte|points|%|\d))",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Was direkt vor der Zahl steht: spricht dafür, dagegen oder schließt sie aus
    private static readonly Regex Says = new(@"(?:\blautet|\bist|\bis|[:=])\s*$", Options);
    private static readonly Regex Account = new(@"(?:konto|karte|account|card)\W*$", Options);
    private static readonly Regex Other = new(@"(?:ending (?:in|with)|endend auf|endziffern?|endung|ticket|auftrag|vorgang|bestellung|rechnung|order|invoice|case|issue|nummer|number|nr\.?|no\.)(?: (?:nummer|number|nr\.?|no\.?|id))?[\s:#]*$", Options);

    private const int Near = 60, NearBare = 25;

    /// <returns>Der Code ohne Leerzeichen und Bindestrich, oder null.</returns>
    public static string? Find(IEnumerable<string> lines)
    {
        string text = string.Join("\n", lines);
        if (text.Length > 1000) text = text[..1000];
        // Gleich lang ersetzen: Die Abstände sollen stimmen
        text = Decoy.Replace(text, m => new string('·', m.Length));
        var hints = Hint.Matches(text).ToList();
        if (Offer.IsMatch(text)) hints.RemoveAll(h => h.Groups["bare"].Success);
        if (hints.Count == 0) return null;
        string? best = null;
        int least = int.MaxValue;
        foreach (Match m in Candidate.Matches(text))
        {
            string before = text[Math.Max(0, m.Index - 30)..m.Index];
            if (Other.IsMatch(before)) continue;
            bool says = Says.IsMatch(before);
            string code = m.Groups["c"].Value.Replace(" ", "").Replace("\u00A0", "").Replace("-", "");
            foreach (var h in hints)
            {
                if (h.Index < m.Index + m.Length && m.Index < h.Index + h.Length) continue;
                // Meistens steht der Code dahinter; davor („482913 ist dein Code“) zählt etwas weniger
                bool after = m.Index >= h.Index;
                int far = after ? m.Index - h.Index - h.Length : h.Index - m.Index - m.Length;
                if (far > (h.Groups["bare"].Success && !says ? NearBare : Near)) continue;
                // Vierstellig kann ein Jahr sein: nur, wenn es direkt am Wort steht
                if (code.Length == 4 && (code.StartsWith("19") || code.StartsWith("20")) && far > 12) continue;
                int score = far + (after ? 0 : 5) - (says ? 100 : 0) + (Account.IsMatch(before) ? 50 : 0);
                if (score < least) (least, best) = (score, code);
            }
        }
        return best;
    }

    /// <summary>Zum Lesen in zwei Hälften: „482 913“.</summary>
    public static string Pretty(string code) => code.Length is 6 or 8 && code.All(char.IsDigit) ? code[..(code.Length / 2)] + " " + code[(code.Length / 2)..] : code;

    /// <summary>In die Zwischenablage, aber weder in den Verlauf (Win+V) noch auf andere Geräte.</summary>
    public static bool Copy(string code)
    {
        try
        {
            var data = new DataObject();
            data.SetText(code);
            foreach (string f in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }) data.SetData(f, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (Exception ex) { Log.Error("Code kopieren", ex); return false; }
    }

    /// <summary>Knopf „482 913 – Kopieren“.</summary>
    public static Border Button(string code, Action copied)
    {
        var text = Label(Pretty(code), 18, "Fg"); text.FontWeight = FontWeights.SemiBold;
        var hint = Label(L.T("Kopieren"), 12, "FgSub"); hint.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(hint, Dock.Right);
        var b = new Border { Height = 38, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 8, 0, 0), Child = new DockPanel { Children = { hint, text } }, Cursor = Cursors.Hand };
        b.SetResourceReference(Border.BackgroundProperty, "Hover");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Pressed");
        b.MouseLeave += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Hover");
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true; // nicht auch noch das Programm öffnen
            if (!Copy(code)) return;
            hint.Text = "✓ " + L.T("Kopiert");
            copied();
        };
        System.Windows.Automation.AutomationProperties.SetName(b, L.T("Code kopieren"));
        return b;
    }
}

/// <summary>Was GlassBar von einer Windows-Meldung zeigt.</summary>
internal sealed record ToastText(uint Id, string App, string Aumid, DateTimeOffset Time, List<string> Lines)
{
    public string? Code { get; } = LoginCode.Find(Lines);

    /// <summary>null, wenn die Meldung nichts Lesbares enthält.</summary>
    public static ToastText? Read(UserNotification n)
    {
        string app = "", aumid = "";
        try { app = n.AppInfo.DisplayInfo.DisplayName; aumid = n.AppInfo.AppUserModelId; } catch { } // manche Programme haben keine Angaben
        List<string> lines;
        try { lines = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new(); }
        catch { return null; }
        return lines.Count == 0 && app.Length == 0 ? null : new(n.Id, app, aumid, n.CreationTime, lines);
    }

    private static readonly Dictionary<string, bool> Known = new(); // nur im UI-Thread

    /// <summary>Gibt es ein Programm dazu? Windows selbst und manche Programme melden sich unter einem Namen, den man nicht öffnen kann.</summary>
    public bool CanOpen
    {
        get
        {
            if (Aumid.Length == 0) return false;
            if (!Known.TryGetValue(Aumid, out bool ok)) Known[Aumid] = ok = JumpList.ShellItemExists(PackagedApps.PathFromAumid(Aumid));
            return ok;
        }
    }

    /// <summary>Windows verrät nicht, was ein Klick auf die Meldung öffnen würde: das Programm selbst öffnen.</summary>
    public void Open()
    {
        if (!Native.Launch(PackagedApps.PathFromAumid(Aumid))) return;
        try { UserNotificationListener.Current.RemoveNotification(Id); } catch (Exception ex) { Log.Error("Benachrichtigung löschen", ex); }
    }
}

/// <summary>
/// Wartet auf neue Windows-Meldungen (Einstellung „Neue Meldungen über dem Dock“). Das Ereignis dafür bekommen nur Store-Apps,
/// darum fragt GlassBar regelmäßig nach.
/// </summary>
internal static class NotificationWatch
{
    private static CancellationTokenSource? _stop;

    public static void Update()
    {
        if (App.Config.NotificationCards is not ("Codes" or "All")) { Stop(); return; }
        if (_stop != null) return;
        _stop = new();
        _ = Watch(_stop.Token);
    }

    public static void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        ToastFlyout.CloseAll();
    }

    private static async Task Watch(CancellationToken stop)
    {
        try
        {
            var l = UserNotificationListener.Current;
            var access = l.GetAccessStatus();
            if (access == UserNotificationListenerAccessStatus.Unspecified) access = await l.RequestAccessAsync(); // fragt im UI-Thread
            if (stop.IsCancellationRequested) return;
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                Log.Info("Meldungen über dem Dock: Windows erlaubt keinen Zugriff.");
                App.Instance.Bar?.ShowNotice(L.T("Windows erlaubt GlassBar keinen Zugriff auf die Benachrichtigungen."), 6);
                // Wird der Zugriff später in Windows erlaubt, geht es von selbst los
                while (l.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) await Task.Delay(30_000, stop);
            }
            await Task.Run(() => Poll(l, stop), stop);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Meldungen beobachten", ex);
            if (_stop?.Token == stop) _stop = null; // die nächste Änderung der Einstellungen versucht es wieder
        }
    }

    private static async Task Poll(UserNotificationListener l, CancellationToken stop)
    {
        HashSet<uint>? seen = null; // beim ersten Mal nur merken, was schon da ist
        bool failed = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var all = await l.GetNotificationsAsync(NotificationKinds.Toast);
                var fresh = seen == null ? [] : Fresh(all.Select(n => (n.Id, n.CreationTime)), seen, DateTimeOffset.Now);
                seen = all.Select(n => n.Id).ToHashSet();
                foreach (var n in all.Where(n => fresh.Contains(n.Id)).OrderBy(n => n.CreationTime))
                {
                    if (ToastText.Read(n) is not { } t || (t.Code == null && App.Config.NotificationCards != "All")) continue;
                    var icon = await Icon(n);
                    if (stop.IsCancellationRequested) return;
                    _ = Application.Current?.Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) TaskbarWindow.ShowToast(t, icon); });
                }
                failed = false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!failed) Log.Error("Meldungen lesen", ex);
                failed = true;
            }
            await Task.Delay(failed ? 30_000 : 1500, stop);
        }
    }

    /// <summary>Neu sind Meldungen, die eben noch nicht da waren und gerade erst entstanden sind.</summary>
    internal static HashSet<uint> Fresh(IEnumerable<(uint Id, DateTimeOffset Time)> all, HashSet<uint> seen, DateTimeOffset now) =>
        all.Where(n => !seen.Contains(n.Id) && now - n.Time < TimeSpan.FromMinutes(1)).Select(n => n.Id).ToHashSet();

    private static async Task<BitmapSource?> Icon(UserNotification n)
    {
        try
        {
            if (n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(48, 48)) is not { } logo) return null;
            using var s = await logo.OpenReadAsync();
            using var copy = new MemoryStream();
            using (var from = s.AsStreamForRead()) await from.CopyToAsync(copy);
            if (copy.Length == 0) return null;
            copy.Position = 0;
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = copy; b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; } // kein Bild hinterlegt
    }
}

/// <summary>Neue Meldungen als Karten über dem Dock, höchstens drei. Nimmt nie den Fokus: Nach „Kopieren“ kann man gleich weitertippen.</summary>
internal sealed class ToastFlyout : FlyoutBase
{
    private const int Most = 3;
    private static ToastFlyout? _open;
    private readonly StackPanel _cards = new() { Width = 340, Margin = new Thickness(8, 8, 8, 2) };
    private readonly Dictionary<Border, DateTime> _until = new();
    private readonly HashSet<Border> _codes = new(), _copied = new(); // nach dem Kopieren geht die Karte auch unter der Maus weg
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Func<bool> _busy;
    private readonly FrameworkElement _anchor;

    private ToastFlyout(FrameworkElement anchor, Func<bool> busy)
    {
        (_anchor, _busy) = (anchor, busy);
        Title = "GlassBar Meldungen";
        SuppressClose = true; // jede Karte hat ihre eigene Zeit
        Focusable = false;
        Content = _cards;
        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(Handle, Native.WS_EX_NOACTIVATE);
            // WPF holt sich beim Klicken sonst trotzdem den Fokus
            System.Windows.Interop.HwndSource.FromHwnd(Handle)?.AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
            {
                if (msg != 0x0021 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
                handled = true;
                return (IntPtr)3; // MA_NOACTIVATE
            });
        };
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        Closed += (_, _) => End();
    }

    /// <param name="busy">Liegt an dieser Stelle gerade ein anderes Fenster? Dann warten die Karten, bis es weg ist.</param>
    public static void Add(ToastText t, ImageSource? icon, Point bottomCenter, FrameworkElement anchor, Func<bool> busy)
    {
        var f = _open ??= new ToastFlyout(anchor, busy) { BottomCenter = bottomCenter };
        // Bei zu vielen zuerst die ohne Code weg
        while (f._cards.Children.Count >= Most)
            f.Discard(f._cards.Children.Cast<Border>().FirstOrDefault(c => !f._codes.Contains(c)) ?? (Border)f._cards.Children[0]);
        var card = f.Card(t, icon);
        f._cards.Children.Add(card);
        f._until[card] = DateTime.UtcNow.AddSeconds(t.Code != null ? 30 : 7);
        if (t.Code != null) f._codes.Add(card);
        if (!f.IsVisible && !busy()) f.ShowAt(anchor);
    }

    public static void CloseAll() => _open?.End();

    private void End()
    {
        _tick.Stop();
        if (_open != this) return;
        _open = null;
        SafeClose();
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        foreach (var (card, until) in _until.ToList())
            if (IsVisible && IsMouseOver && !_copied.Contains(card)) { if (until < now.AddSeconds(3)) _until[card] = now.AddSeconds(3); }
            else if (until < now) Discard(card);
        if (_cards.Children.Count == 0) { End(); return; }
        bool busy = _busy();
        if (busy && IsVisible) Hide();
        else if (!busy && !IsVisible) ShowAt(_anchor);
    }

    private void Discard(Border card)
    {
        _cards.Children.Remove(card);
        _until.Remove(card);
        _codes.Remove(card);
        _copied.Remove(card);
    }

    private void DropAndClose(Border card)
    {
        Discard(card);
        if (_cards.Children.Count == 0) End();
    }

    private Border Card(ToastText t, ImageSource? icon)
    {
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 8, 11), Margin = new Thickness(0, 0, 0, 6) };
        var x = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = Glyph("\uE711", 10), ToolTip = L.T("Ausblenden"), VerticalAlignment = VerticalAlignment.Top };
        System.Windows.Automation.AutomationProperties.SetName(x, L.T("Ausblenden"));
        x.MouseEnter += (_, _) => x.Background = Theme.Get("Pressed");
        x.MouseLeave += (_, _) => x.Background = Brushes.Transparent;
        x.MouseLeftButtonUp += (_, e) => { e.Handled = true; DropAndClose(card); };
        DockPanel.SetDock(x, Dock.Right);

        var text = new StackPanel { Children = { Label(t.App, 11, "FgSub") } };
        for (int i = 0; i < Math.Min(t.Lines.Count, 3); i++)
        {
            var line = Label(t.Lines[i], 13, i == 0 ? "Fg" : "FgSub");
            if (i == 0) line.FontWeight = FontWeights.SemiBold;
            line.TextWrapping = TextWrapping.Wrap; line.MaxHeight = 36; line.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(line);
        }
        if (t.Code != null) text.Children.Add(LoginCode.Button(t.Code, () => { _copied.Add(card); _until[card] = DateTime.UtcNow.AddSeconds(2); }));

        var row = new DockPanel { Children = { x } };
        if (icon != null)
        {
            var img = new Image { Source = icon, Width = 28, Height = 28, Margin = new Thickness(0, 3, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(img, Dock.Left);
            row.Children.Add(img);
        }
        row.Children.Add(text);
        card.Child = row;
        card.SetResourceReference(Border.BackgroundProperty, "Field");
        System.Windows.Automation.AutomationProperties.SetName(card, string.Join(", ", t.Lines.Prepend(t.App)));
        if (t.CanOpen)
        {
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonUp += (_, _) => { DropAndClose(card); t.Open(); };
        }
        return card;
    }
}
