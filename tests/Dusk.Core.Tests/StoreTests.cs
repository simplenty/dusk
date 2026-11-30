using Dusk.Core;
using Xunit;

namespace Dusk.Core.Tests;

public sealed class StoreTests
{
    [Fact]
    public void StaleSettingsCannotOverwriteANewerRevision()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "settings.json");
        try
        {
            Store.SaveSettings(new Settings { AutoSwitchEnabled = true, Pinned = "day" }, null, path);
            var stale = Store.LoadSettings(path);
            var latest = Store.LoadSettings(path);
            latest.SunsetOffsetMinutes = 30;
            Store.SaveSettings(latest, latest.Revision, path);

            stale.SunriseOffsetMinutes = 60;
            Assert.Throws<SettingsConflictException>(() =>
                Store.SaveSettings(stale, stale.Revision, path));

            var persisted = Store.LoadSettings(path);
            Assert.Equal(2, persisted.Revision);
            Assert.Equal(30, persisted.SunsetOffsetMinutes);
            Assert.Equal(-15, persisted.SunriseOffsetMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void UnreadableExistingSettingsAbortSaveInsteadOfResettingRevision()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "settings.json");
        const string corrupt = "{ this is not valid JSON";
        File.WriteAllText(path, corrupt);
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                Store.SaveSettings(new Settings(), expectedRevision: 0, path));
            Assert.Equal(corrupt, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LocationMergePreservesUnrelatedSettings()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "settings.json");
        var updatedUtc = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        try
        {
            Store.SaveSettings(new Settings
            {
                AutoSwitchEnabled = true,
                Pinned = "day",
                FixedSunriseMinutes = 420
            }, null, path);

            var updated = Store.MergeSystemLocation(12.5, 34.5, updatedUtc, path);
            var persisted = Store.LoadSettings(path);

            Assert.True(persisted.AutoSwitchEnabled);
            Assert.Equal("day", persisted.Pinned);
            Assert.Equal(420, persisted.FixedSunriseMinutes);
            Assert.Equal(12.5, updated.SystemLatitude);
            Assert.Equal(34.5, updated.SystemLongitude);
            Assert.Equal(updatedUtc, updated.SystemLocationUpdatedUtc);
            Assert.Equal(2, persisted.Revision);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "dusk-store-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
