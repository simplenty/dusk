namespace Dusk.Core;

public sealed class AppState
{
    /// <summary>Phase last selected by Dusk: "day" or "night".</summary>
    public string? Phase { get; set; }

    public DateTimeOffset? LastRunUtc { get; set; }
    public DateTimeOffset? NextEventUtc { get; set; }
}
