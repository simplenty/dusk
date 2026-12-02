using System.Runtime.InteropServices.WindowsRuntime;
using Dusk.Core;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Dusk.App;

/// <summary>Converts a Dusk cursor bitmap into a WinUI image.</summary>
internal static class CursorPreview
{
    public static ImageSource? Load(CursorStyle style, int size)
    {
        if (Cursors.RenderPreview(style, size) is not { } bitmap)
            return null;

        var preview = new WriteableBitmap(bitmap.Width, bitmap.Height);
        using (var stream = preview.PixelBuffer.AsStream())
            stream.Write(bitmap.Bgra, 0, bitmap.Bgra.Length);

        preview.Invalidate();
        return preview;
    }
}
