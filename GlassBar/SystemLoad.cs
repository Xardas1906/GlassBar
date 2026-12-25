using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using static GlassBar.StartFlyout;
using Path = System.IO.Path;

namespace GlassBar;

/// <summary>Ein Laufwerk: Platz in Byte, Durchsatz in Byte je Sekunde.</summary>
internal readonly record struct DriveLoad(string Name, long Free, long Total, double Read, double Write);
/// <summary>Ein Programm (alle seine Prozesse zusammen): Prozessor in Prozent des ganzen PCs, Speicher in Byte.</summary>
internal readonly record struct ProgramLoad(string Name, double Cpu, long Memory);
/// <summary>Eine Messung. Prozessor, Speicher und Laufwerk in Prozent, Netz in Byte je Sekunde.</summary>
internal sealed record LoadSample(double Cpu, double Memory, ulong MemoryUsed, ulong MemoryTotal, double Disk, double Down, double Up,
    IReadOnlyList<DriveLoad> Drives, IReadOnlyList<ProgramLoad> Programs);

/// <summary>Misst alle zwei Sekunden die Auslastung des PCs – nur, solange sie jemand anzeigt.</summary>
internal static class SystemLoad
{
    private const int Seconds = 2;
    /// <summary>So viele Messungen zeigt der Verlauf (eine Minute).</summary>
    public const int Kept = 60 / Seconds;

    private static readonly object Gate = new();
    private static readonly List<Action<LoadSample>> Listeners = new();
    private static readonly Queue<LoadSample> Past = new();
    private static System.Threading.Timer? _timer;
    private static int _details;

    public static LoadSample? Last { get; private set; }
    public static List<LoadSample> History() { lock (Gate) return Past.ToList(); }

    /// <param name="listener">Kommt aus einem Hintergrund-Thread.</param>
    /// <param name="details">Auch Laufwerke und Programme einzeln messen.</param>
    public static void Add(Action<LoadSample> listener, bool details = false)
    {
        lock (Gate)
        {
            Listeners.Add(listener);
            if (details) _details++;
            if (_timer == null) _timer = new(_ => Measure(), null, 0, Seconds * 1000);
            else if (details) _timer.Change(0, Seconds * 1000); // Details nicht erst in zwei Sekunden
        }
    }

    public static void Remove(Action<LoadSample> listener, bool details = false)
    {
        lock (Gate)
        {
            if (!Listeners.Remove(listener)) return;
            if (details) _details--;
            if (Listeners.Count > 0) return;
            _timer?.Dispose();
            _timer = null;
            Past.Clear(); // nach einer Pause wäre der Verlauf lückenhaft
            Last = null;
        }
    }

    private static readonly object Measuring = new();
    private static bool _failed;

    private static void Measure()
    {
        if (!Monitor.TryEnter(Measuring)) return; // die vorige Messung läuft noch
        try
        {
            bool details;
            lock (Gate) details = _details > 0;
            var sample = Read(details, out bool again);
            // Erste Messung: nur der Ausgangswert. Der erste echte Wert soll nicht zwei Sekunden auf sich warten lassen
            if (again) lock (Gate) _timer?.Change(500, Seconds * 1000);
            if (sample == null) return;
            Action<LoadSample>[] all;
            lock (Gate)
            {
                if (Listeners.Count == 0) return;
                Last = sample;
                Past.Enqueue(sample);
                while (Past.Count > Kept) Past.Dequeue();
                all = Listeners.ToArray();
            }
            foreach (var l in all) l(sample);
        }
        catch (Exception ex) { if (!_failed) Log.Error("Systemauslastung messen", ex); _failed = true; }
        finally { Monitor.Exit(Measuring); }
    }

    // ---------- Messen (immer nur ein Thread) ----------
    private static (long Idle, long Total, long At) _cpu;

    /// <param name="again">Es fehlte ein Ausgangswert: bald noch einmal messen.</param>
    private static LoadSample? Read(bool details, out bool again)
    {
        again = false;
        long now = Environment.TickCount64;
        double cpu = 0;
        long total = 0;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            total = kernel + user; // Kernelzeit enthält den Leerlauf
            cpu = Busy(idle - _cpu.Idle, total - _cpu.Total);
            // Nach einer Pause sagt der Durchschnitt seitdem nichts über jetzt
            again = _cpu.At == 0 || now - _cpu.At > 10_000;
            _cpu = (idle, total, now);
        }
        var m = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref m);
        ulong used = m.TotalPhys - m.AvailPhys;
        var (disk, drives) = ReadDrives(now, details);
        var (down, up) = ReadNetwork(now);
        var programs = details ? ReadPrograms(total) : [];
        if (again) return null;
        again = details && programs.Count == 0;
        return new(cpu, m.TotalPhys == 0 ? 0 : used * 100.0 / m.TotalPhys, used, m.TotalPhys, disk, down, up, drives, programs);
    }

    internal static double Busy(long idle, long total) => total <= 0 ? 0 : Math.Clamp(100.0 * (total - idle) / total, 0, 100);

    /// <summary>Zunahme je Sekunde; ein Zähler, der neu begonnen hat oder zum ersten Mal gelesen wird, zählt nicht.</summary>
    internal static double PerSecond(long before, long now, long milliseconds) =>
        before < 0 || now < before || milliseconds <= 0 || milliseconds > 10_000 ? 0 : (now - before) * 1000.0 / milliseconds;

    // --- Laufwerke ---
    private readonly record struct DiskCount(long Read, long Written, long Idle, long Query, long At);
    private static readonly Dictionary<string, DiskCount> Disks = new();
    private static string[] _fixed = [];
    private static long _fixedAt = long.MinValue / 2;

    private static (double Busy, List<DriveLoad> Drives) ReadDrives(long now, bool details)
    {
        if (now - _fixedAt > 30_000)
        {
            _fixedAt = now;
            _fixed = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name).ToArray();
        }
        double most = 0;
        var list = new List<DriveLoad>();
        foreach (string root in _fixed)
        {
            double read = 0, write = 0;
            if (DiskCounters(root[..2]) is { } p)
            {
                var c = new DiskCount(p.BytesRead, p.BytesWritten, p.IdleTime, p.QueryTime, now);
                if (Disks.TryGetValue(root, out var b) && now - b.At < 10_000)
                {
                    most = Math.Max(most, Busy(c.Idle - b.Idle, c.Query - b.Query));
                    read = PerSecond(b.Read, c.Read, now - b.At);
                    write = PerSecond(b.Written, c.Written, now - b.At);
                }
                Disks[root] = c;
            }
            if (!details) continue;
            try { var d = new DriveInfo(root); list.Add(new(root[..2], d.AvailableFreeSpace, d.TotalSize, read, write)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // gesperrt oder gerade entfernt
        }
        return (most, list);
    }

    private static DISK_PERFORMANCE? DiskCounters(string drive)
    {
        // Ohne Lese- oder Schreibrecht geöffnet: braucht keinen Administrator und weckt keine schlafende Festplatte
        using var h = CreateFile(@"\\.\" + drive, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        return DeviceIoControl(h, 0x70020 /* IOCTL_DISK_PERFORMANCE */, IntPtr.Zero, 0, out var p, Marshal.SizeOf<DISK_PERFORMANCE>(), out _, IntPtr.Zero) ? p : null;
    }

    // --- Netz: nur die Verbindung ins Internet, sonst zählten virtuelle Netzwerke (Hyper-V, VPN) doppelt ---
    private static NetworkInterface? _net;
    private static uint _netIndex;
    private static long _netAt, _netDown = -1, _netUp = -1;

    private static (double Down, double Up) ReadNetwork(long now)
    {
        try
        {
            if (GetBestInterface(0x08080808, out uint index) != 0) index = 0;
            if (index != _netIndex || _net == null)
            {
                _netIndex = index;
                _netDown = _netUp = -1;
                _net = Find(index);
            }
            if (_net == null) return (0, 0);
            var s = _net.GetIPStatistics(); // fragt jedes Mal neu ab
            var r = (PerSecond(_netDown, s.BytesReceived, now - _netAt), PerSecond(_netUp, s.BytesSent, now - _netAt));
            (_netDown, _netUp, _netAt) = (s.BytesReceived, s.BytesSent, now);
            return r;
        }
        catch (NetworkInformationException) { _net = null; return (0, 0); } // Verbindung gerade getrennt
    }

    private static NetworkInterface? Find(uint index)
    {
        var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToList();
        int Index(NetworkInterface n) { try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? 0; } catch (NetworkInformationException) { return 0; } }
        // Ohne IPv4 ins Internet: die Verbindung mit Router
        return index != 0 ? up.FirstOrDefault(n => Index(n) == index) : up.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Count > 0);
    }

    // --- Programme: eine Abfrage für alle Prozesse, ohne sie einzeln zu öffnen ---
    private static Dictionary<int, long> _times = new();
    private static long _timesTotal;
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Leer, solange der Ausgangswert fehlt.</summary>
    private static List<ProgramLoad> ReadPrograms(long total)
    {
        int size = 1 << 20;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            int status;
            while ((status = NtQuerySystemInformation(5 /* Prozesse */, buffer, size, out int need)) == unchecked((int)0xC0000004) && size < 1 << 26)
            {
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
                size = Math.Max(size * 2, need + (1 << 16));
                buffer = Marshal.AllocHGlobal(size);
            }
            if (status != 0) return [];

            var times = new Dictionary<int, long>();
            var sum = new Dictionary<string, (double Time, long Memory, int Pid)>(StringComparer.OrdinalIgnoreCase);
            for (IntPtr p = buffer; ;)
            {
                int pid = (int)Marshal.ReadIntPtr(p, 80);
                if (pid != 0) // 0 = Leerlauf
                {
                    long time = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                    times[pid] = time;
                    int length = (ushort)Marshal.ReadInt16(p, 56) / 2;
                    IntPtr text = Marshal.ReadIntPtr(p, 64);
                    string name = length > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, length) : "System";
                    double spent = _times.TryGetValue(pid, out long old) && time >= old ? time - old : 0;
                    var s = sum.GetValueOrDefault(name);
                    sum[name] = (s.Time + spent, s.Memory + Marshal.ReadInt64(p, 8), s.Pid == 0 ? pid : s.Pid);
                }
                int next = Marshal.ReadInt32(p);
                if (next == 0) break;
                p += next;
            }
            double span = total - _timesTotal;
            bool known = _times.Count > 0 && span > 0 && span < 10 * 10_000_000.0 * Environment.ProcessorCount;
            (_times, _timesTotal) = (times, total);
            if (!known) return [];
            return sum.Select(s => (s.Key, s.Value.Pid, Cpu: Math.Min(100, s.Value.Time * 100 / span), s.Value.Memory))
                .OrderByDescending(s => Math.Round(s.Cpu)).ThenByDescending(s => s.Memory).Take(5)
                .Select(s => new ProgramLoad(Title(s.Key, s.Pid), s.Cpu, s.Memory)).ToList();
        }
        finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Lesbarer Programmname statt „chrome.exe“.</summary>
    private static string Title(string exe, int pid)
    {
        if (Names.TryGetValue(exe, out var known)) return known;
        string title = Path.GetFileNameWithoutExtension(exe);
        using var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (!h.IsInvalid)
        {
            var sb = new StringBuilder(1024);
            int n = sb.Capacity;
            if (QueryFullProcessImageName(h, 0, sb, ref n) && AppButton.ExeTitle(sb.ToString()) is { Length: > 0 } t) title = t;
        }
        return Names[exe] = title;
    }

    // ---------- Text ----------
    internal static string Percent(double v) => $"{Math.Round(v):0} %";

    internal static string Size(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (bytes >= 999.5 && i < units.Length - 1) { bytes /= 1024; i++; }
        return bytes.ToString(i >= 2 && bytes < 9.95 ? "0.0" : "0", L.Culture) + " " + units[i];
    }

    /// <summary>Durchsatz; unter einem Kilobyte ist es Grundrauschen.</summary>
    internal static string Speed(double bytes) => bytes < 1024 ? "0 KB/s" : Size(bytes) + "/s";

    // ---------- Windows ----------
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISK_PERFORMANCE
    {
        public long BytesRead, BytesWritten, ReadTime, WriteTime, IdleTime;
        public uint ReadCount, WriteCount, QueueDepth, SplitCount;
        public long QueryTime;
        public uint DeviceNumber;
        public ulong Name1, Name2; // WCHAR[8]
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr input, int inputSize, out DISK_PERFORMANCE output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("iphlpapi.dll")] private static extern int GetBestInterface(uint address, out uint index);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int need);
    [DllImport("kernel32.dll")] private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(Microsoft.Win32.SafeHandles.SafeProcessHandle process, int flags, StringBuilder name, ref int size);
}

/// <summary>Anzeige im Dock: je Wert eine schmale Spalte fester Breite, damit das Dock nicht ständig seine Größe ändert.</summary>
internal sealed class LoadPanel : StackPanel
{
    private readonly TextBlock _cpu, _memory, _disk, _down, _up;
    private readonly StackPanel _cpuBox, _memoryBox, _diskBox, _netBox;

    public LoadPanel()
    {
        Orientation = Orientation.Horizontal;
        _cpuBox = Column("CPU", 40, out _cpu);
        _memoryBox = Column("RAM", 40, out _memory);
        _diskBox = Column("Disk", 40, out _disk);
        _down = Small("FgSub"); _up = Small("FgSub");
        _netBox = new StackPanel { Width = 68, VerticalAlignment = VerticalAlignment.Center, Children = { _down, _up } };
        foreach (var b in new[] { _cpuBox, _memoryBox, _diskBox, _netBox }) Children.Add(b);
    }

    private static TextBlock Small(string brush) { var t = Label("", 11, brush); t.TextAlignment = TextAlignment.Right; return t; }

    private static StackPanel Column(string name, double width, out TextBlock value)
    {
        var head = Label(name, 10, "FgSub"); head.HorizontalAlignment = HorizontalAlignment.Center;
        value = Label("–", 12, "Fg"); value.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel { Width = width, VerticalAlignment = VerticalAlignment.Center, Children = { head, value } };
    }

    public void Choose(Config c)
    {
        static Visibility Vis(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        _cpuBox.Visibility = Vis(c.LoadCpu);
        _memoryBox.Visibility = Vis(c.LoadMemory);
        _diskBox.Visibility = Vis(c.LoadDisk);
        _netBox.Visibility = Vis(c.LoadNetwork);
    }

    public void Show(LoadSample s)
    {
        _cpu.Text = SystemLoad.Percent(s.Cpu);
        _memory.Text = SystemLoad.Percent(s.Memory);
        _disk.Text = SystemLoad.Percent(s.Disk);
        _down.Text = "↓ " + SystemLoad.Speed(s.Down);
        _up.Text = "↑ " + SystemLoad.Speed(s.Up);
    }
}

/// <summary>Klick auf die Auslastung: Verlauf der letzten Minute, Laufwerke und die Programme mit der meisten Last.</summary>
internal sealed class LoadFlyout : FlyoutBase
{
    private const double Inner = 320;
    private readonly TextBlock _cpu = Value(), _memory = Value(), _net = Value();
    private readonly Polyline _cpuLine = Line(), _memoryLine = Line(), _netLine = Line();
    private readonly StackPanel _drives = new(), _programs = new();

    public LoadFlyout()
    {
        Title = "GlassBar Auslastung";
        var root = new StackPanel { Width = Inner, Margin = new Thickness(18, 14, 18, 12) };
        root.Children.Add(Head(L.T("Prozessor"), _cpu)); root.Children.Add(Chart(_cpuLine));
        root.Children.Add(Head(L.T("Arbeitsspeicher"), _memory)); root.Children.Add(Chart(_memoryLine));
        root.Children.Add(Head(L.T("Netzwerk"), _net)); root.Children.Add(Chart(_netLine));
        root.Children.Add(_drives);
        var most = Label(L.T("Größte Last"), 13, "Fg"); most.FontWeight = FontWeights.SemiBold; most.Margin = new Thickness(0, 10, 0, 4);
        root.Children.Add(most);
        root.Children.Add(_programs);

        var open = new Border { Height = 32, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 10, 0, 0), Child = Center(Label(L.T("Task-Manager"), 13, "Fg")) };
        open.SetResourceReference(Border.BackgroundProperty, "Field");
        open.MouseEnter += (_, _) => open.SetResourceReference(Border.BackgroundProperty, "Hover");
        open.MouseLeave += (_, _) => open.SetResourceReference(Border.BackgroundProperty, "Field");
        open.MouseLeftButtonUp += (_, _) => { SafeClose(); Native.Launch("taskmgr.exe"); };
        System.Windows.Automation.AutomationProperties.SetName(open, L.T("Task-Manager"));
        root.Children.Add(open);
        Content = root;

        Action<LoadSample> show = s => Dispatcher.BeginInvoke(() => Show(s));
        if (SystemLoad.Last is { } last) Show(last);
        Loaded += (_, _) => SystemLoad.Add(show, details: true);
        Closed += (_, _) => SystemLoad.Remove(show, details: true);
    }

    private static TextBlock Value() { var t = Label("", 13, "FgSub"); t.HorizontalAlignment = HorizontalAlignment.Right; return t; }
    private static TextBlock Center(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; return t; }

    private static Polyline Line()
    {
        var l = new Polyline { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
        l.SetResourceReference(Shape.StrokeProperty, "Accent");
        return l;
    }

    private static DockPanel Head(string name, TextBlock value)
    {
        var t = Label(name, 13, "Fg"); t.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(value, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 4, 0, 4), Children = { value, t } };
    }

    private static Border Chart(Polyline line)
    {
        var b = new Border { Height = 38, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(0, 4, 0, 4), Child = new Canvas { ClipToBounds = true, Children = { line } } };
        b.SetResourceReference(Border.BackgroundProperty, "Field");
        return b;
    }

    /// <summary>Verlauf von links nach rechts, das Neueste ganz rechts.</summary>
    internal static PointCollection Points(IReadOnlyList<double> values, double max, double width, double height)
    {
        var p = new PointCollection(values.Count);
        double step = width / (SystemLoad.Kept - 1);
        for (int i = 0; i < values.Count; i++)
            p.Add(new Point(width - (values.Count - 1 - i) * step, height - Math.Clamp(values[i] / max, 0, 1) * height));
        return p;
    }

    private void Show(LoadSample s)
    {
        _cpu.Text = SystemLoad.Percent(s.Cpu);
        _memory.Text = L.F("{0} von {1} · {2}", SystemLoad.Size(s.MemoryUsed), SystemLoad.Size(s.MemoryTotal), SystemLoad.Percent(s.Memory));
        _net.Text = $"↓ {SystemLoad.Speed(s.Down)}   ↑ {SystemLoad.Speed(s.Up)}";
        var past = SystemLoad.History();
        const double height = 30;
        _cpuLine.Points = Points(past.Select(x => x.Cpu).ToList(), 100, Inner, height);
        _memoryLine.Points = Points(past.Select(x => x.Memory).ToList(), 100, Inner, height);
        var net = past.Select(x => x.Down + x.Up).ToList();
        _netLine.Points = Points(net, Math.Max(100 * 1024, net.DefaultIfEmpty().Max()), Inner, height); // Grundrauschen bleibt flach

        if (s.Drives.Count > 0)
        {
            _drives.Children.Clear();
            foreach (var d in s.Drives) _drives.Children.Add(Drive(d));
        }
        if (s.Programs.Count > 0)
        {
            _programs.Children.Clear();
            foreach (var p in s.Programs)
            {
                var cpu = Label(SystemLoad.Percent(p.Cpu), 12, "Fg"); cpu.Width = 44; cpu.TextAlignment = TextAlignment.Right;
                var memory = Label(p.Memory > 0 ? SystemLoad.Size(p.Memory) : "–", 12, "FgSub"); memory.Width = 64; memory.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(memory, Dock.Right); DockPanel.SetDock(cpu, Dock.Right);
                _programs.Children.Add(new DockPanel { Height = 22, Children = { memory, cpu, Label(p.Name, 12, "Fg") } });
            }
        }
    }

    private static StackPanel Drive(DriveLoad d)
    {
        double full = d.Total <= 0 ? 0 : 1 - (double)d.Free / d.Total;
        var free = Label(L.F("{0} von {1} frei", SystemLoad.Size(d.Free), SystemLoad.Size(d.Total)), 12, "FgSub");
        DockPanel.SetDock(free, Dock.Right);
        double moved = d.Read + d.Write;
        var name = Label(moved < 1024 ? d.Name : $"{d.Name}  {SystemLoad.Speed(moved)}", 13, "Fg");
        var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(4, full * Inner) };
        // Fast voll: warnen
        if (full > 0.9) fill.Background = new SolidColorBrush(Color.FromRgb(0xE0, 0x7A, 0x1F)); else fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 5, 0, 0), Child = fill };
        track.SetResourceReference(Border.BackgroundProperty, "Track");
        return new StackPanel { Margin = new Thickness(0, 4, 0, 6), Children = { new DockPanel { Children = { free, name } }, track } };
    }
}
