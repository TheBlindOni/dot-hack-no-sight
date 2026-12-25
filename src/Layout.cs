// Where each volume keeps things.
//
// Volumes 1 to 4 are built from the same source, so the same functions and classes are in all four. What changes
// is the address of each global, and the place of some fields: game objects are 0x40 bytes shorter in Volume 2
// and 0x40 longer in Volumes 3 and 4 than in Volume 1. This is the one place where those numbers live. Every
// number was read in that volume's own code (2026-12-25), by finding the function that uses it in Volume 1 and
// reading the same line in the same function of the other volume.
//
// The numbers only hold for one exact build, so the file's build stamp is checked first. In any other build of
// Volumes 2 to 4 these readers stay off: no speech is better than speech made from the wrong memory.
using System;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal sealed unsafe class Layout
{
    public int Volume; public uint Stamp;

    // Globals, from the start of the file in memory.
    public int State, Holder, Hud, Dungeon, HitHead, HitTail, Groups, Spawns, MailTable, Places, CursorClass, PointPosition;
    public int PlaceCount;   // records in the story places table (the game's own limit)

    // Game objects (ccGobj).
    public int Placed, Model, Live, Block, WarpFrom, WarpTo, WarpFlags, Hp;
    public int AvatarStats;  // 0: not known in this volume, Avatar health stays silent
    // Camera, battle HUD, target cursor, Rengeki marker.
    public int Eye, LookAt, HudCursor, CursorAt, Marker;
    // Map holder, dungeon map, field.
    public int Map, Field, Words, Types, Turns, Rooms, Ground, Bridges, Zone, Collision;
    // Placement records: area, its parts and floor, position.
    public int RecArea, RecPart, RecAt;
    public int MailRecord, ShotAt, HomingAt;
    // The party. Volume 1 keeps pointers to its members (found by pattern). Volumes 2 to 4 keep a group number and
    // member numbers, and find each member in the object groups. ItemTarget: who the member's item is aimed at.
    public int Party, ItemTarget;
    // The text for a message number, and the numbers the save list uses: empty file, first chapter, finished game (two parts).
    public int GetMessage, NoData, Chapter, Finished;

    private static readonly Layout Vol1 = new()
    {
        Volume = 1, Stamp = 0x61E4FCA2,
        State = 0xF82CA0, Holder = 0xF84C10, Hud = 0xF82E40, Dungeon = 0xF84418, HitHead = 0xF7DE98, HitTail = 0xF7DE90,
        Groups = 0xF838B0, Spawns = 0xF82900, MailTable = 0xB04D40, Places = 0xAF13B0, PlaceCount = 182, CursorClass = 0x8A4478, PointPosition = 0x6731C0,
        Placed = 0x120, Model = 0x90, Live = 0xE0, Block = 0x98, WarpFrom = 0x1D0, WarpTo = 0x1E0, WarpFlags = 0x1E2, Hp = 0x1E4, AvatarStats = 0x2A0,
        Eye = 0x60, LookAt = 0x70, HudCursor = 0x2B18, CursorAt = 0x90, Marker = 0x7C,
        Map = 0xC48, Field = 0xC30, Words = 0x2EC, Types = 0x2B0, Turns = 0x4130, Rooms = 0x4A630, Ground = 0xD50, Bridges = 0xD58, Zone = 0x298E8, Collision = 0xD88,
        RecArea = 0x34, RecPart = 0x38, RecAt = 0x40, MailRecord = 0x4A70, ShotAt = 0x20, HomingAt = 0x70,
        ItemTarget = 0x198, GetMessage = 0x101DD0, NoData = 0x5EC, Chapter = 0x5A6, Finished = 0x5C9,
    };
    private static readonly Layout Vol2 = new()
    {
        Volume = 2, Stamp = 0x61E4FCDF,
        State = 0x10CDD50, Holder = 0x10CFD98, Hud = 0x10CDEF0, Dungeon = 0x10CF4D8, HitHead = 0x10C5878, HitTail = 0x10C64F0,
        Groups = 0x10CE950, Spawns = 0x10C91D8, MailTable = 0xC496C0, Places = 0xC35890, PlaceCount = 0x10B, CursorClass = 0x9BF898, PointPosition = 0x77F740,
        Placed = 0xE0, Model = 0x58, Live = 0xA0, Block = 0x60, WarpFrom = 0x190, WarpTo = 0x1A0, WarpFlags = 0x1A2, Hp = 0x1A4,
        Eye = 0x70, LookAt = 0x80, HudCursor = 0x2AB8, CursorAt = 0xA0, Marker = 0x7C,
        Map = 0xCB8, Field = 0xCA0, Words = 0x30C, Types = 0x2B0, Turns = 0x4130, Rooms = 0x4A630, Ground = 0xDA0, Bridges = 0xDA8, Zone = 0x29938, Collision = 0xDD8,
        RecArea = 0x38, RecPart = 0x3C, RecAt = 0x50, MailRecord = 0x4228, ShotAt = 0x20, HomingAt = 0x10,
        Party = 0x10CF470, ItemTarget = 0x158, GetMessage = 0x11F490, NoData = 0x73E, Chapter = 0x6D1, Finished = 0x73C,
    };
    private static readonly Layout Vol3 = new()
    {
        Volume = 3, Stamp = 0x61E4FD60,
        State = 0x123A7E8, Holder = 0x123CDE0, Hud = 0x123A810, Dungeon = 0x123B440, HitHead = 0x123E3D0, HitTail = 0x123E3C0,
        Groups = 0x123A820, Spawns = 0x1239D80, MailTable = 0xCC7210, Places = 0x9DFC50, PlaceCount = 0x15D, CursorClass = 0xAE8298, PointPosition = 0x7EB610,
        Placed = 0x160, Model = 0xD8, Live = 0x120, Block = 0xE0, WarpFrom = 0x210, WarpTo = 0x220, WarpFlags = 0x232, Hp = 0x224,
        Eye = 0x70, LookAt = 0x80, HudCursor = 0x2AC8, CursorAt = 0xA0, Marker = 0x84,
        Map = 0x970, Field = 0x958, Words = 0x30C, Types = 0x2D8, Turns = 0x4158, Rooms = 0xBE8A, Ground = 0xDC0, Bridges = 0xDC8, Zone = 0x29958, Collision = 0xDF8,
        RecArea = 0x38, RecPart = 0x3C, RecAt = 0x50, MailRecord = 0x4A70, ShotAt = 0x20, HomingAt = 0x10,
        Party = 0x123B318, ItemTarget = 0x1D8, GetMessage = 0x37FB50, NoData = 0x7AE, Chapter = 0x717, Finished = 0x7AC,
    };
    private static readonly Layout Vol4 = new()
    {
        Volume = 4, Stamp = 0x61E4FD85,
        State = 0x1256470, Holder = 0x12592B8, Hud = 0x1256618, Dungeon = 0x12572A0, HitHead = 0x125A490, HitTail = 0x125A480,
        Groups = 0x1256630, Spawns = 0x1255B50, MailTable = 0xCD3930, Places = 0x9BDE60, PlaceCount = 0x162, CursorClass = 0xAC4738, PointPosition = 0x7D86D0,
        Placed = 0x160, Model = 0xD8, Live = 0x120, Block = 0xE0, WarpFrom = 0x210, WarpTo = 0x220, WarpFlags = 0x232, Hp = 0x224,
        Eye = 0x70, LookAt = 0x80, HudCursor = 0x2AC8, CursorAt = 0xA0, Marker = 0x84,
        Map = 0x980, Field = 0x968, Words = 0x30C, Types = 0x2D8, Turns = 0x4158, Rooms = 0xBE8A, Ground = 0xDC0, Bridges = 0xDC8, Zone = 0x29958, Collision = 0xDF8,
        RecArea = 0x34, RecPart = 0x38, RecAt = 0x40, MailRecord = 0x4A70, ShotAt = 0x20, HomingAt = 0x10,
        Party = 0x1257138, ItemTarget = 0x1D8, GetMessage = 0x3B5D20, NoData = 0x7B0, Finished = 0x7AE,   // chapters are named by key here
    };

    // The volume being played. Never null, and kept when a volume is unloaded: the readers' own globals say
    // whether anything is loaded.
    public static volatile Layout Now = Vol1;

    // False while the part last loaded is a volume of an unknown build.
    public static volatile bool Known = true;

    // Called first for every part. False: a volume whose build is not known, so nothing below may read its memory.
    public static bool Choose(string file, IntPtr module)
    {
        Layout? l = Of(file);
        Known = true;
        if (l == null) return false;   // the title and the Terminal Disc have no volume code
        byte* b = (byte*)module; uint stamp = *(uint*)(b + *(int*)(b + 0x3C) + 8);
        bool same = stamp == l.Stamp;
        // Volume 1's readers find their code by patterns that hold its field offsets, so they check themselves.
        if (l.Volume == 1) { Now = l; Logger.Info("Layout", $"{file}: Volume 1, build stamp 0x{stamp:X8}{(same ? "" : ", another build")}"); return true; }
        Logger.Info("Layout", $"{file}: Volume {l.Volume}, build stamp 0x{stamp:X8}{(same ? "" : $", expected 0x{l.Stamp:X8}: game objects, maps and battles are not read")}");
        if (same) Now = l;
        return Known = same;
    }
    public static Layout? Of(string file)
    {
        foreach (var l in new[] { Vol1, Vol2, Vol3, Vol4 }) if (file.Contains("vol" + l.Volume, StringComparison.OrdinalIgnoreCase)) return l;
        return null;
    }

    // Placement gadget numbers (record +0x24), read from the switch that makes each gadget in each volume.
    // The numbers moved between volumes: 0x24 is a Steam Door in Volume 1 and a town door in Volume 2.
    public string? Gadget(int type)
    {
        const string Chest = "ccGobjGimItemBox", Jar = "ccGobjGimBreakObjD01", Barrel = "ccGobjGimTimBarrel", TimBox = "ccGobjGimTimBox",
            Statue = "ccGobjGimItemStatue", Platform = "ccGobjGimPlatformD", Door = "ccGobjGimDungeonDoor", Trap = "ccGobjGimTrapBox";
        switch (type) { case 0x0B: return Chest; case 0x0D: return Jar; case 4: return Barrel; case 9: return Statue; case 0x0C: return Door; }
        return Volume switch
        {
            1 => type switch { 0x60 => Jar, 0x6B => TimBox, 0x0E => Platform, 0x24 or 0x25 or 0x26 => Door, 0x36 or 0x37 or 0x38 => Trap, _ => null },
            2 => type switch { 0x69 or 0x83 => Jar, 0x7F => Barrel, 0x76 => TimBox, 0x87 or 0x88 => Statue, 0x0E => Platform, 0x25 or 0x26 or 0x27 or 0x9F or 0xA0 => Door, 0x37 or 0x38 or 0x39 => Trap, _ => null },
            _ => type switch
            {
                0x6F or 0x89 or 0xC8 => Jar, 0x85 => Barrel, 0x7C => TimBox, 0xC1 or 0xC7 => Chest, 0x8D or 0x8E or 0xC3 or 0xC4 or 0xC5 => Statue,
                0x25 or 0x26 or 0x27 or 0xA5 or 0xA6 => Door, 0x37 or 0x38 or 0x39 => Trap, _ => null
            }
        };
    }
}
