// .hack//N.S.: audio probe. Logs how the game's CRI ADX2 sound reaches XAudio2 2.7, changing nothing.
// Goal: learn the speaker setup the game asks for, the voices it creates, and how it feeds them,
// so the game's own mix can later be put through Steam Audio.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using FF7.Accessibility.Shared;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HackGU.Accessibility;

internal static unsafe class AudioProbe
{
    private static readonly Guid ClsidXAudio2 = new("5a508685-a254-4fba-9b82-9a24b00306af");
    private static readonly Guid ClsidXAudio2Debug = new("db05ea35-0329-4d4b-a53a-6dead03d3852");
    private static readonly List<object> Keep = new();
    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, VoiceInfo> Voices = new();
    private static bool _engineHooked, _voiceHooked;
    private static long _lastReport;

    private sealed class VoiceInfo { public string Format = ""; public long Buffers, Bytes; public uint LastBytes; }

    [Function(CallingConventions.Microsoft)] public delegate int DetailsFn(IntPtr self, uint index, IntPtr details);
    [Function(CallingConventions.Microsoft)] public delegate int MasterFn(IntPtr self, IntPtr pp, uint channels, uint rate, uint flags, uint device, IntPtr effects);
    [Function(CallingConventions.Microsoft)] public delegate int SourceFn(IntPtr self, IntPtr pp, IntPtr fmt, uint flags, float maxRatio, IntPtr cb, IntPtr sends, IntPtr effects);
    [Function(CallingConventions.Microsoft)] public delegate int SubmitFn(IntPtr voice, IntPtr buffer, IntPtr wma);
    [Function(CallingConventions.Microsoft)] public delegate int MatrixFn(IntPtr voice, IntPtr dest, uint srcCh, uint dstCh, IntPtr matrix, uint op);
    [Function(CallingConventions.Microsoft)] private delegate void VoiceDetailsFn(IntPtr voice, IntPtr details);
    private static IntPtr _setMatrix;
    // The game's one 6-channel mix voice, and where it sends.
    private static volatile IntPtr _gameVoice, _gameDest, _masterVoice;
    private static volatile bool _route;
    public static bool Routed => _route && SurroundHrtf.Ready;
    private static uint _outCh = 2;

    private static IHook<DetailsFn>? _details;
    private static IHook<MasterFn>? _master;
    private static IHook<SourceFn>? _source;


    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint coinit);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, out IntPtr ppv);
    [Function(CallingConventions.Microsoft)] private delegate int InitFn(IntPtr self, uint flags, uint processor);
    [Function(CallingConventions.Microsoft)] private delegate uint ReleaseFn(IntPtr self);
    [Function(CallingConventions.Microsoft)] private delegate void DestroyFn(IntPtr voice);

    // Version 0.0.8 hooked CoCreateInstance and the game hung at start. Instead, the mod makes its own
    // short-lived XAudio2 2.7 engine on its own thread, only to find the engine and voice code shared by
    // every XAudio2 2.7 object, hooks that code, and frees its engine again.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string name);

    // Start-up guard: the file is written before the audio hooks go in and removed once the game's own sound
    // engine has started through them. If it is still there at the next launch, that launch stalled, so this
    // launch leaves the game's sound alone and the game opens. The launch after that tries again.
    public static void Start()
    {
        if (Program.Hooks == null) return;
        // Keep xaudio2_7.dll loaded for the whole session. Freeing the mod's own short-lived engine could
        // otherwise unload it, leaving the hooks pointing at code that is gone.
        IntPtr pin = LoadLibraryW("xaudio2_7.dll");
        Logger.Info("Audio", pin == IntPtr.Zero ? "xaudio2_7.dll not found" : $"xaudio2_7.dll kept loaded at 0x{pin.ToInt64():X}");
        if (pin == IntPtr.Zero) return;
        var t = new Thread(() =>
        {
            try { Prepare(); } catch (Exception e) { Logger.Error("Audio", "probe start failed: " + e.Message); }
        }) { IsBackground = true, Name = "NoSight audio probe" };
        t.Start();
        t.Join(3000);
    }

    // Only finds the XAudio2 2.7 engine code: makes an engine object, reads its function table, frees it.
    // No device is opened and no voice is made. (0.0.9 to 0.2.1 also made a voice to inline-patch
    // SubmitSourceBuffer; patching that function while the game's audio thread runs it crashed the game.)
    private static void Prepare()
    {
        CoInitializeEx(IntPtr.Zero, 0); // multithreaded
        Guid clsid = ClsidXAudio2, iid = new("8bcf1f58-9fe7-4583-8ac6-e2adc465c8bb");
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1 /* in process */, ref iid, out IntPtr xa);
        if (hr < 0 || xa == IntPtr.Zero) { Logger.Info("Audio", $"could not make XAudio2 2.7 (0x{hr:X8}), is the DirectX June 2010 runtime missing?"); return; }
        HookEngine(xa);
        Marshal.GetDelegateForFunctionPointer<ReleaseFn>((*(IntPtr**)xa)[2])(xa);
        Logger.Info("Audio", "engine code found, waiting for the game's sound");
        Logger.Flush();
    }

    // The game's mix voice gets its own copy of the voice function table, with SubmitSourceBuffer (slot 21)
    // pointing at the mod. One pointer write on the game's own thread, right after it made the voice and
    // before it feeds it, so nothing is ever patched while running. Other voices are untouched.
    private static IntPtr _origSubmit, _swappedTable;
    private static void SwapVoiceTable(IntPtr voice)
    {
        IntPtr* vt = *(IntPtr**)voice;
        const int slots = 28; // IXAudio2SourceVoice in 2.7: 19 voice methods + 9 source methods
        IntPtr* copy = (IntPtr*)NativeMemory.Alloc(slots, (nuint)sizeof(IntPtr));
        for (int i = 0; i < slots; i++) copy[i] = vt[i];
        _origSubmit = vt[21];
        _setMatrix = vt[16];
        copy[21] = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, int>)&SubmitSwapped;
        *(IntPtr**)voice = copy;
        _swappedTable = (IntPtr)copy;
        Logger.Info("Audio", $"game mix voice 0x{voice.ToInt64():X} now feeds through the mod");
    }

    [UnmanagedCallersOnly]
    private static int SubmitSwapped(IntPtr voice, IntPtr buffer, IntPtr wma)
    {
        try
        {
            uint bytes = buffer == IntPtr.Zero ? 0 : *(uint*)(buffer + 4); // XAUDIO2_BUFFER.AudioBytes
            if (_route && voice == _gameVoice && bytes > 0 && bytes % 24 == 0)
                SurroundHrtf.Process(*(float**)(buffer + 8), (int)(bytes / 24)); // pAudioData, 6 floats per frame
            lock (Gate)
            {
                if (Voices.TryGetValue(voice, out var v)) { v.Buffers++; v.Bytes += bytes; v.LastBytes = bytes; }
            }
        }
        catch { }
        return ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, int>)_origSubmit)(voice, buffer, wma);
    }

    private static uint InputChannels(IntPtr voice)
    {
        uint* d = stackalloc uint[4];
        Marshal.GetDelegateForFunctionPointer<VoiceDetailsFn>((*(IntPtr**)voice)[0])(voice, (IntPtr)d); // GetVoiceDetails
        return d[1];
    }

    // The game made its 6-channel float mix voice. At this point (the game's own thread, inside its
    // CreateSourceVoice) the mod only notes the voice and where it plays to; nothing is changed.
    // The 3D audio is switched on later, by F9, from the mod's own thread (see Enable).
    private static volatile IntPtr _pendingVoice, _pendingDest;
    private static long _pendingSince;
    public static bool WantOn;          // the player switched the 3D audio on (F9); re-attach after part changes
    public static bool Active => _route;
    private static void TakeGameVoice(IntPtr voice, IntPtr fmt, IntPtr sends)
    {
        byte* f = (byte*)fmt;
        ushort ch = *(ushort*)(f + 2), bits = *(ushort*)(f + 14), tag = *(ushort*)f; uint rate = *(uint*)(f + 4);
        if (ch != 6 || bits != 32 || rate != 48000 || (tag != 3 && tag != 0xFFFE)) return;
        // Where it plays to: the mastering voice the game made just before it. (0.3.3 read the sends list
        // with the wrong layout and got 0x65004D002E007300, part of a text, which crashed F9 at step 1.)
        IntPtr dest = _masterVoice;
        _route = false; _gameVoice = IntPtr.Zero;   // a new part made a new engine; the old voice is gone
        _pendingVoice = voice; _pendingDest = dest; _pendingSince = Environment.TickCount64;
        Logger.Info("Surround", $"game mix voice 0x{voice.ToInt64():X} noted, plays to 0x{dest.ToInt64():X}; R2 + Start in game switches the 3D audio on");
        Logger.Flush();
    }

    // Switches the 3D audio on, from the mod's watch thread. Each step is logged and written out at once,
    // so if anything crashes the log shows which step it was.
    public static string Enable()
    {
        IntPtr voice = _pendingVoice, dest = _pendingDest;
        if (voice == IntPtr.Zero) return "the game's sound is not found yet";
        if (dest == IntPtr.Zero) return "the game's sound output is not found";
        Logger.Info("Surround", "step 1: reading the output's channel count"); Logger.Flush();
        uint outCh = InputChannels(dest);
        Logger.Info("Surround", $"output has {outCh} channels"); Logger.Flush();
        if (outCh < 2 || outCh > 8) return "unexpected sound output";
        _outCh = outCh;
        Logger.Info("Surround", "step 2: starting Steam Audio"); Logger.Flush();
        if (!SurroundHrtf.Setup(800)) return "Steam Audio did not start";
        Logger.Flush();
        Logger.Info("Surround", "step 3: attaching to the game's sound"); Logger.Flush();
        lock (Gate) { if (!Voices.ContainsKey(voice)) Voices[voice] = new VoiceInfo { Format = "game mix" }; }
        if (*(IntPtr*)voice != _swappedTable) SwapVoiceTable(voice);
        _gameVoice = voice; _gameDest = dest;
        Logger.Info("Surround", "step 4: routing to the ears"); Logger.Flush();
        _route = true;
        SetRoute();
        Logger.Flush();
        return "";
    }

    // Called from the watch thread: after a part change, re-attach 3 seconds after the new sound appears.
    public static void Keep3D()
    {
        if (!WantOn || _route || _pendingVoice == IntPtr.Zero) return;
        if (Environment.TickCount64 - _pendingSince < 3000) return;
        string r = Enable();
        Logger.Info("Surround", r.Length == 0 ? "3D audio re-attached after a part change" : "re-attach failed: " + r);
    }

    // Channel 1 to the left ear, channel 2 to the right. Even if the game sets its own routing later, the
    // other four channels are silent after Steam Audio, so only the binaural pair is heard.
    private static void SetRoute()
    {
        var set = Marshal.GetDelegateForFunctionPointer<MatrixFn>(_setMatrix);
        // Level matrix is [output channel * 6 + input channel]: input 0 to output 0 (left), input 1 to output 1 (right).
        var route = new float[6 * _outCh];
        route[0] = 1; route[6 + 1] = 1;
        fixed (float* r = route) { int hr = set(_gameVoice, _gameDest, 6, _outCh, (IntPtr)r, 0); Logger.Info("Surround", $"binaural pair routed to the first 2 of {_outCh} output channels, result 0x{hr:X8}"); }
    }

    private static void HookEngine(IntPtr obj)
    {
        lock (Gate)
        {
            if (_engineHooked) return; // all XAudio2 2.7 objects share one vtable
            _engineHooked = true;
            IntPtr* vt = *(IntPtr**)obj;
            DetailsFn d1 = Details; MasterFn d2 = Master; SourceFn d3 = Source; Keep.Add(d1); Keep.Add(d2); Keep.Add(d3);
            _details = Program.Hooks!.CreateHook(d1, vt[4].ToInt64()).Activate();  // GetDeviceDetails
            _source = Program.Hooks.CreateHook(d3, vt[8].ToInt64()).Activate();    // CreateSourceVoice
            _master = Program.Hooks.CreateHook(d2, vt[10].ToInt64()).Activate();   // CreateMasteringVoice
            Logger.Info("Audio", "XAudio2 engine methods hooked");
        }
    }

    private static int Details(IntPtr self, uint index, IntPtr details)
    {
        int hr = _details!.OriginalFunction(self, index, details);
        try
        {
            if (hr >= 0)
            {
                // XAUDIO2_DEVICE_DETAILS: DeviceID wchar[256], DisplayName wchar[256], Role (4 bytes), WAVEFORMATEXTENSIBLE
                string name = new string((char*)(details + 512));
                byte* fmt = (byte*)(details + 1024 + 4);
                Logger.Info("Audio", $"device {index} \"{name}\" role {*(int*)(details + 1024)}: {Describe(fmt)}");
            }
        }
        catch { }
        return hr;
    }

    private static int Master(IntPtr self, IntPtr pp, uint channels, uint rate, uint flags, uint device, IntPtr effects)
    {
        // The game asks for the device's own channel count. On a 7.1 headset driver, or with Windows Sonic or
        // Dolby Atmos for headphones on, that is 8, and Steam Audio's headphone output would then be mixed
        // again as speakers. Asking for 2 gives Steam Audio a plain stereo output to the ears.
        // (Not changed: forcing 2 might make CRI mix in stereo too. Instead the binaural pair is routed to the
        // first two channels of whatever the output has, see TakeGameVoice.)
        int hr = _master!.OriginalFunction(self, pp, channels, rate, flags, device, effects);
        if (hr >= 0 && pp != IntPtr.Zero) _masterVoice = *(IntPtr*)pp;
        Logger.Info("Audio", $"mastering voice asked for {channels} channels (0 = device default), {rate} Hz, device {device}, result 0x{hr:X8}");
        return hr;
    }

    private static int Source(IntPtr self, IntPtr pp, IntPtr fmt, uint flags, float maxRatio, IntPtr cb, IntPtr sends, IntPtr effects)
    {
        int hr = _source!.OriginalFunction(self, pp, fmt, flags, maxRatio, cb, sends, effects);
        try
        {
            string f = fmt == IntPtr.Zero ? "no format" : Describe((byte*)fmt);
            IntPtr voice = hr >= 0 && pp != IntPtr.Zero ? *(IntPtr*)pp : IntPtr.Zero;
            Logger.Info("Audio", $"source voice 0x{voice.ToInt64():X}: {f}, flags 0x{flags:X}, sends {(sends == IntPtr.Zero ? "default" : "custom")}, result 0x{hr:X8}");
            if (voice != IntPtr.Zero)
            {
                lock (Gate)
                {
                    Voices[voice] = new VoiceInfo { Format = f };
                }
                if (fmt != IntPtr.Zero) TakeGameVoice(voice, fmt, sends);
            }
        }
        catch (Exception e) { Logger.Error("Audio", "source log failed: " + e.Message); }
        return hr;
    }

    // Called from the watch thread: every 10 s, logs which voices were fed and how much.
    public static void Report()
    {
        long now = Environment.TickCount64;
        if (now - _lastReport < 10000) return;
        _lastReport = now;
        if (_route) Logger.Info("Surround", SurroundHrtf.Stats() + (SurroundHrtf.Enabled ? "" : " (Steam Audio switched off)"));
        lock (Gate)
        {
            foreach (var kv in Voices)
            {
                var v = kv.Value;
                if (v.Buffers == 0) continue;
                Logger.Info("Audio", $"voice 0x{kv.Key.ToInt64():X} ({v.Format}): {v.Buffers} buffers, {v.Bytes} bytes in 10 s, last buffer {v.LastBytes} bytes");
                v.Buffers = 0; v.Bytes = 0;
            }
        }
    }

    private static string Describe(byte* f)
    {
        ushort tag = *(ushort*)f, ch = *(ushort*)(f + 2), bits = *(ushort*)(f + 14), cb = *(ushort*)(f + 16);
        uint rate = *(uint*)(f + 4);
        string s = $"{ch} ch, {rate} Hz, {bits} bit, tag 0x{tag:X}";
        if (tag == 0xFFFE && cb >= 22)
        {
            uint mask = *(uint*)(f + 20);
            Guid sub = *(Guid*)(f + 24);
            s += $", speaker mask 0x{mask:X}, {(sub == new Guid("00000003-0000-0010-8000-00aa00389b71") ? "float" : sub == new Guid("00000001-0000-0010-8000-00aa00389b71") ? "PCM" : sub.ToString())}";
        }
        return s;
    }
}
