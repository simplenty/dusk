using System.Threading;
using Dusk.Core;
using Windows.Devices.Geolocation;

namespace Dusk.App;

/// <summary>Acquires and caches the Windows location for sunrise/sunset scheduling.</summary>
internal sealed class LocationService(App app)
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan AcquisitionTimeout = TimeSpan.FromSeconds(15);
    private Task? _running;

    public Task RefreshAsync(bool force = false)
    {
        if (_running is { IsCompleted: false }) return _running;

        var settings = app.Settings;
        if (!force && settings.HasSystemLocation &&
            settings.SystemLocationUpdatedUtc is { } updated &&
            DateTimeOffset.UtcNow - updated < CacheLifetime)
        {
            return Task.CompletedTask;
        }

        var cancellation = new CancellationTokenSource(AcquisitionTimeout);
        _running = RefreshCoreAsync(force || !settings.HasSystemLocation, cancellation);
        return _running;
    }

    private async Task RefreshCoreAsync(bool requestPermission, CancellationTokenSource cancellation)
    {
        using (cancellation)
        {
            await RefreshCoreAsync(requestPermission, cancellation.Token);
        }
    }

    private async Task RefreshCoreAsync(bool requestPermission, CancellationToken cancellationToken)
    {
        Geoposition? position = null;
        string? permissionMessage = null;

        try
        {
            if (requestPermission)
            {
                var access = await Geolocator.RequestAccessAsync().AsTask(cancellationToken);
                if (access != GeolocationAccessStatus.Allowed)
                {
                    permissionMessage = access == GeolocationAccessStatus.Denied
                        ? "Windows 位置权限未开启，请在“位置设置”中允许桌面应用定位。"
                        : "Windows 位置服务未开启，请在“位置设置”中启用。";
                }
            }

            if (permissionMessage is null)
            {
                var geolocator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
                position = await geolocator.GetGeopositionAsync().AsTask(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            permissionMessage = "获取系统位置超时，请稍后重试。";
        }
        catch (TimeoutException)
        {
            permissionMessage = "获取系统位置超时，请稍后重试。";
        }
        catch (UnauthorizedAccessException)
        {
            permissionMessage = "Windows 位置权限未开启，请在“位置设置”中允许桌面应用定位。";
        }
        catch (Exception ex) when (ex.HResult is unchecked((int)0x800A03F2) or
                                   unchecked((int)0x80070005))
        {
            // Location is disabled or access is denied.
            permissionMessage = "Windows 位置服务不可用，请检查“位置设置”。";
        }

        // Windows can provide a manually configured default position even when
        // live geolocation access is unavailable.
        BasicGeoposition? coordinate = position?.Coordinate.Point.Position;
        coordinate ??= Geolocator.DefaultGeoposition;

        if (coordinate is not { } value)
            throw new InvalidOperationException(
                permissionMessage ?? "无法获取系统位置，请检查 Windows 位置服务。");

        if (double.IsNaN(value.Latitude) || double.IsNaN(value.Longitude))
            throw new InvalidOperationException("系统位置数据无效，请稍后重试。");

        var updated = Store.MergeSystemLocation(value.Latitude, value.Longitude, DateTimeOffset.UtcNow);
        app.UpdateSettings(updated);
        app.ReconcileUpdatedSettings();
    }
}
