// .hack//N.S.: field and dungeon routing over the game's own area map.
// From the decompiled vol1 code: fields and dungeons are built from 16 m (1600 unit) square pieces on a
// 40 by 40 grid with up to 5 floors. The map object is *(global 0xF84C10) + 0xC48:
//   map+0x2B0    short [40][40][5]  piece type per cell (0 = nothing there)
//   map+0x4130   byte  [40][40][5]  piece turn
//   map+0x4A630  short [40][40][5]  room number per cell
//   cell (x, y) covers world x in [x*1600, x*1600+1600), y likewise; its centre is x*1600+800.
// The current floor is short +0x12 of the object in global 0xF82CA0 (FUN_18019E580).
// FUN_1802F7D80 (monsters wandering to a random neighbouring cell) treats side-by-side pieces as connected,
// so routes go piece to piece through the middle of the shared side. If the player can't get through a side
// (stuck for a while), that side is marked closed and the route is planned again.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static unsafe class TileNav
{
    private static readonly short[] FloorPattern = { 0x48, 0x8B, 0x05, -1, -1, -1, -1, 0x0F, 0xB7, 0x40, 0x12, 0xC3 };
    private static long _stateG, _mapG;
    private const int N = 40, F = 5;
    private const float Size = 1600f;

    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, void* buf, IntPtr size, out IntPtr read);
    private static bool Read(long addr, void* buf, int size) => addr > 0x10000 && ReadProcessMemory((IntPtr)(-1), (IntPtr)addr, buf, (IntPtr)size, out var r) && (long)r == size;

    public static void Install(string file, IntPtr module)
    {
        _stateG = _mapG = 0;
        long p = GameText.FindIn(module, FloorPattern);
        if (p == 0) { Logger.Info("Tiles", $"area map not found in {file}"); return; }
        long g = p + 7 + *(int*)(p + 3);
        long m = module.ToInt64();
        if (g - m != Layout.Now.State) { Logger.Info("Tiles", $"area map globals look different in {file} (0x{g - m:X}), not used"); return; }
        _stateG = g; _mapG = m + Layout.Now.Holder;
        HitNav.SetDungeonGlobal(m + Layout.Now.Dungeon);
        HitNav.SetListGlobals(m + Layout.Now.HitHead, m + Layout.Now.HitTail);
        Combat.SetState(g); Trails.SetState(g);
        Logger.Info("Tiles", $"area map in {file}: state 0x{_stateG - m:X}, map holder 0x{_mapG - m:X}");
    }

    public static void Unloaded() { HitNav.SetDungeonGlobal(0); _stateG = _mapG = 0; Combat.SetState(0); Trails.Save(); Trails.SetState(0); }

    private static readonly short[] Types = new short[N * N * F];
    private static readonly byte[] Turns = new byte[N * N * F];
    private static readonly short[] Rooms = new short[N * N * F];
    private static long _dumpedMap = -1; private static int _dumpedFloor = -1;
    private static readonly Dictionary<long, long> Closed = new(); // (floor, cell a, cell b) sides found blocked, and when
    private static long _closedMap;

    private static bool Load(out int floor, out long map, out string why)
    {
        floor = 0; map = 0; why = "";
        if (_mapG == 0) { why = "no area map"; return false; }
        long holder, state, mp = 0; short fl;
        bool ok = Read(_mapG, &holder, 8) && Read(holder + Layout.Now.Map, &mp, 8);
        map = mp;
        if (!ok || map < 0x10000) { why = "not in a field or dungeon"; return false; }
        if (!Read(_stateG, &state, 8) || !Read(state + 0x12, &fl, 2)) { why = "floor unknown"; return false; }
        floor = fl < 0 || fl >= F ? 0 : fl; CurrentFloor = floor;
        fixed (short* t = Types) if (!Read(map + Layout.Now.Types, t, N * N * F * 2)) { why = "map unreadable"; return false; }
        fixed (byte* r = Turns) Read(map + Layout.Now.Turns, r, N * N * F);
        fixed (short* r = Rooms) Read(map + Layout.Now.Rooms, r, N * N * F * 2);
        if (map != _closedMap) { Closed.Clear(); Hard.Clear(); Times.Clear(); _closedMap = map; }
        try { HitNav.DungeonLoaded(map ^ ((long)floor << 56)); } catch { }
        if (map != _dumpedMap) { _dumpedMap = map; _dumpedFloor = floor; for (int d = 0; d < F; d++) Dump(d); }
        return true;
    }

    private static int I(int x, int y, int f) => x * N * F + y * F + f;
    // Broken corridor pieces, crossed only by Warp Point (Spiral Dungeon, 0.9.36 map): 69 to 6C across the middle of
    // corridors running east-west, 71 to 74 north-south. The warps on each side do the crossing.
    private static bool Gap(int x, int y, int f) { short t = Types[I(x, y, f)]; return (t >= 0x69 && t <= 0x6C) || (t >= 0x71 && t <= 0x74); }
    private static bool Has(int x, int y, int f) => f >= 0 && f < F && x >= 0 && y >= 0 && x < N && y < N && Types[I(x, y, f)] != 0;

    private static void Dump(int f)
    {
        int count = 0;
        var sb = new System.Text.StringBuilder();
        for (int y = N - 1; y >= 0; y--)
        {
            bool any = false; var row = new System.Text.StringBuilder();
            for (int x = 0; x < N; x++)
            {
                int i = I(x, y, f);
                if (Types[i] == 0) row.Append(" .......");
                else { any = true; count++; row.Append($" {Types[i]:X2}:{Turns[i]:X1}:{Rooms[i]:X2}"); }
            }
            if (any) sb.Append($"\n  y{y,2}:{row}");
        }
        if (count == 0) return;
        Logger.Info("Tiles", $"floor {f}: {count} pieces (type:turn:room per cell, x 0 to 39){sb}");
    }

    // A side closed by the stuck check opens again after 3 minutes: a fight or a crowd can look like a wall.
    // A side found blocked 3 times (a locked Steam Door, a wall the map doesn't show) stays closed for 10 minutes
    // and isn't opened again when no way is left: 0.9.1 looped between the same two sides in the King Chim Chim
    // dungeon for minutes, reopening and re-closing them.
    private static readonly Dictionary<long, int> Times = new();
    private static readonly Dictionary<long, long> Hard = new();
    private static bool IsClosed(long side) =>
        (Hard.TryGetValue(side, out long h) && Environment.TickCount64 - h < 600000) ||
        (Closed.TryGetValue(side, out long at) && Environment.TickCount64 - at < 180000);
    private static void MarkClosed(long side)
    {
        Closed[side] = Environment.TickCount64;
        Times[side] = Times.TryGetValue(side, out int n) ? n + 1 : 1;
        // A side that has really been walked through (a trail crosses it) is a doorway: never kept closed.
        bool walked = false;
        try { walked = Trails.CellLinks(Size, N).Links.Contains(side & ((1L << 40) - 1)); } catch { }
        // ...unless the player keeps getting stuck there: the walk was on the other level (the foot of a cliff
        // under the plateau he is now on top of). 0.9.7 kept sending him into the same cliff edge for minutes.
        if (walked && Times[side] < 3) { Closed.Remove(side); Logger.Info("Tiles", "that side has been walked through before: not closed yet"); return; }
        if (Times[side] >= 3) { Hard[side] = Environment.TickCount64; Logger.Info("Tiles", "that side has been blocked 3 times: kept closed for 10 minutes"); }
    }

    public static int CurrentFloor { get; private set; } = -1;
    public static (int X, int Y) CellOf(float x, float y) => ((int)MathF.Floor(x / Size), (int)MathF.Floor(y / Size));
    private static long Side(int f, int a, int b) => ((long)f << 40) | ((long)Math.Min(a, b) << 20) | (long)Math.Max(a, b);

    // Marks the side between the player's cell and the next cell of the route as closed.
    public static void CloseSide(float px, float py, float nx, float ny)
    {
        var (ax, ay) = CellOf(px, py); var (bx, by) = CellOf(nx, ny);
        if (!Load(out int f, out _, out string why))
        {
            if (why != "not in a field or dungeon" || !LoadField(out _)) return;
            (ax, ay) = NearestGround(px, py); (bx, by) = NearestGround(nx, ny);
            if (ax < 0 || bx < 0 || (ax == bx && ay == by)) return;
            MarkClosed(Side(7, ax * N + ay, bx * N + by));
            Logger.Info("Tiles", $"field: way between cells {ax},{ay} and {bx},{by} marked closed");
            return;
        }
        if (Math.Abs(ax - bx) + Math.Abs(ay - by) != 1) return;
        if (!Has(ax, ay, f) || !Has(bx, by, f)) return;
        // Two pieces of the same room have no wall between them: what stopped the player was a fight, a party
        // member or a pause (0.9.35 closed two sides inside room 0F of the Spiral Dungeon).
        if (Rooms[I(ax, ay, f)] == Rooms[I(bx, by, f)] && Rooms[I(ax, ay, f)] < 0x40) { Logger.Info("Tiles", $"held up inside room {Rooms[I(ax, ay, f)]:X2} at {ax},{ay}: not a wall"); return; }
        MarkClosed(Side(f, ax * N + ay, bx * N + by));
        Logger.Info("Tiles", $"side between cells {ax},{ay} and {bx},{by} on floor {f} marked closed");
    }

    private static readonly int[] DX = { 1, -1, 0, 0 }, DY = { 0, 0, 1, -1 };

    // Route points (middle of each shared side, then the target), or null.
    // Floors: a dungeon's floors share the 40 by 40 grid but are separate places. Each floor has special rooms
    // marked by the piece turn byte: 1 the entrance, 2 the goal room, 5 the way down (a ramp, types 5E to 63)
    // and 6 the way up (the ramp you arrive by, types 64 to 67). The ramp's open side leads off the map into a
    // short slope (where a Platform stands) and walking on loads the next floor.
    // So a target on another floor is reached by routing to the way down (or up) and walking out past its end.
    private const byte TurnDown = 5, TurnUp = 6;
    public static volatile List<(float X, float Y)> Platforms = new();
    // Dungeon Warp Points (ccGobjGimWarpPoint): stepping onto one moves the party elsewhere on the floor. Which
    // warp leads where is learned the first time each is used (the player jumps more than 15 m at once right after
    // standing on it) and kept per dungeon in Warps\<area>.txt: floor, from cell, to cell, the warp's position.
    // The map route then uses known warps as steps, so a floor split into islands (the Spiral Dungeon) has routes.
    private static readonly List<(int F, int From, int To, float WX, float WY)> WarpLinks = new();
    private static string _warpKey = "";
    private static string WarpDir => Path.Combine(Path.GetDirectoryName(typeof(TileNav).Assembly.Location) ?? ".", "Warps");
    private static void WarpLoad(string key)
    {
        if (key == _warpKey) return;
        _warpKey = key; WarpLinks.Clear();
        try
        {
            string f = Path.Combine(WarpDir, key + ".txt");
            if (!File.Exists(f)) return;
            foreach (var l in File.ReadAllLines(f))
            {
                var p = l.Split('\t');
                if (p.Length >= 5) WarpLinks.Add((int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), float.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[4], System.Globalization.CultureInfo.InvariantCulture)));
            }
            Logger.Info("Tiles", $"{WarpLinks.Count} known warps for {key}");
        }
        catch (Exception e) { Logger.Error("Tiles", "warps: " + e.Message); }
    }
    public static void WarpUsed(float wx, float wy, float fromX, float fromY, float toX, float toY)
    {
        if (!Load(out int f, out _, out _)) return;
        string key = ""; try { key = Trails.AreaKey(); } catch { }
        if (key.Length == 0) return;
        WarpLoad(key);
        var (ax, ay) = CellOf(fromX, fromY); var (bx, by) = CellOf(toX, toY);
        int from = ax * N + ay, to = bx * N + by;
        if (WarpLinks.Any(w => w.F == f && w.From == from && MathF.Abs(w.WX - wx) < 300 && MathF.Abs(w.WY - wy) < 300)) return;
        WarpLinks.Add((f, from, to, wx, wy));
        Logger.Info("Tiles", $"learned warp on floor {f}: {ax},{ay} (warp at {wx:0} {wy:0}) to {bx},{by}");
        try
        {
            Directory.CreateDirectory(WarpDir);
            File.WriteAllLines(Path.Combine(WarpDir, key + ".txt"), WarpLinks.Select(w => string.Join("\t", w.F, w.From, w.To,
                w.WX.ToString("0", System.Globalization.CultureInfo.InvariantCulture), w.WY.ToString("0", System.Globalization.CultureInfo.InvariantCulture))));
        }
        catch (Exception e) { Logger.Error("Tiles", "warps: " + e.Message); }
    }
    private static int _lastFloor = -1;
    // Outdoor fields have no dungeon map: *(holder + 0xC30) is the field object instead (FUN_18042F880 places
    // things with it). Per 16 m cell (x * 40 + y) it keeps:
    //   *(field + 0xD50)  byte [1600][3]  the minimap piece at each height level (0, 1, 2); 0 = nothing there
    //   *(field + 0xD58)  byte [1600][3]  the minimap's second layer: bridges (first byte drawn)
    //   field + 0x298E8   byte [40][40]   the zone (part of the field) the cell belongs to
    // FUN_18042CE30 draws the field minimap from exactly these: every non-zero D50 byte is a piece of ground
    // (1 is a full square, the others are its edges, corners and slopes, turned four ways), then D58 on top.
    // Up to 0.8.0 only the 1s were read, which left just the middles of the islands and sent routes across
    // the water between them. Now every piece counts, bridges join cells at any height, and next-door cells
    // at different heights join only at a high cost (a slope, or a cliff the stuck check closes).
    // A step the player has really walked between two cells (Trails.cs) always joins them, cheaply.
    private static readonly byte[] FieldGround = new byte[N * N * 3];
    private static readonly byte[] FieldBridge = new byte[N * N * 3];
    private static readonly byte[] FieldZone = new byte[N * N];
    private static long _fieldDumped;
    private static bool LoadField(out string why)
    {
        why = "not in a field or dungeon";
        long holder = 0, fld = 0, g = 0, br = 0;
        if (_mapG == 0 || !Read(_mapG, &holder, 8) || !Read(holder + Layout.Now.Field, &fld, 8) || fld < 0x10000) return false;
        if (!Read(fld + Layout.Now.Ground, &g, 8) || g < 0x10000) { why = "field ground map unreadable"; return false; }
        fixed (byte* p = FieldGround) if (!Read(g, p, N * N * 3)) { why = "field ground map unreadable"; return false; }
        Array.Clear(FieldBridge);
        if (Read(fld + Layout.Now.Bridges, &br, 8) && br >= 0x10000) fixed (byte* p = FieldBridge) if (!Read(br, p, N * N * 3)) Array.Clear(FieldBridge);
        fixed (byte* p = FieldZone) Read(fld + Layout.Now.Zone, p, N * N);
        if (fld != _closedMap) { Closed.Clear(); Hard.Clear(); Times.Clear(); _closedMap = fld; }
        try { HitNav.FieldLoaded(fld); } catch { }   // does nothing when this field is already read
        if (fld != _fieldDumped)
        {
            _fieldDumped = fld;
            int count = 0, bridges = 0; var sb = new System.Text.StringBuilder();
            for (int y = N - 1; y >= 0; y--)
            {
                bool any = false; var row = new System.Text.StringBuilder();
                for (int x = 0; x < N; x++)
                {
                    int c = (x * N + y) * 3;
                    bool has = FieldGround[c] != 0 || FieldGround[c + 1] != 0 || FieldGround[c + 2] != 0;
                    bool bri = FieldBridge[c] != 0 || FieldBridge[c + 1] != 0 || FieldBridge[c + 2] != 0;
                    if (!has && !bri) { row.Append(" ............."); continue; }
                    any = true; if (has) count++; if (bri) bridges++;
                    row.Append($" {FieldGround[c]:X2}{FieldGround[c + 1]:X2}{FieldGround[c + 2]:X2}{(bri ? 'b' : '.')}{FieldBridge[c]:X2}{FieldBridge[c + 1]:X2}{FieldBridge[c + 2]:X2}");
                }
                if (any) sb.Append($"\n  y{y,2}:{row}");
            }
            Logger.Info("Tiles", $"field: {count} cells with ground, {bridges} with bridges (level 0,1,2 pieces then b and bridge piece, x 0 to 39){sb}");
        }
        return true;
    }
    // The ground cell nearest a point (the point's own cell if it has ground), or -1 if none within 5 cells.
    private static (int X, int Y) NearestGround(float px, float py, HashSet<int>? walked = null)
    {
        var (cx, cy) = CellOf(px, py);
        if (FieldHas(cx, cy) || (walked != null && walked.Contains(cx * N + cy))) return (cx, cy);
        int bx = -1, by = -1; float best = float.MaxValue;
        for (int x = Math.Max(0, cx - 5); x <= Math.Min(N - 1, cx + 5); x++)
            for (int y = Math.Max(0, cy - 5); y <= Math.Min(N - 1, cy + 5); y++)
            {
                if (!FieldHas(x, y) && (walked == null || !walked.Contains(x * N + y))) continue;
                float dx = x * Size + Size / 2 - px, dy = y * Size + Size / 2 - py, d = dx * dx + dy * dy;
                if (d < best) { best = d; bx = x; by = y; }
            }
        return (bx, by);
    }

    // A short name for the map now loaded, the same each visit to the same field or dungeon.
    private static string _tag = "", _tagFor = ""; private static long _tagAt;
    public static string MapTag(string baseKey)
    {
        long now = Environment.TickCount64;
        if (baseKey == _tagFor && now - _tagAt < 2000) return _tag;
        _tagAt = now;
        string t = "";
        try
        {
            long holder = 0, mp = 0, fld = 0, g = 0;
            if (_mapG != 0 && Read(_mapG, &holder, 8))
            {
                if (Read(holder + Layout.Now.Map, &mp, 8) && mp >= 0x10000)
                {
                    var b = new byte[N * N * F * 2];
                    fixed (byte* p = b) if (Read(mp + Layout.Now.Types, p, b.Length)) t = Fnv(b);
                }
                else if (Read(holder + Layout.Now.Field, &fld, 8) && fld >= 0x10000 && Read(fld + Layout.Now.Ground, &g, 8) && g >= 0x10000)
                {
                    var b = new byte[N * N * 3];
                    fixed (byte* p = b) if (Read(g, p, b.Length)) t = Fnv(b);
                }
            }
        }
        catch { t = ""; }
        // A map still loading (all empty) gets no tag yet.
        if (t.Length > 0 || baseKey != _tagFor) { _tag = t; _tagFor = baseKey; }
        return _tag;
    }
    private static string Fnv(byte[] b)
    {
        bool any = false; uint h = 2166136261;
        foreach (byte x in b) { if (x != 0) any = true; h = (h ^ x) * 16777619; }
        return any ? h.ToString("x8") : "";
    }

    private static int Levels(int x, int y) { int c = (x * N + y) * 3, m = 0; for (int l = 0; l < 3; l++) if (FieldGround[c + l] != 0) m |= 1 << l; return m; }
    // Bridge pieces are 2E to 33. Great Cursed In-Laws' second layer is full of other bytes (582 "bridges" over open
    // water in 0.9.11), and each counted as walkable.
    private static bool IsBridge(byte b) => b >= 0x2E && b <= 0x33;
    private static bool Bridge(int x, int y) { int c = (x * N + y) * 3; return IsBridge(FieldBridge[c]) || IsBridge(FieldBridge[c + 1]) || IsBridge(FieldBridge[c + 2]); }
    private static bool FieldHas(int x, int y) => x >= 0 && y >= 0 && x < N && y < N && (Levels(x, y) != 0 || Bridge(x, y));
    // A full square at every shared level (no edge, corner or slope piece): the safe middle of the ground.
    private static bool Full(int x, int y, int levels) { int c = (x * N + y) * 3; for (int l = 0; l < 3; l++) if ((levels >> l & 1) != 0 && FieldGround[c + l] != 1) return false; return true; }

    // Field pieces (minimap tiles) and the sides they close. Sides: N (+y) 1, S 2, W (-x) 4, E 8.
    // Read off the logged maps (0.8.1): an island is 01 squares ringed by 1B north, 1E south, 1C west, 1D east
    // edges and 29 NW, 2A NE, 2B SW, 2C SE corners (water beyond); 1F to 22 are inside corners where islands
    // merge (open). A hill on top (level 1) is ringed the same way by 0D, 0B, 0C, 0E and 08, 07, 0A, 09 (cliffs),
    // with 11 to 14 its inside corners. The way up is a ramp: a ground square (level 0) of piece 15 to 18 in a
    // notch of the hill's rim (the night field's climb to height 505 went through one at cell 25,12). Bridges (the second layer): 2E runs north-south, 2F east-west,
    // and the edge squares they land on carry 30 (opens south), 33 (north), 31 (east) or 32 (west).
    private const int SN = 1, SS = 2, SW = 4, SE = 8;
    private static int Closes(int lvl, int piece) => (lvl, piece) switch
    {
        (0, 0x1B) => SN, (0, 0x1E) => SS, (0, 0x1C) => SW, (0, 0x1D) => SE,
        (0, 0x29) => SN | SW, (0, 0x2A) => SN | SE, (0, 0x2B) => SS | SW, (0, 0x2C) => SS | SE,
        (>= 1, 0x0D) => SN, (>= 1, 0x0B) => SS, (>= 1, 0x0C) => SW, (>= 1, 0x0E) => SE,
        (>= 1, 0x08) => SN | SW, (>= 1, 0x07) => SN | SE, (>= 1, 0x0A) => SS | SW, (>= 1, 0x09) => SS | SE,
        _ => 0
    };
    private static bool Ramp(int lvl, int piece) => lvl == 0 && piece >= 0x15 && piece <= 0x18;
    // The walking surface of a cell: its highest ground level (-1 for a bridge span or nothing).
    private static int Top(int x, int y) { int c = (x * N + y) * 3; for (int l = 2; l >= 0; l--) if (FieldGround[c + l] != 0) return l; return -1; }
    private static int BridgeByte(int x, int y) { int c = (x * N + y) * 3; return IsBridge(FieldBridge[c]) ? FieldBridge[c] : IsBridge(FieldBridge[c + 1]) ? FieldBridge[c + 1] : IsBridge(FieldBridge[c + 2]) ? FieldBridge[c + 2] : 0; }
    // The sides of a cell you can't walk out of.
    private static int Blocked(int x, int y)
    {
        int t = Top(x, y), b = BridgeByte(x, y);
        if (t < 0) return b == 0x2E ? SW | SE : b == 0x2F ? SN | SS : b != 0 ? 0 : 15;
        int m = Closes(t, FieldGround[(x * N + y) * 3 + t]);
        m &= ~(b switch { 0x30 => SS, 0x33 => SN, 0x31 => SE, 0x32 => SW, _ => 0 });
        return m;
    }
    private static int Opp(int s) => s switch { SN => SS, SS => SN, SW => SE, _ => SW };
    // Can you step from cell u to its neighbour v (side s of u)? Returns the cost, or -1.
    private static float Step(int ux, int uy, int vx, int vy, int s)
    {
        if (!FieldHas(vx, vy)) return -1;
        if ((Blocked(ux, uy) & s) != 0 || (Blocked(vx, vy) & Opp(s)) != 0) return -1;
        int tu = Top(ux, uy), tv = Top(vx, vy);
        float w = 1f;
        if (tv >= 0 && FieldGround[(vx * N + vy) * 3 + tv] != 1) w = 1.3f;   // edge squares: near the water or a cliff
        if (tu < 0 || tv < 0 || tu == tv) return w;                         // same height, or onto or off a bridge
        // Different heights: only up or down a ramp, from the ramp square to the hill beside it.
        bool ru = Ramp(tu, FieldGround[(ux * N + uy) * 3 + tu]), rv = Ramp(tv, FieldGround[(vx * N + vy) * 3 + tv]);
        if ((tu < tv && ru) || (tv < tu && rv)) return 1.5f;
        return -1;
    }
    // A point's cell, matched to its height: a cell's plateau (level 1, height about 420 to 510) can reach over
    // ground at its edge. Standing at the foot of a cliff (height about 100) inside a plateau cell, the player is
    // really on the ground cell next to it; on top of a plateau inside a ground cell, on the plateau next to it.
    // 0.9.8 planned from the plateau while TheBlindOni stood under it and sent him into the cliff for minutes.
    private static (int, int) AtHeight(int x, int y, float px, float py, float pz)
    {
        int t = Top(x, y);
        bool low = pz < 260f, high = pz > 330f;
        if (t < 0 || (t >= 1 && !low) || (t == 0 && !high)) return (x, y);
        int bx = x, by = y; float best = float.MaxValue;
        foreach (var (dx, dy) in new[] { (0, 1), (0, -1), (-1, 0), (1, 0), (1, 1), (1, -1), (-1, 1), (-1, -1) })
        {
            int nx = x + dx, ny = y + dy;
            if (!FieldHas(nx, ny)) continue;
            int nt = Top(nx, ny);
            if (low ? nt != 0 : nt < 1) continue;
            float cx = Math.Clamp(px, nx * Size, nx * Size + Size), cy = Math.Clamp(py, ny * Size, ny * Size + Size);
            float d = (cx - px) * (cx - px) + (cy - py) * (cy - py);
            if (d < best) { best = d; bx = nx; by = ny; }
        }
        if (best > 900f * 900f) return (x, y);   // not near that edge: the map is the better guess
        if (bx != x || by != y) Logger.Debug("Tiles", $"cell {x},{y} is level {t}, height {pz:0}: using {bx},{by}");
        return (bx, by);
    }

    // The middle of a cell pulled 450 units away from its closed sides, so route points keep off the shore.
    private static (float X, float Y) Inner(int x, int y)
    {
        float cx = x * Size + Size / 2, cy = y * Size + Size / 2; int m = Blocked(x, y);
        if (m == 15) return (cx, cy);
        if ((m & SN) != 0) cy -= 450; if ((m & SS) != 0) cy += 450;
        if ((m & SE) != 0) cx -= 450; if ((m & SW) != 0) cx += 450;
        return (cx, cy);
    }

    private static List<(float X, float Y, float Z)>? FieldRoute(float px, float py, float pz, float tx, float ty, float tz, out string info)
    {
        if (!LoadField(out info)) return null;
        var (links, walked) = Trails.CellLinks(Size, N);
        var linkZ = Trails.CellLinkZ(Size, N);
        var (sx, sy) = NearestGround(px, py, walked); var (gx, gy) = NearestGround(tx, ty, walked);
        if (sx >= 0) (sx, sy) = AtHeight(sx, sy, px, py, pz);
        if (gx >= 0) (gx, gy) = AtHeight(gx, gy, tx, ty, tz);
        if (sx < 0) { info = $"field: no ground on record within 5 cells of the player"; return null; }
        if (gx < 0) { info = $"field: no ground on record within 5 cells of the target"; return null; }
        if (sx == gx && sy == gy) { info = "field: same cell"; return new List<(float, float, float)> { (tx, ty, tz) }; }
        const int ff = 7;   // closed sides of fields are kept apart from dungeon floors
        int s0 = sx * N + sy, g0 = gx * N + gy;
        var dist = new float[N * N]; Array.Fill(dist, float.MaxValue);
        var prev = new int[N * N]; Array.Fill(prev, -1);
        var open = new PriorityQueue<int, float>();
        dist[s0] = 0; open.Enqueue(s0, 0);
        ReadOnlySpan<int> dx4 = stackalloc int[] { 0, 0, -1, 1 }, dy4 = stackalloc int[] { 1, -1, 0, 0 };
        ReadOnlySpan<int> side = stackalloc int[] { SN, SS, SW, SE };
        while (open.TryDequeue(out int u, out float du))
        {
            if (du > dist[u]) continue;
            if (u == g0) break;
            int ux = u / N, uy = u % N;
            for (int k = 0; k < 4; k++)
            {
                int vx = ux + dx4[k], vy = uy + dy4[k];
                if (vx < 0 || vy < 0 || vx >= N || vy >= N) continue;
                int v = vx * N + vy;
                if (IsClosed(Side(ff, u, v))) continue;
                float w = Step(ux, uy, vx, vy, side[k]);
                // A step really walked joins two ground cells even where the map's pieces say no (a jump down).
                // Not from the player's own cell when he stands well above or below where that step was walked (a plateau
                // over the walk along its foot).
                long lk = ((long)Math.Min(u, v) << 20) | (long)Math.Max(u, v);
                if (w < 0 && links.Contains(lk) && FieldHas(vx, vy) && !(u == s0 && linkZ.TryGetValue(lk, out float lzv) && MathF.Abs(pz - lzv) > 200f)) w = 1.2f;
                if (w < 0) continue;
                if (du + w < dist[v]) { dist[v] = du + w; prev[v] = u; open.Enqueue(v, dist[v]); }
            }
        }
        if (dist[g0] == float.MaxValue)
        {
            if (Closed.Count > 0) { Logger.Info("Tiles", $"field: no way left with {Closed.Count} closed sides, opening them all again"); Closed.Clear(); return FieldRoute(px, py, pz, tx, ty, tz, out info); }
            info = $"field: no joined cells from {sx},{sy} to {gx},{gy}"; return null;
        }
        var cells = new List<int>();
        for (int v = g0; v != -1; v = prev[v]) cells.Add(v);
        cells.Reverse();
        var pts = new List<(float, float, float)>();
        int bridges = 0, slopes = 0;
        for (int i = 0; i + 1 < cells.Count; i++)
        {
            int a = cells[i], c = cells[i + 1];
            var pa = Inner(a / N, a % N); var pc = Inner(c / N, c % N);
            if (Top(c / N, c % N) < 0) bridges++;
            else if (Top(a / N, a % N) >= 0 && Top(a / N, a % N) != Top(c / N, c % N)) slopes++;
            if (i > 0) pts.Add((pa.X, pa.Y, pz));
            // The middle of the shared side, on the line between the two cells' inner points.
            bool vertical = a / N == c / N;
            float mx = vertical ? (pa.X + pc.X) / 2 : (a / N + c / N + 1) * Size / 2;
            float my = vertical ? (a % N + c % N + 1) * Size / 2 : (pa.Y + pc.Y) / 2;
            pts.Add((mx, my, pz));
        }
        pts.Add((tx, ty, tz));
        info = $"field: {cells.Count} cells, {bridges} bridge cells, {slopes} slopes";
        return pts;
    }

    public static List<(float X, float Y, float Z)>? Route(float px, float py, float pz, float tx, float ty, float tz, out string info, int targetFloor = -1)
    {
        if (!Load(out int f, out _, out info)) return info == "not in a field or dungeon" ? FieldRoute(px, py, pz, tx, ty, tz, out info) : null;
        if (f != _lastFloor) { if (_lastFloor >= 0) Logger.Info("Tiles", $"floor changed {_lastFloor} to {f}, player at {px:0} {py:0} {pz:0}"); _lastFloor = f; }
        var (sx, sy) = CellOf(px, py); var (gx, gy) = CellOf(tx, ty);
        // A target just off this floor's map (the entrance Platform, a lift by the edge) is on this floor: 0.9.33
        // sent TheBlindOni down to floor 1 for the Platform he was standing next to, because floor 1 has a piece there.
        if (!Has(gx, gy, f) && !(targetFloor >= 0 && targetFloor < F && targetFloor != f && Has(gx, gy, targetFloor)))
        {
            int bx2 = -1, by2 = -1, bd2 = 99;
            for (int ddx = -2; ddx <= 2; ddx++) for (int ddy = -2; ddy <= 2; ddy++)
            {
                int d = Math.Abs(ddx) + Math.Abs(ddy);
                if (d < bd2 && d <= 2 && Has(gx + ddx, gy + ddy, f)) { bd2 = d; bx2 = gx + ddx; by2 = gy + ddy; }
            }
            if (bx2 >= 0 && MathF.Abs(tz - pz) < 300f) { gx = bx2; gy = by2; }
        }
        int gf = Has(gx, gy, f) ? f : FloorAt(gx, gy, f, f);
        // The story's place records its own floor: 0.9.37 routed to place 127 (cell 26,30) on floor 0, where that
        // cell is walled off, when it is on floor 1 ("no joined pieces" for half an hour).
        if (targetFloor >= 0 && targetFloor < F && targetFloor != gf && Has(gx, gy, targetFloor)) gf = targetFloor;
        if (gf < 0) { info = $"target cell {gx},{gy} is on no floor of the map"; return null; }
        byte want = gf > f ? TurnDown : TurnUp;
        string goal = gf > f ? "the way down" : "the way up";
        if (!Has(sx, sy, f))
        {
            // Off the map: on a ramp's slope between floors. Within 6 pieces of a ramp of this floor: heading for
            // another floor, walk on to that floor's own ramp (where the floor number changes); otherwise back on.
            // 0.9.27 sent TheBlindOni to the Platform at the foot of the slope, which only offers "To Town" and a rest:
            // the next floor's ramp is further along the slope (floor 1's way up, beside floor 0's way down).
            var ex = Exits(f, gf == f ? (byte)0 : want);
            var near = ex.Where(e => Math.Abs(e.Cell / N - sx) + Math.Abs(e.Cell % N - sy) <= 6)
                .OrderBy(e => Math.Abs(e.Cell / N - sx) + Math.Abs(e.Cell % N - sy)).ToList();
            if (near.Count > 0)
            {
                var e = near[0];
                if (gf == f) { info = $"off the map at {sx},{sy}, back onto floor {f}"; return new List<(float, float, float)> { (e.InX, e.InY, pz) }; }
                // The next floor loads when you walk on out along the slope, past its foot: 0.9.29 log, TheBlindOni
                // walked west out of floor 0's way down (cell 9,23) and floor 1 loaded at x 5371 (cell 3), four
                // pieces on. The Platform beside the foot only offers To Town. So: keep going the slope's way.
                var far = Far(e);
                info = $"on {goal}, keep going along the slope";
                return new List<(float, float, float)> { (far.X, far.Y, pz) };
            }
            // The dungeon's entrance (the Platform you arrive on) sits just outside floor 0's map (0.9.24 log:
            // cell 32,27 with the first pieces at cols 30 and 31): route from the nearest map piece instead.
            int bx = -1, by = -1, bd = 99;
            for (int ddx = -2; ddx <= 2; ddx++) for (int ddy = -2; ddy <= 2; ddy++)
            {
                int d = Math.Abs(ddx) + Math.Abs(ddy);
                if (d < bd && d <= 3 && Has(sx + ddx, sy + ddy, f)) { bd = d; bx = sx + ddx; by = sy + ddy; }
            }
            if (bx < 0) { info = $"player cell {sx},{sy} is off the map of floor {f}"; return null; }
            sx = bx; sy = by;
        }
        if (gf == f && sx == gx && sy == gy) { info = "same piece"; return new List<(float, float, float)> { (tx, ty, tz) }; }
        var targets = new HashSet<int>();
        List<(int Cell, float InX, float InY, float OutX, float OutY)> exits = new();
        if (gf == f) targets.Add(gx * N + gy);
        else
        {
            exits = Exits(f, want);
            foreach (var e in exits) targets.Add(e.Cell);
            if (targets.Count == 0) { info = $"target is on floor {gf}, but floor {f} shows no {goal}"; return null; }
        }
        int s0 = sx * N + sy;
        var prev = new int[N * N]; Array.Fill(prev, -2);
        var warpAt = new Dictionary<int, (float X, float Y)>();
        var gameWarps = World.GameWarps;
        try { WarpLoad(Trails.AreaKey()); } catch { }
        var q = new Queue<int>(); q.Enqueue(s0); prev[s0] = -1;
        int found = -1;
        while (q.Count > 0)
        {
            int u = q.Dequeue(); if (targets.Contains(u)) { found = u; break; }
            int ux = u / N, uy = u % N;
            foreach (var w in WarpLinks)
                if (w.F == f && w.From == u && w.To >= 0 && w.To < N * N && prev[w.To] == -2) { prev[w.To] = u; warpAt[w.To] = (w.WX, w.WY); q.Enqueue(w.To); }
            // The game's own warp pairs on this floor (World.GameWarps): a step from the sending warp's piece to
            // the receiving warp's piece.
            foreach (var gw in gameWarps)
            {
                var (fx, fy) = CellOf(gw.FX, gw.FY);
                if (fx * N + fy != u) continue;
                var (tx2, ty2) = CellOf(gw.TX, gw.TY); int v2 = tx2 * N + ty2;
                if (v2 < 0 || v2 >= N * N || prev[v2] != -2 || !Has(tx2, ty2, f)) continue;
                prev[v2] = u; warpAt[v2] = (gw.FX, gw.FY); q.Enqueue(v2);
            }
            for (int k = 0; k < 4; k++)
            {
                int vx = ux + DX[k], vy = uy + DY[k];
                if (!Has(vx, vy, f) || Gap(vx, vy, f)) continue;
                int v = vx * N + vy;
                if (prev[v] != -2 || IsClosed(Side(f, u, v))) continue;
                prev[v] = u; q.Enqueue(v);
            }
        }
        if (found < 0 && Closed.Count > 0)
        {
            // Every way is marked closed: those marks were wrong somewhere. Forget them and plan again.
            Logger.Info("Tiles", $"no way left with {Closed.Count} closed sides, opening them all again");
            Closed.Clear();
            return Route(px, py, pz, tx, ty, tz, out info, targetFloor);
        }
        if (found < 0) { info = $"no joined pieces from {sx},{sy} to " + (gf == f ? $"{gx},{gy}" : goal) + $" on floor {f}"; return null; }
        var cells = new List<int>();
        for (int v = found; v != -1; v = prev[v]) cells.Add(v);
        cells.Reverse();
        var pts = new List<(float, float, float)>();
        int warps = 0;
        for (int i = 0; i + 1 < cells.Count; i++)
        {
            float ax = cells[i] / N * Size + Size / 2, ay = cells[i] % N * Size + Size / 2;
            float bx = cells[i + 1] / N * Size + Size / 2, by = cells[i + 1] % N * Size + Size / 2;
            // A warp step: walk onto the warp itself; the next point is from where it lands.
            if (warpAt.TryGetValue(cells[i + 1], out var wp)) { pts.Add((wp.X, wp.Y, pz)); warps++; continue; }
            pts.Add(((ax + bx) / 2, (ay + by) / 2, pz));
        }
        if (gf == f) { pts.Add((tx, ty, tz)); info = $"{cells.Count} pieces{(warps > 0 ? $", {warps} warps" : "")}"; }
        else
        {
            var e = exits.First(x => x.Cell == found);
            var far = Far(e);
            pts.Add((e.InX, e.InY, pz)); pts.Add((e.OutX, e.OutY, pz)); pts.Add((far.X, far.Y, pz));
            info = $"{cells.Count} pieces to {goal} (target on floor {gf}), then on along the slope";
        }
        return pts;
    }

    // The way to another floor, for walking it over the floor's collision (0.9.46): the open side of the nearest
    // ramp that way (In), then six pieces on along the slope (Far). Null when the player isn't on this floor's map
    // (on the slope already: Route handles that) or the floor shows no such ramp.
    public static ((float X, float Y) In, (float X, float Y) Far)? WayTo(float px, float py, int targetFloor)
    {
        if (!Load(out int f, out _, out _) || targetFloor < 0 || targetFloor >= F || targetFloor == f) return null;
        var (sx, sy) = CellOf(px, py);
        if (!Has(sx, sy, f)) return null;
        var ex = Exits(f, targetFloor > f ? TurnDown : TurnUp);
        if (ex.Count == 0) return null;
        var e = ex.OrderBy(q => MathF.Abs(q.InX - px) + MathF.Abs(q.InY - py)).First();
        return ((e.InX, e.InY), Far(e));
    }

    // Six pieces out from a ramp's open side, the way the slope goes: past where the next floor loads.
    private static (float X, float Y) Far((int Cell, float InX, float InY, float OutX, float OutY) e)
    {
        float dx = (e.OutX - e.InX) / (Size * 2f), dy = (e.OutY - e.InY) / (Size * 2f);
        return (e.InX + dx * Size * 6f, e.InY + dy * Size * 6f);
    }

    // The ramp of floor gf (kind = its turn byte) whose slope end is nearest a point: where a slope from another
    // floor comes out. Floor 0's way down at 9,23 and floor 1's way up at 7,25 share one slope (0.9.27 map).
    private static (int Cell, float InX, float InY, float OutX, float OutY)? Arrival(int gf, byte kind, float x, float y)
    {
        var ex = Exits(gf, kind);
        if (ex.Count == 0) return null;
        return ex.OrderBy(e => MathF.Abs(e.InX - x) + MathF.Abs(e.InY - y)).First();
    }

    // Not used for floors any more (Change 85): Platforms only offer "To Town" and a rest. (0.9.26 log: TheBlindOni stood on the
    // slope with "Confirm button : Use" for the Platform at cell 6,23 while the route kept saying "keep going").
    // The Platform nearest the ramp's open side, within 4 pieces.
    private static (float X, float Y)? PlatformNear(float x, float y)
    {
        (float X, float Y)? best = null; float bd = Size * 4f;
        foreach (var p in Platforms) { float d = MathF.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y)); if (d < bd) { bd = d; best = p; } }
        return best;
    }

    // Ramp ends of a floor: ramp cells (turn byte = kind, or any ramp for kind 0) with an empty neighbour.
    // In = the middle of that open side, Out = two pieces further on, past the slope.
    private static List<(int Cell, float InX, float InY, float OutX, float OutY)> Exits(int f, byte kind)
    {
        var list = new List<(int, float, float, float, float)>();
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                if (!Has(x, y, f)) continue;
                byte t = Turns[I(x, y, f)];
                if (kind == 0 ? (t != TurnDown && t != TurnUp) : t != kind) continue;
                for (int k = 0; k < 4; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx < 0 || ny < 0 || nx >= N || ny >= N || Has(nx, ny, f)) continue;
                    float cx = x * Size + Size / 2, cy = y * Size + Size / 2;
                    // The slope's side is the one with a Platform standing beyond it (within 3 pieces), when one is known.
                    // Only Platforms near this slope count: 0.9.22 dropped every slope on a floor whose only known Platform
                    // was the entrance's, so "the way down" was never found and the beacon pointed straight at the goal.
                    var plats = Platforms.Where(p => MathF.Abs(p.X - cx) < Size * 4f && MathF.Abs(p.Y - cy) < Size * 4f).ToList();
                    if (plats.Count > 0 && !plats.Any(p => (p.X - cx) * DX[k] + (p.Y - cy) * DY[k] > Size / 2 &&
                        MathF.Abs((p.X - cx) * DY[k] - (p.Y - cy) * DX[k]) < Size * 1.5f && MathF.Abs((p.X - cx) * DX[k] + (p.Y - cy) * DY[k]) < Size * 3.5f)) continue;
                    list.Add((x * N + y, cx + DX[k] * Size / 2, cy + DY[k] * Size / 2, cx + DX[k] * Size * 2.5f, cy + DY[k] * Size * 2.5f));
                }
            }
        return list;
    }

    // Exploring: rooms (room numbers under 0x40; corridors are 0x40 and up) the player has stood in are
    // remembered per map. The nearest room not yet visited, by walking, is offered as a target
    // ("unexplored room"), so a dungeon can be searched room by room to its end.
    private static readonly HashSet<int> Visited = new();
    private static readonly HashSet<int> CellsWalked = new();
    private static long _visitedMap;
    public static List<Thing> Explore(float px, float py, float pz, int keepId)
    {
        var list = new List<Thing>();
        if (!Load(out int f, out long map, out string lwhy)) { if (lwhy == "not in a field or dungeon") ExploreField(px, py, pz, keepId, list); return list; }
        if (map != _visitedMap) { Visited.Clear(); CellsWalked.Clear(); _visitedMap = map; }
        var (sx, sy) = CellOf(px, py);
        // The goal room (turn byte 2, the Beast Temple at the bottom of every dungeon) is on the game's own map from
        // the start. While it hasn't been reached, it is the objective, on whatever floor it is: the route goes down
        // the ramps to it. Rooms left unexplored are still listed to pick by hand, but no longer take the beacon
        // (0.9.44: TheBlindOni explored all of floor 0 room by room and the beacon then went quiet, never going down).
        var temple = GoalRoom(f, pz);
        if (temple != null) list.Add(temple);
        if (!Has(sx, sy, f)) return list;
        // The room being walked to stays a target until it is reached, even if another becomes nearer.
        int keep = keepId - 700000;
        if (keep >= 0 && keep < 256 * F && keep / 256 == f && !Visited.Contains(keep)) { var k = RoomThing(f, (short)(keep % 256), pz); if (k != null) list.Add(k); }
        // A room counts as explored once the player has stood in half its squares, or within 12 m of its middle.
        // 0.9.4 counted the first square inside the door: in the King Chim Chim dungeon room 02 was "explored" at
        // its doorway, the route turned away, and the Nue, which only appears further in, was never found.
        short here = Rooms[I(sx, sy, f)];
        if (here < 0x40 && !Visited.Contains(f * 256 + here))
        {
            CellsWalked.Add(I(sx, sy, f));
            int total = 0, walked = 0; float cx = 0, cy = 0;
            for (int x = 0; x < N; x++) for (int y = 0; y < N; y++)
                if (Has(x, y, f) && Rooms[I(x, y, f)] == here) { total++; cx += x * Size + Size / 2; cy += y * Size + Size / 2; if (CellsWalked.Contains(I(x, y, f))) walked++; }
            bool mid = total > 0 && MathF.Sqrt((px - cx / total) * (px - cx / total) + (py - cy / total) * (py - cy / total)) < 1200f;
            if (mid || walked * 2 >= total)
            { Visited.Add(f * 256 + here); Logger.Info("Tiles", $"room {here:X2} on floor {f} explored ({walked} of {total} squares walked{(mid ? ", reached its middle" : "")})"); }
        }
        int s0 = sx * N + sy;
        var seen = new bool[N * N]; seen[s0] = true;
        var q = new Queue<int>(); q.Enqueue(s0);
        while (q.Count > 0)
        {
            int u = q.Dequeue(); int ux = u / N, uy = u % N;
            short r = Rooms[I(ux, uy, f)];
            if (r < 0x40 && !Visited.Contains(f * 256 + r))
            {
                if (f * 256 + r != keep) { var t = RoomThing(f, r, pz); if (t != null) list.Add(t); }
                if (temple != null) foreach (var t in list) if (t.Id != temple.Id) t.Kind = Kind.Other;
                return list;
            }
            for (int k = 0; k < 4; k++)
            {
                int vx = ux + DX[k], vy = uy + DY[k];
                if (!Has(vx, vy, f)) continue;
                int v = vx * N + vy;
                if (seen[v] || IsClosed(Side(f, u, v))) continue;
                seen[v] = true; q.Enqueue(v);
            }
        }
        // Nothing reachable but closed sides on record: they cut the rest of the map off. Open them again.
        if (temple != null) foreach (var t in list) if (t.Id != temple.Id) t.Kind = Kind.Other;
        if (list.Count == (temple != null ? 1 : 0) && Closed.Count > 0 && AnyUnvisited(f)) { Logger.Info("Tiles", $"exploring: no room left reachable past {Closed.Count} closed sides, opening them again"); Closed.Clear(); }
        return list;
    }

    // Fields: the same idea as a dungeon's unexplored rooms, square by square. A 16 m square counts as seen once
    // the player has been in it or next to it (chests and Lucky Animals only appear in the list nearby), and
    // squares walked on earlier visits (the trails) count too. The nearest unseen square that can be walked to
    // is offered as "unexplored ground"; the one being walked to stays the target until it is seen.
    private static readonly HashSet<int> FieldSeen = new(); private static string _fieldSeenFor = "";
    private static void ExploreField(float px, float py, float pz, int keepId, List<Thing> list)
    {
        if (!LoadField(out _)) return;
        string tag = Fnv(FieldGround);
        if (tag != _fieldSeenFor)
        {
            FieldSeen.Clear(); _fieldSeenFor = tag;
            try { foreach (int c in Trails.CellLinks(Size, N).Cells) Seen3(c / N, c % N); } catch { }
        }
        var (sx, sy) = NearestGround(px, py);
        if (sx < 0) return;
        (sx, sy) = AtHeight(sx, sy, px, py, pz);
        Seen3(sx, sy);
        int keep = keepId - 760000;
        if (keep >= 0 && keep < N * N && !FieldSeen.Contains(keep)) { list.Add(GroundThing(keep / N, keep % N, pz)); return; }
        const int ff = 7;
        int s0 = sx * N + sy;
        var seen = new bool[N * N]; seen[s0] = true;
        var q = new Queue<int>(); q.Enqueue(s0);
        ReadOnlySpan<int> dx4 = stackalloc int[] { 0, 0, -1, 1 }, dy4 = stackalloc int[] { 1, -1, 0, 0 };
        ReadOnlySpan<int> side = stackalloc int[] { SN, SS, SW, SE };
        while (q.Count > 0)
        {
            int u = q.Dequeue(); int ux = u / N, uy = u % N;
            if (!FieldSeen.Contains(u) && Top(ux, uy) >= 0) { list.Add(GroundThing(ux, uy, pz)); return; }
            for (int k = 0; k < 4; k++)
            {
                int vx = ux + dx4[k], vy = uy + dy4[k];
                if (vx < 0 || vy < 0 || vx >= N || vy >= N) continue;
                int v = vx * N + vy;
                if (seen[v] || IsClosed(Side(ff, u, v)) || Step(ux, uy, vx, vy, side[k]) < 0) continue;
                seen[v] = true; q.Enqueue(v);
            }
        }
    }
    private static void Seen3(int x, int y)
    {
        for (int i = x - 1; i <= x + 1; i++) for (int j = y - 1; j <= y + 1; j++)
            if (i >= 0 && j >= 0 && i < N && j < N) FieldSeen.Add(i * N + j);
    }
    private static Thing GroundThing(int x, int y, float pz)
    {
        var (cx, cy) = Inner(x, y);
        return new Thing { Address = IntPtr.Zero, Class = "Explore", Kind = Kind.Objective, X = cx, Y = cy, Z = pz, Seen = Environment.TickCount64, Id = 760000 + x * N + y, Label = "unexplored ground" };
    }

    // The goal room on any floor, unless the player has already been in it. Turn byte 2 (see TurnDown above).
    private static readonly HashSet<long> TempleTold = new();
    private static Thing? GoalRoom(int cur, float pz)
    {
        for (int gf = 0; gf < F; gf++)
        {
            float cx = 0, cy = 0; int n = 0; short room = -1;
            for (int x = 0; x < N; x++) for (int y = 0; y < N; y++)
                if (Has(x, y, gf) && Turns[I(x, y, gf)] == 2) { cx += x * Size + Size / 2; cy += y * Size + Size / 2; n++; room = Rooms[I(x, y, gf)]; }
            if (n == 0) continue;
            if (room >= 0 && Visited.Contains(gf * 256 + room)) return null;
            if (TempleTold.Add(_visitedMap ^ ((long)gf << 56))) Logger.Info("Tiles", $"goal room (Beast Temple) is room {room:X2} on floor {gf}, {n} squares, middle {cx / n:0} {cy / n:0}; player on floor {cur}");
            return new Thing { Address = IntPtr.Zero, Class = "Explore", Kind = Kind.Objective, X = cx / n, Y = cy / n, Z = pz, Seen = Environment.TickCount64, Id = 795000 + gf, Label = "Beast Temple", Floor = gf };
        }
        return null;
    }

    private static bool AnyUnvisited(int f)
    {
        for (int x = 0; x < N; x++) for (int y = 0; y < N; y++)
            if (Has(x, y, f) && Rooms[I(x, y, f)] < 0x40 && !Visited.Contains(f * 256 + Rooms[I(x, y, f)])) return true;
        return false;
    }

    private static Thing? RoomThing(int f, short r, float pz)
    {
        float cx = 0, cy = 0; int n = 0;
        for (int x = 0; x < N; x++) for (int y = 0; y < N; y++) if (Has(x, y, f) && Rooms[I(x, y, f)] == r) { cx += x * Size + Size / 2; cy += y * Size + Size / 2; n++; }
        if (n == 0) return null;
        return new Thing { Address = IntPtr.Zero, Class = "Explore", Kind = Kind.Objective, X = cx / n, Y = cy / n, Z = pz, Seen = Environment.TickCount64, Id = 700000 + f * 256 + r, Label = "unexplored room" };
    }

    // The floor a cell is on: the given floor if it has the cell, else the nearest floor that does.
    private static int FloorAt(int x, int y, int prefer, int current)
    {
        if (x < 0 || y < 0 || x >= N || y >= N) return -1;
        if (Has(x, y, prefer)) return prefer;
        if (Has(x, y, current)) return current;
        for (int d = 1; d < F; d++)
        {
            if (Has(x, y, prefer - d)) return prefer - d;
            if (Has(x, y, prefer + d)) return prefer + d;
        }
        return -1;
    }
}
