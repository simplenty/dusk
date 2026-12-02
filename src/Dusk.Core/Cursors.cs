using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Dusk.Core;

/// <summary>The pointer styles offered by Dusk.</summary>
public enum CursorStyle
{
    White,
    Black
}

/// <summary>A rendered pointer image in top-down BGRA order.</summary>
public readonly record struct CursorBitmap(int Width, int Height, byte[] Bgra);

/// <summary>A Windows mouse cursor scheme as stored by the Mouse control panel.</summary>
public sealed record CursorScheme(string Name, string ArrowPath, IReadOnlyList<string> Paths);

/// <summary>
/// Reads Windows cursor schemes and generates the Dusk pointer styles at
/// the requested size. Windows exposes no public API for cursor color or size
/// changes, so Dusk writes standard .cur files, updates the cursor registry,
/// and calls SetSystemCursor for an immediate refresh.
/// </summary>
public static class Cursors
{
    private const string CursorsKey = @"Control Panel\Cursors";
    private const string UserSchemesKey = @"Control Panel\Cursors\Schemes";
    private const string SystemSchemesKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\Cursors\Schemes";

    private const uint SpiSetCursors = 0x0057;
    private const uint SpifSendChange = 0x02;

    private const uint ImageCursor = 2;
    private const uint LoadFromFile = 0x10;

    private static readonly (string ValueName, int Index, uint OcrId)[] Roles =
    [
        ("Arrow", 0, 32512),
        ("Help", 1, 32651),
        ("AppStarting", 2, 32650),
        ("Wait", 3, 32514),
        ("Crosshair", 4, 32515),
        ("IBeam", 5, 32513),
        ("NWPen", 6, 32631),
        ("No", 7, 32648),
        ("SizeNS", 8, 32645),
        ("SizeWE", 9, 32644),
        ("SizeNWSE", 10, 32642),
        ("SizeNESW", 11, 32643),
        ("SizeAll", 12, 32646),
        ("UpArrow", 13, 32516),
        ("Hand", 14, 32649),
        ("Pin", 15, 32671),
        ("Person", 16, 32672)
    ];

    /// <summary>Maps the Windows pointer size (1-15) to its base pixel size.</summary>
    public static int BaseSizeFor(int size) => 32 + (Math.Clamp(size, 1, 15) - 1) * 16;

    /// <summary>Renders one style at a preview size without changing the cursor.</summary>
    public static CursorBitmap? RenderPreview(CursorStyle style, int size)
    {
        size = Math.Clamp(size, 16, 256);
        var scheme = ResolveBaseScheme(style);
        if (scheme.Paths.Count == 0 || string.IsNullOrWhiteSpace(scheme.Paths[0]))
            return null;

        using var bitmap = LoadStyledBitmap(scheme.Paths[0], size);
        return bitmap is null ? null : ToCursorBitmap(bitmap);
    }

    /// <summary>Generates and applies one style at the requested Windows pointer size.</summary>
    public static void ApplyStyle(CursorStyle style, int size)
    {
        size = BaseSizeFor(size);
        var scheme = ResolveBaseScheme(style);
        var directory = Path.Combine(Paths.Root, "Cursors", $"{style}_{size}");
        Directory.CreateDirectory(directory);

        using var key = Registry.CurrentUser.CreateSubKey(CursorsKey, writable: true)
            ?? throw new InvalidOperationException("无法打开鼠标指针设置。");

        key.SetValue(null, $"Dusk {style}", RegistryValueKind.String);
        key.SetValue("Scheme Source", 2, RegistryValueKind.DWord);
        key.SetValue("CursorBaseSize", size, RegistryValueKind.DWord);

        var applied = new List<(uint OcrId, string Path)>();
        foreach (var (valueName, index, ocrId) in Roles)
        {
            var source = index < scheme.Paths.Count ? scheme.Paths[index] : string.Empty;
            if (string.IsNullOrWhiteSpace(source))
            {
                key.DeleteValue(valueName, throwOnMissingValue: false);
                continue;
            }

            var generated = Path.Combine(directory, valueName + ".cur");
            try
            {
                if (!File.Exists(generated) ||
                    File.GetLastWriteTimeUtc(source) > File.GetLastWriteTimeUtc(generated))
                {
                    WriteCursorFile(source, generated, size);
                }

                key.SetValue(valueName, generated, RegistryValueKind.String);
                applied.Add((ocrId, generated));
            }
            catch (Exception ex)
            {
                Log.Warn($"cursor generation failed for {valueName}: {ex.Message}");
                key.SetValue(valueName, source, RegistryValueKind.String);
                applied.Add((ocrId, source));
            }
        }

        foreach (var (ocrId, cursorPath) in applied)
            SetSystemCursorFromFile(cursorPath, ocrId);

        if (!SystemParametersInfo(SpiSetCursors, 0, IntPtr.Zero, SpifSendChange))
            Log.Warn($"cursor refresh failed: {Marshal.GetLastWin32Error()}");

        Log.Info($"cursor style -> {style} ({size}px)");
    }

    internal static CursorScheme? ParseScheme(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value)) return null;

        var parts = value.Split(',');
        var paths = new string[Roles.Length];
        for (var i = 0; i < paths.Length && i < parts.Length; i++)
        {
            var path = parts[i].Trim().Trim('"');
            if (path.StartsWith('@')) continue;
            paths[i] = Environment.ExpandEnvironmentVariables(path);
        }

        if (paths.All(string.IsNullOrWhiteSpace)) return null;
        return new CursorScheme(name.Trim(), paths[0], paths);
    }

    private static CursorScheme ResolveBaseScheme(CursorStyle style)
    {
        var name = style == CursorStyle.Black ? "Windows Black" : "Windows Aero";
        return TryResolveScheme(name) ?? ReadCurrentScheme()
            ?? throw new InvalidOperationException("未找到可用的 Windows 鼠标指针方案。");
    }

    private static CursorScheme? TryResolveScheme(string name)
    {
        try
        {
            return GetSchemes().FirstOrDefault(scheme =>
                string.Equals(scheme.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Log.Warn($"cursor scheme lookup failed: {ex.Message}");
            return null;
        }
    }

    private static CursorScheme? ReadCurrentScheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(CursorsKey);
            if (key is null) return null;

            var paths = new string[Roles.Length];
            for (var i = 0; i < Roles.Length; i++)
                paths[i] = key.GetValue(Roles[i].ValueName) as string ?? string.Empty;

            return paths.All(string.IsNullOrWhiteSpace)
                ? null
                : new CursorScheme("Current", paths[0], paths);
        }
        catch (Exception ex)
        {
            Log.Warn($"current cursor scheme read failed: {ex.Message}");
            return null;
        }
    }

    private static IReadOnlyList<CursorScheme> GetSchemes()
    {
        var schemes = new Dictionary<string, CursorScheme>(StringComparer.OrdinalIgnoreCase);
        ReadSchemes(Registry.LocalMachine, SystemSchemesKey, schemes);
        ReadSchemes(Registry.CurrentUser, UserSchemesKey, schemes);
        return schemes.Values.ToArray();
    }

    private static void ReadSchemes(RegistryKey root, string keyName,
        IDictionary<string, CursorScheme> destination)
    {
        try
        {
            using var key = root.OpenSubKey(keyName);
            if (key is null) return;

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('(')) continue;
                if (destination.ContainsKey(name)) continue;

                if (key.GetValue(name) is string value &&
                    ParseScheme(name, value) is { } scheme)
                {
                    destination[name] = scheme;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"cursor scheme enumeration failed ({keyName}): {ex.Message}");
        }
    }

    private static Bitmap? LoadStyledBitmap(string path, int size)
    {
        var iconHandle = LoadImage(IntPtr.Zero, path, ImageCursor, size, size, LoadFromFile);
        if (iconHandle == IntPtr.Zero) return null;

        try
        {
            using var icon = Icon.FromHandle(iconHandle);
            return icon.ToBitmap();
        }
        finally
        {
            DestroyIcon(iconHandle);
        }
    }

    private static void WriteCursorFile(string source, string destination, int size)
    {
        var iconHandle = LoadImage(IntPtr.Zero, source, ImageCursor, size, size, LoadFromFile);
        if (iconHandle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法加载指针：{source}");

        try
        {
            var info = new ICONINFO();
            var hasInfo = GetIconInfo(iconHandle, ref info);
            try
            {
                using var icon = Icon.FromHandle(iconHandle);
                using var bitmap = icon.ToBitmap();

                var hotspotX = hasInfo ? info.xHotspot : 0;
                var hotspotY = hasInfo ? info.yHotspot : 0;
                WriteCur(bitmap, destination, hotspotX, hotspotY);
            }
            finally
            {
                if (hasInfo)
                {
                    if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
                    if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
                }
            }
        }
        finally
        {
            DestroyIcon(iconHandle);
        }
    }

    private static void WriteCur(Bitmap bitmap, string path, int hotspotX, int hotspotY)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var stride = ((width + 31) / 32) * 4;
        var xor = new byte[width * height * 4];
        var and = new byte[stride * height];

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                var targetRow = height - 1 - y;
                Buffer.BlockCopy(row, 0, xor, targetRow * row.Length, row.Length);

                for (var x = 0; x < width; x++)
                {
                    if (row[x * 4 + 3] < 8)
                        and[targetRow * stride + x / 8] |= (byte)(1 << (7 - (x % 8)));
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        var xorSize = xor.Length;
        var imageSize = 40 + xorSize + and.Length;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0);
        writer.Write((ushort)2);
        writer.Write((ushort)1);

        writer.Write((byte)(width == 256 ? 0 : width));
        writer.Write((byte)(height == 256 ? 0 : height));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)Math.Clamp(hotspotX, 0, width - 1));
        writer.Write((ushort)Math.Clamp(hotspotY, 0, height - 1));
        writer.Write(imageSize);
        writer.Write(22);

        writer.Write(40);
        writer.Write(width);
        writer.Write(height * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(xorSize + and.Length);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(xor);
        writer.Write(and);
    }

    private static CursorBitmap ToCursorBitmap(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixels = new byte[width * height * 4];

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rowBytes = width * 4;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride),
                    pixels, y * rowBytes, rowBytes);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return new CursorBitmap(width, height, pixels);
    }

    private static void SetSystemCursorFromFile(string path, uint ocrId)
    {
        var handle = LoadCursorFromFile(path);
        if (handle == IntPtr.Zero)
        {
            Log.Warn($"SetSystemCursor load failed for {path}: {Marshal.GetLastWin32Error()}");
            return;
        }

        if (!SetSystemCursor(handle, ocrId))
        {
            Log.Warn($"SetSystemCursor failed for {path}: {Marshal.GetLastWin32Error()}");
            DestroyCursor(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string name,
        uint type, int width, int height, uint load);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetIconInfo(IntPtr icon, ref ICONINFO info);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam,
        IntPtr pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadCursorFromFile(string fileName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetSystemCursor(IntPtr cursor, uint id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyCursor(IntPtr cursor);
}
