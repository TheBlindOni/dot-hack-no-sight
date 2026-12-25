// .hack//N.S.: reads the game's vertical menus (Save Shop: Save / Load / Talk / Cancel, the Talk Menu:
// Talk / Trade / Gift, and the other menus built the same way) and the save file list, the moment the
// cursor moves. Read from the menu object itself.
// From the decompiled vol1 code:
//   VerticalMenuCtrl (RTTI), also used by GatekeeperCtrl, PlatformFirstMenuCtrl and WarpPointCtrl:
//     0x579470 SetItems(menu, {text, id}[], count)  vtable slot 38: adds one ColorMenuItem per entry
//     0x57A6C0 CursorUp(menu), 0x57A7B0 CursorDown(menu)   vtable slots 28 and 29, wrap around
//     menu+0x60 item count, menu+0x64 cursor, menu+0x68 first item
//     item+0x0C index, item+0x28 text, item+0x40 next item
//   0x618250 the save file window's draw: the file under the cursor is
//     short(+0x94) * short(+0x7C) + short(+0x9C); the file records are 0x30 bytes each at the pointer
//     in global 0xF844F8 (byte 0 set when the file has data, short +0x1E its chapter,
//     whose name is message 0x5A6 + chapter, read with 0x101DD0 GetMessage(index)).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Menu
{
    private static readonly short[] SetItemsPattern = {
        0x40,0x53,0x55,0x56,0x57,0x41,0x56,0x48,0x83,0xEC,0x30,0x4D,0x63,0xF0,0x48,0x8B,0xF2,0x0F,0x29,0x74,0x24,0x20,
        0x49,0x8B,0xEE,0x48,0x8B,0xF9,0x45,0x85,0xC0,0x0F,0x8E };
    // Byte 35 is the low byte of a virtual function's place in the class table, which differs in Volumes 2 to 4.
    private static readonly short[] MoveStart = {
        0x40,0x57,0x48,0x83,0xEC,0x20,0x83,0x79,0x18,0x01,0x48,0x8B,0xF9,0x74,0x09,0x83,0xC8,0xFF,0x48,0x83,0xC4,0x20,0x5F,0xC3,
        0x48,0x8B,0x01,0x48,0x89,0x5C,0x24,0x30,0x48,0x8B,0x98,-1,0x01,0x00,0x00,0x48,0x8B,0xCB,0xFF,0x15,-1,-1,-1,-1,
        0x8B,0x57,0x64,0x48,0x8B,0xCF,0xFF,0xD3,0x83,0x60,0x10,0xFD };
    private static readonly short[] UpTail = { 0x83, 0x6F, 0x64, 0x01 };
    private static readonly short[] DownTail = { 0xFF, 0x47, 0x64, 0x8B, 0x47, 0x64 };
    private static readonly short[] SaveDrawPattern = {
        0x4C,0x8B,0xDC,0x55,0x56,0x41,0x57,0x49,0x8D,0x6B,0xA1,0x48,0x81,0xEC,0xC0,0x00,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1 };
    private static readonly short[] SaveDrawPattern23 = { 0x4C,0x8B,0xDC,0x55,0x56,0x41,0x57,0x49,0x8D,0x6B,0xA1,0x48,0x81,0xEC,0xD0,0x00,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1 };   // Volumes 2 and 3
    private static readonly short[] SaveDrawPattern4 = { 0x4C,0x8B,0xDC,0x55,0x56,0x41,0x57,0x49,0x8D,0x6B,0xC8,0x48,0x81,0xEC,0x20,0x01,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1 };
    public static bool ReadsSaves;   // the save files are read here, so the list reader leaves them alone

    [Function(CallingConventions.Microsoft)] public delegate long SetItemsFn(IntPtr menu, IntPtr items, int count);
    [Function(CallingConventions.Microsoft)] public delegate long MoveFn(IntPtr menu);
    [Function(CallingConventions.Microsoft)] public delegate void DrawFn(IntPtr window, IntPtr arg);
    [Function(CallingConventions.Microsoft)] public delegate IntPtr GetMessageFn(int index);
    private static readonly List<object> Keep = new();
    private static readonly Dictionary<long, string[]> Lines = new();
    private static readonly Dictionary<long, (int Cursor, long Seen)> Polled = new();
    private static readonly Dictionary<long, (int Count, long First, long Text)> Shape = new();
    private static GetMessageFn? _getMessage;
    private static long _slotsGlobal;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long m = module.ToInt64();
        long set = GameText.FindIn(module, SetItemsPattern);
        long up = FindMove(module, UpTail), down = FindMove(module, DownTail);
        int volume = Layout.Of(file) != null && Layout.Known ? Layout.Now.Volume : 0; ReadsSaves = false; _slotsGlobal = 0; _getMessage = null;
        long draw = volume == 0 ? 0 : GameText.FindIn(module, volume switch { 1 => SaveDrawPattern, 4 => SaveDrawPattern4, _ => SaveDrawPattern23 });
        Logger.Info("Menu", $"menus in {file}: set items {Hex(set, m)}, up {Hex(up, m)}, down {Hex(down, m)}, save files {Hex(draw, m)}");
        if (set != 0)
        {
            IHook<SetItemsFn>? h = null;
            SetItemsFn f = (w, it, n) => { long r = h!.OriginalFunction(w, it, n); try { OnSetItems(w); } catch { } return r; };
            h = Program.Hooks.CreateHook(f, set).Activate(); Keep.Add(f); Keep.Add(h);
        }
        Focus.Hook(file, module, "menu step", StepPattern, OnStep);
        foreach (var a in new[] { up, down })
        {
            if (a == 0) continue;
            IHook<MoveFn>? h = null;
            MoveFn f = w => { long r = h!.OriginalFunction(w); try { if ((int)r == 0) OnMove(w); } catch { } return r; };
            h = Program.Hooks.CreateHook(f, a).Activate(); Keep.Add(f); Keep.Add(h);
        }
        if (draw != 0)
        {
            byte* d = (byte*)draw;
            // the record table pointer is loaded by "mov r8, [rip+disp]" at +0x461 in this build
            if (volume == 1 && d[0x461] == 0x4C && d[0x462] == 0x8B && d[0x463] == 0x05) _slotsGlobal = draw + 0x468 + *(int*)(d + 0x464);
            long gm = volume == 1 ? draw - 0x618250 + Layout.Now.GetMessage : m + Layout.Now.GetMessage;
            byte* g = (byte*)gm;
            if (gm > m && g[0] == 0x48 && g[1] == 0x89 && g[2] == 0x5C && g[5] == 0x57 && g[10] == 0x48 && g[11] == 0x63 && g[12] == 0xD9)
                _getMessage = Marshal.GetDelegateForFunctionPointer<GetMessageFn>((IntPtr)gm);
            Logger.Info("Menu", $"save file records {Hex(_slotsGlobal, m)}, message lookup {(_getMessage == null ? "not found" : Hex(gm, m))}");
            if (_slotsGlobal != 0 || (volume > 1 && _getMessage != null))
            {
                IHook<DrawFn>? h = null;
                DrawFn f = (w, a) => { h!.OriginalFunction(w, a); try { OnSaveDraw(w); } catch { } };
                h = Program.Hooks.CreateHook(f, draw).Activate(); ReadsSaves = true; Keep.Add(f); Keep.Add(h);
            }
        }
    }

    private static string Hex(long a, long m) => a == 0 ? "not found" : $"0x{a - m:X}";

    private static long FindMove(IntPtr module, short[] tail)
    {
        var p = new short[MoveStart.Length + tail.Length];
        MoveStart.CopyTo(p, 0); tail.CopyTo(p, MoveStart.Length);
        return GameText.FindIn(module, p);
    }

    // Reads every item's text, by index. Runs on the game's thread inside its own call, so the menu is alive.
    private static string[] ReadItems(IntPtr menu)
    {
        int count = *(int*)(menu + 0x60);
        if (count <= 0 || count > 64) return Array.Empty<string>();
        var lines = new string[count];
        long it = *(long*)(menu + 0x68);
        for (int guard = 0; it > 0x10000 && guard < 128; guard++)
        {
            int idx = *(int*)(it + 0xC);
            long t = *(long*)(it + 0x28);
            if (idx >= 0 && idx < count && t > 0x10000) lines[idx] = GameText.CleanText(Marshal.PtrToStringUTF8((IntPtr)t) ?? "");
            it = *(long*)(it + 0x40);
        }
        for (int i = 0; i < count; i++) lines[i] ??= "";
        return lines;
    }

    private static (int, long, long) ShapeOf(IntPtr menu)
    {
        long first = *(long*)(menu + 0x68);
        return (*(int*)(menu + 0x60), first, first > 0x10000 ? *(long*)(first + 0x28) : 0);
    }

    private static void OnSetItems(IntPtr menu)
    {
        var lines = ReadItems(menu);
        if (lines.Length == 0) return;
        int cur = *(int*)(menu + 0x64);
        lock (Lines)
        {
            Lines[(long)menu] = lines; Polled[(long)menu] = (cur, Environment.TickCount64); Shape[(long)menu] = ShapeOf(menu);
            lock (Choice.RecentLines) { foreach (var l in lines) Choice.RecentLines.Add(l); }
            Choice.RecentAt = Environment.TickCount64;
        }
        Logger.Info("Menu", $"menu 0x{(long)menu:X}: {string.Join(" / ", lines)}; cursor {cur}");
        if (cur >= 0 && cur < lines.Length && lines[cur].Length > 0) Opened(menu, lines, cur);
    }

    private static void Opened(IntPtr menu, string[] lines, int cur) =>
        Focus.Post(new FocusLine { Kind = "menu", Owner = (long)menu, Name = lines[cur], At = cur + 1, Of = lines.Length });

    // 0x579680, the menu's own step each frame: +0x18 is 0 opening, 1 open, 2 closing, 3 closed, 4 and 5 under another page,
    // 6 and 7 coming back from one. Back from a page the cursor is where it was, so nothing else would say it.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> StateOf = new();
    private const string StepPattern = "48 8B C4 48 89 58 08 48 89 70 10 48 89 78 18 55 41 56 41 57 48 8D 68 A1 48 81 EC 90 00 00 00 0F 29 70 D8 48 8D 15 ?? ?? ?? ?? 0F 29 78 C8 4C 8B F1";
    private static void OnStep(IntPtr menu)
    {
        int state = *(int*)(menu + 0x18);
        int was = StateOf.TryGetValue((long)menu, out int s) ? s : state;
        if (was == state) { StateOf.TryAdd((long)menu, state); return; }
        StateOf[(long)menu] = state;
        if (StateOf.Count > 200) StateOf.Clear();
        if (state != 1 || was is < 4 or > 7) return;
        var lines = ReadItems(menu); int cur = *(int*)(menu + 0x64);
        if (cur < 0 || cur >= lines.Length || lines[cur].Length == 0) return;
        lock (Lines) { Lines[(long)menu] = lines; Polled[(long)menu] = (cur, Environment.TickCount64); Shape[(long)menu] = ShapeOf(menu); }
        Logger.Info("Menu", $"back in the menu, cursor {cur}: {lines[cur]}");
        Opened(menu, lines, cur);
    }

    private static void OnMove(IntPtr menu)
    {
        var lines = ReadItems(menu);
        int cur = *(int*)(menu + 0x64);
        lock (Lines) { Lines[(long)menu] = lines; Polled[(long)menu] = (cur, Environment.TickCount64); Shape[(long)menu] = ShapeOf(menu); }
        if (cur >= 0 && cur < lines.Length && lines[cur].Length > 0)
        {
            Focus.Post("menu", lines[cur], cur + 1, lines.Length, true);
            Logger.Info("Menu", $"cursor {cur}: {lines[cur]}");
        }
    }

    // Some menus may set the cursor without CursorUp/CursorDown, so the cursor of each menu seen in the
    // last 2 minutes is read again every pump, with ReadProcessMemory (safe if the menu has been freed).
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, out int value, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory")] private static extern bool ReadLong(IntPtr proc, IntPtr addr, out long value, IntPtr size, out IntPtr read);
    public static void Poll()
    {
        List<KeyValuePair<long, string[]>> menus;
        lock (Lines) menus = new List<KeyValuePair<long, string[]>>(Lines);
        long now = Environment.TickCount64;
        foreach (var kv in menus)
        {
            (int Cursor, long Seen) p;
            lock (Lines) { if (!Polled.TryGetValue(kv.Key, out p)) continue; }
            if (now - p.Seen > 120000) { lock (Lines) { Lines.Remove(kv.Key); Polled.Remove(kv.Key); Shape.Remove(kv.Key); } continue; }
            // The menu must still be the one that was read: same item count and same first item. A freed menu
            // whose memory is reused (in battle, the Skill Trigger) otherwise said a stale item, like "Talk".
            (int Count, long First, long Text) sh;
            lock (Lines) { if (!Shape.TryGetValue(kv.Key, out sh)) continue; }
            if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(kv.Key + 0x60), out int cnt, (IntPtr)4, out _) ||
                !ReadLong((IntPtr)(-1), (IntPtr)(kv.Key + 0x68), out long first, (IntPtr)8, out _) || cnt != sh.Count || first != sh.First ||
                !ReadLong((IntPtr)(-1), (IntPtr)(first + 0x28), out long text, (IntPtr)8, out _) || text != sh.Text)
            { lock (Lines) { Lines.Remove(kv.Key); Polled.Remove(kv.Key); Shape.Remove(kv.Key); } continue; }
            if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(kv.Key + 0x64), out int cur, (IntPtr)4, out _)) continue;
            // Opening and closing put the cursor back to the first row: that is no move.
            if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(kv.Key + 0x18), out int open, (IntPtr)4, out _) || open != 1) continue;
            if (cur == p.Cursor) continue;
            lock (Lines) Polled[kv.Key] = (cur, p.Seen);
            if (cur < 0 || cur >= kv.Value.Length || kv.Value[cur].Length == 0) continue;
            Focus.Post("menu", kv.Value[cur], cur + 1, kv.Value.Length, true);
            Logger.Info("Menu", $"cursor {cur} (seen by polling): {kv.Value[cur]}");
        }
    }

    // Drawn text that is an item of an open menu. The menu is drawn again when a page above it closes.
    public static bool IsItem(string drawn) { lock (Lines) foreach (var l in Lines.Values) if (Array.IndexOf(l, drawn) >= 0) return true; return false; }
    public static bool SavesShown => Environment.TickCount64 - _lastDrawAt < 1000;

    private static long _lastWindow; private static int _lastSlot = -1; private static long _lastDrawAt;
    private static void OnSaveDraw(IntPtr w)
    {
        if (*(long*)(w + 0x118) == 0) return; // window not set up (the draw returns early too)
        long now = Environment.TickCount64;
        int slot = (ushort)(*(short*)(w + 0x94) * *(short*)(w + 0x7C) + *(short*)(w + 0x9C));
        bool same = (long)w == _lastWindow && slot == _lastSlot && now - _lastDrawAt < 1500;
        bool opened = now - _lastDrawAt >= 1500 || (long)w != _lastWindow;
        _lastDrawAt = now;
        if (same) return;
        _lastWindow = (long)w; _lastSlot = slot;
        string text = $"File {slot + 1}, ";
        var L = Layout.Now;
        // Volume 1 reads the game's table of save files. The later volumes keep their own copy in the window: 0x30 bytes
        // for each file from +0x2A0, and from +0x5A0 a byte each that is 0 for an empty file.
        long table = L.Volume > 1 ? (long)w + 0x2A0 : _slotsGlobal == 0 ? 0 : *(long*)_slotsGlobal;
        byte* rec = slot < 0x10 && table > 0x10000 ? (byte*)(table + slot * 0x30) : null;
        if (rec == null || (L.Volume > 1 ? *(byte*)(w + 0x5A0 + slot) : rec[0]) == 0) text += Msg(L.NoData, "No Data");
        else if (L.Volume > 1)
        {
            short chapter = *(short*)(rec + 0x1E);
            string second = rec[1] != 0 ? Msg(L.Finished + 1, "") : "";
            if (L.Volume == 4)
            {
                // Volume 4 names its chapters by text key, so the text reader puts the words in.
                string key = rec[1] != 0 ? "MHLP_VOL_4" : $"MHLP_EVID_4_{Math.Clamp(chapter - 0x70, 0, 9) + 1:00}";
                Focus.Post(new FocusLine { Kind = "menu", Context = $"File {slot + 1}", NameKey = key, Value = second, Moved = true });
                Choice.RecentAt = now;
                Logger.Info("Menu", $"save file under cursor: {slot + 1}, {key} {second}");
                return;
            }
            text += rec[1] != 0 ? Msg(L.Finished, "") + " " + second : Msg(L.Chapter + chapter, "");
        }
        else
        {
            short chapter = *(short*)(rec + 0x1E);
            if (rec[1] != 0) text += Msg(0x5C9 + chapter, "") + " ";
            text += Msg(0x5A6 + chapter, $"chapter {chapter}");
        }
        text = text.Trim().TrimEnd(',');
        // Volume 1's rows are ListWnd rows too: "LV   1,12/25/26,000:02:21", level, date and time played.
        int of = 0; string value = "";
        if (L.Volume == 1)
        {
            long begin = *(long*)(w + 0x28), n = (*(long*)(w + 0x30) - begin) / 0x28;
            if (begin != 0 && n is > 0 and <= 100 && slot < n)
            {
                of = (int)n;
                if (Focus.Str(begin + 0x28L * slot, out string row) && row.Split(',') is { Length: 3 } r && r[0].AsSpan().IndexOfAnyInRange('0', '9') >= 0)
                    value = $"{GameText.CleanText(r[0])}, {r[1].Trim()}, played {r[2].Trim()}";
            }
        }
        Focus.Post(new FocusLine { Kind = "menu", Owner = (long)w, Name = text, Value = value, At = of > 0 ? slot + 1 : 0, Of = of, Moved = !opened, AsksFirst = opened && L.Volume == 1 });
        lock (Choice.RecentLines) { Choice.RecentLines.Add(Msg(L.NoData, "No Data")); }
        Choice.RecentAt = now;
        Logger.Info("Menu", $"save file under cursor: {text}");
    }

    private static string Msg(int index, string fallback)
    {
        try
        {
            if (_getMessage == null) return fallback;
            var p = _getMessage(index);
            var t = p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);
            return string.IsNullOrEmpty(t) ? fallback : GameText.CleanText(t);
        }
        catch { return fallback; }
    }
}
