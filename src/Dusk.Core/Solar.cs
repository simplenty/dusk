namespace Dusk.Core;

/// <summary>Sunrise / sunset for one calendar day at one location (UTC instants).</summary>
public readonly record struct SolarDay(
    DateOnly Date,
    DateTimeOffset? SunriseUtc,
    DateTimeOffset? SunsetUtc,
    bool PolarDay,
    bool PolarNight);

/// <summary>
/// NOAA solar position, simplified for sunrise / sunset only.
/// Accuracy is about a minute, which is far more than a wallpaper switch needs.
/// No external dependency, no network, no allocation.
/// </summary>
public static class Solar
{
    private const double Deg2Rad = Math.PI / 180.0;
    private const double Zenith = 90.833; // official refraction + solar radius

    public static SolarDay Compute(DateOnly date, double latitude, double longitude)
    {
        var n = date.DayOfYear;
        var gamma = 2.0 * Math.PI / 365.0 * (n - 1 + 0.5);

        var eqTime = 229.18 * (0.000075
                             + 0.001868 * Math.Cos(gamma)
                             - 0.032077 * Math.Sin(gamma)
                             - 0.014615 * Math.Cos(2 * gamma)
                             - 0.040849 * Math.Sin(2 * gamma));

        var decl = 0.006918
                 - 0.399912 * Math.Cos(gamma)
                 + 0.070257 * Math.Sin(gamma)
                 - 0.006758 * Math.Cos(2 * gamma)
                 + 0.000907 * Math.Sin(2 * gamma)
                 - 0.002697 * Math.Cos(3 * gamma)
                 + 0.001480 * Math.Sin(3 * gamma);

        var latRad = latitude * Deg2Rad;
        var cosHa = Math.Cos(Zenith * Deg2Rad) / (Math.Cos(latRad) * Math.Cos(decl))
                  - Math.Tan(latRad) * Math.Tan(decl);

        if (cosHa > 1.0) return new SolarDay(date, null, null, PolarDay: false, PolarNight: true);
        if (cosHa < -1.0) return new SolarDay(date, null, null, PolarDay: true, PolarNight: false);

        var ha = Math.Acos(cosHa) / Deg2Rad;

        var sunriseMinutes = 720.0 - 4.0 * (longitude + ha) - eqTime;
        var sunsetMinutes = 720.0 - 4.0 * (longitude - ha) - eqTime;

        var midnightUtc = new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.Zero);
        return new SolarDay(date,
            midnightUtc.AddMinutes(sunriseMinutes),
            midnightUtc.AddMinutes(sunsetMinutes),
            PolarDay: false,
            PolarNight: false);
    }
}
