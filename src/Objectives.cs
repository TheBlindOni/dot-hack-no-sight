// .hack//N.S.: story objectives ("blue circles"), found from the game's own event checks.
// From the decompiled vol1 code: event scripts wait for the player to reach a place by calling, every frame,
//   0x387A10 AtPlace(place, shape, radius, inside)
// place indexes a table of 0x1C-byte records at 0xAF13B0: +0 area kind (must equal int +0xC of the object in
// global 0xF82CA0), +4/+6/+8 area numbers, +0xC/+0x10/+0x14 area words (fields and dungeons), +0x18 the point.
// The point's world position comes from 0x6731C0 PointPosition(*(global 0xF84C10), point, out vec4); w = 100000
// means none. shape < 0 is a sphere of the given radius, shape >= 4 a box; inside = 1 means the event fires
// when the player is inside it, so that place is where the story wants him to go.
// Every place checked in the last 3 seconds is offered as an "objective" target.
using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Objectives
{
    private static readonly short[] CheckPattern = {
        0x48,0x89,0x5C,0x24,0x18,0x48,0x89,0x74,0x24,0x20,0x57,0x48,0x83,0xEC,0x70,0x48,0x8B,0x05,-1,-1,-1,-1,
        0x48,0x33,0xC4,0x48,0x89,0x44,0x24,0x30,0x48,0x63,0xDA,0x41,0x0F,0xB6,0xF9 };
    private static readonly short[] CheckPattern2 = { 0x40,0x53,0x57,0x41,0x54,0x48,0x81,0xEC,0x90,0x00,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4 };
    private static readonly short[] CheckPattern3 = { 0x40,0x57,0x41,0x55,0x48,0x81,0xEC,0x98,0x00,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4 };
    private static readonly short[] CheckPattern4 = { 0x40,0x55,0x56,0x57,0x48,0x83,0xEC,0x60,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x44,0x24,0x50 };
    [Function(CallingConventions.Microsoft)] public delegate long CheckFn(int place, int shape, int radius, byte inside);
    // Volumes 3 and 4 pass two more values. They are handed on untouched: a hook that leaves them out breaks the check.
    [Function(CallingConventions.Microsoft)] public delegate long CheckFn6(int place, int shape, int radius, byte inside, long extra, byte extra2);
    [Function(CallingConventions.Microsoft)] public delegate long PosFn(IntPtr holder, int point, float* vec);
    private static readonly List<object> Keep = new();
    private static PosFn? _pos; private static long _posPtr;
    private static long _table, _state, _holder;

    private sealed class Place { public int Id; public float X, Y, Z; public int Radius; public int Floor = -1; public long Seen, First; public bool Logged; }
    public static int RadiusOf(int thingId) { lock (Gate) return Places.TryGetValue(thingId - 900000, out var p) ? p.Radius : 0; }
    public static long FirstSeen(int thingId) { lock (Gate) return Places.TryGetValue(thingId - 900000, out var p) ? p.First : 0; }
    private static readonly Dictionary<int, Place> Places = new();
    private static readonly object Gate = new();

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long m = module.ToInt64();
        long p = GameText.FindIn(module, Layout.Now.Volume switch { 2 => CheckPattern2, 3 => CheckPattern3, 4 => CheckPattern4, _ => CheckPattern });
        Logger.Info("Goal", $"event place check in {file}: {(p == 0 ? "not found" : $"0x{p - m:X}")}");
        if (p == 0) return;
        if (Layout.Now.Volume == 1 && p - m != 0x387A10) { Logger.Info("Goal", "different build, objectives not used"); return; }
        long g = m + Layout.Now.PointPosition; byte* b = (byte*)g;
        if (!(b[0] == 0x48 && b[1] == 0x89 && b[2] == 0x5C && b[0x15] == 0x48 && b[0x16] == 0x63 && b[0x17] == 0xF2)) { Logger.Info("Goal", "point position function not where expected"); return; }
        _pos = Marshal.GetDelegateForFunctionPointer<PosFn>((IntPtr)g); _posPtr = g;
        _table = m + Layout.Now.Places; _state = m + Layout.Now.State; _holder = m + Layout.Now.Holder;
        if (Layout.Now.Volume >= 3)
        {
            IHook<CheckFn6>? h6 = null;
            CheckFn6 f6 = (place, shape, radius, inside, x, y) => { long r = h6!.OriginalFunction(place, shape, radius, inside, x, y); After(place, shape, radius, inside, r); return r; };
            h6 = Program.Hooks.CreateHook(f6, p).Activate(); Keep.Add(f6); Keep.Add(h6);
            return;
        }
        IHook<CheckFn>? h = null;
        CheckFn f = (place, shape, radius, inside) =>
        {
            long r = h!.OriginalFunction(place, shape, radius, inside);
            After(place, shape, radius, inside, r);
            return r;
        };
        h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
    }
    private static void After(int place, int shape, int radius, byte inside, long r)
    {
        try { Seen(place, shape, radius, inside, r); if (inside == 1 && (shape < 0 || shape >= 4)) Note(place, radius); } catch (Exception e) { Why(place, "error " + e.GetType().Name + ": " + e.Message); }
    }

    public static void Unloaded() { _pos = null; lock (Gate) Places.Clear(); }

    // Runs on the game's thread, inside the game's own check, so its objects are alive.
    private static void Note(int place, int radius)
    {
        if (_pos == null || _posPtr == 0) { Why(place, "no point function"); return; }
        if (place < 0 || place >= Layout.Now.PlaceCount) return;
        long now = Environment.TickCount64;
        lock (Gate) { if (Places.TryGetValue(place, out var known) && now - known.Seen < 500) { known.Seen = now; return; } }
        long state = *(long*)_state, holder = *(long*)_holder;
        if (state < 0x10000 || holder < 0x10000) { Why(place, $"game state not ready ({state:X}, {holder:X})"); return; }
        byte* rec = (byte*)(_table + (long)place * 0x1C);
        int kind = *(int*)rec;
        if (kind != *(int*)(state + 0xC)) { Why(place, $"area kind {kind} is not the current {*(int*)(state + 0xC)}"); return; }
        if (kind - 3u < 2)
        {
            if (*(int*)(rec + 0xC) != -1)
            {
                // 0.5.5 dropped Mac Anu's Harbor places here as "other area words". Now the words are only logged,
                // and the place is used if the game gives its point a position.
                if (*(int*)(rec + 0xC) != *(int*)(holder + Layout.Now.Words) || *(int*)(rec + 0x10) != *(int*)(holder + Layout.Now.Words + 4) || *(int*)(rec + 0x14) != *(int*)(holder + Layout.Now.Words + 8) || *(short*)(rec + 6) != *(short*)(state + 0x12))
                    Why(place, $"kind {kind}, words {*(int*)(rec + 0xC)}/{*(int*)(rec + 0x10)}/{*(int*)(rec + 0x14)} vs current {*(int*)(holder + Layout.Now.Words)}/{*(int*)(holder + Layout.Now.Words + 4)}/{*(int*)(holder + Layout.Now.Words + 8)}, floor {*(short*)(rec + 6)} vs {*(short*)(state + 0x12)}, point {*(int*)(rec + 0x18)} (trying anyway)");
            }
        }
        else if (*(short*)(rec + 4) != *(short*)(state + 0x10) || *(short*)(rec + 6) != *(short*)(state + 0x12) || *(short*)(rec + 8) != *(short*)(state + 0x14))
        { Why(place, $"area {*(short*)(rec + 4)}/{*(short*)(rec + 6)}/{*(short*)(rec + 8)} is not the current {*(short*)(state + 0x10)}/{*(short*)(state + 0x12)}/{*(short*)(state + 0x14)}"); return; }
        int point = *(int*)(rec + 0x18);
        if (point < 0) { Why(place, "no point"); return; }
        float* v = stackalloc float[4];
        // The game starts the vector with z = 100000 and treats a z still at 100000 as "no such point".
        v[0] = v[1] = 0; v[2] = 100000f; v[3] = 1f;
        ((delegate* unmanaged<long, int, float*, long>)_posPtr)(holder, point, v);
        if (v[2] == 100000f) { Why(place, "point has no position"); return; }
        lock (Gate)
        {
            if (!Places.TryGetValue(place, out var pl)) Places[place] = pl = new Place { Id = place, First = now };
            pl.X = v[0]; pl.Y = v[1]; pl.Z = v[2]; pl.Radius = radius; pl.Seen = now;
            pl.Floor = kind - 3u < 2 ? *(short*)(rec + 6) : -1;   // fields and dungeons: the place's own floor
        }
        Why(place, $"used: point {point} at {v[0]:0} {v[1]:0} {v[2]:0}");
    }

    // Diagnostics: every kind of check is logged once, and why a place was not used.
    private static readonly HashSet<long> Logged = new();
    private static void Seen(int place, int shape, int radius, byte inside, long r)
    {
        long k = ((long)place << 20) ^ ((long)(shape & 0xFF) << 12) ^ ((long)inside << 8);
        lock (Logged) { if (!Logged.Add(k)) return; }
        Logger.Info("Goal", $"event checks place {place}, shape {shape}, radius {radius}, inside {inside}: {(r & 0xFF) != 0}");
    }
    private static void Why(int place, string why)
    {
        lock (Logged) { if (!Logged.Add(0x7000000000000000L | ((long)why.GetHashCode() << 16) ^ (uint)place)) return; }
        Logger.Info("Goal", $"place {place} not used: {why}");
    }

    // Places the story is waiting for the player to reach, as targets.
    public static List<Thing> Current()
    {
        var list = new List<Thing>();
        long now = Environment.TickCount64;
        lock (Gate)
        {
            // While the story waits at a place checked with radius -1 (a story step), the radius 0 places are
            // hints and traps ("This isn't the Harbor District") and are left out of the list.
            bool story = Places.Values.Any(q => now - q.Seen <= 8000 && q.Radius == -1);
            foreach (var pl in Places.Values)
            {
                if (now - pl.Seen > 8000) continue;
                if (story && pl.Radius != -1) continue;   // the checks pause during scenes and menus
                if (!pl.Logged) { pl.Logged = true; Logger.Info("Goal", $"objective place {pl.Id} at {pl.X:0} {pl.Y:0} {pl.Z:0}, radius {pl.Radius}"); }
                list.Add(new Thing { Address = IntPtr.Zero, Class = "Objective", Kind = Kind.Objective, X = pl.X, Y = pl.Y, Z = pl.Z, Seen = pl.Seen, Id = 900000 + pl.Id, Label = "objective", Floor = pl.Floor });
            }
        }
        return list;
    }
}
