# dot hack No Sight (.hack//N.S.)

A No Sight mod for **.hack//G.U. Last Recode** (Steam, Windows), by TheBlindOni.
It's for blind players who find their way by spatial sound. It gives screen reader speech, Steam Audio 3D sound, a beacon and a pathfinder.
Volume 1 can be played from start to finish. Volumes 2 to 4 aren't done yet.

It's built on **Amethyst's FF7 accessibility shared library**: speech through Prism, Steam Audio 3D sound and navigation. The mod sounds are Amethyst's too, used with his blessing.

The player guide is [mod/README.txt](mod/README.txt), written in the style of an in-game forum post. Players get the mod through the TheBlindOni accessible-mods catalog, not from this repo.

## What's here

| Folder | What it is |
|---|---|
| `src/` | The mod's C# code (a Reloaded-II mod, `HackGU.Accessibility.dll`). |
| `mod/` | Files that ship next to the DLL: the guide, `ModConfig.json`, audio descriptions, speaker names, and recorded **Trails**, **Landmarks** and **Warps** that the pathfinder uses. |
| `manager/` | The install and uninstall scripts and the manifest for the mod manager. |
| `tools/ghidra/` | Small Ghidra scripts used to read the game's code. |
| `CHANGELOG.md` | Every change, with why, how and the result of each test. Start here to see how things were found. |

## What's NOT here, on purpose

- **Game files and dumps.** No game code, scripts, text dumps or area dumps. The mod reads all of these from the running game.
- **Other people's binaries:** `FF7.Accessibility.Shared.dll` (Amethyst), Steam Audio (`phonon.dll`), Prism (`prism.dll`), the sound files, and the Reloaded-II runtime. They all come with the released mod.

## Building

1. Install the .NET 9 SDK (x64).
2. Copy `FF7.Accessibility.Shared.dll` from an installed copy of the released mod (`Reloaded-II\Mods\HackGU.Accessibility\`) into a `lib\` folder here.
3. Run `dotnet build -c Release`.
4. Copy `HackGU.Accessibility.dll` over the one in the installed mod folder.

`HackGU.Accessibility.csproj` was rebuilt for this repo from what the code uses, and **hasn't been built from here yet**. If a Reloaded package version is off, the build error will say which one.

## How it works (short version)

- `Program.cs` starts everything. `PartLoader.cs` puts the hooks in as the game loads each of its parts (title, volumes, terminal), on the game's own thread.
- `GameText.cs` hooks the game's text lookup and its text drawing. Menus, dialogue, mail and forums are read from here.
- `World.cs` reads what's in the area. `Navigator.cs` runs the target list and the beacon.
- `TileNav.cs`, `HitNav.cs`, `Pathing.cs` and `Trails.cs` are the pathfinders: dungeon tiles, collision, the town network, and trails from earlier walks.
- `Combat.cs` handles the battle sounds and health warnings. `Pad.cs` reads the controller; holding **R2** turns the buttons into the mod's.
- `Genuine.cs` is the Steam-only check.

## Rules this mod keeps

- It's controller only. No keyboard commands are listed for players.
- It uses sounds for indicators rather than extra speech.
- It never plays the game for you. The one exception is a keyboard-only debug autopilot (Ctrl+Shift+F12, in `Navigator.cs`), used to test routes. It isn't a player feature.
- It never swaps a target you picked for a different one.

Help is welcome. Open an issue or a pull request.
