using Dusk.Core;
using Xunit;

namespace Dusk.Core.Tests;

public sealed class PhaseEngineTests
{
    [Fact]
    public void FixedTimeMovesSpringForwardGapToFirstValidTime()
    {
        var settings = FixedTime("Eastern Standard Time", 150, 1080);

        var before = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 3, 8, 6, 45, 0, TimeSpan.Zero));
        var after = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 3, 8, 7, 15, 0, TimeSpan.Zero));

        Assert.Equal("night", before.Phase);
        Assert.Equal("day", after.Phase);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), before.NextEventUtc);
    }

    [Fact]
    public void FixedTimeUsesDeterministicOffsetForAmbiguousFallBackTime()
    {
        var settings = FixedTime("Eastern Standard Time", 90, 1080);

        var firstOccurrence = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 11, 1, 5, 45, 0, TimeSpan.Zero));
        var secondOccurrence = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 11, 1, 6, 45, 0, TimeSpan.Zero));

        Assert.Equal("night", firstOccurrence.Phase);
        Assert.Equal("day", secondOccurrence.Phase);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero), firstOccurrence.NextEventUtc);
    }

    [Theory]
    [InlineData(6, 21, "day")]
    [InlineData(12, 21, "night")]
    public void PolarDayAndNightAreHandledWithoutSolarEvents(int month, int day, string expected)
    {
        var settings = new Settings
        {
            ScheduleMode = ScheduleMode.Coordinates,
            Latitude = 80,
            Longitude = 0,
            TimeZoneId = "UTC"
        };

        var result = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, month, day, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(expected, result.Phase);
        Assert.NotNull(result.NextEventUtc);
    }

    [Fact]
    public void MissingSystemLocationKeepsFallbackAndSchedulesRetry()
    {
        var settings = new Settings { ScheduleMode = ScheduleMode.SystemLocation };
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

        var result = PhaseEngine.Evaluate(settings, now, "day");

        Assert.Equal("day", result.Phase);
        Assert.Equal(now.AddMinutes(5), result.NextEventUtc);
    }

    [Fact]
    public void InvalidSettingsAreSanitizedBeforeEvaluation()
    {
        var settings = new Settings
        {
            ScheduleMode = (ScheduleMode)999,
            Latitude = double.NaN,
            Longitude = double.PositiveInfinity,
            FixedSunriseMinutes = -10,
            FixedSunsetMinutes = 9999,
            SlideshowIntervalMinutes = int.MaxValue,
            Pinned = "invalid"
        };

        var safe = settings.Sanitized();
        var result = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(ScheduleMode.FixedTime, safe.ScheduleMode);
        Assert.Equal(0, safe.Latitude);
        Assert.Equal(0, safe.Longitude);
        Assert.Equal(0, safe.FixedSunriseMinutes);
        Assert.Equal(1439, safe.FixedSunsetMinutes);
        Assert.Equal(10080, safe.SlideshowIntervalMinutes);
        Assert.Equal("night", safe.Pinned);
        Assert.Equal("day", result.Phase);
    }

    [Fact]
    public void NextEventIsTheNextFixedTransition()
    {
        var settings = FixedTime("UTC", 360, 1080);

        var morning = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 5, 1, 5, 0, 0, TimeSpan.Zero));
        var midday = PhaseEngine.Evaluate(settings,
            new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateTimeOffset(2026, 5, 1, 6, 0, 0, TimeSpan.Zero), morning.NextEventUtc);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 18, 0, 0, TimeSpan.Zero), midday.NextEventUtc);
    }

    private static Settings FixedTime(string timeZoneId, int sunriseMinutes, int sunsetMinutes) => new()
    {
        ScheduleMode = ScheduleMode.FixedTime,
        TimeZoneId = timeZoneId,
        FixedSunriseMinutes = sunriseMinutes,
        FixedSunsetMinutes = sunsetMinutes
    };
}
