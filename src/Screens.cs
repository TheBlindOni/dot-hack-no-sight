// .hack//N.S.: screens made of labels and numbers. The game draws a label ("Enemy Party Defeated") and then its
// value ("11/12") as separate pieces of text, and the mod used to skip pieces that are only numbers, so the
// Area Result, the Battle Result and the party screen read their labels with no values. This reads the draw
// order of the last pump:
//   - any label that has just appeared and is drawn right before a number gets the number ("Chim Spheres
//     Acquired 57", "Enemy Party Defeated 11 of 12");
//   - the Battle Result (labels Level, Acquired EXP, Current EXP, then the numbers level, gained, current, "/",
//     next) is read as one line once its counters stop moving, and a level up is called out the moment the level
//     number goes up;
//   - the party screen's details of the highlighted member (level, then "EXP:", current, "/", next, HP, SP);
//   - R2 + Select (keyboard F3): status. HP and SP from the battle HUD (drawn "HP", "SP", then HP and SP of each
//     party member in order), the last level seen on a result or party screen, and the last Chim count seen.
using System;
using System.Collections.Generic;
using System.Linq;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static class Screens
{
    public static bool IsNumber(string t)
    {
        t = t.Trim(); if (t.Length == 0) return false;
        bool digit = false;
        foreach (char c in t) { if (char.IsDigit(c)) digit = true; else if (c != '/' && c != ',' && c != ' ' && c != '.' && c != '%' && c != '-') return false; }
        return digit;
    }
    private static string Num(string t) { t = t.Trim(); int s = t.IndexOf('/'); return s > 0 ? t[..s].Trim() + " of " + t[(s + 1)..].Trim() : t; }

    // The value drawn right after the last drawing of a label, or null.
    public static string? ValueAfter(List<string> order, string label)
    {
        int i = order.LastIndexOf(label);
        if (i < 0 || i + 1 >= order.Count || !IsNumber(order[i + 1])) return null;
        string v = Num(order[i + 1]);
        if (i + 3 < order.Count && order[i + 2].Trim() == "/" && IsNumber(order[i + 3])) v += " of " + order[i + 3].Trim();
        return v;
    }

    public static int LastLevel = -1; public static string LastChim = "";
    private static List<string> _hud = new();
    private static long _resultSeen, _resultStable; private static string _resultKey = ""; private static bool _resultSaid;
    private static int _resultLevel0 = -1; private static string _resultGain = "";
    private static string _partyKey = "";
    // The party screen draws every member's name in the same colour, so the highlighted one can't be told from
    // its colour. Its job is drawn in the details, so the member is the one on screen with that job.
    private static readonly Dictionary<string, string> JobOf = new()
    {
        ["Atoli"] = "Harvest Cleric", ["Silabus"] = "Blade Brandier", ["Gaspard"] = "Shadow Warlock", ["Kuhn"] = "Steam Gunner",
        ["Pi"] = "Tribal Grappler", ["IYOTEN"] = "Blade Brandier", ["Endrance"] = "Blade Brandier", ["Alkaid"] = "Twin Blade",
        ["Yata"] = "Macabre Dancer", ["Sakubo"] = "Macabre Dancer", ["Piros the 3rd"] = "Edge Punisher", ["Matsu"] = "Edge Punisher",
        ["Bo"] = "Macabre Dancer", ["Saku"] = "Macabre Dancer"
    };
    // A job read alone in the party screen: with the member the cursor is on (GameText.PartyMember).
    public static string JobWithMember(string t) =>
        Array.IndexOf(Jobs, t) >= 0 && GameText.PartyMember.Length > 0 && GameText.PartyMember != t
            ? GameText.PartyMember + ", " + t + (GameText.PartyStatus.Length > 0 ? ", " + GameText.PartyStatus : "") : t;

    // A party list's highlighted job ("Steam Gunner") with the member it belongs to, if just one shown has it.
    public static string WithMember(string job, List<string> order)
    {
        if (Array.IndexOf(Jobs, job) < 0) return job;
        // The party list draws the members' names, then their jobs, in the same order: pair them by place
        // (0.9.39: Lord Partizan and Shadow Warlock weren't in the table, so moving read the job alone).
        var names = order.Where(t => JobOf.ContainsKey(t)).Distinct().ToList();
        var jobs = order.Where(t => Array.IndexOf(Jobs, t) >= 0).ToList();
        if (names.Count > 0 && names.Count == jobs.Count && jobs.Count(j => j == job) == 1) return names[jobs.IndexOf(job)] + ", " + job;
        var who = JobOf.Where(kv => kv.Value == job && order.Contains(kv.Key)).Select(kv => kv.Key).ToList();
        return who.Count == 1 ? who[0] + ", " + job : job;
    }
    private static readonly string[] Jobs = { "Harvest Cleric", "Blade Brandier", "Shadow Warlock", "Steam Gunner", "Tribal Grappler", "Twin Blade", "Macabre Dancer", "Edge Punisher", "Flick Reaper", "Adept Rogue", "Lord Partizan" };

    // Called each pump with the cleaned draw order; returns lines to speak (queued after the pump's other text)
    // and the labels that must not be read on their own.
    public static List<string> Read(List<string> order, HashSet<string> mute, long now)
    {
        var say = new List<string>();
        // A piece of text can be drawn twice in a row (measured, then drawn): count it once.
        var o2 = new List<string>(order.Count);
        foreach (var t in order) if (o2.Count == 0 || o2[^1] != t) o2.Add(t);
        order = o2;
        // HUD: "HP", "SP", then numbers.
        int sp = order.LastIndexOf("SP");
        if (sp > 0 && order[sp - 1] == "HP")
        {
            var nums = new List<string>();
            for (int i = sp + 1; i < order.Count && IsNumber(order[i]); i++) nums.Add(order[i].Trim());
            if (nums.Count >= 2) _hud = nums;
        }
        foreach (var lab in new[] { "Party's Chim:", "Chim in Possession:", "Chim Spheres Acquired" })
        { var v = ValueAfter(order, lab); if (v != null && lab != "Chim Spheres Acquired") LastChim = v; }

        // Battle Result.
        int br = order.LastIndexOf("Battle Result");
        if (br >= 0)
        {
            mute.Add("Level"); mute.Add("Acquired EXP"); mute.Add("Current EXP"); mute.Add("/");
            int ce = order.LastIndexOf("Current EXP");
            var nums = new List<string>();
            if (ce >= 0) for (int i = ce + 1; i < order.Count; i++) { var t = order[i].Trim(); if (t == "/") continue; if (IsNumber(t)) nums.Add(t); else break; }
            if (nums.Count >= 4 && int.TryParse(nums[0], out int lv))
            {
                if (_resultSeen == 0 || now - _resultSeen > 3000) { _resultLevel0 = lv; _resultGain = nums[1]; _resultSaid = false; _resultKey = ""; }
                _resultSeen = now;
                if (lv > LastLevel && LastLevel >= 0 && lv > _resultLevel0) { say.Add($"Level up! Level {lv}"); _resultLevel0 = lv; }
                LastLevel = lv;
                string key = string.Join(",", nums);
                if (key != _resultKey) { _resultKey = key; _resultStable = now; }
                else if (!_resultSaid && now - _resultStable > 700)
                {
                    _resultSaid = true;
                    say.Add($"Level {lv}. Gained {_resultGain} EXP. EXP {nums[2]} of {nums[3]}.");
                }
            }
        }
        else if (_resultSeen != 0 && now - _resultSeen > 3000) _resultSeen = 0;

        // Party screen: highlighted member's details.
        int ex = order.LastIndexOf("EXP:");
        if (ex > 0 && order.Contains("Confirm button : Join/Leave Cancel button : Return") || (ex > 0 && order.Any(t => t.Contains("Join/Leave"))))
        {
            mute.Add("EXP:");
            string? lvl = null;
            for (int i = ex - 1; i >= 0 && i >= ex - 3; i--) if (IsNumber(order[i])) { lvl = order[i].Trim(); break; }
            var after = new List<string>();
            for (int i = ex + 1; i < order.Count && after.Count < 5; i++) { var t = order[i].Trim(); if (t == "/") continue; if (IsNumber(t)) after.Add(t); else break; }
            if (lvl != null && after.Count >= 4)
            {
                string job = order.LastOrDefault(t => Jobs.Contains(t)) ?? "";
                var who = JobOf.Where(kv => kv.Value == job && order.Contains(kv.Key)).Select(kv => kv.Key).ToList();
                string name = who.Count == 1 ? who[0] + ", " : "";
                if (job.Length > 0) mute.Add(job);
                string line = $"{name}{job}{(job.Length > 0 ? ", " : "")}level {lvl}, HP {after[2]}, SP {after[3]}, EXP {after[0]} of {after[1]}";
                if (line != _partyKey) { _partyKey = line; say.Add(line); }
            }
        }
        else _partyKey = "";
        return say;
    }

    public static string Status()
    {
        var parts = new List<string>();
        // Haseo's own HP and SP with their maximums, straight from the game (0.9.59); the HUD's numbers otherwise.
        if (Combat.HealthLine.Length > 0 && Environment.TickCount64 - Combat.HealthAt < 10000) parts.Add(Combat.HealthLine);
        else if (_hud.Count >= 2) parts.Add($"HP {_hud[0]}, SP {_hud[1]}");
        for (int i = 2, m = 2; i + 1 < _hud.Count; i += 2, m++) parts.Add($"member {m}: HP {_hud[i]}, SP {_hud[i + 1]}");
        if (LastLevel >= 0) parts.Add($"level {LastLevel}");
        if (LastChim.Length > 0) parts.Add($"Chim {LastChim}");
        return parts.Count == 0 ? "no status seen yet" : string.Join(". ", parts);
    }
}
