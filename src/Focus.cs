// .hack//N.S.: what the cursor is on, read from the game's own menu objects (0.9.71).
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
    public int At, Of;            // place in the list, from 1; 0 when the game has no list
    public bool Moved;            // the player moved: cut off older speech. False when a menu has just opened
    public bool NameFromHelp;     // the item is a picture or known only by its help line, which is spoken instead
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
        FocusLine? moved = null; var opened = new List<FocusLine>();
        while (Lines.TryDequeue(out var l))
        {
            if (l.Kind == "list" && Owned.ContainsKey(l.Owner)) continue;
            if (l.Moved) { moved = l; opened.Clear(); }
            else if (moved == null) { opened.RemoveAll(o => o.Kind == l.Kind); opened.Add(l); }
            else if (l.Kind != moved.Kind) opened.Add(l);
        }
        return (moved, opened);
    }

    // ---- reading ----------------------------------------------------------------------------------------------

    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte* to, IntPtr size, out IntPtr read);
    // Text through a pointer that might not be one: this read fails quietly where a plain read would end the game.
    private static string Text(long p)
    {
        if (p < 0x10000 || p > 0x7FFFFFFEFFFF) return "";
        byte* b = stackalloc byte[512];
        int n = 512;
        while (n >= 32) { if (ReadProcessMemory((IntPtr)(-1), (IntPtr)p, b, (IntPtr)n, out _)) break; n /= 2; }
        if (n < 32) return "";
        int len = 0; while (len < n && b[len] != 0) len++;
        while (len == n && len > 0 && (b[len - 1] & 0x80) != 0) len--;   // don't end inside a letter
        return Encoding.UTF8.GetString(b, len);
    }
    private static bool Read<T>(long p, out T v) where T : unmanaged
    {
        T t = default; v = default;
        if (p < 0x10000 || !ReadProcessMemory((IntPtr)(-1), (IntPtr)p, (byte*)&t, (IntPtr)sizeof(T), out _)) return false;
        v = t; return true;
    }

    // What was last posted for each object, and when it was last updated: a gap means the menu was closed.
    private sealed class State { public long Sig, Seen; }
    private static readonly ConcurrentDictionary<long, State> Last = new();
    // True when the object's cursor or row changed. moved: it was already open.
    private static bool Changed(long obj, long sig, out bool moved)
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
    private static void Doubt(string what) { if (Odd.TryAdd(what, true)) Logger.Info("Focus", "not spoken: " + what); }

    // ---- installing -------------------------------------------------------------------------------------------

    private static short[] P(string s) => s.Split(' ').Select(x => x == "??" ? (short)-1 : Convert.ToInt16(x, 16)).ToArray();

    private static long Locate(string file, IntPtr module, string name, string pattern)
    {
        long a = GameText.FindIn(module, P(pattern));
        Logger.Info("Focus", $"{name} in {file}: {(a == 0 ? "not found" : $"0x{a - (long)module:X}")}");
        return a;
    }

    // Runs the game's function, then the reader. An error in the reader is logged once and never reaches the game.
    private static void Hook(string file, IntPtr module, string name, string pattern, Action<IntPtr> read, Action? before = null)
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
    private static void Hook2(string file, IntPtr module, string name, string pattern, Action<IntPtr, int> read)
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
    private static readonly ConcurrentDictionary<long, bool> Owned = new();   // lists another reader speaks for
    private static void List(IntPtr w)
    {
        long begin = *(long*)(w + 0x28), n = (*(long*)(w + 0x30) - begin) / 0x28;
        if (*(long*)(w + 0x118) == 0 || begin == 0 || n is <= 0 or > 2000 || *(uint*)(w + 0xB4) < 0x40) return;
        long cur = (long)*(int*)(w + 0x94) * *(int*)(w + 0x7C) + *(int*)(w + 0x9C);
        if (cur < 0 || cur >= n) return;
        byte* row = (byte*)(begin + cur * 0x28);
        long len = *(long*)(row + 0x10), cap = *(long*)(row + 0x18);
        if (len is < 0 or > 1000 || cap < 15) return;
        byte* t = cap > 15 ? *(byte**)row : row;
        // The row's text is part of the signature: another tab can put another item under the same cursor.
        long sig = 1469598103934665603; for (int i = 0; i < len; i++) sig = (sig ^ t[i]) * 1099511628211;
        if (!Changed((long)w, sig * 31 + cur, out bool moved) || len == 0) return;
        string cls = World.ClassNameOf(*(IntPtr*)w);
        if (Menu.ReadsSaves && cls == "SaveDataList") return;   // Menu reads these with their chapter
        Post(new FocusLine { Kind = "list", Owner = (long)w, Name = Encoding.UTF8.GetString(t, (int)len), At = (int)cur + 1, Of = (int)n, Moved = moved });
        Logger.Info("Focus", $"{cls} {cur + 1} of {n}{(moved ? "" : " (opened)")}");
    }

    // ccPartyWnd (0x5BD7C0): +0x18 is 1 when ready, +0x68 the details, +0x70 the list, whose rows' states are shorts at +0x148.
    public static long PartyAt;
    private static bool _vol1;
    private static void Party(IntPtr w)
    {
        long list = *(long*)(w + 0x70), info = *(long*)(w + 0x68);
        if (list == 0) return;
        Owned[list] = true; PartyAt = Environment.TickCount64;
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
    private static void Wheel(IntPtr m)
    {
        int cur = *(short*)(m + 0xE0), n = *(short*)(m + 0xB8); long items = *(long*)(m + 0xC0);
        if (*(byte*)(m + 0xFD) != 0 || n is <= 0 or > 64 || cur < 0 || cur >= n || items == 0) return;
        if (!Changed((long)m, cur, out bool moved)) return;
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
        long list = *(long*)(o + 0x10); if (list != 0) Owned[list] = true;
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
    // (1 Yes, 0 No: the other way round from the title's box), +0x81C above 0 while shown.
    private static void SaveYesNo(IntPtr s)
    {
        if (*(short*)(s + 0x12) != 4 || !(*(float*)(s + 0x81C) > 0)) return;
        int yes = *(byte*)(s + 0x10);
        if (yes > 1) { Doubt($"save question answer {yes}"); return; }
        if (Changed((long)s, yes, out bool moved)) Post(new FocusLine { Kind = "yesno", Owner = (long)s, NameKey = yes == 1 ? "MIDX_CMN_YES" : "MIDX_CMN_NO", At = yes == 1 ? 1 : 2, Of = 2, Moved = moved });
    }

    // ---- Volume 1 ---------------------------------------------------------------------------------------------

    private static long _party;   // where the party is kept: a short with the number of members, their pointers from +0x68
    private static long Member(int place) => _vol1 ? Member1(place) : MemberByNumber(place);
    private static long Member1(int place) => place is < 0 or > 2 || !Read(_party, out long p) || !Read(p, out short n) || place >= n || !Read(p + 0x68 + 8 * place, out long c) ? 0 : c;
    // Volumes 2 to 4, as the game does it (Volume 2 0x53BE00): party +0x7C is the group, +0x64 the members' numbers as
    // shorts. The manager's first pointer is the first group (+0x10 next, +0x40 its number, +0x18 first object, +0x2C how
    // many), and an object has its next at +0x18 and its number at +0x24.
    private static long MemberByNumber(int place)
    {
        if (place is < 0 or > 2 || _party == 0 || !Read(_party, out long p) || !Read(p + 0x7C, out int group) || !Read(p + 0x64 + 2 * place, out short number)) return 0;
        long mgr = _party - Layout.Now.Party + Layout.Now.Groups;
        if (!Read(mgr, out long m) || !Read(m, out long g)) return 0;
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
        long user = Member(*(int*)(w + 0x64));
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
