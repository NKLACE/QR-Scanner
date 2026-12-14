using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using QuickScan.Services;
using Windows.System;
using Windows.UI.Core;

namespace QuickScan;

internal enum HotkeyTarget
{
    None,
    Screen,
    Camera
}

public sealed partial class MainWindow : Window
{
    private readonly AppWindow _appWindow;
    private HotkeyTarget _recording = HotkeyTarget.None;
    private bool _loadingUi;

    public MainWindow()
    {
        InitializeComponent();

        Title = "QuickScan 扫码助手";
        _appWindow = WindowHelper.GetAppWindow(this);
        WindowHelper.Resize(this, 800, 760);

        // 点关闭 = 收进托盘，而不是退出
        _appWindow.Closing += OnWindowClosing;

        RootGrid.Loaded += OnRootLoaded;

        // handledEventsToo: true —— 让 Button/ScrollViewer 先处理过的按键也能收到
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), true);

        App.Current.Shell.ShowRequested += OnShowRequested;
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        LoadSettingsToUi();
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        _appWindow.Hide();
    }

    private void OnShowRequested(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            WindowHelper.Show(this);
            Activate();
        });
    }

    // ------------------------------------------------------------------
    // 设置读取 / 保存
    // ------------------------------------------------------------------

    private void LoadSettingsToUi()
    {
        _loadingUi = true;
        try
        {
            var settings = App.Current.Settings;
            ScreenHotkeyText.Text = settings.ScreenScanHotkey.ToDisplayString();
            CameraHotkeyText.Text = settings.CameraScanHotkey.ToDisplayString();
            OpenUrlToggle.IsOn = settings.OpenUrlWithBrowser;
            CopyTextToggle.IsOn = settings.CopyTextToClipboard;
            NotifyToggle.IsOn = settings.ShowTrayNotifications;
            HideWindowToggle.IsOn = settings.HideWindowAfterScan;
        }
        finally
        {
            _loadingUi = false;
        }
    }

    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;

        var settings = App.Current.Settings;
        settings.OpenUrlWithBrowser = OpenUrlToggle.IsOn;
        settings.CopyTextToClipboard = CopyTextToggle.IsOn;
        settings.ShowTrayNotifications = NotifyToggle.IsOn;
        settings.HideWindowAfterScan = HideWindowToggle.IsOn;
        App.SaveSettings();
    }

    // ------------------------------------------------------------------
    // 快捷键录制
    // ------------------------------------------------------------------

    private void OnEditScreenHotkeyClick(object sender, RoutedEventArgs e) => BeginRecording(HotkeyTarget.Screen);

    private void OnEditCameraHotkeyClick(object sender, RoutedEventArgs e) => BeginRecording(HotkeyTarget.Camera);

    private void BeginRecording(HotkeyTarget target)
    {
        _recording = target;
        HotkeyStatusText.Text = "请按下新的快捷键组合…（Esc 取消）";
        KeyCaptureButton.Focus(FocusState.Programmatic);
    }

    private void EndRecording(string? message = null)
    {
        _recording = HotkeyTarget.None;
        HotkeyStatusText.Text = message ?? "快捷键至少包含 Ctrl / Alt / Shift / Win 中的一个。";
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_recording == HotkeyTarget.None) return;

        e.Handled = true;

        if (e.Key == VirtualKey.Escape)
        {
            EndRecording("已取消修改。");
            return;
        }

        if (IsModifierKey(e.Key)) return; // 只按了 Ctrl / Alt… 继续等主键

        var modifiers = HotkeyModifiers.None;
        if (IsKeyDown(VirtualKey.Control)) modifiers |= HotkeyModifiers.Control;
        if (IsKeyDown(VirtualKey.Menu)) modifiers |= HotkeyModifiers.Alt;
        if (IsKeyDown(VirtualKey.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows)) modifiers |= HotkeyModifiers.Win;

        if (modifiers == HotkeyModifiers.None)
        {
            EndRecording("快捷键至少要包含一个修饰键（Ctrl / Alt / Shift / Win）。");
            return;
        }

        var definition = new HotkeyDefinition(modifiers, (uint)e.Key);
        ApplyHotkey(_recording, definition);
    }

    private void ApplyHotkey(HotkeyTarget target, HotkeyDefinition definition)
    {
        var settings = App.Current.Settings;

        var screen = target == HotkeyTarget.Screen ? definition : settings.ScreenScanHotkey;
        var camera = target == HotkeyTarget.Camera ? definition : settings.CameraScanHotkey;

        var result = App.Current.Shell.RegisterHotkeys(screen, camera);
        var ok = target == HotkeyTarget.Screen ? result.ScreenOk : result.CameraOk;

        if (!ok)
        {
            _recording = HotkeyTarget.None;
            HotkeyStatusText.Text = $"“{definition.ToDisplayString()}” 注册失败，可能已被其他程序占用，换一个组合试试。";
            return;
        }

        if (target == HotkeyTarget.Screen) settings.ScreenScanHotkey = definition;
        else settings.CameraScanHotkey = definition;

        App.SaveSettings();
        LoadSettingsToUi();
        EndRecording($"已保存：{definition.ToDisplayString()}");
    }

    private static bool IsModifierKey(VirtualKey key) => key is
        VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or
        VirtualKey.LeftShift or VirtualKey.RightShift or
        VirtualKey.LeftControl or VirtualKey.RightControl or
        VirtualKey.LeftMenu or VirtualKey.RightMenu or
        VirtualKey.LeftWindows or VirtualKey.RightWindows;

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    // ------------------------------------------------------------------
    // 按钮
    // ------------------------------------------------------------------

    private async void OnScanScreenClick(object sender, RoutedEventArgs e)
    {
        await App.Current.Coordinator.ScanScreenAsync();
    }

    private async void OnScanCameraClick(object sender, RoutedEventArgs e)
    {
        await App.Current.Coordinator.ScanCameraAsync();
    }

    private async void OnOpenSettingsFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = SettingsStore.DirectoryPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("打开目录失败", ex.Message);
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => App.Current.Shutdown();

    private async Task ShowMessageAsync(string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "知道了",
                XamlRoot = RootGrid.XamlRoot
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            AppLog.Write("Dialog", ex);
        }
    }
}