using System.Globalization;
using System.Net.Http;
using System.Text;

namespace GlassBar;

/// <summary>Ein abonnierter Kalender. Die Adresse ist oft geheim (wer sie kennt, liest mit): nie ins Protokoll oder in den Export.</summary>
public class CalendarFeed
{
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#4CC2FF";
}

/// <summary>Ein Termin in der Zeit dieses PCs. Ganztägig: <see cref="End"/> ist der Tag nach dem letzten.</summary>
internal sealed record CalendarEntry(DateTime Start, DateTime End, bool AllDay, string Title, string Place, string Color = "")
{
    public bool Touches(DateTime from, DateTime to) => Start < to && (End > from || Start >= from);
}

/// <summary>Wiederholung eines Termins (RRULE nach RFC 5545, Teile für Tage, Wochen, Monate und Jahre).</summary>
internal sealed class Recurrence
{
    private enum Every { Day, Week, Month, Year }
    private Every _every;
    private int _interval = 1, _count = int.MaxValue;
    private DateTime? _until;
    private bool _untilUtc, _untilDate;
    private List<(int Nth, DayOfWeek Day)> _days = new();
    private List<int> _monthDays = new(), _months = new(), _positions = new();
    private DayOfWeek _weekStart = DayOfWeek.Monday;

    /// <returns>null = Regel, die GlassBar nicht kennt; dann gilt nur der erste Termin.</returns>
    public static Recurrence? Parse(string rule)
    {
        var r = new Recurrence();
        bool any = false;
        foreach (string part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 0) return null;
            string value = part[(eq + 1)..].Trim().ToUpperInvariant();
            switch (part[..eq].Trim().ToUpperInvariant())
            {
                case "FREQ":
                    any = true;
                    switch (value) { case "DAILY": r._every = Every.Day; break; case "WEEKLY": r._every = Every.Week; break; case "MONTHLY": r._every = Every.Month; break; case "YEARLY": r._every = Every.Year; break; default: return null; }
                    break;
                case "INTERVAL": if (!int.TryParse(value, out r._interval) || r._interval < 1) return null; break;
                case "COUNT": if (!int.TryParse(value, out r._count)) return null; break;
                case "UNTIL":
                    if (Ics.Moment(value) is not { } u) return null;
                    r._until = u.Time; r._untilUtc = u.Utc; r._untilDate = u.DateOnly;
                    break;
                case "WKST": if (Weekday(value) is not { } w) return null; r._weekStart = w; break;
                case "BYDAY":
                    foreach (string d in value.Split(','))
                    {
                        string t = d.Trim();
                        if (t.Length < 2 || Weekday(t[^2..]) is not { } day) return null;
                        int nth = 0;
                        if (t.Length > 2 && !int.TryParse(t[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out nth)) return null;
                        r._days.Add((nth, day));
                    }
                    break;
                case "BYMONTHDAY": if (!Numbers(value, r._monthDays)) return null; break;
                case "BYMONTH": if (!Numbers(value, r._months)) return null; break;
                case "BYSETPOS": if (!Numbers(value, r._positions)) return null; break;
                case "BYHOUR" or "BYMINUTE" or "BYSECOND": break; // steht bei Google und Outlook nur zusätzlich, wie im Beginn
                default: return null; // BYWEEKNO, BYYEARDAY …
            }
        }
        return any ? r : null;
    }

    private static bool Numbers(string value, List<int> into)
    {
        foreach (string s in value.Split(','))
        {
            if (!int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) || n == 0) return false;
            into.Add(n);
        }
        return true;
    }

    private static DayOfWeek? Weekday(string s) => s switch
    {
        "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday,
        "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, "SU" => DayOfWeek.Sunday, _ => null,
    };

    /// <summary>Alle Anfänge bis <paramref name="end"/> in der Ortszeit des Termins, der erste ist <paramref name="start"/> selbst.</summary>
    /// <param name="from">Frühere Termine dürfen fehlen; so läuft eine alte Reihe nicht jedes Mal von vorn durch.</param>
    /// <param name="toZone">UTC in die Ortszeit des Termins umrechnen (für das Ende der Regel).</param>
    public IEnumerable<DateTime> From(DateTime start, DateTime end, Func<DateTime, DateTime> toZone, DateTime from = default)
    {
        var last = _until is { } u ? _untilDate ? u.Date + new TimeSpan(TimeSpan.TicksPerDay - 1) : _untilUtc ? toZone(u) : u : DateTime.MaxValue;
        if (Counted) from = default; // zum Zählen braucht es alle
        int left = _count;
        if (left-- <= 0 || start > last) yield break;
        if (start < end) yield return start;
        foreach (var day in Dates(start.Date, end.Date < last.Date ? end.Date : last.Date, from.Date))
        {
            var t = day + start.TimeOfDay;
            if (t <= start) continue;
            if (t > last || t >= end || left-- <= 0) yield break;
            yield return t;
        }
    }

    public bool Counted => _count != int.MaxValue;

    private IEnumerable<DateTime> Dates(DateTime start, DateTime end, DateTime from)
    {
        // Am Anfang eines Zeitraums beginnen, dann immer _interval Zeiträume weiter
        var period = _every switch
        {
            Every.Week => start.AddDays(-(((int)start.DayOfWeek - (int)_weekStart + 7) % 7)),
            Every.Month => new DateTime(start.Year, start.Month, 1),
            Every.Year => new DateTime(start.Year, 1, 1),
            _ => start,
        };
        // Ein riesiger Abstand (INTERVAL) liefe über das Ende des Kalenders hinaus
        if (_interval > 9000L * (_every switch { Every.Day => 365, Every.Week => 52, Every.Month => 12, _ => 1 })) { if (period <= end) foreach (var d in Set(period, start)) yield return d; yield break; }
        if (from > period)
        {
            int passed = _every switch { Every.Day => (from - period).Days, Every.Week => (from - period).Days / 7, Every.Month => (from.Year - period.Year) * 12 + from.Month - period.Month, _ => from.Year - period.Year };
            period = Next(period, passed / _interval);
        }
        while (period <= end && period.Year < 9000)
        {
            foreach (var d in Set(period, start)) yield return d;
            period = Next(period, 1);
        }
    }

    private DateTime Next(DateTime period, int times)
    {
        long step = (long)_interval * times;
        try { return _every switch { Every.Day => period.AddDays(step), Every.Week => period.AddDays(7 * step), Every.Month => period.AddMonths((int)step), _ => period.AddYears((int)step) }; }
        catch (ArgumentOutOfRangeException) { return DateTime.MaxValue; }
    }

    /// <summary>Die Tage eines Zeitraums.</summary>
    private List<DateTime> Set(DateTime period, DateTime start)
    {
        IEnumerable<DateTime> set = _every switch
        {
            Every.Day => Allowed(period) ? [period] : [],
            Every.Week => Week(period, start),
            Every.Month => Allowed(period, monthOnly: true) ? Month(period, start) : [],
            _ => Year(period, start),
        };
        var days = set.Distinct().Order().ToList();
        return _positions.Count == 0 ? days
            : _positions.Select(p => p > 0 ? p - 1 : days.Count + p).Where(i => i >= 0 && i < days.Count).Distinct().Order().Select(i => days[i]).ToList();
    }

    private bool Allowed(DateTime d, bool monthOnly = false) =>
        (_months.Count == 0 || _months.Contains(d.Month)) &&
        (monthOnly || ((_monthDays.Count == 0 || OnMonthDay(d)) && (_days.Count == 0 || _days.Any(x => x.Day == d.DayOfWeek))));

    private bool OnMonthDay(DateTime d) => _monthDays.Any(n => n == d.Day || n < 0 && DateTime.DaysInMonth(d.Year, d.Month) + n + 1 == d.Day);

    private IEnumerable<DateTime> Week(DateTime first, DateTime start)
    {
        for (int i = 0; i < 7; i++)
        {
            var d = first.AddDays(i);
            if (_months.Count > 0 && !_months.Contains(d.Month)) continue;
            if (_days.Count == 0 ? d.DayOfWeek == start.DayOfWeek : _days.Any(x => x.Day == d.DayOfWeek)) yield return d;
        }
    }

    private IEnumerable<DateTime> Month(DateTime first, DateTime start)
    {
        int length = DateTime.DaysInMonth(first.Year, first.Month);
        if (_days.Count == 0 && _monthDays.Count == 0) return start.Day <= length ? [first.AddDays(start.Day - 1)] : []; // den 31. gibt es nicht in jedem Monat
        var all = Enumerable.Range(0, length).Select(i => first.AddDays(i));
        if (_monthDays.Count > 0) all = all.Where(OnMonthDay);
        return _days.Count == 0 ? all : all.Where(d => OnWeekday(d, first, length));
    }

    /// <summary>„2MO“ = zweiter Montag, „-1FR“ = letzter Freitag, „MO“ = jeder Montag des Zeitraums.</summary>
    private bool OnWeekday(DateTime d, DateTime first, int length)
    {
        int i = (d - first).Days;
        return _days.Any(x => x.Day == d.DayOfWeek && (x.Nth == 0 || x.Nth == i / 7 + 1 || x.Nth == -((length - 1 - i) / 7 + 1)));
    }

    private IEnumerable<DateTime> Year(DateTime first, DateTime start)
    {
        if (_months.Count > 0) return _months.Where(m => m is >= 1 and <= 12).SelectMany(m => Month(first.AddMonths(m - 1), start));
        if (_days.Count > 0 && _monthDays.Count == 0)
        {
            int length = DateTime.IsLeapYear(first.Year) ? 366 : 365;
            return Enumerable.Range(0, length).Select(i => first.AddDays(i)).Where(d => OnWeekday(d, first, length));
        }
        if (_monthDays.Count > 0) return Enumerable.Range(0, 12).SelectMany(m => Month(first.AddMonths(m), start));
        return Month(first.AddMonths(start.Month - 1), start);
    }
}

/// <summary>Kalenderdatei (iCalendar, RFC 5545) lesen, so viel wie zum Anzeigen von Terminen nötig ist.</summary>
internal sealed class Ics
{
    /// <summary>Zeitpunkt, wie er in der Datei steht. Zone null = Ortszeit dieses PCs.</summary>
    private readonly record struct When(DateTime Time, bool DateOnly, TimeZoneInfo? Zone)
    {
        public DateTime Local => DateOnly || Zone == null ? Time : ToLocal(Time, Zone);
    }

    private sealed class Event
    {
        public string Uid = "", Title = "", Place = "";
        public When Start;
        public DateTime? EndLocal;
        public TimeSpan? Length;
        public Recurrence? Rule;
        public List<When> Except = new(), Extra = new();
        public List<DateTime>? Counted; // Anfänge einer Reihe mit fester Anzahl
        public HashSet<DateTime> GoneTimes = new(), GoneDays = new();
        public When? Instead; // ersetzt diesen einen Termin einer Reihe
        public bool Cancelled;
    }

    public string Name { get; private set; } = "";
    private readonly List<Event> _events = new();

    /// <exception cref="FormatException">Das ist kein Kalender.</exception>
    public static Ics Parse(string text)
    {
        if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) throw new FormatException();
        var ics = new Ics();
        var zones = Zones(text);
        Event? e = null;
        int inner = 0; // Erinnerungen (VALARM) im Termin haben eigene Felder
        foreach (string line in Unfold(text))
        {
            var (name, args, value) = Split(line);
            if (name == "BEGIN")
            {
                if (e != null) inner++;
                else if (value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase)) e = new();
                continue;
            }
            if (name == "END")
            {
                if (inner > 0) { inner--; continue; }
                if (e == null) continue;
                if (e.Start.Time != default) ics._events.Add(e);
                e = null;
                continue;
            }
            if (inner > 0) continue;
            if (e == null)
            {
                if (name == "X-WR-CALNAME" || name == "NAME" && ics.Name.Length == 0) ics.Name = Text(value);
                continue;
            }
            switch (name)
            {
                case "UID": e.Uid = value; break;
                case "SUMMARY": e.Title = Text(value); break;
                case "LOCATION": e.Place = Text(value); break;
                case "STATUS": e.Cancelled = value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "DTSTART": if (Read(value, args, zones) is { } s) e.Start = s; break;
                case "DTEND": if (Read(value, args, zones) is { } n) e.EndLocal = n.Local; break;
                case "DURATION": e.Length = Duration(value); break;
                case "RRULE": e.Rule = Recurrence.Parse(value); break;
                case "RECURRENCE-ID": e.Instead = Read(value, args, zones); break;
                case "EXDATE": case "RDATE":
                    foreach (string v in value.Split(','))
                        if (Read(v.Split('/')[0], args, zones) is { } d) (name == "EXDATE" ? e.Except : e.Extra).Add(d);
                    break;
            }
        }
        // Ausnahmen und verschobene Termine einmal hier ausrechnen, nicht bei jedem Zeichnen
        var instead = ics._events.Where(x => x.Instead != null).ToLookup(x => x.Uid, x => x.Instead!.Value);
        foreach (var x in ics._events)
        {
            foreach (var g in x.Instead == null ? x.Except.Concat(instead[x.Uid]) : x.Except)
                if (g.DateOnly) x.GoneDays.Add(g.Time.Date); else x.GoneTimes.Add(g.Local);
            if (x.Rule is not { Counted: true } || x.Instead != null) continue;
            var limit = x.Start.Time.Year < 9000 ? x.Start.Time.AddYears(200) : DateTime.MaxValue;
            x.Counted = x.Rule.From(x.Start.Time, limit, ToZone(x)).Take(20_000).ToList();
        }
        return ics;
    }

    private static Func<DateTime, DateTime> ToZone(Event e) =>
        utc => e.Start.DateOnly || e.Start.Zone is not { } zone ? utc.ToLocalTime() : TimeZoneInfo.ConvertTimeFromUtc(utc, zone);

    /// <summary>Termine, die den Zeitraum berühren.</summary>
    public List<CalendarEntry> Between(DateTime from, DateTime to, string color)
    {
        var list = new List<CalendarEntry>();
        foreach (var e in _events)
        {
            // Unsinnige Angaben (Jahr 9999, Dauer von Jahrtausenden): nur diesen Termin auslassen
            try { if (!e.Cancelled) Expand(e, from, to, color, list); }
            catch (Exception ex) when (ex is ArgumentException or OverflowException) { }
        }
        return list;
    }

    private static void Expand(Event e, DateTime from, DateTime to, string color, List<CalendarEntry> into)
    {
        bool allDay = e.Start.DateOnly;
        var length = e.EndLocal is { } end ? end - e.Start.Local : e.Length ?? (allDay ? TimeSpan.FromDays(1) : TimeSpan.Zero);
        if (length < TimeSpan.Zero) length = TimeSpan.Zero;
        if (allDay && length < TimeSpan.FromDays(1)) length = TimeSpan.FromDays(1);

        // Zwei Tage Spielraum: Die Regel rechnet in der Zone des Termins
        var early = from.Ticks > length.Ticks + 3 * TimeSpan.TicksPerDay ? from - length - TimeSpan.FromDays(2) : DateTime.MinValue;
        var late = to.AddDays(2);
        IEnumerable<DateTime> starts = e.Counted ?? (e.Rule != null && e.Instead == null ? e.Rule.From(e.Start.Time, late, ToZone(e), early) : [e.Start.Time]);
        var seen = new HashSet<DateTime>();
        foreach (var s in starts.Select(t => new When(t, allDay, allDay ? null : e.Start.Zone)).Concat(e.Extra))
        {
            if (s.Time < early || s.Time > late) continue;
            var local = s.Local;
            if (e.GoneDays.Contains(s.Time.Date) || e.GoneTimes.Contains(local) || !seen.Add(local)) continue;
            var entry = new CalendarEntry(local, local + length, allDay, e.Title, e.Place, color);
            if (entry.Touches(from, to)) into.Add(entry);
        }
    }

    // ---------- Zeilen ----------
    /// <summary>Lange Zeilen gehen in der nächsten mit einem Leerzeichen weiter.</summary>
    private static IEnumerable<string> Unfold(string text)
    {
        var line = new StringBuilder();
        using var r = new StringReader(text);
        while (r.ReadLine() is { } next)
        {
            if (next.Length > 0 && next[0] is ' ' or '\t') { line.Append(next, 1, next.Length - 1); continue; }
            if (line.Length > 0) yield return line.ToString();
            line.Clear().Append(next);
        }
        if (line.Length > 0) yield return line.ToString();
    }

    /// <summary>NAME;ARG=WERT;ARG="mit:Doppelpunkt":Inhalt</summary>
    private static (string Name, Dictionary<string, string> Args, string Value) Split(string line)
    {
        var args = new Dictionary<string, string>();
        bool quoted = false;
        int from = 0;
        string? name = null;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') quoted = !quoted;
            if (quoted || c is not (':' or ';')) continue;
            string part = line[from..i];
            if (name == null) name = part;
            else if (part.IndexOf('=') is > 0 and var eq) args[part[..eq].ToUpperInvariant()] = part[(eq + 1)..].Trim('"');
            from = i + 1;
            if (c == ':') return (name.Trim().ToUpperInvariant(), args, line[from..].Trim());
        }
        return ("", args, "");
    }

    private static string Text(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 == value.Length) { sb.Append(value[i]); continue; }
            char c = value[++i];
            sb.Append(c is 'n' or 'N' ? ' ' : c);
        }
        return sb.ToString().Trim();
    }

    // ---------- Zeiten ----------
    internal static (DateTime Time, bool Utc, bool DateOnly)? Moment(string value)
    {
        value = value.Trim();
        bool utc = value.EndsWith('Z');
        if (utc) value = value[..^1];
        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            || DateTime.TryParseExact(value, "yyyyMMdd'T'HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
            return (utc ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : t, utc, false);
        return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? (t, false, true) : null;
    }

    private static When? Read(string value, Dictionary<string, string> args, Dictionary<string, TimeZoneInfo> zones)
    {
        if (Moment(value) is not { } m) return null;
        if (m.DateOnly) return new(m.Time, true, null);
        var time = DateTime.SpecifyKind(m.Time, DateTimeKind.Unspecified);
        if (m.Utc) return new(time, false, TimeZoneInfo.Utc);
        return new(time, false, args.TryGetValue("TZID", out var id) ? Zone(id, zones) : null);
    }

    internal static DateTime ToLocal(DateTime time, TimeZoneInfo zone)
    {
        time = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(time)) time = time.AddHours(1); // die übersprungene Stunde im Frühjahr
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(time, zone, TimeZoneInfo.Local), DateTimeKind.Unspecified);
    }

    private static TimeZoneInfo? Zone(string id, Dictionary<string, TimeZoneInfo> zones)
    {
        if (zones.TryGetValue(id, out var known)) return known;
        // Namen von Windows und der IANA kennt .NET; manche Programme stellen noch etwas davor (/example.org/Europe/Berlin)
        var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string name in new[] { id, string.Join('/', parts.TakeLast(2)), string.Join('/', parts.TakeLast(3)) })
            if (name.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var z)) return zones[id] = z;
        return null;
    }

    /// <summary>Zonen mit eigenem Namen („Customized Time Zone“): eine von Windows suchen, die dieses Jahr dieselben Abstände hat, am liebsten die eigene.</summary>
    private static Dictionary<string, TimeZoneInfo> Zones(string text)
    {
        var found = new Dictionary<string, TimeZoneInfo>();
        string? id = null, part = null;
        TimeSpan? standard = null, summer = null;
        foreach (string line in Unfold(text))
        {
            var (name, _, value) = Split(line);
            string v = value.ToUpperInvariant();
            if (name == "BEGIN") { if (v == "VTIMEZONE") (id, part, standard, summer) = (null, null, null, null); else part = v; }
            else if (name == "TZID" && part == null) id = value;
            else if (name == "TZOFFSETTO" && part == "STANDARD") standard = Offset(value);
            else if (name == "TZOFFSETTO" && part == "DAYLIGHT") summer = Offset(value);
            else if (name == "END" && v == "VTIMEZONE")
            {
                if (id != null && standard is { } o && Zone(id, new()) == null) found[id] = Similar(o, summer ?? o) ?? TimeZoneInfo.CreateCustomTimeZone(id, o, id, id);
                id = null; part = null;
            }
        }
        return found;
    }

    private static TimeZoneInfo? Similar(TimeSpan standard, TimeSpan summer)
    {
        int year = DateTime.UtcNow.Year;
        var (january, july) = (new DateTime(year, 1, 10, 0, 0, 0, DateTimeKind.Utc), new DateTime(year, 7, 10, 0, 0, 0, DateTimeKind.Utc));
        return TimeZoneInfo.GetSystemTimeZones().Prepend(TimeZoneInfo.Local).FirstOrDefault(z =>
            z.BaseUtcOffset == standard && (z.GetUtcOffset(january), z.GetUtcOffset(july)) is var (a, b) && (a == standard && b == summer || a == summer && b == standard));
    }

    private static TimeSpan? Offset(string s)
    {
        if (s.Length < 5 || s[0] is not ('+' or '-') || !int.TryParse(s.AsSpan(1, 2), out int h) || !int.TryParse(s.AsSpan(3, 2), out int m) || h > 14) return null;
        var t = new TimeSpan(h, m, 0);
        return s[0] == '-' ? -t : t;
    }

    internal static TimeSpan? Duration(string s)
    {
        try { return System.Xml.XmlConvert.ToTimeSpan(s.TrimStart('+')); } // P1DT2H, wie in XML
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            // Wochen (P2W) kennt XML nicht
            return s.TrimStart('+') is ['P', .. var n, 'W'] && int.TryParse(n, out int w) && w < 5000 ? TimeSpan.FromDays(7 * w) : null;
        }
    }
}

/// <summary>Lädt die abonnierten Kalender (alle 15 Minuten) und hält sie im Speicher.</summary>
internal static class CalendarStore
{
    private sealed record State(Ics? Calendar, DateTime TriedAt, string? Error);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 30 << 20 };

    // Nur im UI-Thread benutzt
    private static readonly Dictionary<string, State> States = new();
    private static readonly HashSet<string> Loading = new();
    private static System.Windows.Threading.DispatcherTimer? _timer;

    /// <summary>Kalender neu geladen oder geändert (UI-Thread).</summary>
    public static event Action? Changed;

    public static bool Any => App.Config.OwnCalendar && App.Config.Calendars.Count > 0;

    /// <summary>Beim Start und nach jeder Änderung der Einstellungen.</summary>
    public static void Update()
    {
        if (!Any) { _timer?.Stop(); _timer = null; States.Clear(); _next = null; return; }
        foreach (string gone in States.Keys.Except(App.Config.Calendars.Select(c => c.Url)).ToList()) States.Remove(gone);
        if (_timer == null)
        {
            _timer = new() { Interval = TimeSpan.FromMinutes(1) };
            _timer.Tick += (_, _) => Refresh(TimeSpan.FromMinutes(15));
            _timer.Start();
        }
        Refresh(TimeSpan.FromMinutes(15));
    }

    public static void Stop() { _timer?.Stop(); _timer = null; }

    /// <summary>Alles laden, was älter ist; nach einem Fehler schon nach zwei Minuten wieder.</summary>
    public static void Refresh(TimeSpan older)
    {
        foreach (var c in App.Config.Calendars.ToList())
        {
            var s = States.GetValueOrDefault(c.Url);
            var wait = s?.Error != null ? TimeSpan.FromMinutes(2) : older;
            if (s == null || DateTime.UtcNow - s.TriedAt > wait) _ = LoadAsync(c);
        }
    }

    private static async Task LoadAsync(CalendarFeed c)
    {
        string url = c.Url;
        if (!Loading.Add(url)) return;
        try
        {
            var (calendar, error) = await FetchAsync(url);
            if (App.Config.Calendars.All(x => x.Url != url)) return; // inzwischen entfernt
            // Bei einem Fehler bleiben die Termine von vorher stehen
            States[url] = new(calendar ?? States.GetValueOrDefault(url)?.Calendar, DateTime.UtcNow, error);
        }
        finally { Loading.Remove(url); }
        _next = null;
        Changed?.Invoke();
    }

    /// <summary>Adresse prüfen und aufräumen; null = keine Web-Adresse. „webcal://“ ist dasselbe wie https.</summary>
    internal static string? Address(string text)
    {
        text = text.Trim();
        foreach (string s in new[] { "webcals://", "webcal://" })
            if (text.StartsWith(s, StringComparison.OrdinalIgnoreCase)) text = "https://" + text[s.Length..];
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.Host.Length > 0 ? text : null;
    }

    public static async Task<(Ics? Calendar, string? Error)> FetchAsync(string url)
    {
        try
        {
            string text = await Http.GetStringAsync(url);
            return (await Task.Run(() => Ics.Parse(text)), null);
        }
        catch (FormatException) { return (null, L.T("Unter dieser Adresse ist kein Kalender.")); }
        // Die Adresse ist geheim: nur die Art des Fehlers ins Protokoll
        catch (Exception ex)
        {
            Log.Info($"Kalender laden: {ex.GetType().Name} {(ex as HttpRequestException)?.StatusCode}");
            return (null, L.T("Der Kalender ist nicht erreichbar."));
        }
    }

    public static string? ErrorOf(string url) => States.GetValueOrDefault(url)?.Error;

    /// <summary>Termine im Zeitraum, ganztägige zuerst.</summary>
    public static List<CalendarEntry> Between(DateTime from, DateTime to) =>
        !Any ? new() : App.Config.Calendars.Where(c => States.GetValueOrDefault(c.Url)?.Calendar != null)
            .SelectMany(c => States[c.Url].Calendar!.Between(from, to, c.Color))
            .OrderBy(e => e.Start.Date).ThenByDescending(e => e.AllDay).ThenBy(e => e.Start).ThenBy(e => e.Title, StringComparer.CurrentCulture).ToList();

    private static string? _next;
    private static DateTime _nextAt;

    /// <summary>Nächster Termin heute oder morgen für den Hinweis an der Uhr; leer = keiner.</summary>
    public static string NextText()
    {
        if (!Any) return "";
        var now = DateTime.Now;
        if (_next != null && now - _nextAt < TimeSpan.FromMinutes(1) && now >= _nextAt) return _next;
        _nextAt = now;
        var e = Between(now, now.Date.AddDays(2)).FirstOrDefault(e => !e.AllDay && e.Start >= now);
        return _next = e == null ? "" : (e.Start.Date == now.Date ? "" : L.T("Morgen") + " ") + e.Start.ToString("t", L.Culture) + " " + e.Title;
    }
}
