// .hack//N.S.: walked trails. Towns have no usable walking map outside Mac Anu's centre, so the mod learns
// one: wherever the player walks, it lays a trail of points (one every 1.5 m) and joins each to the one before.
// A jump of more than 8 m in one step (warp, area change, scene) is not joined. Trails are saved per area in
// the mod's Trails folder, so every walk (TheBlindOni's own, or a test walk) makes routes better.
// Routes go over walked trails first; where they don't reach, the other route finders take over.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static unsafe class Trails
{
    private const float Step = 150f, Join = 120f, Jump = 800f, Climb = 120f;
    private static long _stateG;
    private static string _key = "";
    private static readonly List<(float X, float Y, float Z)> Pts = new();
    private static readonly List<HashSet<int>> Adj = new();
    private static int _last = -1; private static float _lx, _ly, _lz; private static bool _have;
    private static long _savedAt; private static bool _dirty;

    public static void SetState(long g) => _stateG = g;

    private static string Dir => Path.Combine(Path.GetDirectoryName(typeof(Trails).Assembly.Location) ?? ".", "Trails");

    // The area the player is in: kind and area numbers of the game state object.
    internal static string BaseKey()
    {
        if (_stateG == 0) return "";
        long s = *(long*)_stateG;
        if (s < 0x10000) return "";
        return $"k{*(int*)(s + 0xC)}_{*(short*)(s + 0x10)}_{*(short*)(s + 0x12)}_{*(short*)(s + 0x14)}";
    }
    // Every field is k3_0_0_0 and every dungeon k4_0_0_0, whatever its Area Words: 0.9.11 laid the night field's
    // walked trails over Great Cursed In-Laws and walked TheBlindOni into the water for 20 minutes. A field's or
    // dungeon's key carries a tag made from its map.
    internal static string AreaKey()
    {
        string k = BaseKey();
        if (k.StartsWith("k3_") || k.StartsWith("k4_")) { string t = TileNav.MapTag(k); if (t.Length > 0) k += "_" + t; }
        return k;
    }

    public static void Pump(Thing player, long now)
    {
        string key;
        try { key = AreaKey(); } catch { return; }
        if (key.Length == 0) return;
        if (key != _key) { Save(); Load(key); _have = false; _last = -1; }
        float x = player.X, y = player.Y, z = player.Z;
        if (_have)
        {
            float jump = MathF.Sqrt((x - _lx) * (x - _lx) + (y - _ly) * (y - _ly));
            if (jump > Jump) _last = -1;            // warped or moved by a scene: don't join
        }
        _lx = x; _ly = y; _lz = z; _have = true;
        int near = Nearest(x, y, z, Join);
        if (near < 0)
        {
            if (_last >= 0 && Dist2(Pts[_last], x, y) < Step * Step) return; // not far enough for a new point
            Pts.Add((x, y, z)); Adj.Add(new HashSet<int>()); near = Pts.Count - 1; _dirty = true;
        }
        if (_last >= 0 && _last != near && !Adj[_last].Contains(near))
        {
            Adj[_last].Add(near); Adj[near].Add(_last); _dirty = true;
        }
        _last = near;
        if (_dirty && now - _savedAt > 20000) Save();
    }

    private static float Dist2((float X, float Y, float Z) p, float x, float y) => (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);

    private static int Nearest(float x, float y, float z, float within)
    {
        int best = -1; float bd = within * within;
        for (int i = 0; i < Pts.Count; i++)
        {
            if (MathF.Abs(Pts[i].Z - z) > Climb) continue;
            float d = Dist2(Pts[i], x, y);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    private static void Load(string key)
    {
        _key = key; Pts.Clear(); Adj.Clear();
        try
        {
            string f = Path.Combine(Dir, key + ".txt");
            if (!File.Exists(f)) { Logger.Info("Trail", $"no trail yet for area {key}"); return; }
            foreach (var line in File.ReadAllLines(f))
            {
                var p = line.Split(' ');
                if (p[0] == "p") { Pts.Add((F(p[1]), F(p[2]), F(p[3]))); Adj.Add(new HashSet<int>()); }
                else if (p[0] == "l") { int a = int.Parse(p[1]), b = int.Parse(p[2]); if (a < Pts.Count && b < Pts.Count) { Adj[a].Add(b); Adj[b].Add(a); } }
            }
            Logger.Info("Trail", $"area {key}: {Pts.Count} trail points loaded");
        }
        catch (Exception e) { Logger.Error("Trail", "load failed: " + e.Message); }
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    public static void Save()
    {
        if (!_dirty || _key.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Dir);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < Pts.Count; i++) sb.Append(FormattableString.Invariant($"p {Pts[i].X:0} {Pts[i].Y:0} {Pts[i].Z:0}\n"));
            for (int i = 0; i < Adj.Count; i++) foreach (int j in Adj[i]) if (j > i) sb.Append($"l {i} {j}\n");
            File.WriteAllText(Path.Combine(Dir, _key + ".txt"), sb.ToString());
            _dirty = false; _savedAt = Environment.TickCount64;
        }
        catch (Exception e) { Logger.Error("Trail", "save failed: " + e.Message); }
    }

    // Cells (x * 40 + y, 16 m each) joined by a walked step: a pair of next-door cells the player has really
    // crossed between, and every cell a trail goes through. Field routes trust these over the minimap.
    internal static (HashSet<long> Links, HashSet<int> Cells) CellLinks(float size, int n)
    {
        var links = new HashSet<long>(); var cells = new HashSet<int>();
        int C((float X, float Y, float Z) p) { int x = (int)MathF.Floor(p.X / size), y = (int)MathF.Floor(p.Y / size); return x < 0 || y < 0 || x >= n || y >= n ? -1 : x * n + y; }
        for (int i = 0; i < Pts.Count; i++)
        {
            int a = C(Pts[i]); if (a < 0) continue; cells.Add(a);
            foreach (int j in Adj[i])
            {
                int b = C(Pts[j]); if (b < 0 || b == a) continue;
                if (Math.Abs(a / n - b / n) + Math.Abs(a % n - b % n) != 1) continue;
                links.Add(((long)Math.Min(a, b) << 20) | (long)Math.Max(a, b));
            }
        }
        return (links, cells);
    }

    // The highest a walked step between two next-door cells was taken at, per cell pair.
    internal static Dictionary<long, float> CellLinkZ(float size, int n)
    {
        var z = new Dictionary<long, float>();
        int C((float X, float Y, float Z) p) { int x = (int)MathF.Floor(p.X / size), y = (int)MathF.Floor(p.Y / size); return x < 0 || y < 0 || x >= n || y >= n ? -1 : x * n + y; }
        for (int i = 0; i < Pts.Count; i++)
        {
            int a = C(Pts[i]); if (a < 0) continue;
            foreach (int j in Adj[i])
            {
                int b = C(Pts[j]); if (b < 0 || b == a) continue;
                if (Math.Abs(a / n - b / n) + Math.Abs(a % n - b % n) != 1) continue;
                long k = ((long)Math.Min(a, b) << 20) | (long)Math.Max(a, b);
                float h = MathF.Max(Pts[i].Z, Pts[j].Z);
                if (!z.TryGetValue(k, out float o) || h > o) z[k] = h;
            }
        }
        return z;
    }

    // A route over walked trails from near the player to near the target, or null.
    public static List<(float X, float Y, float Z)>? Route(float px, float py, float pz, float tx, float ty, float tz, out string info, bool dense = false)
    {
        info = "";
        if (Pts.Count < 2) { info = "no trail here yet"; return null; }
        int g = Nearest(tx, ty, tz, 1500f);
        if (g < 0) { info = "nobody has walked near the target yet"; return null; }
        // Distances from the target's end; the start is the trail point that makes the whole trip shortest,
        // so a replan never sends the player back to a point behind him.
        var dist = new float[Pts.Count]; var prev = new int[Pts.Count];
        Array.Fill(dist, float.MaxValue); Array.Fill(prev, -1);
        var open = new PriorityQueue<int, float>();
        dist[g] = 0; open.Enqueue(g, 0);
        while (open.TryDequeue(out int u, out float du))
        {
            if (du > dist[u]) continue;
            foreach (int v in Adj[u])
            {
                float w = MathF.Sqrt(Dist2(Pts[u], Pts[v].X, Pts[v].Y));
                if (du + w < dist[v]) { dist[v] = du + w; prev[v] = u; open.Enqueue(v, dist[v]); }
            }
        }
        float near = float.MaxValue;
        for (int i = 0; i < Pts.Count; i++)
            if (dist[i] != float.MaxValue && MathF.Abs(Pts[i].Z - pz) <= Climb) near = MathF.Min(near, MathF.Sqrt(Dist2(Pts[i], px, py)));
        int s = -1; float best = float.MaxValue;
        for (int i = 0; i < Pts.Count; i++)
        {
            if (dist[i] == float.MaxValue || MathF.Abs(Pts[i].Z - pz) > Climb) continue;
            float d = MathF.Sqrt(Dist2(Pts[i], px, py));
            if (d > 600f || d > near + 300f) continue;   // only trail points near the nearest one
            // The hop to the start is off the trail and may cross a rail, so it costs three times as much.
            if (3f * d + dist[i] < best) { best = 3f * d + dist[i]; s = i; }
        }
        if (s < 0) { info = "player is off the walked trails, or they don't join the target"; return null; }
        var path = new List<(float X, float Y, float Z)>();
        for (int v = s; v != -1; v = prev[v]) path.Add(Pts[v]);
        // Legs: a straight leg runs on while every trail point it skips stays within 60 units of it and it is
        // under 900 units long, so a leg never cuts a corner round a wall. Dense: every point is a leg.
        var keep = new List<(float X, float Y, float Z)> { path[0] };
        int from = 0;
        for (int i = 1; i < path.Count; i++)
        {
            if (dense || i == path.Count - 1) { keep.Add(path[i]); from = i; continue; }
            int j = i + 1;
            float lx = path[j].X - path[from].X, ly = path[j].Y - path[from].Y, ll = MathF.Sqrt(lx * lx + ly * ly);
            bool ok = ll < 900f;
            for (int k = from + 1; ok && k < j; k++)
            {
                float dev = ll < 1 ? 0 : MathF.Abs((path[k].X - path[from].X) * ly - (path[k].Y - path[from].Y) * lx) / ll;
                if (dev > 60f) ok = false;
            }
            if (!ok) { keep.Add(path[i]); from = i; }
        }
        if (keep.Count > 1) keep.RemoveAt(0);
        keep.Add((tx, ty, tz));
        info = $"{path.Count} trail points, {keep.Count} legs";
        return keep;
    }
}
