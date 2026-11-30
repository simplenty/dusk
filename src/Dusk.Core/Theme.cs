using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Dusk.Core;

/// <summary>
/// Windows light / dark theme. Verified on Windows 11 26H2: the two Personalize
/// values plus an "ImmersiveColorSet" broadcast repaint taskbar and Start within
/// a second, no explorer restart needed.
/// </summary>
public static class Theme
{
    private const string PersonalizeKey =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private const uint WmSettingChange = 0x001A;
    private const uint WmThemeChanged = 0x031A;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);
    private const uint SmtoAbortIfHung = 0x0002;

    public static void SetLight(bool light)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey))
        {
            var value = light ? 1 : 0;
            key.SetValue("AppsUseLightTheme", value, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", value, RegistryValueKind.DWord);
        }

        // Never block the caller on a broadcast; a hung shell window can eat seconds.
        _ = Task.Run(Broadcast);
    }

    public static bool IsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    public static void Broadcast()
    {
        SendMessageTimeout(HwndBroadcast, WmSettingChange, IntPtr.Zero, "ImmersiveColorSet",
            SmtoAbortIfHung, 800, out _);
        SendMessageTimeout(HwndBroadcast, WmThemeChanged, IntPtr.Zero, null,
            SmtoAbortIfHung, 800, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam,
        string? lParam, uint flags, uint timeout, out IntPtr result);
}
