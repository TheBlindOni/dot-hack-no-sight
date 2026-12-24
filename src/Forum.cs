// .hack//N.S.: the desktop's Community Forum, which draws every row in one colour and shows its cursor as a picture.
// From the decompiled vol1 code: 0x253C20 is the forum page's update (page, pad bits), run every frame.
//   page+0x10  short  the row under the cursor
//   page+0x20  vector of row objects (begin, +0x28 end)
//   row+0x18   pointer to the row's post entry; its first int is the post's number in the board
//   row+0x78   int    the board
// The mod reads the row's title and writer as the cursor moves (GameText.ForumCursor), from the keys
// bbs-<board>_<number + 1>_2title and _1nickname of the board on screen. Each change is logged as [ForumCursor].
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Forum
{
    private static readonly short[] UpdatePattern = {
        0x40,0x56,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x83,0xEC,0x70,0x0F,0x29,0x74,0x24,0x60,0x44,0x8B,0xF2,
        0x0F,0x29,0x7C,0x24,0x50,0x48,0x8B,0xF1,0xE8 };
    [Function(CallingConventions.Microsoft)] public delegate long UpdateFn(IntPtr page, ulong pad);
    private static readonly List<object> Keep = new();
    private static int _lastCur = -2, _lastPost = -2; private static long _lastPage;
    public static long ActiveAt;
    public static readonly ConcurrentQueue<(int Board, int Post, int Row, int Rows)> Moved = new();

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long p = GameText.FindIn(module, UpdatePattern);
        if (p == 0) { Logger.Info("Forum", $"forum page update not found in {file}"); return; }
        Logger.Info("Forum", $"forum page update in {file} at 0x{p - module.ToInt64():X}");
        IHook<UpdateFn>? h = null;
        UpdateFn f = (pg, pad) =>
        {
            long r = h!.OriginalFunction(pg, pad);
            try { OnUpdate(pg); } catch { }
            return r;
        };
        h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
    }

    private static bool Ptr(long v) => v > 0x10000 && v < 0x7FFFFFFFFFFF && (v & 7) == 0;

    private static void OnUpdate(IntPtr pg)
    {
        long page = (long)pg; ActiveAt = Environment.TickCount64;
        if (!Ptr(page)) return;
        int cur = *(short*)(page + 0x10);
        long b = *(long*)(page + 0x20), e = *(long*)(page + 0x28);
        if (!Ptr(b) || e < b) return;
        long n = (e - b) / 8;
        if (n <= 0 || n > 1000 || cur < 0 || cur >= n) return;
        long row = *(long*)(b + cur * 8);
        if (!Ptr(row)) return;
        long entry = *(long*)(row + 0x18);
        if (!Ptr(entry)) return;
        int post = *(int*)entry, board = *(int*)(row + 0x78);
        if (page == _lastPage && cur == _lastCur && post == _lastPost) return;
        _lastPage = page; _lastCur = cur; _lastPost = post;
        Moved.Enqueue((board, post, cur, (int)n));
    }
}
