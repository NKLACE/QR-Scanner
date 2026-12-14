using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using QuickScan.Services;

namespace QuickScan;

public partial class App : Application
{
    private MainWindow? _window;

    public static new App Current => (App)Application.Current;

    /// <summary>当前生效的设置（启动时从磁盘读取，修改后立即回写）。</summary>
    public AppSettings Settings { get; private set; } = new();

    /// <summary>托盘图标 + 全局热键宿主。</summary>
    public NativeShellHost Shell { get; private set; } = null!;

    /// <summary>扫码流程调度（截屏、摄像头、结果分发）。</summary>
    public ScanCoordinator Coordinator { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Write("UnhandledException", e.Exception);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 单实例：重复启动时直接唤起已在运行的那一份
        if (RedirectToExistingInstance()) return;

        Settings = SettingsStore.Load();
        AppLog.Write("Launch", $"settings: screen={Settings.ScreenScanHotkey} camera={Settings.CameraScanHotkey}");

        // 托盘 / 热键宿主必须先起来：主窗口构造时会订阅它的事件
        Shell = new NativeShellHost();
        try
        {
            Shell.Start();
        }
        catch (Exception ex)
        {
            // 托盘/热键起不来时程序仍可用（主窗口按钮照常扫码），只是没有全局快捷键
            AppLog.Write("ShellStart", ex);
        }

        _window = new MainWindow();
        Coordinator = new ScanCoordinator(_window, Shell);

        var reg = Shell.RegisterHotkeys(Settings.ScreenScanHotkey, Settings.CameraScanHotkey);
        if (!reg.ScreenOk || !reg.CameraOk)
        {
            var failed = !reg.ScreenOk ? Settings.ScreenScanHotkey.ToDisplayString() : Settings.CameraScanHotkey.ToDisplayString();
            Shell.ShowBalloon("快捷键注册失败", $"“{failed}” 可能已被其他程序占用，请在设置里换一个组合。");
        }

        _window.Activate();
    }

    private static bool RedirectToExistingInstance()
    {
        try
        {
            var keyInstance = AppInstance.FindOrRegisterForKey("QuickScan.MainInstance");
            if (keyInstance.IsCurrent) return false;

            _ = RedirectAndExitAsync(keyInstance);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Write("SingleInstance", ex);
            return false;
        }
    }

    private static async Task RedirectAndExitAsync(AppInstance instance)
    {
        try
        {
            await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
        }
        catch (Exception ex)
        {
            AppLog.Write("Redirect", ex);
        }
        Environment.Exit(0);
    }

    public static void SaveSettings()
    {
        SettingsStore.Save(Current.Settings);
    }

    /// <summary>退出：先清理托盘图标与热键，再结束进程。</summary>
    public void Shutdown()
    {
        try { Shell?.Dispose(); } catch (Exception ex) { AppLog.Write("Shutdown", ex); }
        Environment.Exit(0);
    }
}