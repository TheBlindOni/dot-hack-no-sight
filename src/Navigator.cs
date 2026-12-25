// .hack//N.S.: picks targets in the area and guides to them with a Steam Audio beacon in the game's own mix.
// Keys (only while the game window is in front):
//   F6 next target (farther), F5 previous target (nearer)
//   Shift+F6 / Shift+F5 next / previous kind of target: everything, people, exits, items, enemies
//   F7 says the current target again, with distance and direction
//   F8 beacon on or off
// The beacon repeats faster as the target gets closer, and an arrival sound plays when you reach it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static class Navigator
{
    private static readonly string[] Filters = { "everything", "people", "shops", "exits", "items", "gadgets", "enemies", "objectives" };
    private static int _filter;
    private static int _targetId; private static Thing? _lastTarget;
    private static bool _beacon = true;
    private static long _nextPing;
    private static bool _arrived;
    private static string _targetArea = "";   // the area the target belongs to
    private static int _visited;              // the last target reached
    private static bool _picked;              // chosen by the player: only the player, arriving or a warp changes it
    private static float[] _beaconClip = Array.Empty<float>(), _arriveClip = Array.Empty<float>(), _goneClip = Array.Empty<float>();
    private static bool _loaded;
    private static float _maxSpeed; // units per second seen while running, gives the size of a metre
    private static float _lastA, _lastB; private static long _lastT; private static bool _haveLast;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private static void Load()
    {
        if (_loaded) return; _loaded = true;
        string dir = Path.Combine(Program.ModDirectory, "Sounds");
        _beaconClip = SurroundHrtf.LoadWav(Path.Combine(dir, "beacon.wav"));
        _arriveClip = SurroundHrtf.LoadWav(Path.Combine(dir, "interact.wav"));
        _goneClip = SurroundHrtf.LoadWav(Path.Combine(dir, "roadblock.wav"));
        _tickClip = SurroundHrtf.LoadWav(Path.Combine(dir, "tracking.wav"));
        // Enemies outside battle use the battle's own tracking sound (TheBlindOni: the separate enemy sound was jarring).
        _enemyClip = SurroundHrtf.LoadWav(Path.Combine(dir, "tracking.wav"));
        Logger.Info("Nav", $"sounds loaded: beacon {_beaconClip.Length}, arrive {_arriveClip.Length}, gone {_goneClip.Length} samples");
    }

    // Size of a metre in game units. Haseo runs at about 6 m/s; until he has run, 1 unit is taken as 1 m.
    // Game units look like centimetres (town doors thousands apart, door heights 110 to 1240), so 100 until a run is seen.
    // 100 units to the metre (a field's map square is 1600 units, 16 m). 0.9.10 and before guessed the metre from
    // the fastest speed seen, and a warp or a cutscene jump made it 1.5 to 3 times too big: "3 metres" and the
    // arrive sound came 8 m short of the Magic Item Shop's door.
    private static float Metre => 100f;

    // The function keys. The mod's round comes only four times a second, so a quick tap would be over by then (and Proton doesn't
    // report "pressed since the last look"): a thread of its own looks every 15 ms, only while the game is in front.
    private static readonly int[] Hit = new int[0x80]; private static volatile bool _front; private static System.Threading.Thread? _keys; private static bool _shift;
    private static void WatchKeys()
    {
        var down = new bool[0x80];
        while (true)
        {
            System.Threading.Thread.Sleep(15);
            for (int vk = 0x72; vk <= 0x7B; vk++)
            {
                bool now = (GetAsyncKeyState(vk) & 0x8000) != 0;
                if (now && !down[vk] && _front) { System.Threading.Interlocked.Exchange(ref Hit[vk], (GetAsyncKeyState(0x10) & 0x8000) != 0 ? 2 : 1); Focus.Wake(); }
                down[vk] = now;
            }
        }
    }
    private static bool Pressed(int vk)
    {
        int hit = System.Threading.Interlocked.Exchange(ref Hit[vk], 0);
        if (hit != 0) _shift = hit == 2;
        return hit != 0;
    }

    public static void Pump(bool gameInFront)
    {
        _front = gameInFront;
        if (_keys == null) { _keys = new System.Threading.Thread(WatchKeys) { IsBackground = true, Name = "NoSight keys" }; _keys.Start(); }
        var things = World.Current(out var player);
        _things = things;
        if (player != null && things.Count > 0) { _talkSnap = things; _talkPlayer = player; }
        WatchWarp(player, things);
        // A chest is opened when "Acquired ..." shows up (not a battle's result) within 4 m of it.
        if (player != null && !Combat.InBattle && Environment.TickCount64 - Combat.BattleEndedAt > 4000 && Environment.TickCount64 - GameText.DrawnAt < 600
            && GameText.DrawnNow.Any(x => (x.StartsWith("Acquired") && !x.Contains("EXP") && !x.Contains("GP/Item")) || x == "Evade trap box!"))
        {
            var c = things.Where(t => t.Kind == Kind.Item && !t.Class.Contains("BreakObj") && Dist(player, t) < 4f * Metre).OrderBy(t => Dist(player, t)).FirstOrDefault();
            if (c != null) { World.MarkTaken(c); things.Remove(c); }
        }
        // A Lucky Animal (the Nue that calls King Chim Chim, Sleipnirs...) runs off if not kicked: call it out once.
        if (player != null)
            foreach (var a in things.Where(t => t.Class == "ccGobjGimAnimal" && t.Address != IntPtr.Zero && !_animalsTold.Contains(t.Id)))
            {
                _animalsTold.Add(a.Id);
                // The same animal comes back under a new number as it runs about: call out each kind once per area.
                string area = ""; try { area = Trails.AreaKey(); } catch { }
                if (area != _animalArea) { _animalArea = area; _animalNames.Clear(); }
                if (!_animalNames.Add(a.Name)) continue;
                Program.Say($"{a.Name}, {(int)MathF.Round(Dist(player, a) / Metre)} metres, {Direction(player, a)}", true); Logger.Info("Nav", $"lucky animal {a.Name} #{a.Id}");
            }
        things.AddRange(Objectives.Current());
        try { Landmarks.Update(things, Environment.TickCount64); } catch (Exception e) { Logger.Error("Landmark", e.Message); }
        if (player != null) { try { things.AddRange(TileNav.Explore(player.X, player.Y, player.Z, _targetId)); } catch (Exception e) { Logger.Error("Tiles", e.Message); } }
        World.UpdateHeading(player);
        World.Report(player, things);
        try { Describe.Pump(player, Environment.TickCount64); } catch (Exception e) { Logger.Error("Describe", e.Message); }
        Pad.Free = player != null && Environment.TickCount64 - Choice.RecentAt > 1500 && !MenuShowing();
        if (player == null)
        {
            SurroundHrtf.HaveListener = false;
            while (Pad.Commands.TryDequeue(out var c))
            {
                Logger.Info("Pad", c + " (no player position yet)");
                if (c == Pad.Cmd.Audio3D) Program.ToggleAudio(); // 3D audio works anywhere
                else if (c == Pad.Cmd.LineNext) GameText.Review(+1);
                else if (c == Pad.Cmd.LinePrevious) GameText.Review(-1);
                else if (c == Pad.Cmd.DescribeToggle) Describe.Toggle();
                else if (c == Pad.Cmd.Status) Program.Say(Screens.Status(), true);
                else if (c == Pad.Cmd.Describe) Describe.Again(null);
                else Program.Say("no position yet", true);
            }
            return;
        }
        Load();

        var (pa, pb, pu) = World.Ground(player);
        _stepMoved = MathF.Sqrt((player.X - _prevPX) * (player.X - _prevPX) + (player.Y - _prevPY) * (player.Y - _prevPY)); if (_stepMoved > 2000f) _stepMoved = 0; _prevPX = player.X; _prevPY = player.Y;
        long now = Environment.TickCount64;
        if (_haveLast && now > _lastT)
        {
            float sp = MathF.Sqrt((pa - _lastA) * (pa - _lastA) + (pb - _lastB) * (pb - _lastB)) * 1000f / (now - _lastT);
            if (sp > _maxSpeed && sp < 2000f) { _maxSpeed = sp; }
        }
        _lastA = pa; _lastB = pb; _lastT = now; _haveLast = true;

        // Listener for Steam Audio: x = ground A, y = up, z = ground B; forward is the heading, right is 90 degrees clockwise.
        SurroundHrtf.LX = pa; SurroundHrtf.LY = pu; SurroundHrtf.LZ = pb;
        // In battle the game turns the camera onto the fight, and the stick moves Haseo by the camera, so the
        // listener faces the way the camera looks; walking, it faces the way Haseo last moved.
        float fa = World.HeadingA, fb = World.HeadingB;
        if ((Combat.InBattle || World.AvatarBattle) && World.CameraFacing(out float ca, out float cb)) { fa = ca; fb = cb; }
        SurroundHrtf.FwdX = fa; SurroundHrtf.FwdZ = fb;
        SurroundHrtf.RightX = fb; SurroundHrtf.RightZ = -fa;
        SurroundHrtf.HaveListener = true;

        {
            string ak = ""; try { ak = Trails.BaseKey(); } catch { }
            if (ak != _talkedArea) { _talkedArea = ak; _talked.Clear(); _allTalkedSaid = false; }
            // Everyone here talked to: said once, when the last one is done.
            if (false && _talked.Count >= 3 && !_allTalkedSaid)   // 0.9.55: no announcement, people aren't singled out (TheBlindOni)
            {
                var left = things.Where(t => t.Kind == Kind.Person && t.Class != "ccGobjSpc" && t.Class != "ccGobjPc" && t.Label.Length > 0 && !_talked.Contains(t.Name)).Select(t => t.Name).Distinct().ToList();
                if (left.Count == 0) { _allTalkedSaid = true; Play(_arriveClip, null, 0.6f); Program.Say("Talked to everyone here", true); Logger.Info("Nav", "talked to everyone here"); }
            }
        }
        { string tk = ""; try { tk = Trails.BaseKey(); } catch { } if (tk.StartsWith("k1_") || tk.StartsWith("k2_") || tk.StartsWith("k5_")) HitNav.TownTick(tk); }
        TileNav.Platforms = things.Where(t => t.Class.Contains("Platform")).Select(t => (t.X, t.Y)).ToList();
        {
            string qk = ""; try { qk = Trails.BaseKey(); } catch { }
            // Another area: the last one's target is not here. Without this, the Chaos Gate picked in town stayed the
            // target after the warp and the beacon led to the town's coordinates in the field.
            if (qk.Length > 0 && qk != _targetArea)
            {
                if (_targetArea.Length > 0)
                {
                    if (_targetId != 0) Logger.Info("Nav", $"left {_targetArea} for {qk}: target {_lastTarget?.Name} cleared");
                    _targetId = 0; _lastTarget = null; _ghost = null; _arrived = false; _picked = false; _routeFor = 0;
                    HitNav.NewArea();
                }
                _targetArea = qk;
            }
            if (qk != _unreachArea) { _unreachArea = qk; _unreachable.Clear(); _unreachTries.Clear(); _questMem.Clear(); _questLive.Clear(); }
            foreach (var k in _unreachable.Where(kv => now - kv.Value > 60000).Select(kv => kv.Key).ToList()) _unreachable.Remove(k);
            // The quest's own target (0.9.61): in a field or dungeon, something whose name is in the job taken at the
            // Quest Shop ("Defeat Scalvenger...", "Kick the King Chim Chim!") is the objective once the quest's
            // places are done (0.9.58: after them the beacon only led through unexplored rooms, TheBlindOni). When several
            // names match, the longest wins ("King Chim Chim" over "Chim Chim").
            _questIds.Clear();
            string quest = GameText.QuestText;
            if (quest.Length > 0 && (qk.StartsWith("k3_", StringComparison.Ordinal) || qk.StartsWith("k4_", StringComparison.Ordinal)))
            {
                var hits = things.Where(t => t.Label.Length >= 4 && t.Kind is Kind.Enemy or Kind.Other && !_unreachable.ContainsKey(t.Id)
                                             && quest.Contains(t.Label, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count > 0)
                {
                    int longest = hits.Max(t => t.Label.Length);
                    hits = hits.Where(t => t.Label.Length == longest).ToList();
                    foreach (var t in hits) _questIds.Add(t.Id);   // its kind stays (an enemy still starts battles)
                    if (_questLogged != hits[0].Label) { _questLogged = hits[0].Label; Logger.Info("Nav", $"quest target: {hits[0].Label} ({hits.Count} here)"); }
                }
                // Remembered where it was seen (0.9.62): the game only keeps nearby objects loaded. 0.9.61 log, the
                // Decaying Stone came into the list at the cave's far end during a story scene, dropped out as TheBlindOni
                // walked on, and the beacon led him round unexplored rooms instead. Gone while he stood next to
                // it: picked up or beaten, forgotten.
                var nowLive = new HashSet<string>();
                foreach (var t in hits)
                {
                    nowLive.Add(t.Label);
                    _questMem[t.Label] = new Thing { Address = IntPtr.Zero, Class = "Quest", Kind = Kind.Other, X = t.X, Y = t.Y, Z = t.Z, Seen = now, Label = t.Label, Floor = TileNav.CurrentFloor,
                                                     Id = 880000 + (int)((uint)t.Label.GetHashCode() % 10000u) };
                }
                foreach (var lbl in _questLive.Where(l => !nowLive.Contains(l)).ToList())
                    if (_questMem.TryGetValue(lbl, out var mem) && player != null && Dist(player, mem) / Metre < 8f)
                    { _questMem.Remove(lbl); Logger.Info("Nav", $"quest target {lbl} gone beside the player: taken or beaten"); }
                _questLive.Clear(); foreach (var l in nowLive) _questLive.Add(l);
                foreach (var mem in _questMem.Values)
                    if (!nowLive.Contains(mem.Label)) { things.Add(mem); _questIds.Add(mem.Id); }
            }
            things = things.Where(t => !_unreachable.ContainsKey(t.Id)).ToList();
        }
        // Steam Blasters and Destroyers are traps: they can't be switched off or fought, so they aren't things to go to
        // (TheBlindOni, 0.9.46: they sat in the list among the enemies). Their sounds still warn when near.
        var targets = things.Where(t => t.Kind != Kind.Party && t.Kind != Kind.Player && t.Class != "ccGobjGimSteamTrap" && t.Class != "ccGobjDestroyer" && !(t.X == 0 && t.Y == 0 && t.Z == 0) && Matches(t)).OrderBy(t => t.Kind == Kind.Objective || _questIds.Contains(t.Id) ? 0 : 1).ThenBy(t => Dist(player, t)).ToList();
        // One entry per name and spot: Mac Anu's Quest Shop keeper came as four objects at one counter.
        var kept = new List<Thing>();
        foreach (var t in targets)
            if (t.Id == _targetId || !kept.Any(k => k.Name == t.Name && (k.X - t.X) * (k.X - t.X) + (k.Y - t.Y) * (k.Y - t.Y) < 200f * 200f)) kept.Add(t);
        targets = kept;
        // The pathfinder rests while the player has no control of Haseo (0.9.63, TheBlindOni): in a battle, a story
        // scene (the game's scene actors, ccPuppetShowCast, are out only then) or a Yes/No question. No beacon,
        // no new objective, no walking; the target is kept for when control comes back.
        bool scene = Combat.InBattle || things.Any(t => t.Class == "ccPuppetShowCast") || now - Choice.RecentAt < 1500;
        if (scene != _scene) { _scene = scene; Logger.Info("Nav", scene ? "paused: no control (battle, scene or question)" : "control back: pathfinder on"); if (scene) { Pad.AutoOn = false; _routeAt = 0; } else { _stuckSince = now; _movedSinceStuck = 0; } }
        if (!scene)
        {
            AutoObjective(player, things.Where(t => (t.Kind == Kind.Objective || _questIds.Contains(t.Id)) && !(t.X == 0 && t.Y == 0 && t.Z == 0)).ToList(), now);
            FollowHint(player, things, now);
        }

        while (Pad.Commands.TryDequeue(out var cmd))
        {
            Logger.Info("Pad", cmd.ToString());
            switch (cmd)
            {
                case Pad.Cmd.Next: Step(+1, player, targets); break;
                case Pad.Cmd.Previous: Step(-1, player, targets); break;
                case Pad.Cmd.NextKind: ChangeFilter(+1, player, things); break;
                case Pad.Cmd.PreviousKind: ChangeFilter(-1, player, things); break;
                case Pad.Cmd.Repeat: Announce(player, things.FirstOrDefault(t => t.Id == _targetId), true); break;
                case Pad.Cmd.Beacon: _beacon = !_beacon; Program.Say(!_beacon ? "beacon off" : AudioProbe.Routed ? "beacon on" : PadNames.B("beacon on, but it needs the 3D audio: hold R2 and press Start"), true); break;
                case Pad.Cmd.Audio3D: Program.ToggleAudio(); break;
                case Pad.Cmd.LineNext: GameText.Review(+1); break;
                case Pad.Cmd.LinePrevious: GameText.Review(-1); break;
                case Pad.Cmd.Describe: Describe.Again(player); break;
                case Pad.Cmd.DescribeToggle: Describe.Toggle(); break;
                case Pad.Cmd.Status: Program.Say(Screens.Status(), true); break;
            }
        }

        if (gameInFront)
        {
            if (Pressed(0x75)) { if (_shift) ChangeFilter(+1, player, things); else Step(+1, player, targets); }  // F6
            if (Pressed(0x74)) { if (_shift) ChangeFilter(-1, player, things); else Step(-1, player, targets); }  // F5
            if (Pressed(0x76)) Announce(player, things.FirstOrDefault(t => t.Id == _targetId), true);           // F7
            if (Pressed(0x72)) Program.Say(Screens.Status(), true);                                              // F3: status
            if (Pressed(0x73)) { if (_shift) Describe.Toggle(); else Describe.Again(player); }                    // F4: where am I
            if (Pressed(0x7B) && (GetAsyncKeyState(0x11) & 0x8000) != 0 && (GetAsyncKeyState(0x10) & 0x8000) != 0) // Ctrl+Shift+F12 debug autopilot: follows NoSightDump\goto.txt if present, else the beacon
            {
                _quiet = false; Pad.AutoOn = !Pad.AutoOn; _goto.Clear(); _gotoAt = 0;
                string gf = Path.Combine(Path.GetDirectoryName(typeof(Navigator).Assembly.Location) ?? ".", "NoSightDump", "goto.txt");
                if (Pad.AutoOn && File.Exists(gf))
                {
                    foreach (var line in File.ReadAllLines(gf)) { var q = line.Split(' ', StringSplitOptions.RemoveEmptyEntries); if (q.Length >= 2) _goto.Add((float.Parse(q[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(q[1], System.Globalization.CultureInfo.InvariantCulture))); }
                    File.Delete(gf);
                }
                Logger.Info("Auto", Pad.AutoOn ? $"autopilot on, {_goto.Count} set points" : "autopilot off");
            }
            if (Pressed(0x7A)) // F11: debug dump of the area for fixing routes
            {
                try
                {
                    string dir = Path.Combine(Path.GetDirectoryName(typeof(Navigator).Assembly.Location) ?? ".", "NoSightDump");
                    Directory.CreateDirectory(dir);
                    HitNav.Dump(dir); Pathing.Dump(dir);
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"player {player.X} {player.Y} {player.Z}");
                    foreach (var t in things) sb.AppendLine($"thing {t.Id} {t.Kind} {t.X} {t.Y} {t.Z} {t.Name}");
                    if (_route != null) foreach (var q in _route) sb.AppendLine($"route {q.X} {q.Y} {q.Z}");
                    File.WriteAllText(Path.Combine(dir, "things.txt"), sb.ToString());
                    Program.Say("dumped", true);
                }
                catch (Exception e) { Logger.Error("Nav", "dump failed: " + e.Message); }
            }
            if (Pressed(0x77)) { _beacon = !_beacon; Program.Say(_beacon ? "beacon on" : "beacon off", true); } // F8
        }

        try { Trails.Pump(player, now); } catch (Exception e) { Logger.Error("Trail", e.Message); }
        try { Combat.Track(player, things, now); } catch (Exception e) { Logger.Error("Combat", e.Message); }
        if (!_scene) { EnemyPings(player, things, now); ObjectCues(player, things, now); }
        if (!_scene) SteamCues(player, things);
        Combat.Pump();
        try { Shots.Pump(player, things, now); } catch (Exception e) { Logger.Error("Shots", e.Message); }
        try { Combat.Defeats(player, things, now); } catch (Exception e) { Logger.Error("Combat", e.Message); }
        if (_scene) { Pad.AutoOn = false; return; }
        if (Pad.AutoOn && _goto.Count > 0)
        {
            while (_gotoAt < _goto.Count && MathF.Sqrt((_goto[_gotoAt].X - player.X) * (_goto[_gotoAt].X - player.X) + (_goto[_gotoAt].Y - player.Y) * (_goto[_gotoAt].Y - player.Y)) < 150f) _gotoAt++;
            if (_gotoAt >= _goto.Count) { Pad.AutoOn = false; _goto.Clear(); Logger.Info("Auto", $"set points done at {player.X:0} {player.Y:0} {player.Z:0}"); return; }
            Pad.AutoX = _goto[_gotoAt].X - player.X; Pad.AutoY = _goto[_gotoAt].Y - player.Y;
            if (now - _autoLog > 1000) { _autoLog = now; Logger.Info("Auto", $"at {player.X:0} {player.Y:0} {player.Z:0} going to set point {_gotoAt} {_goto[_gotoAt].X:0} {_goto[_gotoAt].Y:0}"); }
            return;
        }
        if (_targetId == 0) { Pad.AutoOn = false; return; }
        var target = things.FirstOrDefault(t => t.Id == _targetId);
        // A placed chest, jar or enemy group (not out yet) becomes a real object as TheBlindOni comes near: keep the
        // beacon on the real one.
        // Likewise a remembered place (a landmark, id 800000 and up) when the live one loads: 0.9.41 said "target
        // gone" on the way to Lumina's Reception as the real Reception came into range, and the beacon stopped.
        if (target == null && _lastTarget != null && !_lastTarget.Placed && _lastTarget.Id >= 800000 && _lastTarget.Id < 900000 && _lastTarget.Label.Length > 0)
        {
            var live = things.Where(t => t.Id < 800000 && t.Label == _lastTarget.Label && MathF.Abs(t.X - _lastTarget.X) < 1500 && MathF.Abs(t.Y - _lastTarget.Y) < 1500)
                .OrderBy(t => MathF.Abs(t.X - _lastTarget.X) + MathF.Abs(t.Y - _lastTarget.Y)).FirstOrDefault();
            if (live != null) { Logger.Info("Nav", $"{_lastTarget.Name} #{_lastTarget.Id} is here now as #{live.Id}"); _targetId = live.Id; target = live; }
        }
        if (target == null && _lastTarget != null && _lastTarget.Placed)
        {
            var real = things.Where(t => !t.Placed && t.Kind == _lastTarget.Kind && MathF.Abs(t.X - _lastTarget.X) < 600 && MathF.Abs(t.Y - _lastTarget.Y) < 600)
                .OrderBy(t => MathF.Abs(t.X - _lastTarget.X) + MathF.Abs(t.Y - _lastTarget.Y)).FirstOrDefault();
            if (real != null) { Logger.Info("Nav", $"{_lastTarget.Name} #{_lastTarget.Id} is out now as #{real.Id}"); _targetId = real.Id; target = real; }
        }
        // A target picked that drops out of the game's list far from the player (the game unloads what is out of
        // range) stays the target, at the spot it was last at, until it loads again or the player gets there
        // (0.9.62: TheBlindOni, "it picks something else for me": 0.9.61 said "target gone" walking to a Treasure 60 m
        // off and the beacon jumped to an unexplored room). Gone beside him or in a battle: taken, opened, beaten.
        if (target == null && _ghost != null && _ghost.Id == _targetId)
        {
            var g = _ghost;
            var live = things.Where(t => t.Label == g.Label && t.Class == g.Class && MathF.Abs(t.X - g.X) < 1500 && MathF.Abs(t.Y - g.Y) < 1500)
                .OrderBy(t => MathF.Abs(t.X - g.X) + MathF.Abs(t.Y - g.Y)).FirstOrDefault();
            if (live != null) { Logger.Info("Nav", $"{g.Name} is back in range as #{live.Id}"); _targetId = live.Id; target = live; _ghost = null; }
            else target = g;
        }
        if (target == null && _lastTarget != null && _lastTarget.Id == _targetId && _targetId < 700000 && !_lastTarget.Placed && player != null && !Combat.InBattle)
        {
            float gd = Dist(player, _lastTarget) / Metre;
            if (gd > 8f)
            {
                var l = _lastTarget;
                _ghost = new Thing { Address = IntPtr.Zero, Class = l.Class, Kind = l.Kind, X = l.X, Y = l.Y, Z = l.Z, Seen = now, Id = l.Id, Label = l.Label, Floor = l.Floor, Open = l.Open, Safe = l.Safe };
                target = _ghost;
                Logger.Info("Nav", $"{l.Name} #{l.Id} went out of the game's range {gd:0} m away: the beacon stays on where it was");
            }
        }
        if (target != null && target == _ghost && Dist(player, target) / Metre < 3f)
        {
            Logger.Info("Nav", $"reached where {target.Name} was; it isn't here now");
            _ghost = null; _targetId = 0; Play(_arriveClip, null, 0.6f);
            return;
        }
        if (target != null) _lastTarget = target;
        if (target == null)
        {
            bool goal = _targetId >= 900000 || (_targetId >= 700000 && _targetId < 800000);
            bool ground = _targetId >= 760000 && _targetId < 800000;   // a field square seen: the beacon just moves on
            _targetId = 0;
            if (!ground) Play(goal ? _arriveClip : _goneClip, null, 0.6f); // an objective that stops being checked was reached
            Logger.Info("Nav", goal ? "objective done" : "target gone");
            return;
        }
        float m = Dist(player, target) / Metre;
        // People behind shop counters and doors can't be walked right up to: arrive within 3.5 m of them.
        // A dungeon Warp Point works only when stood on (0.9.34: "arrived" at 2.5 m and nothing happened).
        float arrive = target.Class == "ccGobjGimWarpPoint" ? 0.8f : target.Kind is Kind.Person ? 3.5f : target.Kind is Kind.Door or Kind.Warp ? 2.5f : 1.5f;
        // Or, for a person, when the game itself offers to talk ("Confirm button : Talk") within 8 m: a shop keeper
        // behind a deep counter can be further than 3.5 m away.
        bool talk = target.Kind == Kind.Person && m < 8f && now - GameText.DrawnAt < 700 && GameText.DrawnNow.Any(x => x.EndsWith(": Talk"));
        // A door: also when the game offers to open it, nearby.
        bool open = target.Kind == Kind.Door && m < 6f && now - GameText.DrawnAt < 700 && GameText.DrawnNow.Any(x => x.EndsWith(": Open") || x.EndsWith(": Enter"));
        if (m < arrive || talk || open)
        {
            Pad.AutoOn = false; _visited = target.Id;
            if (!_arrived) { _arrived = true; Play(_arriveClip, target, 0.9f); Logger.Info("Nav", $"arrived at {target.Name} #{target.Id}"); }
            return;
        }
        // Reached what was picked and walked on: the pick is done with, so an objective may take over again.
        if (_picked && _visited == target.Id && m > 8f) { Logger.Info("Nav", $"walked on from {target.Name}: the pick is done with"); _targetId = 0; _picked = false; _visited = 0; return; }
        if (m > arrive + 1.5f) _arrived = false;

        // Route along the town's walking network (Pathing.cs): the beacon sits on the next route point
        // until the player is within 2 m of it, then moves on; the last leg goes straight to the target.
        if (_routeFor != target.Id || now - _routeAt > (_route == null ? 1000 : 3000)) PlanRoute(player, target, now);
        float bx = target.X, by = target.Y, bz = target.Z;
        if (_route != null)
        {
            // A route point on a sending Warp Point is kept until the warp itself moves the player (the route is then
            // planned again from where he lands): passing near it isn't enough.
            while (_leg < _route.Count && Flat(player, _route[_leg]) < (_walkRoute ? 200f : 2f * Metre)
                   && !World.GameWarps.Any(w => MathF.Abs(w.FX - _route[_leg].X) < 50 && MathF.Abs(w.FY - _route[_leg].Y) < 50))
            {
                _leg++;
            }
            if (_leg < _route.Count) { bx = _route[_leg].X; by = _route[_leg].Y; bz = _route[_leg].Z; }
            // Town routes only know where townspeople walk. Where the town's collision floor is known (Mac Anu's
            // centre and harbour), the way to the next route point is walked over that floor, round walls and rails.
            // Dungeon map routes (to a ramp, a Warp Point, a Steam Door) go piece to piece through the middle of each
            // shared side; the floor's collision walks each of those legs round the walls (0.9.44).
            if ((_townRoute || _tileRoute) && _leg < _route.Count)
            {
                if (now - _subAt > 2000 || _subFor != (bx, by)) { _subAt = now; _subFor = (bx, by); _sub = HitNav.Route(player.X, player.Y, player.Z, bx, by, bz, out _); _subLeg = 0; }
                if (_sub != null)
                {
                    while (_subLeg < _sub.Count - 1 && Flat(player, _sub[_subLeg]) < 150f) _subLeg++;
                    if (_subLeg < _sub.Count - 1) { bx = _sub[_subLeg].X; by = _sub[_subLeg].Y; bz = _sub[_subLeg].Z; }
                }
            }
            // Map routes: if the player gets no nearer the next side for 10 s, that side is closed (a wall
            // or a drop between the pieces), and the route is planned again without it.
            if ((_tileRoute || _townRoute || (_walkRoute && _trailRoute)) && _leg < _route.Count - 1)
            {
                float d = Flat(player, _route[_leg]);
                _movedSinceStuck += _stepMoved;
                // Fights and scenes stop the walk; they don't mean the way is blocked.
                if (Combat.InBattle || now - Combat.BattleEndedAt < 5000 || SteamNear(player)) { _stuckSince = now; _stuckBest = d; _movedSinceStuck = 0; }
                if (_stuckLeg != (bx, by)) { _stuckLeg = (bx, by); _stuckBest = d; _stuckSince = now; _movedSinceStuck = 0; _stuckX = player.X; _stuckY = player.Y; }
                else if (d < _stuckBest - 100f) { _stuckBest = d; _stuckSince = now; _movedSinceStuck = 0; _stuckX = player.X; _stuckY = player.Y; }
                // Walking by hand, only pressing against the way counts: within 5 m of the next route point and no
                // more than 3 m from where the wait began. 0.9.5 closed real doorways while TheBlindOni was exploring on his
                // own (walking about, not towards the beacon), which cut rooms off so the explorer skipped them.
                else if (!Pad.AutoOn && (d > 2.5f * Metre || MathF.Sqrt((player.X - _stuckX) * (player.X - _stuckX) + (player.Y - _stuckY) * (player.Y - _stuckY)) > 3f * Metre))
                { _stuckSince = now; _movedSinceStuck = 0; _stuckX = player.X; _stuckY = player.Y; _stuckBest = d; }
                else if (now - _stuckSince > (Pad.AutoOn ? 6000 : 10000) && (_movedSinceStuck > 600f || Pad.AutoOn))
                {
                    // The walker presses against a wall without moving, so it counts as stuck without the 6 m of movement.
                    // Stuck at a closed Steam Door: the door is the block, not the map. It isn't closed off: the door
                    // is called out once (its sound, then "Steam Door, Confirm to open") and the walk waits for it.
                    var door = _tileRoute ? DoorNear(player) : null;
                    if (door != null)
                    {
                        if (_doorToldId != door.Id) { _doorToldId = door.Id; Play(_doorClip, door, 0.9f); Program.Say($"{door.Name}, {Direction(player, door)}, Confirm to open", true); Logger.Info("Nav", $"stuck at {door.Name} #{door.Id}: waiting for it to open"); }
                        _stuckSince = now; _movedSinceStuck = 0;
                    }
                    else if (_trailRoute) { _dense = true; Logger.Info("Nav", $"stuck on a trail leg at {player.X:0} {player.Y:0}, following every trail point"); }
                    else if (_townRoute) Pathing.BlockPoint(bx, by);
                    else
                    {
                        var (cx, cy) = TileNav.CellOf(player.X, player.Y);
                        float ccx = cx * 1600f + 800f, ccy = cy * 1600f + 800f;
                        TileNav.CloseSide(player.X, player.Y, bx + (bx - ccx) * 0.1f, by + (by - ccy) * 0.1f);
                    }
                    if (door == null) { Play(_goneClip, null, 0.3f); _stuckSince = now; _routeAt = 0; _movedSinceStuck = 0; }
                }
            }
        }
        // Steam Doors and Steam Blasters on the way (0.9.61, TheBlindOni: through every trap and door by hand). Neither is
        // part of the collision, so routes run through them.
        bool hold = false;
        {
            string gk = ""; try { gk = Trails.BaseKey(); } catch { }
            if (_route != null && _leg < _route.Count && (gk.StartsWith("k4_", StringComparison.Ordinal) || gk.StartsWith("k3_", StringComparison.Ordinal)))
            {
                // The next 25 m of the way: from Haseo along the route points.
                var path = new List<(float X, float Y)> { (player.X, player.Y) };
                float run = 0;
                for (int i = _leg; i < _route.Count && run < 25f * Metre; i++) { var a = path[^1]; path.Add((_route[i].X, _route[i].Y)); run += MathF.Sqrt((_route[i].X - a.X) * (_route[i].X - a.X) + (_route[i].Y - a.Y) * (_route[i].Y - a.Y)); }
                float Near(float x, float y)
                {
                    float best = float.MaxValue;
                    for (int i = 1; i < path.Count; i++)
                    {
                        float ax = path[i - 1].X, ay = path[i - 1].Y, dx = path[i].X - ax, dy = path[i].Y - ay, l2 = dx * dx + dy * dy;
                        float t = l2 < 1 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / l2, 0, 1);
                        float ex = ax + t * dx - x, ey = ay + t * dy - y; best = MathF.Min(best, MathF.Sqrt(ex * ex + ey * ey));
                    }
                    return best;
                }
                // A closed Steam Door the way passes through: the beacon goes to the door itself and waits there,
                // with the door sound once as Haseo reaches it; when it opens (it leaves the list) the way goes on.
                var door = things.Where(t => t.Kind == Kind.Door && t.Class.Contains("Door") && !t.Open && t.Id != target.Id && Near(t.X, t.Y) < 3f * Metre)
                                 .OrderBy(t => Dist(player, t)).FirstOrDefault();
                if (door != null)
                {
                    float dm = Dist(player, door) / Metre;
                    if (_doorStopId != door.Id) { _doorStopId = door.Id; Logger.Info("Nav", $"{door.Name} #{door.Id} is on the way: the beacon goes to it first"); }
                    bx = door.X; by = door.Y; bz = door.Z;
                    if (dm < 3.5f)
                    {
                        hold = true;
                        if (_doorToldId != door.Id) { _doorToldId = door.Id; Play(_doorClip, door, 0.9f); Logger.Info("Nav", $"at {door.Name} #{door.Id}: waiting for it to open"); }
                    }
                }
                else _doorStopId = 0;
                // A Steam Blaster blowing within 2 m of the next stretch and 8 m of Haseo: the beacon is quiet (and
                // a walk waits) until it stops, when the "keep going" sound plays (SteamCues).
                var blast = things.FirstOrDefault(t => t.Class == "ccGobjGimSteamTrap" && !t.Safe && Dist(player, t) < 8f * Metre && Near(t.X, t.Y) < 2f * Metre);
                if (blast != null)
                {
                    hold = true;
                    if (_holdLog != blast.Id) { _holdLog = blast.Id; Logger.Info("Nav", $"waiting for Steam Blaster #{blast.Id} to stop"); }
                }
                else if (door == null) _holdLog = 0;
            }
        }
        _way = (target.Id, bx, by, now);
        if (hold) { Pad.AutoX = 0; Pad.AutoY = 0; }
        if (Pad.AutoOn && !hold)
        {
            Pad.AutoX = bx - player.X; Pad.AutoY = by - player.Y;
            if (now - _autoLog > 2000) { _autoLog = now; if (!_quiet) Logger.Info("Auto", $"at {player.X:0} {player.Y:0} {player.Z:0} heading for {bx:0} {by:0} (leg {_leg})"); }
        }
        if (_beacon && now >= _nextPing && !Combat.InBattle && !hold)
        {
            float bm = MathF.Sqrt((bx - player.X) * (bx - player.X) + (by - player.Y) * (by - player.Y)) / Metre;
            float gain = 0.9f / (1f + bm / 10f);
            PlayAt(_beaconClip, bx, by, bz, gain);
            _nextPing = now + (long)(1000 * Math.Clamp(0.25f + bm * 0.04f, 0.25f, 1.4f));
        }
    }

    private static List<(float X, float Y, float Z)>? _route;
    private static string _lastHow = "";
    private static bool _quiet, _trailRoute, _dense;
    private static bool _walkRoute, _tileRoute, _townRoute; private static long _autoLog;
    private static readonly List<(float X, float Y)> _goto = new(); private static int _gotoAt;
    private static List<(float X, float Y, float Z)>? _sub; private static int _subLeg; private static long _subAt; private static (float, float) _subFor;
    private static string _lastTileHow = "";
    private static List<Thing> _things = new();
    // Targets the floor's collision has no way to (0.9.61): skipped for a minute (the King Chim Chim on its cart).
    private static readonly Dictionary<int, long> _unreachable = new(); private static readonly Dictionary<int, int> _unreachTries = new();
    private static string _unreachArea = "", _questLogged = "";
    private static readonly Dictionary<string, Thing> _questMem = new(); private static readonly HashSet<string> _questLive = new();
    private static Thing? _ghost; private static bool _scene;
    private static readonly HashSet<int> _questIds = new();
    private static int _doorStopId, _holdLog;
    // People talked to in this area (0.9.53). The Crowning Ceremony asks Haseo to talk to everyone on the ship;
    // the ones not yet talked to come first in the list, and when none are left that is said once.
    private static readonly HashSet<string> _talked = new(); private static string _talkedArea = ""; private static bool _allTalkedSaid;
    private static long _lastTalkNote; private static List<Thing> _talkSnap = new(); private static Thing? _talkPlayer;
    public static void NoteTalk()
    {
        long now = Environment.TickCount64;
        if (now - _lastTalkNote < 1500) return;   // one conversation shows many lines
        // The list can be empty or without the player while a conversation is on screen (0.9.53 noted nobody), so the
        // last full list from before it is used.
        var list = _talkSnap;
        var player = _talkPlayer;
        if (player == null) { Logger.Info("Nav", "conversation: no player position to tell who it is with"); _lastTalkNote = now; return; }
        var who = list.Where(t => (t.Kind == Kind.Person || t.Kind == Kind.Objective) && t.Class != "ccGobjSpc" && t.Label.Length > 0 && Dist(player, t) < 5f * Metre)
                         .OrderBy(t => Dist(player, t)).FirstOrDefault();
        _lastTalkNote = now;
        if (who == null) { Logger.Info("Nav", "conversation: nobody within 5 m"); return; }
        if (_talked.Add(who.Name)) Logger.Info("Nav", $"talked to {who.Name} ({_talked.Count} in this area)");
    }
    private static bool Talked(Thing t) => (t.Kind == Kind.Person || t.Kind == Kind.Objective) && _talked.Contains(t.Name);
    private static readonly HashSet<int> _animalsTold = new();
    private static readonly HashSet<string> _animalNames = new();
    private static string _animalArea = "";
    private static long _doorWaitAt; private static int _doorToldId;
    // A door still standing (opened ones leave the list) within 5 m of the player: what stops him is the door.
    private static Thing? DoorNear(Thing player) => _things
        .Where(t => t.Kind == Kind.Door && t.Address != IntPtr.Zero && t.Class == "ccGobjGimDungeonDoor")
        .Where(t => MathF.Sqrt((t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)) < 10f * Metre)
        .OrderBy(t => (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)).FirstOrDefault();
    private static (float, float) _stuckLeg; private static float _stuckBest; private static long _stuckSince;
    private static float _movedSinceStuck, _stepMoved, _prevPX, _prevPY, _stuckX, _stuckY;
    private static int _leg, _routeFor; private static long _routeAt;
    private static float[] _tickClip = Array.Empty<float>(), _enemyClip = Array.Empty<float>();
    private static readonly Dictionary<int, long> _enemyNext = new();

    // Enemy cues, like FF7 Remake's: each enemy within 25 m plays Amethyst's enemy sound from where it stands,
    // more often and louder the nearer it is (every 0.6 s up close, every 2 s at 25 m), the 4 nearest only.
    // Object cues, like FF7 Remake's: the 3 nearest things you can use within 10 m sound from where they are,
    // each with its own sound: items (boxes, chests, jars) Amethyst's chest sound, doors, warps and platforms
    // the door sound, gadgets (Chim Buttons, Chim Chim Holes, Steam Switches) the interact sound. Quiet, and
    // slower further away. Chim Chims and Chim Trams are left out (there can be dozens).
    private static float[] _chestClip = Array.Empty<float>(), _doorClip = Array.Empty<float>();
    private static readonly Dictionary<int, long> _objNext = new();
    private static void ObjectCues(Thing player, List<Thing> things, long now)
    {
        if (_chestClip.Length == 0)
        {
            string dir = Path.Combine(Path.GetDirectoryName(typeof(Navigator).Assembly.Location) ?? ".", "Sounds");
            _chestClip = SurroundHrtf.LoadWav(Path.Combine(dir, "chest.wav"));
            _doorClip = SurroundHrtf.LoadWav(Path.Combine(dir, "door.wav"));
        }
        int n = 0;
        foreach (var t in things.Where(t => t.Id < 800000 && !(t.X == 0 && t.Y == 0 && t.Z == 0) &&
                     (t.Kind is Kind.Item or Kind.Door or Kind.Warp or Kind.Lift || (IsGadget(t) && !t.Class.Contains("ChimBase") && !t.Class.Contains("RareChim"))))
                 .OrderBy(t => Dist(player, t)))
        {
            float m = Dist(player, t) / Metre;
            if (m > 20f || ++n > 3) break;   // 20 real metres (10 "metres" before 0.9.11 were 15 to 30 m)
            if (t.Id == _targetId && _beacon) continue;   // the beacon already sounds there
            if (_objNext.TryGetValue(t.Id, out long next) && now < next) continue;
            var clip = t.Kind == Kind.Item ? _chestClip : t.Kind is Kind.Door or Kind.Warp or Kind.Lift ? _doorClip : _arriveClip;
            PlayAt(clip, t.X, t.Y, t.Z, 0.35f / (1f + m / 8f));
            _objNext[t.Id] = now + (long)(1500 + m * 150) + (t.Id % 5) * 40;
        }
    }

    // Learning dungeon warps: the last Warp Point stood on (within 2 m) and where; a jump of over 15 m soon
    // after is that warp working.
    private static (float X, float Y, float PX, float PY, long At)? _onWarp;
    private static int _warpToldAt; private static long _landAt;
    private static readonly List<(string Area, float X, float Y)> _usedWarps = new();
    private static bool WarpUsedHere(string area, float x, float y) => _usedWarps.Any(u => u.Area == area && MathF.Abs(u.X - x) < 300 && MathF.Abs(u.Y - y) < 300);
    private static float _lastPX, _lastPY; private static string _lastWarpArea = "";
    private static void WatchWarp(Thing? player, List<Thing> things)
    {
        if (player == null) return;
        long now = Environment.TickCount64;
        string key = ""; try { key = Trails.AreaKey(); } catch { }
        if (key != _lastWarpArea) { _lastWarpArea = key; _onWarp = null; _lastPX = player.X; _lastPY = player.Y; return; }
        var w = things.Where(t => t.Class == "ccGobjGimWarpPoint" && !(t.X == 0 && t.Y == 0) && Dist(player, t) < 2f * Metre).OrderBy(t => Dist(player, t)).FirstOrDefault();
        if (w != null && now - _landAt > 4000) _onWarp = (w.X, w.Y, player.X, player.Y, now);
        // The warp landed on: also used (stepping on it again only goes back).
        if (w != null && now - _landAt < 4000 && !WarpUsedHere(key, w.X, w.Y)) _usedWarps.Add((key, w.X, w.Y));
        float jump = MathF.Sqrt((player.X - _lastPX) * (player.X - _lastPX) + (player.Y - _lastPY) * (player.Y - _lastPY));
        if (jump > 15f * Metre && _onWarp != null && now - _onWarp.Value.At < 15000 && MathF.Sqrt((player.X - _onWarp.Value.X) * (player.X - _onWarp.Value.X) + (player.Y - _onWarp.Value.Y) * (player.Y - _onWarp.Value.Y)) > 15f * Metre)
        {
            try { TileNav.WarpUsed(_onWarp.Value.X, _onWarp.Value.Y, _onWarp.Value.PX, _onWarp.Value.PY, player.X, player.Y); } catch { }
            if (!WarpUsedHere(key, _onWarp.Value.X, _onWarp.Value.Y)) _usedWarps.Add((key, _onWarp.Value.X, _onWarp.Value.Y));
            _onWarp = null; _routeAt = 0; _landAt = now;
        }
        _lastPX = player.X; _lastPY = player.Y;
    }

    // Steam Blasters: steam on for 3 s, off for about 1 s, over and over. Within 12 m, "keep going" plays from the
    // blaster the moment its steam stops (go through now), and within 6 m the roadblock sound when it starts again.
    private static float[] _goClip = Array.Empty<float>();
    private static readonly Dictionary<(int, int), bool> _steamWas = new();
    private static void SteamCues(Thing player, List<Thing> things)
    {
        if (_goClip.Length == 0) _goClip = SurroundHrtf.LoadWav(Path.Combine(Path.GetDirectoryName(typeof(Navigator).Assembly.Location) ?? ".", "Sounds", "nosight-keep-going.wav"));
        foreach (var t in things)
        {
            if (t.Class != "ccGobjGimSteamTrap" || t.Placed) continue;
            var key = ((int)(t.X / 100), (int)(t.Y / 100));   // by place: the game remakes these objects often
            bool had = _steamWas.TryGetValue(key, out bool was);
            _steamWas[key] = t.Safe;
            if (!had || was == t.Safe) continue;
            float m = Dist(player, t) / Metre;
            if (t.Safe && m < 12f) PlayAt(_goClip, t.X, t.Y, t.Z, 0.7f / (1f + m / 6f));
            else if (!t.Safe && m < 6f) PlayAt(_goneClip, t.X, t.Y, t.Z, 0.35f);
        }
    }
    // A Steam Blaster within 5 m: what stops the player is the steam, not a wall.
    private static bool SteamNear(Thing player) => _things.Any(t => t.Class == "ccGobjGimSteamTrap" && !t.Placed && Dist(player, t) < 5f * Metre);

    private static void EnemyPings(Thing player, List<Thing> things, long now)
    {
        if (_enemyClip.Length == 0) return;
        int n = 0;
        foreach (var e in things.Where(t => t.Kind == Kind.Enemy && !(t.X == 0 && t.Y == 0 && t.Z == 0)).OrderBy(t => Dist(player, t)))
        {
            float m = Dist(player, e) / Metre;
            // 30 m: 0.9.11 fixed the metre at 100 units, and the old 15 "metres" (really 25 to 45 m) shrank to 15 real
            // metres, so enemies TheBlindOni could already meet made no sound.
            if (m > 50f || ++n > 4) break;   // 4 nearest (0.9.25: 2 left some enemies silent)
            if (_enemyNext.TryGetValue(e.Id, out long next) && now < next) continue;
            PlayAt(_enemyClip, e.X, e.Y, e.Z, MathF.Max(0.06f, 0.7f / (1f + m / 8f)));   // 0.9.30: louder up close, still heard at 50 m
            _enemyNext[e.Id] = now + (long)Math.Clamp(140 + m * 50, 140, 2600) + (e.Id % 7) * 20;   // 0.9.30: the battle's own pace (140 ms + 50 ms a metre), quicker as it gets close
        }
    }

    // Like FF7 Remake: when the story starts waiting for the player at a place and nothing is targeted yet
    // (or the old objective is done), that place becomes the target and the beacon turns on, once per place.
    private static readonly HashSet<int> _autoDone = new();
    // A place named in Haseo's thoughts becomes the target, if something in this area carries that name
    // ("magic item shop" is the Magic Item Shop's door, "Kiosk" the kiosk keeper). Each thought only once.
    private static List<string> _hint = new(); private static long _hintAt; private static readonly HashSet<string> _hintsUsed = new();
    public static void Hint(List<string> words)
    {
        string k = string.Join("|", words);
        if (words.Count == 0 || !_hintsUsed.Add(k)) return;
        lock (_hintsUsed) { _hint = words; _hintAt = Environment.TickCount64; }
    }
    private static void FollowHint(Thing player, List<Thing> things, long now)
    {
        List<string> words; lock (_hintsUsed) { if (_hint.Count == 0 || now - _hintAt > 15000) return; words = _hint; }
        Thing? best = null;
        foreach (var w in words)
        {
            best = things.Where(t => t.Kind != Kind.Party && t.Kind != Kind.Player && !(t.X == 0 && t.Y == 0 && t.Z == 0)
                    && (t.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || t.Label.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(t => Dist(player, t)).FirstOrDefault();
            if (best != null) break;
        }
        if (_picked && _targetId != 0) { lock (_hintsUsed) _hint = new(); return; }   // never swaps a target you picked
        if (best == null) return;   // keep trying for a while: the shops may not be loaded yet
        lock (_hintsUsed) _hint = new();
        _picked = false; _filter = 0; _targetId = best.Id; _arrived = false; _beacon = true; _routeFor = 0; _nextPing = 0;
        Logger.Info("Nav", $"hint: target {best.Name} #{best.Id}");
        Announce(player, best, false);
    }

    private static void AutoObjective(Thing player, List<Thing> targets, long now)
    {
        // The newest place the story started waiting for is the current step (older checks are often hints,
        // like "This isn't the Harbor District").
        // Story steps are checked with radius -1 (Mac Anu places 3 and 7); the radius 0 places (2 by the plaza
        // warp, 5 "This isn't the Harbor District") are hints and side checks, used only when nothing else is waiting.
        var goals = targets.Where(t => t.Kind == Kind.Objective || _questIds.Contains(t.Id)).OrderBy(t => _questIds.Contains(t.Id) ? 1 : t.Id >= 700000 && t.Id < 800000 ? 2 : 0).ThenBy(t => Objectives.RadiusOf(t.Id) == -1 ? 0 : 1).ThenByDescending(t => Objectives.FirstSeen(t.Id)).ToList();
        if (goals.Count == 0) return;
        var goal = goals[0];
        if (goal.Id == _targetId) return;
        bool none = _targetId == 0;
        bool olderGoal = (_targetId >= 900000 || (_targetId >= 700000 && _targetId < 800000 && (goal.Id >= 900000 || _questIds.Contains(goal.Id)))) && !_autoDone.Contains(goal.Id);
        if (!none && (!olderGoal || _picked)) return;
        _picked = false;
        _autoDone.Add(goal.Id);
        _targetId = goal.Id; _arrived = false; _beacon = true; _routeFor = 0;
        Logger.Info("Nav", $"objective, beacon on: {goal.X:0} {goal.Y:0} {goal.Z:0}");
        // Unexplored ground in a field changes every few seconds as squares are seen: only the beacon moves,
        // nothing is said (0.9.15 said "unexplored ground, 30 metres, ..." 250 times in one field). R2 + Up
        // (Repeat) still says where it is.
        if (goal.Id >= 760000 && goal.Id < 800000) return;
        Announce(player, goal, false);
    }

    private static void PlanRoute(Thing player, Thing target, long now)
    {
        var old = _route; int oldFor = _routeFor;
        bool fresh = oldFor != target.Id;
        _routeAt = now; _routeFor = target.Id; _leg = 0;
        // Fields: the game's own placed collision (HitNav.FieldLoaded), walked cell by cell round every cliff, rock
        // and wall, comes first (0.9.43). The 16 m piece map below can't see a cliff inside a piece; TheBlindOni ended up
        // using a Return Feather to get out of the first field in the 0.9.41 log.
        {
            string fk = ""; try { fk = Trails.BaseKey(); } catch { }
            // Dungeons too (0.9.44), from the floor's own collision (HitNav.DungeonLoaded), when the target is on
            // this floor; the way to another floor (ramps) and across Warp Points stays with the map of pieces below.
            bool dun = fk.StartsWith("k4_", StringComparison.Ordinal) && (target.Floor < 0 || target.Floor == TileNav.CurrentFloor);
            if (fk.StartsWith("k3_", StringComparison.Ordinal) || dun)
            {
                var hr = HitNav.Route(player.X, player.Y, player.Z, target.X, target.Y, target.Z, out string hh);
                if (hr != null)
                {
                    _route = hr; _walkRoute = true; _tileRoute = false; _townRoute = false; _trailRoute = false;
                    if (fresh || hh != _lastHow) { _lastHow = hh; Logger.Info("Nav", $"{(dun ? "dungeon" : "field")} collision route to {target.Name}: {hh}"); }
                    return;
                }
                if (fresh) Logger.Info("Nav", $"no {(dun ? "dungeon" : "field")} collision route to {target.Name}: {hh}");
                // Twice no way at all to a live thing on this floor: it can't be reached on foot from here. It leaves
                // the list for a minute and the beacon moves on, with the roadblock sound.
                // 0.9.62: a target with no walkable way found stays the target (TheBlindOni never wants the mod to pick
                // something else for him); the map of pieces below routes it instead.
            }
            // A target on another floor of a dungeon: walk this floor's collision to the ramp's open side, then on
            // along the slope (0.9.46). The piece map's route went through the middle of each shared side, and in the
            // temple dungeon of the 0.9.45 log the corridors run along the piece edges (the Steam Doors stand on them),
            // so those middles were walls and the sides were closed one after another.
            if (fk.StartsWith("k4_", StringComparison.Ordinal) && !dun && target.Floor >= 0)
            {
                var way = TileNav.WayTo(player.X, player.Y, target.Floor);
                // Already off the floor's map, out on the slope: on to the slope's end.
                if (way == null && TileNav.CurrentFloor >= 0 && target.Floor != TileNav.CurrentFloor)
                {
                    var se = HitNav.SlopeEnd(player.X, player.Y, player.Z, player.X, player.Y, target.Floor > TileNav.CurrentFloor);
                    if (se != null)
                    {
                        var (ex, ey, ez) = se.Value;
                        var sr = HitNav.Route(player.X, player.Y, player.Z, ex, ey, ez, out string sh);
                        if (sr != null)
                        {
                            _route = sr; _walkRoute = true; _tileRoute = false; _townRoute = false; _trailRoute = false;
                            string how3 = $"on the slope, {sh} to its end at {ex:0} {ey:0} {ez:0}";
                            if (fresh || how3 != _lastHow) { _lastHow = how3; Logger.Info("Nav", $"dungeon collision route to {target.Name}: {how3}"); }
                            return;
                        }
                    }
                }
                if (way != null)
                {
                    var (wi, wf) = way.Value;
                    // 0.9.47: aim for where the slope really ends in the floor's collision (its lowest or highest
                    // ground nearest the ramp), not the ramp's edge (no ground within 4 m of it in the 0.9.46 log)
                    // nor a guess six pieces on (the cave's slope turned at a landing halfway down).
                    bool down = target.Floor > TileNav.CurrentFloor;
                    var end = HitNav.SlopeEnd(player.X, player.Y, player.Z, wi.X, wi.Y, down);
                    List<(float X, float Y, float Z)>? hr; string hh;
                    if (end != null) { var (ex, ey, ez) = end.Value; hr = HitNav.Route(player.X, player.Y, player.Z, ex, ey, ez, out hh); if (hr != null) { hr.Add((ex + (ex - wi.X) * 0.05f, ey + (ey - wi.Y) * 0.05f, ez)); hh += $", slope end at {ex:0} {ey:0} {ez:0}"; } }
                    else { hr = HitNav.Route(player.X, player.Y, player.Z, wi.X, wi.Y, player.Z, out hh); if (hr != null) hr.Add((wf.X, wf.Y, player.Z)); }
                    if (hr != null)
                    {
                        _route = hr; _walkRoute = true; _tileRoute = false; _townRoute = false; _trailRoute = false;
                        string how2 = $"{hh} to the way {(target.Floor > TileNav.CurrentFloor ? "down" : "up")}, then on along the slope";
                        if (fresh || how2 != _lastHow) { _lastHow = how2; Logger.Info("Nav", $"dungeon collision route to {target.Name}: {how2}"); }
                        return;
                    }
                    if (fresh) Logger.Info("Nav", $"no dungeon collision route to the way to floor {target.Floor}: {hh}");
                }
            }
        }
        // 0. Fields and dungeons: the game's own map of 16 m pieces (TileNav.cs).
        _route = TileNav.Route(player.X, player.Y, player.Z, target.X, target.Y, target.Z, out string tileHow, target.Floor);
        // 0.9.1: fields now read the minimap's pieces side by side (water, cliffs, bridges, slopes), so the map
        // route comes first there too; walked trails are only the fallback.
        // No way through on a dungeon floor: the way on is usually behind a closed Steam Door. Head for the nearest
        // one that can be reached, and say so once.
        if (_route == null && (tileHow.Contains("no way") || tileHow.Contains("no joined") || tileHow.Contains("no route")))
        {
            foreach (var d in _things.Where(t => t.Kind == Kind.Door && t.Address != IntPtr.Zero && t.Class == "ccGobjGimDungeonDoor")
                                     .OrderBy(t => (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)))
            {
                var r = TileNav.Route(player.X, player.Y, player.Z, d.X, d.Y, d.Z, out string dh);
                if (r == null) continue;
                _route = r; tileHow = $"blocked, via {d.Name}: {dh}";
                if (_doorToldId != -d.Id) { _doorToldId = -d.Id; Program.Say($"Way blocked. Heading for {d.Name}, {Direction(player, d)}", true); }
                break;
            }
        }
        // Still no way: a floor cut into closed-off parts joined only by Warp Points (the Spiral Dungeon). Head for
        // the nearest Warp Point that can be walked to and hasn't been used yet (nor landed on), and say so once.
        if (_route == null && target.Class != "ccGobjGimWarpPoint" && (tileHow.Contains("no way") || tileHow.Contains("no joined") || tileHow.Contains("no route")))
        {
            string ak = ""; try { ak = Trails.AreaKey(); } catch { }
            foreach (var w in _things.Where(t => t.Class == "ccGobjGimWarpPoint" && !(t.X == 0 && t.Y == 0) && (t.WarpIdx < 0 || (t.WarpFlags & 4) != 0) && !WarpUsedHere(ak, t.X, t.Y))
                                     .OrderBy(t => (t.X - player.X) * (t.X - player.X) + (t.Y - player.Y) * (t.Y - player.Y)).Take(12))
            {
                var r = TileNav.Route(player.X, player.Y, player.Z, w.X, w.Y, w.Z, out string wh);
                if (r == null) continue;
                _route = r; tileHow = $"no way on foot, via an unused Warp Point at {w.X:0} {w.Y:0}: {wh}";
                if (_warpToldAt != w.Id) { _warpToldAt = w.Id; PlayAt(_doorClip, w.X, w.Y, w.Z, 0.8f); Program.Say($"Warp Point, {Direction(player, w)}", true); }
                break;
            }
        }
        _tileRoute = _route != null; _walkRoute = false; _townRoute = false; _trailRoute = false; if (fresh) _dense = false;
        if (_route != null) { if (fresh || tileHow != _lastHow) { _lastHow = tileHow; Logger.Info("Nav", $"map route to {target.Name}: {tileHow}"); } return; }
        if (fresh || tileHow != _lastTileHow) { _lastTileHow = tileHow; Logger.Info("Nav", $"no map route to {target.Name}: {tileHow}"); }
        // 0a. Inside a town building (an @HOME, a shop): one room, walk straight. In Canard's @HOME the walked
        // trails were a few points of wandering and sent TheBlindOni back and forth past Death Grunty.
        string bk = ""; try { bk = Trails.BaseKey(); } catch { }
        if (bk.StartsWith("k1_") && !bk.EndsWith("_0") && Dist(player, target) < 25f * Metre)
        { _route = null; if (fresh) Logger.Info("Nav", $"inside a building: straight to {target.Name}"); return; }
        // 0b. The town's own collision (HitNav.TownLoaded) first, 0.9.54: on Ibrasel the walked trails led
        //    TheBlindOni round in loops and never to Matsu, one deck down, while the collision grid was loaded.
        _route = HitNav.Route(player.X, player.Y, player.Z, target.X, target.Y, target.Z, out string how);
        _walkRoute = _route != null; _trailRoute = false; _townRoute = false;
        if (_route != null) { if (fresh) { Logger.Info("Nav", $"walking route to {target.Name}: {how}"); } return; }
        if (fresh) Logger.Info("Nav", $"no walking route to {target.Name}: {how}");
        // 1. Trails the player has walked (Trails.cs), when the collision has no way.
        _route = Trails.Route(player.X, player.Y, player.Z, target.X, target.Y, target.Z, out string trailHow, _dense);
        if (_route != null) { _walkRoute = true; _trailRoute = true; _townRoute = false; if (fresh || trailHow != _lastHow) { _lastHow = trailHow; Logger.Info("Nav", $"trail route to {target.Name}: {trailHow}"); } return; }
        if (fresh) Logger.Info("Nav", $"no trail route to {target.Name}: {trailHow}");
        // 2. Towns: the townspeople's route network, only for far targets (near ones it sent the player away).
        float m = Dist(player, target) / Metre;
        if (m < 15f) { _route = null; if (fresh) Logger.Info("Nav", $"straight line to {target.Name}, {m:0} m"); return; }
        _route = Pathing.Route(player.X, player.Y, target.X, target.Y, 60f * Metre, out float ds, out float dg);
        _townRoute = _route != null;
        if (_route != null && fresh)
            Logger.Info("Nav", $"route to {target.Name}: {_route.Count} route points: {string.Join(", ", _route.Select(q => $"{q.X:0} {q.Y:0}"))}");
        else if (_route == null && fresh)
            Logger.Info("Nav", ds < 0 ? $"no route network here, straight line to {target.Name}"
                : $"straight line to {target.Name}: player {ds / Metre:0} m and target {dg / Metre:0} m from the route network (metre = {Metre:0} units)");
    }

    private static float Flat(Thing p, (float X, float Y, float Z) q) => MathF.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));

    // A menu or choice is up while any of its lines is still being drawn.
    private static bool MenuShowing()
    {
        if (Environment.TickCount64 - GameText.DrawnAt > 1000) return false;
        var drawn = GameText.DrawnNow;
        try { lock (Choice.RecentLines) { foreach (var l in Choice.RecentLines) if (l.Length > 0 && drawn.Contains(l)) return true; } }
        catch (InvalidOperationException) { return true; }
        return false;
    }

    public static void PlayAtPublic(float[] clip, float x, float y, float z, float gain) => PlayAt(clip, x, y, z, gain);
    private static void PlayAt(float[] clip, float x, float y, float z, float gain)
    {
        if (clip.Length == 0 || !AudioProbe.Routed) { if (!AudioProbe.Routed) Play(clip, null, gain); return; }
        var v = new SurroundHrtf.Voice { Clip = clip, Gain = gain, Spatial = true, X = x, Y = z, Z = y };
        SurroundHrtf.Play(v);
    }

    // Shops: shop keepers and shop doors ("Quest Shop", "Save Shop", "Kiosk", "Equipment Shop" door, clerks).
    private static bool IsShop(Thing t) => t.Kind is Kind.Person or Kind.Door &&
        (t.Label.Contains("Shop") || t.Label.Contains("Kiosk") || t.Label.Contains("Clerk") || t.Label.Contains("Grunty") || t.Label.Contains("Store"));

    // Gadgets: things to use or kick that aren't items or exits: Chim Buttons, Chim Chim Holes, Steam Switches,
    // Chim Chims themselves.
    private static bool IsGadget(Thing t) => t.Kind == Kind.Other && t.Label.Length > 0 && !t.Class.Contains("ChimTruck");

    private static bool Matches(Thing t) => _filter switch
    {
        1 => t.Kind == Kind.Person,
        2 => IsShop(t),
        3 => t.Kind is Kind.Door or Kind.Warp or Kind.Lift,
        4 => t.Kind == Kind.Item,
        5 => IsGadget(t),
        6 => t.Kind == Kind.Enemy,
        7 => t.Kind == Kind.Objective,
        _ => true
    };

    private static void ChangeFilter(int dir, Thing player, List<Thing> things)
    {
        _filter = (_filter + dir + Filters.Length) % Filters.Length;
        int n = things.Count(t => t.Kind != Kind.Party && t.Kind != Kind.Player && Matches(t));
        Program.Say($"{Filters[_filter]}, {n}", true);   // looking through the kinds keeps the target
    }

    private static void Step(int dir, Thing player, List<Thing> targets)
    {
        if (targets.Count == 0) { Program.Say($"no {Filters[_filter]} here", true); return; }
        int i = targets.FindIndex(t => t.Id == _targetId);
        i = i < 0 ? (dir > 0 ? 0 : targets.Count - 1) : (i + dir + targets.Count) % targets.Count;
        _targetId = targets[i].Id; _arrived = false; _nextPing = 0; _picked = true; _visited = 0;
        Logger.Info("Nav", $"target {targets[i].Class} #{targets[i].Id}");
        Announce(player, targets[i], false);
    }

    private static void Announce(Thing player, Thing? t, bool again)
    {
        if (t == null) { Program.Say("no target", true); return; }
        int m = (int)MathF.Round(Dist(player, t) / Metre);
        Program.Say($"{t.Name}, {m} {(m == 1 ? "metre" : "metres")}, {Direction(player, t)}{(again ? Way(player, t) : "")}", true);
    }

    // Where the beacon is now: the next turn of the way there. Said when it isn't straight ahead to the target, for playing without the
    // 3D audio, or a straight line leads into water or a wall.
    private static (int Id, float X, float Y, long At) _way;
    private static string Way(Thing p, Thing t)
    {
        if (_way.Id != t.Id || Environment.TickCount64 - _way.At > 3000) return "";
        var next = new Thing { X = _way.X, Y = _way.Y, Z = p.Z };
        float d = Flat(p, (_way.X, _way.Y, p.Z)) / Metre;
        if (d < 1.5f) return "";
        var (a, b, _) = World.Ground(p); var (ta, tb, _) = World.Ground(t); var (na, nb, _) = World.Ground(next);
        string way = Compass(na - a, nb - b);
        if (way == Compass(ta - a, tb - b)) return "";
        int m = (int)MathF.Round(d);
        return $". First {way}, {m} {(m == 1 ? "metre" : "metres")}";
    }

    private static float Dist(Thing p, Thing t)
    {
        var (a, b, u) = World.Ground(p); var (ta, tb, tu) = World.Ground(t);
        return MathF.Sqrt((ta - a) * (ta - a) + (tb - b) * (tb - b) + 0.25f * (tu - u) * (tu - u));
    }

    // Compass directions, north being the top of the minimap (+Y in the game). 0.9.2 used ahead/left/right.
    private static readonly string[] Points = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
    public static string Compass(float east, float north)
    {
        double deg = (Math.Atan2(east, north) * 180 / Math.PI + 360) % 360;
        return Points[(int)Math.Round(deg / 45) % 8];
    }
    public static string Facing() => Compass(World.HeadingA, World.HeadingB);
    private static string Direction(Thing p, Thing t)
    {
        var (a, b, u) = World.Ground(p); var (ta, tb, tu) = World.Ground(t);
        string d = Compass(ta - a, tb - b);
        float up = (tu - u) / Metre;
        if (up > 2) d += ", above"; else if (up < -2) d += ", below";
        return d;
    }

    private static bool _toldNoAudio;
    public static void PlayFlat(float[] clip, float gain) => Play(clip, null, gain);
    public static void EdgeCue() { Load(); Play(_tickClip, null, 0.5f); }

    private static void Play(float[] clip, Thing? at, float gain)
    {
        if (clip.Length == 0) return;
        if (!AudioProbe.Routed)
        {
            if (!_toldNoAudio) { _toldNoAudio = true; Program.Say(PadNames.B("beacon needs the 3D audio: hold R2 and press Start"), false); }
            return;
        }
        var v = new SurroundHrtf.Voice { Clip = clip, Gain = gain, Spatial = at != null };
        if (at != null) { var (a, b, u) = World.Ground(at); v.X = a; v.Y = u; v.Z = b; }
        if (!SurroundHrtf.Play(v)) Logger.Debug("Nav", "all sound slots busy");
    }
}
