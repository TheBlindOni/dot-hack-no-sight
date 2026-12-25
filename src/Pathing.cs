// .hack//N.S.: town pathfinder built on the game's own walking network for townspeople (ccnavi.cpp).
// From the decompiled vol1 code (FUN_180279380 builds it per town, FUN_18027A7F0 walks it):
//   edge count  (int)              global 0xF800E0   e.g. 157 links for Mac Anu (town01.ccs)
//   edges       (int a, int b)[]   global 0xF80108   static table per town, a link between route points a and b
//   points      (float x,y,z,w)[]  global 0xF80140   positions of the "DMY_marker" points in the town model
// The globals are found by the bytes of FUN_18027A7F0, which reads all three.
// A route is the shortest chain of linked points from the point nearest the player to the point nearest
// the target (Dijkstra); the beacon then moves along it point by point and finally goes to the target.
using System;
using System.Collections.Generic;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static unsafe class Pathing
{
    private static readonly short[] WalkPattern = {
        0x44,0x89,0x44,0x24,0x18,0x89,0x54,0x24,0x10,0x55,0x57,0x48,0x83,0xEC,0x38,0x48,0x8B,0xF9,0x33,0xED,0x8B,0x0D,-1,-1,-1,-1,
        0x45,0x8B,0xC8,0x8B,0xC2,0x85,0xC9,0x0F,0x8E,-1,-1,-1,-1,0x48,0x89,0x5C,0x24,0x50,0x33,0xDB,0x48,0x89,0x74,0x24,0x30,
        0x48,0x8B,0x35,-1,-1,-1,-1,0x39,0x44,0xDE,0x04,0x0F,0x85 };

    private static long _countG, _edgesG, _pointsG;
    private static long _builtEdges, _builtPoints; private static int _builtCount;
    private static (float X, float Y, float Z)[] _pts = Array.Empty<(float, float, float)>();
    private static List<int>[] _adj = Array.Empty<List<int>>();

    public static void Install(string file, IntPtr module)
    {
        _countG = _edgesG = _pointsG = 0; _builtCount = 0;
        long p = GameText.FindIn(module, WalkPattern);
        if (p == 0) { Logger.Info("Path", $"town route network not found in {file}"); return; }
        byte* b = (byte*)p;
        _countG = p + 26 + *(int*)(b + 22);
        _edgesG = p + 58 + *(int*)(b + 54);   // "48 8B 35 disp32" starts at +51 (0.4.0 read +53 and crashed)
        if (b[0x95] == 0x48 && b[0x96] == 0x8B && b[0x97] == 0x05) _pointsG = p + 0x9C + *(int*)(b + 0x98);
        // All three must be inside the part's own image, or nothing is read at all.
        byte* m = (byte*)module; long lo = module.ToInt64(), hi = lo + *(int*)(m + *(int*)(m + 0x3C) + 0x50);
        if (_countG < lo || _countG >= hi || _edgesG < lo || _edgesG >= hi || _pointsG < lo || _pointsG >= hi)
        {
            Logger.Info("Path", $"town route network addresses look wrong in {file}, not used");
            _countG = _edgesG = _pointsG = 0; return;
        }
        Logger.Info("Path", $"town route network in {file}: links count 0x{_countG - module.ToInt64():X}, links 0x{_edgesG - module.ToInt64():X}, points {(_pointsG == 0 ? "not found" : $"0x{_pointsG - module.ToInt64():X}")}");
    }

    // Route points the player could not reach (stuck for 10 s): routes avoid them until the town changes.
    private static readonly HashSet<int> Blocked = new();
    public static void BlockPoint(float x, float y)
    {
        int best = -1; float bd = 50f * 50f;
        for (int i = 0; i < _pts.Length; i++) { float d = (_pts[i].X - x) * (_pts[i].X - x) + (_pts[i].Y - y) * (_pts[i].Y - y); if (d < bd) { bd = d; best = i; } }
        if (best >= 0 && Blocked.Add(best)) Logger.Info("Path", $"route point {best} at {_pts[best].X:0} {_pts[best].Y:0} could not be reached, routes now avoid it");
    }

    public static void Dump(string dir)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < _pts.Length; i++) sb.AppendLine($"p {i} {_pts[i].X} {_pts[i].Y} {_pts[i].Z}");
        for (int i = 0; i < _adj.Length; i++) foreach (int j in _adj[i]) if (j > i) sb.AppendLine($"l {i} {j}");
        System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "network.txt"), sb.ToString());
    }

    public static void Unloaded() { Blocked.Clear(); _countG = _edgesG = _pointsG = 0; _builtCount = 0; _pts = Array.Empty<(float, float, float)>(); }

    // Rebuilds the graph when the town's network changes (new town, or none in fields and dungeons).
    public static bool Ready()
    {
        if (_countG == 0 || _pointsG == 0) return false;
        int count = *(int*)_countG;
        long edges = *(long*)_edgesG, points = *(long*)_pointsG;
        if (count <= 0 || count > 5000 || edges < 0x10000 || points < 0x10000) { if (_builtCount != 0) { _builtCount = 0; _pts = Array.Empty<(float, float, float)>(); } return false; }
        if (count == _builtCount && edges == _builtEdges && points == _builtPoints) return _pts.Length > 0;
        int* e = (int*)edges;
        int max = 0;
        for (int i = 0; i < count * 2; i++) if (e[i] > max) max = e[i];
        if (max <= 0 || max > 4000) return false;
        var pts = new (float, float, float)[max + 1];
        float* f = (float*)points;
        for (int i = 0; i <= max; i++) pts[i] = (f[i * 4], f[i * 4 + 1], f[i * 4 + 2]);
        var adj = new List<int>[max + 1];
        for (int i = 0; i <= max; i++) adj[i] = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int a = e[i * 2], c = e[i * 2 + 1];
            if (a < 0 || c < 0 || a > max || c > max || a == c) continue;
            adj[a].Add(c); adj[c].Add(a);
        }
        _pts = pts; _adj = adj; _builtCount = count; _builtEdges = edges; _builtPoints = points; Blocked.Clear();
        Logger.Info("Path", $"route network: {max + 1} points, {count} links");
        return true;
    }

    private static int Nearest(float x, float y, out float dist)
    {
        int best = -1; dist = float.MaxValue;
        for (int i = 0; i < _pts.Length; i++)
        {
            if (_adj[i].Count == 0) continue;
            float d = (_pts[i].X - x) * (_pts[i].X - x) + (_pts[i].Y - y) * (_pts[i].Y - y);
            if (d < dist) { dist = d; best = i; }
        }
        dist = MathF.Sqrt(dist);
        return best;
    }

    // Route points from near (px,py) to near (tx,ty), or null when there is no network or the ends are far from it.
    // Distances are worked out from the target's end, and the player starts at the route point that makes the
    // whole trip shortest (walk to it plus the route from it), not simply the nearest one. In 0.6.x the nearest
    // point was often behind the player, so each 3-second replan turned him back (Mac Anu, (-225, -4135) to the
    // harbour, 23:17). TheBlindOni's walk showed the network itself is walkable to the Harbor District.
    public static List<(float X, float Y, float Z)>? Route(float px, float py, float tx, float ty, float maxGap, out float ds, out float dg)
    {
        ds = dg = -1;
        if (!Ready()) return null;
        int g = Nearest(tx, ty, out dg);
        Nearest(px, py, out ds);
        if (g < 0 || ds > maxGap || dg > maxGap) return null;
        var dist = new float[_pts.Length]; var next = new int[_pts.Length];
        for (int i = 0; i < dist.Length; i++) { dist[i] = float.MaxValue; next[i] = -1; }
        var open = new PriorityQueue<int, float>();
        dist[g] = 0; open.Enqueue(g, 0);
        while (open.TryDequeue(out int u, out float du))
        {
            if (du > dist[u]) continue;
            foreach (int v in _adj[u])
            {
                if (Blocked.Contains(v)) continue;
                float w = MathF.Sqrt((_pts[u].X - _pts[v].X) * (_pts[u].X - _pts[v].X) + (_pts[u].Y - _pts[v].Y) * (_pts[u].Y - _pts[v].Y));
                if (du + w < dist[v]) { dist[v] = du + w; next[v] = u; open.Enqueue(v, dist[v]); }
            }
        }
        // The start is one of the route points nearest the player (within 4 m of the nearest): the walk to the
        // start is off the network, and a farther point that only looks shorter can be behind a wall
        // (in the Harbor District the old rule aimed straight at -4400 -17500 through the west wall).
        float near = float.MaxValue;
        for (int i = 0; i < _pts.Length; i++)
            if (dist[i] != float.MaxValue && _adj[i].Count > 0) near = MathF.Min(near, D(px, py, _pts[i]));
        // The points marked as unreachable cut off every way from here: some of them were only waiting behind a message or a person.
        // Without this the route was a straight line through the walls until the player left the town (0.9.77, Mac Anu, the Chaos Gate).
        if (Blocked.Count > 0 && near > ds + 1000f)
        {
            Logger.Info("Path", $"{Blocked.Count} points marked unreachable leave no way from here: all tried again");
            Blocked.Clear();
            return Route(px, py, tx, ty, maxGap, out ds, out dg);
        }
        int s = -1; float best = float.MaxValue;
        for (int i = 0; i < _pts.Length; i++)
        {
            if (dist[i] == float.MaxValue || _adj[i].Count == 0) continue;
            float d = D(px, py, _pts[i]);
            if (d > maxGap || d > near + 400f) continue;
            if (d + dist[i] < best) { best = d + dist[i]; s = i; }
        }
        if (s < 0) return null;
        var path = new List<(float, float, float)>();
        for (int v = s; v != -1; v = next[v]) path.Add(_pts[v]);
        while (path.Count >= 2 && SegD(px, py, path[0], path[1]) < 300f) path.RemoveAt(0);
        while (path.Count >= 2 && D(tx, ty, path[^2]) < D(path[^1].Item1, path[^1].Item2, path[^2])) path.RemoveAt(path.Count - 1);
        return path;
    }

    private static float SegD(float x, float y, (float X, float Y, float Z) a, (float X, float Y, float Z) b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        float t = l2 < 1 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / l2, 0, 1);
        float qx = a.X + t * dx - x, qy = a.Y + t * dy - y;
        return MathF.Sqrt(qx * qx + qy * qy);
    }

    private static float D(float x, float y, (float X, float Y, float Z) p) => MathF.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
}
