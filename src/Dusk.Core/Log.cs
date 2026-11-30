namespace Dusk.Core;

public static class Log
{
    private const long MaxBytes = 256 * 1024;
    private const string MutexName = @"Local\Dusk.Log";

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERR ", message);

    private static void Write(string level, string message)
    {
        using var mutex = new Mutex(false, MutexName);
        var taken = false;
        try
        {
            try { taken = mutex.WaitOne(TimeSpan.FromSeconds(1)); }
            catch (AbandonedMutexException) { taken = true; }
            if (!taken) return;

            Directory.CreateDirectory(Paths.Root);
            var file = Paths.LogFile;
            if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
            {
                var old = file + ".1";
                File.Move(file, old, overwrite: true);
            }
            File.AppendAllText(file,
                $"{DateTimeOffset.Now:O} {level} {message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never take the app down
        }
        finally
        {
            if (taken) mutex.ReleaseMutex();
        }
    }
}
