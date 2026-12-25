// .hack//N.S.: the Chaos Gate's Area panel.
// From the decompiled vol1 code: 0x2848F0 (FUN_1802848F0) fills the Area panel for three Area Words, every time the
// cursor moves in Bookmark, Warp Record or Area Word (FUN_18028A950 passes the three chosen word numbers):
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

    private static void OnPanel(IntPtr panel, int a, int b, int c)
    {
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
        if (name.Length > 0) Moved.Enqueue((name, kind, sub, l1, l2, special));
    }
}
