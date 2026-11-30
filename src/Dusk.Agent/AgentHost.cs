using System.Diagnostics;
using System.Runtime.InteropServices;
using Dusk.Core;
using Windows.Devices.Geolocation;

namespace Dusk.Agent;

/// <summary>
/// Lightweight resident process. It deliberately has no XAML or Windows App SDK
/// UI dependency; the WinUI settings process is started only on demand.
/// </summary>
internal sealed class AgentHost : IDisposable
{
    private const string MutexName = @"Local\Dusk.App";
    private const string WindowClass = "DuskAgentWnd";
    private const uint IconId = 1;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;
    private const int IdiApplication = 32512;
    private static readonly Guid TrayIconGuid = new("D5A5A54F-0F7D-4E42-9D2D-8F0E4D2A77C1");
    private static readonly Guid[] LegacyTrayIconGuids =
    {
        new("2D9893EC-A243-471C-9A27-109BC0AEAE9D"),
        new("3CEA31A6-624F-494C-963E-54B01C4CC775")
    };
    private static readonly TimeSpan LocationCacheLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan LocationTimeout = TimeSpan.FromSeconds(15);

    private readonly object _applyLock = new();
    private readonly bool _showSettingsOnStart;
    private Mutex? _instanceMutex;
    private Native.WndProc? _wndProc;
    private Thread? _timerThread;
    private IntPtr _instance;
    private IntPtr _hwnd;
    private IntPtr _timer;
    private IntPtr _stopEvent;
    private IntPtr _hIcon;
    private uint _taskbarCreatedMessage;
    private DateTime _lastMenuRequest;
    private bool _firstInstance;
    private bool _ownsIcon;
    private bool _iconAdded;
    private bool _disposed;
    private volatile bool _running = true;
    private Settings _settings = new();
    private AppState _state = new();
    private int _locationRefreshRunning;

    public AgentHost(bool showSettingsOnStart = false)
    {
        _showSettingsOnStart = showSettingsOnStart;
    }

    public void Run()
    {
        _instanceMutex = new Mutex(true, MutexName, out _firstInstance);
        if (!_firstInstance)
        {
            var existing = Native.FindWindow(WindowClass, null);
            if (existing != IntPtr.Zero &&
                !Native.PostMessage(existing, Native.WM_SHOW_SETTINGS, IntPtr.Zero, IntPtr.Zero))
            {
                Log.Warn("could not notify the existing Dusk agent: " + Marshal.GetLastWin32Error());
            }
            return;
        }

        try
        {
            Initialize();
            MessageLoop();
        }
        catch (Exception ex)
        {
            Log.Error("agent failed: " + ex);
            Environment.ExitCode = 1;
        }
        finally
        {
            Dispose();
        }
    }

    private void Initialize()
    {
        _instance = Native.GetModuleHandle(null);
        _taskbarCreatedMessage = Native.RegisterWindowMessage("TaskbarCreated");

        Paths.Ensure();
        SeedWallpapers();
        _settings = Store.LoadSettings() ?? new Settings();
        _state = Store.LoadState() ?? new AppState();

        CreateWindow();
        CreateTrayIcon();
        StartTimer();
        Tick(force: false);
        _ = RefreshLocationIfNeededAsync();
        if (_showSettingsOnStart) ShowSettings();
    }

    private void CreateWindow()
    {
        _wndProc = WndProc;
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _instance,
            lpszClassName = WindowClass
        };

        if (Native.RegisterClassEx(ref wc) == 0)
            throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}");

        _hwnd = Native.CreateWindowEx(0, WindowClass, "Dusk Agent", 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, _instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMessage)
        {
            _iconAdded = false;
            AddTrayIcon();
            return IntPtr.Zero;
        }

        if (msg == Native.WM_TRAYICON && wParam.ToInt64() == IconId)
        {
            var action = (int)lParam.ToInt64();
            if (action != 0x0200)
                Log.Info($"tray callback: action=0x{action:X4}");
            if (action is Native.WM_LBUTTONUP or Native.WM_LBUTTONDBLCLK)
            {
                ShowSettings();
                return IntPtr.Zero;
            }

            if (action is Native.WM_RBUTTONUP or Native.WM_CONTEXTMENU)
            {
                OpenTrayMenu();
                return IntPtr.Zero;
            }
        }

        switch (msg)
        {
            case Native.WM_DUE:
                Tick(force: false);
                return IntPtr.Zero;
            case Native.WM_SHOW_SETTINGS:
                ShowSettings();
                return IntPtr.Zero;
            case Native.WM_RELOAD:
                ReloadFromDisk();
                return IntPtr.Zero;
            case Native.WM_EXIT:
                try { Wallpaper.FreezeCurrent(); }
                catch (Exception ex) { Log.Error("desktop cleanup failed: " + ex.Message); }
                _running = false;
                Native.PostQuitMessage(0);
                return IntPtr.Zero;
            case Native.WM_POWERBROADCAST:
                if (wParam.ToInt32() is Native.PBT_APMRESUMEAUTOMATIC or Native.PBT_APMRESUMESUSPEND)
                    Tick(force: false);
                return IntPtr.Zero;
            case Native.WM_TIMECHANGE:
                Tick(force: false);
                return IntPtr.Zero;
            case Native.WM_DESTROY:
                _hwnd = IntPtr.Zero;
                Native.PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return Native.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void MessageLoop()
    {
        while (_running && Native.GetMessage(out var msg, _hwnd, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
    }

    private void Tick(bool force)
    {
        try
        {
            PhaseResult result;
            lock (_applyLock)
            {
                result = PhaseEngine.Tick(_settings, _state, DateTimeOffset.UtcNow, force);
                Store.SaveState(_state);
            }

            Arm(result.NextEventUtc);
            UpdateTrayTip();
        }
        catch (Exception ex)
        {
            Log.Error("agent tick failed: " + ex.Message);
            try { Arm(DateTimeOffset.UtcNow.AddMinutes(1)); }
            catch (Exception retryEx) { Log.Error("agent retry arm failed: " + retryEx.Message); }
        }
    }

    private void ReloadFromDisk()
    {
        lock (_applyLock)
        {
            _settings = Store.LoadSettings() ?? new Settings();
            _state = Store.LoadState() ?? new AppState();
        }

        Tick(force: true);
        _ = RefreshLocationIfNeededAsync();
    }

    private void StartTimer()
    {
        _timer = Native.CreateWaitableTimerEx(IntPtr.Zero, null,
            Native.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, Native.TIMER_ALL_ACCESS);
        if (_timer == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWaitableTimerEx failed: {Marshal.GetLastWin32Error()}");

        _stopEvent = Native.CreateEvent(IntPtr.Zero, manualReset: true, initialState: false, name: null);
        if (_stopEvent == IntPtr.Zero)
        {
            Native.CloseHandle(_timer);
            _timer = IntPtr.Zero;
            throw new InvalidOperationException($"CreateEvent failed: {Marshal.GetLastWin32Error()}");
        }

        _timerThread = new Thread(TimerLoop) { IsBackground = true, Name = "dusk-agent-timer" };
        _timerThread.Start();
    }

    private void Arm(DateTimeOffset? whenUtc)
    {
        if (_timer == IntPtr.Zero)
            throw new InvalidOperationException("The Dusk waitable timer is not available.");

        if (whenUtc is null)
        {
            if (!Native.CancelWaitableTimer(_timer))
                throw new InvalidOperationException("CancelWaitableTimer failed: " + Marshal.GetLastWin32Error());
            return;
        }

        var delay = whenUtc.Value - DateTimeOffset.UtcNow;
        if (delay < TimeSpan.FromSeconds(5)) delay = TimeSpan.FromSeconds(5);
        if (delay > TimeSpan.FromDays(30)) delay = TimeSpan.FromDays(30);
        var due = -(long)(delay.TotalMilliseconds * 10_000L);
        if (!Native.SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            throw new InvalidOperationException("SetWaitableTimer failed: " + Marshal.GetLastWin32Error());
    }

    private void TimerLoop()
    {
        var handles = new[] { _timer, _stopEvent };
        while (_running)
        {
            var result = Native.WaitForMultipleObjects(2, handles, false, 600_000);
            if (!_running) return;

            switch (result)
            {
                case Native.WAIT_OBJECT_0:
                case Native.WAIT_TIMEOUT:
                    PostDue();
                    break;
                case Native.WAIT_OBJECT_1:
                    return;
                case Native.WAIT_FAILED:
                    Log.Error("timer wait failed: " + Marshal.GetLastWin32Error());
                    Native.WaitForSingleObject(_stopEvent, 1_000);
                    break;
                default:
                    Log.Error("timer wait returned an unexpected result: " + result);
                    Native.WaitForSingleObject(_stopEvent, 1_000);
                    break;
            }
        }
    }

    private void PostDue()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!Native.PostMessage(_hwnd, Native.WM_DUE, IntPtr.Zero, IntPtr.Zero))
            Log.Error("timer notification failed: " + Marshal.GetLastWin32Error());
    }

    private void CreateTrayIcon()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(path))
        {
            _hIcon = Native.LoadImage(IntPtr.Zero, path, ImageIcon, 0, 0,
                LrLoadFromFile | LrDefaultSize);
            _ownsIcon = _hIcon != IntPtr.Zero;
        }

        if (_hIcon == IntPtr.Zero)
            _hIcon = Native.LoadIcon(_instance, new IntPtr(IdiApplication));

        AddTrayIcon();
    }

    private void AddTrayIcon()
    {
        if (_disposed || _hwnd == IntPtr.Zero || _hIcon == IntPtr.Zero) return;

        var cleanup = CreateIconData(0, "Dusk");
        cleanup.guidItem = Guid.Empty;
        Native.Shell_NotifyIcon(Native.NIM_DELETE, ref cleanup);

        var guidCleanup = CreateIconData(0, "Dusk");
        guidCleanup.hWnd = IntPtr.Zero;
        guidCleanup.uID = 0;
        Native.Shell_NotifyIcon(Native.NIM_DELETE, ref guidCleanup);

        foreach (var legacyGuid in LegacyTrayIconGuids)
        {
            var legacyCleanup = CreateIconData(0, "Dusk");
            legacyCleanup.hWnd = IntPtr.Zero;
            legacyCleanup.uID = 0;
            legacyCleanup.guidItem = legacyGuid;
            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref legacyCleanup);
        }

        var data = CreateIconData(Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP, "Dusk");
        data.uVersion = Native.NOTIFYICON_VERSION_4;
        if (!Native.Shell_NotifyIcon(Native.NIM_ADD, ref data))
        {
            Log.Warn($"agent tray icon add failed: {Marshal.GetLastWin32Error()}");
            return;
        }

        _iconAdded = true;
        // Keep the shell default notification version. Version 4 can suppress
        // callbacks for icons hosted in the Windows 11 overflow flyout.
    }

    private Native.NOTIFYICONDATA CreateIconData(uint flags, string tip)
    {
        if (tip.Length > 127) tip = tip[..127];
        return new Native.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<Native.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = flags,
            uCallbackMessage = Native.WM_TRAYICON,
            hIcon = _hIcon,
            szTip = tip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
            guidItem = TrayIconGuid
        };
    }

    private void UpdateTrayTip()
    {
        if (!_iconAdded || _hwnd == IntPtr.Zero) return;

        string mode;
        string phase;
        lock (_applyLock)
        {
            mode = _settings.AutoSwitchEnabled ? "自动" : "手动";
            phase = string.IsNullOrEmpty(_state.Phase)
                ? "未应用"
                : _state.Phase == "night" ? "夜晚" : "白天";
        }

        var data = CreateIconData(Native.NIF_TIP | Native.NIF_SHOWTIP, $"Dusk · {mode} · {phase}");
        Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref data);
    }

    private void ShowSettings() => LaunchUi("--settings");

    private void OpenTrayMenu()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if ((DateTime.UtcNow - _lastMenuRequest) < TimeSpan.FromMilliseconds(250)) return;
        _lastMenuRequest = DateTime.UtcNow;

        var captureWindow = Native.GetForegroundWindow().ToInt64();
        if (TryGetIconRect(out var x, out var y, out var width, out var height))
        {
            LaunchUiBackground($"--menu-at={x},{y} --menu-icon={width},{height} --capture-hwnd={captureWindow}");
            return;
        }

        if (Native.GetCursorPos(out var cursor))
            LaunchUiBackground($"--menu-at={cursor.X},{cursor.Y} --capture-hwnd={captureWindow}");
    }

    private void LaunchUiBackground(string arguments) => _ = Task.Run(() => LaunchUi(arguments));

    private bool TryGetIconRect(out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        try
        {
            var id = new Native.NOTIFYICONIDENTIFIER
            {
                cbSize = (uint)Marshal.SizeOf<Native.NOTIFYICONIDENTIFIER>(),
                hWnd = _hwnd,
                uID = IconId,
                guidItem = TrayIconGuid
            };
            var hr = Native.Shell_NotifyIconGetRect(ref id, out var rect);
            if (hr < 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                // Some shells identify legacy icons only by hWnd/uID.
                id.guidItem = Guid.Empty;
                hr = Native.Shell_NotifyIconGetRect(ref id, out rect);
            }
            if (hr < 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;

            x = rect.Left;
            y = rect.Top;
            width = rect.Right - rect.Left;
            height = rect.Bottom - rect.Top;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void LaunchUi(string arguments)
    {
        try
        {
            var executable = Path.Combine(AppContext.BaseDirectory, "Dusk.App.exe");
            if (!File.Exists(executable))
            {
                Log.Error("UI executable not found: " + executable);
                return;
            }

            Native.SetForegroundWindow(_hwnd);
            using var process = Process.Start(new ProcessStartInfo(executable, arguments)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false
            });
            if (process is not null)
                Native.AllowSetForegroundWindow((uint)process.Id);
        }
        catch (Exception ex)
        {
            Log.Error("UI launch failed: " + ex);
        }
    }

    private async Task RefreshLocationIfNeededAsync()
    {
        bool shouldRefresh;
        lock (_applyLock)
        {
            shouldRefresh = _settings.AutoSwitchEnabled &&
                            _settings.ScheduleMode == ScheduleMode.SystemLocation &&
                            _settings.HasSystemLocation &&
                            _settings.SystemLocationUpdatedUtc is { } updated &&
                            DateTimeOffset.UtcNow - updated >= LocationCacheLifetime;
        }

        if (!shouldRefresh || Interlocked.Exchange(ref _locationRefreshRunning, 1) != 0)
            return;

        try
        {
            using var cancellation = new CancellationTokenSource(LocationTimeout);
            var geolocator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var position = await geolocator.GetGeopositionAsync().AsTask(cancellation.Token);

            var updated = Store.MergeSystemLocation(
                position.Coordinate.Point.Position.Latitude,
                position.Coordinate.Point.Position.Longitude,
                DateTimeOffset.UtcNow);
            lock (_applyLock)
            {
                _settings = updated;
            }

            Tick(force: true);
        }
        catch (OperationCanceledException)
        {
            Log.Warn("agent location refresh timed out");
        }
        catch (Exception ex)
        {
            Log.Warn("agent location refresh failed: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _locationRefreshRunning, 0);
        }
    }

    private static void SeedWallpapers()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Wallpaper.HasImages(Paths.DayFolder))
        {
            var source = Path.Combine(windows, "Web", "Wallpaper", "Spotlight", "img14.jpg");
            if (File.Exists(source)) File.Copy(source, Path.Combine(Paths.DayFolder, "day.jpg"), true);
        }

        if (!Wallpaper.HasImages(Paths.NightFolder))
        {
            var source = Path.Combine(windows, "Web", "Wallpaper", "Windows", "img19.jpg");
            if (File.Exists(source)) File.Copy(source, Path.Combine(Paths.NightFolder, "night.jpg"), true);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;

        if (_stopEvent != IntPtr.Zero)
            Native.SetEvent(_stopEvent);
        if (_timer != IntPtr.Zero)
            Native.CancelWaitableTimer(_timer);

        if (_timerThread is { IsAlive: true })
            _timerThread.Join(TimeSpan.FromSeconds(5));
        var timerStopped = _timerThread is not { IsAlive: true };

        if (_iconAdded && _hwnd != IntPtr.Zero)
        {
            var data = CreateIconData(0, "Dusk");
            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref data);
        }
        _iconAdded = false;

        if (_hIcon != IntPtr.Zero && _ownsIcon)
            Native.DestroyIcon(_hIcon);
        _hIcon = IntPtr.Zero;

        // Never close a handle while the timer thread may still be waiting on it.
        // If shutdown unexpectedly stalls, process termination reclaims the handles.
        if (timerStopped)
        {
            if (_hwnd != IntPtr.Zero)
            {
                Native.DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            if (_timer != IntPtr.Zero)
            {
                Native.CloseHandle(_timer);
                _timer = IntPtr.Zero;
            }
            if (_stopEvent != IntPtr.Zero)
            {
                Native.CloseHandle(_stopEvent);
                _stopEvent = IntPtr.Zero;
            }
            if (_instance != IntPtr.Zero)
                Native.UnregisterClassEx(WindowClass, _instance);
        }

        _wndProc = null;
        _instanceMutex?.Dispose();
        _instanceMutex = null;
    }
}
