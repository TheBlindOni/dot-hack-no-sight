// .hack//N.S.: combat sound cues.
// From the decompiled vol1 code:
//   Rengeki chance: the "Skill Trigger OK" marker (RTTI ccSkillTriggerOk) is switched by
//     0x23DFC0 SetState(marker, state), state kept at marker+0x7C. State 1 starts the ccComboFinish effect,
//     the rings around the enemy that mean a skill now makes a Rengeki. The mod plays a chime when it does.
//   Morale (the party's tension gauge, RTTI ccTensionGauge): the gauge draw (0x23C5C0) sets itself to
//     (100, short +0x3C of the object in global 0xF82CA0). When it reaches 100, Awakening can be used;
//     the mod plays a rising chord once each time it fills.
//   Target cursor (RTTI ccTargetCursor, vtable 0x8A4478): the battle HUD keeps it at *(global 0xF82E40) + 0x2B18.
//     +0x08 its state (3 = hidden), +0x40 where it is drawn (world position, eased each frame toward +0x90,
//     the current target). While it shows, a battle is on: like FF7 Remake's tracking sound, Amethyst's
//     tracking.wav plays from the current target, faster and louder the nearer it is, and the walking-time
//     enemy cues and the beacon wait until the battle is over.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class Combat
{
    private static readonly short[] SetStatePattern = {
        0x40,0x57,0x41,0x56,0x48,0x83,0xEC,0x48,0x44,0x8B,0x41,0x7C,0x44,0x8B,0xF2,0x48,0x8B,0xF9,0x44,0x3B,0xC2,0x0F,0x84 };
    // The same function in Volume 2, and in Volumes 3 and 4: the compiler ordered its start differently.
    private static readonly short[] SetStatePattern2 = { 0x40,0x57,0x41,0x56,0x48,0x83,0xEC,0x48,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x44,0x24,0x30 };
    private static readonly short[] SetStatePattern34 = { 0x40,0x56,0x41,0x56,0x48,0x83,0xEC,0x48,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x44,0x24,0x30 };
    [Function(CallingConventions.Microsoft)] public delegate void SetStateFn(IntPtr marker, int state);
    private static readonly List<object> Keep = new();
    private static int _rengekiPending, _stateLogs;
    private static float[] _rengeki = Array.Empty<float>(), _morale = Array.Empty<float>();
    private static long _stateG;
    private static int _lastMorale = -1, _loggedMorale = -1;

    public static void Install(string file, IntPtr module)
    {
        if (Program.Hooks == null) return;
        long p = GameText.FindIn(module, Layout.Now.Volume switch { 1 => SetStatePattern, 2 => SetStatePattern2, _ => SetStatePattern34 });
        Logger.Info("Combat", $"Rengeki marker in {file}: {(p == 0 ? "not found" : $"0x{p - module.ToInt64():X}")}");
        if (p != 0)
        {
            IHook<SetStateFn>? h = null;
            SetStateFn f = (m, s) =>
            {
                int was = -1;
                try { was = *(int*)(m + Layout.Now.Marker); } catch { }
                h!.OriginalFunction(m, s);
                if (s == 1 && was != 1) Interlocked.Exchange(ref _rengekiPending, 1);
                if (s != was && _stateLogs++ < 60) Logger.Info("Combat", $"Rengeki marker state {was} to {s}");
            };
            h = Program.Hooks.CreateHook(f, p).Activate(); Keep.Add(f); Keep.Add(h);
        }
    }

    public static void SetState(long stateGlobal)
    {
        _stateG = stateGlobal;
        _module = stateGlobal == 0 ? 0 : stateGlobal - Layout.Now.State;
        InBattle = false;
    }

    private static long _module, _nextTrack, _lastSeen, _logAt;
    private static float[] _track = Array.Empty<float>();
    public static bool InBattle { get; private set; }
    public static long BattleEndedAt;
    public static (float X, float Y, float Z) Target { get; private set; }

    // Reads the target cursor; true while it shows over something.
    private static bool ReadCursor(out float x, out float y, out float z, out int st)
    {
        x = y = z = 0; st = -1;
        if (_module == 0) return false;
        long hud = 0, cur = 0, vt = 0;
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(_module + Layout.Now.Hud), &hud, (IntPtr)8, out _) || hud < 0x10000) return false;
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(hud + Layout.Now.HudCursor), &cur, (IntPtr)8, out _) || cur < 0x10000) return false;
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)cur, &vt, (IntPtr)8, out _) || vt != _module + Layout.Now.CursorClass) return false;
        int state = 0; float* p = stackalloc float[3];
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(cur + 8), &state, (IntPtr)4, out _)) return false;
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(cur + Layout.Now.CursorAt), p, (IntPtr)12, out _)) return false; // the target itself, not the eased drawing position
        st = state; x = p[0]; y = p[1]; z = p[2];
        if (state == 3 || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || (x == 0 && y == 0 && z == 0)) return false;
        return true;
    }

    // Called by the Navigator each pump with the player and the things around.
    private static long _playerAddr;
    public static void Track(Thing player, List<Thing> things, long now)
    {
        _playerAddr = (long)player.Address;
        try { HealthPoll(player, now); } catch { }
        if (_track.Length == 0)
        {
            string dir = Path.Combine(Path.GetDirectoryName(typeof(Combat).Assembly.Location) ?? ".", "Sounds");
            _track = SurroundHrtf.LoadWav(Path.Combine(dir, "tracking.wav"));
        }
        bool shown = ReadCursor(out float x, out float y, out float z, out int st);
        // Avatar battle: one enemy avatar flying round Skeith in 3D. The tracking sound plays from it (height too).
        if (World.AvatarBattle)
        {
            var av = things.Where(t => t.Kind == Kind.Enemy && World.IsAvatarEnemy(t.Class)).OrderBy(t => (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)).FirstOrDefault();
            if (av != null) { shown = true; x = av.X; y = av.Y; z = av.Z; st = 99; }
        }
        // A shown cursor counts only with an enemy near it (not a cursor left over a person or a chest).
        if (shown) shown = things.Any(t => t.Kind == Kind.Enemy && !(t.X == 0 && t.Y == 0 && t.Z == 0) &&
                                          (t.X - x) * (t.X - x) + (t.Y - y) * (t.Y - y) < 1500f * 1500f);
        if (shown) { _lastSeen = now; Target = (x, y, z); }
        // The cursor hides for seconds at a time in a fight (between targets, in the Skill Trigger, while enemies
        // regroup), so a battle lasts while the cursor was seen in the last 20 s and an enemy is still within
        // 25 m, or 4 s after the cursor last showed.
        bool enemyNear = things.Any(t => t.Kind == Kind.Enemy && !(t.X == 0 && t.Y == 0 && t.Z == 0) &&
                                         (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y) < 2500f * 2500f);
        bool battle = shown || (InBattle && (now - _lastSeen < 4000 || (now - _lastSeen < 20000 && enemyNear)));
        if (battle != InBattle)
        {
            InBattle = battle;
            Logger.Info("Combat", battle ? $"battle: target cursor at {x:0} {y:0} {z:0} (state {st})" : "battle over (target cursor hidden)");
            if (!battle) BattleEndedAt = now;
        }
        if (!InBattle) return;
        if (!shown)
        {
            // The cursor hides for a moment when the target changes or dies: play from the nearest enemy meanwhile.
            var e = things.Where(t => t.Kind == Kind.Enemy && !(t.X == 0 && t.Y == 0 && t.Z == 0)).OrderBy(t => (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)).FirstOrDefault();
            if (e == null) return;
            x = e.X; y = e.Y; z = e.Z;
        }
        // The sound sits on the nearest enemy (TheBlindOni, Arena: "I seem to hit everything else except what the sound
        // is on"): Haseo's attacks land on whoever is closest, not on the lock-on cursor. Avatar battles keep the avatar.
        if (!World.AvatarBattle)
        {
            var near1 = things.Where(t => t.Kind == Kind.Enemy && !t.Placed && !(t.X == 0 && t.Y == 0 && t.Z == 0))
                .OrderBy(t => (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)).FirstOrDefault();
            if (near1 != null && (near1.X - player.X) * (near1.X - player.X) + (near1.Y - player.Y) * (near1.Y - player.Y) < 3000f * 3000f) { x = near1.X; y = near1.Y; z = near1.Z; }
        }
        if (now - _logAt > 3000) { _logAt = now; Logger.Info("Combat", $"{(World.AvatarBattle ? "avatar " : "")}target at {x:0} {y:0} {z:0}, player {player.X:0} {player.Y:0} {player.Z:0}"); }
        if (now < _nextTrack) return;
        float m = MathF.Sqrt((x - player.X) * (x - player.X) + (y - player.Y) * (y - player.Y) + (z - player.Z) * (z - player.Z)) / 100f;
        float near = World.AvatarBattle ? 12f : 2.5f;   // avatar battles are fought much further apart
        Navigator.PlayAtPublic(_track, x, y, z, MathF.Max(0.15f, 1f / (1f + m / near))); // walking fights: full up close, a quarter at 7.5 m
        _nextTrack = now + (long)(1000 * Math.Clamp(0.14f + m * (World.AvatarBattle ? 0.012f : 0.05f), 0.14f, 0.9f));
    }

    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, void* buf, IntPtr size, out IntPtr read);

    // An enemy gone in a fight is down: its name is said, like FF7 Remake (0.9.57, TheBlindOni: "i would love to know
    // when i have actually killed a thing"). An enemy that was within 30 m and seen in the last second vanishing
    // during a battle (or just as it ends) counts; not when the area changes.
    private sealed class Foe { public string Name = ""; public long Seen; public float Dist; public bool Said; }
    private static readonly Dictionary<int, Foe> Foes = new();
    private static string _foeArea = "";
    public static void Defeats(Thing? player, List<Thing> things, long now)
    {
        string key = ""; try { key = Trails.AreaKey(); } catch { }
        if (key != _foeArea) { _foeArea = key; Foes.Clear(); return; }
        if (player == null) return;
        var present = new HashSet<int>();
        foreach (var t in things)
        {
            if (t.Kind != Kind.Enemy || t.Placed || (t.X == 0 && t.Y == 0 && t.Z == 0)) continue;
            if (World.AvatarBattle) continue;   // an Avatar's defeat ends the battle with its own scene
            present.Add(t.Id);
            float d = MathF.Sqrt((t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)) / 100f;
            if (!Foes.TryGetValue(t.Id, out var f)) { f = new Foe(); Foes[t.Id] = f; }
            f.Name = World.Describe(t); f.Seen = now; f.Dist = d;
        }
        bool fighting = InBattle || now - BattleEndedAt < 3000;
        var gone = new List<string>();
        foreach (var kv in Foes)
        {
            var f = kv.Value;
            if (present.Contains(kv.Key) || f.Said) continue;
            if (fighting && now - f.Seen < 1500 && f.Dist < 30f) gone.Add(f.Name);
            f.Said = true;
        }
        foreach (var k in Foes.Where(kv => now - kv.Value.Seen > 30000).Select(kv => kv.Key).ToList()) Foes.Remove(k);
        if (gone.Count == 0) return;
        string line = gone.Count == 1 ? $"{gone[0]} down" : $"{string.Join(", ", gone)} down";
        Logger.Info("Combat", "defeated: " + line);
        Program.Say(line, false);
    }

    // Haseo's HP from the HUD (the number drawn just after the "HP" label, see GameText): a warning sound
    // (danger.wav) when it drops below a third of the most seen, and again every 5 s while it stays there.
    // 0.9.32 log: TheBlindOni's HP ran 15, 8, 4, 0 in an Arena round with nothing to tell him.
    private static float[] _danger = Array.Empty<float>();
    private static int _hpMax, _hpLast = -1; private static long _hpWarnAt; private static string _hpArea = "";
    public static void HpSeen(int hp, long now)
    {
        string key = ""; try { key = Trails.BaseKey(); } catch { }
        if (key != _hpArea) { _hpArea = key; _hpMax = 0; _hpLast = -1; }
        try { HpFind(hp, now, key); } catch { }
        _hudHp = hp;
        if (now - _healthAt < 2000) return;   // the game's own numbers are being read (HealthPoll)
        if (hp > _hpMax) _hpMax = hp;
        if (_hpMax < 30) { _hpLast = hp; return; }
        bool low = hp > 0 && hp * 3 < _hpMax;
        bool crossed = _hpLast >= 0 && _hpLast * 3 >= _hpMax && low;
        if (low && (crossed || now - _hpWarnAt > 5000))
        {
            if (_danger.Length == 0) _danger = SurroundHrtf.LoadWav(Path.Combine(Path.GetDirectoryName(typeof(Combat).Assembly.Location) ?? ".", "Sounds", "danger.wav"));
            Navigator.PlayFlat(_danger, hp * 6 < _hpMax ? 0.9f : 0.6f);
            _hpWarnAt = now;
            Logger.Info("Combat", $"HP low: {hp} of {_hpMax}");
        }
        _hpLast = hp;
    }

    // Haseo's health from the game itself (0.9.58). 0.9.57's search found the HUD's HP in the player's object at
    // short +0x1E4 (field: Haseo's ccGobjSpc, 990 also at int +0x1F0 at full health), and in Avatar battles in the
    // object at the avatar's +0x2A0, +0x1E4 (2446, with 2518 at +0x1F0: the max). Read as: HP short +0x1E4, max HP
    // int +0x1F0; the shorts at +0x1E6 and +0x1F4 (640 / 650 in the Avatar battle) look like SP and its max and are
    // logged to check. Said: "Health half" going under half, "Health low" (with the danger sound) under a quarter,
    // the sound again every 5 s while it stays there.
    public static string HealthLine = ""; public static long HealthAt => _healthAt;
    private static int _hudHp = -1, _hpBand = 2, _healthLogCur = -1; private static long _healthAt, _healthLogAt, _lowSoundAt;
    private static void HealthPoll(Thing player, long now)
    {
        long a = (long)player.Address;
        if (a == 0) return;
        if (player.Class.StartsWith("Avatar")) { if (Layout.Now.AvatarStats == 0) return; long st = 0; if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(a + Layout.Now.AvatarStats), &st, (IntPtr)8, out _) || st < 0x10000) return; a = st; }
        var buf = new byte[0x14];
        fixed (byte* b = buf) if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(a + Layout.Now.Hp), b, (IntPtr)buf.Length, out _)) return;
        int cur = BitConverter.ToInt16(buf, 0), sp = BitConverter.ToInt16(buf, 2), max = BitConverter.ToInt32(buf, 0xC), spMax = BitConverter.ToInt16(buf, 0x10);
        if (max < 20 || max > 99999 || cur < 0 || cur > max) return;
        _healthAt = now;
        HealthLine = spMax > 0 && sp >= 0 && sp <= spMax ? $"HP {cur} of {max}, SP {sp} of {spMax}" : $"HP {cur} of {max}";
        if (cur != _healthLogCur && now - _healthLogAt > 2000) { _healthLogCur = cur; _healthLogAt = now; Logger.Info("Combat", $"health {cur} of {max}, SP? {sp} of {spMax} (HUD said {_hudHp}){(player.Class.StartsWith("Avatar") ? ", Avatar" : "")}"); }
        int band = cur * 4 < max ? 0 : cur * 2 < max ? 1 : 2;
        if (band < _hpBand && cur > 0)
        {
            if (band == 1) Program.Say("Health half", false);
            else { Program.Say("Health low", true); PlayDanger(0.9f); _lowSoundAt = now; }
            Logger.Info("Combat", $"health {(band == 1 ? "half" : "low")}: {cur} of {max}");
        }
        else if (band == 0 && cur > 0 && now - _lowSoundAt > 5000) { PlayDanger(0.6f); _lowSoundAt = now; }
        // Healing back up resets the steps (a margin stops it flickering on the line).
        if (band > _hpBand && (band == 2 ? cur * 2 >= max + max / 10 : cur * 4 >= max + max / 10)) _hpBand = band;
        else if (band < _hpBand) _hpBand = band;
    }
    private static void PlayDanger(float g)
    {
        if (_danger.Length == 0) _danger = SurroundHrtf.LoadWav(Path.Combine(Path.GetDirectoryName(typeof(Combat).Assembly.Location) ?? ".", "Sounds", "danger.wav"));
        Navigator.PlayFlat(_danger, g);
    }

    // Finding where the game keeps Haseo's HP (0.9.57, for a proper health reading, TheBlindOni: "i really just guess at
    // my health and sp"). The HUD number is only drawn when it changes, so instead: each time it has held still
    // for 1.5 s at a new value, Haseo's object and what its first pointers lead to are searched for that value,
    // and the places that held every value seen so far are kept and logged ("HP is at ...").
    private static readonly HashSet<(int Ptr, int Off, int Size)> HpCand = new();
    private static int _hpStill = -1, _hpScanned = -1, _hpScans; private static long _hpStillAt; private static string _hpFindArea = ""; private static long _hpObj;
    private static void HpFind(int hp, long now, string area)
    {
        if (_playerAddr == 0) return;
        if (area != _hpFindArea || _playerAddr != _hpObj) { _hpFindArea = area; _hpObj = _playerAddr; HpCand.Clear(); _hpScans = 0; _hpScanned = -1; }
        if (hp != _hpStill) { _hpStill = hp; _hpStillAt = now; return; }
        if (now - _hpStillAt < 1500 || hp == _hpScanned || hp <= 0) return;
        _hpScanned = hp;
        var obj = new byte[0x2000];
        fixed (byte* b = obj) if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)_playerAddr, b, (IntPtr)obj.Length, out _)) return;
        var subs = new Dictionary<int, byte[]>();
        for (int po = 0; po < 0x800; po += 8)
        {
            long ptr = BitConverter.ToInt64(obj, po);
            if (ptr < 0x10000 || ptr > 0x7FFFFFFEFFFF || (ptr & 7) != 0) continue;
            var sub = new byte[0x800];
            fixed (byte* b = sub) if (ReadProcessMemory((IntPtr)(-1), (IntPtr)ptr, b, (IntPtr)sub.Length, out _)) subs[po] = sub;
        }
        bool Has(byte[] a, int off, int size) => off + size <= a.Length && (size == 2 ? BitConverter.ToInt16(a, off) == hp : BitConverter.ToInt32(a, off) == hp);
        if (_hpScans == 0)
        {
            for (int o = 0; o < obj.Length - 4; o += 2) { if (Has(obj, o, 2)) HpCand.Add((-1, o, 2)); if ((o & 3) == 0 && Has(obj, o, 4)) HpCand.Add((-1, o, 4)); }
            foreach (var kv in subs) for (int o = 0; o < kv.Value.Length - 4; o += 2) { if (Has(kv.Value, o, 2)) HpCand.Add((kv.Key, o, 2)); if ((o & 3) == 0 && Has(kv.Value, o, 4)) HpCand.Add((kv.Key, o, 4)); }
        }
        else HpCand.RemoveWhere(c => c.Ptr < 0 ? !Has(obj, c.Off, c.Size) : !(subs.TryGetValue(c.Ptr, out var sb) && Has(sb, c.Off, c.Size)));
        _hpScans++;
        string list = string.Join(", ", HpCand.Take(12).Select(c => c.Ptr < 0 ? $"+0x{c.Off:X} ({c.Size})" : $"[+0x{c.Ptr:X}]+0x{c.Off:X} ({c.Size})"));
        Logger.Info("Combat", $"HP {hp}, search {_hpScans}: {HpCand.Count} places hold it{(HpCand.Count <= 12 ? ": " + list : "")}");
        if (HpCand.Count is > 0 and <= 4)
            foreach (var c in HpCand)
            {
                byte[] a = c.Ptr < 0 ? obj : subs[c.Ptr];
                var near = new List<string>();
                for (int o = Math.Max(0, c.Off - 16); o <= Math.Min(a.Length - 2, c.Off + 16); o += 2) near.Add($"{BitConverter.ToInt16(a, o)}");
                Logger.Info("Combat", $"HP is at {(c.Ptr < 0 ? "" : $"[+0x{c.Ptr:X}]")}+0x{c.Off:X}; shorts around it from -16: {string.Join(" ", near)}");
            }
    }

    public static void Pump()
    {
        if (_rengeki.Length == 0)
        {
            string dir = Path.Combine(Path.GetDirectoryName(typeof(Combat).Assembly.Location) ?? ".", "Sounds");
            _rengeki = SurroundHrtf.LoadWav(Path.Combine(dir, "nosight-rengeki.wav"));
            _morale = SurroundHrtf.LoadWav(Path.Combine(dir, "nosight-morale-full.wav"));
        }
        if (Interlocked.Exchange(ref _rengekiPending, 0) == 1)
        {
            Navigator.PlayFlat(_rengeki, 0.8f);
            Logger.Info("Combat", "Rengeki chance");
        }
        if (_stateG == 0) return;
        long state = 0; short v = 0;
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)_stateG, &state, (IntPtr)8, out _) || state < 0x10000) return;
        if (!ReadProcessMemory((IntPtr)(-1), (IntPtr)(state + 0x3C), &v, (IntPtr)2, out _)) return;
        int m = v;
        if (m < 0 || m > 1000) return;
        if (_lastMorale >= 0 && _lastMorale < 100 && m >= 100) { Navigator.PlayFlat(_morale, 0.8f); Logger.Info("Combat", "Morale full, Awakening ready"); }
        if (Math.Abs(m - _loggedMorale) >= 25 || (m >= 100 && _loggedMorale < 100)) { _loggedMorale = m; Logger.Info("Combat", $"Morale {m}"); }
        _lastMorale = m;
    }
}
