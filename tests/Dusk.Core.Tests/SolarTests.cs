using Dusk.Core;
using Xunit;

namespace Dusk.Core.Tests;

public sealed class SolarTests
{
    [Fact]
    public void MidLatitudeSummerSunrisePrecedesSunset()
    {
        var solar = Solar.Compute(new DateOnly(2026, 6, 21), 45, 90);

        Assert.False(solar.PolarDay);
        Assert.False(solar.PolarNight);
        Assert.NotNull(solar.SunriseUtc);
        Assert.NotNull(solar.SunsetUtc);
        Assert.True(solar.SunriseUtc < solar.SunsetUtc);
        Assert.Equal(TimeSpan.Zero, solar.SunriseUtc!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, solar.SunsetUtc!.Value.Offset);
    }
}
