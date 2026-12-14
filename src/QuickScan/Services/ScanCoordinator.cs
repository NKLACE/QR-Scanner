using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace QuickScan.Services;

/// <summary>
/// 扫码流程调度中心：热键 / 托盘菜单 / 主窗口按钮 三个入口都汇到这里。
/// 保证同一时刻只有一个扫码在跑，并在结束后让程序回到后台。
/// </summary>
public sealed class ScanCoordinator
{
    private readonly Window _owner;
    private readonly NativeShellHost _shell;
    private readonly DispatcherQueue _dispatcher;

    private CameraScanWindow? _cameraWindow;
    private bool _screenScanning;
    private bool _cameraScanning;

    public ScanCoordinator(Window owner, NativeShellHost shell)
    {
        _owner = owner;
        _shell = shell;
        _dispatcher = owner.DispatcherQueue;

        _shell.ScreenScanRequested += (_, _) => _dispatcher.TryEnqueue(RunScreenScan);
        _shell.CameraScanRequested += (_, _) => _dispatcher.TryEnqueue(RunCameraScan);
        _shell.ExitRequested += (_, _) => _dispatcher.TryEnqueue(() => App.Current.Shutdown());
    }

    private async void RunScreenScan() => await ScanScreenAsync();

    private async void RunCameraScan() => await ScanCameraAsync();

    /// <summary>桌面截屏扫码：隐藏窗口 → 抓全屏 → 解码 → 分发结果。</summary>
    public async Task ScanScreenAsync()
    {
        if (_screenScanning) return;
        _screenScanning = true;

        try
        {
            if (App.Current.Settings.HideWindowAfterScan)
            {
                WindowHelper.Hide(_owner);
                // 给系统一点时间把窗口真正从画面上抹掉，避免截到自己
                await Task.Delay(180);
            }

            var captured = await Task.Run(ScreenCapture.CaptureVirtualScreen);
            var text = await Task.Run(() => QrDecoder.Decode(captured.Bgra, captured.Width, captured.Height));

            if (string.IsNullOrWhiteSpace(text))
            {
                Notify("未识别到二维码", "请让二维码完整显示在屏幕上（不要被遮挡、缩小到能看清），或改用摄像头扫码。");
                return;
            }

            var message = ResultHandler.Handle(text, App.Current.Settings);
            Notify("扫码成功", message);
        }
        catch (Exception ex)
        {
            AppLog.Write("ScreenScan", ex);
            Notify("屏幕扫码失败", ex.Message);
        }
        finally
        {
            _screenScanning = false;
        }
    }

    /// <summary>摄像头扫码：打开小窗口预览，识别到第一张码就收结果。</summary>
    public async Task ScanCameraAsync()
    {
        if (_cameraScanning)
        {
            _cameraWindow?.Activate();
            return;
        }

        _cameraScanning = true;
        string? text = null;

        try
        {
            var window = new CameraScanWindow();
            _cameraWindow = window;
            window.Activate();

            text = await window.Result;
        }
        catch (Exception ex)
        {
            AppLog.Write("CameraScan", ex);
            Notify("摄像头扫码失败", ex.Message);
        }
        finally
        {
            _cameraWindow = null;
            _cameraScanning = false;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            Notify("扫码成功", ResultHandler.Handle(text, App.Current.Settings));
        }
    }

    private void Notify(string title, string message)
    {
        AppLog.Write("Notify", $"{title}: {message}");
        if (App.Current.Settings.ShowTrayNotifications)
        {
            _shell.ShowBalloon(title, message);
        }
    }
}