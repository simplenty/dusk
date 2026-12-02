using System.Text.Json.Serialization;

namespace Dusk.Core;

public enum ScheduleMode
{
    SystemLocation,
    Coordinates,
    FixedTime
}

public sealed class Settings
{
    /// <summary>Optimistic-concurrency revision for cross-process settings updates.</summary>
    public int Revision { get; set; }

    /// <summary>Master switch: follow sunrise / sunset at all.</summary>
    public bool AutoSwitchEnabled { get; set; }

    /// <summary>When auto is on, switch the wallpaper folders too.</summary>
    public bool AutoApplyWallpaper { get; set; } = true;

    /// <summary>When auto is on, switch the Windows light / dark theme too.</summary>
    public bool AutoApplyTheme { get; set; } = true;

    /// <summary>When auto is on, switch the Windows mouse cursor style too.</summary>
    public bool AutoApplyCursor { get; set; }

    /// <summary>Pointer style used during the light phase.</summary>
    public CursorStyle LightCursorStyle { get; set; } = CursorStyle.White;

    /// <summary>Pointer style used during the dark phase.</summary>
    public CursorStyle DarkCursorStyle { get; set; } = CursorStyle.White;

    /// <summary>Windows pointer size, 1 (smallest) through 15 (largest).</summary>
    public int CursorSize { get; set; } = 1;

    /// <summary>How sunrise and sunset are determined.</summary>
    public ScheduleMode ScheduleMode { get; set; } = ScheduleMode.FixedTime;

    // Neutral defaults only. The user chooses a location before enabling automatic mode.
    public double Latitude { get; set; }
    public double Longitude { get; set; }

    /// <summary>Last known Windows location, used by the system-location mode.</summary>
    public double? SystemLatitude { get; set; }
    public double? SystemLongitude { get; set; }
    public DateTimeOffset? SystemLocationUpdatedUtc { get; set; }

    /// <summary>Minutes from local midnight for the fixed-time mode.</summary>
    public int FixedSunriseMinutes { get; set; } = 360;
    public int FixedSunsetMinutes { get; set; } = 1080;

    [JsonIgnore]
    public bool HasSystemLocation => SystemLatitude is { } latitude &&
                                     SystemLongitude is { } longitude &&
                                     IsValidCoordinate(latitude, 90) &&
                                     IsValidCoordinate(longitude, 180);

    /// <summary>Null = follow the system time zone.</summary>
    public string? TimeZoneId { get; set; }

    public int SunriseOffsetMinutes { get; set; } = -15;
    public int SunsetOffsetMinutes { get; set; }
    public int TwilightOffsetMinutes { get; set; }

    /// <summary>Wallpaper rotation inside a phase. 1440 = one day.</summary>
    public int SlideshowIntervalMinutes { get; set; } = 1440;

    public bool Shuffle { get; set; } = true;

    /// <summary>Look used while <see cref="AutoSwitchEnabled"/> is false.</summary>
    public string Pinned { get; set; } = "night";

    public TimeZoneInfo ResolveTimeZone() =>
        TimeZoneId is { Length: > 0 } id && TryFind(id, out var tz) ? tz : TimeZoneInfo.Local;

    /// <summary>
    /// Returns a validated copy for use at trust boundaries such as JSON loading
    /// and schedule evaluation. The caller's object is not modified.
    /// </summary>
    public Settings Sanitized()
    {
        var copy = (Settings)MemberwiseClone();

        copy.Revision = Math.Max(0, copy.Revision);

        if (!Enum.IsDefined(copy.ScheduleMode))
            copy.ScheduleMode = ScheduleMode.FixedTime;

        copy.Latitude = SanitizeCoordinate(copy.Latitude, 90);
        copy.Longitude = SanitizeCoordinate(copy.Longitude, 180);
        copy.FixedSunriseMinutes = Math.Clamp(copy.FixedSunriseMinutes, 0, 1439);
        copy.FixedSunsetMinutes = Math.Clamp(copy.FixedSunsetMinutes, 0, 1439);
        copy.SunriseOffsetMinutes = Math.Clamp(copy.SunriseOffsetMinutes, -720, 720);
        copy.SunsetOffsetMinutes = Math.Clamp(copy.SunsetOffsetMinutes, -720, 720);
        copy.SlideshowIntervalMinutes = Math.Clamp(copy.SlideshowIntervalMinutes, 1, 10080);
        if (!Enum.IsDefined(copy.LightCursorStyle)) copy.LightCursorStyle = CursorStyle.White;
        if (!Enum.IsDefined(copy.DarkCursorStyle)) copy.DarkCursorStyle = CursorStyle.White;
        copy.CursorSize = Math.Clamp(copy.CursorSize, 1, 15);

        if (!string.Equals(copy.Pinned, "day", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(copy.Pinned, "night", StringComparison.OrdinalIgnoreCase))
        {
            copy.Pinned = "night";
        }

        if (copy.SystemLatitude is not { } latitude ||
            copy.SystemLongitude is not { } longitude ||
            !IsValidCoordinate(latitude, 90) ||
            !IsValidCoordinate(longitude, 180))
        {
            copy.SystemLatitude = null;
            copy.SystemLongitude = null;
            copy.SystemLocationUpdatedUtc = null;
        }

        return copy;
    }

    private static double SanitizeCoordinate(double value, double limit) =>
        IsValidCoordinate(value, limit) ? value : 0;

    private static bool IsValidCoordinate(double value, double limit) =>
        double.IsFinite(value) && value >= -limit && value <= limit;

    private static bool TryFind(string id, out TimeZoneInfo tz)
    {
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
        catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.Local; return false; }
        catch (InvalidTimeZoneException) { tz = TimeZoneInfo.Local; return false; }
    }
}
