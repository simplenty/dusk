namespace Dusk.Core;

public readonly record struct PhaseResult(string Phase, DateTimeOffset? NextEventUtc);

public static class PhaseEngine
{
    /// <summary>
    /// Works out which look should be active right now and when the next change is due.
    /// Pure function: no side effects, safe to call from anywhere.
    /// </summary>
    public static PhaseResult Evaluate(Settings settings, DateTimeOffset now,
        string fallbackPhase = "night")
    {
        settings = settings.Sanitized();

        var tz = settings.ResolveTimeZone();
        var localNow = TimeZoneInfo.ConvertTime(now, tz);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var tomorrow = today.AddDays(1);

        DateTimeOffset sunrise;
        DateTimeOffset sunset;
        DateTimeOffset? tomorrowSunrise;
        DateTimeOffset? tomorrowSunset;

        if (settings.ScheduleMode == ScheduleMode.FixedTime)
        {
            sunrise = FixedEvent(today, settings.FixedSunriseMinutes, tz);
            sunset = FixedEvent(today, settings.FixedSunsetMinutes, tz);
            tomorrowSunrise = FixedEvent(tomorrow, settings.FixedSunriseMinutes, tz);
            tomorrowSunset = FixedEvent(tomorrow, settings.FixedSunsetMinutes, tz);
        }
        else
        {
            if (!TryGetCoordinates(settings, out var latitude, out var longitude))
            {
                // Keep the current look until Windows location becomes available.
                // The short retry also lets the app recover after permission changes.
                return new PhaseResult(NormalizePhase(fallbackPhase), now.AddMinutes(5));
            }

            var solar = Solar.Compute(today, latitude, longitude);
            if (solar.PolarDay) return new PhaseResult("day", now.AddHours(12));
            if (solar.PolarNight) return new PhaseResult("night", now.AddHours(12));

            sunrise = AdjustSolarEvent(solar.SunriseUtc, settings.SunriseOffsetMinutes, tz)
                      ?? throw new InvalidOperationException("日出时间计算失败。");
            sunset = AdjustSolarEvent(solar.SunsetUtc, settings.SunsetOffsetMinutes, tz)
                    ?? throw new InvalidOperationException("日落时间计算失败。");

            var tomorrowSolar = Solar.Compute(tomorrow, latitude, longitude);
            tomorrowSunrise = AdjustSolarEvent(tomorrowSolar.SunriseUtc, settings.SunriseOffsetMinutes, tz);
            tomorrowSunset = AdjustSolarEvent(tomorrowSolar.SunsetUtc, settings.SunsetOffsetMinutes, tz);
        }

        var isDay = sunrise <= sunset
            ? now >= sunrise && now < sunset
            : !(now >= sunset && now < sunrise);

        var next = NextAfter(now, sunrise, sunset, tomorrowSunrise, tomorrowSunset)
                   ?? now.AddHours(12);

        return new PhaseResult(isDay ? "day" : "night", next);
    }

    /// <summary>Applies one look. Wallpaper, theme, and cursor failures are independent.</summary>
    public static void ApplyLook(Settings settings, string phase, bool wallpaper, bool theme, bool cursor)
    {
        settings = settings.Sanitized();
        phase = NormalizePhase(phase);

        if (wallpaper)
        {
            var folder = Paths.FolderFor(phase);
            try
            {
                if (!Wallpaper.HasImages(folder))
                {
                    Log.Warn($"skip wallpaper: no images for {phase}");
                }
                else
                {
                    Wallpaper.SetSlideshow(folder, settings.Shuffle,
                        settings.SlideshowIntervalMinutes * 60_000);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"wallpaper apply failed for {phase}: {ex.Message}");
                try
                {
                    if (Wallpaper.FindImage(folder) is { } image)
                        Wallpaper.SetPicture(image);
                }
                catch (Exception fallbackEx)
                {
                    Log.Warn($"wallpaper fallback failed for {phase}: {fallbackEx.Message}");
                }
            }
        }

        if (theme)
        {
            try
            {
                Theme.SetLight(string.Equals(phase, "day", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                Log.Warn($"theme apply failed for {phase}: {ex.Message}");
            }
        }

        if (cursor)
        {
            try
            {
                var style = string.Equals(phase, "day", StringComparison.OrdinalIgnoreCase)
                    ? settings.LightCursorStyle
                    : settings.DarkCursorStyle;
                Cursors.ApplyStyle(style, settings.CursorSize);
            }
            catch (Exception ex)
            {
                Log.Warn($"cursor apply failed for {phase}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// One reconciliation pass. Idempotent: safe to call on a timer, on resume,
    /// on config change, or from a menu click.
    /// </summary>
    public static PhaseResult Tick(Settings settings, AppState state, DateTimeOffset now, bool force)
    {
        settings = settings.Sanitized();
        Paths.Ensure();

        if (!settings.AutoSwitchEnabled)
        {
            var phase = NormalizePhase(settings.Pinned);

            // A plain startup reconciliation must not change the desktop. An explicit
            // save or tray action passes force=true and applies the selected look.
            if (force)
            {
                ApplyLook(settings, phase, wallpaper: true, theme: true, cursor: settings.AutoApplyCursor);
                state.Phase = phase;
            }

            state.LastRunUtc = now;
            state.NextEventUtc = null;
            return new PhaseResult(state.Phase ?? phase, null);
        }

        if (settings.ScheduleMode == ScheduleMode.SystemLocation && !settings.HasSystemLocation)
        {
            state.LastRunUtc = now;
            state.NextEventUtc = now.AddMinutes(5);
            return new PhaseResult(NormalizePhase(state.Phase), state.NextEventUtc);
        }

        var result = Evaluate(settings, now, NormalizePhase(state.Phase));

        if (force || !string.Equals(state.Phase, result.Phase, StringComparison.OrdinalIgnoreCase))
        {
            ApplyLook(settings, result.Phase,
                wallpaper: settings.AutoApplyWallpaper,
                theme: settings.AutoApplyTheme,
                cursor: settings.AutoApplyCursor);
            Log.Info($"phase -> {result.Phase} (next {result.NextEventUtc:u})");
        }

        state.Phase = result.Phase;
        state.LastRunUtc = now;
        state.NextEventUtc = result.NextEventUtc;
        return result;
    }

    private static bool TryGetCoordinates(Settings settings, out double latitude, out double longitude)
    {
        if (settings.ScheduleMode == ScheduleMode.Coordinates)
        {
            latitude = settings.Latitude;
            longitude = settings.Longitude;
            return true;
        }

        if (settings.ScheduleMode == ScheduleMode.SystemLocation && settings.HasSystemLocation)
        {
            latitude = settings.SystemLatitude!.Value;
            longitude = settings.SystemLongitude!.Value;
            return true;
        }

        latitude = 0;
        longitude = 0;
        return false;
    }

    private static DateTimeOffset FixedEvent(DateOnly date, int minutes, TimeZoneInfo timeZone)
    {
        var localMidnight = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0);
        return FromLocal(localMidnight.AddMinutes(minutes), timeZone);
    }

    private static DateTimeOffset? NextAfter(DateTimeOffset now, params DateTimeOffset?[] events)
    {
        DateTimeOffset? best = null;
        foreach (var candidate in events)
        {
            if (candidate is not { } value || value <= now) continue;
            if (best is null || value < best) best = value;
        }
        return best;
    }

    public static DateTimeOffset? AdjustSolarEvent(DateTimeOffset? utc, int offsetMinutes, TimeZoneInfo tz)
    {
        if (utc is null) return null;

        // Add wall-clock minutes first, then resolve the offset again. Adding to a
        // DateTimeOffset directly would incorrectly preserve the old DST offset.
        var local = TimeZoneInfo.ConvertTime(utc.Value, tz).DateTime.AddMinutes(offsetMinutes);
        return FromLocal(local, tz);
    }

    private static DateTimeOffset FromLocal(DateTime local, TimeZoneInfo timeZone)
    {
        // Spring-forward gaps do not exist. Move to the first valid wall-clock time;
        // ambiguous fall-back times use TimeZoneInfo's deterministic standard offset.
        for (var attempt = 0; attempt < 180 && timeZone.IsInvalidTime(local); attempt++)
            local = local.AddMinutes(1);

        return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
    }

    private static string NormalizePhase(string? phase) =>
        string.Equals(phase, "day", StringComparison.OrdinalIgnoreCase) ? "day" : "night";
}
