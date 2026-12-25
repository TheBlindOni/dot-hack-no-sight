// .hack//N.S.: the Chaos Gate's Area panel.
// From the decompiled vol1 code: 0x2848F0 (FUN_1802848F0) fills the Area panel for three Area Words, every time the
// cursor moves in Area Word, and when a row of Bookmark or Warp Record is chosen (FUN_18028A950 passes the three chosen word numbers):
//   panel+0x58 / +0x60 / +0x68  the three words, already in the game's language (null where a word isn't chosen)
//   panel+0x48 the Area's kind and +0x4C its sub kind (from the Area record +0x18 / +0x20; they pick the
//              panel's picture), +0x2C / +0x30 two levels (the panel's two number displays)
//   panel+0x70 the special Area's number (+0x48 == 4: story areas, Lost Grounds)
// The list rows themselves are all drawn in one colour, so the row under the cursor can't be told from the
// drawing; this gives the Area's name straight from the game. GameText then reads it with the panel's mission
// and level lines and the bookmark's note, in one go.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Chaos
{
    private static readonly short[] PanelPattern = {
        0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x6C,0x24,0x10,0x48,0x89,0x74,0x24,0x18,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,
        0x48,0x83,0xEC,0x30,0x48,0x8B,0xF1,0xC6,0x44,0x24,0x20,0x01,0x48,0x8B,0x0D,-1,-1,-1,-1,0x45,0x8B,0xE1 };
    // The same function in Volumes 2, 3 and 4. The panel's fields are the same in all four.
    private static readonly short[] PanelPattern2 = { 0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x6C,0x24,0x10,0x48,0x89,0x74,0x24,0x18,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x83,0xEC,0x40,0xC7,0x44,0x24,0x30,0xFF,0xFF,0xFF,0xFF };
    private static readonly short[] PanelPattern3 = { 0x48,0x89,0x5C,0x24,0x10,0x48,0x89,0x6C,0x24,0x18,0x48,0x89,0x74,0x24,0x20,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x83,0xEC,0x50,0x48,0x8B,0x05,-1,-1,-1,-1,0x45,0x8B,0xE1 };
    private static readonly short[] PanelPattern4 = { 0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x6C,0x24,0x10,0x48,0x89,0x74,0x24,0x18,0x48,0x89,0x7C,0x24,0x20,0x41,0x54,0x41,0x56,0x41,0x57,0x48,0x83,0xEC,0x40,0x48,0x8B,0x05,-1,-1,-1,-1,0x45,0x8B,0xE1,0xF3,0x0F,0x10,0x15 };
    [Function(CallingConventions.Microsoft)] public delegate void PanelFn(IntPtr panel, int w1, int w2, int w3);
    // Volume 4 passes one more value, which has to be handed on.
    [Function(CallingConventions.Microsoft)] public delegate void PanelFn4(IntPtr panel, int w1, int w2, int w3, int extra);
    // The Area Word screen (CGAreaWord). 0x286320 runs when it opens and after each press that moves: up, down, to the next word
    // and back. Its wheels are at +0x1B0.
    private const string AreaWordPattern = "40 53 48 83 EC 20 48 8B 91 B0 01 00 00 48 8B D9 48 8D 42 10 48 85 C0 75 04 33 C9 EB ?? 48 63 42 0C 48 69 C0 30 01 00 00";
    // The same wheels beside Random, Bookmark and Warp Record. 0x287570, 0x28A950 and 0x28C650 run after each move, before they fill the panel. The
    // object with the three wheels is at the offset in their third instruction: +0xC which word is being chosen, and for each
    // word (0x130 bytes apart) +0xC8 how many there are and +0xF0 the cursor, both shorts. Volume 4 is built differently.
    private const string WordPattern = "40 53 48 83 EC 20 48 8B 91 {0} 00 00 48 8B D9 4C 63 42 0C 48 8D 42 10 48 85 C0";
    [Function(CallingConventions.Microsoft)] public delegate long WordFn(IntPtr self);
    // Bookmark and Warp Record are lists: their wheels are only set to the chosen row, and while the page opens to the first
    // words, which is no row at all. Random's wheels turn by themselves; its Area is read when they stop.
    private static bool _opening;
    private static int _depth; private static IntPtr _panel;
    private static readonly string[] Place = { "First word", "Second word", "Third word" };
    private static readonly Dictionary<long, (int Which, int Cur, int Of, long At)> Words = new();
    private static readonly List<object> Keep = new();
    public static readonly ConcurrentQueue<(string Name, int Kind, int Sub, int Lv1, int Lv2, int Special)> Moved = new();
    private static string _last = "";
    public static long ActiveAt;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long p = GameText.FindIn(module, Layout.Now.Volume switch { 2 => PanelPattern2, 3 => PanelPattern3, 4 => PanelPattern4, _ => PanelPattern });
        Logger.Info("Chaos", $"Area panel in {file}: {(p == 0 ? "not found" : $"0x{p - module.ToInt64():X}")}");
        if (p == 0) return;
        foreach (int off in new[] { 0x1B0, 0x1B8, 0x558, 0x898, 0x8C8, 0x8D0 })
        {
            long at = GameText.FindIn(module, Focus.P(off == 0x1B0 ? AreaWordPattern : string.Format(WordPattern, $"{off & 0xFF:X2} {off >> 8:X2}")));
            if (at == 0) continue;
            Logger.Info("Chaos", $"area words in {file}: 0x{at - module.ToInt64():X}");
            int o = off; IHook<WordFn>? hw = null;
            WordFn fw = w =>
            {
                long r; _depth++; _opening = o != 0x1B0 && o != 0x1B8 && Layout.Now.Volume == 1 && *(int*)(w + 0x18) != 1;
                try { r = hw!.OriginalFunction(w); } finally { _depth--; }
                _opening = false;
                if (o == 0x1B0) try { OnWord(w, o); } catch { }
                return r;
            };
            hw = Program.Hooks.CreateHook(fw, at).Activate(); Keep.Add(fw); Keep.Add(hw);
        }
        if (Layout.Now.Volume == 4)
        {
            IHook<PanelFn4>? h4 = null;
            PanelFn4 f4 = (panel, a, b, c, x) => { h4!.OriginalFunction(panel, a, b, c, x); try { OnPanel(panel, a, b, c); } catch { } };
            h4 = Program.Hooks.CreateHook(f4, p).Activate(); Keep.Add(f4); Keep.Add(h4);
            return;
        }
        IHook<PanelFn>? h = null;
        PanelFn f = (panel, a, b, c) =>
        {
            h!.OriginalFunction(panel, a, b, c);
            try { OnPanel(panel, a, b, c); } catch { }
        };
        h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
    }

    private static string Word(IntPtr panel, int off)
    {
        long s = *(long*)(panel + off);
        if (s < 0x10000) return "";
        return (Marshal.PtrToStringUTF8((IntPtr)s) ?? "").Trim();
    }

    // The word the cursor is on, said at once; the Area the three words make follows when all three are chosen.
    private static void OnWord(IntPtr w, int off)
    {
        if (!Focus.Read((long)w + off, out long c) || !Focus.Read(c + 0xC, out int which) || which is < 0 or > 2 || _panel == IntPtr.Zero) return;
        if (!Focus.Read(c + 0xC8 + 0x130 * which, out short of) || !Focus.Read(c + 0xF0 + 0x130 * which, out short cur) || of < 0 || cur < 0 || (of > 0 && cur >= of)) return;
        long now = Environment.TickCount64;
        bool known = Words.TryGetValue((long)w, out var was) && now - was.At < 60000;
        // On the Area Word screen each run is a press, also when the only word comes round again: say it again.
        if (off != 0x1B0 && known && was.Which == which && was.Cur == cur && was.Of == of) { Words[(long)w] = was with { At = now }; return; }
        Words[(long)w] = (which, cur, of, now);
        string word = of == 0 ? "empty" : Word(_panel, 0x58 + 8 * which);
        if (word.Length == 0) { Logger.Info("Chaos", $"no word at {which + 1}, {cur + 1} of {of}"); return; }
        Focus.Post(new FocusLine { Kind = "word", Owner = (long)w, Context = known && was.Which == which ? "" : Place[which], Name = word, At = of > 0 ? cur + 1 : 0, Of = of, Moved = true });
    }

    private static void OnPanel(IntPtr panel, int a, int b, int c)
    {
        _panel = panel;
        ActiveAt = Environment.TickCount64;
        var words = new List<string>();
        foreach (int off in new[] { 0x58, 0x60, 0x68 }) { string w = Word(panel, off); if (w.Length > 0) words.Add(w); }
        string name = string.Join(' ', words);
        int kind = *(int*)(panel + 0x48), sub = *(int*)(panel + 0x4C), l1 = *(int*)(panel + 0x2C), l2 = *(int*)(panel + 0x30);
        int special = *(short*)(panel + 0x70);
        string sig = $"{name}|{kind}|{sub}|{l1}|{l2}|{special}";
        if (sig == _last) return;
        _last = sig;
        Logger.Info("Chaos", $"panel: \"{name}\" (words {a} {b} {c}), kind {kind}, sub kind {sub}, levels {l1} {l2}, special {special}");
        // While words are being chosen, one or two of them aren't an Area yet.
        if (name.Length > 0 && !_opening && (_depth == 0 || words.Count == 3)) Moved.Enqueue((name, kind, sub, l1, l2, special));
    }
}
