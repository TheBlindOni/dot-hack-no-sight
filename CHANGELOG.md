# .hack//N.S.: change log (NoSight accessibility mod for .hack//G.U. Last Recode)

## Setup 1. 2026-11-23, about 12:15 AM Central

**What:** first install of Reloaded-II into .hack//G.U. and a starter mod.

**Why:** the game has no Reloaded-II support, and none exists online. Only Cheat Engine tables do. hackGU.exe imports DINPUT8.dll, so the Ultimate ASI Loader (a fake dinput8.dll) can load the Reloaded-II bootstrapper as an .asi plugin. That gives us Reloaded-II without a launcher. The game runs through Steam as normal.

**Files added, all in the hackGU game folder:**
- dinput8.dll is the Ultimate ASI Loader x64, from github.com/ThirteenAG/Ultimate-ASI-Loader.
- Reloaded.Mod.Loader.Bootstrapper.asi is Reloaded-II's bootstrapper, renamed so the ASI loader picks it up.
- Reloaded-II\Loader\X64 is the Reloaded-II loader, copied from the FF7 Remake install.
- Reloaded-II\Mods\reloaded.sharedlib.hooks is the hooking library mod.
- Reloaded-II\Mods\HackGU.Accessibility is our mod. It holds:
  - HackGU.Accessibility.dll
  - Amethyst's FF7.Accessibility.Shared.dll, for speech, Steam Audio and navigation
  - prism.dll, phonon.dll (Steam Audio), NAudio and Iced
  - the Sounds folder
- Reloaded-II\Apps\hackgu.exe\AppConfig.json tells Reloaded-II which mods to load into hackGU.exe.

**Also added outside the game folder:** AppData\Roaming\Reloaded-Mod-Loader-II\ReloadedII.json. It points Reloaded-II at the folders above. Amethyst's FF7R launcher backs this file up and restores it, so the two do not clash.

**The mod at this stage:**
- On load it says "dot hack mod loaded".
- It writes HackGU.Accessibility.log in its mod folder.
- It watches which part of the game is running (title menu, Volume 1 to 4, Terminal Disc) and says the name when that changes.

**Undo:** delete dinput8.dll, Reloaded.Mod.Loader.Bootstrapper.asi, the Reloaded-II folder and ReloadedII.json.

## Change 2. 2026-11-23, about 12:25 AM Central

**What:** named the mod .hack//N.S. (N.S. for NoSight). Version 0.0.2.

**Why:** TheBlindOni chose the name.

**Changed:**
- ModConfig.json: ModName is now ".hack//N.S." and ModVersion is "0.0.2".
- Program.cs: the line spoken on load is now "dot hack N S loaded" (it was "dot hack mod loaded"). The screen reader would read the slashes and dots oddly, so the spoken name is written out.

**Kept:** the internal mod ID and folder name stay HackGU.Accessibility, so Reloaded-II's app setup still finds the mod.

**Undo:** put back the 0.0.1 ModConfig.json and HackGU.Accessibility.dll.

## Change 3. 2026-11-23, about 12:30 AM Central

**What:** the mod now holds its speech until the game window has been in front for 1.5 seconds. Version 0.0.3.

**Why:** TheBlindOni heard nothing on the first test. The logs showed it all working:
- Reloaded-II loaded the mod.
- Speech found NVDA.
- "dot hack N S loaded" was sent at 00:23:55.658.
- hackGU_title.dll loaded at 00:23:56.650 and "title menu" was sent.

Both lines went out before the game window existed. NVDA announces a newly focused window, which cuts off whatever it was saying.

**Changed in Program.cs:**
- New Say(text) puts the text in a held list instead of speaking at once.
- New FlushHeld() runs every 250 ms. It speaks the held list once the foreground window belongs to hackGU.exe and has done for 1.5 s.
- The log now records "game in front" and "game not in front", and each held line.

**Undo:** put back the 0.0.2 HackGU.Accessibility.dll.

## Change 4. 2026-11-23, about 12:45 AM Central

**What:** first text reading. The mod now hooks the game's text lookup, logs every key and text, and speaks text as the game starts asking for it. Version 0.0.4. New file GameText.cs. Source copies are in NoSight_fixes\src.

**Why:** TheBlindOni heard "title menu", so the timing fix worked, but nothing else was read.

**Evidence from hackGU_title.dll:**
- The menus get text by key through the message manager. For example, at offset 0xC0264:
  - `lea rbx, "title_option_003"`
  - `mov rdx, rbx`
  - `call 0x135E30`
- 0x135E30 is the lookup GetText(manager, key). It returns the text, or null when there is none.
- The function is found by a byte pattern of its start. The pattern matches exactly once in each part checked:
  - title: 0x135E30
  - Volume 1: 0x12DAC0
  - Terminal Disc: 0x1243B0

**How it speaks (first guess, to be tuned from the log):**
- Text is spoken when its key was not asked for during the last second. Text the game asks for every frame is therefore spoken once, when it starts being asked for.
- Markup in angle brackets and control characters are removed before speaking.

**Log lines:**
- "Text: key = text" the first time a key is seen or when its text changes.
- "Asked: key" each time a key starts being asked for again.

**Undo:** put back the 0.0.3 HackGU.Accessibility.dll.

## Change 5. 2026-11-23, about 12:50 AM Central

**What:** speech now follows what is drawn on screen, not what is looked up. Version 0.0.5.

**Why:** the 0.0.4 log showed the game looks up every text of a screen at once when the screen is built. At 00:34:34 it looked up the whole options menu, and at 00:34:53 the whole title menu with every help line. Nothing is looked up again when the cursor moves. So 0.0.4 read a flood, and nothing when TheBlindOni moved the cursor.

**Evidence:**
- Function 0x13B350 in hackGU_title.dll takes a text pointer in rcx and a metrics buffer in rdx.
- It is the font's measure step. Text-draw helpers call it, for example:
  - 0x13B210, called from 11 places
  - 0x13DD60, called from 18 places, which then draws through 0x13E160
- Its start bytes match exactly once in each part checked:
  - title: 0x13B350
  - Volume 1: 0x13C6B0
  - Terminal Disc: 0x1295B0

**Changed:**
- GameText.cs hooks the measure step and records each text drawn.
  - Every 250 ms, text that was not drawn in the last 600 ms counts as newly shown.
  - Newly shown text is spoken in draw order. The first line interrupts older speech, so moving the cursor cuts off the old description.
- The lookup hook stays, for logging only. It lets the log name the key of each shown text.
- Icon tags like <iconOK> are read as "Confirm button", <iconCANCEL> as "Cancel button", and so on.
- Log lines:
  - "Shown: key = text" when text appears
  - "Draw: N text draws" every 5 seconds, which shows whether the game draws text every frame

**Undo:** put back the 0.0.4 HackGU.Accessibility.dll.

## Change 6. 2026-11-23, about 1:00 AM Central

**What:** the mod now reads the help line of the highlighted menu item, through the game's message box. Version 0.0.6.

**Why:** in the 0.0.5 test, TheBlindOni moved through the title menu, the Terminal Disc and the start of Volume 1. Draw reading did work for screens that open:
- the quit question and its Yes and No
- the Parody Mode warning
- the Terminal Disc list
- the opening credits
- town names
- the first dialogue line, "Whoa, this is cool."

But the highlighted item was never read. The title menu items are pictures, not text. The help line under them ("Play Vol. 1 Rebirth.") never went through the text-measure step.

**Evidence from hackGU_title.dll:**
- The title menu builds 16 help lines (title_top_h000 and the rest) from a table at 0x279930. It stores them in the menu at +0x18 (0x122049 to 0x12208F).
- The function at 0x1262FF reads the cursor at menu+0x0C. It picks that item's help line, `mov rdx, [r14+rbx*8+0x18]` at 0x12647C. It passes it to the help window at menu+0x98 through that window's second virtual function.
- The help window was created at 0x122091, size 0x1B0, with vtable 0x283C00. Its RTTI is gu::system::ccMessageBox.
- Vtable slot 1 is 0xBB420, ccMessageBox::SetText(this, text, measureNow). It stores the text at +0x78.
- Its start bytes match once in each part:
  - title: 0xBB420
  - Volume 1: 0xE1C80
  - Terminal Disc: 0xBB3E0

**Changed:**
- GameText.cs hooks ccMessageBox::SetText.
- When a box gets text different from its last text, that text is spoken first and interrupts older speech.
- The log line is "Box: address key = text".

**Not solved yet:** which of Yes or No is highlighted, and the highlight in the Terminal Disc lists. Neither goes through a message box.

**Undo:** put back the 0.0.5 HackGU.Accessibility.dll.

## Change 7. 2026-11-23, about 1:10 AM Central

**What:** reads the highlighted Yes or No on the title and Terminal Disc questions, and stops reading message box text twice. Version 0.0.7.

**Why:** in the 0.0.6 test TheBlindOni heard all the opening menus. Each help line came through the message box as he moved:
- the title menu: title_top_h000 to h005
- New Game: "Start a new game."
- the Normal Game and Cheat Mode help lines

Two problems were left:
- The Cheat Mode warning came through the message box and was then read again line by line from the screen.
- For Yes and No, both words were read but not which one was highlighted.

**Evidence from hackGU_title.dll:**
- At 0xC6B69 to 0xC6C41 the title looks up MIDX_CMN_NO and MIDX_CMN_YES and calls 0xBCF10. The arguments it passes include:
  - the Yes text (stack argument 9)
  - the No text (argument 10)
  - a byte from a table (argument 11)
- Inside 0xBCF10, at 0xBD606 to 0xBD632, that byte picks the colour of the Yes text: plain white when it is 0, the highlight colour when it is not 0.
- The start bytes of 0xBCF10 match in the title (0xBCF10) and the Terminal Disc (0xBC520). They do not match in Volume 1, which draws its questions another way, still to find.

**Changed:**
- GameText.cs hooks that Yes/No draw. When the highlight byte changes, the answer is spoken and cuts off older speech. Not 0 reads the Yes text, 0 reads the No text.
- The log line is "YesNo: highlight byte N, so Yes or No". If the answers come out reversed, the log will show it.
- Screen text already contained in the message box text just spoken is skipped.

**Undo:** put back the 0.0.6 HackGU.Accessibility.dll.

## Change 8. 2026-11-23, about 1:20 AM Central

**What:** an audio probe that only logs. Version 0.0.8. New file AudioProbe.cs.

**Why:** TheBlindOni chose to put the game's own sounds through Steam Audio (option 2), rather than only adding mod sounds.

**Evidence so far, from strings and bytes in hackGU_vol1.dll:**
- The sound engine is CRI ADX2, built 28 January 2016 (CRI Atom 2.10.00, CRI ASR 1.04.05, CRI NcVoice XAudio2 1.10.00).
- One of its messages says: "For PC, since Ver.2.08.00, the default renderer type changed to CRIATOM_SOUND_RENDERER_ASR". ASR is CRI's software mixer, so most likely all sounds are mixed together before they reach Windows.
- CRI's 3D panning happens inside that mixer.
- Its error messages allow ASR outputs of 1, 2, 4, 6 or 8 channels.
- The dll holds the XAudio2 2.7 class IDs (normal and debug) and the IXAudio2 2.7 interface ID. It creates XAudio2 through CoCreateInstance, and imports no xaudio2_*.dll.

**Plan this probe tests:**
- If the game's mix is one stream to XAudio2, make CRI believe the speakers are 7.1. CRI's own 3D panning then spreads sounds over 8 channels, front and back.
- Catch that 8-channel mix and run it through Steam Audio's virtual surround (HRTF) into headphone stereo.
- That would put every game sound in 3D without handling each sound alone.

**What the probe logs:**
- XAudio2 creation, from a CoCreateInstance hook.
- Each device's speaker setup (GetDeviceDetails, vtable slot 4).
- The mastering voice request (slot 10).
- Every source voice's format (slot 8).
- Every 10 seconds, how many buffers and bytes each voice was fed (SubmitSourceBuffer, voice slot 21).

**Undo:** put back the 0.0.7 HackGU.Accessibility.dll.

## Change 9. 2026-11-23, about 1:10 AM Central

**What:** the audio probe finds XAudio2 a safer way. Version 0.0.9.

**Why:** 0.0.8 broke the game at start. The log stopped at "watching CoCreateInstance", then "game in front". The title part never loaded. Hooking CoCreateInstance, a core Windows function the .NET runtime also uses at startup, most likely hung the game.

**Changed in AudioProbe.cs:**
- The CoCreateInstance hook is removed.
- At start, on its own thread, the mod makes its own XAudio2 2.7 engine, a mastering voice and one silent source voice. It does this only to find the shared XAudio2 2.7 code in xaudio2_7.dll.
- It hooks that code:
  - GetDeviceDetails, slot 4
  - CreateSourceVoice, slot 8
  - CreateMasteringVoice, slot 10
  - SubmitSourceBuffer, voice slot 21
- Then it frees its own engine and voices.
- The mod waits at most 3 seconds for this thread, so it cannot hold up the game.

**Undo:** put back the 0.0.7 HackGU.Accessibility.dll, which has no audio probe.

## Change 10. 2026-11-23, about 1:25 AM Central

**What:** the game's own sound now goes through Steam Audio, 5.1 virtual surround to headphones (HRTF). Version 0.1.0. New file SurroundHrtf.cs. F9 switches Steam Audio on and off.

**Why:** TheBlindOni chose to put all game sound through Steam Audio.

**Evidence from the 0.0.9 probe log, 01:05 to 01:09:**
- The game makes one mastering voice with the device's default channels at 48000 Hz.
- It makes exactly one source voice: 6 ch, 48000 Hz, 32-bit float, WAVE_FORMAT_EXTENSIBLE with speaker mask 0, custom sends.
- That voice gets about 601 buffers every 10 seconds, each 19200 bytes, which is 800 frames (1/60 s). That matches 48000 frames a second.
- The title and Volume 1 each make their own engine the same way.

So CRI ADX2 already mixes every sound, with its own 3D placement, into one 5.1 stream. XAudio2 then folds that to stereo, which loses front and back.

**Changed:**
- SurroundHrtf.cs loads the same phonon.dll (Steam Audio 4.8.1) Amethyst ships. It uses his settings: context version 264193, AVX2, default HRTF with RMS normalisation. It then makes a 5.1 virtual surround effect at 800 frames.
  - Each game buffer is split into its 6 channels and rendered to binaural left and right.
  - The result goes back into channels 1 and 2, and channels 3 to 6 are set silent.
- AudioProbe.cs now:
  - spots the game's 6-channel float voice and where it sends (pSends[0], or the mastering voice)
  - checks that output has 2 channels, meaning headphones or stereo
  - sets the voice's output matrix so channel 1 goes to the left ear and channel 2 to the right
  - hooks SetOutputMatrix (voice slot 16), so the game cannot undo that routing
  - processes each buffer in SubmitSourceBuffer before XAudio2 reads it
- If the output has more than 2 channels (real surround speakers), nothing is changed.
- With F9 off, the mod folds 5.1 to stereo itself, using XAudio2's usual weights: centre and surrounds at 0.707, LFE left out, scaled by 0.586. That makes it easy to compare.
- Every 10 seconds the log counts buffers through Steam Audio.

**Undo:** put back the 0.0.9 HackGU.Accessibility.dll for the probe only, or the 0.0.7 one for no audio changes at all.

## Change 11. 2026-11-23, about 1:20 AM Central

**What:** removed the SetOutputMatrix hook. Version 0.1.1.

**Why:** 0.1.0 hung the game at start. The log reached "SubmitSourceBuffer and SetOutputMatrix hooked", "own XAudio2 freed" and "game in front", then stopped. The game's mastering voice never came. In 0.0.9 it came about 0.5 s after that point.

The only new hook was SetOutputMatrix, voice slot 16. That function is likely too small for an inline hook, and patching it broke the code next to it. Steam Audio was never reached in that run.

**Changed:**
- SetOutputMatrix is now only called, once, when the game's mix voice is made. It is never hooked.
- If the game sets its own routing later, nothing is lost: channels 3 to 6 are silent after Steam Audio, so any stereo routing plays only the binaural pair.

**Undo:** put back the 0.0.7 HackGU.Accessibility.dll for no audio changes.

## Change 12. 2026-11-23, about 1:55 AM Central

**What:** Steam Audio now works with an 8-channel output. Object tracking, a target list and a Steam Audio beacon are added, all mixed into the game's own stream. Version 0.2.0. New files World.cs and Navigator.cs.

**Why:**
- In the 0.1.1 test TheBlindOni heard no change. The log shows why: both the title and Volume 1 make their mastering voice on an output with 8 channels. That is a 7.1 headset driver, or Windows Sonic or Dolby Atmos for headphones. The mod took that for real speakers and stood aside.
- He asked for a pathfinder before the next test, with every sound going through Steam Audio so they mix together without jarring, like FF7 Remake.

**Audio changes (AudioProbe.cs):**
- The binaural pair now goes to the first two channels of any output from 2 to 8 channels. The level matrix is 6 by N, with input 1 to output 1 and input 2 to output 2.
- Forcing the output to 2 channels was rejected. CRI might then mix in stereo too, and the 5.1 placement would be lost.

**Mixing (SurroundHrtf.cs):**
- Mod sounds are mixed into the same buffer as the game's sound, after the game's 5.1 has gone through virtual surround.
- Each mod sound has its own Steam Audio binaural effect. There are 8 slots, each with bilinear HRTF interpolation and the same HRTF, so beacons and game sounds share one 3D space and one output.
- Amethyst's mono 44.1 kHz WAVs are converted to 48 kHz when loaded.
- With F9 off, beacons are still 3D on top of the plain stereo game.

**Objects (World.cs):**
- Every field object is a ccGobj, with RTTI classes such as ccGobjPc, ccGobjNpc, ccGobjEnemy* and ccGobjGim* (doors, item boxes, warp points, the Chaos Gate, lifts and about 50 more).
- Their shared vtable slot 2 is vol1 0x45E4C0, used by Pc, Npc, GimBase and Enemy (vtables 0x8C0438, 0x8C0328, 0x8BE150, 0x8BDB58). It copies the object's position block at +0x120 to +0x140 and into its model (+0x90, then +0x90) every frame.
- The mod hooks it by its first 33 bytes, which match only once in vol1. It records each object's class from its RTTI and its position from +0x120.
- Objects are sorted into kinds: player, party, person, enemy, door, warp, item, lift, other.
- The up axis is learned as the axis that changes least while walking.
- The listener's forward follows the player's movement direction. Movement is camera based, and the camera is not found yet.
- A metre is learned from running speed: Haseo is taken to run at about 6 m/s.

**Navigation (Navigator.cs):**
- F5 and F6 step through targets by distance.
- Shift+F5 and Shift+F6 change the kind: everything, people, exits, items, enemies.
- F7 repeats the target with distance and direction. F8 turns the beacon on or off.
- The beacon (Amethyst's beacon.wav) sits at the target. It repeats every 0.25 to 1.4 s, faster when closer, and gets quieter with distance.
- Arriving within 1.5 m plays interact.wav. A target that disappears plays roadblock.wav.

**Limits:**
- Guidance is a straight line to the target. It does not route around walls yet, because the area's walkable map is not found yet.
- Left and right assume the game uses a left-handed axis system. If beacons sound mirrored, this is the first thing to flip.

**Undo:** put back the 0.0.7 HackGU.Accessibility.dll for menus only.

## Change 13. 2026-11-23, about 8:40 AM Central

**What:** a start-up guard and xaudio2_7.dll pinned. Version 0.2.1.

**Why:** 0.2.0 would not open. Its log reached "own XAudio2 freed", then a World line, then "game in front". After that nothing came: no title part, no game mastering voice.

That is the same stall seen with 0.1.0. Versions 0.0.9 and 0.1.1 started fine with the same audio start-up, so it looks like a timing problem, not a code path that always fails.

The likely cause: the mod's own short-lived XAudio2 2.7 engine is released, and xaudio2_7.dll can be unloaded then. XAudio2 2.7 has a known problem with unloading on Release. The hooks are left pointing at code that is gone or being reloaded.

**Changed in AudioProbe.cs:**
- LoadLibraryW("xaudio2_7.dll") is called before anything else, so the DLL stays loaded for the whole session.
- A guard file, audio-start.pending in the mod folder, is written before the audio hooks go in. It is deleted when the game makes its mastering voice through them.
- If the file is still there at start-up, the last launch stalled. That launch then skips all audio hooks and says "3D audio skipped after a failed start", so the game opens. The launch after that tries again.

**Undo:** put back the 0.0.7 HackGU.Accessibility.dll for no audio changes.

## Change 14. 2026-11-23, about 8:50 AM Central

**What:** SubmitSourceBuffer is no longer patched. The game's mix voice gets its own function table instead. Version 0.2.2.

**Why:** 0.2.1 failed three times in a row. The Reloaded-II logs folder showed what was really happening: each launch closed itself less than a second after starting. It was a crash, not a hang. Mod log lines from that last half second are lost, because the log is written to disk every 500 ms.

Counting launches by Reloaded log file:
- 0.0.8: 4 crashes (07:02 to 07:03 UTC)
- 0.0.9: worked first time (07:05)
- 0.1.0: 3 crashes (07:15 to 07:16)
- 0.1.1: 2 crashes, then 1 good run (07:18)
- 0.2.0: 3 crashes (14:32 to 14:33)
- 0.2.1: 3 crashes (14:35 to 14:36)

So the crash is intermittent, and it was there from 0.0.8 on. 0.0.8 inline-patched CoCreateInstance. 0.0.9 to 0.2.1 inline-patched SubmitSourceBuffer. Both are called constantly by other threads during start-up. Patching a function's first bytes while another thread is running it crashes at random. That fits all the runs.

The 0.2.1 guard never tripped because it was cleared when the mastering voice was made, before the crash.

**Changed in AudioProbe.cs:**
- At start-up the mod only makes an XAudio2 2.7 engine object to read its function table, hooks the rarely called engine methods, and frees it. Those are GetDeviceDetails, CreateSourceVoice and CreateMasteringVoice. No device is opened and no voice is made any more.
- When the game makes its 6-channel mix voice, the mod copies that voice's 28-entry function table. In the copy, slot 21 (SubmitSourceBuffer) points to an UnmanagedCallersOnly function in the mod, which processes the buffer and then calls the original.
- The voice's table pointer is then set to the copy. That is one pointer write on the game's own thread, before the voice is fed. No code is patched, and other voices are untouched.
- SetOutputMatrix is read from that same table.
- The guard file is now removed only after the 10-second report sees the swapped voice working. A crash in Steam Audio processing also trips it.

**Undo:** put back the 0.0.7 HackGU.Accessibility.dll for no audio changes.

## Change 15. 2026-11-24, about 11:05 AM Central

**What:**
- Yes and No are swapped back to the right way round.
- Menu highlights are read from text colour.
- The player is picked from movement, with z as up.
- The beacon no longer fills its sound slots when the 3D audio is off.

Version 0.3.0.

**Why:** in the 0.2.2 run (08:43 to 08:55, 23 November) TheBlindOni reported four problems.

1. **The confirm question in options had Yes and No backwards.** That is why English never got saved. The log shows "highlight byte 1, so Yes" when the highlighted answer was really No.

2. **The in-game main menu read the wrong items.** He had to pick the item read as "Strategy" to open Party. The log shows why. The main menu is a scrolling list. Each move draws a label that was not drawn just before: at 08:53:34 to 39 that was Strategy, Awakening, Quest, Status, Skill Trigger, Customize, Equipment, Skill, Items, Party. "Newly shown" therefore picked the item scrolling into view at the edge, not the highlighted one.

3. **The beacon never sounded.** That launch had skipped the 3D audio, because the 0.2.1 crash had left the guard file. Beacon sounds were queued but never mixed, so all 8 slots filled ("all sound slots busy").

4. **The wrong object was taken as the player.** The game keeps several ccGobjPc objects, mostly spares parked at 0,0,0, and uses ccGobjSpc in scenes. The mod took the wrong one, which then gave a wrong up axis ("up axis is x").

**Evidence for the colour approach:**
- In the title, the yes/no code sets the text colour by changing the low 24 bits of the first word of the font state: `and eax, 0xFFFFFF; xor [r8], eax` (0xBD62D). It does this before measuring and drawing.
- The font state pointer is a global:
  - title: 0x787518, set this way in 15 places
  - vol1: 0xF7D108, set this way in 35 places
- Town objects have x and y between about -20000 and 23000, and z between 0 and 1240. So z is up, and units are about centimetres.

**Changed:**
- **GameText.cs:**
  - Finds the font state global in each part. It takes the most common "mov reg, [rip+x]" within 120 bytes before "and eax, 0xFFFFFF; xor [reg], eax".
  - The draw hook now records each text's colour.
  - A text counts as the highlight when its colour changes, or it appears, in a colour no other text on screen has, with at least 3 texts on screen.
  - The highlight is spoken first. Short labels scrolling into view are muted when a highlight moved.
  - New log lines: "Highlight: key = text (colour)", and colours on "Shown" lines.
- **Yes/No:** byte not 0 now reads the No text.
- **World.cs:**
  - z is fixed as up.
  - Objects at 0,0,0 and hidden cutscene actors (z at -10000 or below) are ignored.
  - The player is the ccGobjPc or ccGobjSpc that moved most (over 30 units) in the last 3 s, and the choice is kept until another moves.
- **Navigator.cs:**
  - A metre is taken as 100 units until a run is seen.
  - With the 3D audio off, the beacon says once that it needs the 3D audio, and queues nothing.

**Undo:** put back the 0.2.2 HackGU.Accessibility.dll.

## Change 16. 2026-11-24, about 11:35 AM Central

**What:**
- The game's code can now be decompiled.
- Sounds and directions follow the camera.
- Object positions are read as drawn.

Version 0.3.1.

**Why:** TheBlindOni asked to set up decompiling, so the camera, the walkable map and the menu cursors can be found properly instead of guessed.

**Tools, all in the cloud workspace; nothing is installed on his computer:**
- Ghidra 12.1.3, from the official download Ghidra_12.1.3_build/ghidra_12.1.3_PUBLIC_20260817.zip, with the Java 21 that was already there.
- hackGU_vol1.dll is analysed once (about 9 minutes) into a saved project.
- Every function, all 22,296 of them, is decompiled once into one 40 MB C file that can be searched. That took about 12 minutes.
- Scripts, copied to NoSight_fixes\src:
  - Decomp.java decompiles chosen functions.
  - Refs.java lists who uses an address.
  - DumpAll.java decompiles everything.

**Camera, from the decompiled code:**
- FUN_180267EF0(_, eye, target) writes the eye to cam+0x60 and the look-at point to cam+0x70. It then works out the camera's matrix and angles (+0x80, +0x88, +0x90).
- cam is the global at vol1 0xF800B8, which 187 functions read.
- A second setter (0x390xxx) does the same while following the player.
- So the camera faces along (look-at minus eye), on the ground axes x and y, with z up.
- The mod finds the global by the setter's first 27 bytes, which match once in vol1.

**Object positions:**
- The base object update 0x45E4C0 copies +0x120 into +0x140 and then into the model at gobj+0x90 (+0x90).
- The player's own update 0x504280 copies its live position from +0xE0 into the same model fields.
- So the mod now reads the model's +0x90 for every object, which is what is actually drawn. It falls back to +0x120 when there is no model.

**Changed in World.cs:**
- Heading comes from the camera when it is found, so beacons and "ahead, left" follow the camera. It falls back to the movement direction.
- Positions are read from the model, as above.

**Undo:** put back the 0.3.0 HackGU.Accessibility.dll.

## Change 17. 2026-11-24, about 1:15 PM Central

**What:** each part's hooks now go in at the moment the game loads that part, before any of its code runs. The last three logs are kept. Colour comparisons include transparency. Version 0.3.2. New file PartLoader.cs.

**Why:** TheBlindOni's 0.3.1 test had no 3D audio. The Reloaded-II logs show four launches:
- 18:43:15 UTC, about 1 minute
- 18:44:12 UTC, about 40 seconds
- 18:45:04 UTC, crashed in under a second
- 18:45:11 UTC, the one he played, with the 3D audio skipped by the start-up guard because of that crash

Windows crash reports exist for each crash: 19 AppCrash_hackGU.exe folders in the WER ReportArchive, and 2 of them are from today. Reading them needs administrator rights, so they could not be opened.

So 0.2.2 did not remove the crash. Removing the SubmitSourceBuffer patch was not enough.

The remaining race: the watch thread noticed a newly loaded part up to 250 ms late, then inline-patched that part's text functions, including the measure step that runs many times a frame, while the game was already running them. Every crash falls in the first second, which is when the title part loads and starts drawing text.

**Changed:**
- **PartLoader.cs:**
  - Reads hackGU.exe's import table at start-up and swaps the KERNEL32 LoadLibraryA and LoadLibraryExA entries for mod functions. hackGU.exe imports both. Each swap is one pointer write, with VirtualProtect around it, and no code is patched.
  - When a hackGU_*.dll part loads, the mod calls the real function, then installs that part's text and world hooks on the game's own thread, and only then returns the part to the game.
  - Parts loaded only as data or resources (LoadLibraryEx flags 0x02, 0x20, 0x40) are skipped.
  - The watch thread still announces parts, and hooks them only if the loader missed them.
- **Program.cs:** the last launch's log becomes HackGU.Accessibility.1.log, and the one before that .2.log.
- **GameText.cs:**
  - The colour comparison now uses all 32 bits, including the transparency byte.
  - Reason: in the Skip? question, Yes and No were both drawn in colour FFFFFF, so the highlight there is not a colour change. It may be a transparency or brightness change.

**Undo:** put back the 0.3.1 HackGU.Accessibility.dll.

## Change 18. 2026-11-24, about 1:10 PM Central

**What:** the 3D audio is switched on by hand with F9, never at launch. Version 0.3.3. This was TheBlindOni's idea, following FF7 Remake where it is an option.

**Why:** 0.3.2 still crashed. Now that logs are kept, the two runs can be compared.

**Crash run (12:54:42):**
- The part hooks went in at load as planned: "hackGU_title.dll loaded ..., hooking before it runs" at 12:54:43.267.
- The log ended there, at the point where the title starts its sound engine. That is when the game makes its voices and the mod's audio detours ran (Steam Audio set-up inside CreateSourceVoice, then the voice table swap).

**Next run (12:54:57):**
- The 3D audio was skipped by the start-up guard. The same title hooks went in and the game ran normally.

So the text hooks are fine now, and the crash is in the 3D audio start-up.

**Changed:**
- **AudioProbe.cs:**
  - At launch only the cold XAudio2 engine methods are hooked.
  - When the game makes its 6-channel mix voice, the mod only notes the voice and where it plays to (pSends[0], or the mastering voice), and writes the log out at once. Nothing else runs on the game's thread.
  - The start-up guard file is removed. It is no longer needed.
- **Enable(), run from the mod's own thread when F9 is pressed in game.** It goes in four logged steps, each written to disk at once, so a crash shows exactly which step it was:
  1. read the output's channel count
  2. start Steam Audio
  3. swap the voice's function table
  4. route the binaural pair to the ears
- **Part changes:** a new part makes a new sound engine. If the 3D audio was on, it re-attaches 3 seconds after the new voice appears.
- **Program.cs:** the first F9 press switches the 3D audio on and says "3D audio on", or the reason it could not start. After that, F9 switches Steam Audio off and on as before.
- **Navigator.cs:** without the 3D audio, the beacon says "press F9 to switch it on".

**Undo:** put back the 0.3.2 HackGU.Accessibility.dll.

## Change 19. 2026-11-24, about 1:30 PM Central

**What:** a controller layer: hold Back (the View button) and press another button. Version 0.3.4. New file Pad.cs.

**Why:** TheBlindOni asked for a controller button for N.S. that a hand can reach comfortably.

**Evidence:**
- vol1 0x6A59C0 polls XInputGetState for 4 pads.
- 0x6A56B0 maps every XInput button to the game's PlayStation 2 style bits:
  - Back to Select, Start to Start
  - the d-pad to the d-pad
  - LB to L1, RB to R1
  - Y, B, A, X to triangle, circle, cross, square
  - the stick clicks to L3 and R3
  - LT and RT, past 0x1D, to L2 and R2
- The keyboard set agrees: 12 action keys plus movement and camera.

So no button is free, and any single button would also do its game action.

**Design:**
- Each part's XInputGetState import entry, and hackGU.exe's, now points at the mod. It is swapped as the part loads, one pointer write, like the LoadLibrary entries.
- While Back is held, the game does not see Back, nor any button pressed with it. Those buttons stay hidden until they are released.
- A short tap of Back on its own (under 0.6 s, nothing pressed with it) is passed to the game on release, for 3 polls, so Select still works.
- The left thumb holds Back and the right thumb presses a face button or bumper, so there is no awkward stretch.

**Layout:**
- Back + B: next target. Back + X: previous target.
- Back + Y: say the target again. Back + A: beacon on or off.
- Back + RB: next kind of target. Back + LB: previous kind.
- Back + Start: 3D audio, the same as F9.

The F5 to F9 keys still work.

**Undo:** put back the 0.3.3 HackGU.Accessibility.dll.

## Change 20. 2026-11-24, about 2:00 PM Central

**What:**
- The F9 crash is fixed.
- The controller layer works through the game's own readers, so PS5 controllers through Steam are covered.
- Choice windows are read as the cursor moves.
- Menu colour is back to RGB only.

Version 0.3.5. New file Choice.cs.

**Why (from TheBlindOni's 0.3.4 test, log 13:05 to 13:08):**
- **F9 crashed at step 1.** The noted output was 0x65004D002E007300, which is part of a UTF-16 text, not a voice. The XAudio2 2.7 sends list was read with the wrong layout, and reading the channel count from that address crashed.
- **The controller combo did nothing.** The decompiled vol1 has three pad readers: LowInputDevicePadXinput, LowInputDevicePadSteam and DirectInput. His PS5 controller comes through Steam Input. The steam action names ("pad_select", "pad_start", "pad_l3" and so on) are set up at vol1 0x123xxx. The XInput import swap never saw it.
- **Menus jumped around.** With transparency included, fading items such as "CC767676" and "66767676" counted as new highlights. The real main-menu highlight is RGB 76E1FF with full alpha, against 767676 for the other items.
- **The Skip question still read both answers.** The game draws "Yes\nNo" (MIDX_CMN_YES_NO, message index 2) as one text and shows the choice with a cursor graphic.

**Evidence for the choice window, from the decompiled vol1:**
- FUN_180532810 (0x532810) and FUN_180535650 call FUN_180101dd0(2), the message text by index, so "Yes\nNo". They pass it to 0x590200, SetChoices(window, choices, question).
- On the d-pad, 0x58FBD0 decrements and 0x58FC90 increments the cursor at window+0x2A8. It wraps over the item list at +0x1B0..+0x1B8, 0x30 bytes per item.

**Evidence for the controller readers:**
- The Steam reader 0x123E80 and the XInput reader 0x6A56B0 both fill the same bits: Select 0x1, Start 0x2, the d-pad 0x4 to 0x20, L1 0x40, R1 0x80, triangle 0x100, circle 0x200, cross 0x400, square 0x800, L2 0x1000, R2 0x2000, L3 0x4000, R3 0x8000.
- Both match by bytes in title, vol1 and terminal:
  - title: 0x150470 and 0x183280
  - vol1: 0x123E80 and 0x6A56B0
  - terminal: 0x13CD10 and 0x16FE90

**Changed:**
- **AudioProbe.cs:** the game mix voice plays to the mastering voice made just before it. The sends list is no longer read.
- **Pad.cs:**
  - Rewritten to hook both readers as each part loads. After they fill the bits, chords are taken out, so the game never sees them.
  - Select is Back on Xbox and Create on PS5. A short tap of Select alone still reaches the game.
  - The XInput import swap is removed.
- **Choice.cs:**
  - Hooks SetChoices, CursorUp and CursorDown. It keeps each window's lines, says the current line when the window opens, and says the new line as soon as the cursor moves, cutting older speech.
  - Screen text equal to those lines is not read again for 1.5 s.
- **GameText.cs:** colour is RGB only again.

**Undo:** put back the 0.3.4 HackGU.Accessibility.dll.

## Change 21. 2026-11-24, about 2:20 PM Central

**What:** objects and the player are tracked again in Volume 1. A controller command that needs the player now says why it cannot run. Version 0.3.6.

**Why:** TheBlindOni's 0.3.5 test (13:18 to 13:21) was a big step.
- The Skip question read the cursor: "cursor 1: No", "cursor 0: Yes".
- The main menu was fine.
- The 3D audio started by controller with all four steps clean. The output has 2 channels, and about 600 buffers every 10 s went through Steam Audio. He hears the difference.
- Select + Start worked.

But the face-button commands did nothing. The log shows "6967 object updates, 0 things near, no player" all the way through.

The cause: vol1 loaded at 13:19:14.258, and the watch thread reported the title unloaded right after. World.Unloaded() then set the module range to 0. So every vol1 object failed the vtable range check and was dropped. With no player, Navigator dropped the target commands silently. The F5 to F8 keys had the same problem.

**Changed:**
- **World.cs:** Unloaded(file) clears only when the part going away is the one World is attached to. Install records which part that is.
- **Navigator.cs:** a pad command with no player position yet is logged and says "no position yet". The 3D audio still works anywhere.

**Undo:** put back the 0.3.5 HackGU.Accessibility.dll.

## Change 22. 2026-11-24, about 2:45 PM Central

**What:**
- Targets use the game's own names, such as "Save Shop".
- The player is the character the camera looks at.
- Spare player objects are no longer offered as targets.

Version 0.3.7.

**Why:** in TheBlindOni's 0.3.6 test (13:30 to 13:36) the beacon worked and the controller commands worked. But he could not find the Save Shop, which the story sends him to before his first trip. The list had "person" for everyone, two ccGobjPc player spares, the Chaos Gate, doors and boxes. The log also showed the player choice jumping between ccGobjSpc #68, #69 and #70.

**Evidence:**
- At area load the game looks up npcName_009 = "Save Shop", npcName_005 = "Material Shop", npcName_070 = "Equipment Shop", gimmickName_020 = "Magic Item Shop", and others.
- Those keys sit in a table at vol1 0xB0C7E0, which FUN_1804FD310, FUN_1804FD6A0 and FUN_1804E6D20 read by index.
- Each of those functions passes the looked-up text to FUN_18045E750(gobj, id, group, type, name). That function sets gobj+0x2C = id, +0x28 = group and +0x20 = type, and copies the name with strncpy(gobj+0x48, name, 0x40).
- So every object carries its display name at +0x48.

**Changed:**
- **World.cs:**
  - Reads each object's name from +0x48, retrying every 32 updates until it is set, and logs it.
  - Targets are named by it ("Save Shop"). Doors get "door" added unless the name already says it. Enemies keep "enemy".
  - The player is the ccGobjPc or ccGobjSpc nearest the camera's look-at point (cam+0x70, within 600 units). Movement is the fallback.
- **Navigator.cs:** player-type objects (the spares) are no longer targets.

**Undo:** put back the 0.3.6 HackGU.Accessibility.dll.

## Change 23. 2026-11-24, about 6:10 PM Central

**What:** a town pathfinder on the game's own walking network for townspeople. Version 0.4.0. New file Pathing.cs.

**Why:** TheBlindOni asked for the walkable path lookup. The beacon led in a straight line and could lead into walls.

**Evidence from the decompiled vol1 code:**
- The source file ccnavi.cpp (assert strings at 0x896850 to 0x896918) is the town navigation for townspeople.
- **FUN_180279380(town)** loads the town model. For Mac Anu that is "town01.ccs" (case 0); for Lumina Cloth "town02.ccs" (case 1); "se1_05.ccs" and "se1_06.ccs" are cases 4 and 5. It then collects every "DMY_marker*" point and "DMY_pc*" point. It sets these globals:
  - 0xF80108 = the town's static link table (Mac Anu 0xAC39C0, Lumina Cloth 0xAC32D0)
  - 0xF800E0 = the link count (Mac Anu 0x9D = 157, Lumina Cloth 0x48 = 72)
  - 0xF80140 = the route point positions, 16 bytes each (x, y, z, w), copied from each marker node at +0x10
  - 0xF80128 = 60 walking routes for townspeople, lists of point numbers ending in -1
- **FUN_18027A7F0** walks the links. Each link is (int a, int b). It follows link b to a, reading positions from 0xF80140.
- **Checked in the game file:**
  - Mac Anu: 157 links over 64 points (numbered 1 to 64), all in one connected network.
  - Lumina Cloth: 72 links over 25 points, also one network.

**Changed:**
- **Pathing.cs:**
  - Finds the three globals from FUN_18027A7F0's first 64 bytes (matches once in vol1): the count at +22, the links at +53, and the positions from the instruction at +0x95.
  - Rebuilds the network whenever the town changes.
  - A route is the shortest chain of linked points (Dijkstra) from the point nearest the player to the point nearest the target. Both must be within 15 m of the network. Leading points already passed and trailing points beyond the target are dropped.
- **Navigator.cs:**
  - The beacon sits on the next route point. When the player is within 2 m, a soft tick (tracking.wav) plays and the beacon moves to the next point. After the last point it goes to the target.
  - The route is re-planned every 3 s, so leaving it corrects itself.
  - Where there is no network (fields, dungeons, Chaos Gate areas), it stays a straight line, as before.

**Undo:** put back the 0.3.7 HackGU.Accessibility.dll.

## Change 24. 2026-11-24, about 6:00 PM Central

**What:**
- The crash when picking a target is fixed.
- The town network addresses are checked before use.
- Other players and story characters are listed as people.

Version 0.4.1.

**Why:** 0.4.0 crashed when TheBlindOni looked for the Save Shop.

The log line was: "links count 0xF800E0, links 0xFFFFFFFFD080865E, points 0xF80140". The link-table global was wrong, because the mod read the rel32 of "48 8B 35" at pattern offset +53 instead of +54. Picking a target read through that bad address, and the game crashed.

Checked against the game file, offset +54 gives 0xF80108, which is right.

The same log shows the names working. Mac Anu has:
- "Save Shop" and "Kiosk" (ccGobjNpc)
- doors named "Material Shop", "Equipment Shop", "Magic Item Shop", "DX Weapon Shop", "Bike Shop", "@HOME", and the houses of Dr. Pao, Dr. Kubo and Dr. Kepel
- "Warp Point", "Wooden Box" and "Chaos Gate"
- ccGobjPc named "Wing", "NOVA", "Borscht", "Kestrel Clerk" and "Empireo Clerk"
- ccGobjSpc named "Haseo", "IYOTEN" and "Asta"

So ccGobjPc are the other players of The World, not spare copies of the player, and ccGobjSpc are the story characters.

**Changed:**
- **Pathing.cs:**
  - The links global is read from +54, relative to +58.
  - All three globals must lie inside the part's own image, or the network is not used at all.
- **World.cs:** ccGobjPc and ccGobjSpc are people. The player is still the one the camera looks at (Haseo).

**Undo:** put back the 0.3.7 HackGU.Accessibility.dll, which has no pathfinder.

## Change 25. 2026-11-24, about 6:45 PM Central

**What:**
- The town route tolerance is wider, and its distances are logged.
- The player choice stays on Haseo.
- Choice-window cursors are also polled.

Version 0.4.2.

**Why (from TheBlindOni's play, 17:51 to 18:03):**
- **Mac Anu built its route network** ("65 points, 157 links"), but every target fell back to a straight line. The player or target was more than 15 m from the nearest route point.
- **The player kept switching** between ccGobjSpc #68, #69 and #70 (Haseo, IYOTEN, Asta). The party walks right behind Haseo, near the camera's look-at point.
- **The Chaos Gate set up a choice window** for "Lost Ground / Guild / Server / New / Old", but no cursor move was ever logged. That menu moves its cursor without the CursorUp and CursorDown functions.
- **Still open:**
  - The save menu, conversation menus and the field objective are not read yet.
  - Fields have no route network, so the beacon to the treasure in the first field led straight into walls.

**Changed:**
- **Navigator.cs and Pathing.cs:**
  - Route ends may be up to 60 m from the network (was 15 m).
  - When a route is refused, the log gives both distances and the metre size.
- **World.cs:** the current player is kept unless another character is more than 1.5 times nearer the camera's look-at point, and the current one is over 3 m from it.
- **Choice.cs:**
  - Every pump, the cursor at +0x2A8 of each window seen in the last 2 minutes is read again with ReadProcessMemory, which cannot crash on freed memory.
  - A change speaks the new line.
  - Cursor moves already spoken through CursorUp and CursorDown are not repeated.

**Next:**
- Find field and dungeon collision for a field pathfinder.
- Find the save, conversation and Chaos Gate menus' own cursors.
- Find the field objective text.

**Undo:** put back the 0.4.1 HackGU.Accessibility.dll.

## Change 26. 2026-11-24, about 6:20 PM Central

**What:**
- The Save Shop menu, the Talk Menu and the save file list are read as the cursor moves.
- Fields and dungeons have a walking pathfinder built from the game's collision meshes.

Version 0.4.3.

**Why (from TheBlindOni's play, 17:51 to 18:03):**
- **Save Shop (Save / Load / Talk / Cancel) and the Talk Menu (Talk / Trade / Gift)** drew every item in white, so there was no colour highlight to follow, and they don't use the choice window.
- **The decompiled code shows they are VerticalMenuCtrl menus.** This is a separate list class, also used by the Gatekeeper, Platform and Warp Point menus.
- **The save file list** is its own window. It draws only the file under the cursor.
- **The beacon walked into walls in the first field.** Fields have no route network.
- **Collision mesh found.** Every CCS model file can carry a collision mesh, chunk type 0x0B00, read by FUN_18016FB10 in libccs2.cpp. The mesh is stored as triangles of 0xA0 bytes, with the three corners at +0x20, +0x30 and +0x40.

**Changed:**
- **New Menu.cs:**
  - Hooks VerticalMenuCtrl SetItems (vol1 0x579470), CursorUp (0x57A6C0) and CursorDown (0x57A7B0).
  - On each move it reads the item under the cursor: cursor at menu+0x64, items listed from +0x68, text at item+0x28.
  - Each menu's cursor is also polled for 2 minutes.
  - Hooks the save file window's draw (0x618250). File under the cursor = short(+0x94) * short(+0x7C) + short(+0x9C).
  - Speaks "File N, No Data" or "File N, <chapter name>". The chapter name is read from the file records at global 0xF844F8 and message 0x5A6 + chapter.
- **New HitNav.cs:**
  - Hooks the collision mesh reader (0x16FB10) and copies every mesh's triangles when it is read.
  - Meshes read within 5 s of each other count as one area. The last 6 areas are kept.
  - The area is laid on a grid of 50-unit cells, with up to 3 floor heights per cell.
  - A cell is walkable if a floor triangle lies under it and no wall crosses the 30 to 160 unit band above the floor.
  - Steps may climb 45 units. Diagonal moves can't cut corners.
  - Routes use A*, then are straightened where a straight walk stays on walkable cells.
  - Tested offline with a 20 m room and a 16 m wall: the route went around the wall's end.
- **Navigator.cs:** where there is no town route network, the beacon follows the HitNav route. The log says why when there is none.
- **GameText.cs and PartLoader.cs:** call the two new parts.

**To check in the log next time:**
- "[HitNav] collision mesh" lines when a field loads.
- "[HitNav] grid built".
- "[Nav] walking route to ..." or "no walking route ...: <reason>".
- "[Menu]" lines for the Save Shop and Talk Menu.
- If the route says "player is not over any known floor", the meshes are not in world coordinates and need their object transform.

**Undo:** put back the 0.4.2 HackGU.Accessibility.dll.

## Change 27. 2026-11-24, about 6:45 PM Central

**What:**
- The collision pathfinder actually turns on now, and it is used first in towns too.
- Near targets no longer use the town route network.
- Unplaced objects are no longer offered as targets.

Version 0.4.4.

**Why (from TheBlindOni's play, 18:27 to 18:33 in Mac Anu):**
- **The beacon pulled him away from the Chaos Gate.**
  - At 18:29:43 the gate was 9 m away. The town network gave a 1-point route, and that point sat away from the gate.
  - He followed it to the plaza edge and stood stuck at about (-88, 20828) for over two minutes while turning.
- **"collision mesh reader in hackGU_vol1.dll: not found".** One byte of the 0.4.3 search pattern was wrong (0x48 where the code has 0x49, the "lea rbp, [r11-0x38]" instruction), so the collision pathfinder never ran.
- **Several targets were at exactly (0, 0, 0):** "@HOME", "Bike Shop" and both "Wooden Box". These are objects the town has not placed, which is why a "Wooden Box, 109 metres, below" was offered.
- **The menu fix worked:** the Talk Menu read "Talk / Trade / Cancel" and every cursor move.

**Changed:**
- **HitNav.cs:** pattern byte fixed. It now matches exactly one place in vol1.
- **Navigator.cs:**
  - The order is now the collision route first, then the town network only for targets 15 m or more away, then a straight line.
  - On a collision route, a route point counts as reached at 1.5 m (150 units), so corners aren't cut into walls.
  - Objects at (0, 0, 0) are left out of the target list.

**Undo:** put back the 0.4.3 HackGU.Accessibility.dll.

## Change 28. 2026-11-24, about 8:25 PM Central

**What:**
- Fields and dungeons route along the game's own map of 16 m pieces.
- Enemies play Amethyst's enemy sound in 3D.
- Chimes for a Rengeki chance and for full Morale.
- Text the game draws without measuring is now read: the PC desktop and battle panels.

Version 0.5.0.

**Why (from TheBlindOni's play, 18:38 to 20:03):**
- **Wiggling to find bridges.** He had to wiggle around to find the bridges joining the islands.
  - The log shows every route that test was a straight line: "player is not over any known floor" 2,326 times for the treasure alone.
  - The collision meshes are each piece's own shape, centred on 0,0, so they are not where they sit in the world. A 16 by 16 m dungeon piece was read over a dozen times.
  - The decompiled field generator (FUN_1802F77A0, FUN_1802F7D80) keeps a 40 by 40 grid of 1600-unit cells with up to 5 floors. Item boxes sit at cell centres, for example 32800 = 20 x 1600 + 800.
- **Combat:**
  - He asked for FF7 Remake style enemy cues. Amethyst has given permission to use all of his sounds.
  - Skill Trigger and full gauges: research (GamesRadar and the .hack wiki) says rings around the enemy mean a skill now makes a Rengeki. Rengeki raises the party's Morale, and full Morale allows Awakening.
- **Desktop (mail, forum, news, Crimson VS, data manager) and battle panels** were not read. The game draws much of its text with FUN_18013F830 (332 call sites) without the measure function the mod hooked.

**Changed:**
- **New TileNav.cs:**
  - Reads the map at *(0xF84C10)+0xC48: piece type +0x2B0, turn +0x4130 and room +0x4A630, each [40][40][5]. The floor comes from short +0x12 of the object in 0xF82CA0.
  - Routes piece to piece (breadth-first search) through the middle of each shared side, then straight to the target.
  - The map is logged once per floor (type:turn:room per cell).
- **Navigator.cs:**
  - The order is now the map route, then the collision meshes, then the town network, then a straight line.
  - Stuck check: if the player gets no nearer the next side for 10 s, that side is closed, a soft roadblock sound plays, and the route is planned again.
  - With no route found, the planner now retries once a second instead of every pump.
  - Enemy cues: the 4 nearest enemies within 25 m play enemy.wav from where they stand. They repeat every 0.6 s up close and every 2 s at 25 m, louder when nearer.
- **New Combat.cs:**
  - Hooks the ccSkillTriggerOk state setter (0x23DFC0). State 1 starts the ccComboFinish rings, and nosight-rengeki.wav plays: two quick high notes.
  - Polls Morale (short +0x3C of the 0xF82CA0 object, out of 100). When it reaches 100, nosight-morale-full.wav plays: a rising chord.
- **GameText.cs:**
  - Also hooks the plain text draw (0x13F830) in vol1 and the title, with the colour taken from its font state.
  - Text with no letters (HP, damage numbers) is logged but not spoken.
- **Sounds:** added nosight-rengeki.wav and nosight-morale-full.wav. Both were made for this mod.

**To check in the log next time:**
- "[Tiles] floor N: ... pieces" map dump.
- "[Nav] map route to ...".
- "[Tiles] side ... marked closed".
- "[Combat] Rengeki chance" and "[Combat] Morale N".
- Desktop and Skill Trigger "[Shown]" lines.

**Undo:** put back the 0.4.4 HackGU.Accessibility.dll.

## Change 29. 2026-11-24, about 9:00 PM Central

**What:** story objectives become beacon targets, and the beacon turns on to the nearest one by itself, like FF7 Remake. Version 0.5.1.

**Why (from TheBlindOni's play, 20:23 to 20:38):**
- **The menus read well.**
- **Ovan's objective had no target.** After the reformat the game says "(I've gotta find Ovan! He might be in town.)" and "Sometimes your next destination is indicated on the map by a cursor."
  - Ovan is not an object in town, so there was no target for him.
  - StrategyWiki: the player follows the blue circles on the map to Central, then the Harbor, then the Mercenary district.
- **The game's own checks.** The decompiled event code waits for the player to reach a place with FUN_180387A10(place, shape, radius, inside), called every frame.
  - The place record (table 0xAF13B0, 0x1C bytes) names a point.
  - FUN_1806731C0 gives that point's world position, in towns, fields and dungeons.
- **Log spam.** The planner logged "no map route" every second in town.

**Changed:**
- **New Objectives.cs:**
  - Hooks the place check. For every "is the player inside" check (sphere or box), it reads the place's area fields, the same way the game does, and the point position.
  - Places checked in the last 3 seconds are targets named "objective".
- **Navigator.cs:**
  - New target group "objectives". Objectives are listed first in every group.
  - When an objective appears and nothing is targeted, or the previous objective is done, it becomes the target, the beacon turns on, and it is announced with distance and direction. This happens once per place.
  - When an objective stops being checked (it was reached), the arrive sound plays instead of the roadblock sound.
  - "No route" reasons are logged once per target.

**To check in the log next time:**
- "[Goal] objective place N at x y z, radius r".
- "[Nav] new objective, beacon on".

**Undo:** put back the 0.5.0 HackGU.Accessibility.dll.

## Change 30. 2026-11-24, about 9:05 PM Central

**What:** text that types itself out is read once, when it's all on screen. Version 0.5.2.

**Why (from TheBlindOni, and the 20:23 to 20:38 log):**
- **Read again letter by letter.** After a line was already read, the mod read it again a letter at a time.
  - The new plain text draw hook (0.5.0) sees a typing line drawn each frame a few letters longer: "Woul", "Would", "Would y" and so on.
  - The log has 101 spoken lines that were only the start of the next one.
- **Counters read on every tick.** The PC start-up counter ("57256164 / 64332711 MB") was read at every step.

**Changed (GameText.cs):**
- Newly shown text now waits. It is read only after nothing longer that starts with it has appeared for 0.4 s.
- It is not read if it is the start of, or the same as, anything read in the last 10 seconds (the full line often comes first through the message lookup).
- Text that differs only in its digits from something read in the last 5 seconds is skipped.
- Text that waited is read after, not over, anything being read right away (menu highlights, choices).

**Undo:** put back the 0.5.1 HackGU.Accessibility.dll.

## Change 31. 2026-11-24, about 9:10 PM Central

**What:**
- A page of text that appears all at once is no longer read whole.
- New controller chords read it one line at a time.

Version 0.5.3.

**Why (from TheBlindOni):**
- **The news page read all at once.** When the PC desktop came up (20:24:39), the whole news page was drawn in one go and every line was queued: about 70 lines of headlines and articles from every section.
- **He asked** that only what he is on be read.

**Changed:**
- **GameText.cs:**
  - If more than 8 new lines become ready in the same moment, only the first is read. The page is kept to be read line by line.
  - Smaller amounts of text are read as before and added to a list of the last 60 lines.
- **Pad.cs:**
  - Select + D-pad Down reads the next line of that page, or of recent text.
  - Select + D-pad Up reads the line before.
  - At the first or last line a soft tick plays instead of words.
- **Navigator.cs:** the two chords work everywhere, including the PC desktop where there is no player.

**Undo:** put back the 0.5.2 HackGU.Accessibility.dll.

## Change 32. 2026-11-24, about 9:20 PM Central

**What:**
- Objective places should now be found.
- The collision-mesh routes are switched off.

Version 0.5.4.

**Why (from TheBlindOni's play, 21:04 to 21:13):**
- **No objective, found one scene by luck.** The log has no "[Goal]" line at all, so no objective was ever offered.
  - The place check was hooked (0x387A10), but every place was dropped without a word.
  - The game starts the position with z = 100000 and treats z still at 100000 as "no point" (the check compares uStack_50, the z half).
  - 0.5.1 started w at 100000 instead. The point function never writes w, so every place looked empty.
- **Wrong collision routes in town.** "walking route to Vanguard: 20 cells" came from the collision meshes, which are in each piece's own coordinates. They were wrongly laid near the middle of Mac Anu.

**Changed:**
- **Objectives.cs:**
  - The position starts with z = 100000 and the place is used only if z was changed.
  - Every kind of event check (place, shape, radius, inside, result) is logged once.
  - The log says why a place was not used: area kind, area numbers, no point, or no position.
- **Navigator.cs:** HitNav routes are no longer used. The order is now objectives and other targets through the field map, then the town network, then a straight line.

**Undo:** put back the 0.5.3 HackGU.Accessibility.dll.

## Change 33. 2026-11-24, about 9:35 PM Central

**What:** the objective finder now logs its reason on every path, and calls the game's point function directly. Version 0.5.5.

**Why (from TheBlindOni's play, 21:22 to 21:29):**
- **The game's checks are seen.** It checked Mac Anu places 2, 3, 5 and 7 (box shapes 8, 14 and 31, "inside") while the story waited for the Harbor.
- **Every place was still dropped without a word.** Not one "not used" or "objective place" line appeared, so the drop happened on a path with no log, or by an error that was swallowed.
- **The table says these are Mac Anu points.** In the game's file, places 0 to 11 are area kind 1, area 0/0/0, with points 0, 1, 2, 3, 4, 5, 7, 8, 9, 10, 14 and 12.

**Changed (Objectives.cs):**
- Errors are logged, with their type and message.
- These cases are now logged too: game state not ready, other area words, other floor, and no point function.
- A place that is used is logged with its point and position.
- The point position function is called through a direct function pointer instead of a marshalled delegate.

**Undo:** put back the 0.5.4 HackGU.Accessibility.dll.

## Change 34. 2026-11-24, about 9:55 PM Central

**What:** objective places in town are no longer dropped over area words. Version 0.5.6.

**Why (from TheBlindOni's play, 21:46 to 21:49):**
- **All four places were dropped.** Mac Anu places 2, 3, 5 and 7 were all dropped as "other area words".
- **The place records are kind 3 at run time.** Town is also kind 3 in the point function, FUN_1806731C0. So the field-style area word check ran, and it doesn't match in town.
- **The player walked to the Harbor** (y about -2400) in the same area, so these places are in the area he is in.

**Changed (Objectives.cs):**
- A place whose area words or floor differ is logged with all the values and the point, and then tried anyway.
- It is used if the game gives its point a position (z changed from 100000).
- The "not used" lines are now logged once per reason, not once per place.

**Undo:** put back the 0.5.5 HackGU.Accessibility.dll.

## Change 35. 2026-11-24, about 10:15 PM Central

**What:**
- The beacon now follows the newest objective.
- Town routes get around points the player can't reach.
- Routes are logged.

Version 0.5.7.

**Why (from TheBlindOni's play, 21:51 to 22:08):**
- **"Makes a sound now, doesn't lead me where we need to go yet."**
- **Objectives were found:**
  - place 3 at (0, 2494)
  - place 2 at (0, 18350), the plaza
  - place 5 at (4402, -2447)
  - place 7 at (4200, -17520)
- **The first step worked.** The scene with "I saw him head towards the Harbor" played after he reached place 3.
- **Several checks run at once**, so the nearest one is not always the story's step. The beacon went to place 5 first, then to place 7, which only appeared after that scene.
- **Stuck on the way to place 7.** From 21:54:54 to 21:58 he walked back and forth along y = -5120. The town route kept pointing at a point he could not reach from there.

**Changed:**
- **Objectives.cs:** each place remembers when it was first checked.
- **Navigator.cs:**
  - The automatic objective is now the newest place that hasn't been used yet, not the nearest.
  - When a newer one appears, the beacon switches to it, unless you have picked a non-objective target.
  - The stuck check (no nearer to the next point for 10 s) now also works on town routes: the point is avoided, the soft roadblock sound plays, and the route is planned again.
  - Each new town route is logged with all its points.
- **Pathing.cs:** routes skip avoided points until the town's network is rebuilt.

**Undo:** put back the 0.5.6 HackGU.Accessibility.dll.

## Change 36. 2026-11-24, about 10:35 PM Central

**What:** town routes walk over Mac Anu's collision floor between route points, and objective choice is steadier. Version 0.5.8.

**Why (from TheBlindOni's play, 22:12 to 22:26), "still couldn't get past the part I already found on my own":**
- **The story step is place 7 (4200, -17520), the Harbor District.**
  - The town route to it ran from (-2456, -4237) to (7900, -4700) in one long townspeople's link.
  - He walked back and forth along y = -5120 between x -2200 and 3600 for four minutes.
  - The stuck check closed the wrong point (2900, -7200).
- **Place 5 (4402, -2447) is a hint spot.** Reaching it shows "This isn't the Harbor District."
- **The pause cut the target.** After a scene the objective was dropped ("objective done") because the checks pause for over 3 s.
- **Mac Anu's own collision meshes look like they are in world coordinates after all.**
  - 651 triangles from (-4000, -11378) to (4000, 7384), and 571 from (-2917, -6011) to (7644, 12029). These cover the centre and harbour where he walked.
  - In 0.4.x the "not over any floor" cases were the plaza (y about 20800), which those meshes don't reach.
  - Only the 16 m dungeon pieces are in their own coordinates.

**Changed (Navigator.cs, Objectives.cs):**
- **Collision routes (HitNav) are back.** They are used when both ends are on a known floor.
- **Town routes walk on the floor.** The beacon walks over the collision floor to each next route point, round rails and walls. It is re-planned every 2 s and steps on at 1.5 m.
- **Objective choice:**
  - The newest checked place is always the one the beacon goes to when nothing else is chosen, or when it is following an older objective.
  - An objective now counts as gone only after 8 s without a check.

**Undo:** put back the 0.5.7 HackGU.Accessibility.dll.

## Change 37. 2026-11-24, about 10:45 PM Central

**What:** the beacon prefers story steps over hint spots. Version 0.5.9.

**Why (from TheBlindOni's play, 22:30 to 22:37), "still not working right":**
- **Hint spots won.** The "newest place" rule sent the beacon backwards. Places 2 (the plaza, by the warp) and 5 ("This isn't the Harbor District") are first checked a few seconds after place 3, so they won as "newest".
- **Two kinds of check.** The two real steps so far (place 3, then place 7 for the Harbor District) are both checked with box shape 14 and radius -1. The hint and side spots use radius 0.
- **Stuck again.** The walk south to place 7 still got stuck around (3300 to 5000, -4059), with route points 43 and 44 avoided.
  - That part needs testing at the game itself, not guessing from logs.

**Changed (Navigator.cs, Objectives.cs):** places checked with radius -1 come first. Then the newest first. Places with other radii are used only when no radius -1 place is waiting.

**Undo:** put back the 0.5.8 HackGU.Accessibility.dll.

## Change 38. 2026-11-24, 10:45 to 11:05 PM Central

**What:**
- Test session at the game itself (Claude driving, with TheBlindOni's go-ahead).
- Added walked trails, a test autopilot, a debug dump and a fix for corner-cutting town routes.

Versions 0.6.0 to 0.6.3.

**Found at the game:**
- **Mac Anu's collision meshes cover only the town centre**, about (-4000 to 7644, -11378 to 12029). The plaza and the outer districts, the Harbor District included, have none.
- **The townspeople's network is the only map for the rest**, and some of its links cut through buildings.
- **Following the beacon toward the Harbor**, the character ran into a wall at (-1660, -3269).
  - Pathing.Route had dropped the corner point (-2456, -4237), because the player was "nearer the next point" than that point was.
  - That sent him straight at (7900, -4700) through a building.
- **The stuck check closed route points while the player was only standing still**, for example point 46 at 22:42.

**Changed:**
- **New Trails.cs:**
  - Wherever the player walks, the mod lays a trail point every 1.5 m and joins each to the one before. Jumps of over 8 m (warps, scenes) are not joined.
  - Trails are saved per area in the mod's Trails folder (Mac Anu is k1_0_0_0.txt) and loaded again next time.
  - Routes use walked trails first: Dijkstra over the trail, kept to points where it turns.
  - Tested: the beacon and autopilot went over the trail from the plaza to the first story spot.
- **Navigator.cs:**
  - Route order is now: field map, then walked trails, then collision floor, then the townspeople's network, then a straight line.
  - Route points count as reached at 2 m on trail and floor routes.
  - The stuck check only counts while the player is actually moving (at least 6 m walked without getting closer).
- **Pathing.cs:** the first route point is dropped only when the player is within 3 m of the stretch from it to the next point.
- **Test tools (keyboard, for fixing routes in one session):**
  - F11 writes the collision meshes, the town network and all targets to the mod's NoSightDump folder.
  - F12 turns a test autopilot on or off. It pushes the left stick (through the controller reader hook) toward the beacon point, turned into the camera's direction.
  - If NoSightDump\goto.txt exists when F12 is pressed, the autopilot walks those points ("x y" per line) instead. That way a route can be walked and recorded without restarting the game.

**Next:** one walk from the centre to the Harbor District with the autopilot, recording the trail, so the beacon has a proven route there.

**Undo:** put back the 0.5.9 HackGU.Accessibility.dll.

## Change 39. 2026-11-24, about 11:20 PM Central

**What:**
- One-pass test walk to the Harbor District, which worked.
- Routes no longer turn the player back.

Version 0.6.4.

**The walk (23:13 to 23:18, one game session, no restarts):**
- **First story spot.** The autopilot followed the walked trail from the plaza to the first story spot, and the scene played.
- **Following the beacon toward the Harbor**, it went back and forth between (-2400, -4200) and (-225, -4135).
  - Each 3-second replan started from the nearest route point. That point was behind the player, so he was sent back.
- **The townspeople's network itself is walkable to the Harbor District.** Walked as set points, it went:
  - (0, -4400)
  - (7900, -4700), over the bridge, up to z 530
  - (7900, -7200)
  - (2900, -7200)
  - (2900, -11800)
  - (6400, -12000)
  - (6400, -17400)
  - (4200, -17450)
- **The Harbor scene played on arrival** ("Oh my god! That player looked really hot!", 23:18:40).
- **The Mac Anu trail** (Trails\k1_0_0_0.txt) now has 370 points and 461 links, from the plaza through the centre to the Harbor District. A copy is kept in NoSight_fixes\Trails.

**Changed:**
- **Pathing.cs:**
  - Distances are now worked out from the target's end.
  - The start is the route point that makes the whole trip shortest (the walk to it plus the route from it), not simply the nearest.
- **Trails.cs:** the same rule for walked trails. The 0.6.3 trail route also hopped back to a point behind the player.

**Undo:** put back the 0.6.3 HackGU.Accessibility.dll.

## Change 40: battle tracking sound, menu poll fix, objective beacon fix (2026-11-25 00:48)
Version 0.6.5.

**Why:** after the 0.6.3 test TheBlindOni said:
- The battle sound was the wrong one. He wants FF7R's lock-on sound (Amethyst's tracking.wav from the current target).
- There was so much sound in the fight that he couldn't tell whether the Skill Trigger was read.
- He couldn't save, and the pathfinder has to be ready for the next test.

**What the log showed (0.6.3, 23:09 to 00:32):**
- **The Skill Trigger was read.** When R1 opened it, "Gale Blade" (message TW11_1name) was spoken, and then "Gale Blade!" when it was used.
  - Each time, a stale "Talk" from an old Talk Menu interrupted first. That happened 21 times in the fights.
  - The mod keeps polling each menu it has seen for 2 minutes. The Talk Menu had been freed and its memory reused, so its "cursor" changed and the old item was said again.
- **Objective place 73** (29000, 36200) started after the dungeon's last "objective done", but no beacon came on.
  - The auto-objective only looked at things that passed the current target filter.
- **Saving:** .hack//G.U. saves only at a Save Shop in a town (or from the desktop), never inside an Area. The Save Shop is a person named "Save Shop" in the people list in Mac Anu.

**Changed:**
- **Combat.cs, the target cursor.**
  - The battle HUD keeps a ccTargetCursor (vtable 0x8A4478) at *(0xF82E40) + 0x2B18. Its state is at +0x08 (3 = hidden), and where it is drawn is at +0x40, eased toward the target at +0x90.
  - While the cursor shows with an enemy within 15 m of it, the mod counts it as a battle. tracking.wav plays from the cursor in 3D.
    - Up close it plays every 0.18 s, slowing to every 0.9 s at about 18 m. It gets quieter with distance.
  - The battle ends 1.5 s after the cursor hides.
  - The log gets "battle: target cursor at ...", "target at ..." every 3 s, and "battle over".
- **Navigator.cs:**
  - The walking-time enemy cues (enemy.wav) and the beacon are paused while a battle is on.
  - Auto-objective now uses every objective, whatever the target filter is.
- **Menu.cs:** a polled menu is still read only if its item count, first item and first item's text are the same as when it was read. Otherwise it is forgotten. This stops the stale "Talk".

**Undo:** put back the 0.6.4 HackGU.Accessibility.dll.

## Change 41: no stick takeover in scenes, trail legs that don't cut corners, story steps first (2026-11-25 01:50)
Version 0.6.6.

**Why:**
- TheBlindOni couldn't skip small scenes or move to another choice.
- He walked in circles looking for the third story point in Mac Anu (the Harbor District).

**What the log showed (0.6.5, 01:06 to 01:36):**
- **The debug autopilot (F12) was switched on and off several times.** Plain F12 is also Steam's screenshot key. Once on, the autopilot kept pushing the left stick, through scenes and the "Skip?" choice too.
- **The Harbor beacon came on by itself at 01:15:46** (place 7, 4200 -17520).
  - The walk went over the bridge and then pressed against a wall at (7268, -6737) for 2 minutes. The trail leg ran straight from there to (4429, -7265) and cut across the ramp's side.
  - The stuck check never fired, because it needed 6 m of movement and a player pressed against a wall barely moves.
- **Next and Previous also listed the hint places** (by the plaza warp, and "This isn't the Harbor District"), so the real story step was hard to tell apart from them.
- **Some scene lines were read one letter at a time** ("h", "s", "i" ...).

**Changed:**
- **Pad.cs and Navigator.cs, the autopilot:**
  - It now steers only when the player is free: there is a player position, and no choice window or menu has been read in the last 3 s.
  - It gives way to the player's own stick (past 40 of 127) and to the d-pad.
  - The debug key is now Ctrl+F12.
- **Trails.cs, legs:**
  - A straight leg runs on only while every trail point it skips stays within 60 units of it, and it stays under 900 units long. The old rule (keep turns of more than 20 degrees) let long legs cut corners.
  - The hop from the player to the first trail point costs 3 times as much as the same distance along the trail, so the start is the near trail point, not one across a rail.
- **Navigator.cs, stuck on a trail:**
  - Trail routes now have the stuck check too.
  - With the autopilot walking, the player counts as stuck after 6 s without getting nearer, with no movement needed.
  - Stuck on a trail switches that route to every trail point ("stuck on a trail leg ..., following every trail point" in the log).
- **Objectives.cs:** while a story step (a radius -1 place) is waiting, the radius 0 places (hints and traps) are left out of the target list.
- **GameText.cs:** text drawn as a single character is not read.

**Undo:** put back the 0.6.5 HackGU.Accessibility.dll.

## Change 42: routes start at the nearest point, not a far one behind a wall (2026-11-25 11:55)
Version 0.6.7.

**Why:** TheBlindOni said the pathfinder still wasn't leading him anywhere useful.

**What the log showed (0.6.6, 11:24 to 11:36):**
- **Mac Anu's first two story steps worked by trail:** place 3 at 11:26 and the Harbor District (place 7) at 11:28.
- **The next step is place 10 at (-13300, -3600)**, the Mercenary District. Online guides give the order as Central, then the Harbor, then the Mercenary District.
  - There is no trail to it yet, so the townspeople's network was used: points 19, 20, 21, 22 and so on, south and then west round the harbour.
- **The route's start was chosen as "walk to it plus the route from it, shortest".** The walk to the start was a straight line, and point 22 (-4400, -17500) looked shortest straight through the Harbor District's west wall.
  - TheBlindOni was sent into the wall at (-735, -17256) and then (-2320, -17268).
  - The stuck check then blocked points 22 and 23, which are on the real way.

**Changed:**
- **Pathing.cs:** the start can only be a route point within 4 m of the nearest one.
  - Checked against the dump's network: from all four places TheBlindOni stood in the harbour, the route now goes 17 or 63, then 19, 20, 21, 22 ... 28.
- **Trails.cs:** the same rule, within 3 m of the nearest trail point (it replaces the 0.6.6 "3 times the hop" rule).

**Undo:** put back the 0.6.6 HackGU.Accessibility.dll.

## Change 43: dungeon routes across floors, autopilot waits while a menu is drawn (2026-11-25 12:35)
Version 0.6.8.

**Why:** TheBlindOni got through Mac Anu, but was stuck on the second floor of the cave-style dungeon he was sent to ("Δ Peaceful Leading Freedom" type).

**What the log showed (0.6.7, 11:42 to 12:11):**
- **Mac Anu all worked:** place 3, the Harbor (7), the Mercenary District (10), then the Chaos Gate.
- **The battle sound worked:** "battle: target cursor at 34338 51288", then "battle over" after each fight.
- **In the dungeon, the map routes and objectives worked** for places 71, 72 and 76 (three "objective done").
- **Then "(I should be able to get to the lower floor from here)".** The next place, 73 (29000, 36200), is on the lower floor.
  - The map route only looked at the current floor: "target cell 18,22 is not on the map of floor 0".
  - It fell back to a straight line, so the beacon pointed through walls.
  - The way down is the ramp pieces at cells 10 and 11, 30 and 31 (room 8, types 5E, 5F, 62, 63). Walking west off them (cell 9,30, height -303) leaves floor 0's map.
- **At the Chaos Gate the Warp Menu said "Warp Menu", "Cancel", "Warp Menu" ... 48 times.**
  - The autopilot started pushing the stick again 3 s after the menu opened, which moved the menu's cursor.

**Changed:**
- **TileNav.cs:**
  - Routes now cover all 5 floors of the map.
  - A step to a neighbouring cell that is empty on the current floor but filled on the floor below or above counts as a way between floors. It is cheap when both cells have the same room number (a ramp carries its room on), and dear otherwise.
  - The player's and the target's floor is found from their cells when they're not on the current floor (on a ramp, the game still says floor 0).
  - Closed sides now remember both floors.
  - Every floor of a new map is written to the log once.
- **GameText.cs and Navigator.cs:**
  - The autopilot doesn't steer while any line of the latest menu or choice is still being drawn on screen, or for 1.5 s after one was read.
- **Choice.cs:** the recent-lines list is now locked while it's rebuilt.
- **Navigator.cs:** the debug autopilot key is now Ctrl+Shift+F12.

**Not done yet:** the Chaos Gate's Area Word screen draws every word in white. Which three words are picked (the field's name), and the field's details (level, mission, monsters), still need their own reader.

**Undo:** put back the 0.6.7 HackGU.Accessibility.dll.

## Change 44: the way down a dungeon floor is the ramp past its Platform (2026-11-25 13:10)
Version 0.6.9.

**Why:** TheBlindOni was stuck again in the cave ("Peaceful Leading Freedom", the Beginners Tour) at about the same point. He collected Chim Chims and wondered whether something needed powering.

**What the log showed (0.6.8, 12:24 to 12:46):**
- **The floor maps (now logged for every floor):**
  - Floor 0 covers cells x 10 to 26, y 18 to 33.
  - Floor 1 covers x 12 to 28, y 9 to 23.
  - Their cells overlap on the grid, but they are separate places.
- **The piece turn byte marks special rooms.**
  - Floor 0: room 1 (turn 1, types 42 to 45) is by the entrance Platform at (44700, 51200). Room 8 (turn 5, types 5E to 63) is the ramp down.
  - Floor 1: room 2 (turn 6, types 64 to 67) is the ramp you arrive by. Room 0A (turn 2) is the goal room.
- **At 12:29:53 TheBlindOni was down the ramp, at (13768, 49177), height -450**, beside the second Platform (13450, 49204, -450). He was on the slope between floors.
  - The 0.6.8 "step to a cell on the floor below" rule took overlapping cells as ways down and sent him back east ("24 pieces, floors 0 to 1").
  - Then it closed 15 real sides on floor 0 while he walked into walls.
- **The Chim gadgets** (Steam Switch, Chim Tram, Chim Chim Hole, Chim Button) are for Chim Spheres. A guide says kicking a Steam Switch releases Chim Chims and Chim Spheres power steam technology. They are not what was blocking the way down.

**Changed:**
- **TileNav.cs:**
  - Removed the 0.6.8 floor-to-floor steps.
  - A target on another floor now routes on the current floor to that floor's ramp room (turn 5 going down, turn 6 going up). It goes out the ramp's open side that has a Platform beyond it, to 2.5 pieces past the ramp, so the walk carries on down the slope.
  - Off the map but within 3 pieces of a ramp: keep going out (or back in, when the target is on this floor).
  - The game's floor number is logged when it changes ("floor changed ... player at ..."), to check how the next floor is entered.
- **Navigator.cs:** passes the Platforms' positions to TileNav.

**Undo:** put back the 0.6.8 HackGU.Accessibility.dll.

## Change 45: quieter enemy cues, desktop help read at once, Data Manager Yes/No (2026-11-25 13:45)
Version 0.7.0.

**Why:** TheBlindOni got through the whole cave, down to floor 1, past the Steam Doors and to the Beast Statue. He said:
- The enemy cues were too loud, and came too early, from too far away.
- In battle he couldn't always tell whether the sound was leading him to the enemy, though he likes the battle sound.
- On the desktop, each icon was read after the one before had finished, so it lagged behind his cursor.
- The Data Manager came out wrong.

**What the log showed (0.6.9, 13:02 to 13:26):**
- **The floor change worked:** "floor changed 0 to 1, player at 20839 36609", which is floor 1's way-up ramp. Places 73, 74, 75 and 78 followed.
- **Desktop icons are help lines** ("THEWORLD = Launch The World. <iconOK>: Confirm <iconSELECT>: Return to Title Screen"). They went through the 0.4 s typewriter wait and were queued, each with the full button legend.
- **The Data Manager's Yes/No draws both answers white, then dims the one not chosen** (65 65 65).
  - The colour highlight took the dimmed No as the choice, so "No" was said while the cursor was on Yes.
- **The Data Manager's file list** (01 LV 50 11/25/26 ..., 02 LV --- ...) draws every row the same colour, so which file is picked isn't known yet.

**Changed:**
- **Navigator.cs, enemy cues (walking only):**
  - Now within 15 m (was 25 m), the 2 nearest (was 4).
  - Half as loud.
  - Every 1 s up close to 2.6 s at 15 m (was 0.6 to 2 s).
- **Combat.cs:** the tracking sound now plays from the cursor's target position (+0x90), not the eased drawing position (+0x40), so it is where the enemy is right now.
- **GameText.cs:**
  - A known help line with button icons is read at once, cutting off the last one.
  - Its button legend is read only if it wasn't read in the last minute.
  - A dimmed Yes or No highlight is read as the other answer.

**Not done yet:** a reader for the Data Manager's file list.

**Undo:** put back the 0.6.9 HackGU.Accessibility.dll.

## Change 46: battle tracking louder up close, quieter far away (2026-11-25 13:40)
Version 0.7.1.

**Why:** TheBlindOni doesn't want a separate "in range" sound, because fights are too fast for it. He wants the tracking sound to be properly 3D: clearly louder, and faster, the closer he is.

**Changed:**
- **Combat.cs, tracking level:** now 1 / (1 + metres / 2.5), so full up close, half at 2.5 m, a quarter at 7.5 m, never below 0.1. It was 0.75 / (1 + metres / 10), which barely changed across a fight.
- **Combat.cs, tracking rate:** now every 0.14 s up close, slowing to 0.9 s at 15 m (was 0.18 s to 0.9 s).
- The sound still plays through Steam Audio from the target's position, so its direction is unchanged.

**Undo:** put back the 0.7.0 HackGU.Accessibility.dll.

## Change 47: Mail Station reader (2026-11-25 14:20)
Version 0.7.2.

**Why:** TheBlindOni wants mail read fully: who sent it, any affection, and the actual message. It can all be read at once.

**What the log showed (0.7.1, 13:56 to 13:59):**
- **In the mail list, every sender and subject is drawn in the same colour.** The mod read the list as a "page of 9 lines" and said only the last subject ("Choices"), whichever mail the cursor was on.
- **An open mail is drawn as wrapped lines.**
  - Ovan's mail was read as only its last line, "Welcome to The World.".
  - Pi's mail was read bottom line first, then the subject, then the sender.
- **No affection text appeared in the mail screens this session.**

**From the decompiled vol1 code:**
- 0x56B9E0 is the Mail Station's update (mail, pad bits), run every frame.
  - mail+0x1E4 (short) is the list line under the cursor.
  - mail+0x4A70 is the mail record under the cursor; its first int is the mail number.
- The text keys are at 0xB04D40 + number * 0x20: subject at +0x00, sender at +0x08, date at +0x10, body at +0x18 (like ML1010_1sender, ML1010_2subject, ML1010_3body).

**Changed:**
- **Mail.cs (new):** hooks the Mail Station's update. When the cursor moves to another mail, it queues that mail's sender and subject keys.
- **GameText.cs:**
  - Reads "sender: subject" at once when the list cursor moves.
  - When a mail's _3body text is looked up (the mail is opened), reads "From sender. Subject. Message" whole, cutting off anything else.
  - While the Mail Station runs, it skips the list's drawn senders and subjects, the "Sender:"/"Subject:" lines, and the open mail's wrapped lines.
- **PartLoader.cs:** installs Mail.

**Not done yet:** affection. Its text or icon still has to be found, in a mail or in the member list.

**Undo:** put back the 0.7.1 HackGU.Accessibility.dll.

## Change 48: R2 is the mod's button, a Shops list, remembered places in towns (2026-11-25 14:50)
Version 0.7.3.

**Why:**
- Back in Mac Anu the story asks TheBlindOni to find the Quest Shop, and it wasn't in any list. He asked for shops to get their own list.
- He found that R2 only switches to a first person view you can't walk in, no use without sight. He asked for the mod's controls to move to R2.

**What the log showed (0.7.2, 14:18 to 14:31):**
- **The mail reader works:** "cursor on Pi: Remember this", "opened: From Silabus. Quest. ...". Silabus's mail says the Quest Shop is near the Warp Point in the Central District.
- **Near the Chaos Gate the game had made only two shop keepers** (ccGobjNpc "Kiosk" and "Save Shop"). It makes townspeople and shop keepers only near the player, so the Quest Shop (npcName_008) wasn't an object at all.
- **On the Community Forum, "Triangle button : Show All" cut in 20 times** (the 0.7.0 instant help-line rule).

**Changed:**
- **Pad.cs:**
  - The mod's button is R2 instead of Select. The game never sees R2.
  - R2 + Circle / Square / Triangle / Cross / R1 / L1 / Start / Down / Up do what Select + them did.
  - Select now goes straight to the game.
- **Navigator.cs:** a new "shops" list, between people and exits. It has shop keepers and shop doors: names with Shop, Kiosk, Clerk, Grunty or Store.
- **Landmarks.cs (new):**
  - Every named shop keeper (ccGobjNpc), door, warp and lift seen in an area is saved to Landmarks\<area>.txt.
  - These stay in the lists from then on, even when the game hasn't made them, until the real one is near.
- **World.cs:** saves landmarks when a part unloads.
- **Trails.cs:** AreaKey is shared with Landmarks.
- **GameText.cs:** a line that is only a button legend is read at most once a minute.

**Note:** the Quest Shop goes into the shops list the first time its keeper is made near the player, in the Central District by its Warp Point. After that it is remembered.

**Undo:** put back the 0.7.2 HackGU.Accessibility.dll.

## Change 49: object sounds, a gadgets list, jars as items (2026-11-25 15:05)
Version 0.7.4.

**Why:** in the Crown Quest field (Dr. Kubo's quest, hunting King Chim Chim), TheBlindOni found no marker to follow. He found a Jar he couldn't reach, and he asked for more sounds, more labels, or both, for what a field holds.

**What the log showed (0.7.3, 14:38 to 14:49):**
- **The Quest Shop was found and remembered** (landmark at 4901, -2909).
- **The quest has no story place, so there was no objective.** The party says: "I guess we should start looking for places where King Chim Chim could be hiding."
  - A guide says some Chim Chims hide in holes and come out when Haseo presses a button. This field has Chim Buttons and Chim Chim Holes, at (37600, 39200), and Jars (ccGobjGimBreakObjD01).
  - The Chim Buttons and Holes were only in "everything", with no sound.
- **From 14:47:45 the player's position stayed at (42619, 41955) for 2 minutes while the heading turned.** That fits a camera view you can't walk in.
  - The route then closed all three sides of the player's piece, so nothing could be reached.

**Changed:**
- **Navigator.cs, object cues (walking time only):** the 3 nearest usable things within 10 m sound from where they are. Each kind has its own sound:
  - items (boxes, chests, jars): chest.wav
  - doors, warps and platforms: door.wav
  - gadgets (Chim Buttons, Chim Chim Holes, Steam Switches): interact.wav
  - Quiet, and slower further away. The beacon's own target isn't doubled. Chim Chims and Chim Trams are left out (there can be dozens).
- **Navigator.cs:** a new "gadgets" list, between items and enemies. It has named things that aren't people, items, exits or enemies: Chim Buttons, Chim Chim Holes, Steam Switches and Chim Chims.
- **World.cs:** breakable objects (Jars) count as items.
- **Pad.cs:** while R2 is held, L2, L3 and R3 are kept from the game too, so a stray stick click can't change the camera mode.

**Undo:** put back the 0.7.3 HackGU.Accessibility.dll.

## Change 50: exploring a dungeon room by room, opened Steam Doors leave the lists (2026-11-25 15:45)
Version 0.7.5.

**Why:** in the Crown Quest dungeon TheBlindOni thinks King Chim Chim is at the end, and getting there is very hard with nothing to follow. He also asked that Steam Doors already opened leave the lists. Switches can be used again and again, so they stay.

**What the log showed (0.7.4, 14:55 to 15:27):**
- **The dungeon has one floor.** Its rooms (room numbers under 0x40) are 02 to 0B, joined by corridors (0x41 to 0x49). Room 0A (turn 1) is the entrance.
- **There is no goal room (turn 2) on this map, and no story place.** So nothing led anywhere.
- **The quest help says:** "Kick King Chim Chim ten times to defeat him."

**From the decompiled vol1 code:**
- ccGobjGimDungeonDoor (vtable 0x8BF1B8) keeps a state block at +0x98: the state is an int, and the state before it is an int at +4.
- 0x4CD2A0 ends the opening animation (state 3) by moving 3 to +4 and setting the state to 1.

**Changed:**
- **TileNav.cs, exploring:**
  - Rooms the player has stood in are remembered per map ("room .. on floor .. explored" in the log).
  - The nearest room not yet visited, by walking, is offered as an objective called "unexplored room". The room being walked to stays the target until it is reached.
- **Navigator.cs:**
  - When nothing else is targeted in a dungeon, the beacon goes to the nearest unexplored room by itself, and on to the next when that one is reached. So the dungeon is searched to its end.
  - A story objective that starts takes over from exploring. Reaching an explored room counts as "objective done".
- **World.cs:**
  - A Steam Door whose state or state-before is 3 counts as opened, and leaves every list and the door sounds.
  - Each door's state is logged when it changes, to check this guess.

**Undo:** put back the 0.7.4 HackGU.Accessibility.dll.

## Change 51: no wrong "closed" sides from fights, open Steam Doors fixed, battle listener faces the camera (2026-11-25 16:25)
Version 0.7.6.

**Why:** TheBlindOni still couldn't find King Chim Chim. He said:
- The extra tone along the beacon was too much.
- Routes to rooms went the long way.
- Battles still need work: his teammates kill the enemies before he finds them. He remembers the camera changing when a battle starts.

**What the log showed (0.7.5, 15:33 to 16:05):**
- **Exploring worked:** rooms 0A, 09, 06, 07, 05, 02, 04 and 03 explored in turn. Rooms 08 and 0B (the east side, x 23 to 30, y 17 to 19) were never reached.
- **About 60 sides were marked closed.** Many were during fights, which stop the walk and set off the stuck check. Room by room, the closed sides cut off rooms 08 and 0B, and exploring stopped.
- **Steam Door states:**
  - A closed door is state 1 (before 0).
  - Paying Chim gives state 2, then state 1 with 2 before.
  - Doors already open when an area loads read "state 1, before 2".
  - The 0.7.5 guess of 3 was wrong.
- **Battles:** the cursor hides for a moment between targets, and the battle "ended" after 1.5 s. That brought back walking cues mid-fight.
- **Guides:** King Chim Chim comes out when you kick a Nue, a "lucky animal" somewhere in the dungeon. The Crown Quest is in Δ Chasing Cupid's Phantom. Here the Nue only appeared in the quest's opening scene (ccPuppetShowCast); no Nue object was made while exploring, so it should be in one of the rooms not yet reached.

**Changed:**
- **Navigator.cs:**
  - Removed the tick at each route point.
  - The stuck check waits during a battle and for 5 s after.
  - In battle, the 3D listener faces the way the camera looks (the stick moves Haseo by the camera); walking, it still faces the way Haseo last moved.
- **TileNav.cs:**
  - A closed side opens again after 3 minutes.
  - When a route or exploring finds no way left past closed sides, they are all forgotten and the plan is made again.
- **World.cs:** a Steam Door is open when its state is 2, or 1 after 2.
- **Combat.cs:**
  - The battle lasts until the cursor has been hidden for 4 s (was 1.5 s).
  - Meanwhile the tracking sound plays from the nearest enemy.

**Undo:** put back the 0.7.5 HackGU.Accessibility.dll.

## Change 52: a battle stays a battle while enemies are near (2026-11-25 16:45)
Version 0.7.7.

**Why:** TheBlindOni heard the walking-time enemy sounds mixed in with the battle tracking sound during fights, which got confusing fast.

**What the log showed (0.7.6, 16:15 to 16:37):** one fight was split into three:
- "battle" at 16:21:17, "over" at 16:21:25
- "battle" at 16:21:27, "over" at 16:21:31
- "battle" at 16:21:32, "over" at 16:21:43

The target cursor hides for several seconds at a time mid-fight (between targets, in the Skill Trigger, while enemies regroup). Each "over" brought back the enemy pings and the beacon.

**Changed:**
- **Combat.cs:** a battle now lasts while the cursor was seen in the last 20 s and an enemy is still within 25 m of the player, or for 4 s after the cursor last showed.
- The enemy pings stay off for the whole fight, and come back once the enemies are gone.

**Undo:** put back the 0.7.6 HackGU.Accessibility.dll.

## Change 53: getting ready for Avatar battles (2026-11-25 16:55)
Version 0.7.8.

**Why:** an Avatar (Epitaph) battle is coming up, one-on-one between Haseo's Skeith and an enemy Avatar. TheBlindOni asked for it to be prepared before he gets there.

**From the guides:**
- It is a 3D shooting battle. Skeith launches attacks on the boss while avoiding its attacks.
- Once the boss's HP is gone, a Data Drain finishes it. You hold X to charge the Data Drain cannon and release it at the right time so it hits.
- Enemies can Data Drain you too; you tap buttons fast to break free.

**From the vol1 RTTI:**
- The avatars are game objects (AvatarMagus's vtable slot 2 is the object base 0x45E4C0), so the object list sees them:
  - AvatarNewSkeith (Haseo)
  - enemies: AvatarMagus, AvatarKite, AvatarMacha, AvatarTarvos...
- There are also shots (AvatarNormalShot, AvatarHomingShot, AvatarCaptureShot), a cursor (ccAvatarCursor), AvatarMessage and AvatarDrainGauge.

**Changed:**
- **World.cs:**
  - In an Avatar battle the player is Skeith ("player is AvatarNewSkeith ... (Avatar battle)" in the log).
  - Other avatars count as enemies. Shots, cameras, parts, gauges and messages don't.
- **Combat.cs:**
  - While both are there, it counts as a battle. The tracking sound plays from the enemy avatar's position, height included.
  - The sound falls off more slowly (half at 12 m), since these battles are fought further apart.
  - The log reports "avatar target at ..., player ..." every 3 s.
- **Navigator.cs:** the listener faces the camera in Avatar battles.

**Not done yet, waiting on the first Avatar battle's log:**
- A cue for the Data Drain chance and for the button tapping.
- Cues for incoming shots.

**Undo:** put back the 0.7.7 HackGU.Accessibility.dll.

## Change 54: routes in outdoor fields (2026-11-25 17:10)
Version 0.7.9.

**Why:** in the next field (outdoors at night, with bridges) the objective worked, but neither the beacon nor the walker found the way to it.

**What the log showed (0.7.7, 16:42 to 16:57):**
- **Objective place 81 at (44000, 37600).**
- **Every map route said "not in a field or dungeon".** Fields don't have the dungeon map at *(0xF84C10) + 0xC48.
- **No trail and no collision floor there**, so the beacon pointed in a straight line.
- The player walked up to height 500 and back, between (33000, 10000) and (42000, 23000).

**From the decompiled vol1 code:**
- FUN_18042F880 places field items using *(holder + 0xC30), the field object.
- *(field + 0xD50) is a byte [1600][3] array per 16 m cell (x * 40 + y). It is 1 where there is ground at height level 0, 1 or 2.
- field + 0x298E8 is a byte [40][40] array: the zone each cell belongs to.

**Changed:**
- **TileNav.cs:**
  - When there is no dungeon map, routes use the field's ground map. They go cell to cell over cells with ground at any level, through the middle of the shared sides, as on a dungeon floor.
  - The field's map is written to the log once ("field: N cells with ground", level bits and zone per cell). That way the bridges can be checked.
  - The stuck check closes field sides like dungeon sides. They reopen after 3 minutes, or when no way is left.

**Undo:** put back the 0.7.8 HackGU.Accessibility.dll.

## Change 55: field routes cross the gaps between islands (2026-11-25 17:30)
Version 0.8.0.

**Why:** the night field ("Submissive Tragedy's 1000 Oaks" type, with Atoli and a Beast Temple) still had no route to objective 81.

**What the log showed (0.7.9, 17:04 to 17:12):**
- **The field's ground map has only 73 cells, in 6 zones.** Each zone is an island or plateau of 2 to 3 cells (start: zone 4; zone 5; zone 6, where objective 81 is; zone 3; zone 2; zone 1, the temple).
- **The paths and bridges between them aren't in the map.** Every route failed with "no joined cells".
- **TheBlindOni walked:**
  - from (33850, 10983), cell 21,6, north through cell 22,11
  - up to height 505 at cell 25,13 (a cell with ground at levels 0 and 1)
  - and was then stuck around cells 25 and 26, 14.
- **A guide says** the way in this area is linear: north, then round the bend to the south, then the temple treasure.

**Changed:**
- **TileNav.cs:**
  - A field cell now also joins any ground cell up to 5 cells away that shares a height level with it (the bridge or path across the gap), costing the distance times 1.3.
  - Crossings go centre to centre.
  - The player and target are placed on the nearest ground cell when they're on a path between islands.
  - The stuck check closes a crossing like a side.
  - Checked against the logged map, the route from the start to objective 81 is cells 21,6 → 21,7 → 23,11 → 23,12 → 24,13 → 24,18 → 27,22 → 27,23, the way TheBlindOni was walking.
- **Navigator.cs:** in fields, a trail TheBlindOni has really walked is used before the island map.

**Undo:** put back the 0.7.9 HackGU.Accessibility.dll.

## Change 56: field routes read the whole minimap, bridges included (2026-11-25 18:20)
Version 0.8.1.

**Why:** in the night field the beacon still led into the water. I drove the game myself and walked from the start, onto the bridge at x 34450, and north to cell 21,17 near (34430, 27400). The route still said "no joined cells from 21,17 to 27,23".

**What I found:**
- The game draws the field minimap in FUN_18042CE30. It draws from the same ground map we read, *(field + 0xD50).
- **Every non-zero byte there is a piece of ground,** not just the 1s. 1 is a full square. The other values (2 to about 40) are its edges, corners and slopes, each turned four ways. We only read the 1s, so only the middles of the islands were left. The 0.8.0 "jump the gap" fix then sent routes straight across water.
- **The minimap draws a second layer from *(field + 0xD58): the bridges.** The bridge I walked runs through the middle of cell 21 (x 34400), which fits.

**Changed:**
- **TileNav.cs:**
  - Every ground piece counts. Bridge cells (D58) join their neighbours at any height.
  - Next-door cells at different heights join only at a high cost (cost 6: a slope, or a cliff the stuck check closes).
  - Edge pieces cost a bit more than full squares, so routes keep off the shore.
  - The 0.8.0 gap jumps are gone.
  - Route points go through the middles of cells and of shared sides.
  - The once-per-field map dump in the log now shows the raw piece bytes per level and the bridge byte. That way the slope pieces can be told apart next time.
- **Trails.cs:** new CellLinks. Every step really walked from one cell to the next joins those two cells in the field route at a low cost (0.7), even where the minimap shows nothing. The walk I did today, across the bridge, is now part of the field's map.

**Undo:** put back the 0.8.0 HackGU.Accessibility.dll.

## Change 57: audio description, movies, script dump, field and landmark fixes (2026-11-25 19:55)
Version 0.9.0.

**Why:** TheBlindOni asked for the same audio description treatment Fable NoSight has: logos and titles, areas on entry, callouts for town sectors, people and story scenes, never talking over the dialogue. He also reported that slopes shouldn't be the field route's last resort. And in the Lost Ground after the Beast Temple, the "Platform" the mod offered was 100 m away in the field he had left.

**New: Describe.cs (audio description)**
- Descriptions live in **Descriptions.txt** next to the mod: plain text, tab separated, so they can be fixed or added to without a rebuild. The kinds are:
  - movie: when that movie starts
  - key: when the game first shows a text
  - char: a person, the first time they speak, once ever (remembered in Described.txt)
  - area: on entering that area
  - kind: any field, dungeon, town or Lost Ground with no description of its own
  - sector: a part of a town, called out by name as you walk in; the longer text the first time
- **Every description is queued, never interrupting,** so dialogue is never cut off and descriptions never talk over each other. An area's description waits until no scene has spoken for 2.5 s.
- **R2 + Right** (keyboard F4): where am I. The area's description and the sector's.
- **R2 + Left** (Shift+F4): descriptions on or off.

**New: Movies.cs (movie starts)**
- The game's movies are CRI .usm files (cmn\movie). Hooking CreateFileW tells the mod which one starts (LOGO_H, MM10510, ...) before its first subtitle, so its description comes first.
- I decoded the movie files and looked at their frames, then wrote the descriptions from what is on screen. There are descriptions for the start-up logo and for every Volume 1 story movie from after Indieglut Lugh up to the Tri-Edge battle (MM10510 to MM13440). The final movie and the Volume 2 preview are still to do.

**First content in Descriptions.txt**
- Start-up logo, title screen, Haseo's desktop.
- Ten people. Looks are given only where the movies show them (Haseo, Atoli, Kuhn, Pi, Endrance, Bo); the rest by class and role.
- Mac Anu and its six sectors, with bounds from the remembered landmarks and trails: Chaos Gate, the walkway, town centre, Mercenary District, east side and south side. Only the Mercenary District name is confirmed by the game (a CC Corp mail). The others are plain names until the Warp Point menu's own names are logged.
- Fields, dungeons, towns and Lost Grounds in general, and Indieglut Lugh in particular. I saw that cave myself while driving; the way out is at the back, past the tree, according to a GameFAQs walkthrough.

**New: script dump (GameText.cs)**
- **Events.txt** holds every Volume 1 story scene with its speakers and lines, 368 scenes, taken from the game's ev/msg scripts. I extracted it from the CPK archives with my own CPK reader.
- The first time a story line is looked up, the mod looks up every line, speaker and movie subtitle in Events.txt on the game's own thread, 40 per frame. It writes them with their English text to NoSightDump\script_hackGU_vol1.txt. With that file, the next round can add a description to every story scene, matched to the real dialogue.

**Fixes**
- **TileNav.cs:** moving between heights in a field now costs 1.8 instead of 6, so slopes are used like any other path. A cliff still gets closed by the stuck check.
- **Landmarks.cs:** for 5 s after an area change nothing is learned, and only live objects count. The Lost Ground had inherited the field's Platform and Inner Door, and Mac Anu had inherited a dungeon's Steam Doors.
- I cleaned the bad entries out of Landmarks\k1_0_0_0.txt and k3_0_0_0.txt.

**Known:** the Lost Ground's own Platform isn't in the game's object list, so the mod can't point at it yet. That list only includes objects the game updates every frame.

**Undo:** put back the 0.8.1 HackGU.Accessibility.dll and delete Descriptions.txt and Events.txt.

## Change 58: field map read piece by piece, result and party screens, descriptions fixed and filled in (2026-11-26 13:00)
Version 0.9.1.

**What TheBlindOni found in a fresh playthrough (no cheat mode):**
- The movies' credits were read, but there were no scene descriptions.
- Haseo was introduced only once.
- Silabus and Gaspard's introductions came late.
- Pi's introduction was cut off.
- The pathfinder still led into water in the first field.
- The Area Result, the Battle Result and the party screen read their labels but none of the numbers, so he didn't know his Chim Spheres, HP, SP, level or level-ups.

**Why, from the log:**
- **No movie was ever seen starting.** The movie player opens its files with CreateFileA, and 0.9.0 only watched CreateFileW.
- **People were introduced at their own first line,** not at the start of their first scene.
- **Pi's introduction was cut off** by an interrupting "objective, 17 metres" a few seconds later.
- **Numbers were skipped.** The mod skips text that is only numbers, and on these screens the values are separate pieces drawn right after their labels.
- **The field route ignored piece shapes.** It treated every ground piece as open on all four sides, so it went from island to island through the water between.

**Field routes (TileNav.cs)**
- I worked out what the field's minimap pieces mean from the two logged maps (the first field and the night field). An island is 01 squares ringed by edges: 1B north, 1E south, 1C west, 1D east, and corners 29 NW, 2A NE, 2B SW, 2C SE. Water lies beyond them. 1F to 22 are the inside corners where islands join.
- A hill (level 1) has the same ring of cliff edges: 0D, 0B, 0C, 0E, and corners 08, 07, 0A, 09. Its inside corners are 11 to 14.
- The way up a hill is a ramp square, ground pieces 15 to 18. Bridges run 2E north–south and 2F east–west, and land on edge squares marked 30 (south), 33 (north), 31 (east) or 32 (west).
- **A step is allowed only through sides that are open on both squares.** Changing height is only allowed at a ramp.
- **Route points are pulled 450 units in from closed sides,** so they keep off the shore and cliff edges.
- **Checked offline:** I replayed both logged maps with the same rules. Each field is one connected piece. The night field's route from the start to objective 81 crosses its two bridges and goes over the hill by its ramps, the way I had to walk it.
- **Navigator.cs:** in fields the map route now comes first. Walked trails are only the fallback, and a walked step still joins two squares (a jump down).

**Screens (new Screens.cs, GameText.cs)**
- **Labels and their numbers are read together,** for any label drawn just before a number. For example: "Enemy Party Defeated 11 of 12", "Chim Spheres Acquired 57", "Party's Chim: 120".
- **Battle Result** is read as one line once its counters stop: level, EXP gained, and EXP so far of the next level. "Level up! Level N" is said the moment the level goes up.
- **Party screen:** the highlighted member's level, HP, SP and EXP.
- **R2 + Select (keyboard F3): status.** It reads HP and SP for Haseo and each party member from the battle display, plus the last level and Chim count seen.
- **Speech order:** text is now read in the order it appeared. The Area Result had been read bottom to top.

**Audio description (Describe.cs, Movies.cs, Program.cs)**
- **Movie starts:** the movie watcher now watches CreateFileA as well. As a backup, each movie's description also starts at its first subtitle. I matched every Volume 1 movie to its subtitles using the script dump.
- **People are introduced at the start of their first scene,** before its description. Speakers.txt gives the mod every scene speaker's name from the dump.
- **A movie can introduce people itself.** Atoli and Sakaki are introduced in the movie where Haseo first meets them. When Atoli turns up again after the reset, her scene calls her "the Moon Tree cleric from before" instead of introducing her again.
- **While a description is being read, the mod's own interrupting speech waits behind it.**
- The same description text is never read twice in a run (the desktop description had two triggers).

**New descriptions (Descriptions.txt)**
- I decoded and watched the early Volume 1 movies too: character creation, the Volume 1 opening, the PK ambush, the Terror of Death, Atoli and Sakaki, Ovan at Arche Koeln, Pi's entrance, and the Lost Ground with Endrance and Magus.
- Two movies are over the 400 MB transfer limit (the Terror of Death and Tri-Edge at the cathedral). Those two are written from their subtitles and the walkthroughs.
- Haseo's look is described twice: the Terror of Death armor in the early movies, and his level 1 look when he wakes up after the reset.
- 29 people now have introductions, and about 60 story scenes have a description, written against the real dialogue from the dump.

**Undo:** put back the 0.9.0 HackGU.Accessibility.dll and Descriptions.txt.

## Change 59: compass directions, party names, arrival at shop counters, temple/cave dungeons, fewer loops (2026-11-26 17:15)
Version 0.9.2.

**What TheBlindOni reported:**
- Party select doesn't read names.
- The Quest Shop marker still pulled him away while he stood at the shop.
- He wants compass directions instead of left and right.
- Kuhn was introduced at the Quest Shop.
- The King Chim Chim dungeon is a Japanese-looking indoor place, not the generic dungeon description.
- Navigation in that dungeon was still buggy.
- He wants the title menu description dropped, and the first screen's buttons called out instead.

**Changed:**
- **Navigator.cs, compass:** directions are now compass points, with north the top of the minimap (+Y): "Quest Shop, 5 metres, south-west". R2 + Right (F4) now starts with the way you are facing.
- **Navigator.cs, arrival:** for people, doors and warps you now arrive within 3.5 m. The 1.5 m before couldn't be reached across a shop counter.
- **Screens.cs, party screen:**
  - Every name there is drawn in the same colour, so the highlighted member is found by the job shown in the details.
  - The details read as "Silabus, Blade Brandier, level 6, HP 354, SP 166, EXP …".
  - Pieces drawn twice in a row now count once. A piece is likely measured and then drawn, which broke the level/EXP/HP reading in 0.9.1.
- **Describe.cs, chatter scenes:** pp and ep scenes are party chatter written once for every possible member, so they no longer introduce anyone. That's where Kuhn came from.
- **Describe.cs, sectors:** a sector is called out after 2 s inside it, and not again within 20 s. Before, it flapped at the Chaos Gate's edge.
- **Describe.cs, dungeon look:** the game names a dungeon's floors after its look: MIDX_STAGE_TEMPLE_FLOOR or MIDX_STAGE_CAVE_FLOOR, the only two kinds in Volume 1. The first time one is used in an area, its description is read. Temple dungeons are Japanese-style shrines; according to a player's write-up, they have covered walkways and temple gardens between the buildings.
- **Descriptions.txt:** the title menu description is gone. The first screen now just says "Title screen. Press Start or the Confirm button to open the menu."
- **TileNav.cs, repeated blocks:** a side blocked 3 times stays closed for 10 minutes, and isn't opened again when no way is left. In the King Chim Chim dungeon the route looped for minutes between the same two blocked sides (cells 18 and 19, rows 23 to 24, likely a locked door). Rooms beyond a side like that are skipped while exploring.

**Undo:** put back the 0.9.1 HackGU.Accessibility.dll and Descriptions.txt.

## Change 60: Steam Doors in the way (2026-11-26 17:05)
Version 0.9.3.

**Why:** TheBlindOni asked for the navigation to head for the door to unlock when the way is blocked; he felt that was the bigger issue. Some doors open by themselves a second after you walk up; others need Confirm (Chim doors). And opened doors stayed in the list.

**What the log showed (King Chim Chim dungeon, 0.9.1):**
- The four Steam Doors (ccGobjGimDungeonDoor) were saved as landmarks. The live doors left the list once they opened, but their remembered copies (#800001 to #800005) never did. That's why opened doors stayed.
- At a closed door the stuck check closed the map side under it as a wall, and routes then went around, or round in circles.

**Changed:**
- **Landmarks.cs:** Steam Doors and dungeon Platforms are no longer remembered, and the ones already saved are skipped when a file loads. An opened door now leaves the list.
- **Navigator.cs, stuck at a door:** when the walk is stuck within 5 m of a Steam Door still standing, the door is the block, not the map. Its side isn't closed off. The door sound plays at the door and the mod says once "Steam Door, <direction>, Confirm to open". The walk then waits. Doors that open on their own just get the extra time.
- **Navigator.cs, no way through:** when a dungeon floor has no way through to the target (for example past sides blocked 3 times), the route goes to the nearest Steam Door it can reach instead, and the mod says once "Way blocked. Heading for Steam Door, <direction>".

**Undo:** put back the 0.9.2 HackGU.Accessibility.dll.

## Change 61: things that never move stay listed, landmarks corrected by the game, a beacon you can hear front from back (2026-11-26 17:40)
Version 0.9.4.

**What TheBlindOni reported (0.9.3):**
- He couldn't find the nearby Warp Point to get to the centre.
- Leaving the Quest Shop, the mod sent him to the warp on the bridge.
- The Save Shop was listed twice and neither was right.
- The beacon sounds the same with the 3D audio switched off: it isn't 3D enough, not like FF7R.

**What the log showed (16:53 to 17:04):**
- **Warp Points dropped out of the list.** Their objects are only updated by the game while near or in view, and the list kept only things updated in the last half second. Cycling targets at the Chaos Gate went from "Door, 34 metres" straight to the centre's Warp Point 238 m away. The Warp Point 44 m away beside the gate wasn't there.
- **The Save Shop was doubled by a bad landmark.** The live Kiosk (#91, east of the gate) and Save Shop (#92, west) were right. Remembered copies with the names swapped sat on top of them (#800019 "Kiosk" on the Save Shop's spot, #800023 "Save Shop" on the Kiosk's).
- **The 3D toggle never touched the mod's sounds.** F9 only switches Steam Audio for the game's own sound; the mod's sounds always get their own HRTF. So "the same with 3D off" is expected. Even so, the HRTF alone gives little front/back difference with a short click.

**Changed:**
- **World.cs:** warps, doors, lifts and shop keepers stay listed for a minute after they were last seen in this area. Moving things are still dropped after half a second.
- **Landmarks.cs:**
  - A remembered place is hidden while a live thing of the same name is within 40 m.
  - A remembered mark on the exact spot of a live thing with another name is deleted. The swapped Kiosk/Save Shop marks fix themselves the next time you're near.
- **Navigator.cs:** for a person, you have also arrived when the game offers "Confirm button : Talk" within 8 m (deep shop counters).
- **SurroundHrtf.cs, behind:** a mod sound behind you is muffled, increasingly so the further round it is: a low-pass, with the level kept up.
- **SurroundHrtf.cs, left/right:** the ear away from the sound is turned down by up to 45%. Ahead is now clear and bright, behind dull, and left and right obvious. This applies to the beacon, object cues and battle sounds alike.

**Undo:** put back the 0.9.3 HackGU.Accessibility.dll.

## Change 62: rooms count as explored only when really searched; Lucky Animals called out (2026-11-26 17:55)
Version 0.9.5.

**Why:** in the King Chim Chim dungeon the explorer went through every room it knew, and the Nue (the Lucky Animal that calls King Chim Chim) never turned up.

**What the logs showed:**
- **In the earlier run (16:29)** the Nue scene started when Haseo walked well into room 02, near (13000, 30000). The Nue (ccGobjGimAnimal) appeared at (12150, 29350).
- **In this run (17:28:31)** room 02 was marked explored at its doorway (14932, 30756), its very first square. The route turned away at once, and the scene never triggered.

**Changed:**
- **TileNav.cs:** a room counts as explored only once the player has stood in half its squares, or come within 12 m of its middle. The log line now says which ("4 of 9 squares walked", "reached its middle").
- **Navigator.cs:** a Lucky Animal appearing is called out at once, with name, distance and direction, so it can be chased before it runs off.

**Undo:** put back the 0.9.4 HackGU.Accessibility.dll.

## Change 63: no more false walls when walking by hand (2026-11-26 18:05)
Version 0.9.6.

**Why:** the explorer still skipped rooms in the King Chim Chim dungeon. TheBlindOni knew there were undiscovered areas, but the explorer dropped them without even trying.

**What the log showed (17:38 to 17:49):**
- Real doorways between corridors and rooms were being marked as walls. Examples: cells 26/27 rows 25 and 26 (corridor 48 to room 0A), 22/23 (corridor 47 to room 09), and 16/17 (corridor 43 to room 06).
- Each got marked three times and was then kept closed for 10 minutes. The rooms behind them were cut off, and the explorer passed them over.
- The trail file shows every one of those doorways walked through before, some of them a dozen times.
- **The cause was the stuck check.** It counted TheBlindOni walking about by hand, not heading for the beacon, as being stuck, and closed the side ahead.

**Changed:**
- **Navigator.cs:** when walking by hand, the stuck check only counts real pressing against the way. That means within 5 m of the next route point and no more than 3 m from where the wait began. Wandering off resets it. The hidden walk keeps the old check.
- **TileNav.cs:** a side the trails show has been walked through is a doorway. It is never marked closed, let alone kept closed.

**Undo:** put back the 0.9.5 HackGU.Accessibility.dll.

## Change 64: descriptions on the map, a quick compass, chests stay listed until opened (2026-11-26 18:25)
Version 0.9.7.

**Why (TheBlindOni, after the King Chim Chim test):**
- Repeating the full description on R2 + Right was annoying when he only wanted the compass.
- His idea: read the map and area description when the map is opened.
- He likes the people introductions.
- Chests should stay in the list until opened. The Area Result counts chests opened and objects destroyed, so on his own he can check he got them all.

**Changed:**
- **Describe.cs:**
  - R2 + Right (F4) now says only "Facing north-east" and the sector name, if there is one.
  - The area description, plus the dungeon's temple or cave look once known, is read when the map opens. The map's tab texts, MCMAP_MAP or MIDX_MAP_MAP, are the trigger, at most once per 10 s.
  - On entering an area its description is read only the first time ever for that area, or that kind of area.
- **World.cs:**
  - Treasure chests and statues stay listed for the whole visit, not just while the game keeps updating them nearby.
  - Jars and other breakables aren't kept; they vanish when broken.
  - Opened chests are dropped by position, and the list is cleared on leaving the area.
- **Navigator.cs:** a chest counts as opened when "Acquired …" shows up within 4 m of it. Battle results don't count (in battle, within 4 s after one, or the battle result's "Acquired EXP" and "Acquired GP/Item" lines).

**Undo:** put back the 0.9.6 HackGU.Accessibility.dll.

## Change 65: the night field's plateau, one rabbit callout, no HUD chatter (2026-11-26 18:45)
Version 0.9.8.

**Why (TheBlindOni, night field test, 18:20 to 18:31):**
- The beacon kept him circling a small raised plateau for about eight minutes, 45 to 59 m short of the objective.
- From the log:
  - The route crossed the plateau's cliff edge (cells 22,13 to 22,14, then 21,12 to 21,13) because an old trail had crossed there, but at the other height: along the foot of the cliff, or on top of it.
  - The stuck check tried to close that side about ten times. Each time the "walked through before" rule reopened it.
- "Moon Rabbit, 13 metres, east" cut in every 10 to 20 seconds. The game gives the rabbit a new number each time it comes back.
- "HP" and "SP 81" were read after every talk with Atoli. The game redraws the HUD then.

**Changed:**
- **TileNav.cs:**
  - A walked side only stays open for the first two times the player gets stuck at it. On the third time it closes for 10 minutes like any other.
  - From the player's own cell, a trail step only counts if it was walked within 2 m of his current height.
- **Trails.cs:** new `CellLinkZ` keeps the height each cell-to-cell step was walked at.
- **Navigator.cs:** each kind of Lucky Animal is called out once per area, by name, not by object number.
- **GameText.cs:** the HUD labels (keys UI00543 HP and UI00023 SP) aren't read automatically. R2 + Select still reads HP, SP, level and Chim Spheres.

**Undo:** put back the 0.9.7 HackGU.Accessibility.dll.

## Change 66: start from the right height, the Lost Ground's Platform, speech that stops when you move on (2026-11-26 19:40)
Version 0.9.9.

**Why (TheBlindOni, 0.9.8 run from the night field through Indieglut Lugh, 18:38 to 19:15):**
- **Night field:** he still circled under the small plateau south of the first bridge for about seven minutes, 18:39 to 18:46. A 16 m map cell holds the plateau, but its south edge is ground at the foot of the cliff. He stood there at height about 110 while the route was planned from the top (height about 420), and every step led into the cliff.
  - The same thing happened later for a Treasure on top of a plateau, and at the Inner Door.
- **Indieglut Lugh:** "no exits here" for six minutes. The Platform wasn't in the game's object list until the area's key changed from k5_0_0_22 to k5_0_0_23 as he reached it. The object list then gave it at -1045 -1143.
- **Speech:** it kept going when it should have been cut off.
  - Lines were queued behind each other while he pressed Confirm through conversations and moved through menus.
  - A long description also turned every interruption into a queue for its whole length.
- **Raw key names** ("SPCDialogue00036", "MHLP_SAVE_SHOP_SLOT1") were read out.

**Changed:**
- **TileNav.cs:** new `AtHeight`. When the player (or the target) is within 9 m of the edge of a cell whose surface is at the other level, the route starts (or ends) in the neighbouring cell at his height.
- **Landmarks.cs:**
  - A Lost Ground's places are shared with the next-door keys (k5_0_0_22 and k5_0_0_23).
  - Duplicate marks are dropped on loading.
  - The Indieglut Lugh Platform is seeded in Landmarks/k5_0_0_22.txt.
- **Pad.cs:** `PressedAt` records the last button the game gets. Mod chords with R2 don't count.
- **GameText.cs:**
  - After a button press, the first new line cuts off whatever is still being read.
  - Texts that are only a key name are skipped.
- **Program.cs:** a description is protected from interruption only until the player presses a button.
- **Descriptions.txt:**
  - Dropped "The way out to the Platform is at the back of the cave", which was a direction.
  - Added a short "Indieglut Lugh." for the k5_0_0_23 key.

**Undo:** put back the 0.9.8 HackGU.Accessibility.dll.

## Change 67: Gaspard's shopping errand: Haseo's hints become targets, shops read item names and amounts (2026-11-26 20:25)
Version 0.9.10.

**Why (TheBlindOni, 0.9.9 log, 19:56 to 20:07, Gaspard's errand for 10 Asian Mangoes and 10 Caramel Sauces):**
- The beacon only knew the hand-in point (Silabus in the town centre). Haseo's own thoughts say where to shop, with the place name in colour:
  - "(The magic item shop sold Asian Mango.)"
  - "(I think the Kiosk sold Caramel Sauce.)"
  - The mod read these but didn't use them.
- **In a shop:**
  - The list only read each item's help line ("Cure an ally's Curse>.") without the item's name.
  - The stray ">" came from the status icon tag.
  - Changing the amount said nothing: numbers alone are never read.
- **Mac Anu landmarks:** the Kiosk and Save Shop mark flipped four times a second. Both keepers were read at one spot.

**Changed:**
- **GameText.cs:**
  - A thought line (starting with "(") with coloured words passes them to `Navigator.Hint`.
  - Shop help lines (key itemNameNNNNN) get the item's name in front (key item_NNN_1name), for example "Stimulant Soda. Cure an ally's Sleep."
  - "<<iconETC5>>" tags are dropped whole.
  - On the amount screen, a change of Number and Total is read at once, for example "4, 900 GP".
- **Navigator.cs:** `FollowHint` makes the nearest thing in the area named by a coloured word the target. It switches the list to "everything", turns the beacon on and announces it. Each thought is used once, and it keeps trying for 15 s while shops load.
- **Landmarks.cs:** a mark isn't renamed while a live object of its own name is there.

**Undo:** put back the 0.9.9 HackGU.Accessibility.dll.

## Change 68: true metres, so the arrive sound comes at the door (2026-11-26 20:55)
Version 0.9.11.

**Why (TheBlindOni: "they need to get closer than what we have on some, cant get to the door of magic shop at all"):**
- The log (20:34 to 20:38) has the arrive sound and "Magic Item Shop door, 3 metres" with Haseo really 4.5 to 8 m from the door (-17862 -2938). He stopped there each time.
- The mod worked out the size of a metre from the fastest movement it had seen. A warp or a scene's jump made that 1.5 to 3 times too big. It also changed from run to run: the night field's 16 m squares came out as 10 m.

**Changed (Navigator.cs):**
- `Metre` is fixed at 100 units, which matches the field's 16 m map squares of 1600 units.
- The arrival distance for doors and warps is now 2.5 m, from the old 3.5 m that was really 5 to 10 m. People are still 3.5 m.
- A door also counts as reached when the game offers to open it (": Open" or ": Enter") within 6 m.

**Undo:** put back the 0.9.10 HackGU.Accessibility.dll.

## Change 69: each field keeps its own trails, and only real bridges are bridges (2026-11-26 22:40)
Version 0.9.12.

**Why (TheBlindOni: "we gotta fix that pathfinder, look at new log, its bad"):**
- In Great Cursed In-Laws (Pi and Kuhn's Avatar lesson) he spent about 20 minutes, 21:59 to 22:18, at height -93: in the water between two islands, 100 to 150 m from the objective.
- Two faults:
  1. **The area key:** every field reports k3_0_0_0, whatever its Area Words. The night field's 4,409 walked trail points and 18 landmarks were loaded over this field. Its "walked here before" links opened ways across water that only exist in the other field.
  2. **The bridge layer:** this field's second map layer is full of bytes that aren't bridge pieces (582 "bridges"). Each counted as a walkable bridge square over open water.
- An offline replay of the new rules on this field's logged map finds a way over the three real bridges to the objective.

**Changed:**
- **Trails.cs:**
  - `AreaKey` adds a tag made from the loaded map for fields (k3) and dungeons (k4), for example k3_0_0_0_1a2b3c4d.
  - Trails, landmarks, the chest list and Lucky Animal callouts are kept per field and per dungeon.
  - New `BaseKey` is the plain key.
- **TileNav.cs:**
  - `MapTag` hashes the field's ground map, or the dungeon's room map (FNV-1a), refreshed every 2 s.
  - Only pieces 2E to 33 count as bridges.
  - The map dump now shows all three bridge-layer bytes.
- **Describe.cs:** uses `BaseKey`, so descriptions don't repeat.

**Side effect:** fields and dungeons start with no walked trails or remembered places under their new keys. The old k3_0_0_0 and k4_0_0_0 files are left alone but no longer loaded.

**Undo:** put back the 0.9.11 HackGU.Accessibility.dll.

## Change 70: the @HOME door that was never in the list (2026-11-26 23:20)
Version 0.9.13.

**Why (TheBlindOni: stuck in town trying to get to @HOME, the quest says to go but there's no marker):**
- Haseo, now Canard's guildmaster, thinks "I should check out Canard's @HOME."
  - The game gives no objective point for it.
  - The coloured word is "Canard", which nothing in the list is called, so the 0.9.10 hint did nothing.
- Mac Anu's objects include @HOME doors that always read 0 0 0: four of them over the evening's loads, along with the Bike Shop door and two Wooden Boxes at times. Things at 0 0 0 are left out of the list, so that @HOME was never offered.
- The only other @HOME, on the east side (20427 -14600), never offered "Open" though he stood 1.5 m from it on its porch. It isn't the way in now.
- A walkthrough of Vol. 2 has Canard's @HOME right beside Raven's, which is in the Mercenary District.

**Changed:**
- **World.cs:** an object whose model reads 0 0 0 takes its own placement (gobj+0x120) instead, when that isn't zero. Untested: the next log will show where those @HOME doors land.
- **GameText.cs:** a story line or thought naming "@HOME" gives the hint "@HOME" after any coloured words. The nearest @HOME door then becomes the target.

**Undo:** put back the 0.9.12 HackGU.Accessibility.dll.

## Change 71: inside Canard's and Raven's @HOME, one Quest Shop (2026-11-27 00:30)
Version 0.9.14.

**Why (TheBlindOni, 0.9.13 log, 23:08 to 00:16):**
- "We need to fix the guild hall for Canard, it will look different in Raven."
  - Inside Canard's @HOME (k1_0_0_2) the list was empty: "no exits here", "everything, 0". The building's way out isn't an object.
  - To Death Grunty the walked trails were only a few points of wandering, and the beacon swung him back and forth across the room.
  - Its description was the town's ("A town. People, shops and guild homes...").
- "Several quest shops" in town:
  - The keeper comes as up to four objects at one counter.
  - A remembered "Quest Shop" mark 58 m away was also offered.
- The Mercenary District @HOME is the right one. The 0.9.13 hint picked it (#20 at -18800 -4999).

**Changed:**
- **Landmarks.cs:**
  - Inside a town building (k1 keys not ending _0), where the player stands within 8 s of coming in is remembered as "Exit". A scene that moved him doesn't count.
  - A remembered shop keeper is hidden while the live one is loaded anywhere in the area.
- **Navigator.cs:**
  - Inside a town building, targets within 25 m are walked to straight.
  - The target list keeps one entry per name within 2 m.
- **Describe.cs / Descriptions.txt:**
  - Building insides get "kind k1room", heard once.
  - Canard's @HOME (k1_0_0_2) and Raven's @HOME (k1_0_0_24) get their own descriptions.

**Undo:** put back the 0.9.13 HackGU.Accessibility.dll and Descriptions.txt.

## Change 72: fields explore unseen ground, the trap box that followed Haseo (2026-11-27 02:30)
Version 0.9.15.

**Why (TheBlindOni, field after the Arena, 01:30 to 02:09):**
- "This last field I can't seem to find the last treasure chest."
- His idea: "the way in the temple it goes for unknown spots, let's have the field do the same if there is no objective."
- In the log, chests only appear in the object list nearby. The three found (23200 29600, 26400 39200, and a trap box at 19600 8400) were all found by walking near them. Nothing pointed to the rest of the field.
- The trap box (#516) was opened at 01:59 ("Evade trap box!" with no "Acquired" text, so it stayed listed).
  - Its entry was later taken over by another object that reused its memory.
  - At 02:08 "Treasure, 1 metre, north" followed Haseo around at 39000 16300, 20 km from the real box.

**Changed:**
- **TileNav.cs:** new `ExploreField`.
  - In a field, a 16 m square counts as seen once Haseo has been in it or next to it. Squares on this field's walked trails count too.
  - The nearest unseen square that can be walked to (field rules: water, cliffs, bridges, slopes) is offered as "unexplored ground".
  - It ranks after story objectives and is kept until seen. Then the next one is offered, as with a dungeon's unexplored rooms.
- **World.cs:** an object whose memory now holds another class of object becomes a new entry.
- **Navigator.cs:** "Evade trap box!" counts as the nearest chest within 4 m being opened.

**Known gap:** the trap box's timed button prompts are drawn as pictures, not text, so the mod can't read them yet.

**Undo:** put back the 0.9.14 HackGU.Accessibility.dll.

## Change 73: quiet field exploring, no echo after a Rengeki (2026-11-27 18:55)
Version 0.9.16.

**Why (TheBlindOni: field exploring "worked beautifully", but):**
- "It does call out a bit too much on the open fields, like every 3 sec it was saying a new area." The 0.9.15 log has "unexplored ground, N metres, direction" 252 times, plus the arrive sound each time a square was seen.
- "When I use Rengeki it has a clone callout." After a Rengeki, Atoli's "Way to go, Haseo!" bubble pulses in colour. Each colour step was taken as a new highlight and read again: 64 times.
- "Trigger sometimes calls out." That's the main menu's Skill Trigger item and its help line, read when the cursor lands on it. Left as it is.

**Changed:**
- **Navigator.cs:**
  - A new "unexplored ground" target in a field is no longer announced. Only the beacon moves. R2 + Up (Repeat) still says it.
  - Reaching one plays no sound.
  - Dungeon rooms and story objectives are announced as before.
- **GameText.cs:** the same text only changing colour again isn't a new highlight. A fresh appearance or a move to another item still is.

**Undo:** put back the 0.9.15 HackGU.Accessibility.dll.

## Change 74: Community Forum posts with their title and writer; names on Customize and Skill Trigger help lines (2026-11-27 19:10)
Version 0.9.17.

**Why (TheBlindOni, 0.9.16, at the Community Forum for a quest):**
- "The forum ... has the old menu thing where it reads all at once and not when you go over it."
- In the log (18:37 to 18:40) all forum text is drawn in one colour (000000), so there's no highlight to follow.
  - Every scroll read the list's titles and names again ("Re: Granite Sword, harley, : Show All, Triangle button").
  - The post's lines came without saying which post they were.
- "Skill Trigger, Customize, and I am sure a lot more do not hook with movement or don't read at all."
  - In Customize only the help line follows the cursor ("Dual Swords level 1: rapid attacks."). The equipment's name ("Spin Gai Gu") is drawn as one joined string with no key.
  - In Skill Trigger only "Single (small): three consecutive attacks." was read, not "Gale Blade".

**Changed (GameText.cs):**
- **Forum:**
  - Each post's lines are matched to the post they come from (key bbs-..._3body).
  - Before its first line comes "title, by writer" (keys _2title and _1nickname), at most once per 20 s for a post.
  - Forum posts are read whole, not paged.
  - The list's scrolling titles and names aren't read.
- **Help lines that follow a cursor get the thing's name in front:**
  - X_3text gets X_2type plus X_1name (weapons, armor, accessories: "Spin Gai Gu. Dual Swords level 1: rapid attacks.").
  - X_2text gets X_1name (skills: "Gale Blade. Single (small): three consecutive attacks.").
  - This adds to 0.9.10's itemName rule for shop items.
- **Legend scraps:** pieces of a button legend drawn on their own (": Show All", a lone button icon) are skipped. The whole legend line is still read once a minute.

**Not yet:**
- The Skill Trigger panels (which button a skill goes on).
- The party screen.
- Other menus with no highlight colour.
- These need a log from each menu, with the cursor moved through it.

**Undo:** put back the 0.9.16 HackGU.Accessibility.dll.

## Change 75: forum board names, and the thread list on R2 + Down / Up (2026-11-27 19:35)
Version 0.9.18.

**Why (TheBlindOni: "still not letting me find Silabus' forum post about the arena, also not hooked right and large portions still not reading"):**
- His test ran 0.9.16. The game was started at 18:52, before 0.9.17 went in, so Change 74 wasn't in it.
- From the logs:
  - Silabus' mail "Member Wanted" says the post is "Invitation to Clerics" in "The World's Official Forum".
  - The boards opened so far (The World, News, Rumors, Crimson VS, Apkallu) hold all their posts' text, and none is by Silabus about clerics. So the Official Forum is a board not opened yet.
  - The forum's home page draws no text at all. Its links are pictures, so the mod had nothing to read while moving between boards.
  - Inside a board, everything is drawn in one colour, so there's no highlight to follow.

**Changed (GameText.cs):**
- When a board opens, its name is said ("Community Forum: News"). It's looked up from keys like BU, BN, BR and BC as the board loads. Opening a link and backing out now tells which board each link is.
- In a board or thread, the rows on screen are kept in screen order as a list:
  - R2 + Down / R2 + Up step through it: "3 of 6. Title, by writer. Post text."
  - Moving the game's own cursor the same number of times reaches that row.
  - It's used for 5 s after the list was last drawn, then R2 + Down / Up go back to reviewing recent lines.

**Not yet:** the forum's own cursor, on its home page or in the lists, and the menus with no highlight (Skill Trigger panels, the party screen). Their cursor position is somewhere in game memory, not in the text.

**Undo:** put back the 0.9.17 HackGU.Accessibility.dll.

## Change 76: logging to find the colourless cursors (2026-11-27 19:45)
Version 0.9.19.

**Why (TheBlindOni: "still not reading right on forum... we are doing too much adding a bunch of commands when we just need to fix it"):** he's right. The forum list must read as the cursor moves, with no extra commands.
- The 0.9.16 and 0.9.18 logs show a board's thread list draws every row in the same colour.
- Moving the cursor there draws nothing new: no preview, no help line. The text alone can't say which row is chosen.
- The cursor has to show in how the rows are drawn, or sit in memory.

**Changed (GameText.cs):** for the rows of colourless lists (forum titles bbs-..._2title, party names spcName_/pcName_, skill names TW.._1name), each draw's font state is logged as "[RowDraw] key | state" whenever it changes. That's the first 48 bytes plus the draw's second argument.
- When TheBlindOni moves the cursor in a board, the chosen row should differ from the others there.
- That difference becomes the cursor-following fix in the next build, replacing the R2 + Down list from 0.9.18.

**Undo:** put back the 0.9.18 HackGU.Accessibility.dll.

## Change 77: main menu, Awakening, Status and the party list follow the cursor (2026-11-27 20:15)
Version 0.9.20.

**Why (TheBlindOni's menu pass, 19:30 to 19:45; the game ran 0.9.18, so 0.9.19's row logging wasn't in it):**
- **Main menu:**
  - It's a list that scrolls round. Moving onto Quest (drawn grey 909090, not the highlight colour) gave no highlight, and the label that scrolled into view ("Log Out") was read as if chosen.
  - After a submenu the wrong item was sometimes said, so the order seemed to change ("Status after Skill Trigger").
  - The help line (MHLP_MAIN_QUEST "View quest job sheet.") is the one thing that always follows the cursor.
- **Awakening:** only the help text was read, without "Beast Awakening" or "Demon Awakening".
- **Status:** a page of 27 short lines was paged as if it were news, so only the first was read.
- **Party:** the highlighted job was read ("Steam Gunner") without who it is.
  - A forum post header ("Got Ganked, by Train Dog.") came out in the party screen too, because a line there matched a cached post.
- **Skill Trigger's panel legend** is untranslated Japanese in the game ("Square button Triangle button ：トリガーセット").

**Changed:**
- **GameText.cs:**
  - A help line looked up afresh is taken as the cursor moving:
    - MHLP_MAIN_X is said as "Name. Help" with the name from MIDX_MAIN_X (KAKUSEI is Awakening).
    - ..._HELP_N is said with ..._NAME_N ("Demon Awakening. Rapidly tap Confirm button ...").
    - It's said at once, and its drawn lines aren't read again.
  - Main-menu labels (MIDX_MAIN_*) aren't read or taken as highlights on their own any more.
  - Pages of short lines (average under 28 characters) are read whole. Only prose is paged.
  - Forum post headers come only while forum text is on screen.
  - Lines with untranslated Japanese or unshowable characters are skipped.
  - A line already said is also recognised when it is a later part of that text, so a two-line help isn't read twice.
- **Screens.cs:** `WithMember` puts the member's name before a highlighted job in a party list when only one shown member has that job ("Kuhn, Steam Gunner").

**Still waiting on the 0.9.19 row log** (needs the game restarted): the forum's home page and lists, and the greeting card recipient list. All their text is black and the cursor is a picture.

**Undo:** put back the 0.9.19 HackGU.Accessibility.dll.

## Change 78: the mod says its version at start (2026-11-27 20:20)
Version 0.9.21.

**Why (TheBlindOni: "why did we stop checking to confirm version I am launching?"):**
- The last three tests ran an older build than the one just installed.
- The logs' first lines show the game was started before each update was copied in:
  - 0.9.16 at 18:52, before 0.9.17.
  - 0.9.18 at 19:22 and 19:29, before 0.9.19 was in place.
- Claude saw this in the log each time but only mentioned it in passing. From now on the log's first line is checked against the build just made before anything else is read from it, and a mismatch is said plainly.

**Changed (Program.cs):**
- At start the mod says "dot hack N S 0.9.21 loaded", taken from the DLL's own version rather than ModConfig.json.
- It's also logged as "[Mod] build 0.9.21".

Otherwise the same as 0.9.20.

## Change 79: the forum's cursor from game memory; the greeting card's "To" list (2026-11-27 20:55)
Version 0.9.22.

**Why (TheBlindOni's 0.9.21 test, 20:17; the log's first line matched the build):**
- **Row log:** 7,043 [RowDraw] lines from four boards. Every title is drawn the same way whether it's under the cursor or not: same colour, alpha, size and arguments. Only position and fade-in differ. So the cursor isn't in the text drawing at all.
- **Decompiled vol1 code:**
  - 0x253C20 is the forum page's update, given the pad bits every frame.
  - page+0x10 is the row under the cursor, as a short into the page's vector of rows at +0x20.
  - Each row's post entry is at row+0x18 (first int = the post's number) and its board at row+0x78.
- **Greeting cards:** the "To" list drew nothing new as the cursor moved five times down and five up. The Mail Station's own update (already hooked for mail) keeps that list's cursor in a short. The decompiled code points to +0x1EA.
- **The Official Forum:** a walkthrough says it's reached from the desktop's The World icon, not from the Community Forum. The game's help key for it is TOPPAGE_HELP_OFFICIAL_BBS.

**Changed:**
- **Forum.cs (new):**
  - Hooks the forum page update.
  - When the row under the cursor changes, the row's title and writer are said at once ("Got Ganked, by Train Dog"). The keys are bbs-<board on screen>_<post number + 1>_2title and _1nickname.
  - Each change is logged as [ForumCursor] with the row, board and post, so the numbering can be checked.
- **Mail.cs / GameText.cs:**
  - The Mail Station's shorts 0x1E8 to 0x1EE are logged as [MailCursor] when they change.
  - While the "To" list is on screen, 0x1EA is read as its cursor and the name said (key profileNNN_1name).
  - The list's names aren't read all at once any more.
- **PartLoader.cs:** installs Forum.

**Checked next log:** whether the [ForumCursor] titles match the row moved to, and which [MailCursor] short follows the "To" cursor.

**Undo:** put back the 0.9.21 HackGU.Accessibility.dll.

## Note: 0.9.22 reached the PC late (2026-11-27 20:36)
- TheBlindOni heard "0.9.21 loaded" after installing 0.9.22. The new announcement from Change 78 caught it.
- The first copy to the PC, made seconds after the build, carried the previous DLL: on the PC it was byte for byte 0.9.21, while ModConfig.json there already said 0.9.22.
- The DLL was copied again and checked: read back from the PC, it matches the build exactly.
- From now on, every install is read back from the PC and compared with the build before saying it's ready.

## Change 80: dungeon guidance finds the way down again (2026-11-27 21:50)
Version 0.9.23.

**Why (TheBlindOni, 0.9.22, dungeon on the way to the Beast Statue, 20:43 to 21:26; log and build matched):**
- "Our pathfinder is acting funky real bad in here."
- The objective (place 100 at 46000 32000) is on floor 1 (the second floor), and TheBlindOni was on floor 0.
- From 20:43 on, the map route failed every time with "target is on floor 1, but floor 0 shows no the way down". Guidance fell back to a straight line at the goal, through walls.
- Floor 0 does have a way down: the slope pieces at cells 9 to 10, 23 to 24 (type 62/5F/63/5E, turn 5).
- `Exits` kept a slope's open side only if a known Platform stood beyond it. The only Platform known was the entrance's, 25 cells away, so every slope was dropped.
- Because the objective then had no route, guidance flipped between it and "unexplored room" twice a second ("objective, beacon on" repeated).

**Changed (TileNav.cs):** only Platforms within 4 map pieces of a slope are used to pick its side. With none near, every open side of the slope counts, as before 0.8.

**Undo:** put back the 0.9.22 HackGU.Accessibility.dll.

## Change 81: enemy and object sounds reach as far as before, enemies use the battle's sound (2026-11-27 21:55)
Version 0.9.24.

**Why (TheBlindOni: "enemies aren't showing up with sound sometimes, I wonder if we should use the same in-battle noise on the outside field so it's not so jarring"):**
- Change 68 (0.9.11) fixed the metre at 100 units.
- The enemy pings' 15 "metres", and the 10 "metres" for chests, doors and gadgets, had been 1.5 to 3 times longer in real distance before that. After it they shrank to 15 and 10 real metres, so enemies close enough to meet often made no sound.

**Changed (Navigator.cs):**
- **Enemies outside battle:**
  - They ping out to 30 m and fade over 10 m (from 15 m and 5 m).
  - The ping is now tracking.wav, the same sound battle uses for the target, instead of enemy.wav.
- **Chests, doors, warps and gadgets:** they ping out to 20 m and fade over 8 m (from 10 m and 4 m).

**Undo:** put back the 0.9.23 HackGU.Accessibility.dll.

## Change 82: every object in the area is known from the start and stays until it's gone (2026-11-27 22:50)
Version 0.9.25.

**Why (TheBlindOni: "enemies falling off the list before I get to them, jars falling off, treasure chests falling off, none of these should go away until dead, broke or open... the only things that should be on the list only when you are near them is the steam and chim stuff"):**
- The mod only learned about an object when the game redrew it, and the game only redraws objects near the player or in view. So far enemies, jars and chests were unknown, and dropped out half a second after TheBlindOni walked away.
- Exploring unexplored ground could not head for chests the mod had never heard of.

**Changed (World.cs):**
- The game files every object of an area into object groups (vol1 0x45E750 / 0x460980). The mod now reads those groups four times a second, so everything in the area is listed from load, near or far.
- An object leaves the groups only when it is destroyed (killed, broken, opened and removed), so it stays on the list until then.
- Chim things (Chim Spheres, Chim Trees and their parts) and Steam Doors are left out of this and still only appear when near, as TheBlindOni asked.
- Once per area (and every 2 minutes) the log lists what the area holds, by kind.

**Changed (TileNav.cs):** standing on the dungeon entrance, just off floor 0's map (0.9.24 log: "player cell 32,27 is off the map of floor 0" for six minutes), the route now starts from the nearest map piece within 2 pieces.

**Changed (Navigator.cs):** the 4 nearest enemies ping instead of 2, so enemies in a group aren't silent.

**Note:** the first 0.9.25 copy (22:48) stopped the game from opening. Reloaded-II couldn't load it because it skipped the step that points the DLL at .NET 9 (the chk retarget). The 22:51 copy has that step.

**Undo:** put back the 0.9.24 HackGU.Accessibility.dll.

## Change 83: chests, jars and enemies come from the area's placement list (2026-11-27 23:20)
Version 0.9.26.

**Why (TheBlindOni: "everything did not load... if the map loads everything ahead of time, then it would have the info already"):**
- The 0.9.25 log showed the dungeon's object groups held only 2 or 3 objects: the game hadn't created the rest yet.
- The game does know everything from the start. Each area has a placement list (vol1 FUN_180441FC0 checks every record each frame, FUN_180370DF0) holding every enemy group, chest, jar and gadget with its position and floor. The object itself is only created when the player comes near (FUN_180371810).
- Record states: 1 waiting to appear, 2 and 3 out, 4 cleared (waiting to come back).

**Changed (World.cs):**
- The mod reads the placement list along with the object groups. Every record on the current area and floor that hasn't appeared yet (state 1) is listed at its placed position.
- Kinds: enemy groups (category 5); item boxes (0x0B), breakable jars (0x0D, 0x60), barrels (4), Tim boxes (0x6B), item statues (9) and platforms (0x0E) (category 6).
- Once the real object appears, it takes the placed one's place. Cleared enemy groups and opened chests leave the list.
- Chim things and Steam Doors are not included.
- The log lists each area's placements by category, type and state, so unknown kinds can be added.

**Changed (Navigator.cs):**
- When the beacon's target is a placed thing and it appears, the beacon moves to the real object instead of saying "target gone".
- Enemy pings reach 50 m (from 30) and fade over 15 m (from 10).

**Undo:** put back the 0.9.25 HackGU.Accessibility.dll.

## Change 84: the route to another floor ends at the Platform you use (2026-11-27 23:40)
Version 0.9.27.

**Why (TheBlindOni: "still won't bring me to objective"):**
- The 0.9.26 log: the objective was on floor 1. TheBlindOni reached floor 0's way down and stood on the slope, where the game offered "Confirm button : Use" for the Platform at cell 6,23.
- The route kept saying "on the way down, keep going", pointing two pieces past the slope. The next floor is reached by using that Platform, not by walking on, so he went back and forth for minutes.

**Changed (TileNav.cs):** when the target is on another floor, the route's last point is the Platform nearest the way down (or up), within 4 pieces. Platforms are known from the area's placements (Change 83), before they appear. With no Platform known, it points past the slope as before.

**Undo:** put back the 0.9.26 HackGU.Accessibility.dll.

## Change 85: to another floor, the route follows the slope to that floor's own ramp (2026-11-28 13:35)
Version 0.9.28.

**Why (TheBlindOni: "I go to lift and it's a platform that brings me back to town... still can't reach objective"):**
- Change 84 was wrong. The Platform at the foot of floor 0's way down only offers "To Town / Platform Rest / Cancel" (the 0.9.27 log's menu). TheBlindOni took To Town.
- The map: floor 0's way down (room 03, cells 9 to 10, 23 to 24) and floor 1's way up (room 02, cells 7 to 8, 25 to 26) are the two ends of one slope. TheBlindOni walked that slope (cells 7 to 9, 23 to 24, about 2 m lower) but never went on into floor 1's ramp. The route kept pointing at floor 0's slope end, then at the Platform.
- Standing at 5,23 was too far from any ramp (over 3 pieces) to be counted as on the slope, so the route gave up ("off the map").

**Changed (TileNav.cs):**
- A route to a target on another floor now runs: this floor's ramp, down its slope, then into the other floor's matching ramp (the one whose slope end is nearest). The floor number changes there, and the normal route takes over.
- Anywhere within 6 pieces of a ramp while off the map counts as being on the slope.
- Platforms are no longer used as route ends.

**Undo:** put back the 0.9.27 HackGU.Accessibility.dll.

## Change 86: Steam Doors and trap boxes from the start; the slope route goes straight into the next floor's ramp (2026-11-28 14:20)
Version 0.9.29.

**Why (TheBlindOni: "I want the steam doors to stay and be there from the start, some the mod didn't even see... we need a working pathfinder"):**
- The four Steam Doors (placement type 0x25) and trap boxes (0x36) were in the placement list but not given a name, so they were left out. Steam Doors were also kept near-only on purpose (Change 82). That is now reversed at TheBlindOni's request.
- The 0.9.28 log: on the slope, TheBlindOni stood at cell 7,24, just short of floor 1's ramp (its open side is at y 40000, he was at 39130). The route sent him first to a point 2.5 pieces back out along the slope ("out" of floor 1's ramp), the wrong way, then back. So he never stepped into the ramp where the floor changes.

**Changed (World.cs):**
- Placement types now named: Steam Doors (0x0C, 0x24 to 0x26) are listed from the start as "Steam Door", and trap boxes (0x36 to 0x38).
- Steam Doors are no longer near-only. Opened ones still leave the list.
- Chim things stay near-only.

**Changed (TileNav.cs):** to another floor, after this floor's ramp and slope, the route goes straight to the other floor's ramp's open side, then one piece inside it. That floor's ramp is now picked by whose open side is nearest the slope.

**Undo:** put back the 0.9.28 HackGU.Accessibility.dll.

## Change 87: floors, enemy sound pace, menu lists not dumped, Game Options read by its cursor (2026-11-28 17:55)
Version 0.9.30.

**Why (TheBlindOni had to get sighted help through the floor change; "Triangle in the field reads a random list of nonsense"; Game Options doesn't read; enemy sound should speed up like combat):**
- **The floor change (0.9.29 log, with the helper):** floor 1 loaded at 15:47:02 when TheBlindOni walked straight on west out of floor 0's way down. He was at x 10878 going west; floor 1 came up at x 5371 (cell 3), about four pieces past the slope's foot. Changes 84 to 86 had pointed at the Platform, then at floor 1's ramp from the south. Both were wrong: the next floor is a separate area that loads when you keep walking out along the slope.
- **Triangle (main menu):** opening it draws the whole Memora list (about 60 quest titles) and other labels at once. Each was new text, so each was queued and read.
- **Game Options:** all its labels were read once, then nothing as the cursor moved. Its cursor is a pair of brackets drawn round the current row's value ("[ ON ]", colour CBFF5A), which the colour-highlight reading doesn't see.

**Changed (TileNav.cs):** to another floor the route is now this floor's ramp, out its open side, then on along the slope to a point six pieces out. Standing on the slope, the beacon keeps pointing on that way until the floor loads.

**Changed (Navigator.cs):** enemy pings now repeat at the battle sound's pace (140 ms plus 50 ms a metre, so fast up close) and are louder near. They are still heard out to 50 m.

**Changed (GameText.cs):**
- When more than 8 new lines appear at once and the cursor's own line (the highlight or help line) is being read, the rest are not read. They are kept for R2 + Down. With no highlight, only the first line is read.
- Short texts' screen positions are now recorded from the font state (x +0x18, y +0x1C). In a menu with a bracket cursor, the row at the brackets' height is read as "label, value" each time the row or its value changes. The log shows these as [Bracket] lines.

**Undo:** put back the 0.9.29 HackGU.Accessibility.dll.

## Change 88: people keep their own names; the task title aims the beacon (2026-11-28 18:20)
Version 0.9.31.

**Why (TheBlindOni: "I can't join the arena... a city, something I spent many tokens on, still is not usable"):**
- The 0.9.30 log in Lumina Cloth: four different people (#172, #177, #178, #179) were all called "Material Shop". The game reuses a person's memory for the next person of the same kind, and the mod read the name only once.
- So the Arena Counter's keeper, "Reception", was renamed Material Shop and dropped from the remembered places. "Arrived at Material Shop" opened the Save Shop.
- Five people near the Arena were all remembered as "Black Market" the same way.
- The task "Go to the Arena Counter" was shown but never aimed the beacon: only Haseo's coloured thoughts and @HOME did that.

**Changed (World.cs):** a person's name is read again every 32 updates. When it changes, the mod treats it as a new person, so a beacon doesn't follow the wrong one, and the log says "renamed".

**Changed (GameText.cs):** a task title "Go to (the) X", "Go see X" or "Report to X" aims the beacon at whatever carries that name. "Arena" also matches the Arena Counter's "Reception".

**Changed (Landmarks/k1_1_0_0.txt, Lumina Cloth):**
- The mark at -10 9855 is "Reception" again, and the one at -2533 754 is "Save Shop".
- The four wrong "Black Market" marks by the Arena were removed. They are relearned with their real names.

**Undo:** put back the 0.9.30 HackGU.Accessibility.dll.

## Change 89: Arena opponents are enemies (2026-11-28 19:20)
Version 0.9.32.

**Why (TheBlindOni: "arena battle, no noise"):** in the Arena (area k2_1_0_0), Haseo's team (Haseo, Piros the 3rd, Atoli) are ccGobjSpc objects. The other team (SUI, dicca, Gomasaba in the 0.9.31 log) are ccGobjBpc. Everywhere else the mod counts ccGobjBpc as party members, so the opponents were treated as friends. The battle was never noticed, and neither the tracking sound nor the enemy pings played.

**Changed (World.cs):**
- In Arena areas (key k2_), ccGobjBpc are enemies. The target cursor's tracking sound, the battle, and the enemy pings between rounds all work as in the field.
- They are called by their own names ("SUI") instead of "enemy".

**Undo:** put back the 0.9.31 HackGU.Accessibility.dll.

## Change 90: a low-HP warning sound; Game Options rows read by name (2026-11-28 19:55)
Version 0.9.33.

**Why (TheBlindOni: "can't get past part in arena, won't tell me key things"):**
- The 0.9.32 log: the battle sound worked, and the targets were named (Ingrid, Sagittarius). But Haseo's HP fell 15, 8, 4, 0 in both rounds with nothing to tell him, and he lost ("Damn.").
- Game Options: the bracket cursor was found ([Bracket] lines), but the row was read as its value alone ("OFF"). The labels (Vibration Function, Camera Type...) are drawn without a screen position.

**Changed (Combat.cs, GameText.cs):**
- **HP warning:** Haseo's HP is read from the HUD (the number just after the "HP" label). When it drops below a third of the highest seen in this area, danger.wav plays. It repeats every 5 seconds while HP stays that low, louder below a sixth. The log shows "HP low".
- **Game Options:**
  - The value is what is drawn between the brackets.
  - The row is the bracket's place in the value column, top to bottom. That picks the label with the same number after the menu title.
  - Read as "Vibration Function, ON".

**Undo:** put back the 0.9.32 HackGU.Accessibility.dll.

## Change 91: Steam Blasters timed by sound; nearby targets kept on this floor (2026-11-29 18:35)
Version 0.9.34.

**Why (TheBlindOni: "our dungeon pathfinder still doesn't work, I need to level up"):**
- The 0.9.33 log, a dungeon with no story goal (k4_0_0_0): the route kept marking sides closed by room 02's doors (cells 25/26,14/15 and 21,16/17). Those doorways have Steam Blasters (at 34200 24200, 35800 23000, 35000 26200). Their steam pushes the player back, which looked like a wall. With those doorways closed, the explorer sent him the long way or nowhere.
- From the code (ccGobjGimSteamTrap update, 0x4D61D0): a blaster's state block at +0x98 holds its state. State 1 blows steam for 90 frames (3 s), then state 0x0B (steam off) for about a second, then 1 again. Byte +0x10 is "working": a Steam Switch hit stops it.
- The entrance Platform, standing just off floor 0's map, was routed "to the way down (target on floor 1)", because floor 1 has a piece at that cell.

**Changed (World.cs):** each Steam Blaster's steam is read every frame (on or off). The log shows the first changes as "Steam Blaster #n off" or "blowing".

**Changed (Navigator.cs):**
- **Within 12 m of a Steam Blaster:** "keep going" plays from the blaster the moment its steam stops, so you can go through then. Within 6 m, the roadblock sound plays when the steam starts again.
- **Near a Steam Blaster:** within 5 m, being held up never marks a side closed.

**Changed (TileNav.cs):** a target within 2 pieces of this floor's map, at about the player's height, counts as on this floor.

**Undo:** put back the 0.9.33 HackGU.Accessibility.dll.

## Change 92: dungeon Warp Points: stand right on them, learned links used by routes (2026-11-29 19:30)
Version 0.9.35.

**Why (TheBlindOni, Spiral Dungeon: "it didn't seem to let me warp when the mod said I got to one"):**
- The 0.9.34 log: "arrived at Warp Point" at 2.5 m, but a dungeon warp works only when stood on. When TheBlindOni did step on it, the game asked "Warp?" and moved him 233 m (to 56900 28800), beside a Platform.
- The beacon then still pointed at the old warp. TheBlindOni used the Platform ("Commence warp?"), which went back to town.
- The Memora list (every task title) also aimed the beacon at old tasks ("Go to the Arena Counter").

**Changed:**
- **Navigator.cs:**
  - A Warp Point counts as reached only within 0.8 m.
  - Each warp's link is learned when it is used: standing within 2 m of a Warp Point, then jumping over 15 m. The route is planned again after the jump.
- **TileNav.cs:**
  - Learned warps are kept per dungeon in Warps\<area>.txt (floor, from cell, to cell, warp position).
  - The map route uses them as steps: walk onto the warp, then go on from where it lands.
  - Routes that use warps say so ("12 pieces, 2 warps").
- **World.cs:** each Warp Point's link fields (+0x1D0, +0x1E0) are logged once, so the game's own pairing can be read next.
- **GameText.cs:**
  - A Platform's "Commence warp?" now also says "This Platform goes back to town."
  - Task titles aim the beacon only when no more than two titles appear at once, so a list of every task doesn't.

**Undo:** put back the 0.9.34 HackGU.Accessibility.dll.

## Change 93: with no way on foot, the beacon heads for an unused Warp Point (2026-11-29 19:45)
Version 0.9.36.

**Why (TheBlindOni: "I couldn't even reach one to try"):**
- The 0.9.35 log, Spiral Dungeon: as TheBlindOni made his way west from the entrance room, sides were marked closed one after another: 33/32,17 to 18, 31/30,18, and even 30/29,18, which is inside room 0F. Talk prompts with the party and a Surprise Attack came up on the way, so some of those stops were not walls. Each wrong close cut the route further.
- The objective (cell 7,38) then had "no joined pieces" and the beacon fell back to a straight line through the walls. No Warp Point was offered.
- The Warp Points' link fields were logged at creation, before the game had filled them (all -1).

**Changed (Navigator.cs):**
- When the map route finds no way on foot, the beacon heads for the nearest Warp Point that can be walked to and hasn't been used or landed on this visit. It plays the door sound and says "Warp Point" with its direction, once. After the warp, the route is planned again from the new spot.
- A Warp Point landed on counts as used too, so the beacon doesn't send you straight back.

**Changed (World.cs):** each Warp Point's link fields are logged once it has a position (after about 200 updates), when the game has filled them in.

**Changed (TileNav.cs, Navigator.cs):**
- Being held up between two pieces of the same room never marks a side closed. A room has no walls inside.
- Walking by hand, only pressing within 2.5 m of the next route point counts as stuck (from 5 m).

**Undo:** put back the 0.9.35 HackGU.Accessibility.dll.

## Change 94: the Spiral Dungeon's warps from the game's own pairing (2026-11-29 20:00)
Version 0.9.37.

**Why (TheBlindOni: "still can't warp at all"):**
- The 0.9.36 log read the warps' link fields at last. The 38 Warp Points are numbered 0 to 37 (+0x1E0).
- Each even one has flag 4 in +0x1E2 (value 7) and sends you to the next odd one. The odd ones (value 3) only receive. For example, #52 at 21000 28600 sends to #53 at 46600 28600.
- The beacon had sent TheBlindOni to #53, a receiving warp, so standing on it did nothing.
- The map: every corridor is broken in the middle. Pieces 69 to 6C (across east-west corridors) and 71 to 74 (north-south) are gaps, and the warps at either end are the crossing. The map route had counted the gaps as floor.

**Changed:**
- **World.cs:** each Warp Point's number and flags are read every frame. The floor's warp pairs (sending warp to receiving warp) are kept for the route.
- **TileNav.cs:**
  - Gap pieces (69 to 6C, 71 to 74) are not walked.
  - The game's warp pairs are steps in the map route: walk onto the sending warp, then go on from the receiving one. So the route to the objective is the real way through, warps included.
- **Navigator.cs:**
  - A route point on a sending warp stays the beacon's target until the warp moves you. Walking near it doesn't skip it.
  - The "no way on foot" fallback only picks sending warps.

**Undo:** put back the 0.9.36 HackGU.Accessibility.dll.

## Change 95: Avatar battles, story Arena matches, items on a party member, building interiors, objectives on another floor (2026-12-01 10:40)
Version 0.9.38.

**Why (TheBlindOni's 0.9.37 night log: Arena tournament with no battle sound, four Avatar battles, not knowing who an item goes to, Raven's guild hall and other buildings not navigable, a dungeon that wouldn't lead to the next level):**
- **Avatar battles (vs Tarvos, 03:56 to 04:16):** all four logged "no player". Avatars (AvatarBase) keep their live position at +0xE0 and their model at +0xA8 (FUN_1804786E0). The mod read +0x90/+0x120, which stay 0 0 0, so Skeith and Tarvos were dropped as parked objects and no Avatar battle was seen.
- **Demon Palace Tournament (01:48):** the other team (Bordeaux, Negimaru, Grein) are ccGobjSpc like Haseo's own, so none counted as enemies. The "player" also flipped between Haseo and Bordeaux. They start at the far end, y -400 to -482, the same spots as the ccGobjBpc teams.
- **Items in battle:** after an item is picked, the party's names are drawn with the target at full brightness (alpha FF) and the others dimmed (66). The mod dropped the alpha.
- **Buildings (Raven's @HOME k1_0_0_24, Canard's k1_0_0_2, Lumina's k1_1_0_27):** the town stays loaded far around a building's room. Mac Anu's Gatekeeper, Warp Points, shops and Chaos Gate were listed inside Raven's hall, routed to, and saved as its remembered places.
- **The dungeon (02:34 to 03:52):** the story's place 127 (cell 26,30) is on floor 1. The same cell is walled off on floor 0, and the route used floor 0: "no joined pieces" for most of an hour.

**Changed:**
- **World.cs:**
  - An object reading 0 0 0 uses +0xE0 (Avatars).
  - In the Arena, a ccGobjSpc other than Haseo that first appeared at the other team's end is an enemy for the rest of the visit, by name.
  - Enemies are never picked as the player.
  - Inside a building (k1_ area ending other than _0), only things within 45 m are listed, and never the town's Chaos Gate or Warp Points.
- **GameText.cs:** within 10 s of an item's help line, when the party's names show one bright and the others dim, "on Atoli" (the bright one) is read when it changes. The log shows [Member] lines.
- **Objectives.cs, TileNav.cs, Navigator.cs:** a story place in a field or dungeon keeps its own floor (+6 in its record). The route goes to that floor (by the way down or up) when the place's cell is on it.
- **Landmarks:** k1_0_0_24, k1_0_0_2 and k1_1_0_27 were cleared of the town's places. Each keeps only its own keeper (Wise Grunty, Death Grunty, King Grunty).

**Undo:** put back the 0.9.37 HackGU.Accessibility.dll.

## Change 96: menu clean-up, round 1: Skill Trigger panels, Status pages, lists, the corner (2026-12-01 10:55)
Version 0.9.39.

**Why (TheBlindOni's menu test, main menu to Status, 0.9.38 log):**
- **Skill Trigger:** moving between panels read nothing. The chosen face button's icon is drawn white and the other three grey (909090). The chosen panel's skill name pulses white (alpha 0x40 to 0xC0), the others grey at alpha 0x80.
- **Status:** each page was cut to its first line ("Earth Legged"). Change 87's list rule treated a page of "label: value" lines like the Memora list.
- **Customize:** opening a material list read every material, then the instruction ("Olm Shell 3, Soil Bug Antenna 1, Mantis Nail, Water Attack, Material, Please select the material to add.").
- **Equipment:** numbers alone in their own colour ("18", "3", "4", "12") were taken for the cursor and read.
- **The main menu's corner:** "Haseo, LV 614, Money: 6881, GP, Party's Chim: 24, Chim" was read every time the menu reopened.

**Changed (GameText.cs):**
- **Skill Trigger:** "Triangle panel, Gale Blade" (or "empty") is read when the chosen panel changes. The log shows [Trigger] lines.
- **Status:** a page of more than 8 lines, at least half of them "label: value", is read whole again.
- **Short lists with an instruction:** a list of 4 to 8 lines that includes a "Please select..." line reads just the instruction. The rest is kept for R2 + Down, and the cursor's help line says each item as you move.
- **Numbers:** a number alone is never taken for the cursor.
- **The corner:** the Money, Party's Chim, LV, GP and Chim lines are read once a minute at most.

**Undo:** put back the 0.9.38 HackGU.Accessibility.dll.

## Change 97: menu clean-up, round 2: Skill Trigger, Party, the official forum list (2026-12-01 11:10)
Version 0.9.40.

**What the 0.9.39 test showed:**
- **Working:** Status (whole pages), Memoir, Awakening, Quest, the official site, wallpaper and BGM settings, Mail Station, greeting card "To" list, address book. The Avatar battle in the VR system now has its player and the tracking sound ("avatar target" lines).
- **Skill Trigger stuttered:** each panel was read as "Triangle panel, Triangle button" or "..., empty". Then the game's own help line read the skill again. The pulsing panel name wasn't found reliably.
- **Party:** moving read the job alone ("Lord Partizan", "Shadow Warlock"). Two of the jobs weren't in the job table, so the member's name couldn't be found.
- **The official forum (The World's site):** moving read nothing. The list scrolls with a cursor that has no colour. Each step down past the bottom brings one new title and writer into view.

**Changed:**
- **GameText.cs:**
  - The Skill Trigger says just "Triangle panel". The help line that follows names the skill set there.
  - The official forum: one new post title appearing on its own while the list is up is read as "title, by writer".
- **Screens.cs:** the party list pairs names and jobs by their order on screen ("Kuhn, Steam Gunner"). Lord Partizan was added to the job list.

**Undo:** put back the 0.9.39 HackGU.Accessibility.dll.

## Change 98: Party reads the member the cursor is on (2026-12-01 13:00)
Version 0.9.41.

**Why (TheBlindOni: "still issues with party, kinda made some worse"):**
- The 0.9.40 log: the party screen draws all the names once and then only the job of the member under the cursor ("Steam Gunner"). Change 97 paired names and jobs by their order on screen, but only one job is ever drawn, so that pairing never applied. The fixed table had Pi and Gaspard wrong.
- The member under the cursor is drawn twice more, in the details panel beside the list (Atoli at 92,38 and 140,28). So that member's name is drawn far more often than the others.

**Changed (GameText.cs, Screens.cs):**
- The party member drawn most often in the latest frames (at least twice as often as the next) is the one under the cursor. Haseo's HUD name doesn't count.
- A job read on its own gets that member's name in front ("Kuhn, Steam Gunner").
- The name-and-job pairing by order (Change 97) was removed.

**Undo:** put back the 0.9.40 HackGU.Accessibility.dll.

## Change 99: battle sound on the nearest enemy, party availability, town names, beacon kept on arrival, address book lag (2026-12-01 14:50)
Version 0.9.42.

**Why (TheBlindOni, 0.9.41 log):**
- "In the Arena I seem to hit everything else except what the sound is on": the tracking sound sat on the lock-on cursor's target, but Haseo's attacks land on whoever is nearest.
- "When I go to the main city it says both names": every town's name is fetched when one loads (MHLP_CMN_TOWN_NAME_2 "Warring City Lumina Cloth" while entering Mac Anu), and it was read along with Mac Anu's own title.
- Lumina Cloth, "a weird cut off": on the way to Reception, the beacon said "target gone" (13:36:40) as the remembered Reception was replaced by the real one coming into range, and guidance stopped.
- Party: wanted to know who is available. In the list, a member's name is drawn white (free to invite), grey 767676 (can't come now) or blue 76E1FF (in the party).
- Address book: scrolling quickly read the previous person's profile lines after the next name.
- Rengeki: only 3 chances were sounded in about 90 minutes of fights. The marker's state changes are logged now to see why.

**Changed:**
- **Combat.cs:**
  - Outside Avatar battles, the tracking sound plays from the nearest enemy within 30 m.
  - The Rengeki marker's state changes (first 60) are logged.
- **GameText.cs:**
  - MHLP_CMN_TOWN_NAME_ lines are no longer read.
  - When the highlight moves, text still waiting from the item before is dropped.
  - Party: the member's status is added ("Kuhn, Steam Gunner, not available").
- **Screens.cs:** adds that status to the job line.
- **Navigator.cs:** when a remembered place the beacon is on disappears, a live one of the same name within 15 m takes over. The log says "is here now".

**Undo:** put back the 0.9.41 HackGU.Accessibility.dll.

## Change 100: fields are routed over the game's own placed collision (2026-12-01 15:20)
Version 0.9.43.

**Why (TheBlindOni: "let's go with pathfinder first"; in the 0.9.41 log's first field he had to use a Return Feather):**
- The field route walked the minimap's 16 m pieces. It can't see a cliff, rock or wall inside a piece. Sides were closed by bumping into them (cells 14 to 16, 22 to 25), and routes to the same Platform jumped between 7 and 14 cells.
- The game's own collision ray (vol1 FUN_18067E500) shows where a field keeps its collision: *(field + 0xD88) is 40 by 40 cells of 0x180 bytes (cell x * 40 + y), each with three levels of 0x60. Each level holds +0 kind (3 = has collision), +0x10 the piece (its +0x50 the hit node, whose +0x18 is the mesh) and +0x20 to +0x5F the piece's placement matrix.

**Changed:**
- **HitNav.cs:** when a field loads, every placed piece's collision mesh is read and moved into place with its matrix, which way round the matrix is stored is worked out from the cell's centre. That gives one collision area for the whole field. The existing walking grid (50-unit cells, floors and walls, at most 45 units of climb per step) and A* run over it. The log shows "field collision: N placed pieces, T triangles".
- **TileNav.cs:** starts this when a new field loads.
- **Navigator.cs:** in fields (k3_ areas) the collision route comes first ("field collision route to X: N cells, M route points"). The piece map and trails are only the fallback.

**Undo:** put back the 0.9.42 HackGU.Accessibility.dll.

## Change 101: dungeon floors are routed over the game's own collision too (2026-12-01)
Version 0.9.44.

**Why (TheBlindOni: "there is a great log for u"):**
- The 0.9.43 log showed the field collision route working. It read 212 pieces and 9733 triangles, built a 419 by 835 cell grid, and reached treasures and enemies with only one closed side all session.
- Dungeons still walked the 16 m piece map, bumping into walls to find closed sides.
- The dungeon branch of the game's collision ray (vol1 FUN_1805EAB50) shows where a dungeon floor keeps its collision. It is the object at *(vol1 + 0xF84418):
  - +0 is nonzero while a dungeon is up, +4 is the cell count, +8 is the number of cells across, and +0x68 is the cell pointers.
  - Each cell's +0x60 is a list of pieces.
  - A placed piece (+4 == 0) has its hit node at *(*(piece+0x10)+0x50) and its matrix at piece+0x20.
  - A piece with +4 == 3 is its own node, *(piece+0x10).
  - The mesh is at node+0x18.

**Changed:**
- **HitNav.cs:** DungeonLoaded reads every piece once, moves it into place, and makes one collision area for the floor. It waits up to about 20 s for the floor to finish placing its pieces. The log shows "dungeon collision: N pieces (placed, own), skipped, T triangles, from (...) to (...)". Whole-area collision (fields and dungeons) is now checked before the loose meshes.
- **TileNav.cs:** starts this whenever the dungeon map or floor changes. It also keeps the current floor for the Navigator.
- **Navigator.cs:**
  - In dungeons (k4_), when the target is on this floor, the collision route comes first. The log shows "dungeon collision route to X".
  - For the way to another floor and across Warp Points, the piece map still plans. Each leg of that plan is now walked over the collision grid, round the walls, as town routes already were.

**Undo:** put back the 0.9.43 HackGU.Accessibility.dll.

## Change 102: the beacon heads for the Beast Temple, and the Chaos Gate names each Area (2026-12-01)
Version 0.9.45.

**Why (TheBlindOni: "pathfinder did great but still didn't go to next floor to find beast temple"; Chaos Gate menus first so he can be sure he's warping to a dungeon):**
- The 0.9.44 log shows the dungeon collision working: 163 pieces, a 900 by 707 cell grid, and steady routes all over floor 0. The objective was only "unexplored room". Once every room on floor 0 was done (16:03:26), nothing was left to aim at, so the beacon stopped and never went down.
- The game's own map already marks the goal room. Turn byte 2 is room 07 on floor 1, the Beast Temple.
- In the Chaos Gate Bookmark list, every row is drawn in the same colour. The mod read the bookmark's note but mostly not the Area's name, plus stray words ("Puddle", "Weed Eater"). The mission and level lines were read only the first time they appeared.
- The game fills the Area panel with vol1 FUN_1802848F0 every time the cursor moves in Bookmark, Warp Record or Area Word. That panel holds the three Area Words already in English, at +0x58/+0x60/+0x68.

**Changed:**
- **TileNav.cs:**
  - The goal room (turn byte 2) is offered as "Beast Temple" on its own floor, from the moment the dungeon loads until the player has been in it. The log shows "goal room (Beast Temple) is room NN on floor F".
  - While it's waiting, unexplored rooms are still listed to pick by hand, but they no longer take the beacon.
  - A target on another floor is no longer pulled onto the current floor's map. That was the snap meant for a Platform beside the map's edge.
- **Chaos.cs (new):** hooks the Area panel. It logs the name, kind, sub kind and levels ("[Chaos] panel: ...") so the kind numbers can be matched to fields and dungeons.
- **GameText.cs:** 0.3 s after each move, reads one line, cutting older speech:
  - the Area's name;
  - its mission ("Get the treasure in the Beast Temple" means a dungeon);
  - the monster and item lines;
  - the bookmark's note.
  These lines aren't read again on their own.
- **PartLoader.cs:** installs Chaos.

**Undo:** put back the 0.9.44 HackGU.Accessibility.dll.

## Change 103: the way down is walked over the collision, and the Chaos Gate says field or dungeon (2026-12-01)
Version 0.9.46.

**Why (TheBlindOni: shrine-style dungeon; it took him to the next floor only after he opened doors himself and got through the Steam Blasters):**
- The 0.9.45 log, part one:
  - The Beast Temple was found from the start: room 08 on floor 1.
  - Getting to the way down still used the piece map, which goes through the middle of each shared side.
  - In this temple the corridors run along the piece edges: Steam Door #61 stood at 32450, 20800, right on a corner.
  - So the side middles (8 m off) were walls. Sides 20,12 / 19,12 and 20,13 / 19,13 were closed again and again, even after the door was opened, and then "no joined pieces" for minutes.
- The 0.9.45 log, part two:
  - Once he was down, floor 1's collision route went straight for the temple.
  - The Chaos panel's kind numbers line up with the missions: 0 with "Defeat the boss" and "Reach the temple with Symbol Fragments" (fields), 2 and 3 with "Get the treasure in the Beast Temple" (dungeons).

**Changed:**
- **TileNav.cs:** new WayTo gives the nearest ramp's open side towards the target's floor, plus the point six pieces on along the slope.
- **Navigator.cs:**
  - For a dungeon target on another floor, the route is now the floor's collision route to that ramp side, then on along the slope ("dungeon collision route to Beast Temple: ... to the way down, then on along the slope"). The piece map is only the fallback, for floors joined only by Warp Points.
  - A Steam Door now counts as the block when it's within 10 m (it was 5 m).
- **GameText.cs:** the Chaos Gate line says "field" or "dungeon" after the Area's name.

**Undo:** put back the 0.9.45 HackGU.Accessibility.dll.

## Change 104: slopes walked to where the next floor loads; traps out of the list; Endrance an enemy; town menu; event NPCs (2026-12-01)
Version 0.9.47.

**Why (TheBlindOni, after a long session, 16:43 to 21:47):**
- **Dungeons.**
  - The beacon never reached a Beast Temple.
  - "no dungeon collision route to the way to floor 2: no walkable floor within 4 m of the target" came up again and again. The ramp's open side has no ground in the collision.
  - In the cave dungeon the slope went down to a landing at -450 (a Platform there) and turned. The next floor (k4_0_1_0) loaded only at -900. The old "six pieces on" point stopped at the landing, and TheBlindOni walked back up (18:19 to 18:21).
- **Arena.** The Demon Palace final against Endrance had no battle sound. Endrance is ccGobjSpcEnd, which the mod counts as party.
- **Lumina Cloth Chaos Gate.** On the To Town / Cancel menu the choice not under the cursor is the dimmed one (767676). The mod read the dimmed one, so it said Cancel while To Town was chosen.
- **Crowning Ceremony.** "I need to talk to the event NPC in Mac Anu's southern harbor." The Captain (ccGobjNpc) was there, but nothing marked him.
- **Traps.** Steam Blasters and Destroyers were in the list, Destroyers even as enemies with enemy pings. They can't be switched off (the Steam Switch is for knocking Chim Chims off their trams, TheBlindOni).

**Changed:**
- **HitNav.cs:** new SlopeEnd finds the floor collision's lowest ground (going down) or highest (going up) nearest the ramp. That's where the slope really ends and the next floor loads.
- **Navigator.cs:**
  - The way to another floor goes to that slope end over the collision ("..., slope end at X Y Z"), including when the player is already out on the slope.
  - Steam Blasters and Destroyers are left out of the things to go to. Their warning sounds stay.
- **World.cs:**
  - Destroyers are no longer enemies.
  - Endrance (ccGobjSpcEnd) is an enemy in Arena areas (k2_).
  - In towns, a ccGobjNpc who isn't a standing service (shops, Kiosk, Save Shop, Reception, Gatekeeper, Grunties, clerks) is the objective. That covers the Captain.
- **GameText.cs:** on the Chaos Gate's To Town / Cancel menu, a dimmed highlight means the other choice.

**Not changed yet:** Rengeki. In this log the chance sound came at 17:06, 17:08, 17:11, 17:12 and 17:48, but a Rengeki at 17:09:35 had no chance before it, so the marker still misses some.

**Undo:** put back the 0.9.46 HackGU.Accessibility.dll.

## Change 105: towns are routed over the game's own collision list (2026-12-01)
Version 0.9.48.

**Why (TheBlindOni: "the captain is who i guessed... the mod will not let me get to him, it stops 9 m below"):**
- The 0.9.47 log: the Captain (now the objective) stood at 5630, -22320, 290, on the transport ship's deck. TheBlindOni was stuck at 4755, -22126, -47.
- The town walking grid said "player is not over any known floor". Its meshes come only from pieces seen loading, and they didn't cover Mac Anu's harbor or the ship. So the route fell back to straight lines.
- In towns the game's collision ray (FUN_18067E500) uses FUN_18018B2F0. That walks a linked list of hit nodes from *(vol1+0xF7DE98), next at +8, to *(vol1+0xF7DE90). The nodes have the same layout as a dungeon's own pieces.

**Changed:**
- **HitNav.cs:** TownTick / TownLoaded read the whole list, every node with its mesh, moved into place, as one collision area. They re-read whenever the list's first node changes (a new area load). The log shows "town collision for KEY: N hit nodes, M with triangles, T triangles".
- **Navigator.cs:** calls TownTick in towns, the Arena and k5_ areas.
- **TileNav.cs:** passes the list's addresses on.

**Undo:** put back the 0.9.47 HackGU.Accessibility.dll.

## Change 106: what the town collision list holds gets logged (2026-12-01)
Version 0.9.49.

**Why (TheBlindOni: "still wont get there"):**
- The 0.9.48 log has no "town collision" line at all. So in Mac Anu the list at *(vol1+0xF7DE98) read as empty, or was never read, and the route was the same straight line as before.
- In the code (FUN_180151CA0 / FUN_180151D70), models add their hit nodes to this list. FUN_18018B250 takes them off again. Whether a town's ground is in it at all is still unknown.

**Changed:**
- **HitNav.cs:** on entering each area, logs "town hit list in KEY: read, first, last, count", the list's own count being at 0xF7DE08. The next log shows whether the list is empty in towns or holds the town.

**Undo:** put back the 0.9.48 HackGU.Accessibility.dll.

## Change 107: the town collision list is read again when Mac Anu loads a district (2026-12-01)
Version 0.9.50.

**Why (the 0.9.49 log):**
- On entering Mac Anu the list held 9 nodes, and the mod read 10 nodes and 1414 triangles: "town collision for k1_0_0_0...". The grid came to 720 by 952 cells.
- After the warp to the Harbor, the harbor's pieces came in (589, 295 and 476 triangles). The list's first node stayed the same, so the mod never read it again. The route still said "player is not over any known floor" and stopped short of the Captain.

**Changed:**
- **HitNav.cs:** TownTick re-reads the list when its first node, last node or count changes, so districts loaded later, such as the harbor and the ship, join the walking grid.

**Undo:** put back the 0.9.49 HackGU.Accessibility.dll.

## Change 108: town collision written out for study (2026-12-01)
Version 0.9.51.

**Why (TheBlindOni: "still not going to captain"):**
- The 0.9.50 log: the list is now re-read as districts load (1414, 1076, then 1257 triangles), and the harbor joined the walking grid (720 by 923 cells, 80986 walkable).
- The route now says "no walkable way found (25054 cells searched)". The Captain's deck (z 290) has ground, but the grid finds no way up to it.
- Haseo stood pressed against something at x 4755 for many seconds.
- I need to see the harbor's shapes themselves to find the way aboard, rather than guess again.

**Changed:**
- **HitNav.cs:** each town list read is written to NoSightDump\town.bin (the triangles) and town_nodes.txt (each node's size and extent).

**Undo:** put back the 0.9.50 HackGU.Accessibility.dll.

## Change 109: steps counted one way, and the nearest reachable spot when the target is fenced in (2026-12-01)
Version 0.9.52.

**Why (from the harbor shapes 0.9.51 wrote out):**
- The ship is one 126-triangle node: deck at 250, and the Captain on a small stand at 290.
- The gangway is a ramp from the dock (33) to 274 between two walls (y -20477 and -20714). Over it lies a second, slightly higher surface, a rail rising to 361. The grid keeps the higher of two close surfaces.
- From 361 down to the deck is a drop of 86. Steps were counted both ways with a 45 limit, so the deck was cut off from the dock.
- The south quay has a curb from -47 to 0 within one cell, a step of 47.
- The Captain's stand is fenced in by walls. Even with the deck reachable, his own spot isn't.
- A copy of the grid rules run on these shapes reached the deck from the warp point once drops were allowed and steps went to 50.

**Changed:**
- **HitNav.cs:**
  - A step up is at most 50 (was 45 both ways). A step down may be up to 1.5 m, since Haseo can step off a ledge but not climb one.
  - When the target itself can't be reached, the route goes to the nearest spot the search did reach, if that is within 6 m. The log says "ending N m from the target (the nearest reachable spot)".

**Undo:** put back the 0.9.51 HackGU.Accessibility.dll.

## Change 110: who's been talked to is kept, and those left come first (2026-12-01)
Version 0.9.53.

**Why (TheBlindOni, at the Crowning Ceremony on Ibrasel, k5_0_0_31: "talk to everyone... i feel like there are others that i cannot get to"):**
- 0.9.52 got TheBlindOni to the Captain: "ending 1.4 m from the target (the nearest reachable spot)".
- On the ship the log shows 16 people (ccGobjIslandNpc): Silabus, Gaspard, Gabi, Sirius, Kaede, Zelkova, Nogmung, Ninjato, Heavenly Flower, angel hair, Antares, Matsu, Ingrid, Great Leo, Alkaid, Pi, Piros the 3rd. Several of them are made again and again as Haseo moves.
- The beacon arrived at every one of them except Piros the 3rd. He stands lower down, at -4607, -831, -185. The list was sorted by distance only, so the one not yet talked to never stood out.

**Changed:**
- **GameText.cs:** when a story conversation line (MainScenario...) appears, it tells the Navigator.
- **Navigator.cs:**
  - NoteTalk marks the nearest person within 4 m as talked to, for this area ("talked to NAME (N in this area)").
  - The list puts people not yet talked to first, nearest first.
  - When at least 3 have been talked to and none of the people there are left, "Talked to everyone here" is said once, with the arrive sound.

**Undo:** put back the 0.9.52 HackGU.Accessibility.dll.

## Change 111: Matsu, the collision route first in towns, and who's been talked to (2026-12-02)
Version 0.9.54.

**Why (TheBlindOni: "that didnt fix whatever the problem is, i dont know how to progress story past this point"):**
- Walkthroughs (speedrun.com Rebirth guide; GameFAQs, nobodys_savior): at the ceremony you talk to everyone, Piros the 3rd and Matsu included, then go to the awning or balcony to talk with Atoli.
- The 0.9.53 log has the ceremony's lines MainScenario03643 to 03683. Lines 03649/50, 03661, 03669 and 03676 to 03678 never came up. Haseo never reached Matsu, who stands one deck down at -1100, -5900, 0.
- The route to Matsu was always a walked trail ("trail route to Matsu: 47 trail points, 25 legs"). It went round and round, even though the ship's collision was loaded (2 nodes, 2007 triangles, grid 323 by 269).
- Several of the ship's people are the same objects renamed back and forth ("renamed Great Leo to Matsu").
- 0.9.53 never logged a single "talked to". NoteTalk looked for the player in the list, but the player isn't in that list; it's handed over separately.

**Changed:**
- **Navigator.cs:**
  - In towns and story places, the collision route comes before walked trails. Trails are only the fallback.
  - NoteTalk uses the last list and player position from before the conversation, within 5 m. It logs when it can't tell who.
- **World.cs:** in story places (k5_), a story character other than Haseo (ccGobjSpc) is the objective, such as Atoli on the awning.

**Undo:** put back the 0.9.53 HackGU.Accessibility.dll.

## Change 112: people are no longer made objectives (2026-12-02)
Version 0.9.55.

**Why (TheBlindOni: "that let me past it, however the captain is now the only thing i seem to be able to navigate to, i dont think we need to pull attention to people... if our pathfinder can find them all then we are good"):**
- 0.9.54 got TheBlindOni past the Crowning Ceremony. Its collision routes reached everyone.
- Back in Mac Anu, the Change 104 rule (a town ccGobjNpc that isn't a service is the objective) made 18 "objectives". The beacon kept going back to the Captain.

**Changed:**
- **World.cs:** removed the town event-NPC objective rule and the k5_ story-character objective rule.
- **Navigator.cs:** the list is sorted as before (objectives, then nearest). The not-yet-talked-to ordering and the "Talked to everyone here" line are off. Who was talked to is still logged.

**Undo:** put back the 0.9.54 HackGU.Accessibility.dll.

## Change 113: the remembered Captain marks are gone (2026-12-02)
Version 0.9.56.

**Why (TheBlindOni: "it says 9.55 and captain is still only thing i can go to"):**
- The 0.9.55 log: every Next gave "Captain", ids #800045 to #800050, from about 500 m away. These were remembered places (Landmarks), not the live Captain.
- While the Captain was an objective (0.9.47 to 0.9.54), Landmarks saved him as an "Objective" at every spot the transport ship carried him: 18 marks in Landmarks\k1_0_0_0.txt, from -22715 down to -28909. Remembered objectives stayed objectives after the rule was removed.

**Changed:**
- **Landmarks.cs:** objectives are never remembered, and remembered "Objective" marks are dropped when an area's file is loaded.
- **Landmarks\k1_0_0_0.txt:** the 18 Objective Captain lines and the old Captain line were removed by hand.

**Undo:** put back the 0.9.55 HackGU.Accessibility.dll.

## Change 114: game over question, Avatar shot sounds, "down" call-outs, and the hunt for HP (2026-12-02)
Version 0.9.57.

**Why (TheBlindOni, near the end of Vol 1):**
1. "when i lose a battle it asks if you want to continue, those arent read aloud and when i slip up and say no it closes game."
2. Avatar battles: "each enemy epitaph has projectiles that you can slash at to break before they hit you, could we give these each a subtle but unique sound."
3. "i would love to know when i have actually killed a thing, like ff7r."
4. "our health sound for us doesnt really work that well either, i really just guess at my health and sp."

**Found:**
- The game over screen is a picture: menu/xgameover_01, stepped by vol1 0x462AC0. Its Yes/No question is part of that picture.
- The Avatar battle "Retry?" was read, but a battle shout cut in ("Yes", "Thunder Spark!", then "Retry?").
- Avatar shots (AvatarNormalShot, AvatarHomingShot, AvatarTarvosDiffShot; Haseo's own AvatarSkeNormalShot) aren't in the object groups. They share a per-frame step, vol1 0x1E95B0, and keep their position at +0x20.
- HP: the HUD number is drawn only when it changes. The max seen in an area isn't Haseo's real max (1881 once). The game's own HP value hasn't been found yet.

**Changed:**
- **Choice.cs:**
  - Hooks the game over step. A Yes/No opening within 2 minutes after it, with no question of its own, is read as "Game over. Continue? Yes" (or No).
  - Every question is now read together with the choice under the cursor, cutting older speech.
- **GameText.cs:** battle shouts (skillvoice, SPCSpeechBubble, playerSe, spcbattle) are held back for 3 s after a question opens.
- **Shots.cs (new):**
  - Hooks the shot step.
  - In Avatar battles, the 3 nearest enemy shots within 60 m each play a soft sound at their own position, faster as they come in and quieter than the Avatar's tracking sound.
  - Each enemy Avatar has its own sound: Sounds\shot-kite.wav (rising chirp), shot-macha.wav (soft bell), shot-magus.wav (low bloop), shot-tarvos.wav (short metallic buzz), shot-other.wav (wooden tick).
  - Haseo's own shots stay silent.
- **Combat.cs:**
  - Defeats: an enemy within 30 m that vanishes during a fight, or just as it ends, is said as "NAME down" (several together in one line). Not in Avatar battles.
  - HpFind: each time the HUD's HP holds still at a new value, Haseo's object and its first pointers are searched for that value. Only the places that held every value so far are kept, and the log shows "HP is at ..." with the numbers around it. Once found, HP and its max can be read straight from the game instead of guessed.
- **World.cs:** ClassNameOf for the shot hook. **PartLoader.cs:** installs Shots. **Navigator.cs:** pumps Shots and Defeats.

**Undo:** put back the 0.9.56 HackGU.Accessibility.dll (the new sounds are only used by 0.9.57).

## Change 115: Haseo's health read from the game; menu questions quiet again; more shot hooks (2026-12-02)
Version 0.9.58.

**Why (the 0.9.57 log, 14:00 to 15:01):**
- **Regression.** 0.9.57 read every Yes/No question as it was set up. The main menu builds hidden ones each time it opens, so "Logging out from The World. Yes" was said 22 times, plus "Initiate Area warp? Yes" and "Sort Bookmarks".
- **HP found.**
  - Field: 990 at Haseo's short +0x1E4 (and int +0x1F0, at full health).
  - Avatar battle: at the Avatar's +0x2A0 → +0x1E4, 2446, with 2518 at +0x1F0 (the max) and 640 / 650 at +0x1E6 / +0x1F4.
  - Later searches came up empty while the HUD number was still rolling, so the mod now reads these places directly and logs them against the HUD to confirm.
- **No shot was ever caught.** The shared step (0x1E95B0) never ran in the Avatar battles. AvatarHomingShot's own update (0x1E9980) keeps its position at +0x70.
- **No "down" call-outs.** Every fight in this log was an Avatar battle, which doesn't use them.

**Changed:**
- **Choice.cs:** back to reading only the choice under the cursor, except after a game over ("Game over. Continue? Yes"). Every question is logged as "question: ...".
- **Combat.cs:**
  - HealthPoll reads HP (short +0x1E4) and max (int +0x1F0) from Haseo, or from his Avatar's +0x2A0 in Avatar battles.
  - Said: "Health half" when going under half. "Health low" with the danger sound when going under a quarter, and the sound again every 5 s while it stays there. Healing past the line (with a 10 % margin) resets it.
  - The old HUD-based warning only runs when the game's numbers can't be read.
  - Logs "health N of M, SP? S of T (HUD said H)" to check SP's place.
- **Shots.cs:** also hooks the update of AvatarHomingShot (0x1E9980), AvatarTarvosDiffShot (0x22B8E0), AvatarCaptureShot (0x22C690) and AvatarMachaFunnel (0x20CCD0). It reads position at +0x70 (falling back to +0x20) and logs the first of each kind with both.

**Undo:** put back the 0.9.57 HackGU.Accessibility.dll.

## Change 116: wrap-up for the first release (2026-12-02)
Version 0.9.59.

**Why (TheBlindOni: "lets wrap up these pieces and post this today"):** from the 0.9.58 log (17:34 to 19:54):
- **Health.** The game's own numbers read right: "health 990 of 990, SP? 160 of 160", then 972 of 990 with SP 155 of 160 as he fought. The SP place is confirmed: the equipment screen said Max SP 160.
- **Quest Shop.** A job's Summary runs over pages and only page 1 is drawn: "Assist me in my research of the / Black Sleipnir. 1 of 2". The rest was never read. The game asks for the whole text as BM_ID_009_3outline.
- **Equipment.** The list draws the element or status in front ("Fire Gai Gu", "Sleep Zhen"). The mod read the item's own name, "Gai Gu" or "Zhen".
- **Wrong choice read.** On the item menus' Item / Equipment / Material tabs the dimmed tab is the one not chosen. The mod read the dimmed one, as at the Chaos Gate before.

**Changed:**
- **GameText.cs:**
  - A job's Summary is read whole from the game's text in place of the drawn page ("quest summary read whole").
  - Equipment rows are read as drawn ("Fire Gai Gu. Dual Swords level 1").
  - Dimmed-tab rule for the item menu tabs, in the same group list as the Chaos Gate's To Town / Cancel.
- **Combat.cs / Screens.cs:** R2 + Select's status now starts with "HP N of M, SP N of M" from the game itself.
- **ModConfig.json:** version 0.9.59.

**Undo:** put back the 0.9.58 HackGU.Accessibility.dll.

## Change 117: controller only (2026-12-02)
Version 0.9.60.

**Why (TheBlindOni: "i actually dont want to list any keyboard commands, in game or in readme, the game is meant to be played with controller"):**
- The game is meant to be played with a controller, and the mod supports one fully.

**Changed:**
- **Navigator.cs:** the spoken hint is now "beacon needs the 3D audio: hold R2 and press Start" (it was "press F9").
- **AudioProbe.cs:** the log line names R2 + Start.
- **README.txt:** the keyboard section and every F key are removed. It says the mod is played with a controller only.
- The keys themselves still work, but nothing points to them.
- **Release zip:** rebuilt as HackGU.Accessibility-0.9.60.zip, the old one removed.

**Undo:** put back the 0.9.59 HackGU.Accessibility.dll.

## Change 118: dungeons: Steam Doors, Steam Blasters, out-of-reach targets, quest targets (2026-12-02)
Version 0.9.61.

**Why (TheBlindOni, on fixing the dungeon problems: "ALL I WOULD LIKE FIXED BEFORE I RELEASE"):**
- Steam Doors and Steam Blasters aren't part of the floor's collision, so routes ran straight through them. A door was found only by walking into it, and Blasters were brute forced.
- Things the collision has no way to (the King Chim Chim on its cart: "no walkable way found (72457 cells searched)") kept the beacon pulling.
- In quest dungeons, once the quest's places were reached, the beacon only led through unexplored rooms.

**Changed:**
- **Navigator.cs:**
  - **Steam Doors.** A closed Steam Door within 3 m of the next 25 m of the route: the beacon goes to the door first ("... is on the way"). Within 3.5 m of it the beacon is quiet and the door sound plays once ("waiting for it to open"). Once it opens it leaves the list, and the way goes on.
  - **Steam Blasters.** One blowing within 2 m of the next stretch and 8 m of Haseo: the beacon is quiet (and a walk stops) until it's off. The keep going sound already plays then.
  - **Out of reach.** A live thing that twice gets "no walkable way" over this floor's collision is skipped for a minute, with the roadblock sound, and the beacon moves on ("can't be reached from here").
  - **Quest targets.** In fields and dungeons, things whose name appears in the taken job's subject or summary become objectives after the quest's own places, the longest name winning. Their kind stays, so an enemy still starts battles. They also take over from "unexplored room".
- **GameText.cs:** QuestText is the subject and summary of the job last opened in full at the Quest Shop (logged "quest: ...").
- **README.txt:** tips for Steam Doors, Steam Blasters and out-of-reach targets; known issues updated.
- **ModConfig.json:** version 0.9.61.
- **Release zip:** HackGU.Accessibility-0.9.61.zip.

**Undo:** put back the 0.9.60 HackGU.Accessibility.dll.

## Change 119 — 0.9.62 (2026-12-02, 21:15 Central)

**Why:** 0.9.61 test in the "Underground Exploration" quest cave (one floor, quest: collect Decaying Stone at the innermost part). TheBlindOni: the mod keeps swapping what he picked for something else, and the navigator quit with the quest unfinished.

**What the log showed:**
- The Decaying Stone (a ccGobjGimEvent) did come into the list at 20:43:27 ("quest target: Decaying Stone"), right after the rival party's scene. But quest targets were ordered *after* unexplored rooms, so the beacon took TheBlindOni back round the cave. The stone then dropped out of the game's range and was never offered again. Once every room was explored the objectives list was empty: "objectives, 0".
- A Treasure TheBlindOni picked 60 m away went "target gone" at 20:48:56 as it went out of range (the game only keeps nearby objects loaded), and the beacon jumped to an unexplored room.
- This dungeon has one floor only, so floor changes were not exercised.

**Changes (Navigator.cs):**
- Picked targets that go out of range far from the player (more than 8 m, not in a battle) stay the target, at the spot they were last seen. When something of the same name loads again there, the beacon moves onto it. Reaching the spot with nothing there plays the arrive sound and ends it. Gone beside the player (opened, taken, beaten) still ends as before.
- Quest targets are remembered at their last spot for the area, and stay objectives after unloading. Forgotten when they disappear beside the player (picked up or beaten).
- Objective order: story places first, then the quest's target, then unexplored rooms and the Beast Temple.
- Removed 0.9.61's "can't be reached, skipped for a minute" switch: a target with no walkable way stays the target and the map of pieces routes it.

README: quest details tip; the unreachable line replaced with "the beacon never swaps what you picked".

## Change 120 — 0.9.63 (2026-12-02, 21:30 Central)

**Why:** TheBlindOni, before the next test: credit Amethyst for the sounds at start-up, and stop the pathfinder whenever he doesn't have control of Haseo.

**Changes:**
- Program.cs: the start-up line is now "dot hack N S 0.9.63 loaded. Mod sounds provided by Amethyst." README credit line too.
- Navigator.cs: a "no control" state = in a battle, the game's scene actors (ccPuppetShowCast) are out (they only exist during story scenes, e.g. the rival party scene and the Quest Shop scene in the 0.9.61 log), or a Yes/No question came up in the last 1.5 s. While it holds: no beacon pings, no new auto objective (so no announcement over scene dialogue), no auto-walk, no enemy/object/steam cues. The picked target is kept. When control returns the stuck timer restarts so the scene doesn't count as being stuck. Logged as "paused: no control" / "control back: pathfinder on".

**Not changed yet:** the Yata/Ovan scenes reading lines from the Skip prompt; not in the logs on hand, waiting for a description or a log of it.

## Change 121 — 0.9.64 (2026-12-02, 21:40 Central)

**Why:** TheBlindOni: in the field Piros sent him to, and in the scenes with Atoli there, the Skip prompt was read with no button pressed.

**What the 0.9.58 log showed:** at 19:37:37, at the end of the PKers' scene ("This is supposed to be Matsu's job. Where did he go?"), the game opened its own "Skip?" window and answered Yes 0.6 s later. No button was pressed. The mod read "Yes", "Yes", "Skip?" over the scene.

**Changes:**
- Pad.cs: records when Start (without R2) reaches the game (StartAt).
- Choice.cs: a "Skip?" window that opens without Start pressed in the last 2.5 s is silent: its choices aren't read on opening, on cursor moves, or by polling. Logged as "Skip? the game asked itself: not read".
- Program.cs: for 3 s after such a window, the drawn words "Skip?", "Yes" and "No" aren't spoken.
- Pressing Start yourself to skip a scene still reads the prompt as before.

## Change 122 — 0.9.65 (2026-12-02, 21:50 Central)

**Why:** TheBlindOni: the name should be heard as "dot hack No Sight". Screen readers spell out ".hack//N.S." letter by letter and slash by slash, and the start-up line said "dot hack N S".

**Changes:**
- Program.cs: start-up line is now "dot hack No Sight 0.9.65 loaded. Mod sounds provided by Amethyst."
- ModConfig.json (what the mod manager reads out): ModName "dot hack No Sight"; the description gives the written form, .hack//N.S.
- README title: "dot hack No Sight (.hack//N.S.)".
- Unchanged: the mod's folder and ID (HackGU.Accessibility), so installs and updates still find it.

## Change 123 — README only (2026-12-02, 21:55 Central)

**Why:** TheBlindOni wants this to be the first of his READMEs that explains No Sight versus Access.

**Change:** README.txt gets a "No Sight, not Access" section under the credits. It says the mod is for blind players with spatial sound awareness, isn't access for everyone, has no auto-play, aims to make every part of the game playable by blind players, and is made by a blind developer. "A pathfinder that walks you around walls" is now "leads you", so the README doesn't sound like auto-play. Release zip 0.9.65 rebuilt; the DLL is unchanged.

## Change 124 — README only (2026-12-02, 21:58 Central)

**Why:** TheBlindOni wanted the No Sight section written like one of the game's own forum threads.

**Change:** the "No Sight, not Access" section is now a Community Forum: Rumors thread: TheBlindOni's post with the same facts (No Sight not Access, for blind players with spatial sound awareness, no auto-play, made by a blind developer), then a reply from "Chim Chim Fan" and TheBlindOni's answer. Release zip 0.9.65 rebuilt; the DLL is unchanged.

## Change 125 — Accessibility Mod Manager beta (2026-12-02, 22:40 Central)

**Why:** TheBlindOni: post dot hack No Sight to Amethyst's Accessibility Mod Manager, like BlindPatch.

**Found while packaging:** builds 0.9.63 to 0.9.65 had copied the new DLL into the release folder as "fixed.dll", leaving the old 0.9.62 HackGU.Accessibility.dll beside it. The installed mod was always right; only the release folder and its zips were wrong. Fixed, and the 0.9.65 zip was rebuilt.

**What the manager package does** (dot-hack-No-Sight-0.9.65-beta.1.zip, beta channel):
- Copies dinput8.dll (Ultimate ASI Loader), Reloaded.Mod.Loader.Bootstrapper.asi and a Reloaded-II folder (the loader, the reloaded.sharedlib.hooks library and the mod) into the game folder.
- Needs the .NET 9 Desktop Runtime (x64); the manager installs it if missing (its own pinned 9.0.18 preset).
- setup.ps1 (after install and on updates): with no working Reloaded-II on the computer, writes %APPDATA%\Reloaded-Mod-Loader-II\ReloadedII.json to use the game folder's copy (an old file is kept as .nosight-backup). With a working Reloaded-II for other games, leaves it alone and copies the mod into its Mods folder. Either way writes Apps\hackgu.exe\AppConfig.json with the real game path and the two mods switched on.
- uninstall.ps1 undoes that.

**Catalog:** TheBlindOni/accessible-mods: package in releases/hackgu/, game "hackgu-last-recode" (Steam app 525480, hackGU.exe) and the release added to index.json. The download's SHA-256 was checked from the public link.

**Not yet tested:** an install through the manager. Copies of the package, manifest and scripts are in NoSight_fixes\manager.

## Change 126 — 0.9.66 (2026-12-02, 23:00 Central)

**Why:** TheBlindOni: make sure no pirated copies can use the mods (Amethyst does the same in his).

**Change (Genuine.cs, Program.cs):** at start, before anything is hooked, the mod checks the game is the Steam copy:
- steam_api64.dll beside hackGU.exe must exist and carry Valve's code signature (the certificate subject names Valve);
- WinVerifyTrust (offline, no prompts) must not say the file was changed after signing or has no signature. Certificate chain or expiry trouble is only logged, so an old signature on a real copy can't lock anyone out;
- none of the usual Steam emulator or crack files (steam_emu.ini, steam_settings, SmartSteamEmu, ColdClientLoader.ini, CODEX.ini, OnlineFix and others) may be in the game folder;
- under Wine or Proton only Valve's name and the crack files are checked.
On a failed check the mod says once that it couldn't confirm the Steam copy and installs nothing else. The log says why ("Steam copy confirmed (...)" or "not the Steam copy of the game (...)").

Checked here: TheBlindOni's steam_api64.dll is signed "O = Valve, CN = Valve" (DigiCert). Not yet run in game.

## Change 127 — 0.9.67 (2026-12-02, 23:20 Central)

**Why:** TheBlindOni asked for this line on a pirated copy: "Silly Jack Sparrow, pirates cannot use this mod."
**Change (Program.cs):** the failed Steam check now says that line first, then the explanation. The same line was added to Fable NoSight 0.62 and BlindPatch beta 3.

## Change 128 — 0.9.68 (2026-12-03, 6:30 PM Central)

**Why:** TheBlindOni: "can we make the mods recognize the controller type that is plugged in? So that an Xbox controller won't be given PS5 commands and vice versa."
**Change:** new PadNames.cs. At start the mod reads the Windows raw input device list: a gamepad with Sony's vendor ID (054C) means PlayStation names, anything else means Xbox names. The mod's own lines and the game's button icons it reads out (the Cross/Circle/Square/Triangle panels, Confirm/Cancel button names) become A, B, X, Y, LB, RB, LT, RT, View and Menu on an Xbox controller. The log says which it picked ("controller: ... names"). README notes it.

## Proposed change: real menu cursors, Volumes 2 to 4, colour codes, speech cutting itself off (2026-12-25, contributed)

**Why (player reports on 0.9.68):** colour codes such as "EFFF" are read aloud; speech keeps interrupting itself; no navigation sounds, and no sign of which keys to use; New Game reads the description instead of the mode's name.

**Causes found in the code:**
- While a line types itself out, the plain text draw is given the number of visible letters so far, not counting tags. The mod read that many bytes instead, which cut "Hello <colorEFFF83>there" inside the tag, and `Clean` only removed whole tags. `<colorEFFF83>` is a real colour in all four volumes. Choice windows (Choice.cs) didn't use `Clean` at all.
- A help line drawn a moment after the cursor moved cut off the item's name, because every first line cut older speech. A line typing itself out in its own colour was taken for a new highlight each time it grew.
- New Game: the help line was put before the name, and the name came from the choice not under the cursor. That one is grey (666666) and the chosen one black (000000), so Normal Game and Cheat Mode were swapped.
- The 3D sound is off at every start (on purpose, since 0.3.3). Without it there is no beacon, and the only hint was said once.

**Changed:**
- **GameText.cs:** the typed length is counted as the game counts it, and `Clean` removes exactly the tags the game's parser knows, so any other "<" or ">" is kept and ruby text keeps its word. A help line that follows an item's name is queued behind it. Two cursor moves in one pump say only the newest. A growing line isn't a highlight. An item's name comes before its help line, except for Yes and No. New Game's mode is named from its help line's key (title_newgame_h004 goes with title_newgame_004), not from colours, and both are said together.
- **Focus.cs (new): what the cursor is on is read from the game's own menu objects.** Every rule that worked it out from colour, brightness, how often a name is drawn, or where it is drawn has been removed, with the code that read text colours and positions. Each menu's update function is hooked, the cursor, count and row are read from the menu object after it has run, and a line is spoken only when they change, in one call: "name, value. help. 2 of 6". Out of range means silence and a "Focus: not spoken" line in the log.
  - Title and Terminal Disc: Yes/No box, Options list and pages. Title only: main menu, volume menu, New Game, option values, Control Settings rows.
  - Volumes 1 to 4: the list window behind 28 screens (items, equipment, shops, trades, quests, books and more), party (name, job and status), main menu and Chaos Gate wheels, Game Options, save and load questions, save files, Skill Trigger, whose items, who an item is used on.
  - Volumes 1 to 4, not list windows, so each has its own hook: the turning lists (Memora, Arena teams) and plain ones, the Skills screen, Tactics (whose tactics, not only which), and the amount when buying, selling or giving, with the digit being changed.
  - Volume 1: Equipment, Customize, equipment training and Status say whose page it is when L or R turns to another member. Status is then read whole, also the lines both members share.
- **Dialogue.cs (new): conversations are read as events, not from the letters being drawn.** The game keeps a conversation as a table of pages (0x18 bytes: speaker, line, style) and tells its message manager which page to show. Those functions are hooked, so each page is one line, "Shino: Welcome back, Haseo.", with no wait for the text to stop growing.
  - Before, the drawn letters had to stand still for 0.4 s, and anything said in the last 10 seconds was dropped. A line repeated on purpose, a short answer or a speaker's name could be lost.
  - A button pressed since the last page cuts off the old line. A page that comes by itself waits its turn. A question's first answer waits for the question.
  - Volume 1: the help bar at the bottom of the menus is read from the function that sets it (0x45AC50), so an item's description comes with the item. Its button list is read once a minute at most.
- **Forum.cs:** the thread list's cursor is read from the forum itself (state +0xE2, cursor +0xE4, count +0xE6, in all four volumes). It replaces the "one new title" guess and adds "2 of 9".
- **Layout.cs (new): one table of offsets for each volume.** The volumes come from the same source, but globals moved, and so did fields inside objects, by 0x40 or more. World, TileNav, HitNav, Combat, Mail, Chaos, Objectives and Shots now take every number from this table. It is used only when the DLL's build stamp is the one the numbers were read from; after a game update these readers stay off, with a log line, instead of reading wrong fields. This is meant to bring object names, targets, the beacon, routes, battles, mail, the Chaos Gate, objectives and Avatar shots to Volumes 2 to 4.
  - The Tarvos shot in Volume 4 now uses the right function (the old pattern matched another one, ccDamageParts).
  - The Chaos Gate panel function takes one more value in Volume 4, and the objective check two more in Volumes 3 and 4. The hooks hand them on.
- **Navigator.cs, HitNav.cs:**
  - A warp clears the old target and the old area's walls. Before, the Chaos Gate picked in town stayed the target, and the beacon led to its town coordinates in the field.
  - Looking through the kinds no longer drops the target. An objective or a thought of Haseo's doesn't replace one the player picked. A pick ends when the player reaches it and walks 8 m on, or warps.
- **Program.cs:** the mod's thread wakes as soon as a cursor moves (after 60 ms, so the help line is in the same call) instead of up to 250 ms later.
- **GameText.cs:** the row logging from Change 76 is gone (it ran on every text drawn), and a Yes/No box drawn without answers (Adjust Display) isn't read as "Yes".
- **Menu.cs, Choice.cs:** the vertical menus' cursor up and down in Volumes 2 to 4, and choice windows in Volume 2.
- **PadNames:** Detect and the icon names are connected, as in the released 0.9.68.
- **Choice.cs:** choices go through the same cleaning.
- **After the first long play (Volume 1 to the Chaos Gate, Proton, 2026-12-25):**
  - Questions: menus build their Yes/No windows beforehand and draw them unseen, so "Yes" was said over the main menu. The window's own state (+0x320: 0 opening, 1 open, 2 closing, 3 closed; step function 0x58F020 in Volume 1) now decides, in all four volumes. The question and its first answer are one line: "Invite to the party? Yes, 1 of 2".
  - Saving: the save shop's message screen (0x617490 in Volume 1) is hooked in all volumes. Its Yes/No is read, its message comes whole from +0x16, and "being saved" messages are said only if they stay for 0.7 s. The rows' level and date are no longer read out while saving. In Volume 1 a file says its level, date, time played and place.
  - Area Words: the three wheels are read ("First word, Courageous, 1 of 5"), Volumes 1 to 3. The Area Word screen (CGAreaWord, 0x286320 in Volume 1) has its own copy of the code that Random, Bookmark and Warp Record use (0x287570, 0x28A950, 0x28C650), so each is hooked. The Area is described once all three words are chosen, not after one.
  - Order: a shopkeeper's question before the first item, a wheel menu's help with its item, the party's help once, button lists last. Passers-by never cut off other speech, and each line of theirs is said once a minute.
- **Program.cs, Navigator.cs:** the start line says how to switch the 3D sound on, and so does "beacon on" while it is off.
- **ModConfig.json:** the description lists the controls and where README.txt is.
- **HackGU.Accessibility.csproj:** version 0.9.68 (it called itself 1.0.0), and the library versions the released DLL uses.

**Tested outside the game:** it builds with 0 errors. 47 text checks and 153 menu and conversation checks on stand-in objects pass. Every pattern was checked against all six DLLs, and the table against all four volumes.

**Not tested in the game.** An early version of the New Game fix, which still trusted colours, was tried (Proton, 2026-12-25) and read the modes the wrong way round. A later build was then played in Volume 1 up to the Chaos Gate: New Game, the party, dialogue and saving were read from the real cursors, without errors, and the faults it showed are fixed here. Those last fixes haven't been played, and no part has been tried in Volumes 2 to 4.

**Still read from the text on screen:** pages with no cursor (Status, news, books, results), battle shouts, and messages that don't come from the conversation table. The words are the game's own, but the 0.4 s wait and the 10 second repeat filter still apply to them. Navigation still finds the place in Haseo's thoughts by the tag the script puts round its name.

**Still open:** the help bar and the "whose page" lines in Volumes 2 to 4; Avatar health in Volumes 2 to 4 (the field isn't found, so it stays silent); party state 3 (only logged); the values in the Terminal Disc's options.

### Added in 0.9.76: the deep Volume 1 pass (checked outside the game only)

**Why:** every Volume 1 screen was traced from its button test to a hooked function, and 0.9.74 was played by script in Mac Anu, at the Chaos Gate and in the first field.

**Fixed, seen in play:**
- A menu item could stay silent for the whole session ("Trade" in the talk menu). The game had asked for the word as if it were a text key and got nothing back, and the mod then used that nothing as the name.
- First-time lessons were read after the menu they lie on, in pieces and title last. They are read whole and first now, and the menu is said when the lesson is closed.
- The boxed prompt "Press Select." was silent, which left the player stuck at the map lesson.
- Quick taps of F3 to F11 were missed: the keys are looked at four times a second.
- Repeat (R2 + Triangle, F7) gave only the straight direction, which can lead into water. When the way there turns first, it adds the next stretch: "objective, 68 metres, south-east. First east, 12 metres."

**Added, Volume 1 (src/Pages.cs):** system messages, tutorial prompts, items received, battle results for every member with level ups, area results, the target's name and HP in percent, everyone's HP and SP by name in the status, record book pages, equipment details, questions on the PC's desktop.
**Added, all volumes:** the lists that scroll without a cursor (campaign counts, characters met, PK hunting, arena rankings, guild shop sales, record books 4 and 7), campaign record page 4, and the item when you come back to a menu from a page.
**Lists, Volume 1:** price, how many you hold, cleared quests, the kind of equipment slot and "empty", the ability slot in Customize, who a skill is used on, the storage page in equipment training, and which side is chosen in storage.
**Removed:** the "plain lists" hook: its function empties the list, so it never had anything to say. The false "Third word" when Bookmark or Warp Record opens.

### Changed in 0.9.77 to 0.9.79: what playing it showed

Played by script in Volume 1 from a save in Mac Anu: Chaos Gate, words, field, first fight, chest, main menu, Save Shop (nothing saved).

- The first item of a menu wasn't said after a lesson over it: the lesson's window was still taken for open after its memory was used again, and between two lessons in a row the waiting line was dropped.
- Lessons were read twice, as "Title: text" and "Title. text".
- "LV 50" and "LV 271" in the main menu were members' HP, not levels. No longer said.
- Labels of hidden windows aren't read any more: "Item, Equipment, Ability", "Acquired Item" while loading, "Awakening" on opening the Memoir.
- Quick taps of F3 to F11 work: Proton doesn't report "pressed since the last look", so a small thread looks every 15 ms.
- A beaten enemy isn't announced with "0 percent".
- Towns: when every way was marked unreachable, the route became a straight line through the walls until the player left the town. The marks are now forgotten and the way is searched again.

### Added in 0.9.80: the title's load screen (checked outside the game only)

"Continue from a saved game" read headings ("No.", "Level", "Date") and "No Data" instead of the file under the cursor. It is a screen of
the title's own, not the volumes' save menu. Its page, cursor and files are now read: "File 1, First Cry, level 1, 12/25/26, played 2
minutes, 1 of 16". The screen that loads a save of the volume before is built the same way and is read too.
