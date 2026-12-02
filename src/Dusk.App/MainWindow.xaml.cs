using System.Diagnostics;
using Dusk.Core;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private ScheduleMode _scheduleMode = ScheduleMode.SystemLocation;
    private bool _buildingCursorChoices;
    private bool _cursorChoicesBuilt;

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
        AutoCursor.Toggled += OnSettingChanged;
        AutoStart.Toggled += OnAutoStartChanged;
        SunriseOffset.ValueChanged += OnNumberChanged;
        SunsetOffset.ValueChanged += OnNumberChanged;
        Latitude.ValueChanged += OnNumberChanged;
        Longitude.ValueChanged += OnNumberChanged;
        FixedSunriseHour.ValueChanged += OnNumberChanged;
        FixedSunriseMinute.ValueChanged += OnNumberChanged;
        FixedSunsetHour.ValueChanged += OnNumberChanged;
        FixedSunsetMinute.ValueChanged += OnNumberChanged;
        CursorSizeSlider.ValueChanged += OnCursorSizeChanged;

        if (AutoCursor.IsOn)
        {
            // Reconcile once when the window opens. This applies the current
            // phase's cursor immediately, even if the agent was started before
            // the cursor setting was enabled.
            _savePending = true;
            _saveTimer.Start();
        }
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
        var autoCursor = Settings.AutoApplyCursor ||
                         Settings.LightCursorStyle == CursorStyle.Black ||
                         Settings.DarkCursorStyle == CursorStyle.Black;
        AutoCursor.IsOn = autoCursor;
        AutoStart.IsOn = Startup.IsEnabled;
        _scheduleMode = Settings.ScheduleMode;
        SystemLocationRadio.IsChecked = Settings.ScheduleMode == ScheduleMode.SystemLocation;
        CoordinatesRadio.IsChecked = Settings.ScheduleMode == ScheduleMode.Coordinates;
        FixedTimeRadio.IsChecked = Settings.ScheduleMode == ScheduleMode.FixedTime;
        SunriseOffset.Value = Settings.SunriseOffsetMinutes;
        SunsetOffset.Value = Settings.SunsetOffsetMinutes;
        InitializeScheduleEditors();
        BuildCursorChoices();
    }

    private void InitializeScheduleEditors()
    {
        Latitude.Value = Settings.Latitude;
        Longitude.Value = Settings.Longitude;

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

        SetFixedTime(FixedSunriseHour, FixedSunriseMinute, Settings.FixedSunriseMinutes);
        SetFixedTime(FixedSunsetHour, FixedSunsetMinute, Settings.FixedSunsetMinutes);
    }

    private static readonly CursorStyle[] CursorStyles =
    [
        CursorStyle.White,
        CursorStyle.Black
    ];

    private void BuildCursorChoices()
    {
        if (_cursorChoicesBuilt) return;

        _cursorChoicesBuilt = true;
        _buildingCursorChoices = true;
        try
        {
            foreach (var style in CursorStyles)
            {
                AddCursorChoice(LightCursorChoices, light: true, style);
                AddCursorChoice(DarkCursorChoices, light: false, style);
            }

            SelectCursorChoice(LightCursorChoices, Settings.LightCursorStyle);
            SelectCursorChoice(DarkCursorChoices, Settings.DarkCursorStyle);
            CursorSizeSlider.Value = Math.Clamp(Settings.CursorSize, 1, 15);
            SmallCursorPreview.Source = CursorPreview.Load(CursorStyle.White, 20);
            LargeCursorPreview.Source = CursorPreview.Load(CursorStyle.White, 36);
        }
        finally
        {
            _buildingCursorChoices = false;
        }

        RefreshCursorSummary();
    }

    private void AddCursorChoice(StackPanel row, bool light, CursorStyle style)
    {
        var preview = CursorPreview.Load(style, 56);
        FrameworkElement content = preview is not null
            ? new Image
            {
                Source = preview,
                Width = 56,
                Height = 56,
                Stretch = Stretch.Uniform
            }
            : new TextBlock
            {
                Text = CursorStyleName(style),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

        if (!RootLayout.Resources.TryGetValue("CursorChoiceRadioStyle", out var value) ||
            value is not Style radioStyle)
        {
            return;
        }

        var radio = new RadioButton
        {
            Style = radioStyle,
            GroupName = light ? "LightCursorStyle" : "DarkCursorStyle",
            Tag = style,
            Content = content
        };
        var mode = light ? "浅色" : "深色";
        AutomationProperties.SetName(radio, $"{mode}模式：{CursorStyleName(style)}");
        AutomationProperties.SetAutomationId(radio,
            $"{(light ? "LightCursor" : "DarkCursor")}_{style}");
        ToolTipService.SetToolTip(radio, CursorStyleName(style));
        radio.Checked += OnCursorChoiceChecked;
        row.Children.Add(radio);
    }

    private static void SelectCursorChoice(StackPanel row, CursorStyle style)
    {
        foreach (var radio in row.Children.OfType<RadioButton>())
        {
            if (radio.Tag is CursorStyle candidate && candidate == style)
            {
                radio.IsChecked = true;
                return;
            }
        }
    }

    private static CursorStyle SelectedCursorStyle(StackPanel row) =>
        row.Children.OfType<RadioButton>()
            .FirstOrDefault(radio => radio.IsChecked == true)?.Tag is CursorStyle style
            ? style
            : CursorStyle.White;

    private static string CursorStyleName(CursorStyle style) =>
        style == CursorStyle.Black ? "黑色" : "白色";

    private void RefreshCursorSummary()
    {
        if (!_cursorChoicesBuilt) return;

        var prefix = AutoCursor.IsOn ? string.Empty : "自动切换已关闭 · ";
        CursorSummary.Text = $"{prefix}浅色：{CursorStyleName(SelectedCursorStyle(LightCursorChoices))} · " +
                             $"深色：{CursorStyleName(SelectedCursorStyle(DarkCursorChoices))} · " +
                             $"大小 {Math.Round(CursorSizeSlider.Value)}";
    }

    private void OnCursorChoiceChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || _buildingCursorChoices) return;

        AutoCursor.IsOn = true;
        OnSettingChanged(sender, e);
    }

    private void OnCursorSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;

        OnSettingChanged(sender, new RoutedEventArgs());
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

    private ScheduleMode SelectedScheduleMode => _scheduleMode;

    private void UpdateSchedulePresentation()
    {
        var mode = SelectedScheduleMode;
        var systemLocation = mode == ScheduleMode.SystemLocation;

        // Keep the editors alive and only change visibility. x:Load used to
        // tear these subtrees down and could leave blank cards after switching
        // modes repeatedly.
        SystemLocationCard.Visibility = ToVisibility(systemLocation);
        CoordinatesCard.Visibility = ToVisibility(mode == ScheduleMode.Coordinates);
        FixedTimeEditor.Visibility = ToVisibility(mode == ScheduleMode.FixedTime);
        OffsetsCard.Visibility = ToVisibility(mode != ScheduleMode.FixedTime);
        LocationWarningInfoBar.Visibility = ToVisibility(systemLocation);
        RefreshScheduleSummary();
    }

    private static Visibility ToVisibility(bool visible) =>
        visible ? Visibility.Visible : Visibility.Collapsed;

    internal void RefreshScheduleSummary()
    {
        var mode = SelectedScheduleMode;
        var latitude = double.IsNaN(Latitude.Value) ? Settings.Latitude : Latitude.Value;
        var longitude = double.IsNaN(Longitude.Value) ? Settings.Longitude : Longitude.Value;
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

        SystemLocationStatus.Text = Settings.HasSystemLocation
            ? $"{FormatCoordinate(Settings.SystemLatitude!.Value, "N", "S")} · " +
              $"{FormatCoordinate(Settings.SystemLongitude!.Value, "E", "W")}"
            : "尚未获取系统位置，请确认 Windows 位置服务已开启。";

        SystemLocationNextUpdateText.Text = Settings.SystemLocationUpdatedUtc is { } updated
            ? $"更新于 {TimeZoneInfo.ConvertTime(updated, Settings.ResolveTimeZone()):M月d日 HH:mm} · 每 24 小时刷新"
            : "尚未更新";

        LocationWarningInfoBar.IsOpen = mode == ScheduleMode.SystemLocation && !Settings.HasSystemLocation;
        UpdateScheduleTimes();
    }

    private void UpdateScheduleTimes()
    {
        var mode = SelectedScheduleMode;
        if (mode == ScheduleMode.FixedTime)
        {
            ScheduleTimePreview.Visibility = Visibility.Collapsed;
            return;
        }

        ScheduleTimePreview.Visibility = Visibility.Visible;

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
            latitude = double.IsNaN(Latitude.Value) ? Settings.Latitude : Latitude.Value;
            longitude = double.IsNaN(Longitude.Value) ? Settings.Longitude : Longitude.Value;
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

        // Use the radio that raised the event instead of reading all three
        // controls: during a group change the previously selected radio may
        // still be checked for the duration of this callback.
        _scheduleMode = ReferenceEquals(sender, SystemLocationRadio)
            ? ScheduleMode.SystemLocation
            : ReferenceEquals(sender, FixedTimeRadio)
                ? ScheduleMode.FixedTime
                : ScheduleMode.Coordinates;
        OnSettingChanged(sender, e);
    }

    private static string FormatSelectedTime(NumberBox hour, NumberBox minute, int fallbackMinutes)
    {
        var hourValue = double.IsNaN(hour.Value) ? fallbackMinutes / 60 : (int)hour.Value;
        var minuteValue = double.IsNaN(minute.Value) ? fallbackMinutes % 60 : (int)minute.Value;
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

    private void OnNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) =>
        OnSettingChanged(sender, new RoutedEventArgs());

    private async void OnRefreshLocation(object sender, RoutedEventArgs e)
    {
        RefreshLocationButton.IsEnabled = false;
        LocationWarningInfoBar.IsOpen = false;
        SystemLocationStatus.Text = "正在获取系统位置…";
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
            SystemLocationStatus.Text = ex.Message;
            LocationWarningInfoBar.Message = ex.Message;
            LocationWarningInfoBar.IsOpen = true;
        }
        finally
        {
            RefreshLocationButton.IsEnabled = true;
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
            SystemLocationStatus.Text = ex.Message;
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
        RefreshCursorSummary();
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
            var latitudeValue = Latitude.Value;
            var longitudeValue = Longitude.Value;
            if (double.IsNaN(latitudeValue) || latitudeValue < -90 || latitudeValue > 90)
            {
                ShowError("纬度应为 -90 到 90 之间的数值");
                Latitude.Focus(FocusState.Programmatic);
                return false;
            }

            if (double.IsNaN(longitudeValue) || longitudeValue < -180 || longitudeValue > 180)
            {
                ShowError("经度应为 -180 到 180 之间的数值");
                Longitude.Focus(FocusState.Programmatic);
                return false;
            }

            latitude = latitudeValue;
            longitude = longitudeValue;
        }

        if (scheduleMode == ScheduleMode.FixedTime)
        {
            var sunriseHour = FixedSunriseHour.Value;
            var sunriseMinute = FixedSunriseMinute.Value;
            if (double.IsNaN(sunriseHour) || sunriseHour < 0 || sunriseHour > 23)
            {
                ShowError("日出小时应为 0 到 23");
                FixedSunriseHour.Focus(FocusState.Programmatic);
                return false;
            }

            if (double.IsNaN(sunriseMinute) || sunriseMinute < 0 || sunriseMinute > 59)
            {
                ShowError("日出分钟应为 0 到 59");
                FixedSunriseMinute.Focus(FocusState.Programmatic);
                return false;
            }

            var sunsetHour = FixedSunsetHour.Value;
            var sunsetMinute = FixedSunsetMinute.Value;
            if (double.IsNaN(sunsetHour) || sunsetHour < 0 || sunsetHour > 23)
            {
                ShowError("日落小时应为 0 到 23");
                FixedSunsetHour.Focus(FocusState.Programmatic);
                return false;
            }

            if (double.IsNaN(sunsetMinute) || sunsetMinute < 0 || sunsetMinute > 59)
            {
                ShowError("日落分钟应为 0 到 59");
                FixedSunsetMinute.Focus(FocusState.Programmatic);
                return false;
            }

            fixedSunrise = (int)Math.Round(sunriseHour) * 60 + (int)Math.Round(sunriseMinute);
            fixedSunset = (int)Math.Round(sunsetHour) * 60 + (int)Math.Round(sunsetMinute);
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
        Settings.AutoApplyCursor = AutoCursor.IsOn;
        if (_cursorChoicesBuilt)
        {
            Settings.LightCursorStyle = SelectedCursorStyle(LightCursorChoices);
            Settings.DarkCursorStyle = SelectedCursorStyle(DarkCursorChoices);
            Settings.CursorSize = (int)Math.Round(CursorSizeSlider.Value);
        }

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
