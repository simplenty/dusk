namespace Dusk.Agent;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(arg => arg.Equals("--cleanup-and-exit", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                Dusk.Core.Wallpaper.FreezeCurrent();
                return;
            }
            catch (Exception ex)
            {
                Dusk.Core.Log.Error("desktop cleanup failed: " + ex.Message);
                Environment.ExitCode = 1;
                return;
            }
        }

        var showSettings = args.Any(arg => arg.Equals("--settings", StringComparison.OrdinalIgnoreCase));
        using var host = new AgentHost(showSettings);
        host.Run();
    }
}
