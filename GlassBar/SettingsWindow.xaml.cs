using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassBar;

/// <summary>Einstellungsfenster: alle Änderungen wirken sofort und werden gespeichert.</summary>
public partial class SettingsWindow : Window
{
    private static SettingsWindow? _open;

    /// <summary>Öffnet das Fenster (oder holt ein schon offenes nach vorne).</summary>
    public static void ShowSingle() => ShowSingle(null);

    /// <summary>Öffnet das Fenster bei einem Abschnitt (Name wie „SecSystem“, siehe Tag der Navigation).</summary>
    public static void ShowSingle(string? section)
    {
        if (_open == null)
        {
            _open = new SettingsWindow();
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        _open.Activate();
        if (section != null)
        {
            var w = _open;
            w.Dispatcher.BeginInvoke(() =>
            {
                if (FindNav(w, section) is { } nav) nav.IsChecked = true;
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private static RadioButton? FindNav(DependencyObject parent, string tag)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is RadioButton { GroupName: "Nav" } rb && rb.Tag as string == tag) return rb;
            if (FindNav(child, tag) is { } found) return found;
        }
        return null;
    }

    private SettingsWindow()
    {
        InitializeComponent();
        L.Apply(this);
        Native.KeepRounded(this, () => 8); // ohne Acryl rundet Windows die Ecken nicht selbst
        BuildStillNav();
        DataContext = App.Config;
        AutostartBox.IsChecked = Native.Autostart;
        FastStartBox.IsChecked = App.Config.FastStart;
        FastStartBox.IsEnabled = AutostartBox.IsChecked == true;
        if (NvidiaTray.ServiceExists())
        {
            NvidiaTrayRow.Visibility = Visibility.Visible;
            NvidiaTrayBox.IsChecked = App.Config.NvidiaTrayFix;
        }
        BuildCalendarList();
        CalendarStore.Changed += BuildCalendarList;
        Closed += (_, _) => CalendarStore.Changed -= BuildCalendarList;
        BuildInlineStillRows();
        RefreshEffectTuning();
        BuildFieldPreviews();
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) =>
        {
            // anderer Effekt gewählt: dessen Tempo und Stärke zeigen (nach dem Binding, das WallpaperField setzt);
            // der Wechsel „nach Zeit“ beginnt ab jetzt beim gewählten Effekt
            if (e.OriginalSource is RadioButton { GroupName: "WpField" or "WpRotate" })
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsLoaded) App.Config.WallpaperRotationSince = DateTime.Now;
                    RefreshEffectTuning();
                });
        }));
        SliderEdit.AttachAll(Content_);
        BuildDesktopGallery();
        CheckUpdateQuietly();

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(h) is { CompositionTarget: { } ct }) ct.BackgroundColor = Colors.Transparent;
            ApplyGlass();
        };

        // Jede Änderung (Schalter, Regler, Auswahl) -> speichern und anwenden.
        // Die Still-Seite schreibt ihre Werte selbst (der Hintergrund liest sie live) – dafür die Docks nicht neu aufbauen.
        bool InStill(object src) => src is Visual v && StillPage.IsAncestorOf(v);
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => { if (!InStill(e.OriginalSource)) ScheduleApply(); }));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => { if (!InStill(e.OriginalSource)) ScheduleApply(); }));
        AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, e) => { if (!InStill(e.OriginalSource)) ScheduleApply(); }));
        _applyTimer.Tick += (_, _) =>
        {
            _applyTimer.Stop();
            App.Config.Save();
            bool wasLight = Theme.IsLight;
            App.Instance.ApplySettingsToDocks();
            ApplyGlass();
            // Design gewechselt: die Deckkraft-Regler zeigen jetzt die Werte des anderen Designs
            if (Theme.IsLight != wasLight)
                foreach (var name in new[] { nameof(Config.DockOpacityNow), nameof(Config.FlyoutOpacityNow), nameof(Config.MenuOpacityNow) })
                    RefreshBindings(Content_, name);
        };

        CloseButton.MouseEnter += (_, _) => CloseButton.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
        CloseButton.MouseLeave += (_, _) => CloseButton.Background = Brushes.Transparent;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Text = ""; e.Handled = true; }
            else if (e.Key == Key.Escape) Close();
        };
    }

    /// <summary>
    /// Gleiches Glas wie das Dock (Farbe aus den Einstellungen). Damit Text gut lesbar bleibt,
    /// ist das Fenster mindestens zu 55 % getönt.
    /// </summary>
    private (uint Tint, bool Blur)? _glass;
    private Brush? _frameGlassBrush;

    private void ApplyGlass()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        // Ohne Glaseffekt: fast deckend und ohne Unschärfe – spart auf schwächeren Grafikkarten viel Arbeit,
        // weil Windows den animierten Hintergrund dann nicht bei jedem Bild neu weichzeichnen muss.
        bool blur = App.Config.SettingsGlass && Native.GlassAvailable;
        uint tint = App.Config.Tint(blur ? Math.Max(App.Config.DockOpacityNow, 55) : 100);
        if (_glass == (tint, blur)) return;
        _glass = (tint, blur);
        if (!Native.GlassAvailable) System.Windows.Shell.WindowChrome.GetWindowChrome(this).GlassFrameThickness = new Thickness(0);
        Native.ApplyGlass(h, tint, blur);

        // Ohne Glas: ganz deckend (Glasfarbe, etwas aufgehellt, damit Karten und Text wie gewohnt wirken)
        _frameGlassBrush ??= Frame.Background;
        if (blur) Frame.Background = _frameGlassBrush;
        else
        {
            uint rgb = tint & 0xFFFFFF;
            byte r = (byte)(rgb >> 16), g = (byte)(rgb >> 8), b = (byte)rgb;
            byte Lift(byte c) => (byte)Math.Min(255, c + 14);
            Frame.Background = new SolidColorBrush(Color.FromRgb(Lift(r), Lift(g), Lift(b)));
        }
    }

    // ---------- Navigation links ----------
    private bool _syncingNav;
    private DateTime _navClickAt;

    /// <summary>Beim Scrollen die Kategorie links markieren, in der man gerade ist.</summary>
    private void Scroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!IsLoaded || e.VerticalChange == 0 && e.ExtentHeightChange == 0) return;
        if ((DateTime.Now - _navClickAt).TotalMilliseconds < 400) return; // Sprung durch Klick links

        if (StillPage.Visibility == Visibility.Visible) return;
        var navItems = Nav.Children.OfType<RadioButton>().Where(r => !((r.Tag as string) ?? "").StartsWith("Still")).ToList();
        RadioButton? current = navItems.FirstOrDefault();
        bool atBottom = Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1;

        foreach (var item in navItems)
        {
            if (item.Tag is not string name || FindName(name) is not FrameworkElement section) continue;
            double y = section.TransformToAncestor(Content_).Transform(new Point(0, 0)).Y;
            if (y <= Scroller.VerticalOffset + Scroller.ViewportHeight * 0.35) current = item;
        }
        if (atBottom) current = navItems.LastOrDefault(); // ganz unten: letzte Kategorie

        if (current != null && current.IsChecked != true)
        {
            _syncingNav = true;
            current.IsChecked = true;
            _syncingNav = false;
            current.BringIntoView(); // Seitenleiste mitscrollen
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingNav) return; // vom Scrollen ausgelöst -> nicht erneut springen
        if (!IsLoaded || (sender as FrameworkElement)?.Tag is not string name) return;
        _navClickAt = DateTime.Now;

        // Eigene Seite: Einstellungs-Panel des Hintergrunds
        bool still = name.StartsWith("Still");
        // „Still“ selbst öffnet den ersten Unterpunkt: diesen markieren (statt des Obereintrags), damit links
        // steht, was rechts zu sehen ist. Sein Checked-Ereignis zeigt dann die Seite.
        if (name == "StillPage" && _stillNav.Count > 0)
        {
            foreach (var sub in _stillNav) sub.Visibility = Visibility.Visible;
            _stillNav[0].IsChecked = true;
            if (sender is FrameworkElement parent)
                Dispatcher.BeginInvoke(() => parent.BringIntoView(new Rect(0, 0, 1, 420)), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        if (name.StartsWith("Still:")) _stillTab = name.Substring(6);
        else if (name == "StillPage") _stillTab = StillSettings.Tabs[0];
        foreach (var sub in _stillNav) sub.Visibility = still ? Visibility.Visible : Visibility.Collapsed;
        StillPage.Visibility = still ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = still ? Visibility.Collapsed : Visibility.Visible;
        if (still && sender is FrameworkElement fe) Dispatcher.BeginInvoke(() => fe.BringIntoView(new Rect(0, 0, 1, name == "StillPage" ? 420 : 38)), System.Windows.Threading.DispatcherPriority.Loaded);
        if (still) { ShowStillSettings(); Dispatcher.BeginInvoke(PlaceStillOverlay, System.Windows.Threading.DispatcherPriority.Loaded); return; }
        PlaceStillOverlay();

        if (FindName(name) is FrameworkElement target)
        {
            var pos = target.TransformToAncestor(Content_).Transform(new Point(0, 0));
            Scroller.ScrollToVerticalOffset(pos.Y - 8);
        }
    }

    // ---------- Einstellungen des Hintergrunds „Still“ (nachgebaut) ----------
    private Dictionary<string, object>? _still;          // aktuelle Werte
    private string _stillTab = StillSettings.Tabs[0];

    private void PlaceStillOverlay() { }

    private void ShowStillSettings()
    {
        bool available = App.Config.ShowWallpaper;
        StillMissing.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        StillScroll.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available) return;
        if (_still == null) LoadNativeStill();
        RenderStillTab();
    }

    /// <summary>Aktuelle Werte des Hintergrunds (Standardwerte ergänzt).</summary>
    private void LoadNativeStill()
    {
        NativeStill.NativeStillStore.Load();
        _still = new Dictionary<string, object>(StillSettings.Defaults);
        foreach (var key in StillSettings.Defaults.Keys.ToList())
            _still[key] = NativeStill.NativeStillStore.Values.Get(key);
        foreach (var kv in NativeStill.NativeStillStore.Values.Snapshot())
            _still[kv.Key] = kv.Value;
    }

    private void StillEditLayout_Click(object sender, RoutedEventArgs e)
    {
        App.Instance.Bar?.EditWallpaperLayout();
        WindowState = WindowState.Minimized; // den Desktop freigeben
    }

    /// <summary>Wert direkt in den Speicher; der Hintergrund liest die Werte live.</summary>
    private void StillChanged(string key, object value)
    {
        _still![key] = value;
        NativeStill.NativeStillStore.Set(key, value);
        // Farben geändert: Vorschaubilder neu malen (die Palette braucht einen Moment, bis sie überblendet ist)
        if (key is "theme" or "followAlbum" or "tintStrength") SchedulePreviewRefresh(TimeSpan.FromSeconds(1.2));
        if (key is "lyrics" or "lyricsTiming") UpdateLyricsTimingRow();
    }

    /// <summary>
    /// Die Einstellungen der Desktop-Oberfläche stehen in den passenden Abschnitten der Hauptseite (Aussehen, Uhr &amp;
    /// Wecker, Musik, Wetter, Hintergrund) – gebaut mit denselben Zeilen wie die Seite „Pillen“.
    /// </summary>
    private void BuildInlineStillRows()
    {
        if (_still == null) LoadNativeStill();
        _inlinePanels = new[] { StillColorRows, StillLookRows, StillMouseRows, StillGlassRows, StillAppearanceRows,
                                StillClockRows, StillAlarmRows, StillMusicRows, StillWeatherRows };
        foreach (var p in _inlinePanels) p.Children.Clear();
        _inlineRows.Clear();
        foreach (var s in StillSettings.All.Where(StillSettings.IsInline))
        {
            var target = InlinePanel(s);
            if (s.Section != null)
            {
                // Überschrift; davor eine Linie, wenn darüber schon Zeilen der Karte stehen
                if (target != StillColorRows && target != StillMouseRows)
                    target.Children.Add(new Border { Style = (Style)FindResource("RowLine") });
                target.Children.Add(new TextBlock { Text = L.T(s.Section), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 2) });
            }
            else if (target.Children.Count > 0 || target == StillLookRows || target == StillClockRows)
                target.Children.Add(new Border { Style = (Style)FindResource("RowLine") });
            var row = BuildStillRow(s);
            _inlineRows[s.Key] = row;
            target.Children.Add(row);
            if (s.Key == "lyricsTiming") target.Children.Add(BuildLyricsTimingRow());
        }
        UpdateLyricsTimingRow();
    }

    // ---------- Timing des Liedtexts („Timing-Tasten: In den Einstellungen“) ----------
    private DockPanel? _lyricsTimingRow;
    private TextBlock? _lyricsTimingValue;
    private double _lyricsShiftShown;
    private DateTime _lyricsShiftShownAt;
    private System.Windows.Threading.DispatcherTimer? _lyricsTimingTimer;

    /// <summary>Zeile mit − / Wert / + für das laufende Lied; sichtbar, wenn die Tasten in den Einstellungen stehen.</summary>
    private FrameworkElement BuildLyricsTimingRow()
    {
        _lyricsTimingValue = new TextBlock { Width = 110, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Button Btn(string text, double delta)
        {
            var b = new Button { Content = text, Style = (Style)FindResource("Button"), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) =>
            {
                if (App.Instance.Bar?.WallpaperLyrics is not { } ly || !ly.HasSynced) return;
                // vom zuletzt angezeigten Wert aus rechnen: schnelle Klicks gehen nicht verloren, auch wenn der
                // Hintergrund den vorigen Wert noch nicht übernommen hat
                _lyricsShiftShown = delta == 0 ? 0 : Math.Clamp(Math.Round((_lyricsShiftShown + delta) * 2) / 2, -15, 15);
                ly.RequestShift(_lyricsShiftShown);
                _lyricsShiftShownAt = DateTime.UtcNow;
                _lyricsTimingValue!.Text = TimingText(_lyricsShiftShown);
            };
            return b;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(Btn("−", -0.5));
        buttons.Children.Add(_lyricsTimingValue);
        buttons.Children.Add(Btn("+", 0.5));
        var reset = Btn(L.T("Zurücksetzen"), 0);
        buttons.Children.Add(reset);
        DockPanel.SetDock(buttons, Dock.Right);

        var label = new TextBlock { Style = (Style)FindResource("Label") };
        label.Inlines.Add(new System.Windows.Documents.Run(L.T("Timing für dieses Lied")));
        label.Inlines.Add(new System.Windows.Documents.LineBreak());
        label.Inlines.Add(new System.Windows.Documents.Run { Foreground = (Brush)FindResource("Sub"), FontSize = 12 });
        _lyricsTimingRow = new DockPanel { Style = (Style)FindResource("Row") };
        _lyricsTimingRow.Children.Add(buttons);
        _lyricsTimingRow.Children.Add(label);

        // Lied und Wert laufend nachführen, solange das Fenster offen ist
        _lyricsTimingTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1),
            System.Windows.Threading.DispatcherPriority.Background, (_, _) => UpdateLyricsTimingRow(), Dispatcher);
        return _lyricsTimingRow;
    }

    private static string TimingText(double v) => v == 0
        ? L.T("Pünktlich")
        : L.F(v < 0 ? "{0} s früher" : "{0} s später", Math.Abs(v).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

    private void UpdateLyricsTimingRow()
    {
        if (_lyricsTimingRow == null || _still == null) return;
        bool wanted = _still.TryGetValue("lyricsTiming", out var t) && t as string == "settings"
                      && !(_still.TryGetValue("lyrics", out var m) && m as string == "off");
        _lyricsTimingRow.Visibility = wanted ? Visibility.Visible : Visibility.Collapsed;
        if (!wanted) return;
        var ly = App.Instance.Bar?.WallpaperLyrics;
        bool synced = ly?.HasSynced == true;
        _lyricsTimingRow.IsEnabled = synced;
        // kurz nach einem Klick gilt der angezeigte Wert, danach der des Hintergrunds (z. B. nach Liedwechsel)
        if (synced && (DateTime.UtcNow - _lyricsShiftShownAt).TotalSeconds > 1.5) _lyricsShiftShown = ly!.Shift;
        if (_lyricsTimingValue != null) _lyricsTimingValue.Text = synced ? TimingText(_lyricsShiftShown) : "–";
        var label = (TextBlock)_lyricsTimingRow.Children[1];
        if (label.Inlines.LastInline is System.Windows.Documents.Run note)
            note.Text = synced ? L.F("Gerade: {0}. Wird je Lied gemerkt.", ly!.SongTitle)
                               : L.T("Spielt gerade ein Lied mit getaktetem Liedtext, lässt er sich hier früher oder später stellen.");
    }

    /// <summary>Eingebaute Zeilen nach Schlüssel (für die Suche).</summary>
    private readonly Dictionary<string, FrameworkElement> _inlineRows = new();

    private StackPanel[] _inlinePanels = Array.Empty<StackPanel>();

    private StackPanel InlinePanel(StillSetting s) => s.Tab switch
    {
        "Aussehen" => StillAppearanceRows,
        "Uhr" => StillClockRows,
        "Wecker" => StillAlarmRows,
        "Musik" => StillMusicRows,
        "Wetter" => StillWeatherRows,
        _ => s.Key is "theme" or "followAlbum" or "tintStrength" ? StillColorRows
           : s.Key.StartsWith("water") || s.Key == "bgParallax" ? StillMouseRows
           : s.Key is "rainGlass" or "glassAmount" or "glassLook" ? StillGlassRows
           : StillLookRows,
    };

    private bool _colorSourceLoad;

    /// <summary>„Farben dieses Effekts“: natürlich oder Palette (nur für Effekte mit natürlichen Farben).</summary>
    private void ColorSource_Checked(object sender, RoutedEventArgs e)
    {
        if (_colorSourceLoad || !IsLoaded) return;
        string m = App.Config.WallpaperField;
        (App.Config.EffectColorSource ??= new())[m] = sender == ColorNatural ? "Natural" : "Palette";
        NativeStill.EffectColors.Apply(App.Config);
        SchedulePreviewRefresh(TimeSpan.Zero);
    }

    private readonly List<RadioButton> _stillNav = new();

    /// <summary>Unterpunkte von „Still“ (Aussehen, Schrift, …) eingerückt in der Seitenleiste.</summary>
    private void BuildStillNav()
    {
        var parent = Nav.Children.OfType<RadioButton>().FirstOrDefault(r => (r.Tag as string) == "StillPage");
        if (parent == null) return;
        int index = Nav.Children.IndexOf(parent);
        foreach (var tab in StillSettings.Tabs)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("NavItem"), GroupName = "Nav", Tag = "Still:" + tab, Height = 32,
                Visibility = Visibility.Collapsed,
                Content = new TextBlock { Text = StillSettings.TabName(tab), FontSize = 12.5, Margin = new Thickness(34, 0, 0, 0), Opacity = 0.9 },
            };
            rb.Checked += Nav_Checked;
            Nav.Children.Insert(++index, rb);
            _stillNav.Add(rb);
        }
    }

    private void RenderStillTab()
    {
        if (_still == null) return;
        StillTitle.Text = $"{L.T("Pillen")} · {StillSettings.TabName(_stillTab)}";
        StillContent.Children.Clear();
        StillScroll.ScrollToTop();
        var card = new StackPanel();
        StillContent.Children.Add(new Border { Style = (Style)FindResource("CardBox"), Child = card });

        bool first = true;
        foreach (var s in StillSettings.All.Where(x => x.Tab == _stillTab))
        {
            if (s.Section != null)
                card.Children.Add(new TextBlock { Text = L.T(s.Section), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 2) });
            else if (!first)
                card.Children.Add(new Border { Style = (Style)FindResource("RowLine") });
            first = false;
            card.Children.Add(BuildStillRow(s));
        }
    }

    private FrameworkElement BuildStillRow(StillSetting s)
    {
        var label = new TextBlock { Style = (Style)FindResource("Label") };
        label.Inlines.Add(new System.Windows.Documents.Run(L.T(s.Label)));
        if (s.Note != null)
        {
            label.Inlines.Add(new System.Windows.Documents.LineBreak());
            label.Inlines.Add(new System.Windows.Documents.Run(L.T(s.Note)) { Foreground = (Brush)FindResource("Sub"), FontSize = 12 });
        }
        var row = new DockPanel { Style = (Style)FindResource("Row") };
        object value = _still![s.Key];

        switch (s.Kind)
        {
            case "toggle":
            {
                var cb = new CheckBox { Style = (Style)FindResource("Toggle"), IsChecked = value is true };
                cb.Click += (_, _) => StillChanged(s.Key, cb.IsChecked == true);
                row.Children.Add(cb);
                break;
            }
            case "slider":
            {
                double v = value is double d ? d : 0;
                var text = new TextBlock { Width = 84, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                                           Foreground = (Brush)FindResource("Sub"), Text = StillSettings.Format(s, v) };
                DockPanel.SetDock(text, Dock.Right);
                var sl = new Slider { Style = (Style)FindResource("Slide"), Minimum = s.Min, Maximum = s.Max, Value = v,
                                      SmallChange = s.Step, LargeChange = s.Step * 5 };
                if (s.Step >= 0.05) { sl.TickFrequency = s.Step; sl.IsSnapToTickEnabled = true; }
                DockPanel.SetDock(sl, Dock.Right);
                sl.ValueChanged += (_, e) =>
                {
                    var nv = Math.Round(e.NewValue, 3);
                    text.Text = StillSettings.Format(s, nv);
                    StillChanged(s.Key, nv);
                };
                row.Children.Add(text);
                row.Children.Add(sl);
                SliderEdit.Attach(sl, text, s.Fmt is "pct" or "pos" ? 100 : 1);
                break;
            }
            case "choice" when s.Key == "font":
                return BuildFontTiles(s, label, value);
            case "choice":
            {
                var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
                foreach (var (optValue, optLabel) in s.Options!)
                {
                    var v = Normalize(optValue);
                    var rb = new RadioButton { Content = L.T(optLabel), GroupName = "still_" + s.Key, Style = (Style)FindResource("Segment"),
                                               Margin = new Thickness(0, 0, 0, 6), IsChecked = Equals(v, Normalize(value)) };
                    rb.Checked += (_, _) => StillChanged(s.Key, v);
                    wrap.Children.Add(rb);
                }
                var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
                stack.Children.Add(label);
                stack.Children.Add(wrap);
                return stack;
            }
            case "palette":
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(panel, Dock.Right);
                foreach (var (key, name, color) in StillSettings.Palettes)
                {
                    var rb = new RadioButton { Style = (Style)FindResource("Swatch"), GroupName = "still_theme", ToolTip = L.T(name),
                                               Background = (Brush)new BrushConverter().ConvertFromString(color)!, IsChecked = (value as string) == key };
                    var k = key;
                    rb.Checked += (_, _) => StillChanged("theme", k);
                    panel.Children.Add(rb);
                }
                row.Children.Add(panel);
                break;
            }
        }
        row.Children.Add(label);
        return row;
    }

    /// <summary>Schriftarten als Kacheln mit Vorschau der Uhrzeit (wie im Original).</summary>
    private FrameworkElement BuildFontTiles(StillSetting s, TextBlock label, object value)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var (optValue, optLabel) in s.Options!)
        {
            var key = (string)optValue;
            var time = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm"), FontSize = 34, FontWeight = FontPreview.WeightOf(key),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 2),
            };
            // Buchstaben zeigen die Unterschiede viel deutlicher als Ziffern
            var sample = new TextBlock
            {
                Text = DateTime.Now.ToString(L.En ? "ddd, MMMM d" : "ddd, d. MMMM", L.Culture), FontSize = 13.5,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4),
            };
            var name = new TextBlock { Text = L.T(optLabel), FontSize = 11, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center };
            var rb = new RadioButton
            {
                GroupName = "still_font", Style = (Style)FindResource("Segment"), Width = 168, Height = 106,
                Margin = new Thickness(0, 0, 2, 8), IsChecked = Equals(key, value),
                Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { time, sample, name } },
            };
            rb.Checked += (_, _) => StillChanged("font", key);
            wrap.Children.Add(rb);

            // Schrift nachladen und in der Vorschau einsetzen
            _ = FontPreview.GetAsync(key).ContinueWith(t =>
            {
                if (t.Result != null) Dispatcher.BeginInvoke(() => time.FontFamily = sample.FontFamily = t.Result);
            });
        }
        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(label);
        stack.Children.Add(wrap);
        return stack;
    }

    /// <summary>Zahlen als double vergleichen (5 und 5.0 sind gleich).</summary>
    private static object Normalize(object o) => o switch { int i => (double)i, float f => (double)f, _ => o };

    /// <summary>
    /// Änderungen gesammelt anwenden: Beim Ziehen eines Reglers kommen Dutzende Werte pro Sekunde –
    /// gespeichert und auf alle Docks angewendet wird höchstens alle 150 ms.
    /// </summary>
    private readonly System.Windows.Threading.DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    /// <summary>Bindungen an <paramref name="property"/> neu lesen (Config meldet Änderungen nicht selbst).</summary>
    private static void RefreshBindings(DependencyObject root, string property)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            foreach (var dp in new[] { System.Windows.Controls.Primitives.RangeBase.ValueProperty, TextBlock.TextProperty })
                if (BindingOperations.GetBindingExpression(child, dp) is { } be && be.ParentBinding.Path?.Path == property)
                    be.UpdateTarget();
            RefreshBindings(child, property);
        }
    }

    private bool _tuningLoad = true; // bis RefreshEffectTuning: Werte beim Aufbau des Fensters nicht speichern

    // ---------- Vorschaubilder der Hintergründe (live: aktuelle Palette, Albumcover, Farben je Effekt) ----------

    private readonly Dictionary<string, Border> _previewPictures = new();
    private readonly System.Windows.Threading.DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string? _previewSignature;
    private bool _previewBusy;

    /// <summary>Kacheln der Hintergrund-Auswahl mit Platz für ein Vorschaubild versehen und das erste Mal malen.</summary>
    private void BuildFieldPreviews()
    {
        foreach (var rb in FieldChoices.Children.OfType<RadioButton>())
        {
            // Schlüssel des Hintergrunds steht als ConverterParameter in der Bindung (z. B. „Aurora“)
            string? key = BindingOperations.GetBinding(rb, ToggleButton.IsCheckedProperty)?.ConverterParameter as string;
            if (key == null || rb.Content is not string text) continue;
            var picture = new Border
            {
                Width = NativeStill.EffectPreview.Width * 0.8, Height = NativeStill.EffectPreview.Height * 0.8,
                CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 2, 0, 6), Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
            };
            var panel = new StackPanel { Width = 150 }; // alle Knöpfe gleich breit
            panel.Children.Add(picture);
            panel.Children.Add(new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            System.Windows.Automation.AutomationProperties.SetName(rb, text); // für Suche und Bildschirmleser
            rb.Content = panel;
            _previewPictures[key] = picture;
        }
        RefreshPreviews();
        // Ändern sich die Farben (anderes Lied mit „Mit Albumcover einfärben“, andere Palette), neu malen
        _previewTimer.Tick += (_, _) => { if (IsVisible && PaletteSignature() != _previewSignature) RefreshPreviews(); };
        _previewTimer.Start();
        Closed += (_, _) => { _previewTimer.Stop(); _lyricsTimingTimer?.Stop(); };
    }

    /// <summary>Kurz warten (Palette blendet über) und dann neu malen.</summary>
    private void SchedulePreviewRefresh(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero) { RefreshPreviews(); return; }
        var t = new System.Windows.Threading.DispatcherTimer { Interval = delay };
        t.Tick += (_, _) => { t.Stop(); RefreshPreviews(); };
        t.Start();
    }

    private static NativeStill.StillPalette CurrentPalette() => App.Instance.Bar?.NativePalette ?? new NativeStill.StillPalette();

    /// <summary>Kennung der aktuellen Farben (gerundet) und der Farbquelle je Effekt: ändert sie sich, wird neu gemalt.</summary>
    private static string PaletteSignature()
    {
        var p = CurrentPalette();
        static string V(System.Numerics.Vector3 v) => $"{v.X:0.00},{v.Y:0.00},{v.Z:0.00}";
        var natural = string.Join(",", NativeStill.EffectColors.WithNatural.Where(k => NativeStill.EffectColors.UsesNatural(App.Config, k)));
        return $"{V(p.Base)}|{V(p.C0)}|{V(p.C1)}|{V(p.C2)}|{V(p.C3)}|{p.IsLightTheme}|{natural}";
    }

    /// <summary>Alle Vorschaubilder im Hintergrund neu zeichnen und einsetzen.</summary>
    private void RefreshPreviews()
    {
        if (_previewBusy || _previewPictures.Count == 0) return;
        _previewBusy = true;
        _previewSignature = PaletteSignature();
        var palette = CurrentPalette();
        Task.Run(() => NativeStill.EffectPreview.RenderAll(palette)).ContinueWith(t =>
        {
            _previewBusy = false;
            if (t.IsFaulted || t.Result is not { } previews) return;
            foreach (var (key, picture) in _previewPictures)
                if (previews.TryGetValue(key, out var img))
                    picture.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Regler „Tempo/Stärke des Effekts“ auf den gewählten Effekt stellen (bei Bild/Einfarbig ausblenden).</summary>
    private void RefreshEffectTuning()
    {
        string m = App.Config.WallpaperField;
        EffectTuning.Visibility = m is "Image" or "Solid" ? Visibility.Collapsed : Visibility.Visible;
        RotationMinutesRow.Visibility = App.Config.WallpaperRotation == "Interval" ? Visibility.Visible : Visibility.Collapsed;
        WeatherPresetRow.Visibility = m == "Weather" ? Visibility.Visible : Visibility.Collapsed;
        ColorSourceRow.Visibility = NativeStill.EffectColors.HasNatural(m) ? Visibility.Visible : Visibility.Collapsed;
        _colorSourceLoad = true;
        if (NativeStill.EffectColors.UsesNatural(App.Config, m)) ColorNatural.IsChecked = true; else ColorPalette.IsChecked = true;
        _colorSourceLoad = false;
        _tuningLoad = true;
        EffectSpeedSlider.Value = App.Config.SpeedOf(m);
        EffectGainSlider.Value = App.Config.IntensityOf(m);
        _tuningLoad = false;
        UpdateTuningText();
    }

    private void UpdateTuningText()
    {
        EffectSpeedText.Text = $"{EffectSpeedSlider.Value:0} %";
        EffectGainText.Text = $"{EffectGainSlider.Value:0} %";
    }

    private void EffectTuning_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EffectSpeedText == null || EffectGainText == null || EffectGainSlider == null) return; // noch in InitializeComponent
        UpdateTuningText();
        if (_tuningLoad) return;
        string m = App.Config.WallpaperField;
        (App.Config.EffectSpeed ??= new())[m] = Math.Round(EffectSpeedSlider.Value);
        (App.Config.EffectIntensity ??= new())[m] = Math.Round(EffectGainSlider.Value);
        NativeStill.StillRenderer.ApplyEffect(App.Config); // sofort sichtbar; gespeichert wird über ScheduleApply
    }

    private void ScheduleApply()
    {
        if (!IsLoaded) return;
        if (!_applyTimer.IsEnabled) _applyTimer.Start();
    }

    private void Close_Click(object sender, MouseButtonEventArgs e) => Close();

    // ---------- Stadt fürs Wetter ----------
    private void City_TextChanged(object sender, TextChangedEventArgs e)
    {
        var fallback = WeatherService.WallpaperCity();
        CityHint.Text = CityBox.Text.Length > 0 ? "" :
            string.IsNullOrEmpty(fallback) ? L.T("z. B. Berlin") : L.F("{0} (aus „Still“)", fallback);
    }

    private void City_LostFocus(object sender, RoutedEventArgs e) => ScheduleApply();

    private void Tasks_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        TasksBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        ScheduleApply();
        Keyboard.ClearFocus();
    }

    private void City_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CityBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        ScheduleApply();
        Keyboard.ClearFocus();
    }

    /// <summary>Eigenes Bild für den Start-Knopf wählen (wird nach %AppData%\GlassBar kopiert).</summary>
    private void StartIconCustom_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Bild für den Start-Knopf"),
            Filter = L.T("Bilder (*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif"),
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                var dest = Path.Combine(Config.Folder, "start-icon" + Path.GetExtension(dlg.FileName).ToLowerInvariant());
                foreach (var old in Directory.GetFiles(Config.Folder, "start-icon.*")) File.Delete(old);
                File.Copy(dlg.FileName, dest, true);
                App.Config.StartIconPath = dest;
                App.Config.StartIcon = "Custom";
            }
            catch (Exception ex) { MessageBox.Show(this, L.T("Das Bild konnte nicht übernommen werden:") + "\n" + ex.Message, "GlassBar"); }
        }
        // Abgebrochen: Auswahl wieder auf den gespeicherten Stand
        StartIconCustom.IsChecked = App.Config.StartIcon == "Custom";
        ScheduleApply();
    }

    // ---------- Updates über GitHub ----------
    private Updater.Release? _update;
    private bool _updateBusy;

    private void ShowVersion(string? extra = null) =>
        UpdateStatus.Text = L.F("Installiert: Version {0}", Updater.Current.ToString(3)) + (extra != null ? " · " + extra : "");

    /// <summary>Beim Öffnen leise nachsehen, ob es etwas Neues gibt.</summary>
    private async void CheckUpdateQuietly()
    {
        ShowVersion();
        if (Updater.Available is { } known) { OfferUpdate(known); return; }
        try
        {
            var r = await Updater.GetLatestAsync();
            if (r != null && r.Version > Updater.Current) OfferUpdate(r);
        }
        catch { /* offline o. Ä.: nur der Knopf bleibt */ }
    }

    private void OfferUpdate(Updater.Release r)
    {
        _update = r;
        Updater.Remember(r);
        ShowVersion(L.F("Neu: Version {0}", r.Version.ToString(3)));
        UpdateButton.Content = L.F("Auf {0} aktualisieren", r.Version.ToString(3));
        UpdateButton.ToolTip = string.IsNullOrWhiteSpace(r.Notes) ? r.Name : r.Notes;
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        try
        {
            if (_update == null)
            {
                UpdateButton.Content = L.T("Suche …");
                var r = await Updater.GetLatestAsync();
                if (r == null || r.Version <= Updater.Current)
                {
                    ShowVersion(L.T("Du hast die neueste Version."));
                    UpdateButton.Content = L.T("Nach Updates suchen");
                    return;
                }
                OfferUpdate(r);
                return; // erst anzeigen, beim nächsten Klick installieren
            }

            var release = _update;
            var progress = new Progress<double>(p => UpdateButton.Content = L.F("Lade … {0} %", Math.Round(p * 100)));
            if (await Updater.PrepareAsync(release, progress))
            {
                UpdateButton.Content = L.T("Starte neu …");
                App.Instance.Quit(); // das Update-Skript ersetzt die Dateien und startet GlassBar wieder
            }
            else
            {
                // Setup läuft: es beendet GlassBar gleich selbst und startet die neue Version
                UpdateButton.Content = L.T("Installiere …");
                return;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            ShowVersion(L.T("Update abgebrochen (keine Administratorrechte)."));
            UpdateButton.Content = _update != null ? L.F("Auf {0} aktualisieren", _update.Version.ToString(3)) : L.T("Nach Updates suchen");
        }
        catch (Exception ex)
        {
            ShowVersion(L.F("Update fehlgeschlagen: {0}", ex.Message));
            UpdateButton.Content = _update != null ? L.F("Auf {0} aktualisieren", _update.Version.ToString(3)) : L.T("Nach Updates suchen");
        }
        finally
        {
            _updateBusy = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        App.Config.Save();
        App.Instance.Restart();
    }

    private void Link_Navigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch { }
        e.Handled = true;
    }

    /// <summary>Galerie mit Windows-Symbolen für den Desktop-Stapel, dazu „Anderes Windows-Symbol …“.</summary>
    private void BuildDesktopGallery()
    {
        DesktopGallery.Children.Clear();
        foreach (var (spec, name) in ShellIcons.Gallery)
        {
            var icon = ShellIcons.Load(spec, 48);
            if (icon == null) continue; // gibt es auf diesem Windows nicht
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Segment"), GroupName = "DesktopIcon", ToolTip = L.T(name), Tag = spec,
                Content = new Image { Source = icon, Width = 22, Height = 22 },
                IsChecked = App.Config.DesktopIcon == "Sys" && App.Config.DesktopIconSource == spec,
            };
            rb.Checked += (_, _) => { App.Config.DesktopIcon = "Sys"; App.Config.DesktopIconSource = spec; ScheduleApply(); };
            DesktopGallery.Children.Add(rb);
        }
        var other = new RadioButton
        {
            Style = (Style)FindResource("Segment"), GroupName = "DesktopIcon", Content = L.T("Anderes Windows-Symbol …"),
            IsChecked = App.Config.DesktopIcon == "Sys" && !ShellIcons.Gallery.Any(g => g.Spec == App.Config.DesktopIconSource),
        };
        other.Click += (_, _) =>
        {
            var picked = ShellIcons.Pick(new WindowInteropHelper(this).Handle, App.Config.DesktopIconSource);
            if (picked != null) { App.Config.DesktopIcon = "Sys"; App.Config.DesktopIconSource = picked; }
            BuildDesktopGallery(); // Auswahl neu anzeigen
            ScheduleApply();
        };
        DesktopGallery.Children.Add(other);
    }

    /// <summary>Eigenes Bild für den Desktop-Stapel wählen (wird nach %AppData%\GlassBar kopiert).</summary>
    private void DesktopIconCustom_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Bild für den Desktop-Stapel"),
            Filter = L.T("Bilder (*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif"),
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                var dest = Path.Combine(Config.Folder, "desktop-icon" + Path.GetExtension(dlg.FileName).ToLowerInvariant());
                foreach (var old in Directory.GetFiles(Config.Folder, "desktop-icon.*")) File.Delete(old);
                File.Copy(dlg.FileName, dest, true);
                App.Config.DesktopIconPath = dest;
                App.Config.DesktopIcon = "Custom";
            }
            catch (Exception ex) { MessageBox.Show(this, L.T("Das Bild konnte nicht übernommen werden:") + "\n" + ex.Message, "GlassBar"); }
        }
        DesktopIconCustom.IsChecked = App.Config.DesktopIcon == "Custom";
        ScheduleApply();
    }

    private void Autostart_Click(object sender, RoutedEventArgs e)
    {
        Native.Autostart = AutostartBox.IsChecked == true;
        AutostartBox.IsChecked = Native.Autostart; // Rückfrage abgelehnt? Dann den echten Stand zeigen
        FastStartBox.IsEnabled = AutostartBox.IsChecked == true;
    }

    /// <summary>Hohe Priorität beim Start: Einstellung merken und die Autostart-Aufgabe mit neuer Priorität anlegen.</summary>
    private async void FastStart_Click(object sender, RoutedEventArgs e)
    {
        bool want = FastStartBox.IsChecked == true;
        bool before = App.Config.FastStart;
        App.Config.FastStart = want;
        FastStartBox.IsEnabled = false;
        try
        {
            bool ok = await Task.Run(Native.UpdateAutostartPriority);
            if (!ok) App.Config.FastStart = before; // Rückfrage abgelehnt: alles bleibt, wie es war
            App.Config.Save();
            FastStartBox.IsChecked = App.Config.FastStart;
        }
        finally { FastStartBox.IsEnabled = AutostartBox.IsChecked == true; }
    }

    /// <summary>NVIDIA-Symbol holen: Aufgabe einrichten bzw. entfernen (je eine Windows-Abfrage).</summary>
    private async void NvidiaTray_Click(object sender, RoutedEventArgs e)
    {
        bool want = NvidiaTrayBox.IsChecked == true;
        NvidiaTrayBox.IsEnabled = false;
        try
        {
            bool installed = await Task.Run(() => want ? NvidiaTray.Install() : !NvidiaTray.Uninstall());
            App.Config.NvidiaTrayFix = installed;
            App.Config.Save();
            NvidiaTrayBox.IsChecked = installed; // Abfrage abgelehnt? Dann den echten Stand zeigen
            // Gleich jetzt holen, wenn das Symbol fehlt (sonst erst beim nächsten Start)
            if (installed && want) _ = Task.Run(NvidiaTray.Run);
        }
        finally { NvidiaTrayBox.IsEnabled = true; }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        App.Config.ResetAppearanceAndBehavior();
        _still = null; // Darstellung kann sich geändert haben -> Werte neu lesen
        BuildInlineStillRows();
        DataContext = null;
        DataContext = App.Config;
        RefreshEffectTuning();
        App.Config.Save();
        App.Instance.ApplySettingsToDocks();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Native.Launch("explorer.exe", $"\"{Config.Folder}\"");

    private void Quit_Click(object sender, RoutedEventArgs e) => App.Instance.Quit();

    private void WhatsNew_Click(object sender, RoutedEventArgs e) => WhatsNew.ShowRecent();

    /// <summary>Fehlerprotokoll im Editor öffnen (für Fehlermeldungen auf GitHub); gibt es keins, den Ordner zeigen.</summary>
    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(Log.FilePath)) Native.Launch("notepad.exe", $"\"{Log.FilePath}\"");
        else
        {
            MessageBox.Show(this, L.T("Es gibt noch kein Protokoll – bisher ist kein Fehler aufgetreten."), "GlassBar", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = L.T(SettingsTransfer.FileFilter),
            FileName = $"GlassBar-{DateTime.Now:yyyy-MM-dd}.glassbar",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            App.Config.Save();
            SettingsTransfer.Export(dlg.FileName);
            MessageBox.Show(this, L.F("Einstellungen gespeichert in {0}", dlg.FileName), "GlassBar", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen exportieren", ex);
            MessageBox.Show(this, L.T("Die Einstellungen ließen sich nicht exportieren.") + "\n\n" + ex.Message, "GlassBar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = L.T(SettingsTransfer.FileFilter),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;
        if (MessageBox.Show(this, L.T("Alle Einstellungen werden durch die aus der Datei ersetzt. GlassBar startet dafür neu. Fortfahren?"),
                "GlassBar", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (SettingsTransfer.Prepare(dlg.FileName) is { } error)
        {
            MessageBox.Show(this, error, "GlassBar", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        App.Instance.Restart();
    }
}

/// <summary>Für Auswahlknöpfe: true, wenn der Wert dem Parameter entspricht.</summary>
public class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter?.ToString() ?? "" : Binding.DoNothing;
}
