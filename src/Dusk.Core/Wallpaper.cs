using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Dusk.Core;

/// <summary>
/// Desktop wallpaper via IDesktopWallpaper (slideshow mode) with a single-picture
/// fallback. Verified on Windows 11 26H2 (build 26300): SetSlideshow keeps
/// BackgroundType = 2 and cross-fades smoothly; AdvanceSlideshow returns E_NOTIMPL,
/// so it is declared but never called.
/// </summary>
public static class Wallpaper
{
    public const int PositionFill = 4;      // DESKTOP_WALLPAPER_POSITION
    public const int OptionShuffle = 1;     // DESKTOP_SLIDESHOW_OPTIONS

    private const string WallpapersKey =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";
    private const string DesktopKey = @"Control Panel\Desktop";
    private const uint SpiSetDesktopWallpaper = 0x0014;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;

    private static IDesktopWallpaper Create() => (IDesktopWallpaper)new DesktopWallpaperClass();

    /// <summary>Points the Windows slideshow at <paramref name="folder"/>.</summary>
    public static void SetSlideshow(string folder, bool shuffle, int intervalMs)
    {
        if (!HasImages(folder))
            throw new InvalidOperationException($"no images in {folder}");

        var wallpaper = Create();
        IShellItemArray? items = null;
        try
        {
            items = FolderArray(folder);
            wallpaper.SetSlideshow(items);
            wallpaper.SetPosition(PositionFill);
            wallpaper.SetSlideshowOptions(shuffle ? OptionShuffle : 0, (uint)Math.Max(60000, intervalMs));
            wallpaper.Enable(true);
        }
        finally
        {
            ReleaseComObject(items);
            ReleaseComObject(wallpaper);
        }
    }

    /// <summary>Single picture, all monitors. Used when slideshow setup fails.</summary>
    public static void SetPicture(string imagePath)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(DesktopKey))
        {
            key.SetValue("WallpaperStyle", "10", RegistryValueKind.String); // fill
            key.SetValue("TileWallpaper", "0", RegistryValueKind.String);
        }

        if (!SystemParametersInfo(SpiSetDesktopWallpaper, 0, imagePath,
                SpifUpdateIniFile | SpifSendChange))
        {
            throw new InvalidOperationException("SystemParametersInfo failed: " + Marshal.GetLastWin32Error());
        }
    }

    /// <summary>
    /// Freezes the currently displayed image on each monitor and removes Dusk's
    /// slideshow configuration without disabling the desktop background. Returns
    /// false when the current slideshow is not owned by Dusk.
    /// </summary>
    public static bool FreezeCurrent()
    {
        var wallpaper = Create();
        try
        {
            wallpaper.GetMonitorDevicePathCount(out var count);
            var current = new List<(string Monitor, string Image)>();
            for (uint i = 0; i < count; i++)
            {
                var monitor = wallpaper.GetMonitorDevicePathAt(i);
                var image = wallpaper.GetWallpaper(monitor);
                if (!string.IsNullOrWhiteSpace(image))
                    current.Add((monitor, image));
            }

            wallpaper.GetStatus(out var currentStatus);
            var currentSlideshowIsDusk = (currentStatus & 0x02) != 0 &&
                                         current.Count > 0 &&
                                         current.All(item => IsDuskWallpaper(item.Image));
            if (!IsDuskSlideshowConfigured() && !currentSlideshowIsDusk)
                return false;

            foreach (var (monitor, image) in current)
                wallpaper.SetWallpaper(monitor, image);

            using (var key = Registry.CurrentUser.CreateSubKey(WallpapersKey))
            {
                key.DeleteValue("SlideshowDirectoryPath1", throwOnMissingValue: false);
                key.DeleteValue("SlideshowSourceDirectoriesSet", throwOnMissingValue: false);
                key.SetValue("BackgroundType", 0, RegistryValueKind.DWord);
            }

            if (!SystemParametersInfo(SpiSetDesktopWallpaper, 0, null,
                    SpifUpdateIniFile | SpifSendChange))
            {
                throw new InvalidOperationException(
                    "Wallpaper refresh failed: " + Marshal.GetLastWin32Error());
            }

            // Verify that cleanup stopped the slideshow but kept the desktop enabled.
            for (var attempt = 0; attempt < 10; attempt++)
            {
                wallpaper.GetStatus(out var status);
                const int DssEnabled = 0x01;
                const int DssSlideshow = 0x02;
                if ((status & DssEnabled) != 0 && (status & DssSlideshow) == 0)
                    return true;
                Thread.Sleep(100);
            }

            throw new InvalidOperationException("Could not verify static wallpaper after Dusk cleanup.");
        }
        finally
        {
            ReleaseComObject(wallpaper);
        }
    }

    private static bool IsDuskSlideshowConfigured()
    {
        using var key = Registry.CurrentUser.OpenSubKey(WallpapersKey);
        var blob = key?.GetValue("SlideshowDirectoryPath1") as string;
        return !string.IsNullOrWhiteSpace(blob) &&
               blob.Contains(Paths.WallpapersRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDuskWallpaper(string image)
    {
        try
        {
            var root = Paths.WallpapersRoot.TrimEnd(Path.DirectorySeparatorChar) +
                       Path.DirectorySeparatorChar;
            return Path.GetFullPath(image).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool HasImages(string folder) => FindImage(folder) is not null;

    public static string? FindImage(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).FirstOrDefault(file =>
                ImageExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            : null;

    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp" };

    private static IShellItemArray FolderArray(string folder)
    {
        object? item = null;
        try
        {
            var iidItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"); // IShellItem
            SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iidItem, out item);

            var iidArray = new Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"); // IShellItemArray
            SHCreateShellItemArrayFromShellItem(item, ref iidArray, out var array);
            return (IShellItemArray)array;
        }
        finally
        {
            ReleaseComObject(item);
        }
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is null || !Marshal.IsComObject(value)) return;
        try { Marshal.FinalReleaseComObject(value); } catch { }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindCtx,
        ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object shellItem);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateShellItemArrayFromShellItem(
        [MarshalAs(UnmanagedType.Interface)] object item,
        ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object array);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param,
        string? value, uint winIni);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray { }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId,
                          [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper(
                          [MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out Rect rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int position);
        void GetPosition(out int position);
        void SetSlideshow([MarshalAs(UnmanagedType.Interface)] IShellItemArray items);
        void GetSlideshow([MarshalAs(UnmanagedType.Interface)] out IntPtr items);
        void SetSlideshowOptions(int options, uint tick);
        void GetSlideshowOptions(out int options, out uint tick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, int direction);
        void GetStatus(out int state);
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }
}
