// .hack//N.S.: what the cursor is on, read from the game's own menu objects.
// Each screen's update function is hooked. It is called with the menu object, so after the original has run the cursor,
// the number of rows and the row under the cursor are read from it, and a line is posted only when they change. Nothing
// here looks at how text is drawn: which item is chosen decides its colour, not the other way round.
// Offsets are from the start of each DLL as installed on 2026-12-25 and are only for finding the function again;
// the code finds it by pattern. A value out of range is logged and nothing is said: silence is better than a wrong name.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

// One cursor position. Texts are as the game holds them; keys are looked up when it is spoken.
internal sealed class FocusLine
{
    public string Kind = "", Context = "", Name = "", Value = "", Help = "";
    public string? NameKey;
    public string? ContextKey;    // the same for Context
    public string? LateKey;       // names the item when its help line doesn't come
    public int At, Of;            // place in the list, from 1; 0 when the game has no list
    public bool Moved;            // the player moved: cut off older speech. False when a menu has just opened
    public bool NameFromHelp;     // the item is a picture or known only by its help line, which is spoken instead
    public bool AsksFirst;        // the help bar's line is the question, and comes a moment later: wait for it and say it first
    public long Owner;            // the menu object
    public long When = Environment.TickCount64;
}

internal static unsafe class Focus
{
    [Function(CallingConventions.Microsoft)] private delegate long ObjFn(IntPtr self);
    [Function(CallingConventions.Microsoft)] private delegate long ObjIntFn(IntPtr self, int arg);
    private static readonly List<object> Keep = new();
    private static readonly ConcurrentQueue<FocusLine> Lines = new();
    private static readonly AutoResetEvent Posted = new(false);
    private static long _mod;

    // ---- posting and taking -----------------------------------------------------------------------------------

    public static void Post(FocusLine l) { Lines.Enqueue(l); Posted.Set(); }
    public static void Post(string kind, string name, int at, int of, bool moved) => Post(new FocusLine { Kind = kind, Name = name, At = at, Of = of, Moved = moved });

    // The mod's thread rests here between pumps, and wakes as soon as a cursor moves.
    public static void Rest(int ms) => Posted.WaitOne(ms);
    public static void Wake() => Posted.Set();

    // A help line is set a frame or two after the cursor moves; 60 ms lets both go into one line of speech.
    public static void Settle()
    {
        if (!Lines.TryPeek(out _)) return;
        long newest = Lines.Max(l => l.When), left = 60 - (Environment.TickCount64 - newest);
        if (left > 0) Thread.Sleep((int)left);
    }

    // The newest move, and menus that opened since the last pump. A list that another reader speaks for is left out.
    public static (FocusLine? Moved, List<FocusLine> Opened) Take()
    {
        FocusLine? moved = null, member = null; var opened = new List<FocusLine>();
        while (Lines.TryDequeue(out var l))
        {
            if (l.Kind == "list" && Owned.TryGetValue(l.Owner, out long until) && l.When <= until) continue;
            if (l.Kind == "member") { member = l; continue; }
            if (l.Moved) { moved = l; opened.Clear(); }
            else if (moved == null) { opened.RemoveAll(o => o.Kind == l.Kind); opened.Add(l); }
            else if (l.Kind != moved.Kind) opened.Add(l);
        }
        // Another member's page: their name goes in front of the row the cursor is on, in the same line.
        if (member != null)
        {
            var row = moved ?? opened.LastOrDefault(o => o.Kind == "list");
            if (row is { Kind: "list" }) { row.ContextKey = member.NameKey; row.Context = member.Value; }
            else if (moved == null) { if (member.Moved) moved = member; else opened.Add(member); }
        }
        return (moved, opened);
    }

    // ---- reading ----------------------------------------------------------------------------------------------

    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte* to, IntPtr size, out IntPtr read);
    // Text through a pointer that might not be one: this read fails quietly where a plain read would end the game.
    internal static string Text(long p, int most = 512)
    {
        most = Math.Clamp(most, 32, 4096);
        if (p < 0x10000 || p > 0x7FFFFFFEFFFF) return "";
        byte* b = stackalloc byte[most];
        int n = most;
        while (n >= 32) { if (ReadProcessMemory((IntPtr)(-1), (IntPtr)p, b, (IntPtr)n, out _)) break; n /= 2; }
        if (n < 32) return "";
        int len = 0; while (len < n && b[len] != 0) len++;
        while (len == n && len > 0 && (b[len - 1] & 0x80) != 0) len--;   // don't end inside a letter
        return Encoding.UTF8.GetString(b, len);
    }
    internal static bool Read<T>(long p, out T v) where T : unmanaged
    {
        T t = default; v = default;
        if (p < 0x10000 || !ReadProcessMemory((IntPtr)(-1), (IntPtr)p, (byte*)&t, (IntPtr)sizeof(T), out _)) return false;
        v = t; return true;
    }

    // What was last posted for each object, and when it was last updated: a gap means the menu was closed.
    private sealed class State { public long Sig, Seen; }
    private static readonly ConcurrentDictionary<long, State> Last = new();
    // True when the object's cursor or row changed. moved: it was already open.
    internal static bool Changed(long obj, long sig, out bool moved)
    {
        long now = Environment.TickCount64;
        var s = Last.GetOrAdd(obj, _ => new State { Sig = long.MinValue });
        moved = now - s.Seen < 500;
        bool c = !moved || s.Sig != sig;
        s.Seen = now; s.Sig = sig;
        if (Last.Count > 400) foreach (var k in Last.Where(e => now - e.Value.Seen > 10000).Select(e => e.Key).ToList()) Last.TryRemove(k, out _);
        return c;
    }
    private static readonly ConcurrentDictionary<string, bool> Odd = new();
    internal static void Doubt(string what) { if (Odd.TryAdd(what, true)) Logger.Info("Focus", "not spoken: " + what); }

    // ---- installing -------------------------------------------------------------------------------------------

    internal static short[] P(string s) => s.Split(' ').Select(x => x == "??" ? (short)-1 : Convert.ToInt16(x, 16)).ToArray();

    internal static long Locate(string file, IntPtr module, string name, string pattern)
    {
        long a = GameText.FindIn(module, P(pattern));
        Logger.Info("Focus", $"{name} in {file}: {(a == 0 ? "not found" : $"0x{a - (long)module:X}")}");
        return a;
    }

    // Runs the game's function, then the reader. An error in the reader is logged once and never reaches the game.
    internal static void Hook(string file, IntPtr module, string name, string pattern, Action<IntPtr> read, Action? before = null)
    {
        long a = Locate(file, module, name, pattern);
        if (a == 0) return;
        IHook<ObjFn>? h = null;
        ObjFn f = o =>
        {
            before?.Invoke();
            long r = h!.OriginalFunction(o);
            try { read(o); } catch (Exception e) { Doubt($"{name}: {e.Message}"); }
            return r;
        };
        h = Program.Hooks!.CreateHook(f, a).Activate(); Keep.Add(f); Keep.Add(h);
    }
    internal static void Hook2(string file, IntPtr module, string name, string pattern, Action<IntPtr, int> read)
    {
        long a = Locate(file, module, name, pattern);
        if (a == 0) return;
        IHook<ObjIntFn>? h = null;
        ObjIntFn f = (o, i) => { long r = h!.OriginalFunction(o, i); try { read(o, i); } catch (Exception e) { Doubt($"{name}: {e.Message}"); } return r; };
        h = Program.Hooks!.CreateHook(f, a).Activate(); Keep.Add(f); Keep.Add(h);
    }

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        _mod = (long)module;
        if (file.Contains("title", StringComparison.OrdinalIgnoreCase) || file.Contains("terminal", StringComparison.OrdinalIgnoreCase))
        {
            _page = 0; _exactTitle = false;
            Hook2(file, module, "title menus", "48 89 5C 24 18 55 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 D9 48 81 EC B0 00 00 00 48 8B 81 E0 00 00 00", TitleMenu);
            Hook(file, module, "yes/no box", "40 53 48 83 EC 40 83 79 10 02 48 8B D9 0F 85 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ??", SelectBox);
            if (file.Contains("title", StringComparison.OrdinalIgnoreCase))
            {
                // Two screens built alike: loading a save of the volume (page 6) and, for a new game, one of the volume before (page 0x33).
                // Both start by reading the number of the page, "mov ecx, [page]" and "movsxd rcx, [page]".
                string load = "48 8B C4 56 57 41 54 41 56 41 57 48 81 EC C0 00 00 00 48 C7 44 24 60 FE FF FF FF 48 89 58 08 48 89 68 18 48 8B F1 8B 0D";
                long p1 = Locate(file, module, "load screen", load);
                if (p1 != 0) { _loadPage = p1 + 0x2C + *(int*)(p1 + 0x28); Hook(file, module, "load screen", load, LoadScreen); }
                Hook(file, module, "load screen, volume before", "48 8B C4 57 41 54 41 55 41 56 41 57 48 81 EC 80 00 00 00 48 C7 40 B8 FE FF FF FF 48 89 58 08 48 89 68 18 48 89 70 20 0F 29 70 C8", LoadScreen);
            }
            long at = Locate(file, module, "options page", "8B 15 ?? ?? ?? ?? 4C 8B BC 24 10 01 00 00 8D 42 FC 83 F8 17 0F 87");
            byte* c = (byte*)at;
            // "mov edx, [page]" starts the pattern; 0x35 on, "movsx rax, byte [rax+r12+cursors]" holds the cursors' offset.
            if (at != 0 && c[0x35] == 0x4A && c[0x36] == 0x0F && c[0x37] == 0xBE)
            {
                _page = at + 6 + *(int*)(c + 2); _cursors = _mod + *(int*)(c + 0x3A);
                _exactTitle = _page - _mod == 0x7FB964;
                Hook(file, module, "options", "4C 8B DC 49 89 5B 10 49 89 6B 18 56 57 41 56 48 81 EC E0 01 00 00 41 0F 29 73 D8", Options);
            }
            return;
        }
        // Volumes 1 to 4. The functions were compared across the four DLLs: the fields used here are the same in all.
        Hook(file, module, "lists", "40 56 48 83 EC 20 48 83 B9 18 01 00 00 00 48 8B F1 0F 84 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 89 5C 24 30", List);
        Hook(file, module, "party", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B 05 ?? ?? ?? ?? 48 8B F1 48 85 C0 74 ?? 66 90", Party);
        Hook(file, module, "wheel menus", "40 57 48 83 EC 40 0F B6 81 FD 00 00 00 48 8B F9 84 C0 0F 84 ?? ?? ?? ??", Wheel);
        Hook(file, module, "game options", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 70 48 8B F1 0F 29 74 24 60 48 8B 0D ?? ?? ?? ??", GameOptions);
        Hook(file, module, "data manager yes/no", "40 55 53 57 41 57 48 8D AC 24 58 FF FF FF 48 81 EC A8 01 00 00 48 8B 05 ?? ?? ?? ??", SaveYesNo);
        Hook(file, module, "memory card yes/no", "4C 8B DC 55 57 49 8D 6B 88 48 81 EC 68 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 40 F3 0F 10 89 1C 08 00 00", SaveYesNo);
        Hook(file, module, "save screen", file.Contains("vol1", StringComparison.OrdinalIgnoreCase)
            ? "40 55 56 41 56 48 8D 6C 24 80 48 81 EC 80 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 40 48 8B F1 E8 ?? ?? ?? ?? F3 0F 10 8E 1C 08 00 00"
            : "4C 8B DC 55 56 49 8D AB 58 FF FF FF 48 81 EC 98 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 40 F3 0F 10 89 1C 08 00 00", SaveYesNo);
        Hook(file, module, "turning lists", "48 89 5C 24 18 48 89 74 24 20 57 41 56 41 57 48 81 EC 80 00 00 00", Turning);
        Hook(file, module, "amount up", "40 53 48 83 EC 40 4C 8B 41 10 B3 01 BA 01 00 00 00 41 8B 40 0C 45 8B 48 10 FF C8 85 C0 7E ?? 90 8D 14 92 03 D2 48 83 E8 01 75 ?? 41 01 50 10", Amount);
        Hook(file, module, "amount down", "40 53 48 83 EC 40 4C 8B 41 10 B3 01 BA 01 00 00 00 41 8B 40 0C 45 8B 48 10 FF C8 85 C0 7E ?? 90 8D 14 92 03 D2 48 83 E8 01 75 ?? 41 29 50 10", Amount);
        Hook(file, module, "amount, higher digit", "40 53 48 83 EC 40 48 8B 41 10 48 8B D9 44 8B 48 10 FF 40 0C", Amount);
        Hook(file, module, "amount, lower digit", "40 53 48 83 EC 40 48 8B 41 10 48 8B D9 44 8B 48 10 FF 48 0C", Amount);
        ReadsAmounts = true;
        // The same screens in every volume, but compiled differently in each, so each has its own pattern.
        if (Layout.Of(file) == null || !Layout.Known) return;
        _vol1 = file.Contains("vol1", StringComparison.OrdinalIgnoreCase); _party = 0;
        if (_vol1)
        {
            long g = Locate(file, module, "party members", "48 8B 05 ?? ?? ?? ?? 48 63 CA 48 8B 74 C8 68");
            if (g != 0) _party = g + 7 + *(int*)(g + 3);
        }
        else _party = module.ToInt64() + Layout.Now.Party;
        if (_party != 0)
        {
            Hook2(file, module, "item target", "85 D2 0F 85 ?? ?? ?? ?? 41 56 48 83 EC 30 FF 81 ?? 00 00 00 4C 8B F1 F6 41 10 40", ItemTarget);
            Hook2(file, module, "whose items", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B E9 85 D2", WhoseItems);
        }
        int volume = Layout.Now.Volume;
        _skillKeys = 0;
        if (_vol1)
        {
            // Turns a skill's id into its text: "mov rbx, [keys]" is 0x1D bytes in.
            long t = Locate(file, module, "skill names", "40 55 57 48 83 EC 28 48 63 EA 48 8B F9 C6 01 00 85 D2 0F 88 ?? ?? ?? ?? 48 89 5C 24 40 48 8B 1D");
            if (t != 0) _skillKeys = t + 0x24 + *(int*)(t + 0x20);
        }
        if (_vol1)
        {
            // The screens that turn to another member with L and R, each with that member's place in the party.
            Hook(file, module, "equipment", "48 89 5C 24 18 55 57 41 56 48 83 EC 20 48 8B E9 45 33 F6 8B 49 18", w => { SlotList((long)w + 0xA8, true); MemberPage(w, 0x98); });
            Hook(file, module, "customize", "48 89 6C 24 18 56 48 83 EC 20 48 8B F1 33 ED 8B 49 18 85 C9", w => { SlotList(*(long*)(w + 0x90)); MemberPage(w, 0x294); AbilitySlot(w); });
            Hook(file, module, "equipment training", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B F1 33 ED 8B 49 18", w => { SlotList(*(long*)(w + 0x70)); MemberPage(w, 0xAC); });
            Hook(file, module, "status", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 30 F7 41 18 FD FF FF FF", Status);
        }
        Hook(file, module, "skills", "40 57 48 83 EC 20 8B 41 18 48 8B F9 83 F8 03 75 ?? B8 FE FF FF FF", Skills);
        Hook2(file, module, "tactics", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B F1 85 D2 0F 85 ?? ?? ?? ?? " + volume switch
        {
            1 => "8B 05 ?? ?? ?? ?? A8 02 74 ?? 48 8D 05 25 FD FF FF 48 89 81 90 00 00 00",
            2 => "8B 05 ?? ?? ?? ?? A8 02 74 ?? 48 8D 05 75 FD FF FF",
            _ => "48 8B 05 ?? ?? ?? ?? 48 85 C0 74 ?? 48 83 C0 20 8B 00 A8 02 74 ?? 48 8D 05 69 FD FF FF"
        }, Tactics);
        Hook(file, module, "skill trigger", volume switch
        {
            1 => "40 56 48 81 EC 30 04 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 20 04 00 00",
            2 => "40 53 56 41 55 41 56 48 81 EC 38 04 00 00 48 8B 05 ?? ?? ?? ??",
            3 => "40 53 48 81 EC 40 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 20 01 00 00",
            _ => "40 53 48 81 EC 30 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 20 01 00 00 48 89 B4 24 48 01 00 00"
        }, SkillTrigger, () => _skill = -1);
        // Called by the skill trigger's update with the id of the skill to describe; not called for an empty button.
        // Volumes 3 and 4 pass the place to write the text first, and the id second.
        if (volume >= 3) Hook2(file, module, "skill description", "40 57 41 55 48 83 EC 38 4C 63 EA 48 8B F9 C6 01 00 85 D2 0F 88", (_, id) => _skill = id);
        else Hook2(file, module, "skill description", volume == 1 ? "40 55 41 57 48 81 EC 48 02 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 20 02 00 00"
            : "40 57 41 57 48 81 EC 48 02 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4", (o, _) => _skill = (int)(long)o);
    }

    // ---- title and Terminal Disc ------------------------------------------------------------------------------

    // Title 0x12F360 and 0x12FED0 (menu), each frame. +0x14F0 the window: +8 is 4 and +0xC is 2 while a file can be chosen, +0x18 the cursor
    // (0 to 15), from +0x34 the files, 0x30 bytes each: +0 used, +4 time played in 1/60 s, +8 year, +0xC month, +0xD day, +0x18 level.
    // +0xFF8 is the text at the bottom: the file's chapter, that the volume is finished, or "No Data".
    private static long _loadPage; public static long LoadAt;
    private static void LoadScreen(IntPtr m)
    {
        LoadAt = Environment.TickCount64;
        if (!Read(_loadPage, out int page) || page is not (6 or 0x33)) return;
        long w = *(long*)(m + 0x14F0);
        if (!Read(w + 8, out int state) || state != 4 || !Read(w + 0xC, out int step) || step != 2 || !Read(w + 0x18, out int cur)) return;
        if (cur is < 0 or > 15) { Doubt($"load screen, cursor {cur}"); return; }
        long rec = w + 0x34 + 0x30 * cur; bool used = *(byte*)rec != 0;
        string name = Text(*(long*)(m + 0xFF8));
        if (name.Length == 0 || !Changed(w, Hash(name) * 31 + cur, out bool moved)) return;
        string value = "";
        if (used)
        {
            int time = *(int*)(rec + 4), month = *(byte*)(rec + 0xC), day = *(byte*)(rec + 0xD), level = *(int*)(rec + 0x18), hours = time / 216000, minutes = time / 3600 % 60;
            if (level is > 0 and < 1000) value = $"level {level}";
            if (month is >= 1 and <= 12 && day is >= 1 and <= 31) value += $", {month}/{day}/{*(int*)(rec + 8) % 100:00}";
            if (time >= 0) value += ", played " + (hours > 0 ? $"{hours} {(hours == 1 ? "hour" : "hours")} " : "") + $"{minutes} {(minutes == 1 ? "minute" : "minutes")}";
        }
        Post(new FocusLine { Kind = "title", Owner = w, ContextKey = moved ? null : "MTITLE_DATALOAD", Name = $"File {cur + 1}, {name}", Value = value.TrimStart(',', ' '), At = cur + 1, Of = 16, Moved = moved });
    }

    // Title 0x1230F0(menu, cursor): main title, volume menu and New Game are one object. +0 the screen, +8 not 0 while
    // changing, +0xC the cursor, +0xE0 the rows (0xB8 bytes each), +0x320 pointers to the rows shown, up to an empty one.
    private static void TitleMenu(IntPtr m, int _)
    {
        int screen = *(int*)m, cur = *(int*)(m + 0xC);
        if (*(byte*)(m + 8) != 0 || cur < 0 || screen is < 1 or > 3) return;
        int of = screen == 1 ? 6 : 3; string? key = null;
        if (screen == 3)
        {
            long* rows = (long*)(m + 0x320);
            for (of = 0; of < 8 && rows[of] != 0; of++) { }
            if (cur >= of) return;
            long n = (rows[cur] - *(long*)(m + 0xE0)) / 0xB8 - 0x28;
            if (n is < 0 or > 9) { Doubt($"New Game row {n}"); return; }
            key = $"title_newgame_{n:000}";
        }
        if (cur >= of) { Doubt($"title screen {screen}, cursor {cur}"); return; }
        if (!Changed((long)m, screen * 100 + cur, out bool moved)) return;
        moved &= screen == _titleScreen; _titleScreen = screen;
        // The items of the first two screens are pictures: their help line ("Play Vol. 1 Rebirth.") tells them apart.
        Post(new FocusLine { Kind = "title", Owner = (long)m, NameKey = key, NameFromHelp = key == null, At = cur + 1, Of = of, Moved = moved });
    }
    private static int _titleScreen;

    // ccSelectBox (title 0xBBF10): +0x10 is 2 while open, +0x1BC the cursor (0 Yes, 1 No), texts at +0x78, +0x1E8, +0x1F0.
    public static long SelectBoxAt;
    private static void SelectBox(IntPtr b)
    {
        if (*(int*)(b + 0x10) != 2) return;
        SelectBoxAt = Environment.TickCount64;
        int cur = *(int*)(b + 0x1BC);
        if (cur is not (0 or 1)) { Doubt($"yes/no cursor {cur}"); return; }
        if (!Changed((long)b, cur, out bool moved)) return;
        Post(new FocusLine { Kind = "yesno", Owner = (long)b, Context = moved ? "" : Text(*(long*)(b + 0x78)), Name = Text(*(long*)(b + (cur == 0 ? 0x1E8 : 0x1F0))), At = cur + 1, Of = 2, Moved = moved });
    }

    // The options pages share one page number and a cursor (a signed byte) for each page; the pages' row counts are 0x28 below.
    private static long _page, _cursors; private static bool _exactTitle; private static int _optPage; private static long _optValue;
    private static readonly Dictionary<int, string> OptionId = new() { [6] = "MTITLE_OPTGAME", [9] = "MTITLE_OPTDISPLAY", [12] = "MTITLE_OPTSOUND", [15] = "title_option_003", [18] = "title_option_steam_000" };
    private static readonly Dictionary<int, string[]> OptionRows = new()
    {
        [0x08] = new[] { "MTITLE_OPTG_VIBRATE", "MTITLE_OPTG_CAMERA", "MTITLE_OPTG_CURSOR" },
        [0x0E] = new[] { "title_option_sound_004", "title_option_sound_005", "title_option_sound_006", "title_option_sound_007" },
        [0x11] = new[] { "title_option_language_000" },
        [0x14] = new[] { "control_setting_000", "graphic_options_000" },
        // Resolution, Display Mode, Gamma Correction, Vertical Synchronization, Anti-Aliasing, Shadows, Texture Filtering
        [0x17] = new[] { "graphic_options_001", "graphic_options_021", "graphic_options_004", "graphic_options_003", "graphic_options_011", "graphic_options_012", "graphic_options_014" },
    };
    private static void Options(IntPtr o)
    {
        int page = *(int*)_page;
        if (page is < 4 or > 0x1E) return;
        int cur = *(sbyte*)(_cursors + page), of = *(sbyte*)(_cursors - 0x28 + page);
        if (cur < 0) return;
        string name = "", value = ""; string? key = null; long val = 0;
        if (page == 4)
        {
            int id = cur < 6 ? *(int*)(o + 0x3C + 4 * cur) : 0;
            if (!OptionId.TryGetValue(id, out key)) { if (id != 0) Doubt($"options list id {id}"); return; }
        }
        else if (OptionRows.TryGetValue(page, out var rows))
        {
            if (cur >= rows.Length) { Doubt($"options page {page:X}, cursor {cur}"); return; }
            key = rows[cur]; of = rows.Length;
            // The rows' values (0x18 bytes each: value, how many choices, their names). Addresses are for this title build.
            long rec = !_exactTitle ? 0 : page switch { 0x08 => 0x2CD3F0, 0x0E => 0x2CD390, 0x11 => 0x2CD370, 0x17 => 0x2CD2B0, _ => 0 };
            if (rec != 0)
            {
                long r = _mod + rec + 0x18 * (page == 0x17 && cur >= 4 ? cur + 1 : cur), names = *(long*)(r + 0x10);   // Graphics' fifth row is a heading
                if (Read(*(long*)r, out sbyte v))
                {
                    val = v + 1;
                    if (names == 0) value = (page == 0x17 ? v - 10 : v).ToString();   // Gamma is shown from -10 to 10
                    else if (v >= 0 && v <= *(int*)(r + 8) && Read(names + 8L * v, out long t)) value = Text(t);
                }
            }
        }
        else if (page == 0x1A && _exactTitle)
        {
            // Control Settings: the game writes each row, action and key, into its own 0x100 bytes.
            if (cur < 20) name = Text(_page + 0x12C + cur * 0x100); else key = "control_setting_055";
        }
        else return;   // Adjust Display, and questions (YesNo in GameText)
        bool same = Changed(_page, page * 1000L + cur, out bool moved);
        if (!same && val == _optValue) return;
        bool onlyValue = !same && page == _optPage;
        moved &= page == _optPage; _optPage = page; _optValue = val;
        if (onlyValue) { if (value.Length > 0) Post(new FocusLine { Kind = "options", Owner = _page, Name = value, Moved = true }); return; }
        Post(new FocusLine { Kind = "options", Owner = _page, NameKey = key, Name = name, Value = value, At = cur + 1, Of = of, Moved = moved });
    }

    // ---- Volumes 1 to 4 ---------------------------------------------------------------------------------------

    // ListWnd (0x10A1E0 in Volume 1), the window behind 28 screens: items, equipment, shops, trades, quests, books, saves
    // and more all pass through this update. +0x28 to +0x30 the rows (0x28 bytes, each starting with a C++ string),
    // +0x7C columns, +0x94 and +0x9C the cursor's row and column, +0xB4 how solid it is drawn (0 is hidden).
    private static readonly ConcurrentDictionary<long, long> Owned = new();   // lists another reader speaks for, and until when
    // The row under a list's cursor: its text, place and count. False when the list is hidden, empty or out of range.
    internal static bool Row(IntPtr w, out string text, out long cur, out long n, out long sig)
    {
        text = ""; cur = 0; sig = 0;
        long begin = *(long*)(w + 0x28); n = (*(long*)(w + 0x30) - begin) / 0x28;
        if (*(long*)(w + 0x118) == 0 || begin == 0 || n is <= 0 or > 2000 || *(uint*)(w + 0xB4) < 0x40) return false;
        cur = (long)*(int*)(w + 0x94) * *(int*)(w + 0x7C) + *(int*)(w + 0x9C);
        if (cur < 0 || cur >= n || !Str(begin + cur * 0x28, out text)) return false;
        // The row's text is part of the signature: another tab can put another item under the same cursor.
        sig = Hash(text) * 31 + cur;
        return true;
    }
    // A C++ string: +0x10 how long, +0x18 how much room; above 15 the letters are elsewhere and it starts with their address.
    internal static bool Str(long at, out string text)
    {
        text = "";
        if (!Read(at + 0x10, out long len) || !Read(at + 0x18, out long cap) || len is < 0 or > 1000 || cap < 15) return false;
        if (len == 0) return true;
        long t = at; if (cap > 15 && !Read(at, out t)) return false;
        text = Text(t); return true;
    }
    internal static long Hash(string t) { long h = 1469598103934665603; foreach (char c in t) h = (h ^ c) * 1099511628211; return h; }
    // The lists of equipment slots: an unused slot is a row without a name. Kinds: its rows are weapon, armour and accessory.
    private static readonly ConcurrentDictionary<long, (long Until, bool Kinds)> Slots = new();
    private static void SlotList(long list, bool kinds = false) { if (list != 0) Slots[list] = (Environment.TickCount64 + 300, kinds); }
    private static void List(IntPtr w)
    {
        if (!Row(w, out string text, out long cur, out long n, out long sig)) return;
        string cls = World.ClassNameOf(*(IntPtr*)w); long t = Environment.TickCount64;
        if (_vol1 && Beside.Aside(w, cls)) return;              // two lists side by side: only the one with the cursor
        bool slots = Slots.TryGetValue((long)w, out var slot) && slot.Until > t;
        if (!Changed((long)w, text.Length == 0 && !slots ? sig + 1 : sig, out bool moved) || (text.Length == 0 && !slots)) return;
        if (Menu.ReadsSaves && cls == "SaveDataList") return;   // Menu reads these with their chapter
        if (cls == "TacticsListWnd" && !moved) return;          // two of these open together: Tactics says which has the cursor
        string value = !_vol1 ? "" : slots && slot.Kinds ? Beside.SlotKind(w, cur) : Beside.Row(w, cls, cur);
        Post(new FocusLine { Kind = "list", Owner = (long)w, Name = text.Length == 0 ? "empty" : text, Value = value, At = (int)cur + 1, Of = (int)n, Moved = moved });
        Logger.Info("Focus", $"{cls} {cur + 1} of {n}{(moved ? "" : " (opened)")}");
    }

    // The turning lists (GyroMenuList, 0x110AF0 each frame): the Memora and the Arena's teams. The items are C++ strings from
    // +8 to +0x10, +0x30 the cursor, +0xE4 is 1 while open.
    private static void Turning(IntPtr m) { if (*(int*)(m + 0xE4) == 1) Picker(m); }
    internal static void Picker(IntPtr m)
    {
        long begin = *(long*)(m + 8), n = (*(long*)(m + 0x10) - begin) / 0x20; int cur = *(int*)(m + 0x30);
        if (begin == 0 || n is <= 0 or > 2000 || cur < 0 || cur >= n || !Str(begin + 0x20L * cur, out string text)) return;
        if (Changed((long)m, Hash(text) * 31 + cur, out bool moved) && text.Length > 0)
            Post(new FocusLine { Kind = "picker", Owner = (long)m, Name = text, At = cur + 1, Of = (int)n, Moved = moved });
    }

    // The Skills screen (ccSkillWnd, 0x625780 each frame): +0x18 is 1 when open, +0x10 has 8 or 0x20 while a skill is being used.
    // +0x8C the member, +0x6C which of three kinds of skill, each a list per member (at +0xC8, +0xB0, +0x98), +0x70 the
    // cursor. A list has how many at +4 and the skills' ids at +0x10. The help bar names the skill and says what it does.
    private static long _skillKeys;
    private static readonly ConcurrentDictionary<long, int> SkillMember = new();
    private static void Skills(IntPtr w)
    {
        if (*(int*)(w + 0x18) != 1) return;
        int using_ = *(byte*)(w + 0x10) & 0x28;
        if (using_ == 8) SayTarget(w, Member(*(int*)(w + 0x8C)));   // choosing who the skill is used on
        if (using_ != 0) return;
        int kind = *(int*)(w + 0x6C), member = *(int*)(w + 0x8C), cur = *(int*)(w + 0x70);
        if (kind is < 0 or > 2 || member is < 0 or > 2) { Doubt($"skill list {kind}, member {member}"); return; }
        long list = *(long*)(w + (kind == 0 ? 0xC8 : kind == 1 ? 0xB0 : 0x98) + 8 * member);
        if (!Read(list + 4, out int n) || n is <= 0 or > 400 || cur < 0 || cur >= n || !Read(list + 0x10, out long ids) || !Read(ids + 4L * cur, out int id)) return;
        if (!Changed((long)w, ((id * 1000L + cur) * 3 + kind) * 3 + member, out bool moved)) return;
        bool who = !moved || !SkillMember.TryGetValue((long)w, out int was) || was != member; SkillMember[(long)w] = member;
        string? late = _skillKeys != 0 && id is >= 0 and < 2000 && Read(_skillKeys, out long keys) && Read(keys + 8L * id, out long k) ? Text(k) : null;
        Post(new FocusLine { Kind = "skill", Owner = (long)w, ContextKey = who ? NameKeyOf(Member(member)) : null, NameFromHelp = true, LateKey = late, At = cur + 1, Of = n, Moved = moved });
    }

    // Tactics (TacticsMenuWnd, 0x6340E0(window, 0) while choosing whose tactics to change): +0x89 which of the two members, +0x88 how
    // many; their panels at +0x78 and their lists at +0x68. A panel knows its member by the number their name goes by.
    private static void Tactics(IntPtr w, int drawing)
    {
        if (drawing != 0) return;
        int n = *(byte*)(w + 0x88), side = *(byte*)(w + 0x89);
        if (n is < 1 or > 2 || side >= n) return;
        long until = Environment.TickCount64 + 100;
        for (int i = 0; i < 2; i++) { long l = *(long*)(w + 0x68 + 8 * i); if (l != 0) Owned[l] = until; }
        long list = *(long*)(w + 0x68 + 8 * side), panel = *(long*)(w + 0x78 + 8 * side);
        if (list == 0 || !Row((IntPtr)list, out string tactic, out _, out _, out long sig)) return;
        if (!Changed((long)w, sig * 2 + side, out bool moved)) return;
        string? who = Read(panel + (_vol1 ? 0x8C : 0xAC), out short id) && id is >= 0 and < 100 ? $"spcName_{id:000}_A" : null;
        Post(new FocusLine { Kind = "tactics", Owner = (long)w, ContextKey = who, Name = tactic, At = side + 1, Of = n, Moved = moved });
    }

    // Choosing how many (NumSelect): each direction has its own function (0x115560 up, 0x1155E0 down, 0x115660 and 0x115710 to the
    // next digit). +0x10 points at five numbers: most, least, how many digits, the digit being changed (from 1) and the amount.
    public static bool ReadsAmounts;
    private static readonly string[] Digit = { "ones", "tens", "hundreds", "thousands", "ten thousands", "hundred thousands", "millions" };
    private static readonly ConcurrentDictionary<long, int> DigitAt = new();
    private static void Amount(IntPtr s)
    {
        long box = *(long*)(s + 0x10);
        if (!Read(box, out int most) || !Read(box + 4, out int least) || !Read(box + 0xC, out int digit) || !Read(box + 0x10, out int amount)) return;
        if (amount < Math.Min(least, most) || amount > Math.Max(least, most) || digit is < 1 or > 7) { Doubt($"amount {amount} of {least} to {most}, digit {digit}"); return; }
        bool other = DigitAt.TryGetValue((long)s, out int was) ? was != digit : digit != 1; DigitAt[(long)s] = digit;
        Post(new FocusLine { Kind = "amount", Owner = (long)s, Context = other ? Digit[digit - 1] : "", Name = amount.ToString(), Moved = true });
    }

    // ccPartyWnd (0x5BD7C0): +0x18 is 1 when ready, +0x68 the details, +0x70 the list, whose rows' states are shorts at +0x148.
    public static long PartyAt;
    private static bool _vol1;
    internal static bool Volume1 => _vol1;
    private static void Party(IntPtr w)
    {
        long list = *(long*)(w + 0x70), info = *(long*)(w + 0x68);
        if (list == 0) return;
        Owned[list] = Environment.TickCount64 + 100; PartyAt = Environment.TickCount64;
        if (*(int*)(w + 0x18) != 1) return;
        long begin = *(long*)(list + 0x28), n = (*(long*)(list + 0x30) - begin) / 0x28;
        int cur = *(int*)(list + 0x94) * *(int*)(list + 0x7C) + *(int*)(list + 0x9C);
        if (n is <= 0 or > 35 || cur < 0 || cur >= n) return;
        int state = *(short*)(list + 0x148 + 2 * cur);
        if (!Changed((long)w, cur * 100 + state, out bool moved)) return;
        byte* row = (byte*)(begin + cur * 0x28);
        string name = Text(*(long*)(row + 0x18) > 15 ? *(long*)row : (long)row), job = "";
        int late = Layout.Now.Volume > 1 ? 8 : 0;   // the panel's texts are 8 bytes further on in Volumes 2 to 4
        if (info != 0) { string full = Text(*(long*)(info + 0xE8 + late)); if (full.Length > 0) name = full; job = Text(*(long*)(info + 0x130 + late)); }
        // 3 starts a scene when confirmed; what to call it isn't known, so it is only logged.
        string can = state switch { 0 => "available", 1 => "not available", 2 => "in your party", _ => "" };
        if (can.Length == 0) Doubt($"party state {state} for {name}");
        Post(new FocusLine { Kind = "party", Owner = (long)w, Name = name, Value = string.Join(", ", new[] { job, can }.Where(x => x.Length > 0)), At = cur + 1, Of = (int)n, Moved = moved });
    }

    // ccGMMCtrl (0x455370), the turning menus: the main menu and the Chaos Gate. +0xE0 the cursor, +0xB8 how many, +0xC0 the
    // items (0x10 bytes: text, id, -1 for a gap), +0xFD not 0 while turning past a gap. The item in front is slot +0x64 of
    // the chain at +0x68: bit 0 at its +0x10 means it can't be chosen now, and +0x48 is the game's reason.
    public static volatile HashSet<string> WheelLabels = new(); public static long WheelAt;
    private static void Wheel(IntPtr m)
    {
        int cur = *(short*)(m + 0xE0), n = *(short*)(m + 0xB8); long items = *(long*)(m + 0xC0);
        if (*(byte*)(m + 0xFD) != 0 || n is <= 0 or > 64 || cur < 0 || cur >= n || items == 0) return;
        if (!Changed((long)m, cur, out bool moved)) return;
        if (!moved)
        {
            var labels = new HashSet<string>();
            for (int i = 0; i < n; i++) if (Read(items + 0x10 * i, out long label)) labels.Add(GameText.CleanText(Text(label)));
            WheelLabels = labels;
        }
        WheelAt = Environment.TickCount64;
        int at = 0, of = 0;
        for (int i = 0; i < n; i++) if (Read(items + 0x10 * i + 8, out int id) && id != -1) { of++; if (i == cur) at = of; }
        if (at == 0 || !Read(items + 0x10 * cur, out long t)) return;
        string value = "", help = "";
        long slot = *(long*)(m + 0x68); int front = *(int*)(m + 0x64);
        for (int i = 0; i < 64 && Read(slot + 0xC, out int index); i++)
        {
            if (index == front) { if (Read(slot + 0x10, out int bits) && (bits & 1) != 0) { value = "not available"; if (Read(slot + 0x48, out long why)) help = Text(why); } break; }
            if (!Read(slot + 0x40, out slot)) break;
        }
        Post(new FocusLine { Kind = "wheel", Owner = (long)m, Name = Text(t), Value = value, Help = help, At = at, Of = of, Moved = moved });
    }

    // Game Options inside a volume (0x55DBB0): +0x18 the cursor, +0x10 its list, and from +0x48 a record for each row
    // (0x38 bytes: value, label, help, the values' names); how many values are shorts at +0x20C.
    private static readonly ConcurrentDictionary<long, int> OptionValue = new();
    private static void GameOptions(IntPtr o)
    {
        long list = *(long*)(o + 0x10); if (list != 0) Owned[list] = Environment.TickCount64 + 100;
        int cur = *(int*)(o + 0x18);
        if (cur is < 0 or > 7) return;
        int of = 4;
        if (list != 0) { long n = (*(long*)(list + 0x30) - *(long*)(list + 0x28)) / 0x28; if (n is > 0 and <= 8) of = (int)n; }
        if (cur >= of) return;
        long rec = (long)o + 0x48 + 0x38 * cur; int choices = *(short*)(o + 0x20C + 2 * cur), val = -1;
        if (choices is > 0 and <= 4 && Read(*(long*)rec, out sbyte v) && v >= 0 && v < choices) val = v;
        string value = val >= 0 ? Text(*(long*)(rec + 0x18 + 8 * val)) : "";
        bool changed = Changed((long)o, cur, out bool moved);
        bool newValue = OptionValue.TryGetValue((long)o, out int was) && was != val;
        OptionValue[(long)o] = val;
        if (changed) Post(new FocusLine { Kind = "options", Owner = (long)o, Name = Text(*(long*)(rec + 8)), Value = value, Help = Text(*(long*)(rec + 0x10)), At = cur + 1, Of = of, Moved = moved });
        else if (newValue && value.Length > 0) Post(new FocusLine { Kind = "options", Owner = (long)o, Name = value, Moved = true });
    }

    // ccDtMcScreen (0x577EF0) and ccMcScreen (0x576C90), saving and loading: +0x12 is 4 during a Yes/No, +0x10 the answer
    // (1 Yes, 0 No: the other way round from the title's box), +0x81C above 0 while shown. From +0x16 the message, up to four
    // rows of 0x200 bytes. The save shop's own (0x617490 in Volume 1) is the same; +0x12 is 1 or 2 when only OK can be pressed.
    internal readonly record struct Notice(string Text, bool Waits);
    public static readonly ConcurrentQueue<Notice> Notices = new();
    public static long NoticeAt;
    private static readonly ConcurrentDictionary<long, long> NoticeWas = new();
    private static void SaveYesNo(IntPtr s)
    {
        if (!(*(float*)(s + 0x81C) > 0)) return;
        int type = *(short*)(s + 0x12);
        string message = string.Join(" ", Enumerable.Range(0, 4).Select(i => Text((long)s + 0x16 + 0x200 * i).Trim()).Where(x => x.Length > 0));
        long now = Environment.TickCount64, sum = Hash(message) * 8 + type;
        bool fresh = !NoticeWas.TryGetValue((long)s, out long before) || before != sum || !Last.TryGetValue((long)s, out var st) || now - st.Seen > 500;
        NoticeWas[(long)s] = sum; if (message.Length > 0) NoticeAt = now;
        if (type != 4)
        {
            Changed((long)s, -1, out _);
            if (fresh && message.Length > 0) Notices.Enqueue(new Notice(message, type is 1 or 2));
            return;
        }
        int yes = *(byte*)(s + 0x10);
        if (yes > 1) { Doubt($"save question answer {yes}"); return; }
        if (Changed((long)s, yes, out bool moved) || fresh) Post(new FocusLine { Kind = "yesno", Owner = (long)s, Context = fresh ? message : "", NameKey = yes == 1 ? "MIDX_CMN_YES" : "MIDX_CMN_NO", At = yes == 1 ? 1 : 2, Of = 2, Moved = moved && !fresh });
    }

    // ---- Volume 1 ---------------------------------------------------------------------------------------------

    private static long _party;   // where the party is kept: a short with the number of members, their pointers from +0x68
    internal static long Member(int place) => _vol1 ? Member1(place) : MemberByNumber(place);
    private static long Member1(int place) => place is < 0 or > 2 || !Read(_party, out long p) || !Read(p, out short n) || place >= n || !Read(p + 0x68 + 8 * place, out long c) ? 0 : c;
    // Volumes 2 to 4, as the game does it (Volume 2 0x53BE00): party +0x7C is the group, +0x64 the members' numbers as
    // shorts. The manager's first pointer is the first group (+0x10 next, +0x40 its number, +0x18 first object, +0x2C how
    // many), and an object has its next at +0x18 and its number at +0x24.
    private static long MemberByNumber(int place)
    {
        if (place is < 0 or > 2 || _party == 0 || !Read(_party, out long p) || !Read(p + 0x7C, out int group) || !Read(p + 0x64 + 2 * place, out short number)) return 0;
        return ObjectOf(group, number);
    }
    internal static long ObjectOf(int group, short number)
    {
        if (!Read(_mod + Layout.Now.Groups, out long m) || !Read(m, out long g)) return 0;
        for (int i = 0; i < 512 && g > 0x10000; i++)
        {
            if (!Read(g + 0x40, out int no)) return 0;
            if (no != group) { if (!Read(g + 0x10, out g)) return 0; continue; }
            if (!Read(g + 0x2C, out short count) || !Read(g + 0x18, out long o)) return 0;
            for (int k = 0; k < count && k < 256 && o > 0x10000; k++)
            {
                if (!Read(o + 0x24, out short n)) return 0;
                if (n == number) return o;
                if (!Read(o + 0x18, out o)) return 0;
            }
            return 0;
        }
        return 0;
    }
    private static string? NameKeyOf(long member) => member != 0 && Read(member + 0x2C, out short id) && id is >= 0 and < 100 ? $"spcName_{id:000}_A" : null;

    // Choosing who an item is used on (0x553210(window, 0) each frame). The member using it (window +0x64) keeps the target
    // at +0x198 (group) and +0x19C (number) in Volume 1, elsewhere see Layout; each member's own are at +0x20 and +0x24.
    private static void ItemTarget(IntPtr w, int drawing)
    {
        if (drawing != 0) return;
        SayTarget(w, Member(*(int*)(w + 0x64)));
    }
    private static void SayTarget(IntPtr w, long user)
    {
        if (user == 0 || !Read(user + Layout.Now.ItemTarget, out int group) || !Read(user + Layout.Now.ItemTarget + 4, out short number)) return;
        for (int i = 0; i < 3; i++)
        {
            long c = Member(i);
            if (c == 0 || !Read(c + 0x20, out int g) || !Read(c + 0x24, out short no) || g != group || no != number) continue;
            if (Changed((long)w + 1, i, out _)) Post(new FocusLine { Kind = "target", Owner = (long)w, Context = "On", NameKey = NameKeyOf(c), Moved = true });
            return;
        }
    }

    // The item screen's member (0x555640(panel, place)): called when it opens and when another member is chosen.
    private static void WhoseItems(IntPtr panel, int place)
    {
        string? key = NameKeyOf(Member(Math.Clamp(place, 0, 2)));
        if (key != null) Post(new FocusLine { Kind = "member", Owner = (long)panel, NameKey = key, Value = "items" });
    }

    // Equipment (0x37C520), Customize (0x2ADB60) and equipment training (0x375AE0), each frame: +0x18 is 1 when open.
    private static void MemberPage(IntPtr w, int place)
    {
        if (*(int*)(w + 0x18) != 1) return;
        int who = *(int*)(w + place);
        // Equipment training has one page more, before the first member's: the equipment put away.
        if (place == 0xAC && who == -1) { if (Changed((long)w, who, out bool turned)) Post(new FocusLine { Kind = "member", Owner = (long)w, Value = "storage", Moved = turned }); return; }
        if (NameKeyOf(Member(who)) is not { } key || !Changed((long)w, who, out bool moved)) return;
        Post(new FocusLine { Kind = "member", Owner = (long)w, NameKey = key, Moved = moved });
    }
    // Customize, choosing the ability slot: the step is the first number of the object at +0x288, and 5 then. The slots' window at
    // +0x60 has the cursor at +0x738, each slot's state at +0x7E4 (0 none, 1 empty, 2 filled, 3 the second half of the
    // one before it) and its ability's name at +0x6B0.
    private static void AbilitySlot(IntPtr w)
    {
        if (*(int*)(w + 0x18) != 1 || !Read(*(long*)(w + 0x288), out int step) || step != 5) return;
        long s = *(long*)(w + 0x60);
        if (!Read(s + 0x738, out int cur) || cur is < 0 or > 2) return;
        int at = 0, of = 0, state = 0;
        for (int i = 0; i < 3; i++)
            if (Read(s + 0x7E4 + 4 * i, out int st) && st is 1 or 2) { of++; if (i == cur) { at = of; state = st; } }
        if (at == 0) return;
        string name = state == 1 ? "empty slot" : Read(s + 0x6B0 + 8 * cur, out long t) ? Text(t) : "";
        if (name.Length == 0 || !Changed(s, Hash(name) * 31 + cur, out bool moved)) return;
        Post(new FocusLine { Kind = "slot", Owner = s, Name = name, At = at, Of = of, Moved = moved });
    }
    // Everyone's HP and SP, as the panels on screen read them: name +0x40, HP +0x1E4 of +0x1F0, SP +0x1E6 of +0x1F4.
    internal static List<string> PartyHealth()
    {
        var say = new List<string>();
        if (!_vol1 || _party == 0) return say;
        for (int i = 0; i < 3; i++)
        {
            long c = Member(i);
            if (c == 0 || !Read(c + 0x40, out long name) || !Read(c + 0x1E4, out short hp) || !Read(c + 0x1F0, out int most) || !Read(c + 0x1E6, out short sp) || !Read(c + 0x1F4, out int mostSp)) continue;
            string n = Text(name);
            if (n.Length == 0 || most <= 0 || hp < 0 || hp > most || sp < 0 || sp > mostSp) continue;
            say.Add($"{n}: HP {hp} of {most}, SP {sp} of {mostSp}");
        }
        return say;
    }
    // Status (0x62E550): +0x71 the member's place (a byte), +0x84 the number their name goes by. It has no cursor: the page is read as it
    // is drawn, from the start for each member, also the lines that are the same for both.
    private static void Status(IntPtr w)
    {
        int id = *(int*)(w + 0x84);
        if (*(int*)(w + 0x18) != 1 || id is < 0 or >= 100 || !Changed((long)w, id, out bool moved)) return;
        GameText.NewPage();
        Post(new FocusLine { Kind = "member", Owner = (long)w, NameKey = $"spcName_{id:000}_A", Moved = moved });
    }

    // Skill Trigger (0x621FC0), run on opening and after every move: +0x60 is 1 while choosing a skill, +0x64 the button
    // (0 up, 1 left, 2 right, 3 down), +0x74 which skill list, +0x78 the skill; the lists at +0xA0, how many at their +4.
    private static int _skill = -1;
    private static readonly string[] TriggerIcon = { "<iconTRIANGLE>", "<iconSQUARE>", "<iconCIRCLE>", "<iconCROSS>" };
    private static void SkillTrigger(IntPtr w)
    {
        int choosing = *(int*)(w + 0x60), button = *(int*)(w + 0x64), which = 0, cur = 0, of = 0;
        if (choosing is 2 or 3) return;   // Volumes 2 to 4: the lesson shown the first time, read as a message
        if (_vol1)
        {
            which = *(int*)(w + 0x74); cur = *(int*)(w + 0x78);
            if (choosing == 1 && which is >= 0 and <= 2 && Read(*(long*)(w + 0xA0 + 8 * which) + 4, out int n) && n is > 0 and < 200 && cur < n) of = n;
        }
        else if (choosing == 1)
        {
            // Volumes 2 to 4 have a list of its own at +0x150: row x columns + place in the row, and lines of 0x28 bytes.
            long l = *(long*)(w + 0x150);
            if (!Read(l + 0x94, out int line) || !Read(l + 0x7C, out int columns) || !Read(l + 0x9C, out int place) || !Read(l + 0x28, out long first) || !Read(l + 0x30, out long end)) return;
            cur = line * columns + place; long rows = (end - first) / 0x28;
            if (cur < 0 || rows is < 0 or > 1000 || cur >= rows) { Doubt($"skill trigger list {cur} of {rows}"); return; }
            of = (int)rows;
        }
        if (button is < 0 or > 3 || choosing is not (0 or 1)) { Doubt($"skill trigger button {button}, step {choosing}"); return; }
        if (!Changed((long)w, choosing * 100000L + button * 10000 + which * 1000 + cur, out _)) return;
        if (choosing == 0) { Post(new FocusLine { Kind = "trigger", Owner = (long)w, Context = TriggerIcon[button], Name = _skill < 0 ? "empty" : "", NameFromHelp = _skill >= 0, Moved = true }); return; }
        Post(new FocusLine { Kind = "trigger", Owner = (long)w, NameFromHelp = true, At = of > 0 ? cur + 1 : 0, Of = of, Moved = true });
    }
}
