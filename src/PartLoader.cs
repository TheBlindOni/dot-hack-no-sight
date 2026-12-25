// .hack//N.S.: installs hooks the moment the game loads one of its parts (title, volumes, terminal).
// Before 0.3.2 a background thread noticed a part about 250 ms after it loaded and then patched the
// part's text functions while the game was already running them, which crashed the game at random.
// Now the game's own import entries for LoadLibraryA and LoadLibraryExA (hackGU.exe imports both) point
// at the mod: the part is loaded, its hooks go in on the game's own thread, and only then does the game
// get the part back and start running it. Swapping an import entry is one pointer write, no code patched.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static unsafe class PartLoader
{
    private static IntPtr _origA, _origExA;
    private static readonly HashSet<long> Prepared = new();
    private static readonly object Gate = new();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern bool VirtualProtect(IntPtr addr, nuint size, uint prot, out uint old);

    public static void Start()
    {
        try
        {
            byte* exe = (byte*)GetModuleHandleW(null);
            int pe = *(int*)(exe + 0x3C);
            int impRva = *(int*)(exe + pe + 0x18 + 0x78); // optional header data directory 1 (imports)
            int swapped = 0;
            for (byte* d = exe + impRva; *(int*)(d + 12) != 0; d += 20)
            {
                string dll = Marshal.PtrToStringAnsi((IntPtr)(exe + *(int*)(d + 12))) ?? "";
                if (!dll.Equals("KERNEL32.dll", StringComparison.OrdinalIgnoreCase)) continue;
                long* names = (long*)(exe + *(int*)d), iat = (long*)(exe + *(int*)(d + 16));
                for (int i = 0; names[i] != 0; i++)
                {
                    if (names[i] < 0) continue; // by ordinal
                    string fn = Marshal.PtrToStringAnsi((IntPtr)(exe + (int)names[i] + 2)) ?? "";
                    if (fn == "LoadLibraryA") { _origA = (IntPtr)iat[i]; Swap(&iat[i], (IntPtr)(delegate* unmanaged<IntPtr, IntPtr>)&LoadA); swapped++; }
                    else if (fn == "LoadLibraryExA") { _origExA = (IntPtr)iat[i]; Swap(&iat[i], (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr>)&LoadExA); swapped++; }
                }
            }
            Logger.Info("Loader", $"watching the game's part loading through {swapped} import entries");
        }
        catch (Exception e) { Logger.Error("Loader", "could not watch part loading: " + e.Message); }
    }

    private static void Swap(long* slot, IntPtr to)
    {
        VirtualProtect((IntPtr)slot, 8, 0x04 /* read-write */, out uint old);
        *slot = to.ToInt64();
        VirtualProtect((IntPtr)slot, 8, old, out _);
    }

    [UnmanagedCallersOnly]
    private static IntPtr LoadA(IntPtr name)
    {
        IntPtr h = ((delegate* unmanaged<IntPtr, IntPtr>)_origA)(name);
        After(name, h);
        return h;
    }

    [UnmanagedCallersOnly]
    private static IntPtr LoadExA(IntPtr name, IntPtr file, uint flags)
    {
        IntPtr h = ((delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr>)_origExA)(name, file, flags);
        if ((flags & 0x62) == 0) After(name, h); // not when loaded only as data or resources
        return h;
    }

    private static void After(IntPtr name, IntPtr h)
    {
        try
        {
            if (h == IntPtr.Zero || name == IntPtr.Zero) return;
            string path = Marshal.PtrToStringAnsi(name) ?? "";
            string file = System.IO.Path.GetFileName(path);
            if (!file.StartsWith("hackGU_", StringComparison.OrdinalIgnoreCase)) return;
            Prepare(file, h);
        }
        catch (Exception e) { Logger.Error("Loader", "part hook failed: " + e.Message); }
    }

    // Installs a part's hooks once per load. Also called by the watch thread as a fallback.
    public static void Prepare(string file, IntPtr h)
    {
        lock (Gate)
        {
            if (!Prepared.Add(h.ToInt64())) return;
        }
        Logger.Info("Loader", $"{file} loaded at 0x{h.ToInt64():X}, hooking before it runs");
        GameText.Install(file, h);
        bool known = Layout.Choose(file, h);
        if (known) World.Install(file, h);
        Pad.Attach(file, h);
        Choice.Install(file, h);
        Menu.Install(file, h);
        Focus.Install(file, h);
        Pages.Install(file, h);
        Dialogue.Install(file, h);
        Forum.Install(file, h);
        HitNav.Install(file, h);
        Pathing.Install(file, h);
        if (!known) return;
        Mail.Install(file, h);
        Chaos.Install(file, h);
        Shots.Install(file, h);
        TileNav.Install(file, h);
        Combat.Install(file, h);
        Objectives.Install(file, h);
        Logger.Flush();
    }

    public static void Forget(IntPtr h) { lock (Gate) Prepared.Remove(h.ToInt64()); }
}
