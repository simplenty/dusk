namespace Dusk.Core;

public static class Paths
{
    public static string Root { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dusk");

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string StateFile => Path.Combine(Root, "state.json");
    public static string LogFile => Path.Combine(Root, "log.txt");

    public static string WallpapersRoot => Path.Combine(Root, "Wallpapers");
    public static string DayFolder => Path.Combine(WallpapersRoot, "Day");
    public static string NightFolder => Path.Combine(WallpapersRoot, "Night");

    public static string FolderFor(string phase) =>
        string.Equals(phase, "night", StringComparison.OrdinalIgnoreCase) ? NightFolder : DayFolder;

    public static void Ensure()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(DayFolder);
        Directory.CreateDirectory(NightFolder);
    }
}
