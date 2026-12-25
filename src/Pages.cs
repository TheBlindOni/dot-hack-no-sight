// .hack//N.S.: what appears without a cursor, taken from the functions that put it on screen (Volume 1): system messages,
// tutorial prompts, items received, the battle and area results, scrolling lists and the target. Each function is found by
// pattern; the offsets here are Volume 1's as installed on 2026-12-25 and only help to find it again.
// The hooks only note what happened. Pump, on the mod's own thread, decides when it is shown and says it.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Pages
{
    [Function(CallingConventions.Microsoft)] private delegate long TwoFn(IntPtr a, IntPtr b);
    [Function(CallingConventions.Microsoft)] private delegate long ThreeFn(IntPtr a, IntPtr b, IntPtr c);
    [Function(CallingConventions.Microsoft)] private delegate long StateFn(IntPtr a, int b, IntPtr c, IntPtr d);
    [Function(CallingConventions.Microsoft)] private delegate int MemoFn(IntPtr mgr, uint id);
    private static readonly List<object> Keep = new();
    private static bool _vol1; private static long _hud, _desk;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null || Layout.Of(file) == null || !Layout.Known) return;
        _vol1 = Layout.Now.Volume == 1; _hud = _vol1 ? (long)module + Layout.Now.Hud : 0; _desk = 0; _result = _open = 0; _held = null;
        // The same bytes, and so the same fields, in all four volumes.
        Focus.Hook(file, module, "scrolling lists", "48 8B C4 48 89 78 20 41 56 48 81 EC C0 00 00 00 48 8B F9 45 33 F6 48 8B 49 08", Scroll);
        Focus.Hook(file, module, "campaign record", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B F1 E8 ?? ?? ?? ?? 8B 8E 34 02 00 00", CampaignRecord);
        if (!_vol1) return;
        Focus.Hook2(file, module, "record book page", "40 53 55 56 57 41 56 41 57 48 83 EC 38 48 8B 01 4C 8B F9 89 91 40 01 00 00", RecordPage);
        Focus.Hook(file, module, "equipment details", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B 81 F0 0F 00 00 48 8B F1 48 8B 58 18", Details);
        Focus.Hook2(file, module, "storage side", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 30 48 8B F1 0F 29 7C 24 20 8B 89 28 04 00 00 85 C9 0F 84", (m, _) => Beside.Side(m));
        Focus.Hook(file, module, "area result", "4C 8B DC 57 48 81 EC 80 00 00 00 48 8B 05 ?? ?? ?? ??", AreaResult);

        long at = Focus.Locate(file, module, "system message", "4C 8B DC 53 56 57 41 54 41 57 48 81 EC A0 04 00 00");
        if (at != 0)
        {
            IHook<TwoFn>? h = null;
            TwoFn f = (w, t) => { try { Message(w, t); } catch { } return h!.OriginalFunction(w, t); };
            h = Program.Hooks.CreateHook(f, at).Activate(); Keep.Add(f); Keep.Add(h);
        }
        // The same with a title: it calls the one above, so the title is noted first.
        at = Focus.Locate(file, module, "titled message", "48 8B C4 55 56 57 41 56 41 57 48 8D 68 A1 48 81 EC D0 00 00 00 48 C7 45 BF FE");
        if (at != 0)
        {
            IHook<ThreeFn>? h = null;
            ThreeFn f = (w, t, title) =>
            {
                try { _title = Focus.Text((long)title); } catch { }
                try { return h!.OriginalFunction(w, t, title); } finally { _title = ""; }
            };
            h = Program.Hooks.CreateHook(f, at).Activate(); Keep.Add(f); Keep.Add(h);
        }
        at = Focus.Locate(file, module, "items received", "48 89 5C 24 18 48 89 74 24 20 48 89 54 24 10");
        if (at != 0)
        {
            IHook<TwoFn>? h = null;
            TwoFn f = (w, row) => { long r = h!.OriginalFunction(w, row); try { Received(w, row); } catch { } return r; };
            h = Program.Hooks.CreateHook(f, at).Activate(); Keep.Add(f); Keep.Add(h);
        }
        at = Focus.Locate(file, module, "battle result", "48 8B C4 56 57 41 54 41 56 41 57 48 83 EC 60 48 C7 40 98 FE FF FF FF");
        if (at != 0)
        {
            IHook<StateFn>? h = null;
            StateFn f = (o, state, c, d) => { long r = h!.OriginalFunction(o, state, c, d); try { if (state == 1) BattleResult((long)o); } catch { } return r; };
            h = Program.Hooks.CreateHook(f, at).Activate(); Keep.Add(f); Keep.Add(h);
        }
        at = Focus.Locate(file, module, "tutorial prompt", "48 8B C4 55 48 8D A8 48 FD FF FF 48 81 EC B0 03 00 00");
        if (at != 0)
        {
            IHook<MemoFn>? h = null;
            MemoFn f = (mgr, id) => { int r = h!.OriginalFunction(mgr, id); try { if (r != -1) Memo((long)mgr); } catch { } return r; };
            h = Program.Hooks.CreateHook(f, at).Activate(); Keep.Add(f); Keep.Add(h);
        }
        at = Focus.Locate(file, module, "desktop question", "48 89 5C 24 18 55 48 83 EC 40 48 8B 1D ?? ?? ?? ??");
        if (at != 0)
        {
            _desk = at + 17 + *(int*)(at + 13);   // "mov rbx, [box]" 10 bytes in
            Focus.Hook(file, module, "desktop question", "48 89 5C 24 18 55 48 83 EC 40 48 8B 1D ?? ?? ?? ??", _ => DesktopQuestion());
        }
    }

    // ---- events, in the order they happened -------------------------------------------------------------------

    // Alert: waits for a button or tells something new, so it may cut off speech the player has already answered.
    private readonly record struct Event(string Text, bool Alert);
    private static readonly ConcurrentQueue<Event> Events = new();
    private static readonly ConcurrentQueue<(long Window, string Text, string Title, long At)> Messages = new();
    private static readonly List<(long Window, string Text, string Title, long At)> Waiting = new();
    private static readonly ConcurrentQueue<(long Window, string Title, string Row, long At)> Rows = new();
    private static readonly List<(long Window, string Title, string Row, long At)> Got = new();
    [ThreadStatic] private static string? _title;
    private static long _open, _openClass, _openAt; private static FocusLine? _held; private static long _heldAt;

    // SysMsgWnd 0x58D9A0(window, text): every system message and lesson. +0x238 is 0 while it opens, 1 open, 2 closing, 3 closed.
    private static void Message(IntPtr w, IntPtr text)
    {
        string t = Focus.Text((long)text, 2048);
        if (t.Length > 0) Messages.Enqueue(((long)w, t, _title ?? "", Environment.TickCount64));
    }
    private static bool Shown(long window, int state) => Focus.Read(window + state, out int s) && s is 0 or 1;
    // A message lies over the menu, which can't be used until it is closed.
    // Its memory is used again afterwards, so it is only asked until it closes, and "opening" for longer than a moment isn't true.
    public static bool MessageOpen
    {
        get
        {
            if (_open == 0) return false;
            if (Focus.Read(_open, out long cls) && cls == _openClass && Focus.Read(_open + 0x238, out int s) && (s == 1 || (s == 0 && Environment.TickCount64 - _openAt < 1500))) return true;
            _open = 0; return false;
        }
    }
    // The menu's line waits for the message to be closed.
    public static void Hold(FocusLine l, long now) { _held = l; _heldAt = now; }

    // 0x59ABE0(manager, number): puts up a tutorial prompt ("Press Select."). The newest is the last of the list at +0x28, its text at +0x24.
    private static void Memo(long mgr)
    {
        if (Focus.Read(mgr + 0x28, out long list) && Focus.Read(list + 8, out long last) && last != list) { string t = Focus.Text(last + 0x24); if (t.Length > 0) Events.Enqueue(new(t, false)); }
    }

    // 0x243580(window, row): adds one line to a list of things received. Row: +0 the name, +0x52 how many (-1 for none; in the
    // windows for skills and training it says which member instead). Window: +0x58 the title, +8 its state as above.
    private static void Received(IntPtr w, IntPtr row)
    {
        string name = Focus.Text((long)row, 0x40); if (name.Length == 0) return;
        string cls = World.ClassNameOf(*(IntPtr*)w); int count = *(short*)(row + 0x52);
        if (count > 0 && !cls.Contains("Skill") && !cls.Contains("Train")) name += ", " + count;
        Rows.Enqueue(((long)w, Focus.Text(*(long*)(w + 0x58)), name, Environment.TickCount64));
    }

    // The battle result (0x248300(result, state)): in state 1 everything is known and nothing has been counted yet. +0x544 how many
    // members; from +0x490, 0x1C bytes each: number of the name, +4 level, +8 bonus EXP, +0xC EXP gained. +0x538 is the state.
    // The levels count up in state 6.
    private static long _result; private static readonly int[] Level = new int[3]; private static readonly string[] Who = new string[3]; private static int _members;
    public static long ResultAt;
    private static void BattleResult(long o)
    {
        int n = *(sbyte*)(o + 0x544); if (n is < 1 or > 3) { Focus.Doubt($"battle result for {n} members"); return; }
        var say = new List<string>();
        for (int i = 0; i < n; i++)
        {
            long r = o + 0x490 + 0x1C * i; int id = *(short*)r, bonus = *(int*)(r + 8), gained = *(int*)(r + 0xC);
            Level[i] = *(int*)(r + 4); Who[i] = "";
            for (int k = 0; k < 3; k++) { long c = Focus.Member(k); if (c != 0 && Focus.Read(c + 0x2C, out short no) && no == id && Focus.Read(c + 0x40, out long name)) Who[i] = Focus.Text(name); }
            if (Who[i].Length == 0) { Focus.Doubt($"battle result: no name for {id}"); continue; }
            say.Add($"{Who[i]}, level {Level[i]}, {gained} EXP" + (bonus > 0 ? $" and {bonus} bonus" : ""));
        }
        if (say.Count == 0) return;
        _members = n; ResultAt = Environment.TickCount64; _result = o;
        Events.Enqueue(new("Battle Result. " + string.Join(". ", say), false));
    }

    // Mission cleared, area and arena result (0x581240(menu)): six labels of 0x40 bytes from +0xC08 with their values from +0xD88; the byte at
    // +0xF08 is 0 for one that doesn't count here. The ranks are pictures; the overall one is a short at +0x870, 6 the best to 11.
    private static void AreaResult(IntPtr m)
    {
        var say = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            string label = Focus.Text((long)m + 0xC08 + 0x40 * i, 0x40).Trim(), value = Focus.Text((long)m + 0xD88 + 0x40 * i, 0x40).Trim();
            if (*(byte*)(m + 0xF08 + i) != 0 && label.Length > 0 && value.Length > 0) say.Add($"{label} {Of(value)}");
        }
        int rank = *(short*)(m + 0x870) - 5;
        if (rank is >= 1 and <= 6 && World.ClassNameOf(*(IntPtr*)m).StartsWith("MisClear", StringComparison.Ordinal)) say.Add($"Overall rank {rank} of 6, 1 is best");
        if (say.Count > 0) Events.Enqueue(new(string.Join(". ", say), true));
    }
    private static string Of(string v) { int s = v.IndexOf('/'); return s > 0 ? v[..s].Trim() + " of " + v[(s + 1)..].Trim() : v; }

    // ---- said on the mod's thread -----------------------------------------------------------------------------

    public static void Pump(long now)
    {
        while (Messages.TryDequeue(out var m)) { Waiting.RemoveAll(x => x.Window == m.Window); Waiting.Add(m); }
        for (int i = 0; i < Waiting.Count; i++)
        {
            var m = Waiting[i];
            if (Shown(m.Window, 0x238)) { _open = m.Window; _openAt = now; Focus.Read(_open, out _openClass); GameText.SayEvent(m.Title.Length > 0 ? m.Title + ". " + m.Text : m.Text, now, true); }
            else if (now - m.At < 1500) continue;   // prepared, not shown yet
            Waiting.RemoveAt(i--);
        }
        while (Rows.TryDequeue(out var r)) Got.Add(r);
        foreach (var w in Got.Select(x => x.Window).Distinct().ToList())
        {
            var rows = Got.Where(x => x.Window == w).ToList();
            if (now - rows[^1].At < 120) continue;   // more may follow
            if (Shown(w, 8)) { string title = rows[^1].Title; Events.Enqueue(new((title.Length > 0 ? title + ". " : "") + string.Join(". ", rows.Select(x => x.Row)), false)); }
            else if (now - rows[^1].At < 60000) continue;   // the battle result fills these before it shows them
            Got.RemoveAll(x => x.Window == w);
        }
        while (Events.TryDequeue(out var e)) GameText.SayEvent(e.Text, now, e.Alert);
        if (_result != 0)
        {
            if (!Focus.Read(_result + 0x538, out int state) || state is < 1 or > 12) _result = 0;
            else for (int i = 0; i < _members; i++)
                if (Focus.Read(_result + 0x490 + 0x1C * i + 4, out int level) && level > Level[i] && level < 200 && Who[i].Length > 0)
                { Level[i] = level; GameText.SayEvent($"Level up! {Who[i]}, level {level}", now, false); }
        }
        if (_held != null && !MessageOpen)
        {
            // Said once the menu is open (1). Between two lessons in a row it is still opening (0); 2 and 3 are closing and closed, and
            // coming back from another page is said by the menu itself.
            if (now - _heldAt > 300000 || !Focus.Read(_held.Owner + 0x18, out int open) || open is not (0 or 1)) _held = null;
            else if (open == 1) { _held.When = now; Focus.Post(_held); _held = null; }
        }
        _ = MessageOpen;   // looked at on every round, so that its closing is seen
        Target(now);
    }

    // The panel of who is targeted, at HUD +0x2B20: +8 its state, +0x70 the name, +0x170 HP (-1 for none), +0x178 what kind (5 an enemy)
    // and +0x17C which one. A player who sees it sees a bar for the HP, so it is said in percent.
    private static long _targetAt; private static (int, short) _targetNow, _targetSaid;
    private static bool ReadTarget(out string name, out int percent, out (int, short) which)
    {
        name = ""; percent = -1; which = default;
        if (_hud == 0 || !Focus.Read(_hud, out long hud) || !Focus.Read(hud + 0x2B20, out long p) || !Focus.Read(p + 8, out int state) || state != 1) return false;
        if (!Focus.Read(p + 0x178, out int kind) || kind != 5 || !Focus.Read(p + 0x17C, out short no) || !Focus.Read(p + 0x170, out int hp)) return false;
        name = Focus.Text(p + 0x70, 0x100); which = (kind, no);
        long o = Focus.ObjectOf(kind, no);
        // A beaten enemy keeps the panel for a moment.
        if (hp >= 0 && o != 0 && Focus.Read(o + 0x1F0, out int most) && most > 0 && hp <= most) { if (hp == 0) return false; percent = (int)Math.Ceiling(100.0 * hp / most); }
        return name.Length > 0;
    }
    private static void Target(long now)
    {
        if (!ReadTarget(out string name, out int percent, out var which)) { _targetNow = default; if (now - _targetAt > 5000) _targetSaid = default; return; }
        if (which != _targetNow) { _targetNow = which; _targetAt = now; Dialogue.Tell(GameText.CleanText(name), now); return; }
        // The game changes the target by itself in a fight: only one that stays is said.
        if (which == _targetSaid || now - _targetAt < 400) { if (which == _targetSaid) _targetAt = now; return; }
        _targetSaid = which;
        string line = GameText.CleanText(name) + (percent is >= 0 and < 100 ? $", {percent} percent" : "");
        Logger.Info("Target", line); Program.Say(line, false);
    }
    public static string TargetLine() => ReadTarget(out string name, out int percent, out _) ? $"target {GameText.CleanText(name)}" + (percent >= 0 ? $", HP {percent} percent" : "") : "";

    // ---- lists that scroll without a cursor -------------------------------------------------------------------

    // ScrollMenuList (0x113680, its drawing, not replaced by any of the classes made from it): campaign counts, characters met, PK hunting,
    // arena rankings, guild shop sales, record books. +8 the rows (C++ strings, 0x20 bytes, from +8 to +0x10), +0x24 how far it is
    // scrolled (0 at the top, then negative), +0x38 a row's height, +0x10 the frame with its height at +0x2C.
    private sealed class View { public int First, Last; }
    private static readonly ConcurrentDictionary<long, View> Views = new();
    private static void Scroll(IntPtr l)
    {
        string cls = World.ClassNameOf(*(IntPtr*)l);
        if (cls.StartsWith("ccBookDetailWnd", StringComparison.Ordinal) && !(*(float*)(l + 0x70) > 0)) return;
        long inner = *(long*)(l + 8), frame = *(long*)(l + 0x10); float row = *(float*)(l + 0x38), off = *(float*)(l + 0x24);
        if (inner == 0 || !Focus.Read(inner + 8, out long begin) || !Focus.Read(inner + 0x10, out long end) || !Focus.Read(frame + 0x2C, out float height) || !(row > 1) || !(height > 0)) return;
        long n = (end - begin) / 0x20; if (begin == 0 || n is <= 0 or > 2000) return;
        int first = Math.Clamp((int)MathF.Round(-off / row), 0, (int)n - 1), last = Math.Clamp(first + Math.Max(1, (int)(height / row + 0.1f)) - 1, first, (int)n - 1);
        string Row(int i) => Focus.Str(begin + 0x20L * i, out string t) && t.Length > 0 ? t + Amount(l, cls, i) : "";
        string top = Row(0) + Row((int)n - 1);
        bool changed = Focus.Changed((long)l, Focus.Hash(top) * 31 + n, out _);
        var v = Views.GetOrAdd((long)l, _ => new View());
        if (changed)
        {
            v.First = first; v.Last = last; if (Views.Count > 100) Views.Clear();
            var rows = Enumerable.Range(first, last - first + 1).Select(Row).Where(x => x.Length > 0).ToList();
            foreach (var r in rows) Muted.Enqueue(r);
            if (rows.Count > 0) Focus.Post(new FocusLine { Kind = "scroll", Owner = (long)l, Name = string.Join(". ", rows), Value = n > last - first + 1 ? $"{n} lines" : "" });
            return;
        }
        // One line further up or down: the line that came into view.
        int show = last > v.Last ? last : first < v.First ? first : -1;
        v.First = first; v.Last = last;
        if (show < 0) return;
        string text = Row(show); if (text.Length == 0) return;
        Muted.Enqueue(text);
        Focus.Post(new FocusLine { Kind = "scroll", Owner = (long)l, Name = text, At = show + 1, Of = (int)n, Moved = true });
    }
    public static readonly ConcurrentQueue<string> Muted = new();   // rows also drawn, already said
    private static string Amount(IntPtr l, string cls, int i)
    {
        if (!_vol1) return "";
        switch (cls)
        {
            case "NumScrollMenuList" or "PkHuntingList":
                long at = *(long*)(l + 0x50), end = *(long*)(l + 0x58), n = (end - at) / 4; bool any = false;
                for (int k = 0; k < n && k < 2000 && !any; k++) any = Focus.Read(at + 4L * k, out int x) && x != 0;   // all 0: not a list of counts
                return any && i < n && Focus.Read(at + 4L * i, out int v) ? $", {v}" : "";
            case "ArenaRankingListWnd": return i < 16 ? $", {*(int*)(l + 0xD8 + 4 * i)} points" : "";
            case "GuildShopSellList":
                long rec = *(long*)(l + 0x70) + 0x18L * i;
                return rec < *(long*)(l + 0x78) && Focus.Read(rec + 0x10, out short sold) && Focus.Read(rec + 0x14, out int price) ? $", {sold} sold, {price} GP" : "";
            default: return "";
        }
    }

    // Campaign record, page 4 (CamRecord4, 0x274430 each frame): +0x28 is 1 when open, +0x230 is 0 in its menu, which is at +0xA8.
    private static void CampaignRecord(IntPtr o)
    {
        long menu = *(long*)(o + 0xA8);
        if (*(int*)(o + 0x28) == 1 && *(int*)(o + 0x230) == 0 && menu != 0) Focus.Picker((IntPtr)menu);
    }

    // Record book 2 (0x606D70(window, page)): the labels are the same on every page and only the values change. +0x128 the values.
    private static void RecordPage(IntPtr w, int page)
    {
        long begin = *(long*)(w + 0x28), n = (*(long*)(w + 0x30) - begin) / 0x28, vals = *(long*)(w + 0x128), have = (*(long*)(w + 0x130) - vals) / 4;
        if (begin == 0 || n is <= 0 or > 100) return;
        var say = new List<string>();
        for (int i = 0; i < n; i++) if (Focus.Str(begin + 0x28 * i, out string t) && t.Length > 0) say.Add(i < have && Focus.Read(vals + 4L * i, out int v) ? $"{t} {v}" : t);
        if (say.Count > 0) Events.Enqueue(new($"Page {page + 1}. " + string.Join(". ", say), true));
    }

    // An item's details (ItemInfoMan, 0x1083A0 each frame), Triangle on equipment: +0xCA0 which of three ability slots. The help bar says what is in it.
    private static void Details(IntPtr p)
    {
        if (*(int*)(p + 0x68) != 1 || *(int*)(p + 0x5C8) != 1 || *(int*)(p + 0xDF8) != 1 || *(int*)(p + 0x1000) != 0) return;
        int cur = *(int*)(p + 0xCA0); long rec = *(long*)(p + 0x710);
        if (cur is < 0 or > 2 || !Focus.Changed((long)p, rec * 4 + cur, out bool moved)) return;
        Focus.Post(new FocusLine { Kind = "slot", Owner = (long)p, Name = $"slot {cur + 1}", Moved = moved });
    }

    // A question on the PC's desktop: +0x1B is not 0 while open, +0x20 what kind, +0x1E the cursor, +0x22 the message, +0x228 and +0x230 the answers.
    // Side by side the left answer is cursor 1; one below the other the message's own place holds the first answer.
    private static void DesktopQuestion()
    {
        if (!Focus.Read(_desk, out long b) || !Focus.Read(b + 0x1B, out byte open) || open == 0) return;
        if (!Focus.Read(b + 0x20, out short kind) || !Focus.Read(b + 0x1E, out short cur) || kind is not (3 or 4 or 5 or 6 or 0xC)) return;
        string first = Focus.Text(b + 0x22), left = Focus.Read(b + 0x228, out long l) ? Focus.Text(l) : "", right = Focus.Read(b + 0x230, out long r) ? Focus.Text(r) : "";
        bool side = kind is 3 or 4 or 0xC;
        var names = side ? new[] { left, right } : new[] { first, left, right };
        int at = side ? cur == 1 ? 0 : cur == 0 ? 1 : -1 : cur;
        if (at < 0 || at >= names.Length || names[at].Length == 0) return;
        if (!Focus.Changed(b, Focus.Hash(first) * 31 + cur, out bool moved)) return;
        Focus.Post(new FocusLine { Kind = "yesno", Owner = b, Context = side && !moved ? first : "", Name = names[at], At = at + 1, Of = names.Count(x => x.Length > 0), Moved = moved });
    }
}

// What a list shows beside a row's name (Volume 1): prices, how many, marks drawn as pictures.
internal static unsafe class Beside
{
    // Which list of two has the cursor is bit 1 of the byte at +0x10C: the storage and the shop's stock beside your own items
    // (0x532300(menu, _) changes side: +0x428 which, their lists at +0x68), and the two offers of a trade.
    private static readonly ConcurrentDictionary<long, bool> Sides = new();
    public static bool Aside(IntPtr w, string cls) =>
        (cls is "WareHouseListWnd" or "GuildShopListWnd" or "TradeIconListWnd" || (cls == "ItemListWnd" && Sides.ContainsKey((long)w))) && (*(byte*)(w + 0x10C) & 2) == 0;
    public static void Side(IntPtr menu)
    {
        int side = *(int*)(menu + 0x428); if (side is not (0 or 1)) return;
        if (Sides.Count > 20) Sides.Clear();
        long mine = *(long*)(menu + 0x68), list = *(long*)(menu + 0x68 + 8 * side); if (mine != 0) Sides[mine] = true;
        if (list == 0 || !Focus.Row((IntPtr)list, out string text, out long cur, out long n, out _) || text.Length == 0) return;
        Focus.Post(new FocusLine { Kind = "list", Owner = list, Context = side == 0 ? "Your items" : *(int*)(menu + 0x42C) == 1 ? "Guild shop" : "Storage", Name = text,
            Value = Row((IntPtr)list, World.ClassNameOf(*(IntPtr*)list), cur), At = (int)cur + 1, Of = (int)n, Moved = true });
    }

    public static string SlotKind(IntPtr w, long cur) =>
        Focus.Read(*(long*)(w + 0x128) + 0x10 * cur, out int kind) ? kind switch { 0 => "weapon", 1 => "armour", 2 => "accessory", _ => "" } : "";

    public static string Row(IntPtr w, string cls, long cur)
    {
        switch (cls)
        {
            case "ShopListWnd":
                return !Focus.Read(*(long*)(w + 0x200) + 4 * cur, out int price) ? "" : price < 0 ? "can't be sold" : $"{price} GP";
            case "ExtensionListWnd" or "TrainExtListWnd":
                return Focus.Read(*(long*)(w + 0x170) + cur, out byte bought) && bought != 0 ? "already bought" : Focus.Read(*(long*)(w + 0x140) + 4 * cur, out int cost) && cost >= 0 ? $"{cost} GP" : "";
            case "ccNamePriceListWnd":
                long part = *(long*)(w + 0x128) + 0xC * cur;
                return !Focus.Read(part + 4, out int cost2) ? "" : (cost2 >= 0 ? $"{cost2} GP" : "") + (Focus.Read(part + 8, out byte owned) && owned != 0 ? ", already bought" : "");
            // Only consumables come in numbers (item types 3 and 4).
            case "ItemListWnd" or "WareHouseListWnd" or "GuildShopListWnd":
                return Focus.Read(*(long*)(w + 0x128) + 0x10 * cur, out int type) && type is 3 or 4 && Focus.Read(*(long*)(w + 0x1F8) + 2 * cur, out short held) && held is > 0 and < 1000
                    ? cls switch { "ItemListWnd" => $"{held} held", "WareHouseListWnd" => $"{held} stored", _ => $"{held} in stock" } : "";
            case "TradeListWnd":
                return *(int*)(w + 0x3C4) == 0 && Focus.Read(*(long*)(w + 0x1F8) + 2 * cur, out short has) && has is > 0 and < 1000 ? $"{has} held" : "";
            case "QuestListWnd": return Focus.Read(*(long*)(w + 0x170) + cur, out byte done) && done != 0 ? "cleared" : "";
            case "ccAvaTrainListWnd": return Focus.Read(*(long*)(w + 0x128) + 8 * cur + 4, out byte cleared) && cleared != 0 ? "cleared" : "";
            case "QuestScpNameList": return *(short*)(w + 0x148 + 2 * cur) switch { 1 => "not available", 2 => "in your party", _ => "" };
            case "ccBikePartsCategoryListWnd": return cur switch { 0 => "engine", 1 => "cowl", 2 => "muffler", 3 => "tyres", _ => "" };
            default: return "";
        }
    }
}
