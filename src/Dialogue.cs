// .hack//N.S.: story and event lines, read when the game puts a page in its message window (0.9.73).
// The game keeps a conversation as a table of pages: 0x18 bytes each, +0 who speaks, +8 the line, +0x10 the window's style.
// Its message manager is told which page to show, so each page is one event with its speaker. Nothing has to be guessed
// from the letters as they type themselves out, and a line said twice in a row by the game is read twice.
// Offsets are for Volume 1 and only for finding the functions again; the code finds them by pattern.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Dialogue
{
    // Speaker and Line are as the table holds them: usually keys into the game's text, sometimes the text itself.
    internal readonly record struct Page(string Speaker, string Line, int Style);
    public static readonly ConcurrentQueue<Page> Pages = new();

    [Function(CallingConventions.Microsoft)] private delegate void EventFn(IntPtr mgr, int file, int page, int x, int style);
    [Function(CallingConventions.Microsoft)] private delegate void TableFn(IntPtr mgr, IntPtr table, int file, int page, IntPtr a5, int style);
    [Function(CallingConventions.Microsoft)] private delegate void PageFn(IntPtr mgr, IntPtr table, int file, int page, int style);
    [Function(CallingConventions.Microsoft)] private delegate long TextFn(IntPtr text);
    [Function(CallingConventions.Microsoft)] private delegate long TimedTextFn(IntPtr text, float seconds);
    private static readonly List<object> Keep = new();
    private static int _posted;      // how many pages were posted: the first two functions often end by calling the third

    private static short[] P(string s) => Focus.P(s);

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null || Layout.Of(file) == null) return;
        bool v1 = file.Contains("vol1", StringComparison.OrdinalIgnoreCase);
        // The manager is 0x18 bytes larger in Volumes 2 to 4, so one constant in each pattern differs.
        string own = v1 ? "98 0C 00 00 00" : "B0 0C 00 00 00";
        // 0x5D8320(manager, conversation id, page, place, style): events. The conversations loaded now are 0x30 bytes each, +8 id,
        // +0x18 pages; the list's address is in the instruction "mov rdx, [list]" 0x4A bytes in.
        long ev = Focus.Locate(file, module, "event page", "40 53 56 41 56 41 57 48 83 EC 38 48 83 B9 " + own + " 45 8B F1");
        long files = 0;
        for (int i = 0x30; ev != 0 && i < 0x80 && files == 0; i++)
        {
            byte* c = (byte*)ev + i;
            if (c[0] == 0x48 && c[1] == 0x8B && c[2] is 0x15 or 0x05 or 0x0D && c[-5] == 0xE8) files = (long)c + 7 + *(int*)(c + 3);
        }
        if (ev != 0 && files != 0)
        {
            IHook<EventFn>? hook = null;
            EventFn d = (m, id, page, x, style) =>
            {
                int before = _posted;
                hook!.OriginalFunction(m, id, page, x, style);
                try { if (_posted == before) FromFile(files, id, page); } catch { }
            };
            hook = Program.Hooks.CreateHook(d, ev).Activate(); Keep.Add(d); Keep.Add(hook);
        }
        // 0x5D80B0(manager, table, conversation, page, ...): the same for a table given by the caller.
        long tb = Focus.Locate(file, module, "table page", "48 89 5C 24 10 48 89 6C 24 18 56 41 56 41 57 48 83 EC 30 48 83 B9 " + own);
        if (tb != 0)
        {
            IHook<TableFn>? hook = null;
            TableFn d = (m, t, f, page, a5, style) =>
            {
                int before = _posted;
                hook!.OriginalFunction(m, t, f, page, a5, style);
                try { if (_posted == before) FromTable((long)t, f, page); } catch { }
            };
            hook = Program.Hooks.CreateHook(d, tb).Activate(); Keep.Add(d); Keep.Add(hook);
        }
        // 0x591A40(manager, table, conversation, page, style): puts a page in the ordinary message window.
        long pg = Focus.Locate(file, module, "message page", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 54 41 55 41 56 41 57 48 83 EC 20 "
            + (v1 ? "48 83 CB FF" : file.Contains("vol2", StringComparison.OrdinalIgnoreCase) ? "4C 8D A1 38 06 00 00" : "4C 8D B9 38 06 00 00"));
        if (pg != 0)
        {
            IHook<PageFn>? hook = null;
            PageFn d = (m, t, f, page, style) =>
            {
                hook!.OriginalFunction(m, t, f, page, style);
                try { FromTable((long)t, f, page); } catch { }
            };
            hook = Program.Hooks.CreateHook(d, pg).Activate(); Keep.Add(d); Keep.Add(hook);
        }
        if (v1) InstallHelpBar(file, module);
    }

    // The help bar at the bottom of every menu (Volume 1). 0x45AC50 sets its text at once, 0x45ADF0 after a moment.
    private static void InstallHelpBar(string file, IntPtr module)
    {
        long now = Focus.Locate(file, module, "help bar", HelpPattern);
        if (now != 0)
        {
            IHook<TextFn>? hook = null;
            TextFn d = t => { try { GameText.HelpBar(t); } catch { } return hook!.OriginalFunction(t); };
            hook = Program.Hooks!.CreateHook(d, now).Activate(); Keep.Add(d); Keep.Add(hook);
        }
        long late = Focus.Locate(file, module, "help bar, timed", HelpLatePattern);
        if (late != 0)
        {
            IHook<TimedTextFn>? hook = null;
            TimedTextFn d = (t, s) => { try { GameText.HelpBar(t); } catch { } return hook!.OriginalFunction(t, s); };
            hook = Program.Hooks!.CreateHook(d, late).Activate(); Keep.Add(d); Keep.Add(hook);
        }
    }
    private const string HelpPattern = "40 53 48 83 EC 20 48 8B D9 33 D2 48 8D 0D ?? ?? ?? ?? 41 B8 00 02 00 00";
    private const string HelpLatePattern = "48 8B 15 ?? ?? ?? ?? 4C 8D 15 ?? ?? ?? ?? F3 0F 59 0D ?? ?? ?? ??";

    private static void FromFile(long list, int id, int page)
    {
        if (!Focus.Read(list, out long l) || !Focus.Read(l, out long at) || !Focus.Read(l + 8, out long end)) return;
        for (int i = 0; i < 4096 && at != end; i++, at += 0x30)
        {
            if (!Focus.Read(at + 8, out int no)) return;
            if (no != id) continue;
            if (Focus.Read(at + 0x18, out long pages) && pages != 0) Record(pages, page);
            return;
        }
    }
    private static void FromTable(long table, int file, int page) { if (Focus.Read(table + 8L * file, out long pages)) Record(pages, page); }

    private static void Record(long pages, int page)
    {
        if (page < 0 || !Focus.Read(pages + 0x18L * page, out long who) || !Focus.Read(pages + 0x18L * page + 8, out long line) || !Focus.Read(pages + 0x18L * page + 0x10, out int style)) return;
        string text = Focus.Text(line);
        if (text.Length == 0) return;
        _posted++;
        Pages.Enqueue(new Page(Focus.Text(who), text, style));
    }

    // ---- what these events have already told --------------------------------------------------------------------

    // The same words are then drawn, letter by letter or cut into rows. They are recognised by belonging to the text the
    // event gave, and not read a second time.
    private static readonly List<(string Text, long At)> Told = new();
    private static string Squash(string t) => string.Concat(t.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    public static void Tell(string text, long now)
    {
        string s = Squash(text); if (s.Length == 0) return;
        Told.RemoveAll(t => now - t.At > 30000 || t.Text == s);
        Told.Add((s, now));
    }
    public static bool WasTold(string drawn, long now)
    {
        string s = Squash(drawn); if (s.Length == 0) return false;
        foreach (var t in Told)
        {
            // A short word inside a line could also be a menu's own label, so it counts only while the line is new.
            long age = now - t.At;
            if (age > 30000) continue;
            if (t.Text.StartsWith(s, StringComparison.Ordinal) || (t.Text.Contains(s, StringComparison.Ordinal) && (s.Length >= 15 || age < 4000))) return true;
        }
        return false;
    }
    public static void Forget() { Told.Clear(); Pages.Clear(); }
}
