// .hack//N.S., the .hack//G.U. Last Recode accessibility mod (NoSight), a Reloaded-II mod.
// Built on Amethyst's FF7 accessibility shared library (speech through Prism, Steam Audio 3D sound, navigation).
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace HackGU.Accessibility;

public class Program : IMod
{
    internal static IReloadedHooks? Hooks;
    internal static string ModDirectory = "";
    private Thread? _watch;
    private volatile bool _run;

    public Action? Disposing { get; set; }

    public void StartEx(IModLoaderV1 loaderApi, IModConfigV1 modConfig)
    {
        var loader = (IModLoader)loaderApi;
        ModDirectory = loader.GetDirectoryForModId(modConfig.ModId);
        // Keep the last three launches' logs: a crash must not erase the evidence of what led to it.
        string log = Path.Combine(ModDirectory, modConfig.ModId + ".log");
        try
        {
            string l1 = Path.Combine(ModDirectory, modConfig.ModId + ".1.log"), l2 = Path.Combine(ModDirectory, modConfig.ModId + ".2.log");
            if (File.Exists(l1)) File.Copy(l1, l2, true);
            if (File.Exists(log)) File.Copy(log, l1, true);
        }
        catch { }
        Logger.Start(log, true);
        Logger.Info("Mod", $"{modConfig.ModName} {modConfig.ModVersion} starting in {Environment.ProcessPath}");
        Speech.Start(ModDirectory);
        PadNames.Detect();   // before the first line that names a button
        // Steam copies only (0.9.66): a pirated copy gets one spoken line and nothing else.
        if (!Genuine.Check(out string gwhy))
        {
            Logger.Info("Mod", $"not the Steam copy of the game ({gwhy}): the mod stays off");
            Say("Silly Jack Sparrow, pirates cannot use this mod. dot hack No Sight couldn't confirm this is the Steam copy of .hack//G.U. Last Recode, so it won't start. It only works with the game bought on Steam.");
            new Thread(() => { for (int i = 0; i < 480 && !Held.IsEmpty; i++) { FlushHeld(); Thread.Sleep(250); } }) { IsBackground = true }.Start();
            return;
        }
        Logger.Info("Mod", $"Steam copy confirmed ({gwhy})");
        Describe.Load();
        if (loader.GetController<IReloadedHooks>() is { } weak && weak.TryGetTarget(out var hooks))
            Hooks = hooks;
        Logger.Info("Mod", "Hooks " + (Hooks != null ? "available" : "NOT available"));
        PartLoader.Start();
        Movies.Install();
        AudioProbe.Start();
        // The build's own version, said at start, so a game started before an update is caught at once.
        var v = typeof(Program).Assembly.GetName().Version;
        string ver = v == null ? modConfig.ModVersion : $"{v.Major}.{v.Minor}.{v.Build}";
        Logger.Info("Mod", $"build {ver}");
        // The 3D audio is never started at launch, and without it there is no beacon and no other mod sound: say how.
        Say($"dot hack No Sight {ver} loaded. Mod sounds provided by Amethyst. " + PadNames.B("For the beacon and 3D sound, hold R2 and press Start."));
        _run = true;
        _watch = new Thread(WatchModules) { IsBackground = true, Name = "NoSight module watch" };
        _watch.Start();
    }

    // The launcher (hackGU.exe) loads one game DLL at a time: the title menu, a volume, or the Terminal Disc.
    private static readonly (string File, string Name)[] Parts =
    {
        ("hackGU_title.dll", "title menu"),
        ("hackGU_vol1.dll", "Volume 1, Rebirth"),
        ("hackGU_vol2.dll", "Volume 2, Reminisce"),
        ("hackGU_vol3.dll", "Volume 3, Redemption"),
        ("hackGU_vol4.dll", "Volume 4, Reconnection"),
        ("hackGU_terminal.dll", "Terminal Disc"),
    };

    private void WatchModules()
    {
        var loaded = new IntPtr[Parts.Length];
        while (_run)
        {
            for (int i = 0; i < Parts.Length; i++)
            {
                IntPtr h = GetModuleHandleW(Parts[i].File);
                if (h != loaded[i])
                {
                    IntPtr loaded_prev = loaded[i];
                    loaded[i] = h;
                    if (h != IntPtr.Zero)
                    {
                        Logger.Info("Game", $"{Parts[i].File} loaded at 0x{h.ToInt64():X}");
                        Say(Parts[i].Name);
                        GameModule.Loaded(Parts[i].File, h);
                    }
                    else
                    {
                        Logger.Info("Game", $"{Parts[i].File} unloaded");
                        GameModule.Unloaded(Parts[i].File); PartLoader.Forget(loaded_prev);
                    }
                }
            }
            Focus.Settle();
            GameText.Pump();
            AudioProbe.Report();
            try { Navigator.Pump(GameInFront()); } catch (Exception e) { Logger.Error("Nav", e.ToString()); }
            // F9: the first press switches the 3D audio on (it is never started automatically at launch);
            // after that F9 switches Steam Audio off and on, to compare with plain stereo.
            bool f9 = (GetAsyncKeyState(0x78) & 0x8000) != 0;
            if (f9 && !_f9 && GameInFront()) ToggleAudio();
            _f9 = f9;
            AudioProbe.Keep3D();
            FlushHeld();
            Focus.Rest(250);   // or until a cursor moves
        }
    }

    // Speech is held until the game window has been in front for 1.5 seconds.
    // NVDA announces a newly focused window and that cuts off anything spoken just before.
    private static readonly System.Collections.Concurrent.ConcurrentQueue<(string Text, bool Cut)> Held = new();
    private static long _frontSince;
    private static bool _wasFront;
    internal static void Say(string text, bool interrupt = false)
    {
        // A description being read is never cut off: an interruption while it lasts is queued behind it instead.
        // But a button just pressed (Confirm to move on, the d-pad in a menu) cuts it: the player chose to.
        long now = Environment.TickCount64;
        if (now < Choice.MuteSkipUntil && (text == "Skip?" || text == "Yes" || text == "No")) return;   // the game's own Skip? (Choice.cs)
        if (interrupt && now < Describe.BusyUntil)
        {
            if (now - Pad.PressedAt < 1500) Describe.BusyUntil = 0; else interrupt = false;
        }
        Held.Enqueue((text, interrupt));
    }
    private static void FlushHeld()
    {
        bool front = GameInFront();
        if (front != _wasFront) { _wasFront = front; _frontSince = Environment.TickCount64; Logger.Info("Window", front ? "game in front" : "game not in front"); }
        if (!front || Environment.TickCount64 - _frontSince < 1500) return;
        while (Held.TryDequeue(out var t)) Speech.Speak(t.Text, t.Cut);
    }
    private static bool GameInFront()
    {
        IntPtr w = GetForegroundWindow();
        if (w == IntPtr.Zero) return false;
        GetWindowThreadProcessId(w, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private static bool _f9;

    // F9 or Back + Start: the first press switches the 3D audio on (it is never started automatically at launch);
    // after that it switches Steam Audio off and on, to compare with plain stereo.
    internal static void ToggleAudio()
    {
        if (!AudioProbe.Active)
        {
            Logger.Info("Surround", "switching the 3D audio on");
            string r = AudioProbe.Enable();
            AudioProbe.WantOn = r.Length == 0;
            SurroundHrtf.Enabled = true;
            Logger.Info("Surround", r.Length == 0 ? "3D audio on" : "3D audio not started: " + r);
            Say(r.Length == 0 ? "3D audio on" : "3D audio not started, " + r, true);
        }
        else
        {
            SurroundHrtf.Enabled = !SurroundHrtf.Enabled;
            Logger.Info("Surround", SurroundHrtf.Enabled ? "Steam Audio on" : "Steam Audio off");
            Say(SurroundHrtf.Enabled ? "Steam Audio on" : "Steam Audio off", true);
        }
    }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    public void Suspend() => Speech.Silence();
    public void Resume() { }
    public void Unload()
    {
        _run = false;
        Speech.Shutdown();
        Logger.Stop();
    }
    public bool CanUnload() => false;
    public bool CanSuspend() => true;
}

// Where game-part specific work starts (text hooks, world reading). Filled in by later stages.
internal static class GameModule
{
    public static void Loaded(string file, IntPtr baseAddress) { PartLoader.Prepare(file, baseAddress); }
    public static void Unloaded(string file) { World.Unloaded(file); }
}
