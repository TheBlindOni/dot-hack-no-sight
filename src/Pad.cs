// .hack//N.S.: controller layer. Hold R2 and press another button.
// The game reads every controller button, through one of three readers: XInput (Xbox style), Steam Input
// (used for PS4/PS5 and others through Steam), or DirectInput. The XInput reader (vol1 0x6A56B0) and the
// Steam reader (vol1 0x123E80) both write the same internal PlayStation 2 style bits:
//   Select 0x1, Start 0x2, L1 0x40, R1 0x80, Triangle 0x100, Circle 0x200, Cross 0x400, Square 0x800,
//   L2 0x1000, R2 0x2000, L3 0x4000, R3 0x8000.
// Both are hooked as each part loads; right after they fill the bits, the mod takes out R2 and its chords,
// so the game never reacts to them. (R2's own use, a first person view, is no help without sight.)
//   R2 + Circle    next target          R2 + Square   previous target
//   R2 + Triangle  say the target again R2 + Cross    beacon on or off
//   R2 + R1        next kind of target  R2 + L1       previous kind
//   R2 + Start     3D audio (as F9)
//   R2 + Down      read the next line of the screen   R2 + Up   the line before
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Pad
{
    public enum Cmd { Next, Previous, Repeat, Beacon, NextKind, PreviousKind, Audio3D, LineNext, LinePrevious, Describe, DescribeToggle, Status }
    public static readonly ConcurrentQueue<Cmd> Commands = new();

    private const uint R2 = 0x2000, Select = 0x1, Start = 0x2, Up = 0x4, Right = 0x8, Down = 0x10, Left = 0x20, L1 = 0x40, R1 = 0x80, Tri = 0x100, Cir = 0x200, Cro = 0x400, Squ = 0x800;
    private static readonly (uint Bit, Cmd Cmd)[] Chords =
        { (Cir, Cmd.Next), (Squ, Cmd.Previous), (Tri, Cmd.Repeat), (Cro, Cmd.Beacon), (R1, Cmd.NextKind), (L1, Cmd.PreviousKind), (Start, Cmd.Audio3D), (Down, Cmd.LineNext), (Up, Cmd.LinePrevious), (Right, Cmd.Describe), (Left, Cmd.DescribeToggle), (Select, Cmd.Status) };

    private static readonly short[] SteamFill = { 0xC7,0x02,0x00,0x00,0x00,0x00,0xB9,0x00,0x01,0x00,0x00,0x80,0x3D,-1,-1,-1,-1,0x01,0x4C,0x8B,0xCA,0x8B,0x02,0x0F,0x44,0xC1,0x89,0x02,0x80,0x3D,-1,-1,-1,-1,0x01,0x75,0x06,0x81,0x0A,0x00,0x02,0x00,0x00 };
    private static readonly short[] XinputFill = { 0xF6,0x41,0x04,0x20,0x4C,0x8B,0xC2,0x4C,0x8B,0xC9,0x74,0x03,0x83,0x0A,0x01,0xF6,0x41,0x04,0x10,0x74,0x03,0x83,0x0A,0x02,0xF6,0x41,0x04,0x01,0x74,0x03,0x83,0x0A,0x04,0xF6,0x41,0x04,0x08,0x74,0x03,0x83,0x0A,0x08 };

    [Function(CallingConventions.Microsoft)] public delegate void FillFn(IntPtr source, IntPtr state);
    private static readonly List<object> Keep = new();

    private sealed class Track { public bool Held, Used; public long DownAt; public uint Hide, Prev; public int Tap; }
    private static readonly Dictionary<long, Track> Tracks = new();

    public static void Attach(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        foreach (var (name, pat) in new[] { ("Steam", SteamFill), ("XInput", XinputFill) })
        {
            long addr = GameText.FindIn(module, pat);
            if (addr == 0) { Logger.Info("Pad", $"{name} controller reader not found in {file}"); continue; }
            IHook<FillFn>? hook = null;
            FillFn detour = (src, state) =>
            {
                hook!.OriginalFunction(src, state);
                try { if (state != IntPtr.Zero) Filter((uint*)state); } catch { }
            };
            hook = Program.Hooks.CreateHook(detour, addr).Activate();
            Keep.Add(detour); Keep.Add(hook);
            Logger.Info("Pad", $"{name} controller reader in {file} at offset 0x{addr - module.ToInt64():X}: hold R2 plus a button");
        }
    }

    // Debug autopilot (F12): pushes the left stick toward a world direction, turned into the camera's frame.
    public static long PressedAt, StartAt;
    public static volatile bool AutoOn, Free; public static float AutoX, AutoY; public static int AutoSignY = 1;
    private static void Steer(uint* bits)
    {
        if (!AutoOn || !Free) return;   // never in scenes, menus or choices
        int ux = ((int*)bits)[1], uy = ((int*)bits)[2];
        if (ux * ux + uy * uy > 40 * 40) return;   // the player's own stick wins
        if ((*bits & 0x3C) != 0) return;            // so does the d-pad
        if (!World.CameraFacing(out float a, out float b)) return;
        float dx = AutoX, dy = AutoY, l = MathF.Sqrt(dx * dx + dy * dy);
        if (l < 1e-3f) return;
        dx /= l; dy /= l;
        int lx = (int)MathF.Round(127f * (dx * b - dy * a)), ly = (int)MathF.Round(127f * (dx * a + dy * b)) * AutoSignY;
        ((int*)bits)[1] = Math.Clamp(lx, -127, 127); ((int*)bits)[2] = Math.Clamp(ly, -127, 127);
    }

    private static void Filter(uint* bits)
    {
        Steer(bits);
        Track t;
        lock (Tracks) { if (!Tracks.TryGetValue((long)bits, out t!)) { t = new Track(); Tracks[(long)bits] = t; } }
        uint now = *bits, pressed = now & ~t.Prev;
        t.Prev = now;
        long ms = Environment.TickCount64;
        // A button the game gets (not a mod chord): the player is moving on, so the speech can be cut.
        if ((pressed & ~R2) != 0 && (now & R2) == 0) PressedAt = ms;
        if ((pressed & Start) != 0 && (now & R2) == 0) StartAt = ms;   // the game's own Start: a scene's Skip? was asked for
        // The mod's button is R2. In .hack//G.U. R2 only switches to a first person view that can't be walked in,
        // so the game never sees R2: held, it turns the face buttons, the shoulders and the d-pad into the mod's.
        if ((now & R2) != 0)
        {
            // Holding R2, the stick buttons and L2 are the mod's too:
            // a stray L3 or R3 click reached the game and could switch the camera mode.
            t.Hide |= now & (0x1000u | 0x4000u | 0x8000u);
            if (!t.Held) { t.Held = true; t.DownAt = ms; t.Used = false; }
            foreach (var (b, c) in Chords)
                if ((pressed & b) != 0) { t.Used = true; t.Hide |= b; Commands.Enqueue(c); }
            *bits = now & ~(R2 | t.Hide);
        }
        else
        {
            t.Held = false;
            t.Hide &= now;                                  // keep hiding chord buttons until they are let go
            *bits = now & ~t.Hide;
        }
    }
}
