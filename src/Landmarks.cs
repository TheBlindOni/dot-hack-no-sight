// .hack//N.S.: remembered places in towns. The game only makes the townspeople and shop keepers near the
// player (the Quest Shop in Mac Anu's Central isn't there while you stand at the Chaos Gate), so every named
// shop keeper, door, warp and lift seen in an area is saved to Landmarks\<area>.txt and offered as a target
// from then on, even when it isn't loaded. A live object with the same name nearby replaces the remembered one.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static class Landmarks
{
    private sealed class Mark { public string Label = "", Class = ""; public Kind Kind; public float X, Y, Z; }
    private static readonly List<Mark> Marks = new();
    private static string _key = "";
    private static bool _dirty; private static long _savedAt;
    private static string Dir => Path.Combine(Path.GetDirectoryName(typeof(Landmarks).Assembly.Location) ?? ".", "Landmarks");

    private static long _keyAt;
    // Steam Doors open for good and Platforms are always loaded in dungeons: remembering them only kept opened
    // doors in the list (0.9.2). Towns' doors, warps and shop keepers are what this is for.
    private static bool NotKept(string c) => c is "ccGobjGimDungeonDoor" or "ccGobjGimPlatformD";
    private static bool Worth(Thing t) =>
        t.Id < 800000 && t.Address != IntPtr.Zero && t.Label.Length > 0 && t.Kind != Kind.Objective && !NotKept(t.Class) && (t.Class == "ccGobjNpc" || t.Kind is Kind.Door or Kind.Warp or Kind.Lift) && !(t.X == 0 && t.Y == 0 && t.Z == 0);

    // Adds remembered places that aren't loaded now to the list of things; learns new ones.
    public static void Update(List<Thing> things, long now)
    {
        string key; try { key = Trails.AreaKey(); } catch { return; }
        if (key.Length == 0) return;
        if (key != _key) { Save(); Load(key); _keyAt = now; }
        // Right after an area change the list can still hold the last area's objects: learn nothing for 5 s
        // (0.8.1 saved the field's Platform and Inner Door into the Lost Ground they led to).
        bool settled = now - _keyAt > 5000;
        // A town building's inside (an @HOME, a shop: k1 keys not ending _0) has no door object to leave by. Where
        // the player stands on coming in is the way out: remembered as "Exit" (only if he appears within 8 s,
        // not after a scene that moved him).
        if (key.StartsWith("k1_") && !key.EndsWith("_0") && now - _keyAt < 8000 && !Marks.Any(k => k.Label == "Exit"))
        {
            var pl = things.FirstOrDefault(t => t.Kind == Kind.Player && now - t.Seen < 500 && MathF.Abs(t.X) < 6000 && MathF.Abs(t.Y) < 6000 && !(t.X == 0 && t.Y == 0 && t.Z == 0));
            if (pl != null) { Marks.Add(new Mark { Label = "Exit", Class = "Exit", Kind = Kind.Door, X = pl.X, Y = pl.Y, Z = pl.Z }); _dirty = true; Logger.Info("Landmark", $"{key}: Exit at {pl.X:0} {pl.Y:0} {pl.Z:0}"); }
        }
        foreach (var t in things)
        {
            if (!settled || !Worth(t)) continue;
            // A remembered mark on this very spot under another name was wrong: it takes this name.
            // Not when a live object of that other name is there too (the Kiosk and Save Shop keepers were both
            // read at one spot in 0.9.9, and the mark flipped between them four times a second).
            foreach (var w in Marks.Where(k => k.Label != t.Label && k.Class == t.Class && (k.X - t.X) * (k.X - t.X) + (k.Y - t.Y) * (k.Y - t.Y) < 100f * 100f
                         && !things.Any(o => o.Label == k.Label && (o.X - k.X) * (o.X - k.X) + (o.Y - k.Y) * (o.Y - k.Y) < 300f * 300f)).ToList())
            { Marks.Remove(w); _dirty = true; Logger.Info("Landmark", $"{key}: dropped {w.Label} at {w.X:0} {w.Y:0}, that is {t.Label}"); }
            var m = Marks.FirstOrDefault(k => k.Label == t.Label && (k.X - t.X) * (k.X - t.X) + (k.Y - t.Y) * (k.Y - t.Y) < 300f * 300f);
            if (m == null) { Marks.Add(new Mark { Label = t.Label, Class = t.Class, Kind = t.Kind, X = t.X, Y = t.Y, Z = t.Z }); _dirty = true; Logger.Info("Landmark", $"{key}: {t.Label} at {t.X:0} {t.Y:0} {t.Z:0}"); }
        }
        for (int i = 0; i < Marks.Count; i++)
        {
            var m = Marks[i];
            // Hidden while a live thing of the same name is within 40 m: the game's own position is the right one
            // (0.9.3 offered a remembered "Save Shop" at the Kiosk's counter beside the real Save Shop).
            bool live = things.Any(t => t.Label == m.Label && t.Address != IntPtr.Zero && (m.X - t.X) * (m.X - t.X) + (m.Y - t.Y) * (m.Y - t.Y) < 4000f * 4000f);
            // A shop keeper is one person: while the live one is loaded anywhere, a remembered one elsewhere is a
            // stale or wrong mark (0.9.13 offered a second "Quest Shop" 58 m from the real counter).
            if (!live && m.Class == "ccGobjNpc") live = things.Any(t => t.Label == m.Label && t.Address != IntPtr.Zero && !(t.X == 0 && t.Y == 0 && t.Z == 0));
            if (!live) things.Add(new Thing { Address = IntPtr.Zero, Class = m.Class, Kind = m.Kind, X = m.X, Y = m.Y, Z = m.Z, Seen = now, Id = 800000 + i, Label = m.Label });
        }
        if (_dirty && now - _savedAt > 15000) Save();
    }

    private static void Load(string key)
    {
        _key = key; Marks.Clear(); _dirty = false;
        try
        {
            // A Lost Ground's key changes with the story (Indieglut Lugh was k5_0_0_22, then k5_0_0_23 once its
            // Platform woke up near the end of the visit): the next-door keys share their places.
            var files = new List<string> { Path.Combine(Dir, key + ".txt") };
            var parts = key.Split('_');
            if (parts.Length == 4 && parts[0] == "k5" && int.TryParse(parts[3], out int n))
                foreach (int d in new[] { -1, 1 }) files.Add(Path.Combine(Dir, $"{parts[0]}_{parts[1]}_{parts[2]}_{n + d}.txt"));
            foreach (var line in files.Where(File.Exists).SelectMany(File.ReadAllLines))
            {
                var p = line.Split('\t');
                if (p.Length < 6 || !Enum.TryParse<Kind>(p[1], out var k) || NotKept(p[0])) continue;
                // 0.9.56: 0.9.47 to 0.9.54 saved the Captain as an "Objective" at every spot the transport ship
                // carried him (18 marks); the beacon kept going to them. Such marks are dropped.
                if (k == Kind.Objective) { _dirty = true; continue; }
                float x = F(p[2]), y = F(p[3]);
                if (Marks.Any(m => m.Label == p[5] && (m.X - x) * (m.X - x) + (m.Y - y) * (m.Y - y) < 300f * 300f)) continue;
                Marks.Add(new Mark { Label = p[5], Class = p[0], Kind = k, X = x, Y = y, Z = F(p[4]) });
            }
            Logger.Info("Landmark", $"area {key}: {Marks.Count} remembered places");
        }
        catch (Exception e) { Logger.Error("Landmark", "load failed: " + e.Message); }
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    public static void Save()
    {
        _savedAt = Environment.TickCount64;
        if (!_dirty || _key.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllLines(Path.Combine(Dir, _key + ".txt"), Marks.Select(m => FormattableString.Invariant($"{m.Class}\t{m.Kind}\t{m.X:0}\t{m.Y:0}\t{m.Z:0}\t{m.Label}")));
            _dirty = false;
        }
        catch (Exception e) { Logger.Error("Landmark", "save failed: " + e.Message); }
    }
}
