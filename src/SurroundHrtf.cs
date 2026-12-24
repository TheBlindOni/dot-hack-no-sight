// .hack//N.S.: puts the game's own 5.1 mix through Steam Audio virtual surround (HRTF) for headphones.
// The game's CRI ADX2 mixer already places every sound around the listener in 5.1 and hands XAudio2 one
// 6-channel float stream. Normally XAudio2 folds that to stereo and front/back is lost. Here each buffer
// is rendered through Steam Audio's virtual surround into binaural stereo, written into the first two
// channels, and the voice's output matrix sends only those two channels to the left and right ears.
// Uses the same phonon.dll (Steam Audio 4.8.1) that Amethyst ships, set up the same way as his library.
using System;
using System.IO;
using System.Runtime.InteropServices;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static unsafe class SurroundHrtf
{
    public const int Channels = 6;
    private static int _frame;
    private static IntPtr _context, _hrtf, _effect;
    private static float* _in, _out;          // planar buffers: 6 x frame in, 2 x frame out
    private static float** _inPtrs, _outPtrs;
    public static bool Ready { get; private set; }
    public static volatile bool Enabled = true;
    private static long _processed, _skipped;

    [StructLayout(LayoutKind.Sequential)] private struct ContextSettings { public uint version; public IntPtr log, alloc, free; public int simd, flags; }
    [StructLayout(LayoutKind.Sequential)] private struct AudioSettings { public int rate, frame; }
    [StructLayout(LayoutKind.Sequential)] private struct HrtfSettings { public int type; public IntPtr sofaFile, sofaData; public int sofaSize; public float volume; public int norm; }
    [StructLayout(LayoutKind.Sequential)] private struct SpeakerLayout { public int type; public int count; public IntPtr speakers; }
    [StructLayout(LayoutKind.Sequential)] private struct SurroundSettings { public SpeakerLayout layout; public IntPtr hrtf; }
    [StructLayout(LayoutKind.Sequential)] private struct SurroundParams { public IntPtr hrtf; }
    [StructLayout(LayoutKind.Sequential)] private struct AudioBuffer { public int channels, samples; public float** data; }

    private static delegate* unmanaged<ContextSettings*, IntPtr*, int> _contextCreate;
    private static delegate* unmanaged<IntPtr, AudioSettings*, HrtfSettings*, IntPtr*, int> _hrtfCreate;
    private static delegate* unmanaged<IntPtr, AudioSettings*, SurroundSettings*, IntPtr*, int> _surroundCreate;
    private static delegate* unmanaged<IntPtr, SurroundParams*, AudioBuffer*, AudioBuffer*, int> _surroundApply;
    private static delegate* unmanaged<IntPtr, void> _surroundReset;
    private static delegate* unmanaged<IntPtr, AudioSettings*, IntPtr*, IntPtr*, int> _binauralCreate;
    private static delegate* unmanaged<IntPtr, BinauralParams*, AudioBuffer*, AudioBuffer*, int> _binauralApply;
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct BinauralParams
    { [FieldOffset(0)] public float x; [FieldOffset(4)] public float y; [FieldOffset(8)] public float z; [FieldOffset(12)] public int interpolation; [FieldOffset(16)] public float blend; [FieldOffset(24)] public IntPtr hrtf; [FieldOffset(32)] public IntPtr peakDelays; }

    // Mod sounds (beacons, objects) mixed into the same stream after the game's mix, each through its own
    // Steam Audio binaural effect, so they sit in the same 3D space and level as the game's sounds.
    public sealed class Voice { public float[] Clip = Array.Empty<float>(); public int Pos; public float Gain = 1; public float X, Y, Z; public bool Spatial = true; public float Lp; }
    private const int Slots = 8;
    private static readonly Voice?[] Playing = new Voice?[Slots];
    private static readonly IntPtr[] Binaural = new IntPtr[Slots];
    private static float* _mono, _bin; private static float** _monoPtr, _binPtrs;
    private static readonly object VoiceGate = new();
    // Listener, in Steam Audio terms: its position and its forward and right on the ground, set by the navigator.
    public static volatile bool HaveListener;
    public static float LX, LY, LZ, FwdX, FwdZ, RightX, RightZ;

    public static bool Play(Voice v)
    {
        lock (VoiceGate)
        {
            for (int i = 0; i < Slots; i++) if (Playing[i] == null) { v.Pos = 0; Playing[i] = v; return true; }
        }
        return false;
    }

    // Set up for a given number of frames per buffer (the game sends 800, which is 1/60 s at 48 kHz).
    public static bool Setup(int frame)
    {
        if (Ready && frame == _frame) return true;
        try
        {
            string path = Path.Combine(Program.ModDirectory, "phonon.dll");
            IntPtr lib = NativeLibrary.Load(path);
            _contextCreate = (delegate* unmanaged<ContextSettings*, IntPtr*, int>)NativeLibrary.GetExport(lib, "iplContextCreate");
            _hrtfCreate = (delegate* unmanaged<IntPtr, AudioSettings*, HrtfSettings*, IntPtr*, int>)NativeLibrary.GetExport(lib, "iplHRTFCreate");
            _surroundCreate = (delegate* unmanaged<IntPtr, AudioSettings*, SurroundSettings*, IntPtr*, int>)NativeLibrary.GetExport(lib, "iplVirtualSurroundEffectCreate");
            _surroundApply = (delegate* unmanaged<IntPtr, SurroundParams*, AudioBuffer*, AudioBuffer*, int>)NativeLibrary.GetExport(lib, "iplVirtualSurroundEffectApply");
            _surroundReset = (delegate* unmanaged<IntPtr, void>)NativeLibrary.GetExport(lib, "iplVirtualSurroundEffectReset");
            _binauralCreate = (delegate* unmanaged<IntPtr, AudioSettings*, IntPtr*, IntPtr*, int>)NativeLibrary.GetExport(lib, "iplBinauralEffectCreate");
            _binauralApply = (delegate* unmanaged<IntPtr, BinauralParams*, AudioBuffer*, AudioBuffer*, int>)NativeLibrary.GetExport(lib, "iplBinauralEffectApply");

            if (_context == IntPtr.Zero)
            {
                var cs = new ContextSettings { version = 264193u /* 4.8.1, as Amethyst's library */, simd = 3 /* AVX2 */, flags = 0 };
                IntPtr c; int e = _contextCreate(&cs, &c);
                if (e != 0) { Logger.Info("Surround", $"iplContextCreate failed {e}"); return false; }
                _context = c;
            }
            var a = new AudioSettings { rate = 48000, frame = frame };
            var hs = new HrtfSettings { type = 0, volume = 1f, norm = 1 /* RMS, as Amethyst's library */ };
            IntPtr h; int err = _hrtfCreate(_context, &a, &hs, &h);
            if (err != 0) { Logger.Info("Surround", $"iplHRTFCreate failed {err}"); return false; }
            var ss = new SurroundSettings { layout = new SpeakerLayout { type = 3 /* 5.1 */ }, hrtf = h };
            IntPtr fx; err = _surroundCreate(_context, &a, &ss, &fx);
            if (err != 0) { Logger.Info("Surround", $"iplVirtualSurroundEffectCreate failed {err}"); return false; }
            _hrtf = h; _effect = fx; _frame = frame;
            IntPtr hs2 = h; // IPLBinauralEffectSettings is just the HRTF handle
            for (int i = 0; i < Slots; i++)
            {
                IntPtr be; err = _binauralCreate(_context, &a, &hs2, &be);
                if (err != 0) { Logger.Info("Surround", $"iplBinauralEffectCreate failed {err}"); return false; }
                Binaural[i] = be;
            }
            if (_mono != null) NativeMemory.Free(_mono);
            if (_bin != null) NativeMemory.Free(_bin);
            _mono = (float*)NativeMemory.AllocZeroed((nuint)frame, 4);
            _bin = (float*)NativeMemory.AllocZeroed((nuint)(2 * frame), 4);
            if (_monoPtr == null) _monoPtr = (float**)NativeMemory.Alloc(1, (nuint)sizeof(IntPtr));
            if (_binPtrs == null) _binPtrs = (float**)NativeMemory.Alloc(2, (nuint)sizeof(IntPtr));
            _monoPtr[0] = _mono; _binPtrs[0] = _bin; _binPtrs[1] = _bin + frame;
            if (_in != null) NativeMemory.Free(_in);
            if (_out != null) NativeMemory.Free(_out);
            _in = (float*)NativeMemory.AllocZeroed((nuint)(Channels * frame), 4);
            _out = (float*)NativeMemory.AllocZeroed((nuint)(2 * frame), 4);
            if (_inPtrs == null) _inPtrs = (float**)NativeMemory.Alloc(Channels, (nuint)sizeof(IntPtr));
            if (_outPtrs == null) _outPtrs = (float**)NativeMemory.Alloc(2, (nuint)sizeof(IntPtr));
            for (int c2 = 0; c2 < Channels; c2++) _inPtrs[c2] = _in + c2 * frame;
            _outPtrs[0] = _out; _outPtrs[1] = _out + frame;
            Ready = true;
            Logger.Info("Surround", $"Steam Audio virtual surround ready: 5.1 to headphones, {frame} frames per buffer");
            return true;
        }
        catch (Exception ex) { Logger.Error("Surround", "setup failed: " + ex.Message); Ready = false; return false; }
    }

    // Rewrites one interleaved 6-channel float buffer in place: channels 0 and 1 become the binaural
    // left and right, channels 2 to 5 become silent.
    public static void Process(float* data, int frames)
    {
        if (!Enabled)
        {
            FoldDown(data, frames);
            if (Ready && frames == _frame)
            {
                new Span<float>(_out, 2 * frames).Clear();
                MixVoices(frames);
                for (int i = 0; i < frames; i++) { data[i * Channels] += _out[i]; data[i * Channels + 1] += _out[frames + i]; }
            }
            return;
        }
        if (frames != _frame && !Setup(frames)) { FoldDown(data, frames); _skipped++; return; }
        for (int i = 0; i < frames; i++)
        {
            float* f = data + i * Channels;
            for (int c = 0; c < Channels; c++) _in[c * frames + i] = f[c];
        }
        var inBuf = new AudioBuffer { channels = Channels, samples = frames, data = _inPtrs };
        var outBuf = new AudioBuffer { channels = 2, samples = frames, data = _outPtrs };
        var p = new SurroundParams { hrtf = _hrtf };
        _surroundApply(_effect, &p, &inBuf, &outBuf);
        MixVoices(frames);
        for (int i = 0; i < frames; i++)
        {
            float* f = data + i * Channels;
            f[0] = _out[i]; f[1] = _out[frames + i];
            f[2] = 0; f[3] = 0; f[4] = 0; f[5] = 0;
        }
        _processed++;
    }

    private static void MixVoices(int frames)
    {
        for (int s = 0; s < Slots; s++)
        {
            Voice? v; lock (VoiceGate) v = Playing[s];
            if (v == null) continue;
            int n = Math.Min(frames, v.Clip.Length - v.Pos);
            for (int i = 0; i < frames; i++) _mono[i] = i < n ? v.Clip[v.Pos + i] * v.Gain : 0f;
            v.Pos += n;
            if (v.Spatial && HaveListener)
            {
                float dx = v.X - LX, dy = v.Y - LY, dz = v.Z - LZ;
                float fwd = dx * FwdX + dz * FwdZ, side = dx * RightX + dz * RightZ;
                float len = MathF.Sqrt(fwd * fwd + side * side + dy * dy);
                // The HRTF alone tells front from back only faintly (TheBlindOni, 0.9.3: "the beacon doesn't change").
                // So a sound behind is also muffled, more the further round it is, the way audio games mark it.
                float behind = len < 1e-4f ? 0f : Math.Clamp(-fwd / len, 0f, 1f);
                if (behind > 0.05f)
                {
                    float a = 1f - 0.85f * behind;      // one-pole low-pass: 1 is open, 0.15 heavily muffled
                    float lp = v.Lp;
                    for (int i = 0; i < frames; i++) { lp += a * (_mono[i] - lp); _mono[i] = lp * (1f + 0.3f * behind); }
                    v.Lp = lp;
                }
                var bp = new BinauralParams { interpolation = 1, blend = 1f, hrtf = _hrtf };
                if (len < 1e-4f) { bp.z = -1; } else { bp.x = side / len; bp.y = dy / len; bp.z = -fwd / len; }
                var inB = new AudioBuffer { channels = 1, samples = frames, data = _monoPtr };
                var outB = new AudioBuffer { channels = 2, samples = frames, data = _binPtrs };
                _binauralApply(Binaural[s], &bp, &inB, &outB);
                // And a little extra level difference between the ears, so left and right are unmistakable.
                float pan = len < 1e-4f ? 0f : side / len;           // -1 left .. +1 right
                float gl = 1f - 0.45f * Math.Max(0f, pan), gr = 1f - 0.45f * Math.Max(0f, -pan);
                for (int i = 0; i < frames; i++) { _out[i] += _bin[i] * gl; _out[frames + i] += _bin[frames + i] * gr; }
            }
            else
            {
                for (int i = 0; i < frames; i++) { _out[i] += _mono[i] * 0.7f; _out[frames + i] += _mono[i] * 0.7f; }
            }
            if (v.Pos >= v.Clip.Length) lock (VoiceGate) Playing[s] = null;
        }
    }

    public static float[] LoadWav(string path)
    {
        try
        {
            byte[] d = File.ReadAllBytes(path);
            int ch = 1, rate = 44100, bits = 16, i = 12; int dataAt = -1, dataLen = 0;
            while (i + 8 <= d.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(d, i, 4); int size = BitConverter.ToInt32(d, i + 4);
                if (id == "fmt ") { ch = BitConverter.ToInt16(d, i + 10); rate = BitConverter.ToInt32(d, i + 12); bits = BitConverter.ToInt16(d, i + 22); }
                if (id == "data") { dataAt = i + 8; dataLen = Math.Min(size, d.Length - dataAt); break; }
                i += 8 + size + (size & 1);
            }
            if (dataAt < 0 || bits != 16) return Array.Empty<float>();
            int frames = dataLen / (2 * ch);
            var src = new float[frames];
            for (int f = 0; f < frames; f++) { float sum = 0; for (int c = 0; c < ch; c++) sum += BitConverter.ToInt16(d, dataAt + 2 * (f * ch + c)) / 32768f; src[f] = sum / ch; }
            if (rate == 48000) return src;
            int outN = (int)((long)frames * 48000 / rate);
            var dst = new float[outN];
            for (int o = 0; o < outN; o++) { double t = (double)o * rate / 48000; int k = (int)t; float fr = (float)(t - k); dst[o] = k + 1 < frames ? src[k] * (1 - fr) + src[k + 1] * fr : src[Math.Min(k, frames - 1)]; }
            return dst;
        }
        catch (Exception e) { Logger.Error("Surround", "could not load " + path + ": " + e.Message); return Array.Empty<float>(); }
    }

    // Plain stereo fold-down (used when Steam Audio is off), so the two-channel routing still carries everything.
    // Same weights XAudio2 uses for 5.1 to stereo: centre and surrounds at 0.707, LFE left out.
    private static void FoldDown(float* data, int frames)
    {
        const float k = 0.7071f;
        for (int i = 0; i < frames; i++)
        {
            float* f = data + i * Channels;
            float l = f[0] + k * f[2] + k * f[4], r = f[1] + k * f[2] + k * f[5];
            f[0] = l * 0.5858f; f[1] = r * 0.5858f; // keeps peaks inside range, as XAudio2's own fold-down
            f[2] = 0; f[3] = 0; f[4] = 0; f[5] = 0;
        }
    }

    public static string Stats() { var s = $"{_processed} buffers through Steam Audio, {_skipped} folded down"; _processed = 0; _skipped = 0; return s; }
}
