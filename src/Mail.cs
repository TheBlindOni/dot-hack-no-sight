// .hack//N.S.: the desktop's Mail Station.
// From the decompiled vol1 code: 0x56B9E0 is the Mail Station's update (mail, pad bits), run every frame.
//   mail+0x1E4  short  the list line under the cursor
//   mail+0x4A70 long   the mail record under the cursor; its first int is the mail number
//   0xB04D40 + number * 0x20: the mail's text keys, +0x00 subject, +0x08 sender, +0x18 body
//   (looked up with the game's text lookup, 0x12DAC0, like ML1010_1sender = Ovan).
// When the cursor moves, the mod reads "sender: subject". When a mail is opened (its _3body text is looked up)
// GameText reads the whole mail at once: who sent it, the subject and the message.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Mail
{
    private static readonly short[] UpdatePattern = {
        0x48,0x8B,0xC4,0x48,0x89,0x58,0x10,0x48,0x89,0x70,0x18,0x48,0x89,0x78,0x20,0x55,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,
        0x48,0x8D,0xA8,-1,0xFF,0xFF,0xFF,0x48,0x81,0xEC,-1,0x01,0x00,0x00,0x44,0x0F };
    [Function(CallingConventions.Microsoft)] public delegate long UpdateFn(IntPtr mail, uint pad);
    private static readonly List<object> Keep = new();
    private static long _table, _lo, _hi, _lastRec, _seenAt;
    private static int _lastCur = -1;
    public static long ActiveAt;   // last frame the Mail Station ran
    public static readonly ConcurrentQueue<(string SenderKey, string SubjectKey)> Moved = new();
    public static readonly ConcurrentQueue<(int A, int B, int C, int D)> Greet = new();
    private static long _lastGreet = -1;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long p = GameText.FindIn(module, UpdatePattern);
        long m = module.ToInt64();
        if (p == 0) { Logger.Info("Mail", $"mail station not found in {file}"); return; }
        byte* b = (byte*)m; int pe = *(int*)(b + 0x3C);
        _lo = m; _hi = m + *(int*)(b + pe + 0x50);
        _table = Layout.Now.Volume == 1 ? p - 0x56B9E0 + Layout.Now.MailTable : m + Layout.Now.MailTable;
        string first = Key(*(long*)_table);
        if (!first.EndsWith("_2subject")) { Logger.Info("Mail", $"mail text table not where expected in {file} ({first}), list not read"); _table = 0; }
        Logger.Info("Mail", $"mail station in {file} at 0x{p - m:X}, text table {(_table == 0 ? "not found" : $"0x{_table - m:X}")}");
        IHook<UpdateFn>? h = null;
        UpdateFn f = (w, pad) =>
        {
            long r = h!.OriginalFunction(w, pad);
            try { OnUpdate(w); } catch { }
            return r;
        };
        h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
    }

    private static string Key(long ptr)
    {
        if (ptr < _lo || ptr >= _hi) return "";
        return Marshal.PtrToStringUTF8((IntPtr)ptr) ?? "";
    }

    private static void OnUpdate(IntPtr w)
    {
        long now = Environment.TickCount64;
        if (now - _seenAt > 1500) { _lastCur = -1; _lastRec = 0; }
        _seenAt = now; ActiveAt = now;
        // Greeting cards: the list the card goes to ("To": Atoli, Kuhn...) moves a short of its own. 0x1EA is the
        // decompiled code's guess; 0x1E8 to 0x1F0 are logged as they change to confirm it ([MailCursor]).
        int g0 = *(short*)(w + 0x1E8), g1 = *(short*)(w + 0x1EA), g2 = *(short*)(w + 0x1EC), g3 = *(short*)(w + 0x1EE);
        long sig = ((long)(ushort)g0 << 48) | ((long)(ushort)g1 << 32) | ((long)(ushort)g2 << 16) | (ushort)g3;
        if (sig != _lastGreet) { _lastGreet = sig; Greet.Enqueue((g0, g1, g2, g3)); }
        if (_table == 0) return;
        int cur = *(short*)(w + 0x1E4);
        long rec = *(long*)(w + Layout.Now.MailRecord);
        if (rec < 0x10000 || (cur == _lastCur && rec == _lastRec)) return;
        _lastCur = cur; _lastRec = rec;
        int id = *(int*)rec;
        if (id < 0 || id > 4000) return;
        long e = _table + (long)id * 0x20;
        string subj = Key(*(long*)e), send = Key(*(long*)(e + 8));
        if (subj.Length > 0 || send.Length > 0) Moved.Enqueue((send, subj));
    }
}
