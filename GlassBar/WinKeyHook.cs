using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlassBar;

/// <summary>
/// Beobachtet die Windows-Taste systemweit.
///
/// Ist das Dock ausgeblendet, wird ein einzelner Druck auf die Windows-Taste abgefangen und zeigt nur das Dock
/// (kein Startmenü). Der nächste Druck – jetzt ist das Dock sichtbar – öffnet ganz normal das Startmenü.
/// Tastenkürzel wie Win+E, Win+D, Win+Tab funktionieren immer: dafür wird die Windows-Taste nachgereicht.
/// </summary>
internal static class WinKeyHook
{
    /// <summary>Windows-Taste wurde gedrückt (true = abgefangen, nur Dock zeigen).</summary>
    public static event Action<bool>? Pressed;

    /// <summary>Soll ein einzelner Druck gerade abgefangen werden? (= Dock ist ausgeblendet)</summary>
    public static Func<bool>? ShouldIntercept;

    /// <summary>Statt des Windows-Startmenüs das von GlassBar öffnen? (Einstellung)</summary>
    public static Func<bool>? OwnStart;

    /// <summary>Windows-Taste allein gedrückt, das Startfenster soll auf oder zu. Kommt aus dem Hook-Thread.</summary>
    public static event Action? StartPressed;

    /// <summary>Win+Buchstabe selbst übernehmen? (A = Schnelleinstellungen, N = Kalender, P = Projizieren, S und Q = Suche)</summary>
    public static Func<uint, bool>? HandleLetter;
    public static event Action<uint>? LetterPressed;

    /// <summary>Lautstärketasten selbst übernehmen? Gemeldet wird -1 leiser, 1 lauter, 0 stumm.</summary>
    public static Func<bool>? HandleVolume;
    public static event Action<int>? VolumePressed;

    /// <summary>Alt+Tab selbst übernehmen? Gemeldet wird je Schritt die Richtung, am Ende „wechseln“ oder „abbrechen“.</summary>
    public static Func<bool>? HandleSwitch;
    public static event Action<int>? SwitchStep;
    public static event Action<bool>? SwitchEnd;
    /// <summary>Taste während Alt+Tab: Pfeile, Entf, Eingabe, 1–9 (virtueller Tastencode).</summary>
    public static event Action<uint>? SwitchKey;
    private static bool _switching;

    /// <summary>Win+1…9 selbst übernehmen? (Einstellung; läuft im Thread des Hooks, nur einfache Felder lesen)</summary>
    public static Func<bool>? HandleNumbers;

    /// <summary>Win+V selbst übernehmen? (Einstellung)</summary>
    public static Func<bool>? HandleClipboard;

    /// <summary>Win+V wurde gedrückt. Kommt aus dem Hook-Thread.</summary>
    public static event Action? ClipboardPressed;

    /// <summary>Win+1…9 wurde gedrückt: Index 0–8, true = mit Umschalt (neue Instanz). Kommt aus dem Hook-Thread.</summary>
    public static event Action<int, bool>? NumberPressed;

    /// <summary>Markierung für Tastendrücke, die GlassBar selbst sendet.</summary>
    public static readonly UIntPtr Marker = new(0x47425221);

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public UIntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, KEYUP = 0x2, EXTENDED = 0x1;

    private static IntPtr _hook;
    private static readonly LowLevelKeyboardProc Proc = Callback; // Referenz halten, sonst räumt der GC sie weg

    /// <summary>Ein Vollbild-Programm ist vorn: Alle Tasten gehen an Windows und das Programm, nur das eigene Startfenster bleibt.</summary>
    public static volatile bool PassThrough;
    private static bool _passedWin;

    private static bool _winDown;        // Windows-Taste ist gerade gedrückt
    private static bool _held;           // ... und wurde von uns zurückgehalten
    private static uint _heldVk;
    private static bool _swallowWinUp;   // Windows hat die Windows-Taste nie gesehen -> auch das Loslassen verschlucken
    private static bool _ownStart;       // allein losgelassen -> Startfenster von GlassBar
    private static bool _combo;          // seit dem Drücken kam eine weitere Taste (Win+E …)

    // Abgefangene, noch gehaltene Tasten mit der Zeit des letzten Drucks. Nur deren Loslassen wird auch verschluckt:
    // Kam das Drücken bei Windows an, muss auch das Loslassen ankommen, sonst gilt die Taste als dauerhaft gedrückt.
    private static readonly Dictionary<uint, uint> Swallowed = new();
    private static volatile bool _reset; // Sitzung gewechselt (gesperrt, entsperrt): alles vergessen

    /// <summary>Gehört dieser Druck noch zur Tastenwiederholung des vorigen? (Die längste Verzögerung in Windows ist 1 s.)</summary>
    internal static bool IsRepeat(uint last, uint now) => unchecked(now - last) < 1300;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    private static uint _threadId;

    /// <summary>
    /// Hook in einem eigenen Thread: Die Tastatur muss so nie warten, falls GlassBar gerade beschäftigt ist.
    /// </summary>
    public static void Install()
    {
        if (_threadId != 0) return;
        var ready = new System.Threading.ManualResetEventSlim();
        var t = new System.Threading.Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            using (var module = Process.GetCurrentProcess().MainModule)
                _hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(module?.ModuleName), 0);
            ready.Set();
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "GlassBar Tastatur", Priority = System.Threading.ThreadPriority.AboveNormal };
        t.Start();
        ready.Wait(2000);
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSession;
    }

    private static void OnSession(object s, Microsoft.Win32.SessionSwitchEventArgs e) => _reset = true;

    public static void Uninstall()
    {
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
        if (_threadId != 0) PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        _threadId = 0;
    }

    /// <summary>Taste senden, mit GlassBar-Markierung (wird vom Hook durchgelassen).</summary>
    public static void Send(byte vk, bool up) =>
        keybd_event(vk, 0, (up ? KEYUP : 0) | (vk is 0x5B or 0x5C ? EXTENDED : 0), Marker);

    private static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return CallNextHookEx(_hook, nCode, wParam, lParam);

        var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        if (k.dwExtraInfo == Marker) return CallNextHookEx(_hook, nCode, wParam, lParam); // eigene Eingabe

        int msg = (int)wParam;
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool up = msg is WM_KEYUP or WM_SYSKEYUP;
        bool isWin = k.vkCode is VK_LWIN or VK_RWIN;

        // Lautstärketasten: nur so erscheint die Windows-Anzeige gar nicht erst
        if (k.vkCode is >= 0xAD and <= 0xAF && !PassThrough && HandleVolume?.Invoke() == true)
        {
            if (down) VolumePressed?.Invoke(k.vkCode switch { 0xAE => -1, 0xAF => 1, _ => 0 });
            return (IntPtr)1;
        }

        if (_reset)
        {
            _reset = false;
            _winDown = _held = _swallowWinUp = _ownStart = _combo = _switching = _passedWin = false;
            Swallowed.Clear();
        }

        // Windows-Taste in einem Vollbild-Programm gedrückt: auch danach bis zum Loslassen durchlassen
        if (isWin && _passedWin)
        {
            _passedWin = down;
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
        // Strg+Esc öffnet in Windows ebenfalls das Startmenü (Strg+Umschalt+Esc ist der Task-Manager)
        if (k.vkCode == 0x1B && down && !_winDown && !_switching && IsDown(0x11) && !IsDown(0x10) && !IsDown(0x12) && OwnStart?.Invoke() == true)
        {
            bool again = Swallowed.TryGetValue(k.vkCode, out uint esc) && IsRepeat(esc, k.time);
            Swallowed[k.vkCode] = k.time;
            if (!again) StartPressed?.Invoke();
            return (IntPtr)1;
        }
        // Vollbild-Programm vorn: nichts mehr übernehmen. Was vorher begonnen wurde, läuft unten noch zu Ende.
        // Ausnahme ist das eigene Startfenster: Sonst käme bei der Windows-Taste das von Windows.
        if (PassThrough && !_winDown && !_switching && !(isWin && down && OwnStart?.Invoke() == true))
        {
            if (Swallowed.TryGetValue(k.vkCode, out uint before))
            {
                // Vorher abgefangen und noch gehalten: Wiederholungen und Loslassen weiter schlucken, sonst klemmt die Taste im Spiel
                if (up) { Swallowed.Remove(k.vkCode); return (IntPtr)1; }
                if (IsRepeat(before, k.time)) { Swallowed[k.vkCode] = k.time; return (IntPtr)1; }
                Swallowed.Remove(k.vkCode);
            }
            if (isWin && down)
            {
                _passedWin = true;
                Pressed?.Invoke(false); // das Dock kommt trotzdem, wie die Windows-Taskleiste
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
        if (up && Swallowed.Remove(k.vkCode)) return (IntPtr)1;
        if (down && Swallowed.TryGetValue(k.vkCode, out uint last))
        {
            bool steps = _switching && k.vkCode is 0x09 or >= 0x25 and <= 0x28; // Tab und Pfeile laufen gehalten weiter
            if (!IsRepeat(last, k.time)) Swallowed.Remove(k.vkCode); // das Loslassen kam nie an (z. B. Administrator-Fenster vorn)
            else if (!steps || !_switching) { Swallowed[k.vkCode] = k.time; return (IntPtr)1; }
        }

        // Windows-Taste längst losgelassen, ohne dass es hier ankam (Win+L: das sieht nur der Sperrbildschirm)
        if (down && !isWin && _winDown && !_held && !_swallowWinUp && !IsDown(0x5B) && !IsDown(0x5C))
            _winDown = _ownStart = _combo = false;

        // Alt ebenso (z. B. während eines UAC-Dialogs)
        bool isAlt = k.vkCode is 0x12 or 0xA4 or 0xA5;
        if (_switching && !IsDown(0x12) && (!isAlt || down))
        {
            _switching = false;
            SwitchEnd?.Invoke(false);
        }

        // Alt+Tab (Strg+Alt+Tab und Win+Tab bleiben bei Windows)
        bool alt = (k.flags & 0x20) != 0;
        if (k.vkCode == 0x09 && down && alt && !_winDown && !IsDown(0x11) && (_switching || HandleSwitch?.Invoke() == true))
        {
            _switching = true;
            Swallowed[k.vkCode] = k.time;
            SwitchStep?.Invoke(IsDown(0x10) ? -1 : 1);
            return (IntPtr)1;
        }
        if (_switching)
        {
            if (isAlt && up)
            {
                _switching = false;
                // Das vordere Programm sah nur Alt drücken und loslassen und ginge damit in seine Menüleiste
                Send(0xE8, up: false);
                Send(0xE8, up: true);
                SwitchEnd?.Invoke(true);
            }
            else if (down && !isAlt && !isWin && k.vkCode is not (0x10 or 0x11 or >= 0xA0 and <= 0xB7)) // außer Umschalt, Strg, Medientasten
            {
                // Alles andere ginge an das Fenster dahinter: Alt+F4 schlösse dort das falsche
                Swallowed[k.vkCode] = k.time;
                if (k.vkCode == 0x1B)
                {
                    _switching = false;
                    Send(0xE8, up: false);
                    Send(0xE8, up: true);
                    SwitchEnd?.Invoke(false);
                }
                else if (k.vkCode == 0x73) SwitchKey?.Invoke(0x2E); // Alt+F4 wie Entf: das gewählte Fenster
                else if (k.vkCode is 0x2E or 0x0D or >= 0x25 and <= 0x28 or >= 0x31 and <= 0x39 or >= 0x61 and <= 0x69) SwitchKey?.Invoke(k.vkCode);
                return (IntPtr)1;
            }
        }

        if (isWin)
        {
            if (down)
            {
                if (_winDown) return _held ? (IntPtr)1 : CallNextHookEx(_hook, nCode, wParam, lParam); // Tastenwiederholung
                _winDown = true;
                _combo = false;
                _ownStart = false;
                bool intercept = !PassThrough && ShouldIntercept?.Invoke() == true;
                if (intercept)
                {
                    _held = true;
                    _heldVk = k.vkCode;
                    return (IntPtr)1; // vorerst zurückhalten
                }
                _ownStart = OwnStart?.Invoke() == true;
                Pressed?.Invoke(false);
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }
            if (up)
            {
                _winDown = false;
                if (_swallowWinUp)
                {
                    _swallowWinUp = false;
                    return (IntPtr)1;
                }
                if (_held)
                {
                    // Nur die Windows-Taste allein gedrückt -> nur das Dock zeigen, kein Startmenü
                    _held = false;
                    Pressed?.Invoke(true);
                    return (IntPtr)1;
                }
                if (_ownStart && !_combo)
                {
                    // Eine unbelegte Taste dazwischen: Windows hält es dann für ein Kürzel und öffnet sein Startmenü nicht.
                    // Das Loslassen selbst neu senden, damit die Reihenfolge stimmt.
                    Send(0xE8, up: false);
                    Send(0xE8, up: true);
                    Send((byte)k.vkCode, up: true);
                    StartPressed?.Invoke();
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        if (_winDown && down) _combo = true;

        // Win+1…9: Programm an dieser Stelle im Dock öffnen (wie bei der Windows-Taskleiste – deren Reihenfolge
        // stimmt nicht mit dem Dock überein, darum übernimmt GlassBar das selbst). Strg/Alt+Win+Ziffer bleibt bei Windows.
        // Win+V ebenso (nur ohne Umschalt).
        bool number = k.vkCode is >= 0x31 and <= 0x39 && !PassThrough && HandleNumbers?.Invoke() == true;
        bool clipboard = k.vkCode == 0x56 && !PassThrough && !IsDown(0x10) && HandleClipboard?.Invoke() == true;
        bool letter = k.vkCode is 0x41 or 0x4E or 0x50 or 0x51 or 0x53 && (!PassThrough || k.vkCode is 0x51 or 0x53) && !IsDown(0x10) && HandleLetter?.Invoke(k.vkCode) == true;
        if (_winDown && (number || clipboard || letter) && !IsDown(0x11 /* Strg */) && !IsDown(0x12 /* Alt */))
        {
            if (!down) return CallNextHookEx(_hook, nCode, wParam, lParam);
            Swallowed[k.vkCode] = k.time;
            if (_held)
            {
                // Windows-Taste wurde zurückgehalten und kommt nie bei Windows an
                _held = false;
                _swallowWinUp = true;
            }
            else if (!_swallowWinUp)
            {
                // Windows hat die Windows-Taste gesehen: eine unbelegte Taste nachschieben, damit das Loslassen
                // nicht das Startmenü öffnet (Windows hält es sonst für einen einzelnen Druck)
                Send(0xE8, up: false);
                Send(0xE8, up: true);
            }
            if (letter) LetterPressed?.Invoke(k.vkCode);
            else if (clipboard) ClipboardPressed?.Invoke();
            else NumberPressed?.Invoke((int)(k.vkCode - 0x31), IsDown(0x10 /* Umschalt */));
            return (IntPtr)1;
        }

        // Eine andere Taste, während die Windows-Taste zurückgehalten wird -> es ist ein Kürzel (Win+E …):
        // Windows-Taste nachreichen und die Taste neu senden, damit die Reihenfolge stimmt.
        // Ebenso nach einem von GlassBar übernommenen Kürzel, wenn die Windows-Taste weiter gehalten wird (Win+S, dann E).
        if ((_held || _swallowWinUp) && down)
        {
            bool late = _swallowWinUp;
            _held = _swallowWinUp = false;
            Send((byte)_heldVk, up: false);
            if (late) { Send(0xE8, up: false); Send(0xE8, up: true); } // damit das Loslassen kein Startmenü öffnet
            keybd_event((byte)k.vkCode, (byte)k.scanCode, (k.flags & 0x1) != 0 ? EXTENDED : 0, Marker);
            return (IntPtr)1;
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
