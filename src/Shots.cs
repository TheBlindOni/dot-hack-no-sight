// .hack//N.S.: Avatar battle projectiles, each enemy Avatar's with its own soft sound (0.9.57, TheBlindOni: "each enemy
// epitaph has projectiles that you can slash at to break before they hit you, could we give these each a subtle
// but unique sound").
// From the decompiled vol1 code: the shots (RTTI AvatarShotBase: AvatarNormalShot, AvatarHomingShot,
// AvatarTarvosDiffShot, and Haseo's own AvatarSkeNormalShot) share their per-frame step 0x1E95B0 (vtable slot 14:
// a state at +0x9C picks the step). Their position is at +0x20 (set by slot 15, 0x1E9340), speed at +0x30.
// They aren't in the object groups World walks, so they are caught in that step.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Shots
{
    private static readonly short[] StepPattern = {
        0x48,0x89,0x5C,0x24,0x08,0x57,0x48,0x83,0xEC,0x20,0x8B,0x91,-1,0x00,0x00,0x00,0x48,0x8B,0xF9,0x85,0xD2,0x74,0x44 };
    [Function(CallingConventions.Microsoft)] public delegate long StepFn(IntPtr shot);
    private static readonly List<object> Keep = new();
    private sealed class Shot { public string Class = ""; public float X, Y, Z; public long Seen, NextPing, First; }
    private static readonly Dictionary<long, Shot> Live = new();
    private static readonly Dictionary<string, float[]> Clips = new();
    private static long _logAt;

    // 0.9.57's log: the shared step never ran in Kite's battle. Each shot class's own slot 4 (its update) is hooked
    // too: AvatarHomingShot 0x1E9980 (which keeps its position at +0x70, the last one at +0xD0),
    // AvatarTarvosDiffShot 0x22B8E0, AvatarCaptureShot 0x22C690, AvatarMachaFunnel 0x20CCD0.
    private static readonly (string Name, short[] Pat)[] Updates = {
        ("homing", new short[] { 0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x74,0x24,0x10,0x57,0x48,0x83,0xEC,0x20,0x8B,0x41,-1,0x48,0x8B }),
        ("tarvos diff", new short[] { 0x48,0x89,0x5C,0x24,0x18,0x57,0x48,0x81,0xEC,0xB0,0x00,0x00 }),
        ("capture", new short[] { 0x40,0x57,0x48,0x81,0xEC,0x70,0x04,0x00,0x00,0x48,0x8B,0x05 }),
        ("funnel", new short[] { 0x48,0x8B,0xC4,0x53,0x48,0x81,0xEC,0x80,0x00,0x00,0x00,0x80 }) };
    // The same functions where Volumes 2 to 4 were compiled differently.
    private static short[] For(string name, short[] vol1) => (Layout.Now.Volume, name) switch
    {
        (3, "tarvos diff") => new short[] { 0x48,0x89,0x5C,0x24,0x18,0x57,0x48,0x81,0xEC,0xB0,0x00,0x00,0x00,0x83,0x79,0x5C,0xFF },
        (4, "tarvos diff") => new short[] { 0x48,0x8B,0xC4,0x57,0x48,0x81,0xEC,0xB0,0x00,0x00,0x00,0x83,0x79,0x5C,0xFF,0x48,0x8B,0xF9,0x0F,0x84 },
        (2 or 3, "capture") => new short[] { 0x40,0x57,0x48,0x81,0xEC,0x30,0x01,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x84,0x24,0xA0,0x00,0x00,0x00 },
        (4, "capture") => new short[] { 0x40,0x57,0x48,0x81,0xEC,0x20,0x01,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x84,0x24,0x90,0x00,0x00,0x00 },
        (3, "funnel") => new short[] { 0x48,0x8B,0xC4,0x53,0x48,0x81,0xEC,0x90,0x00,0x00,0x00,0x80,0xB9,0x60,0x04,0x00,0x00,0x00,0x48,0x8B,0xD9 },
        (4, "funnel") => new short[] { 0x4C,0x8B,0xDC,0x57,0x48,0x81,0xEC,0xA0,0x00,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4 },
        _ => vol1
    };
    private static readonly HashSet<string> Sampled = new();

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        Hook(file, module, "shared step", StepPattern);
        foreach (var (n, pat) in Updates)
        {
            Hook(file, module, n, For(n, pat));
        }
    }

    private static void Hook(string file, IntPtr module, string name, short[] pat)
    {
        long p = GameText.FindIn(module, pat);
        Logger.Info("Shots", $"avatar shot {name} in {file}: {(p == 0 ? "not found" : $"0x{p - module.ToInt64():X}")}");
        if (p == 0) return;
        IHook<StepFn>? h = null;
        StepFn f = s =>
        {
            long r = h!.OriginalFunction(s);
            try
            {
                var L = Layout.Now;
                float* q = (float*)(s + L.HomingAt);
                if (q[0] == 0 && q[1] == 0 && q[2] == 0) q = (float*)(s + L.ShotAt);
                string cls0 = World.ClassNameOf(*(IntPtr*)s);
                lock (Sampled) if (Sampled.Add(cls0)) { float* a = (float*)(s + L.ShotAt); float* b = (float*)(s + L.HomingAt); Logger.Info("Shots", $"first {cls0} ({name}): +0x{L.ShotAt:X} {a[0]:0} {a[1]:0} {a[2]:0}, +0x{L.HomingAt:X} {b[0]:0} {b[1]:0} {b[2]:0}"); }
                if (float.IsFinite(q[0]) && float.IsFinite(q[1]) && float.IsFinite(q[2]))
                    lock (Live)
                    {
                        if (!Live.TryGetValue((long)s, out var sh)) { sh = new Shot { Class = cls0, First = Environment.TickCount64 }; Live[(long)s] = sh; }
                        sh.X = q[0]; sh.Y = q[1]; sh.Z = q[2]; sh.Seen = Environment.TickCount64;
                    }
            }
            catch { }
            return r;
        };
        h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
    }

    private static float[] Clip(string name)
    {
        if (Clips.TryGetValue(name, out var c)) return c;
        string path = Path.Combine(Path.GetDirectoryName(typeof(Shots).Assembly.Location) ?? ".", "Sounds", name + ".wav");
        c = File.Exists(path) ? SurroundHrtf.LoadWav(path) : Array.Empty<float>();
        Clips[name] = c; return c;
    }

    // Each enemy Avatar's shots have their own sound: shot-kite, shot-macha, shot-magus, shot-tarvos, shot-other.
    private static string SoundFor(string enemyClass)
    {
        foreach (var n in new[] { "Kite", "Macha", "Magus", "Tarvos" }) if (enemyClass.Contains(n)) return "shot-" + n.ToLowerInvariant();
        return "shot-other";
    }

    public static void Pump(Thing? player, List<Thing> things, long now)
    {
        List<(long Key, Shot S)> live;
        lock (Live)
        {
            foreach (var k in Live.Where(kv => now - kv.Value.Seen > 500).Select(kv => kv.Key).ToList()) Live.Remove(k);
            live = Live.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        if (!World.AvatarBattle || player == null) return;
        var foe = things.FirstOrDefault(t => t.Kind == Kind.Enemy && World.IsAvatarEnemy(t.Class));
        string snd = SoundFor(foe?.Class ?? "");
        var clip = Clip(snd);
        if (clip.Length == 0) return;
        int played = 0;
        foreach (var (key, s) in live.Where(v => now - v.S.Seen < 150 && !v.S.Class.Contains("Ske"))
                                       .OrderBy(v => (v.S.X - player.X) * (v.S.X - player.X) + (v.S.Y - player.Y) * (v.S.Y - player.Y)))
        {
            if (played >= 3) break;
            float m = MathF.Sqrt((s.X - player.X) * (s.X - player.X) + (s.Y - player.Y) * (s.Y - player.Y) + (s.Z - player.Z) * (s.Z - player.Z)) / 100f;
            if (m > 60f) continue;
            if (now < s.NextPing) { played++; continue; }
            // Subtle: quieter than the Avatar's own tracking sound, faster as it comes in.
            Navigator.PlayAtPublic(clip, s.X, s.Y, s.Z, Math.Clamp(0.45f / (1f + m / 15f), 0.08f, 0.4f));
            s.NextPing = now + (long)Math.Clamp(90 + m * 8, 90, 450);
            played++;
        }
        if (live.Count > 0 && now - _logAt > 3000)
        {
            _logAt = now;
            Logger.Info("Shots", $"{live.Count} shots ({string.Join(", ", live.GroupBy(v => v.S.Class).Select(g => $"{g.Key} x{g.Count()}"))}), sound {snd}");
        }
    }
}
