// .hack//N.S.: reads the game's choice windows (the Skip? question, Yes/No questions and other lists)
// the moment the cursor moves, like FF7 Remake's menus.
// From the decompiled vol1 code:
//   0x590200 SetChoices(window, choices, question): choices is one text with a line per choice ("Yes\nNo").
//   0x58FBD0 CursorUp(window) and 0x58FC90 CursorDown(window): move the cursor, kept at window+0x2A8,
//   wrapping over the list of items at +0x1B0..+0x1B8 (0x30 bytes each).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Choice
{
    // The two open bytes in the second row are register numbers that Volume 2's build chose differently.
    private static readonly short[] SetupPattern = {
        0x48,0x8B,0xC4,0x55,0x56,0x57,0x41,0x56,0x41,0x57,0x48,0x8D,0x68,0xA1,0x48,0x81,0xEC,0xC0,0x00,0x00,0x00,0x48,0xC7,0x45,0xCF,0xFE,0xFF,0xFF,0xFF,
        0x48,0x89,0x58,0x20,0x0F,0x29,0x70,0xC8,0x0F,0x29,0x78,0xB8,0x44,0x0F,0x29,-1,0xA8,0x44,0x0F,0x29,-1,0x98,0x48,0x8B,0x05,-1,-1,-1,-1,
        0x48,0x33,0xC4,0x48,0x89,0x45,0xEF,0x4D,0x8B,0xF0,0x48,0x8B,0xFA,0x48,0x8B,0xF1,0x48,0x8B,0x01,0x48,0x8B,0x58,0x70 };
    private static readonly short[] UpPattern = {
        0x48,0x83,0xEC,0x58,0x83,0xA9,0xA8,0x02,0x00,0x00,0x01,0x0F,0x29,0x74,0x24,0x40,0x79,-1,0x48,0x8B,0x91,0xB8,0x01,0x00,0x00,
        0x48,0xB8,0xAB,0xAA,0xAA,0xAA,0xAA,0xAA,0xAA,0x2A,0x48,0x2B,0x91,0xB0,0x01 };
    private static readonly short[] DownPattern = {
        0x40,0x53,0x48,0x83,0xEC,0x50,0xFF,0x81,0xA8,0x02,0x00,0x00,0x4C,0x8B,0xC1,0x48,0x8B,0x91,0xB8,0x01,0x00,0x00,0x33,0xDB,
        0x48,0x2B,0x91,0xB0,0x01,0x00,0x00,0x48,0xB8,0xAB,0xAA,0xAA,0xAA,0xAA,0xAA,0xAA };

    // 0x462AC0: the game over screen's step (menu/xgameover_01, state 1 = starting). 0.9.57: after a lost battle
    // the game asks whether to continue with a Yes/No whose question is part of that picture, so nothing read it
    // and a No closed the game (TheBlindOni).
    private static readonly short[] GameOverPattern = {
        0x40,0x57,0x48,0x83,0xEC,0x50,0x48,0x8B,0xF9,0x8B,0x09,0x83,0xE9,0x01,0x0F,0x84,-1,-1,-1,-1,0x83,0xE9,0x01,0x74,-1,0x83,0xF9,0x01,0x0F,0x85 };
    [Function(CallingConventions.Microsoft)] public delegate int GameOverFn(IntPtr state);
    public static long GameOverAt;
    [Function(CallingConventions.Microsoft)] public delegate void SetupFn(IntPtr window, IntPtr choices, IntPtr question);
    [Function(CallingConventions.Microsoft)] public delegate void MoveFn(IntPtr window);
    // 0x58F020 the window's own step, each frame. +0x320 is 0 while it opens, 1 open, 2 closing and 3 closed. Menus build their
    // questions beforehand and draw them unseen ("Logging out from The World." with the main menu), so only this tells
    // a question that is being asked. The same in all four volumes.
    private static readonly short[] StepPattern = {
        0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x74,0x24,0x10,0x57,0x48,0x83,0xEC,0x20,0x8B,0x81,0x20,0x03,0x00,0x00,0x48,0x8B,0xF1,0x85,0xC0,0x74,0x45,0x83,0xF8,0x02 };
    [Function(CallingConventions.Microsoft)] public delegate long StepFn(IntPtr window);
    private static bool _steps;
    private static readonly HashSet<long> Open = new();
    private static readonly Dictionary<long, string> Questions = new();
    private static readonly List<object> Keep = new();
    private static readonly Dictionary<long, string[]> Lines = new();
    public static readonly HashSet<string> RecentLines = new();
    public static long RecentAt;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long s = GameText.FindIn(module, SetupPattern), u = GameText.FindIn(module, UpPattern), d = GameText.FindIn(module, DownPattern);
        Logger.Info("Choice", $"choice window in {file}: setup {(s == 0 ? "not found" : $"0x{s - module.ToInt64():X}")}, up {(u == 0 ? "not found" : $"0x{u - module.ToInt64():X}")}, down {(d == 0 ? "not found" : $"0x{d - module.ToInt64():X}")}");
        long go = GameText.FindIn(module, GameOverPattern);
        Logger.Info("Choice", $"game over screen in {file}: {(go == 0 ? "not found" : $"0x{go - module.ToInt64():X}")}");
        if (go != 0)
        {
            IHook<GameOverFn>? h = null;
            GameOverFn f = st =>
            {
                try { if (*(int*)st == 1 && Environment.TickCount64 - GameOverAt > 5000) { GameOverAt = Environment.TickCount64; Logger.Info("Choice", "game over"); } } catch { }
                return h!.OriginalFunction(st);
            };
            h = Program.Hooks.CreateHook(f, go).Activate(); Keep.Add(f); Keep.Add(h);
        }
        if (s != 0)
        {
            IHook<SetupFn>? h = null;
            SetupFn f = (w, c, q) => { h!.OriginalFunction(w, c, q); try { OnSetup(w, c, q); } catch { } };
            h = Program.Hooks.CreateHook(f, s).Activate(); Keep.Add(f); Keep.Add(h);
        }
        long step = GameText.FindIn(module, StepPattern);
        _steps = step != 0; lock (Lines) { Open.Clear(); Questions.Clear(); }
        Logger.Info("Choice", $"choice window step in {file}: {(step == 0 ? "not found" : $"0x{step - module.ToInt64():X}")}");
        if (step != 0)
        {
            IHook<StepFn>? h = null;
            StepFn f = w => { long r = h!.OriginalFunction(w); try { OnStep(w); } catch { } return r; };
            h = Program.Hooks.CreateHook(f, step).Activate(); Keep.Add(f); Keep.Add(h);
        }
        foreach (var a in new[] { u, d })
        {
            if (a == 0) continue;
            IHook<MoveFn>? h = null;
            MoveFn f = w => { h!.OriginalFunction(w); try { OnMove(w); } catch { } };
            h = Program.Hooks.CreateHook(f, a).Activate(); Keep.Add(f); Keep.Add(h);
        }
    }

    private static void OnSetup(IntPtr w, IntPtr choices, IntPtr question)
    {
        long c = (long)choices;
        if (c < 0x10000 || c > 0x7FFFFFFEFFFF) return;
        string text = Marshal.PtrToStringUTF8(choices) ?? "";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++) lines[i] = GameText.CleanText(lines[i]);
        if (lines.Length == 0) return;
        lock (Lines) { Lines[(long)w] = lines; Polled.Remove((long)w); Silent.Remove((long)w); _lastSaid[(long)w] = *(int*)(w + 0x2A8); lock (RecentLines) { RecentLines.Clear(); foreach (var l in lines) RecentLines.Add(l); } RecentAt = Environment.TickCount64; }
        int cur = *(int*)(w + 0x2A8);
        Logger.Info("Choice", $"window 0x{(long)w:X}: {string.Join(" / ", lines)}; cursor {cur}");
        // After a game over the question is part of the picture, so it is said with the choice: "Game over.
        // Continue? Yes". Other questions are drawn as text and read as before (0.9.57 read every question here,
        // and the hidden ones the main menu builds, "Logging out from The World.", were said each time it opened).
        long qa = (long)question;
        string q = qa >= 0x10000 && qa < 0x7FFFFFFEFFFF ? (Marshal.PtrToStringUTF8(question) ?? "").Trim() : "";
        Logger.Info("Choice", $"question: {(q.Length > 0 ? q : "(none)")}");
        // The game puts up its own "Skip?" at the end of some scenes and answers it at once (0.9.58 log, the field
        // Piros sent TheBlindOni to: "Skip? Yes" read with no button pressed, over the scene's lines). Unless Start
        // was pressed just before, that window and its words are not read.
        if (q == "Skip?" && Environment.TickCount64 - Pad.StartAt > 2500)
        {
            lock (Lines) Silent.Add((long)w);
            MuteSkipUntil = Environment.TickCount64 + 3000;
            Logger.Info("Choice", "Skip? the game asked itself: not read");
            return;
        }
        bool gameOver = q.Length == 0 && Environment.TickCount64 - GameOverAt < 120000;
        if (_steps)
        {
            lock (Lines) { Questions[(long)w] = gameOver ? "Game over. Continue?" : GameText.CleanText(q); Open.Remove((long)w); }
            return;   // said by OnStep, once the window opens
        }
        if (cur >= 0 && cur < lines.Length) Focus.Post("choice", gameOver ? $"Game over. Continue? {lines[cur]}" : lines[cur], cur + 1, lines.Length, gameOver);
    }

    // The question and its first answer, in one line, when the window opens.
    private static void OnStep(IntPtr w)
    {
        int state = *(int*)(w + 0x320), cur = *(int*)(w + 0x2A8);
        string[]? lines; string? q;
        lock (Lines)
        {
            if (state is not (0 or 1)) { Open.Remove((long)w); return; }
            if (!Lines.TryGetValue((long)w, out lines) || !Open.Add((long)w) || Silent.Contains((long)w)) return;
            Questions.TryGetValue((long)w, out q);
            _lastSaid[(long)w] = cur; Polled[(long)w] = (cur, Environment.TickCount64);
        }
        lock (RecentLines) { RecentLines.Clear(); foreach (var l in lines) RecentLines.Add(l); }
        RecentAt = Environment.TickCount64;
        if (cur < 0 || cur >= lines.Length) return;
        Logger.Info("Choice", $"asked: {q} {lines[cur]}");
        Focus.Post(new FocusLine { Kind = "choice", Owner = (long)w, Context = q ?? "", Name = lines[cur], At = cur + 1, Of = lines.Length });
    }

    // Drawn text that is a choice window's question: it is said with its answer, or the window is hidden.
    public static bool IsQuestion(string drawn)
    {
        if (!_steps || drawn.Length < 4) return false;
        lock (Lines) foreach (var q in Questions.Values) if (q == drawn || (drawn.Length >= 10 && q.StartsWith(drawn, StringComparison.Ordinal))) return true;
        return false;
    }

    // Some menus move the cursor without CursorUp/CursorDown (the Chaos Gate area word list did).
    // So every pump the cursor of each window seen in the last 2 minutes is read again, with
    // ReadProcessMemory, which cannot crash the game if the window has been freed.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, out int value, IntPtr size, out IntPtr read);
    private static readonly Dictionary<long, (int Cursor, long Seen)> Polled = new();
    public static void Poll()
    {
        List<KeyValuePair<long, string[]>> wins;
        lock (Lines) wins = new List<KeyValuePair<long, string[]>>(Lines);
        long now = Environment.TickCount64;
        foreach (var kv in wins)
        {
            if (!Polled.TryGetValue(kv.Key, out var p)) { Polled[kv.Key] = (-1, now); p = (-1, now); }
            if (now - p.Seen > 120000) continue;
            if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(kv.Key + 0x2A8), out int cur, (IntPtr)4, out _)) continue;
            if (cur == p.Cursor) continue;
            bool first = p.Cursor == -1;
            Polled[kv.Key] = (cur, p.Seen);
            if (first || cur < 0 || cur >= kv.Value.Length) continue;
            lock (Lines)
            {
                if (Silent.Contains(kv.Key) || (_steps && !Open.Contains(kv.Key))) continue;
                if (_lastSaid.TryGetValue(kv.Key, out int said) && said == cur) continue;
                _lastSaid[kv.Key] = cur;
            }
            Focus.Post("choice", kv.Value[cur], cur + 1, kv.Value.Length, true);
            Logger.Info("Choice", $"cursor {cur} (seen by polling): {kv.Value[cur]}");
        }
    }
    private static readonly Dictionary<long, int> _lastSaid = new();
    private static readonly HashSet<long> Silent = new();
    public static long MuteSkipUntil;

    private static void OnMove(IntPtr w)
    {
        string[]? lines;
        lock (Lines) { Lines.TryGetValue((long)w, out lines); if (Silent.Contains((long)w) || (_steps && !Open.Contains((long)w))) lines = null; }
        if (lines == null) return;
        int cur = *(int*)(w + 0x2A8);
        if (cur >= 0 && cur < lines.Length) { Focus.Post("choice", lines[cur], cur + 1, lines.Length, true); Logger.Info("Choice", $"cursor {cur}: {lines[cur]}"); lock (Lines) _lastSaid[(long)w] = cur; }
    }
}
