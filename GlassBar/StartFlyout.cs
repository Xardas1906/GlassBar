using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GlassBar;

/// <summary>
/// Eigenes Startmenü über dem Dock (Einstellung „Startmenü von GlassBar“): oben die Suche, darunter Angeheftet,
/// Zuletzt und Alle Apps, unten Konto, Einstellungen, Sperren und Ein/Aus. Beim Tippen wird daraus die Trefferliste.
/// Das Fenster wird einmal gebaut und danach nur ein- und ausgeblendet.
/// </summary>
internal sealed class StartFlyout : FlyoutBase
{
    private const int Columns = 6;
    private readonly TextBox _box;
    private readonly TextBlock _hint;
    private readonly StackPanel _home = new(), _results = new();
    private readonly ScrollViewer _scroll;
    private readonly List<(Border Cell, StartItem Item)> _nav = new();
    private readonly Func<IEnumerable<string>> _dockPins;
    private readonly Action<string> _pinToDock;
    private int _selected = -1;
    private bool _moved; // Auswahl selbst geändert: nachkommende Dateien lassen sie dann stehen
    private System.Drawing.Point _mouse;
    private ToolTip? _tip;
    private int _generation;
    private bool _homeStale = true;

    public StartFlyout(Func<IEnumerable<string>> dockPins, Action<string> pinToDock)
    {
        _dockPins = dockPins;
        _pinToDock = pinToDock;
        Title = "GlassBar Start";
        KeepAlive = true;
        SizeToContent = SizeToContent.Manual;
        Width = 640;
        Height = 604;

        _box = new TextBox
        {
            FontSize = 15, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center,
            Foreground = Theme.Get("Fg"), CaretBrush = Theme.Get("Fg"),
        };
        _box.SetResourceReference(ForegroundProperty, "Fg");
        _box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Fg");
        System.Windows.Automation.AutomationProperties.SetName(_box, L.T("Suche"));
        _hint = Label(L.T("Apps, Dateien und das Web durchsuchen"), 15, "FgDim");
        _hint.IsHitTestVisible = false; _hint.Margin = new Thickness(3, 0, 0, 0);
        var glass = Glyph("\uE721", 15); glass.Margin = new Thickness(14, 0, 10, 0);
        var search = new DockPanel { Children = { glass, new Grid { Children = { _hint, _box } } } };
        var searchBox = new Border { Height = 48, CornerRadius = new CornerRadius(10), Child = search, Margin = new Thickness(16, 16, 16, 8) };
        searchBox.SetResourceReference(Border.BackgroundProperty, "Field");
        searchBox.MouseLeftButtonDown += (_, _) => _box.Focus();

        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Margin = new Thickness(16, 0, 16, 0),
            Content = new Grid { Children = { _home, _results } },
        };
        var footer = Footer();
        DockPanel.SetDock(searchBox, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        Content = new DockPanel { Children = { searchBox, footer, _scroll } };

        _box.TextChanged += (_, _) => Search();
        PreviewKeyDown += OnKey;
        IsVisibleChanged += (_, _) => { if (IsVisible) Opened(); };
        StartApps.Changed += OnAppsChanged;
        Closed += (_, _) => StartApps.Changed -= OnAppsChanged;
    }

    private void OnAppsChanged() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        _homeStale = true;
        // nicht unter der Maus umbauen: nur, wenn das Fenster zu ist oder noch leer war
        if (_drag == null && (!IsVisible || _home.Children.Count == 0 || _nav.Count < 12)) BuildHome();
    });

    private void Opened()
    {
        _mouse = System.Windows.Forms.Cursor.Position;
        StartApps.Refresh();
        if (_box.Text.Length > 0) _box.Clear();
        if (_homeStale) BuildHome();
        Show(home: true);
        _scroll.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { _box.Focus(); Keyboard.Focus(_box); });
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _box.Focus();
        Keyboard.Focus(_box);
    }

    private void Show(bool home)
    {
        _home.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        _results.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        _hint.Visibility = home ? Visibility.Visible : Visibility.Hidden;
        if (home) { CollectNav(_home); Select(-1); }
    }

    // ---------- Startseite ----------
    private void BuildHome()
    {
        _homeStale = false;
        _home.Children.Clear();
        var pins = Pinned();
        if (pins.Count > 0) { _home.Children.Add(Section(L.T("Angeheftet"))); _home.Children.Add(Tiles(pins, movable: true)); }
        if (StartApps.Recent.Count > 0)
        {
            _home.Children.Add(Section(L.T("Zuletzt")));
            var two = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            foreach (var f in StartApps.Recent) two.Children.Add(Row(f, sub: false));
            _home.Children.Add(two);
        }
        _home.Children.Add(Section(L.T("Alle Apps")));
        _home.Children.Add(StartApps.All.Count > 0 ? Tiles(StartApps.All) : Label(L.T("Wird geladen …"), 13, "FgSub"));
        if (_home.Visibility == Visibility.Visible) { CollectNav(_home); Select(-1); }
    }

    /// <summary>Eigene Liste; solange sie nie geändert wurde, das im Dock Angeheftete.</summary>
    private List<StartItem> Pinned() =>
        (App.Config.StartPins ?? _dockPins()).Select(Resolve).Where(x => x != null).Cast<StartItem>().DistinctBy(x => x.Path).ToList();

    private static StartItem? Resolve(string path)
    {
        string name = PackagedApps.IsShellPath(path) || path.Contains("://") ? "" : Path.GetFileNameWithoutExtension(path);
        return StartApps.All.FirstOrDefault(a => a.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || a.IconSource?.Equals(path, StringComparison.OrdinalIgnoreCase) == true)
            ?? (name.Length > 0 ? StartApps.All.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : null)
            ?? (File.Exists(path) ? new StartItem { Name = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? AppButton.ExeTitle(path) : name, Path = path } : null);
    }

    private static TextBlock Section(string text)
    {
        var t = Label(text, 13, "FgSub");
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(6, 12, 0, 6);
        return t;
    }

    /// <summary>Neue Reihenfolge des Angehefteten merken.</summary>
    private void SavePins(List<string> paths)
    {
        // Was gerade nicht zu finden ist (etwa auf einem abgezogenen Laufwerk), bleibt hinten in der Liste
        if (App.Config.StartPins is { } old) paths.AddRange(old.Where(p => Resolve(p) == null));
        App.Config.StartPins = paths;
        App.Config.Save();
        BuildHome();
    }

    private const double TileHeight = 88;

    private UIElement Tiles(IEnumerable<StartItem> items, bool movable = false)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = Columns };
        foreach (var i in items)
        {
            var name = Label(i.Name, 12, "Fg");
            name.TextAlignment = TextAlignment.Center; name.Margin = new Thickness(4, 8, 4, 0);
            var icon = Icon(i, 40); icon.HorizontalAlignment = HorizontalAlignment.Center;
            var cell = Cell(i, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, name } }, TileHeight);
            if (movable) cell.MouseLeftButtonDown += (_, e) => Press(grid, cell, e);
            grid.Children.Add(cell);
        }
        return grid;
    }

    private Border Row(StartItem i, bool sub)
    {
        var icon = Icon(i, sub ? 28 : 24); icon.Margin = new Thickness(8, 0, 12, 0);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Label(i.Name, 13, "Fg") } };
        if (sub && i.Sub.Length > 0) text.Children.Add(Label(i.Sub, 11, "FgSub"));
        return Cell(i, new DockPanel { Children = { icon, text } }, sub ? 48 : 40);
    }

    private Border Cell(StartItem item, UIElement content, double height)
    {
        var b = new Border { Height = height, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = content, Tag = item };
        if (item.Kind == StartItem.Kinds.File)
        {
            var tip = new ToolTip { Content = item.Path };
            tip.Opened += (_, _) => _tip = tip;
            b.ToolTip = tip;
        }
        System.Windows.Automation.AutomationProperties.SetName(b, item.Name);
        // Nur bei echter Bewegung: WPF meldet MouseMove auch, wenn sich der Inhalt unter der ruhenden Maus ändert –
        // die Eingabetaste würde sonst das starten, was zufällig dort liegt
        b.MouseMove += (_, _) =>
        {
            var at = System.Windows.Forms.Cursor.Position;
            if (at == _mouse) return;
            _mouse = at;
            if (_drag != null && DragMove()) return;
            int n = _nav.FindIndex(x => x.Cell == b); 
            _moved = true;
            if (n != _selected) Select(n, scroll: false);
        };
        // Ein Klick beginnt und endet auf derselben Kachel. Sonst startete nach Esc beim Ziehen, was beim Loslassen darunterliegt.
        b.MouseLeftButtonDown += (_, _) => _pressed = b;
        b.MouseLeftButtonUp += (_, _) =>
        {
            bool click = _pressed == b;
            _pressed = null;
            if (!EndDrag(keep: true) && click) Start(item, admin: false);
        };
        b.LostMouseCapture += (_, _) => EndDrag(keep: false);
        b.MouseRightButtonUp += (_, e) => { e.Handled = true; Menu(item); };
        return b;
    }

    // ---------- Angeheftetes anordnen ----------
    // Die Kacheln bleiben beim Ziehen an ihrem Platz im Raster und werden nur verschoben gezeichnet:
    // Umhängen nähme der gezogenen Kachel die Maus weg.
    private sealed class Drag
    {
        public required System.Windows.Controls.Primitives.UniformGrid Grid;
        public required List<Border> Order;   // Kacheln in der Reihenfolge, die beim Loslassen gilt
        public required Border Cell;
        public required Point From;           // Maus beim Drücken
        public bool Moving;
    }
    private Drag? _drag;
    private Border? _pressed;

    private void Press(System.Windows.Controls.Primitives.UniformGrid grid, Border cell, MouseButtonEventArgs e)
    {
        if (grid.Children.Count < 2) return;
        _drag = new Drag { Grid = grid, Order = grid.Children.Cast<Border>().ToList(), Cell = cell, From = e.GetPosition(grid) };
        cell.CaptureMouse();
    }

    /// <returns>Wird gezogen? (sonst ist es noch ein Klick)</returns>
    private bool DragMove()
    {
        var d = _drag!;
        var by = Mouse.GetPosition(d.Grid) - d.From;
        if (!d.Moving)
        {
            if (Math.Abs(by.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(by.Y) < SystemParameters.MinimumVerticalDragDistance) return false;
            d.Moving = true;
            Select(-1);
            d.Cell.Background = Theme.Get("Hover");
            d.Cell.Opacity = 0.85;
            Panel.SetZIndex(d.Cell, 1);
        }
        int home = d.Grid.Children.IndexOf(d.Cell);
        double width = d.Grid.ActualWidth / Columns;
        var at = StartPins.Place(home, Columns, width, TileHeight) + by;
        Shift(d.Cell, by, animate: false);
        int slot = StartPins.Slot(at.X + width / 2, at.Y + TileHeight / 2, Columns, width, TileHeight, d.Order.Count);
        if (slot == d.Order.IndexOf(d.Cell)) return true;
        StartPins.Move(d.Order, d.Order.IndexOf(d.Cell), slot);
        for (int i = 0; i < d.Order.Count; i++)
            if (d.Order[i] != d.Cell)
                Shift(d.Order[i], StartPins.Place(i, Columns, width, TileHeight) - StartPins.Place(d.Grid.Children.IndexOf(d.Order[i]), Columns, width, TileHeight), animate: true);
        return true;
    }

    private static void Shift(Border cell, Vector by, bool animate)
    {
        if (cell.RenderTransform is not TranslateTransform { IsFrozen: false } t) cell.RenderTransform = t = new TranslateTransform();
        if (!animate) { (t.X, t.Y) = (by.X, by.Y); return; }
        var time = TimeSpan.FromMilliseconds(160);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(by.X, time) { EasingFunction = ease });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(by.Y, time) { EasingFunction = ease });
    }

    /// <param name="keep">false: abgebrochen, alles springt zurück.</param>
    /// <returns>Wurde gezogen? Dann ist das Loslassen kein Klick.</returns>
    private bool EndDrag(bool keep)
    {
        if (_drag is not { } d) return false;
        _drag = null; // vor dem Loslassen: LostMouseCapture kommt sofort
        d.Cell.ReleaseMouseCapture();
        if (!d.Moving) return false;
        var before = d.Grid.Children.Cast<Border>();
        if (keep && !d.Order.SequenceEqual(before)) SavePins(d.Order.Select(c => ((StartItem)c.Tag).Path).ToList());
        else BuildHome();
        return true;
    }

    // ---------- Trefferliste ----------
    private async void Search()
    {
        int gen = ++_generation;
        if (_tip != null) _tip.IsOpen = false; // der Hinweis gehört zu einem Eintrag, der gleich verschwindet
        string q = _box.Text.Trim();
        if (q.Length == 0) { Show(home: true); return; }

        var top = Commands(q);
        var apps = StartSearch.Find(q, StartApps.All, 6, i => App.Config.StartUsage.GetValueOrDefault(i.Path));
        var settings = StartSearch.Find(q, StartSearch.Settings, 3);
        var actions = StartSearch.Find(q, StartActions.All, 2);
        // Ein Programm geht vor – außer die Einstellung passt deutlich besser
        int best(List<StartItem> l) => l.Count == 0 ? 0 : l.Max(i => StartSearch.Score(q, i.Name, i.Keywords));
        var rest = best(settings) > best(apps) + 100 ? settings.Concat(apps) : apps.Concat(settings);
        // Befehle vor Programmen nur, wenn sie klar gemeint sind („sperren“, „neu starten“)
        var found = top.Concat(q.Length >= 3 && best(actions) > Math.Max(best(apps), best(settings)) ? actions.Concat(rest) : rest.Concat(actions)).ToList();
        var web = Web(q);
        _moved = false;
        Fill(found, web, keepSelection: false);

        await Task.Delay(120); // erst suchen, wenn kurz nicht getippt wird
        if (gen != _generation) return;
        var files = await StartSearch.FilesAsync(q);
        if (gen != _generation || files.Count == 0) return;
        Fill(found.Concat(files).ToList(), web, keepSelection: true);
    }

    private void Fill(List<StartItem> found, StartItem web, bool keepSelection)
    {
        var selected = keepSelection && _moved && _selected >= 0 && _selected < _nav.Count ? _nav[_selected].Item : null;
        _results.Children.Clear();
        foreach (var i in found.Append(web)) _results.Children.Add(Row(i, sub: true));
        Show(home: false);
        CollectNav(_results);
        Select(selected == null ? 0 : Math.Max(0, _nav.FindIndex(x => x.Item == selected)), scroll: !keepSelection);
    }

    private static StartItem Web(string q) => new()
    {
        Name = L.F("„{0}“ im Web suchen", q), Path = StartSearch.WebUrl(q), Sub = "Google", Kind = StartItem.Kinds.Command, Glyph = "\uE774",
    };

    private static List<StartItem> Commands(string q)
    {
        var list = new List<StartItem>();
        if (StartSearch.Calculate(q) is { } v)
        {
            string text = Math.Round(v, 10).ToString("#,0.##########", L.Culture), plain = Math.Round(v, 10).ToString("0.##########", L.Culture);
            list.Add(new StartItem { Name = "= " + text, Path = "", Sub = L.T("Eingabetaste kopiert das Ergebnis"), Kind = StartItem.Kinds.Command, Glyph = "\uE8EF", Run = () => Clipboard.SetText(plain) });
        }
        if (StartSearch.ParseTimer(q) is { } t)
            list.Add(new StartItem { Name = L.F("Timer auf {0} stellen", StartTimer.Format(t)), Path = "", Sub = L.T("Meldet sich über dem Dock"), Kind = StartItem.Kinds.Command, Glyph = "\uE916", Run = () => StartTimer.Start(t) });
        if (q.StartsWith("timer", StringComparison.OrdinalIgnoreCase) && StartTimer.Remaining is { } left)
            list.Add(new StartItem { Name = L.F("Timer läuft noch {0}", StartTimer.Format(left)), Path = "", Sub = L.T("Eingabetaste bricht ihn ab"), Kind = StartItem.Kinds.Command, Glyph = "\uE711", Run = StartTimer.Cancel });
        if (StartSearch.ParseSite(q) is { } s)
            list.Add(new StartItem { Name = L.F("„{0}“ auf {1} suchen", s.Term, s.Site), Path = s.Url, Sub = s.Site, Kind = StartItem.Kinds.Command, Glyph = "\uE774" });
        if (StartSearch.ParseUrl(q) is { } url)
            list.Add(new StartItem { Name = url, Path = url, Sub = L.T("Adresse öffnen"), Kind = StartItem.Kinds.Command, Glyph = "\uE774" });
        return list;
    }

    // ---------- Auswahl und Tastatur ----------
    private void CollectNav(Panel root)
    {
        _nav.Clear();
        void Walk(Panel p)
        {
            foreach (UIElement e in p.Children)
                if (e is Border { Tag: StartItem i } b) _nav.Add((b, i));
                else if (e is Panel sub) Walk(sub);
        }
        Walk(root);
    }

    private void Select(int index, bool scroll = true)
    {
        foreach (var (cell, _) in _nav) if (cell.Background != Brushes.Transparent) cell.Background = Brushes.Transparent;
        _selected = index >= 0 && index < _nav.Count ? index : -1;
        if (_selected < 0) return;
        _nav[_selected].Cell.Background = Theme.Get("Hover");
        if (scroll) _nav[_selected].Cell.BringIntoView();
    }

    /// <summary>Nächster Eintrag in der Zeile darüber bzw. darunter, möglichst senkrecht.</summary>
    private int Vertical(int dir)
    {
        if (_selected < 0) return dir > 0 ? 0 : -1;
        Rect At(int i) => _nav[i].Cell.TransformToAncestor((Visual)_scroll.Content).TransformBounds(new Rect(_nav[i].Cell.RenderSize));
        var from = At(_selected);
        int best = _selected;
        double line = double.NaN, off = double.MaxValue;
        for (int i = _selected + dir; i >= 0 && i < _nav.Count; i += dir)
        {
            var r = At(i);
            if (Math.Abs(r.Top - from.Top) < 1) continue; // gleiche Zeile
            if (double.IsNaN(line)) line = r.Top;
            else if (Math.Abs(r.Top - line) > 1) break;   // Zeile zu Ende
            double d = Math.Abs(r.Left + r.Width / 2 - from.Left - from.Width / 2);
            if (d < off) { off = d; best = i; }
        }
        return best;
    }

    /// <summary>Ein offenes Menü nimmt keinen Fokus: Esc schließt erst nur das Menü. (Vor der Behandlung in FlyoutBase.)</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_drag is { Moving: true })
        {
            // Beim Ziehen bricht Esc nur das Ziehen ab; andere Tasten würden die Kacheln darunter austauschen
            if (e.Key == Key.Escape) EndDrag(keep: false);
            e.Handled = true;
            return;
        }
        if (SuppressClose)
        {
            ModernMenu.CloseAll();
            if (e.Key == Key.Escape) { e.Handled = true; return; }
        }
        base.OnPreviewKeyDown(e);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool home = _home.Visibility == Visibility.Visible;
        switch (e.Key)
        {
            case Key.Down: Select(Vertical(1)); break;
            case Key.Up: Select(Vertical(-1)); break;
            case Key.Right when home && _selected >= 0: Select(Math.Min(_selected + 1, _nav.Count - 1)); break;
            case Key.Left when home && _selected >= 0: Select(Math.Max(_selected - 1, 0)); break;
            case Key.Tab: Select(_nav.Count == 0 ? -1 : (_selected + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1) + _nav.Count) % _nav.Count); break;
            case Key.Enter when e.IsRepeat: break; // gehaltene Taste soll keine Rückfrage bestätigen
            case Key.Enter when _selected >= 0: Start(_nav[_selected].Item, admin: Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)); break;
            default: return;
        }
        _moved = true;
        e.Handled = true;
    }

    // ---------- Öffnen und Menü ----------
    private DateTime _askedAt;

    /// <summary>Rückfrage statt der Trefferliste; weitertippen oder Esc bricht ab.</summary>
    private void Ask(StartItem item)
    {
        _generation++; // nachkommende Dateitreffer verwerfen
        _askedAt = DateTime.UtcNow;
        _results.Children.Clear();
        _results.Children.Add(Row(new StartItem { Name = item.Confirm!, Path = "", Sub = L.T("Eingabetaste oder Klick bestätigt, Esc bricht ab"), Kind = StartItem.Kinds.Command, Glyph = item.Glyph, Run = item.Run }, sub: true));
        Show(home: false);
        CollectNav(_results);
        Select(0);
    }

    private void Start(StartItem item, bool admin)
    {
        if (item.Confirm != null) { Ask(item); return; }
        if ((DateTime.UtcNow - _askedAt).TotalMilliseconds < 500) return; // Doppelklick ist keine Bestätigung
        SafeClose();
        if (item.Kind == StartItem.Kinds.App)
        {
            App.Config.StartUsage[item.Path] = App.Config.StartUsage.GetValueOrDefault(item.Path) + 1;
            App.Config.Save();
        }
        try
        {
            if (item.Run != null) item.Run();
            else if (admin && item.Shortcut != null) Ui.RunAsAdmin(item.Shortcut);
            else Native.Launch(item.Path);
        }
        catch (Exception ex) { Log.Error("Startfenster: öffnen", ex); }
    }

    private void Menu(StartItem i)
    {
        if (i.Kind is StartItem.Kinds.Command) return;
        var m = new List<MenuEntry> { new(L.T("Öffnen"), "\uE8E5", () => Start(i, false)) };
        if (i.Shortcut != null) m.Add(new(L.T("Als Administrator ausführen"), "\uE7EF", () => Start(i, true)));
        string? file = i.Kind == StartItem.Kinds.File ? i.Path : i.Shortcut;
        if (file != null)
            m.Add(new(L.T("Dateispeicherort öffnen"), "\uE838", () =>
            {
                SafeClose();
                string target = i.Kind == StartItem.Kinds.File ? file : Native.ResolveShortcut(file).Target;
                Native.Launch("explorer.exe", $"/select,\"{(File.Exists(target) || Directory.Exists(target) ? target : file)}\"");
            }));
        if (i.Kind == StartItem.Kinds.App)
        {
            m.Add(MenuEntry.Separator);
            var pins = Pinned().Select(p => p.Path).ToList();
            bool pinned = pins.Contains(i.Path);
            if (pins.IndexOf(i.Path) > 0)
                m.Add(new(L.T("Ganz nach vorn"), "\uE74A", () => { StartPins.Move(pins, pins.IndexOf(i.Path), 0); SavePins(pins); }));
            m.Add(new(pinned ? L.T("Von Start lösen") : L.T("An Start anheften"), pinned ? "\uE77A" : "\uE718", () =>
            {
                if (!pins.Remove(i.Path)) pins.Add(i.Path);
                SavePins(pins);
            }));
            if (!i.Path.Contains("://")) m.Add(new(L.T("An Taskleiste anheften"), "\uE840", () => _pinToDock(i.Path)));
            m.Add(MenuEntry.Separator);
            // Windows entfernt Programme je nach Art verschieden – das überlassen wir seiner eigenen Liste
            m.Add(new(L.T("Deinstallieren …"), "\uE74D", () => { SafeClose(); Native.Launch(i.Path.StartsWith("steam://") ? i.Path.Replace("rungameid", "uninstall") : "ms-settings:appsfeatures"); }));
        }
        ShowMenu(m);
    }

    // ---------- Fußzeile ----------
    [DllImport("secur32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserNameEx(int format, System.Text.StringBuilder name, ref int size);

    private UIElement Footer()
    {
        var sb = new System.Text.StringBuilder(256);
        int n = sb.Capacity;
        string user = GetUserNameEx(3 /* NameDisplay */, sb, ref n) && sb.Length > 0 ? sb.ToString() : Environment.UserName;

        var picture = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(6, 0, 10, 0) };
        if (UserPicture() is { } img) picture.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        else
        {
            picture.SetResourceReference(Border.BackgroundProperty, "Accent");
            picture.Child = new TextBlock { Text = user[..1].ToUpper(), Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        var account = Button(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), Children = { picture, Label(user, 13, "Fg") } }, L.T("Konto"),
            () => { SafeClose(); Native.Launch("ms-settings:yourinfo"); });
        account.HorizontalAlignment = HorizontalAlignment.Left;

        var right = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            Button(Glyph("\uE713", 16), L.T("Windows-Einstellungen"), () => { SafeClose(); Native.Launch("ms-settings:"); }, 40),
            Button(Glyph("\uE72E", 16), L.T("Sperren"), () => { SafeClose(); Session.Lock(); }, 40),
            Button(Glyph("\uE7E8", 16), L.T("Ein/Aus"), Power, 40),
        } };
        DockPanel.SetDock(right, Dock.Right);
        return new DockPanel { Margin = new Thickness(12, 8, 12, 12), Height = 40, Children = { right, account } };
    }

    private void Power() => ShowMenu(Session.PowerEntries(SafeClose));

    private static ImageSource? UserPicture()
    {
        try
        {
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\" + sid);
            if (k?.GetValue("Image96") is not string file || !File.Exists(file)) return null;
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 60; b.UriSource = new Uri(file); b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; }
    }

    // ---------- Bausteine ----------
    private static Border Button(UIElement content, string name, Action action, double width = double.NaN)
    {
        var b = new Border { Width = width, Height = 40, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = content, ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.MouseEnter += (_, _) => b.Background = Theme.Get("Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => action();
        return b;
    }

    private static FrameworkElement Icon(StartItem i, double size)
    {
        if (i.Glyph is { } g) { var t = Glyph(g, size * 0.6); t.Width = size; t.TextAlignment = TextAlignment.Center; return t; }
        var img = new Image { Width = size, Height = size };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetBinding(Image.SourceProperty, new Binding(nameof(StartItem.Icon)) { Source = i });
        return img;
    }

    internal static TextBlock Glyph(string text, double size)
    {
        var t = Label(text, size, "Fg");
        t.FontFamily = IconFont; t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    internal static TextBlock Label(string text, double size, string brush)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
}

/// <summary>Rechnen im Raster des Angehefteten.</summary>
internal static class StartPins
{
    /// <summary>Linke obere Ecke des Platzes.</summary>
    public static Point Place(int index, int columns, double width, double height) => new(index % columns * width, index / columns * height);

    /// <summary>Platz unter dem Punkt; außerhalb der nächstgelegene.</summary>
    public static int Slot(double x, double y, int columns, double width, double height, int count)
    {
        int column = (int)Math.Clamp(Math.Floor(x / width), 0, columns - 1), row = (int)Math.Clamp(Math.Floor(y / height), 0, (count - 1) / columns);
        return Math.Min(row * columns + column, count - 1);
    }

    public static void Move<T>(List<T> list, int from, int to)
    {
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
    }
}

/// <summary>Befehle in der Suche des Startfensters.</summary>
internal static class StartActions
{
    private static List<StartItem>? _all;
    public static IReadOnlyList<StartItem> All => _all ??= new()
    {
        Do(L.T("Sperren"), "\uE72E", "lock bildschirm pc screen", Session.Lock),
        Do(L.T("Energie sparen"), "\uE708", "sleep standby schlafen ruhezustand", Session.Sleep),
        Do(L.T("Neu starten"), "\uE777", "restart reboot neustart pc computer", () => Session.Shutdown("/r /t 0"), L.T("PC wirklich neu starten?")),
        Do(L.T("Herunterfahren"), "\uE7E8", "shutdown ausschalten aus pc computer power off", () => Session.Shutdown("/s /t 0"), L.T("PC wirklich herunterfahren?")),
        Do(L.T("Abmelden"), "\uF3B1", "logoff logout sign out", () => Session.Shutdown("/l"), L.T("Wirklich abmelden?")),
        Do(L.T("Bildschirmfoto aufnehmen"), "\uE722", "screenshot snipping ausschneiden", () => Native.Launch("ms-screenclip:")),
        Do(L.T("Farbe vom Bildschirm aufnehmen"), "\uEF3C", "farbwähler pipette color picker", QuickFlyout.PickColor),
        Do(L.T("GlassBar-Einstellungen"), "\uE713", "dock settings optionen", SettingsWindow.ShowSingle),
    };

    private static StartItem Do(string name, string glyph, string keywords, Action run, string? confirm = null) =>
        new() { Name = name, Path = "", Sub = L.T("Befehl"), Kind = StartItem.Kinds.Command, Glyph = glyph, Keywords = keywords, Run = run, Confirm = confirm };
}

/// <summary>
/// Ein einfacher Kurzzeitwecker aus der Suche („timer 10“). Meldet sich mit Ton und Karte über dem Dock.
/// Das Ende steht in den Einstellungen, damit er einen Neustart von GlassBar (Update, Sprache) übersteht.
/// </summary>
internal static class StartTimer
{
    private static DispatcherTimer? _timer;
    private static DateTime _end;
    private static TimeSpan _length;

    public static TimeSpan? Remaining => _timer == null ? null : TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((_end - DateTime.UtcNow).TotalSeconds)));

    public static void Start(TimeSpan length)
    {
        Run(length, DateTime.UtcNow + length);
        App.Config.TimerEnd = _end;
        App.Config.TimerLength = length;
        App.Config.Save();
    }

    private static void Run(TimeSpan length, DateTime end)
    {
        _timer?.Stop();
        _length = length;
        _end = end;
        _timer = new DispatcherTimer { Interval = end - DateTime.UtcNow is { Ticks: > 0 } left ? left : TimeSpan.Zero };
        _timer.Tick += (_, _) => { Cancel(); Ring(L.F("Timer abgelaufen: {0}", Format(_length))); };
        _timer.Start();
    }

    /// <summary>Nach dem Start von GlassBar: laufenden Timer fortsetzen bzw. einen verpassten nachmelden.</summary>
    public static void Restore()
    {
        if (_timer != null || App.Config.TimerEnd is not { } end) return;
        if (end > DateTime.UtcNow) { Run(App.Config.TimerLength, end); return; }
        Cancel();
        // Lange her (PC war aus): dann nützt die Meldung nichts mehr
        if (DateTime.UtcNow - end < TimeSpan.FromHours(1))
            Ring(L.F("Timer abgelaufen um {0}: {1}", end.ToLocalTime().ToString("t", L.Culture), Format(App.Config.TimerLength)));
    }

    private static void Ring(string text)
    {
        System.Media.SystemSounds.Exclamation.Play();
        App.Instance.Bar?.ShowNotice(text);
    }

    public static void Cancel()
    {
        _timer?.Stop();
        _timer = null;
        if (App.Config.TimerEnd == null) return;
        App.Config.TimerEnd = null;
        App.Config.Save();
    }

    internal static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}

/// <summary>Kurze Meldung über dem Dock; ein Klick schließt sie.</summary>
internal sealed class NoticeFlyout : FlyoutBase
{
    public NoticeFlyout(string text, double seconds)
    {
        Title = "GlassBar Meldung";
        SuppressClose = true;
        var t = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(24, 16, 24, 16) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        Content = new Border { Background = Brushes.Transparent, Child = t };
        MouseLeftButtonUp += (_, _) => SafeClose();
        var away = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        away.Tick += (_, _) => { away.Stop(); SafeClose(); };
        away.Start();
        Closed += (_, _) => away.Stop();
    }
}
