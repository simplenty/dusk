using Dusk.Core;
using Xunit;

namespace Dusk.Core.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void DefaultsDoNotEnableAutomaticDesktopChangesOrHardCodeACity()
    {
        var settings = new Settings();

        Assert.False(settings.AutoSwitchEnabled);
        Assert.Equal(ScheduleMode.FixedTime, settings.ScheduleMode);
        Assert.Equal(0, settings.Latitude);
        Assert.Equal(0, settings.Longitude);
    }

    [Fact]
    public void InvalidSystemLocationIsDiscarded()
    {
        var settings = new Settings
        {
            SystemLatitude = double.NaN,
            SystemLongitude = 200,
            SystemLocationUpdatedUtc = DateTimeOffset.UtcNow
        };

        Assert.False(settings.HasSystemLocation);

        var safe = settings.Sanitized();
        Assert.Null(safe.SystemLatitude);
        Assert.Null(safe.SystemLongitude);
        Assert.Null(safe.SystemLocationUpdatedUtc);
    }

    [Fact]
    public void SanitizedReturnsACopyAndClampsScheduleValues()
    {
        var settings = new Settings
        {
            SunriseOffsetMinutes = int.MaxValue,
            SunsetOffsetMinutes = int.MinValue,
            SlideshowIntervalMinutes = 0
        };

        var safe = settings.Sanitized();

        Assert.NotSame(settings, safe);
        Assert.Equal(720, safe.SunriseOffsetMinutes);
        Assert.Equal(-720, safe.SunsetOffsetMinutes);
        Assert.Equal(1, safe.SlideshowIntervalMinutes);
        Assert.Equal(int.MaxValue, settings.SunriseOffsetMinutes);
        Assert.Equal(0, settings.SlideshowIntervalMinutes);
    }
}
