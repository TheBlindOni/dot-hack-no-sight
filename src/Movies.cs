// .hack//N.S.: knows when a movie starts. The game's movies are CRI .usm files (cmn\movie\LOGO_H.usm, the start-up
// logo; cmn\movie\vol1\ev\MM10510.usm, a story movie; ...), opened with CreateFileW as they begin. Watching that
// call gives each movie's name the moment it starts, before its first subtitle, so its description (Describe.cs,
// "movie<TAB>MM10510<TAB>text") is read first and never over the dialogue.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static class Movies
{
    [Function(CallingConventions.Microsoft)]
    public delegate IntPtr CreateFileWFn(IntPtr name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
    private static IHook<CreateFileWFn>? _hook, _hookA;
    private static CreateFileWFn? _detour, _detourA;
    public static readonly ConcurrentQueue<string> Started = new();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

    public static void Install()
    {
        if (Program.Hooks == null) return;
        try
        {
            IntPtr kb = GetModuleHandleW("KernelBase.dll");
            if (kb == IntPtr.Zero) kb = GetModuleHandleW("kernel32.dll");
            IntPtr f = GetProcAddress(kb, "CreateFileW");
            if (f == IntPtr.Zero) { Logger.Info("Movie", "CreateFileW not found"); return; }
            _detour = (name, access, share, sec, disp, flags, template) =>
            {
                try
                {
                    if (name != IntPtr.Zero)
                    {
                        string s = Marshal.PtrToStringUni(name) ?? "";
                        if (s.EndsWith(".usm", StringComparison.OrdinalIgnoreCase)) Started.Enqueue(Path.GetFileNameWithoutExtension(s));
                    }
                }
                catch { }
                return _hook!.OriginalFunction(name, access, share, sec, disp, flags, template);
            };
            _hook = Program.Hooks.CreateHook(_detour, f.ToInt64()).Activate();
            // 0.9.0 watched only CreateFileW and never saw a movie start: CRI opens them with CreateFileA.
            IntPtr fa = GetProcAddress(kb, "CreateFileA");
            if (fa != IntPtr.Zero)
            {
                _detourA = (name, access, share, sec, disp, flags, template) =>
                {
                    try
                    {
                        if (name != IntPtr.Zero)
                        {
                            string s = Marshal.PtrToStringAnsi(name) ?? "";
                            if (s.EndsWith(".usm", StringComparison.OrdinalIgnoreCase)) Started.Enqueue(Path.GetFileNameWithoutExtension(s));
                        }
                    }
                    catch { }
                    return _hookA!.OriginalFunction(name, access, share, sec, disp, flags, template);
                };
                _hookA = Program.Hooks.CreateHook(_detourA, fa.ToInt64()).Activate();
            }
            Logger.Info("Movie", "watching movie files");
        }
        catch (Exception e) { Logger.Error("Movie", "hook failed: " + e.Message); }
    }
}
