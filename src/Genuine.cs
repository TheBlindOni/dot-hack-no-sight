// .hack//N.S.: the mod runs only on the Steam copy of the game (TheBlindOni, 0.9.66, with Amethyst's approach).
// A pirated copy swaps steam_api64.dll for a Steam emulator and leaves its settings files beside it.
// Checked once at start:
//  - steam_api64.dll beside hackGU.exe exists and carries a valid Windows signature from Valve;
//  - none of the common Steam emulator or crack files are in the game folder.
// Under Wine or Proton the signature can't be checked the Windows way, so there only Valve's name in the
// file's signature block and the crack files are checked.
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static class Genuine
{
    private static readonly string[] CrackFiles =
    {
        "steam_emu.ini", "steam_api.ini", "steam_api64.ini", "SmartSteamEmu.ini", "ColdClientLoader.ini", "CODEX.ini",
        "cpy.ini", "3DMGAME.ini", "ALI213.ini", "OnlineFix.ini", "OnlineFix64.dll", "steam_api64_o.dll", "steam_api_o.dll",
        "steamclient_loader.exe", "steamclient_loader_x64.exe", "valve.ini", "local_save.txt", "Goldberg SteamEmu Saves",
    };
    private static readonly string[] CrackDirs = { "steam_settings", "SmartSteamEmu", "Goldberg" };

    public static bool Check(out string why)
    {
        why = "";
        try
        {
            string dir = Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
            foreach (var f in CrackFiles) if (File.Exists(Path.Combine(dir, f))) { why = $"{f} found"; return false; }
            foreach (var d in CrackDirs) if (Directory.Exists(Path.Combine(dir, d))) { why = $"{d} folder found"; return false; }
            string api = Path.Combine(dir, "steam_api64.dll");
            if (!File.Exists(api)) { why = "steam_api64.dll missing"; return false; }
            if (!ValveNamed(api)) { why = "steam_api64.dll is not signed by Valve"; return false; }
            if (OnWine()) { why = "Wine: signature not verified, Valve's name present"; return true; }
            if (!Verified(api)) { why = "steam_api64.dll signature is not valid"; return false; }
            why = "steam_api64.dll signed by Valve";
            return true;
        }
        catch (Exception e) { why = "check failed: " + e.Message; return true; }   // never lock out on our own error
    }

    private static bool ValveNamed(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            var c = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return c.Subject.Contains("Valve", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetModuleHandleA(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr mod, string name);
    private static bool OnWine() { var n = GetModuleHandleA("ntdll.dll"); return n != IntPtr.Zero && GetProcAddress(n, "wine_get_version") != IntPtr.Zero; }

    // WinVerifyTrust, offline (no revocation lookup), no dialogs.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice; public uint fdwRevocationChecks;
        public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference;
        public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);
    private static bool Verified(string path)
    {
        var fi = new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = path };
        IntPtr pfi = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(fi, pfi, false);
            var td = new TrustData { cbStruct = (uint)Marshal.SizeOf<TrustData>(), dwUIChoice = 2, fdwRevocationChecks = 0, dwUnionChoice = 1, pFile = pfi, dwStateAction = 0, dwProvFlags = 0x10 | 0x1000 };
            var g = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            int r = WinVerifyTrust(new IntPtr(-1), ref g, ref td);
            if (r != 0) Logger.Info("Mod", $"Steam check: WinVerifyTrust 0x{r:X8}");
            // Only a broken or missing signature counts: the file was changed after Valve signed it. Chain or
            // expiry trouble on an old signature is the computer, not piracy.
            return !(r == unchecked((int)0x80096010) || r == unchecked((int)0x800B0100) || r == unchecked((int)0x800B0003));
        }
        finally { Marshal.DestroyStructure<FileInfo>(pfi); Marshal.FreeHGlobal(pfi); }
    }
}
