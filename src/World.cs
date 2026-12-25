// .hack//N.S.: tracks the game objects in the current area (player, people, enemies, doors, warps, items).
// Every field object is a ccGobj. Its shared virtual slot 2 (vol1 0x45E4C0) copies the object's position block
// at +0x120 into +0x140 and on into its 3D model, once per frame. Hooking it gives every object, every frame.
// The class name comes from the object's own RTTI, so a door is known as a door without guessing.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal enum Kind { Player, Party, Person, Enemy, Door, Warp, Item, Lift, Other, Objective }

internal sealed class Thing
{
    public IntPtr Address; public string Class = ""; public Kind Kind;
    public float X, Y, Z; public long Seen; public int Id;
    public string Label = "";
    public bool Open; public int DoorLog = -1;       // a Steam Door that has been opened (see Record)
    public bool Safe = true; // a Steam Blaster that isn't blowing steam now (see World.Record)
    public int WarpIdx = -1; public byte WarpFlags; // dungeon Warp Points: pair number +0x1E0, flags +0x1E2
    public int Floor = -1;  // an objective's own floor (Objectives.cs), -1 when not known
    public float X0, Y0;    // where it first appeared (Arena: which side it started on)
    public bool Placed;     // from the area's placement list: not out yet (see World.WalkPlaced)
    public int NameTries;   // the game's own display name for the object (gobj+0x48), e.g. "Save Shop"
    public string Name => World.Describe(this);
}

internal static unsafe class World
{
    // mov eax,[rcx+placed]; mov rdx,rcx; mov [rcx+placed+20],eax; and so on. The offsets themselves are left open
    // (0x120 in Volume 1, 0xE0 in 2, 0x160 in 3 and 4) and checked against Layout once found.
    private static readonly short[] SyncPattern = {
        0x8B,0x81,-1,-1,0x00,0x00,0x48,0x8B,0xD1,0x89,0x81,-1,-1,0x00,0x00,0x8B,0x81,-1,-1,0x00,0x00,
        0x89,0x81,-1,-1,0x00,0x00,0x8B,0x81,-1,-1,0x00,0x00 };
    [Function(CallingConventions.Microsoft)] public delegate void SyncFn(IntPtr gobj);
    private static readonly List<object> Keep = new();
    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, Thing> Things = new();
    private static readonly Dictionary<IntPtr, string> ClassOfVtable = new();
    private static long _modLo, _modHi;
    private static int _nextId = 1;
    private static long _calls;

    // Listener forward on the ground, from the player's movement. "A" and "B" are the two ground axes;
    // which of x, y, z is up is learned from movement (the axis that changes least while walking).
    public static float HeadingA = 0, HeadingB = 1;
    private static float _lastA, _lastB; private static bool _havePlayer;
    private static float _mx, _my, _mz; private static float _px, _py, _pz;
    // Up is z: in the 0.2.2 log every town object has x and y spread over about -20000 to 23000 and z
    // between 0 and 1240 (door heights). Learning it from movement went wrong when the player choice jumped.
    public static int Up = 2; // 0 = x, 1 = y, 2 = z
    public static (float A, float B, float U) Ground(Thing t) => Up switch
    {
        0 => (t.Y, t.Z, t.X), 2 => (t.X, t.Y, t.Z), _ => (t.X, t.Z, t.Y)
    };

    public static void Install(string file, IntPtr moduleBase)
    {
        if (Program.Hooks == null) return;
        long addr = GameText.FindIn(moduleBase, SyncPattern);
        if (addr == 0) { Logger.Info("World", $"object sync not found in {file}"); return; }
        var L = Layout.Now;
        int placed = *(int*)(addr + 2);
        if (placed != L.Placed) { Logger.Info("World", $"object position is at +0x{placed:X} in {file}, expected +0x{L.Placed:X}: objects not read"); return; }
        byte* b = (byte*)moduleBase; int pe = *(int*)(b + 0x3C);
        _modLo = moduleBase.ToInt64(); _modHi = _modLo + *(int*)(b + pe + 0x50);
        lock (Gate) { Things.Clear(); ClassOfVtable.Clear(); }
        _file = file;
        long cs = GameText.FindIn(moduleBase, CameraPattern);
        if (cs != 0 && *(byte*)(cs + 15) != L.Eye) cs = 0;   // the eye is kept somewhere else in this build
        _cameraGlobal = cs == 0 ? 0 : cs + 13 + *(int*)(cs + 9);
        Logger.Info("World", cs == 0 ? $"camera not found in {file}" : $"camera global in {file} at offset 0x{_cameraGlobal - _modLo:X}");
        Logger.Info("World", $"object sync in {file} at 0x{addr:X} (offset 0x{addr - _modLo:X})");
        IHook<SyncFn>? hook = null;
        long gs = GameText.FindIn(moduleBase, GroupPattern);
        _groupGlobal = gs == 0 ? 0 : gs + 6 + 7 + *(int*)(gs + 9);
        if (L.Volume > 1) _groupGlobal = _modLo + L.Groups;   // Volume 2 has no code this pattern fits
        Logger.Info("World", _groupGlobal == 0 ? $"object groups not found in {file}" : $"object groups global in {file} at offset 0x{_groupGlobal - _modLo:X}");
        long ss = GameText.FindIn(moduleBase, SpawnPattern);
        _spawnGlobal = ss == 0 ? 0 : ss + 7 + *(int*)(ss + 3);
        if (L.Volume > 1) _spawnGlobal = _modLo + L.Spawns;
        long fs = GameText.FindIn(moduleBase, AreaStatePattern);
        _areaGlobal = fs == 0 ? 0 : fs + 7 + *(int*)(fs + 3);
        Logger.Info("World", $"spawn list global at 0x{(_spawnGlobal == 0 ? 0 : _spawnGlobal - _modLo):X}, area state at 0x{(_areaGlobal == 0 ? 0 : _areaGlobal - _modLo):X}");
        SyncFn detour = g =>
        {
            try { Record(g); } catch { }
            try { long t = Environment.TickCount64; if (t - _lastWalk >= 250) { _lastWalk = t; Walk(); } } catch { }
            hook!.OriginalFunction(g);
        };
        hook = Program.Hooks.CreateHook(detour, addr).Activate();
        Keep.Add(detour); Keep.Add(hook);
    }

    // The field camera (Ghidra: FUN_180267EF0 sets it): eye at +0x60, look-at point at +0x70, z up.
    // Its global is found by the setter's bytes: 48 83 EC 38 8B 02 48 8B 0D [rel32] 89 41 60 4C 8D 51 60 8B 42 04 4C 8D 49 70
    private static readonly short[] CameraPattern = { 0x48,0x83,0xEC,0x38,0x8B,0x02,0x48,0x8B,0x0D,-1,-1,-1,-1,0x89,0x41,-1,0x4C,0x8D,0x51,-1,0x8B,0x42,0x04 };
    private static long _cameraGlobal;
    public static bool CameraTarget(out float x, out float y)
    {
        x = y = 0;
        if (_cameraGlobal == 0) return false;
        long cam = *(long*)_cameraGlobal;
        if (cam < 0x10000 || (cam & 7) != 0) return false;
        float* at = (float*)(cam + Layout.Now.LookAt);
        x = at[0]; y = at[1];
        return float.IsFinite(x) && float.IsFinite(y);
    }

    public static bool CameraFacing(out float a, out float b)
    {
        a = 0; b = 1;
        if (_cameraGlobal == 0) return false;
        long cam = *(long*)_cameraGlobal;
        if (cam < 0x10000 || (cam & 7) != 0) return false;
        float* eye = (float*)(cam + Layout.Now.Eye), at = (float*)(cam + Layout.Now.LookAt);
        float dx = at[0] - eye[0], dy = at[1] - eye[1], d = MathF.Sqrt(dx * dx + dy * dy);
        if (!float.IsFinite(d) || d < 1e-3f) return false;
        a = dx / d; b = dy / d; return true;
    }

    // Only for the part that is actually going away: vol1 loads a moment before the title is reported unloaded,
    // and in 0.3.5 that late title cleanup wiped vol1's module range, so every object was thrown away ("no player").
    private static string _file = "";
    public static void Unloaded(string file)
    {
        if (!file.Equals(_file, StringComparison.OrdinalIgnoreCase)) return;
        Landmarks.Save(); lock (Gate) Things.Clear(); _modLo = _modHi = 0; _havePlayer = false; _cameraGlobal = 0; _file = "";
        Pathing.Unloaded(); TileNav.Unloaded(); Objectives.Unloaded();
    }

    // Every object of the area, near or not: the game keeps them in groups (vol1 0x45E750 files each new object
    // into a ccGameObjGrp by its group number, 0x460980 links it in). Manager = *global: +0 first group.
    // Group: +0x10 next group, +0x18 first object. Object: +0x18 next object. An object leaves its group when it
    // is destroyed (killed, broken, opened and gone), so whatever is in the groups is still there.
    // Pattern: call [..]; mov rax,[rip+global]; xor ebp,ebp; mov ebx,ebp; mov rcx,[rax]; test rcx,rcx; je; cmp
    private static readonly short[] GroupPattern = { 0xFF,0x15,-1,-1,-1,-1,0x48,0x8B,0x05,-1,-1,-1,-1,0x33,0xED,0x8B,0xDD,0x48,0x8B,0x08,0x48,0x85,0xC9,0x74,0x13,0x39 };
    private static long _groupGlobal, _lastWalk; private static string _walkKey = ""; private static long _walkLogAt;
    private static bool Ptr(long p) => p > 0x10000 && p < 0x7FFFFFFFFFFF && (p & 7) == 0;
    // Chim things (Chim Spheres, Chim Trees and their parts) and Steam Doors only show while near (TheBlindOni).
    private static bool NearOnly(string c) => c.Contains("Chim");   // Steam Doors are listed from the start since 0.9.29 (TheBlindOni)
    // The area's placement list (vol1 FUN_180441FC0 runs FUN_180370DF0 on each record every frame): every
    // enemy group, chest, jar and gadget of the dungeon or field, whether it has appeared yet or not. The game
    // only creates the object when the player comes near (FUN_180371810), so the object groups above miss
    // everything far away. Record: +8 next, +0x14 state (1 waiting to appear, 2 and 3 out, 4 cleared and
    // waiting to come back), +0x20 category (5 enemies, 6 gadgets), +0x24 type, +0x34 area, +0x38/+0x3A/+0x3C
    // area parts and floor (matched against the area state object, as the game does), +0x40 position.
    // Gadget types (FUN_1804FD870): 0x0B item box, 0x0D and 0x60 breakable jars, 4 barrel, 0x6B Tim box,
    // 9 item statue, 0x0E platform, 0x0C and 0x24 to 0x26 Steam Doors, 0x36 to 0x38 trap boxes; 0x21 Chim Trees,
    // 0x29 Chim Buttons, 0x2D to 0x30 Chim Spheres (left out), 0x27 steam traps.
    // mov rcx,[rip+spawn list]; test byte [rcx+2C],1; jne; mov rcx,[rcx]; test rcx,rcx
    private static readonly short[] SpawnPattern = { 0x48,0x8B,0x0D,-1,-1,-1,-1,0xF6,0x41,0x2C,0x01,0x75,-1,0x48,0x8B,0x09,0x48,0x85,0xC9 };
    // mov rax,[rip+area state]; movzx eax,word [rax+12]; ret (the floor getter TileNav uses)
    private static readonly short[] AreaStatePattern = { 0x48,0x8B,0x05,-1,-1,-1,-1,0x0F,0xB7,0x40,0x12,0xC3 };
    private static long _spawnGlobal, _areaGlobal;
    private static List<Thing> _placed = new();
    private static string _placedLogKey = "";
    private static string? PlacedClass(int cat, int type) => cat == 5 ? "ccGobjEnemyNormalS" : cat != 6 ? null : Layout.Now.Gadget(type);
    private static void WalkPlaced()
    {
        var list = new List<Thing>();
        if (_spawnGlobal != 0 && _areaGlobal != 0)
        {
            long mgr = *(long*)_spawnGlobal, st = *(long*)_areaGlobal;
            if (Ptr(mgr) && Ptr(st))
            {
                int area = *(int*)(st + 0xC); short a1 = *(short*)(st + 0x10), fl = *(short*)(st + 0x12), a3 = *(short*)(st + 0x14);
                long r = *(long*)mgr; int n = 0, ra = Layout.Now.RecArea, rp = Layout.Now.RecPart, at = Layout.Now.RecAt;
                var counts = new Dictionary<string, int>();
                while (Ptr(r) && n++ < 4096)
                {
                    int state = *(int*)(r + 0x14), cat = *(int*)(r + 0x20); short type = *(short*)(r + 0x24);
                    bool here = *(int*)(r + ra) == area && *(short*)(r + rp) == a1 && *(short*)(r + rp + 2) == fl && *(short*)(r + rp + 4) == a3;
                    if (here)
                    {
                        string ck = $"cat {cat} type 0x{type:X} state {state}"; counts[ck] = counts.TryGetValue(ck, out var k) ? k + 1 : 1;
                        string? cls = PlacedClass(cat, type);
                        float x = *(float*)(r + at), y = *(float*)(r + at + 4), z = *(float*)(r + at + 8);
                        if (state == 1 && cls != null && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) && (x != 0 || y != 0))
                            list.Add(new Thing { Address = (IntPtr)r, Class = cls, Kind = KindOf(cls), X = x, Y = y, Z = z, Id = 600000 + n, Placed = true, Label = cls == "ccGobjGimDungeonDoor" ? "Steam Door" : "" });
                    }
                    r = *(long*)(r + 8);
                }
                string key = $"{area}_{a1}_{fl}_{a3}";
                if (key != _placedLogKey)
                {
                    _placedLogKey = key;
                    Logger.Info("World", $"placements on area {key}: {list.Count} not out yet;{string.Join(",", counts.Select(kv => $" {kv.Key} x{kv.Value}"))}");
                }
            }
        }
        lock (Gate) _placed = list;
    }

    private static void Walk()
    {
        try { WalkPlaced(); } catch { }
        if (_groupGlobal == 0) return;
        long mgr = *(long*)_groupGlobal; if (!Ptr(mgr)) return;
        long grp = *(long*)mgr; int groups = 0, objs = 0;
        var counts = new Dictionary<string, int>();
        while (Ptr(grp) && groups++ < 512)
        {
            long o = *(long*)(grp + 0x18); int n = 0;
            while (Ptr(o) && n++ < 8192)
            {
                long vt = *(long*)o;
                if (vt >= _modLo && vt < _modHi)
                {
                    string c = ClassName((IntPtr)vt);
                    if (!NearOnly(c)) { Record((IntPtr)o); objs++; counts[c] = counts.TryGetValue(c, out var k) ? k + 1 : 1; }
                }
                o = *(long*)(o + 0x18);
            }
            grp = *(long*)(grp + 0x10);
        }
        // Once per area (and every 2 minutes): what the area holds, so a log shows what was known from the start.
        string key = ""; try { key = Trails.AreaKey(); } catch { }
        long now = Environment.TickCount64;
        if (key != _walkKey || now - _walkLogAt > 120000)
        {
            _walkKey = key; _walkLogAt = now;
            var sb = new System.Text.StringBuilder();
            foreach (var kv in counts) sb.Append($" {kv.Key} x{kv.Value},");
            Logger.Info("World", $"area {key} holds {objs} objects in {groups} groups:{sb.ToString().TrimEnd(',')}");
        }
    }

    private static void Record(IntPtr g)
    {
        _calls++;
        long vt = *(long*)g;
        if (vt < _modLo || vt >= _modHi) return;
        // Position as drawn: the object's model (gobj+0x90) at +0x90. Plain objects copy +0x120 there (0x45E4C0);
        // the player copies its live position from +0xE0 (ccGobjPc update 0x504280). Fall back to +0x120.
        var L = Layout.Now;   // the offsets named in these notes are Volume 1's
        float* p = (float*)(g + L.Placed);
        long model = *(long*)(g + L.Model);
        if (model > 0x10000 && (model & 7) == 0) p = (float*)(model + 0x90);
        float x = p[0], y = p[1], z = p[2];
        // Some town doors' models sit at 0 0 0 (a second @HOME in Mac Anu, the Bike Shop, Wooden Boxes): their
        // own placement at +0x120 is used then, so they can be found at all.
        if (x == 0 && y == 0 && z == 0) { float* q = (float*)(g + L.Placed); if (float.IsFinite(q[0]) && (q[0] != 0 || q[1] != 0)) { x = q[0]; y = q[1]; z = q[2]; } }
        // Avatars (AvatarBase: Skeith, Tarvos...) keep their model at +0xA8 and their live position at +0xE0
        // (FUN_1804786E0): +0x90 and +0x120 read 0 0 0, so 0.9.37 had "no player" for four whole Avatar battles.
        if (x == 0 && y == 0 && z == 0) { float* e = (float*)(g + L.Live); if (float.IsFinite(e[0]) && (e[0] != 0 || e[1] != 0 || e[2] != 0)) { x = e[0]; y = e[1]; z = e[2]; } }
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return;
        long now = Environment.TickCount64;
        lock (Gate)
        {
            // An object freed and its memory reused by another kind of object is a new thing: 0.9.14 kept a trap
            // box's entry, which then took the position of whatever moved into its memory and "followed" TheBlindOni.
            if (Things.TryGetValue(g, out var old0) && old0.Class != ClassName((IntPtr)vt)) Things.Remove(g);
            if (!Things.TryGetValue(g, out var t))
            {
                string cls = ClassName((IntPtr)vt);
                t = new Thing { Address = g, Class = cls, Kind = KindOf(cls), Id = _nextId++, X0 = x, Y0 = y };
                Things[g] = t;
                Logger.Info("World", $"new {cls} #{t.Id} at {x:0.0} {y:0.0} {z:0.0}");
            }
            t.X = x; t.Y = y; t.Z = z; t.Seen = now;
            // Steam Doors (ccGobjGimDungeonDoor): the door's state block at +0x98 holds the state (int) and the
            // state before it (int +4). 0.7.5's log: a closed door is state 1 (before 0); paying Chim plays
            // state 2 (opening) and leaves state 1 with 2 before it, and doors already open when an area loads
            // read state 1, before 2. So state 2, or state 1 after 2, means open.
            if (t.Class == "ccGobjGimDungeonDoor")
            {
                long sb = *(long*)(g + L.Block);
                if (sb > 0x10000 && (sb & 3) == 0)
                {
                    int s0 = *(int*)sb, s1 = *(int*)(sb + 4);
                    bool open = s0 == 2 || (s0 == 1 && s1 == 2);
                    if (open != t.Open || t.DoorLog != s0 * 16 + s1) { t.DoorLog = s0 * 16 + s1; Logger.Info("World", $"Steam Door #{t.Id} state {s0}, before {s1}{(open ? ", open" : "")}"); }
                    t.Open = open;
                }
            }
            // Dungeon Warp Points: their link fields, logged once each, to learn how the game pairs them
            // (gimwp.cpp: the partner is found by +0x1E0 against another's +0x1D0).
            if (t.Class == "ccGobjGimWarpPoint") { t.WarpIdx = *(short*)(g + L.WarpTo); t.WarpFlags = *(byte*)(g + L.WarpFlags); }
            if (t.Class == "ccGobjGimWarpPoint" && t.DoorLog == -1 && t.NameTries >= 200 && (x != 0 || y != 0) && (t.DoorLog = 0) == 0)
                Logger.Info("World", $"Warp Point #{t.Id} at {x:0} {y:0}: type {*(short*)(g + 0x2C)}, from {*(int*)(g + L.WarpFrom)}, {*(int*)(g + L.WarpFrom + 4)}, to {*(short*)(g + L.WarpTo)}, flags {*(byte*)(g + L.WarpFlags)}");
            // Steam Blasters (ccGobjGimSteamTrap, update 0x4D61D0): state block at +0x98, int state and byte
            // +0x10 "working". State 1 blows steam for 90 frames, then state 0x0B (steam off) for about a second
            // plus the end of its animation, then 1 again. Not working (a Steam Switch hit) means it stays off.
            if (t.Class == "ccGobjGimSteamTrap")
            {
                long sb = *(long*)(g + L.Block);
                if (sb > 0x10000 && (sb & 3) == 0)
                {
                    int s0 = *(int*)sb; byte on = *(byte*)(sb + 0x10);
                    bool safe = on == 0 || s0 == 0x0B;
                    if (safe != t.Safe && t.DoorLog++ < 4) Logger.Info("World", $"Steam Blaster #{t.Id} {(safe ? "off" : "blowing")} (state {s0}, working {on})");
                    t.Safe = safe;
                }
            }
            // Display name, set by the game's object setup 0x45E750: strncpy(gobj+0x48, name, 0x40).
            // Read again every so often, not only once: the game reuses an object's memory for the next person
            // of the same class, so 0.9.30 kept "Material Shop" on three other people in Lumina Cloth, and the
            // Arena's "Reception" was renamed Material Shop and dropped from the remembered places.
            if ((t.NameTries++ & 31) == 0)
            {
                byte* nb = (byte*)(g + 0x48); int len = 0;
                while (len < 0x40 && nb[len] != 0) len++;
                string nm = len > 0 ? System.Text.Encoding.UTF8.GetString(nb, len).Trim() : "";
                if (nm.Length > 0 && nm != t.Label)
                {
                    Logger.Info("World", t.Label.Length == 0 ? $"#{t.Id} {t.Class} is named \"{nm}\"" : $"#{t.Id} {t.Class} renamed \"{t.Label}\" to \"{nm}\"");
                    if (t.Label.Length > 0) t.Id = _nextId++;   // another person now: a new thing, so a beacon on the old one doesn't follow
                    t.Label = nm;
                }
            }
        }
    }

    public static string ClassNameOf(IntPtr vt) { if ((long)vt < _modLo || (long)vt >= _modHi) return "?"; lock (Gate) return ClassName(vt); }

    // MSVC x64 RTTI: vtable[-1] is the complete object locator; +12 type descriptor RVA, +20 the locator's own RVA.
    private static string ClassName(IntPtr vt)
    {
        if (ClassOfVtable.TryGetValue(vt, out var n)) return n;
        n = "?";
        long col = *(long*)(vt - 8);
        if (col >= _modLo && col < _modHi)
        {
            long imageBase = col - *(int*)(col + 20);
            long td = imageBase + *(int*)(col + 12);
            if (td >= _modLo && td < _modHi)
            {
                string raw = Marshal.PtrToStringAnsi((IntPtr)(td + 16)) ?? "?";
                n = raw.StartsWith(".?AV") ? raw.Substring(4).TrimEnd('@') : raw;
            }
        }
        ClassOfVtable[vt] = n;
        return n;
    }

    private static bool IsService(string n) => n.Contains("Shop") || n.Contains("Grunty") || n.Contains("Clerk") || n.Contains("Market")
        || n is "Kiosk" or "Reception" or "Gatekeeper" or "Guild Master" or "Dr. Pao" or "Bank" or "Elevator";
    private static Kind KindOf(string c)
    {
        // ccGobjPc are the other players in town ("Wing", "NOVA", "Kestrel Clerk"); ccGobjSpc are the story
        // characters (Haseo, IYOTEN, Asta). The player is picked from these by the camera (PickPlayer).
        if (c is "ccGobjPc" or "ccGobjSpc") return Kind.Person;
        if (c is "ccGobjBpc" or "ccGobjSpcEnd" or "ccGobjSpcAida" or "ccGobjSpcFia" or "ccGobjSpcTen" or "ccGobjSpcTih" || c.StartsWith("ccGobjBattleAISpc") || c.StartsWith("ccPuppet")) return Kind.Party;
        if (c.Contains("Npc")) return Kind.Person;
        if (c.Contains("Enemy") || c is "ccGobjDoppel") return Kind.Enemy;   // Destroyers are dungeon traps, not enemies (0.9.47, TheBlindOni)
        // Avatar battles (RTTI AvatarBase): Haseo's Skeith (AvatarNewSkeith) is the player, the other avatars
        // (AvatarMagus, AvatarKite, AvatarMacha, AvatarTarvos...) are the enemy; shots, cameras and parts are not.
        if (IsAvatarEnemy(c)) return Kind.Enemy;
        if (c.Contains("TrapDoor")) return Kind.Other;   // Volumes 2 to 4: a trap in the floor, not a way through
        if (c.Contains("Door") || c.Contains("OutDungEntrance")) return Kind.Door;
        if (c.Contains("Warp") || c.Contains("ChaosGate") || c.Contains("WPStart")) return Kind.Warp;
        if (c.Contains("ItemBox") || c.Contains("ItemStatue") || c.Contains("TimBox") || c.Contains("TrapBox") || c.Contains("TimBarrel") || c.Contains("BreakObj")) return Kind.Item;
        if (c.Contains("Lift") || c.Contains("Platform") || c.Contains("EvMachine") || c.Contains("Elevator")) return Kind.Lift;
        return Kind.Other;
    }

    public static string Describe(Thing t) => t.Label.Length > 0 && (t.Kind != Kind.Enemy || t.Class == "ccGobjBpc") ? t.Label + (t.Kind == Kind.Door && !t.Label.Contains("oor") ? " door" : "") : DescribeKind(t);

    private static string DescribeKind(Thing t) => t.Kind switch
    {
        Kind.Person => "person",
        Kind.Enemy => "enemy",
        Kind.Door => "door",
        Kind.Warp => t.Class.Contains("ChaosGate") ? "Chaos Gate" : t.Class.Contains("TownWarp") ? "town warp" : "warp point",
        Kind.Item => t.Class.Contains("Statue") ? "item statue" : t.Class.Contains("Trap") ? "trap box" : "item box",
        Kind.Lift => "lift",
        Kind.Party => "party member",
        _ => t.Class.StartsWith("ccGobjGim") ? Spaced(t.Class.Substring(9)) : Spaced(t.Class.Replace("ccGobj", ""))
    };

    private static string Spaced(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++) { if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' '); sb.Append(char.ToLowerInvariant(s[i])); }
        return sb.ToString();
    }

    private static string _listKey = ""; private static long _keyChangedAt;
    // Chests opened this visit (by position): see Navigator.MarkTaken.
    public static readonly HashSet<(int, int)> Taken = new();
    public static void MarkTaken(Thing t) { lock (Gate) Taken.Add(((int)(t.X / 50), (int)(t.Y / 50))); Logger.Info("World", $"{t.Name} #{t.Id} opened, leaves the list"); }
    // Snapshot of things seen in the last half second.
    public static List<Thing> Current(out Thing? player)
    {
        long now = Environment.TickCount64;
        var list = new List<Thing>(); player = null;
        string key = ""; try { key = Trails.AreaKey(); } catch { }
        if (key != _listKey) { _listKey = key; _keyChangedAt = now; Taken.Clear(); if (!key.StartsWith("k2_", StringComparison.Ordinal)) ArenaFoes.Clear(); }
        lock (Gate)
        {
            var dead = new List<IntPtr>();
            foreach (var kv in Things)
            {
                // Things that never move (warps, doors, lifts, shop keepers) are only updated by the game while near
                // or in view, so they kept dropping out of the list: the Warp Point by the Chaos Gate and the one in
                // the town centre went missing and the next warp offered was far away. They stay listed for a
                // minute after they were last seen in this area.
                var k0 = kv.Value;
                bool still = k0.Kind is Kind.Warp or Kind.Door or Kind.Lift || k0.Class == "ccGobjNpc";
                // Treasure chests and statues stay listed for the whole visit until they are opened (TheBlindOni: so a
                // field or dungeon can be cleared of them, the Area Result counts them). Jars and other breakables
                // vanish when broken, so they aren't kept.
                bool chest = k0.Kind == Kind.Item && !k0.Class.Contains("BreakObj");
                if (chest && Taken.Contains(((int)(k0.X / 50), (int)(k0.Y / 50)))) continue;
                long keep = chest && k0.Seen >= _keyChangedAt ? 3600000 : still && k0.Seen >= _keyChangedAt ? 60000 : 500;
                if (now - kv.Value.Seen > Math.Max(3000, keep)) { dead.Add(kv.Key); continue; }
                if (now - kv.Value.Seen > keep) continue;
                var t = kv.Value;
                if ((t.X == 0 && t.Y == 0 && t.Z == 0) || MathF.Abs(t.Z) >= 9999) continue; // parked spares and hidden cutscene actors
                if (t.Open) continue;   // opened Steam Doors leave the lists
                var c = new Thing { Address = t.Address, Class = t.Class, Kind = t.Kind, X = t.X, Y = t.Y, Z = t.Z, Seen = t.Seen, Id = t.Id, Label = t.Label, Safe = t.Safe, WarpIdx = t.WarpIdx, WarpFlags = t.WarpFlags };
                // The Arena (area kind 2): Haseo's party are ccGobjSpc there and the other team are ccGobjBpc,
                // which elsewhere are party members. 0.9.31 counted SUI, dicca and Gomasaba as party: no battle
                // was seen and no sound played.
                if (c.Class == "ccGobjBpc" && key.StartsWith("k2_", StringComparison.Ordinal)) c.Kind = Kind.Enemy;
                // (0.9.55: event NPCs in towns and story characters in k5_ places are no longer made objectives; in Mac
                // Anu it made 18 "objectives" and the beacon kept going to the Captain, TheBlindOni.)
                // Endrance (ccGobjSpcEnd) in the Arena is the champion Haseo fights, not party: 0.9.46 counted him as
                // party in the Demon Palace final and no battle sound played (TheBlindOni).
                if (c.Class.Length > 9 && c.Class.StartsWith("ccGobjSpc") && key.StartsWith("k2_", StringComparison.Ordinal)) c.Kind = Kind.Enemy;
                // Story matches (the Demon Palace Tournament: Bordeaux, Negimaru, Grein) bring the other team as
                // ccGobjSpc, like Haseo's own. The other team starts at the far end (y -400 to -482, 0.9.37 log);
                // their names stay enemies for the rest of the visit, even when a scene makes them again elsewhere.
                if (key.StartsWith("k2_", StringComparison.Ordinal) && c.Class == "ccGobjSpc" && c.Label.Length > 0 && c.Label != "Haseo")
                {
                    if (t.Y0 < -350 && t.Y0 > -560 && MathF.Abs(t.X0) < 250) ArenaFoes.Add(c.Label);
                    if (ArenaFoes.Contains(c.Label)) c.Kind = Kind.Enemy;
                }
                list.Add(c);
            }
            foreach (var d in dead) Things.Remove(d);
            // Placed things not out yet, unless a real one of the same kind is already there.
            foreach (var p in _placed)
            {
                if (p.Kind == Kind.Item && Taken.Any(tk => MathF.Abs(tk.Item1 * 50 - p.X) < 200 && MathF.Abs(tk.Item2 * 50 - p.Y) < 200)) continue;
                if (list.Exists(t => t.Kind == p.Kind && MathF.Abs(t.X - p.X) < 400 && MathF.Abs(t.Y - p.Y) < 400)) continue;
                list.Add(new Thing { Address = p.Address, Class = p.Class, Kind = p.Kind, X = p.X, Y = p.Y, Z = p.Z, Seen = now, Id = p.Id, Placed = true, Label = p.Label });
            }
        }
        // The floor's warps as the game pairs them (0.9.36 log, Spiral Dungeon): numbers 0 to 37 in +0x1E0, each
        // even one (flag 4 set in +0x1E2) sends you to the next odd one, which only receives. #52 at 21000 28600
        // sends to #53 at 46600 28600; standing on #53 did nothing.
        var wl = new List<(float FX, float FY, float TX, float TY)>();
        foreach (var a in list)
        {
            if (a.Class != "ccGobjGimWarpPoint" || a.WarpIdx < 0 || (a.WarpFlags & 4) == 0 || (a.X == 0 && a.Y == 0)) continue;
            var b = list.FirstOrDefault(o => o.Class == "ccGobjGimWarpPoint" && o.WarpIdx == (a.WarpIdx ^ 1) && !(o.X == 0 && o.Y == 0));
            if (b != null) wl.Add((a.X, a.Y, b.X, b.Y));
        }
        GameWarps = wl;
        var picked = PickPlayer(list);
        if (picked != null) list.RemoveAll(t => t.Id == picked.Id);
        player = picked;
        // Inside a building (k1_..._N, N not 0: an @HOME, Raven's guild hall, a shop) the town stays loaded around
        // it, far away: 0.9.37 listed Mac Anu's Gatekeeper, Warp Points and shops in Raven's @HOME, the beacon
        // routed to them and they were remembered as the hall's places. Only what is within 45 m is in the room.
        string bk0 = key.Length > 0 && key.Split('_').Length >= 4 ? key : "";
        if (picked != null && bk0.StartsWith("k1_", StringComparison.Ordinal) && !bk0.Split('_')[3].Equals("0"))
            list.RemoveAll(t => t.Kind != Kind.Party && (t.Class is "ccGobjGimChaosGate" or "ccGobjGimTownWarp"
                || (t.X - picked.X) * (t.X - picked.X) + (t.Y - picked.Y) * (t.Y - picked.Y) > 4500f * 4500f));
        return list;
    }

    // The game keeps several ccGobjPc (spares parked at 0,0,0) and uses ccGobjSpc for characters in scenes.
    // The player is the Pc or Spc that has moved most over the last few seconds; if nothing moved, the last pick stays.
    private static readonly Dictionary<int, (float X, float Y, long T)> Anchor = new();
    private static readonly Dictionary<int, float> Moved = new();
    private static int _playerId;
    public static bool IsAvatarSelf(string c) => c.StartsWith("Avatar") && c.Contains("Skeith") && !IsAvatarPart(c);
    public static bool IsAvatarEnemy(string c) => (c.StartsWith("Avatar") && !c.Contains("Skeith") || c.StartsWith("AidaGateKeeper") || c.StartsWith("AidaOswald") || c.StartsWith("AidaVictorian")) && !IsAvatarPart(c);
    // The AIDA bosses of Volumes 2 to 4 (AidaGateKeeper, AidaOswald, AidaVictorian) are Avatars to the game too: same base class.
    private static bool IsAvatarPart(string c) => c.Contains("Shot") || c.Contains("Cam") || c.Contains("Plugin") || c.Contains("Field") || c.Contains("Control")
        || c.Contains("Gauge") || c.Contains("Message") || c.Contains("Root") || c.Contains("Option") || c.Contains("Drain") || c.Contains("Funnel") || c.Contains("Beam")
        || c.Contains("BackPack") || c.Contains("Sickle") || c.Contains("Pattern");   // what the later Skeiths carry, Volumes 3 and 4
    public static bool AvatarBattle;
    private static readonly HashSet<string> ArenaFoes = new();
    public static volatile List<(float FX, float FY, float TX, float TY)> GameWarps = new();

    private static Thing? PickPlayer(List<Thing> list)
    {
        // In an Avatar battle the player is Skeith.
        var ske = list.Find(t => IsAvatarSelf(t.Class));
        AvatarBattle = ske != null && list.Exists(t => IsAvatarEnemy(t.Class));
        if (ske != null)
        {
            if (ske.Id != _playerId) { _playerId = ske.Id; Logger.Info("World", $"player is {ske.Class} #{ske.Id} (Avatar battle)"); }
            ske.Kind = Kind.Player; return ske;
        }
        long now = Environment.TickCount64;
        Thing? best = null; float bestMove = 0;
        foreach (var t in list)
        {
            if (t.Class != "ccGobjPc" && t.Class != "ccGobjSpc" || t.Kind == Kind.Enemy) continue;
            if (!Anchor.TryGetValue(t.Id, out var a) || now - a.T > 3000) { Anchor[t.Id] = (t.X, t.Y, now); Moved[t.Id] = 0; continue; }
            float d = MathF.Sqrt((t.X - a.X) * (t.X - a.X) + (t.Y - a.Y) * (t.Y - a.Y));
            Moved[t.Id] = d;
            if (d > bestMove) { bestMove = d; best = t; }
        }
        // Best: the camera looks at the player. Take the Pc or Spc nearest the camera's look-at point.
        if (CameraTarget(out float cx, out float cy))
        {
            Thing? near = null; float nd = float.MaxValue;
            foreach (var t in list)
            {
                if (t.Class != "ccGobjPc" && t.Class != "ccGobjSpc" || t.Kind == Kind.Enemy) continue;
                float d = (t.X - cx) * (t.X - cx) + (t.Y - cy) * (t.Y - cy);
                if (d < nd) { nd = d; near = t; }
            }
            // Keep the current player unless another character is clearly nearer the camera's look-at point:
            // party members walk right behind Haseo, and 0.4.1 kept switching between them.
            var cur = list.Find(t => t.Id == _playerId);
            if (cur != null)
            {
                float cd = (cur.X - cx) * (cur.X - cx) + (cur.Y - cy) * (cur.Y - cy);
                if (cd < 300f * 300f || cd < nd * 2.25f) near = cur;
            }
            if (near != null && nd < 600f * 600f) { best = near; bestMove = 1000; }
            else if (near == cur && cur != null) { best = cur; bestMove = 1000; }
        }
        if (best != null && bestMove > 30 && best.Id != _playerId) { _playerId = best.Id; Logger.Info("World", $"player is {best.Class} #{best.Id}"); }
        var p = list.Find(t => t.Id == _playerId);
        if (p == null) p = list.Find(t => t.Class == "ccGobjPc");
        if (p != null) p.Kind = Kind.Player;
        return p;
    }

    // Called every 250 ms: listener forward follows the direction the player last moved (movement is camera based).
    public static void UpdateHeading(Thing? player)
    {
        if (player == null) { _havePlayer = false; return; }
        _px = player.X; _py = player.Y; _pz = player.Z;
        var (a, b, _) = Ground(player);
        if (CameraFacing(out float ca, out float cb)) { HeadingA = ca; HeadingB = cb; _lastA = a; _lastB = b; _havePlayer = true; return; }
        if (_havePlayer)
        {
            float da = a - _lastA, db = b - _lastB, d = MathF.Sqrt(da * da + db * db);
            if (d > 0.05f) { HeadingA = da / d; HeadingB = db / d; }
        }
        _lastA = a; _lastB = b; _havePlayer = true;
    }

    private static long _lastLog;
    public static void Report(Thing? player, List<Thing> things)
    {
        long now = Environment.TickCount64;
        if (now - _lastLog < 10000) return; _lastLog = now;
        Logger.Info("World", $"{_calls} object updates, {things.Count} things near" + (player != null ? $", player at {player.X:0.00} {player.Y:0.00} {player.Z:0.00} heading {HeadingA:0.00} {HeadingB:0.00}, up axis {"xyz"[Up]}" : ", no player"));
        _calls = 0;
    }
}
