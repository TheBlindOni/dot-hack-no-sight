// .hack//N.S.: reads the game's text lookups.
// Every part of the game (title, volumes, terminal) asks its message manager for text by key,
// for example "title_option_003". We hook that lookup, log key and text, and speak new text.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static class GameText
{
    // ccMessageManager::GetText(this, key) -> const char*, found by these bytes in each part dll.
    // 40 53 57 48 83 EC 28 48 8B FA 48 8B D9 48 85 D2 0F 84 ?? ?? ?? ?? 48 8B CA E8 ?? ?? ?? ?? 48 83 BB C8 00 00 00 00
    private static readonly short[] Pattern = {
        0x40,0x53,0x57,0x48,0x83,0xEC,0x28,0x48,0x8B,0xFA,0x48,0x8B,0xD9,0x48,0x85,0xD2,0x0F,0x84,-1,-1,-1,-1,
        0x48,0x8B,0xCA,0xE8,-1,-1,-1,-1,0x48,0x83,0xBB,0xC8,0x00,0x00,0x00,0x00 };

    [Function(CallingConventions.Microsoft)]
    public delegate IntPtr GetTextFn(IntPtr manager, IntPtr key);

    // Font text measure(text, out metrics). The game runs it for each piece of text it draws, every frame.
    // 48 8B C4 48 89 58 08 48 89 68 18 48 89 70 20 57 41 54 41 55 41 56 41 57 48 81 EC 70 02 00 00 0F 29 70 C8
    // 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 50 02 00 00 48 8B 3D ?? ?? ?? ?? 45 33 ED F3 0F 10 35 ?? ?? ?? ?? 4C 8B F2 41 83 CF FF
    private static readonly short[] DrawPattern = {
        0x48,0x8B,0xC4,0x48,0x89,0x58,0x08,0x48,0x89,0x68,0x18,0x48,0x89,0x70,0x20,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,
        0x48,0x81,0xEC,0x70,0x02,0x00,0x00,0x0F,0x29,0x70,0xC8,0x48,0x8B,0x05,-1,-1,-1,-1,0x48,0x33,0xC4,0x48,0x89,0x84,0x24,0x50,0x02,0x00,0x00,
        0x48,0x8B,0x3D,-1,-1,-1,-1,0x45,0x33,0xED,0xF3,0x0F,0x10,0x35,-1,-1,-1,-1,0x4C,0x8B,0xF2,0x41,0x83,0xCF,0xFF };

    [Function(CallingConventions.Microsoft)]
    public delegate IntPtr MeasureFn(IntPtr text, IntPtr metrics);
    // The text draw itself, FUN_18013F830(fontState, unknown, text, length or -1). Many screens (the PC desktop,
    // battle panels) draw without measuring first, so 0.4.x never saw their text. The colour is the low 24 bits
    // of the font state's first word.
    private static readonly short[] Draw2Pattern = {
        0x4C,0x8B,0xDC,0x55,0x41,0x56,0x49,0x8D,0xAB,0x08,0xFE,0xFF,0xFF,0x48,0x81,0xEC,0xE8,0x02,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,
        0x48,0x33,0xC4,0x48,0x89,0x85,0xA0,0x01,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x4C,0x8B,0xF1 };
    [Function(CallingConventions.Microsoft)]
    public delegate long Draw2Fn(IntPtr font, IntPtr arg, IntPtr text, int length);
    private static readonly ConcurrentQueue<(string Text, int Colour)> Drawn = new();
    // Where short texts are drawn (font state +0x18 x, +0x1C y): for menus whose cursor is a pair of brackets
    // drawn round the current row's value (Game Options: "[ ON ]" in colour CBFF5A), see BracketRow.
    private static readonly ConcurrentQueue<(string Text, float X, float Y, int Colour)> Placed = new();
    private static string _bracketSaid = ""; private static long _bracketAt;
    // The font state pointer: the game sets the text colour in its first 32-bit word (low 24 bits RGB)
    // before measuring and drawing. Found per part by the code that sets it ("and eax, 0xFFFFFF; xor [reg], eax").
    private static IntPtr _fontGlobal;
    private static readonly Dictionary<string, int> LastColour = new();

    // ccMessageBox::SetText(this, text, measureNow). Help lines for the highlighted item go through here.
    // 40 53 48 83 EC 40 48 89 51 78 4C 8B D2 48 8B D9 45 84 C0 0F 84
    private static readonly short[] BoxPattern = { 0x40,0x53,0x48,0x83,0xEC,0x40,0x48,0x89,0x51,0x78,0x4C,0x8B,0xD2,0x48,0x8B,0xD9,0x45,0x84,0xC0,0x0F,0x84 };
    [Function(CallingConventions.Microsoft)]
    public delegate void BoxSetTextFn(IntPtr box, IntPtr text, int measure);
    private static readonly ConcurrentQueue<(IntPtr Box, string Text)> BoxText = new();

    // Yes/No question draw (title and Terminal Disc). Stack args 9 and 10 are the Yes and No texts,
    // arg 11 is a byte: when it is not 0 the Yes text is drawn in the highlight colour (0xBD606 to 0xBD632 in the title).
    private static readonly short[] YesNoPattern = {
        0x48,0x8B,0xC4,0x48,0x89,0x58,0x10,0x48,0x89,0x70,0x18,0x55,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x48,0x8D,0xA8,0xD8,0xFE,0xFF,0xFF,
        0x48,0x81,0xEC,0x00,0x02,0x00,0x00,0x0F,0x29,0x70,0xC8,0x44,0x0F,0x29,0x98,0x78,0xFF,0xFF,0xFF,0x48,0x8B,0x05,-1,-1,-1,-1,
        0x48,0x33,0xC4,0x48,0x89,0x45,0x50,0xF3,0x0F,0x10,0xAD,0x68,0x01,0x00,0x00 };
    [Function(CallingConventions.Microsoft)]
    public delegate void YesNoFn(int a1, IntPtr a2, float a3, float a4, float a5, float a6, float a7, float a8, IntPtr yes, IntPtr no, byte yesLit);
    private static volatile int _yesNoSel = -1;
    private static long _yesNoSeen;
    private static IntPtr _yesText, _noText;
    private static int _yesNoSpoken = -1;
    private static readonly Dictionary<IntPtr, string> BoxLast = new();
    private static readonly Dictionary<string, long> OnScreen = new();
    private static readonly Dictionary<string, long> _legendAt = new();
    private static string _mailBody = ""; private static long _mailAt;
    private static string Norm(string t) => string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    // Clean text of everything drawn in the last pump that drew anything (for the autopilot: a menu still drawn).
    public static volatile HashSet<string> DrawnNow = new(); public static long DrawnAt;
    private static readonly Dictionary<string, string> KeyOfText = new();

    private static readonly List<object> Keep = new(); // hooks and delegates must stay alive
    private static readonly Dictionary<string, IHook<GetTextFn>> Hooks = new();
    private static readonly ConcurrentQueue<(string Key, string Text)> Seen = new();
    private static readonly Dictionary<string, long> LastAsked = new();
    private static readonly Dictionary<string, string> Known = new();
    private static long _lastCountLog;

    public static void Install(string file, IntPtr moduleBase)
    {
        if (Program.Hooks == null) { Logger.Info("Text", "no hooks library, cannot read text"); return; }
        FindFontGlobal(file, moduleBase);
        InstallDraw(file, moduleBase);
        InstallBox(file, moduleBase);
        InstallYesNo(file, moduleBase);
        long addr = Find(moduleBase, Pattern);
        if (addr == 0) { Logger.Info("Text", $"text lookup not found in {file}"); return; }
        Logger.Info("Text", $"text lookup in {file} at 0x{addr:X} (offset 0x{addr - moduleBase.ToInt64():X})");
        IHook<GetTextFn>? hook = null;
        GetTextFn detour = (m, k) =>
        {
            IntPtr r = hook!.OriginalFunction(m, k);
            try
            {
                string key = k == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(k) ?? "";
                string text = r == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(r) ?? "";
                Seen.Enqueue((key, text));
                if (key.StartsWith("MainScenario", StringComparison.Ordinal)) _mgr = m;
                if (_mgr != IntPtr.Zero && _mgr == m) DumpScript(file, m, hook!);
            }
            catch { }
            return r;
        };
        hook = Program.Hooks.CreateHook(detour, addr).Activate();
        Keep.Add(detour); Keep.Add(hook);
        Hooks[file] = hook;
    }

    // Script dump: the first time a story line is looked up in a part, every line and speaker of every scene
    // (from Events.txt) is looked up too, a few per call on the game's own thread, and written with its text to
    // NoSightDump\script_<part>.txt. It lets scene descriptions be written against the real dialogue.
    private static readonly Dictionary<string, (int Next, System.Text.StringBuilder Out)> Dumps = new();
    private static bool _dumping; private static IntPtr _mgr;
    private static void DumpScript(string file, IntPtr m, IHook<GetTextFn> hook)
    {
        if (_dumping) return;
        string dir = Path.Combine(Path.GetDirectoryName(typeof(GameText).Assembly.Location) ?? ".", "NoSightDump");
        string outFile = Path.Combine(dir, "script_" + Path.GetFileNameWithoutExtension(file) + ".txt");
        if (!Dumps.TryGetValue(file, out var d))
        {
            if (File.Exists(outFile) || Describe.AllKeys.Count == 0) { Dumps[file] = (int.MaxValue, new()); return; }
            d = (0, new System.Text.StringBuilder()); Dumps[file] = d;
        }
        if (d.Next >= Describe.AllKeys.Count) return;
        _dumping = true;
        try
        {
            var seen = new HashSet<string>();
            int end = Math.Min(Describe.AllKeys.Count, d.Next + 40);
            for (int i = d.Next; i < end; i++)
            {
                string k = Describe.AllKeys[i];
                IntPtr kp = Marshal.StringToCoTaskMemUTF8(k);
                try
                {
                    IntPtr r = hook.OriginalFunction(m, kp);
                    string t = r == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(r) ?? "";
                    d.Out.Append(k).Append('\t').Append(t.Replace("\n", "\\n")).Append('\n');
                }
                finally { Marshal.FreeCoTaskMem(kp); }
            }
            d = (end, d.Out); Dumps[file] = d;
            if (end >= Describe.AllKeys.Count)
            {
                Directory.CreateDirectory(dir); File.WriteAllText(outFile, d.Out.ToString());
                Logger.Info("Text", $"script dump: {end} keys written to {outFile}");
            }
        }
        catch (Exception e) { Logger.Error("Text", "script dump failed: " + e.Message); Dumps[file] = (int.MaxValue, d.Out); }
        finally { _dumping = false; }
    }

    // Called every 250 ms from the watch thread. Speaks text whose key was not asked for in the last second,
    // so text the game asks for every frame is spoken once, when it starts being asked for.
    public static void Pump()
    {
        long now = Environment.TickCount64;
        var batch = new List<string>();
        string? mail = null;
        var freshKeys = new List<string>();
        while (Seen.TryDequeue(out var s))
        {
            bool fresh = !LastAsked.TryGetValue(s.Key, out long last) || now - last > 1000;
            if (fresh) freshKeys.Add(s.Key);
            LastAsked[s.Key] = now;
            if (!Known.TryGetValue(s.Key, out var old) || old != s.Text)
            {
                Known[s.Key] = s.Text;
                if (s.Key.StartsWith("bbs-", StringComparison.Ordinal) && s.Key.EndsWith("_3body", StringComparison.Ordinal)) BbsBodies[s.Key[..^6]] = Clean(s.Text);
                Logger.Info("Text", $"{s.Key} = {Escape(s.Text)}");
            }
            if (fresh) Logger.Info("Asked", s.Key);
            if (fresh && s.Key.StartsWith("bookmark_", StringComparison.Ordinal)) { _bookmarkKey = s.Key; _bookmarkAt = now; }
            if (fresh && s.Key.StartsWith("BM_ID_", StringComparison.Ordinal) && s.Key.EndsWith("_3outline", StringComparison.Ordinal))
            {
                _outlineKey = s.Key; _outlineAt = now;
                // The job last looked at in full is the one taken: its subject and summary name the quest's target.
                string b = s.Key[..^9];
                QuestText = (Known.TryGetValue(b + "_1subject", out var subj) ? Clean(subj) + " " : "") + (Known.TryGetValue(s.Key, out var ol) ? Clean(ol.Replace("\\n", " ").Replace("\n", " ")) : "");
                Logger.Info("Text", "quest: " + QuestText);
            }
            if (s.Text.Length > 0) KeyOfText[s.Text] = s.Key;
            // A help line looked up afresh is the cursor moving: the main menu's "MHLP_MAIN_QUEST" goes with the item
            // "MIDX_MAIN_QUEST" (the list scrolls round, so its labels can't be followed), Awakening's
            // "..._HELP_2" with "..._NAME_2". Said at once, name first; its drawn lines are then not read again.
            if (fresh && s.Text.Length > 0)
            {
                string? said = null;
                if (s.Key.StartsWith("MHLP_MAIN_", StringComparison.Ordinal) && s.Key.IndexOf('_', 10) < 0)
                {
                    string item = s.Key == "MHLP_MAIN_KAKUSEI" ? "MIDX_MAIN_SPABILITY" : "MIDX_MAIN_" + s.Key[10..];
                    if (Known.TryGetValue(item, out var nm) && nm.Length > 0) said = Clean(nm) + ". " + Clean(s.Text);
                }
                else
                {
                    int h = s.Key.LastIndexOf("_HELP_", StringComparison.Ordinal);
                    if (h > 0 && Known.TryGetValue(s.Key[..h] + "_NAME_" + s.Key[(h + 6)..], out var nm2) && nm2.Length > 0) said = Clean(nm2) + ". " + Clean(s.Text);
                }
                if (said != null) { batch.Insert(0, said); Spoken[Clean(s.Text)] = now; Spoken[said] = now; }
            }
            // The forum's boards are pictures on its home page; the board's name ("Community Forum: News", keys
            // BU, BN, BR, BC...) is only looked up as it opens. Said then, so each link can be told apart.
            if (fresh && s.Key.Length <= 3 && s.Text.StartsWith("Community Forum", StringComparison.Ordinal)) batch.Add(Clean(s.Text));
            // A mail opened in the Mail Station: read it whole, sender, subject and message.
            if (fresh && s.Key.EndsWith("_3body", StringComparison.Ordinal) && !s.Key.StartsWith("bbs", StringComparison.Ordinal) && s.Text.Length > 0)
            {
                string pre = s.Key[..^6];
                Known.TryGetValue(pre + "_1sender", out var from); Known.TryGetValue(pre + "_2subject", out var subj);
                string body = Clean(s.Text.Replace("\n", " ").Replace("\n", " "));
                string all = (string.IsNullOrEmpty(from) ? "" : $"From {Clean(from)}. ") + (string.IsNullOrEmpty(subj) ? "" : $"{Clean(subj)}. ") + body;
                _mailBody = Norm(body); _mailAt = now;
                mail = all;
                Logger.Info("Mail", "opened: " + all);
            }
        }
        try { Describe.PumpMovies(); } catch (Exception e) { Logger.Error("Movie", e.Message); }
        if (freshKeys.Count > 0) { try { Describe.OnKeys(freshKeys, k => Known.TryGetValue(k, out var v) ? Clean(v) : null); } catch (Exception e) { Logger.Error("Describe", e.Message); } }
        // The Mail Station's cursor: "sender: subject" the moment it moves.
        while (Mail.Moved.TryDequeue(out var mv))
        {
            Known.TryGetValue(mv.SenderKey, out var from); Known.TryGetValue(mv.SubjectKey, out var subj);
            string line = (from == null ? "" : Clean(from) + ": ") + (subj == null ? "" : Clean(subj));
            if (line.Length == 0) continue;
            batch.Remove(line); batch.Insert(0, line); Spoken[line] = now;
            Logger.Info("Mail", "cursor on " + line);
        }
        // The Chaos Gate's Area panel (Chaos.cs): the Area under the cursor by name, then what the panel says about it
        // (its mission, which tells a dungeon's Beast Temple from a field, and how the monsters and items compare to
        // your level), then a bookmark's note. Read a moment after the move, once the panel has been drawn; those
        // lines aren't read again on their own.
        while (Chaos.Moved.TryDequeue(out var cm)) { _chaosName = cm.Name; _chaosAt = now; _chaosKind = cm.Kind; }
        if (_chaosName != null && now - _chaosAt >= 300)
        {
            // The panel's kind (0.9.45 log): 0 for fields (missions "Defeat the boss" and "Reach the temple with
            // Symbol Fragments"), 2 and 3 for dungeons ("Get the treasure in the Beast Temple"; 2 was the shrine-style
            // temple TheBlindOni warped to). 4 is a story Area or Lost Ground.
            string kindWord = _chaosKind switch { 0 => "field", 2 or 3 => "dungeon", _ => "" };
            var parts = new List<string> { kindWord.Length > 0 ? $"{_chaosName}, {kindWord}" : _chaosName };
            var drawn = DrawnNow;
            string? mission = null, mon = null, ite = null;
            foreach (var kv in Known)
            {
                string k = kv.Key;
                bool isMission = (k.StartsWith("MIDX_STAGE_MISSION_", StringComparison.Ordinal) || k.StartsWith("MIDX_STAGE_MISSON_", StringComparison.Ordinal)) && !k.EndsWith("_HINT", StringComparison.Ordinal);
                bool isMon = k.StartsWith("MHLP_CHAOS_AREA_INFO_MON_STR_", StringComparison.Ordinal), isIte = k.StartsWith("MHLP_CHAOS_AREA_INFO_ITE_STR_", StringComparison.Ordinal);
                if (!isMission && !isMon && !isIte) continue;
                string c = Clean(kv.Value);
                if (c.Length == 0 || !drawn.Contains(c)) continue;
                if (isMission) mission = c; else if (isMon) mon = c; else ite = c;
            }
            foreach (var x in new[] { mission, mon, ite }) if (x != null) { parts.Add(x); Spoken[x] = now; }
            if (_bookmarkKey != null && now - _bookmarkAt < 1500 && Known.TryGetValue(_bookmarkKey, out var note) && note.Length > 0)
            { string n = Clean(note.Replace("\n", " ").Replace("\n", " ")); parts.Add(n); Spoken[n] = now; _bookmarkKey = null; }
            string line = string.Join(". ", parts.Select(t => t.TrimEnd('.', '!', ' '))) + ".";
            Logger.Info("Chaos", $"read: {line} (kind {_chaosKind})");
            batch.Remove(line); batch.Insert(0, line); Spoken[_chaosName] = now;
            _chaosName = null;
        }
        // A message box got new text (the help line of the highlighted item): speak it first, cutting older speech.
        string? box = null; bool boxNamed = false;
        while (BoxText.TryDequeue(out var bt))
        {
            if (BoxLast.TryGetValue(bt.Box, out var prev) && prev == bt.Text) continue;
            BoxLast[bt.Box] = bt.Text;
            Logger.Info("Box", $"0x{bt.Box.ToInt64():X} " + (KeyOfText.TryGetValue(bt.Text, out var bk) ? bk + " = " : "") + Escape(bt.Text));
            var c = Clean(bt.Text); if (c.Length > 0) { box = c; boxNamed = false; }
            if (c.Length > 0 && bk != null && bk.StartsWith(ModeKey + "h", StringComparison.Ordinal)
                && Known.TryGetValue(ModeKey + bk[(ModeKey.Length + 1)..], out var modeName) && modeName.Length > 0)
            { box = Clean(modeName) + ". " + c; boxNamed = true; Spoken[c] = now; }
        }
        if (box != null) batch.Add(box);
        Choice.Poll();
        Menu.Poll();
        // Choice window: the line under the cursor, the moment it moves (spoken first, cutting older speech).
        bool choiceCut = false; string? newest = null;
        while (Choice.Say.TryDequeue(out var ch))
        {
            choiceCut |= ch.Cut;
            // Two moves in one pump: only the newest is said (No, then Yes was read "Yes", "No").
            if (ch.Cut) { if (newest != null) batch.Remove(newest); newest = ch.Text; batch.Remove(ch.Text); batch.Insert(0, ch.Text); } else if (!batch.Contains(ch.Text)) batch.Add(ch.Text);
        }
        string? boxSaid = box;
        // True when this pump's first line is a cursor's: that always cuts off older speech (see the end of Pump).
        bool cursorMoved = choiceCut || boxNamed;
        // Text drawn this pump, with its colour. A menu's highlighted item is drawn in its own colour:
        // when an item's colour changes, or an item appears, in a colour no other text on screen has,
        // that item is the highlight and is spoken first. Other newly shown text is spoken after it,
        // except that a moving highlight mutes short labels scrolling into view.
        string? bracket = null;
        int count = 0;
        var now2 = new Dictionary<string, int>();
        var appeared = new List<string>();
        var order = new List<string>();
        while (Drawn.TryDequeue(out var d))
        {
            count++;
            order.Add(Clean(d.Text));
            now2[d.Text] = d.Colour;
            bool app = !OnScreen.TryGetValue(d.Text, out long seen) || now - seen > 600;
            OnScreen[d.Text] = now;
            if (app && !appeared.Contains(d.Text)) appeared.Add(d.Text);
        }
        // Haseo's HP: the first number drawn after the HUD's "HP" label.
        for (int i = 0; i + 1 < order.Count; i++)
            if (order[i] == "HP" && int.TryParse(order[i + 1].Trim(), out int hpv)) { try { Combat.HpSeen(hpv, now); } catch { } break; }
        try { bracket = BracketRow(now, order); } catch { }
        // Community Forum: the list's rows are drawn in screen order. The game shows no highlight there, so the
        // thread list is kept for R2 + Down / R2 + Up instead: "3 of 6. Title, by writer. First post."
        {
            var bases = new List<string>();
            foreach (var t in now2.Keys)
                if (KeyOfText.TryGetValue(t, out var bk) && bk.StartsWith("bbs-", StringComparison.Ordinal))
                {
                    _bbsDrawnAt = now;
                    int us = bk.IndexOf('_', 4); if (us > 0) _bbsPrefix = bk[..us];
                    if (bk.EndsWith("_2title", StringComparison.Ordinal)) { string b = bk[..^7]; if (!bases.Contains(b)) bases.Add(b); }
                }
            if (bases.Count >= 2)
            {
                _forumAt = now;
                string sig = string.Join("|", bases);
                if (sig != _forumSig)
                {
                    _forumSig = sig;
                    var lines = new List<string>();
                    for (int i = 0; i < bases.Count; i++)
                    {
                        string b = bases[i];
                        string title = Known.TryGetValue(b + "_2title", out var tt) ? Clean(tt) : "";
                        string nick = Known.TryGetValue(b + "_1nickname", out var nn) ? Clean(nn) : "";
                        string body = BbsBodies.TryGetValue(b, out var bb) ? bb : "";
                        lines.Add($"{i + 1} of {bases.Count}. {title}{(nick.Length > 0 ? ", by " + nick : "")}. {body}");
                    }
                    lock (ForumLines) { ForumLines.Clear(); ForumLines.AddRange(lines); _forumIdx = -1; }
                    Logger.Info("Forum", $"list of {bases.Count}: " + string.Join("; ", lines.Select(l => l.Length > 60 ? l[..60] : l)));
                }
            }
        }
        // Greeting card recipients ("To"): the Mail Station's shorts at 0x1E8 to 0x1EE, logged; 0x1EA read as
        // the row under the cursor while the "To" list (keys profile000_1name...) is on screen.
        while (Mail.Greet.TryDequeue(out var gm))
        {
            Logger.Info("MailCursor", $"1E8={gm.A} 1EA={gm.B} 1EC={gm.C} 1EE={gm.D}");
            if (now - _toAt < 3000 && gm.B >= 0 && gm.B < 20 && Known.TryGetValue($"profile{gm.B:000}_1name", out var pn) && pn.Length > 0) batch.Insert(0, Clean(pn));
        }
        foreach (var t in now2.Keys) if (KeyOfText.TryGetValue(t, out var tk) && tk == "MC_GRT_MSG3") { _toAt = now; break; }
        // The forum's cursor (Forum.cs): the row's title and writer, from the board drawn on screen.
        while (Forum.Moved.TryDequeue(out var fm))
        {
            string pre = _bbsPrefix;
            string b = pre.Length > 0 ? $"{pre}_{fm.Post + 1:000}" : "";
            string title = b.Length > 0 && Known.TryGetValue(b + "_2title", out var tt) ? Clean(tt) : "";
            string nick = b.Length > 0 && Known.TryGetValue(b + "_1nickname", out var nn) ? Clean(nn) : "";
            Logger.Info("ForumCursor", $"row {fm.Row + 1} of {fm.Rows}, board {fm.Board}, post {fm.Post}: {b} = {title} / {nick}");
            if (title.Length > 0) { batch.Insert(0, title + (nick.Length > 0 ? ", by " + nick : "")); _bbsSaid[b] = now; }
        }
        var mute = new HashSet<string>();
        List<string> screenSay = new();
        if (order.Count > 0) { try { screenSay = Screens.Read(order, mute, now); } catch (Exception e) { Logger.Error("Screens", e.Message); } }
        // A shop's amount: the number and the total change with Up and Down, and numbers alone are never read.
        if (order.Count > 0)
        {
            var num = Screens.ValueAfter(order, "Number:");
            if (num != null)
            {
                var tot = Screens.ValueAfter(order, "Total:");
                string q = tot != null ? $"{num}, {tot} GP" : num;
                if (_qtyLast != null && q != _qtyLast) screenSay.Insert(0, q);
                _qtyLast = q;
            }
            else if (order.Contains("Please select the amount to buy.") == false && order.Contains("Please select the amount to sell.") == false) _qtyLast = null;
        }
        var colourUse = new Dictionary<int, int>();
        foreach (var c in now2.Values) { colourUse.TryGetValue(c, out int u); colourUse[c] = u + 1; }
        string? highlight = null;
        if (now2.Count >= 3)
            foreach (var kv in now2)
            {
                if (kv.Value == int.MinValue || colourUse[kv.Value] != 1) continue;
                bool changed = LastColour.TryGetValue(kv.Key, out int was) && was != kv.Value;
                bool fresh = appeared.Contains(kv.Key);
                // The same text only changing colour again (a pulsing speech bubble: "Way to go, Haseo!" after a
                // Rengeki was read 64 times in 0.9.15) is not a new highlight.
                if (!fresh && kv.Key == _lastHl) continue;
                if (KeyOfText.TryGetValue(kv.Key, out var mk0) && mk0.StartsWith("MIDX_MAIN_", StringComparison.Ordinal)) continue;   // said with its help line
                if (mk0 != null && IsModeName(mk0)) continue;   // so are New Game's modes
                if (mk0 != null && now - _partyAt < 1000 && PartyOwn(mk0)) continue;   // read by PartyCursor
                // A number alone in its own colour (Equipment's level column: "18", "3") is no cursor (0.9.38).
                if (!HasLetter(Clean(kv.Key)) && !kv.Key.StartsWith("<icon")) continue;
                // A line typing itself out in its own colour is a new text each time it grows, and each one cut off the
                // last. It isn't a cursor: it waits below, like other typed text, until it has stopped growing.
                if (fresh && _lastHl != null && now - _growAt < 1500 && !now2.ContainsKey(_lastHl) && Clean(_lastHl) is { Length: > 0 } was0
                    && Clean(kv.Key) is var grown && grown.Length > was0.Length && grown.StartsWith(was0, StringComparison.Ordinal)) { _growAt = now; continue; }
                if ((changed || fresh) && Clean(kv.Key).Length > 0) { highlight = kv.Key; break; }
            }
        // Skill Trigger: the four face-button icons, the chosen panel's white and the rest grey (909090).
        {
            var icons = new[] { "<iconTRIANGLE>", "<iconCIRCLE>", "<iconCROSS>", "<iconSQUARE>" };
            if (icons.All(i => now2.ContainsKey(i)) && icons.Count(i => (now2[i] & 0xFFFFFF) == 0x909090) == 3)
            {
                string on = icons.First(i => (now2[i] & 0xFFFFFF) != 0x909090);
                string btn = on switch { "<iconTRIANGLE>" => "Triangle", "<iconCIRCLE>" => "Circle", "<iconCROSS>" => "Cross", _ => "Square" };
                if (now - _panelAt > 4000) _panelSaid = "";
                if (btn != _panelSaid) _panelPending = btn;
                _panelAt = now;
            }
        }
        // A new highlight: text still waiting from the item before it (an address book entry's lines) is dropped,
        // so a quick scroll doesn't read the last person's profile after the next name (TheBlindOni: "address seems to
        // need to catch up to itself").
        if (highlight != null && highlight != _lastHl) foreach (var k in Pending.Keys.ToList()) if (now - Pending[k] > 150) { Pending.Remove(k); PendingSeq.Remove(k); }
        if (highlight != null) { _lastHl = highlight; _growAt = now; }
        foreach (var kv in now2) LastColour[kv.Key] = kv.Value;
        if (now2.Count > 0) { var set = new HashSet<string>(); foreach (var k in now2.Keys) set.Add(Clean(k)); DrawnNow = set; DrawnAt = now; }
        if (highlight != null)
        {
            Logger.Info("Highlight", (KeyOfText.TryGetValue(highlight, out var hk) ? hk + " = " : "") + Escape(highlight) + $" (colour {now2[highlight]:X6})");
            string hc = Clean(highlight);
            // In the Data Manager's Yes/No the answer not chosen is dimmed (65 65 65), so a dimmed No means Yes.
            if (KeyOfText.TryGetValue(highlight, out var hkey) && (hkey == "MIDX_CMN_NO" || hkey == "MIDX_CMN_YES") && Dim(now2[highlight]))
            {
                string other = hkey == "MIDX_CMN_NO" ? "MIDX_CMN_YES" : "MIDX_CMN_NO";
                hc = hkey == "MIDX_CMN_NO" ? "Yes" : "No";
                foreach (var t in now2.Keys) if (KeyOfText.TryGetValue(t, out var ok) && ok == other) { hc = Clean(t); break; }
            }
            // The Chaos Gate's town menu (To Town / Cancel, in Lumina Cloth with Warp Menu): there the choice not
            // under the cursor is the one dimmed (76 76 76), so a dimmed To Town or Cancel means the other (0.9.46:
            // the mod said Cancel while To Town was chosen, TheBlindOni).
            // Two- or three-way switches where the choice NOT under the cursor is the dimmed one (76 76 76): the
            // Chaos Gate's To Town / Cancel (0.9.46) and the item menus' Item / Equipment / Material tabs (0.9.58 read
            // "Equipment" while on Item). A dimmed highlight there means the bright one of its group.
            string[][] dimGroups = {
                new[] { "MIDX_CMN_CANCEL", "MIDX_CHAOS_TOWN", "MIDX_CHAOS_SEND" },
                new[] { "MHLP_CMN_CONSUMPTION_ITEM", "MHLP_CMN_EQUIP_ITEM", "MHLP_MAIN_CUSTOMIZE_MATERIAL_LIST", "MHLP_CMN_IMPORTANT_ITEM", "MHLP_CMN_KEY_ITEM" } };
            if (KeyOfText.TryGetValue(highlight, out var ckey) && Dim(now2[highlight]))
            {
                var grp = dimGroups.FirstOrDefault(g => g.Contains(ckey));
                if (grp != null)
                    foreach (var t in now2.Keys)
                        if (t != highlight && KeyOfText.TryGetValue(t, out var ok2) && grp.Contains(ok2) && ok2 != "MIDX_CHAOS_SEND" && !Dim(now2[t])) { hc = Clean(t); break; }
            }
            // Skill Trigger: the four face-button icons, the chosen panel's bright (FFFFFF) and the rest grey
            // (909090). Read "Triangle panel" and the skill set there (the panel whose name pulses, see TriggerSkill).
            if (highlight.StartsWith("<icon") && highlight.EndsWith(">") && highlight.IndexOf('<', 1) < 0
                && now2.Keys.Count(k => k is "<iconTRIANGLE>" or "<iconCIRCLE>" or "<iconCROSS>" or "<iconSQUARE>") >= 4)
            {
                string btn = highlight switch { "<iconTRIANGLE>" => "Triangle", "<iconCIRCLE>" => "Circle", "<iconCROSS>" => "Cross", "<iconSQUARE>" => "Square", _ => "" };
                hc = btn.Length > 0 ? $"{btn} panel{(_triggerSkill.Length > 0 ? ", " + _triggerSkill : ", empty")}" : hc;
            }
            // (party jobs get their member's name just before speaking, Screens.JobWithMember)
            // The item's name goes before its help line in the message box; a question goes before its Yes or No.
            int boxAt = box == null || hkey is "MIDX_CMN_YES" or "MIDX_CMN_NO" ? -1 : batch.IndexOf(box);
            if (!batch.Contains(hc)) { if (boxAt >= 0) batch.Insert(boxAt, hc); else batch.Add(hc); }
            cursorMoved = true;
        }
        foreach (var d in appeared)
        {
            Logger.Info("Shown", (KeyOfText.TryGetValue(d, out var k) ? k + " = " : "") + Escape(d) + (now2.TryGetValue(d, out int col) && col != int.MinValue ? $" (colour {col:X6})" : ""));
            // A story conversation starting (a MainScenario line): note who Haseo is talking to (Navigator.NoteTalk).
            if (KeyOfText.TryGetValue(d, out var talkKey) && talkKey.StartsWith("MainScenario", StringComparison.Ordinal)) { try { Navigator.NoteTalk(); } catch { } }
            if (d == highlight || (k != null && (IsModeName(k) || (now - _partyAt < 1000 && PartyOwn(k))))) continue;
            string clean = Clean(d);
            // A shop's help line follows its cursor: put the item's name in front ("itemName00022" goes with
            // "item_022_1name"), since only the help line changes as the cursor moves.
            if (KeyOfText.TryGetValue(d, out var ik))
            {
                string? nm = null;
                if (ik.StartsWith("itemName", StringComparison.Ordinal)) _itemAt = now;
                if (ik.StartsWith("itemName", StringComparison.Ordinal) && int.TryParse(ik.AsSpan(8), out int inum)
                    && Known.TryGetValue($"item_{inum:000}_1name", out var iname) && iname.Length > 0) nm = iname;
                // Equipment and skills the same way: "weapon001_3text" goes with "weapon001_2type" + "weapon001_1name"
                // ("Spin Gai Gu"), a skill's "TW11_2text" with "TW11_1name" (Customize, Skill Trigger, Equipment).
                else if (ik.EndsWith("_3text", StringComparison.Ordinal) && Known.TryGetValue(ik[..^6] + "_1name", out var n3) && n3.Length > 0)
                    nm = (Known.TryGetValue(ik[..^6] + "_2type", out var ty) && ty.Length > 0 ? ty + " " : "") + n3;
                else if (ik.EndsWith("_2text", StringComparison.Ordinal) && Known.TryGetValue(ik[..^6] + "_1name", out var n2) && n2.Length > 0) nm = n2;
                // The list draws an item with its element or status in front ("Fire Gai Gu", "Sleep Zhen") that the
                // item's own name ("Gai Gu") lacks: use the drawn row that ends with that name (0.9.58 said "Gai Gu").
                if (nm != null && ik.EndsWith("_3text", StringComparison.Ordinal) && Known.TryGetValue(ik[..^6] + "_1name", out var bn) && bn.Length > 0)
                {
                    string cb = Clean(bn);
                    var rows = now2.Keys.Select(Clean).Where(r => r.Length > cb.Length && r.EndsWith(" " + cb, StringComparison.Ordinal) && !r.Contains(':')).Distinct().ToList();
                    if (rows.Count == 1) nm = rows[0];
                }
                if (nm != null) clean = Clean(nm) + ". " + clean;
                // Forum lists: titles and names scroll by as the cursor moves; the post being shown is read with
                // its own title and writer instead (ForumHeaders below).
                if (ik.StartsWith("bbs-", StringComparison.Ordinal) && ik.EndsWith("_2title"))
                {
                    // The World's official forum list scrolls under a cursor that has no colour: one new title
                    // appearing on its own while the list is up is the row the cursor moved onto (0.9.39 log).
                    int newTitles = appeared.Count(a => KeyOfText.TryGetValue(a, out var ak) && ak.StartsWith("bbs-", StringComparison.Ordinal) && ak.EndsWith("_2title"));
                    if (newTitles == 1 && now - _forumListAt < 60000 && now - _forumListAt > 600)
                    {
                        string nick = KeyOfText.Where(kv => kv.Value == ik[..^7] + "_1nickname").Select(kv => kv.Key).FirstOrDefault() ?? "";
                        string row = Clean(d) + (nick.Length > 0 ? ", by " + Clean(nick) : "");
                        batch.Insert(0, row);
                    }
                    if (newTitles > 1 || now - _forumListAt > 60000) _forumListAt = now;
                    else _forumListAt = Math.Max(_forumListAt, now - 59000);
                    continue;
                }
                if (ik.StartsWith("bbs-", StringComparison.Ordinal) && ik.EndsWith("_1nickname")) continue;
            }
            // Bits of a button legend drawn on their own (": Show All", a lone button icon).
            if (clean.StartsWith(": ") || (d.StartsWith("<icon") && d.EndsWith(">") && d.IndexOf('<', 1) < 0)) continue;
            if (now - Mail.ActiveAt < 1000)
            {
                // Mail Station: the list's senders and subjects are read with its cursor, an open mail whole.
                if (KeyOfText.TryGetValue(d, out var mk) && (mk.EndsWith("_1sender") || mk.EndsWith("_2subject") || mk.StartsWith("MC_MAIL_MSG"))) continue;
                if (clean.StartsWith("Sender:") || clean.StartsWith("Subject:")) continue;
                if (now - _mailAt < 60000 && _mailBody.Contains(Norm(clean))) continue;
            }
            if (highlight != null && clean.Length < 30) continue;        // labels scrolling into a menu
            if (boxSaid != null && boxSaid.Contains(clean)) continue;    // already read as part of the message box
            if (now - Choice.RecentAt < 1500 && Choice.RecentLines.Contains(clean)) continue; // read by the choice window
            // Battle shouts don't talk over a question that just opened (Retry?, Continue?).
            if (now - Choice.RecentAt < 3000 && KeyOfText.TryGetValue(d, out var shoutKey) && (shoutKey.StartsWith("skillvoice") || shoutKey.StartsWith("SPCSpeechBubble") || shoutKey.StartsWith("playerSe") || shoutKey.StartsWith("spcbattle"))) continue;
            // Haseo's own thoughts name where to go next in colour: "(The magic item shop sold Asian Mango.)".
            // A Platform's "Commence warp?" is the trip back to town (0.9.34: TheBlindOni took it after a dungeon warp
            // landed him beside a Platform, thinking it was the next warp).
            if (KeyOfText.TryGetValue(d, out var pk2) && pk2 == "MHLP_PLATFORM_SEND_SEL_TITEL") clean = "Commence warp? This Platform goes back to town.";
            // The current task's title names the place ("Go to the Arena Counter", "Go see Sakura"): aim there too.
            if (KeyOfText.TryGetValue(d, out var tk) && tk.StartsWith("EM", StringComparison.Ordinal) && tk.EndsWith("_1title", StringComparison.Ordinal)
                && appeared.Count(a => KeyOfText.TryGetValue(a, out var ak) && ak.EndsWith("_1title", StringComparison.Ordinal)) <= 2)   // not the Memora's list of every task
            {
                string rest = clean.StartsWith("Go to the ") ? clean[10..] : clean.StartsWith("Go to ") ? clean[6..] : clean.StartsWith("Go see ") ? clean[7..] : clean.StartsWith("Report to ") ? clean[10..] : "";
                if (rest.Length >= 3)
                {
                    var hw = new List<string> { rest };
                    // Lumina Cloth's Arena Counter keepers are named "Reception".
                    if (rest.Contains("Arena", StringComparison.OrdinalIgnoreCase)) hw.Add("Reception");
                    Navigator.Hint(hw);
                }
            }
            if ((clean.StartsWith("(") && d.Contains("<color76E1FF>")) || (d.Contains("@HOME") && KeyOfText.TryGetValue(d, out var hk2) && hk2.StartsWith("MainScenario"))) Navigator.Hint(HintWords(d));
            if (mute.Contains(clean)) continue;                          // read as part of a whole screen (Screens.cs)
            // The field HUD's HP and SP labels redraw after every talk or menu: read on request (R2 + Select) instead.
            if (KeyOfText.TryGetValue(d, out var hk) && (hk == "UI00543" || hk == "UI00023")) continue;
            // Every town's name is fetched when one loads (MHLP_CMN_TOWN_NAME_2 "Warring City Lumina Cloth" in Mac Anu);
            // the town you're in is read from its own title.
            if (hk != null && hk.StartsWith("MHLP_CMN_TOWN_NAME_", StringComparison.Ordinal)) continue;
            if (!HasLetter(clean)) continue;                             // numbers only (HP, damage, timers)
            if (LooksLikeKey(clean)) continue;                           // a text with no translation: its key's name
            if (KeyOfText.TryGetValue(d, out var pk) && pk.StartsWith("profile", StringComparison.Ordinal) && pk.EndsWith("_1name") && now - _toAt < 3000) continue;   // the "To" list: read with its cursor
            if (d.Contains('\uFFFD') || d.Any(ch => ch >= '\u3000' && ch <= '\u9FFF')) continue;   // untranslated Japanese (Skill Trigger's panel legend)
            if (KeyOfText.TryGetValue(d, out var mk1) && mk1.StartsWith("MIDX_MAIN_", StringComparison.Ordinal)) continue;   // main menu labels scrolling round
            if (clean.Length < 45) { var val = Screens.ValueAfter(order, clean); if (val != null && !mute.Contains("/")) clean = clean + " " + val; }
            if (clean.Length < 2) continue;                              // single letters of a line drawn one by one
            // Help lines that follow a cursor (desktop icons: "Launch Mail Station. <iconOK>: Confirm ...") are read
            // at once, cutting off the one before, and their button legend only when it is new in the last minute.
            if (d.Contains("<icon") && KeyOfText.ContainsKey(d) && clean.Length < 200)
            {
                string head = clean, legend = "";
                int dot = clean.IndexOf(". ", StringComparison.Ordinal);
                if (dot > 0 && clean.IndexOf("button", dot, StringComparison.Ordinal) > 0) { head = clean[..(dot + 1)]; legend = clean[(dot + 2)..]; }
                if (legend.Length > 0 && (!_legendAt.TryGetValue(legend, out long la) || now - la > 60000)) { _legendAt[legend] = now; head = clean; }
                // A line that is only a button legend ("Triangle button : Show All") is read once a minute.
                if (dot < 0 && clean.Contains("button")) { if (_legendAt.TryGetValue(clean, out long lb) && now - lb < 60000) continue; _legendAt[clean] = now; }
                batch.Insert(0, head); Spoken[clean] = now;
                continue;
            }
            if (clean.Length > 0 && !Pending.ContainsKey(clean)) { Pending[clean] = now; PendingSeq[clean] = ++_seq; }
        }
        // Text that types itself out letter by letter is drawn again each frame a little longer. A piece of text
        // waits until it has stopped growing (nothing longer that starts with it for 0.4 s) before it is read,
        // and nothing is read that only repeats, or is the start of, text read in the last 10 seconds. Counters
        // that only change their digits ("57256164 / 64332711 MB") are read once per 5 seconds.
        var late = new List<string>();
        // In the order the pieces appeared (a dictionary's own order isn't kept once entries are removed, and 0.9.0
        // read the Area Result bottom to top).
        foreach (var key in Pending.Keys.OrderBy(k => PendingSeq.TryGetValue(k, out long q) ? q : 0).ToList())
        {
            long since = Pending[key];
            bool grew = false;
            foreach (var other in Pending.Keys) if (other.Length > key.Length && other.StartsWith(key, StringComparison.Ordinal)) { grew = true; break; }
            if (grew) { Pending.Remove(key); PendingSeq.Remove(key); continue; }
            if (now - since < 400) continue;
            Pending.Remove(key); PendingSeq.Remove(key);
            if (batch.Contains(key)) continue;
            bool old = false;
            foreach (var r in Spoken) if (now - r.Value < 10000 && (r.Key.StartsWith(key, StringComparison.Ordinal) || (key.Length >= 15 && r.Key.Contains(key, StringComparison.Ordinal)))) { old = true; break; }
            string shape = DigitShape(key);
            if (!old && shape != key && SpokenShape.TryGetValue(shape, out long st) && now - st < 5000) old = true;
            if (old) continue;
            late.Add(key);
        }
        if (count > 0 && now - _lastCountLog > 5000) { _lastCountLog = now; Logger.Info("Draw", $"{count} text draws in the last pump"); }
        // Yes/No question: read the highlighted answer when it changes.
        if (now - _yesNoSeen > 500) _yesNoSpoken = -1;
        else if (_yesNoSel != _yesNoSpoken)
        {
            int sel = _yesNoSel; bool first = _yesNoSpoken == -1; _yesNoSpoken = sel;
            string y = SafeText(_yesText, "Yes"), n = SafeText(_noText, "No");
            // 0.0.7 took byte 1 as Yes; TheBlindOni found the options confirmation reversed, so byte 1 is No.
            Logger.Info("YesNo", $"highlight byte {sel}, so {(sel != 0 ? n : y)}");
            string said = sel != 0 ? n : y;
            if (first) batch.Add(said); else { batch.Insert(0, said); cursorMoved = true; }
        }
        if (count > 0 && now - _lastCountLog > 5000) { _lastCountLog = now; Logger.Info("Draw", $"{count} text draws in the last pump"); }
        if (bracket != null && !batch.Contains(bracket)) { batch.Insert(0, bracket); cursorMoved = true; }
        if (MemberSay != null) { batch.Insert(0, MemberSay); MemberSay = null; cursorMoved = true; }
        if (PartySay != null) { batch.Insert(0, PartySay); PartySay = null; cursorMoved = true; }
        if (_panelPending != null)
        {
            string ps = $"{_panelPending} panel";   // its skill is read by the help line that follows
            cursorMoved = true;
            batch.Insert(0, ps); _panelSaid = _panelPending; _panelPending = null; Logger.Info("Trigger", ps);
        }
        if (mail != null) { batch.Remove(mail); batch.Insert(0, mail); }
        for (int i = 0; i < batch.Count; i++) batch[i] = Screens.JobWithMember(batch[i]);
        for (int i = 0; i < late.Count; i++) late[i] = Screens.JobWithMember(late[i]);
        // A quest's Summary runs over pages (the "1/2" in its corner) and only the first page is drawn: read the
        // whole summary from the game's own text instead of the drawn page (0.9.58: "Assist me in my research of
        // the Black Sleipnir. 1 of 2" and the rest was never read, TheBlindOni).
        if (_outlineKey != null && now - _outlineAt < 2000 && Known.TryGetValue(_outlineKey, out var outline) && outline.Length > 0)
        {
            string full = Clean(System.Text.RegularExpressions.Regex.Replace(outline.Replace("\\n", " ").Replace("\n", " ").Replace("\r", " "), @"\s+", " ")).Trim();
            string Strip(string t) => System.Text.RegularExpressions.Regex.Replace(t, @"\s*\d+ of \d+$", "").Trim();
            bool Part(string t) { string st = Strip(t); return st.Length == 0 ? System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d+ of \d+$") : full.Contains(st, StringComparison.Ordinal); }
            foreach (var lst in new[] { late, batch })
            {
                int at = lst.FindIndex(Part);
                if (at < 0) continue;
                lst.RemoveAll(Part);
                lst.Insert(Math.Min(at, lst.Count), full);
                Spoken[full] = now;
                Logger.Info("Text", $"quest summary read whole: {full}");
                _outlineKey = null;
                break;
            }
        }
        foreach (var t in screenSay) { Logger.Info("Screens", t); if (!batch.Contains(t)) batch.Add(t); }
        // A cursor's line always cuts older speech. When it only names the item, the next text is that item's help line,
        // drawn a moment later: it is queued behind the name, which it used to cut off. Any other first line cuts.
        bool helpOfNamed = !cursorMoved && now - _namedAt < 1500;
        if (batch.Count > 0) _namedAt = cursorMoved && !boxNamed && batch.Count == 1 ? now : 0;
        for (int i = 0; i < batch.Count; i++)
        {
            bool cutOld = i == 0 && !helpOfNamed;
            if (cutOld) _cutAt = now;
            Program.Say(batch[i], cutOld);
            Spoken[batch[i]] = now; SpokenShape[DigitShape(batch[i])] = now;
        }
        late.RemoveAll(t => batch.Contains(t));
        bool forum = ForumHeaders(late, now);
        // A page of short lines (Status: "P-ATK: 9", "Fire: 2") is read whole; only prose (news, help) is paged.
        bool prose = late.Count > 0 && late.Average(t => t.Length) >= 28;
        // A page of "label: value" lines (Status: "P-ATK: 9", "Job: Adept Rogue") is read whole, as before 0.9.30.
        bool statPage = late.Count > 8 && late.Count(t => t.Contains(':')) * 2 >= late.Count;
        // A short list shown with its instruction ("Please select the material to add."): the instruction only;
        // the cursor's own line (help text) says the rest as it moves.
        if (!statPage && late.Count >= 4 && late.Count <= 8 && late.Any(t => t.StartsWith("Please select", StringComparison.Ordinal)))
        {
            var ins = late.First(t => t.StartsWith("Please select", StringComparison.Ordinal));
            lock (ReviewLines) { ReviewLines.Clear(); ReviewLines.AddRange(late); _reviewAt = -1; }
            foreach (var t in late) { Spoken[t] = now; SpokenShape[DigitShape(t)] = now; }
            late.Clear(); late.Add(ins);
        }
        if (late.Count > 8 && !forum && !statPage && (batch.Count > 0 || !prose))
        {
            // A whole list appeared at once (the main menu's Memora titles, a menu's every label, a status page):
            // not read out. The highlight or help line says where the cursor is; the list waits for R2 + Down.
            // (TheBlindOni: Triangle in the field read "a random list of nonsense", 0.9.29 queued 60 Memora titles.)
            lock (ReviewLines) { ReviewLines.Clear(); ReviewLines.AddRange(late); _reviewAt = -1; }
            if (batch.Count == 0) Program.Say(late[0], Pad.PressedAt > _lateAt);
            Logger.Info("Text", $"list of {late.Count} lines kept for R2 + Down, {(batch.Count == 0 ? "first read" : "none read")}");
            foreach (var t in late) { Spoken[t] = now; SpokenShape[DigitShape(t)] = now; }
            late.Clear();
        }
        if (late.Count > 8 && !forum && prose)
        {
            // A whole page appeared at once (news, forum posts, help pages): read its first line only and keep the
            // page for Select + Down / Select + Up, one line at a time.
            lock (ReviewLines) { ReviewLines.Clear(); ReviewLines.AddRange(late); _reviewAt = 0; }
            Program.Say(late[0], false);
            Logger.Info("Text", $"page of {late.Count} lines: first read, the rest with R2 + Down");
            foreach (var t in late) { Spoken[t] = now; SpokenShape[DigitShape(t)] = now; }
        }
        else
        {
            // The first new line cuts off the last one when a button was pressed since: pressing Confirm through
            // a conversation or moving in a menu shouldn't leave old lines reading on (0.9.8 queued them all).
            // The main menu's corner (name, LV, Money, GP, Party's Chim) redraws every time it reopens: once a minute.
            late.RemoveAll(t => (t.StartsWith("Money:") || t.StartsWith("Party's Chim:") || t.StartsWith("LV ") || t is "GP" or "Chim")
                                && _cornerAt.TryGetValue(t, out long ca) && now - ca < 60000);
            foreach (var t in late) if (t.StartsWith("Money:") || t.StartsWith("Party's Chim:") || t.StartsWith("LV ") || t is "GP" or "Chim") _cornerAt[t] = now;
            bool cut = Pad.PressedAt > _lateAt && Pad.PressedAt > _cutAt && batch.Count == 0;
            if (cut && late.Count > 0) _cutAt = now;
            foreach (var t in late) { Program.Say(t, cut); cut = false; Spoken[t] = now; SpokenShape[DigitShape(t)] = now; }
            if (late.Count > 0) _lateAt = now;
            if (late.Count > 0) lock (ReviewLines)
            {
                ReviewLines.AddRange(late);
                if (ReviewLines.Count > 60) ReviewLines.RemoveRange(0, ReviewLines.Count - 60);
                _reviewAt = ReviewLines.Count - 1;
            }
        }
        if (Spoken.Count > 400) { var keep = new Dictionary<string, long>(); foreach (var kv in Spoken) if (now - kv.Value < 10000) keep[kv.Key] = kv.Value; Spoken.Clear(); foreach (var kv in keep) Spoken[kv.Key] = kv.Value; }
        if (SpokenShape.Count > 400) SpokenShape.Clear();
    }

    private static readonly Dictionary<string, long> Pending = new(), Spoken = new(), SpokenShape = new(), PendingSeq = new();
    private static long _seq;
    private static readonly List<string> ReviewLines = new();
    private static int _reviewAt;
    private static long _forumListAt;
    private static readonly Dictionary<string, long> _cornerAt = new();

    // Menus with a bracket cursor: the current row's value is drawn between "[" and "]" in their own colour
    // (Game Options). The row is the label drawn at the brackets' height furthest left; read as
    // "label, value" when the row or its value changes.
    // Using an item in battle: after picking the item, the party's names are drawn with the one to use it on at
    // full brightness and the others dimmed (alpha 0x66 against 0xFF, 0.9.37 log, Health Drink). Read the
    // name when it changes, while an item's help line was shown in the last 10 s.
    private static long _itemAt; private static string _memberSaid = ""; private static long _memberAt;
    public static string? MemberSay;
    private static void MemberPick(List<(string Text, float X, float Y, int Colour)> all, long now)
    {
        if (now - _itemAt > 10000) { _memberSaid = ""; return; }
        var tally = new Dictionary<string, (int Bright, int Dim)>();
        foreach (var p in all)
        {
            if (!KeyOfText.TryGetValue(p.Text, out var k) || !k.StartsWith("spcName_", StringComparison.Ordinal)) continue;
            uint a = (uint)p.Colour >> 24;
            tally.TryGetValue(p.Text, out var c);
            tally[p.Text] = a >= 0xF0 ? (c.Bright + 1, c.Dim) : a < 0xA0 ? (c.Bright, c.Dim + 1) : c;
        }
        if (tally.Count < 2 || !tally.Values.Any(v => v.Dim > 0)) { if (now - _memberAt > 3000) _memberSaid = ""; return; }
        var ranked = tally.OrderByDescending(kv => (float)kv.Value.Bright / Math.Max(1, kv.Value.Bright + kv.Value.Dim)).ToList();
        float r0 = (float)ranked[0].Value.Bright / Math.Max(1, ranked[0].Value.Bright + ranked[0].Value.Dim);
        float r1 = (float)ranked[1].Value.Bright / Math.Max(1, ranked[1].Value.Bright + ranked[1].Value.Dim);
        if (r0 < 0.6f || r1 > 0.4f) return;
        _memberAt = now;
        string name = Clean(ranked[0].Key);
        if (name == _memberSaid) return;
        _memberSaid = name; MemberSay = "on " + name;
        Logger.Info("Member", $"item for {name} ({string.Join(", ", tally.Select(kv => $"{Clean(kv.Key)} {kv.Value.Bright}/{kv.Value.Dim}"))})");
    }

    // The Skill Trigger's chosen panel: its skill name is drawn white, pulsing (alpha 0x40 to 0xC0), the other
    // panels grey (909090 at alpha 0x80). 0.9.38 log, Skill Trigger: TW11 (Gale Blade) pulsed on Triangle.
    private static string _triggerSkill = "", _panelSaid = ""; private static string? _panelPending; private static long _panelAt;
    private static void TriggerSkill(List<(string Text, float X, float Y, int Colour)> all)
    {
        bool grey = all.Any(p => (p.Colour & 0xFFFFFF) == 0x909090 && ((uint)p.Colour >> 24) == 0x80);
        if (!grey) return;
        var pulse = all.LastOrDefault(p => (p.Colour & 0xFFFFFF) == 0xFFFFFF && ((uint)p.Colour >> 24) is >= 0x30 and <= 0xE0 and not 0x66 and not 0xCC
                                            && HasLetter(Clean(p.Text)) && all.Any(q => q.Text == p.Text && (q.Colour & 0xFFFFFF) == 0x909090) == false);
        _triggerSkill = pulse.Text != null ? Clean(pulse.Text) : "";
    }

    // Party: the member under the cursor is drawn again, twice, in the details panel beside the list, so it is
    // the member name drawn most often (0.9.40 log: Atoli at 92,38 and 140,28 besides her list row).
    // Haseo (spcName_000, the HUD) doesn't count.
    public static string PartyMember = "", PartyStatus = "";
    // The details box draws the name of the member under the cursor at height 38, above the job; the list's own rows
    // are at 28, 53 and so on (0.9.69 log: it matched every one of seven moves, with two members in the list, where
    // counting how often a name is drawn needs three). Said at once, with job and status, as the cursor moves.
    private static void PartyCursor(List<(string Text, float X, float Y, int Colour)> all, List<string> order, long now)
    {
        if (!order.Any(t => t.Contains("Join/Leave", StringComparison.Ordinal))) { if (now - _partyAt > 1000) _partySaid = ""; return; }
        _partyAt = now;
        string raw = "", job = "";
        foreach (var p in all)
        {
            if (!KeyOfText.TryGetValue(p.Text, out var k)) continue;
            if (k.StartsWith("spcName_", StringComparison.Ordinal) && MathF.Abs(p.Y - 38f) < 1f) { raw = p.Text; job = ""; }
            else if (k.StartsWith("jobName_", StringComparison.Ordinal)) job = Clean(p.Text);
        }
        if (raw.Length == 0 || job.Length == 0) return;   // caught between two frames: the next pump has both
        PartyMember = Clean(raw);
        // The colour of its row in the list: 76E1FF in the party, 767676 can't come now, white free to invite
        // (0.9.40 log: Kuhn, Silabus, Gaspard and Piros grey; Pi blue after joining). The last row drawn counts.
        int row = all.Where(p => p.Text == raw && MathF.Abs(p.Y - 38f) >= 1f && p.X >= 100f).Select(p => p.Colour & 0xFFFFFF).LastOrDefault(-1);
        PartyStatus = row switch { 0x76E1FF => "in your party", 0x767676 => "not available", 0xFFFFFF => "available", _ => "" };
        string line = $"{PartyMember}, {job}" + (PartyStatus.Length > 0 ? ", " + PartyStatus : "");
        if (line == _partySaid) return;
        _partySaid = line; PartySay = line;
        Logger.Info("Party", $"cursor on {line}; drawn: {string.Join(" | ", order.TakeLast(40))}");
    }
    private static string _partySaid = ""; private static string? PartySay; private static long _partyAt;

    private static string? BracketRow(long now, List<string> order)
    {
        var all = new List<(string Text, float X, float Y, int Colour)>();
        while (Placed.TryDequeue(out var p)) all.Add(p);
        try { MemberPick(all, now); } catch { }
        try { TriggerSkill(all); } catch { }
        try { PartyCursor(all, order, now); } catch { }
        var idx = new List<int>();
        for (int i = 0; i < all.Count; i++) if (all[i].Text == "[") idx.Add(i);
        if (idx.Count == 0) { if (all.Count > 0 && now - _bracketAt > 3000) _bracketSaid = ""; return null; }
        if (idx.Count >= 2) all = all.GetRange(idx[^2] + 1, all.Count - idx[^2] - 1);
        var o = all.Last(p => p.Text == "[");
        // The value: what is drawn between "[" and "]" (draw order).
        int ob = order.LastIndexOf("[");
        if (ob < 0) return null;
        var valParts = new List<string>();
        for (int i = ob + 1; i < order.Count && order[i] != "]" && valParts.Count < 4; i++) if (order[i].Length > 0) valParts.Add(order[i]);
        string value = string.Join(" ", valParts);
        // The row: Game Options' labels are drawn without a position, its values with one. The rows are the
        // value column's heights, top to bottom; the bracket's row number picks the label of that number
        // (the labels after the menu's title, in draw order).
        var placedTexts = new HashSet<string>(all.Select(p => Clean(p.Text)));
        var ys = all.Where(p => p.Text != "[" && p.Text != "]" && MathF.Abs(p.X - o.X) < 250).Select(p => MathF.Round(p.Y / 4) * 4).Distinct().OrderBy(y => y).ToList();
        int row = ys.Count == 0 ? -1 : ys.Select((y, i) => (MathF.Abs(y - o.Y), i)).Min().Item2;
        var labels = order.Where(t => t.Length > 2 && t.Length < 40 && t != "[" && t != "]" && !placedTexts.Contains(t) && !t.EndsWith(".")).Distinct().ToList();
        string label = row >= 0 && row + 1 < labels.Count ? labels[row + 1] : "";
        string said = label.Length > 0 ? (value.Length > 0 ? $"{label}, {value}" : label) : value;
        if (said.Length == 0) return null;
        _bracketAt = now;
        if (said == _bracketSaid) return null;
        bool first = _bracketSaid.Length == 0;
        _bracketSaid = said;
        Logger.Info("Bracket", $"row at y {o.Y:0}: {said}{(first ? " (first)" : "")}");
        return said;
    }

    // Select + Down / Select + Up: the next or previous line of the last page, or of recent screen text.
    private static string? _outlineKey; private static long _outlineAt;
    public static string QuestText = "";
    private static string? _chaosName, _bookmarkKey; private static long _chaosAt, _bookmarkAt; private static int _chaosKind;
    private static readonly List<string> ForumLines = new(); private static int _forumIdx = -1; private static long _forumAt; private static string _forumSig = "";
    public static void Review(int dir)
    {
        string? t = null; bool edge = false;
        if (Environment.TickCount64 - _forumAt < 5000)
        {
            lock (ForumLines)
            {
                if (ForumLines.Count > 0)
                {
                    int i = _forumIdx + dir;
                    if (i < 0) { i = 0; edge = true; }
                    if (i >= ForumLines.Count) { i = ForumLines.Count - 1; edge = true; }
                    _forumIdx = i; t = ForumLines[i];
                }
            }
            if (t != null) { if (edge) Navigator.EdgeCue(); Program.Say(t, true); return; }
        }
        lock (ReviewLines)
        {
            if (ReviewLines.Count == 0) { Program.Say("nothing to read", true); return; }
            int i = _reviewAt + dir;
            if (i < 0) { i = 0; edge = true; }
            if (i >= ReviewLines.Count) { i = ReviewLines.Count - 1; edge = true; }
            _reviewAt = i; t = ReviewLines[i];
        }
        if (edge) Navigator.EdgeCue();   // a soft tick at the first or last line, instead of words
        Program.Say(t, true);
    }
    private static string DigitShape(string t) { var sb = new System.Text.StringBuilder(t.Length); foreach (char c in t) sb.Append(char.IsDigit(c) ? '#' : c); return sb.ToString(); }

    // Removes markup the game puts in text. The exact codes are still being learned from the log.
    public static string CleanText(string t) => Clean(t);
    private static bool HasLetter(string t) { foreach (char c in t) if (char.IsLetter(c)) return true; return false; }
    private static bool Dim(int c) { int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF; return c != int.MinValue && r < 0xA0 && g < 0xA0 && b < 0xA0 && Math.Abs(r - g) < 16 && Math.Abs(g - b) < 16; }

    private static long _namedAt, _growAt, _lateAt, _cutAt;   // when lines that waited were last read; when screen text last cut older speech
    // New Game's modes: the help line under the cursor "title_newgame_h004" belongs to the item "title_newgame_004".
    // The colours can't tell: the chosen mode is drawn black (000000) and the other grey (666666), and the highlight
    // took the grey one, so Normal Game and Cheat Mode were read the wrong way round.
    private const string ModeKey = "title_newgame_";
    private static bool PartyOwn(string key) => key.StartsWith("spcName_", StringComparison.Ordinal) || key.StartsWith("jobName_", StringComparison.Ordinal) || key == "MHLP_CMN_EXP_PRINT2";
    private static bool IsModeName(string key) => key.Length == ModeKey.Length + 3 && key.StartsWith(ModeKey, StringComparison.Ordinal) && char.IsDigit(key[ModeKey.Length]);
    // Community Forum posts are drawn as loose lines. The post they belong to (its key "bbs-..._3body") gives its
    // title ("_2title") and writer ("_1nickname"), said before the post's first line. Returns true if any
    // line was a forum post: posts are read whole, not paged.
    private static readonly Dictionary<string, long> _bbsSaid = new();
    private static readonly Dictionary<string, string> BbsBodies = new();
    private static long _toAt;
    private static long _bbsDrawnAt; private static string _bbsPrefix = "";
    private static bool ForumHeaders(List<string> late, long now)
    {
        if (now - _forumAt > 5000 && now - _bbsDrawnAt > 5000) return false;
        bool any = false; string? lastBase = null;
        for (int i = 0; i < late.Count; i++)
        {
            string l = late[i]; if (l.Length < 12) continue;
            string? b = null;
            foreach (var kv in BbsBodies) if (kv.Value.Contains(l, StringComparison.Ordinal)) { b = kv.Key; break; }
            if (b == null) continue;
            any = true;
            if (b == lastBase) continue;
            lastBase = b;
            if (_bbsSaid.TryGetValue(b, out long at) && now - at < 20000) continue;
            _bbsSaid[b] = now;
            string title = Known.TryGetValue(b + "_2title", out var tt) ? Clean(tt) : "";
            string nick = Known.TryGetValue(b + "_1nickname", out var nn) ? Clean(nn) : "";
            if (title.Length == 0 && nick.Length == 0) continue;
            late.Insert(i, title + (nick.Length > 0 ? ", by " + nick : "") + "."); i++;
        }
        return any;
    }
    private static string? _lastHl;
    private static string? _qtyLast;
    private static readonly System.Text.RegularExpressions.Regex Coloured = new(@"<color76E1FF>(.*?)<color", System.Text.RegularExpressions.RegexOptions.Singleline);
    private static List<string> HintWords(string d)
    {
        var w = Coloured.Matches(d).Select(m => m.Groups[1].Value.Trim()).Where(x => x.Length >= 4).ToList();
        // "I should check out Canard's @HOME": the guild's name is coloured, the door is just "@HOME".
        if (d.Contains("@HOME")) w.Add("@HOME");
        return w;
    }
    // "SPCDialogue00036", "MHLP_SAVE_SHOP_SLOT1": the game drew a key it has no text for.
    private static readonly System.Text.RegularExpressions.Regex KeyName = new(@"^(?:[A-Z][A-Z0-9]*_[A-Z0-9_]+|[A-Z][A-Za-z]+\d{3,})$");
    private static bool LooksLikeKey(string s) => s.Length > 6 && KeyName.IsMatch(s);
    // The game's own markup, from its text parser (the same in the title and all volumes; names are case sensitive):
    // <colorRRGGBB> or 8 digits (ended by the next colour, there is no closing tag), <iconNAME>, <posxN>, <ruby BASE|READING>,
    // <KON>, <KOFF>, <colbegin>, <colend> and three colour names. Any other "<" or ">" is text and is kept.
    private const string TagText = @"<(?:color[0-9A-Fa-f]{0,8}|icon([A-Za-z0-9_]{1,12})|posx[0-9]{1,5}|colbegin|colend|KON|KOFF|RED|BLUE|BLACK|/ruby|ruby ([^<>|]*)\|[^<>]*)>";
    private static readonly System.Text.RegularExpressions.Regex Tag = new(TagText, System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex TagHere = new(@"\G" + TagText, System.Text.RegularExpressions.RegexOptions.Compiled);
    // "<<iconETC5>>": a status icon after its own name ("Cure an ally's Sleep<<iconETC5>>"): dropped whole.
    private static readonly System.Text.RegularExpressions.Regex StatusIcon = new(@"<<icon[A-Za-z0-9_]{1,12}>>?", System.Text.RegularExpressions.RegexOptions.Compiled);
    // A tag cut off at the end. Typed() no longer makes these; kept as a safety net for other routes.
    private static readonly System.Text.RegularExpressions.Regex CutTag = new(@"<{1,2}(?:col(?:or?[0-9A-Fa-f]{0,8})?|col(?:b(?:e(?:g(?:in?)?)?)?|e(?:nd?)?)|ico(?:n[A-Za-z0-9_]{0,12})?|pos(?:x[0-9]{0,5})?|rub(?:y(?: [^<>]*)?)?|/ruby?)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    // What a line typing itself out shows so far. The plain text draw's length counts visible letters: its parser steps
    // over tags and line breaks without counting them. Read as a byte length, it cut "Hello <colorEFFF83>there" inside
    // the tag, and the colour code was spoken.
    private static string Typed(string s, int visible)
    {
        int i = 0;
        while (i < s.Length && visible > 0)
        {
            if (s[i] == '<') { var m = TagHere.Match(s, i); if (m.Success) { i += m.Length; continue; } }
            if (s[i] != '\n' && s[i] != '\r') visible--;
            i++;
        }
        return i >= s.Length ? s : s[..i];
    }

    private static string Clean(string t)
    {
        if (t.Contains('<'))
        {
            t = StatusIcon.Replace(CutTag.Replace(t, ""), "");
            t = Tag.Replace(t, m => m.Groups[1].Success ? " " + IconName(m.Groups[1].Value) + " " : m.Groups[2].Value);
        }
        var sb = new System.Text.StringBuilder(t.Length);
        foreach (char c in t) sb.Append(c < ' ' ? ' ' : c);
        return string.Join(" ", sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string SafeText(IntPtr p, string fallback)
    {
        try { var t = p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p); return string.IsNullOrEmpty(t) ? fallback : Clean(t); } catch { return fallback; }
    }

    private static string IconName(string icon) => PadNames.B(IconWord(icon));
    private static string IconWord(string icon) => icon.ToUpperInvariant() switch
    {
        "OK" => "Confirm button", "CANCEL" => "Cancel button", "SQUARE" => "Square button", "TRIANGLE" => "Triangle button",
        _ => icon + " button"
    };

    private static string Escape(string t)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in t) sb.Append(c < ' ' || c > '~' ? $"\\u{(int)c:X4}" : c.ToString());
        return sb.ToString();
    }

    private static unsafe void InstallDraw(string file, IntPtr moduleBase)
    {
        long addr = Find(moduleBase, DrawPattern);
        if (addr == 0) { Logger.Info("Text", $"text draw not found in {file}"); return; }
        Logger.Info("Text", $"text draw in {file} at 0x{addr:X} (offset 0x{addr - moduleBase.ToInt64():X})");
        IHook<MeasureFn>? hook = null;
        MeasureFn detour = (t, m) =>
        {
            try { if (t != IntPtr.Zero) { var s = Marshal.PtrToStringUTF8(t); if (!string.IsNullOrEmpty(s) && s.Length < 2000) Drawn.Enqueue((s, CurrentColour())); } } catch { }
            return hook!.OriginalFunction(t, m);
        };
        hook = Program.Hooks!.CreateHook(detour, addr).Activate();
        Keep.Add(detour); Keep.Add(hook);
        long a2 = Find(moduleBase, Draw2Pattern);
        Logger.Info("Text", $"plain text draw in {file}: {(a2 == 0 ? "not found" : $"offset 0x{a2 - moduleBase.ToInt64():X}")}");
        if (a2 == 0) return;
        IHook<Draw2Fn>? h2 = null;
        Draw2Fn d2 = (f, a, t, n) =>
        {
            try
            {
                if (t != IntPtr.Zero)
                {
                    string? s = Marshal.PtrToStringUTF8(t);
                    if (n > 0 && s != null) s = Typed(s, n);   // n counts letters on screen, not bytes
                    if (!string.IsNullOrEmpty(s) && s.Length < 2000)
                        Drawn.Enqueue((s, f == IntPtr.Zero ? int.MinValue : (*(int*)f & 0xFFFFFF)));
                    if (!string.IsNullOrEmpty(s) && s.Length < 80 && f != IntPtr.Zero && ((long)f & 3) == 0 && Placed.Count < 4000)
                        Placed.Enqueue((s, *(float*)((byte*)f + 0x18), *(float*)((byte*)f + 0x1C), *(int*)f));   // full ARGB: alpha marks a picked member
                }
            }
            catch { }
            return h2!.OriginalFunction(f, a, t, n);
        };
        h2 = Program.Hooks!.CreateHook(d2, a2).Activate();
        Keep.Add(d2); Keep.Add(h2);
    }

    private static unsafe int CurrentColour()
    {
        if (_fontGlobal == IntPtr.Zero) return int.MinValue;
        long ctx = *(long*)_fontGlobal;
        if (ctx < 0x10000 || (ctx & 7) != 0) return int.MinValue;
        return *(int*)ctx & 0xFFFFFF; // RGB only: 0.3.2 also used transparency, and fading items then looked like highlights
    }

    // Finds the global that holds the font state: the most common "mov reg, [rip+x]" shortly before
    // "and eax, 0xFFFFFF" followed by "xor [reg], eax" (title: 0x787518, vol1: 0xF7D108).
    private static unsafe void FindFontGlobal(string file, IntPtr moduleBase)
    {
        _fontGlobal = IntPtr.Zero;
        byte* b = (byte*)moduleBase; int pe = *(int*)(b + 0x3C);
        short numSec = *(short*)(b + pe + 6); int optSize = *(short*)(b + pe + 0x14);
        byte* sec = b + pe + 0x18 + optSize;
        var count = new Dictionary<long, int>();
        for (int si = 0; si < numSec; si++, sec += 40)
        {
            if ((*(uint*)(sec + 36) & 0x20000000) == 0) continue;
            byte* p = b + *(int*)(sec + 12); int n = *(int*)(sec + 8) - 16;
            for (int i = 120; i < n; i++)
            {
                if (p[i] != 0x25 || p[i + 1] != 0xFF || p[i + 2] != 0xFF || p[i + 3] != 0xFF || p[i + 4] != 0x00) continue;
                int k = i + 5; if (p[k] == 0x41) k++;
                if (p[k] != 0x31 || p[k + 1] > 0x07) continue;
                long last = 0;
                for (int j = i - 120; j < i - 6; j++)
                    if ((p[j] == 0x48 || p[j] == 0x4C) && p[j + 1] == 0x8B && (p[j + 2] & 0xC7) == 0x05)
                        last = (long)(p + j + 7) + *(int*)(p + j + 3);
                if (last != 0) { count.TryGetValue(last, out int c); count[last] = c + 1; }
            }
        }
        long best = 0; int bestN = 0;
        foreach (var kv in count) if (kv.Value > bestN) { best = kv.Key; bestN = kv.Value; }
        if (bestN >= 3) { _fontGlobal = (IntPtr)best; Logger.Info("Text", $"font colour state in {file} at offset 0x{best - moduleBase.ToInt64():X} ({bestN} places set it)"); }
        else Logger.Info("Text", $"font colour state not found in {file}");
    }

    private static void InstallBox(string file, IntPtr moduleBase)
    {
        long addr = Find(moduleBase, BoxPattern);
        if (addr == 0) { Logger.Info("Text", $"message box not found in {file}"); return; }
        Logger.Info("Text", $"message box in {file} at 0x{addr:X} (offset 0x{addr - moduleBase.ToInt64():X})");
        IHook<BoxSetTextFn>? hook = null;
        BoxSetTextFn detour = (b, t, m) =>
        {
            try { BoxText.Enqueue((b, t == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(t) ?? "")); } catch { }
            hook!.OriginalFunction(b, t, m);
        };
        hook = Program.Hooks!.CreateHook(detour, addr).Activate();
        Keep.Add(detour); Keep.Add(hook);
    }

    private static void InstallYesNo(string file, IntPtr moduleBase)
    {
        long addr = Find(moduleBase, YesNoPattern);
        if (addr == 0) { Logger.Info("Text", $"yes/no question not found in {file}"); return; }
        Logger.Info("Text", $"yes/no question in {file} at 0x{addr:X} (offset 0x{addr - moduleBase.ToInt64():X})");
        IHook<YesNoFn>? hook = null;
        YesNoFn detour = (a1, a2, a3, a4, a5, a6, a7, a8, y, n, lit) =>
        {
            // Adjust Display draws this box with no answers in it; there is nothing to choose, so nothing to read.
            if (y != IntPtr.Zero && n != IntPtr.Zero) { _yesText = y; _noText = n; _yesNoSel = lit; _yesNoSeen = Environment.TickCount64; }
            hook!.OriginalFunction(a1, a2, a3, a4, a5, a6, a7, a8, y, n, lit);
        };
        hook = Program.Hooks!.CreateHook(detour, addr).Activate();
        Keep.Add(detour); Keep.Add(hook);
    }

    public static long FindIn(IntPtr moduleBase, short[] pattern) => Find(moduleBase, pattern);

    private static unsafe long Find(IntPtr moduleBase, short[] Pattern)
    {
        byte* b = (byte*)moduleBase;
        int pe = *(int*)(b + 0x3C);
        int size = *(int*)(b + pe + 0x50); // SizeOfImage
        short numSec = *(short*)(b + pe + 6);
        int optSize = *(short*)(b + pe + 0x14);
        byte* sec = b + pe + 0x18 + optSize;
        for (int s = 0; s < numSec; s++, sec += 40)
        {
            uint chars = *(uint*)(sec + 36);
            if ((chars & 0x20000000) == 0) continue; // executable sections only
            int va = *(int*)(sec + 12), vs = *(int*)(sec + 8);
            if (va + vs > size) continue;
            byte* p = b + va; int n = vs - Pattern.Length;
            for (int i = 0; i < n; i++)
            {
                int j = 0;
                for (; j < Pattern.Length; j++) if (Pattern[j] >= 0 && p[i + j] != (byte)Pattern[j]) break;
                if (j == Pattern.Length) return (long)(p + i);
            }
        }
        return 0;
    }
}
