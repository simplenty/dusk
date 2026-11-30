using System.Diagnostics;
using System.Runtime.InteropServices;
using Dusk.Core;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Dusk.App;

/// <summary>
/// WinUI tray menu hosted in a short-lived rounded window. The window itself
/// owns the acrylic surface, so the material is inside the menu rather than on
/// an external popup rectangle.
/// </summary>
internal sealed class TrayMenu : IDisposable
{
    private const double ItemMinHeight = 32;
    private const double ItemFontSize = 14;
    private const double IconSize = 16;
    private const double MenuWidth = 200;
    private static readonly Thickness ItemPadding = new(11, 4, 11, 7);
    private static readonly Thickness ItemMargin = new(4, 2, 4, 2);
    private static readonly Thickness PresenterPadding = new(0, 2, 0, 2);
    private static readonly Thickness SeparatorMargin = new(12, 4, 12, 4);

    private readonly App _app;
    private readonly Window _window;
    private readonly Border _presenter;
    private readonly Grid _root;
    private readonly SolidColorBrush _separatorBrush;
    private readonly Button _autoItem;
    private readonly Button _dayItem;
    private readonly Button _nightItem;
    private readonly Button _settingsItem;
    private readonly Button _exitItem;
    private readonly FontIcon _autoIcon;
    private readonly FontIcon _dayIcon;
    private readonly FontIcon _nightIcon;
    private readonly TextBlock _autoTime;
    private readonly IntPtr _hwnd;
    private Native.WndProc? _windowProc;
    private IntPtr _previousWindowProc;
    private SystemBackdrop? _backdrop;
    private ElementTheme _theme = ElementTheme.Dark;
    private bool _isOpen;
    private bool _closing;
    private bool _disposed;
    private IntPtr _overflowWindow;
    private DispatcherQueueTimer? _foregroundTimer;
    private DateTime _shownAtUtc;
    private bool _hadForeground;
    private int _anchorX;
    private int _anchorY;
    private int _iconWidth;
    private int _iconHeight;

    internal event EventHandler? Closed;

    public TrayMenu(App app)
    {
        _app = app;

        _autoItem = CreateItem("跟随日出日落", "\uE823", "TrayAuto", InvokeAuto, showTime: true);
        _dayItem = CreateItem("固定浅色", "\uE706", "TrayDay", InvokeDay);
        _nightItem = CreateItem("固定深色", "\uE708", "TrayNight", InvokeNight);
        _settingsItem = CreateItem("打开设置…", "\uE713", "TraySettings", InvokeSettings);
        _exitItem = CreateItem("退出", "\uE7E8", "TrayExit", InvokeExit);

        _autoIcon = (FontIcon)((Grid)_autoItem.Content).Children[0];
        _dayIcon = (FontIcon)((Grid)_dayItem.Content).Children[0];
        _nightIcon = (FontIcon)((Grid)_nightItem.Content).Children[0];
        _autoTime = (TextBlock)((Grid)_autoItem.Content).Children[2];
        _autoTime.Foreground = new SolidColorBrush(Color.FromArgb(0xC5, 255, 255, 255));

        _root = new Grid
        {
            Width = MenuWidth,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        for (var i = 0; i < 6; i++)
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // MenuFlyoutItem hover/pressed fills from the WinUI theme resources:
        // SubtleFillColorSecondary (#0FFFFFFF) and Tertiary (#0AFFFFFF).
        var itemOverrides = new ResourceDictionary();
        var darkOverrides = new ResourceDictionary
        {
            ["ButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(0x0F, 255, 255, 255)),
            ["ButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(0x0A, 255, 255, 255))
        };
        var lightOverrides = new ResourceDictionary
        {
            ["ButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(0x09, 0, 0, 0)),
            ["ButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(0x06, 0, 0, 0))
        };
        itemOverrides.ThemeDictionaries["Default"] = darkOverrides;
        itemOverrides.ThemeDictionaries["Light"] = lightOverrides;
        _root.Resources.MergedDictionaries.Add(itemOverrides);

        _root.Children.Add(_autoItem);
        _root.Children.Add(_dayItem);
        _root.Children.Add(_nightItem);
        Grid.SetRow(_dayItem, 1);
        Grid.SetRow(_nightItem, 2);

        _separatorBrush = new SolidColorBrush(Color.FromArgb(0x15, 255, 255, 255));
        var separator = new Border
        {
            Height = 1,
            Margin = SeparatorMargin,
            Background = _separatorBrush
        };
        _root.Children.Add(separator);
        Grid.SetRow(separator, 3);

        _root.Children.Add(_settingsItem);
        _root.Children.Add(_exitItem);
        Grid.SetRow(_settingsItem, 4);
        Grid.SetRow(_exitItem, 5);

        _presenter = new Border
        {
            Padding = PresenterPadding,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255)),
            Child = _root
        };
        _window = new Window { Content = _presenter };
        _hwnd = WindowNative.GetWindowHandle(_window);
        _window.Closed += OnWindowClosed;
        HookWindowProc();

        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.IsShownInSwitchers = false;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }

        EnableRoundedCorners();
    }

    public bool IsOpen => _isOpen && !_disposed;

    public void Show(AppState state, Settings settings, int x, int y,
        int iconWidth = 0, int iconHeight = 0, IntPtr overflowWindow = default)
    {
        if (_disposed) return;

        _theme = Theme.IsLight() ? ElementTheme.Light : ElementTheme.Dark;
        _root.RequestedTheme = _theme;
        _presenter.BorderBrush = new SolidColorBrush(_theme == ElementTheme.Light
            ? Color.FromArgb(0x14, 0, 0, 0)
            : Color.FromArgb(0x1A, 255, 255, 255));
        _separatorBrush.Color = _theme == ElementTheme.Light
            ? Color.FromArgb(0x0F, 0, 0, 0)
            : Color.FromArgb(0x15, 255, 255, 255);
        _autoTime.Foreground = new SolidColorBrush(_theme == ElementTheme.Light
            ? Color.FromArgb(0x9E, 0, 0, 0)
            : Color.FromArgb(0xC5, 255, 255, 255));
        _anchorX = x;
        _anchorY = y;
        _iconWidth = iconWidth;
        _iconHeight = iconHeight;
        UpdateItems(state, settings);

        var scale = Native.GetDpiForWindow(_hwnd) / 96.0;
        _presenter.Measure(new Windows.Foundation.Size(MenuWidth + 2, double.PositiveInfinity));
        var contentWidth = Math.Ceiling(_presenter.DesiredSize.Width);
        var contentHeight = Math.Ceiling(_presenter.DesiredSize.Height);
        var bounds = GetMenuBounds(scale, contentWidth, contentHeight);
        _window.AppWindow.MoveAndResize(bounds);
        // Removing the non-client band changes the client size; nudge the window
        // once so WinUI re-lays out the content island against the new client.
        _window.AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width + 1, bounds.Height));
        _window.AppWindow.MoveAndResize(bounds);
        _presenter.UpdateLayout();
        _overflowWindow = HideOverflowFlyout(overflowWindow);
        _isOpen = true;
        _hadForeground = false;
        _shownAtUtc = DateTime.UtcNow;
        _window.Activate();
        _window.AppWindow.Show();
        ApplyAcrylicBackdrop();
        ForceForeground(_hwnd);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        StartForegroundMonitor();
    }

    private void StartForegroundMonitor()
    {
        _foregroundTimer?.Stop();
        _foregroundTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _foregroundTimer.Interval = TimeSpan.FromMilliseconds(50);
        _foregroundTimer.IsRepeating = true;
        _foregroundTimer.Tick += (_, _) =>
        {
            if (!_isOpen || _disposed || _closing)
            {
                _foregroundTimer.Stop();
                return;
            }

            var elapsed = DateTime.UtcNow - _shownAtUtc;
            if (_overflowWindow != IntPtr.Zero && elapsed < TimeSpan.FromSeconds(2))
            {
                // Explorer can pop a tooltip for the overflow icon after the
                // flyout is hidden; it would float above the menu.
                HideOverflowPopups(_overflowWindow);
            }

            if (Native.GetForegroundWindow() == _hwnd)
            {
                _hadForeground = true;
                return;
            }

            if (_hadForeground)
            {
                // Native menus dismiss on the first click outside. The small
                // delay covers activation changes while the tray flyout closes.
                if (elapsed > TimeSpan.FromMilliseconds(300)) Hide();
            }
            else if (elapsed > TimeSpan.FromSeconds(2))
            {
                Hide();
            }
        };
        _foregroundTimer.Start();
    }

    public void Hide()
    {
        if (_disposed || _closing) return;
        _closing = true;
        _foregroundTimer?.Stop();
        _foregroundTimer = null;
        _overflowWindow = IntPtr.Zero;
        try { _window.Close(); } catch { _closing = false; }
    }

    private RectInt32 GetMenuBounds(double scale, double contentWidth, double contentHeight)
    {
        var area = DisplayArea.GetFromPoint(new PointInt32(_anchorX, _anchorY), DisplayAreaFallback.Nearest);
        var work = area.WorkArea;
        var width = (int)Math.Round(contentWidth * scale);
        var height = (int)Math.Round(contentHeight * scale);

        var x = _iconWidth > 0 ? _anchorX + _iconWidth - width : _anchorX - width;
        var y = _iconHeight > 0 ? _anchorY - height : _anchorY - height;
        if (y < work.Y) y = _anchorY + _iconHeight;

        x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - width));
        y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - height));
        return new RectInt32(x, y, width, height);
    }

    private void EnableRoundedCorners()
    {
        const int DwmwaWindowCornerPreference = 33;
        const int DwmwcpRound = 2;
        var preference = DwmwcpRound;
        Native.DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference,
            ref preference, sizeof(int));
    }

    private void HookWindowProc()
    {
        _windowProc = WindowProc;
        _previousWindowProc = Native.SetWindowLongPtr(_hwnd, Native.GWLP_WNDPROC,
            Marshal.GetFunctionPointerForDelegate(_windowProc));
        if (_previousWindowProc == IntPtr.Zero)
            throw new InvalidOperationException("Could not subclass the tray menu window.");
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WmActivate = 0x0006;
        const uint WmNcPaint = 0x0085;
        const uint WmNcCalcSize = 0x0083;
        var result = _previousWindowProc == IntPtr.Zero
            ? Native.DefWindowProc(hwnd, msg, wParam, lParam)
            : Native.CallWindowProc(_previousWindowProc, hwnd, msg, wParam, lParam);
        if (msg == WmNcPaint)
        {
            PaintNonClientBand(hwnd);
        }
        else if (msg == WmNcCalcSize && wParam != IntPtr.Zero)
        {
            Native.GetWindowRect(hwnd, out var window);
            var parameters = Marshal.PtrToStructure<Native.NCCALCSIZE_PARAMS>(lParam);
            parameters.rgrc0 = window;
            Marshal.StructureToPtr(parameters, lParam, false);
            return IntPtr.Zero;
        }
        else if (msg == WmActivate)
        {
            var state = wParam.ToInt32() & 0xFFFF;
            if (state != 0)
            {
                _hadForeground = true;
            }
            else if (_isOpen && !_closing && _hadForeground &&
                     DateTime.UtcNow - _shownAtUtc > TimeSpan.FromMilliseconds(300))
            {
                // Dismiss as soon as another window takes activation, like a
                // native context menu, instead of waiting for the poll timer.
                DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() => Hide());
            }
        }
        return result;
    }

    private void PaintNonClientBand(IntPtr hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var window)) return;
        if (!Native.GetClientRect(hwnd, out var client)) return;
        var origin = new Native.POINT();
        if (!Native.ClientToScreen(hwnd, ref origin)) return;

        var hdc = Native.GetWindowDC(hwnd);
        if (hdc == IntPtr.Zero) return;

        // DWM paints the thin non-client band with the window background, which
        // leaves a bright hairline around the acrylic. Fill the whole band with
        // the material tint so the edge stays dark.
        var brush = Native.CreateSolidBrush(
            _theme == ElementTheme.Light ? 0x00F2F2F2 : 0x002C2C2C);
        try
        {
            var width = window.Right - window.Left;
            var height = window.Bottom - window.Top;
            var left = origin.X - window.Left;
            var top = origin.Y - window.Top;
            var right = left + client.Right;
            var bottom = top + client.Bottom;

            FillBand(hdc, brush, 0, 0, width, top);
            FillBand(hdc, brush, 0, bottom, width, height);
            FillBand(hdc, brush, 0, top, left, bottom);
            FillBand(hdc, brush, right, top, width, bottom);
        }
        finally
        {
            Native.DeleteObject(brush);
            Native.ReleaseDC(hwnd, hdc);
        }
    }

    private static void FillBand(IntPtr hdc, IntPtr brush, int left, int top, int right, int bottom)
    {
        if (right <= left || bottom <= top) return;
        var rect = new Native.RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        Native.FillRect(hdc, ref rect, brush);
    }

    private void ApplyWindowBorder()
    {
        // The non-client band is removed via WM_NCCALCSIZE; the 1px border is
        // drawn by the XAML presenter instead, like MenuFlyoutPresenter.
        const int DwmwaBorderColor = 34;
        var color = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        Native.DwmSetWindowAttribute(_hwnd, DwmwaBorderColor,
            ref color, sizeof(int));
    }

    private void ApplyAcrylicBackdrop()
    {
        try
        {
            // WinUI paints an opaque surface behind the visual tree; the system
            // acrylic backdrop replaces that surface with the real DWM material,
            // including the dark luminosity layer that keeps the menu readable
            // even over a white page.
            _backdrop = new DuskAcrylicBackdrop(_theme == ElementTheme.Light);
            _window.SystemBackdrop = _backdrop;
            ApplyWindowBorder();
        }
        catch (Exception ex)
        {
            Log.Warn("menu backdrop failed: " + ex.Message);
            UseSolidBackground();
        }
    }

    private void UseSolidBackground()
    {
        _root.Background = new SolidColorBrush(_theme == ElementTheme.Light
            ? Color.FromArgb(255, 249, 249, 249)
            : Color.FromArgb(255, 32, 32, 32));
        ApplyWindowBorder();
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

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (!_isOpen) return;
        _isOpen = false;
        _closing = false;
        if (!_disposed) Closed?.Invoke(this, EventArgs.Empty);
    }

    private void InvokeAuto()
    {
        _app.SetModeFromTray(automatic: true);
        Hide();
    }

    private void InvokeDay()
    {
        _app.SetModeFromTray(automatic: false, pinned: "day");
        Hide();
    }

    private void InvokeNight()
    {
        _app.SetModeFromTray(automatic: false, pinned: "night");
        Hide();
    }

    private void InvokeSettings()
    {
        _app.RequestSettings();
        Hide();
    }

    private void InvokeExit()
    {
        _app.RequestExit();
        Hide();
    }

    private void UpdateItems(AppState state, Settings settings)
    {
        var pinnedNight = string.Equals(settings.Pinned, "night", StringComparison.OrdinalIgnoreCase);
        _autoIcon.Glyph = settings.AutoSwitchEnabled ? "\uE73E" : "\uE823";
        _dayIcon.Glyph = !settings.AutoSwitchEnabled && !pinnedNight ? "\uE73E" : "\uE706";
        _nightIcon.Glyph = !settings.AutoSwitchEnabled && pinnedNight ? "\uE73E" : "\uE708";
        _autoTime.Text = settings.AutoSwitchEnabled && state.NextEventUtc is { } utc
            ? TimeZoneInfo.ConvertTime(utc, settings.ResolveTimeZone()).ToString("HH:mm")
            : string.Empty;
        _autoTime.Visibility = string.IsNullOrEmpty(_autoTime.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static IntPtr HideOverflowFlyout(IntPtr hwnd)
    {
        var overflow = IsOverflowWindow(hwnd) ? hwnd : FindOverflowWindow();
        if (overflow == IntPtr.Zero) return IntPtr.Zero;

        // Explorer leaves the overflow flyout open under the app's menu. If it
        // stays open but inactive, the next click on the icon is consumed just
        // activating the flyout, which makes re-opening the menu feel like it
        // needs several clicks. Dismiss it the way a native tray menu does.
        HideOverflowPopups(overflow);
        Native.ShowWindow(overflow, Native.SW_HIDE);
        HideOverflowPopups(overflow);
        return overflow;
    }

    private static void HideOverflowPopups(IntPtr owner)
    {
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.GetWindow(hwnd, Native.GW_OWNER) != owner) return true;
            if (!Native.IsWindowVisible(hwnd)) return true;
            Native.ShowWindow(hwnd, Native.SW_HIDE);
            return true;
        }, IntPtr.Zero);
    }

    private static bool IsOverflowWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var name = new System.Text.StringBuilder(256);
        Native.GetClassName(hwnd, name, name.Capacity);
        if (!name.ToString().Contains("TopLevelWindowForOverflowXamlIsland",
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Native.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0 || processId > int.MaxValue) return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr FindOverflowWindow()
    {
        var found = IntPtr.Zero;
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd)) return true;
            if (!IsOverflowWindow(hwnd)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static Button CreateItem(string text, string glyph, string automationId,
        Action action, bool showTime = false)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = IconSize };
        var label = new TextBlock
        {
            Text = text,
            FontSize = ItemFontSize,
            VerticalAlignment = VerticalAlignment.Center
        };
        var time = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = new SolidColorBrush(Color.FromArgb(170, 128, 128, 128)),
            Visibility = showTime ? Visibility.Visible : Visibility.Collapsed
        };

        var content = new Grid { ColumnSpacing = 0 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(IconSize) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(icon);
        label.Margin = new Thickness(12, 0, 0, 0);
        content.Children.Add(label);
        Grid.SetColumn(label, 1);
        time.Margin = new Thickness(8, 0, 0, 0);
        content.Children.Add(time);
        Grid.SetColumn(time, 2);

        var button = new Button
        {
            Content = content,
            MinHeight = ItemMinHeight,
            Padding = ItemPadding,
            Margin = ItemMargin,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetAutomationId(button, automationId);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Closed = null;
        _isOpen = false;
        _closing = true;
        _foregroundTimer?.Stop();
        _foregroundTimer = null;
        _overflowWindow = IntPtr.Zero;
        try { _window.SystemBackdrop = null; } catch { }
        _backdrop = null;
        try { _window.Close(); } catch { }
    }

    private sealed class DuskAcrylicBackdrop : SystemBackdrop
    {
        private readonly bool _light;
        private DesktopAcrylicController? _controller;

        public DuskAcrylicBackdrop(bool light) => _light = light;

        protected override void OnTargetConnected(
            ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            if (_controller is not null) return;
            if (!DesktopAcrylicController.IsSupported()) return;

            var configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
            configuration.IsInputActive = true;
            configuration.Theme = _light
                ? SystemBackdropTheme.Light
                : SystemBackdropTheme.Dark;

            // High luminosity mirrors the native transient acrylic: the menu
            // stays dark over a white page instead of turning washed-out gray.
            _controller = new DesktopAcrylicController
            {
                Kind = DesktopAcrylicKind.Base,
                TintColor = _light
                    ? Color.FromArgb(255, 249, 249, 249)
                    : Color.FromArgb(255, 44, 44, 44),
                TintOpacity = _light ? 0.25f : 0.2f,
                LuminosityOpacity = _light ? 0.9f : 0.95f,
                FallbackColor = _light
                    ? Color.FromArgb(255, 249, 249, 249)
                    : Color.FromArgb(255, 32, 32, 32)
            };
            _controller.SetSystemBackdropConfiguration(configuration);
            _controller.AddSystemBackdropTarget(connectedTarget);
        }

        protected override void OnTargetDisconnected(
            ICompositionSupportsSystemBackdrop connectedTarget)
        {
            _controller?.Dispose();
            _controller = null;
            base.OnTargetDisconnected(connectedTarget);
        }
    }
}
