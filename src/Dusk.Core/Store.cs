using System.Text.Json;

namespace Dusk.Core;

public sealed class SettingsConflictException : Exception
{
    public SettingsConflictException()
        : base("Settings changed in another Dusk process. Reload them before saving again.")
    {
    }
}

/// <summary>
/// Settings / state persistence. Writes are serialized with a per-session mutex
/// and published with an atomic replace; readers may observe the old or new file.
/// </summary>
public static class Store
{
    private const string MutexName = @"Local\Dusk.State";

    public static Settings LoadSettings() => LoadSettings(Paths.SettingsFile);

    internal static Settings LoadSettings(string path) =>
        (Load<Settings>(path) ?? new Settings()).Sanitized();

    private static Settings? ReadSettingsStrict(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var settings = JsonSerializer.Deserialize(fs, typeof(Settings), DuskJson.Default) as Settings;
            if (settings is null) throw new InvalidDataException("Settings JSON did not contain an object.");
            return settings.Sanitized();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Existing Dusk settings could not be read; save aborted to prevent data loss.", ex);
        }
    }

    public static AppState LoadState() => Load<AppState>(Paths.StateFile) ?? new AppState();

    public static Settings SaveSettings(Settings settings, int? expectedRevision = null) =>
        SaveSettings(settings, expectedRevision, Paths.SettingsFile);

    internal static Settings SaveSettings(Settings settings, int? expectedRevision, string path)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var sanitized = settings.Sanitized();

        using var mutex = new Mutex(false, MutexName);
        if (!Enter(mutex))
            throw new TimeoutException("Timed out waiting for the Dusk state lock.");

        try
        {
            var current = ReadSettingsStrict(path);
            if (expectedRevision is { } expected &&
                current is not null &&
                current.Revision != expected)
            {
                throw new SettingsConflictException();
            }

            sanitized.Revision = current is null
                ? 1
                : current.Revision >= int.MaxValue ? 1 : current.Revision + 1;

            WriteAtomic(path, sanitized);
            settings.Revision = sanitized.Revision;
            return sanitized;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    public static Settings MergeSystemLocation(double latitude, double longitude,
        DateTimeOffset updatedUtc) => MergeSystemLocation(latitude, longitude, updatedUtc, Paths.SettingsFile);

    internal static Settings MergeSystemLocation(double latitude, double longitude,
        DateTimeOffset updatedUtc, string path)
    {
        if (!double.IsFinite(latitude) || latitude < -90 || latitude > 90)
            throw new ArgumentOutOfRangeException(nameof(latitude));
        if (!double.IsFinite(longitude) || longitude < -180 || longitude > 180)
            throw new ArgumentOutOfRangeException(nameof(longitude));

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var settings = ReadSettingsStrict(path) ?? new Settings();
            settings.SystemLatitude = latitude;
            settings.SystemLongitude = longitude;
            settings.SystemLocationUpdatedUtc = updatedUtc;

            try
            {
                return SaveSettings(settings, settings.Revision, path);
            }
            catch (SettingsConflictException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
        }

        throw new TimeoutException("Settings changed repeatedly while updating the system location.");
    }

    public static void SaveState(AppState state) => Save(Paths.StateFile, state);

    private static T? Load<T>(string path) where T : class
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize(fs, typeof(T), DuskJson.Default) as T;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex)
            {
                Log.Warn($"failed to read {Path.GetFileName(path)}: {ex.Message}");
                return null;
            }
        }

        return null;
    }

    private static void Save<T>(string path, T value) where T : class
    {
        using var mutex = new Mutex(false, MutexName);
        if (!Enter(mutex))
            throw new TimeoutException($"Timed out waiting for the Dusk state lock: {Path.GetFileName(path)}");

        try
        {
            WriteAtomic(path, value);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static bool Enter(Mutex mutex)
    {
        try { return mutex.WaitOne(TimeSpan.FromSeconds(3)); }
        catch (AbandonedMutexException) { return true; }
    }

    private static void WriteAtomic<T>(string path, T value) where T : class
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var fs = File.Create(temporaryPath))
            {
                JsonSerializer.Serialize(fs, value, typeof(T), DuskJson.Default);
                fs.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); } catch { }
        }
    }
}
