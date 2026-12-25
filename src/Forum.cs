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
    private static readonly short[] UpdatePattern4 = { 0x48,0x89,0x5C,0x24,0x20,0x55,0x56,0x41,0x54,0x41,0x55,0x41,0x57,0x48,0x83,0xEC,0x70,0x0F,0x29,0x74,0x24,0x60 };   // Volume 4
    [Function(CallingConventions.Microsoft)] public delegate long UpdateFn(IntPtr page, ulong pad);
    private static readonly List<object> Keep = new();
    private static int _lastCur = -2, _lastPost = -2; private static long _lastPage;
    public static long ActiveAt;
    public static readonly ConcurrentQueue<(int Board, int Post, int Row, int Rows)> Moved = new();

    // The list of threads, before one is opened (Volume 1 0x25ACE0, class BBS_CTRL, the same in all four volumes and in both
    // the Community Forum and the official one): +0xE2 what it's doing (0 opening, 1 choosing, 2 a thread is open), +0xE4 the
    // thread under the cursor, +0xE6 how many, +0x108 the threads, each a page as below, +0x164 the board.
    private static readonly short[] ThreadsPattern = { 0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x6C,0x24,0x10,0x48,0x89,0x74,0x24,0x18,0x57,0x48,0x83,0xEC,0x20,0xFF,0x81,0xEC,0x00,0x00,0x00 };
    private static int _lastThread = -1; private static long _lastBoard, _threadsAt;
    private static void OnThreads(IntPtr p)
    {
        long c = (long)p, now = Environment.TickCount64;
        if (now - _threadsAt > 1500) _lastBoard = 0;
        _threadsAt = now;
        if (*(short*)(c + 0xE2) == 2) { _lastBoard = 0; return; }   // back from a thread, its title is said again
        int cur = *(short*)(c + 0xE4), n = *(short*)(c + 0xE6); long v = *(long*)(c + 0x108), e = *(long*)(c + 0x110);
        if (n <= 0 || cur < 0 || cur >= n || !Ptr(v) || (e - v) / 8 <= cur) return;
        long page = *(long*)(v + cur * 8L); if (!Ptr(page)) return;
        long rows = *(long*)(page + 0x20); if (!Ptr(rows)) return;
        long row = *(long*)rows; if (!Ptr(row)) return;
        long entry = *(long*)(row + 0x18); if (!Ptr(entry)) return;
        int post = *(int*)entry;
        if (c == _lastBoard && post == _lastThread) return;
        _lastBoard = c; _lastThread = post;
        Moved.Enqueue((*(int*)(c + 0x164), post, cur, n));
    }

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long t = Layout.Of(file) == null ? 0 : GameText.FindIn(module, ThreadsPattern);
        Logger.Info("Forum", $"thread list in {file}: {(t == 0 ? "not found" : $"0x{t - module.ToInt64():X}")}");
        if (t != 0)
        {
            IHook<UpdateFn>? ht = null;
            UpdateFn ft = (c, pad) => { long r = ht!.OriginalFunction(c, pad); try { OnThreads(c); } catch { } return r; };
            ht = Program.Hooks.CreateHook(ft, t).Activate(); Keep.Add(ft); Keep.Add(ht);
        }
        long p = GameText.FindIn(module, UpdatePattern);
        if (p == 0) p = GameText.FindIn(module, UpdatePattern4);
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
