using Dusk.Core;
using Xunit;

namespace Dusk.Core.Tests;

public sealed class WallpaperTests
{
    [Fact]
    public void FindImageAcceptsSupportedExtensionsCaseInsensitively()
    {
        var directory = Path.Combine(Path.GetTempPath(), "dusk-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var expected = Path.Combine(directory, "sample.PNG");
            File.WriteAllText(expected, "test");
            File.WriteAllText(Path.Combine(directory, "notes.txt"), "ignored");

            Assert.True(Wallpaper.HasImages(directory));
            Assert.Equal(expected, Wallpaper.FindImage(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EmptyOrMissingFolderHasNoImages()
    {
        var directory = Path.Combine(Path.GetTempPath(), "dusk-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.False(Wallpaper.HasImages(directory));
            Assert.Null(Wallpaper.FindImage(directory));
            Assert.False(Wallpaper.HasImages(directory + "-missing"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
