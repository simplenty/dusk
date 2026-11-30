using Microsoft.Win32;

namespace Dusk.App;

/// <summary>Per-user Windows startup registration for the unpackaged app.</summary>
internal static class Startup
{
    private const string RunKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Dusk";

    private static string AgentPath => Path.Combine(AppContext.BaseDirectory, "Dusk.Agent.exe");

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            var command = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(command)) return false;

            if (!File.Exists(AgentPath)) return false;

            try
            {
                var executable = command.Trim().Trim('"');
                return string.Equals(Path.GetFullPath(executable), Path.GetFullPath(AgentPath),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var executable = AgentPath;
        if (!File.Exists(executable))
            throw new InvalidOperationException("找不到 Dusk 后台程序的可执行文件。");

        key.SetValue(ValueName, $"\"{executable}\"", RegistryValueKind.String);
    }
}
