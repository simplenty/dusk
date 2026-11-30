using System.Diagnostics;
using System.Threading;
using Dusk.Core;
using Microsoft.UI.Xaml;

namespace Dusk.App;

public partial class App : Application
{
    private MainWindow? _main;
    private TrayMenu? _menu;
    private readonly LocationService _location;
    private Mutex? _processMutex;

    public Settings Settings { get; private set; } = new();
    public AppState State { get; private set; } = new();

    public App()
    {
        InitializeComponent();
        _location = new LocationService(this);
        UnhandledException += (_, e) => Log.Error("unhandled: " + e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        var wantsSettings = commandLine.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));
        var menuAt = commandLine.FirstOrDefault(a => a.StartsWith("--menu-at=", StringComparison.OrdinalIgnoreCase));
        var menuIcon = commandLine.FirstOrDefault(a => a.StartsWith("--menu-icon=", StringComparison.OrdinalIgnoreCase));
        var captureWindow = commandLine.FirstOrDefault(a => a.StartsWith("--capture-hwnd=", StringComparison.OrdinalIgnoreCase));

        if (!wantsSettings && menuAt is null)
        {
            if (!TryNotifyAgent(Native.WM_SHOW_SETTINGS))
                TryStartAgent(showSettings: true);
            Environment.Exit(0);
            return;
        }

        _processMutex = new Mutex(false,
            wantsSettings ? @"Local\Dusk.Settings" : @"Local\Dusk.TrayMenu");
        var firstProcess = false;
        try
        {
            // A dismissed menu process needs a moment to tear down. Waiting
            // briefly lets a quick re-open take over instead of silently
            // dropping the click.
            var wait = wantsSettings ? TimeSpan.Zero : TimeSpan.FromMilliseconds(500);
            firstProcess = _processMutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            firstProcess = true;
        }

        if (!firstProcess)
        {
            Log.Info("menu process: previous instance still running; dropped");
            Environment.Exit(0);
            return;
        }

        Paths.Ensure();
        Settings = Store.LoadSettings() ?? new Settings();
        State = Store.LoadState() ?? new AppState();

        if (wantsSettings)
        {
            ShowSettings();
            if (Settings.AutoSwitchEnabled &&
                Settings.ScheduleMode == ScheduleMode.SystemLocation &&
                Settings.HasSystemLocation)
            {
                _ = RefreshSystemLocationSafelyAsync();
            }
            return;
        }

        ShowMenu(menuAt, menuIcon, captureWindow);
    }

    private void ShowMenu(string? menuAt, string? menuIcon, string? captureWindow)
    {
        try
        {
            if (!Native.GetCursorPos(out var cursor) && menuAt is null)
            {
                Environment.Exit(0);
                return;
            }

            var x = cursor.X;
            var y = cursor.Y;
            if (menuAt is not null)
            {
                var parts = menuAt["--menu-at=".Length..].Split(',');
                if (parts.Length == 2 && int.TryParse(parts[0], out var mx) && int.TryParse(parts[1], out var my))
                {
                    x = mx;
                    y = my;
                }
            }

            var iconWidth = 0;
            var iconHeight = 0;
            if (menuIcon is not null)
            {
                var parts = menuIcon["--menu-icon=".Length..].Split(',');
                if (parts.Length == 2 && int.TryParse(parts[0], out var iw) && int.TryParse(parts[1], out var ih))
                {
                    iconWidth = iw;
                    iconHeight = ih;
                }
            }

            var overflowWindow = IntPtr.Zero;
            if (captureWindow is not null &&
                long.TryParse(captureWindow["--capture-hwnd=".Length..], out var captureHandle))
            {
                overflowWindow = new IntPtr(captureHandle);
            }

            _menu = new TrayMenu(this);
            _menu.Closed += OnMenuClosed;
            _menu.Show(State, Settings, x, y, iconWidth, iconHeight, overflowWindow);
            Log.Info("menu process: shown");
        }
        catch (Exception ex)
        {
            Log.Error("menu failed: " + ex);
            Environment.Exit(1);
        }
    }

    private void OnMenuClosed(object? sender, EventArgs e)
    {
        // Do not marshal this through the dispatcher: WinUI stops pumping
        // queued work as soon as the last window closes, which is why the
        // process used to linger for seconds while still holding the
        // single-instance mutex. The menu process is disposable, so end it
        // synchronously.
        ShutdownMenuProcess();
    }

    private void ShutdownMenuProcess()
    {
        try { _menu?.Dispose(); } catch { }
        _menu = null;
        Log.Info("menu process: exit");
        // WinUI's Application.Exit can leave the process alive for several
        // seconds. That keeps the single-instance mutex held and makes the
        // next tray click look ignored, so end the short-lived process now.
        Environment.Exit(0);
    }

    internal Task RefreshSystemLocationAsync(bool force = false) =>
        _location.RefreshAsync(force);

    private async Task RefreshSystemLocationSafelyAsync()
    {
        try
        {
            await RefreshSystemLocationAsync();
            _main?.RefreshScheduleSummary();
        }
        catch (Exception ex)
        {
            Log.Error("location refresh failed: " + ex);
            _main?.RefreshScheduleSummary();
        }
    }

    internal void UpdateSettings(Settings settings) => Settings = settings.Sanitized();

    internal void SetModeFromTray(bool automatic, string? pinned = null)
    {
        // Tray actions start from the latest persisted snapshot so they cannot
        // overwrite unrelated edits made by the settings window.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            UpdateSettings(Store.LoadSettings());
            Settings.AutoSwitchEnabled = automatic;
            if (!automatic)
                Settings.Pinned = pinned == "day" ? "day" : "night";

            try
            {
                SaveAndReconcile();
                return;
            }
            catch (SettingsConflictException) when (attempt == 0)
            {
                // Reload once and reapply only the requested mode fields.
            }
        }
    }

    /// <summary>
    /// Persist settings and let the resident agent apply them. If the agent is
    /// not running, apply once in this process for standalone debugging.
    /// </summary>
    internal void SaveAndReconcile()
    {
        Store.SaveSettings(Settings, Settings.Revision);
        ReconcileSettings();
    }

    internal void ReconcileUpdatedSettings() => ReconcileSettings();

    private void ReconcileSettings()
    {
        if (TryNotifyAgent(Native.WM_RELOAD))
        {
            if (Settings.AutoSwitchEnabled)
            {
                var preview = PhaseEngine.Evaluate(Settings, DateTimeOffset.UtcNow, State.Phase ?? "night");
                State.Phase = preview.Phase;
                State.NextEventUtc = preview.NextEventUtc;
            }
            else
            {
                State.Phase = Settings.Pinned;
                State.NextEventUtc = null;
            }
            return;
        }

        _ = PhaseEngine.Tick(Settings, State, DateTimeOffset.UtcNow, true);
        Store.SaveState(State);
    }

    internal void RequestSettings()
    {
        if (!TryNotifyAgent(Native.WM_SHOW_SETTINGS))
            TryStartAgent(showSettings: true);
    }

    internal void RequestExit()
    {
        if (!TryNotifyAgent(Native.WM_EXIT))
            TryCleanupDesktop();
        Environment.Exit(0);
    }

    private void TryCleanupDesktop()
    {
        try
        {
            var executable = Path.Combine(AppContext.BaseDirectory, "Dusk.Agent.exe");
            if (!File.Exists(executable)) return;
            using var process = Process.Start(new ProcessStartInfo(executable, "--cleanup-and-exit")
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null || !process.WaitForExit(5000))
                Log.Warn("desktop cleanup is still running or could not be started");
        }
        catch (Exception ex)
        {
            Log.Error("desktop cleanup launch failed: " + ex.Message);
        }
    }

    private bool TryNotifyAgent(uint message)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var hwnd = Native.FindWindow("DuskAgentWnd", null);
            if (hwnd == IntPtr.Zero) return false;
            if (Native.PostMessage(hwnd, message, IntPtr.Zero, IntPtr.Zero)) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    private void TryStartAgent(bool showSettings = false)
    {
        try
        {
            var executable = Path.Combine(AppContext.BaseDirectory, "Dusk.Agent.exe");
            if (!File.Exists(executable))
            {
                Log.Error("agent executable not found: " + executable);
                return;
            }

            using var process = Process.Start(new ProcessStartInfo(executable, showSettings ? "--settings" : string.Empty)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Error("agent launch failed: " + ex);
        }
    }

    internal void ShowSettings()
    {
        try
        {
            if (_main is null)
            {
                _main = new MainWindow(this);
                _main.Closed += (_, _) =>
                {
                    _main = null;
                    Environment.Exit(0);
                };
            }

            _main.Activate();
            ForceForeground(WinRT.Interop.WindowNative.GetWindowHandle(_main));
        }
        catch (Exception ex)
        {
            Log.Error("settings failed: " + ex);
        }
    }

    private static void ForceForeground(IntPtr hwnd)
    {
        var foreground = Native.GetForegroundWindow();
        var foregroundThread = Native.GetWindowThreadProcessId(foreground, out _);
        var currentThread = Native.GetCurrentThreadId();
        if (foregroundThread == currentThread || foregroundThread == 0)
        {
            Native.SetForegroundWindow(hwnd);
            return;
        }

        if (Native.AttachThreadInput(currentThread, foregroundThread, true))
        {
            Native.SetForegroundWindow(hwnd);
            Native.AttachThreadInput(currentThread, foregroundThread, false);
        }
        else
        {
            Native.SetForegroundWindow(hwnd);
        }
    }
}
