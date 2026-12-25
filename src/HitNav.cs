// .hack//N.S.: field and dungeon pathfinder built on the game's own collision meshes.
// From the decompiled vol1 code (libccs2.cpp), each CCS file's chunks are read by FUN_180169740; chunk
// type 0x0B00 is a collision ("hit") mesh, read by FUN_18016FB10:
//   ccs+0x98  list of hit nodes, newest first: node+0x00 object, +0x08 next, +0x10 parent, +0x18 mesh
//   mesh+0x00 min xyz, +0x10 max xyz, +0x3C triangle count (int), triangles from +0x40, 0xA0 bytes each:
//     tri+0x20 / +0x30 / +0x40 the three corners (x, y, z), +0x50 the face normal.
// The mod copies every mesh the moment it is read, so nothing is read from the game later.
// Meshes read within a few seconds of each other make up one area. For routing, the area is laid out on
// a grid of 50-unit cells: a cell is walkable where a floor triangle lies under it and no wall stands in the
// band a character walks through; steps between cells may climb at most 45 units. Routes are A* over that
// grid, then straightened wherever a straight walk stays on walkable cells.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class HitNav
{
    private static readonly short[] LoadPattern = {
        0x4C,0x8B,0xDC,0x49,0x89,0x5B,0x18,0x49,0x89,0x73,0x20,0x55,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x49,0x8D,0x6B,0xC8,
        0x48,0x81,0xEC,0x10,0x01,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x45,0xA8,
        0x4C,0x8B,0xB1,0xC0,0x00,0x00,0x00,0x4C,0x8D,0x6D,0x98,0x48,0x8B,0xF9 };

    [Function(CallingConventions.Microsoft)] public delegate void LoadFn(IntPtr ccs);
    private static readonly List<object> Keep = new();

    private sealed class Area
    {
        public readonly List<float[]> Meshes = new(); // 9 floats per triangle
        public long LastAdd; public int Tris;
        public Grid? Grid; public bool Building; public bool Field;
    }
    private static readonly object Gate = new();
    private static readonly List<Area> Areas = new(); // newest last, at most 6
    private const int MaxAreas = 6;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long p = GameText.FindIn(module, LoadPattern);
        Logger.Info("HitNav", $"collision mesh reader in {file}: {(p == 0 ? "not found" : $"0x{p - module.ToInt64():X}")}");
        if (p == 0) return;
        IHook<LoadFn>? h = null;
        LoadFn f = c => { h!.OriginalFunction(c); try { OnLoaded(c); } catch (Exception e) { Logger.Error("HitNav", e.Message); } };
        h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
    }

    private static void OnLoaded(IntPtr ccs)
    {
        long node = *(long*)(ccs + 0x98);
        if (node < 0x10000) return;
        long mesh = *(long*)(node + 0x18);
        if (mesh < 0x10000) return;
        int n = *(int*)(mesh + 0x3C);
        if (n <= 0 || n > 400000) return;
        float* b = (float*)mesh;
        float ex = b[4] - b[0], ey = b[5] - b[1];
        var tris = new float[n * 9];
        for (int i = 0; i < n; i++)
        {
            float* t = (float*)(mesh + 0x40 + (long)i * 0xA0);
            int o = i * 9;
            tris[o] = t[8]; tris[o + 1] = t[9]; tris[o + 2] = t[10];
            tris[o + 3] = t[12]; tris[o + 4] = t[13]; tris[o + 5] = t[14];
            tris[o + 6] = t[16]; tris[o + 7] = t[17]; tris[o + 8] = t[18];
        }
        long now = Environment.TickCount64;
        lock (Gate)
        {
            Area? a = Areas.Count > 0 ? Areas[^1] : null;
            if (a == null || now - a.LastAdd > 5000)
            {
                a = new Area(); Areas.Add(a);
                if (Areas.Count > MaxAreas) Areas.RemoveAt(0);
            }
            a.Meshes.Add(tris); a.Tris += n; a.LastAdd = now; a.Grid = null;
        }
        Logger.Info("HitNav", $"collision mesh: {n} triangles, from ({b[0]:0},{b[1]:0},{b[2]:0}) to ({b[4]:0},{b[5]:0},{b[6]:0}), {ex / 100:0} by {ey / 100:0} m");
    }

    // ---- whole fields from the game's own placed collision (0.9.43) ----
    // FUN_18067E500 (the world's collision ray) shows how a field keeps it: *(field + 0xD88) is 40 by 40 cells of
    // 0x180 bytes (cell x * 40 + y), three levels of 0x60 each: +0 kind (3 = has collision), +0x10 the piece
    // object (its +0x50 is the hit node, whose +0x18 is the mesh) and +0x20 to +0x5F the piece's placement
    // matrix (4 rows of 4 floats). Every cliff, wall, rock and slope of the field, in place, as the game tests it.
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, void* buf, IntPtr size, out IntPtr read);
    private static bool Rd(long addr, void* buf, int size) => addr > 0x10000 && ReadProcessMemory((IntPtr)(-1), (IntPtr)addr, buf, (IntPtr)size, out var r) && (long)r == size;
    private static long _fieldLoaded;
    public static void FieldLoaded(long fld)
    {
        if (fld == _fieldLoaded) return;
        _fieldLoaded = fld;
        new Thread(() =>
        {
            try
            {
                Thread.Sleep(1500);   // let the field finish placing its pieces
                long arr = 0; if (!Rd(fld + Layout.Now.Collision, &arr, 8) || arr < 0x10000) { Logger.Info("HitNav", "field collision table not readable"); return; }
                var meshes = new List<float[]>(); int pieces = 0, tris = 0, rowConv = 0, colConv = 0;
                var ent = new byte[0x60];
                for (int cell = 0; cell < 1600; cell++)
                    for (int lv = 0; lv < 3; lv++)
                    {
                        fixed (byte* e = ent) if (!Rd(arr + (long)cell * 0x180 + lv * 0x60, e, 0x60)) continue;
                        float[] mtx = new float[16]; int kind; long obj;
                        fixed (byte* e = ent) { kind = *(int*)e; obj = *(long*)(e + 0x10); for (int i = 0; i < 16; i++) mtx[i] = *(float*)(e + 0x20 + i * 4); }
                        if (kind != 3 || obj < 0x10000) continue;
                        long node = 0, mesh = 0; int n = 0;
                        if (!Rd(obj + 0x50, &node, 8) || node < 0x10000 || !Rd(node + 0x18, &mesh, 8) || mesh < 0x10000 || !Rd(mesh + 0x3C, &n, 4) || n <= 0 || n > 20000) continue;
                        // Which way the matrix is stored: the translation is near the cell's centre.
                        float cx = cell / 40 * 1600f + 800f, cy = cell % 40 * 1600f + 800f;
                        bool row = MathF.Abs(mtx[12] - cx) < 1200 && MathF.Abs(mtx[13] - cy) < 1200;
                        bool col = MathF.Abs(mtx[3] - cx) < 1200 && MathF.Abs(mtx[7] - cy) < 1200;
                        if (row) rowConv++; else if (col) colConv++; else continue;
                        var raw = new byte[n * 0xA0];
                        fixed (byte* r = raw) if (!Rd(mesh + 0x40, r, raw.Length)) continue;
                        var t9 = new float[n * 9];
                        fixed (byte* r = raw)
                            for (int i = 0; i < n; i++)
                            {
                                float* t = (float*)(r + (long)i * 0xA0);
                                for (int k = 0; k < 3; k++)
                                {
                                    float lx = t[8 + k * 4], ly = t[9 + k * 4], lz = t[10 + k * 4];
                                    float wx, wy, wz;
                                    if (row) { wx = lx * mtx[0] + ly * mtx[4] + lz * mtx[8] + mtx[12]; wy = lx * mtx[1] + ly * mtx[5] + lz * mtx[9] + mtx[13]; wz = lx * mtx[2] + ly * mtx[6] + lz * mtx[10] + mtx[14]; }
                                    else { wx = lx * mtx[0] + ly * mtx[1] + lz * mtx[2] + mtx[3]; wy = lx * mtx[4] + ly * mtx[5] + lz * mtx[6] + mtx[7]; wz = lx * mtx[8] + ly * mtx[9] + lz * mtx[10] + mtx[11]; }
                                    t9[i * 9 + k * 3] = wx; t9[i * 9 + k * 3 + 1] = wy; t9[i * 9 + k * 3 + 2] = wz;
                                }
                            }
                        meshes.Add(t9); pieces++; tris += n;
                    }
                Logger.Info("HitNav", $"field collision: {pieces} placed pieces, {tris} triangles (matrix rows {rowConv}, columns {colConv})");
                if (pieces == 0) return;
                var a = new Area { LastAdd = Environment.TickCount64 - 10000, Tris = tris, Field = true };
                a.Meshes.AddRange(meshes);
                lock (Gate) { Areas.RemoveAll(x => x.Field); Areas.Add(a); if (Areas.Count > MaxAreas) Areas.RemoveAt(0); }
            }
            catch (Exception e) { Logger.Error("HitNav", "field collision: " + e.Message); }
        }) { IsBackground = true }.Start();
    }

    // ---- whole dungeon floors from the game's own collision (0.9.44) ----
    // FUN_1805EAB50 (the dungeon branch of the world's collision ray FUN_18067E500) keeps a dungeon floor's
    // collision in the object at *(vol1 + 0xF84418): +0 nonzero while a dungeon is up, +4 cell count, +8 cells
    // across, +0x68 an array of cell pointers. Each cell's +0x60 is a list of entries (+0 int 1 = a piece, +8 the
    // piece, +0x10 next). A piece with +4 == 0 is placed: its hit node is *(*(piece + 0x10) + 0x50) and its
    // placement matrix is the piece's +0x20 to +0x5F (the same rows as a field's, translation in the last row).
    // A piece with +4 == 3 is its own hit node, *(piece + 0x10), with its own matrix at node +0x20, used only
    // when node +0x10 is set (FUN_18018B460 subtracts node +0x50 and turns by node +0x60). Mesh: node +0x18.
    private static long _dunG, _dunLoaded = -1;
    public static void SetDungeonGlobal(long g) { _dunG = g; _dunLoaded = -1; }
    public static void DungeonLoaded(long key)
    {
        if (_dunG == 0 || key == _dunLoaded) return;
        _dunLoaded = key;
        new Thread(() =>
        {
            try
            {
                long d = 0; int act = 0, count = 0, width = 0; long cells = 0;
                for (int tries = 0; tries < 15; tries++)   // the floor may still be placing its pieces
                {
                    Thread.Sleep(1500);
                    if (key != _dunLoaded) return;
                    d = 0; act = count = width = 0; cells = 0;
                    if (!Rd(_dunG, &d, 8) || d < 0x10000) continue;
                    Rd(d, &act, 4); Rd(d + 4, &count, 4); Rd(d + 8, &width, 4); Rd(d + 0x68, &cells, 8);
                    if (act != 0 && count > 0 && cells >= 0x10000) break;
                }
                if (act == 0 || count <= 0 || count > 100000 || cells < 0x10000) { Logger.Info("HitNav", $"dungeon collision not up (active {act}, cells {count}, across {width})"); return; }
                var seen = new HashSet<long>(); var meshes = new List<float[]>();
                int pieces = 0, tris = 0, placed = 0, own = 0, skipped = 0;
                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                for (int ci = 0; ci < count; ci++)
                {
                    long cell = 0; if (!Rd(cells + (long)ci * 8, &cell, 8) || cell < 0x10000) continue;
                    long ent = 0; Rd(cell + 0x60, &ent, 8);
                    for (int guard = 0; ent >= 0x10000 && guard < 4000; guard++)
                    {
                        int tag = 0; long obj = 0, next = 0;
                        Rd(ent, &tag, 4); Rd(ent + 8, &obj, 8); Rd(ent + 0x10, &next, 8);
                        ent = next;
                        if (tag != 1 || obj < 0x10000 || !seen.Add(obj)) continue;
                        int type = 0; Rd(obj + 4, &type, 4);
                        long node = 0; var mtx = new float[16]; bool turn = true;
                        if (type == 0)
                        {
                            long sub = 0; if (!Rd(obj + 0x10, &sub, 8) || sub < 0x10000 || !Rd(sub + 0x50, &node, 8) || node < 0x10000) { skipped++; continue; }
                            fixed (float* m = mtx) if (!Rd(obj + 0x20, m, 64)) { skipped++; continue; }
                            placed++;
                        }
                        else if (type == 3)
                        {
                            if (!Rd(obj + 0x10, &node, 8) || node < 0x10000) { skipped++; continue; }
                            int has = 0; Rd(node + 0x10, &has, 4); turn = has != 0;
                            fixed (float* m = mtx) if (!Rd(node + 0x20, m, 64)) { skipped++; continue; }
                            own++;
                        }
                        else { skipped++; continue; }
                        long mesh = 0; int n = 0;
                        if (!Rd(node + 0x18, &mesh, 8) || mesh < 0x10000 || !Rd(mesh + 0x3C, &n, 4) || n <= 0 || n > 20000) { skipped++; continue; }
                        var raw = new byte[n * 0xA0];
                        fixed (byte* r = raw) if (!Rd(mesh + 0x40, r, raw.Length)) { skipped++; continue; }
                        var t9 = new float[n * 9];
                        fixed (byte* r = raw)
                            for (int i = 0; i < n; i++)
                            {
                                float* t = (float*)(r + (long)i * 0xA0);
                                for (int k = 0; k < 3; k++)
                                {
                                    float lx = t[8 + k * 4], ly = t[9 + k * 4], lz = t[10 + k * 4], wx, wy, wz;
                                    if (turn) { wx = lx * mtx[0] + ly * mtx[4] + lz * mtx[8] + mtx[12]; wy = lx * mtx[1] + ly * mtx[5] + lz * mtx[9] + mtx[13]; wz = lx * mtx[2] + ly * mtx[6] + lz * mtx[10] + mtx[14]; }
                                    else { wx = lx + mtx[12]; wy = ly + mtx[13]; wz = lz + mtx[14]; }
                                    t9[i * 9 + k * 3] = wx; t9[i * 9 + k * 3 + 1] = wy; t9[i * 9 + k * 3 + 2] = wz;
                                    if (wx < minX) minX = wx; if (wx > maxX) maxX = wx; if (wy < minY) minY = wy; if (wy > maxY) maxY = wy; if (wz < minZ) minZ = wz; if (wz > maxZ) maxZ = wz;
                                }
                            }
                        meshes.Add(t9); pieces++; tris += n;
                    }
                }
                Logger.Info("HitNav", $"dungeon collision: {pieces} pieces ({placed} placed, {own} own), {skipped} skipped, {tris} triangles, {count} cells {width} across, from ({minX:0},{minY:0},{minZ:0}) to ({maxX:0},{maxY:0},{maxZ:0})");
                if (pieces == 0) return;
                var a = new Area { LastAdd = Environment.TickCount64 - 10000, Tris = tris, Field = true };
                a.Meshes.AddRange(meshes);
                lock (Gate) { Areas.RemoveAll(x => x.Field); Areas.Add(a); if (Areas.Count > MaxAreas) Areas.RemoveAt(0); }
            }
            catch (Exception e) { Logger.Error("HitNav", "dungeon collision: " + e.Message); }
        }) { IsBackground = true }.Start();
    }

    // ---- towns: the game's list of hit nodes (0.9.48) ----
    // Away from fields and dungeons the collision ray (FUN_18067E500) falls to FUN_18018B2F0, which walks a linked
    // list of hit nodes from *(vol1 + 0xF7DE98) (next at +8) up to the one at *(vol1 + 0xF7DE90). Each node is laid
    // out like a dungeon's own piece: mesh at +0x18, matrix at +0x20 (translation +0x50), turned only when +0x10 is set.
    // 0.9.47: the walking grid didn't reach Mac Anu's harbor ("player is not over any known floor") and the beacon
    // stopped 9 m below the Captain on the transport ship's deck.
    private static long _listHead, _listTail; private static string _listKey = "";
    public static void SetListGlobals(long head, long tail) { _listHead = head; _listTail = tail; _listKey = ""; }
    public static void TownLoaded(string key)
    {
        if (_listHead == 0 || key == _listKey) return;
        _listKey = key;
        new Thread(() =>
        {
            try
            {
                Thread.Sleep(2500);
                if (key != _listKey) return;
                long n = 0, tail = 0; Rd(_listHead, &n, 8); Rd(_listTail, &tail, 8);
                var meshes = new List<float[]>(); var seen = new HashSet<long>();
                int nodes = 0, tris = 0;
                for (int guard = 0; n >= 0x10000 && guard < 20000 && seen.Add(n); guard++)
                {
                    nodes++;
                    var t9 = NodeTris(n, out int cnt);
                    if (t9 != null) { meshes.Add(t9); tris += cnt; }
                    if (n == tail) break;
                    long next = 0; if (!Rd(n + 8, &next, 8)) break; n = next;
                }
                Logger.Info("HitNav", $"town collision for {key}: {nodes} hit nodes, {meshes.Count} with triangles, {tris} triangles");
                // 0.9.51: the latest town list goes to NoSightDump\town.bin (count, then 9 floats a triangle) with a
                // line per node in town_nodes.txt, to see what the harbor and the ship are made of.
                try
                {
                    string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(HitNav).Assembly.Location) ?? ".", "NoSightDump");
                    System.IO.Directory.CreateDirectory(dir);
                    using (var w = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(dir, "town.bin"))))
                    { w.Write(tris); foreach (var m in meshes) foreach (var f in m) w.Write(f); }
                    var sb = new System.Text.StringBuilder();
                    foreach (var m in meshes)
                    {
                        float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
                        for (int i = 0; i < m.Length; i += 3) { x0 = MathF.Min(x0, m[i]); x1 = MathF.Max(x1, m[i]); y0 = MathF.Min(y0, m[i + 1]); y1 = MathF.Max(y1, m[i + 1]); z0 = MathF.Min(z0, m[i + 2]); z1 = MathF.Max(z1, m[i + 2]); }
                        sb.AppendLine($"{m.Length / 9} triangles, x {x0:0} to {x1:0}, y {y0:0} to {y1:0}, z {z0:0} to {z1:0}");
                    }
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "town_nodes.txt"), key + "\n" + sb);
                }
                catch { }
                if (meshes.Count == 0) return;
                var a = new Area { LastAdd = Environment.TickCount64 - 10000, Tris = tris, Field = true };
                a.Meshes.AddRange(meshes);
                lock (Gate) { Areas.RemoveAll(x => x.Field); Areas.Add(a); if (Areas.Count > MaxAreas) Areas.RemoveAt(0); }
            }
            catch (Exception e) { Logger.Error("HitNav", "town collision: " + e.Message); }
        }) { IsBackground = true }.Start();
    }

    // Called while in a town, Arena or other non-field area: (re)reads the list when its first node changes
    // (a new area load builds a new list).
    private static long _tickAt, _lastHeadVal; private static string _diagKey = "";
    public static void TownTick(string baseKey)
    {
        long now = Environment.TickCount64;
        if (_listHead == 0 || now - _tickAt < 2000) return;
        _tickAt = now;
        long h = 0; bool ok = Rd(_listHead, &h, 8);
        if (baseKey != _diagKey)
        {
            _diagKey = baseKey;
            long t = 0; int cnt = 0; Rd(_listTail, &t, 8); Rd(_listHead - 0x90, &cnt, 4);   // 0xF7DE08: the list's count
            Logger.Info("HitNav", $"town hit list in {baseKey}: read {ok}, first 0x{h:X}, last 0x{t:X}, count {cnt}");
        }
        if (!ok || h < 0x10000) return;
        // Mac Anu loads its districts as Haseo moves (0.9.49: the harbor's pieces came in after the warp there, the
        // list's first node unchanged), so the list is read again when its last node or count changes too.
        long tl = 0; int cn = 0; Rd(_listTail, &tl, 8); Rd(_listHead - 0x90, &cn, 4);
        long sig = h ^ (tl * 31) ^ ((long)cn << 48);
        if (sig == _lastHeadVal) return;
        _lastHeadVal = sig;
        TownLoaded(baseKey + "@" + sig.ToString("X"));
    }

    private static float[]? NodeTris(long node, out int n)
    {
        n = 0; long mesh = 0;
        if (!Rd(node + 0x18, &mesh, 8) || mesh < 0x10000) return null;
        int cnt = 0; if (!Rd(mesh + 0x3C, &cnt, 4) || cnt <= 0 || cnt > 20000) return null;
        int has = 0; Rd(node + 0x10, &has, 4);
        var mtx = new float[16]; fixed (float* m = mtx) if (!Rd(node + 0x20, m, 64)) return null;
        var raw = new byte[cnt * 0xA0];
        fixed (byte* r = raw) if (!Rd(mesh + 0x40, r, raw.Length)) return null;
        var t9 = new float[cnt * 9];
        fixed (byte* r = raw)
            for (int i = 0; i < cnt; i++)
            {
                float* t = (float*)(r + (long)i * 0xA0);
                for (int k = 0; k < 3; k++)
                {
                    float lx = t[8 + k * 4], ly = t[9 + k * 4], lz = t[10 + k * 4];
                    if (has != 0) { t9[i * 9 + k * 3] = lx * mtx[0] + ly * mtx[4] + lz * mtx[8] + mtx[12]; t9[i * 9 + k * 3 + 1] = lx * mtx[1] + ly * mtx[5] + lz * mtx[9] + mtx[13]; t9[i * 9 + k * 3 + 2] = lx * mtx[2] + ly * mtx[6] + lz * mtx[10] + mtx[14]; }
                    else { t9[i * 9 + k * 3] = lx + mtx[12]; t9[i * 9 + k * 3 + 1] = ly + mtx[13]; t9[i * 9 + k * 3 + 2] = lz + mtx[14]; }
                }
            }
        n = cnt; return t9;
    }

    // ---- the grid ----
    private const float Cell = 50f, Step = 50f, Drop = 150f, Band0 = 30f, Band1 = 160f, Radius = 25f;
    private const int Layers = 3;

    private sealed class Grid
    {
        public float X0, Y0; public int W, H;
        public float[] Floor = Array.Empty<float>(); // W*H*Layers heights, NaN = none
        public byte[] Blocked = Array.Empty<byte>(); // bit per layer
        public int Walkable;
        public int Idx(int cx, int cy) => cy * W + cx;
        public bool Ok(int c, int l) => !float.IsNaN(Floor[c * Layers + l]) && (Blocked[c] & (1 << l)) == 0;
        public float Hgt(int c, int l) => Floor[c * Layers + l];
    }

    private static Grid Build(List<float[]> meshes)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var m in meshes)
            for (int i = 0; i < m.Length; i += 3)
            {
                if (m[i] < minX) minX = m[i]; if (m[i] > maxX) maxX = m[i];
                if (m[i + 1] < minY) minY = m[i + 1]; if (m[i + 1] > maxY) maxY = m[i + 1];
            }
        var g = new Grid { X0 = minX - Cell, Y0 = minY - Cell };
        g.W = Math.Min(2000, (int)((maxX - minX) / Cell) + 3);
        g.H = Math.Min(2000, (int)((maxY - minY) / Cell) + 3);
        g.Floor = new float[g.W * g.H * Layers];
        Array.Fill(g.Floor, float.NaN);
        g.Blocked = new byte[g.W * g.H];
        var walls = new List<(float[] M, int O)>();
        // floors
        foreach (var m in meshes)
            for (int o = 0; o < m.Length; o += 9)
            {
                float ax = m[o], ay = m[o + 1], az = m[o + 2], bx = m[o + 3], by = m[o + 4], bz = m[o + 5], cx = m[o + 6], cy = m[o + 7], cz = m[o + 8];
                float ux = bx - ax, uy = by - ay, uz = bz - az, vx = cx - ax, vy = cy - ay, vz = cz - az;
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                float len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                if (len < 1e-3f) continue;
                float up = MathF.Abs(nz) / len;
                if (up < 0.55f) { walls.Add((m, o)); continue; }
                int x0 = Math.Max(0, (int)((Math.Min(ax, Math.Min(bx, cx)) - g.X0) / Cell)), x1 = Math.Min(g.W - 1, (int)((Math.Max(ax, Math.Max(bx, cx)) - g.X0) / Cell));
                int y0 = Math.Max(0, (int)((Math.Min(ay, Math.Min(by, cy)) - g.Y0) / Cell)), y1 = Math.Min(g.H - 1, (int)((Math.Max(ay, Math.Max(by, cy)) - g.Y0) / Cell));
                float det = ux * vy - uy * vx;
                if (MathF.Abs(det) < 1e-3f) continue;
                for (int yy = y0; yy <= y1; yy++)
                    for (int xx = x0; xx <= x1; xx++)
                    {
                        float px = g.X0 + (xx + 0.5f) * Cell - ax, py = g.Y0 + (yy + 0.5f) * Cell - ay;
                        float s = (px * vy - py * vx) / det, t = (ux * py - uy * px) / det;
                        if (s < -0.02f || t < -0.02f || s + t > 1.02f) continue;
                        float h = az + s * uz + t * vz;
                        AddFloor(g, g.Idx(xx, yy), h);
                    }
            }
        // walls: block every layer whose walking band the wall crosses, in cells the wall passes through
        foreach (var (m, o) in walls)
        {
            float zlo = Math.Min(m[o + 2], Math.Min(m[o + 5], m[o + 8])), zhi = Math.Max(m[o + 2], Math.Max(m[o + 5], m[o + 8]));
            float bx0 = Math.Min(m[o], Math.Min(m[o + 3], m[o + 6])) - Radius, bx1 = Math.Max(m[o], Math.Max(m[o + 3], m[o + 6])) + Radius;
            float by0 = Math.Min(m[o + 1], Math.Min(m[o + 4], m[o + 7])) - Radius, by1 = Math.Max(m[o + 1], Math.Max(m[o + 4], m[o + 7])) + Radius;
            int x0 = Math.Max(0, (int)((bx0 - g.X0) / Cell)), x1 = Math.Min(g.W - 1, (int)((bx1 - g.X0) / Cell));
            int y0 = Math.Max(0, (int)((by0 - g.Y0) / Cell)), y1 = Math.Min(g.H - 1, (int)((by1 - g.Y0) / Cell));
            for (int yy = y0; yy <= y1; yy++)
                for (int xx = x0; xx <= x1; xx++)
                {
                    int c = g.Idx(xx, yy);
                    float px = g.X0 + (xx + 0.5f) * Cell, py = g.Y0 + (yy + 0.5f) * Cell;
                    float d = MathF.Min(SegDist(px, py, m[o], m[o + 1], m[o + 3], m[o + 4]),
                              MathF.Min(SegDist(px, py, m[o + 3], m[o + 4], m[o + 6], m[o + 7]), SegDist(px, py, m[o + 6], m[o + 7], m[o], m[o + 1])));
                    if (d > Cell * 0.5f + Radius - 10f) continue;
                    for (int l = 0; l < Layers; l++)
                    {
                        float h = g.Floor[c * Layers + l];
                        if (float.IsNaN(h)) continue;
                        if (zhi > h + Band0 && zlo < h + Band1) g.Blocked[c] |= (byte)(1 << l);
                    }
                }
        }
        for (int c = 0; c < g.W * g.H; c++) for (int l = 0; l < Layers; l++) if (g.Ok(c, l)) g.Walkable++;
        return g;
    }

    private static void AddFloor(Grid g, int c, float h)
    {
        int b = c * Layers;
        for (int l = 0; l < Layers; l++)
        {
            float e = g.Floor[b + l];
            if (float.IsNaN(e)) { g.Floor[b + l] = h; return; }
            if (MathF.Abs(e - h) < 60f) { if (h > e) g.Floor[b + l] = h; return; }
        }
        // full: replace the lowest if this one is higher
        int lo = 0; for (int l = 1; l < Layers; l++) if (g.Floor[b + l] < g.Floor[b + lo]) lo = l;
        if (h > g.Floor[b + lo]) g.Floor[b + lo] = h;
    }

    private static float SegDist(float px, float py, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy;
        float t = l2 < 1e-6f ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / l2, 0, 1);
        float qx = ax + t * dx - px, qy = ay + t * dy - py;
        return MathF.Sqrt(qx * qx + qy * qy);
    }

    // The newest area whose floor lies under (x, y) near height z. Builds its grid in the background.
    private static Grid? GridAt(float x, float y, float z, out string why)
    {
        why = "";
        List<Area> list; lock (Gate) list = Areas.Where(a => !a.Field).Concat(Areas.Where(a => a.Field)).ToList();
        if (list.Count == 0) { why = "no collision meshes seen yet"; return null; }
        long now = Environment.TickCount64;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var a = list[i];
            Grid? g; List<float[]> meshes;
            lock (Gate)
            {
                g = a.Grid;
                if (g == null)
                {
                    if (now - a.LastAdd < 1500) { why = "area still loading"; continue; }
                    if (!a.Building)
                    {
                        a.Building = true; meshes = new List<float[]>(a.Meshes);
                        var area = a;
                        new Thread(() =>
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            Grid? built = null;
                            try { built = Build(meshes); } catch (Exception e) { Logger.Error("HitNav", "grid failed: " + e.Message); }
                            lock (Gate) { area.Grid = built; area.Building = false; }
                            if (built != null) Logger.Info("HitNav", $"grid built from {area.Tris} triangles: {built.W} by {built.H} cells, {built.Walkable} walkable, {sw.ElapsedMilliseconds} ms");
                        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
                    }
                    why = "building the walking grid"; continue;
                }
            }
            if (LayerAt(g, x, y, z, out _, out _, 200f)) return g;
        }
        if (why.Length == 0) why = "player is not over any known floor";
        return null;
    }

    private static bool LayerAt(Grid g, float x, float y, float z, out int c, out int l, float tol)
    {
        c = -1; l = -1;
        int cx = (int)((x - g.X0) / Cell), cy = (int)((y - g.Y0) / Cell);
        if (cx < 0 || cy < 0 || cx >= g.W || cy >= g.H) return false;
        c = g.Idx(cx, cy);
        float best = tol;
        for (int k = 0; k < Layers; k++)
        {
            float h = g.Hgt(c, k);
            if (float.IsNaN(h)) continue;
            float d = MathF.Abs(h - z);
            if (d <= best) { best = d; l = k; }
        }
        return l >= 0;
    }

    // Nearest walkable (cell, layer) within r cells of (x, y), at a height near z.
    // The bottom (down) or top (up) of this floor's collision nearest a point: where a dungeon's slope ends and the
    // next floor loads. 0.9.46's log: the cave's ramp went down to a landing at -450 (a Platform there), turned, and
    // the next floor loaded only at -900, where the floor's collision ends (it spans -940 to 801).
    public static (float X, float Y, float Z)? SlopeEnd(float px, float py, float pz, float nearX, float nearY, bool down)
    {
        var g = GridAt(px, py, pz, out _);
        if (g == null) return null;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int c = 0; c < g.W * g.H; c++) for (int k = 0; k < Layers; k++) if (g.Ok(c, k)) { float h = g.Hgt(c, k); if (h < lo) lo = h; if (h > hi) hi = h; }
        if (lo == float.MaxValue) return null;
        float limit = down ? lo + 100f : hi - 100f;
        if (down ? pz <= limit + 150f : pz >= limit - 150f) return null;   // already there
        float best = float.MaxValue; (float, float, float)? r = null;
        for (int cy = 0; cy < g.H; cy++)
            for (int cx = 0; cx < g.W; cx++)
            {
                int c = g.Idx(cx, cy);
                for (int k = 0; k < Layers; k++)
                {
                    if (!g.Ok(c, k)) continue;
                    float h = g.Hgt(c, k);
                    if (down ? h > limit : h < limit) continue;
                    float x = g.X0 + (cx + 0.5f) * Cell, y = g.Y0 + (cy + 0.5f) * Cell;
                    float d = (x - nearX) * (x - nearX) + (y - nearY) * (y - nearY);
                    if (d < best) { best = d; r = (x, y, h); }
                }
            }
        return r;
    }

    private static bool Snap(Grid g, float x, float y, float z, int r, out int c, out int l)
    {
        c = -1; l = -1;
        int cx = (int)((x - g.X0) / Cell), cy = (int)((y - g.Y0) / Cell);
        float best = float.MaxValue;
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
            {
                int xx = cx + dx, yy = cy + dy;
                if (xx < 0 || yy < 0 || xx >= g.W || yy >= g.H) continue;
                int cc = g.Idx(xx, yy);
                for (int k = 0; k < Layers; k++)
                {
                    if (!g.Ok(cc, k)) continue;
                    float dz = MathF.Abs(g.Hgt(cc, k) - z);
                    if (dz > 250f) continue;
                    float s = (dx * dx + dy * dy) * Cell * Cell + dz * dz * 4f;
                    if (s < best) { best = s; c = cc; l = k; }
                }
            }
        return c >= 0;
    }

    private static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 }, DY = { 0, 0, 1, -1, 1, -1, 1, -1 };

    // Which layer of cell nc continues from height h (or -1).
    private static int Next(Grid g, int nc, float h, float step)
    {
        int best = -1; float bd = step;
        for (int k = 0; k < Layers; k++)
        {
            if (!g.Ok(nc, k)) continue;
            // Up by at most a step, down by up to 1.5 m: Haseo steps off a ledge but can't climb one. 0.9.51: the
            // transport ship's gangway has a rail surface above it that rises to 361 and only meets the deck (250)
            // going down, so with steps counted both ways the deck was cut off. The harbor's curb (-47 to 0 in one
            // cell) needed 50.
            float dz = g.Hgt(nc, k) - h, d = MathF.Abs(dz);
            if (dz > step || dz < -Drop) continue;
            if (d <= bd || best < 0) { bd = d; best = k; }
        }
        return best;
    }

    private static long _lastWhyLog; private static string _lastWhy = "";

    // Route points from the player to the target over the collision grid, or null.
    public static List<(float X, float Y, float Z)>? Route(float px, float py, float pz, float tx, float ty, float tz, out string info)
    {
        var g = GridAt(px, py, pz, out info);
        if (g == null) return null;
        if (!Snap(g, px, py, pz, 4, out int sc, out int sl)) { info = "no walkable floor next to the player"; return null; }
        if (!Snap(g, tx, ty, tz, 8, out int gc, out int gl)) { info = "no walkable floor within 4 m of the target"; return null; }
        int N = g.W * g.H * Layers;
        var dist = new float[N]; var prev = new int[N];
        Array.Fill(dist, float.MaxValue);
        int s = sc * Layers + sl, goal = gc * Layers + gl;
        int gx = gc % g.W, gy = gc / g.W;
        var open = new PriorityQueue<int, float>();
        dist[s] = 0; prev[s] = -1; open.Enqueue(s, 0);
        int expanded = 0; bool found = false;
        int near = -1; float nearD = float.MaxValue;
        while (open.TryDequeue(out int u, out float _))
        {
            if (u == goal) { found = true; break; }
            {
                int qc = u / Layers; float qx = g.X0 + (qc % g.W + 0.5f) * Cell - tx, qy = g.Y0 + (qc / g.W + 0.5f) * Cell - ty;
                float qd = qx * qx + qy * qy;
                if (qd < nearD && MathF.Abs(g.Hgt(qc, u % Layers) - tz) < 250f) { nearD = qd; near = u; }
            }
            if (++expanded > 600000) break;
            int uc = u / Layers, ul = u % Layers, ux = uc % g.W, uy = uc / g.W;
            float uh = g.Hgt(uc, ul), du = dist[u];
            for (int k = 0; k < 8; k++)
            {
                int nx = ux + DX[k], ny = uy + DY[k];
                if (nx < 0 || ny < 0 || nx >= g.W || ny >= g.H) continue;
                int nc = g.Idx(nx, ny);
                int nl = Next(g, nc, uh, k < 4 ? Step : Step * 1.4f);
                if (nl < 0) continue;
                if (k >= 4 && (Next(g, g.Idx(nx, uy), uh, Step) < 0 || Next(g, g.Idx(ux, ny), uh, Step) < 0)) continue; // no corner cutting
                float w = (k < 4 ? 1f : 1.4142f) * Cell + MathF.Abs(g.Hgt(nc, nl) - uh) * 0.5f;
                int v = nc * Layers + nl;
                if (du + w < dist[v])
                {
                    dist[v] = du + w; prev[v] = u;
                    float hx = Math.Abs(nx - gx), hy = Math.Abs(ny - gy);
                    open.Enqueue(v, dist[v] + (Math.Max(hx, hy) + 0.4142f * Math.Min(hx, hy)) * Cell);
                }
            }
        }
        // The target itself can stand in a pocket no one walks into (the Captain on a railed stand on the ship's
        // deck, 0.9.51): then go to the reachable spot nearest it, if that is within 6 m.
        bool closest = false;
        if (!found && near >= 0 && nearD <= 600f * 600f) { goal = near; found = true; closest = true; }
        if (!found) { info = $"no walkable way found ({expanded} cells searched)"; return null; }
        var cells = new List<int>();
        for (int v = goal; v != -1; v = prev[v]) { cells.Add(v); if (v == s) break; }
        cells.Reverse();
        // Straighten: keep a point only where walking straight past it would leave the walkable cells.
        var pts = new List<(float X, float Y, float Z)>();
        int anchor = 0;
        for (int i = 2; i < cells.Count; i++)
            if (!Clear(g, cells[anchor], cells[i])) { anchor = i - 1; pts.Add(Center(g, cells[anchor])); }
        if (closest) pts.Add(Center(g, goal)); else pts.Add((tx, ty, tz));
        info = $"{cells.Count} cells, {pts.Count} route points{(closest ? $", ending {MathF.Sqrt(nearD) / 100f:0.0} m from the target (the nearest reachable spot)" : "")}";
        return pts;
    }

    private static (float, float, float) Center(Grid g, int v)
    {
        int c = v / Layers, l = v % Layers;
        return (g.X0 + (c % g.W + 0.5f) * Cell, g.Y0 + (c / g.W + 0.5f) * Cell, g.Hgt(c, l));
    }

    // Is the straight walk from cell a to cell b on walkable cells all the way, without big steps?
    private static bool Clear(Grid g, int a, int b)
    {
        int ac = a / Layers, bc = b / Layers;
        float x0 = ac % g.W + 0.5f, y0 = ac / g.W + 0.5f, x1 = bc % g.W + 0.5f, y1 = bc / g.W + 0.5f;
        float h = g.Hgt(ac, a % Layers);
        int n = (int)(MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0)) * 2) + 1;
        int last = ac;
        for (int i = 1; i <= n; i++)
        {
            float t = (float)i / n;
            int cx = (int)(x0 + (x1 - x0) * t), cy = (int)(y0 + (y1 - y0) * t);
            int c = g.Idx(cx, cy);
            if (c == last) continue;
            int l = Next(g, c, h, Step);
            if (l < 0) return false;
            h = g.Hgt(c, l); last = c;
        }
        return true;
    }

    // A new area (the player warped or changed floors): the last one's walls must not steer a route here. Pieces that
    // came in during the last seconds are the new area's own and stay; the rest is read again.
    public static void NewArea()
    {
        long now = Environment.TickCount64;
        lock (Gate) Areas.RemoveAll(a => a.Field || now - a.LastAdd > 20000);
        _dunLoaded = -1; _fieldLoaded = 0; _listKey = ""; _lastHeadVal = 0;
    }

    // Debug (F11): writes every area's triangles to NoSightDump\area{n}.bin (count, then 9 floats a triangle).
    public static void Dump(string dir)
    {
        List<Area> list; lock (Gate) list = Areas.Where(a => !a.Field).Concat(Areas.Where(a => a.Field)).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            using var w = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(dir, $"area{i}.bin")));
            int n = 0; foreach (var m in list[i].Meshes) n += m.Length / 9;
            w.Write(n);
            foreach (var m in list[i].Meshes) foreach (var f in m) w.Write(f);
        }
        Logger.Info("HitNav", $"dumped {list.Count} areas to {dir}");
    }
}
