// .hack//N.S.: audio description, the same treatment as Fable NoSight. Short spoken descriptions of the start-up
// logos and title, of each area when you enter it, of the parts (sectors) of towns as you walk into them, of the
// people the first time they speak, and of story scenes as they begin.
//
// Nothing here ever interrupts: every description is queued, so dialogue is never cut off, and one description
// never talks over another. The texts live in Descriptions.txt next to the mod (tab separated), so they can be
// added to and corrected without rebuilding:
//   movie<TAB>MM10510<TAB>text[<TAB>Name,Name]  when that movie starts (LOGO_H: the start-up logo); the names are
//                                     people it introduces, so their own introductions aren't read later; a 5th
//                                     column, the movie's first subtitle key, starts it if the file open wasn't seen
//   key<TAB>TextKey<TAB>text          when the game first asks for that text (CopyrightNameChange: start-up logos)
//   event<TAB>pm10100<TAB>text        before the first line of that story scene (Events.txt maps scenes to lines)
//   line<TAB>MainScenario00676<TAB>text  before that line
//   char<TAB>Atoli<TAB>text           the first time that name speaks (once ever, remembered in Described.txt)
//   area<TAB>k1_0_0_0<TAB>text        on entering that area (kind_a_b_c of the game state)
//   kind<TAB>k3<TAB>text              on entering any area of that kind with no area line of its own
//   sector<TAB>k1_0_0_0<TAB>x1 y1 x2 y2<TAB>Name<TAB>text   a part of an area: Name is called out on walking in,
//                                     the text read the first time ever, and with R2 + Right
// Events.txt (made from the game's ev/msg scripts) lists each scene with its lines: scene, then speaker=line ...
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static class Describe
{
    private sealed class Sector { public string Area = "", Name = "", Text = ""; public float X1, Y1, X2, Y2; }
    private static readonly Dictionary<string, string> Texts = new();
    private static readonly List<Sector> Sectors = new();
    private static readonly Dictionary<string, string> FirstLine = new();     // first line key -> scene
    private static readonly Dictionary<string, string> Speaker = new();       // line key -> speaker key
    private static readonly Dictionary<string, List<string>> SceneSpeakers = new(); // scene -> speaker keys in order
    private static readonly Dictionary<string, string> SpeakerName = new();   // speaker key -> name (Speakers.txt)
    private static readonly Dictionary<string, string> MovieChars = new();    // movie -> people it introduces
    private static readonly Dictionary<string, string> MovieBySub = new();    // first subtitle key -> movie (fallback)
    // Until when the last description is still being read: interruptions wait (Program.Say).
    public static long BusyUntil;
    public static readonly List<string> AllKeys = new();                     // every line and speaker key, for the script dump
    private static readonly HashSet<string> Heard = new();                   // once-ever descriptions already given
    private static readonly HashSet<string> SaidThisRun = new();
    public static volatile bool On = true;
    private static string Dir => Path.GetDirectoryName(typeof(Describe).Assembly.Location) ?? ".";
    private static string _area = ""; private static long _areaAt; private static bool _areaSaid;
    private static Sector? _sector; private static long _lastLineAt;
    private static string _theme = ""; private static long _mapSaidAt;
    private static Sector? _sectorSeen; private static long _sectorSince; private static readonly Dictionary<string, long> SectorSaid = new();

    public static void Load()
    {
        try
        {
            string f = Path.Combine(Dir, "Descriptions.txt");
            if (File.Exists(f))
                foreach (var raw in File.ReadAllLines(f))
                {
                    if (raw.Length == 0 || raw[0] == '#') continue;
                    var p = raw.Split('\t');
                    if (p[0] == "sector" && p.Length >= 5)
                    {
                        var r = p[2].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                        if (r.Length != 4) continue;
                        Sectors.Add(new Sector { Area = p[1], X1 = MathF.Min(r[0], r[2]), Y1 = MathF.Min(r[1], r[3]), X2 = MathF.Max(r[0], r[2]), Y2 = MathF.Max(r[1], r[3]), Name = p[3], Text = p.Length > 4 ? p[4] : "" });
                    }
                    else if (p.Length >= 3)
                    {
                        Texts[p[0] + ":" + p[1]] = p[2];
                        if (p[0] == "movie" && p.Length >= 4 && p[3].Length > 0) MovieChars[p[1]] = p[3];
                        if (p[0] == "movie" && p.Length >= 5) MovieBySub[p[4]] = p[1];
                    }
                }
            string ev = Path.Combine(Dir, "Events.txt");
            if (File.Exists(ev))
                foreach (var raw in File.ReadAllLines(ev))
                {
                    var p = raw.Split('\t');
                    if (p.Length < 2) continue;
                    // pp and ep scenes are party chatter written once for every possible member (Atoli, Kuhn, Pi, ...),
                    // only one of whom speaks: no introductions from them (0.9.1 introduced Kuhn at the Quest Shop).
                    bool chatter = p[0].StartsWith("pp") || p[0].StartsWith("ep");
                    for (int i = 1; i < p.Length; i++)
                    {
                        int eq = p[i].IndexOf('=');
                        if (eq < 0) continue;
                        string spk = p[i][..eq], line = p[i][(eq + 1)..];
                        if (i == 1) FirstLine.TryAdd(line, p[0]);
                        if (spk != "-" && !chatter)
                        {
                            Speaker.TryAdd(line, spk); AllKeys.Add(spk);
                            if (!SceneSpeakers.TryGetValue(p[0], out var ls)) SceneSpeakers[p[0]] = ls = new();
                            if (!ls.Contains(spk)) ls.Add(spk);
                        }
                        AllKeys.Add(line);
                    }
                }
            for (int i = 1; i <= 450; i++) AllKeys.Add($"MovieScenario{i:00000}");   // movie subtitles, for the dump
            string sp = Path.Combine(Dir, "Speakers.txt");
            if (File.Exists(sp)) foreach (var l in File.ReadAllLines(sp)) { var q = l.Split('\t'); if (q.Length == 2) SpeakerName[q[0]] = q[1]; }
            string h = Path.Combine(Dir, "Described.txt");
            if (File.Exists(h)) foreach (var l in File.ReadAllLines(h)) Heard.Add(l);
            Logger.Info("Describe", $"{Texts.Count} descriptions, {Sectors.Count} sectors, {FirstLine.Count} scenes, {Heard.Count} already heard");
        }
        catch (Exception e) { Logger.Error("Describe", "load failed: " + e.Message); }
    }

    private static void Remember(string id)
    {
        if (!Heard.Add(id)) return;
        try { File.AppendAllText(Path.Combine(Dir, "Described.txt"), id + "\n"); } catch { }
    }

    private static readonly HashSet<string> SaidText = new();
    private static void Say(string id, string text)
    {
        if (!On || text.Length == 0) return;
        Logger.Info("Describe", $"{id}: {text}");
        Program.Say(text, false);   // queued: never cuts anything off
        // About 14 characters a second: until then, the mod's own interrupting speech waits its turn.
        long now = Environment.TickCount64;
        BusyUntil = Math.Max(BusyUntil, now) + text.Length * 70 + 500;
    }
    private static void Intro(string name)
    {
        if (string.IsNullOrEmpty(name) || Heard.Contains("char:" + name) || !Texts.TryGetValue("char:" + name, out var ct)) return;
        Remember("char:" + name); Say("person " + name, ct);
    }

    // The game asked for a text key it hadn't asked for in the last second. Called for a whole batch, before the
    // batch's text is spoken, so a scene's description comes before its first line.
    public static void OnKeys(List<string> keys, Func<string, string?> known)
    {
        long now = Environment.TickCount64;
        foreach (var key in keys)
        {
            if (key.StartsWith("MainScenario", StringComparison.Ordinal) || key.StartsWith("SubScenario", StringComparison.Ordinal)) _lastLineAt = now;
            if (Texts.TryGetValue("key:" + key, out var t) && SaidThisRun.Add("key:" + key) && SaidText.Add(t)) Say("key " + key, t);
            // The map opened (its tabs are looked up): the area's description, and the dungeon's look if known.
            if ((key == "MCMAP_MAP" || key == "MIDX_MAP_MAP") && now - _mapSaidAt > 10000)
            {
                _mapSaidAt = now;
                string? at = AreaText(_area);
                string th0 = _theme.Length > 0 && Texts.TryGetValue("theme:" + _theme, out var tt0) ? tt0 : "";
                if (at != null || th0.Length > 0) Say("map " + _area, ((at ?? "") + " " + th0).Trim());
            }
            // The dungeon's look: the game names its floors after it (MIDX_STAGE_TEMPLE_FLOOR2, MIDX_STAGE_CAVE_FLOOR1).
            if (key.StartsWith("MIDX_STAGE_", StringComparison.Ordinal) && key.Contains("_FLOOR"))
            {
                string th = key.Contains("TEMPLE") ? "temple" : key.Contains("CAVE") ? "cave" : "";
                if (th.Length > 0 && th != _theme) { _theme = th; if (Texts.TryGetValue("theme:" + th, out var tt)) Say("theme " + th, tt); }
            }
            // A movie's first subtitle, in case its start wasn't seen (Movies.cs).
            if (MovieBySub.TryGetValue(key, out var mv)) StartMovie(mv, now);
            if (FirstLine.TryGetValue(key, out var scene) && SaidThisRun.Add("event:" + scene))
            {
                // A scene starts: first the people in it not met before, then what is happening.
                if (SceneSpeakers.TryGetValue(scene, out var spks))
                    foreach (var k in spks) Intro(SpeakerName.TryGetValue(k, out var nm) ? nm : known(k) ?? "");
                if (Texts.TryGetValue("event:" + scene, out var et)) Say("scene " + scene, et);
            }
            if (Texts.TryGetValue("line:" + key, out var lt) && SaidThisRun.Add("line:" + key)) Say("line " + key, lt);
            if (Speaker.TryGetValue(key, out var spk))
            {
                Intro(SpeakerName.TryGetValue(spk, out var nm2) ? nm2 : known(spk) ?? "");
            }
        }
    }

    // A movie began (Movies.cs): its description, once per run (a movie file can be opened more than once).
    private static readonly System.Collections.Generic.Dictionary<string, long> MovieAt = new();
    public static void PumpMovies()
    {
        long now = Environment.TickCount64;
        while (Movies.Started.TryDequeue(out var m)) StartMovie(m, now);
    }
    private static void StartMovie(string m, long now)
    {
        {
            if (MovieAt.TryGetValue(m, out long at) && now - at < 180000) return;
            MovieAt[m] = now;
            Logger.Info("Movie", "started " + m);
            _lastLineAt = now;
            if (Texts.TryGetValue("movie:" + m, out var t)) Say("movie " + m, t);
            // People this movie shows for the first time count as met: their later introductions are skipped.
            if (MovieChars.TryGetValue(m, out var cs)) foreach (var c in cs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) Remember("char:" + c);
        }
    }

    // Every pump: area entry and town sectors.
    public static void Pump(Thing? player, long now)
    {
        string key; try { key = Trails.BaseKey(); } catch { return; }
        if (key.Length == 0) return;
        if (key != _area) { _area = key; _areaAt = now; _areaSaid = false; _sector = null; _theme = ""; Logger.Info("Describe", $"entered area {key}"); }
        if (player == null) return;
        // Wait until the area has settled and no scene is talking.
        if (!_areaSaid && now - _areaAt > 2500 && now - _lastLineAt > 2500)
        {
            _areaSaid = true;
            // Read on entering only the first time ever; after that it is read whenever the map is opened.
            string? t = AreaText(key);
            string id = "area:" + (Texts.ContainsKey("area:" + key) ? key : key.StartsWith("k1_") && !key.EndsWith("_0") ? "k1room" : key.Split('_')[0]);
            if (t != null && !Heard.Contains(id)) { Remember(id); Say("area " + key, t); }
        }
        if (!_areaSaid) return;
        // A sector is called out after 2 s inside it, and not again within 20 s (0.9.1 flapped at the
        // Chaos Gate's edge: "Chaos Gate, walkway, Chaos Gate").
        var s = SectorAt(key, player.X, player.Y);
        if (s != _sectorSeen) { _sectorSeen = s; _sectorSince = now; }
        if (s != _sector && now - _sectorSince > 2000)
        {
            _sector = s;
            if (s != null && (!SectorSaid.TryGetValue(s.Name, out long ss) || now - ss > 20000))
            {
                SectorSaid[s.Name] = now;
                bool first = !Heard.Contains("sector:" + key + ":" + s.Name);
                if (first && s.Text.Length > 0) { Remember("sector:" + key + ":" + s.Name); Say("sector " + s.Name, s.Name + ". " + s.Text); }
                else Say("sector " + s.Name, s.Name);
            }
        }
    }

    private static string? AreaText(string key)
    {
        if (Texts.TryGetValue("area:" + key, out var t)) return t;
        int us = key.IndexOf('_');
        // Inside a town building (k1 keys not ending _0): a room, not the town.
        if (key.StartsWith("k1_") && !key.EndsWith("_0") && Texts.TryGetValue("kind:k1room", out var r)) return r;
        if (us > 0 && Texts.TryGetValue("kind:" + key[..us], out var k)) return k;
        return null;
    }

    private static Sector? SectorAt(string area, float x, float y)
    {
        foreach (var s in Sectors) if (s.Area == area && x >= s.X1 && x <= s.X2 && y >= s.Y1 && y <= s.Y2) return s;
        return null;
    }

    // R2 + Right: where am I. The area's description, then the sector's.
    public static void Again(Thing? player)
    {
        // Just the compass and the sector, quick to check (the full descriptions were too long to repeat; they
        // are read when the map is opened).
        string key; try { key = Trails.BaseKey(); } catch { key = ""; }
        var s = player != null && key.Length > 0 ? SectorAt(key, player.X, player.Y) : null;
        Program.Say($"Facing {Navigator.Facing()}" + (s != null ? $". {s.Name}" : ""), true);
    }

    // R2 + Left: descriptions on or off.
    public static void Toggle() { On = !On; Program.Say(On ? "descriptions on" : "descriptions off", true); }
}
