// dot hack No Sight 0.9.68: button names for the controller plugged in. Sony's vendor ID 054C means
// PlayStation names (Cross, Circle, R2); anything else means Xbox names (A, B, RT). Read from the Windows
// raw input device list at start. Used on the mod's own lines and on the game's button icons it reads out.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FF7.Accessibility.Shared;

namespace HackGU.Accessibility;

internal static class PadNames
{
    public static bool Xbox { get; private set; }

    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RID_DEVICE_INFO_HID { public uint cbSize; public uint dwType; public uint dwVendorId; public uint dwProductId; public uint dwVersionNumber; public ushort usUsagePage; public ushort usUsage; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[]? list, ref uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputDeviceInfoW(IntPtr dev, uint cmd, ref RID_DEVICE_INFO_HID data, ref uint size);

    public static void Detect()
    {
        try
        {
            uint n = 0, sz = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            GetRawInputDeviceList(null, ref n, sz);
            var list = new RAWINPUTDEVICELIST[n];
            if (n > 0) GetRawInputDeviceList(list, ref n, sz);
            bool sony = false, ms = false;
            foreach (var d in list)
            {
                if (d.dwType != 2) continue;   // HID
                var info = new RID_DEVICE_INFO_HID { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO_HID>() };
                uint isz = info.cbSize;
                if (GetRawInputDeviceInfoW(d.hDevice, 0x2000000b, ref info, ref isz) == uint.MaxValue) continue;
                if (info.usUsagePage != 1 || (info.usUsage != 4 && info.usUsage != 5)) continue;
                if (info.dwVendorId == 0x054C) sony = true;
                if (info.dwVendorId == 0x045E) ms = true;
            }
            Xbox = !sony;
            Logger.Info("Mod", $"controller: {(sony ? "PlayStation" : "Xbox")} names (Sony {(sony ? "yes" : "no")}, Microsoft {(ms ? "yes" : "no")})");
        }
        catch (Exception e) { Logger.Info("Mod", "controller check failed: " + e.Message); }
    }

    private static readonly (string ps, string xb)[] Map =
    {
        ("Cross", "A"), ("Circle", "B"), ("Square", "X"), ("Triangle", "Y"), ("Select", "View"), ("Start", "Menu"),
        ("L1", "LB"), ("R1", "RB"), ("L2", "LT"), ("R2", "RT"), ("L3", "left stick click"), ("R3", "right stick click"),
    };

    // PlayStation button words turned into Xbox ones when an Xbox controller is in use.
    public static string B(string s)
    {
        if (!Xbox || string.IsNullOrEmpty(s)) return s;
        foreach (var (ps, xb) in Map) s = Regex.Replace(s, $@"\b{ps}\b", xb);
        return s;
    }
}
