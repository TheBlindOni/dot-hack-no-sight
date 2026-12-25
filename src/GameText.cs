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
    // battle panels) draw without measuring first, so 0.4.x never saw their text.
    private static readonly short[] Draw2Pattern = {
        0x4C,0x8B,0xDC,0x55,0x41,0x56,0x49,0x8D,0xAB,0x08,0xFE,0xFF,0xFF,0x48,0x81,0xEC,0xE8,0x02,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,
        0x48,0x33,0xC4,0x48,0x89,0x85,0xA0,0x01,0x00,0x00,0x48,0x8B,0x05,-1,-1,-1,-1,0x4C,0x8B,0xF1 };
    [Function(CallingConventions.Microsoft)]
    public delegate long Draw2Fn(IntPtr font, IntPtr arg, IntPtr text, int length);
    private static readonly ConcurrentQueue<string> Drawn = new();

    // ccMessageBox::SetText(this, text, measureNow). Help lines for the item under the cursor go through here.
    // 40 53 48 83 EC 40 48 89 51 78 4C 8B D2 48 8B D9 45 84 C0 0F 84
    private static readonly short[] BoxPattern = { 0x40,0x53,0x48,0x83,0xEC,0x40,0x48,0x89,0x51,0x78,0x4C,0x8B,0xD2,0x48,0x8B,0xD9,0x45,0x84,0xC0,0x0F,0x84 };
    [Function(CallingConventions.Microsoft)]
    public delegate void BoxSetTextFn(IntPtr box, IntPtr text, int measure);
    private static readonly ConcurrentQueue<(IntPtr Box, string Text)> BoxText = new();

    // Yes/No question draw (title and Terminal Disc). Stack args 9 and 10 are the Yes and No texts,
    // arg 11 is a byte that says which answer is chosen: 0 Yes, 1 No.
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
        // A message box got new text (the help line of the item under the cursor): speak it first, cutting older speech.
        string? box = null, boxAgain = null, boxKey = null; bool boxNamed = false;
        while (BoxText.TryDequeue(out var bt))
        {
            // The same text put there again isn't news, but it still describes an item the cursor has just moved to.
            if (BoxLast.TryGetValue(bt.Box, out var prev) && prev == bt.Text) { var same = NoLegend(Clean(bt.Text), now); if (same.Length > 0) boxAgain = same; continue; }
            boxAgain = null; boxKey = null;
            BoxLast[bt.Box] = bt.Text;
            Logger.Info("Box", $"0x{bt.Box.ToInt64():X} " + (KeyOfText.TryGetValue(bt.Text, out var bk) ? bk + " = " : "") + Escape(bt.Text));
            var c = NoLegend(Clean(bt.Text), now); if (c.Length > 0) { box = c; boxKey = bk; boxNamed = false; }
            if (c.Length > 0 && bk != null && bk.StartsWith(ModeKey + "h", StringComparison.Ordinal)
                && Known.TryGetValue(ModeKey + bk[(ModeKey.Length + 1)..], out var modeName) && modeName.Length > 0)
            { box = Clean(modeName) + ". " + c; boxNamed = true; Spoken[c] = now; }
        }
        if (box != null) { if (!batch.Any(b => b.EndsWith(box, StringComparison.Ordinal))) batch.Add(box); Dialogue.Tell(box, now); }
        Choice.Poll();
        Menu.Poll();
        // The item under the cursor, from the menu's own object (Focus.cs, Choice.cs, Menu.cs). Put into words below, once
        // this pump's help line is known. Two moves in one pump: only the newest is said.
        var (moved, opened) = Focus.Take();
        if (_waiting != null && now - _waiting.When > 600) _waiting = null;
        if (moved == null && opened.Count == 0 && _waiting != null) { if (_waiting.Moved) moved = _waiting; else opened.Add(_waiting); }
        _waiting = null;
        if (moved != null || opened.Count > 0) _focusAt = now;
        if (moved != null && moved.Kind != "member") _movedAt = now;   // another member's page is new text, not labels moving past
        // A wheel menu sets its help before its cursor is ready (0.1 to 0.2 s): the help waits for the item it belongs to.
        if (moved == null && opened.Count == 0)
        {
            if (box != null && boxKey != null && (boxKey.StartsWith("MHLP_MAIN_", StringComparison.Ordinal) || boxKey.StartsWith("MHLP_CHAOS_", StringComparison.Ordinal)))
            {
                _heldLine = batch.FirstOrDefault(b => b.EndsWith(box, StringComparison.Ordinal)) ?? box; _heldBox = box; _heldAt = now;
                batch.RemoveAll(b => b.EndsWith(_heldBox, StringComparison.Ordinal)); box = null;
            }
            else if (_heldBox != null && now - _heldAt >= 350) { batch.Add(_heldLine); _heldBox = null; }
        }
        else { if (_heldBox != null && now - _heldAt < 1000) box ??= _heldBox; _heldBox = null; }
        // The save files' question is set on the help bar a moment after the list opens.
        if (box == null && moved == null && opened.Find(o => o.AsksFirst) is { } ask && now - ask.When < 500) { opened.Remove(ask); _waiting = ask; }
        string? boxSaid = box;
        if (moved is not { Kind: "party" }) box ??= boxAgain;   // the party's one help line, set again at every move
        // Conversation pages (Dialogue.cs), before anything else that came with them, such as an answer to choose.
        while (Dialogue.Pages.TryDequeue(out var page)) SayPage(page, now);
        Pages.Pump(now);
        while (Pages.Muted.TryDequeue(out var row)) Dialogue.Tell(row, now);
        // A message over a menu that has just opened: the menu is said when the message is closed.
        if (Pages.MessageOpen) foreach (var o in opened.Where(o => o.Kind == "menu" && o.Owner != 0).ToList()) { Pages.Hold(o, now); opened.Remove(o); }
        // Saving and loading messages. Those that go by on their own ("Progress data is being saved.") are said only if they stay.
        while (Focus.Notices.TryDequeue(out var note))
        {
            string text = Clean(note.Text); _passing = null;
            Dialogue.Tell(text, now); Logger.Info("Notice", (note.Waits ? "" : "passing: ") + text);
            if (note.Waits) SayNotice(text, now); else { _passing = text; _passingAt = now; }
        }
        if (opened.Any(o => o.Kind == "yesno") || now - Focus.NoticeAt > 500) _passing = null;
        if (_passing != null && now - _passingAt >= 700) { SayNotice(_passing, now); _passing = null; }
        // True when this pump's first line is a cursor's: that always cuts off older speech (see the end of Pump).
        bool cursorMoved = moved != null || boxNamed;
        if (_newPage) { _newPage = false; OnScreen.Clear(); Pending.Clear(); PendingSeq.Clear(); Spoken.Clear(); SpokenShape.Clear(); }
        int count = 0;
        var now2 = new HashSet<string>();
        var appeared = new List<string>();
        var order = new List<string>();
        while (Drawn.TryDequeue(out var d))
        {
            count++;
            order.Add(Clean(d));
            now2.Add(d);
            bool app = !OnScreen.TryGetValue(d, out long seen) || now - seen > 600;
            OnScreen[d] = now;
            if (app && !appeared.Contains(d)) appeared.Add(d);
        }
        // Haseo's HP: the first number drawn after the HUD's "HP" label.
        for (int i = 0; i + 1 < order.Count; i++)
            if (order[i] == "HP" && int.TryParse(order[i + 1].Trim(), out int hpv)) { try { Combat.HpSeen(hpv, now); } catch { } break; }
        // Community Forum: the list's rows are drawn in screen order. The
        // thread list is kept for R2 + Down / R2 + Up instead: "3 of 6. Title, by writer. First post."
        {
            var bases = new List<string>();
            foreach (var t in now2)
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
        foreach (var t in now2) if (KeyOfText.TryGetValue(t, out var tk) && tk == "MC_GRT_MSG3") { _toAt = now; break; }
        // The forum's cursor (Forum.cs): the row's title and writer, from the board drawn on screen.
        // A board just opened hasn't drawn its texts yet, so its first title is tried again for a moment.
        while (Forum.Moved.TryDequeue(out var moved1)) { _threadWait = moved1; _threadAt = now; }
        if (_threadWait is { } fm && now - _threadAt < 1500)
        {
            string pre = _bbsPrefix;
            string b = pre.Length > 0 ? $"{pre}_{fm.Post + 1:000}" : "";
            string title = b.Length > 0 && Known.TryGetValue(b + "_2title", out var tt) ? Clean(tt) : "";
            string nick = b.Length > 0 && Known.TryGetValue(b + "_1nickname", out var nn) ? Clean(nn) : "";
            if (title.Length > 0 || _threadLog != fm) Logger.Info("ForumCursor", $"row {fm.Row + 1} of {fm.Rows}, board {fm.Board}, post {fm.Post}: {b} = {title} / {nick}");
            _threadLog = fm;
            if (title.Length > 0) { batch.Insert(0, title + (nick.Length > 0 ? ", by " + nick : "") + (fm.Rows > 1 ? $", {fm.Row + 1} of {fm.Rows}" : "")); _bbsSaid[b] = now; _threadWait = null; cursorMoved = true; }
        }
        var mute = new HashSet<string>();
        List<string> screenSay = new();
        if (order.Count > 0) { try { screenSay = Screens.Read(order, mute, now); } catch (Exception e) { Logger.Error("Screens", e.Message); } }
        // A shop's amount: the number and the total change with Up and Down, and numbers alone are never read.
        if (order.Count > 0)
        {
            var num = Screens.ValueAfter(order, "Number:");
            if (Focus.ReadsAmounts) { }   // read from the amount itself (Focus.Amount)
            else if (num != null)
            {
                var tot = Screens.ValueAfter(order, "Total:");
                string q = tot != null ? $"{num}, {tot} GP" : num;
                if (_qtyLast != null && q != _qtyLast) screenSay.Insert(0, q);
                _qtyLast = q;
            }
            else if (order.Contains("Please select the amount to buy.") == false && order.Contains("Please select the amount to sell.") == false) _qtyLast = null;
        }
        // A move: text still waiting from the item before it (an address book entry's lines) is dropped, so a quick scroll
        // doesn't read the last person's profile after the next name (TheBlindOni: "address seems to need to catch up").
        if (moved != null) foreach (var k in Pending.Keys.ToList()) if (now - Pending[k] > 150) { Pending.Remove(k); PendingSeq.Remove(k); }
        if (now2.Count > 0) { var set = new HashSet<string>(); foreach (var k in now2) set.Add(Clean(k)); DrawnNow = set; DrawnAt = now; }
        var legends = new List<string>(); var chatter = new List<string>();
        foreach (var d in appeared)
        {
            Logger.Info("Shown", (KeyOfText.TryGetValue(d, out var k) ? k + " = " : "") + Escape(d));
            // A story conversation starting (a MainScenario line): note who Haseo is talking to (Navigator.NoteTalk).
            if (KeyOfText.TryGetValue(d, out var talkKey) && talkKey.StartsWith("MainScenario", StringComparison.Ordinal)) { try { Navigator.NoteTalk(); } catch { } }
            if (k != null && (IsModeName(k) || (now - Focus.PartyAt < 1000 && PartyOwn(k)))) continue;   // read with the cursor
            string clean = Clean(d);
            if (k != null && Focus.Volume1 && Stray(k, opened)) continue;
            // The title's load screen: its rows and headings, read with the cursor.
            if (now - Focus.LoadAt < 1500 && (clean == "LV" || SaveRow.IsMatch(clean) || (k != null && (k is "MTITLE_DATALOAD" or "MHLP_SAVE_SHOP_LV" or "MHLP_NODATA"
                || k.StartsWith("saveload_", StringComparison.Ordinal) || k.StartsWith("MHLP_EVID_", StringComparison.Ordinal) || k.StartsWith("MHLP_VOL_", StringComparison.Ordinal))))) continue;
            // What passers-by say: after everything else, not over a conversation, and the same line once in a minute.
            if (k != null && k.StartsWith("PCSpeechBubble", StringComparison.Ordinal))
            {
                if (now - _pageAt > 6000 && !(_chatterAt.TryGetValue(clean, out long ca) && now - ca < 60000)) { _chatterAt[clean] = now; chatter.Add(clean); }
                continue;
            }
            // A shopkeeper's words when their menu opens ("Would you like to save your adventure?"): said before the first item.
            if (k != null && k.StartsWith("NPCDialogue", StringComparison.Ordinal) && opened.Find(o => o.Kind == "menu" && o.Context.Length == 0) is { } shop) { shop.Context = clean; continue; }
            if (Choice.IsQuestion(clean) || Menu.IsItem(clean)) continue;                   // said with the cursor, or not on screen
            if (now - Focus.WheelAt < 2000 && Focus.WheelLabels.Contains(clean)) continue;
            // The save files' rows, read with the cursor, and what the saving message is measured with.
            if (Menu.SavesShown && (SaveRow.IsMatch(clean) || k is "MHLP_NODATA" || (k != null && k.StartsWith("MHLP_EVID_", StringComparison.Ordinal)))) continue;
            if (now - Focus.NoticeAt < 3000 && ((k != null && (k.StartsWith("MHLP_SAVE_NOW_", StringComparison.Ordinal) || k.StartsWith("MHLP_EVID_", StringComparison.Ordinal))) || SaveRow.IsMatch(clean)
                || (Known.TryGetValue("MIDX_CMN_YES", out var yw) && Known.TryGetValue("MIDX_CMN_NO", out var nw) && clean == Clean(yw) + "/" + Clean(nw)))) continue;
            // The Chaos Gate's panel, read from the panel itself.
            if (now - Chaos.ActiveAt < 1500 && k != null && (k.StartsWith("WORD_TYPE_", StringComparison.Ordinal) || k.StartsWith("MIDX_STAGE_MISS", StringComparison.Ordinal) || k.StartsWith("MHLP_CHAOS_AREA_INFO_", StringComparison.Ordinal) || k == "MHLP_CMN_LV")) continue;
            // A shop's help line follows its cursor: put the item's name in front ("itemName00022" goes with
            // "item_022_1name"), since only the help line changes as the cursor moves.
            if (KeyOfText.TryGetValue(d, out var ik))
            {
                string? nm = null;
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
                    var rows = now2.Select(Clean).Where(r => r.Length > cb.Length && r.EndsWith(" " + cb, StringComparison.Ordinal) && !r.Contains(':')).Distinct().ToList();
                    if (rows.Count == 1) nm = rows[0];
                }
                if (nm != null && Dialogue.WasTold(clean, now)) { if (now - _focusAt < 1500) continue; batch.Remove(clean); }   // the help bar's text, already with its item
                if (nm != null) { clean = Clean(nm) + ". " + clean; if (now - _focusAt < 1500 && !clean.Contains("button")) { batch.Add(clean); continue; } }   // the cursor's help line: no wait
                // Forum lists: the title under the cursor comes from the board itself (Forum.cs). The post being shown is read with
                // its own title and writer instead (ForumHeaders below).
                if (ik.StartsWith("bbs-", StringComparison.Ordinal) && ik.EndsWith("_2title")) continue;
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
            if (now - _movedAt < 600 && clean.Length < 30) continue;        // labels scrolling into a menu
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
            if (Dialogue.WasTold(clean, now)) continue;                  // a conversation page or the help bar, read as it was set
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
                string head = NoLegend(clean, now);
                if (head.Length == 0) continue;
                Spoken[clean] = now;
                if (OnlyButtons.IsMatch(head)) { legends.Add(head); continue; }   // which buttons do what: last
                batch.Insert(0, head);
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
            if (old || Dialogue.WasTold(key, now) || Choice.IsQuestion(key) || (now - Focus.WheelAt < 2000 && Focus.WheelLabels.Contains(key))) continue;
            late.Add(key);
        }
        if (count > 0 && now - _lastCountLog > 5000) { _lastCountLog = now; Logger.Info("Draw", $"{count} text draws in the last pump"); }
        // Yes/No question drawn by the title's options: the game passes which answer is chosen. The other questions are
        // a menu object (Focus.SelectBox).
        if (now - _yesNoSeen > 500 || now - Focus.SelectBoxAt < 500) _yesNoSpoken = -1;
        else if (_yesNoSel != _yesNoSpoken)
        {
            int sel = _yesNoSel; bool first = _yesNoSpoken == -1; _yesNoSpoken = sel;
            // 0.0.7 took byte 1 as Yes; TheBlindOni found the options confirmation reversed, so byte 1 is No.
            var yn = new FocusLine { Kind = "yesno", Name = SafeText(sel != 0 ? _noText : _yesText, sel != 0 ? "No" : "Yes"), At = sel != 0 ? 2 : 1, Of = 2, Moved = !first };
            if (first) opened.Add(yn); else { moved = yn; cursorMoved = true; }
        }
        if (count > 0 && now - _lastCountLog > 5000) { _lastCountLog = now; Logger.Info("Draw", $"{count} text draws in the last pump"); }
        // The cursor's line in one piece: "name, value. help. 2 of 6".
        // A menu that has just opened cuts off what came before it, but not another part of the same screen.
        bool openSaid = false;
        _total = order.LastIndexOf("Total:") is >= 0 and var ti ? Screens.ValueAfter(order.GetRange(ti, order.Count - ti), "Total:") : null;
        foreach (var o in opened) { var t = Phrase(o, batch, box, now); if (t != null && !batch.Contains(t)) { batch.Add(t); openSaid = true; } }
        if (moved != null) { var t = Phrase(moved, batch, box, now); cursorMoved = t != null; if (t != null) { batch.Remove(t); batch.Insert(0, t); } }
        if (mail != null) { batch.Remove(mail); batch.Insert(0, mail); }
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
        bool helpOfNamed = !cursorMoved && (openSaid ? now - _openedAt < 700 && Pad.PressedAt <= _openedAt : now - _namedAt < 1500);
        if (openSaid) _openedAt = now;
        if (batch.Count > 0) _namedAt = cursorMoved && !boxNamed && batch.Count == 1 ? now : 0;
        for (int i = 0; i < batch.Count; i++)
        {
            // Help or a message that comes without a button being pressed waits for what is being said.
            // A question's first answer waits for the line that asks it; moving to another answer doesn't.
            bool cutOld = i == 0 && !helpOfNamed && (cursorMoved || openSaid || batch[i] != box || now - Pad.PressedAt < 5000) && (cursorMoved || _pageAt == 0 || _pageAt < Pad.PressedAt || now - _pageAt > 15000);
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
            // not read out. The cursor's line says where the cursor is; the list waits for R2 + Down.
            // (TheBlindOni: Triangle in the field read "a random list of nonsense", 0.9.29 queued 60 Memora titles.)
            lock (ReviewLines) { ReviewLines.Clear(); ReviewLines.AddRange(late); _reviewAt = -1; }
            if (batch.Count == 0 && now - _focusAt > 1500) Program.Say(late[0], Pad.PressedAt > _lateAt);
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
            // Its amounts are said with their unit, and not between the lines of a conversation.
            for (int i = 0; i < late.Count; i++) if (late[i].StartsWith("Money:") && late.Contains("GP")) late[i] += " GP";
            if (late.Any(t => t.StartsWith("Money:") || t.StartsWith("Party's Chim:"))) late.RemoveAll(t => t is "GP" or "Chim" || (now - _pageAt < 3000 && (t.StartsWith("Money:") || t.StartsWith("Party's Chim:"))));
            // The main menu's corner (name, LV, Money, GP, Party's Chim) redraws every time it reopens: once a minute.
            late.RemoveAll(t => (t.StartsWith("Money:") || t.StartsWith("Party's Chim:") || t.StartsWith("LV ") || t is "GP" or "Chim")
                                && _cornerAt.TryGetValue(t, out long ca) && now - ca < 60000);
            foreach (var t in late) if (t.StartsWith("Money:") || t.StartsWith("Party's Chim:") || t.StartsWith("LV ") || t is "GP" or "Chim") _cornerAt[t] = now;
            // In Volume 1's main menu the numbers beside "LV" are HP: the status key says everyone's health and the level.
            if (Focus.Volume1) late.RemoveAll(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^LV \d+$"));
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
        foreach (var t in legends.Concat(chatter)) { Program.Say(t, false); Spoken[t] = now; }
        if (Spoken.Count > 400) { var keep = new Dictionary<string, long>(); foreach (var kv in Spoken) if (now - kv.Value < 10000) keep[kv.Key] = kv.Value; Spoken.Clear(); foreach (var kv in keep) Spoken[kv.Key] = kv.Value; }
        if (SpokenShape.Count > 400) SpokenShape.Clear();
    }

    // A message of the save screen: an alert, so it cuts off older speech.
    private static void SayNotice(string text, long now) { Program.Say(text, true); Spoken[text] = now; _cutAt = _lateAt = now; }
    private static string? _passing, _heldBox; private static string _heldLine = ""; private static long _passingAt, _heldAt;
    private static readonly Dictionary<string, long> _chatterAt = new();
    private static readonly System.Text.RegularExpressions.Regex SaveRow = new(@"^(?=.*[\d-])(?:LV )?[\d\-,/: ]+$|^LV [\d-]");
    private static readonly System.Text.RegularExpressions.Regex OnlyButtons = new(@"^\w+(?: \w+)? button ?:");
    private static readonly Dictionary<string, long> Pending = new(), Spoken = new(), SpokenShape = new(), PendingSeq = new();
    private static long _seq;
    private static readonly List<string> ReviewLines = new();
    private static int _reviewAt;
    private static (int Board, int Post, int Row, int Rows)? _threadWait, _threadLog; private static long _threadAt;
    private static readonly Dictionary<string, long> _cornerAt = new();

    // Puts a cursor position into words: context, name, value, then the help line and the place, in one call so that no
    // part can cut off another. The help line is one of this pump's lines, which is taken out of the batch. Returns null
    // when there is nothing to say, or not yet (an item known only by its help line, before that line has come).
    private static FocusLine? _waiting; private static long _focusAt, _movedAt;
    private static string? Phrase(FocusLine l, List<string> batch, string? box, long now)
    {
        string Key(string? k) => k != null && Known.TryGetValue(k, out var v) ? Clean(v) : "";
        // A text that is no key can have been asked for all the same, and then has no words ("Trade", in the talk menu).
        string Said(string t) => Clean(Known.TryGetValue(t, out var v) && v.Length > 0 ? v : t);
        string name = l.NameKey != null ? Key(l.NameKey) : Said(l.Name), value = Said(l.Value), help = Said(l.Help), ctx = string.Join(", ", new[] { Key(l.ContextKey), Said(l.Context) }.Where(x => x.Length > 0));
        if (l.NameKey != null && name.Length == 0) { Logger.Info("Focus", $"no text for {l.NameKey}"); return null; }
        if (l.AsksFirst && box != null && ctx.Length == 0) { ctx = box; batch.Remove(box); box = null; }
        if (ctx.Length > 0) { batch.Remove(ctx); if (l.Kind is "choice" or "yesno" or "menu") Dialogue.Tell(ctx, now); }
        if (l.Kind == "amount" && _total != null) value = _total + " GP";
        if (help.Length > 0) batch.Remove(help);
        else if (l.Kind is not ("yesno" or "member" or "target" or "amount" or "word"))
        {
            // "Potion. Restores 150 HP." belongs to "Potion"; a message box's new text belongs to what the cursor is on.
            int at = -1;
            for (int i = 0; i < batch.Count && at < 0; i++)
            {
                int dot = batch[i].IndexOf(". ", StringComparison.Ordinal);
                string head = dot > 0 ? batch[i][..dot] : "";
                if (name.Length > 0 && head.Length > 0 && (head == name || head.EndsWith(" " + name, StringComparison.Ordinal) || name.EndsWith(" " + head, StringComparison.Ordinal)))
                { at = i; if (head.Length > name.Length) name = head; help = batch[i][(dot + 2)..]; }
                else if (l.NameFromHelp && dot > 0 && box == null) { at = i; help = batch[i]; }
            }
            if (at < 0 && box != null) { help = box; at = batch.IndexOf(box); }
            if (at >= 0) batch.RemoveAt(at);
            if (box != null && help.EndsWith(box, StringComparison.Ordinal)) batch.Remove(box);
            if (l.NameFromHelp && help.Length == 0)
            {
                if (now - l.When < 500) { _waiting = l; return null; }
                if (l.LateKey != null) name = Key(l.LateKey);
                if (name.Length == 0)
                {
                Logger.Info("Focus", $"no help line for {l.Kind} {l.At} of {l.Of}"); return null;
                }
            }
        }
        if (name.Length > 0) batch.Remove(name);
        if (help == name) help = "";
        string s = string.Join(", ", new[] { name, value }.Where(x => x.Length > 0));
        if (ctx.Length > 0) s = ctx + (s.Length == 0 ? "" : l.Kind == "target" || !char.IsLetterOrDigit(ctx[^1]) ? " " : ", ") + s;
        if (help.Length > 0) { s = (s.Length > 0 ? s + ". " : "") + help; Spoken[help] = now; }
        if (s.Length == 0) return null;
        if (l.At > 0 && l.Of > 1) s = s.TrimEnd('.') + (help.Length > 0 ? ". " : ", ") + $"{l.At} of {l.Of}";
        Logger.Info("Focus", $"{l.Kind}{(l.Moved ? "" : " opened")}: {s}");
        return s;
    }

    // One conversation page: "Speaker: line" in one call. A button pressed since the last page moved the conversation on, so
    // the old line is cut off. A page that comes by itself (a scene, companions talking) waits for the one before it.
    private static long _pageAt; private static string? _total;
    private static void SayPage(Dialogue.Page p, long now)
    {
        string Words(string t) => Known.TryGetValue(t, out var v) && v.Length > 0 ? v : LooksLikeKey(t) || t.Contains("Scenario") ? "" : t;
        string raw = Words(p.Line), line = Clean(raw), who = Clean(Words(p.Speaker));
        if (line.Length == 0 || !HasLetter(line) && !line.Contains("...")) { Logger.Info("Dialogue", $"no words for {p.Line}"); return; }   // left to the drawn text
        string said = HasLetter(who) || who.Contains('?') ? $"{who}: {line}" : line;
        bool cut = Pad.PressedAt > _pageAt && now - Pad.PressedAt < 5000;
        Logger.Info("Dialogue", $"style {p.Style}{(cut ? "" : " queued")}: {said}");
        Program.Say(said, cut);
        _pageAt = _lateAt = now; _pageText = said; if (cut) _cutAt = now;
        Dialogue.Tell(line, now); if (who.Length > 0) Dialogue.Tell(who, now);
        lock (ReviewLines) { ReviewLines.Add(said); if (ReviewLines.Count > 60) ReviewLines.RemoveRange(0, ReviewLines.Count - 60); _reviewAt = ReviewLines.Count - 1; }
        // Haseo's thoughts name where to go next; the game marks the name in the line itself.
        if (line.StartsWith('(') || raw.Contains("@HOME") && p.Line.StartsWith("MainScenario", StringComparison.Ordinal)) Navigator.Hint(HintWords(raw));
    }

    // Drawn by windows that are prepared but hidden, or said with a cursor (Volume 1). Heard in play: "Item, Equipment, Ability"
    // with every talk menu, "Acquired Item" while loading, "Awakening" on opening the Memoir, "LV 271" that was Asta's HP.
    private static readonly HashSet<string> StrayKeys = new() { "MHLP_CMN_CONSUMPTION_ITEM", "MHLP_CMN_EQUIP_ITEM", "MHLP_CMN_ABILITY", "MHLP_CMN_GET_ITEM", "MHLP_CMN_LV", "MHLP_CMN_SLASH", "MIDX_TALK_FIRST",
        "MHLP_MAIN_ITEM", "MHLP_MAIN_SKILL", "MHLP_MAIN_EQUIP", "MHLP_MAIN_CUSTOMIZE", "MHLP_MAIN_SKILLTRG", "MHLP_MAIN_STATUS", "MHLP_MAIN_QUEST", "MHLP_MAIN_KAKUSEI", "MHLP_MAIN_TACTICS", "MHLP_MAIN_RECOLLECT", "MHLP_MAIN_PARTY", "MHLP_MAIN_LOGOUT" };
    private static bool Stray(string k, List<FocusLine> opened) => StrayKeys.Contains(k)
        || k.StartsWith("MHLP_MAIN_TACTICS_NAME_", StringComparison.Ordinal) || k.StartsWith("MHLP_MAIN_SPABILITY_NAME_", StringComparison.Ordinal)
        // What a party member said last, still in its window when the talk menu opens.
        || (k.StartsWith("SPCDialogue", StringComparison.Ordinal) && opened.Any(o => o.Kind == "menu"));

    // A message, prompt or result from Pages.cs. An alert cuts off what the player has already answered, the others wait their turn.
    private static string _pageText = "";
    public static void SayEvent(string raw, long now, bool alert)
    {
        // Rows of a table ("Guard: Cancel button") are kept apart; a sentence that only runs on to the next line isn't.
        var rows = raw.Replace("\\n", "\n").Split('\n').Select(r => Clean(r).Trim()).Where(r => r.Length > 0).ToList();
        string text = "";
        foreach (var r in rows) text += text.Length == 0 ? r : (r.Contains(':') && char.IsUpper(r[0]) && char.IsLetterOrDigit(text[^1]) ? ", " : " ") + r;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        if (!HasLetter(text)) return;
        // The conversation window passes some of its pages on as messages, with "title: text" where the message has "title. text".
        static string Bare(string t) => new(t.Where(char.IsLetterOrDigit).ToArray());
        if (now - _pageAt < 1500 && _pageText.Length > 0 && Bare(_pageText).EndsWith(Bare(text), StringComparison.Ordinal)) return;
        bool cut = alert && Pad.PressedAt > _pageAt && now - Pad.PressedAt < 5000;
        Logger.Info("Event", $"{(cut ? "" : "queued ")}{text}");
        Program.Say(text, cut);
        Dialogue.Tell(text, now); foreach (var part in text.Split(". ")) Spoken[part] = now;
        if (alert) { _pageAt = _lateAt = now; _pageText = text; if (cut) _cutAt = now; }
        lock (ReviewLines) { ReviewLines.Add(text); if (ReviewLines.Count > 60) ReviewLines.RemoveRange(0, ReviewLines.Count - 60); _reviewAt = ReviewLines.Count - 1; }
    }

    // Takes the buttons off the end of a help line ("Launch Mail Station. Confirm button : Confirm") when they were read less than
    // a minute ago. A line that is only buttons ("Triangle button : Show All") is then left out whole.
    private static string NoLegend(string clean, long now)
    {
        bool Fresh(string t) { if (_legendAt.TryGetValue(t, out long at) && now - at < 60000) return false; _legendAt[t] = now; return true; }
        int dot = clean.IndexOf(". ", StringComparison.Ordinal);
        if (dot > 0 && clean.IndexOf("button", dot, StringComparison.Ordinal) > 0) return Fresh(clean[(dot + 2)..]) ? clean : clean[..(dot + 1)];
        return dot < 0 && clean.Contains("button :") && !Fresh(clean) ? "" : clean;
    }

    // Another page of the same screen: what is drawn from now on is read again, also what was on the page before it.
    private static volatile bool _newPage;
    public static void NewPage() { Drawn.Clear(); _newPage = true; }

    // The help bar's text (Volume 1), from the function that sets it.
    public static void HelpBar(IntPtr t) => BoxText.Enqueue(((IntPtr)1, t == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(t) ?? ""));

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


    private static long _namedAt, _openedAt, _lateAt, _cutAt;   // when lines that waited were last read; when screen text last cut older speech
    // New Game's modes: the help line under the cursor "title_newgame_h004" belongs to the item "title_newgame_004".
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
        t = string.Join(" ", sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return t.Contains(" button ") ? ButtonStop.Replace(t, " button$1") : t;   // "press Confirm button ."
    }
    private static readonly System.Text.RegularExpressions.Regex ButtonStop = new(@" button ([.,!?)])");

    private static string SafeText(IntPtr p, string fallback)
    {
        try { var t = p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p); return string.IsNullOrEmpty(t) ? fallback : Clean(t); } catch { return fallback; }
    }

    private static string IconName(string icon) => PadNames.B(IconWord(icon));
    private static string IconWord(string icon) => icon.ToUpperInvariant() switch
    {
        "SELECT" => "Select button", "START" => "Start button", "OK" => "Confirm button", "CANCEL" => "Cancel button", "SQUARE" => "Square button", "TRIANGLE" => "Triangle button", "CIRCLE" => "Circle button", "CROSS" => "Cross button",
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
            try { if (t != IntPtr.Zero) { var s = Marshal.PtrToStringUTF8(t); if (!string.IsNullOrEmpty(s) && s.Length < 2000) Drawn.Enqueue(s); } } catch { }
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
                        Drawn.Enqueue(s);
                }
            }
            catch { }
            return h2!.OriginalFunction(f, a, t, n);
        };
        h2 = Program.Hooks!.CreateHook(d2, a2).Activate();
        Keep.Add(d2); Keep.Add(h2);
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
