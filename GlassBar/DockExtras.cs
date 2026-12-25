using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlassBar;

// Ergänzungen des Docks: „Mehr“-Knopf bei zu vielen Programmen, Federn beim Drücken, Musik-Fortschritt und Klangwelle
public partial class TaskbarWindow
{
    // ---------- Volles Dock: „Mehr“-Knopf ----------
    private readonly ObservableCollection<AppButton> _fitting = new(), _more = new();
    private bool _fitPending;

    private void StartFitting()
    {
        AppList.ItemsSource = _fitting;
        Model.Buttons.CollectionChanged += OnButtonsChanged;
        Closed += (_, _) =>
        {
            Model.Buttons.CollectionChanged -= OnButtonsChanged;
            foreach (var b in _more) b.PropertyChanged -= OnMoreChanged;
        };
        FitApps();
    }

    private void OnButtonsChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (_fitPending) return;
        _fitPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, FitApps); // mehrere Änderungen auf einmal
    }

    /// <summary>Wie viele Programme ins Dock passen; der Rest kommt hinter den „Mehr“-Knopf, der selbst einen Platz braucht.</summary>
    internal static int Fit(int count, double slot, double room) =>
        count * slot <= room ? count : Math.Clamp((int)((room - slot) / slot), 1, Math.Max(1, count - 1));

    private void FitApps()
    {
        _fitPending = false;
        if (AppList.ItemsSource != _fitting) return; // das Fenster entsteht noch
        double slot = App.Config.IconSize + 14, others = 12;
        if (Root.Child is Panel row)
            foreach (UIElement c in row.Children)
                if (c != AppList && c != MoreButton && c.Visibility == Visibility.Visible) others += c.DesiredSize.Width;
        int fit = Fit(Model.Buttons.Count, slot, ScreenDip.Width - 24 - others);
        Sync(_fitting, Model.Buttons.Take(fit).ToList());
        var rest = Model.Buttons.Skip(fit).ToList();
        if (!rest.SequenceEqual(_more))
        {
            foreach (var b in _more) b.PropertyChanged -= OnMoreChanged;
            Sync(_more, rest);
            foreach (var b in _more) b.PropertyChanged += OnMoreChanged;
        }
        MoreButton.Visibility = _more.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_more.Count == 0 && _flyoutKey == "more" && _flyout is MoreFlyout) CloseFlyout();
        UpdateMoreDot();
    }

    /// <summary>Nur ändern, was anders ist: vorhandene Symbole werden nicht neu aufgebaut.</summary>
    private static void Sync(ObservableCollection<AppButton> list, List<AppButton> want)
    {
        for (int i = list.Count - 1; i >= 0; i--) if (!want.Contains(list[i])) list.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
        {
            if (i < list.Count && list[i] == want[i]) continue;
            int at = list.IndexOf(want[i]);
            if (at >= 0) list.Move(at, i); else list.Insert(i, want[i]);
        }
    }

    // Kommt auch aus dem Thread, der ein Symbol geladen hat
    private void OnMoreChanged(object? s, PropertyChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess()) UpdateMoreDot(); else Dispatcher.BeginInvoke(UpdateMoreDot);
    }

    private void UpdateMoreDot()
    {
        MoreDot.Visibility = _more.Any(b => b.IsRunning) ? Visibility.Visible : Visibility.Hidden;
        if (_more.Any(b => b.IsFlashing)) MoreDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xA9, 0x4D));
        else MoreDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, _more.Any(b => b.IsActive) ? "Accent" : "Dot");
    }

    private void More_Click(object s, MouseButtonEventArgs e) => ToggleFlyout("more", MoreButton, () =>
    {
        var f = new MoreFlyout(_more, (DataTemplate)FindResource("AppTemplate"), App.Config.IconSize + 14);
        foreach (var key in new[] { "IconSize", "SlotSize", "DotOpacity" }) f.Resources[key] = Resources[key];
        return f;
    });

    /// <summary>Knopf im Dock, über dem etwas aufgehen soll: Bei Symbolen im „Mehr“-Fenster ist das dessen Knopf.</summary>
    private FrameworkElement InDock(FrameworkElement el) => GetWindow(el) == this ? el : MoreButton;

    // ---------- Federn beim Drücken ----------
    private Border? _pressedSlot;

    private static bool Animate => App.Config.IconAnimations && SystemParameters.ClientAreaAnimation;

    private void Root_PreviewDown(object s, MouseButtonEventArgs e)
    {
        if (!Animate || e.ChangedButton != MouseButton.Left) return;
        var style = FindResource("DockSlot");
        for (var d = e.OriginalSource as DependencyObject; d != null && d != Root; d = d is Visual ? VisualTreeHelper.GetParent(d) : null)
        {
            if (d is not Border { Child: FrameworkElement child } slot || slot.Style != style) continue;
            ReleaseSlot();
            _pressedSlot = slot;
            slot.MouseLeave += Slot_MouseLeave;
            if (child.RenderTransform is not ScaleTransform { IsFrozen: false }) child.RenderTransform = new ScaleTransform(1, 1);
            child.RenderTransformOrigin = new Point(0.5, 0.5);
            ScaleTo((ScaleTransform)child.RenderTransform, 0.84, 90, new QuadraticEase());
            return;
        }
    }

    private void Root_PreviewUp(object s, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left) ReleaseSlot(); }
    private void Slot_MouseLeave(object s, MouseEventArgs e) => ReleaseSlot();

    private void ReleaseSlot()
    {
        if (_pressedSlot is not { } slot) return;
        _pressedSlot = null;
        slot.MouseLeave -= Slot_MouseLeave;
        if (slot.Child is { RenderTransform: ScaleTransform { IsFrozen: false } t }) ScaleTo(t, 1, 420, new ElasticEase { Oscillations = 1, Springiness = 4 });
    }

    private static void ScaleTo(ScaleTransform t, double to, int ms, IEasingFunction ease)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        t.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        t.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    // ---------- Hüpfen beim Start ----------
    /// <summary>Fenster dieses Programms auf allen Docks: Es kann auf einem anderen Bildschirm aufgehen.</summary>
    private static int WindowsOf(AppButton b) =>
        App.Instance.Docks.SelectMany(d => d.Model.Buttons).Where(x => x.Key == b.Key).Sum(x => x.Windows.Count);

    private static void Bounce(AppButton b, int before)
    {
        // Ordner und Dokumente: ihr Fenster gehört zum Explorer oder einem anderen Programm
        if (!Animate || b.IsLaunching || b.IsFolder || b.Key.StartsWith("pin:", StringComparison.Ordinal)) return;
        b.IsLaunching = true;
        long until = Environment.TickCount64 + 10_000; // manche Programme zeigen nie ein eigenes Fenster
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        t.Tick += (_, _) =>
        {
            if (WindowsOf(b) <= before && Environment.TickCount64 < until) return;
            t.Stop();
            b.IsLaunching = false;
        };
        t.Start();
    }

    // ---------- Musik: Fortschritt und Springen ----------
    private double? _seekTo; // beim Ziehen: Anteil 0–1
    private string _seekOf = "";
    private string SeekKey => _media is { } m ? $"{m.App}|{m.Title}|{m.Artist}" : "";

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Balken unter der Musik nachführen (jede Sekunde mit der Uhr und bei jeder Meldung des Players).</summary>
    private void UpdateMusicProgress()
    {
        bool show = App.Config.MusicProgress && MusicPill.Visibility == Visibility.Visible && _media is { Duration: > 1 };
        MusicProgress.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _media is not { } m) { _seekTo = null; ShowArtist(); return; }
        if (_seekTo != null && _seekOf != SeekKey) { _seekTo = null; MusicProgress.ReleaseMouseCapture(); } // inzwischen ein anderes Lied
        MusicProgress.Cursor = m.CanSeek ? Cursors.Hand : null;
        double at = _seekTo is { } f ? f * m.Duration : MediaTimeline.Advance(m.Position, m.PositionAt, DateTime.Now, m.IsPlaying, m.Duration);
        MusicProgressScale.ScaleX = Math.Clamp(at / m.Duration, 0, 1);
        // Maus auf dem Balken: Zeit statt Interpret
        if (_seekTo == null && !MusicProgress.IsMouseOver) { ShowArtist(); return; }
        double shown = _seekTo != null ? at : Math.Clamp(Mouse.GetPosition(MusicProgress).X / Math.Max(1, MusicProgress.ActualWidth), 0, 1) * m.Duration;
        MusicArtist.Text = $"{Clock(m.CanSeek ? shown : at)} / {Clock(m.Duration)}";
    }

    private void ShowArtist() { if (_media is { } m && MusicArtist.Text != m.Artist) MusicArtist.Text = m.Artist; }

    private void MusicProgress_Down(object s, MouseButtonEventArgs e)
    {
        if (_media is not { CanSeek: true, Duration: > 1 } || !MusicProgress.CaptureMouse()) return;
        e.Handled = true;
        _seekOf = SeekKey;
        MusicProgress_Set(e);
    }

    private void MusicProgress_Move(object s, MouseEventArgs e)
    {
        if (MusicProgress.IsMouseCaptured) MusicProgress_Set(e); else UpdateMusicProgress();
    }

    private void MusicProgress_Set(MouseEventArgs e)
    {
        _seekTo = Math.Clamp(e.GetPosition(MusicProgress).X / Math.Max(1, MusicProgress.ActualWidth), 0, 1);
        UpdateMusicProgress();
    }

    private void MusicProgress_Up(object s, MouseButtonEventArgs e)
    {
        if (_seekTo is not { } f) return; // Player kann nicht springen: der Klick gilt der Pille
        e.Handled = true;
        _seekTo = null;
        MusicProgress.ReleaseMouseCapture();
        if (_media is { } m && _seekOf == SeekKey) m.Seek(MediaTimeline.SeekTarget(f, m.Duration));
        UpdateMusicProgress();
    }

    private void MusicProgress_Lost(object s, MouseEventArgs e) { _seekTo = null; UpdateMusicProgress(); }
    private void MusicProgress_Leave(object s, MouseEventArgs e) => UpdateMusicProgress();

    // ---------- Musik: Klangwelle ----------
    private DispatcherTimer? _wave;

    /// <summary>Läuft nur, solange sie zu sehen ist und Musik spielt; sonst kostet sie nichts.</summary>
    private void UpdateWave()
    {
        bool show = App.Config.MusicWave && MusicPill.Visibility == Visibility.Visible;
        MusicWave.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        bool run = show && _shown && SystemParameters.ClientAreaAnimation && _media is { IsPlaying: true };
        if (run == (_wave != null)) return;
        if (run)
        {
            DockAudio.Join(this);
            _wave = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => MusicWave.Show(DockAudio.Levels(WaveBars.Count)), Dispatcher);
        }
        else StopWave();
    }

    private void StopWave()
    {
        if (_wave == null) return;
        _wave.Stop();
        _wave = null;
        DockAudio.Leave(this);
        MusicWave.Show(null);
    }

    /// <summary>Mitschnitt des laufenden Hintergrunds; null, wenn er aus ist.</summary>
    internal AudioSpectrum? WallpaperAudio => _nativeAudio;
}

/// <summary>Programme, die nicht mehr ins Dock passen.</summary>
internal sealed class MoreFlyout : FlyoutBase
{
    public MoreFlyout(ObservableCollection<AppButton> apps, DataTemplate template, double slot)
    {
        Title = "GlassBar Mehr";
        var panel = new FrameworkElementFactory(typeof(WrapPanel));
        panel.SetValue(FrameworkElement.MaxWidthProperty, 6 * slot);
        // Laufende Programme zeigen im Dock keinen Tooltip (dort gibt es die Vorschau), hier schon
        var item = new Style(typeof(ContentPresenter));
        item.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(nameof(AppButton.Title))));
        Content = new ItemsControl { ItemsSource = apps, ItemTemplate = template, ItemsPanel = new ItemsPanelTemplate(panel), ItemContainerStyle = item, Margin = new Thickness(8) };
    }
}

/// <summary>Kleine Klangwelle neben dem Titel.</summary>
public sealed class WaveBars : FrameworkElement
{
    public const int Count = 5;
    private const double Bar = 3, Gap = 2;
    private readonly float[] _level = new float[Count];

    private static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(WaveBars),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public WaveBars()
    {
        Width = Count * Bar + (Count - 1) * Gap; Height = 18; IsHitTestVisible = false;
        SetResourceReference(FillProperty, "Accent");
    }

    /// <summary>Neue Werte 0–1; null = Ruhe.</summary>
    public void Show(float[]? levels)
    {
        bool changed = false;
        for (int i = 0; i < Count; i++)
        {
            float v = levels == null ? 0 : levels[i], old = _level[i];
            _level[i] = levels == null || v > old ? v : old * 0.75f + v * 0.25f; // schnell hoch, langsam runter
            changed |= Math.Abs(_level[i] - old) > 0.01f;
        }
        if (changed) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = (Brush)GetValue(FillProperty);
        for (int i = 0; i < Count; i++)
        {
            double h = Bar + (Height - Bar) * Math.Clamp(_level[i], 0, 1);
            dc.DrawRoundedRectangle(brush, null, new Rect(i * (Bar + Gap), (Height - h) / 2, Bar, h), Bar / 2, Bar / 2);
        }
    }
}

/// <summary>Ein Mitschnitt für alle Docks: der des Hintergrunds, sonst ein eigener, solange ein Dock ihn braucht.</summary>
internal static class DockAudio
{
    private static readonly HashSet<TaskbarWindow> Users = new();
    private static AudioSpectrum? _own;
    private static float[] _last = new float[WaveBars.Count];
    private static long _lastAt, _soundAt;
    private static float _peak = 1;

    public static void Join(TaskbarWindow w) { Users.Add(w); _soundAt = Environment.TickCount64; }

    public static void Leave(TaskbarWindow w)
    {
        Users.Remove(w);
        if (Users.Count == 0) Close();
    }

    private static void Close()
    {
        if (_own is not { } a) return;
        _own = null;
        Task.Run(a.Dispose); // wartet auf den Aufnahme-Thread
    }

    public static float[] Levels(int count)
    {
        long now = Environment.TickCount64;
        if (now - _lastAt < 40) return _last; // mehrere Docks: nur einmal rechnen
        _lastAt = now;
        var source = App.Instance.Bar?.WallpaperAudio;
        if (source != null) Close();
        else
        {
            if (_own == null) { var a = _own = new AudioSpectrum(); Task.Run(a.Start); }
            source = _own;
        }
        _last = source.Levels(count);
        float top = _last.Max();
        // Leise Musik schlägt genauso aus wie laute: am lautesten Ton der letzten Sekunden messen
        _peak = Math.Max(top, Math.Max(0.25f, _peak * 0.99f));
        for (int i = 0; i < _last.Length; i++) _last[i] = MathF.Pow(_last[i] / _peak, 1.3f);
        if (top > 0.02f) _soundAt = now;
        else if (now - _soundAt > 4000) { _soundAt = now + 26000; source.Restart(); } // Ausgabegerät gewechselt?
        return _last;
    }
}
