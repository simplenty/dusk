using System.Diagnostics;
using Dusk.Core;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Globalization.NumberFormatting;
using Windows.UI;
using WinRT.Interop;

namespace Dusk.App;

public sealed partial class MainWindow : Window
{
    private readonly App _app;
    private readonly DispatcherQueueTimer _saveTimer;
    private bool _loading = true;
    private bool _savePending;
    private bool _updatingAutoStart;
    private bool _updatingSchedulePreview;
    private bool _coordinatesLoaded;
    private bool _fixedTimeLoaded;

    public static bool IsChecked(bool? value) => value == true;

    // x:Load codegen calls FindName on the XAML root. WinUI 3 Window does not
    // expose that method, so route it through the root FrameworkElement.
    public object FindName(string name) => RootLayout.FindName(name);

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();

        Title = "Dusk 设置";
        SystemBackdrop = MicaController.IsSupported()
            ? new MicaBackdrop { Kind = MicaKind.Base }
            : new DesktopAcrylicBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(WindowTitleBar);

        WindowTitleBar.ActualThemeChanged += ApplySystemThemeToCaptionButtons;
        ApplySystemThemeToCaptionButtons(WindowTitleBar, new object());
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnClosed;

        SetWindowIcon();
        ResizeDip(840, 720);

        _saveTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(400);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += OnSaveTimerTick;

        RefreshStatus();
        RefreshWallpaperSummary();

        RootLayout.Loaded += OnRootLoaded;

        // ScrollViewer measures its content with infinite width, so stretching alone
        // never works: give the page an explicit width instead.
        ContentScroll.SizeChanged += (_, _) => LayoutContent();
        LayoutContent();

        // Keep the page at the top; the expander otherwise pulls focus downwards.
        ContentScroll.ChangeView(null, 0, null, true);
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (!_loading) return;

        // Populate controls only after their templates are ready so SelectedIndex
        // updates the visible selection reliably.
        Load();
        UpdateModePresentation();
        UpdateSchedulePresentation();

        // Control templates can raise change events while the first layout pass is
        // settling. Subscribe only after the visual tree is ready so opening the
        // window never causes an unnecessary save or theme application.
        _loading = false;
        ModeSelector.SelectionChanged += OnSettingChanged;
        AutoWallpaper.Toggled += OnSettingChanged;
        AutoTheme.Toggled += OnSettingChanged;
        AutoStart.Toggled += OnAutoStartChanged;
        SunriseOffset.ValueChanged += OnNumberChanged;
        SunsetOffset.ValueChanged += OnNumberChanged;
    }

    private void OnSystemLocationCardLoaded(object sender, RoutedEventArgs e) =>
        RefreshScheduleSummary();

    private void OnCoordinatesCardLoaded(object sender, RoutedEventArgs e)
    {
        if (_coordinatesLoaded) return;
        _coordinatesLoaded = true;
        Latitude.Value = Settings.Latitude;
        Longitude.Value = Settings.Longitude;
        Latitude.ValueChanged += OnNumberChanged;
        Longitude.ValueChanged += OnNumberChanged;
        RefreshScheduleSummary();
    }

    private void OnFixedTimeEditorLoaded(object sender, RoutedEventArgs e)
    {
        if (_fixedTimeLoaded) return;
        _fixedTimeLoaded = true;
        var timeFormatter = new DecimalFormatter
        {
            IntegerDigits = 2,
            FractionDigits = 0,
            IsDecimalPointAlwaysDisplayed = false,
            IsGrouped = false,
            NumeralSystem = "latn"
        };
        FixedSunriseHour.NumberFormatter = timeFormatter;
        FixedSunriseMinute.NumberFormatter = timeFormatter;
        FixedSunsetHour.NumberFormatter = timeFormatter;
        FixedSunsetMinute.NumberFormatter = timeFormatter;

        _updatingSchedulePreview = true;
        SetFixedTime(FixedSunriseHour, FixedSunriseMinute, Settings.FixedSunriseMinutes);
        SetFixedTime(FixedSunsetHour, FixedSunsetMinute, Settings.FixedSunsetMinutes);
        _updatingSchedulePreview = false;

        FixedSunriseHour.ValueChanged += OnNumberChanged;
        FixedSunriseMinute.ValueChanged += OnNumberChanged;
        FixedSunsetHour.ValueChanged += OnNumberChanged;
        FixedSunsetMinute.ValueChanged += OnNumberChanged;
        RefreshScheduleSummary();
    }

    private void LayoutContent()
    {
        var available = ContentScroll.ActualWidth - ContentScroll.Padding.Left - ContentScroll.Padding.Right;
        if (available <= 0) available = 780;
        ContentPanel.Width = Math.Min(780, available);
    }

    private void ResizeDip(int width, int height)
    {
        var scale = Math.Max(1.0, Native.GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(720 * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(560 * scale);
        }

        var px = new Windows.Graphics.SizeInt32(
            (int)Math.Round(width * scale),
            (int)Math.Round(height * scale));
        AppWindow.Resize(px);

        var work = DisplayArea
            .GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)
            .WorkArea;

        AppWindow.Move(new Windows.Graphics.PointInt32(
            work.X + Math.Max(0, (work.Width - px.Width) / 2),
            work.Y + Math.Max(0, (work.Height - px.Height) / 2)));
    }

    private void SetWindowIcon()
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
    }

    private void ApplySystemThemeToCaptionButtons(FrameworkElement sender, object args)
    {
        var dark = sender.ActualTheme == ElementTheme.Dark;
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;

        // Windows 10 does not expose AppWindowTitleBar color customization.
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            var value = dark ? 1 : 0;
            Native.DwmSetWindowAttribute(
                WindowNative.GetWindowHandle(this),
                Native.DWMWA_USE_IMMERSIVE_DARK_MODE,
                ref value,
                sizeof(int));
            return;
        }

        var foreground = dark
            ? Color.FromArgb(255, 243, 243, 243)
            : Color.FromArgb(255, 32, 32, 32);
        var inactiveForeground = dark
            ? Color.FromArgb(255, 125, 125, 125)
            : Color.FromArgb(255, 145, 145, 145);
        var hoverBackground = dark
            ? Color.FromArgb(18, 255, 255, 255)
            : Color.FromArgb(15, 0, 0, 0);
        var pressedBackground = dark
            ? Color.FromArgb(28, 255, 255, 255)
            : Color.FromArgb(24, 0, 0, 0);

        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = ResolveThemeColor("SystemControlPageTextBaseHighBrush", foreground);
        titleBar.ButtonHoverForegroundColor = ResolveThemeColor("SystemControlForegroundBaseHighBrush", foreground);
        titleBar.ButtonPressedForegroundColor = ResolveThemeColor("SystemControlForegroundBaseHighBrush", foreground);
        titleBar.ButtonInactiveForegroundColor = ResolveThemeColor("SystemControlForegroundChromeDisabledLowBrush", inactiveForeground);

        titleBar.ButtonHoverBackgroundColor = ResolveThemeColor("SystemControlBackgroundListLowBrush", hoverBackground);
        titleBar.ButtonPressedBackgroundColor = ResolveThemeColor("SystemControlBackgroundListMediumBrush", pressedBackground);
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
    }

    private static Color ResolveThemeColor(string resourceKey, Color fallback)
    {
        return Application.Current.Resources.TryGetValue(resourceKey, out var value) &&
               value is SolidColorBrush brush
            ? brush.Color
            : fallback;
    }

    private Settings Settings => _app.Settings;

    private void Load()
    {
        ModeSelector.SelectedIndex = Settings.AutoSwitchEnabled
            ? 0
            : string.Equals(Settings.Pinned, "day", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        AutoWallpaper.IsOn = Settings.AutoApplyWallpaper;
        AutoTheme.IsOn = Settings.AutoApplyTheme;
        AutoStart.IsOn = Startup.IsEnabled;
        SystemLocationRadio.IsChecked = Settings.ScheduleMode == ScheduleMode.SystemLocation;
        CoordinatesRadio.IsChecked = Settings.ScheduleMode == ScheduleMode.Coordinates;
        FixedTimeRadio.IsChecked = Settings.ScheduleMode == ScheduleMode.FixedTime;
        SunriseOffset.Value = Settings.SunriseOffsetMinutes;
        SunsetOffset.Value = Settings.SunsetOffsetMinutes;
    }

    public void RefreshStatus()
    {
        var hasPhase = !string.IsNullOrEmpty(_app.State.Phase);
        var phase = _app.State.Phase == "day" ? "白天" : "夜晚";
        PhaseIcon.Visibility = hasPhase ? Visibility.Visible : Visibility.Collapsed;
        PhaseIcon.Glyph = phase == "白天" ? "\uE706" : "\uE708";
        PhaseText.Text = hasPhase ? $"当前为{phase}" : "尚未应用外观";

        NextEventText.Text = Settings.AutoSwitchEnabled
            ? Settings.ScheduleMode == ScheduleMode.SystemLocation && !Settings.HasSystemLocation
                ? "等待系统定位…"
                : _app.State.NextEventUtc is { } utc
                    ? $"下次切换：{TimeZoneInfo.ConvertTime(utc, Settings.ResolveTimeZone()):M月d日 HH:mm}"
                    : "正在计算下次切换时间…"
            : hasPhase ? $"固定为{phase}，自动切换已关闭" : "自动切换已关闭，尚未修改外观";
    }

    private void UpdateModePresentation()
    {
        var automatic = ModeSelector.SelectedIndex == 0;
        AutoSettings.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
    }

    private ScheduleMode SelectedScheduleMode
    {
        get
        {
            if (SystemLocationRadio.IsChecked == true) return ScheduleMode.SystemLocation;
            if (FixedTimeRadio.IsChecked == true) return ScheduleMode.FixedTime;
            return ScheduleMode.Coordinates;
        }
    }

    private void UpdateSchedulePresentation()
    {
        var mode = SelectedScheduleMode;
        var systemLocation = mode == ScheduleMode.SystemLocation;
        LocationWarningInfoBar.Visibility = systemLocation ? Visibility.Visible : Visibility.Collapsed;
        OffsetsCard.Visibility = mode == ScheduleMode.FixedTime ? Visibility.Collapsed : Visibility.Visible;
        RefreshScheduleSummary();
    }

    internal void RefreshScheduleSummary()
    {
        var mode = SelectedScheduleMode;
        var latitude = Latitude is { } latitudeBox && !double.IsNaN(latitudeBox.Value)
            ? latitudeBox.Value
            : Settings.Latitude;
        var longitude = Longitude is { } longitudeBox && !double.IsNaN(longitudeBox.Value)
            ? longitudeBox.Value
            : Settings.Longitude;
        LocationSummary.Text = mode switch
        {
            ScheduleMode.SystemLocation => Settings.HasSystemLocation
                ? $"系统定位 · {FormatCoordinate(Settings.SystemLatitude!.Value, "N", "S")} · " +
                  $"{FormatCoordinate(Settings.SystemLongitude!.Value, "E", "W")}"
                : "系统定位 · 尚未获取位置",
            ScheduleMode.FixedTime =>
                $"固定时间 · {FormatSelectedTime(FixedSunriseHour, FixedSunriseMinute, Settings.FixedSunriseMinutes)} / " +
                $"{FormatSelectedTime(FixedSunsetHour, FixedSunsetMinute, Settings.FixedSunsetMinutes)}",
            _ => $"固定经纬度 · {FormatCoordinate(latitude, "N", "S")} · " +
                 $"{FormatCoordinate(longitude, "E", "W")}"
        };

        if (SystemLocationStatus is { } status)
        {
            status.Text = Settings.HasSystemLocation
                ? $"{FormatCoordinate(Settings.SystemLatitude!.Value, "N", "S")} · " +
                  $"{FormatCoordinate(Settings.SystemLongitude!.Value, "E", "W")}"
                : "尚未获取系统位置，请确认 Windows 位置服务已开启。";
        }
        if (SystemLocationNextUpdateText is { } nextUpdate)
        {
            nextUpdate.Text = Settings.SystemLocationUpdatedUtc is { } updated
                ? $"更新于 {TimeZoneInfo.ConvertTime(updated, Settings.ResolveTimeZone()):M月d日 HH:mm} · 每 24 小时刷新"
                : "尚未更新";
        }

        LocationWarningInfoBar.IsOpen = mode == ScheduleMode.SystemLocation && !Settings.HasSystemLocation;
        UpdateScheduleTimes();
    }

    private void UpdateScheduleTimes()
    {
        _updatingSchedulePreview = true;
        try
        {
            var mode = SelectedScheduleMode;
            if (mode == ScheduleMode.FixedTime)
            {
                ScheduleTimePreview.Visibility = Visibility.Collapsed;
                if (FixedSunriseHour is { } sunriseHourControl) sunriseHourControl.IsEnabled = true;
                if (FixedSunriseMinute is { } sunriseMinuteControl) sunriseMinuteControl.IsEnabled = true;
                if (FixedSunsetHour is { } sunsetHourControl) sunsetHourControl.IsEnabled = true;
                if (FixedSunsetMinute is { } sunsetMinuteControl) sunsetMinuteControl.IsEnabled = true;
                return;
            }

            ScheduleTimePreview.Visibility = Visibility.Visible;
            if (FixedSunriseHour is { } fixedSunriseHourControl) fixedSunriseHourControl.IsEnabled = false;
            if (FixedSunriseMinute is { } fixedSunriseMinuteControl) fixedSunriseMinuteControl.IsEnabled = false;
            if (FixedSunsetHour is { } fixedSunsetHourControl) fixedSunsetHourControl.IsEnabled = false;
            if (FixedSunsetMinute is { } fixedSunsetMinuteControl) fixedSunsetMinuteControl.IsEnabled = false;

            double latitude;
            double longitude;
            if (mode == ScheduleMode.SystemLocation)
            {
                if (!Settings.HasSystemLocation)
                {
                    SetPreviewTimeText(SunrisePreviewText, null);
                    SetPreviewTimeText(SunsetPreviewText, null);
                    return;
                }

                latitude = Settings.SystemLatitude!.Value;
                longitude = Settings.SystemLongitude!.Value;
            }
            else
            {
                latitude = Latitude is { } latitudeBox && !double.IsNaN(latitudeBox.Value)
                    ? latitudeBox.Value
                    : Settings.Latitude;
                longitude = Longitude is { } longitudeBox && !double.IsNaN(longitudeBox.Value)
                    ? longitudeBox.Value
                    : Settings.Longitude;
            }

            var timeZone = Settings.ResolveTimeZone();
            var today = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone).DateTime);
            var solar = Solar.Compute(today, latitude, longitude);
            SetPreviewTimeText(SunrisePreviewText,
                ToTimeOfDay(solar.SunriseUtc, Settings.SunriseOffsetMinutes, timeZone));
            SetPreviewTimeText(SunsetPreviewText,
                ToTimeOfDay(solar.SunsetUtc, Settings.SunsetOffsetMinutes, timeZone));
        }
        finally
        {
            _updatingSchedulePreview = false;
        }
    }

    private static TimeSpan? ToTimeOfDay(DateTimeOffset? utc, int offsetMinutes, TimeZoneInfo timeZone) =>
        PhaseEngine.AdjustSolarEvent(utc, offsetMinutes, timeZone) is { } adjusted
            ? adjusted.DateTime.TimeOfDay
            : null;

    private static void SetFixedTime(NumberBox hour, NumberBox minute, int totalMinutes)
    {
        hour.Value = totalMinutes / 60;
        minute.Value = totalMinutes % 60;
    }

    private static void SetPreviewTimeText(TextBlock target, TimeSpan? time) =>
        target.Text = time is { } selected ? selected.ToString(@"hh\:mm") : "--:--";

    private void OnScheduleSourceChecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        OnSettingChanged(sender, e);
    }

    private static string FormatSelectedTime(NumberBox? hour, NumberBox? minute, int fallbackMinutes)
    {
        var hourValue = hour is null || double.IsNaN(hour.Value) ? fallbackMinutes / 60 : (int)hour.Value;
        var minuteValue = minute is null || double.IsNaN(minute.Value) ? fallbackMinutes % 60 : (int)minute.Value;
        return $"{hourValue:00}:{minuteValue:00}";
    }

    private static string FormatCoordinate(double value, string positive, string negative) =>
        $"{Math.Abs(value):0.####}°{(value >= 0 ? positive : negative)}";

    private void RefreshWallpaperSummary()
    {
        var day = CountImages(Paths.DayFolder);
        var night = CountImages(Paths.NightFolder);
        WallpaperSummary.Text = $"白天 {day} 张 · 夜晚 {night} 张，支持 JPG、PNG 和 BMP";
    }

    private static int CountImages(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder).Count(file =>
                    Wallpaper.ImageExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    private void OnNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_updatingSchedulePreview) return;
        OnSettingChanged(sender, new RoutedEventArgs());
    }

    private async void OnRefreshLocation(object sender, RoutedEventArgs e)
    {
        if (RefreshLocationButton is { } initialRefreshButton) initialRefreshButton.IsEnabled = false;
        LocationWarningInfoBar.IsOpen = false;
        if (SystemLocationStatus is { } initialStatus) initialStatus.Text = "正在获取系统位置…";
        try
        {
            await _app.RefreshSystemLocationAsync(force: true);
            RefreshScheduleSummary();
            RefreshStatus();
            HideError();
        }
        catch (Exception ex)
        {
            Log.Error("location refresh failed: " + ex);
            if (SystemLocationStatus is { } errorStatus) errorStatus.Text = ex.Message;
            LocationWarningInfoBar.Message = ex.Message;
            LocationWarningInfoBar.IsOpen = true;
        }
        finally
        {
            if (RefreshLocationButton is { } finalRefreshButton) finalRefreshButton.IsEnabled = true;
        }
    }

    private async Task RefreshSystemLocationAfterSaveAsync()
    {
        LocationWarningInfoBar.IsOpen = false;
        try
        {
            await _app.RefreshSystemLocationAsync();
            RefreshScheduleSummary();
            RefreshStatus();
            HideError();
        }
        catch (Exception ex)
        {
            Log.Error("location refresh failed: " + ex);
            if (SystemLocationStatus is { } status) status.Text = ex.Message;
            LocationWarningInfoBar.Message = ex.Message;
            LocationWarningInfoBar.IsOpen = true;
        }
    }

    private void OnOpenLocationSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("open location settings failed: " + ex);
            ShowError("无法打开 Windows 位置设置：" + ex.Message);
        }
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _updatingAutoStart) return;

        var enabled = AutoStart.IsOn;
        try
        {
            Startup.SetEnabled(enabled);
            HideError();
        }
        catch (Exception ex)
        {
            Log.Error("startup registration failed: " + ex);
            _updatingAutoStart = true;
            AutoStart.IsOn = !enabled;
            _updatingAutoStart = false;
            ShowError("无法更改开机启动设置：" + ex.Message);
        }
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        HideError();
        UpdateModePresentation();
        UpdateSchedulePresentation();
        _savePending = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private bool Collect()
    {
        var scheduleMode = SelectedScheduleMode;
        double? latitude = null;
        double? longitude = null;
        int? fixedSunrise = null;
        int? fixedSunset = null;
        int sunriseOffset = 0;
        int sunsetOffset = 0;

        if (scheduleMode == ScheduleMode.Coordinates)
        {
            if (Latitude is { } latitudeBox && Longitude is { } longitudeBox)
            {
                latitude = latitudeBox.Value;
                longitude = longitudeBox.Value;
                if (double.IsNaN(latitude.Value) || latitude < -90 || latitude > 90)
                {
                    ShowError("纬度应为 -90 到 90 之间的数值");
                    latitudeBox.Focus(FocusState.Programmatic);
                    return false;
                }

                if (double.IsNaN(longitude.Value) || longitude < -180 || longitude > 180)
                {
                    ShowError("经度应为 -180 到 180 之间的数值");
                    longitudeBox.Focus(FocusState.Programmatic);
                    return false;
                }
            }
            else
            {
                latitude = Settings.Latitude;
                longitude = Settings.Longitude;
            }
        }

        if (scheduleMode == ScheduleMode.FixedTime)
        {
            if (FixedSunriseHour is { } sunriseHourBox &&
                FixedSunriseMinute is { } sunriseMinuteBox &&
                FixedSunsetHour is { } sunsetHourBox &&
                FixedSunsetMinute is { } sunsetMinuteBox)
            {
                var sunriseHour = sunriseHourBox.Value;
                var sunriseMinute = sunriseMinuteBox.Value;
                if (double.IsNaN(sunriseHour) || sunriseHour < 0 || sunriseHour > 23)
                {
                    ShowError("日出小时应为 0 到 23");
                    sunriseHourBox.Focus(FocusState.Programmatic);
                    return false;
                }

                if (double.IsNaN(sunriseMinute) || sunriseMinute < 0 || sunriseMinute > 59)
                {
                    ShowError("日出分钟应为 0 到 59");
                    sunriseMinuteBox.Focus(FocusState.Programmatic);
                    return false;
                }

                var sunsetHour = sunsetHourBox.Value;
                var sunsetMinute = sunsetMinuteBox.Value;
                if (double.IsNaN(sunsetHour) || sunsetHour < 0 || sunsetHour > 23)
                {
                    ShowError("日落小时应为 0 到 23");
                    sunsetHourBox.Focus(FocusState.Programmatic);
                    return false;
                }

                if (double.IsNaN(sunsetMinute) || sunsetMinute < 0 || sunsetMinute > 59)
                {
                    ShowError("日落分钟应为 0 到 59");
                    sunsetMinuteBox.Focus(FocusState.Programmatic);
                    return false;
                }

                fixedSunrise = (int)Math.Round(sunriseHour) * 60 + (int)Math.Round(sunriseMinute);
                fixedSunset = (int)Math.Round(sunsetHour) * 60 + (int)Math.Round(sunsetMinute);
            }
            else
            {
                fixedSunrise = Settings.FixedSunriseMinutes;
                fixedSunset = Settings.FixedSunsetMinutes;
            }
        }
        else
        {
            var sunriseValue = SunriseOffset.Value;
            var sunsetValue = SunsetOffset.Value;
            if (double.IsNaN(sunriseValue) || sunriseValue < -720 || sunriseValue > 720)
            {
                ShowError("日出偏移应为 -720 到 720 分钟");
                SunriseOffset.Focus(FocusState.Programmatic);
                return false;
            }

            if (double.IsNaN(sunsetValue) || sunsetValue < -720 || sunsetValue > 720)
            {
                ShowError("日落偏移应为 -720 到 720 分钟");
                SunsetOffset.Focus(FocusState.Programmatic);
                return false;
            }

            sunriseOffset = (int)Math.Round(sunriseValue);
            sunsetOffset = (int)Math.Round(sunsetValue);
        }

        Settings.AutoSwitchEnabled = ModeSelector.SelectedIndex == 0;
        if (!Settings.AutoSwitchEnabled)
            Settings.Pinned = ModeSelector.SelectedIndex == 1 ? "day" : "night";

        Settings.ScheduleMode = scheduleMode;
        Settings.AutoApplyWallpaper = AutoWallpaper.IsOn;
        Settings.AutoApplyTheme = AutoTheme.IsOn;

        if (latitude is { } lat && longitude is { } lon)
        {
            Settings.Latitude = lat;
            Settings.Longitude = lon;
        }

        if (fixedSunrise is { } sunriseMinutes && fixedSunset is { } sunsetMinutes)
        {
            Settings.FixedSunriseMinutes = sunriseMinutes;
            Settings.FixedSunsetMinutes = sunsetMinutes;
        }

        if (scheduleMode != ScheduleMode.FixedTime)
        {
            Settings.SunriseOffsetMinutes = sunriseOffset;
            Settings.SunsetOffsetMinutes = sunsetOffset;
        }

        return true;
    }

    private void OnSaveTimerTick(object? sender, object e) => _ = SavePendingChanges();

    private bool SavePendingChanges()
    {
        if (!_savePending) return true;
        if (!Collect()) return false;

        try
        {
            _app.SaveAndReconcile();
            _savePending = false;
            RefreshScheduleSummary();
            RefreshStatus();
            if (Settings.ScheduleMode == ScheduleMode.SystemLocation)
                _ = RefreshSystemLocationAfterSaveAsync();
            return true;
        }
        catch (SettingsConflictException)
        {
            _savePending = false;
            const string message = "设置已在其他 Dusk 窗口中更改，本次编辑未保存。请关闭并重新打开设置后再修改。";
            Log.Warn(message);
            ShowError(message);
            return true;
        }
        catch (Exception ex)
        {
            _savePending = true;
            Log.Error("settings save failed: " + ex.Message);
            ShowError("保存设置失败：" + ex.Message);
            return false;
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_savePending) return;
        _saveTimer.Stop();
        if (!SavePendingChanges())
            args.Cancel = true;
    }

    private void OnOpenDay(object sender, RoutedEventArgs e) => OpenFolder(Paths.DayFolder);
    private void OnOpenNight(object sender, RoutedEventArgs e) => OpenFolder(Paths.NightFolder);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            RefreshWallpaperSummary();
        }
        catch (Exception ex)
        {
            Log.Error("open wallpaper folder failed: " + ex);
            ShowError("无法打开壁纸文件夹：" + ex.Message);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _saveTimer.Stop();
        _saveTimer.Tick -= OnSaveTimerTick;
        AppWindow.Closing -= OnAppWindowClosing;
        WindowTitleBar.ActualThemeChanged -= ApplySystemThemeToCaptionButtons;
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void HideError() => ErrorBar.IsOpen = false;
}
